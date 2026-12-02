using System.Collections;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat;
using Xunit;

namespace HavenOS.Apps.Spaces.Tests;

/// <summary>
/// Deterministic work-count regressions for the real CUI projection. These do
/// not claim a native frame-rate result or require inference to run.
/// </summary>
public sealed class ChatSpaceBindingPerformanceTests
{
    [Fact]
    public void Repeated_field_reads_do_not_rescan_published_transcript_or_nested_rows()
    {
        var attachment = Attachment();
        var citation = new ChatSpaceCitation(1, "Reference", "Fixture", null, "Excerpt");
        var activity = new ToolActivity(Guid.NewGuid(), "Check", "Details", true, TimeSpan.Zero, DateTimeOffset.UnixEpoch);
        var attachments = new CountingList<MessageAttachment>(attachment);
        var citations = new CountingList<ChatSpaceCitation>(citation);
        var activities = new CountingList<ToolActivity>(activity);
        var messages = Enumerable.Range(0, 250).Select(index =>
            Message("Message " + index) with
            { Attachments = attachments, Citations = citations, ToolActivities = activities }).ToArray();
        var transcript = new CountingList<ChatSpaceMessage>(messages);
        var recentRow = Recent("Conversation");
        var recent = new CountingList<ChatSpaceRecentChat>(recentRow);
        var state = State(transcript, recent);
        var bindings = Bind(() => state);
        transcript.Reset(); recent.Reset(); attachments.Reset(); citations.Reset(); activities.Reset();

        foreach (var message in messages)
        {
            foreach (var path in new[] { "Id", "Content", "SpeakerLabel", "Attachments", "Citations", "ToolActivities" })
                Assert.True(bindings.TryGetItemValue(message, path, out _));
            Assert.True(bindings.TryGetItemValue(attachment, "OriginalName", out _));
            Assert.True(bindings.TryGetItemValue(citation, "Title", out _));
            Assert.True(bindings.TryGetItemValue(activity, "Detail", out _));
            Assert.True(bindings.TryGetItemValue(recentRow, "Title", out _));
        }

        Assert.Equal(0, transcript.Reads);
        Assert.Equal(0, recent.Reads);
        Assert.Equal(0, attachments.Reads);
        Assert.Equal(0, citations.Reads);
        Assert.Equal(0, activities.Reads);
    }

    [Fact]
    public void Atlas_message_geometry_is_role_based_and_citations_keep_recorded_numbers()
    {
        var citation = new ChatSpaceCitation(7, "Reference", "Fixture", null, "Excerpt");
        var user = Message("Question") with { Role = MessageRole.User };
        var assistant = Message("Answer") with { Role = MessageRole.Assistant, Citations = [citation] };
        var state = State([user, assistant], []);
        var bindings = Bind(() => state);

        Assert.True(bindings.TryGetItemValue(user, "MessageAlignment", out var userAlignment));
        Assert.Equal("Right", userAlignment);
        Assert.True(bindings.TryGetItemValue(user, "MessageMaximumWidth", out var userWidth));
        Assert.Equal(675d, userWidth);
        Assert.True(bindings.TryGetItemValue(assistant, "MessageAlignment", out var assistantAlignment));
        Assert.Equal("Stretch", assistantAlignment);
        Assert.True(bindings.TryGetItemValue(assistant, "MessageMaximumWidth", out var assistantWidth));
        Assert.Equal(820d, assistantWidth);
        Assert.True(bindings.TryGetItemValue(citation, "NumberLabel", out var number));
        Assert.Equal("[7]", number);
        Assert.False(bindings.TryGetItemValue(user with { }, "MessageAlignment", out _));
    }

