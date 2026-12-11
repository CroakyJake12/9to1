using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

/// <summary>Lane 03 (Games shell/Atlas): the authored CUI markup carries the
/// CUI-first palette, a visible inspector type line and the contents strip,
/// and the shell presents a populated inspector plus a root-default parent
/// for the Add dialog. Markup is read from the embedded resource the page
/// actually loads, so a stale source file cannot pass.</summary>
public sealed class GamesShellMarkupV8Tests
{
    private static string EmbeddedCui()
    {
        using var stream = typeof(GamesWorkspacePage).Assembly.GetManifestResourceStream(
            "Haven.Desktop.GamesWorkspace.cui")
            ?? throw new InvalidOperationException("Embedded GamesWorkspace.cui is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Palette_uses_Cui_names_not_Godot_Control_or_Label()
    {
        var cui = EmbeddedCui();
        Assert.Contains("id=\"games-palette-control\" Content=\"Canvas\"", cui);
        Assert.Contains("id=\"games-palette-label\" Content=\"Text\"", cui);
        Assert.Contains("id=\"games-palette-button\" Content=\"Button\"", cui);
        Assert.DoesNotContain("Content=\"Control\"", cui);
        Assert.DoesNotContain("Content=\"Label\"", cui);
        // Every palette action is reachable by keyboard as well as drag:
        // each carries an accessible name describing the CUI component.
        Assert.Contains("AccessibleName=\"Add a CUI Canvas UI component\"", cui);
        Assert.Contains("AccessibleName=\"Add a CUI Text UI component\"", cui);
    }

    [Fact]
    public void Inspector_type_is_presented_and_panels_use_the_bounded_panel_surface()
    {
        var cui = EmbeddedCui();
        var typeLine = cui.Split('\n').Single(line => line.Contains("games-entity-type", StringComparison.Ordinal));
        Assert.DoesNotContain("IsVisible=\"False\"", typeLine);
        Assert.Contains("CuiPanelBrush", cui);
        Assert.DoesNotContain("Background=\"{Resource CuiPanel2Brush}\" IsVisible=\"{Binding Games.Outliner}\"", cui);
        Assert.DoesNotContain("Background=\"{Resource CuiPanel2Brush}\" IsVisible=\"{Binding Games.Details}\"", cui);
    }

    [Fact]
    public void Contents_strip_has_folder_and_three_slots_and_assignment_panel_is_contextual()
    {
        var cui = EmbeddedCui();
        // Games V3.1 §9: the contents strip has exactly four slots (folder +
        // three asset shortcuts). Empty slots show their number, not a blank.
        Assert.Contains("id=\"games-contents-strip\"", cui);
        Assert.Contains("id=\"games-strip-folder\"", cui);
        Assert.Contains("id=\"games-strip-slot-0\"", cui);
        Assert.Contains("id=\"games-strip-slot-1\"", cui);
        Assert.Contains("id=\"games-strip-slot-2\"", cui);
        // The assignment picker is not a permanently painted duplicate of the
        // Contents file list: its panel only appears with a selected asset.
        Assert.Contains("IsVisible=\"{Binding Games.HasAsset}\" id=\"games-auto-385\"", cui);
        Assert.Contains("Assign to selected entity", cui);
        Assert.DoesNotContain("Text=\"Scene files\"", cui);
    }
}

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task ShellV8_inspector_shows_selected_entity_name_and_type_and_panes_are_visible()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Select("Player");

        Assert.True(host.Get<ListBox>("authoring-nodes").IsEffectivelyVisible);
        var name = host.Get<TextBlock>("entity-name");
        var type = host.Get<TextBlock>("entity-type");
        Assert.True(name.IsEffectivelyVisible);
        Assert.True(type.IsEffectivelyVisible);
        Assert.Contains("Player", name.Text);
        Assert.False(string.IsNullOrWhiteSpace(type.Text));
    }

    [AvaloniaFact]
    public async Task ShellV8_add_dialog_defaults_to_the_scene_root_parent()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        // No explicit selection: Add must still name a real parent (the root)
        // instead of reporting "Select a parent object in the hierarchy first."
        await host.Act("hierarchy-add");
        var help = host.Get<TextBlock>("component-dialog-help").Text ?? "";
        Assert.DoesNotContain("Select a parent object in the hierarchy first", help);
        Assert.True(host.Get<Button>("add-component").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task ShellV8_ui_palette_presents_Cui_component_names()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Act("ui");
        Assert.Equal("Canvas", host.Get<Button>("palette-control").Content);
        Assert.Equal("Text", host.Get<Button>("palette-label").Content);
        Assert.Equal("Button", host.Get<Button>("palette-button").Content);
    }
}
