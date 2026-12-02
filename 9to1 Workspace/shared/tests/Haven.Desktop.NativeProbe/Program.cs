using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Tests;

NativePopupProbeApplication.GamesMode = args.Contains("--games", StringComparer.Ordinal);
if (NativePopupProbeApplication.GamesMode)
    GamesNativeWorkflowProbe.VerifyPrivateDisplay();
var builder = CuiNativeHost.ConfigureFonts(AppBuilder.Configure<NativePopupProbeApplication>())
    .UsePlatformDetect();
if (NativePopupProbeApplication.GamesMode)
    builder = builder.With(new Avalonia.X11PlatformOptions
    {
        OverlayPopups = true,
        RenderingMode = [Avalonia.X11RenderingMode.Software]
    });
return builder.StartWithClassicDesktopLifetime(args);

internal sealed class NativePopupProbeApplication : Application
{
    internal static bool GamesMode { get; set; }

    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this, "Home");

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("The native popup probe requires the classic desktop lifetime.");

        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            var exitCode = 0;
            try
            {
                if (GamesMode)
                {
                    await GamesNativeWorkflowProbe.RunAsync(
                        Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_CAPTURE_DIR")
                            ?? throw new InvalidOperationException("Set HAVEN_GAMES_PROBE_CAPTURE_DIR to an absolute evidence directory."),
                        Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));
                    Console.WriteLine("Native Games disposable workflow passed; review its receipt for scope and engine qualification.");
                }
                else
                {
                    await ChatAddMenuNativePopupTests.RunAsync(requireNativePopup: true,
                        captureDirectory: Environment.GetEnvironmentVariable("HAVEN_NATIVE_POPUP_CAPTURE_DIR"));
                    await ChatThemeAdaptationTests.RunAsync(
                        Environment.GetEnvironmentVariable("HAVEN_NATIVE_POPUP_CAPTURE_DIR"));
                    Console.WriteLine("Native chat Add menu popup regression passed.");
                    Console.WriteLine("Native chat Home theme cycle regression passed.");
                }
            }
            catch (Exception error)
            {
                exitCode = 1;
                Console.Error.WriteLine(error);
            }
            finally
            {
                desktop.Shutdown(exitCode);
            }
        });

        base.OnFrameworkInitializationCompleted();
    }
}
