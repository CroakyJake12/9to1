using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.UI.Components;
using Xunit;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_stream_refresh_keeps_display_generated_surfaces_and_cleanup_on_the_same_message(bool invalidSecondDirective)
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        await using var rig = new Rig(temporary: false);
        var model = rig.Provider.Model.Model with
        {
            Name = "dulche-local:original-refresh",
            Capabilities = new HashSet<ToolCapability> { ToolCapability.Text }
        };
        var client = new OriginalPublicationClient(model, invalidSecondDirective);
        var sessions = OrdinaryStopSessions(rig, client);
        var directory = Directory.CreateTempSubdirectory("original-stream-refresh-").FullName;
        var drafts = new NativeComposerDraftStore();
        var page = CreateNativeComposerPage(rig, directory, drafts, modelClient: client, sessions: sessions);
        var window = new Window { Width = 1200, Height = 850 };
        Task? sending = null;
        var closed = false;
        var failures = new List<Exception>();
        void RetainFailure(Exception failure)
        {
            if (!failures.Any(existing => ReferenceEquals(existing, failure))) failures.Add(failure);
        }
        try
        {
            var scene = Assert.IsType<ChatHavenScene>(typeof(NewChatPage)
                .GetField("_scene", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            await page.OriginalInitialization.WaitAsync(timeout, token);
            await page.RefreshModelsAsync();
            page.SelectModel(model);
            window.Content = page;
            window.Show();
            await Task.WhenAll(scene.HeaderInitialization, scene.ComposerInitialization).WaitAsync(timeout, token);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            page.SetDraft("Show the results in the response.");
            page.RequestComposerSend();
            sending = OrdinaryStopSend(page);
            await OriginalPublicationBoundaryAsync(client.FirstPublished.Task, sending, timeout, token);
            var firstMessage = Assert.Single(page.ProjectionState.Messages, item => item.Role == MessageRole.Assistant);
            Assert.Equal(OriginalPublicationClient.FirstPayload, firstMessage.Content);
            await ChatConversationPresentationTests.PumpAsync(window);
            var row = TranscriptControls.Message(scene, firstMessage.Id);
            Assert.Equal(new[] { "First result." }, TranscriptControls.Body(row).Text.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var generated = TranscriptControls.Generated(row);
            var mounts = Assert.IsType<Dictionary<(Guid MessageId, int SurfaceIndex), ChatGenUiSurfaceMount>>(typeof(NewChatPage)
                .GetField("_generatedSurfaces", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            var firstSurface = Assert.Single(mounts).Value;
            Assert.Contains(firstSurface.Root, generated.Children);
            Assert.NotNull(firstSurface.Document);
            Assert.Contains("Visible source A", JsonSerializer.Serialize(firstSurface.Document), StringComparison.Ordinal);

            const string nextDraft = "Keep this next instruction.";
            page.SetDraft(nextDraft);
            client.ReleaseFirst.TrySetResult();
            await OriginalPublicationBoundaryAsync(client.SecondPublished.Task, sending, timeout, token);
            var secondMessage = Assert.Single(page.ProjectionState.Messages, item => item.Role == MessageRole.Assistant);
            Assert.Equal(firstMessage.Id, secondMessage.Id);
            Assert.Equal(OriginalPublicationClient.FirstPayload + client.SecondPayload, secondMessage.Content);
            await ChatConversationPresentationTests.PumpAsync(window);
            Assert.Same(row, TranscriptControls.Message(scene, firstMessage.Id));
            Assert.Equal(new[] { "First result.", "Second result." }, TranscriptControls.Body(row).Text.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Assert.Same(firstSurface, mounts[(firstMessage.Id, 0)]);
            Assert.Equal(invalidSecondDirective ? 1 : 2, mounts.Count);
            if (invalidSecondDirective)
                Assert.Contains(generated.Children.OfType<HavenText>(), item =>
                    item.Content.StartsWith("Interactive content could not be rendered:", StringComparison.Ordinal));
            else
            {
                var secondSurface = mounts[(firstMessage.Id, 1)];
                Assert.Contains(secondSurface.Root, generated.Children);
                Assert.NotNull(secondSurface.Document);
                Assert.Contains("Visible source B", JsonSerializer.Serialize(secondSurface.Document), StringComparison.Ordinal);
                Assert.NotSame(firstSurface, secondSurface);
            }
            var thinking = Assert.IsType<Dictionary<Guid, string>>(typeof(NewChatPage)
                .GetField("_thinkingContent", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            Assert.Equal("First thought. Second thought.", thinking[firstMessage.Id]);
            Assert.Equal(nextDraft, page.ComposerInput.Text);

            client.ReleaseSecond.TrySetResult();
            await OriginalPublicationBoundaryAsync(client.DisposeEntered.Task, sending, timeout, token);
            Assert.False(sending.IsCompleted);
            Assert.True(page.IsSending);
            client.ReleaseDispose.TrySetResult();
            await sending.WaitAsync(timeout, token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
            Assert.Equal(1, client.Dispatches);
            Assert.Equal(1, client.Disposals);
            Assert.False(page.IsSending);
            Assert.Equal(nextDraft, page.ComposerInput.Text);
            var stored = Assert.Single(rig.Conversations.Messages, item => item.Role == MessageRole.Assistant);
            Assert.Equal(firstMessage.Id, stored.Id);
            Assert.Equal(OriginalPublicationClient.FirstPayload + client.SecondPayload, stored.Content);
            Assert.Same(firstSurface, mounts[(stored.Id, 0)]);
            Assert.Equal(invalidSecondDirective ? 1 : 2, mounts.Count);

            // Loading the actual stored conversation uses the standalone full-transcript
            // helpers. They must keep their own parse and the same display contract.
            await page.LoadConversationAsync(page.CurrentConversation).WaitAsync(timeout, token);
            await page.JoinAdmittedOriginalWorkAsync().WaitAsync(timeout, token);
            await ChatConversationPresentationTests.PumpAsync(window);
            var reloaded = TranscriptControls.Message(scene, stored.Id);
            Assert.Equal(new[] { "First result.", "Second result." }, TranscriptControls.Body(reloaded).Text.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Assert.Equal(invalidSecondDirective ? 1 : 2, mounts.Count);
            Assert.Equal(nextDraft, page.ComposerInput.Text);

            var ownedSurfaces = mounts.Values.Append(firstSurface).Distinct().ToArray();
            page.RequestRetirement();
            await page.CloseAndDrainAsync().WaitAsync(timeout, token);
            closed = true;
            Assert.All(ownedSurfaces, surface => Assert.True(surface.OriginalClose?.IsCompletedSuccessfully));
            Assert.Equal(nextDraft, Assert.IsType<ConversationDraft>(drafts.Last).Content);
        }
        catch (Exception failure)
        {
            RetainFailure(failure);
        }
        finally
        {
            client.ReleaseAll();
            if (!closed)
                try { page.TryStopResponse(); } catch (Exception failure) { RetainFailure(failure); }
            if (sending is not null)
                try { await sending.WaitAsync(timeout); } catch (Exception failure) { RetainFailure(failure); }
            if (!closed)
            {
                try { page.RequestRetirement(); } catch (Exception failure) { RetainFailure(failure); }
                try
                {
                    await page.CloseAndDrainAsync().WaitAsync(timeout);
                    closed = true;
                }
                catch (Exception failure) { RetainFailure(failure); }
            }
            // Keep the mounted tree and its files owned if the real close did not
            // acknowledge cleanup; an assertion failure cannot turn refusal into disposal.
            if (closed)
            {
                try { window.Content = null; } catch (Exception failure) { RetainFailure(failure); }
                try { window.Close(); } catch (Exception failure) { RetainFailure(failure); }
                try { Directory.Delete(directory, true); } catch (Exception failure) { RetainFailure(failure); }
            }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Original stream test and cleanup failures.", failures);
    }

    private static async Task OriginalPublicationBoundaryAsync(Task boundary, Task sending, TimeSpan timeout, CancellationToken token)
    {
        await Task.WhenAny(boundary, sending).WaitAsync(timeout, token);
        if (sending.IsCompleted) await sending;
        Assert.True(boundary.IsCompletedSuccessfully, "The original send settled before its controlled stream boundary.");
    }

    private sealed class OriginalPublicationClient(ModelDescriptor model, bool invalidSecondDirective) : IOllamaClient
    {
        internal const string FirstPayload = "First result.\n\n```haven-ui\n{\"version\":1,\"template\":\"custom\",\"title\":\"First surface\",\"components\":[{\"id\":\"first-text\",\"type\":\"HavenText\",\"props\":{\"text\":\"Visible source A\"}}]}\n```\n";
        private const string ValidSecondPayload = "\nSecond result.\n\n```haven-ui\n{\"version\":1,\"template\":\"custom\",\"title\":\"Second surface\",\"components\":[{\"id\":\"second-text\",\"type\":\"HavenText\",\"props\":{\"text\":\"Visible source B\"}}]}\n```\n";
        private const string InvalidSecondPayload = "\nSecond result.\n\n```haven-ui\n{\"version\":2,\"template\":\"custom\",\"components\":[]}\n```\n";
        internal string SecondPayload => invalidSecondDirective ? InvalidSecondPayload : ValidSecondPayload;
        internal readonly TaskCompletionSource FirstPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource SecondPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource DisposeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseDispose = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Dispatches;
        internal int Disposals;

        public Task<bool> IsAvailableAsync(CancellationToken token) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) =>
            throw new InvalidOperationException("This fixture permits only the original response stream.");
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token) =>
            throw new InvalidOperationException("This fixture permits no tool request.");
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken token)
        {
            Assert.Null(request.ExecutionContext);
            Interlocked.Increment(ref Dispatches);
            return ReadOriginalAsync(token);
        }
        private async IAsyncEnumerable<string> ReadOriginalAsync([EnumeratorCancellation] CancellationToken token)
        {
            try
            {
                yield return FirstPayload;
                yield return "\0T:First thought.";
                // The next source MoveNext occurs only after the page has joined the
                // preceding real UI callback; no guessed delay establishes publication.
                FirstPublished.TrySetResult();
                await ReleaseFirst.Task.WaitAsync(token);
                yield return SecondPayload;
                yield return "\0T: Second thought.";
                SecondPublished.TrySetResult();
                await ReleaseSecond.Task.WaitAsync(token);
            }
            finally
            {
                DisposeEntered.TrySetResult();
                await ReleaseDispose.Task;
                Interlocked.Increment(ref Disposals);
            }
        }
        internal void ReleaseAll()
        {
            ReleaseFirst.TrySetResult();
            ReleaseSecond.TrySetResult();
            ReleaseDispose.TrySetResult();
        }
    }
}