    [Fact]
    public void Publication_replaces_ownership_and_retains_reference_and_value_equality_rules()
    {
        var citation = new ChatSpaceCitation(1, "Reference", "Fixture", null, "Excerpt");
        var attachment = Attachment();
        var activity = new ToolActivity(Guid.NewGuid(), "Check", "Details", true, TimeSpan.Zero, DateTimeOffset.UnixEpoch);
        var message = Message("Original") with { Attachments = [attachment], Citations = [citation], ToolActivities = [activity] };
        var recent = Recent("Original");
        var state = State([message], [recent]);
        var bindings = Bind(() => state);

        Assert.False(bindings.TryGetItemValue(message with { }, "Content", out _));
        Assert.False(bindings.TryGetItemValue(recent with { }, "Title", out _));
        Assert.True(bindings.TryGetItemValue(attachment with { }, "OriginalName", out _));
        Assert.True(bindings.TryGetItemValue(citation with { }, "Title", out _));
        Assert.True(bindings.TryGetItemValue(activity with { }, "Title", out _));

        var replacement = message with { Content = "Updated", Attachments = [], Citations = [], ToolActivities = [] };
        var replacementRecent = recent with { Title = "Updated" };
        state = State([replacement], [replacementRecent]);
        // An unpublished owner revision must not use the previous membership index.
        Assert.False(bindings.TryGetItemValue(message, "Content", out _));
        Assert.True(bindings.TryGetValue("RecentChats", out var unpublished));
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<ChatSpaceRecentChat>>(unpublished));

