/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/RollingUpdateProbe.cs, in the Infrastructure layer.
 * What: This file owns RollingUpdateProbe: the --9to1-update-probe startup argument the separate updater uses to prove a swapped build actually runs and is the version it claims to be.
 * How: Program.Main calls TryRun before any GUI/bootstrap work; a match prints one 9TO1-PROBE version=… build=… revision=… platform=… line and exits 0. The installer requires exit 0 plus an exact version/build match.
 * Why: A flipped pointer to a corrupt or wrong build must be detected by executing it, not by trusting file presence; rollback depends on this honest signal.
 * Maintenance: Keep the probe argument and line format stable; the installer, fixture apps and release generator all depend on it. Build number comes from the informational version suffix ("x.y.z+N") or the 9to1.BuildNumber assembly metadata.
 */

using System.Reflection;
using System.Runtime.InteropServices;

namespace Haven.Infrastructure;

/// <summary>Implements the <c>--9to1-update-probe</c> startup probe used by the rolling updater.</summary>
public static class RollingUpdateProbe
{
    /// <summary>Argument that requests probe mode instead of a GUI launch.</summary>
    public const string Argument = "--9to1-update-probe";

    /// <summary>Prefix of the single probe output line.</summary>
    public const string LinePrefix = "9TO1-PROBE";

    /// <summary>Returns whether the argument list requests a probe run.</summary>
    public static bool IsProbeInvocation(string[] args) =>
        args is not null && args.Length > 0 && string.Equals(args[0], Argument, StringComparison.Ordinal);

    /// <summary>Handles a probe invocation for the current process: prints the probe line to <paramref name="output"/>.</summary>
    /// <param name="args">Process arguments.</param>
    /// <param name="output">Destination for the probe line (Console.Out in production).</param>
    /// <returns><c>true</c> when probe mode handled the invocation (caller must exit without starting the GUI).</returns>
    public static bool TryRun(string[] args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!IsProbeInvocation(args)) return false;
        var (version, build, revision) = CurrentBuildInfo();
        output.WriteLine(FormatLine(version, build, revision, RollingPlatform.PlatformIdFor(
            OperatingSystem.IsLinux(), OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture) ?? "unsupported"));
        output.Flush();
        return true;
    }

    /// <summary>Formats the probe line.</summary>
    public static string FormatLine(string version, long build, string revision, string platform) =>
        $"{LinePrefix} version={version} build={build} revision={revision} platform={platform}";

    /// <summary>Returns whether probe output proves exactly this version and build.</summary>
    /// <param name="output">Captured stdout of the probed process.</param>
    /// <param name="expectedVersion">Expected product version.</param>
    /// <param name="expectedBuild">Expected build number.</param>
    public static bool OutputMatches(string? output, string expectedVersion, long expectedBuild)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(LinePrefix, StringComparison.Ordinal)) continue;
            var version = ValueAfter(trimmed, "version=");
            var buildText = ValueAfter(trimmed, "build=");
            return string.Equals(version, expectedVersion, StringComparison.Ordinal)
                && long.TryParse(buildText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var build)
                && build == expectedBuild;
        }
        return false;
    }

    /// <summary>Reads the running build identity from the entry assembly: informational version, optional <c>+build</c> suffix/metadata, and optional revision metadata.</summary>
    public static (string Version, long Build, string Revision) CurrentBuildInfo()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(RollingUpdateProbe).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var version = informational;
        long build = 0;
        var plus = informational.IndexOf('+');
        if (plus >= 0)
        {
            version = informational[..plus];
            var suffix = informational[(plus + 1)..];
            // Suffix forms: "20261211.3" (date.build) or plain "3".
            var lastDot = suffix.LastIndexOf('.');
            var buildPart = lastDot >= 0 ? suffix[(lastDot + 1)..] : suffix;
            long.TryParse(buildPart, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out build);
        }
        foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(metadata.Key, "9to1.BuildNumber", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(metadata.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                build = parsed;
            }
            if (string.Equals(metadata.Key, "9to1.SourceRevision", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(metadata.Value))
            {
                return (version, build, metadata.Value.Trim());
            }
        }
        var gitSha = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var revision = plus >= 0 ? informational[(plus + 1)..] : gitSha ?? version;
        return (version, build, revision);
    }

    private static string? ValueAfter(string line, string key)
    {
        var index = line.IndexOf(key, StringComparison.Ordinal);
        if (index < 0) return null;
        var start = index + key.Length;
        var end = line.IndexOf(' ', start);
        return end < 0 ? line[start..] : line[start..end];
    }
}
