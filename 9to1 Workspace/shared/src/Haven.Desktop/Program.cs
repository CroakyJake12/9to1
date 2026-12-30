/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Desktop/Program.cs, in the Desktop composition layer, which starts and wires the Avalonia application.
 * What: This file owns Program. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The file keeps one cohesive responsibility in a predictable location so callers can find and replace it without unrelated changes.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia;

namespace Haven.Desktop;

/// <summary>
/// Represents program and keeps its related state and behavior together.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Maximum thread pool threads to configure (up to 96 cores).
    /// </summary>
    private const int MaxThreadPoolThreads = 96;

    /// <summary>
    /// Performs the main step owned by this component.
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        // Rolling-updater probe: print build identity and exit before any GUI/bootstrap work,
        // so the separate Haven.Updater can verify a swapped build actually runs (or roll back).
        if (Haven.Infrastructure.RollingUpdateProbe.TryRun(args, Console.Out)) return;
#if !ANDROID
        if (Services.LinuxHomeRootServiceUnitArtifactCommand.IsInvocation(args))
        {
            Environment.ExitCode = Services.LinuxHomeRootServiceUnitArtifactCommand.Run(args, Console.Out, Console.Error);
            return;
        }
        if (Services.LinuxHomeRootServiceCommand.IsInvocation(args))
        {
            Environment.ExitCode = Services.LinuxHomeRootServiceCommand.Run(args, Console.Out, Console.Error);
            return;
        }
        if (Services.LinuxHomeBootstrapActivationCommand.IsInvocation(args))
        {
            Environment.ExitCode = Services.LinuxHomeBootstrapActivationCommand.Run(args, Console.Out, Console.Error);
            return;
        }
        if (Services.LinuxHomePublisherEnrollmentCommand.IsInvocation(args))
        {
            Environment.ExitCode = Services.LinuxHomePublisherEnrollmentCommand.Run(args, Console.Out, Console.Error);
            return;
        }
#endif
        // Explicit create-new setup owns all its refusals BEFORE generic bootstrap
        // reporting can construct a default Haven/Logs directory.
        if (Services.WindowsNativePersonalTaskStoreSetupCommand.IsInvocation(args))
        {
            if (!Services.WindowsNativePersonalTaskStoreSetupCommand.Run(args, Console.Out, Console.Error)) return;
            args = [];
        }
        try
        {
#if !ANDROID
            args = App.CaptureOriginalLinuxRootLaunchLocators(args);
            args = App.CaptureOriginalNativeHomeLaunchLocators(args);
            args = App.CaptureOriginalHomeRootLaunchLocators(args);
#endif
            ConfigureThreadPool();
            if (args.Length > 0 && args[0] == "--local-task-console")
            {
                Environment.ExitCode = Services.OriginalLocalTaskConsole.RunAsync(args[1..]).GetAwaiter().GetResult();
                return;
            }
            if (args.Any(arg => string.Equals(arg, "--safe-mode", StringComparison.Ordinal)))
            {
                Haven.Application.RuntimeSafetyState.EnableForcedSafeMode(
                    "Started in safe recovery mode (--safe-mode). Problematic session restoration is paused; your saved data is preserved.");
                args = args.Where(arg => !string.Equals(arg, "--safe-mode", StringComparison.Ordinal)).ToArray();
            }
            if (OperatingSystem.IsWindows())
                SetCurrentProcessExplicitAppUserModelID(DesktopProductIdentity.WindowsAppId);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            if (Services.WindowsNativePersonalTaskStoreSetupCommand.HasActualSetupObservation)
            {
                Services.WindowsNativePersonalTaskStoreSetupCommand.ReportFailure(ex, Console.Error);
                Environment.ExitCode = 1;
                return;
            }
            ReportBootstrapFailure(ex);
            Environment.ExitCode = 1;
        }
    }

    /// <summary>
    /// Configures the .NET thread pool to utilize up to 96 cores for parallel processing.
    /// </summary>
    private static void ConfigureThreadPool()
    {
        var coreCount = Environment.ProcessorCount;
        var threadCount = Math.Min(coreCount, MaxThreadPoolThreads);

        ThreadPool.GetMinThreads(out var currentWorkers, out var currentIo);
        ThreadPool.SetMinThreads(Math.Max(currentWorkers, threadCount), currentIo);
        // Keep the runtime's adaptive maximum. Capping both worker and I/O threads
        // at the CPU count starves unrelated startup/restore work behind blocked I/O.

        Console.WriteLine($"[9to1] Thread pool minimum: {Math.Max(currentWorkers, threadCount)} workers (cores: {coreCount}); adaptive runtime maximum preserved.");
    }

    /// <summary>
    /// Builds avalonia app from the currently available inputs.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp() =>
        CakeOS.Cui.Runtime.CuiNativeHost.ConfigureFonts(AppBuilder.Configure<App>())
            .UsePlatformDetect()
            // The GNOME/X11 session suppresses or misplaces Avalonia's native popup
            // windows, so menus, combo dropdowns and context flyouts never appeared
            // (owner-reported 17 November 2026). In-window overlays render reliably
            // and are positioned by the same code path that already works for tooltips.
            .With(new Avalonia.X11PlatformOptions { OverlayPopups = true })
            // X11 can drop disjoint text and action regions while a live
            // transcript advances. Use the compositor's single bounding
            // rectangle on Linux and keep the platform renderer.
            .With(new Avalonia.Rendering.Composition.CompositionOptions
            {
                UseRegionDirtyRectClipping = OperatingSystem.IsLinux() ? false : null
            })
            .LogToTrace();

    /// <summary>
    /// Performs the report bootstrap failure step owned by this component.
    /// </summary>
    private static void ReportBootstrapFailure(Exception exception)
    {
        string? logPath = null;
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var logDirectory = Path.Combine(appData, "Haven", "Logs");
            Directory.CreateDirectory(logDirectory);
            logPath = Path.Combine(logDirectory, "startup-bootstrap-failure.log");
            var entry = $"[{DateTimeOffset.Now:O}] 9to1 bootstrap failed.{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(logPath, entry, new UTF8Encoding(false));
        }
        catch
        {
            // Reporting must never hide the original startup failure.
        }

        try
        {
            Console.Error.WriteLine(exception);
        }
        catch
        {
        }

        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var detail = exception.GetBaseException().Message;
            var location = string.IsNullOrWhiteSpace(logPath)
                ? "The startup log could not be written."
                : $"Full details were written to:{Environment.NewLine}{logPath}";
            MessageBoxW(
                IntPtr.Zero,
                $"9to1 could not start.{Environment.NewLine}{Environment.NewLine}{detail}{Environment.NewLine}{Environment.NewLine}{location}",
                "9to1 startup failed",
                0x00000010);
        }
        catch
        {
        }
    }

    /// <summary>
    /// Performs the set current process explicit app user model id step owned by this component.
    /// </summary>
    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>
    /// Performs the message box w step owned by this component.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}

internal static class DesktopProductIdentity
{
    internal static string DisplayName { get; } = typeof(Program).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyTitleAttribute), inherit: false)
        .OfType<System.Reflection.AssemblyTitleAttribute>()
        .FirstOrDefault()?.Title ?? "Haven";

    internal static string WindowsAppId { get; } = typeof(Program).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "9to1.WindowsAppId")?.Value
        ?? typeof(Program).Assembly.GetName().Name
        ?? "Haven";
}
