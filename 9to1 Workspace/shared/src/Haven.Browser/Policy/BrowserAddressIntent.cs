namespace Haven.Browser;

/// <summary>Deterministic editing hints. Never resolves the host or performs navigation.</summary>
public static class BrowserAddressIntent
{
    public static bool HasWebPrefix(string text)
    {
        var value = text.AsSpan().TrimStart();
        return value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
    }

    public static bool LooksLikeSite(string text)
    {
        var value = text.Trim();
        if (value.Length is < 4 or > 8192 || value.Contains("://", StringComparison.Ordinal) ||
            value.Contains('\\') || value.Any(char.IsWhiteSpace) || value.Any(char.IsControl)) return false;
        if (!Uri.TryCreate("https://" + value, UriKind.Absolute, out var address)
            || !string.IsNullOrEmpty(address.UserInfo) || address.HostNameType != UriHostNameType.Dns)
            return false;

        string host;
        try { host = address.IdnHost.TrimEnd('.'); }
        catch (UriFormatException) { return false; }
        var labels = host.Split('.');
        if (host.Length > 253 || labels.Length < 2 ||
            labels.Any(label => label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-' ||
                label.Any(c => c != '-' && !char.IsAsciiLetterOrDigit(c)))) return false;

        // Do not take over Tab for common file searches. A matching hint
        // still requires an explicit choice before leaving Files.
        var suffix = labels[^1].ToLowerInvariant();
        if (suffix is "pdf" or "doc" or "docx" or "ppt" or "pptx" or "xls" or "xlsx" or "odt" or "ods" or "odp"
            or "jpg" or "jpeg" or "png" or "webp" or "gif" or "svg" or "bmp" or "tiff" or "avif" or "ico"
            or "txt" or "rtf" or "md" or "csv" or "tsv" or "json" or "xml" or "yaml" or "yml" or "zip" or "tar"
            or "gz" or "rar" or "cs" or "js" or "ts" or "py" or "rs" or "cpp" or "hpp" or "css" or "html"
            or "exe" or "dll" or "log" or "sql" or "wav" or "ogg" or "flac" or "mov" or "mkv" or "webm"
            or "cui" or "scene" or "ttf" or "otf") return false;
        return suffix.Length >= 2 && (suffix.All(char.IsAsciiLetter) || suffix.StartsWith("xn--", StringComparison.Ordinal));
    }
}
