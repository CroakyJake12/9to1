using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Core;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

public sealed partial class UnifiedHomeContentTests
{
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

            ClickSettingsButton(window, content);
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