        bindings.Refresh();
        Assert.False(bindings.TryGetItemValue(message, "Content", out _));
        Assert.False(bindings.TryGetItemValue(recent, "Title", out _));
        Assert.False(bindings.TryGetItemValue(attachment, "OriginalName", out _));
        Assert.False(bindings.TryGetItemValue(citation, "Title", out _));
        Assert.False(bindings.TryGetItemValue(activity, "Title", out _));
        Assert.True(bindings.TryGetItemValue(replacement, "Content", out var content));
        Assert.Equal("Updated", content);
        Assert.True(bindings.TryGetItemValue(replacementRecent, "Title", out _));
    }

    [Fact]
    public void Composer_attachment_ownership_is_retained_without_a_conversation()
    {
        var attachment = Attachment();
        var state = ChatSpaceViewState.Empty with
        { Composer = ChatSpaceViewState.Empty.Composer with { Attachments = [attachment] } };
        var bindings = Bind(() => state);
        Assert.True(bindings.TryGetItemValue(attachment, "OriginalName", out var name));
        Assert.Equal(attachment.OriginalName, name);
        state = state with { Composer = state.Composer with { Attachments = [] } };
        bindings.Refresh();
        Assert.False(bindings.TryGetItemValue(attachment, "OriginalName", out _));
    }

    [Fact]
    public void Nested_identity_alone_does_not_admit_changed_payloads()
    {
        var attachment = Attachment() with { ExtractedText = "Original extracted text", MetadataJson = "{\"source\":1}" };
        var citation = new ChatSpaceCitation(1, "Reference", "Fixture", null, "Original excerpt");
        var activity = new ToolActivity(Guid.NewGuid(), "Check", "Original details", true, TimeSpan.Zero, DateTimeOffset.UnixEpoch);
        var message = Message("Original") with { Attachments = [attachment], Citations = [citation], ToolActivities = [activity] };
        var state = State([message]);
        var bindings = Bind(() => state);

        Assert.True(bindings.TryGetItemValue(attachment with { }, "OriginalName", out _));
        Assert.True(bindings.TryGetItemValue(citation with { }, "Title", out _));
        Assert.True(bindings.TryGetItemValue(activity with { }, "Title", out _));
        Assert.False(bindings.TryGetItemValue(attachment with { ExtractedText = "Different text" }, "OriginalName", out _));
        Assert.False(bindings.TryGetItemValue(attachment with { MetadataJson = "{\"source\":2}" }, "OriginalName", out _));
        Assert.False(bindings.TryGetItemValue(citation with { Excerpt = "Different excerpt" }, "Title", out _));
        Assert.False(bindings.TryGetItemValue(activity with { Detail = "Different details" }, "Title", out _));
    }

    [Fact]
    public void Recent_search_publishes_only_its_input_and_list_and_caches_filtered_reads()
    {
        var first = Recent("Alpha discussion");
        var second = Recent("Beta discussion");
        var recent = new CountingList<ChatSpaceRecentChat>(first, second);
        var state = State([Message("Transcript remains mounted")], recent);
        var bindings = Bind(() => state);
        var notifications = new List<string?>();
        bindings.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        Assert.True(bindings.TrySetValue("RecentSearchQuery", "ALPHA"));
        Assert.Equal(new[] { "RecentSearchQuery", "RecentChats" }, notifications);
        Assert.True(bindings.TryGetValue("RecentChats", out var filtered));
        Assert.Same(first, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<ChatSpaceRecentChat>>(filtered)));
        recent.Reset();
        for (var read = 0; read < 100; read++)
        {
            Assert.True(bindings.TryGetValue("RecentChats", out var again));
            Assert.Same(filtered, again);
        }
        Assert.Equal(0, recent.Reads);

        notifications.Clear();
        Assert.True(bindings.TrySetValue("RecentSearchQuery", "ALPHA"));
        Assert.Empty(notifications);
        Assert.Equal(0, recent.Reads);

        bindings.ClearRecentSearch();
        Assert.Equal(new[] { "RecentSearchQuery", "RecentChats" }, notifications);
        Assert.True(bindings.TryGetValue("RecentChats", out var all));
        Assert.Same(recent, all);
        Assert.True(bindings.TryGetValue("RecentSearchQuery", out var query));
        Assert.Equal(string.Empty, query);
    }

    [Fact]
    public void Full_refresh_has_one_notification_and_reapplies_search_to_new_snapshot()
    {
        var first = Recent("Alpha one");
        var state = State([], [first]);
        var bindings = Bind(() => state);
        bindings.TrySetValue("RecentSearchQuery", "alpha");
        var notifications = new List<string?>();
        bindings.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        var second = Recent("Alpha two");
        state = State([], [second, Recent("Unrelated")]);

        bindings.Refresh();

        Assert.Null(Assert.Single(notifications));
        Assert.True(bindings.TryGetValue("RecentChats", out var filtered));
        Assert.Same(second, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<ChatSpaceRecentChat>>(filtered)));
    }

    private static ChatSpaceCuiBindings Bind(Func<ChatSpaceViewState> state) =>
        new(state, (_, _, _) => throw new InvalidOperationException("A projection refresh must not dispatch work"));

    private static ChatSpaceMessage Message(string content) =>
        new(Guid.NewGuid(), MessageRole.Assistant, content, "Assistant", "now", null, [], [], [], false);

    private static ChatSpaceRecentChat Recent(string title) =>
        new(Guid.NewGuid(), title, "now", DateTimeOffset.UnixEpoch, false);

    private static MessageAttachment Attachment() =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, null, "fixture.txt", "fixture.txt", "text/plain",
            MessageAttachmentKind.PlainText, 1, new string('a', 64), AttachmentProcessingState.Ready,
            AttachmentAnalysisMethod.None, string.Empty, "{}", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static ChatSpaceViewState State(IReadOnlyList<ChatSpaceMessage> messages,
        IReadOnlyList<ChatSpaceRecentChat>? recent = null) =>
        ChatSpaceViewState.Empty with
        {
            Conversation = new ChatSpaceConversation(Guid.NewGuid(), "Fixture", messages, [], null),
            RecentChats = recent ?? []
        };

    private sealed class CountingList<T>(params T[] items) : IReadOnlyList<T>
    {
        public int Reads { get; private set; }
        public int Count => items.Length;
        public T this[int index] { get { Reads++; return items[index]; } }
        public void Reset() => Reads = 0;
        public IEnumerator<T> GetEnumerator()
        {
            foreach (var item in items) { Reads++; yield return item; }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
