namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    /// <summary>Wires the top-middle Single Model | Team | Swarm switcher inside ordinary
    /// live Chat / New chat to the owning Spaces session without changing conversation storage,
    /// draft CAS, or send authority.</summary>
    internal void BindConversationModeSwitcher(
        ChatConversationMode current,
        Func<ChatConversationMode, ValueTask> onModeSelected)
    {
        ArgumentNullException.ThrowIfNull(onModeSelected);
        _scene.BindHeaderModeSwitcher(current, async (context, mode) =>
        {
            if (_disposed || _originalWork.IsRetiring) return;
            await onModeSelected(mode).ConfigureAwait(false);
        });
    }

    internal void ClearConversationModeSwitcher() => _scene.ClearHeaderModeSwitcher();
}
