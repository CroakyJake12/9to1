using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Games;

/// <summary>Bounded local project access. The engine owns its scenes, resources and
/// generated cache; Games owns the 9to1 manifest that identifies the project.</summary>
public sealed class LocalGodotProjectWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations, IGodotProjectFileRelocation, IGodotProjectSceneCopy, IGodotProjectAssetCopy, IGodotAttachedScriptReadOwner, IGodotProjectBootstrap, IGodotProjectManifestWriter, IGodotSourceWriteCapacity, IGodotLevelRuntimeInstaller, IGodotCsharpProjectScaffolder
{
    public const int MaximumSourceBytes = 2 * 1024 * 1024;
    // CreateSourceAsync writes UTF-8 without a BOM, so all existing capacity is text payload.
    long IGodotSourceWriteCapacity.MaximumSourceUtf8Bytes => MaximumSourceBytes;
    public const int MaximumFiles = 5000;
    public const int MaximumPreviewBytes = 16 * 1024 * 1024;
    public const int MaximumPreviewDimension = 8192;
    public const int MaximumPreviewPixels = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".gd", ".cs", ".cui", ".tscn", ".tres", ".godot", ".9to1game", ".gdshader", ".shader", ".glsl", ".json", ".cfg", ".ini", ".txt", ".md", ".csv", ".csproj", ".sln", ".gdextension" };
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".godot", ".git", ".svn", ".import", "node_modules", "bin", "obj", ".9to1" };
    // Every native Games tab participates so two editors cannot publish from the same old snapshot.
    private static readonly SemaphoreSlim Writes = new(1, 1);
    private readonly IGameProjectManifestPublisher _manifests;

    public LocalGodotProjectWorkspace() : this(new AtomicGameProjectManifestPublisher()) { }

    /// <summary>The publication seam is internal so a source-level test can prove the
    /// rollback of a partial new project. Production always uses the atomic writer.</summary>
    internal LocalGodotProjectWorkspace(IGameProjectManifestPublisher manifests)
    { _manifests = manifests; }

    public Task<GodotProjectSnapshot> OpenAsync(string selectedPath, CancellationToken token = default) => Task.Run(async () =>
    {
        // A folder, project.godot and project.9to1game all resolve to the same
        // canonical root, so both entry points share one project identity.
        var (root, engineProject) = await ResolveProjectEntryAsync(selectedPath, token).ConfigureAwait(false);
        DemandDirectory(root);
        var config = await ReadAsync(root, engineProject, token).ConfigureAwait(false);
        var (name, main) = GodotProjectSettings.ReadIdentity(config.Text, Path.GetFileName(root));
        List<GodotProjectFile> files = [];
        List<string> directories = [];
        // Iterative traversal already avoids call-stack growth. Do not omit valid
        // resources solely because their path has more than 32 components.
        var pending = new Stack<string>();
        pending.Push(root);
        var truncated = false;
        while (pending.Count > 0 && files.Count < MaximumFiles)
        {
            token.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            DemandDirectory(directory);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0
                    || entry.Name.StartsWith(".9to1-save-", StringComparison.Ordinal)) continue;
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    if (!IgnoredDirectories.Contains(entry.Name)
                        && !File.Exists(Path.Combine(entry.FullName, ".gdignore")))
                    {
                        pending.Push(entry.FullName);
                        if (directories.Count < 2000)
                            directories.Add(Path.GetRelativePath(root, entry.FullName)
                                .Replace(Path.DirectorySeparatorChar, '/'));
                    }
                    continue;
                }
                if (files.Count >= MaximumFiles) { truncated = true; break; }
                var relative = Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                var info = (FileInfo)entry;
                files.Add(new(relative, Classify(relative), info.Length, info.Length <= MaximumSourceBytes && TextExtensions.Contains(info.Extension)));
            }
        }
        truncated |= pending.Count > 0;
        // Godot 4 projects may configure run/main_scene as a persistent resource UID.
        // Resolve it against the indexed text scenes without starting the engine.
        main = await GodotMainSceneResolver.ResolveAsync(root, main, files, truncated, token).ConfigureAwait(false);
        return new GodotProjectSnapshot(root, name, main,
            files.OrderBy(x => x.Kind).ThenBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray(), truncated,
            directories.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
    }, token);

    public async Task<GodotSourceSnapshot> ReadAsync(string root, string relativePath, CancellationToken token = default)
    {
        var path = Resolve(root, relativePath);
        if (!TextExtensions.Contains(Path.GetExtension(path)))
            throw new InvalidDataException("This file type has no source-text editor in Games. Choose a supported UTF-8 text file.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumSourceBytes) throw new InvalidDataException("This source exceeds the current 2 MiB Games editor capacity.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1) throw new IOException("The file changed while it was being read. Refresh it.");
        return Decode(relativePath, bytes);
    }

    public async Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(text);
        // Reject invalid text before publishing anything to the project. In particular,
        // Decode must never discover binary content only after an atomic replacement.
        if (text.Contains('\0')) throw new InvalidDataException("Binary content cannot be saved as source text.");
        var bomBytes = expected.Utf8Bom ? 3 : 0;
        if (text.Length > MaximumSourceBytes - bomBytes || Utf8.GetByteCount(text) > MaximumSourceBytes - bomBytes)
            throw new InvalidDataException("This source exceeds the 2 MiB editor limit.");
        var bytes = Utf8.GetBytes(text);
        if (expected.Utf8Bom) bytes = [0xef, 0xbb, 0xbf, .. bytes];
        var replacement = Decode(expected.RelativePath, bytes);
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var path = Resolve(root, expected.RelativePath);
            var current = await ReadAsync(root, expected.RelativePath, token).ConfigureAwait(false);
            if (!string.Equals(current.Sha256, expected.Sha256, StringComparison.Ordinal))
                throw new IOException("This file changed on disk. Your draft is retained; reload or copy it before resolving the conflict.");
            var mode = !OperatingSystem.IsWindows() ? File.GetUnixFileMode(path) : (UnixFileMode?)null;
            temporary = Path.Combine(Path.GetDirectoryName(path)!, ".9to1-save-" + Guid.NewGuid().ToString("N"));
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            if (mode is { } retained && !OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, retained);
            // Recheck after writing the temporary file, immediately before the atomic publication.
            Resolve(root, expected.RelativePath);
            var beforePublish = await ReadAsync(root, expected.RelativePath, token).ConfigureAwait(false);
            if (beforePublish.Sha256 != expected.Sha256)
                throw new IOException("This file changed during saving. Your draft is retained and the disk version was preserved.");
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            temporary = null;
            return replacement;
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            finally { Writes.Release(); }
        }
    }

    private static readonly HashSet<string> CopyableAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".wav", ".ogg", ".mp3", ".glb" };
    public bool CanCopyAsset(GodotProjectFile file) => OperatingSystem.IsLinux()
        && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            is System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64
        && file.Kind == GodotFileKind.Asset && file.Bytes >= 0
        && CopyableAssetExtensions.Contains(Path.GetExtension(file.RelativePath));

    public IGodotProjectAssetCopySession OpenAssetCopy(string root, GodotProjectFile file, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!CanCopyAsset(file)) throw new InvalidDataException("Choose an eligible regular project asset.");
        var originalPath = Resolve(root, file.RelativePath);
        var directory = Path.GetDirectoryName(originalPath)!;
        var parent = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(directory, mutable: true);
        SafeFileHandle? source = null;
        try
        {
            source = LinuxOriginalDownloadPaths.OpenRead(parent, Path.GetFileName(originalPath));
            var stamp = LinuxOriginalDownloadPaths.ReadIdentity(source);
            if (!stamp.IsRegular || stamp.Links != 1 || stamp.Size != (ulong)file.Bytes)
                throw new IOException("The selected asset changed or is not a standalone regular file.");
            LinuxOriginalDownloadPaths.DemandPath(source, originalPath, directory: false);
            var session = new AssetCopySession(root, file, directory, originalPath, parent, source, stamp);
            source = null;
            return session;
        }
        catch { source?.Dispose(); parent.Dispose(); throw; }
    }

    private sealed class AssetCopySession(string root, GodotProjectFile file, string directory, string originalPath,
        SafeFileHandle parent, SafeFileHandle source, LinuxOriginalDownloadIdentity stamp) : IGodotProjectAssetCopySession
    {
        private bool _used, _disposed;

        public async Task<GodotProjectFile> CopyAsync(string newFileName, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_used) throw new InvalidOperationException("Open the selected asset again to create another copy.");
            _used = true;
            var oldName = Path.GetFileName(file.RelativePath);
            if (!LinuxOriginalDownloadPaths.IsSafeLeaf(newFileName)
                || !string.Equals(Path.GetExtension(oldName), Path.GetExtension(newFileName), StringComparison.OrdinalIgnoreCase)
                || string.Equals(newFileName, oldName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a different filename with the same extension in this folder.");
            var slash = file.RelativePath.LastIndexOf('/');
            var destination = (slash < 0 ? "" : file.RelativePath[..(slash + 1)]) + newFileName;
            Task Guard(CancellationToken checkToken)
            {
                checkToken.ThrowIfCancellationRequested();
                if (Resolve(root, file.RelativePath) != originalPath)
                    throw new IOException("The original project asset path changed.");
                LinuxOriginalDownloadPaths.DemandPath(parent, directory, directory: true);
                LinuxOriginalDownloadPaths.DemandPath(source, originalPath, directory: false);
                if (!stamp.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(source)))
                    throw new IOException("The original asset changed. Nothing was copied.");
                return Task.CompletedTask;
            }
            await Guard(token).ConfigureAwait(false);
            await using var input = new FileStream(source, FileAccess.Read, 65536, isAsync: false);
            var anchored = "/proc/self/fd/" + parent.DangerousGetHandle().ToInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var bytes = await PublishNewFileAsync(root, destination, input, file.Bytes, token, Guard, anchored).ConfigureAwait(false);
            return new(destination, GodotFileKind.Asset, bytes, false);
        }

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            source.Dispose();
            parent.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    public bool SupportsAttachedCsharpReadWitness => OperatingSystem.IsLinux()
        && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            is System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64;

    public IGodotAttachedScriptReadWitness RetainAttachedCsharpRead(string root, GodotProjectFile exactFile,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!SupportsAttachedCsharpReadWitness || exactFile.Kind != GodotFileKind.Script || !exactFile.CanEdit
            || !Path.GetExtension(exactFile.RelativePath).Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || GodotDiagnostics.SafeProjectRelativePath(exactFile.RelativePath) != exactFile.RelativePath)
            throw new InvalidDataException("Select a saved attached C# script in this local project.");
        _ = Resolve(root, "project.godot");
        var path = Resolve(root, exactFile.RelativePath);
        var directory = Path.GetDirectoryName(path)!;
        var parent = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(directory, mutable: false);
        SafeFileHandle? handle = null;
        try
        {
            handle = LinuxOriginalDownloadPaths.OpenRead(parent, Path.GetFileName(path));
            var identity = LinuxOriginalDownloadPaths.ReadIdentity(handle);
            // The registered row admits the exact path, not stale display size.
            // The live retained descriptor witnesses the saved file from here.
            if (!identity.IsRegular || identity.Links != 1 || identity.Size > 256UL * 1024)
                throw new IOException("The saved script is unavailable or too large to inspect here.");
            var retained = new AttachedCsharpReadWitness(parent, handle, path, directory, exactFile.RelativePath, identity);
            retained.DemandCurrent();
            return retained;
        }
        catch { handle?.Dispose(); parent.Dispose(); throw; }
    }

    private sealed class AttachedCsharpReadWitness(SafeFileHandle parent, SafeFileHandle handle,
        string path, string directory, string relative, LinuxOriginalDownloadIdentity identity) : IGodotAttachedScriptReadWitness
    {
        private bool _closed;
        public void DemandCurrent()
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            LinuxOriginalDownloadPaths.DemandPath(parent, directory, directory: true);
            LinuxOriginalDownloadPaths.DemandPath(handle, path, directory: false);
            if (!identity.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(handle)))
                throw new IOException("The saved attached script changed. Recheck its properties before changing the scene.");
        }

        public async Task<GodotSourceSnapshot> ReadSavedAsync(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            DemandCurrent();
            var bytes = new byte[checked((int)identity.Size)];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = await RandomAccess.ReadAsync(handle, bytes.AsMemory(offset), offset, token).ConfigureAwait(false);
                if (read <= 0) throw new IOException("The saved script ended during inspection.");
                offset += read;
            }
            DemandCurrent();
            return Decode(relative, bytes);
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            handle.Dispose();
            parent.Dispose();
        }
    }

    public async Task<GodotSourceSnapshot> CopySceneAsync(string root, GodotSourceSnapshot expected,
        string destinationRelativePath, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (GodotDiagnostics.SafeProjectRelativePath(expected.RelativePath) != expected.RelativePath
            || GodotDiagnostics.SafeProjectRelativePath(destinationRelativePath) != destinationRelativePath
            || !expected.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
            || !destinationRelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(expected.RelativePath), Path.GetDirectoryName(destinationRelativePath),
                StringComparison.Ordinal)
            || string.Equals(expected.RelativePath, destinationRelativePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a different .tscn name in the original scene's folder.");
        var original = await ReadAsync(root, expected.RelativePath, token).ConfigureAwait(false);
        if (original != expected) throw new IOException("The original scene changed. Reopen the saved scene before trying again.");
        var document = GodotSceneDocument.Parse(root, original.RelativePath, original.Text);
        var copy = Utf8.GetBytes(document.TextForSceneCopy());
        if (original.Utf8Bom) copy = [0xef, 0xbb, 0xbf, .. copy];
        var snapshot = Decode(destinationRelativePath, copy);
        await using var input = new MemoryStream(copy, writable: false);
        await PublishNewFileAsync(root, destinationRelativePath, input, copy.LongLength, token, async readToken =>
        {
            if (await ReadAsync(root, original.RelativePath, readToken).ConfigureAwait(false) != original)
                throw new IOException("The original scene changed while its copy was being prepared. Nothing was published.");
        }).ConfigureAwait(false);
        return snapshot;
    }

    public async Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relativePath, string text, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TextExtensions.Contains(Path.GetExtension(relativePath)))
            throw new InvalidDataException("Choose a supported source extension, such as .gd, .cs, .tscn or .tres.");
        if (text.Contains('\0')) throw new InvalidDataException("Binary content cannot be saved as source text.");
        if (text.Length > MaximumSourceBytes || Utf8.GetByteCount(text) > MaximumSourceBytes)
            throw new InvalidDataException("This source exceeds the 2 MiB editor limit.");
        var bytes = Utf8.GetBytes(text);
        var snapshot = Decode(relativePath, bytes);
        await using var input = new MemoryStream(bytes, writable: false);
        await PublishNewFileAsync(root, relativePath, input, bytes.LongLength, token).ConfigureAwait(false);
        return snapshot;
    }

    /// <summary>Publishes a new game project into an empty, user-selected folder:
    /// project.godot and its 9to1 manifest. The folder is re-checked while the
    /// shared writer is held, nothing is overwritten, and a failed manifest leaves
    /// no half-published project. The caller adds the initial scene afterwards
    /// through the ordinary additions, which now see a real project.</summary>
    public async Task<GodotSourceSnapshot> CreateProjectAsync(string selectedFolder, string projectName,
        string mainSceneRelativePath, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(selectedFolder) || !Path.IsPathFullyQualified(selectedFolder))
            throw new InvalidDataException("Choose an existing local folder for the new project.");
        if (string.IsNullOrWhiteSpace(projectName) || projectName.Length > 80
            || projectName.Any(character => char.IsControl(character) || character is '"' or '\\'))
            throw new InvalidDataException("Enter a project name without quotes, slashes or control characters.");
        if (GodotDiagnostics.SafeProjectRelativePath(mainSceneRelativePath) != mainSceneRelativePath
            || !mainSceneRelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The new project needs a project-contained .tscn main scene.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedFolder));
        DemandDirectory(root);
        // The engine paints its branded boot splash into the embedded viewport before
        // the main scene's first frame. A captured project still owns its own splash
        // identity, but the project Games creates is ours: keep the engine mark out of
        // the viewport and let the boot surface use the same neutral canvas colour as
        // the native workspace, so the hand-off to the scene is not a branded flash.
        var text = "config_version=5\n\n[application]\n\nconfig/name=\"" + projectName +
            "\"\nrun/main_scene=\"res://" + mainSceneRelativePath + "\"\nboot_splash/show_image=false" +
            "\nboot_splash/bg_color=Color(0.09, 0.09, 0.09, 1)\n";
        var bytes = Utf8.GetBytes(text);
        var manifest = Utf8.GetBytes(GameProjectManifest.Serialize(Guid.NewGuid().ToString("N"), projectName));
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            // Re-check emptiness under the same writer that publishes the files, so a
            // folder populated after the picker cannot be overwritten silently.
            if (Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidDataException("Choose an empty folder. Games creates project.godot and " +
                    GameProjectManifest.FileName + " without overwriting existing files.");
            token.ThrowIfCancellationRequested();
            temporary = Path.Combine(root, ".9to1-save-" + Guid.NewGuid().ToString("N"));
            await WriteDurableAsync(temporary, bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, Path.Combine(root, "project.godot"), overwrite: false);
            temporary = null;
            try
            {
                await _manifests.PublishAsync(root, GameProjectManifest.FileName, manifest, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A project without its manifest must not appear half created. Remove
                // only the files this operation wrote, and only while they still hold
                // exactly the bytes published above.
                Rollback(root, "project.godot", bytes);
                Rollback(root, GameProjectManifest.FileName, manifest);
                throw new InvalidOperationException("Games could not publish " + GameProjectManifest.FileName +
                    ". The new project files it had written were removed; nothing else in the folder was changed. " +
                    error.Message, error);
            }
            return Decode("project.godot", bytes);
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            finally { Writes.Release(); }
        }
    }

    /// <summary>Explicit conversion of an existing engine project. Only the 9to1
    /// manifest is published; project.godot is read and never modified. The
    /// conversion refuses an existing manifest instead of replacing it.</summary>
    public async Task<GodotProjectManifestSnapshot> CreateManifestAsync(string root, string projectName,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Open the existing project folder before making it a 9to1 game project.");
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DemandDirectory(project);
        if (!File.Exists(Path.Combine(project, GameProjectManifest.EngineFileName)))
            throw new InvalidDataException("This folder has no project.godot to identify. Open an existing game project first.");
        var existing = await GameProjectManifest.ReadAsync(project, token).ConfigureAwait(false);
        if (existing is not null || Directory.Exists(Path.Combine(project, GameProjectManifest.FileName)))
            throw new InvalidDataException("This project already has " + GameProjectManifest.FileName +
                ". Opening either file uses the same project; no conversion is needed.");
        // The engine project's own display identity wins. The manifest only adds
        // 9to1 identity beside it, so both entry points show the same name.
        var configuration = await ReadAsync(project, GameProjectManifest.EngineFileName, token).ConfigureAwait(false);
        var name = GodotProjectSettings.ReadIdentity(configuration.Text, Path.GetFileName(project)).Name;
        if (name.Length == 0 || name.Length > GameProjectManifest.MaximumNameCharacters
            || name.Any(character => char.IsControl(character)))
            name = SafeManifestName(projectName, Path.GetFileName(project));
        var identity = Guid.NewGuid().ToString("N");
        var bytes = Utf8.GetBytes(GameProjectManifest.Serialize(identity, name));
        await Writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Re-check immediately before publication. A manifest written while the
            // engine project was read is never replaced.
            if (File.Exists(Path.Combine(project, GameProjectManifest.FileName))
                || Directory.Exists(Path.Combine(project, GameProjectManifest.FileName)))
                throw new IOException("That project already has " + GameProjectManifest.FileName + ". Nothing was replaced.");
            token.ThrowIfCancellationRequested();
            await _manifests.PublishAsync(project, GameProjectManifest.FileName, bytes, token).ConfigureAwait(false);
        }
        finally { Writes.Release(); }
        return new GodotProjectManifestSnapshot(project, GameProjectManifest.FileName, identity, name,
            GameProjectManifest.EngineFileName);
    }

    /// <summary>Installs the trusted project-contained level runtime. The generated
    /// script is published only when absent, an existing identical script is reused,
    /// and a different script or a conflicting Level autoload is refused rather than
    /// replaced. project.godot is updated through the normal conflict-safe writer.</summary>
    public async Task<GodotLevelRuntimeSnapshot> EnsureLevelRuntimeAsync(string root, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Open a local game project before setting up the level runtime.");
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DemandDirectory(project);
        if (!File.Exists(Path.Combine(project, GameProjectManifest.EngineFileName)))
            throw new InvalidDataException("This folder has no project.godot to receive the level runtime.");

        // Resolve the autoload change before publishing anything. A project that
        // already uses Level for another script is a conflict, and a failed check
        // must leave no generated files behind.
        var configuration = await ReadAsync(project, GameProjectManifest.EngineFileName, token).ConfigureAwait(false);
        var updated = GodotLevelRuntimeScript.EnsureAutoload(configuration.Text);
        var projectUpdated = !string.Equals(updated, configuration.Text, StringComparison.Ordinal);

        // Folder creation uses the same relative-path and link checks as every other
        // project write. Existing folders are reused so a second setup is idempotent.
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(Path.Combine(project, "addons")))
            await CreateDirectoryAsync(project, "addons", token).ConfigureAwait(false);
        if (!Directory.Exists(Path.Combine(project, GodotLevelRuntimeScript.Directory)))
            await CreateDirectoryAsync(project, GodotLevelRuntimeScript.Directory, token).ConfigureAwait(false);

        var scriptPath = Path.Combine(project, GodotLevelRuntimeScript.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var scriptCreated = false;
        var scriptUpdated = false;
        if (!File.Exists(scriptPath))
        {
            token.ThrowIfCancellationRequested();
            await CreateSourceAsync(project, GodotLevelRuntimeScript.RelativePath,
                GodotLevelRuntimeScript.Text, token).ConfigureAwait(false);
            scriptCreated = true;
        }
        else
        {
            var existing = await ReadAsync(project, GodotLevelRuntimeScript.RelativePath, token).ConfigureAwait(false);
            if (string.Equals(existing.Text, GodotLevelRuntimeScript.LegacyText, StringComparison.Ordinal)
                || string.Equals(existing.Text, GodotLevelRuntimeScript.PreviousText, StringComparison.Ordinal))
            {
                // This is exactly a runtime an earlier Games build wrote, not an
                // owner-authored script. Upgrade only that byte-identical copy
                // so existing projects receive the corrected identifiers and the
                // mesh-override handling without overwriting owner edits.
                token.ThrowIfCancellationRequested();
                await SaveAsync(project, existing, GodotLevelRuntimeScript.Text, token).ConfigureAwait(false);
                scriptUpdated = true;
            }
            else if (!string.Equals(existing.Text, GodotLevelRuntimeScript.Text, StringComparison.Ordinal))
            {
                throw new InvalidDataException("This project already has a different " +
                    GodotLevelRuntimeScript.RelativePath + ". Review it; Games did not overwrite it.");
            }
        }

        if (projectUpdated)
        {
            token.ThrowIfCancellationRequested();
            await SaveAsync(project, configuration, updated, token).ConfigureAwait(false);
        }
        return new GodotLevelRuntimeSnapshot(project, GodotLevelRuntimeScript.RelativePath,
            scriptCreated, projectUpdated, scriptUpdated);
    }

    /// <summary>Adds the C# project file and project.godot assembly name that a
    /// C# gameplay script needs before the engine can load it. This is an
    /// addition, not a conversion: an existing C# project file is reused, a
    /// declared assembly name wins, and a different declared name is reported
    /// rather than replaced. A failed project update removes the project file
    /// this operation just published, so a half-scaffolded project is not left
    /// looking runnable.</summary>
    public async Task<GodotCsharpProjectSnapshot> EnsureCsharpProjectAsync(string root, string sdkVersion,
        string targetFramework, string? projectName = null, CancellationToken token = default)
    {
        if (!GamesCsharpProjectScaffold.IsSdkVersion(sdkVersion))
            throw new InvalidDataException("Adding a C# project file needs the exact game engine SDK version. " +
                "No project file was written.");
        if (!GamesCsharpProjectScaffold.IsTargetFramework(targetFramework))
            throw new InvalidDataException("Adding a C# project file needs the installed .NET target framework. " +
                "No project file was written.");
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Open a local game project before adding its C# project file.");
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DemandDirectory(project);
        if (!File.Exists(Path.Combine(project, GameProjectManifest.EngineFileName)))
            throw new InvalidDataException("This folder has no project.godot to receive the C# project file.");

        var configuration = await ReadAsync(project, GameProjectManifest.EngineFileName, token).ConfigureAwait(false);
        var declared = GamesCsharpProjectScaffold.FindAssemblyName(configuration.Text);
        if (declared is not null && !GamesCsharpProjectScaffold.IsAssemblyName(declared))
            throw new InvalidDataException("project.godot declares a C# assembly name Games cannot build. " +
                "Review it; Games did not change it.");
        var identity = GodotProjectSettings.ReadIdentity(configuration.Text, Path.GetFileName(project)).Name;
        var assembly = declared ?? GamesCsharpProjectScaffold.AssemblyName(
            identity.Length > 0 ? identity : projectName ?? Path.GetFileName(project));
        // A project that already declares its assembly name keeps project.godot
        // byte-for-byte; only the missing project file is added beside it.
        var updated = GamesCsharpProjectScaffold.EnsureDotnetSection(configuration.Text, assembly);
        var projectUpdated = !string.Equals(updated, configuration.Text, StringComparison.Ordinal);
        var relative = assembly + GamesCsharpGameplay.ProjectExtension;
        var text = GamesCsharpProjectScaffold.ProjectFileText(sdkVersion, targetFramework, assembly);

        // An existing project file, including one a previous Games pass added,
        // is reused instead of adding a second one under another name.
        var created = false;
        var existing = await FindCsharpProjectFileAsync(project, token).ConfigureAwait(false);
        if (existing is null)
        {
            token.ThrowIfCancellationRequested();
            await CreateSourceAsync(project, relative, text, token).ConfigureAwait(false);
            created = true;
        }
        else relative = existing;

        if (projectUpdated)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await SaveAsync(project, configuration, updated, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Remove only this operation's own project file, and only while it
                // still holds exactly the bytes published above.
                if (created)
                {
                    try
                    {
                        var path = Resolve(project, relative);
                        if (File.Exists(path) && string.Equals(File.ReadAllText(path), text, StringComparison.Ordinal))
                            File.Delete(path);
                    }
                    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                }
                throw new InvalidOperationException("Games could not add the C# assembly name to project.godot. " +
                    (created ? "The C# project file it had written was removed; " : "") +
                    "nothing else in the project was changed. " + error.Message, error);
            }
        }
        return new GodotCsharpProjectSnapshot(project, relative, assembly, created, projectUpdated);
    }

    /// <summary>The project file already in the project root, if any. Only the
    /// root is inspected, because that is the one C# project file Games adds.</summary>
    private static Task<string?> FindCsharpProjectFileAsync(string project, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        List<string> found = [];
        try
        {
            foreach (var path in Directory.EnumerateFiles(project, "*", SearchOption.TopDirectoryOnly))
            {
                if (found.Count == 8) break;
                if (GamesCsharpGameplay.IsProjectFile(Path.GetFileName(path)))
                    found.Add(Path.GetFileName(path));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found.Count == 0 ? null : found[0];
    }, token);

    private static string SafeManifestName(string projectName, string fallback)
    {
        var name = Clean(projectName);
        return name.Length > 0 ? name : Clean(fallback) is { Length: > 0 } cleaned ? cleaned : "Game";
    }

    private static string Clean(string? value)
    {
        var name = new string((value ?? "").Where(character => !char.IsControl(character)).ToArray()).Trim();
        return name.Length <= GameProjectManifest.MaximumNameCharacters
            ? name : name[..GameProjectManifest.MaximumNameCharacters].TrimEnd();
    }

    private static async Task<(string Root, string EngineProject)> ResolveProjectEntryAsync(string selectedPath,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(selectedPath) || !Path.IsPathFullyQualified(selectedPath))
            throw new InvalidDataException("Choose an existing game project folder, project.godot or " +
                GameProjectManifest.FileName + " file.");
        var fullPath = Path.GetFullPath(selectedPath);
        if (File.Exists(fullPath))
        {
            var fileName = Path.GetFileName(fullPath);
            if (string.Equals(fileName, GameProjectManifest.EngineFileName, StringComparison.Ordinal))
                return (Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fullPath)!),
                    GameProjectManifest.EngineFileName);
            if (!string.Equals(fileName, GameProjectManifest.FileName, StringComparison.Ordinal))
                throw new InvalidDataException("Choose a game project folder, project.godot or " +
                    GameProjectManifest.FileName + ".");
            var root = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fullPath)!);
            DemandDirectory(root);
            var manifest = await GameProjectManifest.ReadAsync(root, token).ConfigureAwait(false)
                ?? throw new IOException("The selected " + GameProjectManifest.FileName +
                    " disappeared before it could be opened.");
            return (root, DemandEngineEntry(root, manifest));
        }
        var directory = Path.TrimEndingDirectorySeparator(fullPath);
        DemandDirectory(directory);
        // A folder's manifest, when present, names the engine entry point. Reading
        // it here keeps the folder and the manifest entry point on the same project
        // and rejects a malformed manifest instead of ignoring it.
        var document = await GameProjectManifest.ReadAsync(directory, token).ConfigureAwait(false);
        if (document is not null) return (directory, DemandEngineEntry(directory, document));
        if (File.Exists(Path.Combine(directory, GameProjectManifest.EngineFileName)))
            return (directory, GameProjectManifest.EngineFileName);
        throw new InvalidDataException("This folder has no game project. Choose a folder that contains " +
            GameProjectManifest.EngineFileName + " or " + GameProjectManifest.FileName + ".");
    }

    /// <summary>Resolves the manifest's relative engine entry point inside the
    /// admitted root. The file must exist, must not leave the root and must not be
    /// a link, so a manifest cannot redirect Games to another project.</summary>
    private static string DemandEngineEntry(string root, GameProjectManifestDocument manifest)
    {
        var parent = Path.TrimEndingDirectorySeparator(root);
        foreach (var part in manifest.EngineProject.Split('/')[..^1])
        {
            parent = Path.Combine(parent, part);
            DemandDirectory(parent);
        }
        var engine = Path.Combine(parent, manifest.EngineProject.Split('/')[^1]);
        if (!File.Exists(engine))
            throw new InvalidDataException("This 9to1 game project manifest points at " + manifest.EngineProject +
                ", which is missing. Restore it or open the engine project directly.");
        if ((File.GetAttributes(engine) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Games cannot open a linked engine project file. Choose a regular file inside the project.");
        return manifest.EngineProject;
    }

    private static async Task WriteDurableAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var output = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 65536,
            Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
            PreallocationSize = bytes.LongLength
        });
        await output.WriteAsync(bytes, token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static void Rollback(string root, string relativePath, byte[] published)
    {
        var path = Path.Combine(root, relativePath);
        try
        {
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(published)) return;
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The failed publication already reports the problem. A file that could
            // not be removed stays visible and is never treated as a complete project.
        }
    }

    public async Task CreateDirectoryAsync(string root, string relativePath, CancellationToken token = default)
    {
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var destination = ResolveNewPath(root, relativePath);
            temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".9to1-save-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            ResolveNewPath(root, relativePath);
            token.ThrowIfCancellationRequested();
            Directory.Move(temporary, destination);
            temporary = null;
        }
        finally
        {
            try { if (temporary is not null) Directory.Delete(temporary); }
            finally { Writes.Release(); }
        }
    }

    public async Task<IReadOnlyList<string>> FindReferencesAsync(string root, string relativePath,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        await Writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var source = Resolve(root, relativePath);
            var sourceIsDirectory = (File.GetAttributes(source) & FileAttributes.Directory) != 0;
            var normalized = relativePath.Replace('\\', '/');
            var references = new List<string>();
            var pending = new Stack<string>();
            pending.Push(Path.GetFullPath(root));
            var inspected = 0;
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                // A folder carries its own files, but saved text inside it still names
                // the old res:// path. Those references break after the move too, so
                // they are reported instead of moving the folder silently.
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0
                        || entry.Name.StartsWith(".9to1-save-", StringComparison.Ordinal)) continue;
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (!IgnoredDirectories.Contains(entry.Name)
                            && !File.Exists(Path.Combine(entry.FullName, ".gdignore")))
                            pending.Push(entry.FullName);
                        continue;
                    }
                    if (!TextExtensions.Contains(entry.Extension)
                        || entry is not FileInfo { Length: <= MaximumSourceBytes }) continue;
                    if (++inspected > MaximumFiles)
                        throw new IOException("This project is too large to check every saved reference in Games. Rename or move the file in the engine.");
                    var relative = Path.GetRelativePath(Path.GetFullPath(root), entry.FullName)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (!sourceIsDirectory && string.Equals(relative, normalized, StringComparison.Ordinal))
                        continue;
                    string text;
                    try
                    {
                        await using var stream = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        if (stream.Length > MaximumSourceBytes) continue;
                        var bytes = new byte[checked((int)stream.Length)];
                        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                        text = Utf8.GetString(bytes);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        throw new IOException("Games could not check " + relative +
                            " for saved references. Close the engine, refresh the project and try again.", error);
                    }
                    if (text.Contains('\0')) continue;
                    if (NamesPath(text, normalized, sourceIsDirectory))
                    {
                        references.Add(relative);
                        if (references.Count >= 40) return references;
                    }
                }
            }
            return references;
        }
        finally { Writes.Release(); }
    }

    public async Task<GodotProjectFileRelocation> MoveAsync(string root, string relativePath,
        string destinationRelativePath, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(destinationRelativePath);
        await Writes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Recheck the project identity and both endpoints under the same writer that
            // publishes changes, so a stale selection never moves a different file.
            if (!File.Exists(Resolve(root, "project.godot")))
                throw new IOException("The selected folder no longer contains project.godot. Refresh the project before relocating content.");
            var source = Resolve(root, relativePath);
            var destination = ResolveNewPath(root, destinationRelativePath);
            var sourceIsDirectory = (File.GetAttributes(source) & FileAttributes.Directory) != 0;
            // The engine and 9to1 open the project through these two files. Moving or
            // renaming either of them leaves a project that can no longer be reopened,
            // so the relocation is refused before anything changes.
            if (IsProjectEntryPoint(relativePath) || IsProjectEntryPoint(destinationRelativePath))
                throw new InvalidDataException("Games cannot rename or move " +
                    (IsProjectEntryPoint(relativePath) ? relativePath.Replace('\\', '/') : destinationRelativePath.Replace('\\', '/')) +
                    " because the engine and 9to1 open the project through that file. Relocate other project content.");
            if (sourceIsDirectory && IsWithin(source, destination))
                throw new InvalidDataException("A folder cannot be moved inside itself. Choose a destination outside " +
                    relativePath.Replace('\\', '/') + ".");
            token.ThrowIfCancellationRequested();
            try
            {
                if (sourceIsDirectory) Directory.Move(source, destination);
                else File.Move(source, destination, overwrite: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException("The rename or move did not complete; existing content was preserved. " +
                    error.Message, error);
            }
            var moved = Path.GetRelativePath(Path.GetFullPath(root), destination)
                .Replace(Path.DirectorySeparatorChar, '/');
            return new(relativePath.Replace('\\', '/'), moved);
        }
        finally { Writes.Release(); }
    }

    /// <summary>The two files through which the same project is opened. Neither can
    /// be renamed or moved without leaving a project that cannot be reopened, so
    /// the relocation is refused rather than breaking the canonical root.</summary>
    private static bool IsProjectEntryPoint(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        return string.Equals(normalized, "project.godot", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "project.9to1game", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when saved project text names the path or, for a folder, a path
    /// inside it. Generated engine files keep UIDs, so an unreferenced rename still
    /// warns the owner rather than rewriting their files.</summary>
    private static bool NamesPath(string text, string relative, bool directory)
    {
        if (text.Contains("res://" + relative, StringComparison.Ordinal)) return true;
        if (text.Contains("\"" + relative + "\"", StringComparison.Ordinal)) return true;
        if (!directory) return false;
        return text.Contains("res://" + relative + "/", StringComparison.Ordinal)
            || text.Contains("\"" + relative + "/", StringComparison.Ordinal);
    }

    /// <summary>True when child is the same as, or contained by, parent. Both paths
    /// are already fully resolved inside the admitted project.</summary>
    private static bool IsWithin(string parent, string child)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(child));
        return relative == "." || !Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal);
    }

    public async Task<GodotProjectFile> ImportAssetAsync(string root, string sourcePath, string relativePath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        sourcePath = DemandUnlinkedFile(sourcePath);
        await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        // The asset is copied in fixed-size buffers, not decoded or loaded into memory.
        // Its admitted length is an integrity boundary, not a product size quota.
        var length = await PublishNewFileAsync(root, relativePath, input, input.Length, token).ConfigureAwait(false);
        return new GodotProjectFile(relativePath, Classify(relativePath), length,
            length <= MaximumSourceBytes && TextExtensions.Contains(Path.GetExtension(relativePath)));
    }

    public async Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relativePath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var path = Resolve(root, relativePath);
        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp",
            _ => throw new InvalidDataException("Games previews currently support PNG, JPEG and WebP.")
        };
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length > MaximumPreviewBytes)
            throw new InvalidDataException("This image exceeds the current 16 MiB Games preview capacity.");
        var bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (input.ReadByte() != -1) throw new IOException("The image changed while it was being read. Refresh it.");
        var (width, height) = ReadImageDimensions(bytes, mime);
        if (width <= 0 || height <= 0 || width > MaximumPreviewDimension || height > MaximumPreviewDimension
            || (long)width * height > MaximumPreviewPixels)
            throw new InvalidDataException("This image exceeds the current Games preview capacity of an 8192-pixel edge or 16 megapixels.");
        return new GodotAssetPreview(relativePath, mime, bytes, width, height);
    }

    // Additions are published only after a complete exact-length copy and final path revalidation.
    // File.Move without overwrite preserves a destination created by another application meanwhile.
    private static async Task<long> PublishNewFileAsync(string root, string relativePath, Stream input,
        long expectedLength, CancellationToken token, Func<CancellationToken, Task>? validateInput = null, string? retainedFolder = null)
    {
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var destination = ResolveNewPath(root, relativePath);
            if (retainedFolder is not null) destination = Path.Combine(retainedFolder, Path.GetFileName(destination));
            var stagedName = Path.Combine(Path.GetDirectoryName(destination)!, ".9to1-save-" + Guid.NewGuid().ToString("N"));
            long length = 0;
            token.ThrowIfCancellationRequested();
            if (input.Length != expectedLength)
                throw new IOException("The input length changed before copying. Nothing was published; retry with the current file.");
            // On supported filesystems reserve the actual admitted size before copying;
            // on others the filesystem still enforces capacity as writes occur.
            // The destination is never exposed until the complete copy is durable.
            await using (var output = new FileStream(stagedName, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
                PreallocationSize = expectedLength
            }))
            {
                temporary = stagedName; // Only delete a temporary name this operation successfully opened.
                var buffer = new byte[65536];
                int read;
                while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    if (read > expectedLength - length)
                        throw new IOException("The input grew during copying. Nothing was published; retry with the current file.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    length += read;
                }
                if (length != expectedLength || input.Length != expectedLength)
                    throw new IOException("The input length changed during copying. Nothing was published; retry with the current file.");
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            if (validateInput is not null) await validateInput(token).ConfigureAwait(false);
            ResolveNewPath(root, relativePath);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            temporary = null;
            return length;
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            finally { Writes.Release(); }
        }
    }

    private static string ResolveNewPath(string root, string relativePath)
    {
        // Every operation targets an existing admitted project, never an arbitrary directory.
        var project = Resolve(root, "project.godot");
        if (!File.Exists(project)) throw new IOException("The selected folder no longer contains project.godot.");
        var parts = ValidateRelativePath(relativePath);
        var parent = Path.GetFullPath(root);
        foreach (var part in parts[..^1])
        {
            parent = Path.Combine(parent, part);
            DemandDirectory(parent);
            DemandNotGodotIgnored(parent);
        }
        var destination = Path.Combine(parent, parts[^1]);
        try
        {
            _ = File.GetAttributes(destination);
        }
        catch (FileNotFoundException) { return destination; }
        catch (DirectoryNotFoundException) { throw new IOException("Create the parent folder before adding a file here."); }
        throw new IOException("That project path already exists. Choose another name; existing files and folders were preserved.");
    }

    private static string DemandUnlinkedFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !Path.IsPathFullyQualified(sourcePath))
            throw new InvalidDataException("Choose an existing local asset file.");
        var fullPath = Path.GetFullPath(sourcePath);
        var attributes = File.GetAttributes(fullPath);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Choose a regular asset file, not a folder or symbolic link.");
        for (var parent = Path.GetDirectoryName(fullPath); parent is not null; parent = Path.GetDirectoryName(parent))
            DemandDirectory(parent);
        return fullPath;
    }

    private static string[] ValidateRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains('\\'))
            throw new InvalidDataException("A project file must have a relative path inside the selected project.");
        var parts = relativePath.Split('/');
        if (parts.Any(x => x is "" or "." or ".." || IgnoredDirectories.Contains(x)
            || x.StartsWith(".9to1-save-", StringComparison.Ordinal) || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || x.Any(c => c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|')
            || x.EndsWith(' ') || x.EndsWith('.') || IsDeviceName(x)))
            throw new InvalidDataException("Choose a valid relative project path outside generated or linked folders.");
        return parts;
    }

    private static bool IsDeviceName(string name)
    {
        var stem = name.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(stem[3]));
    }

    // Header dimensions bound native decoder allocation. Full image validation remains the decoder's job.
    // PNG: https://www.w3.org/TR/png/#11IHDR
    // WebP: https://developers.google.com/speed/webp/docs/riff_container
    private static (int Width, int Height) ReadImageDimensions(ReadOnlySpan<byte> bytes, string mime)
    {
        if (mime == "image/png" && bytes.Length >= 33
            && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            && BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) == 13 && bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
            return (Dimension(BinaryPrimitives.ReadUInt32BigEndian(bytes[16..])), Dimension(BinaryPrimitives.ReadUInt32BigEndian(bytes[20..])));
        if (mime == "image/jpeg" && bytes.Length >= 4 && bytes[0] == 0xff && bytes[1] == 0xd8)
        {
            var offset = 2;
            while (offset < bytes.Length)
            {
                if (bytes[offset++] != 0xff) break;
                while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
                if (offset >= bytes.Length) break;
                var marker = bytes[offset++];
                if (marker is 0xda or 0xd9) break;
                if (marker is 0x01 or >= 0xd0 and <= 0xd7) continue;
                if (offset + 2 > bytes.Length) break;
                var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
                if (length < 2 || length > bytes.Length - offset) break;
                if (marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc) && length >= 8)
                    return (BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
                offset += length;
            }
        }
        if (mime == "image/webp" && bytes.Length >= 20 && bytes[..4].SequenceEqual("RIFF"u8)
            && bytes.Slice(8, 4).SequenceEqual("WEBP"u8) && BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) == bytes.Length - 8)
        {
            (int Width, int Height)? canvas = null;
            var offset = 12;
            for (var chunks = 0; chunks < 1024 && offset + 8 <= bytes.Length; chunks++)
            {
                var kind = bytes.Slice(offset, 4);
                var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
                if (length > bytes.Length - offset - 8) break;
                var payload = bytes.Slice(offset + 8, (int)length);
                if (kind.SequenceEqual("VP8X"u8) && length == 10)
                {
                    if (canvas is not null || (payload[0] & 0x02) != 0) break;
                    canvas = (1 + UInt24(payload[4..]), 1 + UInt24(payload[7..]));
                }
                else
                {
                    (int Width, int Height)? encoded = null;
                    if (kind.SequenceEqual("VP8L"u8) && length >= 5 && payload[0] == 0x2f)
                    {
                        var bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
                        encoded = ((int)(bits & 0x3fff) + 1, (int)((bits >> 14) & 0x3fff) + 1);
                    }
                    if (kind.SequenceEqual("VP8 "u8) && length >= 10 && payload.Slice(3, 3).SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                        encoded = (BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]) & 0x3fff,
                            BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]) & 0x3fff);
                    if (encoded is { } dimensions)
                    {
                        if (canvas is { } declared && declared != dimensions) break;
                        return dimensions;
                    }
                }
                offset += checked(8 + (int)length + (int)(length & 1));
            }
        }
        throw new InvalidDataException("Games could not preview this image because its header is unsupported or invalid.");
    }

    private static int Dimension(uint value) => value <= int.MaxValue ? (int)value : int.MaxValue;
    private static int UInt24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

    internal static string Resolve(string root, string relativePath)
    {
        if (!Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath) || relativePath.Contains('\\'))
            throw new InvalidDataException("A project file must have a relative path inside the selected project.");
        DemandDirectory(root);
        var parts = relativePath.Split('/');
        if (parts.Any(x => x is "" or "." or ".." || IgnoredDirectories.Contains(x)
            || x.StartsWith(".9to1-save-", StringComparison.Ordinal)))
            throw new InvalidDataException("Generated, temporary, linked or escaping project paths are not source editor inputs.");
        var path = Path.GetFullPath(root);
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Games cannot read or edit linked project files. Choose a regular file inside the selected project.");
            if ((attributes & FileAttributes.Directory) != 0)
                DemandNotGodotIgnored(path);
        }
        return path;
    }

    // A nested .gdignore excludes the entire subtree from Godot's resource tree.
    // Apply the same rule to direct file operations, including the final save/import
    // recheck, so an old selection cannot silently publish into an excluded folder.
    private static void DemandNotGodotIgnored(string directory)
    {
        if (File.Exists(Path.Combine(directory, ".gdignore")))
            throw new IOException("The game engine ignores this project folder (.gdignore). Choose a visible folder or remove the marker outside Games before refreshing.");
    }

    private static void DemandDirectory(string path)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The selected project folder is missing or is a symbolic link.");
    }
    private static GodotSourceSnapshot Decode(string relativePath, byte[] bytes)
    {
        var bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf });
        var text = Utf8.GetString(bytes.AsSpan(bom ? 3 : 0));
        if (text.Contains('\0')) throw new InvalidDataException("Binary content cannot be edited as source text.");
        return new(relativePath, text, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bom);
    }
    private static GodotFileKind Classify(string relative) => Path.GetExtension(relative).ToLowerInvariant() switch
    {
        ".gd" or ".cs" or ".gdshader" or ".shader" or ".glsl" => GodotFileKind.Script,
        ".tscn" or ".scn" => GodotFileKind.Scene,
        ".tres" or ".res" or ".cui" => GodotFileKind.Resource,
        ".godot" or ".9to1game" or ".csproj" or ".sln" => GodotFileKind.Project,
        _ => GodotFileKind.Asset
    };
}

/// <summary>Publishes manifest bytes without replacing an existing file. The
/// caller holds the shared project writer, so this is the only publication.</summary>
internal interface IGameProjectManifestPublisher
{
    Task PublishAsync(string root, string relativePath, byte[] bytes, CancellationToken token);
}

/// <summary>Writes a temporary sibling, flushes it durably, then moves it into
/// place without overwrite. A failed publication leaves no partial manifest.</summary>
internal sealed class AtomicGameProjectManifestPublisher : IGameProjectManifestPublisher
{
    public async Task PublishAsync(string root, string relativePath, byte[] bytes, CancellationToken token)
    {
        var destination = Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), relativePath);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".9to1-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var output = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
                PreallocationSize = bytes.LongLength
            }))
            {
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            temporary = "";
        }
        finally
        {
            if (temporary.Length > 0)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
