using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Hud_height_field_edits_only_the_selected_vertical_span_and_keeps_selection_after_save_and_reopen()
    {
        using var rig = new Rig();
        string saved;
        await using (var host = new Mounted(rig, 1480))
        {
            var source = await OpenUiDesignerAsync(host, rig);
            await host.Select("HUD/Score");
            var original = source.Text!;
            var height = host.Get<NumericUpDown>("hud-height");
            Assert.True(height.IsEffectivelyVisible); Assert.True(height.IsEffectivelyEnabled);
            Assert.Equal(44m, height.Value); Assert.Equal(190m, host.Get<NumericUpDown>("hud-width").Value);
            height.Value = 83;
            await ClickUiButtonAsync(host, host.Get<Button>("apply-hud"));

            Assert.Equal("HUD/Score", host.Viewport.SelectedPath);
            Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);
            Assert.True(host.Page.HasDirtySource);
            Assert.Equal(original.Replace("offset_bottom = 68.0", "offset_bottom = 107", StringComparison.Ordinal), source.Text);
            Assert.Equal(original, File.ReadAllText(rig.Scene));
            Assert.Equal(83m, host.Get<NumericUpDown>("hud-height").Value);
            await host.Act("save-scene");
            Assert.Equal("HUD/Score", host.Viewport.SelectedPath);
            Assert.False(host.Page.HasDirtySource);
            saved = File.ReadAllText(rig.Scene);
            Assert.Equal(source.Text, saved);
            var layout = GodotSceneDocument.Parse(rig.Project, "level.tscn", saved).GetNode("HUD/Score").Control!;
            Assert.Equal(24, layout.OffsetTop); Assert.Equal(107, layout.OffsetBottom);
            Assert.Equal(24, layout.OffsetLeft); Assert.Equal(214, layout.OffsetRight);
        }
        await using var reopened = new Mounted(rig, 1480);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Equal(GamesSceneViewKind.Hud, reopened.Viewport.ViewKind);
        Assert.Equal("HUD/Score", reopened.Viewport.SelectedPath);
        Assert.Equal(83m, reopened.Get<NumericUpDown>("hud-height").Value);
        Assert.Equal(saved, File.ReadAllText(rig.Scene));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Height_inspection_honours_authored_minimum_and_unresolved_ancestor_refusals(bool unresolved)
    {
        using var rig = new Rig();
        var original = File.ReadAllText(rig.Scene);
        var fixture = unresolved
            ? original.Replace("[node name=\"HUD\" type=\"Control\" parent=\".\"]",
                "[node name=\"HUD\" type=\"Control\" parent=\".\"]\nscale = Vector2(2, 2)", StringComparison.Ordinal)
            : original.Replace("text = \"Score\"", "custom_minimum_size = Vector2(0, 50)\ntext = \"Score\"", StringComparison.Ordinal);
        File.WriteAllText(rig.Scene, fixture);
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        await host.Select("HUD/Score");
        var height = host.Get<NumericUpDown>("hud-height");
        Assert.Equal(!unresolved, height.IsEffectivelyEnabled);
        if (!unresolved) Assert.Equal(50m, height.Value);
        // Programmatic action admission must enforce the same rule as disabled CUI controls.
        height.Value = unresolved ? 80 : 40;
        host.Get<TextBox>("hud-text").Text = "Must not partially apply";
        await host.Act("apply-hud");
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(fixture, source.Text); Assert.Equal(fixture, File.ReadAllText(rig.Scene));
        Assert.Equal("HUD/Score", host.Viewport.SelectedPath);
        Assert.Contains(unresolved ? "ancestor" : "minimum", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Add_component_defaults_follow_each_view_and_restore_its_explicit_type_choice()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        var source = File.ReadAllBytes(rig.Scene);
        await host.Open(rig);
        await host.Act("hierarchy-add");
        Assert.Equal("Node3D", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        await host.Act("ui");
        Assert.Equal("Control", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        host.Get<SelectingItemsControl>("component-type").SelectedItem = "Label";
        await host.Act("2d");
        Assert.Equal("Node2D", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        host.Get<SelectingItemsControl>("component-type").SelectedItem = "Sprite2D";
        await host.Act("ui");
        Assert.Equal("Label", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        await host.Act("2d");
        Assert.Equal("Sprite2D", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        await host.Act("3d");
        Assert.Equal("Node3D", host.Get<SelectingItemsControl>("component-type").SelectedItem);
        Assert.False(host.Page.HasDirtySource); Assert.Equal(source, File.ReadAllBytes(rig.Scene));
    }

    [AvaloniaFact]
    public async Task Ui_palette_Control_pointer_drop_creates_one_positioned_child_and_round_trips_the_project() =>
        await QualifyUiPaletteDropAsync("control", "Control", 96, checkWithInstalledEngine: true);

    [AvaloniaFact]
    public async Task Ui_palette_Label_pointer_drop_creates_one_positioned_text_child_and_round_trips_the_project() =>
        await QualifyUiPaletteDropAsync("label", "Label", 48, checkWithInstalledEngine: false);

    [AvaloniaFact]
    public async Task Palette_fixture_cleanup_joins_the_actual_pending_action_before_discarding_its_draft()
    {
        using var rig = new Rig();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        Task Authorize(CancellationToken token)
        {
            if (!hold) return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task.WaitAsync(token);
        }
        var host = new Mounted(rig, 1480, Authorize);
        try
        {
            var source = await OpenUiDesignerAsync(host, rig);
            var original = source.Text!;
            var placedDraftObserved = false;
            source.PropertyChanged += (_, args) =>
            {
                if (args.Property == TextBox.TextProperty && source.Text?.Contains(
                    "[node name=\"Label\" type=\"Label\" parent=\"HUD\"]", StringComparison.Ordinal) == true)
                    placedDraftObserved = true;
            };
            // The palette lives in the contextual add dialog. Open it before holding
            // authorization so the held gate belongs to the placement gesture, not to
            // the dialog action the fixture is waiting on.
            await host.Act("hierarchy-add");
            hold = true;
            BeginUiPointerDrag(host, host.Get<Button>("palette-label"));
            var target = UiCanvasTarget(host, new(320, 180));
            var window = UiWindow(host);
            window.MouseMove(target); window.MouseUp(target, MouseButton.Left);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            Assert.True(host.Page.HasActiveWork);
            Assert.Equal(original, source.Text);

            var cleanup = host.DisposeAsync().AsTask();
            Assert.False(cleanup.IsCompleted); // The owner is still waiting for the same gesture's authorization.
            hold = false; release.TrySetResult();
            await cleanup.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);

            Assert.True(placedDraftObserved); // Cleanup joined the actual placement, rather than cancelling or bypassing it.
            Assert.False(host.Page.HasActiveWork); Assert.False(host.Page.HasDirtySource);
            Assert.False(window.IsVisible);
            Assert.Equal(original, File.ReadAllText(rig.Scene));
        }
        finally
        {
            hold = false; release.TrySetResult();
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Palette_fixture_retains_the_primary_failure_when_a_missing_source_also_blocks_cleanup()
    {
        using var rig = new Rig();
        var host = new Mounted(rig, 1480);
        var original = File.ReadAllText(rig.Scene);
        try
        {
            var source = await OpenUiDesignerAsync(host, rig);
            source.Text += "; unsaved fixture draft\n";
            var primary = new InvalidOperationException("Primary palette assertion marker");
            var captured = host.CaptureFailure(primary, "draft assertion regression");
            File.Delete(rig.Scene); // Only this disposable fixture; a refused reload cannot discard its draft.

            var errors = await Assert.ThrowsAsync<AggregateException>(async () => await host.DisposeAsync());

            Assert.Equal(2, errors.InnerExceptions.Count);
            Assert.Same(captured, errors.InnerExceptions[0]);
            Assert.Same(primary, errors.InnerExceptions[0].InnerException);
            Assert.Contains("Before:", errors.InnerExceptions[1].Message);
            Assert.Contains("After:", errors.InnerExceptions[1].Message);
            Assert.Contains("Dirty=True", errors.InnerExceptions[1].Message);
            Assert.Contains("Settle Games work", errors.InnerExceptions[1].InnerException!.Message);
            Assert.True(host.Page.HasDirtySource);
            Assert.Contains("; unsaved fixture draft", source.Text);
        }
        finally
        {
            File.WriteAllText(rig.Scene, original);
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Ui_palette_Escape_and_outside_release_preserve_the_source_and_do_not_create_children()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var original = source.Text!;
        var window = UiWindow(host);
        await host.Act("hierarchy-add");
        var button = host.Get<Button>("palette-label");
        BeginUiPointerDrag(host, button);
        var target = UiCanvasTarget(host, new(320, 180));
        window.MouseMove(target);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        window.MouseUp(target, MouseButton.Left);
        await SettleUiDesignerAsync(host);
        Assert.Equal(original, source.Text);
        Assert.False(host.Page.HasDirtySource);

        BeginUiPointerDrag(host, button);
        var outside = new Point(3, 3); // Upper-left window content point, outside the HUD canvas.
        window.MouseMove(outside);
        window.MouseUp(outside, MouseButton.Left);
        await SettleUiDesignerAsync(host);
        Assert.Equal(original, source.Text);
        Assert.Equal(original, File.ReadAllText(rig.Scene));
        Assert.False(host.Page.HasDirtySource);
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == "HUD/Label");
    }

    [AvaloniaFact]
    public async Task Ui_palette_drop_rejects_a_changed_parent_instead_of_retargeting_the_captured_gesture()
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, "\n[node name=\"OtherParent\" type=\"Control\" parent=\"HUD\"]\n" +
            "anchor_right = 1.0\nanchor_bottom = 1.0\n");
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var original = source.Text!;
        var window = UiWindow(host);
        await host.Act("hierarchy-add");
        var button = host.Get<Button>("palette-control");
        BeginUiPointerDrag(host, button);
        // Both parents cover the same canvas, so bounds validation alone cannot explain rejection.
        await host.Select("HUD/OtherParent");
        Assert.True(button.IsEffectivelyEnabled);
        var target = UiCanvasTarget(host, new(320, 180));
        window.MouseMove(target);
        window.MouseUp(target, MouseButton.Left);
        await SettleUiDesignerAsync(host);
        Assert.Equal(original, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(original, File.ReadAllText(rig.Scene));
        Assert.Contains("changed", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Ui_style_buttons_preserve_layout_and_other_nodes_and_invalid_hex_cannot_partially_apply()
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, "\n[node name=\"Backdrop\" type=\"ColorRect\" parent=\"HUD\"]\n" +
            "offset_left = 400.0\noffset_top = 240.0\noffset_right = 600.0\noffset_bottom = 320.0\n" +
            "color = Color(0, 0, 0, 1) ; retain fill comment\n");
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var original = source.Text!;
        var baseline = GodotSceneDocument.Parse(rig.Project, "level.tscn", original);
        await host.Select("HUD/Score");
        var fontSize = host.Get<NumericUpDown>("hud-font-size");
        var fontColor = host.Get<TextBox>("hud-font-color");
        fontSize.Value = 32;
        fontColor.Text = "#336699CC";
        await ClickUiButtonAsync(host, host.Get<Button>("apply-style"));
        Assert.True(host.Page.HasDirtySource);
        var styled = source.Text!;
        var document = GodotSceneDocument.Parse(rig.Project, "level.tscn", styled);
        var label = document.GetNode("HUD/Score");
        Assert.Equal(32d, label.Property("theme_override_font_sizes/font_size")!.Number);
        Assert.Equal(new[] { .2, .4, .6, .8 }, label.Property("theme_override_colors/font_color")!.Components);
        Assert.Equal(baseline.GetNode("HUD/Score").Control, label.Control);
        Assert.Equal(original, Regex.Replace(styled,
            @"(?m)^theme_override_(?:font_sizes/font_size|colors/font_color) = [^\r\n]*(?:\r?\n)", ""));
        Assert.Equal(original, File.ReadAllText(rig.Scene));

        // A valid size entered with a bad colour must not leak a partial size edit into the draft.
        fontSize.Value = 42;
        fontColor.Text = "#12GG00";
        var applyButton = host.Get<Button>("apply-style");
        await host.Page.ActAsync("apply-style");
        host.Refresh();
        Assert.Equal(styled, source.Text);
        Assert.Contains("#RRGGBB", host.Get<TextBlock>("status").Text);

        await host.Select("HUD/Backdrop");
        host.Get<TextBox>("hud-fill-color").Text = "#FF800040";
        await host.Page.ActAsync("apply-style");
        host.Refresh();
        document = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!);
        var rectangle = document.GetNode("HUD/Backdrop");
        Assert.Equal(new[] { 1d, 128d / 255, 0d, 64d / 255 }, rectangle.Property("color")!.Components);
        Assert.Equal(baseline.GetNode("HUD/Backdrop").Control, rectangle.Control);
        Assert.Equal(baseline.GetNode("Player").Position, document.GetNode("Player").Position);
        Assert.Contains("; preserve this authored comment", source.Text);
        Assert.Contains("; retain fill comment", source.Text);
        await host.Act("save-scene");
        var reloaded = await new LocalGodotProjectWorkspace().ReadAsync(rig.Project, "level.tscn", rig.TestCancellation);
        Assert.Equal(source.Text, reloaded.Text);
        Assert.False(host.Page.HasDirtySource);
    }

    private static async Task QualifyUiPaletteDropAsync(string paletteKey, string nodeType, double expectedHeight,
        bool checkWithInstalledEngine)
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1480);
        var phase = "opening UI designer";
        try
        {
            var source = await OpenUiDesignerAsync(host, rig);
            var original = source.Text!;
            var baseline = GodotSceneDocument.Parse(rig.Project, "level.tscn", original);
            await host.Act("hierarchy-add");
            phase = "palette press";
            var palette = host.Get<Button>("palette-" + paletteKey);
            var window = UiWindow(host);
            BeginUiPointerDrag(host, palette);
            Assert.Equal(original, source.Text); // Pressing the palette alone never creates source.
            phase = "pointer movement";
            var target = UiCanvasTarget(host, new(320, 180));
            window.MouseMove(target);
            Assert.Equal(original, source.Text);
            phase = "palette release and action completion";
            window.MouseUp(target, MouseButton.Left);
            await SettleUiDesignerAsync(host);
            phase = "draft assertions";
            Assert.True(host.Page.HasDirtySource);
            Assert.Equal(original, File.ReadAllText(rig.Scene));
            var drafted = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!);
            Assert.Equal(baseline.Nodes.Count + 1, drafted.Nodes.Count);
            var created = Assert.Single(drafted.Nodes, node => node.NodePath == "HUD/" + nodeType);
            Assert.Equal(nodeType, created.Type);
            Assert.Equal("HUD", created.Parent);
            var layout = Assert.IsType<GodotControlLayout>(created.Control);
            Assert.InRange(Math.Abs(layout.OffsetLeft - 320), 0, .01);
            Assert.InRange(Math.Abs(layout.OffsetTop - 180), 0, .01);
            Assert.InRange(Math.Abs(layout.OffsetRight - 520), 0, .01);
            Assert.InRange(Math.Abs(layout.OffsetBottom - (180 + expectedHeight)), 0, .01);
            Assert.Equal(0, layout.AnchorLeft); Assert.Equal(0, layout.AnchorTop);
            Assert.Equal(nodeType == "Label" ? "New text" : null, layout.Text);
            Assert.Equal(baseline.GetNode("HUD/Score").Control, drafted.GetNode("HUD/Score").Control);
            Assert.Contains("; preserve this authored comment", source.Text);
            phase = "explicit scene save";
            await host.Act("save-scene");
            Assert.False(host.Page.HasDirtySource);
            phase = "workspace round trip";
            var workspace = new LocalGodotProjectWorkspace();
            var reopened = await workspace.OpenAsync(rig.Project, rig.TestCancellation);
            Assert.Contains(reopened.Files, file => file.RelativePath == "level.tscn" && file.Kind == GodotFileKind.Scene);
            var reloaded = await workspace.ReadAsync(rig.Project, "level.tscn", rig.TestCancellation);
            Assert.Equal(source.Text, reloaded.Text);
            Assert.Equal(drafted.Nodes.Count, GodotSceneDocument.Parse(rig.Project, "level.tscn", reloaded.Text).Nodes.Count);
            if (checkWithInstalledEngine)
            {
                phase = "installed engine import";
                await CheckUiFixtureWithInstalledEngineAsync(rig);
                Assert.Equal(reloaded.Text, File.ReadAllText(rig.Scene));
            }
        }
        catch (Exception error) { throw host.CaptureFailure(error, phase); }
    }

    private static async Task<TextBox> OpenUiDesignerAsync(Mounted host, Rig rig)
    {
        await host.Open(rig);
        await host.Act("development");
        var source = host.Get<TextBox>("source"); // Keep the real editor reference while its authored view is hidden.
        await host.Act("ui");
        await host.Select("HUD");
        Assert.Equal("HUD", host.Viewport.SelectedPath);
        Assert.Equal(new Size(1280, 720), host.Viewport.HudCanvasSize);
        return source;
    }

    private static Window UiWindow(Mounted host) => Assert.IsType<Window>(TopLevel.GetTopLevel(host.Page));

    private static Point UiControlPoint(Mounted host, Control control)
    {
        control.BringIntoView(); host.Refresh();
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var point = control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), UiWindow(host));
        Assert.NotNull(point);
        Assert.InRange(point.Value.X, 0, UiWindow(host).ClientSize.Width);
        Assert.InRange(point.Value.Y, 0, UiWindow(host).ClientSize.Height);
        return point.Value;
    }

    private static Point UiCanvasTarget(Mounted host, Point canvasPoint)
    {
        host.Refresh();
        Assert.True(host.Viewport.TryGetHudScreenBounds("HUD", out var frame));
        var local = new Point(frame.Left + frame.Width * canvasPoint.X / 1280,
            frame.Top + frame.Height * canvasPoint.Y / 720);
        var windowPoint = host.Viewport.TranslatePoint(local, UiWindow(host));
        Assert.NotNull(windowPoint);
        Assert.InRange(windowPoint.Value.X, 0, UiWindow(host).ClientSize.Width);
        Assert.InRange(windowPoint.Value.Y, 0, UiWindow(host).ClientSize.Height);
        return windowPoint.Value;
    }

    private static void BeginUiPointerDrag(Mounted host, Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        var point = UiControlPoint(host, button);
        UiWindow(host).MouseMove(point);
        UiWindow(host).MouseDown(point, MouseButton.Left);
        host.Refresh();
        Assert.Contains("Drag", host.Get<TextBlock>("status").Text);
    }

    private static async Task ClickUiButtonAsync(Mounted host, Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        var point = UiControlPoint(host, button);
        var window = UiWindow(host);
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
        await SettleUiDesignerAsync(host);
    }

    private static Task SettleUiDesignerAsync(Mounted host) =>
        host.SettleAsync(host.TestCancellation);

    private static async Task CheckUiFixtureWithInstalledEngineAsync(Rig rig)
    {
        // Pointer/source tests always run. Actual engine import is additionally qualified in the root gate
        // when its explicit installed executable is supplied; no renderer/editor window is opened.
        var executable = Environment.GetEnvironmentVariable("NINETOONE_GODOT_EXECUTABLE");
        if (!File.Exists(executable)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(rig.TestCancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var start = GodotProcessRunner.Prepare(executable!, rig.Project, GodotLaunchMode.Check);
        foreach (var kind in new[] { "DATA", "CONFIG", "CACHE" })
            start.Environment["XDG_" + kind + "_HOME"] = Directory.CreateDirectory(Path.Combine(rig.Root, "engine-" + kind.ToLowerInvariant())).FullName;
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
        Assert.True(process.ExitCode == 0, log);
        Assert.Equal(0, GodotDiagnostics.Parse(log).ErrorCount);
    }
}
