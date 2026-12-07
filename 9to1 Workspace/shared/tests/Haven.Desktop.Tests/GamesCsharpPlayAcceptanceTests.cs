using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>
/// Real first-Play proof for C# gameplay: the automatic build path builds a
/// disposable project through the real .NET SDK, and a real .NET-enabled engine
/// then loads that build and runs the scene's C# class. This is opt-in because it
/// starts an SDK and an engine, so an ordinary suite never pays for it. It never
/// touches the owner's project, an installed engine or the network.
/// </summary>
public sealed class GamesCsharpPlayAcceptanceTests
{
    private static string? Engine()
    {
        if (Environment.GetEnvironmentVariable("NINETOONE_GAMES_DOTNET_ENGINE") is { Length: > 0 } explicitPath
            && File.Exists(explicitPath)) return explicitPath;
        return GodotProcessRunner.FindCompatibleExecutable(null, requiresCsharpGameplay: true);
    }

    [Fact]
    public async Task First_play_builds_a_disposable_Csharp_project_and_the_managed_engine_runs_it()
    {
        if (Environment.GetEnvironmentVariable("NINETOONE_GAMES_DOTNET_ACCEPTANCE") != "1")
            Assert.Skip("Opt in with NINETOONE_GAMES_DOTNET_ACCEPTANCE=1; this starts a real SDK and game engine.");
        var engine = Engine();
        if (engine is null) Assert.Skip("No .NET-enabled game engine is installed or discoverable on this machine.");
        if (!GodotProcessRunner.SupportsCsharpGameplay(engine))
            Assert.Skip("The selected engine does not ship its managed runtime beside the executable.");
        var dotnet = GamesCsharpBuildRunner.FindDotNet();
        if (dotnet is null) Assert.Skip("No .NET SDK is installed on this machine.");
        var root = Path.Combine(Path.GetTempPath(), "games-csharp-acceptance-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(Path.GetTempPath(), "games-csharp-acceptance-cache-" + Guid.NewGuid().ToString("N"));
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var previousCache = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "project.godot"), """
                ; Engine configuration file.
                config_version=5

                [application]

                config/name="CSharp Play Acceptance"
                run/main_scene="res://main.tscn"

                [dotnet]

                project/assembly_name="Probe"

                [rendering]

                renderer/rendering_method="gl_compatibility"
                """, utf8);
            File.WriteAllText(Path.Combine(root, "main.tscn"), """
                [gd_scene load_steps=2 format=3]

                [ext_resource type="Script" path="res://Probe.cs" id="1"]

                [node name="Probe" type="Node2D"]
                script = ExtResource("1")
                """, utf8);
            File.WriteAllText(Path.Combine(root, "Probe.cs"), """
                using Godot;

                public partial class Probe : Node2D
                {
                    public override void _Ready() => GD.Print("NINE_TO_ONE_GAMES_CSHARP_READY");
                }
                """, utf8);
            File.WriteAllText(Path.Combine(root, "Probe.csproj"), """
                <Project Sdk="Godot.NET.Sdk/4.7.2">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>Probe</AssemblyName>
                  </PropertyGroup>
                </Project>
                """, utf8);
            // The project names no package source at all, and the package cache
            // starts empty: exactly the first-Play shape that cannot resolve its
            // SDK by itself. Preparation must fill that cache from the engine's
            // own bundled packages without editing this project.
            File.WriteAllText(Path.Combine(root, "NuGet.Config"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n" +
                "    <clear />\n  </packageSources>\n</configuration>\n", utf8);
            Directory.CreateDirectory(cache);
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", cache);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(4));
            Assert.False(GamesCsharpPackageCache.IsSeeded(cache, GamesCsharpPackageCache.RequiredPackages(
                GodotProcessRunner.ManagedPackageFeed(engine))));
            var build = await new GamesCsharpBuildRunner().BuildAsync(dotnet, root, "Probe.csproj", engine,
                token: deadline.Token);
            Assert.False(build.OutputTruncated);
            Assert.True(build.ExitCode == 0, build.Output);
            var assembly = Path.Combine(root, ".godot", "mono", "temp", "bin", "Debug", "Probe.dll");
            Assert.True(File.Exists(assembly), "The automatic build did not produce the project assembly. " + build.Output);
            var assemblyBytes = new FileInfo(assembly).Length;

            var runner = new GodotProcessRunner();
            string playOutput;
            try
            {
                // The game owns its loop until it is stopped; stop as soon as the
                // C# class prints its marker, then inspect the captured output.
                var observed = new ObservedProgress(text =>
                {
                    if (text.Contains("NINE_TO_ONE_GAMES_CSHARP_READY", StringComparison.Ordinal)) runner.Stop();
                });
                var play = await runner.RunAsync(engine, root, GodotLaunchMode.Run, observed, deadline.Token);
                playOutput = play.Output;
                Assert.DoesNotContain("No loader found for resource", play.Output, StringComparison.Ordinal);
                Assert.Contains("NINE_TO_ONE_GAMES_CSHARP_READY", play.Output, StringComparison.Ordinal);
            }
            finally { runner.Stop(); }
            if (Environment.GetEnvironmentVariable("NINETOONE_GAMES_DOTNET_EVIDENCE") is { Length: > 0 } evidence)
            {
                var seeded = GamesCsharpPackageCache.IsSeeded(cache, GamesCsharpPackageCache.RequiredPackages(
                    GodotProcessRunner.ManagedPackageFeed(engine)));
                File.WriteAllText(evidence, "engine: " + engine + "\ndotnet: " + dotnet +
                    "\nassembly: " + assembly + " (" + assemblyBytes + " bytes)\n" +
                    "\n[cold package cache]\n" + cache + "\n" +
                    (seeded ? "seeded by the automatic build\n" : "not seeded\n") +
                    "\n[automatic first-Play build]\n" + build.Output + "\n[managed engine play]\n" + playOutput + "\n", utf8);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", previousCache);
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(cache, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Csharp_gameplay_prefers_the_packaged_managed_engine_over_a_saved_ordinary_engine()
    {
        if (Environment.GetEnvironmentVariable("NINETOONE_GAMES_DOTNET_ACCEPTANCE") != "1")
            Assert.Skip("Opt in with NINETOONE_GAMES_DOTNET_ACCEPTANCE=1; this inspects a real engine installation.");
        var ordinary = Environment.GetEnvironmentVariable("NINETOONE_GAMES_ORDINARY_ENGINE");
        if (string.IsNullOrEmpty(ordinary) || !File.Exists(ordinary))
            Assert.Skip("Point NINETOONE_GAMES_ORDINARY_ENGINE at an installed ordinary (non-.NET) engine build.");
        if (GodotProcessRunner.SupportsCsharpGameplay(ordinary))
            Assert.Skip("The saved engine already ships its managed runtime, so it is not an ordinary build.");
        var packaged = GodotProcessRunner.FindCompatibleExecutable(ordinary, requiresCsharpGameplay: true);
        if (packaged is null) Assert.Skip("No compatible engine is packaged beside this app on this machine.");
        Assert.NotEqual(ordinary, packaged);
        Assert.True(GodotProcessRunner.SupportsCsharpGameplay(packaged));
        // The saved choice itself is preserved for an ordinary project.
        Assert.Equal(ordinary, GodotProcessRunner.FindCompatibleExecutable(ordinary, requiresCsharpGameplay: false));
    }

    private sealed class ObservedProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
