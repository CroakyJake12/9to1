using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Browser;

/// <summary>
/// Product source binding the single shared CUI composer inside the Browser
/// contextual-agent panel to the canonical IHavenBrowserContextService. The
/// canonical service owns context identity, explicit tab/Group/workspace/artifact
/// targets, captured source/scope and access decisions; this source owns only
/// the live draft and presentation projections. Every pill, details, browser
/// operation and fresh-target interaction delegates to the canonical service.
/// </summary>
internal sealed class BrowserContextualAgentSource : IChatComposerSource, IChatComposerHavenContext
{
    private readonly V10HavenBrowserContextService? _service;
    private readonly Func<IReadOnlyList<HavenBrowserContextCandidate>> _candidates;
    private readonly Func<HavenBrowserContextCandidate, CancellationToken, Task<(string Revision, string Source)>> _capture;
    private readonly Func<string, CancellationToken, Task> _send;
    private readonly object _gate = new();
    private HavenBrowserContextView? _view;
    private HavenContextTargetDetails? _details;
    private IReadOnlyList<HavenBrowserContextCandidate> _freshCandidates = [];
    private IReadOnlyList<ChatComposerHavenFreshChoice> _freshChoices = [];
    private string _freshQuery = string.Empty;
    private string? _freshMessage;
    private long _freshGeneration;
    private string _draft = string.Empty;
    private string _actionMode = nameof(ChatActionMode.AllowBasicActions);
    private GenerativeUiResponseMode _responseMode = GenerativeUiResponseMode.Auto;
    private bool _isSending;
    private bool _started;
    private string? _unavailable;

    public BrowserContextualAgentSource(
        V10HavenBrowserContextService? service,
        Func<IReadOnlyList<HavenBrowserContextCandidate>> candidates,
        Func<HavenBrowserContextCandidate, CancellationToken, Task<(string Revision, string Source)>> capture,
        Func<string, CancellationToken, Task> send)
    {
        _service = service;
        _candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _send = send ?? throw new ArgumentNullException(nameof(send));
    }

    public IChatComposerHavenContext? HavenContext => this;
    public string ContextId { get; } = "browser-context-" + Guid.NewGuid().ToString("N");
    public string ConversationId { get; } = "browse-" + Guid.NewGuid().ToString("N");
    public string DraftId { get; } = "browse-draft-" + Guid.NewGuid().ToString("N");

    /// <summary>Raised on the owning page's threading model after any canonical
    /// mutation or fresh-target filtering completes.</summary>
    public Action? Changed { get; set; }

    public string? UnavailableMessage => _unavailable;
    public bool IsStarted { get { lock (_gate) return _started; } }

    public async Task<string?> StartAsync(string instruction, IReadOnlyList<HavenContextTargetInput> targets,
        CancellationToken token = default)
    {
        if (_started) return UnavailableMessage;
        if (_service is null)
        {
            _unavailable = "The Haven contextual agent is unavailable in this host.";
            return _unavailable;
        }
        try
        {
            var view = await _service.StartAsync(ContextId, ConversationId, DraftId, instruction, targets, token: token)
                .ConfigureAwait(false);
            lock (_gate)
            {
                _view = view;
                _draft = view.DraftInstruction;
                _started = true;
                _freshCandidates = [];
                _freshChoices = [];
                _freshMessage = null;
                _freshQuery = string.Empty;
                _unavailable = null;
            }
            Notify();
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _unavailable = "Couldn't open the Haven contextual agent: " + exception.Message;
            return _unavailable;
        }
    }

    public async Task InvalidateTabAsync(Guid tabId, string reason, CancellationToken token = default)
    {
        var pillId = "tab:" + tabId.ToString("N");
        HavenBrowserContextView? current;
        lock (_gate) current = _view;
        if (_service is null || current is null || !current.Pills.Any(pill => pill.PillId == pillId)) return;
        try
        {
            var stale = await _service.InvalidateTargetAsync(ContextId, pillId, reason, token).ConfigureAwait(false);
            lock (_gate)
            {
                _view = stale;
                _freshQuery = string.Empty;
            }
            HavenContextTargetDetails? openDetails;
            lock (_gate) openDetails = _details is not null && _details.PillId == pillId ? _details : null;
            if (openDetails is not null)
            {
                var refreshedDetails = await _service.TryOpenTargetDetailsAsync(ContextId, pillId, token).ConfigureAwait(false);
                lock (_gate) _details = refreshedDetails;
            }
            if (stale.FreshTargetRequested) await RefreshFreshChoicesAsync(token).ConfigureAwait(false);
            Notify();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _unavailable = "Couldn't mark the navigated browser target stale: " + exception.Message;
            Notify();
        }
    }

