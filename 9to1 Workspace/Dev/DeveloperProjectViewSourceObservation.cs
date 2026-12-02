using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Haven.Application;

namespace HavenOS.Apps.Dev;

/// <summary>
/// Immutable saved-source observations for views of one exact registered project. This is
/// presentation data, not a Files identity, a permission grant, or a promise of present disk
/// currency. Drafts are deliberately absent. Compare <see cref="Project"/> as well as the
/// content fingerprint: different projects containing the same source have the same hash.
/// </summary>
public sealed class DeveloperProjectViewSourceObservation
{
    public const int MaximumRequestedTextFiles = DeveloperProjectSetupIntent.MaximumFiles;
    public const int MaximumRelativePathLength = 2048;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private DeveloperProjectViewSourceObservation(DeveloperProjectReference project,
        string originalCaptureReference, string originalCaptureDigest,
        ImmutableArray<string> folders, ImmutableArray<DeveloperProjectCapturedSourceFile> files,
        ImmutableDictionary<string, string> texts, long totalFileBytes, string contentRevisionSha256)
    {
        Project = project; OriginalCaptureReference = originalCaptureReference;
        OriginalCaptureDigest = originalCaptureDigest; FolderPaths = folders; Files = files;
        Texts = texts; TotalFileBytes = totalFileBytes; ContentRevisionSha256 = contentRevisionSha256;
    }

    public DeveloperProjectReference Project { get; }
    public ImmutableArray<string> FolderPaths { get; }
    public ImmutableArray<DeveloperProjectCapturedSourceFile> Files { get; }
    public ImmutableDictionary<string, string> Texts { get; }
    public long TotalFileBytes { get; }

    /// <summary>Exact capture provenance. Kernel captures use fresh source references, so
    /// this receipt and its digest are not stable content identity and issue no authority.</summary>
    public string OriginalCaptureReference { get; }
    public string OriginalCaptureDigest { get; }

    /// <summary>SHA-256 of the versioned, ordinal-sorted folder/file manifest, including
    /// relative paths, byte lengths and content hashes. Excludes capture/source receipts,
    /// project metadata revisions and the requested text subset. No draft is included.</summary>
    public string ContentRevisionSha256 { get; }

    /// <summary>Copies and validates a complete bounded observation. Public construction of
    /// these values cannot reproduce the original selection, read admission or kernel capture.</summary>
    public static DeveloperProjectViewSourceObservation Create(DeveloperProjectReference project,
        string originalCaptureReference, string originalCaptureDigest,
        IEnumerable<string> folderPaths, IEnumerable<DeveloperProjectCapturedSourceFile> files,
        IEnumerable<KeyValuePair<string, string>>? texts = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(project); ArgumentNullException.ThrowIfNull(folderPaths);
        ArgumentNullException.ThrowIfNull(files); token.ThrowIfCancellationRequested();
        if (project.WorkspaceId == Guid.Empty || project.ProjectId == Guid.Empty || project.RootId == Guid.Empty ||
            project.WorkspaceRevision < 1 || project.ProjectRevision < 1)
            throw new InvalidDataException("The source observation requires the exact valid registered project reference.");
        if (!ValidReference(originalCaptureReference) || !IsSha256(originalCaptureDigest))
            throw new InvalidDataException("The source observation has invalid original capture provenance.");

        var paths = new HashSet<string>(StringComparer.Ordinal);
        var folders = new List<string>();
        foreach (var folder in folderPaths)
        {
            token.ThrowIfCancellationRequested();
            if (folders.Count >= DeveloperProjectSetupIntent.MaximumFolders || !IsCanonicalPath(folder) || !paths.Add(folder))
                throw new InvalidDataException("The captured project folders are invalid, duplicated or exceed the source limit.");
            folders.Add(folder);
        }
        var capturedFiles = new List<DeveloperProjectCapturedSourceFile>();
        var sourceReferences = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (capturedFiles.Count >= DeveloperProjectSetupIntent.MaximumFiles || file is null ||
                !IsCanonicalPath(file.RelativePath) || !paths.Add(file.RelativePath) ||
                file.SizeBytes < 0 || file.SizeBytes > DeveloperProjectSetupIntent.MaximumFileBytes ||
                !IsSha256(file.ContentSha256) || !ValidReference(file.OriginalSourceReference) ||
                !sourceReferences.Add(file.OriginalSourceReference))
                throw new InvalidDataException("The captured project files have invalid or ambiguous paths, lengths, hashes or source references.");
            totalBytes += file.SizeBytes; // Each file and the number of files are already bounded.
            if (totalBytes > DeveloperProjectSetupIntent.MaximumTotalBytes)
                throw new InvalidDataException("The captured project exceeds the complete source byte limit.");
            capturedFiles.Add(file with { });
        }
        var folderSet = folders.ToHashSet(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var separator = path.LastIndexOf('/');
            if (separator >= 0 && !folderSet.Contains(path[..separator]))
                throw new InvalidDataException("A captured source entry has no matching captured parent folder.");
        }

