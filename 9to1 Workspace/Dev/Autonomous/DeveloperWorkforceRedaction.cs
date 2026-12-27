using System.Text.RegularExpressions;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>Conservative filter for common credential shapes in local briefs and draft values.</summary>
public static class DeveloperWorkforceRedaction
{
    private static readonly Regex PrivateKeyBlock = new(
        @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----.*?-----END [A-Z0-9 ]*PRIVATE KEY-----",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static readonly Regex BearerToken = new(
        @"\bBearer\s+[A-Za-z0-9._~+/=-]{8,}",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static readonly Regex KeyValueSecret = new(
        @"(?<name>\b(?:password|passwd|passphrase|secret|token|api[_-]?key|apikey|access[_-]?key|client[_-]?secret|private[_-]?key|refresh[_-]?token|session[_-]?token)\b)\s*(?<sep>[:=])\s*(?<value>""[^""\r\n]*""|'[^'\r\n]*'|[^\s,;]+)",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static readonly Regex CredentialUrl = new(
        @"(?<prefix>https?://[^/\s:@]+:)(?<password>[^@\s/]+)(?<suffix>@)",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static readonly Regex TokenPrefix = new(
        @"\b(?:sk-(?:proj-)?[A-Za-z0-9_-]{8,}|gh[pousr]_[A-Za-z0-9]{8,}|github_pat_[A-Za-z0-9_]{10,}|xox[abprs]-[A-Za-z0-9-]{8,}|AKIA[0-9A-Z]{12,}|AIza[0-9A-Za-z_-]{20,}|hf_[A-Za-z0-9]{10,})\b",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    public static bool ContainsSecret(string text)
    {
        try
        {
            return PrivateKeyBlock.IsMatch(text) || BearerToken.IsMatch(text) || KeyValueSecret.IsMatch(text) ||
                CredentialUrl.IsMatch(text) || TokenPrefix.IsMatch(text);
        }
        catch (RegexMatchTimeoutException) { return true; }
    }
}
