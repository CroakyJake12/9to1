using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class BuildBrowseAppContentFactory
{
    // An ordinary second Open Project must not re-register the same physical
    // project or hash every sibling. The path locates plausible saved metadata;
    // only the original configured native Files owner can confirm the identity.
    private async Task<DeveloperProjectReference?> FindOriginalRegisteredManualProjectAsync(
        IDeveloperWorkspaceStore workspaces, DeveloperTaskWorkspaceService development,
        Guid storeId, string selectedRoot, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(selectedRoot))
            throw new ArgumentException("Select an existing project folder.", nameof(selectedRoot));
        var expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedRoot));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var listed = await workspaces.ListAsync(token).ConfigureAwait(false);
        if (!listed.Succeeded || listed.Value is not { } saved)
            throw new IOException("Build could not check whether this project is already open.");
        var matchingRoots = saved.SelectMany(workspace => workspace.Roots
            .Where(root => Path.IsPathFullyQualified(root.Location) &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Location)), expected, comparison))
            .Select(root => (workspace.WorkspaceId, root.RootId))).ToHashSet();
        if (matchingRoots.Count == 0) return null;

        var choices = DeveloperSavedProjectChoices.Build(saved, token);
        if (!choices.Succeeded || choices.Value is null)
            throw new InvalidOperationException("The saved project cannot be resolved. Its files were not changed.");
        var matches = choices.Value.Where(choice => matchingRoots.Contains((choice.Reference.WorkspaceId, choice.Reference.RootId)))
            .Select(choice => choice.Reference).Take(2).ToArray();
        if (matches.Length != 1 || matchingRoots.Count != 1)
            throw new InvalidOperationException("There is more than one possible saved project, or its root is unavailable. Open it from the project list.");
        var observed = await development.ResolveAsync(matches[0], token).ConfigureAwait(false);
        if (!observed.Succeeded || observed.Value is not { } project || project.Reference != matches[0] ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root.Location)), expected, comparison))
            throw new InvalidOperationException("The saved project changed. Open it again from the project list.");
        var selections = _services.GetRequiredService<FilesDeveloperOriginalSourceSelection>();
        var selection = await selections.SelectOriginalRegisteredProjectAsync(storeId, project, token).ConfigureAwait(false);
        var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
        if (!selections.IsIssuedOriginalRegisteredDescriptor(selection, descriptor))
            throw new UnauthorizedAccessException("Build could not verify the original Files project. It was not registered again.");
        await selections.RevalidateOriginalAsync(selection, descriptor.OriginalActor, token).ConfigureAwait(false);
        return project.Reference; // No content lease; the actual workbench opens its own Home READ.
    }
}
