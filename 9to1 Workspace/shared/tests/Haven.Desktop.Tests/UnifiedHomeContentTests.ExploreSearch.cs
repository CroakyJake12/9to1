using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

public sealed partial class UnifiedHomeContentTests
{
    [AvaloniaFact]
    public async Task Compact_Home_navigation_opens_a_labelled_panel_and_restores_focus_and_input()
    {
        var page = new UnifiedHomePage(Request("browse://newtab"), new Registry(),
            () => throw new InvalidOperationException("Opening navigation must not open Dashboard."),
            () => throw new InvalidOperationException("Opening navigation must not load a model."),
            (_, _) => throw new InvalidOperationException("Opening or closing navigation must not navigate."),
            (_, _) => throw new InvalidOperationException("Opening navigation must not create a draft."));
        var window = Show(page);
        try
        {
            window.Width = 395;
            window.Height = 640;
            await page.InitializeAsync(CancellationToken.None);
            SettleFixtureLayout(window);
            var menu = SettingsControl<Button>(page, "home-navigation-toggle");
            var search = SettingsControl<TextBox>(page, "home-search");
            bool Visible(string id) => page.GetVisualDescendants().OfType<Control>()
                .Any(control => control.Name == id && control.IsEffectivelyVisible);
            Assert.True(menu.IsEffectivelyVisible);
            Assert.True(Visible("home-search"));
            Assert.False(Visible("home-sidebar"));
            search.Text = "Keep this search";

            ClickSettingsButton(window, menu);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.True(Visible("home-sidebar"));
            Assert.False(Visible("home-search"));
            Assert.Equal("Close navigation", menu.Content);
            Assert.InRange(SettingsControl<Control>(page, "home-sidebar").Bounds.Width, 380, 395);
            var explore = HomeRailButton(page, "home-newtab", "Explore");
            Assert.True(explore.IsFocused);
            Assert.Contains(explore.GetVisualDescendants().OfType<TextBlock>(),
                label => label.IsEffectivelyVisible && label.Text == "Explore");

            PressSettingsKey(window, PhysicalKey.Escape);
            SettleFixtureLayout(window);
            Assert.False(Visible("home-sidebar"));
            Assert.True(Visible("home-search"));
            Assert.True(menu.IsFocused);
            Assert.Equal("Keep this search", SettingsControl<TextBox>(page, "home-search").Text);

            ClickSettingsButton(window, menu);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            var openExplore = HomeRailButton(page, "home-newtab", "Explore");
            var center = openExplore.TranslatePoint(new Rect(openExplore.Bounds.Size).Center, window);
            Assert.NotNull(center);
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center.Value));
            Assert.True(ReferenceEquals(hit, openExplore) || hit.GetVisualAncestors().Contains(openExplore),
                $"Explore click hit {(hit as Control)?.Name ?? hit.GetType().Name} instead of its navigation row.");
            Assert.True(openExplore.IsEffectivelyEnabled);
            ClickSettingsButton(window, openExplore);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.False(Visible("home-sidebar"));
            Assert.True(Visible("home-search"));
            Assert.True(menu.IsFocused);

