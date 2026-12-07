using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

/// <summary>
/// Opt-in qualification against a real .NET-enabled engine distribution: a
/// disposable game project whose own package sources name no feed and whose
/// package cache starts empty. It runs the production build path with the real
/// installed SDK and the distribution's real bundled packages. It is skipped
/// unless NINE_TO_ONE_GAMES_ENGINE names that engine executable, so the normal
/// suite never starts a build, reads a package feed or writes a package cache.
/// A passing run is build admission only: it is not a native Play, GPU or ARM64
/// acceptance.
/// </summary>
public sealed class GamesCsharpColdCacheProbe
{
    [Fact]
    public async Task A_first_build_from_a_cold_cache_resolves_the_distributions_own_SDK()
    {
        var engine = Environment.GetEnvironmentVariable("NINE_TO_ONE_GAMES_ENGINE");
        if (string.IsNullOrWhiteSpace(engine) || !File.Exists(engine))
            Assert.Skip("Opt-in qualification: set NINE_TO_ONE_GAMES_ENGINE to a .NET-enabled engine executable.");
        var feed = GodotProcessRunner.ManagedPackageFeed(engine!);
        if (feed is null) Assert.Skip("This engine distribution ships no managed package feed.");
        var packages = GamesCsharpPackageCache.RequiredPackages(feed);
        Assert.NotEmpty(packages);
        var dotnet = GamesCsharpBuildRunner.FindDotNet();
        Assert.NotNull(dotnet);
        var sdk = GamesCsharpBuildRunner.FindCsharpSdkVersion(engine);
        Assert.NotNull(sdk);
        var framework = GamesCsharpBuildRunner.FindTargetFramework(dotnet);
        Assert.NotNull(framework);
        var root = Path.Combine(Path.GetTempPath(), "games-cold-project-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(Path.GetTempPath(), "games-cold-cache-" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(cache);
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", cache);
        try
        {
            // A disposable project shaped like a Games-created one: the engine's
            // project file, one C# gameplay script, and package sources that name
            // no feed at all.
            File.WriteAllText(Path.Combine(root, "project.godot"),
                "config_version=5\n\n[application]\nconfig/name=\"ColdPlay\"\n" +
                "run/main_scene=\"res://main.tscn\"\n\n[dotnet]\nproject/assembly_name=\"ColdPlay\"\n");
            File.WriteAllText(Path.Combine(root, "main.tscn"),
                "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://Player.cs\" id=\"1\"]\n" +
                "[node name=\"Player\" type=\"Node2D\"]\nscript = ExtResource(\"1\")\n");
            File.WriteAllText(Path.Combine(root, "Player.cs"),
                "using Godot;\npublic partial class Player : Node2D { public override void _Ready() { } }\n");
            File.WriteAllText(Path.Combine(root, "ColdPlay.csproj"),
                "<Project Sdk=\"Godot.NET.Sdk/" + sdk + "\">\n  <PropertyGroup>\n" +
                "    <TargetFramework>" + framework + "</TargetFramework>\n" +
                "    <AssemblyName>ColdPlay</AssemblyName>\n  </PropertyGroup>\n</Project>\n");
            var config = Path.Combine(root, "NuGet.Config");
            File.WriteAllText(config, "<configuration><packageSources><clear/></packageSources></configuration>\n");
            var before = File.ReadAllText(config);
            Assert.False(GamesCsharpPackageCache.IsSeeded(cache, packages));
            var result = await new GamesCsharpBuildRunner().BuildAsync(dotnet!, root, "ColdPlay.csproj", engine,
                token: TestContext.Current.CancellationToken);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Contains("Build succeeded", result.Output, StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllText(config));
            Assert.True(File.Exists(Path.Combine(root, ".godot", "mono", "temp", "bin", "Debug", "ColdPlay.dll")), result.Output);
            Assert.True(GamesCsharpPackageCache.IsSeeded(cache, packages));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", previous);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            try { Directory.Delete(cache, recursive: true); } catch (IOException) { }
        }
    }
}
