using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using HavenOS.Apps.Spaces.UI;

namespace HavenOS.Apps.Spaces.Chat.Presentation;

/// <summary>
/// Single reusable canonical CUI conversation transcript view backed by compiled
/// <c>UI/Chat/ChatTranscript.cui</c> for Chat, Team, Swarm and Assistants.
/// Hosts keep their original message ownership, actions and generated content.
/// </summary>
public class ConversationTranscriptView : ContentControl, IDisposable
{
    private readonly CuiSceneHost _host;
    private readonly ChatTranscriptBindings _bindings;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly ICuiSceneReadiness _readiness;
    private readonly Func<bool>? _isCurrent;
    private readonly Func<Guid, Control?>? _generatedContentFactory;
    // Only this transcript, on the UI thread, can lease the borrowed native
    // projection for a currently published generated message.
    private readonly HashSet<GeneratedContentSlot> _attachedGeneratedSlots = [];
    private readonly Dictionary<Guid, GeneratedContentSlot> _generatedLeases = [];
    private HashSet<Guid> _publishedGeneratedIds = [];
    private long _nextGeneratedSlot;
    private bool _reconcilingGeneratedSlots;
    private bool _generatedReconcileRequested;
    private readonly object _gate = new();
    private ScrollViewer? _scroll;
    private int _viewportPending;
    private bool _updatingStream;
    private Task<CuiSceneAvailability>? _show;
    private Task? _close;
    private volatile bool _closing;

