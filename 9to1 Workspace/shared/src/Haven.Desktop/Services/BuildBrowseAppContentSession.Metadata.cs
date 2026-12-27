using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Development;
using HavenOS.Apps.Dev;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

internal sealed partial class BuildBrowseAppContentSession
{
    // A short-lived observation of the visible workbench. No file, draft text, edit right or
    // process authority is issued here. File navigation still goes through its own Home review.
    private sealed class MetadataRead(BuildBrowseAppContentSession session, DeveloperProjectWorkbenchPage page,
        MetadataResolver issuer, AuthenticatedResourceActor actor, DeveloperAiTarget target) : IDeveloperAiProjectRead
    {
        public AuthenticatedResourceActor Actor => actor;
        public DeveloperAiTarget Target => target;
        public ResourceScope OriginalScope { get; } = target.MetadataScope();
        internal bool Matches(MetadataResolver owner, AuthenticatedResourceActor caller, string action, ResourceScope scope) =>
            ReferenceEquals(issuer, owner) && caller == actor && action == "dev.project.open" &&
            scope == OriginalScope && !target.HostAllowsWrites && !session._token.IsCancellationRequested;

        internal async ValueTask<bool> ValidateAsync(CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, session._token);
            var ct = linked.Token;
            var reference = new DeveloperProjectReference(target.WorkspaceId, target.WorkspaceRevision,
                target.ProjectId, target.ProjectRevision, target.RootId, target.RepositoryBindingId);
            if (await session.VisibleTargetAsync(page, ct).ConfigureAwait(false) != target) return false;
            var observed = await session._development.ResolveAsync(reference, ct).ConfigureAwait(false);
            return observed.Succeeded && observed.Value is { } current && current.Reference == reference &&
                current.Project.Name == target.ProjectName &&
                await session.VisibleTargetAsync(page, ct).ConfigureAwait(false) == target;
        }
    }

    internal sealed class MetadataResolver : IOriginalCanonicalReadResolver
    {
        public string ResourceKind => "dev.project";
        public bool IsIssuedOriginalRead(IOriginalCanonicalReadContext context, AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope) =>
            context is MetadataRead read && read.Matches(this, actor, actionId, scope);

        public async ValueTask<ResourceAccessDecision> EvaluateOriginalReadAsync(IOriginalCanonicalReadContext context,
            AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken cancellationToken)
        {
            var allowed = context is MetadataRead read && read.Matches(this, actor, actionId, scope) &&
                await read.ValidateAsync(cancellationToken).ConfigureAwait(false);
            return new(allowed, allowed ? "BUILD_VISIBLE_PROJECT" : "BUILD_PROJECT_CHANGED",
                actor.ActorId, scope.Revision, actor.OrganisationId);
        }

        // Neither a guessed project ID nor a valid metadata read can grant access to a directory.
        public bool IsIssuedOriginalReadOwnerBinding(IOriginalCanonicalReadContext context,
            object originalProvider, object originalDirectories, Guid expectedStoreId) => false;
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ResourceAccessDecision(false, "BUILD_VISIBLE_PROJECT_REQUIRED",
                actor.ActorId, scope.Revision, actor.OrganisationId));
    }

    private async Task<DeveloperAiTarget?> VisibleTargetAsync(DeveloperProjectWorkbenchPage page, CancellationToken token)
    {
        await RevalidateHomeProfileAsync(token).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_page, page) || !IsPublicationCurrent || !ReferenceEquals(_view.Child, page) ||
                !page.IsAttachedToVisualTree() || !page.IsEffectivelyVisible) return null;
            Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
            return page.CaptureSharedAiTarget();
        }).GetTask().ConfigureAwait(false);
    }

    private (HomeNativeWindowsComposition Home, MetadataResolver Owner, AuthenticatedResourceActor Actor)? _aiAuthority;

    internal void BindAiMetadata(HomeNativeWindowsComposition home, MetadataResolver owner, AuthenticatedResourceActor actor)
    {
        if (actor.ProfileId != _request.ProfileId || !home.Resources.IsBoundToActorSource(home.Profiles))
            throw new UnauthorizedAccessException("Build assistant requires the original Home profile.");
        lock (_gate)
        {
            if (_aiAuthority is not null) throw new InvalidOperationException("Build profile already captured.");
            _aiAuthority = (home, owner, actor);
        }
    }

    private Haven.Application.DeveloperAppAiContext? ContextFor(DeveloperProjectWorkbenchPage page)
    {
        if (_aiAuthority is not { } binding) return null;
        return new Haven.Application.DeveloperAppAiContext(async ct =>
        {
            var target = await VisibleTargetAsync(page, ct).ConfigureAwait(false);
            return target is null ? null : new MetadataRead(this, page, binding.Owner, binding.Actor, target);
        }, binding.Home.Resources);
    }
}
