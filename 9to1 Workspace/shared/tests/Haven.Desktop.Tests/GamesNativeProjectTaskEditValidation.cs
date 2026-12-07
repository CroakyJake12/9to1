using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;
using static Haven.Desktop.Tests.GamesNativeProjectTaskInput;

namespace Haven.Desktop.Tests;

/// <summary>
/// The downstream witness for a genuinely reviewed agent edit. This borrower has
/// no source writer or Task permission API. Its caller must first complete the
/// original model/Task review; unavailable review ownership cannot reach this gate.
/// </summary>
internal static class GamesNativeProjectTaskEditValidation
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal sealed record Context(GamesWorkspacePage Page, Window Window, GamesNativeProjectTaskInput Input,
        string ProjectRoot, string ExpectedSource, string ExpectedOutput, string Executable,
        string EvidenceDirectory, IReadOnlyDictionary<string, string> OriginalFileHashes,
        Func<CancellationToken, Task<(GamesWorkspacePage Page, Window Window)>> ReopenAsync,
        CancellationToken Token);

    internal sealed record Receipt(bool ExactSourceChange, bool NativeReload, bool NativeCheck,
        bool NativePlay, bool NativeStop, bool NativePageReopen, string SourceSha256,
        string CheckOutputSha256, string RuntimeOutputSha256,
        GamesEmbeddedWindowEvidence.Receipt RuntimeFrame,
        IReadOnlyDictionary<string, string> EngineGeneratedFiles);

    private sealed record ProcessObservation(GodotLaunchMode Mode, int ProcessId, string Executable,
        string WorkingDirectory, string[] Arguments, int? ExitCode, bool Stopped);

    // Read-only observation of the exact existing page runner. We do not create,
    // signal, dispose or replace its process, progress sink, or completion task.
    private sealed class OwnedRunObservation : IDisposable
    {
        private readonly GodotProcessRunner _runner;
        private readonly object _runGate;
        private readonly object _gate = new();
        private readonly Dictionary<int, ProcessObservation> _processes = [];
        private readonly List<Exception> _failures = [];

        internal OwnedRunObservation(GodotProcessRunner runner)
        {
            _runner = runner;
            _runGate = typeof(GodotProcessRunner).GetField("_gate", PrivateInstance)?.GetValue(runner)
                ?? throw new InvalidOperationException("The retained actual runner has no process-custody gate.");
            _runner.StateChanged += Changed;
        }

        private void Changed(object? sender, EventArgs args)
        {
            try
            {
                ProcessObservation value;
                lock (_runGate)
                {
                    var run = typeof(GodotProcessRunner).GetField("_run", PrivateInstance)?.GetValue(_runner);
                    if (run is null) return;
                    var type = run.GetType();
                    var process = type.GetProperty("Process", PrivateInstance)?.GetValue(run) as Process
                        ?? throw new InvalidOperationException("The actual owned runner no longer exposes its retained process.");
                    var mode = type.GetProperty("Mode", PrivateInstance)?.GetValue(run) is GodotLaunchMode actualMode
                        ? actualMode : throw new InvalidOperationException("The actual owned run has no launch mode.");
                    var stopped = type.GetProperty("Stopped", PrivateInstance)?.GetValue(run) is true;
                    value = new ProcessObservation(mode, process.Id, process.StartInfo.FileName,
                        process.StartInfo.WorkingDirectory, process.StartInfo.ArgumentList.ToArray(),
                        process.HasExited ? process.ExitCode : null, stopped);
                }
                lock (_gate) _processes[value.ProcessId] = value;
            }
            catch (Exception error) { lock (_gate) _failures.Add(error); }
        }

        internal ProcessObservation RequireSingle(GodotLaunchMode mode)
        {
            lock (_gate)
            {
                if (_failures.Count != 0)
                    throw new AggregateException("The actual process evidence could not be observed.", _failures);
                return _processes.Values.Single(value => value.Mode == mode);
            }
        }

        public void Dispose() => _runner.StateChanged -= Changed;
    }

    internal static async Task<Receipt> RunAsync(Context context)
    {
        Dispatcher.UIThread.VerifyAccess(); GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        var page = context.Page; var window = context.Window; var token = context.Token;
        var evidence = Directory.CreateDirectory(Path.Combine(context.EvidenceDirectory, "reviewed-edit-runtime")).FullName;
        var sourcePath = Path.Combine(context.ProjectRoot, "main.gd");
        var expectedHash = HashText(context.ExpectedSource);
        var runner = typeof(GamesWorkspacePage).GetField("_runner", PrivateInstance)?.GetValue(page) as GodotProcessRunner
            ?? throw new InvalidOperationException("Use the retained actual Games engine runner.");
        using var runs = new OwnedRunObservation(runner);
        var steps = new List<object>();
        var engineMayCreateFiles = false;
        var reloaded = false; var checkedSource = false; var played = false; var stopped = false; var reopened = false;
        GamesEmbeddedWindowEvidence.Receipt? runtime = null;
        string? checkOutput = null, runtimeOutput = null;
        Exception? failure = null;

        T Control<T>(string key) where T : Control => page.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == "games-" + key);
        string? Label(string key) => page.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(control => control.Name == "games-" + key)?.Text;
        GodotSourceSnapshot? Source() => typeof(GamesWorkspacePage).GetField("_source", PrivateInstance)?.GetValue(page) as GodotSourceSnapshot;
        string Output()
        {
            var controls = typeof(GamesWorkspacePage).GetField("_controls", PrivateInstance)?.GetValue(page)
                as IReadOnlyDictionary<string, Control>;
            return controls?.GetValueOrDefault("output") is TextBox output ? output.Text ?? "" : "";
        }
        async Task WaitUntil(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                token.ThrowIfCancellationRequested();
                if (typeof(GamesWorkspacePage).GetField("_action", PrivateInstance)?.GetValue(page) is Task { IsFaulted: true } action)
                    await action;
                Require(timer.Elapsed < TimeSpan.FromSeconds(90), message + " " + Label("status"));
                await Task.Delay(35, token);
            }
        }
        async Task Click(string key, Func<bool> ready, bool idle = true)
        {
            await context.Input.ClickAsync(window, Control<Button>(key), token);
            await WaitUntil(() => ready() && (!idle || !page.HasActiveWork), key + " did not settle.");
            steps.Add(new { Action = key, Source = Source()?.RelativePath, SourceSha256 = Source()?.Sha256,
                Status = Label("status"), Utc = DateTimeOffset.UtcNow });
        }
        async Task OpenFile(string relative)
        {
            await Click("development", () => page.GetVisualDescendants().OfType<ListBox>().Any(control => control.Name == "games-files"));
            var files = Control<ListBox>("files");
            var row = files.Items.Cast<object>().Single(item =>
                item.GetType().GetProperty("File")?.GetValue(item) is GodotProjectFile file && file.RelativePath == relative);
            await context.Input.ChooseAsync(window, files, row, token);
            await Click("open-file", () => Source()?.RelativePath == relative);
        }
        Dictionary<string, string> VerifyAuthoredFiles()
        {
            var current = ProjectFileHashes(context.ProjectRoot);
            foreach (var original in context.OriginalFileHashes)
                Require(current.TryGetValue(original.Key, out var hash)
                    && hash == (original.Key == "main.gd" ? expectedHash : original.Value),
                    "The reviewed task or engine changed an unapproved source: " + original.Key);
            Require(context.OriginalFileHashes.ContainsKey("main.gd") && current["main.gd"] == expectedHash,
                "The actual task did not persist the exact reviewed one-line source change.");
            var generated = current.Where(item => !context.OriginalFileHashes.ContainsKey(item.Key))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            Require(generated.Count == 0 || engineMayCreateFiles && generated.Keys.All(IsEngineGeneratedPath),
                "A new file appeared outside the admitted original source and engine metadata set.");
            return generated;
        }
        bool IsEngineGeneratedPath(string path) => path.StartsWith(".godot/", StringComparison.Ordinal)
            || path.EndsWith(".gd.uid", StringComparison.Ordinal)
                && context.OriginalFileHashes.ContainsKey(path[..^4]);
        void DemandProcess(ProcessObservation process, GodotLaunchMode mode)
        {
            Require(process.Mode == mode && process.ProcessId > 0 && process.Executable == context.Executable
                && process.WorkingDirectory == context.ProjectRoot, "The actual engine ran outside the reviewed disposable project.");
            var path = Array.IndexOf(process.Arguments, "--path");
            Require(path >= 0 && path + 1 < process.Arguments.Length && process.Arguments[path + 1] == context.ProjectRoot
                && !process.Arguments.Contains("--editor", StringComparer.Ordinal), "The engine arguments do not identify the saved fixture.");
        }

        try
        {
            Require(Path.IsPathFullyQualified(context.Executable) && File.Exists(context.Executable), "Use the installed engine selected for this private fixture.");
            Require(File.ReadAllText(sourcePath) == context.ExpectedSource && HashFile(sourcePath) == expectedHash
                && !page.HasDirtySource, "An exact reviewed agent-authored source change is required before Reload/Check/Play.");
            VerifyAuthoredFiles();
            Require(Source()?.RelativePath == "main.gd", "Keep the original saved script selected through task completion.");
            await Click("reload", () => Source()?.RelativePath == "main.gd" && Source()?.Sha256 == expectedHash);
            Require(Source()?.Text == context.ExpectedSource && Control<TextBox>("source").Text == context.ExpectedSource,
                "Native Reload did not display the actual agent-authored saved source.");
            reloaded = true;
            await context.Input.CaptureAsync(window, "agent-edit-reloaded", token);

            // Import caches and script UIDs are engine outputs, recorded separately.
            // The original authored files retain exact hashes throughout this phase.
            engineMayCreateFiles = true;
            await Click("check", () => Label("status")?.StartsWith("Godot Check: exited with code 0.", StringComparison.Ordinal) == true);
            var check = runs.RequireSingle(GodotLaunchMode.Check); DemandProcess(check, GodotLaunchMode.Check);
            Require(check.ExitCode == 0 && !check.Stopped && check.Arguments.Contains("--headless", StringComparer.Ordinal)
                && check.Arguments.Contains("--import", StringComparer.Ordinal), "The actual saved project did not finish its engine Check.");
            checkOutput = Output();
            Require(GodotDiagnostics.Parse(checkOutput).ErrorCount == 0
                && Label("diagnostic-summary")?.Contains("incomplete", StringComparison.OrdinalIgnoreCase) != true,
                "Godot Check reported errors or incomplete output capture.");
            await File.WriteAllTextAsync(Path.Combine(evidence, "check.log"), checkOutput, token);
            VerifyAuthoredFiles(); checkedSource = true;
            await context.Input.CaptureAsync(window, "agent-edit-checked", token);

            await OpenFile("level.tscn");
            Require(Source()?.Sha256 == context.OriginalFileHashes["level.tscn"] && !page.HasDirtySource,
                "The actual selected runtime scene differs from the original fixture.");
            await Click("run-engine", () => runner.IsRunning, idle: false);
            await WaitUntil(() => page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>()
                .Any(host => host.HasAttachedGame && host.HasRunLease && host.IsReady), "The original owned game did not attach.");
            var host = page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
            host.BringIntoView(); await SettleAsync(window, token);
            var frameWait = Stopwatch.StartNew();
            for (var attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                Require(host.HasAttachedGame && host.HasRunLease && host.EmbeddedWindow is not null,
                    "The exact runtime retired before its actual framebuffer capture.");
                var target = host.EmbeddedWindow!;
                var top = window.TryGetPlatformHandle();
                Require(top is { HandleDescriptor: "XID" } && top.Handle != IntPtr.Zero, "The native fixture has no owned X11 window.");
                var directory = Directory.CreateDirectory(Path.Combine(evidence, "runtime-attempt-" + attempt.ToString(CultureInfo.InvariantCulture))).FullName;
                try
                {
                    runtime = await GamesEmbeddedWindowEvidence.CaptureAsync(target, top!.Handle, context.Executable, directory, token);
                    Require(host.HasRunLease && host.HasAttachedGame && host.EmbeddedWindow?.Handle == target.Handle,
                        "The owned runtime changed during framebuffer capture.");
                    break;
                }
                catch (InvalidOperationException error) when (frameWait.Elapsed < TimeSpan.FromSeconds(6)
                    && error.Message.Contains("framebuffer did not contain", StringComparison.Ordinal))
                { await Task.Delay(100, token); }
            }
            await WaitUntil(() => Output().Split('\n').Any(line => line.TrimEnd('\r') == context.ExpectedOutput),
                "The real saved runtime did not print the agent-authored literal.");
            var activeRuntime = runtime ?? throw new InvalidOperationException("The actual runtime framebuffer was not captured.");
            var run = runs.RequireSingle(GodotLaunchMode.Run); DemandProcess(run, GodotLaunchMode.Run);
            Require(run.ProcessId == activeRuntime.ProcessId && run.Arguments.Contains("res://level.tscn", StringComparer.Ordinal)
                && run.Arguments.Contains("--wid", StringComparer.Ordinal), "The framebuffer and selected-scene runtime are not the same owned process.");
            played = true; VerifyAuthoredFiles();
            await Click("stop", () => !runner.IsRunning && !host.HasRunLease);
            await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(activeRuntime, token);
            run = runs.RequireSingle(GodotLaunchMode.Run);
            Require(run.Stopped && run.ExitCode is not null, "The actual engine Stop did not settle its retained process.");
            Require(Label("status")?.Contains("stopped on request.", StringComparison.Ordinal) == true
                && Label("status")?.Contains("exit code", StringComparison.Ordinal) == false,
                "Intentional Stop should not present the expected Linux kill status as an engine failure.");
            runtimeOutput = Output();
            Require(runtimeOutput.Contains("Games stopped the owned process (exit code 137).", StringComparison.Ordinal),
                "Run output must retain the raw stop exit code for troubleshooting.");
            Require(runtimeOutput.Split('\n').Any(line => line.TrimEnd('\r') == context.ExpectedOutput)
                && GodotDiagnostics.Parse(runtimeOutput).ErrorCount == 0
                && Label("diagnostic-summary")?.Contains("incomplete", StringComparison.OrdinalIgnoreCase) != true,
                "The final runtime output lost the exact changed literal, reported an error or was incomplete.");
            await File.WriteAllTextAsync(Path.Combine(evidence, "runtime.log"), runtimeOutput, token);
            stopped = true; VerifyAuthoredFiles();
            await OpenFile("main.gd");
            Require(Source()?.Sha256 == expectedHash && Source()?.Text == context.ExpectedSource && !page.HasDirtySource,
                "The reviewed edit did not survive native scene/script navigation.");
            await context.Input.CaptureAsync(window, "agent-edit-runtime-stopped", token);
            (page, window) = await context.ReopenAsync(token);
            await SettleAsync(window, token); await context.Input.VerifyWindowAsync(window, token);
            await OpenFile("main.gd");
            Require(Source()?.Sha256 == expectedHash && Source()?.Text == context.ExpectedSource && !page.HasDirtySource,
                "Recreating the actual Games session did not reopen the saved agent-authored source.");
            reopened = true;
            await context.Input.CaptureAsync(window, "agent-edit-reopened", token);
            return new(true, reloaded, checkedSource, played, stopped, reopened, expectedHash,
                HashText(checkOutput), HashText(runtimeOutput), activeRuntime, VerifyAuthoredFiles());
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            try { await File.WriteAllTextAsync(Path.Combine(evidence, "edit-runtime-validation.json"), JsonSerializer.Serialize(new
            {
                ExactExpectedSourceSha256 = expectedHash, NativeReload = reloaded, NativeCheck = checkedSource,
                NativePlay = played, NativeStop = stopped, NativePageReopen = reopened, Runtime = runtime,
                CheckOutputSha256 = checkOutput is null ? null : HashText(checkOutput),
                RuntimeOutputSha256 = runtimeOutput is null ? null : HashText(runtimeOutput), Failure = failure?.ToString(),
                FullApplicationRestart = false, Steps = steps,
                Scope = "Read-only disk evidence and actual native Games controls after the original reviewed task. No source is written by this validation helper."
            }, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None); }
            catch (Exception error) when (failure is not null)
            { throw new AggregateException("The reviewed-edit runtime validation and its failure evidence both failed.", failure, error); }
        }
    }

    internal static Dictionary<string, string> ProjectFileHashes(string root)
    {
        Require(Path.IsPathFullyQualified(root), "Use the exact absolute disposable project root.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var directories = new Stack<string>(); directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            Require((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0, "A fixture directory became a filesystem link.");
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                Require((attributes & FileAttributes.ReparsePoint) == 0, "A fixture entry became a filesystem link.");
                if ((attributes & FileAttributes.Directory) != 0) directories.Push(entry);
                else result.Add(Path.GetRelativePath(root, entry).Replace('\\', '/'), HashFile(entry));
            }
        }
        return result;
    }
}
