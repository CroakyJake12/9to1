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
}
