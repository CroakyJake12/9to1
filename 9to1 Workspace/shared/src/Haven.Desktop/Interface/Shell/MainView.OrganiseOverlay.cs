using Microsoft.Extensions.DependencyInjection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Organise;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private OrganiseConversationCuiView? _organiseConversationOverlay;

    private void InitialiseOrganiseConversationOverlay()
    {
        if (Content is not Grid root) return;
        _organiseConversationOverlay = new OrganiseConversationCuiView(
            App.Services?.GetService<V10OrganiseContextService>())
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
            Content = "Organise",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 16, 0),
            MinHeight = 34
        };
        toggle.Click += (_, _) =>
            _organiseConversationOverlay.IsVisible = !_organiseConversationOverlay.IsVisible;
        var overlay = new Grid();
        Grid.SetRowSpan(overlay, 2);
        overlay.Children.Add(toggle);
        overlay.Children.Add(_organiseConversationOverlay);
        root.Children.Add(overlay);
    }
}
