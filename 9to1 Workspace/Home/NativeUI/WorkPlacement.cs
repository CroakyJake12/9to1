using Avalonia;

namespace HavenOS.Home.NativeUI;

/// <summary>Find free space on a document surface near an insertion point.
/// An exact fit wins. Only the owner can allow a smaller size or overlap.</summary>
public static class WorkPlacement
{
    public static Rect? Find(Rect area, double width, double height, Point target, IEnumerable<Rect> obstacles)
    {
        var occupied = obstacles.Where(rect => rect.Intersects(area)).OrderBy(rect => rect.Top).ToArray();
        if (width > area.Width || height > area.Height) return null;
        var xs = occupied.SelectMany(rect => new[] { rect.Left - width, rect.Right })
            .Append(target.X - width / 2)
            .Select(x => Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)))
            .Distinct().OrderBy(x => Math.Abs(x + width / 2 - target.X));
        Rect? best = null;
        var distance = double.PositiveInfinity;
        foreach (var x in xs)
        {
            var dx = Math.Abs(x + width / 2 - target.X);
            if (dx >= distance) break;
            var y = area.Top;
            void Consider(double end)
            {
                if (end - y < height) return;
                var top = Math.Clamp(target.Y - height / 2, y, Math.Max(y, end - height));
                var cost = dx + Math.Abs(top + height / 2 - target.Y);
                if (cost >= distance) return;
                best = new Rect(x, top, width, height);
                distance = cost;
            }
            foreach (var other in occupied)
            {
                if (other.Left >= x + width || other.Right <= x || other.Bottom <= y) continue;
                Consider(Math.Min(other.Top, area.Bottom));
                y = other.Bottom;
                if (y >= area.Bottom) break;
            }
            Consider(area.Bottom);
        }
        return best;
    }
}
