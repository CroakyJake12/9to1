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
