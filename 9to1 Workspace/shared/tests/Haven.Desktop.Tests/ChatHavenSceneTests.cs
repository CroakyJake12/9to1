using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Core;
using Transcript = Haven.Desktop.Tests.TranscriptControls;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Chat;
using Haven.UI;
using Haven.UI.Components;
using NativeButton = Avalonia.Controls.Button;

namespace Haven.Desktop.Tests;

public sealed class ChatHavenSceneTests
{
    [AvaloniaFact]
    public Task Chat_scene_uses_canonical_CUI_composer_and_dynamic_message_host() =>
        InComposerSceneAsync(async (scene, host, window) =>
        {
            Assert.Same(scene.Input, scene.ComposerView.Input);
            Assert.Contains(host.Children, child => ReferenceEquals(child, scene.ComposerView));
            Assert.True(scene.ComposerView.IsAttachedToVisualTree());
            var input = ComposerControl<TextBox>(scene, "composer-input");
            Assert.True(input.AcceptsReturn);
            Assert.Equal("Ask anything", input.PlaceholderText);
            Assert.Equal("Message", AutomationProperties.GetName(input));
            Assert.Equal("Add files or actions", AutomationProperties.GetName(ComposerControl<NativeButton>(scene, "add-button")));
            scene.Input.Text = "A real unsent draft";
            await PumpComposerAsync(window);
            Assert.Equal("Send, 1 of 1", AutomationProperties.GetName(ComposerControl<NativeButton>(scene, "send-button")));
            Assert.Equal("Conversation messages", AutomationProperties.GetName(Transcript.Root(scene)));
            Assert.True(Transcript.Root(scene).IsAttachedToVisualTree());
        });

    [AvaloniaFact]
    public Task Sending_state_offers_stop_without_an_empty_queue_and_restores_send() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var sends = 0;
            var stops = 0;
            scene.SendRequested += (_, _) => sends++;
            scene.StopRequested += (_, _) => stops++;
            scene.SetSending(true, modelAvailable: true);
            await PumpComposerAsync(window);

            Assert.True(ComposerControl<TextBox>(scene, "composer-input").IsEffectivelyEnabled);
            // Without a pending follow-up the only available live action is Stop.
            Assert.False(scene.ComposerSource.CanQueue);
            Assert.Equal(0, sends);
            Assert.Equal(0, stops);
            var stop = ComposerControl<NativeButton>(scene, "send-button");
            Assert.True(stop.IsEffectivelyEnabled);
            Assert.True(scene.ComposerSource.CanStop);
            Assert.Equal("Stop current response, 1 of 1", AutomationProperties.GetName(stop));
            stop.RaiseEvent(new RoutedEventArgs(NativeButton.ClickEvent));
            await scene.ComposerView.CaptureOriginalActionSettlement();
            Assert.Equal(0, sends);
            Assert.Equal(1, stops);

