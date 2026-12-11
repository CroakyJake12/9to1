/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/RollingUpdateLauncher.cs, in the Infrastructure layer.
 * What: This file owns RollingUpdateJob (the durable handoff file), RollingUpdateLaunchOptions and RollingUpdateLauncher, the in-app side that launches the separate updater process.
 * How: The launcher writes rolling-job.json atomically into updates/pending (package path, signed manifest, install root, PID to wait for, pinned-key path — never a token) and starts the detached Haven.Updater binary with --job. The updater re-verifies everything; the job is a request, not trust.
 * Why: The running app must exit cleanly before its binaries are swapped, and a relaunched app must be able to tell whether an apply is pending. A durable job file makes that handoff crash-safe and auditable.
 * Maintenance: Job fields are a cross-process contract with Haven.Updater; extend additively. Never write credentials into the job, logs or process arguments.
 */

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Durable rolling-update job consumed by the separate updater process. Contains no credential of any kind:
/// authenticity comes from the signed manifest verified against the pinned public key named by
/// <see cref="SigningPublicKeyPath"/> (or the key file bundled beside the updater).
/// </summary>
/// <param name="PackagePath">Full path to the staged verified zip.</param>
/// <param name="Manifest">Signed rolling manifest for exactly this package.</param>
/// <param name="InstallRoot">Versioned install root to swap.</param>
/// <param name="WaitForProcessId">PID the updater waits for before touching the install.</param>
/// <param name="SigningPublicKeyPath">Path to the pinned public-key PEM, or <c>null</c> to use the updater-bundled key.</param>
/// <param name="LaunchAfterApply">Whether the updater relaunches the app after settling.</param>
/// <param name="CreatedAtUtc">Job creation time.</param>
public sealed record RollingUpdateJob(
    string PackagePath,
    RollingReleaseManifest Manifest,
    string InstallRoot,
    int WaitForProcessId,
    string? SigningPublicKeyPath,
    bool LaunchAfterApply,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>File name of the job inside <c>updates/pending</c>.</summary>
    public const string FileName = "rolling-job.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Writes the job atomically (temp file plus move) so the updater never reads a torn file.</summary>
    public async Task WriteAtomicAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null) Directory.CreateDirectory(directory);
        var temp = path + $".tmp-{Guid.NewGuid():n}";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Reads a job previously written by <see cref="WriteAtomicAsync"/>.</summary>
    public static async Task<RollingUpdateJob> ReadAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<RollingUpdateJob>(json, JsonOptions)
            ?? throw new InvalidDataException($"Rolling update job '{path}' was empty.");
    }

    /// <summary>Returns the full pending-job path for a data directory (<c>{data}/updates/pending/rolling-job.json</c>).</summary>
    public static string PathForDataDirectory(string dataDirectory) =>
        Path.Combine(dataDirectory, "updates", "pending", FileName);
}

/// <summary>Configuration for <see cref="RollingUpdateLauncher"/>.</summary>
/// <param name="DataDirectory">App data directory whose <c>updates/pending</c> receives the job file.</param>
/// <param name="UpdaterExecutablePath">Full path of the separate <c>Haven.Updater</c> binary shipped with this install.</param>
/// <param name="InstallRoot">Versioned install root the updater must swap.</param>
/// <param name="SigningPublicKeyPath">Path to the pinned public-key PEM handed to the updater, or <c>null</c> for the updater-bundled key.</param>
/// <param name="LaunchAfterApply">Whether the updater relaunches the app.</param>
public sealed record RollingUpdateLaunchOptions(
    string DataDirectory,
    string UpdaterExecutablePath,
    string InstallRoot,
    string? SigningPublicKeyPath = null,
    bool LaunchAfterApply = true);

/// <summary>Launches the detached updater process for a verified rolling package.</summary>
public sealed class RollingUpdateLauncher(RollingUpdateLaunchOptions options) : IRollingUpdateLauncher
{
    /// <summary>Options this launcher was constructed with.</summary>
    public RollingUpdateLaunchOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async Task LaunchRollingUpdateAsync(RollingReleaseManifest manifest, string stagedPackagePath, int currentProcessId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPackagePath);
        if (!File.Exists(Options.UpdaterExecutablePath))
        {
            throw new InvalidOperationException(
                $"The separate rolling updater '{Options.UpdaterExecutablePath}' is not present in this install, so the staged update cannot be applied. Reinstall a build that bundles tools/Haven.Updater.");
        }
        if (!File.Exists(stagedPackagePath))
        {
            throw new InvalidOperationException($"Staged rolling package '{stagedPackagePath}' does not exist.");
        }

        var job = new RollingUpdateJob(
            Path.GetFullPath(stagedPackagePath),
            manifest,
            Path.GetFullPath(Options.InstallRoot),
            currentProcessId,
            Options.SigningPublicKeyPath,
            Options.LaunchAfterApply,
            DateTimeOffset.UtcNow);
        var jobPath = RollingUpdateJob.PathForDataDirectory(Options.DataDirectory);
        await job.WriteAtomicAsync(jobPath, cancellationToken).ConfigureAwait(false);

        var startInfo = new ProcessStartInfo
        {
            FileName = Options.UpdaterExecutablePath,
            Arguments = $"--job \"{jobPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Options.UpdaterExecutablePath) ?? Options.InstallRoot,
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The rolling updater process could not be started.");
        // Detached by design: the updater outlives this process and waits for its exit.
    }

    /// <summary>
    /// Finds the updater binary shipped with an install: <c>tools/Haven.Updater[.exe]</c> beside the running
    /// executable, then beside it directly. Returns <c>null</c> when neither exists.
    /// </summary>
    /// <param name="baseDirectory">Directory of the running executable.</param>
    public static string? FindUpdaterExecutable(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "Haven.Updater.exe", Path.Combine("tools", "Haven.Updater.exe") }
            : new[] { "Haven.Updater", Path.Combine("tools", "Haven.Updater") };
        foreach (var candidate in candidates)
        {
            var path = Path.Combine(baseDirectory, candidate);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
