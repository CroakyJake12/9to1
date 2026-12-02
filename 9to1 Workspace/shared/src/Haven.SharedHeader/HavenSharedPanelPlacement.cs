using Avalonia;
using Avalonia.Layout;

namespace Haven.SharedHeader;

/// <summary>Geometry for the compact model picker in the authored shared shell.
/// Inputs are actual Avalonia bounds; outputs are authored logical metrics so the
/// CUI interface-scale projection applies scale exactly once.</summary>
public readonly record struct HavenSharedPanelPlacement(
    Thickness Margin, VerticalAlignment VerticalAlignment, double MaxWidth, double MaxHeight)
{
    public static HavenSharedPanelPlacement Compact(Size viewport, Rect? opener, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        if (!double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height)
            || viewport.Width <= 0 || viewport.Height <= 0)
            return new(new Thickness(12, 84, 12, 12), VerticalAlignment.Top, 360, 420);

        var width = viewport.Width / scale;
        var height = viewport.Height / scale;
        // Atlas v6: desktop compact width 360; the product-container rule at
        // 550 logical units replaces fixed width with both 12-unit side insets.
        // Scale is removed above so the breakpoint follows the authored space.
        var insetX = Math.Min(12, width / 4);
        var insetY = Math.Min(12, height / 4);
        var availableWidth = width - 2 * insetX;
        var panelWidth = width <= 550 ? availableWidth : Math.Min(360, availableWidth);
        var valid = opener is { } anchor && double.IsFinite(anchor.X) && double.IsFinite(anchor.Y)
            && double.IsFinite(anchor.Width) && double.IsFinite(anchor.Height)
            && anchor.Width > 0 && anchor.Height > 0
            && anchor.Right > 0 && anchor.Left < viewport.Width
            && anchor.Bottom > 0 && anchor.Top < viewport.Height;
        var right = valid ? opener!.Value.Right / scale : width - insetX;
        var left = Math.Clamp(right - panelWidth, insetX, Math.Max(insetX, width - insetX - panelWidth));
        var top = valid ? Math.Clamp(opener!.Value.Top / scale, 0, height) : 0;
        var bottom = valid ? Math.Clamp(opener!.Value.Bottom / scale, 0, height) : 0;
        var gap = Math.Min(8, height / 8);
        var belowStart = Math.Min(height - insetY, Math.Max(insetY, bottom + gap));
        var aboveEnd = Math.Max(insetY, Math.Min(height - insetY, top - gap));
        var below = height - insetY - belowStart;
        var above = aboveEnd - insetY;
        // Use the larger side when the normal downward placement has less room.
        // If the trigger covers the viewport, retain a reachable contained panel.
        if (Math.Max(below, above) <= 0)
            return new(new Thickness(left, insetY, width - left - panelWidth, insetY),
                VerticalAlignment.Top, panelWidth, height - 2 * insetY);
        return above > below
            ? new(new Thickness(left, insetY, width - left - panelWidth, height - aboveEnd),
                VerticalAlignment.Bottom, panelWidth, above)
            : new(new Thickness(left, belowStart, width - left - panelWidth, insetY),
                VerticalAlignment.Top, panelWidth, below);
    }
}
