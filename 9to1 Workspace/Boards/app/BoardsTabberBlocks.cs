using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

/// <summary>Pane-scoped view models borrow one canonical Board session and the existing block renderer.</summary>
public sealed class BoardsTabberBlocks(BoardsViewModel owner) : IAsyncDisposable
{
    private readonly Dictionary<string, PaneEditor> _editors = [];
    private readonly Dictionary<string, ControlLifetime> _controls = [];
    private readonly Dictionary<string, Action> _nameRefreshes = [];
    private readonly object _ownershipGate = new();
    private readonly List<Task> _retirements = [];
    private Task? _disposeTask;
    private bool _disposed;
    private readonly Dictionary<string, string> _viewSelection = [];
    public bool HasUnsavedDrafts
    { get { lock (_ownershipGate) return _editors.Values.Any(editor => editor.Model.HasUnsettledDatabaseWork); } }

    private sealed class ControlLifetime(Func<bool> validate)
    {
        private int _retired;
        internal bool IsRetired => Volatile.Read(ref _retired) != 0;
        internal bool IsCurrent()
        {
            if (Volatile.Read(ref _retired) != 0) return false;
            if (validate()) return true;
            Retire(); return false;
        }
        internal void Retire() => Interlocked.Exchange(ref _retired, 1);
    }

    internal void RefreshName(string blockId)
    {
        lock (_ownershipGate)
            if (!_disposed && _nameRefreshes.TryGetValue(blockId, out var refresh)) refresh();
    }

    internal void CaptureEditorFocus()
    {
        lock (_ownershipGate)
        {
            if (_disposed) return;
            foreach (var editor in _editors.Values) editor.CaptureEditorFocus();
        }
    }

    // Projection publication can run under the adapter gate off UI. Revoke only here;
    // UI detachment and asynchronous drains happen separately, never blocking that gate.
    internal void ValidateOwners()
    {
        lock (_ownershipGate)
        {
            foreach (var controls in _controls.Values) _ = controls.IsCurrent();
            foreach (var editor in _editors.Values)
            {
                _ = editor.Model.PaneLifetimeIsCurrent;
                editor.ValidateEditorFocus();
            }
        }
    }
    internal void Reconcile()
    {
        lock (_ownershipGate)
        {
            if (_disposed) return;
            foreach (var id in _controls.Where(pair => pair.Value.IsRetired).Select(pair => pair.Key).ToArray())
            { _controls.Remove(id); _nameRefreshes.Remove(id); }
            var missing = _editors.Where(pair => !pair.Value.Model.PaneLifetimeIsCurrent).ToArray();
            foreach (var pair in missing)
            {
                _editors.Remove(pair.Key);
                _retirements.Add(pair.Value.DisposeAsync().AsTask());
            }
        }
    }

