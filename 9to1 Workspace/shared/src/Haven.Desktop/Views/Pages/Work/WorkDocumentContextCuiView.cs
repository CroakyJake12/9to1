using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Work;

/// <summary>Renders authored WorkDocumentContext.cui through the real CUI scene host.
/// Active-item conversation and document/selection pills, non-destructive proposed
/// edits for editor/difference view, original-location inspection and Spaces
/// continuation are owned by canonical IWorkDocumentContextService.</summary>
internal sealed class WorkDocumentContextCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10WorkDocumentContextService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _contextId = "work-ctx-1", _app = "write", _documentId = "doc-1", _documentTitle = "Synthetic document", _documentRevision = "rev-1", _documentFormat = "markdown", _documentContent = "Synthetic paragraph with selected synthetic text for non-destructive editing.";
    private string _selectionKind = "text", _selectionId = "sel-1", _selectionLabel = "Synthetic selection", _selectionRevision = "rev-1", _selectionExcerpt = "selected synthetic text";
    private string _editId = "edit-1", _editDescription = "Tighten synthetic sentence", _originalText = "selected synthetic text", _proposedText = "refined synthetic text";
    private string _contextMessage = "No Work document context started yet.", _editMessage = "No proposed edit yet. Document content is never overwritten by the proposal.", _inspectionMessage = "No original-location inspection yet.", _status = "Synthetic-only Work document context. No real document, editor or Spaces conversation is modified.";

    public WorkDocumentContextCuiView(V10WorkDocumentContextService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(WorkDocumentContextCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Work.DocumentContext.cui")
                ?? throw new InvalidDataException("The authored Work document-context CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "WorkDocumentContext.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("work.document-context", "Work document content", "Work", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Work context unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Work document content (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string ContextId { get => _contextId; set { _contextId = value; Notify(); } }
    public string App { get => _app; set { _app = value; Notify(); } }
    public string DocumentId { get => _documentId; set { _documentId = value; Notify(); } }
    public string DocumentTitle { get => _documentTitle; set { _documentTitle = value; Notify(); } }
    public string DocumentRevision { get => _documentRevision; set { _documentRevision = value; Notify(); } }
    public string DocumentFormat { get => _documentFormat; set { _documentFormat = value; Notify(); } }
    public string DocumentContent { get => _documentContent; set { _documentContent = value; Notify(); } }
    public string SelectionKind { get => _selectionKind; set { _selectionKind = value; Notify(); } }
    public string SelectionId { get => _selectionId; set { _selectionId = value; Notify(); } }
    public string SelectionLabel { get => _selectionLabel; set { _selectionLabel = value; Notify(); } }
    public string SelectionRevision { get => _selectionRevision; set { _selectionRevision = value; Notify(); } }
    public string SelectionExcerpt { get => _selectionExcerpt; set { _selectionExcerpt = value; Notify(); } }
    public string EditId { get => _editId; set { _editId = value; Notify(); } }
    public string EditDescription { get => _editDescription; set { _editDescription = value; Notify(); } }
    public string OriginalText { get => _originalText; set { _originalText = value; Notify(); } }
    public string ProposedText { get => _proposedText; set { _proposedText = value; Notify(); } }
    public string ContextMessage { get => _contextMessage; private set { _contextMessage = value; Notify(); } }
    public string EditMessage { get => _editMessage; private set { _editMessage = value; Notify(); } }
    public string InspectionMessage { get => _inspectionMessage; private set { _inspectionMessage = value; Notify(); } }
    public bool CanStart => _service is not null && ContextId.Trim().Length > 0 && DocumentId.Trim().Length > 0;
    public bool CanOpen => _service is not null && ContextId.Trim().Length > 0;
    public bool CanEdit => _service is not null && ContextId.Trim().Length > 0 && EditId.Trim().Length > 0;
    public bool CanInspect => _service is not null && ContextId.Trim().Length > 0 && EditId.Trim().Length > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Work.ContextId": ContextId = text; return true;
            case "Work.App": App = text; return true;
            case "Work.DocumentId": DocumentId = text; return true;
            case "Work.DocumentTitle": DocumentTitle = text; return true;
            case "Work.DocumentRevision": DocumentRevision = text; return true;
            case "Work.DocumentFormat": DocumentFormat = text; return true;
            case "Work.DocumentContent": DocumentContent = text; return true;
            case "Work.SelectionKind": SelectionKind = text; return true;
            case "Work.SelectionId": SelectionId = text; return true;
            case "Work.SelectionLabel": SelectionLabel = text; return true;
            case "Work.SelectionRevision": SelectionRevision = text; return true;
            case "Work.SelectionExcerpt": SelectionExcerpt = text; return true;
            case "Work.EditId": EditId = text; return true;
            case "Work.EditDescription": EditDescription = text; return true;
            case "Work.OriginalText": OriginalText = text; return true;
            case "Work.ProposedText": ProposedText = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Work.PanelOpen" => PanelOpen,
            "Work.Title" => Title,
            "Work.Status" => Status,
            "Work.ContextId" => ContextId,
            "Work.App" => App,
            "Work.DocumentId" => DocumentId,
            "Work.DocumentTitle" => DocumentTitle,
            "Work.DocumentRevision" => DocumentRevision,
            "Work.DocumentFormat" => DocumentFormat,
            "Work.DocumentContent" => DocumentContent,
            "Work.SelectionKind" => SelectionKind,
            "Work.SelectionId" => SelectionId,
            "Work.SelectionLabel" => SelectionLabel,
            "Work.SelectionRevision" => SelectionRevision,
            "Work.SelectionExcerpt" => SelectionExcerpt,
            "Work.EditId" => EditId,
            "Work.EditDescription" => EditDescription,
            "Work.OriginalText" => OriginalText,
            "Work.ProposedText" => ProposedText,
            "Work.ContextMessage" => ContextMessage,
            "Work.EditMessage" => EditMessage,
            "Work.InspectionMessage" => InspectionMessage,
            "Work.CanStart" => CanStart,
            "Work.CanOpen" => CanOpen,
            "Work.CanEdit" => CanEdit,
            "Work.CanInspect" => CanInspect,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "work.toggle" or "work.close" => true,
        "work.start" => CanStart,
        "work.open" => CanOpen,
        "work.propose-edit" => CanEdit,
        "work.inspect" or "work.continue-spaces" => CanInspect,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical Work document-context service is not bound."; return; }
        try
        {
            if (command == "work.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "work.close") { PanelOpen = false; return; }
            var id = ContextId.Trim();
            if (command == "work.start")
            {
                var view = await _service.StartAsync(new WorkDocumentContextStartRequest(id, App.Trim(), DocumentId.Trim(), DocumentTitle.Trim(), DocumentRevision.Trim(), DocumentFormat.Trim(), DocumentContent,
                    new WorkDocumentSelection(SelectionKind.Trim(), SelectionId.Trim(), SelectionLabel.Trim(), SelectionRevision.Trim(), SelectionExcerpt, null)), token);
                ContextMessage = $"{view.AppLabel} · conversation {view.ConversationId} · {view.ConversationPosition} · pills: document {view.DocumentId}@{view.DocumentRevision} and {view.Selection.Kind} {view.Selection.Label}@{view.Selection.Revision}\n{view.Message}";
                Status = "Started a synthetic Work document context beside the active item; context pills identify the document and selection, and no real document was changed.";
            }
            else if (command == "work.open")
            {
                var view = await _service.OpenAsync(id, token);
                ContextMessage = $"{view.AppLabel} · conversation {view.ConversationId} · document {view.DocumentTitle} ({view.DocumentId}@{view.DocumentRevision}, {view.DocumentFormat}) · selection {view.Selection.Kind} {view.Selection.Label}@{view.Selection.Revision} · edits {view.ProposedEdits.Count}\n{view.Message}";
                Status = "Opened the persisted synthetic Work document context with document and selection pills.";
            }
            else if (command == "work.propose-edit")
            {
                var edit = await _service.ProposeEditAsync(id, new WorkDocumentEditRequest(EditId.Trim(), EditDescription.Trim(), OriginalText.Trim(), ProposedText.Trim()), token);
                EditMessage = $"{edit.EditId} · {edit.Description} · state {edit.State} · in editor {edit.AppearsInEditor} · in difference view {edit.AppearsInDifferenceView} · surrounding preserved {edit.PreservesSurroundingContent} · formatting preserved {edit.PreservesFormatting}\nDiff: {edit.Difference}\nOriginal: {edit.OriginalText}\nProposed: {edit.ProposedText}";
                Status = "Proposed a non-destructive edit appearing in editor and difference view; the real document is not overwritten.";
            }
            else if (command == "work.inspect")
            {
                var inspection = await _service.InspectAtOriginalLocationAsync(id, EditId.Trim(), token);
                InspectionMessage = $"{inspection.DocumentTitle} · {inspection.OriginalLocation} · selection {inspection.Selection.Kind} {inspection.Selection.Label}@{inspection.Selection.Revision} · proposed edit {inspection.ProposedEdit.EditId} · can continue in Spaces: {inspection.CanContinueInSpaces}\n{inspection.Message}";
                Status = "Inspected the proposed edit at its original location; the same conversation remains available in Spaces.";
            }
            else if (command == "work.continue-spaces")
            {
                var view = await _service.ContinueInSpacesAsync(id, token);
                ContextMessage = $"{view.AppLabel} · conversation {view.ConversationId} · {view.ConversationPosition} · continued with {view.ContextPills.Count} pill(s)\n{view.Message}";
                Status = "Continued the same synthetic Work conversation in Spaces; no real Spaces conversation was changed.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
