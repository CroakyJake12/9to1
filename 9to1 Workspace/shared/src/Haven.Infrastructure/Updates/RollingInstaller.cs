/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/RollingInstaller.cs, in the Infrastructure layer.
 * What: This file owns RollingInstallOptions, RollingInstallRequest, RollingInstallResult, UpdateTransaction, RollingInstallLayout and RollingInstaller — the actual versioned-install swap engine executed by the separate updater process.
 * How: Layout under the install root: versions/<version>-<build>/ beside an atomic current.txt pointer (+ best-effort current symlink on Unix). Apply = wait for the old process to exit, re-verify signature+SHA-256+descriptor, safely extract to staging, move into versions/, journal, atomically flip the pointer, probe the new executable with --9to1-update-probe, commit on success or flip back and quarantine the bad version on failure. User data directories are never touched: this type has no data-directory input at all.
 * Why: 9to1 must never swap its own running binaries in-process. A separate updater owns the wait/swap/probe/rollback sequence so a bad, tampered or wrong-architecture package can never leave the user without a runnable previous version.
 * Maintenance: Keep the journal states durable and ordered; crash recovery (RecoverAsync) depends on them. Never delete the previous version directory during a failed apply.
 */

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Options for <see cref="RollingInstaller"/>.</summary>
/// <param name="InstallRoot">Versioned install root containing <c>versions/</c> and <c>current.txt</c>. Must be user-owned (never a package-manager location).</param>
/// <param name="SigningPublicKeyPem">Pinned RSA public key (SPKI PEM) the manifest must verify against. Required; fail-closed when null.</param>
/// <param name="PlatformId">Expected platform id; defaults to the current process platform when null.</param>
/// <param name="ProbeTimeout">How long the new executable may take to answer the update probe.</param>
/// <param name="WaitForExitTimeout">How long to wait for the previous process to exit before refusing to touch anything.</param>
/// <param name="ArchiveLimits">Extraction bounds forwarded to <see cref="SafeArchiveExtractor"/>.</param>
/// <param name="LaunchAfterApply">Launch the (new or restored) executable after the transaction settles.</param>
public sealed record RollingInstallOptions(
    string InstallRoot,
    string? SigningPublicKeyPem,
    string? PlatformId = null,
    TimeSpan? ProbeTimeout = null,
    TimeSpan? WaitForExitTimeout = null,
    SafeArchiveLimits? ArchiveLimits = null,
    bool LaunchAfterApply = true);

/// <summary>One apply request handed to the installer by the separate updater process.</summary>
/// <param name="PackagePath">Full path to the staged, hash-verified zip.</param>
/// <param name="Manifest">Signed rolling manifest the package must match exactly.</param>
/// <param name="WaitForProcessId">PID to wait for clean exit before swapping, or <c>null</c> for no wait.</param>
public sealed record RollingInstallRequest(string PackagePath, RollingReleaseManifest Manifest, int? WaitForProcessId);

/// <summary>Outcome of <see cref="RollingInstaller.ApplyAsync"/>.</summary>
/// <param name="Success">True only when the new version was committed and passed its probe.</param>
/// <param name="RolledBack">True when the pointer was restored to the previous version after a probe/launch failure.</param>
/// <param name="CurrentVersionId">Version id the pointer names after the transaction.</param>
/// <param name="Message">Honest human-readable outcome.</param>
/// <param name="LaunchedExecutable">Executable launched after settling, when launching was requested and succeeded.</param>
public sealed record RollingInstallResult(bool Success, bool RolledBack, string? CurrentVersionId, string Message, string? LaunchedExecutable);

