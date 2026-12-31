using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Application;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Prefabs;
using Haven.UI.Emoji;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>One authored composer chip (capability/Agent/Skill/resource or persisted attachment).</summary>
public sealed record ChatComposerChip(string Id, string Label, bool Invokable, string? IconKey = null)
{
    internal string DisplayLabel => ChatInlineChip.DisplayLabel(Label);

    internal string Icon => Id.Split(':', 2)[0] switch
    {
        "instruction" => IconKey == "plan" ? "plan" : "skills",
        "agent" => "user-check", "capability" => "plugin",
        "app" => IconKey is { Length: > 0 and <= 64 } icon &&
            icon.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
            !ReferenceEquals(Haven.UI.HavenIconCatalog.Resolve(icon), Haven.UI.HavenIconCatalog.Resolve("help-circle"))
            ? icon : "apps",
        "tab" => "window",
        _ => IconKey is "mic" or "image" or "play" ? IconKey : "file"
    };
}

/// <summary>Borrowed actual host of the existing Voice workflow. Opening presentation never
/// starts capture; its owning Start command retains device consent and call lifetime.</summary>
internal interface IChatComposerVoiceActions
{
    bool CanEnter(Guid conversationId, ModelDescriptor model);
    ValueTask Enter(Guid conversationId, ModelDescriptor model);
}

internal interface IChatComposerTaskActions
{
    bool IsApplicable { get; }
    bool IsRunning => false;
    bool CanRefreshControls => false;
    ValueTask RefreshControls() => ValueTask.FromException(new NotSupportedException("No actual task controls owner is bound."));
    // Presentation presence is distinct from admission of the current draft.
    bool HasSteerAction => CanSteer;
    bool HasQueueAction => CanQueue;
    bool CanSteer { get; }
    bool CanQueue { get; }
    bool CanStop { get; }
    bool CanPause => false;
    bool IsPassPaused => false;
    bool CanEndPass => false;
    bool CanResume => false;
    bool HasSendModePreference => false;
    TaskFollowUpMode? PreferredSendMode => null;
    bool CanSubmit => PreferredSendMode is { } mode && (mode == TaskFollowUpMode.Steer ? CanSteer : CanQueue);
    ValueTask SetPreferredSendMode(TaskFollowUpMode mode) => ValueTask.FromException(new NotSupportedException("No Space preference owner is bound."));
    ValueTask Submit(bool alternate)
    {
        if (PreferredSendMode is not { } mode)
            return ValueTask.FromException(new InvalidOperationException("Choose Steer or Queue for this Space before using the send shortcut."));
        var steer = alternate ? mode != TaskFollowUpMode.Steer : mode == TaskFollowUpMode.Steer;
        if (steer ? !CanSteer : !CanQueue)
            return ValueTask.FromException(new InvalidOperationException("The selected task submit action is unavailable. The draft was retained."));
        return steer ? Steer() : Queue();
    }
    ValueTask Pause() => ValueTask.FromException(new NotSupportedException("This task source has no original pause command."));
    ValueTask EndPass() => ValueTask.FromException(new NotSupportedException("This task source has no original End Pass command."));
    ValueTask Resume() => ValueTask.FromException(new NotSupportedException("This task source has no original resume command."));
    ValueTask Steer();
    ValueTask Queue();
    ValueTask Stop();
}

/// <summary>
/// The single shared canonical composer's data source. Each real consumer (the Haven Chat native
/// scene and the ChatSpace CUI host) supplies a live implementation; no composer state is cloned.
/// Action methods report the actual admitted operation through typed async callbacks so a caller
/// can join the real lifetime instead of swallowing it.
/// </summary>
public interface IChatComposerSource
{
    object? ActionIdentity => null;
    IChatComposerConversationActions? ConversationActions => null;
    IChatComposerHavenContext? HavenContext => null;
    bool CanRefreshTaskControls => false;
    ValueTask RefreshTaskControls() => ValueTask.FromException(new NotSupportedException("No actual task controls owner is bound."));
    bool CanEnterVoice => false;
    ValueTask EnterVoice() => ValueTask.FromException(new NotSupportedException("No actual Voice workflow owner is bound."));
    string Draft { get; set; }
    IReadOnlyList<ChatInlinePosition>? InlinePositions => null;
    void SetEditorDraft(string text, IReadOnlyList<ChatInlineChip> items) => Draft = text;
    string Placeholder { get; }
    bool IsSending { get; }
    bool CanStop => IsSending;
    string StopAccessibleName => "Stop current response";
    string StopTooltip => "Stop the active response; retain its saved input and partial reply";
    bool HasPendingMessage => !string.IsNullOrWhiteSpace(Draft);
    // Supported empty actions remain inspectable, but Can* still owns admission.
    // Task-only sources explicitly withdraw Send and project their actual task owner.
    bool HasSendAction => true;
    bool HasSteerAction => CanSteer;
    bool HasQueueAction => IsSending && CanStop && !IsEditing;
    bool CanQueue => IsSending && CanStop && HasPendingMessage && CanSend && !IsEditing;
    bool IsSafetyLocked { get; }
    bool HasAdd { get; }
    string AddAccessibleName => "Add files or actions";
    string AddTooltip => "Add files or actions";
    string AddIconSource => "avares://Haven/Assets/plus.svg";
    string SendAccessibleName => IsEditing ? "Update message" : "Send message";
    string SendTooltip => IsEditing ? "Update the message being edited" : "Send message";
    string SendShelfLabel => IsEditing ? "Update message" : "Send";
    /// <summary>Observe and dismiss the actual Attach presentation; no draft or catalogue is cloned.</summary>
    bool IsAttachOpen => false;
    ValueTask CloseAttach() => ValueTask.CompletedTask;
    bool HasSettings => true;
    ChatActionMode ActionMode => ChatActionMode.AllowBasicActions;
    GenerativeUiResponseMode ResponseMode => GenerativeUiResponseMode.Auto;
    bool HasSendModePreference => false;
    TaskFollowUpMode? PreferredSendMode => null;
    bool CanSubmit => IsSending ? CanQueue : CanSend;
    ValueTask SetPreferredSendMode(TaskFollowUpMode mode) => ValueTask.FromException(new NotSupportedException("No Space preference owner is bound."));
    bool HasFormatting => true;
    bool CanSteer => false;
    string SteerTooltip => "Use this instruction at the next tool boundary";
    bool CanPause => false;
    bool IsPassPaused => false;
    bool CanEndPass => false;
    bool CanResume => false;
    bool CanSend { get; }
    bool IsEditing { get; }
    IReadOnlyList<ChatComposerChip> Chips { get; }
    ValueTask Send();
    ValueTask Queue() => Send();
    ValueTask Submit(bool alternate) => IsSending ? Queue() : Send();
    // Sources may offer guidance in place of Send. This never enables the send command.
    string? UnavailableSubmitReason => null;
    void ExplainUnavailableSubmit() { }
    ValueTask Stop();
    ValueTask Steer() => ValueTask.FromException(new NotSupportedException("This source has no canonical task steering command."));
    ValueTask Pause() => ValueTask.FromException(new NotSupportedException("This source has no canonical task pause command."));
    ValueTask EndPass() => ValueTask.FromException(new NotSupportedException("This source has no canonical End Pass command."));
    ValueTask Resume() => ValueTask.FromException(new NotSupportedException("This source has no canonical task continuation command."));
    ValueTask Add();
    ValueTask OpenSettings();
    ValueTask CloseSettings();
    ValueTask SetActionMode(string mode);
    ValueTask SetResponseMode(string mode);
    ValueTask InvokeChip(string id);
    ValueTask RemoveChip(string id);
    ValueTask FormatSelection(string command);
    ValueTask InsertEmoji(string emoji);
    ValueTask CancelEdit();
}

