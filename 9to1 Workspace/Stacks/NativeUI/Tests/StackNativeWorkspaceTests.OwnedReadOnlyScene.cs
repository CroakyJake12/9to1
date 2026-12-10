using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Xunit;

namespace HavenOS.Apps.Stacks.NativeUI.Tests;

public sealed partial class StackNativeWorkspaceTests
{
    [Fact]
    public async Task Owner_revocation_withdraws_live_read_only_view_synchronously_on_UI_thread()
    {
        var (engine, directory) = await ProjectAsync();
        var project = await engine.OpenProjectAsync();
        var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
        byte[] before = await File.ReadAllBytesAsync(manifest);
        await using var native = HeadlessUnitTestSession.StartNew(typeof(StackNativeTestApplication));
        Assert.True(await native.Dispatch<bool>(async () =>
        {
            using var owner = new CancellationTokenSource();
            var mounted = new StackOwnedReadOnlyScene(new(engine, Actor), project.ProjectId, new ReadyStack(), owner.Token);
            var root = Assert.IsType<Border>(mounted.View);
            var window = new Window { Content = root };
            window.Show();
            try
            {
                Assert.Equal(CuiSceneAvailabilityState.Ready, (await mounted.OriginalShow).State);
                Assert.NotNull(Assert.IsType<CuiSceneHost>(root.Child).Content);
                owner.Cancel();
                Assert.False(root.IsVisible);
                Assert.Null(root.Child);
                var original = mounted.CloseOriginalAsync();
                await original;
                Assert.Same(original, mounted.CloseOriginalAsync());
                Assert.Equal(before, await File.ReadAllBytesAsync(manifest));
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_revocation_detaches_before_genuine_inflight_project_read_settles(bool revokeInsideProvider)
    {
        var (seed, directory) = await ProjectAsync();
        var project = await seed.OpenProjectAsync();
        var store = new GatedReadStore(new JsonFileStackProjectStore(directory));
        var before = await File.ReadAllBytesAsync(Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath));
        await using var native = HeadlessUnitTestSession.StartNew(typeof(StackNativeTestApplication));
        Assert.True(await native.Dispatch<bool>(async () =>
        {
            using var owner = new CancellationTokenSource();
            if (revokeInsideProvider) store.RevokeInsideProvider = owner.Cancel;
            var mount = new StackOwnedReadOnlyScene(new(new StackEngine(store), Actor), project.ProjectId, new ReadyStack(), owner.Token);
            var view = Assert.IsType<Border>(mount.View);
            var window = new Window { Content = view };
            window.Show();
            try
            {
                Assert.Equal(CuiSceneAvailabilityState.Ready, (await mount.OriginalShow).State);
                var host = Assert.IsType<CuiSceneHost>(view.Child);
                var open = host.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "OpenProject");
                Assert.True(open.IsEnabled);
                store.Hold = true;
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var action = host.CaptureOriginalActionSettlement(mount.OriginalShow);
                Assert.False(action.IsCompleted);
                if (revokeInsideProvider)
                {
                    store.RevokeNow.SetResult();
                    await store.Revoked.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    // The provider can cancel off the UI thread. Queue after the exact
                    // Send-priority withdrawal before inspecting the actual host.
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                }
                else owner.Cancel();
                var drain = mount.CloseOriginalAsync();
                Assert.False(view.IsVisible);
                Assert.Null(view.Child);
                Assert.False(drain.IsCompleted);

                store.Release.SetResult();
                var result = await Record.ExceptionAsync(() => drain.WaitAsync(TimeSpan.FromSeconds(10)));
                // CUI reports cancellation of the originally admitted work rather than replacing
                // its evidence with success; particular wrapping belongs to the shared host.
                Assert.True(result is null or OperationCanceledException ||
                    result is AggregateException aggregate && aggregate.Flatten().InnerExceptions.All(e => e is OperationCanceledException),
                    result?.ToString());
                Assert.True(action.IsCompleted);
                Assert.Same(drain, mount.CloseOriginalAsync());
                Assert.Null(view.Child);
                Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath)));
                return true;
            }
            finally { store.RevokeNow.TrySetResult(); store.Release.TrySetResult(); window.Close(); }
        }, CancellationToken.None));
    }

    private sealed class GatedReadStore(JsonFileStackProjectStore actual) : IStackOriginalSourceProjectStore
    {
        internal volatile bool Hold;
        public string ProjectDirectory => actual.ProjectDirectory;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource RevokeNow { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action? RevokeInsideProvider;
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<StackOriginalSourceLoad> LoadOriginalAsync(CancellationToken token = default)
        {
            if (!Hold) return await actual.LoadOriginalAsync(token).ConfigureAwait(false);
            Entered.TrySetResult();
            if (RevokeInsideProvider is { } revoke)
            {
                await RevokeNow.Task.ConfigureAwait(false);
                revoke(); // Deliberately carries the original workspace operation context.
                Revoked.TrySetResult();
            }
            await Release.Task.ConfigureAwait(false); // Exact original provider may ignore cancellation.
            return await actual.LoadOriginalAsync(CancellationToken.None).ConfigureAwait(false);
        }
        public Task ValidateOriginalRevisionAsync(IStackOriginalSourceRevision revision, CancellationToken token = default) =>
            actual.ValidateOriginalRevisionAsync(revision, token);
        public Task ValidateOriginalRevisionPairAsync(IStackOriginalSourceRevision current, IStackOriginalSourceRevision observed,
            CancellationToken token = default) => actual.ValidateOriginalRevisionPairAsync(current, observed, token);
        public Task<StackManifest> LoadAsync(CancellationToken token = default) => actual.LoadAsync(token);
        public Task CreateAsync(StackManifest manifest, CancellationToken token = default) => throw new InvalidOperationException("Read-only fixture.");
        public Task SaveAsync(StackManifest manifest, CancellationToken token = default) => throw new InvalidOperationException("Read-only fixture.");
        public Task<IStackOriginalSourceRevision> SaveOriginalAsync(StackManifest manifest, IStackOriginalSourceRevision revision,
            CancellationToken token = default) => throw new InvalidOperationException("Read-only fixture.");
    }

    private sealed class ReadyStack : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "fixture", "Ready"));
        }
    }
}
