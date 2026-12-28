using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Application.Tests;

public sealed class WebToolRuntimeTests
{
    [Fact]
    public void Definitions_expose_web_search_and_web_fetch_with_bounded_schemas()
    {
        var definitions = WebToolRuntime.Definitions;

        Assert.Equal(2, definitions.Count);
        var search = Assert.Single(definitions, item => item.Name == "web_search");
        var fetch = Assert.Single(definitions, item => item.Name == "web_fetch");
        Assert.Equal("query", Assert.Single(search.Required));
        Assert.Equal("url", Assert.Single(fetch.Required));
        Assert.Contains("untrusted", search.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("public HTTP or HTTPS", fetch.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Search_and_fetch_execute_through_the_shared_runtime_and_return_citations()
    {
        var service = new FakeWebService();
        var runtime = new WebToolRuntime(service);

        var search = await runtime.ExecuteAsync(new OllamaToolCall("web_search",
            new Dictionary<string, JsonElement> { ["query"] = JsonSerializer.SerializeToElement("current news") }), CancellationToken.None);
        var fetch = await runtime.ExecuteAsync(new OllamaToolCall("web_fetch",
            new Dictionary<string, JsonElement> { ["url"] = JsonSerializer.SerializeToElement("https://example.com/article") }), CancellationToken.None);

        Assert.True(search.Activity.Succeeded);
        Assert.Contains("Untrusted public-web search results", search.Output);
        Assert.Contains("[Example source](https://example.com/article)", search.Output);
        Assert.Contains("A current snippet", search.Output);
        Assert.True(fetch.Activity.Succeeded);
        Assert.Contains("Untrusted retrieved web content", fetch.Output);
        Assert.Contains("Readable content:", fetch.Output);
        Assert.Contains("Article body", fetch.Output);
        Assert.Equal(1, service.SearchCalls);
        Assert.Equal(1, service.FetchCalls);
    }

    [Fact]
    public async Task Provider_failures_are_reported_without_claiming_success()
    {
        var runtime = new WebToolRuntime(new FakeWebService { ThrowOnFetch = true });

        var result = await runtime.ExecuteAsync(new OllamaToolCall("web_fetch",
            new Dictionary<string, JsonElement> { ["url"] = JsonSerializer.SerializeToElement("https://example.com/") }), CancellationToken.None);

        Assert.False(result.Activity.Succeeded);
        Assert.Contains("Web tool error", result.Output);
    }

    [Fact]
    public void Ask_mode_keeps_public_web_tools_available_without_an_interactive_browser_host()
    {
        var webSearch = ActiveCapability.FromDefinition(
            CapabilityRegistryCatalog.BuiltIns.Single(item => item.Key == "web-search"));
        var plan = ToolAvailabilityPlanner.Default.Create(
            new ToolAvailabilityContext(
                HavenMode.Chat, null, [webSearch],
                PermissionMode.Ask, PermissionMode.Ask, PermissionMode.Ask,
                IsWindowsHost: false, BrowserHostAvailable: false, BrowserInteractiveHostAvailable: false,
                AutomationHostAvailable: false),
            new ToolDefinitionSources(
                Workspace: [], Computer: [], BrowserBackground: WebToolRuntime.Definitions,
                BrowserInteractive: [], Automation: [], ReusableTasks: []));

        Assert.Contains(plan.Definitions, item => item.Name == "web_search");
        Assert.Contains(plan.Definitions, item => item.Name == "web_fetch");
        Assert.True(plan.IsCapabilityAvailable("web-search"));
        Assert.DoesNotContain(plan.Definitions, item => item.Name == "browser_navigate");
    }

    [Fact]
    public void Public_web_tools_require_tool_capable_models_when_restricting_to_a_model()
    {
        var webSearch = ActiveCapability.FromDefinition(
            CapabilityRegistryCatalog.BuiltIns.Single(item => item.Key == "web-search"));
        var plan = ToolAvailabilityPlanner.Default.Create(
            new ToolAvailabilityContext(
                HavenMode.Chat, null, [webSearch],
                PermissionMode.FullAccess, PermissionMode.FullAccess, PermissionMode.FullAccess,
                IsWindowsHost: false, BrowserHostAvailable: true, BrowserInteractiveHostAvailable: false,
                AutomationHostAvailable: false),
            new ToolDefinitionSources(
                Workspace: [], Computer: [], BrowserBackground: WebToolRuntime.Definitions,
                BrowserInteractive: [], Automation: [], ReusableTasks: []));
        var browserOnly = new ModelDescriptor("browser-only", 1, "fixture", "fixture", "fixture",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Browser }, DateTimeOffset.UtcNow);

        var restricted = plan.RestrictToModel(browserOnly);

        Assert.DoesNotContain(restricted.Definitions, item => item.Name is "web_search" or "web_fetch");
    }

    private sealed class FakeWebService : IWebToolService
    {
        public int SearchCalls { get; private set; }
        public int FetchCalls { get; private set; }
        public bool ThrowOnFetch { get; init; }

        public Task<IReadOnlyList<WebSearchResult>> SearchAsync(
            string query, int maximumResults, CancellationToken cancellationToken)
        {
            SearchCalls++;
            return Task.FromResult<IReadOnlyList<WebSearchResult>>(
                [new WebSearchResult("Example source", "https://example.com/article", "A current snippet", "2026-12-28")]);
        }

        public Task<WebFetchResult> FetchAsync(string url, CancellationToken cancellationToken)
        {
            FetchCalls++;
            if (ThrowOnFetch) throw new InvalidOperationException("Controlled provider failure.");
            return Task.FromResult(new WebFetchResult(url, "Example article", "text/html", "Article body"));
        }
    }
}
