using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using static Haven.Desktop.Tests.GamesNativeProjectTaskInput;

namespace Haven.Desktop.Tests;

/// <summary>Explicit local authoring probe. Does not start an engine, a model or a desktop profile by default.</summary>
public static class GamesNativeWorkflowProbe
{
    public static async Task RunAsync(string captureDirectory, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Path.IsPathFullyQualified(captureDirectory))
            throw new ArgumentException("The native Games evidence directory must be absolute.", nameof(captureDirectory));
        VerifyPrivateDisplay();
        var scenario = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_SCENARIO");
        if (scenario is "project-agent-preflight" or "project-agent" or "project-agent-edit")
        {
            await GamesNativeProjectTaskProbe.RunAsync(captureDirectory, scenario != "project-agent-preflight",
                cancellationToken, reviewedEdit: scenario == "project-agent-edit");
            return;
        }
        if (scenario is not (null or "" or "authoring"))
            throw new InvalidOperationException("Unknown Games scenario. Choose authoring or an explicit project-agent scenario.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var root = Directory.CreateDirectory(Path.Combine(captureDirectory, "games-authoring-" + Guid.NewGuid().ToString("N"))).FullName;
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var paths = new ProbePaths(root);
        const string original = "public class Logic { }";
        const string changed = "public class Logic { public int Count = 2; }";
        var game = await GamesWorkspaceTests.CreateSavedGame(paths, original, token);
        var actions = new List<object>();
        var captures = new List<object>();
        var input = new GamesNativeProjectTaskInput(root, actions, captures);
        foreach (var reopening in new[] { false, true })
        {
            using var page = new GamesWorkspacePage(paths, "test", _ => Task.CompletedTask, token,
                codeDocument: game.Code, engineCatalog: new DefaultGameEngineCatalog());
            var window = new Window { Title = "9to1 Games — local authoring", Width = 1180, Height = 900, Content = page };
            try
            {
                await page.InitializeAsync(token);
                window.Show();
                await SettleAsync(window, token);
                await input.VerifyWindowAsync(window, token);
                var editor = Find<TextBox>(page, "source");
                Require(editor.IsEffectivelyVisible && editor.Text == (reopening ? changed : original) && !page.HasDirtySource,
                    "The editor did not show the expected saved source.");
                if (!reopening)
                {
                    await input.TypeAsync(window, editor, changed, token);
                    Require(page.HasDirtySource && HashFile(game.Path) == HashText(original), "Typing must remain a local draft.");
                    await input.ClickAsync(window, Find<Button>(page, "source-save"), token);
                    await WaitAsync(() => !page.HasActiveWork && !page.HasDirtySource, "The save did not settle.", token);
                }
                Require(HashFile(game.Path) == HashText(changed), "The saved source differs from the requested edit.");
                await input.CaptureAsync(window, reopening ? "authoring-reopened" : "authoring-saved", token);
                Require(page.PrepareToClose(), "Games refused to retire the saved page.");
            }
            finally { window.Close(); }
        }
        var receipt = new { Schema = 2, Scenario = "authoring", ProjectId = game.Id, SavedSha256 = HashFile(game.Path),
            Reopened = true, RuntimeVerified = false, Actions = actions, Captures = captures };
        await File.WriteAllTextAsync(Path.Combine(root, "games-authoring.json"), JsonSerializer.Serialize(receipt), token);
    }

    public static void VerifyPrivateDisplay()
    {
        if (!OperatingSystem.IsLinux()) return;
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var expected = Environment.GetEnvironmentVariable("HAVEN_GAMES_PROBE_DISPLAY");
        if (string.IsNullOrWhiteSpace(display) || string.IsNullOrWhiteSpace(expected) || !string.Equals(display, expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Set DISPLAY and HAVEN_GAMES_PROBE_DISPLAY to the same private test X server.");
        var suffix = display[(display.LastIndexOf(':') + 1)..].Split('.')[0];
        if (!int.TryParse(suffix, out var number) || number == 0)
            throw new InvalidOperationException("The Games probe refuses the owner's default X display. Use a private test X server.");
    }

    private static T Find<T>(GamesWorkspacePage page, string key) where T : Control =>
        page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + key);

    private sealed class ProbePaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
