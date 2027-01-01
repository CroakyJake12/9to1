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
    private const string Marker = "code";
    internal string Title => "Code · " + Path.GetFileName(RelativePath);

    internal static bool IsCodePath(string path) =>
        GamesDocumentAddress.Matches(path, "scripts/", ".cs", ".verse", ".ush", ".usf", ".shader", ".glsl");

    internal static AppContentAddress For(string projectRoot, string relativePath) =>
        GamesDocumentAddress.Create(projectRoot, relativePath, Marker, IsCodePath);

    internal static bool IsCodeAddress(AppContentAddress? address) => GamesDocumentAddress.Is(address, Marker);

    internal static GamesCodeDocumentRoute Parse(AppContentAddress address)
    {
        var (identity, path) = GamesDocumentAddress.Parse(address, Marker, IsCodePath);
        return new(identity, path);
    }
}
