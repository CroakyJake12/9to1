using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using NineToOne.Web.Write;
using Haven.UI;

namespace NineToOne.Web.Productivity.Boards;

/// <summary>Portable presentation over the same canonical notebook core and original retained
/// Write renderer. Browser and native hosts borrow this presentation without acquiring its
/// repository or core lifetime. All product structure remains in the shared Boards.cui.</summary>
public sealed class BoardsCuiWorkspacePresentation : IDisposable
{
    private readonly BoardsBrowserCore _core;
    private bool _disposed;
    private TopLevel? _topLevel;
    private readonly RetainedSurfaceMount _notebookMount, _historyMount, _inkMount;
    public WriteRetainedSceneControl Control { get; }
    public WriteRetainedSceneControl HistoryControl { get; }
    // Typed low-level slot only. App controls, labels and state remain in Boards.cui.
    public Panel SharedInkControl { get; } = new();
    public CuiControlRegistry ControlRegistry { get; }
    public BoardsCuiWorkspacePresentation(BoardsBrowserCore core, Func<bool> reduceMotion)
    {
        _core = core;
        Control = new(reduceMotion);
        HistoryControl = AcquireHistoryControl(Control, reduceMotion);
        _notebookMount = new(Control);
        _historyMount = new(HistoryControl);
        _inkMount = new(SharedInkControl);
        Control.SelectionChanged += SelectionChanged;
        Control.AttachedToVisualTree += Attached;
        CuiThemeResourceApplier.PaletteChanged += ThemeChanged;
        try
        {
            core.PropertyChanged += OnChanged;
            Refresh();
            ControlRegistry = new CuiControlRegistry();
            BrowserCanonicalIcons.Register(ControlRegistry);
            RegisterOriginalSurfaceRenderers(ControlRegistry, () => this);
        }
        catch (Exception primary)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException("Boards editor acquisition and cleanup failed.", primary, cleanup); }
            throw;
        }
    }
    // Both actual host registries use this one factory. Native resolves the original
    // presentation only after its real route admission; loading markup grants no ownership.
    internal static void RegisterOriginalSurfaceRenderers(CuiControlRegistry registry,
        Func<BoardsCuiWorkspacePresentation> original)
    {
        registry.RegisterObjectRenderer("BoardsNotebookSurface", _ => original()._notebookMount.CreateSlot());
        registry.RegisterObjectRenderer("BoardsHistorySurface", _ => original()._historyMount.CreateSlot());
        registry.RegisterObjectRenderer("BoardsSharedInkSurface", _ => original()._inkMount.CreateSlot());
    }

    private static WriteRetainedSceneControl AcquireHistoryControl(WriteRetainedSceneControl live, Func<bool> reduceMotion)
    {
        WriteRetainedSceneControl? history = null;
        try { history = new(reduceMotion); history.SetReadOnly(true); return history; }
        catch (Exception primary)
        {
            var failures = new List<Exception> { primary };
            try { history?.Dispose(); } catch (Exception cleanup) { failures.Add(cleanup); }
            try { live.Dispose(); } catch (Exception cleanup) { failures.Add(cleanup); }
            if (failures.Count > 1) throw new AggregateException("Boards history renderer acquisition and cleanup failed.", failures);
            throw;
        }
    }
    private void SelectionChanged(object? sender, EventArgs args) => _core.NotifySelectionChanged();
    private void ThemeChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(Refresh);
    private void Attached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        var nextRoot = TopLevel.GetTopLevel(Control);
        if (ReferenceEquals(_topLevel, nextRoot)) return;
        if (_topLevel is not null) _topLevel.PropertyChanged -= ViewportChanged;
        _topLevel = nextRoot;
        if (_topLevel is null) return;
        _topLevel.PropertyChanged += ViewportChanged;
        var attachedRoot = _topLevel;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !ReferenceEquals(_topLevel, attachedRoot)) return;
            _core.SetViewportWidth(attachedRoot.ClientSize.Width);
            Refresh();
        });
    }
    // The editor can be temporarily detached by responsive view changes.
    // Its surface lifetime continues observing the viewport until disposal.
    private void ViewportChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    { if (args.Property == TopLevel.ClientSizeProperty && _topLevel is not null) _core.SetViewportWidth(_topLevel.ClientSize.Width); }
    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed || !ReferenceEquals(sender, _core)) return;
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }
    private void Refresh()
    {
        if (_disposed) return;
        // Freeze input before replacing the exact editor. No document snapshot becomes a second model.
        Control.SetInputAllowed(_core.AllowRetainedSelection);
        Control.SetReadOnly(!_core.RichEditingPermitted);
        HistoryControl.SetInputAllowed(_core.AllowHistorySelection);
        HistoryControl.SetReadOnly(true);
        HistoryControl.SetWorkspaceLayoutLocked(true);
        _core.TryGetValue("LayoutUnlocked", out var unlocked);
        Control.SetWorkspaceLayoutLocked(unlocked is not true);
        if (Application.Current?.FindResource("CuiTextBrush") is ISolidColorBrush foreground)
        {
            var appearance = new HavenSolidBrush(foreground.Color.A, foreground.Color.R, foreground.Color.G, foreground.Color.B);
            Control.SetWorkspaceAppearance(appearance);
            HistoryControl.SetWorkspaceAppearance(appearance);
        }
        if (_disposed) return;
        Control.SetEditor(_core.NativeRichEditor);
        HistoryControl.SetEditor(_core.NativeHistoryEditor);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Presentation disposal grants no repository/core disposal or save. The registered owner joins those.
        _core.PropertyChanged -= OnChanged;
        CuiThemeResourceApplier.PaletteChanged -= ThemeChanged;
        if (_topLevel is not null) _topLevel.PropertyChanged -= ViewportChanged;
        Control.SelectionChanged -= SelectionChanged;
        Control.AttachedToVisualTree -= Attached;
        _topLevel = null;
        // Withdraw only our own leases before releasing the corresponding original
        // resources. Failed retirement must remain a fault, not a successful close.
        var failures = new List<Exception>();
        Release(_inkMount, SharedInkControl.Children.Clear);
        Release(_notebookMount, Control.Dispose);
        Release(_historyMount, HistoryControl.Dispose);
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Boards renderer retirement failed.", failures);

        void Release(RetainedSurfaceMount mount, Action releaseOriginal)
        {
            try { mount.Retire(); releaseOriginal(); }
            catch (Exception error) { failures.Add(error); }
        }
    }

    /// <summary>One original native surface, many transient authored slots. Conditional
    /// branches may be built before an old branch is physically detached; a detached
    /// branch can also keep its children parented. Neither branch owns this renderer.
    /// Only this presentation can withdraw its exact direct native lease. Never clear
    /// a foreign visual parent or reconstruct the original editor/drawing to remount it.</summary>
    private sealed class RetainedSurfaceMount(Control actual)
    {
        private SurfaceSlot? _accepted, _leased;
        private long _issued, _acceptedOrdinal;
        private bool _acceptedAttached, _retired, _reconciling, _reconcileRequested;

        public Control CreateSlot()
        {
            Dispatcher.UIThread.VerifyAccess();
            ObjectDisposedException.ThrowIf(_retired, this);
            // Construction attaches no borrowed child. CUI receives a fresh authored
            // control, even while a previous branch still owns its native subtree.
            return new SurfaceSlot(this, checked(++_issued));
        }

        private void Attached(SurfaceSlot slot)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_retired || slot.Ordinal < _acceptedOrdinal) return;
            if (slot.Ordinal == _acceptedOrdinal && !ReferenceEquals(_accepted, slot))
                throw new InvalidOperationException("The original Boards surface has an ambiguous slot identity.");
            _accepted = slot;
            _acceptedOrdinal = slot.Ordinal;
            _acceptedAttached = true;
            Reconcile();
        }

        private void Detached(SurfaceSlot slot)
        {
            Dispatcher.UIThread.VerifyAccess();
            // A delayed old detach cannot withdraw, or resurrect over, a replacement.
            if (!ReferenceEquals(_accepted, slot)) return;
            _acceptedAttached = false;
            Reconcile();
        }

        private SurfaceSlot? Desired => !_retired && _acceptedAttached ? _accepted : null;

        private void Reconcile()
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_reconciling) { _reconcileRequested = true; return; }
            _reconciling = true;
            try
            {
                _reconcileRequested = false;
                ReconcileCore();
                if (_reconcileRequested)
                {
                    _reconcileRequested = false;
                    ReconcileCore();
                }
            }
            finally { _reconciling = false; }
            if (_reconcileRequested)
                Dispatcher.UIThread.Post(Reconcile, DispatcherPriority.Background);
        }

        private void ReconcileCore()
        {
            if (_leased is { } old && !ReferenceEquals(old, Desired))
            {
                // Direct Decorator.Child detach is synchronous for logical AND visual
                // parentage, unlike a ContentPresenter's next measure. Retain the
                // old exact lease if its actual withdrawal fails.
                try { old.Release(actual); }
                finally { if (!ReferenceEquals(old.Leased, actual)) _leased = null; }
            }
            // Withdrawal can synchronously invoke selection/focus/ink callbacks.
            // Re-read the current desired original slot, never a stale local intent.
            var next = Desired;
            if (next is null || ReferenceEquals(_leased, next)) return;
            if (_leased is not null || actual.GetVisualParent() is not null || actual.Parent is not null)
                throw new InvalidOperationException("The original Boards surface still belongs to a different visual owner.");
            _leased = next;
            try { next.Acquire(actual); }
            catch (Exception primary)
            {
                try { if (ReferenceEquals(next.Leased, actual)) next.Release(actual); }
                catch (Exception cleanup)
                { throw new AggregateException("Boards surface acquisition and original release failed.", primary, cleanup); }
                finally { if (!ReferenceEquals(next.Leased, actual)) _leased = null; }
                throw;
            }
        }

        public void Retire()
        {
            Dispatcher.UIThread.VerifyAccess();
            // Never dispose a surface from inside an unresolved native attach/detach
            // callback; the original close path retains that failure.
            _retired = true;
            _accepted = null;
            _acceptedAttached = false;
            if (_reconciling)
            {
                _reconcileRequested = true;
                throw new InvalidOperationException("The original Boards surface is still reconciling its native lease.");
            }
            Reconcile();
            if (_leased is not null || actual.GetVisualParent() is not null || actual.Parent is not null)
                throw new InvalidOperationException("The original Boards surface has not retired its exact native owner.");
        }

        // Opaque authored Object, just like the shared Chat generated-content lease:
        // CUI's authored subtree retirement must not traverse or dispose the
        // borrowed document renderer, which has its own exact native lifetime.
        private sealed class SurfaceSlot : Control
        {
            private readonly Decorator _presenter = new();
            public long Ordinal { get; }
            public Control? Leased => _presenter.Child;

            public SurfaceSlot(RetainedSurfaceMount owner, long ordinal)
            {
                Ordinal = ordinal;
                ((ISetLogicalParent)_presenter).SetParent(this);
                VisualChildren.Add(_presenter);
                LogicalChildren.Add(_presenter);
                AttachedToVisualTree += (_, _) => owner.Attached(this);
                DetachedFromVisualTree += (_, _) => owner.Detached(this);
            }

            public void Acquire(Control exact) => _presenter.Child = exact;
            public void Release(Control exact)
            {
                if (!ReferenceEquals(_presenter.Child, exact))
                    throw new InvalidOperationException("The original Boards surface lease no longer matches its owned child.");
                _presenter.Child = null;
            }
            protected override Size MeasureOverride(Size availableSize) =>
                LayoutHelper.MeasureChild(_presenter, availableSize, default);
            protected override Size ArrangeOverride(Size finalSize) =>
                LayoutHelper.ArrangeChild(_presenter, finalSize, default);
        }
    }
}
