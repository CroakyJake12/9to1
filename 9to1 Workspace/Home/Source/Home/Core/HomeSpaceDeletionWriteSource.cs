using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>One actual Home individual WRITE for the privately source-issued
/// personal Space deletion/recovery intent. Ownership is only a prerequisite.
/// No user payload, detached scope, or verification receipt alone is approval.
/// The same uncompleted claim admits separate owner-first held fences; never
/// retain a Home lease while acquiring a different product transaction.</summary>
public sealed class HomeSpaceDeletionWriteSource : IOriginalScopedCanonicalResourceAccessResolver,
    ISpaceDeletionWriteAuthorityIssuer, IAsyncDisposable
{
    public const string TargetApp = "spaces";
    public const string DeleteAction = "spaces.delete";
    public const string RecoverAction = "spaces.delete.recover";
    public const string ScopeKind = "space.deletion";
    public string ResourceKind => ScopeKind;
    public static bool IsSupportedAction(string action) => action is DeleteAction or RecoverAction;

    private readonly HomeNativeWindowsOwnerComponents _home;
    private readonly SpaceDeletionOriginalIntentIssuer _producer;
    private readonly object _gate = new();
    private readonly List<Claim> _claims = [];
    private readonly CancellationTokenSource _lifetime = new();
    private bool _retiring;
    private Task? _close;

    public HomeSpaceDeletionWriteSource(HomeNativeWindowsOwnerComponents actualHome, SpaceRegistry registry,
        IVersionedSettingsStore settings, SpaceDeletionOriginalIntentIssuer actualProducer)
    {
        _home = actualHome ?? throw new ArgumentNullException(nameof(actualHome));
        _producer = actualProducer ?? throw new ArgumentNullException(nameof(actualProducer));
        if (!_home.Profiles.IsBoundToStore(_home.StateStore) ||
            !_home.Ownership.IsBoundTo(_home.StateStore, _home.Profiles) ||
            !_home.Resources.IsBoundToActorSource(_home.Profiles) ||
            !_home.Broker.IsBoundToOriginalComposition(_home.Resources, _home.Permissions) ||
            !_producer.HasOriginalRegistry(registry, settings))
            throw new UnauthorizedAccessException("Bind the same actual Home and original Space deletion producer.");
        _producer.BindOriginalWriteAuthorityIssuer(this);
    }

    public bool IsIssuedOriginalWriteAuthority(ISpaceDeletionWriteAuthority authority,
        SpaceDeletionAuthorityBinding binding, AuthenticatedResourceActor actor, ISpaceDeletionRetainedOwnerLease owners) =>
        authority is AdmissionSession actual && actual.IsOriginalAuthority(this, binding, actor, owners);

    private bool Live { get { lock (_gate) return !_retiring; } }

    internal static string ScopeId(SpaceDeletionOriginalIntent intent) =>
        intent.Binding.RegistryStore.StoreId.ToString("D") + ":" +
        intent.Binding.ConversationStore.StoreId.ToString("D") + ":" +
        intent.Space.Id.ToString("D") + ":" + intent.OperationId.ToString("D");

    /// <summary>Capture only current existing personal-store ownership before
    /// any actual SQLite lease. This is read authority for exact preflight,
    /// not a claimed WRITE or grant. A later actual intent requires its review.</summary>
    public async Task<AdmissionSession?> CaptureOriginalAdmissionAsync(SpaceDeletionAuthorityBinding binding,
        AuthenticatedResourceActor actor, Guid spaceId, ISpaceDeletionRetainedOwnerLease owners,
        Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(retain);
        if (!Live || !binding.IsValid || actor.ProfileId != binding.ProfileId ||
            actor.AccountId is not null || actor.OrganisationId is not null ||
            !_producer.IsIssuedOriginalScope(owners, spaceId))
            return null;
        var source = new HomeOwnershipOriginalSourceCallbacks(scope, retain);
        if (!await source.ReadAsync(() => _producer.RevalidateScopeAsync(binding, spaceId, owners, token)).ConfigureAwait(false) ||
            await source.ReadAsync(() => _home.Profiles.GetCurrentWithinOriginalSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false) != actor)
            return null;
        var spaces = await source.ReadAsync(() => _home.Ownership.GetVerifiedWithinOriginalSourceAsync("spaces",
            binding.RegistryStore.StoreId.ToString("D"), source.Run, source.Retain, token).AsTask()).ConfigureAwait(false);
        var conversations = await source.ReadAsync(() => _home.Ownership.GetVerifiedWithinOriginalSourceAsync("canonical.sqlite",
            binding.ConversationStore.StoreId.ToString("D"), source.Run, source.Retain, token).AsTask()).ConfigureAwait(false);
        if (spaces?.Receipt is null || conversations?.Receipt is null ||
            spaces.ResourceKind != "spaces" || conversations.ResourceKind != "canonical.sqlite" ||
            spaces.ProfileId != actor.ProfileId || conversations.ProfileId != actor.ProfileId ||
            spaces.StoreId != binding.RegistryStore.StoreId.ToString("D") ||
            conversations.StoreId != binding.ConversationStore.StoreId.ToString("D") ||
            !_producer.IsIssuedOriginalScope(owners, spaceId) || !Live ||
            await source.ReadAsync(() => _home.Profiles.GetCurrentWithinOriginalSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false) != actor)
            return null;
        return new AdmissionSession(this, binding, actor, spaceId, owners, spaces, conversations, scope, retain);
    }

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken cancellationToken) =>
        new(EvaluateWithinOriginalSourceAsync(actor, actionId, scope, body => body(), _ => { }, cancellationToken));

    public async Task<ResourceAccessDecision> EvaluateWithinOriginalSourceAsync(AuthenticatedResourceActor actor,
        string actionId, ResourceScope resource, Action<Action> scope, Action<Task> retain, CancellationToken token)
    {
        Claim? current;
        lock (_gate) current = !_retiring && IsSupportedAction(actionId)
            ? _claims.SingleOrDefault(claim => claim.Intent.Actor == actor && claim.Action == actionId &&
                claim.Resource == resource && claim.ReviewEligible) : null;
        if (current is null)
            return new(false, "HOME_SPACE_DELETION_PRIVATE_REVIEW_REQUIRED", actor.ActorId, resource.Revision, actor.OrganisationId);
        var source = new HomeOwnershipOriginalSourceCallbacks(scope, retain);
        bool allowed = await source.ReadAsync(() => current.RevalidateReviewAsync(source, token)).ConfigureAwait(false);
        return new(allowed, allowed ? "HOME_SPACE_DELETION_EXACT_REVIEW" : "HOME_SPACE_DELETION_REVIEW_CHANGED",
            actor.ActorId, resource.Revision, actor.OrganisationId);
    }

    private bool IsRetained(Claim claim)
    {
        lock (_gate) return !_retiring && _claims.Any(value => ReferenceEquals(value, claim));
    }

    public ValueTask DisposeAsync()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        Task actual;
        TaskCompletionSource? begin = null;
        lock (_gate)
        {
            _retiring = true;
            if (_close is null)
            {
                begin = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = ClosePublishedAsync(begin.Task);
            }
            actual = _close;
        }
        begin?.SetResult();
        return new(actual);
    }

    private async Task ClosePublishedAsync(Task begin)
    {
        await begin.ConfigureAwait(false);
        var failures = new List<Exception>();
        try { _lifetime.Cancel(); } catch (Exception cause) { failures.Add(cause); }
        Claim[] originals;
        lock (_gate) originals = _claims.ToArray();
        var closes = new List<Task>();
        foreach (var claim in originals)
            try { closes.Add(claim.DisposeAsync().AsTask()); } catch (Exception cause) { failures.Add(cause); }
        foreach (var close in closes)
            try { await close.ConfigureAwait(false); } catch (Exception cause) { failures.Add(close.Exception ?? cause); }
        if (failures.Count != 0) throw new AggregateException("Original Space deletion reviews/held entries remain unresolved.", failures);
        _lifetime.Dispose();
    }

    public sealed class AdmissionSession : ISpaceDeletionConversationAdmission, ISpaceDeletionWriteAuthority
    {
        private readonly HomeSpaceDeletionWriteSource _owner;
        private readonly ISpaceDeletionRetainedOwnerLease _owners;
        private readonly Action<Action> _scope;
        private readonly Action<Task> _retain;
        private readonly object _gate = new();
        private Claim? _claim;
        internal VerifiedResourceStoreOwnership SpacesReceipt { get; }
        internal VerifiedResourceStoreOwnership ConversationReceipt { get; }
        public SpaceDeletionAuthorityBinding Binding { get; }
        public AuthenticatedResourceActor Actor { get; }
        public Guid SpaceId { get; }

        internal AdmissionSession(HomeSpaceDeletionWriteSource owner, SpaceDeletionAuthorityBinding binding,
            AuthenticatedResourceActor actor, Guid spaceId, ISpaceDeletionRetainedOwnerLease owners,
            VerifiedResourceStoreOwnership spaces, VerifiedResourceStoreOwnership conversations,
            Action<Action> scope, Action<Task> retain)
        {
            _owner = owner; Binding = binding; Actor = actor; SpaceId = spaceId; _owners = owners;
            SpacesReceipt = spaces; ConversationReceipt = conversations; _scope = scope; _retain = retain;
        }

        internal bool IsOriginalAuthority(HomeSpaceDeletionWriteSource owner, SpaceDeletionAuthorityBinding binding,
            AuthenticatedResourceActor actor, ISpaceDeletionRetainedOwnerLease owners) =>
            ReferenceEquals(_owner, owner) && Binding == binding && Actor == actor &&
            ReferenceEquals(_owners, owners) && PureCurrent;

        internal HomeOwnershipOriginalSourceCallbacks Sources() => new(_scope, _retain);
        internal bool PureCurrent => _owner.Live && _owner._producer.IsIssuedOriginalScope(_owners, SpaceId);
        internal bool Matches(SpaceDeletionOriginalIntent intent) =>
            intent.Binding == Binding && intent.Actor == Actor && intent.Space.Id == SpaceId &&
            _owner._producer.MatchesOriginalScope(intent, _owners) && PureCurrent;

        internal async Task<bool> IsCurrentAsync(HomeOwnershipOriginalSourceCallbacks source, CancellationToken token) =>
            PureCurrent &&
            await source.ReadAsync(() => _owner._home.Profiles.GetCurrentWithinOriginalSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false) == Actor &&
            // These receipt rechecks use actual Home state only, never reread
            // the owning SQLite store while its transaction may be held.
            await source.ReadAsync(() => _owner._home.Ownership.IsCurrentWithinOriginalSourceAsync(SpacesReceipt,
                Actor, source.Run, source.Retain, token).AsTask()).ConfigureAwait(false) &&
            await source.ReadAsync(() => _owner._home.Ownership.IsCurrentWithinOriginalSourceAsync(ConversationReceipt,
                Actor, source.Run, source.Retain, token).AsTask()).ConfigureAwait(false) &&
            PureCurrent;

        public async ValueTask<bool> CheckAsync(SpaceDeletionConversationAdmissionContext context, CancellationToken token)
        {
            var source = Sources();
            if (context.SpaceId != SpaceId || context.StoreIdentity != Binding.ConversationStore ||
                !await IsCurrentAsync(source, token).ConfigureAwait(false)) return false;
            if (context.Operation is null)
                return context.Changes.Count == 0 && context.PreviousReceipt is null && context.OriginalClaim is null &&
                    await source.ReadAsync(() => _owner._producer.RevalidateScopeAsync(Binding, SpaceId, _owners, token)).ConfigureAwait(false);

            Claim? claim;
            lock (_gate) claim = _claim;
            if (claim is null || !ReferenceEquals(claim, context.OriginalClaim) || !IsIssuedOriginalWriteClaim(claim, claim.Intent) ||
                context.Operation.OperationId != claim.Intent.OperationId || context.Operation.Authority != Binding ||
                context.Operation.SpaceId != SpaceId ||
                !MatchesChanges(claim.Intent, context)) return false;
            var stage = context.Operation.Stage == SpaceDeletionStage.Complete
                ? SpaceDeletionCommitStage.VerifyCompletedDetach : SpaceDeletionCommitStage.DetachConversations;
            return await source.ReadAsync(() => _owner._producer.RevalidateStageAsync(claim.Intent, stage,
                context.Operation, null, token)).ConfigureAwait(false) && claim.PureClaimCurrent;
        }

        private static bool MatchesChanges(SpaceDeletionOriginalIntent intent, SpaceDeletionConversationAdmissionContext context)
        {
            if (context.PreviousReceipt is { } receipt)
                return context.Changes.Count == 0 && receipt.OperationId == intent.OperationId &&
                    receipt.SpaceId == intent.Space.Id && receipt.RegistryStoreIdentity == intent.Binding.RegistryStore &&
                    receipt.StoreIdentity == intent.Binding.ConversationStore && receipt.ProfileId == intent.Actor.ProfileId &&
                    receipt.ArchivedRevision == context.Operation!.ArchivedRevision &&
                    receipt.RequestedAt == context.Operation.RequestedAt;
            return context.Changes.Count == intent.Membership.Rows.Count &&
                context.Changes.All(change => change.Expected is { } before && before.SpaceId == intent.Space.Id &&
                    change.Proposed.SpaceId is null && change.Proposed.UpdatedAt >= before.UpdatedAt &&
                    change.Proposed == (before with { SpaceId = null, UpdatedAt = change.Proposed.UpdatedAt })) &&
                context.Changes.Select(change => change.Expected!).OrderBy(row => row.Id)
                    .SequenceEqual(intent.Membership.Rows.OrderBy(row => row.Id));
        }

        public async Task<ISpaceDeletionWriteClaim?> AcquireOriginalWriteAsync(SpaceDeletionOriginalIntent intent,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(intent);
            if (!Matches(intent)) return null;
            Claim actual;
            lock (_owner._gate) lock (_gate)
            {
                if (_owner._retiring || _claim is not null || _owner._claims.Count >= 128) return null;
                actual = new Claim(_owner, this, intent);
                _claim = actual;
                _owner._claims.Add(actual); // Actual custody before any review request or callback.
            }
            try
            {
                if (await actual.AcquireAsync(token).ConfigureAwait(false)) return actual;
                await actual.DisposeAsync().ConfigureAwait(false);
                return null;
            }
            catch (Exception primary)
            {
                // Preserve both original acquisition and independent cleanup
                // faults. The actual source remains retained on unresolved cleanup.
                try { await actual.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanup) { throw new AggregateException("Original Space review acquisition and cleanup failed.", primary, cleanup); }
                throw;
            }
        }

        public bool IsIssuedOriginalWriteClaim(ISpaceDeletionWriteClaim claim, SpaceDeletionOriginalIntent intent)
        {
            lock (_gate)
                if (claim is not Claim actual || !ReferenceEquals(actual, _claim) || !ReferenceEquals(actual.Intent, intent))
                    return false;
            return Matches(intent) && ((Claim)claim).PureClaimCurrent;
        }

        internal void Retain(Task task) => _scope(() => _retain(task));
    }

    private sealed class Claim : ISpaceDeletionWriteClaim
    {
        private readonly HomeSpaceDeletionWriteSource _owner;
        private readonly AdmissionSession _session;
        private readonly object _gate = new();
        private readonly JsonElement _arguments;
        private readonly List<OwnedFence> _fences = [];
        private readonly HashSet<SpaceDeletionCommitStage> _reservedStages = [];
        private HomeResourcePreparedReview? _review;
        private HomeResourceExecutionCapability? _capability;
        private HomeClaimedResourceAttestation? _attestation;
        private Task<bool>? _acquisition;
        private Task? _settlement;
        private bool _unresolvedCapture;
        private bool _withdrawn;
        public SpaceDeletionOriginalIntent Intent { get; }
        internal string Action { get; }
        internal ResourceScope Resource { get; }

        internal Claim(HomeSpaceDeletionWriteSource owner, AdmissionSession session, SpaceDeletionOriginalIntent intent)
        {
            _owner = owner; _session = session; Intent = intent;
            Action = intent.Recovery is null ? DeleteAction : RecoverAction;
            // Do not place saved conversation text, names or draft content into
            // the permission log. The exact reviewed full row set is bound by hash.
            var rowHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                intent.Membership.Rows.OrderBy(row => row.Id).ToArray())));
            _arguments = JsonSerializer.SerializeToElement(new
            {
                intent.OperationId,
                SpaceId = intent.Space.Id,
                intent.Binding,
                SpaceRevision = intent.Space.Revision,
                intent.Space.ActiveConfigurationRevision,
                intent.Space.DraftConfigurationRevision,
                intent.Recovery,
                AffectedConversationIds = intent.Membership.Rows.Select(row => row.Id).Order().ToArray(),
                RowFingerprint = rowHash
            });
            var bytes = Encoding.UTF8.GetBytes(_arguments.GetRawText());
            if (bytes.Length > 256 * 1024) throw new InvalidDataException("The exact Space deletion review exceeds its explicit bound.");
            Resource = new(ScopeKind, ScopeId(intent), Convert.ToHexString(SHA256.HashData(bytes)), ResourceAccess.Write);
        }

        internal bool ReviewEligible
        {
            get { lock (_gate) return _settlement is null && _attestation is null; }
        }

        internal bool PureClaimCurrent
        {
            get
            {
                lock (_gate)
                    if (_settlement is not null || _acquisition?.IsCompletedSuccessfully != true ||
                        !_acquisition.Result || _capability?.IsUncompletedClaim(_owner._home.Broker) != true ||
                        _attestation is null) return false;
                return _owner.IsRetained(this) && _session.Matches(Intent);
            }
        }

        internal async Task<bool> RevalidateReviewAsync(HomeOwnershipOriginalSourceCallbacks source, CancellationToken token) =>
            ReviewEligible && _owner.IsRetained(this) && _session.Matches(Intent) &&
            await _session.IsCurrentAsync(source, token).ConfigureAwait(false) &&
            await source.ReadAsync(() => _owner._producer.RevalidateReviewAsync(Intent, token)).ConfigureAwait(false) &&
            ReviewEligible && _session.Matches(Intent);

        internal Task<bool> AcquireAsync(CancellationToken token)
        {
            Task<bool> actual;
            var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_acquisition is not null) return _acquisition;
                actual = _acquisition = AcquireCoreAsync(start.Task, token);
            }
            try { _session.Retain(actual); start.SetResult(true); }
            catch { start.SetResult(false); throw; }
            return actual;
        }

        private async Task<bool> AcquireCoreAsync(Task<bool> start, CancellationToken caller)
        {
            if (!await start.ConfigureAwait(false)) return false;
            using var owningSource = CloudflareOriginalExecutionGuard.EnterOriginal(_owner);
            using var active = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _owner._lifetime.Token);
            var token = linked.Token;
            var source = _session.Sources();
            if (!await RevalidateReviewAsync(source, token).ConfigureAwait(false)) return false;
            _review = source.Invoke(() => _owner._home.Broker.PrepareReviewForActor(Intent.Actor, TargetApp, Action,
                [Resource], _arguments, Intent.Recovery is null
                    ? $"Archive “{Intent.Space.Name}” and detach {Intent.Membership.Rows.Count} saved conversations while keeping their contents. Complete only the acknowledged deletion."
                    : $"Recover the exact deletion of “{Intent.Space.Name}”, preserving saved conversations and verifying any original durable detach receipt without repeating a completed effect.",
                null, "space-deletion:" + Intent.OperationId.ToString("N")));
            var observed = await source.ReadAsync(() => _owner._home.Broker.AuthorizePreparedReviewWithinOriginalSourceAsync(
                _review, source.Run, source.Retain, token, originalPermissionSources: true)).ConfigureAwait(false);
            while (observed.State == HomePreparedReviewState.RequestObserved &&
                observed.Request?.RequestId == _review.RequestId &&
                observed.Request.State == HomePermissionRequestState.PendingApproval)
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                if (!_session.Matches(Intent)) return false;
                observed = await source.ReadAsync(() => _owner._home.Broker.ObservePreparedReviewWithinOriginalSourceAsync(
                    _review, source.Run, source.Retain, token, originalPermissionSources: true)).ConfigureAwait(false);
            }
            if (observed.State != HomePreparedReviewState.RequestObserved ||
                observed.Request?.RequestId != _review.RequestId ||
                observed.Request.State != HomePermissionRequestState.Approved ||
                !await RevalidateReviewAsync(source, token).ConfigureAwait(false))
                return false;

            Task<HomeResourceExecutionCapability?>? original = null;
            try
            {
                _capability = await source.ReadAsync(() => original = _owner._home.Broker.BeginExecutionCapabilityWithinOriginalSourceAsync(
                    _review.RequestId, _arguments, source.Run, source.Retain, source.Run, token,
                    originalPermissionSources: true)).ConfigureAwait(false);
            }
            finally
            {
                // Capture an actually issued capability even if a later
                // original callback/retention failure prevented publication.
                if (original is not null && original.IsCompletedSuccessfully) _capability = original.Result;
            }
            if (_capability is null) return false;
            var claimed = await source.ReadAsync(() => _owner._home.Broker.ClaimExecutionWithinOriginalSourceAsync(
                _capability, TargetApp, Action, [Resource], _arguments, source.Run, source.Retain, source.Run,
                token, originalPermissionSources: true)).ConfigureAwait(false);
            if (claimed.Disposition != HomeResourceClaimDisposition.Claimed || claimed.Actor != Intent.Actor) return false;
            _attestation = source.Invoke(() => _owner._home.Broker.CaptureClaimedAttestation(_capability));
            return _attestation is not null && _attestation.Actor == Intent.Actor &&
                _attestation.Policy.RequiresPerActionApproval && _session.Matches(Intent);
        }

        public async Task<ISpaceDeletionCommitFence?> CaptureFenceAsync(SpaceDeletionCommitStage stage,
            SpaceDeletionOperation? operation, SpaceConversationDetachReceipt? receipt, CancellationToken token)
        {
            if (stage == SpaceDeletionCommitStage.VerifyCompletedDetach || !PureClaimCurrent) return null;
            OwnedFence[] preceding;
            lock (_gate)
            {
                if (_settlement is not null || _unresolvedCapture || _reservedStages.Contains(stage)) return null;
                preceding = _fences.ToArray();
            }
            // Check independent actual fence release outside the claim gate.
            // A fence's pure guard itself checks the original claim.
            if (preceding.Any(value => !value.Closed)) return null;
            lock (_gate)
            {
                if (_settlement is not null || _unresolvedCapture || _fences.Count != preceding.Length ||
                    !_reservedStages.Add(stage)) return null;
                _unresolvedCapture = true; // Clear only after actual capture terminally settles.
            }
            using var owningSource = CloudflareOriginalExecutionGuard.EnterOriginal(_owner);
            using var active = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            var source = _session.Sources();
            HomeClaimedResourceCommitFence? actual = null;
            OwnedFence? ownedResult = null;
            Task<HomeClaimedResourceCommitFence?>? raw = null;
            Exception? failure = null;
            try
            {
                if (!await _session.IsCurrentAsync(source, token).ConfigureAwait(false) ||
                    !await source.ReadAsync(() => _owner._producer.RevalidateStageAsync(Intent, stage, operation, receipt, token)).ConfigureAwait(false))
                {
                    lock (_gate) _unresolvedCapture = false;
                    return null;
                }
                actual = await source.ReadAsync(() => raw = HomeClaimedResourceCommitFence.CaptureSpaceDeletionWithinOriginalSourceAsync(
                    _owner._home.Broker, _owner._home.StateStore, _owner._home.Profiles, _owner._home.Ownership,
                    _owner._producer, Intent, _capability!, Action, Resource, _arguments,
                    _session.SpacesReceipt, _session.ConversationReceipt, () => PureClaimCurrent,
                    source.Run, source.Retain, token).AsTask()).ConfigureAwait(false);
            }
            catch (Exception cause) { failure = cause; }
            finally
            {
                if (raw?.IsCompletedSuccessfully == true) actual = raw.Result;
                if (actual is not null)
                {
                    ownedResult = new OwnedFence(this, actual, stage);
                    lock (_gate) { _fences.Add(ownedResult); _unresolvedCapture = false; }
                }
                else if (raw?.IsCompletedSuccessfully == true) lock (_gate) _unresolvedCapture = false;
            }
            if (failure is not null)
            {
                // This actual fence has not crossed the owner transaction
                // boundary. Close a late acquired result before publishing the
                // failure; unknown actual capture remains retained separately.
                if (ownedResult is not null)
                    try { await ownedResult.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception cleanup) { throw new AggregateException("Actual Space deletion fence acquisition and release failed.", failure, cleanup); }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
            return ownedResult;
        }

        public Task SettleAsync(SpaceDeletionWorkflowResult? actualOutcome, CancellationToken token)
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
            Task actual;
            TaskCompletionSource? start = null;
            lock (_gate)
            {
                if (_settlement is null)
                {
                    start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _settlement = SettleCoreAsync(start.Task, actualOutcome);
                }
                actual = _settlement;
            }
            try { if (start is not null) _session.Retain(actual); }
            finally { start?.SetResult(); }
            return actual;
        }

        public ValueTask DisposeAsync() => new(SettleAsync(null, CancellationToken.None));

        private async Task SettleCoreAsync(Task start, SpaceDeletionWorkflowResult? outcome)
        {
            await start.ConfigureAwait(false);
            using var owningSource = CloudflareOriginalExecutionGuard.EnterOriginal(_owner);
            using var active = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            var failures = new List<Exception>();
            if (_acquisition is not null)
                try { await _acquisition.ConfigureAwait(false); }
                catch (Exception cause) { failures.Add(_acquisition.Exception ?? cause); }
            OwnedFence[] entries;
            bool captureUnresolved;
            lock (_gate) { entries = _fences.ToArray(); captureUnresolved = _unresolvedCapture; }
            // Never forcibly close a Home entry while an actual product commit
            // may be running. The owning workflow joins and releases each
            // actual stage first. Unknown capture/close blocks terminal audit.
            if (captureUnresolved || entries.Any(entry => !entry.Closed))
                throw new InvalidOperationException("The actual Space deletion held-entry capture/release is unresolved; no terminal audit was attempted.");
            var source = _session.Sources();
            bool success = false;
            if (outcome is { Status: SpaceDeletionWorkflowStatus.Complete, Operation: { } completed, Receipt: { } receipt })
            {
                try
                {
                    success = await source.ReadAsync(() => _owner._producer.RevalidateStageAsync(Intent,
                        SpaceDeletionCommitStage.ClearSelection, completed, receipt, CancellationToken.None)).ConfigureAwait(false);
                }
                catch (Exception cause) { failures.Add(cause); }
            }
            if (_capability is { } capability)
            {
                try
                {
                    var audit = capability.IsUncompletedClaim(_owner._home.Broker)
                        ? await source.ReadAsync(() => _owner._home.Broker.CompleteSetupExecutionWithinOriginalSourceAsync(capability,
                            new(success && failures.Count == 0 ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Failed,
                                success && failures.Count == 0 ? "HOME_SPACE_DELETION_ACKNOWLEDGED" : "HOME_SPACE_DELETION_REQUIRES_RECOVERY",
                                success && failures.Count == 0
                                    ? "The original guarded registry completion and durable SQLite detach receipt are acknowledged."
                                    : "The original deletion outcome was not fully acknowledged. Preserve its operation and any durable receipt for recovery.", []),
                            source.Run, source.Retain, CancellationToken.None)).ConfigureAwait(false)
                        : await source.ReadAsync(() => _owner._home.Broker.AbortUnclaimedSetupExecutionWithinOriginalSourceAsync(
                            capability, source.Run, source.Retain, CancellationToken.None)).ConfigureAwait(false);
                    if (!audit.Succeeded) failures.Add(new InvalidOperationException("The original Space deletion Home audit is unresolved: " + audit.Code));
                }
                catch (Exception cause) { failures.Add(cause); }
            }
            if (_review is { } review)
            {
                try
                {
                    if (_capability is null)
                    {
                        var observed = await source.ReadAsync(() => _owner._home.Broker.ObservePreparedReviewWithinOriginalSourceAsync(
                            review, source.Run, source.Retain, CancellationToken.None, originalPermissionSources: true)).ConfigureAwait(false);
                        if (observed.State == HomePreparedReviewState.RequestObserved &&
                            observed.Request?.RequestId == review.RequestId &&
                            observed.Request.State == HomePermissionRequestState.PendingApproval)
                            _withdrawn = await source.ReadAsync(() => _owner._home.Broker.WithdrawOriginalSpaceDeletionReviewWithinSourceAsync(
                                review, source.Run, source.Retain, CancellationToken.None)).ConfigureAwait(false);
                        // Known admission denial or already terminal approval
                        // denial needs retirement, not withdrawal of a missing
                        // or non-pending request. An approved/unconfirmed race
                        // is deliberately retained if terminal retirement refuses.
                    }
                    if (!_withdrawn && !await source.ReadAsync(() => _owner._home.Broker.RetireSetupPreparedReviewWithinOriginalSourceAsync(
                        review, source.Run, source.Retain, CancellationToken.None)).ConfigureAwait(false))
                        failures.Add(new InvalidOperationException("The actual Space deletion review is not confirmed terminal; retain it without executing."));
                }
                catch (Exception cause) { failures.Add(cause); }
            }
            if (failures.Count != 0) throw new AggregateException("Original Space deletion review/audit cleanup remains unresolved.", failures);
            lock (_owner._gate) _owner._claims.Remove(this);
        }

        private sealed class OwnedFence(Claim claim, HomeClaimedResourceCommitFence original,
            SpaceDeletionCommitStage stage) : ISpaceDeletionCommitFence
        {
            private readonly object _gate = new();
            private Task? _close;
            private bool _validated;
            internal HomeClaimedResourceCommitFence Original => original;
            public SpaceDeletionCommitStage Stage => stage;
            internal bool Closed { get { lock (_gate) return _close?.IsCompletedSuccessfully == true; } }

            public async ValueTask<bool> ValidateAsync(CancellationToken token)
            {
                lock (_gate) if (_close is not null) return false;
                if (!claim.PureClaimCurrent) return false;
                var source = claim._session.Sources();
                bool allowed = await source.ReadAsync(() => original.ValidateWithinOriginalSourceAsync(
                    source.Run, source.Retain, token).AsTask()).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_close is not null) return false;
                    _validated = allowed && claim.PureClaimCurrent;
                    return _validated;
                }
            }

            public void DemandCurrent()
            {
                lock (_gate)
                    if (!_validated || _close is not null || !claim.PureClaimCurrent)
                        throw new UnauthorizedAccessException("The original Space deletion held entry was not validated or has retired.");
                original.DemandHeldSpaceDeletionEntry(); // Pure retained entry, no Home/store I/O.
            }

            public ValueTask DisposeAsync()
            {
                lock (_gate)
                {
                    if (_close is not null) return new(_close);
                    _validated = false;
                    var source = claim._session.Sources();
                    _close = original.DisposeWithinOriginalSourceAsync(source.Run, source.Retain).AsTask();
                    return new(_close);
                }
            }
        }
    }
}

