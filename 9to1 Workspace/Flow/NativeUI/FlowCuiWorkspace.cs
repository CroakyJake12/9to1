using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Files;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace HavenOS.Apps.Flow;

/// <summary>
/// Host seam for the Flow workspace: the Haven host supplies the original
/// Home/Files factory (or an equivalent current Files selection) and the
/// presentation lifetime. The workspace owns no storage or permission
/// authority of its own; every create/save goes through the session's
/// reviewed Home pipeline (Prepare → Review → Finish / Reconcile).
/// </summary>
public interface IFlowCuiHost
{
    Task<FlowOriginalFileSession> CreateBlankAsync(string title, CancellationToken cancellationToken);
    Task<FlowOriginalFileSession?> OpenSelectedAsync(CancellationToken cancellationToken);
    /// <summary>Host Files/source picker seam: returns the canonical object
    /// for the selected source section, or null when this host has no
    /// authorised source selection. Placement insertion never invents one.</summary>
    // Checked against the active host lease, never against document metadata.
    bool CanReadSource(HomeProductivityObject item) => false;
    bool CanExportSource(HomeProductivityObject item) => false;
    bool CanPickSource => false;
    bool CanRefreshSource => false;
    Task<HomeProductivityObject?> AcquireSourcePlacementAsync(CancellationToken cancellationToken) =>
        Task.FromResult<HomeProductivityObject?>(null);
    /// <summary>Explicit byte budget for native export serialization;
    /// null means this host cannot export natively yet.</summary>
    FlowArtifactByteBudget? ExportBudget => null;
    /// <summary>Fetch the current canonical content for a placed source
    /// object (Live refresh, e.iii.7). Null keeps the placed revision.</summary>
    Task<HomeProductivityObject?> RefreshSourcePlacementAsync(HomeProductivityObject current, CancellationToken cancellationToken) =>
        Task.FromResult<HomeProductivityObject?>(null);
    /// <summary>Classify a placement the host could not refresh (e.iii.7):
    /// "Section unavailable", "Original unavailable" or "Access required".
    /// Null means the host cannot classify it; the workspace then uses the
    /// honest generic "Source unavailable" placeholder label.</summary>
    Task<string?> DescribeUnavailablePlacementAsync(HomeProductivityObject current, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}

/// <summary>Production host adapter over the original Flow factory. The
/// Files selection (exact file identity, current metadata revision and
/// store) is supplied by the host's current Files workspace, never guessed
/// from a path or display name.</summary>
public sealed class FlowOriginalCuiHost(
    FlowOriginalFileFactory factory,
    FlowArtifactByteBudget budget,
    Func<CancellationToken, Task<(HostedItemId FileId, FilesRevisionId Revision, Guid StoreId)?>> selection,
    CancellationToken presentationLifetime,
    Action<Action> originalSource,
    Func<CancellationToken, Task<HomeProductivityObject?>>? pick = null,
    Func<HomeProductivityObject, CancellationToken, Task<HomeProductivityObject?>>? refresh = null,
    Func<HomeProductivityObject, bool>? readAccess = null,
    Func<HomeProductivityObject, bool>? exportAccess = null) : IFlowCuiHost
{
    public bool CanReadSource(HomeProductivityObject item) => readAccess?.Invoke(item) == true;
    public bool CanExportSource(HomeProductivityObject item) => CanReadSource(item) && exportAccess?.Invoke(item) == true;
    public bool CanPickSource => pick is not null && readAccess is not null;
    public bool CanRefreshSource => refresh is not null && readAccess is not null;
    public Task<HomeProductivityObject?> AcquireSourcePlacementAsync(CancellationToken token) =>
        pick?.Invoke(token) ?? Task.FromResult<HomeProductivityObject?>(null);
    public Task<HomeProductivityObject?> RefreshSourcePlacementAsync(HomeProductivityObject item, CancellationToken token) =>
        refresh?.Invoke(item, token) ?? Task.FromResult<HomeProductivityObject?>(null);

    public FlowArtifactByteBudget? ExportBudget => budget;
    public async Task<FlowOriginalFileSession> CreateBlankAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return await factory.CreateDraftAsync(FlowArtifact.CreateBlank(title), budget,
            presentationLifetime, originalSource, cancellationToken);
    }

