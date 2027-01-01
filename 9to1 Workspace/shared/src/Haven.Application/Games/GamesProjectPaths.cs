namespace Haven.Application.Games;

/// <summary>Shared path checks for canonical authoring and the managed component host.</summary>
public static class GamesProjectPaths
{
    // A regular leaf below a linked directory would still escape the project.
    // Check existing entries before following them, including dangling links.
    public static void DemandUnlinkedPath(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full) ?? throw new GamesCanonicalException("Choose a local project path.");
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new GamesCanonicalException("Games cannot use a linked file or project folder.");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }
}
