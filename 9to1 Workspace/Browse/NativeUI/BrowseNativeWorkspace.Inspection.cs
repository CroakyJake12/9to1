using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace HavenOS.Apps.Browse;

/// <summary>A page gesture carries only a position relative to the requesting
/// engine surface. The host must still verify the current focused tab and root.</summary>
public sealed class BrowseInspectEventArgs : RoutedEventArgs
{
    public static readonly RoutedEvent<BrowseInspectEventArgs> InspectEvent =
        RoutedEvent.Register<Control, BrowseInspectEventArgs>("InspectPageElement", RoutingStrategies.Bubble);

    public Point Position { get; }
    public BrowseInspectEventArgs(Point position) : base(InspectEvent) => Position = position;
}

public sealed partial class BrowseNativeWorkspace
{
    private Func<BrowseTabSnapshot, bool>? _mayInspect;
    private Func<Guid, CancellationToken, Task>? _inspectDocument;

    public void BindDocumentTools(Func<BrowseTabSnapshot, bool> available, Func<Guid, CancellationToken, Task> inspect)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(inspect);
        if (_inspectDocument != null) throw new InvalidOperationException("A document inspector is already attached.");
        _mayInspect = available;
        _inspectDocument = inspect;
        Changed();
    }

    public void ReleaseDocumentTools()
    {
        Dispatcher.UIThread.VerifyAccess();
        _mayInspect = null;
        _inspectDocument = null;
    }
}
