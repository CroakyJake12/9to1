using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesAuthoringCompatibilityTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "9to1-authoring-compatibility-source"));
    private static readonly GodotAuthoringTheme Theme = new(new(0, 0, 0), new(0, 0, 0, 0), new(0, 1, 1), new(0, 1, 1, .1));
    private static readonly IReadOnlyDictionary<string, string> Textures = new Dictionary<string, string>
    { ["sprite.png"] = "admitted_sprite" };

    private static string Scene(string shapeType = "RectangleShape2D", string dimensions = "size = Vector2(24.00, 40.0) ; retain shape formatting",
        string shapeReference = "SubResource(\"ColliderShape\")") =>
        "[gd_scene format=3]\n"
        + "[ext_resource type=\"Texture2D\" path=\"res://sprite.png\" id=\"SpriteTexture\"]\n"
        + "[ext_resource type=\"Script\" path=\"res://never-executed.gd\" id=\"Canary\"]\n"
        + "[ext_resource type=\"Shape2D\" path=\"res://external-shape.tres\" id=\"ExternalShape\"]\n"
        + "[sub_resource type=\"" + shapeType + "\" id=\"ColliderShape\"]\n" + dimensions + "\n"
        + "[node name=\"Player\" type=\"CharacterBody2D\"]\nposition = Vector2(100, 80)\ncollision_layer = 2\n"
        + "script = ExtResource(\"Canary\")\n"
        + "[node name=\"Sprite\" type=\"Sprite2D\" parent=\".\"]\ntexture = ExtResource(\"SpriteTexture\")\n"
        + "[node name=\"Camera\" type=\"Camera2D\" parent=\".\"]\nposition = Vector2(5, -6)\n"
        + "enabled = true\nzoom = Vector2(2, 2)\noffset = Vector2(90, 50)\nlimit_left = -10000000\n"
        + "position_smoothing_enabled = true\nposition_smoothing_speed = 7\n"
        + "[node name=\"Collider\" type=\"CollisionShape2D\" parent=\".\"]\nposition = Vector2(3, 4)\n"
        + "shape = " + shapeReference + "\ndisabled = false\none_way_collision = true\n"
        + "one_way_collision_margin = 2.5\ndebug_color = Color(1, 0, 0, 1)\n";

    private static GodotSceneDocument Parse(string source) => GodotSceneDocument.Parse(Root, "player.tscn", source);
    private static GamesAuthoringProjectionResult Project(GodotSceneDocument document) => GamesAuthoringProjection.Build(
        document, GodotAuthoringView.TwoD, "compatibility_scene", 17, 8, new(640, 360), "Collider",
        GodotAuthoringTool.Move, Theme, Textures);
    private static GodotAuthoringState Supported(GamesAuthoringProjectionResult result)
    {
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        return Assert.IsType<GodotAuthoringState>(result.State);
    }
    private static GodotAuthoringNode Node(GodotAuthoringState state, string id) => Assert.Single(state.Nodes, node => node.Id == id);

    [Fact]
    public void Ordinary_character_sprite_camera_and_inline_collision_share_the_original_scene_identity()
    {
        var original = Scene();
        var document = Parse(original);
        var hash = document.SourceSha256;
        var result = Project(document);
        var state = Supported(result);
        var camera = Node(state, "Camera");
        var collider = Node(state, "Collider");

        Assert.Equal(GodotAuthoringNodeKind.Node2D, Node(state, ".").Kind);
        Assert.Equal("admitted_sprite", Node(state, "Sprite").TextureId);
        Assert.Equal(".", camera.ParentId);
        Assert.Equal(GodotAuthoringNodeKind.Node2D, camera.Kind);
        Assert.True(camera.CameraMarker);
        Assert.True(camera.Editable);
        Assert.Equal(new GodotAuthoringTransform(1, 0, 0, 1, 5, -6), camera.Transform);
        Assert.Null(state.Camera); // Authored Camera2D cannot take over the native editor camera.
        Assert.Equal(GodotAuthoringNodeKind.CollisionShape2D, collider.Kind);
        Assert.Equal(".", collider.ParentId);
        Assert.True(collider.Editable);
        Assert.Equal(new GodotAuthoringTransform(1, 0, 0, 1, 3, 4), collider.Transform);
        Assert.Equal(new GodotAuthoringShape2D(GodotAuthoringShape2DKind.Rectangle, new(24, 40)), collider.Shape);
        Assert.False(collider.Disabled);
        Assert.Contains(result.Warnings, warning => warning.Contains("inactive editor marker", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("passive authoring overlays", StringComparison.Ordinal));
        Assert.Equal(original, document.SourceText);
        Assert.Equal(hash, document.SourceSha256);
        Assert.Equal("SubResource(\"ColliderShape\")", document.GetNode("Collider").Property("shape")!.RawValue);
    }

    [Fact]
    public void Camera_zoom_offset_enabled_and_smoothing_do_not_move_the_marker_or_change_the_editor_view()
    {
        var first = Supported(Project(Parse(Scene())));
        var changed = Scene().Replace("zoom = Vector2(2, 2)", "zoom = Vector2(12, 3)", StringComparison.Ordinal)
            .Replace("offset = Vector2(90, 50)", "offset = Vector2(-800, 920)", StringComparison.Ordinal)
            .Replace("enabled = true", "enabled = false", StringComparison.Ordinal)
            .Replace("position_smoothing_speed = 7", "position_smoothing_speed = 0.75", StringComparison.Ordinal);
        var second = Supported(Project(Parse(changed)));
        Assert.Equal(Node(first, "Camera"), Node(second, "Camera"));
        Assert.Equal(Node(first, "Sprite"), Node(second, "Sprite"));
        Assert.Null(second.Camera);
        Assert.Equal(first.Canvas, second.Canvas);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disabled_collision_remains_visible_and_selectable_as_an_explicit_passive_overlay(bool disabled)
    {
        var original = Scene().Replace("disabled = false", "disabled = " + (disabled ? "true" : "false"), StringComparison.Ordinal);
        var result = Project(Parse(original));
        var collider = Node(Supported(result), "Collider");
        Assert.True(collider.Visible);
        Assert.True(collider.Editable);
        Assert.Equal(disabled, collider.Disabled);
        Assert.NotNull(collider.Shape);
        if (disabled) Assert.Contains(result.Warnings, warning => warning.Contains("crossed out", StringComparison.Ordinal));
    }

    [Fact]
    public void Moving_a_collider_edits_only_its_existing_transform_and_keeps_the_shared_shape_source_exact()
    {
        var source = Scene().Replace("\n", "\r\n", StringComparison.Ordinal);
        var document = Parse(source);
        var before = Node(Supported(Project(document)), "Collider");
        var changed = document.EditProperty(source, document.GetNode("Collider").Identity, "position", "Vector2(7, 9)");
        var after = Node(Supported(Project(Parse(changed))), "Collider");

        Assert.Equal(source.Replace("position = Vector2(3, 4)", "position = Vector2(7, 9)", StringComparison.Ordinal), changed);
        Assert.Equal(before.Shape, after.Shape);
        Assert.Equal(new GodotAuthoringTransform(1, 0, 0, 1, 7, 9), after.Transform);
        Assert.Equal(source, document.SourceText);
    }

    [Theory]
    [InlineData("external")]
    [InlineData("unsupported")]
    [InlineData("duplicate")]
    [InlineData("script")]
    [InlineData("malformed")]
    public void Unsupported_collision_geometry_is_diagnosed_without_removing_the_representable_sprite(string cause)
    {
        var source = cause switch
        {
            "external" => Scene(shapeReference: "ExtResource(\"ExternalShape\")"),
            "unsupported" => Scene("ConvexPolygonShape2D", "points = PackedVector2Array(0, 0, 10, 0, 0, 10)"),
            "duplicate" => Scene().Replace("[node name=\"Player\"", "[sub_resource type=\"CircleShape2D\" id=\"ColliderShape\"]\nradius = 4\n[node name=\"Player\"", StringComparison.Ordinal),
            "script" => Scene(dimensions: "size = Vector2(24, 40)\nscript = ExtResource(\"Canary\")"),
            _ => Scene(dimensions: "size = Vector2(-1, 40)")
        };
        var document = Parse(source);
        var result = Project(document);
        var state = Supported(result);
        var collider = Node(state, "Collider");
        Assert.Equal(GodotAuthoringNodeKind.Node2D, collider.Kind);
        Assert.False(collider.Editable);
        Assert.False(collider.CameraMarker);
        Assert.Null(collider.Shape);
        Assert.Equal(new GodotAuthoringTransform(1, 0, 0, 1, 3, 4), collider.Transform);
        Assert.Equal("admitted_sprite", Node(state, "Sprite").TextureId);
        Assert.True(Node(state, "Camera").CameraMarker);
        Assert.Contains(result.Warnings, warning => warning.Contains("collision geometry is omitted", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("source-only", StringComparison.Ordinal));
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void Unknown_camera_properties_are_not_silently_admitted_by_the_marker_exception()
    {
        var source = Scene().Replace("position_smoothing_speed = 7", "position_smoothing_speed = 7\nunknown_visual_setting = true", StringComparison.Ordinal);
        var result = Project(Parse(source));
        Assert.False(result.IsSupported);
        Assert.Contains(result.Warnings, warning => warning.Contains("unknown_visual_setting", StringComparison.Ordinal));
    }
}
