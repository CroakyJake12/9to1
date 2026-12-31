using System.ComponentModel;
using System.IO;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using HavenOS.Mail.Services;
using Microsoft.Extensions.DependencyInjection;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Mail;

/// <summary>One Connect scene. The shell owns this object and embeds its View.</summary>
public sealed partial class ConnectPage : CuiContainerControl, ICuiActionDispatcher,
#if !ANDROID
    IOriginalWorkspacePage,
#endif
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard, IAsyncDisposable
{
    internal CakeOS.Cui.Themes.CuiThemePreferenceContext? InterfaceTheme { get; init; }
    internal Func<CancellationToken, Task<bool>>? CheckProfile { get; init; }
    internal Func<bool>? OpenConnections { get; init; }
    internal Func<CancellationToken, Task<MailTextTarget?>>? ReviewModel { init => _mail.ReviewModel = value; }

    private readonly MailPageViewModel _mail;
    private readonly CuiViewModel _data = new();
    private readonly MailHtmlSanitizer _sanitizer = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HavenNotificationService? _notices;
    private readonly ConnectTeamsProvider? _teams;
    private readonly PlannerCalendarConnections? _connections;
    private readonly IPrivacyPreferenceStore? _privacy;
    private bool _reviewClose;
    private MailMessage? _threadOwner;
    private TeamsTranscript? _postOwner;
    private bool _disposed, _queued, _busy, _messages, _reading, _more, _moving;
    private bool _filters, _onlyFiles, _showPeople, _copies, _discard, _delete;
    private string _sender = "", _recipient = "", _date = "", _notice = "";
    private bool? _sidebar;
    private MailResponsiveMode _layout;
    private Guid? _accountId;
    private IReadOnlyList<MailDraft>? _drafts;
    private CancellationTokenSource? _hold;
    private int _seconds;
    private readonly Func<Guid, string?>? _signature;

    private readonly DesktopOriginalWorkLifetime _work;
    private readonly CuiSceneHost _scene = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
    public ConnectPage View => this;
    public Task? OriginalInitialization { get; private set; }
    public Task? OriginalClose => _work.OriginalClose;
    public Task Ready => OriginalInitialization ?? throw new InvalidOperationException("Initialize Connect first.");

    public ConnectPage() : this(App.Services ?? throw new InvalidOperationException("Connect requires Haven services.")) { }

    public ConnectPage(IServiceProvider services, Func<Guid, string?>? signature = null)
        : this(services, signature, null)
    {
        _ = InitializeAsync(CancellationToken.None);
    }

    // The native tab ledger captures this exact page before the first provider read.
    internal ConnectPage(IServiceProvider services, Func<Guid, string?>? signature, Action<ConnectPage>? retain)
        : base("Grid")
    {
        _work = new(StopAsync, CleanupAsync);
        _signature = signature;
        _mail = new MailPageViewModel(services.GetRequiredService<IMailService>(),
            services.GetRequiredService<IProviderModelClient>(), StartOwnedWork);
        _teams = services.GetService<ConnectTeamsProvider>();
        _connections = services.GetService<PlannerCalendarConnections>();
        _privacy = services.GetService<IPrivacyPreferenceStore>();
        _notices = services.GetService<HavenNotificationService>();
        retain?.Invoke(this);
    }

    private void StartOwnedWork(Func<Task> body)
    {
        if (!_work.IsRetiring) _ = _work.RunAsync(original => original.AwaitAsync(body()));
    }

    public Task InitializeAsync(CancellationToken caller)
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (OriginalInitialization is { } existing) return existing;
        return _work.RunAsync(async original =>
        {
            caller.ThrowIfCancellationRequested();
            using var stream = typeof(ConnectPage).Assembly.GetManifestResourceStream("Haven.Desktop.Connect.cui")
                ?? throw new InvalidDataException("Missing Connect workspace.");
            using var reader = new StreamReader(stream);
            var scene = new CuiRichParser().Parse(reader.ReadToEnd(), "ConnectWorkspace.cui");
            BindCommands();
            BindInputs();
            _mail.PropertyChanged += Changed;
            SizeChanged += Resized;
            Publish();
            AddChild(_scene);
            var availability = await original.AwaitAsync(_scene.ShowAsync(new CuiNativeScene("connect",
                "Connect", "Connect", scene, _data, this, ChatComposerReadiness.Instance)
                { IsPublicationCurrent = () => !_work.IsRetiring, ThemePreference = InterfaceTheme }, caller));
            if (availability.State != CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException("Connect could not start.");
            original.DemandPublication();
            _mail.StartLoading();
        }, actual => OriginalInitialization = actual);
    }

    private void Resized(object? sender, Avalonia.Controls.SizeChangedEventArgs args) =>
        ApplyResponsiveLayout(args.NewSize.Width);

    public void PublishOriginalTab(Action callback)
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (!Ready.IsCompletedSuccessfully) throw new InvalidOperationException("Await Connect before publication.");
        _work.RunSynchronous(original => { original.DemandPublication(); callback(); });
    }

    public bool CanPrepareOriginalBrowseClose()
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (_work.IsRetiring || !Ready.IsCompletedSuccessfully || _busy) return false;
        _reviewClose = _chatDrafts.Values.Any(text => text.Length > 0);
        if (_mail.IsComposeOpen)
        {
            _messages = false;
            HideCompactNav();
            _notice = "Close or discard the open draft before closing Connect.";
        }
        Publish();
        return !_reviewClose && !_mail.IsComposeOpen;
    }

    public void ShowMail()
    {
        _messages = false;
        Publish();
    }

    public string ResponsiveMode => _layout.ToString().ToLowerInvariant();

    public void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;
        _layout = MailResponsiveLayoutPolicy.Resolve(width);
        Publish();
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (_queued || _disposed || _work.IsRetiring) return;
        _queued = true;
        StartOwnedWork(async () =>
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                _queued = false;
                Publish();
            }, Avalonia.Threading.DispatcherPriority.Background);
        });
    }

    private void BindInputs()
    {
        Input("Search", text => _mail.SearchText = text);
        Input("Sender", text => _sender = text);
        Input("Recipient", text => _recipient = text);
        Input("Date", text => _date = text);
        Input("FolderName", text => _mail.FolderName = text);
        Input("To", text => _mail.ComposeTo = text, true);
        Input("Cc", text => _mail.ComposeCc = text, true);
        Input("Bcc", text => _mail.ComposeBcc = text, true);
        Input("Subject", text => _mail.ComposeSubject = text, true);
        Input("Body", SetBody, true);
        Input("ChatDraft", SetChatDraft);
    }

    private void Input(string key, Action<string> apply, bool compose = false)
    {
        _data.OnInput(key, value =>
        {
            if (_disposed || _busy || compose && (!Editing || _messages)) return;
            var text = value?.ToString() ?? "";
            apply(text);
            _data.Set(key, text);
            if (compose && key != "Body") _mail.NotifyComposeChanged();
            if (key is "Sender" or "Recipient" or "Date") ClearMarks();
            Changed(null, new PropertyChangedEventArgs(key));
        });
    }

    private bool Editing => _mail.IsComposeOpen && _mail.CanEditCompose && !_mail.SendUnconfirmed
        && !_mail.IsSendConfirmationOpen && !_discard && _hold is null;

    private static Row Item(string key, string label) => new() { ["Key"] = key, ["Label"] = label };
    private static string Choice(bool active, string label) => active ? "✓ " + label : label;

    private void Publish()
    {
        if (_disposed) return;
        if (_accountId != _mail.SelectedAccount?.AccountId)
        {
            _accountId = _mail.SelectedAccount?.AccountId;
            _drafts = null;
            _reading = _moving = _more = _filters = _onlyFiles = false;
            _sender = _recipient = _date = "";
        }
        var narrow = _layout == MailResponsiveMode.Narrow;
        var canBrowse = _messages ? HasChatAccounts : _mail.HasAccounts && !_mail.IsComposeOpen;
        var sidebar = canBrowse && (_sidebar ?? _layout == MailResponsiveMode.Wide);
        var dialog = _mail.IsFolderEditorOpen || _mail.IsFolderDeleteConfirmationOpen
            || _mail.IsBulkDeleteConfirmationOpen || _delete;
        var detail = _mail.IsComposeOpen || _reading && _mail.SelectedSummary is not null;
        var mail = !_messages && !dialog && (!sidebar || !narrow);
        var open = _mail.IsComposeOpen;
        var reader = mail && !open && _mail.SelectedMessage is not null && _mail.BulkSelectionCount == 0;
        var list = mail && (!narrow || !detail) && !(_layout == MailResponsiveMode.Compact && sidebar);
        _data.Set("Tabs", !dialog);
        _data.Set("MailActive", !_messages);
        _data.Set("ChatActive", _messages);
        _data.Set("Sidebar", !dialog && sidebar);
        _data.Set("Expand", !dialog && canBrowse && !sidebar);
        _data.Set("SidebarWidth", narrow ? Math.Max(180, View.Bounds.Width - 44) : 244d);
        _data.Set("ListWidth", narrow ? Math.Max(180, View.Bounds.Width - 44)
            : _layout == MailResponsiveMode.Compact ? 282d : 330d);
        _data.Set("MailNav", !_messages);
        _data.Set("ChatNav", _messages);
        _data.Set("NavTitle", _messages ? "Conversations" : "Mailboxes");
        _data.Set("List", list && _accountId.HasValue);
        var noAccount = _messages ? !HasChatAccounts : !_accountId.HasValue;
        var setup = !dialog && noAccount && (!narrow || !sidebar);
        PublishChat(_messages && HasChatAccounts && !dialog && (!narrow || !sidebar), sidebar);
        PublishSetup(setup, sidebar);
        _data.Set("Heading", _messages ? ChatHeading : _mail.AccountLabel);
        _data.Set("ShowHeading", _messages ? _chatAccount is not null : _accountId.HasValue);
        _data.Set("MailStatus", !_messages && _accountId.HasValue);
        _data.Set("Status", _mail.Status + (_mail.IsStale ? "  ·  Showing older results" : "")
            + (_mail.LastLoadedAt is null ? "" : $"  ·  {_mail.LastUpdatedLabel}"));
        _data.Set("Notice", _notice);
        _data.Set("HasNotice", !setup && _notice.Length != 0);
        _data.Set("SetupNotice", setup && _notice.Length != 0);
        _data.Set("InputEnabled", !_busy);
        _data.Set("ReviewClose", _reviewClose);
        _data.Set("New", !_messages && !dialog && !open && _mail.CanSaveDraft);
        _data.Set("Refresh", !_messages && !dialog && !open && !_mail.IsBusy && _accountId.HasValue);
        _data.Set("ChooseAccount", !open && !_messages);
        SetRows("Accounts", _mail.Accounts.Select(a => Item(a.AccountId.ToString(),
            Choice(_accountId == a.AccountId, a.Address))).ToArray());
        _data.Set("MailFolders", !open);
        _data.Set("Local", _accountId.HasValue && !open);
        SetRows("Folders", _mail.Folders.Select(f => Item(f.Id,
            Choice(_mail.SelectedFolder?.Id == f.Id, f.DisplayName + (f.UnreadCount is > 0 ? $"  ·  {f.UnreadCount}" : "")))).ToArray());
        _data.Set("Manage", !open && _mail.CanManageFolders);
        _data.Set("ManageSelected", !open && _mail.CanManageSelectedFolder);
        _data.Set("Folder", _mail.FolderLabel);
        _data.Set("FolderName", _mail.FolderName);
        _data.Set("Dialog", dialog);
        _data.Set("DialogTitle", _mail.IsFolderEditorOpen ? _mail.FolderEditorTitle :
            _mail.IsFolderDeleteConfirmationOpen ? $"Delete {_mail.FolderLabel} from this mailbox?" :
            _delete ? $"Delete “{_mail.SelectedMessage?.Subject}”?" : $"Delete {_mail.BulkSelectionCount} messages?");
        _data.Set("FolderEditor", _mail.IsFolderEditorOpen);
        _data.Set("ConfirmLabel", _mail.IsFolderEditorOpen ? "Save" : "Delete");
        _data.Set("Back", narrow && detail && !open && !_messages);
        _data.Set("Read", reader && (!narrow || detail));
        _data.Set("EmptyReader", mail && !open && !narrow && !reader && _accountId.HasValue);
        _data.Set("ReplyAllowed", _mail.CanSaveDraft);
        _data.Set("Hint", _mail.BulkSelectionCount > 0 ? _mail.BulkSelectionLabel :
            _mail.SelectedSummary is null ? "Select a message to read it here." : "Opening message…");
        PublishList();
        PublishReader();
        PublishComposer(mail && open);
    }

    private bool CanReviewConnections => OpenConnections is not null && !_messages &&
        (_mail.HasAccounts || _connections?.RegisteredProviders.Any(provider => provider.IsConfigured) == true);

    private void PublishSetup(bool visible, bool sidebar)
    {
        _data.Set("NoAccount", visible);
        if (!visible) return;
        var localOnly = _privacy?.Current.LocalOnlyMode == true;
        var failed = !_mail.HasAccounts && _mail.State is MailUiState.Error or MailUiState.Offline;
        var loading = _mail.IsBusy && !_mail.HasAccounts;
        var canReview = !loading && !failed && CanReviewConnections;
        var title = loading ? "Checking accounts…" : failed ? "Couldn’t check accounts" :
            _messages ? "No messaging account" : _mail.HasAccounts ? "Choose a mailbox" : "No mail account connected";
        var detail = loading ? "Looking for accounts on this device." : failed ? _mail.Status :
            _messages ? "Teams chats need a work or school account with separate chat permission." :
            _mail.HasAccounts ? sidebar ? "Select an account in Mailboxes to open its inbox."
                : "Choose Show sidebar to see your mailboxes." :
            localOnly ? "Local-only mode is on. Mail requires a connection to your provider." :
            canReview ? "Connect an account in Settings, then check for it here. Calendar and mail share access." :
                "Mail sign-in is unavailable on this device. You can check for accounts already linked to 9to1.";
        _data.Set("SetupTitle", title);
        _data.Set("SetupDetail", detail);
        _data.Set("CanOpenConnections", canReview);
        _data.Set("CheckAccounts", !loading && !_mail.IsComposeOpen && !_accountId.HasValue);
    }

    private void SetRows(string key, Row[] rows)
    {
        if (_data.Get(key) is Row[] previous && previous.Length == rows.Length
            && previous.Zip(rows).All(pair => pair.First.SequenceEqual(pair.Second))) return;
        _data.Set(key, rows);
    }

    private void PublishList()
    {
        _data.Set("Search", _mail.SearchText);
        _data.Set("Sender", _sender);
        _data.Set("Recipient", _recipient);
        _data.Set("Date", _date);
        _data.Set("Filters", _filters);
        _data.Set("Unread", Choice(_mail.UnreadOnly, "Unread"));
        _data.Set("Flagged", Choice(_mail.FlaggedOnly, "Flagged"));
        _data.Set("Files", Choice(_onlyFiles, "Attachments"));
        _data.Set("Next", _mail.HasNextPage && !_mail.IsBusy);
        _data.Set("DraftList", _drafts is not null);
        _data.Set("InboxList", _drafts is null);
        SetRows("Drafts", _drafts?.Select(d => Item(d.LocalId.ToString(),
            $"{(d.Subject.Length > 0 ? d.Subject : "Untitled draft")}  ·  {d.UpdatedAt?.LocalDateTime:g}")).ToArray() ?? []);
        _data.Set("NoDrafts", _drafts is { Count: 0 });
        var hasDate = DateOnly.TryParseExact(_date, "yyyy-MM-dd", out var day);
        var query = new HavenOS.Mail.MailSearchQuery(
            Sender: _sender.Length == 0 ? null : [_sender],
            Recipient: _recipient.Length == 0 ? null : [_recipient],
            HasAttachments: _onlyFiles ? true : null);
        var rows = _mail.Messages.Where(m => MailSearchEngine.MatchesEnvelope(query,
                m.From.Label, m.To.Select(a => a.Label), m.ReceivedAt, m.HasAttachments)
            && (_date.Length == 0 || hasDate && DateOnly.FromDateTime(m.ReceivedAt.LocalDateTime) == day))
            .Select(m => new Row
            {
                ["Key"] = m.Id, ["Sender"] = (m.IsRead ? "" : "●  ") + m.From.Label,
                ["When"] = m.ReceivedAt.LocalDateTime.ToString("dd MMM HH:mm"),
                ["Subject"] = (m.IsFlagged ? "★  " : "") + (m.Subject.Length == 0 ? "(No subject)" : m.Subject),
                ["Preview"] = (m.HasAttachments ? "Attachment  ·  " : "") + m.Preview,
                ["Current"] = _mail.SelectedSummary?.Id == m.Id,
                ["Other"] = _mail.SelectedSummary?.Id != m.Id,
                ["Mark"] = _mail.IsMarked(m.Id) ? "✓" : "○",
                ["CanMark"] = _mail.CanBulk && !_mail.IsComposeOpen
            }).ToArray();
        SetRows("Rows", rows);
        _data.Set("NoRows", rows.Length == 0 && _mail.Messages.Count > 0);
        _data.Set("Bulk", _mail.BulkSelectionCount > 0 && !_mail.IsComposeOpen);
        _data.Set("Count", _mail.BulkSelectionLabel);
        _data.Set("Archive", _mail.CanArchive);
        _data.Set("Delete", _mail.CanDelete);
        _data.Set("ReadState", _mail.CanChangeReadState);
        _data.Set("Flag", _mail.CanFlag);
        _data.Set("Spam", _mail.CanSpam);
        _data.Set("Important", _mail.CanImportant);
        _data.Set("Move", _mail.CanMove && _mail.MoveTargets.Any(f => f.Id != _mail.SelectedFolder?.Id));
        _data.Set("Moving", _moving);
        SetRows("Targets", _mail.MoveTargets.Where(f => f.Id != _mail.SelectedFolder?.Id)
            .Select(f => Item(f.Id, f.DisplayName)).ToArray());
    }

    private void PublishReader()
    {
        var message = _mail.SelectedMessage;
        _data.Set("ReadSubject", message?.Subject ?? "");
        _data.Set("From", message?.From.Label ?? "");
        _data.Set("When", message?.ReceivedAt.LocalDateTime.ToString("f") ?? "");
        _data.Set("Details", message is null ? "" : "To  " + string.Join(", ", message.To.Select(a => a.Label))
            + (message.Cc.Count > 0 ? "\nCc  " + string.Join(", ", message.Cc.Select(a => a.Label)) : ""));
        _data.Set("More", _more);
        _data.Set("ReadLabel", _mail.ReadActionLabel);
        _data.Set("FlagLabel", _mail.FlagActionLabel);
        _data.Set("SpamLabel", _mail.SpamActionLabel);
        _data.Set("ImportantLabel", _mail.ImportantActionLabel);
        SetRows("Attachments", message?.Attachments.Where(a => !a.IsInline && _mail.CanUseAttachments)
            .Select(a => Item(a.Id, $"Save {a.FileName} · {Size(a.Size)}")).ToArray() ?? []);
        if (_threadOwner != message || _data.Get("Thread") is null)
        {
            _threadOwner = message;
            _data.Set("Thread", _mail.ThreadMessages.Select(m => new Row
            {
                ["Key"] = m.Id, ["By"] = $"{m.From.Label}  ·  {m.ReceivedAt.LocalDateTime:g}",
                ["Content"] = string.IsNullOrWhiteSpace(m.PlainTextBody) ? _sanitizer.ToPlainText(m.HtmlBody) : m.PlainTextBody,
                ["Blocked"] = m.HtmlBody?.Contains("<img", StringComparison.OrdinalIgnoreCase) == true
            }).ToArray());
        }
        _data.Set("Ai", _mail.IsAiPanelVisible);
        _data.Set("RunAi", _mail.AwaitingAiConsent);
        _data.Set("InsertAi", _mail.CanInsertProposal);
        _data.Set("Answer", _mail.AiText);
        _data.Set("AiTitle", _mail.AiTitle);
    }

    private static string Size(long count) => count < 1024 ? $"{count} B" : count < 1048576
        ? $"{count / 1024d:0.#} KB" : $"{count / 1048576d:0.#} MB";

    internal bool IsClosePrepared => !_busy && !_disposed && !_mail.IsComposeOpen &&
        !_chatDrafts.Values.Any(text => text.Length > 0) && Ready.IsCompletedSuccessfully;

    public Task<bool> TryCloseAsync() => _work.RunAsync<bool>(original => original.AwaitAsync(PrepareCloseAsync()));

    private async Task<bool> PrepareCloseAsync()
    {
        if (_busy) return false;
        if (_chatDrafts.Values.Any(text => text.Length > 0))
        {
            _reviewClose = true;
            Publish();
            return false;
        }
        if (_mail.IsComposeOpen)
        {
            _messages = false;
            HideCompactNav();
            _busy = true;
            try { await _mail.CloseComposeSafelyAsync(); }
            finally { _busy = false; }
            Publish();
        }
        return !_mail.IsComposeOpen;
    }

    private Task StopAsync()
    {
        _disposed = true;
        _mail.PropertyChanged -= Changed;
        SizeChanged -= Resized;
        _hold?.Cancel();
        _lifetime.Cancel();
        _mail.Dispose();
        return Task.CompletedTask;
    }

    private async Task CleanupAsync()
    {
        try
        {
            var commands = _operations.Values.Concat([_mail.ConfirmSendCommand, _mail.DiscardDraftCommand,
                _mail.SaveFolderCommand, _mail.ConfirmDeleteFolderCommand, _mail.DeleteCommand,
                _mail.MoveMessagesCommand, _mail.ConfirmBulkDeleteCommand]);
            await Task.WhenAll(commands.Select(command => command.CloseAndDrainAsync())
                .Append(_scene.CloseOriginalAsync()));
        }
        finally
        {
            _lifetime.Dispose();
            base.Dispose();
        }
    }

    public void DemandExternalOriginalRetirementJoin() => _work.DemandExternalClose();
    public void RequestRetirement() => _work.RequestRetirement();
    public Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();
    public override void Dispose() => RequestRetirement();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
}
