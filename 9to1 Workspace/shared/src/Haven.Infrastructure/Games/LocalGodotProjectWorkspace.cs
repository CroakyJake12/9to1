using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>Bounded local Godot source access. Godot owns its scenes, resources and generated cache.</summary>
public sealed class LocalGodotProjectWorkspace : IGodotProjectWorkspace, IGodotProjectFileOperations, IGodotProjectBootstrap, IGodotSourceWriteCapacity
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
    { ".gd", ".cs", ".tscn", ".tres", ".godot", ".gdshader", ".shader", ".glsl", ".json", ".cfg", ".ini", ".txt", ".md", ".csv", ".csproj", ".sln", ".gdextension" };
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".godot", ".git", ".svn", ".import", "node_modules", "bin", "obj", ".9to1" };
    // Every native Games tab participates so two editors cannot publish from the same old snapshot.
    private static readonly SemaphoreSlim Writes = new(1, 1);

    public Task<GodotProjectSnapshot> OpenAsync(string selectedPath, CancellationToken token = default) => Task.Run(async () =>
    {
        if (string.IsNullOrWhiteSpace(selectedPath) || !Path.IsPathFullyQualified(selectedPath))
            throw new InvalidDataException("Choose an existing local project folder or project.godot file.");
        var root = File.Exists(selectedPath) && Path.GetFileName(selectedPath) == "project.godot"
            ? Path.GetDirectoryName(Path.GetFullPath(selectedPath))! : Path.GetFullPath(selectedPath);
        root = Path.TrimEndingDirectorySeparator(root);
        DemandDirectory(root);
        var config = await ReadAsync(root, "project.godot", token).ConfigureAwait(false);
        var (name, main) = GodotProjectSettings.ReadIdentity(config.Text, Path.GetFileName(root));
        List<GodotProjectFile> files = [];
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
            files.OrderBy(x => x.Kind).ThenBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray(), truncated);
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

    /// <summary>Publishes only project.godot inside an empty, user-selected folder.
    /// The folder is re-checked while the shared writer is held, and the new file is
    /// moved into place without overwrite. The caller adds the initial scene
    /// afterwards through the ordinary additions, which now see a real project.</summary>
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
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            // Re-check emptiness under the same writer that publishes the file, so a
            // folder populated after the picker cannot be overwritten silently.
            if (Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidDataException("Choose an empty folder. Games creates project.godot without overwriting existing files.");
            token.ThrowIfCancellationRequested();
            temporary = Path.Combine(root, ".9to1-save-" + Guid.NewGuid().ToString("N"));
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
            File.Move(temporary, Path.Combine(root, "project.godot"), overwrite: false);
            temporary = null;
            return Decode("project.godot", bytes);
        }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            finally { Writes.Release(); }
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
        long expectedLength, CancellationToken token)
    {
        await Writes.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var destination = ResolveNewPath(root, relativePath);
            temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".9to1-save-" + Guid.NewGuid().ToString("N"));
            long length = 0;
            token.ThrowIfCancellationRequested();
            if (input.Length != expectedLength)
                throw new IOException("The input length changed before copying. Nothing was published; retry with the current file.");
            // On supported filesystems reserve the actual admitted size before copying;
            // on others the filesystem still enforces capacity as writes occur.
            // The destination is never exposed until the complete copy is durable.
            await using (var output = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
                PreallocationSize = expectedLength
            }))
            {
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
            throw new IOException("Godot ignores this project folder (.gdignore). Choose a visible folder or remove the marker outside Games before refreshing.");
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
        ".tres" or ".res" => GodotFileKind.Resource,
        ".godot" or ".csproj" or ".sln" => GodotFileKind.Project,
        _ => GodotFileKind.Asset
    };
}
