using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesLevelRuntimeMaterialTests
{
    [Fact]
    public void Runtime_keeps_a_mesh_flat_when_its_own_material_override_is_a_base_material()
    {
        var script = GodotLevelRuntimeScript.Text;
        // GeometryInstance3D.material_override takes precedence over the
        // per-surface materials set below it.
        Assert.Contains("if mesh.material_override != null:", script);
        Assert.Contains("if mesh.material_override is BaseMaterial3D:", script);
        Assert.Contains("var override_material := mesh.material_override.duplicate() as BaseMaterial3D", script);
        Assert.Contains("override_material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED", script);
        Assert.Contains("mesh.material_override = override_material", script);
        // A custom shader is honestly reported, not presented as flat.
        Assert.Contains("Lit left a custom 3D material override unchanged", script);
        // The generated and surface-override materials remain covered.
        Assert.Contains("CanvasItemMaterial.LIGHT_MODE_UNSHADED", script);
        Assert.Contains("BaseMaterial3D.SHADING_MODE_UNSHADED", script);
    }

    [Fact]
    public async Task Installing_the_runtime_upgrades_an_earlier_generated_runtime_in_place()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-level-material-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var script = Path.Combine(root, "addons", "9to1_level_runtime", "level_runtime.gd");
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            File.WriteAllText(Path.Combine(root, "project.godot"),
                "config_version=5\n\n[application]\nconfig/name=\"Disposable material fixture\"\n");
            // A project configured by the immediately preceding Games build
            // keeps its runtime and gains only the new override handling.
            Assert.DoesNotContain("mesh.material_override != null", GodotLevelRuntimeScript.PreviousText);
            Assert.Contains("func _apply_unshaded_mesh(mesh: MeshInstance3D) -> void:", GodotLevelRuntimeScript.PreviousText);
            Assert.True(GodotLevelRuntimeScript.PreviousText.Length < GodotLevelRuntimeScript.Text.Length);
            File.WriteAllText(script, GodotLevelRuntimeScript.PreviousText);
            var workspace = new LocalGodotProjectWorkspace();

            var result = await workspace.EnsureLevelRuntimeAsync(root, CancellationToken.None);

            Assert.False(result.ScriptCreated);
            Assert.True(result.ScriptUpdated);
            Assert.Equal(GodotLevelRuntimeScript.Text, File.ReadAllText(script));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Installing_the_runtime_preserves_the_projects_other_settings()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-level-material-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var script = Path.Combine(root, "addons", "9to1_level_runtime", "level_runtime.gd");
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            var config = Path.Combine(root, "project.godot");
            File.WriteAllText(config, "config_version=5\n\n[application]\nconfig/name=\"Disposable material fixture\"\n");
            var workspace = new LocalGodotProjectWorkspace();

            var result = await workspace.EnsureLevelRuntimeAsync(root, CancellationToken.None);

            Assert.True(result.ScriptCreated);
            Assert.True(result.ProjectUpdated);
            var written = File.ReadAllText(script);
            Assert.Contains("if mesh.material_override != null:", written);
            Assert.Contains("config/name=\"Disposable material fixture\"", File.ReadAllText(config));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
