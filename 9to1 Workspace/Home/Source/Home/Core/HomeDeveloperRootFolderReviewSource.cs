using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Original owner admission for the first, and only the first, root-only Files
/// folder operation. Register this resolver and policy only together with the owning
/// step driver; ordinary Build composition does not install or advertise them.</summary>
internal sealed class HomeDeveloperRootFolderReviewSource(HomeDeveloperProjectSetupJournal journal,
    HomeResourceOperationBroker broker) : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    internal const string Action = "dev.project.existing-root.record-folder";
    internal const string Kind = "dev.project.existing-root.folder-record";
    private readonly ConditionalWeakTable<HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation, Context> _issued = new();

    public string ResourceKind => Kind;

    internal sealed class Context(HomeDeveloperRootFolderReviewSource owner,
        HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger original, DeveloperProjectSetupStep step) : IOriginalCanonicalWriteContext
    {
        internal HomeDeveloperRootFolderReviewSource Owner { get; } = owner;
        internal HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation Preparation { get; } = preparation;
        internal CloudflareOriginalTaskLedger Original { get; } = original;
        internal DeveloperProjectSetupStep Step { get; } = step;
        internal AuthenticatedResourceActor Actor => Preparation.Intent.OriginalActor;
        public ResourceScope OriginalScope { get; } = new(Kind, step.StepId.ToString("N"),
            preparation.Intent.Digest(), ResourceAccess.Write);
        internal int ReviewAttempted;
    }

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == "dev" && actionId == Action
            ? new(HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decision(actor, scope, false));
    }

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string actionId, ResourceScope scope) =>
        context is Context actual && ReferenceEquals(actual.Owner, this) && actor == actual.Actor &&
        actionId == Action && scope == actual.OriginalScope &&
        _issued.TryGetValue(actual.Preparation, out var issued) && ReferenceEquals(actual, issued);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIssuedOriginalWrite(context, actor, actionId, scope) || context is not Context actual)
            return Decision(actor, scope, false);
        await journal.ValidateRecordedRootFolderReviewAsync(actual.Preparation, actual.Original, actual.Step,
            cancellationToken).ConfigureAwait(false);
        return Decision(actor, scope, true);
    }

    internal async Task<Context> PrepareOriginalAsync(HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger enclosingOriginal, CancellationToken token)
    {
        var step = preparation.Intent.Steps.FirstOrDefault();
        if (step is null) throw new UnauthorizedAccessException("There is no original root-folder step.");
        await journal.ValidateRecordedRootFolderReviewAsync(preparation, enclosingOriginal, step, token).ConfigureAwait(false);
        var actual = new Context(this, preparation, enclosingOriginal, step);
        if (!_issued.TryAdd(preparation, actual))
            throw new InvalidOperationException("The recorded root-folder attempt already owns its original Home write context.");
        return actual;
    }

    internal async Task<HomePermissionAuthorization> RequestOriginalHumanReviewAsync(Context actual, CancellationToken token)
    {
        if (!IsIssuedOriginalWrite(actual, actual.Actor, Action, actual.OriginalScope))
            throw new UnauthorizedAccessException("Only the same owner-issued root-folder context can request this review.");
        await journal.ValidateRecordedRootFolderReviewAsync(actual.Preparation, actual.Original, actual.Step, token)
            .ConfigureAwait(false);
        if (Interlocked.Exchange(ref actual.ReviewAttempted, 1) != 0)
            throw new InvalidOperationException("This exact root-folder review was already attempted; do not request it again.");
        var intent = actual.Preparation.Intent;
        var arguments = JsonSerializer.SerializeToElement(new
        {
            intent.SetupId, intent.ProjectFolderId, intent.OriginalFilesStoreId, intent.OriginalDestinationFolderId,
            intent.OriginalDestinationFolderRevision, intent.OriginalRootIdentity, step = actual.Step.StepId,
            approvedPlan = actual.OriginalScope.Revision
        });
        // The private canonical-context path refuses a generic submission even if its
        // serialized scope/digest is copied. This publishes review only, never a Files effect.
        var originalReview = actual.Original.Invoke(() => broker.AuthorizeOriginalWriteForActorAsync(actual.Actor,
            actual, "dev", Action, [actual.OriginalScope], arguments,
            $"Record only the Files project folder for {intent.ProjectName}, selected at {intent.OriginalExistingProjectRoot}. "
                + "Do not read or change project files, bind the directory, or save a Build workspace.",
            null, "dev:record-root-folder:" + intent.SetupId.ToString("N"), token));
        return await actual.Original.Track(originalReview).ConfigureAwait(false);
    }

    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_ROOT_FOLDER_SCOPE", actor.ActorId, scope.Revision, actor.OrganisationId);
}
