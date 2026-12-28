using System.Net;
using System.Text;
using Haven.Application;
using Haven.Infrastructure;

namespace Haven.Infrastructure.Tests;

public sealed class WebHttpToolServiceTests
{
    [Fact]
    public async Task SsrF_blocks_loopback_and_ipv4_mapped_ipv6_before_any_request()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("unexpected", Encoding.UTF8, "text/plain")
        });
        var service = new WebHttpToolService(handler, dnsResolver: Resolve);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.FetchAsync("http://127.0.0.1/", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.FetchAsync("http://[::ffff:127.0.0.1]/", CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Redirect_to_private_destination_is_refused_at_the_redirect_boundary()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("http://127.0.0.1/") }
        });
        var service = new WebHttpToolService(handler, dnsResolver: Resolve);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.FetchAsync("https://example.com/start", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task DuckDuckGo_html_is_parsed_without_false_positive_challenge_rejection()
    {
        const string html = """
            <html><body>
            <a class="result__a" href="https://example.com/article">Example source</a>
            <a class="result__snippet" href="#">A current snippet about a challenge</a>
            </body></html>
            """;
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        });
        var service = new WebHttpToolService(handler, dnsResolver: Resolve);

        var results = await service.SearchAsync("current news", 5, CancellationToken.None);

        var result = Assert.Single(results);
        Assert.Equal("Example source", result.Title);
        Assert.Equal("https://example.com/article", result.Url);
        Assert.Equal("A current snippet about a challenge", result.Snippet);
    }

    [Fact]
    public async Task Fetch_extracts_readable_html_and_removes_scripts()
    {
        const string html = """
            <html><head><title>Example article</title></head><body>
            <p>Hello world</p><script>bad()</script>
            </body></html>
            """;
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        });
        var service = new WebHttpToolService(handler, dnsResolver: Resolve);

        var fetched = await service.FetchAsync("https://example.com/article", CancellationToken.None);

        Assert.Equal("Example article", fetched.Title);
        Assert.Contains("Hello world", fetched.Content);
        Assert.DoesNotContain("bad()", fetched.Content);
    }

    private static Task<IReadOnlyList<IPAddress>> Resolve(string host, CancellationToken cancellationToken)
    {
        var address = host.Contains("127.0.0.1", StringComparison.Ordinal)
            ? IPAddress.Parse("::ffff:127.0.0.1")
            : IPAddress.Parse("93.184.216.34");
        return Task.FromResult<IReadOnlyList<IPAddress>>([address]);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public int Calls { get; private set; }

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_respond(request));
        }
    }
}
