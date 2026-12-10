using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>
/// Resource identity for one project-bound code (script or shader) document. It
/// names the existing saved game project and the project-relative source file
/// inside it. It is an identity only: opening it still requires the project to
/// be in this profile's saved projects, and the project workspace still owns
/// path confinement, reading and conflict-safe saving.
/// </summary>
internal sealed record GamesCodeDocumentRoute(string ProjectIdentity, string RelativePath)
{
    internal const string Authority = "games";
    private const string CodeMarker = "code";
    private const int MaximumRelativePathLength = 4096;
    private const int SegmentLength = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] CodeExtensions = [".gd", ".cs", ".gdshader", ".shader", ".glsl"];

    /// <summary>The tab title owner-facing text; the actual file keeps its name.</summary>
    internal string Title => "Code · " + Path.GetFileName(RelativePath);

    internal static bool IsCodePath(string relativePath) => relativePath.Length > 0
        && !relativePath.Contains('\\', StringComparison.Ordinal)
        && CodeExtensions.Contains(Path.GetExtension(relativePath).ToLowerInvariant(), StringComparer.Ordinal);

    internal static AppContentAddress For(string projectRoot, string relativePath)
    {
        var identity = GamesLevelDocumentRoute.ProjectIdentityOf(projectRoot);
        var relative = ValidateRelativePath(relativePath);
        var encoded = Convert.ToBase64String(StrictUtf8.GetBytes(relative))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var builder = new StringBuilder("9to1://").Append(Authority).Append('/').Append(CodeMarker)
            .Append('/').Append(identity);
        for (var offset = 0; offset < encoded.Length; offset += SegmentLength)
            builder.Append('/').Append(encoded.AsSpan(offset, Math.Min(SegmentLength, encoded.Length - offset)));
        var address = AppContentAddress.Parse(builder.ToString());
        _ = Parse(address); // A caller never receives an address this route would refuse.
        return address;
    }

    internal static bool IsCodeAddress(AppContentAddress? address) => address is not null
        && address.Namespace == AppContentNamespace.NativeApp
        && string.Equals(address.Authority, Authority, StringComparison.Ordinal)
        && address.ResourceSegments.Count > 0
        && string.Equals(address.ResourceSegments[0], CodeMarker, StringComparison.Ordinal);

    internal static GamesCodeDocumentRoute Parse(AppContentAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace != AppContentNamespace.NativeApp
            || !string.Equals(address.Authority, Authority, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Select the registered native Games app.");
        var segments = address.ResourceSegments;
        if (segments.Count < 2 || !string.Equals(segments[0], CodeMarker, StringComparison.Ordinal))
            throw new FormatException("A code document requires its saved project identity and source path.");
        var identity = segments[1];
        if (identity.Length != 64 || !identity.All(Uri.IsHexDigit))
            throw new FormatException("A code document requires its saved project identity.");
        if (segments.Count == 2) throw new FormatException("A code document requires its project-relative source path.");
        var encoded = string.Concat(segments.Skip(2));
        string decoded;
        try
        {
            var padded = encoded.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            decoded = StrictUtf8.GetString(Convert.FromBase64String(padded));
        }
        catch (Exception error) when (error is FormatException or ArgumentException or DecoderFallbackException)
        { throw new FormatException("A code document path is not a well-formed project-relative source path."); }
        return new(identity, ValidateRelativePath(decoded));
    }

    private static string ValidateRelativePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.Length is 0 or > MaximumRelativePathLength
            || relativePath.Contains('\\') || relativePath.Contains('\0')
            || Path.IsPathRooted(relativePath) || relativePath.Any(char.IsControl))
            throw new FormatException("A code document requires a project-relative source path inside its project.");
        var parts = relativePath.Split('/');
        if (parts.Any(part => part is "" or "." or ".."))
            throw new FormatException("A code document path must stay inside its saved game project.");
        if (!IsCodePath(relativePath))
            throw new FormatException("A code document opens an editable project script or shader, not an arbitrary project file.");
        return string.Join('/', parts);
    }
}
