using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

/// <summary>The sole Flow action provider in the original Home engine. Its transient async
/// invocation selects one private session/intent; it is not a grant registry or another engine.
/// The session still claims the actual Home capability and obtains the existing Files fence.</summary>
public sealed class FlowHomeRunActionProvider(HomeNativeWindowsOwnerComponents originals)
    : IHomeProductivityArtifactActionProvider
{
    private sealed record Invocation(FlowHomeFileIntent Intent,
        Func<Func<HomeProductivityObject, HomeProductivityObject>, CancellationToken, Task<FlowOriginalOperationResult>> Commit);
    private readonly AsyncLocal<Invocation?> _invocation = new();
    public string AppId => "flow";

    internal bool IsBoundToOriginal(HomeNativeWindowsComposition home) =>
        ReferenceEquals(originals.StateStore, home.StateStore) && ReferenceEquals(originals.Profiles, home.Profiles) &&
        ReferenceEquals(originals.Permissions, home.Permissions) && ReferenceEquals(originals.Resources, home.Resources) &&
        ReferenceEquals(originals.Ownership, home.Ownership) && ReferenceEquals(originals.Broker, home.Broker);

    internal async Task<HomeProductivityActionResult> ApplyApprovedAsync(HomeProductivityEngine sameEngine,
        FlowHomeFileIntent intent,
        Func<Func<HomeProductivityObject, HomeProductivityObject>, CancellationToken, Task<FlowOriginalOperationResult>> commit,
        CancellationToken token)
    {
        if (_invocation.Value is not null || intent.EditContext is null || intent.EditAction is null)
            throw new InvalidOperationException("A Flow execution requires one exact prepared selected-run intent.");
        var invocation = new Invocation(intent, commit); _invocation.Value = invocation;
        try { return await sameEngine.ApplyActionAsync(intent.EditContext, intent.EditAction, token).ConfigureAwait(false); }
        finally { _invocation.Value = null; }
    }

    public async ValueTask<HomeProductivityActionResult> ApplyAsync(HomeProductivityContext context,
        HomeProductivityAction action, Func<HomeProductivityObject, HomeProductivityObject> sharedTransformation,
        CancellationToken cancellationToken)
    {
        var invocation = _invocation.Value;
        if (invocation is null || invocation.Intent.EditContext is not { } expected ||
            invocation.Intent.EditAction is not { } proposal || !Matches(context, action, expected, proposal))
            return Rejected(context, "FlowReviewedOwnerRequired", "Review the exact selected-run change with its original Flow owner.");
        var observed = await invocation.Commit(sharedTransformation, cancellationToken).ConfigureAwait(false);
        if (observed.Outcome == FlowOriginalOperationOutcome.Committed && observed.Commit is { } committed)
            return new(true, "Committed", "The reviewed Flow revision is durably committed in Files.", context.Revision,
                Array.AsReadOnly(action.ObjectIds.ToArray()))
            { ArtifactRevision = committed.Artifact.OwnerRevision, Outcome = HomeProductivityArtifactOutcome.Committed };
        return new(false, observed.Code, observed.Message, context.Revision, [])
        {
            ArtifactRevision = observed.Outcome == FlowOriginalOperationOutcome.Rejected ? context.CanonicalRevision : null,
            Outcome = observed.Outcome == FlowOriginalOperationOutcome.Rejected
                ? HomeProductivityArtifactOutcome.Rejected : HomeProductivityArtifactOutcome.NeedsRecovery
        };
    }

    private static bool Matches(HomeProductivityContext context, HomeProductivityAction action,
        HomeProductivityContext expected, HomeProductivityAction proposal) =>
        context.AppId == "flow" && context.AppId == expected.AppId && context.ArtifactId == expected.ArtifactId &&
        context.CanonicalRevision == expected.CanonicalRevision && context.SelectedObjectIds.SequenceEqual(expected.SelectedObjectIds) &&
        context.SupportedObjectTypes.SetEquals(expected.SupportedObjectTypes) &&
        action.ActionId == "text.run.text" && action.ActionId == proposal.ActionId && action.Version == 1 && action.Version == proposal.Version &&
        action.ObjectType == "text.paragraph" && action.ObjectType == proposal.ObjectType &&
        action.CanonicalExpectedRevision == proposal.CanonicalExpectedRevision && action.ObjectIds.SequenceEqual(proposal.ObjectIds) &&
        JsonElement.DeepEquals(action.Arguments, proposal.Arguments);

    private static HomeProductivityActionResult Rejected(HomeProductivityContext context, string code, string message) =>
        new(false, code, message, context.Revision, [])
        { ArtifactRevision = context.CanonicalRevision, Outcome = HomeProductivityArtifactOutcome.Rejected };
}
