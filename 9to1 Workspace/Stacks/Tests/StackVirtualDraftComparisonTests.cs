using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackVirtualDraftComparisonTests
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

    private static readonly StackActor Own = new("contributor", new HashSet<StackCapability>
        { StackCapability.ViewSource, StackCapability.Contribute, StackCapability.CreateDomain });
    private static readonly StackActor ReadOnly = new(Own.ActorId, new HashSet<StackCapability> { StackCapability.ViewSource });
    private static readonly StackActor Another = Own with { ActorId = "a-different-contributor" };
    private const string FileName = "Virtual.cs";

    [LinuxDraftFact]
    public async Task Borrowed_prewrite_comparison_binds_exact_bytes_actor_branch_and_lineage_without_mutating_any_files()
    {
        var root = Environment.GetEnvironmentVariable("STACKS_BORROWED_TEST_ROOT") ?? Path.GetTempPath();
        var directory = Path.Combine(root, "9to1-virtual-draft-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStackProjectStore(directory);
            var engine = new StackEngine(store);
            var main = await engine.CreateProjectAsync(new("Draft proof", StackStorageMode.Files, directory), Own);
            await engine.ApplyChangeAsync(main.Id, Text("main"), Own);
            await engine.CreateCommitAsync(main.Id, "Initial main", Own);
            var branch = await engine.CreateBranchAsync(main.ProjectId, "Owned branch", Own);

            var inherited = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Own);
            var inheritedBefore = Snapshot(directory);
            await Refused(StackFailureCode.RevisionConflict,
                () => engine.CompareBorrowedVirtualTextDraftAsync(inherited, FileName, Hash("main"), Bytes("proposed"), Own),
                "ancestor");
            Assert.Equal(inheritedBefore, Snapshot(directory));

            await engine.ApplyChangeAsync(branch.Id, Text("branch"), Own);
            await engine.CreateCommitAsync(branch.Id, "Branch ownership", Own);
            var branchView = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Own);
            var before = Snapshot(directory);
            var mutableDraft = Bytes("draft kept exactly\r\n");
            var originalDraft = mutableDraft.ToArray();
            var comparison = engine.CompareBorrowedVirtualTextDraftAsync(branchView, FileName, Hash("branch"), mutableDraft, Own);
            Array.Fill(mutableDraft, (byte)'!');
            var draft = await comparison;
            Assert.Equal(main.ProjectId, draft.ProjectId);
            Assert.Equal(branch.Id, draft.DomainId);
            Assert.Equal(branchView.RevisionId, draft.RevisionId);
            Assert.Equal(branchView.RevisionSequence, draft.RevisionSequence);
            Assert.Equal(FileName, draft.Path);
            Assert.Equal(Hash("branch"), draft.BaselineSha256);
            Assert.Equal(Hash("draft kept exactly\r\n"), draft.DraftSha256);
            Assert.Equal(originalDraft, draft.DraftBytes.ToArray());
            Assert.Equal(StackVisibility.Private, draft.Visibility);
            await engine.RevalidateBorrowedVirtualTextDraftAsync(draft, Own);

            var stockAuthorReceipt = await store.LoadOriginalAsync();
            var freshBorrowedReceipt = await store.LoadBorrowedOriginalAsync();
            await Refused(StackFailureCode.RevisionConflict,
                () => store.ValidateBorrowedOriginalRevisionPairAsync(freshBorrowedReceipt.Revision, stockAuthorReceipt.Revision),
                "same borrowed source");

            await Refused(StackFailureCode.RevisionConflict, () => engine.RevalidateBorrowedVirtualTextDraftAsync(draft, Another), "another");
            await Refused(StackFailureCode.PermissionDenied, () => engine.RevalidateBorrowedVirtualTextDraftAsync(draft, ReadOnly));
            var foreignOwner = new StackEngine(new JsonFileStackProjectStore(directory));
            await Refused(StackFailureCode.RevisionConflict, () => foreignOwner.RevalidateBorrowedVirtualTextDraftAsync(draft, Own));
            await Refused(StackFailureCode.InvalidPath, () => engine.CompareBorrowedVirtualTextDraftAsync(
                branchView, "virtual.cs", Hash("branch"), originalDraft, Own));
            await Refused(StackFailureCode.RevisionConflict, () => engine.CompareBorrowedVirtualTextDraftAsync(
                branchView, FileName, Hash("main"), originalDraft, Own), "bytes");
            await Refused(StackFailureCode.CapabilityUnavailable, () => engine.CompareBorrowedVirtualTextDraftAsync(
                branchView, FileName, Hash("branch"), new byte[] { 0 }, Own));
            Assert.False(File.Exists(Path.Combine(directory, FileName)));
            Assert.Equal(before, Snapshot(directory));

            // Working bytes can change without changing the branch head or revision sequence.
            await engine.ApplyChangeAsync(branch.Id, Text("new uncommitted bytes"), Own);
            var newWorking = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Own);
            Assert.Equal(branchView.RevisionId, newWorking.RevisionId);
            Assert.Equal(branchView.RevisionSequence, newWorking.RevisionSequence);
            var changed = Snapshot(directory);
            await Refused(StackFailureCode.RevisionConflict, () => engine.RevalidateBorrowedVirtualTextDraftAsync(draft, Own));
            Assert.Equal(changed, Snapshot(directory));

            await engine.ApplyChangeAsync(main.Id, Text("unreconciled upstream"), Own);
            var upstream = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Own);
            var beforeUpstream = Snapshot(directory);
            await Refused(StackFailureCode.RevisionConflict, () => engine.CompareBorrowedVirtualTextDraftAsync(
                upstream, FileName, Hash("new uncommitted bytes"), originalDraft, Own), "ancestor");
            Assert.Equal(beforeUpstream, Snapshot(directory));

            await engine.CreateCommitAsync(main.Id, "Actual conflicting upstream commit", Own);
            _ = await engine.GetEffectiveTreeAsync(branch.Id, Own);
            Assert.Contains(await engine.GetConflictsAsync(branch.Id, Own), conflict => !conflict.IsResolved && conflict.Path == FileName);
            var conflicted = await engine.ObserveBorrowedPersistedSourceAsync(main.ProjectId, branch.Id, Own);
            var beforeConflict = Snapshot(directory);
            await Refused(StackFailureCode.ConflictUnresolved, () => engine.CompareBorrowedVirtualTextDraftAsync(
                conflicted, FileName, Hash("new uncommitted bytes"), originalDraft, Own));
            Assert.False(File.Exists(Path.Combine(directory, FileName)));
            Assert.Equal(beforeConflict, Snapshot(directory));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static async Task Refused(StackFailureCode expected, Func<Task> operation, string? reason = null)
    {
        var failure = await Assert.ThrowsAsync<StackFailureException>(operation);
        Assert.Equal(expected, failure.Code);
        if (reason is not null) Assert.Contains(reason, failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Bytes(value)));
    private static StackMutation Text(string value) => new(StackMutationKind.Upsert, FileName, new StackResource(Bytes(value)));

    private static string[] Snapshot(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.Ordinal).Select(path =>
            Path.GetRelativePath(directory, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
}
