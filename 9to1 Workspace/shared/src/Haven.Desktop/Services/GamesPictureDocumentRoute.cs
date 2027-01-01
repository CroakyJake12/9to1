using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>
/// Resource identity for one project-bound picture document. It names the saved
/// game project and the project-relative image inside it. It is an identity
/// only: opening it still requires the project to be in this profile's saved
/// projects, and the project workspace still owns path confinement, reading and
/// decoding. Only formats the picture view can actually decode are admitted,
/// so a document tab never claims a preview it cannot render.
/// </summary>
internal sealed record GamesPictureDocumentRoute(string ProjectIdentity, string RelativePath)
{
    private const string Marker = "picture";
    internal string Title => "Picture · " + Path.GetFileName(RelativePath);

    internal static bool IsPicturePath(string path) =>
        GamesDocumentAddress.Matches(path, "assets/", ".png", ".jpg", ".jpeg", ".webp");

    internal static AppContentAddress For(string projectRoot, string relativePath) =>
        GamesDocumentAddress.Create(projectRoot, relativePath, Marker, IsPicturePath);

    internal static bool IsPictureAddress(AppContentAddress? address) => GamesDocumentAddress.Is(address, Marker);

    internal static GamesPictureDocumentRoute Parse(AppContentAddress address)
    {
        var (identity, path) = GamesDocumentAddress.Parse(address, Marker, IsPicturePath);
        return new(identity, path);
    }
}
