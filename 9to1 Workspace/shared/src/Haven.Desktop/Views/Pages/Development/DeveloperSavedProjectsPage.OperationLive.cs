#if HAVEN_OPERATION_LIVE
using System.Diagnostics;
using Avalonia;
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
        string? completed = baseline;
        long detected = 0;
        const string sourceLayer = "Operation Live: DeveloperLanding source";
        SolidColorBrush? activeBackground = null;
        Thickness? activePadding = null;
        var busy = false;
        const string debounceSetting = "HAVEN_OPERATION_LIVE_DEBOUNCE_MS";
        var debounce = int.TryParse(Environment.GetEnvironmentVariable(debounceSetting), out var ms)
            ? Math.Clamp(ms, 20, 500) : 32;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(debounce) };
        FileSystemWatcher watcher;
        try
        {
            watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("ERROR — Live Reload Stalled | LR009: cannot watch the selected CUI source.");
            return;
        }
        var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Schedule()
        {
            if (!IsCurrent(generation)) return;
            detected = Stopwatch.GetTimestamp();
            timer.Stop(); timer.Start();
        }
        void Queue() => Dispatcher.UIThread.Post(Schedule, DispatcherPriority.Normal);
        watcher.Changed += (_, _) => Queue();
        watcher.Created += (_, _) => Queue();
        watcher.Renamed += (_, _) => Queue();
        watcher.Error += (_, _) => Queue(); // Recover from missed events by reading the exact selected file again.
        heartbeat.Tick += (_, _) =>
        {
            if (IsCurrent(generation)) return;
            timer.Stop(); heartbeat.Stop(); watcher.Dispose();
        };
        timer.Tick += async (_, _) =>
        {
            if (!IsCurrent(generation)) { timer.Stop(); return; }
            if (busy || _host is null) return;
            timer.Stop();
            var buttons = _host.GetVisualDescendants().OfType<Button>().Where(control =>
                AutomationProperties.GetAutomationId(control) == DeveloperLandingLiveCompiler.ButtonId && control.IsVisible).Take(2).ToArray();
            if (buttons.Length != 1) return;
            var button = buttons[0];
            busy = true;
            try
            {
                var source = await Task.Run(() => ReadLiveSource(path));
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
                var background = outcome.Background is { } colour ? new SolidColorBrush(Color.Parse(colour)) : null;
                try
                {
                    ApplyOverride(button, "Background", background);
                    ApplyOverride(button, "Padding", outcome.Padding);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                {
                    // Only this source layer's two in-memory values are recoverable. Never
                    // attempt to roll back input events, file writes or arbitrary application state.
                    var paddingRestored = TryRestore(button, "Padding", activePadding);
                    var backgroundRestored = TryRestore(button, "Background", activeBackground);
                    var result = paddingRestored && backgroundRestored ? "Previous overrides restored." : "Restoration incomplete.";
                    Console.Error.WriteLine($"ERROR — Live Reload Stalled | LR008: the mounted button refused an override. {result}");
                    return;
                }
                activeBackground = background;
                activePadding = outcome.Padding;
                // Time to native property application, not presented/composited pixels.
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"operation-live native target={DeveloperLandingLiveCompiler.ButtonId} pid={Environment.ProcessId} compile_ms={outcome.CompileMs:F2} apply_ms={Stopwatch.GetElapsedTime(apply).TotalMilliseconds:F2} detected_to_apply_ms={Stopwatch.GetElapsedTime(detected).TotalMilliseconds:F2}"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The source may be atomically replaced. Do not change the running component.
                // The watcher will signal a complete write or rename.
            }
            finally { busy = false; }
        };
        void ApplyOverride(Button button, string property, object? value)
        {
            if (value is null) { CuiPropertyPresentation.Remove(button, property, CuiPropertyLevel.Instance, sourceLayer); return; }
            if (!CuiPropertyPresentation.Set(button, property, value, CuiPropertyLevel.Instance, sourceLayer))
                throw new InvalidOperationException("The scoped CUI presentation property is not writable.");
        }
        bool TryRestore(Button button, string property, object? value)
        {
            try { ApplyOverride(button, property, value); return true; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return false; }
        }

        try
        {
            watcher.EnableRaisingEvents = true;
            heartbeat.Start();
            Schedule(); // Apply a valid saved edit when reopening the debug page.
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            watcher.Dispose();
            Console.Error.WriteLine("ERROR — Live Reload Stalled | LR009: cannot watch the selected CUI source.");
        }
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
