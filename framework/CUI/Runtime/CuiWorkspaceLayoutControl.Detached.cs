using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

public sealed partial class CuiWorkspaceLayoutControl
{
    // An owned window borrows the same live, bound body as the tile. It never
    // acquires another document, editor session or independent close authority.
    private readonly Dictionary<string, Window> _detached = new(StringComparer.Ordinal);
    private Visual[] _ownerChain = [];
    private bool _ownerRefreshPending;

    public event EventHandler<KeyEventArgs>? DetachedKeyDown;
    public event EventHandler<KeyEventArgs>? DetachedKeyUp;

    public void ActivateDetached(string tool)
    {
        if (_detached.TryGetValue(tool, out var window) && window.IsVisible)
            window.Activate();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_disposed) return;
        _ownerChain = this.GetSelfAndVisualAncestors().ToArray();
        foreach (var ancestor in _ownerChain) ancestor.PropertyChanged += OwnerChanged;
        QueueOwnerRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopObservingOwner();
        base.OnDetachedFromVisualTree(e);
    }

    private void StopObservingOwner()
    {
        foreach (var ancestor in _ownerChain) ancestor.PropertyChanged -= OwnerChanged;
        _ownerChain = [];
        foreach (var tool in _detached.Keys.ToArray()) CloseDetached(tool);
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != IsVisibleProperty) return;
        if (sender is Visual { IsVisible: false })
            foreach (var window in _detached.Values.ToArray()) window.Hide();
        QueueOwnerRefresh();
    }

    private void QueueOwnerRefresh()
    {
        if (_ownerRefreshPending || _disposed) return;
        _ownerRefreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _ownerRefreshPending = false;
            if (!_disposed) SynchronizeDetached();
        }, DispatcherPriority.Loaded);
    }

    private void CloseDetached(string tool)
    {
        if (!_detached.Remove(tool, out var window)) return;
        window.Content = null;
        window.Close();
    }

    private void SynchronizeDetached()
    {
        foreach (var tool in _detached.Keys.ToArray())
            if (!Model.Popped.Contains(tool)) CloseDetached(tool);

        if (_disposed || _ownerChain.Length == 0 || !IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner) return;
        foreach (var tool in Model.Popped.ToArray())
        {
            if (_detached.TryGetValue(tool, out var existing))
            {
                if (!existing.IsVisible) existing.Show(owner);
                continue;
            }

            var body = BodyFor(tool);
            var window = new Window
            {
                Title = TitleOf(tool), Width = 780, Height = 580, MinWidth = 320, MinHeight = 220,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                DataContext = DataContext
            };
            _detached.Add(tool, window);
            var returnToLayout = false;
            window.Closing += (_, args) =>
                returnToLayout = args.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined;
            window.Closed += (_, _) =>
            {
                if (!_detached.TryGetValue(tool, out var current) || !ReferenceEquals(current, window)) return;
                _detached.Remove(tool);
                window.Content = null;
                if (_disposed || !returnToLayout || !Model.Popped.Contains(tool)) return;
                Model.MoveIn(tool);
                RebuildTiles();
                RaiseLayoutChanged();
            };
            try
            {
                AutomationProperties.SetName(window, TitleOf(tool));
                window.AddHandler(KeyDownEvent, (_, args) => DetachedKeyDown?.Invoke(this, args),
                    Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                window.AddHandler(KeyUpEvent, (_, args) => DetachedKeyUp?.Invoke(this, args),
                    Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                window.Bind(Window.BackgroundProperty, this.GetResourceObservable("CuiWorkspaceBrush"));
                window.Content = body;
                window.Show(owner);
            }
            catch
            {
                CloseDetached(tool);
                Model.MoveIn(tool);
                throw;
            }
        }
    }
}
