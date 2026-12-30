using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// Canonical floating sidebar container shared across 9to1 surfaces (Settings, Home, Files,
/// Planner, Assistants, Stacks, Build, etc.). Provides the unified borderless floating panel
/// geometry, margin, corner radius, and live theme-bound surface brush while still allowing
/// individual surfaces or subclasses to override spacing and layout details.
/// </summary>
public class CuiSidebarControl : CuiContainerControl
{
    private const string SurfaceSource = "CUI sidebar surface";
    private IDisposable? _backgroundSubscription;

    public CuiSidebarControl(string layoutType = "Grid") : base(layoutType)
    {
        CornerRadius = new CornerRadius(18);
        Margin = new Thickness(6, 6, 0, 6);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(12, 10);
        ClipToBounds = true;
        EnableThemeSurfaceElevation();
        _backgroundSubscription = this.GetResourceObservable("CuiPanelBrush").Subscribe(new SidebarBrushObserver(brush =>
        {
            if (brush is IBrush resolved)
                CuiPropertyPresentation.Set(this, "Background", resolved, CuiPropertyLevel.Theme, SurfaceSource, -50);
        }));
    }

    public override void Dispose()
    {
        _backgroundSubscription?.Dispose();
        _backgroundSubscription = null;
        base.Dispose();
    }

    private sealed class SidebarBrushObserver(Action<object?> next) : IObserver<object?>
    {
        public void OnNext(object? value) => next(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}

/// <summary>
/// Spaces-specific floating sidebar that inherits <see cref="CuiSidebarControl"/> and adapts
/// spacing for the combined Space selector rail and contextual Space navigation panel.
/// </summary>
public sealed class CuiSpacesSidebarControl : CuiSidebarControl
{
    public CuiSpacesSidebarControl() : base("Grid")
    {
        // Inner Space selector rail and contextual sidebar manage their own internal padding
        // and scrollbar gutters inside the shared floating sidebar frame.
        Padding = new Thickness(0);
    }
}
