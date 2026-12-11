using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Write editing modes (Specification V8 s8.B.b.i.5). Edit applies authorised
/// changes directly, Suggest records proposals against the exact target
/// without changing document content, and View blocks authored edits while
/// permitting reading, selection, copy, search and allowed comments.
/// </summary>
public enum WriteEditingMode
{
    Edit = 0,
    Suggest = 1,
    View = 2
}

/// <summary>
/// Write document views (Specification V8 s8.B.b.i.1, s8.B.b.ii.4). All
/// views render the same document; selecting a view never creates another
/// document or an export.
/// </summary>
public enum WriteDocumentView
{
    Continuous = 0,
    Pages = 1,
    Book = 2
}

/// <summary>
/// Exactness of a suggestion's anchor against current document content
/// (Specification V8 s8.B.b.iv.3, iv.5). Exact anchors may be accepted;
/// Stale anchors were changed by intervening edits; missing blocks are
/// unresolved and recoverable by refresh or explicit reattachment.
/// </summary>
public enum WriteSuggestionAnchorState
{
    Exact = 0,
    Stale = 1,
    MissingAnchorBlock = 2,
    MissingEndBlock = 3
}

/// <summary>
/// Relative placement for authored-section creation and movement
/// (Specification V8 s8.B.b.ii.2-ii.3).
/// </summary>
public enum WriteSectionPlacement
{
    Before = 0,
    After = 1,
    Inside = 2
}

/// <summary>
/// Maps <see cref="WriteDocumentView"/> onto the persisted
/// <see cref="NotesDocument.LayoutMode"/> plus one Write-owned metadata key.
/// Continuous maps to the continuous layout and Pages to the paginated
/// layout; Book retains the paginated layout (facing pages are a rendering
/// concern) and records the Book view explicitly so the previous view can be
/// restored on open (s8.B.b.i.2). This keeps every existing layout consumer
/// working while the view itself round-trips through repository and package
/// saves unchanged.
/// </summary>
public static class WriteDocumentViewMapping
{
    public const string ViewMetadataKey = "write.view.v1";
    public const string ContinuousValue = "Continuous";
    public const string PagesValue = "Pages";
    public const string BookValue = "Book";

    public static WriteDocumentView GetView(NotesDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Metadata is not null
            && document.Metadata.TryGetValue(ViewMetadataKey, out var recorded)
            && Enum.TryParse<WriteDocumentView>(recorded, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed))
            return parsed;
        return document.LayoutMode == NotesLayoutMode.Paginated
            ? WriteDocumentView.Pages
            : WriteDocumentView.Continuous;
    }

    public static void Apply(NotesDocument document, WriteDocumentView view)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Enum.IsDefined(view))
            throw new ArgumentOutOfRangeException(nameof(view), view, "Unknown Write document view.");
        document.Metadata ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        document.Metadata[ViewMetadataKey] = view switch
        {
            WriteDocumentView.Continuous => ContinuousValue,
            WriteDocumentView.Pages => PagesValue,
            WriteDocumentView.Book => BookValue,
            _ => ContinuousValue
        };
        document.LayoutMode = view == WriteDocumentView.Continuous
            ? NotesLayoutMode.Continuous
            : NotesLayoutMode.Paginated;
    }
}