            window.Width = 1280;
            SettleFixtureLayout(window);
            Assert.False(Visible("home-navigation-toggle"));
            Assert.True(Visible("home-sidebar"));
            Assert.True(Visible("home-search"));
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
        }
    }

    [AvaloniaFact]
    public async Task Home_sidebar_persists_optional_placements_and_restores_defaults_without_touching_other_settings()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new LayoutPaths();
        var request = Request("browse://newtab");
        var store = new VersionedAtomicSettingsStore(paths);
        var appearances = new NewTabLayoutPreferences(store, request.ProfileId, _ => Task.CompletedTask);
        var sidebar = new HomeSidebarPreferences(store, request.ProfileId, _ => Task.CompletedTask);
        var appearanceBefore = await appearances.ReadAsync(token);
        UnifiedHomePage Create() => new(request, new Registry(),
            () => throw new InvalidOperationException("Removing a placement must not open its app."),
            () => throw new InvalidOperationException("Editing the sidebar must not load a model."),
            (_, _) => throw new InvalidOperationException("Editing the sidebar must not navigate."),
            (_, _) => throw new InvalidOperationException("Editing the sidebar must not create a draft."),
            createLibrary: () => throw new InvalidOperationException("Adding Files must not open it."),
            newTabLayout: appearances, homeSidebar: sidebar);
        var page = Create();
        var window = Show(page);
        try
        {
            await page.InitializeAsync(token);
            SettleFixtureLayout(window);
            bool Visible(string id) => page.GetVisualDescendants().OfType<Button>().Any(b => b.Name == id && b.IsEffectivelyVisible);
            async Task Click(string id, bool repeated = false)
            {
                var button = page.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    (repeated ? AutomationProperties.GetAutomationId(b) == id : b.Name == id));
                button.BringIntoView();
                SettleFixtureLayout(window);
                ClickSettingsButton(window, button);
                await page.WhenActionsIdleAsync();
                SettleFixtureLayout(window);
            }

            Assert.True(Visible("home-dashboard"));
            Assert.False(Visible("home-library"));
            await Click("home-sidebar-edit-open");
            await Click("home-sidebar-toggle-dashboard", repeated: true);
            await Click("home-sidebar-toggle-files", repeated: true);
            Assert.False(Visible("home-dashboard"));
            Assert.True(Visible("home-library"));
            Assert.True(Visible("home-newtab") && Visible("home-apps") && Visible("home-settings") && Visible("home-account"));
            var reopened = new HomeSidebarPreferences(new VersionedAtomicSettingsStore(paths), request.ProfileId, _ => Task.CompletedTask);
            var persisted = (await reopened.ReadAsync(token)).Preference;
            Assert.False(persisted.Placements.HasFlag(HomeSidebarPlacement.Dashboard));
            Assert.True(persisted.Placements.HasFlag(HomeSidebarPlacement.Files));
            var otherProfile = new HomeSidebarPreferences(store, request.ProfileId + "-other", _ => Task.CompletedTask);
            Assert.Equal(HomeSidebarPreference.Default, (await otherProfile.ReadAsync(token)).Preference);

            var newTab = Create();
            var newWindow = Show(newTab);
            try
            {
                await newTab.InitializeAsync(token);
                SettleFixtureLayout(newWindow);
                Assert.DoesNotContain(newTab.GetVisualDescendants().OfType<Button>(), b => b.Name == "home-dashboard" && b.IsEffectivelyVisible);
                Assert.Contains(newTab.GetVisualDescendants().OfType<Button>(), b => b.Name == "home-library" && b.IsEffectivelyVisible);
            }
            finally
            {
                newWindow.Close();
                await newTab.CloseAndDrainAsync();
            }
            await Click("home-sidebar-reset");
            Assert.True(Visible("home-dashboard"));
            Assert.False(Visible("home-library"));
            Assert.Equal(HomeSidebarPreference.Default.Placements, (await reopened.ReadAsync(token)).Preference.Placements);
            Assert.Equal(appearanceBefore.Serialized, (await appearances.ReadAsync(token)).Serialized);
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
            if (Directory.Exists(paths.DataDirectory)) Directory.Delete(paths.DataDirectory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Explore_appearance_keeps_background_and_shortcuts_without_mounting_legacy_widgets()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new LayoutPaths();
        var request = Request("browse://newtab");
        var owner = new NewTabLayoutPreferences(new VersionedAtomicSettingsStore(paths), request.ProfileId, _ => Task.CompletedTask);
        var baseline = await owner.ReadAsync(token);
        var legacy = baseline.Layout with { Preset = NewTabLayoutPreset.MoreWidgets, ShowClock = false };
        await owner.SaveAsync(baseline, legacy, token);
        var page = new UnifiedHomePage(request, new Registry(),
            () => throw new InvalidOperationException("Explore must not open Dashboard."),
            () => throw new InvalidOperationException("Explore must not load a model."),
            (_, _) => throw new InvalidOperationException("Appearance editing must not navigate."),
            (_, _) => throw new InvalidOperationException("Appearance editing must not prepare a draft."),
            newTabLayout: owner, newTabWidgets: new NewTabWidgetSources(null, null, null, null, _ => Task.CompletedTask));
        var window = Show(page);
        try
        {
            await page.InitializeAsync(token);
            SettleFixtureLayout(window);
            Assert.True(page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "home-newtab-clock").IsVisible);
            ClickSettingsButton(window, SettingsControl<Button>(page, "home-newtab-customise-open"));
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            var names = page.GetVisualDescendants().OfType<Control>().Select(control => control.Name).ToArray();
            Assert.DoesNotContain("home-newtab-layout-choices", names);
            Assert.DoesNotContain("home-newtab-widgets-mount", names);
            Assert.DoesNotContain("home-newtab-customise-add-widget", names);
            Assert.Contains("home-newtab-visibility-shortcuts", names);
            ClickSettingsButton(window, SettingsControl<Button>(page, "home-newtab-background-horizon"));
            await page.WhenActionsIdleAsync();
            var saved = (await owner.ReadAsync(token)).Layout;
            Assert.Equal(NewTabBackgroundPreset.Horizon, saved.Background);
            Assert.Equal(legacy.Widgets.ToArray(), saved.Widgets.ToArray());
            Assert.Equal(legacy.Shortcuts.ToArray(), saved.Shortcuts.ToArray());
            Assert.Equal(legacy.Preset, saved.Preset);
            Assert.False(saved.ShowClock);
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
            if (Directory.Exists(paths.DataDirectory)) Directory.Delete(paths.DataDirectory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Explore_uses_one_sidebar_destination_and_keeps_existing_app_advice_available()
    {
        var registry = new Registry();
        var request = Request("browse://newtab");
        var page = new UnifiedHomePage(request, registry,
            () => throw new InvalidOperationException("Explore must not construct Dashboard."),
            () => throw new InvalidOperationException("Explore must not load a model."),
            (_, _) => throw new InvalidOperationException("This journey stays in the original tab."),
            (_, _) => throw new InvalidOperationException("This journey does not submit a draft."),
            createExplore: () => new HomeExploreDestinationPage(registry, new ExploreRoutePlanner(),
                _ => Task.CompletedTask, _ => true, (_, _, _, _) => false));
        var window = Show(page);
        try
        {
            await page.InitializeAsync(CancellationToken.None);
            SettleFixtureLayout(window);
            var rail = HomeRailButton(page, "home-newtab", "Explore");
            var advice = SettingsControl<Button>(page, "home-explore-app-advice");
            Assert.True(rail.IsEffectivelyEnabled);
            Assert.True(advice.IsEffectivelyVisible);
            ClickSettingsButton(window, advice);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            var planner = Assert.Single(page.GetVisualDescendants().OfType<HomeExploreDestinationPage>());
            Assert.True(planner.IsEffectivelyVisible);
            Assert.Equal("Explore", page.TabTitle);

            ClickSettingsButton(window, rail);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.True(SettingsControl<TextBox>(page, "home-search").IsEffectivelyVisible);
            Assert.True(SettingsCategorySelected(rail));
            ClickSettingsButton(window, advice);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.Same(planner, Assert.Single(page.GetVisualDescendants().OfType<HomeExploreDestinationPage>()));
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
        }
    }

    [AvaloniaFact]
    public async Task Explore_search_mode_routes_through_the_correct_existing_owner()
    {
        var request = Request("browse://newtab");
        var routes = new List<AppContentAddress>();
        var prompts = new List<string>();
        var draft = AppContentAddress.Parse("9to1://spaces/chat/77aa1bdd-2f33-481f-970d-3090a37bca68");
        var page = new UnifiedHomePage(request, new Registry(),
            () => throw new InvalidOperationException("Explore must not construct Dashboard."),
            () => throw new InvalidOperationException("Explore must not load a model."),
            (intent, _) => { routes.Add(intent.Address); return true; },
            (prompt, _) => { prompts.Add(prompt); return Task.FromResult(draft); },
            createLibrary: () => throw new InvalidOperationException("Browse owns Library navigation."));
        var window = Show(page);
        try
        {
            await page.InitializeAsync(CancellationToken.None);
            SettleFixtureLayout(window);
            Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "Explore");
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "New Tab");
            var search = SettingsControl<TextBox>(page, "home-search");
            var submit = SettingsControl<Button>(page, "home-submit");
            var web = SettingsControl<Button>(page, "home-mode-web");
            var ai = SettingsControl<Button>(page, "home-mode-ai");
            var content = SettingsControl<Button>(page, "home-mode-content");

            Assert.True(web.IsEffectivelyVisible && ai.IsEffectivelyVisible && content.IsEffectivelyVisible);
            Assert.StartsWith("Search the web", search.PlaceholderText);
            search.Text = "https://example.com";
            ClickSettingsButton(window, submit);
            await page.WhenActionsIdleAsync();
            Assert.Equal("https://example.com/", Assert.Single(routes).Value);
            Assert.Empty(prompts);

            var center = content.TranslatePoint(new Rect(content.Bounds.Size).Center, window);
            Assert.NotNull(center);
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center.Value));
            Assert.True(ReferenceEquals(hit, content) || hit.GetVisualAncestors().Contains(content),
                $"Content mode click hit {(hit as Control)?.Name ?? hit.GetType().Name} instead of the mode button.");
            ClickSettingsButton(window, content);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.Equal("Search files and saved work", search.PlaceholderText);
            const string text = "  notes about this project  ";
            search.Text = text;
            ClickSettingsButton(window, submit);
            await page.WhenActionsIdleAsync();
            Assert.True(BrowseOmniboxSearchRoute.TryParse(routes[1], out var query, out var filesOnly));
            Assert.Equal(text.Trim(), query);
            Assert.False(filesOnly);
            Assert.Empty(prompts);

            search.Text = new string('x', 257);
            ClickSettingsButton(window, submit);
            await page.WhenActionsIdleAsync();
            Assert.Equal(2, routes.Count);

            ClickSettingsButton(window, ai);
            await page.WhenActionsIdleAsync();
            SettleFixtureLayout(window);
            Assert.Equal("Ask a question or start a task", search.PlaceholderText);
            search.Text = "Review my project notes";
            SettleFixtureLayout(window);
            Assert.True(submit.IsEffectivelyEnabled);
            var submitCenter = submit.TranslatePoint(new Rect(submit.Bounds.Size).Center, window);
            Assert.NotNull(submitCenter);
            var submitHit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(submitCenter.Value));
            Assert.True(ReferenceEquals(submitHit, submit) || submitHit.GetVisualAncestors().Contains(submit),
                $"Ask AI submission hit {(submitHit as Control)?.Name ?? submitHit.GetType().Name} instead of Go.");
            ClickSettingsButton(window, submit);
            await page.WhenActionsIdleAsync();
            Assert.Equal(search.Text, Assert.Single(prompts));
            Assert.Equal(draft, routes[2]);
        }
        finally
        {
            window.Close();
            await page.CloseAndDrainAsync();
        }
    }
}
