using System.Globalization;
using Haven.Application;
using Haven.Application.Games;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection
{
    private GamesHudWriteScopeResolver? _hudWriteScopeResolver;

    // Dedicated lifetime: unlike the public observation DTO, this owner-issued lease
    // drains its genuine native Files sources after a Games review or Play check.
    public sealed class OriginalGamesHudSelectionLease : IAsyncDisposable
    {
        private readonly Lazy<Task> _close;
        internal OriginalGamesHudSelectionLease(IDeveloperProjectOriginalReadSelection selection, Func<Task> close)
        {
            OriginalSelection = selection;
            _close = new(close);
        }
        public IDeveloperProjectOriginalReadSelection OriginalSelection { get; }
        public ValueTask DisposeAsync() => new(_close.Value);
    }

    public async Task<OriginalGamesHudSelectionLease> OpenOriginalGamesHudSelectionAsync(Guid storeId,
        HavenOS.Apps.Dev.DeveloperResolvedProject project, CancellationToken token)
    {
        var selected = Require(await SelectOriginalRegisteredProjectAsync(storeId, project, token).ConfigureAwait(false));
        return new(selected, () => CloseOriginalGamesHudSelectionAsync(selected));
    }

    private async Task CloseOriginalGamesHudSelectionAsync(Selection selected)
    {
        DemandExternalOriginalCaptureJoin();
        (IDeveloperProjectOriginalSourceCapture Capture, RegisteredWitness? Registered)[] held;
        lock (_gate)
        {
            if (!_selections.Remove(selected))
                throw new UnauthorizedAccessException("The original Games Files selection could not be drained.");
            held = _captures.Where(entry => ReferenceEquals(entry.Value, selected))
                .Select(entry => (entry.Key, _registeredCaptures.GetValueOrDefault(entry.Key))).ToArray();
            foreach (var (capture, _) in held)
            {
                _registeredCaptures.Remove(capture);
                _captures.Remove(capture);
            }
        }

        // Desktop's native review and Home READ admissions are nested within this
        // lease and have already closed. Always release retained witness and raw
        // kernel sources, preserving both failures if either fails to close.
        var errors = new List<Exception>();
        foreach (var (capture, registered) in held)
        {
            if (registered is not null)
                try { await CloseRegisteredDirectoryAsync(registered, null).ConfigureAwait(false); }
                catch (Exception error) { errors.Add(error); }
            try { await _physical.CloseOriginalCaptureAsync(capture).ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        }
        try { await selected.Root.DisposeAsync().ConfigureAwait(false); }
        catch (Exception error) { errors.Add(error); }

        if (errors.Count != 0)
            throw new AggregateException("Games could not release its original Files sources.", errors);
    }

    /// <summary>Join a terminal Home observation to the SAME genuine configured
    /// Files registration and native directory. This reads no project bytes
    /// and issues no separate read, edit or engine permission.</summary>
    public Task DemandOriginalCompletedGamesHudProjectAsync(IDeveloperProjectOriginalReadSelection value,
        AuthenticatedResourceActor actor, HomeCompletedGamesHudReview completed, string root, CancellationToken token)
        => Start(async sources =>
        {
            ArgumentNullException.ThrowIfNull(completed);
            var selection = Require(value);
            var intent = completed.Checkpoint.Intent;
            if (completed.Checkpoint.OriginalActor.ActorId != actor.ActorId
                || completed.Checkpoint.OriginalActor.ProfileId != actor.ProfileId
                || selection.Registered is not { } registered || !HasOriginalRegisteredReadTrustIdentity(selection, registered)
                || selection.Workspace.Configuration.StoreId != intent.FilesStoreId || registered.ProjectId != intent.ProjectId
                || registered.ProjectRevision.ToString(CultureInfo.InvariantCulture) != intent.RegisteredProjectRevision
                || !string.Equals(selection.Scope.Revision, intent.PhysicalRootBindingSha256, StringComparison.OrdinalIgnoreCase)
                || root != registered.RegisteredProjectRoot || root != selection.Root.OriginalProjectRoot)
                throw new UnauthorizedAccessException("The saved HUD setup belongs to a different registered game or native project folder.");
            await RevalidateBody(selection, actor, sources, token).ConfigureAwait(false);
            return true;
        });


    /// <summary>Creates the sole exact Games HUD review resolver for this registered
    /// Files source. Composition is explicit; this does not register an app action,
    /// make a read into a write, claim Home approval, or publish a project file.</summary>
    public GamesHudWriteScopeResolver GetOriginalGamesHudWriteScopeResolver()
    {
        lock (_gate)
        {
            if (_retiring) throw new ObjectDisposedException(nameof(FilesDeveloperOriginalSourceSelection));
            return _hudWriteScopeResolver ??= new GamesHudWriteScopeResolver(this);
        }
    }

    public sealed class GamesHudWriteScopeResolver : IOriginalCanonicalWriteResolver
    {
        private readonly FilesDeveloperOriginalSourceSelection _owner;
        private sealed class Review(GamesHudWriteScopeResolver issuer, Selection selection,
            IDeveloperProjectOriginalExistingSourceCapture capture, HomeGamesHudAttachmentIntent intent, ResourceScope scope,
            IDeveloperProjectOriginalGamesHudPrelude prelude)
            : IHomeOriginalGamesHudReview, IAsyncDisposable
        {
            internal GamesHudWriteScopeResolver Issuer { get; } = issuer;
            internal Selection Source { get; } = selection;
            internal IDeveloperProjectOriginalExistingSourceCapture Capture { get; } = capture;
            internal HomeGamesHudAttachmentIntent Intent { get; } = intent;
            internal IDeveloperProjectOriginalGamesHudPrelude Prelude { get; } = prelude;
            private int _retired;
            private int _stale;
            internal bool Retired => Volatile.Read(ref _retired) != 0;
            internal bool Stale => Volatile.Read(ref _stale) != 0;
            internal void InvalidateBeforeClaim() => Interlocked.Exchange(ref _stale, 1);
            public ResourceScope OriginalScope { get; } = scope;
            public IHomeGamesHudNativeEffectOwner NativeEffectOwner => Prelude as IHomeGamesHudNativeEffectOwner
                ?? throw new NotSupportedException("The original Files source has no native HUD publication owner.");
            public Task<GamesHudRecoveryProgress> InspectOriginalProgressAsync(
                GamesHudRecoveryJournalCursor cursor, CancellationToken token) => Issuer.InspectOwnerAsync(this, cursor, token);
            public ValueTask DisposeAsync()
            {
                Interlocked.Exchange(ref _retired, 1);
                return Prelude.DisposeAsync();
            }
        }
        internal GamesHudWriteScopeResolver(FilesDeveloperOriginalSourceSelection owner) => _owner = owner;
        public string ResourceKind => HomeGamesHudAttachmentIntent.RequiredResourceKind;

        public Task<IOriginalCanonicalWriteContext> ObserveExactReviewAsync(IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalExistingSourceCapture capture, HomeGamesHudAttachmentIntent intent,
            CancellationToken token) => _owner.Start<IOriginalCanonicalWriteContext>(async sources =>
        {
            var original = _owner.Require(selection);
            DemandBoundFootprint(original, capture, intent);
            IDeveloperProjectOriginalGamesHudPrelude? prelude = null;
            try
            {
                await _owner.RevalidateBody(original, original.Workspace.Actor, sources, token).ConfigureAwait(false);
                await _owner.RevalidateRegisteredCaptureAsync(original, capture, sources, token).ConfigureAwait(false);
                var held = await sources.ObserveProduct(
                    () => _owner._physical.HoldOriginalGamesHudPreludeAsync(capture, token),
                    actual => prelude = actual).ConfigureAwait(false);
                await RevalidateAsync(original, capture, intent, held, sources, token).ConfigureAwait(false);
                return new Review(this, original, capture, intent, intent.DescribeHomeScope(), held);
            }
            catch (Exception error)
            {
                if (prelude is not null)
                {
                    var held = prelude;
                    try { await sources.ObserveVoid(() => held.DisposeAsync().AsTask()).ConfigureAwait(false); }
                    catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
                }
                throw;
            }
        });

        // Diagnostic readback through the exact owner lease, not a substitute
        // for Home's authenticated journal or a new publication/recovery grant.
        // Unlike the initial write review, this permits observing an already
        // changed, still-retained original footprint, not a different workspace.
        private Task<GamesHudRecoveryProgress> InspectOwnerAsync(Review review, GamesHudRecoveryJournalCursor cursor,
            CancellationToken token) => _owner.Start(async sources =>
        {
            if (review.Retired || !ReferenceEquals(review.Issuer, this)
                || !_owner.IsIssuedOriginal(review.Source) || !_owner.IsIssuedOriginal(review.Capture))
                return GamesHudRecoveryProgress.Hold;
            var actor = review.Source.Workspace.Actor;
            await _owner.RevalidateBody(review.Source, actor, sources, token).ConfigureAwait(false);
            var observed = sources.Invoke(() => review.NativeEffectOwner.InspectOwnedPublicationProgress(review.Intent.Effects, cursor));
            await _owner.RevalidateBody(review.Source, actor, sources, token).ConfigureAwait(false);
            return observed == sources.Invoke(() => review.NativeEffectOwner.InspectOwnedPublicationProgress(review.Intent.Effects, cursor))
                ? observed : GamesHudRecoveryProgress.Hold;
        });

        public Task<GamesHudRecoveryProgress> InspectExactOwnedProgressAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, HomeGamesHudAttachmentCheckpoint checkpoint, CancellationToken token)
            => _owner.Start(async sources =>
            {
                if (context is not Review review || checkpoint is null || review.Retired
                    || !ReferenceEquals(review.Issuer, this) || checkpoint.OriginalActor != actor
                    || review.Source.Workspace.Actor != actor || checkpoint.Intent is null
                    || checkpoint.Intent.DescribeHomeScope() != review.OriginalScope
                    || checkpoint.IntentSha256 != review.OriginalScope.Revision
                    || !_owner.IsIssuedOriginal(review.Source) || !_owner.IsIssuedOriginal(review.Capture))
                    return GamesHudRecoveryProgress.Hold;
                await _owner.RevalidateBody(review.Source, actor, sources, token).ConfigureAwait(false);
                var result = sources.Invoke(() => review.Prelude.InspectOwnedProgress(review.Intent.Effects, checkpoint.Cursor));
                await _owner.RevalidateBody(review.Source, actor, sources, token).ConfigureAwait(false);
                var latest = sources.Invoke(() => review.Prelude.InspectOwnedProgress(review.Intent.Effects, checkpoint.Cursor));
                return result == latest ? result : GamesHudRecoveryProgress.Hold;
            });

        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
            ResourceScope scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Decision(false, actor, scope)); // never ambient WRITE

        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope)
        {
            if (context is not Review review || review.Retired || review.Stale || !ReferenceEquals(review.Issuer, this)
                || actionId != HomeGamesHudAttachmentIntent.HomeAction || scope != review.OriginalScope
                || actor != review.Source.Workspace.Actor || review.Intent.ExpiresAtUtc <= DateTimeOffset.UtcNow
                || !_owner.IsIssuedOriginal(review.Source) || !_owner.IsIssuedOriginal(review.Capture))
                return false;
            lock (_owner._gate)
                return _owner._captures.TryGetValue(review.Capture, out var actual) && ReferenceEquals(actual, review.Source);
        }

        public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken token)
        {
            if (!IsIssuedOriginalWrite(context, actor, actionId, scope) || context is not Review review)
                return Decision(false, actor, scope);
            try
            {
                var current = await _owner.Start(async sources =>
                {
                    // A definite no-effect conflict is a normal review refusal, not a
                    // faulted custody driver. Keep unknown failures joined and fail-closed.
                    if (await VerifyPreludeAsync(review.Source, review.Capture, review.Intent, review.Prelude,
                            sources, token, refuseChanged: true).ConfigureAwait(false))
                        return true;
                    review.InvalidateBeforeClaim();
                    return false;
                }).ConfigureAwait(false);
                return Decision(current && IsIssuedOriginalWrite(context, actor, actionId, scope), actor, scope);
            }
            catch (Exception error) when (IsExpectedRefusal(error))
            { return Decision(false, actor, scope); }

            static bool IsExpectedRefusal(Exception cause) =>
                cause is UnauthorizedAccessException or IOException or InvalidDataException or NotSupportedException
                || cause is AggregateException collection && collection.InnerExceptions.Count != 0
                    && collection.InnerExceptions.All(IsExpectedRefusal);
        }

        private async Task RevalidateAsync(Selection original, IDeveloperProjectOriginalExistingSourceCapture capture,
            HomeGamesHudAttachmentIntent intent, IDeveloperProjectOriginalGamesHudPrelude prelude,
            FilesOriginalReadSourceScope sources, CancellationToken token)
        {
            _ = await VerifyPreludeAsync(original, capture, intent, prelude, sources, token, refuseChanged: false)
                .ConfigureAwait(false);
        }

        private async Task<bool> VerifyPreludeAsync(Selection original, IDeveloperProjectOriginalExistingSourceCapture capture,
            HomeGamesHudAttachmentIntent intent, IDeveloperProjectOriginalGamesHudPrelude prelude,
            FilesOriginalReadSourceScope sources, CancellationToken token, bool refuseChanged)
        {
            DemandBoundFootprint(original, capture, intent);
            await _owner.RevalidateBody(original, original.Workspace.Actor, sources, token).ConfigureAwait(false);
            await _owner.RevalidateRegisteredCaptureAsync(original, capture, sources, token).ConfigureAwait(false);

            bool ObservePrelude() => sources.Invoke(() =>
            {
                if (refuseChanged) return prelude.IsOriginalPreludeCurrentForReview();
                prelude.DemandCurrentPrelude();
                return true;
            });

            if (!ObservePrelude()) return false;
            await _owner.RevalidateBody(original, original.Workspace.Actor, sources, token).ConfigureAwait(false);
            DemandBoundFootprint(original, capture, intent);
            return ObservePrelude();
        }

        private void DemandBoundFootprint(Selection original, IDeveloperProjectOriginalExistingSourceCapture capture,
            HomeGamesHudAttachmentIntent intent)
        {
            ArgumentNullException.ThrowIfNull(intent);
            lock (_owner._gate)
                if (!_owner._captures.TryGetValue(capture, out var actual) || !ReferenceEquals(actual, original))
                    throw new UnauthorizedAccessException("The SAME registered Files source and private capture are required.");
            if (!_owner.IsIssuedOriginal(original) || !_owner.IsIssuedOriginal(capture)
                || original.Registered is not { } registered
                || !_owner.HasOriginalRegisteredReadTrustIdentity(original, registered)
                || capture.OriginalExistingProjectRoot != registered.RegisteredProjectRoot
                || intent.OperationId == Guid.Empty || intent.FilesStoreId != original.Workspace.Configuration.StoreId
                || intent.ProjectId != registered.ProjectId
                || intent.RegisteredProjectRevision != registered.ProjectRevision.ToString(CultureInfo.InvariantCulture)
                || !string.Equals(intent.PhysicalRootBindingSha256, original.Scope.Revision, StringComparison.OrdinalIgnoreCase)
                || intent.ExpiresAtUtc <= DateTimeOffset.UtcNow || intent.Effects.IsDefault || intent.Effects.Length != 4
                || intent.Effects.Any(effect => effect is null))
                throw new UnauthorizedAccessException("The original registered Games project, native root, registration revision or request changed.");

            var observed = intent.Effects.Select(effect =>
            {
                var files = capture.OriginalFiles.Where(file => file.RelativePath == effect.Path).Take(2).ToArray();
                if (files.Length == 1)
                    return new GamesHudRecoveryObservedFile(effect.Path, GamesHudRecoveryObservedKind.Regular, files[0].ContentSha256);
                if (files.Length > 1 || capture.OriginalFolderPaths.Contains(effect.Path, StringComparer.Ordinal))
                    return new GamesHudRecoveryObservedFile(effect.Path, GamesHudRecoveryObservedKind.Unavailable, null);
                return new GamesHudRecoveryObservedFile(effect.Path, GamesHudRecoveryObservedKind.Absent, null);
            }).ToArray();
            // Snapshot absence only filters obviously wrong scopes. The subsequent live native
            // held-descriptor observation is required before this resolver grants even review access.
            if (GamesHudAttachmentRecoveryShape.Inspect(intent.Effects, new(0, false), observed)
                    != GamesHudRecoveryProgress.MatchesRecordedPrefix
                || !capture.OriginalFolderPaths.Contains("Hud", StringComparer.Ordinal)
                || capture.OriginalFiles.Count(file => file.RelativePath == intent.HudAsset
                    && file.ContentSha256 == intent.HudSha256) != 1)
                throw new UnauthorizedAccessException("The actual saved HUD/scene/project bytes no longer match the reviewed footprint.");
        }

        private static ResourceAccessDecision Decision(bool allowed, AuthenticatedResourceActor actor, ResourceScope scope) =>
            new(allowed, allowed ? "REVIEW_ONLY_ORIGINAL_HUD_SOURCE" : "ORIGINAL_HUD_REVIEW_REFUSED",
                actor.ActorId, scope.Revision, actor.OrganisationId);
    }
}
