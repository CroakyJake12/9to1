using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Styling;
using CakeOS.Cui.Themes;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.Views.Pages.Home;
using Haven.Desktop.Services;
using HavenOS.Home.Core;

namespace Haven.Desktop.Tests;

public sealed class HavenUiAppearanceTests
{
    [Fact]
    public void Legacy_appearance_values_retain_their_four_serialised_ordinals()
    {
        Assert.Equal(
            [HavenUiAppearance.SuperBright, HavenUiAppearance.Bright, HavenUiAppearance.Dark, HavenUiAppearance.SuperDark],
            Enum.GetValues<HavenUiAppearance>());
    }

    [Fact]
    public void Fresh_install_reads_and_persists_professional_dark()
    {
        using var paths = new TemporaryPaths();
        var path = Path.Combine(paths.DataDirectory, "preferences.json");
        var scope = new HomeThemeScope(HomeDataScope.DeviceLocal, "fresh-appearance");
        var projected = HomeNativePreferenceFile.Resolve(HomeNativePreferenceFile.Read(path), scope,
            UserPreferencesService.ProjectLegacyHomeTheme);

        var preferences = new UserPreferencesService(paths);
        var saved = HomeNativePreferenceFile.Read(path);

        Assert.Equal("Professional", projected.ThemeName);
        Assert.Equal("Dark", projected.Appearance);
        Assert.Equal(HomeDisplayMode.Dark, projected.EffectiveDisplay().Mode);
        Assert.Equal(HavenUiAppearance.Dark, preferences.Appearance);
        Assert.Equal("haven-ui", preferences.ThemeId);
        Assert.Equal("Professional", saved["havenUiThemeName"]!.GetValue<string>());
        Assert.Equal(2, saved["havenUiAppearance"]!.GetValue<int>());
        Assert.Equal(HavenUiAppearance.Dark, new UserPreferencesService(paths).Appearance);
    }

    [Theory]
    [InlineData(HavenUiAppearance.SuperBright, 0)]
    [InlineData(HavenUiAppearance.Bright, 1)]
    [InlineData(HavenUiAppearance.Dark, 2)]
    [InlineData(HavenUiAppearance.SuperDark, 3)]
    public void Explicit_appearance_survives_versionless_legacy_theme_migration(HavenUiAppearance expected, int ordinal)
    {
        using var paths = new TemporaryPaths();
        var path = Path.Combine(paths.DataDirectory, "preferences.json");
        File.WriteAllText(path, $$"""
            { "themeId": "light", "havenUiThemeName": "Glow", "havenUiAppearance": {{ordinal}}, "extra": "keep" }
            """);
        var scope = new HomeThemeScope(HomeDataScope.DeviceLocal, "saved-appearance");

        var preferences = new UserPreferencesService(paths);
        var saved = HomeNativePreferenceFile.Read(path);
        var projected = HomeNativePreferenceFile.Resolve(saved, scope, UserPreferencesService.ProjectLegacyHomeTheme);

        Assert.Equal(expected, preferences.Appearance);
        Assert.Equal(expected, new UserPreferencesService(paths).Appearance);
        Assert.Equal(expected.ToString(), projected.Appearance);
        Assert.Equal("Glow", projected.ThemeName);
        Assert.Equal(ordinal, saved["havenUiAppearance"]!.GetValue<int>());
        Assert.Equal("keep", saved["extra"]!.GetValue<string>());
    }

