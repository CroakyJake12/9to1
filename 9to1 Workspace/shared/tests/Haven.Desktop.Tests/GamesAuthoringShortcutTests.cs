using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    private static void PressShortcut(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers
        };
        target.RaiseEvent(args);
        Assert.True(args.Handled, key + " must be handled by the Games page instead of falling through.");
    }

    private static TextBox? ShownSceneCreatePanel(Mounted host) => host.Page.GetVisualDescendants()
        .OfType<TextBox>().SingleOrDefault(control => control.Name == "games-scene-create-path"
            && control.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task Scene_toolbar_advertised_shortcuts_work_and_never_discard_the_draft()
    {
        using var rig = new Rig();
        var alternate = Path.Combine(rig.Project, "alternate.tscn");
        File.Copy(rig.Scene, alternate);
        var alternateBytes = File.ReadAllBytes(alternate);
        await using var host = new Mounted(rig);
        await host.Open(rig);
        // A project that already has a scene does not show the create-level
        // panel until it is asked for.
        Assert.Null(ShownSceneCreatePanel(host));

        // Ctrl+N is the shortcut the toolbar advertises. It opens the real
        // create-level panel, and a second press closes it again.
        PressShortcut(host.Page, Key.N, KeyModifiers.Control);
        await host.SettleAsync(host.TestCancellation);
        Assert.NotNull(ShownSceneCreatePanel(host));
        PressShortcut(host.Page, Key.N, KeyModifiers.Control);
        await host.SettleAsync(host.TestCancellation);
        Assert.Null(ShownSceneCreatePanel(host));

        // Ctrl+O opens the scene chosen in the scene list, exactly like the
        // button that advertises it, and leaves that file's bytes untouched.
        ChooseSceneForStateCheck(host, "alternate.tscn");
        PressShortcut(host.Page, Key.O, KeyModifiers.Control);
        await host.SettleAsync(host.TestCancellation);
        Assert.Equal("alternate.tscn", host.Get<TextBlock>("scene-heading").Text);
        Assert.Equal(alternateBytes, File.ReadAllBytes(alternate));

        // The same shortcut typed over an unsaved scene draft only reveals the
        // panel; the draft itself is retained for an explicit save or discard.
        await OpenSourceFromFileListAsync(host, "level.tscn");
        var source = host.Get<TextBox>("source");
        source.Text = source.Text!.Replace("speed = 5.0", "speed = 6.0", StringComparison.Ordinal);
        Assert.True(host.Page.HasDirtySource);
        var draft = source.Text;
        PressShortcut(host.Page, Key.N, KeyModifiers.Control);
        await host.SettleAsync(host.TestCancellation);
        Assert.NotNull(ShownSceneCreatePanel(host));
        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(draft, source.Text);
    }
}
