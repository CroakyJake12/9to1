using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesLevelRuntimeTests
{
    private const string RuntimeRelative = "addons/9to1_level_runtime/level_runtime.gd";

    private sealed class Project : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-level-runtime-" + Guid.NewGuid().ToString("N"));
        public string Config => Path.Combine(Root, "project.godot");
        public string Script => Path.Combine(Root, "addons", "9to1_level_runtime", "level_runtime.gd");
        public Project(string config = "config_version=5\n\n[application]\nconfig/name=\"Disposable level fixture\"\nrun/main_scene=\"res://main.tscn\"\n\n[display]\nwindow/size/viewport_width=1280\n")
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Config, config);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public void Level_lighting_metadata_round_trips_without_rewriting_other_scene_bytes()
    {
        const string source = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n\n"
            + "[node name=\"Child\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)\n";
        var root = Path.GetFullPath(Path.GetTempPath());
        var document = GodotSceneDocument.Parse(root, "levels/world.tscn", source);
        Assert.False(GodotLevelStyle.IsLevel(document));
        Assert.Equal(GodotLevelLightingStyle.InWorld, GodotLevelStyle.Read(document));

        var lit = document.SetLevelLightingStyle(source, GodotLevelLightingStyle.Lit);
        Assert.Contains("metadata/9to1_level = true", lit);
        Assert.Contains("metadata/9to1_lighting_style = \"lit\"", lit);
        Assert.Contains("[node name=\"Child\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)", lit);

        var parsed = GodotSceneDocument.Parse(root, "levels/world.tscn", lit);
        Assert.True(GodotLevelStyle.IsLevel(parsed));
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(parsed));
        // Re-applying the same style changes no bytes.
        Assert.Equal(lit, parsed.SetLevelLightingStyle(lit, GodotLevelLightingStyle.Lit));

        var inWorld = parsed.SetLevelLightingStyle(lit, GodotLevelLightingStyle.InWorld);
        Assert.Contains("metadata/9to1_lighting_style = \"in_world\"", inWorld);
        Assert.Equal(GodotLevelLightingStyle.InWorld,
            GodotLevelStyle.Read(GodotSceneDocument.Parse(root, "levels/world.tscn", inWorld)));
    }

    [Fact]
    public async Task Installer_publishes_the_runtime_and_autoload_once_and_preserves_other_settings()
    {
        using var project = new Project();
        var workspace = new LocalGodotProjectWorkspace();

        var first = await workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None);
        Assert.True(first.ScriptCreated);
        Assert.True(first.ProjectUpdated);
        Assert.Equal(RuntimeRelative, first.RelativePath);
        var script = File.ReadAllText(project.Script);
        Assert.Contains("func Load(level_reference: String) -> Node:", script);
        Assert.Contains("ResourceLoader.exists(path, \"PackedScene\")", script);
        Assert.Contains("CanvasItemMaterial.LIGHT_MODE_UNSHADED", script);
        Assert.Contains("BaseMaterial3D.SHADING_MODE_UNSHADED", script);
        Assert.Contains("get_tree().current_scene", script);
        Assert.Contains("previous.queue_free()", script);
        Assert.Contains("value.contains(\"..\")", script);
        Assert.Contains("push_error(\"Level.Load: \" + reason)", script);

        var configuration = File.ReadAllText(project.Config);
        Assert.Contains("config/name=\"Disposable level fixture\"", configuration);
        Assert.Contains("run/main_scene=\"res://main.tscn\"", configuration);
        Assert.Contains("window/size/viewport_width=1280", configuration);
        Assert.Contains("[autoload]", configuration);
        Assert.Contains("Level=\"*res://" + RuntimeRelative + "\"", configuration);

        var scriptBytes = File.ReadAllBytes(project.Script);
        var configBytes = File.ReadAllBytes(project.Config);
        var second = await workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None);
        Assert.False(second.ScriptCreated);
        Assert.False(second.ProjectUpdated);
        Assert.Equal(scriptBytes, File.ReadAllBytes(project.Script));
        Assert.Equal(configBytes, File.ReadAllBytes(project.Config));
    }

    [Fact]
    public async Task Installer_refuses_a_conflicting_level_autoload_before_publishing_anything()
    {
        using var project = new Project("config_version=5\n\n[autoload]\nLevel=\"*res://existing/level.gd\"\n");
        var workspace = new LocalGodotProjectWorkspace();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None));
        Assert.False(Directory.Exists(Path.GetDirectoryName(project.Script)));
        Assert.Contains("Level=\"*res://existing/level.gd\"", File.ReadAllText(project.Config));
    }

    [Fact]
    public async Task Installer_never_replaces_a_different_existing_runtime_script()
    {
        using var project = new Project();
        Directory.CreateDirectory(Path.GetDirectoryName(project.Script)!);
        File.WriteAllText(project.Script, "extends Node\n# owner-authored runtime\n");
        var config = File.ReadAllText(project.Config);
        var workspace = new LocalGodotProjectWorkspace();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None));
        Assert.Equal("extends Node\n# owner-authored runtime\n", File.ReadAllText(project.Script));
        Assert.Equal(config, File.ReadAllText(project.Config));
    }
}