    public ConversationTranscriptView(ICuiSceneReadiness readiness,
        Func<ChatTranscriptActionRequest, ValueTask> dispatchAction,
        CuiThemePreferenceContext? theme = null,
        Func<Guid, Control?>? generatedContentFactory = null,
        Func<string, Control, Avalonia.Media.IImage?>? imageResolver = null,
        Func<Control>? createOriginalMessage = null, bool embedded = false, Func<bool>? isCurrent = null)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _isCurrent = isCurrent;
        _bindings = new ChatTranscriptBindings(dispatchAction, embedded);
        if (!embedded) _bindings.PropertyChanged += OnTimelineChanged;
        _theme = theme;
        _generatedContentFactory = generatedContentFactory;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, imageResolver);
        registry.RegisterObjectRenderer("ChatMarkdown", _ => createOriginalMessage?.Invoke() ?? CreateMarkdownView());
        // Only passive user rows use this slot. Never create an Assistant
        // generated-content host or make a sent reference executable here.
        registry.RegisterObjectRenderer("ChatInlineMessage", _ => CreateMessageBody());
        registry.RegisterObjectRenderer("ChatGeneratedContent", _ =>
            new GeneratedContentSlot(this, Interlocked.Increment(ref _nextGeneratedSlot)));
        registry.BindAuthoredControl("chat-transcript-scroll", _ =>
        {
            var container = new CuiContainerControl("Vertical Stack");
            container.AttachedToVisualTree += (_, _) => AttachScrollViewer(container);
            return container;
        });
        _host = new CuiSceneHost(registry);
        if (embedded) SizeChanged += OnEmbeddedSizeChanged;
        Content = _host;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "ChatTranscriptCuiView");
        AutomationProperties.SetName(this, "Conversation messages");
    }

    public event EventHandler<ChatTranscriptCodeActionRequest>? CodeActionRequested;
    public event EventHandler? ScrollPositionChanged;

    public double InterfaceScale => CuiInterfaceScale.For(_host);

    public bool IsFollowingLatest
    {
        get
        {
            if (_scroll is not { } scroll) return true;
            var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            return ChatTranscriptScrollPolicy.ShouldFollow(max, scroll.Offset.Y);
        }
    }

    public Task<CuiSceneAvailability> InitializeAsync(CancellationToken token = default)
    {
        lock (_gate)
        {
            if (_closing) throw new ObjectDisposedException(nameof(ConversationTranscriptView));
            return _show ??= _host.ShowAsync(new CuiNativeScene(
                "spaces.chat.transcript", "Conversation transcript", "Chat",
                SpacesCompiledCuiDocument.LoadStateless("UI/Chat/ChatTranscript.cui"),
                _bindings, _bindings, _readiness)
            {
                ThemePreference = _theme,
                IsPublicationCurrent = () => !_closing && _isCurrent?.Invoke() != false
            }, token);
        }
    }

    public void SetMessages(IReadOnlyList<ChatTranscriptMessage> messages)
    {
        if (_closing) return;
        Volatile.Write(ref _publishedGeneratedIds,
            messages.Where(message => message.HasGeneratedContent).Select(message => message.Id).ToHashSet());
        // Streaming text already invalidates itself. During a live
        // publication only geometry changes need the viewport pass.
        _updatingStream = messages.Any(message => message.IsStreaming);
        try { _bindings.SetMessages(messages); }
        finally { _updatingStream = false; }
        // The actual repeat may remount on the same message identity. Reconcile
        // only attached authored slots, never a speculative binding-time child.
        if (_generatedContentFactory is not null)
        {
            if (Dispatcher.UIThread.CheckAccess()) ReconcileGeneratedSlots();
            else Dispatcher.UIThread.Post(ReconcileGeneratedSlots);
        }
    }

    public void ShowDiagnostics(bool enabled)
    {
        if (!_closing) _bindings.SetDiagnostics(enabled);
    }

    public void SetContentMaxWidth(double maxWidth)
    {
        if (_closing) return;
        _bindings.SetContentMaxWidth(maxWidth);
    }

    // An embedded host already constrains the reading column. Measure this
    // column after layout, so an old default width cannot cap its wider setting.
    private bool _embeddedSizePending;
    private void OnEmbeddedSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (_closing || _embeddedSizePending) return;
        _embeddedSizePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _embeddedSizePending = false;
            if (_closing || Bounds.Width <= 0 || !double.IsFinite(Bounds.Width)) return;
            var width = CuiInterfaceScale.LogicalWidth(Bounds.Width, InterfaceScale);
            SetContentMaxWidth(width);
            SetCompactActions(width < 640);
        }, DispatcherPriority.Loaded);
    }

    public void SetReadingInset(double height)
    {
        if (_closing) return;
        _bindings.SetReadingInset(height);
    }

    public void SetCompactActions(bool compact)
    {
        if (_closing) return;
        _bindings.SetCompactActions(compact);
    }

    public void ScrollToEnd()
    {
        if (_scroll is not { } scroll) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = new Vector(scroll.Offset.X, max);
        ScrollPositionChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            SizeChanged -= OnEmbeddedSizeChanged;
            _bindings.PropertyChanged -= OnTimelineChanged;
            _bindings.Retire();
            if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseOriginalAsync(start.Task);
            start.SetResult();
            return _close;
        }
    }

    private async Task CloseOriginalAsync(Task start)
    {
        await start.ConfigureAwait(false);
        await _host.CloseOriginalAsync().ConfigureAwait(false);
        // Successful actual CUI close is the final presentation lease boundary.
        // Do not claim success or release a different owner on a failed close.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ReconcileGeneratedSlots();
            _attachedGeneratedSlots.Clear();
        }).GetTask().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _ = CloseAsync();
        if (Dispatcher.UIThread.CheckAccess()) Content = null;
    }

    private void AttachScrollViewer(CuiContainerControl container)
    {
        if (_closing) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;
            var found = container.GetVisualDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(item => ReferenceEquals(item.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(), container));
            if (found is null || ReferenceEquals(_scroll, found)) return;
            if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
            _scroll = found;
            _scroll.ScrollChanged += OnScrollChanged;
            ScrollPositionChanged?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Loaded);
    }

    // Rows and their controls are retained across keyed updates. A changed
    // scroll extent can bring previously clipped content into view at the
    // same local bounds. Repaint the visible branch after layout, without
    // changing selection, scroll offset or the reader's follow policy.
    private void OnTimelineChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (!_updatingStream && string.IsNullOrEmpty(change.PropertyName)) ScheduleViewportRefresh();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        ScrollPositionChanged?.Invoke(this, EventArgs.Empty);
        if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0) ScheduleViewportRefresh();
    }

    private void ScheduleViewportRefresh()
    {
        if (_closing || Interlocked.Exchange(ref _viewportPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _viewportPending, 0);
            if (_closing || _isCurrent?.Invoke() == false || _scroll?.Presenter is not { } presenter ||
                !presenter.IsEffectivelyVisible || !presenter.IsAttachedToVisualTree()) return;
            RefreshVisible(presenter, 0, presenter.Bounds.Height);
        }, DispatcherPriority.Loaded);
    }

    private static void RefreshVisible(Visual root, double top, double bottom)
    {
        if (!root.IsVisible || root is GeneratedContentSlot) return;
        if (root is TextBlock or Image or Border) root.InvalidateVisual();
        foreach (var child in root.GetVisualChildren())
        {
            var bounds = child.Bounds;
            if (bounds.Bottom <= top || bounds.Top >= bottom) continue;
            RefreshVisible(child, top - bounds.Y, bottom - bounds.Y);
        }
    }

    public static CuiMarkdownView CreateMessageBody() => new()
    {
        BodySize = global::Haven.UI.ConversationTypography.BodySize,
        BodyWeight = global::Haven.UI.ConversationTypography.BodyWeight,
        HeadingStyle = global::Haven.UI.ConversationTypography.Heading
    };

    private CuiMarkdownView CreateMarkdownView()
    {
        var view = CreateMessageBody();
        view.CodeActionRequested += request =>
        {
            if (_closing || !view.IsCurrentOriginalCodeAction(request)) return;
            if (ResolveMessageId(view) is { } messageId)
                CodeActionRequested?.Invoke(this, new ChatTranscriptCodeActionRequest(messageId, request));
        };
        return view;
    }

    private static Guid? ResolveMessageId(Control control)
    {
        for (StyledElement? node = control; node is not null; node = node.Parent)
        {
            if (node.DataContext is ICuiBindingContext context &&
                context.TryGetValue("message.Id", out var raw) &&
                raw is Guid id)
                return id;
        }
        return null;
    }

    private void OnGeneratedSlotAttached(GeneratedContentSlot slot)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closing) return;
        _attachedGeneratedSlots.Add(slot);
        ReconcileGeneratedSlots();
    }

    private void OnGeneratedSlotDetached(GeneratedContentSlot slot)
    {
        Dispatcher.UIThread.VerifyAccess();
        _attachedGeneratedSlots.Remove(slot);
        ReconcileGeneratedSlots();
    }

    private void OnGeneratedSlotBindingChanged(GeneratedContentSlot slot)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_attachedGeneratedSlots.Contains(slot)) ReconcileGeneratedSlots();
    }

    private void ReconcileGeneratedSlots()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_reconcilingGeneratedSlots)
        {
            _generatedReconcileRequested = true;
            return;
        }
        _reconcilingGeneratedSlots = true;
        try
        {
            _generatedReconcileRequested = false;
            ReconcileGeneratedSlotsCore();
            if (_generatedReconcileRequested)
            {
                _generatedReconcileRequested = false;
                ReconcileGeneratedSlotsCore();
            }
        }
        finally { _reconcilingGeneratedSlots = false; }
        if (_generatedReconcileRequested)
            Dispatcher.UIThread.Post(ReconcileGeneratedSlots, DispatcherPriority.Background);
    }

    private void ReconcileGeneratedSlotsCore()
    {
        var published = Volatile.Read(ref _publishedGeneratedIds);
        var eligible = _closing ? new Dictionary<Guid, GeneratedContentSlot>() :
            _attachedGeneratedSlots.Where(slot => slot.MessageId is { } id && published.Contains(id))
                .GroupBy(slot => slot.MessageId!.Value)
                .ToDictionary(group => group.Key, group => group.MaxBy(slot => slot.Ordinal)!);

        // A repeat/conditional replacement can be constructed before the old
        // row has released its native child. Directly revoke the OLD exact
        // lease first. A delayed old detach cannot remove a replacement lease.
        foreach (var (id, old) in _generatedLeases.ToArray())
        {
            if (eligible.TryGetValue(id, out var winner) && ReferenceEquals(winner, old)) continue;
            _generatedLeases.Remove(id);
            old.ReleaseProjection();
        }

        foreach (var (id, slot) in eligible)
        {
            var projection = _generatedContentFactory?.Invoke(id);
            if (_generatedLeases.TryGetValue(id, out var current) && ReferenceEquals(current, slot) &&
                ReferenceEquals(slot.LeasedProjection, projection)) continue;
            if (_generatedLeases.Remove(id, out var replaced))
                replaced.ReleaseProjection();
            if (projection is null) continue;
            // Only a lease this transcript actually owned may be revoked.
            // Never steal a foreign visual or strip its logical parent.
            if (projection.GetVisualParent() is not null || projection.Parent is not null)
                throw new InvalidOperationException("The original generated projection still belongs to a different visual owner.");
            // Retain the exact lease before native attachment callbacks can
            // re-enter. On failure release only this same attempted child and
            // retain independent cleanup failure rather than hiding it.
            _generatedLeases.Add(id, slot);
            try { slot.AcquireProjection(projection); }
            catch (Exception cause)
            {
                _generatedLeases.Remove(id);
                try
                {
                    if (ReferenceEquals(slot.LeasedProjection, projection)) slot.ReleaseProjection();
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException("Generated projection acquisition and its original release failed.", cause, cleanup);
                }
                throw;
            }
        }
    }

    /// <summary>
    /// Opaque CUI authored Object hosting one private synchronous Decorator lease.
    /// Do not derive from ContentControl/Decorator: the CUI loader recursively
    /// retires those authored child trees on repeat removal. The actual generated
    /// content is BORROWED from its original domain mount, not a child that this
    /// transcript loader can dispose, recreate, or acquire actions from.
    /// </summary>
    private sealed class GeneratedContentSlot : Control, ICuiTextBindingTarget
    {
        private readonly ConversationTranscriptView _owner;
        private readonly Decorator _leasePresenter = new();
        private string _idText = string.Empty;

        public GeneratedContentSlot(ConversationTranscriptView owner, long ordinal)
        {
            _owner = owner;
            Ordinal = ordinal;
            ((ISetLogicalParent)_leasePresenter).SetParent(this);
            VisualChildren.Add(_leasePresenter);
            LogicalChildren.Add(_leasePresenter);
            AttachedToVisualTree += (_, _) => _owner.OnGeneratedSlotAttached(this);
            DetachedFromVisualTree += (_, _) => _owner.OnGeneratedSlotDetached(this);
        }

        internal long Ordinal { get; }
        internal Guid? MessageId { get; private set; }
        internal Control? LeasedProjection => _leasePresenter.Child;

        public string Text
        {
            get => _idText;
            set
            {
                var normalized = value ?? string.Empty;
                if (string.Equals(_idText, normalized, StringComparison.Ordinal)) return;
                _idText = normalized;
                MessageId = Guid.TryParseExact(_idText, "N", out var id) ? id : null;
                _owner.OnGeneratedSlotBindingChanged(this);
            }
        }

        // Decorator.Child mutates the actual logical AND visual child directly,
        // unlike a lazy ContentPresenter that may still hold yesterday's child
        // until its next measure/layout pass.
        internal void AcquireProjection(Control actual) => _leasePresenter.Child = actual;
        internal void ReleaseProjection() => _leasePresenter.Child = null;

        protected override Size MeasureOverride(Size availableSize) =>
            LayoutHelper.MeasureChild(_leasePresenter, availableSize, default);
        protected override Size ArrangeOverride(Size finalSize) =>
            LayoutHelper.ArrangeChild(_leasePresenter, finalSize, default);
    }
}
