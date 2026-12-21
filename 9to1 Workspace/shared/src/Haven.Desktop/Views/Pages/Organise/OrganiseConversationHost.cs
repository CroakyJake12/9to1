using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Organise;

/// <summary>Production Organise embedded-conversation surface. Every selected account,
/// attached item, move/rename proposal, calendar change, message draft and search-result
/// selection is owned by the canonical IOrganiseContextService through
/// V10OrganiseContextService. This host never sends a message, applies a move/calendar
/// change or writes project/library files.</summary>
internal sealed class OrganiseConversationHost : UserControl
{
    private readonly V10OrganiseContextService? _service;
    private readonly TextBox _conversation = new() { PlaceholderText = "Conversation identity", Text = "organise-conv-1" };
    private readonly TextBox _accountId = new() { PlaceholderText = "Account identity", Text = "acct-synthetic-1" };
    private readonly TextBox _accountLabel = new() { PlaceholderText = "Account label", Text = "Synthetic account" };
    private readonly TextBox _app = new() { PlaceholderText = "App (files, connect, planner, automations)", Text = "files" };
    private readonly TextBox _status = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };
    private readonly TextBox _itemId = new() { Text = "item-1" };
    private readonly TextBox _itemKind = new() { Text = "file" };
    private readonly TextBox _itemTitle = new() { Text = "Synthetic item" };
    private readonly TextBox _moveId = new() { Text = "move-1" };
    private readonly TextBox _moveItemId = new() { Text = "item-1" };
    private readonly TextBox _moveKind = new() { Text = "move" };
    private readonly TextBox _moveOriginal = new() { Text = "Inbox/Synthetic item" };
    private readonly TextBox _moveDestination = new() { Text = "Archive/Synthetic item" };
    private readonly TextBox _calendarId = new() { Text = "calendar-1" };
    private readonly TextBox _eventId = new() { Text = "event-1" };
    private readonly TextBox _eventTitle = new() { Text = "Synthetic event" };
    private readonly TextBox _originalDate = new() { Text = "2026-12-22" };
    private readonly TextBox _originalTime = new() { Text = "09:00" };
    private readonly TextBox _originalTimezone = new() { Text = "Europe/London" };
    private readonly TextBox _newDate = new() { Text = "2026-12-23" };
    private readonly TextBox _newTime = new() { Text = "10:00" };
    private readonly TextBox _newTimezone = new() { Text = "Europe/London" };
    private readonly TextBox _draftId = new() { Text = "draft-1" };
    private readonly TextBox _actionId = new() { Text = "action-1" };
    private readonly TextBox _recipients = new() { Text = "synthetic@example.invalid" };
    private readonly TextBox _subject = new() { Text = "Synthetic draft" };
    private readonly TextBox _body = new() { Text = "Synthetic body; draft only." };
    private readonly TextBox _resultId = new() { Text = "result-1" };
    private readonly TextBox _searchSourceApp = new() { Text = "files" };
    private readonly TextBox _searchTitle = new() { Text = "Synthetic search result" };
    private readonly TextBox _searchSnippet = new() { Text = "Synthetic snippet" };
    private readonly TextBlock _summary = new() { Text = "No Organise conversation opened.", TextWrapping = TextWrapping.Wrap };

    public OrganiseConversationHost(V10OrganiseContextService? service)
    {
        _service = service;
        Content = Build();
    }

    public void SetActiveApp(string app)
    {
        if (!string.IsNullOrWhiteSpace(app)) _app.Text = app.ToLowerInvariant();
    }

    private Control Build()
    {
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        stack.Children.Add(new TextBlock { Text = "Organise embedded conversation", FontSize = 16, FontWeight = FontWeight.Bold });
        stack.Children.Add(new TextBlock { Text = "Files, Connect, Planner and Automations attach a selected account/items and review proposed changes. No message is sent and no move, calendar change or file is applied.", TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.75 });
        stack.Children.Add(Row("Embedded conversation", _conversation));
        stack.Children.Add(Row("App", _app));
        stack.Children.Add(Row("Account identity", _accountId));
        stack.Children.Add(Row("Account label", _accountLabel));
        stack.Children.Add(Button("Start conversation", StartAsync));
        stack.Children.Add(Separator());
        stack.Children.Add(Section("Attach item", "item-1", "Item identity", _itemId, "Kind", _itemKind, "Title", _itemTitle, Button("Attach item", AttachAsync)));
        stack.Children.Add(Section("Propose move or rename", "move-1", "Proposal identity", _moveId, "Item identity", _moveItemId, "Kind (move/rename)", _moveKind, "Original", _moveOriginal, "Destination", _moveDestination, Button("Propose move or rename", ProposeMoveAsync)));
        stack.Children.Add(Section("Propose calendar change", "calendar-1", "Proposal identity", _calendarId, "Event identity", _eventId, "Event title", _eventTitle, "Original date", _originalDate, "Original time", _originalTime, "Original timezone (IANA)", _originalTimezone, "New date", _newDate, "New time", _newTime, "New timezone (IANA)", _newTimezone, Button("Propose calendar change", ProposeCalendarAsync)));
        stack.Children.Add(Section("Message draft (never sent)", "draft-1", "Draft identity", _draftId, "Action identity", _actionId, "Recipients (separated by ;)", _recipients, "Subject", _subject, "Body", _body, Button("Open message draft", OpenMessageAsync), Button("Update message draft", UpdateMessageAsync)));
        stack.Children.Add(Section("Select search result", "result-1", "Result identity", _resultId, "Source app", _searchSourceApp, "Result title", _searchTitle, "Snippet", _searchSnippet, Button("Open actual item", SelectSearchAsync)));
        stack.Children.Add(_summary);
        stack.Children.Add(_status);
        var scroll = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1F1F24")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3A3A44")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = scroll
        };
    }

    private static Control Row(string label, Control control)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11, Opacity = 0.75 });
        panel.Children.Add(control);
        return panel;
    }

    private static Control Section(string title, string secondary, params object[] parts)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold });
        for (var i = 0; i < parts.Length;)
        {
            if (parts[i] is string label && i + 1 < parts.Length && parts[i + 1] is Control control)
            {
                panel.Children.Add(Row(label, control));
                i += 2;
                continue;
            }
            if (parts[i] is Control single) panel.Children.Add(single);
            i++;
        }
        return new Border { Child = panel };
    }

    private static Control Separator() => new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#3A3A44")), Margin = new Thickness(0, 4) };

    private static Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => await action();
        return button;
    }

    private async Task Run(string operation, Func<Task<string>> call)
    {
        if (_service is null) { _status.Text = operation + " unavailable: canonical Organise service is not bound."; return; }
        try
        {
            var message = await call();
            _summary.Text = operation + ": " + message;
            _status.Text = operation + " completed.";
        }
        catch (Exception exception)
        {
            _status.Text = operation + " could not complete: " + exception.Message;
        }
    }

    private Task StartAsync() => Run("Start conversation", async () =>
    {
        var view = await _service!.StartConversationAsync(new OrganiseConversationStartRequest(
            Required(_conversation), Required(_app), Required(_accountId), Required(_accountLabel),
            [new OrganiseContextItem(Required(_itemId), Kind(_itemKind), Required(_itemTitle), "rev-1", Required(_app))]));
        return Describe(view);
    });

    private Task AttachAsync() => Run("Attach item", async () =>
    {
        var view = await _service!.AttachItemsAsync(Required(_conversation),
            [new OrganiseContextItem(Required(_itemId), Kind(_itemKind), Required(_itemTitle), "rev-1", Required(_app))]);
        return Describe(view);
    });

    private Task ProposeMoveAsync() => Run("Propose move or rename", async () =>
    {
        var view = await _service!.ProposeMoveOrRenameAsync(Required(_conversation),
            new OrganiseMoveRenameProposalRequest(Required(_moveId), Required(_moveItemId), Kind(_moveKind),
                Required(_moveOriginal), Required(_moveDestination)));
        return view.Message;
    });

    private Task ProposeCalendarAsync() => Run("Propose calendar change", async () =>
    {
        var view = await _service!.ProposeCalendarChangeAsync(Required(_conversation),
            new OrganiseCalendarChangeRequest(Required(_calendarId), Required(_eventId), Required(_eventTitle),
                Required(_originalDate), Required(_originalTime), Required(_originalTimezone),
                Required(_newDate), Required(_newTime), Required(_newTimezone)));
        return view.Message;
    });

    private Task OpenMessageAsync() => Run("Open message draft", async () =>
    {
        var view = await _service!.OpenMessageDraftAsync(Required(_conversation),
            new OrganiseMessageDraftRequest(Required(_draftId), Required(_actionId), Recipients(), Required(_subject), _body.Text ?? string.Empty));
        return view.Message;
    });

    private Task UpdateMessageAsync() => Run("Update message draft", async () =>
    {
        var view = await _service!.UpdateMessageDraftAsync(Required(_conversation), Required(_draftId),
            new OrganiseMessageDraftUpdate(Recipients(), Required(_subject), _body.Text ?? string.Empty));
        return view.Message;
    });

    private Task SelectSearchAsync() => Run("Select search result", async () =>
    {
        var app = Required(_searchSourceApp);
        var view = await _service!.SelectSearchResultAsync(Required(_conversation),
            new OrganiseSearchResultSelection(Required(_resultId), app,
                new ResourceRef(Required(_resultId), app, app), "rev-1", Required(_searchTitle), _searchSnippet.Text ?? string.Empty));
        return view.Message;
    });

    private List<string> Recipients() => _recipients.Text?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];
    private static string Required(TextBox input) => (input.Text ?? string.Empty).Trim();
    private static string Kind(TextBox input)
    {
        var value = Required(input).ToLowerInvariant();
        return value.Length == 0 ? "file" : value;
    }

    private static string Describe(OrganiseConversationView view) =>
        $"{view.Message} Account: {view.Account.AccountLabel}. Items: {view.SelectedItems.Count}. Moves/renames: {view.ProposedMovesRenames.Count}. Calendar changes: {view.CalendarChanges.Count}. Message drafts: {view.MessageDrafts.Count}. Search selections: {view.SearchSelections.Count}.";
}
