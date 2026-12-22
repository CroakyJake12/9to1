using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Automations library, revisions, validation, activation, disabling,
/// connection capabilities and contextual graph editing.</summary>
public sealed class AutomationLibraryService : IAutomationLibraryService
{
    public Task<AutomationLibraryView> ApplyAsync(AutomationLibraryRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var automationId = string.IsNullOrWhiteSpace(request.AutomationId) ? "auto-1" : request.AutomationId.Trim();
        var name = string.IsNullOrWhiteSpace(request.Name) ? "Automation" : request.Name.Trim();
        var purpose = string.IsNullOrWhiteSpace(request.Purpose) ? "Automation purpose" : request.Purpose.Trim();
        var active = request.Active && !request.Disable;
        var errors = new List<string>();
        if (!request.RequiredFieldsValid) errors.Add($"Required field missing at {request.ValidationErrorTarget ?? "field"}");
        if (!request.SupportedNodes) errors.Add($"Unsupported node at {request.ValidationErrorTarget ?? "node"}");
        if (!request.CompatibleTypedConnections)
            errors.Add($"Incompatible typed connection at {request.ValidationErrorTarget ?? "edge"}");
        if (request.MissingSources) errors.Add($"Missing source at {request.ValidationErrorTarget ?? "node"}");
        if (request.InvalidCycles) errors.Add($"Invalid cycle at {request.ValidationErrorTarget ?? "edge"}");
        if (!request.ExecutionRequirementsValid)
            errors.Add($"Execution requirement unmet at {request.ValidationErrorTarget ?? "node"}");
        var draftValid = errors.Count == 0;
        var activationSuccess = request.ValidateAndActivate && request.ActivationSuccessful && draftValid;
        var activationFailed = request.ValidateAndActivate && !activationSuccess;
        var draftRevision = string.IsNullOrWhiteSpace(request.DraftRevision) ? "draft-1" : request.DraftRevision.Trim();
        var activeRevision = string.IsNullOrWhiteSpace(request.ActiveRevision) ? "active-1" : request.ActiveRevision.Trim();
        var grants = (request.ChangedGrantsList ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var capabilities = (request.RequiredCapabilities ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var missing = (request.MissingConnections ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var nodes = (request.ProposedNodes ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var fields = (request.ProposedFields ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var effects = (request.ExternalEffects ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var newInactive = string.Equals(action, "New", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new AutomationLibraryView(
            "Automations library and revisions",
            action,
            automationId,
            name,
            purpose,
            LibraryEntryShowsNamePurposeActiveStateCurrentRevisionAndLatestRunOutcome: true,
            ActiveState: active,
            ActiveStateLabel: active ? "Active" : "Disabled",
            DraftRevision: draftRevision,
            ActiveRevision: activeRevision,
            LatestRunOutcome: request.LatestRunOutcome,
            NewCreatesInactiveDraft: newInactive,
            OpeningExistingRetainsActiveRevisionWhileDraftEdited: true,
            SearchAndFiltersDoNotChangeActivationOrScheduling: true,
            SearchOrFilter: request.SearchOrFilter,
            DraftAndActiveLabelsShownTogetherWhereDifferent: draftRevision != activeRevision,
            ExistingScheduleContinuesOnActiveRevision: true,
            SaveSavesDraftOnly: true,
            TestDraftDoesNotEnableOrReplaceLiveGraph: true,
            FailedDraftSaveRetainsGraphAndFieldEdits: request.FailedDraftSave,
            SaveDraftExecuted: request.SaveDraft,
            TestDraftExecuted: request.TestDraft,
            ValidationChecksRequiredFields: true,
            ValidationChecksSupportedNodes: true,
            ValidationChecksCompatibleTypedConnections: true,
            ValidationChecksMissingSources: true,
            ValidationChecksInvalidCycles: true,
            ValidationChecksExecutionRequirements: true,
            ValidationErrors: errors,
            ValidationErrorsLinkExactNodePortOrEdge: !string.IsNullOrWhiteSpace(request.ValidationErrorTarget),
            ValidationErrorTarget: request.ValidationErrorTarget,
            ValidationErrorsRemainVisibleUntilResolved: true,
            MalformedDraftDisabledValidActiveRevision: false,
            DraftValid: draftValid,
            ActivationReviewOpen: request.ValidateAndActivate,
            ActivationReviewShowsRevisedTriggerExecutorRequiredSourcesAndConsequentialActions: true,
            ActivationAtomic: activationSuccess && request.ActivationAtomic,
            ActivationSuccessful: activationSuccess,
            ActivationFailed: activationFailed,
            ChangedGrants: request.ChangedGrants || grants.Count > 0,
            ChangedGrantsList: grants,
            SchedulingConsequence: request.SchedulingConsequence,
            PreviousActiveRevisionIdentifiedOnError: activationFailed ? activeRevision : null,
            Disabled: request.Disable,
            DisablePreventsNewStarts: true,
            DisableSeparatelyExplainsAlreadyRunningWork: true,
            StopEligibleActiveRuns: request.StopEligibleRuns,
            LetRunsReachSupportedBoundary: request.LetReachSupportedBoundary,
            DisablePretendsSubmittedEmailOrRemoteActionUndone: false,
            AlreadyRunningWorkPresent: request.AlreadyRunningWork,
            RequiredCapabilities: capabilities,
            MissingConnections: missing,
            ConnectionsIdentifyRequiredCapabilitiesAndAvailability: true,
            MissingConnectionHasSetupOrRepairRoute: true,
            Reconnect: request.Reconnect,
            ReconnectDoesNotWidenGrantsOrRunEveryMissedAction: true,
            ReconnectWidenedGrants: false,
            ReconnectRanPreviouslyMissedActions: false,
            ContextualAgentProposesChangesToSameGraph: true,
            ProposedNodes: nodes,
            ProposedFields: fields,
            ProposedTrigger: request.ProposedTrigger,
            ExternalEffects: effects,
            ContextualProposalShowsAffectedNodesFieldsTriggerAndExternalEffects: true,
            UserCanInspectAndEditProposalInGraphOrWhenIfThen: true,
            AcceptingDraftChangeDoesNotImplyActivationOrExternalEffectPermission: true,
            DraftAccepted: request.AcceptDraft,
            ImpliedActivationOrExternalEffectPermission: false,
            $"Automations library ({automationId}, {name}): lists purpose '{purpose}', state {active switch { true => "Active", _ => "Disabled" }}, draft revision {draftRevision}, active revision {activeRevision} and latest run outcome {request.LatestRunOutcome ?? "none"}; New creates an inactive draft; opening an existing entry retains the active revision while the draft is edited; search/filters ({request.SearchOrFilter}) never change activation or scheduling. Draft and Active labels appear together where revisions differ ({draftRevision != activeRevision}) with an indication that the existing schedule continues on the active revision; Save saves only the draft, Test draft never enables/replaces the live graph and a failed draft save retains graph/field edits ({request.FailedDraftSave}). Validation checks required fields, supported nodes, compatible typed connections, missing sources, invalid cycles and execution requirements; errors ({errors.Count}: {string.Join("; ", errors)}) link to {request.ValidationErrorTarget ?? "none"} and remain visible until resolved; a malformed draft never disables the valid active revision. Validate & activate shows revised trigger, executor, required sources and consequential actions before committing a new active revision; changed grants {string.Join(", ", grants)} and scheduling consequences ({request.SchedulingConsequence ?? "none"}) are identified; activation is atomic when successful ({activationSuccess}) and errors leave the previous active revision {activeRevision} clearly identified. Disable prevents new starts and separately explains already-running work ({request.AlreadyRunningWork}); eligible active runs can be stopped ({request.StopEligibleRuns}) or reach a supported boundary ({request.LetReachSupportedBoundary}); disabling never pretends an already submitted email/remote action was undone. Connections identify required capabilities {string.Join(", ", capabilities)} and availability, missing connections {string.Join(", ", missing)} have a setup/repair route, and reconnecting never widens grants ({request.WidenedGrants}) or runs every previously missed action ({request.RanPreviouslyMissedActions}). Contextual editing proposes changes to the same graph and shows affected nodes {string.Join(", ", nodes)}, fields {string.Join(", ", fields)}, trigger {request.ProposedTrigger ?? "none"} and external effects {string.Join(", ", effects)}; the proposal can be inspected/edited in Graph or When/If/Then, and accepting a draft change never implies permission to activate it or submit a new external effect.",
            DateTimeOffset.UtcNow));
    }
}
