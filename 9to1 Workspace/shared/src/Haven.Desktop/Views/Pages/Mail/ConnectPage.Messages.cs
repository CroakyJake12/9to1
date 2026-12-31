using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Mail;

public sealed partial class ConnectPage
{
    private readonly Dictionary<(Guid Account, string Room), string> _chatDrafts = [];
    private readonly HashSet<(Guid Account, string Room)> _unconfirmed = [];
    private IReadOnlyList<TeamsConversation> _rooms = [];
    private TeamsTranscript? _chat;
    private MailAccount? _chatAccount;
    private bool _chatReview, _participants, _chatDisconnected;
    private string _chatStatus = "";
    private string ChatHeading => _chatAccount?.Address ?? "Messages";
    private (Guid, string) ChatKey => (_chat!.Room.AccountId, _chat.Room.Id);

    private void SetChatDraft(string text)
    {
        if (_chat is null || !_messages || _chatReview || _unconfirmed.Contains(ChatKey)) return;
        _chatDrafts[ChatKey] = text;
    }

    private bool HasChatAccounts => _teams is not null &&
        _mail.Accounts.Any(account => account.Provider == CalendarProviderKind.Microsoft);

    private void PublishChat(bool visible, bool sidebar)
    {
        var accounts = _mail.Accounts.Where(a => a.Provider == CalendarProviderKind.Microsoft).ToArray();
        if (_chatAccount is not null && !accounts.Contains(_chatAccount))
        {
            _chatAccount = null;
            _rooms = [];
            _chat = null;
            _chatReview = false;
        }
        var available = _teams is not null && accounts.Length > 0;
        var uncertain = _chat is not null && _unconfirmed.Contains(ChatKey);
        var text = _chat is null ? "" : _chatDrafts.GetValueOrDefault(ChatKey, "");
        _data.Set("Chat", visible);
        _data.Set("ChatStatus", _chatAccount is null
            ? "Choose a Microsoft work or school account in Conversations to open Teams." : _chatStatus);
        _data.Set("ChatNavStatus", sidebar && !visible);
        _data.Set("ChatMainRefresh", !sidebar && _chatAccount is not null);
        SetRows("ChatAccounts", available ? accounts.Select(a => Item(a.AccountId.ToString(),
            Choice(_chatAccount == a, a.Address))).ToArray() : Array.Empty<Row>());
        SetRows("Rooms", _rooms.Select(room => Item(room.Id, Choice(room.Id == _chat?.Room.Id,
            $"{(room.Direct ? "Direct" : "Group")}  ·  {room.Title}"))).ToArray());
        _data.Set("ChatRefresh", _chatAccount is not null);
        _data.Set("HasRoom", _chat is not null);
        _data.Set("RoomTitle", _chat?.Room.Title ?? "");
        _data.Set("Participants", _chat is null ? "" : string.Join("\n", _chat.Room.Members.Select(p => p.Label)));
        _data.Set("ShowParticipants", _participants || _chatReview);
        _data.Set("Roster", $"Teams  ·  {_chat?.Room.Members.Count ?? 0} participants");
        if (_postOwner != _chat || _data.Get("Posts") is null)
        {
            _postOwner = _chat;
            _data.Set("Posts", _chat?.Posts.Select(p => new Row
            {
                ["Key"] = p.Id,
                ["By"] = $"{p.Author}  ·  {p.Timestamp.LocalDateTime:g}" + (p.Edited ? "  ·  Edited" : ""),
                ["Content"] = (p.Html ? _sanitizer.ToPlainText(p.Body) : p.Body)
                    + (p.Attachments.Count == 0 ? "" : "\nFiles  " + string.Join(", ", p.Attachments))
                    + (p.Reactions.Count == 0 ? "" : "\nReactions  " + string.Join(", ", p.Reactions))
            }).Reverse().ToArray() ?? []);
        }
        _data.Set("ChatDraft", text);
        _data.Set("ChatEdit", !_chatReview && !uncertain && (_chat?.CanPost == true || text.Length > 0));
        _data.Set("ChatReview", _chatReview);
        _data.Set("ChatSend", !_chatDisconnected && _chat?.CanPost == true && !uncertain && text.Trim().Length > 0);
        _data.Set("ChatClear", text.Length > 0 && !_chatReview);
        _data.Set("ChatUncertain", uncertain);
    }

