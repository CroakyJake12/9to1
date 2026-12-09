using Haven.Application;

namespace HavenOS.Home.Core;

/// <summary>Explicit owner composition for inert root-only readiness and durable history.
/// This cannot invoke the first folder effect, publish a complete project or return a workspace.</summary>
public sealed class HomeDeveloperRootOnlyPreparatoryOwner
{
    private readonly HomeDeveloperProjectSetupJournal _journal;
    private readonly HomeDeveloperRootOnlyRegistrationReview _reviews;

    internal HomeDeveloperRootOnlyPreparatoryOwner(HomeDeveloperProjectSetupJournal journal,
        HomeLocalProfileIdentity profiles, IDeveloperProjectOriginalReadSelectionSource selections,
        IDeveloperProjectOriginalReadAdmissionSource reads, IDeveloperProjectOriginalRootRegistrationSelectionSource configuredSource)
    {
        _journal = journal;
        _reviews = new(profiles, selections, reads, () => configuredSource);
        _journal.BindRootOnlyReviewReadinessOwner(_reviews);
    }

    public sealed class Attempt
    {
        internal Attempt(HomeDeveloperRootOnlyPreparatoryOwner owner, CloudflareOriginalTaskLedger original,
            HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation preparation)
            => (Owner, Original, Preparation) = (owner, original, preparation);
        internal HomeDeveloperRootOnlyPreparatoryOwner Owner { get; }
        internal CloudflareOriginalTaskLedger Original { get; }
        internal HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation Preparation { get; }
        public Guid SetupId => Preparation.Intent.SetupId;
    }

    internal HomeDeveloperProjectSetupJournal Journal => _journal;

    public bool IsBoundToJournal(HomeDeveloperProjectSetupJournal journal) => ReferenceEquals(_journal, journal);

    public async Task<Attempt> PrepareOriginalAsync(IDeveloperProjectOriginalRootRegistrationSelection selection,
        CancellationToken token)
    {
        var original = new CloudflareOriginalTaskLedger();
        var binding = await _reviews.BindOriginalAsync(original, selection, token).ConfigureAwait(false);
        var actual = await original.Track(_journal.PrepareOriginalRootOnlyReviewReadinessAsync(binding, original, token))
            .ConfigureAwait(false);
        return new Attempt(this, original, actual);
    }

    public Task RecordOriginalAsync(Attempt actual, CancellationToken token)
    {
        if (actual is null || !ReferenceEquals(actual.Owner, this))
            throw new UnauthorizedAccessException("Retain this exact original Home root-only attempt.");
        return actual.Original.Track(_journal.RecordOriginalRootOnlyAttemptAsync(actual.Preparation, actual.Original, token));
    }
}
