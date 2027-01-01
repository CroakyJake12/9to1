using System.Xml.Linq;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesShellMarkupV8Tests
{
    private static XElement Shell()
    {
        using var stream = typeof(GamesWorkspacePage).Assembly.GetManifestResourceStream(
            "Haven.Desktop.GamesWorkspace.cui")
            ?? throw new InvalidOperationException("Embedded GamesWorkspace.cui is missing.");
        return XElement.Load(stream);
    }

    private static XElement Find(XElement root, string id) =>
        Assert.Single(root.Descendants(), element => (string?)element.Attribute("id") == "games-" + id);

    [Fact]
    public void Embedded_workspace_uses_profile_colours_and_unique_control_ids()
    {
        var root = Shell();
        Assert.Equal("user_preference", (string?)root.Element("Theme")?.Attribute("Name"));
        Assert.Equal("{Resource CuiWorkspaceBrush}", (string?)Find(root, "page").Attribute("Background"));
        var ids = root.DescendantsAndSelf().Attributes("id").Select(a => a.Value).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (var foreground in root.Descendants().Attributes("Foreground"))
            Assert.StartsWith("{Resource Cui", foreground.Value);
        foreach (var button in root.Descendants("Button"))
            Assert.True(!string.IsNullOrWhiteSpace((string?)button.Attribute("AccessibleName")) ||
                !string.IsNullOrWhiteSpace((string?)button.Attribute("Content")), (string?)button.Attribute("id"));
    }

    [Fact]
    public void Scene_tools_are_distinct_from_the_optional_editor_and_HUD()
    {
        var root = Shell();
        var editor = Find(root, "level-editor");
        Assert.Equal("{Binding Games.CanonicalProject}", (string?)editor.Attribute("IsVisible"));
        foreach (var tool in new[] { "select", "pan", "move", "rotate", "scale" })
        {
            var button = Find(editor, "level-" + tool);
            Assert.Equal("{Binding Games.LevelTool." + tool + "}", (string?)button.Attribute("Selected"));
            Assert.NotEmpty((string)button.Attribute("AccessibleName")!);
        }
        Assert.Equal("{Binding Games.HasEditor}", (string?)Find(editor, "level-run").Attribute("IsVisible"));
        Assert.Contains("UE6", (string)Find(editor, "canonical-open-ue6").Attribute("Content")!);
        var viewport = Find(editor, "canonical-scene-preview");
        Assert.DoesNotContain(Find(editor, "canonical-hud-preview"), viewport.Descendants());
        Assert.NotEmpty((string)Find(editor, "canonical-add-hud").Attribute("AccessibleName")!);
        Assert.NotEmpty((string)Find(editor, "canonical-click-hud").Attribute("AccessibleName")!);
    }

    [Theory]
    [InlineData("position")]
    [InlineData("rotation")]
    [InlineData("scale")]
    public void Inspector_groups_labelled_axes_beside_their_corresponding_command(string property)
    {
        var editor = Find(Shell(), "level-editor");
        var apply = Find(editor, "canonical-set-" + property);
        foreach (var axis in new[] { "x", "y", "z" })
        {
            var field = Find(editor, "canonical-" + property + "-" + axis);
            Assert.Equal("Entity transform " + property + " " + axis.ToUpperInvariant(), (string?)field.Attribute("AccessibleName"));
            Assert.Same(apply.Parent, field.Parent);
        }
    }
}
