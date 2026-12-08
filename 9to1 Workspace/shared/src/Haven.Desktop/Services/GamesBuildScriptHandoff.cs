using Haven.Core;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>Maps an already-open Games root to the exact saved Build document.
/// No filesystem read, registration, or permission is acquired here.</summary>
internal static class GamesBuildScriptHandoff
{
    internal static AppContentAddress? Resolve(IReadOnlyList<DeveloperWorkspace> workspaces,
        string gameRoot, string script, CancellationToken token) => Inspect(workspaces, gameRoot, script, token).Address;

    internal readonly record struct Resolution(AppContentAddress? Address, bool CanRegister);
    internal enum DeclinedApproval { None, Read, Setup }
    internal readonly record struct OpenDecision(AppContentAddress? Address, DeclinedApproval Declined = DeclinedApproval.None,
        bool FilesNotInitialized = false);
    internal const string FilesSetupNotice = "To edit in Build, open Files from Home, then reopen this script from Games.";

    internal static string DeclineNotice(DeclinedApproval result) => result switch
    {
        DeclinedApproval.Read => "Build access declined.",
        DeclinedApproval.Setup => "Build registration declined. Reopen the script to edit it in Games.",
        _ => throw new ArgumentOutOfRangeException(nameof(result))
    };

    internal static bool IsCuiDocument(string path) =>
        string.Equals(Path.GetExtension(path), ".cui", StringComparison.OrdinalIgnoreCase);

    internal static bool SupportsSharedDocument(string path) => IsCuiDocument(path) ||
        string.Equals(Path.GetExtension(path), ".cs", StringComparison.OrdinalIgnoreCase);

    // Only the owning Games/Build composition gets this result, never a path-bearing URI.
    // A failed or ambiguous lookup must not trigger another canonical project registration.
    internal static Resolution Inspect(IReadOnlyList<DeveloperWorkspace> workspaces,
        string gameRoot, string script, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(gameRoot)
            || !SupportsSharedDocument(script))
            return default;
        try { _ = BuildBrowseAppContentAddress.ValidateDocumentPath(script); }
        catch (FormatException) { return default; }
        if (script.Split('/').Any(part => string.Equals(part, ".godot", StringComparison.OrdinalIgnoreCase)))
            return default;
        // A Windows user can open the same absolute project with different path casing.
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var expectedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        var choices = DeveloperSavedProjectChoices.Build(workspaces, token);
        if (!choices.Succeeded || choices.Value is null) return default;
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
        if (matches.Length > 1) return default;
        if (matches.Length == 0)
        {
            // An existing same-location but unsupported root (e.g. remote or
            // multi-root) is not the same as no registration at all.
            var known = roots.Values.Any(root => Path.IsPathFullyQualified(root.Location)
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Location)), expectedRoot, comparison));
            return new(null, !known);
        }
        try { return new(BuildBrowseAppContentAddress.ForManualDocument(matches[0].Reference, script), false); }
        catch (FormatException) { return default; }
    }
}
