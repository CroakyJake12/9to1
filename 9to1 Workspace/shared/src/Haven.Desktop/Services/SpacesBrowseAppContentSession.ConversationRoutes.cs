using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Overlay;
using Haven.Desktop.Views.Pages.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private readonly Dictionary<NewChatPage, (EventHandler Route, EventHandler Model)> _conversationRouteHandlers = [];

    // This is only a target in the existing workspace tab address. It is neither
    // a conversation store nor permission to read another Space's history.
    private readonly record struct SavedConversationRoute(Guid ConversationId, Guid? ExpectedSpaceId);

    private static SavedConversationRoute? ReadConversationRoute(AppContentAddress address)
    {
        var segments = address.ResourceSegments;
        if (segments.Count > 0 && segments[0] == "chat")
        {
            if (segments.Count == 1) return null; // Existing location without a saved Chat identity.
            if (segments.Count == 2 && Guid.TryParseExact(segments[1], "D", out var id) && id != Guid.Empty)
                return new(id, null);
            throw new SavedConversationUnavailable("The saved Chat conversation address is invalid.");
        }
        if (segments.Count > 2 && segments[0] == "selected" && segments[2] == "chat")
        {
            if (segments.Count == 4 && Guid.TryParseExact(segments[1], "D", out var spaceId) && spaceId != Guid.Empty
                && Guid.TryParseExact(segments[3], "D", out var id) && id != Guid.Empty)
                return new(id, spaceId);
            throw new SavedConversationUnavailable("The saved Space conversation address is invalid.");
        }
        return null;
    }

    private AppContentAddress? _retiredDraftAddress;

    private void RememberRetiredDraft(NewChatPage page)
    {
        if (_request.Privacy != BrowserTabPrivacy.Standard || _publishedChatRoute is not { } route ||
            !ReferenceEquals(page, route.Page) || !ReferenceEquals(_chatPage, page) || _address != route.Address ||
            ReadConversationRoute(route.Address) != null || page.SavedDepartureDraftId != page.ConversationId ||
            !page.HasSavedConversationRoute) return;
        var address = ConversationAddress(page);
        if (ReadConversationRoute(address) is { } saved && saved.ConversationId == page.ConversationId &&
            saved.ExpectedSpaceId == page.CurrentConversation.SpaceId)
            _retiredDraftAddress = address;
    }

    internal string? ResumeClosedDraft(Guid tabId, string profileId, AppContentAddress previous) =>
        _request.TabId == tabId && _request.ProfileId == profileId && _address == previous &&
        _close is { IsCompletedSuccessfully: true } ? _retiredDraftAddress?.Value : null;

    private static AppContentAddress ConversationAddress(NewChatPage page)
    {
        var conversation = page.CurrentConversation;
        // Ordinary fresh drafts and Temporary chats do not have a restorable row.
        // Keep the tab at its Space until the actual owner makes the row durable.
        if (!page.HasSavedConversationRoute)
            return AppContentAddress.Parse(conversation.SpaceId is { } selectedSpace
                ? $"9to1://spaces/selected/{selectedSpace:D}" : "9to1://spaces");
        return AppContentAddress.Parse(conversation.SpaceId is { } spaceId
            ? $"9to1://spaces/selected/{spaceId:D}/chat/{conversation.Id:D}"
            : $"9to1://spaces/chat/{conversation.Id:D}");
    }

    /// <summary>The actual post-Home-admission initialization step. An explicit
    /// saved target is restored through the existing real Chat factory; unavailable
    /// or mismatched targets fail without creating a replacement conversation.</summary>
    internal async Task<bool> TryRestoreRequestedConversationAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        DemandAlive();
        if (ReadConversationRoute(_request.Address) is not { } route) return false;

        var conversations = _services.GetRequiredService<IConversationRepository>();
        var row = await conversations.GetAsync(route.ConversationId, token)
            ?? throw new SavedConversationUnavailable("The saved Chat conversation is unavailable.");
        await ValidateSavedConversationAsync(row, route, token);
        // Restoration retains the same host recovery wiring as new/sidebar-opened chats.
        // A saved route must not turn the genuine Manage local models action into a no-op.
        var factory = NewChatSessionFactory();
        var chat = await factory.RestoreAsync(route.ConversationId, token)
            ?? throw new SavedConversationUnavailable("The saved Chat conversation is no longer available.");
        _ownedChats.Add(chat); // Retain the real acquired page before validation/publication can fail.
        try
        {
            // RestoreAsync reads the canonical row itself. Validate THAT exact
            // returned target as well: membership may have changed during I/O.
            await ValidateSavedConversationAsync(chat.CurrentConversation, route, token);
            if (chat.CurrentConversation.SpaceId is { } spaceId && _spacesPage is { } spaces)
                await spaces.Controller.SelectSpaceAsync(spaceId, token);
            token.ThrowIfCancellationRequested();
            DemandAlive();
#if !ANDROID
            await RetireAssistantPresentationOnUiAsync();
#endif
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                DemandAlive();
                PublishChatPage(chat);
                _chatsBySpace[chat.CurrentConversation.SpaceId ?? Guid.Empty] = chat;
                ObserveConversationRoute(chat);
            }
            return true;
        }
        catch (Exception restoreFailure)
        {
#if !ANDROID
            UnwireChatAssistants(chat);
#endif
            UnobserveConversationRoute(chat);
            try { await chat.DisposeAsync(); _ownedChats.Remove(chat); }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("The saved Chat could not be restored or retired cleanly.",
                    restoreFailure, cleanupFailure);
            }
            throw;
        }
    }

    private async Task ValidateSavedConversationAsync(Conversation row, SavedConversationRoute route, CancellationToken token)
    {
        // A Study session uses the shared composer, but its persisted row is a
        // QuickChat or LessonChat. Only restore it in the explicit Study route.
        var study = row.Mode == HavenMode.Study && row.SpaceId == SpaceRegistry.StudySpaceId &&
            route.ExpectedSpaceId == SpaceRegistry.StudySpaceId &&
            row is { Kind: ConversationKind.QuickChat, ContainerId: null, LessonId: null } or
                { Kind: ConversationKind.LessonChat, ContainerId: not null, LessonId: not null };
        var supported = study || row is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat } or
            { Mode: HavenMode.Tasks, Kind: ConversationKind.Task, SpaceId: not null };
        if (row.Id != route.ConversationId || !supported
            || row.IsTemporary || row.IsArchived || route.ExpectedSpaceId is { } expected && row.SpaceId != expected)
            throw new SavedConversationUnavailable("The saved target is not an available Chat in this Space.");
        if (study)
        {
            try
            {
                var authority = await ReadStudyAuthorityAsync(token);
                if (row.ContainerId is { } subjectId && row.LessonId is { } lessonId)
                {
                    var subjects = _services.GetRequiredService<IContainerRepository>();
                    if (!(await subjects.GetByModeAsync(HavenMode.Study, token)).Any(item => item.Id == subjectId && !item.IsArchived) ||
                        !(await subjects.GetLessonsAsync(subjectId, token)).Any(item => item.Id == lessonId && item.SubjectId == subjectId))
                        throw new SavedConversationUnavailable("The saved Study subject or topic is unavailable.");
                }
                await DemandStudyAuthorityAsync(authority, token);
            }
            catch (SpacesWorkspaceActionRefusal)
            {
                throw new SavedConversationUnavailable("Reopen Study from the current profile.");
            }
            return;
        }
        if (row.SpaceId is { } spaceId)
        {
            var space = await _services.GetRequiredService<SpaceRegistry>().GetAsync(spaceId, token);
            if (space is null || space.IsArchived)
                throw new SavedConversationUnavailable("The saved Chat's Space is unavailable.");
        }
    }

    private void ObserveConversationRoute(NewChatPage chat)
    {
        if (_conversationRouteHandlers.ContainsKey(chat)) return;
        var observedTitle = chat.CurrentConversation.Title;
        chat.UseHostModelPicker();
        EventHandler handler = (_, _) =>
        {
            bool refreshSavedHistory;
            lock (_gate)
            {
                if (_closing || !_published || _publishedChatRoute is not { } current || !ReferenceEquals(current.Page, chat)) return;
                // CurrentConversation is a plain immutable domain record. The exact
                // page callback can update its route without reading native controls.
                var address = ConversationAddress(chat);
                var title = chat.CurrentConversation.Title;
                refreshSavedHistory = chat.HasSavedConversationRoute && (current.Address != address || observedTitle != title);
                observedTitle = title;
                _publishedChatRoute = new(chat, address);
                _address = address;
            }
            PublishStateChanged();
            if (refreshSavedHistory) ObserveSpacesConversationRefresh();
        };
        EventHandler model = (_, _) =>
        {
            lock (_gate)
            {
                if (_closing || !_published || _token.IsCancellationRequested ||
                    _publishedChatRoute is not { } current || !ReferenceEquals(current.Page, chat) ||
                    !ReferenceEquals(_chatPage, chat)) return;
            }
            // Model publication does not reread history, alter the address, or replace
            // the mounted page. The existing native session drives the shared top bar.
            PublishStateChanged();
        };
        _conversationRouteHandlers.Add(chat, (handler, model));
        chat.ConversationStateChanged += handler;
        chat.ModelChanged += model;
    }

    private void UnobserveConversationRoute(NewChatPage chat)
    {
        if (_conversationRouteHandlers.Remove(chat, out var handlers))
        {
            chat.ConversationStateChanged -= handlers.Route;
            chat.ModelChanged -= handlers.Model;
        }
    }
}
