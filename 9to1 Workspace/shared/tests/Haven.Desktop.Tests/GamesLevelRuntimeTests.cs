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
        Assert.Contains("metadata/_9to1_level = true", lit);
        Assert.Contains("metadata/_9to1_lighting_style = \"lit\"", lit);
        Assert.Contains("[node name=\"Child\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)", lit);

        var parsed = GodotSceneDocument.Parse(root, "levels/world.tscn", lit);
        Assert.True(GodotLevelStyle.IsLevel(parsed));
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(parsed));
        // Re-applying the same style changes no bytes.
        Assert.Equal(lit, parsed.SetLevelLightingStyle(lit, GodotLevelLightingStyle.Lit));

        var inWorld = parsed.SetLevelLightingStyle(lit, GodotLevelLightingStyle.InWorld);
        Assert.Contains("metadata/_9to1_lighting_style = \"in_world\"", inWorld);
        Assert.Equal(GodotLevelLightingStyle.InWorld,
            GodotLevelStyle.Read(GodotSceneDocument.Parse(root, "levels/world.tscn", inWorld)));
    }

    [Fact]
    public void Marking_a_scene_as_a_level_keeps_its_lighting_choice_and_other_bytes()
    {
        const string source = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n\n"
            + "[node name=\"Child\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)\n";
        var root = Path.GetFullPath(Path.GetTempPath());
        var document = GodotSceneDocument.Parse(root, "levels/world.tscn", source);
        var marked = document.MarkAsLevel(source);
        Assert.Contains("metadata/_9to1_level = true", marked);
        Assert.DoesNotContain("_9to1_lighting_style", marked);
        Assert.Contains("[node name=\"Child\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)", marked);
        var parsed = GodotSceneDocument.Parse(root, "levels/world.tscn", marked);
        Assert.True(GodotLevelStyle.IsLevel(parsed));
        Assert.Equal(GodotLevelLightingStyle.InWorld, GodotLevelStyle.Read(parsed));
        // Marking a level twice changes no bytes.
        Assert.Equal(marked, parsed.MarkAsLevel(marked));
    }

    [Fact]
    public void Marking_a_legacy_level_carries_its_lighting_choice_to_the_valid_key()
    {
        const string source = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n"
            + "metadata/9to1_lighting_style = \"lit\"\n";
        var root = Path.GetFullPath(Path.GetTempPath());
        var document = GodotSceneDocument.Parse(root, "levels/legacy.tscn", source);
        var marked = document.MarkAsLevel(source);
        Assert.Contains("metadata/_9to1_level = true", marked);
        Assert.Contains("metadata/_9to1_lighting_style = \"lit\"", marked);
        Assert.DoesNotContain("metadata/9to1_", marked);
        var parsed = GodotSceneDocument.Parse(root, "levels/legacy.tscn", marked);
        Assert.True(GodotLevelStyle.IsLevel(parsed));
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(parsed));
    }

    [Fact]
    public void Level_metadata_identifiers_are_valid_for_godot()
    {
        // Godot rejects a metadata identifier unless it starts with a letter or
        // underscore. A digit-leading key made the engine drop the saved style.
        foreach (var property in new[] { GodotLevelStyle.LevelProperty, GodotLevelStyle.LightingProperty })
        {
            var name = property["metadata/".Length..];
            Assert.True(char.IsLetter(name[0]) || name[0] == '_', property);
            Assert.All(name[1..], c => Assert.True(char.IsLetterOrDigit(c) || c == '_', property));
        }
        Assert.NotEqual(GodotLevelStyle.LegacyLevelProperty, GodotLevelStyle.LevelProperty);
        Assert.NotEqual(GodotLevelStyle.LegacyLightingProperty, GodotLevelStyle.LightingProperty);
    }

    [Fact]
    public void Legacy_level_metadata_is_read_and_migrated_only_on_the_root()
    {
        const string source = "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n"
            + "metadata/9to1_level = true\nmetadata/9to1_lighting_style = \"lit\"\n\n"
            + "[node name=\"Child\" type=\"Node2D\" parent=\".\"]\n"
            + "metadata/9to1_lighting_style = \"lit\"\nposition = Vector2(3, 4)\n";
        var root = Path.GetFullPath(Path.GetTempPath());
        var legacy = GodotSceneDocument.Parse(root, "levels/legacy.tscn", source);
        Assert.True(GodotLevelStyle.IsLevel(legacy));
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(legacy));

        var written = legacy.SetLevelLightingStyle(source, GodotLevelLightingStyle.Lit);
        Assert.Contains("metadata/_9to1_level = true", written);
        Assert.Contains("metadata/_9to1_lighting_style = \"lit\"", written);
        Assert.DoesNotContain("metadata/9to1_level", written);
        // A child node's own legacy property is not the level root's metadata.
        Assert.Contains("[node name=\"Child\" type=\"Node2D\" parent=\".\"]\n"
            + "metadata/9to1_lighting_style = \"lit\"\nposition = Vector2(3, 4)", written);
        var parsed = GodotSceneDocument.Parse(root, "levels/legacy.tscn", written);
        Assert.True(GodotLevelStyle.IsLevel(parsed));
        Assert.Equal(GodotLevelLightingStyle.Lit, GodotLevelStyle.Read(parsed));
        Assert.Equal(written, parsed.SetLevelLightingStyle(written, GodotLevelLightingStyle.Lit));
    }

    [Fact]
    public async Task Installer_upgrades_only_the_exact_runtime_written_by_an_earlier_build()
    {
        using var project = new Project();
        Directory.CreateDirectory(Path.GetDirectoryName(project.Script)!);
        File.WriteAllText(project.Script, GodotLevelRuntimeScript.LegacyText);
        var workspace = new LocalGodotProjectWorkspace();

        var result = await workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None);
        Assert.False(result.ScriptCreated);
        Assert.True(result.ScriptUpdated);
        Assert.Equal(GodotLevelRuntimeScript.Text, File.ReadAllText(project.Script));
        Assert.Contains("const STYLE_METADATA := \"_9to1_lighting_style\"",
            File.ReadAllText(project.Script));

        var again = await workspace.EnsureLevelRuntimeAsync(project.Root, CancellationToken.None);
        Assert.False(again.ScriptUpdated);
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
        // Godot rejects digit-leading metadata identifiers, and get_meta with
        // a null default still reports a missing key. Exercise both regressions.
        Assert.Contains("const STYLE_METADATA := \"_9to1_lighting_style\"", script);
        Assert.Contains("const LEVEL_METADATA := \"_9to1_level\"", script);
        Assert.Contains("root.has_meta(STYLE_METADATA)", script);
        Assert.DoesNotContain("const STYLE_METADATA := \"9to1", script);
        Assert.DoesNotContain("get_meta(STYLE_METADATA, null)", script);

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
