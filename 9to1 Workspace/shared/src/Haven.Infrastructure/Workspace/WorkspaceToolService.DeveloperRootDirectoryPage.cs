using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource
    {
        private const int RootDirectoryMetadataPageSize = 100;

        private sealed class RootDirectoryCursor : IDeveloperProjectDirectoryMetadataCursor { }

        private sealed class RootDirectoryScan(string relative, string full, SafeFileHandle held,
            LinuxIdentity version) : IDisposable
        {
            public string Relative => relative;
            public string Full => full;
            public SafeFileHandle Held => held;
            public string? LastName;
            public bool HasMore;
            public bool HasCurrentVersion()
            {
                // Losing the held directory's path is a custody fault, not an ordinary
                // contents/version change. Preserve that original exception.
                DemandLinuxDescriptorPath(held, full);
                return version.SameReadVersion(ReadLinuxIdentity(held));
            }
            public void Dispose() => held.Dispose();
        }

        private sealed partial class RootRead
        {
            internal RootDirectoryScan? DirectoryScan;
            internal RootDirectoryCursor? NextDirectoryCursor;
            internal bool DirectoryPageBusy;

            public Task<DeveloperProjectDirectoryMetadataResult> ReadDirectoryMetadataPageAsync(string relativeDirectory,
                IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken cancellationToken) =>
                Owner.ReadRootDirectoryPageAsync(this, relativeDirectory, cursor, cancellationToken);

            public void RetireDirectoryPage()
            {
                var scan = DirectoryScan;
                DirectoryScan = null;
                NextDirectoryCursor = null;
                scan?.Dispose();
            }

        }

        private Task<DeveloperProjectDirectoryMetadataResult> ReadRootDirectoryPageAsync(RootRead witness,
            string relativeDirectory, IDeveloperProjectDirectoryMetadataCursor? cursor, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(relativeDirectory);
            if (relativeDirectory.Length > 2048 || Path.IsPathRooted(relativeDirectory))
                throw new ArgumentException("Select one safe project-relative directory.", nameof(relativeDirectory));
            if (relativeDirectory.Length != 0)
            {
                var parts = relativeDirectory.Split('/');
                if (parts.Length > 16 || parts.Any(part => !SafeLeaf(part)))
                    throw new ArgumentException("Select one safe project-relative directory.", nameof(relativeDirectory));
            }
            var original = Require(witness.Physical);
            // Linux native-only until the donor Windows metadata traversal is connected and qualified.
            if (original.WindowsRoot is not null)
                throw new NotSupportedException("Paged existing-project directory metadata is not available on this native provider.");

            return Start<DeveloperProjectDirectoryMetadataResult>(original, async () =>
            {
                RootDirectoryScan? scan = null;
                RootDirectoryScan? old = null;
                lock (_gate)
                {
                    if (!ReferenceEquals(original.RootReadWitness, witness))
                        throw new UnauthorizedAccessException("The exact original root observation is no longer current.");
                    if (witness.DirectoryPageBusy ||
                        cursor is not null && (!ReferenceEquals(cursor, witness.NextDirectoryCursor) ||
                            witness.DirectoryScan is not { } current || current.Relative != relativeDirectory))
                        return new DeveloperProjectDirectoryMetadataResult.Refused(DeveloperProjectDirectoryMetadataRefusal.InvalidCursor);
                    if (cursor is not null) scan = witness.DirectoryScan;
                    else old = witness.DirectoryScan;
                    witness.DirectoryScan = null;
                    witness.NextDirectoryCursor = null; // Charge the cursor before touching the retained page.
                    witness.DirectoryPageBusy = true;
                }
                try
                {
                    old?.Dispose();
                    await CheckRootReadAsync(original, witness.Logical, witness.Admission, token).ConfigureAwait(false);
                    var entries = new List<DeveloperProjectDirectoryMetadataEntry>();
                    var omitted = 0;
                    var refusal = Invoke(() => witness.Admission.RunOriginalRead<DeveloperProjectDirectoryMetadataRefusal?>(() =>
                    {
                        DemandCurrent(original);
                        if (scan is null)
                        {
                            var opened = OpenRootDirectoryScan(original, relativeDirectory, token);
                            if (opened.Refusal is { } reason) return reason;
                            scan = opened.Scan ?? throw new InvalidOperationException("No original directory scan was returned.");
                        }
                        var current = scan ?? throw new InvalidOperationException("No original directory scan is active.");
                        if (!current.HasCurrentVersion()) return DeveloperProjectDirectoryMetadataRefusal.FolderChanged;
                        // Keep one sorted page and one look-ahead row, not an array
                        // proportional to directory size. Seek by last observed name
                        // against the same unchanged held directory on continuation.
                        var names = ReadNextRootDirectoryNames(current, token);
                        current.HasMore = names.Count > RootDirectoryMetadataPageSize;
                        foreach (var name in names.Take(RootDirectoryMetadataPageSize))
                        {
                            token.ThrowIfCancellationRequested();
                            current.LastName = name;
                            if (!SafeLeaf(name)) { omitted++; continue; }
                            var kind = DeveloperProjectDirectoryMetadataKind.Unavailable;
                            try
                            {
                                // O_PATH never opens payload bytes and will not block on a FIFO.
                                // openat2 forbids symlinks, nested mounts and crossing the held directory.
                                using var child = OpenLinuxAt(current.Held, name, LinuxPath | LinuxCloseOnExec);
                                var observed = ReadLinuxIdentity(child);
                                kind = observed.IsDirectory ? DeveloperProjectDirectoryMetadataKind.Directory :
                                    observed.IsRegular && observed.Links == 1 ? DeveloperProjectDirectoryMetadataKind.File : kind;
                            }
                            catch (FileNotFoundException)
                            {
                                return DeveloperProjectDirectoryMetadataRefusal.FolderChanged;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                // Unsafe entries may be displayed as unavailable; no route or handle escapes.
                            }
                            entries.Add(new(name, kind));
                        }
                        return current.HasCurrentVersion() ? null : DeveloperProjectDirectoryMetadataRefusal.FolderChanged;
                    }, token));
                    // Even an ordinary folder refusal cannot conceal loss of the actual root,
                    // Home READ, actor or original Files authority.
                    await CheckRootReadAsync(original, witness.Logical, witness.Admission, token).ConfigureAwait(false);
                    if (refusal is { } declined) return new DeveloperProjectDirectoryMetadataResult.Refused(declined);
                    var observed = scan ?? throw new InvalidOperationException("No original directory scan was observed.");
                    if (!Invoke(() => witness.Admission.RunOriginalRead(observed.HasCurrentVersion, token)))
                        return new DeveloperProjectDirectoryMetadataResult.Refused(DeveloperProjectDirectoryMetadataRefusal.FolderChanged);

                    RootDirectoryCursor? next = null;
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (original.Sealed || !ReferenceEquals(original.RootReadWitness, witness))
                            throw new UnauthorizedAccessException("The original root READ retired before directory publication.");
                        if (observed.HasMore)
                        {
                            next = new();
                            witness.DirectoryScan = observed; witness.NextDirectoryCursor = next;
                            scan = null; // Original root drain now owns the child directory handle.
                        }
                    }
                    return new DeveloperProjectDirectoryMetadataResult.Observed(
                        new DeveloperProjectDirectoryMetadataPage(Array.AsReadOnly(entries.ToArray()), omitted, next));
                }
                finally
                {
                    try { scan?.Dispose(); }
                    finally { lock (_gate) witness.DirectoryPageBusy = false; }
                }
            });
        }

        private static SortedSet<string> ReadNextRootDirectoryNames(RootDirectoryScan scan, CancellationToken token)
        {
            var anchored = $"/proc/{Environment.ProcessId}/fd/{LinuxDescriptor(scan.Held)}";
            var retained = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var entry in Directory.EnumerateFileSystemEntries(anchored))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                if (scan.LastName is { } previous && StringComparer.Ordinal.Compare(name, previous) <= 0)
                    continue;
                if (retained.Count > RootDirectoryMetadataPageSize &&
                    StringComparer.Ordinal.Compare(name, retained.Max) > 0)
                    continue;
                if (!retained.Add(name))
                    throw new IOException("The unchanged original directory returned a duplicate name.");
                if (retained.Count > RootDirectoryMetadataPageSize + 1)
                    retained.Remove(retained.Max!);
            }
            return retained;
        }

        private static (RootDirectoryScan? Scan, DeveloperProjectDirectoryMetadataRefusal? Refusal)
            OpenRootDirectoryScan(PhysicalSelection original, string relativeDirectory, CancellationToken token)
        {
            var full = relativeDirectory.Length == 0 ? original.OriginalProjectRoot :
                Path.Combine(original.OriginalProjectRoot, relativeDirectory);
            SafeFileHandle? raw;
            try
            {
                raw = OpenLinuxAt(original.Project, relativeDirectory.Length == 0 ? "." : relativeDirectory,
                    LinuxPath | LinuxDirectory | LinuxCloseOnExec);
            }
            catch (Exception error) when (relativeDirectory.Length != 0 &&
                (error is UnauthorizedAccessException or FileNotFoundException or System.ComponentModel.Win32Exception { NativeErrorCode: 20 }))
            {
                // Only this anchored child open maps a missing/non-directory or
                // disallowed mount/symlink traversal to an ordinary refusal.
                return (null, DeveloperProjectDirectoryMetadataRefusal.UnavailableFolder);
            }
            try
            {
                DemandLinuxDescriptorPath(raw, full);
                var before = ReadLinuxIdentity(raw);
                var result = new RootDirectoryScan(relativeDirectory, full, raw, before);
                if (!result.HasCurrentVersion()) return (null, DeveloperProjectDirectoryMetadataRefusal.FolderChanged);
                raw = null; // Transfer the same native handle into the scan.
                return (result, null);
            }
            finally { raw?.Dispose(); }
        }
    }
}
