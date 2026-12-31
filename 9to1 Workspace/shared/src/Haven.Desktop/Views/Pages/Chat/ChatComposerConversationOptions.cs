using Avalonia.Threading;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>A read-only observation of the current chat's existing lifecycle owners.</summary>
public sealed record ChatComposerConversationOptions(
    bool IsTemporary,
    bool CanChangeTemporary,
    string TemporaryStatus,
    bool CanCompactContext,
    string CompactionStatus,
    string StorageStatus,
    bool SupportsApprovalPolicy = false,
    ConversationApprovalSnapshot? ApprovalPolicy = null,
    bool CanChangeApprovalPolicy = false)
{
    public bool IsUnpublished { get; init; }
    public bool ShowTemporary { get; init; }
}

/// <summary>Optional operations supplied by the actual conversation. A shared composer without
/// this owner does not manufacture Temporary Chat or compaction controls.</summary>
public interface IChatComposerConversationActions
{
    ChatComposerConversationOptions? Current { get; }
    /// <summary>Observe the existing context owner before a new popup session; never starts inference.</summary>
    ValueTask RefreshAsync() => ValueTask.CompletedTask;
    bool SupportsSavedApprovals => false;
    ValueTask<SavedApprovalCounts?> ManageApprovals(ConversationApprovalSnapshot expected, SavedApprovalAction action) =>
        ValueTask.FromResult<SavedApprovalCounts?>(null);
    ValueTask SetTemporary(bool temporary);
    ValueTask CompactContext();
    ValueTask SetApprovalPolicy(ConversationApprovalSnapshot expected, ConversationApprovalLevel level) =>
        ValueTask.FromException(new NotSupportedException("This composer has no conversation approval owner."));
}

public sealed partial class ChatComposerBindings
{
    private IChatComposerConversationActions? _optionsConversationOwner;
    private sealed record TemporarySaveDecision(object Ticket, Func<bool> Current, Func<Task> Save);
    private TemporarySaveDecision? _temporaryDecision;

    internal object? TemporarySaveTicket => _temporaryDecision?.Ticket;

