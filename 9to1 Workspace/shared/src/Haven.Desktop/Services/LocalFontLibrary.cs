using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using CakeOS.Cui.Themes.Fonts;

namespace Haven.Desktop.Services;

/// <summary>One 9to1-added font file validated and stored for the active profile.</summary>
public sealed record LocalFontRecord(
    string FamilyName,
    string Basename,
    string StoredFileName,
    string Sha256,
    long SizeBytes,
    FontStyle Style,
    FontWeight Weight,
    FontStretch Stretch,
    IReadOnlyList<string> Aliases);

/// <summary>Result of an explicit user font import; no path is exposed.</summary>
public sealed record LocalFontImportResult(LocalFontRecord Font, bool AlreadyPresent);

/// <summary>A preserved, non-fatal problem found while reading the private font store.</summary>
public sealed record LocalFontStoreProblem(string FileName, string Message);

/// <summary>
/// Host-side private storage for fonts explicitly selected by the user for 9to1.
/// It writes only inside the profile-local directory supplied by integration, never
/// to OS font directories, and registers the files in-process for that profile only.
/// </summary>
public sealed class LocalFontLibrary : IDisposable, IAsyncDisposable
{
    public const int ManifestSchemaVersion = 1;
    public const int MaximumManifestBytes = 1024 * 1024;
    private const string ManifestFileName = "library.json";
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        MaxDepth = 8
    };

    private readonly string _profileId;
    private readonly Func<CancellationToken, Task<bool>> _admit;
    private readonly string _directory;
    private readonly string _manifestPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private byte[]? _loadedManifest;
    private bool _loaded;
    private bool _disposed;
    private bool _writable;
    private List<LocalFontRecord> _records = [];
    private List<LocalFontStoreProblem> _problems = [];
    private CuiFontProfileRegistration? _registration;

    /// <summary>
    /// <paramref name="privateDirectory"/> is the explicit profile-local private
    /// directory owned by this integration (for example, profile data/Fonts). The
    /// service creates it with user-only permissions when absent and keeps its
    /// manifest and content-addressed font files there.
    /// </summary>
    internal LocalFontLibrary(string profileId, string privateDirectory, Func<CancellationToken, Task<bool>> admit)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 256 ||
            profileId.Any(char.IsControl))
        {
            throw new ArgumentException("A non-empty printable profile id is required.", nameof(profileId));
        }
        if (string.IsNullOrWhiteSpace(privateDirectory) || !Path.IsPathFullyQualified(privateDirectory))
            throw new ArgumentException("A profile-local private font directory is required.", nameof(privateDirectory));

        _profileId = profileId;
        _admit = admit ?? throw new ArgumentNullException(nameof(admit));
        try
        {
            _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(privateDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException("The private font directory path is invalid.", nameof(privateDirectory), ex);
        }
        _manifestPath = Path.Combine(_directory, ManifestFileName);
    }

    public string ProfileId => _profileId;

    /// <summary>The explicit private directory used by this library. Never persisted in UI.</summary>
    public string StorageDirectory => _directory;

    public bool IsLoaded
    {
        get
        {
            lock (_sync) return _loaded && !_disposed;
        }
    }

    public bool CanImport
    {
        get { lock (_sync) return _loaded && _writable && !_disposed; }
    }

    public IReadOnlyList<LocalFontRecord> Fonts
    {
        get
        {
            lock (_sync) return _records.ToArray();
        }
    }

    public IReadOnlyList<LocalFontStoreProblem> Problems
    {
        get
        {
            lock (_sync) return _problems.ToArray();
        }
    }

    /// <summary>
    /// Reads the versioned manifest and its own stored font files, revalidates
    /// every byte and conflict, and registers the accepted set in-process for this
    /// profile. Unknown manifest versions and corrupt entries are preserved and
    /// reported; they are never deleted or overwritten.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (IsLoaded) return;
            await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // An untouched profile has no catalogue on disk yet. Reading the
            // installed list never creates a folder or an empty manifest.
            EnsurePrivateDirectory(create: false);

            var records = new List<LocalFontRecord>();
            var validated = new List<CuiValidatedFont>();
            var problems = new List<LocalFontStoreProblem>();
            var writable = true;

            if (File.Exists(_manifestPath) || IsLink(_manifestPath))
            {
                try
                {
                    var manifestBytes = await ReadRegularFileBoundedAsync(
                        _manifestPath, MaximumManifestBytes, cancellationToken).ConfigureAwait(false);
                    _loadedManifest = manifestBytes;
                    var manifest = JsonSerializer.Deserialize<ManifestDocument>(manifestBytes, ManifestJson)
                        ?? throw new InvalidDataException("The font library manifest is empty.");
                    if (manifest.SchemaVersion != ManifestSchemaVersion)
                    {
                        problems.Add(new(ManifestFileName,
                            $"Font library schema version {manifest.SchemaVersion} is unsupported; existing files were preserved."));
                        writable = false;
                    }
                    else if (manifest.Fonts is null || manifest.Fonts.Count > CuiFontLibrary.MaximumLocalFontFiles)
                    {
                        problems.Add(new(ManifestFileName,
                            $"The font library manifest is invalid or exceeds {CuiFontLibrary.MaximumLocalFontFiles} local files; existing files were preserved."));
                        writable = false;
                    }
                    else
                    {
                        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        long observedBytes = 0;
                        foreach (var item in manifest.Fonts)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (item is null)
                            {
                                problems.Add(new(ManifestFileName, "A manifest font entry is empty; existing files were preserved."));
                                writable = false;
                                continue;
                            }

                            try
                            {
                                ValidateManifestEntryShape(item, seenFiles);
                                observedBytes += item.SizeBytes;
                                if (observedBytes > CuiFontLibrary.MaximumLocalFontSetBytes)
                                    throw new InvalidDataException("The local font collection exceeds 256 MiB.");
                                var fileName = item.FileName!;
                                var path = Path.Combine(_directory, fileName);
                                var bytes = await ReadRegularFileBoundedAsync(
                                    path, CuiFontLibrary.MaximumFontBytes, cancellationToken).ConfigureAwait(false);
                                if (bytes.Length != item.SizeBytes)
                                    throw new InvalidDataException("The stored font size does not match the manifest.");
                                var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                                if (!string.Equals(sha, item.Sha256, StringComparison.Ordinal) ||
                                    !fileName.StartsWith(sha, StringComparison.Ordinal))
                                {
                                    throw new InvalidDataException("The stored font bytes do not match their content address.");
                                }

                                var candidate = CuiFontLibrary.ValidateLocalFont(bytes, item.Basename);
                                var fileExtension = Path.GetExtension(fileName)[1..];
                                if (!string.Equals(candidate.Extension, fileExtension, StringComparison.OrdinalIgnoreCase) ||
                                    !string.Equals(candidate.Sha256, item.Sha256, StringComparison.Ordinal) ||
                                    candidate.SizeBytes != item.SizeBytes ||
                                    !string.Equals(candidate.FamilyName, item.FamilyName, StringComparison.Ordinal) ||
                                    (int)candidate.Style != item.Style ||
                                    (int)candidate.Weight != item.Weight ||
                                    (int)candidate.Stretch != item.Stretch)
                                {
                                    throw new InvalidDataException("The stored font metadata does not match the manifest.");
                                }

                                validated.Add(candidate);
                                records.Add(ToRecord(candidate, fileName));
                            }
                            catch (Exception ex) when (ex is CuiFontLibraryException or InvalidDataException
                                or IOException or UnauthorizedAccessException)
                            {
                                problems.Add(new(item.FileName ?? ManifestFileName, ex.Message));
                                writable = false;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is CuiFontLibraryException or JsonException or InvalidDataException
                    or IOException or UnauthorizedAccessException)
                {
                    problems.Add(new(ManifestFileName, ex.Message));
                    writable = false;
                    validated.Clear();
                    records.Clear();
                }
            }

            if (validated.Count > 0)
            {
                try
                {
                    CuiFontLibrary.ValidateLocalFontSet(_profileId, validated);
                }
                catch (CuiFontLibraryException)
                {
                    // Isolate conflicting preserved entries instead of hiding valid siblings.
                    var acceptedValidated = new List<CuiValidatedFont>();
                    var acceptedRecords = new List<LocalFontRecord>();
                    for (var index = 0; index < validated.Count; index++)
                    {
                        var trial = new List<CuiValidatedFont>(acceptedValidated) { validated[index] };
                        try
                        {
                            CuiFontLibrary.ValidateLocalFontSet(_profileId, trial);
                            acceptedValidated.Add(validated[index]);
                            acceptedRecords.Add(records[index]);
                        }
                        catch (CuiFontLibraryException ex)
                        {
                            problems.Add(new(records[index].StoredFileName, ex.Message));
                            writable = false;
                        }
                    }
                    validated = acceptedValidated;
                    records = acceptedRecords;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
            var registration = validated.Count == 0 ? null :
                await RegisterAsync(validated, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (_disposed)
                {
                    registration?.Dispose();
                    throw new ObjectDisposedException(nameof(LocalFontLibrary));
                }
                _records = records;
                _problems = problems;
                _writable = writable;
                _registration = registration;
                _loaded = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Copies one explicitly selected user font file into the private store and
    /// registers it for this profile. The stream is read with a hard 64 MiB bound.
    /// Identical bytes already stored are deduplicated without rewriting files;
    /// corrupt, oversized, unsupported or conflicting fonts leave the store unchanged.
    /// </summary>
    public async Task<LocalFontImportResult> ImportAsync(
        Stream source, string basename, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!IsLoaded)
                throw new InvalidOperationException("Call LoadAsync before importing a local font.");
            if (!_writable)
            {
                throw new CuiFontLibraryException("FONT_STORE_READONLY",
                    "The existing local font store has unresolved problems and was left unchanged.");
            }
            var candidate = await CuiFontLibrary.ReadLocalFontAsync(source, basename, cancellationToken)
                .ConfigureAwait(false);
            if (candidate.Extension is not ("ttf" or "otf"))
                throw new CuiFontLibraryException("FONT_EXTENSION_UNSUPPORTED", "Choose a TTF or OTF font file.");

            await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
            EnsurePrivateDirectory(create: true);
            using var writer = AcquireWriter();
            await RequireCurrentManifestAsync(cancellationToken).ConfigureAwait(false);
            var existingRecords = Fonts;
            var existing = existingRecords.FirstOrDefault(record =>
                string.Equals(record.Sha256, candidate.Sha256, StringComparison.Ordinal));
            if (existing is not null) return new LocalFontImportResult(existing, true);

            if (candidate.SizeBytes + existingRecords.Sum(item => item.SizeBytes) > CuiFontLibrary.MaximumLocalFontSetBytes)
                throw new CuiFontLibraryException("FONT_LIBRARY_LIMIT", "Local font files exceed the 256 MiB library limit.");
            var finalValidated = new List<CuiValidatedFont>(existingRecords.Count + 1);
            foreach (var storedRecord in existingRecords)
            {
                var bytes = await ReadRegularFileBoundedAsync(
                    Path.Combine(_directory, storedRecord.StoredFileName), CuiFontLibrary.MaximumFontBytes,
                    cancellationToken).ConfigureAwait(false);
                var stored = CuiFontLibrary.ValidateLocalFont(bytes, storedRecord.Basename);
                if (!string.Equals(stored.Sha256, storedRecord.Sha256, StringComparison.Ordinal) ||
                    !string.Equals(stored.FamilyName, storedRecord.FamilyName, StringComparison.Ordinal) ||
                    stored.Style != storedRecord.Style || stored.Weight != storedRecord.Weight || stored.Stretch != storedRecord.Stretch)
                {
                    throw new CuiFontLibraryException("FONT_STORE_CHANGED",
                        $"The stored font '{storedRecord.StoredFileName}' changed while in use; reload the font library.");
                }
                finalValidated.Add(stored);
            }
            finalValidated.Add(candidate);
            CuiFontLibrary.ValidateLocalFontSet(_profileId, finalValidated);

            var storedFileName = candidate.Sha256 + "." + candidate.Extension;
            var newRecord = ToRecord(candidate, storedFileName);
            var finalRecords = existingRecords.Append(newRecord).ToList();
            var destination = Path.Combine(_directory, storedFileName);
            var manifestDocument = ToManifest(finalRecords);
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifestDocument, ManifestJson);
            if (manifestBytes.Length > MaximumManifestBytes)
                throw new CuiFontLibraryException("FONT_LIBRARY_LIMIT", "The font library manifest exceeds its size limit.");

            var published = false;
            try
            {
                if (IsLink(destination))
                {
                    throw new CuiFontLibraryException("FONT_STORE_UNSAFE",
                        "A font destination in the private store is a link; no file was overwritten.");
                }
                if (File.Exists(destination))
                {
                    var existingBytes = await ReadRegularFileBoundedAsync(
                        destination, CuiFontLibrary.MaximumFontBytes, cancellationToken).ConfigureAwait(false);
                    if (existingBytes.Length != candidate.Content.Length ||
                        !existingBytes.AsSpan().SequenceEqual(candidate.Content.Span))
                    {
                        throw new CuiFontLibraryException("FONT_STORE_CONFLICT",
                            "A different file already exists at the content address; no file was overwritten.");
                    }
                }
                else
                {
                    await PublishFileAsync(destination, candidate.Content, overwrite: false, cancellationToken).ConfigureAwait(false);
                }

                await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
                await RequireCurrentManifestAsync(cancellationToken).ConfigureAwait(false);
                await PublishFileAsync(_manifestPath, manifestBytes, _loadedManifest is not null, cancellationToken).ConfigureAwait(false);
                published = true;
                // The durable manifest is the commit point. If activation fails
                // keep it and its verified font, never delete somebody else's
                // file or undo a more recent manifest. A restart can attach it.
                var registration = await RegisterAsync(finalValidated, CancellationToken.None).ConfigureAwait(false);
                lock (_sync)
                {
                    if (_disposed)
                    {
                        registration.Dispose();
                        throw new ObjectDisposedException(nameof(LocalFontLibrary));
                    }
                    _loadedManifest = manifestBytes;
                    _records = finalRecords;
                    _registration = registration;
                }
                return new LocalFontImportResult(newRecord, false);
            }
            catch (Exception error) when (published && error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                lock (_sync) _writable = false;
                throw new CuiFontLibraryException("FONT_ACTIVATION_PENDING",
                    "Font added. Reopen 9to1 to finish loading it.", error);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _registration?.Dispose();
            _registration = null;
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void ThrowIfDisposed()
    {
        lock (_sync)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LocalFontLibrary));
        }
    }

    private async Task DemandOwnerAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (!await _admit(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Reopen Fonts with the current profile.");
    }

    private async Task<CuiFontProfileRegistration> RegisterAsync(IReadOnlyList<CuiValidatedFont> validated, CancellationToken token)
    {
        await DemandOwnerAsync(token).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ThrowIfDisposed();
            token.ThrowIfCancellationRequested();
            return CuiFontLibrary.AttachLocalFonts(_profileId, validated);
        });
    }

    private void EnsurePrivateDirectory(bool create)
    {
        var target = new DirectoryInfo(_directory);
        // Check the selected profile directory and the private font tree.
        for (var current = target; current is not null; current = current.Parent)
            if (current.LinkTarget is not null || current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "This profile's font folder is a link.");
        if (File.Exists(_directory))
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "A file is in the way of the font folder.");
        if (create && !target.Exists)
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
            else Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            EnsurePrivateDirectory(create: false);
        }
    }

    private FileStream AcquireWriter()
    {
        var path = Path.Combine(_directory, ".library.lock");
        if (IsLink(path))
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "The font library lock is a link.");
        return new FileStream(path, PrivateFile(FileMode.OpenOrCreate));
    }

    private async Task RequireCurrentManifestAsync(CancellationToken token)
    {
        EnsurePrivateDirectory(create: false);
        if (IsLink(_manifestPath))
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "The font catalogue is a link.");
        if (_loadedManifest is null)
        {
            if (!File.Exists(_manifestPath)) return;
        }
        else if (File.Exists(_manifestPath))
        {
            var current = await ReadRegularFileBoundedAsync(_manifestPath, MaximumManifestBytes, token).ConfigureAwait(false);
            if (_loadedManifest.AsSpan().SequenceEqual(current)) return;
        }
        throw new CuiFontLibraryException("FONT_STORE_CHANGED", "The font library changed. Reopen 9to1 and try again.");
    }

    private void ValidateManifestEntryShape(ManifestFont item, HashSet<string> seenFiles)
    {
        if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName.Length > 80 ||
            item.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || Path.IsPathRooted(item.FileName) ||
            item.FileName.Any(char.IsControl) || !seenFiles.Add(item.FileName))
        {
            throw new InvalidDataException("A manifest file name is invalid or repeated.");
        }

        var extension = Path.GetExtension(item.FileName);
        if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("A manifest font file has an unsupported extension.");
        }
        if (string.IsNullOrWhiteSpace(item.Sha256) || item.Sha256.Length != 64 ||
            item.Sha256.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            !item.FileName.Equals(item.Sha256 + extension.ToLowerInvariant(), StringComparison.Ordinal) ||
            item.SizeBytes is <= 0 or > CuiFontLibrary.MaximumFontBytes)
        {
            throw new InvalidDataException("A manifest font content address or size is invalid.");
        }
        if (string.IsNullOrEmpty(item.Basename) || item.Basename.Length > 255 ||
            item.Basename is "." or ".." || item.Basename.IndexOfAny(['/', '\\', ':']) >= 0 ||
            Path.IsPathRooted(item.Basename) || item.Basename.Any(char.IsControl))
        {
            throw new InvalidDataException("A manifest font basename is invalid.");
        }
        if (string.IsNullOrWhiteSpace(item.FamilyName) || item.FamilyName.Length > 128 ||
            item.FamilyName.IndexOfAny([',', '#']) >= 0 || item.FamilyName.Any(char.IsControl) ||
            item.Aliases is null || item.Aliases.Count > 32 ||
            item.Aliases.Any(alias => string.IsNullOrWhiteSpace(alias) || alias.Length > 128 ||
                alias.IndexOfAny([',', '#']) >= 0 || alias.Any(char.IsControl)))
        {
            throw new InvalidDataException("A manifest font family description is invalid.");
        }
        if (item.Weight is <= 0 or > 1000 ||
            !Enum.IsDefined(typeof(FontStyle), item.Style) ||
            !Enum.IsDefined(typeof(FontStretch), item.Stretch))
        {
            throw new InvalidDataException("A manifest font face description is invalid.");
        }
    }

    private static LocalFontRecord ToRecord(CuiValidatedFont candidate, string storedFileName) =>
        new(candidate.FamilyName, candidate.Basename, storedFileName, candidate.Sha256, candidate.SizeBytes,
            candidate.Style, candidate.Weight, candidate.Stretch, candidate.Aliases.ToArray());

    private static ManifestDocument ToManifest(IEnumerable<LocalFontRecord> records) =>
        new()
        {
            SchemaVersion = ManifestSchemaVersion,
            Fonts = records.Select(record => new ManifestFont
            {
                FileName = record.StoredFileName,
                Sha256 = record.Sha256,
                SizeBytes = record.SizeBytes,
                Basename = record.Basename,
                FamilyName = record.FamilyName,
                Aliases = record.Aliases.ToList(),
                Style = (int)record.Style,
                Weight = (int)record.Weight,
                Stretch = (int)record.Stretch
            }).ToList()
        };

    private static FileStreamOptions PrivateFile(FileMode mode)
    {
        var options = new FileStreamOptions
        {
            Mode = mode, Access = FileAccess.Write, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan, BufferSize = 64 * 1024
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private async Task PublishFileAsync(string destination, ReadOnlyMemory<byte> bytes, bool overwrite, CancellationToken token)
    {
        var temporary = Path.Combine(_directory, $".font.{Guid.NewGuid():N}.tmp");
        var owned = false;
        try
        {
            await using (var stream = new FileStream(temporary, PrivateFile(FileMode.CreateNew)))
            {
                owned = true;
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            EnsurePrivateDirectory(create: false);
            if (destination == _manifestPath) await RequireCurrentManifestAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
            owned = false;
        }
        finally
        {
            if (owned) TryDeleteOwnFile(temporary);
        }
    }

    private static async Task<byte[]> ReadRegularFileBoundedAsync(
        string path, int maximumBytes, CancellationToken cancellationToken)
    {
        if (IsLink(path))
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "Links are not accepted in the private font store.");
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new FileNotFoundException("A file named by the private font store is missing.", path);
        if (info.Length <= 0 || info.Length > maximumBytes)
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE",
                "A private font store file is empty or exceeds its size limit.");

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length <= 0 || stream.Length > maximumBytes)
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE",
                "A private font store file changed size before it could be read.");
        using var memory = new MemoryStream((int)stream.Length);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (memory.Length + read > maximumBytes)
            {
                throw new CuiFontLibraryException("FONT_STORE_UNSAFE",
                    "A private font store file exceeds its size limit.");
            }
            memory.Write(buffer, 0, read);
        }
        if (memory.Length == 0)
            throw new CuiFontLibraryException("FONT_STORE_UNSAFE", "A private font store file is empty.");
        return memory.ToArray();
    }

    private static bool IsLink(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException
            or UnauthorizedAccessException) { }
        try
        {
            if (new FileInfo(path).LinkTarget is not null) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteOwnFile(string path)
    {
        try
        {
            if (File.Exists(path) && !IsLink(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class ManifestDocument
    {
        public int SchemaVersion { get; set; }
        public List<ManifestFont> Fonts { get; set; } = [];
    }

    private sealed class ManifestFont
    {
        public string FileName { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Basename { get; set; } = string.Empty;
        public string FamilyName { get; set; } = string.Empty;
        public List<string> Aliases { get; set; } = [];
        public int Style { get; set; }
        public int Weight { get; set; }
        public int Stretch { get; set; }
    }
}
