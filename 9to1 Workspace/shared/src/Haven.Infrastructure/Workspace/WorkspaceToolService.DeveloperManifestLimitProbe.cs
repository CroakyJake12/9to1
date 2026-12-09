using Haven.Application;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IDeveloperOriginalLegacyManifestLimitSource
    {
        public Task<DeveloperOriginalLegacyManifestLimitObservation> ObserveLegacyManifestCountLimitAsync(
            IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection logical,
            IDeveloperProjectOriginalReadAdmission read, CancellationToken token)
        {
            var original = Require(physical);
            return Start(original, async () =>
            {
                await CheckRootReadAsync(original, logical, read, token).ConfigureAwait(false);
                if (original.WindowsRoot is not null) return DeveloperOriginalLegacyManifestLimitObservation.NotEstablished;
                var counts = (Files: 0, Folders: 0, Bytes: 0UL);
                var result = Invoke(() => read.RunOriginalRead(() => Visit(original.OriginalProjectRoot, 0), token));
                await CheckRootReadAsync(original, logical, read, token).ConfigureAwait(false);
                return result;

                DeveloperOriginalLegacyManifestLimitObservation Visit(string absolute, int depth)
                {
                    token.ThrowIfCancellationRequested();
                    if (depth > 10) return DeveloperOriginalLegacyManifestLimitObservation.NotEstablished;
                    using var directory = original.Root.OpenDirectory(absolute);
                    var identity = ReadLinuxIdentity(directory);
                    var anchored = $"/proc/{Environment.ProcessId}/fd/{LinuxDescriptor(directory)}";
                    var entries = 0;
                    var observed = DeveloperOriginalLegacyManifestLimitObservation.NotEstablished;
                    foreach (var entry in Directory.EnumerateFileSystemEntries(anchored))
                    {
                        token.ThrowIfCancellationRequested();
                        // Do not make a count claim from an indeterminate partial directory.
                        if (++entries > 128) break;
                        var name = Path.GetFileName(entry);
                        if (!SafeLeaf(name)) throw new InvalidDataException("Unsupported original native entry name in metadata preflight.");
                        using var candidate = OpenLinuxAt(directory, name, LinuxPath | LinuxCloseOnExec);
                        var native = ReadLinuxIdentity(candidate);
                        if (native.IsDirectory)
                        {
                            if (++counts.Folders > DeveloperProjectSetupIntent.MaximumFolders)
                                observed = DeveloperOriginalLegacyManifestLimitObservation.FolderCount;
                            else if (depth < 10)
                                observed = Visit(Path.Combine(absolute, name), depth + 1);
                        }
                        else
                        {
                            if (!native.IsRegular || native.Links != 1)
                                throw new UnauthorizedAccessException("The original native entry is not an unaliased regular file.");
                            if (++counts.Files > DeveloperProjectSetupIntent.MaximumFiles)
                                observed = DeveloperOriginalLegacyManifestLimitObservation.FileCount;
                            else if (native.Size > (ulong)DeveloperProjectSetupIntent.MaximumFileBytes)
                                observed = DeveloperOriginalLegacyManifestLimitObservation.FileBytes;
                            else
                            {
                                counts.Bytes += native.Size;
                                if (counts.Bytes > (ulong)DeveloperProjectSetupIntent.MaximumTotalBytes)
                                    observed = DeveloperOriginalLegacyManifestLimitObservation.TotalBytes;
                            }
                        }
                        if (observed != DeveloperOriginalLegacyManifestLimitObservation.NotEstablished) break;
                    }
                    DemandCurrent(original);
                    DemandLinuxDescriptorPath(directory, absolute);
                    if (!ReadLinuxIdentity(directory).SameReadVersion(identity))
                        throw new IOException("The original directory changed during manifest limit preflight.");
                    return observed;
                }
            });
        }
    }
}
