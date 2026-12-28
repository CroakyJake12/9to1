using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace HavenOS.Apps.Browse;

// Headless processes have no monitor of their own. Seed the compositor
// from the active 9to1 window at launch; the live tab still owns its
// per-monitor CSS viewport, render scale, input and subsequent resizes.
internal sealed record LinuxBrowserDisplay(int Width, int Height, double Scale)
{
    internal static async Task<LinuxBrowserDisplay?> CurrentAsync(CancellationToken token)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return null;
        return await Dispatcher.UIThread.InvokeAsync<LinuxBrowserDisplay?>(() =>
        {
            var window = desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
            if (window?.Screens.ScreenFromVisual(window) is not { } monitor ||
                window.RenderScaling is < 0.5 or > 4 || !double.IsFinite(window.RenderScaling)) return null;
            var scale = window.RenderScaling;
            return new(Math.Clamp((int)Math.Round(monitor.Bounds.Width / scale), 1, 16384),
                Math.Clamp((int)Math.Round(monitor.Bounds.Height / scale), 1, 16384), scale);
        }, DispatcherPriority.Normal, token).GetTask().ConfigureAwait(false);
    }
}
