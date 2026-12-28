using Haven.UI.Components;
using HavenImageComponent = Haven.UI.Components.Image;
using Xunit;

namespace Haven.UI.Tests;

public sealed class HavenUiDrawingTests
{
    [Fact]
    public void Shadow_vocabulary_resolves_named_and_explicit_effects()
    {
        Assert.True(HavenEffects.TryResolveShadow("Card", out var named));
        Assert.NotNull(named);
        Assert.Equal(34, named.Blur);
        Assert.Equal(14, named.OffsetY);
        Assert.Equal(.40, named.Opacity);
        Assert.Equal("Shadow", Assert.IsType<HavenTokenBrush>(named.Brush).Token);

        Assert.True(HavenEffects.TryResolveShadow("2px 4px 12px -1px Accent 0.65", out var explicitShadow));
        Assert.NotNull(explicitShadow);
        Assert.Equal(new HavenShadow(new HavenTokenBrush("Accent"), 12, 2, 4, -1, .65), explicitShadow);
        Assert.False(HavenEffects.TryResolveShadow("None", out var none));
        Assert.Null(none);
    }

    [Theory]
    [InlineData("0 0 nope 0 Shadow")]
    [InlineData("0 0 12 0 Shadow 1.5")]
    [InlineData("not-a-shadow")]
    public void Invalid_shadow_values_fail_at_the_framework_boundary(string value)
    {
        Assert.Throws<FormatException>(() => HavenEffects.TryResolveShadow(value, out _));
        Assert.Throws<HavenMarkupException>(() =>
            new HavenMarkupParser().Parse($"<Page Shadow='{value}' />", "shadow-test.hui"));
    }

    [Fact]
    public void Scene_renderer_preserves_effect_media_and_icon_semantics()
    {
        var root = new Container { Layout = HavenLayout.Horizontal };
        root.SetValue(HavenProperties.Width, HavenLength.Px(320));
        root.SetValue(HavenProperties.Height, HavenLength.Px(120));
        root.SetValue(HavenProperties.Background, "Surface");
        root.SetValue(HavenProperties.Shadow, "Card");

        var image = new HavenImageComponent { Source = "avares://Haven/Assets/haven-1024.png", Fit = HavenImageFit.Cover };
        var icon = new Icon { Key = "search" };
        root.Add(image);
        root.Add(icon);
        new HavenLayoutEngine().Layout(root, new HavenSize(320, 120), HavenPlatform.Windows, new FixedMeasure());

        var commands = new HavenSceneRenderer().Render(root).ToArray();
        var shadowIndex = Array.FindIndex(commands, command => command is HavenShadowCommand);
        var fillIndex = Array.FindIndex(commands, command => command is HavenFillRoundedRectCommand);
        Assert.InRange(shadowIndex, 0, commands.Length - 1);
        Assert.True(fillIndex > shadowIndex);
        Assert.Contains(commands, command => command is HavenImageCommand { Layout: HavenImageLayout.Cover });
        Assert.Contains(commands, command => command is HavenIconCommand { Key: "search" });
    }

    [Fact]
    public void Icon_geometry_and_surface_metrics_are_backend_neutral_and_visible()
    {
        var search = HavenIconCatalog.Resolve("search");
        Assert.Equal(new HavenRect(0, 0, 24, 24), search.ViewBox);
        Assert.Contains(search.Path.Figures.SelectMany(figure => figure.Segments), segment => segment is HavenArcSegment);

        var fallback = HavenIconCatalog.Resolve("not-registered");
        Assert.NotEmpty(fallback.Path.Figures);
        Assert.All(fallback.Path.Figures, figure => Assert.NotEmpty(figure.Segments));

        // The canonical refresh is the existing packaged line artwork: both sides
        // of the circular motion and its arrow must survive backend-neutral conversion.
        var refresh = HavenIconCatalog.Resolve("refresh");
        Assert.Equal(new HavenRect(0, 0, 24, 24), refresh.ViewBox);
        Assert.Equal(3, refresh.Path.Figures.Count);
        Assert.All(refresh.Path.Figures, figure => Assert.False(figure.Closed));
        Assert.Equal(new HavenPoint(4, 12), refresh.Path.Figures[0].Start);
        Assert.Equal(new HavenPoint(20, 12), refresh.Path.Figures[1].Start);
        var arcs = refresh.Path.Figures.SelectMany(figure => figure.Segments).OfType<HavenArcSegment>().ToArray();
        Assert.Equal(new[] { new HavenPoint(18.93, 8), new HavenPoint(5.07, 16) }, arcs.Select(arc => arc.End));
        Assert.All(arcs, arc =>
        {
            Assert.Equal(new HavenSize(8, 8), arc.Radius);
            Assert.Equal(HavenSweepDirection.Clockwise, arc.SweepDirection);
            Assert.False(arc.IsLargeArc);
        });
        var arrow = refresh.Path.Figures[2];
        Assert.Equal(new HavenPoint(17.65, 6.35), arrow.Start);
        Assert.Equal(new[] { new HavenPoint(20.5, 4), new HavenPoint(20.5, 9.5), new HavenPoint(15, 9.5) },
            arrow.Segments.Cast<HavenLineSegment>().Select(segment => segment.End));

        var metrics = new HavenRenderSurfaceMetrics(new HavenSize(640, 360), 1.5, HavenPlatform.Windows);
        Assert.Equal(new HavenSize(960, 540), metrics.PixelSize);
    }