/// <summary>
/// Typed CUI binding/action adapter over the shared composer. It projects the current
/// <see cref="IChatComposerSource"/> into the composer document and forwards authored commands to
/// the source. Presentation-only state (settings/emoji panels, formatting expansion) lives here,
/// not in domain. Dispatching returns the real admitted source operation instead of a swallowed
/// completed task.
/// </summary>
public sealed partial class ChatComposerBindings : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private readonly IChatComposerSource _source;
    private string _diagnostic = "";
    internal void DisplayDiagnostic(string? message)
    {
        if (_diagnostic == (message ?? "")) return;
        _diagnostic = message ?? "";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Composer.Diagnostic"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Composer.HasDiagnostic"));
    }

    internal CuiComposerInputPort? Editor { get; set; }
    internal bool CanEditItems => !_source.IsSafetyLocked && QueueOwner?.Busy != true;
    private readonly Func<object, bool>? _ownsSubmitSender;
    private readonly Func<ValueTask>? _focusDraft;
    private bool _settingsOpen;
    private bool _detachingOptions;
    private bool _floatingOptionsEntryPoint;
    private object? _optionsTarget;
    private bool _optionsFormatting;
    private bool _optionsExpanded;
    private long? _savingOptionsGeneration;
    private long _optionsGeneration;
    private ChatActionMode _draftActionMode;
    private ChatActionMode _openingActionMode;
    private HostedOptionsPort? HostedOptions => (_source as IHostedOptionsSource)?.OptionsPort;
    private ChatBranchOptions? _openingBranchOptions;
    private GenerativeUiResponseMode _openingResponseMode;
    private GenerativeUiResponseMode _draftResponseMode;
    private string? _optionsSaveProblem;
    private GenerativeUiResponseMode ResponseChoice => _openingBranchOptions is not null
        ? _draftResponseMode : _source.ResponseMode;
    internal event Action<bool>? OptionsVisibilityChanged;
    private bool _optionsDismissRestoresFocus;
    private bool _returnToDraft;
    private bool _emojiOpen;
    private EmojiCatalogueSource _emojiGroup = EmojiCatalogueSource.Groups[0];
    private bool _focused;
    private bool _expanded;
    private bool _narrow;
    private bool _compactPermissionSummary;
    // Query/cursor/page state is authored in canonical CUI via the generic runtime QueryViewport
    // (which owns the query string + opaque cursor) backed by the typed ICuiPagedSource port exposed
    // below. No application C# page/query/selection cache exists here.

    public ChatComposerBindings(IChatComposerSource source, Func<object, bool>? ownsSubmitSender = null,
        Func<ValueTask>? focusDraft = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _ownsSubmitSender = ownsSubmitSender;
        _focusDraft = focusDraft;
    }

    private bool CanOpenVoiceWorkspace => !_source.IsSafetyLocked && !_source.IsSending && !_source.IsEditing &&
        _source.HasSettings && HostedOptions?.OpenVoice is not null;

    private IReadOnlyList<CuiActionShelfItem> EligibleShelfActions()
    {
        var actions = new List<CuiActionShelfItem>(4);
        CuiActionShelfItem Item(string id, string command, string label, string icon, string tooltip) =>
            new(id, command, label, "avares://Haven/Assets/" + (icon == "send" ? "send" : "composer-" + icon) + ".svg", tooltip, ContextIdentity: _source.ActionIdentity);
        if ((!_source.IsSafetyLocked && _source.CanResume) || _source.IsPassPaused || _source.CanEndPass)
        {
            if (!_source.IsSafetyLocked && _source.CanResume)
                actions.Add(Item("resume", "composer.resume", "Resume", "resume", "Continue this same task from its approved continuation boundary"));
            if (_source.CanEndPass)
                actions.Add(Item("end-pass", "composer.end-pass", "End Pass", "stop", "End this acknowledged paused pass; retain draft and queued content"));
            return actions; // Inspection is never an invented continuation.
        }
        if (!_source.IsSafetyLocked && !_source.IsSending && _source.HasSendAction)
        {
            // A blocked press must never turn into a send when the roster or model
            // changes between pointer down and release. The shelf owns that identity.
            if (_source.UnavailableSubmitReason is { } reason)
                actions.Add(new("send-help", "composer.explain-send", "Why can’t I send?",
                    "avares://Haven/Assets/info.svg", reason, ContextIdentity: _source.ActionIdentity));
            else
                actions.Add(Item("send", "composer.send", _source.SendShelfLabel, "send", _source.SendTooltip));
        }
        // Don't put an unavailable action ahead of Stop. As soon as there is
        // a follow-up, honour the same live preference that determines Enter.
        var canStop = _source.CanStop;
        var steer = !_source.IsSafetyLocked && _source.HasSteerAction;
        var queue = !_source.IsSafetyLocked && _source.HasQueueAction;
        var canSteer = steer && _source.CanSteer;
        var canQueue = queue && _source.CanQueue;
        var stopFirst = canStop && !canQueue && !canSteer;
        var preferQueue = canQueue && (!canSteer || _source.PreferredSendMode == TaskFollowUpMode.Queue);
        if (stopFirst) actions.Add(Item("stop", "composer.stop", _source.StopAccessibleName, "stop", _source.StopTooltip));
        var queued = Item("queue", "composer.queue", _source.IsSending ? "Queue" : "Save for later", "queue",
            _source.IsSending ? "Queue for the next turn" : "Save this text as a follow-up without sending it");
        if (preferQueue) actions.Add(queued);
        if (steer) actions.Add(Item("steer", "composer.steer", "Steer", "steer", _source.SteerTooltip));
        if (queue && !preferQueue) actions.Add(queued);
        if (canStop && !stopFirst) actions.Add(Item("stop", "composer.stop", _source.StopAccessibleName, "stop", _source.StopTooltip));
        if (!_source.IsSafetyLocked && _source.CanEnterVoice)
            actions.Add(new("voice", "composer.voice", "Voice", "avares://Haven/Assets/composer-voice.svg",
                "Open Voice in this conversation. Start controls capture.", ContextIdentity: _source.ActionIdentity));
        else if (CanOpenVoiceWorkspace)
            actions.Add(Item("voice-workspace", "composer.open-voice", "Voice & Vision", "voice",
                "Open Voice & Vision in a new tab. Recording stays off until you start it."));
        return actions;
    }

    /// <summary>Observed focus on the real composer input; drives compact/expanded formatting.</summary>
    internal bool IsFocused
    {
        get => _focused;
        set
        {
            if (_focused == value) return;
            _focused = value;
            if (value) _expanded = true;
            Refresh();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IChatComposerSource Source => _source;

    internal void SetFloatingOptionsEntryPoint(bool value)
    {
        if (_floatingOptionsEntryPoint == value) return;
        _floatingOptionsEntryPoint = value; Refresh();
    }

    internal double ControlSize => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? 44d : 36d;
    private bool HasCarousel => EligibleShelfActions().Count > 1;
    private double ShelfHeight => ControlSize + (HasCarousel ? 10 : 0);
    private double ActionDiameter => ControlSize == 36 && HasCarousel ? 32 : ControlSize;

    internal bool IsLayoutExpanded => _settingsOpen ? _optionsExpanded :
        _focused || _source.IsAttachOpen || _source.HasPendingMessage || _source.IsSending ||
        _source.Chips.Count > 0 || _emojiOpen || _source.HavenContext is { HasContext: true } ||
        _source.HasSendModePreference || _source.IsEditing;

    // The retained input only needs provisional clearances for the first measure.
    // Its side controls supply their actual measured widths once arranged.
    internal Thickness EditorInsets(double expansion, double left, double right)
    {
        var shift = Math.Clamp((expansion - .43) / .57, 0d, 1d);
        var side = 1d - shift * shift * (3 - 2 * shift);
        return new Thickness(4 + left * side, 0, 4 + right * side, (ShelfHeight + 1) * expansion);
    }

    private bool ShowFormatting => !_source.IsSafetyLocked && _source.HasFormatting && _expanded && (_focused || _emojiOpen);

    internal void SetViewportWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return;
        var narrow = width < 420;
        var compactPermissionSummary = width < 540;
        if (_narrow == narrow && _compactPermissionSummary == compactPermissionSummary) return;
        _narrow = narrow;
        _compactPermissionSummary = compactPermissionSummary;
        Refresh();
    }

    public bool TryGetValue(string path, out object? value)
    {
        if (path.StartsWith("Context.", StringComparison.Ordinal)) return ContextValue(path, out value);
        if (path.StartsWith("Translate.", StringComparison.Ordinal)) return TranslationValue(path, out value);
        if (TryGetConversationOptionValue(path, out value) || TryReadQueue(path, out value) ||
            TryReadRegister(path, out value)) return true;
        if (TryGetHavenContextValue(path, out value)) return true;
        value = null;
        const string actionChoice = "Composer.ActionChoice.";
        const string responseChoice = "Composer.ResponseChoice.";
        const string responseIndicator = "Composer.ResponseIndicator.";
        if (path.StartsWith(actionChoice, StringComparison.Ordinal))
        {
            value = path[actionChoice.Length..] == _draftActionMode.ToString();
            return true;
        }
        if (path.StartsWith(responseChoice, StringComparison.Ordinal))
        {
            value = path[responseChoice.Length..] == ResponseChoice.ToString();
            return true;
        }
        if (path.StartsWith(responseIndicator, StringComparison.Ordinal))
        {
            value = path[responseIndicator.Length..] == ResponseChoice.ToString() ? "✓" : string.Empty;
            return true;
        }
        switch (path)
        {
            case "Composer.ResponseLabel": value = ResponsePresentationLabel; return true;
            case "Composer.OptionsScope":
                value = _optionsConversationOwner?.Current switch
                {
                    { IsTemporary: true } => "Temporary · this session",
                    { IsUnpublished: true } => "New draft",
                    _ => _openingBranchOptions is not null ? "This branch" : "This session"
                };
                return true;
            case "Composer.OptionsSaveNote": value = OptionsSaveNote; return true;
            case "Composer.OptionsSaveLabel": value = _savingOptionsGeneration == _optionsGeneration
                ? "Saving…" : _openingBranchOptions is not null ? "Save changes" : "Apply"; return true;
            case "Composer.ResponseAccessibleLabel": value = "Response presentation: " + ResponsePresentationLabel; return true;
            case "Composer.CanRefreshTaskControls": value = _source.CanRefreshTaskControls; return true;
            case "Composer.ActionShelf": value = EligibleShelfActions(); return true;
            case "Composer.HasActionShelf": value = EligibleShelfActions().Count > 0; return true;
            case "Composer.IsExpanded": value = IsLayoutExpanded; return true;
            case "Composer.ControlSize": value = ControlSize; return true;
            case "Composer.ActionSize": value = ActionDiameter; return true;
            case "Composer.ActionRadius": value = new CornerRadius(ActionDiameter / 2); return true;
            case "Composer.ActionWidth": value = HasCarousel ? ActionDiameter + 76 : ActionDiameter; return true;
            case "Composer.ActionInset": value = HasCarousel ? 28d : 0d; return true;
            case "Composer.LeadingMargin": value = new Thickness(0, 0, 0, (ShelfHeight - ControlSize) / 2); return true;
            case "Composer.PreviewInset": value = ActionDiameter + 22; return true;
            case "Composer.DotsTop": value = ShelfHeight - 9; return true;
            case "Composer.ShelfHeight": value = ShelfHeight; return true;
            case "Composer.NextInset": value = ActionDiameter + 50; return true;
            case "Composer.InitialInsets": value = EditorInsets(IsLayoutExpanded ? 1 : 0,
                _source.HasAdd ? ControlSize : 0, _compactPermissionSummary ? 88 : 210); return true;
            case "Composer.SurfacePadding": value = new Thickness(6, 4, 6, 4); return true;
            case "Composer.SurfaceRadius": value = new CornerRadius(23); return true;
            case "Composer.DraftPadding": value = new Thickness(5, 6); return true;
            case "Composer.DraftMinimumHeight": value = ControlSize; return true;
            case "Composer.ControlGap": value = _narrow ? 0d : 3d; return true;
            case "Composer.EditorText":
                value = Editor?.Project(_source.Draft, _source.Chips) ?? _source.Draft;
                return true;
            case "Composer.Draft":
                value = _source.Draft;
                return true;
            case "Composer.Placeholder":
                value = _source.Placeholder;
                return true;
            case "Composer.DismissFormatting": value = _source.IsSending || _source.IsSafetyLocked; return true;
            case "Composer.CanEditDraft": value = !_source.IsSafetyLocked && QueueOwner?.Busy != true; return true;
            case "Composer.CanAdd": value = CanEditItems && _source.HasAdd; return true;
            case "Composer.CanSend":
                value = !_source.IsSafetyLocked && _source.CanSend;
                return true;
            case "Composer.ShowSend":
                value = !_source.IsSafetyLocked && !_source.IsSending && _source.HasPendingMessage && _source.CanSend;
                return true;
            case "Composer.HasAdd": value = _source.HasAdd; return true;
            case "Composer.AddAccessibleName": value = _source.AddAccessibleName; return true;
            case "Composer.AddTooltip": value = _source.AddTooltip; return true;
            case "Composer.AddIconSource": value = _source.AddIconSource; return true;
            case "Composer.FileDropLabel":
                value = _source.ConversationActions?.Current?.IsTemporary == true
                    ? "Turn off Temporary to attach files" : "Drop to attach";
                return true;
            case "Composer.FileDropTarget": value = _fileTarget; return true;
            case "Composer.DocumentPending": value = _documentDecision is not null; return true;
            case "Composer.DocumentDecision": value = _documentDecision; return true;
            case "Composer.DocumentSummary": value = _documentDecision?.Summary ?? ""; return true;
            case "Composer.Diagnostic": value = _diagnostic; return true;
            case "Composer.HasDiagnostic": value = _diagnostic.Length != 0; return true;
            case "Composer.FileDropNotice": value = CurrentFileNotice; return true;
            case "Composer.HasFileDropNotice": value = CurrentFileNotice.Length > 0; return true;
            case "Composer.IsAttachOpen": value = _source.IsAttachOpen; return true;
            case "Composer.HasSettings": value = _source.HasSettings && !_floatingOptionsEntryPoint; return true;
            case "Composer.HasPermissionSummary": value = _source.HasSettings &&
                (_floatingOptionsEntryPoint || _source.ConversationActions?.Current?.SupportsApprovalPolicy == true); return true;
            case "Composer.ShowPermissionSummaryText": value = !_compactPermissionSummary; return true;
            case "Composer.PermissionSummaryAccessibleName":
                TryGetConversationOptionValue("Composer.PermissionLabel", out var permissionLabel);
                value = (_source.ConversationActions?.Current?.SupportsApprovalPolicy == true ? "Permissions: " : "Tool availability: ") + permissionLabel;
                return true;
            case "Composer.HasSendModePreference": value = _source.HasSendModePreference; return true;
            case "Composer.PreferredSendModeLabel":
                value = _source.PreferredSendMode switch
                {
                    TaskFollowUpMode.Queue when !_source.HasQueueAction => "Queue (unavailable)",
                    TaskFollowUpMode.Steer when !_source.HasSteerAction => "Steer (unavailable)",
                    { } mode => mode.ToString(),
                    _ => "Choose send action"
                };
                return true;
            case "Composer.CanSteer": value = !_source.IsSafetyLocked && _source.CanSteer; return true;
            case "Composer.CanPause": value = _source.CanPause; return true;
            case "Composer.CanResume": value = !_source.IsSafetyLocked && _source.CanResume; return true;
            case "Composer.CanQueue":
                value = !_source.IsSafetyLocked && _source.CanQueue;
                return true;
            case "Composer.StopAccessibleName": value = _source.StopAccessibleName; return true;
            case "Composer.StopTooltip": value = _source.StopTooltip; return true;
            case "Composer.CanStop":
                value = _source.CanStop;
                return true;
            case "Composer.IsEditing":
                value = _source.IsEditing;
                return true;
            case "Composer.SendLabel":
                value = _source.IsEditing ? "Update" : "Send";
                return true;
            case "Composer.SendAccessibleName":
                value = _source.SendAccessibleName;
                return true;
            case "Composer.SendTooltip":
                value = _source.SendTooltip;
                return true;
            case "Composer.ShowFormatting":
                value = _settingsOpen ? _optionsFormatting : ShowFormatting;
                return true;
            case "Composer.HasPermissionChanges": value = CanSaveOptions; return true;
            case "Composer.ShowSettings":
                value = _settingsOpen;
                return true;
            case "Composer.ShowEmoji":
                value = !_source.IsSafetyLocked && _emojiOpen;
                return true;
            case "Composer.EmojiCatalogueSource":
                // Typed data-only port for the runtime QueryViewport. Query filtering/pagination
                // operate on the FULL catalogue (including flags and trigger-excluded sequences);
                // the neutral allowlist/flag/suggestive filters apply only to the random-trigger
                // icon pool, never to the picker path.
                value = _emojiGroup;
                return true;
            case "Composer.EmojiGroups":
                value = EmojiCatalogueSource.Groups;
                return true;
            case "Composer.EmojiIconCandidates":
                // Read-only catalogue eligibility: the random-trigger pool. CUI owns the
                // choose-once selection; this is only a bounded non-I/O typed query.
                value = ComposerEmojiIconPool.Candidates;
                return true;
            case "Composer.EmojiFontFamily":
                value = ComposerEmojiFontFamily.Resolve();
                return true;
            default:
                return false;
        }
    }

    public bool TrySetValue(string path, object? value)
    {
        if (path.StartsWith("Translate.", StringComparison.Ordinal)) return SetTranslationValue(path, value);
        if (TrySetHavenContextValue(path, value)) return true;
        if (path == "Composer.RegisterFilter") return ChangeRegisterFilter(value);
        if (path is "Composer.Draft" or "Composer.EditorText")
        {
            if (!CanEditItems) return Editor?.WritingPlain == true;
            _fileNotice = "";
            _noticeOwner = null;
            var raw = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (path == "Composer.EditorText" && Editor is { } editor)
            {
                var text = editor.AcceptEditorText(raw, out var removed);
                _source.SetEditorDraft(text, editor.InlineItems);
                editor.ActOnChips(removed);
            }
            else _source.Draft = raw;
            Refresh();
            return true;
        }
        return false;
    }

    /// <summary>
    /// The typed, data-only paged query port consumed by the runtime QueryViewport. It adapts the
    /// pure <see cref="ComposerEmojiCatalogueQuery"/> engine to the generic
    /// <see cref="ICuiPagedSource"/> contract. This is immutable catalogue data projection, never
    /// per-view page/query/cursor state.
    /// </summary>
    private sealed record EmojiCatalogueSource(string Icon, string? Group) : ICuiPagedSource
    {
        public static readonly EmojiCatalogueSource[] Groups =
        [
            new("🗂️", null), new("🙂", "Smileys & Emotion"), new("👋", "People & Body"),
            new("🐻", "Animals & Nature"), new("🍎", "Food & Drink"), new("🚗", "Travel & Places"),
            new("⚽", "Activities"), new("💡", "Objects"), new("💛", "Symbols"), new("🏁", "Flags")
        ];
        public string Label => Group ?? "All emoji";

        public CuiPagedResult Evaluate(string? query, CuiPageCursor? cursor)
        {
            var result = ComposerEmojiCatalogueQuery.Evaluate(
                query, cursor is null ? null : new ComposerEmojiCatalogueQuery.Cursor(cursor.Offset), Group);
            return new CuiPagedResult(
                result.Items.Cast<object>().ToArray(),
                result.TotalCount,
                result.StartOffset,
                result.Prev is null ? null : new CuiPageCursor(result.Prev.Value.Offset),
                result.Next is null ? null : new CuiPageCursor(result.Next.Value.Offset));
        }
    }

    public bool? IsActionAvailable(string command)
    {
        if (IsBlockedBySafetyLock(command)) return false;
        if (command == "composer.confirm-temporary-save") return _temporaryDecision is not null && !_source.IsSafetyLocked;
        if (command == "composer.cancel-temporary-save") return _temporaryDecision is not null;
        if (command == "composer.share-once") return _documentDecision is not null && !_source.IsSafetyLocked;
        if (command == "composer.cancel-share") return _documentDecision is not null;
        if (QueueCommand(command)) return !_source.IsSafetyLocked && QueueOwner is { Busy: false };
        if (command.StartsWith("composer.translate-", StringComparison.Ordinal)) return TranslationAvailable(command);
        if (command.StartsWith("composer.haven-context-", StringComparison.Ordinal))
            return IsHavenContextActionAvailable(command);
        return command switch
        {
            "composer.refresh-task-controls" => _source.CanRefreshTaskControls,
            "composer.submit" => _source.CanSubmit,
            "composer.explain-send" => _source.UnavailableSubmitReason is not null,
            "composer.prefer-steer" => _source.HasSendModePreference && _source.HasSteerAction,
            "composer.prefer-queue" => _source.HasSendModePreference && _source.HasQueueAction,
            "composer.send" => !_source.IsSending && _source.HasPendingMessage && _source.CanSend,
            "composer.queue" => _source.HasPendingMessage && _source.CanQueue,
            "composer.voice" => _source.CanEnterVoice,
            "composer.open-voice" => CanOpenVoiceWorkspace,
            "composer.end-pass" => _source.CanEndPass,
            "composer.stop" => _source.CanStop,
            "composer.steer" => _source.HasPendingMessage && _source.CanSteer,
            "composer.pause" => _source.CanPause,
            "composer.resume" => _source.CanResume,
            "composer.add" => _source.HasAdd,
            "composer.close-attach" or "composer.close-emoji" or "composer.focus-draft" => true,
            "composer.emoji" or "composer.emoji-toggle" or "composer.emoji-search" or "composer.emoji-group" or "composer.emoji-insert" => _source.HasFormatting,
            "composer.settings" or "composer.permissions" => _source.HasSettings,
            "composer.toggle-permissions" => HasCurrentOptions,
            "composer.tool-scope" => HasCurrentOptions && HasApprovalMenu && !_reviewGrants,
            "composer.review-grants" => CanManageGrants && !_reviewGrants,
            "composer.back-to-permissions" => HasApprovalMenu && _reviewGrants,
            "composer.forget-chat-grants" or "composer.forget-profile-grants" =>
                CanManageGrants && _reviewGrants && _approvalCounts is not null && _confirmation is null,
            "composer.cancel-clear" or "composer.confirm-clear" => CanManageGrants && _reviewGrants && _confirmation.HasValue,
            "composer.set-approval-policy" => CanSetApproval && !_reviewGrants,
            "composer.temporary" => HasCurrentConversationOptions && _optionsConversationOwner?.Current?.CanChangeTemporary == true,
            "composer.compact-context" => CanCompactNow,
            "composer.compaction-settings" => CanOpenCompactionSettings,
            "composer.register-open" => CanInspectRegister && !RegisterVisible,
            "composer.register-permissions" => CanOpenRegisterPermissions,
            "composer.register-select" => RegisterCurrent,
            "composer.cancel-options" => _settingsOpen && _savingOptionsGeneration != _optionsGeneration,
            "composer.save-options" => CanSaveOptions,
            "composer.set-action-mode" or "composer.set-response-mode" => CanEditOptions,
            _ => true
        };
    }

    // The source remains authoritative. A control issued before the lock cannot mutate the
    // draft or admit new work after it; the exact owner's Stop/Pause/End Pass remain available.
    private bool IsBlockedBySafetyLock(string command) => _source.IsSafetyLocked && command is
        "composer.submit" or "composer.send" or "composer.queue" or "composer.steer" or "composer.resume" or
        "composer.voice" or "composer.add" or "composer.remove-chip" or "composer.format" or
        "composer.emoji" or "composer.emoji-toggle" or "composer.emoji-search" or "composer.emoji-group" or "composer.emoji-insert" or "composer.cancel-edit" or
        "composer.temporary" or "composer.compact-context" or "composer.compaction-settings" or
        "composer.register-permissions" or "composer.set-approval-policy";

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (command is "composer.confirm-temporary-save" or "composer.cancel-temporary-save")
            return AnswerTemporarySave(command == "composer.confirm-temporary-save", parameter);
        if (command is "composer.share-once" or "composer.cancel-share") return AnswerDocument(command, parameter);
        if (command is "composer.context-toggle" or "composer.context-dismiss" or "composer.context-remove")
            return ContextAction(command, parameter);
        if (QueueCommand(command)) return DispatchQueueAction(command, parameter);
        if (IsBlockedBySafetyLock(command) || command == "composer.add" && (!CanEditItems || !_source.HasAdd))
            return ValueTask.FromException(new InvalidOperationException("This conversation action is no longer available. The draft was retained."));
        if (command.StartsWith("composer.haven-context-", StringComparison.Ordinal))
            return DispatchHavenContextAsync(command, parameter);
        if (command.StartsWith("composer.translate-", StringComparison.Ordinal)) return TranslateAction(command, parameter);
        switch (command)
        {
            case "composer.submit" when parameter is CuiInputSubmitRequest request && _ownsSubmitSender?.Invoke(request.Sender) == true &&
                request.Key == Avalonia.Input.Key.Enter && (request.Modifiers is CuiInputSubmitModifiers.None or CuiInputSubmitModifiers.Control or CuiInputSubmitModifiers.Alt):
                if (_source.CanSubmit) return _source.Submit(request.Alt);
                // A valid Enter without an available command has not invoked
                // any owner. Keep the draft and leave shutdown unencumbered.
                _source.ExplainUnavailableSubmit();
                request.DeclineBeforeDispatch();
                return ValueTask.CompletedTask;
            case "composer.prefer-steer" when IsActionAvailable(command) == true:
                return _source.SetPreferredSendMode(TaskFollowUpMode.Steer);
            case "composer.prefer-queue" when IsActionAvailable(command) == true:
                return _source.SetPreferredSendMode(TaskFollowUpMode.Queue);
            case "composer.explain-send":
                if (_source.UnavailableSubmitReason is not null) _source.ExplainUnavailableSubmit();
                return ValueTask.CompletedTask;
            case "composer.send" when IsActionAvailable(command) == true:
                return _source.Send();
            case "composer.queue" when IsActionAvailable(command) == true:
                return _source.Queue();
            case "composer.refresh-task-controls" when _source.CanRefreshTaskControls:
                return _source.RefreshTaskControls();
            case "composer.end-pass" when _source.CanEndPass:
                return _source.EndPass();
            case "composer.open-voice" when CanOpenVoiceWorkspace && HostedOptions?.OpenVoice is { } openVoice:
                if (!openVoice()) DisplayDiagnostic("Voice could not open from this tab. Reopen the chat.");
                return ValueTask.CompletedTask;
            case "composer.voice" when _source.CanEnterVoice:
                return _source.EnterVoice();
            case "composer.stop" when _source.CanStop:
                return StopProjectedAsync();
            case "composer.steer" when IsActionAvailable(command) == true:
                return _source.Steer();
            case "composer.pause" when _source.CanPause:
                return _source.Pause();
            case "composer.resume" when _source.CanResume:
                return _source.Resume();
            case "composer.submit" or "composer.prefer-steer" or "composer.prefer-queue" or "composer.send" or "composer.queue" or "composer.stop" or "composer.steer" or "composer.pause" or "composer.resume":
                return ValueTask.FromException(new InvalidOperationException("This conversation action is no longer available."));
            case "composer.add":
                return ChangeAttachVisibilityAsync(open: true);
            case "composer.close-attach":
                return ChangeAttachVisibilityAsync(open: false);
            case "composer.focus-draft":
                return _focusDraft?.Invoke() ?? ValueTask.CompletedTask;
            case "composer.settings" when _source.HasSettings:
                return _settingsOpen ? CancelOptions() : OpenOptionsAsync(token: cancellationToken);
            case "composer.permissions" when _source.HasSettings:
                return OpenPermissionsAsync();
            case "composer.tool-scope" when HasCurrentOptions && HasApprovalMenu && !_reviewGrants:
                ResetGrantReview();
                OptionsOpenedFromPermissions = false;
                _permissionsExpanded = true;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.review-grants":
                return ReviewGrantsAsync(SavedApprovalAction.Inspect);
            case "composer.back-to-permissions" when HasApprovalMenu && _reviewGrants:
                ResetGrantReview();
                RefreshOptionsPage();
                return ValueTask.CompletedTask;
            case "composer.forget-chat-grants" or "composer.forget-profile-grants":
                if (_confirmation is null) PrepareGrantClear(command == "composer.forget-chat-grants"
                    ? SavedApprovalAction.ClearChat : SavedApprovalAction.ClearProfile);
                return ValueTask.CompletedTask;
            case "composer.cancel-clear":
                if (_confirmation.HasValue) PrepareGrantClear(null);
                return ValueTask.CompletedTask;
            case "composer.confirm-clear":
                return _confirmation is { } requested ? ReviewGrantsAsync(requested) : ValueTask.CompletedTask;
            case "composer.register-open":
                return InspectRegisterAsync(cancellationToken);
            case "composer.register-select":
                ShowRegisterItem(parameter);
                return ValueTask.CompletedTask;
            case "composer.toggle-permissions" when HasCurrentOptions:
                if (RegisterVisible) { RegisterBack(); return ValueTask.CompletedTask; }
                _permissionsExpanded = !_permissionsExpanded;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.set-approval-policy" when CanSetApproval && !_reviewGrants && parameter is string approvalLevel &&
                Enum.TryParse<ConversationApprovalLevel>(approvalLevel, out var selectedApproval) && Enum.IsDefined(selectedApproval) &&
                approvalLevel == selectedApproval.ToString():
                return SetApprovalPolicyAsync(selectedApproval);
            case "composer.set-approval-policy":
                return ValueTask.FromException(new InvalidOperationException("The original conversation approval choice is unavailable."));
            case "composer.temporary":
                return RunConversationOptionAsync(compact: false);
            case "composer.compact-context":
                return RunConversationOptionAsync(compact: true);
            case "composer.compaction-settings":
                return OpenChatSettingsAsync(ChatOptionsDestination.Compaction, cancellationToken);
            case "composer.register-permissions":
                return OpenChatSettingsAsync(ChatOptionsDestination.Permissions, cancellationToken);
            case "composer.cancel-options":
                return CancelOptions();
            case "composer.set-action-mode" when CanEditOptions && parameter is string mode &&
                Enum.TryParse<ChatActionMode>(mode, out var selected) && Enum.IsDefined(selected):
                _draftActionMode = selected;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.save-options" when CanSaveOptions:
                return SaveOptionsAsync(cancellationToken);
            case "composer.set-response-mode" when CanEditOptions && parameter is string response &&
                Enum.TryParse<GenerativeUiResponseMode>(response, out var selectedResponse) && Enum.IsDefined(selectedResponse):
                if (_openingBranchOptions is null) return SetResponseModeAsync(response);
                _draftResponseMode = selectedResponse;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.invoke-chip" when parameter is string id:
                return _source.InvokeChip(id);
            case "composer.remove-chip" when parameter is string id:
                return _source.RemoveChip(id);
            case "composer.format" when parameter is "Link":
                return OpenLinkFormatting?.Invoke() ?? ValueTask.FromException(new InvalidOperationException(
                    "Link formatting requires the live composer input."));
            case "composer.format" when parameter is string formatCommand:
                return _source.FormatSelection(formatCommand);
            case "composer.close-emoji":
                if (_emojiOpen)
                {
                    _emojiOpen = false;
                    Refresh();
                }
                return ValueTask.CompletedTask;
            case "composer.emoji" or "composer.emoji-toggle":
                _emojiOpen = !_emojiOpen;
                if (_emojiOpen) _expanded = true;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.emoji-group" when _emojiOpen && _source.HasFormatting &&
                parameter is string group && EmojiCatalogueSource.Groups.FirstOrDefault(x => x.Label == group) is { } selected:
                _emojiGroup = selected;
                Refresh();
                return ValueTask.CompletedTask;
            case "composer.emoji-insert" when parameter is string emoji:
                return InsertEmojiProjectedAsync(emoji);
            case "composer.cancel-edit":
                return _source.CancelEdit();
            default:
                return ValueTask.FromException(new InvalidOperationException($"Chat composer CUI command '{command}' is not owned by the shared composer."));
        }
    }

    private async ValueTask ChangeAttachVisibilityAsync(bool open)
    {
        // Join the original presentation operation before refreshing the authored mutual-exclusion
        // effects. Neither path writes the draft, selection, chips or conversation permissions.
        await (open ? _source.Add() : _source.CloseAttach()).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(Refresh).GetTask().ConfigureAwait(false);
    }

    private async ValueTask StopProjectedAsync()
    {
        Exception? sourceFailure = null;
        try { await _source.Stop().ConfigureAwait(false); }
        catch (Exception error) { sourceFailure = error; }
        try
        {
            // Cancellation admission can settle before the active producer acknowledges it.
            // Re-read the same live source now so retired Stop/Queue controls withdraw even
            // if no further stream event arrives. This does not assert producer completion.
            await Dispatcher.UIThread.InvokeAsync(Refresh).GetTask().ConfigureAwait(false);
        }
        catch (Exception projectionFailure) when (sourceFailure is not null)
        {
            throw new AggregateException("The original stop and its projection both failed.", sourceFailure, projectionFailure);
        }
        if (sourceFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(sourceFailure).Throw();
    }

    private ChatCompactionPolicy? _contextPreview;

    private async ValueTask OpenOptionsAsync(bool permissions = false, CancellationToken token = default)
    {
        if (_detachingOptions) return;
        var generation = ++_optionsGeneration;
        ClearRegister();
        _returnToDraft = false;
        ResetGrantReview();
        OptionsOpenedFromPermissions = permissions;
        _optionsDismissRestoresFocus = false;
        _openingActionMode = _draftActionMode = _source.ActionMode;
        _openingBranchOptions = HostedOptions?.Observe();
        _contextPreview = null;
        _openingResponseMode = _draftResponseMode = _source.ResponseMode;
        _optionsSaveProblem = null;
        _optionsTarget = _source.ActionIdentity;
        var conversationOwner = _optionsConversationOwner = _source.ConversationActions;
        _openingApproval = null;
        _permissionsExpanded = permissions;
        _optionsExpanded = IsLayoutExpanded;
        _optionsFormatting = ShowFormatting;
        _settingsOpen = true;
        _emojiOpen = false;
        try
        {
            await _source.OpenSettings();
            if (generation != _optionsGeneration || !_settingsOpen) return;
            if (!HasCurrentOptions || !ReferenceEquals(conversationOwner, _source.ConversationActions))
            {
                DismissOptions();
                return;
            }
            if (conversationOwner is not null) await conversationOwner.RefreshAsync();
            if (generation != _optionsGeneration || !_settingsOpen) return;
            if (!HasCurrentOptions || !ReferenceEquals(conversationOwner, _source.ConversationActions))
            {
                DismissOptions();
                return;
            }
            if (!permissions && HasCompactionSettings && _openingBranchOptions is { } target &&
                HostedOptions?.ReadCompaction is { } read)
            {
                ChatCompactionPolicy? saved;
                try { saved = await read(target, token); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // Settings stays reachable to explain or repair an unavailable
                    // policy. Never replace an unreadable choice with a default.
                    saved = null;
                }
                if (generation != _optionsGeneration || !_settingsOpen) return;
                if (!HasCurrentOptions || !ReferenceEquals(target, _openingBranchOptions))
                {
                    DismissOptions();
                    return;
                }
                _contextPreview = saved;
            }
            _openingApproval = conversationOwner?.Current?.ApprovalPolicy;
            RefreshSource();
            if (_settingsOpen) OptionsVisibilityChanged?.Invoke(true);
        }
        catch
        {
            if (generation == _optionsGeneration) DismissOptions();
            throw;
        }
    }

    private bool SameOptions => _openingActionMode == _source.ActionMode &&
        ReferenceEquals(_openingBranchOptions, HostedOptions?.Observe()) &&
        (_openingBranchOptions is null || _openingResponseMode == _source.ResponseMode);

    private bool HasCurrentOptions => _settingsOpen && _source.HasSettings &&
        Equals(_optionsTarget, _source.ActionIdentity) && SameOptions;

    internal void RefreshSource()
    {
        if (_settingsOpen && (!_source.HasSettings || !Equals(_optionsTarget, _source.ActionIdentity) ||
            (_savingOptionsGeneration != _optionsGeneration && !SameOptions) ||
            // A synchronous policy write can publish the new value before the
            // command returns its task. Let that command close its own popup.
            (HasApprovalMenu && Volatile.Read(ref _activeConversationOption) == 0 &&
                _openingApproval is not null && _openingApproval != _optionsConversationOwner?.Current?.ApprovalPolicy)))
            DismissOptions();
        else
            Refresh();
    }

    private bool PendingOptions => _draftActionMode != _openingActionMode ||
        _openingBranchOptions is not null && _draftResponseMode != _openingResponseMode;

    private bool CanEditOptions => HasCurrentOptions && !HasApprovalMenu && !_source.IsSafetyLocked &&
        _savingOptionsGeneration is null && _optionsSaveProblem is null &&
        (_openingBranchOptions is null || !_source.IsSending);

    private bool CanSaveOptions => CanEditOptions && PendingOptions;
    private bool HasCompactionSettings => _openingBranchOptions?.Conversation.SpaceId == SpaceRegistry.ChatSpaceId &&
        HostedOptions?.OpenSettings is not null;
    private bool CanOpenCompactionSettings => HasCompactionSettings && CanEditOptions && !PendingOptions;
    private bool CanCompactNow => HasCurrentConversationOptions &&
        (!HasCompactionSettings || _contextPreview?.Strategy is ChatCompactionStrategy.Cumulative or ChatCompactionStrategy.Summary) &&
        _optionsConversationOwner?.Current?.CanCompactContext == true;

    private async ValueTask OpenChatSettingsAsync(ChatOptionsDestination destination, CancellationToken token)
    {
        var permissions = destination == ChatOptionsDestination.Permissions;
        if (!(permissions ? CanOpenRegisterPermissions : CanOpenCompactionSettings && !RegisterVisible) ||
            HostedOptions?.OpenSettings is not { } open || _openingBranchOptions is not { } target) return;
        var preview = _register;
        var generation = _optionsGeneration;
        _savingOptionsGeneration = generation;
        bool Current() => generation == _optionsGeneration && HasCurrentOptions && !HasApprovalMenu &&
            !_source.IsSafetyLocked && !_source.IsSending && ReferenceEquals(_openingBranchOptions, target) &&
            ReferenceEquals(preview, _register);
        try
        {
            var problem = await open(destination, target, Current, token);
            if (!Current()) return;
            if (problem is not null)
            {
                if (permissions) _register = ChatToolRegisterPreview.Unavailable(problem);
                else _optionsSaveProblem = problem;
                return;
            }
            DismissOptions();
            await _source.CloseSettings();
        }
        finally
        {
            if (_savingOptionsGeneration == generation) _savingOptionsGeneration = null;
            if (_optionsGeneration == generation) Refresh();
        }
    }

    private string OptionsSaveNote => _optionsSaveProblem ??
        (_source.IsSafetyLocked ? "This chat is locked." :
        _openingBranchOptions is not null && _source.IsSending ? "Wait for the response to finish." :
        _draftActionMode == ChatActionMode.AllowAllActions ? "The full tool set is available until you leave this chat." :
        _openingBranchOptions is null ? "Applies to this session only." :
        "Changes apply to this branch after you save.");

    internal long OptionsGeneration => _optionsGeneration;

    internal bool ConsumeDraftFocus()
    {
        var restore = _returnToDraft;
        _returnToDraft = false;
        return restore;
    }

    internal bool ConsumeOptionsFocusRestoration()
    {
        var restore = _optionsDismissRestoresFocus;
        _optionsDismissRestoresFocus = false;
        return restore;
    }

    internal void DismissOptions() => DismissOptions(restoreFocus: false);

    internal void DismissOptions(bool restoreFocus)
    {
        if (!_settingsOpen) return;
        _optionsDismissRestoresFocus = restoreFocus;
        // Withdraw commands immediately. The overlay detaches its descendants
        // synchronously and may return focus to this composer part way through.
        // Rebinding then changes the visible cells under the native tree walk.
        // Coalesce those notifications until the panel is back in its slot.
        _settingsOpen = false;
        _detachingOptions = true;
        try { OptionsVisibilityChanged?.Invoke(false); }
        finally
        {
            _detachingOptions = false;
            _optionsTarget = null;
            _openingBranchOptions = null;
            ClearRegister();
            _contextPreview = null;
            _optionsSaveProblem = null;
            _optionsConversationOwner = null;
            _openingApproval = null;
        }
        Refresh();
    }

    private ValueTask CancelOptions()
    {
        if (!_settingsOpen || _savingOptionsGeneration == _optionsGeneration) return ValueTask.CompletedTask;
        DismissOptions(restoreFocus: true);
        return _source.CloseSettings();
    }

    private async ValueTask SaveOptionsAsync(CancellationToken cancellationToken)
    {
        // Admit exactly one write on this gesture, before any focus or projection callback
        // can switch the current conversation. A late completion cannot close a newer edit.
        var generation = _optionsGeneration;
        _savingOptionsGeneration = generation;
        try
        {
            if (_openingBranchOptions is { } target)
            {
                var port = HostedOptions ?? throw new ConversationComposerOptionsConflictException();
                var problem = await port.Save(target, _draftActionMode, _draftResponseMode, cancellationToken);
                if (!_settingsOpen || generation != _optionsGeneration) return;
                if (problem is not null)
                {
                    _optionsSaveProblem = problem;
                    return;
                }
            }
            else
                await _source.SetActionMode(_draftActionMode.ToString());
            if (_settingsOpen && generation == _optionsGeneration)
            {
                DismissOptions(restoreFocus: true);
                await _source.CloseSettings();
            }
        }
        finally
        {
            if (_savingOptionsGeneration == generation) _savingOptionsGeneration = null;
            if (_optionsGeneration == generation) Refresh();
        }
    }

    private string ResponsePresentationLabel => ResponseChoice switch
    {
        GenerativeUiResponseMode.Auto => "Automatic",
        GenerativeUiResponseMode.AlwaysVisual => "Always visual",
        GenerativeUiResponseMode.PreferVisual => "Prefer visual",
        GenerativeUiResponseMode.PreferText => "Prefer text",
        GenerativeUiResponseMode.AlwaysText => "Always text",
        _ => "Not selected"
    };

    private async ValueTask SetResponseModeAsync(string mode)
    {
        await _source.SetResponseMode(mode);
        await Dispatcher.UIThread.InvokeAsync(Refresh);
    }

    /// <summary>
    /// Owns the full emoji-insert action: the genuine admitted source insertion followed by the
    /// retained editor projection refresh. The original action stays pending until BOTH the source
    /// operation and the UI-owned projection have settled, so the picker-closing refresh can never
    /// publish a stale draft before the insertion changes it. The projection step is marshaled to
    /// the UI thread through the supported awaited dispatcher operation (never a fire-and-forget
    /// Post), so an insertion that resumes off-thread still projects through the real editor from
    /// the UI thread. The source insertion's own fault/lifetime is preserved and settles the action
    /// without the projection being skipped or swallowed.
    /// </summary>
    private async ValueTask InsertEmojiProjectedAsync(string emoji)
    {
        // 1. Genuine source insertion first. Keep its exact admitted fault/lifetime; the original
        //    action remains pending here until the source operation admits/retires.
        await _source.InsertEmoji(emoji).ConfigureAwait(false);

        // 2. Only after the source drafted, publish the picker-closing editor projection so the
        //    retained input reflects the inserted sequence. If the insertion faulted, this is not
        //    reached and the exact fault settles the original action instead.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _emojiOpen = false;
            Refresh();
        }).GetTask().ConfigureAwait(false);
        if (_focusDraft is not null) await _focusDraft().ConfigureAwait(false);
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is TranslationLanguage language)
        {
            value = path switch
            {
                "Code" => language.Code, "Name" => language.Name, "Label" => "Change " + language.Name, _ => null
            };
            return value != null;
        }
        if (item is RegisterItem registered) return ReadRegisterItem(registered, path, out value);
        if (item is ChatSceneContextEntry entry) return ContextItem(entry, path, out value);
        if (item is ChatQueuedText queued) return ReadQueueItem(queued, path, out value);
        if (item is ConversationApprovalLevel level) return TryGetApprovalItem(level, path, out value);
        if (TryGetHavenContextItemValue(item, path, out value)) return true;
        value = null;
        if (item is EmojiCatalogueSource group)
        {
            value = path switch
            {
                "Label" => group.Label, "Icon" => group.Icon,
                "Selected" => ReferenceEquals(_emojiGroup, group), _ => null
            };
            return value is not null;
        }
        if (item is EmojiEntry emoji)
        {
            value = path switch
            {
                "Text" => emoji.Text,
                "Name" => emoji.Name,
                _ => null
            };
            return value is not null;
        }
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public void Refresh()
    {
        if (_temporaryDecision is { } decision && (_source.IsSafetyLocked || !decision.Current()))
            _temporaryDecision = null;
        if (!_detachingOptions) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>
/// The bounded, read-only eligibility query behind the composer's random actual-emoji trigger. It
/// draws from the real canonical Unicode catalogue and restricts the pool to an explicit neutral
/// curated allowlist (friendly expressions, animals, plants, weather, art/science), intersected
/// with the actual catalogue. Defence-in-depth also excludes every Flags-group sequence (generic,
/// country and subdivision) and an explicit owner-variation-selector-normalized suggestive
/// blacklist. The picker/search/insertion data remain the full catalogue; this pool governs only
/// the random-trigger icon. This is immutable catalogue data, never per-instance selection state.
/// </summary>
public static class ComposerEmojiIconPool
{
    /// <summary>Variation Selector-16 (FE0F), stripped for robust sequence matching.</summary>
    private const char VariationSelector = '\uFE0F';

    /// <summary>Explicit owner-specified and adjacent clearly-suggestive trigger sequences.
    /// Matching is variation-selector-normalized so a candidate with/without FE0F is still caught.</summary>
    private static readonly string[] Suggestive = new[]
    {
        "\U0001F92C", // 🤬 face with symbols over mouth
        "\U0001F4A6", // 💦 sweat droplets
        "\U0001F51E", // 🔞 no one under eighteen
        "\U0001F351", // 🍑 peach
        "\U0001F346", // 🍆 eggplant
        "\U0001F34C", // 🍌 banana
        "\U0001FAE6", // 🫦 biting lip
        "\U0001F37E", // 🍾 bottle with popping cork
        "\U0001F445", // 👅 tongue
        "\U0001F48B", // 💋 kiss mark
        "\U0001F352", // 🍒 cherries
        "\U0001F36D", // 🍭 lollipop
    };

    /// <summary>Neutral curated trigger sequences (friendly expressions, animals, plants, weather,
    /// art/science). Each is a real Unicode sequence; matching is normalize against the catalogue.</summary>
    private static readonly string[] Curated = new[]
    {
        // Friendly expressions
        "\U0001F600", "\U0001F603", "\U0001F604", "\U0001F642", "\U0001F60A",
        "\U0001F607", "\U0001F60C", "\U0001F63A", "\U0001F638", "\U0001F63D",
        "\U0001F44B", "\U0001F44D", "\U0001F44F", "\U0001F64C", "\U0001F917", "\U0001F91D",
        // Animals
        "\U0001F436", "\U0001F431", "\U0001F42D", "\U0001F439", "\U0001F430",
        "\U0001F98A", "\U0001F43B", "\U0001F43C", "\U0001F428", "\U0001F42F",
        "\U0001F981", "\U0001F42E", "\U0001F437", "\U0001F438", "\U0001F435",
        "\U0001F648", "\U0001F649", "\U0001F64A", "\U0001F984", "\U0001F427",
        "\U0001F426", "\U0001F424", "\U0001F98B", "\U0001F422", "\U0001F419",
        "\U0001F41A", "\U0001F420", "\U0001F42C", "\U0001F433", "\U0001F41D",
        "\U0001F994", "\U0001F415", "\U0001F408",
        // Plants
        "\U0001F331", "\U0001F33F", "\u2618", "\U0001F340", "\U0001F335",
        "\U0001F334", "\U0001F333", "\U0001F332", "\U0001F338", "\U0001F339",
        "\U0001F33B", "\U0001F33C", "\U0001F337", "\U0001F308", "\U0001F33E", "\U0001F342",
        // Weather
        "\u2600", "\u2601", "\u26C5", "\U0001F325", "\U0001F326",
        "\U0001F327", "\U0001F328", "\u2744", "\U0001F30A", "\U0001F32B",
        "\U0001F324", "\U0001F32C",
        // Art / science
        "\U0001F52C", "\U0001F52D", "\U0001F4DA", "\U0001F4D6", "\u270F",
        "\U0001F3A8", "\U0001F3B5", "\U0001F3B6", "\U0001F3B9", "\U0001F3BA",
        "\U0001F3BB", "\u2B50", "\u2728", "\U0001F31F", "\U0001F30D",
        "\U0001F9EA", "\U0001F9EB", "\U0001F9EC", "\U0001F4A1", "\U0001F48E",
    };

    private static readonly IReadOnlyList<string> Cached = Build();

    /// <summary>Eligible trigger sequences from the real catalogue (neutral curated allowlist ∩
    /// catalogue, all Flags excluded, variation-selector-normalized suggestive blacklist excluded).</summary>
    public static IReadOnlyList<string> Candidates => Cached;

    private static string Normalize(string value) => string.Concat(value.Where(ch => ch != VariationSelector));

    private static IReadOnlyList<string> Build()
    {
        var curated = Curated.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var blacklist = Suggestive.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var pool = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in EmojiCatalogue.Entries)
        {
            if (entry.Group.Equals("Flags", StringComparison.Ordinal)) continue;
            var normalized = Normalize(entry.Text);
            if (!curated.Contains(normalized)) continue;
            if (blacklist.Contains(normalized)) continue;
            pool.Add(entry.Text);
        }
        return pool.Count == 0 ? pool.ToArray() : EmojiCatalogue.Entries
            .Select(entry => entry.Text).Where(pool.Contains).Distinct(StringComparer.Ordinal).ToArray();
    }
}

