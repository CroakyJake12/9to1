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

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    private static StackMutation Text(string path, string value) => new(StackMutationKind.Upsert, path, new StackResource(Bytes(value)));
    private static string[] Snapshot(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.Ordinal).Select(path =>
            Path.GetRelativePath(directory, path) + ":" + Hash(File.ReadAllBytes(path))).ToArray();
}
