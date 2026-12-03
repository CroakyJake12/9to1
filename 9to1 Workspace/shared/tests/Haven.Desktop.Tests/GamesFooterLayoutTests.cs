using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaTheory]
    [InlineData(720)]
    [InlineData(849)]
    [InlineData(1180)]
    public async Task Narrow_footer_keeps_secondary_status_and_run_actions_from_overlapping(int width)
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, width);
        await host.Open(rig);

        // Open the startup scene so the attachment status participates in the
        // footer exactly as it does during ordinary authoring.
        await host.Act("contents");
        var files = host.Page.GetVisualDescendants().OfType<SelectingItemsControl>()
            .Single(control => control.Name == "games-files");
        files.SelectedItem = files.Items.Cast<object>()
            .Single(item => item.ToString()!.Contains("level.tscn", StringComparison.Ordinal));
        await host.Act("open-file");
        await host.Act("3d");
        host.Refresh();

        var bar = host.Get<Control>("auto-591");
        var status = host.Get<TextBlock>("status");
        var attachment = host.Get<TextBlock>("graph-attachment-status");
        var run = host.Get<Button>("run-engine");
        var stop = host.Get<Button>("stop");
        Assert.True(bar.IsEffectivelyVisible, "The footer is not visible at " + width + " DIP.");
        Assert.True(status.IsEffectivelyVisible, "The operation status is not visible at " + width + " DIP.");
        Assert.True(run.IsEffectivelyVisible && stop.IsEffectivelyVisible,
            "The Run and Stop actions are not visible at " + width + " DIP.");

        // Measure in the footer's own space so this is genuine overlap and
        // clipping, not a comparison of unrelated coordinate systems.
        Rect InBar(Control control) => new(
            control.TranslatePoint(default(Point), bar)
                ?? throw new InvalidOperationException("The footer controls left the native CUI layout."),
            control.Bounds.Size);
        var statusBounds = InBar(status);
        var attachmentBounds = InBar(attachment);
        var runBounds = InBar(run);
        var stopBounds = InBar(stop);
        Assert.True(statusBounds.Right <= runBounds.Left + .5,
            $"The operation status overlaps Run at {width} DIP: {statusBounds} / {runBounds}.");
        if (attachment.IsEffectivelyVisible)
            Assert.True(attachmentBounds.Right <= runBounds.Left + .5,
                $"The attachment status overlaps Run at {width} DIP: {attachmentBounds} / {runBounds}.");
        Assert.True(runBounds.Right <= stopBounds.Left + .5,
            $"Run overlaps Stop at {width} DIP: {runBounds} / {stopBounds}.");
        Assert.True(stopBounds.Right <= bar.Bounds.Width + .5,
            $"The Stop action is clipped at {width} DIP: {stopBounds} in a {bar.Bounds.Width:0} DIP footer.");
        Assert.True(runBounds.Width > 0 && stopBounds.Width > 0,
            "The footer actions collapsed instead of keeping their painted labels.");
    }
}
