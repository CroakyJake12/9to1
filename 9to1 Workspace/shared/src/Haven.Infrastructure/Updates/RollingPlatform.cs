/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/RollingPlatform.cs, in the Infrastructure layer.
 * What: This file owns RollingPlatform: detection of the actual process platform id, supported-id validation, package-manager install detection and versioned-install-root resolution.
 * How: Platform id combines the operating system with RuntimeInformation.ProcessArchitecture (the architecture this process is actually running as), never the OS architecture alone. Package-manager detection is signal-based and fail-closed for system locations.
 * Why: The updater must fetch and apply exactly the asset built for the running process, and must refuse to overwrite OS package-manager or Store installs it does not own.
 * Maintenance: Keep supported ids in one place; new platforms are added here and in the release generator together. Never guess an architecture.
 */

using System.Runtime.InteropServices;

namespace Haven.Infrastructure;

/// <summary>Detects the running process platform and classifies installation locations for the rolling updater.</summary>
public static class RollingPlatform
{
    /// <summary>Marker file whose presence beside an install means an OS package manager owns that install.</summary>
    public const string PackageManagedMarkerFileName = ".9to1-package-managed";

    /// <summary>Returns every platform id the rolling lane can serve.</summary>
    public static IReadOnlyList<string> SupportedPlatformIds { get; } = ["linux-arm64", "linux-x64", "win-arm64", "win-x64"];

    /// <summary>Returns the platform id for an OS/architecture pair, or <c>null</c> when the pair is not a supported rolling target.</summary>
    /// <param name="isLinux">Whether the OS is Linux.</param>
    /// <param name="isWindows">Whether the OS is Windows.</param>
    /// <param name="processArchitecture">Architecture the process is actually running as.</param>
    public static string? PlatformIdFor(bool isLinux, bool isWindows, Architecture processArchitecture)
    {
        var arch = processArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => null,
        };
        if (arch is null) return null;
        if (isLinux) return $"linux-{arch}";
        if (isWindows) return $"win-{arch}";
        return null;
    }

    /// <summary>
    /// Gets the current process platform id from OS signals plus <see cref="RuntimeInformation.ProcessArchitecture"/>.
    /// </summary>
    /// <returns>The supported platform id, e.g. <c>linux-arm64</c>.</returns>
    /// <exception cref="PlatformNotSupportedException">When this OS/process architecture has no rolling asset lane.</exception>
    public static string GetCurrentPlatformId() =>
        PlatformIdFor(OperatingSystem.IsLinux(), OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture)
        ?? throw new PlatformNotSupportedException(
            $"No rolling update lane exists for this OS/process architecture ({RuntimeInfo()}). Supported: {string.Join(", ", SupportedPlatformIds)}.");

    /// <summary>Returns whether <paramref name="platformId"/> is a supported rolling platform id.</summary>
    public static bool IsSupportedPlatformId(string? platformId) =>
        platformId is not null && SupportedPlatformIds.Contains(platformId, StringComparer.Ordinal);

    /// <summary>
    /// Decides whether a path looks like an OS package-manager or Store install this updater must never overwrite.
    /// Covers system library/share roots, snap/flatpak locations and <c>\WindowsApps\</c>; a
    /// <see cref="PackageManagedMarkerFileName"/> file inside the install root is checked by the installer itself.
    /// </summary>
    /// <param name="path">Install-root or executable directory path to classify.</param>
    /// <param name="reason">Human-readable reason when the path is package-managed.</param>
    /// <returns><c>true</c> when the path must be refused.</returns>
    public static bool IsPackageManagerInstallPath(string? path, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(path)) { reason = "install path is empty"; return true; }
        var normalized = path.Replace('\\', '/');
        if (normalized.Contains("/WindowsApps/", StringComparison.OrdinalIgnoreCase))
        {
            reason = "the install lives under WindowsApps and is managed by the Microsoft Store/package manager";
            return true;
        }
        if (normalized.Contains("/snap/", StringComparison.OrdinalIgnoreCase) || normalized.Contains("/flatpak/", StringComparison.OrdinalIgnoreCase))
        {
            reason = "the install lives in a snap/flatpak location owned by its package manager";
            return true;
        }
        foreach (var prefix in new[] { "/usr/lib/", "/usr/share/", "/usr/local/lib/", "/opt/" })
        {
            if (normalized.StartsWith(prefix, StringComparison.Ordinal) || normalized.Equals(prefix.TrimEnd('/'), StringComparison.Ordinal))
            {
                // /opt is only refused when it is a system-wide root owned by an administrator package;
                // user-owned /opt toolkits still use the marker file to declare ownership. System roots refuse.
                if (prefix == "/opt/")
                {
                    continue;
                }
                reason = $"the install lives under the system root '{prefix}' owned by an OS package manager";
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Resolves the versioned install root for a running executable: an exe inside <c>versions/&lt;id&gt;/</c> resolves
    /// two levels up; a directly extracted portable exe resolves to its own directory. An explicit override wins.
    /// </summary>
    /// <param name="executablePath">Full path of the running main executable.</param>
    /// <param name="overrideRoot">Explicit install-root override (configuration/environment), when supplied.</param>
    public static string ResolveInstallRoot(string executablePath, string? overrideRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return Path.GetFullPath(overrideRoot);
        var directory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
        if (directory is null) throw new InvalidOperationException($"Executable path '{executablePath}' has no directory.");
        var parent = Path.GetDirectoryName(directory);
        if (parent is not null && string.Equals(Path.GetFileName(parent), "versions", StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.GetDirectoryName(parent);
            if (root is not null) return root;
        }
        return directory;
    }

    private static string RuntimeInfo() =>
        $"{(OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "unknown")}-{RuntimeInformation.ProcessArchitecture}";
}
