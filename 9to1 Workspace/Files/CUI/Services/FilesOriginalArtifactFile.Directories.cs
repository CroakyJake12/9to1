using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HavenOS.Files;

internal sealed class FilesDirectoryCollisionException()
    : IOException("A file or folder already has that name.");

public sealed partial class FilesOriginalArtifactFile
{
    private readonly List<(SafeFileHandle Handle, string Path)> _originalDirectoryWindows = [];
    private bool _originalDirectoryOnly;

    /// <summary>Exclusively creates one child in an existing, retained Files root. This is
    /// physical custody only: Files setup must independently retain its original actor,
    /// configuration and Home ownership before publishing a folder or binding. Existing
    /// directories, files and links are refused. No failure or close deletes a pathname.
    /// Native creation and child-handle acquisition are distinct on both platforms.
    /// The acquired directory is retained and revalidated; only then do Windows handles
    /// provide their share exclusion. Linux provides no namespace exclusion.</summary>
    public static Task<FilesOriginalArtifactDirectory> CreateDirectoryAsync(
        string root, string singleLeafName, CancellationToken cancellationToken)
        => AcquireDirectoryAsync(root, singleLeafName, create: true, cancellationToken);

    /// <summary>Retains and revalidates an existing directory without creating anything.
    /// The caller must prove its actual Files binding and Home authority independently.
    /// A current observation does not prove the inode persisted from an earlier process.</summary>
    public static Task<FilesOriginalArtifactDirectory> OpenDirectoryAsync(
        string root, string singleLeafName, CancellationToken cancellationToken)
        => AcquireDirectoryAsync(root, singleLeafName, create: false, cancellationToken);

    private static async Task<FilesOriginalArtifactDirectory> AcquireDirectoryAsync(
        string root, string singleLeafName, bool create, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(singleLeafName);
        if (singleLeafName.Length == 0 || singleLeafName is "." or ".." ||
            Path.IsPathRooted(singleLeafName) || singleLeafName.IndexOfAny(['/', '\\', '\0']) >= 0)
            throw new ArgumentException("Select one exact Files directory name inside its retained root.", nameof(singleLeafName));
        if (OperatingSystem.IsWindows() && (singleLeafName.Contains(':') ||
            singleLeafName.EndsWith('.') || singleLeafName.EndsWith(' ')))
            throw new ArgumentException("The Files directory name cannot use a Windows path alias.", nameof(singleLeafName));

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var original = new FilesOriginalArtifactFile();
        var creationAcknowledged = false;
        var path = Path.Combine(fullRoot, singleLeafName);
        try
        {
            original.AcquireOriginalDirectory(fullRoot, singleLeafName, create, cancellationToken, ref creationAcknowledged);
            cancellationToken.ThrowIfCancellationRequested();
            original.DemandOriginalDirectoryUnchanged();
            return new(original, path);
        }
        catch (Exception error)
        {
            Exception failure = creationAcknowledged
                ? new IOException("Creation was acknowledged for the Files directory '" + path +
                    "' before setup failed. Any candidate directory is retained for recovery.", error)
                : error;
            Task? close = null;
            try
            {
                close = original.DisposeAsync().AsTask();
                await close.ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Files directory custody and independent cleanup failed.",
                    failure, (Exception?)close?.Exception ?? cleanup);
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    private void AcquireOriginalDirectory(string fullRoot, string name, bool create, CancellationToken token,
        ref bool creationAcknowledged)
    {
        _path = Path.Combine(fullRoot, name);
        _originalDirectoryOnly = true;
        if (OperatingSystem.IsLinux())
        {
            if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64) ||
                !BitConverter.IsLittleEndian)
                throw new PlatformNotSupportedException("Files directory custody requires the supported 64-bit little-endian Linux openat2/statx ABI.");
            if (fullRoot == "/")
                throw new InvalidDataException("Files directory custody requires its existing workspace root, not the volume root.");
            RequireLinuxEntryPoints();
            var volume = LinuxWrap(LinuxOpen("/", LinuxDirectory | LinuxCloseOnExec, 0), "retain Files directory volume");
            RetainLinuxDirectory(volume, "/", null, ".", allowMountCrossing: true);
            var parent = LinuxOpenRelative(volume, fullRoot.TrimStart('/'), LinuxDirectory | LinuxCloseOnExec,
                allowMountCrossing: true);
            RetainLinuxDirectory(parent, fullRoot, volume, fullRoot.TrimStart('/'), allowMountCrossing: true);
            DemandLinuxDirectories();
            token.ThrowIfCancellationRequested();
            if (create)
            {
                if (LinuxMkdirAt(LinuxFd(parent), name, 0x1c0) != 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == 17) throw new FilesDirectoryCollisionException(); // EEXIST
                    LinuxThrow(error, "exclusively create Files directory");
                }
                creationAcknowledged = true;
            }
            var child = LinuxOpenRelative(parent, name, LinuxDirectory | LinuxCloseOnExec);
            RetainLinuxDirectory(child, _path, parent, name, allowMountCrossing: false);
            DemandLinuxDirectories();
            if (create)
                foreach (var directory in _linuxDirectories.Skip(1).Reverse())
                    if (LinuxFsync(LinuxFd(directory.Handle)) != 0)
                        LinuxThrow(Marshal.GetLastPInvokeError(), "flush newly created Files directory");
            return;
        }

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Retained Files directory custody supports Windows and Linux.");
        var volumePath = Path.GetPathRoot(fullRoot) ?? throw new InvalidDataException("Files directory volume is unavailable.");
        if (volumePath.Length != 3 || volumePath[1] != ':' ||
            string.Equals(fullRoot, volumePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Files directory custody requires an existing local workspace root.");
        var paths = new List<string> { volumePath };
        var current = volumePath;
        foreach (var part in fullRoot[volumePath.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            paths.Add(current);
        }
        // Preserve the existing artifact owner's validated retained-ancestor handle bound.
        if (paths.Count > 128)
            throw new InvalidDataException("Files directory custody exceeds the existing 128 retained ancestor handle bound.");
        foreach (var parentPath in paths) RetainOriginalWindowsDirectory(parentPath);
        DemandOriginalDirectoryUnchanged();
        token.ThrowIfCancellationRequested();
        if (create)
        {
            if (!CreateDirectoryW(_path, IntPtr.Zero))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error is 80 or 183) throw new FilesDirectoryCollisionException();
                throw new Win32Exception(error, "Unable to create the selected Files directory.");
            }
            creationAcknowledged = true;
        }
        RetainOriginalWindowsDirectory(_path);
        DemandOriginalDirectoryUnchanged();
    }

