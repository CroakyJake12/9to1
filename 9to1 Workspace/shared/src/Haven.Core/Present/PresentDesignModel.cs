namespace Haven.Core;

public enum PresentSlideSizePreset
{
    Widescreen16By9 = 0,
    Standard4By3 = 1,
    Portrait9By16 = 2,
    Custom = 3
}

public enum PresentPlaceholderKind
{
    Title = 0,
    Body = 1,
    Content = 2,
    Image = 3,
    Media = 4
}

public enum PresentBackgroundKind
{
    Theme = 0,
    Solid = 1,
    Image = 2
}

public enum PresentTransitionKind
{
    None = 0,
    Fade = 1,
    Push = 2,
    Wipe = 3,
    Morph = 4
}

public enum PresentAnimationEffect
{
    Appear = 0,
    Fade = 1,
    Fly = 2,
    Scale = 3,
    Emphasis = 4,
    Exit = 5
}

public enum PresentAnimationTrigger
{
    OnClick = 0,
    WithPrevious = 1,
    AfterPrevious = 2
}

public enum PresentEasingKind
{
    Linear = 0,
    EaseIn = 1,
    EaseOut = 2,
    EaseInOut = 3,
    Spring = 4
}

public enum PresentMotionDirection
{
    None = 0,
    Left = 1,
    Right = 2,
    Up = 3,
    Down = 4
}

public enum PresentTextHorizontalAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
    Justify = 3
}

public enum PresentTextVerticalAlignment
{
    Top = 0,
    Middle = 1,
    Bottom = 2
}

public sealed class PresentSlideSize
{
    public PresentSlideSizePreset Preset { get; set; } = PresentSlideSizePreset.Widescreen16By9;
    public double WidthInches { get; set; } = 13.333333;
    public double HeightInches { get; set; } = 7.5;

    public static PresentSlideSize Widescreen() => new();
    public static PresentSlideSize Standard() => new()
    {
        Preset = PresentSlideSizePreset.Standard4By3,
        WidthInches = 10,
        HeightInches = 7.5
    };
    public static PresentSlideSize Portrait() => new()
    {
        Preset = PresentSlideSizePreset.Portrait9By16,
        WidthInches = 7.5,
        HeightInches = 13.333333
    };

    public void Normalize()
    {
        if (Preset == PresentSlideSizePreset.Widescreen16By9)
        {
            WidthInches = 13.333333;
            HeightInches = 7.5;
            return;
        }
        if (Preset == PresentSlideSizePreset.Standard4By3)
        {
            WidthInches = 10;
            HeightInches = 7.5;
            return;
        }
        if (Preset == PresentSlideSizePreset.Portrait9By16)
        {
            WidthInches = 7.5;
            HeightInches = 13.333333;
            return;
        }

        WidthInches = double.IsFinite(WidthInches) ? Math.Clamp(WidthInches, 1, 100) : 13.333333;
        HeightInches = double.IsFinite(HeightInches) ? Math.Clamp(HeightInches, 1, 100) : 7.5;
    }
}

public sealed class PresentTheme
{
    public string Name { get; set; } = "Haven";
    public string HeadingFontFamily { get; set; } = "Aptos Display";
    public string BodyFontFamily { get; set; } = "Aptos";
    public PresentThemeColors Colors { get; set; } = new();
    public PresentBackground Background { get; set; } = new();

    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Haven" : Name.Trim();
        HeadingFontFamily = string.IsNullOrWhiteSpace(HeadingFontFamily) ? "Aptos Display" : HeadingFontFamily.Trim();
        BodyFontFamily = string.IsNullOrWhiteSpace(BodyFontFamily) ? "Aptos" : BodyFontFamily.Trim();
        Colors ??= new PresentThemeColors();
        Background ??= new PresentBackground();
        Colors.Normalize();
        Background.Normalize();
    }
}

public sealed class PresentThemeColors
{
    public string Background { get; set; } = "#FFFFFF";
    public string Foreground { get; set; } = "#1F1F1F";
    public string Accent1 { get; set; } = "#E65F42";
    public string Accent2 { get; set; } = "#4F7CAC";
    public string Accent3 { get; set; } = "#6A9A6B";
    public string Accent4 { get; set; } = "#8C6FB3";
    public string Accent5 { get; set; } = "#C28A3D";
    public string Accent6 { get; set; } = "#4F9A96";

    public void Normalize()
    {
        Background = NormalizeColor(Background, "#FFFFFF");
        Foreground = NormalizeColor(Foreground, "#1F1F1F");
        Accent1 = NormalizeColor(Accent1, "#E65F42");
        Accent2 = NormalizeColor(Accent2, "#4F7CAC");
        Accent3 = NormalizeColor(Accent3, "#6A9A6B");
        Accent4 = NormalizeColor(Accent4, "#8C6FB3");
        Accent5 = NormalizeColor(Accent5, "#C28A3D");
        Accent6 = NormalizeColor(Accent6, "#4F9A96");
    }

