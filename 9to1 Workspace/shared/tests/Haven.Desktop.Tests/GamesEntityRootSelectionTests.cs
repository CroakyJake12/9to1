using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Haven.Application.Games;

namespace Haven.Desktop.Tests;

/// <summary>Lane 01-entity regression tests for the owner P0 defect: a reusable
/// UI scene opened with no selected parent left the palette and Add-object
/// disabled behind "Select a parent object in the hierarchy first.", with no
/// visible root selection. The fixed contract: an open scene always presents
/// one visible selected object (the scene root / root UI canvas by default),
/// the palette resolves the canvas parent from a selected leaf element, and
/// both pointer and keyboard placement add real CUI-mapped elements that
/// undo, save and reopen.</summary>
public sealed partial class GamesNativeAuthoringTests
{
    private static void ClearSceneSelection(Mounted host) =>
        typeof(Haven.Desktop.Views.Pages.Games.GamesWorkspacePage)
            .GetField("_selectedSceneNode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(host.Page, null);

    [AvaloniaFact]
    public async Task Ui_view_with_no_selection_defaults_to_the_root_canvas_visibly()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1480);
        await host.Open(rig);
        await host.Act("development");
        await host.Act("ui");

        // No explicit selection was made in the UI view: the root canvas is
        // selected, shown as the hierarchy selection, inspected, and the
        // palette is enabled against it.
        Assert.Equal("HUD", host.Viewport.SelectedPath);
        Assert.Equal("HUD", host.Get<TextBlock>("entity-name").Text);
        var nodes = host.Get<ListBox>("authoring-nodes");
        Assert.Contains("HUD", nodes.SelectedItem?.ToString() ?? "");
        Assert.True(host.Get<Button>("palette-label").IsEffectivelyEnabled);
        Assert.True(host.Get<Button>("palette-button").IsEffectivelyEnabled);

        // Losing the selection entirely (the state the owner reached) must
        // recover to the same visible root on the next presentation, not
        // strand the palette behind a "select a parent first" refusal.
        ClearSceneSelection(host);
        await host.Act("fit-scene");
        Assert.Equal("HUD", host.Viewport.SelectedPath);
        Assert.Equal("HUD", host.Get<TextBlock>("entity-name").Text);
        Assert.True(host.Get<Button>("palette-label").IsEffectivelyEnabled);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Palette_from_a_leaf_element_places_inside_its_canvas_by_keyboard_undo_redo_save_reopen()
    {
        using var rig = new Rig();
        var originalBytes = File.ReadAllBytes(rig.Scene);
        await using (var host = new Mounted(rig, 1480))
        {
        var source = await OpenUiDesignerAsync(host, rig);
        var original = source.Text!;

        // A leaf Text element is selected: the palette targets its canvas
        // parent instead of disabling until the user finds the parent row.
        await host.Select("HUD/Score");
        var palette = host.Get<Button>("palette-label");
        Assert.True(palette.IsEffectivelyEnabled);
        Assert.Contains("inside HUD", ToolTip.GetTip(palette) as string ?? "");

        // Keyboard creation, through the real focused control.
        Assert.True(palette.Focus());
        UiWindow(host).KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        await SettleUiDesignerAsync(host);

        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(originalBytes, File.ReadAllBytes(rig.Scene));
        var drafted = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!);
        var created = drafted.GetNode("HUD/Label");
        Assert.Equal("Label", created.Type);
        Assert.Equal("HUD", created.Parent);
        Assert.Equal("HUD/Label", host.Viewport.SelectedPath);
        Assert.Contains("Added Text inside HUD", host.Get<TextBlock>("status").Text);

        await host.Act("history-undo");
        Assert.Equal(original, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == "HUD/Label");

        await host.Act("history-redo");
        Assert.Contains(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == "HUD/Label");
        await host.Act("save-scene");
        Assert.False(host.Page.HasDirtySource);
        Assert.Contains("HUD/Label", GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene)).Nodes.Select(n => n.NodePath));
        }

        await using var reopened = new Mounted(rig, 1480);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Contains(GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene)).Nodes,
            node => node.NodePath == "HUD/Label");
        Assert.Equal("HUD/Label", reopened.Viewport.SelectedPath);
    }

    [AvaloniaFact]
    public async Task Reusable_ui_scene_adds_an_object_under_its_root_without_a_prior_selection()
    {
        using var rig = new Rig();
        File.WriteAllText(rig.Scene, """
            [gd_scene load_steps=1 format=3]

            [node name="Settings" type="Control"]
            layout_mode = 3
            anchors_preset = 15
            anchor_right = 1.0
            anchor_bottom = 1.0
            grow_horizontal = 2
            grow_vertical = 2

            [node name="Title" type="Label" parent="."]
            offset_left = 16.0
            offset_top = 16.0
            offset_right = 216.0
            offset_bottom = 44.0
            text = "Settings"
            """ + "\n");
        await using var host = new Mounted(rig, 1480);
        await host.Open(rig);
        await host.Act("development");
        var source = host.Get<TextBox>("source"); // Keep the real editor reference while its authored view is hidden.
        await host.Act("ui");

        // The scene root's stable path is "."; its authored name is Settings.
        Assert.Equal(".", host.Viewport.SelectedPath);
        Assert.Equal("Settings", host.Get<TextBlock>("entity-name").Text);
        await host.Act("hierarchy-add");
        Assert.Contains("scene root", host.Get<TextBlock>("component-dialog-help").Text, StringComparison.Ordinal);
        Assert.True(host.Get<Button>("add-component").IsEffectivelyEnabled);

        host.Get<SelectingItemsControl>("component-type").SelectedItem = "Button";
        host.Get<TextBox>("component-name").Text = "PlayButton";
        await ClickAuthoringControlAsync(host, "add-component");

        Assert.True(host.Page.HasDirtySource);
        var drafted = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!);
        var created = drafted.GetNode("PlayButton");
        Assert.Equal("Button", created.Type);
        Assert.Equal(".", created.Parent);
        Assert.Equal("PlayButton", host.Viewport.SelectedPath);

        await host.Act("history-undo");
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == "PlayButton");
        await host.Act("history-redo");
        await host.Act("save-scene");
        Assert.False(host.Page.HasDirtySource);
        Assert.Contains(GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene)).Nodes,
            node => node.NodePath == "PlayButton");
    }
}
