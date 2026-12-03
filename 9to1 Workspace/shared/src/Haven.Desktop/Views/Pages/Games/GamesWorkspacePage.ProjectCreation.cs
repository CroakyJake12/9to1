using Avalonia.Platform.Storage;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private const string NewProjectScene = "scenes/main.tscn";
    private const string NewProjectSceneText = "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"
        + GodotLevelStyle.LevelProperty + " = true\n" + GodotLevelStyle.LightingProperty + " = \"in_world\"\n";

    /// <summary>Games owns the creation of a plain local Godot project. The owner picks
    /// an existing empty folder and Games writes only project.godot and scenes/main.tscn
    /// through the same non-overwriting source writer used by new scenes and scripts.
    /// Nothing is adopted until the written files open as an admitted project.</summary>
    private async Task CreateProjectFromPickerAsync(CancellationToken token)
    {
        DemandSaved();
        var picker = Picker();
        if (!picker.CanPickFolder) throw new NotSupportedException("The native folder picker is unavailable.");
        var folders = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions
        { Title = "Choose an empty folder for the new game project", AllowMultiple = false });
        try
        {
            if (folders.Count == 0) return;
            if (folders.Count != 1) throw new InvalidOperationException("Choose one empty folder for the new project.");
            var root = folders[0].TryGetLocalPath()
                ?? throw new NotSupportedException("Games project creation needs a local folder selected by the native picker.");
            await CreateProjectAsync(root, null, token);
        }
        finally { foreach (var folder in folders) folder.Dispose(); }
    }

    /// <summary>The native Open picker distinguishes a native 9to1 game project
    /// from a compatible engine project. A returned 9to1 manifest or project.godot
    /// resolves to the same canonical root; only the returned local file is admitted.</summary>
    internal async Task OpenProjectFromPickerAsync(
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> pick, CancellationToken token)
    {
        var projects = await pick(new FilePickerOpenOptions
        {
            Title = "Open existing game project",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Native game project") { Patterns = ["project.9to1game"] },
                new FilePickerFileType("Compatible engine project") { Patterns = ["project.godot"] }
            ]
        });
        try
        {
            if (projects.Count == 1)
            {
                await OpenProjectAsync(projects[0].TryGetLocalPath()
                    ?? throw new InvalidDataException("Choose a local game project."), token);
            }
        }
        finally { foreach (var file in projects) file.Dispose(); }
    }

    internal async Task<GodotProjectSnapshot> CreateProjectAsync(string path, string? name, CancellationToken token)
    {
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Choose an existing local folder for the new project.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(root))
            throw new InvalidDataException("Choose an existing empty folder. Games writes the project inside the folder you selected.");
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidDataException(File.Exists(Path.Combine(root, "project.godot"))
                ? "That folder already contains a project.godot. Use Open existing project to read it."
                : "Choose an empty folder. Games creates project.godot, project.9to1game and " + NewProjectScene + " without overwriting anything.");
        var operations = FileOperations();
        var bootstrap = _workspace as IGodotProjectBootstrap
            ?? throw new InvalidOperationException("This project provider cannot create a new project.");
        var projectName = SafeProjectName(name ?? Path.GetFileName(root));
        token.ThrowIfCancellationRequested();
        // The writer publishes only project.godot into the empty folder. The scene is
        // added afterwards through the ordinary additions, which now see a real project.
        await bootstrap.CreateProjectAsync(root, projectName, NewProjectScene, token);
        var runtimeNote = "";
        try
        {
            token.ThrowIfCancellationRequested();
            await EnsureLevelRuntimeAsync(root, token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The project itself is already durable. Keep it usable and report the
            // missing runtime honestly; applying a level lighting style retries.
            runtimeNote = " The level runtime could not be installed: " + error.Message;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            await operations.CreateDirectoryAsync(root, "scenes", token);
            token.ThrowIfCancellationRequested();
            await operations.CreateSourceAsync(root, NewProjectScene, NewProjectSceneText, token);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Created " + Path.Combine(root, "project.godot") +
                " and project.9to1game but could not finish " + NewProjectScene + ". The folder is now a project you can open; add the scene there. " +
                error.Message, error);
        }
        await OpenProjectAsync(root, token);
        token.ThrowIfCancellationRequested();
        Label("status", "Created a game project with project.godot, project.9to1game and " + NewProjectScene +
            ". Start from Contents to add or import content." + runtimeNote);
        return Project();
    }

    private static string SafeProjectName(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            if (character is '"' or '\\' or '\n' or '\r' or '\t' || char.IsControl(character)) continue;
            builder.Append(character);
            if (builder.Length == 80) break;
        }
        return builder.Length == 0 ? "Game" : builder.ToString();
    }
}
