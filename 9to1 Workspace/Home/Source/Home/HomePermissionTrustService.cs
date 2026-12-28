using System.Text.Json;
using System.Security.Cryptography;
using HavenOS.Home.Core;

namespace HavenOS.Home.PermissionsTrustNotifications;

/// <summary>
/// Home-owned permission decision and trust state for app API calls. The caller cannot select an
/// action risk: the trusted target-action resolver supplies it for every request.
/// </summary>
public sealed partial class HomePermissionTrustService
{
    internal bool IsBoundToStore(IHomeCoreStateStore candidate) => ReferenceEquals(_stateStore, candidate);
    // Trusted configured catalog only; no request/page metadata supplies a policy.
    internal HomePermissionActionPolicy? ResolveTrustedActionPolicy(string appId, string actionId)
    { try { return _resolvePolicy(appId, actionId); } catch { return null; } }

    private static readonly TimeSpan AcceptAndTrustLifetime = TimeSpan.FromDays(30);
    private const int AuditPageSize = 100;
    private const string StateRecordId = "home.permissions-trust";
    private const string StateRecordType = "home.permissions-trust";
    private const int StateSchemaVersion = 1;
    private readonly IHomeCoreStateStore _stateStore;
    private readonly Func<string, string, HomePermissionActionPolicy?> _resolvePolicy;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<SessionApproval> _sessionApprovals = [];

    // Kept only on this authenticated Home service. Only a decision on the
    // mounted registered-project prompt can populate this set. Every access
    // still needs a newly issued, verified read-only registration and claim.
    private readonly HashSet<(Haven.Application.AuthenticatedResourceActor Actor, string Session, string Folder)>
        _approvedProjectReads = [];

    private static (Haven.Application.AuthenticatedResourceActor Actor, string Session, string Folder)?
        ProjectReadKey(HomePermissionRequest request)
    {
        if (!IsRegisteredReadAction(request) || !HasExactRegisteredReadScope(request) ||
            request.Impact.ResourceBinding?.OriginalActor is not { } actor ||
            request.SessionId != "dev:registered-source:" + actor.AuthenticationRevision) return null;
        return (actor, request.SessionId, request.Scope.Objects[0].ObjectId);
    }

