using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Haven.Desktop.HavenUI.Backend;

internal static class HavenAvaloniaThemeResolver
{
    private static readonly SolidColorBrush LightOnDanger = new(Color.Parse("#FFFFFFFF"));
    private static readonly SolidColorBrush DarkOnDanger = new(Color.Parse("#FF14181F"));

    internal static IBrush Resolve(string token, Control? scope = null)
    {
        if (string.Equals(token, "TextOnDanger", StringComparison.Ordinal))
        {
            var danger = Resolve("Danger", scope);
            var dangerColor = EffectColor(danger, "Danger");
            return RelativeLuminance(dangerColor) > 0.30d ? DarkOnDanger : LightOnDanger;
        }
        var key = token switch
        {
            "Accent" => "HavenAccentPrimaryBrush", "AccentSubtle" => "HavenAccentSoftBrush", "AccentHover" => "HavenAccentPrimaryHoverBrush", "AccentSecondary" => "HavenAccentSecondaryBrush", "AccentSecondaryHover" => "HavenAccentSecondaryHoverBrush", "AccentMuted" => "HavenAccentTertiaryBrush", "AccentTertiaryHover" => "HavenAccentTertiaryHoverBrush", "AccentGlow" => "HavenAccentPrimaryBrush", "AccentSecondaryGlow" => "HavenAccentSecondaryBrush", "AccentTertiaryGlow" => "HavenAccentTertiaryBrush", "Surface" => "HavenPanelBrush", "SurfaceRaised" => "HavenPanel2Brush", "SurfaceSubtle" => "HavenPanel2Brush", "SurfaceSecondary" => "HavenPanel3Brush", "SurfaceElevated" => "HavenCardSurfaceBrush", "Overlay" => "HavenOverlaySurfaceBrush", "TextPrimary" => "HavenTextPrimaryBrush", "TextSecondary" or "TextSoft" => "HavenTextSecondaryBrush", "TextMuted" => "HavenTextMutedBrush", "TextOnAccent" => "HavenAccentPrimaryForegroundBrush", "ButtonTextPrimary" => "HavenAccentPrimaryForegroundBrush", "ButtonTextSecondary" => "HavenAccentTertiaryForegroundBrush", "Border" => "HavenBorderSubtleBrush", "Shadow" => "HavenShadowBrush", "Warning" => "HavenWarningBrush", "Danger" or "DangerHover" or "DangerGlow" => "HavenDangerBrush", "Transparent" or "None" => null, _ => token
        };
        if (key is null) return Brushes.Transparent;
        // A retained scene inherits its owning CUI object's theme resources.
        // Resolve there before the application-wide compatibility resources.
        if (scope is not null && scope.TryFindResource(key, out var scoped) && scoped is IBrush scopedBrush) return scopedBrush;
        if (Avalonia.Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush) return brush;
        // Standalone non-CUI hosts may only populate the base accent foreground token.
        if (key is "HavenAccentPrimaryForegroundBrush" or "HavenAccentSecondaryForegroundBrush" or "HavenAccentTertiaryForegroundBrush")
        {
            if (scope is not null && scope.TryFindResource("HavenAccentForegroundBrush", out var scopedFallback) && scopedFallback is IBrush scopedFallbackBrush) return scopedFallbackBrush;
            if (Avalonia.Application.Current?.TryFindResource("HavenAccentForegroundBrush", out var fallback) == true && fallback is IBrush fallbackBrush) return fallbackBrush;
        }
        throw new InvalidOperationException($"9to1 semantic brush '{token}' resolved to missing Avalonia resource '{key}'.");
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var s = value / 255d;
            return s <= 0.03928d ? s / 12.92d : Math.Pow((s + 0.055d) / 1.055d, 2.4d);
        }
        return 0.2126d * Channel(color.R) + 0.7152d * Channel(color.G) + 0.0722d * Channel(color.B);
    }

    internal static Color ResolveColor(string token, double opacity = 1d)
    {
        var color = EffectColor(Resolve(token), token);
        var alpha = (byte)Math.Clamp(Math.Round(color.A * Math.Clamp(opacity, 0d, 1d)), 0d, 255d);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }

    internal static Color EffectColor(IBrush brush, string description = "9to1 effect")
    {
        if (brush is ISolidColorBrush solid) return solid.Color;
        if (brush is IGradientBrush gradient)
        {
            var stops = gradient.GradientStops.OrderBy(stop => Math.Abs(stop.Offset - .5d)).ToArray();
            if (stops.Length > 0) return stops[0].Color;
        }
        if (brush is DrawingBrush { Drawing: DrawingGroup drawing })
        {
            // CUI custom patterns are a vector group of solid-colour geometry.
            // Only hover contrast and shadow/glow need a representative colour;
            // the original patterned brush remains the actual surface fill.
            var colours = drawing.Children.OfType<GeometryDrawing>()
                .Select(item => item.Brush).OfType<ISolidColorBrush>()
                .Take(32).Select(item => item.Color).ToArray();
            if (colours.Length > 0)
                return Color.FromArgb(
                    (byte)Math.Round(colours.Average(value => (double)value.A)),
                    (byte)Math.Round(colours.Average(value => (double)value.R)),
                    (byte)Math.Round(colours.Average(value => (double)value.G)),
                    (byte)Math.Round(colours.Average(value => (double)value.B)));
        }
        throw new InvalidOperationException($"{description} must resolve to a solid, gradient or solid-colour vector-pattern brush for this effect.");
    }
}
