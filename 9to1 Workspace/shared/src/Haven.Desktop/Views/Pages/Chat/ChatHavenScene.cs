using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.HavenUI.Tokens;
using Haven.Desktop.Prefabs;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using Haven.UI.Components;
using HavenOS.Apps.Assistants.Contracts;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Chat;

internal enum ChatMessageAction
{
    Edit,
    Copy,
    Branch,
    Delete,
    Regenerate,
    Forget,
    ReadAloud,
    Sources
}

internal sealed record ChatMessageActionRequest(Guid MessageId, ChatMessageAction Action);
internal sealed record ChatMarkdownCodeActionRequest(Guid MessageId, Haven.UI.Components.MarkdownCodeActionRequest Request);

internal sealed record ChatSceneMessage(
    Guid Id,
    MessageRole Role,
    string Content,
    string AgentName,
    bool IsStreaming,
    ChatResponseProgress Progress,
    IReadOnlyList<ToolActivity>? ToolActivities = null,
    string? ModelName = null)
{
    internal IReadOnlyList<ChatInlineChip> InlineChips { get; init; } = [];
    // A label can change when the catalogue arrives. Only the original
    // conversation, displayed branch and message identify the progress row.
    internal (Guid Conversation, Guid? Branch, long Generation)? ProgressOwner { get; init; }
}

/// <summary>
/// One persisted conversation context row projected into the collapsible Context card.
/// </summary>
internal sealed record ChatSceneContextEntry(Guid EntryId, string CategoryLabel, string Title, string Preview, bool IsRemovable);

/// <summary>
/// Canonical Haven-native Chat presentation. App/domain state remains owned by NewChatPage and application services;
/// this class only projects that state into Prefab/DynamicUI scene elements and emits semantic UI intent.
/// </summary>
internal sealed partial class ChatHavenScene : IDisposable
{
    private readonly HavenPrefabCatalog _prefabs;
    private readonly ChatAttachmentMenu _addMenu;
    private readonly IHavenNativeControlRegistrar _nativeResolver;
    private readonly HavenComposerSource _composerSource;
    private PopupMenu? _activeMessagePopup;
    private ChoicePopupState? _activeChoicePopup;
    private readonly Dictionary<Container, ModalPopupState> _modalPopups = [];

    private sealed class ChoicePopupState(
        Avalonia.Controls.Primitives.Popup popup,
        Avalonia.Controls.Control host,
        Avalonia.Controls.Control owner,
        Avalonia.Input.IInputElement? opener,
        EventHandler<Avalonia.Input.KeyEventArgs> onKeyDown)
    {
        public Avalonia.Controls.Primitives.Popup Popup { get; } = popup;
        public Avalonia.Controls.Control Host { get; } = host;
        public Avalonia.Controls.Control Owner { get; } = owner;
        public Avalonia.Input.IInputElement? Opener { get; } = opener;
        public EventHandler<Avalonia.Input.KeyEventArgs> OnKeyDown { get; } = onKeyDown;
        public bool Closed;
    }

    private sealed class ModalPopupState(
        Avalonia.Controls.Primitives.Popup popup,
        Avalonia.Controls.Control surface,
        Avalonia.Controls.Control owner,
        Avalonia.Input.IInputElement? opener,
        EventHandler<Avalonia.Input.KeyEventArgs> onKeyDown)
    {
        public Avalonia.Controls.Primitives.Popup Popup { get; } = popup;
        public Avalonia.Controls.Control Surface { get; } = surface;
        public Avalonia.Controls.Control Owner { get; } = owner;
        public Avalonia.Input.IInputElement? Opener { get; } = opener;
        public EventHandler<Avalonia.Input.KeyEventArgs> OnKeyDown { get; } = onKeyDown;
        public bool Closed;
    }
    private bool _isSending;
    private bool _safetyLocked;
    private bool _modelAvailable = true;
    private bool _isContextExpanded;
    private bool _contextDismissed;
    private bool _disposed;
    private double _contentMaxWidth = 736d;
    private readonly Task _composerInit;
    private Task? _composerClose;
    private Task? _composerReleaseTask;
    private bool _composerReleased;
    private readonly object _composerCloseGate = new();
    private Task? _recoveryClose;
    private Task? _recoveryReleaseTask;
    private bool _recoveryReleased;
    private readonly object _recoveryCloseGate = new();
    private readonly ChatRecoveryBindings _recoveryBindings;

    /// <summary>Constructs a scene with its own transport resolver (used by tests/hosts that do
    /// not share a scene-level native resolver).</summary>
    public ChatHavenScene() : this(new ChatGenUiNativeControlResolver())
    {
    }

    internal sealed record ConversationContent(IChatComposerSource Composer,
        Avalonia.Controls.Control Transcript, Avalonia.Controls.Control Avatar, Avalonia.Controls.ContentControl ProfileSlot,
        Func<ValueTask> OpenDetails, Func<bool> HasTask);
    private readonly ConversationContent? _content;
    private readonly Avalonia.Controls.ContentControl? _composerSlot;
    private readonly Avalonia.Controls.Control _composerMount;

    // Reparent the one live editor. Its draft, operation identity and action
    // ownership stay on the existing conversation throughout profile navigation.
    internal void ShowOwnerProfile(bool visible)
    {
        if (_content is not { } owner || _composerSlot is null) return;
        var target = visible ? owner.ProfileSlot : _composerSlot;
        if (ReferenceEquals(target.Content, ComposerView)) return;
        var previous = visible ? _composerSlot : owner.ProfileSlot;
        if (ReferenceEquals(previous.Content, ComposerView)) previous.Content = null;
        target.Content = ComposerView;
    }

