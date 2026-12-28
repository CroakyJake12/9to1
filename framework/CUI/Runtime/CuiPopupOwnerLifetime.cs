using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// Retires a transient popup when its opener or containing page becomes unavailable.
/// Native popups live outside the page's visual tree, so hiding a page does not hide them.
/// </summary>
internal sealed class CuiPopupOwnerLifetime
{
    private readonly Popup _popup;
    private readonly List<Visual> _owners = [];
    private long _generation;
    private bool _closeQueued;
    private TopLevel? _menuOwner;

    public static void ConfigureMenu(Popup popup)
    {
        CuiPopupPresentation.RequestTransparency(popup);
        _ = new CuiPopupOwnerLifetime(popup);
    }

    public CuiPopupOwnerLifetime(Popup popup)
    {
        _popup = popup;
        popup.Opened += OnOpened;
        popup.Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs args)
    {
        StopObserving();
        ++_generation;
        _closeQueued = false;
        if (_popup.PlacementTarget is not { } target) return;

        // Observe only the current open cycle. Closing removes every ancestor subscription;
        // reopening after a page move takes a fresh ancestry rather than retaining the old page.
        foreach (var owner in target.GetVisualAncestors().Prepend(target))
        {
            _owners.Add(owner);
            owner.PropertyChanged += OnOwnerChanged;
        }

        // A menu opened from a command can leave keyboard focus in the
        // window that opened it. Escape must still dismiss that menu.
        if (_popup.Child is ContextMenu && TopLevel.GetTopLevel(target) is { } root)
        {
            _menuOwner = root;
            root.AddHandler(InputElement.KeyDownEvent, DismissMenu, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        if (Unavailable(target)) QueueClose(target);
    }

    private void DismissMenu(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.Handled || !_popup.IsOpen ||
            _popup.Child is not ContextMenu { IsOpen: true } menu) return;
        menu.Close();
        args.Handled = true;
    }

    private static bool Unavailable(Control target) => !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled
        || target.GetVisualAncestors().Prepend(target).Any(owner => owner.Opacity <= 0)
        || TopLevel.GetTopLevel(target) is Window { WindowState: WindowState.Minimized };

    private void OnOwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (((change.Property == Visual.IsVisibleProperty || change.Property == InputElement.IsEnabledProperty)
                && change.NewValue is false)
            || (change.Property == Visual.OpacityProperty && change.NewValue is double opacity && opacity <= 0)
            || (change.Property == Window.WindowStateProperty && change.NewValue is WindowState.Minimized))
        {
            if (_popup.PlacementTarget is { } target) QueueClose(target);
        }
    }

    private void QueueClose(Control target)
    {
        if (_closeQueued) return;
        _closeQueued = true;
        var generation = _generation;
        // Finish the current Opened/focus callbacks before the close notification, including
        // a focus handler making the opener unavailable. A synchronous close could otherwise
        // let a later producer callback subscribe after Closed.
        Dispatcher.UIThread.Post(() =>
        {
            if (_generation != generation) return;
            _closeQueued = false;
            if (_popup.IsOpen && ReferenceEquals(_popup.PlacementTarget, target) && Unavailable(target))
            {
                // The two-way IsOpen binding clears expanded state, preserving selection.
                _popup.Close();
            }
        }, DispatcherPriority.Input);
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        ++_generation;
        _closeQueued = false;
        StopObserving();
    }

    private void StopObserving()
    {
        _menuOwner?.RemoveHandler(InputElement.KeyDownEvent, DismissMenu);
        _menuOwner = null;
        foreach (var owner in _owners) owner.PropertyChanged -= OnOwnerChanged;
        _owners.Clear();
    }
}
