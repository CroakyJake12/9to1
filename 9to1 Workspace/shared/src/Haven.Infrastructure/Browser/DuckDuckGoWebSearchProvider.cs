using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Default no-key public search provider. It parses bounded DuckDuckGo HTML results and never executes
/// links, scripts, or provider-supplied instructions.
/// </summary>
internal sealed class DuckDuckGoWebSearchProvider : IWebSearchProvider
{
    private const int MaximumResponseBytes = 2 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolve;

    public DuckDuckGoWebSearchProvider(
        HttpClient http,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve)
    {
        _http = http;
        _resolve = resolve;
    }

    public async Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query, int maximumResults, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("A search query is required.", nameof(query));
        maximumResults = Math.Clamp(maximumResults, 1, 10);
        var endpoint = "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query.Trim());
        await WebHttpToolService.ValidatePublicDestinationAsync(endpoint, _resolve, cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.UserAgent.ParseAdd("9to1-WebTool/1.0");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"The search provider returned HTTP {(int)response.StatusCode}.");
        var html = await ReadBoundedTextAsync(response, cancellationToken).ConfigureAwait(false);

        // Do not reject a response because ordinary article text happens to contain words such as
        // "challenge" or "anomaly". Parse actual result anchors; an empty parse is an empty result set.
        var results = new List<WebSearchResult>();
        foreach (Match anchor in Regex.Matches(html, "<a\\b[^>]*>.*?</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var tag = anchor.Value;
            if (!tag.Contains("result__a", StringComparison.OrdinalIgnoreCase)) continue;
            var hrefMatch = Regex.Match(tag, "href=[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
            if (!hrefMatch.Success) continue;
            var url = ResolveResultUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value));
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) continue;
            var title = CleanText(tag);
            var snippet = string.Empty;
            var following = html[(anchor.Index + anchor.Length)..];
            var snippetMatch = Regex.Match(following, "<a\\b[^>]*class=[\"'][^\"']*result__snippet[^\"']*[\"'][^>]*>.*?</a>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (snippetMatch.Success) snippet = CleanText(snippetMatch.Value);
            results.Add(new WebSearchResult(title, uri.ToString(), snippet, null));
            if (results.Count >= maximumResults) break;
        }
        return results;
    }

    private static string ResolveResultUrl(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal)) href = "https:" + href;
        const string marker = "uddg=";
        var markerIndex = href.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex >= 0)
        {
            var encoded = href[(markerIndex + marker.Length)..];
            var ampersand = encoded.IndexOf('&');
            if (ampersand >= 0) encoded = encoded[..ampersand];
            href = WebUtility.UrlDecode(encoded);
        }
        return href;
    }

    private static string CleanText(string html)
    {
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        return Regex.Replace(text, "\\s+", " ").Trim();
    }

    private static async Task<string> ReadBoundedTextAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
            throw new InvalidOperationException("The search provider response exceeds the bounded size.");
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > MaximumResponseBytes)
                throw new InvalidOperationException("The search provider response exceeds the bounded size.");
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }
}
