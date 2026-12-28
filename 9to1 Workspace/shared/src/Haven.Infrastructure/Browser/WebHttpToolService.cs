using System.Net;
using System.Net.Sockets;
using System.Text;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Default public-web transport. It performs no authenticated browsing and no writes. Every direct
/// request and redirect is restricted to public HTTP/HTTPS destinations; downloads are bounded.
/// </summary>
public sealed class WebHttpToolService : IWebToolService
{
    public const int MaximumDownloadBytes = 4 * 1024 * 1024;
    private const int MaximumRedirects = 5;

    private readonly HttpClient _http;
    private readonly IWebSearchProvider _search;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolve;

    public WebHttpToolService(
        HttpMessageHandler? handler = null,
        IWebSearchProvider? searchProvider = null,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? dnsResolver = null)
    {
        _resolve = dnsResolver ?? DefaultResolve;
        _http = new HttpClient(handler ?? CreateProductionHandler(_resolve), disposeHandler: true);
        _http.Timeout = TimeSpan.FromSeconds(25);
        _search = searchProvider ?? new DuckDuckGoWebSearchProvider(_http, _resolve);
    }

    public Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query, int maximumResults, CancellationToken cancellationToken) =>
        _search.SearchAsync(query, maximumResults, cancellationToken);

    public async Task<WebFetchResult> FetchAsync(string url, CancellationToken cancellationToken)
    {
        var current = await ValidatePublicDestinationAsync(url, _resolve, cancellationToken).ConfigureAwait(false);
        for (var redirect = 0; redirect <= MaximumRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("9to1-WebTool/1.0");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location
                    ?? throw new InvalidOperationException("The web destination returned a redirect without a location.");
                current = await ValidatePublicDestinationAsync(new Uri(current, location).ToString(), _resolve, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"The web destination returned HTTP {(int)response.StatusCode}.");
            return await ReadDocumentAsync(response, current, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The web destination exceeded the bounded redirect limit.");
    }

    internal static async Task<Uri> ValidatePublicDestinationAsync(
        string url,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048 ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("Web fetch supports only absolute public HTTP or HTTPS URLs without embedded credentials.");
        var safeHost = uri.DnsSafeHost;
        if (safeHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            safeHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            safeHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            safeHost.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Web fetch is restricted to public network destinations.");

        var addresses = await resolve(safeHost, cancellationToken).ConfigureAwait(false);
        if (addresses.Count == 0 || addresses.Any(IsNonPublicAddress))
            throw new InvalidOperationException("Web fetch is restricted to public network destinations; a local or private address was refused.");
        return uri;
    }

    private static async Task<IReadOnlyList<IPAddress>> DefaultResolve(string host, CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

    /// <summary>Enforces the public-destination rule at the actual socket connection, not only before
    /// SendAsync, so redirects and DNS changes cannot bypass the SSRF boundary.</summary>
    private static HttpMessageHandler CreateProductionHandler(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await resolve(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
                var address = addresses.FirstOrDefault(candidate => !IsNonPublicAddress(candidate))
                    ?? throw new InvalidOperationException("Web fetch is restricted to public network destinations; a local or private address was refused.");
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
                return new NetworkStream(socket, ownsSocket: true);
            }
        };
        return handler;
    }

    private static bool IsNonPublicAddress(IPAddress address)
    {
        // IPv4-mapped IPv6 forms such as ::ffff:127.0.0.1 must be evaluated as IPv4 before any
        // loopback/private-range check, otherwise they can bypass the SSRF boundary.
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6LinkLocal || address.IsIPv6Multicast)
            return true;
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (bytes[0] == 0 || bytes[0] == 10 || bytes[0] == 127 || bytes[0] >= 224) return true;
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // carrier-grade NAT
            if (bytes[0] == 169 && bytes[1] == 254) return true; // link-local
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            return false;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if ((bytes[0] & 0xFE) == 0xFC) return true; // fc00::/7 unique local
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true; // fe80::/10
            if (bytes[0] == 0xFF) return true;
        }
        return false;
    }

    private static async Task<WebFetchResult> ReadDocumentAsync(
        HttpResponseMessage response, Uri current, CancellationToken cancellationToken)
    {
        var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (response.Content.Headers.ContentLength is > MaximumDownloadBytes)
            throw new InvalidOperationException("The web document exceeds the bounded download size.");

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > MaximumDownloadBytes)
                throw new InvalidOperationException("The web document exceeds the bounded download size.");
            memory.Write(buffer, 0, read);
        }
        var bytes = memory.ToArray();
        var isPdf = contentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
            bytes.Length >= 5 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";
        if (isPdf)
        {
            var text = PdfTextExtractor.Extract(bytes);
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("The PDF contains no extractable readable text in this build.");
            return new WebFetchResult(current.ToString(), "PDF document", contentType, text);
        }

        var looksHtml = contentType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
            bytes.Length >= 15 && Encoding.ASCII.GetString(bytes, 0, Math.Min(15, bytes.Length)).Contains("<html", StringComparison.OrdinalIgnoreCase);
        if (looksHtml)
        {
            var (title, text) = HtmlTextExtractor.Extract(bytes);
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("No readable text was extracted from the web page.");
            return new WebFetchResult(current.ToString(), string.IsNullOrWhiteSpace(title) ? current.Host : title, contentType, text);
        }

        var plain = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(plain))
            throw new InvalidOperationException("The retrieved document is empty or has an unsupported encoding.");
        return new WebFetchResult(current.ToString(), current.Host, contentType, plain);
    }
}
