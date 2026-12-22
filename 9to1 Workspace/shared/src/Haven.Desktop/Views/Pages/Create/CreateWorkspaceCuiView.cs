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

namespace Haven.Desktop.Views.Pages.Create;

/// <summary>Renders authored CreateWorkspace.cui through the real CUI scene host.
/// All brief, candidate, compare/refine, project-revision Save/Apply, export and
/// retained failure/incomplete state is owned by canonical ICreateCandidateService.</summary>
internal sealed class CreateWorkspaceCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10CreateCandidateService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _workspaceId = "create-ws-1", _app = "frame", _targetKind = "asset", _targetId = "asset-1", _targetRevision = "rev-1";
    private string _sourceAssetId = "asset-1", _sourceAssetKind = "image", _outputType = "image", _constraints = "synthetic-only; no real asset", _projectRevision = "rev-1";
    private string _candidateId = "cand-1", _altCandidateId = "cand-2", _versionLabel = "v1", _previewKind = "image", _previewReference = "synthetic://preview/1", _playback = "play; pause", _renderState = "complete", _format = "png", _editableNative = "yes";
    private string _baseCandidateId = "cand-1", _refineCandidateId = "cand-3", _refineVersionLabel = "v1-refined", _refineInstruction = "Use a brighter synthetic background", _refineFormat = "png";
    private string _commitMode = "save", _expectedProjectRevision = "rev-1", _resultingProjectRevision = "rev-2", _outputFormat = "png", _flattened = "yes", _review = "no";
    private string _exportId = "export-1", _exportCandidateId = "cand-1", _exportDestination = "synthetic-export://dest-1", _exportSettings = "resolution=1024x1024; format=png", _exportFormat = "png", _exportPartial = "no", _exportOutputReference = "synthetic-export://dest-1/output.png";
    private string _briefMessage = "No Create brief started yet.", _candidateMessage = "No candidate generated yet.", _comparisonMessage = "No candidates compared yet.", _refineMessage = "No candidate refined yet.", _commitMessage = "No candidate applied or saved yet.", _exportMessage = "No export planned yet.", _status = "Synthetic-only Create workspaces. Nothing is generated, saved, applied, exported or written to real assets.";

    public CreateWorkspaceCuiView(V10CreateCandidateService? service)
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
            using var stream = typeof(CreateWorkspaceCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Create.Workspace.cui")
                ?? throw new InvalidDataException("The authored Create workspace CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "CreateWorkspace.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("create.candidates", "Create brief and candidates", "Create",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Create bridge unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Create brief / candidates (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string WorkspaceId { get => _workspaceId; set { _workspaceId = value; Notify(); } }
    public string App { get => _app; set { _app = value; Notify(); } }
    public string TargetKind { get => _targetKind; set { _targetKind = value; Notify(); } }
    public string TargetId { get => _targetId; set { _targetId = value; Notify(); } }
    public string TargetRevision { get => _targetRevision; set { _targetRevision = value; Notify(); } }
    public string SourceAssetId { get => _sourceAssetId; set { _sourceAssetId = value; Notify(); } }
    public string SourceAssetKind { get => _sourceAssetKind; set { _sourceAssetKind = value; Notify(); } }
    public string OutputType { get => _outputType; set { _outputType = value; Notify(); } }
    public string Constraints { get => _constraints; set { _constraints = value; Notify(); } }
    public string ProjectRevision { get => _projectRevision; set { _projectRevision = value; Notify(); } }
    public string CandidateId { get => _candidateId; set { _candidateId = value; Notify(); } }
    public string AltCandidateId { get => _altCandidateId; set { _altCandidateId = value; Notify(); } }
    public string VersionLabel { get => _versionLabel; set { _versionLabel = value; Notify(); } }
    public string PreviewKind { get => _previewKind; set { _previewKind = value; Notify(); } }
    public string PreviewReference { get => _previewReference; set { _previewReference = value; Notify(); } }
    public string PlaybackControls { get => _playback; set { _playback = value; Notify(); } }
    public string RenderState { get => _renderState; set { _renderState = value; Notify(); } }
    public string Format { get => _format; set { _format = value; Notify(); } }
    public string EditableNative { get => _editableNative; set { _editableNative = value; Notify(); } }
    public string BaseCandidateId { get => _baseCandidateId; set { _baseCandidateId = value; Notify(); } }
    public string RefineCandidateId { get => _refineCandidateId; set { _refineCandidateId = value; Notify(); } }
    public string RefineVersionLabel { get => _refineVersionLabel; set { _refineVersionLabel = value; Notify(); } }
    public string RefineInstruction { get => _refineInstruction; set { _refineInstruction = value; Notify(); } }
    public string RefineFormat { get => _refineFormat; set { _refineFormat = value; Notify(); } }
    public string CommitMode { get => _commitMode; set { _commitMode = value; Notify(); } }
    public string ExpectedProjectRevision { get => _expectedProjectRevision; set { _expectedProjectRevision = value; Notify(); } }
    public string ResultingProjectRevision { get => _resultingProjectRevision; set { _resultingProjectRevision = value; Notify(); } }
    public string OutputFormat { get => _outputFormat; set { _outputFormat = value; Notify(); } }
    public string Flattened { get => _flattened; set { _flattened = value; Notify(); } }
    public string Review { get => _review; set { _review = value; Notify(); } }
    public string ExportId { get => _exportId; set { _exportId = value; Notify(); } }
    public string ExportCandidateId { get => _exportCandidateId; set { _exportCandidateId = value; Notify(); } }
    public string ExportDestination { get => _exportDestination; set { _exportDestination = value; Notify(); } }
    public string ExportSettings { get => _exportSettings; set { _exportSettings = value; Notify(); } }
    public string ExportFormat { get => _exportFormat; set { _exportFormat = value; Notify(); } }
    public string ExportPartial { get => _exportPartial; set { _exportPartial = value; Notify(); } }
    public string ExportOutputReference { get => _exportOutputReference; set { _exportOutputReference = value; Notify(); } }
    public string BriefMessage { get => _briefMessage; private set { _briefMessage = value; Notify(); } }
    public string CandidateMessage { get => _candidateMessage; private set { _candidateMessage = value; Notify(); } }
    public string ComparisonMessage { get => _comparisonMessage; private set { _comparisonMessage = value; Notify(); } }
    public string RefineMessage { get => _refineMessage; private set { _refineMessage = value; Notify(); } }
    public string CommitMessage { get => _commitMessage; private set { _commitMessage = value; Notify(); } }
    public string ExportMessage { get => _exportMessage; private set { _exportMessage = value; Notify(); } }
    public bool CanStartBrief => _service is not null && WorkspaceId.Trim().Length > 0 && TargetId.Trim().Length > 0 && Constraints.Trim().Length > 0;
    public bool CanGenerate => _service is not null && WorkspaceId.Trim().Length > 0 && CandidateId.Trim().Length > 0;
    public bool CanCandidate => _service is not null && WorkspaceId.Trim().Length > 0 && CandidateId.Trim().Length > 0;
    public bool CanRefine => _service is not null && WorkspaceId.Trim().Length > 0 && BaseCandidateId.Trim().Length > 0;
    public bool CanCommit => _service is not null && WorkspaceId.Trim().Length > 0 && CandidateId.Trim().Length > 0 && ExpectedProjectRevision.Trim().Length > 0;
    public bool CanExport => _service is not null && WorkspaceId.Trim().Length > 0 && ExportId.Trim().Length > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Create.WorkspaceId": WorkspaceId = text; return true;
            case "Create.App": App = text; return true;
            case "Create.TargetKind": TargetKind = text; return true;
            case "Create.TargetId": TargetId = text; return true;
            case "Create.TargetRevision": TargetRevision = text; return true;
            case "Create.SourceAssetId": SourceAssetId = text; return true;
            case "Create.SourceAssetKind": SourceAssetKind = text; return true;
            case "Create.OutputType": OutputType = text; return true;
            case "Create.Constraints": Constraints = text; return true;
            case "Create.ProjectRevision": ProjectRevision = text; return true;
            case "Create.CandidateId": CandidateId = text; return true;
            case "Create.AltCandidateId": AltCandidateId = text; return true;
            case "Create.VersionLabel": VersionLabel = text; return true;
            case "Create.PreviewKind": PreviewKind = text; return true;
            case "Create.PreviewReference": PreviewReference = text; return true;
            case "Create.PlaybackControls": PlaybackControls = text; return true;
            case "Create.RenderState": RenderState = text; return true;
            case "Create.Format": Format = text; return true;
            case "Create.EditableNative": EditableNative = text; return true;
            case "Create.BaseCandidateId": BaseCandidateId = text; return true;
            case "Create.RefineCandidateId": RefineCandidateId = text; return true;
            case "Create.RefineVersionLabel": RefineVersionLabel = text; return true;
            case "Create.RefineInstruction": RefineInstruction = text; return true;
            case "Create.RefineFormat": RefineFormat = text; return true;
            case "Create.CommitMode": CommitMode = text; return true;
            case "Create.ExpectedProjectRevision": ExpectedProjectRevision = text; return true;
            case "Create.ResultingProjectRevision": ResultingProjectRevision = text; return true;
            case "Create.OutputFormat": OutputFormat = text; return true;
            case "Create.Flattened": Flattened = text; return true;
            case "Create.Review": Review = text; return true;
            case "Create.ExportId": ExportId = text; return true;
            case "Create.ExportCandidateId": ExportCandidateId = text; return true;
            case "Create.ExportDestination": ExportDestination = text; return true;
            case "Create.ExportSettings": ExportSettings = text; return true;
            case "Create.ExportFormat": ExportFormat = text; return true;
            case "Create.ExportPartial": ExportPartial = text; return true;
            case "Create.ExportOutputReference": ExportOutputReference = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Create.PanelOpen" => PanelOpen,
            "Create.Title" => Title,
            "Create.Status" => Status,
            "Create.WorkspaceId" => WorkspaceId,
            "Create.App" => App,
            "Create.TargetKind" => TargetKind,
            "Create.TargetId" => TargetId,
            "Create.TargetRevision" => TargetRevision,
            "Create.SourceAssetId" => SourceAssetId,
            "Create.SourceAssetKind" => SourceAssetKind,
            "Create.OutputType" => OutputType,
            "Create.Constraints" => Constraints,
            "Create.ProjectRevision" => ProjectRevision,
            "Create.CandidateId" => CandidateId,
            "Create.AltCandidateId" => AltCandidateId,
            "Create.VersionLabel" => VersionLabel,
            "Create.PreviewKind" => PreviewKind,
            "Create.PreviewReference" => PreviewReference,
            "Create.PlaybackControls" => PlaybackControls,
            "Create.RenderState" => RenderState,
            "Create.Format" => Format,
            "Create.EditableNative" => EditableNative,
            "Create.BaseCandidateId" => BaseCandidateId,
            "Create.RefineCandidateId" => RefineCandidateId,
            "Create.RefineVersionLabel" => RefineVersionLabel,
            "Create.RefineInstruction" => RefineInstruction,
            "Create.RefineFormat" => RefineFormat,
            "Create.CommitMode" => CommitMode,
            "Create.ExpectedProjectRevision" => ExpectedProjectRevision,
            "Create.ResultingProjectRevision" => ResultingProjectRevision,
            "Create.OutputFormat" => OutputFormat,
            "Create.Flattened" => Flattened,
            "Create.Review" => Review,
            "Create.ExportId" => ExportId,
            "Create.ExportCandidateId" => ExportCandidateId,
            "Create.ExportDestination" => ExportDestination,
            "Create.ExportSettings" => ExportSettings,
            "Create.ExportFormat" => ExportFormat,
            "Create.ExportPartial" => ExportPartial,
            "Create.ExportOutputReference" => ExportOutputReference,
            "Create.BriefMessage" => BriefMessage,
            "Create.CandidateMessage" => CandidateMessage,
            "Create.ComparisonMessage" => ComparisonMessage,
            "Create.RefineMessage" => RefineMessage,
            "Create.CommitMessage" => CommitMessage,
            "Create.ExportMessage" => ExportMessage,
            "Create.CanStartBrief" => CanStartBrief,
            "Create.CanGenerate" => CanGenerate,
            "Create.CanCandidate" => CanCandidate,
            "Create.CanRefine" => CanRefine,
            "Create.CanCommit" => CanCommit,
            "Create.CanExport" => CanExport,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "create.toggle" or "create.close" => true,
        "create.start-brief" => CanStartBrief,
        "create.generate" or "create.alternative" => CanGenerate,
        "create.compare" or "create.select" => CanCandidate,
        "create.refine" => CanRefine,
        "create.commit" or "create.report-failure" => CanCommit,
        "create.plan-export" or "create.complete-export" => CanExport,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical Create candidate service is not bound."; return; }
        try
        {
            if (command == "create.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "create.close") { PanelOpen = false; return; }
            var ws = WorkspaceId.Trim();
            if (command == "create.start-brief")
            {
                var view = await _service.StartBriefAsync(new CreateBriefStartRequest(ws, App.Trim(), TargetKind.Trim(),
                    TargetId.Trim(), TargetRevision.Trim(), [new CreateSourceAsset(SourceAssetId.Trim(), SourceAssetKind.Trim(), TargetRevision.Trim())],
                    OutputType.Trim(), Split(Constraints), ProjectRevision.Trim()), token);
                _candidateId = view.Candidates.LastOrDefault()?.CandidateId ?? _candidateId;
                BriefMessage = view.Message + " Candidates: " + string.Join(", ", view.Candidates.Select(c => c.CandidateId + " " + c.VersionLabel));
                Status = "Started synthetic Create brief beside the selected target; no real asset or project was changed.";
            }
            else if (command is "create.generate" or "create.alternative")
            {
                var request = new CreateCandidateGenerateRequest(CandidateId.Trim(), VersionLabel.Trim(), PreviewKind.Trim(),
                    PreviewReference.Trim(), Split(PlaybackControls), RenderState.Trim(), Format.Trim(), Yes(EditableNative));
                var candidate = command == "create.generate"
                    ? await _service.GenerateCandidateAsync(ws, request, token)
                    : await _service.CreateAlternativeAsync(ws, request, token);
                CandidateMessage = $"{candidate.CandidateId} · {candidate.VersionLabel} · {candidate.PreviewKind} · {candidate.RenderState} · {candidate.Format} · editable native: {candidate.EditableNative} · current: {candidate.IsCurrent} · inspected: {candidate.IsInspected} · {candidate.Message}";
                if (command == "create.alternative" && candidate.CandidateId != AltCandidateId) AltCandidateId = candidate.CandidateId;
                Status = command == "create.generate" ? "Generated a synthetic Create candidate; existing candidates remain available." : "Created an alternative candidate; existing candidates remain available.";
            }
            else if (command == "create.compare")
            {
                var compare = await _service.CompareCandidatesAsync(ws, CandidateId.Trim(), AltCandidateId.Trim(), token);
                ComparisonMessage = $"{compare.Comparison}. Left {compare.LeftVersionLabel} ({compare.LeftPreviewReference}) vs right {compare.RightVersionLabel} ({compare.RightPreviewReference}). {compare.Message}";
                Status = "Compared two synthetic candidates; both previews remain available.";
            }
            else if (command == "create.select")
            {
                var selected = await _service.SelectCandidateAsync(ws, CandidateId.Trim(), token);
                CandidateMessage = selected.Message + " Inspected: " + (selected.InspectedCandidateId ?? "none") + " · current: " + (selected.CurrentCandidateId ?? "none");
                Status = "Selected a synthetic candidate as inspected only; current candidate is unchanged.";
            }
            else if (command == "create.refine")
            {
                var refine = await _service.RefineCandidateAsync(ws, BaseCandidateId.Trim(),
                    new CreateCandidateRefineRequest(RefineCandidateId.Trim(), RefineVersionLabel.Trim(), RefineInstruction.Trim(),
                        PreviewKind.Trim(), PreviewReference.Trim(), Split(PlaybackControls), RenderState.Trim(), RefineFormat.Trim(), Yes(EditableNative)), token);
                RefineMessage = $"{refine.CandidateId} · {refine.VersionLabel} · derived from {refine.DerivedFromCandidateId} · {refine.RefineInstruction} · {refine.Message}";
                CandidateMessage = refine.Message;
                Status = "Refined the selected inspected synthetic candidate; existing candidates remain available.";
            }
            else if (command == "create.commit")
            {
                var flattened = Yes(Flattened);
                var review = Yes(Review);
                var committed = await _service.ApplyOrSaveCandidateAsync(ws, CandidateId.Trim(),
                    new CreateCandidateCommitRequest(CommitMode.Trim(), ExpectedProjectRevision.Trim(), ResultingProjectRevision.Trim(), review,
                        review ? "synthetic-review-ref" : null, flattened, flattened ? OutputFormat.Trim() : null), token);
                CommitMessage = $"{committed.Message} Current: {committed.CurrentCandidateId ?? "none"} · project revision: {committed.ProjectRevision} · retained editable native: {committed.RetainedEditableNative} · output format: {committed.CommittedOutputFormat}";
                Status = "Applied or saved the synthetic candidate through the owning project's exact revision; no real project was written.";
            }
            else if (command == "create.report-failure")
            {
                var failed = await _service.ReportGenerationFailureAsync(ws,
                    new CreateGenerationFailureRequest("gen-req-1", "v-failed", "Synthetic generation failure retained for inspection"), token);
                BriefMessage = failed.Message + " Retained failure: " + string.Join(", ", failed.Failures.Select(f => f.RequestedVersionLabel + ": " + f.Reason));
                Status = "Reported and retained a synthetic generation failure; completed candidates were not changed.";
            }
            else if (command == "create.plan-export")
            {
                var settings = Split(ExportSettings).Where(item => item.Contains('=')).Select(item => item.Split('=', 2))
                    .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.Ordinal);
                var export = await _service.PlanExportAsync(ws, new CreateExportPlanRequest(ExportId.Trim(), ExportCandidateId.Trim(),
                    ExportDestination.Trim(), settings, ExportFormat.Trim()), token);
                ExportMessage = $"Export {export.ExportId} · candidate {export.CandidateId} · destination {export.Destination} · format {export.Format} · state {export.State} · incomplete: {export.Incomplete} · settings {string.Join(", ", export.OutputSettings.Select(p => p.Key + "=" + p.Value))}";
                Status = "Planned a synthetic export with destination and output settings chosen separately; nothing was exported.";
            }
            else if (command == "create.complete-export")
            {
                var export = await _service.CompleteExportAsync(ws, ExportId.Trim(),
                    new CreateExportCompletionRequest(true, Yes(ExportPartial), ExportOutputReference.Trim(), null), token);
                ExportMessage = $"Export {export.ExportId} · state {export.State} · incomplete/partial: {export.Incomplete} · output {export.OutputReference ?? "none"} · format {export.Format} · {export.Message}";
                Status = "Completed a synthetic export; output and settings remain separate, and no real file was written.";
            }
        }
        catch (Exception exception)
        {
            Status = command + " could not complete: " + exception.Message;
        }
        Notify();
    }

    private List<string> Split(string value) => value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    private static bool Yes(string value) => value.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