    public string Draft
    {
        get { lock (_gate) return _draft; }
        set
        {
            lock (_gate)
            {
                if (string.Equals(_draft, value ?? string.Empty, StringComparison.Ordinal)) return;
                _draft = value ?? string.Empty;
            }
        }
    }

    public object? ActionIdentity => ContextId;
    public string Placeholder => "Ask about this page with context";
    public bool IsSending { get { lock (_gate) return _isSending; } }
    public bool CanStop => false;
    public bool IsSafetyLocked => false;
    public bool IsEditing => false;
    public bool HasPendingMessage => !string.IsNullOrWhiteSpace(Draft);
    public bool HasAdd => false;
    public bool HasSettings => true;
    // The contextual-agent composer owns its own conversation draft. The
    // browser panel has no attachment owner for this conversation, so Attach
    // stays honestly withdrawn rather than offering a dead control.
    public ChatActionMode ActionMode
    {
        get
        {
            lock (_gate)
            {
                return Enum.TryParse<ChatActionMode>(_actionMode, out var mode) && Enum.IsDefined(mode)
                    ? mode : ChatActionMode.AllowBasicActions;
            }
        }
    }
    public GenerativeUiResponseMode ResponseMode { get { lock (_gate) return _responseMode; } }
    public bool CanSend => !IsSending && IsStarted && View is not null && !string.IsNullOrWhiteSpace(Draft);
    public IReadOnlyList<ChatComposerChip> Chips => [];

    public ValueTask Send()
    {
        if (!CanSend) return ValueTask.FromException(new InvalidOperationException(
            "Enter an instruction before sending; the draft was retained."));
        return SendCoreAsync();
    }

