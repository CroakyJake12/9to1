using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Work;

/// <summary>Common authoring and slide-preview paint path. Text, selection and pointer
/// hit testing share the actual shaped paragraph and the same content inset.</summary>
internal static class WorkTableRenderer
{
    public static HavenParagraphLayout Shape(DocumentCellLayout cell, double scale)
    {
        var format = cell.Cell.Format;
        var alignment = format?.Alignment.ToLowerInvariant() switch
        {
            "center" => HavenParagraphAlignment.Center,
            "right" => HavenParagraphAlignment.Right,
            "justify" => HavenParagraphAlignment.Justify,
            _ => HavenParagraphAlignment.Left
        };
        var fill = Brush(cell.Background, DocumentTable.Paper);
        var ink = string.IsNullOrWhiteSpace(cell.Foreground)
            ? Contrast(fill) : Brush(cell.Foreground, DocumentTable.Ink);
        return HavenSceneControl.ShapeParagraph([new HavenParagraphRun(cell.Cell.Text, "Montserrat",
            Math.Max(1, DocumentTable.TextSize * scale), cell.Header || format?.Bold == true ? 600 : 400,
            format?.Italic == true, ink, Underline: format?.Underline == true)],
            Math.Max(1, cell.Width - 12 * scale), alignment: alignment);
    }

    private static HavenSolidBrush Brush(string? value, string fallback)
    {
        if (!Avalonia.Media.Color.TryParse(value ?? "", out var colour) || colour.A == 0)
            colour = Avalonia.Media.Color.Parse(fallback);
        return new(colour.A, colour.R, colour.G, colour.B);
    }

    private static HavenSolidBrush Contrast(HavenSolidBrush fill)
    {
        static double Linear(byte channel)
        {
            var c = channel / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        var luminance = .2126 * Linear(fill.R) + .7152 * Linear(fill.G) + .0722 * Linear(fill.B);
        return luminance > .179 ? Brush(DocumentTable.Ink, DocumentTable.Ink) : Brush(DocumentTable.Paper, DocumentTable.Paper);
    }

    public static HavenPoint Origin(DocumentCellLayout cell, HavenRect rect, HavenParagraphLayout paragraph, double scale)
    {
        var space = Math.Max(0, rect.Height - 8 * scale - paragraph.Size.Height);
        var offset = cell.Cell.VerticalAlignment?.ToLowerInvariant() switch
        {
            "top" => 0, "bottom" => space, _ => space / 2
        };
        return new(rect.X + 6 * scale, rect.Y + 4 * scale + offset);
    }

    public static void Draw(HavenDrawingContext context, DocumentCellLayout cell, HavenRect rect,
        HavenParagraphLayout paragraph, double scale, double opacity, bool selected = false,
        int? caret = null, (int Start, int Length)? selection = null)
    {
        var run = paragraph.Runs[0];
        var text = new HavenTextLayout(paragraph.Text, run.FontFamily, run.FontSize, run.FontWeight,
            Math.Max(1, rect.Width - 12 * scale), Italic: run.Italic)
        {
            Paragraph = paragraph, ParagraphOrigin = Origin(cell, rect, paragraph, scale),
            ParagraphLength = paragraph.Text.Length
        };
        context.Add(new HavenFillRoundedRectCommand(rect, Brush(cell.Background, DocumentTable.Paper), 0, opacity));
        if (selected)
            context.Add(new HavenFillRoundedRectCommand(rect, new HavenTokenBrush("Accent"), 0, opacity * .1));
        context.Add(new HavenPushClipCommand(rect));
        if (selection is { Length: > 0 } range && range.Start >= 0 && range.Start + range.Length <= paragraph.Text.Length)
            context.Add(new HavenTextSelectionCommand(rect, text, range.Start, range.Length, new HavenTokenBrush("Accent"), opacity * .4));
        context.Add(new HavenTextCommand(rect, text, run.Foreground, opacity));
        if (caret is { } index)
            context.Add(new HavenCaretCommand(rect, text, run.Foreground, opacity)
                { FullLayout = text, CaretIndex = Math.Clamp(index, 0, paragraph.Text.Length) });
        context.Add(new HavenPopClipCommand(rect));
        if (selected || cell.LineWidth > 0)
            context.Add(new HavenStrokeRoundedRectCommand(rect, new HavenPen(
                selected ? new HavenTokenBrush("Accent") : Brush(cell.Border, DocumentTable.Rule),
                selected ? 2 : Math.Min(cell.LineWidth, 16 * scale)), 0, opacity));
    }
}
