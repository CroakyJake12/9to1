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

namespace Haven.Desktop.Views.Pages.Outputs;

/// <summary>Renders authored EditableOutputs.cui through the real CUI scene host.
/// Native result structure, output card artifact distinctions, claim evidence
/// links and multi-item change tracking are owned by canonical
/// IEditableOutputService.</summary>
internal sealed class EditableOutputsCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10EditableOutputService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _outputId = "output-1", _taskId = "task-1", _nativeApp = "write", _resultTitle = "Synthetic report", _nativeItemReference = "synthetic://write/report-1", _nativeFormat = "markdown";
    private string _objectsSpec = "obj-1|heading|Overview;obj-2|paragraph|Summary claim", _sectionsSpec = "sec-1|Summary|obj-1,obj-2", _relationshipsSpec = "rel-1|contains|obj-1|obj-2";
    private string _previewSpec = "synthetic://preview/report-1|png|Preview", _exportSpec = "synthetic://export/report-1.pdf|pdf|Exported PDF", _sharedSpec = "synthetic://shared/report-1|json|Shared version";
    private string _linkId = "claim-1", _claimKind = "source", _claimText = "Revenue grew 12% in the synthetic report", _claimTarget = "synthetic://source/finance-1", _claimStatus = "linked", _claimLimitation = "";
    private string _changeSetId = "change-1", _changeTaskId = "task-1", _changeTitle = "Synthetic related changes", _changeItemsSpec = "item-1|note|Update intro|synthetic://doc/1;item-2|field|Update total|synthetic://sheet/1!B2;item-3|layout|Adjust layout|synthetic://slides/1";
    private string _changeItemId = "item-1", _changeState = "completed", _changeResultReference = "synthetic://doc/1/rev-2", _changeFailureReason = "";
    private string _status = "Synthetic-only editable outputs and change review. No real document, file, export or shared version is changed.";
    private string _cardMessage = "No editable output opened yet.", _claimMessage = "No claim linked yet.", _changeMessage = "No multi-item change task started yet.";

    public EditableOutputsCuiView(V10EditableOutputService? service)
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
            using var stream = typeof(EditableOutputsCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Outputs.EditableOutputs.cui")
                ?? throw new InvalidDataException("The authored editable-outputs CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "EditableOutputs.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("outputs.editable", "Editable outputs and change review", "Outputs", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Outputs unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Editable outputs and change review (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string OutputId { get => _outputId; set { _outputId = value; Notify(); } }
    public string TaskId { get => _taskId; set { _taskId = value; Notify(); } }
    public string NativeApp { get => _nativeApp; set { _nativeApp = value; Notify(); } }
    public string ResultTitle { get => _resultTitle; set { _resultTitle = value; Notify(); } }
    public string NativeItemReference { get => _nativeItemReference; set { _nativeItemReference = value; Notify(); } }
    public string NativeFormat { get => _nativeFormat; set { _nativeFormat = value; Notify(); } }
    public string ObjectsSpec { get => _objectsSpec; set { _objectsSpec = value; Notify(); } }
    public string SectionsSpec { get => _sectionsSpec; set { _sectionsSpec = value; Notify(); } }
    public string RelationshipsSpec { get => _relationshipsSpec; set { _relationshipsSpec = value; Notify(); } }
    public string PreviewSpec { get => _previewSpec; set { _previewSpec = value; Notify(); } }
    public string ExportSpec { get => _exportSpec; set { _exportSpec = value; Notify(); } }
    public string SharedSpec { get => _sharedSpec; set { _sharedSpec = value; Notify(); } }
    public string LinkId { get => _linkId; set { _linkId = value; Notify(); } }
    public string ClaimKind { get => _claimKind; set { _claimKind = value; Notify(); } }
    public string ClaimText { get => _claimText; set { _claimText = value; Notify(); } }
    public string ClaimTarget { get => _claimTarget; set { _claimTarget = value; Notify(); } }
    public string ClaimStatus { get => _claimStatus; set { _claimStatus = value; Notify(); } }
    public string ClaimLimitation { get => _claimLimitation; set { _claimLimitation = value; Notify(); } }
    public string ChangeSetId { get => _changeSetId; set { _changeSetId = value; Notify(); } }
    public string ChangeTaskId { get => _changeTaskId; set { _changeTaskId = value; Notify(); } }
    public string ChangeTitle { get => _changeTitle; set { _changeTitle = value; Notify(); } }
    public string ChangeItemsSpec { get => _changeItemsSpec; set { _changeItemsSpec = value; Notify(); } }
    public string ChangeItemId { get => _changeItemId; set { _changeItemId = value; Notify(); } }
    public string ChangeState { get => _changeState; set { _changeState = value; Notify(); } }
    public string ChangeResultReference { get => _changeResultReference; set { _changeResultReference = value; Notify(); } }
    public string ChangeFailureReason { get => _changeFailureReason; set { _changeFailureReason = value; Notify(); } }
    public string CardMessage { get => _cardMessage; private set { _cardMessage = value; Notify(); } }
    public string ClaimMessage { get => _claimMessage; private set { _claimMessage = value; Notify(); } }
    public string ChangeMessage { get => _changeMessage; private set { _changeMessage = value; Notify(); } }
    public bool CanOpenResult => _service is not null && OutputId.Trim().Length > 0 && NativeApp.Trim().Length > 0 && NativeItemReference.Trim().Length > 0;
    public bool CanOpenCard => _service is not null && OutputId.Trim().Length > 0;
    public bool CanLinkClaim => _service is not null && OutputId.Trim().Length > 0 && LinkId.Trim().Length > 0;
    public bool CanStartChanges => _service is not null && ChangeSetId.Trim().Length > 0 && ChangeItemsSpec.Trim().Length > 0;
    public bool CanOpenChanges => _service is not null && ChangeSetId.Trim().Length > 0;
    public bool CanRecordChange => _service is not null && ChangeSetId.Trim().Length > 0 && ChangeItemId.Trim().Length > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Outputs.OutputId": OutputId = text; return true;
            case "Outputs.TaskId": TaskId = text; return true;
            case "Outputs.NativeApp": NativeApp = text; return true;
            case "Outputs.ResultTitle": ResultTitle = text; return true;
            case "Outputs.NativeItemReference": NativeItemReference = text; return true;
            case "Outputs.NativeFormat": NativeFormat = text; return true;
            case "Outputs.ObjectsSpec": ObjectsSpec = text; return true;
            case "Outputs.SectionsSpec": SectionsSpec = text; return true;
            case "Outputs.RelationshipsSpec": RelationshipsSpec = text; return true;
            case "Outputs.PreviewSpec": PreviewSpec = text; return true;
            case "Outputs.ExportSpec": ExportSpec = text; return true;
            case "Outputs.SharedSpec": SharedSpec = text; return true;
            case "Outputs.LinkId": LinkId = text; return true;
            case "Outputs.ClaimKind": ClaimKind = text; return true;
            case "Outputs.ClaimText": ClaimText = text; return true;
            case "Outputs.ClaimTarget": ClaimTarget = text; return true;
            case "Outputs.ClaimStatus": ClaimStatus = text; return true;
            case "Outputs.ClaimLimitation": ClaimLimitation = text; return true;
            case "Outputs.ChangeSetId": ChangeSetId = text; return true;
            case "Outputs.ChangeTaskId": ChangeTaskId = text; return true;
            case "Outputs.ChangeTitle": ChangeTitle = text; return true;
            case "Outputs.ChangeItemsSpec": ChangeItemsSpec = text; return true;
            case "Outputs.ChangeItemId": ChangeItemId = text; return true;
            case "Outputs.ChangeState": ChangeState = text; return true;
            case "Outputs.ChangeResultReference": ChangeResultReference = text; return true;
            case "Outputs.ChangeFailureReason": ChangeFailureReason = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Outputs.PanelOpen" => PanelOpen,
            "Outputs.Title" => Title,
            "Outputs.Status" => Status,
            "Outputs.OutputId" => OutputId,
            "Outputs.TaskId" => TaskId,
            "Outputs.NativeApp" => NativeApp,
            "Outputs.ResultTitle" => ResultTitle,
            "Outputs.NativeItemReference" => NativeItemReference,
            "Outputs.NativeFormat" => NativeFormat,
            "Outputs.ObjectsSpec" => ObjectsSpec,
            "Outputs.SectionsSpec" => SectionsSpec,
            "Outputs.RelationshipsSpec" => RelationshipsSpec,
            "Outputs.PreviewSpec" => PreviewSpec,
            "Outputs.ExportSpec" => ExportSpec,
            "Outputs.SharedSpec" => SharedSpec,
            "Outputs.LinkId" => LinkId,
            "Outputs.ClaimKind" => ClaimKind,
            "Outputs.ClaimText" => ClaimText,
            "Outputs.ClaimTarget" => ClaimTarget,
            "Outputs.ClaimStatus" => ClaimStatus,
            "Outputs.ClaimLimitation" => ClaimLimitation,
            "Outputs.ChangeSetId" => ChangeSetId,
            "Outputs.ChangeTaskId" => ChangeTaskId,
            "Outputs.ChangeTitle" => ChangeTitle,
            "Outputs.ChangeItemsSpec" => ChangeItemsSpec,
            "Outputs.ChangeItemId" => ChangeItemId,
            "Outputs.ChangeState" => ChangeState,
            "Outputs.ChangeResultReference" => ChangeResultReference,
            "Outputs.ChangeFailureReason" => ChangeFailureReason,
            "Outputs.CardMessage" => CardMessage,
            "Outputs.ClaimMessage" => ClaimMessage,
            "Outputs.ChangeMessage" => ChangeMessage,
            "Outputs.CanOpenResult" => CanOpenResult,
            "Outputs.CanOpenCard" => CanOpenCard,
            "Outputs.CanLinkClaim" => CanLinkClaim,
            "Outputs.CanStartChanges" => CanStartChanges,
            "Outputs.CanOpenChanges" => CanOpenChanges,
            "Outputs.CanRecordChange" => CanRecordChange,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "outputs.toggle" or "outputs.close" => true,
        "outputs.open-result" => CanOpenResult,
        "outputs.open-card" => CanOpenCard,
        "outputs.link-claim" => CanLinkClaim,
        "outputs.start-changes" => CanStartChanges,
        "outputs.open-changes" => CanOpenChanges,
        "outputs.record-change" => CanRecordChange,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical editable-output service is not bound."; return; }
        try
        {
            if (command == "outputs.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "outputs.close") { PanelOpen = false; return; }
            var id = OutputId.Trim();
            if (command == "outputs.open-result")
            {
                var request = new EditableOutputOpenRequest(
                    id,
                    string.IsNullOrWhiteSpace(TaskId) ? null : TaskId.Trim(),
                    NativeApp.Trim(),
                    ResultTitle.Trim(),
                    NativeItemReference.Trim(),
                    NativeFormat.Trim(),
                    ParseSections(SectionsSpec),
                    ParseObjects(ObjectsSpec),
                    ParseRelationships(RelationshipsSpec),
                    ParseRepresentation(PreviewSpec),
                    ParseRepresentation(ExportSpec),
                    ParseRepresentation(SharedSpec));
                var card = await _service.OpenEditableResultAsync(request, token);
                ShowCard(card);
                Status = "Opened the requested synthetic editable result in its native app with sections, objects and relationships intact; the output card distinguishes the saved native item from preview, export and shared version.";
            }
            else if (command == "outputs.open-card")
            {
                var card = await _service.OpenOutputCardAsync(id, token);
                ShowCard(card);
                Status = "Opened the persisted synthetic output card; saved native item, preview, exported file and shared version remain distinct.";
            }
            else if (command == "outputs.link-claim")
            {
                var link = await _service.LinkClaimAsync(id, new EditableOutputEvidenceRequest(
                    LinkId.Trim(),
                    ClaimKind.Trim(),
                    ClaimText.Trim(),
                    string.IsNullOrWhiteSpace(ClaimTarget) ? null : ClaimTarget.Trim(),
                    ClaimStatus.Trim(),
                    string.IsNullOrWhiteSpace(ClaimLimitation) ? null : ClaimLimitation.Trim()), token);
                ClaimMessage = $"{link.Kind} · {link.Claim} · status {link.Status} · target {link.Target ?? "none"} · limitation {link.Limitation ?? "none"}\n{link.Message}";
                Status = link.Status == "outstanding-limitation"
                    ? "Linked the claim with its outstanding limitation shown on the output card."
                    : "Linked the claim to its evidence on the output card.";
            }
            else if (command == "outputs.start-changes")
            {
                var set = await _service.StartChangeSetAsync(new EditableOutputChangeSetRequest(
                    ChangeSetId.Trim(), ChangeTaskId.Trim(), ChangeTitle.Trim(), ParseChangeItems(ChangeItemsSpec)), token);
                ShowChangeSet(set);
                Status = "Started the synthetic multi-item change task; each related item is listed separately with its own state.";
            }
            else if (command == "outputs.open-changes")
            {
                var set = await _service.OpenChangeSetAsync(ChangeSetId.Trim(), token);
                ShowChangeSet(set);
                Status = "Opened the persisted synthetic change task; completed, failed and pending items are listed separately.";
            }
            else if (command == "outputs.record-change")
            {
                var item = await _service.RecordChangeResultAsync(ChangeSetId.Trim(), ChangeItemId.Trim(),
                    new EditableOutputChangeResultRequest(ChangeState.Trim(),
                        string.IsNullOrWhiteSpace(ChangeResultReference) ? null : ChangeResultReference.Trim(),
                        string.IsNullOrWhiteSpace(ChangeFailureReason) ? null : ChangeFailureReason.Trim()), token);
                var set = await _service.OpenChangeSetAsync(ChangeSetId.Trim(), token);
                ShowChangeSet(set, $"Recorded {item.ItemId} as {item.State}; {item.Message}");
                Status = item.State == "failed"
                    ? "Recorded the failed change item; completed changes remain available on the task."
                    : "Recorded the completed change item; every related item keeps its own state.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private void ShowCard(EditableOutputCardView card)
    {
        var artifacts = string.Join("\n", card.CardArtifacts.Select(artifact =>
            $"  - {artifact.Kind}: {artifact.Label} · {artifact.Reference} ({artifact.Format}) · editable {artifact.Editable} savedNative {artifact.IsSavedNativeItem} preview {artifact.IsPreview} export {artifact.IsExportedFile} shared {artifact.IsSharedVersion} — {artifact.Distinction}"));
        var sections = string.Join("; ", card.Sections.Select(section => $"{section.SectionId} {section.Title} [{string.Join(",", section.ObjectIds)}]"));
        var objects = string.Join("; ", card.Objects.Select(item => $"{item.ObjectId} {item.Kind} {item.Label}"));
        var relationships = string.Join("; ", card.Relationships.Select(rel => $"{rel.RelationshipId} {rel.Kind} {rel.FromObjectId}→{rel.ToObjectId}"));
        var claims = card.Claims.Count == 0
            ? "none"
            : string.Join("\n", card.Claims.Select(link => $"  - {link.LinkId} {link.Kind} · {link.Status} · {link.Claim} · target {link.Target ?? "none"} · limitation {link.Limitation ?? "none"} — {link.Message}"));
        CardMessage =
            $"{card.Title} · {card.NativeApp} · native item {card.NativeItemReference} ({card.NativeFormat}) · opened {card.OpenedInNativeApp} · structure intact {card.NativeSectionsObjectsAndRelationshipsIntact}\n" +
            $"Sections: {sections}\nObjects: {objects}\nRelationships: {relationships}\n" +
            $"Card artifacts:\n{artifacts}\nClaims: {claims}\nMessage: {card.Message}";
    }

    private void ShowChangeSet(EditableOutputChangeSetView set, string? prefix = null)
    {
        var items = string.Join("\n", set.Items.Select(item =>
            $"  - {item.ItemId} [{item.Kind}] {item.Description} → {item.Target} · {item.State} · result {item.ResultReference ?? "none"} · failure {item.FailureReason ?? "none"} · canRetry {item.CanRetry}"));
        ChangeMessage =
            (prefix is null ? "" : prefix + "\n") +
            $"{set.Title} · {set.ChangeSetId} · state {set.State} · completed {set.CompletedItems.Count} · failed {set.FailedItems.Count} · pending {set.PendingItems.Count}\n" +
            $"Items listed separately:\n{items}\nMessage: {set.Message}";
    }

    private static List<EditableOutputObject> ParseObjects(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 3) throw new FormatException("Each object must be id|kind|label.");
            return new EditableOutputObject(parts[0], parts[1], parts[2]);
        }).ToList();

    private static List<EditableOutputSection> ParseSections(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 3) throw new FormatException("Each section must be id|title|objectIds.");
            var ids = parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new EditableOutputSection(parts[0], parts[1], ids);
        }).ToList();

    private static List<EditableOutputRelationship> ParseRelationships(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 4) throw new FormatException("Each relationship must be id|kind|from|to.");
            return new EditableOutputRelationship(parts[0], parts[1], parts[2], parts[3]);
        }).ToList();

    private static List<EditableOutputChangeItemRequest> ParseChangeItems(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 4) throw new FormatException("Each change item must be id|kind|description|target.");
            return new EditableOutputChangeItemRequest(parts[0], parts[1], parts[2], parts[3]);
        }).ToList();

    private static EditableOutputRepresentation? ParseRepresentation(string spec)
    {
        var value = spec.Trim();
        if (value.Length == 0) return null;
        var parts = value.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) throw new FormatException("A representation must be reference|format|label.");
        return new EditableOutputRepresentation(parts[0], parts[1], parts.Length > 2 ? parts[2] : null);
    }

    private static IEnumerable<string[]> SplitEntries(string spec) =>
        spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(entry => entry.Split('|', StringSplitOptions.TrimEntries));

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
