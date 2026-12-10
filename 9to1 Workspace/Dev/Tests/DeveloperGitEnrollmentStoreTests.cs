using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperGitEnrollmentStoreTests
{
    // Only a storage fixture. This stub is not evidence of genuine Home admission.
    private static Task FixtureFinalPublication(Action rename, CancellationToken token)
    { token.ThrowIfCancellationRequested(); rename(); return Task.CompletedTask; }

    [Fact]
    public async Task Exact_review_binds_only_the_current_root_without_writing_source_or_losing_clean_layout()
    {
        var folder = Path.Combine(Path.GetTempPath(), "9to1-git-enrollment-fixture-" + Guid.NewGuid().ToString("N"));
        try
        {
            var root = new DeveloperWorkspaceRoot(Guid.NewGuid(), Path.Combine(folder, "source"));
            Directory.CreateDirectory(root.Location);
            var file = Path.Combine(root.Location, "README.txt");
            const string unchanged = "Unchanged source";
            await File.WriteAllTextAsync(file, unchanged);
            var metadata = new DeveloperProject(Guid.NewGuid(), "existing", "Disposable project", [root.RootId],
                "unknown", null, "unconfigured", [], [], [], [], null);
            var workspace = DeveloperWorkspace.Create([root]) with { Projects = [metadata] };
            var store = new FileDeveloperWorkspaceStore(Path.Combine(folder, "owner"));
            var persisted = Assert.IsType<DeveloperWorkspace>((await store.CreateAsync(workspace)).Value);
            var project = new DeveloperResolvedProject(new(persisted.WorkspaceId, persisted.Revision,
                metadata.ProjectId, metadata.Revision, root.RootId), persisted, metadata, root, null);
            var scope = new DeveloperDraftRecoveryScope(Guid.NewGuid(), Guid.Empty, Guid.Empty, Guid.Empty, IsManual: true);
            var layout = new DeveloperCleanEditorTab("README.txt", new string('a', 64), true, false, "editor");
            Assert.True((await store.SaveEditorSessionAsync(project, scope.ProfileId, 0, [layout], layout.RelativePath)).Succeeded);

            var review = new DeveloperGitEnrollmentReview(project.Reference, Guid.NewGuid(), Guid.NewGuid(),
                "native-git:" + new string('d', 64), "refs/heads/reviewed", new string('c', 40));
            var denied = await store.SaveReviewedGitEnrollmentAsync(project, review, scope, 0,
                _ => throw new InvalidOperationException("No draft key is required."),
                (_, _) => throw new UnauthorizedAccessException("The scoped review was declined."), FixtureFinalPublication);
            Assert.False(denied.Succeeded);
            Assert.Empty((await store.GetAsync(persisted.WorkspaceId)).Value!.SourceControlBindings);

            var noPublication = await store.SaveReviewedGitEnrollmentAsync(project, review, scope, 0,
                _ => throw new InvalidOperationException("No draft key is required."), (_, _) => Task.CompletedTask,
                (_, _) => Task.CompletedTask); // No exact held publication callback was entered.
            Assert.False(noPublication.Succeeded);
            Assert.Empty((await store.GetAsync(persisted.WorkspaceId)).Value!.SourceControlBindings);

            var doc = Path.Combine(store.OriginalWorkspaceMetadataDirectory, persisted.WorkspaceId.ToString("N") + ".json");
            string? external = null;
            var stale = await store.SaveReviewedGitEnrollmentAsync(project, review, scope, 0,
                _ => throw new InvalidOperationException("No draft key is required."), (_, _) => Task.CompletedTask,
                async (rename, ct) =>
                {
                    // Exercise the actual last-moment CAS, not merely a stale saved DTO.
                    external = (await File.ReadAllTextAsync(doc, ct)) + Environment.NewLine;
                    await File.WriteAllTextAsync(doc, external, ct);
                    rename();
                });
            Assert.False(stale.Succeeded);
            Assert.Equal(external, await File.ReadAllTextAsync(doc));
            Assert.Empty((await store.GetAsync(persisted.WorkspaceId)).Value!.SourceControlBindings);

            var called = 0;
            var result = await store.SaveReviewedGitEnrollmentAsync(project, review, scope, 0,
                _ => throw new InvalidOperationException("No draft key is required."),
                (same, _) => { called++; Assert.Equal(review, same); return Task.CompletedTask; }, FixtureFinalPublication);
            Assert.True(result.Succeeded, result.Error?.Message);
            Assert.True(called >= 2);
            var actual = Assert.IsType<DeveloperGitEnrollmentEditResult>(result.Value).Project;
            var bound = Assert.Single(actual.Workspace.SourceControlBindings);
            Assert.Equal(root.RootId, bound.RootId);
            Assert.Equal(review.NativeRepositoryId, bound.CanonicalRepositoryId);
            Assert.Equal(bound.BindingId, actual.Reference.RepositoryBindingId);
            Assert.Equal(project.Reference.WorkspaceRevision + 1, actual.Reference.WorkspaceRevision);
            Assert.Equal(project.Reference.ProjectRevision + 1, actual.Reference.ProjectRevision);
            Assert.Equal(project.Root, actual.Root);
            Assert.Equal(unchanged, await File.ReadAllTextAsync(file));
            var cold = new FileDeveloperWorkspaceStore(Path.Combine(folder, "owner"));
            Assert.Equal(bound, Assert.Single((await cold.GetAsync(persisted.WorkspaceId)).Value!.SourceControlBindings));
            var retained = await cold.GetEditorSessionAsync(actual, scope.ProfileId);
            Assert.Equal(layout, Assert.Single(retained.Value!.Tabs));
            Assert.False((await cold.SaveReviewedGitEnrollmentAsync(project, review, scope, 0,
                _ => throw new InvalidOperationException("Stale approved input must not inspect keys."),
                (_, _) => throw new InvalidOperationException("Stale approved input must not be admitted."), FixtureFinalPublication)).Succeeded);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
