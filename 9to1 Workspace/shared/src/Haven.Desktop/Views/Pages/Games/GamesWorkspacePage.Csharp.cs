using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly GamesCsharpBuildRunner _builds = new();

    /// <summary>
    /// C# gameplay does not load from its .cs file: the engine loads the class from
    /// the project's built assembly. A first Play therefore builds that project,
    /// because a project the owner has just opened has never been built through
    /// Games. Only a project with C# gameplay is built; an ordinary project keeps
    /// its existing run. Compiler output is the run output, so a failure is a
    /// readable diagnostic and the engine is never started against a stale or
    /// missing assembly.
    /// </summary>
    private async Task PrepareCsharpGameplayAsync(CancellationToken token)
    {
        var project = Project();
        if (!GamesCsharpGameplay.IsGameplayProject(project)) return;
        // Report a missing compatible engine before spending time on a build that
        // this machine could not then run.
        var engine = Executable();
        var selection = GamesCsharpGameplay.LocateProject(project);
        if (selection.RelativePath is null)
        {
            var reason = selection.Candidates.Count == 0
                ? "This project has C# gameplay but no C# project file (.csproj) to build. " +
                    (project.Truncated ? "The project file list is capped; refresh Contents, then Play again." : "")
                : "This project has more than one C# project file, so Games cannot choose which one to build: " +
                    string.Join(", ", selection.Candidates.Take(4)) +
                    (selection.Candidates.Count > 4 ? " and more" : "") +
                    ". Keep the C# project you play in the project root, then Play again.";
            throw new InvalidDataException(reason.Trim());
        }
        var dotnet = GamesCsharpBuildRunner.FindDotNet()
            ?? throw new InvalidOperationException(GamesCsharpBuildRunner.DotnetUnavailable);
        Label("status", "Building " + selection.RelativePath + " before Play. C# gameplay runs from this build, not from the .cs files.");
        BeginRunOutput();
        var generation = _runGeneration;
        using var progress = new CoalescedRunProgress(value =>
        { if (!_disposed && _receivingRunOutput && generation == _runGeneration) Input("output").Text = value; });
        var result = await _builds.BuildAsync(dotnet, project.Root, selection.RelativePath, engine, progress, token);
        PresentCsharpBuild(selection.RelativePath, result);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(
                "C# gameplay could not be built, so the saved scene was not started. Fix the reported errors, then Play again.");
    }

    /// <summary>
    /// Adds the C# project file and project.godot assembly name that the C# script
    /// an authoring route just wrote needs. The engine loads gameplay from a built
    /// assembly, never from the .cs file, so without both the script could never
    /// run. Only a project that has neither is touched: an existing C# project file
    /// is reused and a declared assembly name wins. Execution stays behind Play,
    /// which builds that project. Returns a sentence for the caller's status, or an
    /// empty string when nothing was needed or nothing could be added.
    /// </summary>
    private async Task<string> ScaffoldCsharpProjectAsync(string writtenScript, CancellationToken token)
    {
        var project = Project();
        var decision = GamesCsharpProjectScaffold.Decide(project, writtenScript);
        if (decision == GamesCsharpScaffoldDecision.NotNeeded) return "";
        if (decision == GamesCsharpScaffoldDecision.ProjectListTruncated)
            return " The project file list is capped, so no C# project file was added: refresh Contents, then create or Play again.";
        try
        {
            // Engine discovery may probe a few installed executables, so it runs
            // off the UI thread; the page stays responsive while a script is
            // created. The saved engine preference is read here, on the UI thread.
            var preferred = _preferences.Executable;
            var (sdk, dotnet, framework) = await Task.Run(() =>
            {
                var engine = GodotProcessRunner.FindCompatibleExecutable(preferred,
                    requiresCsharpGameplay: true);
                var sdk = GamesCsharpBuildRunner.FindCsharpSdkVersion(engine);
                var dotnet = GamesCsharpBuildRunner.FindDotNet();
                return (sdk, dotnet, GamesCsharpBuildRunner.FindTargetFramework(dotnet));
            }, token);
            if (sdk is null)
                return " No .NET-enabled game engine is installed, so no C# project file was added: " +
                    "install the .NET build of the game engine, then create or Play again.";
            if (dotnet is null || framework is null)
                return " No usable .NET SDK was found, so no C# project file was added: " +
                    "install the .NET SDK, then create or Play again.";
            var scaffolder = _workspace as IGodotCsharpProjectScaffolder
                ?? throw new InvalidOperationException(
                    "This project provider does not support adding a C# project file.");
            var scaffold = await scaffolder.EnsureCsharpProjectAsync(project.Root, sdk, framework,
                project.Name, token);
            return scaffold.ProjectFileCreated
                ? " Added " + scaffold.ProjectFile + " and the C# assembly name " + scaffold.AssemblyName +
                    " so the engine can load this script."
                : " Reused " + scaffold.ProjectFile +
                    (scaffold.ProjectUpdated ? " and added its C# assembly name" : "") +
                    " so the engine can load this script.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return " Its C# project file was not added: " + error.Message;
        }
    }

    /// <summary>Presents the compiler's own output through the same run output and
    /// diagnostics as an engine run, so a build failure is located rather than an
    /// unexplained blank game.</summary>
    private void PresentCsharpBuild(string projectFile, GodotCsharpBuildResult result)
    {
        _receivingRunOutput = false;
        Input("output").Text = result.Output;
        var report = GodotDiagnostics.Parse(result.Output, Project().Root);
        var diagnostics = report.Diagnostics.Select(x => new DiagnosticChoice(x)).ToArray();
        Select("diagnostics").ItemsSource = diagnostics;
        Select("diagnostics").SelectedIndex = diagnostics.Length > 0 ? 0 : -1;
        var summary = diagnostics.Length == 0
            ? "No diagnostic entries recognised. Review the compiler output and test the game."
            : $"{report.ErrorCount} errors · {report.WarningCount} warnings. Select a located diagnostic to open its source.";
        if (report.Truncated) summary += " Diagnostic list capped; counts are incomplete.";
        if (result.OutputTruncated) summary += " Build output capture is incomplete; some diagnostics may be absent.";
        Label("diagnostic-summary", summary);
        Label("status", result.ExitCode == 0
            ? "Built " + projectFile + ". Starting the saved scene in the engine…"
            : "The C# gameplay build failed with exit code " + result.ExitCode + ". The saved scene was not started.");
    }
}
