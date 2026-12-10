using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>One exact package the engine distribution ships in its own feed.</summary>
public sealed record CsharpPackage(string Id, string Version);

/// <summary>The outcome of preparing the package cache a build resolves its SDK
/// from. Ready is false only when the bundled packages could not be prepared and
/// the cache still lacks them; Output is the restore's own bounded text, or a
/// one-line explanation, and is presented through the existing build output.</summary>
public sealed record CsharpPackageSeedResult(bool Ready, string Output)
{
    public static readonly CsharpPackageSeedResult NotNeeded = new(false, "");
}

/// <summary>
/// Puts the C# packages a bundled engine distribution ships into the package
/// cache a build resolves its project SDK from. NuGet resolves a project's
/// MSBuild SDK before it restores that project, so an offline project whose
/// package sources name no feed fails its first build with MSB4236 even though
/// the engine distribution ships that exact SDK package beside itself.
///
/// This seeds that cache instead of editing the project: an imported project's
/// NuGet.Config, project file and project.godot are never changed, an existing
/// package is never removed or replaced, and the restore only adds the missing
/// packages from the distribution's own feed. The seed project is disposable and
/// lives outside the game project, so no path from it reaches project files and
/// no command is read from a project. The build then resolves its SDK from the
/// same installed packages a normal restore would have filled.</summary>
public sealed class GamesCsharpPackageCache
{
    private const int MaximumOutputCharacters = 16384;
    private static readonly TimeSpan OutputDrainGrace = TimeSpan.FromSeconds(2);

    /// <summary>The gameplay packages a .NET engine distribution ships. The SDK
    /// package is the one whose version group decides the others.</summary>
    public static readonly string[] KnownPackageIds =
    [
        "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor"
    ];

