using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace CakeOS.Cui.Themes;

/// <summary>Shared preset surfaces, including native frosted materials and opaque popup fallbacks.</summary>
internal static class CuiPresetSurfaceResources
{
    public static void Apply(IResourceDictionary resources, CuiPalette palette, CuiAccessibilitySettings settings)
    {
        if (settings.HighContrast) return;
        if (palette.Theme == CuiTheme.Bubble)
        {
            var bubbleDark = palette.TideBase.ToHsl().L < .5;
            var scale = settings.DisplayScale;
            // Bubble: airy diagonal pastel-sky gradient in Light (Maths Revision reference),
            // deep twilight-blue gradient in Dark, with soft top-lit milky cards, white rims & puffy shadows.
            resources["CuiWorkspaceBrush"] = bubbleDark
                ? Gradient(125, (0, Color.Parse("#0F1726")), (.50, Mix(palette.TideBase, palette.Accent, .06)), (1, Mix(palette.TideColour, palette.Accent, .11)))
                : Gradient(125, (0, Color.Parse("#EEF5FC")), (.48, Mix(Color.Parse("#E2EFFA"), palette.Accent, .04)), (1, Mix(Color.Parse("#D2E5F7"), palette.Accent, .07)));
            resources["CuiWorkspaceMaterial"] = resources["CuiWorkspaceBrush"];
            resources["CuiPanelBrush"] = bubbleDark
                ? Gradient(90, (0, Color.FromArgb(0xDC, 0x25, 0x36, 0x54)), (1, Color.FromArgb(0xCC, 0x1B, 0x29, 0x40)))
                : Gradient(90, (0, Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)), (1, Color.FromArgb(0xDE, 0xF3, 0xF8, 0xFE)));
            resources["CuiShellMaterial"] = resources["CuiPanelBrush"];
            resources["CuiChromeMaterial"] = resources["CuiPanelBrush"];
            resources["CuiSurfaceMaterial"] = resources["CuiPanelBrush"];
            resources["CuiFloatingSurfaceMaterial"] = resources["CuiPanel2Brush"];
            resources["CuiSurfaceRimThickness"] = new Thickness(1 * scale);
            resources["CuiSurfaceRimBrush"] = new SolidColorBrush(bubbleDark
                ? Color.FromArgb(0x36, 0xB8, 0xD8, 0xFF)
                : Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
            resources["CuiSurfaceShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetY = (bubbleDark ? 5 : 4) * scale,
                Blur = (bubbleDark ? 20 : 18) * scale,
                Spread = 0,
                Color = bubbleDark ? Color.FromArgb(0x5A, 0x06, 0x0C, 0x18) : Color.FromArgb(0x18, 0x1B, 0x3B, 0x6B)
            });
            resources["CuiChromeOverlayMaterial"] = new SolidColorBrush(bubbleDark
                ? Color.FromArgb(0x28, 0x0F, 0x17, 0x26)
                : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            resources["CuiPageCanvasBrush"] = Brushes.Transparent;
            return;
        }
        if (palette.Theme == CuiTheme.Cinematic)
        {
            var comicDark = palette.TideBase.ToHsl().L < .5;
            var scale = settings.DisplayScale;
            // Comic: high-energy arcade/comic backdrop with slim crisp graphic rims and tight offset shadows
            // (Fortnite / Jam Track / Scott Pilgrim references).
            resources["CuiWorkspaceBrush"] = comicDark
                ? RadialComicBackdrop(Color.Parse("#442BB5"), Color.Parse("#251664"), Color.Parse("#150B3D"))
                : RadialComicBackdrop(Color.Parse("#FFF9E6"), Color.Parse("#FFEBB8"), Color.Parse("#FFD578"));
            resources["CuiWorkspaceMaterial"] = resources["CuiWorkspaceBrush"];
            resources["CuiSurfaceRimThickness"] = new Thickness(1 * scale);
            resources["CuiSurfaceRimBrush"] = new SolidColorBrush(comicDark
                ? Color.FromArgb(0x66, 0xC6, 0xB8, 0xFF)
                : Color.FromArgb(0xB8, 0x11, 0x13, 0x1D));
            resources["CuiSurfaceShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 2 * scale,
                OffsetY = 3 * scale,
                Blur = 0,
                Spread = 0,
                Color = comicDark ? Color.FromArgb(0xC8, 0x07, 0x08, 0x14) : Color.FromArgb(0xCC, 0x11, 0x13, 0x1D)
            });
            resources["CuiChromeOverlayMaterial"] = new SolidColorBrush(comicDark
                ? Color.FromArgb(0x24, 0x0D, 0x07, 0x26)
                : Color.FromArgb(0x30, 0xFF, 0xFA, 0xEB));
            resources["CuiPageCanvasBrush"] = Brushes.Transparent;
            return;
        }
        if (palette.Theme is not (CuiTheme.FrostedGlass or CuiTheme.Metallic or CuiTheme.Western)) return;
        var white = Colors.White;
        var black = Colors.Black;
        var dark = palette.TideBase.ToHsl().L < .5;
        if (palette.Theme == CuiTheme.FrostedGlass)
        {
            var scale = settings.DisplayScale;
            // Frosted Glass: multi-orb luminous pastel aurora in Light (Chats reference),
            // rich warm atmospheric amber/espresso bokeh in Dark (Hi Robbie reference).
            resources["CuiWorkspaceBrush"] = dark
                ? FrostedBokehBackdrop(
                    Color.Parse("#130C09"),
                    (new Point(0.24, 0.30), 0.56, Color.FromArgb(0xD8, 0x9C, 0x55, 0x26)),
                    (new Point(0.76, 0.24), 0.52, Color.FromArgb(0xC0, 0xB8, 0x6A, 0x32)),
                    (new Point(0.55, 0.82), 0.62, Color.FromArgb(0xB8, 0x6D, 0x3A, 0x20)))
                : FrostedBokehBackdrop(
                    Color.Parse("#FAF6FE"),
                    (new Point(0.82, 0.16), 0.58, Color.FromArgb(0xCC, 0xCF, 0xB4, 0xFA)),
                    (new Point(0.18, 0.42), 0.56, Color.FromArgb(0xD4, 0xFD, 0xDF, 0xC8)),
                    (new Point(0.78, 0.84), 0.58, Color.FromArgb(0xC4, 0xEC, 0xCE, 0xF7)));
            resources["CuiWorkspaceMaterial"] = resources["CuiWorkspaceBrush"];
            var blur = Math.Min(38, CuiMaterialBrush.MaximumBlurRadius);
            var glassPanelColor = dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x94, 0xFF, 0xFF, 0xFF);
            var pane = new CuiMaterialBrush(glassPanelColor, 1, blur);
            var floating = new CuiMaterialBrush(palette.Panel2, 1, blur);
            resources["CuiPanelBrush"] = new SolidColorBrush(glassPanelColor);
            resources["CuiShellMaterial"] = pane;
            resources["CuiChromeMaterial"] = pane;
            resources["CuiSurfaceMaterial"] = pane;
            resources["CuiFloatingSurfaceMaterial"] = floating;
            resources["CuiPopupSurfaceBrush"] = floating;
            resources["CuiPopupOpaqueFallbackBrush"] = new SolidColorBrush(Composite(palette.Panel2, palette.TideBase));
            resources["CuiSurfaceRimThickness"] = new Thickness(1 * scale);
            resources["CuiSurfaceRimBrush"] = new SolidColorBrush(dark
                ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
            resources["CuiSurfaceShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetY = (dark ? 8 : 6) * scale,
                Blur = (dark ? 26 : 22) * scale,
                Spread = 0,
                Color = dark ? Color.FromArgb(0x64, 0x06, 0x04, 0x03) : Color.FromArgb(0x16, 0x36, 0x26, 0x52)
            });
            resources["CuiChromeOverlayMaterial"] = new SolidColorBrush(dark
                ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
            resources["CuiPageCanvasBrush"] = Brushes.Transparent;
            return;
        }
        switch (palette.Theme)
        {
            case CuiTheme.Metallic:
                resources["CuiWorkspaceBrush"] = Gradient(90, (0, palette.TideColour), (.5, palette.TideBase), (1, palette.TideColour));
                resources["CuiPanel2Brush"] = Gradient(90, (0, Mix(palette.Panel2, white, .06)), (.48, palette.Panel2), (1, Mix(palette.Panel2, black, .045)));
                resources["CuiButtonBrush"] = Metal(palette.Button);
                resources["CuiButtonHoverBrush"] = Metal(palette.ButtonHover);
                resources["CuiButtonPressedBrush"] = Metal(palette.ButtonPressed);
                break;
            case CuiTheme.Western:
                resources["CuiWorkspaceBrush"] = Gradient(30, (0, palette.TideColour), (1, palette.TideBase));
                resources["CuiPanel2Brush"] = Gradient(90, (0, palette.Panel2), (1, Mix(palette.Panel2, palette.Panel3, .18)));
                resources["CuiButtonBrush"] = Leather(palette.Button);
                resources["CuiButtonHoverBrush"] = Leather(palette.ButtonHover);
                resources["CuiButtonPressedBrush"] = Leather(palette.ButtonPressed);
                break;
        }

