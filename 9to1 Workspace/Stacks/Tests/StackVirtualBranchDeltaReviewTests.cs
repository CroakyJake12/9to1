using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackVirtualBranchDeltaReviewTests
{
    private sealed class LinuxDraftFactAttribute : FactAttribute
    {
        public LinuxDraftFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            : base(file, line)
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                Skip = "Exact borrowed source exclusion is only implemented for Linux x64.";
        }
    }

    private static readonly StackActor Owner = new("original-branch-author",
        new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute, StackCapability.CreateDomain });
    private const string ExactPath = "Virtual.cs";
    private const string OtherPath = "Other.cs";

    [LinuxDraftFact]
    public async Task Actual_authoring_owner_publishes_one_reviewed_working_row_and_rejects_other_authority()
    {
        var root = Environment.GetEnvironmentVariable("STACKS_BORROWED_TEST_ROOT") ?? Path.GetTempPath();
        var directory = Path.Combine(root, "9to1-branch-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStackProjectStore(directory);
            var writer = new StackEngine(store);
            var main = await writer.CreateProjectAsync(new("Owned branch save", StackStorageMode.Files, directory), Owner);
            await writer.ApplyChangeAsync(main.Id, Text(ExactPath, "main"), Owner);
            await writer.CreateCommitAsync(main.Id, "Keep Main", Owner);
            var branch = await writer.CreateBranchAsync(main.ProjectId, "Working", Owner);
            var other = await writer.CreateBranchAsync(main.ProjectId, "Do not touch", Owner);
            await writer.ApplyChangeAsync(branch.Id, Text(ExactPath, "owned baseline"), Owner);
            await writer.CreateCommitAsync(branch.Id, "Own this file", Owner);
            await writer.ApplyChangeAsync(other.Id, Text(ExactPath, "other branch"), Owner);
            var source = await writer.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Owner);
            var file = Assert.IsType<StackResource>(source.CopyEffectiveFile(ExactPath));
            var draft = await writer.CompareBorrowedVirtualTextDraftAsync(source, ExactPath,
                Hash(file.Content), Bytes("owned edit"), Owner);
            var approved = await writer.CheckOpenedOriginalBranchWriteBaselineAsync(draft, Owner);
            var before = Snapshot(directory);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.PublishReviewedOwnedBranchWorkingEditAsync(
                draft, approved, Owner, (_, _) => ValueTask.FromResult(false)));
            Assert.Equal(before, Snapshot(directory));

            var checks = 0;
            ValueTask<bool> Check(StackVirtualBranchDeltaReview current, CancellationToken _)
            {
                Assert.Equal(approved, current);
                checks++;
                return ValueTask.FromResult(true);
            }
            await Assert.ThrowsAsync<StackFailureException>(() => writer.PublishReviewedOwnedBranchWorkingEditAsync(
                draft, approved with { BranchId = other.Id }, Owner, Check));
            Assert.Equal(0, checks);
            Assert.Equal(before, Snapshot(directory));

            Assert.Equal(approved, await writer.PublishReviewedOwnedBranchWorkingEditAsync(draft, approved, Owner, Check));
            Assert.Equal(4, checks); // Admission, journal start, pre-staging, final actual publication.
            var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
            var roots = Path.Combine(directory, JsonFileStackProjectStore.RootsRelativePath);
            Assert.Equal(approved.ProjectedManifestSha256, Hash(await File.ReadAllBytesAsync(manifest)));
            Assert.Equal(approved.PreservedRootsSha256, Hash(await File.ReadAllBytesAsync(roots)));
            Assert.False(File.Exists(Path.Combine(directory, ExactPath)));
            var reopened = new StackEngine(new JsonFileStackProjectStore(directory));
            await reopened.OpenProjectAsync();
            Assert.Equal("owned edit", await ReadAsync(branch.Id));
            Assert.Equal("main", await ReadAsync(main.Id));
            Assert.Equal("other branch", await ReadAsync(other.Id));
            var after = Snapshot(directory);
            await Assert.ThrowsAsync<StackFailureException>(() => writer.PublishReviewedOwnedBranchWorkingEditAsync(
                draft, approved, Owner, Check));
            Assert.Equal(after, Snapshot(directory));

            async Task<string> ReadAsync(Guid domain)
            {
                var current = await reopened.ObserveBorrowedPersistedSourceAsync(main.ProjectId, domain, Owner);
                return Encoding.UTF8.GetString(Assert.IsType<StackResource>(current.CopyEffectiveFile(ExactPath)).Content);
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [LinuxDraftFact]
    public async Task Actual_branch_projection_proves_one_working_row_without_cascading_or_changing_physical_source()
    {
        var root = Environment.GetEnvironmentVariable("STACKS_BORROWED_TEST_ROOT") ?? Path.GetTempPath();
        var directory = Path.Combine(root, "9to1-branch-delta-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStackProjectStore(directory);
            var engine = new StackEngine(store);
            var main = await engine.CreateProjectAsync(new("Branch delta proof", StackStorageMode.Files, directory), Owner);
            await engine.ApplyChangeAsync(main.Id, Text(ExactPath, "main source"), Owner);
            await engine.CreateCommitAsync(main.Id, "Initial Main", Owner);
            var selected = await engine.CreateBranchAsync(main.ProjectId, "Selected", Owner);
            var sibling = await engine.CreateBranchAsync(main.ProjectId, "Sibling", Owner);
            await engine.ApplyChangeAsync(selected.Id, Text(ExactPath, "selected baseline"), Owner);
            await engine.ApplyChangeAsync(selected.Id, Text(OtherPath, "selected other path"), Owner);
            await engine.CreateCommitAsync(selected.Id, "Own the selected file and sibling path", Owner);
            var descendant = await engine.CreateDomainAsync(selected.Id, "Descendant", Owner);
            await engine.ApplyChangeAsync(sibling.Id, Text(ExactPath, "sibling same-name source"), Owner);
            var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
            var roots = Path.Combine(directory, JsonFileStackProjectStore.RootsRelativePath);

            async Task<StackVirtualTextDraft> FreezeAsync(Guid domain, string path, string next)
            {
                var source = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, domain, Owner);
                var selectedFile = Assert.IsType<StackResource>(source.CopyEffectiveFile(path));
                return await engine.CompareBorrowedVirtualTextDraftAsync(source, path,
                    Hash(selectedFile.Content), Bytes(next), Owner);
            }

            async Task<StackVirtualBranchDeltaReview> VerifyAsync(string baseline, string proposed)
            {
                var draft = await FreezeAsync(selected.Id, ExactPath, proposed);
                var before = Snapshot(directory);
                var proof = await engine.CompareBorrowedBranchDeltaAsync(draft, Owner);
                Assert.Equal(main.ProjectId, proof.ProjectId);
                Assert.Equal(selected.Id, proof.BranchId);
                Assert.Equal(draft.RevisionId, proof.RevisionId);
                Assert.Equal(draft.RevisionSequence, proof.RevisionSequence);
                Assert.Equal(ExactPath, proof.WorkingPath);
                Assert.Equal(Hash(Bytes(baseline)), proof.BeforeContentSha256);
                Assert.Equal(Hash(Bytes(proposed)), proof.AfterContentSha256);
                Assert.Equal(Hash(await File.ReadAllBytesAsync(manifest)), proof.OriginalManifestSha256);
                Assert.NotEqual(proof.OriginalManifestSha256, proof.ProjectedManifestSha256);
                Assert.Equal(Hash(await File.ReadAllBytesAsync(roots)), proof.PreservedRootsSha256);
                Assert.Equal(3, proof.UnchangedDomainCount);
                Assert.Equal(before, Snapshot(directory));
                Assert.False(File.Exists(Path.Combine(directory, ExactPath)));
                return proof;
            }

            // A new WorkingChanges row is proved structurally, but never published.
            _ = await VerifyAsync("selected baseline", "new working row");
            // Create a real existing working row deliberately as fixture input.
            await engine.ApplyChangeAsync(selected.Id, Text(ExactPath, "selected existing working"), Owner);
            _ = await VerifyAsync("selected existing working", "replace just the working bytes");
            Assert.Equal("main source", await ReadAsync(main.Id, ExactPath));
            Assert.Equal("sibling same-name source", await ReadAsync(sibling.Id, ExactPath));
            Assert.Equal("selected baseline", await ReadAsync(descendant.Id, ExactPath));
            Assert.Equal("selected existing working", await ReadAsync(selected.Id, ExactPath));
            Assert.Equal("selected other path", await ReadAsync(selected.Id, OtherPath));

            var mainDraft = await FreezeAsync(main.Id, ExactPath, "must not touch Main");
            var unchanged = Snapshot(directory);
            await RefuseAsync(mainDraft, "explicitly selected owned branch");
            Assert.Equal(unchanged, Snapshot(directory));

            var stale = await FreezeAsync(selected.Id, ExactPath, "must not replace newer selection");
            await engine.ApplyChangeAsync(selected.Id, Text(ExactPath, "newer real working state"), Owner);
            unchanged = Snapshot(directory);
            await RefuseAsync(stale, null);
            Assert.Equal(unchanged, Snapshot(directory));

            const string renamed = "Renamed.cs";
            await engine.ApplyChangeAsync(selected.Id, new(StackMutationKind.Rename, ExactPath, RenameTo: renamed), Owner);
            var pendingRename = await FreezeAsync(selected.Id, renamed, "must not combine rename and text edit");
            unchanged = Snapshot(directory);
            await RefuseAsync(pendingRename, "pending rename");
            Assert.Equal(unchanged, Snapshot(directory));

            async Task<string> ReadAsync(Guid domain, string path)
            {
                var source = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, domain, Owner);
                return Encoding.UTF8.GetString(Assert.IsType<StackResource>(source.CopyEffectiveFile(path)).Content);
            }
            async Task RefuseAsync(StackVirtualTextDraft draft, string? message)
            {
                var failure = await Assert.ThrowsAsync<StackFailureException>(() => engine.CompareBorrowedBranchDeltaAsync(draft, Owner));
                Assert.Equal(StackFailureCode.RevisionConflict, failure.Code);
                if (message is not null) Assert.Contains(message, failure.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [LinuxDraftFact]
    public async Task Opened_storage_preimage_rejects_borrowed_only_foreign_and_competing_original_without_publishing()
    {
        var root = Environment.GetEnvironmentVariable("STACKS_BORROWED_TEST_ROOT") ?? Path.GetTempPath();
        var directory = Path.Combine(root, "9to1-authoring-baseline-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStackProjectStore(directory);
            var original = new StackEngine(store);
            var main = await original.CreateProjectAsync(new("Exact original authoring preimage", StackStorageMode.Files, directory), Owner);
            var selected = await original.CreateBranchAsync(main.ProjectId, "Selected", Owner);
            var sibling = await original.CreateBranchAsync(main.ProjectId, "Sibling", Owner);
            await original.ApplyChangeAsync(selected.Id, Text(ExactPath, "selected branch baseline"), Owner);
            await original.CreateCommitAsync(selected.Id, "Own the exact file", Owner);

            // Borrowing from the same store does not open a second engine's original authoring state.
            var borrowedOnly = new StackEngine(store);
            var borrowedDraft = await FreezeAsync(borrowedOnly);
            var unchanged = Snapshot(directory);
            _ = await borrowedOnly.CompareBorrowedBranchDeltaAsync(borrowedDraft, Owner);
            await RefuseAsync(borrowedOnly, borrowedDraft, Owner, StackFailureCode.RevisionConflict, "must be opened and current");
            await RefuseAsync(original, borrowedDraft, Owner, StackFailureCode.RevisionConflict, "another project owner or actor");
            Assert.Equal(unchanged, Snapshot(directory));

            var first = await FreezeAsync(original);
            Assert.Equal(await original.CompareBorrowedBranchDeltaAsync(first, Owner),
                await original.CheckOpenedOriginalBranchWriteBaselineAsync(first, Owner));
            var foreign = Owner with { ActorId = "not-the-selected-actor" };
            await RefuseAsync(original, first, foreign, StackFailureCode.RevisionConflict, "another project owner or actor");
            var viewOnly = Owner with { Capabilities = new HashSet<StackCapability> { StackCapability.ViewSource } };
            await RefuseAsync(original, first, viewOnly, StackFailureCode.PermissionDenied, "not permitted to Contribute");
            Assert.Equal(unchanged, Snapshot(directory));

            // A genuine competing writer changes a sibling working row, leaving exact
            // selected bytes/head/sequence unchanged but invalidating the old raw pair.
            var competing = new StackEngine(new JsonFileStackProjectStore(directory));
            await competing.OpenProjectAsync();
            await competing.ApplyChangeAsync(sibling.Id, Text(OtherPath, "independent accepted working delta"), Owner);
            var newBorrow = await FreezeAsync(original);
            Assert.Equal(first.BaselineSha256, newBorrow.BaselineSha256);
            Assert.Equal(first.RevisionId, newBorrow.RevisionId);
            Assert.Equal(first.RevisionSequence, newBorrow.RevisionSequence);
            unchanged = Snapshot(directory);
            await RefuseAsync(original, first, Owner, StackFailureCode.RevisionConflict, null);
            _ = await original.CompareBorrowedBranchDeltaAsync(newBorrow, Owner);
            await RefuseAsync(original, newBorrow, Owner, StackFailureCode.RevisionConflict, "opened Stacks authoring baseline changed");
            Assert.Equal(unchanged, Snapshot(directory));

            await original.OpenProjectAsync();
            _ = await original.CheckOpenedOriginalBranchWriteBaselineAsync(newBorrow, Owner);
            Assert.Equal(unchanged, Snapshot(directory));

            // A disposable interrupted-journal input proves fail-closed behavior,
            // not successful or interrupted publication by this non-writing method.
            var partial = Path.Combine(directory, JsonFileStackProjectStore.OriginalJournalRelativePath, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(partial);
            unchanged = Snapshot(directory);
            await RefuseAsync(original, newBorrow, Owner, StackFailureCode.RecoveryStateUncertain, "did not settle");
            Assert.True(Directory.Exists(partial));
            Assert.Equal(unchanged, Snapshot(directory));
            Assert.False(File.Exists(Path.Combine(directory, ExactPath)));

            async Task<StackVirtualTextDraft> FreezeAsync(StackEngine engine)
            {
                var observed = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, selected.Id, Owner);
                var file = Assert.IsType<StackResource>(observed.CopyEffectiveFile(ExactPath));
                return await engine.CompareBorrowedVirtualTextDraftAsync(observed, ExactPath, Hash(file.Content),
                    Bytes("new exact draft"), Owner);
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static async Task RefuseAsync(StackEngine engine, StackVirtualTextDraft draft, StackActor actor,
        StackFailureCode code, string? text)
    {
        var rejected = await Assert.ThrowsAsync<StackFailureException>(
            () => engine.CheckOpenedOriginalBranchWriteBaselineAsync(draft, actor));
        Assert.Equal(code, rejected.Code);
        if (text is not null) Assert.Contains(text, rejected.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    private static StackMutation Text(string path, string value) => new(StackMutationKind.Upsert, path, new StackResource(Bytes(value)));
    private static string[] Snapshot(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.Ordinal).Select(path =>
            Path.GetRelativePath(directory, path) + ":" + Hash(File.ReadAllBytes(path))).ToArray();
}
