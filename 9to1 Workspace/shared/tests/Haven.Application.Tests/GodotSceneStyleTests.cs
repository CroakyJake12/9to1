using System.Diagnostics;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotSceneStyleTests
{
    private static string ProjectRoot => Path.Combine(Path.GetTempPath(), "9to1-pure-scene-style");
    private static GodotSceneDocument Parse(string source) => GodotSceneDocument.Parse(ProjectRoot, "hud.tscn", source);
    public static bool HasInstalledGodot => File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE"));

    [Theory]
    [InlineData("Color(0.25, 0.5, 0.75, 1)", 1)]
    [InlineData("Color( .25, 5e-1, 0.7500, .125 )", .125)]
    public void Color_literals_have_four_finite_components_without_normalising_source(string literal, double alpha)
    {
        var source = "[gd_scene format=3]\n[node name=\"Box\" type=\"ColorRect\"]\ncolor = " + literal + " ; retained\n";
        var document = Parse(source);
        var value = document.GetNode(".").Property("color")!;
        Assert.Equal(GodotSceneValueKind.Color, value.Kind);
        Assert.True(value.IsEditable);
        Assert.Equal(new[] { .25, .5, .75, alpha }, value.Components);
        Assert.Equal(literal, value.RawValue);
        Assert.Equal(source, document.SourceText);
    }

    [Theory]
    [InlineData("Color(1, 0)")]
    [InlineData("Color(0.25, 0.5, 0.75)")]
    [InlineData("Color(1, 0, 0, 1, 0)")]
    [InlineData("Color(NaN, 0, 0, 1)")]
    [InlineData("Color(1e100, 0, 0, 1)")]
    [InlineData("Color(load(\"res://anything\"), 0, 0, 1)")]
    public void Non_literal_or_non_finite_colours_remain_read_only(string literal)
    {
        var source = "[gd_scene format=3]\n[node name=\"Box\" type=\"ColorRect\"]\ncolor = " + literal + "\n";
        var document = Parse(source);
        Assert.False(document.GetNode(".").Property("color")!.IsEditable);
        Assert.Throws<InvalidDataException>(() => document.SetControlStyle(source, document.GetNode(".").Identity,
            null, null, new(1, 0, 0)));
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void Text_styling_replaces_only_requested_value_spans_and_retains_other_nodes_comments_and_mixed_endings()
    {
        const string source = "[gd_scene format=3]\r\n; retained owner comment\r\n" +
            "[node name=\"Hud\" type=\"Control\"]\r\nmetadata/unchanged = {\"theme\": \"keep\"}\r\n" +
            "[node name=\"Title\" type=\"Label\" parent=\".\"] ; retained header\r\n" +
            "theme_override_font_sizes/font_size  =  18 ; retained size comment\r\n" +
            "theme_override_colors/font_color = Color( 1, 1, 1, 1 ) ; retained colour comment\r\n" +
            "text = \"Keep this text\"\r\n" +
            "[node name=\"Other\" type=\"ColorRect\" parent=\".\"]\ncolor = Color(0, 0, 1, 1)\n";
        var document = Parse(source);
        var originalHash = document.SourceSha256;
        var result = document.SetControlStyle(source, document.GetNode("Title").Identity, 32, new(.25, .5, .75), null);
        Assert.Equal(source.Replace("=  18 ;", "=  32 ;", StringComparison.Ordinal)
            .Replace("Color( 1, 1, 1, 1 )", "Color(0.25, 0.5, 0.75, 1)", StringComparison.Ordinal), result);
        Assert.Equal(source, document.SourceText);
        Assert.Equal(originalHash, document.SourceSha256);
        Assert.NotEqual(originalHash, Parse(result).SourceSha256);
    }

    [Fact]
    public void Null_fields_and_semantically_unchanged_styles_preserve_exact_lexemes()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Title\" type=\"Label\"]\n" +
            "theme_override_font_sizes/font_size = 3.2e1\n" +
            "theme_override_colors/font_color = Color( .2500, 5e-1, 0.7500, 1e0 ) ; retained alpha lexeme\n";
        var doc = Parse(source); var identity = doc.GetNode(".").Identity;
        Assert.Equal(source, doc.SetControlStyle(source, identity, null, null, null));
        Assert.Equal(source, doc.SetControlStyle(source, identity, 32, new(.25, .5, .75), null));
        Assert.Equal(source.Replace("3.2e1", "24", StringComparison.Ordinal), doc.SetControlStyle(source, identity, 24, null, null));
    }

    [Theory]
    [InlineData("Label", 1)]
    [InlineData("Button", 256)]
    [InlineData("TextEdit", 24)]
    public void Missing_font_overrides_are_inserted_for_supported_builtins_without_creating_resources(string type, int size)
    {
        var source = "[gd_scene format=3]\r\n[node name=\"Text\" type=\"" + type + "\"]";
        var doc = Parse(source);
        var result = doc.SetControlStyle(source, doc.GetNode(".").Identity, size, new(1, .5, .25), null);
        Assert.Equal(source + "\r\ntheme_override_font_sizes/font_size = " + size +
            "\r\ntheme_override_colors/font_color = Color(1, 0.5, 0.25, 1)", result);
        Assert.DoesNotContain("sub_resource", result);
        Assert.DoesNotContain("ext_resource", result);
    }

    [Theory]
    [InlineData("Node2D")]
    [InlineData("TextureRect")]
    [InlineData("Panel")]
    [InlineData("CustomLabel")]
    public void Styling_does_not_guess_unregistered_or_different_node_properties(string type)
    {
        var source = "[gd_scene format=3]\n[node name=\"Other\" type=\"" + type + "\"]\n";
        var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, doc.GetNode(".").Identity, 24, null, null));
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void Font_and_rectangle_fields_cannot_be_applied_to_each_others_types()
    {
        const string box = "[gd_scene format=3]\n[node name=\"Box\" type=\"ColorRect\"]\n";
        var rectangle = Parse(box);
        Assert.Throws<InvalidDataException>(() => rectangle.SetControlStyle(box, rectangle.GetNode(".").Identity, 24, null, new(.5, .5, .5)));
        const string label = "[gd_scene format=3]\n[node name=\"Label\" type=\"Label\"]\n";
        var text = Parse(label);
        Assert.Throws<InvalidDataException>(() => text.SetControlStyle(label, text.GetNode(".").Identity, 24, null, new(.5, .5, .5)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(257)]
    public void Font_size_is_bounded_and_invalid_requests_produce_no_source(int size)
    {
        const string source = "[gd_scene format=3]\n[node name=\"Label\" type=\"Label\"]\n";
        var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, doc.GetNode(".").Identity, size, null, null));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-.001)]
    [InlineData(1.001)]
    public void Style_colour_channels_must_be_finite_and_between_zero_and_one(double channel)
    {
        const string source = "[gd_scene format=3]\n[node name=\"Box\" type=\"ColorRect\"]\n";
        var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, doc.GetNode(".").Identity, null, null, new(1, 1, 1, channel)));
    }

    [Fact]
    public void Stale_source_wrong_identity_and_unsupported_existing_values_are_rejected()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Label\" type=\"Label\"]\n" +
            "theme_override_font_sizes/font_size = \"large\"\n" +
            "theme_override_colors/font_color = ExtResource(\"unresolved\")\n";
        var doc = Parse(source); var identity = doc.GetNode(".").Identity;
        Assert.Throws<IOException>(() => doc.SetControlStyle(source + "; changed", identity, 24, null, null));
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, identity with { ProjectRoot = ProjectRoot + "-other" }, 24, null, null));
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, identity with { SceneRelativePath = "other.tscn" }, 24, null, null));
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, identity with { NodePath = "absent" }, 24, null, null));
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, identity, 24, null, null));
        Assert.Throws<InvalidDataException>(() => doc.SetControlStyle(source, identity, null, new(1, 1, 1), null));
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void The_generic_inspector_retains_the_Color_type_and_preserves_untouched_source()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Box\" type=\"ColorRect\"]\ncolor = Color(0, 0, 0, 1) ; retained\n";
        var doc = Parse(source); var identity = doc.GetNode(".").Identity;
        Assert.Equal(source.Replace("Color(0, 0, 0, 1)", "Color(.25, .5, .75, 1)", StringComparison.Ordinal),
            doc.EditProperty(source, identity, "color", "Color(.25, .5, .75, 1)"));
        Assert.Throws<InvalidDataException>(() => doc.EditProperty(source, identity, "color", "Color(.25, .5, .75)"));
        Assert.Throws<InvalidDataException>(() => doc.EditProperty(source, identity, "color", "Vector3(.25, .5, .75)"));
    }

    // Independent expected source and actual engine observation are kept separate from helper output.
    public const string EngineFixtureInitial = "[gd_scene format=3]\n; preserve fixture metadata\n" +
        "[node name=\"Hud\" type=\"Control\"]\n" +
        "[node name=\"Title\" type=\"Label\" parent=\".\"]\ntext = \"Title\"\n" +
        "[node name=\"Action\" type=\"Button\" parent=\".\"]\ntext = \"Action\"\n" +
        "[node name=\"Notes\" type=\"TextEdit\" parent=\".\"]\ntext = \"Notes\"\n" +
        "[node name=\"Backdrop\" type=\"ColorRect\" parent=\".\"]\ncolor = Color(0, 0, 0, 1) ; preserved\n";
    public const string EngineFixtureExpected = "[gd_scene format=3]\n; preserve fixture metadata\n" +
        "[node name=\"Hud\" type=\"Control\"]\n" +
        "[node name=\"Title\" type=\"Label\" parent=\".\"]\ntheme_override_font_sizes/font_size = 32\n" +
        "theme_override_colors/font_color = Color(0.25, 0.5, 0.75, 1)\ntext = \"Title\"\n" +
        "[node name=\"Action\" type=\"Button\" parent=\".\"]\ntheme_override_font_sizes/font_size = 1\n" +
        "theme_override_colors/font_color = Color(0.75, 0.5, 0.25, 1)\ntext = \"Action\"\n" +
        "[node name=\"Notes\" type=\"TextEdit\" parent=\".\"]\ntheme_override_font_sizes/font_size = 256\n" +
        "theme_override_colors/font_color = Color(0.5, 0.25, 0.75, 0.5)\ntext = \"Notes\"\n" +
        "[node name=\"Backdrop\" type=\"ColorRect\" parent=\".\"]\ncolor = Color(0.75, 0.25, 0.5, 0.5) ; preserved\n";
    public const string EngineFixtureScript = "extends SceneTree\n" +
        "func _initialize() -> void:\n    var packed = load(\"res://hud.tscn\")\n" +
        "    if packed == null:\n        quit(9)\n        return\n" +
        "    var scene = packed.instantiate()\n    root.add_child(scene)\n    _verify.call_deferred(scene)\n" +
        "func _verify(scene: Node) -> void:\n" +
        "    var checks = [[\"Title\", 32, Color(0.25, 0.5, 0.75, 1)], [\"Action\", 1, Color(0.75, 0.5, 0.25, 1)], [\"Notes\", 256, Color(0.5, 0.25, 0.75, 0.5)]]\n" +
        "    for check in checks:\n        var node = scene.get_node(check[0])\n" +
        "        if not node.has_theme_font_size_override(\"font_size\") or node.get_theme_font_size(\"font_size\") != check[1] or not node.get_theme_color(\"font_color\").is_equal_approx(check[2]):\n" +
        "            push_error(\"Style mismatch for \" + check[0])\n            quit(9)\n            return\n" +
        "    if not scene.get_node(\"Backdrop\").color.is_equal_approx(Color(0.75, 0.25, 0.5, 0.5)):\n" +
        "        push_error(\"ColorRect style mismatch\")\n        quit(9)\n        return\n" +
        "    print(\"OWNED_CONTROL_STYLES_OK\")\n    quit(0)\n";

    [Fact]
    public void Style_edits_match_the_independently_authored_engine_fixture_exactly() =>
        Assert.Equal(EngineFixtureExpected, ApplyFixture(EngineFixtureInitial));

    [Fact(SkipUnless = nameof(HasInstalledGodot), Skip = "Requires an explicitly supplied installed Godot executable.")]
    public async Task Actual_headless_Godot_observes_the_saved_font_overrides_and_rectangle_colour()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-style-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Owned control style fixture\"\n", timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(root, "hud.tscn"), EngineFixtureInitial, timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(root, "verify.gd"), EngineFixtureScript, timeout.Token);
            var workspace = new LocalGodotProjectWorkspace();
            var baseline = await workspace.ReadAsync(root, "hud.tscn", timeout.Token);
            await workspace.SaveAsync(root, baseline, ApplyFixture(baseline.Text), timeout.Token);
            Assert.Equal(EngineFixtureExpected, await File.ReadAllTextAsync(Path.Combine(root, "hud.tscn"), timeout.Token));
            var start = GodotProcessRunner.Prepare(Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE")!, root, GodotLaunchMode.Run);
            start.ArgumentList.Add("--headless"); start.ArgumentList.Add("--script"); start.ArgumentList.Add("res://verify.gd");
            foreach (var kind in new[] { "DATA", "CONFIG", "CACHE" })
                start.Environment["XDG_" + kind + "_HOME"] = Directory.CreateDirectory(Path.Combine(root, "xdg-" + kind.ToLowerInvariant())).FullName;
            using var process = new Process { StartInfo = start };
            Assert.True(process.Start());
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                }
            }
            var log = await output + await error;
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(0, GodotDiagnostics.Parse(log).ErrorCount);
            Assert.Contains("OWNED_CONTROL_STYLES_OK", log);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string ApplyFixture(string source)
    {
        var doc = Parse(source);
        foreach (var (node, size, color) in new[]
        {
            ("Title", 32, new GodotAuthoringColor(.25, .5, .75)),
            ("Action", 1, new GodotAuthoringColor(.75, .5, .25)),
            ("Notes", 256, new GodotAuthoringColor(.5, .25, .75, .5))
        })
            doc = Parse(doc.SetControlStyle(doc.SourceText, doc.GetNode(node).Identity, size, color, null));
        return doc.SetControlStyle(doc.SourceText, doc.GetNode("Backdrop").Identity, null, null, new(.75, .25, .5, .5));
    }
}
