using Avalonia.Media;

namespace CakeOS.Cui.Themes;

internal sealed record CuiGlowMaterialOrigin(CuiAppearance Appearance, Color Accent);

/// <summary>The final V6 Glow material, with independent accent, mode and display levels.</summary>
internal static class CuiAtlasGlowMaterial
{
    internal static CuiPalette Resolve(CuiPalette source, CuiAppearance appearance, Color accent, int brightness = 50, int contrast = 50)
    {
        var light = appearance == CuiAppearance.Bright;
        var hue = accent.ToHsl();
        Color Hsl(double saturation, double level) => new HslColor(1, hue.H, saturation, level).ToRgb();
        var saturation = light ? hue.S * .72 : hue.S < .025 ? 0 : Math.Min(.96, .66 + hue.S * .30);
        var text = light ? Hsl(hue.S * .30, .15) : Color.Parse("#F5F5FF");
        var muted = Hsl(hue.S * (light ? .24 : .38), light ? .31 : .80);
        var subtle = Hsl(hue.S * (light ? .18 : .32), light ? .37 : .74);
        Color Tone(double level)
        {
            var resolved = light
                ? Math.Clamp(.95 + (level - .95) * (.7 + .6 * contrast / 100d) + (brightness - 50) / 50d * .035, .84, .995)
                : Math.Clamp((.18 + (level - .18) * (.55 + .9 * contrast / 100d)) * (1 + (brightness - 50) / 50d * .36), .018, .42);
            var colour = Hsl(saturation, resolved);
            if (light || CuiContrast.Ratio(subtle, colour) >= 4.6) return colour;
            var low = 0d; var high = resolved;
            for (var i = 0; i < 24; ++i)
            {
                var middle = (low + high) / 2;
                if (CuiContrast.Ratio(subtle, Hsl(saturation, middle)) >= 4.6) low = middle;
                else high = middle;
            }
            return Hsl(saturation, low);
        }
        var canvas = Tone(light ? .955 : .18);
        var panel = Tone(light ? .985 : .145);
        var raised = Tone(light ? .935 : .205);
        var inset = Tone(light ? .915 : .12);
        var top = Tone(light ? .91 : .245);
        var bottom = Tone(light ? .975 : .175);
        var illumination = Tone(light ? .91 : .265);
        var surfaces = new[] { canvas, panel, raised, inset, top, bottom, illumination };
        Color Ink(Color colour, double minimum) => CuiContrast.EnsureForegroundContrast(colour,
            surfaces.MinBy(surface => CuiContrast.Ratio(colour, surface)), minimum);
        if (light) { text = Ink(text, 7); muted = Ink(muted, 4.6); subtle = Ink(subtle, 4.6); }
        return source with
        {
            TideBase = canvas, TideColour = bottom, Panel = panel, Panel2 = raised, Panel3 = inset,
            PanelHover = raised, Button = panel, ButtonHover = raised, ButtonPressed = inset,
            Text = text, TextSoft = muted, Muted = muted, Muted2 = subtle,
            Line = Blend(panel, muted, .20), LineStrong = Blend(panel, muted, .32),
            AccentSoft = Blend(panel, source.Accent, .14),
            GlowOrigin = new(appearance, accent), GlowField = new(top, bottom, illumination)
        };
    }

    private static Color Blend(Color lower, Color upper, double amount) => Color.FromRgb(
        (byte)Math.Round(lower.R + (upper.R - lower.R) * amount),
        (byte)Math.Round(lower.G + (upper.G - lower.G) * amount),
        (byte)Math.Round(lower.B + (upper.B - lower.B) * amount));
}
