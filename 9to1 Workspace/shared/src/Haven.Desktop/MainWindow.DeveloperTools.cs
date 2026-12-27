using Avalonia.Input;
using Avalonia.Interactivity;

namespace Haven.Desktop;

public sealed partial class MainWindow
{
    // Hosted shortcuts run before a web view can consume F12. No process-wide
    // fallback is available to an unbound window, including debug builds.
    internal void BindInspector(EventHandler<KeyEventArgs> handler) =>
        AddHandler(KeyDownEvent, handler, RoutingStrategies.Tunnel);

    internal void UnbindInspector(EventHandler<KeyEventArgs> handler) =>
        RemoveHandler(KeyDownEvent, handler);
}
