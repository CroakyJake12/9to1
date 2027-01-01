using System.Text;
using Haven.Application.Games;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>Only encodes the document identity. The profile and store authorise each read and write.</summary>
internal static class GamesDocumentAddress
{
    private const int SegmentLength = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static bool Is(AppContentAddress? address, string marker) =>
        address is { Namespace: AppContentNamespace.NativeApp, Authority: "games", ResourceSegments.Count: > 0 }
        && address.ResourceSegments[0] == marker;

    private static string Encode(string path) =>
        Convert.ToBase64String(StrictUtf8.GetBytes(path)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static AppContentAddress Create(string root, string relative, string marker, Func<string, bool> accepts)
    {
        if (!accepts(relative)) throw new FormatException("Choose a supported file inside this game project.");
        var builder = new StringBuilder("9to1://games/").Append(marker).Append('/')
            .Append(GamesLevelDocumentRoute.ProjectIdentityOf(root));
        var encoded = Encode(relative);
        for (var offset = 0; offset < encoded.Length; offset += SegmentLength)
            builder.Append('/').Append(encoded.AsSpan(offset, Math.Min(SegmentLength, encoded.Length - offset)));
        var address = AppContentAddress.Parse(builder.ToString());
        _ = Parse(address, marker, accepts);
        return address;
    }

    internal static (string Project, string Relative) Parse(AppContentAddress address, string marker, Func<string, bool> accepts)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != "games")
            throw new UnauthorizedAccessException("Select the registered native Games app.");
        var segments = address.ResourceSegments;
        if (!Is(address, marker) || segments.Count < 3 || segments[1].Length != 64 ||
            segments[1].Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new FormatException("Choose a document from a saved game.");
        for (var index = 2; index < segments.Count; index++)
            if (segments[index].Length is 0 or > SegmentLength || index < segments.Count - 1 && segments[index].Length != SegmentLength)
                throw new FormatException("Choose the original document address.");
        var encoded = string.Concat(segments.Skip(2));
        string path;
        try
        {
            var padded = encoded.Replace('-', '+').Replace('_', '/');
            path = StrictUtf8.GetString(Convert.FromBase64String(padded.PadRight((padded.Length + 3) / 4 * 4, '=')));
        }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            throw new FormatException("The game document address is invalid.", error);
        }
        if (!accepts(path) || Encode(path) != encoded)
            throw new FormatException("Choose a supported document inside the saved game project.");
        return (segments[1], path);
    }

    internal static bool Matches(string path, string directory, params ReadOnlySpan<string> extensions) =>
        GamesCanonicalFormat.IsProjectRelativePath(path) && path.StartsWith(directory, StringComparison.Ordinal) &&
        extensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
