using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed class HomeDeveloperNativeRootRegistration
{
    private readonly HomeDeveloperRootOnlyPreparatoryOwner _preparation;
    private readonly HomeDeveloperRootOnlyStageCoordinator _stages;
    private readonly HomeDeveloperRootPublicationReviewSource _publication;

    public HomeDeveloperNativeRootRegistration(HomeLocalDomainComposition home, HomeDeveloperProjectSetupJournal journal,
        IDeveloperProjectOriginalReadSelectionSource selections, IDeveloperProjectOriginalReadAdmissionSource reads,
        IDeveloperProjectOriginalRootRegistrationSelectionSource files, IDeveloperProjectOriginalWorkspaceMetadataStore store,
        IOriginalRootWorkspaceStageOwner writer)
        : this(home.StateStore, home.Profiles, home.Broker, home.Permissions, journal, selections, reads, files, store, writer) { }

    public HomeDeveloperNativeRootRegistration(HomeNativeWindowsComposition home, HomeDeveloperProjectSetupJournal journal,
        IDeveloperProjectOriginalReadSelectionSource selections, IDeveloperProjectOriginalReadAdmissionSource reads,
        IDeveloperProjectOriginalRootRegistrationSelectionSource files, IDeveloperProjectOriginalWorkspaceMetadataStore store,
        IOriginalRootWorkspaceStageOwner writer)
        : this(home.StateStore, home.Profiles, home.Broker, home.Permissions, journal, selections, reads, files, store, writer) { }

    private HomeDeveloperNativeRootRegistration(FileHomeCoreStateStore homeState, HomeLocalProfileIdentity profiles,
        HomeResourceOperationBroker broker, HomePermissionTrustService permissions, HomeDeveloperProjectSetupJournal journal,
        IDeveloperProjectOriginalReadSelectionSource selections, IDeveloperProjectOriginalReadAdmissionSource reads,
        IDeveloperProjectOriginalRootRegistrationSelectionSource files, IDeveloperProjectOriginalWorkspaceMetadataStore store,
        IOriginalRootWorkspaceStageOwner writer)
    {
        if (writer is not IOriginalDeveloperRootPublicationStages finalStages)
            throw new UnauthorizedAccessException("The configured native Build writer cannot hold both stages for publication.");
        _preparation = new(journal, profiles, selections, reads, files);
        _stages = new(_preparation, homeState, profiles, broker, permissions, store, writer);
        _publication = new(_stages, journal, broker, () => finalStages);
    }

    public async Task<DeveloperRootPublication?> RegisterAsync(IDeveloperProjectOriginalRootRegistrationSelection original,
        Func<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, CancellationToken, Task> retainBeforeEffect,
        Func<string, CancellationToken, Task> present, CancellationToken token)
    {
        var prepared = await _preparation.PrepareOriginalAsync(original, token).ConfigureAwait(false);
        await retainBeforeEffect(prepared, token).ConfigureAwait(false);
        var staged = await _stages.StageOriginalAsync(prepared, present, token).ConfigureAwait(false);
        return staged is HomeDeveloperRootOnlyStageCoordinator.Staged exact
            ? await _publication.ReviewAndPublishAsync(prepared, exact, present, token).ConfigureAwait(false) : null;
    }

    public static RegistrationReviewChannel[] CreateOriginalReviewChannels(Func<HomeDeveloperNativeRootRegistration?> configured) =>
    [
        new(HomeDeveloperRootFolderReviewSource.Kind, () => configured()?._stages.FolderReview),
        new(HomeDeveloperRootBindingReviewSource.Kind, () => configured()?._stages.BindingReview),
        new(HomeDeveloperRootWorkspaceReviewSource.Kind, () => configured()?._stages.WorkspaceReview),
        new(HomeDeveloperRootPublicationReviewSource.Kind, () => configured()?._publication)
    ];

    public sealed class RegistrationReviewChannel(string resourceKind, Func<IOriginalCanonicalWriteResolver?> owner)
        : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
    {
        public string ResourceKind => resourceKind;
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
            (owner() as IHomeActionPolicySource)?.TryGet(appId, actionId);
        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor, string action,
            ResourceScope scope) => owner()?.IsIssuedOriginalWrite(context, actor, action, scope) == true;
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope,
            CancellationToken token) => ValueTask.FromResult(new ResourceAccessDecision(false, "ORIGINAL_ROOT_REGISTRATION_ONLY",
                actor.ActorId, scope.Revision, actor.OrganisationId));
        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
            => owner()?.EvaluateOriginalWriteAsync(context, actor, action, scope, token) ?? EvaluateAsync(actor, action, scope, token);
    }
}