    [Fact]
    public void Games_gamepad_icon_key_resolves_to_its_own_geometry_not_the_unknown_fallback()
    {
        // Regression (native QA): the Home Apps Games tile rendered the boxed-X
        // unknown fallback because the registered "gamepad" icon key had no
        // entry in the canonical catalog, making Games the only tile with the
        // fallback mark while every sibling tile showed real artwork.
        var gamepad = HavenIconCatalog.Resolve("gamepad");
        var fallback = HavenIconCatalog.Resolve("not-registered");
        Assert.Equal(new HavenRect(0, 0, 24, 24), gamepad.ViewBox);
        Assert.NotEqual(GeometrySignature("not-registered"), GeometrySignature("gamepad"));
        // Body plus D-pad cross plus two action buttons, all inside the view box.
        Assert.Equal(5, gamepad.Path.Figures.Count);
        Assert.True(gamepad.Path.Figures[0].Closed);
        Assert.All(gamepad.Path.Figures, figure =>
        {
            Assert.InRange(figure.Start.X, 0, 24);
            Assert.InRange(figure.Start.Y, 0, 24);
            Assert.All(figure.Segments, segment =>
            {
                var end = segment switch
                {
                    HavenLineSegment line => line.End,
                    HavenQuadraticBezierSegment quad => quad.End,
                    HavenCubicBezierSegment cubic => cubic.End,
                    HavenArcSegment arc => arc.End,
                    _ => figure.Start
                };
                Assert.InRange(end.X, 0, 24);
                Assert.InRange(end.Y, 0, 24);
            });
        });
        Assert.NotEmpty(fallback.Path.Figures);
    }

