namespace HavenOS.Files;

public sealed partial class FilesWorkspaceDirectoryResolver
{
    /// <summary>Current conflicting-binding check only. This reads the maintained Files
    /// binding store under its normal lease; a later write must independently check again.</summary>
    public async Task DemandOriginalRootRegistrationCandidateAsync(Guid originalProfile, DurableDriveProvider provider,
        string actualRoot, Guid projectId, Guid projectFolderId, Action<Action> originalScope, Action<Task> retain,
        CancellationToken token)
    {
        var eligible = false;
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            eligible = originalProfile != Guid.Empty && projectId != Guid.Empty && projectFolderId != Guid.Empty &&
                Path.IsPathFullyQualified(actualRoot) && ReferenceEquals(_profileProviders?.Invoke(originalProfile), provider);
        }, originalScope);
        if (!eligible) throw new UnauthorizedAccessException("The configured original directory registration authority is unavailable.");

        var state = await FilesOriginalDeveloperTaskSource.ObserveAsync(
            () => _store.ReadAsync(token), originalScope, retain).ConfigureAwait(false);
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            var app = "dev.project." + projectId.ToString("N");
            if (!ReferenceEquals(_profileProviders?.Invoke(originalProfile), provider))
                throw new UnauthorizedAccessException("The configured Files registration provider changed.");
            if (ConflictsWithStagedRoot(state, new HostedItemId(projectFolderId), app, actualRoot) ||
                state.Bindings.Any(binding => binding.OwningAppId == app || binding.FolderId.Value == projectFolderId ||
                StringComparer.Ordinal.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(binding.DirectoryPath)), actualRoot)))
                throw new UnauthorizedAccessException("The existing project root, folder or project is already registered.");
        }, originalScope);
    }
}
