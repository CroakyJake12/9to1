using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

/// <summary>
/// A C# gameplay script needs a C# project file and a project.godot assembly
/// name before the engine can load it. These checks use disposable fixtures only:
/// no project, engine or SDK on this machine is started or modified.
/// </summary>
public sealed class GamesCsharpProjectScaffoldTests
{
    private static GodotProjectSnapshot Snapshot(params string[] relativePaths) =>
        new(Path.Combine(Path.GetTempPath(), "games-csharp-scaffold"), "Game", null,
            relativePaths.Select(path => new GodotProjectFile(path, GodotFileKind.Script, 16, true)).ToArray(), false);

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-csharp-scaffold-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public string Config => Path.Combine(Project, "project.godot");
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public Rig(string config = "config_version=5\n\n[application]\n\nconfig/name=\"Beach Ball\"\nrun/main_scene=\"res://main.tscn\"\n\n[rendering]\n\nrenderer/rendering_method=\"gl_compatibility\"\n")
        {
            Directory.CreateDirectory(Project);
            File.WriteAllText(Config, config);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public void Only_a_project_with_Csharp_gameplay_and_no_project_file_needs_the_addition()
    {
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(Snapshot("main.tscn", "player.gd")));
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(Snapshot("Player.cs", "Game.csproj")));
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(Snapshot("Player.cs", "one.csproj", "two.csproj")));
        Assert.Equal(GamesCsharpScaffoldDecision.Needed, GamesCsharpProjectScaffold.Decide(Snapshot("Player.cs", "main.tscn")));
        // The authoring route that just wrote the script decides even before the
        // refreshed listing contains it.
        Assert.Equal(GamesCsharpScaffoldDecision.Needed, GamesCsharpProjectScaffold.Decide(Snapshot("main.tscn"), "player.cs"));
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(Snapshot("main.tscn"), "player.gd"));
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(Snapshot("Player.cs", "Game.csproj"), "player.cs"));
        // A capped file list cannot prove the project lacks a project file.
        var capped = Snapshot("Player.cs") with { Truncated = true };
        Assert.Equal(GamesCsharpScaffoldDecision.ProjectListTruncated, GamesCsharpProjectScaffold.Decide(capped));
    }

    [Fact]
    public void Assembly_names_are_CLR_identifiers_derived_from_the_project_name()
    {
        Assert.Equal("Beach_Ball", GamesCsharpProjectScaffold.AssemblyName("Beach Ball"));
        Assert.Equal("Beach_Ball", GamesCsharpProjectScaffold.AssemblyName("  Beach   Ball  "));
        Assert.Equal("Game9to1", GamesCsharpProjectScaffold.AssemblyName("9to1"));
        Assert.Equal("Game", GamesCsharpProjectScaffold.AssemblyName(""));
        Assert.Equal("Game", GamesCsharpProjectScaffold.AssemblyName(null));
        Assert.Equal("Project", GamesCsharpProjectScaffold.AssemblyName("\"Project\""));
        Assert.Equal(64, GamesCsharpProjectScaffold.AssemblyName(new string('a', 200)).Length);

        Assert.True(GamesCsharpProjectScaffold.IsAssemblyName("Beach_Ball"));
        Assert.True(GamesCsharpProjectScaffold.IsAssemblyName("_probe"));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName(""));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName("9to1"));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName("Beach Ball"));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName("Beach\"Ball"));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName("../Ball"));
        Assert.False(GamesCsharpProjectScaffold.IsAssemblyName(new string('a', 65)));
    }

    [Fact]
    public void The_dotnet_section_is_added_and_the_declared_name_is_never_replaced()
    {
        const string configuration = "config_version=5\n\n[application]\n\nconfig/name=\"Beach Ball\"\n";
        var added = GamesCsharpProjectScaffold.EnsureDotnetSection(configuration, "Beach_Ball");
        Assert.Equal(configuration + "\n[dotnet]\n\nproject/assembly_name=\"Beach_Ball\"\n", added);
        Assert.Equal("Beach_Ball", GamesCsharpProjectScaffold.FindAssemblyName(added));
        // Adding the same name again changes no bytes.
        Assert.Equal(added, GamesCsharpProjectScaffold.EnsureDotnetSection(added, "Beach_Ball"));
        // The existing sections are unchanged, not rewritten.
        Assert.Contains(configuration, added, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() =>
            GamesCsharpProjectScaffold.EnsureDotnetSection(added, "Other_Name"));
    }

    [Fact]
    public void A_missing_setting_is_added_inside_an_existing_dotnet_section()
    {
        const string configuration = "config_version=5\n\n[dotnet]\n\n[rendering]\n\nrenderer/rendering_method=\"gl_compatibility\"\n";
        var added = GamesCsharpProjectScaffold.EnsureDotnetSection(configuration, "Beach_Ball");
        Assert.Contains("[dotnet]\n\nproject/assembly_name=\"Beach_Ball\"\n\n[rendering]", added);
        Assert.Contains("[rendering]\n\nrenderer/rendering_method=\"gl_compatibility\"\n", added);
        Assert.Equal("Beach_Ball", GamesCsharpProjectScaffold.FindAssemblyName(added));
    }

    [Fact]
    public void Only_the_dotnet_section_declares_the_assembly_name()
    {
        Assert.Null(GamesCsharpProjectScaffold.FindAssemblyName("config_version=5\n[application]\nproject/assembly_name=\"NotThis\"\n"));
        Assert.Null(GamesCsharpProjectScaffold.FindAssemblyName("config_version=5\n[dotnet]\n;project/assembly_name=\"Commented\"\n"));
        Assert.Null(GamesCsharpProjectScaffold.FindAssemblyName("config_version=5\n[dotnet]\nproject/assembly_name=\"Unquoted\n"));
        Assert.Equal("Also_This", GamesCsharpProjectScaffold.FindAssemblyName(
            "config_version=5\n[dotnet]\nproject/assembly_name=\"Also_This\"\n"));
    }

    [Fact]
    public void The_project_file_names_the_engine_SDK_version_and_the_project_assembly()
    {
        var text = GamesCsharpProjectScaffold.ProjectFileText("4.7.2", "net10.0", "Beach_Ball");
        Assert.Contains("<Project Sdk=\"Godot.NET.Sdk/4.7.2\">", text);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", text);
        Assert.Contains("<AssemblyName>Beach_Ball</AssemblyName>", text);
        Assert.EndsWith("</Project>\n", text);
        Assert.DoesNotContain("PackageReference", text);

        Assert.Throws<InvalidDataException>(() => GamesCsharpProjectScaffold.ProjectFileText("4.7.2-rc1", "net10.0", "Beach_Ball"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpProjectScaffold.ProjectFileText("4.7.2", "mono", "Beach_Ball"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpProjectScaffold.ProjectFileText("4.7.2", "net10.0", "../Ball"));
        Assert.Throws<InvalidDataException>(() => GamesCsharpProjectScaffold.ProjectFileText("4.7.2\"/><x", "net10.0", "Beach_Ball"));
    }

    [Fact]
    public async Task A_first_Csharp_script_gains_a_project_file_and_preserves_the_project()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var before = await File.ReadAllTextAsync(rig.Config, token);
        var scaffold = await rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "net10.0", "Beach Ball", token);

        Assert.True(scaffold.ProjectFileCreated);
        Assert.True(scaffold.ProjectUpdated);
        Assert.Equal("Beach_Ball.csproj", scaffold.ProjectFile);
        Assert.Equal("Beach_Ball", scaffold.AssemblyName);
        var file = Path.Combine(rig.Project, "Beach_Ball.csproj");
        Assert.Equal(GamesCsharpProjectScaffold.ProjectFileText("4.7.2", "net10.0", "Beach_Ball"),
            await File.ReadAllTextAsync(file, token));

        var after = await File.ReadAllTextAsync(rig.Config, token);
        Assert.Equal("Beach_Ball", GamesCsharpProjectScaffold.FindAssemblyName(after));
        Assert.Contains(before.TrimEnd('\n'), after, StringComparison.Ordinal);

        // The project is now a C# project the owner can Play; a second pass
        // changes nothing.
        var reopened = await new LocalGodotProjectWorkspace().OpenAsync(rig.Project, token);
        Assert.Equal(GamesCsharpScaffoldDecision.NotNeeded, GamesCsharpProjectScaffold.Decide(reopened));
        var again = await rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "net10.0", "Beach Ball", token);
        Assert.False(again.ProjectFileCreated);
        Assert.False(again.ProjectUpdated);
        Assert.Equal(after, await File.ReadAllTextAsync(rig.Config, token));
        Assert.Equal(GamesCsharpProjectScaffold.ProjectFileText("4.7.2", "net10.0", "Beach_Ball"),
            await File.ReadAllTextAsync(file, token));
    }

    [Fact]
    public async Task An_existing_project_file_is_reused_and_a_declared_assembly_name_wins()
    {
        using var rig = new Rig("config_version=5\n[application]\nconfig/name=\"Beach Ball\"\n\n[dotnet]\nproject/assembly_name=\"Exported\"\n");
        var token = TestContext.Current.CancellationToken;
        await rig.Workspace.CreateSourceAsync(rig.Project, "Exported.csproj", "<Project Sdk=\"Godot.NET.Sdk/4.7.2\" />\n", token);
        var configuration = await File.ReadAllTextAsync(rig.Config, token);

        var scaffold = await rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "net10.0", "Beach Ball", token);
        Assert.False(scaffold.ProjectFileCreated);
        Assert.False(scaffold.ProjectUpdated);
        Assert.Equal("Exported.csproj", scaffold.ProjectFile);
        Assert.Equal(configuration, await File.ReadAllTextAsync(rig.Config, token));
        Assert.False(File.Exists(Path.Combine(rig.Project, "Beach_Ball.csproj")));
    }

    [Fact]
    public async Task An_unusable_declared_assembly_name_is_reported_and_nothing_is_written()
    {
        using var rig = new Rig("config_version=5\n[application]\nconfig/name=\"Beach Ball\"\n\n[dotnet]\nproject/assembly_name=\"../Escape\"\n");
        var token = TestContext.Current.CancellationToken;
        var configuration = await File.ReadAllTextAsync(rig.Config, token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "net10.0", "Beach Ball", token));
        Assert.Equal(configuration, await File.ReadAllTextAsync(rig.Config, token));
        Assert.Empty(Directory.EnumerateFiles(rig.Project, "*.csproj", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task A_project_without_its_engine_file_is_refused()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        File.Delete(rig.Config);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "net10.0", "Beach Ball", token));
        Assert.Empty(Directory.EnumerateFiles(rig.Project, "*", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task An_unverified_SDK_or_framework_writes_no_project_file()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2-rc1", "net10.0", "Beach Ball", token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Workspace.EnsureCsharpProjectAsync(rig.Project, "4.7.2", "mono", "Beach Ball", token));
        Assert.Empty(Directory.EnumerateFiles(rig.Project, "*.csproj", SearchOption.TopDirectoryOnly));
        Assert.Null(GamesCsharpProjectScaffold.FindAssemblyName(await File.ReadAllTextAsync(rig.Config, token)));
    }

    [Fact]
    public void The_engine_bundle_package_feed_names_the_exact_SDK_version()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-sdk-feed-" + Guid.NewGuid().ToString("N"));
        try
        {
            var engine = Path.Combine(root, "engines", "godot", "godot");
            var feed = Path.Combine(root, "engines", "godot", "GodotSharp", "Tools", "nupkgs");
            Directory.CreateDirectory(feed);
            File.WriteAllText(Path.Combine(feed, "Godot.NET.Sdk.4.7.2.nupkg"), "");
            File.WriteAllText(Path.Combine(feed, "Godot.NET.Sdk.4.10.1.nupkg"), "");
            File.WriteAllText(Path.Combine(feed, "GodotSharp.4.10.1.nupkg"), "");
            Directory.CreateDirectory(Path.Combine(root, "engines", "godot", "GodotSharp", "Api", "Debug"));
            File.WriteAllText(Path.Combine(root, "engines", "godot", "GodotSharp", "Api", "Debug", "GodotSharp.dll"), "");

            // The highest bundled version wins, so a project restores the exact
            // package this engine ships rather than an unrelated one.
            Assert.Equal("4.10.1", GamesCsharpBuildRunner.FindCsharpSdkVersion(engine));
            // A distribution without a feed is not given an invented version.
            Assert.Null(GamesCsharpBuildRunner.FindCsharpSdkVersion(Path.Combine(root, "engines", "missing", "godot")));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_installed_SDK_layout_names_the_target_framework()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-dotnet-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var dotnet = Path.Combine(root, "dotnet");
            File.WriteAllText(dotnet, "");
            Directory.CreateDirectory(Path.Combine(root, "sdk", "10.0.301"));
            Directory.CreateDirectory(Path.Combine(root, "sdk", "8.0.404"));
            Assert.Equal("net10.0", GamesCsharpBuildRunner.FindTargetFramework(dotnet));
            // A relative path, a missing SDK or a missing layout is not guessed.
            Assert.Null(GamesCsharpBuildRunner.FindTargetFramework("dotnet"));
            Assert.Null(GamesCsharpBuildRunner.FindTargetFramework(Path.Combine(root, "missing", "dotnet")));
            Assert.Null(GamesCsharpBuildRunner.FindTargetFramework(null));
            Directory.Delete(Path.Combine(root, "sdk"), true);
            Assert.Null(GamesCsharpBuildRunner.FindTargetFramework(dotnet));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void A_dotnet_engine_sees_the_installed_dotnet_and_a_plain_engine_does_not()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-engine-env-" + Guid.NewGuid().ToString("N"));
        try
        {
            var managed = Path.Combine(root, "managed");
            Directory.CreateDirectory(Path.Combine(managed, GodotProcessRunner.ManagedRuntimeDirectory, "Api", "Debug"));
            File.WriteAllText(Path.Combine(managed, GodotProcessRunner.ManagedRuntimeDirectory, "Api", "Debug", "GodotSharp.dll"), "");
            var managedEngine = Path.Combine(managed, "godot");
            File.WriteAllText(managedEngine, "");
            var plain = Path.Combine(root, "plain");
            Directory.CreateDirectory(plain);
            var plainEngine = Path.Combine(plain, "godot");
            File.WriteAllText(plainEngine, "");

            using var rig = new Rig();
            var prepared = GodotProcessRunner.Prepare(managedEngine, rig.Project, GodotLaunchMode.Run);
            var dotnet = GamesCsharpBuildRunner.FindDotNet();
            if (dotnet is not null)
                Assert.Equal(Path.GetDirectoryName(dotnet), prepared.Environment["DOTNET_ROOT"]);
            else
                Assert.False(prepared.Environment.ContainsKey("DOTNET_ROOT"));

            var inherited = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            var plainPrepared = GodotProcessRunner.Prepare(plainEngine, rig.Project, GodotLaunchMode.Run);
            Assert.Equal(inherited, plainPrepared.Environment.TryGetValue("DOTNET_ROOT", out var value) ? value : null);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
