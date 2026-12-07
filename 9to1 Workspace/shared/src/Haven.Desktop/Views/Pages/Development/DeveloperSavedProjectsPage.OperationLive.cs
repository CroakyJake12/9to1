#if HAVEN_OPERATION_LIVE
using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HavenOS.Apps.Dev;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperSavedProjectsPage
{
    partial void EnableOperationLiveDevelopment(long generation)
    {
        var path = Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE");
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) != "DeveloperLanding.cui") return;
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        string? observed = null, completed = baseline;
        long detected = 0;
        var busy = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += async (_, _) =>
        {
            if (!IsCurrent(generation)) { timer.Stop(); return; }
            if (busy || _host is null) return;
            var buttons = _host.GetVisualDescendants().OfType<Button>().Where(control =>
                AutomationProperties.GetAutomationId(control) == DeveloperLandingLiveCompiler.ButtonId && control.IsVisible).Take(2).ToArray();
            if (buttons.Length != 1) return;
            var button = buttons[0];
            busy = true;
            try
            {
                var source = await Task.Run(() => ReadLiveSource(path));
                if (source != observed)
                {
                    observed = source;
                    detected = Stopwatch.GetTimestamp();
                    return;
                }
                if (source is null || source == completed || !IsCurrent(generation)) return;
                var outcome = await Task.Run(() => DeveloperLandingLiveCompiler.Compile(baseline, source));
                if (!IsCurrent(generation) || !_host.GetVisualDescendants().Contains(button)) return;
                if (source != await Task.Run(() => ReadLiveSource(path)) || !IsCurrent(generation) ||
                    !_host.GetVisualDescendants().Contains(button)) return;
                completed = source;
                if (!outcome.Applicable)
                {
                    Console.Error.WriteLine($"ERROR — Live Reload Stalled | {outcome.Diagnostic} Previous valid revision retained.");
                    return;
                }
                var apply = Stopwatch.GetTimestamp();
                // CUI's template binds its effective paint store, not Avalonia's raw Button.Background.
                const string sourceLayer = "Operation Live: DeveloperLanding source";
                if (outcome.Background is { } colour)
                {
                    if (!CuiPropertyPresentation.Set(button, "Background", new SolidColorBrush(Color.Parse(colour)),
                        CuiPropertyLevel.Instance, sourceLayer))
                    {
                        Console.Error.WriteLine("ERROR — Live Reload Stalled | LR008: the mounted button did not accept its Background revision.");
                        return;
                    }
                }
                else CuiPropertyPresentation.Remove(button, "Background", CuiPropertyLevel.Instance, sourceLayer);
                // Time to native property application, not presented/composited pixels.
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"operation-live native target={DeveloperLandingLiveCompiler.ButtonId} pid={Environment.ProcessId} compile_ms={outcome.CompileMs:F2} apply_ms={Stopwatch.GetElapsedTime(apply).TotalMilliseconds:F2} detected_to_apply_ms={Stopwatch.GetElapsedTime(detected).TotalMilliseconds:F2}"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The source may be atomically replaced. Do not change the running component.
                observed = null;
            }
            finally { busy = false; }
        };
        timer.Start();
    }

    private static string? ReadLiveSource(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || file.Length > DeveloperLandingLiveCompiler.MaximumSourceChars) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(input);
        var buffer = new char[DeveloperLandingLiveCompiler.MaximumSourceChars + 1];
        var count = reader.ReadBlock(buffer);
        return count <= DeveloperLandingLiveCompiler.MaximumSourceChars ? new string(buffer, 0, count) : null;
    }

}
#endif
