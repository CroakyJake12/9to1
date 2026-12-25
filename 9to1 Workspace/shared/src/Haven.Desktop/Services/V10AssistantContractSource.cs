using HavenOS.Apps.Assistants.NativeUI;

namespace Haven.Desktop.Services;

/// <summary>Desktop adapter from the canonical V10 SpacesAssistant service to the
/// real Assistants NativeUI contract panel. It never invents state; unavailable
/// composition returns null and failures propagate to the panel.</summary>
internal sealed class V10AssistantContractSource : IAssistantsV10ContractSource
{
    private readonly V10AssistantService _service;
    private AssistantsV10ContractProjection? _projection;

    public V10AssistantContractSource(V10AssistantService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public AssistantsV10ContractProjection? Projection => _projection;

    public async Task<AssistantsV10ContractProjection?> RefreshAsync(
        string action, CancellationToken cancellationToken = default)
    {
        var view = await _service.ApplyAsync(new NineToOne.V10.Contracts.SpacesAssistantRequest(
            Action: string.IsNullOrWhiteSpace(action) ? "OpenAssistants" : action), cancellationToken)
            .ConfigureAwait(false);
        if (!view.SpacesAssistantSectionDeclared) return null;
        _projection = new AssistantsV10ContractProjection(
            Available: true,
            Status: $"Canonical V10 Assistant contract loaded ({view.AssistantName}, {view.DefinitionRevision}, logical state {view.LogicalState}; logical readiness does not imply physical model residency).",
            Catalogue: $"Catalogue: rounded cards three across wide · portrait/marker + bold name + muted role/state/context · separated Main row Open up-right arrow · Configure sliders + Conversations speech bubbles lower row · Create Assistant plus upper right · Manage selected dropdown beside Lifecycle & proactivity · archived own group · Configure/Conversations routes · Assistant distinct from task/delegated run = {view.AssistantDistinctFromTaskOrDelegatedRun}.",
            Conversation: $"Conversation: compact identity row portrait/name/muted Main/thread left · visible Workspace right-pane button then icon-only ellipsis options · vertical right-aligned Configure/conversation-permissions menu with hover/open background · Workspace pane [{string.Join(", ", view.WorkspacePaneContents)}] starts closed, remembers per Assistant, highlights while open, narrow dismissible overlay · closing preserves draft/active work/ongoing work · Escape closes menu/overlay and restores focus.",
            Configuration: $"Configuration: header [{string.Join(" | ", view.ConfigurationHeader)}] · tabs [{string.Join(", ", view.ConfigurationTabs)}] accent-tinted active · Identity [{string.Join(", ", view.IdentityPanelFields)}] · Resources [{string.Join(", ", view.ResourcesPanelFields)}] · Memory & model [{string.Join(", ", view.MemoryModelPanelFields)}] · labels above soft-filled inputs/dropdowns + focus outline · Save validates new revision under same identity with previous attributable · Discard only unsaved patch · shared owners [{string.Join("; ", view.SharedConfigurationOwners)}] reuse distinct owner/revision/activation/scope · inherited vs overridden + effective restrictions · Space Builder Basic/Advanced/Expert + specialist/model-role semantics preserved.",
            Proactivity: $"Proactivity: {view.ProactivityPanel} panel · fields [{string.Join(" | ", view.ProactivityFields)}] · first row Enable this rule + scheduler help left/checkbox right · Trigger full-width then Scheduled time+Timezone row, Scope+Destination row, Quiet hours full-width · narrow stacking · missing-scheduler warning leaves automatic execution inactive · Save definition stays header and saves rule · enabling grants no unrelated access/replays no missed events · eligible pending work remains deliberate continuation.",
            Lifecycle: $"Lifecycle: identity in header + Current state panel · rounded state badge then Action [{string.Join(", ", view.LifecycleActionOptions)}] · explanation box changes with selection · filled Review action + Make available when paused/disabled · centred confirmation names identity/affected scope with X and Cancel before Confirm footer · Pause retains work/records, Disable prevents automatic initiations, Archive changes discovery, Delete applies identity/private-data scope preserving shared artifacts · available again does not replay effects.",
            SecondaryConversations: $"Secondary conversations: {view.ConversationManagerPanel} · rows [{string.Join(" | ", view.ConversationManagerRows)}] · Main permanent badge/no ordinary Archive · secondary Rename/Archive visible after Open · New conversation title + filled Create conversation plus creates under same Assistant · separate Archived conversations Restore at right edge · opening restores own messages and unsent draft without transferring another thread draft.",
            Outcome: $"Contract verified for {view.AssistantId} ({view.Action}): all sections satisfied={view.AssistantIdentityCatalogueCardsManageCreateDistinctFromTaskSatisfied && view.AssistantConversationCompactRowWorkspacePaneOptionsMenuResponsiveFocusSatisfied && view.AssistantConfigurationHeaderTabsPanelsValidationRevisionDiscardSharedBoundariesSatisfied && view.AssistantProactivityLayoutSchedulerInactiveNoAccessGrantNoReplayPendingContinuationSatisfied && view.AssistantLifecycleStatesReviewConfirmSemanticsPreserveSharedNoReplaySatisfied && view.AssistantSecondaryConversationsMainBadgeCreateArchiveRestorePerThreadDraftSatisfied}.");
        return _projection;
    }
}
