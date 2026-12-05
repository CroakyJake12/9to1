using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Scene_picker_follows_a_file_open_refresh_and_persisted_page_restore()
    {
        using var rig = new Rig();
        var otherScene = Path.Combine(rig.Project, "authoring.tscn");
        File.Copy(rig.Scene, otherScene);
        var original = File.ReadAllBytes(otherScene);
        await using (var host = new Mounted(rig))
        {
            await host.Open(rig);
            AssertSceneChoice(host, "level.tscn");
            await OpenSourceFromFileListAsync(host, "authoring.tscn");
            await host.Act("3d");
            Assert.Equal("authoring.tscn", host.Get<TextBlock>("scene-heading").Text);
            AssertSceneChoice(host, "authoring.tscn");

            await host.Act("development");
            await ClickAuthoringControlAsync(host, "refresh");
            await host.Act("3d");
            AssertSceneChoice(host, "authoring.tscn");
            Assert.False(host.Page.HasDirtySource);
        }

        await using var reopened = new Mounted(rig);
        await ReopenSceneAsync(reopened, "authoring.tscn");
        Assert.Equal("authoring.tscn", reopened.Get<TextBlock>("scene-heading").Text);
        AssertSceneChoice(reopened, "authoring.tscn");
        Assert.Equal(original, File.ReadAllBytes(otherScene));
        Assert.Equal(original, File.ReadAllBytes(rig.Scene));
    }

    [AvaloniaFact]
    public async Task Pending_scene_choice_survives_tools_save_and_refresh_until_Open_scene_reads_it()
    {
        using var rig = new Rig();
        var otherScene = Path.Combine(rig.Project, "authoring.tscn");
        File.Copy(rig.Scene, otherScene);
        var original = File.ReadAllBytes(otherScene);
        await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        ChooseSceneForStateCheck(host, "authoring.tscn");

        await ClickAuthoringControlAsync(host, "tool-move");
        AssertSceneChoice(host, "authoring.tscn");
        Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);
        host.Get<NumericUpDown>("position-x").Value = 7;
        await ClickAuthoringControlAsync(host, "apply-transform");
        Assert.True(host.Page.HasDirtySource);
        AssertSceneChoice(host, "authoring.tscn");
        await ClickAuthoringControlAsync(host, "save-scene");
        Assert.False(host.Page.HasDirtySource);
        AssertSceneChoice(host, "authoring.tscn");
        Assert.Equal(7f, GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene)).GetNode("Player").Position.X);
        Assert.Equal(original, File.ReadAllBytes(otherScene));

        await host.Act("development");
        await ClickAuthoringControlAsync(host, "refresh");
        await host.Act("3d");
        AssertSceneChoice(host, "authoring.tscn");
        Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);
        // ActAsync presents the busy state before reading the selected scene.
        // That redraw must not replace the owner's pending choice.
        await ClickAuthoringControlAsync(host, "open-scene");
        Assert.Equal("authoring.tscn", host.Get<TextBlock>("scene-heading").Text);
        AssertSceneChoice(host, "authoring.tscn");
        Assert.Equal(2f, Assert.Single(host.Viewport.Nodes, x => x.NodePath == "Player").Position.X);
        Assert.Equal(original, File.ReadAllBytes(otherScene));
    }

    [AvaloniaFact]
    public async Task Explicitly_reopening_the_current_source_scene_resets_a_pending_alternate()
    {
        using var rig = new Rig();
        File.Copy(rig.Scene, Path.Combine(rig.Project, "alternate.tscn"));
        var original = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig);
        await host.Open(rig);
        ChooseSceneForStateCheck(host, "alternate.tscn");

        await OpenSourceFromFileListAsync(host, "level.tscn");
        await host.Act("3d");

        Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);
        AssertSceneChoice(host, "level.tscn");
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(original, File.ReadAllBytes(rig.Scene));
    }

    [AvaloniaFact]
    public async Task Refresh_falls_back_to_the_open_scene_when_a_pending_alternate_disappears()
    {
        using var rig = new Rig();
        File.Copy(rig.Scene, Path.Combine(rig.Project, "aaa.tscn"));
        var removed = Path.Combine(rig.Project, "pending.tscn");
        File.Copy(rig.Scene, removed);
        await using var host = new Mounted(rig);
        await host.Open(rig);
        ChooseSceneForStateCheck(host, "pending.tscn");
        File.Delete(removed); // Only this test's disposable project entry.

        await host.Act("development");
        await ClickAuthoringControlAsync(host, "refresh");
        await host.Act("3d");

        Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);
        AssertSceneChoice(host, "level.tscn");
        Assert.DoesNotContain(host.Get<SelectingItemsControl>("scene-picker").Items.Cast<object>(),
            x => x.ToString() == "pending.tscn");
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Preview_has_its_own_status_and_restores_the_authoring_notice_on_return()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig);
        var original = File.ReadAllBytes(rig.Scene);
        const string warning = "Attached scripts and exported runtime behaviour are not executed in this declarative authoring view.";
        // Arrange a retained renderer notice without manufacturing a running process.
        // The real engine's Running/Paused/Resume/Stop text is asserted by the native probe.
        var notice = typeof(GamesWorkspacePage).GetField("_authoringNotice", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(notice);
        notice.SetValue(host.Page, warning);
        await ClickAuthoringControlAsync(host, "tool-select");
        Assert.Contains(warning, host.Get<TextBlock>("scene-support").Text);

        await host.Act("play-scene");
        Assert.Contains("Authored layout preview", host.Get<TextBlock>("scene-support").Text);
        Assert.DoesNotContain(warning, host.Get<TextBlock>("scene-support").Text);
        Assert.Contains("Paused", host.Get<TextBlock>("viewport-mode").Text);
        Assert.Contains("actual scripts and physics", host.Get<TextBlock>("preview-info").Text);
        Assert.False(host.Page.HasDirtySource);

        await ClickAuthoringControlAsync(host, "stop-preview");
        Assert.Contains(warning, host.Get<TextBlock>("scene-support").Text);
        Assert.DoesNotContain("Running saved scene", host.Get<TextBlock>("scene-support").Text);
        Assert.Equal(original, File.ReadAllBytes(rig.Scene));
    }

    [AvaloniaFact]
    public async Task Stop_returns_the_authored_preview_to_editable_authoring()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("play-scene");
        Assert.Contains("Paused", host.Get<TextBlock>("viewport-mode").Text);
        var nodes = host.Get<SelectingItemsControl>("authoring-nodes");
        Assert.False(nodes.IsEffectivelyEnabled, "The preview hierarchy is expected to be read-only.");

        // Stop is the ordinary end of a run. Without an owned process here the
        // action itself must still leave the preview and re-enable authoring; the
        // native probe asserts the same transition after a real engine run.
        await host.Act("stop");
        Assert.Equal("3D · perspective", host.Get<TextBlock>("viewport-mode").Text);
        Assert.True(nodes.IsEffectivelyEnabled, "Stop left the scene hierarchy inert.");
        Assert.False(host.Get<Button>("stop").IsEffectivelyEnabled, "Stop stayed enabled after it returned to authoring.");
    }

    private static async Task OpenSourceFromFileListAsync(Mounted host, string relative)
    {
        await host.Act("assets");
        var files = host.Get<SelectingItemsControl>("files");
        Assert.True(files.IsEffectivelyVisible); Assert.True(files.IsEffectivelyEnabled);
        files.SelectedItem = Assert.Single(files.Items.Cast<object>(),
            x => x.ToString()!.EndsWith(" · " + relative, StringComparison.Ordinal));
        await ClickAuthoringControlAsync(host, "open-file");
        await host.Act("development");
        Assert.Equal(relative, host.Get<TextBlock>("file-heading").Text);
    }

    /// <summary>A game reopens at Contents. A level is a separate destination, so tests
    /// drive the visible Contents → file → editor route instead of assuming the old
    /// automatically opened scene.</summary>
    private static async Task ReopenSceneAsync(Mounted host, string relative)
    {
        await host.Page.InitializeAsync(host.TestCancellation);
        host.Refresh();
        await OpenSourceFromFileListAsync(host, relative);
        await host.Act("editor");
    }

    private static void ChooseSceneForStateCheck(Mounted host, string relative)
    {
        var picker = host.Get<SelectingItemsControl>("scene-picker");
        Assert.True(picker.IsEffectivelyVisible); Assert.True(picker.IsEffectivelyEnabled);
        picker.SelectedItem = Assert.Single(picker.Items.Cast<object>(), x => x.ToString() == relative);
        AssertSceneChoice(host, relative);
    }

    private static void AssertSceneChoice(Mounted host, string relative) =>
        Assert.Equal(relative, host.Get<SelectingItemsControl>("scene-picker").SelectedItem?.ToString());
}
