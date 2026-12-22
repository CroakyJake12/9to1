using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Organise;

/// <summary>Renders the authored <c>OrganiseConversation.cui</c> through the real CUI
/// scene host. Every account, attached item, proposal, draft and search selection is owned
/// by canonical IOrganiseContextService via V10OrganiseContextService; this view only
/// projects canonical state and dispatches actions.</summary>
internal sealed class OrganiseConversationCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10OrganiseContextService? _service;
    private readonly CuiSceneHost _host;
    private readonly ObservableCollection<OrganiseItemRow> _items = [];
    private readonly ObservableCollection<OrganiseMoveRow> _moves = [];
    private readonly ObservableCollection<OrganiseCalendarRow> _calendars = [];
    private bool _disposed, _panelOpen = true;
    private string _conversationId = string.Empty, _accountLine = string.Empty, _appLine = string.Empty, _message = "No Organise conversation opened.", _status = "Synthetic-only Organise conversation. Nothing is sent or applied.";
    private string _conversation = "organise-conv-1", _app = "files", _accountId = "acct-synthetic-1", _accountLabel = "Synthetic account";
    private string _itemId = "item-1", _itemKind = "file", _itemTitle = "Synthetic item";
    private string _moveId = "move-1", _moveItemId = "item-1", _moveKind = "move", _moveOriginal = "Inbox/Synthetic item", _moveDestination = "Archive/Synthetic item";
    private string _calendarId = "calendar-1", _eventId = "event-1", _eventTitle = "Synthetic event", _originalDate = "2026-12-22", _originalTime = "09:00", _originalTimezone = "Europe/London", _newDate = "2026-12-23", _newTime = "10:00", _newTimezone = "Europe/London";
    private string _draftId = "draft-1", _actionId = "action-1", _recipients = "synthetic@example.invalid", _subject = "Synthetic draft", _body = "Synthetic body; draft only.", _draftState = string.Empty;
    private string _resultId = "result-1", _searchSourceApp = "files", _searchTitle = "Synthetic search result", _searchSnippet = "Synthetic snippet", _searchState = string.Empty, _searchIdentity = string.Empty;

    public OrganiseConversationCuiView(V10OrganiseContextService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(OrganiseConversationCuiView).Assembly.GetManifestResourceStream(
                "Haven.Desktop.Organise.Conversation.cui")
                ?? throw new InvalidDataException("The authored Organise conversation CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "OrganiseConversation.cui");
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await _host.ShowAsync(new CuiNativeScene("organise.conversation", "Organise conversation", "Organise",
                    document, this, this, ChatComposerReadiness.Instance));
                if (_service is not null && StartConversationId.Length > 0)
                {
                    try { Apply(await _service.OpenConversationAsync(StartConversationId)); }
                    catch (Exception) { /* no persisted conversation yet: keep the start form */ }
                }
            });
        }
        catch (Exception exception)
        {
            _status = "Could not open Organise conversation: " + exception.Message;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    private string ConversationId => _conversationId;
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string Title => "Organise embedded conversation";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool ShowStart => !HasConversation;
    public bool HasConversation => _conversationId.Length > 0;
    public string AccountLine { get => _accountLine; private set { _accountLine = value; Notify(); } }
    public string AppLine { get => _appLine; private set { _appLine = value; Notify(); } }
    public string Message { get => _message; private set { _message = value; Notify(); } }
    public bool HasItems => _items.Count > 0;
    public IReadOnlyList<OrganiseItemRow> Items => _items;
    public bool CanStart => _service is not null && _conversation.Length > 0 && _accountId.Length > 0;
    public bool CanAttach => _service is not null && HasConversation;
    public bool CanProposeMove => _service is not null && HasConversation;
    public bool CanProposeCalendar => _service is not null && HasConversation;
    public bool CanOpenMessage => _service is not null && HasConversation;
    public bool CanUpdateMessage => _service is not null && HasConversation;
    public bool CanSelectResult => _service is not null && HasConversation;
    public IReadOnlyList<OrganiseMoveRow> MoveProposals => _moves;
    public IReadOnlyList<OrganiseCalendarRow> CalendarChanges => _calendars;
    public string MessageDraftState { get => _draftState; private set { _draftState = value; Notify(); } }
    public string SearchState { get => _searchState; private set { _searchState = value; Notify(); } }
    public string SearchIdentity { get => _searchIdentity; private set { _searchIdentity = value; Notify(); } }

    public string StartConversationId { get => _conversation; set { _conversation = value; Notify(); } }
    public string StartAccountId { get => _accountId; set { _accountId = value; Notify(); } }
    public string StartAccountLabel { get => _accountLabel; set { _accountLabel = value; Notify(); } }
    public string AttachItemId { get => _itemId; set { _itemId = value; Notify(); } }
    public string AttachKind { get => _itemKind; set { _itemKind = value; Notify(); } }
    public string AttachTitle { get => _itemTitle; set { _itemTitle = value; Notify(); } }
    public string ProposalId { get => _moveId; set { _moveId = value; Notify(); } }
    public string MoveItemId { get => _moveItemId; set { _moveItemId = value; Notify(); } }
    public string ChangeKind { get => _moveKind; set { _moveKind = value; Notify(); } }
    public string Original { get => _moveOriginal; set { _moveOriginal = value; Notify(); } }
    public string Destination { get => _moveDestination; set { _moveDestination = value; Notify(); } }
    public string CalendarProposalId { get => _calendarId; set { _calendarId = value; Notify(); } }
    public string CalendarEventId { get => _eventId; set { _eventId = value; Notify(); } }
    public string CalendarEventTitle { get => _eventTitle; set { _eventTitle = value; Notify(); } }
    public string OriginalDate { get => _originalDate; set { _originalDate = value; Notify(); } }
    public string OriginalTime { get => _originalTime; set { _originalTime = value; Notify(); } }
    public string OriginalTimezone { get => _originalTimezone; set { _originalTimezone = value; Notify(); } }
    public string NewDate { get => _newDate; set { _newDate = value; Notify(); } }
    public string NewTime { get => _newTime; set { _newTime = value; Notify(); } }
    public string NewTimezone { get => _newTimezone; set { _newTimezone = value; Notify(); } }
    public string MessageDraftId { get => _draftId; set { _draftId = value; Notify(); } }
    public string MessageActionId { get => _actionId; set { _actionId = value; Notify(); } }
    public string MessageRecipients { get => _recipients; set { _recipients = value; Notify(); } }
    public string MessageSubject { get => _subject; set { _subject = value; Notify(); } }
    public string MessageBody { get => _body; set { _body = value; Notify(); } }
    public string SearchResultId { get => _resultId; set { _resultId = value; Notify(); } }
    public string SearchSourceApp { get => _searchSourceApp; set { _searchSourceApp = value; Notify(); } }
    public string SearchTitle { get => _searchTitle; set { _searchTitle = value; Notify(); } }
    public string SearchSnippet { get => _searchSnippet; set { _searchSnippet = value; Notify(); } }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Organise.PanelOpen" => PanelOpen,
            "Organise.Title" => Title,
            "Organise.Status" => Status,
            "Organise.ShowStart" => ShowStart,
            "Organise.HasConversation" => HasConversation,
            "Organise.StartConversationId" => StartConversationId,
            "Organise.StartAccountId" => StartAccountId,
            "Organise.StartAccountLabel" => StartAccountLabel,
            "Organise.CanStart" => CanStart,
            "Organise.AccountLine" => AccountLine,
            "Organise.AppLine" => AppLine,
            "Organise.Message" => Message,
            "Organise.HasItems" => HasItems,
            "Organise.Items" => Items,
            "Organise.AttachItemId" => AttachItemId,
            "Organise.AttachKind" => AttachKind,
            "Organise.AttachTitle" => AttachTitle,
            "Organise.CanAttach" => CanAttach,
            "Organise.ProposalId" => ProposalId,
            "Organise.MoveItemId" => MoveItemId,
            "Organise.ChangeKind" => ChangeKind,
            "Organise.Original" => Original,
            "Organise.Destination" => Destination,
            "Organise.CanProposeMove" => CanProposeMove,
            "Organise.MoveProposals" => MoveProposals,
            "Organise.CalendarProposalId" => CalendarProposalId,
            "Organise.CalendarEventId" => CalendarEventId,
            "Organise.CalendarEventTitle" => CalendarEventTitle,
            "Organise.OriginalDate" => OriginalDate,
            "Organise.OriginalTime" => OriginalTime,
            "Organise.OriginalTimezone" => OriginalTimezone,
            "Organise.NewDate" => NewDate,
            "Organise.NewTime" => NewTime,
            "Organise.NewTimezone" => NewTimezone,
            "Organise.CanProposeCalendar" => CanProposeCalendar,
            "Organise.CalendarChanges" => CalendarChanges,
            "Organise.MessageDraftId" => MessageDraftId,
            "Organise.MessageActionId" => MessageActionId,
            "Organise.MessageRecipients" => MessageRecipients,
            "Organise.MessageSubject" => MessageSubject,
            "Organise.MessageBody" => MessageBody,
            "Organise.CanOpenMessage" => CanOpenMessage,
            "Organise.CanUpdateMessage" => CanUpdateMessage,
            "Organise.MessageDraftState" => MessageDraftState,
            "Organise.SearchResultId" => SearchResultId,
            "Organise.SearchSourceApp" => SearchSourceApp,
            "Organise.SearchTitle" => SearchTitle,
            "Organise.SearchSnippet" => SearchSnippet,
            "Organise.CanSelectResult" => CanSelectResult,
            "Organise.SearchState" => SearchState,
            "Organise.SearchIdentity" => SearchIdentity,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Organise.StartConversationId": StartConversationId = text; return true;
            case "Organise.StartAccountId": StartAccountId = text; return true;
            case "Organise.StartAccountLabel": StartAccountLabel = text; return true;
            case "Organise.AttachItemId": AttachItemId = text; return true;
            case "Organise.AttachKind": AttachKind = text; return true;
            case "Organise.AttachTitle": AttachTitle = text; return true;
            case "Organise.ProposalId": ProposalId = text; return true;
            case "Organise.MoveItemId": MoveItemId = text; return true;
            case "Organise.ChangeKind": ChangeKind = text; return true;
            case "Organise.Original": Original = text; return true;
            case "Organise.Destination": Destination = text; return true;
            case "Organise.CalendarProposalId": CalendarProposalId = text; return true;
            case "Organise.CalendarEventId": CalendarEventId = text; return true;
            case "Organise.CalendarEventTitle": CalendarEventTitle = text; return true;
            case "Organise.OriginalDate": OriginalDate = text; return true;
            case "Organise.OriginalTime": OriginalTime = text; return true;
            case "Organise.OriginalTimezone": OriginalTimezone = text; return true;
            case "Organise.NewDate": NewDate = text; return true;
            case "Organise.NewTime": NewTime = text; return true;
            case "Organise.NewTimezone": NewTimezone = text; return true;
            case "Organise.MessageDraftId": MessageDraftId = text; return true;
            case "Organise.MessageActionId": MessageActionId = text; return true;
            case "Organise.MessageRecipients": MessageRecipients = text; return true;
            case "Organise.MessageSubject": MessageSubject = text; return true;
            case "Organise.MessageBody": MessageBody = text; return true;
            case "Organise.SearchResultId": SearchResultId = text; return true;
            case "Organise.SearchSourceApp": SearchSourceApp = text; return true;
            case "Organise.SearchTitle": SearchTitle = text; return true;
            case "Organise.SearchSnippet": SearchSnippet = text; return true;
            default: return false;
        }
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "organise.toggle" or "organise.close" => true,
        "organise.start" => CanStart,
        "organise.attach" => CanAttach,
        "organise.propose-move" => CanProposeMove,
        "organise.propose-calendar" => CanProposeCalendar,
        "organise.open-message" or "organise.update-message" => CanOpenMessage,
        "organise.select-result" => CanSelectResult,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = (item, path) switch
        {
            (OrganiseItemRow row, "ItemId") => row.ItemId,
            (OrganiseItemRow row, "Title") => row.Title,
            (OrganiseItemRow row, "SourceIdentity") => row.SourceIdentity,
            (OrganiseMoveRow row, "ProposalId") => row.ProposalId,
            (OrganiseMoveRow row, "Title") => row.Title,
            (OrganiseMoveRow row, "ChangeLine") => row.ChangeLine,
            (OrganiseMoveRow row, "StateLine") => row.StateLine,
            (OrganiseCalendarRow row, "ProposalId") => row.ProposalId,
            (OrganiseCalendarRow row, "Title") => row.Title,
            (OrganiseCalendarRow row, "ChangeLine") => row.ChangeLine,
            (OrganiseCalendarRow row, "StateLine") => row.StateLine,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (_service is null)
        {
            Status = "Canonical Organise service is not bound.";
            return;
        }
        try
        {
            switch (command)
            {
                case "organise.toggle":
                    PanelOpen = !PanelOpen;
                    if (PanelOpen && !HasConversation && StartConversationId.Length > 0)
                    {
                        try { Apply(await _service.OpenConversationAsync(StartConversationId, cancellationToken)); }
                        catch (Exception) { /* no existing conversation yet: keep the start form */ }
                    }
                    else if (PanelOpen && HasConversation)
                        await RefreshAsync(cancellationToken);
                    Status = PanelOpen ? "Organise conversation open." : "Organise conversation closed.";
                    break;
                case "organise.close":
                    PanelOpen = false;
                    break;
                case "organise.start":
                    var started = await _service.StartConversationAsync(new OrganiseConversationStartRequest(
                        StartConversationId, App(), StartAccountId, StartAccountLabel,
                        [new OrganiseContextItem(AttachItemId, Kind(AttachKind), AttachTitle, "rev-1", App())]), cancellationToken);
                    Apply(started);
                    Status = "Start conversation completed.";
                    break;
                case "organise.attach":
                    var attached = await _service.AttachItemsAsync(ConversationId,
                        [new OrganiseContextItem(AttachItemId, Kind(AttachKind), AttachTitle, "rev-1", App())], cancellationToken);
                    Apply(attached);
                    Status = "Attach item completed.";
                    break;
                case "organise.propose-move":
                    var move = await _service.ProposeMoveOrRenameAsync(ConversationId,
                        new OrganiseMoveRenameProposalRequest(ProposalId, MoveItemId, Kind(ChangeKind), Original, Destination), cancellationToken);
                    Message = move.Message;
                    await RefreshAsync(cancellationToken);
                    Status = "Propose move or rename completed.";
                    break;
                case "organise.propose-calendar":
                    var calendar = await _service.ProposeCalendarChangeAsync(ConversationId,
                        new OrganiseCalendarChangeRequest(CalendarProposalId, CalendarEventId, CalendarEventTitle,
                            OriginalDate, OriginalTime, OriginalTimezone, NewDate, NewTime, NewTimezone), cancellationToken);
                    Message = calendar.Message;
                    await RefreshAsync(cancellationToken);
                    Status = "Propose calendar change completed.";
                    break;
                case "organise.open-message":
                    var opened = await _service.OpenMessageDraftAsync(ConversationId,
                        new OrganiseMessageDraftRequest(MessageDraftId, MessageActionId, Recipients(), MessageSubject, MessageBody), cancellationToken);
                    Message = opened.Message;
                    MessageDraftState = $"{opened.State} · editable: {opened.Editable} · sent: {opened.Sent} · draft: {opened.Message}";
                    await RefreshAsync(cancellationToken);
                    Status = "Open message draft completed.";
                    break;
                case "organise.update-message":
                    var updated = await _service.UpdateMessageDraftAsync(ConversationId, MessageDraftId,
                        new OrganiseMessageDraftUpdate(Recipients(), MessageSubject, MessageBody), cancellationToken);
                    Message = updated.Message;
                    MessageDraftState = $"{updated.State} · editable: {updated.Editable} · sent: {updated.Sent} · draft: {updated.Message}";
                    await RefreshAsync(cancellationToken);
                    Status = "Update message draft completed.";
                    break;
                case "organise.select-result":
                    var app = App(SearchSourceApp);
                    var selection = await _service.SelectSearchResultAsync(ConversationId,
                        new OrganiseSearchResultSelection(SearchResultId, app,
                            new ResourceRef(SearchResultId, app, app), "rev-1", SearchTitle, SearchSnippet), cancellationToken);
                    Message = selection.Message;
                    SearchState = $"{selection.Outcome} · opened: {selection.Opened} · retained: {selection.RetainedInTask} · {selection.Message}";
                    SearchIdentity = selection.SourceIdentity;
                    Status = selection.Opened ? "Select search result completed." : "Select search result could not complete: " + selection.Message;
                    await RefreshAsync(cancellationToken);
                    break;
            }
        }
        catch (Exception exception)
        {
            Status = command + " could not complete: " + exception.Message;
        }
        Notify();
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        if (_service is null || ConversationId.Length == 0) return;
        Apply(await _service.OpenConversationAsync(ConversationId, token));
    }

    private void Apply(OrganiseConversationView view)
    {
        _conversationId = view.ConversationId;
        _app = view.App;
        AccountLine = view.Account.AccountLabel + " · " + view.Account.AccountId;
        AppLine = view.AppLabel + " · " + view.Account.AccountLabel;
        Message = view.Message;
        _items.Clear();
        foreach (var item in view.SelectedItems)
            _items.Add(new OrganiseItemRow(item.ItemId, item.Title, $"{item.Kind} · {item.SourceIdentity}"));
        _moves.Clear();
        foreach (var move in view.ProposedMovesRenames)
            _moves.Add(new OrganiseMoveRow(move.ProposalId, move.ItemTitle,
                $"{move.ChangeKind}: {move.Original} → {move.Destination}", $"{move.State} · {move.Message}"));
        _calendars.Clear();
        foreach (var change in view.CalendarChanges)
            _calendars.Add(new OrganiseCalendarRow(change.ProposalId, change.EventTitle,
                $"{change.OriginalDate} {change.OriginalTime} {change.OriginalTimezone} → {change.NewDate} {change.NewTime} {change.NewTimezone}",
                $"{change.State} · {change.Message}"));
        if (view.MessageDrafts.Count > 0)
        {
            var draft = view.MessageDrafts[0];
            MessageDraftState = $"{draft.State} · editable: {draft.Editable} · sent: {draft.Sent} · draft: {draft.Message}";
        }
        if (view.SearchSelections.Count > 0)
        {
            var selection = view.SearchSelections[0];
            SearchState = $"{selection.Outcome} · opened: {selection.Opened} · retained: {selection.RetainedInTask} · {selection.Message}";
            SearchIdentity = selection.SourceIdentity;
        }
        Notify();
    }

    private string App(string? fallback = null) =>
        (fallback ?? _app).Trim().ToLowerInvariant() is { Length: > 0 } value ? value : "files";
    private List<string> Recipients() => MessageRecipients.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    private static string Kind(string input) => input.Trim().ToLowerInvariant() is { Length: > 0 } value ? value : "file";
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}

public sealed record OrganiseItemRow(string ItemId, string Title, string SourceIdentity);
public sealed record OrganiseMoveRow(string ProposalId, string Title, string ChangeLine, string StateLine);
public sealed record OrganiseCalendarRow(string ProposalId, string Title, string ChangeLine, string StateLine);
