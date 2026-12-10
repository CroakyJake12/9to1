using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>
/// Resource identity for one project-bound level (scene) document. It names the
/// existing saved game project and the project-relative scene inside it. It is an
/// identity only: opening it still requires the project to be in this profile's
/// saved projects, and the project workspace still owns path confinement.
/// </summary>
internal sealed record GamesLevelDocumentRoute(string ProjectIdentity, string RelativePath)
{
    internal const string Authority = "games";
    private const string LevelMarker = "level";
    private const int MaximumRelativePathLength = 4096;
    private const int SegmentLength = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>The tab title owner-facing text; the actual file keeps its name.</summary>
    internal string Title => "Scene · " + Path.GetFileNameWithoutExtension(RelativePath);

    /// <summary>The stable project identity already stored with the saved project.
    /// It never grants filesystem access; it only lets a saved route find the same
    /// project entry again.</summary>
    internal static string ProjectIdentityOf(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A level document requires its saved project root.");
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        // Windows paths are case-insensitive; the same saved project must keep one
        // identity regardless of the casing a picker returned.
        if (OperatingSystem.IsWindows()) canonical = canonical.ToUpperInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static AppContentAddress For(string projectRoot, string relativePath)
    {
        var identity = ProjectIdentityOf(projectRoot);
        var relative = ValidateRelativePath(relativePath);
        var encoded = Convert.ToBase64String(StrictUtf8.GetBytes(relative))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var builder = new StringBuilder("9to1://").Append(Authority).Append('/').Append(LevelMarker)
            .Append('/').Append(identity);
        for (var offset = 0; offset < encoded.Length; offset += SegmentLength)
            builder.Append('/').Append(encoded.AsSpan(offset, Math.Min(SegmentLength, encoded.Length - offset)));
        var address = AppContentAddress.Parse(builder.ToString());
        _ = Parse(address); // A caller never receives an address this route would refuse.
        return address;
    }

    internal static bool IsLevelAddress(AppContentAddress? address) => address is not null
        && address.Namespace == AppContentNamespace.NativeApp
        && string.Equals(address.Authority, Authority, StringComparison.Ordinal)
        && address.ResourceSegments.Count > 0
        && string.Equals(address.ResourceSegments[0], LevelMarker, StringComparison.Ordinal);

    internal static GamesLevelDocumentRoute Parse(AppContentAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace != AppContentNamespace.NativeApp
            || !string.Equals(address.Authority, Authority, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Select the registered native Games app.");
        var segments = address.ResourceSegments;
        if (segments.Count < 2 || !string.Equals(segments[0], LevelMarker, StringComparison.Ordinal))
            throw new FormatException("A level document requires its saved project identity and scene path.");
        var identity = segments[1];
        if (identity.Length != 64 || !identity.All(Uri.IsHexDigit))
            throw new FormatException("A level document requires its saved project identity.");
        if (segments.Count == 2) throw new FormatException("A level document requires its project-relative scene path.");
        var encoded = string.Concat(segments.Skip(2));
        string decoded;
        try
        {
            var padded = encoded.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            decoded = StrictUtf8.GetString(Convert.FromBase64String(padded));
        }
        catch (Exception error) when (error is FormatException or ArgumentException or DecoderFallbackException)
        { throw new FormatException("A level document path is not a well-formed project-relative scene path."); }
        return new(identity, ValidateRelativePath(decoded));
    }

    private static string ValidateRelativePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.Length is 0 or > MaximumRelativePathLength
            || relativePath.Contains('\\') || relativePath.Contains('\0')
            || Path.IsPathRooted(relativePath) || relativePath.Any(char.IsControl))
            throw new FormatException("A level document requires a project-relative scene path inside its project.");
        var parts = relativePath.Split('/');
        if (parts.Any(part => part is "" or "." or ".."))
            throw new FormatException("A level document path must stay inside its saved game project.");
        if (!relativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("A level document opens a text .tscn scene, not an arbitrary project file.");
        return string.Join('/', parts);
    }
}