        var byPath = capturedFiles.ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
        var copiedTexts = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (texts is not null)
        {
            foreach (var item in texts)
            {
                token.ThrowIfCancellationRequested();
                if (copiedTexts.Count >= MaximumRequestedTextFiles || !IsCanonicalPath(item.Key) ||
                    !byPath.TryGetValue(item.Key, out var file) || copiedTexts.ContainsKey(item.Key) ||
                    item.Value is null || item.Value.Length > DeveloperProjectSetupIntent.MaximumFileBytes || item.Value.Contains('\0'))
                    throw new InvalidDataException("Requested source text is missing, duplicated, unbounded or outside the captured files.");
                byte[] bytes;
                try { bytes = Utf8.GetBytes(item.Value); }
                catch (EncoderFallbackException error)
                { throw new InvalidDataException("Captured source text must remain complete valid UTF-8.", error); }
                if (bytes.LongLength != file.SizeBytes ||
                    !StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(bytes)), file.ContentSha256))
                    throw new InvalidDataException("Requested source text does not match the exact captured file length and hash.");
                copiedTexts.Add(item.Key, item.Value);
            }
        }

        var sortedFolders = folders.Order(StringComparer.Ordinal).ToImmutableArray();
        var sortedFiles = capturedFiles.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToImmutableArray();
        var fingerprint = Fingerprint(sortedFolders, sortedFiles, token);
        token.ThrowIfCancellationRequested();
        return new(project, originalCaptureReference, originalCaptureDigest, sortedFolders, sortedFiles,
            copiedTexts.ToImmutable(), totalBytes, fingerprint);
    }

    /// <summary>Copies exact requested paths before admission. No normalization, deduplication,
    /// truncation or best-effort subset can silently select different source.</summary>
    public static ImmutableArray<string> CopyRequestedTextPaths(IEnumerable<string> paths,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(paths); token.ThrowIfCancellationRequested();
        var copy = ImmutableArray.CreateBuilder<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (copy.Count >= MaximumRequestedTextFiles)
                throw new ArgumentOutOfRangeException(nameof(paths), "Too many source text paths were requested.");
            if (!IsCanonicalPath(path) || !seen.Add(path))
                throw new ArgumentException("Request each exact canonical project-relative source path once.", nameof(paths));
            copy.Add(path);
        }
        token.ThrowIfCancellationRequested();
        return copy.ToImmutable();
    }

    private static bool IsCanonicalPath(string? path) => !string.IsNullOrEmpty(path) &&
        path.Length <= MaximumRelativePathLength && !path.Any(character => character is '\\' or ':' || char.IsControl(character)) &&
        path.Split('/').All(part => part.Length is > 0 and <= 255 && part is not ("." or ".."));
    private static bool ValidReference(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 512 &&
        !value.Any(char.IsControl);
    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string Fingerprint(ImmutableArray<string> folders,
        ImmutableArray<DeveloperProjectCapturedSourceFile> files, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendText("9to1-dev-project-view-source-v1");
        AppendNumber(folders.Length);
        foreach (var folder in folders) { token.ThrowIfCancellationRequested(); AppendText(folder); }
        AppendNumber(files.Length);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            AppendText(file.RelativePath); AppendNumber(file.SizeBytes); AppendText(file.ContentSha256.ToLowerInvariant());
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

        void AppendText(string value)
        {
            var bytes = Utf8.GetBytes(value); AppendNumber(bytes.Length); hash.AppendData(bytes);
        }
        void AppendNumber(long value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64BigEndian(bytes, value); hash.AppendData(bytes);
        }
    }
}
