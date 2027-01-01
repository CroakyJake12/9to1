using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Tests;

/// <summary>Actual Desktop page and authored CUI dispatch over a controlled canonical-backend boundary.</summary>
public sealed class ChatSpacePageAcceptanceTests
{
    [AvaloniaTheory]
    [InlineData(390, 844)]
    [InlineData(1280, 800)]
    public async Task Actual_page_dispatches_selectors_and_streaming_send_from_rendered_controls(int width, int height)
    {
        var backend = new Backend();
        var first = backend.Seed("Original chat");
        var page = new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, first);
        var window = new Window { Content = page, Width = width, Height = height };
        window.Show();
        try
        {
            await page.ActivateAsync(CancellationToken.None);
            await page.DispatchAsync("chat.set-mode", "single");
            Render(window);
            Assert.Contains(page.GetVisualDescendants().OfType<CuiMarkdownView>(), view => view.Text == "**Original answer**");
            var models = Find<ComboBox>(page, "model-choice");
            Assert.Equal(2, models.ItemCount);
            models.SelectedIndex = 1;
            await UntilAsync(() => page.Controller.State.Composer.SelectedModelName == "model-b");
            Render(window);
            Find<TextBox>(page, "composer-input").Text = "Question entered through the actual input";
            await UntilAsync(() => page.Controller.State.Composer.Draft == "Question entered through the actual input");
            Render(window);
            var send = Find<Button>(page, "send-button");
            Assert.True(send.IsEffectivelyVisible && send.IsEffectivelyEnabled);
            TranscriptControls.Press(send);
            await backend.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Render(window);
            var submitted = Assert.Single(backend.Sent);
            Assert.Equal(first, submitted.Conversation.Id);
            Assert.Equal("model-b", submitted.Model.Name);
            Assert.Equal("Question entered through the actual input", submitted.Prompt);
            Assert.Contains(page.GetVisualDescendants().OfType<CuiMarkdownView>(), view => view.Text == "**Streamed response**");
            var input = Find<TextBox>(page, "composer-input");
            var point = input.TranslatePoint(default, page)!.Value;
            Assert.InRange(point.Y + input.Bounds.Height, 1, height);
            backend.ReleaseSend.TrySetResult();
            await UntilAsync(() => !page.Controller.State.Composer.IsSending);
            Render(window);
            Assert.Empty(page.Controller.State.Composer.Draft);
        }
        finally
        {
            backend.ReleaseSend.TrySetResult();
            await page.CloseAndDrainAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Reactivating_same_page_retains_selected_chat_and_its_original_draft()
    {
        var backend = new Backend(); var first = backend.Seed("First"); var second = backend.Seed("Second");
        var page = new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, first);
        var window = new Window { Content = page, Width = 1000, Height = 800 }; window.Show();
        try
        {
            await page.ActivateAsync(CancellationToken.None);
            await page.DispatchAsync("chat.open", second);
            await UntilAsync(() => page.IsActionAvailable("chat.update-draft") == true);
            await page.DispatchAsync("chat.update-draft", "Draft in the second chat");
            page.Deactivate();
            await page.ActivateAsync(CancellationToken.None);
            Render(window);
            Assert.Equal(second, page.Controller.State.Conversation?.Id);
            Assert.Equal("Draft in the second chat", Find<TextBox>(page, "composer-input").Text);
        }
        finally { await page.CloseAndDrainAsync(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Actual_page_close_joins_held_send_before_detaching_its_scene()
    {
        var backend = new Backend(); var first = backend.Seed("First");
        var page = new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, first);
        var window = new Window { Content = page, Width = 1000, Height = 800 }; window.Show();
        try
        {
            await page.ActivateAsync(CancellationToken.None);
            await page.DispatchAsync("chat.set-mode", "single");
            await page.DispatchAsync("chat.update-draft", "Held original send");
            await UntilAsync(() => page.IsActionAvailable("chat.send") == true);
            var send = page.DispatchAsync("chat.send", null).AsTask();
            await backend.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var close = page.CloseAndDrainAsync();
            Assert.Same(close, page.CloseAndDrainAsync());
            Assert.False(close.IsCompleted);
            Assert.NotNull(page.Content);
            backend.ReleaseSend.TrySetResult();
            await Record.ExceptionAsync(() => send);
            await Record.ExceptionAsync(() => close);
            Assert.True(backend.SendCompleted);
            Assert.Null(page.Content);
            Assert.NotNull(await Record.ExceptionAsync(() => page.ActivateAsync(CancellationToken.None)));
        }
        finally { backend.ReleaseSend.TrySetResult(); await Record.ExceptionAsync(page.CloseAndDrainAsync); window.Close(); }
    }


    [AvaloniaFact]
    public async Task Send_to_team_builds_roster_from_canonical_catalogue_and_reaches_controller()
    {
        var backend = new Backend();
        var first = backend.Seed("Team chat");
        var (bridge, source) = RosterBridgeFixture.Create(new AssistantCatalogueObservation(
        [
            RosterBridgeFixture.Definition("video-def", "Video", "VIDEO-MARKER"),
            RosterBridgeFixture.Definition("coder-def", "Coder", "CODER-MARKER"),
        ], []));
        backend.SavedTeam = AssistantTeam.Create("Saved team", ["ns-1:coder-def", "ns-1:video-def"], first);
        var page = new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, first,
            catalogueReader: bridge.ListAsync);
        var window = new Window { Content = page, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await page.ActivateAsync(CancellationToken.None);
            Render(window);
            Find<TextBox>(page, "composer-input").Text = "team task";
            await UntilAsync(() => page.Controller.State.Composer.Draft == "team task");
            Render(window);
            var send = Find<Button>(page, "send-button");
            Assert.True(send.IsEffectivelyVisible && send.IsEffectivelyEnabled);
            TranscriptControls.Press(send);
            await UntilAsync(() => backend.CollaborativeSent.Count == 1 && !page.Controller.State.Composer.IsSending);
            Render(window);

            Assert.True(source.ListCalls >= 1, "roster was not resolved from the canonical catalogue bridge");
            var sent = Assert.Single(backend.CollaborativeSent);
            Assert.Equal("team task", sent.Request.Prompt);
            Assert.Equal("model-a", sent.Request.Model.Name);
            Assert.Equal(backend.SavedTeam, sent.Request.Coordination?.Roster);
            Assert.Equal(sent.Request.BranchId, sent.Request.Coordination?.BranchId);
            Assert.Equal(["ns-1:coder-def", "ns-1:video-def"],
                sent.Collaboration.Participants.Select(p => p.ParticipantId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
            Assert.Equal(["ns-1:coder-def"], sent.Outcome.RespondedParticipantIds);
            Assert.Equal(string.Empty, page.Controller.State.Composer.Draft);
            Assert.Contains(page.GetVisualDescendants().OfType<CuiMarkdownView>(), view => view.Text == "coder-work-done");
        }
        finally { await page.CloseAndDrainAsync(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("roster-add-model")]
    [InlineData("roster-bulk-add")]
    public async Task Member_editor_blocks_mode_changes_without_poisoning_the_next_hosted_close(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var backend = new Backend { UseLocalModel = true };
        var conversation = backend.Seed("Scoped members");
        backend.SavedTeam = AssistantTeam.Create("Original members", ["ns-1:a", "ns-1:b"], conversation);
        var (bridge, _) = RosterBridgeFixture.Create(new AssistantCatalogueObservation(
            [RosterBridgeFixture.Definition("a", "First", "Review"),
             RosterBridgeFixture.Definition("b", "Second", "Check")], []));
        var page = new ChatSpacePage(backend, ChatSpacePage.ImmediateReadinessInstance, conversation,
            catalogueReader: bridge.ListAsync);
        var navigation = page.BindHostedNavigation();
        var window = new Window { Content = page, Width = 1160, Height = 810 };
        window.Show();
        try
        {
            await page.ActivateAsync(token);
            Render(window);
            Assert.True(page.TryGetValue("Roster.IsOpen", out var open));
            if (open is not true) await page.DispatchAsync("chat.toggle-roster", null, token);
            Render(window);
            var add = Find<Button>(page, action);
            Assert.True(add.IsEffectivelyEnabled && add.IsEffectivelyVisible);
            TranscriptControls.Press(add);
            await UntilAsync(() => page.IsActionAvailable("chat.cancel-model") == true);
            Render(window);
            foreach (var id in new[] { "mode-single", "mode-team", "mode-swarm", "toggle-roster" })
                Assert.False(Find<Button>(page, id).IsEffectivelyEnabled);

            // Also cover a mode action already queued before the editor opened.
            await page.DispatchAsync("chat.set-mode", "single", token);
            Assert.True(page.TryGetValue("Mode.IsTeam", out var team) && team is true);
            Assert.True(page.IsActionAvailable("chat.cancel-model"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => navigation.PrepareDepartureAsync(token));
            TranscriptControls.Press(Find<Button>(page, "roster-cancel-model"));
            await UntilAsync(() => page.IsActionAvailable("chat.set-mode") == true);
            Render(window);
            Assert.True(Find<Button>(page, "mode-single").IsEffectivelyEnabled);
            Assert.Null(page.OriginalHost.LastActionFailure);
            await navigation.PrepareDepartureAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(conversation, page.Controller.State.Conversation?.Id);
            Assert.Empty(backend.Sent);
            Assert.Empty(backend.CollaborativeSent);
        }
        finally { await page.CloseAndDrainAsync(); window.Close(); }
    }

    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);
    private static void Render(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); using var frame = window.CaptureRenderedFrame(); }
    }
    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) { timeout.Token.ThrowIfCancellationRequested(); Dispatcher.UIThread.RunJobs(); await Task.Delay(1, timeout.Token); }
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Backend : IChatSpaceBackend, IChatCoordinationStore
    {
        internal AssistantTeam? SavedTeam;
        public Task<ChatCoordinationSnapshot> ReadCoordinationAsync(Conversation conversation, Guid branchId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(SavedTeam?.ConversationId, conversation.Id);
            Assert.NotEqual(Guid.Empty, branchId);
            return Task.FromResult(new ChatCoordinationSnapshot(conversation, branchId, SavedTeam, false));
        }
        public Task<ChatCoordinationSnapshot> SaveCoordinationAsync(ChatCoordinationSnapshot expected, AssistantTeam? roster,
            CancellationToken token) => throw new InvalidOperationException("A send must not replace the saved roster.");

        internal readonly Dictionary<Guid, ChatSpaceConversationData> Data = [];
        internal readonly List<ChatSpaceTurnRequest> Sent = [];
        internal readonly List<(ChatSpaceCollaborativeTurnRequest Request, CollaborativeConversation Collaboration, CollaborativeTurnOutcome Outcome)> CollaborativeSent = [];
        internal readonly TaskCompletionSource SendEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool SendCompleted;
        internal Guid Seed(string title)
        {
            var now = DateTimeOffset.UtcNow; var id = Guid.NewGuid(); var branch = Guid.NewGuid();
            var conversation = new Conversation(id, HavenMode.Chat, ConversationKind.Chat, title, null, null, false, false, now, now, SpaceId: SpaceRegistry.ChatSpaceId);
            var input = new ChatMessage(Guid.NewGuid(), id, MessageRole.User, "Original question", null, null, null, now);
            var answer = new ChatMessage(Guid.NewGuid(), id, MessageRole.Assistant, "**Original answer**", "Haven", "model-a", null, now);
            Data[id] = new(conversation, [input, answer], [], [new(branch, id, null, null, "Main", ConversationBranchReason.Root, true, now, now)], null);
            return id;
        }
        public Task<IReadOnlyList<Conversation>> GetRecentChatsAsync(int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<Conversation>>(Data.Values.Select(value => value.Conversation).ToArray());
        internal bool UseLocalModel { get; init; }
        public Task<ChatSpaceModelInventory> GetModelInventoryAsync(CancellationToken token)
        {
            if (!UseLocalModel)
                return Task.FromResult(new ChatSpaceModelInventory([Model("model-a"), Model("model-b")], "model-a"));
            var local = new ProviderModelDescriptor("local-fixture", true, Model("model-a")).ToRequestDescriptor();
            return Task.FromResult(new ChatSpaceModelInventory([local], local.Name));
        }
        private static ModelDescriptor Model(string name) => new(name, 1, "controlled", "controlled", "controlled", new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UtcNow);
        public Task<Conversation> CreateChatAsync(CancellationToken token) => Task.FromResult(Data[Seed("New chat")].Conversation);
        public Task<ChatSpaceConversationData> GetConversationAsync(Guid id, CancellationToken token) => Task.FromResult(Data[id]);
        public Task SaveDraftAsync(Guid id, Guid? branch, string content, IReadOnlyList<Guid> attachments, CancellationToken token)
        { Data[id] = Data[id] with { Draft = new(id, branch, content, "[]", DateTimeOffset.UtcNow) }; return Task.CompletedTask; }
        public async Task SendAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken token)
        {
            Sent.Add(request);
            var now = DateTimeOffset.UtcNow;
            var user = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.User, request.Prompt, null, null, null, now);
            var assistant = new ChatMessage(Guid.NewGuid(), request.Conversation.Id, MessageRole.Assistant, "**Streamed response**", "Haven", request.Model.Name, null, now);
            progress?.Report(ChatStreamEvent.User(user));
            if (request.InputAccepted is { } accepted) await accepted(user, token);
            progress?.Report(ChatStreamEvent.AssistantStarted(assistant.Id, request.Model.Name, "Haven"));
            progress?.Report(ChatStreamEvent.AssistantDelta(assistant.Id, assistant.Content));
            SendEntered.TrySetResult();
            await ReleaseSend.Task; // Deliberately held original source, independent of presentation cancellation.
            Data[user.ConversationId] = Data[user.ConversationId] with { Messages = [.. Data[user.ConversationId].Messages, user, assistant] };
            SendCompleted = true;
        }
        public async Task<CollaborativeTurnOutcome> SendCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
            CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
        {
            var outcome = await collaboration.RunTurnAsync(request.Prompt, (run, _) => Task.FromResult<CollaborativeReply?>(
                run.ParticipantId.EndsWith("coder-def", StringComparison.Ordinal) ? new CollaborativeReply("coder-work-done") : null),
                directedParticipantIds: request.DirectedParticipantIds, directedToAllAgents: request.DirectedToAllAgents,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            CollaborativeSent.Add((request, collaboration, outcome));
            foreach (var message in outcome.NewMessages)
            {
                var author = collaboration.Participants.FirstOrDefault(p => p.ParticipantId == message.AuthorParticipantId);
                var isUser = message.AuthorParticipantId == CollaborativeConversation.UserAuthorId;
                Data[request.Conversation.Id] = Data[request.Conversation.Id] with { Messages = [.. Data[request.Conversation.Id].Messages,
                    new ChatMessage(Guid.NewGuid(), request.Conversation.Id, isUser ? MessageRole.User : MessageRole.Assistant,
                        message.Content, isUser ? null : author?.DisplayName ?? message.AuthorParticipantId, request.Model.Name, "{}", DateTimeOffset.UtcNow)] };
            }
            return outcome;
        }
        public Task<ConversationSafetySnapshot> GetSafetySnapshotAsync(Guid id, CancellationToken token) => Task.FromResult(new ConversationSafetySnapshot(id, 0, ConversationSafetyState.Active, null, 0));
        public Task<MessageAttachment> ImportAttachmentAsync(Guid id, Guid? branch, string path, CancellationToken token) => throw new NotSupportedException();
        public Task RemoveAttachmentAsync(Guid id, Guid? branch, Guid attachment, CancellationToken token) => throw new NotSupportedException();
        public Task<ConversationBranch> CreateBranchAsync(Guid id, Guid message, string? name, CancellationToken token) => throw new NotSupportedException();
        public Task SwitchBranchAsync(Guid id, Guid branch, CancellationToken token) => throw new NotSupportedException();
        public Task RegenerateAsync(Guid id, Guid message, ModelDescriptor model, CancellationToken token) => throw new NotSupportedException();
        public Task<string> GetMessageContentAsync(Guid id, Guid message, CancellationToken token) => Task.FromResult(Data[id].Messages.Single(item => item.Id == message).Content);
        public Task DeleteMessageAsync(Guid id, Guid message, CancellationToken token) => throw new NotSupportedException();
        public Task ForgetMessageAsync(Guid id, Guid message, CancellationToken token) => throw new NotSupportedException();
        public Task EditUserMessageAsync(Guid id, Guid message, string content, MessageEditMode mode, CancellationToken token) => throw new NotSupportedException();
        public Task<DualModelRun> RunDualAsync(string prompt, ModelDescriptor first, string second, DuoMode mode, CancellationToken token) => throw new NotSupportedException();
    }
}