    public Control Mount(RichBoardBlock block)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Reconcile();
        var lifetime = new ControlLifetime(owner.CaptureTabberControls(block));
        var sameStructure = owner.CaptureTabberControls(block, namesMayChange: true);
        lock (_ownershipGate)
        {
            if (_controls.Remove(block.Id, out var previous)) previous.Retire();
            _controls.Add(block.Id, lifetime);
        }
        var tabber = block.Tabber ?? throw new InvalidDataException("Tabber metadata is missing.");
        var panel = new StackPanel { Spacing = 8 };
        var selectedID = !owner.IsEditMode && _viewSelection.TryGetValue(block.Id, out var viewID)
            && tabber.Panes.Any(pane => pane.Id == viewID) ? viewID : tabber.SelectedPaneId;
        var selected = tabber.Panes.Single(pane => pane.Id == selectedID);
        // A tab caption is board content, so the canonical history owns its undo (BoardsTextUndoOwner).
        var name = BoardsTextUndoOwner.SingleUndoOwner(
            new TextBox { Text = selected.Title, Width = 180, IsReadOnly = !owner.IsEditMode });
        InputElement? pointerTarget = null;
        long pointerGesture = 0;
        Action? pendingCaption = null;
        void ClearPointer()
        {
            if (pointerTarget is null) return;
            pointerTarget.RemoveHandler(InputElement.PointerReleasedEvent, PointerFinished);
            pointerTarget.PointerCaptureLost -= PointerCaptureEnded;
            pointerTarget = null;
            pointerGesture++;
        }
        void QueueCaption()
        {
            var target = pointerTarget;
            var gesture = pointerGesture;
            // Run after the real release/cancellation has finished routing. A
            // longer caption can wrap the header and move the pressed button.
            Dispatcher.UIThread.Post(() =>
            {
                if (gesture != pointerGesture || !ReferenceEquals(pointerTarget, target)) return;
                ClearPointer();
                var publish = pendingCaption; pendingCaption = null; publish?.Invoke();
            });
        }
        void PointerFinished(object? sender, PointerReleasedEventArgs args) => QueueCaption();
        void PointerCaptureEnded(object? sender, PointerCaptureLostEventArgs args) => QueueCaption();
        panel.DetachedFromVisualTree += (_, _) => { ClearPointer(); pendingCaption = null; };
        var actions = new HashSet<Button>();
        var tabButtons = new Dictionary<string, Button>();
        Task Apply(string action, string? paneId = null) => !lifetime.IsCurrent() ? Task.CompletedTask :
            owner.ChangeTabberAsync(block.Id, action, paneId, controlsCurrent: lifetime.IsCurrent,
                pendingPaneTitle: action != "remove" && name.Text != selected.Title ? name.Text : null);
        var tabs = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var pane in tabber.Panes)
        {
            var button = new Button { Content = pane.Title,
                Margin = new Avalonia.Thickness(0, 0, 6, 0) };
            Avalonia.Automation.AutomationProperties.SetName(button, "Open tab " + pane.Title);
            button.Click += async (_, _) =>
            {
                if (!lifetime.IsCurrent()) return;
                if (owner.IsEditMode) await Apply("select", pane.Id);
                else { _viewSelection[block.Id] = pane.Id; owner.RefreshAfterEdit(); }
            };
            actions.Add(button); tabButtons.Add(pane.Id, button); tabs.Children.Add(button);
        }
        var add = new Button { Content = "+", IsEnabled = owner.IsEditMode };
        Avalonia.Automation.AutomationProperties.SetName(add, "Add tab");
        add.Click += async (_, _) => await Apply("add");
        actions.Add(add);
        tabs.Children.Add(add); panel.Children.Add(tabs);
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Avalonia.Automation.AutomationProperties.SetName(name, "Tab name");
        async Task Rename() { if (lifetime.IsCurrent() && name.Text != selected.Title) await owner.ChangeTabberAsync(block.Id, "rename", selected.Id, name.Text, lifetime.IsCurrent); }
        name.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Rename(); } };
        // Moving focus to a tab action must not rebuild its controls before Click.
        // That action commits the pending name and its own change together. Leaving
        // the action group without activating it still commits the name on blur.
        panel.LostFocus += async (_, args) =>
        {
            if (args.NewFocusedElement is Button button && actions.Contains(button)) return;
            if (name.Text != selected.Title && args.NavigationMethod == NavigationMethod.Pointer &&
                args.NewFocusedElement is InputElement target)
            {
                ClearPointer(); pointerTarget = target;
                target.AddHandler(InputElement.PointerReleasedEvent, PointerFinished, RoutingStrategies.Bubble, handledEventsToo: true);
                target.PointerCaptureLost += PointerCaptureEnded;
            }
            await Rename();
        };
        var remove = new Button { Content = "Remove tab", IsEnabled = owner.IsEditMode && tabber.Panes.Count > 1 };
        remove.Click += async (_, _) => await Apply("remove", selected.Id);
        actions.Add(remove);
        var moveLeft = new Button
        {
            Content = "Move left",
            IsEnabled = owner.CanEdit && owner.IsEditMode && tabber.Panes[0].Id != selected.Id
        };
        Avalonia.Automation.AutomationProperties.SetName(moveLeft, "Move tab left");
        moveLeft.Click += async (_, _) => await Apply("move-left", selected.Id);
        var moveRight = new Button
        {
            Content = "Move right",
            IsEnabled = owner.CanEdit && owner.IsEditMode && tabber.Panes[^1].Id != selected.Id
        };
        Avalonia.Automation.AutomationProperties.SetName(moveRight, "Move tab right");
        moveRight.Click += async (_, _) => await Apply("move-right", selected.Id);
        var duplicate = new Button { Content = "Duplicate tab", IsEnabled = owner.CanEdit && owner.IsEditMode };
        Avalonia.Automation.AutomationProperties.SetName(duplicate, "Duplicate tab");
        duplicate.Click += async (_, _) => await Apply("duplicate", selected.Id);
        // These share the existing pending-caption gesture and its canonical undo.
        // A focus change must not commit/rebuild the name before the actual click.
        actions.Add(moveLeft); actions.Add(moveRight); actions.Add(duplicate);
        options.Children.Add(name); options.Children.Add(moveLeft); options.Children.Add(moveRight);
        options.Children.Add(duplicate); options.Children.Add(remove); panel.Children.Add(options);
        lock (_ownershipGate)
            _nameRefreshes[block.Id] = () =>
            {
                // Only this still-mounted metadata group may take a fresh lease.
                // Captured in-flight delegates retain the old, permanently retired
                // lease. Never renew a group retired by removal/Undo or remounting.
                if (lifetime.IsRetired || !sameStructure() ||
                    !_controls.TryGetValue(block.Id, out var current) || !ReferenceEquals(current, lifetime)) return;
                var updated = owner.FindBlock(block.Id)!;
                var nextSelected = updated.Tabber!.Panes.Single(pane => pane.Id == selected.Id);
                var panes = updated.Tabber.Panes.ToArray();
                lifetime.Retire();
                lifetime = new ControlLifetime(owner.CaptureTabberControls(updated));
                _controls[block.Id] = lifetime;
                var acceptedLifetime = lifetime;
                void PresentName()
                {
                    if (_disposed || !acceptedLifetime.IsCurrent()) return;
                    if (name.Text == selected.Title || name.Text?.Trim() == nextSelected.Title) name.Text = nextSelected.Title;
                    selected = nextSelected;
                    void PublishCaptions()
                    {
                        if (_disposed || !acceptedLifetime.IsCurrent()) return;
                        foreach (var pane in panes)
                        {
                            var button = tabButtons[pane.Id];
                            button.Content = pane.Title;
                            Avalonia.Automation.AutomationProperties.SetName(button, "Open tab " + pane.Title);
                        }
                    }
                    if (pointerTarget is null) PublishCaptions(); else pendingCaption = PublishCaptions;
                }
                if (Dispatcher.UIThread.CheckAccess()) PresentName(); else Dispatcher.UIThread.Post(PresentName);
            };
        PaneEditor editor;
        lock (_ownershipGate)
        {
            if (!_editors.TryGetValue(selected.PageId, out editor!))
            {
                editor = new PaneEditor(owner.CreatePaneModel(selected.PageId));
                _editors.Add(selected.PageId, editor);
            }
        }
        editor.Model.SyncPaneMode(owner.IsEditMode);
        if (editor.Root.Parent is Panel old) old.Children.Remove(editor.Root);
        panel.Children.Add(editor.Root);
        editor.Queue();
        return panel;
    }

    public async Task<IBoardsPresentationClosePreparation?> PrepareAsync(CancellationToken token)
    {
        Task[] retirements;
        PaneEditor[] editors;
        lock (_ownershipGate) { editors = _editors.Values.ToArray(); retirements = _retirements.ToArray(); }
        await Task.WhenAll(retirements);
        var preparations = new List<IBoardsPresentationClosePreparation>();
        foreach (var editor in editors)
        {
            await editor.WhenIdleAsync();
            var preparation = await editor.Model.PrepareDatabaseCloseAsync(token);
            if (preparation is null)
            {
                foreach (var accepted in preparations) await accepted.AbortAsync();
                return null;
            }
            preparations.Add(preparation);
        }
        return new PanePreparation(preparations);
    }
    private sealed class PanePreparation(IReadOnlyList<IBoardsPresentationClosePreparation> preparations) : IBoardsPresentationClosePreparation
    {
        public bool IsCurrent => preparations.All(item => item.IsCurrent);
        public async Task CommitAsync(CancellationToken token = default) { foreach (var item in preparations) await item.CommitAsync(token); }
        public async Task AbortAsync() { foreach (var item in preparations) await item.AbortAsync(); }
        public async ValueTask DisposeAsync() { foreach (var item in preparations) await item.DisposeAsync(); }
    }
    public ValueTask DisposeAsync()
    { lock (_ownershipGate) return new(_disposeTask ??= DisposeCoreAsync()); }
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        Task[] retirements;
        lock (_ownershipGate)
        {
            foreach (var controls in _controls.Values) controls.Retire();
            _controls.Clear();
            _nameRefreshes.Clear();
            foreach (var editor in _editors.Values) _retirements.Add(editor.DisposeAsync().AsTask());
            _editors.Clear(); retirements = _retirements.ToArray();
        }
        await Task.WhenAll(retirements);
    }

    private sealed class PaneEditor : IAsyncDisposable
    {
        public BoardsViewModel Model { get; }
        public StackPanel Root { get; } = new() { Spacing = 8 };
        private readonly StackPanel _blocks = new();
        private readonly Canvas _absolute = new();
        private readonly Canvas _ink = new();
        private readonly BoardInkInteractionController _inkOwner;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<Task> _renders = [];
        private volatile bool _disposed;
        private readonly object _disposeGate = new();
        private Task? _disposeTask;
        private sealed record FocusContinuation(TopLevel Top, string Name, int Caret, int Start, int End,
            Func<bool> IsCurrent);
        private volatile FocusContinuation? _focusContinuation;
        public PaneEditor(BoardsViewModel model)
        {
            Model = model;
            Model.BindThemeSurface(Root);
            var viewport = new Grid();
            viewport.Children.Add(_blocks); viewport.Children.Add(_absolute); viewport.Children.Add(_ink);
            Root.Children.Add(viewport);
            Root.GotFocus += OnFocused;
            Root.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(RestoreEditorFocus);
            _inkOwner = new(_ink, model);
            Model.RebuildRequested += Queue;
            Model.SelectionChanged += Model.RefreshSharedToolbar;
        }
        private void OnFocused(object? sender, FocusChangedEventArgs args) => Model.ActivateToolbar();
        public void CaptureEditorFocus()
        {
            if (_disposed || TopLevel.GetTopLevel(Root) is not { } top ||
                top.FocusManager?.GetFocusedElement() is not TextBox input ||
                !Root.IsVisualAncestorOf(input) || string.IsNullOrEmpty(input.Name)) return;
            ClearEditorFocus();
            _focusContinuation = new(top, input.Name, input.CaretIndex, input.SelectionStart, input.SelectionEnd,
                Model.CapturePaneFocusLifetime());
            // Remember focus activity, not just the final focused control. A user can
            // focus Search and then blur it while this pane is still awaiting render.
            top.AddHandler(InputElement.GotFocusEvent, OnNewFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        // Projection publication may run off UI. Revoke the lease here, but leave
        // event detachment and all visual work to the UI thread.
        public void ValidateEditorFocus() => _ = _focusContinuation?.IsCurrent();
        private void OnNewFocus(object? sender, FocusChangedEventArgs args) => ClearEditorFocus();
        private void ClearEditorFocus()
        {
            if (_focusContinuation is not { } saved) return;
            _focusContinuation = null;
            saved.Top.RemoveHandler(InputElement.GotFocusEvent, OnNewFocus);
        }
        private void RestoreEditorFocus()
        {
            if (_focusContinuation is not { } saved) return;
            if (_disposed || !saved.IsCurrent()) { ClearEditorFocus(); return; }
            if (!ReferenceEquals(TopLevel.GetTopLevel(Root), saved.Top)) return;
            var replacement = Root.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(input => input.Name == saved.Name);
            if (replacement is null || !replacement.IsEffectivelyVisible || !replacement.IsEffectivelyEnabled) return;
            ClearEditorFocus();
            if (!replacement.Focus()) return;
            var length = replacement.Text?.Length ?? 0;
            replacement.CaretIndex = Math.Clamp(saved.Caret, 0, length);
            replacement.SelectionStart = Math.Clamp(saved.Start, 0, length);
            replacement.SelectionEnd = Math.Clamp(saved.End, 0, length);
        }
        public void Queue()
        {
            if (_disposed) return;
            _renders.RemoveAll(task => task.IsCompleted);
            _renders.Add(RenderAsync());
        }
        public Task WhenIdleAsync() => Task.WhenAll(_renders.ToArray());
        private async Task RenderAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_disposed) return;
                var boxes = await Model.GetCanvasObjectsAsync();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    using var themeScope = BoardsTheme.UseSurface(Root);
                    BlockRenderer.Rebuild(_blocks, Model, boxes, _absolute);
                    RestoreEditorFocus();
                    Model.RefreshSharedToolbar();
                });
                await _inkOwner.RenderAsync();
            }
            catch (Exception error) { Model.Set("StatusText", "Tab content could not be rendered: " + error.Message); }
            finally { _gate.Release(); }
        }
        public ValueTask DisposeAsync()
        {
            lock (_disposeGate) return new(_disposeTask ??= DisposeCoreAsync());
        }
        private async Task DisposeCoreAsync()
        {
            _disposed = true;
            Model.RetirePane();
            var renders = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Root.IsEnabled = false;
                ClearEditorFocus();
                Root.GotFocus -= OnFocused;
                Model.RebuildRequested -= Queue; Model.SelectionChanged -= Model.RefreshSharedToolbar;
                Model.Dispose(); _inkOwner.Dispose();
                return _renders.ToArray();
            });
            await Task.WhenAll(renders);
            await _inkOwner.DrainAsync();
            await Model.DisposeDatabasesAsync();
            _gate.Dispose();
        }
    }
}
