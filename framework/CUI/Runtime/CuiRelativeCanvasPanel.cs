using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

public static class CuiCanvasCoordinates
{
    public static Point DefaultAnchor { get; } = new(50, 50);

    public static bool TryParse(string text, out Point point)
    {
        point = default;
        var parts = text.Split(',');
        if (parts.Length != 2 || !Read(parts[0], out var x) || !Read(parts[1], out var y)) return false;
        point = new(x, y);
        return true;

        static bool Read(string piece, out double value)
        {
            piece = piece.Trim();
            if (piece.EndsWith('%')) piece = piece[..^1].TrimEnd();
            return double.TryParse(piece, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value is >= 0 and <= 100;
        }
    }
}

internal enum CuiOverlap { Share, Squash, Stretch, Hide }

internal static class CuiCollisionLayout
{
    internal sealed class Settings
    {
        public Point? Position;
        public CuiOverlap? Event, Effect;
        public readonly Dictionary<string, Thickness> Spacing = new(StringComparer.Ordinal);
    }
    private const string SpacingOverlay = "CUI responsive layout spacing";
    private static readonly ConditionalWeakTable<Control, Settings> Values = new();
    internal static Settings For(Control control) => Values.GetOrCreateValue(control);
    internal static Control Child(Control cell) => (cell as Border)?.Child ?? cell;

    internal static void ValidateParent(Control control, bool requiresCanvas)
    {
        var parent = control.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault();
        if (parent is null) return; // Child insertion validates markup before attachment.
        if (requiresCanvas ? parent.Layout is not CuiRelativeCanvasPanel : parent.Layout is not (CuiRelativeCanvasPanel or CuiOverlapGrid))
            throw new InvalidOperationException(requiresCanvas ? "Position requires a Canvas parent." : "Overlap policies require a Canvas or Grid parent.");
    }

    internal static void Apply(Control control, string name, object? value)
    {
        var metadata = For(control);
        if (name == "Position") metadata.Position = (Point?)value;
        else if (name == "OverlapEvent") metadata.Event = (CuiOverlap?)value;
        else metadata.Effect = (CuiOverlap?)value;
        control.GetVisualAncestors().OfType<Panel>().FirstOrDefault(panel => panel is CuiRelativeCanvasPanel or CuiOverlapGrid)?.InvalidateArrange();
    }

    internal static void SetSpacing(Control control, string name, Thickness? value)
    {
        var settings = For(control);
        if (value is { } defined) settings.Spacing[name] = defined;
        else
        {
            settings.Spacing.Remove(name);
            var property = name[3..];
            if (!settings.Spacing.ContainsKey("Min" + property) && !settings.Spacing.ContainsKey("Max" + property))
                CuiPropertyPresentation.Remove(control, property, CuiPropertyLevel.Overlay, SpacingOverlay);
        }
        control.GetVisualAncestors().OfType<Panel>().FirstOrDefault(panel => panel is CuiRelativeCanvasPanel or CuiOverlapGrid)?.InvalidateMeasure();
    }

    internal static bool HasConstraints(Control cell) => HasPolicies(cell) || For(Child(cell)).Spacing.Count != 0;

    private static (Thickness Authored, Thickness Minimum, Thickness Maximum, Thickness Current)? ReadSpacing(Control control, string name)
    {
        var limits = For(control).Spacing;
        if (!limits.TryGetValue("Min" + name, out var minimum) && !limits.ContainsKey("Max" + name)) return null;
        var unlimited = new Thickness(double.PositiveInfinity);
        var maximum = limits.GetValueOrDefault("Max" + name, unlimited);
        var store = CuiPropertyPresentation.For(control);
        if (!store.Contains(name) || store.ResolveExcluding(name, SpacingOverlay).Value is not Thickness authored ||
            store.Resolve(name).Value is not Thickness current) return null;
        return (authored, minimum, maximum, current);
    }

