namespace Haven.UI.Components;

/// <summary>The backend supplies its existing scrollbar theme resources; the
/// defaults are logical semantic fallbacks for other retained hosts.</summary>
public sealed record HavenVerticalScrollBarStyle(
    double ThumbThickness = 6,
    double HitThickness = 12,
    double Radius = 6,
    string NormalBrush = "TextMuted",
    string HoverBrush = "TextSecondary",
    string PressedBrush = "TextPrimary")
{
    public static HavenVerticalScrollBarStyle Default { get; } = new();
}

internal enum HavenScrollThumbState { Normal, Hovered, Dragging }

internal readonly record struct HavenVerticalScrollBar(
    HavenRect Track, HavenRect Thumb, double Radius, double MaxScroll)
{
    public double Travel => Track.Height - Thumb.Height;
    public bool ThumbContains(HavenPoint point) =>
        Track.Contains(point) && point.Y >= Thumb.Top && point.Y <= Thumb.Bottom;

    public double ScrollAt(double thumbTop) =>
        Math.Clamp((thumbTop - Track.Top) / Travel, 0, 1) * MaxScroll;

    internal static bool TryGet(Container owner, HavenVerticalScrollBarStyle style, out HavenVerticalScrollBar geometry)
    {
        geometry = default;
        if (!owner.VerticalScrollBarEnabled
            || owner.GetValue(HavenProperties.Overflow) != HavenOverflow.Scroll
            || !double.IsFinite(owner.MaxScrollY) || owner.MaxScrollY <= .0001
            || !double.IsFinite(owner.ExtentSize.Height)
            || !double.IsFinite(style.HitThickness) || !double.IsFinite(style.ThumbThickness)
            || !double.IsFinite(style.Radius) || !double.IsFinite(owner.ScrollY))
            return false;

        var outer = owner.Bounds;
        var viewport = owner.ScrollViewportBounds;
        if (!Finite(outer) || !Finite(viewport) || viewport.Height <= 0 || viewport.Width <= 0)
            return false;

        // Use only the original arranged padding. No content track is changed
        // and the right boundary keeps clear of the existing panel outline.
        var right = outer.Right - 1;
        var hitWidth = Math.Min(style.HitThickness, right - viewport.Right);
        var faceWidth = Math.Min(style.ThumbThickness, hitWidth);
        if (faceWidth <= 0 || hitWidth <= 0) return false;
        var track = new HavenRect(right - hitWidth, viewport.Top, hitWidth, viewport.Height);
        if (!Finite(track) || track.Height <= hitWidth * 2) return false;

        // Don't expose a partly hidden track or create an interactive face over
        // actual routed child/native content. A protruding child, transformed
        // surface or insufficient gutter requires a different layout contract.
        for (HavenElement? node = owner; node is not null; node = node.Parent)
        {
            if (!IsAvailable(node) || !Untransformed(node)) return false;
            if ((node.GetValue(HavenProperties.Clip)
                || node.GetValue(HavenProperties.Overflow) is HavenOverflow.Clip or HavenOverflow.Scroll)
                && (!node.Bounds.Contains(new HavenPoint(track.Left, track.Top))
                    || !node.Bounds.Contains(new HavenPoint(track.Right, track.Bottom))))
                return false;
        }
        if (owner.Children.Any(child => ConflictsWithGutter(child, track))) return false;

        var minimum = Math.Min(track.Height, hitWidth * 2);
        var height = Math.Clamp(track.Height * (viewport.Height / owner.ExtentSize.Height), minimum, track.Height);
        var travel = track.Height - height;
        if (!double.IsFinite(travel) || travel <= .0001) return false;
        var top = track.Top + Math.Clamp(owner.ScrollY / owner.MaxScrollY, 0, 1) * travel;
        var thumb = new HavenRect(track.Left + (hitWidth - faceWidth) / 2, top, faceWidth, height);
        geometry = new HavenVerticalScrollBar(track, thumb,
            Math.Clamp(style.Radius, 0, Math.Min(faceWidth, height) / 2), owner.MaxScrollY);
        return true;
    }

    private static bool Finite(HavenRect rect) =>
        double.IsFinite(rect.Left) && double.IsFinite(rect.Top)
        && double.IsFinite(rect.Right) && double.IsFinite(rect.Bottom);

    internal static bool IsAvailable(HavenElement node) =>
        node.IsIncluded && node.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible
        && node.GetValue(HavenProperties.Enabled) && !node.State.HasFlag(HavenElementState.Disabled)
        && node.GetValue(HavenProperties.Opacity) > 0
        && node.GetValue(HavenProperties.PointerEvents) != HavenPointerEvents.None;

    private static bool Untransformed(HavenElement node) =>
        Math.Abs(node.GetValue(HavenProperties.Scale) - 1) < .0001
        && Math.Abs(node.GetValue(HavenProperties.Rotation)) < .0001
        && Math.Abs(node.GetValue(HavenProperties.TranslationX).Value) < .0001
        && Math.Abs(node.GetValue(HavenProperties.TranslationY).Value) < .0001;

    private static bool ConflictsWithGutter(HavenElement node, HavenRect track)
    {
        if (!node.IsIncluded || node.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible
            || node.GetValue(HavenProperties.Opacity) <= 0)
            return false;
        // Include offscreen descendants horizontally so scrolling cannot make
        // an otherwise valid captured gutter disappear mid-gesture.
        if (!Finite(node.Bounds) || !Untransformed(node)) return true;
        if (node.Bounds.Width > 0 && node.Bounds.Right > track.Left && node.Bounds.Left < track.Right)
            return true;
        if (node.GetValue(HavenProperties.Clip)
            || node.GetValue(HavenProperties.Overflow) is HavenOverflow.Clip or HavenOverflow.Scroll)
            return false;
        return node.Children.Any(child => ConflictsWithGutter(child, track));
    }
}
