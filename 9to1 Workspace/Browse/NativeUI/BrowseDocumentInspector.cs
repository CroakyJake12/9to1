namespace HavenOS.Apps.Browse;

/// <summary>
/// Typed, per-tab document inspection contract for the developer-facing inspector.
/// It exposes bounded observations and safe live edits only: no public JavaScript
/// evaluation API, no new endpoint, no permission change, and no write to a site.
/// Every command revalidates the active http(s) document, origin, selected node
/// instance, selector and document revision before acting.
/// </summary>
public interface IBrowseDocumentInspector
{
    /// <summary>The currently committed document, even after a reload of
    /// the same URL. Null during navigation, retirement or failed loads.</summary>
    long? CommittedInspectorGeneration { get; }

    /// <summary>Captures one bounded snapshot of the current http(s) document.
    /// Returns DocumentChanged/Unsupported without a snapshot if the tab is no
    /// longer an active http(s) document matching any expected identity.</summary>
    Task<BrowseInspectorCaptureResult> CaptureAsync(
        BrowseInspectorCaptureRequest request, CancellationToken cancellationToken = default);

    /// <summary>Applies one allowlisted local inline-style property change to the
    /// exact selected element instance. Nothing is changed when validation is stale
    /// or the property/value is rejected.</summary>
    Task<BrowseInspectorMutationResult> ApplyStyleEditAsync(
        BrowseInspectorStyleEditRequest request, CancellationToken cancellationToken = default);

    /// <summary>Replaces visible leaf text with plain text (never parsed as HTML)
    /// when the selected element still qualifies. Returns Unsupported/Rejected when
    /// the element has nested elements, is a form/script/style surface, or the edit
    /// is not safe/bounded.</summary>
    Task<BrowseInspectorMutationResult> ApplyTextEditAsync(
        BrowseInspectorTextEditRequest request, CancellationToken cancellationToken = default);

    /// <summary>Undoes one previously issued live style or text edit by its exact
    /// edit handle, only when the document, selection, revision and current value
    /// still match the edit's exact after state.</summary>
    Task<BrowseInspectorMutationResult> UndoAsync(
        BrowseInspectorUndoRequest request, CancellationToken cancellationToken = default);
}

public enum BrowseInspectorStatus
{
    Ok = 0,
    DocumentChanged = 1,
    StaleSelection = 2,
    Unsupported = 3,
    Rejected = 4,
    Conflict = 5,
    NotFound = 6
}

public enum BrowseInspectorEditKind
{
    StyleProperty = 0,
    TextContent = 1
}

public enum BrowseInspectorStyleEditKind
{
    Set = 0,
    Remove = 1
}

public enum BrowseInspectorResourceKind
{
    Document = 0,
    Script = 1,
    Stylesheet = 2,
    Image = 3,
    Font = 4,
    Fetch = 5,
    XmlHttpRequest = 6,
    Other = 7
}

public enum BrowseInspectorSourceKind
{
    Document = 0,
    Stylesheet = 1,
    Script = 2,
    Frame = 3,
    Image = 4,
    Other = 5
}

public static class BrowseInspectorLimits
{
    public const int DefaultMaxNodes = 300;
    public const int MaximumNodes = 600;
    public const int DefaultMaxDepth = 24;
    public const int MaximumDepth = 48;
    public const int DefaultMaxTextLength = 200;
    public const int MaximumTextLength = 2000;
    public const int DefaultMaxResources = 64;
    public const int MaximumResources = 200;
    public const int DefaultMaxSources = 64;
    public const int MaximumSources = 128;
    public const int MaximumEditTextLength = 2000;
    public const int MaximumStyleValueLength = 240;
    public const int MaximumEditHistory = 32;
}

public sealed record BrowseInspectorCaptureRequest(
    string? ExpectedDocumentId = null,
    string? ExpectedOrigin = null,
    int MaxNodes = BrowseInspectorLimits.DefaultMaxNodes,
    int MaxDepth = BrowseInspectorLimits.DefaultMaxDepth,
    int MaxTextLength = BrowseInspectorLimits.DefaultMaxTextLength,
    int MaxResources = BrowseInspectorLimits.DefaultMaxResources,
    int MaxSources = BrowseInspectorLimits.DefaultMaxSources,
    bool IncludeComputedStyles = true,
    bool IncludeBoxModel = true,
    bool IncludeResources = true,
    bool IncludeSources = true)
{
    /// <summary>Position in the content viewport, expressed as a fraction of
    /// each dimension before docking. The browser resolves stacking order.</summary>
    public BrowseInspectorPoint? HitPoint { get; init; }
    public string? RevealNodeId { get; init; }
}