    internal static Size NaturalSize(Control cell)
    {
        var control = Child(cell);
        var size = cell.DesiredSize;
        foreach (var name in new[] { "Margin", "Padding" })
        {
            if (ReadSpacing(control, name) is not { } s) continue;
            var normal = Bound(s.Authored, s.Minimum, s.Maximum, 1, 1);
            // Use the nominal spacing when testing collision, even if the last
            // arranged frame tightened the live spacing. This avoids resize oscillation.
            size = new Size(Math.Max(0, size.Width + normal.Left + normal.Right - s.Current.Left - s.Current.Right),
                Math.Max(0, size.Height + normal.Top + normal.Bottom - s.Current.Top - s.Current.Bottom));
        }
        return size;
    }

    private static Thickness Bound(Thickness original, Thickness min, Thickness max, double x, double y) => new(
        Side(original.Left, min.Left, max.Left, x), Side(original.Top, min.Top, max.Top, y),
        Side(original.Right, min.Right, max.Right, x), Side(original.Bottom, min.Bottom, max.Bottom, y));
    private static double Side(double value, double min, double max, double scale) =>
        Math.Clamp(value * scale, min, Math.Max(min, max));

    private static void FitSpacing(Control cell, Rect before, Rect after)
    {
        var control = Child(cell);
        foreach (var name in new[] { "Margin", "Padding" })
        {
            if (ReadSpacing(control, name) is not { } s) continue;
            var adjusted = Bound(s.Authored, s.Minimum, s.Maximum,
                before.Width > 0 ? after.Width / before.Width : 1, before.Height > 0 ? after.Height / before.Height : 1);
            if (adjusted == s.Authored)
                CuiPropertyPresentation.Remove(control, name, CuiPropertyLevel.Overlay, SpacingOverlay);
            else
                CuiPropertyPresentation.Set(control, name, adjusted, CuiPropertyLevel.Overlay, SpacingOverlay);
        }
    }

    internal static bool HasPolicies(Control cell) => For(Child(cell)) is { Event: not null } or { Effect: not null };
    internal static void Arrange(IReadOnlyList<Control> cells, Rect[] regions, Size bounds)
    {
        var original = regions.ToArray();
        var metadata = cells.Select(cell => For(Child(cell))).ToArray();
        var adjusted = new bool[cells.Count];
        for (var i = 0; i < cells.Count; i++)
        for (var j = i + 1; j < cells.Count; j++)
        {
            var a = regions[i];
            var b = regions[j];
            var iWidth = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
            var iHeight = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
            if (iWidth <= 0 || iHeight <= 0) continue;
            var x = metadata[i].Event ?? metadata[j].Effect;
            var y = metadata[j].Event ?? metadata[i].Effect;
            var left = x ?? (y == CuiOverlap.Stretch ? CuiOverlap.Squash : CuiOverlap.Share);
            var right = y ?? (x == CuiOverlap.Stretch ? CuiOverlap.Squash : CuiOverlap.Share);
            if (left == CuiOverlap.Hide || right == CuiOverlap.Hide)
            {
                if (left == CuiOverlap.Hide) { regions[i] = new Rect(a.Position, default(Size)); adjusted[i] = true; }
                if (right == CuiOverlap.Hide) { regions[j] = new Rect(b.Position, default(Size)); adjusted[j] = true; }
                continue; // Hidden items no longer compete for visible space.
            }
            if (left is not (CuiOverlap.Stretch or CuiOverlap.Squash) && right is not (CuiOverlap.Stretch or CuiOverlap.Squash)) continue;
            var horizontal = iWidth <= iHeight;
            var startA = horizontal ? a.X : a.Y;
            var endA = horizontal ? a.Right : a.Bottom;
            var startB = horizontal ? b.X : b.Y;
            var endB = horizontal ? b.Right : b.Bottom;
            var centreA = (startA + endA) / 2;
            var centreB = (startB + endB) / 2;
            var cut = Math.Clamp((centreA + centreB) / 2, Math.Max(startA, startB), Math.Min(endA, endB));
            var aFirst = centreA <= centreB;
            if (left == CuiOverlap.Squash && right != CuiOverlap.Squash) cut = aFirst ? startB : endB;
            else if (right == CuiOverlap.Squash && left != CuiOverlap.Squash) cut = aFirst ? endA : startA;
            var limit = horizontal ? bounds.Width : bounds.Height;
            // Stretch can use unoccupied space away from the overlapping neighbour.
            // Keep the shared split fixed so the squashed item does not have to shrink further.
            var growth = (horizontal ? iWidth : iHeight) / 4;
            if (left is CuiOverlap.Squash or CuiOverlap.Stretch)
            {
                regions[i] = Slice(a, horizontal, aFirst,
                    left == CuiOverlap.Stretch ? (aFirst ? Math.Min(startA, startB) - growth : Math.Max(endA, endB) + growth) : (aFirst ? startA : endA), cut, limit);
                adjusted[i] = true;
            }
            if (right is CuiOverlap.Squash or CuiOverlap.Stretch)
            {
                regions[j] = Slice(b, horizontal, !aFirst,
                    right == CuiOverlap.Stretch ? (!aFirst ? Math.Min(startA, startB) - growth : Math.Max(endA, endB) + growth) : (!aFirst ? startB : endB), cut, limit);
                adjusted[j] = true;
            }
        }
        for (var i = 0; i < cells.Count; i++)
        {
            var visible = regions[i].Width > 0 && regions[i].Height > 0;
            FitSpacing(cells[i], original[i], regions[i]);
            cells[i].ClipToBounds = adjusted[i];
            cells[i].IsHitTestVisible = !adjusted[i] || visible;
            cells[i].IsEnabled = !adjusted[i] || visible;
            cells[i].Arrange(regions[i]);
        }
    }