    public ChatHavenScene(IHavenNativeControlRegistrar nativeResolver,
        CakeOS.Cui.Themes.CuiThemePreferenceContext? interfaceTheme = null,
        ConversationContent? content = null, ChatPermissionCardCuiView? interaction = null)
    {
        ArgumentNullException.ThrowIfNull(nativeResolver);
        _nativeResolver = nativeResolver;
        _content = content;
        _prefabs = HavenPrefabCatalog.FromAssembly(typeof(ChatHavenScene).Assembly);
        Root = BuildRoot();

        // The composer is the single shared CUI component transported through a narrow native
        // control. The NativeHost element only supplies native measurement/placement/lifetime;
        // all composer structure, styling, layout and state are CUI.
        ComposerHost = Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>().Single(element => element.Name == "ComposerHost");
        _composerSource = new HavenComposerSource(this);
        ComposerView = new ChatComposerCuiView(content?.Composer ?? _composerSource, themePreference: interfaceTheme);
        _composerInit = ComposerView.InitializeAsync();
        if (content is not null)
            _composerSlot = new Avalonia.Controls.ContentControl
            {
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
                Content = ComposerView
            };
        // One measured footer owns both controls. The scene reserves space for
        // the live question or approval and gives both the same reading width.
        _composerMount = _composerSlot ?? (Avalonia.Controls.Control)ComposerView;
        if (interaction is not null)
            _composerMount = new Avalonia.Controls.StackPanel
            {
                Spacing = 8,
                Children = { interaction, _composerMount }
            };
        _nativeResolver.Register(ComposerHost, _composerMount);
        InitializeConversationPresentation(interfaceTheme);
        ToolsView.LayoutObserved += OnMessageActionLayoutObserved;
        EmptyState = Root.DescendantsAndSelf().Single(element => element.Name == "EmptyState");
        Status = (HavenText)Root.DescendantsAndSelf().Single(element => element.Name == "Status");
        TemporaryToggle = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "TemporaryToggle");
        TemporaryToggle.Invoked += (_, _) => TemporaryToggleRequested?.Invoke(this, EventArgs.Empty);
        AttachmentStatus = (HavenText)Root.DescendantsAndSelf().Single(element => element.Name == "AttachmentStatus");
        ManageAttachments = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "ManageAttachments");
        RecoveryHost = Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>().Single(element => element.Name == "RecoveryHost");
        _recoveryBindings = new ChatRecoveryBindings();
        _recoveryBindings.ManageLocalModelsRequested += (_, _) => ManageLocalModelsRequested?.Invoke(this, EventArgs.Empty);
        _recoveryBindings.RetryResponseRequested += (_, _) => RetryResponseRequested?.Invoke(this, EventArgs.Empty);
        _recoveryBindings.LinkLocalChatsRequested += (_, _) => LinkLocalChatsRequested?.Invoke(this, EventArgs.Empty);
        _recoveryBindings.ChangeModelRequested += (_, _) => ChangeModelRequested?.Invoke(this, EventArgs.Empty);
        RecoveryView = new ChatRecoveryCuiView(_recoveryBindings, ChatRecoveryReadiness.Instance, interfaceTheme);
        _nativeResolver.Register(RecoveryHost, RecoveryView);
        TaskActions = (Container)Root.DescendantsAndSelf().Single(element => element.Name == "TaskActions");
        NewTask = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "NewTask");
        TaskHistory = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "TaskHistory");
        ResolveProblems = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "ResolveProblems");
        ResolveProblems.Accessibility.AccessibleName = "Recover conversation";
        ResolveProblems.Accessibility.Description = "Help with a stuck response";
        ContextCard = Root.DescendantsAndSelf().OfType<Container>().Single(element => element.Name == "ContextCard");
        ContextToggle = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "ContextToggle");
        ContextSummaryText = (HavenText)Root.DescendantsAndSelf().Single(element => element.Name == "ContextSummary");
        ContextClose = (HavenButton)Root.DescendantsAndSelf().Single(element => element.Name == "ContextClose");
        ContextBody = (Container)Root.DescendantsAndSelf().Single(element => element.Name == "ContextBody");

        ContextCard.SetValue(HavenProperties.Background, "SurfaceRaised");
        ContextCard.SetValue(HavenProperties.BorderColor, "Border");
        ContextCard.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        ContextCard.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));

        _addMenu = new ChatAttachmentMenu(ComposerView, interfaceTheme,
            () => ChangeModelRequested?.Invoke(this, EventArgs.Empty), message => SetStatus(message));
        InitializeAddMenuPopup();

        ResolveProblems.Invoked += OnResolveInvoked;
        ContextToggle.Invoked += OnContextToggleInvoked;
        ContextClose.Invoked += OnContextCloseInvoked;
        ManageAttachments.Invoked += (_, _) => ManageAttachmentsRequested?.Invoke(this, EventArgs.Empty);
        NewTask.Invoked += (_, _) => NewTaskRequested?.Invoke(this, EventArgs.Empty);
        TaskHistory.Invoked += (_, _) => TaskHistoryRequested?.Invoke(this, EventArgs.Empty);
        _addMenu.AddActionSelected += OnSharedAddActionSelected;
        _addMenu.CatalogItemSelected += OnSharedCatalogItemSelected;
        if (content is null) _addMenu.AssistantCatalogueRequested += OnSharedAssistantCatalogueRequested;
        SetHasMessages(false);
        if (content is not null)
        {
            // The conversation owner supplies the transcript when it needs
            // scoped rendering, branch controls and generated message identity.
            // Header, tools, status, task actions and the floating input stay shared.
            _nativeResolver.Register(ContentSlot("OwnerTranscript"), content.Transcript);
            _nativeResolver.Register(ContentSlot("OwnerAvatar"), content.Avatar);
            ConversationViewport.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            EmptyState.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            ComposerHost.Parent!.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.End);
            UseHostModelPicker();
        }
        HideAddMenu();
    }

    private global::Haven.UI.Components.NativeHost ContentSlot(string name) => Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>()
        .Single(element => element.Name == name);

    public Page Root { get; }

    /// <summary>The narrow native transport host that carries the shared CUI composer into this scene.</summary>
    public global::Haven.UI.Components.NativeHost ComposerHost { get; }

    /// <summary>The single shared canonical composer view mounted at the Footer composer position.</summary>
    public ChatComposerCuiView ComposerView { get; }

    /// <summary>Typed composer input port over the real CUI input.</summary>
    public IChatComposerInputPort Input => ComposerView.Input;

    internal HavenComposerSource ComposerSource => _composerSource;
    public HavenElement EmptyState { get; }
    public HavenText Status { get; }
    internal HavenButton TemporaryToggle { get; }
    internal event EventHandler? TemporaryToggleRequested;

    internal void SetTemporaryControl(bool available, bool isTemporary)
    {
        var state = isTemporary ? "Temporary: on" : "Temporary: off";
        // The legacy semantic port remains for compatible callers; the authored CUI header is
        // the only visible Temporary control and projects the same accepted owner state.
        TemporaryToggle.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _headerBindings.SetTemporary(available, isTemporary);
        if (TemporaryToggle.Content == state) return;
        TemporaryToggle.Content = state;
        TemporaryToggle.Accessibility.AccessibleName = isTemporary
            ? "Temporary Chat, on. Select to save locally."
            : "Temporary Chat, off. Select to turn on for a new chat.";
        TemporaryToggle.Variant = isTemporary ? ButtonVariant.Secondary : ButtonVariant.Ghost;
    }
    public HavenText AttachmentStatus { get; }
    public HavenButton ManageAttachments { get; }
    public global::Haven.UI.Components.NativeHost RecoveryHost { get; }
    public ChatRecoveryCuiView RecoveryView { get; }
    public Container TaskActions { get; }
    public HavenButton NewTask { get; }
    public HavenButton TaskHistory { get; }
    public HavenButton ResolveProblems { get; }
    public Container ContextCard { get; }
    public HavenButton ContextToggle { get; }
    public HavenText ContextSummaryText { get; }
    public HavenButton ContextClose { get; }
    public Container ContextBody { get; }
    public bool IsAssistantCatalogueOpen => _addMenu.IsAssistantCatalogueOpen;
    public long AssistantCatalogueRequestGeneration => _addMenu.AssistantCatalogueRequestGeneration;

    public event EventHandler? SendRequested;
    public event EventHandler? StopRequested;
    public event EventHandler? ResolveProblemsRequested;
    public event EventHandler? ManageAttachmentsRequested;
    public event EventHandler? ManageLocalModelsRequested;
    public event EventHandler? RetryResponseRequested;
    internal event EventHandler? LinkLocalChatsRequested;
    public event EventHandler? ChangeModelRequested;
    public event EventHandler? NewTaskRequested;
    public event EventHandler? TaskHistoryRequested;
    public event EventHandler? ContextDismissRequested;
    public event EventHandler<Guid>? ContextRemoveRequested;
    public event EventHandler<AddMenu.AddMenuAction>? AddActionSelected;
    public event EventHandler<AddMenuSelection>? CatalogItemSelected;
    public event EventHandler? AssistantCatalogueRequested;
    public event EventHandler<ChatMessageActionRequest>? MessageActionRequested;
    public event EventHandler<ChatMarkdownCodeActionRequest>? MarkdownCodeActionRequested;

    /// <summary>Gets a value indicating whether the user dismissed the Context card in this session; callers use it to avoid forcing it open again.</summary>
    internal bool ContextDismissed => _contextDismissed;

    public void SetComposerPlaceholder(string value)
    {
        _composerSource.Placeholder = value ?? string.Empty;
        ComposerView.RefreshSurface();
    }

    public void SetSending(bool sending, bool modelAvailable)
    {
        _isSending = sending;
        _modelAvailable = modelAvailable;
        RefreshEmptyState();
        RefreshMessageActionAvailability();
        RefreshRecoveryActionAvailability();
        ComposerView.RefreshSurface();
    }

    public void SetSafetyLocked(bool locked)
    {
        _safetyLocked = locked;
        if (locked) HideAddMenu();
        RefreshMessageActionAvailability();
        RefreshRecoveryActionAvailability();
        ComposerView.RefreshSurface();
    }

    /// <summary>Observed visibility of the canonical failed-response state.</summary>
    public bool ResponseFailureVisible => _recoveryBindings.ResponseVisible;

    /// <summary>Publishes the canonical failed-response state through the authored CUI
    /// recovery surface. The text comes from the owner's actual provider/model failure; the
    /// legacy status node is suppressed while this row is visible so the failure is shown once.</summary>
    public void SetResponseFailure(bool visible, string? title, string? detail, bool reviewStorage = false)
    {
        _recoveryBindings.SetResponseFailure(visible, title, detail, reviewStorage);
        RefreshRecoveryHostVisibility();
        RefreshLegacyStatusPresentation();
        RefreshRecoveryActionAvailability();
    }

    private void RefreshRecoveryActionAvailability()
    {
        var canRetry = _recoveryBindings.ResponseVisible && !_safetyLocked && !_isSending && _modelAvailable;
        var canChangeModel = _recoveryBindings.ResponseVisible && !_safetyLocked && !_isSending;
        _recoveryBindings.SetResponseActionAvailability(canRetry, canChangeModel);
    }

    private void RefreshRecoveryHostVisibility()
    {
        var visible = _recoveryBindings.Visible || _recoveryBindings.ResponseVisible;
        RecoveryHost.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        RecoveryView.Refresh();
    }

    private HavenLayoutPreferences<ChatDiagnostics>? _diagnostics;
    private Action<bool>? _onDiagnostics;
    private string? _diagnosticText;
    private bool DebugEnabled => _diagnostics?.Current?.Value.Enabled == true;

    internal void BindDiagnostics(HavenLayoutPreferences<ChatDiagnostics>? preferences, Action<bool>? notify = null)
    {
        if (_diagnostics is not null) _diagnostics.Committed -= DiagnosticsChanged;
        _diagnostics = preferences;
        _onDiagnostics = notify;
        if (preferences is null) return;
        preferences.Committed += DiagnosticsChanged;
        notify?.Invoke(DebugEnabled);
        RefreshLegacyStatusPresentation();
    }

    private void DiagnosticsChanged(HavenLayoutPreferences<ChatDiagnostics>.Snapshot snapshot)
    {
        if (_disposed || !ReferenceEquals(_diagnostics?.Current, snapshot)) return;
        RefreshLegacyStatusPresentation();
        _onDiagnostics?.Invoke(snapshot.Value.Enabled);
    }

    public void SetDiagnostic(string text)
    {
        // An optional success must neither replace a recovery reason nor
        // disappear when the model is unavailable.
        _diagnosticText = text;
        ComposerView.Bindings.DisplayDiagnostic(DebugEnabled ? text : null);
    }

    public void SetStatus(string? value)
    {
        _diagnosticText = null;
        // The authored recovery row is the single canonical home for the model-unavailable status.
        // It projects the ACTUAL scene status read-only. The legacy status sentence is retired
        // exactly while that row is the active projection (recovery visible); other genuine chat
        // error/progress statuses remain visible through the legacy node whenever recovery is not
        // shown. The suppression is recomputed here and in SetManageLocalModelsVisible so either
        // call order yields exactly one presentation.
        _recoveryBindings.Status = value;
        RefreshLegacyStatusPresentation();
    }

    /// <summary>Applies the legacy chat status node from the ACTUAL scene status, suppressing it
    /// only while the authored recovery row is the active projection so the model status is never
    /// duplicated below that row.</summary>
    private void RefreshLegacyStatusPresentation()
    {
        ComposerView.Bindings.DisplayDiagnostic(DebugEnabled ? _diagnosticText : null);
        var text = _recoveryBindings.Status ?? string.Empty;
        var showLegacy = !_recoveryBindings.Visible && !_recoveryBindings.ResponseVisible && !string.IsNullOrWhiteSpace(text);
        Status.Content = showLegacy ? text : string.Empty;
        Status.SetValue(HavenProperties.Visibility, showLegacy ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    public void SetAttachmentStatus(string? value)
    {
        var hasAttachments = !string.IsNullOrWhiteSpace(value);
        AttachmentStatus.Content = value ?? string.Empty;
        AttachmentStatus.SetValue(HavenProperties.Visibility, hasAttachments ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        ManageAttachments.SetValue(HavenProperties.Visibility, hasAttachments ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    internal void SetStudyWelcome(bool lesson = false)
    {
        var texts = EmptyState.DescendantsAndSelf().OfType<HavenText>().Take(2).ToArray();
        if (texts.Length < 2) return;
        texts[0].Content = lesson ? "Ready to practise?" : "What would you like to study?";
        texts[1].Content = lesson ? "Edit the draft or paste a question, then send it when you’re ready."
            : "Ask for a worked example, a hint or a practice question.";
        texts[1].SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        SetComposerPlaceholder("Ask a study question");
    }

    public void SetTaskMode(bool enabled)
    {
        // The hosted Agent sidebar owns New task and Task history. Only
        // render inline commands when a standalone consumer has bound them.
        var create = enabled && NewTaskRequested is not null;
        var history = enabled && TaskHistoryRequested is not null;
        NewTask.SetValue(HavenProperties.Visibility, create ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        TaskHistory.SetValue(HavenProperties.Visibility, history ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        TaskActions.SetValue(HavenProperties.Visibility, create || history ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        var texts = EmptyState.DescendantsAndSelf().OfType<HavenText>().ToArray();
        if (texts.Length >= 2)
        {
            texts[0].Content = enabled ? "What should Agent do?" : "How can I help?";
            texts[1].Content = enabled ? "Describe the result you want. Add files with the attach button." : string.Empty;
            texts[1].SetValue(HavenProperties.Visibility, enabled ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        }
    }

    /// <summary>Shows or hides the genuine CUI "Manage local models" recovery action next to the
    /// chat status. It is a routing affordance only: it requests the shared Home local-model
    /// management route and never fabricates a model or changes the send gate.</summary>
    public void SetManageLocalModelsVisible(bool visible)
    {
        _recoveryBindings.Visible = visible;
        // Keep the retained native view and its original owners, but reserve layout space
        // only while one of the observed recovery states is actually presented.
        RefreshRecoveryHostVisibility();
        // Re-evaluate the legacy status suppression: when the recovery row becomes the active
        // projection the duplicate model status sentence is retired, and when it closes any genuine
        // remaining status returns to the legacy node.
        RefreshLegacyStatusPresentation();
        RefreshRecoveryActionAvailability();
    }

    /// <summary>
    /// Updates the one-line context summary shown on the Context card header; callers label token estimates clearly.
    /// </summary>
    public void SetContextSummary(string summary)
    {
        var text = summary ?? string.Empty;
        ContextSummaryText.Content = text;
        ContextSummaryText.SetValue(HavenProperties.Visibility, string.IsNullOrWhiteSpace(text) ? HavenVisibility.Collapsed : HavenVisibility.Visible);
        ContextToggle.Accessibility.AccessibleName = string.IsNullOrWhiteSpace(text)
            ? "Conversation context"
            : $"Conversation context: {text}";
    }

    /// <summary>
    /// Expands or collapses the scrollable context entry list while keeping the header reachable.
    /// </summary>
    public void SetContextExpanded(bool expanded)
    {
        _isContextExpanded = expanded;
        ContextBody.SetValue(HavenProperties.Visibility, expanded ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        ContextToggle.Content = expanded ? "Hide context" : "Show context";
        ContextToggle.Accessibility.AccessibleName = expanded
            ? "Hide conversation context details"
            : "Show conversation context details";
    }

    /// <summary>
    /// Rebuilds the Context card from the current persisted rows; the card stays hidden when the conversation has none.
    /// </summary>
    public void SetContextEntries(string summaryLine, IReadOnlyList<ChatSceneContextEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _contextDismissed = false;
        SetContextSummary(summaryLine);
        foreach (var child in ContextBody.Children.ToArray()) ContextBody.Remove(child);
        foreach (var entry in entries) ContextBody.Add(CreateContextRow(entry));
        var visible = entries.Count > 0;
        ContextCard.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (!visible) return;
        SetContextExpanded(_isContextExpanded);
    }

    private Container CreateContextRow(ChatSceneContextEntry entry)
    {
        var row = new Container { Layout = HavenLayout.Horizontal, Name = "ContextEntryRow" };
        row.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        var textColumn = new Container { Layout = HavenLayout.Vertical, Name = "ContextEntryText" };
        textColumn.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        textColumn.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        var category = new HavenText { Content = entry.CategoryLabel };
        category.SetValue(HavenProperties.FontSize, 11d);
        category.SetValue(HavenProperties.Foreground, "TextSecondary");
        category.Accessibility.AccessibleName = $"{entry.CategoryLabel}: {entry.Title}";
        textColumn.Add(category);
        if (!string.IsNullOrWhiteSpace(entry.Preview))
        {
            var preview = new HavenText { Content = entry.Preview };
            preview.SetValue(HavenProperties.FontSize, 11d);
            preview.SetValue(HavenProperties.Foreground, "TextSoft");
            textColumn.Add(preview);
        }
        row.Add(textColumn);
        if (entry.IsRemovable)
        {
            var remove = new HavenButton { Content = "Remove", Variant = ButtonVariant.Ghost };
            remove.SetValue(HavenProperties.MinHeight, HavenLength.Px(28));
            remove.SetValue(HavenProperties.FontSize, 12d);
            remove.Accessibility.AccessibleName = $"Remove {entry.CategoryLabel}: {entry.Title}";
            remove.Invoked += (_, _) => ContextRemoveRequested?.Invoke(this, entry.EntryId);
            row.Add(remove);
        }
        return row;
    }

    private void OnContextToggleInvoked(object? sender, EventArgs e) => SetContextExpanded(!_isContextExpanded);

    private void OnContextCloseInvoked(object? sender, EventArgs e)
    {
        _contextDismissed = true;
        SetContextExpanded(false);
        ContextCard.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        ContextDismissRequested?.Invoke(this, EventArgs.Empty);
    }

    private HavenLayoutPreferences<ConversationLayout>? _columnLayout;

    internal void BindContentWidth(HavenLayoutPreferences<ConversationLayout>? preferences)
    {
        if (ReferenceEquals(_columnLayout, preferences)) return;
        if (_columnLayout is not null) _columnLayout.Committed -= SetContentWidth;
        _columnLayout = preferences;
        if (preferences is null) return;
        preferences.Committed += SetContentWidth;
        if (preferences.Current is { } current) SetContentWidth(current);
    }

    private void SetContentWidth(HavenLayoutPreferences<ConversationLayout>.Snapshot current)
    {
        if (_disposed) return;
        _contentMaxWidth = current.Value.ColumnWidth;
        var width = HavenLength.Px(_contentMaxWidth);
        TranscriptView?.SetContentMaxWidth(_contentMaxWidth);
        ComposerHost.Parent!.SetValue(HavenProperties.MaxWidth, width);
        if (_content is not null)
        {
            var transcript = ContentSlot("OwnerTranscript");
            transcript.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
            transcript.SetValue(HavenProperties.MaxWidth, width);
        }
    }

    private bool _floatingWork;

    internal void ConfigureFloatingWork(string placeholder)
    {
        _floatingWork = true;
        Root.DescendantsAndSelf().Single(node => node.Name == "ConversationTop")
            .SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Root.DescendantsAndSelf().Single(node => node.Name == "Workspace")
            .SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 6px"));
        SetComposerPlaceholder(placeholder);
        SetHasMessages(false);
    }

    private bool _hasMessages;
    internal void RefreshEmptyState()
    {
        // The welcome heading floats inside the transcript slot. The follow-up
        // list is meaningful content and needs the space on smaller displays.
        EmptyState.SetValue(HavenProperties.Visibility,
            _hasMessages || _floatingWork || _content is not null || HasQueuedComposerMessages
                ? HavenVisibility.Collapsed : HavenVisibility.Visible);
    }

    public void SetHasMessages(bool hasMessages)
    {
        _hasMessages = hasMessages;
        // Move the same editor when the first turn appears. The draft, native
        // caret and action shelf survive without mounting an empty-state copy.
        var footer = ComposerHost.Parent!;
        footer.SetValue(HavenProperties.VerticalAlignment, hasMessages ? HavenVerticalAlignment.End : HavenVerticalAlignment.Center);
        RefreshEmptyState();
        ConversationViewport.SetValue(HavenProperties.Visibility, _content is null && hasMessages ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        ResolveProblems.SetValue(HavenProperties.Visibility, hasMessages ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        _headerBindings.SetToolsClearance(hasMessages ? 176d : 132d);
    }

    public void SetAddEnabled(bool enabled)
    {
        _composerSource.HasAdd = enabled;
        ComposerView.RefreshSurface();
    }

    public void SetCatalogue(
        IReadOnlyList<AgentDefinition> agents,
        IReadOnlyList<CapabilityDefinition> capabilities,
        IReadOnlyList<PromptDefinition> instructions,
        IReadOnlyList<ModeDefinition> apps) =>
        _addMenu.SetCatalogue(agents, capabilities, instructions, apps);

    public void SetAssistantCatalogue(IReadOnlyList<AssistantDefinitionSnapshot>? assistants, string? unavailableMessage = null) =>
        _addMenu.SetAssistantCatalogue(assistants, unavailableMessage);

    public void SetResponseState(string agentName, ChatActionMode actionMode, GenerativeUiResponseMode visualMode)
    {
        _composerSource.ActionMode = actionMode;
        _composerSource.ResponseMode = visualMode;
        ComposerView.RefreshSurface();
    }

    public void SyncMessages(IReadOnlyList<ChatSceneMessage> messages)
    {
        _messageOrder.Clear();
        var expectedMessages = messages.Select(message => message.Id).ToHashSet();
        foreach (var stale in _presentedMessages.Keys.Where(id => !expectedMessages.Contains(id)).ToArray())
        {
            _presentedMessages.Remove(stale);
            RetireGeneratedProjection(stale);
        }
        var expectedTools = messages.SelectMany(message => message.ToolActivities ?? []).Select(activity => activity.Id).ToHashSet();
        foreach (var stale in _presentedActivities.Keys.Where(id => !expectedTools.Contains(id)).ToArray())
            _presentedActivities.Remove(stale);

        foreach (var message in messages)
        {
            _messageOrder.Add(message.Id);
            _presentedMessages[message.Id] = message;
            foreach (var activity in message.ToolActivities ?? [])
                _presentedActivities[activity.Id] = activity;
        }
        PublishTranscript();
        SetHasMessages(messages.Count > 0);
        RefreshHeaderActivities();
    }

    public void UpdateMessage(ChatSceneMessage message)
    {
        if (!_presentedMessages.ContainsKey(message.Id))
            _messageOrder.Add(message.Id);
        _presentedMessages[message.Id] = message;
        foreach (var activity in message.ToolActivities ?? [])
            _presentedActivities[activity.Id] = activity;
        PublishTranscript();
        SetHasMessages(true);
        RefreshHeaderActivities();
    }

    public void ScrollToEnd()
    {
        TranscriptView?.ScrollToEnd();
        RefreshTranscriptPosition();
    }

    public void ShowResolveProblemsMenu(string title, string description, IReadOnlyList<(string Label, Action Action)> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ShowAnchoredChoiceMenu(ResolveProblems, title, choices, 270d);
    }

    public void ShowMessageChoiceMenu(Guid messageId, string title, IReadOnlyList<(string Label, Action Action)> choices)
    {
        if (!_presentedMessages.ContainsKey(messageId)) return;
        ShowAnchoredChoiceMenu(TranscriptHost ?? (HavenElement)ConversationBody, title, choices, 260d);
    }

    private void ShowAnchoredChoiceMenu(HavenElement anchor, string title, IReadOnlyList<(string Label, Action Action)> choices, double width)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _activeMessagePopup?.Dismiss();
        CloseChoicePopup();
        foreach (var existing in Root.Children.OfType<PopupMenu>().ToArray()) existing.Dismiss();
        if (TranscriptView is { } transcript)
        {
            var opener = Avalonia.Controls.TopLevel.GetTopLevel(transcript)?.FocusManager?.GetFocusedElement();
            var stack = new Avalonia.Controls.StackPanel { Spacing = 4 };
            var border = new Avalonia.Controls.Border
            {
                Width = width,
                CornerRadius = new Avalonia.CornerRadius(14),
                BorderThickness = new Avalonia.Thickness(1),
                Padding = new Avalonia.Thickness(8),
                Focusable = true,
                Child = stack
            };
            BindResource(border, Avalonia.Controls.Border.BackgroundProperty, "CuiPanelBrush");
            BindResource(border, Avalonia.Controls.Border.BorderBrushProperty, "CuiLineBrush");
            if (!string.IsNullOrWhiteSpace(title))
            {
                var heading = new Avalonia.Controls.TextBlock
                {
                    Text = title,
                    FontSize = 12,
                    FontWeight = Avalonia.Media.FontWeight.SemiBold,
                    Margin = new Avalonia.Thickness(8, 4, 8, 2),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                };
                BindResource(heading, Avalonia.Controls.TextBlock.ForegroundProperty, "CuiTextSoftBrush");
                stack.Children.Add(heading);
            }
            var hostPopup = new Avalonia.Controls.Primitives.Popup
            {
                PlacementTarget = transcript,
                Placement = Avalonia.Controls.PlacementMode.Center,
                ShouldUseOverlayLayer = OperatingSystem.IsLinux(),
                IsLightDismissEnabled = true,
                WindowManagerAddShadowHint = false,
                Child = border
            };
            CakeOS.Cui.Runtime.CuiPopupPresentation.RequestTransparency(hostPopup);
            Avalonia.Controls.Button? firstButton = null;
            foreach (var (label, action) in choices)
            {
                var item = new Avalonia.Controls.Button
                {
                    Content = label,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                    Padding = new Avalonia.Thickness(10, 7),
                    CornerRadius = new Avalonia.CornerRadius(10),
                    BorderThickness = new Avalonia.Thickness(0)
                };
                BindResource(item, Avalonia.Controls.Button.BackgroundProperty, "CuiTransparentBrush");
                BindResource(item, Avalonia.Controls.Button.ForegroundProperty, "CuiTextBrush");
                item.Click += (_, _) => { CloseChoicePopup(); action(); };
                firstButton ??= item;
                stack.Children.Add(item);
            }
            ChoicePopupState? state = null;
            EventHandler<Avalonia.Input.KeyEventArgs> onKeyDown = (_, args) =>
            {
                if (args.Key != Avalonia.Input.Key.Escape) return;
                args.Handled = true;
                CloseChoicePopup();
            };
            state = new ChoicePopupState(hostPopup, border, transcript, opener, onKeyDown);
            border.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, onKeyDown,
                Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            transcript.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, onKeyDown,
                Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            hostPopup.Closed += (_, _) => FinishChoicePopupClose(state, restoreFocus: !_disposed);
            _activeChoicePopup = state;
            ((Avalonia.Controls.ISetLogicalParent)hostPopup).SetParent(transcript);
            hostPopup.Open();
            var focusTarget = (Avalonia.Input.IInputElement?)firstButton ?? border;
            Dispatcher.UIThread.Post(() =>
            {
                if (!state.Closed && hostPopup.IsOpen) focusTarget.Focus();
            }, DispatcherPriority.Input);
            return;
        }
        var actions = choices.Select(choice => new PopupMenuItem(choice.Label, choice.Action)).ToArray();
        var popup = new PopupMenu(anchor, Root, actions, width, title, ToolsView.InterfaceScale);
        popup.Dismissed += (_, _) =>
        {
            if (ReferenceEquals(_activeMessagePopup, popup)) _activeMessagePopup = null;
        };
        _activeMessagePopup = popup;
        Root.Add(popup);
    }

    public void ShowChoicePrompt(string title, string description, IReadOnlyList<(string Label, Action Action)> choices)
    {
        var overlay = CreateModalOverlay(title, description, out var card);
        foreach (var (label, action) in choices)
        {
            var button = RowButton(label);
            button.Invoked += (_, _) =>
            {
                CloseModal(overlay);
                action();
            };
            card.Add(button);
        }
        card.Add(CancelButton(overlay));
        ShowModal(overlay);
    }

    public void ShowTextPrompt(string title, string description, string initialValue, string confirmLabel, Func<string, Task> confirm)
    {
        var overlay = CreateModalOverlay(title, description, out var card);
        var editor = new Input
        {
            Text = initialValue ?? string.Empty,
            Multiline = true,
            SubmitOnEnter = false,
            Placeholder = title
        };
        editor.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        editor.SetValue(HavenProperties.MinHeight, HavenLength.Px(96));
        card.Add(editor);
        var confirmButton = new HavenButton { Content = confirmLabel, Variant = ButtonVariant.Primary };
        confirmButton.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        confirmButton.Invoked += async (_, _) =>
        {
            var value = editor.Text.Trim();
            if (string.IsNullOrWhiteSpace(value)) return;
            try
            {
                await confirm(value);
                CloseModal(overlay);
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message);
            }
        };
        card.Add(confirmButton);
        card.Add(CancelButton(overlay));
        ShowModal(overlay);
    }

    private static void BindResource(Avalonia.Controls.Control target, Avalonia.AvaloniaProperty property, string key) =>
        target.Bind(property, Avalonia.Controls.ResourceNodeExtensions.GetResourceObservable(target, key));

    private void RestoreOpenerFocus(Avalonia.Input.IInputElement? opener)
    {
        if (_disposed || _modalPopups.Count > 0 || _activeChoicePopup is not null) return;
        if (opener is not Avalonia.Controls.Control control ||
            !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
            Avalonia.Controls.TopLevel.GetTopLevel(control) is null)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _modalPopups.Count > 0 || _activeChoicePopup is not null) return;
            if (control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                Avalonia.Controls.TopLevel.GetTopLevel(control) is not null)
                control.Focus();
        }, DispatcherPriority.Input);
    }

    private void FinishChoicePopupClose(ChoicePopupState state, bool restoreFocus)
    {
        if (state.Closed) return;
        state.Closed = true;
        state.Host.RemoveHandler(Avalonia.Input.InputElement.KeyDownEvent, state.OnKeyDown);
        state.Owner.RemoveHandler(Avalonia.Input.InputElement.KeyDownEvent, state.OnKeyDown);
        ((Avalonia.Controls.ISetLogicalParent)state.Popup).SetParent(null);
        if (ReferenceEquals(_activeChoicePopup, state)) _activeChoicePopup = null;
        if (restoreFocus) RestoreOpenerFocus(state.Opener);
    }

    private void CloseChoicePopup(bool restoreFocus = true)
    {
        if (_activeChoicePopup is not { } state) return;
        _activeChoicePopup = null;
        state.Popup.IsOpen = false;
        FinishChoicePopupClose(state, restoreFocus);
    }

    private void ShowModal(Container overlay)
    {
        if (TranscriptView is not { } transcript)
        {
            Root.Add(overlay);
            return;
        }
        var opener = Avalonia.Controls.TopLevel.GetTopLevel(transcript)?.FocusManager?.GetFocusedElement();
        var width = Math.Max(460d, transcript.Bounds.Width);
        var height = Math.Max(320d, transcript.Bounds.Height);
        var card = overlay.Children.OfType<Container>().FirstOrDefault(child => child.Name == "ChatModalCard");
        var backdrop = new Avalonia.Controls.Border { Opacity = 0.72d };
        BindResource(backdrop, Avalonia.Controls.Border.BackgroundProperty, "CuiShellBrush");
        backdrop.PointerPressed += (_, args) =>
        {
            args.Handled = true;
            CloseModal(overlay);
        };
        var sceneControl = new HavenSceneControl(new HavenDesktopImageResolver(), _nativeResolver)
        {
            Root = overlay,
            Width = width,
            Height = height,
            Focusable = true
        };
        sceneControl.PointerPressed += (_, args) =>
        {
            if (card is null) return;
            var point = args.GetPosition(sceneControl);
            var hitCard = point.X >= card.Bounds.X && point.X <= card.Bounds.X + card.Bounds.Width &&
                point.Y >= card.Bounds.Y && point.Y <= card.Bounds.Y + card.Bounds.Height;
            if (!hitCard)
            {
                args.Handled = true;
                CloseModal(overlay);
            }
        };
        var layer = new Avalonia.Controls.Grid { Width = width, Height = height };
        layer.Children.Add(backdrop);
        layer.Children.Add(sceneControl);
        var popup = new Avalonia.Controls.Primitives.Popup
        {
            PlacementTarget = transcript,
            Placement = Avalonia.Controls.PlacementMode.Center,
            ShouldUseOverlayLayer = OperatingSystem.IsLinux(),
            IsLightDismissEnabled = true,
            WindowManagerAddShadowHint = false,
            Child = layer
        };
        CakeOS.Cui.Runtime.CuiPopupPresentation.RequestTransparency(popup);
        ModalPopupState? state = null;
        EventHandler<Avalonia.Input.KeyEventArgs> onKeyDown = (_, args) =>
        {
            if (args.Key != Avalonia.Input.Key.Escape) return;
            args.Handled = true;
            CloseModal(overlay);
        };
        state = new ModalPopupState(popup, sceneControl, transcript, opener, onKeyDown);
        sceneControl.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, onKeyDown,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        transcript.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, onKeyDown,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        popup.Closed += (_, _) => FinishModalClose(overlay, state, restoreFocus: !_disposed);
        _modalPopups[overlay] = state;
        ((Avalonia.Controls.ISetLogicalParent)popup).SetParent(transcript);
        popup.Open();
        Dispatcher.UIThread.Post(() =>
        {
            if (!state.Closed && popup.IsOpen) sceneControl.Focus();
        }, DispatcherPriority.Input);
    }

    private void FinishModalClose(Container overlay, ModalPopupState state, bool restoreFocus)
    {
        if (state.Closed) return;
        state.Closed = true;
        state.Surface.RemoveHandler(Avalonia.Input.InputElement.KeyDownEvent, state.OnKeyDown);
        state.Owner.RemoveHandler(Avalonia.Input.InputElement.KeyDownEvent, state.OnKeyDown);
        ((Avalonia.Controls.ISetLogicalParent)state.Popup).SetParent(null);
        _modalPopups.Remove(overlay);
        if (restoreFocus) RestoreOpenerFocus(state.Opener);
    }

    private HavenButton CancelButton(Container overlay)
    {
        var cancel = new HavenButton { Content = "Cancel", Variant = ButtonVariant.Ghost };
        cancel.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        cancel.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        cancel.Invoked += (_, _) => CloseModal(overlay);
        return cancel;
    }

    private Container CreateModalOverlay(string title, string description, out Container card)
    {
        var overlay = new Container { Layout = HavenLayout.Overlay, Name = "ChatModalOverlay" };
        overlay.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        overlay.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        overlay.SetValue(HavenProperties.Background, TranscriptView is null ? "Overlay" : "Transparent");
        if (TranscriptView is null) overlay.SetValue(HavenProperties.Opacity, .82d);
        overlay.SetValue(HavenProperties.ZIndex, 200);
        card = new Container { Layout = HavenLayout.Vertical, Name = "ChatModalCard" };
        card.SetValue(HavenProperties.Width, HavenLength.Px(420));
        card.SetValue(HavenProperties.MaxWidth, HavenLength.Percent(90));
        card.SetValue(HavenProperties.MaxHeight, HavenLength.Percent(84));
        card.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        card.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        card.SetValue(HavenProperties.Background, "SurfaceRaised");
        card.SetValue(HavenProperties.BorderColor, "Border");
        card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        card.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(20)));
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(20)));
        card.SetValue(HavenProperties.Shadow, "Card");
        card.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        card.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        var heading = new HavenText { Content = title, Level = TextLevel.H2 };
        card.Add(heading);
        if (!string.IsNullOrWhiteSpace(description))
        {
            var copy = new HavenText { Content = description };
            copy.SetValue(HavenProperties.Foreground, "TextSecondary");
            card.Add(copy);
        }
        overlay.Add(card);
        return overlay;
    }

    private void CloseModal(Container overlay, bool restoreFocus = true)
    {
        if (_modalPopups.Remove(overlay, out var state))
        {
            state.Popup.IsOpen = false;
            FinishModalClose(overlay, state, restoreFocus);
            return;
        }
        if (ReferenceEquals(overlay.Parent, Root)) Root.Remove(overlay);
    }

    private void PublishTranscript()
    {
        if (_disposed || TranscriptView is null) return;
        var projected = new List<ChatTranscriptMessage>(_messageOrder.Count);
        foreach (var id in _messageOrder)
        {
            if (!_presentedMessages.TryGetValue(id, out var message)) continue;
            var isAssistant = message.Role == MessageRole.Assistant;
            var (avatarVisible, avatarSource) = ResolveAvatar(message.Role);
            var model = message.ModelName?.Trim();
            var agent = message.AgentName?.Trim();
            var namedAssistant = isAssistant && !string.IsNullOrWhiteSpace(agent) &&
                !string.Equals(agent, "Haven", StringComparison.OrdinalIgnoreCase);
            var byline = namedAssistant && !string.Equals(model, agent, StringComparison.OrdinalIgnoreCase)
                ? model : null;
            var speaker = message.Role == MessageRole.Tool ? agent ?? "Tool" :
                message.Role == MessageRole.System ? "System" : !isAssistant ? "You"
                : namedAssistant ? agent!
                : string.IsNullOrWhiteSpace(model) ? "Assistant" : model!;
            var tools = (message.ToolActivities ?? []).Select(item => ChatTranscriptToolActivity.From(item, message.IsStreaming)).ToArray();
            // For a temporary or unbound view, close the disclosure when its
            // actual presentation changes. Never infer a branch from a label.
            var scope = message.ProgressOwner is { } owner
                ? owner.Branch is { } branch
                    ? $"ordinary:{owner.Conversation:N}:{branch:N}:{id:N}"
                    : $"ordinary:{owner.Conversation:N}:view:{owner.Generation}:{id:N}"
                : null;
            var isLiveAssistant = isAssistant && message.Progress.Active;
            var hasGenerated = _generatedHosts.ContainsKey(id);
            projected.Add(new ChatTranscriptMessage(
                id,
                message.Role,
                message.Content,
                speaker,
                byline,
                avatarVisible,
                avatarSource,
                message.IsStreaming,
                isAssistant ? message.Progress.History : null,
                isLiveAssistant ? message.Progress.Symbol : null,
                isLiveAssistant ? message.Progress.Current : null,
                isAssistant ? message.Progress.Rate : null,
                [],
                [],
                tools,
                hasGenerated,
                ShowCopy: true, CanCopy: CanRequestMessageAction(id, ChatMessageAction.Copy),
                ShowEdit: message.Role == MessageRole.User, CanEdit: CanRequestMessageAction(id, ChatMessageAction.Edit),
                ShowReadAloud: isAssistant && _hasSpeechOutput && !message.IsStreaming,
                CanReadAloud: CanRequestMessageAction(id, ChatMessageAction.ReadAloud),
                ReadAloudTooltip: _readingId == id ? "Stop reading" : "Read aloud",
                ShowRegenerate: isAssistant && _modelAvailable, CanRegenerate: CanRequestMessageAction(id, ChatMessageAction.Regenerate),
                ShowBranch: message.Role is MessageRole.User or MessageRole.Assistant, CanBranch: CanRequestMessageAction(id, ChatMessageAction.Branch),
                ShowSources: true, CanSources: CanRequestMessageAction(id, ChatMessageAction.Sources),
                ShowDelete: message.Role == MessageRole.User, CanDelete: CanRequestMessageAction(id, ChatMessageAction.Delete),
                ShowForget: false, CanForget: false)
            {
                ScopeKey = scope,
                InlineChips = message.InlineChips,
                ReadingAloud = _readingId == id,
                OfferModelChoice = isAssistant && !message.IsStreaming && !_modelAvailable &&
                    !_safetyLocked && !_isSending && ManageLocalModelsRequested is not null,
                AssistantUpdates = isAssistant && message.ProgressOwner is { } source &&
                    message.Progress.Updates is { } updates &&
                    _presentedMessages.TryGetValue(updates.UserMessageId, out var input) && input.Role == MessageRole.User
                        ? updates.Display(source.Conversation, source.Branch, id, message.Content) : null,
                ProgressSteps = isAssistant ? ChatTranscriptProgressStep.From(message.Progress, canExpand: scope is not null) : [],
                Usage = isAssistant ? message.Progress.Usage : null,
                SteeringNote = isAssistant ? message.Progress.SteeringNote : null,
                ActiveStage = isLiveAssistant ? message.Progress.ActiveStage : null
            });
        }
        TranscriptView.SetMessages(projected);
    }

    private static (bool Visible, string? Source) ResolveAvatar(MessageRole role)
    {
        var havenSide = role == MessageRole.Assistant;
        var enabled = havenSide ? HavenPersonalisation.HavenAvatarEnabled : HavenPersonalisation.UserAvatarEnabled;
        var available = AvatarStore.Current?.Has(havenSide ? HavenAvatarKind.Haven : HavenAvatarKind.User) == true;
        var source = havenSide
            ? Haven.Desktop.HavenUI.Backend.HavenDesktopImageResolver.HavenAvatarSource
            : Haven.Desktop.HavenUI.Backend.HavenDesktopImageResolver.UserAvatarSource;
        return (enabled && available, source);
    }

    private static HavenButton RowButton(string label)
    {
        var button = new HavenButton { Content = label, Variant = ButtonVariant.Navigation };
        button.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 10px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(11)));
        button.SetValue(HavenProperties.FontSize, 13d);
        button.Accessibility.AccessibleName = label;
        return button;
    }

    private void OnAddInvoked(object? sender, EventArgs e) => ShowAddMenu();
    private void OnSendInvoked(object? sender, EventArgs e)
    {
        if (_isSending)
        {
            StopRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        SendRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnResolveInvoked(object? sender, EventArgs e) => ResolveProblemsRequested?.Invoke(this, EventArgs.Empty);

    public void ShowAddMenu() { _addMenu.Show(); OpenAddMenuPopupIfAttached(focusPopup: true); }
    public void ShowMentionSearch(string query)
    {
        _addMenu.ShowMentionSearch(query);
        OpenAddMenuPopupIfAttached(focusPopup: false);
    }

    public void HideAddMenu() => _addMenu.Hide();

    public void FilterCatalogue(string query)
    {
        _addMenu.FilterCatalogue(query);
        if (_addMenu.IsOpen) OpenAddMenuPopupIfAttached(focusPopup: false);
    }

    private void OnSharedAddActionSelected(object? sender, AddMenu.AddMenuAction action) =>
        AddActionSelected?.Invoke(this, action);

    private void OnSharedCatalogItemSelected(object? sender, AddMenuSelection selection) =>
        CatalogItemSelected?.Invoke(this, selection);

    private void OnSharedAssistantCatalogueRequested(object? sender, EventArgs e) =>
        AssistantCatalogueRequested?.Invoke(this, EventArgs.Empty);

    private Page BuildRoot()
    {
        var markup = $$"""
            <Page Name="ChatRoot" Layout="Overlay" Background="Transparent">
              <Container Name="Workspace" Layout="Grid" Width="100%" Height="100%" Rows="Auto 1fr" Padding="10px 22px 20px 22px" Gap="6px">
                <Container Name="ConversationTop" Layout="Grid" Width="100%" Columns="1fr" Rows="Auto">
                  <Container Name="ConversationIdentity" Column="0" Row="0" Layout="Grid" Width="100%" Columns="{{(_content is null ? "1fr" : "32px 1fr")}}" VerticalAlignment="Center" Gap="10px">
                    {{(_content is null ? "" : "<NativeHost Name=\"OwnerAvatar\" Column=\"0\" Width=\"32px\" Height=\"32px\" VerticalAlignment=\"Center\" />")}}
                    <NativeHost Name="ConversationHeaderHost" Column="{{(_content is null ? 0 : 1)}}" MinHeight="40px" VerticalAlignment="Center" />
                  </Container>
                  <Container Name="ConversationTopActions" Column="0" Row="0" Layout="Horizontal" HorizontalAlignment="End" VerticalAlignment="Start" Margin="0px 2px 0px 0px" Gap="8px" ZIndex="2">
                    <Button Name="ResolveProblems" Variant="Ghost" IconKey="life-ring" Width="36px" Height="36px" MinHeight="36px" Padding="0px" Radius="18px" VerticalAlignment="Center" Visibility="Collapsed" />
                    <NativeHost Name="ConversationToolsHost" Width="124px" Height="36px" VerticalAlignment="Center" />
                  </Container>
                </Container>
                <Container Name="ConversationBody" Row="1" Layout="Grid" Rows="1fr Auto" Width="100%" Height="100%" Gap="8px">
                  {{(_content is null ? "" : "<NativeHost Name=\"OwnerTranscript\" Row=\"0\" Width=\"100%\" Height=\"100%\" />")}}
                  <Container Name="ConversationViewport" Row="0" Layout="Overlay" Width="100%" Height="100%" Margin="8px 0px 0px 0px" Clip="true">
                    {{(_content is null ? "<NativeHost Name=\"TranscriptHost\" Width=\"100%\" Height=\"100%\" />" : "")}}
                  </Container>
                  <Container Name="EmptyState" Row="0" Layout="Vertical" LayoutParticipation="Overlay" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0px 0px 48px 0px" Gap="8px">
                    <Text Content="How can I help?" Level="H1" FontSize="24" FontWeight="650" HorizontalAlignment="Center" />
                    <Text Content="" FontSize="13" FontWeight="500" Foreground="TextSecondary" HorizontalAlignment="Center" Visibility="Collapsed" />
                  </Container>
                  <Container Name="Footer" Row="1" Layout="Vertical" Width="100%" MaxWidth="736px" HorizontalAlignment="Center" VerticalAlignment="End" Gap="6px" ZIndex="10">
                  <Container Name="ContextCard" Layout="Vertical" Width="100%" HorizontalAlignment="Center" Gap="6px" Padding="12px 14px" Visibility="Collapsed">
                    <Container Name="ContextHeaderRow" Layout="Horizontal" Width="100%" Gap="8px">
                      <Button Name="ContextToggle" Variant="Ghost" Content="Show context" MinHeight="30px" />
                      <Text Name="ContextSummary" Content="" FontSize="12" Foreground="TextSecondary" VerticalAlignment="Center" Visibility="Collapsed" />
                      <Button Name="ContextClose" Variant="Ghost" Content="Close" MinHeight="30px" />
                    </Container>
                    <Container Name="ContextBody" Layout="Vertical" Width="100%" MaxHeight="260px" Overflow="Scroll" Clip="true" Gap="4px" Visibility="Collapsed" />
                  </Container>
                  <Container Name="TaskActions" Layout="Horizontal" HorizontalAlignment="Center" Gap="6px" Visibility="Collapsed">
                    <Button Name="NewTask" Variant="Ghost" Content="New task" MinHeight="34px" />
                    <Button Name="TaskHistory" Variant="Ghost" Content="Task history" MinHeight="34px" />
                  </Container>
                  <Text Name="Status" Content="" FontSize="12" Foreground="TextSecondary" HorizontalAlignment="Center" Visibility="Collapsed" />
                  <NativeHost Name="RecoveryHost" Width="100%" MinHeight="32px" HorizontalAlignment="Center" Visibility="Collapsed" />
                  <Text Name="AttachmentStatus" Content="" FontSize="12" Foreground="TextSecondary" HorizontalAlignment="Center" Visibility="Collapsed" />
                  <Button Name="ManageAttachments" Variant="Ghost" Content="Manage attachments" MinHeight="32px" HorizontalAlignment="Center" Visibility="Collapsed" />
                  <NativeHost Name="ComposerHost" Width="100%" MinHeight="44px" />
                  </Container>
                </Container>
              </Container>
              <Button Name="TemporaryToggle" Variant="Ghost" Content="Temporary Chat" Visibility="Collapsed" />
            </Page>
            """;
        return (Page)new HavenMarkupParser(_prefabs).Parse(markup, "ChatPage.hui");
    }

    public void HandleComposerSend() => _ = HandleComposerSendAsync();

    public ValueTask HandleComposerSendAsync()
    {
        if (ActiveTaskComposer is { } task) return SubmitTaskComposerAsync(task);
        if (!_isSending) return RaiseSendRequestedAsync();
        if (string.IsNullOrWhiteSpace(Input.Text)) return _composerSource.Stop();
        return _composerSource.Queue();
    }

    /// <summary>The shared composer's guarded initialization task. The owning page/factory joins
    /// it before publishing or restoring the conversation target.</summary>
    public Task ComposerInitialization => _composerInit;

    /// <summary>Starts the shared composer's child close (withdraws its producers and detaches its
    /// watchers) and publishes the one close task the parent joins during cleanup. The SAME close
    /// original is returned on every call; no CompletedTask stand-in is ever fabricated.</summary>
    public Task StartComposerClose()
    {
        lock (_composerCloseGate)
        {
            _composerClose ??= ComposerView.CloseAsync();
            return _composerClose;
        }
    }

    /// <summary>Joins the exact shared-composer close and then releases the native resolver mapping
    /// and physical view. ONE SAME release-attempt task is published before any Unregister/Dispose
    /// callback can reenter; the child must ACK before any physical release, release-success is only
    /// recorded after the native unregister and view dispose actually succeed, and a failed Unregister
    /// stays the SAME retained fault (never silently retried on a later call).</summary>
    public Task JoinComposerCloseAndReleaseAsync()
    {
        lock (_composerCloseGate)
        {
            if (_composerReleaseTask is not null) return _composerReleaseTask;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _composerReleaseTask = JoinComposerCloseAndReleaseCoreAsync(start.Task);
            start.SetResult(); // the release attempt is published before any Unregister/dispose callback
            return _composerReleaseTask;
        }
    }

    private async Task JoinComposerCloseAndReleaseCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var close = StartComposerClose();
        await close.ConfigureAwait(false); // child ACK required before any physical release
        await Dispatcher.UIThread.InvokeAsync(ReleaseComposerUi).GetTask().ConfigureAwait(false);
    }

    private void ReleaseComposerUi()
    {
        if (_composerReleased) return;
        // Detach/unregister only after the child close acknowledged. Resolver unregister failures
        // are not swallowed and do not set success state; they remain observable as the SAME
        // retained release-attempt task.
        _nativeResolver.Unregister(ComposerHost, _composerMount);
        if (_composerSlot is not null) _composerSlot.Content = null;
        if (_content is { } owner) owner.ProfileSlot.Content = null;
        ComposerView.Dispose();
        _composerReleased = true;
    }

    /// <summary>The actual recovery loader action-settlement pipeline for the currently shown
    /// recovery surface, captured on the UI thread. External navigation owners join this snapshot
    /// outside any included action so the navigation settles only after the real recovery action
    /// pipeline drains. The dispatcher invocation is flattened (Unwrap) so joining this task
    /// actually awaits the genuine capture settlement instead of only the UI-thread call that
    /// produced it (Task&lt;Task&gt; upcast).</summary>
    public Task RecoveryActionSettlement =>
        Dispatcher.UIThread.InvokeAsync<Task>(() => RecoveryView.CaptureOriginalActionSettlement()).GetTask().Unwrap();

    /// <summary>Starts the shared recovery surface's child close (retires its command admission
    /// and closes the scene host) and publishes the one close task the parent joins during cleanup.
    /// The SAME close original is returned on every call; no CompletedTask stand-in is ever
    /// fabricated.</summary>
    public Task StartRecoveryClose()
    {
        lock (_recoveryCloseGate)
        {
            _recoveryClose ??= RecoveryView.CloseAsync();
            return _recoveryClose;
        }
    }

    /// <summary>Joins the exact recovery-surface close and then releases the native resolver mapping
    /// and physical view. ONE SAME release-attempt task is published before any Unregister/Dispose
    /// callback can reenter; the child must ACK before any physical release, release-success is only
    /// recorded after the native unregister and view dispose actually succeed, and a failed Unregister
    /// stays the SAME retained fault (never silently retried on a later call).</summary>
    public Task JoinRecoveryCloseAndReleaseAsync()
    {
        lock (_recoveryCloseGate)
        {
            if (_recoveryReleaseTask is not null) return _recoveryReleaseTask;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _recoveryReleaseTask = JoinRecoveryCloseAndReleaseCoreAsync(start.Task);
            start.SetResult(); // the release attempt is published before any Unregister/dispose callback
            return _recoveryReleaseTask;
        }
    }

    private async Task JoinRecoveryCloseAndReleaseCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var close = StartRecoveryClose();
        await close.ConfigureAwait(false); // child ACK required before any physical release
        await Dispatcher.UIThread.InvokeAsync(ReleaseRecoveryUi).GetTask().ConfigureAwait(false);
    }

    private void ReleaseRecoveryUi()
    {
        if (_recoveryReleased) return;
        // Unregister/dispose only after the child close acknowledged. Resolver unregister failures
        // are not swallowed and do not set success state; they remain observable as the SAME
        // retained release-attempt task.
        _nativeResolver.Unregister(RecoveryHost, RecoveryView);
        RecoveryView.Dispose();
        _recoveryReleased = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        BindDiagnostics(null);
        BindContentWidth(null);
        _activeMessagePopup?.Dismiss();
        _activeMessagePopup = null;
        CloseChoicePopup(restoreFocus: false);
        foreach (var (overlay, state) in _modalPopups.ToArray())
        {
            _modalPopups.Remove(overlay);
            state.Popup.IsOpen = false;
            FinishModalClose(overlay, state, restoreFocus: false);
        }
        ToolsView.LayoutObserved -= OnMessageActionLayoutObserved;
        if (_content is not null)
        {
            _nativeResolver.Unregister(ContentSlot("OwnerTranscript"), _content.Transcript);
            _nativeResolver.Unregister(ContentSlot("OwnerAvatar"), _content.Avatar);
        }
        _messageOrder.Clear();
        _presentedMessages.Clear();
        RetireAllGeneratedProjections();
        _presentedActivities.Clear();
        ResolveProblems.Invoked -= OnResolveInvoked;
        ContextToggle.Invoked -= OnContextToggleInvoked;
        ContextClose.Invoked -= OnContextCloseInvoked;
        _addMenu.AddActionSelected -= OnSharedAddActionSelected;
        _addMenu.CatalogItemSelected -= OnSharedCatalogItemSelected;
        _addMenu.AssistantCatalogueRequested -= OnSharedAssistantCatalogueRequested;
        RetireAddMenuPopup();
        _addMenu.Dispose();
        // Retire the authored recovery surface's command admission and start its child close. The
        // physical native mapping/view release follows the joined ACK path
        // (JoinRecoveryCloseAndReleaseAsync) owned by the page lifecycle, mirroring the composer.
        _recoveryBindings.Retire();
        StartRecoveryClose();
        StartHeaderClose();
        // Synchronous Dispose requests the SAME child close but cannot claim the async join
        // completed or release the physical mapping early; that release follows the joined ACK
        // path (JoinComposerCloseAndReleaseAsync) owned by the page lifecycle.
        StartComposerClose();
    }
}
