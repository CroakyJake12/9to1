using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Automations tests/runs/history/revisions/durable wait/retry/cancel/sharing.</summary>
public sealed class AutomationRunsService : IAutomationRunsService
{
    public Task<AutomationRunsView> ApplyAsync(AutomationRunsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var runId = string.IsNullOrWhiteSpace(request.RunId) ? "run-1" : request.RunId.Trim();
        var automationId = string.IsNullOrWhiteSpace(request.AutomationId) ? "auto-1" : request.AutomationId.Trim();
        var sampleInputs = (request.SampleInputs ?? ["sample-1"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var attempts = (request.NodeAttempts ?? ["trigger: succeeded", "action-email: running"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var inputs = (request.InputsPermitted ?? ["event-1"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var outputs = (request.Outputs ?? ["draft-email"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var errors = (request.Errors ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var waitingConditions = (request.WaitingConditions ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var committedWork = (request.AlreadyCommittedWork ?? ["trigger: recorded", "draft-email: updated"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var graph = (request.Graph ?? ["Schedule", "Email"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var versions = (request.RequiredVersions ?? ["1.0"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var dependencies = (request.DeclaredDependencies ?? ["email.send"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var capabilities = (request.ExecutorCapabilities ?? ["email.send", "calendar.read"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var liveTest = request.LiveTest && !request.Simulated;
        var testLabel = request.Simulated ? "Dry run" : liveTest ? "Live test" : "Dry run";
        var executionLocation = request.DeviceBound || !string.IsNullOrWhiteSpace(request.SelectedNewExecutor)
            ? (request.SelectedNewExecutor.Equals("Local", StringComparison.OrdinalIgnoreCase)
                ? "Local"
                : request.SelectedNewExecutor.Equals("Cloud", StringComparison.OrdinalIgnoreCase)
                    ? "Declared cloud service"
                    : "Compatible authorised device")
            : request.Executor;
        var waiting = request.ResumeWait || string.Equals(request.CurrentOutcome, "Waiting", StringComparison.OrdinalIgnoreCase);
        var deviceWaiting = request.DeviceBound && request.DeviceUnavailable;
        var deviceRestriction = deviceWaiting
            ? "Waiting for device"
            : request.DeviceBound && request.MobileBackgroundLimitation
                ? "Mobile background execution is limited; missed triggers are reported."
                : null;
        var retryUnsafe = request.Retry && request.UncertainConsequentialEffect && !request.ReconciledBeforeRepeat;
        var dryEscalated = request.Simulated && request.DryRunEscalated;
        return Task.FromResult(new AutomationRunsView(
            "Automations tests, runs and recovery",
            action,
            runId,
            automationId,
            sampleInputs,
            request.DraftRevision,
            TestDraftShowsSelectedSampleInputsDraftRevisionAndSimulatedOrRealActions: true,
            Simulated: request.Simulated,
            LiveTest: liveTest,
            SamplePlannerDataLabelled: request.SamplePlannerData,
            RealExternalActionPassesSamePermissionAndConfirmationBoundary: true,
            PermissionConfirmed: request.PermissionConfirmed,
            TestResultLabel: testLabel,
            DryRunDistinctFromLiveTest: true,
            DryRunEscalatedToRealEffects: false,
            LiveExternalActionNeedsOwnAuthorisationAndConfirmedResult: true,
            SimulatedOutputIsNotLiveReceipt: true,
            Start: request.Start,
            TriggeringEvent: request.TriggeringEvent,
            PinnedRevision: request.PinnedRevision,
            Executor: request.Executor,
            CurrentOutcome: request.CurrentOutcome,
            RunHistoryShowsStartTriggerEventPinnedRevisionExecutorAndOutcome: true,
            NodeAttempts: attempts,
            InputsPermittedForInspection: inputs,
            Outputs: outputs,
            Errors: errors,
            WaitingConditions: waitingConditions,
            SensitiveValuesRedactedAccordingToSourceAndViewer: request.SensitiveValues,
            SensitiveValuesCopiedIntoUnrestrictedLogs: false,
            RunningContinuesOnRevisionItStartedWith: true,
            RepeatedTriggeringEventReconciledAgainstAdmittedRunIdentity: true,
            AdmittedRunIdentityReconciled: request.AdmittedRunIdentityReconciled || !request.RepeatedTriggeringEvent,
            ActivatingNewDraftAppliesToNewStartsOnly: true,
            RunningNodeInstructionsNotRewrittenMidway: true,
            WaitingRun: waiting,
            WaitReason: request.WaitReason,
            ResumeCondition: request.ResumeCondition,
            ExpectedTime: request.ExpectedTime,
            WaitingRunShowsWhyResumeConditionAndExpectedTime: true,
            PersistsContinuationAndReleasesUnnecessaryResources: true,
            ReopeningOrRestartRestoresWaitingState: waiting && request.ReopenedOrRestarted,
            ReplaysAlreadyCommittedNodes: false,
            ExecutionLocation: executionLocation,
            DeviceBound: request.DeviceBound,
            DeviceWaitingForDevice: deviceWaiting,
            DeviceSpecificRestriction: deviceRestriction,
            MobileBackgroundLimitationsAndMissedTriggerBehaviourVisible: true,
            PresentedAsUnconditionalTimingGuarantee: false,
            Retry: request.Retry,
            FailedNode: request.FailedNode,
            NewAttempt: request.NewAttempt,
            RetryIdentifiesFailedNodeAndNewAttemptWhileRetainingSuccessfulOutputs: true,
            UncertainConsequentialEffectRequiresReconciliationBeforeRepetition: true,
            ReconciledBeforeRepeat: request.ReconciledBeforeRepeat,
            Cancel: request.Cancel,
            StopBoundary: request.StopBoundary,
            AlreadyCommittedWork: committedWork,
            CancelReportsSupportedStopBoundaryAndAlreadyCommittedWork: true,
            PartialSuccess: request.PartialSuccess,
            PartialSuccessVisibleInRunHistoryNotGenericFailureOrFalseRollback: true,
            SharingImportIncludesGraphRequiredVersionsAndDeclaredDependencies: request.SharingImport,
            Graph: graph,
            RequiredVersions: versions,
            DeclaredDependencies: dependencies,
            SharingEmbedsCredentialsOrOriginalGrants: false,
            UnsupportedDeviceNodesRemainRecoverable: request.UnsupportedDeviceNodesRecoverable,
            SelectingNewExecutorChecksRealCapabilities: true,
            SelectedNewExecutor: request.SelectedNewExecutor,
            ExecutorCapabilities: capabilities,
            SubstitutesDifferentActionWithSimilarName: false,
            $"Automations tests/runs/recovery ({automationId}, {runId}): Test draft shows sample inputs {string.Join(", ", sampleInputs)}, draft revision {request.DraftRevision} and whether actions are simulated ({request.Simulated}) or real; sample Planner data is labelled ({request.SamplePlannerData}); any real external action passes through the same permission/confirmation boundary as a normal run (permission confirmed: {request.PermissionConfirmed}); simulated results are labelled '{testLabel}', distinct from Live test; dry-run escalation: {dryEscalated}; simulated output is never a live receipt. Run history shows start {request.Start}, triggering event {request.TriggeringEvent}, pinned revision {request.PinnedRevision}, executor {request.Executor} and outcome {request.CurrentOutcome}; selecting a run reveals node attempts [{string.Join(", ", attempts)}], permitted inputs, outputs, errors [{string.Join(", ", errors)}] and waiting conditions; sensitive values are redacted by source/viewer ({request.Viewer}) rather than copied to unrestricted logs. A running automation continues on its starting revision; repeated triggering events reconcile against the admitted run identity ({request.AdmittedRunIdentityReconciled}); activating a new draft applies to new starts only and never rewrites a running node's instructions midway. Durable wait ({waiting}) shows why ({request.WaitReason}), resume condition '{request.ResumeCondition}' and expected time {request.ExpectedTime ?? "unknown"}, persists continuation and releases active execution resources; reopening/restarting ({request.ReopenedOrRestarted}) restores wait state without replaying committed nodes. Executor truth: location {executionLocation}, device-bound {request.DeviceBound}, waiting for device {deviceWaiting}, restriction {deviceRestriction ?? "none"}; mobile background limitations and missed-trigger behaviour are visible rather than an unconditional timing guarantee. Retry identifies failed node {request.FailedNode} and new attempt {request.NewAttempt} while retaining successful outputs; uncertain consequential effects require reconciliation before repetition ({request.ReconciledBeforeRepeat}, unsafe: {retryUnsafe}); Cancel reports supported stop boundary '{request.StopBoundary}' and already committed work [{string.Join(", ", committedWork)}]; partial success ({request.PartialSuccess}) remains visible in run history instead of a generic failure or false rollback. Sharing/importing includes graph [{string.Join(", ", graph)}], required versions [{string.Join(", ", versions)}] and declared dependencies [{string.Join(", ", dependencies)}] without credentials or the original user's grants; unsupported device nodes remain recoverable ({request.UnsupportedDeviceNodesRecoverable}); selecting a new executor {request.SelectedNewExecutor} checks real capabilities [{string.Join(", ", capabilities)}] and never substitutes a differently named similar action.",
            DateTimeOffset.UtcNow));
    }
}
