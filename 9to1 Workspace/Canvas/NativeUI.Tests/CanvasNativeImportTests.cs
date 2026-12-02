using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Xunit;

namespace HavenOS.Apps.Canvas.NativeUI.Tests;

/// <summary>The actual authored host, native donor/viewport, OS-profile Home and original
/// Files commit fence. Only the OS picker result and deliberately held file handles are supplied.</summary>
[Collection("Canvas native UI")]
public sealed class CanvasNativeImportTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private const string Xopp = "<?xml version=\"1.0\"?><xournal creator=\"Canvas test\" fileversion=\"4\"><title>Ink</title><page width=\"595\" height=\"842\"><background type=\"solid\" color=\"#ffffffff\" style=\"plain\"/><layer><stroke tool=\"pen\" color=\"#000000ff\" width=\"2\">10 20 30 40 50 35</stroke></layer></page></xournal>";

    [Theory]
    [InlineData("xopp")]
    [InlineData("rnote")]
    public Task Actual_import_reviews_exact_drawing_then_creates_one_original_copy_after_Home_approval(string format) => Run(async rig =>
    {
        using var donor = CanvasRnoteDocument.Import(Compress(Xopp), "xopp", "Original donor");
        var originalIdentity = donor.Identity;
        var bytes = format == "xopp" ? Compress(Xopp) : donor.ExportRnote();
        var file = await rig.SourceAsync("selected-drawing." + format, bytes);
        rig.Picker.Enqueue(file);
        await rig.CommandAsync("canvas-import");
        Assert.True(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
        Assert.False(Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        Assert.Empty(await rig.ItemsAsync());
        Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        var preview = Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>());
        var document = Document(preview); var imported = document.Snapshot;
        Assert.NotEqual(originalIdentity.ArtifactId, imported.ArtifactId);
        Assert.Equal(format, document.CompatibilityReport.SourceFormat);
        Assert.NotNull(preview.ToDocumentPoint(new(preview.Bounds.Width / 2, preview.Bounds.Height / 2)));
        Assert.Contains(Text(rig.Window), text => text.Contains("Donor entity identity: Blocked", StringComparison.Ordinal));
        Assert.Contains(Text(rig.Window), text => text.Contains("Native page layout", StringComparison.Ordinal));
        Assert.Contains(Text(rig.Window), text => text.Contains("The source file remains unchanged", StringComparison.Ordinal));
        Assert.DoesNotContain(Text(rig.Window), text => text.Contains(rig.Workspace.Configuration.StoreId.ToString("D"), StringComparison.Ordinal));
        rig.CaptureReview(format);
        Assert.Null(await rig.Window.OriginalSurface.PrepareCloseAsync(rig.Token));
        Assert.Same(document, Document(preview));
        var nameInput = Assert.IsAssignableFrom<TextBox>(Find(rig.Window, "canvas-import-name"));
        foreach (var invalidName in new[] { " ", new string('n', 257) })
        {
            nameInput.Text = invalidName; await rig.PumpAsync();
            await rig.CommandAsync("canvas-import-create-copy");
            Assert.True(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
            Assert.Equal(imported.ArtifactId, document.Identity.ArtifactId);
            Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
            Assert.Empty(await rig.ItemsAsync());
        }
        nameInput.Text = "Reviewed native copy"; await rig.PumpAsync();
        await rig.CommandAsync("canvas-import-create-copy");
        Assert.True(file.Disposed); Assert.True(file.OpenedStream!.Disposed);
        Assert.Throws<ObjectDisposedException>(() => document.Snapshot);
        Assert.Empty(await rig.ItemsAsync());
        var pending = Assert.Single((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        Assert.Equal(CanvasCreateIntent.ActionId, pending.Scope.ActionName);
        await rig.AcceptAndFinishAsync();
        await rig.UntilAsync(() => Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        var saved = Assert.Single(await rig.ItemsAsync());
        var acknowledgement = Assert.IsType<CanvasOriginalFilesCommit>(rig.Window.OriginalFilesAcknowledgement);
        Assert.Equal(saved.Id, acknowledgement.FileId);
        Assert.Equal(imported.ArtifactId, acknowledgement.Artifact.ArtifactId);
        Assert.Equal("Reviewed native copy", acknowledgement.Artifact.DisplayName);
        Assert.NotEqual(imported.RevisionId, acknowledgement.Artifact.RevisionId);
        var history = Assert.IsType<ProductivitySnapshotHistory>(acknowledgement.Artifact.SemanticHistory);
        Assert.Equal(acknowledgement.Artifact.RevisionId.ToString("D"), history.CurrentRevision);
        var beforeRename = CanvasArtifactCodec.Deserialize(Convert.FromBase64String(Assert.Single(history.Undo).PayloadBase64));
        Assert.Equal(imported.ArtifactId, beforeRename.ArtifactId);
        Assert.Equal(imported.RevisionId, beforeRename.RevisionId);
        Assert.Equal(imported.DisplayName, beforeRename.DisplayName);
        var opened = await rig.Bridge().OpenAsync(saved.Id, rig.Workspace.Configuration.StoreId, rig.Token);
        using var reopened = CanvasRnoteDocument.Open(CanvasArtifactCodec.Serialize(opened.Artifact));
        Assert.Equal(imported.ArtifactId, reopened.Identity.ArtifactId);
        Assert.Equal(format, reopened.CompatibilityReport.SourceFormat);
        Assert.Contains(reopened.CompatibilityReport.Issues, issue => issue.Disposition == CanvasCompatibilityDisposition.Blocked);
        Assert.Contains("<svg", Encoding.UTF8.GetString(reopened.Render().Svg));
        // Exercise retained history on this detached owning document. The Files
        // original and the active host editor remain the approved named copy.
        reopened.Undo(new(reopened.Identity.RevisionId, Guid.NewGuid(),
            new(rig.Workspace.Actor.ActorId, rig.Workspace.Actor.ActorId, "Disposable import history check")));
        Assert.Equal(imported.ArtifactId, reopened.Identity.ArtifactId);
        Assert.Equal(imported.DisplayName, reopened.Snapshot.DisplayName);
        Assert.Equal("Reviewed native copy", (await rig.Bridge().OpenAsync(saved.Id, rig.Workspace.Configuration.StoreId, rig.Token)).Artifact.DisplayName);
        var editor = Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>());
        Assert.Contains(Text(editor), text => text.Contains("Donor entity identity: Blocked", StringComparison.Ordinal));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file.Path.LocalPath, rig.Token));
        Assert.Equal(1, file.OpenCalls); Assert.Equal(1, rig.Picker.Calls);
        Assert.False(rig.Picker.Options!.AllowMultiple);
        Assert.Contains("*." + format, rig.Picker.Options.FileTypeFilter!.Single().Patterns!);
        Assert.Contains((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).RecentAuditEvents,
            audit => audit.ResultCode == "CANVAS_COMMITTED" && audit.AffectedObjects.Any(value => value.ObjectId == saved.Id.ToString()));
        await rig.AssertNormalCloseAsync();
    });

    [Theory]
    [InlineData("malformed-gzip")]
    [InlineData("unsupported-xopp")]
    [InlineData("unsupported-extension")]
    public Task Refused_source_can_retry_and_cancel_without_changing_the_retained_Canvas_or_poisoning_close(string kind) => Run(async rig =>
    {
        await rig.CommandAsync("canvas-create");
        await rig.AcceptAndFinishAsync();
        await rig.UntilAsync(() => Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        var retained = Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>());
        var original = Assert.IsType<CanvasOriginalFilesCommit>(rig.Window.OriginalFilesAcknowledgement);
        var savedBytes = CanvasArtifactCodec.Serialize((await rig.Bridge().OpenAsync(original.FileId, rig.Token)).Artifact);
        await rig.CommandAsync("canvas-return-start");
        var refused = await rig.SourceAsync(kind == "unsupported-extension" ? "unavailable.svg" : "refused.xopp",
            kind == "malformed-gzip" ? [1, 2, 3] : kind == "unsupported-extension" ? Encoding.UTF8.GetBytes("<svg />") :
            Compress(Xopp.Replace("<layer>", "<layer name=\"unsupported layer\">", StringComparison.Ordinal)));
        rig.Picker.Enqueue(refused);
        await rig.CommandAsync("canvas-import");
        Assert.True(refused.Disposed);
        Assert.False(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
        Assert.Contains(Text(rig.Window), text => text.StartsWith("Import refused.", StringComparison.Ordinal));
        Assert.True(Find(rig.Window, "canvas-import").IsEnabled);
        if (kind == "unsupported-xopp")
            Assert.Contains(Text(rig.Window), text => text.Contains("drawing engine declined", StringComparison.Ordinal));
        Assert.Equal(savedBytes, CanvasArtifactCodec.Serialize((await rig.Bridge().OpenAsync(original.FileId, rig.Token)).Artifact));
        var good = await rig.SourceAsync("later-valid.xopp", Compress(Xopp));
        rig.Picker.Enqueue(good);
        await rig.CommandAsync("canvas-import");
        var preview = Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>());
        var document = Document(preview);
        Assert.True(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
        await rig.CommandAsync("canvas-import-cancel");
        Assert.True(good.Disposed); Assert.True(good.OpenedStream!.Disposed);
        Assert.Throws<ObjectDisposedException>(() => document.Snapshot);
        await rig.CommandAsync("canvas-resume");
        await rig.UntilAsync(() => Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        Assert.Same(retained, Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>()));
        Assert.Single(await rig.ItemsAsync());
        Assert.Equal(savedBytes, CanvasArtifactCodec.Serialize((await rig.Bridge().OpenAsync(original.FileId, rig.Token)).Artifact));
        Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        await rig.AssertNormalCloseAsync();
    });

    [Fact]
    public Task Denied_native_copy_request_reconciles_without_creating_a_file_or_replacing_the_retained_editor() => Run(async rig =>
    {
        await rig.CommandAsync("canvas-create"); await rig.AcceptAndFinishAsync();
        await rig.UntilAsync(() => Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        var retained = Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>());
        var original = Assert.IsType<CanvasOriginalFilesCommit>(rig.Window.OriginalFilesAcknowledgement);
        var originalBytes = CanvasArtifactCodec.Serialize((await rig.Bridge().OpenAsync(original.FileId, rig.Token)).Artifact);
        await rig.CommandAsync("canvas-return-start");
        var file = await rig.SourceAsync("denied-copy.xopp", Compress(Xopp)); rig.Picker.Enqueue(file);
        await rig.CommandAsync("canvas-import");
        var preview = Document(Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>()));
        await rig.CommandAsync("canvas-import-create-copy");
        Assert.Throws<ObjectDisposedException>(() => preview.Snapshot);
        var request = Assert.Single((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        Assert.True((await rig.Home.Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Decline,
            cancellationToken: rig.Token)).Succeeded);
        await rig.FinishAsync();
        Assert.Equal(HomePermissionRequestState.Denied, (await rig.Home.Permissions.GetAuthorizationAsync(request.RequestId, rig.Token)).State);
        Assert.True(Find(rig.Window, "canvas-launch").IsEffectivelyVisible);
        Assert.Single(await rig.ItemsAsync());
        Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        Assert.Equal(original.FileId, rig.Window.OriginalFilesAcknowledgement!.FileId);
        await rig.CommandAsync("canvas-resume");
        await rig.UntilAsync(() => Find(rig.Window, "canvas-active-workspace").IsEffectivelyVisible);
        Assert.Same(retained, Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeCuiSurface>()));
        Assert.Equal(originalBytes, CanvasArtifactCodec.Serialize((await rig.Bridge().OpenAsync(original.FileId, rig.Token)).Artifact));
        Assert.True(file.Disposed); Assert.True(file.OpenedStream!.Disposed);
        await rig.AssertNormalCloseAsync();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Held_actual_file_read_rejects_changed_actor_or_destination_before_preview_and_request(bool changeActor) => Run(async rig =>
    {
        var file = await rig.SourceAsync("held.xopp", Compress(Xopp), holdRead: true);
        rig.Picker.Enqueue(file);
        var actual = await rig.StartCommandAsync("canvas-import");
        await file.ReadEntered.Task.WaitAsync(Deadline, rig.Token);
        Func<Task>? restore = null;
        try
        {
            Assert.False(actual.IsCompleted);
            if (changeActor) restore = await rig.SwitchProfileAsync();
            else await rig.RenameCanvasFolderAsync();
            file.ReleaseRead();
            await rig.ExpectFailureAsync(actual, error => error is UnauthorizedAccessException);
            Assert.True(file.Disposed); Assert.True(file.OpenedStream!.Disposed);
            Assert.False(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
            Assert.DoesNotContain(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>(), item => item.IsEffectivelyVisible);
            Assert.Null(rig.Window.OriginalFilesAcknowledgement);
        }
        finally { file.ReleaseRead(); if (restore is not null) await restore(); }
        Assert.Empty(await rig.ItemsAsync());
        Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        await rig.AssertExpectedFaultedCloseAsync();
    });

    [Fact]
    public Task Review_confirmation_rejects_changed_folder_revision_and_disposes_preview_without_a_Home_request() => Run(async rig =>
    {
        var file = await rig.SourceAsync("reviewed.xopp", Compress(Xopp)); rig.Picker.Enqueue(file);
        await rig.CommandAsync("canvas-import");
        var document = Document(Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>()));
        await rig.RenameCanvasFolderAsync();
        var actual = await rig.StartCommandAsync("canvas-import-create-copy");
        await rig.ExpectFailureAsync(actual, error => error is UnauthorizedAccessException);
        Assert.Throws<ObjectDisposedException>(() => document.Snapshot);
        Assert.True(file.Disposed);
        Assert.False(Find(rig.Window, "canvas-import-review").IsEffectivelyVisible);
        Assert.Empty(await rig.ItemsAsync());
        Assert.Empty((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
        await rig.AssertExpectedFaultedCloseAsync();
    });

    [Fact]
    public Task A_late_original_stream_is_joined_and_disposed_when_its_finite_host_source_throws_and_close_begins() => Run(async rig =>
    {
        var file = await rig.SourceAsync("late-stream.xopp", Compress(Xopp), holdOpen: true);
        var failure = new IOException("Actual native host source failed after obtaining the original stream task.");
        rig.Picker.Enqueue(file);
        rig.AfterSource = () =>
        {
            if (file.OpenCalls == 0) return;
            rig.AfterSource = null;
            throw failure;
        };
        var actual = await rig.StartCommandAsync("canvas-import");
        await file.OpenEntered.Task.WaitAsync(Deadline, rig.Token);
        var close = rig.CloseWhileOriginalPending(actual);
        try
        {
            await rig.PumpAsync();
            Assert.False(actual.IsCompleted); Assert.False(close.IsCompleted);
            Assert.False(file.Disposed);
            file.ReleaseOpen();
            await rig.ExpectFailureAsync(actual, error => ReferenceEquals(error, failure));
            await rig.AssertExpectedFaultedCloseAsync();
            Assert.True(file.Disposed); Assert.True(file.OpenedStream!.Disposed);
            Assert.Null(rig.Window.OriginalFilesAcknowledgement);
            Assert.Empty(await rig.ItemsAsync());
        }
        finally { file.ReleaseOpen(); rig.AfterSource = null; }
    });

    [Fact]
    public Task Lost_original_authorization_ack_retains_exact_import_intent_without_enabling_Finish_or_replay() => Run(async rig =>
    {
        var file = await rig.SourceAsync("reviewed.xopp", Compress(Xopp)); rig.Picker.Enqueue(file);
        await rig.CommandAsync("canvas-import");
        var preview = Document(Assert.Single(rig.Window.GetVisualDescendants().OfType<CanvasNativeViewport>()));
        var captured = preview.Identity;
        var gate = Assert.IsType<SemaphoreSlim>(typeof(FileHomeCoreStateStore).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rig.Home.StateStore));
        var held = false; Task? authorization = null; HashSet<Task>? before = null;
        var failure = new IOException("Actual authorization source acknowledgement was lost.");
        rig.AfterSource = () =>
        {
            if (!Field<bool>(rig.Window.OriginalSurface, "_requestUncertain")) return;
            var retained = Field<List<Task>>(rig.Window.OriginalSurface, "_sourceTasks");
            if (!held)
            {
                Assert.True(gate.Wait(0)); held = true; before = new(retained, ReferenceEqualityComparer.Instance); return;
            }
            var issued = retained.Where(task => !before!.Contains(task)).ToArray();
            if (issued.Length == 0) return;
            authorization = Assert.Single(issued);
            Assert.False(authorization.IsCompleted);
            rig.AfterSource = null;
            throw failure;
        };
        try
        {
            var actual = await rig.StartCommandAsync("canvas-import-create-copy");
            await rig.ExpectFailureAsync(actual, error => ReferenceEquals(error, failure));
            Assert.NotNull(authorization); Assert.True(held);
            Assert.Throws<ObjectDisposedException>(() => preview.Snapshot);
            Assert.True(file.Disposed); Assert.True(file.OpenedStream!.Disposed);
            var surface = rig.Window.OriginalSurface;
            var arguments = Field<JsonElement>(surface, "_pendingArguments");
            var execute = Field<Delegate>(surface, "_pendingExecute");
            Assert.Equal(captured.ArtifactId, arguments.GetProperty("artifactId").GetGuid());
            Assert.Equal(captured.RevisionId, arguments.GetProperty("revisionId").GetGuid());
            Assert.True(arguments.GetProperty("sizeBytes").GetInt64() > 0);
            Assert.Equal(64, arguments.GetProperty("contentHash").GetString()!.Length);
            Assert.Null(Field<object?>(surface, "_pendingRequest"));
            Assert.True(Field<bool>(surface, "_requestUncertain"));
            gate.Release(); held = false;
            await authorization!.WaitAsync(Deadline, rig.Token);
            var request = Assert.Single((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
            Assert.Equal(CanvasCreateIntent.ActionId, request.Scope.ActionName);
            Assert.Empty(await rig.ItemsAsync());
            Assert.Null(rig.Window.OriginalFilesAcknowledgement);
            Assert.False(Find(rig.Window, "canvas-import").IsEnabled);
            Assert.False(rig.Button("Finish approved request").IsEnabled);
            // The existing real dispatcher must reject stale callers as well as buttons.
            await rig.ExpectFailureAsync(rig.DispatchOriginal("canvas.host.finish"), error => error is InvalidOperationException);
            await rig.ExpectFailureAsync(rig.DispatchOriginal("canvas.host.import"), error => error is InvalidOperationException);
            Assert.Same(execute, Field<Delegate>(surface, "_pendingExecute"));
            Assert.Equal(arguments.GetRawText(), Field<JsonElement>(surface, "_pendingArguments").GetRawText());
            Assert.Single((await rig.Home.Permissions.GetSnapshotAsync(cancellationToken: rig.Token)).PendingRequests);
            Assert.Empty(await rig.ItemsAsync());
            await rig.AssertExpectedFaultedCloseAsync();
        }
        finally { rig.AfterSource = null; if (held) gate.Release(); }
    });

    private static async Task Run(Func<Rig, Task> body)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        try
        {
            await native.Dispatch<bool>(async () =>
            {
                var rig = await Rig.CreateAsync(timeout.Token);
                try { await body(rig); }
                catch (Exception original)
                {
                    try { await rig.DisposeAsync(); }
                    catch (Exception cleanup)
                    { throw new AggregateException("The Canvas import assertion and its actual owner cleanup both failed.", original, cleanup); }
                    throw;
                }
                await rig.DisposeAsync(); return true;
            }, CancellationToken.None);
        }
        catch (Exception original)
        {
            try { await native.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("The Canvas import test and its native dispatcher cleanup both failed.", original, cleanup); }
            throw;
        }
        await native.DisposeAsync();
    }
    // Active=False removes native visuals, but the same authored control remains owned by CUI.
    // Reuse the existing host fixture's authored-tree query; positive visibility checks stay intact.
    private static Control Find(Control root, string id) => CanvasHostLaunchTests.Find(root, id);
    private static IEnumerable<string> Text(Control root) => root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "");
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static CanvasRnoteDocument Document(CanvasNativeViewport viewport) => Field<CanvasRnoteDocument>(viewport, "_document");
    private static byte[] Compress(string xml)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
        return bytes.ToArray();
    }
    private static IEnumerable<Exception> FailureLeaves(Exception error)
    {
        if (error is AggregateException { InnerExceptions.Count: > 0 } group)
            foreach (var child in group.InnerExceptions)
                foreach (var leaf in FailureLeaves(child)) yield return leaf;
        else yield return error;
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "canvas-native-import-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _process = new(), _presentation = new();
        private readonly List<Exception> _expected = [];
        private readonly List<ChosenFile> _sources = [];
        private bool _attestedClose;
        private sealed record PendingOriginalClose(CuiSceneHost Shell, Task Command, Task Close, object[] Publications);
        private PendingOriginalClose? _pendingOriginalClose;
        internal CancellationToken Token { get; private init; }
        internal readonly Picker Picker = new();
        internal Action? AfterSource;
        internal HomeNativeWindowsComposition Home = null!;
        internal NativeFilesWorkspaceService Files = null!;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal CanvasHostWindow Window = null!;
        internal HostedItemId Folder => Workspace.Configuration.AppFolders["canvas"];

        internal static async Task<Rig> CreateAsync(CancellationToken token)
        {
            var rig = new Rig { Token = token };
            try
            {
                rig.Home = new(new FileHomeCoreStateStore(Path.Combine(rig._root, "Home", "home.json")), new OperatingSystemPrincipalSource(),
                    new Paths(rig._root), new("canvas.import.test." + Guid.NewGuid().ToString("N")), originalActionPolicies: [new CanvasNativeActionPolicies()],
                    configureOriginalStores: identity =>
                    {
                        rig.Files = new(identity.StateStore, identity.Profiles);
                        return new([rig.Files], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceService)] = rig.Files, [typeof(IStorageProvider)] = rig.Picker.Source });
                    },
                    configureOriginalResolvers: ownership =>
                    {
                        rig.Authority = new(rig.Files, ownership.Identity.Profiles, ownership.Ownership);
                        return new([new FilesArtifactResourceResolver(rig.Authority)],
                            new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceAuthority)] = rig.Authority });
                    });
                await rig.Home.StartOriginalAsync().WaitAsync(Deadline, token);
                var selected = Path.Combine(rig._root, "explicit-empty-Files"); Directory.CreateDirectory(selected);
                await rig.Files.ConfigureNewAsync(selected, rig.Home.LocalStoreOwnership, token);
                rig.Workspace = await rig.Authority.GetCurrentAsync(token) ?? throw new InvalidOperationException("The actual Files workspace was not bound.");
                var factory = new CanvasHomeWindowFactory(rig.Home, rig.Files, rig.Authority, rig._process.Token);
                var surface = factory.CreateOriginalSurface(rig._presentation.Token, source => { source(); rig.AfterSource?.Invoke(); });
                rig.Window = new(surface); rig.Window.Show(); await rig.Window.Initialization.WaitAsync(Deadline, token);
                await rig.PumpAsync(); return rig;
            }
            catch (Exception original)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("The Canvas import fixture creation and its actual cleanup both failed.", original, cleanup); }
                throw;
            }
        }
        internal async Task<ChosenFile> SourceAsync(string name, byte[] bytes, bool holdOpen = false, bool holdRead = false)
        {
            var path = Path.Combine(_root, "chosen-sources", Guid.NewGuid().ToString("N"), name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, bytes, Token);
            var file = new ChosenFile(path, holdOpen, holdRead); _sources.Add(file); return file;
        }
        internal async Task<IReadOnlyList<HostedItemMetadata>> ItemsAsync()
            => (await Workspace.Provider.ListAsync(Folder, new("", Limit: 100), null, Token)).Items;
        internal CanvasFilesArtifactBridge Bridge() => new(Home.Profiles, actor => actor == Workspace.Actor ? Workspace.Provider : null,
            Workspace.Directories, Home.Resources, () => false);
        internal async Task<Task> StartCommandAsync(string id)
        {
            var previous = Window.LatestOriginalCommand;
            var button = Assert.IsAssignableFrom<Button>(Find(Window, id));
            Assert.True(button.IsEffectivelyVisible); Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await UntilAsync(() => Window.LatestOriginalCommand is not null && !ReferenceEquals(previous, Window.LatestOriginalCommand));
            return Window.LatestOriginalCommand!;
        }
        internal async Task CommandAsync(string id)
        { await (await StartCommandAsync(id)).WaitAsync(Deadline, Token); await PumpAsync(); }
        internal Button Button(string content) => Assert.Single(Window.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, content));
        internal async Task AcceptAndFinishAsync()
        {
            await UntilAsync(() => Window.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Accept once") && button.IsEnabled));
            Button("Accept once").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await UntilAsync(async () => (await Home.Permissions.GetSnapshotAsync(cancellationToken: Token)).PendingRequests.Count == 0);
            await FinishAsync();
        }
        internal async Task FinishAsync()
        {
            await UntilAsync(() => Button("Finish approved request").IsEnabled);
            var prior = Window.LatestOriginalCommand;
            Button("Finish approved request").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await UntilAsync(() => Window.LatestOriginalCommand is not null && !ReferenceEquals(prior, Window.LatestOriginalCommand));
            await Window.LatestOriginalCommand!.WaitAsync(Deadline, Token); await PumpAsync();
        }
        internal Task DispatchOriginal(string action) => ((ValueTask)typeof(CanvasHostSurface).GetMethod("DispatchAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Window.OriginalSurface, [action, null, Token])!).AsTask();
        internal async Task ExpectFailureAsync(Task actual, Predicate<Exception> expected)
        {
            var observed = await Record.ExceptionAsync(() => actual.WaitAsync(Deadline, Token));
            Assert.NotNull(observed); Assert.True(actual.IsFaulted);
            var leaves = FailureLeaves(actual.Exception!).Distinct(ReferenceEqualityComparer.Instance).Cast<Exception>().ToArray();
            Assert.NotEmpty(leaves); Assert.All(leaves, error => Assert.True(expected(error), error.ToString()));
            _expected.AddRange(leaves); await PumpAsync();
        }
        internal async Task AssertNormalCloseAsync()
        { Assert.Empty(_expected); await Window.CloseAndDrainAsync().WaitAsync(Deadline, Token); Assert.True(Window.OriginalCloseTask!.IsCompletedSuccessfully); }
        internal Task CloseWhileOriginalPending(Task original)
        {
            Dispatcher.UIThread.VerifyAccess();
            Assert.Null(_pendingOriginalClose);
            Assert.Same(Window.LatestOriginalCommand, original);
            Assert.False(original.IsCompleted);
            var shell = Field<CuiSceneHost>(Window.OriginalSurface, "_shell");
            Assert.Null(shell.OriginalClose);
            var publications = Publications(shell);
            Assert.NotEmpty(publications);
            Assert.All(publications, publication => Assert.Empty(SourceWithdrawals(publication)));
            var close = Window.CloseAndDrainAsync();
            Assert.Same(close, Window.OriginalCloseTask);
            Assert.False(Window.OriginalSurface.IsAlive);
            _pendingOriginalClose = new(shell, original, close, publications);
            return close;
        }
        internal async Task AssertExpectedFaultedCloseAsync()
        {
            var actual = Window.CloseAndDrainAsync();
            Assert.NotNull(await Record.ExceptionAsync(() => actual.WaitAsync(Deadline, Token)));
            Assert.True(actual.IsFaulted);
            if (_pendingOriginalClose is { } pending) AttestPendingOriginalWithdrawals(pending, actual);
            var leaves = FailureLeaves(actual.Exception!).ToArray();
            Assert.NotEmpty(leaves);
            Assert.All(leaves, leaf => Assert.Contains(_expected, value => ReferenceEquals(value, leaf)));
            _attestedClose = true;
        }
        private void AttestPendingOriginalWithdrawals(PendingOriginalClose pending, Task actual)
        {
            // Only this test deliberately closes the host while its exact original is still
            // pending. The CUI failure observer may then refuse a new banner publication.
            // Its private SourceWithdrawals ledger proves the exact cause; an OCE type or
            // matching message does not. Neither receipt is converted into a successful close.
            Assert.Same(pending.Close, actual);
            Assert.Same(pending.Shell, Field<CuiSceneHost>(Window.OriginalSurface, "_shell"));
            Assert.True(pending.Command.IsFaulted);
            Assert.NotEmpty(_expected);
            var originalCauses = FailureLeaves(pending.Command.Exception!).ToArray();
            var closeCauses = FailureLeaves(actual.Exception!).ToArray();
            Assert.NotEmpty(originalCauses);
            Assert.All(originalCauses, cause =>
            {
                Assert.Contains(_expected, known => ReferenceEquals(known, cause));
                Assert.Contains(closeCauses, retained => ReferenceEquals(retained, cause));
            });
            var shellClose = Assert.IsAssignableFrom<Task>(pending.Shell.OriginalClose);
            Assert.True(shellClose.IsFaulted);
            var publications = Publications(pending.Shell);
            Assert.All(pending.Publications, original =>
            {
                Assert.Contains(publications, current => ReferenceEquals(current, original));
                Assert.Empty(SourceWithdrawals(original));
            });
            foreach (var publication in publications.Where(current =>
                !pending.Publications.Any(original => ReferenceEquals(current, original))))
            {
                // An expected retired banner was refused before it acquired any native owner,
                // model, scene task or content. A later acquired/failing owner is not exempt.
                foreach (var field in new[] { "Show", "Readiness", "ShowBody", "NativePublication", "Loader", "Root",
                    "FailureLayout", "Resources", "ThemeBinding", "Actions", "TerminalActions", "ReadinessCancellation" })
                    Assert.Null(Field<object?>(publication, field));
                var withdrawals = SourceWithdrawals(publication);
                var errors = (IReadOnlyList<Exception>)publication.GetType()
                    .GetProperty("Errors", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(publication)!;
                Assert.NotEmpty(withdrawals);
                Assert.Equal(withdrawals.Count, errors.Count);
                Assert.All(errors, cause => Assert.Contains(withdrawals, known => ReferenceEquals(known, cause)));
                foreach (var cause in withdrawals)
                {
                    Assert.Contains(errors, known => ReferenceEquals(known, cause));
                    Assert.Contains(FailureLeaves(shellClose.Exception!), known => ReferenceEquals(known, cause));
                    Assert.Contains(FailureLeaves(actual.Exception!), known => ReferenceEquals(known, cause));
                    _expected.Add(cause);
                }
            }
        }
        private static object[] Publications(CuiSceneHost shell) =>
            Field<System.Collections.IEnumerable>(shell, "_originalPublications").Cast<object>().ToArray();
        private static IReadOnlyList<OperationCanceledException> SourceWithdrawals(object publication) =>
            (IReadOnlyList<OperationCanceledException>)publication.GetType()
                .GetProperty("SourceWithdrawals", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(publication)!;
        internal async Task RenameCanvasFolderAsync()
        {
            var metadata = (await Workspace.Provider.GetAsync(Folder, Token)).Value!; var now = DateTimeOffset.UtcNow;
            Assert.True((await Workspace.Provider.MutateAsync(new(new(Guid.NewGuid()), Workspace.Actor.ActorId, Folder,
                metadata.ParentId, null, "Rename", metadata.CurrentRevisionId, null, FilesOperationState.Pending, now, now, null, null),
                "Changed Canvas destination", Token)).IsSuccess);
        }
        internal async Task<Func<Task>> SwitchProfileAsync()
        {
            var read = await Home.StateStore.ReadAsync(Token);
            var old = Assert.Single(read.State!.Records, record => record.RecordId == "home.local-profile");
            var profile = old.Payload.Deserialize<HomeLocalProfile>()!;
            var changed = old with { Revision = old.Revision + 1, Payload = JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }) };
            Assert.True((await Home.StateStore.WriteAsync(changed, old.Revision, Token)).IsSuccess);
            Assert.NotEqual(Workspace.Actor, await Home.Profiles.GetCurrentAsync(Token));
            return async () => Assert.True((await Home.StateStore.WriteAsync(old with { Revision = changed.Revision + 1 }, changed.Revision, CancellationToken.None)).IsSuccess);
        }
        internal async Task PumpAsync()
        { await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); Window.UpdateLayout(); }
        internal void CaptureReview(string format)
        {
            if (Environment.GetEnvironmentVariable("NINETOONE_CANVAS_IMPORT_CAPTURE_DIR") is not { Length: > 0 } directory) return;
            Window.UpdateLayout();
            var scaling = Window.RenderScaling;
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(Window.Bounds.Width * scaling)),
                Math.Max(1, (int)Math.Ceiling(Window.Bounds.Height * scaling)));
            Directory.CreateDirectory(directory);
            using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            bitmap.Render(Window);
            bitmap.Save(Path.Combine(directory, "canvas-native-import-" + format + "-review.png"));
        }
        internal Task UntilAsync(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));
        internal async Task UntilAsync(Func<Task<bool>> condition)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (started.Elapsed < Deadline)
            { if (await condition()) return; await Task.Delay(10, Token); }
            Assert.True(await condition());
        }
        public async ValueTask DisposeAsync()
        {
            AfterSource = null; foreach (var file in _sources) { file.ReleaseOpen(); file.ReleaseRead(); }
            var errors = new List<Exception>();
            if (Window is not null)
            {
                var actual = Window.CloseAndDrainAsync();
                try { await actual; }
                catch (Exception error)
                {
                    if (!_attestedClose || !actual.IsFaulted || FailureLeaves(actual.Exception!).Any(leaf => !_expected.Any(value => ReferenceEquals(value, leaf))))
                        errors.Add(error);
                }
                try
                {
                    Window.Close(); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    if (Window.IsVisible)
                    {
                        if (!_attestedClose) errors.Add(new InvalidOperationException("The actual Canvas close was unexpectedly refused."));
                        // Negative-test teardown only, after the failed original drain was
                        // explicitly checked. This is never a successful close receipt.
                        Window.PlatformImpl?.Dispose();
                    }
                }
                catch (Exception error) { errors.Add(error); }
            }
            try { _presentation.Cancel(); _process.Cancel(); } catch (Exception error) { errors.Add(error); }
            try { if (Home is not null) await Home.CloseAndDrainAsync(); } catch (Exception error) { errors.Add(error); }
            try { _presentation.Dispose(); _process.Dispose(); } catch (Exception error) { errors.Add(error); }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException("Actual Canvas import fixture owners did not drain.", errors);
        }
    }

    // Avalonia's storage interfaces include a non-C# implementation sentinel.
    // Use the existing runtime proxy fixture pattern at the OS dialog boundary;
    // dispatch forwards the same actual Tasks and never supplies owning app success.
    private static T StorageProxy<T>(Func<string, object?[]?, object?> call) where T : class
    {
        var source = DispatchProxy.Create<T, StorageIo>();
        ((StorageIo)(object)source).Call = call;
        return source;
    }
    public class StorageIo : DispatchProxy
    {
        public Func<string, object?[]?, object?> Call = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Call(targetMethod!.Name, args);
    }

    private sealed class Picker
    {
        private readonly Queue<IStorageFile[]> _choices = new();
        internal IStorageProvider Source { get; }
        internal int Calls; internal FilePickerOpenOptions? Options;
        internal Picker() => Source = StorageProxy<IStorageProvider>((name, args) => name switch
        {
            "get_CanOpen" => true,
            "get_CanSave" or "get_CanPickFolder" => false,
            nameof(IStorageProvider.OpenFilePickerAsync) => OpenFilePickerAsync((FilePickerOpenOptions)args![0]!),
            _ => throw new NotSupportedException("No other OS picker operation was requested: " + name)
        });
        internal void Enqueue(ChosenFile file) => _choices.Enqueue([file.Source]);
        private Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        { Calls++; Options = options; return Task.FromResult<IReadOnlyList<IStorageFile>>(_choices.Dequeue()); }
    }
    private sealed class ChosenFile(string path, bool holdOpen, bool holdRead)
    {
        private IStorageFile? _source;
        internal IStorageFile Source => _source ??= StorageProxy<IStorageFile>(Invoke);
        private readonly TaskCompletionSource _openRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource OpenEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReadEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _readRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int OpenCalls; internal bool Disposed; internal TrackedStream? OpenedStream;
        public string Name => System.IO.Path.GetFileName(path);
        public Uri Path => new(path);
        internal void ReleaseOpen() => _openRelease.TrySetResult();
        internal void ReleaseRead() => _readRelease.TrySetResult();
        private object? Invoke(string name, object?[]? args)
        {
            switch (name)
            {
                case "get_Name": return Name;
                case "get_Path": return Path;
                case "get_CanBookmark": return false;
                case nameof(IStorageFile.OpenReadAsync): return OpenReadAsync();
                case nameof(IDisposable.Dispose): Disposed = true; return null;
                default: throw new NotSupportedException("No other selected-file operation was requested: " + name);
            }
        }
        private async Task<Stream> OpenReadAsync()
        {
            OpenCalls++; OpenEntered.TrySetResult();
            if (holdOpen) await _openRelease.Task;
            return OpenedStream = new TrackedStream(File.OpenRead(path), holdRead, ReadEntered, _readRelease.Task);
        }
    }
    private sealed class TrackedStream(FileStream inner, bool hold, TaskCompletionSource entered, Task release) : Stream
    {
        private bool _entered; internal bool Disposed;
        public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException("The importer must bound its actual stream reads.");
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_entered) { _entered = true; entered.TrySetResult(); if (hold) await release; }
            return await inner.ReadAsync(buffer, cancellationToken);
        }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); Disposed = true; } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); Disposed = true; GC.SuppressFinalize(this); }
    }
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root; public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser"); public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs"); public string LegacyStatePath => Path.Combine(root, "legacy");
    }
}
