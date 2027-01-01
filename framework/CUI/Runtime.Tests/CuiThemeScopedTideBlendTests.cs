using Avalonia.Media;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>
/// V10.1 permits limited ambient colour on Professional surfaces. Glow
/// still owns the continuous, visibly accent-derived background.
/// </summary>
public sealed class CuiThemeScopedTideBlendTests
{
    private const string LoudAccent = "#3527FF"; // the Chat indigo that produced the purple shell

    [Theory]
    [InlineData(CuiAppearance.SuperDark)]
    [InlineData(CuiAppearance.Dark)]
    public void Professional_keeps_a_neutral_tide_with_a_bounded_accent_reflection(CuiAppearance appearance)
    {
        var withoutAccent = CuiSurfacePaletteCatalog.For("Chat", appearance, CuiTheme.Professional);
        var withAccent = CuiSurfacePaletteCatalog.For("Chat", appearance, CuiTheme.Professional, LoudAccent);

        Assert.Equal(withAccent.TideBase, withAccent.TideColour);
        Assert.NotEqual(withoutAccent.TideBase, withAccent.TideBase);
        // The formerly purple shell must remain within two channel steps
        // of the grey background across both dark appearances.
        var neutral = appearance == CuiAppearance.Dark ? 27 : 17;
        var tide = withAccent.TideColour;
        foreach (var channel in new[] { tide.R, tide.G, tide.B })
            Assert.InRange(Math.Abs(channel - neutral), 0, 2);
    }

    [Theory]
    [InlineData(CuiAppearance.SuperDark, "#111213", "#1A1B1D", "#242527", "#F0F0F0", "#B0B0B0")]
    [InlineData(CuiAppearance.Dark, "#1B1C1C", "#232426", "#2C2D2F", "#E2E2E2", "#B0B0B0")]
    public void Professional_dark_appearances_keep_their_neutral_material_roles(
        CuiAppearance appearance, string workspace, string panel, string elevated, string text, string supportingText)
    {
        var palette = CuiSurfacePaletteCatalog.For("Chat", appearance, CuiTheme.Professional);

        Assert.Equal(Color.Parse(workspace), palette.TideColour);
        Assert.Equal(Color.Parse(panel), palette.Panel);
        Assert.Equal(Color.Parse(elevated), palette.Panel2);
        Assert.Equal(Color.Parse(text), palette.Text);
        Assert.Equal(Color.Parse(supportingText), palette.TextSoft);
    }

    [Fact]
    public void Glow_retains_the_legacy_accent_tide_identity_transform()
    {
        // Glow deliberately skips Express, so the Tide follows the accent. This is the
        // documented legacy behaviour and must not be "fixed" as though it were a defect.
        // (Chat already carries a default app accent, so the blend applies with or without an
        // explicit override - the meaningful comparison is between two different accents.)
        var first = CuiSurfacePaletteCatalog.For("Chat", CuiAppearance.SuperDark, CuiTheme.Glow, LoudAccent);
        var second = CuiSurfacePaletteCatalog.For("Chat", CuiAppearance.SuperDark, CuiTheme.Glow, "#654321");

        Assert.NotEqual(first.TideColour, second.TideColour);

        // Professional uses the same anchors with only a subtle reflection.
        var professionalFirst = CuiSurfacePaletteCatalog.For("Chat", CuiAppearance.SuperDark, CuiTheme.Professional, LoudAccent);
        var professionalSecond = CuiSurfacePaletteCatalog.For("Chat", CuiAppearance.SuperDark, CuiTheme.Professional, "#654321");

        static int Distance(Color a, Color b) =>
            Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        var shift = Distance(professionalFirst.TideColour, professionalSecond.TideColour);
        Assert.InRange(shift, 1, 6);
        Assert.True(shift < Distance(first.TideColour, second.TideColour));
    }

    [Fact]
    public void Professional_keeps_the_accent_on_controls()
    {
        // CUI-PREF-203: each app keeps its original accent even when the shell is neutral.
        var palette = CuiSurfacePaletteCatalog.For("Chat", CuiAppearance.SuperDark, CuiTheme.Professional, LoudAccent);

        Assert.NotEqual(palette.TideColour, palette.Accent);
        Assert.NotEqual(palette.Panel, palette.Accent);
    }
}
