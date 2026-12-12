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
        // frozen starves every later pointer event app-wide. Only a grab
        // failure sustained across every probe may stop it: a live drag
        // thaws between event batches (probes succeed and reset the count),
        // and the reported button mask cannot discriminate because a frozen
        // grab keeps reporting the pressed button whose release was lost.
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, grabbedByOther: true, consecutiveGrabbedReadings: 1));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, grabbedByOther: true,
            consecutiveGrabbedReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop - 1));
        Assert.True(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, grabbedByOther: true,
            consecutiveGrabbedReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: false, grabbedByOther: true,
            consecutiveGrabbedReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop + 100));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, grabbedByOther: false,
            consecutiveGrabbedReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop + 100));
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