        // Material names are semantic surface roles. Only Professional opts in
        // to implicit Mica; these presets use the exact ordinary brush objects.
        resources["CuiWorkspaceMaterial"] = resources["CuiWorkspaceBrush"];
        resources["CuiShellMaterial"] = resources["CuiBackgroundBrush"];
        resources["CuiSurfaceMaterial"] = resources["CuiPanelBrush"];
        resources["CuiFloatingSurfaceMaterial"] = resources["CuiPanel2Brush"];
        resources["CuiPopupSurfaceBrush"] = Gradient(90,
            (0, Opaque(Mix(palette.Panel2, white, dark ? .04 : .12))), (1, Opaque(palette.Panel2)));
        // Opaque solid fallback for transparency negotiation, independent of the gradient surface.
        resources["CuiPopupOpaqueFallbackBrush"] = new SolidColorBrush(Opaque(palette.Panel2));
        ApplyForeground(resources, palette);

        IBrush Metal(Color colour) => Gradient(90, (0, Mix(colour, white, .10)), (.43, colour),
            (.47, Mix(colour, black, .08)), (1, Mix(colour, white, .035)));
        IBrush Leather(Color colour) => Gradient(90, (0, Mix(colour, white, .04)), (1, Mix(colour, black, .065)));
    }

    public static void ApplyNavigationSelection(IResourceDictionary resources, CuiPalette palette, bool highContrast)
    {
        if (highContrast) return;
        var dark = palette.TideBase.ToHsl().L < .5;
        switch (palette.Theme)
        {
            case CuiTheme.Bubble:
                // Glossy bubble selection pill matching the "Difficult to Mastered" reference,
                // plus soft sky-cerulean primary buttons/sliders instead of harsh neon blue.
                if (!dark)
                {
                    var left = Mix(Color.Parse("#D4E2FF"), palette.Accent, .14);
                    var right = Mix(Color.Parse("#DCF5FD"), palette.Accent, .08);
                    var pill = Gradient(0, (0, left), (1, right));
                    var ink = new SolidColorBrush(CuiContrast.EnsureForegroundContrast(Color.Parse("#13345B"), left, 7));
                    resources["CuiNavigationSelectionBrush"] = pill;
                    resources["CuiNavigationSelectionForegroundBrush"] = ink;
                    resources["CuiSelectionBrush"] = pill;
                    resources["CuiSelectionForegroundBrush"] = ink;
                    var bubblePrimary = Gradient(90, (0, Color.Parse("#4B96F7")), (1, Color.Parse("#2B7CEB")));
                    resources["CuiAccentPrimaryBrush"] = bubblePrimary;
                    resources["CuiAccentBrush"] = bubblePrimary;
                    resources["CuiAccentPrimaryForegroundBrush"] = Brushes.White;
                }
                else
                {
                    var left = Mix(Color.Parse("#2C4C82"), palette.Accent, .26);
                    var right = Mix(Color.Parse("#245D80"), palette.Accent, .18);
                    var pill = Gradient(0, (0, left), (1, right));
                    var ink = new SolidColorBrush(Color.Parse("#F4F9FF"));
                    resources["CuiNavigationSelectionBrush"] = pill;
                    resources["CuiNavigationSelectionForegroundBrush"] = ink;
                    resources["CuiSelectionBrush"] = pill;
                    resources["CuiSelectionForegroundBrush"] = ink;
                    var bubblePrimary = Gradient(90, (0, Color.Parse("#5CA6FF")), (1, Color.Parse("#3A88F0")));
                    resources["CuiAccentPrimaryBrush"] = bubblePrimary;
                    resources["CuiAccentBrush"] = bubblePrimary;
                    resources["CuiAccentPrimaryForegroundBrush"] = Brushes.White;
                }
                break;
            case CuiTheme.FrostedGlass:
                if (dark)
                {
                    // Luminous solid white active pill on smoked glass (Hi Robbie "Living Room" reference),
                    // paired with warm luminous amber-coral accents matching the smart-home sliders.
                    var pill = new SolidColorBrush(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
                    var ink = new SolidColorBrush(Color.Parse("#181414"));
                    resources["CuiNavigationSelectionBrush"] = pill;
                    resources["CuiNavigationSelectionForegroundBrush"] = ink;
                    resources["CuiSelectionBrush"] = pill;
                    resources["CuiSelectionForegroundBrush"] = ink;
                    var warmPrimary = Gradient(90, (0, Color.Parse("#F08E59")), (1, Color.Parse("#D96F3B")));
                    resources["CuiAccentPrimaryBrush"] = warmPrimary;
                    resources["CuiAccentBrush"] = warmPrimary;
                    resources["CuiAccentPrimaryForegroundBrush"] = Brushes.White;
                }
                else
                {
                    // Soft dreamy lavender-violet active pills & primary accents (Chats reference).
                    var fill = Gradient(0, (0, Color.Parse("#AC78F7")), (1, Color.Parse("#915BF0")));
                    resources["CuiNavigationSelectionBrush"] = fill;
                    resources["CuiNavigationSelectionForegroundBrush"] = Brushes.White;
                    resources["CuiAccentPrimaryBrush"] = fill;
                    resources["CuiAccentBrush"] = fill;
                    resources["CuiAccentPrimaryForegroundBrush"] = Brushes.White;
                }
                break;
            case CuiTheme.Cinematic:
                // Punchy comic highlight pill (like "NEW!" yellow badge with heavy dark ink).
                var comicInk = new SolidColorBrush(CuiContrast.EnsureForegroundContrast(Color.Parse("#11131D"), palette.Accent, 7));
                resources["CuiNavigationSelectionBrush"] = resources["CuiAccentPrimaryBrush"];
                resources["CuiNavigationSelectionForegroundBrush"] = comicInk;
                resources["CuiSelectionBrush"] = resources["CuiAccentPrimaryBrush"];
                resources["CuiSelectionForegroundBrush"] = comicInk;
                break;
        }
    }

    public static void ApplyForeground(IResourceDictionary resources, CuiPalette palette)
    {
        if (palette.Theme is not (CuiTheme.FrostedGlass or CuiTheme.Metallic or CuiTheme.Western)) return;
        var panel = Composite(palette.Panel, palette.TideBase);
        foreach (var state in new[] { "", "Hover", "Pressed" })
        {
            var brush = resources[$"CuiButton{state}Brush"];
            // Frosted Glass uses translucent solid buttons. Check their visible
            // colour after compositing, including hover and pressed states.
            Color[] samples = brush switch
            {
                ISolidColorBrush solid => [Composite(solid.Color, panel)],
                IGradientBrush gradient => gradient.GradientStops.Select(stop => Composite(stop.Color, panel)).ToArray(),
                _ => []
            };
            if (samples.Length == 0) continue;
            if (brush is ISolidColorBrush &&
                resources[$"CuiButton{state}ForegroundBrush"] is ISolidColorBrush current &&
                CuiContrast.Ratio(current.Color, samples[0]) >= 4.5) continue;
            var candidates = new[] { palette.Text, palette.AccentInk, Colors.Black, Colors.White };
            var ink = samples.Min(sample => CuiContrast.Ratio(palette.Text, sample)) >= 4.5 ? palette.Text :
                candidates.OrderByDescending(colour => samples.Min(sample => CuiContrast.Ratio(colour, sample))).First();
            if (brush is ILinearGradientBrush linear && samples.Any(sample => CuiContrast.Ratio(ink, sample) < 4.5))
            {
                var accessible = new LinearGradientBrush { StartPoint = linear.StartPoint, EndPoint = linear.EndPoint };
                foreach (var stop in linear.GradientStops)
                    accessible.GradientStops.Add(new GradientStop(ReadableSurface(stop.Color, panel, ink), stop.Offset));
                resources[$"CuiButton{state}Brush"] = accessible.ToImmutable();
            }
            resources[$"CuiButton{state}ForegroundBrush"] = new SolidColorBrush(ink).ToImmutable();
            resources[$"HavenButton{state}ForegroundBrush"] = resources[$"CuiButton{state}ForegroundBrush"];
        }
    }

    private static Color Composite(Color foreground, Color background) =>
        Mix(background, Opaque(foreground), foreground.A / 255d);

    private static Color ReadableSurface(Color colour, Color background, Color ink)
    {
        if (CuiContrast.Ratio(ink, Composite(colour, background)) >= 4.5) return colour;
        var target = CuiContrast.Ratio(ink, Colors.Black) >= CuiContrast.Ratio(ink, Colors.White) ? Colors.Black : Colors.White;
        // Bounded search keeps authored opacity and changes only the stop's
        // necessary tonal distance, measured after composition with the panel.
        var low = 0d; var high = 1d;
        for (var i = 0; i < 16; ++i)
        {
            var middle = (low + high) / 2;
            if (CuiContrast.Ratio(ink, Composite(Mix(colour, target, middle), background)) >= 4.5) high = middle;
            else low = middle;
        }
        return Mix(colour, target, high);
    }

    private static Color Opaque(Color value) => Color.FromRgb(value.R, value.G, value.B);

    private static Color Mix(Color from, Color to, double amount) => Color.FromArgb(from.A,
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static IBrush Gradient(double degrees, params (double Offset, Color Colour)[] stops)
    {
        var angle = degrees * Math.PI / 180;
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5 - Math.Cos(angle) / 2, .5 - Math.Sin(angle) / 2, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.5 + Math.Cos(angle) / 2, .5 + Math.Sin(angle) / 2, RelativeUnit.Relative)
        };
        foreach (var (offset, colour) in stops) brush.GradientStops.Add(new GradientStop(colour, offset));
        return brush.ToImmutable();
    }

    private static IBrush RadialComicBackdrop(Color center, Color mid, Color edge)
    {
        var radial = new RadialGradientBrush
        {
            Center = new RelativePoint(0.55, 0.25, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.55, 0.25, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative)
        };
        radial.GradientStops.Add(new GradientStop(center, 0));
        radial.GradientStops.Add(new GradientStop(mid, 0.55));
        radial.GradientStops.Add(new GradientStop(edge, 1));
        return radial.ToImmutable();
    }

    private static IBrush FrostedBokehBackdrop(Color baseColor, params (Point Center, double Radius, Color Glow)[] orbs)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(baseColor),
            Geometry = new RectangleGeometry(new Rect(0, 0, 1, 1))
        });
        foreach (var (center, radius, glow) in orbs)
        {
            var radial = new RadialGradientBrush
            {
                Center = new RelativePoint(center.X, center.Y, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(center.X, center.Y, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(radius, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(radius, RelativeUnit.Relative)
            };
            radial.GradientStops.Add(new GradientStop(glow, 0));
            radial.GradientStops.Add(new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 1));
            group.Children.Add(new GeometryDrawing
            {
                Brush = radial,
                Geometry = new RectangleGeometry(new Rect(0, 0, 1, 1))
            });
        }
        return new DrawingBrush(group)
        {
            Stretch = Stretch.Fill,
            SourceRect = new RelativeRect(0, 0, 1, 1, RelativeUnit.Relative),
            DestinationRect = new RelativeRect(0, 0, 1, 1, RelativeUnit.Relative)
        };
    }
}
