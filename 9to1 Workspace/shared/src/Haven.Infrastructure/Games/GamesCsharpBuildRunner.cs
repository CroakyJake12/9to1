using System.Diagnostics;
using System.Globalization;
using System.Text;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>The outcome of the project-assembly build that precedes C# gameplay.
/// Output is the compiler's own text and is presented through the existing run
/// output and diagnostics, so a failure is readable rather than a blank game.</summary>
public sealed record GodotCsharpBuildResult(int ExitCode, string Output, bool OutputTruncated);

/// <summary>
/// Builds the C# project an engine loads its gameplay classes from. The engine
/// never compiles C# source itself, so C# gameplay cannot load until that assembly
/// exists. The build is explicit, serial and bounded: one compiler node, no build
/// server left behind, no editor, no shell, and nothing written outside the
/// admitted project except the SDK's own normal output inside the project and the
/// package cache the same restore would fill.
/// </summary>
public sealed class GamesCsharpBuildRunner
{
    private readonly GamesCsharpPackageCache _packages = new();
    private const int MaximumOutputCharacters = 131072;
    private static readonly TimeSpan OutputDrainGrace = TimeSpan.FromSeconds(2);
    // A first Play must never race a second build or a second compiler node; the
    // engine itself is serialized separately by the process runner.
    private static readonly SemaphoreSlim Builds = new(1, 1);

    internal static async Task<IDisposable> AcquireSetupBuildSlotAsync(CancellationToken token)
    {
        await Builds.WaitAsync(token).ConfigureAwait(false);
        return new SetupBuildSlot();
    }