    private static string NormalizeColor(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

public sealed class PresentBackground
{
    public PresentBackgroundKind Kind { get; set; } = PresentBackgroundKind.Theme;
    public string Color { get; set; } = string.Empty;
    public string AssetId { get; set; } = string.Empty;

    public void Normalize()
    {
        Color ??= string.Empty;
        AssetId ??= string.Empty;
    }
}


/// <summary>s8.B.c.vii variant branch: alternative authored content with a
/// recorded common base for three-way compare/merge. The active branch's
/// working slides live on the document; inactive branches keep snapshots.</summary>
public sealed class PresentVariantBranch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Main";
    public Guid? ParentVariantId { get; set; }
    public long BaseRevision { get; set; }
    public long Revision { get; set; } = 1;
    public bool Archived { get; set; }
    public List<PresentSlide> Slides { get; set; } = [];
    public List<PresentSlide> BaseSlides { get; set; } = [];

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name = string.IsNullOrWhiteSpace(Name) ? "Variant" : Name.Trim();
        Slides ??= [];
        BaseSlides ??= [];
        for (var index = 0; index < Slides.Count; index++)
        {
            Slides[index] ??= PresentSlide.Create(index);
            Slides[index].Normalize(index);
        }
        for (var index = 0; index < BaseSlides.Count; index++)
        {
            BaseSlides[index] ??= PresentSlide.Create(index);
            BaseSlides[index].Normalize(index);
        }
        if (Revision < 1) Revision = 1;
    }
}

/// <summary>s8.B.c.ii.4 master: inherited background and placeholder geometry
/// for its child layouts. Slides/layouts keep explicit overrides separately.</summary>
public sealed class PresentMasterDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Main master";
    public string BackgroundColor { get; set; } = string.Empty;
    public List<PresentLayoutPlaceholder> Placeholders { get; set; } = [];

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name = string.IsNullOrWhiteSpace(Name) ? "Main master" : Name.Trim();
        BackgroundColor ??= string.Empty;
        Placeholders ??= [];
        foreach (var placeholder in Placeholders) placeholder?.Normalize();
    }
}

public sealed class PresentLayoutDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Blank";
    public Guid? MasterId { get; set; }
    public List<PresentLayoutPlaceholder> Placeholders { get; set; } = [];

    public static PresentLayoutDefinition CreateTitleAndContent() => new()
    {
        Name = "Title and content",
        Placeholders =
        [
            new PresentLayoutPlaceholder
            {
                Kind = PresentPlaceholderKind.Title, Role = "title",
                X = 0.06, Y = 0.055, Width = 0.88, Height = 0.16
            },
            new PresentLayoutPlaceholder
            {
                Kind = PresentPlaceholderKind.Body, Role = PresentElementRoles.Body,
                X = 0.08, Y = 0.25, Width = 0.84, Height = 0.58
            }
        ]
    };

    public static PresentLayoutDefinition CreateBlank() => new() { Name = "Blank" };

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name = string.IsNullOrWhiteSpace(Name) ? "Layout" : Name.Trim();
        Placeholders ??= [];
        foreach (var placeholder in Placeholders) placeholder?.Normalize();
    }
}

public sealed class PresentLayoutPlaceholder
{
    public PresentPlaceholderKind Kind { get; set; } = PresentPlaceholderKind.Content;
    public string Role { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1;
    public double Height { get; set; } = 1;
    /// <summary>False once this layout placeholder was explicitly edited
    /// (ii.4 override); master placeholder edits cascade only while true.
    /// Missing in older files defaults to inheriting.</summary>
    public bool InheritsFromMaster { get; set; } = true;

    public void Normalize()
    {
        Role ??= string.Empty;
        X = ClampUnit(X);
        Y = ClampUnit(Y);
        Width = ClampSize(Width);
        Height = ClampSize(Height);
    }

    private static double ClampUnit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    private static double ClampSize(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.01, 1) : 0.1;
}

public sealed class PresentSection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Section";

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name = string.IsNullOrWhiteSpace(Name) ? "Section" : Name.Trim();
    }
}

public sealed class PresentTransition
{
    public PresentTransitionKind Kind { get; set; }
    public double DurationSeconds { get; set; }
    public PresentEasingKind Easing { get; set; } = PresentEasingKind.EaseInOut;
    public PresentMotionDirection Direction { get; set; }