            scene.SetSending(false, modelAvailable: true);
            scene.Input.Text = "Send this new message";
            await PumpComposerAsync(window);
            Assert.True(ComposerControl<TextBox>(scene, "composer-input").IsEffectivelyEnabled);
            var send = ComposerControl<NativeButton>(scene, "send-button");
            Assert.True(send.IsEffectivelyEnabled);
            Assert.True(scene.ComposerSource.CanSend);
            Assert.Equal("Send, 1 of 1", AutomationProperties.GetName(send));
            send.RaiseEvent(new RoutedEventArgs(NativeButton.ClickEvent));
            await scene.ComposerView.CaptureOriginalActionSettlement();
            Assert.Equal(1, sends);
            Assert.Equal(1, stops);
        });

    [AvaloniaFact]
    public Task Follow_ups_reflect_the_owning_chat_and_clear_only_after_its_dispatch() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            scene.SetSending(true, modelAvailable: true);
            scene.Input.Text = "Queued follow-up";
            Assert.False(scene.ComposerSource.CanQueue);
            await scene.ComposerSource.Queue();
            Assert.False(scene.HasQueuedComposerMessages);
            Assert.Equal("Queued follow-up", scene.Input.Text);
            var queue = new QueueOwner(scene);
            scene.ComposerSource.OrdinaryQueue = queue;
            await scene.ComposerSource.Queue();
            await PumpComposerAsync(window);
            Assert.Equal("Queued follow-up", Assert.Single(scene.QueuedComposerMessages));
            Assert.Contains("Queued for this chat (1)", Transcript.Text(scene.ComposerView));
            var sent = new List<string>();
            scene.SendRequested += (_, _) => sent.Add(scene.Input.Text);
            scene.SetSending(false, modelAvailable: true);
            Assert.Empty(sent);
            await queue.DispatchAsync();
            await PumpComposerAsync(window);
            Assert.Equal(new[] { "Queued follow-up" }, sent);
            Assert.False(scene.HasQueuedComposerMessages);
            Assert.DoesNotContain("Queued for this chat (1)", Transcript.Text(scene.ComposerView));
        });

    private sealed class QueueOwner(ChatHavenScene scene) : IChatQueueActions
    {
        public bool Busy => false;
        public bool Invalid => false;
        public bool CanRecover => false;
        public bool WillContinue => true;
        public bool CanQueue => !string.IsNullOrWhiteSpace(scene.Input.Text);
        public IReadOnlyList<Haven.Application.ChatQueuedText> Entries { get; private set; } = [];
        public ValueTask Queue()
        {
            Entries = [new(Guid.NewGuid(), scene.Input.Text)];
            scene.Input.Text = "";
            scene.ComposerView.RefreshSurface();
            return ValueTask.CompletedTask;
        }
        public async Task DispatchAsync()
        {
            scene.Input.Text = Assert.Single(Entries).Text;
            await scene.RaiseSendRequestedAsync();
            Entries = [];
            scene.ComposerView.RefreshSurface();
        }
        public ValueTask Change(string command, Haven.Application.ChatQueuedText entry) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    public Task Tool_activity_rows_share_message_runtime_and_restore_in_order() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var activity = new ToolActivity(Guid.NewGuid(), "Browser search", "Found 3 sources", true,
                TimeSpan.FromMilliseconds(850), DateTimeOffset.UtcNow, 3, 1);
            var assistant = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Answer", "Haven", false, default, [activity]);
            var user = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Thanks", "", false, default);
            scene.SyncMessages([assistant, user]);
            await PumpComposerAsync(window);
            Assert.Equal(new[] { assistant.Id, user.Id }, Transcript.Rows(scene).Select(Transcript.MessageId));
            var row = Transcript.Message(scene, assistant.Id);
            Transcript.Press(Transcript.History(row));
            await PumpComposerAsync(window);
            var text = Transcript.Text(Transcript.Tool(row, activity.Title));
            Assert.Contains("Completed", text);
            Assert.Contains("Found 3 sources", text);
            Assert.Contains(text, t => t.Contains("850 ms") && t.Contains("+3 -1"));
            scene.SyncMessages([assistant with { ToolActivities = [] }, user]);
            await PumpComposerAsync(window);
            Assert.Equal(2, Transcript.Rows(scene).Length);
            Assert.Empty(Transcript.Tools(Transcript.Message(scene, assistant.Id)));
        });

    [AvaloniaFact]
    public Task Streaming_assistant_update_preserves_dynamic_item_and_markdown_identity() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var user = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Hello", "", false, default);
            var assistant = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Hi", "Haven", true, new(null, null, "Thinking"));
            scene.SyncMessages([user, assistant]);
            await PumpComposerAsync(window);
            Assert.Equal(2, Transcript.Rows(scene).Length);
            var row = Transcript.Message(scene, assistant.Id);
            var markdown = Transcript.Body(row);
            Assert.Equal("Hi", markdown.Text);
            scene.UpdateMessage(assistant with { Content = "Hi again" });
            await PumpComposerAsync(window);
            Assert.Same(row, Transcript.Message(scene, assistant.Id));
            Assert.Same(markdown, Transcript.Body(row));
            Assert.Equal("Hi again", markdown.Text);
        });

    [AvaloniaFact]
    public Task Generated_content_mount_survives_streaming_message_updates_without_reparenting() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var assistant = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Preparing", "Haven", true, default);
            scene.SyncMessages([assistant]);
            var generated = new Container { Name = "GeneratedTestSurface" };
            generated.Add(new Text { Content = "Interactive result" });
            scene.SetGeneratedContent(assistant.Id, [generated]);
            await PumpComposerAsync(window);
            var host = Transcript.Generated(Transcript.Message(scene, assistant.Id));
            Assert.Same(generated, Assert.Single(host.Children));
            scene.UpdateMessage(assistant with { Content = "Done", IsStreaming = false });
            await PumpComposerAsync(window);
            Assert.Same(host, Transcript.Generated(Transcript.Message(scene, assistant.Id)));
            Assert.Same(generated, Assert.Single(host.Children));
        });

    [AvaloniaFact]
    public Task Composer_add_can_be_disabled_without_disabling_input_or_send() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            scene.Input.Text = "Keep this draft";
            scene.SetAddEnabled(false);
            await PumpComposerAsync(window);
            Assert.False(scene.ComposerSource.HasAdd);
            Assert.False(scene.ComposerView.GetVisualDescendants().OfType<NativeButton>()
                .SingleOrDefault(button => AutomationProperties.GetAutomationId(button) == "add-button")?.IsVisible ?? false);
            Assert.True(ComposerControl<TextBox>(scene, "composer-input").IsEffectivelyEnabled);
            Assert.True(ComposerControl<NativeButton>(scene, "send-button").IsEffectivelyEnabled);
            Assert.True(scene.ComposerSource.CanSend);

            scene.SetAddEnabled(true);
            await PumpComposerAsync(window);
            Assert.True(scene.ComposerSource.HasAdd);
            Assert.True(ComposerControl<NativeButton>(scene, "add-button").IsVisible);
            Assert.Equal("Keep this draft", scene.Input.Text);
        });

    [AvaloniaFact]
    public Task Chat_scene_uses_the_shared_attachment_picker_and_retains_the_input() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            Assert.False(scene.ComposerSource.IsAttachOpen);
            scene.ShowAddMenu();
            await PumpComposerAsync(window);
            Assert.True(scene.ComposerSource.IsAttachOpen);
            Assert.Contains(ChatAddMenuAtlasTests.Results(scene), button => ChatAddMenuAtlasTests.Title(button) == "Choose files");
            Assert.True(scene.Input.IsFocused);
            Assert.Empty(scene.AddMenuPopupHost!.GetVisualDescendants().OfType<TextBox>());
            scene.HideAddMenu();
            Assert.False(scene.ComposerSource.IsAttachOpen);
            Assert.False(scene.AddMenuPopup!.IsOpen);
        });

    [AvaloniaFact]
    public Task Chat_composer_stays_inside_viewport_and_plus_button_opens_shared_add_menu() =>
        InComposerSceneAsync(async (scene, host, window) =>
        {
            var add = ComposerControl<NativeButton>(scene, "add-button");
            var bounds = Transcript.Bounds(add, window);
            Assert.True(bounds.X >= 0 && bounds.Right <= host.Bounds.Width && bounds.Bottom <= host.Bounds.Height);
            Assert.False(scene.ComposerSource.IsAttachOpen);
            Transcript.Press(add);
            await PumpComposerAsync(window);
            Assert.True(scene.ComposerSource.IsAttachOpen);
            Assert.True(scene.AddMenuPopup!.IsOpen);
            Assert.Same(add, scene.AddMenuPopup.PlacementTarget);
            Assert.Same(scene.AddMenuPopupHost, scene.AddMenuPopup.Child);
            Assert.True(scene.AddMenuPopupHost!.IsAttachedToVisualTree());
        });

    [AvaloniaFact]
    public Task Message_rows_expose_ordered_semantic_icon_actions_without_changing_the_draft() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var user = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Question", "", false, default);
            var assistant = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Selected answer", "Haven", false, default);
            scene.Input.Text = "Unsent follow-up";
            scene.SetSending(false, modelAvailable: true);
            scene.SyncMessages([user, assistant]);
            await PumpComposerAsync(window);
            NativeButton[] Actions(Guid id) => Transcript.One(Transcript.Message(scene, id), "chat-message-actions")
                .GetVisualDescendants().OfType<NativeButton>().Where(button => button.IsEffectivelyVisible).ToArray();
            var actions = Actions(assistant.Id);
            Assert.Equal(new[] { "Copy message", "Retry response", "Branch from this message", "View sources" },
                actions.Select(AutomationProperties.GetName));
            Assert.Equal(new[] { "Copy message", "Edit message", "Branch from this message", "View sources", "Review message deletion" },
                Actions(user.Id).Select(AutomationProperties.GetName));
            Assert.All(actions, button =>
            {
                Assert.True(button.Bounds.Height >= 30);
                Assert.NotNull(Assert.Single(button.GetVisualDescendants().OfType<Avalonia.Controls.Image>()).Source);
            });
            var requested = new List<ChatMessageActionRequest>();
            scene.MessageActionRequested += (_, request) => requested.Add(request);
            Transcript.Press(actions[0]);
            Transcript.Press(actions[1]);
            await PumpComposerAsync(window);
            Assert.Equal(new[] { ChatMessageAction.Copy, ChatMessageAction.Regenerate }, requested.Select(request => request.Action));
            Assert.All(requested, request => Assert.Equal(assistant.Id, request.MessageId));
            Assert.Equal("Unsent follow-up", scene.Input.Text);
        });

    [AvaloniaFact]
    public Task User_message_actions_are_keyboard_reachable_and_stay_visible_on_compact_layout() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var user = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Inspect this message", "", false, default);
            scene.SyncMessages([user]);
            await PumpComposerAsync(window);
            var copy = Transcript.Action(Transcript.Message(scene, user.Id), "copy");
            Assert.True(copy.IsEffectivelyVisible);
            Assert.True(copy.Focus());
            await PumpComposerAsync(window);
            Assert.True(copy.IsFocused);
            window.Width = 440;
            await PumpComposerAsync(window);
            Assert.True(copy.IsEffectivelyVisible);
            Assert.InRange(copy.Bounds.Height, 43.5, 44.5);
            Assert.True(Transcript.Bounds(copy, window).Right <= window.ClientSize.Width);
        });

    [AvaloniaFact]
    public Task Message_actions_recheck_streaming_safety_and_removed_message_state_at_invocation() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var message = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Streaming answer", "Haven", true, default);
            scene.SetSending(false, modelAvailable: true);
            scene.SyncMessages([message]);
            await PumpComposerAsync(window);
            var item = Transcript.Message(scene, message.Id);
            var retry = Transcript.Action(item, "retry");
            Assert.False(retry.IsEffectivelyEnabled);
            var requested = new List<ChatMessageActionRequest>();
            scene.MessageActionRequested += (_, request) => requested.Add(request);
            scene.UpdateMessage(message with { IsStreaming = false });
            await PumpComposerAsync(window);
            Assert.True(Transcript.Action(Transcript.Message(scene, message.Id), "retry").IsEffectivelyEnabled);
            scene.SetSafetyLocked(true);
            await PumpComposerAsync(window);
            Assert.False(Transcript.Action(Transcript.Message(scene, message.Id), "retry").IsEffectivelyEnabled);
            Transcript.Press(retry);
            Assert.Empty(requested);
            scene.SetSafetyLocked(false);
            await PumpComposerAsync(window);
            var current = Transcript.Message(scene, message.Id);
            Assert.Empty(Transcript.All(current, "chat-action-read"));
            var retainedCopy = Transcript.Action(current, "copy");
            scene.SyncMessages([]);
            await PumpComposerAsync(window);
            Transcript.Press(retainedCopy);
            Assert.Empty(requested);
            scene.SyncMessages([message with { IsStreaming = false }]);
            await PumpComposerAsync(window);
            Transcript.Press(retainedCopy);
            Assert.Empty(requested);
        });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Detached_action_cannot_act_on_a_replacement_row_with_the_same_message_id(bool assistant) =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var message = new ChatSceneMessage(Guid.NewGuid(), assistant ? MessageRole.Assistant : MessageRole.User,
                "Original message", "", false, default);
            scene.SetSending(false, true);
            var requested = new List<ChatMessageActionRequest>();
            scene.MessageActionRequested += (_, request) => requested.Add(request);
            scene.SyncMessages([message]);
            await PumpComposerAsync(window);
            var stale = Transcript.Action(Transcript.Message(scene, message.Id), "branch");
            scene.SyncMessages([]);
            await PumpComposerAsync(window);
            scene.SyncMessages([message with { Content = "Replacement message" }]);
            await PumpComposerAsync(window);
            var current = Transcript.Action(Transcript.Message(scene, message.Id), "branch");
            Assert.NotSame(stale, current);
            Transcript.Press(stale);
            await PumpComposerAsync(window);
            Assert.Empty(requested);
            Transcript.Press(current);
            await PumpComposerAsync(window);
            Assert.Equal(new ChatMessageActionRequest(message.Id, ChatMessageAction.Branch), Assert.Single(requested));
        });

    [AvaloniaFact]
    public Task Message_actions_are_bounded_above_the_composer_on_compact_layout() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            window.Width = 400;
            window.Height = 640;
            var message = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Answer with actions", "Haven", false, default);
            scene.SetSending(false, true);
            scene.SyncMessages([message]);
            await PumpComposerAsync(window);
            scene.ScrollToEnd();
            await PumpComposerAsync(window);
            var actions = Transcript.One(Transcript.Message(scene, message.Id), "chat-message-actions");
            var bounds = Transcript.Bounds(actions, window);
            Assert.True(bounds.Left >= -1 && bounds.Right <= window.ClientSize.Width + 1);
            Assert.True(bounds.Top >= 0 && bounds.Bottom <= Transcript.Bounds(scene.ComposerView, window).Top + 1);
            Assert.All(actions.GetVisualDescendants().OfType<NativeButton>(), button => Assert.True(button.Bounds.Height >= 44));
        });

    [AvaloniaFact]
    public Task Choice_prompt_uses_bounded_raised_card_over_overlay_scrim() =>
        InComposerSceneAsync((scene, _, window) =>
        {
            scene.ShowChoicePrompt("Resolve Problems", "Choose what is going wrong.",
            [
                ("Hallucinating", () => { }),
                ("Looping", () => { }),
                ("Something Else", () => { })
            ]);
            window.UpdateLayout();
            var overlay = Transcript.Modal(window);
            var card = overlay.DescendantsAndSelf().OfType<Container>().Single(element => element.Name == "ChatModalCard");
            Assert.Equal("Transparent", overlay.GetValue(HavenProperties.Background));
            var layer = Assert.IsType<Grid>(Transcript.ModalHost(window).GetVisualParent());
            var scrim = Assert.Single(layer.Children.OfType<Border>());
            Assert.InRange(scrim.Opacity, .5, .9);
            Assert.NotNull(scrim.Background);
            Assert.Equal("SurfaceRaised", card.GetValue(HavenProperties.Background));
            Assert.InRange(card.Bounds.Width, 300, 420.5);
            Assert.True(card.Bounds.Height > 0 && card.Bounds.Height <= overlay.Bounds.Height * .84 + .5,
                $"Review card {card.Bounds} must fit its overlay {overlay.Bounds}.");
            Assert.Equal(1d, card.GetValue(HavenProperties.BorderWidth).Value, 3);
            Assert.Equal("Card", card.GetValue(HavenProperties.Shadow));
            Assert.Equal("Cancel", Assert.IsType<Haven.UI.Components.Button>(card.Children.Last()).Content);
        });

    [AvaloniaFact]
    public Task Manage_responses_projects_the_current_chat_settings_without_changing_permissions() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            scene.SetResponseState("Research Agent", ChatActionMode.AllowAllActions, GenerativeUiResponseMode.AlwaysVisual);
            scene.ShowAddMenu();
            await PumpComposerAsync(window);
            Assert.True(scene.ComposerSource.IsAttachOpen);
            Assert.Contains(ChatAddMenuAtlasTests.Results(scene), b => ChatAddMenuAtlasTests.Title(b) == "Permissions");
            Assert.Equal(ChatActionMode.AllowAllActions, scene.ComposerSource.ActionMode);
            Assert.Equal(GenerativeUiResponseMode.AlwaysVisual, scene.ComposerSource.ResponseMode);
            scene.SetResponseState("Review Agent", ChatActionMode.AllowBasicActions, GenerativeUiResponseMode.Auto);
            await PumpComposerAsync(window);
            Assert.Equal(ChatActionMode.AllowBasicActions, scene.ComposerSource.ActionMode);
            Assert.Equal(GenerativeUiResponseMode.Auto, scene.ComposerSource.ResponseMode);
            Assert.True(scene.AddMenuPopup!.IsOpen);
        });

    [AvaloniaFact]
    public Task Message_secondary_choices_do_not_change_message_height() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var message = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Hello", "", false, default);
            scene.SyncMessages([message]);
            await PumpComposerAsync(window);
            var row = Transcript.Message(scene, message.Id);
            var before = row.Bounds.Height;
            Assert.True(before > 0);
            scene.ShowMessageChoiceMenu(message.Id, "Message", [("Use this reply", () => { })]);
            await PumpComposerAsync(window);
            var pick = PopupChoice(window, "Use this reply");
            Assert.False(row.IsVisualAncestorOf(pick));
            Assert.Equal(before, row.Bounds.Height);
            Transcript.Press(pick);
            await PumpComposerAsync(window);
            Assert.False(pick.IsAttachedToVisualTree());
        });

    private static NativeButton PopupChoice(Window window, string label) =>
        Assert.Single(window.GetVisualDescendants().OfType<NativeButton>(), b => Equals(b.Content, label));

    [AvaloniaFact]
    public Task Resolve_problems_uses_detached_shared_popup_and_dismisses_after_selection() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var selected = string.Empty;
            scene.ShowResolveProblemsMenu("Resolve Problems", "Choose a recovery.",
                [("Try a different answer", () => selected = "different"), ("Looping", () => selected = "looping")]);
            await PumpComposerAsync(window);
            var looping = PopupChoice(window, "Looping");
            Assert.DoesNotContain(scene.Root.Children, child => child.Name == "ChatModalOverlay");
            Assert.Contains("Resolve Problems", Transcript.Text(window));
            Transcript.Press(looping);
            await PumpComposerAsync(window);
            Assert.Equal("looping", selected);
            Assert.False(looping.IsAttachedToVisualTree());
        });

    [AvaloniaFact]
    public Task Message_secondary_choices_use_detached_popup_anchored_to_the_transcript() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var messageId = Guid.NewGuid();
            var selected = false;
            scene.SyncMessages([new ChatSceneMessage(messageId, MessageRole.User, "Hello", "", false, default)]);
            await PumpComposerAsync(window);
            scene.ShowMessageChoiceMenu(messageId, "Branch message", [("Branch in new chat", () => selected = true)]);
            await PumpComposerAsync(window);
            var choice = PopupChoice(window, "Branch in new chat");
            Assert.DoesNotContain(scene.Root.Children, child => child.Name == "ChatModalOverlay");
            Assert.Contains("Branch message", Transcript.Text(window));
            Assert.False(Transcript.Message(scene, messageId).IsVisualAncestorOf(choice));
            Transcript.Press(choice);
            await PumpComposerAsync(window);
            Assert.True(selected);
            Assert.False(choice.IsAttachedToVisualTree());
        });

    [AvaloniaFact]
    public Task Interleaved_transcript_updates_preserve_order_identity_disclosures_and_actions() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            static ToolActivity Activity(string label) => new(Guid.NewGuid(), label, "Result", true,
                TimeSpan.FromMilliseconds(100), DateTimeOffset.UtcNow);
            var firstTool = Activity("First observation");
            var secondTool = Activity("Second observation");
            var removedTool = Activity("Previous observation");
            var first = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "First answer", "Haven", false,
                default, [firstTool, removedTool]);
            var second = new ChatSceneMessage(Guid.NewGuid(), MessageRole.Assistant, "Second answer", "Haven", false,
                default, [secondTool]);
            var user = new ChatSceneMessage(Guid.NewGuid(), MessageRole.User, "Question", "", false, default);
            var removed = user with { Id = Guid.NewGuid(), Content = "Previous follow-up" };
            var inserted = user with { Id = Guid.NewGuid(), Content = "New follow-up" };
            scene.SyncMessages([user, first, removed, second]);
            await PumpComposerAsync(window);
            var firstRow = Transcript.Message(scene, first.Id);
            var secondRow = Transcript.Message(scene, second.Id);
            var stale = Transcript.Action(Transcript.Message(scene, removed.Id), "copy");
            Transcript.Press(Transcript.History(firstRow));
            await PumpComposerAsync(window);
            Assert.Equal(2, Transcript.Tools(firstRow).Length);
            var retainedTool = Transcript.Tool(firstRow, firstTool.Title);
            var changes = new List<ChatMessageActionRequest>();
            scene.MessageActionRequested += (_, request) => changes.Add(request);
            var later = Activity("Later observation");
            var updated = first with { Content = "First answer updated", ToolActivities = [later, firstTool] };
            scene.SyncMessages([user, second, inserted, updated]);
            await PumpComposerAsync(window);
            Assert.Equal(new[] { user.Id, second.Id, inserted.Id, first.Id }, Transcript.Rows(scene).Select(Transcript.MessageId));
            Assert.Same(firstRow, Transcript.Message(scene, first.Id));
            Assert.Same(secondRow, Transcript.Message(scene, second.Id));
            Assert.Same(retainedTool, Transcript.Tool(firstRow, firstTool.Title));
            Assert.Contains(later.Title, Transcript.Text(Transcript.Tools(firstRow)[0]));
            Assert.DoesNotContain(removedTool.Title, Transcript.Text(firstRow));
            Assert.Empty(Transcript.Tools(secondRow));
            var ordered = Transcript.Rows(scene);
            scene.SyncMessages([user, second, inserted, updated]);
            await PumpComposerAsync(window);
            Assert.Equal(ordered, Transcript.Rows(scene));
            Transcript.Press(stale);
            Assert.Empty(changes);
            Transcript.Press(Transcript.Action(firstRow, "copy"));
            await PumpComposerAsync(window);
            Assert.Equal(new ChatMessageActionRequest(first.Id, ChatMessageAction.Copy), Assert.Single(changes));
        });

    [AvaloniaFact]
    public Task Transcript_sync_handles_120_messages_without_losing_dynamic_item_identity() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            var messages = Enumerable.Range(0, 120).Select(index => new ChatSceneMessage(Guid.NewGuid(),
                index % 2 == 0 ? MessageRole.User : MessageRole.Assistant, $"Message {index}", "", false, default)).ToArray();
            scene.SyncMessages(messages);
            await PumpComposerAsync(window);
            Assert.Equal(messages.Select(message => message.Id), Transcript.Rows(scene).Select(Transcript.MessageId));
            var tracked = messages[61];
            var original = Transcript.Message(scene, tracked.Id);
            scene.UpdateMessage(tracked with { Content = "Updated at scale" });
            await PumpComposerAsync(window);
            Assert.Equal(120, Transcript.Rows(scene).Length);
            Assert.Same(original, Transcript.Message(scene, tracked.Id));
            Assert.Equal("Updated at scale", Transcript.Body(original).Text);
        });

    [AvaloniaFact]
    public Task Safety_lock_disables_authoritative_composer_and_consequential_message_actions() =>
        InComposerSceneAsync(async (scene, _, window) =>
        {
            scene.Input.Text = "unsafe continuation";
            scene.SetSending(false, modelAvailable: true);
            scene.SetSafetyLocked(true);
            await PumpComposerAsync(window);
            Assert.True(scene.ComposerSource.IsSafetyLocked);
            Assert.False(ComposerControl<TextBox>(scene, "composer-input").IsEffectivelyEnabled);
            Assert.False(scene.ComposerView.Bindings.IsActionAvailable("composer.send"));
            Assert.False(ComposerControl<NativeButton>(scene, "add-button").IsEffectivelyEnabled);
            Assert.False(scene.ComposerView.Bindings.IsActionAvailable("composer.add"));
            Assert.Equal("unsafe continuation", scene.Input.Text);

            scene.SetSafetyLocked(false);
            scene.SetSending(false, modelAvailable: true);
            await PumpComposerAsync(window);
            Assert.True(ComposerControl<TextBox>(scene, "composer-input").IsEffectivelyEnabled);
            Assert.True(ComposerControl<NativeButton>(scene, "send-button").IsEffectivelyEnabled);
            Assert.True(ComposerControl<NativeButton>(scene, "add-button").IsEffectivelyEnabled);
            Assert.Equal("unsafe continuation", scene.Input.Text);
        });

    private static Task InComposerSceneAsync(Action<ChatHavenScene, HavenSceneControl, Window> scenario) =>
        InComposerSceneAsync((scene, host, window) =>
        {
            scenario(scene, host, window);
            return Task.CompletedTask;
        });

    private static async Task InComposerSceneAsync(Func<ChatHavenScene, HavenSceneControl, Window, Task> scenario)
    {
        ChatHavenScene? scene = null;
        Window? window = null;
        var failures = new List<Exception>();
        try
        {
            var resolver = new ChatGenUiNativeControlResolver();
            scene = new ChatHavenScene(resolver);
            var host = new HavenSceneControl(new HavenDesktopImageResolver(), resolver) { Root = scene.Root };
            window = new Window { Width = 1000, Height = 760, Content = host };
            window.Show();
            await Task.WhenAll(scene.ComposerInitialization, scene.HeaderInitialization);
            await PumpComposerAsync(window);
            await scenario(scene, host, window);
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        finally
        {
            if (scene is not null)
            {
                try { scene.Dispose(); }
                catch (Exception error) { failures.Add(error); }

                // Dispose requests these closes. Join every real release while the native
                // dispatcher, resolver and window still belong to this Avalonia test.
                var releases = new List<Task>();
                foreach (var release in new Func<Task>[]
                {
                    scene.JoinHeaderCloseAndReleaseAsync,
                    scene.JoinComposerCloseAndReleaseAsync,
                    scene.JoinRecoveryCloseAndReleaseAsync
                })
                {
                    try { releases.Add(release()); }
                    catch (Exception error) { failures.Add(error); }
                }
                var settlement = Task.WhenAll(releases);
                try { await settlement; }
                catch (Exception error) { failures.Add(settlement.Exception ?? error); }
            }
            if (window is not null)
            {
                try { window.Content = null; }
                catch (Exception error) { failures.Add(error); }
                try { window.Close(); }
                catch (Exception error) { failures.Add(error); }
            }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("The scene scenario and its original cleanup did not all settle successfully.", failures);
    }

    private static T ComposerControl<T>(ChatHavenScene scene, string id) where T : Control =>
        Assert.Single(scene.ComposerView.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static async Task PumpComposerAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        }
    }

}

