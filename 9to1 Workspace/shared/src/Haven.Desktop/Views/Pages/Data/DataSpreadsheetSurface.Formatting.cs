using System.Globalization;
using Haven.Core;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Data;

internal sealed partial class DataSpreadsheetSurface
{
    private void DrawFormattedCell(HavenDrawingContext context, DataCell? cell, HavenRect rect, string rawValue, bool selected, bool active, double opacity)
    {
        var fill = Paint(cell, DataCellFormatMetadata.Fill, "");
        if (fill.Length > 0) context.Add(new HavenFillRoundedRectCommand(rect, new HavenTokenBrush(fill), 0, opacity * .72));
        if (selected)
            context.Add(new HavenFillRoundedRectCommand(rect, new HavenTokenBrush("AccentSubtle"), 0, opacity * (active ? .45 : 1)));

        var border = active ? "Accent" : Paint(cell, DataCellFormatMetadata.Border, "Border");
        var outline = active ? new HavenRect(rect.X + 1, rect.Y + 1, Math.Max(0, rect.Width - 2), Math.Max(0, rect.Height - 2)) : rect;
        context.Add(new HavenStrokeRoundedRectCommand(outline, new HavenPen(new HavenTokenBrush(border), active ? 2 : 1), 0, opacity));

        var editing = active && _editing;
        var value = editing ? rawValue : FormatValue(cell, rawValue);
        if (string.IsNullOrEmpty(value)) return;
        var family = CellMetadata(cell, DataCellFormatMetadata.FontFamily);
        if (string.IsNullOrWhiteSpace(family)) family = "Montserrat";
        var size = Zoom * (double.TryParse(CellMetadata(cell, DataCellFormatMetadata.FontSize), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsedSize) && double.IsFinite(parsedSize) ? Math.Clamp(parsedSize, 7, 72) : 12);
        var weight = int.TryParse(CellMetadata(cell, DataCellFormatMetadata.FontWeight), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsedWeight) ? Math.Clamp(parsedWeight, 100, 900) : 500;
        var foreground = Paint(cell, DataCellFormatMetadata.Foreground, "TextPrimary");
        var available = Math.Max(1, rect.Width - 14);
        var alignment = CellMetadata(cell, DataCellFormatMetadata.HorizontalAlignment).ToLowerInvariant() switch
        {
            "center" => HavenParagraphAlignment.Center, "right" => HavenParagraphAlignment.Right,
            "" when !editing && (cell?.Kind == DataCellKind.Number || cell?.Kind == DataCellKind.Formula &&
                double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) => HavenParagraphAlignment.Right,
            _ => HavenParagraphAlignment.Left
        };
        var text = new HavenTextLayout(value, family, size, weight, available, true,
            CellMetadata(cell, DataCellFormatMetadata.Italic) == "true")
        {
            SingleLineEllipsis = true, Alignment = alignment,
            Underline = CellMetadata(cell, DataCellFormatMetadata.Underline) == "true"
        };
        var textRect = new HavenRect(rect.X + 7, rect.Y, available, rect.Height);
        var clip = size * 1.6 > rect.Height || rect.Width < 18;
        if (clip) context.Add(new HavenPushClipCommand(rect));
        context.Add(new HavenTextCommand(textRect, text, new HavenTokenBrush(foreground), opacity));
        if (clip) context.Add(new HavenPopClipCommand(rect));
    }

    // Workbook metadata is document data, never an arbitrary application resource key.
    private static string Paint(DataCell? cell, string key, string fallback) => CellMetadata(cell, key) switch
    {
        "AccentSoft" => "AccentSubtle",
        "Accent" or "AccentSubtle" or "AccentSecondary" or "AccentMuted" or "Surface" or "SurfaceRaised" or
        "SurfaceSecondary" or "TextPrimary" or "TextSecondary" or "TextMuted" or "TextOnAccent" or "Border" or
        "Danger" or "Warning" or "Transparent" => CellMetadata(cell, key),
        _ => fallback
    };

    private static string FormatValue(DataCell? cell, string value)
    {
        if (cell is null || string.IsNullOrEmpty(value)) return value;
        var format = CellMetadata(cell, DataCellFormatMetadata.NumberFormat).Trim().ToLowerInvariant();
        if (format.Length == 0) return value;
        if (format == "date" && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)) return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number)) return value;
        return format switch
        {
            "0" or "integer" => number.ToString("0", CultureInfo.InvariantCulture),
            "0.00" or "decimal" => number.ToString("0.00", CultureInfo.InvariantCulture),
            "percent" or "0%" => number.ToString("0%", CultureInfo.InvariantCulture),
            "currency" or "gbp" => number.ToString("£0.00", CultureInfo.InvariantCulture),
            _ => value
        };
    }

    private static string CellMetadata(DataCell? cell, string key) => cell is not null && cell.Metadata.TryGetValue(key, out var value) ? value : string.Empty;
}
