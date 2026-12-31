using System.IO.Compression;
using System.Xml;
using Haven.Infrastructure;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Work;

/// <summary>Only authorised picker paths and temporary files owned by this exchange
/// cross the native file boundary. No source is ever opened with write access.</summary>
internal static class OfficeExchange
{
    private const int MaxBytes = 128 * 1024 * 1024;
    internal static string FormatOf(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    internal static bool Supported => OfficeLayoutSession.Supported;
    internal static bool Available => OfficeLayoutSession.Available;

    internal static async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Choose a file up to 128 MB.");
        var data = new byte[(int)input.Length];
        await input.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        if (data.Length != input.Length) throw new IOException("The document changed during review.");
        return data;
    }

    internal static async Task<byte[]> PrepareAsync(string extension,
        Func<string, CancellationToken, Task> export, CancellationToken ct)
    {
        var folder = Directory.CreateTempSubdirectory("9to1-export-");
        try
        {
            var source = Path.Combine(folder.FullName, "document." + ExchangeFormat(extension));
            await export(source, ct);
            return await ReadAsync(source, ct);
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static async Task<T> ImportAsync<T>(OfficeDecision decision, string extension,
        Func<string, CancellationToken, Task<T>> import, CancellationToken ct)
    {
        var folder = Directory.CreateTempSubdirectory("9to1-import-");
        try
        {
            var source = Path.Combine(folder.FullName, "document." + ExchangeFormat(extension));
            await File.WriteAllBytesAsync(source, decision.Content, ct);
            return await import(source, ct);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static string ExchangeFormat(string format) => format is "pptx" or "docx" ? format :
        throw new ArgumentException("Unsupported exchange format.");

    internal sealed record Destination(string Path, long? Size, DateTime? LastWrite)
    {
        public static Destination Capture(string fileName)
        {
            var info = new FileInfo(fileName);
            if (info.LinkTarget is not null || Directory.Exists(info.FullName))
                throw new IOException("Choose a regular file for this export.");
            return new(info.FullName, info.Exists ? info.Length : null, info.Exists ? info.LastWriteTimeUtc : null);
        }

        public async Task CommitAsync(byte[] data, CancellationToken ct)
        {
            if (data.Length is <= 0 or > MaxBytes) throw new InvalidDataException("The export could not be written.");
            var directory = System.IO.Path.GetDirectoryName(Path)!;
            var temporary = System.IO.Path.Combine(directory, $".9to1-{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var owned = false;
            try
            {
                await using (var stream = new FileStream(temporary, options))
                {
                    owned = true;
                    await stream.WriteAsync(data, ct);
                    await stream.FlushAsync(ct);
                }
                if (this != Capture(Path)) throw new IOException("The destination changed. Choose the file again.");
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, Path, overwrite: Size.HasValue);
                owned = false;
            }
            finally { if (owned) File.Delete(temporary); }
        }
    }

    internal static string WriteDetails(NotesDocument snapshot, string format)
    {
        var pages = snapshot.Sections.SelectMany(section => section.Pages).ToArray();
        var extra = pages.SelectMany(page => page.Blocks).Where(block => block.Kind is
                NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video or NotesBlockKind.Canvas or
                NotesBlockKind.Shape or NotesBlockKind.Flashcard or NotesBlockKind.HtmlWidget)
            .Select(block => block.Kind.ToString()).Distinct().ToList();
        if (pages.Any(p => p.CanvasObjects.Count > 0)) extra.Add("page drawings");
        var lines = new List<string>
        {
            format == "pdf" ? "PDF preserves page layout. Interactive objects won’t be editable." :
                "Text and tables remain editable. Pagination and fonts can vary in other editors."
        };
        if (extra.Count > 0) lines.Add("Omitted or converted to text · " + string.Join(", ", extra));
        if (snapshot.Comments.Count > 0 || snapshot.Suggestions.Count > 0)
            lines.Add("Review comments and tracked edits stay in Write.");
        return string.Join("\n\n", lines);
    }

    // Count only structure, without resolving relationships, links or attached files.
    internal static string Describe(OfficeReviewRequest request, byte[] data, int count, CancellationToken ct)
    {
        var tables = 0;
        var images = 0;
        var changes = 0;
        var charts = 0;
        var comments = 0;
        using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = entry.FullName;
            if (path is not ("word/document.xml" or "content.xml" or "word/comments.xml") &&
                !(path.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal)))
                continue;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxBytes
            });
            var frame = -1;
            var tablePreview = false;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (reader.Depth <= frame) { frame = -1; tablePreview = false; }
                if (reader.NodeType != XmlNodeType.Element) continue;
                switch (reader.LocalName)
                {
                    case "frame": frame = reader.Depth; break;
                    case "tbl" or "table":
                        tables++;
                        tablePreview = frame >= 0 && reader.Depth == frame + 1;
                        break;
                    // ODF carries a fallback bitmap beside an editable table.
                    case "image" when tablePreview && reader.Depth == frame + 1: break;
                    case "pic" or "image": images++; break;
                    case "comment" or "annotation": comments++; break;
                    case "ins" or "del" or "changed-region": changes++; break;
                    case "chart": charts++; break;
                }
            }
        }
        var description = new List<string>();
        void Count(int n, string item)
        {
            if (n > 0) description.Add($"{n} {item}{(n == 1 ? "" : "s")}");
        }
        Count(count, request.Writer ? "page" : "slide");
        Count(tables, "table");
        Count(images, "image");
        Count(changes, "tracked change");
        Count(comments, "comment");
        Count(charts, "chart");
        return string.Join(" · ", description);
    }
}