/// <summary>Prefer the installed platform emoji face in the composer, while leaving the global
/// bundled fallback available on devices without that face.</summary>
internal static class ComposerEmojiFontFamily
{
    private static readonly string Cached = ResolveCore();

    public static string Resolve() => Cached;

    private static string ResolveCore()
    {
        var family = OperatingSystem.IsWindows() ? "Segoe UI Emoji"
            : OperatingSystem.IsMacOS() ? "Apple Color Emoji"
            : OperatingSystem.IsLinux() ? "Noto Color Emoji"
            : null;

        if (family is null) return "Montserrat";
        try
        {
            return Avalonia.Media.FontManager.Current.SystemFonts.Any(font =>
                font.Name.Equals(family, StringComparison.OrdinalIgnoreCase))
                ? family
                : "Montserrat";
        }
        catch (InvalidOperationException)
        {
            return "Montserrat";
        }
    }
}

/// <summary>Immediate readiness for the shared composer scene (the host page owns deeper readiness).</summary>
internal sealed class ChatComposerReadiness : ICuiSceneReadiness
{
    public static readonly ChatComposerReadiness Instance = new();
    private ChatComposerReadiness() { }
    public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
        new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "ready", "Chat composer is ready."));
}

/// <summary>
/// The single shared canonical Chat composer view. It owns the composer loader/scene host and the
/// typed presentation adapter, rendering <c>ChatComposer.cui</c>. Both real consumers mount this
/// same view: the newer ChatSpace page (through an authored CUI mount slot) and the Haven Chat
/// native scene (through a narrow native-control transport). It also exposes the typed composer
/// input port for the shared engine.
/// </summary>
public sealed partial class ChatComposerCuiView : ContentControl, IDisposable, IAsyncDisposable
{
    private readonly CuiSceneHost _host;
    private readonly Panel _optionsSlot = new();
    private Popup? _optionsPopup;
    internal Popup? OptionsPopup => _optionsPopup;
    private readonly ChatComposerBindings _bindings;
    private readonly CuiComposerInputPort _input;
    private readonly object _initGate = new();
    private Task<CuiSceneAvailability>? _initializeTask;
    /// <summary>The EXACT raw host Show task retained for loader settlement capture. This is a
    /// distinct identity from the public guarded initialization wrapper; only this raw task can
    /// be handed to <see cref="CuiSceneHost.CaptureOriginalActionSettlement"/>.</summary>
    private Task<CuiSceneAvailability>? _rawShowTask;
    private readonly object _closeGate = new();
    private Task? _closeTask;
    private bool _closing;
    private bool _disposed;

