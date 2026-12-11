using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Native_scene_return_infers_2d_and_keeps_it_after_script_navigation_and_restart()
    {
        using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.Project, "movement.gd"), "extends Node2D\n");
        File.WriteAllText(rig.Scene, "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://movement.gd\" id=\"1\"]\n[node name=\"World\" type=\"Node2D\"]\n[node name=\"Player\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(50, 30)\nscript = ExtResource(\"1\")\n");
        await using (var host = new Mounted(rig))
        {
            await host.Page.InitializeAsync(rig.TestCancellation);
            await host.Page.OpenProjectAsync(rig.Project, rig.TestCancellation);
            await host.Act("editor");
            Assert.Equal(GamesSceneViewKind.Top2D, host.Viewport.ViewKind);
            await host.Select("Player"); await host.Act("entity-source");
            Assert.Equal("movement.gd", host.Get<TextBlock>("file-heading").Text);
            await host.Act("editor");
            Assert.Equal(GamesSceneViewKind.Top2D, host.Viewport.ViewKind);
            Assert.Equal("Player", host.Viewport.SelectedPath);
        }
        await using var reopened = new Mounted(rig);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Equal(GamesSceneViewKind.Top2D, reopened.Viewport.ViewKind);
        Assert.Equal("Player", reopened.Viewport.SelectedPath);
    }

    [AvaloniaFact]
    public async Task Identical_scene_switch_resets_unapplied_inspector_fields_to_the_new_scene_identity()
    {
        using var rig = new Rig();
        var secondScene = Path.Combine(rig.Project, "identical.tscn");
        var original = File.ReadAllBytes(rig.Scene);
        File.WriteAllBytes(secondScene, original);
        await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        Assert.Equal("level.tscn", host.Get<TextBlock>("scene-heading").Text);

        host.Get<NumericUpDown>("position-x").Value = 999;
        host.Get<NumericUpDown>("rotation-z").Value = 45;
        host.Get<NumericUpDown>("scale-y").Value = 3;
        host.Get<TextBox>("component-value").Text = "123.0";
        Assert.False(host.Page.HasDirtySource);

        var scenes = host.Get<SelectingItemsControl>("scene-picker");
        Assert.True(scenes.IsEffectivelyVisible); Assert.True(scenes.IsEffectivelyEnabled);
        scenes.SelectedItem = Assert.Single(scenes.Items.Cast<object>(), x => x.ToString() == "identical.tscn");
        await ClickAuthoringControlAsync(host, "open-scene");

        Assert.Equal("identical.tscn", host.Get<TextBlock>("scene-heading").Text);
        Assert.Equal("Player", host.Viewport.SelectedPath);
        Assert.Equal(2m, host.Get<NumericUpDown>("position-x").Value);
        Assert.Equal(0m, host.Get<NumericUpDown>("rotation-z").Value);
        Assert.Equal(1m, host.Get<NumericUpDown>("scale-y").Value);
        Assert.Equal("5.0", host.Get<TextBox>("component-value").Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(original, File.ReadAllBytes(rig.Scene));
        Assert.Equal(original, File.ReadAllBytes(secondScene));
    }

    [AvaloniaFact]
    public async Task Run_saved_scene_refuses_changed_disk_source_before_native_attachment_and_preserves_both_versions()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("development");
        Assert.Equal("level.tscn", host.Get<TextBlock>("file-heading").Text);
        Assert.False(host.Page.HasDirtySource);
        var source = host.Get<TextBox>("source");
        var displayed = source.Text;
        await host.Act("3d");
        var external = File.ReadAllText(rig.Scene) + "; external edit after the scene was opened\n";
        File.WriteAllText(rig.Scene, external);
        var externalBytes = File.ReadAllBytes(rig.Scene);
        await host.Act("development");
        await host.Act("toggle-output");
        var previousOutput = host.Get<TextBox>("output").Text;

        await ClickAuthoringControlAsync(host, "run-engine");

        Assert.Contains("scene changed", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(displayed, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(externalBytes, File.ReadAllBytes(rig.Scene));
        Assert.Equal(previousOutput, host.Get<TextBox>("output").Text);
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>(), x => x.HasRunLease);
        Assert.False(host.Page.HasActiveWork);
    }

    [AvaloniaFact]
    public async Task Run_from_a_clean_script_recovers_the_scene_draft_and_refuses_to_execute_its_disk_version()
    {
        using var rig = new Rig(); await using var host = new Mounted(rig);
        await host.Open(rig); await host.Select("Player");
        await ClickAuthoringControlAsync(host, "entity-source");
        Assert.Equal("movement.gd", host.Get<TextBlock>("file-heading").Text);
        var source = host.Get<TextBox>("source");
        var fileHeading = host.Get<TextBlock>("file-heading");
        Assert.False(host.Page.HasDirtySource);

        var token = rig.TestCancellation;
        var baseline = await new LocalGodotProjectWorkspace().ReadAsync(rig.Project, "level.tscn", token);
        var recovered = baseline.Text + "; unsaved scene work recovered before play\n";
        var state = Assert.Single(Directory.GetFiles(Path.Combine(rig.Paths.DataDirectory, "Games"), "workspace-*.json"));
        // The scene lease was released when its clean script opened. Preserve a real
        // journal exactly as a previous process could have left it, without source writes.
        using (var journal = new GamesDraftStore(state, rig.Project, "level.tscn"))
            journal.Write(baseline, recovered);
        var sceneBytes = File.ReadAllBytes(rig.Scene);
        var scriptPath = Path.Combine(rig.Project, "movement.gd");
        var scriptBytes = File.ReadAllBytes(scriptPath);
        await host.Act("toggle-output");
        var previousOutput = host.Get<TextBox>("output").Text;

        // Run is deliberately hidden in a script document view; the action
        // itself must still recover the draft and refuse the disk version.
        await host.Act("run-engine");
        var runElapsed = Stopwatch.StartNew();
        while (host.Page.HasActiveWork && runElapsed.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(10, token);
            host.Refresh();
        }
        Assert.False(host.Page.HasActiveWork, "run-engine did not settle.");

        Assert.Contains("Save the current draft", host.Get<TextBlock>("status").Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("level.tscn", fileHeading.Text);
        Assert.Equal(recovered, source.Text);
        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(sceneBytes, File.ReadAllBytes(rig.Scene));
        Assert.Equal(scriptBytes, File.ReadAllBytes(scriptPath));
        Assert.Equal(previousOutput, host.Get<TextBox>("output").Text);
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<GodotEmbeddedGameHost>(), x => x.HasRunLease);
        Assert.False(host.Page.HasActiveWork);
    }

    [AvaloniaFact]
    public async Task Authoring_click_wait_keeps_the_captured_owner_cancellation_after_dispatch()
    {
        using var rig = new Rig();
        using var ownerCancellation = CancellationTokenSource.CreateLinkedTokenSource(rig.TestCancellation);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        Task Authorize(CancellationToken token)
        {
            if (!hold) return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task.WaitAsync(token);
        }
        await using var host = new Mounted(rig, authorize: Authorize, testCancellation: ownerCancellation.Token);
        try
        {
            await host.Open(rig);
            var original = File.ReadAllBytes(rig.Scene);
            Assert.Equal(ownerCancellation.Token, host.TestCancellation);
            hold = true;
            var click = ClickAuthoringControlAsync(host, "tool-move");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), rig.TestCancellation);
            Assert.False(click.IsCompleted);
            Assert.True(host.Page.HasActiveWork);

            ownerCancellation.Cancel(); // Cancels this fixture's captured token, not the shared test runner.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => click);

            Assert.False(host.Page.HasActiveWork);
            Assert.False(host.Page.HasDirtySource);
            Assert.Equal(original, File.ReadAllBytes(rig.Scene));
        }
        finally { hold = false; release.TrySetResult(); }
    }

    private static async Task ClickAuthoringControlAsync(Mounted host, string action)
    {
        var token = host.TestCancellation;
        host.Refresh();
        var button = host.Get<Button>(action);
        Assert.True(button.IsEffectivelyVisible, action + " must be visible in the current native view.");
        Assert.True(button.IsEffectivelyEnabled, action + " must be enabled for the owner.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var elapsed = Stopwatch.StartNew();
        try
        {
            // These admission failures must settle before the native host's eight-second
            // readiness wait. Raising the real Click event also exercises its action wiring.
            while (host.Page.HasActiveWork && elapsed.Elapsed < TimeSpan.FromSeconds(4))
            {
                await Task.Delay(10, token);
                host.Refresh();
            }
            host.Refresh();
            Assert.False(host.Page.HasActiveWork, action + " did not settle before native launch admission.");
        }
        finally
        {
            if (host.Page.HasActiveWork)
            {
                // On regression, cancel only this disposable page's owned attempt so
                // its normal retirement can still drain without waiting for the host.
                await host.Page.ActAsync("stop");
                elapsed.Restart();
                while (host.Page.HasActiveWork && elapsed.Elapsed < TimeSpan.FromSeconds(2))
                {
                    await Task.Delay(10, CancellationToken.None);
                    host.Refresh();
                }
            }
        }
    }
}