    [Fact]
    public void Catalogue_app_icon_keys_have_distinct_geometry_not_the_unknown_fallback()
    {
        // Regression (native QA): in the All-apps view the Train, Sculpt,
        // Virtual Device, Connect, Projector and Story Sequences tiles showed
        // the boxed-X unknown fallback because their registered icon keys
        // (train/box/monitor/mail/projector/route) had no catalog geometry.
        var fallbackSignature = GeometrySignature("not-registered");
        var signatures = new List<string>();
        foreach (var key in new[] { "train", "box", "monitor", "mail", "projector", "route" })
        {
            var signature = GeometrySignature(key);
            Assert.NotEqual(fallbackSignature, signature);
            signatures.Add(signature);
            Assert.All(HavenIconCatalog.Resolve(key).Path.Figures, figure =>
            {
                Assert.InRange(figure.Start.X, 0, 24);
                Assert.InRange(figure.Start.Y, 0, 24);
            });
        }
        Assert.Equal(signatures.Count, signatures.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Board_editor_icon_keys_have_distinct_geometry_and_filled_controls_are_closed()
    {
        var distinctKeys = new[]
        {
            "grip", "strikethrough", "subscript", "superscript", "align-left", "align-center",
            "align-right", "bulleted-list", "numbered-list", "image", "paperclip", "edit",
            "section", "table", "chart", "info", "indent-increase", "indent-decrease",
        };
        var signatures = distinctKeys.Select(GeometrySignature).ToArray();
        Assert.Equal(distinctKeys.Length, signatures.Distinct(StringComparer.Ordinal).Count());

        var grip = HavenIconCatalog.Resolve("grip");
        Assert.Equal(6, grip.Path.Figures.Count);
        Assert.All(grip.Path.Figures, figure => Assert.True(figure.Closed));
        foreach (var key in new[] { "align-left", "align-center", "align-right", "bulleted-list" })
            Assert.All(HavenIconCatalog.Resolve(key).Path.Figures, figure => Assert.True(figure.Closed));

        var increaseIndent = HavenIconCatalog.Resolve("indent-increase");
        var decreaseIndent = HavenIconCatalog.Resolve("indent-decrease");
        Assert.Equal(5, increaseIndent.Path.Figures.Count);
        Assert.Equal(5, decreaseIndent.Path.Figures.Count);
        Assert.All(increaseIndent.Path.Figures.Take(2), figure => Assert.False(figure.Closed));
        Assert.All(increaseIndent.Path.Figures.Skip(2), figure => Assert.True(figure.Closed));
        Assert.NotEqual(GeometrySignature("indent-increase"), GeometrySignature("indent-decrease"));

        var table = HavenIconCatalog.Resolve("table");
        Assert.Equal(5, table.Path.Figures.Count);
        Assert.True(table.Path.Figures[0].Closed);
        Assert.All(table.Path.Figures.Skip(1), figure => Assert.False(figure.Closed));
        Assert.Equal(18, HavenIconCatalog.Resolve("subscript").Path.Figures[2].Start.Y);
        Assert.Equal(4, HavenIconCatalog.Resolve("superscript").Path.Figures[2].Start.Y);
    }

    [Fact]
    public void Eraser_catalogue_icon_is_an_angled_eraser_not_a_backspace_key()
    {
        var eraser = HavenIconCatalog.Resolve("eraser");
        Assert.Equal(3, eraser.Path.Figures.Count);
        Assert.True(eraser.Path.Figures[0].Closed);
        Assert.Equal(new HavenPoint(3, 13), eraser.Path.Figures[0].Start);
        Assert.Equal(new HavenPoint(8, 8), eraser.Path.Figures[1].Start);
        Assert.Equal(new HavenPoint(12, 20), eraser.Path.Figures[2].Start);
    }

    private static string GeometrySignature(string key)
    {
        var geometry = HavenIconCatalog.Resolve(key);
        return string.Join("|", geometry.Path.Figures.Select(figure =>
            $"{figure.Start}:{figure.Closed}:{string.Join(";", figure.Segments.Select(segment => segment.ToString()))}"));
    }

    [Fact]
    public void Primary_button_text_uses_fixed_bright_content_token()
    {
        var button = new Button { Content = "Primary action", Variant = ButtonVariant.Primary };
        var command = Assert.Single(new HavenSceneRenderer().Render(button).OfType<HavenTextCommand>());

        Assert.True(command.Layout.CenterVertically);
        Assert.Equal("ButtonTextPrimary", Assert.IsType<HavenTokenBrush>(command.Brush).Token);
    }

    [Fact]
    public void Tertiary_button_text_is_bright_and_requests_vertical_centering()
    {
        var button = new Button { Content = "Readable action", Variant = ButtonVariant.Tertiary };
        var command = Assert.Single(new HavenSceneRenderer().Render(button).OfType<HavenTextCommand>());

        Assert.True(command.Layout.CenterVertically);
        Assert.Equal("ButtonTextSecondary", Assert.IsType<HavenTokenBrush>(command.Brush).Token);
    }

    [Theory]
    [InlineData("chevron-left")]
    [InlineData("window")]
    [InlineData("cpu")]
    [InlineData("bell")]
    [InlineData("file")]
    [InlineData("notes")]
    [InlineData("agents")]
    [InlineData("agent-default")]
    [InlineData("agent-auto")]
    [InlineData("agent-research")]
    [InlineData("messages-square")]
    [InlineData("file-pen")]
    [InlineData("shield-check")]
    [InlineData("flask")]
    [InlineData("puzzle")]
    [InlineData("arrow-down")]
    [InlineData("bolt")]
    [InlineData("prompt")]
    [InlineData("rocket")]
    [InlineData("browse")]
    [InlineData("tasks")]
    [InlineData("plan")]
    [InlineData("studio")]
    [InlineData("rapid")]
    [InlineData("build")]
    [InlineData("test")]
    [InlineData("experiment")]
    [InlineData("bookmark")]
    [InlineData("cart")]
    [InlineData("experiences")]
    [InlineData("sparkles")]
    public void Go_and_add_menu_icon_keys_have_specific_geometry(string key)
    {
        var geometry = HavenIconCatalog.Resolve(key);
        var fallback = HavenIconCatalog.Resolve("not-registered");

        Assert.NotEmpty(geometry.Path.Figures);
        Assert.NotEqual(fallback.Path.Figures[0].Start, geometry.Path.Figures[0].Start);
    }

    private sealed class FixedMeasure : IHavenMeasureContext
    {
        public HavenSize MeasureLeaf(HavenElement element, HavenSize available) =>
            new(Math.Min(64, available.Width), Math.Min(64, available.Height));
    }
}
