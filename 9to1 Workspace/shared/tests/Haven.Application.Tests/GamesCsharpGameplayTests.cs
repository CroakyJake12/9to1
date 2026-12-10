using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

/// <summary>
/// C# gameplay admission is decided by the project's own files and by the engine
/// distribution's real managed runtime. These checks use disposable fixtures only:
/// no project, engine or SDK on this machine is started or modified.
/// </summary>
public sealed class GamesCsharpGameplayTests
{
    private static GodotProjectSnapshot Snapshot(params string[] relativePaths) =>
        new(Path.Combine(Path.GetTempPath(), "games-csharp-project"), "Game", null,
            relativePaths.Select(path => new GodotProjectFile(path, GodotFileKind.Script, 16, true)).ToArray(), false);

    [Fact]
    public void A_project_without_Csharp_files_or_a_Csharp_project_keeps_its_existing_engine()
    {
        var project = Snapshot("main.tscn", "player.gd", "icon.png", "project.godot");
        Assert.False(GamesCsharpGameplay.IsGameplayProject(project));
        Assert.Null(GamesCsharpGameplay.LocateProject(project).RelativePath);
        Assert.False(GamesCsharpGameplay.LocateProject(project).Ambiguous);
    }

    [Fact]
    public void A_Csharp_gameplay_source_or_project_file_needs_the_managed_runtime()
    {
        Assert.True(GamesCsharpGameplay.IsGameplayProject(Snapshot("Player.cs")));
        Assert.True(GamesCsharpGameplay.IsGameplayProject(Snapshot("Game.csproj")));
        Assert.True(GamesCsharpGameplay.IsGameplayProject(Snapshot("Player.CS", "Game.CSPROJ")));
    }

    [Fact]
    public void A_project_root_Csharp_project_file_wins_over_nested_ones()
    {
        var selection = GamesCsharpGameplay.LocateProject(
            Snapshot("Player.cs", "tools/Build.csproj", "Game.csproj", "content/other.csproj"));
        Assert.Equal("Game.csproj", selection.RelativePath);
        Assert.Equal(3, selection.Candidates.Count);
        Assert.False(selection.Ambiguous);
    }

    [Fact]
    public void A_single_nested_project_file_is_used_when_the_project_root_has_none()
    {
        var selection = GamesCsharpGameplay.LocateProject(Snapshot("Player.cs", "source/Game.csproj"));
        Assert.Equal("source/Game.csproj", selection.RelativePath);
        Assert.False(selection.Ambiguous);
    }

    [Fact]
    public void Several_nested_project_files_are_an_honest_choice_rather_than_a_guessed_build()
    {
        var selection = GamesCsharpGameplay.LocateProject(
            Snapshot("Player.cs", "one/Game.csproj", "two/Game.csproj"));
        Assert.Null(selection.RelativePath);
        Assert.True(selection.Ambiguous);
        Assert.Equal(["one/Game.csproj", "two/Game.csproj"], selection.Candidates);
    }

    [Fact]
    public void Several_project_root_files_are_also_an_honest_choice()
    {
        var selection = GamesCsharpGameplay.LocateProject(Snapshot("Game.csproj", "Tools.csproj", "tools/Third.csproj"));
        Assert.Null(selection.RelativePath);
        Assert.True(selection.Ambiguous);
        Assert.Equal(3, selection.Candidates.Count);
    }

