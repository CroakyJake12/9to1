using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Shell.NativePresentation;

internal sealed record NativeChatSidebarOrganisationRequest(
    Conversation Expected, SavedConversationOrganisationAction Action, string? Title);

internal delegate Task<SavedConversationOrganisationResult> NativeChatSidebarOrganisationOwner(
    NativeChatSidebarOrganisationRequest request,
    Func<CancellationToken, Task<bool>> isStillAdmitted, CancellationToken cancellationToken);

internal sealed partial class NativeChatSidebar
{
    private sealed record OrganisationRow(Conversation Expected, HavenMode Mode, Guid? SpaceId,
        long ScopeRevision, long RefreshGeneration, long? RegisteredSpaceRevision);

    private NativeChatSidebarOrganisationOwner? _organisationOwner;
    private readonly HashSet<Guid> _organising = [];
    private readonly HashSet<Guid> _openingRows = [];

    // The existing fully composed shell binds its one actual owner before
    // mounting the Native sidebar; no constructor/API replacement or fallback.
    internal void BindOrganisationOwner(NativeChatSidebarOrganisationOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_disposed || _organisationOwner is not null)
            throw new InvalidOperationException("The Native Chat sidebar organisation owner is already bound or retired.");
        _organisationOwner = owner;
    }

    private OrganisationRow? CaptureOrganisationRow(Conversation chat)
    {
        if (_disposed || _organisationOwner is null || _publishedGeneration != _refreshGeneration ||
            (_currentMode == HavenMode.Chat && !_scopeReady) || chat.Mode != _currentMode ||
            chat.SpaceId != CurrentSpaceId || chat.IsTemporary || chat.IsArchived || chat.Kind == ConversationKind.Call ||
            !_conversationRows.Contains(chat) || _openingRows.Contains(chat.Id))
        {
            _scene.SetStatus("This saved chat or its current history is unavailable. Refresh before changing it.");
            return null;
        }
        if (chat.SpaceId is null)
        {
            _scene.SetStatus("This unassigned chat's ordinary ownership cannot be confirmed. No saved data was changed.");
            return null;
        }
        var registered = CurrentSpaceId is { } id ? _spaceRows.FirstOrDefault(space => space.Id == id) : null;
        if (CurrentSpaceId is not null && (registered is null || registered.IsArchived))
        {
            _scene.SetStatus("This Space is no longer available.");
            return null;
        }
        return new(chat, _currentMode, CurrentSpaceId, _scopeRevision, _refreshGeneration, registered?.Revision);
    }

    private bool SameOrganisationScope(OrganisationRow row) =>
        !_disposed && _scopeRevision == row.ScopeRevision && _currentMode == row.Mode &&
        CurrentSpaceId == row.SpaceId && _refreshGeneration == row.RefreshGeneration &&
        _publishedGeneration == row.RefreshGeneration && (_currentMode != HavenMode.Chat || _scopeReady);

    private async Task<bool> IsOrganisationRowCurrentAsync(OrganisationRow row, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SameOrganisationScope(row) || !_conversationRows.Contains(row.Expected)) return false;

        // Observe the actual registered selection and active revision, not a
        // copied sidebar label. SQLite independently CAS-checks the exact row
        // including Space membership; this is not a cross-store lock.
        if (row.Mode == HavenMode.Chat && _spaces is { } registry)
        {
            if (await registry.GetCurrentSpaceIdAsync(token) != row.SpaceId) return false;
            if (row.SpaceId is { } id)
            {
                var registered = await registry.ReadExistingAsync(id, token);
                if (registered is null || registered.IsArchived || registered.Revision != row.RegisteredSpaceRevision)
                    return false;
            }
        }
        return SameOrganisationScope(row) && _conversationRows.Contains(row.Expected);
    }

    private async Task OpenObservedConversationAsync(Conversation chat, Func<bool>? stillSelected = null)
    {
        if (_organising.Contains(chat.Id) || !_openingRows.Add(chat.Id))
            throw new InvalidOperationException("Wait for the current saved chat action to finish before opening it.");
        var generation = _refreshGeneration;
        var mode = _currentMode;
        var space = CurrentSpaceId;
        bool Current() => !_disposed && _refreshGeneration == generation && _currentMode == mode &&
            CurrentSpaceId == space && (stillSelected?.Invoke() ?? true);
        try
        {
            await _stateStore.MarkReadAsync(chat.Id, DateTimeOffset.UtcNow, _lifetime.Token);
            if (!Current()) return;
            await _openConversation(chat);
            if (!Current()) return;
            _activeConversationId = chat.Id;
            _activeGroupId = chat.ContainerId;
        }
        finally { _openingRows.Remove(chat.Id); }
    }

    private void ShowRenameOrganisationPrompt(Conversation chat)
    {
        if (CaptureOrganisationRow(chat) is not { } row) return;
        _scene.ShowTextPrompt("Rename chat", row.Expected.Title, "Save",
            title => OrganiseObservedRowAsync(row, SavedConversationOrganisationAction.Rename, title));
    }

    private Task ArchiveObservedConversationAsync(Conversation chat) =>
        CaptureOrganisationRow(chat) is { } row
            ? OrganiseObservedRowAsync(row, SavedConversationOrganisationAction.Archive, null)
            : Task.CompletedTask;

    private void ShowDeleteOrganisationPrompt(Conversation chat)
    {
        if (CaptureOrganisationRow(chat) is not { } row) return;
        // Exact original title and permanence retained through confirmation.
        _scene.ShowChoices("Delete chat",
        [
            ($"Delete \"{row.Expected.Title}\" permanently",
                () => _ = OrganiseObservedRowAsync(row, SavedConversationOrganisationAction.Delete, null))
        ]);
    }

    private async Task OrganiseObservedRowAsync(OrganisationRow row, SavedConversationOrganisationAction action, string? title)
    {
        if (_disposed) return;
        var owner = _organisationOwner;
        if (owner is null || !_organising.Add(row.Expected.Id))
        {
            _scene.SetStatus("The current conversation action is unavailable or still running.");
            return;
        }

        try
        {
            var token = _lifetime.Token;
            if (!await IsOrganisationRowCurrentAsync(row, token))
            {
                if (!_disposed) _scene.SetStatus("This chat changed before the action. Refresh and try again.");
                return;
            }

            var receipt = await owner(new(row.Expected, action, title),
                caller => IsOrganisationRowCurrentAsync(row, caller), token);

            if (_disposed) return;
            // Never start a new chat based on an old sidebar ID. Its actual
            // mounted owner consumes archive/delete and updates its own route.
            if (receipt.Applied && action != SavedConversationOrganisationAction.Rename &&
                SameOrganisationScope(row) && _activeConversationId == row.Expected.Id)
                _activeConversationId = null;
            await RefreshAsync();
            if (!_disposed) _scene.SetStatus(receipt.Message);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or
            IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            if (!_disposed) _scene.SetStatus(exception.Message);
        }
        finally { _organising.Remove(row.Expected.Id); }
    }
}