    public HomePermissionTrustService(
        IHomeCoreStateStore stateStore,
        Func<string, string, HomePermissionActionPolicy?> resolveTargetActionPolicy,
        TimeProvider? timeProvider = null)
    {
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _resolvePolicy = resolveTargetActionPolicy ?? throw new ArgumentNullException(nameof(resolveTargetActionPolicy));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<HomePermissionAuthorization> AuthorizeAsync(HomePermissionRequestSubmission submission, CancellationToken cancellationToken = default) =>
        AuthorizeOriginalImportCoreAsync(submission, cancellationToken);

    internal Task<HomePermissionAuthorization> AuthorizeSelectedProjectFileAsync(HomeResourcePreparedReview file,
        HomeClaimedResourceAttestation project, CancellationToken token)
    {
        if (!file.CanonicalAdmission || !file.IssuedBy(project.Issuer) || !project.Issuer.IsBoundToPermissions(this) ||
            file.Actor != project.Actor || file.Submission.Scope.ActionName != HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction)
            throw new UnauthorizedAccessException("The selected file requires its original project.");
        return AuthorizeOriginalImportCoreAsync(file.Submission, token, project: project);
    }

    // A caller-supplied folder, path, request id or matching fingerprint is never enough.
    // Only an active Home claim under an explicit in-memory session decision qualifies.
    private bool CoversSelectedProjectFile(PersistedState state, HomePermissionRequest request,
        HomeClaimedResourceAttestation project)
    {
        if (!ReferenceEquals(project.Issuer.CaptureClaimedAttestation(project.Capability), project) ||
            project.OriginalWriteContext != null || project.Capability.TargetAppId != "dev" ||
            project.Capability.ActionId != HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction ||
            request.Scope is not { TargetAppId: "dev", ActionName: HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction,
                IncludesAllObjects: false, Objects.Count: 1 } ||
            request.Policy is not { Risk: HomePermissionRisk.Routine, RequiresPerActionApproval: true,
                IsReversible: true, HasExternalSideEffects: false } ||
            request.Impact.ResourceBinding is not { SchemaVersion: 1, Scopes.Count: 1 } file ||
            file.OriginalActor != project.Actor || project.Capability.Scopes.Count != 1) return false;
        var scope = file.Scopes[0];
        if (scope.Kind != "dev.project.source" || scope.Access != Haven.Application.ResourceAccess.Read ||
            !scope.Id.StartsWith("dev-project-file:", StringComparison.Ordinal) ||
            request.SessionId != "dev:selected-file:" + scope.Id ||
            request.Scope.Objects[0] != new HomeObjectReference(scope.Kind, scope.Id)) return false;
        var parent = state.Requests.SingleOrDefault(r => r.RequestId == project.Capability.RequestId);
        return parent is { State: HomePermissionRequestState.Executing, AppliedTrustLevel: HomeTrustLevel.Session,
                AppliedGrantId: null } && parent.Caller == request.Caller && parent.Policy == project.Policy &&
            parent.Impact.ResourceBinding is { Scopes.Count: 1 } binding && binding.Scopes[0] == project.Capability.Scopes[0] &&
            ProjectReadKey(parent) is { } key && key.Actor == project.Actor && key.Folder == scope.Revision &&
            _approvedProjectReads.Contains(key);
    }

    private async Task<HomePermissionAuthorization> AuthorizeOriginalImportCoreAsync(HomePermissionRequestSubmission submission, CancellationToken cancellationToken = default,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null, HomeClaimedResourceAttestation? project = null)
    {
        ArgumentNullException.ThrowIfNull(submission);
        HomePermissionCallerIdentity caller;
        HomePermissionScope scope;
        try
        {
            caller = submission.Caller.Validate();
            scope = submission.Scope.Validate();
            if (string.IsNullOrWhiteSpace(submission.SessionId))
                throw new ArgumentException("A broker-issued session identity is required.", nameof(submission.SessionId));
        }
        catch (ArgumentException exception)
        {
            return new HomePermissionAuthorization(
                HomePermissionRequestState.Denied, "HOME_PERMISSION_REQUEST_INVALID", exception.Message,
                submission.RequestId ?? NewId(), null);
        }

        HomePermissionActionPolicy? policy;
        var policyResolutionFailed = false;
        if (originalSource is not null) policy = originalSource.Invoke(() => _resolvePolicy(scope.TargetAppId, scope.ActionName));
        else
        {
            try { policy = _resolvePolicy(scope.TargetAppId, scope.ActionName); }
            catch { policy = null; policyResolutionFailed = true; }
        }
        var now = _timeProvider.GetUtcNow();
        var requestId = string.IsNullOrWhiteSpace(submission.RequestId) ? NewId() : submission.RequestId.Trim();
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            if (state.Requests.Any(item => item.RequestId == requestId))
                return new HomePermissionAuthorization(HomePermissionRequestState.Denied, "HOME_REQUEST_ID_CONFLICT",
                    "That request identity has already been used.", requestId, null);
            var request = new HomePermissionRequest(
                requestId, caller, submission.SessionId.Trim(), scope,
                policy ?? new HomePermissionActionPolicy(HomePermissionRisk.High, false, false, true),
                submission.Impact ?? HomePermissionImpactPreview.Unknown, now,
                HomePermissionRequestState.PendingApproval, false, null, null, null);
            state.Requests.Add(request);
            AddAudit(state, request, HomePermissionAuditKind.RequestReceived, null, null, null, now);

            if (policy is null)
                return await DenyAndSaveAsync(state, request,
                    policyResolutionFailed ? "HOME_ACTION_POLICY_UNAVAILABLE" : "HOME_ACTION_NOT_REGISTERED",
                    policyResolutionFailed
                        ? "Home could not verify this action's trusted risk policy. The action remains blocked."
                        : "The target app has not registered this action with Home's trusted action catalogue.",
                    now, cancellationToken, originalSource).ConfigureAwait(false);

            if (IsRegisteredReadAction(request) && !HasExactRegisteredReadScope(request))
                return await DenyAndSaveAsync(state, request, "HOME_REGISTERED_READ_SCOPE_REQUIRED",
                    "The canonical exact registered project READ scope is unavailable.", now, cancellationToken,
                    originalSource).ConfigureAwait(false);

            if (state.BlockedCallerIds.Contains(caller.CallerId, StringComparer.Ordinal))
            {
                request = request with
                {
                    State = HomePermissionRequestState.Blocked,
                    ResultCode = "HOME_CALLER_BLOCKED",
                    ResultMessage = "This caller is blocked in Home Settings.",
                };
                ReplaceRequest(state, request);
                AddAudit(state, request, HomePermissionAuditKind.DecisionMade, HomePermissionRequestState.Blocked,
                    request.ResultCode, request.ResultMessage, now);
                await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
                return Authorization(request);
            }

            await ExpireGrantsAsync(state, now, cancellationToken).ConfigureAwait(false);
            var grant = FindApplicableGrant(state, request, now);
            if (grant is not null)
            {
                grant = grant with { LastUsedAt = now };
                if (grant.TrustLevel == HomeTrustLevel.TemporaryAlwaysTrust && grant.RemainingActions is { } actions)
                    grant = grant with { RemainingActions = Math.Max(0, actions - 1) };
                ReplaceGrant(state, grant);
                request = request with
                {
                    State = HomePermissionRequestState.Approved,
                    AppliedTrustLevel = grant.TrustLevel,
                    AppliedGrantId = grant.GrantId,
                    ResultCode = "HOME_PERMISSION_GRANTED_BY_TRUST",
                    ResultMessage = "An active trust grant covers this exact caller, action and scope.",
                };
                ReplaceRequest(state, request);
                await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
                return Authorization(request);
            }

            var coveredFile = project != null && CoversSelectedProjectFile(state, request, project);
            if (coveredFile || ProjectReadKey(request) is { } key && _approvedProjectReads.Contains(key))
            {
                request = request with
                {
                    State = HomePermissionRequestState.Approved,
                    AppliedTrustLevel = HomeTrustLevel.Session,
                    ResultCode = "HOME_PERMISSION_GRANTED_FOR_SESSION",
                    ResultMessage = coveredFile
                        ? "Your Build project session covers this selected source file."
                        : "You allowed Build to read this registered project for the current session."
                };
                ReplaceRequest(state, request);
                AddAudit(state, request, HomePermissionAuditKind.DecisionMade, request.State, request.ResultCode,
                    request.ResultMessage, now, request.AppliedTrustLevel);
                await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
                return Authorization(request);
            }
            if (policy.RequiresPerActionApproval || policy.Risk != HomePermissionRisk.Routine)
            {
                _sessionApprovals.RemoveAll(item => item.CallerId == caller.CallerId &&
                    ScopeEquals(item.Scope, scope) && item.SessionId == submission.SessionId);
            }
            else if (_sessionApprovals.Any(item => item.CallerId == caller.CallerId &&
                item.SessionId == submission.SessionId.Trim() && ScopeEquals(item.Scope, scope)))
            {
                request = request with
                {
                    State = HomePermissionRequestState.Approved,
                    AppliedTrustLevel = HomeTrustLevel.Session,
                    ResultCode = "HOME_PERMISSION_GRANTED_FOR_SESSION",
                    ResultMessage = "This exact action and scope was approved for the current session.",
                };
                ReplaceRequest(state, request);
                await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
                return Authorization(request);
            }

            request = request with
            {
                ResultCode = "HOME_PERMISSION_REQUIRED",
                ResultMessage = "Home approval is required before the target app action can execute.",
            };
            ReplaceRequest(state, request);
            await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
            return Authorization(request);
        }
        finally
        {
            if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release());
        }
    }

    /// <summary>Owner transaction gate for an already consumed approval; this never starts or renews execution.</summary>
    public Task<bool> IsExecutionCurrentAsync(string requestId, CancellationToken cancellationToken = default) =>
        IsExecutionCurrentOriginalSetupCoreAsync(requestId, cancellationToken);

    private async Task<bool> IsExecutionCurrentOriginalSetupCoreAsync(string requestId, CancellationToken cancellationToken,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            var request = state.Requests.SingleOrDefault(item => item.RequestId == requestId);
            if (request is null || request.State != HomePermissionRequestState.Executing ||
                state.BlockedCallerIds.Contains(request.Caller.CallerId, StringComparer.Ordinal)) return false;
            if (request.AppliedGrantId is not { } grantId) return true;
            return state.Grants.Any(grant => grant.GrantId == grantId && !grant.IsRevoked &&
                GrantCallerMatches(grant, request) && ScopeEquals(grant.Scope, request.Scope) &&
                (grant.ExpiresAt is null || grant.ExpiresAt > _timeProvider.GetUtcNow()));
        }
        finally { if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release()); }
    }

    /// <summary>Actual durable request observation only. No creation, expiration write or approval grant.
    /// Collections are detached so callers cannot mutate the producer's loaded state.</summary>
    public Task<HomePermissionRequest?> ReadRequestObservationAsync(string requestId, CancellationToken cancellationToken = default) =>
        ReadRequestObservationOriginalImportCoreAsync(requestId, cancellationToken);

    private async Task<HomePermissionRequest?> ReadRequestObservationOriginalImportCoreAsync(string requestId, CancellationToken cancellationToken = default,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            var request = state.Requests.SingleOrDefault(item => item.RequestId == requestId);
            return request is null ? null : request with
            {
                Scope = request.Scope with { Objects = Array.AsReadOnly(request.Scope.Objects.ToArray()) },
                Impact = request.Impact with
                {
                    AffectedObjectTypes = Array.AsReadOnly(request.Impact.AffectedObjectTypes.ToArray()),
                    KnownObjects = Array.AsReadOnly(request.Impact.KnownObjects.ToArray()),
                    ResourceBinding = request.Impact.ResourceBinding is { } binding
                        ? binding with { Scopes = Array.AsReadOnly(binding.Scopes.ToArray()) } : null
                }
            };
        }
        finally { if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release()); }
    }

    /// <summary>Reads the decision for an existing request without creating a new action or reusing trust.</summary>
    public Task<HomePermissionAuthorization> GetAuthorizationAsync(string requestId, CancellationToken cancellationToken = default) =>
        GetAuthorizationOriginalImportCoreAsync(requestId, cancellationToken);

    private async Task<HomePermissionAuthorization> GetAuthorizationOriginalImportCoreAsync(string requestId, CancellationToken cancellationToken = default,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            var request = state.Requests.SingleOrDefault(r => r.RequestId == requestId);
            return request is null
                ? new(HomePermissionRequestState.Denied, "HOME_PERMISSION_REQUEST_NOT_FOUND", "The request was not found.", requestId, null)
                : Authorization(request);
        }
        finally { if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release()); }
    }

    /// <summary>Trusted Home UI observation only, after the exact native scene is mounted and visible.
    /// This audit acknowledgement never approves, trusts or begins execution.</summary>
    public async Task<HomePermissionOperationResult> AcknowledgePromptDisplayedAsync(string requestId,
        string displayedRequestDigest, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(requestId) || string.IsNullOrWhiteSpace(displayedRequestDigest))
            return Failure("HOME_PROMPT_OBSERVATION_INVALID", "The exact displayed request is required.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var request = FindPending(state, requestId);
            if (request is null) return Failure("HOME_REQUEST_NOT_PENDING", "The request is no longer awaiting approval.");
            var actualDigest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
            if (!StringComparer.Ordinal.Equals(displayedRequestDigest, actualDigest))
                return Failure("HOME_PROMPT_REQUEST_CHANGED", "The request changed. Display and review it again.");
            if (state.Audit.Any(item => item.RequestId == requestId &&
                item.Kind == HomePermissionAuditKind.ApprovalPromptShown && item.ResultCode == "HOME_PROMPT_DISPLAY_ACKNOWLEDGED"))
                return Success("HOME_PROMPT_DISPLAY_ACKNOWLEDGED", "The native Home prompt display is already recorded.");
            AddAudit(state, request, HomePermissionAuditKind.ApprovalPromptShown, request.State,
                "HOME_PROMPT_DISPLAY_ACKNOWLEDGED", "The exact pending request was displayed by the native Home scene.",
                _timeProvider.GetUtcNow());
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return Success("HOME_PROMPT_DISPLAY_ACKNOWLEDGED", "The native Home prompt display is recorded.");
        }
        finally { _gate.Release(); }
    }

    public async Task<HomePermissionOperationResult> MarkAlwaysTrustWarningShownAsync(
        string requestId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return Failure("HOME_REQUEST_ID_INVALID", "A request ID is required.");
        var now = _timeProvider.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var request = FindPending(state, requestId);
            if (request is null) return Failure("HOME_REQUEST_NOT_PENDING", "The permission request is no longer awaiting approval.");
            request = request with { AlwaysTrustWarningShown = true };
            ReplaceRequest(state, request);
            AddAudit(state, request, HomePermissionAuditKind.ApprovalPromptShown, request.State,
                "HOME_ALWAYS_TRUST_WARNING_SHOWN", "The prominent Always Trust warning was displayed.", now);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return Success("HOME_ALWAYS_TRUST_WARNING_SHOWN", "The Always Trust warning is recorded.");
        }
        finally { _gate.Release(); }
    }

    public Task<HomePermissionOperationResult> DecideAsync(
        string requestId,
        HomeApprovalChoice choice,
        bool userConfirmedAlwaysTrustWarning = false,
        HomeTrustGrantOptions? temporaryOptions = null,
        CancellationToken cancellationToken = default) =>
        DecideCoreAsync(requestId, choice, userConfirmedAlwaysTrustWarning, temporaryOptions, null, cancellationToken);

    /// <summary>Narrow affirmative decision from the native, exact registered-project READ prompt.
    /// This is not an alternative warning receipt or approval route for any other action. The
    /// caller must bind this invocation to its distinct actual user decision, not prompt display.</summary>
    public Task<HomePermissionOperationResult> DecideRegisteredProjectReadTrustAsync(string requestId,
        Haven.Application.AuthenticatedResourceActor expectedActor, string exactDisplayedProjectObjectId,
        string exactDisplayedRequestDigest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedActor);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactDisplayedProjectObjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactDisplayedRequestDigest);
        return DecideCoreAsync(requestId, HomeApprovalChoice.AcceptAndAlwaysTrust,
            false, null, (expectedActor, exactDisplayedProjectObjectId, exactDisplayedRequestDigest), cancellationToken);
    }

    public Task<HomePermissionOperationResult> DecideRegisteredProjectReadForSessionAsync(string requestId,
        Haven.Application.AuthenticatedResourceActor expectedActor, string exactDisplayedProjectObjectId,
        string exactDisplayedRequestDigest, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expectedActor);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactDisplayedProjectObjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(exactDisplayedRequestDigest);
        return DecideCoreAsync(requestId, HomeApprovalChoice.Accept, false, null,
            (expectedActor, exactDisplayedProjectObjectId, exactDisplayedRequestDigest), token);
    }

    internal Task<HomePermissionOperationResult> ConfirmOriginalPersonalStoreLinkAsync(string requestId,
        Haven.Application.AuthenticatedResourceActor actor, string kind, string storeId, string digest, CancellationToken token) =>
        DecideCoreAsync(requestId, HomeApprovalChoice.AcceptOnce, false, null, null, token,
            (actor, kind + ":" + storeId, digest));

    internal Task<HomePermissionOperationResult> ConfirmBuildStepAsync(HomeResourcePreparedReview review,
        CancellationToken token) => DecideCoreAsync(review.RequestId, HomeApprovalChoice.AcceptOnce, false,
            null, null, token, localBuildStep: review);

    private async Task<HomePermissionOperationResult> DecideCoreAsync(
        string requestId, HomeApprovalChoice choice, bool userConfirmedAlwaysTrustWarning,
        HomeTrustGrantOptions? temporaryOptions,
        (Haven.Application.AuthenticatedResourceActor Actor, string ObjectId, string Digest)? exactRegisteredDecision,
        CancellationToken cancellationToken,
        (Haven.Application.AuthenticatedResourceActor Actor, string ObjectId, string Digest)? exactPersonalLink = null,
        HomeResourcePreparedReview? localBuildStep = null)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return Failure("HOME_REQUEST_ID_INVALID", "A request ID is required.");
        var now = _timeProvider.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var request = FindPending(state, requestId);
            if (request is null) return Failure("HOME_REQUEST_NOT_PENDING", "The permission request is no longer awaiting approval.");

            if (localBuildStep is { } starter && (choice != HomeApprovalChoice.AcceptOnce ||
                starter.Actor.AccountId is not null || starter.Actor.OrganisationId is not null ||
                !request.Caller.IsVerified || request.Caller.CallerId != starter.Actor.ActorId ||
                request.Caller.Origin != starter.Actor.ProfileId ||
                request.Caller.IdentityVersion != starter.Actor.AuthenticationRevision ||
                state.BlockedCallerIds.Contains(request.Caller.CallerId, StringComparer.Ordinal) ||
                request.Scope is not { TargetAppId: "dev", IncludesAllObjects: false, Objects.Count: 1 } ||
                request.Policy.HasExternalSideEffects || request.Impact.IsUnknown ||
                request.Scope.ActionName is not (HomeDeveloperProjectReadAdmissionSource.ReadAction or
                    HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction or
                    HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction or
                    HomeDeveloperProjectSetupPermissionSource.SetupAction or HomeDeveloperProjectEditAdmissionSource.CreateAction) ||
                request.AppliedGrantId != null || request.AppliedTrustLevel != null ||
                ResolveTrustedActionPolicy("dev", request.Scope.ActionName) != request.Policy ||
                !HomeResourceOperationBroker.MatchesPrepared(starter.Submission, request)))
                return Failure("HOME_BUILD_TARGET_CHANGED", "Check the selected project again.");
            // Check the exact operation under the decision lock. A screen label, local
            // caller name or another pending import can never authorise this action.
            if (exactPersonalLink is { } link &&
                (choice != HomeApprovalChoice.AcceptOnce || link.Actor.AccountId is not null ||
                 link.Actor.OrganisationId is not null ||
                 state.BlockedCallerIds.Contains(link.Actor.ActorId, StringComparer.Ordinal) ||
                 ResolveTrustedActionPolicy(request.Scope.TargetAppId, request.Scope.ActionName) != request.Policy ||
                 request.SessionId != link.Actor.AuthenticationRevision ||
                 !request.Caller.IsVerified || request.Caller.CallerId != link.Actor.ActorId ||
                 request.Caller.Origin != link.Actor.ProfileId || request.Caller.IdentityVersion != link.Actor.AuthenticationRevision ||
                 request.Scope is not { TargetAppId: "9to1.home.local-profile", ActionName: "home.profile.importStore",
                     IncludesAllObjects: false, Objects: [{ ObjectType: "local-resource-store", ObjectId: var target }] } ||
                 target != link.ObjectId || request.Policy is not { Risk: HomePermissionRisk.High,
                     IsReversible: false, HasExternalSideEffects: false, RequiresPerActionApproval: true } ||
                 request.Impact is not { IsUnknown: false, AffectedObjectCount: 1, KnownObjects: [var affected] } ||
                 affected != request.Scope.Objects[0] || request.Impact.ArgumentsDigest != link.Digest ||
                 request.AppliedGrantId is not null || request.AppliedTrustLevel is not null))
                return Failure("HOME_STORE_LINK_CHANGED", "Check the local library again before linking it.");

            var registeredReadAction = IsRegisteredReadAction(request);
            if (exactRegisteredDecision is { } exact &&
                (!registeredReadAction || !HasExactRegisteredReadScope(request) ||
                 request.Impact.ResourceBinding?.OriginalActor != exact.Actor ||
                 request.Scope.Objects[0].ObjectId != exact.ObjectId ||
                 exact.Digest != Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request))) ||
                 !state.Audit.Any(item => item.RequestId == requestId &&
                     item.Kind == HomePermissionAuditKind.ApprovalPromptShown &&
                     item.ResultCode == "HOME_PROMPT_DISPLAY_ACKNOWLEDGED")))
                return Failure("HOME_REGISTERED_READ_TRUST_SCOPE_REQUIRED",
                    "Persistent reading is only available for the exact registered project shown to this user.");

            if (registeredReadAction &&
                (choice is HomeApprovalChoice.AcceptAndTrust or HomeApprovalChoice.GrantTemporaryTrustedAccess ||
                 (choice is HomeApprovalChoice.Accept or HomeApprovalChoice.AcceptAndAlwaysTrust) &&
                    exactRegisteredDecision is null || choice == HomeApprovalChoice.Accept && ProjectReadKey(request) is null))
                return Failure("HOME_REGISTERED_READ_DISTINCT_DECISION_REQUIRED",
                    "Use the explicit registered-project read decision, not general persistent access.");

            if (choice == HomeApprovalChoice.AcceptAndAlwaysTrust && exactRegisteredDecision is null &&
                (!request.AlwaysTrustWarningShown || !userConfirmedAlwaysTrustWarning))
                return Failure("HOME_ALWAYS_TRUST_WARNING_REQUIRED", "Always Trust requires the warning step and explicit confirmation.");

            if (choice == HomeApprovalChoice.GrantTemporaryTrustedAccess)
            {
                if (!request.AlwaysTrustWarningShown || !userConfirmedAlwaysTrustWarning)
                    return Failure("HOME_ALWAYS_TRUST_WARNING_REQUIRED", "Temporary trusted access requires the warning step and explicit confirmation.");
                try { temporaryOptions = (temporaryOptions ?? throw new ArgumentException("Temporary access limits are required.")).Validate(); }
                catch (ArgumentException exception) { return Failure("HOME_TEMPORARY_TRUST_OPTIONS_INVALID", exception.Message); }
            }

            switch (choice)
            {
                case HomeApprovalChoice.Decline:
                    request = FinishDecision(request, HomePermissionRequestState.Denied,
                        "HOME_PERMISSION_DENIED", "The user declined this permission request.", null);
                    break;
                case HomeApprovalChoice.DeclineAndBlock:
                    if (!state.BlockedCallerIds.Contains(request.Caller.CallerId, StringComparer.Ordinal))
                        state.BlockedCallerIds.Add(request.Caller.CallerId);
                    AddAudit(state, request, HomePermissionAuditKind.CallerBlocked, HomePermissionRequestState.Blocked,
                        "HOME_CALLER_BLOCKED", "The user blocked this caller.", now);
                    request = FinishDecision(request, HomePermissionRequestState.Blocked,
                        "HOME_CALLER_BLOCKED", "The request was declined and the caller was blocked.", null);
                    break;
                case HomeApprovalChoice.AcceptOnce:
                    // Only the request is approved. In particular, do not add
                    // a reusable entry for a later call with the same scope.
                    request = FinishDecision(request, HomePermissionRequestState.Approved,
                        "HOME_PERMISSION_ACCEPTED", "Approved this request once.", HomeTrustLevel.Session);
                    break;
                case HomeApprovalChoice.Accept:
                    if (!registeredReadAction)
                        _sessionApprovals.Add(new SessionApproval(request.Caller.CallerId, request.SessionId, request.Scope));
                    request = FinishDecision(request, HomePermissionRequestState.Approved,
                        "HOME_PERMISSION_ACCEPTED", "This exact action and scope was approved for the current session.", HomeTrustLevel.Session);
                    break;
                case HomeApprovalChoice.AcceptAndTrust:
                    if (request.Policy.RequiresPerActionApproval || request.Policy.Risk != HomePermissionRisk.Routine)
                        return Failure("HOME_TRUST_SCOPE_REQUIRES_EXPLICIT_APPROVAL", "This elevated action requires explicit approval each time unless Always Trust explicitly covers it.");
                    if (string.IsNullOrWhiteSpace(request.Caller.IdentityVersion))
                        return Failure("HOME_CALLER_IDENTITY_VERSION_REQUIRED", "A tamper-evident caller identity version is required before persistent trust can be granted.");
                    var trustedGrant = CreateGrant(request, HomeTrustLevel.AcceptAndTrust, now,
                        now + AcceptAndTrustLifetime, null, null);
                    state.Grants.Add(trustedGrant);
                    AddAudit(state, request, HomePermissionAuditKind.TrustGranted, HomePermissionRequestState.Approved,
                        "HOME_ACCEPT_AND_TRUST_GRANTED", "A 30-day trust grant was created for the requested scope.", now,
                        HomeTrustLevel.AcceptAndTrust);
                    request = FinishDecision(request, HomePermissionRequestState.Approved,
                        "HOME_ACCEPT_AND_TRUST_GRANTED", "The requested ordinary scope was approved and trusted for 30 days.", HomeTrustLevel.AcceptAndTrust)
                        with { AppliedGrantId = trustedGrant.GrantId };
                    break;
                case HomeApprovalChoice.AcceptAndAlwaysTrust:
                    if (string.IsNullOrWhiteSpace(request.Caller.IdentityVersion))
                        return Failure("HOME_CALLER_IDENTITY_VERSION_REQUIRED", "A tamper-evident caller identity version is required before persistent trust can be granted.");
                    var alwaysGrant = CreateGrant(request, HomeTrustLevel.AlwaysTrust, now, null, null, null);
                    state.Grants.Add(alwaysGrant);
                    var decisionCode = exactRegisteredDecision is null
                        ? "HOME_ALWAYS_TRUST_GRANTED" : "HOME_REGISTERED_PROJECT_READ_TRUST_GRANTED";
                    var decisionText = exactRegisteredDecision is null
                        ? "The requested scope was approved with persistent trust."
                        : "The user explicitly allowed reading this registered project until access is revoked.";
                    AddAudit(state, request, HomePermissionAuditKind.TrustGranted, HomePermissionRequestState.Approved,
                        decisionCode, decisionText, now, HomeTrustLevel.AlwaysTrust);
                    request = FinishDecision(request, HomePermissionRequestState.Approved,
                        "HOME_ALWAYS_TRUST_GRANTED", decisionText, HomeTrustLevel.AlwaysTrust) with { AppliedGrantId = alwaysGrant.GrantId };
                    break;
                case HomeApprovalChoice.GrantTemporaryTrustedAccess:
                    if (string.IsNullOrWhiteSpace(request.Caller.IdentityVersion))
                        return Failure("HOME_CALLER_IDENTITY_VERSION_REQUIRED", "A tamper-evident caller identity version is required before temporary trust can be granted.");
                    var temporaryGrant = CreateGrant(request, HomeTrustLevel.TemporaryAlwaysTrust, now,
                        temporaryOptions!.Duration is { } duration ? now + duration : null,
                        temporaryOptions.ActionCount, temporaryOptions.Fallback);
                    state.Grants.Add(temporaryGrant);
                    AddAudit(state, request, HomePermissionAuditKind.TemporaryTrustGranted, HomePermissionRequestState.Approved,
                        "HOME_TEMPORARY_TRUST_GRANTED", "The user granted limited temporary trusted access.", now,
                        HomeTrustLevel.TemporaryAlwaysTrust);
                    request = FinishDecision(request, HomePermissionRequestState.Approved,
                        "HOME_TEMPORARY_TRUST_GRANTED", "The requested scope was approved within the selected temporary limit.", HomeTrustLevel.TemporaryAlwaysTrust)
                        with { AppliedGrantId = temporaryGrant.GrantId };
                    break;
                default:
                    return Failure("HOME_APPROVAL_CHOICE_INVALID", "The selected approval choice is not supported.");
            }

            ReplaceRequest(state, request);
            AddAudit(state, request, HomePermissionAuditKind.DecisionMade, request.State,
                request.ResultCode, request.ResultMessage, now, request.AppliedTrustLevel);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            if (exactRegisteredDecision is not null && choice == HomeApprovalChoice.Accept &&
                request.State == HomePermissionRequestState.Approved && ProjectReadKey(request) is { } key)
                _approvedProjectReads.Add(key);
            if (choice == HomeApprovalChoice.DeclineAndBlock)
                _approvedProjectReads.RemoveWhere(item => item.Actor.ActorId == request.Caller.CallerId);
            else if (choice == HomeApprovalChoice.Decline && ProjectReadKey(request) is { } denied)
                _approvedProjectReads.Remove(denied);
            return Success(request.ResultCode!, request.ResultMessage!);
        }
        finally { _gate.Release(); }
    }

    public Task<HomePermissionOperationResult> RecordExecutionAsync(string requestId, HomeExecutionOutcome outcome, CancellationToken cancellationToken = default) =>
        RecordExecutionOriginalImportCoreAsync(requestId, outcome, cancellationToken);

    private async Task<HomePermissionOperationResult> RecordExecutionOriginalImportCoreAsync(string requestId, HomeExecutionOutcome outcome, CancellationToken cancellationToken = default,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        try { outcome.Validate(); }
        catch (ArgumentException exception) { return Failure("HOME_EXECUTION_OUTCOME_INVALID", exception.Message); }
        outcome = outcome with { AffectedObjects = Array.AsReadOnly(outcome.AffectedObjects.ToArray()) };
        var now = _timeProvider.GetUtcNow();
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            var index = state.Requests.FindIndex(request => request.RequestId == requestId);
            if (index < 0) return Failure("HOME_PERMISSION_REQUEST_NOT_FOUND", "The audited permission request was not found.");
            var request = state.Requests[index];
            if (request.State is not (HomePermissionRequestState.Approved or HomePermissionRequestState.Executing))
            {
                var recorded = state.Audit.LastOrDefault(item => item.RequestId == requestId && item.Kind == HomePermissionAuditKind.ExecutionCompleted);
                if (request.State == outcome.State && request.ResultCode == outcome.Code && request.ResultMessage == outcome.Message &&
                    recorded is not null && recorded.RequestState == outcome.State && recorded.ResultCode == outcome.Code &&
                    recorded.ResultMessage == outcome.Message && recorded.AffectedObjects.SequenceEqual(outcome.AffectedObjects))
                    return Success("HOME_EXECUTION_ALREADY_AUDITED", "The exact owner outcome was already recorded.");
                return Failure("HOME_PERMISSION_NOT_AUTHORIZED", "The target action cannot execute without an approved request.");
            }
            if (request.Policy.RequiresPerActionApproval && request.AppliedTrustLevel == HomeTrustLevel.AlwaysTrust &&
                !(IsRegisteredReadAction(request) && HasExactRegisteredReadScope(request) &&
                  request.State == HomePermissionRequestState.Executing))
                return Failure("HOME_TARGET_POLICY_REQUIRES_CONFIRMATION", "The target action policy requires an explicit approval for this execution.");

            if (outcome.State == HomePermissionRequestState.Executing)
            {
                request = request with { State = HomePermissionRequestState.Executing };
                ReplaceRequest(state, request);
                AddAudit(state, request, HomePermissionAuditKind.ExecutionStarted, request.State,
                    outcome.Code, outcome.Message, now, request.AppliedTrustLevel, outcome.AffectedObjects);
            }
            else
            {
                request = request with
                {
                    State = outcome.State,
                    ResultCode = outcome.Code,
                    ResultMessage = outcome.Message,
                };
                ReplaceRequest(state, request);
                AddAudit(state, request, HomePermissionAuditKind.ExecutionCompleted, outcome.State,
                    outcome.Code, outcome.Message, now, request.AppliedTrustLevel, outcome.AffectedObjects);
                if (request.AppliedGrantId is not null && request.AppliedTrustLevel == HomeTrustLevel.TemporaryAlwaysTrust &&
                    state.Grants.FirstOrDefault(grant => grant.GrantId == request.AppliedGrantId) is { IsRevoked: false, RemainingActions: 0 } exhaustedGrant)
                    await ExpireTemporaryGrantAsync(state, exhaustedGrant, now, cancellationToken).ConfigureAwait(false);
            }
            await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
            return Success("HOME_EXECUTION_AUDITED", "The target execution state was added to the Home audit trail.");
        }
        finally { if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release()); }
    }

    /// <summary>Rechecks trust revocation and expiry at the dispatch boundary before the target runs.</summary>
    public Task<HomePermissionAuthorization> BeginExecutionAsync(string requestId, CancellationToken cancellationToken = default) =>
        BeginExecutionOriginalImportCoreAsync(requestId, cancellationToken);

    private async Task<HomePermissionAuthorization> BeginExecutionOriginalImportCoreAsync(string requestId, CancellationToken cancellationToken = default,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return new HomePermissionAuthorization(HomePermissionRequestState.Denied, "HOME_REQUEST_ID_INVALID",
                "A permission request ID is required.", string.Empty, null);
        var now = _timeProvider.GetUtcNow();
        await WaitOriginalImportPermissionGateAsync(originalSource, cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken, originalSource).ConfigureAwait(false);
            await ExpireGrantsAsync(state, now, cancellationToken).ConfigureAwait(false);
            var requestIndex = state.Requests.FindLastIndex(item => item.RequestId == requestId);
            if (requestIndex < 0)
                return new HomePermissionAuthorization(HomePermissionRequestState.Denied,
                    "HOME_PERMISSION_REQUEST_NOT_FOUND", "The permission request was not found.", requestId, null);
            var request = state.Requests[requestIndex];
            if (request.State != HomePermissionRequestState.Approved)
                return new HomePermissionAuthorization(request.State, "HOME_PERMISSION_NOT_AUTHORIZED",
                    "Only an approved request may be dispatched.", requestId, request.AppliedTrustLevel);
            if (state.BlockedCallerIds.Contains(request.Caller.CallerId, StringComparer.Ordinal))
                return new HomePermissionAuthorization(HomePermissionRequestState.Blocked, "HOME_CALLER_BLOCKED",
                    "The caller was blocked before target dispatch.", requestId, null);
            if (request.AppliedTrustLevel is HomeTrustLevel.AcceptAndTrust or HomeTrustLevel.AlwaysTrust or HomeTrustLevel.TemporaryAlwaysTrust)
            {
                var activeGrant = state.Grants.Any(grant => !grant.IsRevoked &&
                    GrantCallerMatches(grant, request) && grant.GrantId == request.AppliedGrantId &&
                    ScopeEquals(grant.Scope, request.Scope) && grant.TrustLevel == request.AppliedTrustLevel &&
                    (grant.ExpiresAt is null || grant.ExpiresAt > now) &&
                    (grant.RemainingActions is null || grant.RemainingActions > 0 ||
                        grant.TrustLevel == HomeTrustLevel.TemporaryAlwaysTrust && grant.RemainingActions == 0));
                if (!activeGrant)
                {
                    var pending = request with
                    {
                        State = HomePermissionRequestState.PendingApproval,
                        AppliedTrustLevel = null,
                        ResultCode = "HOME_PERMISSION_REQUIRED",
                        ResultMessage = "The trust grant changed before dispatch; request approval again.",
                    };
                    ReplaceRequest(state, pending);
                    AddAudit(state, pending, HomePermissionAuditKind.DecisionMade, pending.State,
                        pending.ResultCode, pending.ResultMessage, now);
                    await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
                    return Authorization(pending);
                }
            }

            var executing = request with
            {
                State = HomePermissionRequestState.Executing,
                ResultCode = "HOME_EXECUTION_STARTED",
                ResultMessage = "The target app action has begun.",
            };
            ReplaceRequest(state, executing);
            AddAudit(state, executing, HomePermissionAuditKind.ExecutionStarted, executing.State,
                executing.ResultCode, executing.ResultMessage, now, executing.AppliedTrustLevel);
            await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
            return Authorization(executing);
        }
        finally { if (originalSource is null) _gate.Release(); else originalSource.Run(() => _gate.Release()); }
    }

    public async Task<HomePermissionOperationResult> NarrowGrantAsync(
        string grantId,
        HomePermissionScope narrowedScope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(narrowedScope);
        HomePermissionScope scope;
        try { scope = narrowedScope.Validate(); }
        catch (ArgumentException exception) { return Failure("HOME_PERMISSION_SCOPE_INVALID", exception.Message); }
        var now = _timeProvider.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var index = state.Grants.FindIndex(grant => grant.GrantId == grantId && !grant.IsRevoked);
            if (index < 0) return Failure("HOME_GRANT_NOT_FOUND", "An active grant with that identity was not found.");
            var grant = state.Grants[index];
            if (!IsNarrowerOrEqual(grant.Scope, scope))
                return Failure("HOME_GRANT_SCOPE_WIDENING_DENIED", "Grant editing can remove access but cannot add actions, apps or objects.");
            grant = grant with { Scope = scope };
            state.Grants[index] = grant;
            AddGrantAudit(state, grant, HomePermissionAuditKind.TrustNarrowed,
                "HOME_GRANT_NARROWED", "The user narrowed this grant's target scope.", now);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return Success("HOME_GRANT_NARROWED", "The grant was narrowed; future requests are checked against the updated scope.");
        }
        finally { _gate.Release(); }
    }

    public async Task<HomePermissionOperationResult> RevokeGrantAsync(
        string grantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(grantId)) return Failure("HOME_GRANT_ID_INVALID", "A grant ID is required.");
        var now = _timeProvider.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var index = state.Grants.FindIndex(grant => grant.GrantId == grantId && !grant.IsRevoked);
            if (index < 0) return Failure("HOME_GRANT_NOT_FOUND", "An active grant with that identity was not found.");
            var grant = state.Grants[index] with { IsRevoked = true };
            state.Grants[index] = grant;
            AddGrantAudit(state, grant, HomePermissionAuditKind.TrustRevoked,
                "HOME_GRANT_REVOKED", "The user revoked this trust grant.", now);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return Success("HOME_GRANT_REVOKED", "The grant was revoked before future authorization checks.");
        }
        finally { _gate.Release(); }
    }

    public async Task<HomePermissionOperationResult> BlockCallerAsync(
        string callerId,
        CancellationToken cancellationToken = default) => await SetCallerBlockedAsync(callerId, true, cancellationToken).ConfigureAwait(false);

    public async Task<HomePermissionOperationResult> UnblockCallerAsync(
        string callerId,
        CancellationToken cancellationToken = default) => await SetCallerBlockedAsync(callerId, false, cancellationToken).ConfigureAwait(false);

    public async Task<HomePermissionManagementSnapshot> GetSnapshotAsync(
        int auditOffset = 0,
        int auditPageSize = AuditPageSize,
        CancellationToken cancellationToken = default)
    {
        if (auditOffset < 0) throw new ArgumentOutOfRangeException(nameof(auditOffset));
        if (auditPageSize is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(auditPageSize));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();
            var changed = await ExpireGrantsAsync(state, now, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (changed) await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            var audit = state.Audit.OrderByDescending(entry => entry.Timestamp).ThenByDescending(entry => entry.AuditId)
                .Skip(auditOffset).Take(auditPageSize + 1).ToArray();
            return new HomePermissionManagementSnapshot(
                state.Requests.Where(request => request.State == HomePermissionRequestState.PendingApproval)
                    .OrderBy(request => request.RequestedAt).ToArray(),
                state.Grants.OrderBy(grant => grant.Caller.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(grant => grant.CreatedAt).ToArray(),
                state.BlockedCallerIds.Order(StringComparer.Ordinal).ToArray(),
                audit.Take(auditPageSize).ToArray(),
                audit.Length > auditPageSize ? (auditOffset + auditPageSize).ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
        }
        finally { _gate.Release(); }
    }

    private async Task<HomePermissionOperationResult> SetCallerBlockedAsync(
        string callerId,
        bool blocked,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(callerId)) return Failure("HOME_CALLER_ID_INVALID", "A stable caller ID is required.");
        callerId = callerId.Trim();
        var now = _timeProvider.GetUtcNow();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var wasBlocked = state.BlockedCallerIds.Contains(callerId, StringComparer.Ordinal);
            if (blocked == wasBlocked)
                return Success(blocked ? "HOME_CALLER_ALREADY_BLOCKED" : "HOME_CALLER_ALREADY_UNBLOCKED",
                    blocked ? "The caller is already blocked." : "The caller is already unblocked.");
            if (blocked) state.BlockedCallerIds.Add(callerId);
            else state.BlockedCallerIds.RemoveAll(item => item == callerId);
            var caller = state.Requests.LastOrDefault(item => item.Caller.CallerId == callerId)?.Caller ??
                new HomePermissionCallerIdentity(callerId, callerId, null, null, false);
            AddCallerAudit(state, caller, blocked ? HomePermissionAuditKind.CallerBlocked : HomePermissionAuditKind.CallerUnblocked,
                blocked ? "HOME_CALLER_BLOCKED" : "HOME_CALLER_UNBLOCKED",
                blocked ? "The user blocked this caller." : "The user unblocked this caller.", now);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
            return Success(blocked ? "HOME_CALLER_BLOCKED" : "HOME_CALLER_UNBLOCKED",
                blocked ? "The caller is blocked from future API permission requests." : "The caller may request permissions again.");
        }
        finally { _gate.Release(); }
    }

    private async Task<bool> ExpireGrantsAsync(PersistedState state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var expired = state.Grants.Where(item => !item.IsRevoked &&
            (item.ExpiresAt <= now || item.TrustLevel == HomeTrustLevel.TemporaryAlwaysTrust && item.RemainingActions is <= 0)).ToArray();
        foreach (var grant in expired)
            await ExpireTemporaryGrantAsync(state, grant, now, cancellationToken).ConfigureAwait(false);
        return expired.Length != 0;
    }

    private async Task ExpireTemporaryGrantAsync(
        PersistedState state,
        HomePermissionGrant grant,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (grant.IsRevoked) return;
        var expired = grant with { IsRevoked = true, RemainingActions = 0 };
        ReplaceGrant(state, expired);
        AddGrantAudit(state, expired, HomePermissionAuditKind.TrustExpired,
            "HOME_TRUST_EXPIRED", "The temporary trust limit ended.", now);
        if (grant.TrustLevel == HomeTrustLevel.TemporaryAlwaysTrust &&
            grant.TemporaryFallback == HomeTemporaryGrantFallback.AcceptAndTrust)
        {
            var fallback = new HomePermissionGrant(
                NewId(), grant.Caller, grant.Scope, HomeTrustLevel.AcceptAndTrust,
                now, now + AcceptAndTrustLifetime, null, null, grant.LastUsedAt, false);
            state.Grants.Add(fallback);
            AddGrantAudit(state, fallback, HomePermissionAuditKind.TrustGranted,
                "HOME_TEMPORARY_TRUST_ROLLED_DOWN", "Temporary trust ended and rolled down to a 30-day ordinary trust grant.", now);
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static bool IsRegisteredReadAction(HomePermissionRequest request) =>
        request.Scope.TargetAppId == "dev" &&
        request.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction;

    /// <summary>Presentation only. A mounted acknowledgement and a distinct decision remain required.</summary>
    public static bool ShowsRegisteredProjectReadTrust(HomePermissionRequest request, Haven.Application.AuthenticatedResourceActor actor) =>
        request.State == HomePermissionRequestState.PendingApproval && IsRegisteredReadAction(request) &&
        HasExactRegisteredReadScope(request) && request.Impact.ResourceBinding?.OriginalActor == actor;

    private static bool HasExactRegisteredReadScope(HomePermissionRequest request)
    {
        if (!request.Policy.RequiresPerActionApproval || request.Policy.Risk != HomePermissionRisk.Routine ||
            !request.Policy.IsReversible || request.Policy.HasExternalSideEffects ||
            request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 ||
            request.Impact.ResourceBinding is not { SchemaVersion: 1, Scopes.Count: 1 } binding ||
            !request.Caller.IsVerified || binding.OriginalActor is not { AccountId: null, OrganisationId: null } local ||
            !Guid.TryParseExact(local.ProfileId, "D", out var profile) || profile == Guid.Empty ||
            local.ActorId != "local-profile:" + local.ProfileId ||
            binding.OriginalActor.ActorId != request.Caller.CallerId ||
            binding.OriginalActor.ProfileId != request.Caller.Origin ||
            binding.OriginalActor.AuthenticationRevision != request.Caller.IdentityVersion)
            return false;
        var selection = binding.Scopes[0];
        var item = request.Scope.Objects[0];
        return HomeDeveloperProjectReadAdmissionSource.IsRegisteredSelectionScope(selection) &&
            item.ObjectType == HomeDeveloperProjectReadAdmissionSource.RegisteredReadObjectKind &&
            item.ObjectId == selection.Revision;
    }

    private static bool GrantCallerMatches(HomePermissionGrant grant, HomePermissionRequest request)
    {
        if (grant.Caller.CallerId != request.Caller.CallerId) return false;
        if (!IsRegisteredReadAction(request)) return grant.Caller.IdentityVersion == request.Caller.IdentityVersion;
        // Only the explicit permanent registered-folder READ survives an app restart.
        // The actual request, capability nonce and canonical actor remain bound to
        // the new authenticated session. All other grants still match their original session.
        return grant.TrustLevel == HomeTrustLevel.AlwaysTrust && grant.Caller.IsVerified &&
            grant.Caller.Origin == request.Caller.Origin && HasExactRegisteredReadScope(request);
    }

    private static HomePermissionGrant? FindApplicableGrant(PersistedState state, HomePermissionRequest request, DateTimeOffset now)
    {
        // Only an explicit, exact permanent grant can persist for registered
        // reads. The session choice is held separately in memory.
        var registeredRead = IsRegisteredReadAction(request);
        if (registeredRead ? !HasExactRegisteredReadScope(request) : request.Policy.RequiresPerActionApproval) return null;
        return state.Grants
            .Where(grant => !registeredRead || grant.TrustLevel == HomeTrustLevel.AlwaysTrust)
            .Where(grant => !grant.IsRevoked && GrantCallerMatches(grant, request) &&
                ScopeEquals(grant.Scope, request.Scope) && (grant.ExpiresAt is null || grant.ExpiresAt > now) &&
                (grant.RemainingActions is null || grant.RemainingActions > 0))
            .Where(grant => request.Policy.Risk == HomePermissionRisk.Routine || grant.TrustLevel is HomeTrustLevel.AlwaysTrust or HomeTrustLevel.TemporaryAlwaysTrust)
            .OrderByDescending(grant => grant.TrustLevel)
            .ThenByDescending(grant => grant.CreatedAt)
            .FirstOrDefault();
    }

    private async Task<HomePermissionAuthorization> DenyAndSaveAsync(
        PersistedState state,
        HomePermissionRequest request,
        string code,
        string message,
        DateTimeOffset now,
        CancellationToken cancellationToken, HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        request = request with { State = HomePermissionRequestState.Denied, ResultCode = code, ResultMessage = message };
        ReplaceRequest(state, request);
        AddAudit(state, request, HomePermissionAuditKind.DecisionMade, request.State, code, message, now);
        await SaveAsync(state, cancellationToken, originalSource).ConfigureAwait(false);
        return Authorization(request);
    }

    private static HomePermissionRequest? FindPending(PersistedState state, string requestId) =>
        state.Requests.LastOrDefault(request => request.RequestId == requestId && request.State == HomePermissionRequestState.PendingApproval);

    private static HomePermissionRequest FinishDecision(
        HomePermissionRequest request,
        HomePermissionRequestState state,
        string code,
        string message,
        HomeTrustLevel? trust) => request with
        {
            State = state,
            AppliedTrustLevel = trust,
            ResultCode = code,
            ResultMessage = message,
        };

    private static HomePermissionGrant CreateGrant(
        HomePermissionRequest request,
        HomeTrustLevel trustLevel,
        DateTimeOffset now,
        DateTimeOffset? expiresAt,
        int? remainingActions,
        HomeTemporaryGrantFallback? fallback) => new(
            NewId(), request.Caller, request.Scope, trustLevel, now, expiresAt, remainingActions, fallback, null, false);

    private static bool IsNarrowerOrEqual(HomePermissionScope oldScope, HomePermissionScope newScope)
    {
        if (oldScope.TargetAppId != newScope.TargetAppId || oldScope.ActionName != newScope.ActionName)
            return false;
        if (ScopeEquals(oldScope, newScope)) return true;
        if (!oldScope.IncludesAllObjects && newScope.IncludesAllObjects) return false;
        if (oldScope.IncludesAllObjects) return true;
        var oldObjects = oldScope.Objects.ToHashSet();
        return newScope.Objects.All(oldObjects.Contains);
    }

    private static void AddAudit(
        PersistedState state,
        HomePermissionRequest request,
        HomePermissionAuditKind kind,
        HomePermissionRequestState? requestState,
        string? code,
        string? message,
        DateTimeOffset now,
        HomeTrustLevel? trust = null,
        IReadOnlyList<HomeObjectReference>? affectedObjects = null) => state.Audit.Add(new HomePermissionAuditEvent(
            NewId(), request.RequestId, request.Caller.CallerId, request.Scope.TargetAppId, request.Scope.ActionName,
            request.Scope, request.Policy.Risk, trust ?? request.AppliedTrustLevel, kind, requestState, now,
            affectedObjects ?? request.Impact.KnownObjects, code, message));

    private static void AddGrantAudit(
        PersistedState state,
        HomePermissionGrant grant,
        HomePermissionAuditKind kind,
        string code,
        string message,
        DateTimeOffset now) => state.Audit.Add(new HomePermissionAuditEvent(
            NewId(), null, grant.Caller.CallerId, grant.Scope.TargetAppId, grant.Scope.ActionName, grant.Scope,
            null, grant.TrustLevel, kind, null, now, grant.Scope.Objects, code, message));

    private static void AddCallerAudit(
        PersistedState state,
        HomePermissionCallerIdentity caller,
        HomePermissionAuditKind kind,
        string code,
        string message,
        DateTimeOffset now) => state.Audit.Add(new HomePermissionAuditEvent(
            NewId(), null, caller.CallerId, null, null, null, null, null, kind, null, now, [], code, message));

    // Join the real original outcome to the journal in the same durable Home snapshot.
    // A terminal file checkpoint, app retry, or caller-reported outcome alone cannot permit Play.
    internal static bool HasExactCompletedGamesHudAudit(HomeCoreStoredState snapshot, HomeGamesHudAttachmentCheckpoint checkpoint)
    {
        if (checkpoint is not { Cursor.Terminal: true, ArmedEffect: null } || checkpoint.Receipts.Length != 4)
            return false;
        var records = snapshot.Records.Where(item => item.RecordId == StateRecordId).Take(2).ToArray();
        if (records is not [var record] || record.RecordType != StateRecordType || record.SchemaVersion != StateSchemaVersion
            || record.Scope != HomeDataScope.DeviceLocal || record.Authority != HomeRecordAuthority.LocalCanonical)
            return false;
        PersistedState? state;
        try { state = record.Payload.Deserialize<PersistedState>(); }
        catch (JsonException) { return false; }
        if (state?.Requests is null || state.Audit is null || state.BlockedCallerIds is null) return false;
        var actor = checkpoint.OriginalActor;
        var requestId = checkpoint.OriginalRequestId;
        var scope = checkpoint.Intent.DescribeHomeScope();
        HomeObjectReference[] objects = [new(scope.Kind, scope.Id)];
        var found = state.Requests.Where(item => item.RequestId == requestId).Take(2).ToArray();
        if (found is not [var request] || request.State != HomePermissionRequestState.Succeeded
            || request.ResultCode != HomeGamesHudAttachmentIntent.CompletedOutcomeCode
            || request.Caller is not { IsVerified: true } caller || caller.CallerId != actor.ActorId
            || caller.Origin != actor.ProfileId || caller.IdentityVersion != actor.AuthenticationRevision
            || state.BlockedCallerIds.Contains(caller.CallerId)
            || request.Policy is not { RequiresPerActionApproval: true }
            || request.AppliedGrantId is not null || request.AppliedTrustLevel != HomeTrustLevel.Session
            || request.Scope is not { TargetAppId: "games", ActionName: HomeGamesHudAttachmentIntent.HomeAction,
                IncludesAllObjects: false, Objects: { } reviewedObjects } || !reviewedObjects.SequenceEqual(objects)
            || request.Impact is not { ResourceBinding: { SchemaVersion: 1, Scopes: { } scopes } binding }
            || binding.OriginalActor != actor || !scopes.SequenceEqual([scope])
            || request.Impact.ArgumentsDigest != scope.Revision || checkpoint.IntentSha256 != scope.Revision)
            return false;
        var completed = state.Audit.Where(item => item.RequestId == requestId
            && item.Kind == HomePermissionAuditKind.ExecutionCompleted).Take(2).ToArray();
        return completed is [var outcome] && outcome.CallerId == caller.CallerId && outcome.TargetAppId == "games"
            && outcome.ActionName == HomeGamesHudAttachmentIntent.HomeAction && outcome.TrustLevel == HomeTrustLevel.Session
            && outcome.RequestState == HomePermissionRequestState.Succeeded && outcome.ResultCode == request.ResultCode
            && outcome.ResultMessage == request.ResultMessage && outcome.AffectedObjects is { } affected
            && affected.SequenceEqual(objects);
    }

    private async Task<PersistedState> LoadAsync(CancellationToken cancellationToken,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        var read = originalSource is null
            ? await _stateStore.ReadAsync(cancellationToken).ConfigureAwait(false)
            : await originalSource.ReadAsync(() => _stateStore.ReadAsync(cancellationToken)).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new HomeFeatureStoreException(read.Failure!.Code.ToString(), read.Failure.Message);
        var record = read.State!.Records.SingleOrDefault(item => item.RecordId == StateRecordId);
        if (record is null) return new PersistedState();
        if (record.RecordType != StateRecordType || record.SchemaVersion != StateSchemaVersion)
            throw new HomeFeatureStoreException("HOME_STATE_VERSION_UNSUPPORTED",
                "Saved permission/trust state has an incompatible record type or schema version.");
        try
        {
            var state = record.Payload.Deserialize<PersistedState>()
                ?? throw new HomeFeatureStoreException("HOME_STATE_INVALID", "Saved permission/trust state has no payload.");
            state.RecordRevision = record.Revision;
            if (state.Requests is null || state.Grants is null || state.BlockedCallerIds is null || state.Audit is null)
                throw new HomeFeatureStoreException("HOME_STATE_INVALID", "Saved permission/trust state is missing required collections.");
            return state;
        }
        catch (JsonException exception)
        {
            throw new HomeFeatureStoreException("HOME_STATE_CORRUPT",
                "Saved permission/trust state could not be decoded and was preserved.", exception);
        }
    }

    private async Task SaveAsync(PersistedState state, CancellationToken cancellationToken,
        HomeOwnershipOriginalSourceCallbacks? originalSource = null)
    {
        var record = new HomeCoreStateRecord(
            StateRecordId, StateRecordType, StateSchemaVersion, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, state.RecordRevision,
            JsonSerializer.SerializeToElement(state));
        var result = originalSource is null
            ? await _stateStore.WriteAsync(record, state.RecordRevision, cancellationToken).ConfigureAwait(false)
            : await originalSource.ReadAsync(() => _stateStore.WriteAsync(record, state.RecordRevision, cancellationToken)).ConfigureAwait(false);
        if (!result.IsSuccess)
            throw new HomeFeatureStoreException(result.Failure!.Code.ToString(), result.Failure.Message);
        state.RecordRevision = result.State!.Records.Single(item => item.RecordId == StateRecordId).Revision;
    }

    private static void ReplaceRequest(PersistedState state, HomePermissionRequest request)
    {
        var index = state.Requests.FindLastIndex(item => item.RequestId == request.RequestId);
        if (index >= 0) state.Requests[index] = request;
    }

    private static void ReplaceGrant(PersistedState state, HomePermissionGrant grant)
    {
        var index = state.Grants.FindIndex(item => item.GrantId == grant.GrantId);
        if (index >= 0) state.Grants[index] = grant;
    }

    private static HomePermissionAuthorization Authorization(HomePermissionRequest request) => new(
        request.State, request.ResultCode ?? "HOME_PERMISSION_REQUIRED",
        request.ResultMessage ?? "Home approval is required before the target app action can execute.",
        request.RequestId, request.AppliedTrustLevel);

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static HomePermissionOperationResult Success(string code, string message) => new(true, code, message);
    private static HomePermissionOperationResult Failure(string code, string message) => new(false, code, message);

    private static bool ScopeEquals(HomePermissionScope left, HomePermissionScope right) =>
        left.TargetAppId == right.TargetAppId && left.ActionName == right.ActionName &&
        left.IncludesAllObjects == right.IncludesAllObjects && left.Objects.Count == right.Objects.Count &&
        left.Objects.All(right.Objects.Contains);

    private sealed record SessionApproval(string CallerId, string SessionId, HomePermissionScope Scope);

    private sealed class PersistedState
    {
        public PersistedState() { }
        public List<HomePermissionRequest> Requests { get; init; } = [];
        public List<HomePermissionGrant> Grants { get; init; } = [];
        public List<string> BlockedCallerIds { get; init; } = [];
        public List<HomePermissionAuditEvent> Audit { get; init; } = [];
        [System.Text.Json.Serialization.JsonIgnore]
        public long RecordRevision { get; set; }
    }
}
