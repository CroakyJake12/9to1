using System.ComponentModel;
using System.Text;

namespace HavenOS.Files.CUI.Tests;

/// <summary>Real exclusive local directory creation and retained native identity only.
/// These disposable filesystem checks supply no Home approval, Files registration or
/// Flow setup receipt. Linux re-observation is distinct from Windows share exclusion.</summary>
internal static class OriginalArtifactDirectoryTests
{
    public static async Task RunAllAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP OriginalArtifactDirectory: requires the actual Linux or Windows backend.");
            return;
        }

        await Case("exclusive identity, retained close and no cleanup deletion", CreatesOneExactDirectoryAndRetainsClose);
        foreach (var kind in new[] { "empty-directory", "nonempty-directory", "file" })
            await Case("preserves existing " + kind, rig => ExistingEntryIsNeverAdopted(rig, kind));
        await Case("cancellation before acquisition has no effect", CancelledRequestHasNoEffect);
        await Case("requires one exact leaf name", InvalidLeafNamesHaveNoEffect);
        await Case("second request cannot acquire the held directory", RepeatedCreateCannotAdoptFirstOwner);

        if (OperatingSystem.IsLinux())
        {
            await Case("Linux existing directory symlink is preserved", rig => ExistingSymlinkIsNeverFollowed(rig, dangling: false));
            await Case("Linux existing dangling symlink is preserved", rig => ExistingSymlinkIsNeverFollowed(rig, dangling: true));
            await Case("Linux redirected parent is refused", RedirectedParentIsNeverFollowed);
            await Case("Linux moved and substituted leaf is refused", rig => MovedPathIsNeverRetargeted(rig, parent: false));
            await Case("Linux moved and substituted parent is refused", rig => MovedPathIsNeverRetargeted(rig, parent: true));
            Console.WriteLine("SKIP OriginalArtifactDirectory: 2 Windows retained-handle rename checks were not executed on Linux.");
        }
        else
        {
            await Case("Windows held leaf refuses rename", rig => WindowsRetainedPathRefusesRename(rig, parent: false));
            await Case("Windows held parent refuses rename", rig => WindowsRetainedPathRefusesRename(rig, parent: true));
            Console.WriteLine("SKIP OriginalArtifactDirectory: 5 Linux symlink/re-observation checks were not executed on Windows.");
        }

        await Case("read-only acquisition preserves the existing directory", OpensExistingDirectoryWithoutChangingIt);
        await Case("read-only missing root/leaf and regular file create nothing", MissingOrNonDirectoryReadCreatesNothing);
        await Case("cancelled read-only acquisition has no effect", CancelledReadHasNoEffect);
        if (OperatingSystem.IsLinux())
        {
            await Case("Linux read-only leaf and parent symlinks are refused", ReadOnlySymlinksAreNeverFollowed);
            await Case("Linux read-only moved and substituted leaf is refused", rig => MovedPathIsNeverRetargeted(rig, parent: false, readOnly: true));
            await Case("Linux read-only moved and substituted parent is refused", rig => MovedPathIsNeverRetargeted(rig, parent: true, readOnly: true));
            Console.WriteLine("SKIP OriginalArtifactDirectory read-only: 2 Windows retained-handle rename checks were not executed on Linux.");
        }
        else
        {
            await Case("Windows read-only held leaf refuses rename", rig => WindowsRetainedPathRefusesRename(rig, parent: false, readOnly: true));
            await Case("Windows read-only held parent refuses rename", rig => WindowsRetainedPathRefusesRename(rig, parent: true, readOnly: true));
            Console.WriteLine("SKIP OriginalArtifactDirectory read-only: 3 Linux no-follow/re-observation checks were not executed on Windows.");
        }
    }

    private static async Task OpensExistingDirectoryWithoutChangingIt(Rig rig)
    {
        var target = Path.Combine(rig.Root, "Flow"); Directory.CreateDirectory(target);
        var marker = Path.Combine(target, "original.fixture");
        var bytes = Encoding.UTF8.GetBytes("This directory already exists; physical observation is not an adoption grant.");
        await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        var actual = rig.StartOpen("Flow");
        var owner = await actual;
        Check.True(actual.IsCompletedSuccessfully);
        Check.Equal(target, owner.DirectoryPath); owner.DemandUnchanged();
        Check.Equal(1, Directory.EnumerateDirectories(rig.Root).Count());
        Check.Equal(1, Directory.EnumerateFileSystemEntries(target).Count());
        await rig.CloseExactly(owner);
        var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
        Check.True(bytes.SequenceEqual(retained));
        Check.True(Directory.Exists(target));
        Check.Equal(1, Directory.EnumerateFileSystemEntries(target).Count());
        Check.Throws<ObjectDisposedException>(owner.DemandUnchanged);
    }

    private static async Task MissingOrNonDirectoryReadCreatesNothing(Rig rig)
    {
        var marker = Path.Combine(rig.Root, "ordinary-file");
        var bytes = Encoding.UTF8.GetBytes("A file is not an original directory.");
        await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        var beforeRoot = Directory.EnumerateFileSystemEntries(rig.Root).Order(StringComparer.Ordinal).ToArray();
        var beforeContainer = Directory.EnumerateFileSystemEntries(rig.Container).Order(StringComparer.Ordinal).ToArray();
        var missingRoot = Path.Combine(rig.Container, "missing-root");
        await rig.Refused(rig.StartOpen("Flow"), IsMissingPathFailure);
        await rig.Refused(rig.StartOpen("Flow", root: missingRoot), IsMissingPathFailure);
        await rig.Refused(rig.StartOpen("ordinary-file"), error => error is UnauthorizedAccessException ||
            error is Win32Exception native && native.NativeErrorCode == 267);
        Check.True(beforeRoot.SequenceEqual(Directory.EnumerateFileSystemEntries(rig.Root).Order(StringComparer.Ordinal)));
        Check.True(beforeContainer.SequenceEqual(Directory.EnumerateFileSystemEntries(rig.Container).Order(StringComparer.Ordinal)));
        Check.False(Directory.Exists(missingRoot)); Check.False(Directory.Exists(Path.Combine(rig.Root, "Flow")));
        var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
        Check.True(bytes.SequenceEqual(retained));
    }

    private static async Task CancelledReadHasNoEffect(Rig rig)
    {
        var target = Path.Combine(rig.Root, "Flow"); Directory.CreateDirectory(target);
        var marker = Path.Combine(target, "original.fixture");
        var bytes = Encoding.UTF8.GetBytes("Cancelled observation preserves the existing source.");
        await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var actual = rig.StartOpen("Flow", cancelled.Token);
        await rig.Cancelled(actual, cancelled.Token);
        Check.Equal(1, Directory.EnumerateFileSystemEntries(rig.Root).Count());
        Check.Equal(1, Directory.EnumerateFileSystemEntries(target).Count());
        var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
        Check.True(bytes.SequenceEqual(retained));
    }

    private static async Task ReadOnlySymlinksAreNeverFollowed(Rig rig)
    {
        Check.True(OperatingSystem.IsLinux());
        var target = Path.Combine(rig.Container, "outside"); Directory.CreateDirectory(target);
        var marker = Path.Combine(target, "original.fixture");
        var bytes = Encoding.UTF8.GetBytes("Unrelated target survives rejected directory observation.");
        await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        var leaf = Path.Combine(rig.Root, "Flow"); Directory.CreateSymbolicLink(leaf, target);
        await rig.Refused(rig.StartOpen("Flow"), error => error is UnauthorizedAccessException);
        var alias = Path.Combine(rig.Container, "root-alias"); Directory.CreateSymbolicLink(alias, rig.Root);
        Directory.CreateDirectory(Path.Combine(rig.Root, "ordinary"));
        await rig.Refused(rig.StartOpen("ordinary", root: alias), error => error is UnauthorizedAccessException);
        Check.Equal(target, new DirectoryInfo(leaf).LinkTarget);
        Check.Equal(rig.Root, new DirectoryInfo(alias).LinkTarget);
        Check.Equal(2, Directory.EnumerateFileSystemEntries(rig.Root).Count());
        Check.Equal(1, Directory.EnumerateFileSystemEntries(target).Count());
        var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
        Check.True(bytes.SequenceEqual(retained));
    }

    private static bool IsMissingPathFailure(Exception error) => error is FileNotFoundException or DirectoryNotFoundException ||
        error is Win32Exception native && native.NativeErrorCode is 2 or 3;

    private static async Task CreatesOneExactDirectoryAndRetainsClose(Rig rig)
    {
        var actual = rig.Start("Flow");
        var owner = await actual;
        Check.True(actual.IsCompletedSuccessfully);
        Check.Equal(Path.Combine(rig.Root, "Flow"), owner.DirectoryPath);
        Check.True(Directory.Exists(owner.DirectoryPath));
        Check.False(Directory.EnumerateFileSystemEntries(owner.DirectoryPath).Any());
        owner.DemandUnchanged();
        if (OperatingSystem.IsLinux())
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(owner.DirectoryPath));

        var marker = Path.Combine(owner.DirectoryPath, "retained.fixture");
        var bytes = Encoding.UTF8.GetBytes("The exact new directory remains after its owner closes.");
        await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        owner.DemandUnchanged();
        await rig.CloseExactly(owner);
        Check.True(Directory.Exists(owner.DirectoryPath));
        var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
        Check.True(bytes.SequenceEqual(retained));
        Check.Throws<ObjectDisposedException>(owner.DemandUnchanged);
    }

    private static async Task ExistingEntryIsNeverAdopted(Rig rig, string kind)
    {
        var target = Path.Combine(rig.Root, "Flow");
        var bytes = Encoding.UTF8.GetBytes("Existing owner bytes must remain exact.");
        if (kind == "file") await File.WriteAllBytesAsync(target, bytes, CancellationToken.None);
        else
        {
            Directory.CreateDirectory(target);
            if (kind == "nonempty-directory")
                await File.WriteAllBytesAsync(Path.Combine(target, "retained.fixture"), bytes, CancellationToken.None);
        }
        var before = Directory.EnumerateFileSystemEntries(rig.Root).Order(StringComparer.Ordinal).ToArray();
        await rig.Refused(rig.Start("Flow"), IsExistingEntryFailure);
        Check.True(before.SequenceEqual(Directory.EnumerateFileSystemEntries(rig.Root).Order(StringComparer.Ordinal)));
        if (kind == "file")
        {
            Check.False(Directory.Exists(target));
            var retained = await File.ReadAllBytesAsync(target, CancellationToken.None);
            Check.True(bytes.SequenceEqual(retained));
        }
        else
        {
            Check.True(Directory.Exists(target));
            var contents = Directory.EnumerateFileSystemEntries(target).ToArray();
            Check.Equal(kind == "empty-directory" ? 0 : 1, contents.Length);
            if (contents.Length != 0)
            {
                var retained = await File.ReadAllBytesAsync(contents[0], CancellationToken.None);
                Check.True(bytes.SequenceEqual(retained));
            }
        }
    }

    private static async Task CancelledRequestHasNoEffect(Rig rig)
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var actual = rig.Start("Flow", cancelled.Token);
        await rig.Cancelled(actual, cancelled.Token);
        Check.False(Directory.EnumerateFileSystemEntries(rig.Root).Any());
        Check.False(Directory.Exists(Path.Combine(rig.Root, "Flow")));
    }

    private static async Task InvalidLeafNamesHaveNoEffect(Rig rig)
    {
        foreach (var name in new[] { "", ".", "..", "../escaped", "parent/Flow", "parent\\Flow", Path.Combine(rig.Root, "absolute") })
            await rig.Refused(rig.Start(name), error => error is InvalidDataException or ArgumentException or UnauthorizedAccessException);
        Check.False(Directory.EnumerateFileSystemEntries(rig.Root).Any());
        Check.False(Directory.Exists(Path.Combine(rig.Container, "escaped")));
    }

    private static async Task RepeatedCreateCannotAdoptFirstOwner(Rig rig)
    {
        var first = await rig.Start("Flow");
        await rig.Refused(rig.Start("Flow"), IsExistingEntryFailure);
        first.DemandUnchanged();
        Check.Equal(1, Directory.EnumerateDirectories(rig.Root).Count());
        await rig.CloseExactly(first);
        // Closing the first handle supplies neither deletion nor adoption authority.
        await rig.Refused(rig.Start("Flow"), IsExistingEntryFailure);
        Check.True(Directory.Exists(first.DirectoryPath));
    }

    private static async Task ExistingSymlinkIsNeverFollowed(Rig rig, bool dangling)
    {
        Check.True(OperatingSystem.IsLinux());
        var target = Path.Combine(rig.Container, "outside");
        var marker = Path.Combine(target, "retained.fixture");
        var bytes = Encoding.UTF8.GetBytes("Unrelated source directory");
        if (!dangling)
        {
            Directory.CreateDirectory(target);
            await File.WriteAllBytesAsync(marker, bytes, CancellationToken.None);
        }
        var leaf = Path.Combine(rig.Root, "Flow");
        Directory.CreateSymbolicLink(leaf, target);
        await rig.Refused(rig.Start("Flow"), IsExistingEntryFailure);
        Check.Equal(target, new DirectoryInfo(leaf).LinkTarget);
        Check.Equal(1, Directory.EnumerateFileSystemEntries(rig.Root).Count());
        if (dangling) Check.False(Directory.Exists(target));
        else
        {
            Check.Equal(1, Directory.EnumerateFileSystemEntries(target).Count());
            var retained = await File.ReadAllBytesAsync(marker, CancellationToken.None);
            Check.True(bytes.SequenceEqual(retained));
        }
    }

    private static async Task RedirectedParentIsNeverFollowed(Rig rig)
    {
        Check.True(OperatingSystem.IsLinux());
        var alias = Path.Combine(rig.Container, "root-alias");
        Directory.CreateSymbolicLink(alias, rig.Root);
        await rig.Refused(rig.Start("Flow", root: alias), error => error is UnauthorizedAccessException);
        Check.Equal(rig.Root, new DirectoryInfo(alias).LinkTarget);
        Check.False(Directory.EnumerateFileSystemEntries(rig.Root).Any());
    }

    private static async Task MovedPathIsNeverRetargeted(Rig rig, bool parent, bool readOnly = false)
    {
        Check.True(OperatingSystem.IsLinux());
        var owner = await AcquireForRename(rig, readOnly);
        var originalBytes = Encoding.UTF8.GetBytes("Exact original retained directory.");
        await File.WriteAllBytesAsync(Path.Combine(owner.DirectoryPath, "original.fixture"), originalBytes, CancellationToken.None);
        var selected = parent ? rig.Root : owner.DirectoryPath;
        var moved = selected + "-moved";
        Directory.Move(selected, moved);
        Check.Throws<UnauthorizedAccessException>(owner.DemandUnchanged);
        Directory.CreateDirectory(selected);
        var replacementDirectory = parent ? Path.Combine(selected, "Flow") : selected;
        Directory.CreateDirectory(replacementDirectory);
        var replacementBytes = Encoding.UTF8.GetBytes("Different directory at the original spelling.");
        await File.WriteAllBytesAsync(Path.Combine(replacementDirectory, "replacement.fixture"), replacementBytes, CancellationToken.None);
        Check.Throws<UnauthorizedAccessException>(owner.DemandUnchanged);
        await rig.CloseExactly(owner);

        var originalDirectory = parent ? Path.Combine(moved, "Flow") : moved;
        Check.True(Directory.Exists(originalDirectory));
        Check.True(Directory.Exists(replacementDirectory));
        var originalAfterClose = await File.ReadAllBytesAsync(Path.Combine(originalDirectory, "original.fixture"), CancellationToken.None);
        var replacementAfterClose = await File.ReadAllBytesAsync(Path.Combine(replacementDirectory, "replacement.fixture"), CancellationToken.None);
        Check.True(originalBytes.SequenceEqual(originalAfterClose));
        Check.True(replacementBytes.SequenceEqual(replacementAfterClose));
        Check.Equal(1, Directory.EnumerateFileSystemEntries(originalDirectory).Count());
        Check.Equal(1, Directory.EnumerateFileSystemEntries(replacementDirectory).Count());
    }

    private static async Task WindowsRetainedPathRefusesRename(Rig rig, bool parent, bool readOnly = false)
    {
        Check.True(OperatingSystem.IsWindows());
        var owner = await AcquireForRename(rig, readOnly);
        var selected = parent ? rig.Root : owner.DirectoryPath;
        var moved = selected + "-moved";
        Check.Throws<IOException>(() => Directory.Move(selected, moved));
        Check.True(Directory.Exists(selected));
        Check.False(Directory.Exists(moved));
        owner.DemandUnchanged();
        await rig.CloseExactly(owner);
        Directory.Move(selected, moved);
        Check.False(Directory.Exists(selected));
        Check.True(Directory.Exists(moved));
    }

    private static Task<FilesOriginalArtifactDirectory> AcquireForRename(Rig rig, bool readOnly)
    {
        if (!readOnly) return rig.Start("Flow");
        Directory.CreateDirectory(Path.Combine(rig.Root, "Flow"));
        return rig.StartOpen("Flow");
    }

    private static bool IsExistingEntryFailure(Exception error) => error is IOException or UnauthorizedAccessException ||
        error is Win32Exception native && native.NativeErrorCode is 80 or 183;

    private static async Task Case(string name, Func<Rig, Task> body)
    {
        var rig = new Rig();
        try { await body(rig); }
        catch (Exception original)
        {
            try { await rig.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("Directory fixture body and original cleanup failed: " + name, original, cleanup); }
            throw;
        }
        await rig.DisposeAsync();
        Console.WriteLine("PASS OriginalArtifactDirectory: " + name);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly List<Task<FilesOriginalArtifactDirectory>> _created = [];
        private readonly Dictionary<Task, Exception[]> _expectedFaults = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Task> _expectedCancellations = new(ReferenceEqualityComparer.Instance);
        internal string Container { get; } = Path.Combine(Path.GetTempPath(), "9to1-original-directory-" + Guid.NewGuid().ToString("N"));
        internal string Root { get; }
        internal Rig() { Root = Path.Combine(Container, "actual-root"); Directory.CreateDirectory(Root); }

        internal Task<FilesOriginalArtifactDirectory> Start(string name, CancellationToken token = default, string? root = null)
        {
            var actual = FilesOriginalArtifactFile.CreateDirectoryAsync(root ?? Root, name, token);
            _created.Add(actual);
            return actual;
        }

        internal Task<FilesOriginalArtifactDirectory> StartOpen(string name, CancellationToken token = default, string? root = null)
        {
            var actual = FilesOriginalArtifactFile.OpenDirectoryAsync(root ?? Root, name, token);
            _created.Add(actual);
            return actual;
        }

        internal async Task Refused(Task<FilesOriginalArtifactDirectory> actual, Predicate<Exception> expected)
        {
            Exception? failure = null;
            try { await actual; } catch (Exception error) { failure = error; }
            Check.True(failure is not null && actual.IsFaulted);
            var direct = actual.Exception!.InnerExceptions.ToArray();
            Check.True(direct.Length != 0 && Leaves(direct).All(error => expected(error)));
            _expectedFaults.Add(actual, direct);
        }

        internal async Task Cancelled(Task<FilesOriginalArtifactDirectory> actual, CancellationToken expectedToken)
        {
            OperationCanceledException? failure = null;
            try { await actual; } catch (OperationCanceledException error) { failure = error; }
            Check.True(actual.IsCanceled);
            Check.True(failure is not null && failure.CancellationToken == expectedToken);
            _expectedCancellations.Add(actual);
        }

        internal async Task CloseExactly(FilesOriginalArtifactDirectory owner)
        {
            var actual = owner.DisposeAsync().AsTask();
            Check.True(ReferenceEquals(actual, owner.DisposeAsync().AsTask()));
            await actual;
            Check.True(actual.IsCompletedSuccessfully);
            Check.True(ReferenceEquals(actual, owner.DisposeAsync().AsTask()));
        }

        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            var owners = new HashSet<FilesOriginalArtifactDirectory>(ReferenceEqualityComparer.Instance);
            foreach (var actual in _created)
            {
                try { owners.Add(await actual); }
                catch (Exception error)
                {
                    if (actual.IsCanceled && _expectedCancellations.Contains(actual)) continue;
                    if (actual.IsFaulted && _expectedFaults.TryGetValue(actual, out var known) &&
                        actual.Exception!.InnerExceptions.Count == known.Length &&
                        actual.Exception.InnerExceptions.All(cause => known.Any(original => ReferenceEquals(original, cause)))) continue;
                    errors.Add(error);
                }
            }
            foreach (var owner in owners)
                try { await CloseExactly(owner); } catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0)
                throw new AggregateException("The actual directory tasks/handles did not drain; fixture retained at " + Container, errors);
            if (Directory.Exists(Container)) Directory.Delete(Container, recursive: true);
        }
    }

    private static IEnumerable<Exception> Leaves(IEnumerable<Exception> errors)
    {
        foreach (var error in errors)
            if (error is AggregateException group)
                foreach (var cause in Leaves(group.InnerExceptions)) yield return cause;
            else yield return error;
    }
}
