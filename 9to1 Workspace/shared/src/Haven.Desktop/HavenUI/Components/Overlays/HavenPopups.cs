using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Haven.Desktop.HavenUI.Components;

/// <summary>
/// Canonical light-dismiss bridge for older code-built flyouts whose semantic
/// role is not yet specific enough for HavenPopup or HavenDropdown.
/// </summary>
public sealed class HavenAdaptivePopup : Flyout
{
    public HavenAdaptivePopup()
    {
        ShowMode = FlyoutShowMode.Transient;
        FlyoutPresenterClasses.Add("havenAdaptivePopupPresenter");
    }
}

/// <summary>
/// Canonical light-dismiss desktop popup. Content should be a HavenPopupCard;
/// clicking outside closes it as required by slide 6.
/// </summary>
public class HavenPopup : Flyout
{
    public HavenPopup()
    {
        Placement = PlacementMode.AnchorAndGravity;
        PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.Bottom;
        PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.Bottom;
        ShowMode = FlyoutShowMode.Transient;
        FlyoutPresenterClasses.Add("havenPopupPresenter");
    }
}

/// <summary>Bottom-edge, touch-friendly light-dismiss popup for compact layouts.</summary>
public sealed class HavenMobilePopup : Flyout
{
    public HavenMobilePopup()
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft;
        ShowMode = FlyoutShowMode.Transient;
        FlyoutPresenterClasses.Add("havenMobilePopupPresenter");
    }
}

/// <summary>Menu and editor flyouts follow the theme of the invoking surface, even
/// when the platform puts their presenter in a detached native window.</summary>
public sealed class HavenDropdown : Flyout
{
    public HavenDropdown()
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft;
        ShowMode = FlyoutShowMode.Transient;
        FlyoutPresenterClasses.Add("havenDropdownPresenter");
        Opening += (_, _) => ConnectSurface();
        Closed += (_, _) => DisconnectSurface();
    }

    private IDisposable? _background;
    private IDisposable? _edge;

    private void ConnectSurface()
    {
        DisconnectSurface();
        if (Target is not { } anchor || Content is not HavenDropdownCard card) return;
        if (!anchor.TryFindResource("CuiPopupOpaqueFallbackBrush", out _)) return;
        _background = card.Bind(Border.BackgroundProperty, anchor.GetResourceObservable("CuiPopupOpaqueFallbackBrush"));
        _edge = card.Bind(Border.BorderBrushProperty, anchor.GetResourceObservable("CuiPopupBorderBrush"));
        card.SetCurrentValue(Border.BorderThicknessProperty, new Thickness(1));
    }

    private void DisconnectSurface()
    {
        _edge?.Dispose();
        _edge = null;
        _background?.Dispose();
        _background = null;
    }
}