    private static Rect Slice(Rect original, bool horizontal, bool first, double edge, double cut, double limit)
    {
        var start = Math.Clamp(first ? edge : cut, 0, limit);
        var stop = Math.Clamp(first ? cut : edge, start, limit);
        return horizontal ? new(start, original.Y, stop - start, original.Height)
            : new(original.X, start, original.Width, stop - start);
    }
}

public sealed class CuiRelativeCanvasPanel : Panel
{
    public CuiRelativeCanvasPanel() => UseLayoutRounding = false;

    protected override Size MeasureOverride(Size availableSize)
    {
        var natural = default(Size);
        foreach (var cell in Children)
        {
            cell.Measure(availableSize);
            natural = new(Math.Max(natural.Width, cell.DesiredSize.Width), Math.Max(natural.Height, cell.DesiredSize.Height));
        }
        return new(double.IsFinite(availableSize.Width) ? availableSize.Width : natural.Width,
            double.IsFinite(availableSize.Height) ? availableSize.Height : natural.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cells = Children.ToArray();
        var regions = cells.Select(cell =>
        {
            var anchor = CuiCollisionLayout.For(CuiCollisionLayout.Child(cell)).Position ?? CuiCanvasCoordinates.DefaultAnchor;
            var size = CuiCollisionLayout.NaturalSize(cell);
            return new Rect(anchor.X * finalSize.Width / 100 - size.Width / 2,
                anchor.Y * finalSize.Height / 100 - size.Height / 2, size.Width, size.Height);
        }).ToArray();
        if (cells.Any(CuiCollisionLayout.HasConstraints)) CuiCollisionLayout.Arrange(cells, regions, finalSize);
        else for (var i = 0; i < cells.Length; i++)
        { cells[i].ClipToBounds = false; cells[i].IsHitTestVisible = true; cells[i].IsEnabled = true; cells[i].Arrange(regions[i]); }
        return finalSize;
    }
}

internal sealed class CuiOverlapGrid : Grid
{
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        var cells = Children.ToArray();
        if (cells.Any(CuiCollisionLayout.HasConstraints))
            CuiCollisionLayout.Arrange(cells, cells.Select(c => c.Bounds).ToArray(), result);
        else
            foreach (var cell in cells) { cell.ClipToBounds = false; cell.IsHitTestVisible = true; cell.IsEnabled = true; }
        return result;
    }
}
