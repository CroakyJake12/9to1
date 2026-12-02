using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;

namespace Haven.Application.Tests;

public sealed class GodotSceneCollisionShapeTests
{
    // These tests exercise a pure text reader. This identity is never created on disk.
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(),
        "9to1-collision-source-" + Guid.NewGuid().ToString("N")));

    private static string Scene(string type = "RectangleShape2D", string dimensions = "size = Vector2(24, 40)",
        string reference = "SubResource(\"Shape\")") =>
        "[gd_scene load_steps=4 format=3]\n"
        + "[ext_resource type=\"Script\" path=\"res://never-read.gd\" id=\"Script\"]\n"
        + "[ext_resource type=\"Shape2D\" path=\"res://never-read.tres\" id=\"External\"]\n"
        + "[sub_resource type=\"" + type + "\" id=\"Shape\"]\n" + dimensions + "\n"
        + "[node name=\"World\" type=\"Node2D\"]\n"
        + "[node name=\"Collider\" type=\"CollisionShape2D\" parent=\".\"]\n"
        + "position = Vector2(3, 4)\nshape = " + reference + "\n";

    private static GodotSceneDocument Parse(string source) => GodotSceneDocument.Parse(Root, "collision.tscn", source);
    private static GodotAuthoringShape2D Read(GodotSceneDocument document, string node = "Collider") =>
        document.ReadInlineCollisionShape2D(document.GetNode(node).Identity);

    private static void RefusesWithoutChangingSource(string source)
    {
        var document = Parse(source);
        var originalHash = document.SourceSha256;
        Assert.Throws<InvalidDataException>(() => Read(document));
        Assert.Equal(source, document.SourceText);
        Assert.Equal(originalHash, document.SourceSha256);
    }

    [Fact]
    public void Shared_inline_shape_reads_preserve_exact_source_bytes_and_do_not_open_attached_resources()
    {
        var source = "\ufeff" + Scene(dimensions:
            "; retained shape comment\nsize  =  Vector2( 2.4e1, 40.00 ) ; exact numeric lexemes\n"
            + "resource_name = \"Shared collider\"\nresource_local_to_scene = true\ncustom_solver_bias = 0.25\n"
            + "script = null\nmetadata/retained = {\"link\": ExtResource(\"External\")}\n")
            .ReplaceLineEndings("\r\n")
            + "script = ExtResource(\"Script\") ; retained without execution\r\n"
            + "[node name=\"Second\" type=\"CollisionShape2D\" parent=\".\"] ; same immutable resource\r\n"
            + "shape = SubResource(\"Shape\")\r\n";
        var originalBytes = Encoding.UTF8.GetBytes(source);
        var document = Parse(source);

        var first = Read(document);
        var second = Read(document, "Second");
        Assert.Equal(new GodotAuthoringShape2D(GodotAuthoringShape2DKind.Rectangle, new(24, 40)), first);
        Assert.Equal(first, second);
        var changedCopy = first with { Size = new(99, 100) };
        Assert.NotEqual(first, changedCopy);
        Assert.Equal(first, Read(document));
        Assert.Equal(originalBytes, Encoding.UTF8.GetBytes(document.SourceText));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant(), document.SourceSha256);
        Assert.False(Directory.Exists(Root));
    }

    [Theory]
    [InlineData("RectangleShape2D", GodotAuthoringShape2DKind.Rectangle, 20, 20, 0, 0)]
    [InlineData("CircleShape2D", GodotAuthoringShape2DKind.Circle, 0, 0, 10, 0)]
    [InlineData("CapsuleShape2D", GodotAuthoringShape2DKind.Capsule, 0, 0, 10, 30)]
    public void Missing_dimension_fields_use_native_builtin_defaults(string type, GodotAuthoringShape2DKind kind,
        double width, double height, double radius, double capsuleHeight)
    {
        var document = Parse(Scene(type, ""));
        Assert.Equal(new GodotAuthoringShape2D(kind, new(width, height), radius, capsuleHeight), Read(document));
    }

    [Theory]
    [InlineData("RectangleShape2D", "size = Vector2(.125, 1e6)", GodotAuthoringShape2DKind.Rectangle, .125, 1_000_000, 0, 0)]
    [InlineData("CircleShape2D", "radius = 1e6", GodotAuthoringShape2DKind.Circle, 0, 0, 1_000_000, 0)]
    [InlineData("CapsuleShape2D", "radius = 5e5\nheight = 1e6", GodotAuthoringShape2DKind.Capsule, 0, 0, 500_000, 1_000_000)]
    public void Positive_literal_dimensions_accept_the_bound_and_capsule_equality(string type, string dimensions,
        GodotAuthoringShape2DKind kind, double width, double height, double radius, double capsuleHeight)
    {
        var source = Scene(type, dimensions);
        var document = Parse(source);
        Assert.Equal(new GodotAuthoringShape2D(kind, new(width, height), radius, capsuleHeight), Read(document));
        Assert.Equal(source, document.SourceText);
    }

    [Theory]
    [InlineData("SubResource(1)")]
    [InlineData("SubResource(\"Shape\", \"extra\")")]
    [InlineData("SubResource(\"missing\")")]
    [InlineData("SubResource(\"\")")]
    [InlineData("SubResource(\"Sh\\u0000ape\")")]
    [InlineData("ExtResource(\"External\")")]
    [InlineData("load(\"res://never-read.tres\")")]
    [InlineData("SubResource(\n\"Shape\"\n)")]
    [InlineData("null")]
    public void Only_a_single_quoted_existing_inline_resource_can_supply_geometry(string reference) =>
        RefusesWithoutChangingSource(Scene(reference: reference));

    [Theory]
    [InlineData("Shape")]
    [InlineData("Sh\\u0061pe")]
    public void Duplicate_resource_ids_are_ambiguous_even_when_their_quoted_spelling_differs(string duplicateId)
    {
        var source = Scene().Replace("[node name=\"World\"",
            "[sub_resource type=\"CircleShape2D\" id=\"" + duplicateId + "\"]\nradius = 5\n[node name=\"World\"",
            StringComparison.Ordinal);
        RefusesWithoutChangingSource(source);
    }

    [Theory]
    [InlineData("size = Vector2(24, 40)\nsize = Vector2(24, 40)")]
    [InlineData("size = Vector2(24, 40)\nmetadata/id = 1\nmetadata/id = 2")]
    public void Duplicate_resource_properties_are_refused_instead_of_choosing_an_occurrence(string properties) =>
        RefusesWithoutChangingSource(Scene(dimensions: properties));

    [Theory]
    [InlineData("script = ExtResource(\"Script\")")]
    [InlineData("radius = 3")]
    [InlineData("resource_name = 7")]
    [InlineData("resource_local_to_scene = \"true\"")]
    [InlineData("custom_solver_bias = Vector2(1, 2)")]
    public void Script_bearing_or_inapplicable_resource_properties_remain_source_only(string property) =>
        RefusesWithoutChangingSource(Scene(dimensions: "size = Vector2(24, 40)\n" + property));

    [Theory]
    [InlineData("RectangleShape2D", "size = Vector2(0, 40)")]
    [InlineData("RectangleShape2D", "size = Vector2(24, -1)")]
    [InlineData("RectangleShape2D", "size = Vector2(1000001, 40)")]
    [InlineData("RectangleShape2D", "size = Vector2(NaN, 40)")]
    [InlineData("RectangleShape2D", "size = Vector2(24,\n40)")]
    [InlineData("RectangleShape2D", "size = Vector3(24, 40, 1)")]
    [InlineData("CircleShape2D", "radius = 0")]
    [InlineData("CircleShape2D", "radius = -1")]
    [InlineData("CircleShape2D", "radius = 1000001")]
    [InlineData("CircleShape2D", "radius = 1e100")]
    [InlineData("CircleShape2D", "radius = NaN")]
    [InlineData("CircleShape2D", "radius = 10 + 2")]
    [InlineData("CapsuleShape2D", "radius = 10\nheight = INF")]
    public void Dimensions_require_positive_finite_bounded_literals(string type, string dimensions) =>
        RefusesWithoutChangingSource(Scene(type, dimensions));

    [Theory]
    [InlineData("radius = 20\nheight = 30")]
    [InlineData("height = 30\nradius = 20")]
    [InlineData("radius = 20")]
    public void Capsule_inputs_requiring_engine_normalization_are_refused_without_source_repair(string dimensions)
    {
        var source = Scene("CapsuleShape2D", dimensions);
        var document = Parse(source);
        var error = Assert.Throws<InvalidDataException>(() => Read(document));
        Assert.Contains("normalization", error.Message, StringComparison.Ordinal);
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void Unsupported_types_malformed_declarations_and_resource_order_do_not_produce_a_guessed_shape()
    {
        RefusesWithoutChangingSource(Scene("ConvexPolygonShape2D", "points = PackedVector2Array(0, 0, 1, 1)"));
        RefusesWithoutChangingSource(Scene().Replace("format=3", "format=2", StringComparison.Ordinal));
        RefusesWithoutChangingSource(Scene(reference: "SubResource(\"1\")")
            .Replace("id=\"Shape\"]", "id=1]", StringComparison.Ordinal));
        RefusesWithoutChangingSource(Scene().Replace("type=\"RectangleShape2D\"", "type=RectangleShape2D", StringComparison.Ordinal));
        RefusesWithoutChangingSource(Scene().Replace("id=\"Shape\"]", "id=\"Shape\" unexpected=1]", StringComparison.Ordinal));
        const string resource = "[sub_resource type=\"RectangleShape2D\" id=\"Shape\"]\nsize = Vector2(24, 40)\n";
        RefusesWithoutChangingSource(Scene().Replace(resource, "", StringComparison.Ordinal) + resource);
    }

    [Fact]
    public void Node_identity_kind_and_duplicate_shape_assignment_are_checked_before_reading()
    {
        var source = Scene();
        var document = Parse(source);
        var identity = document.GetNode("Collider").Identity;
        Assert.Throws<InvalidDataException>(() => document.ReadInlineCollisionShape2D(identity with { ProjectRoot = document.ProjectRoot + "-other" }));
        Assert.Throws<InvalidDataException>(() => document.ReadInlineCollisionShape2D(identity with { SceneRelativePath = "other.tscn" }));
        Assert.Throws<InvalidDataException>(() => document.ReadInlineCollisionShape2D(identity with { NodePath = "Missing" }));
        Assert.Throws<InvalidDataException>(() => document.ReadInlineCollisionShape2D(document.GetNode(".").Identity));
        RefusesWithoutChangingSource(source + "shape = SubResource(\"Shape\")\n");
        RefusesWithoutChangingSource(source.Replace("shape = SubResource(\"Shape\")\n", "", StringComparison.Ordinal));
        Assert.Equal(source, document.SourceText);
    }
}