    [Fact]
    public void A_linked_launcher_resolves_to_the_distribution_that_ships_the_managed_runtime()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("A file symbolic link needs an elevated Windows profile.");
        using var fixture = new EngineFixture(managed: true);
        var link = Path.Combine(fixture.Root, "linked-godot");
        File.CreateSymbolicLink(link, fixture.Executable);
        Assert.True(GodotProcessRunner.SupportsCsharpGameplay(link));
    }

    [Fact]
    public void An_ordinary_engine_build_has_no_managed_runtime_even_with_the_same_version()
    {
        using var fixture = new EngineFixture(managed: false);
        Assert.False(GodotProcessRunner.SupportsCsharpGameplay(fixture.Executable));
        Assert.False(GodotProcessRunner.SupportsCsharpGameplay(Path.Combine(fixture.Root, "missing-godot")));
        Assert.False(GodotProcessRunner.SupportsCsharpGameplay("godot"));
    }

    [Fact]
    public void A_saved_ordinary_engine_is_preserved_for_an_ordinary_project()
    {
        using var ordinary = new EngineFixture(managed: false);
        Assert.Equal(ordinary.Executable,
            GodotProcessRunner.FindCompatibleExecutable(ordinary.Executable, requiresCsharpGameplay: false,
                Array.Empty<string>()));
    }

    [Fact]
    public void Csharp_gameplay_uses_a_compatible_candidate_instead_of_a_saved_ordinary_engine()
    {
        using var ordinary = new EngineFixture(managed: false);
        using var compatible = new EngineFixture(managed: true);
        Assert.Equal(compatible.Executable, GodotProcessRunner.FindCompatibleExecutable(
            ordinary.Executable, requiresCsharpGameplay: true, [compatible.Executable]));
    }

    [Fact]
    public void A_saved_engine_that_already_ships_the_managed_runtime_is_used_as_it_is()
    {
        using var compatible = new EngineFixture(managed: true);
        using var other = new EngineFixture(managed: true);
        Assert.Equal(compatible.Executable, GodotProcessRunner.FindCompatibleExecutable(
            compatible.Executable, requiresCsharpGameplay: true, [other.Executable]));
    }

    [Fact]
    public void Csharp_gameplay_with_no_compatible_engine_is_reported_rather_than_substituted()
    {
        using var ordinary = new EngineFixture(managed: false);
        Assert.Null(GodotProcessRunner.FindCompatibleExecutable(
            ordinary.Executable, requiresCsharpGameplay: true, Array.Empty<string>()));
    }

    [Fact]
    public void The_build_command_is_serial_debug_and_project_contained()
    {
        using var fixture = new BuildFixture();
        var info = GamesCsharpBuildRunner.Prepare(fixture.Dotnet, fixture.Root, "Game.csproj");
        Assert.Equal(fixture.Dotnet, info.FileName);
        Assert.Equal(fixture.Root, info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
        Assert.Equal(["build", "Game.csproj", "--nologo", "--disable-build-servers",
            "-c", "Debug", "-m:1", "-p:UseSharedCompilation=false"], info.ArgumentList);
        Assert.Equal("1", info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("1", info.Environment["DOTNET_NOLOGO"]);
    }

    [Fact]
    public void An_engine_that_ships_its_own_SDK_feed_adds_it_without_replacing_project_sources()
    {
        using var fixture = new BuildFixture();
        using var bundled = new EngineFixture(managed: true, feed: true);
        var info = GamesCsharpBuildRunner.Prepare(fixture.Dotnet, fixture.Root, "Game.csproj", bundled.Executable);
        Assert.Equal("-p:RestoreAdditionalProjectSources=" +
            Path.Combine(bundled.Root, GodotProcessRunner.ManagedRuntimeDirectory, "Tools", "nupkgs"),
            info.ArgumentList[^1]);
        using var plain = new EngineFixture(managed: true);
        Assert.Equal(8, GamesCsharpBuildRunner.Prepare(
            fixture.Dotnet, fixture.Root, "Game.csproj", plain.Executable).ArgumentList.Count);
    }

    [Theory]
    [InlineData("../outside.csproj")]
    [InlineData("/etc/Game.csproj")]
    [InlineData("sub/../Game.csproj")]
    [InlineData("Player.cs")]
    [InlineData("source\\Game.csproj")]
    public void The_build_refuses_a_path_outside_the_project_or_a_non_project_file(string projectFile)
    {
        using var fixture = new BuildFixture();
        Assert.Throws<InvalidDataException>(() =>
            GamesCsharpBuildRunner.Prepare(fixture.Dotnet, fixture.Root, projectFile));
    }

    [Fact]
    public void The_build_refuses_a_missing_project_file_or_a_missing_SDK()
    {
        using var fixture = new BuildFixture();
        Assert.Throws<FileNotFoundException>(() => GamesCsharpBuildRunner.Prepare(
            fixture.Dotnet, fixture.Root, "Missing.csproj"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpBuildRunner.Prepare(
            Path.Combine(fixture.Root, "missing-dotnet"), fixture.Root, "Game.csproj"));
    }

    [Fact]
    public void A_compiler_path_inside_the_project_becomes_a_navigable_project_source()
    {
        var root = Path.Combine(Path.GetTempPath(), "games-csharp-root");
        var report = GodotDiagnostics.Parse(
            Path.Combine(root, "Scripts", "Player.cs") + "(14,7): error CS1002: ; expected [Game.csproj]\n" +
            Path.Combine(Path.GetDirectoryName(root)!, "Outside.cs") + "(2,3): warning CS0168: Unused variable\n",
            root);
        Assert.Equal("Scripts/Player.cs", report.Diagnostics[0].RelativePath);
        Assert.Equal(14, report.Diagnostics[0].Line);
        Assert.Null(report.Diagnostics[1].RelativePath);
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
    }

    private sealed class EngineFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "games-engine-" + Guid.NewGuid().ToString("N"));
        public string Executable => Path.Combine(Root, "godot");
        public EngineFixture(bool managed, bool feed = false)
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Executable, "#!/bin/sh\nexit 0\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (!managed) return;
            var api = Path.Combine(Root, GodotProcessRunner.ManagedRuntimeDirectory, "Api", "Release");
            Directory.CreateDirectory(api);
            File.WriteAllText(Path.Combine(api, "GodotSharp.dll"), "fixture");
            if (feed) Directory.CreateDirectory(Path.Combine(Root, GodotProcessRunner.ManagedRuntimeDirectory, "Tools", "nupkgs"));
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class BuildFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "games-build-" + Guid.NewGuid().ToString("N"));
        public string Dotnet => Path.Combine(Root, "dotnet");
        public BuildFixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n");
            File.WriteAllText(Path.Combine(Root, "Game.csproj"),
                "<Project Sdk=\"Godot.NET.Sdk/4.7.2\"><PropertyGroup>" +
                "<TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
            File.WriteAllText(Dotnet, "#!/bin/sh\nexit 0\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
