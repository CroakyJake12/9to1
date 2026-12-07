using System.Text;
using System.Xml.Linq;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

/// <summary>
/// A first Play resolves the project's SDK before the project itself is
/// restored, so an offline project with no package source cannot start even when
/// the engine distribution ships that exact SDK package. These checks cover the
/// non-destructive preparation of the package cache the build resolves from.
/// They use disposable fixtures: no project, engine, SDK or network is touched,
/// and the only build command is a stand-in script that writes its own file.
/// </summary>
public sealed class GamesCsharpPackageCacheTests
{
    private static readonly string[] PackageIds =
        ["Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor"];

    [Fact]
    public void A_distribution_feed_names_the_exact_packages_at_the_newest_version_group()
    {
        using var feed = new FeedFixture();
        feed.Package("Godot.NET.Sdk", "4.6.0");
        feed.Package("GodotSharp", "4.6.0");
        feed.Package("Godot.NET.Sdk", "4.7.2");
        feed.Package("GodotSharp", "4.7.2");
        feed.Package("GodotSharpEditor", "4.7.2");
        feed.Package("Godot.SourceGenerators", "4.7.2");
        feed.Symbols("GodotSharp", "4.7.2");
        var packages = GamesCsharpPackageCache.RequiredPackages(feed.Root);
        Assert.Equal(PackageIds, packages.Select(package => package.Id));
        Assert.All(packages, package => Assert.Equal("4.7.2", package.Version));
    }

    [Fact]
    public void A_feed_without_the_SDK_package_is_not_a_managed_distribution()
    {
        using var feed = new FeedFixture();
        feed.Package("GodotSharp", "4.7.2");
        Assert.Empty(GamesCsharpPackageCache.RequiredPackages(feed.Root));
        Assert.Empty(GamesCsharpPackageCache.RequiredPackages(null));
        Assert.Empty(GamesCsharpPackageCache.RequiredPackages("relative/feed"));
        Assert.Empty(GamesCsharpPackageCache.RequiredPackages(Path.Combine(feed.Root, "missing")));
    }