    public async Task<FlowOriginalFileSession?> OpenSelectedAsync(CancellationToken cancellationToken)
    {
        if (await selection(cancellationToken) is not { } current) return null;
        return await factory.OpenAsync(current.FileId, current.Revision, current.StoreId, budget,
            presentationLifetime, originalSource, cancellationToken);
    }
}

public sealed record FlowOutlineEntry(Guid ObjectId, string Label, string Kind, bool IsTextParagraphV2);

/// <summary>
/// s8.B.e Flow workspace: header/New/Open, outline of the session's owned
/// objects, paragraph-run selection into the shared Notes editor session,
/// and reviewed Files operations.
/// </summary>
public sealed partial class FlowCuiWorkspace(IFlowCuiHost host) : ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private FlowOriginalFileSession? _session;
    private FlowHomeFileIntent? _lastIntent;
    // Placements found unavailable by the last refresh attempt (e.iii.7),
    // keyed by object ID with the host placeholder label. Cleared when a
    // refresh succeeds for that placement or a new Flow is opened.
    private readonly Dictionary<Guid, string> _unavailablePlacements = [];
    private bool _busy;
    private string _status = "Create a Flow or open one from Files";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => _session?.Artifact.Title ?? "Flow";
    public string Status => _status;
    public string SaveStateLabel => _session is null ? "No Flow open"
        : _session.PendingIntent is not null ? "Awaiting confirmation"
        : _session.FileId is null ? "Unsaved draft"
        : _session.Editor is not null || EditedTitle != Title ? "Editing" : "Stored in Files";
    public bool CanNew => !_busy && (_session is null || (_session.FileId is not null && CanTransform));
    public bool CanOpen => CanNew;
    public bool CanSave => !_busy && _session is { Editor: not null, HasRetainedRunDraft: false, PendingIntent: null };
    public bool CanCreate => !_busy && _session is { FileId: null, PendingIntent: null } && EditedTitle == Title;
    public bool CanReconcile => !_busy && _lastIntent is not null;
    public string NewBlockText { get; private set; } = string.Empty;
    public bool CanInsertBlock => Editing && CanTransform;
    public bool CanMoveBlock => CanInsertBlock && SelectedOutlineIndex >= 0;
    public bool CanMoveBlockUp => CanMoveBlock && SelectedOutlineIndex > 0;
    public bool CanMoveBlockDown => CanMoveBlock && SelectedOutlineIndex < Outline.Count - 1;
    public bool CanDuplicateBlock => CanMoveBlock && SelectedPlacementPolicy is null
        && Outline[SelectedOutlineIndex].IsTextParagraphV2;
    public bool CanInsertPlacement => CanInsertBlock && host.CanPickSource;
    public bool CanTogglePlacement => CanMoveBlock && SelectedPlacementPolicy is not null &&
        CanRead(_session!.Artifact.Content.Objects[SelectedOutlineIndex]);
    public string? SelectedPlacementPolicy => SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
        && _session is not null
        ? _session.Artifact.PlacementPolicy(Outline[SelectedOutlineIndex].ObjectId) : null;
    public string FindText { get; private set; } = string.Empty;
    public string TransferText { get; private set; } = string.Empty;
    public bool CanExport => !_busy && CanTransform && _session!.Artifact.Content.Objects.All(item =>
        !IsPlacement(item) || !_unavailablePlacements.ContainsKey(item.ObjectId) && host.CanExportSource(item));

    private static bool IsPlacement(HomeProductivityObject item) => item.Extensions?.ContainsKey("flow.placement") == true;
    private bool CanRead(HomeProductivityObject item) => !IsPlacement(item) || host.CanReadSource(item);

    /// <summary>The host calls this on the UI thread when a source lease changes.</summary>
    public void RefreshAccess()
    {
        _rendered = null;
        TransferText = FindSummary = "";
        if (_busy && _column is { } column)
            foreach (var child in column.AuthoredChildren.ToArray()) column.RemoveChild(child);
        PropertyChanged?.Invoke(this, new(null));
    }
    public string FindSummary { get; private set; } = "Find not run yet.";
    public IReadOnlyList<string> PlacementWidthModes => ["Standard", "Full width", "Custom"];
    public int SelectedPlacementWidthIndex { get; private set; }
    public string PlacementSpaceBeforeText { get; private set; } = "0";
    public string PlacementSpaceAfterText { get; private set; } = "0";
    public string PlacementCustomWidthText { get; private set; } = string.Empty;
    public bool CanFind => !_busy && _session is not null && !string.IsNullOrWhiteSpace(FindText);
    public bool CanApplyPlacementLayout => CanTogglePlacement;
    public string CaptionText { get; private set; } = string.Empty;
    public bool CanSetCaption => CanMoveBlock;
    public bool CanChangeSource => CanTogglePlacement && host.CanPickSource;
    public bool CanRefreshPlacements => CanInsertBlock && host.CanRefreshSource && _session is not null
        && Outline.Any(entry => _session.Artifact.PlacementPolicy(entry.ObjectId) == "Live");
    public bool HasSession => _session is not null;
    public HomeProductivityCuiNotesRunSession? ActiveRunSession => _session?.Editor;
    public IReadOnlyList<FlowOutlineEntry> Outline => _session is null ? [] : OutlineOf(_session.Artifact, _unavailablePlacements);
    public IReadOnlyList<string> OutlineLabels => Outline.Select(entry => entry.Label).ToArray();
    public int SelectedOutlineIndex { get; private set; } = -1;

    public static CuiDocument LoadDocument()
    {
        const string name = "HavenOS.Apps.Flow.UI.FlowWorkspace.cui";
        using var source = typeof(FlowCuiWorkspace).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Canonical Flow CUI source is missing.");
        using var reader = new StreamReader(source);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Invalid Flow CUI: " +
                string.Join("; ", parser.Diagnostics.Diagnostics));
        return document;
    }

    private IReadOnlyList<FlowOutlineEntry> OutlineOf(FlowArtifact artifact,
        IReadOnlyDictionary<Guid, string>? unavailable = null)
    {
        var entries = new List<FlowOutlineEntry>();
        foreach (var item in artifact.Content.Objects)
        {
            if (!CanRead(item) || unavailable?.ContainsKey(item.ObjectId) == true)
            {
                entries.Add(new(item.ObjectId, "Source unavailable", item.ObjectType, false));
                continue;
            }
            var isParagraph = item.ObjectType == "text.paragraph" && item.SchemaVersion == 2;
            var label = item.ObjectType switch
            {
                "table" => "Table", "code.block" => "Code", "drawing.ink" => "Ink",
                "drawing.vector" => "Shape", "text.heading" => "Heading", "math.equation" => "Equation", "media.image" => "Image",
                _ => "Section"
            };
            if (isParagraph || item.ObjectType == "text.heading" && item.SchemaVersion == 1)
            {
                try
                {
                    var block = HomeNotesSharedObjects.Read(item);
                    var text = block.PlainText.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    label = text.Length == 0 ? "Empty block" : text.Length <= 48 ? text : text[..45] + "…";
                    if (!isParagraph) label = "§ " + label;
                }
                catch (Exception) { label = "Paragraph"; }
            }
            var caption = artifact.CaptionOf(item.ObjectId);
            if (!string.IsNullOrWhiteSpace(caption)) label += $" \u00b7 {caption}";
            entries.Add(new FlowOutlineEntry(item.ObjectId, label, item.ObjectType, isParagraph));
        }
        return entries;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Compact" => _compact,
            "Columns" => !_compact ? "256 1fr" : _outlineOpen ? "1fr 0" : "0 1fr",
            "ShowOutline" => !_compact || _outlineOpen,
            "ShowDocument" => !_compact || !_outlineOpen,
            "PaneLabel" => _outlineOpen ? "Document" : "Flow outline",
            "Title" => Title,
            "EditedTitle" => EditedTitle,
            "Editing" => Editing,
            "CanView" => Editing && CanTransform,
            "CanChangeTitle" => Editing && _session is { Editor: null, PendingIntent: null },
            "Reading" => HasSession && !Editing,
            "Mode" => Editing ? "Flow · Editing" : "Flow · Reading",
            "CanRename" => CanRename,
            "CanUndo" => CanInsertBlock && _undo.Count > 0,
            "CanRedo" => CanInsertBlock && _redo.Count > 0,
            "CanContinue" => IsActionAvailable("9to1.Flow.Continue"),
            "HasParagraph" => CanInsertBlock && !string.IsNullOrWhiteSpace(NewBlockText),
            "CanEditText" => IsActionAvailable("9to1.Flow.SelectOutline"),
            "CanCopy" => CanCopy,
            "CanPaste" => CanInsertBlock && Clipboard is not null,
            "CanExportNative" => CanExport && host.ExportBudget is not null,
            "HasTransfer" => CanExport && TransferText.Length > 0,
            "Status" => Status,
            "SaveStateLabel" => SaveStateLabel,
            "CanNew" => CanNew,
            "CanOpen" => CanOpen,
            "CanSave" => CanSave || CanCreate,
            "CanCreate" => CanCreate,
            "CanReconcile" => CanReconcile,
            "HasSession" => HasSession,
            "NewBlockText" => NewBlockText,
            "CanInsertBlock" => CanInsertBlock,
            "CanMoveBlockUp" => CanMoveBlockUp,
            "CanMoveBlockDown" => CanMoveBlockDown,
            "CanDuplicateBlock" => CanDuplicateBlock,
            "CanInsertPlacement" => CanInsertPlacement, "CanTogglePlacement" => CanTogglePlacement,
            "SelectedPlacementPolicy" => SelectedPlacementPolicy ?? "None",
            "FindText" => FindText, "FindSummary" => FindSummary, "CanFind" => CanFind,
            "TransferText" => CanExport ? TransferText : "", "CanExport" => CanExport,
            "PlacementWidthModes" => PlacementWidthModes,
            "SelectedPlacementWidthIndex" => SelectedPlacementWidthIndex,
            "PlacementSpaceBeforeText" => PlacementSpaceBeforeText,
            "PlacementSpaceAfterText" => PlacementSpaceAfterText,
            "PlacementCustomWidthText" => PlacementCustomWidthText,
            "CaptionText" => CaptionText, "CanSetCaption" => CanSetCaption, "CanChangeSource" => CanChangeSource,
            "CanApplyPlacementLayout" => CanApplyPlacementLayout, "CanRefreshPlacements" => CanRefreshPlacements,
            "OutlineLabels" => OutlineLabels,
            "SelectedOutlineIndex" => SelectedOutlineIndex,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy) return false;
        if (path == "EditedTitle" && Editing && value is string title)
        {
            EditedTitle = title;
            PropertyChanged?.Invoke(this, new(null));
            return true;
        }
        if (path == "NewBlockText" && value is string blockText)
        {
            NewBlockText = blockText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "CaptionText" && value is string captionText)
        {
            CaptionText = captionText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "FindText" && value is string findText)
        {
            FindText = findText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "SelectedPlacementWidthIndex" && value is int widthIndex && widthIndex is >= 0 and <= 2)
        {
            SelectedPlacementWidthIndex = widthIndex;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "PlacementSpaceBeforeText" && value is string beforeText)
        {
            PlacementSpaceBeforeText = beforeText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "PlacementSpaceAfterText" && value is string afterText)
        {
            PlacementSpaceAfterText = afterText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "PlacementCustomWidthText" && value is string customText)
        {
            PlacementCustomWidthText = customText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        if (path == "SelectedOutlineIndex" && value is int index
            && index >= 0 && index < Outline.Count)
        {
            SelectedOutlineIndex = index;
            ReadLayout();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        return false;
    }

    public bool? IsActionAvailable(string action) => !_busy && action switch
    {
        "9to1.Flow.Pane" => _compact,
        "9to1.Flow.New" => CanNew,
        "9to1.Flow.Open" => CanOpen,
        "9to1.Flow.Continue" => _session is { HasRetainedRunDraft: true, PendingIntent: null },
        "9to1.Flow.InsertHeading" => CanInsertBlock && !string.IsNullOrWhiteSpace(NewBlockText),
        "9to1.Flow.View" => Editing && CanTransform,
        "9to1.Flow.Edit" => HasSession && !Editing,
        "9to1.Flow.Rename" => CanRename,
        "9to1.Flow.Undo" => CanInsertBlock && _undo.Count > 0,
        "9to1.Flow.Redo" => CanInsertBlock && _redo.Count > 0,
        "9to1.Flow.Copy" => CanCopy,
        "9to1.Flow.Paste" => CanInsertBlock && Clipboard is not null,
        "9to1.Flow.SelectOutline" => CanInsertBlock && SelectedPlacementPolicy is null
            && SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
            && Outline[SelectedOutlineIndex].IsTextParagraphV2,
        "9to1.Flow.Save" => CanSave || CanCreate,
        "9to1.Flow.Reconcile" => CanReconcile,
        "9to1.Flow.InsertParagraph" => CanInsertBlock,
        "9to1.Flow.MoveBlockUp" => CanMoveBlockUp,
        "9to1.Flow.MoveBlockDown" => CanMoveBlockDown,
        "9to1.Flow.DuplicateBlock" => CanDuplicateBlock,
        "9to1.Flow.InsertPlacement" => CanInsertPlacement,
        "9to1.Flow.TogglePlacementPolicy" => CanTogglePlacement,
        "9to1.Flow.Find" => CanFind,
        "9to1.Flow.ExportNative" => CanExport,
        "9to1.Flow.ExportHtml" => CanExport,
        "9to1.Flow.ApplyPlacementLayout" => CanApplyPlacementLayout,
        "9to1.Flow.RefreshPlacements" => CanRefreshPlacements,
        "9to1.Flow.SetCaption" => CanSetCaption,
        "9to1.Flow.ChangeSource" => CanChangeSource,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter,
        CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true)
            throw new InvalidOperationException("The requested Flow action is unavailable.");
        await _operations.WaitAsync(cancellationToken);
        try
        {
            var before = _session?.Artifact;
            _busy = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            try
            {
                switch (command)
                {
                    case "9to1.Flow.Continue":
                        await _session!.ContinueRetainedRunAsync(_session.Editor!, cancellationToken);
                        _status = "Later edits restored. Save to keep them.";
                        break;
                    case "9to1.Flow.Pane":
                        _outlineOpen = !_outlineOpen;
                        break;
                    case "9to1.Flow.View": Editing = false; break;
                    case "9to1.Flow.Edit": Editing = true; break;
                    case "9to1.Flow.Copy":
                    case "9to1.Flow.Paste":
                        await TransferAsync(command == "9to1.Flow.Copy", cancellationToken);
                        break;
                    case "9to1.Flow.Rename":
                    case "9to1.Flow.Undo":
                    case "9to1.Flow.Redo":
                    {
                        var intent = command == "9to1.Flow.Rename"
                            ? await _session!.RenameAsync(EditedTitle, cancellationToken)
                            : await _session!.RestoreAsync((command == "9to1.Flow.Undo" ? _undo : _redo)[^1], cancellationToken);
                        if (intent is null) _status = "Draft updated.";
                        else await FinishIntentAsync(intent, "Flow updated.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.New":
                        await ReplaceSessionAsync(
                            await host.CreateBlankAsync("Untitled Flow", cancellationToken),
                            cancellationToken);
                        _status = "New draft. Choose Edit paragraph to start writing.";
                        break;
                    case "9to1.Flow.Open":
                    {
                        var opened = await host.OpenSelectedAsync(cancellationToken);
                        if (opened is null)
                        {
                            _status = "No Flow is selected in Files. Select a .9to1flow file, then Open.";
                            break;
                        }
                        await ReplaceSessionAsync(opened, cancellationToken);
                        _status = $"Opened {_session!.Artifact.Title}.";
                        break;
                    }
                    case "9to1.Flow.SelectOutline":
                        await SelectOutlineAsync(cancellationToken);
                        break;
                    case "9to1.Flow.Save":
                        await SaveAsync(cancellationToken);
                        break;
                    case "9to1.Flow.Reconcile":
                        await ReconcileAsync(cancellationToken);
                        break;
                    case "9to1.Flow.InsertHeading":
                    case "9to1.Flow.InsertParagraph":
                    {
                        var afterId = SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
                            ? Outline[SelectedOutlineIndex].ObjectId : (Guid?)null;
                        var intent = command == "9to1.Flow.InsertParagraph"
                            ? await _session!.InsertParagraphAfterAsync(afterId, NewBlockText, cancellationToken)
                            : await _session!.PasteAsync(_session.Artifact.RevisionId, afterId,
                                [WorkTransfer.Project(Haven.Core.NotesBlock.Heading(NewBlockText))], cancellationToken);
                        if (intent is null) _status = "Block inserted in the draft. Save to keep this change.";
                        else await FinishIntentAsync(intent, "Block inserted.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.MoveBlockUp":
                    case "9to1.Flow.MoveBlockDown":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var destination = SelectedOutlineIndex + (command.EndsWith("Up", StringComparison.Ordinal) ? -1 : 1);
                        var intent = await _session!.MoveObjectAsync(entry.ObjectId, destination, cancellationToken);

                        if (intent is null) _status = "Block moved in the draft. Save to keep this change.";
                        else await FinishIntentAsync(intent, "Block moved.", cancellationToken);
                        SelectedOutlineIndex = Outline.ToList().FindIndex(row => row.ObjectId == entry.ObjectId);
                        break;
                    }
                    case "9to1.Flow.InsertPlacement":
                    {
                        var sourceObject = await host.AcquireSourcePlacementAsync(cancellationToken);
                        if (sourceObject is null || !host.CanReadSource(sourceObject))
                        {
                            _status = "No authorised source section is selected in this host. Select one in Files/Data/Write, then insert its reference.";
                            break;
                        }
                        var stamped = sourceObject with
                        {
                            Extensions = new System.Collections.ObjectModel.ReadOnlyDictionary<string, System.Text.Json.JsonElement>(
                                new Dictionary<string, System.Text.Json.JsonElement>(
                                    sourceObject.Extensions ?? new Dictionary<string, System.Text.Json.JsonElement>(), StringComparer.Ordinal))
                        };
                        var afterId = SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
                            ? (Guid?)Outline[SelectedOutlineIndex].ObjectId : null;
                        var insertIntent = await _session!.InsertSourceObjectAsync(stamped, afterId, cancellationToken);
                        if (insertIntent is null) _status = "Source placement inserted in the draft (Pinned by default).";
                        else await FinishIntentAsync(insertIntent, "Source placement inserted.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.TogglePlacementPolicy":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var makeLive = SelectedPlacementPolicy != "Live";
                        var intent = await _session!.SetPlacementPolicyAsync(entry.ObjectId, makeLive, cancellationToken);
                        if (intent is null) _status = $"Placement policy set to {(makeLive ? "Live" : "Pinned")} in the draft.";
                        else await FinishIntentAsync(intent, $"Placement policy set to {(makeLive ? "Live" : "Pinned")}.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.Find":
                        Find();
                        break;
                    case "9to1.Flow.ApplyPlacementLayout":
                        await ApplyPlacementLayoutAsync(cancellationToken);
                        break;
                    case "9to1.Flow.RefreshPlacements":
                        await RefreshPlacementsAsync(cancellationToken);
                        break;
                    case "9to1.Flow.SetCaption":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var intent = await _session!.SetCaptionAsync(entry.ObjectId, CaptionText, cancellationToken);
                        if (intent is null) _status = "Caption updated in the draft.";
                        else await FinishIntentAsync(intent, "Caption updated.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.ChangeSource":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var fresh = await host.AcquireSourcePlacementAsync(cancellationToken);
                        if (fresh is null || !host.CanReadSource(fresh))
                        {
                            _status = "No authorised replacement source is selected in this host.";
                            break;
                        }
                        var intent = await _session!.ChangeSourceAsync(entry.ObjectId, fresh, cancellationToken);
                        if (intent is null) _status = "Source changed in the draft; placement policy preserved.";
                        else await FinishIntentAsync(intent, "Source changed; placement policy preserved.", cancellationToken);
                        break;
                    }
                    case "9to1.Flow.ExportNative":
                    {
                        if (host.ExportBudget is not { } budget)
                        {
                            _status = "Native export unavailable: this host supplies no export byte budget.";
                            break;
                        }
                        TransferText = System.Text.Encoding.UTF8.GetString(
                            FlowArtifactCodec.Serialize(_session!.Artifact, budget));
                        _status = "Native Flow export ready in the transfer box.";
                        break;
                    }
                    case "9to1.Flow.ExportHtml":
                        TransferText = _session!.Artifact.ToHtml();
                        _status = "HTML export ready in the transfer box.";
                        break;
                    case "9to1.Flow.DuplicateBlock":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var intent = await _session!.DuplicateObjectAsync(entry.ObjectId, cancellationToken);
                        if (intent is null) _status = "Block duplicated in the draft. Save to keep this change.";
                        else await FinishIntentAsync(intent, "Block duplicated.", cancellationToken);
                        break;
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _status = error is UnauthorizedAccessException
                    ? "Access changed. Check your permissions before continuing."
                    : "The change could not be completed. Check the selection and try again.";
            }
            finally
            {
                if (before is not null && command is not ("9to1.Flow.New" or "9to1.Flow.Open"))
                    ObserveRevision(before, command);
            }
        }
        finally
        {
            _busy = false;
            try { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }
            finally { _operations.Release(); }
        }
    }


    // e.iv.1 Find in Flow: searches owned paragraph text (and other objects'
    // plain content) and jumps to the first match's outline position.
    private void Find()
    {
        var query = FindText.Trim();
        var matches = new List<int>();
        for (var index = 0; index < _session!.Artifact.Content.Objects.Count; index++)
        {
            var item = _session!.Artifact.Content.Objects[index];
            if (!CanRead(item) || _unavailablePlacements.ContainsKey(item.ObjectId) || !WorkTransfer.TextTypes.Contains(item.ObjectType)) continue;
            if (item.ObjectType == "text.paragraph" && item.SchemaVersion != 2) continue;
            var text = WorkTransfer.PlainText(HomeNotesSharedObjects.Read(item));
            if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) matches.Add(index);
        }
        FindSummary = matches.Count == 0
            ? $"No matches for \u201c{query}\u201d in this Flow."
            : $"{matches.Count} results for \u201c{query}\u201d; first shown.";
        if (matches.Count > 0)
        {
            SelectedOutlineIndex = matches[0];
            ReadLayout();
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private async Task ApplyPlacementLayoutAsync(CancellationToken cancellationToken)
    {
        var entry = Outline[SelectedOutlineIndex];
        static bool TryParse(string text, out double value) =>
            double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= 0;
        if (!TryParse(PlacementSpaceBeforeText, out var before) || !TryParse(PlacementSpaceAfterText, out var after))
        {
            _status = "Space before/after must be finite non-negative numbers. Your entries are kept.";
            return;
        }
        double? customWidth = null;
        if (SelectedPlacementWidthIndex == 2)
        {
            if (!TryParse(PlacementCustomWidthText, out var parsedCustom) || parsedCustom <= 0)
            {
                _status = "Custom width must be a positive finite number. Your entries are kept.";
                return;
            }
            customWidth = parsedCustom;
        }
        var intent = await _session!.SetPlacementLayoutAsync(entry.ObjectId,
            PlacementWidthModes[SelectedPlacementWidthIndex], customWidth, before, after, cancellationToken);
        if (intent is null) _status = "Placement layout updated in the draft.";
        else await FinishIntentAsync(intent, "Placement layout updated.", cancellationToken);
    }


    private async Task RefreshPlacementsAsync(CancellationToken cancellationToken)
    {
        _rendered = null;
        TransferText = FindSummary = "";
        var fresh = new List<HomeProductivityObject>();
        var skipped = 0;
        foreach (var item in _session!.Artifact.Content.Objects)
        {
            if (_session.Artifact.PlacementPolicy(item.ObjectId) != "Live") continue;
            var refreshed = await host.RefreshSourcePlacementAsync(item, cancellationToken);
            if (refreshed is null || refreshed.ObjectId != item.ObjectId || !host.CanReadSource(refreshed))
            {
                skipped++;
                // e.iii.7: keep the placed revision, caption and layout, and
                // label the outline entry with the host's placeholder reason.
                var reason = await host.DescribeUnavailablePlacementAsync(item, cancellationToken)
                     ?? "Source unavailable";
                _unavailablePlacements[item.ObjectId] = reason;
            }
            else
            {
                _unavailablePlacements.Remove(item.ObjectId);
                fresh.Add(refreshed);
            }
        }
        if (fresh.Count == 0)
        {
            _status = "No sources available to refresh.";
            return;
        }
        var intent = await _session.ReplacePlacedObjectsAsync(fresh, cancellationToken);
        if (intent is null) _status = $"Refreshed {fresh.Count} placement(s) in the draft.";
        else await FinishIntentAsync(intent, $"Refreshed {fresh.Count} placement(s) ({skipped} unavailable).", cancellationToken);
    }

    private async Task ReplaceSessionAsync(FlowOriginalFileSession session, CancellationToken cancellationToken)
    {
        var previous = _session;
        _session = session;
        _rendered = null;
        _lastIntent = null;
        Editing = true;
        EditedTitle = Title;
        _undo.Clear();
        _redo.Clear();
        TransferText = NewBlockText = FindText = FindSummary = "";
        _unavailablePlacements.Clear();
        SelectedOutlineIndex = Outline.Count > 0 ? 0 : -1;
        ReadLayout();
        if (previous is not null && !ReferenceEquals(previous, session))
            await previous.DisposeAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task SelectOutlineAsync(CancellationToken cancellationToken)
    {
        var session = _session!;
        var entry = Outline[SelectedOutlineIndex];
        var paragraph = session.Artifact.Content.Objects.Single(item => item.ObjectId == entry.ObjectId);
        var run = HomeNotesSharedObjects.Read(paragraph).Runs.FirstOrDefault()
            ?? throw new InvalidOperationException("The selected paragraph has no editable run.");
        await session.SelectRunAsync(entry.ObjectId, run.Id, cancellationToken);
        _outlineOpen = false;
        _status = "Editing paragraph in the shared editor. Save commits through Home review.";
        CaptionText = session.Artifact.CaptionOf(entry.ObjectId) ?? string.Empty;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var session = _session!;
        var intent = session.FileId is null
            ? await session.PrepareCreateAsync(cancellationToken)
            : await session.PrepareSaveAsync(cancellationToken);
        await FinishIntentAsync(intent,
            intent.IsCreate ? "Flow created in Files." : "Flow saved in Files.", cancellationToken);
    }

    private async Task FinishIntentAsync(FlowHomeFileIntent intent, string committedStatus, CancellationToken cancellationToken)
    {
        _lastIntent = intent;
        await _session!.ReviewAsync(intent, cancellationToken);
        var result = await _session.FinishAsync(intent, cancellationToken);
        DescribeResult(result, committedStatus);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var result = await _session!.FinishAsync(_lastIntent!, cancellationToken);
        DescribeResult(result, "Flow result confirmed in Files.");
    }

    private void DescribeResult(FlowOriginalOperationResult result, string success)
    {
        _lastIntent = _session!.PendingIntent;
        _status = result.Outcome switch
        {
            FlowOriginalOperationOutcome.Rejected => "Change declined. Your original is unchanged.",
            FlowOriginalOperationOutcome.Committed when _lastIntent is null => success,
            _ => "Awaiting confirmation from Home. Use Check result to continue."
        };
    }
}