    private async Task ChatActionAsync(string command, string key, CancellationToken token)
    {
        if (!_messages || _teams is null) return;
        try
        {
            switch (command)
            {
                case "ChatAccount":
                    _chatAccount = _mail.Accounts.FirstOrDefault(a => a.Provider == CalendarProviderKind.Microsoft
                        && a.AccountId.ToString() == key);
                    _chat = null;
                    _rooms = [];
                    _chatReview = false;
                    goto case "ChatRefresh";
                case "ChatRefresh":
                    if (_chatAccount is null) return;
                    _chatStatus = "Checking Teams access…";
                    Publish();
                    var result = await _teams.ListAsync(_chatAccount.AccountId, token);
                    _rooms = result.Rooms;
                    _chatStatus = _rooms.Count == 0 ? "No Teams conversations were found."
                        : result.More ? "Showing 50 recent chats." : "Choose a conversation.";
                    if (_chat is not null)
                    {
                        if (_rooms.FirstOrDefault(r => r.Id == _chat.Room.Id) is { } active)
                            await OpenRoomAsync(active, token);
                        else _chat = null;
                    }
                    break;
                case "Room":
                    if (_rooms.FirstOrDefault(candidate => candidate.Id == key) is { } room)
                        await OpenRoomAsync(room, token);
                    break;
                case "Participants": _participants = !_participants; break;
                case "ReviewChat":
                    if (_chat?.CanPost == true && !_chatDisconnected && !_unconfirmed.Contains(ChatKey))
                        _chatReview = true;
                    break;
                case "EditChat": _chatReview = false; break;
                case "ClearChat":
                    if (_chat is null) return;
                    _chatDrafts.Remove(ChatKey);
                    _unconfirmed.Remove(ChatKey);
                    _chatReview = false;
                    break;
                case "SendChat":
                    if (!_chatReview || _chat?.CanPost != true || _chatDisconnected || _unconfirmed.Contains(ChatKey)
                        || !_chatDrafts.TryGetValue(ChatKey, out var reviewed)) return;
                    _chatReview = false;
                    _chatStatus = "Sending to Teams…";
                    Publish();
                    var selected = _chat.Room;
                    await _teams.PostAsync(selected, reviewed, token);
                    _chatDrafts.Remove(ChatKey);
                    try
                    {
                        await OpenRoomAsync(selected, token);
                        _chatStatus = "Accepted by Teams. " + _chatStatus;
                    }
                    catch (Exception)
                    {
                        _chatDisconnected = true;
                        _chatStatus = "Accepted by Teams. Refresh to see the latest messages.";
                    }
                    break;
            }
        }
        catch (MailProviderException ex) when (ex.FailureKind == MailFailureKind.SendUnconfirmed && _chat is not null)
        {
            _unconfirmed.Add(ChatKey);
            _chatStatus = "Send unconfirmed. Refresh and check Teams before starting another message.";
            await NotifyUnconfirmedAsync();
        }
        catch (Exception ex)
        {
            _chatDisconnected = true;
            _chatReview = false;
            _chatStatus = ex switch
            {
                MailProviderException { FailureKind: MailFailureKind.PermissionDenied } =>
                    "This account hasn’t granted Teams chat access. Mail permissions are separate.",
                MailProviderException { FailureKind: MailFailureKind.NotConnected or MailFailureKind.ReconnectRequired } =>
                    "Teams is disconnected. Reconnect the work or school account in Settings.",
                MailProviderException { FailureKind: MailFailureKind.InvalidRequest } =>
                    "Check the conversation and its participants again before sending.",
                _ => "Teams is unavailable. Refresh to reconnect."
            };
            if (ex is MailProviderException { FailureKind: MailFailureKind.PermissionDenied
                or MailFailureKind.NotConnected or MailFailureKind.ReconnectRequired })
            {
                _chat = null;
                _rooms = [];
            }
        }
    }

    private async Task OpenRoomAsync(TeamsConversation room, CancellationToken token)
    {
        _chatReview = _participants = false;
        _chatStatus = "Opening conversation…";
        Publish();
        _chat = await _teams!.ReadAsync(room, token);
        _chatDisconnected = false;
        HideCompactNav();
        _chatStatus = _chat.Posts.Count == 0 ? "No messages in this conversation."
            : _chat.HasOlder ? "Latest 50 messages, newest first." : "Newest messages first.";
        if (!_chat.CanPost) _chatStatus += " This chat is read-only.";
    }

    private async Task NotifyUnconfirmedAsync()
    {
        if (_notices is null) return;
        var now = DateTimeOffset.UtcNow;
        try
        {
            await _notices.PublishAsync(new Haven.Core.HavenNotification(Guid.NewGuid(), HavenNotificationKind.UserActionRequired,
                HavenNotificationPriority.Warning, "connect", "Connect", "Check message status",
                "A provider did not confirm submission. Review the message in Connect before trying again.",
                false, false, false, true, null, new HavenNavigationTarget(), [], now, now), _lifetime.Token);
        }
        catch (Exception) { _notice = "Send still unconfirmed. The notification could not be saved."; }
    }
}
