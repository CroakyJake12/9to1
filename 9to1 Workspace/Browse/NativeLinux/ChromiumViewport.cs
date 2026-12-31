using Avalonia;

namespace HavenOS.Apps.Browse;

internal sealed record ChromiumViewport(int Width, int Height, double Scale)
{
    // Physical monitor bounds are translated to CSS pixels by the owning surface.
    internal int ScreenWidth { get; init; } = Width;
    internal int ScreenHeight { get; init; } = Height;
    internal static readonly ChromiumViewport Default = new(1280, 800, 1);
    internal int CaptureWidth => Math.Max(1, (int)Math.Ceiling(Width * Scale));
    internal int CaptureHeight => Math.Max(1, (int)Math.Ceiling(Height * Scale));

    // Preserve native detail through 4K. Bound extreme virtual displays
    // separately from the page's CSS coordinates and monitor dimensions.
    internal double CaptureRatio => Math.Min(1,
        Math.Sqrt(12_000_000 / ((double)CaptureWidth * CaptureHeight)));
    internal int ScaledCaptureWidth => Math.Max(1, (int)Math.Ceiling(CaptureWidth * CaptureRatio));
    internal int ScaledCaptureHeight => Math.Max(1, (int)Math.Ceiling(CaptureHeight * CaptureRatio));
    internal static ChromiumViewport From(Size bounds, double scaling)
    {
        if (!double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0)
            return Default;
        var width = (int)Math.Clamp(Math.Ceiling(bounds.Width), 1, 8192);
        var height = (int)Math.Clamp(Math.Ceiling(bounds.Height), 1, 8192);
        var scale = double.IsFinite(scaling) && scaling > 0 ? Math.Min(scaling, 4) : 1;
        scale = Math.Min(scale, 8192d / Math.Max(width, height));
        scale = Math.Min(scale, Math.Sqrt(32000000d / ((double)width * height)));
        return new(width, height, scale);
    }
    internal static Rect Fit(Size image, Size bounds)
    {
        if (image.Width <= 0 || image.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return default;
        var scale = Math.Min(bounds.Width / image.Width, bounds.Height / image.Height);
        var width = image.Width * scale; var height = image.Height * scale;
        return new((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
    }
    // The renderer rounds CSS sizes and physical pixels separately. Resolve
    // that rounding once, for painting, clipped updates and pointer input alike.
    internal Rect Destination(Size bounds) =>
        Math.Abs(bounds.Width - Width) < 1 && Math.Abs(bounds.Height - Height) < 1
            ? new Rect(bounds)
            : Fit(new Size(Width, Height), bounds);

    internal Point MapPoint(Point point, Size bounds)
    {
        var frame = Destination(bounds);
        if (frame.Width <= 0 || frame.Height <= 0) return point;
        return new(Math.Clamp((point.X - frame.X) * Width / frame.Width, 0, Width),
            Math.Clamp((point.Y - frame.Y) * Height / frame.Height, 0, Height));
    }
    internal static Vector WheelPixels(Vector delta, bool shift)
    {
        // Same 50-DIP notch conversion as the owning Avalonia ScrollContentPresenter.
        // CDP consumes CSS pixels; DPI and screenshot scaling do not change scroll speed.
        if (shift && Math.Abs(delta.X) < 0.00001) delta = new(delta.Y, delta.X);
        return new(-delta.X * 50, -delta.Y * 50);
    }
}
