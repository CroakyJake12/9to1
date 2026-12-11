using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

/// <summary>
/// Opt-in extension of the real native graph workflow. All attachment, save,
/// navigation, Play and Stop actions use that workflow's measured X11 input.
/// This helper reads project files but writes only evidence outside the project.
/// </summary>
internal static class GamesNativeGameplayAttachmentProbe
{
    internal static async Task<GamesNativeGameplayGraphProbe.ExportExtensionReceipt> RunAsync(
        GamesNativeGameplayGraphProbe.ExportExtensionContext context)
    {
        Dispatcher.UIThread.VerifyAccess(); GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        var page = context.Page; var window = context.Window; var token = context.Token;
        var started = DateTimeOffset.UtcNow;
        var evidence = Directory.CreateDirectory(Path.Combine(context.EvidenceDirectory, "graph-attachment")).FullName;
        var receiptFile = Path.Combine(evidence, "attachment-runtime-receipt.json");
        var steps = new List<object>(); var frames = new List<object>();
        GamesEmbeddedWindowEvidence.Receipt? authoring = null, playing = null;
        GamesEmbeddedWindowEvidence.ReplacementRetirementReceipt? authoringRetirement = null;
        Exception? failure = null;
        string? preparedDraftSha = null, savedSceneSha = null, runtimeOutputSha = null;
        string? authoringOutputSha = null; int? authoringOutputCharacters = null;
        string[]? runtimeArguments = null;
        var prepared = false; var saved = false; var executed = false; var stopped = false; var returned = false;
        var authoringMarkerAbsent = false;

        string FilePath(string relative) => Path.Combine(context.ProjectRoot, relative);
        GodotSourceSnapshot? Source() => typeof(GamesWorkspacePage)
            .GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(page) as GodotSourceSnapshot;
        bool Visible(string key) => page.AuthoredControls().OfType<Control>()
            .Any(control => control.Name == "games-" + key && control.IsEffectivelyVisible);
        string Output() => (context.Control("output") as TextBox)?.Text ?? "";
        string? SelectedType() => ToolTip.GetTip(context.Control("entity-role")) as string;
        GodotEmbeddedGameHost Host() => page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>().Single();
        object State(string phase) => new
        {
            Phase = phase, Utc = DateTimeOffset.UtcNow, Source = Source()?.RelativePath, SourceSha256 = Source()?.Sha256,
            Selected = context.Label("entity-name"), SelectedType = SelectedType(),
            Mode = context.Label("viewport-mode"), Status = context.Label("status"),
            AttachmentStatus = context.Label("graph-attachment-status"),
            Dirty = page.HasDirtySource, Active = page.HasActiveWork, RuntimeRunning = context.Runner.IsRunning
        };
        void Record(object value) { steps.Add(value); context.Audit(value); }
        void PreserveOtherFiles()
        {
            foreach (var fixture in context.UnrelatedFixtureHashes)
                Require(Hash(FilePath(fixture.Key)) == fixture.Value, "Attachment changed an unrelated fixture: " + fixture.Key);
            Require(Hash(FilePath(context.GraphPath)) == context.GraphSha256 && File.ReadAllText(FilePath(context.GraphPath)) == context.GraphText,
                "Attachment or Play changed the saved graph.");
            Require(Hash(FilePath(context.ScriptPath)) == context.ScriptSha256 && File.ReadAllText(FilePath(context.ScriptPath)) == context.ScriptText,
                "Attachment or Play changed the reviewed generated script.");
            Require(!File.ReadAllText(FilePath("project.godot")).Contains("run/main_scene", StringComparison.Ordinal),
                "Attachment or Play assigned a main scene implicitly.");
        }
        void DemandSceneDraft()
        {
            // CUI can detach hidden Development content. Verify the retained actual
            // source control against its page owner instead of requiring it to be visible.
            var controls = typeof(GamesWorkspacePage).GetField("_controls", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(page) as IReadOnlyDictionary<string, Control>;
            Require(Source()?.RelativePath == context.ScenePath && TopLevel.GetTopLevel(page) == window
                && controls is not null && controls.TryGetValue("source", out var source) && ReferenceEquals(source, context.SourceEditor),
                "The retained source editor no longer belongs to the selected attachment scene.");
        }
        async Task<GamesEmbeddedWindowEvidence.Receipt> CaptureEngine(string name)
        {
            await WaitUntilAsync(() => page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>()
                .Any(host => host.HasAttachedGame && host.HasRunLease && host.IsReady),
                "The owned engine viewport did not attach. " + context.Label("status"), token);
            var host = Host(); host.BringIntoView(); await SettleAsync(window, token);
            var renderWait = Stopwatch.StartNew();
            for (var attempt = 1; ; attempt++)
            {
                await Task.Delay(100, token);
                Require(host.HasAttachedGame && host.HasRunLease && host.EmbeddedWindow is not null,
                    "The owned engine viewport retired before its framebuffer capture.");
                var target = host.EmbeddedWindow!;
                var topLevel = window.TryGetPlatformHandle();
                Require(topLevel is { HandleDescriptor: "XID" } && topLevel.Handle != IntPtr.Zero,
                    "The attachment probe has no owned X11 top-level window.");
                var directory = Directory.CreateDirectory(Path.Combine(evidence, name, "attempt-" + attempt.ToString(CultureInfo.InvariantCulture))).FullName;
                try
                {
                    GamesNativeWorkflowProbe.VerifyPrivateDisplay();
                    var frame = await GamesEmbeddedWindowEvidence.CaptureAsync(target, topLevel!.Handle,
                        context.Executable, directory, token);
                    Require(ReferenceEquals(host, Host()) && host.HasAttachedGame && host.HasRunLease
                        && host.EmbeddedWindow is { } current && current.Handle == target.Handle
                        && current.Width == target.Width && current.Height == target.Height,
                        "The owned host changed while its engine framebuffer was captured.");
                    frames.Add(new { Name = name, Frame = frame, State = State(name) });
                    return frame;
                }
                catch (InvalidOperationException error) when (renderWait.Elapsed < TimeSpan.FromSeconds(6)
                    && error.Message.Contains("framebuffer did not contain", StringComparison.Ordinal))
                {
                    // Retain first-draw frames. Exact parent/PID, dimensions and final
                    // blue/warm framebuffer assertions remain mandatory.
                    frames.Add(new { Name = name, Attempt = attempt, WaitingForFirstDraw = true, Directory = directory });
                }
            }
        }

        try
        {
            Require(Path.IsPathFullyQualified(context.Executable) && File.Exists(context.Executable), "An installed Godot executable is required.");
            Require(Source()?.RelativePath == context.GraphPath && context.SourceEditor.Text == context.GraphText
                && !page.HasDirtySource && !context.Runner.IsRunning, "The attachment callback did not begin at the clean acknowledged graph export.");
            Require(context.ScenePath == "level.tscn" && Hash(FilePath(context.ScenePath)) == context.OriginalSceneSha256,
                "The selected scene is not the original disposable fixture.");
            var originalScene = File.ReadAllText(FilePath(context.ScenePath));
            PreserveOtherFiles();

            await context.ChooseAsync("graph-attach-scene", context.ScenePath);
            await context.ClickButtonAsync("graph-attach-open-scene", () => Source()?.RelativePath == context.ScenePath
                && context.Label("scene-heading") == context.ScenePath && Visible("authoring-nodes"), true);
            DemandSceneDraft();
            Require(!page.HasDirtySource && context.SourceEditor.Text == originalScene
                && ((SelectingItemsControl)context.Control("scene-picker")).SelectedItem?.ToString() == context.ScenePath,
                "Open selected scene changed source or left another scene selected.");
            await context.ChooseAsync("authoring-nodes", "World · Entity (2D)");
            Require(context.Label("entity-name") == "World" && SelectedType() == "Entity (2D)",
                "Native hierarchy selection did not target the declared script-free entity root.");

            await context.ClickButtonAsync("graph-attach-prepare", () => page.HasDirtySource
                && context.Label("graph-attachment-status")?.Contains("Unsaved attachment draft", StringComparison.Ordinal) == true, true);
            DemandSceneDraft(); var draft = context.SourceEditor.Text ?? "";
            Require(Hash(FilePath(context.ScenePath)) == context.OriginalSceneSha256,
                "Preparing the attachment wrote the scene before explicit Save.");
            var doc = GodotSceneDocument.Parse(context.ProjectRoot, context.ScenePath, draft);
            var outline = GodotSceneOutline.Parse(draft, context.ScenePath);
            Require(doc.IsEditable && doc.Nodes.Count == 3 && !outline.Truncated && outline.Warnings.Count == 0,
                "Attachment produced an unsupported or structurally changed scene.");
            var targetNode = doc.GetNode("."); var script = targetNode.Property("script");
            Require(targetNode.Type == "Node2D" && targetNode.ScriptPath == context.ScriptPath
                && script is not null && targetNode.Properties.Count == 1 && outline.Resources.Count == 1,
                "Attachment did not create exactly one script assignment on the intended root.");
            var resource = outline.Resources.Single();
            Require(resource.Type == "Script" && resource.RelativePath == context.ScriptPath,
                "The added external resource does not refer to the reviewed generated script.");
            // Independent byte-preservation check for this LF fixture: remove only
            // the new resource declaration and the root's script property. Everything
            // else, including comments, blank lines and child properties, must be exact.
            var removedLines = new HashSet<int> { resource.SourceLine, script!.SourceLine };
            Require(removedLines.Count == 2 && string.Join('\n', draft.Split('\n')
                    .Where((_, index) => !removedLines.Contains(index + 1))) == originalScene,
                "Preparing attachment changed source outside the two intended inserted lines.");
            preparedDraftSha = HashText(draft); prepared = true; PreserveOtherFiles();
            Require(!context.Runner.IsRunning, "The project runtime started while attachment was only an authoring draft.");
            await File.WriteAllTextAsync(Path.Combine(evidence, "prepared-scene-draft.tscn"), draft, token);
            await context.CaptureWindowAsync("native-attachment-draft", context.Control("graph-attachment-status"));
            Record(new { Name = "Native hierarchy target and Prepare produce only two source insertions in an unsaved scene", Passed = true,
                OriginalSceneSha256 = context.OriginalSceneSha256, PreparedDraftSha256 = preparedDraftSha, DiskStillOriginal = true });

            await context.ClickButtonAsync("save-scene", () => !page.HasDirtySource, true);
            var snapshot = await context.Workspace.ReadAsync(context.ProjectRoot, context.ScenePath, token);
            DemandSceneDraft();
            Require(snapshot.Text == draft && Source()?.Sha256 == snapshot.Sha256 && context.SourceEditor.Text == draft,
                "Explicit Save scene did not persist exactly the reviewed attachment draft.");
            savedSceneSha = snapshot.Sha256; saved = true; PreserveOtherFiles();
            authoring = await CaptureEngine("saved-attached-authoring");
            var authoringRun = typeof(GamesWorkspacePage).GetField("_authoringRun", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(page) as Task<GodotRunResult>;
            Require(authoringRun is { IsCompleted: false } && !context.Runner.IsRunning,
                "The captured authoring renderer has no matching active owned run.");
            Require(Hash(FilePath(context.ScenePath)) == savedSceneSha, "Authoring changed the saved scene.");
            Record(new { Name = "Explicit native Save scene and real authoring framebuffer before the project runtime starts", Passed = true,
                SavedSceneSha256 = savedSceneSha, AuthoringProcess = authoring.ProcessId });

            await context.ClickButtonAsync("run-engine", () => context.Runner.IsRunning, false);
            playing = await CaptureEngine("selected-attached-scene-play");
            Require(playing.ProcessId != authoring.ProcessId, "Play reused the declarative renderer process instead of the saved project runtime.");
            authoringRetirement = await GamesEmbeddedWindowEvidence.VerifyReplacedAsync(authoring, playing, token);
            Record(new { Name = "The authoring process retired and the successor owns its current native window", Passed = true,
                Retirement = authoringRetirement });
            var retiredAuthoring = await authoringRun!.WaitAsync(TimeSpan.FromSeconds(5), token);
            Require(retiredAuthoring.ProcessId == authoring.ProcessId && !retiredAuthoring.OutputTruncated
                && !retiredAuthoring.Output.Contains(context.ExpectedOutput, StringComparison.Ordinal),
                "The exact authoring renderer executed the generated literal, or its output is incomplete.");
            authoringOutputSha = HashText(retiredAuthoring.Output); authoringOutputCharacters = retiredAuthoring.Output.Length;
            authoringMarkerAbsent = true;
            Record(new { Name = "The retired exact authoring process has complete captured output without the gameplay literal", Passed = true,
                ProcessId = retiredAuthoring.ProcessId, OutputSha256 = authoringOutputSha, OutputCharacters = authoringOutputCharacters });
            var commandLine = await File.ReadAllBytesAsync("/proc/" + playing.ProcessId.ToString(CultureInfo.InvariantCulture) + "/cmdline", token);
            Require(commandLine.Length <= 32768, "The owned runtime command line exceeds the evidence budget.");
            runtimeArguments = Encoding.UTF8.GetString(commandLine).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var pathIndex = Array.IndexOf(runtimeArguments, "--path");
            Require(runtimeArguments.Contains("res://" + context.ScenePath, StringComparer.Ordinal)
                && pathIndex >= 0 && pathIndex + 1 < runtimeArguments.Length && runtimeArguments[pathIndex + 1] == context.ProjectRoot
                && !runtimeArguments.Contains("--editor", StringComparer.Ordinal),
                "Play did not execute this selected saved scene in the disposable project.");
            await WaitUntilAsync(() => Output().Split('\n').Any(line => line.TrimEnd('\r') == context.ExpectedOutput),
                "The owned runtime did not print the exact generated literal.", token);
            Require(context.Runner.IsRunning && context.Label("scene-support")?.Contains("Running saved scene", StringComparison.Ordinal) == true
                && context.Label("scene-support")?.Contains("not executed", StringComparison.OrdinalIgnoreCase) != true,
                "The gameplay did not remain running, or Play presented stale authoring status.");
            Require(GodotDiagnostics.Parse(Output()).ErrorCount == 0, "The generated gameplay emitted runtime diagnostics.");
            Require(Hash(FilePath(context.ScenePath)) == savedSceneSha, "Play changed the authored scene.");
            PreserveOtherFiles(); executed = true;
            Record(new { Name = "Explicit selected-scene Play executes canonical output as a literal and renders inside the owned viewport", Passed = true,
                Scene = context.ScenePath, RuntimeProcess = playing.ProcessId, ExpectedLiteral = context.ExpectedOutput });

            var runningHost = Host();
            await context.ClickButtonAsync("stop", () => !context.Runner.IsRunning && !runningHost.HasRunLease, true);
            await GamesEmbeddedWindowEvidence.VerifyStoppedAsync(playing, token); stopped = true;
            var runtimeOutput = Output();
            Require(runtimeOutput.Split('\n').Any(line => line.TrimEnd('\r') == context.ExpectedOutput)
                && GodotDiagnostics.Parse(runtimeOutput).ErrorCount == 0,
                "The final runtime output lost the generated literal or contains an error.");
            runtimeOutputSha = HashText(runtimeOutput);
            await File.WriteAllTextAsync(Path.Combine(evidence, "selected-scene-runtime.log"), runtimeOutput, token);
            PreserveOtherFiles(); Require(Hash(FilePath(context.ScenePath)) == savedSceneSha, "Stop changed the saved scene.");
            Record(new { Name = "Explicit native Stop retires the exact owned process and game window", Passed = true,
                RuntimeOutputSha256 = runtimeOutputSha });

            // Resume the original probe through real controls. Its deliberate graph
            // conflict and page-recreation checks must still run on the original graph.
            await context.ClickButtonAsync("development", () => Visible("files"), true);
            await context.OpenFileAsync(context.GraphPath);
            Require(Source()?.RelativePath == context.GraphPath && Source()?.Sha256 == context.GraphSha256
                && context.SourceEditor.Text == context.GraphText && !page.HasDirtySource && Visible("graph-canvas"),
                "Native navigation did not restore the original clean graph before its conflict test.");
            PreserveOtherFiles(); Require(Hash(FilePath(context.ScenePath)) == savedSceneSha, "Returning to the graph changed the scene.");
            returned = true; Record(State("returned-to-original-graph"));
            return new(context.ScenePath, context.OriginalSceneSha256, savedSceneSha!, true, true, true, receiptFile);
        }
        catch (Exception error)
        {
            failure = error; Record(State("attachment-failed"));
            if (Source()?.RelativePath == context.ScenePath && context.SourceEditor.Text is { } draft)
                await File.WriteAllTextAsync(Path.Combine(evidence, "failed-scene-draft.tscn"), draft, CancellationToken.None);
            throw;
        }
        finally
        {
            // The enclosing shared probe owns cancellation/retirement and its exact
            // process cleanup on failure. This record contains no authority token.
            var receipt = new
            {
                Schema = 1, Scenario = "gameplay-attachment-extension", StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow,
                Passed = failure is null && prepared && saved && authoringMarkerAbsent && executed && stopped && returned,
                Failure = failure?.ToString(), Scene = context.ScenePath, OriginalSceneSha256 = context.OriginalSceneSha256,
                PreparedDraftSha256 = preparedDraftSha, SavedSceneSha256 = savedSceneSha,
                GraphPath = context.GraphPath, GraphSha256 = context.GraphSha256,
                ScriptPath = context.ScriptPath, ScriptSha256 = context.ScriptSha256,
                PreparedWithoutDiskWrite = prepared, ExplicitSaveVerified = saved, GameplayExecutionVerified = executed,
                RuntimeStopVerified = stopped, ReturnedToGraphVerified = returned,
                RuntimeArguments = runtimeArguments, RuntimeOutputSha256 = runtimeOutputSha,
                AuthoringMarkerAbsent = authoringMarkerAbsent, AuthoringOutputSha256 = authoringOutputSha,
                AuthoringOutputCharacters = authoringOutputCharacters,
                Authoring = authoring, Playing = playing, AuthoringRetirement = authoringRetirement, Steps = steps, Frames = frames,
                FullApplicationRestartVerified = false,
                Scope = "All attachment/save/navigation/Play/Stop actions use the shared measured native input helpers. Project reads and parsed-source assertions are read-only. Only evidence is written by this extension; production CUI owns scene mutation."
            };
            await File.WriteAllTextAsync(receiptFile, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(text))).ToLowerInvariant();
    private static async Task WaitUntilAsync(Func<bool> ready, string message, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed > TimeSpan.FromSeconds(20)) throw new InvalidOperationException(message);
            await Task.Delay(25, token);
        }
    }
    private static async Task SettleAsync(Window window, CancellationToken token)
    {
        window.UpdateLayout(); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(60, token); window.UpdateLayout();
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