    private async ValueTask SendCoreAsync()
    {
        string instruction;
        lock (_gate)
        {
            if (_isSending) return;
            _isSending = true;
            instruction = _draft;
        }
        Notify();
        try { await _send(instruction, CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            lock (_gate) _isSending = false;
            Notify();
        }
    }

    public ValueTask Stop() => ValueTask.CompletedTask;
    public ValueTask Add() => ValueTask.FromException(new InvalidOperationException(
        "Adding attachments is not available for the browser contextual agent."));
    public ValueTask OpenSettings() => ValueTask.CompletedTask;
    public ValueTask CloseSettings() => ValueTask.CompletedTask;
    public ValueTask SetActionMode(string mode)
    {
        lock (_gate) _actionMode = mode ?? nameof(ChatActionMode.AllowBasicActions);
        return ValueTask.CompletedTask;
    }
    public ValueTask SetResponseMode(string mode)
    {
        if (!Enum.TryParse<GenerativeUiResponseMode>(mode, out var parsed) || !Enum.IsDefined(parsed))
            return ValueTask.FromException(new InvalidOperationException("The requested response presentation is unavailable."));
        lock (_gate) _responseMode = parsed;
        return ValueTask.CompletedTask;
    }
    public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
    public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
    public ValueTask FormatSelection(string command) => ValueTask.CompletedTask;
    public ValueTask InsertEmoji(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return ValueTask.CompletedTask;
        Draft += emoji;
        return ValueTask.CompletedTask;
    }
    public ValueTask CancelEdit() => ValueTask.CompletedTask;

    private HavenBrowserContextView? View { get { lock (_gate) return _view; } }

    public bool HasContext
    {
        get { lock (_gate) return _started && _view is not null; }
    }

    public IReadOnlyList<ChatComposerHavenPill> Pills
    {
        get
        {
            HavenBrowserContextView? view;
            lock (_gate) view = _view;
            if (view is null) return [];
            return view.Pills.Select(pill => new ChatComposerHavenPill(
                pill.PillId, pill.Kind, pill.ItemId, pill.Title, ChatComposerHavenIcons.For(pill.Kind),
                pill.IconBeforeTitle, pill.Rounded, pill.ItemIdentity, pill.Stale, pill.NeedsFreshTarget,
                pill.StaleExplanation)).ToArray();
        }
    }

    public string? StaleMessage
    {
        get { lock (_gate) return _view?.StaleMessage; }
    }

    public bool FreshTargetRequested
    {
        get { lock (_gate) return _view?.FreshTargetRequested == true; }
    }

    public IReadOnlyList<ChatComposerHavenOperationChoice> OperationChoices
    {
        get
        {
            HavenBrowserContextView? view;
            lock (_gate) view = _view;
            if (view is null) return [];
            return view.OperationChoices.Select(choice => new ChatComposerHavenOperationChoice(
                choice.ChoiceId, choice.Label, choice.Selected, choice.Description)).ToArray();
        }
    }

    public ChatComposerHavenDetails? Details
    {
        get
        {
            HavenContextTargetDetails? details;
            lock (_gate) details = _details;
            if (details is null) return null;
            return new ChatComposerHavenDetails(
                details.PillId, details.Kind, details.ItemId, details.Title, details.CapturedSource,
                details.CapturedRevision, details.AvailableScope, details.ScopeState, details.GrantsSourceAccess,
                details.Stale, details.NeedsFreshTarget, details.StaleExplanation, details.PermittedOperations);
        }
    }

    public string FreshQuery { get { lock (_gate) return _freshQuery; } }
    public IReadOnlyList<ChatComposerHavenFreshChoice> FreshChoices { get { lock (_gate) return _freshChoices; } }
    public string? FreshMessage { get { lock (_gate) return _freshMessage; } }

    public async ValueTask OpenDetails(string pillId)
    {
        if (_service is null) throw new InvalidOperationException("The Haven contextual agent is unavailable.");
        var details = await _service.TryOpenTargetDetailsAsync(ContextId, pillId, CancellationToken.None)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The context pill is no longer available; refresh the context.");
        lock (_gate) _details = details;
        if (FreshTargetRequested) await RefreshFreshChoicesAsync(CancellationToken.None).ConfigureAwait(false);
        Notify();
    }

    public ValueTask CloseDetails()
    {
        lock (_gate)
        {
            _details = null;
            _freshCandidates = [];
            _freshChoices = [];
            _freshMessage = null;
            _freshQuery = string.Empty;
            _freshGeneration++;
        }
        Notify();
        return ValueTask.CompletedTask;
    }

    public async ValueTask RemoveTarget(string pillId)
    {
        if (_service is null) throw new InvalidOperationException("The Haven contextual agent is unavailable.");
        var updated = await _service.RemoveTargetAsync(ContextId, pillId, CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            _view = updated;
            if (_details is not null && _details.PillId == pillId) _details = null;
        }
        if (updated.FreshTargetRequested) await RefreshFreshChoicesAsync(CancellationToken.None).ConfigureAwait(false);
        else ClearFresh(keepQuery: false);
        Notify();
    }

    public async ValueTask ToggleOperation(string choiceId)
    {
        if (_service is null) throw new InvalidOperationException("The Haven contextual agent is unavailable.");
        HavenBrowserContextView? current;
        lock (_gate) current = _view;
        if (current is null) throw new InvalidOperationException("The context is no longer available.");
        bool selected(string id) => current.OperationChoices.Any(choice => choice.ChoiceId == id && choice.Selected);
        var read = selected("read-page");
        var control = selected("control-current-tab");
        var operate = selected("operate-selected-tabs");
        switch (choiceId)
        {
            case "read-page": read = !read; break;
            case "control-current-tab": control = !control; break;
            case "operate-selected-tabs": operate = !operate; break;
            default: throw new InvalidOperationException("That browser operation choice is not available.");
        }
        var updated = await _service.SelectOperationsAsync(ContextId, read, control, operate, CancellationToken.None)
            .ConfigureAwait(false);
        lock (_gate) _view = updated;
        HavenContextTargetDetails? details;
        lock (_gate) details = _details;
        if (details is not null)
        {
            var refreshed = await _service.TryOpenTargetDetailsAsync(ContextId, details.PillId, CancellationToken.None)
                .ConfigureAwait(false);
            lock (_gate) _details = refreshed;
        }
        Notify();
    }

    public async ValueTask SetFreshQuery(string query)
    {
        long generation;
        lock (_gate)
        {
            _freshQuery = query ?? string.Empty;
            generation = ++_freshGeneration;
        }
        await RefreshFreshChoicesAsync(CancellationToken.None, generation).ConfigureAwait(false);
        Notify();
    }

    public async ValueTask PickFreshTarget(string choiceId)
    {
        if (_service is null) throw new InvalidOperationException("The Haven contextual agent is unavailable.");
        HavenBrowserContextCandidate? candidate = null;
        HavenBrowserContextView? current;
        HavenContextTargetDetails? details;
        lock (_gate)
        {
            current = _view;
            details = _details;
            candidate = _freshCandidates.FirstOrDefault(item =>
                string.Equals(item.Kind + ":" + item.ItemId, choiceId, StringComparison.Ordinal));
        }
        if (current is null || candidate is null)
            throw new InvalidOperationException("Choose an available browser target from the filtered list.");
        var stalePill = (details is not null
                ? current.Pills.FirstOrDefault(pill => pill.PillId == details.PillId && pill.Stale)
                : null)
            ?? current.Pills.FirstOrDefault(pill => pill.Stale)
            ?? throw new InvalidOperationException("There is no stale context target to refresh.");
        var capture = await _capture(candidate, CancellationToken.None).ConfigureAwait(false);
        var updated = await _service.RefreshTargetAsync(ContextId, stalePill.PillId,
            new HavenContextTargetInput(candidate.Kind, candidate.ItemId, candidate.Title, null,
                capture.Revision, capture.Source), CancellationToken.None).ConfigureAwait(false);
        lock (_gate) _view = updated;
        if (details is not null && details.PillId == stalePill.PillId)
        {
            var refreshedPillId = candidate.Kind + ":" + candidate.ItemId;
            var refreshedDetails = updated.Pills.Any(pill => pill.PillId == refreshedPillId)
                ? await _service.TryOpenTargetDetailsAsync(ContextId, refreshedPillId, CancellationToken.None)
                    .ConfigureAwait(false)
                : null;
            lock (_gate) _details = refreshedDetails;
        }
        if (updated.FreshTargetRequested) await RefreshFreshChoicesAsync(CancellationToken.None).ConfigureAwait(false);
        else ClearFresh(keepQuery: false);
        Notify();
    }

    private async Task RefreshFreshChoicesAsync(CancellationToken token, long? expectedGeneration = null)
    {
        long generation;
        string query;
        lock (_gate)
        {
            if (expectedGeneration is { } expected && expected != _freshGeneration) return;
            generation = _freshGeneration;
            query = _freshQuery;
        }
        if (_service is null) return;
        try
        {
            var all = _candidates();
            var permitted = await _service.FilterContextOptionsAsync(ContextId, all, query, token).ConfigureAwait(false);
            var choices = permitted.Select(candidate => new ChatComposerHavenFreshChoice(
                candidate.Kind + ":" + candidate.ItemId, candidate.Kind, candidate.ItemId, candidate.Title,
                ChatComposerHavenIcons.For(candidate.Kind))).ToArray();
            lock (_gate)
            {
                if (generation != _freshGeneration) return;
                _freshCandidates = permitted;
                _freshChoices = choices;
                _freshMessage = permitted.Count == 0
                    ? (all.Count == 0
                        ? "No browser targets are available right now."
                        : "No browser targets match this filter.")
                    : null;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            lock (_gate)
            {
                if (generation != _freshGeneration) return;
                _freshCandidates = [];
                _freshChoices = [];
                _freshMessage = "Couldn't filter browser targets: " + exception.Message;
            }
        }
    }

    private void ClearFresh(bool keepQuery)
    {
        lock (_gate)
        {
            _freshGeneration++;
            _freshCandidates = [];
            _freshChoices = [];
            _freshMessage = null;
            if (!keepQuery) _freshQuery = string.Empty;
        }
    }

    private void Notify() => Changed?.Invoke();
}
