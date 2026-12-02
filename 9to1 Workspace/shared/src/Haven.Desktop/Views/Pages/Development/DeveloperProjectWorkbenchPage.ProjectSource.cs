using Haven.Desktop.Services;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record ProjectSourceObservation(DeveloperResolvedProject Project,
        DeveloperProjectViewSourceObservation Source, IReadOnlyList<DeveloperProjectTreeEntry> Entries);
    private ProjectSourceObservation? _projectSource;

    // The shared source observation is retained with the exact tree that was published.
    // Its content fingerprint describes that saved capture, not a continuing permission
    // or a claim that external source and unsaved editor drafts cannot have changed.
    private DeveloperProjectViewSourceObservation? CurrentProjectSourceObservation() =>
        _projectSource is { } observed && ReferenceEquals(observed.Entries, _projectEntries) &&
        observed.Project.Reference == _project.Reference && observed.Project.Root == _project.Root &&
        observed.Project.Repository == _project.Repository ? observed.Source : null;

    internal DeveloperProjectViewSourceObservation? OriginalProjectViewSourceObservation
    {
        get { lock (_gate) return _active && !_work.IsRetiring ? CurrentProjectSourceObservation() : null; }
    }

    private bool TryGetProjectSourceValue(string path, out object? value)
    {
        var source = CurrentProjectSourceObservation();
        value = path switch
        {
            "ProjectSourceRevision" => source?.ContentRevisionSha256 ?? "",
            "ProjectSourceSummary" => source is null
                ? "Refresh project files to capture the saved source revision. Unsaved editor drafts are separate."
                : $"Last captured saved source: {source.Files.Length} files, {source.FolderPaths.Length} folders.\n" +
                  $"SHA-256: {source.ContentRevisionSha256}\n" +
                  "Refresh project files to check for external changes. Unsaved editor drafts are separate.",
            _ => null
        };
        return path is "ProjectSourceRevision" or "ProjectSourceSummary";
    }

    private void PublishProjectSource(DeveloperResolvedProject project, DeveloperProjectViewRead read)
    {
        if (read.Source.Project != project.Reference)
            throw new InvalidOperationException("The captured source belongs to another project revision. Refresh project files.");
        _project = project;
        PublishProjectTree(read.Entries);
        _projectSource = new(project, read.Source, read.Entries);
    }
}
