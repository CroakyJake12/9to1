using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

/// <summary>Lane 02 (Games editor/runtime parity): explicit selection clear,
/// Escape-exit from preview, snap rejection restoring the last valid text,
/// entity Copy not mutating the scene, the restored contents strip, and
/// narrow-width toolbar containment. Reuses the mounted-page Rig harness.</summary>
public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Empty_viewport_selection_clears_selection_and_closes_inspector()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Select("Player");
        Assert.Contains("Player", host.Get<TextBlock>("entity-name").Text);
        Assert.True(host.Get<TextBlock>("entity-name").IsEffectivelyVisible);

        host.Viewport.SelectNode(null);
        host.Refresh();
        await Task.Delay(50, rig.TestCancellation);
        host.Refresh();

        Assert.Null(host.Field("_selectedSceneNode"));
        // The closed inspector subtree is not materialized at all.
        Assert.DoesNotContain(host.Page.AuthoredControls(), c => c.Name == "games-entity-name");
        Assert.DoesNotContain(host.Page.AuthoredControls(), c => c.Name == "games-entity-type");
        // Selecting again is an explicit gesture and must work immediately.
        await host.Select("Player");
        Assert.Equal("Player", host.Field("_selectedSceneNode") as string);
    }

    [AvaloniaFact]
    public async Task Escape_exits_preview_to_the_editing_view()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Act("play");
        Assert.Equal("preview", host.Field("_activeView") as string);

        host.Page.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Escape
        });
        host.Refresh();
        await Task.Delay(50, rig.TestCancellation);
        host.Refresh();

        Assert.Equal("3d", host.Field("_activeView") as string);
    }

    [AvaloniaFact]
    public async Task Grabbed_editor_shortcut_handler_toggles_preview_and_escape_exits()
    {
        // The embedded engine child owns X focus during a run, so F5/F6/Escape
        // arrive via the host's grabbed-key forwarding (EditorKeyRequested),
        // which calls the same handler as the Avalonia KeyDown path.
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        var handler = typeof(GamesWorkspacePage).GetMethod("HandleEditorShortcutAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(handler);
        async Task<bool> Shortcut(Key key) =>
            await (Task<bool>)handler!.Invoke(host.Page, [key, false])!;

        Assert.True(await Shortcut(Key.F5));
        host.Refresh();
        Assert.Equal("preview", host.Field("_activeView") as string);
        Assert.True(await Shortcut(Key.Escape));
        host.Refresh();
        Assert.Equal("3d", host.Field("_activeView") as string);
        // Q/W/E/R tool keys are not editor shortcuts for this handler.
        Assert.False(await Shortcut(Key.W));
    }

    private static Haven.Application.Games.GodotSceneDocument ParseScene(string text, string relative = "scenes/main.tscn") =>
        Haven.Application.Games.GodotSceneDocument.Parse("/project", relative, text);

    [Fact]
    public void Prefab_expansion_copies_entities_retypes_the_root_and_strips_the_marker()
    {
        var target = ParseScene("[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"
            + "metadata/_9to1_level = true\n\n[node name=\"Player\" type=\"CharacterBody2D\" parent=\".\"]\n"
            + "position = Vector2(120, 90)\n");
        var prefab = ParseScene("[gd_scene format=3]\n\n[node name=\"Door\" type=\"Node\"]\n"
            + "metadata/_9to1_prefab = true\n\n[node name=\"Entity\" type=\"Node\" parent=\".\"]\n"
            + "\n[node name=\"Panel\" type=\"Sprite2D\" parent=\"Entity\"]\nposition = Vector2(10, 20)\n",
            "prefabs/Door.tscn");
        var placed = target.ExpandPrefabNodes(target.SourceText, target.Nodes[0].Identity, prefab, "Door");
        Assert.Equal("Door", placed.NodePath);
        Assert.DoesNotContain("_9to1_prefab", placed.Text);
        var result = ParseScene(placed.Text);
        var root = result.GetNode("Door");
        Assert.Equal("Node2D", root.Type);
        Assert.Equal(".", root.Parent);
        Assert.Null(root.Property("metadata/_9to1_prefab"));
        Assert.Equal("Door", result.GetNode("Door/Entity").Parent);
        var panel = result.GetNode("Door/Entity/Panel");
        Assert.Equal("Door/Entity", panel.Parent);
        Assert.Equal(10f, panel.Position.X, 3);
        Assert.Equal(20f, panel.Position.Y, 3);
        // The prefab source document is untouched by placement.
        Assert.True(Haven.Application.Games.GodotLevelStyle.IsPrefab(prefab));
    }

    [Fact]
    public void Prefab_expansion_remaps_external_resource_ids_that_collide_in_the_target()
    {
        var target = ParseScene("[gd_scene format=3]\n\n"
            + "[ext_resource type=\"Script\" path=\"res://Other.cs\" id=\"9to1_script_1\"]\n\n"
            + "[node name=\"Main\" type=\"Node2D\"]\nmetadata/_9to1_level = true\n");
        var prefab = ParseScene("[gd_scene format=3]\n\n"
            + "[ext_resource type=\"Script\" path=\"res://Mover.cs\" id=\"9to1_script_1\"]\n\n"
            + "[node name=\"Bot\" type=\"Node\"]\nmetadata/_9to1_prefab = true\n\n"
            + "[node name=\"Body\" type=\"Sprite2D\" parent=\".\"]\nscript = ExtResource(\"9to1_script_1\")\n",
            "prefabs/Bot.tscn");
        var placed = target.ExpandPrefabNodes(target.SourceText, target.Nodes[0].Identity, prefab, "Bot");
        Assert.Contains("path=\"res://Mover.cs\" id=\"9to1_prefab_1\"", placed.Text);
        Assert.Contains("path=\"res://Other.cs\" id=\"9to1_script_1\"", placed.Text);
        var result = ParseScene(placed.Text);
        Assert.Contains("9to1_prefab_1", result.GetNode("Bot/Body").Property("script")!.RawValue);
    }

    [Fact]
    public void Prefab_expansion_refuses_dimension_mismatch_subresources_and_non_prefabs()
    {
        var target = ParseScene("[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"
            + "metadata/_9to1_level = true\n");
        var threeDimensional = ParseScene("[gd_scene format=3]\n\n[node name=\"Bot\" type=\"Node\"]\n"
            + "metadata/_9to1_prefab = true\n\n[node name=\"Body\" type=\"Node3D\" parent=\".\"]\n", "prefabs/Bot.tscn");
        Assert.Throws<InvalidDataException>(() =>
            target.ExpandPrefabNodes(target.SourceText, target.Nodes[0].Identity, threeDimensional, "Bot"));

        var withSubResource = ParseScene("[gd_scene format=3]\n\n"
            + "[sub_resource type=\"StandardMaterial3D\" id=\"mat_1\"]\n\n[resource]\n\n"
            + "[node name=\"Bot\" type=\"Node\"]\nmetadata/_9to1_prefab = true\n", "prefabs/Bot.tscn");
        Assert.Throws<InvalidDataException>(() =>
            target.ExpandPrefabNodes(target.SourceText, target.Nodes[0].Identity, withSubResource, "Bot"));

        var plainScene = ParseScene("[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"
            + "metadata/_9to1_level = true\n", "scenes/other.tscn");
        Assert.Throws<InvalidDataException>(() =>
            target.ExpandPrefabNodes(target.SourceText, target.Nodes[0].Identity, plainScene, "Main"));
    }

    [AvaloniaFact]
    public async Task New_prefab_action_creates_a_prefab_template_in_contents()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Act("contents-new-prefab");
        host.Refresh();
        var path = Path.Combine(rig.Project, "new_prefab.tscn");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("_9to1_prefab = true", text);
        var document = Haven.Application.Games.GodotSceneDocument.Parse(rig.Project, "new_prefab.tscn", text);
        Assert.True(Haven.Application.Games.GodotLevelStyle.IsPrefab(document));
        Assert.False(Haven.Application.Games.GodotLevelStyle.IsLevel(document));
    }

    [AvaloniaFact]
    public async Task Invalid_snap_increment_restores_last_valid_text()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Act("tool-move");
        await host.Act("snap-toggle");
        var field = host.Get<TextBox>("snap-increment");
        field.Text = "-5";
        var commit = typeof(GamesWorkspacePage).GetMethod("CommitSnapIncrement",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(commit);
        commit!.Invoke(host.Page, null);
        host.Refresh();
        Assert.Equal("1", field.Text);
        Assert.Contains("positive finite", host.Get<TextBlock>("snap-status").Text);
    }

    [AvaloniaFact]
    public async Task Entity_copy_places_declaration_on_clipboard_without_changing_the_scene()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Select("Player");
        var document = (Haven.Application.Games.GodotSceneDocument)host.Field("_sceneDocument")!;
        var before = document.SourceText;
        var nodeCount = document.Nodes.Count;
        await host.Act("entity-copy");
        host.Refresh();
        Assert.Equal(before, document.SourceText);
        Assert.Equal(nodeCount, ((Haven.Application.Games.GodotSceneDocument)host.Field("_sceneDocument")!).Nodes.Count);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Contents_strip_is_visible_with_folder_and_numbered_empty_slots()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        Assert.True(host.Get<Button>("strip-folder").IsEffectivelyVisible);
        Assert.True(host.Get<Button>("strip-slot-0").IsEffectivelyVisible);
        Assert.Equal("1", host.Get<Button>("strip-slot-0").Content?.ToString());
    }

    [Fact]
    public void Packaged_engine_elf_machine_must_match_this_host()
    {
        string TempElf(ushort machine)
        {
            var path = Path.Combine(Path.GetTempPath(), "9to1-elf-" + Guid.NewGuid().ToString("N"));
            var bytes = new byte[20];
            bytes[0] = 0x7f; bytes[1] = (byte)'E'; bytes[2] = (byte)'L'; bytes[3] = (byte)'F';
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), machine);
            File.WriteAllBytes(path, bytes);
            return path;
        }
        var x64 = TempElf(62);
        var arm64 = TempElf(183);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(RuntimeInformation.ProcessArchitecture == Architecture.X64,
                    GodotProcessRunner.IsHostCompatibleEngineBinary(x64));
                Assert.Equal(RuntimeInformation.ProcessArchitecture == Architecture.Arm64,
                    GodotProcessRunner.IsHostCompatibleEngineBinary(arm64));
            }
            // Non-ELF launcher scripts keep spawn-decides behaviour everywhere.
            var script = Path.Combine(Path.GetTempPath(), "9to1-launcher-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(script, "#!/bin/sh\nexec godot-real \"$@\"\n");
            try { Assert.True(GodotProcessRunner.IsHostCompatibleEngineBinary(script)); }
            finally { File.Delete(script); }
        }
        finally { File.Delete(x64); File.Delete(arm64); }
    }

    [AvaloniaFact]
    public async Task Move_tool_settings_stay_inside_the_viewport_frame_at_1000px()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1000);
        await host.Open(rig);
        await host.Act("tool-move");
        await host.Act("snap-toggle");
        host.Refresh();
        var snap = host.Get<TextBox>("snap-increment");
        Assert.True(snap.IsEffectivelyVisible);
        var frame = host.Page.GetVisualDescendants().OfType<Control>()
            .Single(c => c.Name == "games-scene-viewport-frame");
        var framePoint = frame.TranslatePoint(new Avalonia.Point(), host.Window)!.Value;
        var snapPoint = snap.TranslatePoint(new Avalonia.Point(), host.Window)!.Value;
        Assert.True(snapPoint.X + snap.Bounds.Width <= framePoint.X + frame.Bounds.Width + 1,
            $"Snap field right edge {snapPoint.X + snap.Bounds.Width:0.#} exceeds frame right edge {framePoint.X + frame.Bounds.Width:0.#}.");
    }
}
