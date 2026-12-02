using System.Text;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackPersistedSourceObservationTests
{
    private static readonly StackActor Owner = new("owner",
        new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.CreateDomain, StackCapability.Contribute });
    private static readonly StackActor Reader = new("reader", new HashSet<StackCapability> { StackCapability.ViewSource });

    [Fact]
    public async Task Reading_branch_does_not_reconcile_parent_working_changes_or_activate_branch()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stack-observe", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            var main = await engine.CreateProjectAsync(new("Observed", StackStorageMode.Files, directory), Owner);
            await engine.ApplyChangeAsync(main.Id, Text("shared.txt", "base"), Owner);
            await engine.CreateCommitAsync(main.Id, "Base", Owner);
            var branch = await engine.CreateBranchAsync(main.ProjectId, "Branch", Owner);
            await engine.ApplyChangeAsync(main.Id, Text("shared.txt", "pending parent"), Owner);
            var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
            var roots = Path.Combine(directory, JsonFileStackProjectStore.RootsRelativePath);
            var journal = Path.Combine(directory, JsonFileStackProjectStore.OriginalJournalRelativePath);
            var before = await File.ReadAllBytesAsync(manifest);
            var beforeRoots = await File.ReadAllBytesAsync(roots);
            var journals = Directory.GetDirectories(journal).Length;
            var observation = await engine.ObservePersistedSourceAsync(main.ProjectId, branch.Id, Reader);
            Assert.Equal(main.ProjectId, observation.ProjectId);
            Assert.Equal(main.Id, observation.ActiveDomainId);
            Assert.Equal(branch.Id, observation.DomainId);
            Assert.True(observation.ParentDiffers);
            Assert.Equal("base", Encoding.UTF8.GetString(observation.Tree.Files["shared.txt"].Content));
            Array.Fill(observation.Tree.Files["shared.txt"].Content, (byte)'x');
            Assert.Equal("base", Encoding.UTF8.GetString(observation.Tree.Files["shared.txt"].Content));
            await engine.RevalidatePersistedSourceAsync(observation, Reader);
            Assert.Equal(before, await File.ReadAllBytesAsync(manifest));
            Assert.Equal(beforeRoots, await File.ReadAllBytesAsync(roots));
            Assert.Equal(journals, Directory.GetDirectories(journal).Length);
            // An explicitly invoked reconciliation remains distinct from the read.
            var reconciled = await engine.GetEffectiveTreeAsync(branch.Id, Owner);
            Assert.Equal("pending parent", Encoding.UTF8.GetString(reconciled.Files["shared.txt"].Content));
            var stale = await Assert.ThrowsAsync<StackFailureException>(() => engine.RevalidatePersistedSourceAsync(observation, Reader));
            Assert.Equal(StackFailureCode.RevisionConflict, stale.Code);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Exact_receipt_rejects_working_change_without_commit_and_foreign_actor_or_engine()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stack-observe", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            var main = await engine.CreateProjectAsync(new("Observed", StackStorageMode.Files, directory), Owner);
            var observation = await engine.ObservePersistedSourceAsync(main.ProjectId, main.Id, Reader);
            var foreign = new StackEngine(new JsonFileStackProjectStore(directory));
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => foreign.RevalidatePersistedSourceAsync(observation, Reader))).Code);
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.RevalidatePersistedSourceAsync(observation, Owner))).Code);
            var revoked = new StackActor(Reader.ActorId, new HashSet<StackCapability>());
            Assert.Equal(StackFailureCode.PermissionDenied, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.RevalidatePersistedSourceAsync(observation, revoked))).Code);
            Assert.Equal(StackFailureCode.PermissionDenied, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.ObservePersistedSourceAsync(main.ProjectId, main.Id, revoked))).Code);
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.ObservePersistedSourceAsync(Guid.NewGuid(), main.Id, Reader))).Code);

            await foreign.OpenProjectAsync();
            await foreign.ApplyChangeAsync(main.Id, Text("working.txt", "fresh"), Owner);
            var current = await engine.ObservePersistedSourceAsync(main.ProjectId, main.Id, Reader);
            Assert.Equal(observation.RevisionSequence, current.RevisionSequence);
            Assert.Equal(observation.Tree.RevisionId, current.Tree.RevisionId);
            Assert.Equal("fresh", Encoding.UTF8.GetString(current.Tree.Files["working.txt"].Content));
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.RevalidatePersistedSourceAsync(observation, Reader))).Code);
            await engine.RevalidatePersistedSourceAsync(current, Reader);
            // A read must not repair the original stale mutation session.
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.ApplyChangeAsync(main.Id, Text("stale.txt", "must not save"), Owner))).Code);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Observed_edit_and_commit_refuse_a_stale_same_engine_view()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stack-observe", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            var main = await engine.CreateProjectAsync(new("Observed", StackStorageMode.Files, directory), Owner);
            await engine.ApplyChangeAsync(main.Id, Text("working.txt", "first"), Owner);
            var before = await engine.ObservePersistedWorkspaceAsync(main.ProjectId, main.Id, false, Owner);
            Assert.Equal(main.ProjectId, before.Summary.ProjectId);
            Assert.Equal(main.Id, before.Domain.Id);
            Assert.True(Assert.Single(before.Domains).HasWorkingChanges);
            Array.Fill(before.Domain.WorkingChanges.Single().Resource!.Content, (byte)'x');
            Assert.Equal("first", Encoding.UTF8.GetString(before.Domain.WorkingChanges.Single().Resource!.Content));
            await engine.ApplyChangeAsync(main.Id, Text("working.txt", "second"), Owner);
            var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
            var bytes = await File.ReadAllBytesAsync(manifest);
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.ApplyObservedChangeAsync(before.Source, Text("working.txt", "stale"), Owner))).Code);
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.CreateObservedCommitAsync(before.Source, "stale commit", Owner))).Code);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(manifest));
            var fresh = await engine.ObservePersistedWorkspaceAsync(main.ProjectId, main.Id, false, Owner);
            Assert.Equal("second", Encoding.UTF8.GetString(fresh.Source.Tree.Files["working.txt"].Content));
            await engine.ApplyObservedChangeAsync(fresh.Source, Text("working.txt", "third"), Owner);
            fresh = await engine.ObservePersistedWorkspaceAsync(main.ProjectId, main.Id, false, Owner);
            await engine.CreateObservedCommitAsync(fresh.Source, "reviewed commit", Owner);
            var committed = await engine.ObservePersistedWorkspaceAsync(main.ProjectId, main.Id, false, Owner);
            Assert.Empty(committed.Domain.WorkingChanges);
            Assert.Equal("third", Encoding.UTF8.GetString(committed.Source.Tree.Files["working.txt"].Content));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Observed_edit_refuses_reconciliation_that_would_replace_reviewed_bytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stack-observe", Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new StackEngine(new JsonFileStackProjectStore(directory));
            var main = await engine.CreateProjectAsync(new("Observed", StackStorageMode.Files, directory), Owner);
            await engine.ApplyChangeAsync(main.Id, Text("shared.txt", "base"), Owner);
            await engine.CreateCommitAsync(main.Id, "base", Owner);
            var branch = await engine.CreateBranchAsync(main.ProjectId, "Branch", Owner);
            await engine.ApplyChangeAsync(main.Id, Text("shared.txt", "pending parent"), Owner);
            var observed = await engine.ObservePersistedWorkspaceAsync(main.ProjectId, branch.Id, false, Owner);
            Assert.True(observed.Source.ParentDiffers);
            var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
            var bytes = await File.ReadAllBytesAsync(manifest);
            Assert.Equal(StackFailureCode.RevisionConflict, (await Assert.ThrowsAsync<StackFailureException>(
                () => engine.ApplyObservedChangeAsync(observed.Source, Text("shared.txt", "stale"), Owner))).Code);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(manifest));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static StackMutation Text(string path, string value) =>
        new(StackMutationKind.Upsert, path, new StackResource(Encoding.UTF8.GetBytes(value)));
}
