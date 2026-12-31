using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Core;

public enum PresentElementKind
{
    Text = 0,
    Image = 1,
    Shape = 2,
    GenUi = 3,
    Media = 4,
    Group = 5,
    Table = 6,
    Chart = 7,
    SharedObject = 8,
    Connector = 9
}

public sealed class PresentDocument
{
    // Schema 4 adds required Home-owned shared object payloads. Older readers must reject it.
    public const int CurrentSchemaVersion = 4;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "Untitled presentation";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Version { get; set; }
    public PresentSlideSize SlideSize { get; set; } = PresentSlideSize.Widescreen();
    public PresentTheme Theme { get; set; } = new();
    public List<PresentLayoutDefinition> Layouts { get; set; } = [];
    /// <summary>Unified Actions graph (s8.B.c.v); empty in older files.</summary>
    public PresentActionGraph Actions { get; set; } = new();
    /// <summary>Masters (s8.B.c.ii.4); empty in older files until Normalize
    /// assigns the default master to every layout.</summary>
    public List<PresentMasterDefinition> Masters { get; set; } = [];
    /// <summary>Variant branches (s8.B.c.vii); empty in older files until
    /// Normalize creates the Main branch from the working slides.</summary>
    public List<PresentVariantBranch> Variants { get; set; } = [];
    public Guid ActiveVariantId { get; set; }
    public List<PresentSection> Sections { get; set; } = [];
    public List<PresentSlide> Slides { get; set; } = [];
    /// <summary>Last eligible selected slide, restored on reopen (s8.B.c.i.9). Personal viewport state, not authored content.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LastSelectedSlideId { get; set; }
    public PresentRecoveryState Recovery { get; set; } = new();
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);

    public static PresentDocument Create(string? title = null)
    {
        var document = new PresentDocument
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Untitled presentation" : title.Trim()
        };
        var layout = PresentLayoutDefinition.CreateTitleAndContent();
        document.Layouts.Add(layout);
        document.Layouts.Add(PresentLayoutDefinition.CreateBlank());
        var slide = PresentSlide.Create(0);
        slide.LayoutId = layout.Id;
        document.Slides.Add(slide);
        return document;
    }

    public void Normalize()
    {
        if (SchemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException("This Present build cannot read the required document schema.");
        SchemaVersion = CurrentSchemaVersion;
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Title = string.IsNullOrWhiteSpace(Title) ? "Untitled presentation" : Title.Trim();
        SlideSize ??= PresentSlideSize.Widescreen();
        Theme ??= new PresentTheme();
        Layouts ??= [];
        Masters ??= [];
        Variants ??= [];
        Sections ??= [];
        Slides ??= [];
        Actions ??= new PresentActionGraph();
        Recovery ??= new PresentRecoveryState();
        Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
        SlideSize.Normalize();
        Theme.Normalize();

        if (Layouts.Count == 0)
        {
            Layouts.Add(PresentLayoutDefinition.CreateTitleAndContent());
            Layouts.Add(PresentLayoutDefinition.CreateBlank());
        }
        foreach (var layout in Layouts) layout?.Normalize();
        Actions.Normalize();
        foreach (var master in Masters) master?.Normalize();
        DeduplicateIdentities(Masters, master => master!.Id, (master, id) => master!.Id = id, "9to1-present-master");
        if (Masters.Count == 0)
        {
            var seedLayout = Layouts.FirstOrDefault(layout => layout is not null);
            var mainMaster = new PresentMasterDefinition
            {
                Name = "Main master",
                Placeholders = seedLayout?.Placeholders.Select(placeholder => new PresentLayoutPlaceholder
                {
                    Kind = placeholder.Kind, Role = placeholder.Role,
                    X = placeholder.X, Y = placeholder.Y, Width = placeholder.Width, Height = placeholder.Height
                }).ToList() ?? []
            };
            Masters.Add(mainMaster);
        }
        var masterIds = Masters.Where(master => master is not null).Select(master => master.Id).ToHashSet();
        var fallbackMaster = Masters.First(master => master is not null).Id;
        foreach (var layout in Layouts)
        {
            if (layout is null) continue;
            if (layout.MasterId is not { } masterId || !masterIds.Contains(masterId))
                layout.MasterId = fallbackMaster;
        }
        foreach (var section in Sections) section?.Normalize();
        foreach (var variant in Variants) variant?.Normalize();
        DeduplicateIdentities(Variants, variant => variant!.Id, (variant, id) => variant!.Id = id, "9to1-present-variant");
        if (Variants.Count == 0)
        {
            Variants.Add(new PresentVariantBranch
            {
                Name = "Main",
                BaseRevision = Version,
                Slides = CloneSlidesForNormalize(Slides),
                BaseSlides = CloneSlidesForNormalize(Slides)
            });
        }
        if (ActiveVariantId == Guid.Empty || Variants.All(variant => variant.Id != ActiveVariantId))
            ActiveVariantId = Variants.First(variant => variant is not null).Id;
        // Stable identities (s8.B.c.i.9): the first occurrence of an identity
        // keeps it, so existing references stay attached to that item; later
        // duplicates get a deterministic replacement, stable across reopens
        // of the same unrepaired file instead of a fresh GUID per load.
        DeduplicateIdentities(Layouts, layout => layout!.Id, (layout, id) => layout!.Id = id, "9to1-present-layout");
        DeduplicateIdentities(Sections, section => section!.Id, (section, id) => section!.Id = id, "9to1-present-section");

        if (Slides.Count == 0) Slides.Add(PresentSlide.Create(0));
        var layoutIds = Layouts.Where(item => item is not null).Select(item => item.Id).ToHashSet();
        var sectionIds = Sections.Where(item => item is not null).Select(item => item.Id).ToHashSet();
        var fallbackLayout = Layouts.First(item => item is not null).Id;
        var seenSlideIds = new HashSet<Guid>();
        for (var index = 0; index < Slides.Count; index++)
        {
            Slides[index] ??= PresentSlide.Create(index);
            if (Slides[index].Id != Guid.Empty && !seenSlideIds.Add(Slides[index].Id))
                Slides[index].Id = DeriveStableIdentity(Slides[index].Id, "9to1-present-slide", index, seenSlideIds);
            Slides[index].Normalize(index);
            seenSlideIds.Add(Slides[index].Id);
            if (Slides[index].LayoutId is not { } layoutId || !layoutIds.Contains(layoutId))
                Slides[index].LayoutId = fallbackLayout;
            if (Slides[index].SectionId is { } sectionId && !sectionIds.Contains(sectionId))
                Slides[index].SectionId = null;
        }

        var seenNotesIds = new HashSet<Guid>();
        for (var index = 0; index < Slides.Count; index++)
        {
            if (!seenNotesIds.Add(Slides[index].NotesId))
            {
                Slides[index].NotesId = DeriveStableIdentity(
                    Slides[index].NotesId, "9to1-present-notes-duplicate", index, seenNotesIds);
                seenNotesIds.Add(Slides[index].NotesId);
            }
        }

        // Element identities are unique across the whole document, not only
        // within a slide: document-wide lookups (for example shared-object
        // replacement) must never see two elements sharing one identity.
        var seenElementIds = new HashSet<Guid>();
        for (var slideIndex = 0; slideIndex < Slides.Count; slideIndex++)
        {
            var slide = Slides[slideIndex];
            Dictionary<Guid, Guid>? remapped = null;
            foreach (var element in slide.Elements)
            {
                if (seenElementIds.Add(element.Id)) continue;
                var replacement = DeriveStableIdentity(
                    element.Id, "9to1-present-element-document", slideIndex, seenElementIds);
                seenElementIds.Add(replacement);
                (remapped ??= [])[element.Id] = replacement;
                element.Id = replacement;
            }
            if (remapped is null) continue;
            foreach (var element in slide.Elements)
            {
                if (element.ParentGroupId is { } parentId && remapped.TryGetValue(parentId, out var newParent))
                    element.ParentGroupId = newParent;
            }
            foreach (var cue in slide.Animations)
            {
                if (remapped.TryGetValue(cue.TargetElementId, out var newTarget))
                    cue.TargetElementId = newTarget;
            }
        }

        if (LastSelectedSlideId is { } selectedSlideId
            && Slides.All(slide => slide.Id != selectedSlideId))
            LastSelectedSlideId = null;
    }

        private static List<PresentSlide> CloneSlidesForNormalize(List<PresentSlide> slides) =>
        JsonSerializer.Deserialize<List<PresentSlide>>(
            JsonSerializer.Serialize(slides, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];

private static void DeduplicateIdentities<T>(
        IEnumerable<T?> items, Func<T?, Guid> getId, Action<T?, Guid> setId, string purpose)
    {
        var seen = new HashSet<Guid>();
        var index = 0;
        foreach (var item in items)
        {
            if (item is not null)
            {
                var id = getId(item);
                if (id == Guid.Empty || !seen.Add(id))
                {
                    var replacement = DeriveStableIdentity(id, purpose, index, seen);
                    setId(item, replacement);
                    seen.Add(replacement);
                }
            }
            index++;
        }
    }

    /// <summary>
    /// Deterministic replacement identity for a duplicate/empty seed. The same
    /// corrupt input yields the same replacement on every load; collision with
    /// an already-taken identity advances the discriminator.
    /// </summary>
    internal static Guid DeriveStableIdentity(Guid seed, string purpose, int discriminator, IReadOnlySet<Guid> taken)
    {
        Span<byte> seedBytes = stackalloc byte[16];
        seed.TryWriteBytes(seedBytes);
        var purposeBytes = Encoding.UTF8.GetBytes(purpose);
        for (var attempt = discriminator; ; attempt++)
        {
            var buffer = new byte[seedBytes.Length + purposeBytes.Length + 4];
            seedBytes.CopyTo(buffer);
            purposeBytes.CopyTo(buffer.AsSpan(seedBytes.Length));
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
                buffer.AsSpan(seedBytes.Length + purposeBytes.Length), attempt);
            var candidate = new Guid(SHA256.HashData(buffer).AsSpan(0, 16));
            if (candidate != Guid.Empty && !taken.Contains(candidate))
                return candidate;
        }
    }
}

