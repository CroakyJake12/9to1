#if !ANDROID
using System.Numerics;
using Avalonia.Platform;
using SkiaSharp;

namespace Haven.Desktop.Views.Pages.Motion;

/// <summary>Native animated title generator. Project a moving, layered ribbon
/// field in perspective at each tick of the sequence clock.</summary>
internal static class MotionTitles
{
    internal const int Width = 960, Height = 540, Rate = 24;

    internal static byte[][] Draw(string title, string subtitle, string style, int seed, int count,
        IProgress<string> progress, CancellationToken token)
    {
        if (title.Length is < 1 or > 64 || subtitle.Length > 96 || title.Any(char.IsControl) || subtitle.Any(char.IsControl))
            throw new ArgumentException("Use one title line up to 64 characters and one subtitle up to 96.");
        var (dark, light, accent) = style switch
        {
            "Aurora" => (new SKColor(5, 17, 31), new SKColor(69, 226, 192), new SKColor(101, 136, 255)),
            "Ember" => (new SKColor(25, 11, 29), new SKColor(255, 193, 85), new SKColor(252, 75, 116)),
            "Iris" => (new SKColor(12, 9, 35), new SKColor(181, 128, 255), new SKColor(71, 188, 253)),
            _ => throw new ArgumentException("Choose a title colour palette.")
        };
        using var mainStream = AssetLoader.Open(new Uri("avares://Haven/Assets/Fonts/MontserratStatic/Montserrat-Bold.ttf"));
        using var subStream = AssetLoader.Open(new Uri("avares://Haven/Assets/Fonts/MontserratStatic/Montserrat-Medium.ttf"));
        using var bold = SKTypeface.FromStream(mainStream);
        using var medium = SKTypeface.FromStream(subStream);
        using var text = new SKPaint { IsAntialias = true, Color = SKColors.White };
        using var heading = new SKFont(bold, 82);
        using var small = new SKFont(medium, 23);
        heading.Size *= Math.Min(1, 744f / Math.Max(1, heading.MeasureText(title, text)));
        small.Size *= Math.Min(1, 640f / Math.Max(1, small.MeasureText(subtitle, text)));
        var frameSet = new byte[count][];
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque))
            ?? throw new InvalidOperationException("Unable to allocate the title surface.");
        var canvas = surface.Canvas;
        var rng = new Random(seed);
        var bias = rng.NextSingle() * MathF.Tau;
        var dust = Enumerable.Range(0, 1024).Select(_ => new Vector3(
            rng.NextSingle() * 1900 - 950, rng.NextSingle() * 1100 - 550, rng.NextSingle() * 1200 - 280)).ToArray();
        using var streak = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, BlendMode = SKBlendMode.Plus };
        using var point = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
        using var halo = new SKPaint { IsAntialias = true };
        using var screen = new SKPaint();
        using var shade = SKShader.CreateRadialGradient(new(480, 270), 480, [dark.WithAlpha(220), dark.WithAlpha(120), dark.WithAlpha(0)],
            [0f, .46f, 1f], SKShaderTileMode.Clamp);
        screen.Shader = shade;
        using var path = new SKPath();

        static SKPoint Project(Vector3 p)
        {
            var perspective = 860f / (900 + p.Z);
            return new(480 + p.X * perspective, 270 + p.Y * perspective);
        }

        void Glow(SKPoint center, float radius, SKColor hue, byte strength)
        {
            using var gradient = SKShader.CreateRadialGradient(center, radius,
                [hue.WithAlpha(strength), hue.WithAlpha(0)], null, SKShaderTileMode.Clamp);
            halo.Shader = gradient;
            halo.BlendMode = SKBlendMode.Plus;
            canvas.DrawCircle(center.X, center.Y, radius, halo);
        }

        static float Ease(float t)
        {
            var x = Math.Clamp(t, 0, 1);
            return x * x * (3 - 2 * x);
        }

        for (var frame = 0; frame < count; frame++)
        {
            token.ThrowIfCancellationRequested();
            var phase = frame / (count - 1f);
            var turn = phase * MathF.Tau;
            var camera = Matrix4x4.CreateRotationY(.14f * MathF.Sin(turn)) *
                         Matrix4x4.CreateRotationZ(.09f * MathF.Cos(turn));
            canvas.Clear(dark);
            Glow(new(100 + 160 * MathF.Sin(turn), 490), 600, light, 45);
            Glow(new(850, 70 + 130 * MathF.Cos(turn)), 570, accent, 68);
            for (var i = 0; i < dust.Length; i++)
            {
                var pos = Vector3.Transform(dust[i], camera);
                pos.Z -= 90 * MathF.Sin(turn + i * .05f);
                var p = Project(pos);
                if (p.X < 0 || p.Y < 0 || p.X > Width || p.Y > Height) continue;
                var focus = 860f / (900 + pos.Z);
                var depth = MathF.Abs(pos.Z - 80) / 1000;
                point.Color = (i % 4 == 0 ? accent : SKColors.White).WithAlpha((byte)(38 + 46 * (1 + MathF.Sin(turn + i))));
                canvas.DrawCircle(p.X, p.Y, (.55f + depth * .95f) * focus, point);
            }
            for (var side = 0; side < 2; side++)
            {
                var sign = side == 0 ? 1 : -1;
                var hue = side == 0 ? light : accent;
                SKPoint Sample(float u, float layer)
                {
                    var angle = 5.4f * u + turn * sign + bias + side * 1.46f;
                    var x = (u - .5f) * 1610;
                    var y = sign * (211 + 68 * MathF.Sin(angle + layer) +
                        28 * MathF.Sin(2 * angle - layer * 3) + 61 * layer * MathF.Cos(angle + 1.6f));
                    var z = -46 + 200 * MathF.Cos(angle + layer * .8f) + 72 * layer;
                    return Project(Vector3.Transform(new Vector3(x, y, z), camera));
                }
                for (var layer = -34; layer <= 34; layer++)
                {
                    var v = layer / 34f;
                    path.Rewind();
                    path.MoveTo(Sample(0, v));
                    for (var i = 1; i <= 144; i++) path.LineTo(Sample(i / 144f, v));
                    var falloff = 1 - MathF.Abs(v);
                    streak.StrokeWidth = .68f + .56f * falloff;
                    streak.Color = hue.WithAlpha((byte)(12 + 65 * falloff * falloff));
                    canvas.DrawPath(path, streak);
                    if (layer % 6 == 0)
                    {
                        var u = ((phase + (layer + 36) / 72f) % 1) * .77f + .11f;
                        var p = Sample(side == 0 ? u : 1 - u, v);
                        Glow(p, 22 + 38 * falloff, hue, 75);
                        point.Color = SKColors.White.WithAlpha(220);
                        canvas.DrawCircle(p.X, p.Y, .9f + falloff, point);
                    }
                }
            }
            canvas.DrawRect(0, 0, Width, Height, screen);
            var visibility = Ease(phase * 5.5f) * Ease((1 - phase) * 7);
            var baseline = 270 + heading.Size * .35f - (subtitle.Length == 0 ? 0 : 20);
            canvas.Save();
            canvas.Translate(480, 270 + 19 * (1 - visibility));
            canvas.Scale(.91f + .12f * Ease(phase));
            text.Color = SKColors.White.WithAlpha((byte)(255 * visibility));
            canvas.DrawText(title, 0, baseline - 270, SKTextAlign.Center, heading, text);
            if (subtitle.Length > 0)
            {
                var reveal = Ease((phase - .12f) * 6) * Ease((1 - phase) * 7);
                text.Color = light.WithAlpha((byte)(255 * reveal));
                canvas.DrawText(subtitle, 0, baseline - 217 + 12 * (1 - reveal), SKTextAlign.Center, small, text);
            }
            canvas.Restore();
            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("Could not encode a title frame.");
            frameSet[frame] = encoded.ToArray();
            progress.Report($"Rendering title · {frame + 1} / {count}");
        }
        return frameSet;
    }
}
#endif
