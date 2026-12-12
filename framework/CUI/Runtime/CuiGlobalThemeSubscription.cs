using Avalonia;
using Avalonia.Threading;
using CakeOS.Cui.Themes;

namespace CakeOS.Cui.Runtime;

/// <summary>Routes global palette observations to their original application without retaining its UI.</summary>
internal sealed class CuiGlobalThemeSubscription<T> : IDisposable where T : class
{
    private readonly WeakReference<T> _target;
    private readonly WeakReference<Application>? _application;
    private readonly Action<T> _refresh;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public CuiGlobalThemeSubscription(T target, Action<T> refresh)
    {
        _target = new(target);
        _refresh = refresh;
        if (Application.Current is { } application) _application = new(application);
        CuiThemeResourceApplier.PaletteChanged += Changed;
    }

    private void Changed(object? sender, EventArgs args)
    {
        Application? application = null;
        if (!_target.TryGetTarget(out var target) ||
            (_application is not null && !_application.TryGetTarget(out application)))
        {
            Dispose();
            return;
        }
        if (!ReferenceEquals(application, Application.Current)) return;
        // Offline document dispatchers need not have a running event loop.
        if (application is null && !_dispatcher.CheckAccess()) return;
        _refresh(target);
    }

    public void Dispose() => CuiThemeResourceApplier.PaletteChanged -= Changed;
}
