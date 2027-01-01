using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiSceneThemePreferenceTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);
    private const string Markup = """
        <Container Type="Vertical Stack">
          <Input ID="draft" Type="Text" Value="Keep this actual draft" />
          <Theme Name="Professional"><Button ID="fixed" Content="Fixed scope" /></Theme>
          <Container Type="Menu"><Button Type="Menu Item" ID="file" Content="File">
            <Button Type="Menu Item" Content="Open" />
          </Button></Container>
        </Container>
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_accessibility_reaches_retained_scene_and_authored_controls_while_explicit_preference_and_retirement_win(bool guarded)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
            var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
            var previousAccessibility = CuiThemeResourceApplier.PublishedAccessibility;
            var initial = new CuiAccessibilitySettings
            {
                DisplayScale = 1.75, ReduceMotion = true, HighContrast = false,
                Brightness = 68, ColourContrast = 72,
                InterfaceFontFamilyOverride = "Noto Sans", CodeFontFamilyOverride = "Fira Code"
            };
            var changed = initial with
            {
                DisplayScale = 2, ReduceMotion = false, HighContrast = true,
                Brightness = 39, ColourContrast = 31,
                InterfaceFontFamilyOverride = "Arial", CodeFontFamilyOverride = "Consolas"
            };
            var explicitSettings = new CuiAccessibilitySettings
            {
                DisplayScale = 1.25, ReduceMotion = false, HighContrast = false,
                Brightness = 46, ColourContrast = 55,
                InterfaceFontFamilyOverride = "Verdana", CodeFontFamilyOverride = "Courier New"
            };
            var explicitSource = new Source("Professional", "explicit-accessibility-profile");
            explicitSource.Current = explicitSource.Current with { Accessibility = explicitSettings };
            using var explicitPreference = new CuiThemePreferenceContext(explicitSource);
            using var host = new CuiSceneHost(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
            using var explicitHost = new CuiSceneHost(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
            Window? window = null;
            CuiNativeScene ActualScene(CuiThemePreferenceContext? preference)
            {
                var bindings = new CuiViewModel();
                return new("app.spaces", "Accessibility inheritance", "Spaces", new CuiRichParser().Parse("""
                    <Container Type="Vertical Stack">
                      <Text ID="scaled" FontSize="18" Text="Scaled interface" />
                      <Input ID="draft" Type="Text" Width="200" MinHeight="36" Value="Original draft" />
                      <Theme Name="Professional"><Button ID="fixed" FontSize="16" Content="Authored theme" /></Theme>
                    </Container>
                    """), bindings, bindings, new Ready())
                    { ThemePreference = preference, IsPublicationCurrent = guarded ? () => true : null };
            }
            void AssertAccessibility(Control control, CuiAccessibilitySettings expected)
            {
                Assert.Equal(expected.DisplayScale, Resource<double>(control, "CuiDisplayScale"));
                Assert.Equal(expected.HighContrast, Resource<bool>(control, "CuiHighContrast"));
                Assert.Equal(expected.ReduceMotion, Resource<bool>(control, "CuiReduceMotion"));
                Assert.Equal(CuiTypography.ResolveInterfaceFontFamily(expected.InterfaceFontFamilyOverride),
                    Resource<string>(control, "CuiFontFamilyInterface"));
                Assert.Equal(CuiTypography.ResolveCodeFontFamily(expected.CodeFontFamilyOverride),
                    Resource<string>(control, "CuiFontFamilyCode"));
                var theme = Resource<CuiTheme>(control, "CuiTheme");
                Assert.Equal(expected.EffectiveMotionScale(CuiThemeCatalog.Resolve(theme).MotionDurationScale),
                    Resource<double>(control, "CuiMotionDurationScale"));
            }
            try
            {
                CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Glow, accessibility: initial, appearanceOverride: CuiAppearance.Dark);
                Assert.Same(initial, CuiThemeResourceApplier.PublishedAccessibility);
                await host.ShowAsync(ActualScene(null)).WaitAsync(Bound);
                await explicitHost.ShowAsync(ActualScene(explicitPreference)).WaitAsync(Bound);
                window = new Window
                {
                    Width = 1000, Height = 850,
                    Content = new StackPanel { Children = { host, explicitHost } }
                };
                window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                var input = host.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "draft");
                var label = host.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "scaled");
                var fixedScope = host.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "fixed");
                var explicitInput = explicitHost.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "draft");
                var explicitLabel = explicitHost.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "scaled");
                foreach (var control in new Control[] { host, input, label, fixedScope }) AssertAccessibility(control, initial);
                foreach (var control in new Control[] { explicitHost, explicitInput, explicitLabel }) AssertAccessibility(control, explicitSettings);
                Assert.Equal(350d, input.Width); Assert.Equal(63d, input.MinHeight);
                Assert.Equal(31.5d, label.FontSize); Assert.Equal(28d, fixedScope.FontSize);
                Assert.Equal(250d, explicitInput.Width); Assert.Equal(22.5d, explicitLabel.FontSize);
                Assert.Equal("Professional", Resource<string>(fixedScope, "CuiEffectiveThemeName"));
                var adjusted = CuiAccessibilityPalette.Resolve(
                    CuiSurfacePaletteCatalog.For("Spaces", CuiAppearance.Dark, CuiTheme.Glow, null, "app.spaces"), initial);
                Assert.Equal(adjusted.Panel, Resource<ISolidColorBrush>(host, "CuiPanelBrush").Color);
                Assert.Equal(Resource<ISolidColorBrush>(host, "CuiPanelBrush").Color,
                    Resource<ISolidColorBrush>(input, "CuiPanelBrush").Color);

                input.Text = "A preserved unsaved edit";
                Assert.True(input.Focus()); input.SelectionStart = 2; input.SelectionEnd = 11;
                var originalRoot = host.Content;
                var originalExplicitRoot = explicitHost.Content;
                // A settings-only publication must invalidate both scene and control scopes.
                CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Glow, accessibility: changed, appearanceOverride: CuiAppearance.Dark);
                window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                Assert.Same(changed, CuiThemeResourceApplier.PublishedAccessibility);
                Assert.Same(originalRoot, host.Content); Assert.Same(originalExplicitRoot, explicitHost.Content);
                foreach (var control in new Control[] { host, input, label, fixedScope }) AssertAccessibility(control, changed);
                foreach (var control in new Control[] { explicitHost, explicitInput, explicitLabel }) AssertAccessibility(control, explicitSettings);
                Assert.Equal(400d, input.Width); Assert.Equal(72d, input.MinHeight);
                Assert.Equal(36d, label.FontSize); Assert.Equal(32d, fixedScope.FontSize);
                Assert.Equal(250d, explicitInput.Width); Assert.Equal(22.5d, explicitLabel.FontSize);
                Assert.Equal(Colors.Black, Resource<ISolidColorBrush>(host, "CuiPanelBrush").Color);
                Assert.Equal(Colors.White, Resource<ISolidColorBrush>(input, "CuiTextBrush").Color);
                Assert.Equal("A preserved unsaved edit", input.Text);
                Assert.Equal("preserved", input.SelectedText);
                Assert.True(input.IsKeyboardFocusWithin);

                Assert.Throws<ArgumentOutOfRangeException>(() => CuiThemeResourceApplier.Apply(
                    CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow),
                    changed with { DisplayScale = double.NaN }));
                Assert.Same(changed, CuiThemeResourceApplier.PublishedAccessibility);

                var retiredInherited = Assert.Single(host.Resources.MergedDictionaries);
                var retiredExplicit = Assert.Single(explicitHost.Resources.MergedDictionaries);
                if (guarded)
                {
                    await host.CloseOriginalAsync().WaitAsync(Bound);
                    await explicitHost.CloseOriginalAsync().WaitAsync(Bound);
                }
                else { host.Dispose(); explicitHost.Dispose(); }
                CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Glow,
                    accessibility: changed with { DisplayScale = 3 }, appearanceOverride: CuiAppearance.Dark);
                explicitSource.Current = explicitSource.Current with
                    { Accessibility = explicitSettings with { DisplayScale = 2.5 } };
                explicitSource.Change("Bubble", CuiAppearance.Bright);
                Assert.Equal(2.5, explicitPreference.Current.Accessibility.DisplayScale); // Borrowed owner remains live.
                Assert.Equal(2d, Resource<double>(retiredInherited, "CuiDisplayScale"));
                Assert.Equal(1.25, Resource<double>(retiredExplicit, "CuiDisplayScale"));
                return true;
            }
            finally
            {
                try
                {
                    window?.Close();
                    if (guarded)
                    {
                        await host.CloseOriginalAsync().WaitAsync(Bound);
                        await explicitHost.CloseOriginalAsync().WaitAsync(Bound);
                    }
                }
                finally
                {
                    CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, accessibility: previousAccessibility,
                        appearanceOverride: previousAppearance);
                }
            }
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scene_and_popup_follow_home_preference_preserving_draft_focus_and_explicit_scope(bool guarded)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Glow", "profile-a");
            using var context = new CuiThemePreferenceContext(source);
            using var otherContext = new CuiThemePreferenceContext(new Source("Bubble", "profile-b"));
            using var host = new CuiSceneHost();
            using var otherHost = new CuiSceneHost();
            Window? window = null;
            Window? otherWindow = null;
            try
            {
                await host.ShowAsync(Scene(context, guarded)).WaitAsync(Bound);
                await otherHost.ShowAsync(Scene(otherContext, guarded)).WaitAsync(Bound);
                window = new Window { Content = host, Width = 600, Height = 320 };
                otherWindow = new Window { Content = otherHost, Width = 600, Height = 320 };
                otherWindow.Show(); window.Show(); window.UpdateLayout(); otherWindow.UpdateLayout();
                var input = host.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "draft");
                var fixedScope = host.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "fixed");
                Assert.Equal("Glow", Resource<string>(host, "CuiEffectiveThemeName"));
                Assert.Equal("Glow", Resource<string>(input, "CuiEffectiveThemeName"));
                Assert.Equal("Professional", Resource<string>(fixedScope, "CuiEffectiveThemeName"));
                Assert.Equal("Bubble", Resource<string>(otherHost, "CuiEffectiveThemeName"));
                input.Text = "A preserved unsaved edit";
                Assert.True(input.Focus()); input.SelectionStart = 2; input.SelectionEnd = 11;
                var currentRoot = host.Content;
                source.Change("Professional", CuiAppearance.Bright);
                window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                Assert.Same(currentRoot, host.Content);
                Assert.Equal("Professional", Resource<string>(host, "CuiEffectiveThemeName"));
                Assert.Equal("Professional", Resource<string>(input, "CuiEffectiveThemeName"));
                Assert.Equal("Bright", Resource<string>(host, "CuiAppearance"));
                Assert.Equal("Bubble", Resource<string>(otherHost, "CuiEffectiveThemeName"));
                Assert.Equal("A preserved unsaved edit", input.Text);
                Assert.Equal("preserved", input.SelectedText);
                Assert.True(input.IsKeyboardFocusWithin);
                var palette = CuiSurfacePaletteCatalog.For("Spaces", CuiAppearance.Bright, CuiTheme.Professional);
                Assert.Equal(palette.TideBase, Assert.IsAssignableFrom<ISolidColorBrush>(host.Background).Color);
                var menu = host.GetVisualDescendants().OfType<CuiMenuItem>().Single(item => item.Name == "file");
                menu.IsSubMenuOpen = true; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                var item = Assert.IsType<CuiMenuItem>(Assert.Single(menu.Items));
                Assert.Equal("Professional", Resource<string>(item, "CuiEffectiveThemeName"));
                Assert.Equal(palette.Text, Assert.IsAssignableFrom<ISolidColorBrush>(item.Foreground).Color);
                Assert.True(item.Bounds.Width > 0 && item.Bounds.Height > 0);
                menu.IsSubMenuOpen = false;
                return true;
            }
            finally
            {
                window?.Close(); otherWindow?.Close();
                if (guarded)
                {
                    await host.CloseOriginalAsync().WaitAsync(Bound);
                    await otherHost.CloseOriginalAsync().WaitAsync(Bound);
                }
            }
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_custom_theme_is_explicit_CUI_fallback_and_retirement_releases_only_scene_subscription(bool guarded)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Missing custom theme", "offline-profile");
            using var context = new CuiThemePreferenceContext(source);
            var host = new CuiSceneHost();
            try
            {
                await host.ShowAsync(Scene(context, guarded)).WaitAsync(Bound);
                var resources = Assert.Single(host.Resources.MergedDictionaries);
                Assert.Equal("Professional", Resource<string>(resources, "CuiEffectiveThemeName"));
                Assert.Contains("Missing custom theme", Resource<string>(resources, "CuiThemeDiagnostic"));
                if (guarded) await host.CloseOriginalAsync().WaitAsync(Bound);
                else host.Dispose();
                source.Change("Glow", CuiAppearance.Dark);
                Assert.Equal("Glow", context.Current.Theme.Name); // Borrowed canonical owner remains alive.
                Assert.Equal("Professional", Resource<string>(resources, "CuiEffectiveThemeName"));
                return true;
            }
            finally
            {
                if (guarded) await host.CloseOriginalAsync().WaitAsync(Bound);
                else host.Dispose();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Scene_custom_theme_and_accessibility_use_same_canonical_resolution_as_controls()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var custom = CuiCustomThemeContract.CreateDefault("Owner theme");
            var source = new Source(custom.Name, "custom-profile");
            source.Current = source.Current with
            {
                CustomThemesJson = CuiCustomThemeContract.SerializeLibrary([custom]),
                Accessibility = new CuiAccessibilitySettings { HighContrast = true, ReduceMotion = true }
            };
            using var context = new CuiThemePreferenceContext(source);
            using var host = new CuiSceneHost();
            await host.ShowAsync(Scene(context, false)).WaitAsync(Bound);
            Assert.Equal(custom.Name, Resource<string>(host, "CuiEffectiveThemeName"));
            Assert.Equal(0d, Resource<double>(host, "CuiMotionDurationScale"));
            var current = Assert.Single(host.Resources.MergedDictionaries);
            source.Change("Glow", CuiAppearance.Bright);
            Assert.Same(current, Assert.Single(host.Resources.MergedDictionaries));
            Assert.Equal("Glow", Resource<string>(host, "CuiEffectiveThemeName"));
            Assert.Equal(0d, Resource<double>(host, "CuiMotionDurationScale"));
            return true;
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Failed_replacement_keeps_retained_scene_theme_live(bool guarded, bool failReadiness)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Glow", "retained-profile");
            using var context = new CuiThemePreferenceContext(source);
            using var host = new CuiSceneHost();
            Exception? replacementFailure = null;
            try
            {
                await host.ShowAsync(Scene(context, guarded)).WaitAsync(Bound);
                var originalRoot = host.Content;
                var resources = Assert.Single(host.Resources.MergedDictionaries);
                var invalid = Scene(context, guarded) with
                {
                    Document = new CuiRichParser().Parse("<Object Type=\"UnregisteredOwner\" />"),
                    Readiness = failReadiness ? new Unavailable() : new Ready()
                };
                replacementFailure = await Assert.ThrowsAnyAsync<Exception>(() => host.ShowAsync(invalid).WaitAsync(Bound));
                Assert.Same(originalRoot, host.Content);
                source.Change("Professional", CuiAppearance.Bright);
                Assert.Same(resources, Assert.Single(host.Resources.MergedDictionaries));
                Assert.Equal("Professional", Resource<string>(host, "CuiEffectiveThemeName"));
                var input = Assert.IsType<CuiContainerControl>(originalRoot).AuthoredChildren.OfType<TextBox>().Single();
                Assert.Equal("Professional", Resource<string>(input, "CuiEffectiveThemeName"));
                Assert.Equal("Keep this actual draft", input.Text);
                return true;
            }
            finally
            {
                if (guarded)
                {
                    if (replacementFailure is null) await host.CloseOriginalAsync().WaitAsync(Bound);
                    else
                    {
                        var closeFailure = await Assert.ThrowsAnyAsync<Exception>(() => host.CloseOriginalAsync().WaitAsync(Bound));
                        Assert.Same(replacementFailure, closeFailure);
                    }
                }
            }
        }, CancellationToken.None);
    }

    private sealed class Unavailable : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<CuiSceneAvailability>(new InvalidOperationException("Replacement readiness failed"));
    }

    [Theory]
    [InlineData("RequestedThemeVariant")]
    [InlineData("Background")]
    [InlineData("Foreground")]
    [InlineData("Content")]
    public async Task Home_change_during_guarded_initial_publication_reconciles_chrome_and_controls(string property)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Glow", "publication-profile");
            using var context = new CuiThemePreferenceContext(source);
            using var host = new CuiSceneHost();
            var changed = false;
            host.PropertyChanged += (_, args) =>
            {
                if (changed || args.Property.Name != property) return;
                changed = true;
                source.Change("Professional", CuiAppearance.Bright);
            };
            try
            {
                await host.ShowAsync(Scene(context, true)).WaitAsync(Bound);
                Assert.True(changed);
                Assert.Equal("Professional", context.Current.Theme.Name);
                Assert.Equal("Professional", Resource<string>(host, "CuiEffectiveThemeName"));
                var input = Assert.IsType<CuiContainerControl>(host.Content).AuthoredChildren.OfType<TextBox>().Single();
                Assert.Equal("Professional", Resource<string>(input, "CuiEffectiveThemeName"));
                var palette = CuiSurfacePaletteCatalog.For("Spaces", CuiAppearance.Bright, CuiTheme.Professional, null);
                Assert.Equal(palette.TideBase, Assert.IsAssignableFrom<ISolidColorBrush>(host.Background).Color);
                Assert.Equal(palette.Text, Assert.IsAssignableFrom<ISolidColorBrush>(host.Foreground).Color);
                Assert.Equal(Avalonia.Styling.ThemeVariant.Light, host.GetValue(ThemeVariantScope.RequestedThemeVariantProperty));
                Assert.Equal("Keep this actual draft", input.Text);
                Assert.Equal(0, context.ObserverFailureCount);
                return true;
            }
            finally { await host.CloseOriginalAsync().WaitAsync(Bound); }
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData("picture", "Imagine")]
    [InlineData("wave", "Imagine")]
    [InlineData("motion", "Imagine")]
    [InlineData("app.write", "Home")]
    public async Task Owning_app_defaults_and_Home_overrides_reach_chrome_and_controls(string appId, string surface)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Professional", "app-accent-profile");
            using var context = new CuiThemePreferenceContext(source);
            using var host = new CuiSceneHost();
            await host.ShowAsync(Scene(context, false) with { AppId = appId, Surface = surface }).WaitAsync(Bound);
            var root = Assert.IsType<CuiContainerControl>(host.Content);
            var input = root.AuthoredChildren.OfType<TextBox>().Single();
            var owner = Assert.IsType<CuiAppAccentCatalog.AppAccent>(CuiAppAccentCatalog.Find(appId));
            AssertAccent(owner.Surface, null);

            ChangeAccent(new(CuiAccentOverrideMode.AllApps, "#123456"));
            AssertAccent(surface, "#123456");
            ChangeAccent(new(CuiAccentOverrideMode.IndividualApps, individualApps:
                new Dictionary<string, string> { [owner.AppId] = "#654321", ["app.other"] = "#FF0000" }));
            AssertAccent(surface, "#654321");
            ChangeAccent(new(CuiAccentOverrideMode.IndividualApps, individualApps:
                new Dictionary<string, string> { ["app.other"] = "#FF0000" }));
            AssertAccent(owner.Surface, null);

            // Default app anchors are not a user override of an authored custom fill.
            var custom = CuiCustomThemeContract.CreateDefault("Authored accent roles");
            var saved = CuiCustomThemeContract.SerializeLibrary([custom]);
            source.Current = source.Current with { CustomThemesJson = saved };
            source.Change(custom.Name, CuiAppearance.Dark);
            AssertCustom(custom.PrimaryAccent);
            ChangeAccent(new(CuiAccentOverrideMode.AllApps, "#123456"));
            AssertCustom(custom.PrimaryAccent with { Colour = custom.PrimaryAccent.Colour with { Hex = "#123456" } });
            ChangeAccent(new(CuiAccentOverrideMode.IndividualApps, individualApps:
                new Dictionary<string, string> { [owner.AppId] = "#654321" }));
            AssertCustom(custom.PrimaryAccent with { Colour = custom.PrimaryAccent.Colour with { Hex = "#654321" } });
            ChangeAccent(CuiAccentPreference.Default);
            AssertCustom(custom.PrimaryAccent);
            Assert.Equal(saved, source.Current.CustomThemesJson);
            Assert.Equal(0, context.ObserverFailureCount);
            return true;

            void ChangeAccent(CuiAccentPreference preference)
            {
                source.Current = source.Current with { Accent = preference };
                source.Change(source.Current.Name, CuiAppearance.Dark);
            }
            void AssertAccent(string expectedSurface, string? explicitAccent)
            {
                var expected = new ResourceDictionary();
                CuiThemeResourceApplier.ApplyToResources(expected,
                    CuiSurfacePaletteCatalog.For(expectedSurface, CuiAppearance.Dark, CuiTheme.Professional, explicitAccent));
                var colour = Resource<Color>(expected, "CuiAccentPrimaryColor");
                Assert.Equal(colour, Resource<Color>(host, "CuiAccentPrimaryColor"));
                Assert.Equal(colour, Resource<Color>(input, "CuiAccentPrimaryColor"));
                Assert.Same(root, host.Content);
                Assert.Equal("Keep this actual draft", input.Text);
            }
            void AssertCustom(CuiCustomFill primary)
            {
                foreach (var control in new Control[] { host, input })
                {
                    Assert.Equal(primary, Resource<CuiCustomFill>(control, "CuiAccentPrimaryFill"));
                    Assert.Equal(custom.SecondaryAccent, Resource<CuiCustomFill>(control, "CuiAccentSecondaryFill"));
                    Assert.Equal(custom.TertiaryAccent, Resource<CuiCustomFill>(control, "CuiAccentTertiaryFill"));
                }
                Assert.Same(root, host.Content);
                Assert.Equal("Keep this actual draft", input.Text);
            }
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retained_scene_follows_selected_app_scope_without_replacing_content_or_home_preferences(bool guarded)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            var source = new Source("Glow", "profile-a");
            using var context = new CuiThemePreferenceContext(source);
            using var host = new CuiSceneHost();
            Window? window = null;
            try
            {
                var scene = Scene(context, guarded) with { PresentationScope = new("Home", "app.home") };
                await host.ShowAsync(scene).WaitAsync(Bound);
                window = new Window { Content = host, Width = 640, Height = 360 };
                window.Show(); window.UpdateLayout();
                var root = host.Content;
                var input = host.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "draft");
                input.Text = "This unsaved draft survives each selected app";
                Assert.True(input.Focus()); input.SelectionStart = 5; input.SelectionEnd = 12;
                var originalPreference = context.Current;
                foreach (var app in new[] { new CuiScenePresentationScope("Spaces", "app.spaces"),
                    new CuiScenePresentationScope("Build", "app.dev"), new CuiScenePresentationScope("Home", "app.home") })
                {
                    Assert.True(host.UpdatePresentationScope(app));
                    window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                    var palette = CuiSurfacePaletteCatalog.For(app.Surface, CuiAppearance.Dark, CuiTheme.Glow, null, app.AppId);
                    Assert.Equal(palette.AccentPalette.Primary.Middle, Resource<Color>(host, "CuiAccentPrimaryColor"));
                    Assert.Equal(palette.AccentPalette.Primary.Middle, Resource<Color>(input, "CuiAccentPrimaryColor"));
                    Assert.Same(originalPreference, context.Current);
                    Assert.Same(root, host.Content);
                    Assert.Equal("This unsaved draft survives each selected app", input.Text);
                    Assert.Equal("unsaved", input.SelectedText);
                    Assert.True(input.IsKeyboardFocusWithin);
                }
                // The current selected app remains the owner when Home changes the theme.
                Assert.True(host.UpdatePresentationScope(new("Build", "app.dev")));
                source.Change("Professional", CuiAppearance.Dark);
                // Professional publishes contrast-adjusted, solid action colours.
                var actions = new ResourceDictionary();
                CuiThemeResourceApplier.ApplyToResources(actions,
                    CuiSurfacePaletteCatalog.For("Build", CuiAppearance.Dark, CuiTheme.Professional, null, "app.dev"));
                var primary = Assert.IsAssignableFrom<ISolidColorBrush>(actions["CuiAccentPrimaryBrush"]).Color;
                Assert.Equal(primary, Resource<Color>(host, "CuiAccentPrimaryColor"));
                Assert.Equal(primary, Resource<Color>(input, "CuiAccentPrimaryColor"));
                Assert.True(CuiContrast.Ratio(primary, Colors.White) >= 4.5);
                Assert.Same(root, host.Content);
                return true;
            }
            finally
            {
                window?.Close();
                if (guarded) await host.CloseOriginalAsync().WaitAsync(Bound);
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Reentrant_selected_app_scope_keeps_the_latest_selection_and_revoked_scene_refuses_updates()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            using var context = new CuiThemePreferenceContext(new Source("Glow", "profile-a"));
            using var host = new CuiSceneHost();
            var admitted = true;
            await host.ShowAsync(Scene(context, true) with { IsPublicationCurrent = () => admitted }).WaitAsync(Bound);
            var root = host.Content;
            var changed = false;
            host.ResourcesChanged += (_, _) =>
            {
                if (changed) return;
                changed = true;
                Assert.True(host.UpdatePresentationScope(new("Build", "app.dev")));
            };
            Assert.True(host.UpdatePresentationScope(new("Home", "app.home")));
            Assert.True(changed);
            var buildAccent = CuiSurfacePaletteCatalog.For("Build", CuiAppearance.Dark, CuiTheme.Glow, null, "app.dev").AccentPalette.Primary.Middle;
            Assert.Equal(buildAccent, Resource<Color>(host, "CuiAccentPrimaryColor"));
            Assert.Same(root, host.Content);
            admitted = false;
            Assert.False(host.UpdatePresentationScope(new("Spaces", "app.spaces")));
            Assert.Equal(buildAccent, Resource<Color>(host, "CuiAccentPrimaryColor"));
            admitted = true;
            Assert.True(host.UpdatePresentationScope(new("Home", "app.home")));
            var revokeDuringPublication = true;
            host.ResourcesChanged += (_, _) =>
            {
                if (!revokeDuringPublication) return;
                revokeDuringPublication = false;
                admitted = false;
            };
            Assert.False(host.UpdatePresentationScope(new("Spaces", "app.spaces")));
            admitted = true;
            // The failed Spaces attempt may have replaced the host's provider already. The
            // previously completed Home scope must be painted again, not skipped as a cache hit.
            Assert.True(host.UpdatePresentationScope(new("Home", "app.home")));
            Assert.Equal(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow, null, "app.home").AccentPalette.Primary.Middle,
                Resource<Color>(host, "CuiAccentPrimaryColor"));
            Assert.Same(root, host.Content);
            await host.CloseOriginalAsync().WaitAsync(Bound);
            return true;
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authored_scene_backdrop_owns_the_surface_in_both_retained_host_modes(bool guarded)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            using var context = new CuiThemePreferenceContext(new Source("Glow", "profile-a"));
            using var host = new CuiSceneHost();
            var document = new CuiRichParser().Parse("""
                <Page OwnsBackdrop="True" Background="{Resource CuiWorkspaceBrush}"><Text text="App content" /></Page>
                """);
            await host.ShowAsync(Scene(context, guarded) with { Document = document }).WaitAsync(Bound);
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(host.Background).Color);
            Assert.IsType<CuiGlowFieldBrush>(Assert.IsType<CuiMaterialPanel>(host.Content).Background);
            if (guarded) await host.CloseOriginalAsync().WaitAsync(Bound);
            return true;
        }, CancellationToken.None);
    }

    private static CuiNativeScene Scene(CuiThemePreferenceContext context, bool guarded)
    {
        var bindings = new CuiViewModel();
        return new("app.spaces", "Theme scene", "Spaces", new CuiRichParser().Parse(Markup), bindings, bindings, new Ready())
        { ThemePreference = context, IsPublicationCurrent = guarded ? () => true : null };
    }

    private static T Resource<T>(IResourceNode node, string key)
    {
        Assert.True(node.TryGetResource(key, null, out var value));
        return Assert.IsAssignableFrom<T>(value);
    }

    private static T Resource<T>(Control control, string key)
    {
        Assert.True(control.TryFindResource(key, out var value));
        return Assert.IsAssignableFrom<T>(value);
    }

    private sealed class Ready : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "ready", "Actual theme scene"));
    }

    private sealed class Source(string theme, string scope) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; set; } =
            new(theme, 1, scope, true, CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed;
        public void Change(string theme, CuiAppearance appearance)
        {
            Current = Current with { Name = theme, Appearance = appearance, Revision = Current.Revision + 1 };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