    public void Normalize()
    {
        // s8.B.c.iv.3: zero duration is a valid instantaneous transition for
        // any kind; only non-finite values fall back to the .35s default.
        if (!double.IsFinite(DurationSeconds)) DurationSeconds = .35;
        DurationSeconds = Kind == PresentTransitionKind.None
            ? 0
            : Math.Clamp(DurationSeconds, 0, 30);
    }
}


/// <summary>s8.B.c.v Actions graph node kinds. Transitions are the simple
/// editor view of the Crossfade/NavigationRequest region owned per slide.</summary>
public enum PresentActionNodeKind
{
    SlideEntry = 0,
    NavigationRequest = 1,
    Crossfade = 2,
    Sequence = 3,
    Wait = 4,
    AdvanceToSlide = 5,
    ChangeProperty = 6,
    MediaStart = 7,
    MediaStop = 8
}

public sealed class PresentActionNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PresentActionNodeKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public Guid? TargetSlideId { get; set; }
    public Guid? TargetElementId { get; set; }
    public string PropertyName { get; set; } = string.Empty;
    public double DurationSeconds { get; set; }
    public PresentEasingKind Easing { get; set; } = PresentEasingKind.EaseInOut;
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Set only for nodes generated from a slide transition (iv.2).</summary>
    public Guid? OwnerSlideId { get; set; }

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Name ??= string.Empty;
        PropertyName ??= string.Empty;
        DurationSeconds = double.IsFinite(DurationSeconds) ? Math.Clamp(DurationSeconds, 0, 120) : 0;
        X = double.IsFinite(X) ? X : 0;
        Y = double.IsFinite(Y) ? Y : 0;
    }
}

public sealed class PresentActionEdge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FromNodeId { get; set; }
    public string FromPort { get; set; } = string.Empty;
    public Guid ToNodeId { get; set; }
    public string ToPort { get; set; } = string.Empty;

    public void Normalize()
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        FromPort ??= string.Empty;
        ToPort ??= string.Empty;
    }
}

public sealed class PresentActionGraph
{
    public List<PresentActionNode> Nodes { get; set; } = [];
    public List<PresentActionEdge> Edges { get; set; } = [];
    public long Revision { get; set; } = 1;

    public void Normalize()
    {
        Nodes ??= [];
        Edges ??= [];
        foreach (var node in Nodes) node?.Normalize();
        foreach (var edge in Edges) edge?.Normalize();
        Nodes.RemoveAll(node => node is null);
        Edges.RemoveAll(edge => edge is null);
        var nodeIds = Nodes.Select(node => node.Id).ToHashSet();
        Edges.RemoveAll(edge => !nodeIds.Contains(edge.FromNodeId) || !nodeIds.Contains(edge.ToNodeId));
        if (Revision < 1) Revision = 1;
    }
}

/// <summary>Typed port compatibility for the Actions graph (v.4).</summary>
public static class PresentActionPorts
{
    public static IReadOnlyList<string> Inputs(PresentActionNodeKind kind) => kind switch
    {
        PresentActionNodeKind.SlideEntry => [],
        PresentActionNodeKind.NavigationRequest => ["event"],
        PresentActionNodeKind.Crossfade => ["navigation", "event"],
        _ => ["event", "completion", "navigation"]
    };

    public static IReadOnlyList<string> Outputs(PresentActionNodeKind kind) => kind switch
    {
        PresentActionNodeKind.SlideEntry => ["event"],
        PresentActionNodeKind.NavigationRequest => ["navigation"],
        _ => ["completion"]
    };

    public static bool Compatible(PresentActionNodeKind from, string fromPort,
        PresentActionNodeKind to, string toPort) =>
        Outputs(from).Contains(fromPort) && Inputs(to).Contains(toPort);

    public static (string FromPort, string ToPort)? FirstCompatible(
        PresentActionNodeKind from, PresentActionNodeKind to)
    {
        foreach (var output in Outputs(from))
        foreach (var input in Inputs(to))
            if (output == input || output == "event" && input == "navigation" || output == "navigation" && input == "event")
                return (output, input);
        // Event/completion chain: entry flows into completion inputs.
        if (Outputs(from).Contains("event") && Inputs(to).Count > 0) return ("event", Inputs(to)[0]);
        if (Outputs(from).Contains("navigation") && Inputs(to).Count > 0) return ("navigation", Inputs(to)[0]);
        return null;
    }
}

