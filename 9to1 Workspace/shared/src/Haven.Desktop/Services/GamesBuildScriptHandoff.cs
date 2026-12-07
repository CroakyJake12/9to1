using Haven.Core;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>Maps an already-open Games root to the exact saved Build document.
/// No filesystem read, registration, or permission is acquired here.</summary>
internal static class GamesBuildScriptHandoff
{
    internal static AppContentAddress? Resolve(IReadOnlyList<DeveloperWorkspace> workspaces,
        string gameRoot, string script, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(gameRoot)
            || !string.Equals(Path.GetExtension(script), ".cs", StringComparison.OrdinalIgnoreCase))
            return null;
        // A Windows user can open the same absolute project with different path casing.
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var expectedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        var choices = DeveloperSavedProjectChoices.Build(workspaces, token);
        if (!choices.Succeeded || choices.Value is null) return null;
        var roots = workspaces.SelectMany(workspace => workspace.Roots.Select(root =>
            (Key: (workspace.WorkspaceId, root.RootId), Root: root)))
            .ToDictionary(item => item.Key, item => item.Root);
        var matches = choices.Value.Where(choice =>
        {
            var root = roots[(choice.Reference.WorkspaceId, choice.Reference.RootId)];
            return string.Equals(root.EnvironmentId, "local", StringComparison.Ordinal)
                && Path.IsPathFullyQualified(root.Location)
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Location)), expectedRoot, comparison);
        }).Take(2).ToArray();
        if (matches.Length != 1) return null;
        try { return BuildBrowseAppContentAddress.ForManualDocument(matches[0].Reference, script); }
        catch (FormatException) { return null; }
    }
}