    [Fact]
    public void The_cache_is_the_configured_absolute_folder_or_the_user_global_folder()
    {
        Assert.Equal(Path.Combine(Path.GetTempPath(), "9to1-packages"),
            GamesCsharpPackageCache.CacheDirectoryFor(Path.Combine(Path.GetTempPath(), "9to1-packages"),
                Path.Combine(Path.GetTempPath(), "home")));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "home", ".nuget", "packages"),
            GamesCsharpPackageCache.CacheDirectoryFor("relative/cache", Path.Combine(Path.GetTempPath(), "home")));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "home", ".nuget", "packages"),
            GamesCsharpPackageCache.CacheDirectoryFor("", Path.Combine(Path.GetTempPath(), "home")));
        Assert.Null(GamesCsharpPackageCache.CacheDirectoryFor(null, null));
        Assert.Null(GamesCsharpPackageCache.CacheDirectoryFor("cache", "home"));
    }

    [Fact]
    public void A_package_counts_only_once_NuGet_has_finished_writing_it()
    {
        using var cache = new CacheFixture();
        var packages = new[] { new CsharpPackage("Godot.NET.Sdk", "4.7.2"), new CsharpPackage("GodotSharp", "4.7.2") };
        Assert.False(GamesCsharpPackageCache.IsSeeded(cache.Root, packages));
        cache.Package("Godot.NET.Sdk", "4.7.2");
        Assert.False(GamesCsharpPackageCache.IsSeeded(cache.Root, packages));
        cache.Package("GodotSharp", "4.7.2");
        Assert.True(GamesCsharpPackageCache.IsSeeded(cache.Root, packages));
        cache.Incomplete("GodotSharpEditor", "4.7.2");
        Assert.False(GamesCsharpPackageCache.IsSeeded(cache.Root,
            [.. packages, new CsharpPackage("GodotSharpEditor", "4.7.2")]));
        Assert.False(GamesCsharpPackageCache.IsSeeded(cache.Root, []));
        Assert.False(GamesCsharpPackageCache.IsSeeded("relative", packages));
    }

    [Fact]
    public void The_seed_project_downloads_exactly_the_distributions_packages()
    {
        var packages = PackageIds.Select(id => new CsharpPackage(id, "4.7.2")).ToArray();
        var document = GamesCsharpPackageCache.SeedProject(packages, "net10.0");
        var project = document.Root!;
        Assert.Equal("Project", project.Name.LocalName);
        Assert.Equal("Microsoft.NET.Sdk", project.Attribute("Sdk")!.Value);
        Assert.Equal("net10.0", project.Descendants("TargetFramework").Single().Value);
        var downloads = project.Descendants("PackageDownload").ToArray();
        Assert.Equal(PackageIds, downloads.Select(element => element.Attribute("Include")!.Value));
        Assert.All(downloads, element => Assert.Equal("[4.7.2]", element.Attribute("Version")!.Value));
        Assert.Throws<InvalidDataException>(() => GamesCsharpPackageCache.SeedProject([], "net10.0"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpPackageCache.SeedProject(
            [new CsharpPackage("Unrelated.Package", "4.7.2")], "net10.0"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpPackageCache.SeedProject(
            [new CsharpPackage("Godot.NET.Sdk", "../../etc")], "net10.0"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpPackageCache.SeedProject(packages, "net10.0\"><x"));
    }

    [Fact]
    public void The_seed_config_clears_lower_priority_sources_and_names_only_the_bundle()
    {
        var feed = Path.Combine(Path.GetTempPath(), "games & bundle", "<engine>");
        var config = GamesCsharpPackageCache.SeedConfig(feed);
        var text = config.ToString();
        Assert.Contains("&amp;", text, StringComparison.Ordinal);
        Assert.Contains("&lt;engine&gt;", text, StringComparison.Ordinal);
        var sources = config.Root!.Element("packageSources")!;
        Assert.Equal("clear", sources.Elements().First().Name.LocalName);
        Assert.Equal("BundledEngine", sources.Elements().Last().Attribute("key")!.Value);
        Assert.Equal(feed, XDocument.Parse(text).Root!.Element("packageSources")!
            .Elements("add").Single().Attribute("value")!.Value);
    }

    [Fact]
    public async Task A_cold_cache_is_filled_from_the_bundle_before_the_project_build()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The stand-in build command is a POSIX script.");
        using var feed = new FeedFixture();
        foreach (var id in PackageIds) feed.Package(id, "4.7.2");
        using var fixture = new BuildFixture(feed);
        fixture.Script("""
            log="__LOG__"
            printf 'cwd=%s args=%s packages=%s\n' "$PWD" "$*" "$NUGET_PACKAGES" >> "$log"
            if [ "$1" = restore ]; then
              for package in godot.net.sdk godot.sourcegenerators godotsharp godotsharpeditor; do
                mkdir -p "$NUGET_PACKAGES/$package/4.7.2"
                : > "$NUGET_PACKAGES/$package/4.7.2/.nupkg.metadata"
              done
              echo 'Restored Seed.csproj.'
            else
              echo 'Build succeeded.'
            fi
            exit 0
            """);
        var before = fixture.Snapshot();
        var result = await new GamesCsharpBuildRunner().BuildAsync(fixture.Dotnet, fixture.Root, "Game.csproj",
            fixture.Engine, token: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Build succeeded.", result.Output, StringComparison.Ordinal);
        var invocations = fixture.Invocations();
        Assert.Equal(2, invocations.Length);
        Assert.StartsWith("cwd=", invocations[0], StringComparison.Ordinal);
        Assert.Contains("args=restore Seed.csproj", invocations[0], StringComparison.Ordinal);
        Assert.Contains("packages=" + fixture.Cache, invocations[0], StringComparison.Ordinal);
        Assert.Contains("args=build Game.csproj", invocations[1], StringComparison.Ordinal);
        var seedRoot = invocations[0]["cwd=".Length..invocations[0].IndexOf(" args=", StringComparison.Ordinal)];
        Assert.NotEqual(fixture.Root, seedRoot);
        Assert.False(Directory.Exists(seedRoot));
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task A_cache_that_already_has_the_packages_builds_without_preparing_them_again()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The stand-in build command is a POSIX script.");
        using var feed = new FeedFixture();
        foreach (var id in PackageIds) feed.Package(id, "4.7.2");
        using var fixture = new BuildFixture(feed);
        fixture.SeedCache();
        fixture.Script("""
            printf 'cwd=%s args=%s\n' "$PWD" "$*" >> "__LOG__"
            echo 'Build succeeded.'
            exit 0
            """);
        var result = await new GamesCsharpBuildRunner().BuildAsync(fixture.Dotnet, fixture.Root, "Game.csproj",
            fixture.Engine, token: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Build succeeded.", result.Output.Trim());
        var invocation = Assert.Single(fixture.Invocations());
        Assert.Contains("args=build Game.csproj", invocation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_preparation_is_reported_beside_the_builds_own_result()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The stand-in build command is a POSIX script.");
        using var feed = new FeedFixture();
        foreach (var id in PackageIds) feed.Package(id, "4.7.2");
        using var fixture = new BuildFixture(feed);
        fixture.Script("""
            printf 'args=%s\n' "$*" >> "__LOG__"
            if [ "$1" = restore ]; then
              echo 'error MSB4236: the SDK could not be found.' >&2
              exit 1
            fi
            echo 'error MSB4236: The SDK could not be found.' >&2
            exit 1
            """);
        var before = fixture.Snapshot();
        var result = await new GamesCsharpBuildRunner().BuildAsync(fixture.Dotnet, fixture.Root, "Game.csproj",
            fixture.Engine, token: TestContext.Current.CancellationToken);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("could not be prepared", result.Output, StringComparison.Ordinal);
        Assert.Contains("MSB4236", result.Output, StringComparison.Ordinal);
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task A_distribution_without_a_feed_builds_the_project_as_it_always_did()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("The stand-in build command is a POSIX script.");
        using var fixture = new BuildFixture(null);
        fixture.Script("""
            printf 'args=%s\n' "$*" >> "__LOG__"
            echo 'Build succeeded.'
            exit 0
            """);
        var result = await new GamesCsharpBuildRunner().BuildAsync(fixture.Dotnet, fixture.Root, "Game.csproj",
            fixture.Engine, token: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        var invocation = Assert.Single(fixture.Invocations());
        Assert.Contains("args=build Game.csproj", invocation, StringComparison.Ordinal);
    }

    private sealed class FeedFixture : IDisposable
    {
        private readonly string _engine = Path.Combine(Path.GetTempPath(), "games-engine-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(_engine, GodotProcessRunner.ManagedRuntimeDirectory, "Tools", "nupkgs");
        public string Executable => Path.Combine(_engine, "godot");
        public FeedFixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Executable, "");
        }
        public void Package(string id, string version) => File.WriteAllText(Path.Combine(Root, id + "." + version + ".nupkg"), "");
        public void Symbols(string id, string version) => File.WriteAllText(Path.Combine(Root, id + "." + version + ".snupkg"), "");
        public void Dispose() => Directory.Delete(_engine, recursive: true);
    }

    private sealed class CacheFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "games-cache-" + Guid.NewGuid().ToString("N"));
        public CacheFixture() => Directory.CreateDirectory(Root);
        public void Package(string id, string version)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Root, id.ToLowerInvariant(), version)).FullName;
            File.WriteAllText(Path.Combine(folder, ".nupkg.metadata"), "{}");
        }
        public void Incomplete(string id, string version) =>
            Directory.CreateDirectory(Path.Combine(Root, id.ToLowerInvariant(), version));
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class BuildFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "games-prepare-" + Guid.NewGuid().ToString("N"));
        public string Cache => Path.Combine(Root, "packages");
        public string Dotnet => Path.Combine(Root, "dotnet");
        public string Log => Path.Combine(Root, "invocations.txt");
        public string Engine { get; }
        private readonly Dictionary<string, string> _previous = new();
        public BuildFixture(FeedFixture? engine)
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Cache);
            Directory.CreateDirectory(Path.Combine(Root, "sdk", "10.0.301"));
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n");
            File.WriteAllText(Path.Combine(Root, "Game.csproj"),
                "<Project Sdk=\"Godot.NET.Sdk/4.7.2\"><PropertyGroup>" +
                "<TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
            File.WriteAllText(Path.Combine(Root, "NuGet.Config"),
                "<configuration><packageSources><clear/></packageSources></configuration>\n");
            Engine = engine?.Executable ?? Path.Combine(Root, "engine", "godot");
            Previous("NUGET_PACKAGES");
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", Cache);
        }
        private void Previous(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (value is not null) _previous[name] = value;
        }
        public void SeedCache()
        {
            foreach (var id in PackageIds)
            {
                var folder = Directory.CreateDirectory(Path.Combine(Cache, id.ToLowerInvariant(), "4.7.2")).FullName;
                File.WriteAllText(Path.Combine(folder, ".nupkg.metadata"), "{}");
            }
        }
        public void Script(string body)
        {
            var text = "#!/bin/sh\n" + body.Replace("__LOG__", Log, StringComparison.Ordinal) + "\n";
            File.WriteAllText(Dotnet, text);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        public string Snapshot()
        {
            var snapshot = new StringBuilder();
            foreach (var name in new[] { "project.godot", "Game.csproj", "NuGet.Config" })
            {
                var path = Path.Combine(Root, name);
                snapshot.Append(name).Append('=').Append(File.ReadAllText(path)).Append('\n');
            }
            return snapshot.ToString();
        }
        public string[] Invocations() => File.Exists(Log)
            ? File.ReadAllLines(Log).Where(line => line.Length > 0).ToArray()
            : [];
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", _previous.GetValueOrDefault("NUGET_PACKAGES"));
            Directory.Delete(Root, recursive: true);
        }
    }
}
