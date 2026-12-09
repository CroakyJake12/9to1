using System.Globalization;
using Haven.Application;
using Haven.Application.Games;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection
{
    private GamesHudWriteScopeResolver? _hudWriteScopeResolver;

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
            IDeveloperProjectOriginalExistingSourceCapture capture, HomeGamesHudAttachmentIntent intent, ResourceScope scope)
            : IOriginalCanonicalWriteContext
        {
            internal GamesHudWriteScopeResolver Issuer { get; } = issuer;
            internal Selection Source { get; } = selection;
            internal IDeveloperProjectOriginalExistingSourceCapture Capture { get; } = capture;
            internal HomeGamesHudAttachmentIntent Intent { get; } = intent;
            public ResourceScope OriginalScope { get; } = scope;
        }
        internal GamesHudWriteScopeResolver(FilesDeveloperOriginalSourceSelection owner) => _owner = owner;
        public string ResourceKind => HomeGamesHudAttachmentIntent.RequiredResourceKind;

        public Task<IOriginalCanonicalWriteContext> ObserveExactReviewAsync(IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalExistingSourceCapture capture, HomeGamesHudAttachmentIntent intent,
            CancellationToken token) => _owner.Start<IOriginalCanonicalWriteContext>(async sources =>
        {
            var original = _owner.Require(selection);
            DemandBoundFootprint(original, capture, intent);
            await RevalidateAsync(original, capture, intent, sources, token).ConfigureAwait(false);
            return new Review(this, original, capture, intent, intent.DescribeHomeScope());
        });

        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
            ResourceScope scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Decision(false, actor, scope)); // never ambient WRITE

        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope)
        {
            if (context is not Review review || !ReferenceEquals(review.Issuer, this)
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
                await _owner.Start(async sources =>
                {
                    await RevalidateAsync(review.Source, review.Capture, review.Intent, sources, token).ConfigureAwait(false);
                    return true;
                }).ConfigureAwait(false);
                return Decision(IsIssuedOriginalWrite(context, actor, actionId, scope), actor, scope);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidDataException or NotSupportedException)
            { return Decision(false, actor, scope); }
        }

        private async Task RevalidateAsync(Selection original, IDeveloperProjectOriginalExistingSourceCapture capture,
            HomeGamesHudAttachmentIntent intent, FilesOriginalReadSourceScope sources, CancellationToken token)
        {
            DemandBoundFootprint(original, capture, intent);
            await _owner.RevalidateBody(original, original.Workspace.Actor, sources, token).ConfigureAwait(false);
            await _owner.RevalidateRegisteredCaptureAsync(original, capture, sources, token).ConfigureAwait(false);
            await sources.ObserveVoid(() => _owner._physical.ObserveOriginalGamesHudPreludeAbsenceAsync(capture, token)).ConfigureAwait(false);
            await _owner.RevalidateBody(original, original.Workspace.Actor, sources, token).ConfigureAwait(false);
            DemandBoundFootprint(original, capture, intent);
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