/// <summary>Durable transaction journal (<c>update-transaction.json</c>) used for crash recovery.</summary>
/// <param name="TransactionId">Unique transaction id.</param>
/// <param name="State">Last settled state: <c>prepared</c>, <c>switched</c>, <c>committed</c>, <c>rolledback</c>, <c>refused</c>.</param>
/// <param name="PreviousVersionId">Version id the pointer named before the transaction, or <c>null</c> on first rolling install.</param>
/// <param name="NewVersionId">Version id being installed.</param>
/// <param name="NewVersion">Product version being installed.</param>
public sealed record UpdateTransaction(
    string TransactionId,
    string State,
    string? PreviousVersionId,
    string NewVersionId,
    string NewVersion,
    long NewBuild,
    DateTimeOffset StartedAtUtc,
    string? Message = null);

/// <summary>Path layout helpers for a versioned rolling install root.</summary>
public static class RollingInstallLayout
{
    /// <summary>Pointer file naming the current version id; replaced atomically.</summary>
    public const string CurrentPointerFileName = "current.txt";
    /// <summary>Directory holding every extracted version.</summary>
    public const string VersionsDirectoryName = "versions";
    /// <summary>Transaction journal file.</summary>
    public const string TransactionFileName = "update-transaction.json";
    /// <summary>Descriptor file expected at the root of every rolling zip.</summary>
    public const string PackageDescriptorFileName = "9to1-update-package.json";

    /// <summary>Returns the version id for a version/build pair, e.g. <c>1.4.0-20261211</c>.</summary>
    public static string VersionId(string version, long build) => $"{version}-{build}";

    /// <summary>Validates that a version id is a single safe path segment.</summary>
    public static bool IsSafeVersionId(string? versionId) =>
        !string.IsNullOrWhiteSpace(versionId)
        && versionId.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')
        && !versionId.StartsWith('.')
        && !versionId.EndsWith('.');

