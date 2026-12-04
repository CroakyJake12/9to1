using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Haven.Core;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

public sealed partial class UnifiedHomeContentTests
{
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