public sealed record BrowseInspectorPoint(double X, double Y);

/// <summary>Opaque per-document identity and viewport coordinates. DocumentId and
/// NodeId are not derived from page-controlled text and must be revalidated for
/// every command; StableSelector is the deterministic reapplication selector.</summary>
public sealed record BrowseInspectorTarget(
    string DocumentId,
    string Origin,
    string NodeId,
    string StableSelector,
    long DocumentRevision);

public sealed record BrowseInspectorCaptureResult(
    BrowseInspectorStatus Status,
    BrowseInspectorSnapshot? Snapshot,
    string Message);

public sealed record BrowseInspectorSnapshot(
    string DocumentId,
    string Origin,
    string SanitizedUrl,
    string Title,
    double ViewportWidth,
    double ViewportHeight,
    double DevicePixelRatio,
    long DocumentRevision,
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<BrowseInspectorNode> Nodes,
    BrowseInspectorResourceSummary Resources,
    BrowseInspectorTimingSummary Timing,
    IReadOnlyList<BrowseInspectorSourceRef> Sources,
    bool Truncated,
    string? LimitReason)
{
    public string? HitNodeId { get; init; }
}

public sealed record BrowseInspectorNode(
    string NodeId,
    string? ParentNodeId,
    int Depth,
    string TagName,
    string Label,
    string StableSelector,
    string? DomId,
    bool IsVisible,
    IReadOnlyList<BrowseInspectorRect> ViewportRectangles,
    string? SafeText,
    bool SafeTextTruncated,
    IReadOnlyDictionary<string, string> SafeAttributes,
    BrowseInspectorStyles Styles,
    BrowseInspectorBoxModel? BoxModel);

public sealed record BrowseInspectorRect(
    double X,
    double Y,
    double Width,
    double Height);

public sealed record BrowseInspectorEdges(
    double Top,
    double Right,
    double Bottom,
    double Left);

public sealed record BrowseInspectorBoxModel(
    BrowseInspectorRect BorderBox,
    BrowseInspectorRect PaddingBox,
    BrowseInspectorRect ContentBox,
    BrowseInspectorEdges Margin,
    BrowseInspectorEdges Border,
    BrowseInspectorEdges Padding,
    int ScrollWidth,
    int ScrollHeight);

public sealed record BrowseInspectorStyles(
    IReadOnlyDictionary<string, string> Inline,
    IReadOnlyDictionary<string, string> Computed);

public sealed record BrowseInspectorResourceEntry(
    BrowseInspectorResourceKind Kind,
    string SanitizedUrl,
    string? InitiatorType,
    double? StartTimeMs,
    double? DurationMs,
    long? TransferSizeBytes,
    long? EncodedBodySizeBytes,
    long? DecodedBodySizeBytes);

public sealed record BrowseInspectorResourceSummary(
    int TotalEntries,
    bool Truncated,
    IReadOnlyList<BrowseInspectorResourceEntry> Entries);

public sealed record BrowseInspectorTimingSummary(
    bool TimingAvailable,
    string? ReadyState,
    double? DomContentLoadedMs,
    double? LoadEventMs,
    double? DomInteractiveMs,
    double? ResponseStartMs,
    double? ResponseEndMs,
    double? FirstPaintMs,
    double? FirstContentfulPaintMs);

public sealed record BrowseInspectorSourceRef(
    BrowseInspectorSourceKind Kind,
    string SanitizedUrl,
    string? NodeId,
    string? Label);

public sealed record BrowseInspectorStyleValue(
    string Value,
    string Priority);

public sealed record BrowseInspectorMutationResult(
    BrowseInspectorStatus Status,
    string Message,
    long DocumentRevision,
    BrowseInspectorTarget? Target,
    string? EditId,
    BrowseInspectorEditKind? EditKind,
    string? Property,
    BrowseInspectorStyleValue? StyleBefore,
    BrowseInspectorStyleValue? StyleAfter,
    string? TextBefore,
    string? TextAfter,
    bool TextTruncated);

public sealed record BrowseInspectorStyleEditRequest(
    BrowseInspectorTarget Target,
    BrowseInspectorStyleEditKind Kind,
    string Property,
    string? Value = null);

public sealed record BrowseInspectorTextEditRequest(
    BrowseInspectorTarget Target,
    string Text);

public sealed record BrowseInspectorUndoRequest(
    BrowseInspectorTarget Target,
    string EditId);