public sealed class PresentAnimationCue
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TargetElementId { get; set; }
    public PresentAnimationEffect Effect { get; set; } = PresentAnimationEffect.Appear;
    public PresentAnimationTrigger Trigger { get; set; } = PresentAnimationTrigger.OnClick;
    public int Order { get; set; }
    public double DelaySeconds { get; set; }
    public double DurationSeconds { get; set; } = 0.35;
    public PresentEasingKind Easing { get; set; } = PresentEasingKind.EaseInOut;
    public PresentMotionDirection Direction { get; set; }

    public void Normalize(int order)
    {
        if (Id == Guid.Empty) Id = Guid.NewGuid();
        Order = order;
        DelaySeconds = double.IsFinite(DelaySeconds) ? Math.Clamp(DelaySeconds, 0, 120) : 0;
        DurationSeconds = double.IsFinite(DurationSeconds)
            ? Math.Clamp(DurationSeconds <= 0 ? 0.35 : DurationSeconds, 0.01, 120)
            : 0.35;
    }
}

public sealed class PresentElementStyle
{
    public string FillColor { get; set; } = string.Empty;
    public string StrokeColor { get; set; } = string.Empty;
    public double StrokeWidth { get; set; }
    public double CornerRadius { get; set; }
    public bool Shadow { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PresentShadowStyle? ShadowStyle { get; set; }

    public void Normalize()
    {
        FillColor ??= string.Empty;
        StrokeColor ??= string.Empty;
        StrokeWidth = double.IsFinite(StrokeWidth) ? Math.Clamp(StrokeWidth, 0, 100) : 0;
        CornerRadius = double.IsFinite(CornerRadius) ? Math.Clamp(CornerRadius, 0, 1) : 0;
        ShadowStyle?.Normalize();
    }
}

/// <summary>An authored outer shadow in document pixels (96 pixels per inch).</summary>
public sealed class PresentShadowStyle
{
    public string Color { get; set; } = "#59000000";
    public double Blur { get; set; }
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public bool RotateWithShape { get; set; }

    public void Normalize()
    {
        Color ??= "#59000000";
        Blur = double.IsFinite(Blur) ? Math.Clamp(Blur, 0, 1000) : 0;
        OffsetX = double.IsFinite(OffsetX) ? Math.Clamp(OffsetX, -10000, 10000) : 0;
        OffsetY = double.IsFinite(OffsetY) ? Math.Clamp(OffsetY, -10000, 10000) : 0;
    }
}

public sealed class PresentTextStyle
{
    public PresentTextStyle Copy() => (PresentTextStyle)MemberwiseClone();

    public string FontFamily { get; set; } = string.Empty;
    public double FontSizePoints { get; set; } = 22;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public string Color { get; set; } = string.Empty;
    public PresentTextHorizontalAlignment HorizontalAlignment { get; set; }
    public PresentTextVerticalAlignment VerticalAlignment { get; set; }

    public void Normalize()
    {
        FontFamily ??= string.Empty;
        Color ??= string.Empty;
        FontSizePoints = double.IsFinite(FontSizePoints)
            ? Math.Clamp(FontSizePoints <= 0 ? 22 : FontSizePoints, 1, 400)
            : 22;
    }
}

/// <summary>ii.9 range formatting: a styled segment of an element's plain
/// text. Element.Text remains the canonical plain-text concatenation.</summary>
public sealed class PresentTextRunData : IDocumentTextRun
{
    public string Text { get; set; } = string.Empty;
    public PresentTextStyle Style { get; set; } = new();

    public void Normalize()
    {
        Text ??= string.Empty;
        Style ??= new PresentTextStyle();
        Style.Normalize();
    }
}

public sealed class PresentMediaSettings
{
    public string MimeType { get; set; } = string.Empty;
    public bool AutoPlay { get; set; }
    public bool Loop { get; set; }
    public double StartSeconds { get; set; }
    public double? EndSeconds { get; set; }

    public void Normalize()
    {
        MimeType ??= string.Empty;
        StartSeconds = double.IsFinite(StartSeconds) ? Math.Max(0, StartSeconds) : 0;
        if (EndSeconds is { } end)
            EndSeconds = double.IsFinite(end) ? Math.Max(StartSeconds, end) : null;
    }
}

public sealed record PresentObjectNode(PresentElement Element, IReadOnlyList<PresentObjectNode> Children);

public static class PresentObjectTree
{
    public static IReadOnlyList<PresentObjectNode> Build(PresentSlide slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        return BuildChildren(slide.Elements ?? [], null, new HashSet<Guid>());
    }

    private static IReadOnlyList<PresentObjectNode> BuildChildren(
        IReadOnlyList<PresentElement> elements, Guid? parentId, HashSet<Guid> ancestry)
    {
        var result = new List<PresentObjectNode>();
        foreach (var element in elements.Where(item => item.ParentGroupId == parentId).OrderBy(item => item.Order))
        {
            if (!ancestry.Add(element.Id)) continue;
            var children = BuildChildren(elements, element.Id, ancestry);
            ancestry.Remove(element.Id);
            result.Add(new PresentObjectNode(element, children));
        }
        return result;
    }
}