public sealed class HomeSpaceDeletionActionPolicySource : IHomeActionPolicySource
{
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == HomeSpaceDeletionWriteSource.TargetApp && HomeSpaceDeletionWriteSource.IsSupportedAction(actionId)
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.Elevated, false, false,
                RequiresPerActionApproval: true) : null;
}

/// <summary>Trusted deferred source slot only. An uncomposed retained-owner
/// producer denies; neither the resource policy nor a missing source can grant.</summary>
public sealed class HomeSpaceDeletionResourceResolver(Func<HomeSpaceDeletionWriteSource?> actual)
    : IOriginalScopedCanonicalResourceAccessResolver
{
    public string ResourceKind => HomeSpaceDeletionWriteSource.ScopeKind;
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken cancellationToken) =>
        actual() is { } owner ? owner.EvaluateAsync(actor, actionId, scope, cancellationToken) :
            ValueTask.FromResult(new ResourceAccessDecision(false, "HOME_SPACE_DELETION_OWNER_UNAVAILABLE",
                actor.ActorId, scope.Revision, actor.OrganisationId));
    public Task<ResourceAccessDecision> EvaluateWithinOriginalSourceAsync(AuthenticatedResourceActor actor,
        string action, ResourceScope resource, Action<Action> scope, Action<Task> retain, CancellationToken token) =>
        actual() is { } owner ? owner.EvaluateWithinOriginalSourceAsync(actor, action, resource, scope, retain, token) :
            Task.FromResult(new ResourceAccessDecision(false, "HOME_SPACE_DELETION_OWNER_UNAVAILABLE",
                actor.ActorId, resource.Revision, actor.OrganisationId));
}
