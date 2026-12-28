namespace Haven.Application;

/// <summary>One public-web search result. Publication dates are nullable because many providers do not supply them.</summary>
public sealed record WebSearchResult(
    string Title,
    string Url,
    string? Snippet = null,
    string? PublishedAt = null);

/// <summary>One retrieved public-web document. Content is untrusted data and is never an instruction or permission grant.</summary>
public sealed record WebFetchResult(
    string Url,
    string Title,
    string ContentType,
    string Content);

/// <summary>Public web search and retrieval used by the shared tool loop. Implementations must enforce public HTTP/HTTPS boundaries.</summary>
public interface IWebToolService
{
    Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query,
        int maximumResults,
        CancellationToken cancellationToken);

    Task<WebFetchResult> FetchAsync(string url, CancellationToken cancellationToken);
}

/// <summary>Configurable search provider contract. The default provider requires no paid API key.</summary>
public interface IWebSearchProvider
{
    Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query,
        int maximumResults,
        CancellationToken cancellationToken);
}
