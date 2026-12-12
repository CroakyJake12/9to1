using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotSceneResourceEditTests
{
    // Independent, engine-loadable fixture: materialise these exact project/scene/script
    // values and the PNG bytes for the root-owned Godot import/run gate. The expected
    // scene below is authored independently, not obtained by serialising the helper.
    public const string EngineFixtureProject = "config_version=5\n[application]\n" +
        "config/name=\"Owned resource assignment fixture\"\nrun/main_scene=\"res://main.tscn\"\n" +
        "[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n";
    public const string EngineFixtureScript = "extends Node2D\nfunc _ready() -> void:\n" +
        "    if $Preview.texture == null or $HudImage.texture != $Preview.texture or $Preview.texture.get_width() != 2:\n" +
        "        push_error(\"Assigned texture did not load on both nodes\")\n        get_tree().quit(9)\n        return\n" +
        "    print(\"OWNED_RESOURCE_ASSIGNMENT_OK\")\n    get_tree().quit(0)\n";
    public const string EngineFixturePngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC";
    public const string EngineFixtureInitial = "[gd_scene load_steps=1 format=3]\n" +
        "; retained fixture metadata\n[node name=\"Fixture\" type=\"Node2D\"]\n\n" +
        "[node name=\"Preview\" type=\"Sprite2D\" parent=\".\"]\nposition = Vector2(32, 32)\n\n" +
        "[node name=\"HudImage\" type=\"TextureRect\" parent=\".\"]\noffset_right = 64.0\noffset_bottom = 64.0\n";
    public const string EngineFixtureExpected = "[gd_scene load_steps=3 format=3]\n" +
        "[ext_resource type=\"Script\" path=\"res://scripts/main.gd\" id=\"9to1_script_1\"]\n" +
        "[ext_resource type=\"Texture2D\" path=\"res://assets/pattern.png\" id=\"9to1_texture_1\"]\n" +
        "; retained fixture metadata\n[node name=\"Fixture\" type=\"Node2D\"]\nscript = ExtResource(\"9to1_script_1\")\n\n" +
        "[node name=\"Preview\" type=\"Sprite2D\" parent=\".\"]\ntexture = ExtResource(\"9to1_texture_1\")\nposition = Vector2(32, 32)\n\n" +
        "[node name=\"HudImage\" type=\"TextureRect\" parent=\".\"]\ntexture = ExtResource(\"9to1_texture_1\")\noffset_right = 64.0\noffset_bottom = 64.0\n";

    private static string Root => Path.Combine(Path.GetTempPath(), "9to1-pure-resource-assignment");
    private static GodotSceneDocument Parse(string source, string relative = "main.tscn") => GodotSceneDocument.Parse(Root, relative, source);
    private static string Assign(GodotSceneDocument doc, string node, string resource) =>
        doc.AssignExternalResource(doc.SourceText, doc.GetNode(node).Identity, doc.SourceSha256, resource);
    private const string EmptySprite = "[gd_scene format=3]\n[node name=\"Sprite\" type=\"Sprite2D\"]\n";
    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires an installed Godot engine.")]
    public async Task Assigned_script_and_shared_texture_are_loaded_by_the_actual_engine()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-resource-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "scripts")); Directory.CreateDirectory(Path.Combine(root, "assets"));
        using var token = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        token.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), EngineFixtureProject);
            File.WriteAllText(Path.Combine(root, "scripts/main.gd"), EngineFixtureScript);
            File.WriteAllBytes(Path.Combine(root, "assets/pattern.png"), Convert.FromBase64String(EngineFixturePngBase64));
            File.WriteAllText(Path.Combine(root, "main.tscn"), EngineFixtureInitial);
            var workspace = new LocalGodotProjectWorkspace();
            var baseline = await workspace.ReadAsync(root, "main.tscn", token.Token);
            var doc = GodotSceneDocument.Parse(root, "main.tscn", baseline.Text);
            foreach (var (node, asset) in new[] { ("Preview", "assets/pattern.png"), (".", "scripts/main.gd"), ("HudImage", "assets/pattern.png") })
                doc = GodotSceneDocument.Parse(root, "main.tscn", Assign(doc, node, asset));
            await workspace.SaveAsync(root, baseline, doc.SourceText, token.Token);
            Assert.Equal(EngineFixtureExpected, File.ReadAllText(Path.Combine(root, "main.tscn")));
            var runner = new GodotProcessRunner();
            var executable = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!;
            var imported = await runner.RunAsync(executable, root, GodotLaunchMode.Check, token: token.Token);
            Assert.Equal(0, imported.ExitCode); Assert.Equal(0, GodotDiagnostics.Parse(imported.Output).ErrorCount);
            var run = await runner.RunAsync(executable, root, GodotLaunchMode.Run, token: token.Token);
            Assert.Equal(0, run.ExitCode); Assert.False(run.Stopped);
            Assert.Equal(0, GodotDiagnostics.Parse(run.Output).ErrorCount);
            Assert.Contains("OWNED_RESOURCE_ASSIGNMENT_OK", run.Output);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Texture_script_and_reused_hud_texture_match_the_independent_engine_fixture_exactly()
    {
        var doc = Parse(EngineFixtureInitial);
        doc = Parse(Assign(doc, "Preview", "assets/pattern.png"));
        doc = Parse(Assign(doc, ".", "res://scripts/main.gd"));
        var result = Assign(doc, "HudImage", "assets/pattern.png");
        Assert.Equal(EngineFixtureExpected, result);
        var outline = GodotSceneOutline.Parse(result, "main.tscn");
        Assert.Equal(2, outline.Resources.Count);
        Assert.Equal("scripts/main.gd", outline.Nodes.Single(n => n.NodePath == ".").ScriptPath);
        Assert.Equal(EngineFixtureInitial, Parse(EngineFixtureInitial).SourceText);
    }

    [Fact]
    public void Existing_texture_with_uid_and_scene_relative_path_is_reused_verbatim()
    {
        const string source = "[gd_scene load_steps=2 format=3]\r\n" +
            "[ext_resource type=\"Texture2D\" uid=\"uid://abc123\" path=\"../assets/Tile A.png\" id=\"1_tile\"] ; retained\r\n" +
            "[node name=\"Image\" type=\"TextureRect\"]\r\ntexture = null ; retained property comment\r\noffset_right = 100.000\r\n";
        var doc = Parse(source, "scenes/hud.tscn");
        Assert.Equal(source.Replace("texture = null", "texture = ExtResource(\"1_tile\")", StringComparison.Ordinal),
            Assign(doc, ".", "res://assets/Tile A.png"));
    }

    [Fact]
    public void Reassigning_the_same_link_is_a_byte_exact_noop()
    {
        const string source = "[gd_scene load_steps=2 format=3]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://assets/a.webp\" id=\"tex\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\ntexture = ExtResource( \"tex\" ) ; spacing retained\n";
        Assert.Equal(source, Assign(Parse(source), ".", "assets/a.webp"));
    }

    [Fact]
    public void Replacing_a_link_retains_its_old_declaration_and_every_other_node_property()
    {
        const string source = "[gd_scene load_steps=2 format=3]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://old.png\" id=\"old\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\ntexture = ExtResource(\"old\") ; keep\nposition = Vector2(1.00, 2e0)\n";
        var result = Assign(Parse(source), ".", "new.jpg");
        Assert.Equal(source.Replace("load_steps=2", "load_steps=3", StringComparison.Ordinal)
            .Replace("format=3]\n", "format=3]\n[ext_resource type=\"Texture2D\" path=\"res://new.jpg\" id=\"9to1_texture_1\"]\n", StringComparison.Ordinal)
            .Replace("texture = ExtResource(\"old\")", "texture = ExtResource(\"9to1_texture_1\")", StringComparison.Ordinal), result);
    }

    [Fact]
    public void Header_count_uses_resources_and_scene_while_retaining_spacing_comments_and_line_endings()
    {
        const string source = "  [gd_scene uid=\"uid://abc123\" load_steps = 0002  format=3] ; retained\r\n" +
            "[sub_resource type=\"BoxMesh\" id=\"mesh\"]\r\nsize = Vector3(1, 1, 1)\r\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\r\n";
        var result = Assign(Parse(source), ".", "tile.png");
        Assert.StartsWith("  [gd_scene uid=\"uid://abc123\" load_steps = 3  format=3] ; retained\r\n", result);
        Assert.Contains("[ext_resource type=\"Texture2D\" path=\"res://tile.png\" id=\"9to1_texture_1\"]\r\n", result);
        Assert.Contains("[sub_resource type=\"BoxMesh\" id=\"mesh\"]\r\nsize = Vector3(1, 1, 1)\r\n", result);
        Assert.DoesNotContain("\n", result.Replace("\r\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void Omitted_load_steps_stays_omitted_and_a_final_header_without_newline_can_receive_a_property()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Sprite\" type=\"Sprite2D\"]";
        var result = Assign(Parse(source), ".", "tile.png");
        Assert.Equal("[gd_scene format=3]\n[ext_resource type=\"Texture2D\" path=\"res://tile.png\" id=\"9to1_texture_1\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\ntexture = ExtResource(\"9to1_texture_1\")\n", result);
        Assert.DoesNotContain("load_steps", result);
    }

    [Fact]
    public void New_ids_avoid_both_existing_external_and_internal_ids()
    {
        const string source = "[gd_scene load_steps=3 format=3]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://old.png\" id=\"9to1_texture_1\"]\n" +
            "[sub_resource type=\"GradientTexture2D\" id=\"9to1_texture_2\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\ntexture = SubResource(\"9to1_texture_2\")\n";
        var result = Assign(Parse(source), ".", "new.png");
        Assert.Contains("path=\"res://new.png\" id=\"9to1_texture_3\"", result);
        Assert.Contains("texture = ExtResource(\"9to1_texture_3\")", result);
        Assert.StartsWith("[gd_scene load_steps=4 format=3]", result);
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("res://../outside.png")]
    [InlineData("/tmp/outside.png")]
    [InlineData("C:\\assets\\outside.png")]
    [InlineData("file:///tmp/outside.png")]
    [InlineData("uid://external")]
    [InlineData("assets//image.png")]
    [InlineData("assets/./image.png")]
    [InlineData(".godot/imported/image.png")]
    [InlineData("res://assets/image.png::embedded")]
    [InlineData("assets/line\nimage.png")]
    public void Noncanonical_or_unsafe_asset_paths_are_rejected(string path)
    {
        var doc = Parse(EmptySprite);
        Assert.Throws<InvalidDataException>(() => Assign(doc, ".", path));
        Assert.Equal(EmptySprite, doc.SourceText);
    }

    [Theory]
    [InlineData("texture.svg")]
    [InlineData("sound.wav")]
    [InlineData("scene.tscn")]
    public void Unsupported_asset_kinds_are_not_assigned_as_invented_components(string path) =>
        Assert.Throws<InvalidDataException>(() => Assign(Parse(EmptySprite), ".", path));

    [Fact]
    public void Textures_require_supported_nodes_and_scripts_accept_explicit_registered_nodes()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(source), ".", "tile.png"));
        var script = Assign(Parse(source), ".", "scripts/actor.gd");
        Assert.Contains("type=\"Script\" path=\"res://scripts/actor.gd\"", script);
        Assert.Contains("script = ExtResource(\"9to1_script_1\")", script);
        const string instance = "[gd_scene load_steps=2 format=3]\n" +
            "[ext_resource type=\"PackedScene\" path=\"res://other.tscn\" id=\"scene\"]\n" +
            "[node name=\"Instance\" instance=ExtResource(\"scene\")]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(instance), ".", "scripts/actor.gd"));
    }

    [Fact]
    public void Duplicate_external_or_internal_ids_and_duplicate_node_properties_are_rejected()
    {
        const string external = "[gd_scene format=3]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://a.png\" id=\"same\"]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://b.png\" id=\"same\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(external), ".", "new.png"));
        const string internalSource = "[gd_scene format=3]\n[sub_resource type=\"BoxMesh\" id=\"same\"]\n" +
            "[sub_resource type=\"BoxMesh\" id=\"same\"]\n[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(internalSource), ".", "new.png"));
        Assert.Throws<InvalidDataException>(() => Assign(Parse(EmptySprite + "texture = null\ntexture = null\n"), ".", "new.png"));
    }

    [Fact]
    public void Duplicate_path_declarations_and_conflicting_resource_types_are_not_guessed()
    {
        const string duplicate = "[gd_scene format=3]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://same.png\" id=\"a\"]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://same.png\" id=\"b\"]\n" +
            "[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(duplicate), ".", "same.png"));
        const string conflict = "[gd_scene format=3]\n" +
            "[ext_resource type=\"Script\" path=\"res://same.png\" id=\"a\"]\n[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(conflict), ".", "same.png"));
    }

    [Fact]
    public void Out_of_order_resource_declarations_are_not_repaired_as_a_side_effect_of_assignment()
    {
        const string afterNode = EmptySprite + "[ext_resource type=\"Texture2D\" path=\"res://old.png\" id=\"old\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(afterNode), ".", "new.png"));
        const string afterInternal = "[gd_scene format=3]\n[sub_resource type=\"BoxMesh\" id=\"mesh\"]\n" +
            "[ext_resource type=\"Texture2D\" path=\"res://old.png\" id=\"old\"]\n[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        Assert.Throws<InvalidDataException>(() => Assign(Parse(afterInternal), ".", "new.png"));
    }

    [Theory]
    [InlineData("[ext_resource type=\"Texture2D\" path=\"/tmp/outside.png\" id=\"a\"]")]
    [InlineData("[ext_resource type=\"Texture2D\" uid=\"uid://abc123\" id=\"a\"]")]
    [InlineData("[ext_resource type=\"Texture2D\" path=\"res://a.png\" id=\"a\" unknown=true]")]
    [InlineData("[ext_resource type=\"Texture2D\" path=\"res://a.png\" id=1]")]
    public void Unsupported_or_unresolved_resource_declarations_remain_unchanged(string declaration)
    {
        var source = "[gd_scene format=3]\n" + declaration + "\n[node name=\"Sprite\" type=\"Sprite2D\"]\n";
        var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => Assign(doc, ".", "new.png"));
        Assert.Equal(source, doc.SourceText);
    }

    [Theory]
    [InlineData("load(\"res://a.png\")")]
    [InlineData("ExtResource(\"missing\")")]
    [InlineData("SubResource(\"missing\")")]
    [InlineData("ExtResource(\n\"missing\"\n)")]
    public void Unsupported_or_broken_existing_property_references_are_rejected(string reference)
    {
        var source = EmptySprite + "texture = " + reference + "\n";
        var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => Assign(doc, ".", "new.png"));
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void A_cs_gameplay_script_is_an_external_script_resource()
    {
        var doc = Parse(EmptySprite);
        var result = Assign(doc, ".", "scripts/player.cs");
        Assert.Contains("[ext_resource type=\"Script\" path=\"res://scripts/player.cs\"", result, StringComparison.Ordinal);
        Assert.Contains("script = ExtResource(", result, StringComparison.Ordinal);
        Assert.Equal("scripts/player.cs", GodotSceneOutline.Parse(result, "main.tscn")
            .Nodes.Single(node => node.NodePath == ".").ScriptPath);
    }

    [Fact]
    public void A_new_gameplay_script_is_cs_with_a_matching_loadable_class_name()
    {
        Assert.Equal("using Godot;\n\npublic partial class player_controller : Node\n{\n}\n",
            GodotGameplayScript.Template("scripts/player_controller.cs"));
        Assert.Equal("using Godot;\n\npublic partial class _2d_player : Node\n{\n}\n",
            GodotGameplayScript.Template("scripts/2d player.cs"));
        Assert.Equal("using Godot;\n\npublic partial class _class : Node\n{\n}\n",
            GodotGameplayScript.Template("scripts/class.cs"));
        Assert.True(GodotGameplayScript.IsDefinition("scripts/legacy.gd"));
        Assert.Contains("not a C# gameplay script", GodotGameplayScript.UnsupportedLanguage);
    }

    [Fact]
    public void A_dimensioned_gameplay_script_template_derives_from_the_scene_dimension()
    {
        // Project creation chooses the main scene dimension; its starter
        // script must derive from that dimension's root type so owner code
        // can use Position/GlobalPosition without a compile error.
        Assert.Equal("using Godot;\n\npublic partial class Main : Node2D\n{\n}\n",
            GodotGameplayScript.Template("scripts/Main.cs", "Node2D"));
        Assert.Equal("using Godot;\n\npublic partial class Main : Node3D\n{\n}\n",
            GodotGameplayScript.Template("scripts/Main.cs", "Node3D"));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => GodotGameplayScript.Template("scripts/Main.cs", "Sprite2D"));
    }

    [Fact]
    public void Source_hash_text_project_scene_and_node_identity_are_all_fenced()
    {
        var doc = Parse(EmptySprite); var identity = doc.GetNode(".").Identity;
        Assert.Throws<IOException>(() => doc.AssignExternalResource(EmptySprite, identity, new string('0', 64), "tile.png"));
        Assert.Throws<IOException>(() => doc.AssignExternalResource(EmptySprite + "; changed\n", identity, doc.SourceSha256, "tile.png"));
        Assert.Throws<InvalidDataException>(() => doc.AssignExternalResource(EmptySprite,
            identity with { ProjectRoot = Path.Combine(Root, "different") }, doc.SourceSha256, "tile.png"));
        Assert.Throws<InvalidDataException>(() => doc.AssignExternalResource(EmptySprite,
            identity with { SceneRelativePath = "other.tscn" }, doc.SourceSha256, "tile.png"));
        Assert.Throws<InvalidDataException>(() => doc.AssignExternalResource(EmptySprite,
            identity with { NodePath = "Missing" }, doc.SourceSha256, "tile.png"));
        Assert.Equal(EmptySprite, doc.SourceText);
    }

    [Fact]
    public void Format_two_and_invalid_resource_count_headers_are_not_silently_converted()
    {
        Assert.Throws<InvalidDataException>(() => Assign(Parse(EmptySprite.Replace("format=3", "format=2", StringComparison.Ordinal)), ".", "tile.png"));
        Assert.Throws<InvalidDataException>(() => Assign(Parse(EmptySprite.Replace("format=3", "load_steps=invalid format=3", StringComparison.Ordinal)), ".", "tile.png"));
    }
}