    public ChatComposerCuiView(IChatComposerSource source, string? owningAppId = null,
        CuiThemePreferenceContext? themePreference = null)
        : this(source, ChatComposerReadiness.Instance, owningAppId, themePreference)
    {
    }

    /// <summary>Readiness injection seam used by tests to hold/observe the real host show
    /// pipeline; defaults to production readiness. The SAME production host/loader/document/input
    /// are exercised, never an alternate renderer.</summary>
    internal ChatComposerCuiView(IChatComposerSource source, ICuiSceneReadiness readiness,
        string? owningAppId = null, CuiThemePreferenceContext? themePreference = null)
        : this(source, readiness, owningAppId, themePreference, true) { }

    internal static ChatComposerCuiView CreateDeferred(IChatComposerSource source) =>
        CreateDeferred(source, null, null);

    internal static ChatComposerCuiView CreateDeferred(IChatComposerSource source, string? app,
        CuiThemePreferenceContext? theme) => new(source, ChatComposerReadiness.Instance, app, theme, false);

    private ChatComposerCuiView(IChatComposerSource source, ICuiSceneReadiness readiness,
        string? owningAppId, CuiThemePreferenceContext? themePreference, bool initializeImmediately)
    {
        _bindings = new ChatComposerBindings(source ?? throw new ArgumentNullException(nameof(source)),
            sender => ReferenceEquals(sender, FindComposerTextBox()), FocusComposerInputAsync);
        _readiness = readiness ?? ChatComposerReadiness.Instance;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        // Shared typed packaged-SVG image infrastructure for authored icon assets (e.g. the enlarged
        // rounded plus). This is the one registered image-source resolver for the shared composer.
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, ResolveComposerImage);
        registry.BindAuthoredControl("options-popup-slot", _ => _optionsSlot);
        // A click requests a mode change. Keep the switch on the accepted
        // conversation state while the owner confirms saving a temporary chat.
        registry.BindAuthoredControl("options-temporary", _ =>
        {
            var toggle = new ToggleSwitch();
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (_bindings.TryGetValue("Composer.IsTemporary", out var current) &&
                    current is bool accepted && toggle.IsChecked != accepted)
                    toggle.IsChecked = accepted;
            };
            return toggle;
        });
        _bindings.OptionsVisibilityChanged += ShowOptions;
        DetachedFromVisualTree += (_, _) =>
        {
            EndFileDrop();
            StopComposerMotion();
            _bindings.DismissOptions();
            DismissLinkFormatting(restoreFocus: false);
        };
        _host = new CuiSceneHost(registry);
        AutomationProperties.SetAutomationId(this, "ChatComposerCuiView");
        AutomationProperties.SetName(this, "Chat composer");
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        SizeChanged += OnComposerSizeChanged;
        Content = _host;
        _input = new CuiComposerInputPort(() => FindComposerTextBox(), focused => _bindings.IsFocused = focused);
        _input.Bind(_bindings);
        _bindings.OpenLinkFormatting = OpenLinkFormattingAsync;
        _owningAppId = owningAppId;
        _themePreference = themePreference;
        if (initializeImmediately) _ = InitializeAsync();
    }

    private readonly string? _owningAppId;
    private readonly CuiThemePreferenceContext? _themePreference;
    private readonly ICuiSceneReadiness _readiness;

    public IChatComposerInputPort Input => _input;
    public ChatComposerBindings Bindings => _bindings;
    public IChatComposerSource Source => _bindings.Source;

    private void OnComposerSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (_closing) return;
        _bindings.SetViewportWidth(args.NewSize.Width / CuiInterfaceScale.For(_host));
        ApplyComposerFrame();
    }

    internal static double ComposerResizeStart(double before, double after, bool reduceMotion) =>
        reduceMotion || !double.IsFinite(before) || !double.IsFinite(after) || before <= 0 || after <= 0 || Math.Abs(before - after) < 3
            ? 1 : Math.Clamp(before / after, .88, 1.12);

    /// <summary>Idempotent guarded initialization: the real scene show plus real input wiring.
    /// Faults/cancellation reach this same task; readiness is never claimed before the input is
    /// actually attached. Parents join it before publication/restoration.</summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_initGate)
        {
            if (_initializeTask is null)
            {
                var scene = new CuiNativeScene(
                    _owningAppId ?? "spaces.chat.composer", "Chat Composer", "Chat",
                    ChatComposerCuiDocument.Load(), _bindings, _bindings, _readiness)
                {
                    ThemePreference = _themePreference,
                    IsPublicationCurrent = () => !_closing
                };
                // Retain the EXACT raw host Show task for loader settlement capture; the public
                // guarded initialization wrapper is a distinct task identity.
                var rawShow = _host.ShowAsync(scene, cancellationToken);
                _rawShowTask = rawShow;
                _initializeTask = ShowGuardedAsync(rawShow, cancellationToken);
            }
            return _initializeTask;
        }
    }

    private async Task<CuiSceneAvailability> ShowGuardedAsync(Task<CuiSceneAvailability> rawShow, CancellationToken cancellationToken)
    {
        var availability = await rawShow.ConfigureAwait(false);
        if (_closing) return availability;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_closing) AttachInputOnce();
        }).GetTask().ConfigureAwait(false);
        return availability;
    }

    /// <summary>
    /// Captures the ACTUAL loader action-settlement pipeline for actions admitted on this
    /// composer, using the exact original raw Show task. External callers join this snapshot
    /// outside any included action (an action must never await a snapshot containing itself).
    /// Requires UI-thread access, a successful guarded initialization/input attachment AND an
    /// exact retained raw host Show; raw Show ready alone does not mean the real input is wired,
    /// so capture is refused before that guarded attachment succeeds, after withdrawal/close, or
    /// when no retained raw Show exists.
    /// </summary>
    public Task CaptureOriginalActionSettlement()
    {
        Dispatcher.UIThread.VerifyAccess();
        Task<CuiSceneAvailability>? rawShow;
        Task<CuiSceneAvailability>? initTask;
        lock (_initGate)
        {
            rawShow = _rawShowTask;
            initTask = _initializeTask;
        }
        if (rawShow is null || _closing || initTask is null || !initTask.IsCompletedSuccessfully)
            throw new InvalidOperationException("The composer has no completed live initialization to capture from.");
        return Task.WhenAll(_host.CaptureOriginalActionSettlement(rawShow), _input.ChipAction);
    }

    /// <summary>Publishes one child close task BEFORE any close callback can reenter, mirroring the
    /// host start-gate pattern. The parent joins this exact task during cleanup; repeated close
    /// requests share the SAME task, and no duplicate work is admitted after it.</summary>
    public Task CloseAsync()
    {
        lock (_closeGate)
        {
            if (_closeTask is not null) return _closeTask;
            _closing = true;
            _input.Withdraw(); // producer retirement begins before any close callback reentry
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _closeTask = CloseOriginalCoreAsync(start.Task);
            start.SetResult(); // original is published before the close body/callbacks run
            return _closeTask;
        }
    }

    private async Task CloseOriginalCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        // Withdraw producers/action admission first: start the host close independently of the
        // initialization, so a cancellation or fault in init can never skip withdrawal.
        var faults = new List<Exception>();
        if (_optionsPopup is not null)
        {
            try { await Dispatcher.UIThread.InvokeAsync(_bindings.DismissOptions); }
            catch (Exception error) { faults.Add(error); }
        }
        var hostClose = _host.CloseOriginalAsync();
        var linkClose = CloseLinkFormattingAsync();

        // Join the complete actual initialization independently, retaining its fault.
        Task<CuiSceneAvailability>? initTask;
        lock (_initGate) initTask = _initializeTask;

        try { await hostClose.ConfigureAwait(false); }
        catch (Exception error) { faults.Add(error); }

        try { await _input.ChipAction.ConfigureAwait(false); }
        catch (Exception error) { faults.Add(error); }

        try { await linkClose.ConfigureAwait(false); }
        catch (Exception error) { faults.Add(error); }

        if (initTask is not null)
        {
            try { await initTask.ConfigureAwait(false); }
            catch (Exception error) { faults.Add(error); }
        }

        // Physical input watcher detach happens ONLY after both the host close and initialization
        // acknowledged (positive ACK). A faulted close is not approval: references stay owned for
        // the caller and no terminal Detach hides the failure. The release itself is marshaled to
        // the UI thread because these are real TextBox subscriptions/visual-tree operations.
        if (faults.Count == 0)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                StopComposerMotion();
                _bindings.PropertyChanged -= ObserveComposerState;
                _input.Detach();
                SizeChanged -= OnComposerSizeChanged;
            }).GetTask().ConfigureAwait(false);
        }

        if (faults.Count == 1) throw faults[0];
        if (faults.Count > 1) throw new AggregateException(faults);
    }

    private void AttachInputOnce()
    {
        var box = FindComposerTextBox();
        if (box is null) return;
        _input.Attach(box);
        ConnectComposerMotion();
    }

    // The normal scene loader owns the authored options tree and all its commands. Move the
    // same controls from their hidden slot into a native popup without reloading the scene.
    private void ShowOptions(bool show)
    {
        if (!show)
        {
            _optionsPopup?.Close();
            return;
        }
        // Capture the actual inline opener before retiring another conversation card:
        // closing that card can restore its earlier focus. Pointer and keyboard activation
        // focus the Permissions button; a direct command keeps the registered Options
        // bubble as its opener while still expanding the requested permissions section.
        // Standalone composers without that bubble retain their visible Permissions
        // entry point, including command activation without a preceding focus change.
        var registeredOptionsAnchor = _externalOptionsAnchor ?? _floatingOptionsAnchor?.Invoke();
        var permissionAnchor = _bindings.OptionsOpenedFromPermissions
            ? this.GetVisualDescendants().OfType<Button>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == "permissions-button" &&
                control.IsEffectivelyVisible && (control.IsKeyboardFocusWithin || registeredOptionsAnchor is null))
            : null;
        _beforeFloatingOptionsOpen?.Invoke();
        var anchor = permissionAnchor ?? registeredOptionsAnchor ??
            this.GetVisualDescendants().OfType<Button>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == "settings-button");
        if (_closing || anchor is null || TopLevel.GetTopLevel(anchor) is not { } owner ||
            _optionsSlot.Children.SingleOrDefault() is not { } panel)
        {
            _bindings.DismissOptions();
            return;
        }

        var openingGeneration = _bindings.OptionsGeneration;
        var openingContext = _bindings.Source.ActionIdentity;
        MenuItem? presentation = null;
        Menu? presentationMenu = null;
        MenuItem[] presentationChoices = [];
        var responseSelectionOwnedFocus = false;
        var responseFocusGeneration = 0L;
        var externalWorkspace = _externalOptionsWorkspace ?? _floatingOptionsWorkspace;
        var conversation = this.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(control => control is NewChatPage or ChatSpacePage);
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.TopEdgeAlignedLeft,
            VerticalOffset = -6,
            IsLightDismissEnabled = true,
            OverlayDismissEventPassThrough = true,
            WindowManagerAddShadowHint = false
        };
        void FitPanel()
        {
            if (_bindings.ShowsApprovalMenu && externalWorkspace?.Invoke() is { } workspace &&
                anchor.TranslatePoint(default, owner) is { } permissionOrigin)
            {
                var scale = CuiInterfaceScale.For(anchor);
                var gap = 8 * scale;
                var width = Math.Max(1, Math.Min(348 * scale, workspace.Width - 2 * gap));
                var above = permissionOrigin.Y - workspace.Top - gap;
                var below = workspace.Bottom - permissionOrigin.Y - anchor.Bounds.Height - gap;
                var opensAbove = above >= below;
                popup.Placement = opensAbove ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedLeft;
                popup.VerticalOffset = opensAbove ? -gap : gap;
                popup.HorizontalOffset = Math.Clamp(permissionOrigin.X, workspace.Left + gap,
                    Math.Max(workspace.Left + gap, workspace.Right - width - gap)) - permissionOrigin.X;
                CuiPropertyPresentation.Set(panel, "Width", width, CuiPropertyLevel.Overlay, OptionsViewportSource);
                CuiPropertyPresentation.Set(panel, "MaxWidth", width, CuiPropertyLevel.Overlay, OptionsViewportSource);
                CuiPropertyPresentation.Set(panel, "MaxHeight", Math.Max(1, Math.Max(above, below)),
                    CuiPropertyLevel.Overlay, OptionsViewportSource);
                return;
            }
            if (!_bindings.ShowsApprovalMenu && FitExternalOptions(popup, panel, anchor, owner, externalWorkspace)) return;
            panel.MaxWidth = Math.Max(1, owner.ClientSize.Width - 24);
            var height = owner.ClientSize.Height - 32;
            if (conversation?.TranslatePoint(default, owner) is { } top && anchor.TranslatePoint(default, owner) is { } origin)
            {
                // Leave the shared tab and address chrome clear. The authored Options panel
                // scrolls within the space on either side of its real composer button.
                const double gutter = 12;
                var above = origin.Y - Math.Max(0, top.Y) - gutter;
                var below = Math.Min(owner.ClientSize.Height, top.Y + conversation.Bounds.Height)
                    - origin.Y - anchor.Bounds.Height - gutter;
                var opensAbove = above >= below;
                popup.Placement = opensAbove ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedLeft;
                popup.VerticalOffset = opensAbove ? -6 : 6;
                height = Math.Min(height, Math.Max(above, below));
            }
            panel.MaxHeight = Math.Max(1, height);
        }
        void OnOwnerSizeChanged(object? sender, SizeChangedEventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_optionsPopup, popup)) FitPanel();
        }, DispatcherPriority.Loaded);
        FitPanel();
        _refitExternalOptions = FitPanel;
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
        CuiPopupPresentation.RequestTransparency(popup);
        _optionsSlot.Children.Remove(panel);
        _optionsPopup = popup;
        // A page switch can unmount the invoking button before the next page
        // appears. Keep the input method for this popup until focus is handed
        // to its next control. Observe events before the button consumes them.
        var focusMethod = anchor.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        void OnOptionsKey(object? sender, KeyEventArgs e) => focusMethod = NavigationMethod.Tab;
        void OnOptionsPointer(object? sender, PointerPressedEventArgs e) => focusMethod = NavigationMethod.Unspecified;
        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            _bindings.DismissOptions(restoreFocus: true);
        }
        // The clicked row may be removed when options change pages. Keep Escape,
        // Tab and typing in the retained popup instead of falling back to the draft.
        long optionsFocus = 0;
        void OnOptionsPageChanged()
        {
            var version = ++optionsFocus;
            var focused = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() =>
            {
                if (version != optionsFocus || _closing || !ReferenceEquals(_optionsPopup, popup) || !popup.IsOpen ||
                    _bindings.OptionsGeneration != openingGeneration || owner is Window { IsActive: false } ||
                    !Equals(_bindings.Source.ActionIdentity, openingContext)) return;
                var now = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement();
                if (now is Control live && !ReferenceEquals(now, focused) && !ReferenceEquals(now, FindComposerTextBox()) &&
                    live.IsAttachedToVisualTree() && live.IsEffectivelyVisible) return;
                var controls = panel.GetVisualDescendants().OfType<Control>()
                    .Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
                Control? next = controls.OfType<TextBox>().FirstOrDefault(c =>
                    AutomationProperties.GetAutomationId(c) == "register-filter");
                foreach (var target in new[] { "approval-cancel-clear", "approval-back", "approval-manage", "options-permissions-toggle" })
                    next ??= controls.OfType<Button>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == target);
                next?.Focus(focusMethod);
            }, DispatcherPriority.Input);
        }
        void OnPresentationChoiceClick(object? sender, RoutedEventArgs args)
        {
            // Keep the real MenuItem command in the CUI original-action pipeline. The
            // synchronous native close removes its focused popup row; this field, inside
            // the still-open Options card, owns the resulting focus return.
            responseSelectionOwnedFocus = ReferenceEquals(_optionsPopup, popup) &&
                presentation is { IsSubMenuOpen: true } && args.Source is MenuItem choice &&
                presentation.Items.OfType<MenuItem>().Any(item => ReferenceEquals(item, choice)) &&
                choice.IsKeyboardFocusWithin;
        }
        void OnPresentationMenuTransition(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property != MenuItem.IsSubMenuOpenProperty) return;
            responseFocusGeneration++;
            if (args.NewValue is true) responseSelectionOwnedFocus = false;
        }
        void OnPresentationMenuClosed(object? sender, RoutedEventArgs args)
        {
            var restore = responseSelectionOwnedFocus;
            responseSelectionOwnedFocus = false;
            if (!restore || !ReferenceEquals(args.Source, presentationMenu) || !CanReturnPresentationFocus()) return;
            var focused = TopLevel.GetTopLevel(presentation)?.FocusManager?.GetFocusedElement();
            // Native popup retirement can fall back to the editor's focus scope. An
            // action that deliberately focused another live field retains that focus.
            if (focused is not null && !ReferenceEquals(focused, FindComposerTextBox())) return;
            var generation = ++responseFocusGeneration;
            // Leave native fallback unchanged until CuiMenu.Close has completed its
            // own outside-focus decision. A newer focus target, reopened menu or retired
            // Options owner cancels this one bounded presentation-only callback.
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != responseFocusGeneration || !CanReturnPresentationFocus() ||
                    !ReferenceEquals(TopLevel.GetTopLevel(presentation)?.FocusManager?.GetFocusedElement(), focused)) return;
                presentation!.Focus(focusMethod);
            }, DispatcherPriority.Input);
        }
        bool CanReturnPresentationFocus() => !_closing && ReferenceEquals(_optionsPopup, popup) && popup.IsOpen &&
            _bindings.OptionsGeneration == openingGeneration && Equals(_bindings.Source.ActionIdentity, openingContext) &&
            presentation is { IsSubMenuOpen: false, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } &&
            presentation.IsAttachedToVisualTree() && owner is not Window { IsActive: false };
        void Reclaim()
        {
            if (!ReferenceEquals(_optionsPopup, popup)) return;
            _optionsPopup = null;
            _externalOptionsAnchor = null;
            _externalOptionsWorkspace = null;
            _refitExternalOptions = null;
            popup.Closed -= OnClosed;
            owner.SizeChanged -= OnOwnerSizeChanged;
            panel.KeyDown -= OnKeyDown;
            panel.RemoveHandler(InputElement.KeyDownEvent, OnOptionsKey);
            panel.RemoveHandler(InputElement.PointerPressedEvent, OnOptionsPointer);
            _bindings.OptionsPageChanged -= OnOptionsPageChanged;
            foreach (var choice in presentationChoices) choice.Click -= OnPresentationChoiceClick;
            if (presentationMenu is not null) presentationMenu.Closed -= OnPresentationMenuClosed;
            if (presentation is not null) presentation.PropertyChanged -= OnPresentationMenuTransition;
            responseSelectionOwnedFocus = false;
            responseFocusGeneration++;
            popup.Child = null;
            ((ISetLogicalParent)popup).SetParent(null);
            _optionsSlot.Children.Add(panel);
            CuiPropertyPresentation.Remove(panel, "Width", CuiPropertyLevel.Overlay, OptionsViewportSource);
            CuiPropertyPresentation.Remove(panel, "MaxWidth", CuiPropertyLevel.Overlay, OptionsViewportSource);
            CuiPropertyPresentation.Remove(panel, "MaxHeight", CuiPropertyLevel.Overlay, OptionsViewportSource);
            _bindings.DismissOptions();
        }
        void OnClosed(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(sender, _optionsPopup)) return;
            // Explicit X/Save/Escape owns focus restoration even if hiding the authored
            // panel has already returned focus elsewhere. Outside clicks keep their target.
            var explicitClose = _bindings.ConsumeOptionsFocusRestoration();
            var returnToDraft = _bindings.ConsumeDraftFocus();
            var preserveFocus = !explicitClose && ChatConversationToolsCuiView.HasActionableOutsideFocus(owner, panel);
            Reclaim();
            if (!_closing && !preserveFocus && _optionsPopup is null &&
                _bindings.OptionsGeneration == openingGeneration && Equals(_bindings.Source.ActionIdentity, openingContext) &&
                anchor.IsEffectivelyVisible && anchor.IsAttachedToVisualTree() && owner is not Window { IsActive: false })
            {
                if (returnToDraft)
                {
                    // Relayout may replace the anchor with another instance of
                    // the same authored permissions button. The registered panel
                    // can also own the initial focus while its portal closes.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_closing || _optionsPopup is not null || _bindings.OptionsGeneration != openingGeneration ||
                            !Equals(_bindings.Source.ActionIdentity, openingContext) || owner is Window { IsActive: false }) return;
                        var focused = owner.FocusManager?.GetFocusedElement();
                        if (focused is Control control && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible &&
                            !ReferenceEquals(control, anchor) && !ReferenceEquals(control, FindComposerTextBox()) &&
                            !control.GetVisualAncestors().Any(v => ReferenceEquals(v, panel)) &&
                            !(AutomationProperties.GetAutomationId(control) == "permissions-button" &&
                              control.GetVisualAncestors().Any(v => ReferenceEquals(v, this)))) return;
                        _input.Focus();
                    }, DispatcherPriority.Background);
                }
                else anchor.Focus(explicitClose ? focusMethod : NavigationMethod.Unspecified);
            }
        }
        try
        {
            ((ISetLogicalParent)popup).SetParent(anchor);
            popup.Child = panel;
            popup.Closed += OnClosed;
            panel.KeyDown += OnKeyDown;
            panel.AddHandler(InputElement.KeyDownEvent, OnOptionsKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            panel.AddHandler(InputElement.PointerPressedEvent, OnOptionsPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
            _bindings.OptionsPageChanged += OnOptionsPageChanged;
            owner.SizeChanged += OnOwnerSizeChanged;
            popup.Open();
            panel.UpdateLayout();
            // The Menu's item presenter is realized only after the hidden Options
            // tree has been mounted and arranged in its actual native popup.
            presentation = panel.GetVisualDescendants().OfType<MenuItem>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == "options-presentation");
            presentationMenu = presentation?.GetLogicalAncestors().OfType<Menu>().FirstOrDefault();
            presentationChoices = presentation?.Items.OfType<MenuItem>().ToArray() ?? [];
            foreach (var choice in presentationChoices) choice.Click += OnPresentationChoiceClick;
            if (presentationMenu is not null) presentationMenu.Closed += OnPresentationMenuClosed;
            if (presentation is not null) presentation.PropertyChanged += OnPresentationMenuTransition;
            panel.GetVisualDescendants().OfType<Button>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == "options-close")?.Focus(focusMethod);
        }
        catch
        {
            try { popup.Close(); }
            finally { Reclaim(); }
            throw;
        }
    }

    internal void ReviewTemporarySave(Func<bool> current, Func<Task> save)
    {
        if (_bindings.ReviewTemporarySave(current, save) is not { } ticket) return;
        // The Options popup is retiring. Give the safe action first focus
        // only while this same chat and this exact review are still current.
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !IsEffectivelyVisible || !this.IsAttachedToVisualTree() ||
                !ReferenceEquals(ticket, _bindings.TemporarySaveTicket) || !current() ||
                _bindings.Source.IsAttachOpen || _linkPopup is not null) return;
            this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                AutomationProperties.GetAutomationId(button) == "temporary-cancel")?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || _closing || _bindings.Source.IsAttachOpen ||
            _linkPopup is not null || _bindings.TemporarySaveTicket is not { } ticket) return;
        e.Handled = true;
        _ = _bindings.DispatchAsync("composer.cancel-temporary-save", ticket);
    }

    private async ValueTask FocusComposerInputAsync()
    {
        var identity = _bindings.Source.ActionIdentity;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_closing || _linkPopup is not null || !Equals(identity, _bindings.Source.ActionIdentity) || _bindings.Source.IsAttachOpen ||
                _bindings.TryGetValue("Composer.ShowSettings", out var settings) && settings is true) return;
            // The authored close has already hidden the toolbar. Retire its native portal before
            // returning focus, so the portal's opener-focus restoration cannot overwrite this.
            TopLevel.GetTopLevel(this)?.UpdateLayout();
            _input.Focus();
        }, DispatcherPriority.Loaded).GetTask().ConfigureAwait(false);
    }

    private TextBox? FindComposerTextBox()
    {
        if (!ReferenceEquals(Content, _host) || _host.Content is not Visual root) return null;
        foreach (var visual in root.GetVisualDescendants())
        {
            if (visual is TextBox box &&
                AutomationProperties.GetAutomationId(box) == "composer-input")
                return box;
        }
        return null;
    }

    /// <summary>Republishes host state into the composer scene (Send/Safety/chips/placeholder).</summary>
    public void RefreshSurface() => _bindings.RefreshSource();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { CloseAsync(); } catch { /* Best-effort synchronous teardown; joins observe faults. */ }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return new ValueTask(CloseAsync());
        _disposed = true;
        return new ValueTask(CloseAsync());
    }
}

