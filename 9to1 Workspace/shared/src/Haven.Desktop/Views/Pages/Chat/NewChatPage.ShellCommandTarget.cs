using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    // Give the mounting shell the same opaque original target used by the
    // page's admitted work. The shell never makes or mutates a second owner.
    internal object? CaptureOriginalShellConversationTarget() =>
        !_disposed && !_originalWork.IsRetiring ? CaptureOriginalConversationTarget() : null;

    private bool IsOriginalPromptTarget(OriginalConversationTarget target) =>
        !_disposed && !_originalWork.IsRetiring && target == CaptureOriginalConversationTarget();

    // The exact same rename operation serves the prompt and an explicitly
    // submitted, still-mounted Classic compatibility row. No second write path.
    private Task RenameOriginalConversationAsync(OriginalConversationTarget target, string title)
    {
        if (!IsOriginalPromptTarget(target)) return Task.CompletedTask;
        if (HasSavedConversationRoute)
            return OrganiseCurrentSavedConversationAsync(target, SavedConversationOrganisationAction.Rename, title);
        // Unpublished fresh-chat naming remains its distinct existing lifecycle;
        // a refused saved-row CAS must never fall back to a blind Upsert.
        return RunChatOriginalAsync(async () =>
        {
            if (!IsOriginalPromptTarget(target) || !MayOrganizeSavedChat("rename it") || HasSavedConversationRoute) return;
            _conversation = _conversation with { Title = title.Trim(), UpdatedAt = DateTimeOffset.UtcNow };
            await AwaitChatOriginalAsync(_conversations.UpsertConversationAsync(_conversation, RequireChatOriginal().Token));
            ConversationStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    internal Task RenameOriginalShellConversationAsync(object? target, string title) =>
        target is OriginalConversationTarget original && !string.IsNullOrWhiteSpace(title)
            ? RenameOriginalConversationAsync(original, title) : Task.CompletedTask;
}