    [Fact]
    public async Task Legacy_startup_preserves_existing_native_display_and_accent()
    {
        using var paths = new TemporaryPaths();
        var path = Path.Combine(paths.DataDirectory, "preferences.json");
        var scope = new HomeThemeScope(HomeDataScope.DeviceLocal, "native-display");
        var display = new HomeDisplaySettings(HomeDisplayMode.FollowSystem, 61, 47);
        var accent = new HomeThemeAccentPreference(HomeThemeAccentOverrideMode.AllApps, "#A1B2C3")
            .WithAppColour("app.write", "#2455FF");
        var committed = await HomeNativePreferenceFile.CompareExchangeAsync(path, scope, 0,
            HomeThemePreference.Default(scope) with { Revision = 1, Display = display, Accent = accent },
            UserPreferencesService.ProjectLegacyHomeTheme, _ => ValueTask.FromResult(true), CancellationToken.None);
        Assert.True(committed.Succeeded);

        var preferences = new UserPreferencesService(paths);
        preferences.SetDefaultTabAppKey("personal.mode");
        var saved = HomeNativePreferenceFile.Read(path);
        var projected = HomeNativePreferenceFile.Resolve(saved, scope, UserPreferencesService.ProjectLegacyHomeTheme);

        Assert.False(saved.ContainsKey("havenUiAppearance"));
        Assert.Null(projected.Appearance);
        Assert.Equal(display, projected.Display);
        Assert.Equal(accent, projected.Accent);

        preferences.ApplyAppearance(HavenUiAppearance.SuperDark);
        saved = HomeNativePreferenceFile.Read(path);
        projected = HomeNativePreferenceFile.Resolve(saved, scope, UserPreferencesService.ProjectLegacyHomeTheme);
        Assert.Equal(3, saved["havenUiAppearance"]!.GetValue<int>());
        Assert.Equal("SuperDark", projected.Appearance);
        Assert.Equal(display with { Mode = HomeDisplayMode.Dark }, projected.Display);
        Assert.Equal(accent, projected.Accent);
    }

    [Fact]
    public void Default_tab_preference_round_trips_without_rewriting_an_unavailable_mode()
    {
        using var paths = new TemporaryPaths();
        var preferences = new UserPreferencesService(paths);

        preferences.SetDefaultTabAppKey("personal.mode.which.may.sync.later");

        var reloaded = new UserPreferencesService(paths);
        Assert.Equal("personal.mode.which.may.sync.later", reloaded.DefaultTabAppKey);
    }

    [AvaloniaFact]
    public void Appearance_persists_and_updates_the_canonical_semantic_resources()
    {
        using var paths = new TemporaryPaths();
        var preferences = new UserPreferencesService(paths);

        preferences.ApplyAppearance(HavenUiAppearance.SuperDark);

        Assert.Equal(HavenUiAppearance.SuperDark, preferences.Appearance);
        Assert.Equal(ThemeVariant.Dark, Avalonia.Application.Current!.RequestedThemeVariant);
        AssertBrush("HavenBackgroundPrimaryBrush");
        AssertBrush("HavenTextPrimaryBrush");
        AssertBrush("HavenTextDisabledBrush");
        AssertBrush("HavenBorderSubtleBrush");
        AssertBrush("HavenSuccessBrush");
        AssertBrush("HavenInformationBrush");
        AssertBrush("HavenAccentForegroundBrush");

        var reloaded = new UserPreferencesService(paths);
        Assert.Equal(HavenUiAppearance.SuperDark, reloaded.Appearance);
        Assert.Equal("haven-ui", reloaded.ThemeId);
    }

    [AvaloniaFact]
    public void Preference_changes_republish_live_CUI_palette_without_losing_selected_theme()
    {
        using var paths = new TemporaryPaths();
        var preferences = new UserPreferencesService(paths);
        preferences.ApplyAccentOverride(true, "Blue", save: false);
        var steps = new[]
        {
            (HavenUiAppearance.Bright, "Glow", CuiTheme.Glow),
            (HavenUiAppearance.Dark, "Professional", CuiTheme.Professional),
            (HavenUiAppearance.Bright, "Glow", CuiTheme.Glow)
        };

        foreach (var (appearance, themeName, theme) in steps)
        {
            preferences.ApplyThemeChoice(themeName, save: false);
            preferences.ApplyAppearance(appearance, save: false);

            var cuiAppearance = (CuiAppearance)appearance;
            Assert.Equal(cuiAppearance.ToString(), Avalonia.Application.Current!.Resources["CuiAppearance"]);
            var expectedBackground = CuiSurfacePaletteCatalog.For("Home", cuiAppearance, theme).TideBase;
            Assert.Equal(expectedBackground,
                Assert.IsAssignableFrom<ISolidColorBrush>(Avalonia.Application.Current.Resources["CuiBackgroundBrush"]).Color);
            Assert.Equal(expectedBackground,
                Assert.IsAssignableFrom<ISolidColorBrush>(Avalonia.Application.Current.Resources["HavenBackgroundPrimaryBrush"]).Color);
            Assert.Equal(theme, CuiSurfacePaletteCatalog.ActiveTheme);
            Assert.True(CuiSurfacePaletteCatalog.OverrideAccent);
            Assert.Equal(CuiAccentColour.Blue, CuiSurfacePaletteCatalog.AccentOverride);
        }
    }

