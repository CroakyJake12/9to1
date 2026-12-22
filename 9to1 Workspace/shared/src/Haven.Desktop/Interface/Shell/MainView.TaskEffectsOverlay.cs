using Microsoft.Extensions.DependencyInjection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.TaskEffects;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private TaskEffectActivityCuiView? _taskEffectsOverlay;

    private void InitialiseTaskEffectsOverlay()
    {
        if (Content is not Grid root) return;
        _taskEffectsOverlay = new TaskEffectActivityCuiView(
            App.Services?.GetService<V10TaskEffectActivityService>())
        {
            IsVisible = false,
            Width = 380,
            MaxHeight = 760,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 60, 16, 0)
        };
        var toggle = new Button
        {
            Content = "Task effects",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 0, 0),
            MinHeight = 34
        };
        toggle.Click += (_, _) => _taskEffectsOverlay.IsVisible = !_taskEffectsOverlay.IsVisible;
        var overlay = new Grid();
        Grid.SetRowSpan(overlay, 2);
        overlay.Children.Add(toggle);
        overlay.Children.Add(_taskEffectsOverlay);
        root.Children.Add(overlay);
    }
}
