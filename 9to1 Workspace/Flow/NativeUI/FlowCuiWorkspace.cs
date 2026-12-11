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
    Action<Action> originalSource) : IFlowCuiHost
{
    public FlowArtifactByteBudget? ExportBudget => budget;
    public async Task<FlowOriginalFileSession> CreateBlankAsync(string title, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return await factory.CreateDraftAsync(FlowArtifact.CreateBlank(title), budget,
            presentationLifetime, originalSource, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FlowOriginalFileSession?> OpenSelectedAsync(CancellationToken cancellationToken)
    {
        if (await selection(cancellationToken).ConfigureAwait(false) is not { } current) return null;
        return await factory.OpenAsync(current.FileId, current.Revision, current.StoreId, budget,
            presentationLifetime, originalSource, cancellationToken).ConfigureAwait(false);
    }
}

public sealed record FlowOutlineEntry(Guid ObjectId, string Label, string Kind, bool IsTextParagraphV2);

/// <summary>
/// s8.B.e Flow workspace: header/New/Open, outline of the session's owned
/// objects, paragraph-run selection into the shared Notes editor session,
/// and the reviewed Create/Save/Reconcile pipeline. Insert/reorder of
/// owned blocks is not exposed because the session owner has no such
/// operation yet — the outline honestly lists what exists instead of
/// simulating composition edits.
/// </summary>
public sealed class FlowCuiWorkspace(IFlowCuiHost host) : ICuiWritableBindingContext,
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
        : _session.FileId is null ? "Unsaved draft" : "Saved in Files";
    public bool CanNew => !_busy;
    public bool CanOpen => !_busy;
    public bool CanSave => !_busy && _session is not null && _session.Editor is not null;
    public bool CanCreate => !_busy && _session is not null && _session.FileId is null;
    public bool CanReconcile => !_busy && _lastIntent is not null;
    public string NewBlockText { get; private set; } = string.Empty;
    public bool CanInsertBlock => !_busy && _session is not null;
    public bool CanMoveBlock => !_busy && _session is not null && SelectedOutlineIndex >= 0;
    public bool CanMoveBlockUp => CanMoveBlock && SelectedOutlineIndex > 0;
    public bool CanMoveBlockDown => CanMoveBlock && SelectedOutlineIndex < Outline.Count - 1;
    public bool CanDuplicateBlock => CanMoveBlock;
    public bool CanInsertPlacement => !_busy && _session is not null;
    public bool CanTogglePlacement => CanMoveBlock && SelectedPlacementPolicy is not null;
    public string? SelectedPlacementPolicy => SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
        && _session is not null
        ? _session.Artifact.PlacementPolicy(Outline[SelectedOutlineIndex].ObjectId) : null;
    public string FindText { get; private set; } = string.Empty;
    public string TransferText { get; private set; } = string.Empty;
    public bool CanExport => !_busy && _session is not null;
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
    public bool CanChangeSource => CanTogglePlacement;
    public bool CanRefreshPlacements => !_busy && _session is not null
        && Outline.Any(entry => entry.ObjectId is { } id && _session.Artifact.PlacementPolicy(id) is not null);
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

    private static IReadOnlyList<FlowOutlineEntry> OutlineOf(FlowArtifact artifact,
        IReadOnlyDictionary<Guid, string>? unavailable = null)
    {
        var entries = new List<FlowOutlineEntry>();
        foreach (var item in artifact.Content.Objects)
        {
            var isParagraph = item.ObjectType == "text.paragraph" && item.SchemaVersion == 2;
            var label = item.ObjectType;
            if (isParagraph)
            {
                try
                {
                    var block = HomeNotesSharedObjects.Read(item);
                    var text = block.PlainText.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    label = text.Length == 0 ? "Paragraph (empty)" : text.Length <= 48 ? text : text[..45] + "…";
                }
                catch (Exception) { label = "Paragraph"; }
            }
            var caption = artifact.CaptionOf(item.ObjectId);
            if (!string.IsNullOrWhiteSpace(caption)) label += $" \u00b7 {caption}";
            // e.iii.7 placeholder: the placed revision and its caption/layout
            // stay, but the outline names the unavailable source honestly.
            if (unavailable is not null && unavailable.TryGetValue(item.ObjectId, out var reason))
                label = $"{reason} \u2014 {label}";
            entries.Add(new FlowOutlineEntry(item.ObjectId, label, item.ObjectType, isParagraph));
        }
        return entries;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Title" => Title,
            "Status" => Status,
            "SaveStateLabel" => SaveStateLabel,
            "CanNew" => CanNew,
            "CanOpen" => CanOpen,
            "CanSave" => CanSave,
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
            "TransferText" => TransferText, "CanExport" => CanExport,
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
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return true;
        }
        return false;
    }

    public bool? IsActionAvailable(string action) => !_busy && action switch
    {
        "9to1.Flow.New" => CanNew,
        "9to1.Flow.Open" => CanOpen,
        "9to1.Flow.SelectOutline" => _session is not null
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
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _busy = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            try
            {
                switch (command)
                {
                    case "9to1.Flow.New":
                        await ReplaceSessionAsync(
                            await host.CreateBlankAsync("Untitled Flow", cancellationToken).ConfigureAwait(false),
                            cancellationToken).ConfigureAwait(false);
                        _status = "New Flow draft created. Select its paragraph, edit, then Create to save in Files.";
                        break;
                    case "9to1.Flow.Open":
                    {
                        var opened = await host.OpenSelectedAsync(cancellationToken).ConfigureAwait(false);
                        if (opened is null)
                        {
                            _status = "No Flow is selected in Files. Select a .9to1flow file, then Open.";
                            break;
                        }
                        await ReplaceSessionAsync(opened, cancellationToken).ConfigureAwait(false);
                        _status = $"Opened {_session!.Artifact.Title}.";
                        break;
                    }
                    case "9to1.Flow.SelectOutline":
                        await SelectOutlineAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.Save":
                        await SaveAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.Reconcile":
                        await ReconcileAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.InsertParagraph":
                    {
                        var afterId = SelectedOutlineIndex >= 0 && SelectedOutlineIndex < Outline.Count
                            ? Outline[SelectedOutlineIndex].ObjectId : (Guid?)null;
                        var intent = await _session!.InsertParagraphAfterAsync(afterId, NewBlockText, cancellationToken).ConfigureAwait(false);
                        if (intent is null) _status = "Paragraph inserted in the draft. Create/Save commits it.";
                        else await FinishIntentAsync(intent, "Paragraph inserted.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case "9to1.Flow.MoveBlockUp":
                    case "9to1.Flow.MoveBlockDown":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var destination = SelectedOutlineIndex + (command.EndsWith("Up", StringComparison.Ordinal) ? -1 : 1);
                        var intent = await _session!.MoveObjectAsync(entry.ObjectId, destination, cancellationToken).ConfigureAwait(false);
                        SelectedOutlineIndex = Math.Clamp(destination, 0, Math.Max(0, Outline.Count - 1));
                        if (intent is null) _status = "Block moved in the draft. Create/Save commits it.";
                        else await FinishIntentAsync(intent, "Block moved.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case "9to1.Flow.InsertPlacement":
                    {
                        var sourceObject = await host.AcquireSourcePlacementAsync(cancellationToken).ConfigureAwait(false);
                        if (sourceObject is null)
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
                        var insertIntent = await _session!.InsertSourceObjectAsync(stamped, afterId, cancellationToken).ConfigureAwait(false);
                        if (insertIntent is null) _status = "Source placement inserted in the draft (Pinned by default).";
                        else await FinishIntentAsync(insertIntent, "Source placement inserted.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case "9to1.Flow.TogglePlacementPolicy":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var makeLive = SelectedPlacementPolicy != "Live";
                        var intent = await _session!.SetPlacementPolicyAsync(entry.ObjectId, makeLive, cancellationToken).ConfigureAwait(false);
                        if (intent is null) _status = $"Placement policy set to {(makeLive ? "Live" : "Pinned")} in the draft.";
                        else await FinishIntentAsync(intent, $"Placement policy set to {(makeLive ? "Live" : "Pinned")}.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case "9to1.Flow.Find":
                        await FindAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.ApplyPlacementLayout":
                        await ApplyPlacementLayoutAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.RefreshPlacements":
                        await RefreshPlacementsAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "9to1.Flow.SetCaption":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var intent = await _session!.SetCaptionAsync(entry.ObjectId, CaptionText, cancellationToken).ConfigureAwait(false);
                        if (intent is null) _status = "Caption updated in the draft.";
                        else await FinishIntentAsync(intent, "Caption updated.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case "9to1.Flow.ChangeSource":
                    {
                        var entry = Outline[SelectedOutlineIndex];
                        var fresh = await host.AcquireSourcePlacementAsync(cancellationToken).ConfigureAwait(false);
                        if (fresh is null)
                        {
                            _status = "No authorised replacement source is selected in this host.";
                            break;
                        }
                        var intent = await _session!.ChangeSourceAsync(entry.ObjectId, fresh, cancellationToken).ConfigureAwait(false);
                        if (intent is null) _status = "Source changed in the draft; placement policy preserved.";
                        else await FinishIntentAsync(intent, "Source changed; placement policy preserved.", cancellationToken).ConfigureAwait(false);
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
                        var intent = await _session!.DuplicateObjectAsync(entry.ObjectId, cancellationToken).ConfigureAwait(false);
                        if (intent is null) _status = "Block duplicated in the draft. Create/Save commits it.";
                        else await FinishIntentAsync(intent, "Block duplicated.", cancellationToken).ConfigureAwait(false);
                        break;
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _status = "Flow action could not complete: " + error.Message;
            }
        }
        finally
        {
            _busy = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            _operations.Release();
        }
    }


    // e.iv.1 Find in Flow: searches owned paragraph text (and other objects'
    // plain content) and jumps to the first match's outline position.
    private async Task FindAsync(CancellationToken cancellationToken)
    {
        var query = FindText.Trim();
        var matches = new List<int>();
        for (var index = 0; index < Outline.Count; index++)
        {
            var item = _session!.Artifact.Content.Objects[index];
            var text = item.ObjectType == "text.paragraph" && item.SchemaVersion == 2
                ? HomeNotesSharedObjects.Read(item).PlainText
                : item.Content.GetRawText();
            if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) matches.Add(index);
        }
        FindSummary = matches.Count == 0
            ? $"No matches for \\u201c{query}\\u201d in this Flow."
            : $"{matches.Count} match(es) for \\u201c{query}\\u201d; first shown.";
        if (matches.Count > 0)
        {
            SelectedOutlineIndex = matches[0];
            if (Outline[SelectedOutlineIndex].IsTextParagraphV2)
                await SelectOutlineAsync(cancellationToken).ConfigureAwait(false);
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
            PlacementWidthModes[SelectedPlacementWidthIndex], customWidth, before, after, cancellationToken)
            .ConfigureAwait(false);
        if (intent is null) _status = "Placement layout updated in the draft.";
        else await FinishIntentAsync(intent, "Placement layout updated.", cancellationToken).ConfigureAwait(false);
    }


    private async Task RefreshPlacementsAsync(CancellationToken cancellationToken)
    {
        var fresh = new List<HomeProductivityObject>();
        var skipped = 0;
        foreach (var item in _session!.Artifact.Content.Objects)
        {
            if (_session.Artifact.PlacementPolicy(item.ObjectId) is null) continue;
            var refreshed = await host.RefreshSourcePlacementAsync(item, cancellationToken).ConfigureAwait(false);
            if (refreshed is null)
            {
                skipped++;
                // e.iii.7: keep the placed revision, caption and layout, and
                // label the outline entry with the host's placeholder reason.
                var reason = await host.DescribeUnavailablePlacementAsync(item, cancellationToken)
                    .ConfigureAwait(false) ?? "Source unavailable";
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
            _status = "No placements refreshed: the host source is unavailable for them. Placed revisions are unchanged.";
            return;
        }
        var intent = await _session.ReplacePlacedObjectsAsync(fresh, cancellationToken).ConfigureAwait(false);
        if (intent is null) _status = $"Refreshed {fresh.Count} placement(s) in the draft.";
        else await FinishIntentAsync(intent, $"Refreshed {fresh.Count} placement(s) ({skipped} unavailable kept pinned).", cancellationToken).ConfigureAwait(false);
    }

    private async Task ReplaceSessionAsync(FlowOriginalFileSession session, CancellationToken cancellationToken)
    {
        var previous = _session;
        _session = session;
        _lastIntent = null;
        _unavailablePlacements.Clear();
        SelectedOutlineIndex = Outline.Count > 0 ? 0 : -1;
        if (previous is not null && !ReferenceEquals(previous, session))
            await previous.DisposeAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task SelectOutlineAsync(CancellationToken cancellationToken)
    {
        var session = _session!;
        var entry = Outline[SelectedOutlineIndex];
        var paragraph = session.Artifact.Content.Objects.Single(item => item.ObjectId == entry.ObjectId);
        var run = HomeNotesSharedObjects.Read(paragraph).Runs.FirstOrDefault()
            ?? throw new InvalidOperationException("The selected paragraph has no editable run.");
        await session.SelectRunAsync(entry.ObjectId, run.Id, cancellationToken).ConfigureAwait(false);
        _status = "Editing paragraph in the shared editor. Save commits through Home review.";
        CaptionText = session.Artifact.CaptionOf(entry.ObjectId) ?? string.Empty;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var session = _session!;
        var intent = session.FileId is null
            ? await session.PrepareCreateAsync(cancellationToken).ConfigureAwait(false)
            : await session.PrepareSaveAsync(cancellationToken).ConfigureAwait(false);
        await FinishIntentAsync(intent,
            intent.IsCreate ? "Flow created in Files." : "Flow saved in Files.", cancellationToken).ConfigureAwait(false);
    }

    private async Task FinishIntentAsync(FlowHomeFileIntent intent, string committedStatus, CancellationToken cancellationToken)
    {
        _lastIntent = intent;
        await _session!.ReviewAsync(intent, cancellationToken).ConfigureAwait(false);
        var result = await _session.FinishAsync(intent, cancellationToken).ConfigureAwait(false);
        _status = result.Outcome == FlowOriginalOperationOutcome.Committed
            ? committedStatus
            : $"Flow {(intent.IsCreate ? "create" : "save")} needs reconciliation: {result.Code}. Use Check result.";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var result = await _session!.ReconcileAsync(_lastIntent!, cancellationToken).ConfigureAwait(false);
        _status = result.Outcome == FlowOriginalOperationOutcome.Committed
            ? "Flow result confirmed in Files."
            : $"Flow result still unresolved: {result.Code}.";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