public sealed class PresentSlide
{
    public Guid Id { get; set; } = Guid.NewGuid();
    // Missing in older documents: derive a stable migration identity from SlideID
    // rather than allocating a different NotesID every time an old file is opened.
    public Guid NotesId { get; set; }
    public int Order { get; set; }
    public Guid? LayoutId { get; set; }
    public Guid? SectionId { get; set; }
    public string Title { get; set; } = "Untitled slide";
    public string SpeakerNotes { get; set; } = string.Empty;
    public PresentBackground Background { get; set; } = new();
    public PresentTransition Transition { get; set; } = new();
    public List<PresentAnimationCue> Animations { get; set; } = [];
    public bool Hidden { get; set; }
    public List<PresentElement> Elements { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);

    public static PresentSlide Create(int order)
    {
        var slide = new PresentSlide { Order = order, NotesId = Guid.NewGuid() };
        slide.Elements.Add(PresentElement.CreateBodyText());
        return slide;
    }

    public PresentElement GetOrCreateBodyText()
    {
        Elements ??= [];
        var body = Elements
            .OrderBy(element => element.Order)
            .FirstOrDefault(element => element.Kind == PresentElementKind.Text
                && string.Equals(element.Role, PresentElementRoles.Body, StringComparison.OrdinalIgnoreCase));
        if (body is not null) return body;

        body = PresentElement.CreateBodyText();
        body.Order = Elements.Count == 0 ? 0 : Elements.Max(element => element.Order) + 1;
        Elements.Add(body);
        return body;
    }

