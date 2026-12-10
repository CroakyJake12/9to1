using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>One complete saved-source observation and its existing explorer projection.
/// Both come from the same capture; neither grants permission or asserts present disk currency.</summary>
public sealed class DeveloperProjectViewRead
{
    internal DeveloperProjectViewRead(DeveloperProjectViewSourceObservation source)
    {
        Source = source;
        Entries = Array.AsReadOnly(source.FolderPaths.Select(path => new DeveloperProjectTreeEntry(path, true, null))
            .Concat(source.Files.Select(file => new DeveloperProjectTreeEntry(file.RelativePath, false, file.SizeBytes)))
            .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal).ToArray());
    }
    public DeveloperProjectViewSourceObservation Source { get; }
    public IReadOnlyList<DeveloperProjectTreeEntry> Entries { get; }
}

public sealed partial class DeveloperManualSourceReadOwner
{
    public Task<DeveloperProjectViewRead> CaptureProjectViewsAsync(DeveloperResolvedProject project, CancellationToken token)
        => CaptureProjectViewsAsync(project, Array.Empty<string>(), token);

    /// <summary>
    /// Captures this exact registered project's manifest and requested complete texts through
    /// the SAME original Files/Home/kernel owners. Empty text requests still capture the actual
    /// source hashes and explorer entries. This performs one acquisition, no source write, and
    /// returns only after physical/read revalidation and the exact Home READ close have settled.
    /// Caller paths and returned observations never become identity or permission grants.
    /// </summary>
    public async Task<DeveloperProjectViewRead> CaptureProjectViewsAsync(DeveloperResolvedProject project,
        IReadOnlyCollection<string> requestedTextPaths, CancellationToken token, Func<string, CancellationToken, Task>? presentReview = null) =>
        await CaptureProjectViewsCoreAsync(project, requestedTextPaths, token, presentReview).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The required project READ returned no source observation.");

    internal Task<DeveloperProjectViewRead?> TryCaptureRestoredExplorerAsync(DeveloperResolvedProject project,
        CancellationToken token, Func<string, CancellationToken, Task> presentReview)
    {
        ArgumentNullException.ThrowIfNull(presentReview);
        return CaptureProjectViewsCoreAsync(project, Array.Empty<string>(), token, presentReview, restoredExplorer: true);
    }

    private async Task<DeveloperProjectViewRead?> CaptureProjectViewsCoreAsync(DeveloperResolvedProject project,
        IReadOnlyCollection<string> requestedTextPaths, CancellationToken token, Func<string, CancellationToken, Task>? presentReview,
        bool restoredExplorer = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        var requested = DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(requestedTextPaths, token);
        ManualReadLease? lease = null;
        DeveloperProjectViewSourceObservation? source = null;
        var errors = new List<Exception>();
        try
        {
            lease = restoredExplorer
                ? await TryAcquireRestoredExplorerAsync(project, token, presentReview!).ConfigureAwait(false)
                : await AcquireAsync(project, token, presentReview).ConfigureAwait(false);
            if (lease is null)
            {
                token.ThrowIfCancellationRequested();
                return null; // Exact terminal denial produced no usable admission or physical capture.
            }
            var descriptor = selections.GetOriginalRegisteredDescriptor(lease.Selection);
            var reference = project.Reference;
            if (!selections.IsIssuedOriginalRegisteredDescriptor(lease.Selection, descriptor) ||
                descriptor.WorkspaceId != reference.WorkspaceId || descriptor.ProjectId != reference.ProjectId ||
                descriptor.RootId != reference.RootId || descriptor.WorkspaceRevision != reference.WorkspaceRevision ||
                descriptor.ProjectRevision != reference.ProjectRevision ||
                !StringComparer.Ordinal.Equals(descriptor.RepositoryBindingId, reference.RepositoryBindingId))
                throw new UnauthorizedAccessException("The same original source selection must recognise the exact registered project reference.");

            // Validate the whole manifest before disclosing any requested source. The model
            // copies provenance and calculates content identity without turning either into a grant.
            var manifest = DeveloperProjectViewSourceObservation.Create(reference,
                lease.Capture.OriginalCaptureReference, lease.Capture.OriginalCaptureDigest,
                lease.Capture.OriginalFolderPaths, lease.Capture.OriginalFiles, token: token);
            var texts = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
            foreach (var path in requested)
            {
                token.ThrowIfCancellationRequested();
                if (!manifest.Files.Any(file => StringComparer.Ordinal.Equals(file.RelativePath, path)))
                    throw new FileNotFoundException("The requested source text is not part of this exact project capture.", path);
                var text = await capture.ReadOriginalCapturedFileTextAsync(lease.Capture, lease.Admission, path, token).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("The requested source text is not part of this exact project capture.", path);
                texts.Add(path, text);
            }
            source = requested.Length == 0 ? manifest : DeveloperProjectViewSourceObservation.Create(reference,
                manifest.OriginalCaptureReference, manifest.OriginalCaptureDigest,
                manifest.FolderPaths, manifest.Files, texts, token);
            await capture.RevalidateOriginalCaptureAsync(lease.Capture, token).ConfigureAwait(false);
            await lease.Admission.RevalidateOriginalAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error) { errors.Add(error); }

        // Never publish a successful read when its actual Home close/audit failed. Cleanup
        // is independent of the caller token and preserves an original read failure as well.
        if (lease is not null)
            try { await lease.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException("Project source observation and its exact Home READ close did not settle cleanly.", errors);
        token.ThrowIfCancellationRequested();
        return new(source ?? throw new InvalidOperationException("No complete project source observation was produced."));
    }
}