    private sealed class SetupBuildSlot : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) Builds.Release(); }
    }

    public const string DotnetUnavailable =
        "C# gameplay is built with the .NET SDK before the engine can load it, but no local .NET SDK was found. Install the .NET SDK, then Play again.";

    /// <summary>Bounded standard-location discovery of the SDK. Nothing under the
    /// project is executed during discovery and no shell is involved.</summary>
    public static string? FindDotNet()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "dotnet.exe", "dotnet" } : new[] { "dotnet" };
        var candidates = new List<string>();
        foreach (var name in names) candidates.Add(Path.Combine(AppContext.BaseDirectory, "engines", "dotnet", name));
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root))
            foreach (var name in names) candidates.Add(Path.Combine(root, name));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
            foreach (var name in names) candidates.Add(Path.Combine(home, ".dotnet", name));
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            foreach (var name in names) candidates.Add(Path.Combine(directory, name));
        }
        foreach (var name in names)
        {
            candidates.Add(Path.Combine("/usr/share/dotnet", name));
            candidates.Add(Path.Combine("/usr/lib/dotnet", name));
            candidates.Add(Path.Combine("/usr/local/bin", name));
            candidates.Add(Path.Combine("/usr/bin", name));
        }
        foreach (var candidate in candidates)
        {
            try
            {
                if (!Path.IsPathFullyQualified(candidate) || !File.Exists(candidate)) continue;
                if (!OperatingSystem.IsWindows()
                    && (File.GetUnixFileMode(candidate) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherExecute)) == 0) continue;
                return candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>The exact game engine SDK version the distribution ships in its own
    /// package feed. A C# project file names that version so an offline restore
    /// builds against the engine's own API package, not an unrelated version. The
    /// feed is read from the distribution itself; when it is absent, the engine's
    /// own reported version is used. No project input reaches either.</summary>
    public static string? FindCsharpSdkVersion(string? engineExecutable)
    {
        if (engineExecutable is not null && GodotProcessRunner.ManagedPackageFeed(engineExecutable) is { } feed)
        {
            try
            {
                var best = Directory.EnumerateFiles(feed, "Godot.NET.Sdk.*.nupkg",
                        SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null)
                    .Select(name => name!["Godot.NET.Sdk.".Length..^".nupkg".Length])
                    .Where(version => GamesCsharpProjectScaffold.IsSdkVersion(version))
                    .Select(version => (Text: version, Version: Version.Parse(version)))
                    .OrderByDescending(pair => pair.Version)
                    .FirstOrDefault();
                if (best.Text is not null) return best.Text;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException) { }
        }
        return ReportedEngineVersion(engineExecutable);
    }

    /// <summary>The engine's own leading numeric version, read from its bounded
    /// version report. A custom build appended suffix is not part of the SDK
    /// version a project restores.</summary>
    private static string? ReportedEngineVersion(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)) return null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                ArgumentList = { "--version" }, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (process is null) return null;
            if (!process.WaitForExit(4000))
            {
                try { process.Kill(true); } catch (Exception) { }
                return null;
            }
            if (process.ExitCode != 0) return null;
            var report = process.StandardOutput.ReadToEnd().Trim();
            var end = 0;
            while (end < report.Length && (char.IsAsciiDigit(report[end]) || report[end] == '.')) end++;
            var version = report[..end].TrimEnd('.');
            return GamesCsharpProjectScaffold.IsSdkVersion(version) ? version : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    /// <summary>The target framework of the installed .NET SDK, taken from the SDK
    /// installations beside the resolved SDK executable. That is the runtime this
    /// machine actually builds with, so the project needs no network targeting
    /// pack. A linked launcher resolves to the installation it starts.</summary>
    public static string? FindTargetFramework(string? dotnet)
    {
        if (string.IsNullOrWhiteSpace(dotnet) || !Path.IsPathFullyQualified(dotnet)) return null;
        try
        {
            var path = Path.GetFullPath(dotnet);
            try { if (File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            var installation = Path.GetDirectoryName(path);
            if (installation is null) return null;
            var directory = Path.Combine(installation, "sdk");
            if (!Directory.Exists(directory)) return null;
            Version? best = null;
            foreach (var candidate in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(candidate).Split('-')[0];
                if (!Version.TryParse(name, out var version) || version.Major < 5) continue;
                if (best is null || version > best) best = version;
            }
            return best is null ? null : "net" + best.Major.ToString(CultureInfo.InvariantCulture) + ".0";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>The exact bounded build command. Only a project-contained relative
    /// C# project file is built, never an arbitrary script, path or destination.
    /// Debug is the configuration an editor run loads; one node and no shared
    /// compiler server keep the build serial and bounded beside a live engine.
    /// An engine that ships its own SDK feed contributes that feed as an additional
    /// package source, so an offline project can restore the exact version it runs
    /// without replacing the sources the project already configures.</summary>
    public static ProcessStartInfo Prepare(string dotnet, string projectRoot, string projectFile,
        string? engineExecutable = null)
    {
        if (string.IsNullOrWhiteSpace(dotnet) || !Path.IsPathFullyQualified(dotnet) || !File.Exists(dotnet))
            throw new InvalidDataException("Select the installed .NET SDK before building C# gameplay.");
        if (string.IsNullOrWhiteSpace(projectRoot) || !Path.IsPathFullyQualified(projectRoot))
            throw new InvalidDataException("Open a local game project before building C# gameplay.");
        if (GodotDiagnostics.SafeProjectRelativePath(projectFile) != projectFile
            || !GamesCsharpGameplay.IsProjectFile(projectFile))
            throw new InvalidDataException("Choose a project-contained C# project file to build.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        var file = LocalGodotProjectWorkspace.Resolve(root, projectFile);
        if (!File.Exists(file)) throw new FileNotFoundException("The project's C# project file is missing.", file);
        var result = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        result.ArgumentList.Add("build");
        result.ArgumentList.Add(projectFile);
        result.ArgumentList.Add("--nologo");
        result.ArgumentList.Add("--disable-build-servers");
        result.ArgumentList.Add("-c");
        result.ArgumentList.Add("Debug");
        result.ArgumentList.Add("-m:1");
        result.ArgumentList.Add("-p:UseSharedCompilation=false");
        if (engineExecutable is not null && GodotProcessRunner.ManagedPackageFeed(engineExecutable) is { } feed)
            result.ArgumentList.Add("-p:RestoreAdditionalProjectSources=" + feed);
        result.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        result.Environment["DOTNET_NOLOGO"] = "1";
        return result;
    }

    /// <summary>Runs the build with bounded, streamed output. Stop cancels it through
    /// the caller's token, which ends the exact process tree; a stale callback can
    /// never present another build's output.</summary>
    public async Task<GodotCsharpBuildResult> BuildAsync(string dotnet, string projectRoot, string projectFile,
        string? engineExecutable = null, IProgress<string>? progress = null, CancellationToken token = default,
        GamesSavedHudPlayCapture? ownedHud = null)
    {
        var startInfo = Prepare(dotnet, projectRoot, projectFile, ownedHud is null ? engineExecutable : null);
        token.ThrowIfCancellationRequested();
        await Builds.WaitAsync(token).ConfigureAwait(false);
        DirectoryInfo? hudScratch = null;
        try
        {
            // NuGet resolves the project's SDK before it restores the project, so
            // a project whose sources name no feed cannot start a first build even
            // when the engine distribution ships that exact SDK beside itself.
            // The distribution's own packages fill the same cache this build
            // restores into, without editing the project's sources.
            ownedHud?.ConfigureOwnedBuild(startInfo, projectRoot, projectFile);
            CsharpPackageSeedResult preparation;
            if (ownedHud is { UsesInstalledRelease: true })
            {
                hudScratch = Directory.CreateTempSubdirectory("9to1-games-hud-build-");
                preparation = await ownedHud.PrepareIsolatedReleaseBuildAsync(_packages, dotnet, startInfo,
                    hudScratch.FullName, progress, token).ConfigureAwait(false);
                ownedHud.DemandOwnedBuildFeedCurrent();
            }
            else preparation = await _packages.SeedAsync(dotnet, engineExecutable,
                FindTargetFramework(dotnet) ?? "", progress, token).ConfigureAwait(false);
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) throw new IOException("The .NET SDK did not start the project build.");
            var output = new StringBuilder();
            var outputGate = new object();
            var truncated = false;
            async Task Drain(StreamReader reader, string prefix)
            {
                var buffer = new char[2048];
                try
                {
                    int count;
                    while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                    {
                        string snapshot;
                        lock (outputGate)
                        {
                            output.Append(prefix).Append(buffer, 0, count);
                            if (output.Length > MaximumOutputCharacters)
                            { output.Remove(0, output.Length - MaximumOutputCharacters); truncated = true; }
                            snapshot = output.ToString();
                        }
                        progress?.Report(snapshot);
                    }
                }
                catch (OperationCanceledException) { }
            }
            var drains = Task.WhenAll(Drain(process.StandardOutput, ""), Drain(process.StandardError, "[stderr] "));
            using var cancellation = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            try { await drains.WaitAsync(OutputDrainGrace).ConfigureAwait(false); }
            catch (TimeoutException) { truncated = true; }
            token.ThrowIfCancellationRequested();
            lock (outputGate)
                return new(process.ExitCode, preparation.Output + output.ToString(), truncated);
        }
        finally
        {
            try { hudScratch?.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { Builds.Release(); }
        }
    }
}
