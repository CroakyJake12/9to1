using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.HavenUI.Tokens;
using Haven.UI;
using Haven.UI.Components;
using Xunit;
using HavenInput = Haven.UI.Components.Input;
using HavenPage = Haven.UI.Components.Page;

namespace Haven.Desktop.Tests;

public sealed class HavenSceneThemeFontTests
{
    [Fact]
    public async Task Retained_chrome_uses_its_scoped_font_and_reflows_without_replacing_authored_fonts_or_input_state()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HavenSceneThemeFontTestApplication));
        await session.Dispatch(() =>
        {
            var originalGlobalFont = HavenUiFont.UserFamily;
            var authoredDocumentFont = HavenDocumentFont.Resolve("Montserrat");
            var left = new SceneFixture("Scoped theme");
            var sibling = new SceneFixture("Professional sibling");
            var scopedResources = new ResourceDictionary();
            Apply(scopedResources, CuiTheme.Professional, CuiAccessibilitySettings.Default);
            var scopedParent = new Border { Resources = scopedResources, Child = left.Host };
            var window = new Window
            {
                Width = 860, Height = 460,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 16,
                    Children = { scopedParent, new Border { Child = sibling.Host } }
                }
            };
            var globalResources = new ResourceDictionary();
            Apply(globalResources, CuiTheme.Professional, CuiAccessibilitySettings.Default);
            window.Resources = globalResources;
            try
            {
                window.Show();
                Settle(window);
                Assert.True(left.Host.FocusElement(left.Input));
                left.Input.SelectAll();
                window.KeyTextInput("Unsaved draft iii WWW");
                left.Input.SetSelection(2, 7);
                Settle(window);
                var editing = (left.Input.Text, left.Input.SelectionAnchor, left.Input.CaretIndex);
                var authoredWidth = left.Width(left.Authored);
                var inheritedWidth = left.Width(left.Inherited);
                var codeWidth = left.Width(left.Code);
                var siblingWidth = sibling.Width(sibling.Narrow);
                Assert.True(left.Width(left.Wide) > left.Width(left.Narrow) + 10);
                var phases = new[]
                {
                    (Name: "retro", Settings: CuiAccessibilitySettings.Default, Mono: true),
                    (Name: "accessibility-font", Settings: new CuiAccessibilitySettings { InterfaceFontFamilyOverride = "DejaVu Sans" }, Mono: false),
                    (Name: "high-contrast", Settings: new CuiAccessibilitySettings { HighContrast = true }, Mono: false),
                    (Name: "retro-restored", Settings: CuiAccessibilitySettings.Default, Mono: true)
                };
                foreach (var phase in phases)
                {
                    var measures = left.Host.DiagMeasurePasses;
                    Apply(scopedResources, CuiTheme.Retro, phase.Settings);
                    Settle(window);
                    Assert.True(left.Host.DiagMeasurePasses > measures);
                    Assert.Same(left.Root, left.Host.Root);
                    Assert.Equal(editing, (left.Input.Text, left.Input.SelectionAnchor, left.Input.CaretIndex));
                    Assert.True(left.Input.State.HasFlag(HavenElementState.Focused));
                    Assert.Equal(originalGlobalFont, HavenUiFont.UserFamily);
                    Assert.Equal(authoredDocumentFont, HavenDocumentFont.Resolve("Montserrat"));
                    Assert.Equal(authoredWidth, left.Width(left.Authored));
                    Assert.Equal(inheritedWidth, left.Width(left.Inherited));
                    Assert.Equal(codeWidth, left.Width(left.Code));
                    Assert.Equal(siblingWidth, sibling.Width(sibling.Narrow));
                    Assert.Equal(new FontFamily(CuiTypography.InterfaceFontFamily),
                        HavenUiFont.Resolve("Montserrat", sibling.Host));
                    if (phase.Mono)
                        Assert.InRange(Math.Abs(left.Width(left.Wide) - left.Width(left.Narrow)), 0, .01);
                    else
                        Assert.True(left.Width(left.Wide) > left.Width(left.Narrow) + 10);

                    var commands = new HavenSceneRenderer().Render(left.Root);
                    Assert.True(commands.OfType<HavenTextCommand>().Single(command => command.Layout.Text == left.Narrow.Content).Layout.UseInterfaceFont);
                    Assert.False(commands.OfType<HavenTextCommand>().Single(command => command.Layout.Text == left.Authored.Content).Layout.UseInterfaceFont);
                    Assert.False(commands.OfType<HavenTextCommand>().Single(command => command.Layout.Text == left.Inherited.Content).Layout.UseInterfaceFont);
                    var caret = Assert.Single(commands.OfType<HavenCaretCommand>());
                    var selection = Assert.Single(commands.OfType<HavenTextSelectionCommand>());
                    var caretRect = HavenSceneControl.ResolveCaretRect(caret, left.Host);
                    Assert.NotEmpty(HavenSceneControl.ResolveSelectionRects(selection, left.Host));
                    Assert.Equal(left.Input.CaretIndex, left.Host.HitTestInputCaret(left.Input,
                        new HavenPoint(caretRect.X - left.Input.Bounds.X + .01,
                            caretRect.Y - left.Input.Bounds.Y + caretRect.Height / 2)));
                    Capture(window, phase.Name);
                }
                // A same-value instance declaration must stop following the
                // theme; clearing it restores the inherited/default chrome role.
                left.Narrow.SetValue(HavenProperties.FontFamily, "Montserrat");
                Settle(window);
                Assert.False(HavenTextLayout.FromElement(left.Narrow.Content, left.Narrow).UseInterfaceFont);
                Assert.True(left.Width(left.Wide) > left.Width(left.Narrow) + 10);
                left.Narrow.ClearValue(HavenProperties.FontFamily, HavenValueSource.Explicit);
                Settle(window);
                Assert.InRange(Math.Abs(left.Width(left.Wide) - left.Width(left.Narrow)), 0, .01);
                Assert.False(new HavenTextLayout("Authored drawing", "Montserrat", 15, 500).UseInterfaceFont);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static void Apply(ResourceDictionary resources, CuiTheme theme, CuiAccessibilitySettings settings) =>
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, theme, null), settings);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static void Capture(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0);
        var directory = Environment.GetEnvironmentVariable("CUI_SPRINT_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        frame.Save(Path.Combine(directory, "haven-scoped-font-" + name + ".png"));
    }

    private sealed class SceneFixture
    {
        internal HavenPage Root { get; } = new() { Layout = HavenLayout.Vertical };
        internal HavenSceneControl Host { get; }
        internal Text Narrow { get; } = Label("iiiiiiii");
        internal Text Wide { get; } = Label("WWWWWWWW");
        internal Text Authored { get; } = Label("Authored Montserrat remains proportional");
        internal Text Inherited { get; } = Label("Inherited authored Montserrat");
        internal Text Code { get; } = Label("const answer = 42;");
        internal HavenInput Input { get; } = new() { Text = "Initial draft" };

        internal SceneFixture(string title)
        {
            Root.SetValue(HavenProperties.Width, HavenLength.Px(410));
            Root.SetValue(HavenProperties.Height, HavenLength.Px(440));
            Root.SetValue(HavenProperties.Background, "Surface");
            Root.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(16)));
            Root.SetValue(HavenProperties.Gap, HavenLength.Px(10));
            Root.Add(Label(title)); Root.Add(Narrow); Root.Add(Wide);
            Input.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            Input.SetValue(HavenProperties.Height, HavenLength.Px(48));
            Input.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(8)));
            Root.Add(Input);
            Authored.SetValue(HavenProperties.FontFamily, "Montserrat");
            Root.Add(Authored);
            var authoredParent = new Container { Layout = HavenLayout.Vertical };
            authoredParent.SetValue(HavenProperties.FontFamily, "Montserrat");
            authoredParent.Add(Inherited); Root.Add(authoredParent);
            Code.SetValue(HavenProperties.FontFamily, CuiTypography.CodeFontFamily);
            Root.Add(Code);
            Host = new HavenSceneControl(new HavenAvaloniaImageResolver(), new HavenAvaloniaNativeControlResolver(), () => true)
            {
                Root = Root
            };
        }

        internal double Width(Text text) => Host.MeasureLeaf(text, new HavenSize(1000, 100)).Width;

        private static Text Label(string value)
        {
            var text = new Text { Content = value };
            text.SetValue(HavenProperties.FontSize, 18d);
            return text;
        }
    }
}

public sealed class HavenSceneThemeFontTestApplication : global::Avalonia.Application
{
    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);

    public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(AppBuilder.Configure<HavenSceneThemeFontTestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
}
