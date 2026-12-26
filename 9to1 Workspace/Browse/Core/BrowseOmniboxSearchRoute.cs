using System.Text;
using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>Search presentation data only; the Home Library still authorizes every result.</summary>
public static class BrowseOmniboxSearchRoute
{
    public static AppContentAddress Create(string text, bool filesOnly) =>
        ForApp(text, filesOnly ? "files" : null);

    public static AppContentAddress ForApp(string text, string? app)
    {
        if (app is not (null or "files" or "boards" or "write" or "present" or "spaces" or "data"))
            throw new ArgumentException("Choose a registered Library app.", nameof(app));
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        text = text.Trim();
        if (text.Length > 256 || text.Any(char.IsControl))
            throw new ArgumentException("Use a search of at most 256 characters without control characters.", nameof(text));
        var encoded = Convert.ToBase64String(new UTF8Encoding(false, true).GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (encoded.Length > 512) encoded = encoded[..512] + "/" + encoded[512..];
        return AppContentAddress.Parse("browse://home/library/search/" + (app ?? "all") + "/" + encoded);
    }

    public static bool TryParse(AppContentAddress address, out string text, out bool filesOnly)
    {
        var valid = TryParseForApp(address, out text, out var app);
        filesOnly = app == "files";
        return valid;
    }

    public static bool TryParseForApp(AppContentAddress address, out string text, out string? app)
    {
        text = string.Empty; app = null;
        var parts = address.ResourceSegments;
        if (address.Namespace != AppContentNamespace.Browse || address.Authority != "home" || parts.Count is not (4 or 5) ||
            parts[0] != "library" || parts[1] != "search" || parts[2] is not ("all" or "files" or "boards" or "write" or "present" or "spaces" or "data")) return false;
        try
        {
            var encoded = string.Concat(parts.Skip(3)).Replace('-', '+').Replace('_', '/');
            var decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
            var owner = parts[2] == "all" ? null : parts[2];
            var canonical = ForApp(decoded, owner);
            if (canonical != address) return false;
            text = decoded; app = owner; return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        { return false; }
    }
}
