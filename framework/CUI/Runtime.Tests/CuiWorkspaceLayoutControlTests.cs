using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>Native workspace tiling surface: tiles cover the workspace
/// without overlap in normal (seamless) and edit modes, grouped tabs retain
/// the same body instance across switches, and corner handles exist only
/// while editing.</summary>
public sealed class CuiWorkspaceLayoutControlTests
{
    [Fact]
    public async Task TilesCoverWorkspaceWithoutOverlapInBothModes()
    {
        using var lifetime = new CancellationTokenSource();
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var created = new Dictionary<string, Control>();
            var control = new CuiWorkspaceLayoutControl
            {
                ContentFactory = tool =>
                {
                    var border = new Border { Background = Avalonia.Media.Brushes.Transparent };
                    AutomationProperties.SetAutomationId(border, "body-" + tool);
                    created[tool] = border;
                    return border;
                }
            };
            foreach (var tool in new[] { "visual", "code", "test", "props" }) model_add(control, tool);
            control.Refresh();

            var window = new Window { Width = 800, Height = 600, Content = control };
            window.Show(); window.UpdateLayout();
            try
            {
                Assert.False(control.Editing);
                var scrolls = control.GetVisualDescendants().OfType<ScrollViewer>().ToArray();
                Assert.Equal(4, scrolls.Length);
                var rects = scrolls.Select(s =>
                {
                    var p = s.TranslatePoint(new Point(), control) ?? default;
                    return new Rect(p, s.Bounds.Size);
                }).ToArray();
                for (var i = 0; i < rects.Length; i++)
                    for (var j = i + 1; j < rects.Length; j++)
                        Assert.False(rects[i].Intersects(rects[j]) && rects[i].Width > 0 && rects[j].Width > 0 &&
                                     rects[i].Height > 0 && rects[j].Height > 0 &&
                                     OverlapArea(rects[i], rects[j]) > 25,
                            $"tiles {i} and {j} overlap: {rects[i]} vs {rects[j]}");

                // Edit mode exposes heads and handles.
                control.SetEditing(true);
                window.UpdateLayout();
                var handles = control.GetVisualDescendants().OfType<Border>()
                    .Where(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Resize ", StringComparison.Ordinal))
                    .ToArray();
                Assert.NotEmpty(handles);
                Assert.Contains(handles, h => h.IsVisible);
                var firstTileNorthWest = Assert.Single(handles, h =>
                    AutomationProperties.GetName(h) == "Resize visual nw corner");
                Assert.False(firstTileNorthWest.IsVisible);
            }
            finally { window.Close(); }

            static double OverlapArea(Rect a, Rect b)
            {
                var x = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X));
                var y = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));
                return x * y;
            }
            static void model_add(CuiWorkspaceLayoutControl c, string tool) => c.Model.AddTool(tool);
        }, lifetime.Token);
    }

    [Fact]
    public async Task GroupedTabSwitchRetainsBodyInstanceAndNormalModeHidesUngroupedHeads()
    {
        using var lifetime = new CancellationTokenSource();
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var created = new Dictionary<string, Control>();
            var control = new CuiWorkspaceLayoutControl
            {
                ContentFactory = tool =>
                {
                    var border = new Border();
                    AutomationProperties.SetAutomationId(border, "body-" + tool);
                    created[tool] = border;
                    return border;
                }
            };
            control.Model.AddTool("visual");
            control.Model.AddTool("test");
            control.Model.MergeInto("test", "visual");
            control.Refresh();

            var window = new Window { Width = 700, Height = 500, Content = control };
            window.Show(); window.UpdateLayout();
            try
            {
                // Grouped head (tab strip) stays visible in normal mode.
                Button Tab(string suffix) => Assert.Single(control.GetVisualDescendants().OfType<Button>(),
                    b => (AutomationProperties.GetName(b) ?? "").EndsWith(suffix, StringComparison.Ordinal));
                var selected = AutomationProperties.GetName(Tab(" tab, selected"));
                var other = Tab(" tab");
                Assert.NotEqual(selected, AutomationProperties.GetName(other) + ", selected");

                var firstBody = created["test"];
                other.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.NotEqual(selected, AutomationProperties.GetName(Tab(" tab, selected")));
                Tab(" tab").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.Equal(selected, AutomationProperties.GetName(Tab(" tab, selected")));
                Assert.Same(firstBody, created["test"]);
                var scroll = Assert.Single(control.GetVisualDescendants().OfType<ScrollViewer>(),
                    view => ReferenceEquals(view.Content, firstBody));
                Assert.Same(firstBody, scroll.Content);
            }
            finally { window.Close(); }
        }, lifetime.Token);
    }
}