    internal object? ReviewTemporarySave(Func<bool> current, Func<Task> save)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_source.IsSafetyLocked || _documentDecision is not null || !current()) return null;
        var ticket = new object();
        _temporaryDecision = new(ticket, current, save);
        Refresh();
        return ticket;
    }

    private ValueTask AnswerTemporarySave(bool accept, object? ticket)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_temporaryDecision is not { } decision || !ReferenceEquals(ticket, decision.Ticket))
            return ValueTask.CompletedTask;
        // Retire this button's exact ticket before invoking the owner. A
        // second click, a new draft or a different chat cannot reuse it.
        _temporaryDecision = null;
        Refresh();
        if (_source.IsSafetyLocked || !decision.Current()) return ValueTask.CompletedTask;
        if (accept) return new ValueTask(decision.Save());
        return _focusDraft?.Invoke() ?? ValueTask.CompletedTask;
    }
    private long _conversationOptionGeneration;
    private long _activeConversationOption;
    private bool _permissionsExpanded;
    private ConversationApprovalSnapshot? _openingApproval;
    internal bool OptionsOpenedFromPermissions { get; private set; }

    private bool HasCurrentConversationOptions => HasCurrentOptions && !_source.IsSafetyLocked &&
        Volatile.Read(ref _activeConversationOption) == 0 && _optionsConversationOwner is not null &&
        ReferenceEquals(_optionsConversationOwner, _source.ConversationActions);

    private bool HasApprovalMenu => OptionsOpenedFromPermissions &&
        _optionsConversationOwner?.Current?.SupportsApprovalPolicy == true;
    internal bool ShowsApprovalMenu => HasApprovalMenu;
    private bool CanSetApproval => HasCurrentConversationOptions &&
        _optionsConversationOwner?.Current is { CanChangeApprovalPolicy: true, ApprovalPolicy: { } current } &&
        _openingApproval is not null && current == _openingApproval;

    internal event Action? OptionsPageChanged;
    private void RefreshOptionsPage()
    {
        Refresh();
        if (_settingsOpen) OptionsPageChanged?.Invoke();
    }

    private bool _reviewGrants;
    private SavedApprovalAction? _confirmation;
    private SavedApprovalCounts? _approvalCounts;
    private string _grantNotice = "";
    private bool CanManageGrants => HasApprovalMenu && CanSetApproval && !_source.IsSending &&
        _openingApproval is { SessionOnly: false } && _optionsConversationOwner?.SupportsSavedApprovals == true;

    private void ResetGrantReview()
    {
        _reviewGrants = false;
        _confirmation = null;
        _approvalCounts = null;
        _grantNotice = "";
    }

    private async ValueTask ReviewGrantsAsync(SavedApprovalAction action)
    {
        if (!CanManageGrants || _optionsConversationOwner is not { } owner || _openingApproval is not { } expected ||
            (action == SavedApprovalAction.Inspect ? _reviewGrants :
                !_reviewGrants || _confirmation != action || _approvalCounts is null)) return;
        var generation = _optionsGeneration;
        var operation = Interlocked.Increment(ref _conversationOptionGeneration);
        if (Interlocked.CompareExchange(ref _activeConversationOption, operation, 0) != 0) return;
        _reviewGrants = true;
        _confirmation = null;
        _approvalCounts = null;
        _grantNotice = action == SavedApprovalAction.Inspect ? "Checking saved approvals…" : "Clearing saved approvals…";
        try
        {
            Refresh();
            var result = await owner.ManageApprovals(expected, action);
            if (generation != _optionsGeneration || !ReferenceEquals(owner, _optionsConversationOwner) ||
                !_reviewGrants || _openingApproval != expected) return;
            _approvalCounts = result;
            _grantNotice = result is null ? "The chat changed. Reopen permissions to check the current choices." :
                action switch
                {
                    SavedApprovalAction.ClearProfile => "Profile-wide approvals cleared.",
                    SavedApprovalAction.ClearChat => "Chat approvals cleared.",
                    _ => "Clearing choices leaves your permission mode unchanged."
                };
        }
        finally
        {
            Interlocked.CompareExchange(ref _activeConversationOption, 0, operation);
            if (generation == _optionsGeneration)
            {
                RefreshSource();
                if (_reviewGrants && _settingsOpen) OptionsPageChanged?.Invoke();
            }
        }
    }

    private void PrepareGrantClear(SavedApprovalAction? action)
    {
        if (!CanManageGrants || !_reviewGrants || _approvalCounts is null) return;
        _confirmation = action;
        _grantNotice = action switch
        {
            SavedApprovalAction.ClearChat => "Clear thread approvals on all branches of this chat? Profile-wide choices will stay.",
            SavedApprovalAction.ClearProfile => "Clear Always Allow choices across this profile? Thread approvals will stay.",
            _ => "Clearing choices leaves your permission mode unchanged."
        };
        RefreshOptionsPage();
    }

    private static readonly ConversationApprovalLevel[] ApprovalLevels = Enum.GetValues<ConversationApprovalLevel>();

    private static string ApprovalIcon(ConversationApprovalLevel level) => level switch
    {
        ConversationApprovalLevel.BlockAllActions or ConversationApprovalLevel.AlwaysAsk => "avares://Haven/Assets/approval-ask.svg",
        ConversationApprovalLevel.AllowBasicCommands or ConversationApprovalLevel.AutoReview => "avares://Haven/Assets/approval-review.svg",
        _ => "avares://Haven/Assets/approval-auto.svg"
    };

    private bool TryGetApprovalItem(ConversationApprovalLevel level, string path, out object? value)
    {
        value = path switch
        {
            "Key" => level.ToString(),
            "Title" => ConversationApprovalPolicyService.Label(level) + (level switch
            {
                ConversationApprovalPolicyService.DefaultLevel => " (Default)",
                ConversationApprovalLevel.AllowAllActions => " (Not Recommended)",
                _ => ""
            }),
            "Description" => ConversationApprovalPolicyService.Description(level),
            "Icon" => ApprovalIcon(level),
            "Indicator" => _optionsConversationOwner?.Current?.ApprovalPolicy?.Level == level ? "✓" : "",
            _ => null
        };
        return value is not null;
    }

    private bool TryGetConversationOptionValue(string path, out object? value)
    {
        value = null;
        switch (path)
        {
            case "Composer.CanManageGrants": value = CanManageGrants; return true;
            case "Composer.ReviewingGrants": value = HasApprovalMenu && _reviewGrants; return true;
            case "Composer.GrantSummary":
                value = _approvalCounts is { } counts
                    ? $"Thread approvals in this chat · {counts.Chat:N0}{Environment.NewLine}Always Allow in this profile · {counts.Profile:N0}" : "";
                return true;
            case "Composer.GrantChoices": value = _confirmation is null && _approvalCounts is not null; return true;
            case "Composer.GrantConfirming": value = _confirmation.HasValue; return true;
            case "Composer.GrantConfirmLabel":
                value = _confirmation == SavedApprovalAction.ClearProfile ? "Clear for this profile" : "Clear for this chat";
                return true;
            case "Composer.GrantNotice": value = _grantNotice; return true;
            case "Composer.PermissionsExpanded": value = _permissionsExpanded; return true;
            case "Composer.ScopeFieldsVisible": value = _permissionsExpanded && !RegisterVisible; return true;
            case "Composer.ShowMainOptions": value = !_permissionsExpanded; return true;
            case "Composer.ActionChoiceLabel":
                value = _draftActionMode switch
                {
                    Haven.Core.ChatActionMode.JustChat => "No tools",
                    Haven.Core.ChatActionMode.AllowBasicActions => "Low-risk tools",
                    Haven.Core.ChatActionMode.AllowAllActions => "Full tool set",
                    _ => "Unavailable"
                };
                return true;
            case "Composer.ShowPresentation": value = _source is not ChatSpaceComposerSource; return true;
            case "Composer.ShowApprovalMenu": value = HasApprovalMenu && !_reviewGrants; return true;
            case "Composer.ShowConversationOptions": value = !HasApprovalMenu; return true;
            // Both views share the original staged choices and save action.
            // Back only changes what is shown, never the opening receipt.
            case "Composer.ShowPermissionFooter":
                value = !HasApprovalMenu && !RegisterVisible && (_permissionsExpanded || PendingOptions || _optionsSaveProblem is not null); return true;
            case "Composer.OptionsTitle":
                value = HasApprovalMenu ? (_reviewGrants ? "Saved approvals" : "Permissions") : RegisterVisible ? "9to1 Tool Register" :
                    _permissionsExpanded ? "Tool availability" : "Options";
                return true;
            case "Composer.OptionsPanelWidth": value = HasApprovalMenu ? 390d : 400d; return true;
            case "Composer.CanSetApproval": value = CanSetApproval; return true;
            case "Composer.ApprovalStatus":
                value = _optionsConversationOwner?.Current switch
                {
                    { IsTemporary: true } or { ApprovalPolicy.SessionOnly: true } => "Temporary chat · this session only",
                    { IsUnpublished: true } => "Regular drafts save automatically on this device.",
                    { ApprovalPolicy.Revision: 0 } => "This chat uses the default permission.",
                    { ApprovalPolicy: not null } => "Permission saved for this chat.",
                    _ => "Checking this chat’s permissions…"
                };
                return true;
            case "Composer.ApprovalLevels": value = ApprovalLevels; return true;
            case "Composer.PermissionIcon":
                value = _source.ConversationActions?.Current is { SupportsApprovalPolicy: true, ApprovalPolicy: { } approval }
                    ? ApprovalIcon(approval.Level) : "avares://Haven/Assets/composer-permissions.svg";
                return true;
            case "Composer.PermissionsHeading":
                value = RegisterVisible ? RegisterBackLabel : _permissionsExpanded ? "Back to options" : "Tool availability";
                return true;
            case "Composer.PermissionLabel":
                if (_source.ConversationActions?.Current is { SupportsApprovalPolicy: true } current)
                {
                    value = current.ApprovalPolicy is { } labelApproval ? ConversationApprovalPolicyService.Label(labelApproval.Level) : "Permissions";
                    return true;
                }
                value = _source.ActionMode switch
                {
                    Haven.Core.ChatActionMode.JustChat => "No tools",
                    Haven.Core.ChatActionMode.AllowAllActions => "Full tool set",
                    _ => "Low-risk tools"
                };
                return true;
            case "Composer.HasConversationOptions": value = _source is not ChatSpaceComposerSource && _source.ConversationActions?.Current is not null; return true;
            case "Composer.TemporarySavePending": value = _temporaryDecision is not null; return true;
            case "Composer.TemporarySaveTicket": value = _temporaryDecision?.Ticket; return true;
            case "Composer.ShowTemporary": value = _source.ConversationActions?.Current?.ShowTemporary == true; return true;
            case "Composer.IsTemporary": value = _source.ConversationActions?.Current?.IsTemporary == true; return true;
            case "Composer.CanChangeTemporary": value = HasCurrentConversationOptions && _optionsConversationOwner?.Current?.CanChangeTemporary == true; return true;
            case "Composer.TemporaryStatus": value = _source.ConversationActions?.Current?.TemporaryStatus ?? string.Empty; return true;
            case "Composer.CanCompactContext": value = CanCompactNow; return true;
            case "Composer.HasCompactionSettings": value = HasCompactionSettings; return true;
            case "Composer.CompactionLabel":
                value = _contextPreview?.Strategy switch
                {
                    ChatCompactionStrategy.Cumulative => "Cumulative",
                    ChatCompactionStrategy.Summary => "Summary",
                    ChatCompactionStrategy.Disabled => "Off",
                    _ => "Settings"
                };
                return true;
            case "Composer.CanOpenCompactionSettings": value = CanOpenCompactionSettings; return true;
            case "Composer.CompactionStatus":
                value = HasCompactionSettings && _contextPreview?.Strategy == ChatCompactionStrategy.Disabled
                    ? "Compaction is disabled for this conversation. Choose another strategy in Settings to compact older messages."
                    : HasCompactionSettings && _contextPreview is null ? "Review this conversation’s context settings first."
                    : _source.ConversationActions?.Current?.CompactionStatus ?? string.Empty;
                return true;
            case "Composer.StorageStatus": value = _source.ConversationActions?.Current?.StorageStatus ?? string.Empty; return true;
            default: return false;
        }
    }

    private ValueTask OpenPermissionsAsync()
    {
        if (!_settingsOpen) return OpenOptionsAsync(permissions: true);
        if (!HasCurrentOptions)
            return ValueTask.FromException(new InvalidOperationException("The original conversation options are no longer current."));
        ClearRegister();
        OptionsOpenedFromPermissions = true;
        _permissionsExpanded = true;
        Refresh();
        return ValueTask.CompletedTask;
    }

    private async ValueTask SetApprovalPolicyAsync(ConversationApprovalLevel level)
    {
        var owner = _optionsConversationOwner;
        if (!CanSetApproval || owner is null || _openingApproval is not { } expected)
            throw new InvalidOperationException("The original conversation approval control is no longer available.");
        var generation = _optionsGeneration;
        var operation = Interlocked.Increment(ref _conversationOptionGeneration);
        if (Interlocked.CompareExchange(ref _activeConversationOption, operation, 0) != 0)
            throw new InvalidOperationException("A conversation option is still being saved.");
        var failures = new List<Exception>();
        Task? admitted = null;
        try
        {
            try { admitted = owner.SetApprovalPolicy(expected, level).AsTask(); }
            catch (Exception error) { failures.Add(error); }
            if (admitted is not null)
            {
                try
                {
                    if (_settingsOpen && generation == _optionsGeneration && ReferenceEquals(owner, _optionsConversationOwner))
                    {
                        _returnToDraft = true;
                        DismissOptions(restoreFocus: true);
                    }
                }
                catch (Exception error) { failures.Add(error); }
                try { await admitted.ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            }
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (Interlocked.CompareExchange(ref _activeConversationOption, 0, operation) == operation)
                        Refresh();
                }).GetTask().ConfigureAwait(false);
            }
            catch (Exception error) { failures.Add(error); }
        }
        finally { Interlocked.CompareExchange(ref _activeConversationOption, 0, operation); }
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("The original approval write or its presentation failed.", failures);
    }

    private async ValueTask RunConversationOptionAsync(bool compact)
    {
        var owner = _optionsConversationOwner;
        if (!HasCurrentConversationOptions || owner?.Current is not { } state ||
            (compact ? !CanCompactNow : !state.CanChangeTemporary))
            throw new InvalidOperationException("This conversation action is no longer available. The draft was retained.");

        var generation = _optionsGeneration;
        var operation = Interlocked.Increment(ref _conversationOptionGeneration);
        if (Interlocked.CompareExchange(ref _activeConversationOption, operation, 0) != 0)
            throw new InvalidOperationException("A conversation action is still running. The draft was retained.");
        var failures = new List<Exception>();
        Task? actual = null;
        try
        {
            // Retain the admitted task before popup dismissal can invoke focus/publication
            // callbacks. A dismissal fault must not abandon the already-running source.
            try { actual = (compact ? owner.CompactContext() : owner.SetTemporary(!state.IsTemporary)).AsTask(); }
            catch (Exception error) { failures.Add(error); }
            if (actual is not null)
            {
                try
                {
                    if (_settingsOpen && generation == _optionsGeneration && ReferenceEquals(owner, _optionsConversationOwner))
                        DismissOptions();
                }
                catch (Exception error) { failures.Add(error); }
                try { await actual.ConfigureAwait(false); }
                catch (Exception error) { failures.Add(error); }
            }
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    // Refresh may synchronously open and admit another action. Only this
                    // operation can release its marker, including in the finally below.
                    if (Interlocked.CompareExchange(ref _activeConversationOption, 0, operation) == operation)
                        Refresh();
                }).GetTask().ConfigureAwait(false);
            }
            catch (Exception error) { failures.Add(error); }
        }
        finally { Interlocked.CompareExchange(ref _activeConversationOption, 0, operation); }
        if (failures.Count == 1)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1)
            throw new AggregateException("The original conversation action or its presentation could not settle cleanly.", failures);
    }
}
