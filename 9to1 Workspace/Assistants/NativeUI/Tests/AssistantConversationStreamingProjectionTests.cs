using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;
using Xunit;

namespace HavenOS.Apps.Assistants.NativeUI.Tests;

/// <summary>Actual message projection and typed CUI membership, without provider or command authority.</summary>
public sealed class AssistantConversationStreamingProjectionTests
{
    [Fact]
    public void Repeated_reads_and_unchanged_events_keep_the_published_transcript_without_repeat_notifications()
    {
        var projection = new AssistantConversationPresentation();
        var data = Data(3);
        var target = projection.Bind(data);
        var bindings = Bindings();
        var original = projection.Messages;
        bindings.SetMessages(original);
        var messageNotifications = 0;
        bindings.PropertyChanged += (_, args) => { if (args.PropertyName == "Messages") messageNotifications++; };

        for (var attempt = 0; attempt < 100; attempt++)
        {
            Assert.False(projection.Apply(target, new(ChatStreamEventKind.PreflightFailed)));
            Assert.Same(original, projection.Messages);
            bindings.SetMessages(projection.Messages);
        }

        Assert.Equal(0, messageNotifications);
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantDelta(data.Messages[1].Id, " next")));
        var changed = projection.Messages;
        Assert.NotSame(original, changed);
        bindings.SetMessages(changed);
        Assert.Equal(1, messageNotifications);
        Assert.Equal("Message 1", original[1].Content);
        Assert.Equal("Message 1 next", changed[1].Content);
        Assert.Same(original[0], changed[0]);
        Assert.Same(original[2], changed[2]);
    }

    [Fact]
    public void Many_deltas_keep_history_order_and_exact_content_without_changing_prior_snapshots()
    {
        var data = Data(256);
        var projection = new AssistantConversationPresentation();
        var target = projection.Bind(data);
        var expected = data.Messages.Select(message => message.Content).ToArray();
        var first = projection.Messages;
        var bindings = Bindings();
        for (var step = 0; step < 80; step++)
        {
            var index = step * 37 % data.Messages.Count;
            var previous = projection.Messages;
            var previousText = expected[index];
            var delta = $" /{step}";
            Assert.True(projection.Apply(target, ChatStreamEvent.AssistantDelta(data.Messages[index].Id, delta)));
            expected[index] += delta;
            var current = projection.Messages;
            Assert.Equal(previousText, previous[index].Content);
            Assert.Equal(expected[index], current[index].Content);
            Assert.Equal(data.Messages.Select(message => message.Id), current.Select(message => message.Id));
            Assert.Same(previous[(index + 1) % current.Count], current[(index + 1) % current.Count]);
            bindings.SetMessages(current);
            Assert.False(bindings.TryGetItemValue(previous[index], "Content", out _));
            Assert.True(bindings.TryGetItemValue(current[index], "Content", out var content));
            Assert.Equal(expected[index], Assert.IsType<string>(content));
        }
        Assert.Equal(data.Messages.Select(message => message.Content), first.Select(message => message.Content));
        Assert.Equal(expected, projection.Messages.Select(message => message.Content));
        foreach (var message in projection.Messages)
        {
            Assert.True(bindings.TryGetItemValue(message, "Id", out var id));
            Assert.Equal(message.Id, Assert.IsType<Guid>(id));
            Assert.True(bindings.TryGetItemValue(message, "Content", out var content));
            Assert.Equal(message.Content, Assert.IsType<string>(content));
        }
    }

    [Fact]
    public void Started_thinking_delta_and_completed_events_update_one_original_position()
    {
        var data = Data(2);
        var projection = new AssistantConversationPresentation();
        var target = projection.Bind(data);
        var original = projection.Messages;
        var replyId = Guid.NewGuid();
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantStarted(replyId, "fixture", "Reviewer")));
        Assert.True(projection.Apply(target, ChatStreamEvent.ThinkingDelta(replyId, "Reviewing")));
        Assert.True(projection.Apply(target, ChatStreamEvent.ThinkingDelta(replyId, " the source")));
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantDelta(replyId, "First")));
        var partial = projection.Messages;
        Assert.Equal("Reviewing the source", partial[2].Thinking);
        Assert.Equal("First", partial[2].Content);
        Assert.Equal("Reviewer", partial[2].RoleLabel);
        var completed = Message(data.Conversation.Id, 3) with { Id = replyId, Content = "First response", AgentName = "Reviewer" };
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantCompleted(completed)));
        var final = projection.Messages;
        Assert.Equal(3, final.Count);
        Assert.Equal("First response", final[2].Content);
        Assert.Equal("First", partial[2].Content);
        Assert.Same(original[0], final[0]);
        Assert.Same(original[1], final[1]);
        Assert.False(projection.IsCurrentMessage(target, partial[2]));
        Assert.True(projection.IsCurrentMessage(target, final[2]));
    }

    [Fact]
    public void Equal_values_foreign_rows_and_replaced_rows_never_gain_published_membership()
    {
        var data = Data(3);
        var projection = new AssistantConversationPresentation();
        var target = projection.Bind(data);
        var bindings = Bindings();
        var old = projection.Messages;
        bindings.SetMessages(old);
        var equalButForeign = old[1] with { };
        Assert.Equal(old[1], equalButForeign);
        Assert.NotSame(old[1], equalButForeign);
        Assert.False(bindings.TryGetItemValue(equalButForeign, "Content", out _));
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantDelta(old[1].Id, " changed")));
        var current = projection.Messages;
        bindings.SetMessages(current);
        Assert.False(bindings.TryGetItemValue(old[1], "Id", out _));
        Assert.True(bindings.TryGetItemValue(old[0], "Id", out _));
        Assert.True(bindings.TryGetItemValue(current[1], "Content", out var content));
        Assert.Equal("Message 1 changed", content);
        Assert.Equal("Message 1", old[1].Content);
    }

    [Fact]
    public void Rebind_and_clear_reject_old_targets_and_rows_while_retained_snapshots_stay_immutable()
    {
        var projection = new AssistantConversationPresentation();
        var firstData = Data(2);
        var oldTarget = projection.Bind(firstData);
        var old = projection.Messages;
        var bindings = Bindings();
        bindings.SetMessages(old);
        var nextData = Data(1);
        var nextTarget = projection.Bind(nextData);
        var next = projection.Messages;
        bindings.SetMessages(next);
        Assert.False(projection.Apply(oldTarget, ChatStreamEvent.AssistantDelta(old[0].Id, " stale")));
        Assert.Same(next, projection.Messages);
        Assert.False(bindings.TryGetItemValue(old[0], "Content", out _));
        Assert.True(bindings.TryGetItemValue(next[0], "Content", out _));
        projection.Clear();
        bindings.SetMessages(projection.Messages);
        Assert.Empty(projection.Messages);
        Assert.False(projection.Apply(nextTarget, ChatStreamEvent.AssistantDelta(next[0].Id, " stale")));
        Assert.False(bindings.TryGetItemValue(next[0], "Content", out _));
        Assert.Equal(2, old.Count);
        Assert.Single(next);
        Assert.Equal("Message 0", old[0].Content);
        Assert.Equal("Message 0", next[0].Content);
    }

    [Fact]
    public void Foreign_conversation_message_refuses_without_mutating_current_snapshot()
    {
        var projection = new AssistantConversationPresentation();
        var data = Data(2);
        var target = projection.Bind(data);
        var original = projection.Messages;
        var foreign = data.Messages[0] with { ConversationId = Guid.NewGuid(), Content = "Foreign" };
        Assert.Throws<InvalidDataException>(() => projection.Apply(target, ChatStreamEvent.AssistantCompleted(foreign)));
        Assert.Same(original, projection.Messages);
        Assert.Equal("Message 0", original[0].Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compacted_history_filtering_and_current_membership_keep_the_existing_display_contract(bool includeCompacted)
    {
        var data = Data(2);
        data = data with { Messages = new[] { data.Messages[0] with { IsCompacted = true }, data.Messages[1] } };
        var projection = new AssistantConversationPresentation();
        var target = projection.Bind(data, includeCompacted);
        var snapshot = projection.Messages;
        var bindings = Bindings();
        bindings.SetMessages(snapshot);
        Assert.Equal(includeCompacted ? 2 : 1, snapshot.Count);
        Assert.Equal(data.Messages[1].Id, snapshot[^1].Id);
        if (includeCompacted)
        {
            Assert.Equal("Earlier message · summarized for model context.", snapshot[0].Activity);
            Assert.True(bindings.TryGetItemValue(snapshot[0], "Activity", out var activity));
            Assert.Equal(snapshot[0].Activity, activity);
        }
        Assert.True(projection.Apply(target, ChatStreamEvent.AssistantDelta(data.Messages[1].Id, " next")));
        Assert.Equal("Message 1", snapshot[^1].Content);
        Assert.Equal("Message 1 next", projection.Messages[^1].Content);
    }

    [Fact]
    public void Non_snapshot_lists_keep_live_reference_checks_instead_of_stale_cached_membership()
    {
        var original = new AssistantMessagePresentation(Guid.NewGuid(), "Assistant", "Original");
        var rows = new List<AssistantMessagePresentation> { original };
        var bindings = Bindings();
        bindings.SetMessages(rows);
        Assert.True(bindings.TryGetItemValue(original, "Content", out _));
        var replacement = original with { Content = "Changed" };
        rows[0] = replacement;
        Assert.False(bindings.TryGetItemValue(original, "Content", out _));
        Assert.True(bindings.TryGetItemValue(replacement, "Content", out var content));
        Assert.Equal("Changed", content);
    }

    [Fact]
    public void Retirement_refuses_even_a_row_from_the_last_published_snapshot()
    {
        var projection = new AssistantConversationPresentation();
        projection.Bind(Data(1));
        var row = Assert.Single(projection.Messages);
        var bindings = Bindings();
        bindings.SetMessages(projection.Messages);
        Assert.True(bindings.TryGetItemValue(row, "Content", out _));
        bindings.Revoke();
        Assert.False(bindings.TryGetItemValue(row, "Content", out _));
    }

    private static AssistantsCuiBindings Bindings() => new((_, _, _) => ValueTask.CompletedTask, action => action(), () => true);

    private static AssistantConversationData Data(int count)
    {
        var now = DateTimeOffset.UnixEpoch;
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Chat, ConversationKind.Chat,
            "Fictional streaming projection", null, null, false, false, now, now);
        return new(conversation, Enumerable.Range(0, count).Select(index => Message(conversation.Id, index)).ToArray(), [], [], null, null);
    }

    private static ChatMessage Message(Guid conversation, int index) => new(Guid.NewGuid(), conversation,
        MessageRole.Assistant, $"Message {index}", "Assistant", "fixture", null, DateTimeOffset.UnixEpoch.AddSeconds(index));
}
