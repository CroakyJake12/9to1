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

namespace Haven.Desktop.Views.Pages.DevelopmentAgent;

/// <summary>Renders authored DevelopmentAgent.cui through the real CUI scene
/// host. Placement, context targets, permission, Spaces continuation, design
/// inputs and Data/Stacks write boundaries are owned by canonical
/// IDevelopmentContextService and IDevelopmentDesignInputsService.</summary>
internal sealed class DevelopmentAgentCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10DevelopmentAgentService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _contextId = "devctx-3fcdee8c72eb44a39ae6e3552a94ae23", _projectId = "3fcdee8c72eb44a39ae6e3552a94ae23", _entrySurface = "code", _projectRevision = "1";
    private string _requestedChange = "Add synthetic feature", _completionConditions = "Synthetic check passes,Synthetic review done", _selectedFiles = "file-1|src/App.cs|rev-1", _specification = "Synthetic specification", _existingInstructions = "Use synthetic project conventions", _existingConfiguration = "Synthetic project configuration";
    private string _permissionLevel = "ask";
    private string _targetsSpec = "page|page-1|Synthetic editor page|rev-1|main editor;component|comp-1|Synthetic button component|rev-1|toolbar;range|range-1|Synthetic line range|rev-1|lines 10-20;scene-object|obj-1|Synthetic scene object|rev-1|canvas;machine|machine-1|Synthetic machine|rev-1|cpu;model|model-1|Synthetic model|rev-1|assistant";
    private string _dataAction = "update-row", _dataTarget = "data/table/orders/row-1", _dataPayload = "status=approved", _dataTargetRevision = "rev-1", _dataGeneralAuthority = "true";
    private string _approvalRef = "", _approvedAction = "", _approvedTarget = "", _approvedPayload = "", _approvedTargetRevision = "";
    private string _stackAction = "write-file", _stackTarget = "apps/web/src/App.tsx", _stackTargetRevision = "rev-1", _stackRoot = "apps/web", _freezeBoundaries = "apps/web/vendor,apps/web/generated", _stackGeneralAuthority = "true";
    private string _status = "Synthetic-only development contextual Agent surfaces. No real project, file, Data row, stack or Spaces task is changed.";
    private string _contextMessage = "No development context inspected yet.", _placementMessage = "No agent entry opened yet.", _spacesMessage = "No Spaces continuation yet.", _designMessage = "No design inputs opened yet.", _dataMessage = "No Data write checked yet.", _stackMessage = "No Stacks write checked yet.";

    public DevelopmentAgentCuiView(V10DevelopmentAgentService? service)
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
            using var stream = typeof(DevelopmentAgentCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Development.Agent.cui")
                ?? throw new InvalidDataException("The authored development-agent CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "DevelopmentAgent.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("dev.contextual-agent", "Development contextual agent", "Dev Agent", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Dev Agent unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Development contextual Agent (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string ContextId { get => _contextId; set { _contextId = value; Notify(); } }
    public string ProjectId { get => _projectId; set { _projectId = value; Notify(); } }
    public string EntrySurface { get => _entrySurface; set { _entrySurface = value; Notify(); } }
    public string ProjectRevision { get => _projectRevision; set { _projectRevision = value; Notify(); } }
    public string RequestedChange { get => _requestedChange; set { _requestedChange = value; Notify(); } }
    public string CompletionConditions { get => _completionConditions; set { _completionConditions = value; Notify(); } }
    public string SelectedFiles { get => _selectedFiles; set { _selectedFiles = value; Notify(); } }
    public string Specification { get => _specification; set { _specification = value; Notify(); } }
    public string ExistingInstructions { get => _existingInstructions; set { _existingInstructions = value; Notify(); } }
    public string ExistingConfiguration { get => _existingConfiguration; set { _existingConfiguration = value; Notify(); } }
    public string PermissionLevel { get => _permissionLevel; set { _permissionLevel = value; Notify(); } }
    public string TargetsSpec { get => _targetsSpec; set { _targetsSpec = value; Notify(); } }
    public string DataAction { get => _dataAction; set { _dataAction = value; Notify(); } }
    public string DataTarget { get => _dataTarget; set { _dataTarget = value; Notify(); } }
    public string DataPayload { get => _dataPayload; set { _dataPayload = value; Notify(); } }
    public string DataTargetRevision { get => _dataTargetRevision; set { _dataTargetRevision = value; Notify(); } }
    public string DataGeneralAuthority { get => _dataGeneralAuthority; set { _dataGeneralAuthority = value; Notify(); } }
    public string ApprovalRef { get => _approvalRef; set { _approvalRef = value; Notify(); } }
    public string ApprovedAction { get => _approvedAction; set { _approvedAction = value; Notify(); } }
    public string ApprovedTarget { get => _approvedTarget; set { _approvedTarget = value; Notify(); } }
    public string ApprovedPayload { get => _approvedPayload; set { _approvedPayload = value; Notify(); } }
    public string ApprovedTargetRevision { get => _approvedTargetRevision; set { _approvedTargetRevision = value; Notify(); } }
    public string StackAction { get => _stackAction; set { _stackAction = value; Notify(); } }
    public string StackTarget { get => _stackTarget; set { _stackTarget = value; Notify(); } }
    public string StackTargetRevision { get => _stackTargetRevision; set { _stackTargetRevision = value; Notify(); } }
    public string StackRoot { get => _stackRoot; set { _stackRoot = value; Notify(); } }
    public string FreezeBoundaries { get => _freezeBoundaries; set { _freezeBoundaries = value; Notify(); } }
    public string StackGeneralAuthority { get => _stackGeneralAuthority; set { _stackGeneralAuthority = value; Notify(); } }
    public string ContextMessage { get => _contextMessage; private set { _contextMessage = value; Notify(); } }
    public string PlacementMessage { get => _placementMessage; private set { _placementMessage = value; Notify(); } }
    public string SpacesMessage { get => _spacesMessage; private set { _spacesMessage = value; Notify(); } }
    public string DesignMessage { get => _designMessage; private set { _designMessage = value; Notify(); } }
    public string DataMessage { get => _dataMessage; private set { _dataMessage = value; Notify(); } }
    public string StackMessage { get => _stackMessage; private set { _stackMessage = value; Notify(); } }
    public bool CanStartContext => _service is not null && NotBlank(ContextId, ProjectId, EntrySurface, ProjectRevision, RequestedChange, CompletionConditions, SelectedFiles, Specification, ExistingInstructions, ExistingConfiguration);
    public bool CanOpenPlacement => _service is not null && ContextId.Trim().Length > 0;
    public bool CanSetPermission => _service is not null && ContextId.Trim().Length > 0 && PermissionLevel.Trim().Length > 0;
    public bool CanAddTargets => _service is not null && ContextId.Trim().Length > 0 && TargetsSpec.Trim().Length > 0;
    public bool CanOpenSpaces => _service is not null && ContextId.Trim().Length > 0;
    public bool CanOpenDesign => _service is not null && ContextId.Trim().Length > 0;
    public bool CanCheckData => _service is not null && NotBlank(ContextId, DataAction, DataTarget, DataPayload, DataTargetRevision);
    public bool CanCheckStacks => _service is not null && NotBlank(ContextId, StackAction, StackTarget, StackTargetRevision, StackRoot, FreezeBoundaries);

    private static bool NotBlank(params string[] values) => values.All(value => value.Trim().Length > 0);

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "DevAgent.ContextId": ContextId = text; return true;
            case "DevAgent.ProjectId": ProjectId = text; return true;
            case "DevAgent.EntrySurface": EntrySurface = text; return true;
            case "DevAgent.ProjectRevision": ProjectRevision = text; return true;
            case "DevAgent.RequestedChange": RequestedChange = text; return true;
            case "DevAgent.CompletionConditions": CompletionConditions = text; return true;
            case "DevAgent.SelectedFiles": SelectedFiles = text; return true;
            case "DevAgent.Specification": Specification = text; return true;
            case "DevAgent.ExistingInstructions": ExistingInstructions = text; return true;
            case "DevAgent.ExistingConfiguration": ExistingConfiguration = text; return true;
            case "DevAgent.PermissionLevel": PermissionLevel = text; return true;
            case "DevAgent.TargetsSpec": TargetsSpec = text; return true;
            case "DevAgent.DataAction": DataAction = text; return true;
            case "DevAgent.DataTarget": DataTarget = text; return true;
            case "DevAgent.DataPayload": DataPayload = text; return true;
            case "DevAgent.DataTargetRevision": DataTargetRevision = text; return true;
            case "DevAgent.DataGeneralAuthority": DataGeneralAuthority = text; return true;
            case "DevAgent.ApprovalRef": ApprovalRef = text; return true;
            case "DevAgent.ApprovedAction": ApprovedAction = text; return true;
            case "DevAgent.ApprovedTarget": ApprovedTarget = text; return true;
            case "DevAgent.ApprovedPayload": ApprovedPayload = text; return true;
            case "DevAgent.ApprovedTargetRevision": ApprovedTargetRevision = text; return true;
            case "DevAgent.StackAction": StackAction = text; return true;
            case "DevAgent.StackTarget": StackTarget = text; return true;
            case "DevAgent.StackTargetRevision": StackTargetRevision = text; return true;
            case "DevAgent.StackRoot": StackRoot = text; return true;
            case "DevAgent.FreezeBoundaries": FreezeBoundaries = text; return true;
            case "DevAgent.StackGeneralAuthority": StackGeneralAuthority = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "DevAgent.PanelOpen" => PanelOpen,
            "DevAgent.Title" => Title,
            "DevAgent.Status" => Status,
            "DevAgent.ContextId" => ContextId,
            "DevAgent.ProjectId" => ProjectId,
            "DevAgent.EntrySurface" => EntrySurface,
            "DevAgent.ProjectRevision" => ProjectRevision,
            "DevAgent.RequestedChange" => RequestedChange,
            "DevAgent.CompletionConditions" => CompletionConditions,
            "DevAgent.SelectedFiles" => SelectedFiles,
            "DevAgent.Specification" => Specification,
            "DevAgent.ExistingInstructions" => ExistingInstructions,
            "DevAgent.ExistingConfiguration" => ExistingConfiguration,
            "DevAgent.PermissionLevel" => PermissionLevel,
            "DevAgent.TargetsSpec" => TargetsSpec,
            "DevAgent.DataAction" => DataAction,
            "DevAgent.DataTarget" => DataTarget,
            "DevAgent.DataPayload" => DataPayload,
            "DevAgent.DataTargetRevision" => DataTargetRevision,
            "DevAgent.DataGeneralAuthority" => DataGeneralAuthority,
            "DevAgent.ApprovalRef" => ApprovalRef,
            "DevAgent.ApprovedAction" => ApprovedAction,
            "DevAgent.ApprovedTarget" => ApprovedTarget,
            "DevAgent.ApprovedPayload" => ApprovedPayload,
            "DevAgent.ApprovedTargetRevision" => ApprovedTargetRevision,
            "DevAgent.StackAction" => StackAction,
            "DevAgent.StackTarget" => StackTarget,
            "DevAgent.StackTargetRevision" => StackTargetRevision,
            "DevAgent.StackRoot" => StackRoot,
            "DevAgent.FreezeBoundaries" => FreezeBoundaries,
            "DevAgent.StackGeneralAuthority" => StackGeneralAuthority,
            "DevAgent.ContextMessage" => ContextMessage,
            "DevAgent.PlacementMessage" => PlacementMessage,
            "DevAgent.SpacesMessage" => SpacesMessage,
            "DevAgent.DesignMessage" => DesignMessage,
            "DevAgent.DataMessage" => DataMessage,
            "DevAgent.StackMessage" => StackMessage,
            "DevAgent.CanStartContext" => CanStartContext,
            "DevAgent.CanOpenPlacement" => CanOpenPlacement,
            "DevAgent.CanSetPermission" => CanSetPermission,
            "DevAgent.CanAddTargets" => CanAddTargets,
            "DevAgent.CanOpenSpaces" => CanOpenSpaces,
            "DevAgent.CanOpenDesign" => CanOpenDesign,
            "DevAgent.CanCheckData" => CanCheckData,
            "DevAgent.CanCheckStacks" => CanCheckStacks,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "devagent.toggle" or "devagent.close" => true,
        "devagent.start-context" => CanStartContext,
        "devagent.open-placement" => CanOpenPlacement,
        "devagent.set-permission" => CanSetPermission,
        "devagent.add-targets" => CanAddTargets,
        "devagent.open-spaces" => CanOpenSpaces,
        "devagent.open-design" => CanOpenDesign,
        "devagent.check-data" => CanCheckData,
        "devagent.check-stacks" => CanCheckStacks,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical development context service is not bound."; return; }
        try
        {
            if (command == "devagent.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "devagent.close") { PanelOpen = false; return; }
            var id = ContextId.Trim();
            if (command == "devagent.start-context")
            {
                var context = await _service.StartContextAsync(new DevelopmentContextStartRequest(
                    id, ProjectId.Trim(), EntrySurface.Trim(), RequestedChange.Trim(), ParseList(CompletionConditions),
                    ParseFiles(SelectedFiles), Specification.Trim(), ProjectRevision.Trim(), ExistingInstructions.Trim(),
                    ExistingConfiguration.Trim()), token);
                ContextMessage = FormatContext(context);
                Status = "Started a synthetic development context on the shared contextual Agent surface; existing project instructions/configuration remain in use.";
            }
            else if (command == "devagent.open-placement")
            {
                var placement = await _service.OpenAgentPlacementAsync(id, token);
                PlacementMessage = FormatPlacement(placement);
                Status = "Opened the shared contextual Agent entry at its approved position beside the active work.";
            }
            else if (command == "devagent.set-permission")
            {
                var placement = await _service.SelectAgentPermissionLevelAsync(id, PermissionLevel.Trim(), token);
                PlacementMessage = FormatPlacement(placement);
                Status = "Set the shared composer permission level for the synthetic development context.";
            }
            else if (command == "devagent.add-targets")
            {
                var placement = await _service.AddAgentContextTargetsAsync(id, ParseTargets(TargetsSpec), token);
                PlacementMessage = FormatPlacement(placement);
                Status = "Added explicit contextual Agent targets while project and selected source file targets remain identified.";
            }
            else if (command == "devagent.open-spaces")
            {
                var placement = await _service.OpenInSpacesAsync(id, token);
                PlacementMessage = FormatPlacement(placement);
                SpacesMessage = $"{placement.ConversationId} · expanded existing conversation {placement.ExpandedExistingConversation} · created unrelated task {placement.CreatedUnrelatedTask} · source link retained {placement.SourceLinkRetained} · {placement.SourceLink}\n{placement.Message}";
                Status = "Open in Spaces expanded the existing synthetic conversation and retained its source link.";
            }
            else if (command == "devagent.open-design")
            {
                var design = await _service.OpenDesignInputsAsync(id, token);
                DesignMessage = FormatDesignInputs(design);
                Status = "Opened Visual Planning, In-Depth Plan, Ping Pong source and accepted design inputs on the shared Agent surface.";
            }
            else if (command == "devagent.check-data")
            {
                var approval = ParseApproval();
                var check = await _service.CheckDataWriteAsync(id, new DevelopmentDataAgentWriteRequest(
                    DataAction.Trim(), DataTarget.Trim(), DataPayload.Trim(), DataTargetRevision.Trim(),
                    ParseBool(DataGeneralAuthority, "Data general write authority"), approval), token);
                DataMessage = FormatDataCheck(check);
                Status = check.Allowed
                    ? "Data write allowed only because exact-action approval matched action, target, payload and revision."
                    : "Data write was not allowed; exact-action approval remains enforced despite general write authority.";
            }
            else if (command == "devagent.check-stacks")
            {
                var check = await _service.CheckStackWriteAsync(id, new DevelopmentStackAgentWriteRequest(
                    StackAction.Trim(), StackTarget.Trim(), StackTargetRevision.Trim(), StackRoot.Trim(),
                    ParseList(FreezeBoundaries), ParseBool(StackGeneralAuthority, "Stacks general write authority")), token);
                StackMessage = FormatStackCheck(check);
                Status = check.Allowed
                    ? "Stacks write is inside the root and outside Freeze boundaries."
                    : "Stacks write was refused by the retained root or Freeze boundary despite general write authority.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private static string FormatContext(DevelopmentContextView v) =>
        $"{v.EntrySurfaceLabel} ({v.EntrySurface}) · context {v.ContextId} · project {v.ProjectId}@{v.ProjectRevision}\n" +
        $"Conversation {v.ConversationId} · {v.ConversationPosition} · beside active project {v.ConversationBesideActiveProject}\n" +
        $"Requested change '{v.RequestedChange}' · completion conditions [{string.Join(", ", v.TaskHeader.CompletionConditions)}] ({v.TaskHeader.CompletionConditionCount})\n" +
        $"Pills: {string.Join("; ", v.ContextPills.Select(p => $"{p.Kind}:{p.ItemId} '{p.Label}'@{p.Revision} [{p.Identity}]"))}\n" +
        $"Existing instructions '{v.ExistingInstructions}' ({v.InstructionsSource}) · existing configuration '{v.ExistingConfiguration}' ({v.ConfigurationSource}) · uses existing instructions/config {v.UsesExistingInstructions}/{v.UsesExistingConfiguration}\n" +
        $"Proposed changes {v.ProposedChanges.Count} · affected work [{string.Join(", ", v.AffectedWork)}]\nMessage: {v.Message}";

    private static string FormatPlacement(DevelopmentAgentPlacementView p)
    {
        var controls = string.Join(", ", p.ComposerControls.Select(c => $"{c.ControlId} ({c.Label}/{c.Kind}/{c.Placement})"));
        var targets = string.Join("\n", p.ContextTargets.Select(t => $"  - {t.Kind} {t.ItemId} '{t.Label}'@{t.Revision} [{t.Identity}] source {t.Source} detail {t.Detail ?? "none"}"));
        return $"{p.EntrySurfaceLabel} ({p.EntrySurface}) · task {p.TaskId} · conversation {p.ConversationId} · {p.ConversationPosition} · beside active work {p.ConversationBesideActiveWork}\n" +
               $"Shared entry {p.SharedEntryId} · single shared entry {p.UsesSingleSharedEntry} · position {p.Position} · default approved {p.IsDefaultApprovedPosition} · separate mandatory bar {p.IsSeparateMandatoryBar}\n" +
               $"Icon {p.Icon} at {p.IconPlacement} · prompt {p.PromptPlacement}\nComposer controls: {controls}\n" +
               $"Permission level {p.PermissionLevel} · conversation settings {p.ConversationSettingsLocation}\n" +
               $"Requested change '{p.RequestedChange}' · completion conditions [{string.Join(", ", p.CompletionConditions)}]\n" +
               $"Context targets ({p.ContextTargets.Count}):\n{targets}\n" +
               $"Expanded existing conversation {p.ExpandedExistingConversation} · created unrelated task {p.CreatedUnrelatedTask} · source link retained {p.SourceLinkRetained} · {p.SourceLink}\nMessage: {p.Message}";
    }

    private static string FormatDesignInputs(DevelopmentDesignInputsView v)
    {
        var visual = v.VisualPlanningView is null
            ? "none"
            : $"{v.VisualPlanningView.Mode} · selected {v.VisualPlanningView.SelectedProposalId} · '{v.VisualPlanningView.Title}'@{v.VisualPlanningView.Revision} · selected {v.VisualPlanningView.Selected} · available from design view {v.VisualPlanningView.AvailableFromDesignView} · source {v.VisualPlanningView.Source}";
        var depth = v.InDepthPlanView is null
            ? "none"
            : $"{v.InDepthPlanView.Mode} · spec {v.InDepthPlanView.SpecificationId}@{v.InDepthPlanView.SpecificationRevision} '{v.InDepthPlanView.CompleteSpecification}' · plan {v.InDepthPlanView.ImplementationPlanId}@{v.InDepthPlanView.ImplementationPlanRevision} '{v.InDepthPlanView.ImplementationPlan}' · spec beside plan {v.InDepthPlanView.SpecificationBesideImplementationPlan}";
        var pingPong = v.PingPongSources.Count == 0
            ? "none"
            : string.Join("; ", v.PingPongSources.Select(s => $"{s.SourceId} {s.SourceKind} '{s.Content}' @{s.Revision} retained {s.Retained} origin {s.Origin}"));
        var accepted = v.AcceptedDesigns.Count == 0
            ? "none"
            : string.Join("; ", v.AcceptedDesigns.Select(a => $"{a.DesignId}@{a.DesignRevision} '{a.Summary}' requirements [{string.Join(",", a.AcceptedRequirements)}]"));
        var changes = v.ImplementationChanges.Count == 0
            ? "none"
            : string.Join("; ", v.ImplementationChanges.Select(c => $"{c.ChangeId} '{c.Description}' departs {c.DepartsFromAcceptedDesign} requirement {c.AffectedRequirementId ?? "none"} decision {c.UnresolvedDecisionId ?? "none"} blocked {c.DependentWorkBlocked} resolution {c.DecisionResolution ?? "none"}"));
        return $"{v.TaskId} · view {v.DesignViewId}\nVisual Planning: {visual}\nIn-Depth Plan: {depth}\n" +
               $"Ping Pong sources ({v.PingPongSources.Count}): {pingPong}\nAccepted designs ({v.AcceptedDesigns.Count}): {accepted}\n" +
               $"Implementation changes ({v.ImplementationChanges.Count}): {changes}\nBlocked dependent work: [{string.Join(", ", v.BlockedDependentWork)}]\nMessage: {v.Message}";
    }

    private static string FormatDataCheck(DevelopmentAgentWriteBoundaryView v) =>
        $"Data · action '{v.Action}' target {v.Target}@{v.TargetRevision} · general write authority {v.AgentHasGeneralWriteAuthority} · requires exact approval {v.RequiresExactActionApproval} · matched {v.ExactActionApprovalMatched} · approval {v.ApprovalRef ?? "none"} · state {v.State} · allowed {v.Allowed} · reason {v.Reason ?? "none"}\n{v.Message}";

    private static string FormatStackCheck(DevelopmentStackAgentWriteResult v) =>
        $"Stacks · action '{v.Action}' target {v.Target} · root {v.StackRoot} · freeze [{string.Join(", ", v.FreezeBoundaries)}] · general write authority {v.AgentHasGeneralWriteAuthority} · within root {v.WithinRoot} · hits freeze {v.HitsFreezeBoundary} · root enforced {v.RootBoundaryEnforced} · freeze enforced {v.FreezeBoundaryEnforced} · state {v.State} · allowed {v.Allowed} · reason {v.Reason ?? "none"}\n{v.Message}";

    private static string[] ParseList(string spec) =>
        spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static List<DevelopmentContextFile> ParseFiles(string spec) =>
        spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(entry =>
        {
            var parts = entry.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 3) throw new FormatException("Each selected file must be fileId|path|revision.");
            return new DevelopmentContextFile(parts[0], parts[1], parts[2]);
        }).ToList();

    private static List<DevelopmentAgentContextTargetInput> ParseTargets(string spec) =>
        spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(entry =>
        {
            var parts = entry.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 4) throw new FormatException("Each target must be kind|itemId|label|revision|detail.");
            return new DevelopmentAgentContextTargetInput(parts[0], parts[1], parts[2], parts[3], parts.Length > 4 && parts[4].Length > 0 ? parts[4] : null);
        }).ToList();

    private DevelopmentExactActionApproval? ParseApproval()
    {
        if (NotBlank(ApprovalRef, ApprovedAction, ApprovedTarget, ApprovedPayload, ApprovedTargetRevision))
        {
            return new DevelopmentExactActionApproval(ApprovalRef.Trim(), ApprovedAction.Trim(), ApprovedTarget.Trim(), ApprovedPayload.Trim(), ApprovedTargetRevision.Trim());
        }
        return null;
    }

    private static bool ParseBool(string value, string label) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : throw new FormatException($"{label} must be true or false.");

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
