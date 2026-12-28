using Haven.Core;

namespace Haven.Application;

/// <summary>A paper draft, in points. The preview and editor share the same
/// measurements. Only an explicit Apply writes to the captured scope.</summary>
public sealed record WritePageLayout(double Width, double Height, double Top, double Bottom, double Left, double Right,
    double[] Weights, double Gap, bool Numbered, string NumberFormat, int StartNumber)
{
    public static WritePageLayout From(NotesPageSetup setup) => new(
        setup.WidthPoints, setup.HeightPoints, setup.MarginTopPoints, setup.MarginBottomPoints,
        setup.MarginLeftPoints, setup.MarginRightPoints,
        setup.ColumnWeights is { Length: >= 2 and <= 6 } weights ? weights.ToArray() : [1d],
        setup.ColumnGapPoints ?? 18, setup.ShowPageNumbers, setup.PageNumberFormat, setup.PageNumberStart);

    public string? Error()
    {
        if (!double.IsFinite(Width) || !double.IsFinite(Height) || Width is < 72 or > 5760 || Height is < 72 or > 5760)
            return "Paper sides must be between 1 and 80 inches.";
        if (new[] { Left, Right, Top, Bottom }.Any(m => !double.IsFinite(m) || m is < 0 or > 1000))
            return "Enter margins from 0 to 1,000 points.";
        if (Height - Top - Bottom < 60 || Width - Left - Right < 60)
            return "Reduce the margins to leave room for text.";
        if (Weights.Length is < 1 or > 6 || Weights.Any(w => !double.IsFinite(w) || w is <= 0 or > 5760))
            return "Use positive widths for up to six columns.";
        if (Weights.Length > 1 && (!double.IsFinite(Gap) || Gap is < 0 or > 1000 || ColumnWidths().Min() < 60))
            return "Reduce the gap or give each column at least 60 pt.";
        if (Numbered && StartNumber is < 1 or > 100000)
            return "Start numbering between 1 and 100,000.";
        if (NumberFormat is not ("Decimal" or "LowerRoman" or "UpperRoman" or "LowerAlpha" or "UpperAlpha"))
            return "Choose a page number format.";
        return null;
    }

    public double[] ColumnWidths()
    {
        if (Weights.Length <= 1) return [Width - Left - Right];
        var available = Width - Left - Right - Gap * (Weights.Length - 1);
        var total = Weights.Sum();
        return Weights.Select(w => available * w / total).ToArray();
    }

    internal void Apply(NotesPageSetup setup)
    {
        setup.WidthPoints = Width;
        setup.HeightPoints = Height;
        setup.Orientation = Width > Height ? "Landscape" : "Portrait";
        setup.MarginTopPoints = Top;
        setup.MarginBottomPoints = Bottom;
        setup.MarginLeftPoints = Left;
        setup.MarginRightPoints = Right;
        setup.ColumnWeights = Weights.Length > 1 ? Weights.ToArray() : null;
        setup.ColumnGapPoints = Weights.Length > 1 ? Gap : null;
        setup.ShowPageNumbers = Numbered;
        setup.PageNumberFormat = NumberFormat;
        setup.PageNumberStart = StartNumber;
    }
}

public sealed partial class WriteDocumentEditor
{
    public bool ApplyLayout(WritePageLayout layout, Guid? sectionId, string? header, string? footer)
    {
        if (!AllowsDirectEdit || PageScopeId is not null || layout.Error() is not null) return false;
        var section = sectionId is { } id ? SectionById(id) : null;
        if (sectionId is not null && section is null) return false;
        Mutate(() =>
        {
            if (section is not null)
            {
                section.PageSetup ??= ClonePageSetup(Document.PageSetup);
                layout.Apply(section.PageSetup);
                if (header is not null) section.Header = header;
                if (footer is not null) section.Footer = footer;
                return;
            }
            layout.Apply(Document.PageSetup);
            foreach (var target in Document.Sections)
                if (target.PageSetup is { } custom) layout.Apply(custom);
        }, section is null ? "Changed document layout" : "Changed section layout");
        return true;
    }
}
