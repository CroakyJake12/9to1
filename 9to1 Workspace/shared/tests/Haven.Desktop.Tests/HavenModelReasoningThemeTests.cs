using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.HavenUI.Tokens;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using Xunit;
using HavenIcon = Haven.UI.Components.Icon;

namespace Haven.Desktop.Tests;

public sealed class HavenModelReasoningThemeTests
{
    [Theory]
    [InlineData(20, "Low")]
    [InlineData(60, "Balanced")]
    [InlineData(80, "High")]
    [InlineData(100, "Max")]
    public async Task Retained_model_chip_renders_custom_pattern_hover_glow_and_paired_disclosure_ink(int effort, string level)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HavenModelReasoningTestApplication));
        await session.Dispatch(() =>
        {
            var resources = new ResourceDictionary();
            CuiThemeResourceApplier.ApplyToResources(resources,
                CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional));
            var custom = CuiCustomThemeContract.CreateDefault("Pattern fixture");
            custom = custom with
            {
                PrimaryAccent = Pattern("#FFF1A0", "#FFFDF1"),
                SecondaryAccent = Pattern("#BBDCCC", "#F3FFF5"),
                TertiaryAccent = Pattern("#CFE0FF", "#F5F8FF"),
                Fonts = custom.Fonts with { Main = new("Inter", 500, 14) }
            };
            CuiCustomThemeResourceApplier.ApplyToResources(resources, custom);
            var scene = new TopRailFinalScene();
            scene.SetModelSummary("Scoped model", effort);
            var modelRequests = 0;
            var appsRequests = 0;
            var actionsRequests = 0;
            scene.ModelRequested += (_, _) => modelRequests++;
            scene.AppsRequested += (_, _) => appsRequests++;
            scene.ActionsRequested += (_, _) => actionsRequests++;
            var host = new HavenSceneControl(new HavenAvaloniaImageResolver(), new HavenAvaloniaNativeControlResolver(), () => true)
            {
                Root = scene.Root, Resources = resources
            };
            var window = new Window { Width = 1200, Height = 140, Content = host };
            try
            {
                window.Show();
                Settle(window);
                var fillKey = $"HavenModelReasoning{level}Brush";
                var inkKey = $"HavenModelReasoning{level}ForegroundBrush";
                var pattern = Assert.IsType<DrawingBrush>(resources[fillKey]);
                Assert.Same(pattern, HavenAvaloniaThemeResolver.Resolve(fillKey, host));
                Assert.Equal(fillKey, scene.ModelButton.GetValue(HavenProperties.Background));
                Assert.Equal(inkKey, scene.ModelButton.GetValue(HavenProperties.Foreground));
                var chevron = Assert.Single(scene.ModelHost.Children.OfType<HavenIcon>());
                Assert.Equal(inkKey, chevron.GetValue(HavenProperties.Foreground));
                Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(resources[inkKey]).Color);
                Assert.Equal($"Scoped model · {effort}%", scene.ModelButton.Content);
                Assert.Equal($"Model Scoped model, reasoning {effort}%", scene.ModelButton.Accessibility.AccessibleName);
                Assert.Equal(new FontFamily(CuiCustomThemeFonts.ResourceFamily("Inter")), HavenUiFont.Resolve("Montserrat", host));
                var restingFrame = Capture(window, $"model-pattern-{level.ToLowerInvariant()}-rest");

                var bounds = scene.ModelButton.Bounds;
                var point = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                window.MouseMove(point);
                Settle(window);
                Assert.True(scene.ModelButton.State.HasFlag(HavenElementState.Hover));
                var commands = new HavenSceneRenderer().Render(scene.Root);
                Assert.Contains(commands, command => command is HavenFillRoundedRectCommand fill
                    && fill.Rect == bounds && fill.Brush is HavenContrastHoverBrush);
                Assert.Contains(commands, command => command is HavenGlowCommand glow && glow.Rect == bounds);
                var hoveredFrame = Capture(window, $"model-pattern-{level.ToLowerInvariant()}-hover");
                Assert.NotEqual(restingFrame, hoveredFrame);
                Assert.Same(pattern, HavenAvaloniaThemeResolver.Resolve(fillKey, host));

                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Settle(window);
                Assert.Equal(1, modelRequests);
                Assert.Same(pattern, HavenAvaloniaThemeResolver.Resolve(fillKey, host));

                var primary = Assert.IsType<DrawingBrush>(resources["CuiAccentPrimaryBrush"]);
                var primaryInk = Assert.IsAssignableFrom<ISolidColorBrush>(resources["CuiAccentPrimaryForegroundBrush"]);
                Assert.Equal(Colors.Black, primaryInk.Color);
                foreach (var (button, container) in new[]
                {
                    (scene.AppsButton, scene.AppsHost),
                    (scene.ActionsButton, scene.ActionsHost)
                })
                {
                    Assert.Equal("CuiAccentPrimaryBrush", button.GetValue(HavenProperties.Background));
                    Assert.Equal("CuiAccentPrimaryForegroundBrush", button.GetValue(HavenProperties.Foreground));
                    var disclosure = Assert.Single(container.Children.OfType<HavenIcon>());
                    Assert.Equal("CuiAccentPrimaryForegroundBrush", disclosure.GetValue(HavenProperties.Foreground));
                    Assert.Same(primary, HavenAvaloniaThemeResolver.Resolve(button.GetValue(HavenProperties.Background), host));
                    Assert.Same(primaryInk, HavenAvaloniaThemeResolver.Resolve(button.GetValue(HavenProperties.Foreground), host));
                    Assert.Same(primaryInk, HavenAvaloniaThemeResolver.Resolve(disclosure.GetValue(HavenProperties.Foreground), host));

                    var target = new Point(button.Bounds.X + button.Bounds.Width / 2, button.Bounds.Y + button.Bounds.Height / 2);
                    window.MouseMove(target);
                    Settle(window);
                    Assert.True(button.State.HasFlag(HavenElementState.Hover));
                    Assert.Same(primary, HavenAvaloniaThemeResolver.Resolve(button.GetValue(HavenProperties.Background), host));
                    Capture(window, $"rail-{button.Content.ToLowerInvariant()}-{level.ToLowerInvariant()}-hover");
                    window.MouseDown(target, MouseButton.Left);
                    window.MouseUp(target, MouseButton.Left);
                    Settle(window);
                }
                Assert.Equal(1, appsRequests);
                Assert.Equal(1, actionsRequests);
                Assert.Equal(1, modelRequests);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static CuiCustomFill Pattern(string foreground, string background) => new(
        CuiCustomFillKind.Pattern, new(foreground), Pattern: new(
            CuiCustomPatternKind.Stripes, new(foreground), new(background), Size: 8, Spacing: 8));

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static string Capture(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var bytes = new MemoryStream();
        frame.Save(bytes);
        var directory = Environment.GetEnvironmentVariable("CUI_SPRINT_SCREENSHOT_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            frame.Save(Path.Combine(directory, name + ".png"));
        }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }
}

public sealed class HavenModelReasoningTestApplication : global::Avalonia.Application
{
    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);

    public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(AppBuilder.Configure<HavenModelReasoningTestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
}
