using System.Text.Json;

namespace Haven.Core;

/// <summary>
/// A named style definition.
/// </summary>
public sealed class NotesNamedStyle
{
    /// <summary>
    /// Gets or sets the style id.
    /// </summary>
    public string Id { get; set; } = "normal";
    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    public string Name { get; set; } = "Normal";
    /// <summary>
    /// Gets or sets the base style id.
    /// </summary>
    public string BasedOn { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the character formatting.
    /// </summary>
    public NotesTextRun Character { get; set; } = new();
    /// <summary>
    /// Gets or sets the paragraph formatting.
    /// </summary>
    public NotesParagraphFormat Paragraph { get; set; } = new();

    /// <summary>Maps a heading style to its outline level. Older unnumbered headings use level one.</summary>
    public static int HeadingLevel(string? styleId) =>
        styleId is { Length: 9 } && styleId.StartsWith("heading-", StringComparison.OrdinalIgnoreCase)
        && styleId[8] is >= '1' and <= '6' ? styleId[8] - '0' : 1;

    private static NotesNamedStyle Heading(int level, double size, double before, double after) => new()
    {
        Id = $"heading-{level}", Name = $"Heading {level}",
        Character = new NotesTextRun { FontSize = size, Bold = true },
        Paragraph = new NotesParagraphFormat { SpaceBefore = before, SpaceAfter = after, KeepWithNext = true }
    };

    /// <summary>
    /// Creates the default style set.
    /// </summary>
    public static List<NotesNamedStyle> CreateDefaults() =>
    [
        new NotesNamedStyle(),
        new NotesNamedStyle { Id = "title", Name = "Title", Character = new NotesTextRun { FontSize = 34, Bold = true }, Paragraph = new NotesParagraphFormat { SpaceAfter = 12, KeepWithNext = true } },
        new NotesNamedStyle { Id = "subtitle", Name = "Subtitle", Character = new NotesTextRun { FontSize = 18, Italic = true }, Paragraph = new NotesParagraphFormat { SpaceAfter = 10, KeepWithNext = true } },
        Heading(1, 28, 18, 10), Heading(2, 22, 14, 8), Heading(3, 20, 12, 6),
        Heading(4, 18, 10, 6), Heading(5, 16, 8, 4), Heading(6, 14, 6, 4),
        new NotesNamedStyle { Id = "quote", Name = "Quote", Character = new NotesTextRun { Italic = true }, Paragraph = new NotesParagraphFormat { IndentLeft = 24, IndentRight = 24, SpaceBefore = 8, SpaceAfter = 8 } },
        new NotesNamedStyle { Id = "code", Name = "Code", Character = new NotesTextRun { FontFamily = "Cascadia Mono", FontSize = 13 }, Paragraph = new NotesParagraphFormat { SpaceBefore = 8, SpaceAfter = 8 } }
    ];
}

/// <summary>
/// A custom field within a document.
/// </summary>
public sealed class NotesField
{
    /// <summary>
    /// Gets or sets the field id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the field name.
    /// </summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the field value.
    /// </summary>
    public string Value { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the value format.
    /// </summary>
    public string Format { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets whether the field is computed.
    /// </summary>
    public bool IsComputed { get; set; }
}

/// <summary>
/// A bookmark within a document.
/// </summary>
public sealed class NotesBookmark
{
    /// <summary>
    /// Gets or sets the bookmark id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the bookmark name.
    /// </summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the target block id.
    /// </summary>
    public Guid BlockId { get; set; }
    /// <summary>
    /// Gets or sets the character offset.
    /// </summary>
    public int Offset { get; set; }
}

/// <summary>
/// A citation reference.
/// </summary>
public sealed class NotesCitation
{
    /// <summary>
    /// Gets or sets the citation id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the citation key.
    /// </summary>
    public string Key { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the title.
    /// </summary>
    public string Title { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the authors.
    /// </summary>
    public string Authors { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the publication year.
    /// </summary>
    public int? Year { get; set; }
    /// <summary>
    /// Gets or sets the publisher.
    /// </summary>
    public string Publisher { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the DOI.
    /// </summary>
    public string Doi { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the URL.
    /// </summary>
    public string Url { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the access date.
    /// </summary>
    public DateTimeOffset? AccessedAt { get; set; }
    /// <summary>
    /// Gets or sets the evidence excerpt.
    /// </summary>
    public string EvidenceExcerpt { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the source location.
    /// </summary>
    public string SourceLocation { get; set; } = string.Empty;
}

/// <summary>
/// A comment on a block.
/// </summary>
public sealed class NotesComment
{
    /// <summary>
    /// Gets or sets the comment id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the target block id.
    /// </summary>
    public Guid BlockId { get; set; }
    /// <summary>
    /// Gets or sets the start offset.
    /// </summary>
    public int StartOffset { get; set; }
    /// <summary>
    /// Gets or sets the end offset.
    /// </summary>
    public int EndOffset { get; set; }
    /// <summary>
    /// Gets or sets the author.
    /// </summary>
    public string Author { get; set; } = Environment.UserName;
    /// <summary>
    /// Gets or sets the comment text.
    /// </summary>
    public string Text { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the comment state.
    /// </summary>
    public NotesCommentState State { get; set; }
    /// <summary>
    /// Gets or sets the creation timestamp.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>
    /// Gets or sets the resolved timestamp.
    /// </summary>
    public DateTimeOffset? ResolvedAt { get; set; }
    /// <summary>
    /// Gets or sets the replies.
    /// </summary>
    public List<NotesCommentReply> Replies { get; set; } = [];
}

/// <summary>
/// A reply to a comment.
/// </summary>
public sealed class NotesCommentReply
{
    /// <summary>
    /// Gets or sets the reply id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the author.
    /// </summary>
    public string Author { get; set; } = Environment.UserName;
    /// <summary>
    /// Gets or sets the reply text.
    /// </summary>
    public string Text { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the creation timestamp.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A revision entry in the document history.
/// </summary>
public sealed class NotesRevision
{
    /// <summary>
    /// Gets or sets the revision id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the revision kind.
    /// </summary>
    public NotesRevisionKind Kind { get; set; }
    /// <summary>
    /// Gets or sets the target block id.
    /// </summary>
    public Guid? BlockId { get; set; }
    /// <summary>
    /// Gets or sets the author.
    /// </summary>
    public string Author { get; set; } = Environment.UserName;
    /// <summary>
    /// Gets or sets the revision summary.
    /// </summary>
    public string Summary { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the content hash before the change.
    /// </summary>
    public string BeforeHash { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the content hash after the change.
    /// </summary>
    public string AfterHash { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the creation timestamp.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// An AI-proposed change to the document.
/// </summary>
public sealed class NotesAiChange
{
    /// <summary>
    /// Gets or sets the change id.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// Gets or sets the target block id.
    /// </summary>
    public Guid? BlockId { get; set; }
    /// <summary>
    /// Gets or sets the user instruction.
    /// </summary>
    public string Instruction { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the original content.
    /// </summary>
    public string OriginalContent { get; set; } = string.Empty;
    /// <summary>Exact passage in the source block. Older proposals cover that block in full.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SelectionStart { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceTextDigest { get; set; }
    /// <summary>
    /// Gets or sets the proposed content.
    /// </summary>
    public string ProposedContent { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the explanation.
    /// </summary>
    public string Explanation { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the citation ids.
    /// </summary>
    public List<Guid> CitationIds { get; set; } = [];
    /// <summary>
    /// Gets or sets the provider id.
    /// </summary>
    public string ProviderId { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the model name.
    /// </summary>
    public string ModelName { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the change status.
    /// </summary>
    public NotesAiChangeStatus Status { get; set; } = NotesAiChangeStatus.Proposed;
    /// <summary>
    /// Gets or sets the creation timestamp.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>
    /// Gets or sets the review timestamp.
    /// </summary>
    public DateTimeOffset? ReviewedAt { get; set; }
    /// <summary>
    /// Gets or sets the reviewer name.
    /// </summary>
    public string ReviewedBy { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets whether user consent was recorded.
    /// </summary>
    public bool UserConsentRecorded { get; set; }
    /// <summary>
    /// Gets or sets whether document context was sent.
    /// </summary>
    public bool SentDocumentContext { get; set; }
}

/// <summary>
/// A user suggestion recorded in Suggest mode (Specification V8 s8.B.b.i.5,
/// s8.B.b.iv.2-iv.4). Suggestions are separate records anchored to a stable
/// block identity and character range; the document text stays unchanged
/// until a suggestion is explicitly accepted in the review flow.
/// </summary>
public sealed class WriteSuggestion
{
    /// <summary>Gets or sets the stable suggestion identity.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Gets or sets the anchored block identity.</summary>
    public Guid BlockId { get; set; }
    /// <summary>Gets or sets the inclusive start offset of the anchored range.</summary>
    public int StartOffset { get; set; }
    /// <summary>Gets or sets the exclusive end offset of the anchored range.</summary>
    public int EndOffset { get; set; }
    /// <summary>
    /// Gets or sets the block in which the range ends, for proposals spanning
    /// multiple blocks. Null (or equal to <see cref="BlockId"/>) means the
    /// range ends in <see cref="BlockId"/> at <see cref="EndOffset"/>.
    /// </summary>
    public Guid? EndBlockId { get; set; }
    /// <summary>
    /// Gets or sets the character formatting proposed by a formatting
    /// suggestion, or None for a text suggestion.
    /// </summary>
    public WriteSuggestionFormat Format { get; set; }
    /// <summary>
    /// Gets or sets the formatting value captured across the anchored range
    /// when the range was uniform; null when the range was mixed.
    /// </summary>
    public bool? OriginalFormatEnabled { get; set; }
    /// <summary>
    /// Gets or sets the proposed formatting value for a formatting suggestion.
    /// </summary>
    public bool ProposedFormatEnabled { get; set; }
    /// <summary>Gets or sets the exact text currently at the anchored range.</summary>
    public string OriginalText { get; set; } = string.Empty;
    /// <summary>Gets or sets the proposed replacement text (empty for a deletion).</summary>
    public string ProposedText { get; set; } = string.Empty;
    /// <summary>Gets or sets whether this proposal inserts, deletes or replaces text.</summary>
    public WriteSuggestionKind Kind { get; set; }
    /// <summary>Gets or sets the suggesting author.</summary>
    public string Author { get; set; } = string.Empty;
    /// <summary>Gets or sets the review status.</summary>
    public WriteSuggestionStatus Status { get; set; } = WriteSuggestionStatus.Proposed;
    /// <summary>Gets or sets the creation timestamp.</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Gets or sets the review timestamp, when decided.</summary>
    public DateTimeOffset? ReviewedAt { get; set; }
    /// <summary>Gets or sets the reviewer, when decided.</summary>
    public string ReviewedBy { get; set; } = string.Empty;
}

/// <summary>
/// Request for an AI proposal.
/// </summary>
public sealed record NotesAiProposalRequest(
    Guid DocumentId,
    Guid? BlockId,
    string Instruction,
    string SelectedText,
    string DocumentContext,
    string ModelName,
    bool AllowDocumentContext,
    IReadOnlyList<NotesCitation> Citations);

/// <summary>
/// Result of an AI proposal.
/// </summary>
public sealed record NotesAiProposalResult(
    string ProposedContent,
    string Explanation,
    IReadOnlyList<Guid> CitationIds,
    string ProviderId,
    string ModelName);
