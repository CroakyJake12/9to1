using NineToOne.V10.Contracts;
using NineToOne.V10.Information;
using NineToOne.V10.Intelligence;
using NineToOne.V10.Platform;
using NineToOne.V10.Product;
using NineToOne.V10.Support;

namespace NineToOne.V10.Host;

public sealed record CheckResult(string Name, bool Passed, string Detail, double ElapsedMs);

public sealed record VerificationReport(string RuntimeVersion, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string DataDirectory, IReadOnlyList<CheckResult> Checks)
{
    public bool AllPassed => Checks.All(check => check.Passed);
    public int PassedCount => Checks.Count(check => check.Passed);
    public int FailedCount => Checks.Count(check => !check.Passed);
}

/// <summary>Runtime verification workflows over real foundation operations and durable state.</summary>
public sealed class VerificationRunner
{
    private readonly V10Runtime _runtime;
    private readonly string _ownerPassword;

    public VerificationRunner(V10Runtime runtime, string ownerPassword)
    {
        _runtime = runtime;
        _ownerPassword = ownerPassword;
    }

    public async Task<VerificationReport> RunAllAsync()
    {
        var started = DateTimeOffset.UtcNow;
        var checks = new List<CheckResult>();
        await Add(checks, "governance.ownership-catalogue-and-aliases", GovernanceAsync).ConfigureAwait(false);
        await Add(checks, "trust.deny-by-default", DenyByDefaultAsync).ConfigureAwait(false);
        await Add(checks, "trust.exact-approval-and-idempotency", ApprovalAsync).ConfigureAwait(false);
        await Add(checks, "trust.exact-approval-preservation", ExactApprovalPreservationAsync).ConfigureAwait(false);
        await Add(checks, "trust.revocation-secrets-sandbox", RevocationSecretsSandboxAsync).ConfigureAwait(false);
        await Add(checks, "trust.account-recovery", RecoveryAsync).ConfigureAwait(false);
        await Add(checks, "info.resources-files-conflict-retention", ResourcesAndFilesAsync).ConfigureAwait(false);
        await Add(checks, "info.resource-open-contract", ResourceOpenContractAsync).ConfigureAwait(false);
        await Add(checks, "info.export-contract", ExportContractAsync).ConfigureAwait(false);
        await Add(checks, "info.draft-save-contract", DraftSaveContractAsync).ConfigureAwait(false);
        await Add(checks, "info.saving-synced-status", SavingSyncedStatusAsync).ConfigureAwait(false);
        await Add(checks, "info.host-composition", HostCompositionAsync).ConfigureAwait(false);
        await Add(checks, "info.sync-operations", SyncOperationsAsync).ConfigureAwait(false);
        await Add(checks, "info.device-scope", DeviceScopeAsync).ConfigureAwait(false);
        await Add(checks, "info.app-registration", AppRegistrationAsync).ConfigureAwait(false);
        await Add(checks, "info.ai-proposal-review", AiProposalReviewAsync).ConfigureAwait(false);
        await Add(checks, "info.external-effects", ExternalEffectsAsync).ConfigureAwait(false);
        await Add(checks, "info.concurrent-edits", ConcurrentEditsAsync).ConfigureAwait(false);
        await Add(checks, "info.revocation-narrowing", RevocationNarrowingAsync).ConfigureAwait(false);
        await Add(checks, "info.collaboration-roles", CollaborationRolesAsync).ConfigureAwait(false);
        await Add(checks, "info.canonical-artifact-links", CanonicalArtifactLinksAsync).ConfigureAwait(false);
        await Add(checks, "info.typed-operations", TypedOperationsAsync).ConfigureAwait(false);
        await Add(checks, "info.storage-execution-boundary", StorageExecutionBoundaryAsync).ConfigureAwait(false);
        await Add(checks, "info.live-links-snapshots", LiveLinksSnapshotsAsync).ConfigureAwait(false);
        await Add(checks, "trust.separate-permission-controls", SeparatePermissionControlsAsync).ConfigureAwait(false);
        await Add(checks, "trust.effective-permission-composition", EffectivePermissionCompositionAsync).ConfigureAwait(false);
        await Add(checks, "trust.capture-permissions", CapturePermissionsAsync).ConfigureAwait(false);
        await Add(checks, "trust.browser-native-scope", BrowserNativeScopeAsync).ConfigureAwait(false);
        await Add(checks, "info.search-filtering-and-anchors", SearchAsync).ConfigureAwait(false);
        await Add(checks, "info.transactions-sync-undo-transfer", TransactionsSyncUndoTransferAsync).ConfigureAwait(false);
        await Add(checks, "info.transfer-payload-copy-move-cancel", TransferPayloadAsync).ConfigureAwait(false);
        await Add(checks, "info.offline-partial-failure", OfflinePartialAsync).ConfigureAwait(false);
        await Add(checks, "info.references-backlinks-replay", ReferencesBacklinksReplayAsync).ConfigureAwait(false);
        await Add(checks, "info.replay-review-agent-continuation", ReplayReviewAgentContinuationAsync).ConfigureAwait(false);
        await Add(checks, "info.ai-search-evidence", AiSearchEvidenceAsync).ConfigureAwait(false);
        await Add(checks, "platform.windows-workspaces-jobs", PlatformWindowsJobsAsync).ConfigureAwait(false);
        await Add(checks, "platform.leases-updates-devices-distributed", PlatformLeasesUpdatesDevicesAsync).ConfigureAwait(false);
        await Add(checks, "platform.subcomputer-admission-suspend-recovery", SubComputerAdmissionAsync).ConfigureAwait(false);
        await Add(checks, "interface.themes-and-commands", ThemesAndCommandsAsync).ConfigureAwait(false);
        await Add(checks, "interface.notifications-a11y-editor-ui", NotificationsAccessibilityEditorUiAsync).ConfigureAwait(false);
        await Add(checks, "interface.shared-cui-workspaces", SharedCuiWorkspacesAsync).ConfigureAwait(false);
        await Add(checks, "intel.thread-goal-checkpoint", ThreadGoalCheckpointAsync).ConfigureAwait(false);
        await Add(checks, "intel.user-direction", UserDirectionAsync).ConfigureAwait(false);
        await Add(checks, "intel.shared-agent-identities", SharedAgentIdentitiesAsync).ConfigureAwait(false);
        await Add(checks, "intel.task-continuation", TaskContinuationAsync).ConfigureAwait(false);
        await Add(checks, "intel.work-state", WorkStateAsync).ConfigureAwait(false);
        await Add(checks, "trust.remote-operations", RemoteOperationsAsync).ConfigureAwait(false);
        await Add(checks, "intel.live-time", LiveTimeAsync).ConfigureAwait(false);
        await Add(checks, "plat.service-health-telemetry", ServiceHealthTelemetryAsync).ConfigureAwait(false);
        await Add(checks, "intel.training-boundary", TrainingBoundaryAsync).ConfigureAwait(false);
        await Add(checks, "trust.failure-contract", FailureContractAsync).ConfigureAwait(false);
        await Add(checks, "info.reference-placements", ReferencePlacementsAsync).ConfigureAwait(false);
        await Add(checks, "info.reference-inspector", ReferenceInspectorAsync).ConfigureAwait(false);
        await Add(checks, "info.proportionate-linking", ProportionateLinkingAsync).ConfigureAwait(false);
        await Add(checks, "info.placement-ownership", PlacementOwnershipAsync).ConfigureAwait(false);
        await Add(checks, "trust.optional-media", OptionalMediaAsync).ConfigureAwait(false);
        await Add(checks, "info.interruption-recovery", InterruptionRecoveryAsync).ConfigureAwait(false);
        await Add(checks, "info.partial-results-recovery", PartialResultsRecoveryAsync).ConfigureAwait(false);
        await Add(checks, "info.clipboard-payload", ClipboardPayloadAsync).ConfigureAwait(false);
        await Add(checks, "trust.agent-context-scope", AgentContextScopeAsync).ConfigureAwait(false);
        await Add(checks, "info.typed-operations-cross-interface", CrossInterfaceOperationsAsync).ConfigureAwait(false);
        await Add(checks, "trust.edit-transaction-boundaries", EditTransactionBoundariesAsync).ConfigureAwait(false);
        await Add(checks, "trust.document-modes-locks", DocumentModesLocksAsync).ConfigureAwait(false);
        await Add(checks, "trust.questions-approvals", QuestionsApprovalsAsync).ConfigureAwait(false);
        await Add(checks, "info.sharing-references", SharingReferencesAsync).ConfigureAwait(false);
        await Add(checks, "trust.anchored-comments", AnchoredCommentsAsync).ConfigureAwait(false);
        await Add(checks, "info.uncertain-effects-retries", UncertainEffectRetriesAsync).ConfigureAwait(false);
        await Add(checks, "info.plan-continue-work", PlanContinueWorkAsync).ConfigureAwait(false);
        await Add(checks, "trust.inspect-control-work", InspectControlWorkAsync).ConfigureAwait(false);
        await Add(checks, "trust.assumption-review-actions", AssumptionReviewActionsAsync).ConfigureAwait(false);
        await Add(checks, "trust.correction-received-apply", CorrectionReceivedApplyAsync).ConfigureAwait(false);
        await Add(checks, "trust.assumption-cards-provenance", AssumptionCardsProvenanceAsync).ConfigureAwait(false);
        await Add(checks, "info.assumptions-bank-filters", AssumptionsBankFiltersAsync).ConfigureAwait(false);
        await Add(checks, "info.action-log-discovery-filters", ActionLogDiscoveryFiltersAsync).ConfigureAwait(false);
        await Add(checks, "trust.action-log-details-evidence", ActionLogDetailsEvidenceAsync).ConfigureAwait(false);
        await Add(checks, "trust.action-receipt-diff-source", ActionLogReceiptDiffSourceAsync).ConfigureAwait(false);
        await Add(checks, "trust.exact-pending-approvals", ActionLogExactPendingApprovalsAsync).ConfigureAwait(false);
        await Add(checks, "trust.context-compaction-controls-retained", ContextCompactionRetainedRecordsAsync).ConfigureAwait(false);
        await Add(checks, "platform.contextual-agent-lifecycle", ContextualAgentLifecycleAsync).ConfigureAwait(false);
        await Add(checks, "trust.haven-browser-context", HavenBrowserContextAsync).ConfigureAwait(false);
        await Add(checks, "platform.haven-active-work-continuation", HavenActiveWorkContinuationAsync).ConfigureAwait(false);
        await Add(checks, "trust.useful-without-ai", UsefulWithoutAiAsync).ConfigureAwait(false);
        await Add(checks, "intel.dulche-boundary", DulcheBoundaryAsync).ConfigureAwait(false);
        await Add(checks, "intel.memory-tools-compute-routing-residency", MemoryToolsComputeRoutingAsync).ConfigureAwait(false);
        await Add(checks, "intel.blitz-and-training", BlitzTrainingAsync).ConfigureAwait(false);
        await Add(checks, "dev.extensions-projects-sources", DevelopmentExtensionsSourcesAsync).ConfigureAwait(false);
        await Add(checks, "dev.build-deploy-redaction-diagnostics", DevelopmentBuildDeployAsync).ConfigureAwait(false);
        return new VerificationReport(V10Runtime.RuntimeVersion, started, DateTimeOffset.UtcNow, _runtime.DataDirectory, checks);
    }

    private static async Task Add(List<CheckResult> checks, string name, Func<Task<string>> body)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var detail = await body().ConfigureAwait(false);
            checks.Add(new CheckResult(name, true, detail, watch.Elapsed.TotalMilliseconds));
        }
        catch (Exception exception)
        {
            checks.Add(new CheckResult(name, false, $"{exception.GetType().Name}: {exception.Message}", watch.Elapsed.TotalMilliseconds));
        }
    }

    private async Task<string> GovernanceAsync()
    {
        var rt = _runtime;
        RequestContext ctx() => rt.OwnerContext;
        await rt.Ownership.RegisterAsync(new CapabilityDescriptor
        {
            CapabilityId = "verify.ownership.alpha",
            Version = "10.1.0",
            Owner = "F-VERIFY",
            Provider = "v10-runtime",
            Consumers = ["F-VERIFY"],
            EntryPoints = ["verify.ownership.alpha"],
            Effects = [EffectClass.Pure],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64"],
            BackendMatrix = ["in-process"],
            Description = "Ownership catalogue verification capability."
        }, ctx()).ConfigureAwait(false);
        var validation = await rt.Ownership.ValidateAsync(ctx()).ConfigureAwait(false);
        Expect(validation.Valid, "ownership catalogue validation failed: " + string.Join("; ", validation.Issues));
        await ExpectV10Async(
            () => rt.Ownership.RegisterAsync(new CapabilityDescriptor
            {
                CapabilityId = "verify.ownership.alpha",
                Version = "10.1.0",
                Owner = "F-OTHER",
                Provider = "other",
                EntryPoints = ["alpha"],
                Effects = [EffectClass.Pure],
                RequiredScopes = ["use"],
                PlatformMatrix = ["linux-x64"],
                BackendMatrix = ["in-process"]
            }, ctx()),
            "platform.capability_duplicate_owner",
            "duplicate owner registration").ConfigureAwait(false);
        var alias = await rt.Aliases.ResolveAsync("CUI", ctx()).ConfigureAwait(false);
        Expect(alias is not null && alias.CanonicalIdentifier == "9UI", "CUI alias did not resolve to 9UI");
        await ExpectV10Async(() => rt.Aliases.RegisterAsync("CUI", "Not 9UI", "x", true, "", ctx()), "platform.alias_conflict", "alias conflict").ConfigureAwait(false);
        var aliases = await rt.Aliases.ListAsync(ctx()).ConfigureAwait(false);
        Expect(aliases.Count >= 9, $"expected at least 9 seeded aliases, got {aliases.Count}");
        return $"{validation.Issues.Count} ownership issues; {aliases.Count} legacy aliases; duplicate-owner refused";
    }

    private async Task<string> DenyByDefaultAsync()
    {
        var rt = _runtime;
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-stranger", PrincipalKind.User, "Verify Stranger", "stranger-pass-1234").ConfigureAwait(false);
        var decision = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(stranger.Principal, stranger.SessionId, "resource.read", "10.1.0", new ResourceRef("doc-1", rt.Owner.PrincipalId, "document"), stranger.Scope, ["read"], EffectClass.LocalRead),
            stranger).ConfigureAwait(false);
        Expect(decision.Kind == PolicyDecisionKind.Deny && decision.ReasonCode == "no_matching_grant", $"expected no_matching_grant, got {decision.Kind}/{decision.ReasonCode}");
        var unregistered = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(rt.Owner, rt.OwnerSession.SessionId, "verify.unregistered", "10.1.0", new ResourceRef("x", "F-VERIFY", "x"), rt.OwnerScope, ["use"], EffectClass.Pure),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(unregistered.Kind == PolicyDecisionKind.Deny && unregistered.ReasonCode == "capability_unregistered", "unregistered capability was allowed");
        var revoked = await rt.Identity.RevokeSessionAsync(stranger.SessionId!, "verification", stranger).ConfigureAwait(false);
        Expect(revoked.Fenced && !await rt.Identity.ValidateSessionAsync(stranger.SessionId!, stranger).ConfigureAwait(false), "revoked session remained active");
        return "unpermitted principal denied (no grant), unregistered capability denied, revoked session invalid";
    }

    private async Task<string> ApprovalAsync()
    {
        var rt = _runtime;
        await rt.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
        {
            CapabilityId = "test.external",
            Version = "10.1.0",
            Owner = "F-DEV",
            Provider = "v10-runtime",
            EntryPoints = ["test.external"],
            Effects = [EffectClass.ExternalIrreversible],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64"],
            BackendMatrix = ["in-process"]
        }, rt.OwnerContext).ConfigureAwait(false);
        var reviewer = await rt.RegisterAndAuthenticateAsync("user:verify-reviewer", PrincipalKind.User, "Verify Reviewer", "reviewer-pass-1234").ConfigureAwait(false);
        var target = new ResourceRef("external-doc", rt.Owner.PrincipalId, "document");
        var requested = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "test.external", "10.1.0", [target], ["1"], rt.OwnerScope, "Send external request", ApprovalRisk.High, "params-hash-1"),
            rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Permissions.DecideApprovalAsync(requested.ApprovalId, true, null, rt.OwnerContext), "trust.approval_separation_required", "self approval").ConfigureAwait(false);
        var decided = await rt.Permissions.DecideApprovalAsync(requested.ApprovalId, true, ["exact"], reviewer).ConfigureAwait(false);
        Expect(decided.State == ApprovalState.Approved, "reviewer did not approve the exact request");
        OperationEnvelope Operation(string hash, string revision = "1", string? approvalRef = null, string idempotency = "idem-external-1", string operationId = "ext-op-1", string? approval = null) => new(
            operationId,
            rt.Owner,
            "test.external",
            "10.1.0",
            target,
            revision,
            rt.OwnerScope,
            EffectClass.ExternalIrreversible,
            idempotency,
            approvalRef ?? approval ?? requested.ApprovalId,
            hash,
            "send",
            RiskClass.High,
            rt.OwnerSession.SessionId);
        var badParams = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId, Operation("different-hash"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!badParams.Valid && badParams.Reason == "parameters_mismatch", $"changed parameters were not rejected: {badParams.Reason}");
        var badTarget = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId, Operation("params-hash-1", "2"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!badTarget.Valid && badTarget.Reason == "target_or_revision_mismatch", $"changed target revision was not rejected: {badTarget.Reason}");
        var good = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId, Operation("params-hash-1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(good.Valid, "exact approval should validate");
        var handler = new CountingOperationHandler();
        var dispatch = await rt.Operations.ExecuteAsync(Operation("params-hash-1"), "payload", handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(dispatch.Receipt.State == OperationState.Committed && !dispatch.Replayed && handler.Calls == 1, "exact external operation did not commit once");
        Expect(dispatch.Receipt.Audit is not null, "operation receipt has no audit receipt");
        var replay = await rt.Operations.ExecuteAsync(Operation("params-hash-1"), "payload", handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(replay.Replayed && handler.Calls == 1, "idempotent replay executed the handler twice");
        var consumed = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId, Operation("params-hash-1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!consumed.Valid && consumed.Reason == "approval_consumed", $"approval reuse was not refused: {consumed.Reason}");
        var withoutApproval = Operation("params-hash-1", "1", null, "idem-no-approval", "ext-op-2") with { ApprovalRef = null };
        var denied = await rt.Operations.ExecuteAsync(withoutApproval, "payload", handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(denied.Receipt.State == OperationState.Denied && denied.Receipt.Error?.Code == "trust.approval_required" && handler.Calls == 1, "unapproved external effect was not denied");
        return "self-approval denied; changed parameters/revision rejected; exact operation committed once; idempotent replay held; approval single-use; missing approval denied";
    }

    private async Task<string> ExactApprovalPreservationAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var sourceRef = new ResourceRef("verify-approval-source", owner, "document");
        var targetRef = new ResourceRef("verify-approval-target", owner, "document");
        var otherRef = new ResourceRef("verify-approval-target-2", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(sourceRef, "Approval source", "document", "1.0.0", "document", Classification.Private, "source state content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(targetRef, "Approval target", "document", "1.0.0", "document", Classification.Private, "target state content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(otherRef, "Approval target two", "document", "1.0.0", "document", Classification.Private, "other content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-approval-reader", PrincipalKind.User, "Approval Reader", "approval-reader-pass").ConfigureAwait(false);
        var reviewer = await rt.RegisterAndAuthenticateAsync("user:verify-approval-reviewer", PrincipalKind.User, "Approval Reviewer", "approval-reviewer-pass").ConfigureAwait(false);
        var sourceGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{owner}/document/{sourceRef.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);

        var dismissedRequest = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "test.external", "10.1.0", [targetRef], ["1"], rt.OwnerScope,
                "Send external approval-preservation request", ApprovalRisk.High, "approval-preserve-hash"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(dismissedRequest.Caller == rt.Owner &&
               dismissedRequest.Action == new CapabilityRef("test.external", "10.1.0") &&
               dismissedRequest.Targets.Count == 1 && dismissedRequest.Targets[0] == targetRef &&
               dismissedRequest.ExpectedRevisions.SequenceEqual(["1"], StringComparer.Ordinal) &&
               dismissedRequest.Scope == rt.OwnerScope &&
               dismissedRequest.Consequence == "Send external approval-preservation request" &&
               dismissedRequest.Risk == ApprovalRisk.High &&
               dismissedRequest.ExactParametersHash == "approval-preserve-hash" &&
               dismissedRequest.State == ApprovalState.Pending,
            "approval request did not identify caller, action, target, revision, scope, consequence and exact parameters");

        var dismissed = await rt.Permissions.WithdrawApprovalAsync(dismissedRequest.ApprovalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(dismissed.State == ApprovalState.Withdrawn && dismissed.DecidedBy is null &&
               dismissed.Targets[0] == targetRef && dismissed.ExpectedRevisions.SequenceEqual(["1"], StringComparer.Ordinal),
            "dismissing/cancelling a pending approval did not preserve its identified request and withdrawn state");
        var sourceAfterDismiss = await rt.Resources.ResolveAsync(sourceRef, rt.OwnerContext).ConfigureAwait(false);
        var targetAfterDismiss = await rt.Resources.ResolveAsync(targetRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(sourceAfterDismiss.Resource?.Ref.Revision == "1" && sourceAfterDismiss.Resource?.Content == "source state content" &&
               targetAfterDismiss.Resource?.Ref.Revision == "1" && targetAfterDismiss.Resource?.Content == "target state content",
            "dismissing/cancelling an approval changed the source or target state");
        var grantsAfterDismiss = await rt.Permissions.ListGrantsAsync(reader.Principal.PrincipalId, null, rt.OwnerContext).ConfigureAwait(false);
        var previousGrant = grantsAfterDismiss.SingleOrDefault(grant => grant.GrantId == sourceGrant.GrantId);
        var readerAfterDismiss = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(reader.Principal, reader.SessionId, "resource.read", "10.1.0", sourceRef, reader.Scope, ["read"], EffectClass.LocalRead),
            reader).ConfigureAwait(false);
        Expect(previousGrant is not null && previousGrant.State == GrantState.Effective && previousGrant.Scopes.SequenceEqual(["read"], StringComparer.Ordinal) &&
               readerAfterDismiss.Kind == PolicyDecisionKind.Allow,
            "dismissing/cancelling an approval revoked the previous grant or source access");

        OperationEnvelope Operation(string id, PrincipalRef actor, string capability, ResourceRef target, string revision,
            string hash, Scope scope, string approvalId) => new(
            id, actor, capability, "10.1.0", target, revision, scope, EffectClass.ExternalIrreversible,
            "idem-" + id, approvalId, hash, "send", RiskClass.High, rt.OwnerSession.SessionId);

        var withdrawnValidation = await rt.Permissions.ValidateApprovalAsync(dismissedRequest.ApprovalId,
            Operation("approval-withdrawn-op", rt.Owner, "test.external", targetRef, "1", "approval-preserve-hash", rt.OwnerScope, dismissedRequest.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(!withdrawnValidation.Valid && withdrawnValidation.Reason == "approval_state:Withdrawn",
            $"withdrawn approval was still usable: {withdrawnValidation.Reason}");

        var requested = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "test.external", "10.1.0", [targetRef], ["1"], rt.OwnerScope,
                "Send exact approved request", ApprovalRisk.High, "approval-exact-hash"),
            rt.OwnerContext).ConfigureAwait(false);
        var approved = await rt.Permissions.DecideApprovalAsync(requested.ApprovalId, true, ["exact"], reviewer).ConfigureAwait(false);
        Expect(approved.State == ApprovalState.Approved && approved.DecidedBy == reviewer.Principal &&
               approved.Conditions is not null && approved.Conditions.SequenceEqual(["exact"], StringComparer.Ordinal),
            "reviewer did not approve the exact request with its conditions");

        var changedCaller = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-caller", reviewer.Principal, "test.external", targetRef, "1", "approval-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        var changedAction = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-action", rt.Owner, "test.other", targetRef, "1", "approval-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        var changedTarget = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-target", rt.Owner, "test.external", otherRef, "1", "approval-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        var changedRevision = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-revision", rt.Owner, "test.external", targetRef, "2", "approval-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        var changedScope = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-scope", rt.Owner, "test.external", targetRef, "1", "approval-exact-hash",
                new Scope(rt.OwnerScope.TenantId, rt.OwnerScope.WorkspaceId, rt.OwnerScope.PrincipalId, "different-purpose"), requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        var changedParameters = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-changed-params", rt.Owner, "test.external", targetRef, "1", "different-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(!changedCaller.Valid && changedCaller.Reason == "caller_mismatch" &&
               !changedAction.Valid && changedAction.Reason == "action_mismatch" &&
               !changedTarget.Valid && changedTarget.Reason == "target_or_revision_mismatch" &&
               !changedRevision.Valid && changedRevision.Reason == "target_or_revision_mismatch" &&
               !changedScope.Valid && changedScope.Reason == "scope_mismatch" &&
               !changedParameters.Valid && changedParameters.Reason == "parameters_mismatch",
            "a changed caller/action/target/revision/scope/parameters reused the exact approval");
        var stillValid = await rt.Permissions.ValidateApprovalAsync(requested.ApprovalId,
            Operation("approval-exact-op", rt.Owner, "test.external", targetRef, "1", "approval-exact-hash", rt.OwnerScope, requested.ApprovalId),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(stillValid.Valid && stillValid.Reason == "valid" && stillValid.Approval?.State == ApprovalState.Approved,
            "a rejected changed-condition recheck consumed or invalidated the exact approval");

        return "approval identifies caller/action/targets/revisions/scope/consequence/parameters; dismiss/cancel preserves the prior grant and source/target state; changed caller/action/target/revision/scope/parameters are refused without reusing the approval; exact conditions still validate and are not consumed by validation";
    }

    private async Task<string> RevocationSecretsSandboxAsync()
    {
        var rt = _runtime;
        var issued = await rt.Permissions.IssueGrantAsync(new GrantInput("user:verify-temp", "resource.read", "user:jacob/document/*", ["read", "use"]), rt.OwnerContext).ConfigureAwait(false);
        var tempCtx = RequestContext.For(new PrincipalRef("user:verify-temp", PrincipalKind.User), new Scope("local", "main", "user:verify-temp"));
        var target = new ResourceRef("doc-any", rt.Owner.PrincipalId, "document");
        AuthorizationRequest Request() => new(tempCtx.Principal, null, "resource.read", "10.1.0", target, tempCtx.Scope, ["read"], EffectClass.LocalRead);
        var before = await rt.Permissions.EvaluateAsync(Request(), tempCtx).ConfigureAwait(false);
        Expect(before.Kind == PolicyDecisionKind.Allow, "temporary grant was not effective before revocation");
        var revokedGrant = await rt.Permissions.RevokeGrantAsync(issued.GrantId, "verification", rt.OwnerContext).ConfigureAwait(false);
        Expect(revokedGrant.Fenced, "grant revocation did not fence admission");
        var after = await rt.Permissions.EvaluateAsync(Request(), tempCtx).ConfigureAwait(false);
        Expect(after.Kind == PolicyDecisionKind.Deny, "revoked grant still authorised admission");
        var access = await rt.Permissions.RevokeAccessAsync("user:verify-temp2", new ResourceRef("doc-x", rt.Owner.PrincipalId, "document"), "verification", rt.OwnerContext).ConfigureAwait(false);
        Expect(access.Fenced, "access revocation did not fence admission");

        var secretValue = "v10-secret-value-9f8e7d6c";
        var stored = await rt.Vault.PutAsync("verify-secret", "vault", "verify-secret", secretValue, Classification.Secret, rt.Owner.PrincipalId, ["F-DEV.build", rt.Owner.PrincipalId], "90d", rt.OwnerContext).ConfigureAwait(false);
        Expect(stored.Metadata.Version == "1", "secret version was not recorded");
        string? captured = null;
        var use = await rt.Vault.UseAsync(
            "verify-secret",
            "F-DEV.build",
            "verify-build-injection",
            async (plain, token) => { token.ThrowIfCancellationRequested(); captured = plain; return await Task.FromResult(V10Hashing.Sha256(plain)).ConfigureAwait(false); },
            rt.OwnerContext).ConfigureAwait(false);
        Expect(captured == secretValue && use.Result == V10Hashing.Sha256(secretValue), "vault did not deliver the scoped consumer callback");
        Expect(!V10Json.Serialize(use.Receipt).Contains(secretValue, StringComparison.Ordinal), "secret value leaked into the use receipt");
        var metadata = await rt.Vault.GetMetadataAsync("verify-secret", rt.OwnerContext).ConfigureAwait(false);
        Expect(!V10Json.Serialize(metadata).Contains(secretValue, StringComparison.Ordinal), "secret value leaked into metadata");
        Expect(!File.ReadAllText(Path.Combine(rt.DataDirectory, "audit.jsonl")).Contains(secretValue, StringComparison.Ordinal), "secret value leaked into the audit log");
        await ExpectV10Async(() => rt.Vault.UseAsync("verify-secret", "not.allowed", "build", (plain, token) => Task.FromResult(plain), rt.OwnerContext), "trust.secret_use_denied", "secret consumer scope").ConfigureAwait(false);
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-vault-stranger", PrincipalKind.User, "Vault Stranger", "vault-stranger-pass-1234").ConfigureAwait(false);
        await ExpectV10Async(() => rt.Vault.GetMetadataAsync("verify-secret", stranger), "trust.permission_denied", "secret metadata scope").ConfigureAwait(false);
        var deletion = await rt.Vault.DeleteAsync("verify-secret", rt.OwnerContext).ConfigureAwait(false);
        Expect(deletion.Completed && deletion.BlockedReasons.Count > 0, "secret deletion did not disclose delivered-value/backup limitations");
        await ExpectV10Async(() => rt.Vault.GetMetadataAsync("verify-secret", rt.OwnerContext), "trust.secret_unavailable", "deleted secret").ConfigureAwait(false);

        var policy = new SandboxPolicy("verify-policy", ["fs.read"], ["/workspace"], "deny", ["worker"], new SandboxLimits(1000, 256, 0, 30));
        var lease = await rt.Sandbox.CreateLeaseAsync(policy, rt.Owner, rt.OwnerContext).ConfigureAwait(false);
        var extended = await rt.Sandbox.ExtendAsync(lease.LeaseId, new SandboxExtension(ExtendSeconds: 5), rt.OwnerContext).ConfigureAwait(false);
        Expect(extended.ExpiresAt > lease.ExpiresAt, "sandbox extension did not extend the lease");
        var violation = await rt.Sandbox.RecordViolationAsync(lease.LeaseId, "network_connect", "blocked by declared network policy", rt.OwnerContext).ConfigureAwait(false);
        Expect(violation.Action == "terminated", "sandbox violation did not terminate the lease");
        var attestation = await rt.Sandbox.AttestAsync(lease.LeaseId, rt.OwnerContext).ConfigureAwait(false);
        Expect(!attestation.Valid, "terminated sandbox lease should not attest as active");
        var temp = await rt.RegisterAndAuthenticateAsync("user:verify-sandbox-temp", PrincipalKind.User, "Sandbox Temp", "sandbox-temp-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(new GrantInput("user:verify-sandbox-temp", "sandbox.create", "*", ["use"]), rt.OwnerContext).ConfigureAwait(false);
        var tempLease = await rt.Sandbox.CreateLeaseAsync(policy, temp.Principal, temp).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Sandbox.ExtendAsync(tempLease.LeaseId, new SandboxExtension(AddCapabilities: ["network.raw"]), temp), "trust.permission_denied", "sandbox widening").ConfigureAwait(false);
        return "grant revocation fenced; secret brokered without value leakage; deletion limitations disclosed; sandbox violation terminated; widening required a new Guardian decision";
    }

    private async Task<string> RecoveryAsync()
    {
        var rt = _runtime;
        var contact = "recovery-contact:verify";
        var registration = await rt.Identity.RegisterPrincipalAsync(new PrincipalRegistration("user:verify-recover", PrincipalKind.User, "Recover", "recover-old-pass-123", contact), rt.OwnerContext).ConfigureAwait(false);
        var oldAuth = await rt.Identity.AuthenticateAsync(new AuthenticationRequest("user:verify-recover", "password", "recover-old-pass-123"), rt.OwnerContext).ConfigureAwait(false);
        Expect(oldAuth.Authenticated && oldAuth.Session is not null, "recovery principal initial authentication failed");
        await ExpectV10Async(() => rt.Identity.StartRecoveryAsync(new RecoveryRequest("user:verify-recover", "recovery-contact:wrong", "lost"), rt.OwnerContext), "trust.permission_denied", "wrong recovery contact").ConfigureAwait(false);
        var challenge = await rt.Identity.StartRecoveryAsync(new RecoveryRequest("user:verify-recover", contact, "lost authenticator"), rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Identity.CompleteRecoveryAsync(new RecoveryCompletion(challenge.ChallengeId, "wrong-code", "recover-new-pass-456"), rt.OwnerContext), "trust.unauthenticated", "wrong recovery code").ConfigureAwait(false);
        var completed = await rt.Identity.CompleteRecoveryAsync(new RecoveryCompletion(challenge.ChallengeId, registration.RecoveryCode, "recover-new-pass-456"), rt.OwnerContext).ConfigureAwait(false);
        Expect(completed.Recovered && completed.RevokedSessions >= 1, "recovery did not revoke old sessions");
        Expect(!await rt.Identity.ValidateSessionAsync(oldAuth.Session!.SessionId, rt.OwnerContext).ConfigureAwait(false), "old session remained active after recovery");
        var oldAgain = await rt.Identity.AuthenticateAsync(new AuthenticationRequest("user:verify-recover", "password", "recover-old-pass-123"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!oldAgain.Authenticated, "old password authenticated after recovery");
        var newAuth = await rt.Identity.AuthenticateAsync(new AuthenticationRequest("user:verify-recover", "password", "recover-new-pass-456"), rt.OwnerContext).ConfigureAwait(false);
        Expect(newAuth.Authenticated, "new password did not authenticate after recovery");
        return "real recovery-contact challenge; wrong contact/code refused; old sessions revoked; old password refused; new password accepted";
    }

    private async Task<string> ResourcesAndFilesAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var reference = new ResourceRef("verify-doc", owner, "document");
        var registered = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(reference, "Verify document", "document", "1.0.0", "document", Classification.Private, "v1 content", null, null, ["verify"]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(registered.Ref.Revision == "1", "new resource revision was not 1");
        var resolved = await rt.Resources.ResolveAsync(reference, rt.OwnerContext).ConfigureAwait(false);
        Expect(resolved.Availability == ResourceAvailability.Available && resolved.Resource?.Content == "v1 content", "resource did not resolve with content");
        var committed = await rt.Resources.CommitAsync(reference, "1", new ChangeSet("second", "v2 content"), rt.OwnerContext).ConfigureAwait(false);
        Expect(committed.Revision == "2", "commit did not create revision 2");
        await ExpectV10Async(() => rt.Resources.CommitAsync(reference, "1", new ChangeSet("stale", "bad"), rt.OwnerContext), "info.stale_revision", "stale commit").ConfigureAwait(false);
        var current = await rt.Resources.ResolveAsync(reference, rt.OwnerContext).ConfigureAwait(false);
        Expect(current.Resource?.Content == "v2 content", "stale commit overwrote the current content");
        var history = await rt.Resources.HistoryAsync(reference, rt.OwnerContext).ConfigureAwait(false);
        Expect(history.Count == 2, $"expected 2 revisions, got {history.Count}");
        var restored = await rt.Resources.RestoreRevisionAsync(reference, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(restored.Revision == "3" && restored.ParentRevision == "2", "restore did not append a new revision");
        var restoredContent = await rt.Resources.ResolveAsync(reference, rt.OwnerContext).ConfigureAwait(false);
        Expect(restoredContent.Resource?.Content == "v1 content", "restore did not restore revision content");
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-resource-stranger", PrincipalKind.User, "Resource Stranger", "resource-stranger-pass").ConfigureAwait(false);
        var denied = await rt.Resources.ResolveAsync(reference, stranger).ConfigureAwait(false);
        Expect(denied.Availability == ResourceAvailability.Denied && denied.Resource is null && !string.Equals(denied.Message, "Verify document", StringComparison.Ordinal), "denied resource disclosed its record/title");

        var root = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(new ResourceRef("verify-files-root", owner, "folder"), "Files", "folder", "1.0.0", "folder", Classification.Private, "", null, new Dictionary<string, string>()),
            rt.OwnerContext).ConfigureAwait(false);
        var folderA = await rt.Files.CreateFolderAsync(root.Ref, "A", rt.OwnerContext).ConfigureAwait(false);
        var folderB = await rt.Files.CreateFolderAsync(root.Ref, "B", rt.OwnerContext).ConfigureAwait(false);
        var file = await rt.Files.CreateAsync(folderA.Ref, "note.txt", "file", "hello file", rt.OwnerContext).ConfigureAwait(false);
        var listedA = await rt.Files.ListAsync(folderA.Ref, rt.OwnerContext).ConfigureAwait(false);
        Expect(listedA.Any(item => item.Ref.IdentityKey == file.Ref.IdentityKey), "created file was not listed in its folder");
        var moved = await rt.Files.MoveAsync(file.Ref, folderB.Ref, file.Ref.Revision!, rt.OwnerContext).ConfigureAwait(false);
        Expect(moved.Availability == ResourceAvailability.Available && moved.Resource!.Ref.IdentityKey == file.Ref.IdentityKey, "move changed the file identity");
        Expect(moved.Resource!.Metadata?["parent"] == folderB.Ref.ResourceId, "move did not update the owning container");
        var listedB = await rt.Files.ListAsync(folderB.Ref, rt.OwnerContext).ConfigureAwait(false);
        Expect(listedB.Any(item => item.Ref.IdentityKey == file.Ref.IdentityKey), "moved file was not listed in the target folder");
        var movedRef = moved.Resource!.Ref;
        var copy = await rt.Files.CopyAsync(movedRef, folderB.Ref, fork: false, rt.OwnerContext).ConfigureAwait(false);
        Expect(copy.Target.IdentityKey != copy.Source.IdentityKey, "copy did not receive a distinct identity");
        var trashed = await rt.Files.TrashAsync(movedRef, movedRef.Revision!, rt.OwnerContext).ConfigureAwait(false);
        Expect(trashed.Lifecycle == "trashed", "trash did not mark the resource trashed");
        var restoredFromTrash = await rt.Files.RestoreFromTrashAsync(movedRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(restoredFromTrash.Lifecycle == "active", "restore from trash did not reactivate the resource");
        await rt.Files.TrashAsync(movedRef, movedRef.Revision!, rt.OwnerContext).ConfigureAwait(false);
        var deleted = await rt.Files.DeleteAsync(movedRef, movedRef.Revision!, rt.OwnerContext).ConfigureAwait(false);
        Expect(deleted.Lifecycle == "deleted" && !deleted.Recoverable, "permanent delete did not complete");
        var missing = await rt.Resources.ResolveAsync(file.Ref, rt.OwnerContext).ConfigureAwait(false);
        Expect(missing.Availability == ResourceAvailability.Missing, "deleted resource still resolved");

        var heldRef = new ResourceRef("verify-held", owner, "document");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(heldRef, "Held document", "document", "1.0.0", "document", Classification.Private, "held", null, null), rt.OwnerContext).ConfigureAwait(false);
        await rt.Privacy.SetRetentionAsync(heldRef, new RetentionPolicy("legal-hold", 30, true, "verification hold"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Files.TrashAsync(heldRef, "1", rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Files.DeleteAsync(heldRef, "1", rt.OwnerContext), "info.retention_blocked", "legal hold deletion").ConfigureAwait(false);
        await rt.Privacy.SetRetentionAsync(heldRef, new RetentionPolicy("released", 30, false, "released"), rt.OwnerContext).ConfigureAwait(false);
        var heldDeleted = await rt.Files.DeleteAsync(heldRef, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(heldDeleted.Lifecycle == "deleted", "deletion did not proceed after legal hold release");
        return "identity retained across move; stale commit conflicted; restore created a new revision; denied resolve leaked nothing; file move/copy/trash/restore/delete; legal hold blocked then released";
    }

    private async Task<string> ResourceOpenContractAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string ownerApp = "app.opennotes";
        await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(ownerApp, "Open Notes", "1.0.0", ["main"], ["resource.read", "resource.write"], ["note", "folder"], ["linux-x64", "windows-x64"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(new ResourceTypeDescriptor("note", "4.0.0", "open-note", ownerApp, ["title"], ["resource.read", "resource.write"]), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(new ResourceTypeDescriptor("folder", "1.0.0", "folder", ownerApp, [], ["resource.read", "resource.write"]), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(new ResourceTypeDescriptor("folder", "1.0.0", "folder", "files", [], ["resource.read", "resource.write"]), rt.OwnerContext).ConfigureAwait(false);
        var noteRef = new ResourceRef("open-note-1", ownerApp, "note");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(noteRef, "Open contract note", "note", "4.0.0", "open-note", Classification.Private, "v1 content", null, null, ["verify"]),
            rt.OwnerContext).ConfigureAwait(false);

        var original = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "view", "open-original", Resource: noteRef),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(original.Outcome == "opened" && original.Intent == "open-original" && original.ViewMode == "view" &&
               original.RevisionPolicy == "latest" && original.Target == noteRef.WithRevision("1") &&
               original.OriginalTarget == noteRef && original.Revision == "1" && !original.RetainsSourceLink,
            "open original did not identify target, owner, latest policy, view mode and original revision");

        var qualified = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "edit", "open-original", ProviderReference: "provider://app.opennotes/note/open-note-1"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(qualified.Outcome == "opened" && qualified.ViewMode == "edit" && qualified.ProviderReference == "provider://app.opennotes/note/open-note-1" &&
               qualified.Target == noteRef.WithRevision("1") && qualified.OriginalTarget == noteRef,
            "provider-qualified open request did not resolve the original target or edit mode");
        await ExpectV10Async(
            () => rt.Open.OpenAsync(new OpenResourceRequest(ownerApp, "latest", "view", "open-original", Resource: new ResourceRef("x", "other-owner", "note")), rt.OwnerContext),
            "open.owner_mismatch", "open request with mismatched owner").ConfigureAwait(false);

        var pinnedStale = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "view", "open-original", Resource: noteRef.WithRevision("1")),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(pinnedStale.Outcome == "opened" && pinnedStale.Revision == "1", "latest policy unexpectedly pinned the supplied revision instead of opening the current source");

        var pinnedRequest = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "pinned", "view", "open-original", Resource: noteRef, Revision: "1"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(pinnedRequest.Outcome == "opened" && pinnedRequest.RevisionPolicy == "pinned" && pinnedRequest.Revision == "1",
            "pinned open request did not retain its explicit revision policy");

        var sourceFolderRef = new ResourceRef("open-source-folder", "files", "folder");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(sourceFolderRef, "Open source folder", "folder", "1.0.0", "folder", Classification.Private, "", null, null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var following = await rt.References.CreateAsync(new CreateReferenceRequest(sourceFolderRef, noteRef, "embed", "card", null), rt.OwnerContext).ConfigureAwait(false);
        var followOpen = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "view", "follow-reference", ReferenceId: following.ReferenceId),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(followOpen.Outcome == "opened" && followOpen.Target == noteRef.WithRevision("1") && followOpen.OriginalTarget == noteRef &&
               followOpen.RevisionPolicy == "follow" && followOpen.RetainsSourceLink && followOpen.ReferenceId == following.ReferenceId,
            "following a reference did not distinguish a live link from opening the original");

        var pinnedReference = await rt.References.CreateAsync(new CreateReferenceRequest(sourceFolderRef, noteRef, "embed", "pinned-card", "1"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(noteRef, "1", new ChangeSet("Second revision", "v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var stalePinnedOpen = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "pinned", "view", "follow-reference", ReferenceId: pinnedReference.ReferenceId),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(stalePinnedOpen.Outcome == "stale" && stalePinnedOpen.Target == noteRef.WithRevision("2") &&
               stalePinnedOpen.Revision == "2" && stalePinnedOpen.OriginalTarget == noteRef && stalePinnedOpen.RetainsSourceLink &&
               stalePinnedOpen.Offers is { Count: >= 2 } &&
               stalePinnedOpen.Offers.Any(offer => offer.Action == "open-current") && stalePinnedOpen.Offers.Any(offer => offer.Action == "update-pin"),
            "pinned reference open did not report the stale pinned revision with refresh offers");

        var staleOriginal = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "pinned", "view", "open-original", Resource: noteRef, Revision: "1"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(staleOriginal.Outcome == "stale" && staleOriginal.Revision == "2" && staleOriginal.Target == noteRef.WithRevision("2") &&
               staleOriginal.OriginalTarget == noteRef && staleOriginal.Offers is { Count: >= 2 },
            "stale pinned open did not identify the current revision or preserve the original target");
        var afterStale = await rt.Resources.ResolveAsync(noteRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStale.Resource?.Content == "v2 content", "stale open changed the canonical source content");

        var copyDest = new ResourceRef("open-copy-dest", ownerApp, "folder");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(copyDest, "Open copy destination", "folder", "1.0.0", "folder", Classification.Private, "", null, null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var copied = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "edit", "independent-copy", Resource: noteRef, CopyDestination: copyDest),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(copied.Outcome == "copied" && copied.Copy is not null && copied.Target is not null &&
               copied.Target.IdentityKey != noteRef.IdentityKey && copied.Target.Revision == "1" &&
               copied.OriginalTarget == noteRef && !copied.RetainsSourceLink && copied.ViewMode == "edit",
            "independent copy open did not create a distinct identity or state its link policy");
        var copiedResolved = await rt.Resources.ResolveAsync(copied.Target!, rt.OwnerContext).ConfigureAwait(false);
        Expect(copiedResolved.Resource?.Content == "v2 content" && copiedResolved.Resource?.Metadata?["copiedFrom"] == noteRef.IdentityKey,
            "independent copy did not copy captured state with provenance or overwrote the original");
        await ExpectV10Async(
            () => rt.Open.OpenAsync(new OpenResourceRequest(ownerApp, "latest", "view", "follow-reference"), rt.OwnerContext),
            "open.reference_required", "follow reference without reference id").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Open.OpenAsync(new OpenResourceRequest(ownerApp, "latest", "view", "independent-copy", Resource: noteRef), rt.OwnerContext),
            "open.copy_destination_required", "independent copy without destination").ConfigureAwait(false);

        var missingRef = new ResourceRef("open-note-missing", ownerApp, "note");
        var missing = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "view", "open-original", Resource: missingRef),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(missing.Outcome == "missing-resource" && missing.Target is null && missing.OriginalTarget == missingRef &&
               missing.Message == "The resource is not available." &&
               missing.Offers is { Count: >= 2 } && missing.Offers.Any(offer => offer.Action == "repair-owner"),
            "missing resource open did not keep a neutral state and preserved target");

        var missingOwnerRef = new ResourceRef("open-note-1", "app.notinstalled", "note");
        var missingOwner = await rt.Open.OpenAsync(
            new OpenResourceRequest("app.notinstalled", "latest", "view", "open-original", Resource: missingOwnerRef),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(missingOwner.Outcome == "missing-owner" && missingOwner.Target is null && missingOwner.OriginalTarget == missingOwnerRef &&
               missingOwner.Offers is { Count: 3 } &&
               missingOwner.Offers.Any(offer => offer.Kind == "install" && offer.Action == "install-owner") &&
               missingOwner.Offers.Any(offer => offer.Kind == "connect" && offer.Action == "connect-provider") &&
               missingOwner.Offers.Any(offer => offer.Kind == "repair" && offer.Action == "repair-registration"),
            "missing owner did not preserve the original target while offering install, connect and repair");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-open-stranger", PrincipalKind.User, "Open Stranger", "open-stranger-pass").ConfigureAwait(false);
        var denied = await rt.Open.OpenAsync(
            new OpenResourceRequest(ownerApp, "latest", "view", "open-original", Resource: noteRef),
            stranger).ConfigureAwait(false);
        Expect(denied.Outcome == "denied" && denied.Target is null && denied.OriginalTarget == noteRef &&
               denied.Message == "The target is not available." && denied.Offers is null && denied.Copy is null,
            "denied open request did not return a neutral unavailable result");
        Expect(!V10Json.Serialize(denied).Contains("Open contract note", StringComparison.Ordinal) &&
               !V10Json.Serialize(denied).Contains("v2 content", StringComparison.Ordinal),
            "denied open request leaked the target title or content");

        return "open request identifies resource/provider reference, owner, revision policy and view/edit mode; original, follow-reference and independent copy are distinct; stale pinned open reports current revision and preserves source; missing owner preserves target with install/connect/repair offers; denied open is neutral with no title leak";
    }

    private async Task<string> ExportContractAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docA = new ResourceRef("verify-export-a", owner, "document");
        var docB = new ResourceRef("verify-export-b", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docA, "Verify export A", "document", "1.0.0", "document", Classification.Private, "export v1 content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docB, "Private Export Document B", "document", "1.0.0", "document", Classification.Private, "Private export B body", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var plan = await rt.Exports.PlanAsync(
            new ExportPlanRequest([docA, docB], "json", "/Downloads/verify-export.json", "full",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["lineEnding"] = "lf", ["includeMetadata"] = "true" }, IncludeHistory: true),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(plan.State == "ready" && plan.Format == "json" && plan.Range == "full" && plan.Destination == "/Downloads/verify-export.json" &&
               plan.Options["lineEnding"] == "lf" && plan.IncludeHistory &&
               plan.Sources.Count == 2 && plan.Sources.All(item => item.Available && item.Revision == "1" && item.Source.Revision is null),
            "export plan did not pin source revisions, format, range, options and destination before starting");
        var inspectedPlan = await rt.Exports.InspectPlanAsync(plan.PlanId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspectedPlan == plan, "export plan was not persisted with its exact source revisions and options");

        var saved = await rt.Exports.StartAsync(plan.PlanId, rt.OwnerContext).ConfigureAwait(false);
        Expect(saved.State == "saved" && saved.Exists && saved.Path is not null && File.Exists(saved.Path) &&
               saved.Format == "json" && saved.Range == "full" && saved.Destination == "/Downloads/verify-export.json" &&
               saved.Options["lineEnding"] == "lf" && saved.IntendedSources.All(item => item.Available && item.Revision == "1") &&
               !saved.RequiresRefresh,
            "export output did not have its own saved state and existing file");
        var savedText = await File.ReadAllTextAsync(saved.Path!, CancellationToken.None).ConfigureAwait(false);
        Expect(savedText.Contains("export v1 content", StringComparison.Ordinal) && savedText.Contains("Private export B body", StringComparison.Ordinal) &&
               savedText.Contains("\"lineEnding\":\"lf\"", StringComparison.Ordinal),
            "generated export did not contain the planned source content and options");
        var savedDownload = await rt.Exports.DownloadAsync(saved.OutputId, rt.OwnerContext).ConfigureAwait(false);
        Expect(savedDownload.Available && savedDownload.Path == saved.Path, "download was unavailable for an existing export output");
        var untouched = await rt.Resources.ResolveAsync(docA, rt.OwnerContext).ConfigureAwait(false);
        Expect(untouched.Resource?.Content == "export v1 content" && untouched.Resource?.Ref.Revision == "1", "export changed the native source");

        var failedPlan = await rt.Exports.PlanAsync(
            new ExportPlanRequest([docA], "json", "/Downloads/verify-export-failed.json", "full",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["lineEnding"] = "crlf" }),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(failedPlan.State == "ready" && failedPlan.Sources[0].Revision == "1", "failed-export plan did not pin the original source revision");
        await rt.Resources.CommitAsync(docA, "1", new ChangeSet("Changed after export plan", "export v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var failed = await rt.Exports.StartAsync(failedPlan.PlanId, rt.OwnerContext).ConfigureAwait(false);
        Expect(failed.State == "failed" && !failed.Exists && failed.Path is null && failed.RequiresRefresh &&
               failed.IntendedSources.Count == 1 && failed.IntendedSources[0].Revision == "1" &&
               failed.Options["lineEnding"] == "crlf" &&
               (failed.Message ?? string.Empty).Contains("refresh the sources", StringComparison.OrdinalIgnoreCase),
            "failed export did not retain the intended revision/options or ask the user to refresh changed sources");
        Expect(!(await rt.Exports.DownloadAsync(failed.OutputId, rt.OwnerContext).ConfigureAwait(false)).Available,
            "download was offered for a failed export with no output");
        var noRefreshRetry = await rt.Exports.RetryAsync(failed.OutputId, refreshSources: false, rt.OwnerContext).ConfigureAwait(false);
        Expect(noRefreshRetry.State == "failed" && !noRefreshRetry.Exists && noRefreshRetry.RequiresRefresh &&
               noRefreshRetry.Options["lineEnding"] == "crlf" && noRefreshRetry.IntendedSources[0].Revision == "1" &&
               noRefreshRetry.OutputId == failed.OutputId,
            "retry without refresh silently used a newer source revision or lost the intended revision");
        var refreshedRetry = await rt.Exports.RetryAsync(failed.OutputId, refreshSources: true, rt.OwnerContext).ConfigureAwait(false);
        Expect(refreshedRetry.State == "saved" && refreshedRetry.Exists && refreshedRetry.Path is not null &&
               File.Exists(refreshedRetry.Path) && refreshedRetry.Options["lineEnding"] == "crlf" &&
               refreshedRetry.IntendedSources[0].Revision == "2",
            "explicit refresh retry did not export the intended current revision with retained options");
        var refreshedText = await File.ReadAllTextAsync(refreshedRetry.Path!, CancellationToken.None).ConfigureAwait(false);
        Expect(refreshedText.Contains("export v2 content", StringComparison.Ordinal) &&
               (await rt.Exports.DownloadAsync(failed.OutputId, rt.OwnerContext).ConfigureAwait(false)).Available,
            "refreshed retry output did not contain the refreshed source or become downloadable");

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-export-reader", PrincipalKind.User, "Export Reader", "export-reader-pass").ConfigureAwait(false);
        var grant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{docB.Owner}/{docB.Type}/{docB.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var readerPlan = await rt.Exports.PlanAsync(
            new ExportPlanRequest([docB], "json", "/Downloads/verify-export-denied.json", "full",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["lineEnding"] = "lf" }),
            reader).ConfigureAwait(false);
        Expect(readerPlan.State == "ready" && readerPlan.Sources.Count == 1 && readerPlan.Sources[0].Revision == "1",
            "permitted reader plan did not capture the source revision");
        await rt.Permissions.RevokeGrantAsync(grant.GrantId, "revoked before export", rt.OwnerContext).ConfigureAwait(false);
        var denied = await rt.Exports.StartAsync(readerPlan.PlanId, reader).ConfigureAwait(false);
        Expect(denied.State == "failed" && !denied.Exists && denied.Path is null &&
               denied.Options["lineEnding"] == "lf" && denied.IntendedSources.Count == 1 &&
               denied.IntendedSources[0].Revision == "1" &&
               denied.Message == "The export failed because a source is not available; the native source and chosen options were retained.",
            "revoked export did not fail neutrally while retaining planned source and options");
        Expect(!V10Json.Serialize(denied).Contains("Private Export Document B", StringComparison.Ordinal) &&
               !V10Json.Serialize(denied).Contains("Private export B body", StringComparison.Ordinal),
            "denied export failure leaked the source title or content");
        var deniedDownload = await rt.Exports.DownloadAsync(denied.OutputId, reader).ConfigureAwait(false);
        Expect(!deniedDownload.Available && deniedDownload.Path is null, "denied export output became downloadable");

        return "export plan identifies source revisions, format, range, options and destination; output has its own saved state and exists only when written; failed export retains source intent/options; retry without refresh refuses changed source and explicit refresh exports the current revision; download only for existing output; denied failure stays neutral";
    }

    private async Task<string> DraftSaveContractAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string alternateOwner = "app.alternate";
        await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(alternateOwner, "Alternate Documents", "1.0.0", ["main"], ["resource.read", "resource.create", "resource.write"], ["document"], ["linux-x64", "windows-x64"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(
            new ResourceTypeDescriptor("document", "1.0.0", "document", alternateOwner, ["title"], ["resource.read", "resource.write", "resource.create"]),
            rt.OwnerContext).ConfigureAwait(false);
        var docRef = new ResourceRef("verify-draft-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Base draft document", "document", "1.0.0", "document", Classification.Private, "base content", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var edited = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "local edit 1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(edited.State == "recoverable" && edited.SaveState == "pending_changes" && edited.SyncState == "not_applicable" &&
               edited.BaseRevision == "1" && edited.Content == "local edit 1" && edited.CommittedRevision is null,
            "editing did not first create a recoverable pending draft");
        var unchanged = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(unchanged.Resource?.Content == "base content" && unchanged.Resource?.Ref.Revision == "1", "editing a draft modified the canonical resource before save");
        var editedAgain = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "local edit 2"), rt.OwnerContext).ConfigureAwait(false);
        Expect(editedAgain.DraftId == edited.DraftId && editedAgain.BaseRevision == "1" && editedAgain.Content == "local edit 2" &&
               editedAgain.SaveState == "pending_changes" && editedAgain.State == "recoverable",
            "re-editing did not update the same recoverable draft or preserved its base revision");
        var reopenedBeforeSave = await rt.Drafts.ReopenAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(reopenedBeforeSave.Draft is not null && reopenedBeforeSave.RecoverableWork &&
               reopenedBeforeSave.Draft.Content == "local edit 2" && reopenedBeforeSave.CurrentRevision == "1" &&
               reopenedBeforeSave.DraftBaseRevision == "1" && !reopenedBeforeSave.RequiresReconciliation &&
               !reopenedBeforeSave.OverwroteNewerCommittedVersion,
            "reopening did not surface the recoverable draft without overwriting the committed version");

        var saved = await rt.Drafts.SaveAsync(editedAgain.DraftId, rt.OwnerContext).ConfigureAwait(false);
        Expect(saved.Outcome == "saved_local" && saved.SaveState == "saved_local" && saved.SyncState == "sync_pending" &&
               saved.Draft.State == "committed" && saved.Draft.CommittedRevision == "2" && saved.Committed?.Content == "local edit 2" &&
               saved.Committed?.Ref.Revision == "2" && saved.Conflict is null && !saved.RetryAvailable && saved.DraftRetained,
            "owner save did not commit revision 2 as saved locally with separate sync-pending state");
        Expect(saved.SyncState != "synced", "a local save claimed a remote upload");
        var committedNow = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(committedNow.Resource?.Ref.Revision == "2" && committedNow.Resource?.Content == "local edit 2", "saved draft content was not committed to the canonical resource");
        var reopenedAfterSave = await rt.Drafts.ReopenAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(!reopenedAfterSave.RecoverableWork && reopenedAfterSave.Draft?.SaveState == "saved_local" &&
               reopenedAfterSave.CurrentRevision == "2" && !reopenedAfterSave.OverwroteNewerCommittedVersion,
            "reopening a saved draft still reported recoverable work or overwrote a newer revision");

        var conflictDraft = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "local conflicting edit"), rt.OwnerContext).ConfigureAwait(false);
        Expect(conflictDraft.DraftId != edited.DraftId && conflictDraft.BaseRevision == "2" && conflictDraft.SaveState == "pending_changes",
            "new edit after save did not start from the committed revision 2");
        await rt.Resources.CommitAsync(docRef, "2", new ChangeSet("Remote view commit", "remote revision three"), rt.OwnerContext).ConfigureAwait(false);
        var conflicted = await rt.Drafts.SaveAsync(conflictDraft.DraftId, rt.OwnerContext).ConfigureAwait(false);
        Expect(conflicted.Outcome == "conflict" && conflicted.SaveState == "conflict" && conflicted.DraftRetained &&
               conflicted.Draft.State == "recoverable" && conflicted.Draft.SaveState == "conflict" &&
               conflicted.Draft.Content == "local conflicting edit" && !conflicted.RetryAvailable &&
               conflicted.Conflict?.BaseRevision == "2" && conflicted.Conflict?.LocalContent == "local conflicting edit" &&
               conflicted.Conflict?.IncomingRevision == "3" && conflicted.Conflict?.IncomingContent == "remote revision three" &&
               conflicted.Offers is { Count: >= 1 } && conflicted.Offers.Any(offer => offer.Action == "rebase-draft"),
            "stale save did not report base/local/incoming conflict while retaining the editable draft");
        var afterConflict = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterConflict.Resource?.Ref.Revision == "3" && afterConflict.Resource?.Content == "remote revision three",
            "conflicting local draft overwrote the newer committed revision");
        var reopenedConflict = await rt.Drafts.ReopenAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(reopenedConflict.RecoverableWork && reopenedConflict.CurrentRevision == "3" &&
               reopenedConflict.DraftBaseRevision == "2" && reopenedConflict.RequiresReconciliation &&
               !reopenedConflict.OverwroteNewerCommittedVersion && reopenedConflict.Draft?.Content == "local conflicting edit",
            "reopening the conflicting draft did not surface recoverable work without overwriting revision 3");

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-draft-reader", PrincipalKind.User, "Draft Reader", "draft-reader-pass").ConfigureAwait(false);
        var readerGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.*", $"{owner}/document/{docRef.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.*", $"{alternateOwner}/document/*", ["create", "write", "read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var readerDraft = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "reader local edit"), reader).ConfigureAwait(false);
        Expect(readerDraft.State == "recoverable" && readerDraft.SaveState == "pending_changes" && readerDraft.BaseRevision == "3" &&
               readerDraft.PrincipalId == reader.Principal.PrincipalId,
            "permitted reader did not get a recoverable draft based on revision 3");
        await rt.Permissions.RevokeGrantAsync(readerGrant.GrantId, "revoked before draft save", rt.OwnerContext).ConfigureAwait(false);
        var readOnly = await rt.Drafts.SaveAsync(readerDraft.DraftId, reader).ConfigureAwait(false);
        Expect(readOnly.Outcome == "read_only" && readOnly.SaveState == "read_only" && readOnly.Draft.State == "recoverable" &&
               readOnly.Draft.Content == "reader local edit" && readOnly.DraftRetained && !readOnly.RetryAvailable &&
               readOnly.Offers is { Count: >= 1 } &&
               readOnly.Offers.Any(offer => offer.Kind == "save-copy" && offer.DestinationOwner == alternateOwner),
            "permission-denied save did not retain the editable draft, read-only status and permitted save-copy offer");
        var stillNotSaved = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(stillNotSaved.Resource?.Ref.Revision == "3" && stillNotSaved.Resource?.Content == "remote revision three",
            "read-only failed save changed the canonical resource");

        var copied = await rt.Drafts.SaveCopyAsync(readerDraft.DraftId, alternateOwner, "Reader draft copy", reader).ConfigureAwait(false);
        Expect(copied.Outcome == "saved_copy" && copied.Committed is not null && copied.Committed.Ref.Owner == alternateOwner &&
               copied.Committed.Ref.IdentityKey != docRef.IdentityKey && copied.Committed.Content == "reader local edit" &&
               copied.Committed.Metadata?["copiedFrom"] == docRef.IdentityKey && copied.Committed.Metadata?["draftId"] == readerDraft.DraftId &&
               copied.Draft.State == "recoverable" && copied.DraftRetained,
            "save-copy did not create an independent destination resource with provenance and draft identity");
        var copiedResolved = await rt.Resources.ResolveAsync(copied.Committed!.Ref, reader).ConfigureAwait(false);
        Expect(copiedResolved.Availability == ResourceAvailability.Available && copiedResolved.Resource?.Content == "reader local edit",
            "permitted reader could not resolve the saved copy or content was lost");
        var sourceAfterCopy = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(sourceAfterCopy.Resource?.Content == "remote revision three" && sourceAfterCopy.Resource?.Ref.Revision == "3",
            "save-copy changed the original resource or committed reader draft");

        var discarded = await rt.Drafts.DiscardAsync(readerDraft.DraftId, reader).ConfigureAwait(false);
        Expect(discarded.State == "discarded", "discarding a draft did not mark it discarded");
        var reopenedAfterDiscard = await rt.Drafts.ReopenAsync(docRef, reader).ConfigureAwait(false);
        Expect(reopenedAfterDiscard.Draft is null && !reopenedAfterDiscard.RecoverableWork,
            "a discarded draft was surfaced as recoverable work");

        return "edit creates recoverable pending draft before canonical change; owner save commits revision 2 as saved locally with separate sync pending; reopen surfaces recoverable draft without overwrite; stale save reports base/local/incoming conflict and never overwrites newer revision; denied save is read-only retaining draft and offering a permitted save-copy destination; save copy creates independent resource with provenance; discarded draft is not recoverable";
    }

    private async Task<string> SavingSyncedStatusAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-saving-sync-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Saving sync document", "document", "1.0.0", "document", Classification.Private, "saving base", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var edited = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "saved local sync content"), rt.OwnerContext).ConfigureAwait(false);
        Expect(edited.SaveState == "pending_changes" && edited.SyncState == "not_applicable",
            "editing did not report pending changes before saving");
        var saved = await rt.Drafts.SaveAsync(edited.DraftId, rt.OwnerContext).ConfigureAwait(false);
        Expect(saved.Outcome == "saved_local" && saved.SaveState == "saved_local" &&
               saved.SyncState == "sync_pending" && saved.Draft.State == "committed" &&
               saved.Draft.CommittedRevision == "2" && saved.Committed?.Content == "saved local sync content",
            "local save did not report saved locally with separate sync pending");
        Expect(saved.SyncState != "synced" && saved.Draft.SyncState != "synced",
            "a local save claimed the remote upload/synced state");

        var syncOperation = await rt.SyncOps.QueueAsync(
            new SyncOperationRequest("verify-saving-sync-op", "verify-saving-sync-participant", docRef,
                "saved local sync content", "remote-save-2", "2"),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.SyncOps.TransferAsync(syncOperation.OperationId, rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Drafts.MarkSyncedAsync(edited.DraftId, syncOperation.OperationId, rt.OwnerContext),
            "draft.sync_not_confirmed", "marking synced before the sync operation is confirmed").ConfigureAwait(false);
        var pendingReopen = await rt.Drafts.ReopenAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(pendingReopen.Draft is not null && pendingReopen.Draft.SaveState == "saved_local" &&
               pendingReopen.Draft.SyncState == "sync_pending" && !pendingReopen.RecoverableWork &&
               pendingReopen.CurrentRevision == "2",
            "unconfirmed sync changed the saved-local/sync-pending status");

        var confirmedOperation = await rt.SyncOps.ConfirmAsync(syncOperation.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(confirmedOperation.State == "confirmed" && confirmedOperation.ConfirmedRevision == "3",
            "sync operation did not confirm its revision");
        var synced = await rt.Drafts.MarkSyncedAsync(edited.DraftId, syncOperation.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(synced.Outcome == "synced" && synced.SaveState == "saved_local" && synced.SyncState == "synced" &&
               synced.Draft.State == "committed" && synced.Draft.SyncState == "synced" &&
               synced.Draft.CommittedRevision == "2" &&
               (synced.Message ?? string.Empty).Contains("never treated as an upload claim", StringComparison.OrdinalIgnoreCase),
            "confirmed sync operation did not move the draft to synced status");
        var syncedAgain = await rt.Drafts.MarkSyncedAsync(edited.DraftId, syncOperation.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(syncedAgain.Outcome == "synced" && syncedAgain.SyncState == "synced" &&
               syncedAgain.Draft.SyncState == "synced" && syncedAgain.Draft.CommittedRevision == "2",
            "re-confirming synced status was not idempotent");
        var syncedReopen = await rt.Drafts.ReopenAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(syncedReopen.Draft is not null && syncedReopen.Draft.SaveState == "saved_local" &&
               syncedReopen.Draft.SyncState == "synced" && !syncedReopen.RecoverableWork,
            "synced status was not persisted across reopen");

        var unsavedEdit = await rt.Drafts.EditAsync(new EditResourceDraftRequest(docRef, "unsaved later change"), rt.OwnerContext).ConfigureAwait(false);
        Expect(unsavedEdit.SaveState == "pending_changes", "a later edit did not return to pending changes");
        await ExpectV10Async(
            () => rt.Drafts.MarkSyncedAsync(unsavedEdit.DraftId, syncOperation.OperationId, rt.OwnerContext),
            "draft.sync_not_saved", "marking synced before the later change was saved locally").ConfigureAwait(false);

        return "draft status distinguishes pending changes, saved locally with sync pending, and synced only after a confirmed sync operation; a local save never claims synced/upload; unsaved later changes return to pending and cannot be marked synced; synced status persists across reopen";
    }

    private async Task<string> HostCompositionAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string appId = "app.hosted";
        await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(appId, "Hosted Notes", "1.0.0", ["main"], ["resource.read", "resource.write", "platform.app.activate"], ["document"], ["linux-x64", "windows-x64"]),
            rt.OwnerContext).ConfigureAwait(false);
        var hosted = await rt.Hosting.ResolveCompositionAsync(appId, "hosted", rt.OwnerContext).ConfigureAwait(false);
        Expect(hosted.CompositionId == $"composition:{appId}:hosted" && hosted.Mode == "hosted" &&
               !hosted.BrowserTabs && !hosted.AddressBar && !hosted.ProfileControls && !hosted.ModelSelector &&
               hosted.ProvidedControls.Count == 0 &&
               hosted.OmittedHavenChrome.SequenceEqual(["browser-tabs", "address-bar", "profile-controls", "model-selector"], StringComparer.Ordinal),
            "hosted composition did not omit duplicate browser tabs, address bar, profile controls and model selector");
        var standalone = await rt.Hosting.ResolveCompositionAsync(appId, "standalone", rt.OwnerContext).ConfigureAwait(false);
        Expect(standalone.CompositionId == $"composition:{appId}:standalone" && standalone.Mode == "standalone" &&
               standalone.BrowserTabs && standalone.AddressBar && standalone.ProfileControls && standalone.ModelSelector &&
               standalone.ProvidedControls.SequenceEqual(["browser-tabs", "address-bar", "profile-controls", "model-selector", "window-controls"], StringComparer.Ordinal) &&
               standalone.OmittedHavenChrome.Count == 0,
            "standalone composition did not provide the controls needed to use the app independently");
        await ExpectV10Async(
            () => rt.Hosting.ResolveCompositionAsync("app.missing", "hosted", rt.OwnerContext),
            "host.app_not_registered", "host composition for an unregistered app").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Hosting.ResolveCompositionAsync(appId, "floating", rt.OwnerContext),
            "host.mode_invalid", "invalid host composition mode").ConfigureAwait(false);

        var docRef = new ResourceRef("host-document", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Hosted document", "document", "1.0.0", "document", Classification.Private, "host v1", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var first = await rt.Hosting.OpenViewAsync(
            new OpenHostViewRequest(appId, "hosted", Resource: docRef, RunId: "host-run-1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(first.State == "attached" && first.Mode == "hosted" && first.CompositionId == $"composition:{appId}:hosted" &&
               first.Resource == docRef && first.RunId == "host-run-1" && !string.IsNullOrWhiteSpace(first.DocumentId) &&
               !string.IsNullOrWhiteSpace(first.ServiceStateId) && !first.CopiedDocument && !first.ResubmittedRun,
            "hosted view did not attach to the shared document, run and service state");
        var second = await rt.Hosting.OpenViewAsync(
            new OpenHostViewRequest(appId, "hosted", Resource: docRef), rt.OwnerContext).ConfigureAwait(false);
        Expect(second.ViewId != first.ViewId && second.DocumentId == first.DocumentId && second.RunId == first.RunId &&
               second.ServiceStateId == first.ServiceStateId && !second.CopiedDocument && !second.ResubmittedRun,
            "opening another view copied the document or resubmitted the run");
        var standaloneView = await rt.Hosting.OpenViewAsync(
            new OpenHostViewRequest(appId, "standalone", Resource: docRef, RunId: "host-run-1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(standaloneView.ViewId != first.ViewId && standaloneView.Mode == "standalone" &&
               standaloneView.CompositionId == $"composition:{appId}:standalone" &&
               standaloneView.DocumentId == first.DocumentId && standaloneView.RunId == first.RunId &&
               standaloneView.ServiceStateId == first.ServiceStateId && !standaloneView.CopiedDocument && !standaloneView.ResubmittedRun,
            "standalone view did not reconnect the same resource and service state");
        await ExpectV10Async(
            () => rt.Hosting.OpenViewAsync(new OpenHostViewRequest(appId, "hosted", Resource: docRef, RunId: "host-run-other"), rt.OwnerContext),
            "host.run_mismatch", "opening the resource with a different run id").ConfigureAwait(false);

        var detached = await rt.Hosting.DetachAsync(first.ViewId, rt.OwnerContext).ConfigureAwait(false);
        Expect(detached.State == "detached" && detached.DocumentId == first.DocumentId && detached.RunId == first.RunId &&
               detached.ServiceStateId == first.ServiceStateId && !detached.CopiedDocument && !detached.ResubmittedRun,
            "detaching changed the document, run or service state");
        var inspectedDetached = await rt.Hosting.InspectViewAsync(first.ViewId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspectedDetached.State == "detached", "detached view state was not persisted");
        var reattached = await rt.Hosting.ReattachAsync(first.ViewId, "standalone", rt.OwnerContext).ConfigureAwait(false);
        Expect(reattached.State == "attached" && reattached.Mode == "standalone" &&
               reattached.CompositionId == $"composition:{appId}:standalone" &&
               reattached.DocumentId == first.DocumentId && reattached.RunId == first.RunId &&
               reattached.ServiceStateId == first.ServiceStateId && !reattached.CopiedDocument && !reattached.ResubmittedRun,
            "reattaching as standalone did not reconnect the same document, run and service state");
        var runOnly = await rt.Hosting.OpenViewAsync(
            new OpenHostViewRequest(appId, "hosted", RunId: "host-run-1"), rt.OwnerContext).ConfigureAwait(false);
        Expect(runOnly.DocumentId == first.DocumentId && runOnly.ServiceStateId == first.ServiceStateId &&
               runOnly.RunId == "host-run-1" && runOnly.Resource == docRef && !runOnly.CopiedDocument && !runOnly.ResubmittedRun,
            "opening another view through the run did not reconnect the same document and service state");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-host-stranger", PrincipalKind.User, "Host Stranger", "host-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Hosting.OpenViewAsync(new OpenHostViewRequest(appId, "hosted", Resource: docRef), stranger),
            "info.permission_denied", "unpermitted host view on a resource").ConfigureAwait(false);

        return "hosted views omit duplicate browser tabs/address bar/profile controls/model selector; standalone views provide standalone controls; opening another view, detaching, reattaching and opening by run reconnect the same document, run and service state without copying or resubmitting; a different run is rejected; denied resource view is refused";
    }

    private async Task<string> SyncOperationsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string participant = "verify-sync-participant";
        var docRef = new ResourceRef("verify-sync-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Sync document", "document", "1.0.0", "document", Classification.Private, "local base content", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var queued = await rt.SyncOps.QueueAsync(
            new SyncOperationRequest("verify-sync-op-1", participant, docRef, "remote update one", "remote-rev-1"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(queued.State == "queued" && queued.OperationId == "verify-sync-op-1" && queued.ParticipantId == participant &&
               queued.SourceRevision == "remote-rev-1" && queued.BaseRevision == "1" && queued.ConfirmedRevision is null &&
               queued.Content == "remote update one" && !string.IsNullOrWhiteSpace(queued.ContentHash) && !queued.Duplicate,
            "queue did not retain operation identity, source/base revisions, content hash and queued state");
        var beforeTransfer = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(beforeTransfer.Resource?.Ref.Revision == "1" && beforeTransfer.Resource?.Content == "local base content",
            "queueing a sync operation changed the local resource before transfer/confirmation");

        var duplicateQueue = await rt.SyncOps.QueueAsync(
            new SyncOperationRequest("verify-sync-op-1", participant, docRef, "duplicate content that must not apply"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(duplicateQueue.Duplicate && duplicateQueue.Content == "remote update one" &&
               duplicateQueue.ContentHash == queued.ContentHash && duplicateQueue.State == "queued",
            "a duplicate operation identity changed content or created a second operation");

        var transferred = await rt.SyncOps.TransferAsync(queued.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(transferred.State == "transferred" && transferred.ContentHash == queued.ContentHash && !transferred.Duplicate,
            "transfer did not record the separate transferred state");
        var transferredAgain = await rt.SyncOps.TransferAsync(queued.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(transferredAgain.State == "transferred" && transferredAgain.Duplicate, "re-transferring a transferred operation was not idempotent");
        var afterTransfer = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterTransfer.Resource?.Ref.Revision == "1" && afterTransfer.Resource?.Content == "local base content",
            "transferring a sync operation changed the local resource before confirmation");

        var confirmed = await rt.SyncOps.ConfirmAsync(queued.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(confirmed.State == "confirmed" && confirmed.ConfirmedRevision == "2" && !confirmed.Duplicate &&
               confirmed.SourceRevision == "remote-rev-1" && confirmed.ContentHash == queued.ContentHash,
            "confirmation did not record the separate confirmed state and revision");
        var confirmedAgain = await rt.SyncOps.ConfirmAsync(queued.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(confirmedAgain.State == "confirmed" && confirmedAgain.Duplicate && confirmedAgain.ConfirmedRevision == "2",
            "confirming a confirmed operation was not idempotent");
        var afterConfirm = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterConfirm.Resource?.Ref.Revision == "2" && afterConfirm.Resource?.Content == "remote update one",
            "confirmed sync content was applied more than once or not applied");
        var inspected = await rt.SyncOps.InspectAsync(queued.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected.State == "confirmed" && inspected.SourceRevision == "remote-rev-1" && inspected.ConfirmedRevision == "2",
            "sync operation identity, revisions and state were not persisted");

        var reconnectDuplicate = await rt.SyncOps.ReconnectAsync(participant, [queued.OperationId], rt.OwnerContext).ConfigureAwait(false);
        Expect(reconnectDuplicate.Outcome == "reconciled" && reconnectDuplicate.ConfirmedOperationIds.Contains(queued.OperationId) &&
               reconnectDuplicate.RetryOperationIds.Count == 0 && reconnectDuplicate.Conflicts.Count == 0,
            "reconnecting confirmed work did not reconcile without retry");
        var afterDuplicateReconnect = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterDuplicateReconnect.Resource?.Ref.Revision == "2" && afterDuplicateReconnect.Resource?.Content == "remote update one",
            "reconnect duplicated confirmed content");

        var stale = await rt.SyncOps.QueueAsync(
            new SyncOperationRequest("verify-sync-stale", participant, docRef, "stale remote update", "remote-rev-old", "2"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(stale.State == "queued" && stale.BaseRevision == "2", "stale operation did not pin its base revision");
        await rt.Resources.CommitAsync(docRef, "2", new ChangeSet("Newer local revision", "newer local revision"), rt.OwnerContext).ConfigureAwait(false);
        await rt.SyncOps.TransferAsync(stale.OperationId, rt.OwnerContext).ConfigureAwait(false);
        var staleResult = await rt.SyncOps.ConfirmAsync(stale.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(staleResult.State == "conflict" && staleResult.ConfirmedRevision is null &&
               staleResult.Conflicts is { Count: 1 },
            "stale sync update did not produce a conflict state with retained evidence");
        var evidence = staleResult.Conflicts![0];
        Expect(evidence.BaseRevision == "2" && evidence.LocalRevision == "3" && evidence.LocalContent == "newer local revision" &&
               evidence.IncomingRevision == "remote-rev-old" && evidence.IncomingContent == "stale remote update" &&
               evidence.Message.Contains("did not displace", StringComparison.OrdinalIgnoreCase),
            "stale conflict evidence did not retain base/local/incoming revision and content");
        var afterStale = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStale.Resource?.Ref.Revision == "3" && afterStale.Resource?.Content == "newer local revision",
            "a stale sync update displaced the newer local revision");
        var inspectedConflict = await rt.SyncOps.InspectAsync(stale.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspectedConflict.State == "conflict" && inspectedConflict.Conflicts is { Count: 1 } &&
               inspectedConflict.ContentHash == stale.ContentHash,
            "conflict evidence was not persisted with the operation identity and content hash");

        var docB = new ResourceRef("verify-sync-doc-b", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docB, "Sync document B", "document", "1.0.0", "document", Classification.Private, "b base", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var firstB = await rt.SyncOps.QueueAsync(new SyncOperationRequest("verify-sync-b-1", participant, docB, "b remote confirmed"), rt.OwnerContext).ConfigureAwait(false);
        var secondB = await rt.SyncOps.QueueAsync(new SyncOperationRequest("verify-sync-b-2", participant, docB, "b retry pending", null, "1"), rt.OwnerContext).ConfigureAwait(false);
        await rt.SyncOps.TransferAsync(firstB.OperationId, rt.OwnerContext).ConfigureAwait(false);
        await rt.SyncOps.TransferAsync(secondB.OperationId, rt.OwnerContext).ConfigureAwait(false);
        var reconnect = await rt.SyncOps.ReconnectAsync(participant, [firstB.OperationId], rt.OwnerContext).ConfigureAwait(false);
        Expect(reconnect.Outcome == "reconciled" && reconnect.ConfirmedOperationIds.Contains(firstB.OperationId) &&
               reconnect.RetryOperationIds.Contains(secondB.OperationId) && !reconnect.RetryOperationIds.Contains(firstB.OperationId),
            "reconnect did not reconcile confirmed work before listing only the remaining retry work");
        var docBNow = await rt.Resources.ResolveAsync(docB, rt.OwnerContext).ConfigureAwait(false);
        var firstBAfter = await rt.SyncOps.InspectAsync(firstB.OperationId, rt.OwnerContext).ConfigureAwait(false);
        var secondBAfter = await rt.SyncOps.InspectAsync(secondB.OperationId, rt.OwnerContext).ConfigureAwait(false);
        Expect(docBNow.Resource?.Ref.Revision == "2" && docBNow.Resource?.Content == "b remote confirmed" &&
               firstBAfter.State == "confirmed" && secondBAfter.State == "transferred",
            "reconnect did not apply confirmed work once or prematurely confirmed retry work");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-sync-stranger", PrincipalKind.User, "Sync Stranger", "sync-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SyncOps.QueueAsync(new SyncOperationRequest("verify-sync-denied", participant, docRef, "denied"), stranger),
            "info.permission_denied", "unpermitted sync operation queue").ConfigureAwait(false);

        return "sync retains operation identity, source/base revisions, content hash and separate queued/transferred/confirmed states; duplicate operation/confirm/reconnect never duplicates content; stale update records base/local/incoming conflict evidence and never displaces newer local revision; reconnect reconciles confirmed work before retry list; denied queue is refused";
    }

    private async Task<string> DeviceScopeAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string deviceId = "verify-device-001";
        const string orgOwner = "org.verify";
        var capabilities = new[] { "files.read", "files.list", "memory.read", "models.load", "desktop.control" };
        var paired = await rt.DeviceScopes.PairAsync(
            new DevicePairingRequest(deviceId, "laptop", "Verify Laptop", capabilities),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(paired.DeviceId == deviceId && paired.Kind == "laptop" && paired.DisplayName == "Verify Laptop" &&
               paired.TrustState == "trusted" && paired.BoundPrincipalId == owner &&
               paired.DeclaredCapabilities.SequenceEqual(capabilities.OrderBy(item => item, StringComparer.Ordinal), StringComparer.Ordinal) &&
               paired.Grants.Count == 0 && paired.RevokedAt is null,
            "device pairing did not retain the trusted identity, declared capabilities and no automatic scope");

        var initialFiles = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", owner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        var initialMemory = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "memory", "personal", owner, "memory.read"), rt.OwnerContext).ConfigureAwait(false);
        var initialModels = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "models", "personal", owner, "models.load"), rt.OwnerContext).ConfigureAwait(false);
        var initialDesktop = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "desktop", "personal", owner, "desktop.control"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!initialFiles.Allowed && initialFiles.Reason == "not_exposed" &&
               !initialMemory.Allowed && initialMemory.Reason == "not_exposed" &&
               !initialModels.Allowed && initialModels.Reason == "not_exposed" &&
               !initialDesktop.Allowed && initialDesktop.Reason == "not_exposed",
            "pairing or reachability automatically exposed files, memory, models or desktop controls");

        await ExpectV10Async(
            () => rt.DeviceScopes.GrantScopeAsync(new DeviceScopeGrantRequest(deviceId, "files", "personal", orgOwner, ["files.read"]), rt.OwnerContext),
            "device.personal_owner_mismatch", "personal device scope on an organisation owner").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DeviceScopes.GrantScopeAsync(new DeviceScopeGrantRequest(deviceId, "files", "organisation", owner, ["files.read"]), rt.OwnerContext),
            "device.organisation_owner_mismatch", "organisation device scope on the personal principal").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DeviceScopes.GrantScopeAsync(new DeviceScopeGrantRequest(deviceId, "files", "personal", owner, ["memory.read"]), rt.OwnerContext),
            "device.capability_not_declared", "device scope capability outside its domain").ConfigureAwait(false);

        var personalGrant = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "files", "personal", owner, ["files.read"]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(personalGrant.State == "active" && personalGrant.Domain == "files" && personalGrant.ScopeKind == "personal" &&
               personalGrant.ResourceOwner == owner && personalGrant.Capabilities.SequenceEqual(["files.read"], StringComparer.Ordinal),
            "personal files scope grant was not retained as an explicit active scope");
        var allowedPersonal = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", owner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        Expect(allowedPersonal.Allowed && allowedPersonal.Reason == "explicit_scope_grant" && allowedPersonal.ScopeId == personalGrant.ScopeId,
            "explicit personal scope grant did not authorise its declared capability");
        var unlisted = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", owner, "files.list"), rt.OwnerContext).ConfigureAwait(false);
        var orgOnPersonal = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "organisation", orgOwner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        var memoryStillDenied = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "memory", "personal", owner, "memory.read"), rt.OwnerContext).ConfigureAwait(false);
        var modelsStillDenied = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "models", "personal", owner, "models.load"), rt.OwnerContext).ConfigureAwait(false);
        var desktopStillDenied = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "desktop", "personal", owner, "desktop.control"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!unlisted.Allowed && unlisted.Reason == "not_exposed" &&
               !orgOnPersonal.Allowed && orgOnPersonal.Reason == "not_exposed" &&
               !memoryStillDenied.Allowed && !modelsStillDenied.Allowed && !desktopStillDenied.Allowed,
            "unlisted capability/domain, organisation scope or other controls were exposed by the personal files grant");

        var orgGrant = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "files", "organisation", orgOwner, ["files.list"]),
            rt.OwnerContext).ConfigureAwait(false);
        var allowedOrg = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "organisation", orgOwner, "files.list"), rt.OwnerContext).ConfigureAwait(false);
        var personalOnOrg = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", orgOwner, "files.list"), rt.OwnerContext).ConfigureAwait(false);
        var orgReadOnOrg = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "organisation", orgOwner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        var personalReadStillAllowed = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", owner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        Expect(allowedOrg.Allowed && allowedOrg.ScopeId == orgGrant.ScopeId && !personalOnOrg.Allowed &&
               personalOnOrg.Reason == "scope_separated" && !orgReadOnOrg.Allowed && orgReadOnOrg.Reason == "not_exposed" &&
               personalReadStillAllowed.Allowed,
            "personal and organisation scopes were not kept separate or bled into each other");

        var inspected = await rt.DeviceScopes.InspectAsync(deviceId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected.Grants.Count == 2 &&
               inspected.Grants.Any(item => item.ScopeKind == "personal" && item.ResourceOwner == owner && item.State == "active") &&
               inspected.Grants.Any(item => item.ScopeKind == "organisation" && item.ResourceOwner == orgOwner && item.State == "active"),
            "device trust record did not persist separate personal and organisation grants");

        var revoked = await rt.DeviceScopes.RevokeAsync(deviceId, "lost device", rt.OwnerContext).ConfigureAwait(false);
        Expect(revoked.TrustState == "revoked" && revoked.RevokedAt is not null && revoked.RevocationReason == "lost device" &&
               revoked.Grants.All(item => item.State == "revoked"),
            "revoking device trust did not revoke trust and active scopes");
        var afterRevoke = await rt.DeviceScopes.AuthorizeAsync(
            new DeviceAccessRequest(deviceId, "files", "personal", owner, "files.read"), rt.OwnerContext).ConfigureAwait(false);
        Expect(!afterRevoke.Allowed && afterRevoke.Reason == "device_untrusted",
            "revoked device still authorised an explicit scope capability");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-device-stranger", PrincipalKind.User, "Device Stranger", "device-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DeviceScopes.PairAsync(new DevicePairingRequest("verify-device-denied", "phone", "Denied Phone", ["files.read"]), stranger),
            "info.permission_denied", "unpermitted device pairing").ConfigureAwait(false);
        await ExpectV10Async(() => rt.DeviceScopes.InspectAsync(deviceId, stranger),
            "device.permission_denied", "device inspection by another principal").ConfigureAwait(false);

        return "pairing retains authenticated device identity, trust record and declared capabilities with no automatic exposure; explicit personal and organisation scopes stay separate; files grant does not expose memory/models/desktop or unlisted capability; revocation blocks all future authorisation; foreign pairing/inspection refused";
    }

    private async Task<string> AppRegistrationAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string appId = "app.studio";
        var routes = new[]
        {
            new ApplicationRoute("open.document", "open", "document", "/studio/open/document"),
            new ApplicationRoute("create.document", "create", "document", "/studio/create/document")
        };
        var actions = new[]
        {
            new ApplicationAction("edit", "Edit document", "document", ["resource.read", "resource.write"]),
            new ApplicationAction("share", "Share document", "document", ["resource.read"])
        };
        var registered = await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(appId, "Studio", "1.2.0", ["main"], ["resource.read", "resource.write"], ["document"],
                ["linux-x64", "windows-x64"], "10.1.0", routes, actions),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(registered.AppId == appId && registered.Version == "1.2.0" &&
               registered.ResourceTypes.SequenceEqual(["document"], StringComparer.Ordinal) &&
               registered.RequiredCapabilities.SequenceEqual(["resource.read", "resource.write"], StringComparer.Ordinal) &&
               registered.Routes is { Count: 2 } && registered.Actions is { Count: 2 },
            "app registration did not retain stable identity, version, types, routes, actions and capabilities");
        var found = await rt.PlatformHost.FindApplicationAsync(appId, rt.OwnerContext).ConfigureAwait(false);
        Expect(found is not null && found.Version == "1.2.0" && found.Routes is { Count: 2 } && found.Actions is { Count: 2 },
            "registered app was not discoverable with its declaration");

        var studioType = new ResourceTypeDescriptor("document", "1.0.0", "document", appId, ["title"], ["resource.read", "resource.write"]);
        await rt.Resources.RegisterTypeAsync(studioType, rt.OwnerContext).ConfigureAwait(false);
        var studioDoc = new ResourceRef("studio-doc-1", appId, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(studioDoc, "Studio document", "document", "1.0.0", "document", Classification.Private, "studio content", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var resolution = await rt.PlatformHost.ResolveResourceAsync(appId, "document", rt.OwnerContext).ConfigureAwait(false);
        Expect(resolution.Resolved && resolution.State == "resolved" && resolution.AppId == appId &&
               resolution.OpenRouteId == "open.document" && resolution.CreateRouteId == "create.document" &&
               resolution.Actions is not null && resolution.Actions.SequenceEqual(["edit", "share"], StringComparer.Ordinal) &&
               resolution.RequiredCapabilities is not null &&
               resolution.RequiredCapabilities.SequenceEqual(["resource.read", "resource.write"], StringComparer.Ordinal),
            "resource resolution did not return the opening/creation routes, actions and required capabilities");
        var unregistered = await rt.PlatformHost.ResolveResourceAsync("app.unregistered", "document", rt.OwnerContext).ConfigureAwait(false);
        Expect(!unregistered.Resolved && unregistered.State == "not_registered" && unregistered.OpenRouteId is null &&
               unregistered.CreateRouteId is null && unregistered.Actions is null,
            "unregistered app resource resolution did not report not_registered neutrally");
        var unsupported = await rt.PlatformHost.ResolveResourceAsync(appId, "spreadsheet", rt.OwnerContext).ConfigureAwait(false);
        Expect(!unsupported.Resolved && unsupported.State == "unsupported_type" && unsupported.OpenRouteId is null &&
               unsupported.CreateRouteId is null,
            "resource resolution did not report an unsupported resource type");

        var instances = await rt.PlatformHost.ListInstancesAsync(rt.OwnerContext).ConfigureAwait(false);
        var windows = await rt.PlatformHost.ListWindowsAsync(rt.OwnerContext).ConfigureAwait(false);
        Expect(instances.All(instance => instance.AppId != appId) && windows.All(window => window.OwnerApp != appId),
            "installing/registering the app started a runtime instance or opened a window");
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-app-stranger", PrincipalKind.User, "App Stranger", "app-stranger-pass").ConfigureAwait(false);
        var strangerResource = await rt.Resources.ResolveAsync(studioDoc, stranger).ConfigureAwait(false);
        Expect(strangerResource.Availability == ResourceAvailability.Denied && strangerResource.Resource is null,
            "app registration granted access to the app's resources");
        var strangerDecision = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(stranger.Principal, stranger.SessionId, "resource.read", "10.1.0", studioDoc,
                stranger.Scope, ["read"], EffectClass.LocalRead),
            stranger).ConfigureAwait(false);
        Expect(strangerDecision.Kind == PolicyDecisionKind.Deny,
            "app registration granted a capability to every principal");

        await ExpectV10Async(
            () => rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration("app.bad-routes", "Bad Routes", "1.0.0", ["main"],
                    ["resource.read"], ["document"], ["linux-x64"], "10.1.0",
                    [new ApplicationRoute("open.document", "open", "document", "/open")], null), rt.OwnerContext),
            "platform.routes_required", "app registration without create route").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration("app.bad-kind", "Bad Kind", "1.0.0", ["main"],
                    ["resource.read"], ["document"], ["linux-x64"], "10.1.0",
                    [new ApplicationRoute("open.document", "launch", "document", "/open")], null), rt.OwnerContext),
            "platform.route_invalid", "app route with invalid kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration("app.bad-route-type", "Bad Route Type", "1.0.0", ["main"],
                    ["resource.read"], ["document"], ["linux-x64"], "10.1.0",
                    [new ApplicationRoute("open.sheet", "open", "spreadsheet", "/open"),
                     new ApplicationRoute("create.sheet", "create", "spreadsheet", "/create")], null), rt.OwnerContext),
            "platform.route_type_unknown", "app route for an undeclared resource type").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration("app.bad-action-type", "Bad Action Type", "1.0.0", ["main"],
                    ["resource.read"], ["document"], ["linux-x64"], "10.1.0", null,
                    [new ApplicationAction("edit", "Edit", "spreadsheet", ["resource.read"])]), rt.OwnerContext),
            "platform.action_type_unknown", "app action for an undeclared resource type").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration("app.bad-action-cap", "Bad Action Cap", "1.0.0", ["main"],
                    ["resource.read"], ["document"], ["linux-x64"], "10.1.0", null,
                    [new ApplicationAction("edit", "Edit", "document", ["resource.write"])]), rt.OwnerContext),
            "platform.action_capability_unknown", "app action requiring an undeclared capability").ConfigureAwait(false);

        return "app registration retains stable identity, version, resource types, create/open routes, actions and required capabilities; resource resolution returns routes/actions/capabilities before opening and reports not_registered/unsupported_type neutrally; registration does not start a runtime, open a window or grant access/capabilities; invalid routes/actions are refused";
    }

    private async Task<string> AiProposalReviewAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var target = new ResourceRef("verify-ai-target", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(target, "AI target", "document", "1.0.0", "document", Classification.Private, "alpha beta", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var proposal = await rt.AiProposals.ProposeAsync(
            new AiProposalRequest(target, "1", "ai-run-42",
                [new AiProposalChangeRequest("replace", "gamma beta"), new AiProposalChangeRequest("append", " (reviewed)")],
                ProposedTitle: "AI target updated", DataMutation: true),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(proposal.State == "proposed" && proposal.Target == target && proposal.ExpectedRevision == "1" &&
               proposal.OriginatingRunId == "ai-run-42" && proposal.BeforeTitle == "AI target" &&
               proposal.BeforeContent == "alpha beta" && proposal.ProposedTitle == "AI target updated" &&
               proposal.ProposedContent == "gamma beta (reviewed)" && proposal.Changes.Count == 2 &&
               proposal.Changes[0].Before == "alpha beta" && proposal.Changes[0].After == "gamma beta" &&
               proposal.Changes[1].Before == "gamma beta" && proposal.Changes[1].After == "gamma beta (reviewed)" &&
               proposal.ReviewRequired && proposal.DataReviewRequired && !proposal.TakeActionsBypassAllowed &&
               proposal.ReviewedAt is null,
            "AI proposal did not identify target, expected revision, affected changes and originating run");
        var beforeApply = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(beforeApply.Resource?.Ref.Revision == "1" && beforeApply.Resource?.Content == "alpha beta",
            "proposing a mutation changed the source before review/apply");

        await ExpectV10Async(
            () => rt.AiProposals.ApplyAsync(proposal.ProposalId, takeActionsPreference: true, rt.OwnerContext),
            "proposal.review_required", "applying a Data AI mutation before review with Take actions preference").ConfigureAwait(false);
        var stillBeforeReview = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(stillBeforeReview.Resource?.Ref.Revision == "1" && stillBeforeReview.Resource?.Content == "alpha beta",
            "an unreviewed AI proposal bypassed review and changed the source");

        var review = await rt.AiProposals.ReviewAsync(proposal.ProposalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(review.ProposalId == proposal.ProposalId && review.Target == target && review.ExpectedRevision == "1" &&
               review.OriginatingRunId == "ai-run-42" && review.BeforeTitle == "AI target" &&
               review.BeforeContent == "alpha beta" && review.ProposedTitle == "AI target updated" &&
               review.ProposedContent == "gamma beta (reviewed)" && review.Changes.Count == 2 &&
               review.Changes[0].Before == "alpha beta" && review.Changes[1].After == "gamma beta (reviewed)" &&
               review.ReviewRequired && review.ShowsAffectedContentBeforeApply,
            "review did not show the affected before/proposed content and run before apply");
        var reviewed = await rt.AiProposals.InspectAsync(proposal.ProposalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(reviewed.State == "reviewed" && reviewed.ReviewedAt is not null &&
               reviewed.ReviewShownContent == "gamma beta (reviewed)",
            "review state or shown affected content was not persisted");

        var applied = await rt.AiProposals.ApplyAsync(proposal.ProposalId, takeActionsPreference: true, rt.OwnerContext).ConfigureAwait(false);
        Expect(applied.Outcome == "applied" && applied.AppliedRevision == "2" &&
               applied.Proposal.State == "applied" && applied.Proposal.AppliedAt is not null &&
               applied.Proposal.AppliedRevision == "2" && applied.Proposal.DataReviewRequired &&
               !applied.Proposal.TakeActionsBypassAllowed,
            "reviewed AI proposal was not applied as revision 2");
        var afterApply = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterApply.Resource?.Ref.Revision == "2" && afterApply.Resource?.Content == "gamma beta (reviewed)" &&
               afterApply.Resource?.Title == "AI target updated",
            "applied AI proposal did not update the canonical target content/title");
        await ExpectV10Async(
            () => rt.AiProposals.RejectAsync(proposal.ProposalId, rt.OwnerContext),
            "proposal.already_applied", "rejecting an already-applied AI proposal").ConfigureAwait(false);

        var rejectedProposal = await rt.AiProposals.ProposeAsync(
            new AiProposalRequest(target, "2", "ai-run-43",
                [new AiProposalChangeRequest("replace", "rejected content")], DataMutation: true),
            rt.OwnerContext).ConfigureAwait(false);
        var rejected = await rt.AiProposals.RejectAsync(rejectedProposal.ProposalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(rejected.State == "rejected" && rejected.RejectedAt is not null && rejected.AppliedAt is null,
            "rejecting the AI proposal did not record a rejected state");
        var afterReject = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterReject.Resource?.Ref.Revision == "2" && afterReject.Resource?.Content == "gamma beta (reviewed)",
            "rejecting an AI proposal changed the source");
        await ExpectV10Async(
            () => rt.AiProposals.ApplyAsync(rejectedProposal.ProposalId, takeActionsPreference: true, rt.OwnerContext),
            "proposal.rejected", "applying a rejected AI proposal").ConfigureAwait(false);

        var staleProposal = await rt.AiProposals.ProposeAsync(
            new AiProposalRequest(target, "2", "ai-run-44",
                [new AiProposalChangeRequest("replace", "stale ai content")], DataMutation: true),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(target, "2", new ChangeSet("Newer target revision", "newer target content"), rt.OwnerContext).ConfigureAwait(false);
        await rt.AiProposals.ReviewAsync(staleProposal.ProposalId, rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AiProposals.ApplyAsync(staleProposal.ProposalId, takeActionsPreference: true, rt.OwnerContext),
            "proposal.stale_target", "applying an AI proposal after the target changed").ConfigureAwait(false);
        var afterStaleApply = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStaleApply.Resource?.Ref.Revision == "3" && afterStaleApply.Resource?.Content == "newer target content",
            "a stale AI proposal overwrote the newer target revision");
        await ExpectV10Async(
            () => rt.AiProposals.ProposeAsync(new AiProposalRequest(target, "2", "ai-run-45",
                    [new AiProposalChangeRequest("replace", "stale proposal")], DataMutation: true), rt.OwnerContext),
            "proposal.stale_target", "proposing against an old target revision").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-ai-proposal-stranger", PrincipalKind.User, "AI Proposal Stranger", "ai-proposal-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AiProposals.ProposeAsync(new AiProposalRequest(target, "3", "ai-run-denied",
                    [new AiProposalChangeRequest("replace", "denied")], DataMutation: true), stranger),
            "info.permission_denied", "unpermitted AI proposal on a target").ConfigureAwait(false);

        return "AI proposal identifies target, expected revision, affected changes and originating run; Data mutation before review is refused even with Take actions preference; review shows before/proposed content and changes; apply commits the reviewed proposal once; reject preserves the source; stale apply/propose refuses without overwriting newer revision; unpermitted proposal is refused";
    }

    private async Task<string> ExternalEffectsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var target = new ResourceRef("verify-effect-target", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(target, "Effect target", "document", "1.0.0", "document", Classification.Private, "effect body", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var begun = await rt.ExternalEffects.BeginAsync(
            new ExternalEffectRequest("verify-effect-send", "mail.send", "1.0.0", target, "args-digest-1", "send"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(begun.State == "pending" && begun.OperationId == "verify-effect-send" &&
               begun.ActionId == "mail.send" && begun.ActionVersion == "1.0.0" &&
               begun.EffectKind == "send" && begun.Target == target && begun.ArgumentsDigest == "args-digest-1" &&
               begun.ConfirmedReceiptId is null && begun.Attempts == 1 && begun.ReconciliationSteps.Count == 0,
            "external effect begin did not retain action identity, target, digest and pending state");
        var confirmed = await rt.ExternalEffects.ConfirmAsync(begun.OperationId, "receipt-send-1", rt.OwnerContext).ConfigureAwait(false);
        Expect(confirmed.State == "confirmed" && confirmed.ConfirmedReceiptId == "receipt-send-1" &&
               confirmed.ConfirmedAt is not null && confirmed.ActionId == "mail.send" &&
               confirmed.ActionVersion == "1.0.0" && confirmed.EffectKind == "send" && confirmed.Attempts == 1,
            "external effect confirmation did not retain the action identity and confirmed receipt");
        var confirmedAgain = await rt.ExternalEffects.ConfirmAsync(begun.OperationId, "receipt-send-other", rt.OwnerContext).ConfigureAwait(false);
        Expect(confirmedAgain.State == "confirmed" && confirmedAgain.ConfirmedReceiptId == "receipt-send-1" &&
               confirmedAgain.Attempts == 1,
            "confirming a confirmed external effect again changed its receipt or repeated the attempt");

        foreach (var reason in new[] { "reconstructed-interface", "retry", "reopened", "branch", "edited-message" })
        {
            var reentered = await rt.ExternalEffects.ReenterAsync(begun.OperationId, reason, rt.OwnerContext).ConfigureAwait(false);
            Expect(reentered.Outcome == "confirmed" && !reentered.Repeated &&
                   reentered.Effect.ConfirmedReceiptId == "receipt-send-1" &&
                   reentered.Effect.Attempts == 1 && reentered.Effect.State == "confirmed",
                $"re-entering a confirmed external effect ({reason}) repeated the effect or lost its receipt");
        }

        var begunAgain = await rt.ExternalEffects.BeginAsync(
            new ExternalEffectRequest("verify-effect-send", "mail.send", "1.0.0", target, "different-args-digest", "send"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(begunAgain.State == "confirmed" && begunAgain.ConfirmedReceiptId == "receipt-send-1" &&
               begunAgain.ArgumentsDigest == "args-digest-1" && begunAgain.Attempts == 1,
            "reopening the interface re-ran a confirmed external effect operation identity");

        var uncertainBegin = await rt.ExternalEffects.BeginAsync(
            new ExternalEffectRequest("verify-effect-purchase", "shop.purchase", "1.0.0", target, "args-digest-2", "purchase"),
            rt.OwnerContext).ConfigureAwait(false);
        var uncertain = await rt.ExternalEffects.RecordUncertainAsync(uncertainBegin.OperationId,
            "The request timed out before the owner acknowledged the purchase.", rt.OwnerContext).ConfigureAwait(false);
        Expect(uncertain.Outcome == "uncertain" && !uncertain.Repeated && uncertain.Effect.State == "uncertain" &&
               uncertain.Effect.ConfirmedReceiptId is null && uncertain.Effect.Attempts == 1 &&
               uncertain.ReconciliationSteps is { Count: 3 } && uncertain.Effect.ReconciliationSteps.Count == 3 &&
               (uncertain.Effect.UncertaintyDetail ?? string.Empty).Contains("timed out", StringComparison.OrdinalIgnoreCase) &&
               uncertain.ReconciliationSteps.Any(step => step.Contains("confirmed receipt", StringComparison.OrdinalIgnoreCase)) &&
               uncertain.ReconciliationSteps.Any(step => step.Contains("Do not repeat", StringComparison.OrdinalIgnoreCase)),
            "uncertain acknowledgement did not become an explicit uncertain outcome with a reconciliation path");
        var uncertainReenter = await rt.ExternalEffects.ReenterAsync(uncertain.Effect.OperationId, "retry", rt.OwnerContext).ConfigureAwait(false);
        Expect(uncertainReenter.Outcome == "uncertain" && !uncertainReenter.Repeated &&
               uncertainReenter.ReconciliationSteps is { Count: 3 } && uncertainReenter.Effect.Attempts == 1,
            "retrying an uncertain external effect repeated it or hid the reconciliation path");
        var uncertainAgain = await rt.ExternalEffects.BeginAsync(
            new ExternalEffectRequest("verify-effect-purchase", "shop.purchase", "1.0.0", target, "args-digest-2", "purchase"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(uncertainAgain.State == "uncertain" && uncertainAgain.Attempts == 1,
            "re-beginning an uncertain external effect created a new attempt");
        await ExpectV10Async(
            () => rt.ExternalEffects.ConfirmAsync(uncertain.Effect.OperationId, "unrelated-receipt", rt.OwnerContext),
            "effect.confirmation_mismatch", "confirming an uncertain effect with a non-owner receipt").ConfigureAwait(false);
        var reconciled = await rt.ExternalEffects.ReconcileAsync(uncertain.Effect.OperationId, confirmed: true, "receipt-purchase-1", rt.OwnerContext).ConfigureAwait(false);
        Expect(reconciled.State == "confirmed" && reconciled.ConfirmedReceiptId == "receipt-purchase-1" &&
               reconciled.ReconciliationSteps.Count == 0 && reconciled.Attempts == 1,
            "reconciling an uncertain external effect as confirmed did not retain the receipt or clear the path");
        var reconciledReenter = await rt.ExternalEffects.ReenterAsync(uncertain.Effect.OperationId, "reconstructed-interface", rt.OwnerContext).ConfigureAwait(false);
        Expect(reconciledReenter.Outcome == "confirmed" && !reconciledReenter.Repeated &&
               reconciledReenter.Effect.Attempts == 1,
            "re-entering a reconciled external effect repeated it");

        var notAppliedBegin = await rt.ExternalEffects.BeginAsync(
            new ExternalEffectRequest("verify-effect-delete", "files.delete", "1.0.0", target, "args-digest-3", "delete"),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.ExternalEffects.RecordUncertainAsync(notAppliedBegin.OperationId, "delete acknowledgement lost", rt.OwnerContext).ConfigureAwait(false);
        var pending = await rt.ExternalEffects.ReconcileAsync(notAppliedBegin.OperationId, confirmed: false, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(pending.State == "pending" && pending.ConfirmedReceiptId is null &&
               pending.ReconciliationSteps.Count == 0 && pending.Attempts == 1,
            "reconciling an uncertain effect as not applied did not return to a safe pending state");

        foreach (var kind in new[] { "send", "purchase", "publish", "execute", "grant", "delete" })
        {
            var operationId = $"verify-effect-kind-{kind}";
            var actionId = $"effect.{kind}";
            var created = await rt.ExternalEffects.BeginAsync(
                new ExternalEffectRequest(operationId, actionId, "2.1.0", target, $"digest-{kind}", kind), rt.OwnerContext).ConfigureAwait(false);
            var done = await rt.ExternalEffects.ConfirmAsync(operationId, $"receipt-{kind}", rt.OwnerContext).ConfigureAwait(false);
            Expect(created.State == "pending" && created.EffectKind == kind && created.ActionId == actionId &&
                   created.ActionVersion == "2.1.0" && done.State == "confirmed" &&
                   done.ConfirmedReceiptId == $"receipt-{kind}" && done.EffectKind == kind &&
                   done.ActionId == actionId && done.ActionVersion == "2.1.0" && done.Attempts == 1,
                $"external effect kind '{kind}' did not retain its action identity and confirmed receipt");
        }

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-effect-stranger", PrincipalKind.User, "Effect Stranger", "effect-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ExternalEffects.BeginAsync(new ExternalEffectRequest("verify-effect-denied", "mail.send", "1.0.0", target, "denied", "send"), stranger),
            "info.permission_denied", "unpermitted external effect begin").ConfigureAwait(false);

        return "external effects retain action identity and confirmed receipt across send/purchase/publish/execute/grant/delete; uncertain acknowledgement is explicit with reconciliation path; retry/reopen/branch/edit/reconstructed UI never repeats a confirmed effect; reconcile as confirmed uses owner receipt and as not-applied returns to pending; unpermitted begin is denied";
    }

    private async Task<string> ConcurrentEditsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-concurrent-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Verify concurrent doc", "document", "1.0.0", "document", Classification.Private, "base content", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var committed = await rt.ConcurrentEdits.EditAsync(
            new ConcurrentEditRequest(docRef, "1", "local independent edit"), rt.OwnerContext).ConfigureAwait(false);
        Expect(committed.Outcome == "committed" && committed.Committed?.Ref.Revision == "2" &&
               committed.Committed.Content == "local independent edit" && committed.Comparison is null,
            "current edit did not commit revision 2");

        var conflict = await rt.ConcurrentEdits.EditAsync(
            new ConcurrentEditRequest(docRef, "1", "stale network edit", "Network incoming title"), rt.OwnerContext).ConfigureAwait(false);
        Expect(conflict.Outcome == "conflict" && conflict.Comparison is not null &&
               conflict.Comparison.State == "conflict" && conflict.Comparison.Resource == docRef &&
               conflict.Comparison.BaseRevision == "1" && conflict.Comparison.CurrentRevision == "2" &&
               conflict.Comparison.CurrentContent == "local independent edit" &&
               conflict.Comparison.CurrentTitle == "Verify concurrent doc" &&
               conflict.Comparison.IncomingContent == "stale network edit" &&
               conflict.Comparison.IncomingTitle == "Network incoming title",
            "stale expected revision did not produce an inspectable current/incoming conflict");
        var afterConflict = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterConflict.Resource?.Ref.Revision == "2" && afterConflict.Resource?.Content == "local independent edit",
            "a later network message overwrote independently edited work");
        var inspected = await rt.ConcurrentEdits.InspectAsync(conflict.Comparison!.ConflictId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected == conflict.Comparison, "conflict comparison was not persisted for inspection");

        var preserved = await rt.ConcurrentEdits.PreserveBothAsync(conflict.Comparison.ConflictId, rt.OwnerContext).ConfigureAwait(false);
        Expect(preserved.Outcome == "preserved" && preserved.PreservedVersion is not null &&
               preserved.PreservedVersion.Owner == docRef.Owner &&
               preserved.PreservedVersion.IdentityKey != docRef.IdentityKey &&
               preserved.Comparison is not null && preserved.Comparison.State == "preserved" &&
               preserved.Comparison.PreservedVersion == preserved.PreservedVersion,
            "preserve-both did not retain both versions as distinct identities");
        var preservedResolved = await rt.Resources.ResolveAsync(preserved.PreservedVersion!, rt.OwnerContext).ConfigureAwait(false);
        Expect(preservedResolved.Availability == ResourceAvailability.Available &&
               preservedResolved.Resource?.Content == "stale network edit" &&
               preservedResolved.Resource?.Title == "Network incoming title" &&
               preservedResolved.Resource?.Metadata?["conflictId"] == conflict.Comparison.ConflictId &&
               preservedResolved.Resource?.Metadata?["baseRevision"] == "1" &&
               preservedResolved.Resource?.Metadata?["currentRevision"] == "2" &&
               preservedResolved.Resource?.Metadata?["preservedFrom"] == "incoming",
            "preserved incoming version did not retain its content, title or conflict provenance");
        var sourceAfterPreserve = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(sourceAfterPreserve.Resource?.Ref.Revision == "2" && sourceAfterPreserve.Resource?.Content == "local independent edit",
            "preserving both versions changed the current resource");

        var merged = await rt.ConcurrentEdits.MergeAsync(conflict.Comparison.ConflictId,
            "merged content from both", "Merged title", rt.OwnerContext).ConfigureAwait(false);
        Expect(merged.Outcome == "merged" && merged.Merge is not null &&
               merged.Merge.BaseRevision == "1" && merged.Merge.CurrentRevision == "2" &&
               merged.Merge.MergedRevision == "3" && merged.Merge.UndoAvailable &&
               merged.Merge.RevertedRevision is null && merged.Committed?.Ref.Revision == "3" &&
               merged.Committed.Content == "merged content from both" && merged.Committed.Title == "Merged title" &&
               merged.Comparison is not null && merged.Comparison.State == "merged" &&
               merged.Comparison.MergedRevision == "3" && merged.Comparison.UndoRecordId == merged.Merge.MergeId,
            "merge did not retain its source revisions, merged revision and recovery record");

        var reverted = await rt.ConcurrentEdits.UndoMergeAsync(conflict.Comparison.ConflictId, rt.OwnerContext).ConfigureAwait(false);
        Expect(reverted.Outcome == "reverted" && reverted.Merge is not null &&
               reverted.Merge.RevertedRevision == "4" && !reverted.Merge.UndoAvailable &&
               reverted.Merge.BaseRevision == "1" && reverted.Merge.CurrentRevision == "2" &&
               reverted.Merge.MergedRevision == "3" &&
               reverted.Committed?.Ref.Revision == "4" && reverted.Committed.Content == "local independent edit" &&
               reverted.Comparison is not null && reverted.Comparison.State == "reverted" &&
               reverted.Comparison.UndoRecordId == reverted.Merge.MergeId,
            "merge recovery record did not restore the pre-merge current content as a new revision");
        var history = await rt.Resources.HistoryAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(history.Count == 4 && history.Any(item => item.Revision == "1") && history.Any(item => item.Revision == "2") &&
               history.Any(item => item.Revision == "3") && history.Any(item => item.Revision == "4"),
            "merge/recovery did not retain all source revisions in history");

        var secondRef = new ResourceRef("verify-concurrent-doc-2", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(secondRef, "Verify concurrent doc 2", "document", "1.0.0", "document", Classification.Private, "base two", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.ConcurrentEdits.EditAsync(new ConcurrentEditRequest(secondRef, "1", "branch a"), rt.OwnerContext).ConfigureAwait(false);
        var secondConflict = await rt.ConcurrentEdits.EditAsync(new ConcurrentEditRequest(secondRef, "1", "branch b"), rt.OwnerContext).ConfigureAwait(false);
        Expect(secondConflict.Outcome == "conflict" && secondConflict.Comparison is not null &&
               secondConflict.Comparison.CurrentContent == "branch a" && secondConflict.Comparison.IncomingContent == "branch b",
            "second stale edit did not capture competing versions");
        await rt.Resources.CommitAsync(secondRef, "2", new ChangeSet("Newer local edit", "newer local content"), rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ConcurrentEdits.MergeAsync(secondConflict.Comparison!.ConflictId, "unsafe merge", null, rt.OwnerContext),
            "concurrent.merge_stale", "merge after a newer local revision").ConfigureAwait(false);
        var secondAfter = await rt.Resources.ResolveAsync(secondRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(secondAfter.Resource?.Ref.Revision == "3" && secondAfter.Resource?.Content == "newer local content",
            "a stale merge overwrote a newer local revision");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-concurrent-stranger", PrincipalKind.User, "Concurrent Stranger", "concurrent-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ConcurrentEdits.InspectAsync(conflict.Comparison.ConflictId, stranger),
            "info.permission_denied", "conflict inspection without resource permission").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ConcurrentEdits.EditAsync(new ConcurrentEditRequest(docRef, "4", "denied edit"), stranger),
            "info.permission_denied", "unpermitted concurrent edit").ConfigureAwait(false);

        return "stale expected revision produces inspectable conflict with current/incoming content and never overwrites independent work; preserve-both keeps both versions with conflict provenance; merge retains source/merged revisions and recovery record; recovery restores pre-merge content as a new revision; stale merge refuses and preserves newer revision; unpermitted inspect/edit denied";
    }

    private async Task<string> RevocationNarrowingAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var member = await rt.RegisterAndAuthenticateAsync("user:verify-revoke-member", PrincipalKind.User, "Revoke Member", "revoke-member-pass").ConfigureAwait(false);
        var docRef = new ResourceRef("verify-revoke-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Revocation document", "document", "1.0.0", "document", Classification.Private, "protected content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var originalGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.*", $"{owner}/document/{docRef.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        var writeBefore = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(member.Principal, member.SessionId, "resource.write", "10.1.0", docRef, member.Scope, ["write"], EffectClass.LocalWrite),
            member).ConfigureAwait(false);
        Expect(writeBefore.Kind == PolicyDecisionKind.Allow, "initial member grant did not allow a protected write");

        var narrowed = await rt.Revocations.NarrowGrantAsync(
            new NarrowGrantRequest(originalGrant.GrantId, ["read"],
                [new RevocationPeer("verify-peer-flight", "in-flight"), new RevocationPeer("verify-peer-offline", "offline")]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(narrowed.LocalState == "revoked-local" && narrowed.OriginalGrantId == originalGrant.GrantId &&
               narrowed.NarrowedGrantId != originalGrant.GrantId && narrowed.PrincipalId == member.Principal.PrincipalId &&
               narrowed.PreviousScopes.SequenceEqual(["read", "write"], StringComparer.Ordinal) &&
               narrowed.RemainingScopes.SequenceEqual(["read"], StringComparer.Ordinal) &&
               narrowed.Cleanup.Count == 2 &&
               narrowed.Cleanup.All(item => item.State == "pending" && !item.ConfirmedErased && item.ConfirmedAt is null) &&
               narrowed.Cleanup.Any(item => item.PeerId == "verify-peer-flight" && item.Kind == "in-flight") &&
               narrowed.Cleanup.Any(item => item.PeerId == "verify-peer-offline" && item.Kind == "offline") &&
               narrowed.RemoteCopiesStatus == "pending-peer-confirmation" && !narrowed.RemoteCopiesErased,
            "grant narrowing did not revoke the original, issue the narrowed grant and keep in-flight/offline cleanup pending");
        var writeAfter = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(member.Principal, member.SessionId, "resource.write", "10.1.0", docRef, member.Scope, ["write"], EffectClass.LocalWrite),
            member).ConfigureAwait(false);
        var readAfter = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(member.Principal, member.SessionId, "resource.read", "10.1.0", docRef, member.Scope, ["read"], EffectClass.LocalRead),
            member).ConfigureAwait(false);
        Expect(writeAfter.Kind == PolicyDecisionKind.Deny && readAfter.Kind == PolicyDecisionKind.Allow,
            "narrowing did not prevent subsequent protected writes while preserving the remaining read scope");

        var afterFlight = await rt.Revocations.ConfirmPeerAsync(narrowed.NarrowingId, "verify-peer-flight", true, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterFlight.Cleanup.Single(item => item.PeerId == "verify-peer-flight").State == "confirmed" &&
               afterFlight.Cleanup.Single(item => item.PeerId == "verify-peer-flight").ConfirmedErased &&
               afterFlight.Cleanup.Single(item => item.PeerId == "verify-peer-offline").State == "pending" &&
               afterFlight.RemoteCopiesStatus == "pending-peer-confirmation" && !afterFlight.RemoteCopiesErased,
            "an unavailable peer did not remain pending while the in-flight peer confirmed");
        var afterOffline = await rt.Revocations.ConfirmPeerAsync(narrowed.NarrowingId, "verify-peer-offline", false, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterOffline.Cleanup.Single(item => item.PeerId == "verify-peer-offline").State == "confirmed-not-erased" &&
               !afterOffline.Cleanup.Single(item => item.PeerId == "verify-peer-offline").ConfirmedErased &&
               afterOffline.RemoteCopiesStatus == "confirmed-not-erased" && !afterOffline.RemoteCopiesErased,
            "a peer that did not erase cleanup was reported as fully erased");
        var inspected = await rt.Revocations.InspectAsync(narrowed.NarrowingId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected.NarrowingId == narrowed.NarrowingId && inspected.LocalState == "revoked-local" &&
               !inspected.RemoteCopiesErased && inspected.RemoteCopiesStatus == "confirmed-not-erased" &&
               inspected.Cleanup.Count == 2 &&
               inspected.Cleanup.Single(item => item.PeerId == "verify-peer-flight").State == "confirmed" &&
               inspected.Cleanup.Single(item => item.PeerId == "verify-peer-offline").State == "confirmed-not-erased",
            "narrowing cleanup state was not persisted separately from the local revocation");

        var docTwo = new ResourceRef("verify-revoke-doc-2", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docTwo, "Revocation document 2", "document", "1.0.0", "document", Classification.Private, "second protected content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var secondGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.*", $"{owner}/document/{docTwo.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        var localOnly = await rt.Revocations.NarrowGrantAsync(
            new NarrowGrantRequest(secondGrant.GrantId, ["read"]), rt.OwnerContext).ConfigureAwait(false);
        Expect(localOnly.Cleanup.Count == 0 && localOnly.RemoteCopiesStatus == "unconfirmed-local-only" &&
               !localOnly.RemoteCopiesErased && localOnly.LocalState == "revoked-local",
            "a local-only revocation claimed remote copies were erased without peer confirmation");

        var docThree = new ResourceRef("verify-revoke-doc-3", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docThree, "Revocation document 3", "document", "1.0.0", "document", Classification.Private, "third protected content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var thirdGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.read", $"{owner}/document/{docThree.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Revocations.NarrowGrantAsync(new NarrowGrantRequest(thirdGrant.GrantId, ["read", "admin"]), rt.OwnerContext),
            "revocation.scope_widening", "narrowing that adds a scope").ConfigureAwait(false);
        var thirdRead = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(member.Principal, member.SessionId, "resource.read", "10.1.0", docThree, member.Scope, ["read"], EffectClass.LocalRead),
            member).ConfigureAwait(false);
        Expect(thirdRead.Kind == PolicyDecisionKind.Allow, "a refused widening changed the original active grant");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-revoke-stranger", PrincipalKind.User, "Revoke Stranger", "revoke-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Revocations.NarrowGrantAsync(new NarrowGrantRequest(thirdGrant.GrantId, ["read"]), stranger),
            "info.permission_denied", "unpermitted grant narrowing").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Revocations.ConfirmPeerAsync(narrowed.NarrowingId, "verify-peer-flight", true, stranger),
            "info.permission_denied", "unpermitted peer cleanup confirmation").ConfigureAwait(false);

        return "grant narrowing revokes the original and issues narrowed scopes so subsequent protected writes are denied while read remains; in-flight/offline cleanup stays separate and pending until peer confirmation; peers that don't erase are not claimed erased; local-only revocation never claims remote copies erased; widening is refused and unpermitted narrow/confirm are denied";
    }

    private async Task<string> CollaborationRolesAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-collab-doc", owner, "document");
        var unrelatedRef = new ResourceRef("verify-collab-unrelated", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Verify collab doc", "document", "1.0.0", "document", Classification.Private, "shared content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(unrelatedRef, "Verify unrelated doc", "document", "1.0.0", "document", Classification.Private, "unrelated content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var viewer = await rt.RegisterAndAuthenticateAsync("user:verify-collab-viewer", PrincipalKind.User, "Collab Viewer", "collab-viewer-pass").ConfigureAwait(false);
        var suggester = await rt.RegisterAndAuthenticateAsync("user:verify-collab-suggester", PrincipalKind.User, "Collab Suggester", "collab-suggester-pass").ConfigureAwait(false);
        var editor = await rt.RegisterAndAuthenticateAsync("user:verify-collab-editor", PrincipalKind.User, "Collab Editor", "collab-editor-pass").ConfigureAwait(false);
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-collab-stranger", PrincipalKind.User, "Collab Stranger", "collab-stranger-pass").ConfigureAwait(false);

        var viewerGlobalRead = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(viewer.Principal, viewer.SessionId, "resource.read", "10.1.0", docRef, viewer.Scope, ["read"], EffectClass.LocalRead),
            viewer).ConfigureAwait(false);
        Expect(viewerGlobalRead.Kind == PolicyDecisionKind.Deny,
            "test precondition failed: viewer unexpectedly has a global AI/resource permission");
        await rt.Collaboration.GrantRoleAsync(new CollaborationRoleRequest(docRef, viewer.Principal.PrincipalId, "View"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Collaboration.GrantRoleAsync(new CollaborationRoleRequest(docRef, suggester.Principal.PrincipalId, "Suggest"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Collaboration.GrantRoleAsync(new CollaborationRoleRequest(docRef, editor.Principal.PrincipalId, "Edit"), rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Collaboration.GrantRoleAsync(new CollaborationRoleRequest(docRef, stranger.Principal.PrincipalId, "Edit"), stranger),
            "info.permission_denied", "unpermitted collaboration role grant").ConfigureAwait(false);

        var presence = await rt.Collaboration.UpdatePresenceAsync(
            new CollaborationPresenceRequest(docRef, "active", "paragraph 2"), viewer).ConfigureAwait(false);
        Expect(presence.ParticipantId == viewer.Principal.PrincipalId && presence.Scope == viewer.Scope.WorkspaceId &&
               presence.Role == "View" && presence.State == "active" && presence.Selection == "paragraph 2" &&
               presence.Resource == docRef,
            "view role presence did not identify participant, scope, role and selection independently of global permissions");
        var selection = await rt.Collaboration.SelectAsync(
            new CollaborationSelectionRequest(docRef, "viewer-selection-1", "paragraph 3"), viewer).ConfigureAwait(false);
        Expect(selection.ParticipantId == viewer.Principal.PrincipalId && selection.Scope == viewer.Scope.WorkspaceId &&
               selection.SelectionId == "viewer-selection-1" && selection.Anchor == "paragraph 3" && selection.Resource == docRef,
            "collaboration selection did not identify participant and scope");
        var comment = await rt.Collaboration.CommentAsync(
            new CollaborationCommentRequest(docRef, "paragraph 3", "Looks good"), viewer).ConfigureAwait(false);
        Expect(comment.CommentId.StartsWith("collab-comment-", StringComparison.Ordinal) &&
               comment.ParticipantId == viewer.Principal.PrincipalId && comment.Scope == viewer.Scope.WorkspaceId &&
               comment.Anchor == "paragraph 3" && comment.Body == "Looks good" && comment.ParentCommentId is null,
            "view role comment did not identify participant, scope and anchor");
        await ExpectV10Async(
            () => rt.Collaboration.UpdatePresenceAsync(new CollaborationPresenceRequest(docRef, "active"), stranger),
            "collab.role_required", "presence without a collaboration role").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Collaboration.SuggestAsync(new CollaborationSuggestionRequest(docRef, "1", "viewer suggestion"), viewer),
            "collab.suggest_denied", "View role creating a suggestion").ConfigureAwait(false);

        var suggestionOne = await rt.Collaboration.SuggestAsync(
            new CollaborationSuggestionRequest(docRef, "1", "stale suggested text", "block-1"), suggester).ConfigureAwait(false);
        Expect(suggestionOne.State == "pending" && suggestionOne.ParticipantId == suggester.Principal.PrincipalId &&
               suggestionOne.Scope == suggester.Scope.WorkspaceId && suggestionOne.BaseRevision == "1" &&
               suggestionOne.Content == "stale suggested text" && suggestionOne.Anchor == "block-1",
            "Suggest role did not create a scoped pending suggestion with base revision");
        await ExpectV10Async(
            () => rt.Collaboration.ApplySuggestionAsync(suggestionOne.SuggestionId, suggester),
            "collab.apply_denied", "Suggest role applying its own suggestion").ConfigureAwait(false);

        var editorGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(editor.Principal.PrincipalId, "resource.*", $"{owner}/document/{docRef.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(docRef, "1", new ChangeSet("Newer shared content", "newer shared content"), rt.OwnerContext).ConfigureAwait(false);
        var staleApply = await rt.Collaboration.ApplySuggestionAsync(suggestionOne.SuggestionId, editor).ConfigureAwait(false);
        Expect(staleApply.Outcome == "conflict" && staleApply.Suggestion.State == "conflict" &&
               staleApply.Applied is null &&
               (staleApply.Message ?? string.Empty).Contains("changed", StringComparison.OrdinalIgnoreCase),
            "applying a suggestion against a newer revision did not report conflict");
        var afterStaleApply = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStaleApply.Resource?.Ref.Revision == "2" && afterStaleApply.Resource?.Content == "newer shared content",
            "a stale suggestion was applied over the newer shared revision");

        var suggestionTwo = await rt.Collaboration.SuggestAsync(
            new CollaborationSuggestionRequest(docRef, "2", "applied suggested content"), suggester).ConfigureAwait(false);
        var applied = await rt.Collaboration.ApplySuggestionAsync(suggestionTwo.SuggestionId, editor).ConfigureAwait(false);
        Expect(applied.Outcome == "applied" && applied.Suggestion.State == "applied" &&
               applied.Applied?.Ref.Revision == "3" && applied.Applied.Content == "applied suggested content",
            "Edit role with resource permission did not apply the suggestion as revision 3");
        var afterApply = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterApply.Resource?.Ref.Revision == "3" && afterApply.Resource?.Content == "applied suggested content",
            "applied suggestion did not change the shared resource");

        var viewerDraft = await rt.Collaboration.SaveDraftAsync(
            new CollaborationDraftRequest(docRef, "viewer local draft", "3"), viewer).ConfigureAwait(false);
        Expect(viewerDraft.ParticipantId == viewer.Principal.PrincipalId && viewerDraft.Content == "viewer local draft" &&
               viewerDraft.BaseRevision == "3" && viewerDraft.Resource == docRef,
            "collaboration local draft was not retained for the participant");
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(viewer.Principal.PrincipalId, "resource.*", $"{owner}/document/{unrelatedRef.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var unrelatedBefore = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(viewer.Principal, viewer.SessionId, "resource.read", "10.1.0", unrelatedRef, viewer.Scope, ["read"], EffectClass.LocalRead),
            viewer).ConfigureAwait(false);
        Expect(unrelatedBefore.Kind == PolicyDecisionKind.Allow, "unrelated access was not established before leaving the view");

        var left = await rt.Collaboration.LeaveAsync(docRef, viewer).ConfigureAwait(false);
        Expect(left.ParticipantId == viewer.Principal.PrincipalId && left.Resource == docRef &&
               left.LocalDraftsPreserved && left.PreservedDraftCount == 1 &&
               !left.UnrelatedAccessRevoked && !left.SharedWorkDeleted,
            "leaving the collaboration view did not preserve drafts, unrelated access or shared work");
        var draftsAfterLeave = await rt.Collaboration.ListDraftsAsync(docRef, viewer).ConfigureAwait(false);
        Expect(draftsAfterLeave.Count == 1 && draftsAfterLeave[0].DraftId == viewerDraft.DraftId &&
               draftsAfterLeave[0].Content == "viewer local draft",
            "leaving the collaboration view discarded or changed the local draft");
        var unrelatedAfter = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(viewer.Principal, viewer.SessionId, "resource.read", "10.1.0", unrelatedRef, viewer.Scope, ["read"], EffectClass.LocalRead),
            viewer).ConfigureAwait(false);
        Expect(unrelatedAfter.Kind == PolicyDecisionKind.Allow, "leaving the collaboration view revoked unrelated account access");
        var sharedAfterLeave = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(sharedAfterLeave.Resource?.Ref.Revision == "3" && sharedAfterLeave.Resource?.Content == "applied suggested content",
            "leaving the collaboration view deleted or changed shared work");
        await ExpectV10Async(
            () => rt.Collaboration.UpdatePresenceAsync(new CollaborationPresenceRequest(docRef, "active"), viewer),
            "collab.role_required", "presence after leaving the collaboration view").ConfigureAwait(false);

        var suggestionThree = await rt.Collaboration.SuggestAsync(
            new CollaborationSuggestionRequest(docRef, "3", "permission-blocked suggestion"), suggester).ConfigureAwait(false);
        await rt.Permissions.RevokeGrantAsync(editorGrant.GrantId, "revoked before suggestion apply", rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Collaboration.ApplySuggestionAsync(suggestionThree.SuggestionId, editor),
            "info.permission_denied", "applying a suggestion after the Edit role's resource permission was revoked").ConfigureAwait(false);
        var afterDeniedApply = await rt.Resources.ResolveAsync(docRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterDeniedApply.Resource?.Ref.Revision == "3" && afterDeniedApply.Resource?.Content == "applied suggested content",
            "a permission-denied suggestion changed the shared resource");

        return "View/Edit/Suggest roles govern presence/selection/comments/suggestions/apply independently of global AI permissions; presence, selection and comments identify participant and scope; Suggest cannot apply and View cannot suggest; applying rechecks revision (conflict) and permission (denied) before commit; leaving preserves local drafts, unrelated Guardian access and shared work while removing the collaboration role";
    }

    private async Task<string> CanonicalArtifactLinksAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string artifactApp = "app.artifacts";
        const string otherApp = "app.other";
        await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(artifactApp, "Artifacts", "1.0.0", ["main"], ["resource.read", "resource.write"], ["document"], ["linux-x64", "windows-x64"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(
            new ResourceTypeDescriptor("document", "1.0.0", "document", artifactApp, ["title"], ["resource.read", "resource.write"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(
            new ResourceTypeDescriptor("document", "1.0.0", "document", otherApp, ["title"], ["resource.read", "resource.write"]),
            rt.OwnerContext).ConfigureAwait(false);

        var artifactRef = new ResourceRef("canonical-artifact", artifactApp, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(artifactRef, "Canonical artifact", "document", "1.0.0", "document", Classification.Private, "canonical body", null, null, ["artifact"]),
            rt.OwnerContext).ConfigureAwait(false);
        var sourceRef = new ResourceRef("other-app-source", otherApp, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(sourceRef, "Other app source", "document", "1.0.0", "document", Classification.Private, "other app body", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var link = await rt.References.CreateAsync(
            new CreateReferenceRequest(sourceRef, artifactRef, "embed", "link-1", null),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(link.Source == sourceRef && link.Target == artifactRef && link.State == "active" &&
               link.TargetTitleAtCreation == "Canonical artifact",
            "link from another app did not retain the canonical source/target and original title");

        var renamed = await rt.Resources.CommitAsync(
            artifactRef,
            "1",
            new ChangeSet(
                "Rename and move canonical artifact",
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["path"] = "/Projects/Alpha/artifact.txt",
                    ["thumbnail"] = "thumb://canonical-artifact/v1",
                    ["projectMembership"] = "project-alpha"
                },
                Title: "Canonical artifact renamed"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(renamed.Revision == "2" && renamed.Ref.IdentityKey == artifactRef.IdentityKey,
            "renaming or moving the canonical artifact changed its identity");
        var artifact = await rt.Resources.ResolveAsync(artifactRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(artifact.Availability == ResourceAvailability.Available &&
               artifact.Resource?.Ref.IdentityKey == artifactRef.IdentityKey &&
               artifact.Resource?.Ref.Owner == artifactApp && artifact.Resource?.Ref.Type == "document" &&
               artifact.Resource?.Ref.Revision == "2" && artifact.Resource?.Title == "Canonical artifact renamed" &&
               artifact.Resource?.Metadata?["path"] == "/Projects/Alpha/artifact.txt" &&
               artifact.Resource?.Metadata?["thumbnail"] == "thumb://canonical-artifact/v1" &&
               artifact.Resource?.Metadata?["projectMembership"] == "project-alpha" &&
               artifact.Resource?.Content == "canonical body",
            "canonical artifact identity/owning app/type/revision or mutable title/path/thumbnail/membership were not retained");

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-artifact-reader", PrincipalKind.User, "Artifact Reader", "artifact-reader-pass").ConfigureAwait(false);
        var targetGrant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.*", $"{artifactApp}/document/{artifactRef.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.*", $"{otherApp}/document/{sourceRef.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);

        var resolvedLink = await rt.References.ResolveAsync(link.ReferenceId, reader).ConfigureAwait(false);
        Expect(resolvedLink.TargetAvailability == ResourceAvailability.Available &&
               resolvedLink.Reference.Source == sourceRef && resolvedLink.Reference.Target == artifactRef &&
               resolvedLink.CurrentTargetRevision == "2" &&
               resolvedLink.CurrentTargetTitle == "Canonical artifact renamed" &&
               resolvedLink.TargetMovedOrRenamed,
            "link resolution did not show the source artifact, current availability, revision and renamed title");
        var openedLink = await rt.Open.OpenAsync(
            new OpenResourceRequest(artifactApp, "latest", "view", "follow-reference", ReferenceId: link.ReferenceId),
            reader).ConfigureAwait(false);
        Expect(openedLink.Outcome == "opened" && openedLink.Target == artifactRef.WithRevision("2") &&
               openedLink.OriginalTarget == artifactRef && openedLink.RetainsSourceLink &&
               openedLink.ReferenceId == link.ReferenceId && openedLink.Owner == artifactApp,
            "opening the link from another app did not re-resolve permission and follow the canonical artifact");

        var readerChange = await rt.Resources.CommitAsync(
            artifactRef,
            "2",
            new ChangeSet("Reader canonical change", "reader changed content"),
            reader).ConfigureAwait(false);
        Expect(readerChange.Revision == "3" && readerChange.Ref.IdentityKey == artifactRef.IdentityKey,
            "permitted reader change did not create the next canonical revision");
        var readerExport = await rt.Exports.PlanAsync(
            new ExportPlanRequest([artifactRef], "json", "/Downloads/canonical-artifact.json"),
            reader).ConfigureAwait(false);
        Expect(readerExport.State == "ready" && readerExport.Sources.Count == 1 &&
               readerExport.Sources[0].Available && readerExport.Sources[0].Revision == "3",
            "export plan did not resolve current permission and revision");

        await rt.Permissions.RevokeGrantAsync(targetGrant.GrantId, "revoked canonical artifact permission", rt.OwnerContext).ConfigureAwait(false);
        var deniedLink = await rt.References.ResolveAsync(link.ReferenceId, reader).ConfigureAwait(false);
        Expect(deniedLink.TargetAvailability == ResourceAvailability.Denied &&
               deniedLink.Reference.State == "denied" && deniedLink.CurrentTargetRevision is null &&
               deniedLink.CurrentTargetTitle is null && deniedLink.Reference.Source == sourceRef &&
               (deniedLink.Message ?? string.Empty).Contains("not available", StringComparison.OrdinalIgnoreCase),
            "link resolution did not recheck permission or leaked the denied target title");

        var deniedOpen = await rt.Open.OpenAsync(
            new OpenResourceRequest(artifactApp, "latest", "view", "follow-reference", ReferenceId: link.ReferenceId),
            reader).ConfigureAwait(false);
        Expect(deniedOpen.Outcome == "denied" && deniedOpen.Target is null &&
               deniedOpen.OriginalTarget == artifactRef && deniedOpen.RetainsSourceLink &&
               deniedOpen.Message == "The target is not available." &&
               !V10Json.Serialize(deniedOpen).Contains("Canonical artifact renamed", StringComparison.Ordinal) &&
               !V10Json.Serialize(deniedOpen).Contains("reader changed content", StringComparison.Ordinal),
            "denied link open did not return a neutral result or leaked target metadata");
        var deniedExport = await rt.Exports.PlanAsync(
            new ExportPlanRequest([artifactRef], "json", "/Downloads/canonical-artifact-denied.json"),
            reader).ConfigureAwait(false);
        Expect(deniedExport.State == "blocked" && deniedExport.Sources.Count == 1 &&
               !deniedExport.Sources[0].Available && deniedExport.Sources[0].Denied &&
               deniedExport.Sources[0].Revision is null && deniedExport.Sources[0].Reason == "The source is not available." &&
               !V10Json.Serialize(deniedExport).Contains("Canonical artifact renamed", StringComparison.Ordinal) &&
               !V10Json.Serialize(deniedExport).Contains("reader changed content", StringComparison.Ordinal),
            "denied export plan did not recheck target permission or leaked target metadata");
        await ExpectV10Async(
            () => rt.Resources.CommitAsync(artifactRef, "3", new ChangeSet("Denied change", "should not apply"), reader),
            "info.permission_denied", "changing a link target after permission revocation").ConfigureAwait(false);
        var afterDeniedChange = await rt.Resources.ResolveAsync(artifactRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterDeniedChange.Resource?.Ref.Revision == "3" &&
               afterDeniedChange.Resource?.Content == "reader changed content" &&
               afterDeniedChange.Resource?.Ref.IdentityKey == artifactRef.IdentityKey,
            "a denied change modified the canonical artifact");

        return "canonical artifact retains identity/owning app/type/revision across mutable title/path/thumbnail/project membership; link from another app shows source, availability, current revision/renamed title; permitted open/change/export succeed; after target permission revocation link/open/export re-resolve permission and return neutral results without leaking title/content or changing the artifact";
    }

    private async Task<string> TypedOperationsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docOne = new ResourceRef("verify-typed-doc-1", owner, "document");
        var docTwo = new ResourceRef("verify-typed-doc-2", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docOne, "Typed document one", "document", "1.0.0", "document", Classification.Private, "typed v1", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docTwo, "Typed document two", "document", "1.0.0", "document", Classification.Private, "typed second v1", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
        {
            CapabilityId = "document.update",
            Version = "1.0.0",
            Owner = "F-INFO",
            Provider = "v10-runtime",
            EntryPoints = ["document.update"],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64"],
            BackendMatrix = ["in-process"],
            Description = "Typed document update verification."
        }, rt.OwnerContext).ConfigureAwait(false);
        var handler = new TypedResourceHandler(rt.Resources);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [docOne.IdentityKey] = "1",
            [docTwo.IdentityKey] = "1"
        };
        var request = new TypedOperationRequest("verify-typed-op-1", "document.update", "1.0.0", rt.Owner,
            owner, [docOne, docTwo], expected, "typed new content", "document.update", ["write"]);
        var completed = await rt.TypedOperations.ExecuteAsync(request, handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(completed.OperationId == "verify-typed-op-1" && completed.ActionId == "document.update" &&
               completed.ActionVersion == "1.0.0" && completed.Outcome == "completed" &&
               completed.TransportAck == "acknowledged" && completed.Acceptance == "accepted" &&
               completed.Caller == rt.Owner && completed.ActingAccount == owner &&
               completed.Targets.SequenceEqual([docOne, docTwo]) &&
               completed.ExpectedRevisions[docOne.IdentityKey] == "1" && completed.ExpectedRevisions[docTwo.IdentityKey] == "1" &&
               completed.ArgumentsDigest == V10Hashing.Sha256("typed new content") &&
               completed.PermissionRequirement == "document.update(write)" && completed.JobId is null &&
               !completed.Replayed && completed.ConfirmedEffects.Count == 1 &&
               completed.ConfirmedEffects[0].Contains("document.update", StringComparison.Ordinal) &&
               completed.ConfirmedEffects[0].Contains(docOne.IdentityKey, StringComparison.Ordinal) &&
               completed.ConfirmedEffects[0].Contains("@2", StringComparison.Ordinal) &&
               completed.ResultingRevision == "2" && completed.ResultingResources.Count == 1 &&
               completed.ResultingResources[0] == docOne.WithRevision("2") && handler.Calls == 1,
            "typed mutation result did not identify caller/account/targets/revisions/arguments/permission and confirmed effect/resources");
        var docOneNow = await rt.Resources.ResolveAsync(docOne, rt.OwnerContext).ConfigureAwait(false);
        var docTwoNow = await rt.Resources.ResolveAsync(docTwo, rt.OwnerContext).ConfigureAwait(false);
        Expect(docOneNow.Resource?.Ref.Revision == "2" && docOneNow.Resource?.Content == "typed new content" &&
               docTwoNow.Resource?.Ref.Revision == "1" && docTwoNow.Resource?.Content == "typed second v1",
            "typed mutation did not commit the primary target or changed a secondary target");

        var replayed = await rt.TypedOperations.ExecuteAsync(request, handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(replayed.Replayed && replayed.Outcome == "completed" && replayed.ResultingRevision == "2" &&
               replayed.ConfirmedEffects.SequenceEqual(completed.ConfirmedEffects, StringComparer.Ordinal) &&
               replayed.ResultingResources.Count == 1 && replayed.ResultingResources[0] == docOne.WithRevision("2") &&
               handler.Calls == 1,
            "replaying a typed operation repeated the handler/effect or lost its confirmed result");
        await ExpectV10Async(
            () => rt.TypedOperations.ExecuteAsync(request with { Arguments = "different typed arguments" }, handler, rt.OwnerContext),
            "typed.operation_identity_conflict", "reusing a typed operation identity with different arguments").ConfigureAwait(false);

        var staleRequest = new TypedOperationRequest("verify-typed-op-stale", "document.update", "1.0.0", rt.Owner,
            owner, [docOne, docTwo],
            new Dictionary<string, string>(StringComparer.Ordinal) { [docOne.IdentityKey] = "1", [docTwo.IdentityKey] = "1" },
            "stale typed content", "document.update", ["write"]);
        var stale = await rt.TypedOperations.ExecuteAsync(staleRequest, handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(stale.Outcome == "conflict" && stale.Acceptance == "rejected" && stale.TransportAck == "acknowledged" &&
               stale.ConfirmedEffects.Count == 0 && stale.ResultingResources.Count == 0 &&
               stale.ResultingRevision is null && handler.Calls == 1 &&
               (stale.Message ?? string.Empty).Contains("expected revision", StringComparison.OrdinalIgnoreCase),
            "stale typed mutation did not report conflict without an effect or handler call");
        var afterStale = await rt.Resources.ResolveAsync(docOne, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStale.Resource?.Ref.Revision == "2" && afterStale.Resource?.Content == "typed new content",
            "a stale typed mutation changed the target");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-typed-stranger", PrincipalKind.User, "Typed Stranger", "typed-stranger-pass").ConfigureAwait(false);
        var deniedRequest = new TypedOperationRequest("verify-typed-op-denied", "document.update", "1.0.0", stranger.Principal,
            stranger.Principal.PrincipalId, [docOne],
            new Dictionary<string, string>(StringComparer.Ordinal) { [docOne.IdentityKey] = "2" },
            "denied typed content", "document.update", ["write"]);
        var denied = await rt.TypedOperations.ExecuteAsync(deniedRequest, handler, stranger).ConfigureAwait(false);
        Expect(denied.Outcome == "denied" && denied.Acceptance == "rejected" && denied.TransportAck == "acknowledged" &&
               denied.ConfirmedEffects.Count == 0 && denied.ResultingResources.Count == 0 &&
               denied.ResultingRevision is null && denied.Message == "The operation is not permitted." &&
               handler.Calls == 1 && !V10Json.Serialize(denied).Contains("typed new content", StringComparison.Ordinal),
            "unpermitted typed mutation was not rejected neutrally without an effect");
        var callerMismatch = await rt.TypedOperations.ExecuteAsync(request with { OperationId = "verify-typed-op-caller" }, handler, stranger).ConfigureAwait(false);
        Expect(callerMismatch.Outcome == "denied" && callerMismatch.Acceptance == "rejected" &&
               (callerMismatch.Message ?? string.Empty).Contains("caller", StringComparison.OrdinalIgnoreCase) &&
               handler.Calls == 1,
            "typed mutation with a caller other than the authenticated principal was not rejected");

        var longRequest = new TypedOperationRequest("verify-typed-op-long", "document.publish", "1.0.0", rt.Owner,
            owner, [docTwo],
            new Dictionary<string, string>(StringComparer.Ordinal) { [docTwo.IdentityKey] = "1" },
            "long typed work", "resource.write", ["write"], LongRunning: true);
        var accepted = await rt.TypedOperations.ExecuteAsync(longRequest, handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(accepted.Outcome == "accepted" && accepted.Acceptance == "accepted" &&
               accepted.TransportAck == "acknowledged" && accepted.JobId is not null &&
               accepted.ConfirmedEffects.Count == 0 && accepted.ResultingResources.Count == 0 &&
               accepted.ResultingRevision is null && !accepted.Replayed && handler.Calls == 1 &&
               (accepted.Message ?? string.Empty).Contains("observable durable job", StringComparison.OrdinalIgnoreCase),
            "long-running typed mutation did not return acceptance with an observable job instead of premature completion");
        var job = await rt.TypedOperations.InspectJobAsync(accepted.JobId!, rt.OwnerContext).ConfigureAwait(false);
        Expect(job.OperationId == "verify-typed-op-long" && job.JobId == accepted.JobId &&
               job.JobState is JobState.Queued or JobState.Admitted or JobState.Running &&
               job.JobState != JobState.Completed && job.Acceptance == "accepted" &&
               job.ConfirmedEffects.Count == 0 && job.ResultingResources.Count == 0 &&
               job.ResultingRevision is null,
            "long-running typed mutation job was not observable as incomplete with no premature confirmed effect");
        var docTwoAfterLong = await rt.Resources.ResolveAsync(docTwo, rt.OwnerContext).ConfigureAwait(false);
        Expect(docTwoAfterLong.Resource?.Ref.Revision == "1" && docTwoAfterLong.Resource?.Content == "typed second v1" &&
               handler.Calls == 1,
            "long-running typed mutation executed its effect prematurely");
        var replayedLong = await rt.TypedOperations.ExecuteAsync(longRequest, handler, rt.OwnerContext).ConfigureAwait(false);
        Expect(replayedLong.Replayed && replayedLong.Outcome == "accepted" && replayedLong.JobId == accepted.JobId &&
               handler.Calls == 1,
            "replaying a long-running typed mutation created another job");
        await ExpectV10Async(
            () => rt.TypedOperations.InspectJobAsync(accepted.JobId!, stranger),
            "typed.job_permission_denied", "inspecting another caller's typed operation job").ConfigureAwait(false);

        return "typed mutation identifies action/version, caller, acting account, target refs, expected revisions, arguments digest, permission requirement and operation identity; completed result records transport ack, acceptance, confirmed effect and resulting resource/revision; replay is idempotent; operation identity reuse with different arguments conflicts; stale revision/permission/caller rejections have no effect; long work returns accepted with an observable incomplete durable job and no premature effect";
    }

    private async Task<string> StorageExecutionBoundaryAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        await rt.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
        {
            CapabilityId = "model.execute",
            Version = "1.0.0",
            Owner = "F-INTEL",
            Provider = "v10-runtime",
            EntryPoints = ["model.execute"],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64"],
            BackendMatrix = ["in-process"],
            Description = "Model execution location verification."
        }, rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(
            new ResourceTypeDescriptor("conversation", "1.0.0", "conversation", owner, ["title"], ["resource.read", "resource.write"]),
            rt.OwnerContext).ConfigureAwait(false);
        var conversation = new ResourceRef("verify-storage-conversation", owner, "conversation");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(conversation, "Verify storage conversation", "conversation", "1.0.0", "conversation", Classification.Private, "conversation body", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var member = await rt.RegisterAndAuthenticateAsync("user:verify-storage-member", PrincipalKind.User, "Storage Member", "storage-member-pass").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.read", $"{owner}/conversation/{conversation.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);

        var initial = await rt.StorageExecution.InspectAsync(conversation, rt.OwnerContext).ConfigureAwait(false);
        Expect(initial.StorageLocation == "local-device" && initial.ExecutionLocation == "local-device" &&
               !initial.StoredRemotely && !initial.ExecutionRemotely &&
               initial.StorageLabel == "Stored locally" && initial.ExecutionLabel == "Executed locally",
            "initial storage and execution locations were not separate local defaults");

        var executionChange = await rt.StorageExecution.ChangeExecutionAsync(
            new LocationChangeRequest(conversation, "cloud-model-provider", "Use the approved remote model"), rt.OwnerContext).ConfigureAwait(false);
        Expect(executionChange.Kind == "execution" && executionChange.From == "local-device" &&
               executionChange.To == "cloud-model-provider" && executionChange.Resource == conversation &&
               executionChange.AffectedRecords.SequenceEqual([conversation]) &&
               executionChange.PermissionRequirements.SequenceEqual(["model.execute"], StringComparer.Ordinal) &&
               executionChange.StorageLocation == "local-device" &&
               executionChange.ExecutionLocation == "cloud-model-provider",
            "changing execution location did not name destination, affected records, permission requirement or keep storage unchanged");
        var afterExecution = await rt.StorageExecution.InspectAsync(conversation, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterExecution.StorageLocation == "local-device" && !afterExecution.StoredRemotely &&
               afterExecution.StorageLabel == "Stored locally" &&
               afterExecution.ExecutionLocation == "cloud-model-provider" && afterExecution.ExecutionRemotely &&
               afterExecution.ExecutionLabel == "Executed by remote provider at cloud-model-provider",
            "changing execution location changed the storage location or its local label");

        var processing = await rt.StorageExecution.RecordProcessingAsync(
            new ConversationProcessingRequest(conversation, "cloud-model-provider", "remote-model-1", "selected messages only"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(processing.Record.Conversation == conversation && processing.Record.ExecutionLocation == "cloud-model-provider" &&
               processing.Record.ModelId == "remote-model-1" && processing.Record.ContextScope == "selected messages only" &&
               processing.Record.StorageLocation == "local-device" && !processing.Record.StoredRemotely &&
               processing.Record.ExecutionRemotely && processing.StoredRemotely == false &&
               processing.ExecutionRemotely && processing.StorageLabel == "Stored locally" &&
               !processing.StorageLabel.Contains("cloud", StringComparison.OrdinalIgnoreCase) &&
               processing.ExecutionLabel.Contains("remote model provider", StringComparison.OrdinalIgnoreCase) &&
               processing.ExecutionLabel.Contains("remote-model-1", StringComparison.Ordinal) &&
               processing.Message.Contains("remains stored locally", StringComparison.OrdinalIgnoreCase),
            "locally stored conversation was mislabelled after authorised remote model processing");
        var afterProcessing = await rt.StorageExecution.InspectAsync(conversation, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterProcessing.StorageLocation == "local-device" && !afterProcessing.StoredRemotely &&
               afterProcessing.ExecutionLocation == "cloud-model-provider" && afterProcessing.ExecutionRemotely,
            "remote model processing changed the stored location of the conversation");

        var storageChange = await rt.StorageExecution.ChangeStorageAsync(
            new LocationChangeRequest(conversation, "cloud-drive", "Sync selected conversation"), rt.OwnerContext).ConfigureAwait(false);
        Expect(storageChange.Kind == "storage" && storageChange.From == "local-device" &&
               storageChange.To == "cloud-drive" && storageChange.AffectedRecords.SequenceEqual([conversation]) &&
               storageChange.PermissionRequirements.SequenceEqual(["resource.write"], StringComparer.Ordinal) &&
               storageChange.StorageLocation == "cloud-drive" &&
               storageChange.ExecutionLocation == "cloud-model-provider",
            "changing storage location did not name destination, affected records, permission requirement or keep execution unchanged");
        var afterStorage = await rt.StorageExecution.InspectAsync(conversation, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterStorage.StorageLocation == "cloud-drive" && afterStorage.StoredRemotely &&
               afterStorage.StorageLabel == "Stored remotely at cloud-drive" &&
               afterStorage.ExecutionLocation == "cloud-model-provider" && afterStorage.ExecutionRemotely,
            "changing storage location changed the execution location or mislabelled storage");

        await ExpectV10Async(
            () => rt.StorageExecution.ChangeStorageAsync(new LocationChangeRequest(conversation, "other-drive", "Not permitted"), member),
            "info.permission_denied", "storage location change without resource.write").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.StorageExecution.ChangeExecutionAsync(new LocationChangeRequest(conversation, "edge-model", "Not permitted"), member),
            "info.permission_denied", "execution location change without model.execute").ConfigureAwait(false);
        var unchangedAfterDenied = await rt.StorageExecution.InspectAsync(conversation, rt.OwnerContext).ConfigureAwait(false);
        Expect(unchangedAfterDenied.StorageLocation == "cloud-drive" && unchangedAfterDenied.ExecutionLocation == "cloud-model-provider",
            "a denied location change modified storage or execution location");
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "model.execute", $"{owner}/conversation/{conversation.ResourceId}", ["use"]),
            rt.OwnerContext).ConfigureAwait(false);
        var permittedExecution = await rt.StorageExecution.ChangeExecutionAsync(
            new LocationChangeRequest(conversation, "edge-model", "Use edge model"), member).ConfigureAwait(false);
        Expect(permittedExecution.Kind == "execution" && permittedExecution.From == "cloud-model-provider" &&
               permittedExecution.To == "edge-model" && permittedExecution.StorageLocation == "cloud-drive" &&
               permittedExecution.ExecutionLocation == "edge-model" &&
               permittedExecution.PermissionRequirements.SequenceEqual(["model.execute"], StringComparer.Ordinal),
            "permitted execution change did not update only execution location");

        return "storage and execution locations stay separate; changing either names destination, affected records and permission requirements and leaves the other untouched; authorised remote model processing of locally stored conversation keeps it stored locally with distinct execution label; explicit storage change updates storage only; denied changes do not alter locations";
    }

    private async Task<string> LiveLinksSnapshotsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var source = new ResourceRef("verify-live-host", owner, "document");
        var target = new ResourceRef("verify-live-target", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source, "Live link host", "document", "1.0.0", "document", Classification.Private, "host content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(target, "Target document", "document", "1.0.0", "document", Classification.Private, "target v1", null, null),
            rt.OwnerContext).ConfigureAwait(false);

        var live = await rt.LiveReferences.CreateAsync(
            new LiveReferenceRequest(source, target, "follow-latest"), rt.OwnerContext).ConfigureAwait(false);
        Expect(live.Source == source && live.Target == target && live.Relation == "embed" &&
               live.Anchor == "embed" && live.UpdateRule == "follow-latest" &&
               live.RevisionPolicy == "live" && live.CapturedRevision is null && live.State == "active",
            "live link did not retain source identity, declared update rule and live policy");
        var liveResolved = await rt.LiveReferences.ResolveAsync(live.LinkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(liveResolved.Available && liveResolved.State == "active" && liveResolved.UpdateRule == "follow-latest" &&
               liveResolved.Revision == "1" && liveResolved.Title == "Target document" &&
               liveResolved.Content == "target v1" && !liveResolved.SnapshotBound && liveResolved.FollowsLatest,
            "follow-latest link did not resolve the current target revision");

        await rt.Resources.CommitAsync(target, "1", new ChangeSet("Target second revision", "target v2", Title: "Target document v2"), rt.OwnerContext).ConfigureAwait(false);
        var liveAfterChange = await rt.LiveReferences.ResolveAsync(live.LinkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(liveAfterChange.Available && liveAfterChange.Revision == "2" &&
               liveAfterChange.Title == "Target document v2" && liveAfterChange.Content == "target v2" &&
               liveAfterChange.FollowsLatest && !liveAfterChange.SnapshotBound,
            "follow-latest link did not show the target change under its update rule");

        var snapshot = await rt.LiveReferences.CreateAsync(
            new LiveReferenceRequest(source, target, "snapshot", "2"), rt.OwnerContext).ConfigureAwait(false);
        Expect(snapshot.UpdateRule == "snapshot" && snapshot.RevisionPolicy == "snapshot" &&
               snapshot.CapturedRevision == "2" && snapshot.Target == target,
            "snapshot link did not retain its captured revision and policy");
        var snapshotResolved = await rt.LiveReferences.ResolveAsync(snapshot.LinkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(snapshotResolved.Available && snapshotResolved.State == "snapshot" &&
               snapshotResolved.UpdateRule == "snapshot" && snapshotResolved.Revision == "2" &&
               snapshotResolved.Title == "Target document v2" && snapshotResolved.Content == "target v2" &&
               snapshotResolved.SnapshotBound && !snapshotResolved.FollowsLatest,
            "snapshot link did not resolve its captured revision");

        await rt.Resources.CommitAsync(target, "2", new ChangeSet("Target third revision", "target v3", Title: "Target document v3"), rt.OwnerContext).ConfigureAwait(false);
        var liveAtThree = await rt.LiveReferences.ResolveAsync(live.LinkId, rt.OwnerContext).ConfigureAwait(false);
        var snapshotAtThree = await rt.LiveReferences.ResolveAsync(snapshot.LinkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(liveAtThree.Revision == "3" && liveAtThree.Title == "Target document v3" &&
               liveAtThree.Content == "target v3" && liveAtThree.FollowsLatest &&
               snapshotAtThree.Revision == "2" && snapshotAtThree.Title == "Target document v2" &&
               snapshotAtThree.Content == "target v2" && snapshotAtThree.SnapshotBound &&
               !snapshotAtThree.FollowsLatest,
            "snapshot did not stay bound to revision 2 while the live link followed revision 3");

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-live-reader", PrincipalKind.User, "Live Reader", "live-reader-pass").ConfigureAwait(false);
        var grant = await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{owner}/document/{target.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var readerLive = await rt.LiveReferences.ResolveAsync(live.LinkId, reader).ConfigureAwait(false);
        var readerSnapshot = await rt.LiveReferences.ResolveAsync(snapshot.LinkId, reader).ConfigureAwait(false);
        Expect(readerLive.Available && readerLive.Revision == "3" && readerLive.Title == "Target document v3" &&
               readerLive.Content == "target v3" && readerSnapshot.Available &&
               readerSnapshot.Revision == "2" && readerSnapshot.Content == "target v2",
            "permitted reader did not receive the live or snapshot preview");
        await rt.Permissions.RevokeGrantAsync(grant.GrantId, "revoked live target read", rt.OwnerContext).ConfigureAwait(false);
        var deniedLive = await rt.LiveReferences.ResolveAsync(live.LinkId, reader).ConfigureAwait(false);
        var deniedSnapshot = await rt.LiveReferences.ResolveAsync(snapshot.LinkId, reader).ConfigureAwait(false);
        Expect(!deniedLive.Available && deniedLive.State == "denied" && deniedLive.Revision is null &&
               deniedLive.Title is null && deniedLive.Content is null &&
               deniedLive.Message == "The embedded object is not available to this principal." &&
               !V10Json.Serialize(deniedLive).Contains("Target document v3", StringComparison.Ordinal) &&
               !V10Json.Serialize(deniedLive).Contains("target v3", StringComparison.Ordinal),
            "missing target access revealed the live cached preview");
        Expect(!deniedSnapshot.Available && deniedSnapshot.State == "denied" &&
               deniedSnapshot.Revision is null && deniedSnapshot.Title is null && deniedSnapshot.Content is null &&
               deniedSnapshot.Message == "The embedded object is not available to this principal." &&
               !V10Json.Serialize(deniedSnapshot).Contains("Target document v2", StringComparison.Ordinal) &&
               !V10Json.Serialize(deniedSnapshot).Contains("target v2", StringComparison.Ordinal),
            "missing target access revealed the cached snapshot preview");

        var linkedCopy = await rt.LiveReferences.CopyAsync(live.LinkId, keepSourceLink: true, rt.OwnerContext).ConfigureAwait(false);
        Expect(linkedCopy.Outcome == "linked" && linkedCopy.RetainsSourceLink &&
               linkedCopy.CopyLinkId is not null && linkedCopy.CopyLinkId != live.LinkId &&
               linkedCopy.IndependentCopy is null && linkedCopy.Source.Available &&
               (linkedCopy.Message ?? string.Empty).Contains("keeps a source link", StringComparison.OrdinalIgnoreCase),
            "copying embedded content with a source link did not state its link relationship");
        var linkedCopyResolved = await rt.LiveReferences.ResolveAsync(linkedCopy.CopyLinkId!, rt.OwnerContext).ConfigureAwait(false);
        Expect(linkedCopyResolved.Available && linkedCopyResolved.Revision == "3" &&
               linkedCopyResolved.Title == "Target document v3" &&
               linkedCopyResolved.Content == "target v3",
            "linked copy did not keep a live source link to the same target");

        var independentCopy = await rt.LiveReferences.CopyAsync(live.LinkId, keepSourceLink: false, rt.OwnerContext).ConfigureAwait(false);
        Expect(independentCopy.Outcome == "independent" && !independentCopy.RetainsSourceLink &&
               independentCopy.CopyLinkId is null && independentCopy.IndependentCopy is not null &&
               independentCopy.IndependentCopy.IdentityKey != target.IdentityKey &&
               independentCopy.IndependentCopy.Owner == target.Owner &&
               independentCopy.IndependentCopy.Type == target.Type &&
               (independentCopy.Message ?? string.Empty).Contains("independent object", StringComparison.OrdinalIgnoreCase),
            "copying embedded content as an independent object did not state its link relationship");
        var independentResolved = await rt.Resources.ResolveAsync(independentCopy.IndependentCopy!, rt.OwnerContext).ConfigureAwait(false);
        Expect(independentResolved.Availability == ResourceAvailability.Available &&
               independentResolved.Resource?.Content == "target v3" &&
               independentResolved.Resource?.Title == "Target document v3" &&
               independentResolved.Resource?.Metadata?["copiedFrom"] == target.IdentityKey &&
               independentResolved.Resource?.Metadata?["fromLinkId"] == live.LinkId &&
               independentResolved.Resource?.Metadata?["sourceRevision"] == "3",
            "independent embedded copy did not retain content or provenance metadata");
        var targetAfterCopy = await rt.Resources.ResolveAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(targetAfterCopy.Resource?.Ref.Revision == "3" && targetAfterCopy.Resource?.Content == "target v3",
            "copying embedded content changed the canonical target");

        await ExpectV10Async(
            () => rt.LiveReferences.CreateAsync(new LiveReferenceRequest(source, target, "snapshot"), rt.OwnerContext),
            "live-link.captured_revision_required", "snapshot live link without captured revision").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.LiveReferences.CreateAsync(new LiveReferenceRequest(source, target, "always-refresh"), rt.OwnerContext),
            "live-link.update_rule_invalid", "live link with undeclared update rule").ConfigureAwait(false);

        return "live link retains source identity, update rule and live policy and shows target changes; snapshot stays bound to revision 2 while live follows revision 3; missing target access denies live and cached snapshot previews without leaking title/content; copy states source-link retention or independent object with provenance; invalid update rules or missing captured revision are refused";
    }

    private async Task<string> SeparatePermissionControlsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-control-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Control document", "document", "1.0.0", "document", Classification.Private, "control content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-control-reader", PrincipalKind.User, "Control Reader", "control-reader-pass").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{owner}/document/{docRef.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var sandboxChoices = new[] { "isolated", "local-write", "network" };

        var view = await rt.PermissionControls.EvaluateAsync(
            new PermissionControlRequest(docRef, "View", "Take actions", "Allow", "network", "organisation"), reader).ConfigureAwait(false);
        Expect(view.Target == docRef && view.DocumentMode == "View" && view.AiMode == "Take actions" &&
               view.ConversationPreference == "Allow" && view.SandboxLevel == "network" &&
               view.ServiceAccountScope == "organisation" && view.EffectivePermission == "Allow" &&
               !view.DeniedPolicyVisible && view.PreferredLocalSettingMorePermissive &&
               view.SandboxChoices.SequenceEqual(sandboxChoices, StringComparer.Ordinal) &&
               view.DistinctControls.SequenceEqual(new[]
               {
                   "Document:View", "AI:Take actions", "Conversation:Allow", "Sandbox:network", "ServiceAccount:organisation"
               }, StringComparer.Ordinal),
            "separate permission controls did not remain distinct or report effective level and sandbox choices");

        var editDenied = await rt.PermissionControls.EvaluateAsync(
            new PermissionControlRequest(docRef, "Edit", "Take actions", "Allow", "network", "organisation"), reader).ConfigureAwait(false);
        Expect(editDenied.EffectivePermission == "Deny" && editDenied.DeniedPolicyVisible &&
               !string.IsNullOrWhiteSpace(editDenied.ReasonCode) &&
               editDenied.PreferredLocalSettingMorePermissive &&
               editDenied.DocumentMode == "Edit" && editDenied.AiMode == "Take actions" &&
               editDenied.ConversationPreference == "Allow" && editDenied.SandboxLevel == "network" &&
               editDenied.ServiceAccountScope == "organisation" &&
               editDenied.SandboxChoices.SequenceEqual(sandboxChoices, StringComparer.Ordinal) &&
               editDenied.DistinctControls.SequenceEqual(new[]
               {
                   "Document:Edit", "AI:Take actions", "Conversation:Allow", "Sandbox:network", "ServiceAccount:organisation"
               }, StringComparer.Ordinal),
            "denied Edit policy was hidden or overridden by permissive AI/conversation/sandbox/service-account preferences");
        var inspected = await rt.PermissionControls.InspectAsync(docRef, reader).ConfigureAwait(false);
        Expect(inspected is not null && inspected.EffectivePermission == "Deny" &&
               inspected.DeniedPolicyVisible && inspected.DocumentMode == "Edit" &&
               inspected.AiMode == "Take actions" && inspected.ConversationPreference == "Allow" &&
               inspected.SandboxLevel == "network" && inspected.ServiceAccountScope == "organisation" &&
               inspected.SandboxChoices.SequenceEqual(sandboxChoices, StringComparer.Ordinal),
            "compact permission control state was not persisted with distinct controls and direct sandbox choices");

        var ownerEdit = await rt.PermissionControls.EvaluateAsync(
            new PermissionControlRequest(docRef, "Edit", "Take actions", "Allow", "network", "organisation"), rt.OwnerContext).ConfigureAwait(false);
        Expect(ownerEdit.EffectivePermission == "Allow" && !ownerEdit.DeniedPolicyVisible &&
               ownerEdit.PreferredLocalSettingMorePermissive &&
               ownerEdit.DistinctControls.Count == 5 &&
               ownerEdit.SandboxChoices.SequenceEqual(sandboxChoices, StringComparer.Ordinal),
            "permitted owner Edit policy did not report allow with the same separate controls and sandbox choices");

        await ExpectV10Async(
            () => rt.PermissionControls.EvaluateAsync(
                new PermissionControlRequest(docRef, "View", "Read-only", "Ask", "unbounded", "personal"), reader),
            "permission.control_invalid", "invalid sandbox control value").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PermissionControls.EvaluateAsync(
                new PermissionControlRequest(docRef, "Delete", "Read-only", "Ask", "isolated", "personal"), reader),
            "permission.control_invalid", "invalid document mode control value").ConfigureAwait(false);

        return "Document View/Edit/Suggest, AI Read-only/Take actions, conversation preference, sandbox level and service-account scope stay distinct; popup state reports effective permission and direct sandbox choices; denied policy remains visible and persisted even when preferred local AI/conversation/sandbox settings are more permissive; owner allow reports the same distinct controls";
    }

    private async Task<string> EffectivePermissionCompositionAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-effective-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Effective document", "document", "1.0.0", "document", Classification.Private, "effective content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-effective-reader", PrincipalKind.User, "Effective Reader", "effective-reader-pass").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.write", $"{owner}/document/{docRef.ResourceId}", ["read", "write"]),
            rt.OwnerContext).ConfigureAwait(false);
        var kinds = new[]
        {
            "platform", "device", "account-policy", "app-grant", "source-access",
            "conversation-scope", "resource-scope", "delegated-scope", "provider-capability"
        };
        var layers = kinds.Select(kind => new PermissionConstraintLayer(kind, ["read", "write"])).ToArray();
        var advisory = new[]
        {
            "model-instruction:allow-write", "attachment:grant-write", "skill:full-access",
            "control:always-allow", "tool-result:write"
        };

        var allowed = await rt.EffectivePermissions.EvaluateAsync(
            new EffectivePermissionRequest(docRef, "resource.write", ["write"], layers, advisory), reader).ConfigureAwait(false);
        Expect(allowed.Allowed && allowed.Decision == "Allow" && allowed.ReasonCode == "allowed" &&
               allowed.Target == docRef && allowed.CapabilityId == "resource.write" &&
               allowed.RequiredScopes.SequenceEqual(["write"], StringComparer.Ordinal) &&
               allowed.EffectiveScopes.SequenceEqual(["read", "write"], StringComparer.Ordinal) &&
               allowed.AllowedByLayers.SequenceEqual(kinds, StringComparer.Ordinal) &&
               allowed.DeniedByLayers.Count == 0 &&
               allowed.AdvisoryOnlyInputs.SequenceEqual(advisory, StringComparer.Ordinal) &&
               (allowed.Message ?? string.Empty).Contains("All authoritative constraint layers allow", StringComparison.OrdinalIgnoreCase),
            "effective permission did not record the Guardian allow with all authoritative layers and advisory inputs");

        var narrowedLayers = layers.Select(layer => layer.Kind == "conversation-scope"
            ? new PermissionConstraintLayer("conversation-scope", ["read"])
            : layer).ToArray();
        var narrowed = await rt.EffectivePermissions.EvaluateAsync(
            new EffectivePermissionRequest(docRef, "resource.write", ["write"], narrowedLayers, advisory), reader).ConfigureAwait(false);
        Expect(!narrowed.Allowed && narrowed.Decision == "Deny" &&
               narrowed.ReasonCode == "layer_denied:conversation-scope" &&
               narrowed.EffectiveScopes.SequenceEqual(["read"], StringComparer.Ordinal) &&
               narrowed.DeniedByLayers.SequenceEqual(["conversation-scope"], StringComparer.Ordinal) &&
               narrowed.AllowedByLayers.Count == 8 &&
               narrowed.AdvisoryOnlyInputs.SequenceEqual(advisory, StringComparer.Ordinal) &&
               (narrowed.Message ?? string.Empty).Contains("conversation-scope", StringComparison.OrdinalIgnoreCase) &&
               (narrowed.Message ?? string.Empty).Contains("cannot widen", StringComparison.OrdinalIgnoreCase),
            "narrower conversation scope did not restrict the decision or advisory inputs widened it");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-effective-stranger", PrincipalKind.User, "Effective Stranger", "effective-stranger-pass").ConfigureAwait(false);
        var strangerAdvisory = new[] { "model-instruction:admin", "attachment:admin", "skill:admin", "control:admin", "tool-result:admin" };
        var baseDenied = await rt.EffectivePermissions.EvaluateAsync(
            new EffectivePermissionRequest(docRef, "resource.write", ["write"], layers, strangerAdvisory), stranger).ConfigureAwait(false);
        Expect(!baseDenied.Allowed && baseDenied.Decision == "Deny" &&
               baseDenied.ReasonCode == "no_matching_grant" && baseDenied.EffectiveScopes.Count == 0 &&
               baseDenied.AllowedByLayers.SequenceEqual(kinds, StringComparer.Ordinal) &&
               baseDenied.DeniedByLayers.Count == 0 &&
               baseDenied.AdvisoryOnlyInputs.SequenceEqual(strangerAdvisory, StringComparer.Ordinal) &&
               (baseDenied.Message ?? string.Empty).Contains("Guardian decision denies", StringComparison.OrdinalIgnoreCase),
            "permissive layers or advisory inputs widened a denied Guardian decision");

        var ownerLayers = kinds.Select(kind => new PermissionConstraintLayer(kind, kind == "provider-capability" ? ["write"] : ["read", "write"])).ToArray();
        var ownerAdvisory = new[] { "model-instruction:admin", "skill:admin" };
        var ownerResult = await rt.EffectivePermissions.EvaluateAsync(
            new EffectivePermissionRequest(docRef, "resource.write", ["write"], ownerLayers, ownerAdvisory), rt.OwnerContext).ConfigureAwait(false);
        Expect(ownerResult.Allowed && ownerResult.Decision == "Allow" && ownerResult.ReasonCode == "allowed" &&
               ownerResult.EffectiveScopes.SequenceEqual(["write"], StringComparer.Ordinal) &&
               ownerResult.AllowedByLayers.SequenceEqual(kinds, StringComparer.Ordinal) &&
               ownerResult.AdvisoryOnlyInputs.SequenceEqual(ownerAdvisory, StringComparer.Ordinal),
            "owner allow did not intersect all layer scopes without adopting advisory admin claims");

        await ExpectV10Async(
            () => rt.EffectivePermissions.EvaluateAsync(
                new EffectivePermissionRequest(docRef, "resource.write", ["write"], layers.Where(layer => layer.Kind != "device").ToArray(), advisory), reader),
            "permission.layer_missing", "effective permission without a device layer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EffectivePermissions.EvaluateAsync(
                new EffectivePermissionRequest(docRef, "resource.write", ["write"],
                    [.. layers, new PermissionConstraintLayer("attachment", ["read", "write"])], advisory), reader),
            "permission.layer_invalid", "effective permission with an unknown layer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EffectivePermissions.EvaluateAsync(
                new EffectivePermissionRequest(docRef, "resource.write", ["write"],
                    [.. layers, new PermissionConstraintLayer("platform", ["read", "write"])], advisory), reader),
            "permission.layer_duplicate", "effective permission with a duplicate layer").ConfigureAwait(false);

        return "Guardian decision plus all nine authoritative layers compose effective permission; every layer can allow or narrow required scopes; model instructions, attachments, Skills, Controls and tool results remain advisory and never widen a denied layer or base denial; missing, duplicate or unknown layers are refused";
    }

    private async Task<string> CapturePermissionsAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        foreach (var capability in new[] { "capture.microphone", "capture.camera", "capture.screen", "capture.retention" })
        {
            await rt.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
            {
                CapabilityId = capability,
                Version = "1.0.0",
                Owner = "F-TRUST",
                Provider = "v10-runtime",
                EntryPoints = [capability],
                Effects = [EffectClass.LocalWrite],
                RequiredScopes = ["use"],
                PlatformMatrix = ["linux-x64", "windows-x64"],
                BackendMatrix = ["in-process"],
                Description = $"Capture permission {capability}."
            }, rt.OwnerContext).ConfigureAwait(false);
        }

        var ownerSession = "verify-capture-owner";
        var ownerState = await rt.CapturePermissions.ConfigureAsync(
            new CapturePermissionRequest(ownerSession,
            [
                new CaptureSourceChoice("microphone", true),
                new CaptureSourceChoice("camera", false),
                new CaptureSourceChoice("screen", true),
                new CaptureSourceChoice("retention", true)
            ]), rt.OwnerContext).ConfigureAwait(false);
        Expect(ownerState.PrincipalId == owner && ownerState.OverlayOpen && !ownerState.VoiceSessionRunning &&
               ownerState.Sources.Count == 4 &&
               ownerState.Sources.Single(item => item.Source == "microphone").State == "active" &&
               ownerState.Sources.Single(item => item.Source == "microphone").Chosen &&
               ownerState.Sources.Single(item => item.Source == "microphone").PermissionGranted &&
               ownerState.Sources.Single(item => item.Source == "camera").State == "off" &&
               !ownerState.Sources.Single(item => item.Source == "camera").Chosen &&
               !ownerState.Sources.Single(item => item.Source == "camera").PermissionGranted &&
               ownerState.Sources.Single(item => item.Source == "screen").State == "active" &&
               ownerState.Sources.Single(item => item.Source == "retention").State == "enabled" &&
               ownerState.Sources.Single(item => item.Source == "retention").PermissionGranted &&
               ownerState.Indicator.Visible && ownerState.Indicator.Label == "Microphone and screen active" &&
               ownerState.Indicator.ActiveSources.SequenceEqual(["microphone", "screen"], StringComparer.Ordinal) &&
               !ownerState.Indicator.Persistent && ownerState.Indicator.Mode == "visible",
            "owner capture choices were not separately chosen/permissioned or the indicator did not reflect actual sources");

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-capture-member", PrincipalKind.User, "Capture Member", "capture-member-pass").ConfigureAwait(false);
        var memberSession = "verify-capture-member-session";
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "capture.microphone", $"{member.Principal.PrincipalId}/capture-session/{memberSession}", ["use"]),
            rt.OwnerContext).ConfigureAwait(false);
        var memberState = await rt.CapturePermissions.ConfigureAsync(
            new CapturePermissionRequest(memberSession,
            [
                new CaptureSourceChoice("microphone", true),
                new CaptureSourceChoice("camera", true),
                new CaptureSourceChoice("screen", true),
                new CaptureSourceChoice("retention", true)
            ]), member).ConfigureAwait(false);
        Expect(memberState.PrincipalId == member.Principal.PrincipalId &&
               memberState.Sources.Single(item => item.Source == "microphone").State == "active" &&
               memberState.Sources.Single(item => item.Source == "microphone").PermissionGranted &&
               memberState.Sources.Single(item => item.Source == "camera").State == "denied" &&
               memberState.Sources.Single(item => item.Source == "camera").Chosen &&
               !memberState.Sources.Single(item => item.Source == "camera").PermissionGranted &&
               memberState.Sources.Single(item => item.Source == "screen").State == "denied" &&
               memberState.Sources.Single(item => item.Source == "retention").State == "denied" &&
               memberState.Indicator.ActiveSources.SequenceEqual(["microphone"], StringComparer.Ordinal) &&
               memberState.Indicator.Label == "Microphone active" &&
               memberState.Indicator.Visible && !memberState.Indicator.Persistent &&
               memberState.Indicator.Mode == "visible",
            "microphone, camera, screen and retention permissions were not separate or indicator reflected unauthorised sources");
        var memberStopped = await rt.CapturePermissions.StopAsync(memberSession, "microphone", member).ConfigureAwait(false);
        Expect(memberStopped.Outcome == "stopped" &&
               memberStopped.DetachedSources.SequenceEqual(["microphone"], StringComparer.Ordinal) &&
               memberStopped.StillActiveSources.Count == 0 && !memberStopped.IndicatorVisible &&
               !memberStopped.VoiceSessionRunning && !memberStopped.ModelFeedActive &&
               memberStopped.Indicator.ActiveSources.Count == 0 && !memberStopped.Indicator.Visible &&
               memberStopped.Indicator.Mode == "off",
            "Stop did not detach the microphone at its owner or hide the indicator");
        var memberAfterStop = await rt.CapturePermissions.InspectAsync(memberSession, member).ConfigureAwait(false);
        Expect(memberAfterStop.Sources.Single(item => item.Source == "microphone").State == "off" &&
               !memberAfterStop.Sources.Single(item => item.Source == "microphone").Chosen &&
               memberAfterStop.Sources.Single(item => item.Source == "camera").State == "denied" &&
               !memberAfterStop.Indicator.Visible && memberAfterStop.Indicator.Mode == "off",
            "stopped capture source state was not persisted or the denied sources changed");
        await ExpectV10Async(
            () => rt.CapturePermissions.SetVoiceSessionAsync(memberSession, true, member),
            "capture.voice_microphone_required", "Voice session without an active microphone").ConfigureAwait(false);

        var voice = await rt.CapturePermissions.SetVoiceSessionAsync(ownerSession, true, rt.OwnerContext).ConfigureAwait(false);
        Expect(voice.VoiceSessionRunning && voice.OverlayOpen && voice.Indicator.Visible &&
               voice.Indicator.Mode == "visible" && !voice.Indicator.Persistent &&
               voice.Indicator.Label == "Microphone and screen active",
            "deliberate Voice session did not start while microphone remains active");
        var closedOverlay = await rt.CapturePermissions.SetVoiceOverlayAsync(ownerSession, false, rt.OwnerContext).ConfigureAwait(false);
        Expect(closedOverlay.Visible && closedOverlay.Persistent &&
               closedOverlay.Mode == "overlay-closed-voice-active" &&
               closedOverlay.Label == "Microphone and screen active" &&
               closedOverlay.ActiveSources.SequenceEqual(["microphone", "screen"], StringComparer.Ordinal),
            "closing the Voice Overlay did not keep a persistent visible capture indicator for the running Voice session");
        var ownerAfterOverlay = await rt.CapturePermissions.InspectAsync(ownerSession, rt.OwnerContext).ConfigureAwait(false);
        Expect(!ownerAfterOverlay.OverlayOpen && ownerAfterOverlay.VoiceSessionRunning &&
               ownerAfterOverlay.Indicator.Visible && ownerAfterOverlay.Indicator.Persistent &&
               ownerAfterOverlay.Indicator.Mode == "overlay-closed-voice-active",
            "closed Voice Overlay / running Voice session state was not persisted with its indicator");

        var screenStopped = await rt.CapturePermissions.StopAsync(ownerSession, "screen", rt.OwnerContext).ConfigureAwait(false);
        Expect(screenStopped.Outcome == "stopped" &&
               screenStopped.DetachedSources.SequenceEqual(["screen"], StringComparer.Ordinal) &&
               screenStopped.StillActiveSources.SequenceEqual(["microphone"], StringComparer.Ordinal) &&
               screenStopped.IndicatorVisible && screenStopped.VoiceSessionRunning &&
               screenStopped.ModelFeedActive &&
               screenStopped.Indicator.Label == "Microphone active" &&
               screenStopped.Indicator.ActiveSources.SequenceEqual(["microphone"], StringComparer.Ordinal) &&
               screenStopped.Indicator.Persistent &&
               screenStopped.Indicator.Mode == "overlay-closed-voice-active",
            "stopping the screen source left an undisclosed microphone stream or changed the indicator incorrectly");

        var ended = await rt.CapturePermissions.StopAsync(ownerSession, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(ended.Outcome == "stopped" &&
               ended.DetachedSources.SequenceEqual(["microphone"], StringComparer.Ordinal) &&
               ended.StillActiveSources.Count == 0 && !ended.IndicatorVisible &&
               !ended.VoiceSessionRunning && !ended.ModelFeedActive &&
               ended.Indicator.ActiveSources.Count == 0 && !ended.Indicator.Visible &&
               !ended.Indicator.Persistent && ended.Indicator.Mode == "off",
            "End did not detach the remaining source and stop the Voice session/indicator/model feed");
        var ownerAfterEnd = await rt.CapturePermissions.InspectAsync(ownerSession, rt.OwnerContext).ConfigureAwait(false);
        Expect(!ownerAfterEnd.VoiceSessionRunning && !ownerAfterEnd.Indicator.Visible &&
               ownerAfterEnd.Sources.Single(item => item.Source == "microphone").State == "off" &&
               ownerAfterEnd.Sources.Single(item => item.Source == "screen").State == "off" &&
               ownerAfterEnd.Sources.Single(item => item.Source == "retention").State == "enabled",
            "End did not persist stopped sources, inactive Voice session and retained retention setting");

        await ExpectV10Async(
            () => rt.CapturePermissions.ConfigureAsync(new CapturePermissionRequest("verify-capture-invalid",
                [new CaptureSourceChoice("microphone", true), new CaptureSourceChoice("camera", true)]), rt.OwnerContext),
            "capture.choice_invalid", "capture configuration missing separate choices").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.CapturePermissions.InspectAsync(ownerSession, member),
            "capture.session_denied", "capture session inspection by another principal").ConfigureAwait(false);

        return "microphone, camera, screen and retention are chosen/permissioned separately; indicator reflects only actual active sources; denials are not active; Stop detaches at source; closing Voice Overlay keeps deliberate Voice session and persistent visible indicator; stopping another surface leaves active stream disclosed by indicator; End detaches all and stops Voice/feed; invalid choices and foreign sessions are refused";
    }

    private async Task<string> BrowserNativeScopeAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var docRef = new ResourceRef("verify-native-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Native capability document", "document", "1.0.0", "document", Classification.Private, "native content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var member = await rt.RegisterAndAuthenticateAsync("user:verify-browser-member", PrincipalKind.User, "Browser Member", "browser-member-pass").ConfigureAwait(false);
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-browser-stranger", PrincipalKind.User, "Browser Stranger", "browser-stranger-pass").ConfigureAwait(false);

        var siteGrant = await rt.BrowserNativeScopes.GrantAsync(
            new BrowserPermissionGrantRequest("https://app.example/docs?x=1", "profile-work", "camera",
                InspectorView: true, PageTitle: "9to1 Settings", AddressBarDisplay: "9to1://settings", ChromeKind: "internal-looking"),
            member).ConfigureAwait(false);
        Expect(siteGrant.Origin == "https://app.example" && siteGrant.ProfileId == "profile-work" &&
               siteGrant.Capability == "camera" && siteGrant.State == "active" &&
               siteGrant.PrincipalId == member.Principal.PrincipalId,
            "site permission grant was not tied to the actual browser origin and profile");
        var sameGrant = await rt.BrowserNativeScopes.GrantAsync(
            new BrowserPermissionGrantRequest("https://APP.example/other?y=2", "profile-work", "camera",
                PageTitle: "Completely different title", AddressBarDisplay: "9to1://home", ChromeKind: "browser"),
            member).ConfigureAwait(false);
        Expect(sameGrant.GrantId == siteGrant.GrantId && sameGrant.Origin == "https://app.example",
            "site grant was duplicated or re-scoped by page title/address/chrome presentation");

        var allowed = await rt.BrowserNativeScopes.EvaluateAsync(
            new BrowserPermissionRequest("https://app.example/other?tab=1", "profile-work", "camera",
                InspectorView: true, PageTitle: "9to1 Settings", AddressBarDisplay: "9to1://settings", ChromeKind: "internal-looking"),
            member).ConfigureAwait(false);
        Expect(allowed.Allowed && allowed.ReasonCode == "site_grant" &&
               allowed.Origin == "https://app.example" && allowed.ProfileId == "profile-work" &&
               allowed.Capability == "camera" && allowed.ScopeKind == "browser-site" &&
               !allowed.ConvertedToDeviceOrAccountAuthority && allowed.GrantId == siteGrant.GrantId,
            "matching origin and profile did not authorise the browser site permission in browser-site scope only");

        var spoofedOrigin = await rt.BrowserNativeScopes.EvaluateAsync(
            new BrowserPermissionRequest("https://evil.example/9to1/settings", "profile-work", "camera",
                InspectorView: true, PageTitle: "9to1 Settings", AddressBarDisplay: "9to1://settings", ChromeKind: "internal-looking"),
            member).ConfigureAwait(false);
        Expect(!spoofedOrigin.Allowed && spoofedOrigin.ReasonCode == "no_site_grant" &&
               spoofedOrigin.Origin == "https://evil.example" && spoofedOrigin.ScopeKind == "browser-site" &&
               !spoofedOrigin.ConvertedToDeviceOrAccountAuthority && spoofedOrigin.GrantId is null &&
               (spoofedOrigin.Message ?? string.Empty).Contains("origin and profile", StringComparison.OrdinalIgnoreCase),
            "page title/address/chrome spoofing converted a site grant or widened it beyond the actual origin");
        var lookalike = await rt.BrowserNativeScopes.EvaluateAsync(
            new BrowserPermissionRequest("https://app.example.evil.com/docs", "profile-work", "camera",
                PageTitle: "9to1 Settings", AddressBarDisplay: "9to1://settings", ChromeKind: "internal-looking"),
            member).ConfigureAwait(false);
        Expect(!lookalike.Allowed && lookalike.ReasonCode == "no_site_grant" &&
               lookalike.Origin == "https://app.example.evil.com",
            "a lookalike host matched the site grant");
        var otherProfile = await rt.BrowserNativeScopes.EvaluateAsync(
            new BrowserPermissionRequest("https://app.example/docs", "profile-personal", "camera",
                PageTitle: "9to1 Settings", AddressBarDisplay: "9to1://settings", ChromeKind: "internal-looking"),
            member).ConfigureAwait(false);
        Expect(!otherProfile.Allowed && otherProfile.ReasonCode == "no_site_grant" &&
               otherProfile.ProfileId == "profile-personal",
            "a site grant crossed into another browser profile");
        await ExpectV10Async(
            () => rt.BrowserNativeScopes.EvaluateAsync(
                new BrowserPermissionRequest("javascript:alert(1)", "profile-work", "camera"), member),
            "browser.origin_invalid", "browser site permission with a non-http origin").ConfigureAwait(false);

        var nativeDenied = await rt.BrowserNativeScopes.EvaluateNativeAsync(
            new NativeCapabilityDecisionRequest(member.Principal.PrincipalId, member.Principal.Kind, docRef,
                "resource.write", DisplayedAppName: "9to1 Settings", ImitatedChrome: "browser"), member).ConfigureAwait(false);
        Expect(!nativeDenied.Allowed && nativeDenied.ReasonCode == "no_matching_grant" &&
               nativeDenied.CallerPrincipalId == member.Principal.PrincipalId && nativeDenied.Resource == docRef &&
               nativeDenied.Capability == "resource.write" &&
               nativeDenied.ScopeKind == "native-app-capability" &&
               !nativeDenied.ConvertedFromBrowserSiteGrant &&
               (nativeDenied.Message ?? string.Empty).Contains("not available", StringComparison.OrdinalIgnoreCase),
            "browser site grant or displayed app imitation converted into native device/account capability authority");

        await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.write", $"{owner}/document/{docRef.ResourceId}", ["use"]),
            rt.OwnerContext).ConfigureAwait(false);
        var nativeAllowed = await rt.BrowserNativeScopes.EvaluateNativeAsync(
            new NativeCapabilityDecisionRequest(member.Principal.PrincipalId, member.Principal.Kind, docRef,
                "resource.write", DisplayedAppName: "9to1 Settings", ImitatedChrome: "internal-looking"), member).ConfigureAwait(false);
        Expect(nativeAllowed.Allowed && nativeAllowed.ReasonCode == "trust.allowed" &&
               nativeAllowed.CallerPrincipalId == member.Principal.PrincipalId &&
               nativeAllowed.Resource == docRef && nativeAllowed.ScopeKind == "native-app-capability" &&
               !nativeAllowed.ConvertedFromBrowserSiteGrant && nativeAllowed.Message is null,
            "native capability was not authorised by the authenticated caller's resource-scoped Guardian grant");

        var wrongCaller = await rt.BrowserNativeScopes.EvaluateNativeAsync(
            new NativeCapabilityDecisionRequest(member.Principal.PrincipalId, member.Principal.Kind, docRef,
                "resource.write", DisplayedAppName: "9to1 Settings", ImitatedChrome: "browser"), stranger).ConfigureAwait(false);
        Expect(!wrongCaller.Allowed && wrongCaller.ReasonCode == "caller_mismatch" &&
               wrongCaller.ScopeKind == "native-app-capability" &&
               !wrongCaller.ConvertedFromBrowserSiteGrant &&
               wrongCaller.Message == "The native capability caller is not the authenticated principal.",
            "a different authenticated principal reused the native caller's browser or Guardian authority");

        return "site permissions bind to actual origin and profile regardless of title/address/chrome/inspector display; lookalike origin/other profile/non-http URL denied; native capabilities bind to authenticated caller and resource-scoped Guardian grant, never converted from browser site grants; caller mismatch denied";
    }

    private async Task<string> SearchAsync()
    {
        var rt = _runtime;
        var searcher = await rt.RegisterAndAuthenticateAsync("user:verify-searcher", PrincipalKind.User, "Verify Searcher", "searcher-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(new GrantInput("user:verify-searcher", "*", "user:verify-searcher/document/*", V10Runtime.AllScopes), rt.OwnerContext).ConfigureAwait(false);
        var searcherDoc = new ResourceRef("search-public", "user:verify-searcher", "document");
        var otherDoc = new ResourceRef("search-private", rt.Owner.PrincipalId, "document");
        await rt.Search.UpsertAsync(
            new SearchDocument(searcherDoc, "1", Classification.Public, "user:verify-searcher", "Atlas public notes", "alpha shared token", new Dictionary<string, string>(), [new SearchAnchor("summary", "Summary alpha", 0, 10)]),
            searcher).ConfigureAwait(false);
        await rt.Search.UpsertAsync(
            new SearchDocument(otherDoc, "1", Classification.Private, rt.Owner.PrincipalId, "Private board plan", "alpha hidden token", new Dictionary<string, string>(), [new SearchAnchor("plan", "Plan", 0, 10)]),
            rt.OwnerContext).ConfigureAwait(false);
        var page = await rt.Search.QueryAsync(new SearchQuery("alpha", null, searcher.Scope, 10), searcher).ConfigureAwait(false);
        Expect(page.Total == 1 && page.Results.Count == 1, $"permission filter expected total 1, got total {page.Total} results {page.Results.Count}");
        Expect(page.Results[0].Resource.Owner == "user:verify-searcher", "search disclosed another principal's result");
        Expect(!V10Json.Serialize(page).Contains("Private board plan", StringComparison.Ordinal), "search leaked a denied title");
        var anchor = await rt.Search.ResolveAnchorAsync(page.Results[0].ResultId, "summary", searcher).ConfigureAwait(false);
        Expect(anchor.Availability == ResourceAvailability.Available && anchor.Anchor == "summary", "anchor resolution did not open the exact anchor");
        var deniedAnchor = await rt.Search.ResolveAnchorAsync("user:jacob/document/search-private@1", "plan", searcher).ConfigureAwait(false);
        Expect(deniedAnchor.Availability == ResourceAvailability.Denied && deniedAnchor.Resource is null, "anchor resolution disclosed a denied resource");
        var reindex = await rt.Search.ReindexAsync(rt.OwnerContext).ConfigureAwait(false);
        Expect(reindex.Count >= 2, "reindex did not return existing index documents");
        return "search filtered before names/counts/snippets; exact anchor resolved; denied anchor neutral; reindex read-only";
    }

    private async Task<string> TransactionsSyncUndoTransferAsync()
    {
        var rt = _runtime;
        var participantA = new TestTransactionParticipant("verify-owner-a");
        var participantB = new TestTransactionParticipant("verify-owner-b") { FailCommit = true };
        await rt.Transactions.RegisterParticipantAsync(participantA, rt.OwnerContext).ConfigureAwait(false);
        await rt.Transactions.RegisterParticipantAsync(participantB, rt.OwnerContext).ConfigureAwait(false);
        var transaction = await rt.Transactions.BeginAsync([new ResourceRef("tx-a", "verify-owner-a", "document"), new ResourceRef("tx-b", "verify-owner-b", "document")], "serializable", rt.OwnerContext).ConfigureAwait(false);
        var outcome = await rt.Transactions.CommitAsync(transaction.TxId, rt.OwnerContext).ConfigureAwait(false);
        Expect(outcome.State == TransactionState.Partial, $"expected partial transaction, got {outcome.State}");
        Expect(outcome.Receipts.Any(item => item.Owner == "verify-owner-a" && item.Outcome == "committed"), "confirmed participant commit was not preserved");
        Expect(outcome.Receipts.Any(item => item.Owner == "verify-owner-b" && item.Outcome == "failed"), "failed participant was not reported");
        var inspected = await rt.Transactions.InspectAsync(transaction.TxId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected?.State == "partial", "partial state was not persisted");

        await rt.Sync.RegisterParticipantAsync("verify-sync-client", rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        var syncRef = new ResourceRef("sync-doc", rt.Owner.PrincipalId, "document");
        var pushed = await rt.Sync.PushAsync("verify-sync-client", [new SyncChange(syncRef, "1", new ChangeSet("local edit", "local"))], rt.OwnerContext).ConfigureAwait(false);
        Expect(pushed.Pushed == 1 && pushed.Conflicts.Count == 0, "sync push did not accept the local change");
        var pull = await rt.Sync.PullAsync("verify-sync-client", null, rt.OwnerContext).ConfigureAwait(false);
        Expect(pull.Changes.Count >= 1, "sync pull returned no changes");
        var conflict = await rt.Sync.ReconcileAsync("verify-sync-client", [new SyncChange(syncRef, "1", new ChangeSet("local", "local"))], [new SyncChange(syncRef, "2", new ChangeSet("remote", "remote"))], rt.OwnerContext).ConfigureAwait(false);
        Expect(conflict.Outcome == "conflict" && conflict.Conflicts.Count == 1 && conflict.Conflicts[0].DomainDecision == "domain-merge-decision-required", "sync conflict was not surfaced to the domain owner");
        Expect(conflict.PendingLocal.Count == 1, "local change was not retained pending reconciliation");
        var clean = await rt.Sync.ReconcileAsync("verify-sync-client", [], [new SyncChange(new ResourceRef("sync-remote", rt.Owner.PrincipalId, "document"), "1", new ChangeSet("remote", "remote"))], rt.OwnerContext).ConfigureAwait(false);
        Expect(clean.Outcome == "in_sync" && clean.Applied.Count == 1, "remote-only change was not reconciled");

        await rt.Undo.RegisterOwnerAsync(new TestUndoOwner(rt.Resources, rt.Owner.PrincipalId), rt.OwnerContext).ConfigureAwait(false);
        var undoRef = new ResourceRef("undo-doc", rt.Owner.PrincipalId, "document");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(undoRef, "Undo document", "document", "1.0.0", "document", Classification.Private, "original", null, null), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(undoRef, "1", new ChangeSet("edited", "edited"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Undo.RecordAsync(new UndoGroup("verify-undo-group", undoRef, "1", "2", ["email.sent"]), rt.OwnerContext).ConfigureAwait(false);
        var undo = await rt.Undo.UndoAsync(rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(undo.NewRevision is not null && undo.PreservedExternalEffects.Contains("email.sent"), "undo did not preserve confirmed external effects");
        var afterUndo = await rt.Resources.ResolveAsync(undoRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterUndo.Resource?.Content == "original", "undo did not restore the before-state as a new revision");
        var redo = await rt.Undo.RedoAsync(rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(redo.NewRevision is not null, "redo did not create a new revision");
        var afterRedo = await rt.Resources.ResolveAsync(undoRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterRedo.Resource?.Content == "edited", "redo did not restore the after-state");
        var undoHistory = await rt.Undo.InspectAsync(rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(undoHistory.Undoable.Count == 1 && undoHistory.Redoable.Count == 0, "undo/redo history counts were not preserved");
        var staleRef = new ResourceRef("undo-stale", rt.Owner.PrincipalId, "document");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(staleRef, "Stale undo document", "document", "1.0.0", "document", Classification.Private, "a", null, null), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(staleRef, "1", new ChangeSet("b", "b"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Undo.RecordAsync(new UndoGroup("verify-undo-stale", staleRef, "1", "2", []), rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(staleRef, "2", new ChangeSet("newer", "c"), rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Undo.UndoAsync(rt.OwnerScope, rt.OwnerContext), "info.undo_conflict", "undo after newer commit").ConfigureAwait(false);

        var imported = await rt.Transfers.BeginImportAsync(
            new ImportRequest("source://verify/import", rt.Owner.PrincipalId, "Imported document", "imported content", "document", "rename", new ProvenanceInput(new ResourceRef("import-source", "import", "document"), "imported", "source://verify/import", rt.Owner, "F-INFO.transfer")),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(imported.State == "completed" && imported.CreatedResources.Count == 1, "import did not create a new resource");
        var importedRef = imported.CreatedResources[0];
        var importedResolved = await rt.Resources.ResolveAsync(importedRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(importedResolved.Availability == ResourceAvailability.Available && importedResolved.Resource?.Content == "imported content", "imported resource did not resolve");
        var exported = await rt.Transfers.BeginExportAsync(new ExportRequest([importedRef], "json", "user:verify-destination", true), rt.OwnerContext).ConfigureAwait(false);
        Expect(exported.State == "completed" && exported.Outcomes.Any(item => item.Outcome == "written"), "export did not write a destination bundle");
        var exportPath = exported.Outcomes.First(item => item.Outcome == "written").Detail ?? "";
        Expect(File.Exists(exportPath), "export destination file does not exist");
        var afterExport = await rt.Resources.ResolveAsync(importedRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterExport.Resource?.Ref.Revision == importedResolved.Resource?.Ref.Revision, "export mutated the source revision");
        return "partial transaction preserved confirmed participant; sync conflict and remote reconciliation; undo/redo preserved external effects with stale conflict; import created resource; export wrote bundle without mutating source";
    }

    private async Task<string> TransferPayloadAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var originRef = new ResourceRef("transfer-origin", owner, "document");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(originRef, "Transfer origin", "document", "1.0.0", "document", Classification.Private, "original content", null, null), rt.OwnerContext).ConfigureAwait(false);
        var targetRef = new ResourceRef("transfer-target", owner, "folder");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(targetRef, "Transfer target", "folder", "1.0.0", "folder", Classification.Private, "", null, null), rt.OwnerContext).ConfigureAwait(false);

        var copy = await rt.TransferPayloads.CreateAsync(originRef, "1", "document", [TransferMode.Copy, TransferMode.Move], [], Classification.Private, "ctx-1", "copied payload", rt.OwnerContext).ConfigureAwait(false);
        Expect(copy.ContentHash == V10Hashing.Sha256("copied payload"), "payload hash was not computed");
        var copyResult = await rt.TransferPayloads.CommitAsync(copy.PayloadId, TransferMode.Copy, targetRef, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(copyResult.State == "committed" && copyResult.Result is not null && !copyResult.SourceRemovedAfterAcceptance && copyResult.ProvenanceRecordId is not null, "copy transfer did not commit with a distinct result and provenance");
        var originAfterCopy = await rt.Resources.ResolveAsync(originRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(originAfterCopy.Resource?.Lifecycle == "active", "copy transfer removed the source");
        var copiedResolved = await rt.Resources.ResolveAsync(copyResult.Result!, rt.OwnerContext).ConfigureAwait(false);
        Expect(copiedResolved.Resource?.Content == "copied payload", "copied result did not preserve payload content");

        var move = await rt.TransferPayloads.CreateAsync(originRef, "1", "document", [TransferMode.Move], [], Classification.Private, "ctx-2", "moved payload", rt.OwnerContext).ConfigureAwait(false);
        var moveResult = await rt.TransferPayloads.CommitAsync(move.PayloadId, TransferMode.Move, targetRef, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(moveResult.State == "committed" && moveResult.SourceRemovedAfterAcceptance && moveResult.Result is not null, "move transfer did not remove the source after target acceptance");
        var originAfterMove = await rt.Resources.ResolveAsync(originRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(originAfterMove.Resource?.Lifecycle == "trashed", "move transfer did not ask the source owner to remove the original");

        var unknown = await rt.TransferPayloads.CreateAsync(originRef, "1", "unknown/custom-binary", [TransferMode.Copy], ["raw-bytes"], Classification.Private, "ctx-3", "opaque bytes", rt.OwnerContext).ConfigureAwait(false);
        var unknownResult = await rt.TransferPayloads.CommitAsync(unknown.PayloadId, TransferMode.Copy, targetRef, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(unknownResult.State == "committed" && unknownResult.UnsupportedFormatPreserved && unknownResult.UnsupportedRepresentations.Contains("unknown/custom-binary"), "unknown format was not preserved as unsupported");

        var cancelled = await rt.TransferPayloads.CreateAsync(originRef, "1", "document", [TransferMode.Copy], [], Classification.Private, "ctx-4", "cancel me", rt.OwnerContext).ConfigureAwait(false);
        var cancelResult = await rt.TransferPayloads.CancelAsync(cancelled.PayloadId, rt.OwnerContext).ConfigureAwait(false);
        Expect(cancelResult.State == "cancelled", "cancel did not mark the payload cancelled");
        var afterCancel = await rt.TransferPayloads.CommitAsync(cancelled.PayloadId, TransferMode.Copy, targetRef, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(afterCancel.State == "cancelled" && afterCancel.Result is null, "cancelled payload still committed a target");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-transfer-stranger", PrincipalKind.User, "Transfer Stranger", "transfer-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(() => rt.TransferPayloads.CreateAsync(originRef, "1", "document", [TransferMode.Copy], [], Classification.Private, "ctx", "x", stranger), "info.permission_denied", "unpermitted transfer origin").ConfigureAwait(false);
        return "typed payload hashed; permission-checked copy committed with provenance and unchanged source; move removed source only after target acceptance; unknown format preserved as unsupported; cancel changed nothing; unpermitted principal denied";
    }

    private async Task<string> OfflinePartialAsync()
    {
        var rt = _runtime; var owner = rt.Owner.PrincipalId;
        async Task<ResourceRef> Doc(string id, string content) { var r = new ResourceRef(id, owner, "document"); await rt.Resources.RegisterAsync(new RegisterResourceRequest(r, id, "document", "1.0.0", "document", Classification.Private, content, null, null), rt.OwnerContext).ConfigureAwait(false); return r; }
        var d1 = await Doc("offline-doc-1", "base-1");
        var s1 = await rt.OfflinePartial.GoOfflineAsync("main", rt.OwnerContext).ConfigureAwait(false);
        var draft1 = await rt.OfflinePartial.SaveLocalDraftAsync(s1.SessionId, d1, "1", "local edit", rt.OwnerContext).ConfigureAwait(false);
        Expect(draft1.State == "local_only", "offline draft was not labelled local_only");
        var before = await rt.Resources.ResolveAsync(d1, rt.OwnerContext).ConfigureAwait(false);
        Expect(before.Resource?.Content == "base-1", "offline local draft claimed remote success");
        var conflict = await rt.OfflinePartial.ReconnectAsync(s1.SessionId, [new OfflineRemoteChange(d1, "2", "1")], false, rt.OwnerContext).ConfigureAwait(false);
        Expect(conflict.Outcome == "conflict" && conflict.Outcomes.Any(x => x.Resource.IdentityKey == d1.IdentityKey && x.Outcome == "conflict"), "remote revision conflict was not surfaced before push");
        var afterConflict = await rt.Resources.ResolveAsync(d1, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterConflict.Resource?.Content == "base-1", "conflicting offline draft overwrote the remote resource");
        var drafts1 = await rt.OfflinePartial.InspectDraftsAsync(s1.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(drafts1.Any(x => x.DraftId == draft1.DraftId && x.State == "conflict_pending"), "conflicting local draft was not preserved");

        var d2 = await Doc("offline-doc-2", "base-2");
        var s2 = await rt.OfflinePartial.GoOfflineAsync("main", rt.OwnerContext).ConfigureAwait(false);
        _ = await rt.OfflinePartial.SaveLocalDraftAsync(s2.SessionId, d2, "1", "local edit 2", rt.OwnerContext).ConfigureAwait(false);
        var reconciled = await rt.OfflinePartial.ReconnectAsync(s2.SessionId, [], false, rt.OwnerContext).ConfigureAwait(false);
        Expect(reconciled.Outcome == "reconciled" && reconciled.Outcomes.Any(x => x.Resource.IdentityKey == d2.IdentityKey && x.Outcome == "confirmed"), "clean reconnect did not reconcile and push the local draft");
        var afterReconnect = await rt.Resources.ResolveAsync(d2, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterReconnect.Resource?.Content == "local edit 2" && afterReconnect.Resource.Ref.Revision == "2", "reconciled draft was not committed to the canonical resource");

        var d3 = await Doc("offline-doc-3", "base-3");
        var s3 = await rt.OfflinePartial.GoOfflineAsync("main", rt.OwnerContext).ConfigureAwait(false);
        _ = await rt.OfflinePartial.SaveLocalDraftAsync(s3.SessionId, d3, "1", "secret local edit", rt.OwnerContext).ConfigureAwait(false);
        var revoked = await rt.OfflinePartial.ReconnectAsync(s3.SessionId, [], true, rt.OwnerContext).ConfigureAwait(false);
        Expect(revoked.RevokedAccessClosed && revoked.Outcome == "revoked_closed" && revoked.Outcomes.All(x => x.Outcome == "revoked"), "offline revocation did not close cached access before use");
        var d3After = await rt.Resources.ResolveAsync(d3, rt.OwnerContext).ConfigureAwait(false);
        Expect(d3After.Resource?.Content == "base-3", "revoked offline draft was pushed");

        var partial = await rt.OfflinePartial.RecordPartialAsync("partial-op", [
            new PartialStep("step-1", "ownerA", "op-1", "write-a", "confirmed"),
            new PartialStep("step-2", "ownerB", "op-2", "write-b", "failed"),
            new PartialStep("step-3", "ownerC", "op-3", "write-c", "unknown")], rt.OwnerContext).ConfigureAwait(false);
        Expect(partial.Outcomes.Count == 3 && !partial.ConfirmedEffectsRepeated, "partial per-owner outcomes were not reported");
        Expect(partial.RecoveryOptions.Contains("retry_failed:op-2") && partial.RecoveryOptions.Contains("reconcile_unknown:op-3") && partial.RecoveryOptions.Contains("confirmed_effects_not_repeated"), "partial recovery options were incomplete");
        var repeated = await rt.OfflinePartial.RecordPartialAsync("partial-op-2", [
            new PartialStep("step-1", "ownerA", "op-1", "write-a", "confirmed"),
            new PartialStep("step-4", "ownerD", "op-4", "write-d", "failed")], rt.OwnerContext).ConfigureAwait(false);
        Expect(repeated.ConfirmedEffectsRepeated && repeated.Outcomes.First(x => x.OperationId == "op-1").Detail?.Contains("not repeated", StringComparison.Ordinal) == true, "confirmed effect was repeated in a partial retry");
        Expect(repeated.RecoveryOptions.Contains("retry_failed:op-4"), "failed partial step did not expose retry recovery");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-offline-stranger", PrincipalKind.User, "Offline Stranger", "offline-stranger-pass").ConfigureAwait(false);
        var ss = await rt.OfflinePartial.GoOfflineAsync("main", stranger).ConfigureAwait(false);
        await ExpectV10Async(() => rt.OfflinePartial.SaveLocalDraftAsync(ss.SessionId, d1, "1", "x", stranger), "info.permission_denied", "unpermitted offline draft").ConfigureAwait(false);
        return "offline draft preserved without claiming remote success; reconnect surfaced conflict before push; clean reconnect reconciled to revision 2; offline revocation closed cached access; partial per-owner outcomes and recovery options; confirmed effects not repeated; unpermitted draft denied";
    }

    private async Task<string> ReferencesBacklinksReplayAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        async Task<ResourceRef> Register(string id, string type, string title, string content, string? location = null)
        {
            var reference = new ResourceRef(id, owner, type);
            var metadata = location is null ? null : new Dictionary<string, string>(StringComparer.Ordinal) { ["location"] = location };
            var registered = await rt.Resources.RegisterAsync(
                new RegisterResourceRequest(reference, title, type, "1.0.0", type, Classification.Private, content, null, metadata),
                rt.OwnerContext).ConfigureAwait(false);
            return registered.Ref;
        }

        var sourceFolder = await Register("verify-ref-folder", "folder", "Collections", "", "/Boards").ConfigureAwait(false);
        var target = await Register("verify-ref-target", "document", "Target document", "target v1", "/Boards/Original").ConfigureAwait(false);
        var placement = await rt.References.CreateAsync(
            new CreateReferenceRequest(sourceFolder, target, "collection", "item-1", null),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(placement.SourceOfTruthOwner == "files" && placement.State == "active", "placement did not use the registered source-of-truth owner");
        Expect(placement.Source.IdentityKey == sourceFolder.IdentityKey && placement.Target.IdentityKey == target.IdentityKey, "placement did not retain stable source and target identity");
        var duplicate = await rt.References.CreateAsync(
            new CreateReferenceRequest(sourceFolder, target, "collection", "item-1", null),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(duplicate.ReferenceId == placement.ReferenceId, "duplicate placement created a second reference identity");

        var backlinks = await rt.References.ListBacklinksAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(backlinks.Count == 1 && backlinks[0].Reference.ReferenceId == placement.ReferenceId, "backlink was not resolved from the canonical target identity");
        Expect(backlinks[0].TargetAvailability == ResourceAvailability.Available && backlinks[0].CurrentTargetRevision == "1", "backlink did not expose the live target revision");

        var renamed = await rt.Resources.CommitAsync(
            target,
            "1",
            new ChangeSet(
                "Rename and move original",
                null,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["location"] = "/Boards/Moved" },
                Title: "Target document renamed"),
            rt.OwnerContext).ConfigureAwait(false);
        var resolvedPlacement = await rt.References.ResolveAsync(placement.ReferenceId, rt.OwnerContext).ConfigureAwait(false);
        Expect(resolvedPlacement.TargetMovedOrRenamed && resolvedPlacement.CurrentTargetTitle == "Target document renamed", "rename/move of the original broke or copied the placement");
        Expect(resolvedPlacement.Reference.State == "active" && resolvedPlacement.CurrentTargetRevision == "2", "following placement did not follow the live target revision");

        var pinned = await rt.References.CreateAsync(
            new CreateReferenceRequest(sourceFolder, target, "embed", "card-2", "1"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(pinned.State == "stale" && pinned.PinnedTargetRevision == "1", "pinned placement did not retain its exact stale revision");
        var pinnedResolved = await rt.References.ResolveAsync(pinned.ReferenceId, rt.OwnerContext).ConfigureAwait(false);
        Expect(pinnedResolved.Reference.State == "stale" && pinnedResolved.CurrentTargetRevision == "2", "stale pinned placement did not surface the current target revision");

        await ExpectV10Async(
            () => rt.References.RegisterSourceOfTruthAsync(new SourceOfTruthPolicy("document", "boards", "conflict/1", ["reference"], 1), rt.OwnerContext),
            "info.source_of_truth_conflict",
            "conflicting source-of-truth owner").ConfigureAwait(false);

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-reference-reader", PrincipalKind.User, "Reference Reader", "reference-reader-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{sourceFolder.Owner}/{sourceFolder.Type}/{sourceFolder.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var hiddenBacklinks = await rt.References.ListBacklinksAsync(target, reader).ConfigureAwait(false);
        Expect(hiddenBacklinks.Count == 0, "backlink query disclosed a target or count without target permission");
        var visiblePlacements = await rt.References.ListForSourceAsync(sourceFolder, reader).ConfigureAwait(false);
        Expect(visiblePlacements.Count == 2, "source reader did not receive both permitted placement records");
        Expect(visiblePlacements.All(item => item.Reference.State == "denied" && item.CurrentTargetTitle is null), "source reader received target metadata without target permission");
        Expect(!V10Json.Serialize(visiblePlacements).Contains("Target document renamed", StringComparison.Ordinal), "denied target title leaked through backlink resolution");
        var readerResolved = await rt.References.ResolveAsync(placement.ReferenceId, reader).ConfigureAwait(false);
        Expect(readerResolved.Reference.State == "denied" && readerResolved.TargetAvailability == ResourceAvailability.Denied && readerResolved.CurrentTargetTitle is null, "single placement resolution leaked denied target metadata");

        await ExpectV10Async(
            () => rt.References.RemoveAsync(placement.ReferenceId, reader),
            "info.permission_denied",
            "unpermitted placement removal").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.write", $"{sourceFolder.Owner}/{sourceFolder.Type}/{sourceFolder.ResourceId}", ["write"]),
            rt.OwnerContext).ConfigureAwait(false);
        var removal = await rt.References.RemoveAsync(placement.ReferenceId, reader).ConfigureAwait(false);
        Expect(removal.TargetUnchanged && removal.CopiedPlacementRemoved, "removing a placement did not preserve the original target");
        var canonicalTargetRef = target.WithoutRevision();
        var targetAfterPlacementRemoval = await rt.Resources.ResolveAsync(canonicalTargetRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(targetAfterPlacementRemoval.Availability == ResourceAvailability.Available && targetAfterPlacementRemoval.Resource!.Title == "Target document renamed", "placement removal changed the canonical target");
        Expect(!(await rt.References.ListBacklinksAsync(canonicalTargetRef, rt.OwnerContext)).Any(item => item.Reference.ReferenceId == placement.ReferenceId), "removed placement remained in backlinks");

        await rt.Files.TrashAsync(canonicalTargetRef, "2", rt.OwnerContext).ConfigureAwait(false);
        await rt.Files.DeleteAsync(canonicalTargetRef, "2", rt.OwnerContext).ConfigureAwait(false);
        var missingBacklinks = await rt.References.ListBacklinksAsync(canonicalTargetRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(missingBacklinks.Count == 1 && missingBacklinks[0].TargetAvailability == ResourceAvailability.Missing, "deleted original did not remain an explicit missing target");
        Expect(missingBacklinks[0].Reference.State == "target_missing" && missingBacklinks[0].CurrentTargetTitle is null, "missing target state was not explicit and neutral");
        var reconciledBacklinks = await rt.References.ReconcileTargetAsync(target, rt.OwnerContext).ConfigureAwait(false);
        Expect(reconciledBacklinks >= 1, "target reconciliation did not persist missing placement state");
        var afterReconcile = await rt.References.ResolveAsync(pinned.ReferenceId, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterReconcile.Reference.State == "target_missing" && afterReconcile.TargetAvailability == ResourceAvailability.Missing, "reconciled missing target state was not retained");

        var a = await Register("verify-replay-a", "document", "Replay A", "A v1", "/Replay").ConfigureAwait(false);
        var b = await Register("verify-replay-b", "document", "Replay B", "B v1", "/Replay").ConfigureAwait(false);
        var preview = await rt.Replay.PreviewCaptureAsync([a, b], "local-replay", ["microphone", "screen"], rt.OwnerContext).ConfigureAwait(false);
        Expect(preview.SelectedSources.Count == 2 && preview.Destination == "local-replay", "capture preview did not list the explicit selected sources and destination");
        Expect(preview.AvailableSemanticEvents.Contains("resource-committed") && preview.AvailableSemanticEvents.Contains("annotation"), "capture preview did not list available semantic events");
        Expect(preview.OptionalMedia.SequenceEqual(["microphone", "screen"], StringComparer.Ordinal) && !preview.OtherOpenTabsIncluded, "capture preview included other tabs or offered media implicitly");
        await ExpectV10Async(
            () => rt.Replay.BeginCaptureAsync(new BeginReplayCaptureRequest(preview.PreviewId, [a], preview.Destination, ["microphone"]), rt.OwnerContext),
            "replay.selected_sources_mismatch",
            "capture with a different source selection").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Replay.BeginCaptureAsync(new BeginReplayCaptureRequest(preview.PreviewId, preview.SelectedSources, preview.Destination, ["camera"]), rt.OwnerContext),
            "replay.media_not_offered",
            "capture with unoffered media").ConfigureAwait(false);
        var capture = await rt.Replay.BeginCaptureAsync(
            new BeginReplayCaptureRequest(preview.PreviewId, preview.SelectedSources, preview.Destination, ["microphone"]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(capture.State == "Recording" && capture.Media.Count == 3, "capture did not begin in Recording state with explicit media tracks");
        Expect(capture.Media.Single(item => item.Kind == "microphone").Enabled && capture.Media.Single(item => item.Kind == "microphone").OptInRequired, "opted-in microphone was not enabled with explicit opt-in");
        Expect(!capture.Media.Single(item => item.Kind == "screen").Enabled && capture.Media.Single(item => item.Kind == "camera").Status == "unavailable", "media capture was enabled implicitly or falsely offered");

        var commitA = await rt.Resources.CommitAsync(a, "1", new ChangeSet("A v2", "A v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var restoreA = await rt.Resources.RestoreRevisionAsync(a, "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(restoreA.Revision == "3", "replay source restore did not append revision 3");

        await rt.Replay.ControlCaptureAsync(capture.CaptureId, ReplayControlAction.Pause, rt.OwnerContext).ConfigureAwait(false);
        var pausedBefore = await rt.Replay.InspectAsync(capture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(pausedBefore.State == "Paused", "capture pause state was not retained");
        await rt.Resources.CommitAsync(a, "3", new ChangeSet("A paused commit", "A v4 while paused"), rt.OwnerContext).ConfigureAwait(false);
        var pausedAfter = await rt.Replay.InspectAsync(capture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(pausedAfter.Events.Count == pausedBefore.Events.Count, "paused capture subscribed to new source commits");
        await rt.Replay.ControlCaptureAsync(capture.CaptureId, ReplayControlAction.Resume, rt.OwnerContext).ConfigureAwait(false);

        var c = await Register("verify-replay-c", "document", "Replay C", "C v1", "/Replay").ConfigureAwait(false);
        await rt.Replay.AddSourceAsync(capture.CaptureId, c, rt.OwnerContext).ConfigureAwait(false);
        await rt.Replay.RemoveSourceAsync(capture.CaptureId, b.IdentityKey, rt.OwnerContext).ConfigureAwait(false);

        var external = await rt.Replay.RecordEventAsync(
            capture.CaptureId,
            new ReplayEventInput(ReplayEventKind.ExternalEffect, c, "Outbound message recorded; not executed", Content: "outbound-send-payload", ExternalEffect: true, IncludedInShare: true),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(external.IsExternalEffect && external.Content == "outbound-send-payload", "recorded external effect was not retained as historical evidence");
        var secret = await rt.Replay.RecordEventAsync(
            capture.CaptureId,
            new ReplayEventInput(ReplayEventKind.Annotation, a, "Secret annotation", Content: "top-secret-annotation-value", Classification: Classification.Secret),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(secret.Redacted && secret.Content is null && !V10Json.Serialize(secret).Contains("top-secret-annotation-value", StringComparison.Ordinal), "secret annotation content was retained in Replay");
        var ready = await rt.Replay.ControlCaptureAsync(capture.CaptureId, ReplayControlAction.Finalise, rt.OwnerContext).ConfigureAwait(false);
        Expect(ready.State == "Ready" && ready.FinalisedAt is not null, "complete capture did not finalise as Ready");
        await ExpectV10Async(
            () => rt.Replay.RecordEventAsync(capture.CaptureId, new ReplayEventInput(ReplayEventKind.Annotation, a, "Late annotation"), rt.OwnerContext),
            "replay.capture_not_recording",
            "event after finalisation").ConfigureAwait(false);

        var view = await rt.Replay.InspectAsync(capture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(!view.SideEffectsRepeated && view.RecordedExternalEffects.Count == 1, "replay view did not retain historical effects without repeating them");
        Expect(view.Events.Any(item => item.Kind == ReplayEventKind.ResourceRestored) && view.Events.Any(item => item.Kind == ReplayEventKind.SourceAttached) && view.Events.Any(item => item.Kind == ReplayEventKind.SourceDetached), "automatic capture did not record restore and source boundaries");
        Expect(view.SourceTracks.Single(item => item.Source.IdentityKey == b.IdentityKey).DetachedAt is not null, "removed source track did not retain its detach boundary");
        var reconstructedA = view.Reconstructed.Single(item => item.Resource.IdentityKey == a.IdentityKey);
        Expect(reconstructedA.Complete && reconstructedA.Content == "A v1" && reconstructedA.Revision == "3", "read-only reconstruction did not rebuild the captured source revision");
        var commitEvent = view.Events.First(item => item.Resource.IdentityKey == a.IdentityKey && item.Kind == ReplayEventKind.ResourceCommitted);
        var early = await rt.Replay.ReconstructAsync(capture.CaptureId, commitEvent.Sequence - 1, rt.OwnerContext).ConfigureAwait(false);
        var earlyA = early.Reconstructed.Single(item => item.Resource.IdentityKey == a.IdentityKey);
        Expect(earlyA.Revision == "1" && earlyA.Content == "A v1" && earlyA.Complete, "historical seek did not reconstruct the earlier checkpoint");
        Expect(!early.Events.Any(item => item.Sequence > commitEvent.Sequence - 1), "historical reconstruction exposed future events");

        var d = await Register("verify-replay-d", "document", "Replay D", "D v1", "/Replay").ConfigureAwait(false);
        var interruptedPreview = await rt.Replay.PreviewCaptureAsync([d], "interrupted-replay", null, rt.OwnerContext).ConfigureAwait(false);
        var interruptedCapture = await rt.Replay.BeginCaptureAsync(
            new BeginReplayCaptureRequest(interruptedPreview.PreviewId, interruptedPreview.SelectedSources, interruptedPreview.Destination, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(d, "1", new ChangeSet("D v2", "D v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var interrupted = await rt.Replay.ControlCaptureAsync(interruptedCapture.CaptureId, ReplayControlAction.Interrupt, rt.OwnerContext).ConfigureAwait(false);
        Expect(interrupted.State == "Incomplete" && interrupted.FinalisedAt is not null, "interrupted capture did not report an incomplete finalised state");
        var interruptedView = await rt.Replay.InspectAsync(interruptedCapture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(interruptedView.Events.Any(item => item.Kind == ReplayEventKind.Gap) && interruptedView.Checkpoints.Count >= 2, "interrupted capture lost checkpoints or failed to expose its gap");
        Expect(interruptedView.Reconstructed.Single(item => item.Resource.IdentityKey == d.IdentityKey) is { Complete: false, Gap: not null }, "interrupted reconstruction presented incomplete material as complete");
        Expect(interruptedView.SourceTracks.Single(item => item.Source.IdentityKey == d.IdentityKey).Limit is not null, "interrupted capture did not name its unretained interval limit");

        var third = await rt.RegisterAndAuthenticateAsync("user:verify-replay-third", PrincipalKind.User, "Replay Third", "replay-third-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(third.Principal.PrincipalId, "resource.read", $"{d.Owner}/{d.Type}/*", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var thirdPreview = await rt.Replay.PreviewCaptureAsync([d], "third-party-replay", null, third).ConfigureAwait(false);
        var thirdCapture = await rt.Replay.BeginCaptureAsync(
            new BeginReplayCaptureRequest(thirdPreview.PreviewId, thirdPreview.SelectedSources, thirdPreview.Destination, null),
            third).ConfigureAwait(false);
        var thirdGrants = await rt.Permissions.ListGrantsAsync(third.Principal.PrincipalId, null, rt.OwnerContext).ConfigureAwait(false);
        var temporaryGrant = thirdGrants.Single(item => item.ResourcePattern == $"{d.Owner}/{d.Type}/*" && item.State == GrantState.Effective);
        await rt.Permissions.RevokeGrantAsync(temporaryGrant.GrantId, "verification permission change", rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Replay.RecordEventAsync(thirdCapture.CaptureId, new ReplayEventInput(ReplayEventKind.Annotation, d, "Protected capture after revocation"), third),
            "replay.capture_source_denied",
            "protected capture after permission change").ConfigureAwait(false);
        var limitedView = await rt.Replay.InspectAsync(thirdCapture.CaptureId, null, third).ConfigureAwait(false);
        Expect(limitedView.SourceTracks.Single(item => item.Source.IdentityKey == d.IdentityKey).Limit is not null && limitedView.Events.Any(item => item.Kind == ReplayEventKind.Gap), "permission change did not stop future protected capture or disclose the limit");
        Expect(limitedView.CurrentSourceAccess.Any(item => item.Source.IdentityKey == d.IdentityKey && item.CapturedMaterialAllowed && !item.CurrentReadAllowed), "captured-content access was not kept distinct from current-source access");

        var deletedCapture = await rt.Replay.DeleteCaptureAsync(capture.CaptureId, rt.OwnerContext).ConfigureAwait(false);
        Expect(deletedCapture.SourceArtifactsPreserved && deletedCapture.PreservedSourceArtifacts.Contains(a.IdentityKey, StringComparer.Ordinal), "Replay-owned deletion did not preserve source artifacts");
        Expect(deletedCapture.DeletedReplayAssets.Count >= 2, "Replay-owned deletion did not identify the deleted recording assets");
        var aStillThere = await rt.Resources.ResolveAsync(a.WithoutRevision(), rt.OwnerContext).ConfigureAwait(false);
        Expect(aStillThere.Availability == ResourceAvailability.Available, "Replay-owned deletion removed a canonical source resource");
        await ExpectV10Async(
            () => rt.Replay.InspectAsync(capture.CaptureId, null, rt.OwnerContext),
            "replay.capture_not_found",
            "deleted replay record").ConfigureAwait(false);

        return "one source-of-truth owner per type; stable identity across rename/move; stale pinned revision surfaced; backlink count/filter permission-first; placement removal preserved original; missing target explicit and recoverable; capture preview exact sources/media; opt-in media; automatic commit/restore capture; pause stopped subscriptions; source attach/detach boundaries; external effect recorded not repeated; secret redaction; read-only checkpoint reconstruction; interrupted incomplete gap; permission-change capture limit; replay deletion preserved source artifacts";
    }

    private async Task<string> ReplayReviewAgentContinuationAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        async Task<ResourceRef> Register(string id, string title, string content)
        {
            var r = new ResourceRef(id, owner, "document");
            var registered = await rt.Resources.RegisterAsync(
                new RegisterResourceRequest(r, title, "document", "1.0.0", "document", Classification.Private, content, null, null),
                rt.OwnerContext).ConfigureAwait(false);
            return registered.Ref;
        }

        var e = await Register("verify-replay-e", "Replay E", "E v1 content").ConfigureAwait(false);
        var preview = await rt.Replay.PreviewCaptureAsync([e], "review-replay", null, rt.OwnerContext).ConfigureAwait(false);
        var capture = await rt.Replay.BeginCaptureAsync(
            new BeginReplayCaptureRequest(preview.PreviewId, preview.SelectedSources, preview.Destination, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(e, "1", new ChangeSet("E v2", "E v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var annotation = await rt.Replay.RecordEventAsync(
            capture.CaptureId,
            new ReplayEventInput(ReplayEventKind.Annotation, e, "Included annotation"),
            rt.OwnerContext).ConfigureAwait(false);

        var review = await rt.Replay.ReviewIncludedMaterialAsync(capture.CaptureId, rt.OwnerContext).ConfigureAwait(false);
        Expect(review.Events.Any(item => item.EventId == annotation.EventId) && review.Checkpoints.Count >= 2, "included-material review did not list retained events and checkpoints");
        Expect(!review.ExcludedEvents.Any() && review.Media.Count == 3, "included-material review did not start with complete media scope");
        var excluded = await rt.Replay.SetEventIncludedAsync(capture.CaptureId, annotation.EventId, false, rt.OwnerContext).ConfigureAwait(false);
        Expect(excluded.ExcludedEvents.Any(item => item.EventId == annotation.EventId), "excluding a recorded event did not change the shared Replay scope");
        var eStillThere = await rt.Resources.ResolveAsync(e.WithoutRevision(), rt.OwnerContext).ConfigureAwait(false);
        Expect(eStillThere.Resource?.Content == "E v2 content", "excluding a Replay event changed the original source");

        var snapshot = await rt.Replay.PreviewShareAsync(capture.CaptureId, "snapshot", null, rt.OwnerContext).ConfigureAwait(false);
        Expect(snapshot.DeliveryMode == "snapshot" && snapshot.RequiredPermissions.SequenceEqual(["captured-material.read"], StringComparer.Ordinal), "snapshot share did not state retained delivery and its permission");
        Expect(snapshot.ExcludedEvents.Any(item => item.EventId == annotation.EventId) && snapshot.IncludedEvents.Any(item => item.EventId != annotation.EventId), "share preview did not separate included and excluded events");
        Expect(snapshot.Limitations.Any(item => item.Contains("not permanent removal", StringComparison.OrdinalIgnoreCase)), "share preview did not disclose that exclusion is not permanent removal");
        var liveReference = await rt.Replay.PreviewShareAsync(capture.CaptureId, "live-reference", null, rt.OwnerContext).ConfigureAwait(false);
        Expect(liveReference.RequiredPermissions.Contains("resource.read", StringComparer.Ordinal), "live-reference share did not require current source permission");
        await ExpectV10Async(
            () => rt.Replay.PreviewShareAsync(capture.CaptureId, "live", null, rt.OwnerContext),
            "replay.share_mode_invalid",
            "invalid Replay share mode").ConfigureAwait(false);

        var view = await rt.Replay.InspectAsync(capture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        var finalSequence = view.Events.Max(item => item.Sequence);
        var agent = await rt.Replay.BuildAgentContextAsync(capture.CaptureId, finalSequence, rt.OwnerContext).ConfigureAwait(false);
        Expect(!agent.UsesCurrentOriginal && agent.Sources.Any(item => item.Complete && item.Content == "E v2 content"), "contextual Agent context did not use the retained captured revision");
        Expect(agent.Citations.All(item => item.EventId != annotation.EventId) && agent.Citations.Any(item => item.Kind == ReplayEventKind.ResourceCommitted), "contextual Agent citations did not follow included material");
        Expect(agent.Limitations.Any(item => item.Contains("captured revision", StringComparison.OrdinalIgnoreCase)), "contextual Agent context did not state the captured-revision evidence boundary");

        var continuation = await rt.Replay.PreviewContinuationAsync(capture.CaptureId, finalSequence, "replay-destination", rt.OwnerContext).ConfigureAwait(false);
        Expect(continuation.Dependencies.Any(item => item.IdentityKey == e.IdentityKey) &&
               continuation.CapturedState.Any(item => item.Resource.IdentityKey == e.IdentityKey && item.Content == "E v2 content"),
            "continuation preview did not name destination dependencies and captured state");
        var continued = await rt.Replay.ConfirmContinuationAsync(continuation.PreviewId, rt.OwnerContext).ConfigureAwait(false);
        Expect(continued.OriginalsUnchanged && continued.Created.IdentityKey != e.IdentityKey && continued.Created.Revision == "1", "continuation did not create an independent owning-app copy");
        var originalAfter = await rt.Resources.ResolveAsync(e.WithoutRevision(), rt.OwnerContext).ConfigureAwait(false);
        var copyAfter = await rt.Resources.ResolveAsync(continued.Created, rt.OwnerContext).ConfigureAwait(false);
        Expect(originalAfter.Resource?.Content == "E v2 content" && copyAfter.Resource?.Content == "E v2 content" && copyAfter.Resource.Ref.IdentityKey != e.IdentityKey,
            "continuation overwrote the original or failed to copy the captured state");
        await ExpectV10Async(
            () => rt.Replay.ConfirmContinuationAsync(continuation.PreviewId, rt.OwnerContext),
            "replay.continuation_not_found",
            "reused continuation preview").ConfigureAwait(false);

        var g = await Register("verify-replay-g", "Replay G", "G v1 content").ConfigureAwait(false);
        var gPreview = await rt.Replay.PreviewCaptureAsync([g], "error-replay", null, rt.OwnerContext).ConfigureAwait(false);
        var gCapture = await rt.Replay.BeginCaptureAsync(
            new BeginReplayCaptureRequest(gPreview.PreviewId, gPreview.SelectedSources, gPreview.Destination, null),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.CommitAsync(g, "1", new ChangeSet("G v2", "G v2 content"), rt.OwnerContext).ConfigureAwait(false);
        var errored = await rt.Replay.FailCaptureAsync(gCapture.CaptureId, "source capture adapter stopped", rt.OwnerContext).ConfigureAwait(false);
        Expect(errored.State == "Error" && errored.FinalisedAt is not null, "capture error state was not distinct from ready or incomplete");
        var errorView = await rt.Replay.InspectAsync(gCapture.CaptureId, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(errorView.Events.Any(item => item.Kind == ReplayEventKind.ResourceCommitted) && errorView.Checkpoints.Count >= 2, "capture error discarded retained checkpoints or events");

        return "included-material review lists events/media/checkpoints; exclusion changes shared scope only; snapshot/live-reference share states permissions and redaction; contextual Agent uses captured revision and cites included events without current-source substitution; continuation previews dependencies then creates an independent copy without overwriting original; capture Error state retains events";
    }

    private async Task<string> AiSearchEvidenceAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        async Task<ResourceRef> Index(string id, string title, string content)
        {
            var r = new ResourceRef(id, owner, "document");
            var registered = await rt.Resources.RegisterAsync(
                new RegisterResourceRequest(r, title, "document", "1.0.0", "document", Classification.Private, content, null, null),
                rt.OwnerContext).ConfigureAwait(false);
            var revision = registered.Ref.Revision!;
            await rt.Search.UpsertAsync(
                new SearchDocument(registered.Ref, revision, Classification.Private, owner, title, content,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    [new SearchAnchor("anchor", "Exact anchor", 0, Math.Max(1, Math.Min(12, title.Length)))]),
                rt.OwnerContext).ConfigureAwait(false);
            return registered.Ref;
        }

        var doc1 = await Index("verify-ai-doc-1", "Atlas launch checklist", "The launch checklist requires signed review before publishing. alpha evidence").ConfigureAwait(false);
        var doc2 = await Index("verify-ai-doc-2", "Private launch plan", "The launch checklist is private; do not leak private beta plan.").ConfigureAwait(false);
        var doc4 = await Index("verify-ai-doc-4", "Freshness control sheet", "freshness checklist current revision with fresh gamma evidence.").ConfigureAwait(false);
        var doc3 = await Index("verify-ai-doc-3", "Freshness stale sheet", "freshness checklist original indexed revision").ConfigureAwait(false);
        await rt.Resources.CommitAsync(doc3, "1", new ChangeSet("Revised freshness source", "freshness checklist revised source content"), rt.OwnerContext).ConfigureAwait(false);
        var beforeResources = (await rt.Resources.ListAsync(rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false)).Count;

        var search = await rt.GroundedSearch.SearchAsync(
            new SearchSessionRequest("launch checklist", "search", ["document"], 20),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(search.State == "Completed" && search.ReadOnly && search.Answer is null && search.FollowUpActions.Count == 0, "Search mode did not return read-only direct results without an AI answer");
        Expect(search.Sources.Count >= 2 && search.Sources.All(item => item.Resource.Type == "document"), "search scope did not return the selected document scope");
        var folderScope = await rt.GroundedSearch.SearchAsync(
            new SearchSessionRequest("launch checklist", "search", ["folder"], 20),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(folderScope.Sources.Count == 0, "folder scope leaked document results");
        await ExpectV10Async(
            () => rt.GroundedSearch.SearchAsync(new SearchSessionRequest("launch checklist", "ask", ["document"]), rt.OwnerContext),
            "search.mode_mismatch",
            "Search operation with Ask mode").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.GroundedSearch.SearchAsync(new SearchSessionRequest("launch checklist", "search", []), rt.OwnerContext),
            "search.scope_required",
            "search without scope").ConfigureAwait(false);

        var reader = await rt.RegisterAndAuthenticateAsync("user:verify-ai-reader", PrincipalKind.User, "AI Search Reader", "ai-search-reader-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(
            new GrantInput(reader.Principal.PrincipalId, "resource.read", $"{doc1.Owner}/{doc1.Type}/{doc1.ResourceId}", ["read", "search"]),
            rt.OwnerContext).ConfigureAwait(false);
        var readerSearch = await rt.GroundedSearch.SearchAsync(
            new SearchSessionRequest("launch checklist", "search", ["document"], 20),
            reader).ConfigureAwait(false);
        var rawSearch = await rt.Search.QueryAsync(new SearchQuery("launch checklist", null, reader.Scope, 20), reader).ConfigureAwait(false);
        Expect(readerSearch.Sources.Count == 1 && readerSearch.Sources[0].Resource.IdentityKey == doc1.IdentityKey,
            $"search did not filter results before titles and snippets: count={readerSearch.Sources.Count} doc1={doc1.IdentityKey} actual={V10Json.Serialize(readerSearch.Sources.Select(item => item.Resource.IdentityKey).ToArray())} raw={V10Json.Serialize(rawSearch.Results.Select(item => item.Resource.IdentityKey).ToArray())}");
        var readerAsk = await rt.GroundedSearch.AskAsync(
            new SearchSessionRequest("launch checklist", "ask", ["document"], 20, "local-route"),
            reader).ConfigureAwait(false);
        Expect(readerAsk.State == "Completed" && readerAsk.Answer is { NoSourceFound: false } && readerAsk.Answer.Citations.Count == 1, "Ask did not answer only from the authorised source");
        var readerAnswer = readerAsk.Answer!;
        var readerAnswerJson = V10Json.Serialize(readerAnswer);
        Expect(!readerAnswerJson.Contains("Private launch plan", StringComparison.Ordinal) && !readerAnswerJson.Contains("private beta plan", StringComparison.Ordinal), "AI answer leaked a denied source title or snippet");
        Expect(readerAsk.ReadOnly && readerAnswer.Text.Contains("[1]", StringComparison.Ordinal) && readerAnswer.Citations[0].ResultId.Contains("@", StringComparison.Ordinal), "answer did not cite the exact authorised source/result");

        var draft = await rt.GroundedSearch.SwitchModeAsync(search.TaskId, "ask", rt.OwnerContext).ConfigureAwait(false);
        Expect(draft.Query == "launch checklist" && draft.Mode == "ask" && !draft.Submitted, "switching search mode did not preserve the query without auto-submitting");

        var running = await rt.GroundedSearch.BeginAskAsync(
            new SearchSessionRequest("launch checklist", "ask", ["document"], 20, "local-route"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(running.State == "Running" && running.Answer is null && running.Sources.Count >= 2, "Ask did not expose a running task with completed retrieval results");
        var observedRunning = await rt.GroundedSearch.GetAsync(running.TaskId, rt.OwnerContext).ConfigureAwait(false);
        Expect(observedRunning.State == "Running", "running Ask progress was not persisted");
        var cancelled = await rt.GroundedSearch.CancelAsync(running.TaskId, rt.OwnerContext).ConfigureAwait(false);
        Expect(cancelled.State == "Cancelled" && cancelled.Query == "launch checklist" && cancelled.Sources.Count == running.Sources.Count && cancelled.Answer is null,
            "stopping Ask did not preserve completed results and query");
        var afterCancel = await rt.GroundedSearch.CompleteAskAsync(running.TaskId, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterCancel.State == "Cancelled" && afterCancel.Answer is null, "cancelled Ask continued answer generation");

        var answered = await rt.GroundedSearch.AskAsync(
            new SearchSessionRequest("launch checklist", "ask", ["document"], 20, "local-route"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(answered.State == "Completed" && answered.ReadOnly && answered.Answer is { NoSourceFound: false } && answered.Answer.Citations.Count > 0,
            "Ask did not complete with source-backed evidence");
        var answeredAnswer = answered.Answer!;
        Expect(answeredAnswer.Text.StartsWith("Authorised evidence:", StringComparison.Ordinal), "answer was not presented as direct authorised evidence");
        Expect(answered.FollowUpActions.Contains("Add to document", StringComparer.Ordinal) &&
               answered.FollowUpActions.Contains("Open as agent task", StringComparer.Ordinal) &&
               !answered.FollowUpActions.Contains("Executed", StringComparer.Ordinal),
            "follow-up actions were not separate labelled actions");
        var afterResources = (await rt.Resources.ListAsync(rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false)).Count;
        Expect(afterResources == beforeResources, "search or Ask modified canonical resources as a side effect");

        var noSource = await rt.GroundedSearch.AskAsync(
            new SearchSessionRequest("zz-no-such-query-term", "ask", ["document"], 20),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(noSource.State == "Completed" && noSource.Answer is { NoSourceFound: true } && noSource.Answer.Citations.Count == 0,
            "no-source result was not represented as a valid no-source answer");
        var noSourceAnswer = noSource.Answer!;
        Expect(noSourceAnswer.Text.Contains("No authorised source", StringComparison.OrdinalIgnoreCase), "no-source answer fabricated evidence");

        var fresh = await rt.GroundedSearch.AskAsync(
            new SearchSessionRequest("freshness", "ask", ["document"], 20),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(fresh.Answer is { NoSourceFound: false } && fresh.Answer.Limitations.Any(item => item.Contains("Updated since search", StringComparison.OrdinalIgnoreCase)),
            "changed indexed source did not disclose Updated since search");
        var freshAnswer = fresh.Answer!;
        Expect(freshAnswer.Citations.Count == 1 && freshAnswer.Citations[0].Resource.IdentityKey == doc4.IdentityKey &&
               freshAnswer.Text.Contains("fresh gamma evidence", StringComparison.OrdinalIgnoreCase) &&
               !freshAnswer.Text.Contains("original indexed revision", StringComparison.OrdinalIgnoreCase),
            "answer used stale indexed content instead of the current revision or dropped the fresh source");
        var staleSource = fresh.Sources.Single(item => item.Resource.IdentityKey == doc3.IdentityKey);
        Expect(staleSource.SourceRevisionStatus == "updated", "changed source was not reported as updated since search");
        var openedStale = await rt.GroundedSearch.OpenSourceAsync(fresh.TaskId, staleSource.ResultId, rt.OwnerContext).ConfigureAwait(false);
        Expect(openedStale.SourceRevisionStatus == "updated" && openedStale.Snippet.Contains("revised source content", StringComparison.OrdinalIgnoreCase), "opening a changed source did not resolve the current permitted revision");
        var currentSource = freshAnswer.Citations[0];
        var openedCurrent = await rt.GroundedSearch.OpenSourceAsync(fresh.TaskId, currentSource.ResultId, rt.OwnerContext).ConfigureAwait(false);
        Expect(openedCurrent.SourceRevisionStatus == "current" && openedCurrent.Title == "Freshness control sheet", "opening a current source did not resolve its exact indexed revision");

        var readerGrants = await rt.Permissions.ListGrantsAsync(reader.Principal.PrincipalId, null, rt.OwnerContext).ConfigureAwait(false);
        var grant = readerGrants.Single(item => item.ResourcePattern == $"{doc1.Owner}/{doc1.Type}/{doc1.ResourceId}" && item.State == GrantState.Effective);
        var pendingAsk = await rt.GroundedSearch.BeginAskAsync(
            new SearchSessionRequest("launch checklist", "ask", ["document"], 20),
            reader).ConfigureAwait(false);
        Expect(pendingAsk.State == "Running" && pendingAsk.Sources.Count == 1, "Ask did not begin under the temporary reader grant");
        await rt.Permissions.RevokeGrantAsync(grant.GrantId, "AI search permission recheck", rt.OwnerContext).ConfigureAwait(false);
        var revokedAnswerTask = await rt.GroundedSearch.CompleteAskAsync(pendingAsk.TaskId, reader).ConfigureAwait(false);
        Expect(revokedAnswerTask.Answer is { NoSourceFound: true, Citations.Count: 0 }, "revoked source remained in the answer context");
        var revokedAnswer = revokedAnswerTask.Answer!;
        Expect(revokedAnswerTask.Sources.Count == 1 && revokedAnswerTask.Sources[0].SourceRevisionStatus == "denied" &&
               revokedAnswerTask.Sources[0].Title.Length == 0 && revokedAnswerTask.Sources[0].Snippet.Length == 0,
            "revoked source leaked its title or snippet after permission recheck");
        Expect(revokedAnswer.Limitations.Any(item => item.Contains("no longer available", StringComparison.OrdinalIgnoreCase)),
            "revoked source did not appear as an answer limitation");

        return "search scope and mode; read-only direct results; source-backed Ask citations; denied title/snippet filtering; mode switch preserved without submit; running/cancel preserved results; no-source answer valid; Updated since search and opening current revision; revoked source excluded and marked denied";
    }

    private async Task<string> PlatformWindowsJobsAsync()
    {
        var rt = _runtime;
        var appId = "app.verify.notes";
        await rt.PlatformHost.RegisterApplicationAsync(new ApplicationRegistration(appId, "Verify Notes", "1.0.0", ["main"], ["resource.read", "resource.write"], ["document"], ["linux-x64", "windows-x64"]), rt.OwnerContext).ConfigureAwait(false);
        var instance = await rt.PlatformHost.ActivateAsync(appId, "main", rt.OwnerContext).ConfigureAwait(false);
        Expect(instance.State == "ready", "application did not activate to ready");
        var window = await rt.PlatformHost.OpenWindowAsync(new WindowRequest(appId, "ws-verify", Placement: "normal"), rt.OwnerContext).ConfigureAwait(false);
        Expect(window.State == WindowState.Visible && window.SurfaceIds.Count == 1, "window/surface was not opened");
        var saved1 = await rt.PlatformHost.SaveWorkspaceAsync(new WorkspaceSaveRequest("ws-verify", appId, "layout:default", ["tab-1", "tab-2"], "tab-1", ["sel-1"], "restore"), null, rt.OwnerContext).ConfigureAwait(false);
        Expect(saved1.Revision == "1", "workspace save did not create revision 1");
        var workspace = await rt.PlatformHost.RestoreWorkspaceAsync("ws-verify", rt.OwnerContext).ConfigureAwait(false);
        Expect(workspace.OpenTabs.Count == 2 && workspace.ActiveTab == "tab-1", "restored workspace lost open tabs");
        await ExpectV10Async(() => rt.PlatformHost.SaveWorkspaceAsync(new WorkspaceSaveRequest("ws-verify", appId, "layout:default", ["tab-3"], "tab-3", [], "restore"), "0", rt.OwnerContext), "platform.conflict", "stale workspace save").ConfigureAwait(false);
        var saved2 = await rt.PlatformHost.SaveWorkspaceAsync(new WorkspaceSaveRequest("ws-verify", appId, "layout:default", ["tab-1"], "tab-1", [], "restore"), "1", rt.OwnerContext).ConfigureAwait(false);
        Expect(saved2.Revision == "2", "second workspace save did not advance the revision");

        var job = await rt.Jobs.SubmitAsync(new DurableJobRequest("Verify long work", rt.Owner.PrincipalId, rt.OwnerScope, 5, ["cpu"], ["effect-a"]), rt.OwnerContext).ConfigureAwait(false);
        await rt.Jobs.StartAsync(job.JobId, rt.OwnerContext).ConfigureAwait(false);
        var checkpoint = await rt.Jobs.CheckpointAsync(job.JobId, new CheckpointBlob("payload", "verify", new Dictionary<string, string> { ["step"] = "1" }), rt.OwnerContext).ConfigureAwait(false);
        var closed = await rt.PlatformHost.CloseWindowViewAsync(window.WindowId, rt.OwnerContext).ConfigureAwait(false);
        Expect(closed.State == WindowState.Closed, "window did not close");
        var afterClose = await rt.Jobs.StatusAsync(job.JobId, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterClose.Job.State == JobState.Running && afterClose.Checkpoints.Count == 1 && afterClose.Job.LastCheckpoint?.Hash == checkpoint.Hash, "window close affected durable work");
        await rt.Jobs.PauseAsync(job.JobId, rt.OwnerContext).ConfigureAwait(false);
        await rt.Jobs.ResumeAsync(job.JobId, rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Jobs.CancelAsync(job.JobId, "queued_only", rt.OwnerContext), "job.state", "cancel admitted job").ConfigureAwait(false);
        var stopped = await rt.Jobs.StopAsync(job.JobId, "verification stop", rt.OwnerContext).ConfigureAwait(false);
        Expect(stopped.State == JobState.Stopped, "job did not stop");
        var removed = await rt.Jobs.DeleteAsync(job.JobId, rt.OwnerContext).ConfigureAwait(false);
        Expect(removed.JobId == job.JobId, "terminal job was not deleted");
        await ExpectV10Async(() => rt.Jobs.StatusAsync(job.JobId, rt.OwnerContext), "job.not_found", "deleted job").ConfigureAwait(false);
        return "workspace save/restore and stale conflict; window close did not disturb durable job/checkpoint; cancel/stop/delete states distinct";
    }

    private async Task<string> PlatformLeasesUpdatesDevicesAsync()
    {
        var rt = _runtime;
        await rt.Leases.SetLimitsAsync(new ResourceLimits(10, 4, 8, 4, 4, 1), rt.OwnerContext).ConfigureAwait(false);
        var lease = await rt.Leases.AcquireAsync(new ResourceLeaseRequest(rt.Owner.PrincipalId, "memory", 6, "MB"), rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Leases.AcquireAsync(new ResourceLeaseRequest(rt.Owner.PrincipalId, "memory", 5, "MB"), rt.OwnerContext), "platform.resource_exhausted", "bounded resource lease").ConfigureAwait(false);
        await rt.Leases.ReleaseAsync(lease.LeaseId, rt.OwnerContext).ConfigureAwait(false);
        var second = await rt.Leases.AcquireAsync(new ResourceLeaseRequest(rt.Owner.PrincipalId, "memory", 5, "MB"), rt.OwnerContext).ConfigureAwait(false);
        var usage = await rt.Leases.InspectAsync(rt.Owner.PrincipalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(usage.TotalsByKind.TryGetValue("memory", out var total) && total == 5, "lease accounting did not report the active usage");

        var content = "verified update content";
        var hash = V10Hashing.Sha256(content);
        var payload = $"verify-update|2.0.0|{hash}|{content}";
        var signature = rt.Signatures.Sign(payload);
        var package = new UpdatePackage("verify-update", "2.0.0", "local-feed", signature, hash, ["linux-x64"], content, "1.0.0");
        var staged = await rt.Updates.StageAsync(package, rt.OwnerContext).ConfigureAwait(false);
        Expect(staged.State == "staged" && staged.PreviousVersion == "1.0.0", "update package was not staged with a previous version");
        var applied = await rt.Updates.ApplyAsync("verify-update", rt.OwnerContext).ConfigureAwait(false);
        Expect(applied.State == "applied", "update did not apply");
        var rolled = await rt.Updates.RollbackAsync("verify-update", rt.OwnerContext).ConfigureAwait(false);
        Expect(rolled.State == "rolled_back" && rolled.PreviousVersion == "1.0.0", "update did not roll back to the previous version");
        var tamperedContent = "tampered update content";
        var tamperedHash = V10Hashing.Sha256(tamperedContent);
        await ExpectV10Async(() => rt.Updates.StageAsync(new UpdatePackage("verify-update-tampered", "2.0.1", "local-feed", "invalid-signature", tamperedHash, ["linux-x64"], tamperedContent, "1.0.0"), rt.OwnerContext), "platform.update_signature_invalid", "update signature verification").ConfigureAwait(false);

        var observations = await rt.Devices.DiscoverAsync([new DeviceObservation("verify-device", "serial", ["camera", "display"], "driver-x", "healthy", "scan", "identity:verify")], rt.OwnerContext).ConfigureAwait(false);
        Expect(observations.Count == 1 && observations[0].State == DeviceState.Discovered && observations[0].BoundPrincipalId is null, "discovery implicitly bound the device");
        var bound = await rt.Devices.BindAsync("verify-device", rt.Owner.PrincipalId, "verification", rt.OwnerContext).ConfigureAwait(false);
        Expect(bound.State == DeviceState.Bound && bound.BoundPrincipalId == rt.Owner.PrincipalId, "explicit binding failed");
        var offline = await rt.Devices.ReportHealthAsync("verify-device", "offline", rt.OwnerContext).ConfigureAwait(false);
        Expect(offline.State == DeviceState.Offline, "offline health was not reflected");
        var revoked = await rt.Devices.RevokeBindingAsync("verify-device", "verification", rt.OwnerContext).ConfigureAwait(false);
        Expect(revoked.State == DeviceState.Revoked, "device binding was not revoked");
        await ExpectV10Async(() => rt.Devices.BindAsync("verify-device", rt.Owner.PrincipalId, "verification", rt.OwnerContext), "platform.device_revoked", "revoked device rebind").ConfigureAwait(false);

        var execution = await rt.Distributed.DispatchAsync("verify-op-1", "worker-1", "remote-location-1", "10.1.0", "loopback", rt.OwnerContext).ConfigureAwait(false);
        var unknown = await rt.Distributed.ReportOutcomeAsync(execution.ExecutionId, "unknown", rt.OwnerContext).ConfigureAwait(false);
        Expect(unknown.State == "unknown", "unknown worker outcome was reported as confirmed");
        var reconciled = await rt.Distributed.ReconcileAsync(execution.ExecutionId, true, rt.OwnerContext).ConfigureAwait(false);
        Expect(reconciled.State == "confirmed", "unknown outcome was not reconciled");
        var later = await rt.Distributed.ReconcileAsync(execution.ExecutionId, false, rt.OwnerContext).ConfigureAwait(false);
        Expect(later.State == "confirmed", "confirmed outcome was overwritten by a later reconcile");
        return "leases bounded with owner accounting; update staged/applied/rolled back with signature gate; discovery did not bind; revoked device refused; unknown distributed outcome reconciled once";
    }

    private async Task<string> SubComputerAdmissionAsync()
    {
        var rt = _runtime;
        await rt.Compute.SetCapacityAsync(100, rt.OwnerContext).ConfigureAwait(false);
        await rt.Compute.SetForegroundDemandAsync(false, rt.OwnerContext).ConfigureAwait(false);
        var profile = await rt.SubComputers.RegisterAsync(new SubComputerProfileRequest(
            "verify-subcomputer",
            rt.Owner.PrincipalId,
            rt.OwnerScope,
            "verification",
            ["cpu", "gpu", "memory"],
            40,
            "isolated",
            2,
            60,
            300,
            ["verify.cpu", "verify.memory"]), rt.OwnerContext).ConfigureAwait(false);
        Expect(profile.State == "active" && profile.MaxUnits == 40, "Sub-Computer profile was not registered with bounds");

        var request = new SubComputerStartRequest("verify-subcomputer", "verify delegated workload", "cpu", 20, 5, true, ["verify.cpu"], "verify-subcomputer-request-1");
        var admitted = await rt.SubComputers.AdmitAsync(request, rt.OwnerContext).ConfigureAwait(false);
        Expect(admitted.Admitted && admitted.State == "running" && admitted.SessionId is not null, "Sub-Computer did not admit eligible work through shared Compute");
        var session = await rt.SubComputers.GetSessionAsync(admitted.SessionId!, rt.OwnerContext).ConfigureAwait(false);
        var initialLease = session.ComputeLeaseId;
        Expect(initialLease is not null && session.ExpiresAt > session.StartedAt, "Sub-Computer session has no bounded shared Compute lease");
        var replay = await rt.SubComputers.AdmitAsync(request, rt.OwnerContext).ConfigureAwait(false);
        Expect(replay.Admitted && replay.SessionId == admitted.SessionId && replay.Reason.Contains("idempotent replay", StringComparison.Ordinal), "Sub-Computer admission was not idempotent");
        var duplicateCapacity = await rt.Compute.LeaseStatusAsync(initialLease!, rt.OwnerContext).ConfigureAwait(false);
        Expect(duplicateCapacity.State == "active" && duplicateCapacity.Units == 20, "idempotent replay consumed shared capacity twice");

        await rt.Compute.SetForegroundDemandAsync(true, rt.OwnerContext).ConfigureAwait(false);
        var fenced = await rt.SubComputers.AdmitAsync(request with { RequestId = "verify-subcomputer-request-fenced" }, rt.OwnerContext).ConfigureAwait(false);
        Expect(!fenced.Admitted && fenced.State == "fenced_for_foreground" && fenced.ErrorCode == "intel.foreground_fence", "foreground demand did not fence a background Sub-Computer workload");
        await rt.Compute.SetForegroundDemandAsync(false, rt.OwnerContext).ConfigureAwait(false);

        var suspended = await rt.SubComputers.SuspendAsync(session.SessionId, "verification suspend", rt.OwnerContext).ConfigureAwait(false);
        Expect(suspended.State == "suspended" && suspended.ComputeLeaseId is null && suspended.PendingEffects is { Count: > 0 }, "suspend did not release the lease while preserving pending effects");
        var releasedLease = await rt.Compute.LeaseStatusAsync(initialLease!, rt.OwnerContext).ConfigureAwait(false);
        Expect(releasedLease.State == "released", "suspended Sub-Computer retained an active shared Compute lease");
        var resumed = await rt.SubComputers.ResumeAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(resumed.State == "running" && resumed.ComputeLeaseId is not null && resumed.ComputeLeaseId != initialLease, "resume did not re-admit shared capacity without replaying effects");
        Expect(resumed.PendingEffects is { Count: > 0 } && resumed.Reason == "resumed_without_replaying_effects", "resume changed or replayed pending effects");
        var beforeHeartbeat = resumed.ExpiresAt;
        var heartbeat = await rt.SubComputers.HeartbeatAsync(session.SessionId, 30, rt.OwnerContext).ConfigureAwait(false);
        Expect(heartbeat.ExpiresAt >= beforeHeartbeat && heartbeat.ExpiresAt <= session.StartedAt.AddSeconds(profile.MaxLifetimeSeconds), "heartbeat exceeded the bounded maximum lifetime");

        var disabled = await rt.SubComputers.SetProfileStateAsync(profile.ComputerId, "disabled", "verification disable", rt.OwnerContext).ConfigureAwait(false);
        Expect(disabled.State == "disabled", "Sub-Computer profile was not disabled");
        var whileDisabled = await rt.SubComputers.GetSessionAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(whileDisabled.State == "suspended" && whileDisabled.ComputeLeaseId is null, "disabling did not suspend running work while keeping it inspectable");
        var disabledAdmission = await rt.SubComputers.AdmitAsync(request with { RequestId = "verify-subcomputer-request-disabled" }, rt.OwnerContext).ConfigureAwait(false);
        Expect(!disabledAdmission.Admitted && disabledAdmission.ErrorCode == "platform.subcomputer_disabled", "disabled profile accepted new work");
        await rt.SubComputers.SetProfileStateAsync(profile.ComputerId, "active", "verification re-enable", rt.OwnerContext).ConfigureAwait(false);
        var resumedAfterEnable = await rt.SubComputers.ResumeAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(resumedAfterEnable.State == "running" && resumedAfterEnable.ComputeLeaseId is not null, "re-enabled profile did not resume suspended work");
        await rt.SubComputers.SetProfileStateAsync(profile.ComputerId, "revoked", "verification revoke", rt.OwnerContext).ConfigureAwait(false);
        var revokedSession = await rt.SubComputers.GetSessionAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(revokedSession.State == "released" && revokedSession.ComputeLeaseId is null, "revoking the profile did not release its session");
        await ExpectV10Async(() => rt.SubComputers.ResumeAsync(session.SessionId, rt.OwnerContext), "platform.subcomputer_session_not_suspended", "resume a revoked session").ConfigureAwait(false);
        var recovery = await rt.SubComputers.RecoverAsync(rt.OwnerContext).ConfigureAwait(false);
        var inspectable = await rt.SubComputers.ListSessionsAsync(profile.ComputerId, rt.OwnerContext).ConfigureAwait(false);
        Expect(recovery.InspectableSessions >= 1 && inspectable.Any(item => item.SessionId == session.SessionId), "recovery lost the inspectable Sub-Computer session record");
        return "Sub-Computer admitted through shared Compute with idempotent request; foreground fence held; suspend released capacity and preserved effects; resume re-admitted without replay; heartbeat capped; disable suspended, revoke released, recovery preserved inspectable records";
    }

    private async Task<string> ThemesAndCommandsAsync()
    {
        var rt = _runtime;
        var selection = await rt.Themes.ApplyAsync(new ThemeSelection("global", "professional.dark"), rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(selection.ChangedTokens.ContainsKey("color.bg"), "global theme apply did not report changed tokens");
        var resolved = await rt.Themes.ResolveAsync("professional.light", rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(resolved.ThemeId == "professional.dark" && resolved.Tokens["color.bg"] == "#0f1115", "global theme did not propagate to token resolution");
        var windowTheme = await rt.Themes.ApplyAsync(new ThemeSelection("window", "professional.light"), rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(windowTheme.ChangedTokens.ContainsKey("color.bg"), "window theme override did not change tokens");
        var overridden = await rt.Themes.ResolveAsync("professional.dark", rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(overridden.ThemeId == "professional.light" && overridden.Tokens["color.bg"] == "#f7f8fb", "window override did not take precedence");
        var reset = await rt.Themes.ResetScopeAsync("window", rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(reset.ThemeId == "professional.dark", "reset did not restore the inherited global theme");
        var afterReset = await rt.Themes.ResolveAsync("professional.light", rt.OwnerScope, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterReset.ThemeId == "professional.dark", "reset did not restore inherited token resolution");

        var handler = new CounterCommandHandler();
        var descriptor = await rt.Commands.RegisterAsync(
            new CommandRegistration("verify.save", "Save document", "F-IFACE", "handler:verify.save", ["Ctrl+S"], ["document"], false, "command.invoke", "use"),
            handler,
            rt.OwnerContext).ConfigureAwait(false);
        Expect(descriptor.Available, "registered command was not available to its owner");
        var commandContext = new CommandContext("surface-verify", rt.Owner, rt.OwnerScope, new ResourceRef("verify-command-doc", rt.Owner.PrincipalId, "document"));
        var queried = await rt.Commands.QueryAsync(commandContext, rt.OwnerContext).ConfigureAwait(false);
        Expect(queried.Any(item => item.CommandId == "verify.save" && item.Available), "command query did not return the available command");
        var invoked = await rt.Commands.InvokeAsync("verify.save", commandContext, "{}", rt.OwnerContext).ConfigureAwait(false);
        Expect(invoked.Dispatch.Receipt.State == OperationState.Committed && handler.Calls == 1, "command invocation did not dispatch one handler once");
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-command-stranger", PrincipalKind.User, "Command Stranger", "command-stranger-pass").ConfigureAwait(false);
        var strangerContext = new CommandContext("surface-verify", stranger.Principal, stranger.Scope, new ResourceRef("verify-command-doc", rt.Owner.PrincipalId, "document"));
        var strangerQuery = await rt.Commands.QueryAsync(strangerContext, stranger).ConfigureAwait(false);
        Expect(strangerQuery.Any(item => item.CommandId == "verify.save" && !item.Available), "unpermitted principal saw an available command");
        await ExpectV10Async(() => rt.Commands.InvokeAsync("verify.save", strangerContext, "{}", stranger), "interface.command_unavailable", "unpermitted command invoke").ConfigureAwait(false);
        await rt.Commands.RegisterAsync(
            new CommandRegistration("verify.print", "Print document", "F-IFACE", "handler:verify.print", ["Ctrl+P"], ["document"], false, "command.invoke", "use"),
            new CounterCommandHandler(),
            rt.OwnerContext).ConfigureAwait(false);
        var conflict = await rt.Commands.RebindAsync("main", "verify.save", ["Ctrl+P"], rt.OwnerContext).ConfigureAwait(false);
        Expect(!conflict.Success && conflict.Conflicts.Contains("Ctrl+P:verify.print"), "shortcut conflict was not visible");
        var rebind = await rt.Commands.RebindAsync("main", "verify.save", ["Ctrl+Shift+S"], rt.OwnerContext).ConfigureAwait(false);
        Expect(rebind.Success && rebind.EffectiveBindings.Contains("Ctrl+Shift+S"), "shortcut rebind did not persist");
        var bindings = await rt.Commands.GetBindingsAsync("main", rt.OwnerContext).ConfigureAwait(false);
        Expect(bindings.Any(item => item.CommandId == "verify.save" && item.EffectiveBindings.Contains("Ctrl+Shift+S")), "effective bindings did not reflect the rebind");
        return "theme propagation/window override/inherited reset; one command handler; permission-aware availability; unpermitted invocation refused; shortcut conflicts visible and rebind persisted";
    }

    private async Task<string> NotificationsAccessibilityEditorUiAsync()
    {
        var rt = _runtime;
        var handler = new CounterNotificationHandler();
        var first = await rt.Notifications.PresentAsync(
            new NotificationRequest("verify.origin", rt.Owner.PrincipalId, "task", "normal", "Verify notification", "Body one", [new NotificationAction("open", "Open")], "verify-dedupe-1"),
            handler,
            rt.OwnerContext).ConfigureAwait(false);
        var duplicate = await rt.Notifications.PresentAsync(
            new NotificationRequest("verify.origin", rt.Owner.PrincipalId, "task", "normal", "Verify notification", "Body one", [new NotificationAction("open", "Open")], "verify-dedupe-1"),
            handler,
            rt.OwnerContext).ConfigureAwait(false);
        Expect(first.NotificationId == duplicate.NotificationId, "duplicate notification was presented again");
        var listed = await rt.Notifications.ListAsync(rt.Owner.PrincipalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(listed.Count(item => item.DedupeKey == "verify-dedupe-1") == 1, "notification dedupe produced multiple records");
        await rt.Notifications.DismissAsync(first.NotificationId, rt.OwnerContext).ConfigureAwait(false);
        var stale = await rt.Notifications.ActAsync(first.NotificationId, "open", rt.OwnerContext).ConfigureAwait(false);
        Expect(!stale.Accepted && stale.State == "stale" && handler.Calls == 0, "dismissed notification action was not fenced");
        var secret = await rt.Notifications.PresentAsync(
            new NotificationRequest("verify.origin", rt.Owner.PrincipalId, "security", "normal", "Verify secret", "classified body", [], "verify-dedupe-2", ContainsSecretPayload: true),
            null,
            rt.OwnerContext).ConfigureAwait(false);
        Expect(secret.Redacted && secret.Body == "[redacted]", "secret notification payload was not redacted");
        var review = await rt.Notifications.PresentAsync(
            new NotificationRequest("verify.origin", rt.Owner.PrincipalId, "task", "normal", "Verify review", "Body", [new NotificationAction("review", "Review", true)], "verify-dedupe-3"),
            handler,
            rt.OwnerContext).ConfigureAwait(false);
        var reviewResult = await rt.Notifications.ActAsync(review.NotificationId, "review", rt.OwnerContext).ConfigureAwait(false);
        Expect(reviewResult.State == "review_required" && handler.Calls == 0, "review-required notification action executed without review");
        var normal = await rt.Notifications.PresentAsync(
            new NotificationRequest("verify.origin", rt.Owner.PrincipalId, "task", "normal", "Verify action", "Body", [new NotificationAction("open", "Open")], "verify-dedupe-4"),
            handler,
            rt.OwnerContext).ConfigureAwait(false);
        var acted = await rt.Notifications.ActAsync(normal.NotificationId, "open", rt.OwnerContext).ConfigureAwait(false);
        Expect(acted.Accepted && acted.State == "actioned" && handler.Calls == 1, "current notification action did not execute once");

        var validTree = new SemanticNode("main", "Verify window", new Dictionary<string, string>(), [new SemanticNode("button", "Save", new Dictionary<string, string> { ["pressed"] = "false" }, [])]);
        var validReport = await rt.Accessibility.ValidateTreeAsync(validTree, rt.OwnerContext).ConfigureAwait(false);
        Expect(validReport.Valid && validReport.NodeCount == 2, "valid semantic tree failed validation");
        var invalidTree = new SemanticNode("main", "Verify window", new Dictionary<string, string>(), [new SemanticNode("button", "", new Dictionary<string, string>(), [])]);
        var invalidReport = await rt.Accessibility.ValidateTreeAsync(invalidTree, rt.OwnerContext).ConfigureAwait(false);
        Expect(!invalidReport.Valid && invalidReport.Issues.Count > 0, "missing accessible name was not reported");
        var focus = await rt.Accessibility.FocusAsync("verify-surface", "save-button", rt.OwnerContext).ConfigureAwait(false);
        Expect(focus.FocusedTarget == "save-button" && focus.FocusVisible, "focus ownership was not recorded");
        var announced = await rt.Accessibility.AnnounceAsync("verify-surface", "Document saved", "polite", rt.OwnerContext).ConfigureAwait(false);
        Expect(announced.LastAnnouncement == "Document saved", "live announcement was not recorded");
        await rt.Accessibility.SetReducedMotionAsync(true, rt.OwnerContext).ConfigureAwait(false);
        Expect(await rt.Accessibility.GetReducedMotionAsync(rt.OwnerContext).ConfigureAwait(false), "reduced motion preference was not persisted");

        var session = await rt.Editor.OpenAsync("verify-design-document", "9ui.document", rt.OwnerContext).ConfigureAwait(false);
        var visual = await rt.Editor.ApplyAsync(session.SessionId, new AuthoringCommand("visual.set", "node-1", "<Button label='Save'/>"), rt.OwnerContext).ConfigureAwait(false);
        var source = await rt.Editor.ApplyAsync(session.SessionId, new AuthoringCommand("source.set", "node-1", "<Button label='Save'/>"), rt.OwnerContext).ConfigureAwait(false);
        Expect(visual.Revision != source.Revision, "edits did not advance the single draft revision");
        var unsupported = await rt.Editor.ApplyAsync(session.SessionId, new AuthoringCommand("source.set", "node-2", "UNSUPPORTED <Widget/>"), rt.OwnerContext).ConfigureAwait(false);
        var preview = await rt.Editor.PreviewAsync(session.SessionId, "interactive", rt.OwnerContext).ConfigureAwait(false);
        Expect(preview.State == "invalid_source" && preview.Label.Contains("last_valid", StringComparison.Ordinal), "unsupported source construct was not preserved and labelled");
        await rt.Editor.UndoAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        var afterUndo = await rt.Editor.InspectAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterUndo.SourceByNode.Count == 1, "undo did not remove the source edit from the shared draft");
        await rt.Editor.RedoAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        var afterRedo = await rt.Editor.InspectAsync(session.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(afterRedo.SourceByNode.Count == 2, "redo did not restore the source edit");
        var save = await rt.Editor.SaveAsync(session.SessionId, afterRedo.Revision, rt.OwnerContext).ConfigureAwait(false);
        Expect(save.Committed, "shared editor draft was not saved");
        var reopened = await rt.Editor.OpenAsync("verify-design-document", "9ui.document", rt.OwnerContext).ConfigureAwait(false);
        var reopenedDoc = await rt.Editor.InspectAsync(reopened.SessionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(reopenedDoc.SourceByNode.ContainsKey("node-1") && reopenedDoc.SourceByNode.ContainsKey("node-2"), "reopened draft lost visual/source nodes");
        await ExpectV10Async(() => rt.Editor.SaveAsync(session.SessionId, "d-1", rt.OwnerContext), "interface.draft_conflict", "stale editor save").ConfigureAwait(false);

        var mounted = await rt.Ui.MountAsync(new UiNode("root", "9ui.stack", "10.1.0", new Dictionary<string, string> { ["role"] = "group", ["name"] = "Actions" }, [new UiNode("save", "9ui.button", "10.1.0", new Dictionary<string, string> { ["role"] = "button", ["name"] = "Save", ["state.disabled"] = "false" }, [])]), "haven", rt.OwnerContext).ConfigureAwait(false);
        var tree = await rt.Ui.InspectAsync(mounted.SurfaceId, rt.OwnerContext).ConfigureAwait(false);
        Expect(tree.Children.Count == 1 && tree.Children[0].Role == "button" && tree.Children[0].Name == "Save", "9UI semantic tree projection was incorrect");
        await rt.Ui.UnmountAsync(mounted.SurfaceId, "dispose", rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Ui.InspectAsync(mounted.SurfaceId, rt.OwnerContext), "interface.surface_not_found", "disposed 9UI surface").ConfigureAwait(false);
        return "notification dedupe/stale/review/redaction; accessibility tree/focus/announcement/reduced motion; one editor draft with shared undo/redo and unsupported-source preservation; 9UI mount/unmount semantics";
    }

    private async Task<string> SharedCuiWorkspacesAsync()
    {
        var rt = _runtime;
        var sharedBehaviours = new[] { "navigation", "controls", "menus", "permission-reviews", "saving-states", "recovery" };
        var definitions = new (string AppId, string Kind, string[] Zones, string ContentBackground, string ContentForeground, string ExtraKey, string ExtraValue, int TokenCount)[]
        {
            ("app.timeline", "timeline", ["time-ruler", "capture-clips", "playhead"], "#101418", "#e5e7eb", "clip.accent", "#f59e0b", 4),
            ("app.sheets", "spreadsheet", ["cell-grid", "formula-bar", "sheet-tabs"], "#ffffff", "#111827", "cell.gridline", "#d1d5db", 4),
            ("app.chat", "conversation", ["message-stream", "composer", "participant-list"], "#f8fafc", "#0f172a", "message.bubble", "#e2e8f0", 4),
            ("app.docs", "document", ["page-canvas", "paragraph-styles", "page-outline"], "#ffffff", "#1f2937", "page.margin", "#e5e7eb", 4)
        };
        var layoutKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            var view = await rt.SharedInterface.RegisterWorkspaceAsync(
                new WorkspaceLayoutRegistration(definition.AppId, definition.Kind, sharedBehaviours), rt.OwnerContext).ConfigureAwait(false);
            Expect(view.AppId == definition.AppId && view.WorkspaceKind == definition.Kind &&
                   view.SharedBehaviours.SequenceEqual(sharedBehaviours, StringComparer.Ordinal) &&
                   view.OwnedContentZones.SequenceEqual(definition.Zones, StringComparer.Ordinal) &&
                   view.LayoutKey == definition.Kind + ":" + string.Join("|", definition.Zones) &&
                   view.AppearanceTheme == "professional.dark" &&
                   view.ChromeTokens["color.bg"] == "#0f1115" &&
                   view.ContentTokens["content.background"] == definition.ContentBackground &&
                   view.ContentTokens["content.foreground"] == definition.ContentForeground &&
                   view.ContentTokens[definition.ExtraKey] == definition.ExtraValue &&
                   view.ContentTokens.Count == definition.TokenCount && view.ContentPreserved &&
                   layoutKeys.Add(view.LayoutKey),
                $"workspace {definition.AppId} did not retain shared 9UI behaviours, a distinct {definition.Kind} layout or chrome/content token separation");
        }

        Expect(layoutKeys.Count == 4, "timeline, spreadsheet, conversation and document did not remain distinct workspaces");
        var inspected = await rt.SharedInterface.InspectWorkspaceAsync("app.timeline", rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected.WorkspaceKind == "timeline" && inspected.LayoutKey == "timeline:time-ruler|capture-clips|playhead" &&
               inspected.AppearanceTheme == "professional.dark" && inspected.ContentPreserved,
            "workspace layout was not persisted for inspection");

        var applied = await rt.SharedInterface.ApplyAppearanceAsync("professional.light", rt.OwnerContext).ConfigureAwait(false);
        Expect(applied.ThemeId == "professional.light" &&
               applied.UpdatedSharedBehaviours.SequenceEqual(sharedBehaviours, StringComparer.Ordinal) &&
               applied.PreservedWorkspaceKinds.SequenceEqual(["timeline", "spreadsheet", "conversation", "document"], StringComparer.Ordinal) &&
               applied.PreservedContentZones == 12 && applied.ContentPreserved,
            "shared appearance change did not update shared 9UI behaviour or preserve all workspace kinds/content zones");

        foreach (var definition in definitions)
        {
            var view = await rt.SharedInterface.InspectWorkspaceAsync(definition.AppId, rt.OwnerContext).ConfigureAwait(false);
            Expect(view.AppearanceTheme == "professional.light" &&
                   view.ChromeTokens["color.bg"] == "#f7f8fb" &&
                   view.ChromeTokens["color.surface"] == "#ffffff" &&
                   view.SharedBehaviours.SequenceEqual(sharedBehaviours, StringComparer.Ordinal) &&
                   view.OwnedContentZones.SequenceEqual(definition.Zones, StringComparer.Ordinal) &&
                   view.LayoutKey == definition.Kind + ":" + string.Join("|", definition.Zones) &&
                   view.ContentTokens["content.background"] == definition.ContentBackground &&
                   view.ContentTokens["content.foreground"] == definition.ContentForeground &&
                   view.ContentTokens[definition.ExtraKey] == definition.ExtraValue &&
                   view.ContentTokens.Count == definition.TokenCount && view.ContentPreserved,
                $"shared appearance change altered content/layout for {definition.AppId} or did not update surrounding chrome");
        }

        await ExpectV10Async(
            () => rt.SharedInterface.RegisterWorkspaceAsync(
                new WorkspaceLayoutRegistration("app.invalid-kind", "canvas", sharedBehaviours), rt.OwnerContext),
            "interface.workspace_kind_invalid", "workspace registration with an undeclared kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharedInterface.RegisterWorkspaceAsync(
                new WorkspaceLayoutRegistration("app.partial-behaviours", "document", ["navigation", "controls"]), rt.OwnerContext),
            "interface.shared_behaviour_required", "workspace registration missing shared 9UI behaviours").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharedInterface.RegisterWorkspaceAsync(
                new WorkspaceLayoutRegistration("app.docs", "document", sharedBehaviours), rt.OwnerContext),
            "interface.workspace_exists", "duplicate workspace registration").ConfigureAwait(false);

        return "timeline/spreadsheet/conversation/document keep distinct layouts/content zones/content tokens; all use the same shared 9UI navigation/controls/menus/permission-reviews/saving-states/recovery; shared appearance change updates surrounding chrome tokens while preserving authored content tokens/zones/layouts; invalid kinds, missing shared behaviours and duplicate registration refused";
    }

    private async Task<string> ThreadGoalCheckpointAsync()
    {
        var rt = _runtime;
        var thread = await rt.Threads.CreateThreadAsync(new CreateThreadRequest("Verify thread continuity", ThreadMode.Agent, "profile-1", "engine-1", "provider-1"), rt.OwnerContext).ConfigureAwait(false);
        var run = await rt.Threads.SubmitTurnAsync(thread.ThreadId, "Investigate the verification workflow", "profile-1", "engine-1", "provider-1", "route-1", rt.OwnerContext).ConfigureAwait(false);
        await rt.Threads.CloseViewAsync(thread.ThreadId, rt.OwnerContext).ConfigureAwait(false);
        var reopened = await V10Runtime.CreateAsync(rt.DataDirectory, _ownerPassword).ConfigureAwait(false);
        var resumed = await reopened.Threads.ResumeThreadAsync(thread.ThreadId, reopened.OwnerContext).ConfigureAwait(false);
        Expect(resumed.ThreadId == thread.ThreadId && resumed.State == "active", "ThreadID or resume state changed after view close/reopen");
        var persistedRun = await reopened.Threads.GetRunAsync(run.RunId, reopened.OwnerContext).ConfigureAwait(false);
        Expect(persistedRun.State == RunState.Running && persistedRun.ThreadId == thread.ThreadId, "Run did not survive process reopen");
        var updated = await rt.Threads.UpdateParticipantAsync(thread.ThreadId, new ParticipantUpdate(Mode: ThreadMode.Agent, ModelProfileId: "profile-2", EngineId: "engine-2", ProviderId: "provider-2"), rt.OwnerContext).ConfigureAwait(false);
        Expect(updated.ThreadId == thread.ThreadId && updated.ModelProfileId == "profile-2", "model/provider change changed ThreadID");
        var childParticipant = new ThreadParticipant("verify-child-agent", "delegated_agent", new PrincipalRef("agent:verify-child", PrincipalKind.Agent), "v1", new Scope("local", "main", "agent:verify-child"), thread.ThreadId);
        var child = await rt.Threads.DelegateAsync(run.RunId, new DelegationRequest(childParticipant, "Scoped child objective"), rt.OwnerContext).ConfigureAwait(false);
        Expect(child.AttemptOf == run.RunId && child.ThreadId == thread.ThreadId, "delegated child was not a scoped execution of the same Thread");
        var corrected = await rt.Threads.CorrectRunAsync(run.RunId, "Use the verified transport", rt.OwnerContext).ConfigureAwait(false);
        Expect(corrected.Corrections?.Count == 1, "correction did not append to Run history");
        var completedRun = await rt.Threads.TransitionRunAsync(run.RunId, RunState.Completed, "verification complete", rt.OwnerContext).ConfigureAwait(false);
        Expect(completedRun.State == RunState.Completed && completedRun.EndedAt is not null, "Run did not complete");

        var goal = await rt.Goals.CreateAsync(thread.ThreadId, "Verify goal completion", ["evidence recorded", "checks passed"], null, 1, rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Goals.CompleteAsync(goal.GoalId, ["evidence-1"], ["checks passed"], rt.OwnerContext), "intel.goal_incomplete", "incomplete goal").ConfigureAwait(false);
        var progress = await rt.Goals.EvaluateProgressAsync(goal.GoalId, ["evidence-1"], ["evidence recorded"], rt.OwnerContext).ConfigureAwait(false);
        Expect(!progress.ConditionsMet && progress.UnmetConditions.Contains("checks passed"), "progress did not report the unmet condition");
        var completedGoal = await rt.Goals.CompleteAsync(goal.GoalId, ["evidence-1"], ["evidence recorded", "checks passed"], rt.OwnerContext).ConfigureAwait(false);
        Expect(completedGoal.State == GoalState.Completed && completedGoal.EvidenceRefs.Contains("evidence-1"), "goal completion did not record evidence");

        var snapshot = await rt.Context.AssembleAsync(thread.ThreadId, run.RunId, ["hello"], [], ["source-1"], 4096, 1, rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Context.CompressAsync(snapshot.SnapshotId, ["summary"], failForTest: true, rt.OwnerContext), "intel.context_compression_failed", "failed context compression").ConfigureAwait(false);
        var prior = await rt.Context.InspectAsync(snapshot.SnapshotId, rt.OwnerContext).ConfigureAwait(false);
        Expect(prior.CompressionState == "assembled" && prior.Messages.Contains("hello"), "failed compression replaced the prior snapshot");
        var compressed = await rt.Context.CompressAsync(snapshot.SnapshotId, ["summary"], failForTest: false, rt.OwnerContext).ConfigureAwait(false);
        Expect(compressed.CompressionState.StartsWith("compressed", StringComparison.Ordinal), "compression did not produce a labelled derived snapshot");

        var externalTarget = new ResourceRef("checkpoint-external", rt.Owner.PrincipalId, "document");
        var approval = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "test.external", "10.1.0", [externalTarget], ["1"], rt.OwnerScope, "Checkpoint effect", ApprovalRisk.Medium, "cp-hash"),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.DecideApprovalAsync(approval.ApprovalId, true, null, rt.OwnerContext).ConfigureAwait(false);
        var effectOperation = new OperationEnvelope("cp-effect-op", rt.Owner, "tools.get_current_time", "10.1.0", new ResourceRef("effect-target", "F-INTEL", "tool"), null, rt.OwnerScope, EffectClass.Pure, "cp-effect-1", null, "{}", "checkpoint effect", RiskClass.Low, rt.OwnerSession.SessionId);
        var effect = await rt.Operations.ExecuteAsync(effectOperation, "{}", new CountingOperationHandler(), rt.OwnerContext).ConfigureAwait(false);
        Expect(effect.Receipt.State == OperationState.Committed, "checkpoint effect operation did not commit");
        var checkpoint = await rt.TaskRegister.CaptureAsync(
            new TaskCheckpointInput(thread.ThreadId, goal.GoalId, run.RunId, run.Attempt, "Verify durable task", ["decision"], ["constraint"], ["open-question"], ["source-1"], [approval.ApprovalId], [], ["cp-effect-1"], ["unknown-1"], [], "route-1", "verification"),
            rt.OwnerContext).ConfigureAwait(false);
        var verified = await rt.TaskRegister.VerifyAsync(checkpoint.CheckpointId, rt.OwnerContext).ConfigureAwait(false);
        Expect(verified.Valid && verified.PendingEffectIds.Count == 0, $"checkpoint verification failed: {verified.Reason}; pending {string.Join(",", verified.PendingEffectIds)}");
        var restoredCheckpoint = await rt.TaskRegister.RestoreAsync(checkpoint.CheckpointId, rt.OwnerContext).ConfigureAwait(false);
        Expect(restoredCheckpoint.State == "restored" && restoredCheckpoint.ConfirmedEffects.Contains("cp-effect-1") && !restoredCheckpoint.PendingEffects.Contains("cp-effect-1"), "checkpoint restore did not reconcile the confirmed effect by operation ID");
        Expect(restoredCheckpoint.UnknownEffects.Contains("unknown-1"), "unknown effect was silently discarded");
        var approvalOperation = new OperationEnvelope("cp-approval-op", rt.Owner, "test.external", "10.1.0", externalTarget, "1", rt.OwnerScope, EffectClass.ExternalIrreversible, "cp-approval-idem", approval.ApprovalId, "cp-hash", "checkpoint effect", RiskClass.High, rt.OwnerSession.SessionId);
        var invalidated = await rt.Permissions.ValidateApprovalAsync(approval.ApprovalId, approvalOperation, rt.OwnerContext).ConfigureAwait(false);
        Expect(!invalidated.Valid && invalidated.Reason == "approval_state:Expired", $"stale approval was not invalidated on restore: {invalidated.Reason}");
        var contextRestore = await rt.Context.RestoreAsync(checkpoint.CheckpointId, rt.OwnerContext).ConfigureAwait(false);
        Expect(contextRestore.Restored, "context restore did not accept the verified checkpoint");
        return "ThreadID stable across reopen/mode/model changes; delegated child scoped; goals require evidence; failed compression retained prior snapshot; checkpoint invalidated stale approval and reconciled confirmed effect without replaying it";
    }

    private async Task<string> UserDirectionAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var threadId = "verify-direction-thread";
        var docRef = new ResourceRef("verify-direction-doc", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docRef, "Direction document", "document", "1.0.0", "document", Classification.Private, "direction content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-direction-stranger", PrincipalKind.User, "Direction Stranger", "direction-stranger-pass").ConfigureAwait(false);
        var before = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(stranger.Principal, stranger.SessionId, "resource.read", "10.1.0", docRef, stranger.Scope, ["read"], EffectClass.LocalRead),
            stranger).ConfigureAwait(false);
        Expect(before.Kind == PolicyDecisionKind.Deny, "test precondition failed: stranger could already read the document");

        var started = await rt.UserDirection.StartAsync(
            new UserDirectionStartRequest(threadId, "Complete the V10 parity slice", ["Keep all existing tests passing"], "Plan"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(started.ThreadId == threadId && started.PrincipalId == owner &&
               started.Objective == "Complete the V10 parity slice" &&
               started.Instructions.SequenceEqual(["Keep all existing tests passing"], StringComparer.Ordinal) &&
               started.Control == "Plan" && started.AgentState == "running" &&
               started.PendingReviews.Count == 0 && started.LastReviewDecision is null &&
               !started.CreatedAccountGrant,
            "user direction did not retain the inspectable objective, instructions and control");
        var inspected = await rt.UserDirection.InspectAsync(threadId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected.Objective == started.Objective &&
               inspected.Instructions.SequenceEqual(started.Instructions, StringComparer.Ordinal) &&
               inspected.Control == "Plan" && inspected.AgentState == "running",
            "current objective and instructions were not inspectable");

        var autonomous = await rt.UserDirection.ChangeControlAsync(threadId, "Autonomous", rt.OwnerContext).ConfigureAwait(false);
        Expect(autonomous.Control == "Autonomous" && autonomous.Objective == started.Objective &&
               autonomous.Instructions.SequenceEqual(["Keep all existing tests passing"], StringComparer.Ordinal) &&
               !autonomous.CreatedAccountGrant && autonomous.AgentState == "running",
            "changing Control did not keep instructions attached or claimed to create an account grant");
        var after = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(stranger.Principal, stranger.SessionId, "resource.read", "10.1.0", docRef, stranger.Scope, ["read"], EffectClass.LocalRead),
            stranger).ConfigureAwait(false);
        Expect(after.Kind == PolicyDecisionKind.Deny,
            "choosing a Control created an account grant or widened another principal's permission");
        await ExpectV10Async(
            () => rt.UserDirection.ChangeControlAsync(threadId, "Always allow", rt.OwnerContext),
            "direction.control_invalid", "choosing an undeclared Control").ConfigureAwait(false);

        var paused = await rt.UserDirection.InterveneAsync(threadId, new UserInterventionRequest("pause"), rt.OwnerContext).ConfigureAwait(false);
        Expect(paused.AgentState == "paused" && paused.Objective == started.Objective &&
               paused.Control == "Autonomous" &&
               paused.Instructions.SequenceEqual(["Keep all existing tests passing"], StringComparer.Ordinal),
            "user pause intervention did not pause the agent or retain instructions/objective");
        var resumed = await rt.UserDirection.InterveneAsync(threadId, new UserInterventionRequest("resume"), rt.OwnerContext).ConfigureAwait(false);
        Expect(resumed.AgentState == "running", "user resume intervention did not resume the agent");
        var redirected = await rt.UserDirection.InterveneAsync(
            threadId, new UserInterventionRequest("redirect", "Preserve the user's notes"), rt.OwnerContext).ConfigureAwait(false);
        Expect(redirected.AgentState == "running" && redirected.Objective == started.Objective &&
               redirected.Instructions.SequenceEqual(["Keep all existing tests passing", "Preserve the user's notes"], StringComparer.Ordinal),
            "redirect did not attach the clear instruction while retaining earlier instructions and objective");
        await ExpectV10Async(
            () => rt.UserDirection.InterveneAsync(threadId, new UserInterventionRequest("delete"), rt.OwnerContext),
            "direction.action_invalid", "unsupported user intervention action").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UserDirection.InterveneAsync(threadId, new UserInterventionRequest("redirect"), rt.OwnerContext),
            "direction.instruction_required", "redirect without a clear instruction").ConfigureAwait(false);

        var pendingReview = await rt.UserDirection.RequestReviewAsync(threadId,
            new SignificantEffectReviewRequest("verify-direction-publish", "Publish the artifact", "resource.write"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(pendingReview.AgentState == "waiting-approval" &&
               pendingReview.PendingReviews.Count == 1 &&
               pendingReview.PendingReviews[0].EffectId == "verify-direction-publish" &&
               pendingReview.PendingReviews[0].Description == "Publish the artifact" &&
               pendingReview.PendingReviews[0].PermissionBoundary == "resource.write" &&
               pendingReview.PendingReviews[0].State == "pending-review" &&
               pendingReview.PendingReviews[0].Decision is null &&
               pendingReview.LastReviewDecision is null && !pendingReview.CreatedAccountGrant &&
               pendingReview.Instructions.SequenceEqual(redirected.Instructions, StringComparer.Ordinal),
            "significant effect did not wait for review before the permission boundary");
        var approved = await rt.UserDirection.DecideReviewAsync(threadId, "verify-direction-publish", approve: true, rt.OwnerContext).ConfigureAwait(false);
        Expect(approved.AgentState == "running" && approved.PendingReviews.Count == 0 &&
               approved.LastReviewDecision == "approved" &&
               approved.Objective == started.Objective &&
               approved.Instructions.SequenceEqual(redirected.Instructions, StringComparer.Ordinal) &&
               approved.Control == "Autonomous" && !approved.CreatedAccountGrant,
            "approving the significant-effect review did not resume with instructions/objective retained");

        var deniedReviewRequest = await rt.UserDirection.RequestReviewAsync(threadId,
            new SignificantEffectReviewRequest("verify-direction-delete", "Delete the shared artifact", "external.effect"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(deniedReviewRequest.AgentState == "waiting-approval" &&
               deniedReviewRequest.PendingReviews.Count == 1 &&
               deniedReviewRequest.PendingReviews[0].PermissionBoundary == "external.effect",
            "second significant effect did not wait for review");
        var deniedReview = await rt.UserDirection.DecideReviewAsync(threadId, "verify-direction-delete", approve: false, rt.OwnerContext).ConfigureAwait(false);
        Expect(deniedReview.AgentState == "paused" && deniedReview.PendingReviews.Count == 0 &&
               deniedReview.LastReviewDecision == "denied" &&
               deniedReview.Instructions.SequenceEqual(redirected.Instructions, StringComparer.Ordinal),
            "denying the significant-effect review did not pause the agent or retain instructions");
        var finalInspect = await rt.UserDirection.InspectAsync(threadId, rt.OwnerContext).ConfigureAwait(false);
        Expect(finalInspect.Objective == started.Objective &&
               finalInspect.Instructions.SequenceEqual(redirected.Instructions, StringComparer.Ordinal) &&
               finalInspect.Control == "Autonomous" && finalInspect.AgentState == "paused" &&
               finalInspect.PendingReviews.Count == 0 && finalInspect.LastReviewDecision == "denied",
            "user direction state/objective/instructions/review outcome were not persisted");

        await ExpectV10Async(
            () => rt.UserDirection.InspectAsync(threadId, stranger),
            "direction.permission_denied", "another principal inspecting the directed task").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UserDirection.StartAsync(new UserDirectionStartRequest("verify-direction-denied", "Denied objective", ["Denied"], "Plan"), stranger),
            "info.permission_denied", "unpermitted user direction start").ConfigureAwait(false);

        return "user can inspect objective and clear instructions; pause/resume/redirect/stop interventions attach instructions; significant effects wait for review before the permission boundary and approve resumes / deny pauses; Control changes keep instructions attached and create no account grant or permission widening; invalid actions/controls and foreign access are refused";
    }

    private async Task<string> SharedAgentIdentitiesAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var source = new ResourceRef("verify-shared-agent-source", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source, "Shared agent source", "document", "1.0.0", "document", Classification.Private, "shared source content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var entryPoints = new[] { "Home", "Spaces", "Editor", "AI Studio" };

        var assistant = await rt.SharedAgents.RegisterAssistantAsync(
            new AssistantRegistrationRequest("assistant-verify-1", "Verify Assistant", "config v1", [source], ["conv-1"]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(assistant.EntityId == "assistant-verify-1" && assistant.Kind == "assistant" &&
               assistant.OwnerPrincipalId == owner && assistant.EntryPoint == "Registration" &&
               assistant.DisplayName == "Verify Assistant" && assistant.Configuration == "config v1" &&
               assistant.Definition is null && assistant.Sources.SequenceEqual([source]) &&
               assistant.Conversations.SequenceEqual(["conv-1"], StringComparer.Ordinal) &&
               assistant.GrantIds.Count == 1 && assistant.ParentThreadId is null &&
               !assistant.ParentTaskParticipant && !assistant.Cloned,
            "assistant registration did not retain persistent identity, configuration, conversations, sources and grants");
        var assistantGrantId = assistant.GrantIds[0];
        foreach (var entryPoint in entryPoints)
        {
            var view = await rt.SharedAgents.OpenAssistantAsync("assistant-verify-1", entryPoint, rt.OwnerContext).ConfigureAwait(false);
            Expect(view.EntityId == assistant.EntityId && view.Kind == "assistant" &&
                   view.OwnerPrincipalId == owner && view.EntryPoint == entryPoint &&
                   view.DisplayName == "Verify Assistant" && view.Configuration == "config v1" &&
                   view.Conversations.SequenceEqual(["conv-1"], StringComparer.Ordinal) &&
                   view.Sources.SequenceEqual([source]) &&
                   view.GrantIds.SequenceEqual([assistantGrantId], StringComparer.Ordinal) &&
                   !view.Cloned,
                $"opening the assistant from {entryPoint} cloned it or changed identity/configuration/conversations/resources/grants");
        }

        var assistantPrincipal = new PrincipalRef("assistant-verify-1", PrincipalKind.Agent);
        var assistantCtx = RequestContext.For(assistantPrincipal,
            new Scope(rt.OwnerScope.TenantId, rt.OwnerScope.WorkspaceId, assistantPrincipal.PrincipalId));
        var assistantRead = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(assistantPrincipal, null, "resource.read", "10.1.0", source, assistantCtx.Scope, ["read"], EffectClass.LocalRead),
            assistantCtx).ConfigureAwait(false);
        var assistantSnapshot = await rt.Permissions.DescribeEffectiveAsync(
            assistantPrincipal, "resource.read", source, assistantCtx).ConfigureAwait(false);
        var assistantWrite = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(assistantPrincipal, null, "resource.write", "10.1.0", source, assistantCtx.Scope, ["write"], EffectClass.LocalWrite),
            assistantCtx).ConfigureAwait(false);
        Expect(assistantRead.Kind == PolicyDecisionKind.Allow &&
               assistantSnapshot.EffectiveScopes.SequenceEqual(["read"], StringComparer.Ordinal) &&
               assistantSnapshot.AppliedGrantIds.Contains(assistantGrantId) &&
               assistantWrite.Kind == PolicyDecisionKind.Deny,
            "assistant did not use its same scoped resource grant across entry points");

        var configured = await rt.SharedAgents.ConfigureAssistantAsync("assistant-verify-1", "config v2", rt.OwnerContext).ConfigureAwait(false);
        Expect(configured.EntityId == "assistant-verify-1" && configured.Configuration == "config v2" &&
               configured.Conversations.SequenceEqual(["conv-1"], StringComparer.Ordinal) &&
               configured.Sources.SequenceEqual([source]) &&
               configured.GrantIds.SequenceEqual([assistantGrantId], StringComparer.Ordinal) && !configured.Cloned,
            "configuring the assistant changed identity/conversations/sources/grants or cloned it");
        var attached = await rt.SharedAgents.AttachConversationAsync("assistant-verify-1", "conv-2", rt.OwnerContext).ConfigureAwait(false);
        Expect(attached.Conversations.SequenceEqual(["conv-1", "conv-2"], StringComparer.Ordinal) &&
               attached.EntityId == "assistant-verify-1" && attached.Configuration == "config v2" &&
               attached.GrantIds.SequenceEqual([assistantGrantId], StringComparer.Ordinal) && !attached.Cloned,
            "attaching a conversation did not retain identity/configuration/resources/grants");
        var assistantAfter = await rt.SharedAgents.OpenAssistantAsync("assistant-verify-1", "AI Studio", rt.OwnerContext).ConfigureAwait(false);
        Expect(assistantAfter.EntityId == "assistant-verify-1" && assistantAfter.Configuration == "config v2" &&
               assistantAfter.Conversations.SequenceEqual(["conv-1", "conv-2"], StringComparer.Ordinal) &&
               assistantAfter.Sources.SequenceEqual([source]) &&
               assistantAfter.GrantIds.SequenceEqual([assistantGrantId], StringComparer.Ordinal) &&
               assistantAfter.EntryPoint == "AI Studio" && !assistantAfter.Cloned,
            "configured assistant conversations/identity/grants were not the same from another entry point");

        var specialist = await rt.SharedAgents.RegisterSpecialistAsync(
            new SpecialistRegistrationRequest("specialist-verify-1", "Verify Specialist", "reusable definition v1", [source]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(specialist.EntityId == "specialist-verify-1" && specialist.Kind == "specialist" &&
               specialist.OwnerPrincipalId == owner && specialist.EntryPoint == "Registration" &&
               specialist.DisplayName == "Verify Specialist" &&
               specialist.Definition == "reusable definition v1" &&
               specialist.Sources.SequenceEqual([source]) &&
               specialist.Conversations.Count == 0 && specialist.GrantIds.Count == 1 &&
               specialist.ParentThreadId is null && !specialist.ParentTaskParticipant && !specialist.Cloned,
            "specialist registration did not retain its reusable definition and scoped sources");
        var specialistGrantId = specialist.GrantIds[0];
        foreach (var entryPoint in new[] { "Home", "Editor", "AI Studio" })
        {
            var view = await rt.SharedAgents.OpenSpecialistAsync("specialist-verify-1", entryPoint, rt.OwnerContext).ConfigureAwait(false);
            Expect(view.EntityId == specialist.EntityId && view.Kind == "specialist" &&
                   view.EntryPoint == entryPoint && view.Definition == "reusable definition v1" &&
                   view.Sources.SequenceEqual([source]) &&
                   view.GrantIds.SequenceEqual([specialistGrantId], StringComparer.Ordinal) && !view.Cloned,
                $"opening the specialist from {entryPoint} cloned it or changed its definition/sources/grants");
        }

        await ExpectV10Async(
            () => rt.SharedAgents.RegisterSpecialistAsync(
                new SpecialistRegistrationRequest("specialist-empty", "Empty Specialist", "definition", []), rt.OwnerContext),
            "agent.sources_required", "specialist registration without scoped sources").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharedAgents.OpenAssistantAsync("assistant-verify-1", "Floating", rt.OwnerContext),
            "agent.entry_point_invalid", "assistant opened from an undeclared entry point").ConfigureAwait(false);

        var parentThread = await rt.Threads.CreateThreadAsync(
            new CreateThreadRequest("Verify parent task", ThreadMode.Agent), rt.OwnerContext).ConfigureAwait(false);
        var delegated = await rt.SharedAgents.DelegateAgentAsync(
            new DelegatedAgentRegistrationRequest("delegated-verify-1", parentThread.ThreadId, "Delegated Helper", [source]),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(delegated.EntityId == "delegated-verify-1" && delegated.Kind == "delegated-agent" &&
               delegated.OwnerPrincipalId == owner && delegated.EntryPoint == "ParentTask" &&
               delegated.DisplayName == "Delegated Helper" && delegated.Definition is null &&
               delegated.Sources.SequenceEqual([source]) &&
               delegated.ParentThreadId == parentThread.ThreadId &&
               delegated.ParentTaskParticipant && delegated.GrantIds.Count == 1 && !delegated.Cloned,
            "temporary delegated agent did not remain a participant in its parent task with scoped resources/grants");
        var delegatedGrantId = delegated.GrantIds[0];
        var parentAfterDelegate = await rt.Threads.GetThreadAsync(parentThread.ThreadId, rt.OwnerContext).ConfigureAwait(false);
        Expect(parentAfterDelegate.Participants.Count(item => item.ParticipantId == "delegated-verify-1") == 1 &&
               parentAfterDelegate.Participants.Single(item => item.ParticipantId == "delegated-verify-1").Kind == "delegated_agent" &&
               parentAfterDelegate.Participants.Single(item => item.ParticipantId == "delegated-verify-1").Principal.PrincipalId == "delegated-verify-1",
            "delegated agent was not added as a participant of its parent task");
        foreach (var entryPoint in new[] { "Home", "Spaces", "Editor", "AI Studio" })
        {
            var view = await rt.SharedAgents.OpenDelegatedAgentAsync("delegated-verify-1", entryPoint, rt.OwnerContext).ConfigureAwait(false);
            Expect(view.EntityId == delegated.EntityId && view.Kind == "delegated-agent" &&
                   view.EntryPoint == entryPoint && view.ParentThreadId == parentThread.ThreadId &&
                   view.ParentTaskParticipant && view.Sources.SequenceEqual([source]) &&
                   view.GrantIds.SequenceEqual([delegatedGrantId], StringComparer.Ordinal) && !view.Cloned,
                $"opening the delegated agent from {entryPoint} cloned it or changed parent/resources/grants");
        }

        var parentAfterEntries = await rt.Threads.GetThreadAsync(parentThread.ThreadId, rt.OwnerContext).ConfigureAwait(false);
        Expect(parentAfterEntries.Participants.Count(item => item.ParticipantId == "delegated-verify-1") == 1 &&
               parentAfterEntries.Participants.Count == 2,
            "opening delegated agent entry points cloned the agent participant or altered parent task membership");
        var delegatedPrincipal = new PrincipalRef("delegated-verify-1", PrincipalKind.Agent);
        var delegatedCtx = RequestContext.For(delegatedPrincipal,
            new Scope(rt.OwnerScope.TenantId, rt.OwnerScope.WorkspaceId, delegatedPrincipal.PrincipalId));
        var delegatedRead = await rt.Permissions.EvaluateAsync(
            new AuthorizationRequest(delegatedPrincipal, null, "resource.read", "10.1.0", source, delegatedCtx.Scope, ["read"], EffectClass.LocalRead),
            delegatedCtx).ConfigureAwait(false);
        var delegatedSnapshot = await rt.Permissions.DescribeEffectiveAsync(
            delegatedPrincipal, "resource.read", source, delegatedCtx).ConfigureAwait(false);
        Expect(delegatedRead.Kind == PolicyDecisionKind.Allow &&
               delegatedSnapshot.EffectiveScopes.SequenceEqual(["read"], StringComparer.Ordinal) &&
               delegatedSnapshot.AppliedGrantIds.Contains(delegatedGrantId),
            "delegated agent did not use its same Guardian read grant on its scoped source");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-shared-agent-stranger", PrincipalKind.User, "Shared Agent Stranger", "shared-agent-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharedAgents.ConfigureAssistantAsync("assistant-verify-1", "stolen config", stranger),
            "agent.permission_denied", "another principal configuring the assistant").ConfigureAwait(false);

        return "assistant retains persistent identity/configuration/conversations/sources/grants across Home/Spaces/Editor/AI Studio with no clone; configure and attach conversation keep the same identity/grants and persist across entry points; specialist retains reusable definition/scoped sources/grants across entry points; delegated agent joins its parent task as a participant and uses its scoped grant across entry points without cloning; invalid entry point/sources/foreign configuration refused";
    }

    private async Task<string> TaskContinuationAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        var member = await rt.RegisterAndAuthenticateAsync("user:verify-continuation-member", PrincipalKind.User, "Continuation Member", "continuation-member-pass").ConfigureAwait(false);
        var allowedSource = new ResourceRef("verify-continuation-allowed", owner, "document");
        var deniedSource = new ResourceRef("verify-continuation-denied", owner, "document");
        foreach (var source in new[] { allowedSource, deniedSource })
        {
            await rt.Resources.RegisterAsync(
                new RegisterResourceRequest(source, "Continuation source " + source.ResourceId, "document", "1.0.0", "document", Classification.Private, "source content", null, null),
                rt.OwnerContext).ConfigureAwait(false);
        }

        await rt.Permissions.IssueGrantAsync(
            new GrantInput(member.Principal.PrincipalId, "resource.read", $"{owner}/document/{allowedSource.ResourceId}", ["read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var operationTarget = new ResourceRef("verify-continuation-op-target", owner, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(operationTarget, "Continuation operation target", "document", "1.0.0", "document", Classification.Private, "op target content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var opHandler = new CountingOperationHandler();
        var confirmedEnvelope = new OperationEnvelope("verify-continuation-confirmed-op", rt.Owner, "resource.write", "10.1.0",
            operationTarget, "1", rt.OwnerScope, EffectClass.LocalWrite, "verify-continuation-confirmed-op", null,
            "continuation-params", "continuation", RiskClass.Medium, rt.OwnerSession.SessionId, "verify-continuation");
        var dispatched = await rt.Operations.ExecuteAsync(confirmedEnvelope, "args", opHandler, rt.OwnerContext).ConfigureAwait(false);
        Expect(dispatched.Receipt.State == OperationState.Committed && opHandler.Calls == 1,
            "test precondition failed: confirmed continuation operation did not commit");

        var decisions = new[] { "Use the shared layout", "Keep local drafts" };
        var questions = new[] { "Should the recovery banner remain visible?" };
        var approvals = new[] { "approval-continuation-1" };
        var effects = new[] { "confirmed:resource.write:" + operationTarget.IdentityKey + "@1" };
        var started = await rt.TaskContinuations.StartAsync(
            new TaskContinuationRequest("verify-continuation-task", "Finish the continuation slice", decisions, questions,
                [allowedSource, deniedSource], approvals, effects,
                ["verify-continuation-confirmed-op", "verify-continuation-unknown-op"]),
            member).ConfigureAwait(false);
        Expect(started.TaskId == "verify-continuation-task" && started.PrincipalId == member.Principal.PrincipalId &&
               started.Objective == "Finish the continuation slice" && started.State == "active" &&
               started.AcceptedDecisions.SequenceEqual(decisions, StringComparer.Ordinal) &&
               started.OutstandingQuestions.SequenceEqual(questions, StringComparer.Ordinal) &&
               started.SourceReferences.SequenceEqual([allowedSource, deniedSource]) &&
               started.ApprovalRefs.SequenceEqual(approvals, StringComparer.Ordinal) &&
               started.ConfirmedEffects.SequenceEqual(effects, StringComparer.Ordinal) &&
               started.ActionLog.SequenceEqual(["verify-continuation-confirmed-op", "verify-continuation-unknown-op"], StringComparer.Ordinal),
            "task start did not retain objective, decisions, questions, sources, approvals, confirmed effects and action log");

        var compacted = await rt.TaskContinuations.CompactAsync("verify-continuation-task", member).ConfigureAwait(false);
        Expect(compacted.State == "compacted" && compacted.Objective == started.Objective &&
               compacted.AcceptedDecisions.SequenceEqual(decisions, StringComparer.Ordinal) &&
               compacted.OutstandingQuestions.SequenceEqual(questions, StringComparer.Ordinal) &&
               compacted.SourceReferences.SequenceEqual([allowedSource, deniedSource]) &&
               compacted.ApprovalRefs.SequenceEqual(approvals, StringComparer.Ordinal) &&
               compacted.ConfirmedEffects.SequenceEqual(effects, StringComparer.Ordinal) &&
               compacted.ActionLog.SequenceEqual(started.ActionLog, StringComparer.Ordinal),
            "compaction did not retain objective/decisions/questions/sources/approvals/effects/action log");

        var resumed = await rt.TaskContinuations.ResumeAsync("verify-continuation-task",
            [allowedSource, deniedSource], ["verify-continuation-confirmed-op", "verify-continuation-unknown-op"], member).ConfigureAwait(false);
        Expect(resumed.Outcome == "resumed" && resumed.State.State == "resumed" &&
               resumed.State.Objective == started.Objective &&
               resumed.State.AcceptedDecisions.SequenceEqual(decisions, StringComparer.Ordinal) &&
               resumed.State.OutstandingQuestions.SequenceEqual(questions, StringComparer.Ordinal) &&
               resumed.State.SourceReferences.SequenceEqual([allowedSource, deniedSource]) &&
               resumed.State.ApprovalRefs.SequenceEqual(approvals, StringComparer.Ordinal) &&
               resumed.State.ConfirmedEffects.SequenceEqual(effects, StringComparer.Ordinal) &&
               resumed.State.ActionLog.SequenceEqual(started.ActionLog, StringComparer.Ordinal) &&
               resumed.RetrievedSources.SequenceEqual([allowedSource]) &&
               !resumed.RetrievedSources.Contains(deniedSource) &&
               resumed.ReconciledOperations.SequenceEqual(["verify-continuation-confirmed-op", "verify-continuation-unknown-op"], StringComparer.Ordinal) &&
               resumed.SkippedConfirmedOperations.SequenceEqual(["verify-continuation-confirmed-op"], StringComparer.Ordinal) &&
               resumed.RetriedOperations.SequenceEqual(["verify-continuation-unknown-op"], StringComparer.Ordinal) &&
               (resumed.Message ?? string.Empty).Contains("permission scope", StringComparison.OrdinalIgnoreCase) &&
               (resumed.Message ?? string.Empty).Contains("reconciled", StringComparison.OrdinalIgnoreCase) &&
               opHandler.Calls == 1,
            "resume did not retain continuation state, retrieve context within permission scope or reconcile confirmed operations before retry");
        var inspected = await rt.TaskContinuations.InspectAsync("verify-continuation-task", member).ConfigureAwait(false);
        Expect(inspected.State == "resumed" && inspected.Objective == started.Objective &&
               inspected.AcceptedDecisions.SequenceEqual(decisions, StringComparer.Ordinal) &&
               inspected.OutstandingQuestions.SequenceEqual(questions, StringComparer.Ordinal) &&
               inspected.SourceReferences.SequenceEqual([allowedSource, deniedSource]) &&
               inspected.ConfirmedEffects.SequenceEqual(effects, StringComparer.Ordinal),
            "resumed continuation state was not persisted for the task owner");
        var receipt = await rt.Operations.GetReceiptAsync("verify-continuation-confirmed-op", rt.OwnerContext).ConfigureAwait(false);
        Expect(receipt is not null && receipt.State == OperationState.Committed && opHandler.Calls == 1,
            "reconciliation retried or changed the already-confirmed operation");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-continuation-stranger", PrincipalKind.User, "Continuation Stranger", "continuation-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TaskContinuations.InspectAsync("verify-continuation-task", stranger),
            "continuation.permission_denied", "another principal inspecting the continued task").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TaskContinuations.ResumeAsync("verify-continuation-task", [allowedSource], [], stranger),
            "continuation.permission_denied", "another principal resuming the continued task").ConfigureAwait(false);

        return "resumed/compacted task retains objective, accepted decisions, outstanding questions, source references, approvals, confirmed effects and action log; missing context is retrieved only within the task permission scope; action log reconciliation skips the confirmed operation (no retry/effect repeat) before listing unknown work for retry; foreign inspect/resume refused";
    }

    private async Task<string> WorkStateAsync()
    {
        var rt = _runtime;
        var member = await rt.RegisterAndAuthenticateAsync("user:verify-work-state", PrincipalKind.User, "Work State User", "work-state-pass").ConfigureAwait(false);
        var observed = new List<string>();

        var queued = await rt.WorkStates.RegisterAsync(
            new WorkStateStartRequest("verify-work-queued", "verify-task-1", "Background analysis", "Queued for a worker"),
            member).ConfigureAwait(false);
        observed.Add(queued.State);
        Expect(queued.State == "queued" && queued.TaskId == "verify-task-1" && queued.Title == "Background analysis" &&
               queued.PanelOpen && !string.IsNullOrWhiteSpace(queued.Activity) && queued.WaitReason == "none" &&
               queued.InterventionActions.SequenceEqual(["start", "stop"], StringComparer.Ordinal),
            "queued work did not expose a distinguishable state, activity and start/stop interventions");
        await ExpectV10Async(
            () => rt.WorkStates.RegisterAsync(
                new WorkStateStartRequest("verify-work-queued", "verify-task-1", "Duplicate", "Duplicate"), member),
            "work.state_exists", "duplicate work registration").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkStates.TransitionAsync("verify-work-queued", "running", "Skipped starting", null, member),
            "work.state_transition_invalid", "queued work skipping straight to running").ConfigureAwait(false);

        var starting = await rt.WorkStates.TransitionAsync("verify-work-queued", "starting", "Preparing worker", null, member).ConfigureAwait(false);
        observed.Add(starting.State);
        Expect(starting.State == "starting" && starting.Activity == "Preparing worker" &&
               starting.InterventionActions.SequenceEqual(["stop"], StringComparer.Ordinal),
            "starting work did not show its activity and applicable intervention");
        var running = await rt.WorkStates.TransitionAsync("verify-work-queued", "running", "Scanning documents", null, member).ConfigureAwait(false);
        observed.Add(running.State);
        Expect(running.State == "running" && running.Activity == "Scanning documents" &&
               running.InterventionActions.SequenceEqual(["pause", "stop"], StringComparer.Ordinal),
            "running work did not show its current activity and pause/stop interventions");

        var closed = await rt.WorkStates.ClosePanelAsync("verify-work-queued", member).ConfigureAwait(false);
        Expect(!closed.PanelOpen && closed.State == "running" && closed.Activity == "Scanning documents" &&
               closed.WaitReason == "none" && closed.InterventionActions.SequenceEqual(["pause", "stop"], StringComparer.Ordinal),
            "closing the panel stopped or changed the background run");
        var inspectedClosed = await rt.WorkStates.InspectAsync("verify-work-queued", member).ConfigureAwait(false);
        Expect(!inspectedClosed.PanelOpen && inspectedClosed.State == "running" &&
               inspectedClosed.Activity == "Scanning documents",
            "background run was declared stopped simply because its panel closed");
        var reopened = await rt.WorkStates.OpenPanelAsync("verify-work-queued", member).ConfigureAwait(false);
        Expect(reopened.PanelOpen && reopened.State == "running" && reopened.TaskId == "verify-task-1" &&
               reopened.Title == "Background analysis",
            "reopening the panel lost the background run's state or task context");

        var waitingDecision = await rt.WorkStates.TransitionAsync("verify-work-queued", "waiting-user-decision",
            null, null, member).ConfigureAwait(false);
        observed.Add(waitingDecision.State);
        Expect(waitingDecision.State == "waiting-user-decision" && waitingDecision.WaitReason == "user-decision" &&
               waitingDecision.Activity == "Waiting for the user to decide" &&
               waitingDecision.InterventionActions.SequenceEqual(["provide-decision", "stop"], StringComparer.Ordinal),
            "waiting for a user decision was not distinguishable or lacked its relevant intervention");
        var afterDecision = await rt.WorkStates.InterveneAsync("verify-work-queued", "provide-decision", member).ConfigureAwait(false);
        Expect(afterDecision.State == "running" && afterDecision.WaitReason == "none" &&
               afterDecision.Activity == "Running",
            "providing the user decision did not return the work to running");

        var waitingApproval = await rt.WorkStates.TransitionAsync("verify-work-queued", "waiting-approval",
            null, "publish changes", member).ConfigureAwait(false);
        observed.Add(waitingApproval.State);
        Expect(waitingApproval.State == "waiting-approval" && waitingApproval.WaitReason == "publish changes" &&
               waitingApproval.Activity == "Waiting for approval" &&
               waitingApproval.InterventionActions.SequenceEqual(["review-approval", "stop"], StringComparer.Ordinal),
            "waiting for approval was not distinguishable or lacked its relevant intervention");
        var afterApproval = await rt.WorkStates.InterveneAsync("verify-work-queued", "review-approval", member).ConfigureAwait(false);
        Expect(afterApproval.State == "running" && afterApproval.WaitReason == "none",
            "approval review intervention did not return the work to running");

        var paused = await rt.WorkStates.InterveneAsync("verify-work-queued", "pause", member).ConfigureAwait(false);
        observed.Add(paused.State);
        Expect(paused.State == "paused" && paused.Activity == "Paused" &&
               paused.InterventionActions.SequenceEqual(["resume", "stop"], StringComparer.Ordinal),
            "paused work was not distinguishable or lacked resume/stop interventions");
        var resumed = await rt.WorkStates.InterveneAsync("verify-work-queued", "resume", member).ConfigureAwait(false);
        Expect(resumed.State == "running" && resumed.InterventionActions.SequenceEqual(["pause", "stop"], StringComparer.Ordinal),
            "resuming paused work did not restore running state and interventions");

        var completed = await rt.WorkStates.TransitionAsync("verify-work-queued", "completed", "Analysis complete", null, member).ConfigureAwait(false);
        observed.Add(completed.State);
        Expect(completed.State == "completed" && completed.Activity == "Analysis complete" &&
               completed.InterventionActions.Count == 0,
            "completed work was not distinguishable or still offered interventions");
        await ExpectV10Async(
            () => rt.WorkStates.TransitionAsync("verify-work-queued", "running", "Restart", null, member),
            "work.state_transition_invalid", "completed work restarting").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkStates.InterveneAsync("verify-work-queued", "start", member),
            "work.intervention_invalid", "intervention on completed work").ConfigureAwait(false);

        _ = await rt.WorkStates.RegisterAsync(
            new WorkStateStartRequest("verify-work-failed", "verify-task-2", "Failing run", "Queued"), member).ConfigureAwait(false);
        _ = await rt.WorkStates.TransitionAsync("verify-work-failed", "starting", "Preparing", null, member).ConfigureAwait(false);
        var failed = await rt.WorkStates.TransitionAsync("verify-work-failed", "failed", "Worker failed", null, member).ConfigureAwait(false);
        observed.Add(failed.State);
        Expect(failed.State == "failed" && failed.InterventionActions.Count == 0,
            "failed work was not distinguishable from other terminal states");

        _ = await rt.WorkStates.RegisterAsync(
            new WorkStateStartRequest("verify-work-stopped", "verify-task-3", "Stopped run", "Queued"), member).ConfigureAwait(false);
        var stopped = await rt.WorkStates.InterveneAsync("verify-work-stopped", "stop", member).ConfigureAwait(false);
        observed.Add(stopped.State);
        Expect(stopped.State == "stopped" && stopped.PanelOpen &&
               stopped.InterventionActions.Count == 0,
            "explicit stop did not move queued work to a distinguishable stopped state");
        await ExpectV10Async(
            () => rt.WorkStates.TransitionAsync("verify-work-stopped", "running", "Restart", null, member),
            "work.state_transition_invalid", "stopped work restarting").ConfigureAwait(false);

        _ = await rt.WorkStates.RegisterAsync(
            new WorkStateStartRequest("verify-work-stop-live", "verify-task-4", "Stoppable run", "Queued"), member).ConfigureAwait(false);
        _ = await rt.WorkStates.TransitionAsync("verify-work-stop-live", "starting", "Preparing", null, member).ConfigureAwait(false);
        _ = await rt.WorkStates.TransitionAsync("verify-work-stop-live", "running", "Working", null, member).ConfigureAwait(false);
        var stoppedLive = await rt.WorkStates.InterveneAsync("verify-work-stop-live", "stop", member).ConfigureAwait(false);
        Expect(stoppedLive.State == "stopped" && stoppedLive.InterventionActions.Count == 0,
            "explicit stop on a live run did not produce stopped state");

        Expect(WorkStateService.States.All(state => observed.Contains(state, StringComparer.Ordinal)) &&
               observed.Distinct(StringComparer.Ordinal).Count() == 9,
            "not all nine work states were distinguishable: " + string.Join(",", observed));

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-work-state-stranger", PrincipalKind.User, "Work State Stranger", "work-state-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkStates.InspectAsync("verify-work-queued", stranger),
            "work.state_permission_denied", "foreign inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkStates.ClosePanelAsync("verify-work-queued", stranger),
            "work.state_permission_denied", "foreign close panel").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkStates.InterveneAsync("verify-work-queued", "pause", stranger),
            "work.state_permission_denied", "foreign intervention").ConfigureAwait(false);
        _ = stranger;

        return "queued/starting/running/waiting-user-decision/waiting-approval/paused/completed/failed/stopped are distinguishable with activity or wait and the relevant intervention; invalid transitions and interventions refused; closing the panel leaves the background run running and reopening restores its task context; foreign inspect/close/intervene refused";
    }

    private async Task<string> RemoteOperationsAsync()
    {
        var rt = _runtime;
        var member = rt.OwnerContext;
        var ownerId = member.Principal.PrincipalId;
        const string deviceId = "verify-remote-device";
        var paired = await rt.DeviceScopes.PairAsync(
            new DevicePairingRequest(deviceId, "desktop", "Remote Desktop", ["desktop.view-only", "desktop.input-control", "desktop.clipboard", "files.file-transfer"]),
            member).ConfigureAwait(false);
        Expect(paired.TrustState == "trusted" && paired.DeclaredCapabilities.Contains("desktop.view-only") &&
               paired.Grants.Count == 0,
            "test precondition failed: remote device was not paired without automatic grants");

        RemoteOperationRequest Request(string operationId, string kind, string scopeKind = "personal", string executionLocation = "device") =>
            new(operationId, "verify-remote-task", deviceId, executionLocation, kind, scopeKind, ownerId, "{\"payload\":\"remote\"}");

        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-view-pre", "view-only"), member),
            "remote.not_admitted", "trusted device-list status without an explicit scope grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-input-pre", "input-control"), member),
            "remote.not_admitted", "input control before any grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-clipboard-pre", "clipboard"), member),
            "remote.not_admitted", "clipboard before any grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-transfer-pre", "file-transfer"), member),
            "remote.not_admitted", "file transfer before any grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-bad-location", "view-only", executionLocation: "cloud"), member),
            "remote.execution_location_invalid", "remote operation without device execution location").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-bad-kind", "screen-share"), member),
            "remote.kind_invalid", "unclassified remote capability").ConfigureAwait(false);

        _ = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "desktop", "personal", ownerId, ["desktop.view-only"]), member).ConfigureAwait(false);
        var view = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-view", "view-only"), member).ConfigureAwait(false);
        Expect(view.State == "admitted" && view.SelectedDeviceId == deviceId && view.ExecutionLocation == "device" &&
               view.Kind == "view-only" && view.Capability == "desktop.view-only" && !string.IsNullOrWhiteSpace(view.GrantId) &&
               view.ScopeKind == "personal" && view.ResourceOwner == ownerId && !view.Confirmed &&
               view.Outcome == "pending",
            "admitted view-only operation did not identify device, execution location, capability and current grant");
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-input-separate", "input-control"), member),
            "remote.not_admitted", "input control using only a view-only grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-clipboard-separate", "clipboard"), member),
            "remote.not_admitted", "clipboard using only a view-only grant").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-transfer-separate", "file-transfer"), member),
            "remote.not_admitted", "file transfer using only a desktop view-only grant").ConfigureAwait(false);

        _ = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "desktop", "personal", ownerId, ["desktop.input-control"]), member).ConfigureAwait(false);
        var input = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-input", "input-control"), member).ConfigureAwait(false);
        Expect(input.State == "admitted" && input.Kind == "input-control" && input.Capability == "desktop.input-control",
            "input control was not admitted under its own separate grant");
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(Request("verify-remote-clipboard-after-input", "clipboard"), member),
            "remote.not_admitted", "clipboard using view-only and input-control grants").ConfigureAwait(false);

        _ = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "desktop", "personal", ownerId, ["desktop.clipboard"]), member).ConfigureAwait(false);
        var clipboard = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-clipboard", "clipboard"), member).ConfigureAwait(false);
        Expect(clipboard.State == "admitted" && clipboard.Kind == "clipboard" && clipboard.Capability == "desktop.clipboard",
            "clipboard was not admitted under its own separate grant");
        _ = await rt.DeviceScopes.GrantScopeAsync(
            new DeviceScopeGrantRequest(deviceId, "files", "personal", ownerId, ["files.file-transfer"]), member).ConfigureAwait(false);
        var transfer = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-transfer", "file-transfer"), member).ConfigureAwait(false);
        Expect(transfer.State == "admitted" && transfer.Kind == "file-transfer" && transfer.Capability == "files.file-transfer",
            "file transfer was not admitted under its own separate file grant");

        var uncertainCalls = 0;
        var losingHandler = new RemoteCountingHandler(() =>
        {
            uncertainCalls++;
            throw new IOException("connection reset after applying");
        });
        _ = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-uncertain", "view-only"), member).ConfigureAwait(false);
        var uncertain = await rt.RemoteOperations.ExecuteAsync("verify-remote-uncertain", losingHandler, member).ConfigureAwait(false);
        Expect(uncertain.State == "uncertain" && uncertain.Outcome == "unknown" && !uncertain.Confirmed &&
               uncertainCalls == 1 && (uncertain.Message ?? string.Empty).Contains("uncertain", StringComparison.OrdinalIgnoreCase),
            "connection loss did not leave an uncertain outcome for the remote action");
        await ExpectV10Async(
            () => rt.RemoteOperations.ReconnectAsync("verify-remote-uncertain", member),
            "remote.reconcile_required", "reconnect while remote outcome is uncertain").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ExecuteAsync("verify-remote-uncertain", losingHandler, member),
            "remote.reconcile_required", "retry while remote outcome is uncertain").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ReconcileAsync("verify-remote-view", "completed", null, member),
            "remote.not_uncertain", "reconciling an admitted remote operation").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ReconcileAsync("verify-remote-uncertain", "maybe", null, member),
            "remote.outcome_invalid", "invalid owning-service reconciliation outcome").ConfigureAwait(false);

        var reconciled = await rt.RemoteOperations.ReconcileAsync("verify-remote-uncertain", "completed",
            "owning service confirms the view action applied", member).ConfigureAwait(false);
        Expect(reconciled.State == "completed" && reconciled.Outcome == "completed" && reconciled.Confirmed &&
               reconciled.ResultSummary == "owning service confirms the view action applied" && uncertainCalls == 1,
            "reconciling with the owning service did not confirm the completed remote action");
        var reconnected = await rt.RemoteOperations.ReconnectAsync("verify-remote-uncertain", member).ConfigureAwait(false);
        Expect(reconnected.State == "completed" && reconnected.Duplicate && uncertainCalls == 1,
            "reconnect did not preserve the completed action");
        var replayAttempt = await rt.RemoteOperations.ExecuteAsync("verify-remote-uncertain", losingHandler, member).ConfigureAwait(false);
        Expect(replayAttempt.State == "completed" && replayAttempt.Duplicate && uncertainCalls == 1 &&
               replayAttempt.Outcome == "completed",
            "reconnect/execute replayed an already-completed remote action");

        var liveCalls = 0;
        var okHandler = new RemoteCountingHandler(() => { liveCalls++; return "done"; });
        _ = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-live", "view-only"), member).ConfigureAwait(false);
        var live = await rt.RemoteOperations.ExecuteAsync("verify-remote-live", okHandler, member).ConfigureAwait(false);
        Expect(live.State == "completed" && live.Outcome == "completed" && live.Confirmed && live.ResultSummary == "done" &&
               liveCalls == 1,
            "successful remote operation did not retain a confirmed owning-service result");
        var lostAfterComplete = await rt.RemoteOperations.ConnectionLostAsync("verify-remote-live", member).ConfigureAwait(false);
        Expect(lostAfterComplete.State == "completed" && lostAfterComplete.Duplicate && liveCalls == 1,
            "connection-loss report reopened or replayed a completed remote action");

        var notAppliedCalls = 0;
        var notAppliedHandler = new RemoteCountingHandler(() => { notAppliedCalls++; return "applied"; });
        _ = await rt.RemoteOperations.AdmitAsync(Request("verify-remote-not-applied", "view-only"), member).ConfigureAwait(false);
        var uncertainNotApplied = await rt.RemoteOperations.ConnectionLostAsync("verify-remote-not-applied", member).ConfigureAwait(false);
        Expect(uncertainNotApplied.State == "uncertain" && !uncertainNotApplied.Confirmed,
            "explicit connection loss did not leave the admitted operation uncertain");
        var reconciledNotApplied = await rt.RemoteOperations.ReconcileAsync("verify-remote-not-applied", "not-applied",
            "owning service confirms the action never ran", member).ConfigureAwait(false);
        Expect(reconciledNotApplied.State == "admitted" && reconciledNotApplied.Outcome == "not-applied" &&
               reconciledNotApplied.Confirmed && notAppliedCalls == 0,
            "owning service confirmation that the action was not applied did not distinguish it from a completed receipt");
        _ = await rt.RemoteOperations.ReconnectAsync("verify-remote-not-applied", member).ConfigureAwait(false);
        var appliedLater = await rt.RemoteOperations.ExecuteAsync("verify-remote-not-applied", notAppliedHandler, member).ConfigureAwait(false);
        Expect(appliedLater.State == "completed" && appliedLater.Confirmed && notAppliedCalls == 1,
            "an operation confirmed not-applied by its owning service could not execute after reconnect");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-remote-ops-stranger", PrincipalKind.User, "Remote Ops Stranger", "remote-ops-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.InspectAsync("verify-remote-view", stranger),
            "remote.permission_denied", "foreign inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ExecuteAsync("verify-remote-view", okHandler, stranger),
            "remote.permission_denied", "foreign execute").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ReconnectAsync("verify-remote-view", stranger),
            "remote.permission_denied", "foreign reconnect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.ConnectionLostAsync("verify-remote-view", stranger),
            "remote.permission_denied", "foreign connection-loss report").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.RemoteOperations.AdmitAsync(new RemoteOperationRequest("verify-remote-view", "verify-remote-task", deviceId,
                "device", "view-only", "personal", ownerId, "{}"), stranger),
            "remote.permission_denied", "foreign duplicate admission").ConfigureAwait(false);

        return "remote admission identifies selected device, device execution location, capability and current explicit scope grant; trusted device-list status without a grant is insufficient; view-only/input-control/clipboard/file-transfer are separate; connection loss yields uncertain outcome until owning-service reconciliation; reconnect/execute never replays a completed action; foreign inspect/execute/reconnect/connection-loss/admission refused";
    }

    private async Task<string> LiveTimeAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var discovered = await rt.Tools.DiscoverAsync("tools.get_current_time", null, owner).ConfigureAwait(false);
        var descriptor = discovered.FirstOrDefault(item => item.CapabilityId == "tools.get_current_time");
        Expect(descriptor is not null && descriptor.EntryPoints.SequenceEqual(["tools.get_current_time"], StringComparer.Ordinal) &&
               descriptor.Effects.Count == 1 && descriptor.Effects[0] == EffectClass.Pure &&
               descriptor.RequiredScopes.Contains("use", StringComparer.Ordinal),
            "native read-only get_current_time tool was not exposed through the shared production tool registry");
        OperationEnvelope ToolOp(string id, RequestContext context) => new(
            "verify-live-time-" + id, context.Principal, "tools.get_current_time", descriptor!.Version,
            new ResourceRef("time", "F-INTEL", "tool"), null, context.Scope, EffectClass.Pure,
            "verify-live-time-idem-" + id, null, "{}", "verification live time", RiskClass.Low, context.SessionId);

        var firstResult = await rt.Tools.InvokeAsync(ToolOp("first", owner), "{}", owner).ConfigureAwait(false);
        Expect(firstResult.Receipt.State == OperationState.Committed && !string.IsNullOrWhiteSpace(firstResult.Data),
            "registered get_current_time dispatch did not commit and return a snapshot");
        var first = V10Json.Deserialize<TimeSnapshot>(firstResult.Data!);
        Expect(!string.IsNullOrWhiteSpace(first.LocalIsoDateTime) && !string.IsNullOrWhiteSpace(first.UtcOffset) &&
               !string.IsNullOrWhiteSpace(first.Weekday) && !string.IsNullOrWhiteSpace(first.TimeZoneId) &&
               !string.IsNullOrWhiteSpace(first.UtcInstant) && first.UnixTimestamp > 0 &&
               first.ReadOnly && first.ToolCapabilityId == "tools.get_current_time" &&
               first.ClockSource == "system-utc" && first.ContextOrigin == "trusted-current-time" &&
               !first.HistoricalMessagesIncluded && first.Fallback && first.TimeZoneId == "UTC" &&
               first.Provenance == "fallback:UTC" &&
               (first.FallbackReason ?? string.Empty).Contains("inference server", StringComparison.OrdinalIgnoreCase),
            "get_current_time snapshot did not return local ISO date/time, offset, weekday, IANA timezone, UTC instant, Unix timestamp and explicit fallback provenance");
        var parsedUtc = DateTimeOffset.Parse(first.UtcInstant, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
        Expect(Math.Abs((parsedUtc.ToUnixTimeSeconds() - first.UnixTimestamp)) <= 1 &&
               DateTimeOffset.Parse(first.LocalIsoDateTime, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime == parsedUtc.UtcDateTime &&
               first.Weekday == parsedUtc.UtcDateTime.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture),
            "get_current_time local date/time, weekday, UTC instant and Unix timestamp were inconsistent");

        await Task.Delay(1100).ConfigureAwait(false);
        var secondResult = await rt.Tools.InvokeAsync(ToolOp("second", owner), "{}", owner).ConfigureAwait(false);
        var second = V10Json.Deserialize<TimeSnapshot>(secondResult.Data!);
        Expect(second.UnixTimestamp > first.UnixTimestamp && second.UtcInstant != first.UtcInstant &&
               secondResult.Receipt.State == OperationState.Committed,
            "repeated get_current_time invocations did not retrieve the actual fresh instant");

        var sessionPreference = await rt.LiveTime.SetSessionTimeZoneAsync("America/New_York", owner).ConfigureAwait(false);
        Expect(sessionPreference.Explicit && sessionPreference.TimeZoneId == "America/New_York" &&
               sessionPreference.Source == "authenticated-session" &&
               sessionPreference.PrincipalId == owner.Principal.PrincipalId &&
               sessionPreference.SessionId == owner.SessionId,
            "authenticated session timezone preference was not retained explicitly");
        var sessionSnapshot = await rt.LiveTime.CaptureAsync(owner).ConfigureAwait(false);
        var parsedSessionUtc = DateTimeOffset.Parse(sessionSnapshot.UtcInstant, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var expectedNewYorkOffset = newYork.GetUtcOffset(parsedSessionUtc);
        Expect(!sessionSnapshot.Fallback && sessionSnapshot.TimeZoneId == "America/New_York" &&
               sessionSnapshot.Provenance == "authenticated-session:America/New_York" &&
               DateTimeOffset.Parse(sessionSnapshot.LocalIsoDateTime, System.Globalization.CultureInfo.InvariantCulture).Offset == expectedNewYorkOffset &&
               sessionSnapshot.UtcOffset == parsedSessionUtc.ToOffset(expectedNewYorkOffset).ToString("zzz", System.Globalization.CultureInfo.InvariantCulture) &&
               sessionSnapshot.Weekday == parsedSessionUtc.ToOffset(expectedNewYorkOffset).ToString("dddd", System.Globalization.CultureInfo.InvariantCulture),
            "session timezone snapshot did not respect the authenticated session timezone, its UTC offset and weekday");

        var otherOwnerSession = RequestContext.For(rt.Owner, rt.OwnerScope, "session-verify-live-time-other");
        var isolatedSession = await rt.LiveTime.CaptureAsync(otherOwnerSession).ConfigureAwait(false);
        Expect(isolatedSession.Fallback && isolatedSession.TimeZoneId == "UTC" &&
               isolatedSession.Provenance == "fallback:UTC" &&
               (isolatedSession.FallbackReason ?? string.Empty).Contains("inference server", StringComparison.OrdinalIgnoreCase) &&
               isolatedSession.TimeZoneId != "America/New_York",
            "a different session inherited another session's timezone instead of identifying the explicit fallback");

        _ = await rt.LiveTime.SetUserTimeZoneAsync("Asia/Tokyo", owner).ConfigureAwait(false);
        var configuredUserSession = await rt.LiveTime.CaptureAsync(otherOwnerSession).ConfigureAwait(false);
        Expect(!configuredUserSession.Fallback && configuredUserSession.TimeZoneId == "Asia/Tokyo" &&
               configuredUserSession.Provenance == "configured-user:Asia/Tokyo" && configuredUserSession.UtcOffset == "+09:00" &&
               configuredUserSession.LocalIsoDateTime.Contains("+09:00", StringComparison.Ordinal),
            "configured user timezone did not apply to another session for the same principal");
        var explicitSessionStillWins = await rt.LiveTime.CaptureAsync(owner).ConfigureAwait(false);
        Expect(explicitSessionStillWins.TimeZoneId == "America/New_York" &&
               explicitSessionStillWins.Provenance == "authenticated-session:America/New_York",
            "authenticated session timezone did not take precedence over the configured user timezone");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-live-time-stranger", PrincipalKind.User, "Live Time Stranger", "live-time-stranger-pass").ConfigureAwait(false);
        _ = await rt.LiveTime.SetUserTimeZoneAsync("Europe/London", stranger).ConfigureAwait(false);
        var ownStrangerSnapshot = await rt.LiveTime.CaptureAsync(stranger).ConfigureAwait(false);
        Expect(ownStrangerSnapshot.TimeZoneId == "Europe/London" && ownStrangerSnapshot.Provenance == "configured-user:Europe/London",
            "another principal's configured timezone did not apply to that principal");
        var ownerUnaffected = await rt.LiveTime.CaptureAsync(otherOwnerSession).ConfigureAwait(false);
        Expect(ownerUnaffected.TimeZoneId == "Asia/Tokyo" && ownerUnaffected.Provenance == "configured-user:Asia/Tokyo",
            "another principal's timezone preference leaked into the owner's snapshot");

        await ExpectV10Async(
            () => rt.LiveTime.SetUserTimeZoneAsync("Mars/Olympus_Mons", owner),
            "time.invalid_zone", "invalid IANA timezone").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.LiveTime.ObserveOffsetsAsync("Mars/Olympus_Mons", [DateTimeOffset.UtcNow], owner),
            "time.invalid_zone", "invalid IANA timezone observation").ConfigureAwait(false);

        var winter = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var summer = new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);
        var transitions = await rt.LiveTime.ObserveOffsetsAsync("America/New_York", [winter, summer], owner).ConfigureAwait(false);
        Expect(transitions.Count == 2 && transitions[0].UtcOffset == "-05:00" && !transitions[0].DaylightSavingTime &&
               transitions[1].UtcOffset == "-04:00" && transitions[1].DaylightSavingTime &&
               transitions[0].InstantIso == "2026-01-15T12:00:00Z" && transitions[1].InstantIso == "2026-07-15T12:00:00Z",
            "IANA timezone transitions did not respect daylight saving offsets");

        var routeTurns = new List<TimeTurnContext>();
        foreach (var kind in new[] { "local", "remote", "embedded-app" })
        {
            var routeId = "verify-live-time-route-" + kind;
            var declared = await rt.LiveTime.DeclareRouteAsync(new TimeRouteDeclaration(routeId, kind, true), owner).ConfigureAwait(false);
            Expect(declared.Kind == kind && declared.SupportsTimeContext,
                $"model route '{kind}' was not declared with time-context support");
            var turn = await rt.LiveTime.InjectTurnContextAsync("verify-live-time-turn-" + kind, routeId, null, owner).ConfigureAwait(false);
            routeTurns.Add(turn);
            Expect(turn.Injected && turn.RouteKind == kind && turn.RouteId == routeId &&
                   turn.ContextOrigin == "trusted-current-time" && !turn.HistoricalMessagesIncluded &&
                   !turn.Resumed && turn.ResumedObjectiveId is null &&
                   !turn.Snapshot.Fallback && turn.Snapshot.TimeZoneId == "America/New_York" &&
                   turn.Snapshot.Provenance == "authenticated-session:America/New_York" &&
                   turn.Snapshot.ReadOnly && turn.Snapshot.ToolCapabilityId == "tools.get_current_time" &&
                   turn.Snapshot.UtcOffset == sessionSnapshot.UtcOffset &&
                   turn.Snapshot.LocalIsoDateTime.Contains(turn.Snapshot.UtcOffset, StringComparison.Ordinal) &&
                   turn.PrincipalId == owner.Principal.PrincipalId && turn.SessionId == owner.SessionId,
                $"supported {kind} route did not receive the same scoped trusted current-time turn contract");
        }

        Expect(routeTurns.Select(item => item.Snapshot.TimeZoneId).Distinct().Count() == 1 &&
               routeTurns.Select(item => item.Snapshot.Provenance).Distinct().Count() == 1 &&
               routeTurns.All(item => !item.HistoricalMessagesIncluded && item.ContextOrigin == "trusted-current-time"),
            "local, remote and embedded-app routes did not use the same scoped current-time contract");

        await Task.Delay(1100).ConfigureAwait(false);
        var resumedTurn = await rt.LiveTime.InjectTurnContextAsync("verify-live-time-turn-resumed",
            "verify-live-time-route-local", "verify-live-time-resumed-objective", owner).ConfigureAwait(false);
        Expect(resumedTurn.Injected && resumedTurn.Resumed &&
               resumedTurn.ResumedObjectiveId == "verify-live-time-resumed-objective" &&
               resumedTurn.ContextOrigin == "trusted-current-time" && !resumedTurn.HistoricalMessagesIncluded &&
               resumedTurn.Snapshot.UnixTimestamp > routeTurns[0].Snapshot.UnixTimestamp &&
               resumedTurn.Snapshot.TimeZoneId == "America/New_York" && !resumedTurn.Snapshot.Fallback,
            "resumed objective turn did not receive a fresh trusted timestamp snapshot separated from historical messages");
        var persistedTurn = await rt.LiveTime.InspectTurnContextAsync("verify-live-time-turn-resumed", owner).ConfigureAwait(false);
        Expect(persistedTurn.TurnId == "verify-live-time-turn-resumed" && persistedTurn.Resumed &&
               persistedTurn.Snapshot.UnixTimestamp == resumedTurn.Snapshot.UnixTimestamp &&
               persistedTurn.ResumedObjectiveId == "verify-live-time-resumed-objective",
            "injected turn context was not persisted for the owning principal");

        _ = await rt.LiveTime.DeclareRouteAsync(new TimeRouteDeclaration("verify-live-time-route-missing", "remote", false), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.LiveTime.InjectTurnContextAsync("verify-live-time-turn-unsupported", "verify-live-time-route-missing", null, owner),
            "time.route_unsupported", "route lacking time-context support").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.LiveTime.InjectTurnContextAsync("verify-live-time-turn-unknown", "verify-live-time-route-unknown", null, owner),
            "time.route_unknown", "unknown inference route").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.LiveTime.InspectTurnContextAsync("verify-live-time-turn-local", stranger),
            "time.turn_permission_denied", "foreign turn time context inspect").ConfigureAwait(false);
        var strangerTool = await rt.Tools.InvokeAsync(ToolOp("stranger-tool", stranger), "{}", stranger).ConfigureAwait(false);
        Expect(strangerTool.Receipt.State == OperationState.Denied,
            "an unprivileged principal dispatched the get_current_time tool");

        var mark = rt.LiveTime.StartMonotonicTimer();
        await Task.Delay(25).ConfigureAwait(false);
        var elapsed = rt.LiveTime.MeasureElapsed(mark);
        Expect(!elapsed.WallClockUsed && elapsed.ClockSource == "monotonic:Stopwatch.GetTimestamp" &&
               elapsed.Frequency > 0 && elapsed.EndTicks >= elapsed.StartTicks &&
               elapsed.ElapsedMilliseconds >= 10 &&
               Math.Abs(elapsed.ElapsedMilliseconds - ((double)(elapsed.EndTicks - elapsed.StartTicks) * 1000.0 / elapsed.Frequency)) < 0.001,
            "elapsed duration did not use monotonic timing");
        var deadlineAt = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero);
        var deadline = await rt.LiveTime.DeclareDeadlineAsync("verify-live-time-deadline", deadlineAt, owner).ConfigureAwait(false);
        var inspectedDeadline = await rt.LiveTime.InspectDeadlineAsync("verify-live-time-deadline", owner).ConfigureAwait(false);
        Expect(deadline.ExplicitWallClock && deadline.WallClockInstant == deadlineAt &&
               deadline.IsoInstant == "2026-12-20T09:30:00Z" &&
               inspectedDeadline.WallClockInstant == deadlineAt && inspectedDeadline.ExplicitWallClock &&
               inspectedDeadline.PrincipalId == owner.Principal.PrincipalId,
            "durable deadline did not retain its explicit wall-clock instant");
        await ExpectV10Async(
            () => rt.LiveTime.InspectDeadlineAsync("verify-live-time-deadline", stranger),
            "time.deadline_permission_denied", "foreign durable deadline inspect").ConfigureAwait(false);

        return "registered read-only tools.get_current_time dispatch returns fresh local ISO date/time/offset/weekday/IANA timezone/UTC instant/Unix timestamp/provenance; repeated calls update; authenticated session/device or configured user timezone applies with DST transitions and explicit UTC fallback when unavailable; local/remote/embedded-app routes share the scoped turn contract, resumed objectives get fresh snapshots separated from historical messages; permissions and principal/session isolation preserved; monotonic elapsed timing and explicit wall-clock deadlines remain distinct";
    }

    private async Task<string> ServiceHealthTelemetryAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var reportedAt = new DateTimeOffset(2026, 12, 19, 16, 0, 0, TimeSpan.Zero);
        var observedStates = new List<string>();
        var states = new[] { "starting", "ready", "degraded", "restarting", "stopped" };
        foreach (var state in states)
        {
            var at = reportedAt.AddSeconds(observedStates.Count);
            var reported = await rt.ServiceHealth.ReportHealthAsync(
                new ServiceHealthInput("verify-health-service", state, "detail-" + state, at), owner).ConfigureAwait(false);
            Expect(reported.ServiceId == "verify-health-service" && reported.State == state &&
                   reported.Detail == "detail-" + state && reported.ReportedAt == at &&
                   reported.Source == "reported-service",
                $"shared service did not retain its actual {state} health state");
            var inspected = await rt.ServiceHealth.InspectHealthAsync("verify-health-service", owner).ConfigureAwait(false);
            Expect(inspected.State == state && inspected.ReportedAt == at && inspected.Detail == "detail-" + state,
                $"inspected service health did not show the actual {state} state");
            observedStates.Add(reported.State);
        }

        Expect(observedStates.Distinct(StringComparer.Ordinal).Count() == 5,
            "starting/ready/degraded/restarting/stopped were not reported as distinct states");
        var healthList = await rt.ServiceHealth.ListHealthAsync(owner).ConfigureAwait(false);
        Expect(healthList.Any(item => item.ServiceId == "verify-health-service" && item.State == "stopped"),
            "service health list did not show the latest reported actual state");
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportHealthAsync(new ServiceHealthInput("verify-health-service", "green"), owner),
            "health.state_invalid", "invalid service health state").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.InspectHealthAsync("verify-health-service-never-reported", owner),
            "health.service_not_registered", "service health assumed for unreported service").ConfigureAwait(false);

        var resourceId = "verify-health-resource";
        var full = await rt.ServiceHealth.ReportResourceAsync(
            new ResourceTelemetryInput(resourceId, "compute", 16, 6, 42.5, 125.0, "verify-health-request-1",
                reportedAt.AddSeconds(-1), false, reportedAt), owner).ConfigureAwait(false);
        Expect(full.AvailabilityState == "measured" && full.AvailableUnits == 16 &&
               full.AvailabilityObservedAt == reportedAt &&
               full.UseState == "measured" && full.InUseUnits == 6 && full.UseObservedAt == reportedAt &&
               full.ThroughputState == "measured" && full.LiveThroughputPerSecond == 42.5 &&
               full.ThroughputObservedAt == reportedAt &&
               full.LastRequestState == "measured" && full.LastRequestMilliseconds == 125.0 &&
               full.LastRequestId == "verify-health-request-1" &&
               full.LastRequestAt == reportedAt.AddSeconds(-1) && full.LastRequestObservedAt == reportedAt &&
               full.Freshness == "current" && full.MissingTelemetry is null && full.SampleValuesExcluded,
            "full resource telemetry did not distinguish available resources, current use, live throughput and last-request measurements");

        var later = reportedAt.AddSeconds(30);
        var partial = await rt.ServiceHealth.ReportResourceAsync(
            new ResourceTelemetryInput(resourceId, "compute", 12, 4, null, null, ObservedAt: later), owner).ConfigureAwait(false);
        var expectedLastKnown = "last-known:" + reportedAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Expect(partial.AvailabilityState == "measured" && partial.AvailableUnits == 12 &&
               partial.AvailabilityObservedAt == later &&
               partial.UseState == "measured" && partial.InUseUnits == 4 && partial.UseObservedAt == later &&
               partial.ThroughputState == "unavailable" && partial.LiveThroughputPerSecond is null &&
               partial.ThroughputObservedAt == reportedAt &&
               partial.LastRequestState == "unavailable" && partial.LastRequestMilliseconds is null &&
               partial.LastRequestId is null && partial.LastRequestAt is null &&
               partial.LastRequestObservedAt == reportedAt &&
               partial.MissingTelemetry == "throughput,last-request" &&
               partial.Freshness == expectedLastKnown && partial.SampleValuesExcluded,
            "missing throughput/last-request telemetry was not shown unavailable with last known freshness");

        var latest = later.AddSeconds(30);
        var noTelemetry = await rt.ServiceHealth.ReportResourceAsync(
            new ResourceTelemetryInput(resourceId, "compute", null, null, null, null, ObservedAt: latest), owner).ConfigureAwait(false);
        var expectedLatestLastKnown = "last-known:" + later.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Expect(noTelemetry.AvailabilityState == "unavailable" && noTelemetry.AvailableUnits is null &&
               noTelemetry.AvailabilityObservedAt == later &&
               noTelemetry.UseState == "unavailable" && noTelemetry.InUseUnits is null &&
               noTelemetry.UseObservedAt == later &&
               noTelemetry.ThroughputState == "unavailable" && noTelemetry.LiveThroughputPerSecond is null &&
               noTelemetry.ThroughputObservedAt == reportedAt &&
               noTelemetry.LastRequestState == "unavailable" && noTelemetry.LastRequestMilliseconds is null &&
               noTelemetry.LastRequestObservedAt == reportedAt &&
               noTelemetry.MissingTelemetry == "availability,use,throughput,last-request" &&
               noTelemetry.Freshness == expectedLatestLastKnown && noTelemetry.SampleValuesExcluded,
            "fully missing telemetry did not preserve per-metric unavailable states and last known freshness");

        var never = await rt.ServiceHealth.ReportResourceAsync(
            new ResourceTelemetryInput("verify-health-resource-never", "storage", null, null, null, null, ObservedAt: latest),
            owner).ConfigureAwait(false);
        Expect(never.AvailabilityState == "unavailable" && never.AvailableUnits is null &&
               never.AvailabilityObservedAt is null && never.UseState == "unavailable" &&
               never.UseObservedAt is null && never.ThroughputState == "unavailable" &&
               never.ThroughputObservedAt is null && never.LastRequestState == "unavailable" &&
               never.LastRequestObservedAt is null && never.Freshness == "none" &&
               never.MissingTelemetry == "availability,use,throughput,last-request" &&
               never.SampleValuesExcluded,
            "never-measured resource did not show unavailable telemetry with no known freshness");

        await ExpectV10Async(
            () => rt.ServiceHealth.ReportResourceAsync(
                new ResourceTelemetryInput("verify-health-resource-sample", "compute", 99, 1, 1000.0, 1.0,
                    SampleValue: true, ObservedAt: latest), owner),
            "health.sample_not_measurement", "sample values presented as resource measurements").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportResourceAsync(
                new ResourceTelemetryInput(resourceId, "compute", 16, 6, 1000.0, 1.0,
                    SampleValue: true, ObservedAt: latest), owner),
            "health.sample_not_measurement", "sample values replacing existing resource measurements").ConfigureAwait(false);
        var afterSample = await rt.ServiceHealth.InspectResourceAsync(resourceId, owner).ConfigureAwait(false);
        Expect(afterSample.LiveThroughputPerSecond is null && afterSample.AvailableUnits is null &&
               afterSample.InUseUnits is null && afterSample.LastRequestMilliseconds is null &&
               afterSample.Freshness == noTelemetry.Freshness,
            "a refused sample value altered the stored resource measurements");
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportResourceAsync(
                new ResourceTelemetryInput(resourceId, "compute", 4, 9, 1.0, 1.0, ObservedAt: latest), owner),
            "health.measurement_invalid", "current use exceeding available resources").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportResourceAsync(
                new ResourceTelemetryInput(resourceId, "compute", -1, 0, 1.0, 1.0, ObservedAt: latest), owner),
            "health.measurement_invalid", "negative resource availability").ConfigureAwait(false);

        var resources = await rt.ServiceHealth.ListResourcesAsync(owner).ConfigureAwait(false);
        Expect(resources.Any(item => item.ResourceId == resourceId && item.Freshness == noTelemetry.Freshness) &&
               resources.Any(item => item.ResourceId == "verify-health-resource-never" && item.Freshness == "none"),
            "resource monitor list did not retain per-resource availability/use/throughput/last-request states");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-health-stranger", PrincipalKind.User, "Health Stranger", "health-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.InspectHealthAsync("verify-health-service", stranger),
            "health.permission_denied", "foreign service health inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportHealthAsync(new ServiceHealthInput("verify-health-service", "ready"), stranger),
            "health.permission_denied", "foreign service health report").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.InspectResourceAsync(resourceId, stranger),
            "health.permission_denied", "foreign resource telemetry inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ServiceHealth.ReportResourceAsync(
                new ResourceTelemetryInput("verify-health-resource-stranger", "compute", 1, 0, 0.0, 0.0, ObservedAt: latest), stranger),
            "health.permission_denied", "foreign resource telemetry report").ConfigureAwait(false);

        return "shared services report actual starting/ready/degraded/restarting/stopped states and unreported services are not assumed ready; resource monitor distinguishes measured availability/use/live throughput/last-request; missing telemetry is unavailable with per-metric last known freshness or none; sample values are refused and never presented as measurements; foreign health/telemetry access denied";
    }

    private async Task<string> TrainingBoundaryAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var unpromoted = await rt.Training.AdmitAsync(
            new TrainingAdmissionRequest("verify-tb-base-unpromoted", "sha256:tb-base-unpromoted", "ALORA",
                "licence:apache-2.0", true, "dataset:owned", ["gate", "up", "down"], ["router", "shared-experts"],
                "{\"rank\":8}", "dulche-verify"), owner).ConfigureAwait(false);
        _ = await rt.Training.RunAsync(unpromoted.TrainingRunId, owner).ConfigureAwait(false);
        _ = await rt.Training.CheckpointAsync(unpromoted.TrainingRunId, "artifact:tb-unpromoted-step-1",
            "optimizer+sampler+state", owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TrainingBoundary.RecordOutcomeAsync(
                new TrainingBoundaryOutcomeInput("verify-tb-outcome-early", "trained-parameters", "model:verify-tb",
                    "Unpromoted weights claim", "agent-train", true, unpromoted.TrainingRunId,
                    "artifact:tb-unpromoted-step-1"), owner),
            "training.run_not_promoted", "trained-parameters outcome before evaluation/service qualification/promotion").ConfigureAwait(false);

        var admitted = await rt.Training.AdmitAsync(
            new TrainingAdmissionRequest("verify-tb-base-promoted", "sha256:tb-base-promoted", "ALORA",
                "licence:apache-2.0", true, "dataset:owned", ["gate", "up", "down"], ["router", "shared-experts"],
                "{\"rank\":8}", "dulche-verify"), owner).ConfigureAwait(false);
        _ = await rt.Training.RunAsync(admitted.TrainingRunId, owner).ConfigureAwait(false);
        _ = await rt.Training.CheckpointAsync(admitted.TrainingRunId, "artifact:tb-promoted-step-1",
            "optimizer+sampler+state", owner).ConfigureAwait(false);
        var evaluation = await rt.Training.EvaluateAsync(
            new EvaluationRequest(admitted.TrainingRunId, ["held-out-tb-1", "held-out-tb-2"], "baseline", 0.70, 0.80,
                "evidence:eval:tb-heldout", false), owner).ConfigureAwait(false);
        Expect(evaluation.Passed, "test precondition failed: held-out training evaluation did not pass");
        _ = await rt.Training.QualifyServingAsync(admitted.TrainingRunId, owner).ConfigureAwait(false);
        var promoted = await rt.Training.PromoteAsync(admitted.TrainingRunId, owner).ConfigureAwait(false);
        Expect(promoted.Promoted && promoted.Evaluation is { Passed: true } && promoted.ServingQualified,
            "test precondition failed: training run was not promoted through Agent/Train evaluation and qualification");

        await ExpectV10Async(
            () => rt.TrainingBoundary.RecordOutcomeAsync(
                new TrainingBoundaryOutcomeInput("verify-tb-outcome-wrong-artifact", "trained-parameters", "model:verify-tb",
                    "Unknown checkpoint artifact", "agent-train", true, promoted.TrainingRunId,
                    "artifact:tb-never-recorded"), owner),
            "training.artifact_unverified", "trained-parameters outcome with unrecorded checkpoint artifact").ConfigureAwait(false);

        var memory = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-memory", "memory-edit", "memory:verify-tb-1",
                "Updated a memory note", "memory-service"), owner).ConfigureAwait(false);
        Expect(memory.Kind == "memory-edit" && !memory.ModelWeightsChanged &&
               memory.WeightChangeAuthority == "none" && memory.TrainingRunId is null &&
               memory.ArtifactHash is null && memory.Source == "memory-service",
            "memory edit was conflated with trained parameters or claimed changed model weights");
        var feedback = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-feedback", "preference-feedback", "feedback:verify-tb-1",
                "Saved preference feedback item", "ui-action"), owner).ConfigureAwait(false);
        Expect(feedback.Kind == "preference-feedback" && !feedback.ModelWeightsChanged &&
               feedback.WeightChangeAuthority == "none" && feedback.TrainingRunId is null &&
               feedback.ArtifactHash is null,
            "saved preference feedback item claimed or bound trained parameters");
        var reflection = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-reflection", "reflection", "thread:verify-tb-1",
                "Reflection summary", "reflection-service"), owner).ConfigureAwait(false);
        Expect(reflection.Kind == "reflection" && !reflection.ModelWeightsChanged &&
               reflection.WeightChangeAuthority == "none" && reflection.TrainingRunId is null,
            "reflection was conflated with trained parameters or claimed changed model weights");
        var setting = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-setting", "preference-feedback", "setting:verify-tb-1",
                "Framework setting changed", "framework-setting"), owner).ConfigureAwait(false);
        Expect(!setting.ModelWeightsChanged && setting.WeightChangeAuthority == "none" &&
               setting.TrainingRunId is null && setting.ArtifactHash is null,
            "framework setting claimed or bound a model weight change");

        var trained = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-trained", "trained-parameters", "model:verify-tb",
                "Promoted adapter weights", "agent-train", true, promoted.TrainingRunId,
                "artifact:tb-promoted-step-1"), owner).ConfigureAwait(false);
        Expect(trained.Kind == "trained-parameters" && trained.ModelWeightsChanged &&
               trained.WeightChangeAuthority == "agent-train-promotion" &&
               trained.TrainingRunId == promoted.TrainingRunId &&
               trained.ArtifactHash == "artifact:tb-promoted-step-1" && trained.Source == "agent-train",
            "promoted Agent/Train run with recorded checkpoint did not record the trained-parameters outcome");

        foreach (var claim in new[]
                 {
                     new TrainingBoundaryOutcomeInput("verify-tb-bad-memory", "memory-edit", "memory:verify-tb-2",
                         "Memory edit claiming weight change", "memory-service", ClaimsModelWeightChange: true),
                     new TrainingBoundaryOutcomeInput("verify-tb-bad-feedback", "preference-feedback", "feedback:verify-tb-2",
                         "Saved feedback claiming weight change", "ui-action", ClaimsModelWeightChange: true),
                     new TrainingBoundaryOutcomeInput("verify-tb-bad-reflection", "reflection", "thread:verify-tb-2",
                         "Reflection claiming weight change", "reflection-service", ClaimsModelWeightChange: true),
                     new TrainingBoundaryOutcomeInput("verify-tb-bad-setting", "preference-feedback", "setting:verify-tb-2",
                         "Framework setting claiming weight change", "framework-setting", ClaimsModelWeightChange: true)
                 })
        {
            await ExpectV10Async(
                () => rt.TrainingBoundary.RecordOutcomeAsync(claim, owner),
                "training.weights_claim_refused", "non-training outcome claiming changed weights").ConfigureAwait(false);
        }

        await ExpectV10Async(
            () => rt.TrainingBoundary.RecordOutcomeAsync(
                new TrainingBoundaryOutcomeInput("verify-tb-bad-binding", "memory-edit", "memory:verify-tb-3",
                    "Memory edit bound to training run", "memory-service", false, promoted.TrainingRunId, null), owner),
            "training.non_training_run_binding", "memory edit binding a training run").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TrainingBoundary.RecordOutcomeAsync(
                new TrainingBoundaryOutcomeInput("verify-tb-bad-kind", "fine-tune", "model:verify-tb",
                    "Unknown outcome kind", "agent-train"), owner),
            "training.outcome_kind_invalid", "unknown training-boundary outcome kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TrainingBoundary.RecordOutcomeAsync(
                new TrainingBoundaryOutcomeInput("verify-tb-memory", "memory-edit", "memory:verify-tb-4",
                    "Duplicate outcome identity", "memory-service"), owner),
            "training.outcome_exists", "duplicate training-boundary outcome identity").ConfigureAwait(false);

        var listed = await rt.TrainingBoundary.ListOutcomesAsync(owner).ConfigureAwait(false);
        var kinds = listed.Select(item => item.Kind).Distinct(StringComparer.Ordinal).ToArray();
        Expect(listed.Any(item => item.OutcomeId == "verify-tb-memory") &&
               listed.Any(item => item.OutcomeId == "verify-tb-feedback") &&
               listed.Any(item => item.OutcomeId == "verify-tb-reflection") &&
               listed.Any(item => item.OutcomeId == "verify-tb-trained") &&
               listed.All(item => item.OutcomeId is not ("verify-tb-bad-memory" or "verify-tb-bad-feedback" or "verify-tb-bad-reflection" or "verify-tb-bad-setting")) &&
               kinds.Contains("memory-edit") && kinds.Contains("preference-feedback") &&
               kinds.Contains("reflection") && kinds.Contains("trained-parameters") &&
               listed.Where(item => item.Kind == "trained-parameters").All(item => item.ModelWeightsChanged && item.TrainingRunId is not null && item.ArtifactHash is not null) &&
               listed.Where(item => item.Kind != "trained-parameters").All(item => !item.ModelWeightsChanged && item.WeightChangeAuthority == "none" && item.TrainingRunId is null && item.ArtifactHash is null),
            "listed outcomes did not keep memory edits, preference feedback, reflection and trained parameters separate");
        var inspected = await rt.TrainingBoundary.InspectOutcomeAsync("verify-tb-trained", owner).ConfigureAwait(false);
        Expect(inspected.OutcomeId == "verify-tb-trained" && inspected.ModelWeightsChanged &&
               inspected.TrainingRunId == promoted.TrainingRunId &&
               inspected.WeightChangeAuthority == "agent-train-promotion",
            "trained-parameters outcome was not persisted with its promoting run authority");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-tb-stranger", PrincipalKind.User, "Training Boundary Stranger", "tb-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.TrainingBoundary.InspectOutcomeAsync("verify-tb-trained", stranger),
            "training.boundary_permission_denied", "foreign training-boundary outcome inspect").ConfigureAwait(false);
        var strangerList = await rt.TrainingBoundary.ListOutcomesAsync(stranger).ConfigureAwait(false);
        Expect(strangerList.Count == 0, "foreign principal listed another principal's training-boundary outcomes");
        var strangerOutcome = await rt.TrainingBoundary.RecordOutcomeAsync(
            new TrainingBoundaryOutcomeInput("verify-tb-stranger-memory", "memory-edit", "memory:verify-tb-stranger",
                "Stranger memory edit", "memory-service"), stranger).ConfigureAwait(false);
        Expect(strangerOutcome.PrincipalId == stranger.Principal.PrincipalId &&
               !strangerOutcome.ModelWeightsChanged,
            "stranger's own memory outcome was not isolated from trained parameters");

        return "memory edits, preference feedback, reflection and trained parameters remain separate outcomes; changed weights require a promoted Agent/Train run with passed held-out evaluation, serving qualification and recorded checkpoint artifact; framework settings, saved feedback items, memory edits, reflections and UI actions cannot claim a weight change; outcomes are persisted and principal-isolated";
    }

    private async Task<string> FailureContractAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var notificationsBefore = (await rt.Notifications.ListAsync(owner.Principal.PrincipalId, owner)).Count;
        var surfaces = new List<FailureSurface>();
        var kinds = new[]
        {
            "invalid-input", "unsupported-capability", "missing-dependency", "permission-required",
            "permission-denied", "revision-conflict", "unavailable-resource", "quota-exceeded", "cancelled",
            "unknown-outcome"
        };
        foreach (var kind in kinds)
        {
            var failureId = "verify-failure-" + kind;
            var input = kind == "invalid-input"
                ? new FailureContractInput(failureId, kind, "submit", "Draft retained at the field", "field",
                    FieldPath: "title", ResourceId: "verify-failure-resource", ResourceRevision: "7",
                    DurableState: "draft-saved")
                : new FailureContractInput(failureId, kind, "submit", "Draft retained");
            var surface = await rt.FailureContracts.RecordAsync(input, owner).ConfigureAwait(false);
            Expect(surface.Kind == kind && surface.Category == kind && surface.FailedStage == "submit" &&
                   !string.IsNullOrWhiteSpace(surface.RetainedWork) &&
                   surface.RetainedWork == input.RetainedWork && !string.IsNullOrWhiteSpace(surface.NextAction) &&
                   surface.SafeDiagnosticsExpandable && surface.InternalDetailsRedacted,
                $"failure kind {kind} did not expose a distinguishable category, stage, retained work and next action");
            if (kind == "invalid-input")
            {
                Expect(surface.ErrorCategory == ErrorCategory.Validation && !surface.Retryable &&
                       surface.PresentationMode == "field" && surface.NotificationId is null &&
                       surface.FieldValidation is not null &&
                       surface.FieldValidation.FieldPath == "title" &&
                       surface.FieldValidation.ResourceId == "verify-failure-resource" &&
                       surface.FieldValidation.NextAction == surface.NextAction &&
                       surface.FieldValidation.Message == surface.NextAction &&
                       surface.ResourceId == "verify-failure-resource" &&
                       surface.ResourceRevision == "7" && surface.DurableState == "draft-saved",
                    "field-level validation was not kept at the affected resource without disturbing the workflow");
            }
            else
            {
                Expect(surface.NotificationId is not null && surface.FieldValidation is null &&
                       surface.PresentationMode == "notification",
                    $"user-facing {kind} failure was not routed through the shared notification presentation");
            }

            surfaces.Add(surface);
        }

        Expect(surfaces.Select(item => item.Kind).Distinct(StringComparer.Ordinal).Count() == 10 &&
               surfaces.Select(item => item.Category).Distinct(StringComparer.Ordinal).Count() == 10,
            "failure kinds/categories were not all distinguishable");
        var notificationsAfterKinds = await rt.Notifications.ListAsync(owner.Principal.PrincipalId, owner);
        Expect(notificationsAfterKinds.Count == notificationsBefore + 9,
            "field validation duplicated a disruptive error notification");
        var unknown = surfaces.First(item => item.Kind == "unknown-outcome");
        Expect(unknown.NextAction.Contains("Reconcile", StringComparison.OrdinalIgnoreCase) &&
               unknown.ErrorCategory == ErrorCategory.Timeout && !unknown.Retryable,
            "unknown outcome did not require owning-service reconciliation before retry");

        var resourceState = await rt.FailureContracts.RecordAsync(
            new FailureContractInput("verify-failure-resource-state", "revision-conflict", "save",
                "Local edits retained", "resource-state", NextAction: "Reload the current revision or save a copy.",
                ResourceId: "verify-failure-resource", ResourceRevision: "7", DurableState: "conflict-unresolved"),
            owner).ConfigureAwait(false);
        Expect(resourceState.PresentationMode == "resource-state" && resourceState.NotificationId is null &&
               resourceState.FieldValidation is null && resourceState.ResourceId == "verify-failure-resource" &&
               resourceState.ResourceRevision == "7" && resourceState.DurableState == "conflict-unresolved" &&
               resourceState.NextAction == "Reload the current revision or save a copy." &&
               resourceState.SafeDiagnosticsExpandable && resourceState.InternalDetailsRedacted,
            "durable state conflict was not kept at the affected resource with truthful status");
        var notificationsAfterResourceState = await rt.Notifications.ListAsync(owner.Principal.PrincipalId, owner);
        Expect(notificationsAfterResourceState.Count == notificationsAfterKinds.Count,
            "durable resource state duplicated a disruptive error notification");

        var diagnostics = await rt.FailureContracts.RecordAsync(
            new FailureContractInput("verify-failure-diagnostics", "unavailable-resource", "load",
                "Retained draft", "notification", NextAction: "Retry later.",
                SafeDiagnostics: new Dictionary<string, string>
                {
                    ["errorClass"] = "unavailable-resource",
                    ["stage"] = "load",
                    ["token"] = "sk-live-secret",
                    ["traceId"] = "trace-internal-123",
                    ["requestId"] = "req-internal-456",
                    ["sessionId"] = "session-private-789",
                    ["detail"] = "internal-diagnostic-secret"
                },
                InternalDetail: "internal-raw-secret-999"), owner).ConfigureAwait(false);
        var diagnosticsText = V10Json.Serialize(diagnostics);
        Expect(diagnostics.SafeDiagnosticsExpandable && diagnostics.InternalDetailsRedacted &&
               diagnostics.SafeDiagnostics.ContainsKey("errorClass") &&
               diagnostics.SafeDiagnostics.ContainsKey("stage") &&
               !diagnostics.SafeDiagnostics.Keys.Any(key =>
                   key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
                   key.Contains("trace", StringComparison.OrdinalIgnoreCase) ||
                   key.Contains("request", StringComparison.OrdinalIgnoreCase) ||
                   key.Contains("session", StringComparison.OrdinalIgnoreCase)) &&
               !diagnosticsText.Contains("sk-live-secret", StringComparison.Ordinal) &&
               !diagnosticsText.Contains("trace-internal-123", StringComparison.Ordinal) &&
               !diagnosticsText.Contains("req-internal-456", StringComparison.Ordinal) &&
               !diagnosticsText.Contains("session-private-789", StringComparison.Ordinal) &&
               !diagnosticsText.Contains("internal-diagnostic-secret", StringComparison.Ordinal) &&
               !diagnosticsText.Contains("internal-raw-secret-999", StringComparison.Ordinal),
            "safe expandable diagnostics leaked secrets or unnecessary internal identifiers");
        var routedNotification = (await rt.Notifications.ListAsync(owner.Principal.PrincipalId, owner))
            .LastOrDefault(item => item.DedupeKey == "verify-failure-diagnostics");
        Expect(routedNotification is not null && routedNotification.NotificationId == diagnostics.NotificationId &&
               routedNotification.Origin == "failure-contract" &&
               routedNotification.Body.Contains("load", StringComparison.Ordinal) &&
               routedNotification.Body.Contains("Retained draft", StringComparison.Ordinal) &&
               routedNotification.Body.Contains("Retry later.", StringComparison.Ordinal) &&
               !routedNotification.Body.Contains("sk-live-secret", StringComparison.Ordinal) &&
               !routedNotification.Body.Contains("trace-internal-123", StringComparison.Ordinal) &&
               !routedNotification.Body.Contains("internal-raw-secret-999", StringComparison.Ordinal),
            "user-facing operation error was not routed through the shared notification presentation with safe content");

        await ExpectV10Async(
            () => rt.FailureContracts.RecordAsync(
                new FailureContractInput("verify-failure-bad-kind", "crash", "submit", "x"), owner),
            "failure.kind_invalid", "unknown failure kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.FailureContracts.RecordAsync(
                new FailureContractInput("verify-failure-bad-mode", "unavailable-resource", "submit", "x", "ad-hoc-panel"), owner),
            "failure.presentation_invalid", "ad hoc error panel presentation").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.FailureContracts.RecordAsync(
                new FailureContractInput("verify-failure-bad-field", "invalid-input", "submit", "x", "field",
                    ResourceId: "verify-failure-resource"), owner),
            "failure.field_required", "field validation without field path").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.FailureContracts.RecordAsync(
                new FailureContractInput("verify-failure-bad-resource-state", "revision-conflict", "submit", "x",
                    "resource-state", ResourceId: "verify-failure-resource"), owner),
            "failure.resource_state_required", "resource state without durable state").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.FailureContracts.RecordAsync(
                new FailureContractInput("verify-failure-unavailable-resource", "unavailable-resource", "load", "x"), owner),
            "failure.exists", "duplicate failure surface identity").ConfigureAwait(false);

        var inspected = await rt.FailureContracts.InspectAsync("verify-failure-diagnostics", owner).ConfigureAwait(false);
        Expect(inspected.NotificationId == diagnostics.NotificationId &&
               inspected.SafeDiagnostics["errorClass"] == "unavailable-resource" &&
               inspected.SafeDiagnosticsExpandable && inspected.InternalDetailsRedacted,
            "failure surface was not persisted with its safe expandable diagnostics");
        var listed = await rt.FailureContracts.ListAsync(owner).ConfigureAwait(false);
        Expect(listed.Any(item => item.FailureId == "verify-failure-invalid-input" && item.PresentationMode == "field") &&
               listed.Any(item => item.FailureId == "verify-failure-unknown-outcome") &&
               listed.Any(item => item.FailureId == "verify-failure-resource-state") &&
               listed.Any(item => item.FailureId == "verify-failure-diagnostics"),
            "failure surface list did not retain notifications, field validation and durable state entries");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-failure-stranger", PrincipalKind.User, "Failure Stranger", "failure-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.FailureContracts.InspectAsync("verify-failure-diagnostics", stranger),
            "failure.permission_denied", "foreign failure surface inspect").ConfigureAwait(false);
        var strangerList = await rt.FailureContracts.ListAsync(stranger).ConfigureAwait(false);
        Expect(strangerList.Count == 0, "foreign principal listed another principal's failure surfaces");

        return "invalid input, unsupported capability, missing dependency, required/denied permission, revision conflict, unavailable resource, quota, cancellation and unknown outcome are distinguishable with failed stage, retained work and next action; user-facing operation errors route through shared notification presentation; field validation and durable state stay at the affected resource without duplicate disruptive messages; expandable safe diagnostics exclude secrets and internal identifiers; surfaces are persisted and principal-isolated";
    }

    private async Task<string> ReferencePlacementsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var source = new ResourceRef("verify-ref-source", ownerId, "document");
        var host = new ResourceRef("verify-ref-host", ownerId, "document");
        var source2 = new ResourceRef("verify-ref-source-2", ownerId, "document");
        var source3 = new ResourceRef("verify-ref-source-3", ownerId, "document");
        var sourceRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source, "Source Doc", "document", "1.0.0", "document", Classification.Private,
                "original-v1 content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host, "Host Doc", "document", "1.0.0", "document", Classification.Private,
                "host content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source2, "Replacement Doc", "document", "1.0.0", "document",
                Classification.Private, "replacement content", null, null), owner).ConfigureAwait(false);
        var source3Record = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source3, "Missing Soon Doc", "document", "1.0.0", "document",
                Classification.Private, "missing source content", null, null), owner).ConfigureAwait(false);

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-ref-member", PrincipalKind.User, "Reference Member", "ref-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        foreach (var target in new[] { source, source2, source3 })
        {
            _ = await rt.Permissions.IssueGrantAsync(
                new GrantInput(memberId, "resource.read", target.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        }

        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "resource.write", host.IdentityKey, ["write"]), owner).ConfigureAwait(false);

        var cachedAt = new DateTimeOffset(2026, 12, 19, 15, 0, 0, TimeSpan.Zero);
        var main = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-ref-placement", host, "host-object-1", source, "section-a", "live",
                CachedContent: "stale-cache", CachedRevision: "0", LastSuccessfulUpdate: cachedAt, RetainCache: true,
                Width: 320, Margin: 16), member).ConfigureAwait(false);
        Expect(main.PrincipalId == memberId && main.State == "active" &&
               main.Source.IdentityKey == source.IdentityKey &&
               main.Host.IdentityKey == host.IdentityKey &&
               main.Section == "section-a" && main.UpdatePolicy == "live" &&
               main.Width == 320 && main.Margin == 16 && main.RetainCache,
            "reference placement did not retain host, source, section, layout and cache settings separately");

        var available = await rt.ReferencePlacements.ResolveAsync("verify-ref-placement", member).ConfigureAwait(false);
        var sourceRevision = sourceRecord.Ref.Revision ?? "1";
        Expect(available.Label == "available" && available.Available && available.ContentVisible &&
               available.Content == "original-v1 content" && available.Revision == sourceRevision &&
               available.LastSuccessfulUpdate is not null && available.SearchVisible &&
               available.AgentContextVisible &&
               available.PermittedMetadata.Any(item => item == "placement:verify-ref-placement") &&
               available.PermittedMetadata.Any(item => item == "reason:available"),
            "available reference placement did not resolve the original content and metadata");

        var committed = await rt.Resources.CommitAsync(source, sourceRevision,
            new ChangeSet("Update source", "original-v2 content"), owner).ConfigureAwait(false);
        var failedRefresh = await rt.ReferencePlacements.ReportRefreshFailureAsync("verify-ref-placement",
            "provider timeout", member).ConfigureAwait(false);
        Expect(failedRefresh.Label == "failed-refresh" && !failedRefresh.Available &&
               !failedRefresh.ContentVisible && failedRefresh.Content is null &&
               failedRefresh.PermittedMetadata.Any(item => item == "reason:failed-refresh"),
            "failed refresh was not distinctly labelled with permitted placement metadata");

        var retried = await rt.ReferencePlacements.RetryAsync("verify-ref-placement", member).ConfigureAwait(false);
        Expect(retried.Label == "available" && retried.Available && retried.ContentVisible &&
               retried.Content == "original-v2 content" && retried.Revision == committed.Revision &&
               retried.SearchVisible && retried.AgentContextVisible,
            "retry did not re-resolve the same target and refresh the source content");
        var retriedPlacement = await rt.ReferencePlacements.InspectAsync("verify-ref-placement", member).ConfigureAwait(false);
        Expect(retriedPlacement.Source.IdentityKey == source.IdentityKey &&
               retriedPlacement.Section == "section-a" &&
               retriedPlacement.CachedContent == "original-v2 content" &&
               retriedPlacement.CachedRevision == committed.Revision &&
               retriedPlacement.LastSuccessfulUpdate is not null,
            "retry changed the reference target or did not update the cached revision/last successful update");

        var offline = await rt.ReferencePlacements.SetOfflineAsync("verify-ref-placement", true, member).ConfigureAwait(false);
        Expect(offline.Label == "offline-cached" && offline.Available && offline.ContentVisible &&
               offline.Content == "original-v2 content" && offline.Revision == committed.Revision &&
               offline.LastSuccessfulUpdate is not null &&
               offline.PermittedMetadata.Any(item => item == "reason:offline-cached"),
            "offline cached content did not display its revision, last successful update and metadata");

        var revoked = await rt.Permissions.RevokeAccessAsync(memberId, source, "revoked for verification", owner).ConfigureAwait(false);
        Expect(revoked.Fenced, "test precondition failed: access grant was not revoked");
        var denied = await rt.ReferencePlacements.ResolveAsync("verify-ref-placement", member).ConfigureAwait(false);
        var deniedText = V10Json.Serialize(denied);
        Expect(denied.Label == "denied-access" && !denied.Available && !denied.ContentVisible &&
               denied.Content is null && denied.Revision is null && !denied.SearchVisible &&
               !denied.AgentContextVisible &&
               denied.PermittedMetadata.Any(item => item == "reason:denied-access") &&
               denied.PermittedMetadata.Any(item => item == "section:section-a") &&
               !deniedText.Contains("original-v2 content", StringComparison.Ordinal) &&
               !deniedText.Contains("stale-cache", StringComparison.Ordinal),
            "revoked access did not remove cached/original content from rendered references, search and agent context while keeping permitted placement metadata");
        var remaining = await rt.ReferencePlacements.InspectAsync("verify-ref-placement", member).ConfigureAwait(false);
        Expect(remaining.State == "active" && remaining.Section == "section-a" &&
               remaining.HostObject == "host-object-1",
            "remaining placement lost its permitted metadata after access revocation");
        var onlineAgain = await rt.ReferencePlacements.SetOfflineAsync("verify-ref-placement", false, member).ConfigureAwait(false);
        Expect(onlineAgain.Label == "denied-access" && !onlineAgain.ContentVisible && onlineAgain.Content is null,
            "revoked access became visible again after leaving offline cached content");

        await ExpectV10Async(
            () => rt.ReferencePlacements.LocateSourceAsync("verify-ref-placement",
                new ReferenceLocateRequest(source2, "section-new", ExplicitChoice: false, PreviewShown: true), member),
            "reference.locate_requires_choice", "locate source without explicit choice").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.LocateSourceAsync("verify-ref-placement",
                new ReferenceLocateRequest(source2, "section-new", ExplicitChoice: true, PreviewShown: false), member),
            "reference.locate_requires_choice", "locate source without preview").ConfigureAwait(false);
        var located = await rt.ReferencePlacements.LocateSourceAsync("verify-ref-placement",
            new ReferenceLocateRequest(source2, "section-new", ExplicitChoice: true, PreviewShown: true), member).ConfigureAwait(false);
        Expect(located.Label == "available" && located.Content == "replacement content" &&
               located.PermittedMetadata.Any(item => item == "section:section-new"),
            "explicit locate source choice and preview did not re-resolve the newly selected source: " + V10Json.Serialize(located));
        var locatedPlacement = await rt.ReferencePlacements.InspectAsync("verify-ref-placement", member).ConfigureAwait(false);
        Expect(locatedPlacement.Source.IdentityKey == source2.IdentityKey && locatedPlacement.Section == "section-new",
            "locate source did not apply the explicitly selected original and section");

        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-ref-placement-deleted", host, "host-object-2", source2, "section-b", "live"),
            member).ConfigureAwait(false);
        _ = await rt.ReferencePlacements.ReportRefreshFailureAsync("verify-ref-placement-deleted", "simulate", member).ConfigureAwait(false);
        var markedDeleted = await rt.ReferencePlacements.MarkSectionDeletedAsync("verify-ref-placement-deleted", "section-b", member).ConfigureAwait(false);
        Expect(markedDeleted.SectionDeleted, "section deletion was not recorded on the placement");
        var deletedSection = await rt.ReferencePlacements.ResolveAsync("verify-ref-placement-deleted", member).ConfigureAwait(false);
        Expect(deletedSection.Label == "deleted-section" && !deletedSection.Available &&
               !deletedSection.ContentVisible && deletedSection.Content is null &&
               deletedSection.PermittedMetadata.Any(item => item == "reason:deleted-section"),
            "deleted section was not distinctly labelled with permitted placement metadata");

        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-ref-placement-missing", host, "host-object-3", source3, "section-c", "live"),
            member).ConfigureAwait(false);
        await rt.Resources.SetLifecycleAsync(source3, "trashed", source3Record.Ref.Revision, owner).ConfigureAwait(false);
        var trashedSource3 = await rt.Resources.ResolveAsync(source3, owner).ConfigureAwait(false);
        await rt.Resources.SetLifecycleAsync(source3, "deleted",
            trashedSource3.Resource?.Ref.Revision ?? source3Record.Ref.Revision, owner).ConfigureAwait(false);
        var missingSource = await rt.ReferencePlacements.ResolveAsync("verify-ref-placement-missing", member).ConfigureAwait(false);
        Expect(missingSource.Label == "missing-source" && !missingSource.Available &&
               !missingSource.ContentVisible && missingSource.Content is null &&
               !missingSource.SearchVisible && !missingSource.AgentContextVisible &&
               missingSource.PermittedMetadata.Any(item => item == "reason:missing-source") &&
               missingSource.PermittedMetadata.Any(item => item == "section:section-c"),
            "missing source was not distinctly labelled with permitted placement metadata");

        var unretained = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-ref-placement-unretained", host, "host-object-4", source2, "section-d", "live",
                CachedContent: "not-retained", CachedRevision: "1", LastSuccessfulUpdate: cachedAt, RetainCache: false),
            member).ConfigureAwait(false);
        Expect(!unretained.RetainCache && unretained.CachedContent is null && unretained.CachedRevision is null &&
               unretained.LastSuccessfulUpdate is null,
            "unretained placement retained cached content against its retention setting");
        var offlineUnavailable = await rt.ReferencePlacements.SetOfflineAsync("verify-ref-placement-unretained", true, member).ConfigureAwait(false);
        Expect(offlineUnavailable.Label == "offline-unavailable" && !offlineUnavailable.Available &&
               !offlineUnavailable.ContentVisible && offlineUnavailable.Content is null &&
               offlineUnavailable.Revision is null &&
               offlineUnavailable.PermittedMetadata.Any(item => item == "reason:offline-unavailable"),
            "offline placement without permitted retention did not hide cached content");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-ref-stranger", PrincipalKind.User, "Reference Stranger", "ref-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.InspectAsync("verify-ref-placement", stranger),
            "placement.permission_denied", "foreign placement inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.ResolveAsync("verify-ref-placement", stranger),
            "placement.permission_denied", "foreign placement resolve").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.InspectAsync("verify-ref-placement-unknown", member),
            "placement.not_found", "unknown placement inspect").ConfigureAwait(false);

        return "missing source, deleted section, denied access, offline cached content and failed refresh carry distinct labels; cached content shows its revision and last successful update only under retention and current access; retry re-resolves the same target; locate source requires explicit choice and preview; revocation removes content from rendered references, search and agent context while the placement keeps permitted metadata and remains inspectable";
    }

    private async Task<string> ReferenceInspectorAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var host = new ResourceRef("verify-insp-host", ownerId, "document");
        var orig = new ResourceRef("verify-insp-orig", ownerId, "document");
        var otherOrig = new ResourceRef("verify-insp-other", ownerId, "document");
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host, "Inspector Host", "document", "1.0.0", "document",
                Classification.Private, "host inspector content", null, null), owner).ConfigureAwait(false);
        var origRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(orig, "Inspector Original", "document", "1.0.0", "document",
                Classification.Private, "inspector original content", null, null), owner).ConfigureAwait(false);
        var otherRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(otherOrig, "Other Original", "document", "1.0.0", "document",
                Classification.Private, "other original content", null, null), owner).ConfigureAwait(false);
        var origRev = origRecord.Ref.Revision ?? "1";
        var otherRev = otherRecord.Ref.Revision ?? "1";

        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-insp-placement", host, "host-object-inspector", orig,
                "section-one", "pinned", PinnedRevision: origRev, SourceApp: "Docs",
                OriginalName: "Inspector Original"), owner).ConfigureAwait(false);
        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-insp-placement-2", host, "host-object-inspector-2", orig,
                "section-one", "live", SourceApp: "Docs", OriginalName: "Inspector Original"),
            owner).ConfigureAwait(false);

        var inspector = await rt.ReferencePlacements.GetInspectorAsync("verify-insp-placement", owner).ConfigureAwait(false);
        Expect(inspector.PlacementId == "verify-insp-placement" &&
               inspector.Header.Contains("host-object-inspector", StringComparison.Ordinal) &&
               inspector.Header.Contains("Source details", StringComparison.OrdinalIgnoreCase) &&
               inspector.Original.Contains("Inspector Original", StringComparison.Ordinal) &&
               inspector.Original.Contains(orig.ResourceId, StringComparison.Ordinal) &&
               inspector.Section == "section-one" && inspector.RevisionPolicy == "Pinned" &&
               inspector.Access == "allowed" && inspector.UpdateState == "available" &&
               inspector.ActionRows.SequenceEqual(
                   ["open-original", "reveal-in-files", "change-section", "make-independent-copy", "remove-appearance"],
                   StringComparer.Ordinal) &&
               inspector.CanOpenOriginal && inspector.CanRevealInFiles &&
               inspector.CanChangeSection && inspector.CanMakeIndependentCopy &&
               inspector.CanRemoveAppearance,
            "reference inspector did not expose placement header, labelled fields and separate action rows");
        var grantsOrigBefore = (await rt.Permissions.ListGrantsAsync(null, orig, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();

        var previewSame = await rt.ReferencePlacements.PreviewSectionChangeAsync(
            new ReferenceSectionChangeRequest("verify-insp-preview-same", "verify-insp-placement", "section-two"),
            owner).ConfigureAwait(false);
        Expect(previewSame.PreviewId == "verify-insp-preview-same" &&
               previewSame.PlacementId == "verify-insp-placement" &&
               previewSame.HostId == host.ResourceId &&
               previewSame.Original.IdentityKey == orig.IdentityKey &&
               previewSame.SameOriginal && !previewSame.DeliberatelyReselectedOriginal &&
               previewSame.NewSection == "section-two" && previewSame.Eligible &&
               !previewSame.Applied && previewSame.State == "preview" &&
               (previewSame.Message ?? string.Empty).Contains("Apply reference", StringComparison.OrdinalIgnoreCase),
            "change section preview for the same original did not remain unapplied before Apply reference");
        var stillOne = await rt.ReferencePlacements.InspectAsync("verify-insp-placement", owner).ConfigureAwait(false);
        Expect(stillOne.Section == "section-one", "preview applied the section change before Apply reference");
        var appliedSame = await rt.ReferencePlacements.ApplySectionChangeAsync("verify-insp-preview-same", owner).ConfigureAwait(false);
        Expect(appliedSame.Applied && appliedSame.State == "applied" &&
               appliedSame.SameOriginal && appliedSame.NewSection == "section-two" &&
               (appliedSame.Message ?? string.Empty).Contains("Apply reference", StringComparison.OrdinalIgnoreCase),
            "Apply reference did not apply the previewed unchanged-original section change");
        var afterSame = await rt.ReferencePlacements.InspectAsync("verify-insp-placement", owner).ConfigureAwait(false);
        var otherAfterSame = await rt.ReferencePlacements.InspectAsync("verify-insp-placement-2", owner).ConfigureAwait(false);
        var origAfterSame = await rt.Resources.ResolveAsync(orig, owner).ConfigureAwait(false);
        Expect(afterSame.Section == "section-two" && afterSame.Source.IdentityKey == orig.IdentityKey &&
               otherAfterSame.State == "active" && otherAfterSame.Section == "section-one" &&
               origAfterSame.Resource?.Content == "inspector original content" &&
               origAfterSame.Resource.Ref.Revision == origRev,
            "applied section change updated the wrong placement or changed the original source");
        var grantsOrigAfterSame = (await rt.Permissions.ListGrantsAsync(null, orig, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        Expect(grantsOrigAfterSame.SequenceEqual(grantsOrigBefore, StringComparer.Ordinal),
            "section change altered source permissions");

        await ExpectV10Async(
            () => rt.ReferencePlacements.PreviewSectionChangeAsync(
                new ReferenceSectionChangeRequest("verify-insp-preview-same", "verify-insp-placement", "section-dup"),
                owner),
            "inspector.preview_exists", "duplicate reference section preview identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.ApplySectionChangeAsync("verify-insp-preview-same", owner),
            "inspector.preview_already_applied", "applying an already applied section preview").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.ApplySectionChangeAsync("verify-insp-preview-missing", owner),
            "inspector.preview_not_found", "applying an unknown section preview").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.PreviewSectionChangeAsync(
                new ReferenceSectionChangeRequest("verify-insp-preview-empty", "verify-insp-placement", ""),
                owner),
            "inspector.section_required", "empty section change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.PreviewSectionChangeAsync(
                new ReferenceSectionChangeRequest("verify-insp-preview-unavailable", "verify-insp-placement", "section-x",
                    new ResourceRef("verify-insp-missing-orig", ownerId, "document")), owner),
            "inspector.section_target_unavailable", "ineligible reselected original").ConfigureAwait(false);

        var grantsOtherBefore = (await rt.Permissions.ListGrantsAsync(null, otherOrig, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var previewNew = await rt.ReferencePlacements.PreviewSectionChangeAsync(
            new ReferenceSectionChangeRequest("verify-insp-preview-new", "verify-insp-placement", "section-three",
                otherOrig), owner).ConfigureAwait(false);
        Expect(previewNew.Original.IdentityKey == otherOrig.IdentityKey &&
               !previewNew.SameOriginal && previewNew.DeliberatelyReselectedOriginal &&
               previewNew.NewSection == "section-three" && previewNew.Eligible &&
               !previewNew.Applied && previewNew.State == "preview",
            "change section preview did not identify the deliberately reselected original");
        var beforeReselect = await rt.ReferencePlacements.InspectAsync("verify-insp-placement", owner).ConfigureAwait(false);
        Expect(beforeReselect.Source.IdentityKey == orig.IdentityKey && beforeReselect.Section == "section-two",
            "preview applied the reselected source before Apply reference");
        var appliedNew = await rt.ReferencePlacements.ApplySectionChangeAsync("verify-insp-preview-new", owner).ConfigureAwait(false);
        Expect(appliedNew.Applied && appliedNew.State == "applied" &&
               !appliedNew.SameOriginal && appliedNew.DeliberatelyReselectedOriginal &&
               appliedNew.Original.IdentityKey == otherOrig.IdentityKey &&
               appliedNew.NewSection == "section-three",
            "Apply reference did not apply the deliberately reselected original section");
        var afterReselect = await rt.ReferencePlacements.InspectAsync("verify-insp-placement", owner).ConfigureAwait(false);
        var origAfterReselect = await rt.Resources.ResolveAsync(orig, owner).ConfigureAwait(false);
        var otherAfterReselect = await rt.Resources.ResolveAsync(otherOrig, owner).ConfigureAwait(false);
        var otherPlacementAfterReselect = await rt.ReferencePlacements.InspectAsync("verify-insp-placement-2", owner).ConfigureAwait(false);
        var grantsOtherAfter = (await rt.Permissions.ListGrantsAsync(null, otherOrig, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        Expect(afterReselect.Source.IdentityKey == otherOrig.IdentityKey &&
               afterReselect.Section == "section-three" &&
               origAfterReselect.Resource?.Content == "inspector original content" &&
               origAfterReselect.Resource.Ref.Revision == origRev &&
               otherAfterReselect.Resource?.Content == "other original content" &&
               otherAfterReselect.Resource.Ref.Revision == otherRev &&
               otherPlacementAfterReselect.State == "active" &&
               otherPlacementAfterReselect.Source.IdentityKey == orig.IdentityKey &&
               grantsOtherBefore.SequenceEqual(grantsOtherAfter, StringComparer.Ordinal),
            "reselected section change modified an original, another placement or source permissions");

        var host2 = new ResourceRef("verify-insp-undo-host", ownerId, "document");
        var source2 = new ResourceRef("verify-insp-undo-orig", ownerId, "document");
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host2, "Undo Host", "document", "1.0.0", "document",
                Classification.Private, "undo host content", null, null), owner).ConfigureAwait(false);
        var source2Record = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source2, "Undo Source", "document", "1.0.0", "document",
                Classification.Private, "undo source content", null, null), owner).ConfigureAwait(false);
        var source2Rev = source2Record.Ref.Revision ?? "1";
        var undoOwner = await rt.RegisterAndAuthenticateAsync("user:verify-insp-undo-owner", PrincipalKind.User,
            "Inspector Undo Owner", "insp-undo-pass").ConfigureAwait(false);
        var undoOwnerId = undoOwner.Principal.PrincipalId;
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(undoOwnerId, "resource.read", host2.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(undoOwnerId, "resource.write", host2.IdentityKey, ["write"]), owner).ConfigureAwait(false);
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(undoOwnerId, "resource.read", source2.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-insp-undo-placement", host2, "undo-host-object", source2,
                "undo-section", "live", SourceApp: "Docs", OriginalName: "Undo Source"), undoOwner).ConfigureAwait(false);
        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-insp-undo-other", host2, "undo-other-object", source2,
                "undo-other-section", "live", SourceApp: "Docs", OriginalName: "Undo Source"), owner).ConfigureAwait(false);
        var source2GrantsBefore = (await rt.Permissions.ListGrantsAsync(null, source2, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var undoRemoval = await rt.ReferencePlacements.RemoveAppearanceUndoableAsync(
            "verify-insp-undo-placement", undoOwner).ConfigureAwait(false);
        Expect(undoRemoval.Removed && undoRemoval.State == "removed" &&
               undoRemoval.UndoRecorded && !string.IsNullOrWhiteSpace(undoRemoval.UndoRecordId) &&
               !undoRemoval.SourceDeleted && !undoRemoval.SourceAccessRevoked &&
               !undoRemoval.OtherAppearancesAccessRevoked &&
               (undoRemoval.Message ?? string.Empty).Contains("undoable host edit", StringComparison.OrdinalIgnoreCase),
            "remove appearance was not recorded as an undoable host edit or affected source permissions");
        var source2AfterRemoval = await rt.Resources.ResolveAsync(source2, owner).ConfigureAwait(false);
        var otherAfterRemoval = await rt.ReferencePlacements.InspectAsync("verify-insp-undo-other", owner).ConfigureAwait(false);
        var undoHistoryBefore = await rt.Undo.InspectAsync(undoOwner.Scope, undoOwner).ConfigureAwait(false);
        Expect(source2AfterRemoval.Resource?.Content == "undo source content" &&
               source2AfterRemoval.Resource.Ref.Revision == source2Rev &&
               otherAfterRemoval.State == "active" && undoHistoryBefore.Undoable.Count == 1 &&
               undoHistoryBefore.Undoable[0].Resource.IdentityKey == host2.IdentityKey,
            "undoable removal deleted the source, revoked another appearance or did not record host undo");
        var undone = await rt.Undo.UndoAsync(undoOwner.Scope, undoOwner).ConfigureAwait(false);
        Expect(undone.Action == "undo" && undone.PreservedExternalEffects is not null &&
               undone.PreservedExternalEffects.Count == 0,
            "canonical undo did not apply the reference appearance inverse");
        var restored = await rt.ReferencePlacements.InspectAsync("verify-insp-undo-placement", undoOwner).ConfigureAwait(false);
        var source2AfterUndo = await rt.Resources.ResolveAsync(source2, owner).ConfigureAwait(false);
        var otherAfterUndo = await rt.ReferencePlacements.InspectAsync("verify-insp-undo-other", owner).ConfigureAwait(false);
        Expect(restored.State == "active" && restored.Section == "undo-section" &&
               restored.Source.IdentityKey == source2.IdentityKey &&
               source2AfterUndo.Resource?.Content == "undo source content" &&
               source2AfterUndo.Resource.Ref.Revision == source2Rev &&
               otherAfterUndo.State == "active",
            "undo did not restore the appearance while preserving the source and another appearance");
        var redone = await rt.Undo.RedoAsync(undoOwner.Scope, undoOwner).ConfigureAwait(false);
        Expect(redone.Action == "redo", "canonical redo did not reapply the host removal");
        var afterRedo = await rt.ReferencePlacements.InspectAsync("verify-insp-undo-placement", undoOwner).ConfigureAwait(false);
        var source2AfterRedo = await rt.Resources.ResolveAsync(source2, owner).ConfigureAwait(false);
        Expect(afterRedo.State == "removed" &&
               source2AfterRedo.Resource?.Content == "undo source content" &&
               source2AfterRedo.Resource.Ref.Revision == source2Rev,
            "redo did not reapply removal or changed the original source");
        var source2GrantsAfter = (await rt.Permissions.ListGrantsAsync(null, source2, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        Expect(source2GrantsAfter.SequenceEqual(source2GrantsBefore, StringComparer.Ordinal),
            "undoable removal or undo/redo changed source permissions");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-insp-stranger", PrincipalKind.User, "Inspector Stranger", "insp-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.GetInspectorAsync("verify-insp-placement", stranger),
            "placement.permission_denied", "foreign reference inspector").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.PreviewSectionChangeAsync(
                new ReferenceSectionChangeRequest("verify-insp-stranger-preview", "verify-insp-placement", "section-z"),
                stranger),
            "placement.permission_denied", "foreign section preview").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.ApplySectionChangeAsync("verify-insp-preview-same", stranger),
            "inspector.preview_permission_denied", "foreign section preview apply").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.RemoveAppearanceUndoableAsync("verify-insp-placement", stranger),
            "placement.permission_denied", "foreign undoable appearance removal").ConfigureAwait(false);

        return "Source details opens in the right inspector with placement header, Original/Section/Revision policy/Access/Update state labelled fields and separate Open original/Reveal in Files/Change section/Make independent copy/Remove appearance rows; Change section previews eligible regions of the same or deliberately reselected original and applies only through Apply reference; removing an appearance is an undoable host edit that neither deletes the source nor revokes another appearance's access";
    }

    private async Task<string> ProportionateLinkingAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var supported = new (string HostKind, string App, string TargetType)[]
        {
            ("Data.chart", "Data", "data-series"),
            ("Flow.write-section", "Flow", "document-section"),
            ("Boards.embedded-canvas", "Boards", "canvas-page")
        };
        foreach (var example in supported)
        {
            var offer = await rt.ProportionateLinks.EvaluateOfferAsync(example.HostKind, example.TargetType, owner).ConfigureAwait(false);
            Expect(offer.LiveLinkOffered && offer.Offer == "live-link" &&
                   offer.HostApp == example.App && offer.Alternatives.Count == 0 &&
                   !offer.InertLiveLinkControl && !string.IsNullOrWhiteSpace(offer.Reason),
                $"supported example {example.HostKind} did not offer a meaningful live link");
        }

        var declaration = await rt.ProportionateLinks.DeclareHostAsync(
            new LinkHostDeclaration("Custom.embed", "Custom", ["custom.object"], true, true), owner).ConfigureAwait(false);
        Expect(declaration.HostKind == "Custom.embed" && declaration.SupportedTargetTypes.SequenceEqual(["custom.object"], StringComparer.Ordinal),
            "host link declaration was not retained");
        var customOffer = await rt.ProportionateLinks.EvaluateOfferAsync("Custom.embed", "custom.object", owner).ConfigureAwait(false);
        Expect(customOffer.LiveLinkOffered && customOffer.Offer == "live-link" && !customOffer.InertLiveLinkControl,
            "declared compatible host did not offer a live link");
        var customMismatch = await rt.ProportionateLinks.EvaluateOfferAsync("Custom.embed", "binary-archive", owner).ConfigureAwait(false);
        Expect(!customMismatch.LiveLinkOffered && customMismatch.Offer == "independent-copy-or-export" &&
               customMismatch.Alternatives.SequenceEqual(["independent-copy", "export"], StringComparer.Ordinal) &&
               !customMismatch.InertLiveLinkControl,
            "incompatible declared destination did not offer independent copy/export without an inert live-link control");

        var incompatible = await rt.ProportionateLinks.EvaluateOfferAsync("Data.chart", "video-stream", owner).ConfigureAwait(false);
        Expect(!incompatible.LiveLinkOffered && incompatible.Offer == "independent-copy-or-export" &&
               incompatible.Alternatives.Contains("independent-copy", StringComparer.Ordinal) &&
               incompatible.Alternatives.Contains("export", StringComparer.Ordinal) &&
               !incompatible.InertLiveLinkControl &&
               incompatible.Reason.Contains("independent copy", StringComparison.OrdinalIgnoreCase),
            "incompatible destination did not offer a supported independent copy or explicit export");
        var unknownHost = await rt.ProportionateLinks.EvaluateOfferAsync("Unknown.host", "data-series", owner).ConfigureAwait(false);
        Expect(!unknownHost.LiveLinkOffered && unknownHost.Offer == "independent-copy-or-export" &&
               unknownHost.Alternatives.SequenceEqual(["independent-copy", "export"], StringComparer.Ordinal) &&
               !unknownHost.InertLiveLinkControl && !string.IsNullOrWhiteSpace(unknownHost.Reason),
            "unknown host did not fall back to independent copy/export without an inert live link");
        await ExpectV10Async(
            () => rt.ProportionateLinks.DeclareHostAsync(
                new LinkHostDeclaration("Bad.host", "Bad", [], true, true), owner),
            "link.host_targets_required", "host declaration without supported target types").ConfigureAwait(false);

        var original = new ResourceRef("verify-pl-original", ownerId, "document");
        var host = new ResourceRef("verify-pl-host", ownerId, "document");
        var originalRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(original, "Canvas Page", "document", "1.0.0", "document", Classification.Private,
                "canvas page content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host, "Flow Host", "document", "1.0.0", "document", Classification.Private,
                "flow host content", null, null), owner).ConfigureAwait(false);
        var originalRevision = originalRecord.Ref.Revision ?? "1";

        var link = await rt.LiveReferences.CreateAsync(
            new LiveReferenceRequest(host, original, "follow-latest", Relation: "embed", Anchor: "canvas"), owner).ConfigureAwait(false);
        var resolved = await rt.LiveReferences.ResolveAsync(link.LinkId, owner).ConfigureAwait(false);
        Expect(resolved.Available && resolved.State == "active" && resolved.FollowsLatest &&
               resolved.Content == "canvas page content" && resolved.Revision == originalRevision,
            "live reference to a displayable source did not resolve the original content");

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-pl-member", PrincipalKind.User, "Link Member", "pl-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        var grantsBefore = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        var memberResolution = await rt.LiveReferences.ResolveAsync(link.LinkId, member).ConfigureAwait(false);
        Expect(!memberResolution.Available && memberResolution.State == "denied" &&
               memberResolution.Content is null && memberResolution.Title is null,
            "a live reference granted access to its source without a source grant");
        var grantsAfter = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfter.Count == grantsBefore.Count,
            "live reference resolution issued an access grant for its source");

        _ = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-pl-placement", host, "host-object-pl", original, "canvas", "live"),
            owner).ConfigureAwait(false);
        var placed = await rt.ReferencePlacements.ResolveAsync("verify-pl-placement", owner).ConfigureAwait(false);
        Expect(placed.Available && placed.Content == "canvas page content",
            "test precondition failed: placement did not resolve the original");
        var removal = await rt.ProportionateLinks.RemoveAppearanceAsync("verify-pl-placement", owner).ConfigureAwait(false);
        Expect(removal.State == "removed" && !removal.OriginalDeleted &&
               removal.OriginalState == "Available" &&
               removal.OriginalContent == "canvas page content" &&
               removal.OriginalRevision == originalRevision &&
               removal.Original.IdentityKey == original.IdentityKey,
            "removing an appearance deleted or changed the original resource");
        var originalAfterRemoval = await rt.Resources.ResolveAsync(original, owner).ConfigureAwait(false);
        Expect(originalAfterRemoval.Availability == ResourceAvailability.Available &&
               originalAfterRemoval.Resource is not null &&
               originalAfterRemoval.Resource.Content == "canvas page content" &&
               originalAfterRemoval.Resource.Ref.Revision == originalRevision,
            "original resource was not preserved after removing its appearance");

        return "Data chart, Flow write section and Boards embedded canvas host declarations offer meaningful live links; incompatible/unknown destinations offer independent copy or explicit export with no inert live-link control; a live reference does not grant source access or issue a source grant; removing an appearance preserves the original resource and its content/revision";
    }

    private async Task<string> PlacementOwnershipAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var original = new ResourceRef("verify-po-original", ownerId, "document");
        var host = new ResourceRef("verify-po-host", ownerId, "document");
        var destination = new ResourceRef("verify-po-destination", ownerId, "document");
        var originalRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(original, "Quarterly Plan", "document", "1.0.0", "document",
                Classification.Private, "owned original text", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host, "Host Document", "document", "1.0.0", "document",
                Classification.Private, "host document content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(destination, "Destination Document", "document", "1.0.0", "document",
                Classification.Private, "destination document content", null, null), owner).ConfigureAwait(false);
        var originalRevision = originalRecord.Ref.Revision ?? "1";

        var placement = await rt.ReferencePlacements.CreateAsync(
            new ReferencePlacementRequest("verify-po-placement", host, "host-object-po", original, "section-one",
                "pinned", PinnedRevision: originalRevision, Width: 300, Margin: 12,
                SourceApp: "Docs", OriginalName: "Quarterly Plan"), owner).ConfigureAwait(false);
        Expect(placement.Source.IdentityKey == original.IdentityKey &&
               placement.Host.IdentityKey == host.IdentityKey &&
               placement.Section == "section-one" && placement.UpdatePolicy == "pinned" &&
               placement.PinnedRevision == originalRevision,
            "reference placement did not point at separately owned content with its own selection/policy");

        var details = await rt.ReferencePlacements.GetSourceDetailsAsync("verify-po-placement", owner).ConfigureAwait(false);
        Expect(details.App == "Docs" && details.OriginalName == "Quarterly Plan" &&
               details.SelectedSection == "section-one" && details.Policy == "pinned" &&
               details.PolicyLabel == "Pinned" && details.HostObject == "host-object-po" &&
               details.Source.IdentityKey == original.IdentityKey &&
               details.PinnedRevision == originalRevision && details.SeparateOwnedContent,
            "Source details did not expose app, original name, selected section, policy and separate ownership");

        var duplicate = await rt.ReferencePlacements.DuplicateAsync("verify-po-placement", "verify-po-duplicate",
            "host-object-po-2", owner).ConfigureAwait(false);
        Expect(duplicate.PlacementId == "verify-po-duplicate" &&
               duplicate.HostObject == "host-object-po-2" &&
               duplicate.Source.IdentityKey == original.IdentityKey &&
               duplicate.Section == "section-one" && duplicate.UpdatePolicy == "pinned" &&
               duplicate.PinnedRevision == originalRevision &&
               duplicate.State == "active",
            "duplicate placement did not create another appearance of the same original");
        var duplicateResolved = await rt.ReferencePlacements.ResolveAsync("verify-po-duplicate", owner).ConfigureAwait(false);
        Expect(duplicateResolved.Available && duplicateResolved.Content == "owned original text" &&
               duplicateResolved.Revision == originalRevision,
            "duplicate placement did not resolve the shared original content");
        var duplicateDetails = await rt.ReferencePlacements.GetSourceDetailsAsync("verify-po-duplicate", owner).ConfigureAwait(false);
        Expect(duplicateDetails.App == "Docs" && duplicateDetails.OriginalName == "Quarterly Plan" &&
               duplicateDetails.PolicyLabel == "Pinned",
            "duplicate placement lost the original Source details");
        await ExpectV10Async(
            () => rt.ReferencePlacements.DuplicateAsync("verify-po-placement", "verify-po-duplicate",
                "host-object-po-3", owner),
            "placement.exists", "duplicate placement using an existing identity").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.ReferencePlacements.MakeIndependentCopyAsync("verify-po-placement",
                new IndependentCopyRequest("verify-po-missing-destination", new ResourceRef("", ownerId, "document")), owner),
            "placement.destination_required", "independent copy without a chosen destination").ConfigureAwait(false);
        var copy = await rt.ReferencePlacements.MakeIndependentCopyAsync("verify-po-placement",
            new IndependentCopyRequest("verify-po-copy", destination), owner).ConfigureAwait(false);
        Expect(copy.Outcome == "copied" && copy.DistinctEditableOriginal && copy.DestinationChosen &&
               copy.SourceContentUnchanged && copy.SourcePermissionsUnchanged &&
               copy.SourceRevision == originalRevision &&
               copy.NewOriginal.IdentityKey != original.IdentityKey &&
               copy.NewOriginal.ResourceId == "verify-po-copy" &&
               copy.NewOriginal.Owner == ownerId && copy.NewOriginal.Type == original.Type,
            "make independent copy did not create a distinct original after destination choice or changed source/permissions");
        var copyResolved = await rt.Resources.ResolveAsync(copy.NewOriginal, owner).ConfigureAwait(false);
        Expect(copyResolved.Availability == ResourceAvailability.Available &&
               copyResolved.Resource is not null &&
               copyResolved.Resource.Content == "owned original text" &&
               copyResolved.Resource.Metadata is not null &&
               copyResolved.Resource.Metadata.TryGetValue("copied-from", out var copiedFrom) &&
               copiedFrom == original.IdentityKey,
            "independent copy did not start from the source content with its copy provenance");
        var copyRevision = copyResolved.Resource!.Ref.Revision ?? "1";
        var copyEdit = await rt.Resources.CommitAsync(copy.NewOriginal, copyRevision,
            new ChangeSet("Edit independent copy", "copy edited content"), owner).ConfigureAwait(false);
        var copyEdited = await rt.Resources.ResolveAsync(copy.NewOriginal.WithoutRevision(), owner).ConfigureAwait(false);
        var sourceAfterCopy = await rt.Resources.ResolveAsync(original, owner).ConfigureAwait(false);
        Expect(copyEdit.Revision != copyRevision && copyEdited.Resource?.Content == "copy edited content" &&
               sourceAfterCopy.Resource?.Content == "owned original text" &&
               sourceAfterCopy.Resource?.Ref.Revision == originalRevision,
            "independent copy was not editable independently or modified the original: " +
            V10Json.Serialize(new { copyEdit, copyEdited, sourceAfterCopy, copyRevision, originalRevision }));

        var sourceGrantsBeforeLayout = (await rt.Permissions.ListGrantsAsync(null, original, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var layout = await rt.ReferencePlacements.UpdateLayoutAsync("verify-po-placement", 480, 24, owner).ConfigureAwait(false);
        Expect(layout.Width == 480 && layout.Margin == 24 &&
               layout.Source.IdentityKey == original.IdentityKey &&
               layout.Section == "section-one" && layout.UpdatePolicy == "pinned",
            "host layout change did not retain the placement source and policy");
        var sourceAfterLayout = await rt.Resources.ResolveAsync(original, owner).ConfigureAwait(false);
        var sourceGrantsAfterLayout = (await rt.Permissions.ListGrantsAsync(null, original, owner).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        Expect(sourceAfterLayout.Resource?.Content == "owned original text" &&
               sourceAfterLayout.Resource?.Ref.Revision == originalRevision &&
               sourceGrantsBeforeLayout.SequenceEqual(sourceGrantsAfterLayout, StringComparer.Ordinal),
            "host layout width/margin change modified the original content or source permissions");
        await ExpectV10Async(
            () => rt.ReferencePlacements.UpdateLayoutAsync("verify-po-placement", -1, 0, owner),
            "placement.layout_invalid", "negative host layout").ConfigureAwait(false);

        var ownedObject = await rt.ReferencePlacements.CreateOwnedObjectAsync(
            new OwnedObjectRequest("verify-po-owned", host, "Docs", "Owned Text Object", "owned initial content"),
            owner).ConfigureAwait(false);
        Expect(ownedObject.IsPartOfHostDocument && !ownedObject.SeparateOwner &&
               ownedObject.Host.IdentityKey == host.IdentityKey &&
               ownedObject.App == "Docs" && ownedObject.Name == "Owned Text Object" &&
               ownedObject.Content == "owned initial content" &&
               !string.IsNullOrWhiteSpace(ownedObject.HostRevision),
            "owned object was not recorded as part of its host document");
        var ownedUpdated = await rt.ReferencePlacements.UpdateOwnedObjectAsync("verify-po-owned",
            "owned updated content", owner).ConfigureAwait(false);
        Expect(ownedUpdated.Content == "owned updated content" && ownedUpdated.IsPartOfHostDocument &&
               !ownedUpdated.SeparateOwner && ownedUpdated.Host.ResourceId == host.ResourceId,
            "owned object update did not stay part of its host document");
        var ownedInspected = await rt.ReferencePlacements.InspectOwnedObjectAsync("verify-po-owned", owner).ConfigureAwait(false);
        Expect(ownedInspected.Content == "owned updated content" &&
               ownedInspected.IsPartOfHostDocument && !ownedInspected.SeparateOwner,
            "owned object was not persisted with host-document ownership");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-po-stranger", PrincipalKind.User, "Placement Owner Stranger", "po-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.GetSourceDetailsAsync("verify-po-placement", stranger),
            "placement.permission_denied", "foreign Source details").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.DuplicateAsync("verify-po-placement", "verify-po-stranger-dup", "host-object-s", stranger),
            "placement.permission_denied", "foreign placement duplicate").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.MakeIndependentCopyAsync("verify-po-placement",
                new IndependentCopyRequest("verify-po-stranger-copy", destination), stranger),
            "placement.permission_denied", "foreign independent copy").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.UpdateLayoutAsync("verify-po-placement", 10, 1, stranger),
            "placement.permission_denied", "foreign host layout change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ReferencePlacements.InspectOwnedObjectAsync("verify-po-owned", stranger),
            "owned-object.permission_denied", "foreign owned object inspect").ConfigureAwait(false);

        return "owned objects remain part of their host document while reference placements point at separately owned content; Source details exposes app, original name, selected section and Live/Pinned policy; duplicate placement creates another appearance of the same original; make independent copy creates a distinct editable original after destination choice while preserving source content and permissions; host width/margin changes neither alter original content nor source permissions";
    }

    private async Task<string> OptionalMediaAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var semanticOnly = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-semantic", "verify-media-thread", "semantic content", []),
            owner).ConfigureAwait(false);
        Expect(semanticOnly.MediaStatus == "No microphone or camera" &&
               semanticOnly.MicrophoneStatus == "off" && semanticOnly.CameraStatus == "off" &&
               semanticOnly.ScreenStatus == "off" && !semanticOnly.MediaOptIn && !semanticOnly.MediaFailed &&
               semanticOnly.CheckpointState == "complete" && semanticOnly.CheckpointComplete &&
               semanticOnly.SemanticCheckpointValid && semanticOnly.SemanticContent == "semantic content" &&
               !semanticOnly.CallRecordingAllowed && !semanticOnly.PrivateScreenRecordingAllowed,
            "semantic capture without media did not state No microphone or camera with a valid checkpoint");

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-media-member", PrincipalKind.User, "Media Member", "media-member-pass").ConfigureAwait(false);
        var denied = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-denied", "verify-media-thread-member", "semantic content member", ["microphone"]),
            member).ConfigureAwait(false);
        Expect(denied.MediaOptIn && denied.MicrophoneStatus == "denied" && denied.CameraStatus == "off" &&
               denied.MediaStatus == "No microphone or camera" && denied.CheckpointComplete &&
               denied.SemanticCheckpointValid && denied.SemanticContent == "semantic content member",
            "ungranted microphone opt-in did not stay denied while semantic capture remained usable and complete");

        var micOnly = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-mic", "verify-media-thread-mic", "microphone semantic content", ["microphone"]),
            owner).ConfigureAwait(false);
        Expect(micOnly.MicrophoneStatus == "active" && micOnly.CameraStatus == "off" &&
               micOnly.ScreenStatus == "off" && micOnly.MediaStatus == "Microphone active" &&
               micOnly.MediaOptIn && !micOnly.MediaFailed && micOnly.SemanticCheckpointValid,
            "microphone opt-in did not remain separate from camera/screen with visible status");
        var camOnly = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-cam", "verify-media-thread-cam", "camera semantic content", ["camera"]),
            owner).ConfigureAwait(false);
        Expect(camOnly.CameraStatus == "active" && camOnly.MicrophoneStatus == "off" &&
               camOnly.ScreenStatus == "off" && camOnly.MediaStatus == "Camera active" &&
               camOnly.MediaOptIn && camOnly.SemanticCheckpointValid,
            "camera opt-in was not separate from microphone with visible status");
        var screenOnly = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-screen", "verify-media-thread-screen", "screen semantic content", ["screen"]),
            owner).ConfigureAwait(false);
        Expect(screenOnly.ScreenStatus == "active" && screenOnly.MicrophoneStatus == "off" &&
               screenOnly.CameraStatus == "off" && screenOnly.MediaStatus == "Screen active" &&
               screenOnly.MediaOptIn && !screenOnly.CallRecordingAllowed &&
               !screenOnly.PrivateScreenRecordingAllowed && screenOnly.SemanticCheckpointValid,
            "screen opt-in was not separate or visible, or implied call/private-screen permission");

        var callPrivate = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-call", "verify-media-thread-call", "call semantic content",
                ["screen"], CallContext: true, PrivateScreenContext: true), owner).ConfigureAwait(false);
        Expect(callPrivate.ScreenStatus == "not-permitted" &&
               callPrivate.MediaStatus == "No microphone or camera" &&
               callPrivate.CallRecordingRequested && callPrivate.PrivateScreenRecordingRequested &&
               !callPrivate.CallRecordingAllowed && !callPrivate.PrivateScreenRecordingAllowed &&
               callPrivate.CheckpointComplete && callPrivate.SemanticCheckpointValid &&
               callPrivate.SemanticContent == "call semantic content" &&
               (callPrivate.Message ?? string.Empty).Contains("does not imply", StringComparison.OrdinalIgnoreCase) &&
               (callPrivate.Message ?? string.Empty).Contains("private screen", StringComparison.OrdinalIgnoreCase),
            "semantic capture implied permission to record a call or private screen");

        var mediaFailure = await rt.OptionalMedia.RecordMediaFailureAsync("verify-media-mic", "microphone",
            "device disconnected", owner).ConfigureAwait(false);
        Expect(mediaFailure.MediaFailed && mediaFailure.MediaFailure == "microphone: device disconnected" &&
               mediaFailure.MicrophoneStatus == "failed" &&
               mediaFailure.MediaStatus == "No microphone or camera" &&
               mediaFailure.CheckpointState == "complete" && mediaFailure.CheckpointComplete &&
               mediaFailure.SemanticCheckpointValid &&
               mediaFailure.SemanticContent == "microphone semantic content" &&
               !mediaFailure.CallRecordingAllowed && !mediaFailure.PrivateScreenRecordingAllowed,
            "media failure invalidated the complete semantic checkpoint or changed semantic content");
        var inspected = await rt.OptionalMedia.InspectAsync("verify-media-mic", owner).ConfigureAwait(false);
        Expect(inspected.MediaFailed && inspected.MediaFailure == "microphone: device disconnected" &&
               inspected.SemanticContent == "microphone semantic content" &&
               inspected.CheckpointComplete && inspected.SemanticCheckpointValid,
            "optional media failure state was not persisted with the intact semantic checkpoint");

        var unavailable = await rt.OptionalMedia.StartAsync(
            new SemanticCaptureRequest("verify-media-unavailable", "verify-media-thread-unavailable",
                "unavailable semantic content", ["microphone"], MediaAvailable: false), owner).ConfigureAwait(false);
        Expect(unavailable.MediaFailed && unavailable.MicrophoneStatus == "failed" &&
               unavailable.MediaStatus == "No microphone or camera" &&
               unavailable.CheckpointComplete && unavailable.SemanticCheckpointValid &&
               unavailable.SemanticContent == "unavailable semantic content",
            "media unavailable at capture start invalidated semantic content or hid the no-microphone status");

        await ExpectV10Async(
            () => rt.OptionalMedia.StartAsync(
                new SemanticCaptureRequest("verify-media-invalid", "verify-media-thread-bad", "x", ["hologram"]), owner),
            "media.source_invalid", "unknown optional media source").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.OptionalMedia.StartAsync(
                new SemanticCaptureRequest("verify-media-invalid", "verify-media-thread-bad", "x", ["microphone", "microphone"]), owner),
            "media.source_invalid", "duplicate optional media source").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.OptionalMedia.StartAsync(
                new SemanticCaptureRequest("verify-media-mic", "verify-media-thread-dup", "duplicate", []), owner),
            "media.capture_exists", "duplicate semantic capture").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.OptionalMedia.RecordMediaFailureAsync("verify-media-mic", "hologram", "failure", owner),
            "media.source_invalid", "failure for unknown media source").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.OptionalMedia.InspectAsync("verify-media-mic", member),
            "media.permission_denied", "foreign semantic capture inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.OptionalMedia.RecordMediaFailureAsync("verify-media-mic", "microphone", "foreign", member),
            "media.permission_denied", "foreign optional media failure").ConfigureAwait(false);

        return "microphone, camera and screen are separate opt-in capabilities with visible status; semantic capture can state No microphone or camera and remains complete/valid when optional media is denied, unavailable or fails; semantic capture never implies or allows recording a call or private screen";
    }

    private async Task<string> InterruptionRecoveryAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var artifact = new ResourceRef("verify-rec-artifact", ownerId, "document");
        var artifactRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(artifact, "Interrupted Document", "document", "1.0.0", "document",
                Classification.Private, "saved revision content", null, null), owner).ConfigureAwait(false);
        var artifactRevision = artifactRecord.Ref.Revision ?? "1";

        var operationHandler = new CountingOperationHandler();
        var operationTarget = new ResourceRef("verify-rec-op-target", ownerId, "document");
        var committedOperation = await rt.Operations.ExecuteAsync(
            new OperationEnvelope("verify-rec-op-committed", rt.Owner, "resource.write", "10.1.0", operationTarget,
                "1", rt.OwnerScope, EffectClass.LocalWrite, "verify-rec-op-idem", null, "args", "recovery",
                RiskClass.Medium, rt.OwnerSession.SessionId), "args", operationHandler, owner).ConfigureAwait(false);
        Expect(committedOperation.Receipt.State == OperationState.Committed && operationHandler.Calls == 1,
            "test precondition failed: confirmed earlier commit was not recorded");

        var interruptedAt = new DateTimeOffset(2026, 12, 19, 16, 0, 0, TimeSpan.Zero);
        var unsynchronised = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["media:voice-note"] = "unsynchronised-media",
            ["source:embedded-1"] = "source-edit-pending"
        };
        var record = await rt.InterruptionRecoveries.RecordInterruptionAsync(
            new InterruptionRecordRequest("verify-rec-r1", artifact, "recovered unsaved edits", artifactRevision,
                interruptedAt, unsynchronised, ["verify-rec-op-committed", "verify-rec-op-unknown"]),
            owner).ConfigureAwait(false);
        Expect(record.RecoveryId == "verify-rec-r1" && record.PrincipalId == ownerId &&
               record.Recoverable && record.State == "recoverable" &&
               record.Resource.IdentityKey == artifact.IdentityKey &&
               record.LastSavedRevision == artifactRevision &&
               record.InterruptionTime == interruptedAt &&
               record.UnsynchronisedStatuses.Count == 2 && !record.ReconciledOwners.Any(),
            "interruption recovery record did not retain draft, saved revision, interruption time and media/source statuses");
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.RecordInterruptionAsync(
                new InterruptionRecordRequest("verify-rec-r1", artifact, "duplicate", artifactRevision), owner),
            "recovery.exists", "duplicate recovery record identity").ConfigureAwait(false);

        var banner = await rt.InterruptionRecoveries.ReopenArtifactAsync(artifact, owner).ConfigureAwait(false);
        Expect(banner.RecoveryId == "verify-rec-r1" && banner.DraftId == "recovered-draft-verify-rec-r1" &&
               banner.RecoveredDraft.Contains("recovered-draft-verify-rec-r1", StringComparison.Ordinal) &&
               banner.LastSavedRevision == artifactRevision && banner.InterruptionTimeKnown &&
               banner.InterruptionTime == interruptedAt && banner.Recoverable &&
               !banner.CreatesNewDocument && !banner.GenericSavedMessage &&
               banner.UnsynchronisedStatuses["media:voice-note"] == "unsynchronised-media" &&
               banner.UnsynchronisedStatuses["source:embedded-1"] == "source-edit-pending" &&
               (banner.Message ?? string.Empty).Contains("unsynchronised", StringComparison.OrdinalIgnoreCase),
            "reopened artifact recovery banner did not identify draft, saved revision, interruption time and own statuses");
        var inspectedBanner = await rt.InterruptionRecoveries.InspectBannerAsync("verify-rec-r1", owner).ConfigureAwait(false);
        Expect(inspectedBanner.RecoveryId == "verify-rec-r1" &&
               inspectedBanner.DraftId == banner.DraftId &&
               inspectedBanner.LastSavedRevision == artifactRevision &&
               inspectedBanner.InterruptionTime == interruptedAt &&
               inspectedBanner.UnsynchronisedStatuses.Count == 2,
            "inspected recovery banner did not retain the identified draft context");

        var opened = await rt.InterruptionRecoveries.OpenRecoveredDraftAsync("verify-rec-r1", owner).ConfigureAwait(false);
        Expect(opened.RecoveryId == "verify-rec-r1" && opened.DraftId == banner.DraftId &&
               opened.Content == "recovered unsaved edits" && opened.Recoverable &&
               opened.State == "opened" && !opened.CreatesNewDocument &&
               !opened.GenericSavedMessage &&
               opened.UnsynchronisedStatuses["media:voice-note"] == "unsynchronised-media" &&
               opened.UnsynchronisedStatuses["source:embedded-1"] == "source-edit-pending",
            "open recovered draft did not show the recoverable version with its own media/source statuses");

        var comparison = await rt.InterruptionRecoveries.CompareAsync("verify-rec-r1", owner).ConfigureAwait(false);
        Expect(comparison.RecoveryId == "verify-rec-r1" && comparison.HasSavedVersion &&
               comparison.SavedRevision == artifactRevision &&
               comparison.SavedContent == "saved revision content" &&
               comparison.RecoveredContent == "recovered unsaved edits" &&
               comparison.HasDifferences && comparison.OpensDifferenceView &&
               comparison.Differences.Count > 0 &&
               comparison.UnsynchronisedStatuses.Count == 2,
            "compare did not open a difference view between saved revision and recovered draft");
        var artifactAfterCompare = await rt.Resources.ResolveAsync(artifact, owner).ConfigureAwait(false);
        Expect(artifactAfterCompare.Availability == ResourceAvailability.Available &&
               artifactAfterCompare.Resource?.Content == "saved revision content" &&
               artifactAfterCompare.Resource.Ref.Revision == artifactRevision,
            "recovery open/compare created or modified the artifact as a new document");

        var copyRef = new ResourceRef("verify-rec-copy", ownerId, "document");
        var copyAbsent = await rt.Resources.ResolveAsync(copyRef, owner).ConfigureAwait(false);
        Expect(copyAbsent.Availability == ResourceAvailability.Missing,
            "recovery created a new document before the user chose Save as copy");

        _ = await rt.InterruptionRecoveries.RecordInterruptionAsync(
            new InterruptionRecordRequest("verify-rec-r2", artifact, "second recovery draft", artifactRevision,
                interruptedAt.AddMinutes(5)), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.DiscardRecoveredDraftAsync("verify-rec-r2", false, owner),
            "recovery.discard_scope_confirmation_required", "discard without scope confirmation").ConfigureAwait(false);
        var discard = await rt.InterruptionRecoveries.DiscardRecoveredDraftAsync("verify-rec-r2", true, owner).ConfigureAwait(false);
        Expect(discard.State == "discarded" && discard.DiscardConfirmed &&
               discard.RecordRemoved && discard.ResourceUnchanged && discard.OtherRecoveriesRetained,
            "discard did not remove only the confirmed recovery record while preserving the resource and other recoveries");
        var bannerR2 = await rt.InterruptionRecoveries.InspectBannerAsync("verify-rec-r2", owner).ConfigureAwait(false);
        Expect(bannerR2.State == "discarded" && !bannerR2.Recoverable,
            "discarded recovery record was still presented as recoverable");
        var listedAfterDiscard = await rt.InterruptionRecoveries.ListRecoveriesAsync(owner).ConfigureAwait(false);
        Expect(listedAfterDiscard.Any(item => item.RecoveryId == "verify-rec-r1") &&
               listedAfterDiscard.All(item => item.RecoveryId != "verify-rec-r2"),
            "discarding one recovery record affected another recoverable recovery");
        var artifactAfterDiscard = await rt.Resources.ResolveAsync(artifact, owner).ConfigureAwait(false);
        Expect(artifactAfterDiscard.Resource?.Content == "saved revision content" &&
               artifactAfterDiscard.Resource.Ref.Revision == artifactRevision,
            "discarding the recovered draft modified the artifact");

        var reconcilePending = await rt.InterruptionRecoveries.ReconcileBeforeRetryAsync("verify-rec-r1", owner).ConfigureAwait(false);
        Expect(reconcilePending.ConfirmedOperations.SequenceEqual(["verify-rec-op-committed"], StringComparer.Ordinal) &&
               reconcilePending.UnresolvedOperations.SequenceEqual(["verify-rec-op-unknown"], StringComparer.Ordinal) &&
               reconcilePending.BlockedRetryOperations.SequenceEqual(["verify-rec-op-unknown"], StringComparer.Ordinal) &&
               reconcilePending.SafeToRetryOperations.Count == 0 && !reconcilePending.RetryAllowed &&
               operationHandler.Calls == 1,
            "unknown earlier commits were not reconciled/blocked before retry");
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.ReconcileUnknownCommitAsync("verify-rec-r1",
                new RecoveryReconcileUnknownRequest("verify-rec-op-unknown", "maybe"), owner),
            "recovery.owning_outcome_invalid", "invalid owning-service reconciliation outcome").ConfigureAwait(false);
        var reconciled = await rt.InterruptionRecoveries.ReconcileUnknownCommitAsync("verify-rec-r1",
            new RecoveryReconcileUnknownRequest("verify-rec-op-unknown", "not-committed"), owner).ConfigureAwait(false);
        Expect(reconciled.ConfirmedOperations.SequenceEqual(["verify-rec-op-committed"], StringComparer.Ordinal) &&
               reconciled.SafeToRetryOperations.SequenceEqual(["verify-rec-op-unknown"], StringComparer.Ordinal) &&
               reconciled.UnresolvedOperations.Count == 0 && reconciled.BlockedRetryOperations.Count == 0 &&
               reconciled.RetryAllowed && operationHandler.Calls == 1 &&
               reconciled.Message.Contains("reconciled", StringComparison.OrdinalIgnoreCase),
            "reconciled unknown commit did not allow only unconfirmed work to retry without repeating confirmed work");

        var savedCopy = await rt.InterruptionRecoveries.SaveAsCopyAsync("verify-rec-r1", "verify-rec-copy",
            "Recovered copy", owner).ConfigureAwait(false);
        Expect(savedCopy.Outcome == "saved-copy" && savedCopy.CreatedNewDocument &&
               savedCopy.NewDocument is not null &&
               savedCopy.NewDocument.ResourceId == "verify-rec-copy" &&
               savedCopy.OriginalUnchanged &&
               savedCopy.UnsynchronisedStatuses["media:voice-note"] == "unsynchronised-media" &&
               savedCopy.UnsynchronisedStatuses["source:embedded-1"] == "source-edit-pending",
            "Save as copy did not create a new document with recovered draft content and own statuses");
        var copyResolved = await rt.Resources.ResolveAsync(savedCopy.NewDocument!, owner).ConfigureAwait(false);
        Expect(copyResolved.Availability == ResourceAvailability.Available &&
               copyResolved.Resource?.Content == "recovered unsaved edits" &&
               copyResolved.Resource.Metadata is not null &&
               copyResolved.Resource.Metadata.TryGetValue("recovered-from", out var recoveredFrom) &&
               recoveredFrom == "verify-rec-r1",
            "saved copy did not start from the recovered draft with provenance");
        var artifactAfterCopy = await rt.Resources.ResolveAsync(artifact, owner).ConfigureAwait(false);
        Expect(artifactAfterCopy.Resource?.Content == "saved revision content" &&
               artifactAfterCopy.Resource.Ref.Revision == artifactRevision,
            "Save as copy modified the original artifact");
        var bannerAfterCopy = await rt.InterruptionRecoveries.InspectBannerAsync("verify-rec-r1", owner).ConfigureAwait(false);
        Expect(bannerAfterCopy.State == "saved-as-copy" && !bannerAfterCopy.Recoverable,
            "recovery record did not record the Save as copy outcome");
        var listedAfterCopy = await rt.InterruptionRecoveries.ListRecoveriesAsync(owner).ConfigureAwait(false);
        Expect(listedAfterCopy.All(item => item.RecoveryId != "verify-rec-r1"),
            "saved-as-copy recovery record remained listed as recoverable");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-rec-stranger", PrincipalKind.User, "Recovery Stranger", "rec-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.InspectBannerAsync("verify-rec-r1", stranger),
            "recovery.permission_denied", "foreign recovery banner inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.ReopenArtifactAsync(artifact, stranger),
            "recovery.not_found", "foreign artifact recovery reopen").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.OpenRecoveredDraftAsync("verify-rec-r1", stranger),
            "recovery.permission_denied", "foreign recovered draft open").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.CompareAsync("verify-rec-r1", stranger),
            "recovery.permission_denied", "foreign recovery compare").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.DiscardRecoveredDraftAsync("verify-rec-r1", true, stranger),
            "recovery.permission_denied", "foreign recovery discard").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.SaveAsCopyAsync("verify-rec-r1", "verify-rec-stranger-copy", null, stranger),
            "recovery.permission_denied", "foreign recovery Save as copy").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.ReconcileBeforeRetryAsync("verify-rec-r1", stranger),
            "recovery.permission_denied", "foreign recovery reconcile").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.InterruptionRecoveries.InspectBannerAsync("verify-rec-missing", owner),
            "recovery.not_found", "unknown recovery record").ConfigureAwait(false);

        return "reopening an interrupted artifact shows a recovery banner with the recovered draft, last saved revision and interruption time; open shows the recoverable version; compare opens a difference view; discard requires scope confirmation and removes only that recovery record; recovery creates no new document until Save as copy; unknown earlier commits block retry until reconciled and confirmed work is not retried; unsynchronised media/source edits retain their own status";
    }

    private async Task<string> PartialResultsRecoveryAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var taskId = "verify-partial-task";
        var docA = new ResourceRef("verify-partial-doc-a", ownerId, "document");
        var docB = new ResourceRef("verify-partial-doc-b", ownerId, "document");
        var docC = new ResourceRef("verify-partial-doc-c", ownerId, "document");
        var docD = new ResourceRef("verify-partial-doc-d", ownerId, "document");
        var started = await rt.PartialResults.StartTaskAsync(
            new PartialTaskRequest(taskId, "Update across documents", [docA, docB, docC, docD],
                "task draft content", ["effect:confirmed-1", "effect:confirmed-2"]), owner).ConfigureAwait(false);
        Expect(started.TaskId == taskId && started.State == "active" && !started.Stopped &&
               started.DraftContent == "task draft content" && started.Sources.Count == 4 &&
               started.ConfirmedEffects.SequenceEqual(["effect:confirmed-1", "effect:confirmed-2"], StringComparer.Ordinal) &&
               started.History.Contains("task-started"),
            "partial task did not retain objective, sources, draft and confirmed effects");
        await ExpectV10Async(
            () => rt.PartialResults.StartTaskAsync(
                new PartialTaskRequest(taskId, "duplicate", []), owner),
            "partial.task_exists", "duplicate partial task identity").ConfigureAwait(false);

        var itemA = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-a", docA, "2", "completed", "saved edit",
                ResultContent: "completed edit result"), owner).ConfigureAwait(false);
        Expect(itemA.Owner.IdentityKey == docA.IdentityKey && itemA.SavedRevision == "2" &&
               itemA.State == "completed" && itemA.Available &&
               itemA.ResultContent == "completed edit result" && !itemA.IsExport &&
               itemA.OutputLabel == "Native generated content",
            "completed item did not retain owner, saved revision, actual state and result content");
        _ = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-b", docB, "1", "failed", "write failed",
                ResultContent: "failed item content"), owner).ConfigureAwait(false);
        _ = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-c", docC, "1", "uncommitted", "receipt unknown",
                ResultContent: "uncommitted result content", OperationId: "verify-partial-missing-receipt-1"), owner).ConfigureAwait(false);
        _ = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-d", docD, "1", "uncommitted", "receipt unknown",
                ResultContent: "reconciled committed result", OperationId: "verify-partial-missing-receipt-2"), owner).ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.PartialResults.RecordItemAsync(taskId,
                new PartialResultItemInput("verify-partial-a", docA, "2", "completed"), owner),
            "partial.item_exists", "duplicate partial result item").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.RecordItemAsync(taskId,
                new PartialResultItemInput("verify-partial-bad-state", docA, "2", "unknown"), owner),
            "partial.item_state_invalid", "invalid partial item state").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.RecordItemAsync(taskId,
                new PartialResultItemInput("verify-partial-bad-export", docA, "2", "completed",
                    IsExport: true, ExportLabel: null), owner),
            "partial.export_label_required", "unlabelled export output").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.PartialResults.ReconcileReceiptAsync(taskId, "verify-partial-c", "maybe", owner),
            "partial.owning_outcome_invalid", "invalid owning-service outcome").ConfigureAwait(false);
        var reconciledD = await rt.PartialResults.ReconcileReceiptAsync(taskId, "verify-partial-d", "committed", owner).ConfigureAwait(false);
        Expect(reconciledD.Confirmed && reconciledD.State == "completed" &&
               reconciledD.Task.Results.Single(item => item.ItemId == "verify-partial-d") is { State: "completed", Available: true, OperationId: null } &&
               reconciledD.Task.Results.Single(item => item.ItemId == "verify-partial-d").ResultContent == "reconciled committed result",
            "owning-service committed reconciliation did not confirm completed work and clear the uncertain receipt");

        var retry1 = await rt.PartialResults.RetryAsync(taskId, owner).ConfigureAwait(false);
        Expect(retry1.RetriedItems.SequenceEqual(["verify-partial-b"], StringComparer.Ordinal) &&
               retry1.UncertainReceipts.SequenceEqual(["verify-partial-c"], StringComparer.Ordinal) &&
               retry1.HasUncertainReceipts &&
               retry1.CompletedItemsRetained.Contains("verify-partial-a", StringComparer.Ordinal) &&
               retry1.CompletedItemsRetained.Contains("verify-partial-d", StringComparer.Ordinal) &&
               !retry1.RetriedItems.Contains("verify-partial-a", StringComparer.Ordinal) &&
               !retry1.RetriedItems.Contains("verify-partial-c", StringComparer.Ordinal) &&
               !retry1.RetriedItems.Contains("verify-partial-d", StringComparer.Ordinal) &&
               retry1.Results.Single(item => item.ItemId == "verify-partial-a") is { State: "completed", Available: true, ResultContent: "completed edit result" } &&
               retry1.Results.Single(item => item.ItemId == "verify-partial-b") is { State: "retrying", Available: false } &&
               retry1.Results.Single(item => item.ItemId == "verify-partial-c") is { State: "uncommitted", Available: false } &&
               retry1.Results.Single(item => item.ItemId == "verify-partial-d") is { State: "completed", Available: true } &&
               retry1.Message.Contains("Unknown earlier receipts", StringComparison.OrdinalIgnoreCase),
            "retry did not block on unknown receipts while keeping completed edits available and retrying only failed work");

        var reconciledC = await rt.PartialResults.ReconcileReceiptAsync(taskId, "verify-partial-c", "not-committed", owner).ConfigureAwait(false);
        Expect(reconciledC.Confirmed && reconciledC.State == "uncommitted" &&
               reconciledC.Task.Results.Single(item => item.ItemId == "verify-partial-c") is { OperationId: null },
            "not-committed reconciliation did not clear the uncertain receipt");
        var retry2 = await rt.PartialResults.RetryAsync(taskId, owner).ConfigureAwait(false);
        Expect(retry2.RetriedItems.SequenceEqual(["verify-partial-c"], StringComparer.Ordinal) &&
               retry2.UncertainReceipts.Count == 0 && !retry2.HasUncertainReceipts &&
               retry2.CompletedItemsRetained.Contains("verify-partial-a", StringComparer.Ordinal) &&
               retry2.CompletedItemsRetained.Contains("verify-partial-d", StringComparer.Ordinal) &&
               retry2.Results.Single(item => item.ItemId == "verify-partial-a") is { State: "completed", Available: true, ResultContent: "completed edit result" } &&
               retry2.Results.Single(item => item.ItemId == "verify-partial-b") is { State: "retrying" } &&
               retry2.Results.Single(item => item.ItemId == "verify-partial-c") is { State: "retrying" } &&
               retry2.Results.Single(item => item.ItemId == "verify-partial-d") is { State: "completed", Available: true },
            "retry after not-committed reconciliation did not limit retry to uncommitted work and keep completed edits available");

        var docE = new ResourceRef("verify-partial-doc-e", ownerId, "document");
        _ = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-e", docE, "1", "uncommitted", "proposal target",
                ResultContent: "initial draft result"), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.ApplyProposalAsync(taskId, "verify-partial-e", "1", owner),
            "partial.proposal_missing", "apply without drafted proposal").ConfigureAwait(false);
        var drafted = await rt.PartialResults.DraftProposalAsync(taskId, "verify-partial-e",
            "proposed result content", "1", owner).ConfigureAwait(false);
        Expect(drafted.Outcome == "drafted" && !drafted.Applied && drafted.Item.ProposalState == "draft" &&
               drafted.Item.ProposalBaseRevision == "1" && drafted.Item.ProposalContent == "proposed result content" &&
               drafted.Item.ResultContent == "initial draft result",
            "proposal draft did not preserve the original item result before apply");
        var conflict = await rt.PartialResults.ApplyProposalAsync(taskId, "verify-partial-e", "2", owner).ConfigureAwait(false);
        Expect(conflict.Outcome == "conflict" && !conflict.Applied && conflict.SourceChanged &&
               conflict.AppliedContent is null &&
               conflict.Item.ProposalState == "conflict" &&
               conflict.Item.ResultContent == "initial draft result" &&
               (conflict.Message ?? string.Empty).Contains("without silent overwrite", StringComparison.OrdinalIgnoreCase),
            "source change after proposal draft silently overwrote or did not record a conflict");
        var revised = await rt.PartialResults.ReviseProposalAsync(taskId, "verify-partial-e",
            "revised result content", "2", owner).ConfigureAwait(false);
        Expect(revised.Outcome == "revised" && !revised.Applied && !revised.SourceChanged &&
               revised.Item.ProposalState == "draft" && revised.Item.ProposalBaseRevision == "2" &&
               revised.Item.ProposalContent == "revised result content" &&
               revised.Item.ResultContent == "initial draft result",
            "revising the conflicted proposal did not keep it unapplied against the current revision");
        var applied = await rt.PartialResults.ApplyProposalAsync(taskId, "verify-partial-e", "2", owner).ConfigureAwait(false);
        Expect(applied.Outcome == "applied" && applied.Applied && !applied.SourceChanged &&
               applied.AppliedContent == "revised result content" &&
               applied.Item.ProposalState == "applied" && applied.Item.State == "completed" &&
               applied.Item.Available && applied.Item.ResultContent == "revised result content" &&
               applied.Item.AppliedContent == "revised result content",
            "revised proposal did not apply against the matching source revision");

        var docF = new ResourceRef("verify-partial-doc-f", ownerId, "document");
        var docG = new ResourceRef("verify-partial-doc-g", ownerId, "document");
        var docH = new ResourceRef("verify-partial-doc-h", ownerId, "document");
        var native = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-generated", docF, "3", "completed", "native generated",
                ResultContent: "generated content", NativeObjects: ["object:1", "object:2"], Assets: ["asset:1"],
                SourceReferences: [docA, docB]), owner).ConfigureAwait(false);
        Expect(!native.IsExport && native.ExportLabel is null &&
               native.OutputLabel == "Native generated content" &&
               native.NativeObjects.SequenceEqual(["object:1", "object:2"], StringComparer.Ordinal) &&
               native.Assets.SequenceEqual(["asset:1"], StringComparer.Ordinal) &&
               native.SourceReferences.Select(item => item.IdentityKey).SequenceEqual(
                   new[] { docA.IdentityKey, docB.IdentityKey }, StringComparer.Ordinal),
            "generated content did not retain native objects, assets and source references");
        var exportedImage = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-export-image", docG, "2", "completed", "image export",
                ResultContent: "binary image output", Assets: ["asset:image"], SourceReferences: [docA],
                IsExport: true, ExportLabel: "Image export"), owner).ConfigureAwait(false);
        Expect(exportedImage.IsExport && exportedImage.ExportLabel == "Image export" &&
               exportedImage.OutputLabel == "Image export" &&
               exportedImage.Assets.SequenceEqual(["asset:image"], StringComparer.Ordinal) &&
               exportedImage.SourceReferences.Single().IdentityKey == docA.IdentityKey &&
               exportedImage.NativeObjects.Count == 0,
            "exported image did not remain labelled as an export with its assets/source reference");
        var exportedDocument = await rt.PartialResults.RecordItemAsync(taskId,
            new PartialResultItemInput("verify-partial-export-doc", docH, "2", "completed", "document export",
                ResultContent: "exported document bytes", NativeObjects: ["object:doc-1"], Assets: ["asset:doc"],
                SourceReferences: [docB], IsExport: true, ExportLabel: "Document export"), owner).ConfigureAwait(false);
        Expect(exportedDocument.IsExport && exportedDocument.ExportLabel == "Document export" &&
               exportedDocument.OutputLabel == "Document export" &&
               exportedDocument.NativeObjects.SequenceEqual(["object:doc-1"], StringComparer.Ordinal) &&
               exportedDocument.Assets.SequenceEqual(["asset:doc"], StringComparer.Ordinal) &&
               exportedDocument.SourceReferences.Single().IdentityKey == docB.IdentityKey,
            "exported document did not remain labelled as an export with its assets/source reference");

        var beforeStop = await rt.PartialResults.InspectTaskAsync(taskId, owner).ConfigureAwait(false);
        var stopped = await rt.PartialResults.StopTaskAsync(taskId, owner).ConfigureAwait(false);
        Expect(stopped.State == "stopped" && stopped.Stopped &&
               stopped.DraftContent == "task draft content" &&
               stopped.ConfirmedEffects.SequenceEqual(["effect:confirmed-1", "effect:confirmed-2"], StringComparer.Ordinal) &&
               stopped.History.Contains("task-stopped") && stopped.History.Count >= beforeStop.History.Count + 1 &&
               stopped.Results.Count == beforeStop.Results.Count &&
               stopped.Results.All(result => beforeStop.Results.Any(previous =>
                   previous.ItemId == result.ItemId && previous.State == result.State &&
                   previous.SavedRevision == result.SavedRevision &&
                   previous.ResultContent == result.ResultContent &&
                   previous.Owner.IdentityKey == result.Owner.IdentityKey)) &&
               stopped.Results.Any(item => item.ItemId == "verify-partial-a" && item.State == "completed" &&
                                           item.ResultContent == "completed edit result") &&
               stopped.Results.Any(item => item.ItemId == "verify-partial-export-image" && item.IsExport &&
                                           item.OutputLabel == "Image export"),
            "stopped task did not preserve draft, history, outputs and confirmed effects");
        await ExpectV10Async(
            () => rt.PartialResults.RetryAsync(taskId, owner),
            "partial.task_stopped", "retry after task stopped").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.RecordItemAsync(taskId,
                new PartialResultItemInput("verify-partial-after-stop", docA, "4", "completed"), owner),
            "partial.task_stopped", "record after task stopped").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-partial-stranger", PrincipalKind.User, "Partial Stranger", "partial-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.InspectTaskAsync(taskId, stranger),
            "partial.permission_denied", "foreign partial task inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.RetryAsync(taskId, stranger),
            "partial.permission_denied", "foreign partial task retry").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.ReconcileReceiptAsync(taskId, "verify-partial-c", "committed", stranger),
            "partial.permission_denied", "foreign partial receipt reconcile").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.DraftProposalAsync(taskId, "verify-partial-e", "x", "2", stranger),
            "partial.permission_denied", "foreign partial proposal draft").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.StopTaskAsync(taskId, stranger),
            "partial.permission_denied", "foreign partial task stop").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PartialResults.InspectTaskAsync("verify-partial-unknown-task", owner),
            "partial.task_not_found", "unknown partial task inspect").ConfigureAwait(false);

        return "each partial result lists owner, saved revision and actual state; completed edits stay available when another item fails; retry runs only failed/uncommitted work after unknown receipts are reconciled (confirmed commits are not retried); source changes after proposal drafting produce conflict/revised proposal without silent overwrite; generated content retains native objects/assets/source refs and exports stay labelled; stopped task preserves draft, history, outputs and confirmed effects";
    }

    private async Task<string> ClipboardPayloadAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var structured = "{\"type\":\"structured\",\"value\":\"selected\"}";
        var reference = new ResourceRef("verify-clip-reference", ownerId, "document");
        var copy = await rt.ClipboardPayloads.CopyAsync(
            new ClipboardCopyRequest("verify-clip-1", "Docs", structured, "plain selected text",
                "image/png;base64,AAAA",
                new Dictionary<string, string> { ["bold"] = "true", ["font"] = "Montserrat" },
                ["asset:clip-1", "asset:clip-2"], [reference], ["<script>evil()</script>"], [], true,
                "verify-clip-view-1"), owner).ConfigureAwait(false);
        Expect(copy.StructuredContent == structured && copy.SourceApp == "Docs" &&
               copy.PlainTextFallback == "plain selected text" &&
               copy.ImageFallback == "image/png;base64,AAAA" &&
               copy.Styles["bold"] == "true" && copy.Styles["font"] == "Montserrat" &&
               copy.Assets.SequenceEqual(["asset:clip-1", "asset:clip-2"], StringComparer.Ordinal) &&
               copy.ReferenceMetadata.Single().IdentityKey == reference.IdentityKey &&
               copy.Retained && copy.IsOpenForPaste && copy.ScriptsStripped &&
               !copy.ScriptExecuted && !copy.UnauthorisedSourceFetched &&
               !copy.GrantedSourcePermission && copy.BlockedSources.Count == 0 &&
               copy.RetentionState == "retained" && copy.SourceViewId == "verify-clip-view-1",
            "copy did not store structured content, styles, assets, reference metadata and plain-text/image fallbacks or strip embedded scripts");

        var nativePaste = await rt.ClipboardPayloads.PasteAsync("verify-clip-1", "verify-clip-work-editor",
            "work-editor", owner).ConfigureAwait(false);
        Expect(nativePaste.Mode == "native-editable" && nativePaste.Content == structured &&
               nativePaste.Styles["bold"] == "true" && nativePaste.Styles["font"] == "Montserrat" &&
               nativePaste.Assets.SequenceEqual(["asset:clip-1", "asset:clip-2"], StringComparer.Ordinal) &&
               nativePaste.ReferenceMetadata.Single().IdentityKey == reference.IdentityKey &&
               nativePaste.ImageFallback == "image/png;base64,AAAA" &&
               !nativePaste.ScriptsExecuted && !nativePaste.UnauthorisedSourceFetched &&
               !nativePaste.GrantedSourcePermission,
            "native paste into a compatible Work editor did not use the editable representation");
        var textPaste = await rt.ClipboardPayloads.PasteAsync("verify-clip-1", "verify-clip-text-field",
            "text-field", owner).ConfigureAwait(false);
        Expect(textPaste.Mode == "plain-text" && textPaste.Content == "plain selected text" &&
               textPaste.Styles.Count == 0 && textPaste.Assets.Count == 0 &&
               textPaste.ReferenceMetadata.Count == 0 && textPaste.ImageFallback is null &&
               !textPaste.ScriptsExecuted && !textPaste.UnauthorisedSourceFetched &&
               !textPaste.GrantedSourcePermission,
            "paste into a text field did not use the plain-text representation");

        var closed = await rt.ClipboardPayloads.CloseSourceViewAsync("verify-clip-1", owner).ConfigureAwait(false);
        Expect(closed.SourceViewClosedAt is not null && closed.Retained && closed.IsOpenForPaste &&
               closed.RetentionState == "retained-after-view-close" &&
               closed.AssetsRetainedAfterViewClose,
            "permitted retention did not keep clipboard assets after the source view closed");
        var pasteAfterClose = await rt.ClipboardPayloads.PasteAsync("verify-clip-1",
            "verify-clip-work-editor-2", "work-editor", owner).ConfigureAwait(false);
        Expect(pasteAfterClose.Mode == "native-editable" &&
               pasteAfterClose.Content == structured &&
               pasteAfterClose.Assets.SequenceEqual(["asset:clip-1", "asset:clip-2"], StringComparer.Ordinal) &&
               pasteAfterClose.AssetsRetainedAfterViewClose &&
               pasteAfterClose.Styles["bold"] == "true" &&
               !pasteAfterClose.ScriptsExecuted,
            "clipboard assets were not available for a subsequent paste after the original view closed");

        var viewScoped = await rt.ClipboardPayloads.CopyAsync(
            new ClipboardCopyRequest("verify-clip-2", "Docs", "{\"type\":\"temporary\"}", "temporary plain",
                Assets: ["asset:temp"], RetentionAllowed: false, SourceViewId: "verify-clip-view-2"), owner).ConfigureAwait(false);
        Expect(!viewScoped.Retained && viewScoped.IsOpenForPaste &&
               viewScoped.RetentionState == "view-scoped" && !viewScoped.AssetsRetainedAfterViewClose,
            "view-scoped clipboard payload incorrectly claimed retention");
        var closedUnretained = await rt.ClipboardPayloads.CloseSourceViewAsync("verify-clip-2", owner).ConfigureAwait(false);
        Expect(!closedUnretained.Retained && !closedUnretained.IsOpenForPaste &&
               closedUnretained.RetentionState == "not-retained" &&
               !closedUnretained.AssetsRetainedAfterViewClose,
            "unretained clipboard payload remained open after the source view closed");
        await ExpectV10Async(
            () => rt.ClipboardPayloads.PasteAsync("verify-clip-2", "verify-clip-text-field-2", "text-field", owner),
            "clipboard.not_retained", "paste after source view close without permitted retention").ConfigureAwait(false);

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-clip-member", PrincipalKind.User, "Clipboard Member", "clip-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        var secretDoc = new ResourceRef("verify-clip-secret-doc", ownerId, "document");
        var allowedDoc = new ResourceRef("verify-clip-allowed-doc", ownerId, "document");
        var grantsBefore = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        var restricted = await rt.ClipboardPayloads.CopyAsync(
            new ClipboardCopyRequest("verify-clip-restricted", "Docs", "{\"script\":\"evil\"}", "restricted plain",
                ReferenceMetadata: [allowedDoc], EmbeddedScripts: ["<script>evil()</script>"],
                SourcesToFetch: [secretDoc], RetentionAllowed: true), member).ConfigureAwait(false);
        Expect(restricted.ScriptsStripped && !restricted.ScriptExecuted &&
               !restricted.UnauthorisedSourceFetched && !restricted.GrantedSourcePermission &&
               restricted.BlockedSources.SequenceEqual([secretDoc.IdentityKey], StringComparer.Ordinal) &&
               restricted.ReferenceMetadata.Single().IdentityKey == allowedDoc.IdentityKey &&
               restricted.PlainTextFallback == "restricted plain" && restricted.Retained,
            "copy executed an embedded script, fetched an unauthorised source, granted its permission or lost reference metadata");
        var grantsAfter = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfter.Count == grantsBefore.Count,
            "copy issued a source permission grant");
        var restrictedPaste = await rt.ClipboardPayloads.PasteAsync("verify-clip-restricted",
            "verify-clip-text-field-member", "text-field", member).ConfigureAwait(false);
        Expect(restrictedPaste.Mode == "plain-text" && restrictedPaste.Content == "restricted plain" &&
               !restrictedPaste.ScriptsExecuted && !restrictedPaste.UnauthorisedSourceFetched &&
               !restrictedPaste.GrantedSourcePermission,
            "restricted clipboard paste executed a script, fetched a source or granted permission");

        await ExpectV10Async(
            () => rt.ClipboardPayloads.CopyAsync(
                new ClipboardCopyRequest("verify-clip-no-text", "Docs", "{}", ""), owner),
            "clipboard.plain_text_required", "copy without plain-text fallback").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.CopyAsync(
                new ClipboardCopyRequest("verify-clip-1", "Docs", "{}", "duplicate"), owner),
            "clipboard.exists", "duplicate clipboard payload identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.PasteAsync("verify-clip-1", "verify-clip-bad-target", "unknown-target", owner),
            "clipboard.target_invalid", "paste into an unknown target kind").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-clip-stranger", PrincipalKind.User, "Clipboard Stranger", "clip-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.InspectAsync("verify-clip-1", stranger),
            "clipboard.permission_denied", "foreign clipboard inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.PasteAsync("verify-clip-1", "verify-clip-e", "work-editor", stranger),
            "clipboard.permission_denied", "foreign clipboard paste").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.CloseSourceViewAsync("verify-clip-1", stranger),
            "clipboard.permission_denied", "foreign clipboard source view close").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ClipboardPayloads.InspectAsync("verify-clip-missing", owner),
            "clipboard.not_found", "unknown clipboard payload").ConfigureAwait(false);

        return "Copy stores structured content, styles, assets, reference metadata and plain-text/image fallbacks; native Work-editor paste uses the editable representation and text-field paste uses plain text; embedded scripts are stripped and never executed, unauthorised sources are never fetched and no source grants are issued; retained assets remain pasteable after the source view closes while unretained payloads become unavailable";
    }

    private async Task<string> AgentContextScopeAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var document = new ResourceRef("verify-cs-doc", ownerId, "document");
        var allowedSource = new ResourceRef("verify-cs-allowed-source", ownerId, "document");
        var deniedSource = new ResourceRef("verify-cs-denied-source", ownerId, "document");
        var docRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(document, "Context Document", "document", "1.0.0", "document",
                Classification.Private, "document content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.CommitAsync(document, docRecord.Ref.Revision,
            new ChangeSet("Advance document", "document content v2"), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(allowedSource, "Allowed Source", "document", "1.0.0", "document",
                Classification.Private, "allowed source content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(deniedSource, "Denied Source", "document", "1.0.0", "document",
                Classification.Private, "denied source content", null, null), owner).ConfigureAwait(false);

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-context-scope-member", PrincipalKind.User, "Context Scope Member", "context-scope-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "resource.read", document.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "resource.read", allowedSource.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        var grantsBefore = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);

        var started = await rt.AgentContextScopes.StartAsync(
            new AgentContextStartRequest("verify-cs-1", "verify-cs-conversation", "verify-cs-draft", "draft content",
                document, "1", "text-range", "chars:5-20", [allowedSource, deniedSource]), member).ConfigureAwait(false);
        Expect(started.DocumentPill.Contains("verify-cs-doc", StringComparison.Ordinal) &&
               started.DocumentPill.Contains("@1", StringComparison.Ordinal) &&
               started.DocumentPill.Contains("text-range", StringComparison.Ordinal) &&
               started.DocumentPill.Contains("chars:5-20", StringComparison.Ordinal) &&
               started.DocumentPill.Contains("access=available", StringComparison.Ordinal) &&
               started.CapturedRevision == "1" && started.AccessState == "available" &&
               started.SelectionPresent && started.SelectionKind == "text-range" &&
               started.SelectionIdentifier == "chars:5-20" &&
               started.SelectionPill == "selection:text-range:chars:5-20" &&
               started.PermittedRequestContext == "selection" &&
               started.ConversationId == "verify-cs-conversation" && started.DraftId == "verify-cs-draft" &&
               started.DraftContent == "draft content",
            "document/selection pills did not expose artifact, captured revision, selection and available access");
        var documentSource = started.SourceList.Single(item => item.IdentityKey == document.IdentityKey);
        var allowedSourceEntry = started.SourceList.Single(item => item.IdentityKey == allowedSource.IdentityKey);
        var deniedSourceEntry = started.SourceList.Single(item => item.IdentityKey == deniedSource.IdentityKey);
        Expect(documentSource.Kind == "document" && documentSource.AccessState == "available" &&
               documentSource.PermissionScope == "resource.read" &&
               allowedSourceEntry.Kind == "linked-source" && allowedSourceEntry.AccessState == "available" &&
               deniedSourceEntry.Kind == "linked-source" && deniedSourceEntry.AccessState == "denied" &&
               deniedSourceEntry.PermissionScope == "resource.read",
            "linked sources did not keep separate permissions or appear as identified agent sources");

        var removed = await rt.AgentContextScopes.RemoveSelectionAsync("verify-cs-1", member).ConfigureAwait(false);
        Expect(!removed.SelectionPresent && removed.SelectionKind is null && removed.SelectionIdentifier is null &&
               removed.SelectionPill is null && removed.PermittedRequestContext == "document" &&
               removed.DocumentPill.Contains("verify-cs-doc", StringComparison.Ordinal) &&
               removed.DocumentPill.Contains("@1", StringComparison.Ordinal) &&
               removed.DocumentPill.Contains("no-selection", StringComparison.Ordinal) &&
               removed.DocumentPill.Contains("access=available", StringComparison.Ordinal) &&
               removed.AccessState == "available" &&
               removed.ConversationId == "verify-cs-conversation" &&
               removed.DraftId == "verify-cs-draft" && removed.DraftContent == "draft content" &&
               removed.SourceList.Single(item => item.IdentityKey == deniedSource.IdentityKey).AccessState == "denied" &&
               removed.SourceList.Single(item => item.IdentityKey == allowedSource.IdentityKey).AccessState == "available" &&
               (removed.Message ?? string.Empty).Contains("permitted document", StringComparison.OrdinalIgnoreCase) &&
               (removed.Message ?? string.Empty).Contains("not granted", StringComparison.OrdinalIgnoreCase),
            "removing the selection pill did not broaden only to the permitted document without granting source access");
        var grantsAfterRemoval = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfterRemoval.Count == grantsBefore.Count,
            "removing the selection pill issued source permission grants");

        var second = await rt.AgentContextScopes.StartAsync(
            new AgentContextStartRequest("verify-cs-2", "verify-cs-conversation-2", "verify-cs-draft-2",
                "draft two content", document, "1", "cards", "cards:c1,c2", [deniedSource]), member).ConfigureAwait(false);
        Expect(second.SelectionPill == "selection:cards:cards:c1,c2" &&
               second.SourceList.Single(item => item.IdentityKey == deniedSource.IdentityKey).AccessState == "denied",
            "cards selection pill was not identified with separate source permissions");
        var pageKept = await rt.AgentContextScopes.ChangePageAsync("verify-cs-2", "page-2", false, null, member).ConfigureAwait(false);
        Expect(pageKept.ConversationId == "verify-cs-conversation-2" &&
               pageKept.DraftId == "verify-cs-draft-2" && pageKept.DraftContent == "draft two content" &&
               pageKept.LastPageChange == "page-2" &&
               pageKept.PageChangeTargetStatus == "remains-earlier-selection:cards:c1,c2" &&
               pageKept.SelectionIdentifier == "cards:c1,c2" && pageKept.SelectionPresent &&
               pageKept.PermittedRequestContext == "selection" &&
               (pageKept.Message ?? string.Empty).Contains("earlier selection", StringComparison.OrdinalIgnoreCase),
            "page change did not retain conversation/draft or show the target remaining the earlier selection");
        var pageRefreshed = await rt.AgentContextScopes.ChangePageAsync("verify-cs-2", "page-3", true, "cards:c9,c10", member).ConfigureAwait(false);
        Expect(pageRefreshed.ConversationId == "verify-cs-conversation-2" &&
               pageRefreshed.DraftId == "verify-cs-draft-2" && pageRefreshed.DraftContent == "draft two content" &&
               pageRefreshed.LastPageChange == "page-3" &&
               pageRefreshed.PageChangeTargetStatus == "selection-refreshed:cards:c9,c10" &&
               pageRefreshed.SelectionIdentifier == "cards:c9,c10" && pageRefreshed.SelectionKind == "cards" &&
               pageRefreshed.PermittedRequestContext == "selection" &&
               (pageRefreshed.Message ?? string.Empty).Contains("refreshed", StringComparison.OrdinalIgnoreCase) &&
               pageRefreshed.SourceList.Single(item => item.IdentityKey == deniedSource.IdentityKey).AccessState == "denied",
            "page change with explicit refresh did not retain conversation/draft or show the refreshed target");
        var persisted = await rt.AgentContextScopes.InspectAsync("verify-cs-2", member).ConfigureAwait(false);
        Expect(persisted.LastPageChange == "page-3" &&
               persisted.PageChangeTargetStatus == "selection-refreshed:cards:c9,c10" &&
               persisted.SelectionIdentifier == "cards:c9,c10" &&
               persisted.ConversationId == "verify-cs-conversation-2" &&
               persisted.DraftContent == "draft two content",
            "page-change context state was not persisted");

        foreach (var kind in new[] { "text-range", "page", "slide", "objects", "cards", "fields" })
        {
            var identifier = "id-" + kind;
            var scope = await rt.AgentContextScopes.StartAsync(
                new AgentContextStartRequest("verify-cs-kind-" + kind, "verify-cs-conv-" + kind, "verify-cs-draft-" + kind,
                    "draft", document, "1", kind, identifier), member).ConfigureAwait(false);
            Expect(scope.SelectionPresent && scope.SelectionKind == kind &&
                   scope.SelectionIdentifier == identifier &&
                   scope.SelectionPill == $"selection:{kind}:{identifier}" &&
                   scope.PermittedRequestContext == "selection",
                $"selection pill did not identify the {kind} selection");
        }

        await ExpectV10Async(
            () => rt.AgentContextScopes.StartAsync(
                new AgentContextStartRequest("verify-cs-bad-kind", "conv", "draft", "draft", document, "1",
                    "blob", "x"), member),
            "context.selection_kind_invalid", "invalid selection kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.StartAsync(
                new AgentContextStartRequest("verify-cs-bad-ident", "conv", "draft", "draft", document, "1",
                    "text-range", null), member),
            "context.selection_identifier_required", "selection without identifier").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.StartAsync(
                new AgentContextStartRequest("verify-cs-1", "conv", "draft", "draft", document, "1"), member),
            "context.exists", "duplicate context scope identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.ChangePageAsync("verify-cs-2", "page-4", true, null, member),
            "context.refreshed_selection_required", "page change refresh without refreshed selection").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-context-scope-stranger", PrincipalKind.User, "Context Scope Stranger", "context-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.InspectAsync("verify-cs-1", stranger),
            "context.permission_denied", "foreign context scope inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.RemoveSelectionAsync("verify-cs-1", stranger),
            "context.permission_denied", "foreign context selection removal").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.ChangePageAsync("verify-cs-2", "page-9", false, null, stranger),
            "context.permission_denied", "foreign context page change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AgentContextScopes.InspectAsync("verify-cs-missing", member),
            "context.not_found", "unknown context scope").ConfigureAwait(false);

        return "document pill names the artifact with captured revision, selection and available access; selection pill identifies text range, page, slide, objects, cards or fields; removing the selection pill broadens only to the permitted document without granting source access; page changes retain conversation/draft and show earlier selection vs explicitly refreshed target; linked sources remain separate in the agent source list";
    }

    private async Task<string> CrossInterfaceOperationsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var doc = new ResourceRef("verify-cross-doc", ownerId, "document");
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(doc, "Cross Interface Document", "document", "1.0.0", "document",
                Classification.Private, "cross v1", null, null), owner).ConfigureAwait(false);
        _ = await rt.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
        {
            CapabilityId = "document.update",
            Version = "1.0.0",
            Owner = "F-INFO",
            Provider = "v10-runtime",
            EntryPoints = ["document.update"],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64"],
            BackendMatrix = ["in-process"],
            Description = "Cross-interface typed document update."
        }, owner).ConfigureAwait(false);

        var handler = new TypedResourceHandler(rt.Resources);
        TypedOperationRequest Operation(string suffix, string expected, string arguments, bool longRunning = false) =>
            new("verify-cross-op-" + suffix, "document.update", "1.0.0", rt.Owner, ownerId, [doc],
                new Dictionary<string, string>(StringComparer.Ordinal) { [doc.IdentityKey] = expected },
                arguments, "document.update", ["write"], longRunning);
        CrossInterfaceOperationRequest Request(string iface, TypedOperationRequest operation,
            string hostMode = "edit", bool dataMutation = false, bool reviewed = false,
            bool requiresPublication = false, string? publicationContract = null) =>
            new(iface, operation, hostMode, dataMutation, reviewed, requiresPublication, publicationContract);

        var ui = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("ui-control", Operation("ui", "1", "cross ui content")), handler, owner).ConfigureAwait(false);
        Expect(ui.Interface == "ui-control" && ui.OperationId == "verify-cross-op-ui" &&
               ui.ActionId == "document.update" && ui.Outcome == "completed" && ui.UiState == "saved" &&
               ui.Acceptance == "accepted" && ui.TransportAck == "acknowledged" &&
               ui.ResultingRevision == "2" && ui.ConfirmedEffects.Count == 1 &&
               ui.ResultingResources.Count == 1 && ui.ResultingResources[0] == doc.WithRevision("2") &&
               handler.Calls == 1,
            "UI control did not call the canonical typed operation and map to saved state");
        var afterUi = await rt.Resources.ResolveAsync(doc, owner).ConfigureAwait(false);
        Expect(afterUi.Resource?.Content == "cross ui content" && afterUi.Resource.Ref.Revision == "2",
            "UI control typed operation did not update the content");

        var agent = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("agent", Operation("agent", "2", "cross agent content")), handler, owner).ConfigureAwait(false);
        Expect(agent.Interface == "agent" && agent.Outcome == "completed" && agent.UiState == "saved" &&
               agent.ResultingRevision == "3" && agent.ConfirmedEffects.Count == 1 &&
               handler.Calls == 2,
            "agent interface did not call the same canonical typed operation with a content-level outcome");
        var afterAgent = await rt.Resources.ResolveAsync(doc, owner).ConfigureAwait(false);
        Expect(afterAgent.Resource?.Content == "cross agent content" && afterAgent.Resource.Ref.Revision == "3",
            "agent typed operation did not update the content without visual interface manipulation");

        var automation = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("automation", Operation("automation", "3", "cross automation content")), handler, owner).ConfigureAwait(false);
        Expect(automation.Interface == "automation" && automation.Outcome == "completed" &&
               automation.UiState == "saved" && automation.ResultingRevision == "4" &&
               automation.ConfirmedEffects.Count == 1 && handler.Calls == 3,
            "Automation interface did not call the same canonical typed operation");
        var afterAutomation = await rt.Resources.ResolveAsync(doc, owner).ConfigureAwait(false);
        Expect(afterAutomation.Resource?.Content == "cross automation content" && afterAutomation.Resource.Ref.Revision == "4",
            "Automation typed operation did not update the content");

        var pendingLong = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("agent", Operation("long", "4", "long cross content", longRunning: true)), handler, owner).ConfigureAwait(false);
        Expect(pendingLong.Outcome == "accepted" && pendingLong.UiState == "pending" &&
               pendingLong.JobId is not null && pendingLong.ResultingRevision is null &&
               pendingLong.ConfirmedEffects.Count == 0 && pendingLong.ResultingResources.Count == 0 &&
               handler.Calls == 3,
            "long-running typed operation did not map to pending with an observable job and no premature effect");
        var afterLong = await rt.Resources.ResolveAsync(doc, owner).ConfigureAwait(false);
        Expect(afterLong.Resource?.Ref.Revision == "4" && afterLong.Resource?.Content == "cross automation content",
            "long-running typed operation applied an effect prematurely");

        var staleOutcomes = new List<CrossInterfaceOperationResult>();
        foreach (var iface in new[] { "ui-control", "agent", "automation" })
        {
            var stale = await rt.CrossInterfaceOperations.ExecuteAsync(
                Request(iface, Operation("stale-" + iface, "999", "stale cross content")), handler, owner).ConfigureAwait(false);
            Expect(stale.Outcome == "conflict" && stale.UiState == "conflicted" &&
                   stale.Acceptance == "rejected" && stale.ConfirmedEffects.Count == 0 &&
                   stale.ResultingResources.Count == 0 && stale.ResultingRevision is null &&
                   handler.Calls == 3 &&
                   (stale.Message ?? string.Empty).Contains("expected revision", StringComparison.OrdinalIgnoreCase),
                $"{iface} stale validation did not have the same conflict/no-effect outcome");
            staleOutcomes.Add(stale);
        }

        Expect(staleOutcomes.Select(item => item.Outcome + ":" + item.UiState + ":" + item.ConfirmedEffects.Count)
                   .Distinct(StringComparer.Ordinal).Count() == 1,
            "failed validation effect differed between UI control, agent and Automation");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-cross-stranger", PrincipalKind.User, "Cross Stranger", "cross-stranger-pass").ConfigureAwait(false);
        var deniedOperation = new TypedOperationRequest("verify-cross-op-denied", "document.update", "1.0.0",
            stranger.Principal, stranger.Principal.PrincipalId, [doc],
            new Dictionary<string, string>(StringComparer.Ordinal) { [doc.IdentityKey] = "4" },
            "denied cross content", "document.update", ["write"]);
        var denied = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("agent", deniedOperation), handler, stranger).ConfigureAwait(false);
        Expect(denied.Outcome == "denied" && denied.UiState == "unavailable" &&
               denied.Acceptance == "rejected" && denied.ConfirmedEffects.Count == 0 &&
               denied.ResultingResources.Count == 0 && denied.ResultingRevision is null &&
               handler.Calls == 3 && !V10Json.Serialize(denied).Contains("denied cross content", StringComparison.Ordinal) &&
               (denied.Message ?? string.Empty).Contains("not permitted", StringComparison.OrdinalIgnoreCase),
            "alternative API bypassed the source permission or did not map denial to unavailable");

        foreach (var iface in new[] { "ui-control", "agent" })
        {
            var restricted = await rt.CrossInterfaceOperations.ExecuteAsync(
                Request(iface, Operation("view-" + iface, "4", "blocked cross content"), hostMode: "view"), handler, owner).ConfigureAwait(false);
            Expect(restricted.Outcome == "host-mode-restricted" && restricted.UiState == "unavailable" &&
                   restricted.Acceptance == "rejected" && restricted.ConfirmedEffects.Count == 0 &&
                   restricted.ResultingRevision is null && handler.Calls == 3 &&
                   (restricted.Message ?? string.Empty).Contains("host mode", StringComparison.OrdinalIgnoreCase),
                $"{iface} bypassed the host-mode restriction");
        }

        var reviewRequired = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("agent", Operation("review-required", "4", "review required content"),
                dataMutation: true, reviewed: false), handler, owner).ConfigureAwait(false);
        Expect(reviewRequired.Outcome == "review-required" && reviewRequired.UiState == "pending" &&
               reviewRequired.ConfirmedEffects.Count == 0 && reviewRequired.ResultingRevision is null &&
               handler.Calls == 3 &&
               (reviewRequired.Message ?? string.Empty).Contains("review", StringComparison.OrdinalIgnoreCase),
            "alternative API bypassed required Data review or did not map to pending");
        var reviewDone = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("ui-control", Operation("review-done", "4", "reviewed cross content"),
                dataMutation: true, reviewed: true), handler, owner).ConfigureAwait(false);
        Expect(reviewDone.Outcome == "completed" && reviewDone.UiState == "saved" &&
               reviewDone.ResultingRevision == "5" && handler.Calls == 4,
            "reviewed Data mutation did not complete through the canonical typed operation");

        var publicationRequired = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("agent", Operation("publish-required", "5", "publication required content"),
                requiresPublication: true, publicationContract: null), handler, owner).ConfigureAwait(false);
        Expect(publicationRequired.Outcome == "publication-required" &&
               publicationRequired.UiState == "pending" &&
               publicationRequired.ConfirmedEffects.Count == 0 && publicationRequired.ResultingRevision is null &&
               handler.Calls == 4 &&
               (publicationRequired.Message ?? string.Empty).Contains("publication", StringComparison.OrdinalIgnoreCase),
            "alternative API bypassed the publication contract or did not map to pending");
        var publicationDone = await rt.CrossInterfaceOperations.ExecuteAsync(
            Request("automation", Operation("publish-done", "5", "published cross content"),
                requiresPublication: true, publicationContract: "publication:approved:1"), handler, owner).ConfigureAwait(false);
        Expect(publicationDone.Outcome == "completed" && publicationDone.UiState == "saved" &&
               publicationDone.ResultingRevision == "6" && handler.Calls == 5,
            "published operation did not complete after the publication contract was supplied");
        var finalDoc = await rt.Resources.ResolveAsync(doc, owner).ConfigureAwait(false);
        Expect(finalDoc.Resource?.Content == "published cross content" && finalDoc.Resource.Ref.Revision == "6",
            "final cross-interface content-level result was not applied to the owner document");

        await ExpectV10Async(
            () => rt.CrossInterfaceOperations.ExecuteAsync(
                new CrossInterfaceOperationRequest("cli", Operation("bad-interface", "6", "x")), handler, owner),
            "cross.interface_invalid", "unknown calling interface").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.CrossInterfaceOperations.ExecuteAsync(
                new CrossInterfaceOperationRequest("agent", Operation("bad-host-mode", "6", "x"), "admin"), handler, owner),
            "cross.host_mode_invalid", "unknown host mode").ConfigureAwait(false);

        return "UI controls, agents and Automations call the same canonical typed editing operation for an owner and receive content-level outcomes; stale validation has the same conflict/no-effect outcome across all interfaces; outcomes map to saved/pending/conflicted/unavailable states; alternative interfaces cannot bypass source permission, host-mode restrictions, required Data review or the publication contract";
    }

    private async Task<string> EditTransactionBoundariesAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var host = new ResourceRef("verify-tx-host", ownerId, "document");
        var original = new ResourceRef("verify-tx-original", ownerId, "document");

        for (var frame = 1; frame <= 3; frame++)
        {
            var preview = await rt.EditTransactions.RecordOperationAsync(
                new EditTransactionRequest("verify-tx-preview-" + frame, "ctx-host", host, "drag",
                    "Drag preview " + frame, "1", "2", "width=300", "width=" + (300 + frame * 10),
                    IsPreview: true, TargetPlacementId: "verify-tx-placement"), owner).ConfigureAwait(false);
            Expect(preview.Action == "preview" && !preview.Applied &&
                   preview.ResultingState == "width=" + (300 + frame * 10) &&
                   (preview.Message ?? string.Empty).Contains("did not create an undo entry", StringComparison.OrdinalIgnoreCase),
                "preview frame created an undo entry or was reported as committed");
        }

        await ExpectV10Async(
            () => rt.EditTransactions.InspectHistoryAsync("ctx-host", host, owner),
            "transaction.history_not_found", "history created only by preview frames").ConfigureAwait(false);

        var placement = await rt.EditTransactions.RecordOperationAsync(
            new EditTransactionRequest("verify-tx-op-host", "ctx-host", host, "placement-change",
                "Resize placement", "1", "2", "width=300", "width=480",
                TargetPlacementId: "verify-tx-placement",
                IrreversibleExternalEffects: ["email.sent:verify"],
                CompletedSends: ["message.send:verify"],
                RevokedPermissions: ["grant.revoked:verify"]), owner).ConfigureAwait(false);
        Expect(placement.Action == "recorded" && placement.Applied &&
               placement.OperationId == "verify-tx-op-host" &&
               placement.OperationDescription == "Resize placement" &&
               placement.OwnerId == host.ResourceId &&
               placement.IntendedTarget is not null &&
               placement.IntendedTarget.Contains("Resize placement", StringComparison.Ordinal) &&
               placement.IntendedTarget.Contains(host.ResourceId, StringComparison.Ordinal) &&
               placement.IntendedTarget.Contains("verify-tx-op-host", StringComparison.Ordinal) &&
               placement.CurrentState == "width=300" && placement.ResultingState == "width=480" &&
               placement.PreservedEffects.Contains("email.sent:verify", StringComparer.Ordinal) &&
               placement.PreservedEffects.Contains("message.send:verify", StringComparer.Ordinal) &&
               placement.PreservedEffects.Contains("grant.revoked:verify", StringComparer.Ordinal) &&
               (placement.Message ?? string.Empty).Contains("cannot be undone", StringComparison.OrdinalIgnoreCase),
            "completed placement change did not record an attributable host operation with non-undoable effects stated");

        var embedded = await rt.EditTransactions.RecordOperationAsync(
            new EditTransactionRequest("verify-tx-op-embedded", "ctx-embedded", original, "typing-group",
                "Type in embedded original", "1", "2", "typed", "typed more",
                TargetPlacementId: "verify-tx-placement"), owner).ConfigureAwait(false);
        Expect(embedded.Action == "recorded" && embedded.Applied &&
               embedded.IntendedTarget is not null &&
               embedded.IntendedTarget.Contains("Type in embedded original", StringComparison.Ordinal) &&
               embedded.IntendedTarget.Contains(original.ResourceId, StringComparison.Ordinal) &&
               embedded.PreservedEffects.Count == 0,
            "embedded-original edit did not record an attributable owner operation");

        var hostHistory = await rt.EditTransactions.InspectHistoryAsync("ctx-host", host, owner).ConfigureAwait(false);
        var originalHistory = await rt.EditTransactions.InspectHistoryAsync("ctx-embedded", original, owner).ConfigureAwait(false);
        Expect(hostHistory.OwnerId == host.ResourceId && hostHistory.Undoable.Count == 1 &&
               hostHistory.Undoable[0].OperationId == "verify-tx-op-host" &&
               hostHistory.Undoable[0].OwnerId == host.ResourceId &&
               hostHistory.Undoable[0].Kind == "placement-change" &&
               hostHistory.Undoable[0].Description == "Resize placement" &&
               hostHistory.Undoable[0].ExpectedRevision == "1" &&
               hostHistory.Undoable[0].ResultRevision == "2" &&
               hostHistory.Undoable[0].PreservedEffects.Count == 3 &&
               hostHistory.Redoable.Count == 0,
            "host placement history did not contain only the host placement operation");
        Expect(originalHistory.OwnerId == original.ResourceId && originalHistory.Undoable.Count == 1 &&
               originalHistory.Undoable[0].OperationId == "verify-tx-op-embedded" &&
               originalHistory.Undoable[0].OwnerId == original.ResourceId &&
               originalHistory.Undoable[0].Kind == "typing-group" &&
               originalHistory.Undoable[0].Description == "Type in embedded original" &&
               originalHistory.Undoable[0].TargetPlacementId == "verify-tx-placement" &&
               originalHistory.Redoable.Count == 0,
            "embedded-original edit did not use the original owner's history rather than the host's");

        var embeddedTooltip = await rt.EditTransactions.GetUndoTooltipAsync("ctx-embedded", original, host, owner).ConfigureAwait(false);
        Expect(embeddedTooltip.UndoAvailable && embeddedTooltip.OwnersDiffer &&
               embeddedTooltip.OperationId == "verify-tx-op-embedded" &&
               embeddedTooltip.OperationDescription == "Type in embedded original" &&
               embeddedTooltip.UndoTarget is not null &&
               embeddedTooltip.UndoTarget.Contains("Type in embedded original", StringComparison.Ordinal) &&
               embeddedTooltip.UndoTarget.Contains(original.ResourceId, StringComparison.Ordinal) &&
               embeddedTooltip.Tooltip.Contains("Undo Type in embedded original", StringComparison.Ordinal) &&
               embeddedTooltip.Tooltip.Contains("affected owner", StringComparison.OrdinalIgnoreCase) &&
               embeddedTooltip.Tooltip.Contains(original.ResourceId, StringComparison.Ordinal),
            "undo tooltip did not name the operation and affected owner when they differ");
        var hostTooltip = await rt.EditTransactions.GetUndoTooltipAsync("ctx-host", host, host, owner).ConfigureAwait(false);
        Expect(hostTooltip.UndoAvailable && !hostTooltip.OwnersDiffer &&
               hostTooltip.OperationId == "verify-tx-op-host" &&
               hostTooltip.Tooltip == "Undo Resize placement",
            "same-owner undo tooltip did not name the operation without a differing owner");

        var undoEmbedded = await rt.EditTransactions.UndoAsync("ctx-embedded", original, owner).ConfigureAwait(false);
        Expect(undoEmbedded.Action == "undo" && undoEmbedded.Applied &&
               undoEmbedded.OperationId == "verify-tx-op-embedded" &&
               undoEmbedded.CurrentState == "typed more" && undoEmbedded.ResultingState == "typed" &&
               undoEmbedded.IntendedTarget is not null &&
               undoEmbedded.IntendedTarget.Contains("Type in embedded original", StringComparison.Ordinal) &&
               undoEmbedded.IntendedTarget.Contains(original.ResourceId, StringComparison.Ordinal) &&
               undoEmbedded.PreservedEffects.Count == 0 &&
               (undoEmbedded.Message ?? string.Empty).Contains("Undid Type in embedded original", StringComparison.Ordinal),
            "undo in embedded context did not reverse the embedded operation in that owner's history");
        var originalAfterUndo = await rt.EditTransactions.InspectHistoryAsync("ctx-embedded", original, owner).ConfigureAwait(false);
        var hostAfterUndo = await rt.EditTransactions.InspectHistoryAsync("ctx-host", host, owner).ConfigureAwait(false);
        Expect(originalAfterUndo.Undoable.Count == 0 && originalAfterUndo.Redoable.Count == 1 &&
               originalAfterUndo.Redoable[0].OperationId == "verify-tx-op-embedded" &&
               hostAfterUndo.Undoable.Count == 1 && hostAfterUndo.Undoable[0].OperationId == "verify-tx-op-host" &&
               hostAfterUndo.Redoable.Count == 0,
            "undo in embedded context altered the host's history or another context's history");
        var redoEmbedded = await rt.EditTransactions.RedoAsync("ctx-embedded", original, owner).ConfigureAwait(false);
        Expect(redoEmbedded.Action == "redo" && redoEmbedded.Applied &&
               redoEmbedded.OperationId == "verify-tx-op-embedded" &&
               redoEmbedded.CurrentState == "typed" && redoEmbedded.ResultingState == "typed more" &&
               (redoEmbedded.Message ?? string.Empty).Contains("Redid Type in embedded original", StringComparison.Ordinal),
            "redo did not reapply the still-valid embedded operation");

        var undoHost = await rt.EditTransactions.UndoAsync("ctx-host", host, owner).ConfigureAwait(false);
        Expect(undoHost.Action == "undo" && undoHost.Applied &&
               undoHost.OperationId == "verify-tx-op-host" &&
               undoHost.OperationDescription == "Resize placement" &&
               undoHost.CurrentState == "width=480" && undoHost.ResultingState == "width=300" &&
               undoHost.IntendedTarget is not null &&
               undoHost.IntendedTarget.Contains("Resize placement", StringComparison.Ordinal) &&
               undoHost.IntendedTarget.Contains(host.ResourceId, StringComparison.Ordinal) &&
               undoHost.PreservedEffects.Contains("email.sent:verify", StringComparer.Ordinal) &&
               undoHost.PreservedEffects.Contains("message.send:verify", StringComparer.Ordinal) &&
               undoHost.PreservedEffects.Contains("grant.revoked:verify", StringComparer.Ordinal) &&
               (undoHost.Message ?? string.Empty).Contains("preserved and cannot be undone", StringComparison.OrdinalIgnoreCase),
            "host undo did not reverse the operation, show its target or preserve non-undoable effects");
        var redoHost = await rt.EditTransactions.RedoAsync("ctx-host", host, owner).ConfigureAwait(false);
        Expect(redoHost.Action == "redo" && redoHost.Applied &&
               redoHost.OperationId == "verify-tx-op-host" &&
               redoHost.ResultingState == "width=480" &&
               redoHost.PreservedEffects.Count == 3,
            "redo did not reapply the host placement operation while preserving non-undoable effects");
        _ = await rt.EditTransactions.UndoAsync("ctx-host", host, owner).ConfigureAwait(false);
        var newer = await rt.EditTransactions.RecordOperationAsync(
            new EditTransactionRequest("verify-tx-op-newer", "ctx-host", host, "paste",
                "Paste text", "2", "3", "width=480", "width=480;text=b"), owner).ConfigureAwait(false);
        Expect(newer.Action == "recorded" && newer.Applied, "newer work did not record after undo");
        var staleRedo = await rt.EditTransactions.RedoAsync("ctx-host", host, owner).ConfigureAwait(false);
        Expect(staleRedo.Action == "redo" && !staleRedo.Applied &&
               (staleRedo.Message ?? string.Empty).Contains("no longer valid", StringComparison.OrdinalIgnoreCase),
            "redo was not invalidated by newer work in the same editing context");
        var hostAfterStaleRedo = await rt.EditTransactions.InspectHistoryAsync("ctx-host", host, owner).ConfigureAwait(false);
        Expect(hostAfterStaleRedo.Undoable.Count == 1 &&
               hostAfterStaleRedo.Undoable[0].OperationId == "verify-tx-op-newer" &&
               hostAfterStaleRedo.Redoable.Count == 0,
            "stale redo left an invalid redo entry or lost the newer operation");

        var defaultDocs = await rt.EditTransactions.GetCommandsAsync("Documents", owner).ConfigureAwait(false);
        Expect(defaultDocs.Surface == "Documents" && defaultDocs.BindingPreset == "default" &&
               defaultDocs.Commands.Count == 2 &&
               defaultDocs.Commands.Any(item => item.CommandId == "edit.undo" && item.Label == "Undo" &&
                   item.Binding == "Ctrl+Z" && item.Enabled && item.Configurable &&
                   item.Scope == "active-editor-history") &&
               defaultDocs.Commands.Any(item => item.CommandId == "edit.redo" && item.Label == "Redo" &&
                   item.Binding == "Ctrl+Shift+Z" && item.Enabled && item.Configurable &&
                   item.Scope == "active-editor-history"),
            "default Undo/Redo command bindings were not consistent or scoped to active editor history");
        var configuredSheets = await rt.EditTransactions.ConfigureBindingsAsync(
            new EditBindingsRequest("Sheets", "Ctrl+Z", "Ctrl+Y"), owner).ConfigureAwait(false);
        Expect(configuredSheets.Surface == "Sheets" && configuredSheets.BindingPreset == "configured" &&
               configuredSheets.Commands.Single(item => item.CommandId == "edit.undo").Binding == "Ctrl+Z" &&
               configuredSheets.Commands.Single(item => item.CommandId == "edit.redo").Binding == "Ctrl+Y",
            "configured keyboard bindings were not applied to the surface");
        var stillDefaultDocs = await rt.EditTransactions.GetCommandsAsync("Documents", owner).ConfigureAwait(false);
        Expect(stillDefaultDocs.BindingPreset == "default" &&
               stillDefaultDocs.Commands.Single(item => item.CommandId == "edit.redo").Binding == "Ctrl+Shift+Z",
            "configuring one surface changed another surface's bindings");
        foreach (var surface in new[] { "Documents", "Sheets", "Boards", "Flow", "Canvas", "Slides", "Forms", "Decks" })
        {
            var set = await rt.EditTransactions.GetCommandsAsync(surface, owner).ConfigureAwait(false);
            Expect(set.Commands.Select(item => item.CommandId).SequenceEqual(["edit.undo", "edit.redo"], StringComparer.Ordinal) &&
                   set.Commands.All(item => item.Scope == "active-editor-history" && item.Enabled && item.Configurable),
                $"editing surface {surface} did not expose the consistent Undo/Redo commands");
        }

        foreach (var kind in new[] { "typing-group", "drag", "paste", "style-application", "multi-object", "placement-change", "embedded-edit" })
        {
            var recordedKind = await rt.EditTransactions.RecordOperationAsync(
                new EditTransactionRequest("verify-tx-kind-" + kind, "ctx-kind-" + kind, host, kind,
                    "Operation " + kind, "1", "2", "before", "after"), owner).ConfigureAwait(false);
            Expect(recordedKind.Action == "recorded" && recordedKind.Applied &&
                   recordedKind.OperationDescription == "Operation " + kind &&
                   recordedKind.IntendedTarget is not null &&
                   recordedKind.IntendedTarget.Contains("Operation " + kind, StringComparison.Ordinal),
                $"completed {kind} operation did not create an attributable document operation");
            var kindHistory = await rt.EditTransactions.InspectHistoryAsync("ctx-kind-" + kind, host, owner).ConfigureAwait(false);
            Expect(kindHistory.Undoable.Count == 1 && kindHistory.Undoable[0].Kind == kind,
                $"{kind} operation was not recorded in the active context history");
        }

        await ExpectV10Async(
            () => rt.EditTransactions.RecordOperationAsync(
                new EditTransactionRequest("verify-tx-bad-kind", "ctx-bad-kind", host, "scroll", "Scroll",
                    "1", "2", "before", "after"), owner),
            "transaction.kind_invalid", "unsupported document operation kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.RecordOperationAsync(
                new EditTransactionRequest("verify-tx-kind-paste", "ctx-kind-paste", host, "drag", "Duplicate",
                    "1", "2", "before", "after"), owner),
            "transaction.exists", "duplicate operation identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.GetCommandsAsync("UnknownSurface", owner),
            "transaction.surface_invalid", "unsupported editing surface").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.ConfigureBindingsAsync(new EditBindingsRequest("UnknownSurface", "Ctrl+Z", "Ctrl+Y"), owner),
            "transaction.surface_invalid", "unsupported configuration surface").ConfigureAwait(false);
        var emptyUndo = await rt.EditTransactions.UndoAsync("ctx-empty", host, owner).ConfigureAwait(false);
        Expect(emptyUndo.Action == "undo" && !emptyUndo.Applied &&
               (emptyUndo.Message ?? string.Empty).Contains("Nothing to undo", StringComparison.OrdinalIgnoreCase),
            "undo in a context without history did not report nothing to undo");
        var emptyRedo = await rt.EditTransactions.RedoAsync("ctx-empty", host, owner).ConfigureAwait(false);
        Expect(emptyRedo.Action == "redo" && !emptyRedo.Applied &&
               (emptyRedo.Message ?? string.Empty).Contains("no longer valid", StringComparison.OrdinalIgnoreCase),
            "redo without history did not report an invalid redo");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-tx-stranger", PrincipalKind.User, "Transaction Stranger", "tx-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.InspectHistoryAsync("ctx-host", host, stranger),
            "transaction.permission_denied", "foreign history inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.UndoAsync("ctx-host", host, stranger),
            "transaction.permission_denied", "foreign undo").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.RedoAsync("ctx-host", host, stranger),
            "transaction.permission_denied", "foreign redo").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.GetUndoTooltipAsync("ctx-host", host, host, stranger),
            "transaction.permission_denied", "foreign undo tooltip").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.EditTransactions.RecordOperationAsync(
                new EditTransactionRequest("verify-tx-stranger-op", "ctx-host", host, "paste", "Foreign edit",
                    "3", "4", "before", "after"), stranger),
            "transaction.permission_denied", "foreign history record").ConfigureAwait(false);

        return "completed typing-group/drag/paste/style-application/multi-object/placement-change/embedded-edit operations record attributable document operations; preview frames create no undo entries; embedded-original edits use the original's history while placement changes use the host's; undo/redo route by active context, redo is invalidated by newer work, tooltips name operation and affected owner when different, commands/bindings are consistent and configurable, and irreversible effects/completed sends/revoked permissions are preserved and never claimed undoable";
    }

    private async Task<string> DocumentModesLocksAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var docA = new ResourceRef("verify-mode-doc-a", ownerId, "document");
        var docB = new ResourceRef("verify-mode-doc-b", ownerId, "document");
        var docC = new ResourceRef("verify-mode-doc-c", ownerId, "document");
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docA, "Mode Document A", "document", "1.0.0", "document",
                Classification.Private, "mode content", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docB, "Mode Document B", "document", "1.0.0", "document",
                Classification.Private, "mode content b", null, null), owner).ConfigureAwait(false);
        _ = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(docC, "Mode Document C", "document", "1.0.0", "document",
                Classification.Private, "mode content c", null, null), owner).ConfigureAwait(false);

        var configured = await rt.DocumentModes.ConfigureAsync(
            new DocumentModeRequest("verify-mode-1", docA, "scene", SupportsSuggest: true, SpatialLocked: true,
                InitialMode: "Edit", InitialAgentPermission: "read-only"), owner).ConfigureAwait(false);
        Expect(configured.Mode == "Edit" && configured.EffectiveMode == "Edit" &&
               configured.AgentPermissionLevel == "read-only" &&
               configured.SourceAccessState == "read" && configured.AuthoringAccessState == "write" &&
               configured.EffectiveAuthoring == "allowed" && configured.SpatialLocked &&
               !configured.ViewDisablesAuthoring && configured.ActiveEditorOwner == docA.ResourceId &&
               configured.VisibleIndependentControls.Contains("DocumentMode:Edit", StringComparer.Ordinal) &&
               configured.VisibleIndependentControls.Contains("AgentPermission:read-only", StringComparer.Ordinal) &&
               configured.VisibleIndependentControls.Contains("SourceAccess:read", StringComparer.Ordinal) &&
               configured.VisibleIndependentControls.Contains("SpatialLock:locked", StringComparer.Ordinal),
            "Edit mode, independent agent/source controls and spatial lock were not visible");

        var moveBlocked = await rt.DocumentModes.TryOperationAsync("verify-mode-1", "spatial-move", "spatial", owner).ConfigureAwait(false);
        var resizeBlocked = await rt.DocumentModes.TryOperationAsync("verify-mode-1", "spatial-resize", "spatial", owner).ConfigureAwait(false);
        Expect(!moveBlocked.Applied && moveBlocked.Outcome == "blocked" &&
               !resizeBlocked.Applied && resizeBlocked.Outcome == "blocked" &&
               (moveBlocked.Explanation ?? string.Empty).Contains("Spatial lock", StringComparison.OrdinalIgnoreCase) &&
               (moveBlocked.Explanation ?? string.Empty).Contains("text editing remains governed separately", StringComparison.OrdinalIgnoreCase) &&
               moveBlocked.Mode == "Edit" && moveBlocked.SpatialLocked &&
               (resizeBlocked.Explanation ?? string.Empty).Contains("movement and resizing", StringComparison.OrdinalIgnoreCase),
            "spatial lock did not prevent movement/resizing with a readable explanation");
        var textAllowed = await rt.DocumentModes.TryOperationAsync("verify-mode-1", "text-edit", "text", owner).ConfigureAwait(false);
        Expect(textAllowed.Applied && textAllowed.Outcome == "applied" && textAllowed.Scope == "text" &&
               textAllowed.Mode == "Edit" && textAllowed.SpatialLocked &&
               textAllowed.Explanation.Contains("Edit", StringComparison.Ordinal),
            "spatial lock incorrectly blocked separate text editing");

        await ExpectV10Async(
            () => rt.DocumentModes.TryOperationAsync("verify-mode-1", "spatial-move", "text", owner),
            "modes.operation_scope_mismatch", "spatial operation in text scope").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.TryOperationAsync("verify-mode-1", "delete-all", "text", owner),
            "modes.operation_invalid", "unknown authoring operation").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.TryOperationAsync("verify-mode-1", "text-edit", "canvas", owner),
            "modes.scope_invalid", "unknown operation scope").ConfigureAwait(false);

        var readonlyProposal = await rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-ro", "readonly proposal content", "text", owner).ConfigureAwait(false);
        Expect(readonlyProposal.Prepared && !readonlyProposal.Applied && readonlyProposal.State == "prepared",
            "agent proposal was not prepared under Edit");
        var readonlyApply = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-ro", owner).ConfigureAwait(false);
        Expect(!readonlyApply.Applied && readonlyApply.State == "blocked" &&
               (readonlyApply.Message ?? string.Empty).Contains("agent permission level is read-only", StringComparison.OrdinalIgnoreCase),
            "read-only agent permission did not block applying an agent proposal");
        await ExpectV10Async(
            () => rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-1", "verify-mode-proposal-ro", "duplicate", "text", owner),
            "modes.proposal_exists", "duplicate agent proposal identity").ConfigureAwait(false);

        var agentPermission = await rt.DocumentModes.SetAgentPermissionAsync("verify-mode-1", "edit", owner).ConfigureAwait(false);
        Expect(agentPermission.Mode == "Edit" && agentPermission.AgentPermissionLevel == "edit" &&
               agentPermission.SourceAccessState == "read" && agentPermission.AuthoringAccessState == "write" &&
               agentPermission.SpatialLocked && agentPermission.VisibleIndependentControls.Contains("AgentPermission:edit", StringComparer.Ordinal),
            "setting the agent permission changed the mode or source permissions");
        var readonlyApplied = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-ro", owner).ConfigureAwait(false);
        Expect(readonlyApplied.Applied && readonlyApplied.State == "applied",
            "agent proposal did not apply after the independent agent permission allowed it");

        var view = await rt.DocumentModes.SetModeAsync("verify-mode-1", "View", owner).ConfigureAwait(false);
        Expect(view.Mode == "View" && view.EffectiveMode == "View" &&
               view.EffectiveAuthoring == "view-only" && view.ViewDisablesAuthoring &&
               view.AgentPermissionLevel == "edit" && view.SourceAccessState == "read" &&
               view.AuthoringAccessState == "write" && view.SpatialLocked,
            "View mode did not disable authoring while leaving independent controls visible");
        var viewText = await rt.DocumentModes.TryOperationAsync("verify-mode-1", "text-edit", "text", owner).ConfigureAwait(false);
        var viewSpatial = await rt.DocumentModes.TryOperationAsync("verify-mode-1", "spatial-move", "spatial", owner).ConfigureAwait(false);
        Expect(!viewText.Applied && viewText.Outcome == "blocked" &&
               (viewText.Explanation ?? string.Empty).Contains("View mode disables authoring commands", StringComparison.OrdinalIgnoreCase) &&
               viewText.Mode == "View" && viewText.AgentPermissionLevel == "edit" &&
               !viewSpatial.Applied && viewSpatial.Outcome == "blocked" &&
               (viewSpatial.Explanation ?? string.Empty).Contains("View mode", StringComparison.OrdinalIgnoreCase),
            "View mode did not disable authoring commands with a readable explanation on attempted editing");

        var preparedInView = await rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-text", "proposed text edit", "text", owner).ConfigureAwait(false);
        Expect(preparedInView.Prepared && !preparedInView.Applied &&
               preparedInView.State == "prepared" &&
               (preparedInView.Message ?? string.Empty).Contains("applying requires current authoring and access conditions", StringComparison.OrdinalIgnoreCase),
            "agent proposal could not be prepared while viewing");
        var applyInView = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-text", owner).ConfigureAwait(false);
        Expect(!applyInView.Applied && applyInView.State == "blocked" &&
               (applyInView.Message ?? string.Empty).Contains("View mode disables authoring", StringComparison.OrdinalIgnoreCase),
            "agent proposal applied while the document was in View mode");
        var editAgain = await rt.DocumentModes.SetModeAsync("verify-mode-1", "Edit", owner).ConfigureAwait(false);
        Expect(editAgain.Mode == "Edit" && editAgain.EffectiveAuthoring == "allowed" &&
               !editAgain.ViewDisablesAuthoring && editAgain.AgentPermissionLevel == "edit" &&
               editAgain.SpatialLocked,
            "returning to Edit did not restore authoring conditions");
        var applyText = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-text", owner).ConfigureAwait(false);
        Expect(applyText.Applied && applyText.State == "applied" &&
               (applyText.Message ?? string.Empty).Contains("applied under current authoring and access conditions", StringComparison.OrdinalIgnoreCase),
            "text agent proposal did not apply under Edit after its independent conditions were met");

        var preparedSpatial = await rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-spatial", "proposed spatial move", "spatial", owner).ConfigureAwait(false);
        Expect(preparedSpatial.Prepared && preparedSpatial.Scope == "spatial",
            "spatial agent proposal was not prepared");
        var applyLocked = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-spatial", owner).ConfigureAwait(false);
        Expect(!applyLocked.Applied && applyLocked.State == "blocked" &&
               (applyLocked.Message ?? string.Empty).Contains("Spatial lock", StringComparison.OrdinalIgnoreCase),
            "spatial agent proposal applied while the scene was locked");
        var unlocked = await rt.DocumentModes.SetSpatialLockAsync("verify-mode-1", false, owner).ConfigureAwait(false);
        Expect(!unlocked.SpatialLocked && unlocked.Mode == "Edit" &&
               unlocked.AgentPermissionLevel == "edit" &&
               unlocked.AuthoringAccessState == "write",
            "unlocking the scene changed mode, agent permission or access");
        var applySpatial = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1",
            "verify-mode-proposal-spatial", owner).ConfigureAwait(false);
        Expect(applySpatial.Applied && applySpatial.State == "applied",
            "spatial agent proposal did not apply after the scene was unlocked");
        var suggest = await rt.DocumentModes.SetModeAsync("verify-mode-1", "Suggest", owner).ConfigureAwait(false);
        Expect(suggest.Mode == "Suggest" && suggest.EffectiveMode == "Suggest" &&
               !suggest.ViewDisablesAuthoring && suggest.EffectiveAuthoring == "allowed",
            "Suggest mode was not available on a supporting document");

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-mode-member", PrincipalKind.User, "Mode Member", "mode-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "resource.read", docB.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        var grantsBefore = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        var memberState = await rt.DocumentModes.ConfigureAsync(
            new DocumentModeRequest("verify-mode-2", docB, "document", SupportsSuggest: true, SpatialLocked: false,
                InitialMode: "Edit", InitialAgentPermission: "edit"), member).ConfigureAwait(false);
        Expect(memberState.Mode == "Edit" && memberState.AgentPermissionLevel == "edit" &&
               memberState.SourceAccessState == "read" && memberState.AuthoringAccessState == "denied" &&
               memberState.EffectiveAuthoring == "denied" &&
               memberState.VisibleIndependentControls.Contains("SourceAccess:read", StringComparer.Ordinal) &&
               memberState.VisibleIndependentControls.Contains("AuthoringAccess:denied", StringComparer.Ordinal),
            "selecting Edit claimed authoring access the member account lacks");
        var memberOp = await rt.DocumentModes.TryOperationAsync("verify-mode-2", "text-edit", "text", member).ConfigureAwait(false);
        Expect(!memberOp.Applied && memberOp.Outcome == "blocked" &&
               (memberOp.Explanation ?? string.Empty).Contains("account lacks authoring access", StringComparison.OrdinalIgnoreCase) &&
               memberOp.Mode == "Edit" && memberOp.AgentPermissionLevel == "edit" &&
               memberOp.SourceAccessState == "read" && memberOp.AuthoringAccessState == "denied",
            "member account without write access was allowed to author by selecting Edit");
        var memberProposal = await rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-2",
            "verify-mode-proposal-member", "member proposal", "text", member).ConfigureAwait(false);
        Expect(memberProposal.Prepared && !memberProposal.Applied,
            "member agent proposal could not be prepared");
        var memberApply = await rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-2",
            "verify-mode-proposal-member", member).ConfigureAwait(false);
        Expect(!memberApply.Applied && memberApply.State == "blocked" &&
               (memberApply.Message ?? string.Empty).Contains("account lacks authoring access", StringComparison.OrdinalIgnoreCase),
            "agent proposal applied without the account authoring access it lacks");
        var memberEditAgain = await rt.DocumentModes.SetModeAsync("verify-mode-2", "Edit", member).ConfigureAwait(false);
        Expect(memberEditAgain.Mode == "Edit" && memberEditAgain.AuthoringAccessState == "denied" &&
               memberEditAgain.EffectiveAuthoring == "denied",
            "re-selecting Edit changed account access");
        var memberHigherAgent = await rt.DocumentModes.SetAgentPermissionAsync("verify-mode-2", "take-actions", member).ConfigureAwait(false);
        Expect(memberHigherAgent.AgentPermissionLevel == "take-actions" &&
               memberHigherAgent.AuthoringAccessState == "denied" &&
               memberHigherAgent.EffectiveAuthoring == "denied" &&
               memberHigherAgent.SourceAccessState == "read",
            "raising agent permission granted account authoring access");
        var grantsAfter = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfter.Count == grantsBefore.Count &&
               grantsAfter.All(grant => grant.Scopes.SequenceEqual(["read"], StringComparer.Ordinal)),
            "mode or agent permission changes issued or widened source permission grants");

        var unsupported = await rt.DocumentModes.ConfigureAsync(
            new DocumentModeRequest("verify-mode-3", docC, "document", SupportsSuggest: false,
                InitialMode: "View"), owner).ConfigureAwait(false);
        Expect(!unsupported.SupportsSuggest && unsupported.Mode == "View",
            "unsupported-Suggest document was not configured in View");
        await ExpectV10Async(
            () => rt.DocumentModes.SetModeAsync("verify-mode-3", "Suggest", owner),
            "modes.suggest_unsupported", "Suggest mode on unsupported document").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.SetModeAsync("verify-mode-1", "Delete", owner),
            "modes.mode_invalid", "invalid document mode").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.SetAgentPermissionAsync("verify-mode-1", "admin", owner),
            "modes.agent_permission_invalid", "invalid agent permission level").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.ConfigureAsync(
                new DocumentModeRequest("verify-mode-1", docA, "scene", true), owner),
            "modes.document_exists", "duplicate interaction document identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.ApplyAgentProposalAsync("verify-mode-1", "verify-mode-missing-proposal", owner),
            "modes.proposal_not_found", "unknown agent proposal").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-mode-stranger", PrincipalKind.User, "Mode Stranger", "mode-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.InspectAsync("verify-mode-1", stranger),
            "modes.permission_denied", "foreign document interaction inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.SetModeAsync("verify-mode-1", "View", stranger),
            "modes.permission_denied", "foreign mode change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.SetAgentPermissionAsync("verify-mode-1", "edit", stranger),
            "modes.permission_denied", "foreign agent permission change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.TryOperationAsync("verify-mode-1", "text-edit", "text", stranger),
            "modes.permission_denied", "foreign authoring attempt").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.PrepareAgentProposalAsync("verify-mode-1", "stranger-proposal", "x", "text", stranger),
            "modes.permission_denied", "foreign proposal preparation").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DocumentModes.InspectAsync("verify-mode-missing", owner),
            "modes.not_found", "unknown interaction document").ConfigureAwait(false);

        return "Edit/Suggest/View describe interaction; spatial lock blocks scene movement/resizing with a readable explanation while text editing remains separate; agent permission and source permissions are visible independent controls; View disables authoring commands with explanation; selecting Edit or raising agent permission grants no missing account access; agent proposals may be prepared while viewing but apply only under current authoring/access/lock/agent conditions; invalid modes/levels/operations/scopes and foreign access are refused";
    }

    private async Task<string> QuestionsApprovalsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var q1 = await rt.Questions.RaiseQuestionAsync(
            new QuestionRequest("verify-q-1", "verify-task-q", "verify-conv-q",
                "Which database should production use?", "Update deployment configuration",
                ["PostgreSQL", "SQLite"]), owner).ConfigureAwait(false);
        Expect(q1.State == "pending" && q1.Pending && q1.PendingBadge == "Pending answer" &&
               !q1.ViewOpen && q1.Question == "Which database should production use?" &&
               q1.AffectedWork == "Update deployment configuration" &&
               q1.Choices.SequenceEqual(["PostgreSQL", "SQLite"], StringComparer.Ordinal) &&
               q1.AllowWrittenAnswer &&
               q1.ConversationCardLabel.Contains("Which database should production use?", StringComparison.Ordinal) &&
               q1.ConversationCardLabel.Contains("pending", StringComparison.OrdinalIgnoreCase) &&
               q1.TaskListRow.Contains("Questions/verify-task-q/verify-q-1", StringComparison.Ordinal) &&
               q1.TaskListRow.Contains("pending", StringComparison.OrdinalIgnoreCase) &&
               q1.EnteredAnswer is null && q1.AnswerState is null &&
               !q1.ReceivedVisible && !q1.AppliedVisible && !q1.CountsAsAnswer,
            "pending question did not appear as a labelled conversation card and task Questions row");

        var opened = await rt.Questions.OpenQuestionViewAsync("verify-q-1", owner).ConfigureAwait(false);
        Expect(opened.ViewOpen && opened.State == "pending" && opened.PendingBadge == "Pending answer" &&
               opened.Question == "Which database should production use?" &&
               opened.Choices.Contains("PostgreSQL", StringComparer.Ordinal) &&
               opened.AllowWrittenAnswer && opened.AffectedWork == "Update deployment configuration",
            "question detail view did not show question, pending badge, choices/answer field and affected work");
        var closedPending = await rt.Questions.CloseQuestionViewAsync("verify-q-1", owner).ConfigureAwait(false);
        Expect(!closedPending.ViewOpen && closedPending.State == "pending" && closedPending.Pending &&
               closedPending.EnteredAnswer is null && closedPending.AnswerState is null &&
               !closedPending.ReceivedVisible && !closedPending.AppliedVisible &&
               !closedPending.CountsAsAnswer,
            "closing the pending question view counted as an answer or changed its decision");

        await ExpectV10Async(
            () => rt.Questions.SubmitChoiceAsync("verify-q-1", "Oracle", owner),
            "question.choice_invalid", "choice outside the visible choices").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.ApplyAnswerAsync("verify-q-1", owner),
            "question.answer_required", "applying before any received answer").ConfigureAwait(false);
        var received = await rt.Questions.SubmitChoiceAsync("verify-q-1", "PostgreSQL", owner).ConfigureAwait(false);
        Expect(received.State == "answered" && !received.Pending &&
               received.EnteredAnswer == "PostgreSQL" && received.AnswerState == "received" &&
               received.ReceivedVisible && !received.AppliedVisible && received.CountsAsAnswer,
            "submitted answer did not show Received beside the saved answer");
        var inspectedReceived = await rt.Questions.InspectQuestionAsync("verify-q-1", owner).ConfigureAwait(false);
        Expect(inspectedReceived.AnswerState == "received" && inspectedReceived.EnteredAnswer == "PostgreSQL" &&
               inspectedReceived.ReceivedVisible && !inspectedReceived.AppliedVisible,
            "received answer state was not persisted");
        var applied = await rt.Questions.ApplyAnswerAsync("verify-q-1", owner).ConfigureAwait(false);
        Expect(applied.State == "applied" && applied.AnswerState == "applied" &&
               applied.EnteredAnswer == "PostgreSQL" && applied.ReceivedVisible &&
               applied.AppliedVisible && applied.CountsAsAnswer,
            "incorporating the answer did not show Applied beside Received and the saved answer");

        var q3 = await rt.Questions.RaiseQuestionAsync(
            new QuestionRequest("verify-q-3", "verify-task-q-3", "verify-conv-q-3",
                "Which database should staging use?", "Update staging config", ["A", "B"]), owner).ConfigureAwait(false);
        _ = await rt.Questions.SubmitChoiceAsync("verify-q-3", "A", owner).ConfigureAwait(false);
        var changed = await rt.Questions.ChangeQuestionAsync("verify-q-3",
            "Which database should staging use now?", "Requirement changed after answer", owner).ConfigureAwait(false);
        Expect(changed.Question == "Which database should staging use now?" &&
               changed.State == "needs-review" && changed.AnswerState == "needs-review" &&
               changed.EnteredAnswer == "A" && !changed.ReceivedVisible && !changed.AppliedVisible &&
               !changed.CountsAsAnswer && !changed.Pending &&
               (changed.ReviewExplanation ?? string.Empty).Contains("retained and needs review", StringComparison.OrdinalIgnoreCase) &&
               (changed.ReviewExplanation ?? string.Empty).Contains("Requirement changed after answer", StringComparison.Ordinal) &&
               changed.ChangeReason == "Requirement changed after answer",
            "changed question did not retain the entered answer and explain why it needs review");

        var q4 = await rt.Questions.RaiseQuestionAsync(
            new QuestionRequest("verify-q-4", "verify-task-q-4", "verify-conv-q-4",
                "Describe migration notes", "Write migration notes", [], AllowWrittenAnswer: true), owner).ConfigureAwait(false);
        var written = await rt.Questions.SubmitWrittenAnswerAsync("verify-q-4",
            "We should use SQLite for staging", owner).ConfigureAwait(false);
        Expect(written.State == "answered" && written.AnswerState == "received" &&
               written.EnteredAnswer == "We should use SQLite for staging" &&
               written.ReceivedVisible && !written.AppliedVisible && written.AllowWrittenAnswer,
            "labelled written-answer field did not save the answer with Received state");
        var withdrawn = await rt.Questions.WithdrawQuestionAsync("verify-q-4",
            "Owner withdrew the question", owner).ConfigureAwait(false);
        Expect(withdrawn.AnswerState == "needs-review" && withdrawn.State == "needs-review" &&
               withdrawn.EnteredAnswer == "We should use SQLite for staging" &&
               !withdrawn.ReceivedVisible && !withdrawn.AppliedVisible && !withdrawn.CountsAsAnswer &&
               (withdrawn.ReviewExplanation ?? string.Empty).Contains("retained and needs review", StringComparison.OrdinalIgnoreCase) &&
               (withdrawn.ReviewExplanation ?? string.Empty).Contains("Owner withdrew the question", StringComparison.Ordinal),
            "withdrawn question did not retain the entered answer and explain why it needs review");

        await ExpectV10Async(
            () => rt.Questions.RaiseQuestionAsync(
                new QuestionRequest("verify-q-bad", "verify-task-q", "verify-conv-q", "No options",
                    "Nothing affected", [], AllowWrittenAnswer: false), owner),
            "question.options_required", "question without choices or written field").ConfigureAwait(false);
        var q2 = await rt.Questions.RaiseQuestionAsync(
            new QuestionRequest("verify-q-2", "verify-task-q-2", "verify-conv-q-2", "Pick one",
                "Affect work", ["Only choice"], AllowWrittenAnswer: false), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.SubmitWrittenAnswerAsync("verify-q-2", "Not offered here", owner),
            "question.written_answer_not_allowed", "written answer when no labelled answer field exists").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.RaiseQuestionAsync(
                new QuestionRequest("verify-q-1", "verify-task-q", "verify-conv-q", "Duplicate",
                    "Work", ["A"]), owner),
            "question.exists", "duplicate question identity").ConfigureAwait(false);

        var approval = await rt.Questions.RequestActionApprovalAsync(
            new ActionApprovalRequest("verify-a-1", "verify-task-q", "deploy-prod-cluster", "Restart API pods"),
            owner).ConfigureAwait(false);
        Expect(approval.State == "pending" && approval.DecisionPending && approval.ViewOpen &&
               approval.ExactTarget == "deploy-prod-cluster" &&
               approval.ProposedEffect == "Restart API pods" &&
               !approval.CountsAsPermission && !approval.CountsAsAnswer &&
               (approval.Message ?? string.Empty).Contains("separate review", StringComparison.OrdinalIgnoreCase),
            "action approval did not open a separate review of the exact target and proposed effect");
        var closedApproval = await rt.Questions.CloseActionApprovalViewAsync("verify-a-1", owner).ConfigureAwait(false);
        Expect(!closedApproval.ViewOpen && closedApproval.State == "pending" &&
               closedApproval.DecisionPending && !closedApproval.CountsAsPermission &&
               !closedApproval.CountsAsAnswer &&
               closedApproval.ExactTarget == "deploy-prod-cluster" &&
               closedApproval.ProposedEffect == "Restart API pods",
            "closing the action approval view counted as a decision or permission");
        var reopenedApproval = await rt.Questions.OpenActionApprovalViewAsync("verify-a-1", owner).ConfigureAwait(false);
        Expect(reopenedApproval.ViewOpen && reopenedApproval.State == "pending" && reopenedApproval.DecisionPending,
            "reopened approval view lost its pending decision");
        var approved = await rt.Questions.DecideActionApprovalAsync("verify-a-1", true, owner).ConfigureAwait(false);
        Expect(approved.State == "approved" && !approved.DecisionPending &&
               approved.CountsAsPermission && !approved.CountsAsAnswer &&
               approved.ExactTarget == "deploy-prod-cluster" &&
               approved.ProposedEffect == "Restart API pods",
            "separate action approval decision did not retain exact target/effect or count as a permission");
        var inspectedApproval = await rt.Questions.InspectActionApprovalAsync("verify-a-1", owner).ConfigureAwait(false);
        Expect(inspectedApproval.State == "approved" && !inspectedApproval.DecisionPending &&
               inspectedApproval.CountsAsPermission && !inspectedApproval.CountsAsAnswer,
            "approved action approval was not persisted separately");
        await ExpectV10Async(
            () => rt.Questions.DecideActionApprovalAsync("verify-a-1", false, owner),
            "approval.already_decided", "second decision on an action approval").ConfigureAwait(false);

        _ = await rt.Questions.RequestActionApprovalAsync(
            new ActionApprovalRequest("verify-a-2", "verify-task-q", "delete-staging-db", "Drop staging tables"),
            owner).ConfigureAwait(false);
        var closedA2 = await rt.Questions.CloseActionApprovalViewAsync("verify-a-2", owner).ConfigureAwait(false);
        Expect(closedA2.DecisionPending && !closedA2.CountsAsPermission,
            "closing a second approval view altered its pending decision");
        var denied = await rt.Questions.DecideActionApprovalAsync("verify-a-2", false, owner).ConfigureAwait(false);
        Expect(denied.State == "denied" && !denied.DecisionPending &&
               !denied.CountsAsPermission && !denied.CountsAsAnswer,
            "denied action approval did not clear the pending decision without permission");
        await ExpectV10Async(
            () => rt.Questions.RequestActionApprovalAsync(
                new ActionApprovalRequest("verify-a-1", "verify-task-q", "x", "y"), owner),
            "approval.exists", "duplicate action approval identity").ConfigureAwait(false);

        var q1AfterApprovals = await rt.Questions.InspectQuestionAsync("verify-q-1", owner).ConfigureAwait(false);
        Expect(q1AfterApprovals.State == "applied" && q1AfterApprovals.AppliedVisible &&
               q1AfterApprovals.EnteredAnswer == "PostgreSQL",
            "separate action approvals changed the applied question state");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-question-stranger", PrincipalKind.User, "Question Stranger", "question-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.InspectQuestionAsync("verify-q-1", stranger),
            "question.permission_denied", "foreign question inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.CloseQuestionViewAsync("verify-q-1", stranger),
            "question.permission_denied", "foreign question view close").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.SubmitChoiceAsync("verify-q-1", "PostgreSQL", stranger),
            "question.permission_denied", "foreign question answer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.ChangeQuestionAsync("verify-q-1", "x", "reason", stranger),
            "question.permission_denied", "foreign question change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.InspectActionApprovalAsync("verify-a-1", stranger),
            "question.permission_denied", "foreign action approval inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.CloseActionApprovalViewAsync("verify-a-1", stranger),
            "question.permission_denied", "foreign action approval view close").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.DecideActionApprovalAsync("verify-a-1", false, stranger),
            "question.permission_denied", "foreign action approval decision").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.InspectQuestionAsync("verify-q-missing", owner),
            "question.not_found", "unknown question").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Questions.InspectActionApprovalAsync("verify-a-missing", owner),
            "approval.not_found", "unknown action approval").ConfigureAwait(false);

        return "pending questions appear as labelled conversation cards and task Questions rows with question/pending badge/choices/answer field/affected work; submitted answers show Received then Applied beside the saved answer; changed/withdrawn questions retain entered answers and explain why review is needed; action approval is a separate exact target/effect review whose closed view leaves the decision pending and counts as neither answer nor permission; foreign/duplicate/unknown cases are refused";
    }

    private async Task<string> SharingReferencesAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var host = new ResourceRef("verify-share-host", ownerId, "document");
        var refAllowed = new ResourceRef("verify-share-allowed", ownerId, "document");
        var refRestricted = new ResourceRef("verify-share-restricted", ownerId, "document");
        var refOmitted = new ResourceRef("verify-share-omitted", ownerId, "document");
        var refSnapshot = new ResourceRef("verify-share-snapshot", ownerId, "document");
        var refExportRestricted = new ResourceRef("verify-share-export-restricted", ownerId, "document");
        foreach (var (reference, title) in new[]
                 {
                     (host, "Share Host"), (refAllowed, "Allowed Original"), (refRestricted, "Restricted Original"),
                     (refOmitted, "Omitted Original"), (refSnapshot, "Snapshot Original"),
                     (refExportRestricted, "Export Restricted Original")
                 })
        {
            _ = await rt.Resources.RegisterAsync(
                new RegisterResourceRequest(reference, title, "document", "1.0.0", "document",
                    Classification.Private, "content for " + title, null, null), owner).ConfigureAwait(false);
        }

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-share-member", PrincipalKind.User, "Share Member", "share-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "resource.read", refAllowed.IdentityKey, ["read"]), owner).ConfigureAwait(false);
        var grantsBefore = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        var audience = new[]
        {
            new SharingAudienceMember(ownerId, rt.Owner.Kind),
            new SharingAudienceMember(memberId, member.Principal.Kind)
        };
        var review = await rt.SharingReferences.CreateReviewAsync(
            new ShareReviewRequest("verify-share-1", host, audience,
            [
                new LinkedOriginalInput("verify-share-ref-allowed", refAllowed, "Allowed Original"),
                new LinkedOriginalInput("verify-share-ref-restricted", refRestricted, "Restricted Original",
                    SnapshotContent: "restricted snapshot content",
                    PlaceholderText: "Permission required to view restricted original"),
                new LinkedOriginalInput("verify-share-ref-omitted", refOmitted, "Omitted Original",
                    PlaceholderPermitted: false),
                new LinkedOriginalInput("verify-share-ref-snapshot", refSnapshot, "Snapshot Original",
                    SnapshotRequested: true, SnapshotContent: "captured snapshot content", ExportAllowed: true),
                new LinkedOriginalInput("verify-share-ref-export-restricted", refExportRestricted,
                    "Export Restricted Original", ExportAllowed: false,
                    PlaceholderText: "Export-restricted placeholder")
            ]), owner).ConfigureAwait(false);
        Expect(review.ShareId == "verify-share-1" && review.HostAudience.Count == 2 &&
               review.References.Count == 5 && !review.HostShareWidenedSourceAccess &&
               review.RestrictedOriginals.SequenceEqual(
                   ["verify-share-ref-restricted", "verify-share-ref-omitted", "verify-share-ref-snapshot",
                    "verify-share-ref-export-restricted"], StringComparer.Ordinal),
            "share review did not list host audience and separately list restricted linked originals");

        var allowedRef = review.References.Single(item => item.ReferenceId == "verify-share-ref-allowed");
        Expect(!allowedRef.MayPreventViewing && !allowedRef.SnapshotPublished &&
               allowedRef.OfferedActions.Contains("share-original", StringComparer.Ordinal) &&
               allowedRef.OfferedActions.Contains("include-snapshot", StringComparer.Ordinal) &&
               !allowedRef.OfferedActions.Contains("keep-restricted-link", StringComparer.Ordinal) &&
               allowedRef.OwnerAccessFlowAction.Contains(ownerId, StringComparison.Ordinal) &&
               allowedRef.OwnerAccessFlowAction.Contains("access flow", StringComparison.OrdinalIgnoreCase) &&
               allowedRef.OwnerAccessFlowAction.Contains("Allowed Original", StringComparison.Ordinal) &&
               allowedRef.State == "reviewed",
            "accessible linked original did not expose owner access flow and allowed snapshot options");
        var restrictedRef = review.References.Single(item => item.ReferenceId == "verify-share-ref-restricted");
        Expect(restrictedRef.MayPreventViewing && !restrictedRef.SnapshotPublished &&
               !restrictedRef.SnapshotRequested && restrictedRef.ExportAllowed &&
               restrictedRef.SnapshotContent == "restricted snapshot content" &&
               restrictedRef.PlaceholderPermitted && restrictedRef.PlaceholderText == "Permission required to view restricted original" &&
               restrictedRef.OfferedActions.SequenceEqual(
                   ["share-original", "include-snapshot", "keep-restricted-link"], StringComparer.Ordinal) &&
               restrictedRef.OwnerAccessFlowAction.Contains("access flow", StringComparison.OrdinalIgnoreCase),
            "restricted linked original did not offer owner access flow, allowed snapshot or restricted link");
        var omittedRef = review.References.Single(item => item.ReferenceId == "verify-share-ref-omitted");
        Expect(omittedRef.MayPreventViewing && !omittedRef.PlaceholderPermitted &&
               omittedRef.OfferedActions.Contains("keep-restricted-link", StringComparer.Ordinal),
            "restricted linked original without placeholder did not keep restricted link option");
        var snapshotRef = review.References.Single(item => item.ReferenceId == "verify-share-ref-snapshot");
        Expect(snapshotRef.MayPreventViewing && snapshotRef.SnapshotRequested && snapshotRef.SnapshotPublished &&
               snapshotRef.SnapshotContent == "captured snapshot content" &&
               snapshotRef.State == "snapshot-published-explicitly" &&
               !snapshotRef.OfferedActions.Contains("include-snapshot", StringComparer.Ordinal) &&
               snapshotRef.OfferedActions.Contains("share-original", StringComparer.Ordinal) &&
               snapshotRef.OfferedActions.Contains("keep-restricted-link", StringComparer.Ordinal) &&
               (snapshotRef.Message ?? string.Empty).Contains("explicitly published", StringComparison.OrdinalIgnoreCase),
            "explicit snapshot inclusion was not recorded as publication under source terms");
        var exportRestrictedRef = review.References.Single(item => item.ReferenceId == "verify-share-ref-export-restricted");
        Expect(exportRestrictedRef.MayPreventViewing && !exportRestrictedRef.ExportAllowed &&
               !exportRestrictedRef.OfferedActions.Contains("include-snapshot", StringComparer.Ordinal) &&
               exportRestrictedRef.OfferedActions.Contains("share-original", StringComparer.Ordinal) &&
               exportRestrictedRef.OfferedActions.Contains("keep-restricted-link", StringComparer.Ordinal),
            "export-restricted source still offered snapshot inclusion");
        var grantsAfterCreate = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfterCreate.Count == grantsBefore.Count &&
               !grantsAfterCreate.Any(grant => grant.ResourcePattern.Contains(refRestricted.IdentityKey, StringComparison.Ordinal) ||
                                               grant.ResourcePattern.Contains(refOmitted.IdentityKey, StringComparison.Ordinal) ||
                                               grant.ResourcePattern.Contains(refSnapshot.IdentityKey, StringComparison.Ordinal) ||
                                               grant.ResourcePattern.Contains(refExportRestricted.IdentityKey, StringComparison.Ordinal)),
            "host share review silently widened or granted source access");

        var shareOriginal = await rt.SharingReferences.SelectActionAsync("verify-share-1",
            "verify-share-ref-restricted", "share-original", owner).ConfigureAwait(false);
        Expect(shareOriginal.State == "owner-access-flow-required" &&
               !shareOriginal.SnapshotPublished &&
               (shareOriginal.Message ?? string.Empty).Contains("does not widen source access", StringComparison.OrdinalIgnoreCase) &&
               shareOriginal.OwnerAccessFlowAction.Contains("access flow", StringComparison.OrdinalIgnoreCase),
            "share-original action did not route through the owner access flow without widening access");
        var keepRestricted = await rt.SharingReferences.SelectActionAsync("verify-share-1",
            "verify-share-ref-omitted", "keep-restricted-link", owner).ConfigureAwait(false);
        Expect(keepRestricted.KeepRestrictedLink && keepRestricted.State == "restricted-link-kept" &&
               (keepRestricted.Message ?? string.Empty).Contains("restricted link", StringComparison.OrdinalIgnoreCase) &&
               (keepRestricted.Message ?? string.Empty).Contains("not widened", StringComparison.OrdinalIgnoreCase),
            "keep-restricted-link action did not record the restricted link without widening access");

        await ExpectV10Async(
            () => rt.SharingReferences.CreateReviewAsync(
                new ShareReviewRequest("verify-share-bad-snapshot", host, audience,
                [
                    new LinkedOriginalInput("bad-snapshot", refExportRestricted, "Bad Snapshot",
                        SnapshotRequested: true, SnapshotContent: "x", ExportAllowed: false)
                ]), owner),
            "sharing.snapshot_export_restricted", "snapshot publication against source export restriction").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.CreateReviewAsync(
                new ShareReviewRequest("verify-share-missing-content", host, audience,
                [
                    new LinkedOriginalInput("missing-snapshot", refRestricted, "Missing Snapshot",
                        SnapshotRequested: true, SnapshotContent: null, ExportAllowed: true)
                ]), owner),
            "sharing.snapshot_content_required", "snapshot inclusion without captured content").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.SelectActionAsync("verify-share-1",
                "verify-share-ref-export-restricted", "include-snapshot", owner),
            "sharing.snapshot_export_restricted", "including snapshot for an export-restricted source").ConfigureAwait(false);

        var published = await rt.SharingReferences.SelectActionAsync("verify-share-1",
            "verify-share-ref-restricted", "include-snapshot", owner).ConfigureAwait(false);
        Expect(published.SnapshotPublished && published.State == "snapshot-published-explicitly" &&
               published.SnapshotContent == "restricted snapshot content" &&
               !published.OfferedActions.Contains("include-snapshot", StringComparer.Ordinal) &&
               published.MayPreventViewing &&
               (published.Message ?? string.Empty).Contains("explicitly published", StringComparison.OrdinalIgnoreCase),
            "include-snapshot did not explicitly publish the captured snapshot");
        var afterSnapshot = await rt.SharingReferences.InspectReviewAsync("verify-share-1", owner).ConfigureAwait(false);
        Expect(afterSnapshot.RestrictedOriginals.Contains("verify-share-ref-restricted", StringComparer.Ordinal) &&
               afterSnapshot.References.Single(item => item.ReferenceId == "verify-share-ref-restricted").SnapshotPublished,
            "snapshot publication was not persisted or dropped the restricted-original listing");

        var preview = await rt.SharingReferences.PreviewExportAsync("verify-share-1", "pdf", owner).ConfigureAwait(false);
        Expect(preview.Format == "pdf" && !preview.SourceAccessWidened &&
               preview.References.Count == 5 &&
               preview.Included.SequenceEqual(
                   ["verify-share-ref-allowed", "verify-share-ref-restricted", "verify-share-ref-snapshot"],
                   StringComparer.Ordinal) &&
               preview.Omitted.SequenceEqual(["verify-share-ref-omitted"], StringComparer.Ordinal) &&
               preview.Placeholders.SequenceEqual(["verify-share-ref-export-restricted"], StringComparer.Ordinal) &&
               preview.References.Single(item => item.ReferenceId == "verify-share-ref-export-restricted") is
                   { Disposition: "placeholder-replaced", PlaceholderText: "Export-restricted placeholder" } &&
               preview.References.Single(item => item.ReferenceId == "verify-share-ref-omitted") is
                   { Disposition: "omitted", PlaceholderText: null } &&
               preview.References.Single(item => item.ReferenceId == "verify-share-ref-restricted") is
                   { Disposition: "included", SnapshotContent: "restricted snapshot content" },
            "export preview did not report included, omitted and permitted-placeholder references with snapshot content");
        var grantsAfter = await rt.Permissions.ListGrantsAsync(memberId, null, owner).ConfigureAwait(false);
        Expect(grantsAfter.Count == grantsBefore.Count &&
               grantsAfter.All(grant => grant.ResourcePattern == refAllowed.IdentityKey ||
                                        !grant.ResourcePattern.Contains("verify-share-", StringComparison.Ordinal)),
            "sharing actions silently widened source access or issued new grants");

        await ExpectV10Async(
            () => rt.SharingReferences.CreateReviewAsync(
                new ShareReviewRequest("verify-share-1", host, audience, []), owner),
            "sharing.exists", "duplicate share review identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.CreateReviewAsync(
                new ShareReviewRequest("verify-share-empty-audience", host, [], []), owner),
            "sharing.audience_required", "share review without host audience").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.CreateReviewAsync(
                new ShareReviewRequest("verify-share-duplicate-ref", host, audience,
                [
                    new LinkedOriginalInput("dup", refAllowed, "One"),
                    new LinkedOriginalInput("dup", refRestricted, "Two")
                ]), owner),
            "sharing.reference_duplicate", "duplicate linked reference identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.SelectActionAsync("verify-share-1", "verify-share-ref-allowed", "delete-source", owner),
            "sharing.action_invalid", "invalid share action").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.SelectActionAsync("verify-share-1", "verify-share-ref-missing", "share-original", owner),
            "sharing.reference_not_found", "unknown linked reference").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-share-stranger", PrincipalKind.User, "Share Stranger", "share-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.InspectReviewAsync("verify-share-1", stranger),
            "sharing.permission_denied", "foreign share review inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.SelectActionAsync("verify-share-1", "verify-share-ref-allowed", "share-original", stranger),
            "sharing.permission_denied", "foreign share action").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.PreviewExportAsync("verify-share-1", "pdf", stranger),
            "sharing.permission_denied", "foreign export preview").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.SharingReferences.InspectReviewAsync("verify-share-missing", owner),
            "sharing.not_found", "unknown share review").ConfigureAwait(false);

        return "share review lists host audience and separately lists restricted linked originals; it offers each owner's access flow, allowed snapshot inclusion and restricted link where appropriate; host sharing never silently widens source access or issues grants; export preview reports included, omitted and permitted-placeholder references; snapshot inclusion is explicit publication that follows source export restrictions";
    }

    private async Task<string> AnchoredCommentsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var host = new ResourceRef("verify-comment-host", ownerId, "document");
        var hostRecord = await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(host, "Commented Document", "document", "1.0.0", "document",
                Classification.Private, "document body content with selected paragraph", null, null),
            owner).ConfigureAwait(false);
        var hostRevision = hostRecord.Ref.Revision ?? "1";
        var selected = "selected paragraph";

        var composer = await rt.Comments.OpenAddCommentAsync(
            new CommentComposerRequest("verify-comment-composer-1", host, "verify-comment-anchor-1", selected),
            owner).ConfigureAwait(false);
        Expect(composer.ComposerId == "verify-comment-composer-1" &&
               composer.PrincipalId == ownerId && composer.Host.IdentityKey == host.IdentityKey &&
               composer.HostRevision == hostRevision && composer.Anchor == "verify-comment-anchor-1" &&
               composer.SelectedContent == selected && composer.QuotedContent == selected &&
               composer.PanelLocation == "right" &&
               composer.EntryPoints.SequenceEqual(["selection-context-menu", "Document tools"], StringComparer.Ordinal) &&
               composer.InputLabel == "Add comment" && composer.State == "open" &&
               composer.ThreadId is null && composer.CommentId is null && !composer.DocumentChanged,
            "add-comment composer did not open in the right panel with quoted selection and both entry points");

        _ = await rt.Comments.OpenAddCommentAsync(
            new CommentComposerRequest("verify-comment-composer-cancel", host, "verify-comment-anchor-cancel",
                "cancelled selection"), owner).ConfigureAwait(false);
        var cancelled = await rt.Comments.CancelAsync("verify-comment-composer-cancel", owner).ConfigureAwait(false);
        Expect(cancelled.State == "cancelled" && cancelled.ThreadId is null && cancelled.CommentId is null &&
               !cancelled.DocumentChanged,
            "Cancel did not leave the document unchanged without creating a thread");

        var thread = await rt.Comments.PostAsync("verify-comment-composer-1",
            new CommentPostRequest("Please review @Alex",
                [new CommentMentionInput("@Alex", "user:alex-selected", "Alex")]), owner).ConfigureAwait(false);
        Expect(!string.IsNullOrWhiteSpace(thread.CommentId) && !string.IsNullOrWhiteSpace(thread.ThreadId) &&
               thread.PrincipalId == ownerId && thread.Host.IdentityKey == host.IdentityKey &&
               thread.Anchor == "verify-comment-anchor-1" && thread.SelectedContent == selected &&
               thread.State == "open" && thread.AnchorAvailable &&
               thread.AnchorStatus == "Original location available" &&
               thread.CaptureExcerptPermitted && thread.CapturedExcerpt == selected &&
               thread.PanelLocation == "right" && thread.QuotedContent == selected &&
               thread.Entries.Count == 1 && thread.Entries[0].CommentId == thread.CommentId &&
               thread.Entries[0].AuthorPrincipalId == ownerId && thread.Entries[0].Body == "Please review @Alex" &&
               thread.Entries[0].ParentCommentId is null && thread.Entries[0].State == "open" &&
               thread.Entries[0].Mentions.Single() is
               {
                   Token: "@Alex",
                   PrincipalId: "user:alex-selected",
                   DisplayName: "Alex",
                   ResolutionSource: "selected-person"
               } &&
               !V10Json.Serialize(thread.Entries[0].Mentions).Contains("user:alex-other", StringComparison.Ordinal),
            "Post did not save the comment, retain its anchor or resolve the selected mention person");
        var hostAfterPost = await rt.Resources.ResolveAsync(host, owner).ConfigureAwait(false);
        Expect(hostAfterPost.Resource?.Content == "document body content with selected paragraph" &&
               hostAfterPost.Resource.Ref.Revision == hostRevision,
            "posting a comment changed the document content or revision");

        await ExpectV10Async(
            () => rt.Comments.OpenAddCommentAsync(
                new CommentComposerRequest("verify-comment-composer-1", host, "x", selected), owner),
            "comments.composer_exists", "duplicate comment composer identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.PostAsync("verify-comment-composer-cancel", new CommentPostRequest("late"), owner),
            "comments.composer_not_open", "post after composer cancelled").ConfigureAwait(false);
        _ = await rt.Comments.OpenAddCommentAsync(
            new CommentComposerRequest("verify-comment-composer-mention", host, "verify-comment-anchor-mention",
                selected), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.PostAsync("verify-comment-composer-mention",
                new CommentPostRequest("Please review @Alex",
                    [new CommentMentionInput("@Alex", "", "Alex")]), owner),
            "comments.mention_selection_required", "mention without selected person").ConfigureAwait(false);

        var replied = await rt.Comments.ReplyAsync(thread.CommentId,
            new CommentReplyRequest("Agreed @Sam",
                [new CommentMentionInput("@Sam", "user:sam-selected", "Sam")]), owner).ConfigureAwait(false);
        var replyEntry = replied.Entries.Single(entry => entry.ParentCommentId == thread.CommentId);
        Expect(replied.Entries.Count == 2 && replied.State == "open" &&
               replyEntry.AuthorPrincipalId == ownerId && replyEntry.Body == "Agreed @Sam" &&
               replyEntry.State == "open" &&
               replyEntry.Mentions.Single() is
               {
                   Token: "@Sam",
                   PrincipalId: "user:sam-selected",
                   DisplayName: "Sam",
                   ResolutionSource: "selected-person"
               } &&
               replied.Anchor == "verify-comment-anchor-1",
            "Reply did not add an explicit thread entry with its selected mention or retain the anchor");

        var resolved = await rt.Comments.ResolveAsync(thread.CommentId, owner).ConfigureAwait(false);
        Expect(resolved.State == "resolved" && resolved.Entries.Count == 2,
            "Resolve did not explicitly resolve the thread");
        await ExpectV10Async(
            () => rt.Comments.ResolveAsync(thread.CommentId, owner),
            "comments.already_resolved", "resolving an already resolved thread").ConfigureAwait(false);
        var reopened = await rt.Comments.ReopenAsync(thread.CommentId, owner).ConfigureAwait(false);
        Expect(reopened.State == "reopened" && reopened.Entries.Count == 2 &&
               reopened.Entries.Single(entry => entry.CommentId == thread.CommentId).Body == "Please review @Alex",
            "Reopen did not explicitly reopen the thread while retaining its entries");
        await ExpectV10Async(
            () => rt.Comments.ReopenAsync(thread.CommentId, owner),
            "comments.not_resolved", "reopening a thread that is not resolved").ConfigureAwait(false);
        var inspected = await rt.Comments.InspectThreadAsync(thread.CommentId, owner).ConfigureAwait(false);
        Expect(inspected.State == "reopened" && inspected.Entries.Count == 2 &&
               inspected.Entries.Single(entry => entry.CommentId == thread.CommentId).State == "open",
            "thread state was not persisted after explicit actions");

        var anchorRemoved = await rt.Comments.RemoveAnchorAsync(thread.CommentId, owner).ConfigureAwait(false);
        Expect(!anchorRemoved.AnchorAvailable &&
               anchorRemoved.AnchorStatus == "Original location unavailable" &&
               anchorRemoved.CapturedExcerpt == selected &&
               anchorRemoved.SelectedContent == selected &&
               anchorRemoved.QuotedContent == selected && anchorRemoved.Entries.Count == 2,
            "removed anchor target did not show Original location unavailable with the permitted captured excerpt");

        _ = await rt.Comments.OpenAddCommentAsync(
            new CommentComposerRequest("verify-comment-composer-no-excerpt", host, "verify-comment-anchor-no-excerpt",
                "private selection", CaptureExcerptPermitted: false), owner).ConfigureAwait(false);
        var noExcerptThread = await rt.Comments.PostAsync("verify-comment-composer-no-excerpt",
            new CommentPostRequest("No excerpt permission"), owner).ConfigureAwait(false);
        var noExcerptAnchor = await rt.Comments.RemoveAnchorAsync(noExcerptThread.CommentId, owner).ConfigureAwait(false);
        Expect(!noExcerptAnchor.AnchorAvailable &&
               noExcerptAnchor.AnchorStatus == "Original location unavailable" &&
               noExcerptAnchor.CapturedExcerpt is null && noExcerptAnchor.QuotedContent is null &&
               !noExcerptAnchor.CaptureExcerptPermitted,
            "removed anchor exposed a captured excerpt without permission");

        var member = await rt.RegisterAndAuthenticateAsync("user:verify-comment-member", PrincipalKind.User, "Comment Member", "comment-member-pass").ConfigureAwait(false);
        var memberId = member.Principal.PrincipalId;
        await ExpectV10Async(
            () => rt.Comments.DeleteAsync(thread.CommentId, thread.CommentId, member),
            "comments.delete_denied", "comment deletion without the comment's own permission").ConfigureAwait(false);
        var afterDeniedDelete = await rt.Comments.InspectThreadAsync(thread.CommentId, owner).ConfigureAwait(false);
        Expect(afterDeniedDelete.Entries.Single(entry => entry.CommentId == thread.CommentId).State == "open" &&
               afterDeniedDelete.SelectedContent == selected,
            "denied comment deletion altered the comment or selected content");
        var deleteTarget = new ResourceRef(thread.CommentId, host.Owner, "comment");
        _ = await rt.Permissions.IssueGrantAsync(
            new GrantInput(memberId, "comment.delete", deleteTarget.IdentityKey, ["delete"]), owner).ConfigureAwait(false);
        var deleted = await rt.Comments.DeleteAsync(thread.CommentId, thread.CommentId, member).ConfigureAwait(false);
        Expect(deleted.Deleted && deleted.EntryId == thread.CommentId &&
               deleted.PermissionRequired == "comment.delete" &&
               deleted.SelectedContentPreserved &&
               deleted.SelectedContent == selected &&
               deleted.HostContent == "document body content with selected paragraph" &&
               deleted.HostRevision == hostRevision &&
               deleted.Thread.Entries.Single(entry => entry.CommentId == thread.CommentId).State == "deleted" &&
               deleted.Thread.Entries.Count == 2 &&
               deleted.Thread.SelectedContent == selected &&
               (deleted.Message ?? string.Empty).Contains("selected content", StringComparison.OrdinalIgnoreCase),
            "deleting a comment with its own permission removed the selected content or changed the document: " +
            V10Json.Serialize(deleted));
        await ExpectV10Async(
            () => rt.Comments.DeleteAsync(thread.CommentId, thread.CommentId, owner),
            "comments.already_deleted", "deleting an already deleted comment").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.DeleteAsync(thread.CommentId, "verify-comment-missing-entry", owner),
            "comments.entry_not_found", "deleting a missing comment entry").ConfigureAwait(false);

        var hostAfterAll = await rt.Resources.ResolveAsync(host, owner).ConfigureAwait(false);
        Expect(hostAfterAll.Resource?.Content == "document body content with selected paragraph" &&
               hostAfterAll.Resource.Ref.Revision == hostRevision,
            "comments workflow modified or deleted the host document content");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-comment-stranger", PrincipalKind.User, "Comment Stranger", "comment-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.InspectThreadAsync(thread.CommentId, stranger),
            "comments.permission_denied", "foreign comment thread inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.ReplyAsync(thread.CommentId, new CommentReplyRequest("foreign reply"), stranger),
            "comments.permission_denied", "foreign comment reply").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.ResolveAsync(thread.CommentId, stranger),
            "comments.permission_denied", "foreign comment resolve").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.ReopenAsync(thread.CommentId, stranger),
            "comments.permission_denied", "foreign comment reopen").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.RemoveAnchorAsync(thread.CommentId, stranger),
            "comments.permission_denied", "foreign comment remove anchor").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.DeleteAsync(thread.CommentId, thread.CommentId, stranger),
            "comments.delete_denied", "foreign comment delete").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.InspectThreadAsync("verify-comment-missing-thread", owner),
            "comments.thread_not_found", "unknown comment thread").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.Comments.PostAsync("verify-comment-missing-composer", new CommentPostRequest("x"), owner),
            "comments.composer_not_found", "unknown comment composer").ConfigureAwait(false);

        return "Add comment opens from the selection context menu and Document tools in the right panel with the selected content quoted above the input; Post saves comment/anchor/mentions and Cancel leaves the document unchanged; Reply/Resolve/Reopen are explicit thread actions; a removed anchor shows Original location unavailable with only the permitted captured excerpt; deleting a comment requires the comment's own permission and leaves selected content and the document intact; mentions resolve the explicitly selected person rather than an arbitrary matching name";
    }

    private async Task<string> UncertainEffectRetriesAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var target = new ResourceRef("verify-eff-target", ownerId, "document");
        UncertainEffectEventRequest Event(string suffix, string revision = "1", string scope = "scope:main",
            string expected = "effect:send") => new("verify-eff-" + suffix, "verify-eff-task", "mail.send", target,
            revision, "receipt-e1-" + suffix, expected, "uncertain effect " + suffix, scope);

        var e1 = await rt.UncertainEffects.RaiseAsync(Event("e1"), owner).ConfigureAwait(false);
        var expectedRows = new[] { "Event", "Submitted receipt", "Expected target", "Current effect" };
        Expect(e1.State == "uncertain" && e1.Unresolved && !e1.ConfirmedResult &&
               !e1.NewAttemptCreated && !e1.DuplicateSubmissionCreated &&
               e1.CalloutVisible && e1.CalloutPlacement == "beneath-evidence-actions" &&
               e1.HighlightedEdge && !e1.DrawerOpen &&
               e1.CalloutExplanation.Contains("No new attempt", StringComparison.OrdinalIgnoreCase) &&
               e1.CalloutExplanation.Contains("reconcile", StringComparison.OrdinalIgnoreCase) &&
               e1.CalloutActionLabel == "Reconcile result" &&
               e1.CalloutActionIcon == "magnifying-glass-check" &&
               e1.CalloutActionKind == "reconcile-before-retry" &&
               e1.Attempts.Count == 1 && e1.Attempts[0].AttemptNumber == 1 &&
               e1.Attempts[0].State == "uncertain" &&
               e1.Attempts[0].SubmittedReceipt == "receipt-e1-e1" &&
               e1.PropertyRows.Select(row => row.Label).SequenceEqual(expectedRows, StringComparer.Ordinal) &&
               e1.PropertyRows[0].Value == "verify-eff-e1" &&
               e1.PropertyRows[1].Value == "receipt-e1-e1" &&
               e1.PropertyRows[2].Value == target.ResourceId + "@1" &&
               e1.PropertyRows[3].Value == "uncertain effect e1" &&
               !e1.RetryAsNewAttemptVisible && e1.RetryExplanation is null &&
               e1.FailedRecordRetained is false &&
               (e1.Message ?? string.Empty).Contains("no new attempt", StringComparison.OrdinalIgnoreCase),
            "uncertain effect did not show the Reconcile before retry callout with highlighted edge and no new attempt");

        await ExpectV10Async(
            () => rt.UncertainEffects.RaiseAsync(Event("e1"), owner),
            "effect.event_exists", "duplicate uncertain-effect event identity").ConfigureAwait(false);

        var drawer = await rt.UncertainEffects.OpenReconcileDrawerAsync("verify-eff-e1", owner).ConfigureAwait(false);
        Expect(drawer.DrawerOpen && drawer.DrawerTitle == "Reconcile uncertain effect" &&
               drawer.PropertyRows.Select(row => row.Label).SequenceEqual(expectedRows, StringComparer.Ordinal) &&
               drawer.PropertyRows[1].Value == "receipt-e1-e1" &&
               drawer.PropertyRows[2].Value == target.ResourceId + "@1" &&
               drawer.PropertyRows[3].Value == "uncertain effect e1" &&
               drawer.CheckResultActionVisible && drawer.CloseWithoutRetryVisible &&
               drawer.CheckResultIcon == drawer.CalloutActionIcon &&
               drawer.CheckResultIcon == "magnifying-glass-check" &&
               drawer.Attempts.Count == 1 && !drawer.NewAttemptCreated,
            "Reconcile uncertain effect drawer did not show property rows above Check result/Close without retry with the same icon");

        var closedNoRetry = await rt.UncertainEffects.CloseWithoutRetryAsync("verify-eff-e1", owner).ConfigureAwait(false);
        Expect(!closedNoRetry.DrawerOpen && closedNoRetry.State == "uncertain" &&
               closedNoRetry.Unresolved && !closedNoRetry.NewAttemptCreated &&
               !closedNoRetry.DuplicateSubmissionCreated &&
               closedNoRetry.Attempts.Count == 1 &&
               (closedNoRetry.Message ?? string.Empty).Contains("Closed without retry", StringComparison.OrdinalIgnoreCase) &&
               (closedNoRetry.Message ?? string.Empty).Contains("no new attempt", StringComparison.OrdinalIgnoreCase),
            "Close without retry created an attempt or changed the pending decision");

        await ExpectV10Async(
            () => rt.UncertainEffects.CheckResultAsync("verify-eff-e1",
                new EffectObservationRequest("maybe"), owner),
            "effect.observation_invalid", "invalid effect observation").ConfigureAwait(false);
        var unknown = await rt.UncertainEffects.CheckResultAsync("verify-eff-e1",
            new EffectObservationRequest("unknown", "no receipt found yet"), owner).ConfigureAwait(false);
        Expect(unknown.State == "unresolved" && unknown.Unresolved && !unknown.ConfirmedResult &&
               !unknown.NewAttemptCreated && !unknown.DuplicateSubmissionCreated &&
               unknown.CurrentEffect == "unknown" && unknown.Attempts.Count == 1 &&
               unknown.Attempts[0].State == "unresolved" &&
               unknown.Attempts[0].Result == "no receipt found yet" &&
               !unknown.RetryAsNewAttemptVisible &&
               (unknown.CalloutExplanation ?? string.Empty).Contains("Unknown observations leave", StringComparison.OrdinalIgnoreCase) &&
               (unknown.Message ?? string.Empty).Contains("unresolved", StringComparison.OrdinalIgnoreCase),
            "unknown observation did not leave the operation unresolved without a new attempt");
        await ExpectV10Async(
            () => rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e1",
                new EffectRetryAttemptRequest("verify-eff-e1-early", "scope:main", "1", []), owner),
            "effect.retry_not_eligible", "retry while the effect is still unresolved").ConfigureAwait(false);

        var absent = await rt.UncertainEffects.CheckResultAsync("verify-eff-e1",
            new EffectObservationRequest("absence-verified", "owner confirms no send occurred"), owner).ConfigureAwait(false);
        Expect(absent.State == "failed" && !absent.ConfirmedResult && !absent.Unresolved &&
               absent.CurrentEffect == "effect absent" && !absent.NewAttemptCreated &&
               !absent.DuplicateSubmissionCreated && absent.RetryAsNewAttemptVisible &&
               absent.FailedRecordRetained && absent.Attempts.Count == 1 &&
               absent.Attempts[0].State == "failed" &&
               absent.Attempts[0].Result == "owner confirms no send occurred" &&
               (absent.RetryExplanation ?? string.Empty).Contains("failed record is retained", StringComparison.OrdinalIgnoreCase) &&
               (absent.RetryExplanation ?? string.Empty).Contains("new attributable attempt", StringComparison.OrdinalIgnoreCase) &&
               absent.RetryActionIcon == "circular-arrow" &&
               (absent.Message ?? string.Empty).Contains("eligible for another attributable attempt", StringComparison.OrdinalIgnoreCase),
            "verified absence did not make the failed operation eligible for a new attributable attempt with failed record retained");

        var retried = await rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e1",
            new EffectRetryAttemptRequest("verify-eff-e1-a2", "scope:main", "1", ["effect:other"]), owner).ConfigureAwait(false);
        Expect(retried.Outcome == "retry-created" && retried.NewAttemptCreated &&
               !retried.ConfirmedResult && !retried.DuplicateSubmissionCreated &&
               !retried.RequiresOwnReview && !retried.InheritsObsoleteApproval &&
               retried.Review is not null &&
               retried.Review.ReviewId == "retry-review-verify-eff-e1-a2" &&
               retried.Review.Approved && !retried.Review.InheritedFromObsoleteApproval &&
               retried.Review.PreviousApprovalRef is null && retried.Review.State == "approved" &&
               retried.Review.TargetRevision == "1" && retried.Review.ScopeKey == "scope:main" &&
               retried.Review.CompletedEffects.SequenceEqual(["effect:other"], StringComparer.Ordinal) &&
               retried.Event.State == "retry-pending" && retried.Event.NewAttemptCreated &&
               !retried.Event.RetryAsNewAttemptVisible && retried.Event.FailedRecordRetained &&
               retried.Event.Attempts.Count == 2 &&
               retried.Event.Attempts[0].AttemptId == "attempt-1-verify-eff-e1" &&
               retried.Event.Attempts[0].AttemptNumber == 1 &&
               retried.Event.Attempts[0].State == "failed" &&
               retried.Event.Attempts[1].AttemptId == "verify-eff-e1-a2" &&
               retried.Event.Attempts[1].AttemptNumber == 2 &&
               retried.Event.Attempts[1].State == "pending" &&
               retried.Event.ActiveReview?.ReviewId == "retry-review-verify-eff-e1-a2" &&
               (retried.Message ?? string.Empty).Contains("earlier attempts are retained", StringComparison.OrdinalIgnoreCase),
            "Retry as new attempt did not create an attributable attempt after rechecking scope/revision/effects while retaining history");

        var retryFailedAgain = await rt.UncertainEffects.CheckResultAsync("verify-eff-e1",
            new EffectObservationRequest("absence-verified", "new attempt was not sent"), owner).ConfigureAwait(false);
        Expect(retryFailedAgain.State == "failed" && retryFailedAgain.Attempts.Count == 2 &&
               retryFailedAgain.Attempts[1].State == "failed" &&
               retryFailedAgain.ActiveReview?.ReviewId == "retry-review-verify-eff-e1-a2" &&
               retryFailedAgain.ActiveReview.Approved && retryFailedAgain.RetryAsNewAttemptVisible &&
               retryFailedAgain.FailedRecordRetained &&
               retryFailedAgain.Attempts[0].State == "failed",
            "second failed absence did not preserve attempt history and obsolete approval state");
        var changedRevision = await rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e1",
            new EffectRetryAttemptRequest("verify-eff-e1-a3", "scope:main", "2", []), owner).ConfigureAwait(false);
        Expect(changedRevision.Outcome == "review-required" && !changedRevision.NewAttemptCreated &&
               !changedRevision.ConfirmedResult && !changedRevision.DuplicateSubmissionCreated &&
               changedRevision.RequiresOwnReview && !changedRevision.InheritsObsoleteApproval &&
               changedRevision.Review is not null &&
               changedRevision.Review.ReviewId == "retry-review-verify-eff-e1-a3" &&
               changedRevision.Review.ReviewId != "retry-review-verify-eff-e1-a2" &&
               !changedRevision.Review.Approved && !changedRevision.Review.InheritedFromObsoleteApproval &&
               changedRevision.Review.PreviousApprovalRef == "retry-review-verify-eff-e1-a2" &&
               changedRevision.Review.State == "pending-review" &&
               changedRevision.Review.TargetRevision == "2" &&
               changedRevision.Review.Reason.Contains("target revision differs", StringComparison.OrdinalIgnoreCase) &&
               changedRevision.Event.State == "review-required" &&
               !changedRevision.Event.NewAttemptCreated &&
               changedRevision.Event.Attempts.Count == 2 &&
               changedRevision.Event.Attempts[0].AttemptId == "attempt-1-verify-eff-e1" &&
               changedRevision.Event.Attempts[1].AttemptId == "verify-eff-e1-a2" &&
               changedRevision.Event.ActiveReview?.ReviewId == "retry-review-verify-eff-e1-a3" &&
               changedRevision.Event.ActiveReview.PreviousApprovalRef == "retry-review-verify-eff-e1-a2" &&
               (changedRevision.Message ?? string.Empty).Contains("does not inherit", StringComparison.OrdinalIgnoreCase),
            "changed target revision inherited obsolete approval or erased earlier attempts");

        var e4 = await rt.UncertainEffects.RaiseAsync(Event("e4", "1", "scope:original"), owner).ConfigureAwait(false);
        _ = await rt.UncertainEffects.CheckResultAsync("verify-eff-e4",
            new EffectObservationRequest("absence-verified"), owner).ConfigureAwait(false);
        var changedScope = await rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e4",
            new EffectRetryAttemptRequest("verify-eff-e4-a2", "scope:changed", "1", []), owner).ConfigureAwait(false);
        Expect(changedScope.Outcome == "review-required" && !changedScope.NewAttemptCreated &&
               changedScope.RequiresOwnReview && !changedScope.InheritsObsoleteApproval &&
               changedScope.Review is not null && !changedScope.Review.Approved &&
               changedScope.Review.State == "pending-review" &&
               changedScope.Review.ScopeKey == "scope:changed" &&
               changedScope.Review.Reason.Contains("scope differs", StringComparison.OrdinalIgnoreCase) &&
               changedScope.Event.State == "review-required" &&
               changedScope.Event.Attempts.Count == 1 &&
               changedScope.Event.Attempts[0].AttemptId == "attempt-1-verify-eff-e4",
            "changed scope did not produce its own applicable retry review");

        var e3 = await rt.UncertainEffects.RaiseAsync(Event("e3", "1", "scope:main", "effect:e3"), owner).ConfigureAwait(false);
        _ = await rt.UncertainEffects.CheckResultAsync("verify-eff-e3",
            new EffectObservationRequest("absence-verified"), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e3",
                new EffectRetryAttemptRequest("attempt-1-verify-eff-e3", "scope:main", "1", []), owner),
            "effect.attempt_exists", "retry reusing an existing attempt identity").ConfigureAwait(false);
        var completedExists = await rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e3",
            new EffectRetryAttemptRequest("verify-eff-e3-a2", "scope:main", "1", ["effect:e3"]), owner).ConfigureAwait(false);
        Expect(completedExists.Outcome == "confirmed-existing-effect" &&
               !completedExists.NewAttemptCreated && completedExists.ConfirmedResult &&
               !completedExists.DuplicateSubmissionCreated && !completedExists.RequiresOwnReview &&
               !completedExists.InheritsObsoleteApproval &&
               completedExists.RetriedCompletedEffects.SequenceEqual(["effect:e3"], StringComparer.Ordinal) &&
               completedExists.Event.State == "confirmed" && completedExists.Event.ConfirmedResult &&
               !completedExists.Event.Unresolved && !completedExists.Event.NewAttemptCreated &&
               !completedExists.Event.DuplicateSubmissionCreated &&
               completedExists.Event.CurrentEffect == "completed effect already exists" &&
               completedExists.Event.Attempts.Count == 1 &&
               completedExists.Event.Attempts[0].AttemptId == "attempt-1-verify-eff-e3" &&
               (completedExists.Message ?? string.Empty).Contains("no new attempt was created", StringComparison.OrdinalIgnoreCase),
            "completed effect recheck did not confirm without duplicate submission or created a new attempt");

        var e5 = await rt.UncertainEffects.RaiseAsync(Event("e5"), owner).ConfigureAwait(false);
        _ = await rt.UncertainEffects.OpenReconcileDrawerAsync("verify-eff-e5", owner).ConfigureAwait(false);
        var confirmed = await rt.UncertainEffects.CheckResultAsync("verify-eff-e5",
            new EffectObservationRequest("existing-effect-verified", "owner receipt confirms the send"), owner).ConfigureAwait(false);
        Expect(confirmed.State == "confirmed" && confirmed.ConfirmedResult && !confirmed.Unresolved &&
               confirmed.CurrentEffect == "confirmed existing effect" &&
               !confirmed.NewAttemptCreated && !confirmed.DuplicateSubmissionCreated &&
               !confirmed.DrawerOpen && !confirmed.RetryAsNewAttemptVisible &&
               confirmed.Attempts.Count == 1 && confirmed.Attempts[0].State == "confirmed" &&
               confirmed.Attempts[0].Result == "owner receipt confirms the send" &&
               (confirmed.Message ?? string.Empty).Contains("without duplicate submission", StringComparison.OrdinalIgnoreCase) &&
               (confirmed.CalloutExplanation ?? string.Empty).Contains("confirmed without duplicate submission", StringComparison.OrdinalIgnoreCase),
            "verified existing effect did not become a confirmed result without duplicate submission");
        await ExpectV10Async(
            () => rt.UncertainEffects.CheckResultAsync("verify-eff-e5",
                new EffectObservationRequest("unknown"), owner),
            "effect.already_confirmed", "observing an already confirmed effect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e5",
                new EffectRetryAttemptRequest("verify-eff-e5-a2", "scope:main", "1", []), owner),
            "effect.retry_not_eligible", "retry on a confirmed effect").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-eff-stranger", PrincipalKind.User, "Effect Stranger", "eff-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.InspectAsync("verify-eff-e1", stranger),
            "effect.permission_denied", "foreign uncertain effect inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.OpenReconcileDrawerAsync("verify-eff-e1", stranger),
            "effect.permission_denied", "foreign reconcile drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.CloseWithoutRetryAsync("verify-eff-e1", stranger),
            "effect.permission_denied", "foreign close without retry").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.CheckResultAsync("verify-eff-e1",
                new EffectObservationRequest("unknown"), stranger),
            "effect.permission_denied", "foreign effect check").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.RetryAsNewAttemptAsync("verify-eff-e1",
                new EffectRetryAttemptRequest("verify-eff-stranger-a2", "scope:main", "1", []), stranger),
            "effect.permission_denied", "foreign effect retry").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.UncertainEffects.InspectAsync("verify-eff-missing", owner),
            "effect.not_found", "unknown uncertain-effect event").ConfigureAwait(false);

        return "uncertain effects show a Reconcile before retry callout beneath evidence actions with highlighted edge and no new attempt; the drawer exposes Event/Submitted receipt/Expected target/Current effect rows above Check result and Close without retry; unknown observations stay unresolved; verified existing effects confirm without duplicate submission; verified absence makes failed work eligible for a new attributable attempt after scope/revision/completed-effect checks while preserving all earlier attempts; changed revision/scope produces a fresh review without inheriting obsolete approval";
    }

    private async Task<string> PlanContinueWorkAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var taskId = "verify-plan-task";
        var plan = await rt.PlanContinuation.CreateAsync(
            new PlanRequest(taskId, "Goal",
            [
                new PlanStepInput("verify-plan-s1", 1, "Gather sources", "completed", []),
                new PlanStepInput("verify-plan-s2", 2, "Confirm database", "waiting", [],
                    WaitingReason: "question", QuestionId: "verify-plan-q1"),
                new PlanStepInput("verify-plan-s3", 3, "Approve release", "waiting", [],
                    WaitingReason: "approval", ApprovalId: "verify-plan-approval-1"),
                new PlanStepInput("verify-plan-s4", 4, "Update independent docs", "pending", []),
                new PlanStepInput("verify-plan-s5", 5, "Publish result", "pending", ["verify-plan-s2"]),
                new PlanStepInput("verify-plan-s6", 6, "Fetch remote asset", "waiting", [],
                    WaitingReason: "unavailable-resource", ResourceId: "verify-plan-resource-1")
            ]), owner).ConfigureAwait(false);
        Expect(plan.Rows.Count == 6 && plan.Rows.Select(row => row.Order).SequenceEqual([1, 2, 3, 4, 5, 6]) &&
               plan.Rows[0] is { StepId: "verify-plan-s1", Title: "Gather sources", StateBadge: "completed", ActionAvailable: false } &&
               plan.Rows[0].WaitingReason is null &&
               plan.Rows[1] is { StepId: "verify-plan-s2", StateBadge: "waiting", WaitingReason: "question", WaitingOn: "verify-plan-q1", ActionAvailable: false } &&
               plan.Rows[2] is { StepId: "verify-plan-s3", StateBadge: "waiting", WaitingReason: "approval", WaitingOn: "verify-plan-approval-1", ActionAvailable: false } &&
               plan.Rows[3] is { StepId: "verify-plan-s4", StateBadge: "available", WaitingReason: null, ActionAvailable: true } &&
               plan.Rows[4] is { StepId: "verify-plan-s5", StateBadge: "waiting", WaitingReason: "dependency", WaitingOn: "verify-plan-s2", ActionAvailable: false } &&
               plan.Rows[4].Dependencies.SequenceEqual(["verify-plan-s2"], StringComparer.Ordinal) &&
               plan.Rows[5] is { StepId: "verify-plan-s6", StateBadge: "waiting", WaitingReason: "unavailable-resource", WaitingOn: "verify-plan-resource-1", ActionAvailable: false } &&
               plan.CompletedSteps.SequenceEqual(["verify-plan-s1"], StringComparer.Ordinal) &&
               plan.WaitingReasons.Contains("question", StringComparer.Ordinal) &&
               plan.WaitingReasons.Contains("approval", StringComparer.Ordinal) &&
               plan.WaitingReasons.Contains("dependency", StringComparer.Ordinal) &&
               plan.WaitingReasons.Contains("unavailable-resource", StringComparer.Ordinal) &&
               !plan.AllWaiting && plan.HeaderState == "active" && plan.HeaderReason is null,
            "Plan rows did not show order/title/badge/dependencies, retain waiting reasons or keep independent available work actionable");

        var completedIndependent = await rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s4", owner).ConfigureAwait(false);
        Expect(completedIndependent.UpdatedStepIds.SequenceEqual(["verify-plan-s4"], StringComparer.Ordinal) &&
               completedIndependent.CompletedStepIdsPreserved.SequenceEqual(["verify-plan-s1"], StringComparer.Ordinal) &&
               !completedIndependent.ReplayedCompletedSteps &&
               completedIndependent.Plan.Rows.Single(row => row.StepId == "verify-plan-s4").StateBadge == "completed" &&
               completedIndependent.Plan.Rows.Single(row => row.StepId == "verify-plan-s2").StateBadge == "waiting" &&
               completedIndependent.Plan.AllWaiting &&
               completedIndependent.Plan.HeaderState == "waiting" &&
               (completedIndependent.Plan.HeaderReason ?? string.Empty).Contains("question", StringComparison.Ordinal) &&
               (completedIndependent.Plan.HeaderReason ?? string.Empty).Contains("approval", StringComparison.Ordinal) &&
               (completedIndependent.Plan.HeaderReason ?? string.Empty).Contains("dependency", StringComparison.Ordinal) &&
               (completedIndependent.Plan.HeaderReason ?? string.Empty).Contains("unavailable-resource", StringComparison.Ordinal),
            "independent completion did not update its row or make the all-waiting header show actual reasons");
        await ExpectV10Async(
            () => rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s4", owner),
            "plan.step_completed", "completing an already completed step").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s2", owner),
            "plan.step_not_available", "completing a waiting step").ConfigureAwait(false);

        var answered = await rt.PlanContinuation.ResolveQuestionAsync(taskId, "verify-plan-q1", owner).ConfigureAwait(false);
        Expect(answered.UpdatedStepIds.SequenceEqual(["verify-plan-s2"], StringComparer.Ordinal) &&
               answered.CompletedStepIdsPreserved.SequenceEqual(["verify-plan-s1", "verify-plan-s4"], StringComparer.Ordinal) &&
               !answered.ReplayedCompletedSteps &&
               answered.Plan.Rows.Single(row => row.StepId == "verify-plan-s2") is
                   { StateBadge: "available", WaitingReason: null, ActionAvailable: true } &&
               answered.Plan.Rows.Single(row => row.StepId == "verify-plan-s1").StateBadge == "completed" &&
               answered.Plan.Rows.Single(row => row.StepId == "verify-plan-s4").StateBadge == "completed" &&
               answered.Plan.Rows.Single(row => row.StepId == "verify-plan-s5").StateBadge == "waiting" &&
               answered.Plan.Rows.Single(row => row.StepId == "verify-plan-s5").WaitingOn == "verify-plan-s2" &&
               !answered.Plan.AllWaiting && answered.Plan.HeaderState == "active" &&
               answered.Message.Contains("without replaying completed steps", StringComparison.OrdinalIgnoreCase),
            "question answer did not update corresponding future work without replaying completed steps");
        await ExpectV10Async(
            () => rt.PlanContinuation.ResolveQuestionAsync(taskId, "verify-plan-q1", owner),
            "plan.question_not_waiting", "answering a question with no waiting work").ConfigureAwait(false);

        var completedQuestionStep = await rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s2", owner).ConfigureAwait(false);
        Expect(completedQuestionStep.Plan.Rows.Single(row => row.StepId == "verify-plan-s5") is
                   { StateBadge: "available", WaitingReason: null, ActionAvailable: true } &&
               completedQuestionStep.Plan.Rows.Single(row => row.StepId == "verify-plan-s3").StateBadge == "waiting" &&
               completedQuestionStep.Plan.Rows.Single(row => row.StepId == "verify-plan-s6").StateBadge == "waiting",
            "completing the answered step did not release its dependency while retaining other waiting reasons");
        var completedDependency = await rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s5", owner).ConfigureAwait(false);
        Expect(completedDependency.Plan.AllWaiting &&
               completedDependency.Plan.HeaderState == "waiting" &&
               (completedDependency.Plan.HeaderReason ?? string.Empty).Contains("approval", StringComparison.Ordinal) &&
               (completedDependency.Plan.HeaderReason ?? string.Empty).Contains("unavailable-resource", StringComparison.Ordinal) &&
               !completedDependency.Plan.HeaderReason!.Contains("question", StringComparison.Ordinal),
            "all-waiting task header did not show the remaining actual reasons only");
        var completedStepsBeforeBlock = completedDependency.Plan.CompletedSteps.ToArray();
        Expect(completedStepsBeforeBlock.SequenceEqual(
                   ["verify-plan-s1", "verify-plan-s2", "verify-plan-s4", "verify-plan-s5"], StringComparer.Ordinal),
            "completed step list was not preserved across updates");

        var endRequest = await rt.PlanContinuation.RequestBlockedEndAsync(taskId,
            "Waiting on approval and remote resource", owner).ConfigureAwait(false);
        Expect(endRequest.State == "review-required" &&
               endRequest.RequiresSeparateReviewAgentDecision && !endRequest.EndedAsBlocked &&
               endRequest.RequiresGoalControl && endRequest.Reason == "Waiting on approval and remote resource" &&
               endRequest.ReviewerAgentId is null && endRequest.Approved is null &&
               (endRequest.Message ?? string.Empty).Contains("separate review-agent decision", StringComparison.OrdinalIgnoreCase),
            "ending an incomplete Goal task as blocked did not require the separate review-agent decision");
        var declined = await rt.PlanContinuation.DecideBlockedEndAsync(taskId, "verify-plan-review-agent", false, owner).ConfigureAwait(false);
        Expect(declined.State == "active" && !declined.EndedAsBlocked && declined.Approved == false &&
               declined.ReviewerAgentId == "verify-plan-review-agent" &&
               (declined.Message ?? string.Empty).Contains("remains active", StringComparison.OrdinalIgnoreCase),
            "declined blocked-end review did not leave the task active");
        _ = await rt.PlanContinuation.RequestBlockedEndAsync(taskId, "Waiting on approval and remote resource", owner).ConfigureAwait(false);
        var approvedBlock = await rt.PlanContinuation.DecideBlockedEndAsync(taskId, "verify-plan-review-agent", true, owner).ConfigureAwait(false);
        Expect(approvedBlock.State == "blocked" && approvedBlock.EndedAsBlocked &&
               approvedBlock.Approved == true && approvedBlock.ReviewerAgentId == "verify-plan-review-agent" &&
               approvedBlock.RequiresSeparateReviewAgentDecision && approvedBlock.RequiresGoalControl &&
               approvedBlock.Reason == "Waiting on approval and remote resource" &&
               (approvedBlock.Message ?? string.Empty).Contains("approved ending", StringComparison.OrdinalIgnoreCase),
            "approved separate review-agent decision did not end the incomplete Goal task as blocked");
        var finalPlan = await rt.PlanContinuation.InspectAsync(taskId, owner).ConfigureAwait(false);
        Expect(finalPlan.EndedAsBlocked && finalPlan.BlockedApproved == true &&
               finalPlan.BlockedReviewerAgentId == "verify-plan-review-agent" &&
               finalPlan.BlockedReason == "Waiting on approval and remote resource" &&
               finalPlan.CompletedSteps.SequenceEqual(completedStepsBeforeBlock, StringComparer.Ordinal),
            "blocked-end decision or completed step history was not persisted");
        await ExpectV10Async(
            () => rt.PlanContinuation.RequestBlockedEndAsync(taskId, "again", owner),
            "plan.already_blocked", "requesting blocked end for an already blocked plan").ConfigureAwait(false);

        var completePlan = await rt.PlanContinuation.CreateAsync(
            new PlanRequest("verify-plan-complete", "Goal",
                [new PlanStepInput("verify-plan-c1", 1, "Done step", "completed", [])]), owner).ConfigureAwait(false);
        Expect(completePlan.HeaderState == "completed" && !completePlan.AllWaiting &&
               completePlan.Rows.Single().ActionAvailable == false,
            "complete Plan did not show a completed header without waiting");
        await ExpectV10Async(
            () => rt.PlanContinuation.RequestBlockedEndAsync("verify-plan-complete", "No work left", owner),
            "plan.already_complete", "blocked end on a complete plan").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.DecideBlockedEndAsync("verify-plan-complete", "agent", true, owner),
            "plan.no_blocked_review", "blocked-end decision without a review request").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest(taskId, "Goal",
                [new PlanStepInput("x", 1, "X", "pending", [])]), owner),
            "plan.exists", "duplicate Plan task identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-bad-control", "Free",
                [new PlanStepInput("s", 1, "S", "pending", [])]), owner),
            "plan.control_invalid", "invalid active Control").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-dup-step", "Plan",
                [new PlanStepInput("dup", 1, "One", "pending", []),
                 new PlanStepInput("dup", 2, "Two", "pending", [])]), owner),
            "plan.step_duplicate", "duplicate Plan step identities").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-dup-order", "Plan",
                [new PlanStepInput("a", 1, "One", "pending", []),
                 new PlanStepInput("b", 1, "Two", "pending", [])]), owner),
            "plan.order_duplicate", "duplicate Plan step order").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-bad-reason", "Plan",
                [new PlanStepInput("a", 1, "One", "waiting", [], WaitingReason: "weather")]), owner),
            "plan.waiting_reason_invalid", "invalid waiting reason").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-bad-dep", "Plan",
                [new PlanStepInput("a", 1, "One", "pending", ["missing-step"])]), owner),
            "plan.dependency_unknown", "unknown step dependency").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CreateAsync(new PlanRequest("verify-plan-bad-state", "Plan",
                [new PlanStepInput("a", 1, "One", "flying", [])]), owner),
            "plan.step_invalid", "invalid Plan step state").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-missing-step", owner),
            "plan.step_not_found", "completing an unknown step").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.InspectAsync("verify-plan-missing-task", owner),
            "plan.task_not_found", "inspecting an unknown Plan").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-plan-stranger", PrincipalKind.User, "Plan Stranger", "plan-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.InspectAsync(taskId, stranger),
            "plan.permission_denied", "foreign Plan inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.ResolveQuestionAsync(taskId, "verify-plan-q1", stranger),
            "plan.permission_denied", "foreign Plan question resolution").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.CompleteStepAsync(taskId, "verify-plan-s2", stranger),
            "plan.permission_denied", "foreign Plan step completion").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.RequestBlockedEndAsync(taskId, "foreign", stranger),
            "plan.permission_denied", "foreign Plan blocked-end request").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.PlanContinuation.DecideBlockedEndAsync(taskId, "agent", true, stranger),
            "plan.permission_denied", "foreign Plan blocked-end decision").ConfigureAwait(false);

        return "Plan rows show order/title/state badge/dependencies; waiting reasons stay labelled on affected rows while independent authorised steps keep their own action; question answers update future work without replaying completed steps; all-waiting tasks show the actual header reason; Goal blocked-end requires the separate review-agent decision; history and validation/access boundaries are preserved";
    }

    private async Task<string> InspectControlWorkAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var checkpointAt = new DateTimeOffset(2026, 12, 19, 19, 0, 0, TimeSpan.Zero);
        var taskA = await rt.WorkControl.OpenAsync(
            new WorkTaskOpenRequest("verify-work-a", "blocked", "Waiting for database", "checkpoint-a-1", "4",
                "Completed source mapping", checkpointAt, ["finish schema migration", "update docs"],
                ["child-worker-1"], ["check-backup"],
                [new OpenWorkerBindingRequest("worker-open-1", "conn-old", "route-old",
                    ["files.read", "model.invoke", "docs.write"])]), owner).ConfigureAwait(false);
        Expect(taskA.ShowsInspectionDetails && taskA.VisibleReason == "Waiting for database" &&
               taskA.LastReliableCheckpoint == "checkpoint-a-1" &&
               taskA.CheckpointRevision == "4" && taskA.CheckpointSummary == "Completed source mapping" &&
               taskA.CheckpointAt == checkpointAt && taskA.UnfinishedWorkVisible &&
               taskA.UnfinishedWork.SequenceEqual(["finish schema migration", "update docs"], StringComparer.Ordinal) &&
               taskA.ChildWork.SequenceEqual(["child-worker-1"], StringComparer.Ordinal) &&
               taskA.RecurringChecks.SequenceEqual(["check-backup"], StringComparer.Ordinal) &&
               !taskA.RequiresSeparateAgentReview && taskA.SeparateAgentReview is null &&
               taskA.EffectiveConnectionConfig == "conn-old" &&
               taskA.EffectiveModelRoute == "route-old" &&
               taskA.OpenWorkers.Single() is { WorkerId: "worker-open-1", RevokedAccessAvailable: false } &&
               !taskA.RevokedAccessAvailableToOpenWorker,
            "blocked task did not open with reason, last reliable checkpoint and unfinished work visible");

        var paused = await rt.WorkControl.PauseAsync("verify-work-a", owner).ConfigureAwait(false);
        Expect(paused.Action == "pause" && paused.Outcome == "paused" && paused.TaskState == "paused" &&
               paused.AffectedChildWork.SequenceEqual(["child-worker-1"], StringComparer.Ordinal) &&
               paused.AffectedRecurringChecks.SequenceEqual(["check-backup"], StringComparer.Ordinal) &&
               paused.Message.Contains("affected child work and recurring checks", StringComparison.OrdinalIgnoreCase),
            "Pause did not act on the selected task or identify affected child work/recurring checks");
        var resumed = await rt.WorkControl.ResumeAsync("verify-work-a", owner).ConfigureAwait(false);
        Expect(resumed.Action == "resume" && resumed.Outcome == "resumed" && resumed.TaskState == "running" &&
               resumed.AffectedChildWork.SequenceEqual(["child-worker-1"], StringComparer.Ordinal) &&
               resumed.AffectedRecurringChecks.SequenceEqual(["check-backup"], StringComparer.Ordinal),
            "Resume did not act on the selected task or identify affected child work/recurring checks");
        var stopped = await rt.WorkControl.StopAsync("verify-work-a", owner).ConfigureAwait(false);
        Expect(stopped.Action == "stop" && stopped.Outcome == "stopped" && stopped.TaskState == "stopped" &&
               stopped.AffectedChildWork.SequenceEqual(["child-worker-1"], StringComparer.Ordinal) &&
               stopped.AffectedRecurringChecks.SequenceEqual(["check-backup"], StringComparer.Ordinal),
            "Stop did not act on the selected task or identify affected child work/recurring checks");
        await ExpectV10Async(
            () => rt.WorkControl.PauseAsync("verify-work-a", owner),
            "work.action_not_allowed", "pausing a stopped task").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.StopAsync("verify-work-a", owner),
            "work.action_not_allowed", "stopping an already stopped task").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.ResumeAsync("verify-work-a", owner),
            "work.action_not_allowed", "resuming a stopped task").ConfigureAwait(false);
        var inspectedA = await rt.WorkControl.InspectAsync("verify-work-a", owner).ConfigureAwait(false);
        Expect(inspectedA.State == "stopped" && !inspectedA.ShowsInspectionDetails &&
               inspectedA.UnfinishedWork.SequenceEqual(["finish schema migration", "update docs"], StringComparer.Ordinal),
            "task state or unfinished work was not persisted after Stop");

        var taskB = await rt.WorkControl.OpenAsync(
            new WorkTaskOpenRequest("verify-work-b", "goal-stopped-blocker",
                "External service outage - genuine blocker", "checkpoint-b-1", "2", "Saved work", checkpointAt,
                ["contact service owner"], [], ["retry-check"], null, "Goal"), owner).ConfigureAwait(false);
        Expect(taskB.ShowsInspectionDetails && (taskB.VisibleReason ?? string.Empty).Contains("genuine blocker", StringComparison.Ordinal) &&
               taskB.LastReliableCheckpoint == "checkpoint-b-1" &&
               taskB.UnfinishedWork.SequenceEqual(["contact service owner"], StringComparer.Ordinal) &&
               taskB.RequiresSeparateAgentReview && taskB.SeparateAgentReview is not null &&
               taskB.SeparateAgentReview.ReviewId == "blocker-review-verify-work-b" &&
               taskB.SeparateAgentReview.State == "pending" &&
               taskB.SeparateAgentReview.ConfirmsGenuineBlocker is null &&
               taskB.SeparateAgentReview.ReviewerAgentId is null,
            "Goal task stopped for a genuine blocker did not include the separate agent review");
        var reviewed = await rt.WorkControl.RecordAgentReviewAsync("verify-work-b", "verify-goal-agent", true,
            "Confirmed genuine external outage", owner).ConfigureAwait(false);
        Expect(reviewed.Review.State == "confirmed" && reviewed.Review.ConfirmsGenuineBlocker == true &&
               reviewed.Review.ReviewerAgentId == "verify-goal-agent" &&
               reviewed.Review.Summary == "Confirmed genuine external outage" &&
               reviewed.Review.ReviewId == "blocker-review-verify-work-b" &&
               reviewed.Task.SeparateAgentReview?.State == "confirmed" &&
               reviewed.Task.UnfinishedWork.SequenceEqual(["contact service owner"], StringComparer.Ordinal) &&
               reviewed.Message.Contains("separate agent review", StringComparison.OrdinalIgnoreCase),
            "separate agent review did not record confirmation of the Goal genuine blocker");
        await ExpectV10Async(
            () => rt.WorkControl.RecordAgentReviewAsync("verify-work-a", "agent", true, "Not a Goal blocker", owner),
            "work.no_blocker_review", "blocker review on a non-Goal-stop task").ConfigureAwait(false);

        var taskC = await rt.WorkControl.OpenAsync(
            new WorkTaskOpenRequest("verify-work-c", "recovering", "Reconnecting after failure",
                "checkpoint-c-1", "3", "Uploaded half", checkpointAt, ["finish upload"], ["child-c"],
                ["check-c"], [new OpenWorkerBindingRequest("worker-open-c", "conn-old", "route-old",
                    ["files.read", "model.invoke", "docs.write"])], "Goal"), owner).ConfigureAwait(false);
        Expect(taskC.State == "recovering" && taskC.ShowsInspectionDetails &&
               taskC.VisibleReason == "Reconnecting after failure" &&
               taskC.LastReliableCheckpoint == "checkpoint-c-1" &&
               taskC.UnfinishedWorkVisible && taskC.UnfinishedWork.SequenceEqual(["finish upload"], StringComparer.Ordinal) &&
               taskC.OpenWorkers.Single().Permissions.SequenceEqual(
                   ["files.read", "model.invoke", "docs.write"], StringComparer.Ordinal),
            "recovering task did not open with its checkpoint, unfinished work and open worker configuration");
        var changed = await rt.WorkControl.ChangeConfigurationAsync("verify-work-c",
            new WorkConfigChangeRequest("verify-config-1", ConnectionConfig: "conn-new", ModelRoute: "route-local",
                Permissions: ["files.read", "model.invoke", "docs.write"], RevokedPermissions: ["files.read"]),
            owner).ConfigureAwait(false);
        Expect(changed.ConfigurationUpdated &&
               changed.EffectiveConnectionConfig == "conn-new" && changed.EffectiveModelRoute == "route-local" &&
               changed.EffectivePermissions.SequenceEqual(["model.invoke", "docs.write"], StringComparer.Ordinal) &&
               changed.RevokedPermissions.SequenceEqual(["files.read"], StringComparer.Ordinal) &&
               changed.AffectedWork.Contains("finish upload", StringComparer.Ordinal) &&
               changed.AffectedWork.Contains("child-c", StringComparer.Ordinal) &&
               changed.AffectedWork.Contains("check-c", StringComparer.Ordinal) &&
               changed.AffectedWork.Contains("worker-open-c", StringComparer.Ordinal) &&
               changed.OpenWorkers.Single() is
               {
                   WorkerId: "worker-open-c",
                   ConnectionConfig: "conn-new",
                   ModelRoute: "route-local",
                   RevokedAccessAvailable: false
               } &&
               changed.OpenWorkers.Single().Permissions.SequenceEqual(["model.invoke", "docs.write"], StringComparer.Ordinal) &&
               !changed.RevokedAccessStillAvailableToOpenWorker &&
               !changed.Task.RevokedAccessAvailableToOpenWorker &&
               changed.Task.EffectiveConnectionConfig == "conn-new" &&
               changed.Task.EffectiveModelRoute == "route-local" &&
               changed.Task.EffectivePermissions.SequenceEqual(["model.invoke", "docs.write"], StringComparer.Ordinal) &&
               changed.Message.Contains("revoked access is no longer available", StringComparison.OrdinalIgnoreCase),
            "configuration change did not identify affected work, update effective config or revoke open-worker access");
        var inspectedC = await rt.WorkControl.InspectAsync("verify-work-c", owner).ConfigureAwait(false);
        Expect(inspectedC.EffectiveConnectionConfig == "conn-new" &&
               inspectedC.EffectiveModelRoute == "route-local" &&
               inspectedC.EffectivePermissions.SequenceEqual(["model.invoke", "docs.write"], StringComparer.Ordinal) &&
               inspectedC.RevokedPermissions.SequenceEqual(["files.read"], StringComparer.Ordinal) &&
               inspectedC.OpenWorkers.Single().RevokedAccessAvailable == false,
            "updated effective configuration or revoked access state was not persisted");

        await ExpectV10Async(
            () => rt.WorkControl.ChangeConfigurationAsync("verify-work-c",
                new WorkConfigChangeRequest("verify-config-empty"), owner),
            "work.config_change_empty", "empty configuration change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.OpenAsync(
                new WorkTaskOpenRequest("verify-work-bad-state", "flying", "Reason", null, null, null, null, []), owner),
            "work.state_invalid", "invalid task work state").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.OpenAsync(
                new WorkTaskOpenRequest("verify-work-a", "blocked", "Duplicate", null, null, null, null, []), owner),
            "work.exists", "duplicate task work identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.InspectAsync("verify-work-missing", owner),
            "work.not_found", "unknown task work record").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-work-control-stranger", PrincipalKind.User, "Work Control Stranger", "work-control-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.InspectAsync("verify-work-a", stranger),
            "work.permission_denied", "foreign task work inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.PauseAsync("verify-work-a", stranger),
            "work.permission_denied", "foreign task work pause").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.StopAsync("verify-work-a", stranger),
            "work.permission_denied", "foreign task work stop").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.ResumeAsync("verify-work-a", stranger),
            "work.permission_denied", "foreign task work resume").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.ChangeConfigurationAsync("verify-work-c",
                new WorkConfigChangeRequest("verify-config-stranger", ModelRoute: "route-x"), stranger),
            "work.permission_denied", "foreign task work configuration change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.WorkControl.RecordAgentReviewAsync("verify-work-b", "agent", true, "foreign", stranger),
            "work.permission_denied", "foreign Goal blocker agent review").ConfigureAwait(false);

        return "blocked/failed/recovering tasks open with reason, last reliable checkpoint and unfinished work visible; Goal tasks stopped for genuine blockers include a separate pending agent review that can confirm/decline; Pause/Stop/Resume act on the selected task and identify affected child work and recurring checks; connection/model route/permission changes identify affected work, update effective configuration and remove revoked access from already-open workers";
    }

    private async Task<string> AssumptionReviewActionsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var ownerId = rt.Owner.PrincipalId;
        var a1 = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-assumption-1", "verify-assumption-task-1",
                "verify-assumption-conv-1", "The API uses paging", "project", "source-rev-1",
                ["project", "team", "personal"], ["step-2", "step-3"]), owner).ConfigureAwait(false);
        Expect(a1.Proposition == "The API uses paging" && a1.Revision == "1" &&
               a1.Scope == "project" && a1.SourceRevision == "source-rev-1" &&
               a1.ReviewState == "pending-review" && !a1.Confirmed &&
               a1.ConfirmedProposition is null && a1.ActionRowVisible &&
               !a1.CorrectionEditorVisible && a1.CorrectionStatusExplanation is null &&
               a1.ActionRow.Count == 4 &&
               a1.ActionRow[0] == new AssumptionActionView("confirm", "Confirm displayed revision", "check", true, false) &&
               a1.ActionRow[1] == new AssumptionActionView("correct", "Correct", "pencil", true, false) &&
               a1.ActionRow[2] == new AssumptionActionView("dismiss-review", "Dismiss review", "x", true, true) &&
               a1.ActionRow[3] == new AssumptionActionView("history-provenance", "History & provenance", "history", true, true) &&
               a1.AuthorisedScopes.SequenceEqual(["project", "team", "personal"], StringComparer.Ordinal) &&
               a1.AffectedFutureWorkForReview.SequenceEqual(["step-2", "step-3"], StringComparer.Ordinal) &&
               !a1.GrantsSourceAccess && !a1.GrantsExternalEffectPermission,
            "assumption card did not place Confirm/Correct/Dismiss review/History & provenance in the required action row");

        await ExpectV10Async(
            () => rt.AssumptionReviews.ConfirmAsync("verify-assumption-1", "The API uses paging", "personal", "1", owner),
            "assumption.displayed_mismatch", "confirmation not bound to displayed scope").ConfigureAwait(false);
        var confirmed = await rt.AssumptionReviews.ConfirmAsync("verify-assumption-1", "The API uses paging",
            "project", "1", owner).ConfigureAwait(false);
        Expect(confirmed.Confirmed && confirmed.ConfirmedProposition == "The API uses paging" &&
               confirmed.ConfirmedScope == "project" && confirmed.ConfirmedRevision == "1" &&
               !confirmed.ActionRow[0].Enabled &&
               confirmed.ActionRow[1].Enabled && confirmed.ActionRow[2].Enabled &&
               confirmed.ActionRow[3].Enabled &&
               !confirmed.GrantsSourceAccess && !confirmed.GrantsExternalEffectPermission &&
               (confirmed.Message ?? string.Empty).Contains("exact displayed", StringComparison.OrdinalIgnoreCase),
            "exact displayed assumption confirmation did not confirm or disable Confirm");
        await ExpectV10Async(
            () => rt.AssumptionReviews.ConfirmAsync("verify-assumption-1", "The API uses paging", "project", "1", owner),
            "assumption.already_confirmed", "confirming an already confirmed proposition").ConfigureAwait(false);

        var a2 = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-assumption-2", "verify-assumption-task-2",
                "verify-assumption-conv-2", "The cache is local", "team", "source-rev-2",
                ["project", "team"], ["step-a"]), owner).ConfigureAwait(false);
        var dismissed = await rt.AssumptionReviews.DismissReviewAsync("verify-assumption-2", owner).ConfigureAwait(false);
        Expect(dismissed.ReviewState == "dismissed" && !dismissed.Confirmed &&
               dismissed.ConfirmedProposition is null &&
               !dismissed.ActionRow[2].Enabled && dismissed.ActionRow[0].Enabled &&
               !dismissed.GrantsSourceAccess && !dismissed.GrantsExternalEffectPermission,
            "Dismiss review did not change only review state or disabled its button");
        await ExpectV10Async(
            () => rt.AssumptionReviews.DismissReviewAsync("verify-assumption-2", owner),
            "assumption.review_already_dismissed", "dismissing an already dismissed review").ConfigureAwait(false);
        var confirmAfterDismiss = await rt.AssumptionReviews.ConfirmAsync("verify-assumption-2",
            "The cache is local", "team", "1", owner).ConfigureAwait(false);
        Expect(confirmAfterDismiss.Confirmed && confirmAfterDismiss.ReviewState == "dismissed" &&
               !confirmAfterDismiss.ActionRow[0].Enabled && !confirmAfterDismiss.ActionRow[2].Enabled,
            "Confirm after dismissal did not bind the exact proposition while leaving review state unchanged");

        var a3 = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-assumption-3", "verify-assumption-task-3",
                "verify-assumption-conv-3", "The cache is remote", "project", "source-rev-3",
                ["project", "team"], ["step-x", "step-y"]), owner).ConfigureAwait(false);
        var opened = await rt.AssumptionReviews.OpenCorrectionAsync("verify-assumption-3", owner).ConfigureAwait(false);
        Expect(opened.CorrectionEditorVisible && !opened.ActionRowVisible && opened.ActionRow.Count == 0 &&
               opened.CorrectedInterpretationText == string.Empty &&
               opened.CorrectionScope == "project" &&
               opened.AuthorisedScopes.SequenceEqual(["project", "team"], StringComparer.Ordinal) &&
               !string.IsNullOrWhiteSpace(opened.ScopeExplanation) &&
               opened.CorrectionStatusExplanation is null && opened.LastCorrectionOutcome is null &&
               !opened.GrantsSourceAccess && !opened.GrantsExternalEffectPermission,
            "Correct did not replace the action row with the inset editor limited to authorised scopes");

        var staleSave = await rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-3",
            new CorrectionSaveRequest("The cache is local with TTL", "team", "0"), owner).ConfigureAwait(false);
        Expect(staleSave.Outcome == "stale-conflict" && !staleSave.Saved && staleSave.EditorVisible &&
               staleSave.EditorInterpretation == "The cache is local with TTL" &&
               staleSave.EditorScope == "team" &&
               (staleSave.StatusExplanation ?? string.Empty).Contains("stale", StringComparison.OrdinalIgnoreCase) &&
               (staleSave.StatusExplanation ?? string.Empty).Contains("intact", StringComparison.OrdinalIgnoreCase) &&
               (staleSave.StatusExplanation ?? string.Empty).Contains("unchanged", StringComparison.OrdinalIgnoreCase) &&
               staleSave.SavedProposition == "The cache is remote" && staleSave.SavedRevision == "1" &&
               staleSave.SavedScope == "project" && staleSave.PropositionHistory.Count == 0 &&
               staleSave.Assumption.CorrectionEditorVisible &&
               staleSave.Assumption.CorrectedInterpretationText == "The cache is local with TTL" &&
               staleSave.Assumption.CorrectionScope == "team" && staleSave.Assumption.LastCorrectionOutcome == "stale-conflict",
            "stale-revision conflict did not retain editor text/scope or preserve the saved proposition");

        var failedSave = await rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-3",
            new CorrectionSaveRequest("The cache is local with TTL", "team", "1", "provider timeout"), owner).ConfigureAwait(false);
        Expect(failedSave.Outcome == "failed" && !failedSave.Saved && failedSave.EditorVisible &&
               failedSave.EditorInterpretation == "The cache is local with TTL" &&
               failedSave.EditorScope == "team" &&
               (failedSave.StatusExplanation ?? string.Empty).Contains("Saving failed", StringComparison.OrdinalIgnoreCase) &&
               (failedSave.StatusExplanation ?? string.Empty).Contains("provider timeout", StringComparison.OrdinalIgnoreCase) &&
               (failedSave.StatusExplanation ?? string.Empty).Contains("intact", StringComparison.OrdinalIgnoreCase) &&
               failedSave.SavedProposition == "The cache is remote" && failedSave.SavedRevision == "1" &&
               failedSave.PropositionHistory.Count == 0 &&
               failedSave.Assumption.CorrectionEditorVisible &&
               failedSave.Assumption.CorrectedInterpretationText == "The cache is local with TTL",
            "failed correction save did not retain editor text/scope and visible status explanation");

        var scopeUnauthorised = await rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-3",
            new CorrectionSaveRequest("The cache is local with TTL", "personal", "1"), owner).ConfigureAwait(false);
        Expect(scopeUnauthorised.Outcome == "scope-unauthorised" && !scopeUnauthorised.Saved &&
               scopeUnauthorised.EditorVisible && scopeUnauthorised.EditorScope == "personal" &&
               (scopeUnauthorised.StatusExplanation ?? string.Empty).Contains("not authorised", StringComparison.OrdinalIgnoreCase) &&
               (scopeUnauthorised.StatusExplanation ?? string.Empty).Contains("intact", StringComparison.OrdinalIgnoreCase) &&
               scopeUnauthorised.SavedProposition == "The cache is remote" &&
               scopeUnauthorised.PropositionHistory.Count == 0,
            "unauthorised correction scope was not refused with the editor intact");

        var savedCorrection = await rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-3",
            new CorrectionSaveRequest("The cache is local with TTL", "team", "1"), owner).ConfigureAwait(false);
        Expect(savedCorrection.Outcome == "saved" && savedCorrection.Saved &&
               !savedCorrection.EditorVisible && savedCorrection.EditorInterpretation == "The cache is local with TTL" &&
               savedCorrection.EditorScope == "team" &&
               savedCorrection.SavedProposition == "The cache is local with TTL" &&
               savedCorrection.SavedRevision == "2" && savedCorrection.SavedScope == "team" &&
               savedCorrection.PropositionHistory.SequenceEqual(["r1:The cache is remote"], StringComparer.Ordinal) &&
               savedCorrection.AffectedFutureWorkForReview.SequenceEqual(["step-x", "step-y"], StringComparer.Ordinal) &&
               savedCorrection.Assumption.Proposition == "The cache is local with TTL" &&
               savedCorrection.Assumption.Revision == "2" && savedCorrection.Assumption.Scope == "team" &&
               savedCorrection.Assumption.ActionRowVisible && !savedCorrection.Assumption.CorrectionEditorVisible &&
               !savedCorrection.Assumption.Confirmed && savedCorrection.Assumption.ActionRow[0].Enabled &&
               savedCorrection.Assumption.PropositionHistory.Count == 1 &&
               (savedCorrection.Message ?? string.Empty).Contains("old proposition", StringComparison.OrdinalIgnoreCase) &&
               (savedCorrection.Message ?? string.Empty).Contains("new revision", StringComparison.OrdinalIgnoreCase) &&
               (savedCorrection.Message ?? string.Empty).Contains("marked for review", StringComparison.OrdinalIgnoreCase) &&
               !savedCorrection.Assumption.GrantsSourceAccess &&
               !savedCorrection.Assumption.GrantsExternalEffectPermission,
            "saving a correction did not retain the old proposition, record a new revision or mark future work for review");
        var inspectedA3 = await rt.AssumptionReviews.InspectAsync("verify-assumption-3", owner).ConfigureAwait(false);
        Expect(inspectedA3.Proposition == "The cache is local with TTL" && inspectedA3.Revision == "2" &&
               inspectedA3.PropositionHistory.SequenceEqual(["r1:The cache is remote"], StringComparer.Ordinal) &&
               inspectedA3.AffectedFutureWorkForReview.SequenceEqual(["step-x", "step-y"], StringComparer.Ordinal),
            "saved correction state was not persisted");

        _ = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-assumption-4", "verify-assumption-task-4",
                "verify-assumption-conv-4", "The queue is durable", "project", "source-rev-4",
                ["project"], ["step-q"]), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.OpenCorrectionAsync("verify-assumption-4", owner).ConfigureAwait(false);
        var cancelledCorrection = await rt.AssumptionReviews.CancelCorrectionAsync("verify-assumption-4", owner).ConfigureAwait(false);
        Expect(!cancelledCorrection.CorrectionEditorVisible && cancelledCorrection.ActionRowVisible &&
               cancelledCorrection.CorrectedInterpretationText == string.Empty &&
               cancelledCorrection.CorrectionStatusExplanation is null &&
               cancelledCorrection.LastCorrectionOutcome == "cancelled" &&
               cancelledCorrection.Proposition == "The queue is durable" &&
               cancelledCorrection.Revision == "1" && cancelledCorrection.Scope == "project" &&
               cancelledCorrection.PropositionHistory.Count == 0 &&
               (cancelledCorrection.Message ?? string.Empty).Contains("unchanged", StringComparison.OrdinalIgnoreCase) &&
               !cancelledCorrection.GrantsSourceAccess && !cancelledCorrection.GrantsExternalEffectPermission,
            "Cancel correction did not leave the saved proposition unchanged");
        await ExpectV10Async(
            () => rt.AssumptionReviews.CancelCorrectionAsync("verify-assumption-4", owner),
            "assumption.correction_not_open", "cancelling without an open correction editor").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-1",
                new CorrectionSaveRequest("x", "project", "1"), owner),
            "assumption.correction_not_open", "saving without an open correction editor").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.AssumptionReviews.CreateAsync(
                new AssumptionCreateRequest("verify-assumption-1", "t", "c", "Duplicate", "project", "rev",
                    ["project"], []), owner),
            "assumption.exists", "duplicate assumption identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.CreateAsync(
                new AssumptionCreateRequest("verify-assumption-bad-scope", "t", "c", "Bad scope", "secret",
                    "rev", ["project"], []), owner),
            "assumption.scope_unauthorised", "creating assumption with unauthorised scope").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-assumption-stranger", PrincipalKind.User, "Assumption Stranger", "assumption-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.InspectAsync("verify-assumption-1", stranger),
            "assumption.permission_denied", "foreign assumption inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.ConfirmAsync("verify-assumption-1", "The API uses paging", "project", "1", stranger),
            "assumption.permission_denied", "foreign assumption confirm").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.DismissReviewAsync("verify-assumption-2", stranger),
            "assumption.permission_denied", "foreign assumption dismiss review").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenCorrectionAsync("verify-assumption-3", stranger),
            "assumption.permission_denied", "foreign assumption correct").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-3",
                new CorrectionSaveRequest("x", "team", "2"), stranger),
            "assumption.permission_denied", "foreign assumption correction save").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.CancelCorrectionAsync("verify-assumption-4", stranger),
            "assumption.permission_denied", "foreign assumption correction cancel").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.InspectAsync("verify-assumption-missing", owner),
            "assumption.not_found", "unknown assumption").ConfigureAwait(false);

        return "Confirm displayed revision/Correct/Dismiss review/History & provenance form the card action row; Confirm is disabled once confirmed and bound to the exact displayed proposition/scope/revision; Dismiss review changes only review state; Correct opens an inset editor limited to authorised scopes, and Save retains the old proposition, records a new revision and marks affected future work for review; failed/stale/unauthorised saves keep editor text and scope intact with visible explanation; Cancel leaves the saved proposition unchanged; no action grants source access or external-effect permission";
    }

    private async Task<string> ActionLogDiscoveryFiltersAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var now = DateTimeOffset.UtcNow;
        async Task Record(string eventId, string taskId, string action, string actor, string tool,
            string outcome, string stateBadge, string runId, string attemptId, string target,
            string receipt, string? groupId = null, string? groupName = null,
            bool pendingApproval = false)
        {
            await rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
                eventId, taskId, "conv-log-1", action, actor, tool, outcome, runId, attemptId,
                target, receipt, StateBadge: stateBadge, At: now, GroupId: groupId,
                GroupName: groupName, PendingApproval: pendingApproval), owner).ConfigureAwait(false);
        }

        await Record("log-ev-1", "task-log-1", "files.write", "actor-maya", "Files",
            "succeeded", "Completed", "run-a", "attempt-1", "doc-1", "receipt-101").ConfigureAwait(false);
        await Record("log-ev-2", "task-log-1", "files.delete", "actor-liam", "Files",
            "failed", "Failed", "run-a", "attempt-1", "doc-2", "receipt-102",
            "grp-1", "Batch edit").ConfigureAwait(false);
        await Record("log-ev-3", "task-log-1", "files.rename", "actor-maya", "Browser",
            "succeeded", "Completed", "run-b", "attempt-2", "doc-3", "receipt-103",
            "grp-1", "Batch edit").ConfigureAwait(false);
        await Record("log-ev-4", "task-log-1", "boards.publish", "actor-noah", "Boards",
            "pending", "Held", "run-b", "attempt-3", "board-9", "receipt-104",
            pendingApproval: true).ConfigureAwait(false);
        await Record("log-ev-other", "task-log-2", "files.search", "actor-maya", "Files",
            "succeeded", "Completed", "run-c", "attempt-4", "doc-x", "receipt-201").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-action-log-stranger",
            PrincipalKind.User, "Action Log Stranger", "action-log-stranger-pass").ConfigureAwait(false);
        _ = await rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
            "log-foreign", "task-log-1", "conv-foreign", "secret.action", "stranger-actor",
            "SecretTool", "succeeded", "SecretRun", "secret-attempt", "secret-target",
            "secret-receipt", StateBadge: "Completed", At: now), stranger).ConfigureAwait(false);

        async Task<ActionLogView> Query(string? search = null, string? task = null,
            string? run = null, string? attempt = null, string? actor = null, string? tool = null,
            string? outcome = null, string? time = null, bool expanded = true,
            bool groupRelated = true, bool clear = false, string? selected = null,
            int page = 1, int pageSize = 2, IReadOnlyList<string>? expandedGroups = null) =>
            await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
                "task-log-1", TaskScope: "project:atlas / task-log-1", Search: search,
                Task: task, Run: run, Attempt: attempt, Actor: actor, Tool: tool,
                Outcome: outcome, Time: time, EventFiltersExpanded: expanded,
                GroupRelatedEvents: groupRelated, ClearFilters: clear,
                SelectedEventId: selected, Page: page, PageSize: pageSize,
                ExpandedGroupIds: expandedGroups), owner).ConfigureAwait(false);

        var log = await Query(selected: "log-ev-1").ConfigureAwait(false);
        Expect(log.Workspace == "task-record-workspace" && log.UsesTaskRecordWorkspace &&
               log.ReachableFromConversationActivity &&
               log.EntryPoints.SequenceEqual(["task-record-workspace", "conversation-activity"], StringComparer.Ordinal) &&
               log.Heading == "Action Log" && log.TaskScope == "project:atlas / task-log-1" &&
               log.TaskScopePosition == "above-heading" && log.FilterRowPosition == "below-heading" &&
               log.EventListPosition == "left" && log.EventListWidth == "narrower" &&
               log.DetailPane.Position == "right-of-event-list" &&
               log.DetailPane.SelectedEventId == "log-ev-1" && log.DetailPane.Placeholder is null &&
               !log.InspectionExecutedOperation && !log.FilteringExecutedOperation &&
               !log.Empty,
            "Action Log did not open in the task-record workspace with heading/task scope above filters, event list left of detail pane, or claimed to execute an operation");

        var first = log.FirstFilterRow;
        Expect(first.Count == 4 &&
               first.Select(filter => filter.Label).SequenceEqual(
                   ["Search", "Task", "Run", "Attempt"], StringComparer.Ordinal) &&
               first[0].Kind == "search" && first[0].Placeholder == "Action, actor, target or receipt" &&
               first[1].Kind == "select" && first[1].Options.Any(option => option.Value == "task-log-1") &&
               first[1].Options.Any(option => option.Value == "task-log-2") &&
               first[1].SelectedValue == "task-log-1" &&
               first[2].Options.Any(option => option.Value == "run-a") &&
               first[2].Options.Any(option => option.Value == "run-b") &&
               first[2].Options.Any(option => option.Value == "run-c") &&
               first[3].Options.Any(option => option.Value == "attempt-1") &&
               first[3].SelectedValue == "All",
            "first filter row did not place Search/Task/Run/Attempt with the required placeholder and options");
        var disclosure = log.EventFiltersGrouping;
        Expect(disclosure.DisclosureId == "event-filters-grouping" &&
               disclosure.Label == "Event filters & grouping" &&
               disclosure.InitiallyExpanded && disclosure.Expanded &&
               disclosure.Filters.Count == 4 &&
               disclosure.Filters.Select(filter => filter.Label).SequenceEqual(
                   ["Actor / worker", "Tool / app", "Outcome", "Time"], StringComparer.Ordinal) &&
               disclosure.Filters[0].Options.Any(option => option.Value == "actor-maya") &&
               disclosure.Filters[1].Options.Any(option => option.Value == "Boards") &&
               disclosure.Filters[2].Options.Any(option => option.Value == "succeeded") &&
               disclosure.Filters[3].Options.Select(option => option.Label).SequenceEqual(
                   ["All", "Today", "Last 7 days", "Last 30 days"], StringComparer.Ordinal) &&
               disclosure.GroupRelatedEvents.CheckboxId == "group-related-events" &&
               disclosure.GroupRelatedEvents.Label == "Group related events" &&
               disclosure.GroupRelatedEvents.Checked &&
               disclosure.ClearFiltersAction.ActionId == "clear-filters" &&
               disclosure.ClearFiltersAction.Label == "Clear filters" &&
               disclosure.ClearFiltersAction.Icon == "x" &&
               !disclosure.ClearFiltersAction.Enabled && disclosure.ClearFiltersAction.Quieter,
            "initially expanded Event filters & grouping did not contain actor/tool/outcome/time selectors, Group related events checkbox and X-marked Clear filters");

        var strip = log.PendingApprovalStrip;
        Expect(strip.Visible && strip.Position == "above-event-list" &&
               strip.AttentionIcon == "shield-question" &&
               strip.PendingApprovalEventId == "log-ev-4" &&
               strip.ActionPosition == "right" &&
               strip.OpenAction.ActionId == "open-pending-approval" &&
               strip.OpenAction.Label == "Open pending approval" &&
               strip.OpenAction.Enabled &&
               strip.Message.Contains("not executed", StringComparison.OrdinalIgnoreCase),
            "pending approval did not add a shield-question attention strip above the list with Open pending approval at its right");

        Expect(log.EventList.Count == 2 && log.EventList[0].Kind == "event" &&
               log.EventList[0].Event is not null &&
               log.EventList[0].Event!.EventId == "log-ev-1" &&
               log.EventList[0].Event!.Action == "files.write" &&
               log.EventList[0].Event!.ActionStyle == "bold" &&
               log.EventList[0].Event!.MetaStyle == "smaller" &&
               log.EventList[0].Event!.ActorTimeAttemptLine.Contains("actor-maya", StringComparison.Ordinal) &&
               log.EventList[0].Event!.ActorTimeAttemptLine.Contains("attempt-1", StringComparison.Ordinal) &&
               log.EventList[0].Event!.StateBadge == "Completed" &&
               log.EventList[0].Event!.StateBadgePosition == "right" &&
               log.EventList[0].Event!.Selected && log.EventList[0].Event!.Tinted &&
               log.EventList[0].Event!.RowBackground == "tinted" &&
               log.EventList[1].Kind == "group" && log.EventList[1].Group is not null &&
               log.EventList[1].Group!.GroupId == "grp-1" &&
               log.EventList[1].Group!.GroupName == "Batch edit" &&
               log.EventList[1].Group!.EventCount == 2 &&
               log.EventList[1].Group!.ChevronIcon == "chevron-right" &&
               log.EventList[1].Group!.ChevronDirection == "right" &&
               !log.EventList[1].Group!.Expanded &&
               log.EventList[1].Group!.Children.Count == 2 &&
               log.EventList[1].Group!.Children.All(child => !child.Visible && !child.Indented) &&
               log.Pagination.Position == "bottom" &&
               log.Pagination.Layout == "previous-pagecount-next" &&
               log.Pagination.Page == 1 && log.Pagination.PageSize == 2 &&
               log.Pagination.PageCount == 2 && log.Pagination.TotalEventCount == 4 &&
               log.Pagination.PageLabel == "Page 1 of 2" &&
               log.Pagination.Previous.ActionId == "previous" &&
               log.Pagination.Previous.Label == "Previous" &&
               log.Pagination.Previous.Icon == "chevron-left" &&
               !log.Pagination.Previous.Enabled &&
               log.Pagination.Next.ActionId == "next" &&
               log.Pagination.Next.Label == "Next" &&
               log.Pagination.Next.Icon == "chevron-right" &&
               log.Pagination.Next.Enabled,
            "event rows, grouped operation row, tinted selection or Previous/Next pagination did not match the required presentation");

        var page2 = await Query(selected: "log-ev-4", page: 2).ConfigureAwait(false);
        Expect(page2.Pagination.Page == 2 && page2.Pagination.PageCount == 2 &&
               page2.Pagination.PageLabel == "Page 2 of 2" &&
               page2.Pagination.Previous.Enabled && !page2.Pagination.Next.Enabled &&
               page2.EventList.Count == 1 && page2.EventList[0].Kind == "event" &&
               page2.EventList[0].Event is not null &&
               page2.EventList[0].Event!.EventId == "log-ev-4" &&
               page2.EventList[0].Event!.Selected && page2.EventList[0].Event!.Tinted &&
               page2.DetailPane.SelectedEventId == "log-ev-4",
            "Next page did not show the remaining event with Previous enabled and Next disabled");

        var expandedGroup = await Query(selected: "log-ev-2", expandedGroups: ["grp-1"]).ConfigureAwait(false);
        var expandedRow = expandedGroup.EventList.FirstOrDefault(entry => entry.Kind == "group");
        Expect(expandedRow?.Group is not null &&
               expandedRow.Group!.Expanded &&
               expandedRow.Group!.ChevronIcon == "chevron-down" &&
               expandedRow.Group!.ChevronDirection == "down" &&
               expandedRow.Group!.EventCount == 2 &&
               expandedRow.Group!.Children.Count == 2 &&
               expandedRow.Group!.Children.All(child => child.Visible && child.Indented) &&
               expandedRow.Group!.Children[0].EventId == "log-ev-2" &&
               expandedRow.Group!.Children[0].Selected && expandedRow.Group!.Children[0].Tinted &&
               expandedRow.Group!.Children[1].EventId == "log-ev-3" &&
               !expandedRow.Group!.Children[1].Selected &&
               expandedGroup.DetailPane.SelectedEventId == "log-ev-2",
            "expanding a grouped operation did not reveal indented child events with down chevron and preserved selection tint");

        var flat = await Query(groupRelated: false).ConfigureAwait(false);
        Expect(!flat.EventFiltersGrouping.GroupRelatedEvents.Checked &&
               flat.EventFiltersGrouping.ClearFiltersAction.Enabled &&
               flat.EventList.All(entry => entry.Kind == "event") &&
               flat.Pagination.TotalEventCount == 4 && flat.Pagination.PageCount == 2 &&
               flat.EventList.Count == 2 &&
               flat.EventList[0].Event!.EventId == "log-ev-1" &&
               flat.EventList[1].Event!.EventId == "log-ev-2" &&
               !flat.EventList[1].Event!.Indented,
            "unchecking Group related events did not flatten grouped operations");

        var collapseDisclosure = await Query(expanded: false).ConfigureAwait(false);
        Expect(!collapseDisclosure.EventFiltersGrouping.Expanded &&
               collapseDisclosure.EventFiltersGrouping.InitiallyExpanded &&
               collapseDisclosure.EventFiltersGrouping.Filters.Select(filter => filter.Label).SequenceEqual(
                   ["Actor / worker", "Tool / app", "Outcome", "Time"], StringComparer.Ordinal) &&
               collapseDisclosure.EventFiltersGrouping.GroupRelatedEvents.Label == "Group related events",
            "collapsing Event filters & grouping lost its labelled controls");

        var byAction = await Query(search: "files.rename").ConfigureAwait(false);
        Expect(byAction.Pagination.TotalEventCount == 1 &&
               byAction.DetailPane.SelectedEventId == "log-ev-3" &&
               byAction.EventList.Any(entry => entry.Kind == "group" &&
                   entry.Group!.EventCount == 1 &&
                   entry.Group.Children.Count == 1 &&
                   entry.Group.Children[0].EventId == "log-ev-3" &&
                   entry.Group.Children[0].Selected),
            "Search did not match an action");
        var byActor = await Query(search: "actor-liam").ConfigureAwait(false);
        Expect(byActor.Pagination.TotalEventCount == 1 && byActor.DetailPane.SelectedEventId == "log-ev-2",
            "Search did not match an actor");
        var byTarget = await Query(search: "board-9").ConfigureAwait(false);
        Expect(byTarget.Pagination.TotalEventCount == 1 && byTarget.DetailPane.SelectedEventId == "log-ev-4" &&
               byTarget.EventList.Any(entry => entry.Event?.EventId == "log-ev-4" && entry.Event.Selected),
            "Search did not match a target");
        var byReceipt = await Query(search: "receipt-101").ConfigureAwait(false);
        Expect(byReceipt.Pagination.TotalEventCount == 1 && byReceipt.DetailPane.SelectedEventId == "log-ev-1" &&
               byReceipt.FirstFilterRow[0].SelectedValue == "receipt-101",
            "Search did not match a receipt or expose the selected search value");

        var byTask2 = await Query(task: "task-log-2").ConfigureAwait(false);
        Expect(byTask2.Pagination.TotalEventCount == 1 &&
               byTask2.DetailPane.SelectedEventId == "log-ev-other" &&
               byTask2.FirstFilterRow[1].SelectedValue == "task-log-2" &&
               byTask2.PendingApprovalStrip.Visible,
            "Task filter did not filter to the second task while retaining the pending approval strip");
        var allTasks = await Query(task: "All", pageSize: 20).ConfigureAwait(false);
        Expect(allTasks.Pagination.TotalEventCount == 5 &&
               allTasks.FirstFilterRow[1].SelectedValue == "All",
            "Task All filter did not include all authorised task events");
        var byRun = await Query(run: "run-a").ConfigureAwait(false);
        Expect(byRun.Pagination.TotalEventCount == 2 &&
               byRun.EventList.Any(entry => entry.Group?.GroupId == "grp-1" && entry.Group.EventCount == 1) &&
               byRun.DetailPane.SelectedEventId == "log-ev-1" &&
               byRun.FirstFilterRow[2].SelectedValue == "run-a",
            "Run filter did not restrict events or preserve grouping");
        var byAttempt = await Query(attempt: "attempt-3").ConfigureAwait(false);
        Expect(byAttempt.Pagination.TotalEventCount == 1 &&
               byAttempt.DetailPane.SelectedEventId == "log-ev-4" &&
               byAttempt.FirstFilterRow[3].SelectedValue == "attempt-3",
            "Attempt filter did not restrict events");
        var byActorFilter = await Query(actor: "actor-liam").ConfigureAwait(false);
        Expect(byActorFilter.Pagination.TotalEventCount == 1 &&
               byActorFilter.DetailPane.SelectedEventId == "log-ev-2" &&
               byActorFilter.EventFiltersGrouping.Filters[0].SelectedValue == "actor-liam",
            "Actor / worker filter did not restrict events");
        var byTool = await Query(tool: "Boards").ConfigureAwait(false);
        Expect(byTool.Pagination.TotalEventCount == 1 &&
               byTool.DetailPane.SelectedEventId == "log-ev-4" &&
               byTool.EventFiltersGrouping.Filters[1].SelectedValue == "Boards",
            "Tool / app filter did not restrict events");
        var byOutcome = await Query(outcome: "failed").ConfigureAwait(false);
        Expect(byOutcome.Pagination.TotalEventCount == 1 &&
               byOutcome.DetailPane.SelectedEventId == "log-ev-2" &&
               byOutcome.EventFiltersGrouping.Filters[2].SelectedValue == "failed" &&
               byOutcome.PendingApprovalStrip.Visible &&
               byOutcome.PendingApprovalStrip.PendingApprovalEventId == "log-ev-4" &&
               byOutcome.EventList.All(entry => entry.Event?.EventId != "log-ev-4" &&
                   entry.Group?.Children.All(child => child.EventId != "log-ev-4") != false),
            "Outcome filter did not restrict events or dropped the pending approval strip when filters excluded that event");
        foreach (var timeLabel in new[] { "Today", "Last 7 days", "Last 30 days", "All" })
        {
            var byTime = await Query(time: timeLabel).ConfigureAwait(false);
            Expect(byTime.Pagination.TotalEventCount == 4,
                $"Time filter {timeLabel} did not retain recent log events");
        }

        var combined = await Query(actor: "actor-maya", tool: "Browser").ConfigureAwait(false);
        Expect(combined.Pagination.TotalEventCount == 1 &&
               combined.DetailPane.SelectedEventId == "log-ev-3" &&
               combined.EventFiltersGrouping.ClearFiltersAction.Enabled,
            "combined filters did not intersect to the matching event");

        var excludingPending = await Query(outcome: "succeeded").ConfigureAwait(false);
        Expect(excludingPending.Pagination.TotalEventCount == 2 &&
               excludingPending.EventList.All(entry => entry.Event?.EventId != "log-ev-4") &&
               excludingPending.PendingApprovalStrip.Visible &&
               excludingPending.PendingApprovalStrip.PendingApprovalEventId == "log-ev-4",
            "pending approval strip disappeared when filters excluded its event");
        var pendingView = await rt.ActionLogs.OpenPendingApprovalAsync("task-log-1", owner).ConfigureAwait(false);
        Expect(pendingView.EventId == "log-ev-4" && pendingView.TaskId == "task-log-1" &&
               pendingView.Action == "boards.publish" && pendingView.StateBadge == "Held" &&
               pendingView.ApprovalState == "pending" && pendingView.Title == "Pending approval" &&
               !pendingView.ExecutedOperation &&
               pendingView.Message.Contains("without executing", StringComparison.OrdinalIgnoreCase),
            "Open pending approval did not expose the held record without executing it");
        var afterPending = await Query(outcome: "failed").ConfigureAwait(false);
        Expect(afterPending.Pagination.TotalEventCount == 1 &&
               afterPending.PendingApprovalStrip.Visible &&
               afterPending.PendingApprovalStrip.PendingApprovalEventId == "log-ev-4",
            "opening the pending approval changed the log or executed the held event");
        await ExpectV10Async(
            () => rt.ActionLogs.OpenPendingApprovalAsync("task-log-2", owner),
            "actionlog.no_pending_approval", "opening pending approval when none exists").ConfigureAwait(false);

        var cleared = await Query(search: "no-such-event", run: "run-a", groupRelated: false, clear: true,
            selected: "log-ev-1").ConfigureAwait(false);
        Expect(cleared.Pagination.TotalEventCount == 4 &&
               cleared.FirstFilterRow[0].SelectedValue == string.Empty &&
               cleared.FirstFilterRow[1].SelectedValue == "task-log-1" &&
               cleared.FirstFilterRow[2].SelectedValue == "All" &&
               cleared.FirstFilterRow[3].SelectedValue == "All" &&
               cleared.EventFiltersGrouping.Filters.All(filter => filter.SelectedValue == "All") &&
               cleared.EventFiltersGrouping.GroupRelatedEvents.Checked &&
               !cleared.EventFiltersGrouping.ClearFiltersEnabled &&
               !cleared.EventFiltersGrouping.ClearFiltersAction.Enabled,
            "Clear filters did not reset search/task/run/attempt/actor/tool/outcome/time and grouping");

        var empty = await Query(search: "no-matching-event-xyz").ConfigureAwait(false);
        Expect(empty.Empty && empty.Pagination.TotalEventCount == 0 &&
               empty.EventList.Count == 0 &&
               empty.EmptyStateTitle == "No matching events" &&
               (empty.EmptyStateGuidance ?? string.Empty).Contains("Adjust or clear", StringComparison.OrdinalIgnoreCase) &&
               empty.Pagination.Page == 1 && empty.Pagination.PageCount == 1 &&
               empty.Pagination.PageLabel == "Page 1 of 1" &&
               !empty.Pagination.Previous.Enabled && !empty.Pagination.Next.Enabled &&
               empty.DetailPane.SelectedEventId is null &&
               empty.DetailPane.Placeholder == "Select an event from the filtered list." &&
               empty.PendingApprovalStrip.Visible &&
               empty.PendingApprovalStrip.PendingApprovalEventId == "log-ev-4",
            "empty results did not state No matching events with neutral selection placeholder and pending approval strip");
        Expect(empty.Pagination.Previous.Icon == "chevron-left" && empty.Pagination.Next.Icon == "chevron-right",
            "empty results lost chevron controls around page count");

        var strangerLog = await rt.ActionLogs.OpenAsync(
            new ActionLogOpenRequest("task-log-1", PageSize: 20), stranger).ConfigureAwait(false);
        Expect(strangerLog.Pagination.TotalEventCount == 1 &&
               strangerLog.DetailPane.SelectedEventId == "log-foreign" &&
               strangerLog.EventList.All(entry => entry.Event?.EventId != "log-ev-1") &&
               !strangerLog.PendingApprovalStrip.Visible,
            "foreign principal saw another principal's action-log events or pending approval");
        var ownerForeignSearch = await Query(search: "secret-receipt").ConfigureAwait(false);
        Expect(ownerForeignSearch.Pagination.TotalEventCount == 0 && ownerForeignSearch.Empty,
            "owner search found a foreign principal's action-log receipt");
        await ExpectV10Async(
            () => rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
                "log-ev-1", "task-log-1", "conv-log-1", "files.write", "actor-maya", "Files",
                "succeeded", "run-a", "attempt-1", "doc-1", "receipt-101"), owner),
            "actionlog.event_exists", "duplicate action-log event identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => Query(run: "bogus-run"),
            "actionlog.filter_invalid", "invalid Run filter").ConfigureAwait(false);
        await ExpectV10Async(
            () => Query(actor: "bogus-actor"),
            "actionlog.filter_invalid", "invalid Actor / worker filter").ConfigureAwait(false);
        await ExpectV10Async(
            () => Query(task: "bogus-task"),
            "actionlog.filter_invalid", "invalid Task filter").ConfigureAwait(false);
        await ExpectV10Async(
            () => Query(page: 0),
            "actionlog.page_invalid", "invalid action-log page").ConfigureAwait(false);
        await ExpectV10Async(
            () => Query(pageSize: 0),
            "actionlog.page_size_invalid", "invalid action-log page size").ConfigureAwait(false);

        var finalAll = await Query(task: "All", pageSize: 20).ConfigureAwait(false);
        Expect(finalAll.Pagination.TotalEventCount == 5 &&
               finalAll.EventList.All(entry => entry.Event?.EventId != "log-foreign") &&
               finalAll.EventList.Where(entry => entry.Event is not null)
                   .All(entry => !entry.Event!.Tinted == (entry.Event.EventId != finalAll.DetailPane.SelectedEventId)),
            "inspection/filtering changed the recorded events, executed an operation or leaked foreign records");

        return "Action Log opens in the selected task-record workspace and from conversation activity with heading and task scope above Search (placeholder Action, actor, target or receipt), Task, Run and Attempt filters; initially expanded Event filters & grouping holds Actor / worker, Tool / app, Outcome and Time selectors, Group related events checkbox and X-marked Clear filters; the narrower event list sits left of the selected event detail pane with bold action, smaller actor/time/attempt line, right-hand state badge and tinted selected row; grouped operations show group name, event count and right/down chevron with indented visible children when expanded; Previous/Next chevrons flank page count at the bottom; a shield-question pending approval strip with Open pending approval at its right stays above the list even when filters exclude that event and opens the held record without executing it; empty results state No matching events; inspection and filtering are read-only, principal-scoped and never execute an operation";
    }

    private async Task<string> ActionLogDetailsEvidenceAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var now = DateTimeOffset.UtcNow;
        async Task<ActionLogView> RecordDetail(string eventId, string eventState, string outcome, string stateBadge,
            bool pendingApproval = false, bool reconciliationRequired = false, string? action = null,
            string input = "Input value", string output = "Output value", string expected = "expected-r1",
            string resulting = "resulting-r2", string requestId = "request-77", string planStep = "plan-step-3",
            string? detailText = null, string? publicExplanation = null, string? calloutMessage = null,
            string? calloutAction = null, string? calloutIcon = null)
        {
            return await rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
                eventId, "task-log-details", "conv-log-details", action ?? "files." + eventState,
                "actor-maya", "Files", outcome, "run-11", "attempt-1", "doc-11",
                "receipt-50" + eventId[^1], StateBadge: stateBadge, At: now,
                PendingApproval: pendingApproval, DetailText: detailText ?? $"Detail for {eventId}.",
                EventState: eventState, Input: input, Output: output, ExpectedRevision: expected,
                ResultingRevision: resulting, RequestId: requestId, PlanStep: planStep,
                PublicEvidenceExplanation: publicExplanation ?? "Public execution evidence for " + eventId + ".",
                ReconciliationRequired: reconciliationRequired,
                ApprovalOrReconciliationCallout: calloutMessage,
                CalloutActionLabel: calloutAction, CalloutActionIcon: calloutIcon), owner).ConfigureAwait(false);
        }

        _ = await RecordDetail("det-1", "completed", "succeeded", "Completed", action: "files.write",
            input: "draft input", output: "written output", expected: "rev-1", resulting: "rev-2",
            detailText: "Detailed public event evidence for files.write.",
            publicExplanation: "Public evidence explanation for the completed write.").ConfigureAwait(false);
        _ = await RecordDetail("det-2", "planned", "planned", "Planned",
            input: "", output: "", expected: "", resulting: "").ConfigureAwait(false);
        _ = await RecordDetail("det-3", "admitted", "admitted", "Admitted").ConfigureAwait(false);
        _ = await RecordDetail("det-4", "running", "running", "Running").ConfigureAwait(false);
        _ = await RecordDetail("det-5", "held", "pending", "Held", pendingApproval: true).ConfigureAwait(false);
        _ = await RecordDetail("det-6", "failed", "failed", "Failed").ConfigureAwait(false);
        _ = await RecordDetail("det-7", "cancelled", "cancelled", "Cancelled").ConfigureAwait(false);
        _ = await RecordDetail("det-8", "uncertain", "uncertain", "Uncertain",
            reconciliationRequired: true).ConfigureAwait(false);

        static void ExpectMarkers(ActionLogDetailPane pane, bool intentRecorded, string admissionLabel,
            bool admissionRecorded, string effectLabel, bool effectRecorded)
        {
            Expect(pane.EvidenceMarkers is not null && pane.EvidenceMarkers.Count == 3 &&
                   pane.EvidenceMarkers[0].MarkerId == "submitted-intent" &&
                   pane.EvidenceMarkers[0].Label == "Submitted intent" &&
                   pane.EvidenceMarkers[0].Recorded == intentRecorded &&
                   pane.EvidenceMarkers[0].Icon == (intentRecorded ? "check" : "circle-outline") &&
                   pane.EvidenceMarkers[0].Treatment == (intentRecorded ? "accent" : "muted") &&
                   pane.EvidenceMarkers[1].MarkerId == "admission" &&
                   pane.EvidenceMarkers[1].Label == admissionLabel &&
                   pane.EvidenceMarkers[1].Recorded == admissionRecorded &&
                   pane.EvidenceMarkers[1].Icon == (admissionRecorded ? "check" : "circle-outline") &&
                   pane.EvidenceMarkers[1].Treatment == (admissionRecorded ? "accent" : "muted") &&
                   pane.EvidenceMarkers[2].MarkerId == "effect" &&
                   pane.EvidenceMarkers[2].Label == effectLabel &&
                   pane.EvidenceMarkers[2].Recorded == effectRecorded &&
                   pane.EvidenceMarkers[2].Icon == (effectRecorded ? "check" : "circle-outline") &&
                   pane.EvidenceMarkers[2].Treatment == (effectRecorded ? "accent" : "muted"),
                "detail evidence markers did not expose the required recorded/pending labels, icons and non-colour treatment");
        }

        var log = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-details", SelectedEventId: "det-1", PageSize: 20), owner).ConfigureAwait(false);
        var detail = log.DetailPane;
        Expect(log.Pagination.TotalEventCount == 8 && detail.Position == "right-of-event-list" &&
               detail.Title == "Event details" && detail.SelectedEventId == "det-1" &&
               detail.Placeholder is null && detail.CardLayout == "wider-rounded-card" &&
               detail.ActionHeading == "files.write" && detail.ActionHeadingStyle == "heading" &&
               detail.PublicEvidenceExplanation == "Public evidence explanation for the completed write." &&
               detail.StateBadge == "Completed" && detail.Timestamp == now &&
               detail.EventIdentity == "det-1" &&
               detail.StateBadgePosition == "alongside-timestamp-and-event-identity" &&
               detail.DetailText == "Detailed public event evidence for files.write." &&
               detail.EventState == "completed" && detail.EventStateLabel == "Completed" &&
               detail.PropertyRowsLayout == "aligned-label-value" &&
               detail.ExposesPublicExecutionEvidence && !detail.IncludesPrivateModelReasoning &&
               !log.InspectionExecutedOperation && !log.FilteringExecutedOperation,
            "selected event detail card did not expose the wider rounded heading/explanation/state/timestamp/identity or public-only evidence boundary");
        ExpectMarkers(detail, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "Effect confirmed", effectRecorded: true);
        Expect(detail.PropertyRows is not null && detail.PropertyRows.Count == 9 &&
               detail.PropertyRows.Select(row => row.Label).SequenceEqual(
                   ["Task / run", "Actor / tool", "Target / range", "Input", "Output",
                    "Expected revision", "Resulting revision", "Request / plan step", "Receipt"],
                   StringComparer.Ordinal) &&
               detail.PropertyRows[0].Value == "task-log-details / run-11" &&
               detail.PropertyRows[1].Value == "actor-maya / Files" &&
               detail.PropertyRows[2].Value == "doc-11" &&
               detail.PropertyRows[3].Value == "draft input" &&
               detail.PropertyRows[4].Value == "written output" &&
               detail.PropertyRows[5].Value == "rev-1" &&
               detail.PropertyRows[6].Value == "rev-2" &&
               detail.PropertyRows[7].Value == "request-77 / plan-step-3" &&
               detail.PropertyRows[8].Value == "receipt-501",
            "aligned property rows did not identify Task/run, Actor/tool, Target/range, Input, Output, Expected/Resulting revision, Request/plan step and Receipt");
        Expect(detail.EvidenceInspectionActions is not null && detail.EvidenceInspectionActions.Count == 4 &&
               detail.EvidenceInspectionActions.Select(action => action.Label).SequenceEqual(
                   ["Inspect receipt", "Inspect revision diff", "Source & verification", "Open plan"],
                   StringComparer.Ordinal) &&
               detail.EvidenceInspectionActions.Select(action => action.Icon).SequenceEqual(
                   ["file", "comparison-arrows", "open-book", "list-checks"], StringComparer.Ordinal) &&
               detail.EvidenceInspectionActions.All(action => action.Enabled) &&
               detail.Callout is null,
            "evidence-inspection actions did not follow the property list or a non-pending event showed a callout");

        var planned = await rt.ActionLogs.OpenEventDetailsAsync("det-2", owner).ConfigureAwait(false);
        Expect(planned.SelectedEventId == "det-2" && planned.EventState == "planned" &&
               planned.EventStateLabel == "Planned" && planned.Callout is null &&
               planned.PropertyRows is not null && planned.PropertyRows[3].Value == "Not recorded" &&
               planned.PublicEvidenceExplanation == "Public execution evidence for det-2." &&
               !planned.IncludesPrivateModelReasoning,
            "planned event detail did not retain its distinct state, public-only boundary or unrecorded properties");
        ExpectMarkers(planned, intentRecorded: false, "Not admitted", admissionRecorded: false,
            "No confirmed effect", effectRecorded: false);

        var admitted = await rt.ActionLogs.OpenEventDetailsAsync("det-3", owner).ConfigureAwait(false);
        Expect(admitted.EventState == "admitted" && admitted.EventStateLabel == "Admitted",
            "admitted event state was not distinct");
        ExpectMarkers(admitted, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "No confirmed effect", effectRecorded: false);

        var running = await rt.ActionLogs.OpenEventDetailsAsync("det-4", owner).ConfigureAwait(false);
        Expect(running.EventState == "running" && running.EventStateLabel == "Running" &&
               running.Callout is null,
            "running event state was not distinct");
        ExpectMarkers(running, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "No confirmed effect", effectRecorded: false);

        var held = await rt.ActionLogs.OpenEventDetailsAsync("det-5", owner).ConfigureAwait(false);
        Expect(held.EventState == "held" && held.EventStateLabel == "Held" &&
               held.Callout is not null && held.Callout.CalloutId == "approval-callout" &&
               held.Callout.Kind == "approval" &&
               held.Callout.Placement == "beneath-evidence-actions" &&
               held.Callout.Message.Contains("held for exact approval", StringComparison.OrdinalIgnoreCase) &&
               held.Callout.Message.Contains("does not execute it", StringComparison.OrdinalIgnoreCase) &&
               held.Callout.ActionLabel == "Review this exact operation" &&
               held.Callout.ActionIcon == "shield-check" && !held.Callout.ExecutesOperation &&
               held.EvidenceInspectionActions is not null &&
               held.EvidenceInspectionActions.Count == 4,
            "held event did not place its approval callout beneath the evidence actions without executing");
        ExpectMarkers(held, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "No confirmed effect", effectRecorded: false);

        var failed = await rt.ActionLogs.OpenEventDetailsAsync("det-6", owner).ConfigureAwait(false);
        Expect(failed.EventState == "failed" && failed.EventStateLabel == "Failed",
            "failed event state was not distinct");
        ExpectMarkers(failed, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "Effect confirmed", effectRecorded: true);

        var cancelled = await rt.ActionLogs.OpenEventDetailsAsync("det-7", owner).ConfigureAwait(false);
        Expect(cancelled.EventState == "cancelled" && cancelled.EventStateLabel == "Cancelled",
            "cancelled event state was not distinct");
        ExpectMarkers(cancelled, intentRecorded: true, "Not admitted", admissionRecorded: false,
            "No confirmed effect", effectRecorded: false);

        var uncertain = await rt.ActionLogs.OpenEventDetailsAsync("det-8", owner).ConfigureAwait(false);
        Expect(uncertain.EventState == "uncertain" && uncertain.EventStateLabel == "Uncertain" &&
               uncertain.Callout is not null && uncertain.Callout.CalloutId == "reconciliation-callout" &&
               uncertain.Callout.Kind == "reconciliation" &&
               uncertain.Callout.Placement == "beneath-evidence-actions" &&
               uncertain.Callout.Message.Contains("uncertain", StringComparison.OrdinalIgnoreCase) &&
               uncertain.Callout.Message.Contains("reconcile", StringComparison.OrdinalIgnoreCase) &&
               uncertain.Callout.ActionLabel == "Reconcile before retry" &&
               uncertain.Callout.ActionIcon == "refresh" && !uncertain.Callout.ExecutesOperation,
            "uncertain event did not place its reconciliation callout beneath the evidence actions");
        ExpectMarkers(uncertain, intentRecorded: true, "Admission recorded", admissionRecorded: true,
            "Effect unknown", effectRecorded: false);

        var distinctStates = new[] { "completed", "planned", "admitted", "running", "held", "failed", "cancelled", "uncertain" };
        var distinctLabels = new[] { "Completed", "Planned", "Admitted", "Running", "Held", "Failed", "Cancelled", "Uncertain" };
        for (var i = 0; i < distinctStates.Length; i++)
        {
            var stateDetail = await rt.ActionLogs.OpenEventDetailsAsync($"det-{i + 1}", owner).ConfigureAwait(false);
            Expect(stateDetail.EventState == distinctStates[i] &&
                   stateDetail.EventStateLabel == distinctLabels[i] &&
                   distinctStates.Distinct(StringComparer.Ordinal).Count() == 8 &&
                   distinctLabels.Distinct(StringComparer.Ordinal).Count() == 8,
                $"event state {distinctStates[i]} did not remain distinct in the detail pane");
        }

        var noSelection = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-details", Search: "no-such-detail-event", PageSize: 20), owner).ConfigureAwait(false);
        Expect(noSelection.Empty && noSelection.DetailPane.SelectedEventId is null &&
               noSelection.DetailPane.Title == "Event details" &&
               noSelection.DetailPane.Placeholder == "Select an event from the filtered list." &&
               noSelection.DetailPane.CardLayout == "wider-rounded-card" &&
               noSelection.DetailPane.ActionHeading is null &&
               noSelection.DetailPane.PropertyRows is null &&
               noSelection.DetailPane.ExposesPublicExecutionEvidence &&
               !noSelection.DetailPane.IncludesPrivateModelReasoning,
            "no selected record did not ask the user to select an event from the filtered list");

        var afterDetails = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-details", PageSize: 20), owner).ConfigureAwait(false);
        Expect(afterDetails.Pagination.TotalEventCount == 8 &&
               !afterDetails.InspectionExecutedOperation && !afterDetails.FilteringExecutedOperation &&
               afterDetails.DetailPane.Callout is null,
            "inspection of event details changed the event count or executed an operation");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-action-detail-stranger",
            PrincipalKind.User, "Action Detail Stranger", "action-detail-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenEventDetailsAsync("det-1", stranger),
            "actionlog.event_not_found", "foreign event detail").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenEventDetailsAsync("det-missing", owner),
            "actionlog.event_not_found", "unknown event detail").ConfigureAwait(false);
        await ExpectV10Async(
            () => RecordDetail("det-invalid", "mystery", "succeeded", "Mystery"),
            "actionlog.event_state_invalid", "invalid event state").ConfigureAwait(false);

        return "The selected log event appears in a wider rounded Event details card beside the event list with action heading, smaller public-evidence explanation and state badge alongside timestamp and event identity; event detail text precedes three compact non-colour-only evidence markers for Submitted intent, Admission recorded/Not admitted and Effect confirmed/Effect unknown/No confirmed effect using checkmarks/accent for recorded stages and outlined-circle/muted icons for pending stages; aligned property rows identify Task/run, Actor/tool, Target/range, Input, Output, Expected revision, Resulting revision, Request/plan step and Receipt; Planned, admitted, running, held, completed, failed, cancelled and uncertain effects remain distinct; evidence-inspection actions follow the property list and approval or reconciliation callouts appear beneath those actions without executing; with no selected record Event details asks the user to select an event from the filtered list; the pane exposes only public execution evidence separately from private model reasoning";
    }

    private async Task<string> ActionLogReceiptDiffSourceAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var now = DateTimeOffset.UtcNow;
        async Task<ActionLogView> RecordEvidence(string eventId, string action, string actor, string outcome,
            string state, string badge, string target, string receipt, string expected, string resulting,
            string? input = "draft input", string? output = "saved output",
            string? requestId = "request-88", string? planStep = "plan-step-4",
            string? inputReference = "input-ref-44", string? verification = "Checked against current plan and saved artifact.",
            string? savedArtifactRevision = null, bool savedArtifactConfirmed = false,
            string? expectedSourceRevision = null, string? resultingSavedRevision = null,
            string? operationRecord = null)
        {
            return await rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
                eventId, "task-log-evidence", "conv-log-evidence", action, actor, "Files", outcome,
                "run-21", "attempt-1", target, receipt, StateBadge: badge, At: now,
                DetailText: "Detail for " + eventId + ".", EventState: state,
                Input: input, Output: output, ExpectedRevision: expected, ResultingRevision: resulting,
                RequestId: requestId, PlanStep: planStep,
                PublicEvidenceExplanation: "Public evidence for " + eventId + ".",
                SavedArtifactRevision: savedArtifactRevision,
                SavedArtifactConfirmed: savedArtifactConfirmed,
                ExpectedSourceRevision: expectedSourceRevision,
                ResultingSavedRevision: resultingSavedRevision,
                InputReference: inputReference, VerificationSummary: verification,
                OperationRecord: operationRecord), owner).ConfigureAwait(false);
        }

        _ = await RecordEvidence("ev-artifact", "files.write", "actor-maya", "succeeded", "completed",
            "Completed", "doc-21", "receipt-901", "rev-1", "rev-2",
            savedArtifactRevision: "saved-r9", savedArtifactConfirmed: true,
            expectedSourceRevision: "source-r4", resultingSavedRevision: "saved-r9",
            operationRecord: "operation_id: op-901\naction: files.write\nactor: actor-maya\ntool: Files\nreceipt: receipt-901\nexpected_revision: rev-1\nresulting_revision: rev-2").ConfigureAwait(false);
        _ = await RecordEvidence("ev-noartifact", "files.delete", "actor-liam", "failed", "failed",
            "Failed", "doc-22", "receipt-902", "rev-5", "rev-6",
            input: "delete request", output: "", requestId: "request-89", planStep: "plan-step-5",
            inputReference: "input-ref-45", verification: "No artifact was saved; operation failed.").ConfigureAwait(false);
        _ = await RecordEvidence("ev-unconfirmed-artifact", "files.rename", "actor-noah", "uncertain", "uncertain",
            "Uncertain", "doc-23", "receipt-903", "rev-7", "rev-8",
            requestId: "request-90", planStep: "plan-step-6", inputReference: "input-ref-46",
            verification: "Saved artifact revision exists but has not been confirmed.",
            savedArtifactRevision: "saved-r10", savedArtifactConfirmed: false).ConfigureAwait(false);

        var log = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-evidence", SelectedEventId: "ev-artifact", PageSize: 20), owner).ConfigureAwait(false);
        var card = log.DetailPane;
        Expect(log.Pagination.TotalEventCount == 3 &&
               card.EvidenceInspectionActions is not null &&
               card.EvidenceInspectionActions.Select(action => action.Label).SequenceEqual(
                   ["Inspect receipt", "Inspect revision diff", "Source & verification",
                    "Open saved output", "Open plan"], StringComparer.Ordinal) &&
               card.EvidenceInspectionActions.Select(action => action.Icon).SequenceEqual(
                   ["file", "comparison-arrows", "open-book", "file", "list-checks"], StringComparer.Ordinal) &&
               card.EvidenceInspectionActions.All(action => action.Enabled),
            "artifact event did not place Inspect receipt, Inspect revision diff, Source & verification, Open saved output and Open plan below the property rows");

        var receipt = await rt.ActionLogs.OpenReceiptDrawerAsync("ev-artifact", owner).ConfigureAwait(false);
        Expect(receipt.DrawerOpen && receipt.Title == "Operation receipt" &&
               receipt.TitleBar == "shared" && receipt.CloseIcon == "x" &&
               receipt.ClosePosition == "upper-right" &&
               receipt.CloseAction == new AssumptionActionView("close-evidence-drawer", "Close", "x", true, true) &&
               receipt.OperationRecord.Font == "monospace" &&
               receipt.OperationRecord.Scrollable && receipt.OperationRecord.Attributable &&
               receipt.OperationRecord.Content.Contains("operation_id: op-901", StringComparison.Ordinal) &&
               receipt.OperationRecord.Content.Contains("files.write", StringComparison.Ordinal) &&
               receipt.OperationRecord.Content.Contains("actor-maya", StringComparison.Ordinal) &&
               receipt.OperationRecord.Content.Contains("receipt-901", StringComparison.Ordinal) &&
               receipt.HistoricalEffectState == "completed" && receipt.EffectSucceeded &&
               !receipt.ReExecutedOperation && !receipt.CurrentPlanDescriptionAloneConfirmsEffect &&
               receipt.Message.Contains("does not re-execute", StringComparison.OrdinalIgnoreCase),
            "Inspect receipt did not open an Operation receipt drawer with attributable scrollable monospace record and shared Close chrome");

        var diff = await rt.ActionLogs.OpenRevisionDiffAsync("ev-artifact", owner).ConfigureAwait(false);
        Expect(diff.DrawerOpen && diff.Title == "Revision comparison" &&
               diff.TitleBar == "shared" && diff.CloseIcon == "x" &&
               diff.ClosePosition == "upper-right" &&
               diff.CloseAction == new AssumptionActionView("close-evidence-drawer", "Close", "x", true, true) &&
               diff.ExpectedRevisionIdentifier == "rev-1" &&
               diff.ResultingRevisionIdentifier == "rev-2" &&
               diff.ExpectedRevisionPosition == "first" &&
               diff.ResultingRevisionPosition == "second" &&
               diff.PanelPairing == "paired-expected-resulting" &&
               diff.ConfirmedArtifactExists && diff.NoConfirmedArtifactCallout is null &&
               diff.ExpectedSourcePanel is not null &&
               diff.ExpectedSourcePanel.Label == "Expected source revision" &&
               diff.ExpectedSourcePanel.Revision == "source-r4" &&
               diff.ExpectedSourcePanel.ConfirmedArtifact &&
               diff.ResultingSavedPanel is not null &&
               diff.ResultingSavedPanel.Label == "Resulting saved revision" &&
               diff.ResultingSavedPanel.Revision == "saved-r9" &&
               diff.ResultingSavedPanel.ConfirmedArtifact &&
               diff.HistoricalEffectState == "completed" && diff.EffectSucceeded &&
               !diff.ReExecutedOperation && !diff.CurrentPlanDescriptionAloneConfirmsEffect,
            "Inspect revision diff did not open expected/resulting identifiers first and paired Expected source/Resulting saved panels with shared Close chrome");

        var source = await rt.ActionLogs.OpenSourceVerificationAsync("ev-artifact", owner).ConfigureAwait(false);
        Expect(source.DrawerOpen && source.Title == "Source & verification" &&
               source.TitleBar == "shared" && source.CloseIcon == "x" &&
               source.ClosePosition == "upper-right" &&
               source.CloseAction == new AssumptionActionView("close-evidence-drawer", "Close", "x", true, true) &&
               source.Rows.Count == 5 &&
               source.Rows.Select(row => row.Label).SequenceEqual(
                   ["Request", "Plan step", "Input reference", "Target / range", "Verification"],
                   StringComparer.Ordinal) &&
               source.Rows[0].Value == "request-88" &&
               source.Rows[1].Value == "plan-step-4" &&
               source.Rows[2].Value == "input-ref-44" &&
               source.Rows[3].Value == "doc-21" &&
               source.Rows[4].Value == "Checked against current plan and saved artifact." &&
               source.NavigationPlacement == "below-rows" &&
               source.NavigationStyle == "canonical-plan-output" &&
               source.NavigationActions.Count == 2 &&
               source.NavigationActions[0].ActionId == "open-plan" &&
               source.NavigationActions[0].Label == "Open plan" &&
               source.NavigationActions[0].Icon == "list-checks" &&
               source.NavigationActions[0].Enabled &&
               source.NavigationActions[1].ActionId == "open-saved-output" &&
               source.NavigationActions[1].Label == "Open saved output" &&
               source.NavigationActions[1].Icon == "file" &&
               source.NavigationActions[1].Enabled &&
               source.HistoricalEffectState == "completed" && source.EffectSucceeded &&
               !source.ReExecutedOperation && !source.CurrentPlanDescriptionAloneConfirmsEffect,
            "Source & verification did not open request/plan-step/input-reference/target-range/verification rows with canonical plan/output navigation and shared Close chrome");

        var noArtifactLog = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-evidence", SelectedEventId: "ev-noartifact", PageSize: 20), owner).ConfigureAwait(false);
        Expect(noArtifactLog.DetailPane.EvidenceInspectionActions is not null &&
               noArtifactLog.DetailPane.EvidenceInspectionActions.Select(action => action.Label).SequenceEqual(
                   ["Inspect receipt", "Inspect revision diff", "Source & verification", "Open plan"],
                   StringComparer.Ordinal),
            "Open saved output appeared without an attached saved artifact revision");
        var noArtifactReceipt = await rt.ActionLogs.OpenReceiptDrawerAsync("ev-noartifact", owner).ConfigureAwait(false);
        Expect(noArtifactReceipt.OperationRecord.Font == "monospace" &&
               noArtifactReceipt.OperationRecord.Content.Contains("operation_id: ev-noartifact", StringComparison.Ordinal) &&
               noArtifactReceipt.OperationRecord.Content.Contains("action: files.delete", StringComparison.Ordinal) &&
               noArtifactReceipt.OperationRecord.Content.Contains("actor: actor-liam", StringComparison.Ordinal) &&
               noArtifactReceipt.OperationRecord.Content.Contains("receipt: receipt-902", StringComparison.Ordinal) &&
               noArtifactReceipt.HistoricalEffectState == "failed" &&
               !noArtifactReceipt.EffectSucceeded && !noArtifactReceipt.ReExecutedOperation,
            "failed event receipt did not record its attributable default operation record or falsely became a successful effect");
        var noArtifactDiff = await rt.ActionLogs.OpenRevisionDiffAsync("ev-noartifact", owner).ConfigureAwait(false);
        Expect(noArtifactDiff.ExpectedRevisionIdentifier == "rev-5" &&
               noArtifactDiff.ResultingRevisionIdentifier == "rev-6" &&
               noArtifactDiff.PanelPairing == "none" &&
               !noArtifactDiff.ConfirmedArtifactExists &&
               noArtifactDiff.ExpectedSourcePanel is null && noArtifactDiff.ResultingSavedPanel is null &&
               noArtifactDiff.NoConfirmedArtifactCallout is not null &&
               noArtifactDiff.NoConfirmedArtifactCallout.Contains("No confirmed artifact diff", StringComparison.OrdinalIgnoreCase) &&
               noArtifactDiff.NoConfirmedArtifactCallout.Contains("no saved comparison is available", StringComparison.OrdinalIgnoreCase) &&
               noArtifactDiff.HistoricalEffectState == "failed" &&
               !noArtifactDiff.EffectSucceeded && !noArtifactDiff.ReExecutedOperation &&
               !noArtifactDiff.CurrentPlanDescriptionAloneConfirmsEffect,
            "revision comparison without a confirmed artifact did not show its callout or turned historical failure into success");
        var noArtifactSource = await rt.ActionLogs.OpenSourceVerificationAsync("ev-noartifact", owner).ConfigureAwait(false);
        Expect(noArtifactSource.Rows[0].Value == "request-89" &&
               noArtifactSource.Rows[1].Value == "plan-step-5" &&
               noArtifactSource.Rows[2].Value == "input-ref-45" &&
               noArtifactSource.Rows[3].Value == "doc-22" &&
               noArtifactSource.Rows[4].Value == "No artifact was saved; operation failed." &&
               noArtifactSource.NavigationActions[0].Enabled &&
               !noArtifactSource.NavigationActions[1].Enabled &&
               noArtifactSource.HistoricalEffectState == "failed" &&
               !noArtifactSource.EffectSucceeded &&
               !noArtifactSource.ReExecutedOperation &&
               !noArtifactSource.CurrentPlanDescriptionAloneConfirmsEffect,
            "Source & verification for a failed event without artifact did not preserve its historical state or canonical navigation availability");

        var unconfirmedLog = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-evidence", SelectedEventId: "ev-unconfirmed-artifact", PageSize: 20), owner).ConfigureAwait(false);
        Expect(unconfirmedLog.DetailPane.EvidenceInspectionActions is not null &&
               unconfirmedLog.DetailPane.EvidenceInspectionActions.Any(action => action.Label == "Open saved output"),
            "Open saved output did not appear for an attached unconfirmed saved artifact revision");
        var unconfirmedDiff = await rt.ActionLogs.OpenRevisionDiffAsync("ev-unconfirmed-artifact", owner).ConfigureAwait(false);
        Expect(!unconfirmedDiff.ConfirmedArtifactExists &&
               unconfirmedDiff.ExpectedSourcePanel is null && unconfirmedDiff.ResultingSavedPanel is null &&
               unconfirmedDiff.NoConfirmedArtifactCallout is not null &&
               unconfirmedDiff.NoConfirmedArtifactCallout.Contains("No confirmed artifact diff", StringComparison.OrdinalIgnoreCase),
            "an unconfirmed saved artifact erroneously produced paired comparison panels");

        var closed = await rt.ActionLogs.CloseEvidenceDrawerAsync("ev-noartifact", owner).ConfigureAwait(false);
        Expect(!closed.DrawerOpen && closed.TitleBar == "shared" &&
               closed.CloseIcon == "x" && closed.ClosePosition == "upper-right" &&
               closed.CloseAction == new AssumptionActionView("close-evidence-drawer", "Close", "x", true, true) &&
               closed.EventId == "ev-noartifact" && closed.TaskId == "task-log-evidence" &&
               closed.SelectedEventDetails.SelectedEventId == "ev-noartifact" &&
               closed.SelectedEventDetails.EventState == "failed" &&
               closed.SelectedEventDetails.EventStateLabel == "Failed" &&
               !closed.ReExecutedOperation &&
               closed.Message.Contains("remain intact", StringComparison.OrdinalIgnoreCase),
            "closing the evidence drawer lost the selected event or changed its recorded state");

        var after = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-evidence", PageSize: 20), owner).ConfigureAwait(false);
        Expect(after.Pagination.TotalEventCount == 3 &&
               !after.InspectionExecutedOperation && !after.FilteringExecutedOperation &&
               after.EventList.All(entry => entry.Event is null ||
                   entry.Event.EventId is not ("ev-artifact" or "ev-noartifact" or "ev-unconfirmed-artifact") ||
                   entry.Event.EventId == "ev-artifact" && entry.Event.StateBadge == "Completed" ||
                   entry.Event.EventId == "ev-noartifact" && entry.Event.StateBadge == "Failed" ||
                   entry.Event.EventId == "ev-unconfirmed-artifact" && entry.Event.StateBadge == "Uncertain"),
            "opening receipt/diff/source evidence or closing the drawer executed an operation or changed recorded states");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-action-evidence-stranger",
            PrincipalKind.User, "Action Evidence Stranger", "action-evidence-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenReceiptDrawerAsync("ev-artifact", stranger),
            "actionlog.event_not_found", "foreign receipt drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenRevisionDiffAsync("ev-artifact", stranger),
            "actionlog.event_not_found", "foreign revision diff").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenSourceVerificationAsync("ev-artifact", stranger),
            "actionlog.event_not_found", "foreign source verification").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.CloseEvidenceDrawerAsync("ev-artifact", stranger),
            "actionlog.event_not_found", "foreign close evidence drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenReceiptDrawerAsync("ev-missing", owner),
            "actionlog.event_not_found", "unknown receipt drawer").ConfigureAwait(false);

        return "Below event property rows the action row starts with file-marked Inspect receipt, comparison-arrows Inspect revision diff and open-book Source & verification; Open saved output appears only when a saved artifact revision is attached, and list-checks Open plan remains beside the evidence actions; Inspect receipt opens an Operation receipt drawer with an attributable scrollable monospace operation record; Inspect revision diff opens Revision comparison with expected then resulting revision identifiers followed by paired Expected source revision and Resulting saved revision panels only when a confirmed artifact exists, otherwise a No confirmed artifact diff callout explains no saved comparison is available; Source & verification opens Request, Plan step, Input reference, Target / range and Verification rows with canonical plan/output navigation below; all drawers share a title bar and X-marked Close at the upper right and closing leaves the selected event intact; opening evidence never re-executes the action and historical evidence cannot become a successful effect merely because the current plan describes one; foreign or unknown events return neutral event-not-found";
    }

    private async Task<string> ActionLogExactPendingApprovalsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var now = DateTimeOffset.UtcNow;
        async Task<ActionLogView> RecordPending(string eventId, string action, string outcome, string badge,
            string target, string receipt, string state, string targetAudience, string inputRevision,
            string scope, bool pending = true) =>
            await rt.ActionLogs.RecordAsync(new ActionLogEventRequest(
                eventId, "task-log-pending", "conv-log-pending", action, "actor-maya", "Files", outcome,
                "run-pending", "attempt-1", target, receipt, StateBadge: badge, At: now,
                DetailText: "Held operation details for " + eventId + ".", EventState: state,
                Input: "draft input", Output: "requested output", ExpectedRevision: "expected-r1",
                ResultingRevision: "resulting-r2", RequestId: "request-pending", PlanStep: "plan-step-7",
                PublicEvidenceExplanation: "Public evidence for " + eventId + ".",
                PendingApproval: pending, ApprovalTargetAudience: targetAudience,
                InputRevision: inputRevision, ApprovalScope: scope), owner).ConfigureAwait(false);

        _ = await RecordPending("pend-1", "files.publish", "pending", "Held", "doc-pending", "receipt-777",
            "held", "audience:reviewers", "input-r4", "project:finance").ConfigureAwait(false);
        _ = await RecordPending("pend-2", "files.delete", "pending", "Held", "doc-other", "receipt-778",
            "held", "audience:security", "input-r9", "project:finance").ConfigureAwait(false);
        _ = await RecordPending("pend-decline", "files.rename", "pending", "Held", "doc-legal", "receipt-779",
            "held", "audience:legal", "input-r7", "project:legal").ConfigureAwait(false);
        _ = await RecordPending("plain-1", "files.write", "succeeded", "Completed", "doc-plain", "receipt-780",
            "completed", "audience:none", "input-r0", "project:finance", pending: false).ConfigureAwait(false);

        var filtered = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-pending", Search: "no-such-pending-event", PageSize: 20), owner).ConfigureAwait(false);
        var filteredStrip = filtered.PendingApprovalStrip;
        Expect(filtered.Empty && filteredStrip.Visible &&
               filteredStrip.Position == "above-event-list" &&
               filteredStrip.AttentionIcon == "shield-question" &&
               filteredStrip.PendingApprovalEventId == "pend-1" &&
               filteredStrip.ActionPosition == "right" &&
               filteredStrip.OpenAction.ActionId == "open-pending-approval" &&
               filteredStrip.OpenAction.Label == "Open pending approval" &&
               filteredStrip.OpenAction.Enabled &&
               filteredStrip.RouteKind == "second-route-to-same-record" &&
               filteredStrip.SecondRouteToSameRecord,
            "pending-approval strip did not provide a second route to the same held record when filters hid that event");

        var log = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-pending", SelectedEventId: "pend-1", PageSize: 20), owner).ConfigureAwait(false);
        var callout = log.DetailPane.Callout;
        Expect(log.Pagination.TotalEventCount == 4 &&
               callout is not null && callout.CalloutId == "approval-callout" &&
               callout.Kind == "approval" &&
               callout.Placement == "beneath-evidence-actions" &&
               callout.Title == "Review this exact operation" &&
               callout.Message.Contains("held for exact approval", StringComparison.OrdinalIgnoreCase) &&
               callout.ActionLabel == "Review this exact operation" &&
               callout.ActionIcon == "shield-check" &&
               callout.ButtonLabel == "Review pending approval" &&
               callout.ButtonFilled && !callout.ButtonSecondary &&
               !callout.ExecutesOperation &&
               log.DetailPane.EvidenceInspectionActions is not null &&
               log.DetailPane.EvidenceInspectionActions.Count == 4,
            "held operation did not add the Review this exact operation callout with filled shield-check Review pending approval button below evidence actions");

        var drawer = await rt.ActionLogs.OpenPendingApprovalDrawerAsync("pend-1", owner).ConfigureAwait(false);
        Expect(drawer.DrawerOpen && drawer.Title == "Review pending operation" &&
               drawer.PanelLocation == "right" && drawer.CloseIcon == "x" &&
               drawer.ClosePosition == "header" &&
               drawer.CloseAction == new AssumptionActionView("close-pending-approval-drawer", "Close", "x", true, true) &&
               drawer.PropertyRows.Count == 6 &&
               drawer.PropertyRows.Select(row => row.Label).SequenceEqual(
                   ["Exact event", "Action", "Target / audience", "Input revision", "Scope", "Current state"],
                   StringComparer.Ordinal) &&
               drawer.PropertyRows[0].Value == "pend-1" &&
               drawer.PropertyRows[1].Value == "files.publish" &&
               drawer.PropertyRows[2].Value == "audience:reviewers" &&
               drawer.PropertyRows[3].Value == "input-r4" &&
               drawer.PropertyRows[4].Value == "project:finance" &&
               drawer.PropertyRows[5].Value == "Held" &&
               drawer.Explanation.Contains("changed target or revision needs a new review", StringComparison.OrdinalIgnoreCase) &&
               drawer.Actions.Count == 2 &&
               drawer.Actions[0] == new AssumptionActionView("approve-operation", "Approve this operation", "check", true, false) &&
               drawer.Actions[1] == new AssumptionActionView("decline-operation", "Decline", "x", true, true) &&
               drawer.Held && drawer.ActionsAvailable && drawer.ApprovalState == "pending" &&
               drawer.CurrentState == "Held" && !drawer.AdmissionRecorded && !drawer.EffectCompleted &&
               !drawer.CancelledBeforeExecution &&
               !drawer.HistoricalApprovalsInspectable &&
               !drawer.HistoricalApprovalReusableForAnotherTargetOrRevision &&
               drawer.ApprovalHistory.Count == 0 &&
               drawer.Message.Contains("approving records admission", StringComparison.OrdinalIgnoreCase),
            "Review pending operation drawer did not expose right-side header Close, distinct exact property rows, changed-condition explanation and held-only Approve/Decline actions");

        await ExpectV10Async(
            () => rt.ActionLogs.ApproveOperationAsync("pend-1",
                new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r5", "project:finance"), owner),
            "actionlog.exact_approval_changed", "approving after input revision changed").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.ApproveOperationAsync("pend-1",
                new ActionLogApprovalDecisionRequest("audience:other", "input-r4", "project:finance"), owner),
            "actionlog.exact_approval_changed", "approving after target audience changed").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.DeclineOperationAsync("pend-1",
                new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r4", "project:other"), owner),
            "actionlog.exact_approval_changed", "declining after scope changed").ConfigureAwait(false);
        var stillHeld = await rt.ActionLogs.OpenPendingApprovalDrawerAsync("pend-1", owner).ConfigureAwait(false);
        Expect(stillHeld.Held && stillHeld.ApprovalState == "pending" &&
               stillHeld.ApprovalHistory.Count == 0 && stillHeld.ActionsAvailable,
            "failed changed-condition review mutated the held operation or made its actions unavailable");

        var approved = await rt.ActionLogs.ApproveOperationAsync("pend-1",
            new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r4", "project:finance"),
            owner).ConfigureAwait(false);
        Expect(!approved.Held && !approved.ActionsAvailable &&
               approved.ApprovalState == "approved" && approved.AdmissionRecorded &&
               !approved.EffectCompleted && !approved.CancelledBeforeExecution &&
               approved.CurrentState.Contains("Held", StringComparison.Ordinal) &&
               approved.CurrentState.Contains("admission recorded", StringComparison.OrdinalIgnoreCase) &&
               approved.CurrentState.Contains("not marked Completed", StringComparison.Ordinal) &&
               approved.Actions.Count == 2 && approved.Actions.All(action => !action.Enabled) &&
               approved.HistoricalApprovalsInspectable &&
               !approved.HistoricalApprovalReusableForAnotherTargetOrRevision &&
               approved.ApprovalHistory.Count == 1 &&
               approved.ApprovalHistory[0].Decision == "approved" &&
               approved.ApprovalHistory[0].Actor == owner.Principal.PrincipalId &&
               approved.ApprovalHistory[0].TargetAudience == "audience:reviewers" &&
               approved.ApprovalHistory[0].InputRevision == "input-r4" &&
               approved.ApprovalHistory[0].Scope == "project:finance" &&
               approved.ApprovalHistory[0].AdmissionRecorded &&
               !approved.ApprovalHistory[0].CancelledBeforeExecution &&
               !approved.ApprovalHistory[0].EffectCompleted &&
               approved.ApprovalHistory[0].HistoricalEvidence &&
               !approved.ApprovalHistory[0].ReusableForAnotherTargetOrRevision &&
               approved.Message.Contains("Admission recorded", StringComparison.OrdinalIgnoreCase) &&
               approved.Message.Contains("not marked Completed", StringComparison.Ordinal),
            "Approve this operation did not record admission while keeping the held effect uncompleted, disabling actions and retaining historical evidence");

        var approvedDetail = await rt.ActionLogs.OpenEventDetailsAsync("pend-1", owner).ConfigureAwait(false);
        Expect(approvedDetail.EventState == "held" && approvedDetail.EventStateLabel == "Held" &&
               approvedDetail.StateBadge == "Held" &&
               approvedDetail.ApprovalState == "approved" &&
               (approvedDetail.ApprovalStateLabel ?? string.Empty).Contains("admission", StringComparison.OrdinalIgnoreCase) &&
               (approvedDetail.ApprovalStateLabel ?? string.Empty).Contains("not completed", StringComparison.OrdinalIgnoreCase) &&
               approvedDetail.Callout is null,
            "approval prematurely changed the event out of Held or lost its separate approval state");
        await ExpectV10Async(
            () => rt.ActionLogs.ApproveOperationAsync("pend-1",
                new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r4", "project:finance"), owner),
            "actionlog.operation_not_held", "reusing a historical approval").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.DeclineOperationAsync("pend-1",
                new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r4", "project:finance"), owner),
            "actionlog.operation_not_held", "declining after approval").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.ActionLogs.ApproveOperationAsync("pend-2",
                new ActionLogApprovalDecisionRequest("audience:reviewers", "input-r4", "project:finance"), owner),
            "actionlog.exact_approval_changed", "reusing approval for another target or revision").ConfigureAwait(false);
        var approvedOther = await rt.ActionLogs.ApproveOperationAsync("pend-2",
            new ActionLogApprovalDecisionRequest("audience:security", "input-r9", "project:finance"),
            owner).ConfigureAwait(false);
        Expect(approvedOther.ApprovalHistory.Count == 1 &&
               approvedOther.ApprovalHistory[0].DecisionId == "approval-pend-2-1" &&
               approvedOther.ApprovalHistory[0].TargetAudience == "audience:security" &&
               approvedOther.ApprovalHistory[0].InputRevision == "input-r9" &&
               approvedOther.AdmissionRecorded && !approvedOther.EffectCompleted,
            "a second held operation did not require its own exact approval identity and evidence");

        var declined = await rt.ActionLogs.DeclineOperationAsync("pend-decline",
            new ActionLogApprovalDecisionRequest("audience:legal", "input-r7", "project:legal"),
            owner).ConfigureAwait(false);
        Expect(!declined.Held && !declined.ActionsAvailable &&
               declined.ApprovalState == "declined" && !declined.AdmissionRecorded &&
               declined.CancelledBeforeExecution && !declined.EffectCompleted &&
               declined.CurrentState == "Cancelled before execution" &&
               declined.Actions.Count == 2 && declined.Actions.All(action => !action.Enabled) &&
               declined.HistoricalApprovalsInspectable &&
               declined.ApprovalHistory.Count == 1 &&
               declined.ApprovalHistory[0].Decision == "declined" &&
               !declined.ApprovalHistory[0].AdmissionRecorded &&
               declined.ApprovalHistory[0].CancelledBeforeExecution &&
               !declined.ApprovalHistory[0].EffectCompleted &&
               declined.ApprovalHistory[0].HistoricalEvidence &&
               !declined.ApprovalHistory[0].ReusableForAnotherTargetOrRevision &&
               declined.Message.Contains("cancelled before execution", StringComparison.OrdinalIgnoreCase),
            "Decline did not record cancellation before execution with disabled actions and historical evidence");
        var declinedDetail = await rt.ActionLogs.OpenEventDetailsAsync("pend-decline", owner).ConfigureAwait(false);
        Expect(declinedDetail.EventState == "cancelled" &&
               declinedDetail.EventStateLabel == "Cancelled" &&
               declinedDetail.StateBadge == "Cancelled" &&
               declinedDetail.ApprovalState == "declined" &&
               declinedDetail.Callout is null,
            "declining did not leave the event cancelled before execution with historical approval state");

        var historical = await rt.ActionLogs.OpenPendingApprovalDrawerAsync("pend-1", owner).ConfigureAwait(false);
        Expect(historical.DrawerOpen && !historical.Held && !historical.ActionsAvailable &&
               historical.ApprovalHistory.Count == 1 &&
               historical.ApprovalHistory[0].Decision == "approved" &&
               historical.HistoricalApprovalsInspectable,
            "historical approval evidence was not reopenable and inspectable after approval");

        await ExpectV10Async(
            () => rt.ActionLogs.OpenPendingApprovalDrawerAsync("plain-1", owner),
            "actionlog.no_pending_approval", "reviewing an event without an approval record").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenPendingApprovalAsync("task-log-pending", owner),
            "actionlog.no_pending_approval", "opening pending approval when all decisions are historical").ConfigureAwait(false);
        var finalLog = await rt.ActionLogs.OpenAsync(new ActionLogOpenRequest(
            "task-log-pending", PageSize: 20), owner).ConfigureAwait(false);
        Expect(finalLog.Pagination.TotalEventCount == 4 &&
               !finalLog.PendingApprovalStrip.Visible &&
               finalLog.PendingApprovalStrip.PendingApprovalEventId is null &&
               finalLog.EventList.Any(entry => entry.Event?.EventId == "pend-1" &&
                   entry.Event.StateBadge == "Held") &&
               finalLog.EventList.Any(entry => entry.Event?.EventId == "pend-decline" &&
                   entry.Event.StateBadge == "Cancelled") &&
               !finalLog.InspectionExecutedOperation && !finalLog.FilteringExecutedOperation,
            "final log lost historical event states or kept the pending strip after decisions");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-pending-approval-stranger",
            PrincipalKind.User, "Pending Approval Stranger", "pending-approval-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenPendingApprovalDrawerAsync("pend-1", stranger),
            "actionlog.event_not_found", "foreign pending approval drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.ApproveOperationAsync("pend-2",
                new ActionLogApprovalDecisionRequest("audience:security", "input-r9", "project:finance"), stranger),
            "actionlog.event_not_found", "foreign approval decision").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.DeclineOperationAsync("pend-decline",
                new ActionLogApprovalDecisionRequest("audience:legal", "input-r7", "project:legal"), stranger),
            "actionlog.event_not_found", "foreign decline decision").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ActionLogs.OpenPendingApprovalDrawerAsync("pend-missing", owner),
            "actionlog.event_not_found", "unknown pending approval drawer").ConfigureAwait(false);

        return "A held operation adds a Review this exact operation callout beneath the detail pane's evidence actions with a brief held-state explanation and filled shield-check Review pending approval button; the pending-approval strip above the event list is a second route to the same record even when filters hide it; Review opens a right-side Review pending operation drawer with X Close in the header and distinct rows for Exact event, Action, Target / audience, Input revision, Scope and Current state plus an explanation that a changed target or revision needs a new review; filled check-marked Approve this operation and secondary X-marked Decline appear together and are enabled only while held; approval records admission without marking the effect Completed; decline records cancellation before execution; historical approvals remain inspectable evidence and cannot be reused for another target or revision; foreign or unknown events return neutral event-not-found";
    }

    private async Task<string> ContextCompactionRetainedRecordsAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var created = await rt.ContextCompactions.CreateAsync(new ContextCompactionCreateRequest(
            "conv-compaction", CurrentCycleStrategy: "Cumulative", FuturePolicyStrategy: "Cumulative",
            ActiveContextRevision: "ctx-r5", CandidateRevision: "candidate-r7", CandidateState: "ready",
            SourceCut: "cut-9", AuditReceipt: null, AuditStale: false), owner).ConfigureAwait(false);
        Expect(created.Workspace == "settings-layout" && created.Layout == "settings-context-compaction" &&
               created.Header.Title == "Context compaction" &&
               created.Header.CurrentConversationId == "conv-compaction" &&
               created.Header.PolicyRevision == "policy-r1" &&
               created.Header.Subtitle.Contains("conv-compaction", StringComparison.Ordinal) &&
               created.Header.Subtitle.Contains("policy-r1", StringComparison.Ordinal) &&
               created.Header.SubtitlePlacement == "beneath-title" &&
               created.Strategy.SectionId == "strategy" && created.Strategy.Heading == "Strategy" &&
               created.Strategy.Rows.Count == 3 &&
               created.Strategy.Rows.Select(row => row.Name).SequenceEqual(
                   ["Cumulative", "Summary", "Disabled"], StringComparer.Ordinal) &&
               created.Strategy.Rows[0].IsDefault && created.Strategy.Rows[0].DefaultLabel == "Default" &&
               !created.Strategy.Rows[1].IsDefault && created.Strategy.Rows[1].DefaultLabel is null &&
               !created.Strategy.Rows[2].IsDefault && created.Strategy.Rows[2].DefaultLabel is null &&
               created.Strategy.Rows.All(row => !string.IsNullOrWhiteSpace(row.Explanation)) &&
               created.Strategy.Rows.All(row => row.RadioPosition == "left" &&
                   row.TextPosition == "right" && row.NameStyle == "bold") &&
               created.Strategy.Rows[0].SelectedDraft && created.Strategy.Rows[0].AccentOutline &&
               created.Strategy.Rows[0].TintedBackground &&
               !created.Strategy.Rows[1].SelectedDraft && !created.Strategy.Rows[2].SelectedDraft &&
               created.Strategy.SaveForNextResponse ==
                   new AssumptionActionView("save-for-next-response", "Save for next response", "check", false, false) &&
               created.Strategy.SavePlacement == "beneath-choices",
            "compaction settings layout/header/strategy rows or disabled Save for next response did not match the required structure");

        Expect(created.PanelsLayout == "beside" && created.ActivePanelPosition == "left" &&
               created.RetainedPanelPosition == "right" &&
               created.ActivePanelTitle == "Active context & candidate" &&
               created.ActiveContextRows.Count == 6 &&
               created.ActiveContextRows.Select(row => row.Label).SequenceEqual(
                   ["Current cycle strategy", "Active context revision", "Candidate revision",
                    "Candidate state", "Source cut", "Audit receipt"], StringComparer.Ordinal) &&
               created.ActiveContextRows[0].Value == "Cumulative" &&
               created.ActiveContextRows[1].Value == "ctx-r5" &&
               created.ActiveContextRows[2].Value == "candidate-r7" &&
               created.ActiveContextRows[3].Value == "ready" &&
               created.ActiveContextRows[4].Value == "cut-9" &&
               created.ActiveContextRows[5].Value == "Missing" &&
               created.AuditReceipt is null && !created.AuditStale &&
               !created.BoundarySwitchCompleted && !created.FutureContextInvalidated &&
               created.CandidateStatusExplanation.Contains("missing", StringComparison.OrdinalIgnoreCase) &&
               created.CandidateStatusExplanation.Contains("boundary switch", StringComparison.OrdinalIgnoreCase) &&
               created.CurrentCycleStrategy == "Cumulative" &&
               created.FuturePolicyStrategy == "Cumulative" &&
               created.DraftStrategy == "Cumulative" &&
               !created.PendingStrategyChange && !created.SaveAvailable,
            "active context/candidate rows or missing-audit boundary explanation did not match the requirement");

        Expect(created.RetainedRecords.PanelId == "retained-records" &&
               created.RetainedRecords.Heading == "Records retained in every strategy" &&
               created.RetainedRecords.Groups.Count == 7 &&
               created.RetainedRecords.Groups.Select(group => group.Label).SequenceEqual(
                   ["goals", "versioned plans", "Action Log receipts", "assumptions/corrections",
                    "saved outputs/sources", "checkpoints", "pending approvals"], StringComparer.Ordinal) &&
               created.RetainedRecords.Groups.All(group => group.Retained && group.Icon == "check") &&
               created.RetainedRecords.Actions.Count == 2 &&
               created.RetainedRecords.Actions[0] == new AssumptionActionView("open-retained-work", "Open retained work", "folder", true, false) &&
               created.RetainedRecords.Actions[1] == new AssumptionActionView("review-assumptions", "Review assumptions", "book", true, true) &&
               created.BoundaryNote.NoteId == "compaction-boundary-note" &&
               created.BoundaryNote.Icon == "shield-check" &&
               created.BoundaryNote.Message ==
                   "Compaction changes model-facing context without removing independent records or permissions." &&
               created.BoundaryNote.Placement == "beneath-both-panels",
            "Records retained in every strategy, retained-work/Review actions or shield-check boundary note were missing or incorrect");

        var sameDraft = await rt.ContextCompactions.SelectStrategyAsync("conv-compaction", "Cumulative", owner).ConfigureAwait(false);
        Expect(!sameDraft.PendingStrategyChange && !sameDraft.SaveAvailable &&
               !sameDraft.Strategy.SaveForNextResponse.Enabled &&
               sameDraft.DraftStrategy == "Cumulative",
            "selecting the already-saved strategy enabled Save for next response");
        await ExpectV10Async(
            () => rt.ContextCompactions.SaveForNextResponseAsync("conv-compaction", owner),
            "compaction.no_pending_strategy_change", "saving without a pending strategy change").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.SelectStrategyAsync("conv-compaction", "Mystery", owner),
            "compaction.strategy_invalid", "selecting an unknown strategy").ConfigureAwait(false);

        var drafted = await rt.ContextCompactions.SelectStrategyAsync("conv-compaction", "Summary", owner).ConfigureAwait(false);
        Expect(drafted.DraftStrategy == "Summary" && drafted.CurrentCycleStrategy == "Cumulative" &&
               drafted.FuturePolicyStrategy == "Cumulative" &&
               drafted.PendingStrategyChange && drafted.SaveAvailable &&
               drafted.Strategy.SaveForNextResponse.Enabled &&
               drafted.Strategy.Rows[0] is { SelectedDraft: false, AccentOutline: false, TintedBackground: false } &&
               drafted.Strategy.Rows[1] is { SelectedDraft: true, AccentOutline: true, TintedBackground: true } &&
               drafted.Strategy.Rows[2] is { SelectedDraft: false, AccentOutline: false, TintedBackground: false },
            "draft selection did not accent/tint only the pending draft row or enable Save for next response");

        var saved = await rt.ContextCompactions.SaveForNextResponseAsync("conv-compaction", owner).ConfigureAwait(false);
        Expect(saved.Header.PolicyRevision == "policy-r2" &&
               saved.FuturePolicyStrategy == "Summary" && saved.DraftStrategy == "Summary" &&
               saved.CurrentCycleStrategy == "Cumulative" &&
               !saved.PendingStrategyChange && !saved.SaveAvailable &&
               !saved.Strategy.SaveForNextResponse.Enabled &&
               saved.AuditReceipt is null && !saved.BoundarySwitchCompleted &&
               saved.CandidateStatusExplanation.Contains("missing", StringComparison.OrdinalIgnoreCase) &&
               (saved.Message ?? string.Empty).Contains("future policy changes", StringComparison.OrdinalIgnoreCase) &&
               (saved.Message ?? string.Empty).Contains("current cycle retains", StringComparison.OrdinalIgnoreCase),
            "saving future policy did not retain the current cycle strategy, update the policy revision or keep an absent audit from completing the boundary switch");

        var reopened = await rt.ContextCompactions.OpenAsync("conv-compaction", owner).ConfigureAwait(false);
        Expect(reopened.Header.PolicyRevision == "policy-r2" &&
               reopened.FuturePolicyStrategy == "Summary" &&
               reopened.CurrentCycleStrategy == "Cumulative" &&
               reopened.Header.PolicyRevision == "policy-r2" &&
               !reopened.BoundarySwitchCompleted,
            "saved compaction policy was not persisted or reopened as captured");

        var staleAudit = await rt.ContextCompactions.RecordAuditAsync("conv-compaction", "audit-500", true, owner).ConfigureAwait(false);
        Expect(staleAudit.AuditReceipt == "audit-500" && staleAudit.AuditStale &&
               !staleAudit.BoundarySwitchCompleted &&
               staleAudit.ActiveContextRows[5].Value == "audit-500" &&
               staleAudit.CandidateStatusExplanation.Contains("stale", StringComparison.OrdinalIgnoreCase) &&
               staleAudit.CandidateStatusExplanation.Contains("not completed", StringComparison.OrdinalIgnoreCase),
            "a stale audit receipt was presented as a completed boundary switch");

        var currentAudit = await rt.ContextCompactions.RecordAuditAsync("conv-compaction", "audit-501", false, owner).ConfigureAwait(false);
        Expect(currentAudit.AuditReceipt == "audit-501" && !currentAudit.AuditStale &&
               currentAudit.BoundarySwitchCompleted &&
               currentAudit.CandidateStatusExplanation.Contains("current", StringComparison.OrdinalIgnoreCase) &&
               currentAudit.RetainedRecords.Groups.All(group => group.Retained && group.Icon == "check"),
            "a current audit receipt did not record the candidate boundary or retain independent record groups");

        var corrected = await rt.ContextCompactions.RecordCorrectionAsync("conv-compaction",
            "The report scope changed in a corrected assumption.", owner).ConfigureAwait(false);
        Expect(corrected.FutureContextInvalidated &&
               corrected.CorrectionReason == "The report scope changed in a corrected assumption." &&
               corrected.CandidateState == "stale-correction" &&
               !corrected.BoundarySwitchCompleted &&
               corrected.CandidateStatusExplanation.Contains("correction invalidated affected future context", StringComparison.OrdinalIgnoreCase) &&
               corrected.RetainedRecords.Groups.Count == 7 &&
               corrected.RetainedRecords.Groups.All(group => group.Retained) &&
               corrected.BoundaryNote.Icon == "shield-check",
            "a correction did not invalidate affected future context while retaining independent records");

        var afterCorrection = await rt.ContextCompactions.SelectStrategyAsync("conv-compaction", "Disabled", owner).ConfigureAwait(false);
        Expect(afterCorrection.PendingStrategyChange && !afterCorrection.SaveAvailable &&
               !afterCorrection.Strategy.SaveForNextResponse.Enabled &&
               afterCorrection.CurrentCycleStrategy == "Cumulative" &&
               afterCorrection.FuturePolicyStrategy == "Summary",
            "a correction-invalidated future context allowed Save for next response or changed the captured cycles");
        await ExpectV10Async(
            () => rt.ContextCompactions.SaveForNextResponseAsync("conv-compaction", owner),
            "compaction.future_context_invalidated", "saving after correction-invalidated future context").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.CreateAsync(new ContextCompactionCreateRequest("conv-compaction"), owner),
            "compaction.exists", "duplicate compaction settings").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.RecordCorrectionAsync("conv-compaction", " ", owner),
            "value.reason.required", "recording a correction without a reason").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-compaction-stranger",
            PrincipalKind.User, "Compaction Stranger", "compaction-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.OpenAsync("conv-compaction", stranger),
            "compaction.not_found", "foreign compaction settings").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.SaveForNextResponseAsync("conv-compaction", stranger),
            "compaction.not_found", "foreign compaction save").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextCompactions.OpenAsync("conv-missing", owner),
            "compaction.not_found", "unknown compaction settings").ConfigureAwait(false);

        var final = await rt.ContextCompactions.OpenAsync("conv-compaction", owner).ConfigureAwait(false);
        Expect(final.CurrentCycleStrategy == "Cumulative" &&
               final.FuturePolicyStrategy == "Summary" &&
               final.FutureContextInvalidated &&
               final.CandidateState == "stale-correction" &&
               !final.BoundarySwitchCompleted &&
               final.RetainedRecords.Groups.Count == 7 &&
               final.RetainedRecords.Groups.All(group => group.Retained && group.Icon == "check"),
            "final compaction state lost captured/future strategy separation, correction invalidation or retained records");

        return "Context compaction retains the Settings layout with current conversation and policy revision beneath the title; Strategy stacks Cumulative (Default), Summary and Disabled large radio rows with radio left and bold name/explanation right, selected draft accent outline/tint and filled check-marked Save for next response disabled without a pending change; saving changes future policy while the current cycle retains its captured strategy; Active context & candidate sits beside Records retained in every strategy with Current cycle strategy/Active context revision/Candidate revision/Candidate state/Source cut/Audit receipt rows and a stale/missing-audit explanation; retained goals/versioned plans/Action Log receipts/assumptions-corrections/saved outputs-sources/checkpoints/pending approvals have check icons plus Open retained work and Review assumptions; the shield-check note explains compaction changes model-facing context without removing independent records or permissions; a correction invalidates affected future context and an absent audit never appears as a completed boundary switch";
    }

    private async Task<string> ContextualAgentLifecycleAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        const string capability = "platform.contextual-agent.context";
        var registered = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-one", "Verify Contextual Agent", "1.0.0", ["main"], [capability],
            "ws-one", "shared"), owner).ConfigureAwait(false);
        Expect(registered.State == "installed" && registered.InstalledVersion == "1.0.0" &&
               registered.ActiveVersion is null && registered.InstalledWorkspaceId == "ws-one" &&
               registered.EntryPoint == "main" &&
               registered.DeclaredCapabilities.SequenceEqual([capability], StringComparer.Ordinal) &&
               registered.GrantedCapabilities.Count == 0 &&
               !registered.Ready && registered.RegistrationReady &&
               !string.IsNullOrWhiteSpace(registered.RuntimeId) &&
               registered.LeaseId is null && registered.AllocatedResources.Count == 0 &&
               registered.Receipts.Count == 1 &&
               registered.Receipts[0].Event == "registered" &&
               registered.Receipts[0].State == "installed" &&
               registered.Receipts[0].ReadyRegistration &&
               registered.Receipts[0].DurableWorkPreserved &&
               registered.DurableWorkRefs.Count == 0,
            "contextual-agent registration did not produce one installed runtime lifecycle receipt with capabilities declared but not granted");

        await ExpectV10Async(
            () => rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
                "agent.private", "Private Agent", "1.0.0", ["main"], [capability],
                "ws-private", "private"), owner),
            "contextual-agent.private_runtime_forbidden", "private contextual-agent runtime").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
                "agent.no-capabilities", "No Capability Agent", "1.0.0", ["main"], [],
                "ws-none", "shared"), owner),
            "contextual-agent.capabilities_invalid", "registration without required capabilities").ConfigureAwait(false);

        var activated = await rt.ContextualAgents.ActivateAsync("agent.verify-one",
            new ContextualAgentStartRequest("main"), owner).ConfigureAwait(false);
        var firstLease = activated.LeaseId;
        Expect(activated.State == "running" && activated.ActiveVersion == "1.0.0" &&
               activated.ActiveWorkspaceId == "ws-one" &&
               activated.RuntimeId == registered.RuntimeId &&
               activated.Ready && activated.RegistrationReady &&
               activated.GrantedCapabilities.SequenceEqual([capability], StringComparer.Ordinal) &&
               !string.IsNullOrWhiteSpace(firstLease) &&
               activated.AllocatedResources.SequenceEqual([firstLease!], StringComparer.Ordinal) &&
               activated.FailureComponent is null && activated.FailureRemedy is null &&
               activated.Receipts.Count == 2 &&
               activated.Receipts[1].Event == "activated" &&
               activated.Receipts[1].State == "running" &&
               activated.Receipts[1].ReadyRegistration &&
               activated.Receipts[1].GrantedCapabilities.SequenceEqual([capability], StringComparer.Ordinal) &&
               (activated.Message ?? string.Empty).Contains("granted capabilities", StringComparison.OrdinalIgnoreCase),
            "activation did not create one running runtime with granted capabilities, resource lease and lifecycle receipt");
        var activeUsage = await rt.Leases.InspectAsync("agent.verify-one", owner).ConfigureAwait(false);
        Expect(activeUsage.TotalsByKind.TryGetValue("thread", out var activeCount) && activeCount == 1,
            "activated contextual agent did not hold its agent-runtime resource lease");

        var stopped = await rt.ContextualAgents.StopAsync("agent.verify-one", "Verification stop", owner).ConfigureAwait(false);
        Expect(stopped.State == "stopped" && !stopped.Ready && stopped.RegistrationReady &&
               stopped.ActiveVersion is null && stopped.ActiveWorkspaceId is null &&
               stopped.LeaseId is null && stopped.AllocatedResources.Count == 0 &&
               stopped.PreservedVersion == "1.0.0" && stopped.PreservedWorkspaceId == "ws-one" &&
               stopped.RuntimeId == registered.RuntimeId &&
               stopped.Receipts.Count == 3 &&
               stopped.Receipts[2].Event == "stopped" &&
               stopped.Receipts[2].State == "stopped" &&
               stopped.Receipts[2].ReleasedResources &&
               stopped.Receipts[2].DurableWorkPreserved,
            "stop did not transition to stopped, release the resource lease or retain lifecycle history");
        var stoppedUsage = await rt.Leases.InspectAsync("agent.verify-one", owner).ConfigureAwait(false);
        Expect(!stoppedUsage.TotalsByKind.ContainsKey("thread"),
            "stopped contextual agent did not release its agent-runtime lease");
        await ExpectV10Async(
            () => rt.ContextualAgents.StopAsync("agent.verify-one", "Stop again", owner),
            "contextual-agent.not_running", "stopping an already stopped contextual agent").ConfigureAwait(false);

        var reactivated = await rt.ContextualAgents.ActivateAsync("agent.verify-one",
            new ContextualAgentStartRequest("main"), owner).ConfigureAwait(false);
        Expect(reactivated.State == "running" && reactivated.Ready &&
               reactivated.ActiveVersion == "1.0.0" &&
               reactivated.PreviousVersion == "1.0.0" &&
               reactivated.PreviousWorkspaceId == "ws-one" &&
               reactivated.RuntimeId == registered.RuntimeId &&
               !string.IsNullOrWhiteSpace(reactivated.LeaseId) &&
               reactivated.Receipts.Count == 4 &&
               reactivated.Receipts[3].Event == "activated",
            "reactivation did not reuse the single runtime identity or preserve previous version/workspace");

        var durableJob = await rt.Jobs.SubmitAsync(new DurableJobRequest(
            "Preserve durable contextual agent work across host close", owner.Principal.PrincipalId,
            owner.Scope, 5, [capability]), owner).ConfigureAwait(false);
        var durableRegistered = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-durable", "Verify Durable Agent", "1.0.0", ["main"], [capability],
            "ws-durable", "shared", [durableJob.JobId]), owner).ConfigureAwait(false);
        Expect(durableRegistered.DurableWorkRefs.SequenceEqual([durableJob.JobId], StringComparer.Ordinal),
            "contextual-agent registration did not retain its durable work reference");
        _ = await rt.ContextualAgents.ActivateAsync("agent.verify-durable",
            new ContextualAgentStartRequest("main"), owner).ConfigureAwait(false);

        var closeReceipt = await rt.ContextualAgents.CloseHostAsync(owner).ConfigureAwait(false);
        Expect(closeReceipt.StoppedAgents >= 2 && closeReceipt.ReleasedResources &&
               closeReceipt.DurableWorkPreserved &&
               closeReceipt.DurableWorkRefs.Contains(durableJob.JobId, StringComparer.Ordinal) &&
               closeReceipt.AgentIds.Contains("agent.verify-one", StringComparer.Ordinal) &&
               closeReceipt.AgentIds.Contains("agent.verify-durable", StringComparer.Ordinal),
            "host close did not stop running contextual agents, release resources and preserve durable work references");
        var closedAgent = await rt.ContextualAgents.InspectAsync("agent.verify-durable", owner).ConfigureAwait(false);
        Expect(closedAgent.State == "stopped" && !closedAgent.Ready &&
               closedAgent.LeaseId is null && closedAgent.AllocatedResources.Count == 0 &&
               closedAgent.DurableWorkRefs.SequenceEqual([durableJob.JobId], StringComparer.Ordinal) &&
               closedAgent.Receipts[^1].Event == "host-closed" &&
               closedAgent.Receipts[^1].DurableWorkPreserved,
            "closed host did not preserve the contextual agent durable work reference or stopped state");
        var jobAfterClose = await rt.Jobs.StatusAsync(durableJob.JobId, owner).ConfigureAwait(false);
        Expect(jobAfterClose.Job.JobId == durableJob.JobId &&
               jobAfterClose.Job.State != JobState.Cancelled &&
               jobAfterClose.Job.State == durableJob.State,
            "host close cancelled or mutated the durable job");

        var upgradeOld = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-upgrade", "Verify Upgrade Agent", "1.0.0", ["main"], [capability],
            "ws-old", "shared"), owner).ConfigureAwait(false);
        _ = await rt.ContextualAgents.ActivateAsync("agent.verify-upgrade",
            new ContextualAgentStartRequest("main"), owner).ConfigureAwait(false);
        var upgradedRegistration = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-upgrade", "Verify Upgrade Agent", "2.0.0", ["main"], [capability],
            "ws-new", "shared"), owner).ConfigureAwait(false);
        Expect(upgradedRegistration.InstalledVersion == "2.0.0" &&
               upgradedRegistration.InstalledWorkspaceId == "ws-new" &&
               upgradedRegistration.ActiveVersion == "1.0.0" &&
               upgradedRegistration.ActiveWorkspaceId == "ws-old" &&
               upgradedRegistration.PreviousVersion == "1.0.0" &&
               upgradedRegistration.PreviousWorkspaceId == "ws-old" &&
               upgradedRegistration.PreservedVersion == "1.0.0" &&
               upgradedRegistration.PreservedWorkspaceId == "ws-old" &&
               upgradedRegistration.Ready &&
               upgradedRegistration.RuntimeId == upgradeOld.RuntimeId,
            "upgrading an active contextual agent did not preserve the old running version/workspace");

        var failedUpgrade = await rt.ContextualAgents.ActivateAsync("agent.verify-upgrade",
            new ContextualAgentStartRequest("main", FailedComponent: "renderer",
                FailedRemedy: "Refresh the graphics driver and retry."), owner).ConfigureAwait(false);
        Expect(failedUpgrade.State == "failed" && !failedUpgrade.Ready &&
               !failedUpgrade.RegistrationReady &&
               failedUpgrade.FailureComponent == "renderer" &&
               failedUpgrade.FailureRemedy == "Refresh the graphics driver and retry." &&
               failedUpgrade.InstalledVersion == "2.0.0" &&
               failedUpgrade.ActiveVersion == "1.0.0" &&
               failedUpgrade.ActiveWorkspaceId == "ws-old" &&
               failedUpgrade.PreservedVersion == "1.0.0" &&
               failedUpgrade.PreservedWorkspaceId == "ws-old" &&
               failedUpgrade.PreviousVersion == "1.0.0" &&
               failedUpgrade.PreviousWorkspaceId == "ws-old" &&
               failedUpgrade.LeaseId is null && failedUpgrade.AllocatedResources.Count == 0 &&
               failedUpgrade.Receipts[^1].Event == "activation-failed" &&
               failedUpgrade.Receipts[^1].State == "failed" &&
               failedUpgrade.Receipts[^1].FailureComponent == "renderer" &&
               failedUpgrade.Receipts[^1].FailureRemedy == "Refresh the graphics driver and retry." &&
               !failedUpgrade.Receipts[^1].ReadyRegistration &&
               (failedUpgrade.Message ?? string.Empty).Contains("previous version/workspace is preserved", StringComparison.OrdinalIgnoreCase),
            "failed upgrade start did not name component/remedy, leave no ready registration or preserve old version/workspace");
        var failedUsage = await rt.Leases.InspectAsync("agent.verify-upgrade", owner).ConfigureAwait(false);
        Expect(!failedUsage.TotalsByKind.ContainsKey("thread"),
            "failed contextual-agent start did not release its old resource lease");

        _ = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-fail", "Verify Failed Agent", "1.0.0", ["main"], [capability],
            "ws-fail", "shared"), owner).ConfigureAwait(false);
        var failedFresh = await rt.ContextualAgents.ActivateAsync("agent.verify-fail",
            new ContextualAgentStartRequest("main", FailedComponent: "context-store",
                FailedRemedy: "Restore the context store and retry."), owner).ConfigureAwait(false);
        Expect(failedFresh.State == "failed" && !failedFresh.Ready &&
               !failedFresh.RegistrationReady && failedFresh.ActiveVersion is null &&
               failedFresh.ActiveWorkspaceId is null &&
               failedFresh.FailureComponent == "context-store" &&
               failedFresh.FailureRemedy == "Restore the context store and retry." &&
               failedFresh.LeaseId is null && failedFresh.AllocatedResources.Count == 0 &&
               failedFresh.Receipts[^1].State == "failed" &&
               failedFresh.Receipts[^1].FailureComponent == "context-store" &&
               failedFresh.Receipts[^1].FailureRemedy == "Restore the context store and retry." &&
               !failedFresh.Receipts[^1].ReadyRegistration,
            "fresh failed start did not name component/remedy or leave no ready registration");
        var freshFailedUsage = await rt.Leases.InspectAsync("agent.verify-fail", owner).ConfigureAwait(false);
        Expect(!freshFailedUsage.TotalsByKind.ContainsKey("thread"),
            "fresh failed start allocated resources");
        await ExpectV10Async(
            () => rt.ContextualAgents.ActivateAsync("agent.verify-fail",
                new ContextualAgentStartRequest("main", FailedComponent: "only-component"), owner),
            "contextual-agent.failure_detail_required", "failed start without remedy").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-contextual-agent-stranger",
            PrincipalKind.User, "Contextual Agent Stranger", "contextual-agent-stranger-pass").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(new GrantInput(stranger.Principal.PrincipalId,
            "platform.contextual-agent.register", "*", ["use"]), owner).ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(new GrantInput(stranger.Principal.PrincipalId,
            "platform.contextual-agent.activate", "*", ["use"]), owner).ConfigureAwait(false);
        var strangerRegistered = await rt.ContextualAgents.RegisterAsync(new ContextualAgentRegistration(
            "agent.verify-nogrant", "Verify No Grant Agent", "1.0.0", ["main"], [capability],
            "ws-nogrant", "shared"), stranger).ConfigureAwait(false);
        Expect(strangerRegistered.State == "installed" && !strangerRegistered.Ready &&
               strangerRegistered.RegistrationReady &&
               strangerRegistered.GrantedCapabilities.Count == 0,
            "stranger could not register the shared contextual agent with registration capability only");
        await ExpectV10Async(
            () => rt.ContextualAgents.ActivateAsync("agent.verify-nogrant",
                new ContextualAgentStartRequest("main"), stranger),
            "contextual-agent.capability_not_granted", "activation without granted context capability").ConfigureAwait(false);
        var deniedInspect = await rt.ContextualAgents.InspectAsync("agent.verify-nogrant", stranger).ConfigureAwait(false);
        Expect(deniedInspect.State == "installed" && !deniedInspect.Ready &&
               deniedInspect.LeaseId is null,
            "denied activation left a ready or resource-holding runtime");
        await rt.Permissions.IssueGrantAsync(new GrantInput(stranger.Principal.PrincipalId,
            capability, "*", ["use"]), owner).ConfigureAwait(false);
        var grantedStranger = await rt.ContextualAgents.ActivateAsync("agent.verify-nogrant",
            new ContextualAgentStartRequest("main"), stranger).ConfigureAwait(false);
        Expect(grantedStranger.State == "running" && grantedStranger.Ready &&
               grantedStranger.GrantedCapabilities.SequenceEqual([capability], StringComparer.Ordinal) &&
               !string.IsNullOrWhiteSpace(grantedStranger.LeaseId),
            "activation did not use the granted capability after Guardian issued it");
        _ = await rt.ContextualAgents.StopAsync("agent.verify-nogrant", "Verification complete", stranger).ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.ContextualAgents.InspectAsync("agent.verify-one", stranger),
            "contextual-agent.not_found", "foreign contextual-agent inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextualAgents.ActivateAsync("agent.verify-one",
                new ContextualAgentStartRequest("main"), stranger),
            "contextual-agent.not_found", "foreign contextual-agent activate").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.ContextualAgents.ActivateAsync("agent.verify-missing",
                new ContextualAgentStartRequest("main"), owner),
            "contextual-agent.not_found", "unknown contextual-agent activation").ConfigureAwait(false);

        var listed = await rt.ContextualAgents.ListAsync(owner).ConfigureAwait(false);
        Expect(listed.Any(agent => agent.AgentId == "agent.verify-one" && agent.State == "stopped") &&
               listed.Any(agent => agent.AgentId == "agent.verify-upgrade" && agent.State == "failed") &&
               listed.Any(agent => agent.AgentId == "agent.verify-fail" && agent.State == "failed") &&
               listed.Any(agent => agent.AgentId == "agent.verify-durable" && agent.DurableWorkRefs.Contains(durableJob.JobId, StringComparer.Ordinal)),
            "contextual-agent list did not persist lifecycle states and durable work references");

        return "Contextual agents use one runtime identity and lifecycle receipt per agent; registration rejects private runtimes and starts installed with declared capabilities not yet granted; activation uses Guardian-granted capabilities (denied without the grant, allowed after grant), creates one running runtime and resource lease; stop releases the lease and marks stopped; failed starts name the component and remedy, leave no ready registration and preserve the previous version/workspace; host close stops running agents, releases resources and preserves durable work references without cancelling durable jobs; foreign/unknown agents return neutral not-found";
    }

    private async Task<string> HavenBrowserContextAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var resource = new ResourceRef("haven-doc-1", rt.Owner.PrincipalId, "document");
        _ = await rt.Resources.RegisterAsync(new RegisterResourceRequest(
            resource, "Quarterly Report", "document", "1.0.0", "document", Classification.Private,
            "Captured report body", null, null), owner).ConfigureAwait(false);
        var instruction = "Summarise the open report and keep the current selection.";
        var started = await rt.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
            "ctx-browser-1", "conv-browser-1", "draft-browser-1", instruction,
            [
                new HavenContextTargetInput("tab", "tab-7", "Quarterly Report tab", resource,
                    "source-r4", "Captured report tab text."),
                new HavenContextTargetInput("group", "group-3", "Research group", null,
                    "group-r2", "Captured group summary."),
                new HavenContextTargetInput("workspace", "ws-5", "Finance workspace", null,
                    "ws-r1", "Captured workspace."),
                new HavenContextTargetInput("artifact", "art-9", "Budget artifact", resource,
                    "artifact-r6", "Captured artifact excerpt.")
            ], PermissionLevel: "ask", ReadPage: true, ControlCurrentTab: false,
            OperateSelectedTabs: false), owner).ConfigureAwait(false);
        Expect(started.ContextId == "ctx-browser-1" && started.PrincipalId == rt.Owner.PrincipalId &&
               started.ConversationId == "conv-browser-1" && started.DraftId == "draft-browser-1" &&
               started.DraftInstruction == instruction &&
               started.Entry == "haven-contextual-agent" &&
               started.ComposerImplementation == "shared-canonical-composer" &&
               started.ComposerArrangement == "same-as-spaces" &&
               started.ContextualOptionFiltering == "s4.B.a.i.3.a:contextual" &&
               started.PermissionLevel == "ask" &&
               started.ComposerControls.Count == 5 &&
               started.ComposerControls.Select(control => control.ControlId).SequenceEqual(
                   ["plus", "Aa", "emoji", "permission-level", "action-stack"], StringComparer.Ordinal) &&
               started.ComposerControls.Select(control => control.Kind).SequenceEqual(
                   ["button", "toggle", "button", "select", "stack"], StringComparer.Ordinal) &&
               started.ComposerControls.Select(control => control.Placement).SequenceEqual(
                   ["leading", "leading", "leading", "trailing", "trailing"], StringComparer.Ordinal) &&
               started.ReadPage && !started.ControlCurrentTab && !started.OperateSelectedTabs,
            "Haven contextual entry did not open the shared composer with plus/Aa/emoji/permission-level/action-stack arrangement and contextual filtering");

        Expect(started.Pills.Count == 4 &&
               started.Pills.Select(pill => pill.Kind).SequenceEqual(
                   ["tab", "group", "workspace", "artifact"], StringComparer.Ordinal) &&
               started.Pills.Select(pill => pill.Title).SequenceEqual(
                   ["Quarterly Report tab", "Research group", "Finance workspace", "Budget artifact"], StringComparer.Ordinal) &&
               started.Pills.Select(pill => pill.Icon).SequenceEqual(
                   ["browser-tab", "group", "workspace", "artifact"], StringComparer.Ordinal) &&
               started.Pills.All(pill => pill.Rounded && pill.IconBeforeTitle &&
                   pill.RemovalDistinctFromDetails && !pill.GrantsSourceAccess &&
                   pill.RemoveAction == new AssumptionActionView("remove-context", "Remove", "x", true, true) &&
                   pill.OpenDetailsAction == new AssumptionActionView("open-context-details", "Details", "info", true, false)) &&
               started.Pills.Select(pill => pill.ItemIdentity).SequenceEqual(
                   ["tab:tab-7", "group:group-3", "workspace:ws-5", "artifact:art-9"], StringComparer.Ordinal) &&
               started.Pills[0].CapturedRevision == "source-r4" &&
               started.Pills[0].CapturedSource == "Captured report tab text." &&
               started.Pills[0].AvailableScope == "available" && started.Pills[0].ScopeState == "available" &&
               started.Pills[1].AvailableScope == "target-only" && started.Pills[1].ScopeState == "available" &&
               started.Pills.All(pill => !pill.Stale && !pill.NeedsFreshTarget) &&
               !started.FreshTargetRequested && started.StaleMessage is null,
            "Haven browser context did not render explicit rounded tab/Group/workspace/artifact pills with icon before title, actual identity, distinct removal/details, captured source and available scope");
        Expect(started.OperationChoices.Count == 3 &&
               started.OperationChoices.Select(choice => choice.ChoiceId).SequenceEqual(
                   ["read-page", "control-current-tab", "operate-selected-tabs"], StringComparer.Ordinal) &&
               started.OperationChoices.Select(choice => choice.Label).SequenceEqual(
                   ["Read the page", "Control the current tab", "Operate selected tabs"], StringComparer.Ordinal) &&
               started.OperationChoices.Select(choice => choice.Selected).SequenceEqual(
                   [true, false, false]) &&
               started.OperationChoices.All(choice => !string.IsNullOrWhiteSpace(choice.Description)),
            "browser operations were not presented as the three separate choices for reading, current tab and selected tabs");

        var tabDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync("ctx-browser-1", "tab:tab-7", owner).ConfigureAwait(false);
        Expect(tabDetails.ContextId == "ctx-browser-1" && tabDetails.PillId == "tab:tab-7" &&
               tabDetails.Kind == "tab" && tabDetails.ItemId == "tab-7" &&
               tabDetails.Title == "Quarterly Report tab" &&
               tabDetails.CapturedSource == "Captured report tab text." &&
               tabDetails.CapturedRevision == "source-r4" &&
               tabDetails.AvailableScope == "available" && tabDetails.ScopeState == "available" &&
               !tabDetails.GrantsSourceAccess && !tabDetails.Stale && !tabDetails.NeedsFreshTarget &&
               tabDetails.PermittedOperations.SequenceEqual(["Read the page"], StringComparer.Ordinal),
            "opening a context pill did not reveal the captured source and available scope for the actual item");
        var groupDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync("ctx-browser-1", "group:group-3", owner).ConfigureAwait(false);
        Expect(groupDetails.CapturedSource == "Captured group summary." &&
               groupDetails.CapturedRevision == "group-r2" &&
               groupDetails.AvailableScope == "target-only" &&
               groupDetails.PermittedOperations.SequenceEqual(["Read the page"], StringComparer.Ordinal),
            "Group pill details did not identify its captured revision/source and available scope");

        var candidates = new[]
        {
            new HavenBrowserContextCandidate("tab", "tab-7", "Quarterly Report tab"),
            new HavenBrowserContextCandidate("group", "group-3", "Research group"),
            new HavenBrowserContextCandidate("workspace", "ws-5", "Finance workspace"),
            new HavenBrowserContextCandidate("artifact", "art-9", "Budget artifact"),
            new HavenBrowserContextCandidate("document", "doc-1", "Document is not a browser pill kind"),
            new HavenBrowserContextCandidate("tab", "tab-7", "Duplicate tab")
        };
        var reportOptions = await rt.HavenBrowserContexts.FilterContextOptionsAsync(
            "ctx-browser-1", candidates, "report", owner).ConfigureAwait(false);
        Expect(reportOptions.Count == 1 && reportOptions[0].Kind == "tab" &&
               reportOptions[0].ItemId == "tab-7" && reportOptions[0].Title == "Quarterly Report tab",
            "contextual option filtering did not match the report tab candidate");
        var allOptions = await rt.HavenBrowserContexts.FilterContextOptionsAsync(
            "ctx-browser-1", candidates, null, owner).ConfigureAwait(false);
        Expect(allOptions.Count == 4 &&
               allOptions.Select(option => option.Kind).SequenceEqual(
                   ["tab", "group", "workspace", "artifact"], StringComparer.Ordinal),
            "contextual option filtering did not exclude invalid kinds or duplicate candidates");
        var artifactOptions = await rt.HavenBrowserContexts.FilterContextOptionsAsync(
            "ctx-browser-1", candidates, "budget", owner).ConfigureAwait(false);
        Expect(artifactOptions.Count == 1 && artifactOptions[0].Kind == "artifact" &&
               artifactOptions[0].ItemId == "art-9",
            "contextual option filtering did not match the artifact candidate");

        var operationsChanged = await rt.HavenBrowserContexts.SelectOperationsAsync(
            "ctx-browser-1", readPage: false, controlCurrentTab: true, operateSelectedTabs: true,
            owner).ConfigureAwait(false);
        Expect(!operationsChanged.ReadPage && operationsChanged.ControlCurrentTab &&
               operationsChanged.OperateSelectedTabs &&
               operationsChanged.OperationChoices.Select(choice => choice.Selected).SequenceEqual([false, true, true]) &&
               operationsChanged.DraftInstruction == instruction &&
               operationsChanged.Pills.Count == 4,
            "separate browser operation choices were not independently selectable or changed the instruction");
        var changedDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync(
            "ctx-browser-1", "tab:tab-7", owner).ConfigureAwait(false);
        Expect(changedDetails.PermittedOperations.SequenceEqual(
                   ["Control the current tab", "Operate selected tabs"], StringComparer.Ordinal),
            "target details did not reflect the separately selected browser operations");

        var stale = await rt.HavenBrowserContexts.InvalidateTargetAsync("ctx-browser-1", "tab:tab-7",
            "The tab navigated to a different report.", owner).ConfigureAwait(false);
        var stalePill = stale.Pills.Single(pill => pill.PillId == "tab:tab-7");
        Expect(stale.FreshTargetRequested && stale.InstructionPreserved &&
               stale.DraftInstruction == instruction &&
               (stale.StaleMessage ?? string.Empty).Contains("stale", StringComparison.OrdinalIgnoreCase) &&
               (stale.StaleMessage ?? string.Empty).Contains("fresh target", StringComparison.OrdinalIgnoreCase) &&
               (stale.StaleMessage ?? string.Empty).Contains("instruction is preserved", StringComparison.OrdinalIgnoreCase) &&
               stalePill.Stale && stalePill.NeedsFreshTarget &&
               (stalePill.StaleExplanation ?? string.Empty).Contains("Navigation invalidated tab target", StringComparison.Ordinal) &&
               (stalePill.StaleExplanation ?? string.Empty).Contains("fresh target", StringComparison.OrdinalIgnoreCase) &&
               (stalePill.StaleExplanation ?? string.Empty).Contains("instruction is preserved", StringComparison.OrdinalIgnoreCase) &&
               stale.Pills.Count(pill => pill.Stale) == 1,
            "navigation invalidation did not show the target as stale, request a fresh target and preserve the user's instruction");
        var staleDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync("ctx-browser-1", "tab:tab-7", owner).ConfigureAwait(false);
        Expect(staleDetails.Stale && staleDetails.NeedsFreshTarget &&
               !string.IsNullOrWhiteSpace(staleDetails.StaleExplanation) &&
               staleDetails.CapturedSource == "Captured report tab text.",
            "stale target details lost their captured evidence or stale explanation");

        var refreshed = await rt.HavenBrowserContexts.RefreshTargetAsync("ctx-browser-1", "tab:tab-7",
            new HavenContextTargetInput("tab", "tab-8", "Updated Report tab", resource,
                "source-r5", "Captured updated report tab text."), owner).ConfigureAwait(false);
        var freshPill = refreshed.Pills.Single(pill => pill.PillId == "tab:tab-8");
        Expect(refreshed.Pills.Count == 4 &&
               refreshed.DraftInstruction == instruction && refreshed.InstructionPreserved &&
               !refreshed.FreshTargetRequested && refreshed.StaleMessage is null &&
               !freshPill.Stale && !freshPill.NeedsFreshTarget &&
               freshPill.Icon == "browser-tab" && freshPill.CapturedRevision == "source-r5" &&
               freshPill.CapturedSource == "Captured updated report tab text." &&
               freshPill.AvailableScope == "available" &&
               refreshed.Pills.All(pill => pill.PillId != "tab:tab-7"),
            "fresh target selection did not replace the stale pill or preserve the instruction");

        var removed = await rt.HavenBrowserContexts.RemoveTargetAsync("ctx-browser-1", "group:group-3", owner).ConfigureAwait(false);
        Expect(removed.Pills.Count == 3 && removed.Pills.All(pill => pill.Kind != "group") &&
               removed.DraftInstruction == instruction && removed.InstructionPreserved &&
               removed.Pills.Any(pill => pill.PillId == "tab:tab-8"),
            "removing a context pill did not act distinctly from details or preserve other targets/instruction");
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.RemoveTargetAsync("ctx-browser-1", "group:group-3", owner),
            "haven-context.target_not_found", "removing an unknown context pill").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.OpenTargetDetailsAsync("ctx-browser-1", "unknown:pill", owner),
            "haven-context.target_not_found", "opening details of an unknown context pill").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
                "ctx-browser-1", "conv-browser-1", "draft-browser-1", instruction,
                [new HavenContextTargetInput("tab", "tab-1", "Tab")]), owner),
            "haven-context.exists", "duplicate Haven browser context").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
                "ctx-browser-invalid", "conv-browser-1", "draft-browser-1", instruction,
                [new HavenContextTargetInput("document", "doc-1", "Document")]), owner),
            "haven-context.target_kind_invalid", "invalid browser context pill kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
                "ctx-browser-invalid-perm", "conv-browser-1", "draft-browser-1", instruction,
                [new HavenContextTargetInput("tab", "tab-1", "Tab")], PermissionLevel: "always"), owner),
            "haven-context.permission_level_invalid", "invalid composer permission level").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-browser-context-stranger",
            PrincipalKind.User, "Browser Context Stranger", "browser-context-stranger-pass").ConfigureAwait(false);
        var strangerTargetResource = resource;
        var secretSource = "Secret source must not leak without a grant.";
        var strangerContext = await rt.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
            "ctx-browser-stranger", "conv-stranger", "draft-stranger", "Keep this instruction.",
            [new HavenContextTargetInput("artifact", "art-secret", "Secret artifact", strangerTargetResource,
                "artifact-r1", secretSource)]), stranger).ConfigureAwait(false);
        Expect(strangerContext.Pills.Count == 1 &&
               strangerContext.Pills[0].AvailableScope == "denied" &&
               strangerContext.Pills[0].ScopeState == "denied" &&
               strangerContext.Pills[0].CapturedSource is null &&
               !strangerContext.Pills[0].GrantsSourceAccess,
            "unauthorised browser target did not show a neutral denied scope or hid the denied principal's secret source");
        var strangerDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync(
            "ctx-browser-stranger", "artifact:art-secret", stranger).ConfigureAwait(false);
        Expect(strangerDetails.AvailableScope == "denied" && strangerDetails.ScopeState == "denied" &&
               strangerDetails.CapturedSource is null && !strangerDetails.GrantsSourceAccess,
            "opening an unauthorised target details leaked captured source or granted access");
        var grant = await rt.Permissions.IssueGrantAsync(new GrantInput(
            stranger.Principal.PrincipalId, "resource.read",
            $"{rt.Owner.PrincipalId}/document/{resource.ResourceId}", ["read"]), owner).ConfigureAwait(false);
        var grantedContext = await rt.HavenBrowserContexts.InspectAsync("ctx-browser-stranger", stranger).ConfigureAwait(false);
        Expect(grantedContext.Pills[0].AvailableScope == "available" &&
               grantedContext.Pills[0].ScopeState == "available" &&
               grantedContext.Pills[0].CapturedSource == secretSource &&
               !grantedContext.Pills[0].GrantsSourceAccess,
            "a Guardian grant did not make the captured browser source available to the authorised principal");
        _ = await rt.Permissions.RevokeGrantAsync(grant.GrantId, "Verification revoke", owner).ConfigureAwait(false);
        var revokedContext = await rt.HavenBrowserContexts.InspectAsync("ctx-browser-stranger", stranger).ConfigureAwait(false);
        var revokedDetails = await rt.HavenBrowserContexts.OpenTargetDetailsAsync(
            "ctx-browser-stranger", "artifact:art-secret", stranger).ConfigureAwait(false);
        Expect(revokedContext.Pills[0].AvailableScope == "denied" &&
               revokedContext.Pills[0].CapturedSource is null &&
               revokedDetails.AvailableScope == "denied" &&
               revokedDetails.CapturedSource is null &&
               !revokedDetails.GrantsSourceAccess,
            "revoked Guardian grant did not hide captured browser source or return neutral denied scope");
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.InspectAsync("ctx-browser-1", stranger),
            "haven-context.not_found", "foreign Haven browser context inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.InvalidateTargetAsync("ctx-browser-1", "tab:tab-8", "foreign", stranger),
            "haven-context.not_found", "foreign Haven browser context invalidate").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenBrowserContexts.FilterContextOptionsAsync("ctx-browser-1", candidates, "x", stranger),
            "haven-context.not_found", "foreign contextual option filtering").ConfigureAwait(false);

        var reopened = await rt.HavenBrowserContexts.InspectAsync("ctx-browser-1", owner).ConfigureAwait(false);
        Expect(reopened.DraftInstruction == instruction && reopened.Pills.Count == 3 &&
               reopened.Pills.Any(pill => pill.PillId == "tab:tab-8" && pill.CapturedSource == "Captured updated report tab text.") &&
               reopened.ComposerImplementation == "shared-canonical-composer" &&
               !reopened.ReadPage && reopened.ControlCurrentTab && reopened.OperateSelectedTabs,
            "reopened Haven browser context lost its instruction, refreshed pill or composer state");

        return "Haven's contextual agent entry opens the single shared composer with explicit rounded tab/Group/workspace/artifact context pills placing item-type icons before titles and separating Remove from Details; the composer retains plus/Aa/emoji/permission-level/action-stack arrangement and contextual option filtering; pills identify actual items, opening details shows captured source and available permission scope, and reading the page/controlling the current tab/operating selected tabs remain separate choices; navigation invalidation marks the target stale and requests a fresh target while preserving the instruction; unauthorised/revoked source access is denied neutrally without leaking source content and foreign contexts return not-found";
    }

    private async Task<string> HavenActiveWorkContinuationAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        const string policy = "Allow tool actions only on selected sources";
        var pending = new[] { "decide-budget", "decide-audience" };
        var started = await rt.HavenActiveWork.StartAsync(new HavenActiveWorkStartRequest(
            "work-haven-1", "task-haven-1", "Prepare quarterly report", "task-icon", "running",
            "Drafting the quarterly report", "ws-haven-7", "page-overview", "Draft quarterly report content",
            pending, policy, "machine-alpha", "model-beta", "provider-gamma"), owner).ConfigureAwait(false);
        Expect(started.WorkId == "work-haven-1" && started.TaskId == "task-haven-1" &&
               started.PrincipalId == rt.Owner.PrincipalId &&
               started.TaskTitle == "Prepare quarterly report" && started.TaskIcon == "task-icon" &&
               started.State == "running" && started.StateBadge == "Running" &&
               started.LatestActivityLine == "Drafting the quarterly report" &&
               started.LatestActivityStyle == "smaller" &&
               started.WorkspaceId == "ws-haven-7" && started.CurrentApp == "haven" &&
               !started.WorkspaceOpen && !started.ViewOpen &&
               started.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               started.ExecutionPolicy == policy && started.ExecutionPolicyInEffect &&
               started.SelectedMachine == "machine-alpha" && started.SelectedModel == "model-beta" &&
               started.SelectedProvider == "provider-gamma" &&
               started.MachineAvailable && started.ModelAvailable && started.ProviderAvailable &&
               !started.Interrupted && started.WorkContinued && started.SavedProgressPreserved &&
               !started.Workspace.Restored &&
               started.Workspace.WorkspaceId == "ws-haven-7" &&
               started.Workspace.SelectedPage == "page-overview" &&
               started.Workspace.Draft == "Draft quarterly report content" &&
               started.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               started.Workspace.TaskTitle == started.TaskTitle &&
               started.Workspace.State == started.State &&
               started.Workspace.StateBadge == started.StateBadge &&
               started.Workspace.RecognisableWithoutTransientStatus,
            "active-work item did not show task icon/title, labelled state badge, smaller latest-activity line, recorded policy and saved workspace/decisions");

        var listed = await rt.HavenActiveWork.ListAsync(owner).ConfigureAwait(false);
        Expect(listed.Count == 1 && listed[0].WorkId == "work-haven-1" &&
               listed[0].TaskTitle == started.TaskTitle &&
               listed[0].StateBadge == started.StateBadge &&
               listed[0].LatestActivityStyle == "smaller" &&
               listed[0].LatestActivityLine == started.LatestActivityLine,
            "Haven active-work list did not retain the item icon/title, state badge and smaller latest-activity line");

        var opened = await rt.HavenActiveWork.OpenAsync("work-haven-1", owner).ConfigureAwait(false);
        Expect(opened.WorkspaceOpen && opened.ViewOpen && opened.CurrentApp == "haven" &&
               opened.TaskTitle == started.TaskTitle && opened.State == started.State &&
               opened.StateBadge == started.StateBadge &&
               opened.Workspace.Restored &&
               opened.Workspace.WorkspaceId == "ws-haven-7" &&
               opened.Workspace.SelectedPage == "page-overview" &&
               opened.Workspace.Draft == "Draft quarterly report content" &&
               opened.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               opened.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               opened.Workspace.TaskTitle == started.TaskTitle &&
               opened.Workspace.State == started.State &&
               opened.Workspace.StateBadge == started.StateBadge &&
               opened.Workspace.RecognisableWithoutTransientStatus &&
               opened.ExecutionPolicy == policy && opened.ExecutionPolicyInEffect &&
               (opened.Message ?? string.Empty).Contains("return destination", StringComparison.OrdinalIgnoreCase) &&
               (opened.Message ?? string.Empty).Contains("pending decisions were restored", StringComparison.OrdinalIgnoreCase),
            "opening an active-work item did not present the same task title/state in its restored workspace with pending decisions and recognisable return destination");

        var returned = await rt.HavenActiveWork.ReturnToAppAsync("work-haven-1", "app.spaces", owner).ConfigureAwait(false);
        Expect(returned.CurrentApp == "app.spaces" && !returned.WorkspaceOpen && !returned.ViewOpen &&
               returned.State == "running" && returned.StateBadge == "Running" &&
               returned.ExecutionPolicy == policy && returned.ExecutionPolicyInEffect &&
               returned.SavedProgressPreserved &&
               (returned.Message ?? string.Empty).Contains("remains in effect", StringComparison.OrdinalIgnoreCase),
            "returning to another app did not leave the recorded execution policy in effect or changed the task state");

        _ = await rt.HavenActiveWork.OpenAsync("work-haven-1", owner).ConfigureAwait(false);
        var closed = await rt.HavenActiveWork.CloseViewAsync("work-haven-1", owner).ConfigureAwait(false);
        Expect(!closed.WorkspaceOpen && !closed.ViewOpen &&
               closed.State == "running" && closed.StateBadge == "Running" &&
               closed.ExecutionPolicy == policy && closed.ExecutionPolicyInEffect &&
               closed.SavedProgressPreserved &&
               closed.Workspace.SelectedPage == "page-overview" &&
               closed.Workspace.Draft == "Draft quarterly report content" &&
               closed.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               (closed.Message ?? string.Empty).Contains("remains in effect", StringComparison.OrdinalIgnoreCase),
            "closing the view did not leave the recorded execution policy and saved workspace/decisions intact");

        var unavailable = await rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "model",
            "model-beta", "The selected model endpoint is offline.", owner).ConfigureAwait(false);
        Expect(unavailable.Interrupted && unavailable.State == "interrupted" &&
               unavailable.StateBadge == "Interrupted" &&
               unavailable.InterruptionKind == "model" &&
               unavailable.InterruptionResourceId == "model-beta" &&
               unavailable.InterruptionReason == "The selected model endpoint is offline." &&
               !unavailable.WorkContinued && unavailable.SavedProgressPreserved &&
               unavailable.LatestActivityStyle == "smaller" &&
               unavailable.LatestActivityLine.Contains("Interrupted", StringComparison.OrdinalIgnoreCase) &&
               unavailable.LatestActivityLine.Contains("model-beta", StringComparison.OrdinalIgnoreCase) &&
               unavailable.LatestActivityLine.Contains("saved progress preserved", StringComparison.OrdinalIgnoreCase) &&
               !unavailable.ModelAvailable && unavailable.MachineAvailable && unavailable.ProviderAvailable &&
               unavailable.Workspace.SelectedPage == "page-overview" &&
               unavailable.Workspace.Draft == "Draft quarterly report content" &&
               unavailable.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal) &&
               unavailable.ExecutionPolicy == policy && unavailable.ExecutionPolicyInEffect &&
               (unavailable.Message ?? string.Empty).Contains("interruption", StringComparison.OrdinalIgnoreCase) &&
               (unavailable.Message ?? string.Empty).Contains("preserves saved progress", StringComparison.OrdinalIgnoreCase),
            "unavailable selected model did not show interruption, preserve saved progress/workspace/decisions or avoid implying work continued");

        var unavailableAgain = await rt.HavenActiveWork.InspectAsync("work-haven-1", owner).ConfigureAwait(false);
        Expect(unavailableAgain.Interrupted && unavailableAgain.State == "interrupted" &&
               !unavailableAgain.WorkContinued && unavailableAgain.SavedProgressPreserved &&
               unavailableAgain.Workspace.Draft == "Draft quarterly report content" &&
               unavailableAgain.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal),
            "interruption state or saved progress was not persisted");

        var restored = await rt.HavenActiveWork.ReportAvailableAsync("work-haven-1", "model", owner).ConfigureAwait(false);
        Expect(!restored.Interrupted && restored.ModelAvailable &&
               restored.State == "running" && restored.StateBadge == "Running" &&
               restored.WorkContinued && restored.SavedProgressPreserved &&
               restored.InterruptionKind is null && restored.InterruptionReason is null &&
               restored.LatestActivityLine == "Drafting the quarterly report" &&
               restored.ExecutionPolicy == policy && restored.ExecutionPolicyInEffect &&
               restored.Workspace.Draft == "Draft quarterly report content" &&
               restored.Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal),
            "return of the selected model did not restore the saved task state/progress and clear the interruption");

        var machineDown = await rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "machine",
            "machine-alpha", "The selected machine is suspended.", owner).ConfigureAwait(false);
        Expect(machineDown.Interrupted && !machineDown.MachineAvailable &&
               machineDown.InterruptionKind == "machine" && !machineDown.WorkContinued,
            "unavailable selected machine did not interrupt active work");
        var providerDown = await rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "provider",
            "provider-gamma", "The selected provider is offline.", owner).ConfigureAwait(false);
        Expect(providerDown.Interrupted && !providerDown.MachineAvailable && !providerDown.ProviderAvailable &&
               providerDown.InterruptionKind == "provider" && !providerDown.WorkContinued,
            "a second unavailable selected resource did not retain interruption");
        var machineUp = await rt.HavenActiveWork.ReportAvailableAsync("work-haven-1", "machine", owner).ConfigureAwait(false);
        Expect(machineUp.Interrupted && machineUp.MachineAvailable && !machineUp.ProviderAvailable &&
               !machineUp.WorkContinued &&
               (machineUp.Message ?? string.Empty).Contains("another selected resource remains unavailable", StringComparison.OrdinalIgnoreCase),
            "partial resource recovery incorrectly ended interruption");
        var allUp = await rt.HavenActiveWork.ReportAvailableAsync("work-haven-1", "provider", owner).ConfigureAwait(false);
        Expect(!allUp.Interrupted && allUp.MachineAvailable && allUp.ProviderAvailable && allUp.ModelAvailable &&
               allUp.State == "running" && allUp.WorkContinued,
            "full selected-resource recovery did not restore active work");

        await ExpectV10Async(
            () => rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "model", "wrong-model", "offline", owner),
            "haven-active-work.resource_not_selected", "unavailability for a non-selected model").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "network", "net-1", "offline", owner),
            "haven-active-work.resource_kind_invalid", "unavailability for an invalid resource kind").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.StartAsync(new HavenActiveWorkStartRequest(
                "work-haven-1", "task-haven-other", "Other task", "task-icon", "running", "Other activity",
                "ws-other", "page-other", "", [], policy, "m", "mo", "p"), owner),
            "haven-active-work.exists", "duplicate active-work identity").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.StartAsync(new HavenActiveWorkStartRequest(
                "work-haven-other", "task-haven-1", "Duplicate task", "task-icon", "running", "Other activity",
                "ws-other", "page-other", "", [], policy, "m", "mo", "p"), owner),
            "haven-active-work.task_exists", "duplicate active-work task").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.StartAsync(new HavenActiveWorkStartRequest(
                "work-haven-bad", "task-haven-bad", "Bad state", "task-icon", "exploded", "Other activity",
                "ws-bad", "page-bad", "", [], policy, "m", "mo", "p"), owner),
            "haven-active-work.state_invalid", "invalid active-work state").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-haven-active-work-stranger",
            PrincipalKind.User, "Haven Active Work Stranger", "haven-active-work-stranger-pass").ConfigureAwait(false);
        Expect((await rt.HavenActiveWork.ListAsync(stranger).ConfigureAwait(false)).Count == 0,
            "foreign principal saw another principal's active-work list");
        await ExpectV10Async(
            () => rt.HavenActiveWork.InspectAsync("work-haven-1", stranger),
            "haven-active-work.not_found", "foreign active-work inspect").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.OpenAsync("work-haven-1", stranger),
            "haven-active-work.not_found", "foreign active-work open").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.ReturnToAppAsync("work-haven-1", "app.spaces", stranger),
            "haven-active-work.not_found", "foreign active-work return").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.ReportUnavailableAsync("work-haven-1", "model", "model-beta", "offline", stranger),
            "haven-active-work.not_found", "foreign active-work interruption").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.HavenActiveWork.InspectAsync("work-missing", owner),
            "haven-active-work.not_found", "unknown active-work inspect").ConfigureAwait(false);

        var finalList = await rt.HavenActiveWork.ListAsync(owner).ConfigureAwait(false);
        Expect(finalList.Count == 1 && finalList[0].WorkId == "work-haven-1" &&
               finalList[0].TaskTitle == "Prepare quarterly report" &&
               finalList[0].StateBadge == "Running" &&
               finalList[0].ExecutionPolicy == policy && finalList[0].ExecutionPolicyInEffect &&
               finalList[0].Workspace.Draft == "Draft quarterly report content" &&
               finalList[0].Workspace.PendingDecisions.SequenceEqual(pending, StringComparer.Ordinal),
            "final active-work list lost task identity, execution policy, workspace or pending decisions");

        return "Haven active-work items show task icon/title, a labelled state badge and smaller latest-activity line; opening presents the same task title and selected state in its restored workspace with pending decisions and a recognisable return destination independent of transient status; returning to another app or closing the view leaves the recorded execution policy in effect; unavailable selected machine/model/provider shows interruption and preserves saved progress/workspace/decisions instead of implying work continued, with restoration on recovery and neutral not-found for foreign/unknown work";
    }

    private async Task<string> AssumptionsBankFiltersAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        static AssumptionCreateRequest BankRequest(string id, string proposition, string scope,
            string bankSupport, string priority, string project, string conversation,
            string affectedStep, string evidenceExplanation) =>
            new(
                id,
                "task-bank-1",
                conversation,
                proposition,
                scope,
                "source-" + id,
                ["project", "team"],
                [affectedStep],
                SourceAvailable: true,
                EvidenceExplanation: evidenceExplanation,
                ProjectId: project,
                RecordedBy: "actor-bank",
                BankSupport: bankSupport,
                Priority: priority);

        _ = await rt.AssumptionReviews.CreateAsync(
            BankRequest("bank-a", "The roadmap uses local data", "project", "Tentative", "high",
                "proj-atlas", "conv-alpha", "plan-step-1", "Local evidence and plan step one."), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            BankRequest("bank-b", "The roadmap uses remote data", "team", "Confirmed", "normal",
                "proj-beta", "conv-beta", "review-step-2", "Remote evidence and review step two."), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.ConfirmAsync("bank-b", "The roadmap uses remote data", "team", "1", owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            BankRequest("bank-c", "The roadmap uses shared data", "project", "Tentative", "low",
                "proj-atlas", "conv-gamma", "correction-step-3", "Shared evidence and correction step three."), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.OpenCorrectionAsync("bank-c", owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.SaveCorrectionAsync("bank-c",
            new CorrectionSaveRequest("The roadmap uses reviewed shared data", "project", "1"), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            BankRequest("bank-d", "The roadmap uses legacy data", "team", "Stale", "normal",
                "proj-gamma", "conv-delta", "legacy-step-4", "Legacy evidence and step four."), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.DismissReviewAsync("bank-d", owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            BankRequest("bank-e", "The roadmap uses withdrawn data", "project", "Retracted", "normal",
                "proj-delta", "conv-epsilon", "withdrawn-step-5", "Withdrawn evidence and step five."), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("bank-other-task", "task-bank-2", "conv-other",
                "The other task roadmap assumption", "project", "source-other", ["project"], ["other-step"],
                EvidenceExplanation: "Other task evidence.", ProjectId: "proj-other"), owner).ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-assumption-bank-stranger",
            PrincipalKind.User, "Assumption Bank Stranger", "assumption-bank-stranger-pass").ConfigureAwait(false);
        _ = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("bank-foreign", "task-bank-1", "conv-foreign",
                "Secret foreign assumption roadmap", "project", "source-foreign", ["project"], ["secret-step"],
                EvidenceExplanation: "Secret foreign evidence.", ProjectId: "proj-foreign",
                BankSupport: "Tentative"), stranger).ConfigureAwait(false);

        var before = await rt.AssumptionReviews.InspectAsync("bank-a", owner).ConfigureAwait(false);
        var bank = await rt.AssumptionBank.OpenAsync(
            new AssumptionBankOpenRequest("task-bank-1", TaskTitle: "Quarterly planning",
                AgentName: "Atlas Agent", TaskScope: "project:atlas / task-bank-1"), owner).ConfigureAwait(false);
        Expect(bank.Workspace == "task-record-workspace" && bank.UsesTaskRecordWorkspace &&
               bank.SpaceRail.Position == "far-left" && bank.SpaceRail.Appearance == "narrow" &&
               bank.SpaceRail.Width == "narrow" && bank.SpaceRail.Narrow &&
               bank.Sidebar.Position == "adjacent-left" &&
               bank.Sidebar.Appearance == "shared-space-navigation" &&
               bank.Sidebar.UsesSharedSpaceNavigation &&
               bank.Sidebar.AgentName == "Atlas Agent" &&
               bank.Sidebar.AgentIcon == "outlined-monitor-clicking-pointer" &&
               bank.Sidebar.SelectedTaskTitle == "Quarterly planning" &&
               bank.Sidebar.TaskId == "task-bank-1" &&
               bank.Sidebar.TaskIdTextSize == "smaller" &&
               bank.Sidebar.SelectedRowId == "assumptions" &&
               bank.Sidebar.Rows.Select(row => row.Label).SequenceEqual(
                   ["Goal & Plan", "Action Log", "Assumptions", "Outputs", "Compaction"], StringComparer.Ordinal) &&
               bank.Sidebar.Rows.Count(row => row.Selected) == 1 &&
               bank.Sidebar.Rows.Single(row => row.Selected).RowId == "assumptions" &&
               bank.Main.TaskScope == "project:atlas / task-bank-1" &&
               bank.Main.TaskScopePosition == "above-heading" &&
               bank.Main.Heading == "Assumptions Bank" &&
               bank.Main.KnowledgeWorkspaceAction.ActionId == "knowledge-workspace" &&
               bank.Main.KnowledgeWorkspaceAction.Label == "Knowledge workspace" &&
               bank.Main.KnowledgeWorkspaceAction.Icon == "book-marked" &&
               bank.Main.KnowledgeWorkspaceAction.Enabled &&
               bank.Main.KnowledgeWorkspaceActionPosition == "upper-right" &&
               !bank.Main.Empty && bank.Main.MatchingRecordCount == 5 &&
               bank.Main.MatchingRecordCountLabel == "5 matching assumptions" &&
               bank.Main.Cards.Count == 5 &&
               bank.Main.Cards.All(card => card.AssumptionId != "bank-foreign" &&
                   card.AssumptionId != "bank-other-task" &&
                   !card.Snippet.Contains("Secret", StringComparison.OrdinalIgnoreCase)) &&
               !bank.FilteringEditedAssumptions,
            "Assumptions Bank did not render task-record workspace, Space rail/sidebar selection, heading/Knowledge action or authorised-scoped count/cards");

        var firstRow = bank.Main.FirstFilterRow;
        Expect(firstRow.Count == 4 &&
               firstRow.Select(filter => filter.Label).SequenceEqual(
                   ["Search", "Scope", "Support", "Review"], StringComparer.Ordinal) &&
               firstRow[0].Kind == "search" &&
               firstRow[0].Placeholder == "Search assumptions or evidence" &&
               firstRow[1].Options.Select(option => option.Label).SequenceEqual(
                   ["All", "project", "team"], StringComparer.Ordinal) &&
               firstRow[2].Options.Select(option => option.Label).SequenceEqual(
                   ["All", "Tentative", "Confirmed", "Corrected", "Stale", "Retracted"], StringComparer.Ordinal) &&
               firstRow[3].Options.Select(option => option.Label).SequenceEqual(
                   ["All", "Unreviewed", "Reviewed", "Dismissed"], StringComparer.Ordinal) &&
               firstRow[2].SelectedValue == "All" && firstRow[3].SelectedValue == "All",
            "first filter row did not place Search/Scope/Support/Review with the required placeholders and option sets");
        var more = bank.Main.MoreFilters;
        Expect(more.DisclosureId == "more-filters" && more.Label == "More filters" &&
               more.InitiallyExpanded && more.Expanded &&
               more.Filters.Select(filter => filter.Label).SequenceEqual(
                   ["Review priority", "Project / conversation", "Affected work", "Time"], StringComparer.Ordinal) &&
               more.ClearFiltersAction.ActionId == "clear-filters" &&
               more.ClearFiltersAction.Label == "Clear filters" &&
               more.ClearFiltersAction.Icon == "x" &&
               !more.ClearFiltersAction.Enabled && more.ClearFiltersAction.Quieter,
            "initially expanded More filters did not contain priority/project-conversation/affected-work/time filters and X-marked Clear filters");

        async Task<AssumptionBankView> Query(string? search = null, string? scope = null,
            string support = "All", string review = "All", string? priority = null,
            string? projectConversation = null, string? affectedWork = null, string? time = null,
            bool moreExpanded = true, bool narrow = false, bool clear = false) =>
            await rt.AssumptionBank.OpenAsync(
                new AssumptionBankOpenRequest("task-bank-1", TaskTitle: "Quarterly planning",
                    AgentName: "Atlas Agent", TaskScope: "project:atlas / task-bank-1",
                    Search: search, Scope: scope, Support: support, Review: review,
                    ReviewPriority: priority, ProjectConversation: projectConversation,
                    AffectedWork: affectedWork, Time: time, MoreFiltersExpanded: moreExpanded,
                    NarrowLayout: narrow, ClearFilters: clear), owner).ConfigureAwait(false);

        var bySearch = await Query(search: "remote").ConfigureAwait(false);
        Expect(bySearch.Main.MatchingRecordCount == 1 && bySearch.Main.Cards.Count == 1 &&
               bySearch.Main.Cards[0].AssumptionId == "bank-b" &&
               bySearch.Main.Cards[0].Snippet.Contains("remote", StringComparison.OrdinalIgnoreCase) &&
               bySearch.Main.FirstFilterRow[0].SelectedValue == "remote" &&
               bySearch.Main.MoreFilters.ClearFiltersAction.Enabled,
            "Search did not filter to the matching record or expose its snippet");
        var byScope = await Query(scope: "team").ConfigureAwait(false);
        Expect(byScope.Main.MatchingRecordCount == 2 &&
               byScope.Main.Cards.Select(card => card.AssumptionId).OrderBy(id => id, StringComparer.Ordinal)
                   .SequenceEqual(["bank-b", "bank-d"], StringComparer.Ordinal) &&
               byScope.Main.Cards.All(card => card.Scope == "team") &&
               byScope.Main.FirstFilterRow[1].SelectedValue == "team",
            "Scope filter did not restrict inspected records to the team scope");
        var supportExpectations = new Dictionary<string, string>
        {
            ["Tentative"] = "bank-a",
            ["Confirmed"] = "bank-b",
            ["Corrected"] = "bank-c",
            ["Stale"] = "bank-d",
            ["Retracted"] = "bank-e"
        };
        foreach (var pair in supportExpectations)
        {
            var supportView = await Query(support: pair.Key).ConfigureAwait(false);
            Expect(supportView.Main.MatchingRecordCount == 1 &&
                   supportView.Main.Cards.Count == 1 &&
                   supportView.Main.Cards[0].AssumptionId == pair.Value &&
                   supportView.Main.Cards[0].Support == pair.Key,
                $"Support filter {pair.Key} did not return its single matching record");
        }

        var byReviewed = await Query(review: "Reviewed").ConfigureAwait(false);
        Expect(byReviewed.Main.MatchingRecordCount == 1 && byReviewed.Main.Cards[0].AssumptionId == "bank-b",
            "Review Reviewed filter did not return the confirmed record");
        var byDismissed = await Query(review: "Dismissed").ConfigureAwait(false);
        Expect(byDismissed.Main.MatchingRecordCount == 1 && byDismissed.Main.Cards[0].AssumptionId == "bank-d",
            "Review Dismissed filter did not return the dismissed-record review");
        var byUnreviewed = await Query(review: "Unreviewed").ConfigureAwait(false);
        Expect(byUnreviewed.Main.MatchingRecordCount == 3 &&
               byUnreviewed.Main.Cards.All(card => card.AssumptionId != "bank-b" && card.AssumptionId != "bank-d") &&
               byUnreviewed.Main.Cards.All(card => card.Review == "Unreviewed"),
            "Review Unreviewed filter did not exclude reviewed and dismissed records");

        var byPriority = await Query(priority: "High").ConfigureAwait(false);
        Expect(byPriority.Main.MatchingRecordCount == 1 && byPriority.Main.Cards[0].AssumptionId == "bank-a" &&
               byPriority.Main.Cards[0].Priority == "High priority",
            "Review priority filter did not restrict records");
        var byProject = await Query(projectConversation: "proj-atlas").ConfigureAwait(false);
        Expect(byProject.Main.MatchingRecordCount == 2 &&
               byProject.Main.Cards.Select(card => card.AssumptionId).OrderBy(id => id, StringComparer.Ordinal)
                   .SequenceEqual(["bank-a", "bank-c"], StringComparer.Ordinal),
            "Project / conversation filter did not restrict records");
        var byConversation = await Query(projectConversation: "conv-gamma").ConfigureAwait(false);
        Expect(byConversation.Main.MatchingRecordCount == 1 && byConversation.Main.Cards[0].AssumptionId == "bank-c",
            "Project / conversation filter did not match the conversation identity");
        var byAffected = await Query(affectedWork: "correction-step-3").ConfigureAwait(false);
        Expect(byAffected.Main.MatchingRecordCount == 1 && byAffected.Main.Cards[0].AssumptionId == "bank-c",
            "Affected work filter did not match the dependent work step");
        foreach (var timeLabel in new[] { "Today", "Last 7 days", "Last 30 days", "All" })
        {
            var byTime = await Query(time: timeLabel).ConfigureAwait(false);
            Expect(byTime.Main.MatchingRecordCount == 5,
                $"Time filter {timeLabel} did not retain the recent records");
        }

        var combined = await Query(scope: "team", support: "Stale", review: "Dismissed").ConfigureAwait(false);
        Expect(combined.Main.MatchingRecordCount == 1 && combined.Main.Cards[0].AssumptionId == "bank-d",
            "combined filters did not intersect to the matching record");
        var cleared = await Query(search: "no-such-assumption", support: "Retracted", clear: true).ConfigureAwait(false);
        Expect(cleared.Main.MatchingRecordCount == 5 &&
               cleared.Main.FirstFilterRow[0].SelectedValue == string.Empty &&
               cleared.Main.FirstFilterRow[1].SelectedValue == "All" &&
               cleared.Main.FirstFilterRow[2].SelectedValue == "All" &&
               cleared.Main.FirstFilterRow[3].SelectedValue == "All" &&
               !cleared.Main.MoreFilters.ClearFiltersEnabled &&
               !cleared.Main.MoreFilters.ClearFiltersAction.Enabled,
            "Clear filters did not restore unfiltered records and reset filter selections");

        var empty = await Query(search: "no-matching-assumption-xyz").ConfigureAwait(false);
        Expect(empty.Main.Empty && empty.Main.MatchingRecordCount == 0 &&
               empty.Main.Cards.Count == 0 &&
               empty.Main.EmptyStateTitle == "No assumptions match" &&
               (empty.Main.EmptyStateGuidance ?? string.Empty).Contains("Adjust or clear", StringComparison.OrdinalIgnoreCase) &&
               empty.Main.EmptyStateClearFiltersAction is not null &&
               empty.Main.EmptyStateClearFiltersAction.Label == "Clear filters" &&
               empty.Main.EmptyStateClearFiltersAction.Icon == "x" &&
               empty.Main.MatchingRecordCountLabel == "0 matching assumptions",
            "empty collection did not show No assumptions match with adjust/clear guidance");

        var collapsed = await Query(moreExpanded: false).ConfigureAwait(false);
        Expect(!collapsed.Main.MoreFilters.Expanded &&
               collapsed.Main.MoreFilters.Filters.Select(filter => filter.Label).SequenceEqual(
                   ["Review priority", "Project / conversation", "Affected work", "Time"], StringComparer.Ordinal),
            "More filters disclosure did not retain its labelled controls when collapsed");

        var narrow = await Query(scope: "team", narrow: true).ConfigureAwait(false);
        Expect(narrow.FilterLayout == "single-column" &&
               narrow.LayoutMode == "narrow-single-column" &&
               narrow.Main.FirstFilterRow.Select(filter => filter.Label).SequenceEqual(
                   firstRow.Select(filter => filter.Label), StringComparer.Ordinal) &&
               narrow.Main.FirstFilterRow.Select(filter => filter.FilterId).SequenceEqual(
                   firstRow.Select(filter => filter.FilterId), StringComparer.Ordinal) &&
               narrow.Main.FirstFilterRow[2].Options.Select(option => option.Label).SequenceEqual(
                   firstRow[2].Options.Select(option => option.Label), StringComparer.Ordinal) &&
               narrow.Main.FirstFilterRow[3].Options.Select(option => option.Label).SequenceEqual(
                   firstRow[3].Options.Select(option => option.Label), StringComparer.Ordinal) &&
               narrow.Main.MoreFilters.Filters.Select(filter => filter.Label).SequenceEqual(
                   more.Filters.Select(filter => filter.Label), StringComparer.Ordinal) &&
               narrow.Main.MatchingRecordCount == 2,
            "narrow layout did not retain the same labelled controls in a single column");

        var after = await rt.AssumptionReviews.InspectAsync("bank-a", owner).ConfigureAwait(false);
        Expect(after.Proposition == before.Proposition && after.Revision == before.Revision &&
               after.ReviewState == before.ReviewState &&
               after.Badges is not null && before.Badges is not null &&
               after.Badges.SequenceEqual(before.Badges) &&
               after.Confirmed == before.Confirmed,
            "filtering or opening the Assumptions Bank edited an assumption record");

        var strangerBank = await rt.AssumptionBank.OpenAsync(
            new AssumptionBankOpenRequest("task-bank-1"), stranger).ConfigureAwait(false);
        Expect(strangerBank.Main.MatchingRecordCount == 1 &&
               strangerBank.Main.Cards.Count == 1 &&
               strangerBank.Main.Cards[0].AssumptionId == "bank-foreign" &&
               strangerBank.Main.Cards.All(card => card.AssumptionId != "bank-a" &&
                   !card.Heading.Contains("roadmap uses local", StringComparison.OrdinalIgnoreCase)),
            "foreign principal count or cards included another principal's assumptions");
        var ownerSecret = await Query(search: "Secret foreign").ConfigureAwait(false);
        Expect(ownerSecret.Main.MatchingRecordCount == 0 && ownerSecret.Main.Empty,
            "owner search found a foreign principal's assumption or snippet");

        await ExpectV10Async(
            () => rt.AssumptionBank.OpenAsync(new AssumptionBankOpenRequest("task-bank-1", Support: "Bogus"), owner),
            "assumption.bank_filter_invalid", "invalid Support filter").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionBank.OpenAsync(new AssumptionBankOpenRequest("task-bank-1", Review: "Bogus"), owner),
            "assumption.bank_filter_invalid", "invalid Review filter").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.CreateAsync(
                new AssumptionCreateRequest("bank-invalid-support", "task-bank-1", "conv-invalid",
                    "Invalid support assumption", "project", "source-invalid", ["project"], [],
                    BankSupport: "Bogus"), owner),
            "assumption.bank_support_invalid", "invalid bank support category").ConfigureAwait(false);

        return "Assumptions Bank uses the task-record workspace with the narrow Space rail at the far left and the adjacent shared Space navigation sidebar showing the Agent name with an outlined monitor/clicking pointer, selected task title and smaller TaskID, Goal & Plan, Action Log, Assumptions (selected), Outputs and Compaction; the main area places the current task scope above the Assumptions Bank heading with a book-marked Knowledge workspace action at the upper right; the first filter row has Search (placeholder Search assumptions or evidence), Scope, Support (All/Tentative/Confirmed/Corrected/Stale/Retracted) and Review (All/Unreviewed/Reviewed/Dismissed); the initially expanded More filters disclosure holds Review priority, Project / conversation, Affected work and Time followed by X-marked Clear filters; a matching-record count sits above the card collection; filtering changes only inspected records with counts/snippets restricted to the principal's authorised scope and never edits assumptions; no matches shows No assumptions match with adjust/clear guidance; narrow layouts keep the same labelled controls in a single column";
    }

    private async Task<string> AssumptionCardsProvenanceAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var created = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest(
                "verify-assumption-card-1",
                "task-card-1",
                "conv-card-1",
                "The report uses the cached template",
                "project",
                "source-r7",
                ["project", "team"],
                ["step-a", "step-b"],
                ["out-1"],
                ["rcpt-1"],
                ["step-z"],
                CompactionCandidate: false,
                Consequence: "Readers may see the older template until the assumption is corrected.",
                Reversibility: "Correcting the assumption updates dependent steps without rewriting retained outputs.",
                Support: "supported",
                Priority: "high",
                ProjectId: "proj-atlas",
                RecordedBy: "actor-maya",
                ContextRevision: "ctx-r3",
                SourceAvailable: true,
                SourceText: "Template text at exact source revision r7.",
                EvidenceExplanation: "The rendered output and two dependent steps rely on this assumption.",
                SourceExplanation: "The evidence opens the exact recorded source and context revisions.",
                EvidenceReferences: ["ev-1", "ev-2"],
                AffectedStepDeclarations:
                [
                    new AffectedStepDeclaration("step-a", "planned", ["out-1"], ["rcpt-1"]),
                    new AffectedStepDeclaration("step-b", "waiting", ["out-2"], ["rcpt-2"])
                ]), owner).ConfigureAwait(false);
        Expect(created.CardLayout == "stacked-rounded-cards" &&
               created.CardHeading == "The report uses the cached template" &&
               created.IdentityLine == "verify-assumption-card-1" &&
               created.SourceRevisionLine == "source-r7" &&
               created.Badges is not null && created.Badges.Count == 3 &&
               created.Badges[0] == new AssumptionBadgeView("support", "Supported") &&
               created.Badges[1] == new AssumptionBadgeView("review", "Pending review") &&
               created.Badges[2] == new AssumptionBadgeView("priority", "High priority") &&
               created.SupportBadge == "Supported" && created.ReviewBadge == "Pending review" &&
               created.PriorityBadge == "High priority" &&
               created.DetailRows is not null && created.DetailRows.Count == 3 &&
               created.DetailRows[0] == new AssumptionDetailRow("Scope / revision", "project / r1") &&
               created.DetailRows[1].Label == "Recorded by" &&
               created.DetailRows[1].Value.Contains("actor-maya", StringComparison.Ordinal) &&
               created.DetailRows[2] == new AssumptionDetailRow("Project / conversation", "proj-atlas / conv-card-1") &&
               created.LowerLayout == "two-columns" &&
               created.LeftColumnTitle == "Consequence and reversibility" &&
               created.ConsequenceColumnTitle == "Consequence" &&
               (created.Consequence ?? string.Empty).Contains("older template", StringComparison.Ordinal) &&
               (created.Reversibility ?? string.Empty).Contains("Correcting", StringComparison.Ordinal) &&
               created.RightColumnTitle == "Evidence & affected work" &&
               (created.EvidenceExplanation ?? string.Empty).Contains("rendered output", StringComparison.OrdinalIgnoreCase) &&
               created.SourceActionId == "source-context" &&
               created.SourceActionLabel == "Source & context" &&
               created.SourceActionIcon == "open-book" && created.SourceAvailable &&
               created.EvidenceUnavailableReason is null &&
               created.DependentWorkActionId == "dependent-work" &&
               created.DependentWorkActionLabel == "Dependent work" &&
               created.DependentWorkActionIcon == "branch" &&
               created.ActionRow.Any(action => action.ActionId == "history-provenance" &&
                   action.Label == "History & provenance" && action.Icon == "history") &&
               !created.GrantsSourceAccess && !created.GrantsExternalEffectPermission,
            "assumption card did not render stacked rounded heading/identity/source revision, separate badges, label/value rows, two columns and evidence/dependent actions");

        var sourceDrawer = await rt.AssumptionReviews.OpenSourceContextAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        Expect(sourceDrawer.DrawerOpen && sourceDrawer.Title == "Source & context" &&
               sourceDrawer.Icon == "open-book" && sourceDrawer.SourceAvailable &&
               sourceDrawer.SourceState == "available" &&
               sourceDrawer.SourceRevision == "source-r7" &&
               sourceDrawer.ContextRevision == "ctx-r3" &&
               (sourceDrawer.Explanation ?? string.Empty).Contains("exact recorded source and context", StringComparison.OrdinalIgnoreCase) &&
               sourceDrawer.SourceText == "Template text at exact source revision r7." &&
               !sourceDrawer.ReconstructedSourceText &&
               !sourceDrawer.GrantsSourceAccess && !sourceDrawer.GrantsExternalEffectPermission,
            "available evidence did not open Source & context with exact source/context revisions and without granting access");

        var dependentDrawer = await rt.AssumptionReviews.OpenDependentWorkDrawerAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        Expect(dependentDrawer.DrawerOpen && dependentDrawer.Icon == "branch" &&
               dependentDrawer.TaskId == "task-card-1" &&
               dependentDrawer.PlanId == "plan-task-card-1" &&
               dependentDrawer.StepCards.Count == 2 &&
               dependentDrawer.StepCards[0].StepId == "step-a" &&
               dependentDrawer.StepCards[0].State == "planned" &&
               dependentDrawer.StepCards[0].Outputs.SequenceEqual(["out-1"], StringComparer.Ordinal) &&
               dependentDrawer.StepCards[0].Evidence.SequenceEqual(["rcpt-1"], StringComparer.Ordinal) &&
               dependentDrawer.StepCards[1].StepId == "step-b" &&
               dependentDrawer.StepCards[1].State == "waiting" &&
               dependentDrawer.StepCards[1].Outputs.SequenceEqual(["out-2"], StringComparer.Ordinal) &&
               dependentDrawer.StepCards[1].Evidence.SequenceEqual(["rcpt-2"], StringComparer.Ordinal) &&
               dependentDrawer.Actions.Count == 2 &&
               dependentDrawer.Actions[0].ActionId == "open-plan" && dependentDrawer.Actions[0].Label == "Open plan" &&
               dependentDrawer.Actions[0].Icon == "map" && dependentDrawer.Actions[0].Enabled &&
               dependentDrawer.Actions[1].ActionId == "inspect-retained-output" &&
               dependentDrawer.Actions[1].Label == "Inspect retained output" &&
               dependentDrawer.Actions[1].Icon == "file" && dependentDrawer.Actions[1].Enabled &&
               !dependentDrawer.GrantsSourceAccess && !dependentDrawer.GrantsExternalEffectPermission,
            "dependent work did not open its drawer with task/plan identity, step/state/output/evidence cards and Open plan/Inspect retained output actions");

        var plan = await rt.AssumptionReviews.OpenDependentPlanAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        Expect(plan.Opened && plan.TaskId == "task-card-1" && plan.PlanId == "plan-task-card-1" &&
               plan.StepCards.Count == 2 && plan.StepCards[0].State == "planned" &&
               !plan.GrantsSourceAccess && !plan.GrantsExternalEffectPermission &&
               plan.Message.Contains("no source access", StringComparison.OrdinalIgnoreCase),
            "Open plan did not open the recorded dependent plan or grant permissions");
        var inspection = await rt.AssumptionReviews.InspectRetainedOutputAsync("verify-assumption-card-1", "out-1", owner).ConfigureAwait(false);
        Expect(inspection.Retained && inspection.StatusLabel == "Retained output" &&
               inspection.OutputId == "out-1" && !inspection.GrantsSourceAccess &&
               !inspection.GrantsExternalEffectPermission &&
               inspection.Message.Contains("retained output remains inspectable", StringComparison.OrdinalIgnoreCase),
            "Inspect retained output did not inspect the retained output without granting access");
        await ExpectV10Async(
            () => rt.AssumptionReviews.InspectRetainedOutputAsync("verify-assumption-card-1", "out-missing", owner),
            "assumption.output_not_retained", "inspecting an unretained output").ConfigureAwait(false);

        var initialHistory = await rt.AssumptionReviews.OpenHistoryProvenanceAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        Expect(initialHistory.DrawerOpen && initialHistory.Title == "History & provenance" &&
               initialHistory.Icon == "history" &&
               initialHistory.CurrentProposition == "The report uses the cached template" &&
               initialHistory.CurrentRevision == "1" &&
               initialHistory.Blocks.Count == 1 && initialHistory.Blocks[0].Current &&
               initialHistory.Blocks[0].Proposition == "The report uses the cached template" &&
               initialHistory.Blocks[0].Scope == "project" &&
               initialHistory.Blocks[0].Support == "supported" &&
               initialHistory.Blocks[0].ReviewState == "pending-review",
            "history drawer did not open the current proposition block with support, scope and review status");

        _ = await rt.AssumptionReviews.OpenCorrectionAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.SaveCorrectionAsync("verify-assumption-card-1",
            new CorrectionSaveRequest("The report uses the current template", "team", "1"), owner).ConfigureAwait(false);
        var history = await rt.AssumptionReviews.OpenHistoryProvenanceAsync("verify-assumption-card-1", owner).ConfigureAwait(false);
        Expect(history.CurrentProposition == "The report uses the current template" &&
               history.CurrentRevision == "2" && history.Blocks.Count == 2 &&
               history.Blocks[0].Current && history.Blocks[0].Revision == "2" &&
               history.Blocks[0].Proposition == "The report uses the current template" &&
               history.Blocks[0].Scope == "team" &&
               !history.Blocks[1].Current && history.Blocks[1].Revision == "1" &&
               history.Blocks[1].Proposition == "The report uses the cached template" &&
               history.Blocks[1].Support == "supported" &&
               history.Blocks[1].Priority == "high" &&
               history.Blocks[1].Scope == "project" &&
               history.Blocks[1].ReviewState == "pending-review" &&
               history.Blocks[1].RecordedBy == "actor-maya",
            "history drawer did not retain the earlier revision block with its original support, scope and review status");

        var missing = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest(
                "verify-assumption-card-missing",
                "task-card-2",
                "conv-card-2",
                "The deleted source still applies",
                "project",
                "source-r9",
                ["project"],
                ["step-c"],
                SourceAvailable: false,
                SourceUnavailableState: "missing",
                SourceUnavailableReason: "The linked source was deleted; no copy was retained.",
                SourceText: "This text must never be returned for a missing source."), owner).ConfigureAwait(false);
        Expect(missing.SourceActionLabel == "Evidence unavailable" && !missing.SourceAvailable &&
               !missing.GrantsSourceAccess &&
               (missing.EvidenceUnavailableReason ?? string.Empty).Contains("deleted", StringComparison.OrdinalIgnoreCase) &&
               missing.Badges is not null && missing.Badges[0] == new AssumptionBadgeView("support", "Supported"),
            "missing source did not change the source action to Evidence unavailable");
        var missingDrawer = await rt.AssumptionReviews.OpenSourceContextAsync("verify-assumption-card-missing", owner).ConfigureAwait(false);
        Expect(missingDrawer.DrawerOpen && missingDrawer.Title == "Evidence unavailable" &&
               !missingDrawer.SourceAvailable && missingDrawer.SourceState == "missing" &&
               missingDrawer.SourceText is null && !missingDrawer.ReconstructedSourceText &&
               missingDrawer.SourceRevision is null && missingDrawer.ContextRevision is null &&
               (missingDrawer.Explanation ?? string.Empty).Contains("deleted", StringComparison.OrdinalIgnoreCase) &&
               !missingDrawer.GrantsSourceAccess && !missingDrawer.GrantsExternalEffectPermission,
            "missing source drawer did not explain unavailability without reconstructing source text");

        _ = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest(
                "verify-assumption-card-revoked",
                "task-card-3",
                "conv-card-3",
                "The revoked source still applies",
                "project",
                "source-r11",
                ["project"],
                ["step-d"],
                SourceAvailable: true,
                SourceText: "Private source text that must be dropped when revoked."), owner).ConfigureAwait(false);
        var revoked = await rt.AssumptionReviews.RevokeSourceAsync("verify-assumption-card-revoked",
            "Owner revoked the source after recording.", owner).ConfigureAwait(false);
        Expect(revoked.SourceActionLabel == "Evidence unavailable" && !revoked.SourceAvailable &&
               revoked.SourceRevisionLine == "source-r11" &&
               (revoked.EvidenceUnavailableReason ?? string.Empty).Contains("revoked", StringComparison.OrdinalIgnoreCase),
            "revoked source did not change the source action to Evidence unavailable");
        var revokedDrawer = await rt.AssumptionReviews.OpenSourceContextAsync("verify-assumption-card-revoked", owner).ConfigureAwait(false);
        Expect(revokedDrawer.Title == "Evidence unavailable" && !revokedDrawer.SourceAvailable &&
               revokedDrawer.SourceState == "revoked" &&
               revokedDrawer.SourceText is null && !revokedDrawer.ReconstructedSourceText &&
               revokedDrawer.SourceRevision is null && revokedDrawer.ContextRevision is null &&
               (revokedDrawer.Explanation ?? string.Empty).Contains("revoked", StringComparison.OrdinalIgnoreCase) &&
               !revokedDrawer.GrantsSourceAccess && !revokedDrawer.GrantsExternalEffectPermission,
            "revoked source drawer did not explain unavailability without reconstructing source text");
        await ExpectV10Async(
            () => rt.AssumptionReviews.RevokeSourceAsync("verify-assumption-card-revoked", " ", owner),
            "value.reason.required", "revoking a source without a reason").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-assumption-card-stranger",
            PrincipalKind.User, "Assumption Card Stranger", "assumption-card-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenSourceContextAsync("verify-assumption-card-1", stranger),
            "assumption.permission_denied", "foreign source drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.RevokeSourceAsync("verify-assumption-card-1", "foreign revoke", stranger),
            "assumption.permission_denied", "foreign revoke source").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenDependentWorkDrawerAsync("verify-assumption-card-1", stranger),
            "assumption.permission_denied", "foreign dependent work drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenDependentPlanAsync("verify-assumption-card-1", stranger),
            "assumption.permission_denied", "foreign dependent plan").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.InspectRetainedOutputAsync("verify-assumption-card-1", "out-1", stranger),
            "assumption.permission_denied", "foreign retained output").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenHistoryProvenanceAsync("verify-assumption-card-1", stranger),
            "assumption.permission_denied", "foreign history drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenSourceContextAsync("verify-assumption-card-does-not-exist", owner),
            "assumption.not_found", "unknown assumption source drawer").ConfigureAwait(false);

        return "Assumptions render as stacked rounded cards with the proposition as heading, stable identity and source revision underneath, separate Support/Review/priority badges, label/value rows for Scope/revision, Recorded by actor/time and Project/conversation, and two lower columns: Consequence and Reversibility left, Evidence & affected work right; evidence places explanation above open-book Source & context and branch-marked Dependent work actions; missing or revoked sources change the action to Evidence unavailable with an explanatory drawer that never reconstructs source text; available evidence opens Source & context at exact source/context revisions; Dependent work opens its own drawer with task/plan identity, step/state/output/evidence cards and Open plan/Inspect retained output below; history-marked History & provenance opens the current proposition and earlier revision blocks with original support, scope and review status; none grants source access or external-effect permission";
    }

    private async Task<string> CorrectionReceivedApplyAsync()
    {
        var rt = _runtime;
        var owner = rt.OwnerContext;
        var a5 = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-correction-assumption-5", "verify-correction-task-5",
                "verify-correction-conv-5", "The cache is remote", "project", "source-rev-5",
                ["project", "team"], ["step-x", "step-y"], ["output-1", "output-2"],
                ["receipt-1", "receipt-2"], ["unrelated-step"], CompactionCandidate: true), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.OpenCorrectionAsync("verify-correction-assumption-5", owner).ConfigureAwait(false);
        var saved = await rt.AssumptionReviews.SaveCorrectionAsync("verify-correction-assumption-5",
            new CorrectionSaveRequest("The cache is local with TTL", "team", "1"), owner).ConfigureAwait(false);
        Expect(saved.Saved && saved.Assumption.CorrectionState == "received" &&
               saved.Assumption.CorrectionStateLabel == "Correction Received" &&
               saved.Assumption.CorrectionCalloutVisible &&
               saved.Assumption.CorrectionCalloutPlacement == "below-evidence-above-actions" &&
               (saved.Assumption.CorrectionCalloutExplanation ?? string.Empty).Contains("pending work has not yet adopted", StringComparison.OrdinalIgnoreCase) &&
               saved.Assumption.ReviewAffectedWorkActionVisible &&
               saved.Assumption.ReviewAffectedWorkActionLabel == "Review affected work" &&
               saved.Assumption.ReviewAffectedWorkIcon == "comparison-arrows" &&
               saved.Assumption.PendingApplicationButtonVisible &&
               !saved.Assumption.CorrectionApplied &&
               saved.Assumption.CorrectionId == "correction-verify-correction-assumption-5-r2" &&
               saved.Assumption.PreviousProposition == "The cache is remote" &&
               saved.Assumption.PreviousRevision == "1" &&
               saved.Assumption.PendingDraftRevision == "draft-1" &&
               saved.Assumption.CompactionCandidateHeld &&
               (saved.Assumption.CompactionHeldReason ?? string.Empty).Contains("repair and audit", StringComparison.OrdinalIgnoreCase) &&
               saved.Assumption.CompletedOutputs is not null &&
               saved.Assumption.CompletedOutputs.SequenceEqual(["output-1", "output-2"], StringComparer.Ordinal) &&
               saved.Assumption.EarlierReceipts is not null &&
               saved.Assumption.EarlierReceipts.SequenceEqual(["receipt-1", "receipt-2"], StringComparer.Ordinal) &&
               saved.Assumption.UnrelatedWork is not null &&
               saved.Assumption.UnrelatedWork.SequenceEqual(["unrelated-step"], StringComparer.Ordinal),
            "saved correction did not add Correction Received callout/Review affected work or retain history/outputs/unrelated work");

        var drawer = await rt.AssumptionReviews.OpenApplyCorrectionDrawerAsync("verify-correction-assumption-5", owner).ConfigureAwait(false);
        Expect(drawer.DrawerOpen && drawer.Title == "Apply correction to pending work" &&
               drawer.PanelLocation == "right" &&
               drawer.CorrectionId == "correction-verify-correction-assumption-5-r2" &&
               drawer.Revision == "2" && drawer.State == "received" && drawer.Scope == "team" &&
               drawer.EarlierInterpretation == "The cache is remote" && drawer.EarlierRevision == "1" &&
               drawer.CurrentCorrection == "The cache is local with TTL" && drawer.CurrentRevision == "2" &&
               drawer.AffectedFutureWork.SequenceEqual(["step-x", "step-y"], StringComparer.Ordinal) &&
               drawer.DependentStepStates.SequenceEqual(
                   ["step-x:waiting-for-correction", "step-y:waiting-for-correction"], StringComparer.Ordinal) &&
               drawer.PendingDraftChangeExplanation.Contains("proposed pending-draft change", StringComparison.OrdinalIgnoreCase) &&
               drawer.Actions.Count == 2 &&
               drawer.Actions[0] == new AssumptionActionView("apply-pending-draft", "Apply to pending draft", "check", true, false) &&
               drawer.Actions[1] == new AssumptionActionView("leave-received", "Leave received", "x", true, true) &&
               drawer.PendingApplicationButtonVisible && drawer.LeaveReceivedButtonVisible &&
               (drawer.HeldCompactionReason ?? string.Empty).Contains("repair and audit", StringComparison.OrdinalIgnoreCase) &&
               (drawer.HeldCompactionReason ?? string.Empty).Contains("stale context", StringComparison.OrdinalIgnoreCase),
            "Review affected work did not open the right-side Apply correction drawer with paired cards, dependent states/actions and held compaction");

        var leftReceived = await rt.AssumptionReviews.LeaveReceivedAsync("verify-correction-assumption-5", owner).ConfigureAwait(false);
        Expect(!leftReceived.DrawerOpen && leftReceived.CorrectionState == "received" &&
               !leftReceived.CorrectionApplied && leftReceived.PendingApplicationButtonVisible &&
               (leftReceived.Message ?? string.Empty).Contains("pending work has not adopted", StringComparison.OrdinalIgnoreCase),
            "Leave received did not close the drawer while keeping the correction pending adoption");

        _ = await rt.AssumptionReviews.OpenApplyCorrectionDrawerAsync("verify-correction-assumption-5", owner).ConfigureAwait(false);
        var applied = await rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-5",
            "draft-1", owner).ConfigureAwait(false);
        Expect(applied.Outcome == "applied" && applied.Applied && applied.DraftRevision == "draft-2" &&
               applied.AdoptedPlanReferences.SequenceEqual(
                   ["step-x@draft-2", "step-y@draft-2"], StringComparer.Ordinal) &&
               applied.AttributableActionId == "apply-correction-verify-correction-assumption-5-draft-2" &&
               applied.CompletedOutputsPreserved && applied.EarlierReceiptsPreserved &&
               !applied.UnrelatedWorkCancelled && applied.CompactionCandidateHeld &&
               (applied.HeldReason ?? string.Empty).Contains("repair and audit", StringComparison.OrdinalIgnoreCase) &&
               applied.Assumption.CorrectionState == "applied" &&
               applied.Assumption.CorrectionStateLabel == "Correction Applied" &&
               applied.Assumption.CorrectionApplied &&
               !applied.Assumption.PendingApplicationButtonVisible &&
               !applied.Assumption.ReviewAffectedWorkActionVisible &&
               !applied.Assumption.CorrectionCalloutVisible &&
               !applied.Assumption.DrawerOpen &&
               applied.Assumption.PendingDraftRevision == "draft-2" &&
               applied.Assumption.AdoptedPlanReferences is not null &&
               applied.Assumption.AdoptedPlanReferences.SequenceEqual(
                   ["step-x@draft-2", "step-y@draft-2"], StringComparer.Ordinal) &&
               applied.Assumption.CompletedOutputs is not null &&
               applied.Assumption.CompletedOutputs.SequenceEqual(["output-1", "output-2"], StringComparer.Ordinal) &&
               applied.Assumption.EarlierReceipts is not null &&
               applied.Assumption.EarlierReceipts.SequenceEqual(["receipt-1", "receipt-2"], StringComparer.Ordinal) &&
               applied.Assumption.UnrelatedWork is not null &&
               applied.Assumption.UnrelatedWork.SequenceEqual(["unrelated-step"], StringComparer.Ordinal) &&
               applied.Message.Contains("new draft revision", StringComparison.OrdinalIgnoreCase) &&
               applied.Message.Contains("attributable action", StringComparison.OrdinalIgnoreCase) &&
               applied.Message.Contains("unrelated work is not cancelled", StringComparison.OrdinalIgnoreCase),
            "Apply to pending draft did not create a new draft revision, update future plan references or preserve outputs/receipts/unrelated work");
        var inspectedApplied = await rt.AssumptionReviews.InspectAsync("verify-correction-assumption-5", owner).ConfigureAwait(false);
        Expect(inspectedApplied.CorrectionState == "applied" &&
               inspectedApplied.CorrectionStateLabel == "Correction Applied" &&
               !inspectedApplied.PendingApplicationButtonVisible &&
               inspectedApplied.PendingDraftRevision == "draft-2" &&
               inspectedApplied.CompletedOutputs is not null &&
               inspectedApplied.CompletedOutputs.Count == 2 &&
               inspectedApplied.EarlierReceipts is not null &&
               inspectedApplied.EarlierReceipts.Count == 2 &&
               inspectedApplied.UnrelatedWork is not null &&
               inspectedApplied.UnrelatedWork.Count == 1,
            "applied correction state and retained outputs/receipts were not persisted");
        await ExpectV10Async(
            () => rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-5", "draft-2", owner),
            "assumption.no_received_correction", "applying an already applied correction").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenApplyCorrectionDrawerAsync("verify-correction-assumption-5", owner),
            "assumption.no_received_correction", "opening apply drawer after correction applied").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.LeaveReceivedAsync("verify-correction-assumption-5", owner),
            "assumption.no_received_correction", "leaving received after correction applied").ConfigureAwait(false);

        _ = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-correction-assumption-6", "verify-correction-task-6",
                "verify-correction-conv-6", "The queue is remote", "project", "source-rev-6",
                ["project", "team"], ["step-z"]), owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.OpenCorrectionAsync("verify-correction-assumption-6", owner).ConfigureAwait(false);
        _ = await rt.AssumptionReviews.SaveCorrectionAsync("verify-correction-assumption-6",
            new CorrectionSaveRequest("The queue is local", "team", "1"), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-6", "draft-99", owner),
            "assumption.stale_draft_revision", "applying against a stale pending draft revision").ConfigureAwait(false);
        var normalApplied = await rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-6",
            "draft-1", owner).ConfigureAwait(false);
        Expect(normalApplied.Applied && normalApplied.DraftRevision == "draft-2" &&
               normalApplied.AdoptedPlanReferences.SequenceEqual(["step-z@draft-2"], StringComparer.Ordinal) &&
               !normalApplied.CompactionCandidateHeld && normalApplied.HeldReason is null &&
               normalApplied.Assumption.CorrectionStateLabel == "Correction Applied" &&
               normalApplied.Assumption.CompactionHeldReason is null,
            "normal correction application did not update its dependent plan reference or falsely held compaction");

        var noReceived = await rt.AssumptionReviews.CreateAsync(
            new AssumptionCreateRequest("verify-correction-assumption-7", "verify-correction-task-7",
                "verify-correction-conv-7", "Uncorrected assumption", "project", "source-rev-7",
                ["project"], ["step-u"]), owner).ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenApplyCorrectionDrawerAsync("verify-correction-assumption-7", owner),
            "assumption.no_received_correction", "opening drawer without a received correction").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-7", "draft-1", owner),
            "assumption.no_received_correction", "applying without a received correction").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-correction-stranger", PrincipalKind.User, "Correction Stranger", "correction-stranger-pass").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.OpenApplyCorrectionDrawerAsync("verify-correction-assumption-6", stranger),
            "assumption.permission_denied", "foreign apply drawer").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.ApplyToPendingDraftAsync("verify-correction-assumption-6", "draft-2", stranger),
            "assumption.permission_denied", "foreign apply correction").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.AssumptionReviews.LeaveReceivedAsync("verify-correction-assumption-6", stranger),
            "assumption.permission_denied", "foreign leave received").ConfigureAwait(false);

        return "A saved correction adds a Correction Received callout inside the card between evidence and editing actions with an explanation that interpretation is recorded but pending work has not adopted it; Review affected work opens the right-side Apply correction drawer with correction identity/revision/state/scope first, paired Earlier interpretation/Current correction cards, exact dependent steps/states and proposed pending-draft explanation; bottom actions Apply to pending draft and Leave received; applying within the authorised pending draft creates a new draft revision, updates dependent future plan references and records an attributable action; the card then shows Correction Applied and stops offering pending application; completed outputs and earlier receipts remain inspectable, unrelated work is not cancelled, and affected compaction candidates stay held for repair/audit";
    }

    private async Task<string> UsefulWithoutAiAsync()
    {
        var rt = _runtime;
        var offline = new ServiceAvailability(ModelAvailable: false, AccountAvailable: false, NetworkAvailable: false);
        var localControls = new[] { "manual-author", "open-local", "save-local", "recover", "settings", "history" };
        foreach (var action in new[] { "open-local", "manual-author", "recover" })
        {
            var local = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest(action), offline, rt.OwnerContext).ConfigureAwait(false);
            Expect(local.Available && local.Outcome == "allowed" && local.MissingDependency is null &&
                   local.LocalWorkUsable && local.UnrelatedControlsUsable &&
                   local.UnrelatedControls.SequenceEqual(localControls, StringComparer.Ordinal) &&
                   (local.Message ?? string.Empty).Contains("local work is available", StringComparison.OrdinalIgnoreCase),
                $"manual/local action {action} was not usable when optional services were unavailable");
        }

        foreach (var (action, dependency, phrase) in new[]
        {
            ("summarize", "model", "model service is unavailable"),
            ("generate", "model", "model service is unavailable"),
            ("connect-account", "account", "account connection is unavailable"),
            ("publish-online", "network", "network service is unavailable")
        })
        {
            var blocked = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest(action), offline, rt.OwnerContext).ConfigureAwait(false);
            Expect(!blocked.Available && blocked.Outcome == "unavailable" &&
                   blocked.MissingDependency == dependency && blocked.Action == action &&
                   blocked.LocalWorkUsable && blocked.UnrelatedControlsUsable &&
                   blocked.UnrelatedControls.SequenceEqual(localControls, StringComparer.Ordinal) &&
                   (blocked.Message ?? string.Empty).Contains(phrase, StringComparison.OrdinalIgnoreCase) &&
                   (blocked.Message ?? string.Empty).Contains("remain available", StringComparison.OrdinalIgnoreCase) &&
                   blocked.Draft is null,
                $"action {action} did not identify its missing {dependency} dependency beside the action while keeping local work usable");
        }

        var saveWithoutDraft = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest("save-local"), offline, rt.OwnerContext).ConfigureAwait(false);
        Expect(!saveWithoutDraft.Available && saveWithoutDraft.Outcome == "unavailable" &&
               saveWithoutDraft.MissingDependency == "draft" &&
               saveWithoutDraft.LocalWorkUsable && saveWithoutDraft.UnrelatedControlsUsable &&
               (saveWithoutDraft.Message ?? string.Empty).Contains("draft identity", StringComparison.OrdinalIgnoreCase),
            "save action without a draft identity did not identify its dependency");
        await ExpectV10Async(
            () => rt.ManualLocal.EvaluateAsync(new ManualActionRequest("delete-everything"), offline, rt.OwnerContext),
            "manual.action_invalid", "undeclared manual action").ConfigureAwait(false);

        var partial = new ServiceAvailability(ModelAvailable: true, AccountAvailable: false, NetworkAvailable: false);
        var summarize = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest("summarize"), partial, rt.OwnerContext).ConfigureAwait(false);
        var connectBlocked = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest("connect-account"), partial, rt.OwnerContext).ConfigureAwait(false);
        var publishBlocked = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest("publish-online"), partial, rt.OwnerContext).ConfigureAwait(false);
        var manualStill = await rt.ManualLocal.EvaluateAsync(new ManualActionRequest("manual-author"), partial, rt.OwnerContext).ConfigureAwait(false);
        Expect(summarize.Available && summarize.Outcome == "allowed" && summarize.MissingDependency is null &&
               !connectBlocked.Available && connectBlocked.MissingDependency == "account" &&
               !publishBlocked.Available && publishBlocked.MissingDependency == "network" &&
               manualStill.Available && manualStill.Outcome == "allowed",
            "partially available optional services did not identify only the missing dependency or disabled local work");

        var saved = await rt.ManualLocal.SaveLocalAsync("verify-manual-draft", "manual draft content", offline, rt.OwnerContext).ConfigureAwait(false);
        Expect(saved.Available && saved.Action == "save-local" && saved.Outcome == "saved_local" &&
               saved.MissingDependency is null && saved.LocalWorkUsable && saved.UnrelatedControlsUsable &&
               saved.Draft is not null && saved.Draft.DraftId == "verify-manual-draft" &&
               saved.Draft.PrincipalId == rt.Owner.PrincipalId &&
               saved.Draft.Content == "manual draft content" && saved.Draft.State == "saved_local" &&
               (saved.Message ?? string.Empty).Contains("without requiring", StringComparison.OrdinalIgnoreCase),
            "local save did not work without optional services or retain the local draft");
        var inspected = await rt.ManualLocal.InspectDraftAsync("verify-manual-draft", rt.OwnerContext).ConfigureAwait(false);
        Expect(inspected is not null && inspected.Content == "manual draft content" &&
               inspected.State == "saved_local" && inspected.PrincipalId == rt.Owner.PrincipalId,
            "local draft was not persisted for local opening");
        var recovered = await rt.ManualLocal.RecoverAsync("verify-manual-draft", offline, rt.OwnerContext).ConfigureAwait(false);
        Expect(recovered.Available && recovered.Action == "recover" && recovered.Outcome == "recovered" &&
               recovered.MissingDependency is null && recovered.LocalWorkUsable && recovered.UnrelatedControlsUsable &&
               recovered.Draft is not null && recovered.Draft.DraftId == "verify-manual-draft" &&
               recovered.Draft.Content == "manual draft content" &&
               (recovered.Message ?? string.Empty).Contains("not required", StringComparison.OrdinalIgnoreCase),
            "local recovery did not work without optional services or return the saved draft");
        var updatedDraft = await rt.ManualLocal.SaveLocalAsync("verify-manual-draft", "updated manual draft", offline, rt.OwnerContext).ConfigureAwait(false);
        Expect(updatedDraft.Draft is not null && updatedDraft.Draft.DraftId == "verify-manual-draft" &&
               updatedDraft.Draft.Content == "updated manual draft",
            "second local save did not update the same local draft while offline");

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-manual-stranger", PrincipalKind.User, "Manual Stranger", "manual-stranger-pass").ConfigureAwait(false);
        Expect(await rt.ManualLocal.InspectDraftAsync("verify-manual-draft", stranger).ConfigureAwait(false) is null,
            "another principal inspected the local draft");
        await ExpectV10Async(
            () => rt.ManualLocal.RecoverAsync("verify-manual-draft", offline, stranger),
            "manual.draft_not_found", "another principal recovering the local draft").ConfigureAwait(false);

        return "manual authoring, local opening, saving and recovery remain usable with model/account/network unavailable; actions requiring a missing service identify that dependency beside the action while local work and unrelated controls remain usable; partial availability disables only the missing dependency; local drafts save/update/recover and are isolated per principal";
    }

    private async Task<string> DulcheBoundaryAsync()
    {
        var rt = _runtime;
        var owner = rt.Owner.PrincipalId;
        const string appId = "app.dulche";
        await rt.PlatformHost.RegisterApplicationAsync(
            new ApplicationRegistration(appId, "Dulche Host", "1.0.0", ["main"], ["resource.read", "tool.discover"],
                ["document"], ["linux-x64", "windows-x64"], "10.1.0", null,
                [new ApplicationAction("document.summarize", "Summarize document", "document", ["resource.read"])]),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Resources.RegisterTypeAsync(
            new ResourceTypeDescriptor("document", "1.0.0", "document", appId, ["title"], ["resource.read"]),
            rt.OwnerContext).ConfigureAwait(false);
        var source = new ResourceRef("verify-dulche-source", appId, "document");
        await rt.Resources.RegisterAsync(
            new RegisterResourceRequest(source, "Dulche source", "document", "1.0.0", "document", Classification.Private, "dulche source content", null, null),
            rt.OwnerContext).ConfigureAwait(false);
        var toolHandler = new DulcheToolHandler();
        var toolDescriptor = new CapabilityDescriptor
        {
            CapabilityId = "document.tool",
            Version = "1.0.0",
            Owner = "F-INTEL",
            Provider = "v10-runtime",
            EntryPoints = ["document.tool"],
            Effects = [EffectClass.LocalWrite],
            RequiredScopes = ["use"],
            PlatformMatrix = ["linux-x64", "windows-x64"],
            BackendMatrix = ["in-process"],
            Description = "Dulche document tool boundary."
        };
        await rt.Permissions.RegisterCapabilityAsync(toolDescriptor, rt.OwnerContext).ConfigureAwait(false);
        await rt.Tools.RegisterToolAsync(toolDescriptor, toolHandler, rt.OwnerContext).ConfigureAwait(false);

        var arguments = "{\"document\":\"verify\"}";
        var toolWork = await rt.DulcheBoundary.SubmitAsync(
            new DulcheWorkRequest("verify-dulche-tool-work", appId, "verify-dulche-thread", source, "document.summarize",
                arguments, ["resource.read"], ToolId: "document.tool", ModelRouteId: "verify-model-route"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(toolWork.PrincipalId == owner && toolWork.ApplicationId == appId &&
               toolWork.ThreadId == "verify-dulche-thread" && toolWork.Source == source &&
               toolWork.ActionId == "document.summarize" &&
               toolWork.ArgumentsDigest == V10Hashing.Sha256(arguments) &&
               toolWork.State == "completed" && toolWork.RuntimeState == "completed" &&
               toolWork.ToolId == "document.tool" && toolWork.ModelRouteId == "verify-model-route" &&
               toolWork.ModelExecutionState == "routed" &&
               toolWork.ResultSummary == "tool:" + arguments && toolWork.ErrorCode is null &&
               (toolWork.Message ?? string.Empty).Contains("completed", StringComparison.OrdinalIgnoreCase) &&
               toolHandler.Calls == 1,
            "Dulche tool work did not cross the tool/model boundary or report actual completed runtime state");
        var inspectedTool = await rt.DulcheBoundary.InspectAsync(toolWork.WorkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspectedTool == toolWork, "Dulche work runtime state was not persisted for the application");

        var modelWork = await rt.DulcheBoundary.SubmitAsync(
            new DulcheWorkRequest("verify-dulche-model-work", appId, "verify-dulche-thread-2", source, "document.summarize",
                "summarize", ["resource.read"], ModelRouteId: "verify-model-route-2"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(modelWork.State == "running" && modelWork.RuntimeState == "running" &&
               modelWork.ToolId is null && modelWork.ModelRouteId == "verify-model-route-2" &&
               modelWork.ModelExecutionState == "routed" && modelWork.ResultSummary is null &&
               toolHandler.Calls == 1,
            "model-routed Dulche work did not report its actual running state through the boundary");
        var completedModel = await rt.DulcheBoundary.ReportRuntimeAsync(modelWork.WorkId, "completed", "model summary complete", rt.OwnerContext).ConfigureAwait(false);
        Expect(completedModel.State == "completed" && completedModel.RuntimeState == "completed" &&
               completedModel.ResultSummary == "model summary complete" &&
               completedModel.ModelExecutionState == "routed" &&
               completedModel.ModelRouteId == "verify-model-route-2" &&
               completedModel.ErrorCode is null && toolHandler.Calls == 1,
            "Dulche runtime state report did not update the displayed completed state");
        var inspectedModel = await rt.DulcheBoundary.InspectAsync(modelWork.WorkId, rt.OwnerContext).ConfigureAwait(false);
        Expect(inspectedModel.State == "completed" && inspectedModel.ResultSummary == "model summary complete",
            "reported Dulche runtime state was not persisted");
        await ExpectV10Async(
            () => rt.DulcheBoundary.ReportRuntimeAsync(modelWork.WorkId, "paused", null, rt.OwnerContext),
            "dulche.state_invalid", "undeclared Dulche runtime state").ConfigureAwait(false);

        await ExpectV10Async(
            () => rt.DulcheBoundary.SubmitAsync(new DulcheWorkRequest("verify-dulche-badaction", appId, "verify-dulche-thread-3",
                source, "document.delete", "delete", ["resource.read"]), rt.OwnerContext),
            "dulche.action_not_declared", "Dulche work for an action the owning app did not declare").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DulcheBoundary.SubmitAsync(new DulcheWorkRequest("verify-dulche-badcap", appId, "verify-dulche-thread-3",
                source, "document.summarize", "summarize", ["resource.write"]), rt.OwnerContext),
            "dulche.capability_missing", "Dulche work omitting the owning app action's required capability").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DulcheBoundary.SubmitAsync(new DulcheWorkRequest("verify-dulche-noapp", "app.missing", "verify-dulche-thread-3",
                source, "document.summarize", "summarize", ["resource.read"]), rt.OwnerContext),
            "dulche.app_not_registered", "Dulche work for an unregistered application").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DulcheBoundary.SubmitAsync(new DulcheWorkRequest("verify-dulche-notool", appId, "verify-dulche-thread-3",
                source, "document.summarize", "summarize", ["resource.read"], ToolId: "missing.tool"), rt.OwnerContext),
            "dulche.tool_unavailable", "Dulche work requesting an unavailable tool").ConfigureAwait(false);

        var stranger = await rt.RegisterAndAuthenticateAsync("user:verify-dulche-stranger", PrincipalKind.User, "Dulche Stranger", "dulche-stranger-pass").ConfigureAwait(false);
        var refused = await rt.DulcheBoundary.SubmitAsync(
            new DulcheWorkRequest("verify-dulche-refused", appId, "verify-dulche-thread-4", source, "document.summarize",
                "denied work", ["resource.read"], ToolId: "document.tool", ModelRouteId: "verify-model-route-denied"),
            stranger).ConfigureAwait(false);
        Expect(refused.State == "denied" && refused.RuntimeState == "refused" &&
               refused.ModelExecutionState == "not-started" && refused.ResultSummary is null &&
               refused.ErrorCode == "source-permission-denied" &&
               refused.Message == "The work is not permitted for this source." &&
               refused.ToolId == "document.tool" && refused.ModelRouteId == "verify-model-route-denied" &&
               toolHandler.Calls == 1,
            "source permission denial did not refuse Dulche work before tool/model execution or leak a result");
        await ExpectV10Async(
            () => rt.DulcheBoundary.ReportRuntimeAsync(refused.WorkId, "running", null, stranger),
            "dulche.work_refused", "reporting runtime for refused Dulche work").ConfigureAwait(false);
        await ExpectV10Async(
            () => rt.DulcheBoundary.InspectAsync(modelWork.WorkId, stranger),
            "dulche.work_permission_denied", "another principal inspecting Dulche work").ConfigureAwait(false);

        return "Dulche boundary dispatches scoped tool work and model-routed work with actual runtime state, persistent result summary and Guardian/source permission checks; owning app action rules and required capabilities are enforced; tool unavailability/app absence/refused source permission fail before effects and stay neutral; foreign runtime reporting/inspection is refused";
    }

    private async Task<string> MemoryToolsComputeRoutingAsync()
    {
        var rt = _runtime;
        await rt.Memory.RegisterTypeAsync(new MemoryTypeDescriptor("preference", "1.0.0", ["value"], [], "90d"), rt.OwnerContext).ConfigureAwait(false);
        var publicRecord = await rt.Memory.WriteAsync(new MemoryRecordInput("preference", MemoryCompartment.Public, "alpha public note", null, "scope", "90d", "verify"), rt.OwnerContext).ConfigureAwait(false);
        var privateRecord = await rt.Memory.WriteAsync(new MemoryRecordInput("preference", MemoryCompartment.Private, "Prefers dark theme", null, "scope", "90d", "verify"), rt.OwnerContext).ConfigureAwait(false);
        var secretRecord = await rt.Memory.WriteAsync(new MemoryRecordInput("preference", MemoryCompartment.Secret, "alpha secret token", null, "scope", "30d", "verify"), rt.OwnerContext).ConfigureAwait(false);
        var derived = await rt.Memory.WriteAsync(new MemoryRecordInput("preference", MemoryCompartment.Public, "alpha derived summary", [secretRecord.RecordId, publicRecord.RecordId], "scope", "30d", "verify"), rt.OwnerContext).ConfigureAwait(false);
        Expect(derived.Classification == Classification.Secret && derived.Compartment == MemoryCompartment.Secret, "derived record did not inherit the strictest classification");
        var normalSearch = await rt.Memory.SearchAsync(new MemorySearchRequest("alpha", null, 20), rt.OwnerContext).ConfigureAwait(false);
        Expect(normalSearch.Projections.All(item => item.RecordId != secretRecord.RecordId && item.RecordId != derived.RecordId), "ordinary search disclosed Secret records");
        var secretWithoutPurpose = await rt.Memory.SearchAsync(new MemorySearchRequest("secret", null, 20, IncludeSecret: true, Purpose: null), rt.OwnerContext).ConfigureAwait(false);
        Expect(secretWithoutPurpose.Projections.Count == 0, "Secret retrieval succeeded without an explicit purpose");
        var secretWithPurpose = await rt.Memory.SearchAsync(new MemorySearchRequest("secret", null, 20, IncludeSecret: true, Purpose: "verification debug"), rt.OwnerContext).ConfigureAwait(false);
        Expect(secretWithPurpose.Projections.Count == 1 && secretWithPurpose.Projections[0].RecordId == secretRecord.RecordId, "Secret retrieval did not require purpose and permission");
        var corrected = await rt.Memory.CorrectAsync(privateRecord.RecordId, privateRecord.Revision, "Prefers light theme", rt.OwnerContext).ConfigureAwait(false);
        Expect(corrected.RevisionCount == 2 && corrected.Content == "Prefers light theme", "memory correction did not create a new revision");
        await ExpectV10Async(() => rt.Memory.CorrectAsync(privateRecord.RecordId, "1", "stale correction", rt.OwnerContext), "intel.memory_conflict", "stale memory correction").ConfigureAwait(false);
        var memoryTemp = await rt.RegisterAndAuthenticateAsync("user:verify-memory-temp", PrincipalKind.User, "Memory Temp", "memory-temp-pass-1234").ConfigureAwait(false);
        await rt.Permissions.IssueGrantAsync(new GrantInput("user:verify-memory-temp", "memory.read", "F-INTEL/memory.record/*", ["read", "search"]), rt.OwnerContext).ConfigureAwait(false);
        _ = await rt.Memory.ReadAsync(publicRecord.RecordId, memoryTemp).ConfigureAwait(false);
        await rt.Memory.RevokeAccessAsync("user:verify-memory-temp", "verification", rt.OwnerContext).ConfigureAwait(false);
        await ExpectV10Async(() => rt.Memory.ReadAsync(publicRecord.RecordId, memoryTemp), "intel.memory_denied", "revoked memory access").ConfigureAwait(false);

        var discovered = await rt.Tools.DiscoverAsync(string.Empty, null, rt.OwnerContext).ConfigureAwait(false);
        Expect(discovered.Any(item => item.CapabilityId == "tools.get_current_time"), "seeded MIP tool was not discoverable");
        var toolStranger = await rt.RegisterAndAuthenticateAsync("user:verify-tool-stranger", PrincipalKind.User, "Tool Stranger", "tool-stranger-pass-1234").ConfigureAwait(false);
        var strangerTools = await rt.Tools.DiscoverAsync(string.Empty, null, toolStranger).ConfigureAwait(false);
        Expect(strangerTools.Count == 0, "tool discovery disclosed metadata without permission");
        var toolOperation = new OperationEnvelope("verify-tool-op", rt.Owner, "tools.get_current_time", "10.1.0", new ResourceRef("time", "F-INTEL", "tool"), null, rt.OwnerScope, EffectClass.Pure, "verify-tool-idem", null, "{}", "verification", RiskClass.Low, rt.OwnerSession.SessionId);
        var toolResult = await rt.Tools.InvokeAsync(toolOperation, "{}", rt.OwnerContext).ConfigureAwait(false);
        Expect(toolResult.Receipt.State == OperationState.Committed && !string.IsNullOrWhiteSpace(toolResult.Data), "MIP tool invocation did not return the current time");
        var toolReplay = await rt.Tools.InvokeAsync(toolOperation, "{}", rt.OwnerContext).ConfigureAwait(false);
        Expect(toolReplay.Replayed, "MIP tool idempotency was not honoured");
        await ExpectV10Async(() => rt.Tools.InvokeAsync(toolOperation with { CapabilityId = "tools.unknown" }, "{}", rt.OwnerContext), "intel.capability_unsupported", "unknown tool capability").ConfigureAwait(false);

        await rt.Compute.SetCapacityAsync(10, rt.OwnerContext).ConfigureAwait(false);
        await rt.Compute.SetForegroundDemandAsync(true, rt.OwnerContext).ConfigureAwait(false);
        var fenced = await rt.Compute.SubmitAsync(new ManagedWorkloadRequest(rt.Owner.PrincipalId, "training", "gpu", 4, 1, true, rt.OwnerScope), rt.OwnerContext).ConfigureAwait(false);
        Expect(!fenced.Admitted && fenced.State == "fenced_for_foreground", "foreground demand did not fence background capacity");
        await rt.Compute.SetForegroundDemandAsync(false, rt.OwnerContext).ConfigureAwait(false);
        var admitted = await rt.Compute.SubmitAsync(new ManagedWorkloadRequest(rt.Owner.PrincipalId, "inference", "gpu", 6, 1, false, rt.OwnerScope), rt.OwnerContext).ConfigureAwait(false);
        Expect(admitted.Admitted && admitted.LeaseId is not null, "compute admission failed below capacity");
        var over = await rt.Compute.SubmitAsync(new ManagedWorkloadRequest(rt.Owner.PrincipalId, "training", "gpu", 5, 1, false, rt.OwnerScope), rt.OwnerContext).ConfigureAwait(false);
        Expect(!over.Admitted && over.State == "queued", "compute admission exceeded capacity");
        await rt.Compute.ReleaseAsync(admitted.LeaseId!, "verification", rt.OwnerContext).ConfigureAwait(false);
        var afterRelease = await rt.Compute.SubmitAsync(new ManagedWorkloadRequest(rt.Owner.PrincipalId, "training", "gpu", 5, 1, false, rt.OwnerScope), rt.OwnerContext).ConfigureAwait(false);
        Expect(afterRelease.Admitted, "released compute capacity was not reusable");

        var fluidIdentity = (Model: "verify-model", Adapter: "none", Tokenizer: "verify-tok", Engine: "basalt", Operators: "verify-ops", Driver: "verify-driver", Hardware: "verify-hw", Policy: "verify-policy");
        var profile = await rt.Fluid.DefineAsync(fluidIdentity.Model, fluidIdentity.Adapter, fluidIdentity.Tokenizer, fluidIdentity.Engine, fluidIdentity.Operators, fluidIdentity.Driver, fluidIdentity.Hardware, fluidIdentity.Policy, "{\"prefillMs\":1}", "measured placement advice", "measured", "evidence:fluid:1", rt.OwnerContext).ConfigureAwait(false);
        var fluidResolved = await rt.Fluid.ResolveAsync(new FluidIdentity(fluidIdentity.Model, fluidIdentity.Adapter, fluidIdentity.Tokenizer, fluidIdentity.Engine, fluidIdentity.Operators, fluidIdentity.Driver, fluidIdentity.Hardware, fluidIdentity.Policy), rt.OwnerContext).ConfigureAwait(false);
        Expect(fluidResolved?.ProfileId == profile.ProfileId && fluidResolved.Version == 1, "Fluid profile did not resolve by exact identity");
        await rt.Fluid.InvalidateAsync(profile.ProfileId, "hardware changed", rt.OwnerContext).ConfigureAwait(false);
        Expect(await rt.Fluid.ResolveAsync(new FluidIdentity(fluidIdentity.Model, fluidIdentity.Adapter, fluidIdentity.Tokenizer, fluidIdentity.Engine, fluidIdentity.Operators, fluidIdentity.Driver, "different-hw", fluidIdentity.Policy), rt.OwnerContext).ConfigureAwait(false) is null, "Fluid profile resolved for a different identity");

        EngineQualification Candidate(string id, InferenceRouteKind kind, double score, bool qualified = true, string workload = "chat", params string[] capabilities) => new(id, kind, "verify-model", "none", workload, qualified, score, "evidence:" + id, capabilities.Length == 0 ? ["chat"] : capabilities);
        var candidates = new[]
        {
            Candidate("basalt-1", InferenceRouteKind.Basalt, 0.95),
            Candidate("colossus-1", InferenceRouteKind.Colossus, 0.90),
            Candidate("strata-1", InferenceRouteKind.Strata, 0.80),
            Candidate("lightning-1", InferenceRouteKind.Lightning, 0.85)
        };
        var routeRequest = new RouteRequest("verify-thread", "chat", ["chat"], candidates, AllowFallback: true, AllowDense: true, ExplicitNoFallback: false);
        var route = await rt.Router.PlanAsync(routeRequest, rt.OwnerContext).ConfigureAwait(false);
        Expect(route.Kind == InferenceRouteKind.Basalt && !route.FallbackEngaged && route.EngineId == "basalt-1", "specialist route was not selected deterministically");
        var routeAgain = await rt.Router.PlanAsync(routeRequest, rt.OwnerContext).ConfigureAwait(false);
        Expect(route.DeterministicPlanKey == routeAgain.DeterministicPlanKey, "identical route requests did not produce an identical plan key");
        var fallback = await rt.Router.PlanAsync(new RouteRequest("verify-thread", "chat", ["chat"], candidates.Where(item => item.Kind is InferenceRouteKind.Strata or InferenceRouteKind.Lightning).ToArray(), AllowFallback: true, AllowDense: false, ExplicitNoFallback: false), rt.OwnerContext).ConfigureAwait(false);
        Expect(fallback.Kind == InferenceRouteKind.Strata && fallback.FallbackEngaged && fallback.FallbackReason is not null, "compatible Strata fallback was not disclosed");
        await ExpectV10Async(() => rt.Router.PlanAsync(new RouteRequest("verify-thread", "chat", ["chat"], candidates.Where(item => item.Kind is InferenceRouteKind.Strata or InferenceRouteKind.Lightning).ToArray(), AllowFallback: true, AllowDense: true, ExplicitNoFallback: true), rt.OwnerContext), "intel.no_fallback", "explicit no-fallback route").ConfigureAwait(false);
        var dense = await rt.Router.PlanAsync(new RouteRequest("verify-thread", "chat", ["chat"], candidates.Where(item => item.Kind == InferenceRouteKind.Lightning).ToArray(), AllowFallback: false, AllowDense: true, ExplicitNoFallback: false), rt.OwnerContext).ConfigureAwait(false);
        Expect(dense.Kind == InferenceRouteKind.Lightning, "dense Lightning route was not selected");
        var advised = await rt.Router.PlanAsync(new RouteRequest("verify-thread", "chat", ["chat"], candidates, AllowFallback: true, AllowDense: true, ExplicitNoFallback: false, FluidAdviceProfileId: profile.ProfileId), rt.OwnerContext).ConfigureAwait(false);
        Expect(advised.EngineId == "basalt-1" && (advised.FluidAdviceSummary?.Contains("invalidated", StringComparison.Ordinal) ?? false), "invalidated Fluid advice affected the route or was not disclosed");
        await ExpectV10Async(() => rt.Router.PlanAsync(new RouteRequest("verify-thread", "chat", ["chat"], candidates.Select(item => item with { Qualified = false }).ToArray(), AllowFallback: true, AllowDense: true, ExplicitNoFallback: false), rt.OwnerContext), "intel.capability_unsupported", "no qualified candidate").ConfigureAwait(false);

        await rt.Residency.ReportAsync(new ModelResidencyObservation("verify-model", "lightning-1", "inference", ResidencyState.Evicted, "engine", DateTimeOffset.UtcNow), rt.OwnerContext).ConfigureAwait(false);
        Expect(!await rt.Residency.IsReadyAsync("verify-model", "inference", rt.OwnerContext).ConfigureAwait(false), "evicted model was reported ready");
        await rt.Residency.ReportAsync(new ModelResidencyObservation("verify-model", "lightning-1", "inference", ResidencyState.Loaded, "engine", DateTimeOffset.UtcNow), rt.OwnerContext).ConfigureAwait(false);
        Expect(await rt.Residency.IsReadyAsync("verify-model", "inference", rt.OwnerContext).ConfigureAwait(false), "loaded model was not reported ready");
        await ExpectV10Async(() => rt.Residency.ReportAsync(new ModelResidencyObservation("verify-model", "lightning-1", "inference", ResidencyState.Loaded, "picker", DateTimeOffset.UtcNow), rt.OwnerContext), "intel.residency_observation_source", "residency inferred from picker").ConfigureAwait(false);
        await rt.Assistants.SetAsync("assistant:verify", true, "goal durable while model evicted", rt.OwnerContext).ConfigureAwait(false);
        var available = await rt.Assistants.GetAsync("assistant:verify", rt.OwnerContext).ConfigureAwait(false);
        Expect(available.DurableAvailable, "assistant logical availability was conflated with model residency");

        await rt.Providers.RegisterAsync(new ProviderDescriptor("verify-local", "http://127.0.0.1:1", "none", ["verify-model"], ["chat"], "local", "free", "no-retention", "local-only", true, true, "healthy"), rt.OwnerContext).ConfigureAwait(false);
        await rt.Providers.RegisterAsync(new ProviderDescriptor("verify-cloud", "https://example.invalid", "oauth", ["verify-model"], ["chat"], "quota", "metered", "provider-policy", "provider-terms", false, false, "healthy"), rt.OwnerContext).ConfigureAwait(false);
        var eligible = await rt.Providers.EligibleForAsync(localOnlyRequired: true, noRetentionRequired: true, rt.OwnerContext).ConfigureAwait(false);
        Expect(eligible.Count == 1 && eligible[0].ProviderId == "verify-local", "privacy/local-only eligibility did not exclude the non-conforming provider");
        return "GMP compartments/classification inheritance/permission-first search; MIP tool discovery/invoke/idempotency; compute fencing/bounds; Fluid identity invalidation; deterministic specialist/fallback/dense/no-fallback routing; residency separate from availability; provider privacy eligibility";
    }

    private async Task<string> BlitzTrainingAsync()
    {
        var rt = _runtime;
        var thread = await rt.Threads.CreateThreadAsync(new CreateThreadRequest("Verify Blitz", ThreadMode.Agent, "profile-1", "engine-1", "provider-1"), rt.OwnerContext).ConfigureAwait(false);
        var target = new ComputerTarget("verify-target", "desktop", "verify-device", "verify-account", "verify-tab", "revision-1");
        var policy = new SessionPolicy("verify-blitz-policy", ["observe", "act"], AllowRecording: true, AllowFallback: true);
        var session = await rt.Blitz.OpenAsync(
            thread.ThreadId,
            $"{thread.ThreadId}-owner",
            target,
            policy,
            "verify-model",
            ["native-visual", "structured-ui", "screenshot"],
            ["native-visual", "structured-ui"],
            "fallback",
            "model cannot consume native incremental stream",
            rt.OwnerContext).ConfigureAwait(false);
        Expect(session.State == "active" && session.FallbackStatus == "fallback", "Blitz session did not record fallback status");
        await ExpectV10Async(() => rt.Blitz.OpenAsync(thread.ThreadId, $"{thread.ThreadId}-owner", target, policy, "verify-model", ["screenshot"], ["screenshot"], "fallback", null, rt.OwnerContext), "intel.blitz_fallback_undisclosed", "undisclosed fallback").ConfigureAwait(false);
        var frame1 = await rt.Blitz.ObserveAsync(session.SessionId, new ObservationRequest("native-visual", true), rt.OwnerContext).ConfigureAwait(false);
        var frame2 = await rt.Blitz.ObserveAsync(session.SessionId, new ObservationRequest("structured-ui", true, 1), rt.OwnerContext).ConfigureAwait(false);
        Expect(frame1.Sequence == 1 && frame2.Sequence == 2 && frame2.Freshness <= DateTimeOffset.UtcNow, "incremental observation sequence was not monotonic");
        var staleAck = await rt.Blitz.ActAsync(session.SessionId, new TypedAction("verify-action-1", "click", "digest-1", null, "old-revision", false), rt.OwnerContext).ConfigureAwait(false);
        Expect(staleAck.AckState == "denied", "stale target action was not denied");
        var ack = await rt.Blitz.ActAsync(session.SessionId, new TypedAction("verify-action-2", "click", "digest-2", null, target.Revision, false), rt.OwnerContext).ConfigureAwait(false);
        Expect(ack.AckState == "acknowledged" && ack.ReceiptId is not null && ack.ObservationSequence == 3, "typed action was not acknowledged with a receipt");
        var reviewAck = await rt.Blitz.ActAsync(session.SessionId, new TypedAction("verify-action-3", "submit", "digest-3", null, target.Revision, true), rt.OwnerContext).ConfigureAwait(false);
        Expect(reviewAck.AckState == "review_required", "review-required Blitz action executed without approval");
        var reviewer = await rt.RegisterAndAuthenticateAsync("user:verify-blitz-reviewer", PrincipalKind.User, "Blitz Reviewer", "blitz-reviewer-pass").ConfigureAwait(false);
        var approval = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "blitz.action", "10.1.0", [new ResourceRef(target.TargetId, "F-INTEL", "blitz.target").WithRevision(target.Revision)], [target.Revision], rt.OwnerScope, "Submit Blitz action", ApprovalRisk.High, "digest-3"),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.DecideApprovalAsync(approval.ApprovalId, true, null, reviewer).ConfigureAwait(false);
        var approvedAck = await rt.Blitz.ActAsync(session.SessionId, new TypedAction("verify-action-4", "submit", "digest-3", approval.ApprovalId, target.Revision, true), rt.OwnerContext).ConfigureAwait(false);
        Expect(approvedAck.AckState == "acknowledged", $"approved consequential Blitz action was not acknowledged: {approvedAck.Reason}");
        var interrupted = await rt.Blitz.InterruptAsync(session.SessionId, "user stop", rt.OwnerContext).ConfigureAwait(false);
        Expect(interrupted.AckState == "interrupted", "Blitz interrupt did not acknowledge");
        var takeover = await rt.Blitz.TakeoverAsync(session.SessionId, "participant-human", rt.OwnerContext).ConfigureAwait(false);
        Expect(takeover.ParticipantId == "participant-human", "Blitz takeover did not transfer the session participant");
        var recording = await rt.Blitz.SetRecordingAsync(session.SessionId, true, "Private", rt.OwnerContext).ConfigureAwait(false);
        Expect(recording.RecordingEnabled && recording.RecordingClassification == "Private", "opt-in recording was not enabled with classification");
        var closed = await rt.Blitz.CloseAsync(session.SessionId, "complete", rt.OwnerContext).ConfigureAwait(false);
        Expect(closed.State == "closed", "Blitz session did not close");
        await ExpectV10Async(() => rt.Blitz.ObserveAsync(session.SessionId, new ObservationRequest("native-visual", true), rt.OwnerContext), "intel.blitz_session_closed", "observe on closed Blitz session").ConfigureAwait(false);

        var training = await rt.Training.AdmitAsync(
            new TrainingAdmissionRequest("verify-base", "sha256:base", "ALORA", "licence:apache-2.0", true, "dataset:owned", ["gate", "up", "down"], ["router", "shared-experts"], "{\"rank\":8}", "dulche-verify"),
            rt.OwnerContext).ConfigureAwait(false);
        Expect(training.State == "admitted" && training.TrainableModules.Count == 3, "valid ALORA training was not admitted");
        await ExpectV10Async(() => rt.Training.AdmitAsync(new TrainingAdmissionRequest("verify-base", "sha256:base", "ALORA", "licence:apache-2.0", true, "dataset:owned", ["router"], ["base"], "{}", "runtime"), rt.OwnerContext), "intel.training_frozen_violation", "frozen/router training").ConfigureAwait(false);
        await ExpectV10Async(() => rt.Training.AdmitAsync(new TrainingAdmissionRequest("verify-base", "sha256:base", "LORA", "licence:none", false, "dataset:unknown", ["down"], ["base"], "{}", "runtime"), rt.OwnerContext), "intel.permission_required", "training licence eligibility").ConfigureAwait(false);
        var running = await rt.Training.RunAsync(training.TrainingRunId, rt.OwnerContext).ConfigureAwait(false);
        Expect(running.State == "running", "training did not start");
        var checkpoint = await rt.Training.CheckpointAsync(training.TrainingRunId, "artifact:step-1", "optimizer+sampler+state", rt.OwnerContext).ConfigureAwait(false);
        Expect(checkpoint.Checkpoints.Count == 1 && checkpoint.Checkpoints[0].OptimizerState.Length > 0, "training checkpoint did not record optimizer state");
        var lossOnly = await rt.Training.EvaluateAsync(new EvaluationRequest(training.TrainingRunId, ["held-out-1"], "baseline", 0.70, 0.80, "evidence:eval:loss", LossOnly: true), rt.OwnerContext).ConfigureAwait(false);
        Expect(!lossOnly.Passed && lossOnly.Method.Contains("loss-only", StringComparison.Ordinal), "loss-only evidence was accepted as evaluation");
        var evaluation = await rt.Training.EvaluateAsync(new EvaluationRequest(training.TrainingRunId, ["held-out-1", "held-out-2"], "baseline", 0.70, 0.80, "evidence:eval:heldout", LossOnly: false), rt.OwnerContext).ConfigureAwait(false);
        Expect(evaluation.Passed && evaluation.HeldOutTasks.Count == 2, "held-out evaluation did not pass");
        await ExpectV10Async(() => rt.Training.PromoteAsync(training.TrainingRunId, rt.OwnerContext), "intel.serving_qualification_required", "promotion before serving qualification").ConfigureAwait(false);
        var qualified = await rt.Training.QualifyServingAsync(training.TrainingRunId, rt.OwnerContext).ConfigureAwait(false);
        Expect(qualified.ServingQualified, "serving qualification was not recorded separately");
        var promoted = await rt.Training.PromoteAsync(training.TrainingRunId, rt.OwnerContext).ConfigureAwait(false);
        Expect(promoted.Promoted && promoted.State == "promoted", "training promotion did not complete after qualification");
        return "Blitz fallback disclosed; monotonic observations; stale target/review gates; approved action ack; interrupt/takeover/recording/close; ALORA only selected experts train; checkpoints; held-out evaluation; serving qualification before promotion";
    }

    private async Task<string> DevelopmentExtensionsSourcesAsync()
    {
        var rt = _runtime;
        const string content = "verify-extension-package";
        const string extensionId = "ext.verify.demo";
        const string version = "1.0.0";
        var signature = rt.Signatures.Sign($"{extensionId}|{version}|{content}");
        var manifest = new ExtensionManifest(
            extensionId,
            version,
            "Verify extension",
            "user:verify-publisher",
            "MIT",
            "source:verify",
            ">=10.1.0 <11.0.0",
            ["command.invoke"],
            [new ContributionDescriptor("command", "verify.hello", "10.1.0", "entry.verify")],
            [],
            ["linux-x64", "windows-x64"],
            signature,
            "pkg:ext.verify.demo@1.0.0");
        var installed = await rt.Extensions.InstallAsync(manifest, content, rt.OwnerContext).ConfigureAwait(false);
        Expect(installed.Lifecycle == ExtensionLifecycle.Installed && !installed.Enabled, "extension install implicitly enabled the extension");
        var enabled = await rt.Extensions.EnableAsync(extensionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(enabled.Lifecycle == ExtensionLifecycle.Enabled && enabled.Enabled, "extension did not enable");
        var capabilities = await rt.Extensions.CapabilitiesAsync(extensionId, rt.OwnerContext).ConfigureAwait(false);
        Expect(capabilities.Count == 1 && capabilities[0].Description.Contains("grants no", StringComparison.OrdinalIgnoreCase), "extension capability metadata was not declaration-only");
        await ExpectV10Async(() => rt.Extensions.InstallAsync(manifest, content + "-tampered", rt.OwnerContext), "dev.signature_invalid", "tampered extension signature").ConfigureAwait(false);
        var removed = await rt.Extensions.UninstallAsync(extensionId, "keep", rt.OwnerContext).ConfigureAwait(false);
        Expect(removed.Lifecycle == ExtensionLifecycle.Removed && !removed.Enabled, "extension uninstall did not preserve the data choice and remove contributions");
        await ExpectV10Async(() => rt.Extensions.EnableAsync(extensionId, rt.OwnerContext), "dev.extension_state", "enable removed extension").ConfigureAwait(false);

        var draft = await rt.Projects.CreateAsync(new ProjectCreateRequest("verify-project", "build", "/tmp/v10-verify-project", "linux-x64", EnvironmentAvailable: false, ["linux-x64"]), rt.OwnerContext).ConfigureAwait(false);
        Expect(!draft.SourceCreated && draft.State == "setup_draft_saved" && draft.SetupDraftId is not null, "unavailable environment did not retain a setup draft instead of creating source");
        var created = await rt.Projects.CreateAsync(new ProjectCreateRequest("verify-project", "build", "/tmp/v10-verify-project", "linux-x64", EnvironmentAvailable: true, ["linux-x64"]), rt.OwnerContext).ConfigureAwait(false);
        Expect(created.SourceCreated && created.State == "created", "available environment did not create the project");
        var openedProject = await rt.Projects.OpenAsync(created.ProjectId, rt.OwnerContext).ConfigureAwait(false);
        Expect(openedProject.ProjectId == created.ProjectId && openedProject.Targets.Contains("linux-x64"), "project open did not select the created project identity");

        var sourceRef = new ResourceRef("verify-source", rt.Owner.PrincipalId, "document");
        await rt.Resources.RegisterAsync(new RegisterResourceRequest(sourceRef, "verify-source.cs", "document", "1.0.0", "document", Classification.Private, "class Initial {}", null, null), rt.OwnerContext).ConfigureAwait(false);
        var view1 = await rt.Sources.OpenAsync(sourceRef, "tab-1", rt.OwnerContext).ConfigureAwait(false);
        var view2 = await rt.Sources.OpenAsync(sourceRef, "tab-2", rt.OwnerContext).ConfigureAwait(false);
        Expect(view1.DocumentId == view2.DocumentId && view2.Views.Count == 2, "same source opened under two document identities or lost a view");
        var saved = await rt.Sources.SaveAsync(sourceRef, "1", "class Updated {}", rt.OwnerContext).ConfigureAwait(false);
        Expect(saved.Revision == "2" && saved.DirtyState == "clean", "source save did not commit a new canonical revision");
        await ExpectV10Async(() => rt.Sources.SaveAsync(sourceRef, "1", "class Conflict {}", rt.OwnerContext), "dev.source_conflict", "stale source save").ConfigureAwait(false);
        var closedView = await rt.Sources.CloseViewAsync(sourceRef, "tab-1", rt.OwnerContext).ConfigureAwait(false);
        Expect(closedView.Views.Count == 1 && closedView.Views[0].ViewId == "tab-2", "closing one view affected the wrong view");
        var diagnostic = await rt.Sources.PublishDiagnosticAsync(
            new SourceDiagnostic("verify-diag-1", DiagnosticSeverity.Error, "VERIFY001", "Expected ';'", sourceRef, new SourceRange(3, 14, 3, 15), DiagnosticSourceKind.Deterministic, "compiler"),
            rt.OwnerContext).ConfigureAwait(false);
        var sourceAfter = await rt.Sources.GetAsync(sourceRef, rt.OwnerContext).ConfigureAwait(false);
        Expect(sourceAfter.Diagnostics?.Any(item => item.DiagnosticId == diagnostic.DiagnosticId && item.Range.StartLine == 3) ?? false, "diagnostic was not retained with its exact source range");
        return "signed extension install/enable/capabilities/uninstall with tampered refusal; project setup draft vs created source; one source identity across two views; optimistic save and conflict; versioned diagnostic range";
    }

    private async Task<string> DevelopmentBuildDeployAsync()
    {
        var rt = _runtime;
        var graph = await rt.Builds.PlanAsync("verify-project", "linux-x64", ["compile", "link"], rt.OwnerContext).ConfigureAwait(false);
        Expect(graph.Nodes.Count == 2 && graph.InputsDigest.Length == 64, "build plan did not record nodes and inputs digest");
        var built = await rt.Builds.RunAsync("verify-project", "linux-x64", ["source:1"], new DelegateBuildExecutor((_, _, _, progress, _, _) => { progress(50, "compiling"); return Task.FromResult(new BuildExecutionResult(true, "artifact://verify/1", null)); }), rt.OwnerContext).ConfigureAwait(false);
        Expect(built.State == BuildState.Completed && built.Progress == 100 && built.ArtifactRef == "artifact://verify/1", "successful build did not complete with its artifact");
        var failed = await rt.Builds.RunAsync("verify-project", "linux-x64", ["source:1"], new DelegateBuildExecutor((_, _, _, _, _, _) => Task.FromResult(new BuildExecutionResult(false, null, "compile error"))), rt.OwnerContext).ConfigureAwait(false);
        Expect(failed.State == BuildState.Failed && failed.Error == "compile error" && failed.LastValidArtifactRef == "artifact://verify/1", "failed build did not preserve the last valid artifact");
        var discovered = await rt.Tests.DiscoverAsync("verify-project", ["verify.t1", "verify.t2"], rt.OwnerContext).ConfigureAwait(false);
        var tested = await rt.Tests.RunAsync(discovered.RunId, (_, _) => Task.FromResult<IReadOnlyList<TestOutcome>>([new TestOutcome("verify.t1", "passed", true, "fixture:1"), new TestOutcome("verify.t2", "passed", true, "fixture:2")]), rt.OwnerContext).ConfigureAwait(false);
        Expect(tested.State == "completed" && tested.Outcomes.Count == 2 && tested.Outcomes.All(item => item.FixtureOnly), "fixture test evidence was not labelled and completed");

        var plan = await rt.Deployments.PlanAsync(new DeploymentRequest("local-target", "production", ["artifact://verify/1"], ["copy", "verify"], ["artifact verified"], true, "artifact://verify/0"), rt.OwnerContext).ConfigureAwait(false);
        Expect(plan.PlanHash.Length == 64 && plan.ReviewRequired, "deployment plan did not compute its exact hash");
        await ExpectV10Async(() => rt.Deployments.ApplyAsync(plan.DeploymentId, "changed-plan-hash", null, rt.OwnerContext), "dev.deployment_plan_changed", "changed deployment plan hash").ConfigureAwait(false);
        await ExpectV10Async(() => rt.Deployments.ApplyAsync(plan.DeploymentId, plan.PlanHash, null, rt.OwnerContext), "trust.approval_required", "deployment without approval").ConfigureAwait(false);
        var reviewer = await rt.RegisterAndAuthenticateAsync("user:verify-deploy-reviewer", PrincipalKind.User, "Deploy Reviewer", "deploy-reviewer-pass").ConfigureAwait(false);
        var approval = await rt.Permissions.RequestApprovalAsync(
            new ApprovalInput(rt.Owner, "deploy.apply", "10.1.0", [new ResourceRef("local-target", "deployment", "target")], [$"plan:{plan.PlanHash}"], rt.OwnerScope, "Apply deployment to production", ApprovalRisk.High, plan.PlanHash),
            rt.OwnerContext).ConfigureAwait(false);
        await rt.Permissions.DecideApprovalAsync(approval.ApprovalId, true, null, reviewer).ConfigureAwait(false);
        var deployed = await rt.Deployments.ApplyAsync(plan.DeploymentId, plan.PlanHash, approval.ApprovalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(deployed.Success && deployed.State == "applied" && deployed.Outcomes[0].Outcome == "applied", "deployment did not apply with its exact approval and target receipt");
        var rollback = await rt.Deployments.RollbackAsync(plan.DeploymentId, rt.OwnerContext).ConfigureAwait(false);
        Expect(rollback.Success && rollback.State == "rolled_back", "deployment rollback did not restore the previous artifact");

        var secret = "verify-secret-value-42";
        var redacted = await rt.Redactor.RedactAsync($"build log: token={secret} and again {secret}", [secret], rt.OwnerContext).ConfigureAwait(false);
        Expect(redacted.RedactedCount == 2 && !redacted.RedactedText.Contains(secret, StringComparison.Ordinal) && redacted.RedactedText.Contains("[REDACTED]", StringComparison.Ordinal), "secret redaction did not remove every injected value from the log");
        Expect(!File.ReadAllText(Path.Combine(rt.DataDirectory, "audit.jsonl")).Contains(secret, StringComparison.Ordinal), "redaction audit recorded the secret value");

        await rt.Diagnostics.PublishAsync(new DiagnosticItem("verify-diag-error", DiagnosticSeverity.Error, "E001", "Deterministic failure", rt.Owner.PrincipalId, SourceKind: DiagnosticSourceKind.Deterministic), rt.OwnerContext).ConfigureAwait(false);
        await rt.Diagnostics.PublishAsync(new DiagnosticItem("verify-diag-hint", DiagnosticSeverity.Hint, "H001", "Model suggestion", rt.Owner.PrincipalId, SourceKind: DiagnosticSourceKind.ModelSuggestion), rt.OwnerContext).ConfigureAwait(false);
        var diagnostics = await rt.Diagnostics.QueryAsync(rt.Owner.PrincipalId, rt.OwnerContext).ConfigureAwait(false);
        Expect(diagnostics.Count == 2 && diagnostics.Any(item => item.SourceKind == DiagnosticSourceKind.Deterministic) && diagnostics.Any(item => item.SourceKind == DiagnosticSourceKind.ModelSuggestion), "diagnostic counts/sources were not preserved separately");

        var extra = await rt.Builds.CancelAsync(failed.RunId, rt.OwnerContext).ConfigureAwait(false);
        Expect(extra.State is BuildState.Failed or BuildState.Cancelled, "cancelling a terminal build mutated it incorrectly");
        return "build progress/cancellation/failure retains last valid artifact; fixture tests labelled; deployment hash/approval/target receipt/rollback; secret redaction absent from logs/audit; deterministic vs heuristic diagnostics";
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task ExpectV10Async(Func<Task> action, string expectedCode, string context)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (V10Exception exception)
        {
            if (exception.Error.Code != expectedCode)
            {
                throw new InvalidOperationException($"{context}: expected {expectedCode}, got {exception.Error.Code}: {exception.Error.Message}");
            }

            return;
        }

        throw new InvalidOperationException($"{context}: expected {expectedCode} but no exception was thrown");
    }

    private sealed class CountingOperationHandler : IOperationHandler
    {
        public int Calls { get; private set; }

        public Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            var receipt = new OperationReceipt("pending", operation.OperationId, OperationState.Committed, operation.Target.Owner, operation.EffectClass, operation.IdempotencyKey, DateTimeOffset.UtcNow);
            return Task.FromResult(new OperationDispatchResult(receipt, false, null, "executed"));
        }
    }

    private sealed class DulcheToolHandler : IToolHandler
    {
        public int Calls { get; private set; }

        public Task<string> InvokeAsync(string argsJson, OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult("tool:" + argsJson);
        }
    }

    private sealed class TypedResourceHandler : IOperationHandler
    {
        private readonly IResourceRegistry _registry;

        public TypedResourceHandler(IResourceRegistry registry) => _registry = registry;

        public int Calls { get; private set; }

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input,
            RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            var receipt = await _registry.CommitAsync(
                operation.Target,
                operation.ExpectedRevision,
                new ChangeSet("Typed operation", input ?? string.Empty),
                ctx,
                ct).ConfigureAwait(false);
            var dispatch = new OperationReceipt($"typed-handler-{Guid.NewGuid():N}", operation.OperationId,
                OperationState.Committed, operation.Target.Owner, operation.EffectClass, operation.IdempotencyKey,
                receipt.At, receipt.Revision, null, null, null, operation.ApprovalRef);
            return new OperationDispatchResult(dispatch, false, receipt.Ref.ToString(), input);
        }
    }

    private sealed class CounterCommandHandler : ICommandHandler
    {
        public int Calls { get; private set; }

        public Task<OperationDispatchResult> ExecuteAsync(CommandDescriptor descriptor, CommandContext context, string argsJson, RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            var receipt = new OperationReceipt("pending", descriptor.CommandId, OperationState.Committed, descriptor.Owner, EffectClass.LocalWrite, "command", DateTimeOffset.UtcNow);
            return Task.FromResult(new OperationDispatchResult(receipt, false, null, "handled"));
        }
    }

    private sealed class CounterNotificationHandler : INotificationActionHandler
    {
        public int Calls { get; private set; }

        public Task<OperationDispatchResult> ExecuteAsync(NotificationRecord notification, NotificationAction action, RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            var receipt = new OperationReceipt("pending", notification.NotificationId, OperationState.Committed, "F-IFACE", EffectClass.LocalWrite, $"notification|{notification.NotificationId}|{action.ActionId}", DateTimeOffset.UtcNow);
            return Task.FromResult(new OperationDispatchResult(receipt, false, null, "actioned"));
        }
    }

    private sealed class TestTransactionParticipant : ITransactionParticipant
    {
        public TestTransactionParticipant(string participantId) => ParticipantId = participantId;
        public string ParticipantId { get; }
        public bool FailCommit { get; set; }
        public Task<ParticipantPrepareResult> PrepareAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default) => Task.FromResult(new ParticipantPrepareResult(true));
        public Task<ParticipantCommitReceipt> CommitAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default) =>
            Task.FromResult(FailCommit
                ? new ParticipantCommitReceipt(ParticipantId, ParticipantId, "failed", "verification injected commit failure")
                : new ParticipantCommitReceipt(ParticipantId, ParticipantId, "committed"));
        public Task AbortAsync(TransactionRecord transaction, RequestContext ctx, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestUndoOwner : IUndoOwner
    {
        private readonly IResourceRegistry _registry;
        public TestUndoOwner(IResourceRegistry registry, string ownerId) { _registry = registry; OwnerId = ownerId; }
        public string OwnerId { get; }
        public async Task<string?> ApplyInverseAsync(UndoGroup group, string direction, RequestContext ctx, CancellationToken ct = default)
        {
            var target = direction == "undo" ? group.BeforeRevision : group.AfterRevision;
            var receipt = await _registry.RestoreRevisionAsync(group.Resource, target, ctx, ct).ConfigureAwait(false);
            return receipt.Revision;
        }
    }

    private sealed class RemoteCountingHandler : IRemoteActionHandler
    {
        private readonly Func<string> _action;

        public RemoteCountingHandler(Func<string> action) => _action = action;

        public int Calls { get; private set; }

        public Task<string> ExecuteAsync(RemoteOperationView operation, RequestContext ctx, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_action());
        }
    }

    private sealed class DelegateBuildExecutor : IBuildExecutor
    {
        private readonly Func<string, string, IReadOnlyList<string>, Action<int, string>, RequestContext, CancellationToken, Task<BuildExecutionResult>> _execute;
        public DelegateBuildExecutor(Func<string, string, IReadOnlyList<string>, Action<int, string>, RequestContext, CancellationToken, Task<BuildExecutionResult>> execute) => _execute = execute;
        public Task<BuildExecutionResult> ExecuteAsync(string projectId, string targetId, IReadOnlyList<string> inputs, Action<int, string> progress, RequestContext ctx, CancellationToken ct) => _execute(projectId, targetId, inputs, progress, ctx, ct);
    }
}
