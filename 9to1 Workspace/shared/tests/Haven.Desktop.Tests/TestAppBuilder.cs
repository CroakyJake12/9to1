/*
 * FILE DOCUMENTATION
 * Where: tests/Haven.Desktop.Tests/TestAppBuilder.cs, in the automated test suite, where executable examples protect behavior against regressions.
 * What: This file owns TestAppBuilder. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The test is intentionally close to the public behavior it protects, making failures describe a user-visible or architectural contract.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Skia;
using CakeOS.Cui.Runtime;
using Haven.Desktop;

[assembly: AvaloniaTestApplication(typeof(Haven.Desktop.Tests.TestAppBuilder))]

namespace Haven.Desktop.Tests;

/// <summary>
/// Represents test app builder and keeps its related state and behavior together.
/// </summary>
public static class TestAppBuilder
{
    /// <summary>
    /// Credential custody requires a private application root and deliberately
    /// refuses to rewrite an existing insecure one. The developer's real profile
    /// is not private on every machine, so a headless run must never adopt it:
    /// give the whole test process its own 0700 data directory instead. This is
    /// test isolation only; production custody is unchanged and still refuses an
    /// insecure root rather than repairing it.
    /// </summary>
    private static void UseIsolatedDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HAVEN_DATA_DIR"))) return;
        var root = Path.Combine(Path.GetTempPath(), "haven-desktop-tests",
            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("HAVEN_DATA_DIR", root);
    }

    /// <summary>
    /// Builds avalonia app from the currently available inputs.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        UseIsolatedDataDirectory();
        var captureFrames = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR"))
            || !string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("HAVEN_UNIFIED_HOME_CAPTURES"));
        var builder = AppBuilder.Configure<App>();
        if (captureFrames)
            builder = builder.UseSkia();

        return CuiNativeHost.ConfigureFonts(builder.UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            // Pixel capture needs the Skia-backed renderer; normal behavioural
            // tests retain the faster headless drawing implementation.
            UseHeadlessDrawing = !captureFrames
        }));
    }
}