    /// <summary>The package cache NuGet resolves an SDK from: NUGET_PACKAGES when
    /// it is an absolute path, otherwise the user's normal global packages
    /// folder, which is where an ordinary restore writes anyway. No path from a
    /// project selects it.</summary>
    public static string? CacheDirectory() => CacheDirectoryFor(
        Environment.GetEnvironmentVariable("NUGET_PACKAGES"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home
            ? home
            : Environment.GetEnvironmentVariable("HOME"));

    /// <inheritdoc cref="CacheDirectory()"/>
    public static string? CacheDirectoryFor(string? configured, string? home)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException) { }
        }
        if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home)) return null;
        return Path.Combine(home, ".nuget", "packages");
    }

    /// <summary>The exact packages at the version group the distribution ships:
    /// the highest SDK package version in its feed, with every other known
    /// package that exists at that same version. A distribution without the SDK
    /// package is not a managed build, so nothing is needed.</summary>
    public static IReadOnlyList<CsharpPackage> RequiredPackages(string? feed)
    {
        if (string.IsNullOrWhiteSpace(feed) || !Path.IsPathFullyQualified(feed)) return [];
        try
        {
            if (!Directory.Exists(feed)) return [];
            string? version = null;
            Version? newest = null;
            foreach (var file in Directory.EnumerateFiles(feed, "*.nupkg", SearchOption.TopDirectoryOnly))
            {
                if (!TryParsePackage(Path.GetFileName(file), out var id, out var candidate)
                    || id != KnownPackageIds[0]) continue;
                if (!Version.TryParse(candidate, out var parsed)) continue;
                if (newest is not null && parsed <= newest) continue;
                newest = parsed;
                version = candidate;
            }
            if (version is null) return [];
            var packages = new List<CsharpPackage>();
            foreach (var id in KnownPackageIds)
                if (PackageFileExists(feed, id, version)) packages.Add(new(id, version));
            return packages;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException) { return []; }
    }

    /// <summary>A package is complete only once NuGet has written its own
    /// <c>.nupkg.metadata</c> marker last; a folder half extracted by an
    /// interrupted restore is not reused as if it were installed.</summary>
    public static bool IsSeeded(string? cacheDirectory, IEnumerable<CsharpPackage> packages)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Path.IsPathFullyQualified(cacheDirectory)) return false;
        var any = false;
        foreach (var package in packages)
        {
            any = true;
            var folder = Path.Combine(cacheDirectory, package.Id.ToLowerInvariant(),
                package.Version.ToLowerInvariant());
            try
            {
                if (!File.Exists(Path.Combine(folder, ".nupkg.metadata"))) return false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException) { return false; }
        }
        return any;
    }

    /// <summary>The disposable seed project. It names exact versions through
    /// PackageDownload, so it downloads only those packages and resolves no
    /// dependency, and it is written outside the game project.</summary>
    public static XDocument SeedProject(IEnumerable<CsharpPackage> packages, string targetFramework)
    {
        if (!GamesCsharpProjectScaffold.IsTargetFramework(targetFramework))
            throw new InvalidDataException("The engine's packages need the installed .NET target framework.");
        var items = new XElement("ItemGroup");
        var count = 0;
        foreach (var package in packages)
        {
            if (!KnownPackageIds.Contains(package.Id) || !GamesCsharpProjectScaffold.IsSdkVersion(package.Version))
                throw new InvalidDataException("The engine's feed names an unexpected package.");
            items.Add(new XElement("PackageDownload",
                new XAttribute("Include", package.Id),
                new XAttribute("Version", "[" + package.Version + "]")));
            count++;
        }
        if (count == 0) throw new InvalidDataException("The engine's feed names no gameplay package.");
        return new XDocument(new XElement("Project",
            new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework", targetFramework),
                // These are package downloads, not project dependencies, so the
                // audit has nothing to check and stays off.
                new XElement("NuGetAudit", "false")),
            items));
    }

    /// <summary>The seed project's own package source list: the distribution's
    /// feed only, with lower-priority sources cleared, so the seed resolves
    /// offline and never reaches a configured remote feed.</summary>
    public static XDocument SeedConfig(string feed)
    {
        if (string.IsNullOrWhiteSpace(feed) || !Path.IsPathFullyQualified(feed))
            throw new InvalidDataException("The engine distribution's package feed is not a local folder.");
        return new XDocument(new XElement("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "BundledEngine"), new XAttribute("value", feed)))));
    }

    /// <summary>Prepares the cache before the project build. It is skipped when
    /// the distribution ships no feed, when the cache already holds the exact
    /// packages, or when this machine cannot name a target framework. The seed
    /// runs serial, bounded and cancellable, and its folder is removed whether
    /// it succeeded or failed. A failed preparation never hides the project
    /// build's own error; it is reported beside it.</summary>
    public async Task<CsharpPackageSeedResult> SeedAsync(string dotnet, string? engineExecutable,
        string targetFramework, IProgress<string>? progress = null, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(dotnet) || !Path.IsPathFullyQualified(dotnet) || !File.Exists(dotnet))
            return CsharpPackageSeedResult.NotNeeded;
        var feed = engineExecutable is null ? null : GodotProcessRunner.ManagedPackageFeed(engineExecutable);
        var cache = CacheDirectory();
        return feed is null || cache is null ? CsharpPackageSeedResult.NotNeeded
            : await SeedFromFeedAsync(dotnet, feed, cache, targetFramework, progress, token).ConfigureAwait(false);
    }

    internal async Task<CsharpPackageSeedResult> SeedFromFeedAsync(string dotnet, string feed, string cache,
        string targetFramework, IProgress<string>? progress, CancellationToken token,
        IReadOnlyList<CsharpPackage>? heldExactPackages = null)
    {
        var packages = heldExactPackages ?? RequiredPackages(feed);
        if (packages.Count == 0 || IsSeeded(cache, packages)) return CsharpPackageSeedResult.NotNeeded;
        if (!GamesCsharpProjectScaffold.IsTargetFramework(targetFramework)) return CsharpPackageSeedResult.NotNeeded;
        token.ThrowIfCancellationRequested();
        var root = Path.Combine(Path.GetTempPath(), "9to1-csharp-seed-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            SeedProject(packages, targetFramework).Save(Path.Combine(root, "Seed.csproj"));
            SeedConfig(feed).Save(Path.Combine(root, "NuGet.Config"));
            var startInfo = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("restore");
            startInfo.ArgumentList.Add("Seed.csproj");
            startInfo.ArgumentList.Add("--nologo");
            startInfo.ArgumentList.Add("-m:1");
            startInfo.Environment["NUGET_PACKAGES"] = cache;
            // The seed's own CLI state stays in its disposable folder; the
            // user's .NET home is not changed.
            startInfo.Environment["DOTNET_CLI_HOME"] = Path.Combine(root, "home");
            startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            startInfo.Environment["DOTNET_NOLOGO"] = "1";
            startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
            progress?.Report("Preparing the engine's own C# packages offline; the game project's package sources stay unchanged.\n");
            var output = await RunAsync(startInfo, token).ConfigureAwait(false);
            if (IsSeeded(cache, packages))
                return new(true, output);
            return new(false, output +
                "The engine's own C# packages could not be prepared, so the project's SDK may be unresolvable. " +
                "Check that the engine distribution's package folder is readable, then Play again.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return new(false, "The engine's own C# packages could not be prepared: " + error.Message + " " +
                "The game project's package sources were not changed.");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or NotSupportedException) { }
        }
    }

    private async Task<string> RunAsync(ProcessStartInfo startInfo, CancellationToken token)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new IOException("The .NET SDK did not start the package preparation.");
        var output = new StringBuilder();
        var gate = new object();
        var truncated = false;
        async Task Drain(StreamReader reader, string prefix)
        {
            var buffer = new char[1024];
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                {
                    lock (gate)
                    {
                        output.Append(prefix).Append(buffer, 0, count);
                        if (output.Length > MaximumOutputCharacters)
                        {
                            output.Remove(0, output.Length - MaximumOutputCharacters);
                            truncated = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
        }
        var drains = Task.WhenAll(Drain(process.StandardOutput, ""), Drain(process.StandardError, "[stderr] "));
        using var cancellation = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException
                or System.ComponentModel.Win32Exception) { }
        });
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await drains.WaitAsync(OutputDrainGrace).ConfigureAwait(false); }
        catch (TimeoutException) { truncated = true; }
        token.ThrowIfCancellationRequested();
        lock (gate)
            return truncated
                ? output.ToString() + "\nThe package preparation's output capture is incomplete."
                : output.ToString();
    }

    private static bool TryParsePackage(string? fileName, out string id, out string version)
    {
        id = "";
        version = "";
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase)) return false;
        var stem = fileName[..^".nupkg".Length];
        foreach (var known in KnownPackageIds)
        {
            var prefix = known + ".";
            if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = stem[prefix.Length..];
            if (!GamesCsharpProjectScaffold.IsSdkVersion(candidate)) return false;
            id = known;
            version = candidate;
            return true;
        }
        return false;
    }

    private static bool PackageFileExists(string feed, string id, string version)
    {
        try
        {
            return File.Exists(Path.Combine(feed, id + "." + version + ".nupkg"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException) { return false; }
    }
}