    private void RetainOriginalWindowsDirectory(string path)
    {
        var handle = Open(path, 0x80U, 1U, 3U, 0x02000000U | 0x00200000U);
        _parents.Add(handle); // Own every acquired handle before a fallible observation.
        DemandPath(handle, path, true);
        _originalDirectoryWindows.Add((handle, path));
    }

    internal SafeFileHandle RetainedDirectoryHandle
    {
        get { DemandOriginalDirectoryUnchanged(); return _parents[^1]; }
    }

    internal void DemandOriginalDirectoryUnchanged()
    {
        if (!_originalDirectoryOnly || _parents.Count == 0 || _close is not null)
            throw new ObjectDisposedException(nameof(FilesOriginalArtifactDirectory));
        if (OperatingSystem.IsLinux()) DemandLinuxDirectories();
        else foreach (var binding in _originalDirectoryWindows) DemandPath(binding.Handle, binding.Path, true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);
}

/// <summary>The original Files directory handles, never a setup or content-access grant.
/// Close is joined, retains the actual physical owner's close task and leaves the folder intact.</summary>
public sealed class FilesOriginalArtifactDirectory : IAsyncDisposable
{
    private readonly FilesOriginalArtifactFile _custody;
    private readonly object _gate = new();
    private Task? _close;
    internal FilesOriginalArtifactDirectory(FilesOriginalArtifactFile custody, string directoryPath)
    {
        _custody = custody;
        DirectoryPath = directoryPath;
        custody.DemandOriginalDirectoryUnchanged();
    }
    public string DirectoryPath { get; }

    internal SafeFileHandle RetainedHandle
    {
        get { DemandUnchanged(); return _custody.RetainedDirectoryHandle; }
    }
    public void DemandUnchanged()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_close is not null, this);
            _custody.DemandOriginalDirectoryUnchanged();
        }
    }
    public ValueTask DisposeAsync()
    {
        lock (_gate) return new(_close ??= _custody.DisposeAsync().AsTask());
    }
}
