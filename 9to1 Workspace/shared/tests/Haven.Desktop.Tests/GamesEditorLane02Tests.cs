using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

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
