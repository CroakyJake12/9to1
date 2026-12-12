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
    public void PointerFreezeWatchdogStopsOnlyASustainedButtonUpFreeze()
    {
        // A renderer whose lost release left its GrabModeSync pointer grab
        // frozen starves every later pointer event app-wide. Sustained frozen
        // readings with no button held must stop it; a live drag (button
        // held), a transient thaw, or a disarmed watchdog (Play runs) must not.
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, frozen: true, buttonMask: 0, consecutiveFrozenReadings: 1));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, frozen: true, buttonMask: 0,
            consecutiveFrozenReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop - 1));
        Assert.True(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, frozen: true, buttonMask: 0,
            consecutiveFrozenReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, frozen: true, buttonMask: 0x100 /* Button1Mask: live drag */,
            consecutiveFrozenReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop + 100));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: false, frozen: true, buttonMask: 0,
            consecutiveFrozenReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop + 100));
        Assert.False(GodotEmbeddedGameHost.ShouldStopForPointerFreeze(
            armed: true, frozen: false, buttonMask: 0,
            consecutiveFrozenReadings: GodotEmbeddedGameHost.PointerFreezeReadingsToStop + 100));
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
