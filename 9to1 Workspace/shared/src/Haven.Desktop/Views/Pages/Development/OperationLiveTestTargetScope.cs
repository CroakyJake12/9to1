#if HAVEN_OPERATION_LIVE
namespace Haven.Desktop.Views.Pages.Development;

/// <summary>Only the exact isolated source seeded by the opt-in launcher may start the
/// in-process debug target. This is an additional restriction, not a Files admission.</summary>
internal static class OperationLiveTestTargetScope
{
    private static readonly string RelativeSource = Path.Combine(
        "9to1 Workspace", "Dev", "UI", "DeveloperLanding.cui");

    internal static bool Matches(string root, string? watchedSource)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(root) || watchedSource is null ||
            !Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(watchedSource)) return false;
        try
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (home is null || !Path.IsPathFullyQualified(home)) return false;
            home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
            var profile = Path.GetDirectoryName(home);
            var pilotBase = profile is null ? null : Path.GetDirectoryName(profile);
            if (profile is null || pilotBase is null || Path.GetFileName(home) != "home" ||
                Path.GetFileName(profile) != "profile" || Path.GetFileName(pilotBase) != "9to1-live-pilot" ||
                Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") != Path.Combine(profile, "config") ||
                Environment.GetEnvironmentVariable("XDG_DATA_HOME") != Path.Combine(profile, "data")) return false;

            var expectedProjectRoots = new[]
            {
                Path.Combine(home, "Documents", "9to1", "9to1-live-check"),
                Path.Combine(home, "9to1Files", "9to1-live-check"),
                Path.Combine(pilotBase, "files", "9to1-live-check"),
            };
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!expectedProjectRoots.Contains(normalizedRoot, StringComparer.Ordinal)) return false;
            var expected = Path.Combine(normalizedRoot, RelativeSource);
            if (expected != watchedSource) return false;
            for (string? path = expected; path is not null; path = Path.GetDirectoryName(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return File.Exists(expected);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
#endif
