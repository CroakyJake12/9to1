using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.UI;
using Xunit;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Native_message_action_safety_refresh_joins_background_completion_on_the_scene_dispatcher()
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        await using var rig = new Rig(temporary: false);
        var model = rig.Provider.Model.Model with
        {
            Name = "dulche-local:safety-publication",
            Capabilities = new HashSet<ToolCapability> { ToolCapability.Text }
        };
        rig.Client.AvailableModels = [model];
        var providerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moves = 0;
        rig.Client.OrdinaryProviderBody = async (_, sourceToken) =>
        {
            if (Interlocked.Increment(ref moves) != 1) return false;
            providerEntered.TrySetResult();
            await providerRelease.Task.WaitAsync(sourceToken).ConfigureAwait(false);
            return true;
        };
        var safety = new HeldMessageActionSafety();
        var directory = Directory.CreateTempSubdirectory("native-safety-publication-").FullName;
        var drafts = new NativeComposerDraftStore();
        var page = CreateNativeComposerPage(rig, directory, drafts, safety);
        await using var scope = new OptionsChatPageScope(page)
        {
            Release = () => { providerRelease.TrySetResult(); safety.Release(); }
        };
        try
        {
            scope.Window.Show();
            await page.OriginalInitialization.WaitAsync(timeout, token);
            await page.RefreshModelsAsync().WaitAsync(timeout, token);
            page.SelectModel(model);
            await scope.PrepareComposerAsync(token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
            var sceneThread = Environment.CurrentManagedThreadId;
            Assert.True(page.Scene.Dispatcher.CheckAccess());

            page.SetDraft("Complete the original ordinary response.");
            page.RequestComposerSend();
            var sending = Assert.IsAssignableFrom<Task>(typeof(NewChatPage)
                .GetField("_originalSend", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            scope.AdditionalOriginals.Add(sending);
            await Task.WhenAny(providerEntered.Task, sending).WaitAsync(timeout, token);
            if (sending.IsCompleted) await sending;
            Assert.True(providerEntered.Task.IsCompletedSuccessfully,
                "The actual send must reach its ordinary provider before safety refresh is held.");

            const string nextDraft = "Keep the unsent next instruction.";
            page.SetDraft(nextDraft);
            safety.Arm(() => page.Scene.Dispatcher.CheckAccess());
            await Task.Run(() =>
            {
                Assert.False(page.Scene.Dispatcher.CheckAccess());
                providerRelease.TrySetResult();
            }, token).WaitAsync(timeout, token);
            await Task.WhenAny(safety.Entered.Task, sending).WaitAsync(timeout, token);
            if (sending.IsCompleted) await sending;
            Assert.True(safety.Entered.Task.IsCompletedSuccessfully,
                "FinishOriginalSend must retain its actual post-response safety read.");
            Assert.False(safety.ReadStartedOnSceneDispatcher);
            Assert.NotEqual(sceneThread, safety.ReadThread);
            Assert.NotNull(safety.HeldRead);
            Assert.False(safety.HeldRead.IsCompleted);
            Assert.False(sending.IsCompleted);

            // Observe the actual completed response row while the page still owns its
            // asynchronous cleanup. The scene's sending gate has not yet been republished.
            var response = Assert.Single(rig.Conversations.Messages, message => message.Role == MessageRole.Assistant);
            var retry = MessageActionScene(page).Messages.GetItem(response.Id.ToString("N"))
                .GetComponent<HavenButton>("MessageRetry");
            Assert.False(retry.GetValue(HavenProperties.Enabled));
            var publications = new ConcurrentQueue<(int Thread, bool SceneAccess, bool GlobalAccess, bool SendCompleted)>();
            var observed = 0;
            retry.Invalidated += (_, _) =>
            {
                if (!retry.GetValue(HavenProperties.Enabled) || Interlocked.Exchange(ref observed, 1) != 0) return;
                publications.Enqueue((Environment.CurrentManagedThreadId, page.Scene.Dispatcher.CheckAccess(),
                    Dispatcher.UIThread.CheckAccess(), sending.IsCompleted));
            };

            await Task.Run(() =>
            {
                Assert.False(page.Scene.Dispatcher.CheckAccess());
                safety.Release();
            }, token).WaitAsync(timeout, token);
            await sending.WaitAsync(timeout, token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
            scope.Window.UpdateLayout();

            Assert.True(safety.HeldRead.IsCompletedSuccessfully);
            Assert.False(safety.ReadCompletedOnSceneDispatcher);
            Assert.NotEqual(sceneThread, safety.CompletionThread);
            var publication = Assert.Single(publications);
            Assert.True(publication.SceneAccess,
                $"Row invalidation ran on thread {publication.Thread}; scene owner {sceneThread}; global dispatcher access {publication.GlobalAccess}.");
            Assert.Equal(sceneThread, publication.Thread);
            Assert.False(publication.SendCompleted);
            Assert.True(retry.GetValue(HavenProperties.Enabled));
            Assert.False(retry.State.HasFlag(HavenElementState.Disabled));
            Assert.False(page.IsSending);
            Assert.Equal(nextDraft, page.ComposerInput.Text);
            Assert.Equal(2, rig.Client.Dispatches);
            Assert.Equal(1, rig.Client.StreamDisposals);
            Assert.Equal(0, rig.ToolOwner.Preparations);

            // A UI publication cannot be detached from its original and survive this
            // acknowledged close. Keep the mounted scene alive until it actually settles.
            var close = page.CloseAndDrainAsync();
            scope.AdditionalOriginals.Add(close);
            await close.WaitAsync(timeout, token);
            Assert.Same(close, page.CloseAndDrainAsync());
            Assert.Equal(nextDraft, Assert.IsType<ConversationDraft>(drafts.Last).Content);
        }
        catch (Exception error) { scope.TestFailure = error; throw; }
        finally
        {
            await scope.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }

    private sealed class HeldMessageActionSafety : IConversationSafetyService
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Func<bool>? _onSceneDispatcher;
        private int _armed;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<ConversationSafetySnapshot>? HeldRead;
        internal int ReadThread, CompletionThread;
        internal bool ReadStartedOnSceneDispatcher, ReadCompletedOnSceneDispatcher;

        internal void Arm(Func<bool> onSceneDispatcher)
        {
            _onSceneDispatcher = onSceneDispatcher;
            Volatile.Write(ref _armed, 1);
        }

        internal void Release() => _release.TrySetResult();

        public Task<ConversationSafetySnapshot> GetSnapshotAsync(Guid id, CancellationToken token)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 0) return Task.FromResult(Active(id));
            ReadThread = Environment.CurrentManagedThreadId;
            ReadStartedOnSceneDispatcher = _onSceneDispatcher!();
            HeldRead = CompleteHeldReadAsync(id);
            Entered.TrySetResult();
            return HeldRead;
        }

        private async Task<ConversationSafetySnapshot> CompleteHeldReadAsync(Guid id)
        {
            // The real acquired source stays outstanding until explicitly released;
            // retirement must join it rather than invent an acknowledged cancellation.
            await _release.Task.ConfigureAwait(false);
            CompletionThread = Environment.CurrentManagedThreadId;
            ReadCompletedOnSceneDispatcher = _onSceneDispatcher!();
            return Active(id);
        }

        private static ConversationSafetySnapshot Active(Guid id) => new(id, 0, ConversationSafetyState.Active, null, 0);
        public Task EnsureMayActAsync(Guid id, string operation, CancellationToken token) => Task.CompletedTask;
        public Task<ConversationSafetyFlagResult> RecordConfirmedFlagAsync(Guid id, ConfirmedSafetyFlag flag, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
