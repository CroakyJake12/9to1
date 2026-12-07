namespace Haven.Application.Games;

/// <summary>The C# project file Games can build for a project's gameplay, and every
/// C# project file it had to choose between. A saved engine preference, the project
/// name or the engine's brand is not evidence either way.</summary>
public sealed record GamesCsharpProjectSelection(string? RelativePath, IReadOnlyList<string> Candidates)
{
    /// <summary>More than one C# project file could be this project's build. Never
    /// guess one: the owner has to choose the project file to build.</summary>
    public bool Ambiguous => RelativePath is null && Candidates.Count > 0;
}

/// <summary>
/// C# gameplay needs the engine's managed runtime and a built assembly. Games
/// decides that from the project's own files: a .cs gameplay source or a C# project
/// file. A project without either keeps its existing engine and is never built here.
/// Existing GDScript projects are not C# projects and stay untouched.
/// </summary>
public static class GamesCsharpGameplay
{
    public const string ScriptExtension = ".cs";
    public const string ProjectExtension = ".csproj";

    public static bool IsGameplayProject(GodotProjectSnapshot project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Files.Any(file => IsScript(file.RelativePath) || IsProjectFile(file.RelativePath));
    }

    public static bool IsScript(string relativePath) =>
        Path.GetExtension(relativePath).Equals(ScriptExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsProjectFile(string relativePath) =>
        Path.GetExtension(relativePath).Equals(ProjectExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The C# project file a first Play builds. A C# project file in the project
    /// root wins over nested ones; otherwise the only C# project file in the project
    /// is used. Several root files, or several nested files with none in the root,
    /// are an honest choice rather than a guessed build of the wrong project.
    /// </summary>
    public static GamesCsharpProjectSelection LocateProject(GodotProjectSnapshot project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var candidates = project.Files.Select(file => file.RelativePath)
            .Where(IsProjectFile)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var root = candidates.Where(path => path.IndexOf('/') < 0).ToArray();
        if (root.Length == 1) return new(root[0], candidates);
        if (root.Length == 0 && candidates.Length == 1) return new(candidates[0], candidates);
        return new(null, candidates);
    }
}