/// <summary>
/// Adapter from the real CUI composer input (the rendered <see cref="TextBox"/>) to the typed
/// composer input port. Reads and writes target the actual canonical input; the input is resolved
/// lazily because the composer scene loads asynchronously. Named watchers are detached on
/// retirement and retained textbox references are cleared so no delayed attachment can publish
/// after close.
/// </summary>
internal sealed partial class CuiComposerInputPort : IChatComposerInputPort
{
    private readonly Func<TextBox?> _resolve;
    private readonly Action<bool>? _onFocusChanged;
    private TextBox? _attached;
    private string? _pendingText;
    private bool _released;
    private volatile bool _withdrawn;
    private EventHandler<TextChangingEventArgs>? _textChangingHandler;
    private CuiCompoundFocusScope? _focusScope;
    private EventHandler<bool>? _focusScopeHandler;
    private int _attachVersion;

    public CuiComposerInputPort(Func<TextBox?> resolve, Action<bool>? onFocusChanged = null)
    {
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _onFocusChanged = onFocusChanged;
    }

    /// <summary>Attaches the real input. The first attach keeps the input live; a later resolved
    /// input replaces watchers without releasing the port. After terminal <see cref="Detach"/>
    /// retirement or retirement onset (<see cref="Withdraw"/>) any late attach is refused.</summary>
    internal void Attach(TextBox box)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_released || _withdrawn) return;
        if (ReferenceEquals(box, _attached)) return;
        ReplaceWatchers(box);
    }

    /// <summary>
    /// Generic producer-retirement gate, separate from terminal physical <see cref="Detach"/>.
    /// Called when close begins: it stops any late attach, text/selection/caret/focus mutation and
    /// watcher/focus producer callbacks from reaching the real TextBox, while RETAINING the retained
    /// input/watcher/mapping custody so failed/pending close can be recovered by the owning caller.
    /// Terminal unsubscribe and reference clearing only ever happen later on a successful ACK via
    /// <see cref="Detach"/>.
    /// </summary>
    internal void Withdraw()
    {
        // This gate may be set by an external close owner on another thread. Keep all physical
        // watcher/input custody until the acknowledged UI-thread Detach below. Removing a handler
        // here would neither stop its already-running invocation nor preserve UI-thread ownership.
        _withdrawn = true;
    }

    private void ReplaceWatchers(TextBox box)
    {
        if (_attached is { } previous && !ReferenceEquals(previous, box))
        {
            UnsubscribeEditor(previous);
            if (_textChangingHandler is not null) previous.TextChanging -= _textChangingHandler;
        }
        _attached = box;
        _attachVersion++;
        if (_pendingText is not null)
        {
            WritePlain(box, _pendingText);
            _pendingText = null;
        }
        // The fork's TextBox raises TextChanging SYNCHRONOUSLY after the Text property is set
        // (rendering not required), while TextChanged is posted to the dispatcher and only runs
        // later. An edit followed immediately by the queue/send clear must be observed now, so
        // the real value is captured before the clear: this is the actual edit signal.
        _textChangingHandler = (_, _) =>
        {
            if (!_withdrawn && !_released && ReferenceEquals(box, _attached)) ApplyCaret(box);
            NotifyLiveInputSubscribers(TextChanged);
            NotifyLiveInputSubscribers(Invalidated);
        };
        box.TextChanging += _textChangingHandler;
        SubscribeEditor(box);
        ObserveCompoundFocus(box);
    }

    /// <summary>
    /// Focus membership is observed through the generic per-container compound-focus scope rather
    /// than a deferred/retired input LostFocus callback. The scope reports the ACTUAL owning
    /// top-level focus including descendant menu popups, Escape, outside click/focus, unrelated
    /// menus, child removal and close, so the expanded composer surface never collapses during a
    /// genuine toolbar interaction and never stays stuck focused after focus truly leaves.
    /// </summary>
    private void ObserveCompoundFocus(TextBox box)
    {
        UnobserveCompoundFocus();
        if (_released || _withdrawn) return;
        var scope = FindCompoundFocusScope(box)?.CompoundFocusScope;
        if (scope is null)
        {
            _onFocusChanged?.Invoke(false);
            return;
        }
        _focusScope = scope;
        var capturedVersion = _attachVersion;
        var capturedBox = box;
        _focusScopeHandler = (_, focused) =>
        {
            // Reentrant port custody: a preceding scope observer may synchronously reattach the
            // port to another scope/box during the same multicast event. Removing this scope's
            // subscription does not remove its already-captured callback, so validate the captured
            // scope, the actual attached box AND the attachment generation before publishing.
            // B's current fact must survive a late A callback.
            if (_released || _withdrawn) return;
            if (!ReferenceEquals(_focusScope, scope)) return;
            if (!ReferenceEquals(_attached, capturedBox)) return;
            if (_attachVersion != capturedVersion) return;
            _onFocusChanged?.Invoke(focused);
            if (!focused) NotifyLiveInputSubscribers(FocusLeft);
        };
        scope.FocusChanged += _focusScopeHandler;
        _onFocusChanged?.Invoke(scope.IsFocused);
    }

    private void UnobserveCompoundFocus()
    {
        if (_focusScope is not null && _focusScopeHandler is not null)
            _focusScope.FocusChanged -= _focusScopeHandler;
        _focusScope = null;
        _focusScopeHandler = null;
    }

    private void NotifyLiveInputSubscribers(EventHandler? subscribers)
    {
        if (subscribers is null) return;
        foreach (EventHandler subscriber in subscribers.GetInvocationList())
        {
            // A subscriber may synchronously close the owner. Recheck before EACH subsequent
            // callback, including the transition from TextChanged to Invalidated.
            if (_released || _withdrawn) return;
            subscriber(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Walks up from the real input to the generic compound-focus scope container (the authored
    /// surface that owns the outer focus ring). Returns null when no compound scope is present; a
    /// degraded scene then conservatively reports lost focus.
    /// </summary>
    private static CuiContainerControl? FindCompoundFocusScope(TextBox box)
    {
        Visual? current = box;
        while (current is not null)
        {
            if (current is CuiContainerControl container && container.CompoundFocusEnabled) return container;
            current = current.GetVisualParent();
        }
        return null;
    }

    /// <summary>Terminal release: detaches every named watcher, clears retained textbox
    /// references and refuses any later attach. Used only on retirement/close.</summary>
    internal void Detach()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_attached is { } box)
        {
            UnsubscribeEditor(box);
            if (_textChangingHandler is not null) box.TextChanging -= _textChangingHandler;
        }
        UnobserveCompoundFocus();
        _textChangingHandler = null;
        _attached = null;
        _pendingText = null;
        _slots = [];
        _document = null;
        _restored = [];
        _restoreText = null;
        _move = null;
        _released = true;
    }

    private TextBox? Current
    {
        get
        {
            if (_released) return null;
            if (_attached is not null) return _attached; // retained for reads/recovery after withdrawal
            if (_withdrawn) return null;                  // no late attach after retirement onset
            var box = _resolve();
            if (box is not null) Attach(box);
            return box;
        }
    }

    public string Text
    {
        get
        {
            if (_released) return string.Empty;
            return Current is { } box ? PlainText(box) : _pendingText ?? string.Empty;
        }
        set
        {
            // After retirement onset or terminal release no delayed write may reach the real box.
            if (_released || _withdrawn) return;
            if (Current is { } box) WritePlain(box, value ?? string.Empty);
            else _pendingText = value ?? string.Empty;
        }
    }

    public int CaretIndex => Current is { } box ? Logical(box.CaretIndex) : 0;
    // Native drag/Shift+Arrow selections can run backwards. Consumers edit the bounded
    // selected region, independent of which endpoint is the keyboard caret.
    public int SelectionStart => Current is { } box ? Logical(Math.Min(box.SelectionStart, box.SelectionEnd)) : 0;
    public int SelectionLength
    {
        get
        {
            if (Current is not { } box) return 0;
            return Math.Abs(Logical(box.SelectionEnd) - Logical(box.SelectionStart));
        }
    }
    public string SelectedText => Text.Substring(SelectionStart, SelectionLength);
    public event EventHandler? FocusLeft;
    public bool IsFocused => Current?.IsKeyboardFocusWithin ?? false;

    public event EventHandler? TextChanged;
    public event EventHandler? Invalidated;

    public void PlaceCaretAtEnd(bool extendSelection = false)
    {
        if (_released || _withdrawn) return;
        if (Current is not { } box) return;
        var length = box.Text?.Length ?? 0;
        if (extendSelection)
        {
            box.SelectionEnd = length;
        }
        else
        {
            box.CaretIndex = length;
            box.SelectionStart = length;
            box.SelectionEnd = length;
        }
    }

    public void SetSelection(int anchor, int caret)
    {
        if (_released || _withdrawn) return;
        if (Current is not { } box) return;
        var length = Text.Length;
        var start = Visual(Math.Clamp(anchor, 0, length));
        var end = Visual(Math.Clamp(caret, 0, length));
        // Normalize to the bounded selection region so SelectionLength stays non-negative and
        // deterministic regardless of the control's own clamping/clamping ordering.
        box.SelectionStart = Math.Min(start, end);
        box.SelectionEnd = Math.Max(start, end);
        box.CaretIndex = end;
    }

    public void ClearSelection()
    {
        if (_released || _withdrawn) return;
        if (Current is not { } box) return;
        var caret = Math.Clamp(box.CaretIndex, 0, box.Text?.Length ?? 0);
        box.SelectionStart = caret;
        box.SelectionEnd = caret;
    }

    public void Focus()
    {
        if (_released || _withdrawn) return;
        Current?.Focus();
    }
}