    [AvaloniaFact]
    public void CUI_owned_window_surface_navigation_does_not_republish_legacy_Haven_palette_globally()
    {
        using var paths = new TemporaryPaths();
        var preferences = new UserPreferencesService(paths);
        preferences.ApplyThemeChoice("Glow", save: false);
        preferences.ApplyAppearance(HavenUiAppearance.Bright, save: false);

        var app = Avalonia.Application.Current!;
        var homeBackground = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Bright, CuiTheme.Glow).TideBase;
        var browseBackground = SurfacePaletteCatalog.For(HavenSurface.Browse, HavenUiAppearance.Dark).TideBase;
        Assert.NotEqual(homeBackground, browseBackground);
        var cUIBrush = Assert.IsAssignableFrom<ISolidColorBrush>(app.Resources["CuiBackgroundBrush"]);
        Assert.Equal(homeBackground, cUIBrush.Color);
        Assert.Same(cUIBrush, app.Resources["HavenBackgroundPrimaryBrush"]);

        var window = new Window();
        using var tidal = new TidalBackground(window, HavenUiAppearance.Dark, publishHavenPalette: false);
        tidal.SetSurface(HavenSurface.Browse);

        // Browse has its own legacy HUI palette. The CUI-owned MainWindow uses
        // TidalBackground only for its animated gradient, so navigation cannot
        // recolor the globally aliased CUI Home background through a shared brush.
        Assert.Equal(homeBackground, cUIBrush.Color);
        Assert.Equal(homeBackground,
            Assert.IsAssignableFrom<ISolidColorBrush>(app.Resources["CuiBackgroundBrush"]).Color);
    }

    [AvaloniaFact]
    public void Legacy_dark_theme_preference_migrates_to_dark_HavenUi_without_data_loss()
    {
        using var paths = new TemporaryPaths();
        File.WriteAllText(
            Path.Combine(paths.DataDirectory, "preferences.json"),
            """
            {
              "themeId": "obsidian",
              "defaultModel": "qwen3:4b",
              "temperature": 0.55
            }
            """);

        var migrated = new UserPreferencesService(paths);

        Assert.Equal(HavenUiAppearance.SuperDark, migrated.Appearance);
        Assert.Equal("haven-ui", migrated.ThemeId);
        Assert.Equal("qwen3:4b", migrated.DefaultModel);
        Assert.Equal(0.55d, migrated.GenerationOptions.Temperature, precision: 2);
    }

    [AvaloniaFact]
    public async Task Settings_mode_selection_updates_the_live_palette_and_commits_each_display_revision()
    {
        using var paths = new TemporaryPaths();
        var token = TestContext.Current.CancellationToken;
        var file = Path.Combine(paths.DataDirectory, "preferences.json");
        var scope = new HomeThemeScope(HomeDataScope.DeviceLocal, "appearance-test");
        var seed = HomeThemePreference.Default(scope) with { Revision = 1, Appearance = "Dark" };
        Assert.True((await HomeNativePreferenceFile.CompareExchangeAsync(file, scope, 0, seed,
            UserPreferencesService.ProjectLegacyHomeTheme, _ => ValueTask.FromResult(true), token)).Succeeded);
        await using var source = new NativeHomeThemePreferences(file, scope, UserPreferencesService.ProjectLegacyHomeTheme,
            _ => ValueTask.FromResult(true), callback => Dispatcher.UIThread.Post(callback));
        var page = new HomeSettingsDestinationPage(source, _ => Task.CompletedTask);
        page.SetInitialRoute(AppContentAddress.Parse("browse://home/settings/settings-theme-options"));
        var window = new Window { Width = 1140, Height = 860, Content = page };
        try
        {
            await page.ActivateAsync(token);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var modes = Assert.Single(page.GetVisualDescendants().OfType<ComboBox>(),
                control => control.Name == "home-theme-options-mode-choice");
            Assert.True(modes.IsEffectivelyVisible);
            Assert.True(modes.IsEffectivelyEnabled);
            Assert.Equal(["Dark", "Follow system", "Light"], modes.Items.Cast<string>().Order(StringComparer.Ordinal));
            foreach (var (label, expected) in new[] { ("Light", HomeDisplayMode.Light), ("Dark", HomeDisplayMode.Dark) })
            {
                // The write receipt and the file watcher publication are separate.
                // Listen before selecting so an early notification cannot be lost.
                var previous = seed.Revision;
                var published = new TaskCompletionSource<CuiThemePreferenceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Changed(object? sender, EventArgs args)
                {
                    var snapshot = source.Current;
                    if (snapshot.Revision > previous) published.TrySetResult(snapshot);
                }
                source.Changed += Changed;
                try
                {
                    modes.SelectedIndex = modes.Items.IndexOf(label);
                    await page.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(20), token);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.True(page.LastWrite!.ConfirmedWrite!.Succeeded);
                    Assert.True(page.LastWrite.ConfirmedWrite.Value!.Preference.Revision > seed.Revision);
                    seed = page.LastWrite.ConfirmedWrite.Value.Preference;
                    var saved = HomeNativePreferenceFile.Resolve(HomeNativePreferenceFile.Read(file), scope,
                        UserPreferencesService.ProjectLegacyHomeTheme);
                    Assert.Equal(expected, saved.EffectiveDisplay().Mode);
                    var live = await published.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                    Assert.Equal(saved.Revision, live.Revision);
                    Assert.Equal(expected == HomeDisplayMode.Light ? CuiAppearance.Bright : CuiAppearance.Dark, live.Appearance);
                    Assert.Equal(live.Appearance, source.Current.Appearance);
                }
                finally { source.Changed -= Changed; }
            }
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
        }
    }

    [AvaloniaFact]
    public void Tidal_background_only_schedules_frames_for_its_live_active_visible_window()
    {
        var window = new Window { Width = 640, Height = 360 };
        window.Resources["CuiTheme"] = CuiTheme.Glow;
        window.Resources["CuiReduceMotion"] = false;
        window.Resources["CuiHighContrast"] = false;
        window.Resources["CuiMotionDurationScale"] = 1d;
        using var tide = new TidalBackground(window, HavenUiAppearance.Dark,
            publishHavenPalette: false, reduceAnimations: () => false);
        var brush = Assert.IsType<LinearGradientBrush>(window.Background);
        var writes = new List<string?>();
        foreach (var stop in brush.GradientStops)
            stop.PropertyChanged += (_, change) => writes.Add(change.Property.Name);

        try
        {
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Empty(writes);

            window.Show();
            window.PlatformImpl!.Activated!.Invoke();
            Assert.True(window.IsActive);
            Assert.True(tide.IsAnimating);
            Assert.True(tide.AdvanceAnimationFrame());
            Assert.Equal([nameof(GradientStop.Offset), nameof(GradientStop.Offset)], writes);
            Assert.Same(brush, window.Background);

            writes.Clear();
            var inactiveFrame = TideFrame(brush);
            window.PlatformImpl.Deactivated!.Invoke();
            Assert.False(window.IsActive);
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame()); // A formerly queued tick is harmless.
            Assert.Equal(inactiveFrame, TideFrame(brush));
            Assert.Empty(writes);

            window.PlatformImpl.Activated!.Invoke();
            Assert.True(tide.IsAnimating);
            window.WindowState = WindowState.Minimized;
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            window.WindowState = WindowState.Normal;
            Assert.True(tide.IsAnimating);

            window.Hide();
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            window.Show();
            window.PlatformImpl.Activated!.Invoke();
            Assert.True(tide.IsAnimating);

            window.Close();
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(inactiveFrame, TideFrame(brush));
        }
        finally
        {
            tide.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tidal_background_observes_canonical_motion_policy_and_keeps_static_palettes_current()
    {
        var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
        var resources = Avalonia.Application.Current!.Resources;
        var previousAccessibility = new CuiAccessibilitySettings
        {
            ReduceMotion = resources.TryGetValue("CuiReduceMotion", out var reduce) && reduce is true,
            HighContrast = resources.TryGetValue("CuiHighContrast", out var contrast) && contrast is true
        };
        var window = new Window { Width = 640, Height = 360 };
        var legacyReducedMotion = false;
        using var tide = new TidalBackground(window, HavenUiAppearance.Dark,
            publishHavenPalette: false, reduceAnimations: () => legacyReducedMotion);
        var brush = Assert.IsType<LinearGradientBrush>(window.Background);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated!.Invoke();
            ApplyPolicy(CuiTheme.Glow);
            Assert.True(tide.IsAnimating);

            ApplyPolicy(CuiTheme.Professional);
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            ApplyPolicy(CuiTheme.Glow);
            Assert.True(tide.IsAnimating);

            ApplyPolicy(CuiTheme.Glow, new() { ReduceMotion = true });
            Assert.False(tide.IsAnimating);
            tide.SetSurface(HavenSurface.Browse);
            var expected = SurfacePaletteCatalog.For(HavenSurface.Browse, HavenUiAppearance.Dark);
            Assert.Equal(expected.TideBase, brush.GradientStops[0].Color);
            Assert.Equal(expected.TideColour, brush.GradientStops[2].Color);
            var staticFrame = TideFrame(brush);
            var writes = 0;
            foreach (var stop in brush.GradientStops)
                stop.PropertyChanged += (_, _) => writes++;
            tide.SetSurface(HavenSurface.Browse);
            tide.SetAppearance(HavenUiAppearance.Dark);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Equal(0, writes);

            ApplyPolicy(CuiTheme.Glow, new() { HighContrast = true });
            Assert.False(tide.IsAnimating);
            window.Resources["CuiMotionDurationScale"] = 0d;
            ApplyPolicy(CuiTheme.Glow);
            Assert.False(tide.IsAnimating);
            window.Resources.Remove("CuiMotionDurationScale");
            ApplyPolicy(CuiTheme.Glow);
            Assert.True(tide.IsAnimating);

            legacyReducedMotion = true;
            tide.SetAppearance(HavenUiAppearance.Dark);
            Assert.False(tide.IsAnimating);
            legacyReducedMotion = false;
            tide.SetAppearance(HavenUiAppearance.Dark);
            Assert.True(tide.IsAnimating);
            Assert.True(tide.AdvanceAnimationFrame());

            var finalFrame = TideFrame(brush);
            tide.Dispose();
            ApplyPolicy(CuiTheme.Professional);
            ApplyPolicy(CuiTheme.Glow);
            tide.SetSurface(HavenSurface.Chat);
            tide.SetAppearance(HavenUiAppearance.Bright);
            window.PlatformImpl.Deactivated!.Invoke();
            window.PlatformImpl.Activated!.Invoke();
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(finalFrame, TideFrame(brush));
        }
        finally
        {
            tide.Dispose();
            window.Close();
            CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, accessibility: previousAccessibility,
                appearanceOverride: previousAppearance);
        }

        static void ApplyPolicy(CuiTheme theme, CuiAccessibilitySettings? accessibility = null) =>
            CuiThemeScopeApplier.ApplyGlobalTheme(theme, accessibility: accessibility,
                appearanceOverride: CuiAppearance.Dark);
    }

    [AvaloniaFact]
    public void Unified_workspace_static_fallback_stops_frames_but_keeps_palettes_and_fresh_owners_live()
    {
        var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
        var previousAccessibility = CuiThemeResourceApplier.PublishedAccessibility;
        var window = new Window { Width = 640, Height = 360 };
        using var tide = new TidalBackground(window, HavenUiAppearance.Dark,
            publishHavenPalette: false, reduceAnimations: () => false);
        var brush = Assert.IsType<LinearGradientBrush>(window.Background);
        var writes = new List<string?>();
        foreach (var stop in brush.GradientStops)
            stop.PropertyChanged += (_, change) => writes.Add(change.Property.Name);

        try
        {
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Glow, accessibility: new(),
                appearanceOverride: CuiAppearance.Dark);
            window.Show();
            window.PlatformImpl!.Activated!.Invoke();
            Assert.True(tide.IsAnimating); // Loading/standalone instances retain active Glow.
            Assert.True(tide.AdvanceAnimationFrame());

            tide.SetSurface(HavenSurface.Browse);
            // The native owner chooses a static fallback after its genuine Ready
            // mount, including any legacy strip exposed by an action-status notice.
            tide.UseStaticUnifiedWorkspaceFallback();
            Assert.False(tide.IsAnimating);
            AssertPalette(HavenUiAppearance.Dark);
            var staticFrame = TideFrame(brush);
            writes.Clear();
            Assert.False(tide.AdvanceAnimationFrame()); // A previously queued tick cannot publish.
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Empty(writes);

            window.PlatformImpl.Deactivated!.Invoke();
            window.PlatformImpl.Activated!.Invoke();
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional, accessibility: new(),
                appearanceOverride: CuiAppearance.Dark);
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Glow, accessibility: new(),
                appearanceOverride: CuiAppearance.Dark);
            staticFrame = TideFrame(brush);
            writes.Clear();
            tide.UseStaticUnifiedWorkspaceFallback(); // Repeated readiness does not restart the tide.
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Empty(writes);

            tide.SetAppearance(HavenUiAppearance.Bright);
            AssertPalette(HavenUiAppearance.Bright);
            Assert.NotEmpty(writes);
            Assert.All(writes, property => Assert.Equal(nameof(GradientStop.Color), property));
            staticFrame = TideFrame(brush);
            writes.Clear();
            tide.SetSurface(HavenSurface.Browse);
            tide.SetAppearance(HavenUiAppearance.Bright);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Empty(writes);

            tide.Dispose();
            tide.SetSurface(HavenSurface.Chat);
            tide.SetAppearance(HavenUiAppearance.Dark);
            window.PlatformImpl.Deactivated!.Invoke();
            window.PlatformImpl.Activated!.Invoke();
            Assert.False(tide.IsAnimating);
            Assert.False(tide.AdvanceAnimationFrame());
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Empty(writes);

            // Existing window setup disposes the old tide and creates a new one;
            // the native-owner policy must not leak into another background owner.
            using var replacement = new TidalBackground(window, HavenUiAppearance.Dark,
                publishHavenPalette: false, reduceAnimations: () => false);
            Assert.NotSame(brush, window.Background);
            Assert.True(replacement.IsAnimating);
            Assert.True(replacement.AdvanceAnimationFrame());
            Assert.Equal(staticFrame, TideFrame(brush));
            Assert.Empty(writes);
            window.Close();
            Assert.False(replacement.IsAnimating);
            Assert.False(replacement.AdvanceAnimationFrame());
        }
        finally
        {
            tide.Dispose();
            window.Close();
            CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, accessibility: previousAccessibility,
                appearanceOverride: previousAppearance);
        }

        void AssertPalette(HavenUiAppearance appearance)
        {
            var expected = SurfacePaletteCatalog.For(HavenSurface.Browse, appearance);
            Assert.Equal([expected.TideBase, expected.TideBase, expected.TideColour, expected.TideColour],
                brush.GradientStops.Select(stop => stop.Color).ToArray());
        }
    }

    private static (Color Colour, double Offset)[] TideFrame(LinearGradientBrush brush) =>
        brush.GradientStops.Select(stop => (stop.Color, stop.Offset)).ToArray();

    private static void AssertBrush(string key)
    {
        Assert.True(Avalonia.Application.Current!.Resources.TryGetValue(key, out var value));
        Assert.True(Assert.IsAssignableFrom<ISolidColorBrush>(value).Color.A > 0);
    }

    private sealed class TemporaryPaths : IAppPaths, IDisposable
    {
        public TemporaryPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "haven-ui-appearance-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
        }

        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");

        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
