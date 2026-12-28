using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Work;

/// <summary>Snapshot of the active Work document captured directly from its live
/// editor or tab owner. No synthetic IDs or placeholder document text are invented.</summary>
internal sealed record WorkDocumentSnapshot(
    string App,
    string AppLabel,
    string DocumentId,
    string DocumentTitle,
    string DocumentRevision,
    string DocumentFormat,
    string DocumentContent,
    string SelectionKind,
    string SelectionId,
    string SelectionLabel,
    string SelectionExcerpt,
    bool HasLiveContent);

internal sealed record WorkEditCardRow(
    string EditId,
    string Description,
    string OriginalText,
    string ProposedText,
    string StateLabel,
    string PreservationSummary);

/// <summary>Editor-integrated Document Assistant for Write, Present, Boards, Canvas,
/// Flow, Decks and Forms (R-0018 / V10-REQ-00520). Backed exclusively by canonical
/// <see cref="IWorkDocumentContextService"/> via <see cref="V10WorkDocumentContextService"/>;
/// automatically hydrates context pills from the active editor document and selection.</summary>
internal sealed partial class WorkDocumentContextCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10WorkDocumentContextService? _service;
    private readonly Func<WorkDocumentSnapshot?>? _captureActiveDocument;
    private readonly CuiSceneHost _host;
    private WorkDocumentSnapshot? _snapshot;
    private WorkDocumentContextView? _activeContext;
    private WorkEditCardRow[] _edits = [];
    private string _editDescription = string.Empty;
    private string _originalText = string.Empty;
    private string _proposedText = string.Empty;
    private string _inspectionTitle = string.Empty;
    private string _inspectionDetail = string.Empty;
    private string _status = "Ready alongside your open document.";
    private bool _busy;
    private bool _disposed;

    public WorkDocumentContextCuiView(
        V10WorkDocumentContextService? service,
        Func<WorkDocumentSnapshot?>? captureActiveDocument = null,
        WorkChartReferences? charts = null, Action<Task>? retain = null)
    {
        _service = service;
        _charts = charts;
        _retainChartTask = retain;
        _captureActiveDocument = captureActiveDocument;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        registry.RegisterObjectRenderer("work.data-chart", _ => _plot);
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened()
    {
        _snapshot = null;
        RefreshFromActiveDocument(tryRestoreExisting: true);
    }
    public void OnActiveContextChanged() => RefreshFromActiveDocument(tryRestoreExisting: true);

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(WorkDocumentContextCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Work.DocumentContext.cui")
                ?? throw new InvalidDataException("The authored Document assistant CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "WorkDocumentContext.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene(
                    "work.document-context", "Document assistant", "Work",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception)
        {
            Status = "Document assistant could not start: " + exception.Message;
        }
    }

    private string Status { get => _status; set { _status = value; Notify(); } }
    private bool HasDocument => _snapshot is { App: not "data" };
    private bool ShowEmptyState => _snapshot is null;
    private bool HasActiveContext => _activeContext is not null;
    private bool NeedsStart => _snapshot is not null && _activeContext is null;
    private bool HasSelectionExcerpt => !string.IsNullOrWhiteSpace(_snapshot?.SelectionExcerpt);
    private bool HasEdits => _edits.Length > 0;
    private bool HasInspection => !string.IsNullOrEmpty(_inspectionTitle);
    private bool CanRefresh => !_busy && _captureActiveDocument is not null;
    private bool CanStart => !_busy && _service is not null && _snapshot is not null;
    private bool CanPropose => !_busy && _service is not null && _activeContext is not null
        && !string.IsNullOrWhiteSpace(_originalText) && !string.IsNullOrWhiteSpace(_proposedText);
    private bool CanContinueInSpaces => !_busy && _service is not null && _activeContext is not null;

    private string Subtitle => _snapshot is null
        ? "Write, Present, Boards, Canvas, Flow, Decks and Forms"
        : _activeContext is null
            ? $"Connected to {_snapshot.AppLabel}"
            : $"{_activeContext.AppLabel} · {FormatPosition(_activeContext.ConversationPosition)}";

    private static string FormatPosition(string? position)
    {
        if (string.IsNullOrWhiteSpace(position)) return "Review beside document";
        if (string.Equals(position, "beside-active-item", StringComparison.OrdinalIgnoreCase))
            return "Review beside document";
        var text = position.Replace('-', ' ').Replace('_', ' ').Trim();
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private void RefreshFromActiveDocument(bool tryRestoreExisting)
    {
        if (_disposed) return;
        var next = _captureActiveDocument?.Invoke();
        var docChanged = !string.Equals(_snapshot?.App, next?.App, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_snapshot?.DocumentId, next?.DocumentId, StringComparison.Ordinal)
            || next?.SelectionKind == "slide" && _snapshot != next;

        var refreshChart = ChartKey(_snapshot) != ChartKey(next) || !tryRestoreExisting;
        _snapshot = next;
        if (refreshChart) _ = StartChartAction("load");
        if (next?.App == "data")
        {
            _activeContext = null;
            _edits = [];
            _originalText = _proposedText = _inspectionTitle = _inspectionDetail = string.Empty;
            Status = next.SelectionId.Length == 0 ? "No saved chart selected." : next.SelectionLabel;
            return;
        }
        if (next is null)
        {
            _activeContext = null;
            _edits = [];
            _inspectionTitle = string.Empty;
            _inspectionDetail = string.Empty;
            _originalText = string.Empty;
            _proposedText = string.Empty;
            _status = "Open a document tab to attach context.";
            Notify();
            return;
        }

        if (docChanged)
        {
            _activeContext = null;
            _edits = [];
            _inspectionTitle = string.Empty;
            _inspectionDetail = string.Empty;
            _editDescription = string.Empty;
            _proposedText = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(next.SelectionExcerpt) && (docChanged || string.IsNullOrWhiteSpace(_originalText)))
            _originalText = next.SelectionExcerpt;
        else if ((docChanged || string.IsNullOrWhiteSpace(_originalText)) &&
            string.IsNullOrWhiteSpace(next.DocumentContent))
            _originalText = next.DocumentTitle;

        _status = _activeContext is null
            ? $"Attached to “{next.DocumentTitle}”. Start a review session to propose non-destructive edits."
            : $"Reviewing “{_activeContext.DocumentTitle}” beside your document.";
        Notify();

        if (tryRestoreExisting && docChanged && HasDocument && _service is not null)
            _ = TryOpenPersistedContextAsync(DeriveContextId(next));
    }

    private async Task TryOpenPersistedContextAsync(string contextId)
    {
        if (_service is null || _disposed) return;
        try
        {
            var view = await _service.OpenAsync(contextId);
            if (_disposed || _snapshot is null || DeriveContextId(_snapshot) != contextId) return;
            ApplyContextView(view);
            Status = $"Resumed saved review for “{view.DocumentTitle}”.";
        }
        catch
        {
            // No persisted context exists for this document yet — leave clean Start state.
        }
    }

    private void ApplyContextView(WorkDocumentContextView view)
    {
        _activeContext = view;
        _edits = view.ProposedEdits
            .Reverse()
            .Select(ToRow)
            .ToArray();
        Notify();
    }

    private static WorkEditCardRow ToRow(WorkDocumentEditView edit) => new(
        edit.EditId,
        edit.Description,
        edit.OriginalText,
        edit.ProposedText,
        string.IsNullOrWhiteSpace(edit.State) ? "Proposed" : Capitalise(edit.State),
        edit.PreservesSurroundingContent && edit.PreservesFormatting
            ? "Surrounding content and formatting preserved · non-destructive"
            : edit.Message);

    private static string Capitalise(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..].Replace('_', ' ');

    private static string DeriveContextId(WorkDocumentSnapshot doc)
    {
        // Preserve existing document review IDs. Present previously had only
        // tab metadata. Actual slide reviews belong to the exact text and slide.
        var key = doc.SelectionKind == "slide"
            ? $"{doc.App}:{doc.DocumentId}:{doc.SelectionId}:{doc.SelectionExcerpt}"
            : $"{doc.App}:{doc.DocumentId}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"work-{doc.App}-{Convert.ToHexStringLower(hash)[..12]}";
    }

    private static string TruncateText(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var compact = text.ReplaceLineEndings(" ").Trim();
        return compact.Length <= max ? compact : compact[..(max - 1)] + "…";
    }

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Work.EditDescription": _editDescription = text; Notify(); return true;
            case "Work.OriginalText": _originalText = text; Notify(); return true;
            case "Work.ProposedText": _proposedText = text; Notify(); return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Work.ShowCharts" => ChartKey(_snapshot) != null,
            "Work.ChartStatus" => _chartPanel.Status,
            "Work.ShowPlot" => _chartPanel.Image != null,
            "Work.ChartSource" => _snapshot?.App == "data" && _snapshot.SelectionId.Length != 0,
            "Work.CanCopyChart" => !_chartBusy && !_chartPanel.Disabled,
            "Work.CanDisable" => !_chartBusy && _chartPanel.CanCopy,
            "Work.CanEnable" => !_chartBusy && _chartPanel.Disabled,
            "Work.CanPasteChart" => !_chartBusy && _chartPanel.CanPaste,
            "Work.HasPlacement" => !_chartBusy && _chartPanel.Selected != null,
            "Work.Multiple" => !_chartBusy && _chartPanel.Multiple,
            "Work.Subtitle" => Subtitle,
            "Work.Status" => _status,
            "Work.ShowEmptyState" => ShowEmptyState,
            "Work.HasDocument" => HasDocument,
            "Work.HasActiveContext" => HasActiveContext,
            "Work.NeedsStart" => NeedsStart,
            "Work.AppLabel" => _snapshot?.AppLabel ?? string.Empty,
            "Work.DocumentTitle" => _snapshot?.DocumentTitle ?? string.Empty,
            "Work.DocumentRevisionLabel" => _snapshot?.DocumentRevision ?? string.Empty,
            "Work.SelectionLabel" => _snapshot?.SelectionLabel ?? "Whole document",
            "Work.SelectionExcerptPreview" => TruncateText(_snapshot?.SelectionExcerpt, 160),
            "Work.HasSelectionExcerpt" => HasSelectionExcerpt,
            "Work.EditDescription" => _editDescription,
            "Work.OriginalText" => _originalText,
            "Work.ProposedText" => _proposedText,
            "Work.CanRefresh" => CanRefresh,
            "Work.CanStart" => CanStart,
            "Work.CanPropose" => CanPropose,
            "Work.CanContinueInSpaces" => CanContinueInSpaces,
            "Work.HasInspection" => HasInspection,
            "Work.InspectionTitle" => _inspectionTitle,
            "Work.InspectionDetail" => _inspectionDetail,
            "Work.HasEdits" => HasEdits,
            "Work.EditsHeading" => $"PROPOSED EDITS ({_edits.Length})",
            "Work.Edits" => _edits,
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is WorkEditCardRow row)
        {
            value = path switch
            {
                "EditId" => row.EditId,
                "Description" => row.Description,
                "OriginalText" => row.OriginalText,
                "ProposedText" => row.ProposedText,
                "StateLabel" => row.StateLabel,
                "PreservationSummary" => row.PreservationSummary,
                _ => null
            };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "work.close" => true,
        var id when id.StartsWith("chart.", StringComparison.Ordinal) => !_chartBusy && ChartKey(_snapshot) != null,
        "work.refresh" => CanRefresh,
        "work.start" => CanStart,
        "work.propose-edit" => CanPropose,
        "work.inspect" => !_busy && _service is not null && _activeContext is not null,
        "work.continue-spaces" => CanContinueInSpaces,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command.StartsWith("chart.", StringComparison.Ordinal))
        {
            if (!_chartBusy) await StartChartAction(command[6..]);
            return;
        }
        if (command == "work.close")
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (command == "work.refresh")
        {
            RefreshFromActiveDocument(tryRestoreExisting: false);
            return;
        }
        if (_service is null)
        {
            Status = "Document assistant service is unavailable right now.";
            return;
        }

        _busy = true;
        Notify();
        try
        {
            if (command == "work.start" && _snapshot is { } doc)
            {
                var content = string.IsNullOrEmpty(doc.DocumentContent) ? doc.DocumentTitle : doc.DocumentContent;
                var selectionKind = doc.SelectionKind is "text" or "range" or "slide" or "objects" or "cards" ? doc.SelectionKind : "text";
                var excerpt = string.IsNullOrWhiteSpace(doc.SelectionExcerpt) ? content : doc.SelectionExcerpt;
                var request = new WorkDocumentContextStartRequest(
                    DeriveContextId(doc),
                    doc.App,
                    doc.DocumentId,
                    doc.DocumentTitle,
                    doc.DocumentRevision,
                    doc.DocumentFormat,
                    content,
                    new WorkDocumentSelection(
                        selectionKind,
                        doc.SelectionId,
                        doc.SelectionLabel,
                        doc.DocumentRevision,
                        excerpt));
                var view = await _service.StartAsync(request, token);
                ApplyContextView(view);
                Status = $"Review started beside “{view.DocumentTitle}”.";
            }
            else if (command == "work.propose-edit" && _activeContext is { } active)
            {
                var original = _originalText.Trim();
                var proposed = _proposedText.Trim();
                var description = string.IsNullOrWhiteSpace(_editDescription)
                    ? "Suggested wording update"
                    : _editDescription.Trim();
                var editId = $"edit-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var edit = await _service.ProposeEditAsync(
                    active.ContextId,
                    new WorkDocumentEditRequest(editId, description, original, proposed),
                    token);
                var updated = await _service.OpenAsync(active.ContextId, token);
                ApplyContextView(updated);
                _editDescription = string.Empty;
                _proposedText = string.Empty;
                Status = edit.PreservesSurroundingContent
                    ? "Proposed edit added to the review view. Original document is unchanged."
                    : "Proposed edit recorded for review.";
            }
            else if (command == "work.inspect" && _activeContext is { } inspectCtx)
            {
                var editId = parameter as string ?? _edits.FirstOrDefault()?.EditId;
                if (string.IsNullOrWhiteSpace(editId)) return;
                var inspection = await _service.InspectAtOriginalLocationAsync(inspectCtx.ContextId, editId, token);
                _inspectionTitle = $"Located in “{inspection.DocumentTitle}” ({inspection.OriginalLocation})";
                _inspectionDetail = $"{inspection.Selection.Label} · {inspection.ProposedEdit.Description}";
                Status = inspection.CanContinueInSpaces
                    ? "Verified at the original location. Ready to continue in Spaces."
                    : "Verified at the original location.";
            }
            else if (command == "work.continue-spaces" && _activeContext is { } continueCtx)
            {
                var view = await _service.ContinueInSpacesAsync(continueCtx.ContextId, token);
                ApplyContextView(view);
                Status = $"Conversation ready in Spaces with {view.ContextPills.Count} context pill(s).";
            }
        }
        catch (Exception exception)
        {
            Status = exception.Message;
        }
        finally
        {
            _busy = false;
            Notify();
        }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _chartLifetime?.Cancel();
        _plot.Root = null;
        _host.Dispose();
    }
}
