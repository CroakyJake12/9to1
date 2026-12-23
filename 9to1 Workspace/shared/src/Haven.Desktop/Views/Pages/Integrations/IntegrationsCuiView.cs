using System.ComponentModel;
using System.Globalization;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Integrations;

/// <summary>Renders authored Integrations.cui through the real CUI scene host.
/// Packages, Controls and MCP registry state remain owned by canonical
/// IIntegrationPackageService, IIntegrationControlService and
/// IMcpConnectorService.</summary>
internal sealed class IntegrationsCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10IntegrationService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _packageId = "pkg-1", _packageType = "action", _packageVersion = "1.0.0", _validation = "valid", _packageName = "Synthetic Action Pack", _packageDescription = "Synthetic package for integration management", _author = "Synthetic author", _origin = "synthetic", _requestedScopes = "records.read,records.write", _packageItems = "act-item-1|action|Run synthetic action|none|preserved", _dependencies = "";
    private string _filterSearch = "", _filterType = "", _filterState = "", _discoveryCategory = "", _expectedVersion = "1.0.0", _credentialRef = "vault://synthetic/credential-1", _authoriseScopes = "records.read,records.write", _assignmentScopes = "Agent,Assistant", _updateVersion = "1.1.0", _updateScopes = "records.export", _quarantineKind = "integrity", _quarantineReason = "Synthetic manifest checksum mismatch", _callableContext = "Synthetic context", _callableCapability = "records.read", _attachContext = "ctx-integration-1", _attachCategory = "actions", _attachQuery = "synthetic", _closeMethod = "escape", _closeTypedSearch = "synthetic", _closeReferences = "action:pkg-1:act-item-1";
    private string _controlId = "ctrl-1", _controlCategory = "Review", _controlName = "Synthetic control", _controlShort = "Synthetic control short description", _controlOutcome = "Synthetic control outcome", _controlBehaviour = "preview", _controlIcon = "sparkles", _controlPrerequisites = "", _controlIncompatible = "", _controlRequiredSettings = "apiKey,tone";
    private string _presetId = "preset-1", _presetName = "Synthetic preset", _presetControlIds = "ctrl-1", _presetDefaults = "tone=calm", _controlTaskId = "task-ctrl-1", _controlConversationId = "conv-ctrl-1", _hasLinkedTask = "true", _selectedControlId = "ctrl-1", _controlSettings = "apiKey=synthetic-key; tone=calm", _controlQuery = "synthetic", _controlDraft = "Use @control:ctrl-1 and @control:ctrl-2", _stageConversationId = "conv-ctrl-1", _stageControlEnabled = "true", _removeInlineReference = "@control:ctrl-1", _swarmMentor = "synthetic-mentor", _swarmParallelism = "Auto", _swarmGpuCapacity = "2", _swarmQueuedRuns = "1", _swarmThroughput = "120 tokens/s";
    private string _mcpServerId = "mcp-1", _mcpRole = "Client", _mcpName = "Synthetic MCP", _mcpTransport = "stdio", _mcpCommand = "synthetic-mcp", _mcpEndpoint = "", _mcpCredential = "credential:synthetic-mcp-1", _mcpOwner = "Synthetic", _mcpScopes = "tools.read", _mcpTrust = "trusted", _mcpSearch = "", _mcpStateFilter = "", _mcpCapabilities = "tool|Synthetic tool|synthetic.tool|Runs a synthetic tool|none|none|true", _mcpDegraded = "false", _mcpProtocol = "2025-06-18", _mcpFailure = "", _mcpStopReason = "Synthetic session closed", _mcpCapabilityId = "synthetic.tool", _mcpCapabilityEnabled = "true";
    private string _status = "Synthetic-only integration management. No real package, credential, Control or MCP server is installed or connected.";
    private string _packageMessage = "No integration package registered yet.", _listMessage = "No package list loaded yet.", _attachMessage = "No attach search or selection yet.", _controlMessage = "No Controls catalogue opened yet.", _mcpMessage = "No MCP server registered yet.";

    public IntegrationsCuiView(V10IntegrationService? service)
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
            using var stream = typeof(IntegrationsCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Integrations.Manage.cui")
                ?? throw new InvalidDataException("The authored integrations CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Integrations.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("intel.integration-management", "Integration management", "Integrations", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Integrations unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Integrations (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string PackageId { get => _packageId; set { _packageId = value; Notify(); } }
    public string PackageType { get => _packageType; set { _packageType = value; Notify(); } }
    public string PackageVersion { get => _packageVersion; set { _packageVersion = value; Notify(); } }
    public string ValidationResult { get => _validation; set { _validation = value; Notify(); } }
    public string PackageName { get => _packageName; set { _packageName = value; Notify(); } }
    public string PackageDescription { get => _packageDescription; set { _packageDescription = value; Notify(); } }
    public string PackageAuthor { get => _author; set { _author = value; Notify(); } }
    public string PackageOrigin { get => _origin; set { _origin = value; Notify(); } }
    public string RequestedScopes { get => _requestedScopes; set { _requestedScopes = value; Notify(); } }
    public string PackageItems { get => _packageItems; set { _packageItems = value; Notify(); } }
    public string PackageDependencies { get => _dependencies; set { _dependencies = value; Notify(); } }
    public string FilterSearch { get => _filterSearch; set { _filterSearch = value; Notify(); } }
    public string FilterType { get => _filterType; set { _filterType = value; Notify(); } }
    public string FilterState { get => _filterState; set { _filterState = value; Notify(); } }
    public string DiscoveryCategory { get => _discoveryCategory; set { _discoveryCategory = value; Notify(); } }
    public string ExpectedVersion { get => _expectedVersion; set { _expectedVersion = value; Notify(); } }
    public string CredentialRef { get => _credentialRef; set { _credentialRef = value; Notify(); } }
    public string AuthoriseScopes { get => _authoriseScopes; set { _authoriseScopes = value; Notify(); } }
    public string AssignmentScopes { get => _assignmentScopes; set { _assignmentScopes = value; Notify(); } }
    public string UpdateVersion { get => _updateVersion; set { _updateVersion = value; Notify(); } }
    public string UpdateAdditionalScopes { get => _updateScopes; set { _updateScopes = value; Notify(); } }
    public string QuarantineKind { get => _quarantineKind; set { _quarantineKind = value; Notify(); } }
    public string QuarantineReason { get => _quarantineReason; set { _quarantineReason = value; Notify(); } }
    public string CallableContext { get => _callableContext; set { _callableContext = value; Notify(); } }
    public string CallableCapability { get => _callableCapability; set { _callableCapability = value; Notify(); } }
    public string AttachContextId { get => _attachContext; set { _attachContext = value; Notify(); } }
    public string AttachCategory { get => _attachCategory; set { _attachCategory = value; Notify(); } }
    public string AttachQuery { get => _attachQuery; set { _attachQuery = value; Notify(); } }
    public string CloseMethod { get => _closeMethod; set { _closeMethod = value; Notify(); } }
    public string CloseTypedSearchText { get => _closeTypedSearch; set { _closeTypedSearch = value; Notify(); } }
    public string CloseReferences { get => _closeReferences; set { _closeReferences = value; Notify(); } }
    public string ControlId { get => _controlId; set { _controlId = value; Notify(); } }
    public string ControlCategory { get => _controlCategory; set { _controlCategory = value; Notify(); } }
    public string ControlName { get => _controlName; set { _controlName = value; Notify(); } }
    public string ControlShortDescription { get => _controlShort; set { _controlShort = value; Notify(); } }
    public string ControlOutcomeDescription { get => _controlOutcome; set { _controlOutcome = value; Notify(); } }
    public string ControlBehaviour { get => _controlBehaviour; set { _controlBehaviour = value; Notify(); } }
    public string ControlIcon { get => _controlIcon; set { _controlIcon = value; Notify(); } }
    public string ControlPrerequisites { get => _controlPrerequisites; set { _controlPrerequisites = value; Notify(); } }
    public string ControlIncompatibleWith { get => _controlIncompatible; set { _controlIncompatible = value; Notify(); } }
    public string ControlRequiredSettings { get => _controlRequiredSettings; set { _controlRequiredSettings = value; Notify(); } }
    public string PresetId { get => _presetId; set { _presetId = value; Notify(); } }
    public string PresetName { get => _presetName; set { _presetName = value; Notify(); } }
    public string PresetControlIds { get => _presetControlIds; set { _presetControlIds = value; Notify(); } }
    public string PresetDefaults { get => _presetDefaults; set { _presetDefaults = value; Notify(); } }
    public string ControlTaskId { get => _controlTaskId; set { _controlTaskId = value; Notify(); } }
    public string ControlConversationId { get => _controlConversationId; set { _controlConversationId = value; Notify(); } }
    public string HasLinkedTask { get => _hasLinkedTask; set { _hasLinkedTask = value; Notify(); } }
    public string SelectedControlId { get => _selectedControlId; set { _selectedControlId = value; Notify(); } }
    public string ControlSettings { get => _controlSettings; set { _controlSettings = value; Notify(); } }
    public string ControlQuery { get => _controlQuery; set { _controlQuery = value; Notify(); } }
    public string ControlDraft { get => _controlDraft; set { _controlDraft = value; Notify(); } }
    public string StageConversationId { get => _stageConversationId; set { _stageConversationId = value; Notify(); } }
    public string StageControlEnabled { get => _stageControlEnabled; set { _stageControlEnabled = value; Notify(); } }
    public string RemoveInlineReference { get => _removeInlineReference; set { _removeInlineReference = value; Notify(); } }
    public string SwarmMentor { get => _swarmMentor; set { _swarmMentor = value; Notify(); } }
    public string SwarmParallelism { get => _swarmParallelism; set { _swarmParallelism = value; Notify(); } }
    public string SwarmGpuCapacity { get => _swarmGpuCapacity; set { _swarmGpuCapacity = value; Notify(); } }
    public string SwarmQueuedRuns { get => _swarmQueuedRuns; set { _swarmQueuedRuns = value; Notify(); } }
    public string SwarmThroughput { get => _swarmThroughput; set { _swarmThroughput = value; Notify(); } }
    public string McpServerId { get => _mcpServerId; set { _mcpServerId = value; Notify(); } }
    public string McpRole { get => _mcpRole; set { _mcpRole = value; Notify(); } }
    public string McpName { get => _mcpName; set { _mcpName = value; Notify(); } }
    public string McpTransport { get => _mcpTransport; set { _mcpTransport = value; Notify(); } }
    public string McpProcessCommand { get => _mcpCommand; set { _mcpCommand = value; Notify(); } }
    public string McpEndpoint { get => _mcpEndpoint; set { _mcpEndpoint = value; Notify(); } }
    public string McpCredential { get => _mcpCredential; set { _mcpCredential = value; Notify(); } }
    public string McpOwner { get => _mcpOwner; set { _mcpOwner = value; Notify(); } }
    public string McpAuthorisedScopes { get => _mcpScopes; set { _mcpScopes = value; Notify(); } }
    public string McpTrust { get => _mcpTrust; set { _mcpTrust = value; Notify(); } }
    public string McpSearch { get => _mcpSearch; set { _mcpSearch = value; Notify(); } }
    public string McpStateFilter { get => _mcpStateFilter; set { _mcpStateFilter = value; Notify(); } }
    public string McpCapabilitiesSpec { get => _mcpCapabilities; set { _mcpCapabilities = value; Notify(); } }
    public string McpDegraded { get => _mcpDegraded; set { _mcpDegraded = value; Notify(); } }
    public string McpProtocol { get => _mcpProtocol; set { _mcpProtocol = value; Notify(); } }
    public string McpFailureReason { get => _mcpFailure; set { _mcpFailure = value; Notify(); } }
    public string McpStopReason { get => _mcpStopReason; set { _mcpStopReason = value; Notify(); } }
    public string McpCapabilityId { get => _mcpCapabilityId; set { _mcpCapabilityId = value; Notify(); } }
    public string McpCapabilityEnabled { get => _mcpCapabilityEnabled; set { _mcpCapabilityEnabled = value; Notify(); } }
    public string PackageMessage { get => _packageMessage; private set { _packageMessage = value; Notify(); } }
    public string ListMessage { get => _listMessage; private set { _listMessage = value; Notify(); } }
    public string AttachMessage { get => _attachMessage; private set { _attachMessage = value; Notify(); } }
    public string ControlMessage { get => _controlMessage; private set { _controlMessage = value; Notify(); } }
    public string McpMessage { get => _mcpMessage; private set { _mcpMessage = value; Notify(); } }
    public bool CanPackage => _service is not null && PackageId.Trim().Length > 0;
    public bool CanList => _service is not null;
    public bool CanRegisterPackage => _service is not null && NotBlank(PackageId, PackageType, PackageVersion, PackageName, PackageDescription, PackageAuthor, PackageOrigin, RequestedScopes, PackageItems);
    public bool CanCallable => _service is not null && NotBlank(PackageId, CallableContext, CallableCapability);
    public bool CanAttachAction => _service is not null && NotBlank(PackageId, AttachContextId);
    public bool CanClose => _service is not null;
    public bool CanRegisterControl => _service is not null && NotBlank(ControlId, ControlName, ControlCategory, ControlShortDescription, ControlOutcomeDescription, ControlBehaviour, ControlIcon) && NotBlank(PresetId, PresetName, PresetControlIds);
    public bool CanControls => _service is not null && NotBlank(ControlId);
    public bool CanStageControl => _service is not null && NotBlank(StageConversationId, ControlId, StageControlEnabled);
    public bool CanRemoveDraftReference => _service is not null && NotBlank(ControlDraft, RemoveInlineReference);
    public bool CanSwarm => _service is not null && NotBlank(ControlTaskId);
    public bool CanMcp => _service is not null && NotBlank(McpServerId);

    private static bool NotBlank(params string[] values) => values.All(value => value.Trim().Length > 0);

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Integrations.PackageId": PackageId = text; return true;
            case "Integrations.PackageType": PackageType = text; return true;
            case "Integrations.PackageVersion": PackageVersion = text; return true;
            case "Integrations.ValidationResult": ValidationResult = text; return true;
            case "Integrations.PackageName": PackageName = text; return true;
            case "Integrations.PackageDescription": PackageDescription = text; return true;
            case "Integrations.PackageAuthor": PackageAuthor = text; return true;
            case "Integrations.PackageOrigin": PackageOrigin = text; return true;
            case "Integrations.RequestedScopes": RequestedScopes = text; return true;
            case "Integrations.PackageItems": PackageItems = text; return true;
            case "Integrations.PackageDependencies": PackageDependencies = text; return true;
            case "Integrations.FilterSearch": FilterSearch = text; return true;
            case "Integrations.FilterType": FilterType = text; return true;
            case "Integrations.FilterState": FilterState = text; return true;
            case "Integrations.DiscoveryCategory": DiscoveryCategory = text; return true;
            case "Integrations.ExpectedVersion": ExpectedVersion = text; return true;
            case "Integrations.CredentialRef": CredentialRef = text; return true;
            case "Integrations.AuthoriseScopes": AuthoriseScopes = text; return true;
            case "Integrations.AssignmentScopes": AssignmentScopes = text; return true;
            case "Integrations.UpdateVersion": UpdateVersion = text; return true;
            case "Integrations.UpdateAdditionalScopes": UpdateAdditionalScopes = text; return true;
            case "Integrations.QuarantineKind": QuarantineKind = text; return true;
            case "Integrations.QuarantineReason": QuarantineReason = text; return true;
            case "Integrations.CallableContext": CallableContext = text; return true;
            case "Integrations.CallableCapability": CallableCapability = text; return true;
            case "Integrations.AttachContextId": AttachContextId = text; return true;
            case "Integrations.AttachCategory": AttachCategory = text; return true;
            case "Integrations.AttachQuery": AttachQuery = text; return true;
            case "Integrations.CloseMethod": CloseMethod = text; return true;
            case "Integrations.CloseTypedSearchText": CloseTypedSearchText = text; return true;
            case "Integrations.CloseReferences": CloseReferences = text; return true;
            case "Integrations.ControlId": ControlId = text; return true;
            case "Integrations.ControlCategory": ControlCategory = text; return true;
            case "Integrations.ControlName": ControlName = text; return true;
            case "Integrations.ControlShortDescription": ControlShortDescription = text; return true;
            case "Integrations.ControlOutcomeDescription": ControlOutcomeDescription = text; return true;
            case "Integrations.ControlBehaviour": ControlBehaviour = text; return true;
            case "Integrations.ControlIcon": ControlIcon = text; return true;
            case "Integrations.ControlPrerequisites": ControlPrerequisites = text; return true;
            case "Integrations.ControlIncompatibleWith": ControlIncompatibleWith = text; return true;
            case "Integrations.ControlRequiredSettings": ControlRequiredSettings = text; return true;
            case "Integrations.PresetId": PresetId = text; return true;
            case "Integrations.PresetName": PresetName = text; return true;
            case "Integrations.PresetControlIds": PresetControlIds = text; return true;
            case "Integrations.PresetDefaults": PresetDefaults = text; return true;
            case "Integrations.ControlTaskId": ControlTaskId = text; return true;
            case "Integrations.ControlConversationId": ControlConversationId = text; return true;
            case "Integrations.HasLinkedTask": HasLinkedTask = text; return true;
            case "Integrations.SelectedControlId": SelectedControlId = text; return true;
            case "Integrations.ControlSettings": ControlSettings = text; return true;
            case "Integrations.ControlQuery": ControlQuery = text; return true;
            case "Integrations.ControlDraft": ControlDraft = text; return true;
            case "Integrations.StageConversationId": StageConversationId = text; return true;
            case "Integrations.StageControlEnabled": StageControlEnabled = text; return true;
            case "Integrations.RemoveInlineReference": RemoveInlineReference = text; return true;
            case "Integrations.SwarmMentor": SwarmMentor = text; return true;
            case "Integrations.SwarmParallelism": SwarmParallelism = text; return true;
            case "Integrations.SwarmGpuCapacity": SwarmGpuCapacity = text; return true;
            case "Integrations.SwarmQueuedRuns": SwarmQueuedRuns = text; return true;
            case "Integrations.SwarmThroughput": SwarmThroughput = text; return true;
            case "Integrations.McpServerId": McpServerId = text; return true;
            case "Integrations.McpRole": McpRole = text; return true;
            case "Integrations.McpName": McpName = text; return true;
            case "Integrations.McpTransport": McpTransport = text; return true;
            case "Integrations.McpProcessCommand": McpProcessCommand = text; return true;
            case "Integrations.McpEndpoint": McpEndpoint = text; return true;
            case "Integrations.McpCredential": McpCredential = text; return true;
            case "Integrations.McpOwner": McpOwner = text; return true;
            case "Integrations.McpAuthorisedScopes": McpAuthorisedScopes = text; return true;
            case "Integrations.McpTrust": McpTrust = text; return true;
            case "Integrations.McpSearch": McpSearch = text; return true;
            case "Integrations.McpStateFilter": McpStateFilter = text; return true;
            case "Integrations.McpCapabilitiesSpec": McpCapabilitiesSpec = text; return true;
            case "Integrations.McpDegraded": McpDegraded = text; return true;
            case "Integrations.McpProtocol": McpProtocol = text; return true;
            case "Integrations.McpFailureReason": McpFailureReason = text; return true;
            case "Integrations.McpStopReason": McpStopReason = text; return true;
            case "Integrations.McpCapabilityId": McpCapabilityId = text; return true;
            case "Integrations.McpCapabilityEnabled": McpCapabilityEnabled = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Integrations.PanelOpen" => PanelOpen,
            "Integrations.Title" => Title,
            "Integrations.Status" => Status,
            "Integrations.PackageId" => PackageId,
            "Integrations.PackageType" => PackageType,
            "Integrations.PackageVersion" => PackageVersion,
            "Integrations.ValidationResult" => ValidationResult,
            "Integrations.PackageName" => PackageName,
            "Integrations.PackageDescription" => PackageDescription,
            "Integrations.PackageAuthor" => PackageAuthor,
            "Integrations.PackageOrigin" => PackageOrigin,
            "Integrations.RequestedScopes" => RequestedScopes,
            "Integrations.PackageItems" => PackageItems,
            "Integrations.PackageDependencies" => PackageDependencies,
            "Integrations.FilterSearch" => FilterSearch,
            "Integrations.FilterType" => FilterType,
            "Integrations.FilterState" => FilterState,
            "Integrations.DiscoveryCategory" => DiscoveryCategory,
            "Integrations.ExpectedVersion" => ExpectedVersion,
            "Integrations.CredentialRef" => CredentialRef,
            "Integrations.AuthoriseScopes" => AuthoriseScopes,
            "Integrations.AssignmentScopes" => AssignmentScopes,
            "Integrations.UpdateVersion" => UpdateVersion,
            "Integrations.UpdateAdditionalScopes" => UpdateAdditionalScopes,
            "Integrations.QuarantineKind" => QuarantineKind,
            "Integrations.QuarantineReason" => QuarantineReason,
            "Integrations.CallableContext" => CallableContext,
            "Integrations.CallableCapability" => CallableCapability,
            "Integrations.AttachContextId" => AttachContextId,
            "Integrations.AttachCategory" => AttachCategory,
            "Integrations.AttachQuery" => AttachQuery,
            "Integrations.CloseMethod" => CloseMethod,
            "Integrations.CloseTypedSearchText" => CloseTypedSearchText,
            "Integrations.CloseReferences" => CloseReferences,
            "Integrations.ControlId" => ControlId,
            "Integrations.ControlCategory" => ControlCategory,
            "Integrations.ControlName" => ControlName,
            "Integrations.ControlShortDescription" => ControlShortDescription,
            "Integrations.ControlOutcomeDescription" => ControlOutcomeDescription,
            "Integrations.ControlBehaviour" => ControlBehaviour,
            "Integrations.ControlIcon" => ControlIcon,
            "Integrations.ControlPrerequisites" => ControlPrerequisites,
            "Integrations.ControlIncompatibleWith" => ControlIncompatibleWith,
            "Integrations.ControlRequiredSettings" => ControlRequiredSettings,
            "Integrations.PresetId" => PresetId,
            "Integrations.PresetName" => PresetName,
            "Integrations.PresetControlIds" => PresetControlIds,
            "Integrations.PresetDefaults" => PresetDefaults,
            "Integrations.ControlTaskId" => ControlTaskId,
            "Integrations.ControlConversationId" => ControlConversationId,
            "Integrations.HasLinkedTask" => HasLinkedTask,
            "Integrations.SelectedControlId" => SelectedControlId,
            "Integrations.ControlSettings" => ControlSettings,
            "Integrations.ControlQuery" => ControlQuery,
            "Integrations.ControlDraft" => ControlDraft,
            "Integrations.StageConversationId" => StageConversationId,
            "Integrations.StageControlEnabled" => StageControlEnabled,
            "Integrations.RemoveInlineReference" => RemoveInlineReference,
            "Integrations.SwarmMentor" => SwarmMentor,
            "Integrations.SwarmParallelism" => SwarmParallelism,
            "Integrations.SwarmGpuCapacity" => SwarmGpuCapacity,
            "Integrations.SwarmQueuedRuns" => SwarmQueuedRuns,
            "Integrations.SwarmThroughput" => SwarmThroughput,
            "Integrations.McpServerId" => McpServerId,
            "Integrations.McpRole" => McpRole,
            "Integrations.McpName" => McpName,
            "Integrations.McpTransport" => McpTransport,
            "Integrations.McpProcessCommand" => McpProcessCommand,
            "Integrations.McpEndpoint" => McpEndpoint,
            "Integrations.McpCredential" => McpCredential,
            "Integrations.McpOwner" => McpOwner,
            "Integrations.McpAuthorisedScopes" => McpAuthorisedScopes,
            "Integrations.McpTrust" => McpTrust,
            "Integrations.McpSearch" => McpSearch,
            "Integrations.McpStateFilter" => McpStateFilter,
            "Integrations.McpCapabilitiesSpec" => McpCapabilitiesSpec,
            "Integrations.McpDegraded" => McpDegraded,
            "Integrations.McpProtocol" => McpProtocol,
            "Integrations.McpFailureReason" => McpFailureReason,
            "Integrations.McpStopReason" => McpStopReason,
            "Integrations.McpCapabilityId" => McpCapabilityId,
            "Integrations.McpCapabilityEnabled" => McpCapabilityEnabled,
            "Integrations.PackageMessage" => PackageMessage,
            "Integrations.ListMessage" => ListMessage,
            "Integrations.AttachMessage" => AttachMessage,
            "Integrations.ControlMessage" => ControlMessage,
            "Integrations.McpMessage" => McpMessage,
            "Integrations.CanPackage" => CanPackage,
            "Integrations.CanList" => CanList,
            "Integrations.CanRegisterPackage" => CanRegisterPackage,
            "Integrations.CanCallable" => CanCallable,
            "Integrations.CanAttachAction" => CanAttachAction,
            "Integrations.CanClose" => CanClose,
            "Integrations.CanRegisterControl" => CanRegisterControl,
            "Integrations.CanControls" => CanControls,
            "Integrations.CanStageControl" => CanStageControl,
            "Integrations.CanRemoveDraftReference" => CanRemoveDraftReference,
            "Integrations.CanSwarm" => CanSwarm,
            "Integrations.CanMcp" => CanMcp,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "int.toggle" or "int.close" => true,
        "int.register-package" => CanRegisterPackage,
        "int.list-packages" or "int.discovery" => CanList,
        "int.register-files-app" or "int.open-package" or "int.install" or "int.enable" or "int.disable" or "int.credential" or "int.authorise" or "int.assign" or "int.stage-update" or "int.review-update" or "int.apply-update" or "int.rollback-update" or "int.quarantine" or "int.replace" or "int.navigation" or "int.search-attach" or "int.select-attach" => CanPackage,
        "int.close-attach" => CanClose,
        "int.check-callable" => CanCallable,
        "int.attach-action" => CanAttachAction,
        "int.register-control" or "int.register-preset" => CanRegisterControl,
        "int.open-controls" or "int.select-control-row" or "int.enable-control" or "int.disable-control" or "int.save-control-settings" or "int.apply-preset" or "int.search-controls" or "int.select-control" or "int.open-control-pill" => CanControls,
        "int.stage-control" => CanStageControl,
        "int.remove-draft-ref" => CanRemoveDraftReference,
        "int.open-swarm" or "int.save-swarm" => CanSwarm,
        "int.add-server" or "int.list-servers" or "int.open-server" or "int.save-server-config" or "int.connect-server" or "int.reconnect-server" or "int.stop-server" or "int.toggle-capability" => CanMcp,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical integration service is not bound."; return; }
        try
        {
            if (command == "int.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "int.close") { PanelOpen = false; return; }
            var packageId = PackageId.Trim();
            if (command == "int.register-files-app")
            {
                var target = await _service.RegisterSyntheticFilesApplicationAsync(token);
                PackageMessage = $"Registered product ApplicationRegistration app.files with Files resource type and open/create routes; synthetic search target {target}. Use Search source app app.files and result identity search-file-1 in Organise.";
                Status = "Registered the product Files application owner and a synthetic canonical resource target for Organise search-result selection.";
            }
            else if (command == "int.register-package")
            {
                ShowPackage(await _service.RegisterPackageAsync(new IntegrationPackageRegisterRequest(packageId, PackageName.Trim(),
                    PackageDescription.Trim(), PackageType.Trim(), PackageVersion.Trim(), PackageAuthor.Trim(), PackageOrigin.Trim(),
                    ParseList(RequestedScopes), ParseItems(PackageItems), OptionalList(PackageDependencies), ValidationResult.Trim()), token));
            }
            else if (command == "int.list-packages")
            {
                var filter = new IntegrationPackageFilter(NullIfBlank(FilterSearch), NullIfBlank(FilterType), NullIfBlank(FilterState));
                var list = await _service.ListPackagesAsync(filter, token);
                ListMessage = $"{list.Message}\nReturned {list.ReturnedCount} of {list.TotalCount} · search {list.Search ?? "none"} · type {list.TypeFilter ?? "none"} · state {list.StateFilter ?? "none"}\n" +
                    string.Join("\n", list.Packages.Select(p => $"  - {p.PackageId} · {p.Name} · {p.TypeLabel} v{p.Version} · installed {p.Installed} enabled {p.Enabled} auth {p.Authenticated} assigned {p.AssignedScopes.Count} · {p.LifecycleStateBadge}"));
                Status = "Listed synthetic integration packages; filters narrowed the view only.";
            }
            else if (command == "int.discovery")
            {
                var discovery = await _service.OpenDiscoveryAsync(new IntegrationDiscoveryFilter(NullIfBlank(DiscoveryCategory), NullIfBlank(FilterSearch), NullIfBlank(FilterState)), token);
                ListMessage = $"{discovery.Message}\nCategories: {string.Join(", ", discovery.Categories)} · returned {discovery.ReturnedCount} of {discovery.TotalCount} · step separate {discovery.EachSetupStepSeparate}\n" +
                    string.Join("\n", discovery.Packages.Select(p => $"  - {p.PackageId} · {p.Name} · {p.TypeLabel} v{p.Version} · discovery {p.DiscoveryState}"));
                Status = "Opened unified discovery for synthetic integration packages and connectors.";
            }
            else if (command == "int.open-package") ShowPackage(await _service.OpenPackageAsync(packageId, token));
            else if (command == "int.install") ShowPackage(await _service.InstallPackageAsync(packageId, ExpectedVersion.Trim(), token));
            else if (command == "int.enable") ShowPackage(await _service.SetEnabledAsync(packageId, true, token));
            else if (command == "int.disable") ShowPackage(await _service.SetEnabledAsync(packageId, false, token));
            else if (command == "int.credential") ShowPackage(await _service.ConnectCredentialAsync(packageId, CredentialRef.Trim(), token));
            else if (command == "int.authorise") ShowPackage(await _service.AuthoriseScopesAsync(packageId, ParseList(AuthoriseScopes), token));
            else if (command == "int.assign") ShowPackage(await _service.SaveAssignmentAsync(packageId, ParseList(AssignmentScopes), token));
            else if (command == "int.stage-update") ShowPackage(await _service.StageUpdateAsync(packageId, new IntegrationPackageUpdateStageRequest(UpdateVersion.Trim(), ParseList(UpdateAdditionalScopes), "valid"), token));
            else if (command == "int.review-update") ShowPackage(await _service.OpenUpdateReviewAsync(packageId, token));
            else if (command == "int.apply-update") ShowPackage(await _service.ApplyUpdateAsync(packageId, token));
            else if (command == "int.rollback-update") ShowPackage(await _service.RollbackUpdateAsync(packageId, token));
            else if (command == "int.quarantine") ShowPackage(await _service.FailPackageAsync(packageId, QuarantineKind.Trim(), QuarantineReason.Trim(), token));
            else if (command == "int.replace") ShowPackage(await _service.ReplaceQuarantinedPackageAsync(packageId, new IntegrationPackageReplacementRequest(UpdateVersion.Trim(), "valid", ParseItems(PackageItems), OptionalList(PackageDependencies), ParseList(AuthoriseScopes)), token));
            else if (command == "int.check-callable")
            {
                var callable = await _service.CheckCallableAsync(packageId, CallableContext.Trim(), CallableCapability.Trim(), token);
                ListMessage = $"{callable.PackageId} · context {callable.ContextLabel} · capability {callable.CapabilityId} · callable {callable.Callable} · blockers [{string.Join(",", callable.BlockingReasons)}] · installed {callable.Installed} enabled {callable.Enabled} authenticated {callable.Authenticated} authorised {callable.Authorised} assigned {callable.AssignedToContext} · executed {callable.Executed} grants permission {callable.GrantsPermission} · existing permission allowed {callable.ExistingActionPermissionAllowed}\n{callable.Message}";
                Status = "Checked package callability across installation, authentication, authorisation, assignment and context permission.";
            }
            else if (command == "int.attach-action")
            {
                var attachment = await _service.AttachActionAsync(packageId, ParseItems(PackageItems)[0].ItemId, AttachContextId.Trim(), token);
                AttachMessage = $"{attachment.PackageId} · action {attachment.ActionId} · context {attachment.ContextId} · inline {attachment.InlineReference} · available {attachment.AvailableInContext} executed {attachment.Executed} grants permission {attachment.GrantsPermission} · policy {attachment.ExistingPermissionPolicy}\n{attachment.Message}";
                Status = "Attached an Action row to its context while retaining the existing permission policy.";
            }
            else if (command == "int.navigation")
            {
                var navigation = await _service.OpenNavigationAsync(token);
                AttachMessage = $"{navigation.Message}\nAttach rows ({navigation.AttachRows.Count}): {string.Join("; ", navigation.AttachRows.Select(r => $"{r.Label} [{r.RowId}] {r.Detail}"))}\nManagement rows: {string.Join("; ", navigation.ManagementRows.Select(r => r.Label))}\nAttach menu open {navigation.AttachMenuOpen} · sidebar open {navigation.SidebarOpen} · close {navigation.CloseControlLabel} ({navigation.CloseControlIcon})";
                Status = "Opened Attach Actions/Skills rows and management sidebar navigation.";
            }
            else if (command == "int.search-attach")
            {
                var search = await _service.SearchAttachAsync(new IntegrationAttachSearchRequest(AttachCategory.Trim(), AttachQuery.Trim()), token);
                AttachMessage = $"{search.Message}\nCategory {search.Category} · query '{search.Query}' · expanded {search.ExpandedSection} · search field {search.SearchFieldPresent} · retained cursor {search.RetainedCursor} · draft/references intact {search.ExistingDraftAndReferencesIntact}\n" +
                    string.Join("\n", search.Results.Select(r => $"  - {r.PackageId}/{r.ItemId} · {r.Kind} · {r.Label} · {r.Category} · {r.InlineReference}"));
                Status = "Searched expandable Attach section; query-only search kept the cursor and existing draft/references intact.";
            }
            else if (command == "int.select-attach")
            {
                var draft = "Please " + ControlDraft + " and continue";
                var query = AttachQuery.Trim();
                var queryStart = draft.IndexOf(query, StringComparison.Ordinal);
                if (queryStart < 0) throw new FormatException("The typed attach query must appear in the existing draft.");
                var selection = await _service.SelectAttachResultAsync(packageId, ParseItems(PackageItems)[0].ItemId, new IntegrationAttachSelectionRequest(draft, query, queryStart), token);
                AttachMessage = $"{selection.Message}\n{selection.PackageId}/{selection.ItemId} · {selection.Kind} · {selection.Category} · inline {selection.InlineReference} · draft '{selection.Draft}' · only query replaced {selection.OnlyQueryReplaced} · retained rest {selection.RetainedRestOfDraft} · retained refs {selection.RetainedExistingReferences} · available {selection.AvailableInContext} executed {selection.Executed} grants permission {selection.GrantsPermission}";
                Status = "Selected Attach result; only the typed query was replaced while the rest of the draft and existing references were retained.";
            }
            else if (command == "int.close-attach")
            {
                var close = await _service.CloseAttachAsync(CloseMethod.Trim(), new IntegrationAttachCloseRequest(CloseTypedSearchText, ControlDraft, ParseList(CloseReferences)), token);
                AttachMessage = $"{close.Message}\nMethod {close.CloseMethod} · closed {close.Closed} · retained typed search '{close.RetainedTypedSearchText}' · retained draft '{close.RetainedDraft}' · retained references [{string.Join(",", close.RetainedReferences)}]";
                Status = close.Closed ? "Closed the Attach menu while retaining the typed search, draft and existing references." : "The Attach menu remained open.";
            }
            else if (command == "int.register-control")
            {
                var control = await _service.RegisterControlAsync(new IntegrationControlRegisterRequest(ControlId.Trim(), ControlName.Trim(), ControlCategory.Trim(), ControlShortDescription.Trim(), ControlOutcomeDescription.Trim(), ControlBehaviour.Trim(), ControlIcon.Trim(), OptionalList(ControlPrerequisites), OptionalList(ControlIncompatibleWith), OptionalList(ControlRequiredSettings), true), token);
                ControlMessage = formatControlDetail(control);
                Status = "Registered a synthetic integration Control with its prerequisites, incompatibilities and required settings.";
            }
            else if (command == "int.register-preset")
            {
                var preset = await _service.RegisterPresetAsync(new IntegrationControlPresetRequest(PresetId.Trim(), PresetName.Trim(), ParseList(PresetControlIds), ParseSettings(PresetDefaults)), token);
                ControlMessage = $"{preset.Name} ({preset.PresetId}) · controls [{string.Join(",", preset.ControlIds)}] · defaults {FormatSettings(preset.ConfigurationDefaults)} · action '{preset.ApplyActionLabel}'";
                Status = "Registered a synthetic Control preset with configuration defaults.";
            }
            else if (command == "int.open-controls") ShowControls(await _service.OpenControlsAsync(ControlsRequest(), token));
            else if (command == "int.select-control-row") ShowControls(await _service.SelectControlRowAsync(ControlsRequest(), token));
            else if (command == "int.enable-control") ShowControls(await _service.SetControlEnabledAsync(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), ControlId.Trim(), true, token));
            else if (command == "int.disable-control") ShowControls(await _service.SetControlEnabledAsync(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), ControlId.Trim(), false, token));
            else if (command == "int.save-control-settings")
            {
                var saved = await _service.SaveControlSettingsAsync(new IntegrationControlSettingsRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), ControlId.Trim(), ParseSettings(ControlSettings)), token);
                ShowControls(saved);
                ControlMessage = $"Saved settings for {saved.Detail?.Name ?? ControlId.Trim()} · missing [{string.Join(",", saved.MissingSettings)}] · can start work {saved.CanStartWork} · readiness {saved.ReadinessMessage ?? "none"}\n{saved.Detail?.Message ?? saved.Message}";
                Status = "Saved Control settings and refreshed readiness.";
            }
            else if (command == "int.apply-preset")
            {
                var applied = await _service.ApplyPresetAsync(new IntegrationControlPresetApplyRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), PresetId.Trim()), token);
                ControlMessage = $"{applied.Message}\nPreset {applied.PresetId} · applied {applied.Applied} · applied controls [{string.Join(",", applied.AppliedControlIds)}] conflicts [{string.Join(",", applied.ConflictControlIds)}] · missing prerequisites [{string.Join(",", applied.MissingPrerequisites)}] · settings [{string.Join(",", applied.MissingSettings)}] · readiness {applied.ReadinessMessage ?? "none"} · defaults applied {applied.ConfigurationDefaultsApplied} · grants one access {applied.GrantsNewAccess}";
                Status = "Applied Control preset with prerequisites, incompatibilities, defaults and readiness checks.";
            }
            else if (command == "int.search-controls")
            {
                var search = await _service.SearchControlsAsync(new IntegrationControlSearchRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), ControlQuery.Trim(), ControlDraft, []), token);
                ControlMessage = $"{search.Message}\nQuery '{search.Query}' · rows {search.Rows.Count} · only new query searched {search.OnlyNewQuerySearched} · existing draft/refs intact {search.ExistingDraftAndReferencesIntact} · expanded {search.ExpandedList} · disclosure {search.DisclosureChevron}";
                Status = "Searched Controls into the expanded list with existing draft and references intact.";
            }
            else if (command == "int.select-control")
            {
                var selected = await _service.SelectControlAsync(new IntegrationControlSelectRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), ControlId.Trim(), ControlDraft, ControlQuery.Trim(), 0, [], []), token);
                ControlMessage = $"{selected.Message}\n{selected.ControlId} · inline '{selected.InlineReference}' · draft '{selected.Draft}' · only query replaced {selected.OnlyQueryReplaced} · retained text/refs {selected.RetainedTextAndReferences} · scope {selected.Scope} ({selected.ScopeState})";
                Status = "Selected Control; only the typed query was replaced and other controls/scopes remain unchanged.";
            }
            else if (command == "int.open-control-pill")
            {
                var pill = await _service.OpenControlPillAsync(new IntegrationControlPillRequest(ControlId.Trim(), ParseBool(HasLinkedTask, "Has linked task"), NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId)), token);
                ControlMessage = $"{pill.Message}\n{pill.ControlId} · reference {pill.NamedReference} · scope {pill.Scope} ({pill.ScopeState}) · actions {pill.AvailableActions.Count} · affects only this control {pill.AffectsOnlyThatControl}";
                Status = "Opened the shared Control pill for its task/conversation scope.";
            }
            else if (command == "int.stage-control")
            {
                var staged = ParseBool(StageControlEnabled, "Stage Control enabled");
                var pill = await _service.ChangeConversationStagedControlAsync(StageConversationId.Trim(), ControlId.Trim(), staged, token);
                ControlMessage = $"{pill.Message}\n{pill.ControlId} · conversation {pill.ConversationId ?? "none"} · scope {pill.Scope} · state {pill.ScopeState} · named reference {pill.NamedReference} · affects only this control {pill.AffectsOnlyThatControl}";
                Status = staged ? "Staged the Control for this conversation only; saved task selections are unchanged." : "Removed the conversation-staged Control; saved task selections are unchanged.";
            }
            else if (command == "int.remove-draft-ref")
            {
                var removal = await _service.RemoveDraftControlReferenceAsync(new IntegrationControlDraftReferenceRequest(ControlDraft, RemoveInlineReference.Trim()), token);
                ControlDraft = removal.Draft;
                ControlMessage = $"{removal.Message}\nRemoved {removal.RemovedReference} · draft '{removal.Draft}' · saved task selection unchanged {removal.SavedTaskSelectionUnchanged} · saved conversation selection unchanged {removal.SavedConversationSelectionUnchanged}";
                Status = "Removed the Control reference from the draft only; saved task/conversation selections remain unchanged.";
            }
            else if (command == "int.open-swarm")
            {
                var swarm = await _service.OpenSwarmDetailAsync(new SwarmDetailRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), NullIfBlank(ControlId)), token);
                ControlMessage = formatSwarm(swarm);
                Status = "Opened Swarm detail with mentor, parallelism, actual GPU capacity and reviewed-work behaviour.";
            }
            else if (command == "int.save-swarm")
            {
                if (!int.TryParse(SwarmGpuCapacity.Trim(), out var capacity) || !int.TryParse(SwarmQueuedRuns.Trim(), out var queued))
                    throw new FormatException("GPU capacity and queued runs must be integers.");
                var swarm = await _service.SaveSwarmSettingsAsync(new SwarmSettingsRequest(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), SwarmMentor.Trim(), SwarmParallelism.Trim(), capacity, queued, SwarmThroughput.Trim(), NullIfBlank(ControlId)), token);
                ControlMessage = formatSwarm(swarm);
                Status = "Saved Swarm settings; worker parallelism fits actual GPU capacity and queued runs.";
            }
            else if (command == "int.add-server") ShowServer(await _service.AddServerAsync(ServerRequest(), token));
            else if (command == "int.list-servers")
            {
                var list = await _service.ListServersAsync(NullIfBlank(McpSearch), NullIfBlank(McpStateFilter), token);
                var rows = string.Join("\n", list.Servers.Select(s => $"  - {s.ServerId} · {s.Name} · {s.Role} · {s.Transport} · state {s.ConnectionState} ({s.Connection.StateBadge}) · {s.Message}"));
                McpMessage = $"MCP servers: {list.TotalCount}\n{rows}";
                Status = "Listed configured synthetic MCP servers; filters narrowed the registry view.";
            }
            else if (command == "int.open-server") ShowServer(await _service.OpenServerAsync(McpServerId.Trim(), token));
            else if (command == "int.save-server-config") ShowServer(await _service.SaveServerConfigurationAsync(McpServerId.Trim(), token));
            else if (command == "int.connect-server") ShowServer(await _service.ConnectAsync(McpServerId.Trim(), TransportResult(), token));
            else if (command == "int.reconnect-server") ShowServer(await _service.ReconnectAsync(McpServerId.Trim(), TransportResult(), token));
            else if (command == "int.stop-server") ShowServer(await _service.StopConnectionAsync(McpServerId.Trim(), McpStopReason.Trim(), token));
            else if (command == "int.toggle-capability") ShowServer(await _service.SetCapabilityEnabledAsync(McpServerId.Trim(), McpCapabilityId.Trim(), ParseBool(McpCapabilityEnabled, "Capability enabled"), token));
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private void ShowPackage(IntegrationPackageView p)
    {
        PackageMessage =
            $"{p.PackageId} · {p.Name} · {p.TypeLabel} ({p.PackageType}) · version {p.Version} · installed {p.Installed} enabled {p.Enabled} authenticated {p.Authenticated} authorised {p.Authorised} assigned [{string.Join(",", p.AssignedScopes)}] quarantined {p.Quarantined}\n" +
            $"Requested scopes [{string.Join(",", p.RequestedScopes)}] · authorised scopes [{string.Join(",", p.AuthorisedScopes)}] · credential secure {p.SecureCredentialField} · origin {p.Origin} · validation {p.ValidationResult}\n" +
            $"Items ({p.Items.Count}): {string.Join("; ", p.Items.Select(i => $"{i.ItemId} {i.Kind} '{i.Label}'"))}\n" +
            $"Lifecycle {p.LifecycleStateBadge} · discovery {p.DiscoveryState} · update available {p.UpdateAvailable} · staged {p.StagedVersion ?? "none"} ({p.StagedUpdateState ?? "none"}) · rollback available {p.UpdateRollbackAvailable} retained {p.RetainedRollbackVersion ?? "none"}\n" +
            $"Message: {p.Message}";
    }

    private void ShowControls(IntegrationControlsView c)
    {
        var rows = c.Categories.SelectMany(category => category.Controls.Select(row => $"  - {row.ControlId} · {row.Name} · {row.Category} · enabled {row.EnabledOnTask} staged {row.StagedForConversation} selected {row.Selected} · {row.PermissionGranted}")).ToList();
        ControlMessage =
            $"{c.Message}\nScope task {c.TaskId ?? "none"} conversation {c.ConversationId ?? "none"} linked {c.HasLinkedTask} · selected {c.SelectedControlId ?? "none"}\n" +
            $"Categories ({c.Categories.Count}):\n{string.Join("\n", rows)}\n" +
            $"Layout desktop {c.Layout.DesktopLayout} categorised {c.Layout.DesktopListCategorised} detail right {c.Layout.DesktopDetailPanelRight} · mobile {c.Layout.MobileListLayout} · attach {c.Layout.AttachPosition}\n" +
            $"Presets: {string.Join("; ", c.Presets.Select(p => $"{p.PresetId} '{p.Name}'"))}\nDetail: {c.Detail?.Message ?? "none"}";
        Status = "Opened synthetic Controls catalogue with enabled/staged/selected states kept distinct.";
    }

    private void ShowServer(McpServerView s)
    {
        var capabilities = string.Join("; ", s.CapabilitySnapshot?.Entries.Select(c => $"{c.CapabilityId} {c.TypeLabel} '{c.Name}' enabled {c.Enabled} ready {c.Ready} [{c.StateBadge}]") ?? []);
        var events = string.Join("; ", s.ConnectionEvents.Select(e => $"{e.Transition}: {e.PreviousState}→{e.NewState} {e.FailureReason ?? ""}"));
        McpMessage =
            $"{s.ServerId} · {s.Name} · role {s.Role} · {s.Transport} · credential {s.CredentialReference} · owner {s.Owner} · trust {s.Trust} · scopes [{string.Join(",", s.AuthorisedScopes)}]\n" +
            $"Connection state {s.Connection.State} ({s.Connection.StateBadge}) · side effects replayed {s.Connection.SideEffectsReplayed} · failed/stopped tools ready {s.Connection.FailedOrStoppedToolsReady}\n" +
            $"Connection UI {s.Connection.Message}\nCapability snapshot revision {s.CapabilitySnapshot?.Revision} protocol {s.CapabilitySnapshot?.NegotiatedProtocol}: {capabilities}\n" +
            $"Connection events ({s.ConnectionEvents.Count}): {events}\nMessage: {s.Message}";
        Status = "Opened the synthetic MCP server configuration, connection state and capability snapshot.";
    }

    private McpServerRegisterRequest ServerRequest() =>
        new(McpServerId.Trim(), McpName.Trim(), McpRole.Trim(), McpTransport.Trim(), NullIfBlank(McpEndpoint),
            NullIfBlank(McpProcessCommand), McpCredential.Trim(), McpOwner.Trim(), ParseList(McpAuthorisedScopes), McpTrust.Trim());

    private McpTransportResult TransportResult() =>
        new(true, ParseBool(McpDegraded, "Degraded"), NullIfBlank(McpProtocol), ParseCapabilities(McpCapabilitiesSpec),
            NullIfBlank(McpFailureReason), true, true);

    private static string formatSwarm(SwarmDetailView s) =>
        $"{s.Message}\nScope task {s.TaskId ?? "none"} conversation {s.ConversationId ?? "none"} linked {s.HasLinkedTask} · control {s.ControlId} · mode {s.Mode} icon {s.Icon} ({s.IconLayout}) · {s.Description}\n" +
        $"Mentor {s.Mentor} · parallelism {s.Parallelism} [{string.Join(",", s.ParallelismOptions)}] · actual {s.ActualConcurrentWorkers} worker(s) · GPU capacity {s.AvailableGpuCapacity} · queued {s.QueuedRuns} · measure {s.ParallelismMeasure} · throughput {s.VerifiedThroughput}\n" +
        $"Saved {s.SettingsSaved} with task {s.StoredWithTask} · one or more workers {s.OneOrMoreWorkers} · fits hardware/throughput {s.ParallelismFitsAvailableHardwareAndThroughput} · no fixed worker count {s.NoFixedWorkerCountRequired} · no false concurrent claim {s.DoesNotClaimConcurrentExecutionWhenQueued}\n" +
        $"Mentor allocates/reviews {s.MentorAllocatesAndReviewsWork} combines results {s.MentorCombinesResults} decomposes objective {s.MentorDecomposesObjective} · specialists by GPU {s.AllocatesSpecialistsByActualGpuCapacity} · shares context {s.SharesAdmittedProjectContext} · isolates conflicts {s.IsolatesConflictingWorkInBranchesOrWorktrees} detects {s.DetectsConflicts} verifies {s.VerifiesResults} reviewed changes only {s.IntegratesOnlyReviewedChanges} · failure preserves progress {s.WorkerFailurePreservesRecoverableProgress} root objective {s.WorkerFailurePreservesRootObjective}\n" +
        $"Info strip: {s.InformationStrip}";

    private static string formatControlDetail(IntegrationControlDetailView d) =>
        $"{d.ControlId} · {d.Name} · {d.Category} · behaviour {d.Behaviour} · icon {d.Icon}\n{d.ShortDescription}\n" +
        $"Required settings [{string.Join(",", d.RequiredSettings)}] · missing [{string.Join(",", d.MissingSettings)}] · readiness {d.ReadinessMessage ?? "none"} · can start work {d.CanStartWork} · save action {d.SaveSettingsAction.Label}\n{d.Message}";

    private IntegrationControlsRequest ControlsRequest() =>
        new(NullIfBlank(ControlTaskId), NullIfBlank(ControlConversationId), ParseBool(HasLinkedTask, "Has linked task"), NullIfBlank(SelectedControlId), null);

    private static List<IntegrationPackageItem> ParseItems(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 5) throw new FormatException("Each item must be itemId|kind|label|schema|authority.");
            return new IntegrationPackageItem(parts[1], parts[0], parts[2], NullIfBlank(parts[3]), parts[4]);
        }).ToList();

    private static List<McpCapabilityInput> ParseCapabilities(string spec) =>
        SplitEntries(spec).Select(parts =>
        {
            if (parts.Length < 4) throw new FormatException("Each MCP capability must be type|name|qualifiedName|description|schema|resourceUri|enabled.");
            return new McpCapabilityInput(parts[0], parts[1], parts[2], parts[3],
                parts.Length > 4 ? NullIfBlank(parts[4]) : null, parts.Length > 5 ? NullIfBlank(parts[5]) : null,
                parts.Length > 6 ? ParseBool(parts[6], "Capability enabled") : true);
        }).ToList();

    private static IEnumerable<string[]> SplitEntries(string spec) =>
        string.IsNullOrWhiteSpace(spec)
            ? []
            : spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(entry => entry.Split('|', StringSplitOptions.TrimEntries));

    private static string[] ParseList(string spec) =>
        spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string[]? OptionalList(string spec) =>
        string.IsNullOrWhiteSpace(spec) ? null : ParseList(spec);

    private static Dictionary<string, string> ParseSettings(string spec)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var index = entry.IndexOf('=');
            if (index <= 0 || index == entry.Length - 1) throw new FormatException("Each setting must be key=value.");
            settings[entry[..index].Trim()] = entry[(index + 1)..].Trim();
        }
        return settings;
    }

    private static string FormatSettings(IReadOnlyDictionary<string, string> settings) =>
        string.Join("; ", settings.Select(pair => $"{pair.Key}={pair.Value}"));

    private static bool ParseBool(string value, string label) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : throw new FormatException($"{label} must be true or false.");

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
