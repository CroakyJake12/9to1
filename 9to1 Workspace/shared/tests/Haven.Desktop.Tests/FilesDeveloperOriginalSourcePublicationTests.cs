using System.Diagnostics;
using System.Collections.Immutable;
using Haven.Application.Games;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Haven.Desktop.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Infrastructure;
using HavenOS.Apps.Dev;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using HomePermissionRequest = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest;

namespace Haven.Desktop.Tests;

/// <summary>
/// Genuine Linux Home/Files/manual-publication controls. The maintained DI graph supplies the
/// actual Home broker, Files issuer, capture kernel, final-fence validator and atomic writer.
/// Each source READ and CREATE/EDIT WRITE receives a separate real Home decision. Fixture file IO
/// seeds pre-existing inputs or observes external interference; successful publication never uses
/// a test source, admission, fence or replacement writer. These are dependency tests, not Build/Sites
/// UI acceptance. Windows and deterministic interruption during anonymous staging remain separate
/// allocation requirements: no such pause/cleanup-fault seam is exposed by these production APIs.
/// </summary>
public sealed partial class FilesDeveloperOriginalSourcePublicationTests
{
    [Fact]
    public void Native_permission_settings_construct_with_valid_lengths()
    {
        using var scene = new Haven.Desktop.Views.Pages.Settings.SettingsHavenScene();
        scene.NavigateTo("permissions");
        Assert.Equal("permissions", scene.ActiveSection);
        Assert.NotNull(scene.FilePermissionSelect);
        Assert.NotNull(scene.SavePermissionsButton);
    }

    private const string Target = "site.project.json";
    private const string Reviewed = "{\"source\":\"reviewed\",\"revision\":1}\n";

