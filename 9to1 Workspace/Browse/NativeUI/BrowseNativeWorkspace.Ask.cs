using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>The owner issues each reference. Labels and keys are for display
/// and deduplication only. A caller cannot use them to read a file or run a tool.</summary>
public abstract record BrowseAskReference(string Key, string Label, string Kind);

/// <summary>Haven owns catalogue discovery, file selection and the handoff to
/// Spaces. Switching mode or opening the picker never dispatches a prompt.</summary>
public interface IBrowseAskHost
{
    BrowseAskReference? CurrentApp(BrowseTabSnapshot tab);
    string? MentionQuery(string text);
    Task<IReadOnlyList<BrowseAskReference>> DiscoverAsync(BrowseTabSnapshot tab, CancellationToken token);
    Task<IReadOnlyList<BrowseAskReference>> PickFilesAsync(BrowseTabSnapshot tab, CancellationToken token);
    Task<string?> AskAsync(BrowseTabSnapshot tab, string prompt, IReadOnlyList<BrowseAskReference> references, CancellationToken token);
}

public sealed partial class BrowseNativeWorkspace
{
    private sealed record AskDraft(AppContentAddress Address, string Text, BrowseAskReference[] References);
    private readonly Dictionary<Guid, AskDraft> _askDrafts = [];
    private readonly List<BrowseAskReference> _askReferences = [];
    private IReadOnlyList<BrowseAskReference>? _askCatalogue;
    private BrowseAskReference[] _askChoices = [];
    private bool _showAskChoices, _askChoosingFile, _submittingQuestion;
    private string? _askNotice;
    private string? _mention;
    private int _askCursor;
    private CancellationTokenSource? _askDiscovery;
    private bool IsAsking => _omniboxMode == OmniboxMode.Ask && CanSearchLocal;
    private bool CanAsk => CanSearchLocal && _hostContext is IBrowseAskHost;
    internal bool HasAskPicker => IsAsking && _showAskChoices;

    private bool TryGetAskBinding(string path, out object? value)
    {
        value = path switch
        {
            "CanAsk" => CanAsk,
            "Asking" => IsAsking,
            "AskPanelOpen" => IsAsking && (HasAskPicker || _askChoosingFile || _askNotice != null || _addressError != null),
            "AskAttachLabel" => _askReferences.Count == 0 ? "@" : $"@ {_askReferences.Count}",
            "AskAttachHint" => _askReferences.Count == 0 ? "Attach files, tabs, actions or connectors" :
                "Manage attachments: " + string.Join(", ", _askReferences.Select(reference => reference.Label)),
            "AskPanelWidth" => Math.Clamp(_searchViewportWidth - 48, 0, 660),
            "AskPanelHeight" => Math.Clamp(_searchViewportHeight - 136, 0, 410),
            "AskReferences" => _askReferences.ToArray(),
            "AskCandidates" => _askChoices,
            "AskChoicesOpen" => HasAskPicker,
            "AskEmpty" => HasAskPicker && _askDiscovery is null && _askChoices.Length == 0 && _askNotice is null,
            "AskInfo" => _addressError ?? _askNotice ?? (_askChoosingFile ? "Choosing files…" :
                _askDiscovery is not null ? "Finding references…" :
                HasAskPicker ? "Type @ and a name to filter. Use the arrow keys to choose." :
                _askReferences.Count > 0 ? "Enter sends to a new chat with the selected context." :
                "Enter sends to a new chat. Type @ to add context."),
            "NavigateLabel" => IsAsking ? "Send question to a new Spaces conversation" : "Go to address or search",
            _ => null
        };
        return value is not null;
    }

    private bool AskItemValue(object item, string path, out object? value)
    {
        value = null;
        if (item is not BrowseAskReference reference) return false;
        var attached = _askReferences.Any(entry => ReferenceEquals(entry, item));
        var index = Array.FindIndex(_askChoices, entry => ReferenceEquals(entry, item));
        if (!attached && index < 0) return false;
        value = path switch
        {
            "Key" => reference.Key,
            "Target" => reference,
            "Label" => reference.Label,
            "Kind" => reference.Kind,
            "Hint" => (attached ? "Remove " : "Attach ") + reference.Label,
            "Current" => index >= 0 && index == _askCursor,
            _ => null
        };
        return value is not null;
    }

