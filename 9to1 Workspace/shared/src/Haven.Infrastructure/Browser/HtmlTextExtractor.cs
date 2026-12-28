using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Haven.Infrastructure;

/// <summary>Bounded, non-executable HTML-to-text extraction for public web retrieval.</summary>
internal static class HtmlTextExtractor
{
    private const int MaximumTextCharacters = 1_000_000;

    public static (string Title, string Content) Extract(byte[] bytes)
    {
        var html = Encoding.UTF8.GetString(bytes);
        var titleMatch = Regex.Match(html, "<title\\b[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : string.Empty;

        var cleaned = Regex.Replace(html, "(?is)<(script|style|noscript|svg|template)\\b.*?</\\1>", " ");
        cleaned = Regex.Replace(cleaned, "(?s)<!--.*?-->", " ");
        cleaned = Regex.Replace(cleaned, "<[^>]+>", " ");
        var text = WebUtility.HtmlDecode(cleaned);
        text = Regex.Replace(text, "\\s+", " ").Trim();
        if (text.Length > MaximumTextCharacters) text = text[..MaximumTextCharacters];
        return (title, text);
    }
}
