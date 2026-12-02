using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;
using Haven.UI.Components;
using SkiaSharp;
using HavenButton = Haven.UI.Components.Button;
using HavenNativeHost = global::Haven.UI.Components.NativeHost;
using HavenPage = Haven.UI.Components.Page;

namespace Haven.Desktop.Tests;

public sealed class HavenButtonFocusIndicatorTests
{
    [Fact]
    public async Task Retained_button_focus_is_visible_through_hover_press_and_scoped_high_contrast_without_replacing_authored_border()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HavenButtonFocusTestApplication));
        await session.Dispatch(() =>
        {
            var root = new HavenPage { Layout = HavenLayout.Vertical };
            root.SetValue(HavenProperties.Width, HavenLength.Px(320));
            root.SetValue(HavenProperties.Height, HavenLength.Px(236));
            root.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(20)));
            root.SetValue(HavenProperties.Gap, HavenLength.Px(12));
            root.SetValue(HavenProperties.Background, "SurfaceRaised");
            root.SetValue(HavenProperties.Clip, true);
            var first = CreateButton("Focus target");
            var second = CreateButton("Next action");
            first.SetValue(HavenProperties.BorderColor, "TextPrimary");
            first.SetValue(HavenProperties.BorderWidth, HavenLength.Px(2));
            root.Add(first);
            root.Add(second);
            var nativeHost = new HavenNativeHost();
            nativeHost.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            nativeHost.SetValue(HavenProperties.Height, HavenLength.Px(44));
            root.Add(nativeHost);
            var nativeEditor = new TextBox { Text = "Native editor" };
            var invocations = 0;
            first.Invoked += (_, _) => invocations++;

            var globalResources = new ResourceDictionary();
            Apply(globalResources, highContrast: false);
            globalResources["CuiFocusBrush"] = new SolidColorBrush(Colors.Lime);
            globalResources["CuiFocusIndicatorThickness"] = 7d;
            var scopedResources = new ResourceDictionary();
            Apply(scopedResources, highContrast: false);
            // Deliberately distinguish the owning scope from global resources.
            // Opaque ink also lets real pixels verify the drawn stroke thickness.
            var scopedInk = Color.FromRgb(255, 32, 160);
            scopedResources["CuiFocusBrush"] = new SolidColorBrush(scopedInk);
            var host = new HavenSceneControl(new HavenAvaloniaImageResolver(), new NativeFocusControlResolver(nativeHost, nativeEditor), () => true)
            {
                Root = root
            };
            var outside = new Avalonia.Controls.Button { Content = "Outside native action", Height = 44 };
            Grid.SetRow(outside, 1);
            var window = new Window
            {
                Width = 320, Height = 280, Resources = globalResources,
                Content = new Grid
                {
                    RowDefinitions = new RowDefinitions("236,44"),
                    Children = { new Border { Resources = scopedResources, Child = host }, outside }
                }
            };
            try
            {
                window.Show();
                Settle(window);
                var originalBounds = first.Bounds;
                Assert.Empty(new HavenSceneRenderer().Render(root).OfType<HavenFocusRingCommand>());
                Assert.True(host.Focus());
                Press(window, Key.Tab);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                var normal = AssertRing(root, first, host, scopedResources, 2);
                using (var frame = Capture(window, "haven-button-focus-normal"))
                    Assert.Equal(2, CountTopEdgeInk(frame, window, host, first, scopedInk));

                var origin = host.TranslatePoint(default, window);
                Assert.NotNull(origin);
                window.MouseMove(origin.GetValueOrDefault() + new Vector(
                    first.Bounds.X + first.Bounds.Width / 2,
                    first.Bounds.Y + first.Bounds.Height / 2));
                Settle(window);
                Assert.True(first.State.HasFlag(HavenElementState.Hover));
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                AssertRing(root, first, host, scopedResources, 2);
                using (var frame = Capture(window, "haven-button-focus-hover"))
                    Assert.True(CountInk(frame, scopedInk) > 100, "Hover must retain a visibly drawn focus ring.");

                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
                Settle(window);
                Assert.True(first.State.HasFlag(HavenElementState.Pressed));
                AssertRing(root, first, host, scopedResources, 2);
                using (var frame = Capture(window, "haven-button-focus-pressed"))
                    Assert.True(CountInk(frame, scopedInk) > 100, "Keyboard press must retain a visibly drawn focus ring.");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
                window.MouseMove(new Point(4, 4));
                Settle(window);
                Assert.Equal(1, invocations);

                // Refresh the owning scope while the same button stays focused.
                // The window's deliberately different global brush/width remain.
                Apply(scopedResources, highContrast: true);
                Settle(window);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                var highContrast = AssertRing(root, first, host, scopedResources, 3);
                Assert.NotSame(normal.Brush, highContrast.Brush);
                var highContrastInk = Assert.IsAssignableFrom<ISolidColorBrush>(highContrast.Brush).Color;
                Assert.NotEqual(scopedInk, highContrastInk);
                Assert.Equal(7d, Assert.IsType<double>(globalResources["CuiFocusIndicatorThickness"]));
                using (var frame = Capture(window, "haven-button-focus-high-contrast"))
                    Assert.Equal(3, CountTopEdgeInk(frame, window, host, first, highContrastInk));

                // Retain semantic focus for restoration, but do not display an
                // active indicator while a different native control owns focus.
                Assert.True(outside.Focus());
                Settle(window);
                Assert.False(host.IsKeyboardFocusWithin);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                Assert.Single(new HavenSceneRenderer().Render(root).OfType<HavenFocusRingCommand>());
                using (var frame = Capture(window, "haven-button-focus-outside"))
                    Assert.Equal(0, CountTopEdgeInk(frame, window, host, first, highContrastInk));
                Assert.True(host.Focus());
                Settle(window);
                Assert.True(host.IsKeyboardFocusWithin);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                using (var frame = Capture(window, "haven-button-focus-restored"))
                    Assert.Equal(3, CountTopEdgeInk(frame, window, host, first, highContrastInk));

                // A native editor mounted inside this scene still makes
                // IsKeyboardFocusWithin true. The retained router deliberately
                // leaves native-origin keys to the editor, so its old semantic
                // target must not masquerade as the current keyboard owner.
                Assert.True(host.TryGetNativeControl(nativeHost, out var admitted));
                Assert.Same(nativeEditor, admitted);
                Assert.True(nativeEditor.Focus());
                nativeEditor.SelectAll();
                window.KeyTextInput("Updated native text");
                Settle(window);
                Assert.Equal("Updated native text", nativeEditor.Text);
                Assert.True(host.IsKeyboardFocusWithin);
                Assert.False(host.IsFocused);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                Assert.Single(new HavenSceneRenderer().Render(root).OfType<HavenFocusRingCommand>());
                using (var frame = Capture(window, "haven-button-focus-native-child"))
                    Assert.Equal(0, CountTopEdgeInk(frame, window, host, first, highContrastInk));
                Assert.True(host.Focus());
                Settle(window);
                Assert.True(host.IsFocused);
                Assert.True(first.State.HasFlag(HavenElementState.Focused));
                using (var frame = Capture(window, "haven-button-focus-native-child-restored"))
                    Assert.Equal(3, CountTopEdgeInk(frame, window, host, first, highContrastInk));

                Press(window, Key.Tab);
                Assert.False(first.State.HasFlag(HavenElementState.Focused));
                Assert.True(second.State.HasFlag(HavenElementState.Focused));
                AssertRing(root, second, host, scopedResources, 3);
                using (var frame = Capture(window, "haven-button-focus-moved"))
                {
                    Assert.Equal(0, CountTopEdgeInk(frame, window, host, first, highContrastInk));
                    Assert.Equal(3, CountTopEdgeInk(frame, window, host, second, highContrastInk));
                }
                root.SetValue(HavenProperties.Enabled, false);
                Settle(window);
                Assert.True(second.State.HasFlag(HavenElementState.Focused));
                Assert.Empty(new HavenSceneRenderer().Render(root).OfType<HavenFocusRingCommand>());
                using (var frame = Capture(window, "haven-button-focus-parent-disabled"))
                    Assert.Equal(0, CountTopEdgeInk(frame, window, host, second, highContrastInk));
                root.SetValue(HavenProperties.Enabled, true);
                Settle(window);
                AssertRing(root, second, host, scopedResources, 3);
                Assert.Equal(originalBounds, first.Bounds);
                Assert.Equal("TextPrimary", first.GetValue(HavenProperties.BorderColor));
                Assert.Equal(HavenLength.Px(2), first.GetValue(HavenProperties.BorderWidth));
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Retained_focus_ink_contrasts_with_primary_gradient_solid_and_pattern_fills_without_replacing_them()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HavenButtonFocusTestApplication));
        await session.Dispatch(() =>
        {
            var resources = new ResourceDictionary();
            Apply(resources, highContrast: false);
            var root = new HavenPage { Layout = HavenLayout.Vertical };
            root.SetValue(HavenProperties.Width, HavenLength.Px(320));
            root.SetValue(HavenProperties.Height, HavenLength.Px(112));
            root.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(20)));
            root.SetValue(HavenProperties.Background, "SurfaceRaised");
            var button = CreateButton("Filled focus target");
            button.Variant = ButtonVariant.Primary;
            button.SetValue(HavenProperties.Background, "Accent");
            root.Add(button);
            var host = new HavenSceneControl(new HavenAvaloniaImageResolver(), new HavenAvaloniaNativeControlResolver(), () => true)
            {
                Root = root, Resources = resources
            };
            var outside = new Avalonia.Controls.Button { Content = "Outside native action", Height = 44 };
            Grid.SetRow(outside, 1);
            var window = new Window
            {
                Width = 320, Height = 156,
                Content = new Grid { RowDefinitions = new RowDefinitions("112,44"), Children = { host, outside } }
            };
            try
            {
                window.Show();
                Settle(window);
                foreach (var phase in new[] { "gradient", "solid", "pattern", "mixed-gradient" })
                {
                    Apply(resources, highContrast: false);
                    if (phase != "gradient")
                    {
                        var fill = phase switch
                        {
                            "solid" => new CuiCustomFill(CuiCustomFillKind.SolidColour, new("#6893F1")),
                            "pattern" => new CuiCustomFill(CuiCustomFillKind.Pattern, new("#5585EF"), Pattern: new(
                                CuiCustomPatternKind.Stripes, new("#5585EF"), new("#7EA2F3"), Size: 8, Spacing: 8)),
                            _ => new CuiCustomFill(CuiCustomFillKind.Gradient, new("#000000"), Gradient: new(
                                CuiCustomGradientKind.Linear, [new(0, new("#000000")), new(1, new("#FFFFFF"))]))
                        };
                        var custom = CuiCustomThemeContract.CreateDefault("Focus contrast fixture") with { PrimaryAccent = fill };
                        CuiCustomThemeResourceApplier.ApplyToResources(resources, custom);
                    }
                    var originalFill = HavenAvaloniaThemeResolver.Resolve("Accent", host);
                    if (phase is "gradient" or "mixed-gradient") Assert.IsAssignableFrom<IGradientBrush>(originalFill);
                    else if (phase == "solid") Assert.IsAssignableFrom<ISolidColorBrush>(originalFill);
                    else Assert.IsType<DrawingBrush>(originalFill);
                    if (phase == "mixed-gradient")
                    {
                        button.SetValue(HavenProperties.BorderWidth, HavenLength.Px(2));
                        button.SetValue(HavenProperties.BorderColor, "TextPrimary");
                    }

                    Assert.True(outside.Focus());
                    Settle(window);
                    var originalBounds = button.Bounds;
                    using var before = Capture(window, $"haven-button-focus-{phase}-before");
                    Assert.True(host.FocusElement(button));
                    Settle(window);
                    Assert.True(button.State.HasFlag(HavenElementState.Focused));
                    using var after = Capture(window, $"haven-button-focus-{phase}-contrast");
                    AssertRenderedContrast(window, host, button, before, after, allowSupportingStroke: phase == "mixed-gradient");
                    Assert.Equal(originalBounds, button.Bounds);
                    Assert.Same(originalFill, HavenAvaloniaThemeResolver.Resolve("Accent", host));
                    Assert.Equal("Accent", button.GetValue(HavenProperties.Background));
                    if (phase is "gradient" or "solid")
                    {
                        var origin = host.TranslatePoint(default, window);
                        Assert.NotNull(origin);
                        window.MouseMove(origin.GetValueOrDefault() + new Vector(
                            button.Bounds.X + button.Bounds.Width / 2, button.Bounds.Y + button.Bounds.Height / 2));
                        Settle(window);
                        Assert.True(button.State.HasFlag(HavenElementState.Hover));
                        // Keep the pointer over the same surface while native
                        // keyboard focus leaves/returns, so both frames include
                        // the real hover tint and its scale transform.
                        Assert.True(outside.Focus());
                        Settle(window);
                        Assert.False(host.IsFocused);
                        Assert.True(button.State.HasFlag(HavenElementState.Hover));
                        var hoveredState = (Progress: button.GetValue(HavenProperties.HoverProgress),
                            Scale: button.GetValue(HavenProperties.Scale));
                        Assert.True(hoveredState.Progress > 0);
                        using var hoveredBefore = Capture(window, $"haven-button-focus-{phase}-hover-before");
                        Assert.True(host.Focus());
                        Settle(window);
                        Assert.True(host.IsFocused);
                        Assert.True(button.State.HasFlag(HavenElementState.Focused));
                        Assert.True(button.State.HasFlag(HavenElementState.Hover));
                        Assert.Equal(hoveredState, (button.GetValue(HavenProperties.HoverProgress),
                            button.GetValue(HavenProperties.Scale)));
                        using var hoveredAfter = Capture(window, $"haven-button-focus-{phase}-hover-contrast");
                        AssertRenderedContrast(window, host, button, hoveredBefore, hoveredAfter);
                        Assert.Same(originalFill, HavenAvaloniaThemeResolver.Resolve("Accent", host));
                        window.MouseMove(new Point(4, 4));
                        Settle(window);
                    }
                    if (phase == "mixed-gradient")
                    {
                        var authored = Assert.Single(new HavenSceneRenderer().Render(root).OfType<HavenStrokeRoundedRectCommand>(),
                            command => command.Rect == button.Bounds);
                        Assert.Equal(2d, authored.Pen.Thickness);
                        Assert.Equal("TextPrimary", Assert.IsType<HavenTokenBrush>(authored.Pen.Brush).Token);
                    }
                }
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static HavenButton CreateButton(string text)
    {
        var button = new HavenButton { Content = text, Variant = ButtonVariant.Navigation };
        button.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        button.SetValue(HavenProperties.Height, HavenLength.Px(52));
        button.SetValue(HavenProperties.Background, "Surface");
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        return button;
    }

    private static (Rect Rect, IBrush Brush, double Thickness, double Radius) AssertRing(
        HavenElement root, HavenButton button, HavenSceneControl host, ResourceDictionary resources, double thickness)
    {
        var commands = new HavenSceneRenderer().Render(root);
        var ring = Assert.Single(commands.OfType<HavenFocusRingCommand>());
        Assert.Equal(button.Bounds, ring.Rect);
        var resolved = HavenSceneControl.ResolveFocusRing(ring, host);
        Assert.Same(resources["CuiFocusBrush"], resolved.Brush);
        Assert.Equal(thickness, resolved.Thickness);
        Assert.True(resolved.Rect.Left - thickness / 2 > button.Bounds.X);
        Assert.True(resolved.Rect.Right + thickness / 2 < button.Bounds.Right);
        Assert.True(resolved.Rect.Top - thickness / 2 > button.Bounds.Y);
        Assert.True(resolved.Rect.Bottom + thickness / 2 < button.Bounds.Bottom);
        if (button.GetValue(HavenProperties.BorderWidth) == HavenLength.Px(2))
        {
            var authored = Assert.Single(commands.OfType<HavenStrokeRoundedRectCommand>(),
                command => command.Rect == button.Bounds);
            Assert.Equal(2d, authored.Pen.Thickness);
            Assert.Equal("TextPrimary", Assert.IsType<HavenTokenBrush>(authored.Pen.Brush).Token);
        }
        return resolved;
    }

    private static void Apply(ResourceDictionary resources, bool highContrast) =>
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional),
            new CuiAccessibilitySettings { HighContrast = highContrast });

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    internal static SKBitmap Capture(Window window, string? name = null)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var bytes = new MemoryStream();
        frame.Save(bytes);
        var directory = Environment.GetEnvironmentVariable("CUI_SPRINT_SCREENSHOT_DIR");
        if (!string.IsNullOrWhiteSpace(directory) && name is not null)
        {
            Directory.CreateDirectory(directory);
            frame.Save(Path.Combine(directory, name + ".png"));
        }
        var bitmap = SKBitmap.Decode(bytes.ToArray());
        Assert.NotNull(bitmap);
        return bitmap;
    }

    internal static void AssertRenderedContrast(Window window, HavenSceneControl host, HavenButton button,
        SKBitmap before, SKBitmap after, bool allowSupportingStroke = false)
    {
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        Assert.Equal((int)window.ClientSize.Width, after.Width);
        Assert.Equal((int)window.ClientSize.Height, after.Height);
        var origin = host.TranslatePoint(default, window);
        Assert.NotNull(origin);
        var command = Assert.Single(new HavenSceneRenderer().Render(host.Root!).OfType<HavenFocusRingCommand>(),
            candidate => candidate.Rect == button.Bounds);
        var ring = HavenSceneControl.ResolveFocusRingWithSupport(command, host);
        if (allowSupportingStroke)
        {
            Assert.NotNull(ring.SupportBrush);
            Assert.True(ring.SupportThickness > ring.Thickness);
        }
        else Assert.Null(ring.SupportBrush);
        var paintThickness = ring.SupportBrush is null ? ring.Thickness : ring.SupportThickness;
        Assert.True(ring.Rect.Left - paintThickness / 2 > button.Bounds.X + command.BorderWidth / 2);
        Assert.True(ring.Rect.Right + paintThickness / 2 < button.Bounds.Right - command.BorderWidth / 2);
        Assert.True(ring.Rect.Top - paintThickness / 2 > button.Bounds.Y + command.BorderWidth / 2);
        Assert.True(ring.Rect.Bottom + paintThickness / 2 < button.Bounds.Bottom - command.BorderWidth / 2);
        // Sample the solid centre of the top stroke, away from rounded corners.
        // Read the underlying pixels from the same unfocused frame coordinates;
        // gradients and vector patterns remain the real production surface.
        var scale = button.GetValue(HavenProperties.Scale);
        var centerX = button.Bounds.X + button.Bounds.Width / 2;
        var centerY = button.Bounds.Y + button.Bounds.Height / 2;
        int PixelX(double x) => (int)Math.Floor(origin.GetValueOrDefault().X + centerX + (x - centerX) * scale);
        int PixelY(double y) => (int)Math.Floor(origin.GetValueOrDefault().Y + centerY + (y - centerY) * scale);
        var y = PixelY(ring.Rect.Top);
        foreach (var fraction in new[] { .2d, .35d, .5d, .65d, .8d })
        {
            var x = PixelX(ring.Rect.Left + ring.Rect.Width * fraction);
            var surface = before.GetPixel(x, y);
            var focus = after.GetPixel(x, y);
            var ratio = CuiContrast.Ratio(Color.FromRgb(surface.Red, surface.Green, surface.Blue),
                Color.FromRgb(focus.Red, focus.Green, focus.Blue));
            if (allowSupportingStroke)
            {
                // A black-to-white gradient contains every intermediate tone:
                // one solid ink cannot contrast everywhere. At each horizontal
                // sample either the primary ring or its narrow support must be
                // clearly visible against the actual underlying pixels.
                var supportY = PixelY(ring.Rect.Top - ring.SupportThickness / 2);
                var supportSurface = before.GetPixel(x, supportY);
                var supportFocus = after.GetPixel(x, supportY);
                ratio = Math.Max(ratio, CuiContrast.Ratio(
                    Color.FromRgb(supportSurface.Red, supportSurface.Green, supportSurface.Blue),
                    Color.FromRgb(supportFocus.Red, supportFocus.Green, supportFocus.Blue)));
            }
            Assert.True(ratio >= 3d,
                $"Focus on '{button.Content}' at ({x},{y}) has contrast {ratio:F3}:1; " +
                $"surface={surface}, focus={focus}. Expected at least 3:1.");
        }
    }

    private static int CountTopEdgeInk(SKBitmap frame, Window window, HavenSceneControl host, HavenButton button, Color ink)
    {
        var origin = host.TranslatePoint(default, window);
        Assert.NotNull(origin);
        // The isolated headless fixture renders at one physical pixel per DIP.
        // Probe the flat top edge away from corners and the text baseline.
        Assert.Equal((int)window.ClientSize.Width, frame.Width);
        Assert.Equal((int)window.ClientSize.Height, frame.Height);
        var x = (int)Math.Round(origin.GetValueOrDefault().X + button.Bounds.X + button.Bounds.Width / 2);
        var top = (int)Math.Round(origin.GetValueOrDefault().Y + button.Bounds.Y);
        return Enumerable.Range(top, 12).Count(y => IsInk(frame.GetPixel(x, y), ink));
    }

    private static int CountInk(SKBitmap frame, Color ink) => frame.Pixels.Count(pixel => IsInk(pixel, ink));

    private static bool IsInk(SKColor pixel, Color ink) => pixel.Alpha >= 250
        && Math.Abs(pixel.Red - ink.R) <= 3 && Math.Abs(pixel.Green - ink.G) <= 3 && Math.Abs(pixel.Blue - ink.B) <= 3;

    private sealed class NativeFocusControlResolver(HavenNativeHost element, TextBox editor) : IHavenAvaloniaNativeControlResolver
    {
        public bool TryCreate(HavenElement candidate, out Control? control)
        {
            control = ReferenceEquals(candidate, element) ? editor : null;
            return control is not null;
        }
    }
}

public sealed class HavenButtonFocusTestApplication : global::Avalonia.Application
{
    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);

    public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(AppBuilder.Configure<HavenButtonFocusTestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
}
