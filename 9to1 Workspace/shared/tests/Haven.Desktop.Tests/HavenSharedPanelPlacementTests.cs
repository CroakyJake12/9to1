using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.SharedHeader;

namespace Haven.Desktop.Tests;

public sealed class HavenSharedPanelPlacementTests
{
    [Theory]
    [InlineData(1440, 900, 1200, 40, 1)]
    [InlineData(720, 520, 500, 40, 1)]
    [InlineData(320, 420, 240, 40, 1)]
    [InlineData(400, 600, 310, 40, 1)]
    [InlineData(550, 600, 450, 40, 1)]
    [InlineData(551, 600, 450, 40, 1)]
    [InlineData(825, 900, 700, 40, 1.5)]
    [InlineData(220, 300, 120, 40, 1)]
    [InlineData(720, 520, 500, 440, 1)]
    [InlineData(720, 520, 500, 40, 1.5)]
    [InlineData(320, 420, 220, 40, 2)]
    public void Compact_geometry_is_contained_and_uses_actual_available_side(
        double width, double height, double x, double y, double scale)
    {
        var anchor = new Rect(x, y, 70, 36);
        var placement = HavenSharedPanelPlacement.Compact(new Size(width, height), anchor, scale);
        Assert.True(placement.MaxWidth > 0);
        Assert.True(placement.MaxHeight > 0);
        Assert.InRange(Math.Abs((placement.Margin.Left + placement.MaxWidth + placement.Margin.Right) * scale - width), 0, .001);
        Assert.InRange(Math.Abs((placement.Margin.Top + placement.MaxHeight + placement.Margin.Bottom) * scale - height), 0, .001);
        var logicalWidth = width / scale;
        var availableWidth = logicalWidth - 2 * Math.Min(12, logicalWidth / 4);
        var expectedWidth = logicalWidth <= 550 ? availableWidth : Math.Min(360, availableWidth);
        Assert.InRange(Math.Abs(placement.MaxWidth - expectedWidth), 0, .001);
        if (placement.VerticalAlignment == VerticalAlignment.Top)
            Assert.True(placement.Margin.Top * scale >= anchor.Bottom);
        else
            Assert.True(height - placement.Margin.Bottom * scale <= anchor.Top);
        if (logicalWidth > 550 && anchor.Right >= 372 * scale)
            Assert.InRange(Math.Abs(width - placement.Margin.Right * scale - Math.Min(anchor.Right, width - 12 * scale)), 0, .001);
    }

    // Explicit Atlas examples, independent of the production formula. These
    // distinguish the full-width mobile layout from the desktop 360-unit cap
    // and guard the exact logical breakpoint under interface scaling.
    [Theory]
    [InlineData(400, 1, 376, 12, 12)]
    [InlineData(550, 1, 526, 12, 12)]
    [InlineData(551, 1, 360, 179, 12)]
    [InlineData(825, 1.5, 526, 12, 12)]
    [InlineData(827, 1.5, 360, 179.33333333333337, 12)]
    public void Atlas_mobile_breakpoint_retains_both_insets_and_does_not_double_scale(
        double width, double scale, double expectedWidth, double expectedLeft, double expectedRight)
    {
        var placement = HavenSharedPanelPlacement.Compact(new Size(width, 900),
            new Rect(width - 70, 40, 70, 36), scale);
        Assert.Equal(expectedWidth, placement.MaxWidth, 6);
        Assert.Equal(expectedLeft, placement.Margin.Left, 6);
        Assert.Equal(expectedRight, placement.Margin.Right, 6);
    }

    [AvaloniaTheory]
    [InlineData(320, 420, 240, 40)]
    [InlineData(400, 600, 310, 40)]
    [InlineData(550, 600, 450, 40)]
    [InlineData(551, 600, 450, 40)]
    [InlineData(720, 520, 500, 40)]
    [InlineData(720, 520, 500, 440)]
    [InlineData(1440, 900, 1200, 40)]
    public void Shipped_panel_frame_fills_anchored_width_and_stays_inside_viewport(
        double width, double height, double x, double y)
    {
        var bindings = new PlacementBindings(HavenSharedPanelPlacement.Compact(
            new Size(width, height), new Rect(x, y, 70, 36), 1));
        using var loader = new CuiControlLoader(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
        loader.SetBindingContext(bindings);
        var loaded = loader.TryLoad(HavenSharedHeaderDocuments.LoadShell());
        Assert.NotNull(loaded.Root);
        Assert.DoesNotContain(loaded.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        loader.WireBindings(loaded.Root);
        var window = new Window { Width = width, Height = height, Content = loaded.Root };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var frame = loaded.Root.GetVisualDescendants().OfType<CuiContainerControl>()
                .Single(control => control.Name == "shared-panel-frame");
            var body = loaded.Root.GetVisualDescendants().OfType<CuiContainerControl>()
                .Single(control => control.Name == "shared-panel-host");
            body.AddChild(new TextBlock { Text = "Model picker geometry fixture", Height = 900 });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var origin = frame.TranslatePoint(default, window)!.Value;
            Assert.InRange(Math.Abs(frame.Bounds.Width - bindings.Placement.MaxWidth), 0, 1);
            Assert.InRange(origin.X, 0, width - frame.Bounds.Width + 1);
            Assert.InRange(origin.Y, 0, height - frame.Bounds.Height + 1);
            Assert.InRange(frame.Bounds.Height, 1, bindings.Placement.MaxHeight + 1);
            Assert.InRange(Math.Abs(origin.X - bindings.Placement.Margin.Left), 0, 1);
            var close = frame.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "shared-panel-close");
            var closeOrigin = close.TranslatePoint(default, window)!.Value;
            Assert.InRange(closeOrigin.X + close.Bounds.Width, 0, width + 1);
            Assert.InRange(closeOrigin.Y + close.Bounds.Height, 0, height + 1);
            var directory = Environment.GetEnvironmentVariable("CUI_SPRINT_SCREENSHOT_DIR");
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var capture = window.CaptureRenderedFrame();
                Assert.NotNull(capture);
                capture.Save(Path.Combine(directory, $"shared-panel-{width}x{height}-y{y}.png"));
            }
        }
        finally { window.Content = null; window.Close(); }
    }

    private sealed class PlacementBindings(HavenSharedPanelPlacement placement) : ICuiBindingContext
    {
        public HavenSharedPanelPlacement Placement => placement;
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "HasOpenPanel" => true,
                "PanelBackdrop" => "#00000000",
                "PanelHorizontalAlignment" => HorizontalAlignment.Stretch,
                "PanelVerticalAlignment" => placement.VerticalAlignment,
                "PanelMargin" => placement.Margin,
                "PanelMinWidth" => 0d,
                "PanelMaxWidth" => placement.MaxWidth,
                "PanelMaxHeight" => placement.MaxHeight,
                _ => null
            };
            return value is not null;
        }
    }
}
