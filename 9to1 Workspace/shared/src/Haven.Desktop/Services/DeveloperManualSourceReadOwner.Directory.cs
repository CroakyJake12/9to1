using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

public sealed partial class DeveloperManualSourceReadOwner
{
    // This owns only metadata navigation. It is not a full capture or file-content
    // authority. The workbench must close it when its exact project is withdrawn.
    internal sealed class OriginalDirectoryExplorer : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly IFilesOriginalRegisteredDirectoryRead _metadata;
        private readonly IDeveloperProjectOriginalReadAdmission _admission;
        private Task? _close;

        internal OriginalDirectoryExplorer(DeveloperResolvedProject project,
            IFilesOriginalRegisteredDirectoryRead metadata, IDeveloperProjectOriginalReadAdmission admission)
        {
            Project = project;
            _metadata = metadata;
            _admission = admission;
            Navigation = new(project.Reference, metadata.ReadPageAsync);
        }

        internal DeveloperResolvedProject Project { get; }
        internal IFilesOriginalRegisteredDirectoryRead OriginalMetadata => _metadata;
        internal DeveloperPagedProjectExplorerOwner Navigation { get; }

        public ValueTask DisposeAsync()
        {
            lock (_gate) return new(_close ??= CloseAsync());
        }

        private async Task CloseAsync()
        {
            await Navigation.RetireAsync().ConfigureAwait(false);
            try { await _metadata.DisposeAsync().ConfigureAwait(false); }
            catch (Exception metadataError)
            {
                try { await _admission.DisposeAsync().ConfigureAwait(false); }
                catch (Exception admissionError)
                { throw new AggregateException("Project directory and Home READ did not close cleanly.", metadataError, admissionError); }
                throw;
            }
            await _admission.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task<bool> SupportsOriginalDirectoryExplorerAsync(DeveloperResolvedProject project, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || reads is not HomeDeveloperProjectReadAdmissionSource) return false;
        var configuration = await files.GetConfigurationAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
        return await selections.ProbeOriginalRegisteredDirectoryAsync(configuration.StoreId, project, true, token).ConfigureAwait(false);
    }

    internal async Task<OriginalDirectoryExplorer?> OpenOriginalDirectoryExplorerAsync(DeveloperResolvedProject project,
        bool restored, Func<string, CancellationToken, Task> presentReview, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(presentReview);
        if (!OperatingSystem.IsLinux() || reads is not HomeDeveloperProjectReadAdmissionSource home)
            throw new NotSupportedException("The original project directory reader is not available on this platform.");

        var selection = await SelectRegisteredAsync(project, token).ConfigureAwait(false);
        var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
        if (!selections.HasOriginalRegisteredReadTrustIdentity(selection, descriptor))
            throw new NotSupportedException("The project does not have an original registered directory identity.");

        // Both freshly opened and restored directory views are optional. A
        // declined review cannot become a retained source failure on close.
        var admission = await home.TryAcquireRestoredExplorerReadAsync(selection, descriptor, token, presentReview)
            .ConfigureAwait(false);
        if (admission is null) return null;
        try
        {
            var metadata = await selections.CaptureOriginalRegisteredDirectoryReadAsync(selection, descriptor, admission, token)
                .ConfigureAwait(false);
            return new(project, metadata, admission);
        }
        catch (Exception error)
        {
            try { await admission.DisposeAsync().ConfigureAwait(false); }
            catch (Exception closeError)
            { throw new AggregateException("Project directory acquisition and Home READ close both failed.", error, closeError); }
            throw;
        }
    }
}