    // A title object is authored slide content with its own geometry and style.
    // Title names the slide in navigation; it is independent metadata.
    public PresentElement? GetTitleText() => Elements?
        .Where(element => element.Kind == PresentElementKind.Text
            && string.Equals(element.Role, PresentElementRoles.Title, StringComparison.OrdinalIgnoreCase))
        .OrderBy(element => element.Order).FirstOrDefault();

    public void Normalize(int order)
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        if (NotesId == Guid.Empty)
            NotesId = DeriveNotesId(Id);
        Order = order;
        Title ??= string.Empty;
        SpeakerNotes ??= string.Empty;
        Background ??= new PresentBackground();
        Transition ??= new PresentTransition();
        Animations ??= [];
        Elements ??= [];
        Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
        Background.Normalize();
        Transition.Normalize();

        var elementIds = new HashSet<Guid>();
        for (var index = 0; index < Elements.Count; index++)
        {
            Elements[index] ??= new PresentElement();
            if (Elements[index].Id == Guid.Empty || elementIds.Contains(Elements[index].Id))
            {
                Elements[index].Id = PresentDocument.DeriveStableIdentity(
                    Elements[index].Id, "9to1-present-element", index, elementIds);
            }
            elementIds.Add(Elements[index].Id);
            Elements[index].Normalize(index);
        }

