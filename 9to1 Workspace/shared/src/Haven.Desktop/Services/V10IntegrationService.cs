using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical integration packages, Controls
/// catalogue and MCP connector registry. Discovery, manifests, lifecycle,
/// updates, quarantine, Attach/Controls rows, presets, readiness, connection
/// states, capability snapshots and reconnect remain owned by the canonical
/// services.</summary>
internal sealed class V10IntegrationService
{
    private readonly V10FoundationService _foundation;

    public V10IntegrationService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<string> RegisterSyntheticFilesApplicationAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        const string appId = "app.files";
        const string resourceType = "app.files";
        const string resourceId = "search-file-1";
        await runtime.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration(
            appId, "Files", "10.1.0", ["files"], [], [resourceType],
            ["linux-x64", "windows-x64", "macos-arm64"], ContractVersion: "10.1.0",
            Routes:
            [
                new ApplicationRoute("files-open", "open", resourceType, "files://open"),
                new ApplicationRoute("files-create", "create", resourceType, "files://create")
            ]), runtime.OwnerContext, token).ConfigureAwait(false);
        await runtime.Resources.RegisterTypeAsync(new ResourceTypeDescriptor(
            resourceType, "1.0.0", "app.files", appId, [], []), runtime.OwnerContext, token).ConfigureAwait(false);
        var reference = new ResourceRef(resourceId, appId, resourceType);
        var resolved = await runtime.Resources.ResolveAsync(reference, runtime.OwnerContext, token).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available)
        {
            await runtime.Resources.RegisterAsync(new RegisterResourceRequest(
                reference, "Synthetic search result", "app.files", "1.0.0", "app.files", Classification.Private,
                "Synthetic file content for Organise search-result selection."), runtime.OwnerContext, token).ConfigureAwait(false);
        }
        return $"{resourceId}@{appId}:{resourceType}";
    }

    public async Task<IntegrationPackageView> RegisterPackageAsync(IntegrationPackageRegisterRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.RegisterPackageAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> OpenPackageAsync(string packageId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.OpenPackageAsync(packageId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageListView> ListPackagesAsync(IntegrationPackageFilter? filter, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.ListPackagesAsync(filter, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationDiscoveryView> OpenDiscoveryAsync(IntegrationDiscoveryFilter? filter, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.OpenDiscoveryAsync(filter, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> InstallPackageAsync(string packageId, string expectedVersion, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.InstallPackageAsync(packageId, expectedVersion, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> SetEnabledAsync(string packageId, bool enabled, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.SetEnabledAsync(packageId, enabled, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> ConnectCredentialAsync(string packageId, string credentialReference, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.ConnectCredentialAsync(packageId, credentialReference, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> AuthoriseScopesAsync(string packageId, IReadOnlyList<string> scopes, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.AuthoriseScopesAsync(packageId, scopes, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> SaveAssignmentAsync(string packageId, IReadOnlyList<string> scopes, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.SaveAssignmentAsync(packageId, scopes, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> StageUpdateAsync(string packageId, IntegrationPackageUpdateStageRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.StageUpdateAsync(packageId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> OpenUpdateReviewAsync(string packageId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.OpenUpdateReviewAsync(packageId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> ApplyUpdateAsync(string packageId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.ApplyUpdateAsync(packageId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> RollbackUpdateAsync(string packageId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.RollbackUpdateAsync(packageId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> FailPackageAsync(string packageId, string kind, string reason, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.FailPackageAsync(packageId, kind, reason, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageView> ReplaceQuarantinedPackageAsync(string packageId, IntegrationPackageReplacementRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.ReplaceQuarantinedPackageAsync(packageId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationPackageCallableView> CheckCallableAsync(string packageId, string contextLabel, string capabilityId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.CheckCallableAsync(packageId, contextLabel, capabilityId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationActionAttachmentView> AttachActionAsync(string packageId, string itemId, string contextId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.AttachActionAsync(packageId, itemId, contextId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationNavigationView> OpenNavigationAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.OpenNavigationAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationAttachSearchView> SearchAttachAsync(IntegrationAttachSearchRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.SearchAttachAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationAttachSelectionView> SelectAttachResultAsync(string packageId, string itemId, IntegrationAttachSelectionRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.SelectAttachResultAsync(packageId, itemId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationAttachCloseView> CloseAttachAsync(string closeMethod, IntegrationAttachCloseRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Integrations.CloseAttachAsync(closeMethod, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlDetailView> RegisterControlAsync(IntegrationControlRegisterRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.RegisterControlAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlPresetView> RegisterPresetAsync(IntegrationControlPresetRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.RegisterPresetAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlsView> OpenControlsAsync(IntegrationControlsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.OpenControlsAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlsView> SelectControlRowAsync(IntegrationControlsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SelectControlRowAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlsView> SetControlEnabledAsync(string? taskId, string? conversationId, bool hasLinkedTask, string controlId, bool enabled, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SetControlEnabledAsync(taskId, conversationId, hasLinkedTask, controlId, enabled, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlsView> SaveControlSettingsAsync(IntegrationControlSettingsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SaveControlSettingsAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlPresetApplyResult> ApplyPresetAsync(IntegrationControlPresetApplyRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.ApplyPresetAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlSearchView> SearchControlsAsync(IntegrationControlSearchRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SearchControlsAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlSelectView> SelectControlAsync(IntegrationControlSelectRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SelectControlAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlPillView> OpenControlPillAsync(IntegrationControlPillRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.OpenControlPillAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlPillView> ChangeConversationStagedControlAsync(string conversationId,
        string controlId, bool staged, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.ChangeConversationStagedControlAsync(conversationId, controlId, staged,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IntegrationControlDraftRemovalView> RemoveDraftControlReferenceAsync(
        IntegrationControlDraftReferenceRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.RemoveDraftControlReferenceAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<SwarmDetailView> OpenSwarmDetailAsync(SwarmDetailRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.OpenSwarmDetailAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<SwarmDetailView> SaveSwarmSettingsAsync(SwarmSettingsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.IntegrationControls.SaveSwarmSettingsAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> AddServerAsync(McpServerRegisterRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.AddServerAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerListView> ListServersAsync(string? search, string? connectionState, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.ListServersAsync(search, connectionState, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> OpenServerAsync(string serverId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.OpenServerAsync(serverId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> UpdateServerConfigurationAsync(string serverId, McpServerRegisterRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.UpdateConfigurationAsync(serverId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> SaveServerConfigurationAsync(string serverId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.SaveConfigurationAsync(serverId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> ConnectAsync(string serverId, McpTransportResult result, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.ConnectAsync(serverId, result, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> ReconnectAsync(string serverId, McpTransportResult result, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.ReconnectAsync(serverId, result, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> StopConnectionAsync(string serverId, string reason, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.StopConnectionAsync(serverId, reason, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<McpServerView> SetCapabilityEnabledAsync(string serverId, string capabilityId, bool enabled, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.McpConnectors.SetCapabilityEnabledAsync(serverId, capabilityId, enabled, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
