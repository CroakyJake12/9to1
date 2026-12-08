using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource
    {
        private const int RootDirectoryMetadataPageSize = 100;
        private const int RootDirectoryMetadataMaximumNames = 4_096;

        private sealed class RootDirectoryCursor : IDeveloperProjectDirectoryMetadataCursor { }

        private sealed class RootDirectoryScan(string relative, string full, SafeFileHandle held,
            LinuxIdentity version, IReadOnlyList<string> names) : IDisposable
        {
            public string Relative => relative;
            public string Full => full;
            public SafeFileHandle Held => held;
            public IReadOnlyList<string> Names => names;
            public int Offset;
            public void DemandCurrent()
            {
                DemandLinuxDescriptorPath(held, full);
                if (!version.SameReadVersion(ReadLinuxIdentity(held)))
                    throw new IOException("The observed project folder changed. Refresh it before continuing.");
            }
            public void Dispose() => held.Dispose();
        }

        private sealed partial class RootRead
        {
            internal RootDirectoryScan? DirectoryScan;
            internal RootDirectoryCursor? NextDirectoryCursor;
            internal bool DirectoryPageBusy;

            public Task<DeveloperProjectDirectoryMetadataPage> ReadDirectoryMetadataPageAsync(string relativeDirectory,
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

        private Task<DeveloperProjectDirectoryMetadataPage> ReadRootDirectoryPageAsync(RootRead witness,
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

            return Start(original, async () =>
            {
                RootDirectoryScan? scan = null;
                RootDirectoryScan? old = null;
                lock (_gate)
                {
                    if (!ReferenceEquals(original.RootReadWitness, witness) || witness.DirectoryPageBusy ||
                        cursor is not null && (!ReferenceEquals(cursor, witness.NextDirectoryCursor) ||
                            witness.DirectoryScan is not { } current || current.Relative != relativeDirectory))
                        throw new UnauthorizedAccessException("This directory cursor is unavailable or does not belong to the exact current root and folder.");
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
                    Invoke(() => witness.Admission.RunOriginalRead(() =>
                    {
                        DemandCurrent(original);
                        var current = scan ??= OpenRootDirectoryScan(original, relativeDirectory, token);
                        current.DemandCurrent();
                        var end = Math.Min(current.Offset + RootDirectoryMetadataPageSize, current.Names.Count);
                        for (; current.Offset < end; current.Offset++)
                        {
                            token.ThrowIfCancellationRequested();
                            var name = current.Names[current.Offset];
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
                            catch (UnauthorizedAccessException)
                            {
                                // Unsafe entries may be displayed as unavailable; no route or handle escapes.
                            }
                            entries.Add(new(name, kind));
                        }
                        current.DemandCurrent();
                        return true;
                    }, token));
                    await CheckRootReadAsync(original, witness.Logical, witness.Admission, token).ConfigureAwait(false);
                    Invoke(() => witness.Admission.RunOriginalRead(() => { scan!.DemandCurrent(); return true; }, token));

                    RootDirectoryCursor? next = null;
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (original.Sealed || !ReferenceEquals(original.RootReadWitness, witness))
                            throw new UnauthorizedAccessException("The original root READ retired before directory publication.");
                        if (scan!.Offset < scan.Names.Count)
                        {
                            next = new();
                            witness.DirectoryScan = scan; witness.NextDirectoryCursor = next;
                            scan = null; // Original root drain now owns the child directory handle.
                        }
                    }
                    return new DeveloperProjectDirectoryMetadataPage(Array.AsReadOnly(entries.ToArray()), omitted, next);
                }
                finally
                {
                    try { scan?.Dispose(); }
                    finally { lock (_gate) witness.DirectoryPageBusy = false; }
                }
            });
        }

        private static RootDirectoryScan OpenRootDirectoryScan(PhysicalSelection original, string relativeDirectory, CancellationToken token)
        {
            var full = relativeDirectory.Length == 0 ? original.OriginalProjectRoot :
                Path.Combine(original.OriginalProjectRoot, relativeDirectory);
            var raw = OpenLinuxAt(original.Project, relativeDirectory.Length == 0 ? "." : relativeDirectory,
                LinuxPath | LinuxDirectory | LinuxCloseOnExec);
            try
            {
                DemandLinuxDescriptorPath(raw, full);
                var before = ReadLinuxIdentity(raw);
                var anchored = $"/proc/{Environment.ProcessId}/fd/{LinuxDescriptor(raw)}";
                var names = new List<string>();
                foreach (var entry in Directory.EnumerateFileSystemEntries(anchored))
                {
                    token.ThrowIfCancellationRequested();
                    if (names.Count == RootDirectoryMetadataMaximumNames)
                        throw new IOException("This folder exceeds the supported directory listing bound. No partial list was published.");
                    names.Add(Path.GetFileName(entry));
                }
                names.Sort(StringComparer.Ordinal);
                for (var i = 1; i < names.Count; i++)
                    if (names[i - 1] == names[i]) throw new IOException("The original directory returned a duplicate name.");
                var result = new RootDirectoryScan(relativeDirectory, full, raw, before, names);
                result.DemandCurrent();
                return result;
            }
            catch { raw.Dispose(); throw; }
        }
    }
}
