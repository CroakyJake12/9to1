using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperSavedProjectsPage
{
    internal HomeNativeWindowsComposition? StarterOwner { get; set; }
    internal string? StarterProfile { get; set; }
    private long? _starterGesture;

    private void TrackStarterClick()
    {
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) Mark(e.Source);
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) Mark(e.Source);
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Space) Mark(e.Source);
        }, RoutingStrategies.Tunnel);

        void Mark(object? source)
        {
            if (source is not Avalonia.Visual element || element.GetSelfAndVisualAncestors()
                .OfType<Button>().FirstOrDefault() is not { Name: "dev-check-and-create", IsEffectivelyEnabled: true })
                return;
            _starterGesture = _templateInputRevision;
            // Only the matching command in this input dispatch may consume it.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _starterGesture = null);
        }
    }
}