        var groups = Elements.Where(element => element.Kind == PresentElementKind.Group)
            .ToDictionary(element => element.Id);
        foreach (var element in Elements)
        {
            if (element.ParentGroupId is not { } parentId) continue;
            if (!groups.ContainsKey(parentId) || parentId == element.Id || HasParentCycle(element, groups))
                element.ParentGroupId = null;
        }

        Animations = Animations
            .Where(cue => cue is not null && elementIds.Contains(cue.TargetElementId))
            .OrderBy(cue => cue.Order)
            .ToList();
        var cueIds = new HashSet<Guid>();
        for (var index = 0; index < Animations.Count; index++)
        {
            if (Animations[index].Id == Guid.Empty || cueIds.Contains(Animations[index].Id))
            {
                Animations[index].Id = PresentDocument.DeriveStableIdentity(
                    Animations[index].Id, "9to1-present-animation", index, cueIds);
            }
            cueIds.Add(Animations[index].Id);
            Animations[index].Normalize(index);
        }
        _ = GetOrCreateBodyText();
    }

    internal static Guid DeriveNotesId(Guid slideId)
    {
        Span<byte> input = stackalloc byte[34];
        slideId.TryWriteBytes(input);
        "9to1-present-notes"u8.CopyTo(input[16..]);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(input, digest);
        return new Guid(digest[..16]);
    }

    private static bool HasParentCycle(PresentElement element, IReadOnlyDictionary<Guid, PresentElement> groups)
    {
        var seen = new HashSet<Guid> { element.Id };
        var parent = element.ParentGroupId;
        while (parent is { } parentId && groups.TryGetValue(parentId, out var group))
        {
            if (!seen.Add(parentId)) return true;
            parent = group.ParentGroupId;
        }
        return false;
    }
}

public static class PresentElementRoles
{
    public const string Title = "title";
    public const string Body = "body";
}

