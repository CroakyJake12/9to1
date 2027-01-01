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
    private const string Marker = "level";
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

    internal static bool IsLevelPath(string path) =>
        GamesDocumentAddress.Matches(path, "scenes/", Haven.Application.Games.GamesCanonicalFormat.SceneExtension);

    internal static AppContentAddress For(string projectRoot, string relativePath) =>
        GamesDocumentAddress.Create(projectRoot, relativePath, Marker, IsLevelPath);

    internal static bool IsLevelAddress(AppContentAddress? address) => GamesDocumentAddress.Is(address, Marker);

    internal static GamesLevelDocumentRoute Parse(AppContentAddress address)
    {
        var (identity, path) = GamesDocumentAddress.Parse(address, Marker, IsLevelPath);
        return new(identity, path);
    }
}