    /// <summary>Editor shortcut into the existing Ask input. The editor cannot
    /// supply arbitrary text or decide which attachments are sent.</summary>
    public bool TryStartAppQuestion(Guid tabId)
    {
        if (!IsReady || !CanAsk || _submittingQuestion || _askChoosingFile || tabId == Guid.Empty ||
            _snapshot.SelectedTabId != tabId || _chrome.State.SelectedTabId != tabId ||
            _snapshot.SelectedTab.Address.Namespace != AppContentNamespace.NativeApp) return false;
        SetAddressMode(OmniboxMode.Ask);
        return true;
    }

    private void BeginAsk()
    {
        if (!CanAsk || _hostContext is not IBrowseAskHost host) return;
        var tab = _snapshot.SelectedTab;
        if (!_askDrafts.TryGetValue(tab.Id, out var draft) || draft.Address != tab.Address)
        {
            _askReferences.Clear();
            if (host.CurrentApp(tab) is { } current) _askReferences.Add(current);
            if (!_addressDraft) _address = string.Empty;
        }
        else
        {
            _askReferences.Clear();
            _askReferences.AddRange(draft.References);
            if (!_addressDraft) _address = draft.Text;
        }
        _addressDraft = true;
        _askNotice = null;
        RememberAskDraft();
        EndReferencePicker();
    }

    private void RememberAskDraft()
    {
        if (!IsAsking || _submittingQuestion) return;
        var tab = _snapshot.SelectedTab;
        _askDrafts[tab.Id] = new(tab.Address, _address, _askReferences.ToArray());
    }

    private void OnAskTabChanged(BrowseChromeSnapshot next)
    {
        foreach (var key in _askDrafts.Keys.Where(id => !next.Tabs.Any(t => t.Id == id &&
                     t.Address == _askDrafts[id].Address && t.Privacy == BrowserTabPrivacy.Standard)).ToArray())
            _askDrafts.Remove(key);
        if (_snapshot.SelectedTabId == next.SelectedTabId &&
            _snapshot.SelectedTab.Address == next.SelectedTab.Address) return;
        EndReferencePicker();
        _askReferences.Clear();
        _askNotice = null;
        if (_omniboxMode == OmniboxMode.Ask)
        {
            _omniboxMode = OmniboxMode.Home;
            _addressDraft = false;
        }
    }

    private void UpdateMention()
    {
        if (!IsAsking || _hostContext is not IBrowseAskHost host) return;
        _askNotice = null;
        var mention = host.MentionQuery(_address);
        if (mention is null)
        {
            if (_mention is not null) EndReferencePicker();
            return;
        }
        _mention = mention;
        OfferAskReferences(host);
    }

    private void OfferAskReferences(IBrowseAskHost host)
    {
        _showAskChoices = true;
        _askCursor = 0;
        if (_askCatalogue is not null) { FilterAskChoices(); return; }
        if (_askDiscovery is not null) return;
        lock (_sourceGate) CheckAdmission(_originalOperations);
        _askDiscovery = new CancellationTokenSource();
        var task = DiscoverAskReferencesAsync(host, _snapshot.SelectedTab, _askDiscovery);
        lock (_sourceGate) Retain(_originalOperations, task);
    }

    private async Task DiscoverAskReferencesAsync(IBrowseAskHost host, BrowseTabSnapshot tab, CancellationTokenSource session)
    {
        await Task.Yield();
        using (session)
        {
            try
            {
                session.CancelAfter(TimeSpan.FromSeconds(8));
                var choices = await host.DiscoverAsync(tab, session.Token);
                if (!ReferenceEquals(_askDiscovery, session) || !IsOriginalPublicationCurrent) return;
                _askCatalogue = choices;
                FilterAskChoices();
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
                if (ReferenceEquals(_askDiscovery, session)) _askNotice = "Couldn’t load references in time. Try again.";
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (ReferenceEquals(_askDiscovery, session))
                    _askNotice = "References are unavailable. Refresh your app or connection and try again.";
            }
            finally
            {
                if (ReferenceEquals(_askDiscovery, session))
                {
                    _askDiscovery = null;
                    if (IsOriginalPublicationCurrent) Changed();
                }
            }
        }
    }

