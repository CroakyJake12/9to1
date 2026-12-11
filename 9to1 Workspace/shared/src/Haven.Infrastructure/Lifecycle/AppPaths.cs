/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/AppPaths.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns AppPaths. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Represents app paths and keeps its related state and behavior together.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    /// <summary>The per-user configuration root. On Unix, .NET returns an empty
    /// ApplicationData path when ~/.config does not exist yet (first use on a fresh
    /// account or profile); fall back to the profile's .config root so derived paths
    /// stay absolute and first use provisions them instead of colliding with a
    /// relative "Haven" path under the working directory.</summary>
    public static string ResolveApplicationDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData)) return appData;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? Path.GetFullPath(".config") : Path.Combine(profile, ".config");
    }

    /// <summary>The per-user local-data root, with the same fresh-profile fallback as
    /// <see cref="ResolveApplicationDataDirectory"/>: .NET returns an empty
    /// LocalApplicationData path on Unix when ~/.local/share does not exist yet.</summary>
    public static string ResolveLocalApplicationDataDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local)) return local;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var relative = OperatingSystem.IsWindows() ? Path.Combine("AppData", "Local")
            : OperatingSystem.IsMacOS() ? Path.Combine("Library", "Application Support")
            : Path.Combine(".local", "share");
        return string.IsNullOrWhiteSpace(profile) ? Path.GetFullPath(relative) : Path.Combine(profile, relative);
    }

    public AppPaths()
    {
        var custom = Environment.GetEnvironmentVariable("HAVEN_DATA_DIR");
        var appData = ResolveApplicationDataDirectory();
        DataDirectory = string.IsNullOrWhiteSpace(custom) ? Path.Combine(appData, "Haven") : Path.GetFullPath(custom);
        DatabasePath = Path.Combine(DataDirectory, "haven.db");
        BrowserProfileDirectory = Path.Combine(DataDirectory, "BrowserProfile");
        AttachmentsDirectory = Path.Combine(DataDirectory, "Attachments");
        LogsDirectory = Path.Combine(DataDirectory, "Logs");
        LegacyStatePath = Path.Combine(appData, "LocalCode", "state.json");

        CreateApplicationDirectory(DataDirectory);
        CreateApplicationDirectory(BrowserProfileDirectory);
        CreateApplicationDirectory(AttachmentsDirectory);
        CreateApplicationDirectory(LogsDirectory);
    }

    private static void CreateApplicationDirectory(string path)
    {
        // Linux credential custody requires a private application root. The creation
        // mode applies only to new directories; existing permissions are never rewritten.
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(path);
    }

    /// <summary>
    /// Gets or updates data directory, the bindable or domain state represented by this property.
    /// </summary>
    public string DataDirectory { get; }
    /// <summary>
    /// Gets or updates database path, the bindable or domain state represented by this property.
    /// </summary>
    public string DatabasePath { get; }
    /// <summary>
    /// Gets or updates browser profile directory, the bindable or domain state represented by this property.
    /// </summary>
    public string BrowserProfileDirectory { get; }
    /// <summary>
    /// Gets or updates attachments directory, the bindable or domain state represented by this property.
    /// </summary>
    public string AttachmentsDirectory { get; }
    /// <summary>
    /// Gets or updates logs directory, the bindable or domain state represented by this property.
    /// </summary>
    public string LogsDirectory { get; }
    /// <summary>
    /// Gets or updates legacy state path, the bindable or domain state represented by this property.
    /// </summary>
    public string LegacyStatePath { get; }
}
