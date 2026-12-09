using System.Xml.Linq;
using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GamesHudExistingProjectEditTests
{
    private const string Project = """
        <Project Sdk="Godot.NET.Sdk/4.7.2">
          <!-- Keep this existing game editor comment. -->
          <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
        </Project>
        """;

    private const string Scene = """
        [gd_scene load_steps=2 format=3]

        [ext_resource type="Script" path="res://Logic/InputLoop.cs" id="input_root"]

        [node name="Main" type="Node2D"]
        script = ExtResource("input_root")

        [node name="Score" type="Label" parent="."]
        text = "Keep score"

        """;

    private static readonly Guid Operation = Guid.Parse("76d705c057ee450a89b1b2ca3de4b716");
    private static readonly GamesSavedHudPlayDeclaration Attachment = new("Hud/Menu.cui", new('a',64),
        "menu.resume", GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256);

    [Fact]
    public void BindsNewHudToTheActualExistingRootAndKeepsTheExistingScene()
    {
        var scene = GodotSceneDocument.Parse("/tmp/9to1-existing-hud-test", "scenes/Main.tscn", Scene);
        var proposed = Plan(scene, Project, "Logic/InputLoop.cs");
        Assert.Equal(4, proposed.Effects.Count);
        Assert.Equal(new[] { "GameCuiHud.cs", "Hud/9to1-game-hud-runtime.sha256", "Arcade.csproj", "scenes/Main.tscn" },
            proposed.Effects.Select(effect => effect.Path));
        Assert.Null(proposed.Effects[0].BeforeSha256);
        Assert.NotEqual(proposed.Effects[3].BeforeSha256, proposed.Effects[3].AfterSha256);
        Assert.Contains("Keep this existing game editor comment.", proposed.ProjectText);
        Assert.Contains("Version=\"[0.1.0-preview.2]\"", proposed.ProjectText);
        var items = XDocument.Parse(proposed.ProjectText).Root!.Elements("ItemGroup").Last().Elements("None").ToArray();
        var removal = items[0];
        var manifest = items[1];
        Assert.Equal(2, items.Length);
        Assert.Equal("Hud/9to1-game-hud-runtime.sha256", (string?)Assert.Single(removal.Attributes()));
        Assert.Equal("Remove", Assert.Single(removal.Attributes()).Name.LocalName);
        Assert.Equal("Hud/9to1-game-hud-runtime.sha256", (string?)manifest.Attribute("Include"));
        Assert.Equal("PreserveNewest", (string?)manifest.Attribute("CopyToOutputDirectory"));
        Assert.Equal("9to1-game-hud-runtime.sha256", (string?)manifest.Attribute("TargetPath"));
        Assert.Equal(3, manifest.Attributes().Count());
        Assert.Contains("Logic/InputLoop.cs", proposed.SceneText);
        Assert.Contains("Keep score", proposed.SceneText);
        Assert.DoesNotContain("StarterGame.cs", proposed.SceneText);
        var saved = GodotSceneDocument.Parse(scene.ProjectRoot, scene.SceneRelativePath, proposed.SceneText);
        Assert.Equal(Attachment with { SetupOperationId = Operation }, saved.ReadCanonicalSavedHud());
        Assert.Equal("Logic/InputLoop.cs", saved.ReadHudRootScript());
    }

    [Fact]
    public void RefusesAReviewForAnotherScriptOrAnAlreadyActiveHud()
    {
        var scene = GodotSceneDocument.Parse("/tmp/9to1-existing-hud-test", "scenes/Main.tscn", Scene);
        Assert.Throws<InvalidDataException>(() => Plan(scene, Project, "Logic/Other.cs"));
        var proposed = Plan(scene, Project, "Logic/InputLoop.cs");
        var already = GodotSceneDocument.Parse(scene.ProjectRoot, scene.SceneRelativePath, proposed.SceneText);
        Assert.Throws<InvalidDataException>(() => Plan(already, Project, "Logic/InputLoop.cs"));
    }

    [Theory]
    [InlineData("<Import Project=\"external.props\" />")]
    [InlineData("<PropertyGroup><RestoreSources>https://example.invalid</RestoreSources></PropertyGroup>")]
    [InlineData("<ItemGroup><PackageReference Include=\"Existing\" Version=\"9.0.0\" /></ItemGroup>")]
    [InlineData("<ItemGroup><Compile Remove=\"Logic/*.cs\" /></ItemGroup>")]
    public void RefusesUnreviewedProjectBuildScope(string altered)
    {
        var scene = GodotSceneDocument.Parse("/tmp/9to1-existing-hud-test", "scenes/Main.tscn", Scene);
        var changed = Project.Replace("</Project>", altered + "\n</Project>", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Plan(scene, changed, "Logic/InputLoop.cs"));
    }

    private static GamesHudExistingProjectEdit Plan(GodotSceneDocument scene, string project, string script) =>
        GamesHudExistingProjectEdit.Prepare(scene, Attachment, "Arcade.csproj", project, script,
            GamesSavedHudPlayDeclaration.CompanionSha256, GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, Operation);
}
