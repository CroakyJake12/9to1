using Haven.Core;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    // A presentation receipt, not a second conversation owner. A retained
    // CurrentChat is not authority to act on an unrelated page in either edition.
    private sealed record ShellConversationTarget(object Page, Guid Id, WorkspaceTabViewModel Tab,
        HavenShellEdition Edition, bool Temporary, object? NewTarget)
    {
        internal NewChatPage? New => Page as NewChatPage;
        internal ChatPage? Classic => Page as ChatPage;
    }

    private ShellConversationTarget? _presentedShellConversation;
    private ShellConversationTarget? _classicRenameTarget;
    private ShellConversationTarget? _classicDeleteTarget;

    private ShellConversationTarget? CaptureShellConversation()
    {
        if (IsDisposed || SelectedTab is not { } tab || CurrentPage is not { } page ||
            !ReferenceEquals(tab.Page, page) || !ReferenceEquals(PageContent?.Content, page))
            return null;
        if (page is NewChatPage conversation && conversation.CaptureOriginalShellConversationTarget() is { } target)
            return new(page, conversation.ConversationId, tab, _edition, conversation.IsTemporary, target);
        if (page is ChatPage classic)
            return new(page, classic.ConversationId, tab, _edition, classic.IsTemporary, null);
        return null;
    }

    private static bool SameShellConversationTarget(ShellConversationTarget? first, ShellConversationTarget? second) =>
        first is null ? second is null : second is not null &&
        ReferenceEquals(first.Page, second.Page) && ReferenceEquals(first.Tab, second.Tab) &&
        first.Id == second.Id && first.Edition == second.Edition && first.Temporary == second.Temporary &&
        Equals(first.NewTarget, second.NewTarget);

    private bool IsCurrentShellConversation(ShellConversationTarget? target) =>
        target is not null && SameShellConversationTarget(target, CaptureShellConversation());

    private bool CanRunShellConversationCommand() => CaptureShellConversation() is not null;

    private bool CanSaveClassicRename() => IsRenameOpen && !string.IsNullOrWhiteSpace(RenameDraft) &&
        _classicRenameTarget?.Classic is not null && IsCurrentShellConversation(_classicRenameTarget);

    private bool CanConfirmClassicDelete() => IsDeleteConfirmationOpen &&
        _classicDeleteTarget?.Classic is not null && IsCurrentShellConversation(_classicDeleteTarget);

    private void CancelClassicRename()
    {
        _classicRenameTarget = null;
        IsRenameOpen = false;
        SaveRenameCurrentCommand?.RaiseCanExecuteChanged();
    }

    private void CancelClassicDelete()
    {
        _classicDeleteTarget = null;
        IsDeleteConfirmationOpen = false;
        ConfirmDeleteCurrentCommand?.RaiseCanExecuteChanged();
    }

    private void RefreshShellConversationCommandAvailability()
    {
        if (IsDisposed) return;
        var current = CaptureShellConversation();
        if (SameShellConversationTarget(_presentedShellConversation, current)) return;
        _presentedShellConversation = current;
        if (_classicRenameTarget is not null && !SameShellConversationTarget(_classicRenameTarget, current))
            CancelClassicRename();
        if (_classicDeleteTarget is not null && !SameShellConversationTarget(_classicDeleteTarget, current))
            CancelClassicDelete();

        ToggleTemporaryCommand?.RaiseCanExecuteChanged();
        BranchCurrentCommand?.RaiseCanExecuteChanged();
        CompactCurrentCommand?.RaiseCanExecuteChanged();
        ArchiveCurrentCommand?.RaiseCanExecuteChanged();
        TogglePinCurrentCommand?.RaiseCanExecuteChanged();
        BeginRenameCurrentCommand?.RaiseCanExecuteChanged();
        RequestDeleteCurrentCommand?.RaiseCanExecuteChanged();
        CopyLastResponseCommand?.RaiseCanExecuteChanged();
        foreach (var item in AllCommandItems.Where(item => IsConversationOnlyAction(item.Name)))
            item.RunCommand.RaiseCanExecuteChanged();
        if (AllCommandItems.Count > 0) FilterCommands();
        RaisePropertyChanged(nameof(SupportsConversationCommands));
        RaisePropertyChanged(nameof(SupportsEditingCommands));
    }

    // Classic sidebar rows are a retained Classic presentation, never the New
    // sidebar's scope authority. A detached/stale row cannot act after a switch.
    private bool IsPublishedClassicRecent(RecentConversationViewModel row) =>
        !IsDisposed && _edition == HavenShellEdition.Classic &&
        (PinnedConversations.Contains(row) || RecentConversations.Contains(row));

    private static bool SameConversationScope(Conversation actual, Conversation expected) =>
        actual.Id == expected.Id && actual.Mode == expected.Mode && actual.Kind == expected.Kind &&
        actual.ContainerId == expected.ContainerId && actual.LessonId == expected.LessonId &&
        actual.SpaceId == expected.SpaceId && actual.IsTemporary == expected.IsTemporary &&
        actual.IsArchived == expected.IsArchived;

    private void ClearClassicRecentProjection()
    {
        if (PinnedConversations.Count == 0 && RecentConversations.Count == 0) return;
        PinnedConversations.Clear();
        RecentConversations.Clear();
        RaisePropertyChanged(nameof(HasPinnedConversations));
        RaisePropertyChanged(nameof(HasRecentConversations));
        RaisePropertyChanged(nameof(ShowNoProjectChats));
    }
}