    private void FilterAskChoices()
    {
        var query = _mention ?? string.Empty;
        _askChoices = (_askCatalogue ?? []).Where(item =>
            !_askReferences.Any(selected => selected.Key == item.Key) &&
            (item.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             item.Kind.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(item => item.Label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
    }

    private void EndReferencePicker()
    {
        var session = _askDiscovery;
        _askDiscovery = null;
        session?.Cancel();
        _askCatalogue = null;
        _askChoices = [];
        _askCursor = 0;
        _mention = null;
        _showAskChoices = false;
    }

    private void FinishMention()
    {
        if (_mention is { } query && _address.EndsWith("@" + query, StringComparison.Ordinal))
            _address = _address[..^(1 + query.Length)];
        EndReferencePicker();
        _askNotice = null;
        RememberAskDraft();
        Changed();
        AddressEditRequested?.Invoke();
    }

    internal void DismissAskPicker()
    {
        if (!HasAskPicker || _askChoosingFile || _busy) return;
        EndReferencePicker();
        _askNotice = null;
        Changed();
    }

    internal bool HandleAskPickerKey(Avalonia.Input.Key key)
    {
        if (!HasAskPicker || _askChoosingFile || _busy) return false;
        switch (key)
        {
            case Avalonia.Input.Key.Escape:
                EndReferencePicker();
                Changed();
                return true;
            case Avalonia.Input.Key.Up:
            case Avalonia.Input.Key.Down:
                if (_askChoices.Length > 0)
                {
                    _askCursor = (_askCursor + (key == Avalonia.Input.Key.Up ? -1 : 1) + _askChoices.Length) % _askChoices.Length;
                    Changed();
                }
                return true;
            case Avalonia.Input.Key.Enter:
                if (_askChoices.Length > 0) SelectAskReference(_askChoices[_askCursor]);
                return true;
            default: return false;
        }
    }

    private void SelectAskReference(BrowseAskReference choice)
    {
        if (!_askChoices.Any(item => ReferenceEquals(item, choice)) ||
            _askReferences.Any(item => item.Key == choice.Key)) return;
        _askReferences.Add(choice);
        FinishMention();
    }

    private async Task PickAskFilesAsync(IBrowseAskHost host, CancellationToken token)
    {
        var tab = _snapshot.SelectedTab;
        _askChoosingFile = true;
        Changed();
        try
        {
            var files = await host.PickFilesAsync(tab, token);
            if (!IsReady || !IsAsking || _snapshot.SelectedTabId != tab.Id ||
                _snapshot.SelectedTab.Address != tab.Address || files.Count == 0) return;
            foreach (var file in files)
                if (!_askReferences.Any(item => item.Key == file.Key)) _askReferences.Add(file);
            FinishMention();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_snapshot.SelectedTabId == tab.Id) _askNotice = "Couldn’t open the file picker. Your question is still here.";
        }
        finally
        {
            _askChoosingFile = false;
            if (IsOriginalPublicationCurrent) Changed();
        }
    }

    private async Task SendQuestionAsync(CancellationToken token)
    {
        if (!IsAsking || _hostContext is not IBrowseAskHost host) return;
        var tab = _snapshot.SelectedTab;
        var prompt = _address.Trim();
        var references = _askReferences.ToArray();
        _submittingQuestion = true;
        _askNotice = "Opening a new conversation…";
        Changed();
        try
        {
            var error = await host.AskAsync(tab, prompt, references, token);
            if (error is null)
            {
                _askDrafts.Remove(tab.Id);
                _addressDraft = false;
                _askReferences.Clear();
                _askNotice = null;
            }
            else _askNotice = error;
        }
        catch (OperationCanceledException) { _askNotice = "Cancelled. Your question is still here."; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("Ask handoff failed: {0}", error.GetType().Name);
            _askNotice = "Couldn’t open the conversation. Check Spaces before trying again.";
        }
        finally { _submittingQuestion = false; }
    }
}
