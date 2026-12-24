using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Self-contained isometric illustrations for the Entity and Entity Prefab
/// template gallery. Every template receives a distinctive 3D composition rendered with
/// one consistent light direction, perspective, shadow and material treatment. The
/// illustration is generated from the template metadata key rather than loaded from a
/// game asset, so it works in any project and both Professional and Glow themes.</summary>
internal sealed class GamesTemplateIllustration : Control
{
    private static readonly Color Ink = Color.Parse("#0B1220");
    private static readonly Color Slate = Color.Parse("#16233A");
    private static readonly Color Steel = Color.Parse("#5B7CA8");
    private static readonly Color Ice = Color.Parse("#D8ECFF");
    private static readonly Color Mint = Color.Parse("#5DE2C2");
    private static readonly Color Amber = Color.Parse("#FFB84D");
    private static readonly Color Coral = Color.Parse("#FF7A6B");
    private static readonly Color Violet = Color.Parse("#A78BFA");

    private string _illustrationKey = "template-blank";
    public string IllustrationKey
    {
        get => _illustrationKey;
        set { if (!string.Equals(_illustrationKey, value, StringComparison.Ordinal)) { _illustrationKey = value; InvalidateVisual(); } }
    }

    public GamesTemplateIllustration()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 2 || bounds.Height <= 2) return;
        var accent = AccentFor(_illustrationKey);
        var radius = Math.Min(18, Math.Min(bounds.Width, bounds.Height) * 0.12);
        using (context.PushClip(new RoundedRect(bounds, radius)))
        {
            var background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Blend(Ink, accent, 0.16), 0),
                    new GradientStop(Blend(Slate, accent, 0.34), 0.62),
                    new GradientStop(Blend(Ink, accent, 0.10), 1)
                }
            };
            context.FillRectangle(background, bounds);
            var glow = new RadialGradientBrush
            {
                Center = new RelativePoint(0.28, 0.22, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.28, 0.22, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.62, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.62, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(WithAlpha(accent, 0.42), 0),
                    new GradientStop(WithAlpha(accent, 0.10), 0.55),
                    new GradientStop(WithAlpha(accent, 0), 1)
                }
            };
            context.FillRectangle(glow, bounds);
            var scale = Math.Min(bounds.Width / 210.0, bounds.Height / 126.0);
            var offsetX = (bounds.Width - 210 * scale) / 2;
            var offsetY = (bounds.Height - 126 * scale) / 2;
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
            {
                DrawGround(context, accent);
                DrawMotif(context, accent, _illustrationKey);
            }
        }
    }

    private static Color AccentFor(string key) => key switch
    {
        "template-player" or "template-npc" => Mint,
        "template-vehicle" or "template-ranged-hitscan" => Amber,
        "template-creature" or "template-ranged-pellet" => Coral,
        "template-ranged-projectile" or "template-melee-weapon" => Violet,
        "template-ui" or "template-audio-player" or "template-sequence-player" => Color.Parse("#58C4FF"),
        "template-physics-object" or "template-object-spawner" => Color.Parse("#FF9F6B"),
        "template-fort-character" => Color.Parse("#F6D365"),
        _ => Color.Parse("#6FA8FF")
    };

    private static void DrawGround(DrawingContext context, Color accent)
    {
        var shadow = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(120, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 1)
            }
        };
        context.DrawEllipse(shadow, null, new Point(105, 98), 62, 18);
        var ring = new Pen(new SolidColorBrush(WithAlpha(accent, 0.35)), 1.2);
        context.DrawEllipse(null, ring, new Point(105, 98), 56, 15);
        context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(accent, 0.14)), 1), new Point(38, 98), new Point(172, 98));
    }

    private static Point P(double x, double y) => new(x, y);

    private static void IsoBox(DrawingContext context, double x, double y, double w, double d, double h, Color tint, double alpha = 1)
    {
        // Isometric extrusion: top face, left face and right face with a single light source from the upper left.
        var top = new[]
        {
            P(x, y), P(x + w, y + d * 0.5), P(x, y + d), P(x - w, y + d * 0.5)
        };
        var left = new[]
        {
            P(x - w, y + d * 0.5), P(x, y + d), P(x, y + d + h), P(x - w, y + d * 0.5 + h)
        };
        var right = new[]
        {
            P(x, y + d), P(x + w, y + d * 0.5), P(x + w, y + d * 0.5 + h), P(x, y + d + h)
        };
        var topColor = WithAlpha(Blend(tint, Colors.White, 0.42), alpha);
        var leftColor = WithAlpha(Blend(tint, Colors.Black, 0.18), alpha);
        var rightColor = WithAlpha(Blend(tint, Colors.Black, 0.48), alpha);
        context.DrawGeometry(new SolidColorBrush(leftColor), new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.10 * alpha)), 0.8), Polygon(left));
        context.DrawGeometry(new SolidColorBrush(rightColor), new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.08 * alpha)), 0.8), Polygon(right));
        context.DrawGeometry(new SolidColorBrush(topColor), new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.25 * alpha)), 0.8), Polygon(top));
        if (h > 1)
        {
            // Light edge along the top-left face.
            context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.35 * alpha)), 1.1), P(x, y), P(x - w, y + d * 0.5));
        }
    }

    private static StreamGeometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var writer = geometry.Open())
        {
            writer.BeginFigure(points[0], true);
            for (var index = 1; index < points.Length; index++) writer.LineTo(points[index]);
            writer.EndFigure(true);
        }
        return geometry;
    }

    private static void Glow(DrawingContext context, Point centre, double radius, Color color, double alpha)
    {
        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(WithAlpha(color, alpha), 0),
                new GradientStop(WithAlpha(color, 0), 1)
            }
        };
        context.DrawEllipse(brush, null, centre, radius, radius);
    }

    private static void Beam(DrawingContext context, Point from, Point to, Color color, double width, double alpha)
    {
        context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(color, alpha * 0.25)), width * 2.4), from, to);
        context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(color, alpha)), width), from, to);
    }

    private static void DrawMotif(DrawingContext context, Color accent, string key)
    {
        switch (key)
        {
            case "template-object":
                IsoBox(context, 104, 33, 34, 34, 32, accent);
                break;
            case "template-blank":
                IsoBox(context, 104, 33, 32, 32, 30, Blend(accent, Steel, 0.55), 0.35);
                IsoBox(context, 104, 33, 32, 32, 30, Blend(accent, Steel, 0.25), 0.35);
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.85)), 1.6), P(72, 52), P(104, 33));
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(accent, 0.9)), 1.4), P(104, 33), P(136, 52));
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.45)), 1), P(104, 33), P(104, 97));
                break;
            case "template-player":
                Glow(context, P(104, 52), 44, accent, 0.36);
                IsoBox(context, 104, 76, 15, 14, 12, Blend(accent, Ink, 0.25));
                IsoBox(context, 104, 55, 20, 18, 15, accent);
                IsoBox(context, 104, 33, 13, 12, 9, Blend(accent, Ice, 0.45));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.9)), null, P(104, 29), 6, 6);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(accent, 0.9)), 2), P(104, 99), 26, 6);
                break;
            case "template-ui":
                IsoBox(context, 104, 42, 40, 20, 26, Blend(accent, Ink, 0.4));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(Ice, 0.15)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.7)), 1.2), new RoundedRect(new Rect(72, 34, 64, 40), 5));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(accent, 0.8)), null, new RoundedRect(new Rect(78, 40, 18, 5), 2));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(Colors.White, 0.28)), null, new RoundedRect(new Rect(78, 49, 42, 3), 1.5));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(Colors.White, 0.18)), null, new RoundedRect(new Rect(78, 55, 32, 3), 1.5));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(accent, 0.85)), null, new RoundedRect(new Rect(78, 62, 24, 7), 3));
                break;
            case "template-npc":
                IsoBox(context, 92, 50, 15, 14, 16, accent);
                IsoBox(context, 92, 30, 11, 11, 9, Blend(accent, Ice, 0.4));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.9)), null, P(120, 62), 6, 6);
                IsoBox(context, 122, 68, 8, 8, 8, Blend(accent, Steel, 0.5));
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(Amber, 0.85)), 1.4), P(120, 62), 14, 14);
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Amber, 0.8)), 1.4), P(120, 62), P(132, 52));
                break;
            case "template-creature":
                IsoBox(context, 104, 60, 30, 18, 16, accent);
                IsoBox(context, 137, 46, 14, 13, 11, Blend(accent, Ice, 0.2));
                IsoBox(context, 142, 31, 4, 4, 8, Amber);
                IsoBox(context, 130, 33, 4, 4, 8, Amber);
                IsoBox(context, 84, 78, 6, 6, 12, Blend(accent, Ink, 0.2));
                IsoBox(context, 118, 86, 6, 6, 12, Blend(accent, Ink, 0.2));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.95)), null, P(148, 48), 2.2, 2.2);
                break;
            case "template-physics-object":
                Glow(context, P(104, 104), 32, Amber, 0.42);
                using (context.PushTransform(Matrix.CreateRotation(-0.22) * Matrix.CreateTranslation(10, -8)))
                    IsoBox(context, 100, 40, 26, 24, 22, accent);
                Beam(context, P(64, 38), P(81, 46), Amber, 2, 0.8);
                Beam(context, P(58, 50), P(77, 55), Amber, 2, 0.55);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(Amber, 0.65)), 1.6), P(104, 104), 42, 9);
                break;
            case "template-vehicle":
                Glow(context, P(105, 66), 58, accent, 0.25);
                IsoBox(context, 104, 68, 46, 30, 10, accent);
                IsoBox(context, 108, 48, 24, 20, 12, Blend(accent, Ink, 0.35));
                context.DrawRectangle(new SolidColorBrush(WithAlpha(Ice, 0.5)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.7)), 1), new RoundedRect(new Rect(90, 50, 26, 12), 3));
                foreach (var (wx, wy) in new[] { (74.0, 88.0), (118.0, 98.0), (150.0, 82.0) })
                {
                    context.DrawEllipse(new SolidColorBrush(Blend(Ink, Steel, 0.3)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.35)), 1.2), P(wx, wy), 11, 7);
                    context.DrawEllipse(new SolidColorBrush(WithAlpha(Steel, 0.8)), null, P(wx, wy), 4.5, 3);
                }
                Beam(context, P(150, 76), P(178, 68), Amber, 2.2, 0.95);
                break;
            case "template-inventory-system":
                IsoBox(context, 104, 48, 34, 26, 28, Blend(accent, Ink, 0.15));
                IsoBox(context, 104, 44, 37, 9, 6, accent);
                context.DrawRectangle(new SolidColorBrush(WithAlpha(Amber, 0.9)), null, new RoundedRect(new Rect(101, 60, 6, 14), 2));
                for (var row = 0; row < 2; row++)
                    for (var col = 0; col < 3; col++)
                        context.DrawRectangle(new SolidColorBrush(WithAlpha(Ice, 0.22)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.45)), 1), new RoundedRect(new Rect(120 + col * 13, 70 + row * 12, 9, 8), 2));
                break;
            case "template-item":
                Glow(context, P(104, 58), 42, Amber, 0.34);
                var gem = new[]
                {
                    P(104, 26), P(132, 52), P(104, 92), P(76, 52)
                };
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Amber, 0.92)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.75)), 1.2), Polygon(gem));
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Colors.White, 0.28)), null, Polygon(P(104, 26), P(104, 92), P(76, 52)));
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Ice, 0.8)), 1), P(104, 26), P(104, 92));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ink, 0.55)), null, P(104, 99), 34, 8);
                break;
            case "template-ranged-hitscan":
                IsoBox(context, 88, 56, 40, 16, 9, accent);
                IsoBox(context, 60, 70, 12, 10, 15, Blend(accent, Ink, 0.35));
                IsoBox(context, 106, 42, 17, 8, 5, Blend(Steel, Ink, 0.1));
                Beam(context, P(128, 58), P(186, 48), Amber, 2.2, 0.95);
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Amber, 0.9)), null, P(184, 48), 4, 4);
                Glow(context, P(184, 48), 15, Amber, 0.6);
                break;
            case "template-ranged-projectile":
                context.DrawEllipse(new RadialGradientBrush
                {
                    Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                    GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                    RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                    RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(WithAlpha(Violet, 0.75), 0), new GradientStop(WithAlpha(Violet, 0), 1) }
                }, null, P(150, 52), 28, 28);
                IsoBox(context, 110, 54, 34, 14, 8, accent);
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Ice, 0.85)), new Pen(new SolidColorBrush(WithAlpha(accent, 0.9)), 1.2), Polygon(P(144, 50), P(170, 56), P(144, 62), P(156, 56)));
                Beam(context, P(108, 60), P(62, 77), Violet, 2, 0.8);
                Beam(context, P(112, 52), P(70, 66), Violet, 1.4, 0.45);
                break;
            case "template-ranged-pellet":
                IsoBox(context, 82, 60, 34, 15, 9, accent);
                for (var index = 0; index < 3; index++)
                {
                    var y = 44 + index * 12;
                    Beam(context, P(116, 62), P(180, y), Amber, 1.4, 0.8 - index * 0.14);
                    context.DrawEllipse(new SolidColorBrush(WithAlpha(Amber, 0.9)), null, P(180, y), 3.2, 3.2);
                }
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.75)), null, P(184, 62), 2.6, 2.6);
                break;
            case "template-melee-weapon":
                using (context.PushTransform(Matrix.CreateRotation(0.5) * Matrix.CreateTranslation(-16, 22)))
                {
                    var blade = new[] { P(104, 20), P(116, 60), P(104, 74), P(92, 60) };
                    context.DrawGeometry(new SolidColorBrush(WithAlpha(Ice, 0.92)), new Pen(new SolidColorBrush(WithAlpha(Violet, 0.9)), 1.2), Polygon(blade));
                    context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Violet, 0.7)), 1), P(104, 24), P(104, 70));
                    IsoBox(context, 104, 78, 24, 9, 5, Amber);
                    IsoBox(context, 104, 86, 6, 6, 15, Blend(Steel, Ink, 0.2));
                }
                Glow(context, P(152, 26), 18, Violet, 0.4);
                break;
            case "template-object-spawner":
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(accent, 0.8)), 3), P(104, 62), 30, 40);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(Ice, 0.35)), 1.4), P(104, 62), 38, 48);
                Glow(context, P(104, 62), 38, accent, 0.42);
                IsoBox(context, 104, 46, 16, 16, 15, accent);
                Beam(context, P(104, 24), P(104, 14), Ice, 1.8, 0.8);
                Beam(context, P(84, 36), P(76, 29), Ice, 1.8, 0.8);
                Beam(context, P(124, 36), P(132, 29), Ice, 1.8, 0.8);
                break;
            case "template-trigger-zone":
                Glow(context, P(104, 82), 56, accent, 0.35);
                for (var ring = 0; ring < 3; ring++)
                    context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(accent, 0.8 - ring * 0.22)), 2.4 - ring * 0.5), P(104, 86), 54 - ring * 11, 18 - ring * 4);
                Beam(context, P(104, 86), P(104, 30), accent, 2, 0.85);
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.95)), null, P(104, 26), 5, 5);
                Glow(context, P(104, 26), 16, accent, 0.65);
                break;
            case "template-audio-player":
                IsoBox(context, 96, 42, 26, 24, 34, Blend(accent, Ink, 0.25));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(accent, 0.95)), new Pen(new SolidColorBrush(WithAlpha(Ice, 0.6)), 1.2), P(96, 66), 13, 16);
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ink, 0.8)), null, P(96, 66), 5, 6);
                for (var wave = 0; wave < 3; wave++)
                {
                    var rect = new Rect(120 + wave * 14, 46 - wave * 6, 10, 40 + wave * 12);
                    context.DrawRectangle(null, new Pen(new SolidColorBrush(WithAlpha(accent, 0.8 - wave * 0.18)), 2.2), new RoundedRect(rect, 5));
                }
                break;
            case "template-sequence-player":
                for (var index = 0; index < 4; index++)
                {
                    var y = 46 + index * 14;
                    context.DrawRectangle(new SolidColorBrush(WithAlpha(Steel, 0.25)), null, new RoundedRect(new Rect(48, y, 114, 8), 4));
                    context.DrawRectangle(new SolidColorBrush(WithAlpha(index % 2 == 0 ? accent : Violet, 0.9)), null,
                        new RoundedRect(new Rect(54 + index * 17, y, 28 + index * 11, 8), 4));
                }
                Beam(context, P(116, 36), P(116, 100), Amber, 2, 0.95);
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Amber, 0.95)), null, Polygon(P(116, 36), P(124, 42), P(116, 48)));
                context.DrawEllipse(new SolidColorBrush(WithAlpha(Ice, 0.9)), null, P(60, 34), 6, 6);
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Ice, 0.9)), null, Polygon(P(58, 29), P(58, 39), P(66, 34)));
                break;
            case "template-barrier":
                Glow(context, P(104, 64), 54, accent, 0.25);
                IsoBox(context, 62, 44, 10, 10, 44, Blend(Steel, Ink, 0.15));
                IsoBox(context, 146, 44, 10, 10, 44, Blend(Steel, Ink, 0.15));
                var wall = new[]
                {
                    P(68, 52), P(142, 52), P(142, 98), P(68, 98)
                };
                var wallBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(WithAlpha(accent, 0.65), 0),
                        new GradientStop(WithAlpha(accent, 0.14), 1)
                    }
                };
                context.DrawGeometry(wallBrush, new Pen(new SolidColorBrush(WithAlpha(Ice, 0.75)), 1.4), Polygon(wall));
                for (var line = 0; line < 4; line++)
                    context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Ice, 0.28)), 1), P(78 + line * 16, 56), P(78 + line * 16, 94));
                break;
            case "template-fort-character":
                IsoBox(context, 104, 42, 30, 28, 28, accent);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(WithAlpha(Ice, 0.8)), 2), P(104, 48), 18, 18);
                break;
            default:
                IsoBox(context, 104, 38, 30, 28, 28, accent);
                break;
        }
    }

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B);

    private static Color Blend(Color left, Color right, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb((byte)(left.A * (1 - amount) + right.A * amount),
            (byte)(left.R * (1 - amount) + right.R * amount),
            (byte)(left.G * (1 - amount) + right.G * amount),
            (byte)(left.B * (1 - amount) + right.B * amount));
    }
}
