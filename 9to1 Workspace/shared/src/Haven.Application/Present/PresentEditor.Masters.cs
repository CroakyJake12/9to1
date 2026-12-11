using Haven.Core;

namespace Haven.Application;

/// <summary>s8.B.c.ii.4 masters: inherited background + placeholder geometry
/// with explicit per-slide/per-layout overrides retained separately.</summary>
public sealed partial class PresentEditor
{
    public PresentMasterDefinition? MasterOfLayout(Guid layoutId) =>
        Document.Layouts.FirstOrDefault(layout => layout.Id == layoutId)?.MasterId is { } masterId
            ? Document.Masters.FirstOrDefault(master => master.Id == masterId)
            : null;

    /// <summary>The background a slide actually renders with: its own solid/
/// image background wins, then its layout master's, then the theme.</summary>
    public (PresentBackgroundKind Kind, string Color, string AssetId, bool FromMaster) EffectiveSlideBackground(Guid slideId)
    {
        var slide = RequireSlide(slideId);
        if (slide.Background.Kind != PresentBackgroundKind.Theme)
            return (slide.Background.Kind, slide.Background.Color, slide.Background.AssetId, false);
        if (MasterOfLayout(slide.LayoutId ?? Guid.Empty) is { BackgroundColor: { Length: > 0 } color })
            return (PresentBackgroundKind.Solid, color, string.Empty, true);
        return (PresentBackgroundKind.Theme, string.Empty, string.Empty, false);
    }

    /// <summary>Slides inheriting this master's background (no own solid/image override).</summary>
    public IReadOnlyList<Guid> InheritingSlides(Guid masterId)
    {
        var layoutIds = Document.Layouts.Where(layout => layout.MasterId == masterId).Select(layout => layout.Id).ToHashSet();
        return Document.Slides
            .Where(slide => slide.LayoutId is { } layoutId && layoutIds.Contains(layoutId)
                && slide.Background.Kind == PresentBackgroundKind.Theme)
            .Select(slide => slide.Id).ToArray();
    }

    public bool SetMasterBackground(Guid masterId, string? color)
    {
        var master = RequireMaster(masterId);
        var next = string.IsNullOrWhiteSpace(color) ? string.Empty : color.Trim();
        if (string.Equals(master.BackgroundColor, next, StringComparison.OrdinalIgnoreCase)) return false;
        Mutate(() => master.BackgroundColor = next);
        return true;
    }

    public bool RenameMaster(Guid masterId, string? name)
    {
        var master = RequireMaster(masterId);
        var next = (name ?? string.Empty).Trim();
        if (next.Length == 0 || string.Equals(master.Name, next, StringComparison.Ordinal)) return false;
        Mutate(() => master.Name = next);
        return true;
    }

    public PresentMasterDefinition CreateMaster(string? name, Guid? copyPlaceholdersFromMasterId = null)
    {
        var source = copyPlaceholdersFromMasterId is { } sourceId
            ? RequireMaster(sourceId)
            : Document.Masters.FirstOrDefault();
        PresentMasterDefinition created = null!;
        Mutate(() =>
        {
            created = new PresentMasterDefinition
            {
                Name = string.IsNullOrWhiteSpace(name) ? "New master" : name.Trim(),
                BackgroundColor = source?.BackgroundColor ?? string.Empty,
                Placeholders = source?.Placeholders.Select(placeholder => new PresentLayoutPlaceholder
                {
                    Kind = placeholder.Kind, Role = placeholder.Role,
                    X = placeholder.X, Y = placeholder.Y, Width = placeholder.Width, Height = placeholder.Height,
                    InheritsFromMaster = true
                }).ToList() ?? []
            };
            Document.Masters.Add(created);
        });
        return created;
    }

    public bool SetLayoutMaster(Guid layoutId, Guid masterId)
    {
        var layout = Document.Layouts.FirstOrDefault(value => value.Id == layoutId)
            ?? throw new ArgumentOutOfRangeException(nameof(layoutId));
        _ = RequireMaster(masterId);
        if (layout.MasterId == masterId) return false;
        Mutate(() => layout.MasterId = masterId);
        return true;
    }

    /// <summary>Edits a master placeholder and cascades the geometry to every
    /// child layout placeholder with the same role that still inherits.
    /// Layouts with an explicit override keep their geometry. Returns the
    /// number of layout placeholders updated.</summary>
    public int SetMasterPlaceholderGeometry(Guid masterId, string role,
        double x, double y, double width, double height)
    {
        var master = RequireMaster(masterId);
        if (!IsFinite(x, y, width, height) || width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Master placeholder geometry must be finite with positive size.");
        var placeholder = master.Placeholders.FirstOrDefault(value =>
                string.Equals(value.Role, role, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentOutOfRangeException(nameof(role), "No master placeholder with this role.");
        var updated = 0;
        Mutate(() =>
        {
            placeholder.X = Math.Clamp(x, 0, 1);
            placeholder.Y = Math.Clamp(y, 0, 1);
            placeholder.Width = Math.Clamp(width, .001, 1);
            placeholder.Height = Math.Clamp(height, .001, 1);
            foreach (var layout in Document.Layouts.Where(value => value.MasterId == masterId))
            foreach (var candidate in layout.Placeholders.Where(value =>
                         value.InheritsFromMaster
                         && string.Equals(value.Role, role, StringComparison.OrdinalIgnoreCase)))
            {
                candidate.X = placeholder.X;
                candidate.Y = placeholder.Y;
                candidate.Width = placeholder.Width;
                candidate.Height = placeholder.Height;
                updated++;
            }
        });
        return updated;
    }

    /// <summary>Explicitly edits one layout placeholder, marking it an override
    /// so later master edits no longer cascade into it.</summary>
    public bool SetLayoutPlaceholderGeometry(Guid layoutId, string role,
        double x, double y, double width, double height)
    {
        var layout = Document.Layouts.FirstOrDefault(value => value.Id == layoutId)
            ?? throw new ArgumentOutOfRangeException(nameof(layoutId));
        if (!IsFinite(x, y, width, height) || width <= 0 || height <= 0) return false;
        var placeholder = layout.Placeholders.FirstOrDefault(value =>
                string.Equals(value.Role, role, StringComparison.OrdinalIgnoreCase));
        if (placeholder is null) return false;
        Mutate(() =>
        {
            placeholder.X = Math.Clamp(x, 0, 1);
            placeholder.Y = Math.Clamp(y, 0, 1);
            placeholder.Width = Math.Clamp(width, .001, 1);
            placeholder.Height = Math.Clamp(height, .001, 1);
            placeholder.InheritsFromMaster = false;
        });
        return true;
    }

    private PresentMasterDefinition RequireMaster(Guid masterId) =>
        Document.Masters.FirstOrDefault(master => master.Id == masterId)
        ?? throw new ArgumentOutOfRangeException(nameof(masterId), "Unknown presentation master.");

    private static bool IsFinite(params double[] values) => values.All(double.IsFinite);
}
