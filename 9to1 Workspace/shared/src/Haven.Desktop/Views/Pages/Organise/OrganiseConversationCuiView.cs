using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Organise;

public sealed record OrganiseItemRow(string ItemId, string Title, string SourceIdentity);
public sealed record OrganiseMoveRow(string ProposalId, string Title, string ChangeLine, string StateLine);

/// <summary>Customer-facing Organise Assistant drawer (R-0012 / V10-REQ-00513).
/// Backed exclusively by canonical <see cref="IOrganiseContextService"/>.</summary>
internal sealed class OrganiseConversationCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10OrganiseContextService? _service;
    private readonly CuiSceneHost _host;
    private readonly List<OrganiseItemRow> _items = [];
    private readonly List<OrganiseMoveRow> _moves = [];
    private string _conversationId = string.Empty;
    private string _app = "files";
    private string _accountLabel = "This device";
    private string _itemTitle = string.Empty;
    private string _original = string.Empty;
    private string _destination = string.Empty;
    private string _messageSubject = string.Empty;
    private string _messageBody = string.Empty;
    private string _messageDraftState = string.Empty;
    private string _status = "Attach a file, message or event to review proposed changes.";
    private bool _busy;
    private bool _disposed;

    public OrganiseConversationCuiView(V10OrganiseContextService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void SetActiveApp(string app)
    {
        if (!string.IsNullOrWhiteSpace(app))
        {
            _app = app.Trim().ToLowerInvariant();
            Notify();
        }
    }

    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(OrganiseConversationCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Organise.Conversation.cui")
                ?? throw new InvalidDataException("The authored Organise assistant CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "OrganiseConversation.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("organise.conversation", "Organise assistant", "Organise",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { _status = "Organise assistant could not start: " + exception.Message; Notify(); }
    }

    private bool HasConversation => _conversationId.Length > 0;
    private string AppLabel => char.ToUpperInvariant(_app[0]) + _app[1..];

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Organise.ItemTitle": _itemTitle = text; Notify(); return true;
            case "Organise.Original": _original = text; Notify(); return true;
            case "Organise.Destination": _destination = text; Notify(); return true;
            case "Organise.MessageSubject": _messageSubject = text; Notify(); return true;
            case "Organise.MessageBody": _messageBody = text; Notify(); return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Organise.Subtitle" => HasConversation ? $"{AppLabel} · Active thread" : "Files, Planner, Connect & Automations",
            "Organise.Status" => _status,
            "Organise.ShowStart" => !HasConversation,
            "Organise.HasConversation" => HasConversation,
            "Organise.AppLine" => AppLabel,
            "Organise.AccountLabel" => _accountLabel,
            "Organise.ItemTitle" => _itemTitle,
            "Organise.Original" => _original,
            "Organise.Destination" => _destination,
            "Organise.MessageSubject" => _messageSubject,
            "Organise.MessageBody" => _messageBody,
            "Organise.MessageDraftState" => _messageDraftState,
            "Organise.HasDraftState" => !string.IsNullOrEmpty(_messageDraftState),
            "Organise.Items" => _items.ToArray(),
            "Organise.MoveProposals" => _moves.ToArray(),
            "Organise.CanStart" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_itemTitle),
            "Organise.CanProposeMove" => !_busy && _service is not null && HasConversation && !string.IsNullOrWhiteSpace(_original) && !string.IsNullOrWhiteSpace(_destination),
            "Organise.CanOpenMessage" => !_busy && _service is not null && HasConversation && !string.IsNullOrWhiteSpace(_messageSubject),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is OrganiseItemRow row)
        {
            value = path switch { "ItemId" => row.ItemId, "Title" => row.Title, "SourceIdentity" => row.SourceIdentity, _ => null };
            return value is not null;
        }
        if (item is OrganiseMoveRow move)
        {
            value = path switch { "ProposalId" => move.ProposalId, "Title" => move.Title, "ChangeLine" => move.ChangeLine, "StateLine" => move.StateLine, _ => null };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "organise.close" => true,
        "organise.start" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_itemTitle),
        "organise.propose-move" => !_busy && _service is not null && HasConversation && !string.IsNullOrWhiteSpace(_original) && !string.IsNullOrWhiteSpace(_destination),
        "organise.open-message" => !_busy && _service is not null && HasConversation && !string.IsNullOrWhiteSpace(_messageSubject),
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "organise.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Organise assistant service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "organise.start")
            {
                var convId = $"org-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var itemId = $"item-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var started = await _service.StartConversationAsync(new OrganiseConversationStartRequest(
                    convId, _app, "local-owner", _accountLabel,
                    [new OrganiseContextItem(itemId, "file", _itemTitle.Trim(), "rev-1", _app)]), token);
                Apply(started);
                _original = _itemTitle.Trim();
                _status = "Thread started. Nothing changes until you review and approve.";
            }
            else if (command == "organise.propose-move" && HasConversation)
            {
                var propId = $"move-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var itemId = _items.FirstOrDefault()?.ItemId ?? "item-1";
                await _service.ProposeMoveOrRenameAsync(_conversationId,
                    new OrganiseMoveRenameProposalRequest(propId, itemId, "move", _original.Trim(), _destination.Trim()), token);
                Apply(await _service.OpenConversationAsync(_conversationId, token));
                _destination = string.Empty;
                _status = "Proposal added for review.";
            }
            else if (command == "organise.open-message" && HasConversation)
            {
                var draftId = $"draft-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var opened = await _service.OpenMessageDraftAsync(_conversationId,
                    new OrganiseMessageDraftRequest(draftId, $"act-{draftId}", [], _messageSubject.Trim(), _messageBody), token);
                _messageDraftState = $"Saved as draft ({opened.State}) · not sent.";
                _status = "Draft saved locally.";
            }
        }
        catch (Exception exception) { _status = exception.Message; }
        finally { _busy = false; Notify(); }
    }

    private void Apply(OrganiseConversationView view)
    {
        _conversationId = view.ConversationId;
        _app = view.App;
        _accountLabel = view.Account.AccountLabel;
        _items.Clear();
        foreach (var item in view.SelectedItems)
            _items.Add(new(item.ItemId, item.Title, $"{item.Kind} · {item.SourceIdentity}"));
        _moves.Clear();
        foreach (var move in view.ProposedMovesRenames)
        {
            var state = string.IsNullOrWhiteSpace(move.State)
                ? "Proposed"
                : char.ToUpperInvariant(move.State[0]) + move.State[1..].Replace('_', ' ');
            _moves.Add(new(move.ProposalId, move.ItemTitle, $"{move.Original} → {move.Destination}", state));
        }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
