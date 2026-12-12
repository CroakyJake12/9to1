using Avalonia;
using Haven.Desktop.Views.Pages.Games;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class GamesNativeHostClipTests
{
    [Fact]
    public void NativeClipRoundsInwardAtFractionalScale()
    {
        Assert.Equal(new PixelRect(1, 26, 124, 99),
            GodotEmbeddedGameHost.PixelClip(new Rect(.5, 20.5, 99.5, 79.5), 1.25));
    }

    [Fact]
    public void FullyClippedViewportDoesNotCoverChrome()
    {
        Assert.Equal(default(PixelRect), GodotEmbeddedGameHost.PixelClip(default, 1));
    }

    [Fact]
    public void NativeClipKeepsFullVisibleViewportAtOneHundredPercent()
    {
        Assert.Equal(new PixelRect(0, 0, 620, 460),
            GodotEmbeddedGameHost.PixelClip(new Rect(0, 0, 620, 460), 1));
    }

    [Fact]
    public void PointerFreezeWatchdogStopsOnlyASustainedGrab()
    {
        // A renderer whose lost release left its GrabModeSync pointer grab
        // frozen starves every later pointer event app-wide. Failures score
        // +1 and successful thaws −2: a wedged grab climbs to the threshold
        // even with brief thaws, while a live drag (thawing between event
        // batches) stays near zero. The reported button mask cannot
        // discriminate because a frozen grab keeps reporting the pressed
        // button whose release was lost.
        var score = 0;
        for (var i = 0; i < GodotEmbeddedGameHost.PointerFreezeScoreToStop - 1; i++)
            score = GodotEmbeddedGameHost.NextPointerFreezeScore(score, grabbedByOther: true);
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: true, score));
        score = GodotEmbeddedGameHost.NextPointerFreezeScore(score, grabbedByOther: true);
        Assert.True(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: true, score));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: false, score));

        // Live drags fail only during their ~1s holds and decay between
        // gestures: observed peaks stay far below the threshold.
        var drag = 0;
        for (var i = 0; i < 200; i++)
        {
            drag = GodotEmbeddedGameHost.NextPointerFreezeScore(drag, grabbedByOther: i % 4 == 0);
            Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: true, drag));
        }
        Assert.Equal(0, drag);
        // Mostly-failing wedges reach it despite occasional thaws.
        var wedged = 0;
        for (var i = 0; i < 200 && !GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: true, wedged); i++)
            wedged = GodotEmbeddedGameHost.NextPointerFreezeScore(wedged, grabbedByOther: i % 8 != 7);
        Assert.True(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(armed: true, wedged));
    }

    [Fact]
    public void OverlaySubtractionLeavesNoPaintOrInputUnderPageControls()
    {
        // Regression (Astra G-02): the raised native child covered every
        // in-frame page overlay (transform tools, launchers, clusters,
        // contents strip). Registered overlay rects must be shaped out of
        // BOTH the paint and input regions.
        var clip = new PixelRect(0, 0, 1000, 600);
        var obstacles = new[]
        {
            new PixelRect(9, 9, 220, 44),      // transform band
            new PixelRect(9, 56, 120, 76),     // panel launchers
            new PixelRect(700, 56, 291, 42),   // history/camera/preview
            new PixelRect(9, 500, 260, 91),    // contents strip + footer
        };
        var shapes = GodotEmbeddedGameHost.SurfaceShapes(clip, obstacles, inputTransparent: false);
        Assert.Equal(shapes.Bounding.Length, shapes.Input.Length);
        Assert.True(shapes.Bounding.Length > 1);

        long painted = 0;
        foreach (var rect in shapes.Bounding)
        {
            painted += (long)rect.Width * rect.Height;
            Assert.True(rect.X >= clip.X && rect.Y >= clip.Y
                && rect.X + rect.Width <= clip.Right && rect.Y + rect.Height <= clip.Bottom);
            foreach (var obstacle in obstacles)
            {
                var overlapX = Math.Min((int)rect.X + rect.Width, obstacle.Right) - Math.Max((int)rect.X, obstacle.X);
                var overlapY = Math.Min((int)rect.Y + rect.Height, obstacle.Bottom) - Math.Max((int)rect.Y, obstacle.Y);
                Assert.True(overlapX <= 0 || overlapY <= 0,
                    $"Shape rect ({rect.X},{rect.Y},{rect.Width},{rect.Height}) paints over overlay {obstacle}.");
            }
        }
        long covered = 0;
        foreach (var obstacle in obstacles) covered += (long)obstacle.Width * obstacle.Height;
        Assert.Equal((long)clip.Width * clip.Height - covered, painted);
    }

    [Fact]
    public void CenteredOverlaySplitsTheClipIntoFourDisjointRects()
    {
        var clip = new PixelRect(0, 0, 100, 100);
        var remaining = GodotEmbeddedGameHost.SubtractRects(clip, [new PixelRect(40, 40, 20, 20)]);
        Assert.Equal(4, remaining.Length);
        Assert.Equal((long)clip.Width * clip.Height - 400,
            remaining.Sum(rect => (long)rect.Width * rect.Height));
        // Fully covered clip leaves nothing for the native child to paint.
        Assert.Empty(GodotEmbeddedGameHost.SubtractRects(clip, [clip]));
        // Overlapping obstacles never double-subtract.
        var twice = GodotEmbeddedGameHost.SubtractRects(clip,
            [new PixelRect(0, 0, 60, 100), new PixelRect(40, 0, 60, 100)]);
        Assert.Empty(twice);
    }

    [Fact]
    public void PointerInputUsesShapeInputAndPaintClippingIsADifferentKind()
    {
        // X11/extensions/shapeconst.h. ShapeClip=1 clips paint only, so using
        // it for the child's pointer region leaves clicks working outside the
        // visible viewport even though the surface looks correctly clipped.
        Assert.Equal(0, GodotEmbeddedGameHost.ShapeBounding);
        Assert.Equal(1, GodotEmbeddedGameHost.ShapeClip);
        Assert.Equal(2, GodotEmbeddedGameHost.ShapeInput);
        Assert.NotEqual(GodotEmbeddedGameHost.ShapeClip, GodotEmbeddedGameHost.ShapeInput);
    }
}