public sealed class PresentElement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PresentElementKind Kind { get; set; } = PresentElementKind.Text;
    public int Order { get; set; }
    public Guid? ParentGroupId { get; set; }
    public string Role { get; set; } = string.Empty;
    public double X { get; set; } = 0.08;
    public double Y { get; set; } = 0.25;
    public double Width { get; set; } = 0.84;
    public double Height { get; set; } = 0.58;
    public double RotationDegrees { get; set; }
    public double Opacity { get; set; } = 1;
    public bool Visible { get; set; } = true;
    /// <summary>ii.9 explicit Auto-fit setting for text overflow.</summary>
    public bool AutoFit { get; set; }
    public List<PresentTextRunData> TextRuns { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PresentTextStructure? TextStructure { get; set; }
    public bool Locked { get; set; }
    // Connector endpoints (Kind == Connector): live target ids plus the last
    // known endpoint fractions used when a target was deleted (iii.3).
    public Guid? ConnectorFromId { get; set; }
    public Guid? ConnectorToId { get; set; }
    public double ConnectorFromX { get; set; }
    public double ConnectorFromY { get; set; }
    public double ConnectorToX { get; set; }
    public double ConnectorToY { get; set; }
    public string Text { get; set; } = string.Empty;
    public string AssetId { get; set; } = string.Empty;
    public string AlternativeText { get; set; } = string.Empty;
    public string ShapeType { get; set; } = string.Empty;
    public DocumentVectorShape? VectorShape { get; set; }
    // The complete canonical Home ProductivityObjectBundle, never a second ink model.
    // Opaque JSON retains optional properties independently of the app's presentation state.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? SharedProductivityBundle { get; set; }
    public string GenUiMarkup { get; set; } = string.Empty;
    public PresentElementStyle Style { get; set; } = new();
    public PresentTextStyle TextStyle { get; set; } = new();
    public PresentMediaSettings Media { get; set; } = new();
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.Ordinal);

    public static PresentElement CreateBodyText() => new()
    {
        Kind = PresentElementKind.Text,
        Role = PresentElementRoles.Body,
        X = 0.08,
        Y = 0.25,
        Width = 0.84,
        Height = 0.58
    };

    public static PresentElement CreateGroup(IEnumerable<PresentElement> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        var materialized = children.Where(child => child is not null).Distinct().ToArray();
        if (materialized.Length < 2) throw new ArgumentException("A group needs at least two elements.", nameof(children));
        var group = new PresentElement
        {
            Kind = PresentElementKind.Group,
            X = materialized.Min(child => child.X),
            Y = materialized.Min(child => child.Y),
            Width = Math.Max(0.01, materialized.Max(child => child.X + child.Width) - materialized.Min(child => child.X)),
            Height = Math.Max(0.01, materialized.Max(child => child.Y + child.Height) - materialized.Min(child => child.Y))
        };
        foreach (var child in materialized) child.ParentGroupId = group.Id;
        return group;
    }

    public void Normalize(int order)
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Order = order;
        Role ??= string.Empty;
        Text ??= string.Empty;
        AssetId ??= string.Empty;
        AlternativeText ??= string.Empty;
        ShapeType ??= string.Empty;
        VectorShape?.Normalize();
        if (Kind == PresentElementKind.SharedObject &&
            SharedProductivityBundle is not { ValueKind: JsonValueKind.Object })
            throw new InvalidDataException("A shared Present object requires its canonical Home bundle.");
        if (SharedProductivityBundle is { } bundle) SharedProductivityBundle = bundle.Clone();
        GenUiMarkup ??= string.Empty;
        Style ??= new PresentElementStyle();
        TextStyle ??= new PresentTextStyle();
        Media ??= new PresentMediaSettings();
        Properties ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (Kind == PresentElementKind.SharedObject)
        {
            // Shared ink uses its actual native crop, including sub-percent strokes and edge bleed.
            X = double.IsFinite(X) ? Math.Clamp(X, -1, 1) : 0;
            Y = double.IsFinite(Y) ? Math.Clamp(Y, -1, 1) : 0;
            Width = double.IsFinite(Width) && Width > 0 ? Math.Clamp(Width, .000001, 2) : .1;
            Height = double.IsFinite(Height) && Height > 0 ? Math.Clamp(Height, .000001, 2) : .1;
        }
        else
        {
            X = ClampUnit(X); Y = ClampUnit(Y); Width = ClampSize(Width); Height = ClampSize(Height);
        }
        ConnectorFromX = double.IsFinite(ConnectorFromX) ? Math.Clamp(ConnectorFromX, 0, 1) : 0;
        ConnectorFromY = double.IsFinite(ConnectorFromY) ? Math.Clamp(ConnectorFromY, 0, 1) : 0;
        ConnectorToX = double.IsFinite(ConnectorToX) ? Math.Clamp(ConnectorToX, 0, 1) : 0;
        ConnectorToY = double.IsFinite(ConnectorToY) ? Math.Clamp(ConnectorToY, 0, 1) : 0;
        RotationDegrees = double.IsFinite(RotationDegrees) ? NormalizeDegrees(RotationDegrees) : 0;
        Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0, 1) : 1;
        Style.Normalize();
        TextStyle.Normalize();
        Media.Normalize();
        TextRuns ??= [];
        foreach (var run in TextRuns) run?.Normalize();
        TextRuns.RemoveAll(run => run is null || run.Text.Length == 0);
        if (TextRuns.Count > 0 && !string.Equals(string.Concat(TextRuns.Select(run => run.Text)), Text, StringComparison.Ordinal))
            TextRuns = [];
    }

    private static double ClampUnit(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static double ClampSize(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.01, 1) : 0.1;

    private static double NormalizeDegrees(double value)
    {
        var normalized = value % 360;
        if (normalized > 180) normalized -= 360;
        if (normalized <= -180) normalized += 360;
        return normalized;
    }
}

/// <summary>Paragraph semantics that are independent of the slide layout and roles.
/// The only text lives in the editable element. List rows describe boundaries only.</summary>
public sealed record PresentTextStructure(NotesBlockKind Kind, string StyleId, NotesListMarker? Marker,
    NotesListKind? ListKind, int StartNumber, PresentListRow[]? Rows);

public sealed record PresentListRow(int Level, int LineCount);

public sealed class PresentRecoveryState
{
    public bool RecoveredFromBackup { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset? RecoveredAt { get; set; }
}
