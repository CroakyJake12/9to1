using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Builds only the distinct, metadata-only Home review material. Not registered in
/// production: the real Files issuer, root-only journal preparation, and four joined effect
/// owners must be composed before publishing a review or issuing a start entry.</summary>
internal sealed class HomeDeveloperRootOnlyRegistrationReview(
    HomeLocalProfileIdentity profiles,
    IDeveloperProjectOriginalReadSelectionSource readSelections,
    IDeveloperProjectOriginalReadAdmissionSource reads,
    Func<IDeveloperProjectOriginalRootRegistrationSelectionSource?> registrationSelections)
{
    internal const string TargetApp = "dev";
    internal const string Action = "dev.project.existing-root.register";
    internal const string ResourceKind = "dev.project.existing-root-registration";
    internal const string Purpose = "record-existing-project-root-metadata-only";
    private readonly ConditionalWeakTable<Binding, CloudflareOriginalTaskLedger> _issued = new();
    private readonly ConditionalWeakTable<IDeveloperProjectOriginalRootRegistrationSelection, Binding> _journalReservations = new();

    internal bool IsBoundToProfiles(HomeLocalProfileIdentity candidate) => ReferenceEquals(profiles, candidate);

    // Pure identity reservation, safe inside the journal's local gate. No sources, I/O,
    // or admission can run here. A reconstructed binding cannot reserve the same selection.
    internal void ReserveOriginalRootOnlyJournalPreparation(CloudflareOriginalTaskLedger sources, Binding binding)
    {
        if (!ReferenceEquals(this, binding.Issuer) || !_issued.TryGetValue(binding, out var original) ||
            !ReferenceEquals(original, sources)) throw Refused();
        lock (_journalReservations)
        {
            if (_journalReservations.TryGetValue(binding.Selection, out _))
                throw new InvalidOperationException("This original root-only selection has already been reserved for a journal.");
            _journalReservations.Add(binding.Selection, binding);
        }
    }


    // The exact future dispatch must compose this policy only with the genuine Files issuer
    // and journal-bound step sequence. Do not install a generic destination-write rule.
    internal static HomePermissionActionPolicy? ReviewPolicy(string app, string action) =>
        StringComparer.Ordinal.Equals(app, TargetApp) && StringComparer.Ordinal.Equals(action, Action)
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    internal sealed class Binding
    {
        internal Binding(HomeDeveloperRootOnlyRegistrationReview issuer,
            IDeveloperProjectOriginalRootRegistrationSelection selection,
            IDeveloperProjectOriginalRootRegistrationSelectionSource source,
            DeveloperProjectOriginalRootRegistrationObservation observation, AuthenticatedResourceActor actor)
        {
            Issuer = issuer;
            Selection = selection;
            Source = source;
            Observation = observation;
            Actor = actor;
            var intent = observation.Intent;
            Scope = new(ResourceKind, intent.SetupId.ToString("N"), intent.Digest(), ResourceAccess.Write);
            Arguments = JsonSerializer.SerializeToElement(new
            {
                purpose = Purpose,
                setupId = intent.SetupId,
                reviewedIntentSha256 = Scope.Revision
            });
            Preview = $"Register the existing Build project at {intent.OriginalExistingProjectRoot}. " +
                "Save only this project folder’s registration and Build workspace. Do not copy, list or change source files.";
        }

        internal HomeDeveloperRootOnlyRegistrationReview Issuer { get; }
        internal IDeveloperProjectOriginalRootRegistrationSelection Selection { get; }
        internal IDeveloperProjectOriginalRootRegistrationSelectionSource Source { get; }
        internal DeveloperProjectOriginalRootRegistrationObservation Observation { get; }
        internal AuthenticatedResourceActor Actor { get; }
        internal ResourceScope Scope { get; }
        internal JsonElement Arguments { get; }
        internal string Preview { get; }
    }

    // The real encompassing original owns the raw read/revalidation tasks and the READ/witness
    // lifetime. It must join those failures and not release the witness while review is pending.
    internal Task<Binding> BindOriginalAsync(CloudflareOriginalTaskLedger original,
        IDeveloperProjectOriginalRootRegistrationSelection selection, CancellationToken token) =>
        RunChildAsync(original, async sources =>
        {
            ArgumentNullException.ThrowIfNull(selection);
            var source = sources.Invoke(registrationSelections) ??
                throw new NotSupportedException("The configured Files owner cannot register an existing root.");
            var actor = await GetActorAsync(sources, token).ConfigureAwait(false);
            var observation = await ReadCurrentAsync(sources, source, selection, actor, token).ConfigureAwait(false);
            var binding = new Binding(this, selection, source, observation, actor);
            _issued.Add(binding, original);
            return binding;
        });

    internal Task ValidateOriginalAsync(CloudflareOriginalTaskLedger original, Binding binding,
        CancellationToken token) => RunChildAsync(original, async sources =>
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (!ReferenceEquals(this, binding.Issuer) || !_issued.TryGetValue(binding, out var issuedUnder) ||
            !ReferenceEquals(issuedUnder, original)) throw Refused();
        var current = await ReadCurrentAsync(sources, binding.Source, binding.Selection, binding.Actor, token).ConfigureAwait(false);
        DemandSameObservation(binding.Observation, current);
        if (!StringComparer.Ordinal.Equals(binding.Scope.Revision, current.Intent.Digest())) throw Refused();
        return true;
    });

    // Do not drain the encompassing ledger: it may already retain the exact journal
    // operation that is awaiting this child. Retain the joined child in that ledger and
    // preserve its finite callback authority for every actual independent source call.
    private static Task<T> RunChildAsync<T>(CloudflareOriginalTaskLedger original,
        Func<CloudflareOriginalTaskLedger, Task<T>> operation)
    {
        var child = new CloudflareOriginalTaskLedger();
        child.BindOriginalCallerCallback(body => original.Invoke(() => { body(); return true; }));
        return original.Track(child.RunToOriginalSettlementAsync(() => operation(child)));
    }

    private async Task<AuthenticatedResourceActor> GetActorAsync(CloudflareOriginalTaskLedger sources,
        CancellationToken token) =>
        await sources.AwaitAsync(sources.Invoke(() => profiles.GetCurrentAsync(token))).ConfigureAwait(false) ??
            throw new UnauthorizedAccessException("Open the actual local Home profile before registering the project.");

    private async Task<DeveloperProjectOriginalRootRegistrationObservation> ReadCurrentAsync(
        CloudflareOriginalTaskLedger sources, IDeveloperProjectOriginalRootRegistrationSelectionSource source,
        IDeveloperProjectOriginalRootRegistrationSelection selection, AuthenticatedResourceActor actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!sources.Invoke(() => ReferenceEquals(registrationSelections(), source) &&
            source.IsIssuedOriginalRootRegistration(selection))) throw Refused();
        var first = await sources.AwaitAsync(sources.Invoke(() =>
            source.ObserveCurrentOriginalRootRegistrationAsync(selection, actor, token))).ConfigureAwait(false);
        sources.Invoke(() => { DemandExactPurpose(first, actor); return true; });
        if (!sources.Invoke(() => readSelections.IsIssuedOriginal(first.ReadSelection))) throw Refused();
        await sources.AwaitAsync(sources.Invoke(() => readSelections.RevalidateOriginalAsync(first.ReadSelection, actor, token))).ConfigureAwait(false);
        await sources.AwaitAsync(sources.Invoke(() => reads.ValidateOriginalAsync(first.ReadSelection, first.ReadAdmission, token))).ConfigureAwait(false);
        await sources.AwaitAsync(sources.Invoke(() => first.RootWitness.RevalidateOriginalAsync(token))).ConfigureAwait(false);
        var last = await sources.AwaitAsync(sources.Invoke(() =>
            source.ObserveCurrentOriginalRootRegistrationAsync(selection, actor, token))).ConfigureAwait(false);
        sources.Invoke(() => { DemandExactPurpose(last, actor); DemandSameObservation(first, last); return true; });
        if (await GetActorAsync(sources, token).ConfigureAwait(false) != actor ||
            !sources.Invoke(() => ReferenceEquals(registrationSelections(), source) &&
                source.IsIssuedOriginalRootRegistration(selection) && readSelections.IsIssuedOriginal(first.ReadSelection)))
            throw Refused();
        token.ThrowIfCancellationRequested();
        return first;
    }

    internal static void DemandExactPurpose(DeveloperProjectOriginalRootRegistrationObservation observation,
        AuthenticatedResourceActor actor)
    {
        if (observation is not { Intent: { } intent, ReadSelection: not null, ReadAdmission: not null,
            RootWitness: not null, NativeRootIdentity: not null }) throw Refused();
        if (intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly || intent.Validate() is not null ||
            intent.OriginalActor != actor || intent.OriginalFilesStoreId != observation.FilesStoreId ||
            intent.OriginalFilesConfigurationDigest != observation.FilesConfigurationDigest ||
            intent.OriginalDestinationFolderId != observation.DestinationFolderId ||
            intent.OriginalDestinationFolderRevision != observation.DestinationFolderRevision ||
            intent.OriginalSourceCaptureReference != observation.RootReadReference ||
            intent.OriginalSourceDigest != observation.RootReadDigest ||
            intent.OriginalRootIdentity != observation.NativeRootIdentity ||
            !StringComparer.Ordinal.Equals(intent.OriginalExistingProjectRoot, observation.RootWitness.OriginalProjectRoot))
            throw Refused();
    }

    internal static void DemandSameObservation(DeveloperProjectOriginalRootRegistrationObservation original,
        DeveloperProjectOriginalRootRegistrationObservation current)
    {
        // Both observations separately passed the exact-purpose check, so every scalar
        // was compared against the SAME immutable intent. Never accept value equality
        // of an interface, caller token or serialized intent as original-object evidence.
        if (!ReferenceEquals(original.Intent, current.Intent) ||
            !ReferenceEquals(original.ReadSelection, current.ReadSelection) ||
            !ReferenceEquals(original.ReadAdmission, current.ReadAdmission) ||
            !ReferenceEquals(original.RootWitness, current.RootWitness)) throw Refused();
    }

    private static UnauthorizedAccessException Refused() =>
        new("The same current native root, Files parent and original Home READ are required for separate root registration review.");
}
