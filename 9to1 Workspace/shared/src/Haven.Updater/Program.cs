/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Updater/Program.cs, the separate rolling-updater executable entry point.
 * What: Reads a RollingUpdateJob (or explicit flags), recovers any interrupted transaction, waits for the old app process to exit cleanly, applies the signed package via RollingInstaller (atomic pointer flip + probe + rollback), logs honestly, and relaunches.
 * How: Exit codes: 0 = committed (and relaunched when requested), 3 = rolled back to the previous version, 2 = refused (tamper/wrong-platform/package-manager/no-key/wait-timeout — install untouched), 1 = unexpected error. Output lines are prefixed ROLLING-UPDATE and never contain credentials.
 * Why: The app must not swap its own running binaries. This detached process owns the whole wait/swap/probe/rollback sequence and survives the app's exit.
 * Maintenance: Keep argument parsing forgiving but fail-closed: any doubt means refuse without touching the pointer. The job file is a request, never trust — signature, digest, platform and descriptor are all re-verified here.
 */

using Haven.Core;
using Haven.Infrastructure;

namespace Haven.Updater;

/// <summary>Separate rolling-updater entry point.</summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitRefused = 2;
    private const int ExitRolledBack = 3;

    /// <summary>Runs the updater job.</summary>
    /// <param name="args">Either <c>--job &lt;path&gt;</c> or explicit <c>--install-root/--package/--manifest-json/--public-key/--wait-pid</c> flags.</param>
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var job = await LoadJobAsync(args, CancellationToken.None).ConfigureAwait(false);
            var publicKeyPem = ResolvePublicKey(job);
            var installer = new RollingInstaller(new RollingInstallOptions(
                job.InstallRoot,
                publicKeyPem,
                PlatformId: null,
                LaunchAfterApply: job.LaunchAfterApply));

            var recovered = await installer.RecoverAsync(CancellationToken.None).ConfigureAwait(false);
            if (recovered)
            {
                Console.WriteLine("ROLLING-UPDATE recovered an interrupted transaction and rolled back before applying the new job.");
            }

            var result = await installer.ApplyAsync(
                new RollingInstallRequest(job.PackagePath, job.Manifest, job.WaitForProcessId), CancellationToken.None).ConfigureAwait(false);

            Console.WriteLine($"ROLLING-UPDATE {(result.Success ? "applied" : result.RolledBack ? "rolled-back" : "failed")}: {result.Message}");
            if (result.LaunchedExecutable is not null)
            {
                Console.WriteLine($"ROLLING-UPDATE launched: {result.LaunchedExecutable}");
            }
            return result.Success ? ExitOk : result.RolledBack ? ExitRolledBack : ExitError;
        }
        catch (TimeoutException ex)
        {
            Console.Error.WriteLine($"ROLLING-UPDATE refused: {ex.Message} The current install was not changed.");
            return ExitRefused;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or PlatformNotSupportedException or ArgumentException)
        {
            Console.Error.WriteLine($"ROLLING-UPDATE refused: {ex.Message} The current install was not changed.");
            return ExitRefused;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ROLLING-UPDATE error: {ex.GetType().Name}: {ex.Message}");
            return ExitError;
        }
    }

    private static async Task<RollingUpdateJob> LoadJobAsync(string[] args, CancellationToken cancellationToken)
    {
        var jobIndex = Array.IndexOf(args, "--job");
        if (jobIndex >= 0 && jobIndex + 1 < args.Length)
        {
            return await RollingUpdateJob.ReadAsync(args[jobIndex + 1], cancellationToken).ConfigureAwait(false);
        }

        string? Value(string flag)
        {
            var index = Array.IndexOf(args, flag);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        var installRoot = Value("--install-root") ?? throw new ArgumentException("--install-root is required (or use --job).");
        var packagePath = Value("--package") ?? throw new ArgumentException("--package is required (or use --job).");
        var manifestJson = Value("--manifest-json") ?? throw new ArgumentException("--manifest-json is required (or use --job).");
        var manifest = RollingReleaseManifestCodec.ParseAndValidate(manifestJson, DateTimeOffset.UtcNow);
        var waitPid = int.TryParse(Value("--wait-pid"), out var pid) ? pid : 0;
        return new RollingUpdateJob(
            packagePath,
            manifest,
            installRoot,
            waitPid,
            Value("--public-key"),
            !args.Contains("--no-launch"),
            DateTimeOffset.UtcNow);
    }

    private static string? ResolvePublicKey(RollingUpdateJob job)
    {
        if (!string.IsNullOrWhiteSpace(job.SigningPublicKeyPath) && File.Exists(job.SigningPublicKeyPath))
        {
            return File.ReadAllText(job.SigningPublicKeyPath);
        }
        // Bundled key beside the updater / in the install root tools directory.
        var updaterDirectory = AppContext.BaseDirectory;
        foreach (var candidate in new[]
        {
            Path.Combine(updaterDirectory, "update-signing-public.pem"),
            Path.Combine(job.InstallRoot, "tools", "update-signing-public.pem"),
            Path.Combine(job.InstallRoot, "update-signing-public.pem"),
        })
        {
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        return null; // Installer fails closed without a pinned key.
    }
}
