using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>Shared, paint-only feedback for an active status glyph.
/// Time comes from the owning window. No idle timer or layout translation.</summary>
public sealed class CuiActivityMotion : IDisposable
{
    private readonly Control _host;
    private readonly Action<double> _paint;
    private bool _enabled, _queued, _disposed;

    public CuiActivityMotion(Control host, Action<double> paint)
    {
        _host = host;
        _paint = paint;
        host.AttachedToVisualTree += Attached;
        host.DetachedFromVisualTree += Detached;
        host.PropertyChanged += VisibilityChanged;
        host.ResourcesChanged += ResourcesChanged;
    }

    internal static void AttachIcon(Control icon)
    {
        var translation = new TranslateTransform();
        icon.RenderTransform = translation;
        var motion = new CuiActivityMotion(icon, value => translation.Y = -value * 2);
        motion.SetActive(true);
    }

    public void SetActive(bool active)
    {
        if (_enabled == active || _disposed) return;
        _enabled = active;
        Schedule();
    }

    private void Attached(object? sender, VisualTreeAttachmentEventArgs args) => Schedule();
    private void Detached(object? sender, VisualTreeAttachmentEventArgs args) => _paint(0);
    private void ResourcesChanged(object? sender, ResourcesChangedEventArgs args) => Schedule();
    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty) Schedule();
    }

    private bool CanAnimate => _enabled && !_disposed && _host.IsEffectivelyVisible &&
        !(_host.TryFindResource("CuiReduceMotion", out var reduced) && reduced is true) &&
        !(_host.TryFindResource("CuiHighContrast", out var contrast) && contrast is true);

    private void Schedule()
    {
        if (_disposed) return;
        if (!CanAnimate || TopLevel.GetTopLevel(_host) is not { } top) { _paint(0); return; }
        if (_queued) return;
        _queued = true;
        top.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan time)
    {
        _queued = false;
        if (_disposed) return;
        if (!CanAnimate || !_host.IsAttachedToVisualTree()) { _paint(0); return; }
        _paint(Math.Sin(time.TotalSeconds * Math.Tau / 1.3));
        Schedule();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.AttachedToVisualTree -= Attached;
        _host.DetachedFromVisualTree -= Detached;
        _host.PropertyChanged -= VisibilityChanged;
        _host.ResourcesChanged -= ResourcesChanged;
    }
}
