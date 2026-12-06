using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>The read-only import check that keeps a first Play from opening a
/// valid scene that draws nothing. These use real files; they do not run the
/// engine or claim a rendered result.</summary>
public sealed class GamesAssetImportTests
{
    [Fact]
    public void Scene_texture_without_an_import_sidecar_is_reported_before_play()
    {
        using var project = new Fixture();
        project.Write("main.gd", "extends Sprite2D\n");
        project.Write("smoke.png", [1, 2, 3]);
        project.Write("level.tscn", Scene(("Script", "main.gd", "1_script"), ("Texture2D", "smoke.png", "2_tex")));
        Assert.Equal(["smoke.png"], GodotAssetImports.Outstanding(project.Root, "level.tscn"));
    }

    [Fact]
    public void A_script_and_an_imported_asset_need_no_repeat_import()
    {
        using var project = new Fixture();
        project.Write("main.gd", "extends Sprite2D\n");
        project.Write("smoke.png", [1, 2, 3]);
        project.Write("smoke.png.import", "[remap]\nimporter=\"texture\"\n");
        project.Write("scene.tscn", Scene(("Texture2D", "smoke.png", "2_tex")));
        project.Write("level.tscn", Scene(("Script", "main.gd", "1_script"), ("PackedScene", "scene.tscn", "2_scene")));
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "level.tscn"));
    }

    [Fact]
    public void A_copied_scene_with_a_sidecar_rebuilds_when_generated_cache_is_missing_or_empty()
    {
        using var project = new Fixture();
        project.Write("smoke.png", [1, 2, 3]);
        project.Write("smoke.png.import", "[remap]\nimporter=\"texture\"\n");
        project.Write("level.tscn", Scene(("Texture2D", "smoke.png", "2_tex")));
        Assert.Equal(["smoke.png"], GodotAssetImports.Outstanding(project.Root, "level.tscn"));

        var imported = Directory.CreateDirectory(Path.Combine(project.Root, ".godot", "imported"));
        Assert.Equal(["smoke.png"], GodotAssetImports.Outstanding(project.Root, "level.tscn"));
        File.WriteAllBytes(Path.Combine(imported.FullName, "smoke.png-check.ctex"), [1]);
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "level.tscn"));
    }

    [Fact]
    public void A_partially_copied_cache_rebuilds_only_the_asset_whose_generated_file_is_missing()
    {
        using var project = new Fixture();
        project.Write("smoke.png", [1, 2, 3]);
        project.Write("spark.png", [4, 5]);
        project.Write("smoke.png.import", Sidecar("smoke.png", "smoke.png-a.ctex"));
        project.Write("spark.png.import", Sidecar("spark.png", "spark.png-b.ctex"));
        project.Write("level.tscn", Scene(("Texture2D", "smoke.png", "2_smoke"), ("Texture2D", "spark.png", "3_spark")));
        var imported = Directory.CreateDirectory(Path.Combine(project.Root, ".godot", "imported"));
        File.WriteAllBytes(Path.Combine(imported.FullName, "smoke.png-a.ctex"), [1]);
        Assert.Equal(["spark.png"], GodotAssetImports.Outstanding(project.Root, "level.tscn"));

        File.WriteAllBytes(Path.Combine(imported.FullName, "spark.png-b.ctex"), [1]);
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "level.tscn"));
    }

    [Fact]
    public void A_sidecar_cannot_point_the_check_outside_the_generated_cache()
    {
        using var project = new Fixture();
        project.Write("smoke.png", [1, 2, 3]);
        project.Write("smoke.png.import", "[remap]\npath=\"res://.godot/imported/../../escape.ctex\"\n");
        project.Write("level.tscn", Scene(("Texture2D", "smoke.png", "2_tex")));
        var imported = Directory.CreateDirectory(Path.Combine(project.Root, ".godot", "imported"));
        File.WriteAllBytes(Path.Combine(imported.FullName, "other.ctex"), [1]);
        // The rejected target is not followed and cannot make the asset
        // outstanding on its own.
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "level.tscn"));
    }

    [Fact]
    public void An_asset_outside_the_project_or_a_missing_scene_is_never_reported()
    {
        using var project = new Fixture();
        project.Write("level.tscn", Scene(("Texture2D", "../escape.png", "1_tex")));
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "level.tscn"));
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "missing.tscn"));
        Assert.Empty(GodotAssetImports.Outstanding(project.Root, "../level.tscn"));
    }

    private static string Scene(params (string Type, string Path, string Id)[] resources) =>
        "[gd_scene load_steps=" + (resources.Length + 1) + " format=3]\n\n"
        + string.Concat(resources.Select(x =>
            $"[ext_resource type=\"{x.Type}\" path=\"res://{x.Path}\" id=\"{x.Id}\"]\n"))
        + "\n[node name=\"Level\" type=\"Node2D\"]\n";

    // The shape the engine writes for one imported file: the remap names the
    // generated entry and dest_files repeats it for the dependency tracker.
    private static string Sidecar(string asset, string generated) =>
        "[remap]\n\nimporter=\"texture\"\ntype=\"CompressedTexture2D\"\n"
        + $"path=\"res://.godot/imported/{generated}\"\n\n[deps]\n\n"
        + $"source_file=\"res://{asset}\"\ndest_files=[\"res://.godot/imported/{generated}\"]\n";

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-imports-" + Guid.NewGuid().ToString("N"));

        public Fixture() => Directory.CreateDirectory(Root);

        public void Write(string relative, string text) =>
            File.WriteAllText(Path.Combine(Root, relative), text);

        public void Write(string relative, byte[] bytes) =>
            File.WriteAllBytes(Path.Combine(Root, relative), bytes);

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }
    }
}
