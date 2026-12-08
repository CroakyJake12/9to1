using Haven.Application;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

public sealed class HomeDeveloperRootOnlyRegistrationReviewTests
{
    [Fact]
    public async Task Only_the_exact_live_metadata_root_builds_an_inert_distinct_Home_review()
    {
        var temp = Path.Combine(Path.GetTempPath(), "9to1-root-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store = new FileHomeCoreStateStore(Path.Combine(temp, "home.json"));
            var profiles = new HomeLocalProfileIdentity(store, new Principal());
            var actor = Assert.IsType<AuthenticatedResourceActor>(await profiles.GetCurrentAsync(default));
            var issuer = new SyntheticFiles(actor, Path.Combine(temp, "root"));
            var review = new HomeDeveloperRootOnlyRegistrationReview(profiles, issuer, issuer, () => issuer);
            var original = new CloudflareOriginalTaskLedger();
            var binding = await review.BindOriginalAsync(original, issuer.Selection, default);
            await review.ValidateOriginalAsync(original, binding, default);

            Assert.Same(issuer.Current.Intent, binding.Observation.Intent);
            Assert.Same(issuer.Current.RootWitness, binding.Observation.RootWitness);
            Assert.Equal(2, issuer.Root.Revalidations);
            Assert.Equal("dev.project.existing-root.register", HomeDeveloperRootOnlyRegistrationReview.Action);
            Assert.True(HomeDeveloperRootOnlyRegistrationReview.ReviewPolicy("dev", HomeDeveloperRootOnlyRegistrationReview.Action)!.RequiresPerActionApproval);
            Assert.Null(HomeDeveloperRootOnlyRegistrationReview.ReviewPolicy("dev", HomeDeveloperProjectSetupPermissionSource.SetupAction));
            Assert.Null(HomeDeveloperRootOnlyRegistrationReview.ReviewPolicy("files", HomeDeveloperRootOnlyRegistrationReview.Action));
            Assert.Equal(new ResourceScope("dev.project.existing-root-registration",
                issuer.Current.Intent.SetupId.ToString("N"), issuer.Current.Intent.Digest(), ResourceAccess.Write), binding.Scope);
            Assert.Equal(HomeDeveloperRootOnlyRegistrationReview.Purpose, binding.Arguments.GetProperty("purpose").GetString());
            Assert.DoesNotContain(temp, binding.Arguments.GetRawText());
            Assert.Contains("Do not copy, list or change source files.", binding.Preview);
            Assert.Empty(original.OriginalErrors);
            Assert.Single((await store.ReadAsync()).State!.Records); // the profile only; no permission or setup publication

            // Exact data cannot substitute for the opaque Files selection or original caller.
            await Refuses(() => review.BindOriginalAsync(new(), new Selection(), default));
            await Refuses(() => review.ValidateOriginalAsync(new(), binding, default));
            var fake = new HomeDeveloperRootOnlyRegistrationReview.Binding(review, issuer.Selection, issuer, issuer.Current, actor);
            await Refuses(() => review.ValidateOriginalAsync(new(), fake, default));
            var replacedRoot = issuer.Current with { RootWitness = new Witness(issuer.Root.OriginalProjectRoot) };
            Assert.Throws<UnauthorizedAccessException>(() =>
                HomeDeveloperRootOnlyRegistrationReview.DemandSameObservation(issuer.Current, replacedRoot));
            Assert.Throws<UnauthorizedAccessException>(() =>
                HomeDeveloperRootOnlyRegistrationReview.DemandSameObservation(issuer.Current, issuer.Current with { Intent = issuer.Current.Intent with { } }));
            Assert.Throws<UnauthorizedAccessException>(() => HomeDeveloperRootOnlyRegistrationReview.DemandExactPurpose(
                issuer.Current with { DestinationFolderId = Guid.NewGuid() }, actor));
            Assert.Throws<UnauthorizedAccessException>(() => HomeDeveloperRootOnlyRegistrationReview.DemandExactPurpose(
                issuer.Current, actor with { AuthenticationRevision = "different" }));
            issuer.Current = issuer.Current with { RootReadDigest = new string('f', 64) };
            await Refuses(() => review.ValidateOriginalAsync(original, binding, default));
            Assert.Single((await store.ReadAsync()).State!.Records);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Root_only_readiness_retains_the_once_issued_plan_without_publication_or_parent_self_join()
    {
        var temp = Path.Combine(Path.GetTempPath(), "9to1-root-ready-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store = new FileHomeCoreStateStore(Path.Combine(temp, "home.json"));
            var profiles = new HomeLocalProfileIdentity(store, new Principal());
            var actor = Assert.IsType<AuthenticatedResourceActor>(await profiles.GetCurrentAsync(default));
            var files = new SyntheticFiles(actor, Path.Combine(temp, "existing-root"));
            var review = new HomeDeveloperRootOnlyRegistrationReview(profiles, files, files, () => files);
            var journal = new HomeDeveloperProjectSetupJournal(store, profiles, new NoManifest());
            journal.BindRootOnlyReviewReadinessOwner(review);
            var parent = new CloudflareOriginalTaskLedger();
            var binding = await review.BindOriginalAsync(parent, files.Selection, default);
            var pending = parent.Track(journal.PrepareOriginalRootOnlyReviewReadinessAsync(binding, parent, default));
            var actual = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            await parent.Track(journal.ValidateOriginalRootOnlyReviewReadinessAsync(actual, parent, default))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(binding.Observation.Intent, actual.Intent);
            for (var i = 0; i < actual.Intent.Steps.Length; i++)
                Assert.Same(files.Current.Intent.Steps[i], actual.Intent.Steps[i]);
            Assert.All(parent.OriginalTasks, task => Assert.True(task.IsCompletedSuccessfully));
            Assert.Single((await store.ReadAsync()).State!.Records);

            var duplicate = await Assert.ThrowsAsync<AggregateException>(async () =>
                await journal.PrepareOriginalRootOnlyReviewReadinessAsync(binding, parent, default));
            Assert.Contains(duplicate.Flatten().InnerExceptions, error => error is InvalidOperationException);
            var copied = new HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation(journal, binding);
            await Refuses(() => journal.ValidateOriginalRootOnlyReviewReadinessAsync(copied, parent, default));
            Assert.Single((await store.ReadAsync()).State!.Records);
            var drained = await Assert.ThrowsAsync<AggregateException>(() => journal.CloseAndDrainAsync());
            Assert.Contains(drained.Flatten().InnerExceptions, error => error is InvalidOperationException);
            Assert.Contains(drained.Flatten().InnerExceptions, error => error is UnauthorizedAccessException);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    private sealed class NoManifest : IDeveloperProjectOriginalCaptureAuthority
    {
        public bool IsIssuedOriginal(IDeveloperProjectOriginalSourceCapture original) =>
            throw new InvalidOperationException("Root readiness cannot consult the legacy capture owner.");
        public Task RevalidateOriginalAsync(IDeveloperProjectOriginalSourceCapture original,
            AuthenticatedResourceActor actor, CancellationToken token) =>
            throw new InvalidOperationException("Root readiness has no file manifest.");
        public void DemandExternalOriginalCaptureJoin() { }
    }

    private static async Task Refuses(Func<Task> operation)
    {
        var error = await Assert.ThrowsAsync<AggregateException>(operation);
        Assert.Contains(error.Flatten().InnerExceptions, cause => cause is UnauthorizedAccessException);
    }

    private sealed class Principal : ITrustedHostPrincipalSource
    {
        public ValueTask<string?> GetPrincipalAsync(CancellationToken token) => ValueTask.FromResult<string?>("synthetic-root-review");
    }

    private sealed class Selection : IDeveloperProjectOriginalRootRegistrationSelection { }
    private sealed class ReadSelection : IDeveloperProjectOriginalReadSelection { }
    private sealed class Read : IDeveloperProjectOriginalReadAdmission
    {
        public Task RevalidateOriginalAsync(CancellationToken token) => Task.CompletedTask;
        public T RunOriginalRead<T>(Func<T> start, CancellationToken token) => throw new InvalidOperationException("No source read belongs to this review.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Witness(string path) : IDeveloperProjectOriginalExistingRootRead
    {
        public string OriginalProjectRoot => path;
        internal int Revalidations { get; private set; }
        public Task RevalidateOriginalAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); Revalidations++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SyntheticFiles : IDeveloperProjectOriginalRootRegistrationSelectionSource,
        IDeveloperProjectOriginalReadSelectionSource, IDeveloperProjectOriginalReadAdmissionSource
    {
        internal readonly Selection Selection = new();
        internal readonly Witness Root;
        internal DeveloperProjectOriginalRootRegistrationObservation Current;

        internal SyntheticFiles(AuthenticatedResourceActor actor, string root)
        {
            Root = new(root);
            var folder = Guid.NewGuid();
            var intent = new DeveloperProjectSetupIntent(Guid.NewGuid(), actor, Guid.NewGuid(), new('a', 64),
                Guid.NewGuid(), Guid.NewGuid().ToString("D"), DeveloperProjectSetupRootIdentity.RootReadReferencePrefix + Guid.NewGuid().ToString("D"),
                new('b', 64), Guid.NewGuid(), 0, Guid.NewGuid(), Guid.NewGuid(), folder, "Fixture",
                [], [],
                [
                    new(Guid.NewGuid(), DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder, null, folder),
                    new(Guid.NewGuid(), DeveloperProjectSetupStepKind.ObserveRootOnlyExistingDirectory, null, folder),
                    new(Guid.NewGuid(), DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder, null, folder),
                    new(Guid.NewGuid(), DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace, null, folder)
                ])
            {
                Mode = DeveloperProjectSetupMode.RegisterExistingRootOnly,
                OriginalExistingProjectRoot = root,
                OriginalRootIdentity = new(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1, new('c', 64))
            };
            Current = new(intent, new ReadSelection(), new Read(), Root, intent.OriginalFilesStoreId,
                intent.OriginalFilesConfigurationDigest, intent.OriginalDestinationFolderId, intent.OriginalDestinationFolderRevision,
                intent.OriginalSourceCaptureReference, intent.OriginalSourceDigest, intent.OriginalRootIdentity!);
        }

        public bool IsIssuedOriginalRootRegistration(IDeveloperProjectOriginalRootRegistrationSelection selection) =>
            ReferenceEquals(Selection, selection);
        public Task<DeveloperProjectOriginalRootRegistrationObservation> ObserveCurrentOriginalRootRegistrationAsync(
            IDeveloperProjectOriginalRootRegistrationSelection selection, AuthenticatedResourceActor actor, CancellationToken token) =>
            IsIssuedOriginalRootRegistration(selection) && actor == Current.Intent.OriginalActor
                ? Task.FromResult(Current) : throw new UnauthorizedAccessException();
        public bool IsIssuedOriginal(IDeveloperProjectOriginalReadSelection selection) => ReferenceEquals(selection, Current.ReadSelection);
        public Task RevalidateOriginalAsync(IDeveloperProjectOriginalReadSelection selection, AuthenticatedResourceActor actor, CancellationToken token)
            => IsIssuedOriginal(selection) && actor == Current.Intent.OriginalActor ? Task.CompletedTask : throw new UnauthorizedAccessException();
        public Task ValidateOriginalAsync(IDeveloperProjectOriginalReadSelection selection, IDeveloperProjectOriginalReadAdmission read, CancellationToken token)
            => IsIssuedOriginal(selection) && ReferenceEquals(read, Current.ReadAdmission) ? Task.CompletedTask : throw new UnauthorizedAccessException();
        public IReadOnlyList<ResourceScope> GetOriginalReadScopes(IDeveloperProjectOriginalReadSelection selection) =>
            throw new InvalidOperationException("No new READ or substitute scope belongs to this review.");
        public Task<IDeveloperProjectOriginalReadAdmission> AcquireOriginalAsync(IDeveloperProjectOriginalReadSelection selection, CancellationToken token) =>
            throw new InvalidOperationException("No new READ belongs to this review.");
    }
}
