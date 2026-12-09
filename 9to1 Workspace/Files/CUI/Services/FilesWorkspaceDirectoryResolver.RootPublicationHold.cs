using System.Text.Json;

namespace HavenOS.Files;

public sealed partial class FilesWorkspaceDirectoryResolver
{
    // Read the exact native mapping envelope while its original regular
    // single-link file and ancestors are held, not a reconstructed path.
    internal async Task<OriginalRootBindingPublicationHold> HoldRootBindingPublicationAsync(
        OriginalRootBindingStageOutcome exact, CancellationToken token)
    {
        if (!_originalRootBindingStages.TryGetValue(exact, out var issued) || !issued.IsCompletedSuccessfully)
            throw new UnauthorizedAccessException("The actual Files owner did not issue this staged binding.");
        var path = _originalExecutionStatePath;
        var directory = Path.GetDirectoryName(path)!;
        var physical = FilesOriginalArtifactFile.OpenRead(directory, Path.GetFileName(path));
        try
        {
            token.ThrowIfCancellationRequested();
            var length = new FileInfo(path).Length;
            if (length is < 1 or > 8 * 1024 * 1024)
                throw new IOException("The original Files mapping envelope exceeds the native observation bound.");
            var bytes = await physical.ReadAsync(length, token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var raw = document.RootElement;
            if (!raw.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1 ||
                !raw.TryGetProperty("state", out var value))
                throw new InvalidDataException("The original Files mapping envelope is invalid.");
            var state = value.Deserialize<BindingState>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (state is null || (state.RootOnlyStagedBindings ?? []).SingleOrDefault(row => row.SetupId == exact.Row.SetupId) != exact.Row ||
                state.Bindings.Any(row => row.FolderId == exact.Row.Folder || row.OwningAppId == exact.Row.AppId ||
                    row.DirectoryPath == exact.Row.CanonicalRoot))
                throw new InvalidDataException("The original staged Files row is absent or conflicts with another binding.");
            physical.DemandUnchanged(length);
            return new(physical, length);
        }
        catch (Exception failure)
        {
            try { await physical.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    internal sealed class OriginalRootBindingPublicationHold(FilesOriginalArtifactFile actual, long size) : IAsyncDisposable
    {
        private int _closed;
        internal bool HoldsCurrent()
        {
            if (Volatile.Read(ref _closed) != 0) return false;
            try { actual.DemandUnchanged(size); return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or ObjectDisposedException)
            { return false; }
        }

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _closed, 1) == 0
            ? actual.DisposeAsync() : ValueTask.CompletedTask;
    }
}