    public static bool UsesLinuxManualApprovalFixture => OperatingSystem.IsLinux();

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Exact_file_read_target_holds_metadata_without_following_aliases_or_accepting_changed_file()
    {
        await using var rig = await Rig.CreateAsync();
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "nested")).FullName;
        var file = Path.Combine(nested, "synthetic.cui");
        const string source = "synthetic source";
        await File.WriteAllTextAsync(file, source, rig.Token);
        File.CreateSymbolicLink(Path.Combine(nested, "alias.cui"), file);
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));

        var alias = Assert.IsType<DeveloperProjectExactFileReadTargetResult.Refused>(
            await rig.Keep(root.PrepareExactFileReadTargetAsync("nested/alias.cui", rig.Token)));
        Assert.Equal(DeveloperProjectExactFileTargetRefusal.UnavailableFile, alias.Reason);
        var directory = Assert.IsType<DeveloperProjectExactFileReadTargetResult.Refused>(
            await rig.Keep(root.PrepareExactFileReadTargetAsync("nested", rig.Token)));
        Assert.Equal(DeveloperProjectExactFileTargetRefusal.UnavailableFile, directory.Reason);
        var exact = Assert.IsType<DeveloperProjectExactFileReadTargetResult.Prepared>(
            await rig.Keep(root.PrepareExactFileReadTargetAsync("nested/synthetic.cui", rig.Token))).Target;
        Assert.Equal("nested/synthetic.cui", exact.RelativePath);
        Assert.Equal((long)Encoding.UTF8.GetByteCount(source), exact.ObservedSizeBytes);
        var native = Assert.IsAssignableFrom<IDeveloperProjectOriginalExactFileReadTargetAuthority>(rig.Kernel);
        Assert.True(native.IsIssuedOriginalExactFileReadTarget(root, selection, read, exact));
        Assert.True(await rig.Keep(native.RevalidateOriginalExactFileReadTargetAsync(root, selection, read, exact, rig.Token)));
        var copy = new SelfReportedFileTarget(exact.RelativePath, exact.ObservedSizeBytes);
        Assert.False(native.IsIssuedOriginalExactFileReadTarget(root, selection, read, copy));
        await rig.RefusesAsync(() => native.RevalidateOriginalExactFileReadTargetAsync(root, selection, read, copy, rig.Token));
        Assert.False(copy.SelfCheckCalled);

        var competing = Assert.IsType<DeveloperProjectExactFileReadTargetResult.Refused>(
            await rig.Keep(root.PrepareExactFileReadTargetAsync("seed.txt", rig.Token)));
        Assert.Equal(DeveloperProjectExactFileTargetRefusal.AnotherTargetHeld, competing.Reason);
        await File.AppendAllTextAsync(file, "\nchanged", rig.Token);
        Assert.False(await rig.Keep(native.RevalidateOriginalExactFileReadTargetAsync(root, selection, read, exact, rig.Token)));
        await rig.Keep(root.DisposeAsync().AsTask());
        Assert.False(native.IsIssuedOriginalExactFileReadTarget(root, selection, read, exact));
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Exact_file_read_target_cannot_use_the_active_home_read_of_a_different_project()
    {
        await using var rig = await Rig.CreateAsync();
        var different = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "different-project")).FullName;
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var other = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, different, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;

        await rig.RefusesAsync(() => rig.Selections.CaptureOriginalExistingRootReadAsync(other, read, rig.Token));
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));
        var allowed = Assert.IsType<DeveloperProjectExactFileReadTargetResult.Prepared>(
            await rig.Keep(root.PrepareExactFileReadTargetAsync("seed.txt", rig.Token)));
        var native = Assert.IsAssignableFrom<IDeveloperProjectOriginalExactFileReadTargetAuthority>(rig.Kernel);
        Assert.False(native.IsIssuedOriginalExactFileReadTarget(root, other, read, allowed.Target));
        await rig.RefusesAsync(() => native.RevalidateOriginalExactFileReadTargetAsync(root, other, read, allowed.Target, rig.Token));
        Assert.True(await rig.Keep(native.RevalidateOriginalExactFileReadTargetAsync(root, selection, read, allowed.Target, rig.Token)));
    }

    private sealed class SelfReportedFileTarget(string path, long size) : IDeveloperProjectOriginalExactFileReadTarget
    {
        public string RelativePath => path;
        public long ObservedSizeBytes => size;
        public bool SelfCheckCalled { get; private set; }
        public Task<bool> IsOriginalVersionCurrentAsync(CancellationToken cancellationToken)
        {
            SelfCheckCalled = true;
            return Task.FromResult(true);
        }
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Existing_root_directory_pages_prove_order_and_show_symlinks_unavailable()
    {
        await using var rig = await Rig.CreateAsync();
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "nested")).FullName;
        for (var index = 0; index < 104; index++)
            await File.WriteAllTextAsync(Path.Combine(nested, $"entry-{index:000}.cui"), "unread script bytes", rig.Token);
        Directory.CreateDirectory(Path.Combine(nested, "zz-safe-folder"));
        Directory.CreateSymbolicLink(Path.Combine(nested, "zz-unsafe-link"), rig.ProjectRoot);
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));

        var start = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("", null, rig.Token)));
        Assert.Contains(start.Entries, item => item.Name == "nested" && item.Kind == DeveloperProjectDirectoryMetadataKind.Directory);
        var first = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", null, rig.Token)));
        Assert.Equal(100, first.Entries.Count);
        Assert.NotNull(first.Next);
        var last = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", first.Next, rig.Token)));
        Assert.Null(last.Next);
        Assert.Equal(6, last.Entries.Count);
        Assert.Equal(Enumerable.Range(0, 104).Select(index => $"entry-{index:000}.cui"),
            first.Entries.Concat(last.Entries).Where(item => item.Kind == DeveloperProjectDirectoryMetadataKind.File).Select(item => item.Name));
        Assert.Contains(last.Entries, item => item.Name == "zz-safe-folder" && item.Kind == DeveloperProjectDirectoryMetadataKind.Directory);
        Assert.Contains(last.Entries, item => item.Name == "zz-unsafe-link" && item.Kind == DeveloperProjectDirectoryMetadataKind.Unavailable);
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Existing_root_directory_pages_browse_past_previous_count_limit_without_reading_large_binary()
    {
        await using var rig = await Rig.CreateAsync();
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "many")).FullName;
        for (var index = 4100; index >= 0; index--)
            using (File.Create(Path.Combine(nested, $"entry-{index:0000}.cui"))) { }
        var large = Path.Combine(nested, "zz-package.nupkg");
        await using (var binary = File.OpenWrite(large))
            binary.SetLength(DeveloperProjectSetupIntent.MaximumFileBytes + 1024L);
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));

        IDeveloperProjectDirectoryMetadataCursor? cursor = null;
        var total = 0;
        do
        {
            var page = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("many", cursor, rig.Token)));
            Assert.InRange(page.Entries.Count, 1, 100);
            foreach (var entry in page.Entries)
            {
                Assert.Equal(DeveloperProjectDirectoryMetadataKind.File, entry.Kind);
                Assert.Equal(total == 4101 ? "zz-package.nupkg" : $"entry-{total:0000}.cui", entry.Name);
                total++;
            }
            cursor = page.Next;
        } while (cursor is not null);
        Assert.Equal(4102, total);
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Existing_root_directory_pages_refuse_wrong_folder_replayed_and_changed_cursors()
    {
        await using var rig = await Rig.CreateAsync();
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "nested")).FullName;
        for (var index = 0; index < 103; index++)
            await File.WriteAllTextAsync(Path.Combine(nested, $"entry-{index:000}.cui"), "synthetic", rig.Token);
        Directory.CreateSymbolicLink(Path.Combine(rig.ProjectRoot, "alias"), nested);
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));

        await rig.RefusesAsync(() => root.ReadDirectoryMetadataPageAsync("../", null, rig.Token));
        var first = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", null, rig.Token)));
        Assert.NotNull(first.Next);
        AssertRefusedDirectoryPage(DeveloperProjectDirectoryMetadataRefusal.InvalidCursor,
            await rig.Keep(root.ReadDirectoryMetadataPageAsync("", first.Next, rig.Token)));
        var last = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", first.Next, rig.Token)));
        Assert.Equal(3, last.Entries.Count);
        AssertRefusedDirectoryPage(DeveloperProjectDirectoryMetadataRefusal.InvalidCursor,
            await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", first.Next, rig.Token)));
        var second = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", null, rig.Token)));
        Assert.NotNull(second.Next);
        await File.WriteAllTextAsync(Path.Combine(nested, "ordinary-new-entry.cui"), "synthetic", rig.Token);
        AssertRefusedDirectoryPage(DeveloperProjectDirectoryMetadataRefusal.FolderChanged,
            await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", second.Next, rig.Token)));
        AssertRefusedDirectoryPage(DeveloperProjectDirectoryMetadataRefusal.UnavailableFolder,
            await rig.Keep(root.ReadDirectoryMetadataPageAsync("alias", null, rig.Token)));

        // The same active root/READ can refresh and then close, with no deferred fault.
        await rig.Keep(root.RevalidateOriginalAsync(rig.Token));
        var fresh = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", null, rig.Token)));
        Assert.NotNull(fresh.Next);
        var tail = ObservedDirectoryPage(await rig.Keep(root.ReadDirectoryMetadataPageAsync("nested", fresh.Next, rig.Token)));
        Assert.Contains(tail.Entries, item => item.Name == "ordinary-new-entry.cui");
        Assert.Null(tail.Next);
        await rig.Keep(root.DisposeAsync().AsTask());
        await rig.Keep(read.DisposeAsync().AsTask());
    }

    private static DeveloperProjectDirectoryMetadataPage ObservedDirectoryPage(DeveloperProjectDirectoryMetadataResult result) =>
        Assert.IsType<DeveloperProjectDirectoryMetadataResult.Observed>(result).Page;

    private static void AssertRefusedDirectoryPage(DeveloperProjectDirectoryMetadataRefusal reason,
        DeveloperProjectDirectoryMetadataResult result) =>
        Assert.Equal(reason, Assert.IsType<DeveloperProjectDirectoryMetadataResult.Refused>(result).Reason);

    private sealed class OriginalBindingPersistedFault(int revision) : IHomePersistedWriteObserver
    {
        internal IOException ExactCause { get; } = new("Original bind checkpoint " + revision + " committed before observation fault.");
        internal string? OriginalRoot { get; set; }
        private string? _movedRoot;

        public Task OnPersistedWriteAsync(string recordId, long actualRecordRevision, CancellationToken cancellationToken)
        {
            if (!recordId.StartsWith("home.dev-project-setup:", StringComparison.Ordinal) ||
                actualRecordRevision != Math.Abs(revision)) return Task.CompletedTask;
            if (revision >= 0) return Task.FromException(ExactCause);
            var root = OriginalRoot ?? throw new InvalidOperationException("Expected an isolated physical root to replace.");
            _movedRoot = root + "-held-original";
            Directory.Move(root, _movedRoot);
            Directory.CreateDirectory(root);
            return Task.CompletedTask;
        }

        internal void RestorePhysicalControl()
        {
            if (_movedRoot is not { } held || OriginalRoot is not { } root) return;
            Directory.Delete(root); // only the empty replacement this disposable fixture created
            Directory.Move(held, root);
            _movedRoot = null;
        }
    }

    private sealed class OriginalLargeSectionReviewFixtureResolver : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
    {
        internal HomeDeveloperLargeSourceWriteReview? Original { get; set; }
        public string ResourceKind => "dev.project.file-section";
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) => Original?.TryGet(appId, actionId);
        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string action, ResourceScope scope) => Original?.IsIssuedOriginalWrite(context, actor, action, scope) == true;
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope,
            CancellationToken token) => ValueTask.FromResult(new ResourceAccessDecision(false, "FIXTURE_ORIGINAL_ONLY",
                actor.ActorId, scope.Revision, actor.OrganisationId));
        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token) =>
            Original?.EvaluateOriginalWriteAsync(context, actor, action, scope, token) ?? EvaluateAsync(actor, action, scope, token);
    }

    [Theory(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real section edit requires Linux native review.")]
    [InlineData("decline")]
    [InlineData("approve")]
    [InlineData("stale")]
    public async Task Large_selected_source_changes_only_the_reviewed_bytes_after_an_independent_home_write(string outcome)
    {
        var approve = outcome == "approve";
        var channel = new OriginalLargeSectionReviewFixtureResolver();
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true, largeSectionReview: channel);
        var token = rig.Token;
        const string prefix = "immutable prefix\n";
        const string before = "old é text\r\n";
        const string after = "new 🎮 text\r\nsecond line\r\n";
        var suffix = new string('z', 4 * 1024 * 1024 + 257) + "\nuntouched tail\n";
        var target = Path.Combine(rig.ProjectRoot, "large.txt");
        await File.WriteAllTextAsync(target, prefix + before + suffix, token);
        var original = SHA256.HashData(await File.ReadAllBytesAsync(target, token));
        var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, rig.Saved, token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
        var metaPending = rig.Keep(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection, descriptor, token,
            (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(metaPending, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, HomeApprovalChoice.Accept);
        await using var meta = await metaPending;
        var product = await rig.Keep(rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(selection, descriptor, meta, token));
        await using var readSource = Assert.IsAssignableFrom<IFilesOriginalRegisteredSelectedFileRead>(product);
        var valid = await rig.Keep(readSource.PrepareFileAsync("large.txt", token));
        var contentPending = rig.Keep(rig.Reads.AcquireExactRegisteredFileContentAsync(valid, token,
            (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(contentPending, HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction, HomeApprovalChoice.Accept);
        await using var content = await contentPending;
        var native = Assert.IsAssignableFrom<IOriginalLargeSourceSectionPublisher>(
            rig.Graph.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>());
        var write = new HomeDeveloperLargeSourceWriteReview(rig.Home.StateStore, rig.Home.Profiles, rig.Home.Broker, rig.Reads,
            () => rig.Selections, () => native);
        channel.Original = write;
        var request = new DeveloperLargeSourceSectionEdit(Encoding.UTF8.GetByteCount(prefix), before, after);
        var review = await rig.Keep(readSource.PrepareLargeSectionReviewAsync(valid, content, request, token));
        Assert.Equal(Convert.ToHexString(original).ToLowerInvariant(), review.OriginalSha256);
        Assert.Equal(original, SHA256.HashData(await File.ReadAllBytesAsync(target, token)));
        var run = rig.Keep(write.ReviewAndApplyAsync(valid, content, review, (_, _) => Task.CompletedTask, token));
        var pending = await rig.ObservePendingAsync(run, HomeDeveloperLargeSourceWriteReview.Action);
        Assert.Contains("large.txt", pending.Impact.ChangePreview);
        Assert.Contains($"bytes {request.Offset + 1:N0}–{request.Offset + Encoding.UTF8.GetByteCount(before):N0}",
            pending.Impact.ChangePreview);

        Assert.Equal(original, SHA256.HashData(await File.ReadAllBytesAsync(target, token)));
        if (outcome == "stale")
        {
            // Competing real write while the original author is reviewing.
            // The exact pinned old range must never overwrite this version.
            const string external = "externally changed";
            await File.WriteAllTextAsync(target, prefix + external + suffix, token);
            await rig.DecideNextAsync(run, HomeDeveloperLargeSourceWriteReview.Action, HomeApprovalChoice.Accept);
            var error = await Assert.ThrowsAsync<DeveloperOriginalLargeSourceChangedException>(async () => await run);
            rig.Expect(error);
            Assert.Equal(prefix + external + suffix, await File.ReadAllTextAsync(target, token));
            Assert.Empty(Directory.EnumerateFiles(rig.ProjectRoot, ".haven-section-recovery-*"));
            var refused = await rig.Home.Broker.GetAuthorizationAsync(pending.RequestId, token);
            Assert.Equal(HomePermissionRequestState.Cancelled, refused.State);
            Assert.Equal("DEV_LARGE_SECTION_STALE", refused.Code);
            return;
        }
        await rig.DecideNextAsync(run, HomeDeveloperLargeSourceWriteReview.Action,
            approve ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline);
        Assert.Equal(approve ? review.ReplacementSha256 : null, await run);
        Assert.Equal(prefix + (approve ? after : before) + suffix, await File.ReadAllTextAsync(target, token));
        Assert.Empty(Directory.EnumerateFiles(rig.ProjectRoot, ".haven-section-recovery-*"));
        Assert.Equal(approve ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Denied,
            (await rig.Home.Broker.GetAuthorizationAsync(pending.RequestId, token)).State);
    }

    // Deferred genuine Home resolver only in this isolated fixture. Policy lookup
    // does not broaden any installed Home action or use an injected successful decision.
    private sealed class RootFolderReviewFixtureResolver(bool bindsDirectory = false, bool stagesWorkspace = false)
        : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
    {
        internal IOriginalCanonicalWriteResolver? Owner { get; set; }
        public string ResourceKind => stagesWorkspace ? HomeDeveloperRootWorkspaceReviewSource.Kind :
            bindsDirectory ? HomeDeveloperRootBindingReviewSource.Kind : HomeDeveloperRootFolderReviewSource.Kind;
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) => (Owner as IHomeActionPolicySource)?.TryGet(appId, actionId);
        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
            ResourceScope scope, CancellationToken token) => Owner?.EvaluateAsync(actor, actionId, scope, token)
                ?? ValueTask.FromResult(new ResourceAccessDecision(false, "UNAVAILABLE", actor.ActorId,
                    scope.Revision, actor.OrganisationId));
        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope) => Owner?.IsIssuedOriginalWrite(context, actor, actionId, scope) == true;
        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken token) =>
            Owner?.EvaluateOriginalWriteAsync(context, actor, actionId, scope, token)
                ?? ValueTask.FromResult(new ResourceAccessDecision(false, "UNAVAILABLE", actor.ActorId,
                    scope.Revision, actor.OrganisationId));
    }

    [LinuxPublicationFact]
    public async Task Ordinary_large_folder_registration_waits_for_the_exact_marker_then_reopens_native_pages()
    {
        HomeDeveloperNativeRootRegistration? original = null;
        var channels = HomeDeveloperNativeRootRegistration.CreateOriginalReviewChannels(() => original);
        var sectionChannel = new OriginalLargeSectionReviewFixtureResolver();
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true,
            enableActualProjectSetup: true, rootActivationChannels: channels, largeSectionReview: sectionChannel);
        var token = rig.Token;
        var source = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName, "new-large-project")).FullName;
        var binary = Path.Combine(source, "untouched.nupkg");
        await using (var file = File.Create(binary)) file.SetLength(4 * 1024 * 1024 + 127);
        var binaryPin = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(binary, token)));
        const string sectionPrefix = "unmodified prefix\n";
        const string sectionBefore = "old é text\r\n";
        const string sectionAfter = "new 🎮 text\r\n";
        var sectionTail = new string('k', 4 * 1024 * 1024 + 129) + "\nfinal line\n";
        var sectionPath = Path.Combine(source, "large.txt");
        await File.WriteAllTextAsync(sectionPath, sectionPrefix + sectionBefore + sectionTail, token);
        var nested = Directory.CreateDirectory(Path.Combine(source, "files")).FullName;
        for (var index = 0; index < 104; index++)
            await File.WriteAllTextAsync(Path.Combine(nested, $"part-{index:000}.txt"), "original text", token);
        var files = rig.Graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
        var cfg = (await rig.Graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var journal = rig.Graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
        var native = Assert.IsType<WorkspaceToolService>(rig.Graph.GetRequiredService<IWorkspaceToolService>());
        original = new(rig.Home, journal, rig.Selections, rig.Reads, files, rig.SavedStore,
            native.CreateOriginalRootWorkspaceStageOwner(() => rig.SavedStore, () => files));
        var adapter = new DeveloperManualProjectEntryAdapter(rig.Selections, rig.Reads, files, journal,
            rig.Graph.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
            rig.Graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), rig.SavedStore,
            (_, _) => Task.CompletedTask, nativeLargeRegistration: original);
        var run = rig.Keep(adapter.RegisterExistingFolderAsync(cfg.Configuration.StoreId,
            cfg.Configuration.AppFolders["write"].Value, source, token));
        await rig.DecideNextAsync(run, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(run, HomeDeveloperRootFolderReviewSource.Action, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(run, HomeDeveloperRootBindingReviewSource.Action, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(run, HomeDeveloperRootWorkspaceReviewSource.Action, HomeApprovalChoice.Accept);
        var final = await rig.ObservePendingAsync(run, HomeDeveloperProjectSetupJournal.RootPublicationAction);
        Assert.Single((await rig.SavedStore.ListAsync(token)).Value!);
        var mappingBefore = await new VersionedJsonStateStore<FilesWorkspaceDirectoryResolver.BindingState>(
            rig.SavedRegistryPath, 1, () => throw new InvalidOperationException("The actual mapping must already exist.")).ReadExistingAsync(token);
        var staged = Assert.Single(mappingBefore.RootOnlyStagedBindings!);
        Assert.Null(await journal.ReadProjectPublicationAsync(staged.ProjectId, token));
        Assert.False((await cfg.Directories.ResolveProfileAsync(staged.ProfileId, "dev.project." + staged.ProjectId.ToString("N"), token)).IsSuccess);
        await rig.DecideNextAsync(run, HomeDeveloperProjectSetupJournal.RootPublicationAction, HomeApprovalChoice.Accept);
        var reference = await run;
        Assert.Equal(staged.ProjectId, reference.ProjectId);
        Assert.Equal(HomePermissionRequestState.Succeeded, (await rig.Home.Broker.GetAuthorizationAsync(final.RequestId, token)).State);
        var active = Assert.IsType<DeveloperRootPublication>(await journal.ReadWorkspacePublicationAsync(reference.WorkspaceId, token));
        Assert.Equal(source, active.CanonicalRoot);
        var cold = new FileDeveloperWorkspaceStore(Path.GetDirectoryName(rig.SavedStore.OriginalWorkspaceMetadataDirectory)!, () => journal);
        var reopened = (await cold.GetAsync(reference.WorkspaceId, token)).Value!;
        var resolved = new DeveloperResolvedProject(reference, reopened, Assert.Single(reopened.Projects), Assert.Single(reopened.Roots), null);
        var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, resolved, token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
        var readPending = rig.Keep(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection, descriptor, token,
            (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(readPending, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, HomeApprovalChoice.Accept);
        await using var read = await readPending;
        await using var browser = await rig.Keep(rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(selection, descriptor, read, token));
        var page = ObservedDirectoryPage(await rig.Keep(browser.ReadPageAsync("files", null, token)));
        Assert.Equal(100, page.Entries.Count);
        var remainder = ObservedDirectoryPage(await rig.Keep(browser.ReadPageAsync("files", page.Next, token)));
        Assert.Equal(4, remainder.Entries.Count);

        // After cold lookup through the real marker, require a separate exact file read
        // and a fresh original Home write. Root setup granting neither beforehand is essential.
        var selectedRead = Assert.IsAssignableFrom<IFilesOriginalRegisteredSelectedFileRead>(browser);
        var selected = await rig.Keep(selectedRead.PrepareFileAsync("large.txt", token));
        var contentPending = rig.Keep(rig.Reads.AcquireExactRegisteredFileContentAsync(selected, token,
            (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(contentPending, HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction, HomeApprovalChoice.Accept);
        await using var content = await contentPending;
        var publisher = Assert.IsAssignableFrom<IOriginalLargeSourceSectionPublisher>(
            rig.Graph.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>());
        var edit = new HomeDeveloperLargeSourceWriteReview(rig.Home.StateStore, rig.Home.Profiles, rig.Home.Broker, rig.Reads,
            () => rig.Selections, () => publisher);
        sectionChannel.Original = edit;
        var proposal = new DeveloperLargeSourceSectionEdit(Encoding.UTF8.GetByteCount(sectionPrefix), sectionBefore, sectionAfter);
        var reviewed = await rig.Keep(selectedRead.PrepareLargeSectionReviewAsync(selected, content, proposal, token));
        var saving = rig.Keep(edit.ReviewAndApplyAsync(selected, content, reviewed, (_, _) => Task.CompletedTask, token));
        await rig.ObservePendingAsync(saving, HomeDeveloperLargeSourceWriteReview.Action);
        Assert.Equal(sectionPrefix + sectionBefore + sectionTail, await File.ReadAllTextAsync(sectionPath, token));
        await rig.DecideNextAsync(saving, HomeDeveloperLargeSourceWriteReview.Action, HomeApprovalChoice.Accept);
        Assert.Equal(reviewed.ReplacementSha256, await saving);
        Assert.Equal(sectionPrefix + sectionAfter + sectionTail, await File.ReadAllTextAsync(sectionPath, token));
        Assert.Empty(Directory.EnumerateFiles(source, ".haven-section-recovery-*"));
        Assert.Equal(binaryPin, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(binary, token))));
    }

    [Theory(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    [InlineData(false, false, null, 0, false)]
    [InlineData(true, true, null, 0, false)]
    [InlineData(true, false, false, 0, false)]
    [InlineData(true, false, true, 0, false)]
    [InlineData(true, false, true, 0, true)]
    [InlineData(true, false, null, 0, false)]
    [InlineData(true, false, true, 4, false)]
    [InlineData(true, false, true, 5, false)]
    [InlineData(true, false, true, -4, false)]
    public async Task Oversized_existing_project_records_recoverable_root_only_attempt_without_any_registration(
        bool approveFolderStep, bool stopAfterAdmission, bool? approveDirectoryBinding, int bindFaultRevision, bool approveWorkspace)
    {
        var deferred = new RootFolderReviewFixtureResolver();
        var deferredBinding = new RootFolderReviewFixtureResolver(bindsDirectory: true);
        var deferredWorkspace = new RootFolderReviewFixtureResolver(stagesWorkspace: true);
        var fault = bindFaultRevision == 0 ? null : new OriginalBindingPersistedFault(bindFaultRevision);
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true,
            enableActualProjectSetup: true, rootFolderReview: deferred, rootBindingReview: deferredBinding,
            persistedObserver: fault, rootWorkspaceReview: deferredWorkspace);
        var token = rig.Token;
        var directory = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName, "unregistered-project")).FullName;
        for (var index = 0; index < 104; index++)
            await File.WriteAllTextAsync(Path.Combine(directory, $"entry-{index:000}.cui"), "original source", token);
        var names = Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal).ToArray();
        if (fault is not null) fault.OriginalRoot = directory;
        var files = rig.Graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
        var workspace = (await rig.Graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var destination = await rig.Keep(files.CaptureOriginalDestinationAsync(workspace.Configuration.StoreId,
            workspace.Configuration.AppFolders["write"], token));
        var selected = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(workspace.Configuration.StoreId, directory, token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selected, token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await using var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selected, read, token));
        var registration = await rig.Keep(files.PrepareOriginalRootRegistrationSelectionAsync(destination, selected, read, root,
            "Existing test project", token));
        var actor = (await rig.Home.Profiles.GetCurrentAsync(token))!;
        var observed = await rig.Keep(files.ObserveCurrentOriginalRootRegistrationAsync(registration, actor, token));
        Assert.True(files.IsIssuedOriginalRootRegistration(registration));
        Assert.Same(root, observed.RootWitness);
        Assert.Same(read, observed.ReadAdmission);
        Assert.Equal(DeveloperProjectSetupMode.RegisterExistingRootOnly, observed.Intent.Mode);
        Assert.Equal(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1, observed.NativeRootIdentity.Algorithm);
        Assert.Equal(4, observed.Intent.Steps.Length);
        Assert.Empty(observed.Intent.Files);
        Assert.Empty(observed.Intent.Folders);
        Assert.Equal(directory, observed.Intent.OriginalExistingProjectRoot);

        var journal = rig.Graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
        var preparator = new HomeDeveloperRootOnlyPreparatoryOwner(journal, rig.Home.Profiles, rig.Selections, rig.Reads, files);
        var actualAttempt = await rig.Keep(preparator.PrepareOriginalAsync(registration, token));
        var ready = actualAttempt.Preparation;
        var original = actualAttempt.Original;
        await rig.Keep(journal.ValidateOriginalRootOnlyReviewReadinessAsync(ready, original, token));
        Assert.Same(observed.Intent, ready.Intent);
        Assert.Null(await journal.ReadCheckpointAsync(ready.Intent.SetupId, actor, token));
        var checkpoint = await rig.Keep(journal.RecordOriginalRootOnlyAttemptAsync(ready, original, token));
        Assert.Equal(1L, checkpoint.Revision);
        Assert.Equal(ready.Intent.Digest(), checkpoint.Intent.Digest());
        Assert.Equal(observed.NativeRootIdentity, checkpoint.Intent.OriginalRootIdentity);
        Assert.Equal(ready.Intent.Steps.Select(step => step.StepId), checkpoint.Observations.Select(step => step.StepId));
        Assert.All(checkpoint.Observations, step =>
        {
            Assert.Equal(DeveloperProjectSetupStepState.NotStarted, step.State);
            Assert.Null(step.OriginalReceiptReference);
            Assert.Null(step.OriginalOutcomeDigest);
            Assert.Null(step.ErrorCode);
        });
        // New journal owner has no original readiness or execution state. It can only
        // recover exact saved metadata, not reconstitute a live review or an effect.
        var reopened = new HomeDeveloperProjectSetupJournal(rig.Home.StateStore, rig.Home.Profiles, rig.Selections);
        try
        {
            var restored = Assert.IsType<DeveloperProjectSetupCheckpoint>(
                await reopened.ReadCheckpointAsync(ready.Intent.SetupId, actor, token));
            Assert.Equal(JsonSerializer.Serialize(checkpoint), JsonSerializer.Serialize(restored));
        }
        finally { await reopened.CloseAndDrainAsync(); }

        var driver = new HomeDeveloperRootOnlyFirstFolderDriver(preparator, rig.Home.StateStore, rig.Home.Profiles,
            rig.Home.Broker, rig.Home.Permissions);
        var scopedReview = driver.OriginalReviews;
        deferred.Owner = scopedReview;
        string? presented = null;
        var folderApproval = await rig.Keep(driver.BeginOriginalAsync(actualAttempt, (id, _) =>
        {
            presented = id;
            return Task.CompletedTask;
        }, token));
        Assert.NotNull(presented);
        Assert.IsType<HomeDeveloperRootOnlyFirstFolderDriver.FirstFolderResult.Waiting>(
            await driver.FinishOriginalAsync(folderApproval, token));
        var context = folderApproval.Context;
        Assert.Equal(DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder, context.Step.Kind);
        Assert.Equal(ready.Intent.Steps[0].StepId.ToString("N"), context.OriginalScope.Id);
        Assert.Equal(ready.Intent.Digest(), context.OriginalScope.Revision);
        Assert.True((await scopedReview.EvaluateOriginalWriteAsync(context, actor,
            HomeDeveloperRootFolderReviewSource.Action, context.OriginalScope, token)).Allowed);
        Assert.False((await scopedReview.EvaluateAsync(actor, HomeDeveloperRootFolderReviewSource.Action,
            context.OriginalScope, token)).Allowed);
        var copied = new HomeDeveloperRootFolderReviewSource.Context(scopedReview, ready, original, context.Step);
        Assert.False((await scopedReview.EvaluateOriginalWriteAsync(copied, actor,
            HomeDeveloperRootFolderReviewSource.Action, context.OriginalScope, token)).Allowed);
        Assert.False((await scopedReview.EvaluateOriginalWriteAsync(context, actor,
            HomeDeveloperRootOnlyRegistrationReview.Action, context.OriginalScope, token)).Allowed);
        Assert.False((await scopedReview.EvaluateOriginalWriteAsync(context, actor with { AuthenticationRevision = "other" },
            HomeDeveloperRootFolderReviewSource.Action, context.OriginalScope, token)).Allowed);

        var requestId = presented!;
        var reviewSnapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: token);
        var pendingRequest = Assert.Single(reviewSnapshot.PendingRequests,
            request => request.RequestId == requestId);
        Assert.Equal(HomeDeveloperRootFolderReviewSource.Action, pendingRequest.Scope.ActionName);
        Assert.True(pendingRequest.Policy.RequiresPerActionApproval);
        Assert.Equal(context.OriginalScope, Assert.Single(pendingRequest.Impact.ResourceBinding!.Scopes));
        Assert.True((await rig.Home.Permissions.DecideAsync(requestId,
            approveFolderStep ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline,
            cancellationToken: token)).Succeeded);
        var expectedCheckpoint = checkpoint;
        if (stopAfterAdmission)
        {
            var approved = await scopedReview.ClaimOriginalHumanApprovalAsync(context, token);
            Assert.NotNull(approved);
            // Stop at the actual guarded durable transition, before invoking any
            // Drive mutation. There is no copied journal write or synthetic ACK.
            expectedCheckpoint = await journal.AdvanceOriginalRootFolderAsync(ready, rig.Home.Broker,
                approved.Attestation, null, token);
            Assert.Equal(2L, expectedCheckpoint.Revision);
            Assert.Equal(DeveloperProjectSetupStepState.Admitted, expectedCheckpoint.Observations[0].State);
            await approved.DisposeAsync();

            var freshJournal = new HomeDeveloperProjectSetupJournal(rig.Home.StateStore, rig.Home.Profiles, rig.Selections);
            try
            {
                var currentWorkspace = rig.Graph.GetRequiredService<NativeFilesWorkspaceAuthority>();
                await using var freshFiles = new FilesDeveloperOriginalSetupScopeSource(currentWorkspace, rig.Selections, () => freshJournal);
                var freshDestination = await freshFiles.CaptureOriginalDestinationAsync(workspace.Configuration.StoreId,
                    workspace.Configuration.AppFolders["write"], token);
                var freshSelection = await rig.Selections.SelectOriginalExistingProjectAsync(workspace.Configuration.StoreId, directory, token);
                var freshPending = rig.Keep(rig.Reads.AcquireOriginalAsync(freshSelection, token));
                await rig.DecideNextAsync(freshPending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
                await using var freshRead = await freshPending;
                await using var freshRoot = await rig.Selections.CaptureOriginalExistingRootReadAsync(freshSelection, freshRead, token);
                var freshRegistration = await freshFiles.PrepareOriginalRootRegistrationSelectionAsync(
                    freshDestination, freshSelection, freshRead, freshRoot, "Fresh recovery selection", token);
                var freshReview = new HomeDeveloperRootOnlyRegistrationReview(rig.Home.Profiles, rig.Selections, rig.Reads, () => freshFiles);
                freshJournal.BindRootOnlyReviewReadinessOwner(freshReview);
                var freshOriginal = new CloudflareOriginalTaskLedger();
                var freshBinding = await freshReview.BindOriginalAsync(freshOriginal, freshRegistration, token);
                Assert.NotEqual(ready.Intent.SetupId, freshBinding.Observation.Intent.SetupId);
                Assert.Equal(ready.Intent.OriginalRootIdentity, freshBinding.Observation.NativeRootIdentity);
                var inspector = new HomeDeveloperRootFolderReviewSource(freshJournal, rig.Home.Broker);
                Assert.Equal(HomeRootFolderRecoveryObservation.NotObserved, await inspector.InspectOriginalAdmittedRootFolderAsync(
                    ready.Intent.SetupId, freshBinding, freshOriginal, token));
            }
            finally { await freshJournal.CloseAndDrainAsync(); }
        }
        else if (approveFolderStep)
        {
            expectedCheckpoint = Assert.IsType<HomeDeveloperRootOnlyFirstFolderDriver.FirstFolderResult.FolderAcknowledged>(
                await rig.Keep(driver.FinishOriginalAsync(folderApproval, token))).Checkpoint;
            Assert.Equal(3L, expectedCheckpoint.Revision);
            Assert.Equal(DeveloperProjectSetupStepState.Acknowledged, expectedCheckpoint.Observations[0].State);
            Assert.StartsWith("dev-original-root-folder:", expectedCheckpoint.Observations[0].OriginalReceiptReference);
            Assert.All(expectedCheckpoint.Observations.Skip(1), state =>
                Assert.Equal(DeveloperProjectSetupStepState.NotStarted, state.State));
            Assert.Equal(HomePermissionRequestState.Succeeded,
                (await rig.Home.Broker.GetAuthorizationAsync(requestId, token)).State);
        }
        else Assert.IsType<HomeDeveloperRootOnlyFirstFolderDriver.FirstFolderResult.Declined>(
            await driver.FinishOriginalAsync(folderApproval, token));
        if (approveFolderStep && !stopAfterAdmission)
        {
            var mappingBefore = await File.ReadAllBytesAsync(rig.SavedRegistryPath, token);
            var bindingReview = new HomeDeveloperRootBindingReviewSource(preparator, rig.Home.StateStore, rig.Home.Profiles,
                rig.Home.Broker, rig.Home.Permissions);
            deferredBinding.Owner = bindingReview;
            var bind = await bindingReview.PrepareOriginalAsync(actualAttempt, token);
            Assert.Equal(ready.Intent.Steps.Single(step => step.Kind == DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder)
                .StepId.ToString("N"), bind.OriginalScope.Id);
            Assert.False((await bindingReview.EvaluateAsync(actor, HomeDeveloperRootBindingReviewSource.Action,
                bind.OriginalScope, token)).Allowed);
            var bindRequest = await bindingReview.RequestOriginalReviewAsync(bind, token);
            Assert.Equal(HomePermissionRequestState.PendingApproval, bindRequest.State);
            var beforeBind = Assert.IsType<DeveloperProjectSetupCheckpoint>(await journal.ReadCheckpointAsync(
                ready.Intent.SetupId, actor, token));
            Assert.Equal(3L, beforeBind.Revision);
            Assert.All(beforeBind.Observations.Skip(1), value =>
                Assert.Equal(DeveloperProjectSetupStepState.NotStarted, value.State));
            Assert.False((await workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId),
                "dev.project." + ready.Intent.ProjectId.ToString("N"), token)).IsSuccess);
            var state = (await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests
                .Single(x => x.RequestId == bindRequest.RequestId);
            Assert.Equal(HomeDeveloperRootBindingReviewSource.Action, state.Scope.ActionName);
            Assert.Equal(bind.OriginalScope, Assert.Single(state.Impact.ResourceBinding!.Scopes));
            Assert.NotEqual(requestId, bindRequest.RequestId);
            if (approveDirectoryBinding is null)
            {
                var rootFolder = new HostedItemId(ready.Intent.ProjectFolderId);
                var committed = (await workspace.Provider.GetAsync(rootFolder, token)).Value!;
                var now = DateTimeOffset.UtcNow;
                var changed = new FilesOperation(new(Guid.NewGuid()), actor.ActorId, rootFolder, null, null,
                    "Rename", committed.CurrentRevisionId, null, FilesOperationState.Pending, now, now, null, null);
                Assert.True((await workspace.Provider.MutateAsync(changed, "Later folder name", token)).IsSuccess);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
                    await bindingReview.EvaluateOriginalWriteAsync(bind, actor, HomeDeveloperRootBindingReviewSource.Action,
                        bind.OriginalScope, token));
            }
            Assert.True((await rig.Home.Permissions.DecideAsync(bindRequest.RequestId,
                approveDirectoryBinding == true ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline,
                cancellationToken: token)).Succeeded);
            var bindingClaim = await bindingReview.ClaimApprovedReviewAsync(bind, token);
            if (approveDirectoryBinding == true)
            {
                Assert.NotNull(bindingClaim);
                await using (bindingClaim)
                {
                    if (fault is null)
                        expectedCheckpoint = await rig.Keep(bindingReview.RunApprovedOriginalBindingAsync(bindingClaim, token));
                    else
                    {
                        Exception blocked;
                        try
                        {
                            blocked = await Assert.ThrowsAnyAsync<Exception>(() =>
                                rig.Keep(bindingReview.RunApprovedOriginalBindingAsync(bindingClaim, token)));
                            if (bindFaultRevision < 0)
                            {
                                if (blocked is AggregateException errors)
                                    Assert.All(errors.Flatten().InnerExceptions, cause => Assert.True(cause is IOException or UnauthorizedAccessException));
                                else Assert.True(blocked is IOException or UnauthorizedAccessException, blocked.ToString());
                            }
                            else Assert.Contains(fault.ExactCause.Message, blocked.ToString());
                            rig.Expect(blocked);
                        }
                        finally { fault.RestorePhysicalControl(); }
                        expectedCheckpoint = Assert.IsType<DeveloperProjectSetupCheckpoint>(await journal.ReadCheckpointAsync(
                            ready.Intent.SetupId, actor, token));
                    }
                }
                Assert.Equal(Math.Abs(bindFaultRevision) == 4 ? 4L : 5L, expectedCheckpoint.Revision);
                Assert.Equal(DeveloperProjectSetupStepState.Acknowledged, expectedCheckpoint.Observations[1].State);
                Assert.Equal(ready.Binding.Observation.RootReadReference,
                    expectedCheckpoint.Observations[1].OriginalReceiptReference);
                Assert.Equal(ready.Binding.Observation.RootReadDigest, expectedCheckpoint.Observations[1].OriginalOutcomeDigest);
                Assert.Equal(Math.Abs(bindFaultRevision) == 4 ? DeveloperProjectSetupStepState.Admitted : DeveloperProjectSetupStepState.Acknowledged,
                    expectedCheckpoint.Observations[2].State);
                if (Math.Abs(bindFaultRevision) != 4)
                    Assert.StartsWith("dev-original-root-binding:", expectedCheckpoint.Observations[2].OriginalReceiptReference);
                Assert.Equal(DeveloperProjectSetupStepState.NotStarted, expectedCheckpoint.Observations[3].State);
                Assert.Equal(bindFaultRevision switch
                    {
                        4 or -4 => HomePermissionRequestState.Failed,
                        5 => HomePermissionRequestState.PartiallyCompleted,
                        _ => HomePermissionRequestState.Succeeded
                    }, (await rig.Home.Broker.GetAuthorizationAsync(bindRequest.RequestId, token)).State);
            }
            else Assert.Null(bindingClaim);
            Assert.False((await workspace.Directories.ResolveProfileAsync(Guid.Parse(actor.ProfileId),
                "dev.project." + ready.Intent.ProjectId.ToString("N"), token)).IsSuccess);
            if (approveDirectoryBinding == true && Math.Abs(bindFaultRevision) != 4)
            {
                var durableMapping = await new VersionedJsonStateStore<FilesWorkspaceDirectoryResolver.BindingState>(rig.SavedRegistryPath, 1,
                    () => throw new InvalidOperationException("The test must inspect only the original existing mapping envelope.")).ReadExistingAsync(token);
                var staged = Assert.Single(durableMapping.RootOnlyStagedBindings!, row => row.SetupId == ready.Intent.SetupId);
                Assert.Equal(ready.Intent.ProjectId, staged.ProjectId);
                Assert.Equal(directory, staged.CanonicalRoot);
                Assert.Equal(ready.Intent.OriginalRootIdentity!.Sha256, staged.NativeRootSha256);
                Assert.Equal(bind.Observation.FolderRevision, staged.FolderRevision.Value);
            }
            else Assert.Equal(mappingBefore, await File.ReadAllBytesAsync(rig.SavedRegistryPath, token));
            if (approveDirectoryBinding == true && bindFaultRevision == 0)
            {
                var workspaceReview = new HomeDeveloperRootWorkspaceReviewSource(preparator, rig.Home.StateStore, rig.Home.Profiles,
                    rig.Home.Permissions, rig.Home.Broker, () => rig.SavedStore);
                deferredWorkspace.Owner = workspaceReview;
                var proposed = await workspaceReview.PrepareOriginalAsync(actualAttempt, rig.SavedStore, token);
                Assert.Equal(ready.Intent.Steps[3].StepId.ToString("N"), proposed.OriginalScope.Id);
                Assert.Equal(expectedCheckpoint.Observations[2].OriginalOutcomeDigest,
                    proposed.Staged.StagedBindOutcome.OriginalOutcomeDigest);
                Assert.False((await workspaceReview.EvaluateAsync(actor, HomeDeveloperRootWorkspaceReviewSource.Action,
                    proposed.OriginalScope, token)).Allowed);
                Assert.False((await workspaceReview.EvaluateOriginalWriteAsync(proposed, actor,
                    HomeDeveloperRootBindingReviewSource.Action, proposed.OriginalScope, token)).Allowed);
                var workspaceRequest = await workspaceReview.RequestOriginalReviewAsync(proposed, token);
                Assert.Equal(HomePermissionRequestState.PendingApproval, workspaceRequest.State);
                Assert.NotEqual(bindRequest.RequestId, workspaceRequest.RequestId);
                Assert.True((await rig.Home.Permissions.DecideAsync(workspaceRequest.RequestId,
                    approveWorkspace ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline, cancellationToken: token)).Succeeded);
                var physical = Assert.IsType<WorkspaceToolService>(rig.Graph.GetRequiredService<IWorkspaceToolService>());
                var writer = physical.CreateOriginalRootWorkspaceStageOwner(() => rig.SavedStore);
                var devDirectory = rig.SavedStore.OriginalWorkspaceMetadataDirectory;
                Directory.CreateDirectory(devDirectory); // isolated pre-existing app-owned metadata parent
                var hidden = Path.Combine(devDirectory, "." + ready.Intent.WorkspaceId.ToString("N") + ".root-pending");
                Assert.False(File.Exists(hidden));
                Assert.Equal(approveWorkspace, await rig.Keep(workspaceReview.RunApprovedOriginalWorkspaceStageAsync(
                    proposed, () => writer, token)));
                Assert.Equal(approveWorkspace, File.Exists(hidden));
                if (approveWorkspace)
                {
                    expectedCheckpoint = Assert.IsType<DeveloperProjectSetupCheckpoint>(await journal.ReadCheckpointAsync(
                        ready.Intent.SetupId, actor, token));
                    Assert.Equal(7L, expectedCheckpoint.Revision);
                    var stage = expectedCheckpoint.Observations[3];
                    Assert.Equal(DeveloperProjectSetupStepState.Acknowledged, stage.State);
                    Assert.Equal("dev-original-root-workspace:" + ready.Intent.Steps[3].StepId.ToString("N"), stage.OriginalReceiptReference);
                    var bytes = await File.ReadAllBytesAsync(hidden, token);
                    Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
                        stage.OriginalOutcomeDigest);
                }
                Assert.False((await rig.SavedStore.GetAsync(ready.Intent.WorkspaceId, token)).Succeeded);
                Assert.Equal(approveWorkspace ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Denied,
                    (await rig.Home.Broker.GetAuthorizationAsync(workspaceRequest.RequestId, token)).State);
            }
        }
        var item = await workspace.Provider.GetAsync(new HostedItemId(ready.Intent.ProjectFolderId), token);
        Assert.Equal(approveFolderStep && !stopAfterAdmission, item.IsSuccess);
        if (approveFolderStep && !stopAfterAdmission)
        {
            Assert.Equal(approveDirectoryBinding is null ? "Later folder name" : ready.Intent.ProjectName, item.Value!.Name);
            Assert.Equal(new HostedItemId(ready.Intent.OriginalDestinationFolderId), item.Value.ParentId);
        }
        var afterDecision = Assert.IsType<DeveloperProjectSetupCheckpoint>(
            await journal.ReadCheckpointAsync(ready.Intent.SetupId, actor, token));
        Assert.Equal(JsonSerializer.Serialize(expectedCheckpoint), JsonSerializer.Serialize(afterDecision));
        if (fault is null || bindFaultRevision < 0) Assert.All(original.OriginalTasks, task => Assert.True(task.IsCompletedSuccessfully));
        else Assert.Contains(original.OriginalTasks, task => task.IsFaulted);
        Assert.False((await rig.SavedStore.GetAsync(ready.Intent.WorkspaceId, token)).Succeeded);
        Assert.Equal(names, Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal));
        Assert.All(names, file => Assert.Equal("original source", File.ReadAllText(file)));
        var snapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: token);
        Assert.DoesNotContain(snapshot.RecentAuditEvents, audit =>
            audit.ActionName == HomeDeveloperRootOnlyRegistrationReview.Action ||
            audit.ActionName == HomeDeveloperProjectSetupPermissionSource.SetupAction);
        Assert.Empty(snapshot.Grants);
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Existing_root_only_read_observes_no_children_and_grants_no_manifest_authority()
    {
        await using var rig = await Rig.CreateAsync();
        for (var index = 0; index < DeveloperProjectSetupIntent.MaximumFiles + 2; index++)
            await File.WriteAllTextAsync(Path.Combine(rig.ProjectRoot, $"test-{index:00}.cui"), "<Cui />", rig.Token);
        Directory.CreateSymbolicLink(Path.Combine(rig.ProjectRoot, "do-not-follow"), rig.ProjectRoot);
        var originalNames = Directory.GetFileSystemEntries(rig.ProjectRoot).Order().ToArray();

        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var stakedRead = await pending;
        var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, stakedRead, rig.Token));
        Assert.Equal(rig.ProjectRoot, root.OriginalProjectRoot);
        Assert.False(root is IDeveloperProjectOriginalSourceCapture);
        await rig.Keep(root.RevalidateOriginalAsync(rig.Token));
        Assert.Equal(originalNames, Directory.GetFileSystemEntries(rig.ProjectRoot).Order().ToArray());
        await root.DisposeAsync();
        await rig.RefusesAsync(() => root.RevalidateOriginalAsync(rig.Token));
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Existing_root_only_read_refuses_a_replaced_directory_at_the_same_path()
    {
        await using var rig = await Rig.CreateAsync();
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var read = await pending;
        var root = await rig.Keep(rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));
        var original = rig.ProjectRoot + "-retained";
        Directory.Move(rig.ProjectRoot, original);
        Directory.CreateDirectory(rig.ProjectRoot);
        try { await rig.RefusesAsync(() => root.RevalidateOriginalAsync(rig.Token)); }
        finally
        {
            Directory.Delete(rig.ProjectRoot);
            Directory.Move(original, rig.ProjectRoot);
        }
        // Replacement is an original READ/custody veto, not a normal page refusal.
        var close = await Assert.ThrowsAsync<AggregateException>(async () => await rig.Keep(read.DisposeAsync().AsTask()));
        Assert.Contains(OriginalLeaves(close), cause => cause is UnauthorizedAccessException &&
            cause.Message == "The actual original Linux descriptor resolves to another or removed path.");
        rig.Expect(close);
    }

    [Theory(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    [InlineData("continue")]
    [InlineData("changed")]
    [InlineData("revoked")]
    [InlineData("replaced-before-capture")]
    [InlineData("replaced-between-pages")]
    public async Task Registered_directory_page_requires_the_active_exact_saved_and_read_witness(string outcome)
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true);
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "nested")).FullName;
        for (var index = 0; index < 104; index++)
            await File.WriteAllTextAsync(Path.Combine(nested, $"entry-{index:000}.cui"), "contents not read", rig.Token);
        var baseline = outcome == "replaced-between-pages" ? FixtureDescriptorTargets(rig) : null;
        var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, rig.Saved, rig.Token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
        var shown = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = rig.Keep(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection, descriptor, rig.Token,
            (id, _) => { shown.TrySetResult(id); return Task.CompletedTask; }));
        var presented = await shown.Task.WaitAsync(rig.Token);
        var request = await rig.ObservePendingAsync(pending, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction);
        Assert.Equal(presented, request.RequestId);
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        var actor = (await rig.Home.Profiles.GetCurrentAsync(rig.Token))!;
        Assert.True((await rig.Home.Permissions.AcknowledgePromptDisplayedAsync(presented, digest, rig.Token)).Succeeded);
        Assert.True((await rig.Home.Permissions.DecideRegisteredProjectReadTrustAsync(presented, actor,
            Assert.Single(request.Scope.Objects).ObjectId, digest, rig.Token)).Succeeded);
        await using var read = await pending;
        if (outcome == "replaced-before-capture")
        {
            // Keep the first descriptor alive but put a different real directory at its old path.
            var displaced = rig.ProjectRoot + "-displaced";
            Directory.Move(rig.ProjectRoot, displaced);
            var replacement = Directory.CreateDirectory(rig.ProjectRoot);
            try
            {
                await rig.RefusesAsync(() => rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(
                    selection, descriptor, read, rig.Token));
                Assert.Empty(replacement.EnumerateFileSystemInfos());
            }
            finally { replacement.Delete(); Directory.Move(displaced, rig.ProjectRoot); }
            return;
        }
        var directory = await rig.Keep(rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(
            selection, descriptor, read, rig.Token));
        if (outcome == "replaced-between-pages")
        {
            await AssertRegisteredDirectoryReplacementRetainedAsync(rig, directory, read, request.RequestId, baseline!);
            return;
        }
        await using var closingDirectory = directory;
        var first = ObservedDirectoryPage(await rig.Keep(directory.ReadPageAsync("nested", null, rig.Token)));
        Assert.Equal(100, first.Entries.Count);
        var cursor = Assert.IsAssignableFrom<IDeveloperProjectDirectoryMetadataCursor>(first.Next);
        if (outcome == "continue")
        {
            var last = ObservedDirectoryPage(await rig.Keep(directory.ReadPageAsync("nested", cursor, rig.Token)));
            Assert.Equal(4, last.Entries.Count);
            Assert.Null(last.Next);
        }
        else if (outcome == "changed")
        {
            var original = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
            await File.AppendAllTextAsync(rig.SavedMetadataPath, "\n ", rig.Token);
            try { await rig.RefusesAsync(() => directory.ReadPageAsync("nested", cursor, rig.Token)); }
            finally { await File.WriteAllBytesAsync(rig.SavedMetadataPath, original, rig.Token); }
        }
        else
        {
            // Retire the authentic borrowed admission out of order to model loss of the READ
            // while the directory view is alive. Its still-valid metadata cursor grants nothing.
            await read.DisposeAsync();
            await rig.RefusesAsync(() => directory.ReadPageAsync("nested", cursor, rig.Token));
        }
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Registered_selected_file_reads_past_four_mebibytes_only_with_exact_selected_file_review()
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true);
        const string name = "long.txt";
        var file = Path.Combine(rig.ProjectRoot, name);
        var suffix = Encoding.UTF8.GetBytes("long source tail Ω");
        await using (var output = File.OpenWrite(file))
        {
            output.Position = DeveloperProjectSetupIntent.MaximumFileBytes;
            await output.WriteAsync(suffix, rig.Token);
        }
        var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, rig.Saved, rig.Token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
        var pending = rig.Keep(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(selection, descriptor, rig.Token, (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, HomeApprovalChoice.Accept);
        await using var metadata = await pending;
        await using var directory = Assert.IsAssignableFrom<IFilesOriginalRegisteredSelectedFileRead>(
            await rig.Keep(rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(selection, descriptor, metadata, rig.Token)));
        var binding = await rig.Keep(directory.PrepareFileAsync(name, rig.Token));

        await rig.RefusesAsync(() => rig.Reads.ValidateExactFileContentAdmissionAsync(binding, metadata, rig.Token));
        var acquire = rig.Keep(rig.Reads.AcquireExactRegisteredFileContentAsync(binding, rig.Token, (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(acquire, HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction, HomeApprovalChoice.Accept);
        await using var content = await acquire;

        var boundary = DeveloperProjectSetupIntent.MaximumFileBytes;
        Assert.Equal(new byte[] { 0, 0, suffix[0], suffix[1] },
            await rig.Keep(directory.ReadFileChunkAsync(binding, content, boundary - 2, 4, rig.Token)));
        Assert.Equal(suffix, await rig.Keep(directory.ReadFileChunkAsync(binding, content, boundary, 65_536, rig.Token)));
        Assert.Empty(await rig.Keep(directory.ReadFileChunkAsync(binding, content, boundary + suffix.Length, 32, rig.Token)));
        var copied = binding with { };
        await rig.RefusesAsync(() => rig.Reads.ValidateExactFileContentAdmissionAsync(copied, content, rig.Token));
    }

    private static async Task AssertRegisteredDirectoryReplacementRetainedAsync(Rig rig,
        IFilesOriginalRegisteredDirectoryRead directory, IDeveloperProjectOriginalReadAdmission read,
        string requestId, string[] baseline)
    {
        var phases = new List<(string Name, Exception? Error)>();
        async Task CapturePhase(string phase, Func<Task> operation)
        {
            try { await rig.Keep(operation()); phases.Add((phase, null)); }
            catch (Exception error) { phases.Add((phase, error)); }
        }

        var first = ObservedDirectoryPage(await rig.Keep(directory.ReadPageAsync("nested", null, rig.Token)));
        Assert.Equal(100, first.Entries.Count);
        var cursor = Assert.IsAssignableFrom<IDeveloperProjectDirectoryMetadataCursor>(first.Next);
        var held = FixtureDescriptorTargets(rig);
        var active = (await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).RecentAuditEvents;
        var displaced = rig.ProjectRoot + "-displaced";
        Directory.Move(rig.ProjectRoot, displaced);
        var replacement = Directory.CreateDirectory(rig.ProjectRoot);
        var replacementRemainedEmpty = false;
        try
        {
            await CapturePhase("direct page", () => directory.ReadPageAsync("nested", cursor, rig.Token));
            replacementRemainedEmpty = !replacement.EnumerateFileSystemInfos().Any();
        }
        finally { replacement.Delete(); Directory.Move(displaced, rig.ProjectRoot); }

        await CapturePhase("registered wrapper", () => directory.DisposeAsync().AsTask());
        var afterWrapper = FixtureDescriptorTargets(rig);
        await CapturePhase("borrowed Home READ", () => read.DisposeAsync().AsTask());
        var terminal = (await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).RecentAuditEvents;
        await CapturePhase("Files owner", rig.Selections.CloseAndDrainOriginalSelectionsAsync);
        await CapturePhase("kernel owner", rig.Kernel.CloseAndDrainOriginalCapturesAsync);
        var afterOwners = FixtureDescriptorTargets(rig);

        // Do not assume different owning tasks surface the same Exception object. Record each
        // actually observed exact path fault separately for independent fixture owner settlement.
        // Any other error remains unregistered and is explicitly reported by the phase assertion.
        foreach (var phase in phases)
        {
            if (phase.Name == "borrowed Home READ" || phase.Error is null) continue;
            foreach (var fault in Leaves(phase.Error).Where(IsExactPathFault)) rig.Expect(fault);
        }
        foreach (var phase in phases)
        {
            if (phase.Name == "borrowed Home READ") Assert.Null(phase.Error);
            else
            {
                Assert.NotNull(phase.Error);
                var faults = Leaves(phase.Error).ToArray();
                Assert.NotEmpty(faults);
                Assert.All(faults, error => Assert.True(IsExactPathFault(error), phase.Name + ": " + error));
            }
        }
        Assert.True(replacementRemainedEmpty);
        Assert.Contains(Path.Combine(rig.ProjectRoot, "nested"), held);
        Assert.Contains(rig.SavedMetadataPath, held);
        Assert.Contains(rig.SavedRegistryPath, held);
        Assert.True(held.Count(path => path == rig.ProjectRoot) >= 2);
        Assert.Equal(baseline, afterWrapper);
        Assert.Equal(baseline, afterOwners);
        Assert.Throws<ObjectDisposedException>(() => { _ = directory.ReadPageAsync("nested", cursor, rig.Token); });
        Assert.DoesNotContain(active, entry => entry.RequestId == requestId && entry.Kind == HomePermissionAuditKind.ExecutionCompleted);
        var completion = Assert.Single(terminal, entry => entry.RequestId == requestId &&
            entry.Kind == HomePermissionAuditKind.ExecutionCompleted);
        Assert.Equal(HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, completion.ActionName);
        Assert.Equal(HomePermissionRequestState.Succeeded, completion.RequestState);

        static IEnumerable<Exception> Leaves(Exception error) =>
            error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : new[] { error };
        static bool IsExactPathFault(Exception error) =>
            error is UnauthorizedAccessException &&
            error.Message == "The actual original Linux descriptor resolves to another or removed path." &&
            error.StackTrace?.Contains("DemandLinuxDescriptorPath", StringComparison.Ordinal) == true;
    }

    private static string[] FixtureDescriptorTargets(Rig rig)
    {
        // The actual native witnesses retain project/scan, configured Files root,
        // metadata directory/document and the registered state file. Do not compare
        // transient Home broker database descriptors when its durable audit updates.
        var files = rig.FilesRoot;
        var project = rig.ProjectRoot;
        var metadata = rig.SavedStore.OriginalWorkspaceMetadataDirectory;
        var document = rig.SavedMetadataPath;
        var registration = rig.SavedRegistryPath;
        return Directory.EnumerateFileSystemEntries("/proc/self/fd")
            .Select(descriptor => new FileInfo(descriptor).LinkTarget)
            .OfType<string>()
            .Where(target =>
            {
                // Classify even a deleted descriptor as a witness; retain its literal
                // target in the comparison so deletion cannot be mistaken for close.
                var path = target.EndsWith(" (deleted)", StringComparison.Ordinal) ? target[..^10] : target;
                return path == files || path == project || path.StartsWith(project + "/", StringComparison.Ordinal) ||
                    path == metadata || path == document || path == registration;
            })
            .Order(StringComparer.Ordinal).ToArray();
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Registered_directory_refuses_generic_Read_without_consuming_legacy_source_capture()
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true);
        var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, rig.Saved, rig.Token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(selection);
        var pending = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
        await rig.DecideNextAsync(pending, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await using var read = await pending;
        await rig.RefusesAsync(() => rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(selection, descriptor, read, rig.Token));
        await rig.RefusesAsync(() => rig.Selections.CaptureOriginalExistingRootReadAsync(selection, read, rig.Token));
        var legacy = await rig.Keep(rig.Selections.CaptureOriginalAsync(selection, read, rig.Token));
        Assert.Contains(legacy.OriginalFiles, file => file.RelativePath == "seed.txt");
    }

    [Fact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Reviewed_save_reuses_only_existing_exact_read_scope_and_still_waits_for_its_own_write()
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var home = rig.Home;
        var actor = (await home.Profiles.GetCurrentAsync(token))!;
        var files = rig.Graph.GetRequiredService<NativeFilesWorkspaceService>();
        var reader = new DeveloperManualSourceReadOwner(files, rig.Selections, rig.Reads, rig.Kernel);
        var editor = new DeveloperManualSourceEditOwner(files, rig.Selections, rig.Reads, rig.Edits, rig.Kernel);
        var baseline = await File.ReadAllTextAsync(rig.SeedPath, token);
        const string draft = "reviewed read-trust test edit";
        var firstPrompt = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var originalRead = rig.Keep(reader.ReadFileAsync(rig.Saved, "seed.txt", token,
            (id, _) => { firstPrompt.TrySetResult(id); return Task.CompletedTask; }));
        var presented = await firstPrompt.Task.WaitAsync(token);
        var approvedRead = await rig.ObservePendingAsync(originalRead, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction);
        Assert.Equal(presented, approvedRead.RequestId);
        Assert.Equal(rig.ProjectRoot, approvedRead.Impact.ChangePreview);
        // This fixture only establishes the existing exact grant; the separate
        // native test verifies actual overlay presentation and the affirmative click.
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(approvedRead)));
        Assert.True((await home.Permissions.AcknowledgePromptDisplayedAsync(presented, digest, token)).Succeeded);
        Assert.True((await home.Permissions.DecideRegisteredProjectReadTrustAsync(presented, actor,
            Assert.Single(approvedRead.Scope.Objects).ObjectId, digest, token)).Succeeded);
        Assert.Equal(baseline, await originalRead.WaitAsync(token));
        var unrelated = Path.Combine(rig.ProjectRoot, "runtime.nupkg");
        var binaryLength = DeveloperProjectSetupIntent.MaximumFileBytes + 1024L;
        await using (var archive = File.OpenWrite(unrelated))
        {
            archive.Position = binaryLength - 1;
            archive.WriteByte(0xc1);
        }

        var knownAudit = (await home.Permissions.GetSnapshotAsync(cancellationToken: token))
            .RecentAuditEvents.Select(a => a.AuditId).ToHashSet();

        var readPrompts = 0;
        Task UnexpectedReadPrompt(string _, CancellationToken __)
        {
            Interlocked.Increment(ref readPrompts);
            throw new InvalidOperationException("An applicable pre-existing registered READ grant should not prompt again.");
        }

        var reviewed = new DeveloperManualSaveRequest(Guid.NewGuid(), "seed.txt", baseline, Hash(baseline),
            draft, Hash(draft), 1, 1, true);
        var save = rig.Keep(editor.SaveReviewedAsync(rig.Saved, [reviewed], action => action(), token, UnexpectedReadPrompt));
        var write = await rig.ObservePendingAsync(save, HomeDeveloperProjectEditAdmissionSource.EditAction);
        Assert.DoesNotContain((await home.Permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests,
            value => value.Scope.ActionName != HomeDeveloperProjectEditAdmissionSource.EditAction);
        Assert.False(save.IsCompleted);
        Assert.Equal(baseline, await File.ReadAllTextAsync(rig.SeedPath, token));
        Assert.False((await home.Permissions.DecideRegisteredProjectReadTrustAsync(write.RequestId, actor,
            Assert.Single(approvedRead.Scope.Objects).ObjectId, digest, token)).Succeeded);
        Assert.Equal(baseline, await File.ReadAllTextAsync(rig.SeedPath, token));

        Assert.True((await home.Permissions.DecideAsync(write.RequestId, HomeApprovalChoice.Accept,
            cancellationToken: token)).Succeeded);
        var saved = Assert.Single(await save.WaitAsync(token));
        Assert.Equal(DeveloperManualSaveState.Saved, saved.State);
        Assert.Equal(Hash(draft), saved.SavedSha256);
        Assert.Equal(draft, await File.ReadAllTextAsync(rig.SeedPath, token));
        Assert.Equal(0, Volatile.Read(ref readPrompts));

        var audit = (await home.Permissions.GetSnapshotAsync(cancellationToken: token))
            .RecentAuditEvents.Where(a => !knownAudit.Contains(a.AuditId)).ToArray();
        var completedReads = audit.Where(a => a.ActionName == HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction &&
            a.Kind == HomePermissionAuditKind.ExecutionCompleted && a.RequestState == HomePermissionRequestState.Succeeded).ToArray();
        Assert.Equal(3, completedReads.Select(a => a.RequestId).Distinct().Count());
        Assert.All(completedReads, a => Assert.Equal(HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.AlwaysTrust, a.TrustLevel));
        Assert.Single(audit, a => a.RequestId == write.RequestId && a.Kind == HomePermissionAuditKind.ExecutionCompleted &&
            a.RequestState == HomePermissionRequestState.Succeeded);

        var conflict = Assert.Single(await rig.Keep(editor.SaveReviewedAsync(rig.Saved, [reviewed],
            action => action(), token, UnexpectedReadPrompt)).WaitAsync(token));
        Assert.Equal(DeveloperManualSaveState.Conflict, conflict.State);
        Assert.False(conflict.WriteStarted);
        Assert.Equal(draft, await File.ReadAllTextAsync(rig.SeedPath, token));
        Assert.Equal(0, Volatile.Read(ref readPrompts));
        await using var unchanged = File.OpenRead(unrelated);
        Assert.Equal(binaryLength, unchanged.Length);
        unchanged.Position = binaryLength - 1;
        Assert.Equal(0xc1, unchanged.ReadByte());
    }

    [AvaloniaFact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Manual_restore_with_unavailable_credentials_succeeds_when_no_draft_is_saved()
    {
        // Real Home/Files rig and disposable profile, but credential custody unavailable:
        // opening the project must not require the secret store when no protected
        // draft exists (the healthy offline restore path).
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true);
        var files = rig.Graph.GetRequiredService<NativeFilesWorkspaceService>();
        var reader = new DeveloperManualSourceReadOwner(files, rig.Selections, rig.Reads, rig.Kernel);
        var paths = rig.Graph.GetRequiredService<IAppPaths>();
        var unavailable = new UnavailableProviderSecretStore("test-root-reason");
        var restored = await reader.RestoreManualDraftRecoveryAsync(rig.SavedStore, unavailable, paths, rig.Saved, rig.Token);
        Assert.True(restored.Succeeded, restored.Error?.Message);
        Assert.False(restored.Value!.HasSavedSnapshot);
        Assert.Empty(restored.Value.Tabs);
    }

    [AvaloniaFact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real manual project fixture requires Linux.")]
    public async Task Manual_Build_empty_restore_skips_source_review_and_native_decisions_admit_edit_and_Run()
    {
        var presented = Channel.CreateUnbounded<string>();
        HomeNativeApprovalWindowOwner? approvalOwner = null;
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true,
            manualRunCommand: "printf 'native-approved-run'",
            presentManualReview: async (id, caller) =>
            {
                await Dispatcher.UIThread.InvokeAsync<Task>(() => approvalOwner!.OpenOriginalAsync(id),
                    DispatcherPriority.Normal, caller).GetTask().Unwrap();
                await presented.Writer.WriteAsync(id, caller);
            });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var home = rig.Home;
        await using var runtime = new HomeCoreRuntime(
            [new HomeCoreStateService(home.StateStore), new HomePermissionsCoreService(home.Permissions, home.Profiles)]);
        var approvals = approvalOwner = new HomeNativeApprovalWindowOwner(runtime, home.Profiles, home.Permissions);
        try
        {
            var files = rig.Graph.GetRequiredService<NativeFilesWorkspaceService>();
            var reader = new DeveloperManualSourceReadOwner(files, rig.Selections, rig.Reads, rig.Kernel);
            var emptyEditor = await reader.RestoreCleanEditorSessionAsync(rig.SavedStore, rig.Saved, token);
            Assert.True(emptyEditor.Succeeded, emptyEditor.Error?.Message);
            Assert.Null(emptyEditor.Value);
            var paths = rig.Graph.GetRequiredService<IAppPaths>();
            using var keys = new LinuxProviderSecretStore(paths);
            var emptyDraft = await reader.RestoreManualDraftRecoveryAsync(rig.SavedStore, keys, paths, rig.Saved, token);
            Assert.True(emptyDraft.Succeeded, emptyDraft.Error?.Message);
            Assert.Null(approvals.OriginalWindow);
            Assert.Empty((await home.Permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests);

            var editor = new DeveloperManualSourceEditOwner(files, rig.Selections, rig.Reads, rig.Edits, rig.Kernel);
            var baseline = await File.ReadAllTextAsync(rig.SeedPath, token);
            const string edited = "source edited through Home review";
            var apply = rig.Keep(editor.ApplyAsync(rig.Saved, "seed.txt", Hash(baseline), edited, token));
            await AcceptAsync(apply, HomeDeveloperProjectReadAdmissionSource.ReadAction, rig.ProjectRoot);
            Assert.Equal(baseline, await File.ReadAllTextAsync(rig.SeedPath, token));
            await AcceptAsync(apply, HomeDeveloperProjectEditAdmissionSource.EditAction, "seed.txt");
            Assert.Equal(Hash(edited), await apply.WaitAsync(token));
            Assert.Equal(edited, await File.ReadAllTextAsync(rig.SeedPath, token));

            // Another process saved a different revision before the new attempt.
            // The non-destructive conflict returns normally and never requests WRITE.
            var conflicts = rig.Keep(editor.ApplyReviewedIfCurrentAsync(rig.Saved, "seed.txt", Hash(baseline), "stale write", token));
            await AcceptAsync(conflicts, HomeDeveloperProjectReadAdmissionSource.ReadAction, rig.ProjectRoot);
            var conflict = await conflicts.WaitAsync(token);
            Assert.Equal(Hash(edited), conflict.Sha256);
            Assert.Equal(edited, conflict.ConflictingCurrentText);
            Assert.Empty((await home.Permissions.GetSnapshotAsync(cancellationToken: token)).PendingRequests);
            Assert.Equal(edited, await File.ReadAllTextAsync(rig.SeedPath, token));

            var target = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
            var run = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, target, action => action(), token));
            await AcceptAsync(run, HomeDeveloperProjectReadAdmissionSource.ReadAction, rig.ProjectRoot);
            await AcceptAsync(run, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, "printf 'native-approved-run'");
            var process = await run.WaitAsync(token);
            Assert.True(process.ProcessSucceeded);
            Assert.Equal("native-approved-run", process.Process!.StandardOutput);
            Assert.Empty((await home.Permissions.GetSnapshotAsync(cancellationToken: token)).Grants);
        }
        finally { await approvals.CloseAndDrainAsync(); }

        async Task AcceptAsync(Task operation, string action, string preview)
        {
            var id = await presented.Reader.ReadAsync(token);
            var request = Assert.IsType<HomePermissionRequest>(await home.Permissions.ReadRequestObservationAsync(id, token));
            Assert.Equal(action, request.Scope.ActionName);
            Assert.Contains(preview, request.Impact.ChangePreview);
            Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
            Assert.False(operation.IsCompleted);
            var window = Assert.IsAssignableFrom<Window>(approvals.OriginalWindow);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var surface = Assert.IsType<HomeApprovalCuiSurface>(approvals.OriginalSurface);
            var button = Assert.Single(surface.GetVisualDescendants().OfType<Button>(), item => item.Name == "approval-accept");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    [Theory(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real project capture fixture requires Linux.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_Build_oversized_root_only_intake_never_claims_registration(bool enablePreparation)
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true, enableActualProjectSetup: true);
        var token = rig.Token;
        var graph = rig.Graph;
        var root = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName,
            "manual-oversized-root")).FullName;
        for (var i = 0; i <= DeveloperProjectSetupIntent.MaximumFiles; i++)
            await File.WriteAllTextAsync(Path.Combine(root, $"source-{i:000}.cui"), "Original fixture bytes", token);
        var workspace = (await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var scopes = graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
        var journal = graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
        var owner = enablePreparation
            ? new HomeDeveloperRootOnlyPreparatoryOwner(journal, rig.Home.Profiles, rig.Selections, rig.Reads, scopes)
            : null;
        var manual = new DeveloperManualProjectEntryAdapter(rig.Selections, rig.Reads, scopes, journal,
            graph.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
            graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), rig.SavedStore, originalRootOnly: owner);
        var folder = workspace.Configuration.AppFolders["write"].Value;
        var original = rig.Keep(manual.RegisterExistingFolderAsync(workspace.Configuration.StoreId, folder, root, token));
        await rig.DecideNextAsync(original, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        if (enablePreparation)
        {
            var blocked = await Assert.ThrowsAsync<DeveloperManualAttemptBlockedException>(async () => await original);
            rig.Expect(blocked);
            Assert.Equal("OriginalRootRegistrationDriverUnavailable", blocked.State);
            var actor = (await rig.Home.Profiles.GetCurrentAsync(token))!;
            var recorded = Assert.IsType<DeveloperProjectSetupCheckpoint>(await journal.ReadCheckpointAsync(blocked.SetupId, actor, token));
            Assert.Equal(DeveloperProjectSetupMode.RegisterExistingRootOnly, recorded.Intent.Mode);
            Assert.Equal(1L, recorded.Revision);
            Assert.Empty(recorded.Intent.Files);
            Assert.All(recorded.Observations, row => Assert.Equal(DeveloperProjectSetupStepState.NotStarted, row.State));
            Assert.False((await rig.SavedStore.GetAsync(recorded.Intent.WorkspaceId, token)).Succeeded);
            var repeat = await Assert.ThrowsAsync<DeveloperManualAttemptBlockedException>(() =>
                manual.RegisterExistingFolderAsync(workspace.Configuration.StoreId, folder, root, token));
            Assert.Equal(blocked.SetupId, repeat.SetupId);
        }
        else
        {
            var limited = await Assert.ThrowsAsync<DeveloperManualOriginalManifestLimitException>(async () => await original);
            rig.Expect(limited);
            Assert.Equal(DeveloperOriginalLegacyManifestLimitObservation.FileCount, limited.Limit);
        }
        Assert.Null(manual.RetainedWorkspaceId);
        var files = Directory.GetFiles(root);
        Assert.Equal(DeveloperProjectSetupIntent.MaximumFiles + 1, files.Length);
        Assert.All(files, path => Assert.Equal("Original fixture bytes", File.ReadAllText(path)));
        var snapshot = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: token);
        Assert.DoesNotContain(snapshot.RecentAuditEvents, item =>
            item.ActionName == HomeDeveloperProjectSetupPermissionSource.SetupAction ||
            item.ActionName == HomeDeveloperRootFolderReviewSource.Action);
        Assert.Empty(snapshot.Grants);
    }

    [AvaloniaFact(SkipUnless = nameof(UsesLinuxManualApprovalFixture), Skip = "The real project capture fixture requires Linux.")]
    public async Task Manual_Build_registration_presents_and_waits_for_both_original_Home_approvals()
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true, enableActualProjectSetup: true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var home = rig.Home;
        await using var runtime = new HomeCoreRuntime(
            [new HomeCoreStateService(home.StateStore), new HomePermissionsCoreService(home.Permissions, home.Profiles)]);
        var approvals = new HomeNativeApprovalWindowOwner(runtime, home.Profiles, home.Permissions);
        var presented = Channel.CreateUnbounded<string>();
        var root = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName, "manual-native-review")).FullName;
        File.WriteAllText(Path.Combine(root, "existing.txt"), "Original project bytes.");
        var graph = rig.Graph;
        var workspace = (await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var manual = new DeveloperManualProjectEntryAdapter(rig.Selections, rig.Reads,
            graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(),
            graph.GetRequiredService<HomeDeveloperProjectSetupJournal>(),
            graph.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
            graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), rig.SavedStore,
            async (requestId, cancellation) =>
            {
                await Dispatcher.UIThread.InvokeAsync<Task>(() => approvals.OpenOriginalAsync(requestId, token),
                    priority: DispatcherPriority.Normal, cancellationToken: cancellation).GetTask().Unwrap();
                await presented.Writer.WriteAsync(requestId, cancellation);
            });
        try
        {
            var operation = rig.Keep(manual.RegisterExistingFolderAsync(workspace.Configuration.StoreId,
                workspace.Configuration.AppFolders["write"].Value, root, token));
            var read = await AcceptDisplayedAsync(HomeDeveloperProjectReadAdmissionSource.ReadAction);
            var setup = await AcceptDisplayedAsync(HomeDeveloperProjectSetupPermissionSource.SetupAction);
            Assert.NotEqual(read, setup);

            var reference = await operation.WaitAsync(token);
            Assert.Equal(manual.RetainedWorkspaceId, reference.WorkspaceId);
            Assert.True((await rig.SavedStore.GetAsync(reference.WorkspaceId, token)).Succeeded);
            Assert.Equal("Original project bytes.", await File.ReadAllTextAsync(Path.Combine(root, "existing.txt"), token));
            var receipt = await home.Permissions.GetSnapshotAsync(cancellationToken: token);
            Assert.Empty(receipt.Grants);
            Assert.Equal(HomePermissionRequestState.Succeeded,
                (await home.Permissions.ReadRequestObservationAsync(read, token))!.State);
            Assert.Equal(HomePermissionRequestState.Succeeded,
                (await home.Permissions.ReadRequestObservationAsync(setup, token))!.State);

            async Task<string> AcceptDisplayedAsync(string action)
            {
                var id = await presented.Reader.ReadAsync(token);
                var request = Assert.IsType<HomePermissionRequest>(await home.Permissions.ReadRequestObservationAsync(id, token));
                Assert.Equal(action, request.Scope.ActionName);
                Assert.Contains(root, request.Impact.ChangePreview);
                Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                Assert.False(operation.IsCompleted);
                var window = Assert.IsAssignableFrom<Window>(approvals.OriginalWindow);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var surface = Assert.IsType<HomeApprovalCuiSurface>(approvals.OriginalSurface);
                Assert.Contains(surface.GetVisualDescendants().OfType<TextBlock>(),
                    control => control.Text?.Contains(root, StringComparison.Ordinal) == true);
                var button = Assert.Single(surface.GetVisualDescendants().OfType<Button>(), item => item.Name == "approval-accept");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return id;
            }
        }
        finally { await approvals.CloseAndDrainAsync(); }
    }

    [LinuxPublicationFact]
    public async Task Optional_Games_setup_decline_keeps_the_unstarted_journal_and_closes_without_replay()
    {
        await using var rig = await Rig.CreateAsync(canonicalSavedProject: true, enableActualProjectSetup: true);
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName, "decline-game-setup")).FullName;
        var source = Path.Combine(root, "Script.cs");
        await File.WriteAllTextAsync(source, "// original independent source", token);
        var graph = rig.Graph;
        var workspace = (await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var journal = graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
        var setups = graph.GetRequiredService<HomeDeveloperProjectSetupPermissionSource>();
        var manual = new DeveloperManualProjectEntryAdapter(rig.Selections, rig.Reads,
            graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(), journal, setups,
            graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), rig.SavedStore,
            (_, _) => Task.CompletedTask);
        var id = workspace.Configuration.StoreId;
        var folder = workspace.Configuration.AppFolders["write"].Value;
        var operation = rig.Keep(manual.TryRegisterGamesFolderAsync(id, folder, root, token));
        var read = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var setup = await rig.DecideNextAsync(operation, HomeDeveloperProjectSetupPermissionSource.SetupAction, HomeApprovalChoice.Decline);
        Assert.Null(await operation);
        Assert.True(manual.RetainedGamesSetupDeclined);
        var setupId = Assert.IsType<Guid>(manual.RetainedSetupId);
        var workspaceId = Assert.IsType<Guid>(manual.RetainedWorkspaceId);
        var actor = Assert.IsType<AuthenticatedResourceActor>(await rig.Home.Profiles.GetCurrentAsync(token));
        var checkpoint = Assert.IsType<DeveloperProjectSetupCheckpoint>(
            await journal.ReadCheckpointAsync(setupId, actor, token));
        Assert.All(checkpoint.Observations, step => Assert.Equal(DeveloperProjectSetupStepState.NotStarted, step.State));
        Assert.False((await rig.SavedStore.GetAsync(workspaceId, token)).Succeeded);
        Assert.Equal("// original independent source", await File.ReadAllTextAsync(source, token));
        Assert.Equal(HomePermissionRequestState.Succeeded,
            (await rig.Home.Permissions.ReadRequestObservationAsync(read.RequestId, token))!.State);
        Assert.Equal(HomePermissionRequestState.Denied,
            (await rig.Home.Permissions.ReadRequestObservationAsync(setup.RequestId, token))!.State);
        Assert.Null(await manual.TryRegisterGamesFolderAsync(id, folder, root, token));
        Assert.Equal(setupId, manual.RetainedSetupId);
        Assert.Equal(workspaceId, manual.RetainedWorkspaceId);
        Assert.Equal(2, rig.Decisions.Count);
        await rig.Keep(setups.CloseAndDrainOriginalSetupsAsync());
        await rig.Keep(rig.Reads.CloseAndDrainOriginalReadsAsync());
    }

    [LinuxPublicationFact]
    public Task Accepted_create_uses_distinct_absent_write_and_cold_captured_read_preserves_exact_bytes() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        Assert.DoesNotContain(source.Capture.OriginalFiles, item => item.RelativePath == Target);
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        Assert.True(write.RequiresAbsentTarget);
        Assert.Equal(HomeDeveloperProjectEditAdmissionSource.CreateAction, request.Scope.ActionName);
        Assert.NotNull(request.Impact.ResourceBinding);
        var scope = Assert.Single(request.Impact.ResourceBinding!.Scopes);
        Assert.Equal(ResourceAccess.Write, scope.Access);
        Assert.Equal("dev.project.file", scope.Kind);
        Assert.StartsWith("dev-file-create:", scope.Id);
        Assert.Equal("absent", scope.Revision);
        Assert.NotEqual(Hash(""), scope.Revision);
        Assert.Equal(Reviewed, write.ReviewedAfterText);
        Assert.Equal(Hash(Reviewed), write.ReviewedAfterSha256);
        Assert.Equal(Encoding.UTF8.GetByteCount(Reviewed), write.ReviewedAfterUtf8Length);
        var genuineFence = rig.RetainFence(rig.Edits.MintOriginalCreateFence(write, Target, Reviewed));
        rig.AssertGenuineManualComposition(genuineFence);
        Assert.Equal(Hash(Reviewed), await rig.Keep(rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token)));
        Assert.Equal(Encoding.UTF8.GetBytes(Reviewed), await File.ReadAllBytesAsync(rig.TargetPath, rig.Token));
        await rig.Keep(write.DisposeAsync().AsTask());
        await rig.Keep(source.Read.DisposeAsync().AsTask());

        var reopened = await rig.OpenReadAsync();
        var file = Assert.Single(reopened.Capture.OriginalFiles, item => item.RelativePath == Target);
        Assert.Equal(Hash(Reviewed), file.ContentSha256);
        Assert.Equal(Reviewed, await rig.Keep(rig.Kernel.ReadOriginalCapturedFileTextAsync(
            reopened.Capture, reopened.Read, Target, rig.Token)));
        var observed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token));
        Assert.NotNull(observed);
        Assert.Equal(HomePermissionRequestState.Succeeded, observed!.State);
        Assert.Equal(2, rig.Decisions.Count(item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction));
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    });

    [LinuxPublicationFact]
    public Task Existing_file_edit_retains_original_before_hash_and_real_write_pipeline() => Run(async rig =>
    {
        const string before = "{\"source\":\"existing\"}\n";
        var source = await rig.OpenReadAsync();
        var operation = rig.Keep(rig.Edits.AcquireOriginalEditAsync(source.Selection, source.Capture,
            Target, Hash(before), Reviewed, rig.Token));
        var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectEditAdmissionSource.EditAction, HomeApprovalChoice.Accept);
        var write = await operation;
        Assert.False(write.RequiresAbsentTarget);
        Assert.Equal(Hash(before), Assert.Single(request.Impact.ResourceBinding!.Scopes).Revision);
        Assert.Equal(Hash(Reviewed), await rig.Keep(rig.Kernel.ApplyOriginalCapturedFileEditAsync(
            source.Capture, source.Read, write, Target, Hash(before), Reviewed, rig.Token)));
        Assert.Equal(Reviewed, await File.ReadAllTextAsync(rig.TargetPath, rig.Token));
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, "{\"source\":\"existing\"}\n");

    [LinuxPublicationFact]
    public Task Same_edit_operation_cannot_adopt_a_different_reviewed_before_revision() => Run(async rig =>
    {
        const string before = "the exact existing source\n";
        var source = await rig.OpenReadAsync();
        var operation = rig.Keep(rig.Edits.AcquireOriginalEditAsync(source.Selection, source.Capture,
            Target, Hash(before), Reviewed, rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectEditAdmissionSource.EditAction, HomeApprovalChoice.Accept);
        await operation;
        await rig.RefusesAsync(() => rig.Edits.AcquireOriginalEditAsync(source.Selection, source.Capture,
            Target, Hash("different reviewed BEFORE"), Reviewed, rig.Token));
        Assert.Equal(before, await File.ReadAllTextAsync(rig.TargetPath, rig.Token));
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.EditAction);
    }, "the exact existing source\n");

    [LinuxPublicationFact]
    public Task Read_only_and_declined_create_do_not_publish_or_report_success() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, null!, Target, Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
        var operation = rig.Keep(rig.Edits.AcquireOriginalCreateAsync(source.Selection, source.Capture, Target, Reviewed, rig.Token));
        var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectEditAdmissionSource.CreateAction, HomeApprovalChoice.Decline);
        Assert.Contains(Target, request.Impact.ChangePreview);
        Assert.Contains(Reviewed, request.Impact.ChangePreview);
        await rig.RefusesAsync(() => operation);
        Assert.False(File.Exists(rig.TargetPath));
        var observed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token));
        Assert.NotNull(observed);
        Assert.Equal(HomePermissionRequestState.Denied, observed!.State);
        Assert.NotEqual(HomePermissionRequestState.Succeeded, observed.State);
    });

    [LinuxPublicationFact]
    public Task Existing_zero_byte_target_is_not_an_absent_target_or_a_create_grant() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        var existing = Assert.Single(source.Capture.OriginalFiles, item => item.RelativePath == Target);
        Assert.Equal(0, existing.SizeBytes);
        Assert.Equal(Hash(""), existing.ContentSha256);
        await rig.RefusesAsync(() => rig.Edits.AcquireOriginalCreateAsync(
            source.Selection, source.Capture, Target, Reviewed, rig.Token));
        Assert.Empty(await File.ReadAllBytesAsync(rig.TargetPath, rig.Token));
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, "");

    [LinuxPublicationFact]
    public Task Create_cannot_create_a_missing_parent_directory() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        await rig.RefusesAsync(() => rig.Edits.AcquireOriginalCreateAsync(source.Selection, source.Capture,
            "not-captured/site.project.json", Reviewed, rig.Token), unsupportedCapability: true);
        Assert.False(Directory.Exists(Path.Combine(rig.ProjectRoot, "not-captured")));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    });

    [LinuxPublicationFact]
    public Task Existing_captured_nested_parent_is_explicitly_unsupported_and_never_adopted() => Run(async rig =>
    {
        // This dependency intentionally supports direct project-root leaves only. An existing
        // captured folder is not a grant to adopt whichever inode later occupies its pathname.
        var nested = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "nested")).FullName;
        var nestedSeed = Path.Combine(nested, "existing.txt");
        const string original = "existing nested source remains untouched\n";
        await File.WriteAllTextAsync(nestedSeed, original, rig.Token);
        var source = await rig.OpenReadAsync();
        Assert.Contains("nested", source.Capture.OriginalFolderPaths);
        Assert.Contains(source.Capture.OriginalFiles, item => item.RelativePath == "nested/existing.txt");
        await rig.RefusesAsync(() => rig.Edits.AcquireOriginalCreateAsync(source.Selection, source.Capture,
            "nested/" + Target, Reviewed, rig.Token), unsupportedCapability: true);
        Assert.False(File.Exists(Path.Combine(nested, Target)));
        Assert.Equal(original, await File.ReadAllTextAsync(nestedSeed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    });

    [LinuxPublicationFact]
    public Task Closed_real_write_admission_cannot_publish_later() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        await rig.Keep(write.DisposeAsync().AsTask());
        await rig.AssertUnpublishedRequestAsync(request);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
    });

    [LinuxPublicationFact]
    public Task Target_appearing_after_review_is_preserved_and_create_refuses() => Run(async rig =>
    {
        // This is a deterministic after-review/before-apply race, not a during-staging claim.
        var source = await rig.OpenReadAsync();
        var (write, _) = await rig.CreateAdmissionAsync(source, Reviewed);
        const string sentinel = "another writer owns this target\n";
        await File.WriteAllTextAsync(rig.TargetPath, sentinel, rig.Token);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token));
        Assert.Equal(sentinel, await File.ReadAllTextAsync(rig.TargetPath, rig.Token));
        Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
    });

    [LinuxPublicationFact]
    public Task Reviewed_create_cannot_change_payload_or_target() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed + "unreviewed", rig.Token));
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, "different.json", Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "different.json")));
        await rig.CloseUnpublishedWriteAsync(write, request);
    });

    [LinuxPublicationFact]
    public Task Another_real_Home_owner_cannot_validate_or_mint_from_foreign_create_admission() => Run(async first =>
    {
        await Run(async second =>
        {
            var source = await first.OpenReadAsync();
            var other = await second.OpenReadAsync();
            var (foreign, _) = await second.CreateAdmissionAsync(other, Reviewed);
            var foreignFence = second.RetainFence(second.Edits.MintOriginalCreateFence(foreign, Target, Reviewed));
            second.AssertGenuineManualComposition(foreignFence);
            Assert.False(first.FenceAuthority.IsIssuedOriginal(foreignFence));
            var writer = Assert.IsType<WorkspaceToolService>(first.Graph.GetRequiredService<IWorkspaceToolService>());
            var foreignFenceError = Assert.Throws<UnauthorizedAccessException>(() => writer.AcquireOriginalInvocation(foreignFence));
            first.Expect(foreignFenceError);
            await first.RefusesAsync(() => first.Edits.ValidateOriginalCreateAsync(
                source.Selection, source.Capture, Target, foreign, first.Token));
            var error = Assert.Throws<UnauthorizedAccessException>(() => first.Edits.MintOriginalCreateFence(foreign, Target, Reviewed));
            first.Expect(error);
            await first.RefusesAsync(() => first.Kernel.ApplyOriginalCapturedFileCreateAsync(
                source.Capture, source.Read, foreign, Target, Reviewed, first.Token));
            Assert.False(File.Exists(first.TargetPath));
            Assert.False(File.Exists(second.TargetPath));
        });
    });

    [LinuxPublicationFact]
    public Task Actual_caller_block_after_accept_refuses_the_uncompleted_create_claim() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        Assert.True((await rig.Keep(rig.Home.Permissions.BlockCallerAsync(request.Caller.CallerId, rig.Token))).Succeeded);
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(request.RequestId, rig.Token)));
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
    });

    [LinuxPublicationFact]
    public Task Actual_native_root_replacement_after_accept_refuses_without_touching_replacement() => Run(async rig =>
    {
        var source = await rig.OpenReadAsync();
        var (write, _) = await rig.CreateAdmissionAsync(source, Reviewed);
        var heldRoot = rig.ProjectRoot + "-held-original";
        Directory.Move(rig.ProjectRoot, heldRoot);
        Directory.CreateDirectory(rig.ProjectRoot);
        const string sentinel = "replacement root belongs to another writer";
        await File.WriteAllTextAsync(rig.SeedPath, sentinel, rig.Token);
        try
        {
            await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
                source.Capture, source.Read, write, Target, Reviewed, rig.Token));
            Assert.False(File.Exists(rig.TargetPath));
            Assert.Equal(sentinel, await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
            Assert.False(File.Exists(Path.Combine(heldRoot, Target)));
        }
        catch { rig.PreserveStorage = true; throw; }
        finally
        {
            if (!rig.PreserveStorage)
            {
                Directory.Delete(rig.ProjectRoot, true);
                Directory.Move(heldRoot, rig.ProjectRoot);
            }
        }
    });

    [LinuxPublicationFact]
    public Task Existing_edit_refuses_changed_native_before_bytes_and_preserves_external_change() => Run(async rig =>
    {
        const string before = "reviewed BEFORE\n";
        var source = await rig.OpenReadAsync();
        var operation = rig.Keep(rig.Edits.AcquireOriginalEditAsync(source.Selection, source.Capture,
            Target, Hash(before), Reviewed, rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectEditAdmissionSource.EditAction, HomeApprovalChoice.Accept);
        var write = await operation;
        const string changed = "external revision after review\n";
        await File.WriteAllTextAsync(rig.TargetPath, changed, rig.Token);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileEditAsync(
            source.Capture, source.Read, write, Target, Hash(before), Reviewed, rig.Token));
        Assert.Equal(changed, await File.ReadAllTextAsync(rig.TargetPath, rig.Token));
    }, "reviewed BEFORE\n");

    [LinuxPublicationFact]
    public Task Registered_saved_project_create_edit_and_cold_reopen_keep_exact_canonical_source() => Run(async rig =>
    {
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        var registry = await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token);
        var source = await rig.OpenRegisteredReadAsync();
        rig.AssertRegisteredDescriptor(source);
        var (create, createRequest) = await rig.CreateAdmissionAsync(source, Reviewed);
        rig.AssertRegisteredWriteScope(createRequest);
        Assert.Equal(Hash(Reviewed), await rig.Keep(rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, create, Target, Reviewed, rig.Token)));
        await rig.Keep(create.DisposeAsync().AsTask());
        await rig.Keep(source.Read.DisposeAsync().AsTask());

        const string edited = "{\"source\":\"same canonical saved project\",\"revision\":2}\n";
        var reopened = await rig.OpenRegisteredReadAsync();
        rig.AssertRegisteredDescriptor(reopened);
        Assert.Equal(Reviewed, await rig.Keep(rig.Kernel.ReadOriginalCapturedFileTextAsync(
            reopened.Capture, reopened.Read, Target, rig.Token)));
        var editing = rig.Keep(rig.Edits.AcquireOriginalEditAsync(reopened.Selection, reopened.Capture,
            Target, Hash(Reviewed), edited, rig.Token));
        var editRequest = await rig.DecideNextAsync(editing, HomeDeveloperProjectEditAdmissionSource.EditAction, HomeApprovalChoice.Accept);
        var edit = await editing;
        rig.AssertRegisteredWriteScope(editRequest);
        Assert.Equal(Hash(edited), await rig.Keep(rig.Kernel.ApplyOriginalCapturedFileEditAsync(
            reopened.Capture, reopened.Read, edit, Target, Hash(Reviewed), edited, rig.Token)));
        await rig.Keep(edit.DisposeAsync().AsTask());
        await rig.Keep(reopened.Read.DisposeAsync().AsTask());

        var cold = await rig.OpenRegisteredReadAsync();
        rig.AssertRegisteredDescriptor(cold);
        Assert.Equal(edited, await rig.Keep(rig.Kernel.ReadOriginalCapturedFileTextAsync(cold.Capture, cold.Read, Target, rig.Token)));
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.Equal(registry, await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token));
        var listed = await rig.Keep(rig.SavedStore.ListAsync(rig.Token));
        Assert.True(listed.Succeeded);
        Assert.Equal(rig.Saved.Reference.WorkspaceId, Assert.Single(listed.Value!).WorkspaceId);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, ".9to1-sites-index.json")));
        Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_requires_a_real_unique_Files_registration() => Run(async rig =>
    {
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync());
        Assert.Empty(rig.Decisions);
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
    }, canonicalSavedProject: true, registerSavedProject: false);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_duplicate_actual_persisted_registration_rows() => Run(async rig =>
    {
        // Copy one actual emitted row to simulate corrupt persisted registry state. No synthetic
        // owner, grant or native read is installed, and the real registry must reject ambiguity.
        var envelope = JsonNode.Parse(await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token))!.AsObject();
        var bindings = envelope["state"]!["bindings"]!.AsArray();
        var actual = Assert.Single(bindings, node => node?["owningAppId"]?.GetValue<string>() ==
            "dev.project." + rig.Saved.Reference.ProjectId.ToString("N"));
        bindings.Add(actual!.DeepClone());
        var corrupt = Encoding.UTF8.GetBytes(envelope.ToJsonString());
        await File.WriteAllBytesAsync(rig.SavedRegistryPath, corrupt, rig.Token);
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync());
        Assert.Empty(rig.Decisions);
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Equal(corrupt, await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_never_falls_back_when_its_configured_saved_store_is_absent() => Run(async rig =>
    {
        // This genuine project/registration exists, but this issuer retained its original three-arg
        // path-only composition. The explicit registered API must refuse its unavailable owner.
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(), unsupportedCapability: true);
        Assert.Empty(rig.Decisions);
        Assert.False(File.Exists(rig.TargetPath));
    }, canonicalSavedProject: true, bindSavedStore: false);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_a_foreign_actual_store_workspace() => Run(async rig =>
    {
        // The other real store emits valid metadata with the same registered project/root. Its
        // distinct workspace does not exist in the configured canonical store and grants nothing.
        var foreign = await rig.CreateForeignSavedReferenceAsync();
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(foreign));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_unregistered_project_identity() => Run(async rig =>
    {
        var otherId = Guid.NewGuid();
        var proposed = rig.Saved with
        {
            Reference = rig.Saved.Reference with { ProjectId = otherId },
            Project = rig.Saved.Project with { ProjectId = otherId }
        };
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(proposed));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Empty(rig.Decisions);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_an_existing_but_different_root() => Run(async rig =>
    {
        var wrongRoot = Directory.CreateDirectory(rig.ProjectRoot + "-other").FullName;
        var sentinel = Path.Combine(wrongRoot, "existing.txt");
        await File.WriteAllTextAsync(sentinel, "another root remains unchanged", rig.Token);
        var proposed = rig.Saved with { Root = rig.Saved.Root with { Location = wrongRoot } };
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(proposed));
        Assert.False(File.Exists(Path.Combine(wrongRoot, Target)));
        Assert.Equal("another root remains unchanged", await File.ReadAllTextAsync(sentinel, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_changed_repository_identity_with_the_same_binding_and_root() => Run(async rig =>
    {
        var repository = Assert.IsType<DeveloperSourceControlBinding>(rig.Saved.Repository);
        var changed = repository with { CanonicalRepositoryId = "another-canonical-repository" };
        var proposed = rig.Saved with
        {
            Repository = changed,
            Workspace = rig.Saved.Workspace with { SourceControlBindings = [changed] }
        };
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(proposed));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Single(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
        Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Hud_review_origin_checks_the_real_registered_files_and_nested_absence_without_authorizing_a_write() => Run(async rig =>
    {
        var project = rig.ProjectRoot;
        Directory.CreateDirectory(Path.Combine(project, "Hud"));
        Directory.CreateDirectory(Path.Combine(project, "scenes"));
        const string hud = "<Cui><Container Type=\"Canvas\" /></Cui>";
        const string scene = "[gd_scene format=3]\n[node name=\"Main\" type=\"Node2D\"]\n";
        const string csproj = "<Project Sdk=\"Godot.NET.Sdk/4.7.2\" />";
        await File.WriteAllTextAsync(Path.Combine(project, "Hud", "Starter.cui"), hud, rig.Token);
        await File.WriteAllTextAsync(Path.Combine(project, "scenes", "main.tscn"), scene, rig.Token);
        await File.WriteAllTextAsync(Path.Combine(project, "Game.csproj"), csproj, rig.Token);
        var source = await rig.OpenRegisteredReadAsync();
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(source.Selection);
        var actor = descriptor.OriginalActor;
        static string DigestOf(char c) => new(c, 64);
        var intent = new HomeGamesHudAttachmentIntent(Guid.NewGuid(), rig.FilesStoreId, rig.Saved.Reference.ProjectId,
            rig.Saved.Reference.ProjectRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(rig.Selections.GetOriginalReadScopes(source.Selection)).Revision, "Hud/Starter.cui", Hash(hud),
            "hud.primary", DigestOf('a'), DigestOf('b'), DigestOf('c'), DigestOf('d'), DigestOf('e'),
            DateTimeOffset.UtcNow.AddMinutes(2), GamesHudAttachmentRecoveryShape.ClosedFootprint(
                "Game.csproj", "scenes/main.tscn", GamesSavedHudPlayDeclaration.CompanionSha256,
                GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, Hash(csproj), DigestOf('1'),
                Hash(scene), DigestOf('2')).ToImmutableArray());
        var owner = rig.Selections.GetOriginalGamesHudWriteScopeResolver();
        Assert.Same(owner, rig.Selections.GetOriginalGamesHudWriteScopeResolver());
        Assert.False((await owner.EvaluateAsync(actor, HomeGamesHudAttachmentIntent.HomeAction,
            intent.DescribeHomeScope(), rig.Token)).Allowed);
        var original = await rig.Keep(owner.ObserveExactReviewAsync(source.Selection, source.Capture, intent, rig.Token));
        await using var heldLifetime = Assert.IsAssignableFrom<IAsyncDisposable>(original);
        Assert.False(owner.IsIssuedOriginalWrite(new SelfReportedHudWrite(original.OriginalScope), actor,
            HomeGamesHudAttachmentIntent.HomeAction, original.OriginalScope));
        Assert.False(owner.IsIssuedOriginalWrite(original, actor,
            HomeGamesHudAttachmentIntent.HomeAction, (intent with { ManagedAssemblySha256 = DigestOf('3') }).DescribeHomeScope()));
        Assert.True((await rig.Keep(owner.EvaluateOriginalWriteAsync(original, actor,
            HomeGamesHudAttachmentIntent.HomeAction, original.OriginalScope, rig.Token).AsTask())).Allowed);
        // A test-only checkpoint shape establishes no authority. The actual
        // Files owner still reads and checks the genuine Linux targets.
        var checkpoint = new HomeGamesHudAttachmentCheckpoint(intent, actor, Guid.NewGuid().ToString("N"),
            original.OriginalScope.Revision, 1, new(0, false));
        Assert.Equal(GamesHudRecoveryProgress.MatchesRecordedPrefix,
            await rig.Keep(owner.InspectExactOwnedProgressAsync(original, actor, checkpoint, rig.Token)));
        Assert.Equal(GamesHudRecoveryProgress.Hold,
            await rig.Keep(owner.InspectExactOwnedProgressAsync(new SelfReportedHudWrite(original.OriginalScope), actor, checkpoint, rig.Token)));
        var manifest = Path.Combine(project, "Hud", "9to1-game-hud-runtime.sha256");
        var companion = Path.Combine(project, "GameCuiHud.cs");
        Assert.False(File.Exists(manifest));
        Assert.False(File.Exists(companion));

        async Task RefusesWithoutHomeEffectAsync(IOriginalCanonicalWriteContext context)
        {
            var refusal = await rig.Keep(owner.EvaluateOriginalWriteAsync(context, actor,
                HomeGamesHudAttachmentIntent.HomeAction, context.OriginalScope, rig.Token).AsTask());
            Assert.False(refusal.Allowed);
            Assert.Equal("ORIGINAL_HUD_REVIEW_REFUSED", refusal.Code);
            Assert.False(owner.IsIssuedOriginalWrite(context, actor,
                HomeGamesHudAttachmentIntent.HomeAction, context.OriginalScope));
            Assert.False(File.Exists(companion));
            var home = await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token);
            Assert.Empty(home.Grants);
            Assert.DoesNotContain(home.RecentAuditEvents, audit =>
                audit.ActionName == HomeGamesHudAttachmentIntent.HomeAction);
            Assert.DoesNotContain(rig.Decisions, request =>
                request.Scope.ActionName == HomeGamesHudAttachmentIntent.HomeAction ||
                request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
        }

        // External conflict in the disposable fixture after the exact observation.
        // The same parent may not overwrite the genuinely present file.
        await File.WriteAllTextAsync(manifest, "synthetic existing target", rig.Token);
        Assert.Equal(GamesHudRecoveryProgress.Hold,
            await rig.Keep(owner.InspectExactOwnedProgressAsync(original, actor, checkpoint, rig.Token)));
        await RefusesWithoutHomeEffectAsync(original);
        Assert.Equal("synthetic existing target", await File.ReadAllTextAsync(manifest, rig.Token));
        File.Delete(manifest);
        // Returning the target to its previous shape never revives the old review.
        await RefusesWithoutHomeEffectAsync(original);

        // A distinct fresh review exercises replacement of the held parent itself,
        // not a short-circuit on the previously invalidated lease.
        var freshSource = await rig.OpenRegisteredReadAsync();
        var freshIntent = intent with { OperationId = Guid.NewGuid(),
            PhysicalRootBindingSha256 = Assert.Single(rig.Selections.GetOriginalReadScopes(freshSource.Selection)).Revision };
        var fresh = await rig.Keep(owner.ObserveExactReviewAsync(freshSource.Selection, freshSource.Capture, freshIntent, rig.Token));
        await using var freshLifetime = Assert.IsAssignableFrom<IAsyncDisposable>(fresh);
        Assert.True((await rig.Keep(owner.EvaluateOriginalWriteAsync(fresh, actor,
            HomeGamesHudAttachmentIntent.HomeAction, fresh.OriginalScope, rig.Token).AsTask())).Allowed);
        var heldParent = Path.Combine(project, "Hud");
        var oldParent = Path.Combine(project, "original-hud");
        Directory.Move(heldParent, oldParent);
        Directory.CreateDirectory(heldParent);
        await File.WriteAllTextAsync(Path.Combine(heldParent, "Starter.cui"), hud, rig.Token);
        // An identically spelled replacement parent and matching bytes are not
        // authority to publish through the retained Linux descriptor.
        await RefusesWithoutHomeEffectAsync(fresh);
        Assert.False(File.Exists(manifest));
        Assert.False(File.Exists(Path.Combine(oldParent, "9to1-game-hud-runtime.sha256")));
        Assert.Equal(hud, await File.ReadAllTextAsync(Path.Combine(oldParent, "Starter.cui"), rig.Token));
        Assert.Equal(hud, await File.ReadAllTextAsync(Path.Combine(heldParent, "Starter.cui"), rig.Token));
        Assert.Equal(scene, await File.ReadAllTextAsync(Path.Combine(project, "scenes", "main.tscn"), rig.Token));
        Assert.Equal(csproj, await File.ReadAllTextAsync(Path.Combine(project, "Game.csproj"), rig.Token));
        // Run independently drains both leases and all genuine Files custody.
        // Unknown acquisition/cleanup faults still fail the entire fixture.
    }, canonicalSavedProject: true);

    private sealed record SelfReportedHudWrite(ResourceScope OriginalScope) : IOriginalCanonicalWriteContext;

    [LinuxPublicationFact]
    public Task Coherent_public_saved_project_snapshot_cannot_override_real_metadata_after_read_accept() => Run(async rig =>
    {
        var changed = rig.Saved.Project with { Name = "coherent caller snapshot but not the saved project" };
        var proposed = rig.Saved with { Project = changed, Workspace = rig.Saved.Workspace with { Projects = [changed] } };
        await rig.RefusesAsync(() => rig.OpenRegisteredReadAsync(proposed));
        Assert.Single(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
        Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
        Assert.False(File.Exists(rig.TargetPath));
        var actual = await rig.Keep(rig.SavedStore.GetAsync(rig.Saved.Reference.WorkspaceId, rig.Token));
        Assert.True(actual.Succeeded);
        Assert.Equal(rig.Saved.Project.Name, Assert.Single(actual.Value!.Projects).Name);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_metadata_is_not_parsed_before_the_actual_home_read_decision() => Run(async rig =>
    {
        var original = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        const string invalid = "this is not a workspace JSON document";
        await File.WriteAllTextAsync(rig.SavedMetadataPath, invalid, rig.Token);
        try
        {
            // The configured directory and real registration are known, while metadata content is
            // deliberately invalid. Selection and the pending prompt must precede native parsing.
            var selection = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(
                rig.FilesStoreId, rig.Saved, rig.Token));
            var acquiring = rig.Keep(rig.Reads.AcquireOriginalAsync(selection, rig.Token));
            var pending = await rig.ObservePendingAsync(acquiring, HomeDeveloperProjectReadAdmissionSource.ReadAction);
            Assert.False(acquiring.IsCompleted);
            Assert.Equal(invalid, await File.ReadAllTextAsync(rig.SavedMetadataPath, rig.Token));
            Assert.True((await rig.Keep(rig.Home.Permissions.DecideAsync(pending.RequestId, HomeApprovalChoice.Accept,
                cancellationToken: rig.Token))).Succeeded);
            rig.Decisions.Add(pending);
            await rig.RefusesInvalidSavedMetadataAsync(async () =>
            {
                var read = await acquiring;
                await rig.Keep(rig.Selections.CaptureOriginalAsync(selection, read, rig.Token));
            });
            Assert.Single(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
            Assert.False(File.Exists(rig.TargetPath));
            Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
        }
        catch { rig.PreserveStorage = true; throw; }
        finally { if (!rig.PreserveStorage) await File.WriteAllBytesAsync(rig.SavedMetadataPath, original, rig.Token); }
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_actual_saved_revision_change_after_write_review() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        var saved = await rig.Keep(rig.SavedStore.SaveAsync(rig.Saved.Workspace with
        {
            Projects = [rig.Saved.Project with { Revision = rig.Saved.Project.Revision + 1 }]
        }, rig.Saved.Workspace.Revision, rig.Token));
        Assert.True(saved.Succeeded);
        Assert.True(saved.Value!.Revision > rig.Saved.Workspace.Revision);
        var changed = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Equal(changed, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        await rig.CloseUnpublishedWriteAsync(write, request);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_same_bytes_metadata_inode_replacement_after_review() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        var replacement = await rig.ReplaceObservedFileAsync(rig.SavedMetadataPath);
        try
        {
            await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
                source.Capture, source.Read, write, Target, Reviewed, rig.Token));
            Assert.False(File.Exists(rig.TargetPath));
            Assert.Equal(replacement.Bytes, await File.ReadAllBytesAsync(replacement.Path, rig.Token));
            await rig.CloseUnpublishedWriteAsync(write, request);
        }
        catch { rig.PreserveStorage = true; throw; }
        finally { if (!rig.PreserveStorage) rig.RestoreObservedFile(replacement); }
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_same_bytes_registry_inode_replacement_after_review() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        var replacement = await rig.ReplaceObservedFileAsync(rig.SavedRegistryPath);
        try
        {
            await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
                source.Capture, source.Read, write, Target, Reviewed, rig.Token));
            Assert.False(File.Exists(rig.TargetPath));
            Assert.Equal(replacement.Bytes, await File.ReadAllBytesAsync(replacement.Path, rig.Token));
            await rig.CloseUnpublishedWriteAsync(write, request);
        }
        catch { rig.PreserveStorage = true; throw; }
        finally { if (!rig.PreserveStorage) rig.RestoreObservedFile(replacement); }
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_saved_source_refuses_actual_registration_revision_change_after_review() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var (write, request) = await rig.CreateAdmissionAsync(source, Reviewed);
        await rig.RegisterSavedProjectAsync();
        var changed = await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token);
        await rig.RefusesAsync(() => rig.Kernel.ApplyOriginalCapturedFileCreateAsync(
            source.Capture, source.Read, write, Target, Reviewed, rig.Token));
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Equal(changed, await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token));
        await rig.CloseUnpublishedWriteAsync(write, request);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Registered_native_source_refuses_foreign_actual_Files_issuer_and_saved_store_pairs() => Run(async first =>
    {
        await Run(async second =>
        {
            var firstSource = await first.OpenRegisteredReadAsync();
            var secondSource = await second.OpenRegisteredReadAsync();
            first.AssertRegisteredDescriptor(firstSource);
            second.AssertRegisteredDescriptor(secondSource);
            Assert.NotSame(first.Selections, second.Selections);
            Assert.NotSame(first.SavedStore, second.SavedStore);
            var firstMetadata = await File.ReadAllBytesAsync(first.SavedMetadataPath, first.Token);
            var secondMetadata = await File.ReadAllBytesAsync(second.SavedMetadataPath, second.Token);

            // A genuine READ from the first graph cannot be paired with the second graph's
            // genuine descriptor supplier. This is an owner mismatch, not a forged interface.
            var foreignIssuer = first.RetainRegisteredNativeSource(first.Kernel.CreateOriginalRegisteredProjectNativeSource(
                () => second.Selections, second.SavedStore));
            await first.RefusesForeignRegisteredOwnerAsync(() => foreignIssuer.CaptureRegisteredOriginalWithinSourceAsync(
                firstSource.Selection, firstSource.Read, body => body(), task => first.Keep(task), first.Token));

            // Keeping the correct Files issuer still cannot substitute another actual store.
            var foreignStore = first.RetainRegisteredNativeSource(first.Kernel.CreateOriginalRegisteredProjectNativeSource(
                () => first.Selections, second.SavedStore));
            await first.RefusesForeignRegisteredOwnerAsync(() => foreignStore.CaptureRegisteredOriginalWithinSourceAsync(
                firstSource.Selection, firstSource.Read, body => body(), task => first.Keep(task), first.Token));
            await first.CloseRegisteredNativeSourcesAsync();

            Assert.Single(first.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
            Assert.Single(second.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
            Assert.DoesNotContain(first.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
            Assert.DoesNotContain(second.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
            Assert.False(File.Exists(first.TargetPath));
            Assert.False(File.Exists(second.TargetPath));
            Assert.Equal(firstMetadata, await File.ReadAllBytesAsync(first.SavedMetadataPath, first.Token));
            Assert.Equal(secondMetadata, await File.ReadAllBytesAsync(second.SavedMetadataPath, second.Token));
        }, canonicalSavedProject: true);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public async Task Manual_editor_CREATE_and_cold_read_use_real_registered_absent_approval_for_nonempty_and_empty_files()
    {
        foreach (var reviewed in new[] { Reviewed, "" })
            await Run(async rig =>
            {
                var owner = ManualEditor(rig);
                var preview = rig.Keep(owner.PreviewCreateAsync(rig.Saved, Target, rig.Token));
                await rig.DecideNextAsync(preview, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
                await preview; Assert.False(File.Exists(rig.TargetPath));
                Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
                var create = rig.Keep(owner.CreateAsync(rig.Saved, Target, reviewed, rig.Token));
                await rig.DecideNextAsync(create, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
                var request = await rig.DecideNextAsync(create, HomeDeveloperProjectEditAdmissionSource.CreateAction, HomeApprovalChoice.Accept);
                Assert.Equal(DeveloperProjectSourceWriteRevision.Absent, Assert.Single(request.Impact.ResourceBinding!.Scopes).Revision);
                Assert.Equal(Hash(reviewed), await create);
                var cold = rig.Keep(owner.ReadAsync(rig.Saved, Target, rig.Token));
                await rig.DecideNextAsync(cold, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
                var read = await cold; Assert.Equal(reviewed, read.Text); Assert.Equal(Hash(reviewed), read.Sha256);
                Assert.Equal(Encoding.UTF8.GetBytes(reviewed), await File.ReadAllBytesAsync(rig.TargetPath, rig.Token));
                Assert.Equal(3, rig.Decisions.Count(decision => decision.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction));
                Assert.Single(rig.Decisions, decision => decision.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
            }, canonicalSavedProject: true);
    }

    [LinuxPublicationFact]
    public Task Manual_editor_CREATE_decline_closes_actual_admissions_without_publishing() => Run(async rig =>
    {
        var create = rig.Keep(ManualEditor(rig).CreateAsync(rig.Saved, Target, Reviewed, rig.Token));
        await rig.DecideNextAsync(create, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var request = await rig.DecideNextAsync(create, HomeDeveloperProjectEditAdmissionSource.CreateAction, HomeApprovalChoice.Decline);
        await rig.RefusesAsync(() => create); Assert.False(File.Exists(rig.TargetPath));
        var observed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token));
        Assert.Equal(HomePermissionRequestState.Denied, observed!.State);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Interactive_CREATE_expected_refusals_publish_no_bytes_and_join_the_real_Home_originals() => Run(async rig =>
    {
        var owner = ManualEditor(rig);
        var seed = Path.Combine(rig.ProjectRoot, "seed.txt");
        var before = await File.ReadAllBytesAsync(seed, rig.Token);
        var duplicate = rig.Keep(owner.TryCreateInteractiveAsync(rig.Saved, "seed.txt", Reviewed, rig.Token));
        await rig.DecideNextAsync(duplicate, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var collision = await duplicate;
        Assert.Equal(DeveloperSourceCreateRefusal.ExistingEntry, collision.Refusal);
        Assert.Null(collision.Sha256);
        Assert.DoesNotContain(rig.Decisions, request => request.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);

        var create = rig.Keep(owner.TryCreateInteractiveAsync(rig.Saved, Target, Reviewed, rig.Token));
        await rig.DecideNextAsync(create, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var request = await rig.DecideNextAsync(create, HomeDeveloperProjectEditAdmissionSource.CreateAction, HomeApprovalChoice.Decline);
        var declined = await create;
        Assert.Equal(DeveloperSourceCreateRefusal.WriteDeclined, declined.Refusal);
        Assert.Null(declined.Sha256);
        var observed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token));
        Assert.Equal(HomePermissionRequestState.Denied, observed!.State);
        await rig.Edits.CloseAndDrainOriginalEditsAsync();
        Assert.False(File.Exists(rig.TargetPath));
        Assert.Equal(before, await File.ReadAllBytesAsync(seed, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_editor_CREATE_refuses_empty_file_appearing_after_review_without_requesting_overwrite() => Run(async rig =>
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This interference fixture changes actual Linux file modes.");
        var owner = ManualEditor(rig);
        var preview = rig.Keep(owner.PreviewCreateAsync(rig.Saved, Target, rig.Token));
        await rig.DecideNextAsync(preview, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept); await preview;
        await File.WriteAllTextAsync(rig.TargetPath, "", rig.Token); // external interference, never the publication writer
        File.SetUnixFileMode(rig.TargetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var create = rig.Keep(owner.CreateAsync(rig.Saved, Target, Reviewed, rig.Token));
        await rig.DecideNextAsync(create, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.RefusesAsync(() => create);
        Assert.Equal("", await File.ReadAllTextAsync(rig.TargetPath, rig.Token));
        Assert.DoesNotContain(rig.Decisions, decision => decision.Scope.ActionName == HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_editor_CREATE_refuses_a_substituted_saved_root_before_read_or_write_approval() => Run(async rig =>
    {
        var substitute = rig.Saved with { Root = rig.Saved.Root with { Location = Path.Combine(rig.ProjectRoot, "different-root") } };
        await rig.RefusesAsync(() => ManualEditor(rig).PreviewCreateAsync(substitute, Target, rig.Token));
        Assert.Empty(rig.Decisions); Assert.False(File.Exists(rig.TargetPath));
    }, canonicalSavedProject: true);

    private static DeveloperManualSourceEditOwner ManualEditor(Rig rig) => new(
        rig.Graph.GetRequiredService<NativeFilesWorkspaceService>(), rig.Selections, rig.Reads, rig.Edits, rig.Kernel);

    [LinuxPublicationFact]
    public Task Manual_console_Run_without_Task_uses_real_Home_review_executor_output_and_releases_Home_before_exit() => Run(async rig =>
    {
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var operation = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var request = await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var scope = Assert.Single(request.Impact.ResourceBinding!.Scopes);
        Assert.Equal("dev.project.console", scope.Kind); Assert.Equal(ResourceAccess.Execute, scope.Access);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "manual-finished.txt")));
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(rig.ProjectRoot, "manual-started.txt")) && deadline.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(10, rig.Token);
        Assert.True(File.Exists(Path.Combine(rig.ProjectRoot, "manual-started.txt")));
        Assert.False(operation.IsCompleted);
        // This actual Home store read must complete while the original process is still waiting.
        // Holding the Home entry until process exit would block it for the declared two seconds.
        await rig.Keep(rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).WaitAsync(TimeSpan.FromSeconds(1), rig.Token);
        Assert.False(operation.IsCompleted);
        var observed = await operation;
        Assert.True(observed.ProcessSucceeded); Assert.True(observed.CleanupCompleted); Assert.Empty(observed.OriginalErrors);
        Assert.NotNull(observed.OperationId); Assert.NotEqual(Guid.Empty, observed.OperationId);
        Assert.Equal(choice.Configuration.Id, observed.ConfigurationId); Assert.Equal(choice.DefinitionSha256, observed.DefinitionSha256);
        Assert.Equal("manual-ready", observed.Process!.StandardOutput); Assert.Equal("manual-error", observed.Process.StandardError);
        Assert.Equal(0, observed.Process.ExitCode); Assert.False(observed.Process.TimedOut);
        var effect = Assert.Single(observed.PhysicalOutcome!.Effects);
        Assert.Equal(WorkspaceToolEffectKind.ProcessStart, effect.Kind); Assert.Equal(rig.ProjectRoot, effect.CanonicalTarget);
        Assert.True(effect.Admitted && effect.EffectKnown && effect.TerminalOutcomeKnown); Assert.NotNull(effect.ProcessId);
        Assert.Equal(HomePermissionRequestState.Succeeded, (await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token)))!.State);
        Assert.Null(rig.Graph.GetService<Func<IWorkspaceOriginalProcessStartConsentSource>>());
        Assert.Same(rig.Runs, rig.Graph.GetRequiredService<IWorkspaceManualProcessFinalFenceValidator>());
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName is HomeDeveloperProjectEditAdmissionSource.EditAction or HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true, manualRunCommand: "printf started > manual-started.txt; sleep 2; printf 'manual-ready'; printf 'manual-error' >&2; printf finished > manual-finished.txt");

    [LinuxPublicationFact]
    public Task Manual_console_Run_declined_execution_preserves_READ_and_never_starts_the_command() => Run(async rig =>
    {
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var operation = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Decline);
        var observed = await operation;
        Assert.False(observed.ProcessSucceeded); Assert.Null(observed.Process); Assert.Null(observed.PhysicalOutcome);
        Assert.NotEmpty(observed.OriginalErrors);
        foreach (var error in observed.OriginalErrors)
        {
            Assert.All(OriginalLeaves(error), cause => Assert.IsType<UnauthorizedAccessException>(cause));
            rig.Expect(error);
        }
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "manual-started.txt")));
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
    }, canonicalSavedProject: true, manualRunCommand: "printf started > manual-started.txt");

    [LinuxPublicationFact]
    public Task Manual_Run_retirement_stops_the_original_process_before_its_declared_timeout_and_preserves_cancellation() => Run(async rig =>
    {
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var operation = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var started = Path.Combine(rig.ProjectRoot, "manual-started.txt"); var deadline = Stopwatch.StartNew();
        while (!File.Exists(started) && deadline.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10, rig.Token);
        Assert.True(File.Exists(started)); Assert.False(operation.IsCompleted);
        rig.ProcessOwner.RequestOriginalRetirement();
        var observed = await operation.WaitAsync(TimeSpan.FromSeconds(5), rig.Token);
        Assert.False(observed.ProcessSucceeded); Assert.NotEmpty(observed.OriginalErrors);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "manual-finished.txt")));
        Assert.NotNull(observed.PhysicalOutcome); Assert.False(observed.PhysicalOutcome!.KnownNoEffect);
        Assert.Contains(observed.PhysicalOutcome.Effects, effect => effect.Kind == WorkspaceToolEffectKind.ProcessStart && effect.Admitted);
        foreach (var error in observed.OriginalErrors)
        {
            Assert.All(OriginalLeaves(error), cause => Assert.IsAssignableFrom<OperationCanceledException>(cause));
            rig.Expect(error); // Only these exact observed cancellations are expected at owner drain.
        }
        Assert.Throws<InvalidOperationException>(() => { _ = rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token); });
    }, canonicalSavedProject: true, manualRunCommand: "printf started > manual-started.txt; sleep 20; printf finished > manual-finished.txt");

    [LinuxPublicationFact]
    public Task Manual_Run_cannot_adopt_changed_saved_definition_after_explicit_accept() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var binding = await rig.Keep(rig.Selections.CaptureOriginalManualExecutionAsync(source.Selection, source.Read, source.Capture,
            choice.Configuration.Id, choice.Configuration.Revision, choice.DefinitionSha256, rig.Token));
        var acquisition = rig.Keep(rig.Runs.AcquireOriginalManualExecutionAsync(binding, rig.Token));
        var request = await rig.DecideNextAsync(acquisition, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var admission = await acquisition;
        Assert.Null(admission.OriginalFence.OriginalAttempt); Assert.True(rig.FenceAuthority.IsIssuedOriginal(admission.OriginalFence));
        var legacy = new WorkspaceTaskRunEffectAuthority(rig.Graph.GetRequiredService<TaskRunPermissionAuthority>(),
            rig.Graph.GetRequiredService<IPermissionDecisionEngine>(), rig.Graph.GetRequiredService<IPermissionOriginalEffectFence>());
        Assert.False(legacy.IsIssuedOriginal(admission.OriginalFence));
        var document = JsonNode.Parse(await File.ReadAllTextAsync(rig.SavedMetadataPath, rig.Token))!;
        document["workspace"]!["runConfigurations"]![0]!["command"] = "printf replacement > manual-started.txt";
        await File.WriteAllTextAsync(rig.SavedMetadataPath, document.ToJsonString(), rig.Token);
        var physical = Assert.IsAssignableFrom<IWorkspaceOriginalInvocationSource>(rig.Graph.GetRequiredService<IWorkspaceToolService>());
        var invocation = rig.RetainInvocation(physical.AcquireOriginalInvocation(admission.OriginalFence));
        await rig.RefusesAsync(() => invocation.Tools.RunProcessAsync(WorkspaceToolProcessRequestFactory.CreateOriginal(
            binding.CanonicalRoot, binding.Command, binding.TimeoutSeconds), rig.Token));
        var outcome = await rig.Keep(invocation.CompleteOriginalAsync(false, rig.Token));
        Assert.True(physical.ValidateOriginalOutcome(invocation, outcome)); Assert.True(outcome.KnownNoEffect);
        Assert.All(outcome.Effects, effect => Assert.False(effect.Admitted)); Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "manual-started.txt")));
        admission.ObserveOriginalProcessOutcome(invocation, null, outcome);
        await rig.CloseUnpublishedRunAsync(admission, request);
    }, canonicalSavedProject: true, manualRunCommand: "printf original > manual-started.txt");

    [LinuxPublicationFact]
    public Task Manual_Git_status_without_Task_or_RunConfiguration_uses_actual_READ_Execute_and_process_output() => Run(async rig =>
    {
        Assert.Empty(rig.Saved.Project.RunConfigurationIds); Assert.Empty(rig.Saved.Workspace.RunConfigurations);
        Assert.True(rig.ProcessOwner.SupportsGitInspection);
        Assert.IsAssignableFrom<IDeveloperProjectOriginalManualGitAdmissionSource>(rig.Runs);
        Assert.IsAssignableFrom<IDeveloperProjectOriginalManualGitSource>(rig.Selections);
        // Fixture metadata creates a real unborn Git repository, without launching any
        // unowned setup process. The product below runs the actual installed Git.
        var git = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, ".git")).FullName;
        Directory.CreateDirectory(Path.Combine(git, "objects")); Directory.CreateDirectory(Path.Combine(git, "refs", "heads"));
        await File.WriteAllTextAsync(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n", rig.Token);
        await File.WriteAllTextAsync(Path.Combine(git, "config"), "[core]\nrepositoryformatversion = 0\nbare = false\n", rig.Token);
        var result = await InspectGit(rig, DeveloperProjectGitInspectionKind.Status);
        Assert.True(result.ProcessSucceeded, string.Join(Environment.NewLine, result.OriginalErrors));
        Assert.Equal(rig.Saved.Repository!.BindingId, result.RepositoryBindingId); Assert.NotNull(result.OperationId);
        Assert.Contains("seed.txt", result.Process!.StandardOutput); Assert.Equal(0, result.Process.ExitCode);
        Assert.True(Assert.Single(result.PhysicalOutcome!.Effects).TerminalOutcomeKnown);
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName is HomeDeveloperProjectEditAdmissionSource.EditAction or HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_Git_status_lists_untracked_files_despite_hidden_untracked_configuration() => Run(async rig =>
    {
        var git = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, ".git")).FullName;
        Directory.CreateDirectory(Path.Combine(git, "objects")); Directory.CreateDirectory(Path.Combine(git, "refs", "heads"));
        await File.WriteAllTextAsync(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n", rig.Token);
        const string configuration = "[core]\nrepositoryformatversion = 0\nbare = false\n[status]\nshowUntrackedFiles = no\n";
        var configPath = Path.Combine(git, "config");
        await File.WriteAllTextAsync(configPath, configuration, rig.Token);
        var source = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "new-source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "first.cs"), "new saved source\n", rig.Token);
        await File.WriteAllTextAsync(Path.Combine(source, "second.cs"), "another saved source\n", rig.Token);
        var ignored = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "ignored-cache")).FullName;
        await File.WriteAllTextAsync(Path.Combine(ignored, "generated.txt"), "ignored generated content\n", rig.Token);
        await File.WriteAllTextAsync(Path.Combine(rig.ProjectRoot, ".gitignore"), "ignored-cache/\n", rig.Token);

        var result = await InspectGit(rig, DeveloperProjectGitInspectionKind.Status);

        Assert.True(result.ProcessSucceeded, string.Join(Environment.NewLine, result.OriginalErrors));
        Assert.Equal(rig.Saved.Reference, result.Project);
        Assert.Equal(rig.Saved.Repository!.BindingId, result.RepositoryBindingId);
        Assert.Equal(rig.Saved.Repository.CanonicalRepositoryId, result.CanonicalRepositoryId);
        Assert.NotNull(result.OperationId);
        var lines = result.Process!.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("?? seed.txt", lines);
        Assert.Contains("?? new-source/first.cs", lines);
        Assert.Contains("?? new-source/second.cs", lines);
        Assert.DoesNotContain(lines, line => line.Contains("ignored-cache", StringComparison.Ordinal));
        Assert.Equal(0, result.Process.ExitCode);
        Assert.True(Assert.Single(result.PhysicalOutcome!.Effects).TerminalOutcomeKnown);
        Assert.Equal(configuration, await File.ReadAllTextAsync(configPath, rig.Token));
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        Assert.DoesNotContain(rig.Decisions, item => item.Scope.ActionName is HomeDeveloperProjectEditAdmissionSource.EditAction or HomeDeveloperProjectEditAdmissionSource.CreateAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_Git_diff_returns_plain_actual_patch_despite_forced_color_configuration() => Run(async rig =>
    {
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var setup = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(setup, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(setup, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        Assert.True((await setup).ProcessSucceeded);
        var configPath = Path.Combine(rig.ProjectRoot, ".git", "config");
        var configuration = await File.ReadAllTextAsync(configPath, rig.Token);
        Assert.Contains("always", configuration, StringComparison.Ordinal);
        await File.WriteAllTextAsync(rig.SeedPath, "plain saved Git change\n", rig.Token);

        var result = await InspectGit(rig, DeveloperProjectGitInspectionKind.Diff);

        Assert.True(result.ProcessSucceeded, string.Join(Environment.NewLine, result.OriginalErrors));
        Assert.Equal(rig.Saved.Reference, result.Project);
        Assert.Equal(rig.Saved.Repository!.BindingId, result.RepositoryBindingId);
        Assert.Equal(rig.Saved.Repository.CanonicalRepositoryId, result.CanonicalRepositoryId);
        Assert.NotNull(result.OperationId);
        var output = result.Process!.StandardOutput;
        Assert.Contains("diff --git a/seed.txt b/seed.txt", output, StringComparison.Ordinal);
        Assert.Contains("-existing independent source", output, StringComparison.Ordinal);
        Assert.Contains("+plain saved Git change", output, StringComparison.Ordinal);
        Assert.DoesNotContain(char.ConvertFromUtf32(27), output, StringComparison.Ordinal);
        Assert.Equal(0, result.Process.ExitCode);
        Assert.True(Assert.Single(result.PhysicalOutcome!.Effects).TerminalOutcomeKnown);
        Assert.Equal(configuration, await File.ReadAllTextAsync(configPath, rig.Token));
        Assert.Equal(2, rig.Decisions.Count(item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction));
        Assert.Equal(2, rig.Decisions.Count(item => item.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction));
    }, canonicalSavedProject: true, manualRunCommand: "git init -q && git -c core.fsmonitor=false add -- seed.txt && git -c core.fsmonitor=false -c user.name=Fixture -c user.email=fixture@example.test -c commit.gpgsign=false commit -qm fixture && git config color.diff always");

    [LinuxPublicationFact]
    public Task Manual_Git_status_diff_branches_and_output_bound_use_same_executor_after_genuine_console_setup() => Run(async rig =>
    {
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        var setup = rig.Keep(rig.ProcessOwner.RunAsync(rig.Saved, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(setup, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(setup, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        Assert.True((await setup).ProcessSucceeded); // Existing Console API/authority still owns setup.
        await File.WriteAllTextAsync(rig.SeedPath, "changed Git source\n", rig.Token);
        var status = await InspectGit(rig, DeveloperProjectGitInspectionKind.Status);
        Assert.True(status.ProcessSucceeded); Assert.Contains("seed.txt", status.Process!.StandardOutput);
        var diff = await InspectGit(rig, DeveloperProjectGitInspectionKind.Diff);
        Assert.True(diff.ProcessSucceeded); Assert.Contains("+changed Git source", diff.Process!.StandardOutput);
        var branches = await InspectGit(rig, DeveloperProjectGitInspectionKind.Branches);
        Assert.True(branches.ProcessSucceeded); Assert.Contains("fixture-branch", branches.Process!.StandardOutput);
        await File.WriteAllTextAsync(rig.SeedPath, new string('x', 1_100_000) + "\n", rig.Token);
        var bounded = await InspectGit(rig, DeveloperProjectGitInspectionKind.Diff);
        Assert.True(bounded.ProcessSucceeded); Assert.Contains("[output truncated]", bounded.Process!.StandardOutput);
        Assert.True(bounded.Process.StandardOutput.Length <= 1_000_050); Assert.True(bounded.Process.StandardError.Length <= 1_000_050);
        Assert.All(new[] { status, diff, branches, bounded }, value => { Assert.True(value.CleanupCompleted); Assert.Empty(value.OriginalErrors); Assert.Single(value.PhysicalOutcome!.Effects); });
    }, canonicalSavedProject: true, manualRunCommand: "git init -q && git -c core.fsmonitor=false add -- seed.txt && git -c core.fsmonitor=false -c user.name=Fixture -c user.email=fixture@example.test -c commit.gpgsign=false commit -qm fixture && git branch -- fixture-branch");

    [LinuxPublicationFact]
    public Task Manual_Git_declined_execution_never_materializes_a_process_or_substitutes_READ_permission() => Run(async rig =>
    {
        var prepared = DeveloperGitCommand.Prepare(rig.Saved, DeveloperProjectGitInspectionKind.Status).Value!;
        var operation = rig.Keep(rig.ProcessOwner.InspectGitAsync(rig.Saved, DeveloperProjectGitInspectionKind.Status, prepared.DefinitionSha256, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Decline);
        var result = await operation;
        Assert.False(result.ProcessSucceeded); Assert.Null(result.Process); Assert.Null(result.PhysicalOutcome); Assert.NotEmpty(result.OriginalErrors);
        foreach (var error in result.OriginalErrors) { Assert.All(OriginalLeaves(error), cause => Assert.IsType<UnauthorizedAccessException>(cause)); rig.Expect(error); }
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperProjectReadAdmissionSource.ReadAction);
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_Git_caller_cancellation_during_execution_review_is_retained_without_process_start() => Run(async rig =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        var prepared = DeveloperGitCommand.Prepare(rig.Saved, DeveloperProjectGitInspectionKind.Status).Value!;
        var operation = rig.Keep(rig.ProcessOwner.InspectGitAsync(rig.Saved, DeveloperProjectGitInspectionKind.Status, prepared.DefinitionSha256, body => body(), stop.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.ObservePendingAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        stop.Cancel(); var result = await operation.WaitAsync(TimeSpan.FromSeconds(5), rig.Token);
        Assert.False(result.ProcessSucceeded); Assert.Null(result.Process); Assert.Null(result.PhysicalOutcome); Assert.NotEmpty(result.OriginalErrors);
        foreach (var error in result.OriginalErrors) { Assert.All(OriginalLeaves(error), cause => Assert.IsAssignableFrom<OperationCanceledException>(cause)); rig.Expect(error); }
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_Git_changed_saved_repository_after_accept_is_refused_by_actual_native_start_pin() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync(); var prepared = DeveloperGitCommand.Prepare(rig.Saved, DeveloperProjectGitInspectionKind.Status).Value!;
        var binding = await rig.Keep(rig.Selections.CaptureOriginalManualGitAsync(source.Selection, source.Read, source.Capture,
            DeveloperProjectGitInspectionKind.Status, prepared.DefinitionSha256, rig.Token));
        var acquisition = rig.Keep(((IDeveloperProjectOriginalManualGitAdmissionSource)rig.Runs).AcquireOriginalManualGitAsync(binding, rig.Token));
        var request = await rig.DecideNextAsync(acquisition, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var admission = await acquisition; Assert.Null(admission.OriginalFence.OriginalAttempt); rig.AssertGenuineManualComposition(admission.OriginalFence);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(rig.SavedMetadataPath, rig.Token))!;
        document["workspace"]!["sourceControlBindings"]![0]!["canonicalRepositoryId"] = "changed-after-genuine-accept";
        await File.WriteAllTextAsync(rig.SavedMetadataPath, document.ToJsonString(), rig.Token);
        var physical = Assert.IsAssignableFrom<IWorkspaceOriginalInvocationSource>(rig.Graph.GetRequiredService<IWorkspaceToolService>());
        var invocation = rig.RetainInvocation(physical.AcquireOriginalInvocation(admission.OriginalFence));
        await rig.RefusesAsync(() => invocation.Tools.RunProcessAsync(WorkspaceToolProcessRequestFactory.CreateOriginal(binding.CanonicalRoot, binding.Command, binding.TimeoutSeconds), rig.Token));
        var outcome = await rig.Keep(invocation.CompleteOriginalAsync(false, rig.Token));
        Assert.True(physical.ValidateOriginalOutcome(invocation, outcome)); Assert.True(outcome.KnownNoEffect);
        Assert.All(outcome.Effects, effect => Assert.False(effect.Admitted)); admission.ObserveOriginalProcessOutcome(invocation, null, outcome);
        await rig.CloseUnpublishedRunAsync(admission, request);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_saved_stage_without_Task_or_launch_configuration_retains_real_success_failure_and_stage_identity() => Run(async rig =>
    {
        await rig.ConfigureSavedStagesAsync(); Assert.Empty(rig.Saved.Workspace.RunConfigurations);
        Assert.True(rig.ProcessOwner.SupportsSavedStages);
        foreach (var stageId in new[] { "compile", "test" })
        {
            var selected = Assert.Single(DeveloperSavedStageSelection.Observe(rig.Saved).Value!, choice => choice.Stage.StageId == stageId);
            var operation = rig.Keep(rig.ProcessOwner.RunStageAsync(rig.Saved, selected, body => body(), rig.Token));
            await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
            var request = await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
            var scope = Assert.Single(request.Impact.ResourceBinding!.Scopes); Assert.Equal(ResourceAccess.Execute, scope.Access);
            var observed = await operation; Assert.True(observed.CleanupCompleted); Assert.Empty(observed.OriginalErrors);
            Assert.Equal(selected.Task.TaskId, observed.SavedTaskId); Assert.Equal(selected.Task.Revision, observed.SavedTaskRevision);
            Assert.Equal(stageId, observed.StageId); Assert.Equal(selected.Stage.Kind, observed.StageKind);
            Assert.Equal(selected.DefinitionSha256, observed.DefinitionSha256); Assert.NotNull(observed.OperationId);
            Assert.Equal(stageId == "compile", observed.ProcessSucceeded); Assert.Equal(stageId == "compile" ? 0 : 7, observed.Process!.ExitCode);
            Assert.False(observed.Process.TimedOut); Assert.True(Assert.Single(observed.PhysicalOutcome!.Effects).TerminalOutcomeKnown);
            Assert.Equal(stageId == "compile" ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Failed,
                (await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token)))!.State);
            if (stageId == "compile") { Assert.Equal("saved-stage-ready", observed.Process.StandardOutput); Assert.Equal("stage-error", observed.Process.StandardError); }
            else Assert.Equal("actual test failure", observed.Process.StandardError);
        }
        Assert.Equal("compiled", await File.ReadAllTextAsync(Path.Combine(rig.ProjectRoot, "stage-built.txt"), rig.Token));
        var dependent = Assert.Single(DeveloperSavedStageSelection.Observe(rig.Saved).Value!, choice => choice.Stage.StageId == "package");
        Assert.Contains("prerequisites", dependent.UnavailableReason!);
        Assert.Throws<UnauthorizedAccessException>(() => { _ = rig.ProcessOwner.RunStageAsync(rig.Saved, dependent, body => body(), rig.Token); });
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "must-not-start.txt")));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_saved_test_declined_review_settles_without_effect_or_retained_close_error() => Run(async rig =>
    {
        await rig.ConfigureSavedStagesAsync();
        var selected = Assert.Single(DeveloperSavedStageSelection.Observe(rig.Saved).Value!, choice => choice.Stage.StageId == "test");
        var operation = rig.Keep(rig.ProcessOwner.RunStageAsync(rig.Saved, selected, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var request = await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Decline);
        var observed = await operation;
        Assert.True(observed.ReviewDeclined); Assert.True(observed.CleanupCompleted);
        Assert.False(observed.ProcessSucceeded); Assert.Null(observed.OperationId);
        Assert.Null(observed.Process); Assert.Null(observed.PhysicalOutcome); Assert.Empty(observed.OriginalErrors);
        Assert.Equal(HomePermissionRequestState.Denied,
            (await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token)))!.State);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "stage-built.txt")));
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_saved_stage_cancellation_during_review_retains_actual_cancellation_without_starting() => Run(async rig =>
    {
        await rig.ConfigureSavedStagesAsync(); using var stop = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        var selected = Assert.Single(DeveloperSavedStageSelection.Observe(rig.Saved).Value!, choice => choice.Stage.StageId == "compile");
        var operation = rig.Keep(rig.ProcessOwner.RunStageAsync(rig.Saved, selected, body => body(), stop.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.ObservePendingAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        stop.Cancel(); var observed = await operation.WaitAsync(TimeSpan.FromSeconds(5), rig.Token);
        Assert.False(observed.ProcessSucceeded); Assert.Null(observed.Process); Assert.Null(observed.PhysicalOutcome); Assert.NotEmpty(observed.OriginalErrors);
        foreach (var error in observed.OriginalErrors) { Assert.All(OriginalLeaves(error), cause => Assert.IsAssignableFrom<OperationCanceledException>(cause)); rig.Expect(error); }
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "stage-built.txt")));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_saved_stage_changed_command_after_accept_is_refused_at_actual_native_start_pin() => Run(async rig =>
    {
        await rig.ConfigureSavedStagesAsync(); var source = await rig.OpenRegisteredReadAsync();
        var selected = Assert.Single(DeveloperSavedStageSelection.Observe(rig.Saved).Value!, choice => choice.Stage.StageId == "compile");
        var binding = await rig.Keep(rig.Selections.CaptureOriginalManualStageAsync(source.Selection, source.Read, source.Capture,
            selected.Task.TaskId, selected.Task.Revision, selected.Stage.StageId, selected.DefinitionSha256, rig.Token));
        var acquisition = rig.Keep(((IDeveloperProjectOriginalManualStageAdmissionSource)rig.Runs).AcquireOriginalManualStageAsync(binding, rig.Token));
        var request = await rig.DecideNextAsync(acquisition, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var admission = Assert.IsType<DeveloperOriginalManualStageAdmissionResult.Admitted>(await acquisition).Admission;
        Assert.Null(admission.OriginalFence.OriginalAttempt); rig.AssertGenuineManualComposition(admission.OriginalFence);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(rig.SavedMetadataPath, rig.Token))!;
        document["workspace"]!["tasks"]![0]!["stages"]![0]!["command"] = "printf substitute > stage-built.txt";
        await File.WriteAllTextAsync(rig.SavedMetadataPath, document.ToJsonString(), rig.Token);
        var physical = Assert.IsAssignableFrom<IWorkspaceOriginalInvocationSource>(rig.Graph.GetRequiredService<IWorkspaceToolService>());
        var invocation = rig.RetainInvocation(physical.AcquireOriginalInvocation(admission.OriginalFence));
        await rig.RefusesAsync(() => invocation.Tools.RunProcessAsync(WorkspaceToolProcessRequestFactory.CreateOriginal(binding.CanonicalRoot, binding.Command, binding.TimeoutSeconds), rig.Token));
        var outcome = await rig.Keep(invocation.CompleteOriginalAsync(false, rig.Token));
        Assert.True(physical.ValidateOriginalOutcome(invocation, outcome)); Assert.True(outcome.KnownNoEffect);
        Assert.All(outcome.Effects, effect => Assert.False(effect.Admitted)); Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "stage-built.txt")));
        admission.ObserveOriginalProcessOutcome(invocation, null, outcome); await rig.CloseUnpublishedRunAsync(admission, request);
    }, canonicalSavedProject: true);

    private static async Task<DeveloperManualGitObservation> InspectGit(Rig rig, DeveloperProjectGitInspectionKind kind)
    {
        var prepared = DeveloperGitCommand.Prepare(rig.Saved, kind).Value!;
        var operation = rig.Keep(rig.ProcessOwner.InspectGitAsync(rig.Saved, kind, prepared.DefinitionSha256, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var request = await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var result = await operation;
        Assert.Equal(kind, result.Operation); Assert.Equal(prepared.DefinitionSha256, result.DefinitionSha256);
        Assert.Equal(result.ProcessSucceeded ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Failed,
            (await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token)))!.State);
        return result;
    }

    [LinuxPublicationFact]
    public Task Newly_registered_manual_project_can_review_save_then_run_its_first_Test_stage_without_Task_or_launch_configuration() => Run(async rig =>
    {
        Assert.Empty(rig.Saved.Workspace.Tasks); Assert.Empty(rig.Saved.Workspace.RunConfigurations);
        var graph = rig.Graph; var reader = new DeveloperManualSourceReadOwner(graph.GetRequiredService<NativeFilesWorkspaceService>(), rig.Selections, rig.Reads, rig.Kernel);
        var review = DeveloperBuildStageEdit.Prepare(rig.Saved, "tests", "test", DeveloperBuildStageKind.Test,
            "printf 'configured test stage'; printf done > configured-stage.txt", 20).Value!;
        var update = rig.Keep(reader.SaveReviewedBuildStageAsync(rig.SavedStore, null, graph.GetRequiredService<IProviderSecretStore>(), graph.GetRequiredService<IAppPaths>(),
            rig.Saved, review, 0, body => body(), rig.Token));
        await rig.DecideNextAsync(update, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var observed = await update; Assert.Empty(observed.OriginalErrors); Assert.NotNull(observed.OriginalStoreResult);
        Assert.True(observed.OriginalStoreResult!.Succeeded, observed.OriginalStoreResult.Error?.Message); var saved = observed.OriginalStoreResult.Value!;
        Assert.False(saved.MigratedRecovery); Assert.Equal(rig.Saved.Reference.ProjectRevision + 1, saved.Project.Reference.ProjectRevision);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "configured-stage.txt")));
        Assert.DoesNotContain(rig.Decisions, decision => decision.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        var choice = Assert.Single(DeveloperSavedStageSelection.Observe(saved.Project).Value!);
        var run = rig.Keep(rig.ProcessOwner.RunStageAsync(saved.Project, choice, body => body(), rig.Token));
        await rig.DecideNextAsync(run, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(run, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var process = await run; Assert.True(process.ProcessSucceeded); Assert.Equal(DeveloperBuildStageKind.Test, process.StageKind);
        Assert.Equal("configured test stage", process.Process!.StandardOutput); Assert.Equal("tests", process.SavedTaskId); Assert.Equal("test", process.StageId);
        Assert.Equal("done", await File.ReadAllTextAsync(Path.Combine(rig.ProjectRoot, "configured-stage.txt"), rig.Token));
        Assert.Empty(saved.Project.Workspace.RunConfigurations);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Newly_registered_manual_project_can_review_save_then_run_its_first_console_declaration_without_a_Task() => Run(async rig =>
    {
        Assert.Empty(rig.Saved.Project.RunConfigurationIds);
        var graph = rig.Graph;
        var reader = new DeveloperManualSourceReadOwner(graph.GetRequiredService<NativeFilesWorkspaceService>(), rig.Selections, rig.Reads, rig.Kernel);
        var reviewed = DeveloperRunConfigurationEdit.Prepare(rig.Saved, "first-run", "printf 'newly configured'", 20).Value!;
        var update = rig.Keep(reader.SaveReviewedRunConfigurationAsync(rig.SavedStore, null,
            graph.GetRequiredService<IProviderSecretStore>(), graph.GetRequiredService<IAppPaths>(), rig.Saved, reviewed, 0, body => body(), rig.Token));
        await rig.DecideNextAsync(update, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var observed = await update; Assert.Empty(observed.OriginalErrors);
        Assert.NotNull(observed.OriginalStoreResult); Assert.True(observed.OriginalStoreResult!.Succeeded, observed.OriginalStoreResult.Error?.Message);
        var saved = observed.OriginalStoreResult.Value!; Assert.False(saved.MigratedRecovery);
        Assert.Equal(rig.Saved.Reference.WorkspaceRevision + 1, saved.Project.Reference.WorkspaceRevision);
        Assert.Equal(rig.Saved.Root, saved.Project.Root); Assert.Equal(rig.Saved.Repository, saved.Project.Repository);
        Assert.DoesNotContain(rig.Decisions, decision => decision.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        var selected = Assert.Single(DeveloperRunConfigurationSelection.Observe(saved.Project).Value!);
        var operation = rig.Keep(rig.ProcessOwner.RunAsync(saved.Project, selected, body => body(), rig.Token));
        await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(operation, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var process = await operation;
        Assert.True(process.ProcessSucceeded); Assert.Equal("newly configured", process.Process!.StandardOutput);
        Assert.Equal(selected.DefinitionSha256, process.DefinitionSha256); Assert.Empty(process.OriginalErrors);
        Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_start_pin_and_canonical_metadata_update_reservations_exclude_each_other_until_actual_native_close() => Run(async rig =>
    {
        var source = await rig.OpenRegisteredReadAsync();
        var choice = Assert.Single(DeveloperRunConfigurationSelection.Observe(rig.Saved).Value!);
        Task<IDeveloperProjectOriginalManualExecutionBinding> Bind() => rig.Keep(rig.Selections.CaptureOriginalManualExecutionAsync(
            source.Selection, source.Read, source.Capture, choice.Configuration.Id, choice.Configuration.Revision, choice.DefinitionSha256, rig.Token));
        var first = await Bind(); var pin = await rig.Keep(rig.Selections.AcquireOriginalManualExecutionPinAsync(first, rig.Token));
        var actor = rig.Selections.GetOriginalRegisteredDescriptor(source.Selection).OriginalActor;
        Assert.Throws<InvalidOperationException>(() => rig.Selections.AcquireOriginalManualMetadataUpdate(source.Selection, source.Capture, actor));
        await rig.Keep(rig.Selections.CloseOriginalManualExecutionPinAsync(first, pin));
        var second = await Bind();
        using (rig.Selections.AcquireOriginalManualMetadataUpdate(source.Selection, source.Capture, actor))
        {
            var acquiring = rig.Keep(rig.Selections.AcquireOriginalManualExecutionPinAsync(second, rig.Token));
            var refusal = await Assert.ThrowsAnyAsync<Exception>(() => acquiring);
            Assert.All(OriginalLeaves(refusal), cause =>
            {
                Assert.IsType<InvalidOperationException>(cause); Assert.Contains("changing target metadata", cause.Message);
            });
            rig.Expect(refusal);
        }
        var afterRelease = await rig.Keep(rig.Selections.AcquireOriginalManualExecutionPinAsync(second, rig.Token));
        rig.Selections.DemandOriginalManualExecutionPin(second, afterRelease);
        await rig.Keep(rig.Selections.CloseOriginalManualExecutionPinAsync(second, afterRelease));
        Assert.DoesNotContain(rig.Decisions, decision => decision.Scope.ActionName == HomeDeveloperManualProjectExecutionAdmissionSource.RunAction);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "should-not-run.txt")));
    }, canonicalSavedProject: true, manualRunCommand: "printf forbidden > should-not-run.txt");

    [LinuxPublicationFact]
    public Task Search_continuation_refuses_changed_manifest_under_fresh_original_READ() => Run(async rig =>
    {
        await File.WriteAllTextAsync(rig.SeedPath, string.Concat(Enumerable.Repeat("needle\n", 205)), rig.Token);
        var reader = ProjectViewReader(rig);
        var initial = rig.Keep(reader.SearchMatchesAsync(rig.Saved, "needle", new(), rig.Token));
        await rig.DecideNextAsync(initial, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var first = await initial;
        Assert.True(first.HasMore); Assert.Equal(200, first.Matches.Count);
        // Even a change outside the last matched file invalidates this complete-source cursor.
        await File.WriteAllTextAsync(Path.Combine(rig.ProjectRoot, "unrelated.txt"), "new unrelated file", rig.Token);
        var continuation = rig.Keep(reader.SearchMatchesAsync(rig.Saved, "needle", new(), rig.Token, first));
        await rig.DecideNextAsync(continuation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => continuation);
        Assert.Contains(OriginalLeaves(failure), cause => cause.Message.Contains("changed between search pages"));
        rig.Expect(failure);
        Assert.Equal(200, first.Matches.Count);
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_reads_keep_content_identity_with_fresh_original_provenance_and_exact_texts() => Run(async rig =>
    {
        const string pageText = "\uFEFF<Cui>café \u2603</Cui>\n";
        var pages = Directory.CreateDirectory(Path.Combine(rig.ProjectRoot, "pages")).FullName;
        await File.WriteAllTextAsync(Path.Combine(pages, "index.cui"), pageText, rig.Token);
        await File.WriteAllBytesAsync(Path.Combine(rig.ProjectRoot, "asset.bin"), [0, 1, 255], rig.Token);
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        var registry = await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token);
        var reader = ProjectViewReader(rig);

        var first = await ReadProjectViewsAsync(rig, reader, ["seed.txt", "pages/index.cui"]);
        var second = await ReadProjectViewsAsync(rig, reader);

        Assert.Equal(rig.Saved.Reference, first.Source.Project);
        Assert.Equal(first.Source.Project, second.Source.Project);
        Assert.Equal(first.Source.ContentRevisionSha256, second.Source.ContentRevisionSha256);
        Assert.NotEqual(first.Source.OriginalCaptureReference, second.Source.OriginalCaptureReference);
        Assert.NotEqual(first.Source.OriginalCaptureDigest, second.Source.OriginalCaptureDigest);
        Assert.Equal(new[] { "pages" }, first.Source.FolderPaths);
        Assert.Equal(new[] { "asset.bin", "pages/index.cui", "seed.txt" }, first.Source.Files.Select(file => file.RelativePath));
        Assert.Equal("existing independent source\n", first.Source.Texts["seed.txt"]);
        Assert.Equal(pageText, first.Source.Texts["pages/index.cui"]);
        Assert.Equal(2, first.Source.Texts.Count);
        Assert.Empty(second.Source.Texts);
        Assert.Equal(3L + Encoding.UTF8.GetByteCount(pageText) + Encoding.UTF8.GetByteCount("existing independent source\n"),
            first.Source.TotalFileBytes);
        Assert.All(first.Source.Files, file =>
        {
            var fresh = Assert.Single(second.Source.Files, value => value.RelativePath == file.RelativePath);
            Assert.Equal(file.SizeBytes, fresh.SizeBytes); Assert.Equal(file.ContentSha256, fresh.ContentSha256);
            Assert.NotEqual(file.OriginalSourceReference, fresh.OriginalSourceReference);
        });
        Assert.Equal(new[] { "asset.bin", "pages", "pages/index.cui", "seed.txt" }, first.Entries.Select(entry => entry.RelativePath));
        Assert.True(Assert.Single(first.Entries, entry => entry.RelativePath == "pages").IsDirectory);
        Assert.All(first.Source.Files, file =>
        {
            var entry = Assert.Single(first.Entries, value => value.RelativePath == file.RelativePath);
            Assert.False(entry.IsDirectory); Assert.Equal(file.SizeBytes, entry.SizeBytes);
        });
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.Equal(registry, await File.ReadAllBytesAsync(rig.SavedRegistryPath, rig.Token));
        Assert.Equal(2, rig.Decisions.Count);
        Assert.All(rig.Decisions, request => Assert.Equal(HomeDeveloperProjectReadAdmissionSource.ReadAction, request.Scope.ActionName));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_read_changes_content_revision_for_real_saved_bytes_without_rewriting_project_identity() => Run(async rig =>
    {
        var reader = ProjectViewReader(rig);
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        var before = await ReadProjectViewsAsync(rig, reader, ["seed.txt"]);
        const string changed = "external saved source change\n";
        await File.WriteAllTextAsync(rig.SeedPath, changed, rig.Token);

        var after = await ReadProjectViewsAsync(rig, reader, ["seed.txt"]);

        Assert.Equal(rig.Saved.Reference, before.Source.Project);
        Assert.Equal(before.Source.Project, after.Source.Project);
        Assert.NotEqual(before.Source.ContentRevisionSha256, after.Source.ContentRevisionSha256);
        Assert.Equal(changed, after.Source.Texts["seed.txt"]);
        Assert.Equal(Hash(changed), Assert.Single(after.Source.Files).ContentSha256);
        Assert.Equal(Encoding.UTF8.GetByteCount(changed), Assert.Single(after.Source.Files).SizeBytes);
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.All(rig.Decisions, request => Assert.Equal(HomeDeveloperProjectReadAdmissionSource.ReadAction, request.Scope.ActionName));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_read_refuses_a_missing_requested_text_without_returning_a_partial_view() => Run(async rig =>
    {
        var operation = rig.Keep(ProjectViewReader(rig).CaptureProjectViewsAsync(rig.Saved, ["seed.txt", "absent.txt"], rig.Token));
        var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);

        await rig.RefusesAsync(() => operation);

        Assert.True(operation.IsFaulted); Assert.False(operation.IsCompletedSuccessfully);
        Assert.Contains(OriginalLeaves(operation.Exception!), error => error is FileNotFoundException missing && missing.FileName == "absent.txt");
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(request.RequestId, rig.Token)));
        Assert.Single(rig.Decisions);
        Assert.False(File.Exists(Path.Combine(rig.ProjectRoot, "absent.txt")));
        Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Optional_Games_registration_read_decline_does_not_poison_reopen_or_original_close() => Run(async rig =>
    {
        var existing = await File.ReadAllBytesAsync(rig.SeedPath, rig.Token);
        var selection = await rig.Keep(rig.Selections.SelectOriginalExistingProjectAsync(rig.FilesStoreId, rig.ProjectRoot, rig.Token));
        var actual = rig.Keep(rig.Reads.TryAcquireOriginalSelectedProjectReadAsync(selection, rig.Token,
            (_, _) => Task.CompletedTask));
        var denied = await rig.DecideNextAsync(actual, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Decline);

        Assert.Null(await actual); // no capture, admission, capability, or setup root
        Assert.True(actual.IsCompletedSuccessfully);
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(denied.RequestId, rig.Token)));
        Assert.Equal(existing, await File.ReadAllBytesAsync(rig.SeedPath, rig.Token));

        var retry = await rig.OpenReadAsync();
        await rig.Keep(retry.Read.DisposeAsync().AsTask());
        Assert.Equal(2, rig.Decisions.Count);
        Assert.NotEqual(denied.RequestId, rig.Decisions[1].RequestId);
        await rig.Keep(rig.Reads.CloseAndDrainOriginalReadsAsync());
    });

    [LinuxPublicationFact]
    public Task Restored_Explorer_explicit_registered_READ_decline_yields_no_tree_and_drains_exact_original() => Run(async rig =>
    {
        var baseline = await File.ReadAllBytesAsync(rig.SeedPath, rig.Token);
        var presented = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = rig.Keep(ProjectViewReader(rig).TryCaptureRestoredExplorerAsync(rig.Saved, rig.Token,
            (id, _) => { presented.TrySetResult(id); return Task.CompletedTask; }));
        var denied = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, HomeApprovalChoice.Decline);
        Assert.Equal(denied.RequestId, await presented.Task.WaitAsync(rig.Token));
        Assert.Null(await operation);
        var observed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(denied.RequestId, rig.Token));
        Assert.Equal(HomePermissionRequestState.Denied, observed!.State);
        Assert.Equal("HOME_PERMISSION_DENIED", observed.ResultCode);
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(denied.RequestId, rig.Token)));
        await rig.Keep(rig.Reads.CloseAndDrainOriginalReadsAsync());
        Assert.Equal(baseline, await File.ReadAllBytesAsync(rig.SeedPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_read_decline_returns_no_source_or_process_observation() => Run(async rig =>
    {
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);
        var operation = rig.Keep(ProjectViewReader(rig).CaptureProjectViewsAsync(rig.Saved, ["seed.txt"], rig.Token));
        var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Decline);

        await rig.RefusesAsync(() => operation);

        Assert.True(operation.IsFaulted); Assert.False(operation.IsCompletedSuccessfully);
        Assert.All(OriginalLeaves(operation.Exception!), error => Assert.IsType<UnauthorizedAccessException>(error));
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(request.RequestId, rig.Token)));
        Assert.Single(rig.Decisions);
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
    }, canonicalSavedProject: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_read_refuses_a_real_caller_block_after_accepted_READ() =>
        RefuseProjectViewAfterAcceptedReadAsync(blockCaller: true);

    [LinuxPublicationFact]
    public Task Manual_project_view_read_refuses_changed_saved_metadata_after_accepted_READ() =>
        RefuseProjectViewAfterAcceptedReadAsync(blockCaller: false);

    private static async Task RefuseProjectViewAfterAcceptedReadAsync(bool blockCaller)
    {
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async rig =>
        {
            var operation = rig.Keep(ProjectViewReader(rig).CaptureProjectViewsAsync(rig.Saved, ["seed.txt"], rig.Token));
            try
            {
                await Task.WhenAny(presented.Task, operation).WaitAsync(TimeSpan.FromSeconds(15), rig.Token);
                Assert.True(presented.Task.IsCompleted, "The genuine Home READ presenter was not entered.");
                var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
                Assert.False(operation.IsCompleted);
                if (blockCaller)
                {
                    Assert.True((await rig.Keep(rig.Home.Permissions.BlockCallerAsync(request.Caller.CallerId, rig.Token))).Succeeded);
                    Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(request.RequestId, rig.Token)));
                }
                else
                {
                    var metadata = JsonNode.Parse(await File.ReadAllTextAsync(rig.SavedMetadataPath, rig.Token))!;
                    metadata["workspace"]!["revision"] = rig.Saved.Reference.WorkspaceRevision + 1;
                    await File.WriteAllTextAsync(rig.SavedMetadataPath, metadata.ToJsonString(), rig.Token);
                }
                release.TrySetResult();
                await rig.RefusesAsync(() => operation);
                Assert.True(operation.IsFaulted); Assert.False(operation.IsCompletedSuccessfully);
                Assert.Single(rig.Decisions);
                Assert.Equal("existing independent source\n", await File.ReadAllTextAsync(rig.SeedPath, rig.Token));
            }
            finally { release.TrySetResult(); }
        }, canonicalSavedProject: true, presentManualReview: async (_, _) =>
        {
            presented.TrySetResult();
            await release.Task; // Hold the real presentation callback, never replace an admission or capture.
        });
    }

    private static DeveloperManualSourceReadOwner ProjectViewReader(Rig rig) => new(
        rig.Graph.GetRequiredService<NativeFilesWorkspaceService>(), rig.Selections, rig.Reads, rig.Kernel);

    private static async Task<DeveloperProjectViewRead> ReadProjectViewsAsync(Rig rig, DeveloperManualSourceReadOwner reader,
        IReadOnlyCollection<string>? requestedTextPaths = null)
    {
        var operation = rig.Keep(requestedTextPaths is null
            ? reader.CaptureProjectViewsAsync(rig.Saved, rig.Token)
            : reader.CaptureProjectViewsAsync(rig.Saved, requestedTextPaths, rig.Token));
        var request = await rig.DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        var result = await operation;
        var closed = await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token));
        Assert.NotNull(closed);
        Assert.Equal(HomePermissionRequestState.Succeeded, closed.State);
        Assert.False(await rig.Keep(rig.Home.Permissions.IsExecutionCurrentAsync(request.RequestId, rig.Token)));
        return result;
    }

    private static IEnumerable<Exception> OriginalLeaves(Exception error) => error is AggregateException group
        ? group.InnerExceptions.SelectMany(OriginalLeaves) : [error];

    private static async Task Run(Func<Rig, Task> body, string? existingTarget = null,
        bool canonicalSavedProject = false, bool registerSavedProject = true, bool bindSavedStore = true, string? manualRunCommand = null,
        Func<string, CancellationToken, Task>? presentManualReview = null)
    {
        Rig? rig = null;
        Exception? primary = null;
        var cleanup = new List<Exception>();
        try { rig = await Rig.CreateWithManualReviewAsync(existingTarget, canonicalSavedProject, registerSavedProject, bindSavedStore,
            manualRunCommand, presentManualReview: presentManualReview); await body(rig); }
        catch (Exception error) { primary = error; if (rig is not null) rig.PreserveStorage = true; }
        finally
        {
            if (rig is not null)
                try { await rig.DisposeAsync(); }
                catch (Exception error) { cleanup.Add(error); }
        }
        if (primary is not null && cleanup.Count != 0)
            throw new AggregateException("Actual source publication body and independent cleanup failed.", new[] { primary }.Concat(cleanup));
        if (cleanup.Count != 0) throw new AggregateException("Actual source publication cleanup failed.", cleanup);
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public sealed class LinuxPublicationFactAttribute : FactAttribute
    {
        public LinuxPublicationFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (!OperatingSystem.IsLinux()) Skip = "Requires the real Linux HomeLocalDomain and retained native Files publication graph; Windows needs its owning harness.";
        }
    }

    private sealed record Source(IDeveloperProjectOriginalReadSelection Selection,
        IDeveloperProjectOriginalReadAdmission Read, IDeveloperProjectOriginalExistingSourceCapture Capture);
    private sealed record ReplacedFixtureFile(string Path, string HeldPath, byte[] Bytes);

    private sealed class Rig : IAsyncDisposable
    {
        internal readonly CancellationToken Token = TestContext.Current.CancellationToken;
        internal readonly List<HomePermissionRequest> Decisions = [];
        private readonly List<Task> _raw = [];
        private readonly List<IAsyncDisposable> _fences = [];
        private readonly List<IDeveloperOriginalRegisteredProjectNativeSource> _registeredNativeSources = [];
        private readonly List<FileDeveloperWorkspaceStore> _savedStores = [];
        private readonly HashSet<Exception> _expected = new(ReferenceEqualityComparer.Instance);
        private CloudflareLocalDomainRegistration? _registration;
        private ServiceProvider? _graph;
        internal HomeLocalDomainComposition Home = null!;
        internal HomeDeveloperProjectReadAdmissionSource Reads = null!;
        internal HomeDeveloperProjectEditAdmissionSource Edits = null!;
        internal HomeDeveloperManualProjectExecutionAdmissionSource Runs = null!;
        internal DeveloperManualProjectProcessOwner ProcessOwner = null!;
        internal FilesDeveloperOriginalSourceSelection Selections = null!;
        internal IDeveloperProjectOriginalPhysicalCaptureSource Kernel = null!;
        private NativeFilesWorkspace _workspace = null!;
        private string _root = null!;
        private FileDeveloperWorkspaceStore? _savedStore;
        private HomeDeveloperProjectSetupPermissionSource? _setupPermissions;
        private HomeDeveloperProjectSetupJournal? _setupJournal;
        private FilesDeveloperOriginalSetupScopeSource? _setupScopes;
        private FilesDeveloperOriginalFolderSetupProducer? _setupSteps;
        private DeveloperResolvedProject? _savedProject;
        private HostedItemId _savedFolder;
        private string? _savedRegistryPath;
        internal string ProjectRoot = null!;
        internal bool PreserveStorage;
        internal string FilesRoot => _workspace.Configuration.RootDirectory;
        internal string TargetPath => Path.Combine(ProjectRoot, Target);
        internal string SeedPath => Path.Combine(ProjectRoot, "seed.txt");
        internal Guid FilesStoreId => _workspace.Configuration.StoreId;
        internal ServiceProvider Graph => _graph ?? throw new InvalidOperationException("The actual publication graph is not available.");
        internal IWorkspaceToolFinalFenceAuthority FenceAuthority => Graph.GetRequiredService<IWorkspaceToolFinalFenceAuthority>();
        internal FileDeveloperWorkspaceStore SavedStore => _savedStore ?? throw new InvalidOperationException("No saved-project fixture was configured.");
        internal DeveloperResolvedProject Saved => _savedProject ?? throw new InvalidOperationException("No real saved project was created.");
        internal string SavedMetadataPath => Path.Combine(SavedStore.OriginalWorkspaceMetadataDirectory,
            Saved.Reference.WorkspaceId.ToString("N") + ".json");
        internal string SavedRegistryPath => _savedRegistryPath ?? throw new InvalidOperationException("No actual project registry observation was captured.");

        internal static Task<Rig> CreateAsync(string? existingTarget = null,
            bool canonicalSavedProject = false, bool registerSavedProject = true, bool bindSavedStore = true,
            string? manualRunCommand = null, bool enableActualProjectSetup = false) =>
            CreateWithManualReviewAsync(existingTarget, canonicalSavedProject, registerSavedProject,
                bindSavedStore, manualRunCommand, enableActualProjectSetup);

        internal static async Task<Rig> CreateWithManualReviewAsync(string? existingTarget = null,
            bool canonicalSavedProject = false, bool registerSavedProject = true, bool bindSavedStore = true,
            string? manualRunCommand = null, bool enableActualProjectSetup = false,
            Func<string, CancellationToken, Task>? presentManualReview = null,
            RootFolderReviewFixtureResolver? rootFolderReview = null,
            RootFolderReviewFixtureResolver? rootBindingReview = null,
            IHomePersistedWriteObserver? persistedObserver = null,
            RootFolderReviewFixtureResolver? rootWorkspaceReview = null,
            HomeDeveloperNativeRootRegistration.RegistrationReviewChannel[]? rootActivationChannels = null,
            OriginalLargeSectionReviewFixtureResolver? largeSectionReview = null,
            HomeDeveloperGitEnrollmentChannel? gitEnrollment = null)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This fixture requires the genuine Linux Home/Files native owners.");
            if (enableActualProjectSetup && (!canonicalSavedProject || !bindSavedStore))
                throw new ArgumentException("The actual setup fixture requires the canonical saved-project Files binding.", nameof(enableActualProjectSetup));
            var rig = new Rig();
            try
            {
                rig._root = Directory.CreateTempSubdirectory("nine-to-one-original-publication-").FullName;
                File.SetUnixFileMode(rig._root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                if (canonicalSavedProject)
                {
                    var buildRoot = Directory.CreateDirectory(Path.Combine(rig._root, "Build")).FullName;
                    File.SetUnixFileMode(buildRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    rig._savedStore = new(buildRoot, rootActivationChannels is null
                        ? null : () => rig.Graph.GetRequiredService<HomeDeveloperProjectSetupJournal>());
                    rig._savedStores.Add(rig._savedStore);
                }
                var homeRoot = Directory.CreateDirectory(Path.Combine(rig._root, "Home")).FullName;
                File.SetUnixFileMode(homeRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                NativeFilesWorkspaceService? files = null;
                NativeFilesWorkspaceAuthority? authority = null;
                HomeDeveloperProjectReadAdmissionSource? reads = null;
                HomeDeveloperProjectEditAdmissionSource? edits = null;
                HomeDeveloperManualProjectExecutionAdmissionSource? runs = null;
                var readPolicy = new HomeDeveloperProjectReadActionPolicySource();
                var editPolicy = new HomeDeveloperProjectEditActionPolicySource();
                var runPolicy = new HomeDeveloperManualProjectExecutionActionPolicySource();
                var setupPolicy = enableActualProjectSetup ? new HomeDeveloperProjectSetupActionPolicySource() : null;
                var runResolver = new HomeDeveloperManualProjectExecutionResourceResolver(() => runs ?? throw new InvalidOperationException("Actual manual Run owner is not resolved."));
                var readResolver = new HomeDeveloperProjectReadResourceResolver(() => reads ?? throw new InvalidOperationException("Actual READ owner is not resolved."));
                var editResolver = new HomeDeveloperProjectEditResourceResolver(() => edits ?? throw new InvalidOperationException("Actual WRITE owner is not resolved."));
                var destinationResolver = new FilesDeveloperOriginalSetupDestinationResolver(
                    () => rig.Graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>());
                var resolvers = new List<ICanonicalResourceAccessResolver> { readResolver, editResolver, runResolver };
                if (canonicalSavedProject && bindSavedStore) resolvers.Add(destinationResolver);
                var policies = new List<IHomeActionPolicySource> { readPolicy, editPolicy, runPolicy };
                if (setupPolicy is not null) policies.Add(setupPolicy);
                if (rootFolderReview is not null)
                {
                    resolvers.Add(rootFolderReview);
                    policies.Add(rootFolderReview);
                }
                if (rootBindingReview is not null)
                {
                    resolvers.Add(rootBindingReview);
                    policies.Add(rootBindingReview);
                }
                if (rootWorkspaceReview is not null)
                {
                    resolvers.Add(rootWorkspaceReview);
                    policies.Add(rootWorkspaceReview);
                }
                if (rootActivationChannels is not null)
                {
                    resolvers.AddRange(rootActivationChannels);
                    policies.AddRange(rootActivationChannels);
                }
                if (largeSectionReview is not null)
                {
                    resolvers.Add(largeSectionReview);
                    policies.Add(largeSectionReview);
                }
                if (gitEnrollment is not null)
                {
                    resolvers.Add(gitEnrollment);
                    policies.Add(gitEnrollment);
                }
                var homeStatePath = Path.Combine(homeRoot, "state.json");
                var homeState = persistedObserver is null ? new FileHomeCoreStateStore(homeStatePath)
                    : new FileHomeCoreStateStore(homeStatePath, persistedObserver);
                rig._registration = CloudflareLocalDomainRegistration.CreateOriginal(
                    homeState, new OperatingSystemPrincipalSource(), new Paths(rig._root),
                    originalResolvers: resolvers, originalPolicies: policies,
                    configureOriginalStores: identity =>
                    {
                        files = new(identity.StateStore, identity.Profiles, rootActivationChannels is null
                            ? null : () => rig.Graph.GetRequiredService<HomeDeveloperProjectSetupJournal>());
                        return new([files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = files });
                    },
                    configureOriginalResolvers: components =>
                    {
                        authority = new(files!, components.Identity.Profiles, components.Ownership);
                        return new([], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceAuthority)] = authority });
                    });
                rig.Home = rig._registration.OriginalHome;
                var services = new ServiceCollection();
                services.AddHavenInfrastructure();
                services.AddHavenPlannerInfrastructure();
                services.AddHavenOriginalTaskExecutionServices();
                rig._registration.ConfigureOriginalServices(services);
                services.AddSingleton(files!); services.AddSingleton(authority!);
                services.AddFilesNativeHost();
                services.AddHavenOwnedDeveloperSourceReads(rig.Home,
                    provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(), readResolver, readPolicy, presentManualReview);
                services.AddHavenOwnedDeveloperSourceEdits(rig.Home,
                    provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(), editResolver, editPolicy, presentManualReview);
                services.AddHavenOwnedDeveloperManualExecution(rig.Home,
                    provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(), runResolver, runPolicy, presentManualReview);
                if (setupPolicy is not null)
                    services.AddHavenOwnedDeveloperSetups(rig.Home,
                        provider => provider.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(),
                        provider => provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(),
                        _ => rig._setupSteps ?? throw new InvalidOperationException("The SAME retained Files step outcome owner is unavailable."),
                        setupPolicy);
                services.AddSingleton<DeveloperManualProjectProcessOwner>(provider => new(provider.GetRequiredService<NativeFilesWorkspaceService>(),
                    provider.GetRequiredService<FilesDeveloperOriginalSourceSelection>(), provider.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>(),
                    provider.GetRequiredService<HomeDeveloperManualProjectExecutionAdmissionSource>(),
                    Assert.IsAssignableFrom<IWorkspaceOriginalInvocationSource>(provider.GetRequiredService<IWorkspaceToolService>())));
                Func<IServiceProvider, IDeveloperProjectOriginalPhysicalCaptureSource> kernelFactory = provider =>
                {
                    var workspaceTool = Assert.IsType<WorkspaceToolService>(provider.GetRequiredService<IWorkspaceToolService>());
                    // Pure join guards retain the SAME cycle owner after DI admission closes.
                    Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> selections = () => rig.Selections
                        ?? throw new InvalidOperationException("The SAME retained Files source selection owner is unavailable.");
                    if (enableActualProjectSetup)
                        return workspaceTool.CreateOriginalDeveloperCaptureSource(
                            provider.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>(), selections,
                            () => rig._setupPermissions ?? throw new InvalidOperationException("The SAME retained Home setup permission owner is unavailable."),
                            () => rig.SavedStore,
                            () => rig._setupSteps ?? throw new InvalidOperationException("The SAME retained Files execution-binding owner is unavailable."),
                            provider.GetRequiredService<IDeveloperProjectOriginalEditAdmissionSource>());
                    return workspaceTool.CreateOriginalDeveloperCaptureSource(
                        provider.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>(), selections,
                        () => throw new NotSupportedException("Project setup is not enabled by this source publication fixture."),
                        provider.GetRequiredService<IDeveloperProjectOriginalEditAdmissionSource>());
                };
                if (canonicalSavedProject && bindSavedStore)
                {
                    // Exercise the actual production Files setup/source factory. Its same-cycle
                    // setup callbacks are real only when this fixture explicitly enables setup;
                    // otherwise the absent capability remains fail-closed.
                    if (enableActualProjectSetup)
                        services.AddSingleton<FileDeveloperWorkspaceStore>(rig.SavedStore);
                    services.AddFilesOriginalDeveloperSetups(destinationResolver, kernelFactory,
                        provider => provider.GetRequiredService<HomeDeveloperProjectSetupJournal>(),
                        provider => provider.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>(),
                        provider => provider.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
                        _ => rig.SavedStore);
                }
                else
                {
                    services.AddSingleton<IDeveloperProjectOriginalPhysicalCaptureSource>(kernelFactory);
                    services.AddSingleton<FilesDeveloperOriginalSourceSelection>(provider => new(
                        provider.GetRequiredService<NativeFilesWorkspaceAuthority>(),
                        provider.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>(),
                        provider.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>()));
                }
                rig._graph = services.BuildServiceProvider();
                rig.Reads = reads = rig._graph.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>();
                rig.Edits = edits = rig._graph.GetRequiredService<HomeDeveloperProjectEditAdmissionSource>();
                rig.Runs = runs = rig._graph.GetRequiredService<HomeDeveloperManualProjectExecutionAdmissionSource>();
                rig.ProcessOwner = rig._graph.GetRequiredService<DeveloperManualProjectProcessOwner>();
                rig.Kernel = rig._graph.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>();
                rig.Selections = rig._graph.GetRequiredService<FilesDeveloperOriginalSourceSelection>();
                if (enableActualProjectSetup)
                {
                    rig._setupPermissions = rig._graph.GetRequiredService<HomeDeveloperProjectSetupPermissionSource>();
                    rig._setupJournal = rig._graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
                    rig._setupScopes = rig._graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
                    rig._setupSteps = rig._graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>();
                }
                Assert.Same(rig.Edits, rig._graph.GetRequiredService<IWorkspaceManualEditFinalFenceValidator>());
                Assert.Same(rig.Reads, rig._graph.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>());
                var filesRoot = Directory.CreateDirectory(Path.Combine(rig._root, "chosen-files")).FullName;
                rig._workspace = await rig.Keep(files!.ConfigureNewAsync(filesRoot, rig.Home.LocalStoreOwnership, rig.Token));
                rig.ProjectRoot = Directory.CreateDirectory(Path.Combine(filesRoot, "existing-project")).FullName;
                File.SetUnixFileMode(rig.ProjectRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await File.WriteAllTextAsync(rig.SeedPath, "existing independent source\n", rig.Token);
                if (existingTarget is not null) await File.WriteAllTextAsync(rig.TargetPath, existingTarget, rig.Token);
                if (canonicalSavedProject) await rig.CreateSavedFixtureAsync(registerSavedProject, manualRunCommand);
                return rig;
            }
            catch (Exception primary)
            {
                rig.PreserveStorage = true;
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup) { throw new AggregateException("Actual publication fixture acquisition and cleanup failed.", primary, cleanup); }
                throw;
            }
        }

        internal Task<T> Keep<T>(Task<T> actual) { _raw.Add(actual); return actual; }
        internal Task Keep(Task actual) { _raw.Add(actual); return actual; }
        internal IWorkspaceOriginalInvocation RetainInvocation(IWorkspaceOriginalInvocation invocation)
        { _fences.Add(invocation); return invocation; }
        internal IWorkspaceToolFinalFence RetainFence(IWorkspaceToolFinalFence fence)
        {
            _fences.Add(Assert.IsAssignableFrom<IAsyncDisposable>(fence));
            return fence;
        }
        internal IDeveloperOriginalRegisteredProjectNativeSource RetainRegisteredNativeSource(
            IDeveloperOriginalRegisteredProjectNativeSource source)
        {
            _registeredNativeSources.Add(source);
            return source;
        }
        internal void AssertGenuineManualComposition(IWorkspaceToolFinalFence fence)
        {
            // An optional, absent process-consent dependency must not make DI select the legacy
            // constructor and silently discard the actual Home manual-fence validator.
            Assert.Null(Graph.GetService<Func<IWorkspaceOriginalProcessStartConsentSource>>());
            Assert.Same(Edits, Graph.GetRequiredService<IWorkspaceManualEditFinalFenceValidator>());
            Assert.True(FenceAuthority.IsIssuedOriginal(fence));
            // Independent negative control: the preserved three-argument authority has no manual
            // validator. Merely holding a genuine fence from another composition grants nothing.
            var legacy = new WorkspaceTaskRunEffectAuthority(Graph.GetRequiredService<TaskRunPermissionAuthority>(),
                Graph.GetRequiredService<IPermissionDecisionEngine>(), Graph.GetRequiredService<IPermissionOriginalEffectFence>());
            Assert.False(legacy.IsIssuedOriginal(fence));
        }
        internal void Expect(Exception error)
        {
            if (error is AggregateException group) foreach (var child in group.InnerExceptions) Expect(child);
            else _expected.Add(error);
        }
        internal async Task RefusesAsync(Func<Task> operation, bool unsupportedCapability = false)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(async () => await Keep(operation()));
            // Exact observed refusal occurrences alone are expected at independent owner drain.
            // New cleanup failures are never suppressed because a negative test was requested.
            Expect(error);
            Assert.All(Leaves(error), cause => Assert.True(unsupportedCapability
                    ? cause is NotSupportedException
                    : cause is UnauthorizedAccessException or IOException or ArgumentException or ObjectDisposedException,
                "Expected the declared source/permission refusal or explicitly requested unsupported capability, not an unrelated failure: " + cause));
        }
        internal async Task<Source> OpenReadAsync()
        {
            var selection = await Keep(Selections.SelectOriginalExistingProjectAsync(_workspace.Configuration.StoreId, ProjectRoot, Token));
            var operation = Keep(Reads.AcquireOriginalAsync(selection, Token));
            await DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
            var read = await operation;
            return new(selection, read, await Keep(Selections.CaptureOriginalAsync(selection, read, Token)));
        }
        private async Task CreateSavedFixtureAsync(bool register, string? manualRunCommand)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This fixture owns Linux saved-project metadata.");
            var projectId = Guid.NewGuid();
            var rootId = Guid.NewGuid();
            var repository = new DeveloperSourceControlBinding("manual-local-source", rootId, "git", "local-fixture/" + projectId.ToString("N"));
            var draft = DeveloperWorkspace.Create([new(rootId, ProjectRoot)]) with
            {
                Projects = [new(projectId, "generic", "Actual manual saved source", [rootId], "CUI", null, "none", [], [], [], [], null)],
                SourceControlBindings = [repository]
            };
            if (manualRunCommand is not null)
                draft = draft with
                {
                    Projects = [draft.Projects[0] with { RunConfigurationIds = ["manual-console"] }],
                    RunConfigurations = [new("manual-console", DeveloperRunConfigurationSelection.ProviderId, projectId.ToString("D"), "console", [],
                        rootId.ToString("D"), "local", [], null) { Command = manualRunCommand, TimeoutSeconds = 10 }]
                };
            var created = await Keep(SavedStore.CreateAsync(draft, Token));
            Assert.True(created.Succeeded);
            var workspace = Assert.IsType<DeveloperWorkspace>(created.Value);
            var project = Assert.Single(workspace.Projects);
            var root = Assert.Single(workspace.Roots);
            _savedProject = new(new(workspace.WorkspaceId, workspace.Revision, project.ProjectId, project.Revision, root.RootId, repository.BindingId),
                workspace, project, root, Assert.Single(workspace.SourceControlBindings));
            File.SetUnixFileMode(SavedStore.OriginalWorkspaceMetadataDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(SavedMetadataPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            // Fixture setup uses the genuine owning provider and registry, with no Task/Conversation/
            // Container and no reconstructed setup ACK. This is not a production source publication.
            _savedFolder = HostedItemId.New();
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), _workspace.Actor.ActorId, _savedFolder, null, null,
                "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null);
            Assert.True((await Keep(_workspace.Provider.MutateAsync(operation, "actual-manual-saved-project", Token))).IsSuccess);
            if (register) await RegisterSavedProjectAsync();
        }
        internal async Task ConfigureSavedStagesAsync()
        {
            var original = Saved;
            var task = new DeveloperTaskDefinition("fixture-build", "Fixture build", "workspace", "local", original.Root.RootId.ToString("D"), [],
                [new("compile", DeveloperBuildStageKind.Compile, "Compile", [], "printf 'saved-stage-ready'; printf 'stage-error' >&2; printf compiled > stage-built.txt", [], TimeSpan.FromSeconds(10)),
                 new("test", DeveloperBuildStageKind.Test, "Tests", [], "printf 'actual test failure' >&2; exit 7", [], TimeSpan.FromSeconds(10)),
                 new("package", DeveloperBuildStageKind.Package, "Package", ["compile"], "printf package > must-not-start.txt", [], TimeSpan.FromSeconds(10)),
                 new("diagnostics", DeveloperBuildStageKind.Compile, "Reported problems", [],
                     "printf 'seed.txt(1,10): error DEVFIX001: fixture reported problem\\n../outside.cs(1,1): warning DEVFIX002: outside project\\n'; exit 3", [], TimeSpan.FromSeconds(10))], true);
            var saved = await Keep(SavedStore.SaveAsync(original.Workspace with { Tasks = [task] }, original.Workspace.Revision, Token));
            Assert.True(saved.Succeeded, saved.Error?.Message);
            var workspace = Assert.IsType<DeveloperWorkspace>(saved.Value);
            _savedProject = original with { Reference = original.Reference with { WorkspaceRevision = workspace.Revision }, Workspace = workspace };
        }
        internal async Task RegisterSavedProjectAsync()
        {
            var registered = await Keep(_workspace.Directories.RegisterProfileAsync(Guid.Parse(_workspace.Actor.ProfileId), _savedFolder,
                "dev.project." + Saved.Project.ProjectId.ToString("N"), ProjectRoot, Token));
            Assert.True(registered.IsSuccess);
            var observed = await Keep(_workspace.Directories.ObserveOriginalCurrentProjectRegistrationAsync(
                Guid.Parse(_workspace.Actor.ProfileId), "dev.project." + Saved.Project.ProjectId.ToString("N"),
                _workspace.Provider, _workspace.Configuration.StoreId, _workspace.Configuration.RootDirectory,
                body => body(), task => _raw.Add(task), Token));
            _savedRegistryPath = observed.StatePath;
            Assert.Equal(ProjectRoot, observed.Binding.DirectoryPath);
            Assert.Equal(_savedFolder, observed.Binding.FolderId);
        }
        internal async Task<Source> OpenRegisteredReadAsync(DeveloperResolvedProject? selected = null)
        {
            var selection = await Keep(Selections.SelectOriginalRegisteredProjectAsync(
                _workspace.Configuration.StoreId, selected ?? Saved, Token));
            var operation = Keep(Reads.AcquireOriginalAsync(selection, Token));
            await DecideNextAsync(operation, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
            var read = await operation;
            return new(selection, read, await Keep(Selections.CaptureOriginalAsync(selection, read, Token)));
        }
        internal void AssertRegisteredDescriptor(Source source)
        {
            var owner = Assert.IsAssignableFrom<IDeveloperOriginalRegisteredProjectSelectionSource>(Selections);
            var descriptor = owner.GetOriginalRegisteredDescriptor(source.Selection);
            Assert.True(owner.IsIssuedOriginalRegisteredDescriptor(source.Selection, descriptor));
            Assert.Same(SavedStore, descriptor.OriginalStore);
            Assert.Equal(Saved.Reference.WorkspaceId, descriptor.WorkspaceId);
            Assert.Equal(Saved.Reference.WorkspaceRevision, descriptor.WorkspaceRevision);
            Assert.Equal(Saved.Reference.ProjectId, descriptor.ProjectId);
            Assert.Equal(Saved.Reference.ProjectRevision, descriptor.ProjectRevision);
            Assert.Equal(Saved.Reference.RootId, descriptor.RootId);
            Assert.Equal(Saved.Reference.RepositoryBindingId, descriptor.RepositoryBindingId);
            Assert.Equal(ProjectRoot, descriptor.RegisteredProjectRoot);
            Assert.Equal(ProjectRoot, source.Capture.OriginalExistingProjectRoot);
            Assert.Equal(SavedRegistryPath, descriptor.OriginalRegistrationStatePath);
            Assert.Equal(_workspace.Actor, descriptor.OriginalActor);
            Assert.Same(Selections, Graph.GetRequiredService<IDeveloperProjectOriginalPhysicalReadSelectionSource>());
            Assert.Same(Selections, Graph.GetRequiredService<IDeveloperProjectOriginalEditScopeSource>());
            Assert.Same(Selections, Graph.GetRequiredService<IDeveloperProjectOriginalCaptureAuthority>());
            Assert.Null(Graph.GetService<HomeDeveloperProjectSetupJournal>());
            Assert.Null(Graph.GetService<IDeveloperProjectOriginalSetupPermissionSource>());
            var snapshot = Assert.IsAssignableFrom<IDeveloperOriginalRegisteredProjectSnapshotDescriptor>(descriptor);
            AssertSameJson(Saved.Project, snapshot.ExactSelectedProjectJson);
            AssertSameJson(Saved.Root, snapshot.ExactSelectedRootJson);
            Assert.NotNull(snapshot.ExactSelectedRepositoryJson);
            AssertSameJson(Saved.Repository, snapshot.ExactSelectedRepositoryJson!);
            var scope = Assert.Single(Selections.GetOriginalReadScopes(source.Selection));
            AssertScopeIdentity(scope.Id, Saved.Reference.WorkspaceId);
            AssertScopeIdentity(scope.Id, Saved.Reference.ProjectId);
            AssertScopeIdentity(scope.Id, Saved.Reference.RootId);
        }
        internal void AssertRegisteredWriteScope(HomePermissionRequest request)
        {
            var binding = Assert.IsType<HomeCanonicalResourceBinding>(request.Impact.ResourceBinding);
            Assert.Equal(_workspace.Actor, binding.OriginalActor);
            var scope = Assert.Single(binding.Scopes);
            Assert.Equal(ResourceAccess.Write, scope.Access);
            AssertScopeIdentity(scope.Id, Saved.Reference.WorkspaceId);
            AssertScopeIdentity(scope.Id, Saved.Reference.ProjectId);
            AssertScopeIdentity(scope.Id, Saved.Reference.RootId);
        }
        private static void AssertScopeIdentity(string scope, Guid identity) => Assert.True(
            scope.Contains(identity.ToString("D"), StringComparison.Ordinal) || scope.Contains(identity.ToString("N"), StringComparison.Ordinal),
            "The real reviewed scope must retain its issuer-validated canonical ID: " + identity);
        private static void AssertSameJson<T>(T expected, string actual)
        {
            using var document = JsonDocument.Parse(actual);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                document.RootElement), "The observed descriptor must retain the exact selected saved record.");
        }
        internal async Task<DeveloperResolvedProject> CreateForeignSavedReferenceAsync()
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This fixture owns Linux saved-project metadata.");
            var root = Directory.CreateDirectory(Path.Combine(_root, "ForeignBuild")).FullName;
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var foreignStore = new FileDeveloperWorkspaceStore(root);
            _savedStores.Add(foreignStore);
            var created = await Keep(foreignStore.CreateAsync(Saved.Workspace with { WorkspaceId = Guid.NewGuid() }, Token));
            Assert.True(created.Succeeded);
            var workspace = Assert.IsType<DeveloperWorkspace>(created.Value);
            return new(Saved.Reference with { WorkspaceId = workspace.WorkspaceId, WorkspaceRevision = workspace.Revision },
                workspace, Assert.Single(workspace.Projects), Assert.Single(workspace.Roots), Assert.Single(workspace.SourceControlBindings));
        }
        internal async Task<ReplacedFixtureFile> ReplaceObservedFileAsync(string path)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This fixture owns Linux native replacement controls.");
            var bytes = await File.ReadAllBytesAsync(path, Token);
            var held = path + ".held-original-" + Guid.NewGuid().ToString("N");
            File.Move(path, held);
            try
            {
                await File.WriteAllBytesAsync(path, bytes, Token);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return new(path, held, bytes);
            }
            catch { PreserveStorage = true; throw; }
        }
        internal void RestoreObservedFile(ReplacedFixtureFile replacement)
        {
            File.Delete(replacement.Path);
            File.Move(replacement.HeldPath, replacement.Path);
        }
        internal async Task<(IDeveloperProjectOriginalEditAdmission Write, HomePermissionRequest Request)> CreateAdmissionAsync(Source source, string text)
        {
            var operation = Keep(Edits.AcquireOriginalCreateAsync(source.Selection, source.Capture, Target, text, Token));
            var request = await DecideNextAsync(operation, HomeDeveloperProjectEditAdmissionSource.CreateAction, HomeApprovalChoice.Accept);
            return (await operation, request);
        }
        internal async Task AssertUnpublishedRequestAsync(HomePermissionRequest request)
        {
            var observed = await Keep(Home.Permissions.ReadRequestObservationAsync(request.RequestId, Token));
            Assert.NotNull(observed);
            Assert.Contains(observed!.State, new[] { HomePermissionRequestState.Failed, HomePermissionRequestState.Cancelled });
            Assert.NotEqual(HomePermissionRequestState.Succeeded, observed.State);
        }
        internal async Task CloseUnpublishedRunAsync(IDeveloperProjectOriginalManualExecutionAdmission run, HomePermissionRequest request)
        {
            var unexpected = new List<Exception>(); Task? actual = null;
            try { actual = Keep(run.DisposeAsync().AsTask()); await actual; }
            catch (Exception error) { AddUnexpected(actual?.Exception ?? error, unexpected); }
            if (unexpected.Count != 0) throw new AggregateException("New manual Run cleanup failures remain visible.", unexpected);
            await AssertUnpublishedRequestAsync(request);
        }
        internal async Task CloseUnpublishedWriteAsync(IDeveloperProjectOriginalEditAdmission write, HomePermissionRequest request)
        {
            var unexpected = new List<Exception>();
            Task? actual = null;
            try { actual = Keep(write.DisposeAsync().AsTask()); await actual; }
            catch (Exception error) { AddUnexpected(actual?.Exception ?? error, unexpected); }
            if (unexpected.Count != 0) throw new AggregateException("New unpublished CREATE cleanup failures remain visible.", unexpected);
            await AssertUnpublishedRequestAsync(request);
        }
        internal async Task<HomePermissionRequest> DecideNextAsync(Task actual, string action, HomeApprovalChoice choice)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                var snapshot = await Keep(Home.Permissions.GetSnapshotAsync(cancellationToken: Token));
                var pending = snapshot.PendingRequests.Where(item => item.Scope.ActionName == action &&
                    Decisions.All(decided => decided.RequestId != item.RequestId)).ToArray();
                if (pending.Length != 0)
                {
                    var request = Assert.Single(pending);
                    Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                    Assert.True(request.Policy.RequiresPerActionApproval);
                    Assert.False(actual.IsCompleted, "The protected operation must await its actual Home decision.");
                    if (action == HomeDeveloperProjectEditAdmissionSource.CreateAction) Assert.False(File.Exists(TargetPath));
                    Assert.True((await Keep(Home.Permissions.DecideAsync(request.RequestId, choice, cancellationToken: Token))).Succeeded);
                    Decisions.Add(request); return request;
                }
                if (actual.IsCompleted) { await actual; throw new InvalidOperationException("The original operation completed without its separate Home approval."); }
                await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
            }
            throw new TimeoutException("No genuine pending Home request for " + action);
        }
        internal async Task<HomePermissionRequest> ObservePendingAsync(Task actual, string action)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                var snapshot = await Keep(Home.Permissions.GetSnapshotAsync(cancellationToken: Token));
                var pending = snapshot.PendingRequests.Where(item => item.Scope.ActionName == action &&
                    Decisions.All(decided => decided.RequestId != item.RequestId)).ToArray();
                if (pending.Length != 0)
                {
                    var request = Assert.Single(pending);
                    Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
                    Assert.True(request.Policy.RequiresPerActionApproval);
                    Assert.False(actual.IsCompleted);
                    return request;
                }
                if (actual.IsCompleted) { await actual; throw new InvalidOperationException("The source did not wait for genuine READ approval."); }
                await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
            }
            throw new TimeoutException("No actual pending Home READ before native metadata observation.");
        }
        internal async Task RefusesInvalidSavedMetadataAsync(Func<Task> operation)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(async () => await Keep(operation()));
            Expect(error);
            Assert.All(Leaves(error), cause => Assert.True(cause is JsonException,
                "The deliberately malformed stored document must produce only its actual JSON parse failure, not an unrelated failure: " + cause));
        }
        internal async Task RefusesForeignRegisteredOwnerAsync(Func<Task> operation)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(async () => await Keep(operation()));
            Expect(error);
            Assert.All(Leaves(error), cause => Assert.IsType<UnauthorizedAccessException>(cause));
        }
        internal async Task CloseRegisteredNativeSourcesAsync()
        {
            var errors = new List<Exception>();
            foreach (var source in _registeredNativeSources)
            {
                Task? actual = null;
                try { actual = Keep(source.CloseAndDrainOriginalAsync()); await actual; }
                catch (Exception error) { AddUnexpected(actual?.Exception ?? error, errors); }
            }
            if (errors.Count != 0) throw new AggregateException("Independent registered native-source cleanup failed.", errors);
        }
        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            async Task Close(Func<Task> source)
            {
                Task? actual = null;
                try { actual = source(); await actual; }
                catch (Exception error) { AddUnexpected(actual?.Exception ?? error, errors); }
            }
            // Acquire and join each original close independently, preserving new cleanup failures.
            foreach (var fence in _fences) await Close(() => fence.DisposeAsync().AsTask());
            // Each explicitly borrowed native owner is closed independently. Only the exact
            // already-observed operation failures are expected; a new close failure still fails.
            foreach (var source in _registeredNativeSources) await Close(() => Keep(source.CloseAndDrainOriginalAsync()));
            if (ProcessOwner is not null) await Close(ProcessOwner.CloseAndDrainOriginalAsync);
            if (Runs is not null) await Close(Runs.CloseAndDrainOriginalManualExecutionsAsync);
            if (_setupPermissions is not null) await Close(_setupPermissions.CloseAndDrainOriginalSetupsAsync);
            if (_setupSteps is not null) await Close(_setupSteps.CloseAndDrainOriginalFolderSetupsAsync);
            if (_setupScopes is not null) await Close(_setupScopes.CloseAndDrainOriginalSetupScopesAsync);
            if (_setupJournal is not null) await Close(_setupJournal.CloseAndDrainAsync);
            if (Edits is not null) await Close(Edits.CloseAndDrainOriginalEditsAsync);
            if (Reads is not null) await Close(Reads.CloseAndDrainOriginalReadsAsync);
            if (Selections is not null) await Close(Selections.CloseAndDrainOriginalSelectionsAsync);
            if (Kernel is not null) await Close(Kernel.CloseAndDrainOriginalCapturesAsync);
            // The saved store has no owner-level disposal contract: each operation owns its
            // file/lock lifetime. Join every enrolled store Task before removing fixture data.
            foreach (var actual in _raw.Distinct<Task>(ReferenceEqualityComparer.Instance))
                try { await actual; } catch (Exception error) { AddUnexpected(actual.Exception ?? error, errors); }
            GC.KeepAlive(_savedStores);
            if (_graph is not null) await Close(() => _graph.DisposeAsync().AsTask());
            if (_registration is not null) await Close(_registration.CloseOriginalHomeAfterBorrowersAsync);
            else if (Home is not null) await Close(Home.CloseAndDrainAsync);
            if (errors.Count != 0) throw new AggregateException("Genuine publication owners or independent cleanup did not settle; fixture retained at " + _root, errors);
            if (!PreserveStorage && _root is not null && Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        private void AddUnexpected(Exception error, List<Exception> errors)
        {
            if (error is AggregateException group) { foreach (var child in group.InnerExceptions) AddUnexpected(child, errors); return; }
            if (!_expected.Contains(error) && !errors.Any(prior => ReferenceEquals(prior, error))) errors.Add(error);
        }
        private static IEnumerable<Exception> Leaves(Exception error) => error is AggregateException group
            ? group.InnerExceptions.SelectMany(Leaves) : [error];
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
