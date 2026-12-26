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
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return ForView(text, app, "recent");
    }

    public static AppContentAddress ForView(string? text, string? app, string view)
    {
        if (view is not ("recent" or "favourites" or "shared"))
            throw new ArgumentException("Choose a Library view.", nameof(view));
        if (app is not (null or "files" or "boards" or "write" or "present" or "spaces" or "data"))
            throw new ArgumentException("Choose a registered Library app.", nameof(app));
        const string root = "browse://home/library";
        var path = root + "/" + (view == "recent" ? "search" : view) + "/" + (app ?? "all");
        if (string.IsNullOrWhiteSpace(text))
            return AppContentAddress.Parse(view == "recent" && app is null ? root : path);
        text = text.Trim();
        if (text.Length > 256 || text.Any(char.IsControl))
            throw new ArgumentException("Use a search of at most 256 characters without control characters.", nameof(text));
        var encoded = Convert.ToBase64String(new UTF8Encoding(false, true).GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (encoded.Length > 512) encoded = encoded[..512] + "/" + encoded[512..];
        return AppContentAddress.Parse(path + "/" + encoded);
    }

    public static bool TryParse(AppContentAddress address, out string text, out bool filesOnly)
    {
        var valid = TryParseForApp(address, out text, out var app);
        filesOnly = valid && app == "files";
        return valid;
    }

    public static bool TryParseForApp(AppContentAddress address, out string text, out string? app) =>
        TryParseView(address, out text, out app, out _) && text.Length != 0;

    public static bool TryParseView(AppContentAddress address, out string text, out string? app, out string view)
    {
        text = string.Empty; app = null; view = "recent";
        var parts = address.ResourceSegments;
        if (address.Namespace != AppContentNamespace.Browse || address.Authority != "home" ||
            parts.Count is not (3 or 4 or 5) || parts[0] != "library" ||
            parts[1] is not ("search" or "favourites" or "shared")) return false;
        try
        {
            var encoded = string.Concat(parts.Skip(3)).Replace('-', '+').Replace('_', '/');
            var decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
            var owner = parts[2] == "all" ? null : parts[2];
            var tab = parts[1] == "search" ? "recent" : parts[1];
            if (ForView(decoded, owner, tab) != address) return false;
            text = decoded; app = owner; view = tab; return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        { return false; }
    }
}
