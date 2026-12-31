using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public enum PresentAlignment
{
    Left = 0,
    HorizontalCenter = 1,
    Right = 2,
    Top = 3,
    VerticalCenter = 4,
    Bottom = 5
}

public enum PresentDistribution
{
    Horizontal = 0,
    Vertical = 1
}

public sealed record PresentSelection(
    Guid SlideId,
    IReadOnlyList<Guid> ElementIds);

public sealed record PresentSnapGuide(
    string Axis,
    double Position,
    string Source);

public sealed record PresentSnapResult(
    double X,
    double Y,
    IReadOnlyList<PresentSnapGuide> Guides);

public sealed partial class PresentEditor
{
    private const int HistoryLimit = 100;
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);
    private readonly List<HistoryEntry> _undo = [];
    private readonly List<HistoryEntry> _redo = [];
    private readonly TimeProvider _timeProvider;
    private Guid _selectedSlideId;
    private readonly List<Guid> _selectedSlideIds = [];
    private readonly List<Guid> _selectedElementIds = [];

    /// <summary>One history state: document snapshot plus the selection captured with it,
    /// so undo/redo restores the selection that belonged to that state (s8.B.c.i.5).</summary>
    private sealed record HistoryEntry(
        string Snapshot, Guid SelectedSlideId,
        IReadOnlyList<Guid> SelectedSlideIds, IReadOnlyList<Guid> SelectedElementIds);

    public PresentEditor(PresentDocument document, TimeProvider? timeProvider = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _timeProvider = timeProvider ?? TimeProvider.System;
        Document.Normalize();
        // Reopening restores the last eligible selected slide (s8.B.c.i.9);
        // Normalize has already cleared an ineligible stamp.
        _selectedSlideId = Document.LastSelectedSlideId is { } lastSelectedSlideId
            && Document.Slides.Any(slide => slide.Id == lastSelectedSlideId)
            ? lastSelectedSlideId
            : Document.Slides[0].Id;
        _selectedSlideIds.Add(_selectedSlideId);
    }

    public event EventHandler? Changed;
    public PresentDocument Document { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public PresentSelection Selection => new(_selectedSlideId, _selectedElementIds.ToArray());

    /// <summary>Selected slide identities with the primary (active) slide first.
    /// Slide-rail multi-selection (s8.B.c.ii.1) is identity-based and survives
    /// reorder, undo and save/reopen through the primary slide stamp.</summary>
    public IReadOnlyList<Guid> SelectedSlideIds => _selectedSlideIds.ToArray();

    public PresentSlide SelectedSlide =>
        Document.Slides.FirstOrDefault(slide => slide.Id == _selectedSlideId) ?? Document.Slides[0];

    public IReadOnlyList<PresentElement> SelectedElements
    {
        get
        {
            var ids = _selectedElementIds.ToHashSet();
            return SelectedSlide.Elements.Where(element => ids.Contains(element.Id)).ToArray();
        }
    }

    public bool SelectSlide(Guid slideId)
    {
        if (Document.Slides.All(slide => slide.Id != slideId)) return false;
        if (_selectedSlideId == slideId) return true;
        SetSelectedSlide(slideId);
        _selectedElementIds.Clear();
        return true;
    }

    /// <summary>
    /// Replaces the slide selection with the given existing slide identities
    /// (unknown and duplicate ids are ignored, as in <see cref="SelectElements"/>).
    /// The first valid id becomes the primary slide; object selection is kept
    /// only while the primary slide is unchanged. Returns false when no valid
    /// slide was supplied, leaving the current selection untouched.
    /// </summary>
    public bool SelectSlides(IEnumerable<Guid> slideIds)
    {
        ArgumentNullException.ThrowIfNull(slideIds);
        var validIds = Document.Slides.Select(slide => slide.Id).ToHashSet();
        var selected = slideIds.Where(validIds.Contains).Distinct().ToArray();
        if (selected.Length == 0) return false;
        var primaryChanged = selected[0] != _selectedSlideId;
        _selectedSlideIds.Clear();
        _selectedSlideIds.AddRange(selected);
        _selectedSlideId = selected[0];
        if (primaryChanged) _selectedElementIds.Clear();
        Document.LastSelectedSlideId = _selectedSlideId;
        return true;
    }

    private void SetSelectedSlide(Guid slideId)
    {
        _selectedSlideId = slideId;
        _selectedSlideIds.Clear();
        _selectedSlideIds.Add(slideId);
        Document.LastSelectedSlideId = slideId;
    }

    public void SelectElements(IEnumerable<Guid> elementIds)
    {
        ArgumentNullException.ThrowIfNull(elementIds);
        var validIds = SelectedSlide.Elements.Select(element => element.Id).ToHashSet();
        _selectedElementIds.Clear();
        _selectedElementIds.AddRange(elementIds.Where(validIds.Contains).Distinct());
    }

    public bool SetDocumentTitle(string? title)
    {
        var value = title ?? string.Empty;
        if (string.Equals(Document.Title, value, StringComparison.Ordinal)) return false;
        Mutate(() => Document.Title = value);
        return true;
    }

    public bool SetSlideTitle(Guid slideId, string? title)
    {
        var slide = RequireSlide(slideId);
        var value = title ?? string.Empty;
        if (string.Equals(slide.Title, value, StringComparison.Ordinal)) return false;
        Mutate(() => slide.Title = value);
        return true;
    }

    public bool SetSpeakerNotes(Guid slideId, string? notes)
    {
        var slide = RequireSlide(slideId);
        var value = notes ?? string.Empty;
        if (string.Equals(slide.SpeakerNotes, value, StringComparison.Ordinal)) return false;
        Mutate(() => slide.SpeakerNotes = value);
        return true;
    }

    public bool SetElementText(Guid slideId, Guid elementId, string? text)
    {
        var slide = RequireSlide(slideId);
        var element = slide.Elements.FirstOrDefault(item => item.Id == elementId)
            ?? throw new ArgumentOutOfRangeException(nameof(elementId));
        if (element.Locked) return false;
        var value = text ?? string.Empty;
        if (string.Equals(element.Text, value, StringComparison.Ordinal)) return false;
        Mutate(() => EditText(element, value));
        return true;
    }

    public bool SetSelectedTextStyle(PresentTextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var selected = EditableSelection().Where(element => element.Kind is PresentElementKind.Text or PresentElementKind.Shape).ToArray();
        if (selected.Length == 0) return false;
        Mutate(() =>
        {
            foreach (var element in selected)
            {
                // A whole-object action changes the requested attributes across
                // the selection without flattening unrelated range formatting.
                var original = element.TextStyle;
                foreach (var run in element.TextRuns)
                {
                    var next = CloneTextStyle(run.Style);
                    if (original.FontFamily != style.FontFamily) next.FontFamily = style.FontFamily;
                    if (original.FontSizePoints != style.FontSizePoints) next.FontSizePoints = style.FontSizePoints;
                    if (original.Bold != style.Bold) next.Bold = style.Bold;
                    if (original.Italic != style.Italic) next.Italic = style.Italic;
                    if (original.Underline != style.Underline) next.Underline = style.Underline;
                    if (original.Color != style.Color) next.Color = style.Color;
                    next.HorizontalAlignment = style.HorizontalAlignment;
                    next.VerticalAlignment = style.VerticalAlignment;
                    run.Style = next;
                }
                element.TextStyle = CloneTextStyle(style);
            }
        });
        return true;
    }

    /// <summary>ii.9: applies a full style to one exact range of an element's
    /// text, splitting/merging runs. Plain Text is unchanged.</summary>
    public bool SetTextRangeStyle(Guid slideId, Guid elementId, int start, int length, PresentTextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var slide = RequireSlide(slideId);
        var element = slide.Elements.FirstOrDefault(item => item.Id == elementId)
            ?? throw new ArgumentOutOfRangeException(nameof(elementId));
        if (element.Locked || start < 0 || length <= 0 || start >= element.Text.Length) return false;
        var end = Math.Min(element.Text.Length, start + length);
        if (end <= start) return false;
        var runs = element.TextRuns.Count > 0
            ? element.TextRuns.Select(run => new PresentTextRunData { Text = run.Text, Style = CloneTextStyle(run.Style) }).ToList()
            : [new PresentTextRunData { Text = element.Text, Style = CloneTextStyle(element.TextStyle) }];
        Mutate(() =>
        {
            var rebuilt = new List<PresentTextRunData>();
            var position = 0;
            foreach (var run in runs)
            {
                var runStart = position;
                var runEnd = position + run.Text.Length;
                position = runEnd;
                if (runEnd <= start || runStart >= end)
                {
                    AddRun(rebuilt, run.Text, run.Style);
                    continue;
                }
                if (runStart < start)
                    AddRun(rebuilt, run.Text[..(start - runStart)], run.Style);
                var clipStart = Math.Max(runStart, start);
                var clipEnd = Math.Min(runEnd, end);
                AddRun(rebuilt, run.Text.Substring(clipStart - runStart, clipEnd - clipStart), CloneTextStyle(style));
                if (runEnd > end)
                    AddRun(rebuilt, run.Text[(end - runStart)..], run.Style);
            }
            element.TextRuns = rebuilt;
        });
        return true;
    }

    public bool ClearTextRangeStyles(Guid slideId, Guid elementId)
    {
        var slide = RequireSlide(slideId);
        var element = slide.Elements.FirstOrDefault(item => item.Id == elementId)
            ?? throw new ArgumentOutOfRangeException(nameof(elementId));
        if (element.TextRuns.Count == 0) return false;
        Mutate(() => element.TextRuns = []);
        return true;
    }

    internal static PresentTextStyle CloneTextStyle(PresentTextStyle style) => new()
    {
        FontFamily = style.FontFamily, FontSizePoints = style.FontSizePoints,
        Bold = style.Bold, Italic = style.Italic, Underline = style.Underline,
        Color = style.Color, HorizontalAlignment = style.HorizontalAlignment,
        VerticalAlignment = style.VerticalAlignment
    };

    private static void AddRun(List<PresentTextRunData> runs, string text, PresentTextStyle style)
    {
        if (text.Length == 0) return;
        if (runs.Count > 0 && TextStylesEqual(runs[^1].Style, style))
        {
            runs[^1].Text += text;
            return;
        }
        runs.Add(new PresentTextRunData { Text = text, Style = CloneTextStyle(style) });
    }

    private static bool TextStylesEqual(PresentTextStyle left, PresentTextStyle right) =>
        left.FontFamily == right.FontFamily && Math.Abs(left.FontSizePoints - right.FontSizePoints) < .001
        && left.Bold == right.Bold && left.Italic == right.Italic && left.Underline == right.Underline
        && left.Color == right.Color && left.HorizontalAlignment == right.HorizontalAlignment
        && left.VerticalAlignment == right.VerticalAlignment;

    public bool SetSelectedVectorFill(string? color)
    {
        var selected = EditableSelection().Where(element => element.Kind == PresentElementKind.Shape && element.VectorShape is not null).ToArray();
        if (selected.Length == 0) return false;
        var hasFill = !string.IsNullOrWhiteSpace(color);
        var normalized = hasFill ? color!.Trim() : string.Empty;
        Mutate(() =>
        {
            foreach (var element in selected)
            foreach (var path in element.VectorShape!.Paths)
            {
                path.Fill.Kind = hasFill ? DocumentVectorFillKind.Solid : DocumentVectorFillKind.None;
                if (hasFill) path.Fill.Color = normalized;
            }
        });
        return true;
    }

    public bool SetSelectedVectorStroke(string? color)
    {
        var selected = EditableSelection().Where(element => element.Kind == PresentElementKind.Shape && element.VectorShape is not null).ToArray();
        if (selected.Length == 0) return false;
        var enabled = !string.IsNullOrWhiteSpace(color);
        var normalized = enabled ? color!.Trim() : string.Empty;
        Mutate(() =>
        {
            foreach (var element in selected)
            foreach (var path in element.VectorShape!.Paths)
            {
                path.Stroke.Enabled = enabled;
                if (enabled)
                {
                    path.Stroke.Color = normalized;
                    if (path.Stroke.Width <= 0) path.Stroke.Width = 1;
                }
            }
        });
        return true;
    }

    public bool SetSelectedVectorStrokeWidth(double width)
    {
        if (!double.IsFinite(width)) return false;
        var selected = EditableSelection().Where(element => element.Kind == PresentElementKind.Shape && element.VectorShape is not null).ToArray();
        if (selected.Length == 0) return false;
        var normalized = Math.Clamp(width, 0, 10000);
        Mutate(() =>
        {
            foreach (var element in selected)
            foreach (var path in element.VectorShape!.Paths)
            {
                path.Stroke.Width = normalized;
                path.Stroke.Enabled = normalized > 0;
            }
        });
        return true;
    }

    public bool SetSelectedElementStyle(PresentElementStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var selected = EditableSelection();
        if (selected.Count == 0) return false;
        Mutate(() =>
        {
            foreach (var element in selected)
            {
                element.Style = new PresentElementStyle
                {
                    FillColor = style.FillColor,
                    StrokeColor = style.StrokeColor,
                    StrokeWidth = style.StrokeWidth,
                    CornerRadius = style.CornerRadius,
                    Shadow = style.Shadow,
                    ShadowStyle = style.ShadowStyle is { } shadow ? new PresentShadowStyle
                    {
                        Color = shadow.Color, Blur = shadow.Blur, OffsetX = shadow.OffsetX,
                        OffsetY = shadow.OffsetY, RotateWithShape = shadow.RotateWithShape
                    } : null
                };
            }
        });
        return true;
    }

    public bool SetSelectedOpacity(double opacity)
    {
        if (!double.IsFinite(opacity) || opacity is < 0 or > 1) return false;
        var selected = EditableSelection();
        if (selected.Count == 0 || selected.All(element => element.Opacity == opacity)) return false;
        Mutate(() => { foreach (var element in selected) element.Opacity = opacity; });
        return true;
    }

    /// <summary>Restore content into the same document as an undoable edit; the save/CAS base stays current.</summary>
    public bool RestoreSavedContent(PresentDocument saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.Id != Document.Id) throw new ArgumentException("Saved content must belong to this presentation.", nameof(saved));
        var replacement = JsonSerializer.Deserialize<PresentDocument>(Snapshot(saved), SnapshotOptions)!;
        replacement.Normalize();
        replacement.Version = Document.Version;
        replacement.Recovery = Document.Recovery;
        replacement.UpdatedAt = Document.UpdatedAt;
        Mutate(() => Document = replacement);
        EnsureSelectionIsValid();
        return true;
    }

    public PresentSlide AddSlide(Guid? afterSlideId = null, Guid? layoutId = null)
    {
        PresentSlide? created = null;
        Mutate(() =>
        {
            var insertionIndex = ResolveInsertionIndex(afterSlideId);
            created = PresentSlide.Create(insertionIndex);
            created.LayoutId = ResolveLayoutId(layoutId);
            created.Title = $"Slide {Document.Slides.Count + 1}";
            Document.Slides.Insert(insertionIndex, created);
            SetSelectedSlide(created.Id);
            _selectedElementIds.Clear();
        });
        return created!;
    }

    public PresentSlide DuplicateSlide(Guid slideId)
    {
        var source = RequireSlide(slideId);
        DemandLegacySharedObjectCloneSupported(source.Elements);
        PresentSlide? duplicate = null;
        Mutate(() =>
        {
            var sourceIndex = Document.Slides.IndexOf(source);
            duplicate = CloneSlide(source);
            duplicate.Title = DuplicateTitle(source);
            Document.Slides.Insert(sourceIndex + 1, duplicate);
            SetSelectedSlide(duplicate.Id);
            _selectedElementIds.Clear();
        });
        return duplicate!;
    }

    /// <summary>
    /// Duplicates slides by stable identity as one undoable operation
    /// (s8.B.c.i.5, slide-rail Duplicate). Each copy is inserted immediately
    /// after its source, generalising <see cref="DuplicateSlide"/>; every copy
    /// receives new slide, notes, element and animation identities. Unknown
    /// ids are ignored. The copies become the selection (first copy primary),
    /// matching single-slide duplication. Returns the new slide ids in
    /// document order, or an empty list when no valid slide was supplied.
    /// </summary>
    public IReadOnlyList<Guid> DuplicateSlides(IEnumerable<Guid> slideIds)
    {
        ArgumentNullException.ThrowIfNull(slideIds);
        var requestedIds = slideIds.Distinct().ToHashSet();
        if (requestedIds.Count == 0) return [];
        var sources = Document.Slides.Where(slide => requestedIds.Contains(slide.Id)).ToArray();
        if (sources.Length == 0) return [];
        DemandLegacySharedObjectCloneSupported(sources.SelectMany(slide => slide.Elements));
        var copyIds = new HashSet<Guid>();
        Mutate(() =>
        {
            // Last source first, so insertion after earlier sources keeps indices valid.
            for (var index = sources.Length - 1; index >= 0; index--)
            {
                var source = sources[index];
                var copy = CloneSlide(source);
                copy.Title = DuplicateTitle(source);
                copyIds.Add(copy.Id);
                Document.Slides.Insert(Document.Slides.IndexOf(source) + 1, copy);
            }
            var orderedCopies = Document.Slides.Where(slide => copyIds.Contains(slide.Id)).ToArray();
            _selectedSlideId = orderedCopies[0].Id;
            _selectedSlideIds.Clear();
            _selectedSlideIds.AddRange(orderedCopies.Select(slide => slide.Id));
            _selectedElementIds.Clear();
            Document.LastSelectedSlideId = _selectedSlideId;
        });
        return Document.Slides.Where(slide => copyIds.Contains(slide.Id)).Select(slide => slide.Id).ToArray();
    }

    private static string DuplicateTitle(PresentSlide source) =>
        string.IsNullOrWhiteSpace(source.Title) ? "Slide copy" : source.Title + " copy";

    public bool DeleteSlide(Guid slideId) => DeleteSlides([slideId]);

    /// <summary>
    /// Deletes slides by stable identity as one undoable operation. Selection
    /// semantics (s8.B.c.ii.1): surviving selected slides stay selected with
    /// their object selection when the primary slide survives; when the
    /// primary slide is deleted the first surviving selected slide becomes
    /// primary, or otherwise the slide that takes the deleted primary's
    /// place (the previous slide at the end). Deleting every slide leaves
    /// one fresh replacement slide, selected, as before.
    /// </summary>
    public bool DeleteSlides(IEnumerable<Guid> slideIds)
    {
        ArgumentNullException.ThrowIfNull(slideIds);
        var requestedIds = slideIds.Distinct().ToHashSet();
        if (requestedIds.Count == 0) return false;
        var targets = Document.Slides.Where(slide => requestedIds.Contains(slide.Id)).ToArray();
        if (targets.Length == 0) return false;
        var targetIds = targets.Select(slide => slide.Id).ToHashSet();
        var primaryIndex = Document.Slides.FindIndex(slide => slide.Id == _selectedSlideId);
        var primaryDeleted = targetIds.Contains(_selectedSlideId);
        var survivingSelection = _selectedSlideIds.Where(id => !targetIds.Contains(id)).ToArray();

        Mutate(() =>
        {
            if (targets.Length == Document.Slides.Count)
            {
                var replacement = PresentSlide.Create(0);
                replacement.LayoutId = ResolveLayoutId(null);
                Document.Slides.Clear();
                Document.Slides.Add(replacement);
                SetSelectedSlide(replacement.Id);
                _selectedElementIds.Clear();
                return;
            }

            var survivingBeforePrimary = Document.Slides.Take(Math.Max(0, primaryIndex))
                .Count(slide => !targetIds.Contains(slide.Id));
            Document.Slides.RemoveAll(slide => targetIds.Contains(slide.Id));

            if (!primaryDeleted) return;

            _selectedElementIds.Clear();
            if (survivingSelection.Length > 0)
            {
                _selectedSlideId = survivingSelection[0];
                _selectedSlideIds.Clear();
                _selectedSlideIds.AddRange(survivingSelection);
                Document.LastSelectedSlideId = _selectedSlideId;
            }
            else
            {
                var nextIndex = Math.Clamp(survivingBeforePrimary, 0, Document.Slides.Count - 1);
                SetSelectedSlide(Document.Slides[nextIndex].Id);
            }
        });
        return true;
    }

    public bool MoveSlide(Guid slideId, int targetIndex) => MoveSlides([slideId], targetIndex);

    /// <summary>
    /// Moves slides by stable identity so the first moved slide lands at
    /// <paramref name="targetIndex"/> in the final order (clamped), preserving
    /// the moved slides' relative document order as one undoable operation
    /// (s8.B.c.ii.2). Slide and object selection follows the identities and
    /// is otherwise unchanged. Returns false when the order does not change.
    /// </summary>
    public bool MoveSlides(IEnumerable<Guid> slideIds, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(slideIds);
        var requestedIds = slideIds.Distinct().ToHashSet();
        if (requestedIds.Count == 0) return false;
        var moving = Document.Slides.Where(slide => requestedIds.Contains(slide.Id)).ToArray();
        if (moving.Length == 0) return false;
        var before = Document.Slides.Select(slide => slide.Id).ToArray();
        Mutate(() =>
        {
            Document.Slides.RemoveAll(slide => requestedIds.Contains(slide.Id));
            var insertAt = Math.Clamp(targetIndex, 0, Document.Slides.Count);
            Document.Slides.InsertRange(insertAt, moving);
        });
        return !before.SequenceEqual(Document.Slides.Select(slide => slide.Id));
    }

    public PresentElement AddText(Guid slideId, string? text = null)
    {
        var slide = RequireSlide(slideId);
        var box = new PresentElement { Kind = PresentElementKind.Text, Text = text ?? string.Empty, Width = .36, Height = .18 };
        // Prefer a clear region. On a dense slide use the least covered slot.
        // Commit placement with insertion so one Undo removes the new object.
        var occupied = slide.Elements.Where(item => item.Visible && item.ParentGroupId is null &&
            !(item.Kind == PresentElementKind.Text && item.Role == PresentElementRoles.Body &&
              string.IsNullOrWhiteSpace(item.Text) && string.IsNullOrWhiteSpace(item.Style.FillColor) &&
              string.IsNullOrWhiteSpace(item.Style.StrokeColor))).ToArray();
        double Overlap(double x, double y, PresentElement item) =>
            Math.Max(0, Math.Min(x + box.Width, item.X + item.Width) - Math.Max(x, item.X)) *
            Math.Max(0, Math.Min(y + box.Height, item.Y + item.Height) - Math.Max(y, item.Y));
        var least = double.PositiveInfinity;
        foreach (var y in new[] { .18, .39, .60, .80 })
        foreach (var x in new[] { .12, .52 })
        {
            var area = occupied.Sum(item => Overlap(x, y, item));
            if (area >= least) continue;
            box.X = x;
            box.Y = y;
            least = area;
            if (area == 0) return AddElement(slideId, box);
        }
        return AddElement(slideId, box);
    }

    public PresentElement AddShape(Guid slideId, string shapeType = "rect") => AddElement(slideId, new PresentElement
    {
        Kind = PresentElementKind.Shape,
        ShapeType = string.IsNullOrWhiteSpace(shapeType) ? "rect" : shapeType.Trim(),
        X = 0.18, Y = 0.22, Width = 0.24, Height = 0.20
    });

    public PresentElement AddCustomShape(Guid slideId, DocumentVectorShape shape, Guid? gallerySourceId = null)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var inserted = DocumentVectorShapes.CloneForInsertion(shape, gallerySourceId);
        return AddElement(slideId, new PresentElement
        {
            Kind = PresentElementKind.Shape,
            ShapeType = "custom-vector",
            VectorShape = inserted,
            AlternativeText = inserted.AccessibilityDescription,
            X = 0.18, Y = 0.22, Width = 0.24, Height = 0.20
        });
    }

    public bool UpdateCustomShape(Guid slideId, Guid elementId, Action<DocumentVectorShapeEditor> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var slide = RequireSlide(slideId);
        var element = slide.Elements.FirstOrDefault(item => item.Id == elementId && item.Kind == PresentElementKind.Shape && item.VectorShape is not null);
        if (element?.VectorShape is null || element.Locked) return false;
        var working = DocumentVectorShapes.Clone(element.VectorShape);
        var vectorEditor = new DocumentVectorShapeEditor(working);
        update(vectorEditor);
        var updated = DocumentVectorShapes.Clone(vectorEditor.Shape);
        Mutate(() => { element.VectorShape = updated; element.ShapeType = "custom-vector"; element.AlternativeText = updated.AccessibilityDescription; });
        return true;
    }

    public PresentElement AddImage(Guid slideId, string assetId, string? alternativeText = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        return AddElement(slideId, new PresentElement
        {
            Kind = PresentElementKind.Image,
            AssetId = assetId.Trim(),
            AlternativeText = alternativeText?.Trim() ?? string.Empty,
            X = 0.18, Y = 0.18, Width = 0.40, Height = 0.40
        });
    }

    public PresentElement AddMedia(Guid slideId, string assetId, string mimeType, string? alternativeText = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        return AddElement(slideId, new PresentElement
        {
            Kind = PresentElementKind.Media,
            AssetId = assetId.Trim(),
            AlternativeText = alternativeText?.Trim() ?? string.Empty,
            Media = new PresentMediaSettings { MimeType = mimeType?.Trim() ?? string.Empty },
            X = 0.15, Y = 0.16, Width = 0.50, Height = 0.48
        });
    }

    public bool RemoveSelectedElements()
    {
        var selectedIds = InteractionMembers(InteractionRoots()).Select(element => element.Id).ToHashSet();
        if (selectedIds.Count == 0) return false;
        Mutate(() =>
        {
            var slide = SelectedSlide;
            slide.Elements.RemoveAll(element => selectedIds.Contains(element.Id));
            slide.Animations.RemoveAll(cue => selectedIds.Contains(cue.TargetElementId));
            _selectedElementIds.Clear();
        });
        return true;
    }

    public bool MoveSelection(double deltaX, double deltaY, bool snap = false, double snapTolerance = 0.008)
    {
        var roots = InteractionRoots();
        var elements = InteractionMembers(roots);
        if (elements.Count == 0 || !double.IsFinite(deltaX) || !double.IsFinite(deltaY)) return false;
        if (snap && roots.Count == 1)
        {
            var root = roots[0];
            var result = PresentSnapEngine.Snap(SelectedSlide, root.Id, root.X + deltaX, root.Y + deltaY, snapTolerance);
            deltaX = result.X - root.X; deltaY = result.Y - root.Y;
        }
        // Keep the spacing of a multi-selection/group at slide boundaries.
        deltaX = Math.Clamp(deltaX, -elements.Min(element => element.X), Math.Max(0, 1 - elements.Max(element => element.X + element.Width)));
        deltaY = Math.Clamp(deltaY, -elements.Min(element => element.Y), Math.Max(0, 1 - elements.Max(element => element.Y + element.Height)));
        if (Math.Abs(deltaX) < .0000001 && Math.Abs(deltaY) < .0000001) return false;
        Mutate(() =>
        {
            foreach (var element in elements) { element.X += deltaX; element.Y += deltaY; }
        });
        return true;
    }

    public bool ResizeSelection(double deltaWidth, double deltaHeight) =>
        TransformSelection(0, 0, deltaWidth, deltaHeight, 0);

    public bool RotateSelection(double deltaDegrees) => TransformSelection(0, 0, 0, 0, deltaDegrees);

    public bool TransformSelection(double deltaX, double deltaY, double deltaWidth, double deltaHeight, double deltaRotationDegrees)
    {
        var roots = InteractionRoots();
        if (roots.Count == 0 || !double.IsFinite(deltaX) || !double.IsFinite(deltaY)
            || !double.IsFinite(deltaWidth) || !double.IsFinite(deltaHeight) || !double.IsFinite(deltaRotationDegrees)) return false;
        Mutate(() =>
        {
            foreach (var root in roots)
                ApplyInteractionTransform(root, deltaX, deltaY, deltaWidth, deltaHeight, deltaRotationDegrees);
        });
        return true;
    }

    /// <summary>s8.B.c.ii.7 precise properties: absolute geometry for the
    /// interaction roots. Null fields keep their current values; invalid
    /// dimensions are rejected without coercion.</summary>
    public bool SetSelectionGeometry(double? x = null, double? y = null, double? width = null, double? height = null, double? rotationDegrees = null)
    {
        if (x is { } xv && !double.IsFinite(xv)) return false;
        if (y is { } yv && !double.IsFinite(yv)) return false;
        if (width is { } w && (!double.IsFinite(w) || w <= 0)) return false;
        if (height is { } h && (!double.IsFinite(h) || h <= 0)) return false;
        if (rotationDegrees is { } r && !double.IsFinite(r)) return false;
        if (x is null && y is null && width is null && height is null && rotationDegrees is null) return false;
        var roots = InteractionRoots();
        if (roots.Count == 0) return false;
        Mutate(() =>
        {
            foreach (var root in roots)
            {
                if (x is { } nx) root.X = Math.Clamp(nx, 0, 1);
                if (y is { } ny) root.Y = Math.Clamp(ny, 0, 1);
                if (width is { } nw) root.Width = Math.Clamp(nw, .001, 1);
                if (height is { } nh) root.Height = Math.Clamp(nh, .001, 1);
                if (rotationDegrees is { } nr) root.RotationDegrees = nr;
            }
        });
        return true;
    }

    public bool BringForward() => MoveSelectionInZOrder(1);
    public bool SendBackward() => MoveSelectionInZOrder(-1);

    public bool BringToFront()
    {
        var slide = SelectedSlide;
        var selected = _selectedElementIds.ToHashSet();
        if (selected.Count == 0) return false;
        Mutate(() =>
        {
            var moving = slide.Elements.Where(element => selected.Contains(element.Id)).ToArray();
            slide.Elements.RemoveAll(element => selected.Contains(element.Id));
            slide.Elements.AddRange(moving);
        });
        return true;
    }

    public bool SendToBack()
    {
        var slide = SelectedSlide;
        var selected = _selectedElementIds.ToHashSet();
        if (selected.Count == 0) return false;
        Mutate(() =>
        {
            var moving = slide.Elements.Where(element => selected.Contains(element.Id)).ToArray();
            slide.Elements.RemoveAll(element => selected.Contains(element.Id));
            slide.Elements.InsertRange(0, moving);
        });
        return true;
    }

    public Guid? GroupSelection()
    {
        var elements = EditableSelection().Where(element => element.ParentGroupId is null).ToArray();
        if (elements.Length < 2) return null;
        PresentElement? group = null;
        Mutate(() =>
        {
            var slide = SelectedSlide;
            group = PresentElement.CreateGroup(elements);
            slide.Elements.Add(group);
            _selectedElementIds.Clear();
            _selectedElementIds.Add(group.Id);
        });
        return group!.Id;
    }

    public bool UngroupSelection()
    {
        var slide = SelectedSlide;
        var groupIds = _selectedElementIds
            .Where(id => slide.Elements.Any(element => element.Id == id && element.Kind == PresentElementKind.Group))
            .ToHashSet();
        if (groupIds.Count == 0) return false;
        Mutate(() =>
        {
            foreach (var groupId in groupIds)
            {
                var group = slide.Elements.First(element => element.Id == groupId);
                foreach (var child in slide.Elements.Where(element => element.ParentGroupId == groupId))
                    child.ParentGroupId = group.ParentGroupId;
            }
            slide.Elements.RemoveAll(element => groupIds.Contains(element.Id));
            _selectedElementIds.Clear();
        });
        return true;
    }

    public bool AlignSelection(PresentAlignment alignment)
    {
        var elements = InteractionRoots();
        if (elements.Count < 2) return false;
        Mutate(() =>
        {
            var left = elements.Min(element => element.X);
            var right = elements.Max(element => element.X + element.Width);
            var top = elements.Min(element => element.Y);
            var bottom = elements.Max(element => element.Y + element.Height);
            var horizontalCenter = (left + right) / 2;
            var verticalCenter = (top + bottom) / 2;
            foreach (var element in elements)
            {
                var x = element.X; var y = element.Y;
                switch (alignment)
                {
                    case PresentAlignment.Left: x = left; break;
                    case PresentAlignment.HorizontalCenter: x = horizontalCenter - element.Width / 2; break;
                    case PresentAlignment.Right: x = right - element.Width; break;
                    case PresentAlignment.Top: y = top; break;
                    case PresentAlignment.VerticalCenter: y = verticalCenter - element.Height / 2; break;
                    case PresentAlignment.Bottom: y = bottom - element.Height; break;
                }
                ApplyInteractionTransform(element, x - element.X, y - element.Y, 0, 0, 0);
            }
        });
        return true;
    }

    public bool DistributeSelection(PresentDistribution distribution)
    {
        var elements = InteractionRoots();
        if (elements.Count < 3) return false;
        Mutate(() =>
        {
            var ordered = distribution == PresentDistribution.Horizontal
                ? elements.OrderBy(element => element.X).ToArray()
                : elements.OrderBy(element => element.Y).ToArray();
            if (distribution == PresentDistribution.Horizontal)
            {
                var left = ordered[0].X;
                var right = ordered[^1].X + ordered[^1].Width;
                var occupied = ordered.Sum(element => element.Width);
                var gap = Math.Max(0, (right - left - occupied) / (ordered.Length - 1));
                var cursor = left;
                foreach (var element in ordered)
                {
                    ApplyInteractionTransform(element, cursor - element.X, 0, 0, 0, 0);
                    cursor += element.Width + gap;
                }
            }
            else
            {
                var top = ordered[0].Y;
                var bottom = ordered[^1].Y + ordered[^1].Height;
                var occupied = ordered.Sum(element => element.Height);
                var gap = Math.Max(0, (bottom - top - occupied) / (ordered.Length - 1));
                var cursor = top;
                foreach (var element in ordered)
                {
                    ApplyInteractionTransform(element, 0, cursor - element.Y, 0, 0, 0);
                    cursor += element.Height + gap;
                }
            }
        });
        return true;
    }

    public string CopySelection()
    {
        var selected = InteractionMembers(SelectedElements);
        return selected.Count == 0 ? string.Empty : JsonSerializer.Serialize(selected, SnapshotOptions);
    }

    public IReadOnlyList<Guid> Paste(string clipboardJson, Guid? slideId = null, double offset = 0.02)
    {
        if (string.IsNullOrWhiteSpace(clipboardJson)) return [];
        var source = JsonSerializer.Deserialize<List<PresentElement>>(clipboardJson, SnapshotOptions) ?? [];
        if (source.Count == 0) return [];
        DemandLegacySharedObjectCloneSupported(source);
        foreach (var element in source)
            if (element.VectorShape is { } shape)
                element.VectorShape = DocumentVectorShapes.CloneForInsertion(shape);
        return PasteCore(source, slideId, offset);
    }

    /// <summary>Insert already detached, typed Work objects as one undoable selection. Shared
    /// strokes arrive with fresh IDs from the Home clone handler and retain that identity.</summary>
    public IReadOnlyList<Guid> PasteWorkSelection(List<PresentElement> source, IPresentSharedObjectBridge bridge)
    {
        if (source.Count == 0 || source.Count > 256 || IsLiveTextEditActive) return [];
        var ids = new HashSet<Guid>();
        foreach (var element in source)
        {
            if (element.Id == Guid.Empty || !ids.Add(element.Id) ||
                element.Kind is not (PresentElementKind.Text or PresentElementKind.Shape or
                    PresentElementKind.Table or PresentElementKind.SharedObject) ||
                Document.Slides.Any(s => s.Elements.Any(e => e.Id == element.Id))) return [];
            if (element.Kind != PresentElementKind.SharedObject) continue;
            if (element.SharedProductivityBundle is not { } bundle) return [];
            var capture = bridge.Capture(bundle);
            if (capture.ObjectId != element.Id || capture.ObjectType != "drawing.ink" || capture.SchemaVersion != 1) return [];
        }
        return PasteCore(source, null, 0);
    }

    private IReadOnlyList<Guid> PasteCore(List<PresentElement> source, Guid? slideId, double offset)
    {
        var target = slideId is { } id ? RequireSlide(id) : SelectedSlide;
        var pastedIds = new List<Guid>();
        Mutate(() =>
        {
            var idMap = source.ToDictionary(element => element.Id, element =>
                element.Kind == PresentElementKind.SharedObject ? element.Id : Guid.NewGuid());
            var sourceIds = idMap.Keys.ToHashSet();
            var offsetX = Math.Clamp(offset, -source.Min(element => element.X), Math.Max(0, 1 - source.Max(element => element.X + element.Width)));
            var offsetY = Math.Clamp(offset, -source.Min(element => element.Y), Math.Max(0, 1 - source.Max(element => element.Y + element.Height)));
            foreach (var element in source)
            {
                var oldId = element.Id;
                element.Id = idMap[oldId];
                // Pasting a title copies its content, not its slide-metadata role.
                if (string.Equals(element.Role, PresentElementRoles.Title, StringComparison.OrdinalIgnoreCase))
                    element.Role = string.Empty;
                element.ParentGroupId = element.ParentGroupId is { } parent && sourceIds.Contains(parent)
                    ? idMap[parent]
                    : null;
                if (element.ConnectorFromId is { } from && idMap.TryGetValue(from, out var clonedFrom))
                    element.ConnectorFromId = clonedFrom;
                if (element.ConnectorToId is { } to && idMap.TryGetValue(to, out var clonedTo))
                    element.ConnectorToId = clonedTo;
                element.X += offsetX;
                element.Y += offsetY;
                target.Elements.Add(element);
                pastedIds.Add(element.Id);
            }
            SetSelectedSlide(target.Id);
            _selectedElementIds.Clear();
            _selectedElementIds.AddRange(source.Where(element => element.ParentGroupId is null).Select(element => element.Id));
        });
        return pastedIds;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var current = CaptureHistoryEntry();
        var previous = Pop(_undo);
        Push(_redo, current);
        Restore(previous);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var current = CaptureHistoryEntry();
        var next = Pop(_redo);
        Push(_undo, current);
        Restore(next);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private PresentElement AddElement(Guid slideId, PresentElement element)
    {
        var slide = RequireSlide(slideId);
        Mutate(() =>
        {
            slide.Elements.Add(element);
            SetSelectedSlide(slide.Id);
            _selectedElementIds.Clear();
            _selectedElementIds.Add(element.Id);
        });
        return element;
    }

    private bool MoveSelectionInZOrder(int delta)
    {
        var slide = SelectedSlide;
        var selected = InteractionRoots().Select(element => Ancestors(element).LastOrDefault()?.Id ?? element.Id).ToHashSet();
        if (selected.Count == 0) return false;
        var roots = slide.Elements.Where(element => element.ParentGroupId is null).OrderBy(element => element.Order).ToList();
        var moved = false;
        Mutate(() =>
        {
            if (delta > 0)
            {
                for (var index = roots.Count - 2; index >= 0; index--)
                {
                    if (!selected.Contains(roots[index].Id) || selected.Contains(roots[index + 1].Id)) continue;
                    (roots[index], roots[index + 1]) = (roots[index + 1], roots[index]); moved = true;
                }
            }
            else
            {
                for (var index = 1; index < roots.Count; index++)
                {
                    if (!selected.Contains(roots[index].Id) || selected.Contains(roots[index - 1].Id)) continue;
                    (roots[index], roots[index - 1]) = (roots[index - 1], roots[index]); moved = true;
                }
            }
            if (!moved) return;
            var ordered = roots.SelectMany(root => InteractionMembers(new[] { root }).OrderBy(element => element.Order)).ToArray();
            slide.Elements.Clear(); slide.Elements.AddRange(ordered);
        });
        return moved;
    }

    private IReadOnlyList<PresentElement> EditableSelection() =>
        SelectedElements.Where(element => !element.Locked).ToArray();

    private int ResolveInsertionIndex(Guid? afterSlideId)
    {
        // No explicit anchor means after the active slide (s8.B.c.ii.2),
        // falling back to the end only when that slide no longer exists.
        var anchorId = afterSlideId ?? _selectedSlideId;
        var index = Document.Slides.FindIndex(slide => slide.Id == anchorId);
        return index < 0 ? Document.Slides.Count : index + 1;
    }

    private Guid ResolveLayoutId(Guid? requested)
    {
        if (requested is { } layoutId && Document.Layouts.Any(layout => layout.Id == layoutId)) return layoutId;
        return Document.Layouts[0].Id;
    }

    private PresentSlide RequireSlide(Guid slideId) =>
        Document.Slides.FirstOrDefault(slide => slide.Id == slideId)
        ?? throw new ArgumentOutOfRangeException(nameof(slideId), "The slide does not exist in this presentation.");

    private void Mutate(Action mutation)
    {
        if (_liveTextEditBefore is not null) CommitLiveTextEdit();
        var before = CaptureHistoryEntry();
        mutation();
        Document.Normalize();
        var structuralAfter = Snapshot(Document);
        if (string.Equals(before.Snapshot, structuralAfter, StringComparison.Ordinal)) return;
        Push(_undo, before);
        _redo.Clear();
        Document.UpdatedAt = _timeProvider.GetUtcNow();
        EnsureSelectionIsValid();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private HistoryEntry CaptureHistoryEntry() => new(
        Snapshot(Document), _selectedSlideId,
        _selectedSlideIds.ToArray(), _selectedElementIds.ToArray());

    private void Restore(HistoryEntry entry)
    {
        var current = Document;
        var restored = JsonSerializer.Deserialize<PresentDocument>(entry.Snapshot, SnapshotOptions)
            ?? throw new InvalidDataException("The presentation history snapshot could not be restored.");
        if (restored.Id != current.Id)
            throw new InvalidOperationException("Presentation history belongs to a different document.");
        // Undo/redo and text cancellation restore content, not the repository's
        // acknowledged revision or recovery state. A save may have completed
        // since this snapshot was captured.
        restored.Version = current.Version;
        restored.Recovery = current.Recovery;
        if (current.Metadata.TryGetValue("lastSaveReason", out var reason))
            restored.Metadata["lastSaveReason"] = reason;
        else
            restored.Metadata.Remove("lastSaveReason");
        restored.Normalize();
        Document = restored;
        Document.UpdatedAt = _timeProvider.GetUtcNow();
        // Restore the selection captured with this history state (s8.B.c.i.5);
        // EnsureSelectionIsValid falls back only if it no longer exists.
        _selectedSlideId = entry.SelectedSlideId;
        _selectedSlideIds.Clear();
        _selectedSlideIds.AddRange(entry.SelectedSlideIds);
        _selectedElementIds.Clear();
        _selectedElementIds.AddRange(entry.SelectedElementIds);
        EnsureSelectionIsValid();
    }

    private void EnsureSelectionIsValid()
    {
        _selectedSlideIds.RemoveAll(id => Document.Slides.All(slide => slide.Id != id));
        if (Document.Slides.All(slide => slide.Id != _selectedSlideId))
            _selectedSlideId = _selectedSlideIds.Count > 0 ? _selectedSlideIds[0] : Document.Slides[0].Id;
        if (!_selectedSlideIds.Contains(_selectedSlideId))
        {
            _selectedSlideIds.Insert(0, _selectedSlideId);
        }
        else if (_selectedSlideIds[0] != _selectedSlideId)
        {
            _selectedSlideIds.Remove(_selectedSlideId);
            _selectedSlideIds.Insert(0, _selectedSlideId);
        }
        var validIds = SelectedSlide.Elements.Select(element => element.Id).ToHashSet();
        _selectedElementIds.RemoveAll(id => !validIds.Contains(id));
        Document.LastSelectedSlideId = _selectedSlideId;
    }

    private static PresentSlide CloneSlide(PresentSlide source)
    {
        var json = JsonSerializer.Serialize(source, SnapshotOptions);
        var clone = JsonSerializer.Deserialize<PresentSlide>(json, SnapshotOptions)
            ?? throw new InvalidDataException("The slide could not be duplicated.");
        clone.Id = Guid.NewGuid();
        clone.NotesId = Guid.NewGuid();
        var idMap = clone.Elements.ToDictionary(element => element.Id, _ => Guid.NewGuid());
        foreach (var element in clone.Elements)
        {
            var oldId = element.Id;
            element.Id = idMap[oldId];
            if (element.ParentGroupId is { } parent && idMap.TryGetValue(parent, out var newParent))
                element.ParentGroupId = newParent;
            else if (element.ParentGroupId is not null)
                element.ParentGroupId = null;
        }
        foreach (var cue in clone.Animations)
        {
            cue.Id = Guid.NewGuid();
            if (idMap.TryGetValue(cue.TargetElementId, out var target)) cue.TargetElementId = target;
        }
        return clone;
    }

    private static string Snapshot(PresentDocument document) => JsonSerializer.Serialize(document, SnapshotOptions);

    private static HistoryEntry Pop(List<HistoryEntry> stack)
    {
        var index = stack.Count - 1;
        var value = stack[index];
        stack.RemoveAt(index);
        return value;
    }

    private static void Push(List<HistoryEntry> stack, HistoryEntry entry)
    {
        stack.Add(entry);
        if (stack.Count > HistoryLimit) stack.RemoveAt(0);
    }
}

public static class PresentSnapEngine
{
    private static readonly double[] CanvasGuides = [0, 0.5, 1];

    public static PresentSnapResult Snap(
        PresentSlide slide, Guid movingElementId, double proposedX, double proposedY, double tolerance = 0.008)
    {
        ArgumentNullException.ThrowIfNull(slide);
        tolerance = double.IsFinite(tolerance) ? Math.Clamp(tolerance, 0.0001, 0.1) : 0.008;
        var moving = slide.Elements.FirstOrDefault(element => element.Id == movingElementId)
            ?? throw new ArgumentOutOfRangeException(nameof(movingElementId));
        var xCandidates = new List<(double Position, string Source)>();
        var yCandidates = new List<(double Position, string Source)>();
        foreach (var guide in CanvasGuides)
        {
            xCandidates.Add((guide, guide == 0.5 ? "slide-center" : "slide-edge"));
            yCandidates.Add((guide, guide == 0.5 ? "slide-center" : "slide-edge"));
        }
        foreach (var element in slide.Elements.Where(element => element.Id != movingElementId && element.Visible))
        {
            xCandidates.Add((element.X, "object-left"));
            xCandidates.Add((element.X + element.Width / 2, "object-center"));
            xCandidates.Add((element.X + element.Width, "object-right"));
            yCandidates.Add((element.Y, "object-top"));
            yCandidates.Add((element.Y + element.Height / 2, "object-middle"));
            yCandidates.Add((element.Y + element.Height, "object-bottom"));
        }

        var guides = new List<PresentSnapGuide>();
        var x = SnapAxis(proposedX, moving.Width, xCandidates, tolerance, "x", guides);
        var y = SnapAxis(proposedY, moving.Height, yCandidates, tolerance, "y", guides);
        return new PresentSnapResult(x, y, guides);
    }

    private static double SnapAxis(
        double proposedStart, double size, IReadOnlyList<(double Position, string Source)> candidates,
        double tolerance, string axis, List<PresentSnapGuide> guides)
    {
        var points = new[]
        {
            (Offset: 0d, Position: proposedStart),
            (Offset: size / 2, Position: proposedStart + size / 2),
            (Offset: size, Position: proposedStart + size)
        };
        var bestDistance = double.MaxValue;
        var bestStart = proposedStart;
        (double Position, string Source)? best = null;
        foreach (var point in points)
        foreach (var candidate in candidates)
        {
            var distance = Math.Abs(point.Position - candidate.Position);
            if (distance > tolerance || distance >= bestDistance) continue;
            bestDistance = distance;
            bestStart = candidate.Position - point.Offset;
            best = candidate;
        }
        if (best is { } match) guides.Add(new PresentSnapGuide(axis, match.Position, match.Source));
        return bestStart;
    }
}