/// <summary>Find the real 9UI controls by the same row identity used by the
/// shared transcript when dispatching a code action. No copied view state.</summary>
internal static class TranscriptControls
{
    internal static Control Root(ChatHavenScene scene) => Assert.IsType<ChatTranscriptCuiView>(scene.TranscriptView);
    internal static IEnumerable<Control> All(Control parent, string id) =>
        parent.GetVisualDescendants().OfType<Control>().Where(c =>
            c.Name == id || AutomationProperties.GetAutomationId(c) == id);
    internal static Control One(Control root, string id) => Assert.Single(All(root, id));
    internal static Control[] Rows(ChatHavenScene scene) => All(Root(scene), "chat-message-row").ToArray();
    internal static ScrollViewer Scroll(ChatHavenScene scene) =>
        Assert.IsType<ScrollViewer>(Assert.IsType<CakeOS.Cui.Runtime.CuiContainerControl>(
            One(Root(scene), "chat-transcript-scroll")).Child);
    internal static Guid MessageId(Control row)
    {
        for (StyledElement? node = row; node is not null; node = node.Parent)
            if (node.DataContext is CakeOS.Cui.ICuiBindingContext context &&
                context.TryGetValue("message.Id", out var raw) && raw is Guid id)
                return id;
        throw new InvalidOperationException("Message row is detached from its transcript binding.");
    }
    internal static Control Message(ChatHavenScene scene, Guid id) =>
        Assert.Single(Rows(scene), row => MessageId(row) == id);
    internal static NativeButton Action(Control row, string name) =>
        Assert.IsAssignableFrom<NativeButton>(One(row, "chat-action-" + name));
    internal static NativeButton History(Control row) =>
        Assert.IsAssignableFrom<NativeButton>(One(row, "chat-history-toggle"));
    internal static string Summary(Control row) => AutomationProperties.GetName(History(row))!;
    internal static void Press(NativeButton button) => button.RaiseEvent(new RoutedEventArgs(NativeButton.ClickEvent));
    internal static CakeOS.Cui.Runtime.CuiMarkdownView Body(Control row) =>
        Assert.Single(row.GetVisualDescendants().OfType<CakeOS.Cui.Runtime.CuiMarkdownView>());
    internal static string[] Text(Control root) => root.GetVisualDescendants().OfType<TextBlock>()
        .Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "").ToArray();
    internal static Control[] Tools(Control row) => All(row, "chat-tool-activity-card").ToArray();
    internal static Control Tool(Control row, string title) => Assert.Single(Tools(row), card => Text(card).Contains(title));
    internal static Container Generated(Control row) => Assert.IsType<Container>(
        Assert.Single(One(row, "chat-message-generated").GetVisualDescendants().OfType<HavenSceneControl>()).Root);
    internal static HavenSceneControl ModalHost(Window window) =>
        Assert.Single(window.GetVisualDescendants().OfType<HavenSceneControl>(), host => host.Root?.Name == "ChatModalOverlay");
    internal static Container Modal(Window window) => Assert.IsType<Container>(ModalHost(window).Root);
    internal static Rect Bounds(Control element, Control parent) =>
        new(element.TranslatePoint(default, parent) ?? throw new InvalidOperationException("Detached control."), element.Bounds.Size);
}
