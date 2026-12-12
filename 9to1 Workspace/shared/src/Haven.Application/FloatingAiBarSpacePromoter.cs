using System.Text.Json;
using Haven.Core;
using NineToOne.Cui.AI;

namespace Haven.Application;

/// <summary>Concrete desktop/application-host promoter that turns a multi-turn floating-bar
/// session into a canonical persisted Chat conversation. Subscribes to
/// <see cref="FloatingAiBarState.PromotionRequested"/> and performs the real repository save.</summary>
public sealed class FloatingAiBarSpacePromoter(IConversationRepository conversations, Guid? spaceId = null, HavenMode mode = HavenMode.Chat)
{
    public void Attach(FloatingAiBarState bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        bar.PromotionRequested += (_, args) => _ = PromoteAsync(bar, args, CancellationToken.None);
    }

    public async Task PromoteAsync(FloatingAiBarState bar, FloatingAiBarPromotionEventArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(args);
        if (args.Turns.Count == 0) return;

        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation(
            Guid.NewGuid(),
            mode,
            ConversationKind.Chat,
            string.IsNullOrWhiteSpace(args.ContextLabel) ? "Floating AI conversation" : args.ContextLabel!,
            ContainerId: null,
            LessonId: null,
            IsPinned: false,
            IsTemporary: false,
            CreatedAt: now,
            UpdatedAt: now,
            SpaceId: spaceId);

        await conversations.UpsertConversationAsync(conversation, cancellationToken).ConfigureAwait(false);

        var index = 0;
        foreach (var turn in args.Turns)
        {
            await conversations.AddMessageAsync(new ChatMessage(
                Guid.NewGuid(),
                conversation.Id,
                MessageRole.User,
                turn.Prompt,
                AgentName: null,
                ModelName: turn.ModelSelection?.ModelId,
                MetadataJson: JsonSerializer.Serialize(new { turn.AccessMode, turn.ContextLabel, turn.CompletedAt }),
                CreatedAt: turn.CompletedAt), cancellationToken).ConfigureAwait(false);

            await conversations.AddMessageAsync(new ChatMessage(
                Guid.NewGuid(),
                conversation.Id,
                MessageRole.Assistant,
                turn.Response,
                AgentName: "Haven",
                ModelName: turn.ModelSelection?.ModelId,
                MetadataJson: null,
                CreatedAt: turn.CompletedAt.AddTicks(1)), cancellationToken).ConfigureAwait(false);
            index++;
        }

        bar.MarkPromoted();
    }
}