    /// <summary>Reads the current version id from the pointer file, or <c>null</c> when no pointer exists.</summary>
    public static string? ReadCurrentVersionId(string installRoot)
    {
        var pointer = Path.Combine(installRoot, CurrentPointerFileName);
        if (!File.Exists(pointer)) return null;
        var value = File.ReadAllText(pointer).Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>Atomically replaces the pointer file (temp file in the same directory plus move-overwrite).</summary>
    public static void WriteCurrentVersionId(string installRoot, string versionId)
    {
        if (!IsSafeVersionId(versionId)) throw new ArgumentException($"Version id '{versionId}' is not a safe single path segment.", nameof(versionId));
        Directory.CreateDirectory(installRoot);
        var pointer = Path.Combine(installRoot, CurrentPointerFileName);
        var temp = Path.Combine(installRoot, $".{CurrentPointerFileName}.tmp-{Guid.NewGuid():n}");
        File.WriteAllText(temp, versionId + "\n", new UTF8Encoding(false));
        File.Move(temp, pointer, overwrite: true);
        UpdateCurrentSymlink(installRoot, versionId);
    }

    /// <summary>Removes the pointer (used when rolling back a first-time install with no previous version).</summary>
    public static void ClearCurrentVersionId(string installRoot)
    {
        var pointer = Path.Combine(installRoot, CurrentPointerFileName);
        try { File.Delete(pointer); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
        var link = Path.Combine(installRoot, "current");
        try { if (new FileInfo(link).LinkTarget is not null || (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && File.Exists(link)) File.Delete(link); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
    }

    private static void UpdateCurrentSymlink(string installRoot, string versionId)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())) return;
        try
        {
            var link = Path.Combine(installRoot, "current");
            var tempLink = Path.Combine(installRoot, $".current.tmp-{Guid.NewGuid():n}");
            Directory.CreateSymbolicLink(tempLink, Path.Combine(VersionsDirectoryName, versionId));
            File.Move(tempLink, link, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // The pointer file is authoritative; the symlink is a Unix convenience only.
            _ = ex;
        }
    }

    /// <summary>Returns the directory for a version id.</summary>
    public static string VersionDirectory(string installRoot, string versionId) =>
        Path.Combine(installRoot, VersionsDirectoryName, versionId);

    /// <summary>Parses a version id (<c>{version}-{build}</c>) back into its parts; the build is the numeric suffix after the last dash.</summary>
    /// <param name="versionId">Version id to parse.</param>
    /// <param name="version">Parsed product version.</param>
    /// <param name="build">Parsed build number.</param>
    /// <returns><c>true</c> when the id has the expected shape.</returns>
    public static bool TryParseVersionId(string? versionId, out string version, out long build)
    {
        version = string.Empty;
        build = 0;
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        var lastDash = versionId.LastIndexOf('-');
        if (lastDash <= 0 || lastDash == versionId.Length - 1) return false;
        if (!long.TryParse(versionId[(lastDash + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out build)) return false;
        version = versionId[..lastDash];
        return version.Length > 0;
    }
}

/// <summary>
/// Applies signed rolling packages to a versioned install root with wait-for-exit, atomic pointer flip,
/// post-swap probe and rollback. Executed by the separate <c>Haven.Updater</c> process; also directly testable.
/// </summary>
public sealed class RollingInstaller(RollingInstallOptions options)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Options this installer was constructed with.</summary>
    public RollingInstallOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// Applies one verified package. Validation failures (tamper, wrong platform, bad signature, package-manager
    /// install, wait timeout) throw and leave the current pointer untouched. Probe/launch failures roll back and
    /// return a <see cref="RollingInstallResult"/> with <see cref="RollingInstallResult.RolledBack"/> set.
    /// </summary>
    /// <param name="request">Package, signed manifest and optional PID to wait for.</param>
    /// <param name="cancellationToken">Propagates cancellation; cancellation before the flip leaves the pointer untouched.</param>
    public async Task<RollingInstallResult> ApplyAsync(RollingInstallRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Manifest);
        var manifest = request.Manifest;
        var installRoot = Path.GetFullPath(Options.InstallRoot);
        var platformId = Options.PlatformId ?? RollingPlatform.GetCurrentPlatformId();

        ValidateInstallRoot(installRoot);
        RollingReleaseManifestCodec.ValidateExpectations(manifest, manifest.Channel, platformId);
        if (string.IsNullOrWhiteSpace(Options.SigningPublicKeyPem))
        {
            throw new InvalidOperationException("No pinned signing public key is configured for rolling updates; refusing to apply an unverifiable package.");
        }
        if (!RollingReleaseManifestCodec.VerifySignature(manifest, Options.SigningPublicKeyPem))
        {
            throw new InvalidDataException("Signed rolling manifest verification failed against the pinned public key; refusing the package.");
        }
        if (request.WaitForProcessId is { } waitPid and > 0)
        {
            await WaitForCleanExitAsync(waitPid, Options.WaitForExitTimeout ?? DefaultWaitTimeout, cancellationToken).ConfigureAwait(false);
        }

        var newVersionId = RollingInstallLayout.VersionId(manifest.Version, manifest.Build);
        if (!RollingInstallLayout.IsSafeVersionId(newVersionId))
        {
            throw new InvalidDataException($"Manifest version/build produce an unsafe version id '{newVersionId}'.");
        }

        await VerifyPackageBytesAsync(request.PackagePath, manifest, cancellationToken).ConfigureAwait(false);

        var previousVersionId = RollingInstallLayout.ReadCurrentVersionId(installRoot);
        if (string.Equals(previousVersionId, newVersionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Version {newVersionId} is already the current install; refusing a silent reinstall/downgrade.");
        }
        if (previousVersionId is not null)
        {
            // Installer-side downgrade guard (defence in depth beyond the provider check):
            // a replayed or crafted job must never move the pointer backwards.
            if (!RollingInstallLayout.TryParseVersionId(previousVersionId, out var currentVersionText, out var currentBuild))
            {
                throw new InvalidOperationException($"Current version pointer '{previousVersionId}' is not a recognised version id; refusing to guess. Nothing was changed.");
            }
            if (!RollingReleaseManifestCodec.IsNewer(manifest, currentVersionText, currentBuild))
            {
                throw new InvalidOperationException(
                    $"Refusing to apply {newVersionId}: it is not newer than the current install {previousVersionId} (no silent downgrade).");
            }
        }

        var versionsRoot = Path.Combine(installRoot, RollingInstallLayout.VersionsDirectoryName);
        Directory.CreateDirectory(versionsRoot);

        var stagingDirectory = Path.Combine(versionsRoot, $".staging-{Guid.NewGuid():n}");
        var targetDirectory = RollingInstallLayout.VersionDirectory(installRoot, newVersionId);
        try
        {
            var extraction = await SafeArchiveExtractor.ExtractAsync(
                request.PackagePath, stagingDirectory, Options.ArchiveLimits ?? new SafeArchiveLimits(), cancellationToken).ConfigureAwait(false);
            _ = extraction;
            var descriptor = ReadAndValidateDescriptor(stagingDirectory, manifest, platformId);

            if (Directory.Exists(targetDirectory))
            {
                if (string.Equals(previousVersionId, newVersionId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Target version directory is the current install; refusing to overwrite it.");
                }
                Directory.Delete(targetDirectory, recursive: true);
            }
            Directory.Move(stagingDirectory, targetDirectory);

            var transaction = new UpdateTransaction(
                Guid.NewGuid().ToString("n"), "prepared", previousVersionId, newVersionId, manifest.Version, manifest.Build, DateTimeOffset.UtcNow);
            WriteTransaction(installRoot, transaction);

            RollingInstallLayout.WriteCurrentVersionId(installRoot, newVersionId);
            WriteTransaction(installRoot, transaction with { State = "switched" });

            var mainExecutable = Path.Combine(targetDirectory, descriptor.MainExecutable.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(mainExecutable))
            {
                throw new InvalidDataException($"Rolling package main executable '{descriptor.MainExecutable}' is missing after extraction.");
            }
            EnsureExecutableBit(mainExecutable);

            var probe = await ProbeAsync(mainExecutable, manifest, Options.ProbeTimeout ?? DefaultProbeTimeout, cancellationToken).ConfigureAwait(false);
            if (!probe.Ok)
            {
                RollbackPointer(installRoot, previousVersionId);
                QuarantineVersionDirectory(targetDirectory);
                WriteTransaction(installRoot, transaction with
                {
                    State = "rolledback",
                    Message = $"Probe of new build failed: {probe.Detail}",
                });
                string? relaunched = null;
                if (Options.LaunchAfterApply && previousVersionId is not null)
                {
                    relaunched = TryLaunchPrevious(installRoot, previousVersionId);
                }
                return new RollingInstallResult(false, true, previousVersionId,
                    $"The new build ({newVersionId}) failed its startup probe ({probe.Detail}). The previous version was restored and relaunched where possible.",
                    relaunched);
            }

            WriteTransaction(installRoot, transaction with { State = "committed", Message = "Probe passed." });
            PruneOldVersions(installRoot, keepNew: newVersionId, keepPrevious: previousVersionId);

            string? launched = null;
            if (Options.LaunchAfterApply)
            {
                launched = LaunchDetached(mainExecutable);
                if (launched is null)
                {
                    RollbackPointer(installRoot, previousVersionId);
                    QuarantineVersionDirectory(targetDirectory);
                    WriteTransaction(installRoot, transaction with { State = "rolledback", Message = "Launched executable failed to start." });
                    string? relaunched = previousVersionId is null ? null : TryLaunchPrevious(installRoot, previousVersionId);
                    return new RollingInstallResult(false, true, previousVersionId,
                        "The new build passed its probe but failed to launch; the previous version was restored.", relaunched);
                }
            }

            return new RollingInstallResult(true, false, newVersionId,
                $"Version {manifest.Version} (build {manifest.Build}, revision {manifest.Revision}) applied and verified.",
                launched);
        }
        catch
        {
            try { if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
            throw;
        }
    }

    /// <summary>
    /// Reconciles a <c>switched</c> journal left by a crashed updater: probes whatever the pointer now names and
    /// rolls back to the journal's previous version when the probe fails. No-op when no transaction is pending.
    /// </summary>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <returns>True when a rollback was performed.</returns>
    public async Task<bool> RecoverAsync(CancellationToken cancellationToken)
    {
        var installRoot = Path.GetFullPath(Options.InstallRoot);
        var transaction = ReadTransaction(installRoot);
        if (transaction is null || !string.Equals(transaction.State, "switched", StringComparison.Ordinal)) return false;

        var current = RollingInstallLayout.ReadCurrentVersionId(installRoot);
        if (!string.Equals(current, transaction.NewVersionId, StringComparison.Ordinal)) return false;

        var platformId = Options.PlatformId ?? RollingPlatform.GetCurrentPlatformId();
        var mainPath = FindMainExecutable(installRoot, transaction.NewVersionId, platformId);
        if (mainPath is null || !File.Exists(mainPath))
        {
            RollbackPointer(installRoot, transaction.PreviousVersionId);
            WriteTransaction(installRoot, transaction with { State = "rolledback", Message = "Recovery: new version executable missing." });
            return transaction.PreviousVersionId is not null;
        }

        var manifest = new RollingReleaseManifest(
            RollingReleaseManifestCodec.SupportedSchemaVersion, transaction.NewVersion, transaction.NewBuild, "recovery", "stable", platformId,
            DateTimeOffset.UtcNow, string.Empty, new RollingAsset("x", new string('0', 64), 1), "recovery");
        var probe = await ProbeAsync(mainPath, manifest, Options.ProbeTimeout ?? DefaultProbeTimeout, cancellationToken).ConfigureAwait(false);
        if (probe.Ok)
        {
            WriteTransaction(installRoot, transaction with { State = "committed", Message = "Recovery probe passed." });
            return false;
        }
        RollbackPointer(installRoot, transaction.PreviousVersionId);
        QuarantineVersionDirectory(RollingInstallLayout.VersionDirectory(installRoot, transaction.NewVersionId));
        WriteTransaction(installRoot, transaction with { State = "rolledback", Message = $"Recovery probe failed: {probe.Detail}" });
        return transaction.PreviousVersionId is not null;
    }

    /// <summary>Waits until a process exits or the timeout expires. A missing process counts as exited; a timeout throws and changes nothing.</summary>
    /// <param name="processId">PID to wait for (must not be this process).</param>
    /// <param name="timeout">Maximum wait.</param>
    /// <param name="cancellationToken">Propagates cancellation (also treated as refusal with no changes).</param>
    /// <exception cref="TimeoutException">When the process is still running at the timeout.</exception>
    public static async Task WaitForCleanExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (processId <= 0) return; // 0/absent means "no process to wait for" in job files.
        if (processId == Environment.ProcessId)
        {
            throw new ArgumentException("Refusing to wait for our own process id.", nameof(processId));
        }
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsProcessRunning(processId)) return;
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"Process {processId} did not exit within {timeout.TotalSeconds:0}s; refusing to swap a running install.");
            }
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Returns whether a process with this id currently exists.</summary>
    public static bool IsProcessRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Runs the update probe and reports honest detail. Success requires exit code 0 and an exact version/build probe line.</summary>
    /// <param name="executable">Executable to run with the probe argument.</param>
    /// <param name="manifest">Manifest whose version/build the probe output must prove.</param>
    /// <param name="timeout">Probe timeout; the child is killed on expiry.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    public static async Task<(bool Ok, string Detail)> ProbeAsync(string executable, RollingReleaseManifest manifest, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(manifest);
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = RollingUpdateProbe.Argument,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException($"Could not start '{executable}' for the update probe.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return (false, ex.Message);
        }

        using (process)
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { _ = ex; }
                if (cancellationToken.IsCancellationRequested) throw;
                return (false, $"probe timed out after {timeout.TotalSeconds:0}s");
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var hint = string.IsNullOrWhiteSpace(stderr) ? string.Empty : $" stderr: {Truncate(stderr.Trim(), 300)}";
                return (false, $"probe exited with code {process.ExitCode}.{hint}");
            }
            if (!RollingUpdateProbe.OutputMatches(stdout, manifest.Version, manifest.Build))
            {
                return (false, $"probe output did not prove version {manifest.Version} build {manifest.Build}: {Truncate(stdout.Trim(), 300)}");
            }
            return (true, "probe passed");
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static void ValidateInstallRoot(string installRoot)
    {
        if (RollingPlatform.IsPackageManagerInstallPath(installRoot, out var reason))
        {
            throw new InvalidOperationException($"Refusing rolling update into a package-manager/Store location: {reason}. Update the install through its owning package manager instead.");
        }
        var marker = Path.Combine(installRoot, RollingPlatform.PackageManagedMarkerFileName);
        if (File.Exists(marker))
        {
            throw new InvalidOperationException($"Refusing rolling update: '{marker}' marks this install as package-manager owned.");
        }
    }

    private static async Task VerifyPackageBytesAsync(string packagePath, RollingReleaseManifest manifest, CancellationToken cancellationToken)
    {
        if (!File.Exists(packagePath))
        {
            throw new InvalidDataException($"Staged rolling package '{packagePath}' does not exist.");
        }
        var info = new FileInfo(packagePath);
        if (info.Length != manifest.Asset.SizeBytes)
        {
            throw new InvalidDataException($"signature/hash verification failed: package is {info.Length} bytes but the signed manifest declares {manifest.Asset.SizeBytes}.");
        }
        await using var stream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        if (!string.Equals(actual, manifest.Asset.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("signature/hash verification failed: package SHA-256 does not match the signed manifest.");
        }
    }

    private static UpdatePackageDescriptor ReadAndValidateDescriptor(string stagingDirectory, RollingReleaseManifest manifest, string platformId)
    {
        var descriptorPath = Path.Combine(stagingDirectory, RollingInstallLayout.PackageDescriptorFileName);
        if (!File.Exists(descriptorPath))
        {
            throw new InvalidDataException($"Rolling archive is missing its '{RollingInstallLayout.PackageDescriptorFileName}' descriptor; refusing an undescribed archive.");
        }
        UpdatePackageDescriptor descriptor;
        try
        {
            descriptor = JsonSerializer.Deserialize<UpdatePackageDescriptor>(File.ReadAllText(descriptorPath), JsonOptions)
                ?? throw new InvalidDataException("Rolling package descriptor was empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Rolling package descriptor is not valid JSON: {ex.Message}", ex);
        }

        if (!string.Equals(descriptor.Platform, platformId, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Rolling package descriptor platform '{descriptor.Platform}' does not match this process platform '{platformId}'; refusing a wrong-architecture archive.");
        }
        if (!string.Equals(descriptor.Version, manifest.Version, StringComparison.Ordinal)
            || descriptor.Build != manifest.Build
            || !string.Equals(descriptor.Revision, manifest.Revision, StringComparison.Ordinal)
            || !string.Equals(descriptor.Channel, manifest.Channel, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Rolling package descriptor does not match the signed manifest (version/build/revision/channel).");
        }
        // MainExecutable must be a safe archive-relative file path.
        var main = SafeArchiveExtractor.ValidateEntryName(descriptor.MainExecutable);
        if (main.EndsWith('/'))
        {
            throw new InvalidDataException("Rolling package descriptor main executable is a directory.");
        }
        return descriptor with { MainExecutable = main };
    }

    internal static string? FindMainExecutable(string installRoot, string versionId, string platformId)
    {
        var dir = RollingInstallLayout.VersionDirectory(installRoot, versionId);
        var descriptorPath = Path.Combine(dir, RollingInstallLayout.PackageDescriptorFileName);
        if (!File.Exists(descriptorPath)) return null;
        try
        {
            var descriptor = JsonSerializer.Deserialize<UpdatePackageDescriptor>(File.ReadAllText(descriptorPath), JsonOptions);
            if (descriptor is null || !string.Equals(descriptor.Platform, platformId, StringComparison.Ordinal)) return null;
            // The on-disk descriptor of an installed version was validated at install time,
            // but never launch from an unvalidated path: a tampered descriptor must not be
            // able to point the probe/rollback launch outside its own version directory.
            var main = SafeArchiveExtractor.ValidateEntryName(descriptor.MainExecutable);
            if (main.EndsWith('/')) return null;
            return Path.Combine(dir, main.Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return null; }
    }

    private static string? TryLaunchPrevious(string installRoot, string previousVersionId)
    {
        var dir = RollingInstallLayout.VersionDirectory(installRoot, previousVersionId);
        var descriptorPath = Path.Combine(dir, RollingInstallLayout.PackageDescriptorFileName);
        if (!File.Exists(descriptorPath)) return null;
        try
        {
            var descriptor = JsonSerializer.Deserialize<UpdatePackageDescriptor>(File.ReadAllText(descriptorPath), JsonOptions);
            if (descriptor is null) return null;
            var validated = SafeArchiveExtractor.ValidateEntryName(descriptor.MainExecutable);
            if (validated.EndsWith('/')) return null;
            var main = Path.Combine(dir, validated.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(main) ? LaunchDetached(main) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return null; }
    }

    private static string? LaunchDetached(string executable)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = OperatingSystem.IsWindows(),
                CreateNoWindow = false,
            });
            process?.Dispose();
            return executable;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
        {
            _ = ex;
            return null;
        }
    }

    private static void EnsureExecutableBit(string path)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())) return;
        try
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException) { _ = ex; }
    }

    private static void RollbackPointer(string installRoot, string? previousVersionId)
    {
        if (previousVersionId is null) RollingInstallLayout.ClearCurrentVersionId(installRoot);
        else RollingInstallLayout.WriteCurrentVersionId(installRoot, previousVersionId);
    }

    private static void QuarantineVersionDirectory(string versionDirectory)
    {
        try
        {
            if (!Directory.Exists(versionDirectory)) return;
            var marker = Path.Combine(versionDirectory, ".9to1-update-failed");
            File.WriteAllText(marker, $"Failed its update probe at {DateTimeOffset.UtcNow:O}; kept for diagnosis, never pointed at.\n");
            var quarantined = versionDirectory + ".failed";
            if (Directory.Exists(quarantined)) Directory.Delete(quarantined, recursive: true);
            Directory.Move(versionDirectory, quarantined);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
    }

    private static void PruneOldVersions(string installRoot, string keepNew, string? keepPrevious)
    {
        try
        {
            var versionsRoot = Path.Combine(installRoot, RollingInstallLayout.VersionsDirectoryName);
            if (!Directory.Exists(versionsRoot)) return;
            foreach (var directory in Directory.EnumerateDirectories(versionsRoot))
            {
                var name = Path.GetFileName(directory);
                if (name.StartsWith('.')) continue;
                if (string.Equals(name, keepNew, StringComparison.Ordinal)) continue;
                if (keepPrevious is not null && string.Equals(name, keepPrevious, StringComparison.Ordinal)) continue;
                if (name.EndsWith(".failed", StringComparison.Ordinal)) continue; // keep failure evidence
                try { Directory.Delete(directory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
    }

    private static void WriteTransaction(string installRoot, UpdateTransaction transaction)
    {
        Directory.CreateDirectory(installRoot);
        var path = Path.Combine(installRoot, RollingInstallLayout.TransactionFileName);
        var temp = path + $".tmp-{Guid.NewGuid():n}";
        File.WriteAllText(temp, JsonSerializer.Serialize(transaction, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static UpdateTransaction? ReadTransaction(string installRoot)
    {
        var path = Path.Combine(installRoot, RollingInstallLayout.TransactionFileName);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<UpdateTransaction>(File.ReadAllText(path), JsonOptions); }
        catch (JsonException) { return null; }
    }
}
