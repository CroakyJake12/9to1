using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Core;
using NineToOne.V10.Contracts;

namespace HavenOS.Home.Core;

/// <summary>Ephemeral, self-contained copies of the user's selection. The OS item is
/// the transfer boundary. Origin metadata never authorises a fetch or a mutation.
/// Target owners validate their live selection again after reading the clipboard.</summary>
public static class WorkTransfer
{
    public const string MediaType = "application/vnd.9to1.work+json";
    public const int MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static readonly FrozenSet<string> TextTypes = new[]
    {
        "text.paragraph", "text.heading", "text.list", "text.checklist", "code.block", "table"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, NotesTextRun> Characters =
        NotesNamedStyle.CreateDefaults().ToFrozenDictionary(style => style.Id, style => style.Character);

    public static NotesTextRun DefaultCharacter(NotesBlock block)
    {
        var name = block.Kind switch
        {
            NotesBlockKind.Heading => $"heading-{NotesNamedStyle.HeadingLevel(block.StyleId)}",
            NotesBlockKind.Quote => "quote", NotesBlockKind.Code => "code",
            _ => PortableStyle(block.StyleId)
        };
        var run = Characters[name].Copy();
        run.Id = Guid.NewGuid();
        run.Text = block.PlainText;
        return run;
    }

    public static HomeProductivityContext Context(string app, Guid document, long version, params string[] extra)
    {
        if (app is not ("write" or "present" or "boards" or "canvas") || document == Guid.Empty || version < 0)
            throw new InvalidDataException("Choose an open document first.");
        return new(app, document.ToString("D"), version, [], TextTypes.Concat(extra).ToFrozenSet(StringComparer.Ordinal));
    }

    private static string Digest(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static string Revision(HomeProductivityContext source) =>
        source.CanonicalRevision.VersionId?.ToString("D") ??
        source.CanonicalRevision.Sequence?.ToString(System.Globalization.CultureInfo.InvariantCulture) ??
        throw new InvalidDataException("The document revision is unavailable.");

    public static byte[] Encode(HomeProductivityEngine engine, HomeProductivityContext origin,
        IReadOnlyList<HomeProductivityObject> selected, string plainText, bool hasHtml = false)
    {
        if (selected.Count is 0 or > 256 || plainText.Length > 1_000_000 || !origin.CanonicalRevision.IsValid)
            throw new InvalidDataException("Choose a smaller selection.");
        var context = origin with { SelectedObjectIds = selected.Select(item => item.ObjectId).ToArray() };
        var bundle = engine.SerializeSelection(context, selected) with
        {
            PortableFallback = JsonSerializer.SerializeToElement(new { text = plainText })
        };
        RequirePortable(bundle);
        if (!engine.CanPaste(bundle, context, out _))
            throw new InvalidDataException("The selection contains an unsupported object.");
        var body = engine.SerializeBundle(bundle);
        var revision = Revision(context);
        var source = new ResourceRef(context.ArtifactId, context.AppId, "document", revision);
        var payload = new TransferPayload(Guid.NewGuid().ToString("N"), source, revision, MediaType,
            [TransferMode.Copy], hasHtml ? ["text/plain", "text/html"] : ["text/plain"],
            Classification.Private, "selection", body, Digest(body), DateTimeOffset.UtcNow);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Choose a smaller selection.");
        return bytes;
    }

    public static IReadOnlyList<HomeProductivityObject> Decode(HomeProductivityEngine engine, byte[] bytes,
        HomeProductivityContext target)
    {
        if (bytes.Length is 0 or > MaxBytes || !target.CanonicalRevision.IsValid)
            throw new InvalidDataException("The clipboard item is missing or too large.");
        try
        {
            var payload = JsonSerializer.Deserialize<TransferPayload>(bytes, Json);
            if (payload?.Origin is not { Owner: "write" or "present" or "canvas" or "boards", Type: "document", Scope: null } source ||
                !Guid.TryParse(source.ResourceId, out var id) || id == Guid.Empty ||
                !Guid.TryParseExact(payload.PayloadId, "N", out _) || source.Revision != payload.OriginRevision ||
                string.IsNullOrWhiteSpace(source.Revision) || source.Revision.Length > 64 ||
                payload.MediaSchema != MediaType || payload.Classification != Classification.Private ||
                payload.RequestedModes is not [TransferMode.Copy] || payload.Provenance != "selection" ||
                payload.FallbackRepresentations is not (["text/plain"] or ["text/plain", "text/html"]) ||
                string.IsNullOrEmpty(payload.Content) || payload.ContentHash != Digest(payload.Content))
                throw new InvalidDataException("This clipboard item cannot be read as a document selection.");
            var bundle = engine.ParseBundle(payload.Content);
            RequirePortable(bundle);
            // Validate and remint the full object graph before a target owner sees it. A cut
            // is a separate local edit, allowed only after the OS accepts the original copy.
            return engine.Paste(bundle, target);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException or
            InvalidOperationException or NotSupportedException or FormatException or OverflowException or KeyNotFoundException)
        {
            throw new InvalidDataException("This selection can’t be pasted here. Try a smaller selection or paste as text.", error);
        }
    }

    private static void RequirePortable(HomeProductivityObjectBundle bundle)
    {
        if (bundle.Objects.Count is 0 or > 256 || bundle.Styles.Count != 0 || bundle.AssetReferences.Count != 0 ||
            bundle.Extensions is { Count: > 0 } || bundle.Objects.Any(item =>
                item.AssetReferences.Count != 0 || item.Extensions is { Count: > 0 } ||
                !(TextTypes.Contains(item.ObjectType) || item.ObjectType is "drawing.vector" or "drawing.ink")))
            throw new InvalidDataException("Only self-contained document selections can be copied here.");
        foreach (var item in bundle.Objects.Where(item => TextTypes.Contains(item.ObjectType)))
            CheckNotes(HomeNotesSharedObjects.Read(item));
    }

    /// <summary>Runs carry their actual formatting. A style name can be local to the
    /// source document, so it is not a portable authority to look up or import a style.</summary>
    public static HomeProductivityObject Project(NotesBlock source)
    {
        var quote = source.Kind == NotesBlockKind.Quote;
        var block = new NotesBlock
        {
            Id = source.Id,
            Kind = quote ? NotesBlockKind.Paragraph : source.Kind,
            StyleId = "",
            PlainText = source.PlainText,
            Runs = source.Runs,
            Paragraph = source.Paragraph,
            List = source.Kind == NotesBlockKind.List ? source.List : null,
            ListMarker = source.ListMarker,
            Table = source.Kind == NotesBlockKind.Table && source.Table is not null ? DocumentTable.Expand(source.Table) : null
        };
        CheckNotes(block);
        var style = PortableStyle(source.StyleId);
        if (block.Runs.Count == 0 && source.Kind is NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code)
            block.Runs = [DefaultCharacter(source)];
        return HomeNotesSharedObjects.Project(block) with
        {
            Formatting = JsonSerializer.SerializeToElement(new { style, quote, resolvedText = true })
        };
    }

    public static NotesBlock ReadNotes(HomeProductivityObject item)
    {
        var block = HomeNotesSharedObjects.Read(item);
        CheckNotes(block);
        var format = item.Formatting;
        if (block.Kind == NotesBlockKind.Paragraph && format.TryGetProperty("quote", out var quote) &&
            quote.ValueKind == JsonValueKind.True) block.Kind = NotesBlockKind.Quote;
        block.StyleId = format.TryGetProperty("style", out var style) && style.ValueKind == JsonValueKind.String
            ? PortableStyle(style.GetString()) : "normal";
        if (block.Runs.Count == 0 && block.PlainText.Length > 0 &&
            block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Code or NotesBlockKind.Quote)
            block.Runs.Add(DefaultCharacter(block));
        return block;
    }

    private static string PortableStyle(string? name) => name switch
    {
        "title" or "subtitle" or "heading-1" or "heading-2" or "heading-3" or
        "heading-4" or "heading-5" or "heading-6" or "quote" or "code" => name,
        _ => "normal"
    };

    public static string ListPrefix(NotesListKind kind, int level, int number, bool isChecked) =>
        kind == NotesListKind.Checklist
            ? new string(' ', 2 * Math.Clamp(level, 0, 8)) + (isChecked ? "☑ " : "☐ ")
            : new NotesListMarker(kind, level, number).Prefix();

    public static string PlainText(NotesBlock block) => block switch
    {
        { Table: { } table } => DocumentTable.Delimited(table, '\t'),
        { List: { } list } => string.Join("\n", list.Items.Select((item, index) =>
            ListPrefix(list.Kind, item.Level, list.StartNumber + index, item.Checked) + item.Text)),
        _ => (block.ListMarker?.Prefix() ?? "") +
            (block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText)
    };

    private static void CheckNotes(NotesBlock block)
    {
        static bool BadText(string? text, int max) => text is null || text.Length > max || text.Contains('\0');
        static bool BadLink(string? link) => !string.IsNullOrEmpty(link) && (link.Length > 2048 ||
            !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto"));
        static bool InvalidNumber(double number) => !double.IsFinite(number) || Math.Abs(number) > 10000;
        if (block.Id == Guid.Empty || block.StyleId != "" ||
            block.Kind is not (NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Code or
                NotesBlockKind.List or NotesBlockKind.Table) ||
            (block.Kind == NotesBlockKind.List) != (block.List is not null) ||
            (block.Kind == NotesBlockKind.Table) != (block.Table is not null) ||
            block.Media is not null || block.Html is not null || block.Canvas is not null || block.Equation is not null ||
            block.VectorShape is not null || block.SharedProductivityBundles is not null || block.Flashcard is not null ||
            block.Metadata is not { Count: 0 } || BadText(block.PlainText, 1_000_000) ||
            block.Paragraph is not { } p || !Enum.IsDefined(p.Alignment) || InvalidNumber(p.SpaceBefore) ||
            InvalidNumber(p.SpaceAfter) || InvalidNumber(p.IndentLeft) || InvalidNumber(p.IndentRight) ||
            InvalidNumber(p.FirstLineIndent) || InvalidNumber(p.LineSpacing) || p.LineSpacing is < 0 or > 100 ||
            block.Runs is null or { Count: > 10000 } || block.Runs.Any(run =>
                run is null || BadText(run.Text, 1_000_000) || BadText(run.FontFamily, 256) ||
                BadText(run.Foreground, 64) || BadText(run.Background, 64) || run.FontSize is <= 0 or > 1000 ||
                run.FontWeight is < 1 or > 1000 || BadLink(run.Link) || run.Language?.Length > 64) ||
            block.ListMarker is { } marker && (!Enum.IsDefined(marker.Kind) || marker.Level is < 0 or > 100) ||
            block.List is { } list && (list.Items is not { Count: > 0 and <= 10000 } ||
                list.Items.Any(row => row is null || BadText(row.Text, 1_000_000))))
            throw new InvalidDataException("The selection is not a portable text block.");
        if (block.Table is not { } table) return;
        if (table.Rows is not { Count: > 0 and <= 100 } || BadText(table.Style, 128) ||
            table.Rows.Any(row => row is null || row.Cells is not { Count: > 0 and <= 100 } ||
                row.Cells.Any(cell => cell is null || BadText(cell.Text, 500_000) ||
                    BadText(cell.Background, 64) || BadText(cell.VerticalAlignment, 32) ||
                    cell.RowSpan is < 1 or > 100 || cell.ColumnSpan is < 1 or > 100)))
            throw new InvalidDataException("The table has unsupported cells or dimensions.");
        if (!table.HasCoveredSlots && table.Rows.Any(row => row.Cells.Any(cell => cell.ColumnSpan != 1 || cell.RowSpan != 1)))
            throw new InvalidDataException("Merged cells require a complete transfer grid.");
        _ = DocumentTable.Anchors(table);
    }
}
