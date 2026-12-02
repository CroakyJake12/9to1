using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Real authored Spaces layout over controlled in-memory history. This qualifies
/// native layout and command custody, not installed profile or inference availability.</summary>
public sealed class SpacesAtlasLayoutTests
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData("Glow", 400)]
    [InlineData("Glow", 720)]
    [InlineData("Glow", 1440)]
    [InlineData("Professional", 400)]
    [InlineData("Professional", 720)]
    [InlineData("Professional", 1440)]
    public async Task Atlas_spaces_layout_preserves_theme_routes_and_compact_history(string theme, int width)
    {
        await using var rig = await SidebarRig.CreateAsync(theme, width, _token);
        if (rig.Page.Controller.State.SidebarCollapsed)
            await rig.ClickAsync("space-sidebar-expand");

        var page = rig.Page;
        var rail = Find<CuiContainerControl>(page, "spaces-primary-rail");
        var primary = AuthoredCuiControls.Enumerate(rail).OfType<Button>()
            .Where(button => Id(button) == "first-party-space-open").ToArray();
        Assert.Equal(new[] { "Open Chat", "Open Agent", "Open Assistant", "Open Study", "Open Research", "Open Shopping" },
            primary.Select(AutomationProperties.GetName));
        var utility = Find<CuiContainerControl>(page, "spaces-utility-rail");
        Assert.Equal("Open Translate", AutomationProperties.GetName(Find<Button>(utility, "utility-space-open")));
        AssertReachable(rig.Window, primary[0]);
        AssertReachable(rig.Window, Find<Button>(utility, "utility-space-open"));
        AssertReachable(rig.Window, Find<Button>(utility, "space-overflow"));

        var context = Find<CuiContainerControl>(page, "space-context-sidebar");
        var create = Find<Button>(context, "space-new-chat");
        var createOrigin = create.TranslatePoint(default, context);
        Assert.NotNull(createOrigin);
        Assert.InRange(createOrigin.Value.Y, 0, 1);
        Assert.DoesNotContain(AuthoredCuiControls.Enumerate(page), item => Id(item) == "space-context-header");
        Assert.DoesNotContain(AuthoredCuiControls.Enumerate(page), item => Id(item) == "space-history-query");
        var rows = AuthoredCuiControls.Enumerate(context).OfType<Button>()
            .Where(button => Id(button) == "open-space-conversation").ToArray();
        Assert.Equal(rig.Rows.Length, rows.Length);
        Assert.All(rows, button => Assert.InRange(button.Bounds.Height, width < 760 ? 44 : 40, 48));
        Assert.Equal(rig.Rows[0].Title + "\n" + rig.Rows[0].UpdatedLabel, ToolTip.GetTip(rows[0]));
        Assert.DoesNotContain(AuthoredCuiControls.Enumerate(context), item => Id(item) == "space-conversation-updated");

        var scroll = Assert.IsType<ScrollViewer>(context.Child);
        var bar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
            item => item.Orientation == Orientation.Vertical);
        var thumb = Assert.Single(bar.GetVisualDescendants().OfType<Track>()).Thumb!;
        var face = Assert.Single(thumb.GetVisualDescendants().OfType<Border>(),
            item => item.Name == "CuiScrollThumbFace");
        Assert.Equal(4, face.Bounds.Width, 2);
        Assert.True(thumb.Bounds.Width >= 12, "The narrow visible thumb must retain the native hit area.");

        Assert.True(context.TryFindResource("CuiEffectiveThemeName", out var actualTheme));
        Assert.Equal(theme, actualTheme);
        Assert.Same(rig.Workspace, Assert.IsAssignableFrom<ContentControl>(Find<Control>(page, "space-app-content")).Content);
        Assert.Equal("Keep this unsent draft", rig.Draft.Text);
        Assert.Equal(rig.InitialIds, (await rig.Registry.GetAllAsync(cancellationToken: _token)).Select(item => item.Id).Order().ToArray());

        var beforeMenu = create.TranslatePoint(default, context);
        await rig.ClickAsync("space-switcher");
        Assert.Equal(beforeMenu, create.TranslatePoint(default, context));
        var switcher = Find<CuiContainerControl>(page, "space-switcher-list");
        var all = AuthoredCuiControls.Enumerate(switcher).OfType<Button>()
            .Where(button => Id(button) == "space-switcher-builtin-row").Select(AutomationProperties.GetName).ToArray();
        Assert.Equal(new[] { "Open Chat", "Open Agent", "Open Assistant", "Open Study", "Open Research", "Open Shopping", "Open Translate", "Open Roleplay" }, all);
        Assert.Equal(8, page.Controller.State.BuiltIns.Count);
        // Idempotent dismiss is tested separately from heading toggle.
        await page.DispatchAsync("spaces.close-space-switcher", null);
        await page.DispatchAsync("spaces.close-space-switcher", null);
        Assert.False(page.Controller.State.SpaceSwitcherOpen);
        await rig.ClickAsync("space-switcher");
        await rig.ClickAsync("space-switcher");
        Assert.Equal(rig.InitialWrites, rig.Settings.Writes);
    }

    [AvaloniaFact]
    public async Task Atlas_sidebar_utility_actions_keep_search_collapse_and_exact_conversation_identity()
    {
        await using var rig = await SidebarRig.CreateAsync("Glow", 1200, _token);
        await rig.ClickAsync("space-overflow");
        Assert.True(rig.Page.Controller.State.SpaceOverflowOpen);
        var query = Find<TextBox>(rig.Page, "space-history-query");
        query.Text = "Saved chat 03";
        await rig.Page.CaptureTaskSidebarActionsAsync().WaitAsync(TimeSpan.FromSeconds(10), _token);
        query.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Enter,
            Source = query
        });
        await rig.Page.CaptureTaskSidebarActionsAsync().WaitAsync(TimeSpan.FromSeconds(10), _token);
        await rig.SettleAsync();
        Assert.Equal("Saved chat 03", rig.LastQuery);
        var result = Assert.Single(AuthoredCuiControls.Enumerate(rig.Page).OfType<Button>(),
            item => Id(item) == "open-space-conversation");
        Assert.Equal("Open conversation Saved chat 03", AutomationProperties.GetName(result));
        Assert.Equal(rig.Rows[3].Title + "\n" + rig.Rows[3].UpdatedLabel, ToolTip.GetTip(result));
        await rig.ClickAsync("space-history-active-clear");
        Assert.Equal(rig.Rows.Length, AuthoredCuiControls.Enumerate(rig.Page).OfType<Button>()
            .Count(item => Id(item) == "open-space-conversation"));
        await rig.ClickAsync("space-sidebar-collapse");
        Assert.True(rig.Page.Controller.State.SidebarCollapsed);
        Assert.False(rig.Page.Controller.State.SpaceOverflowOpen);
        await rig.ClickAsync("space-sidebar-expand");
        Assert.False(rig.Page.Controller.State.SidebarCollapsed);
        Assert.Equal("Keep this unsent draft", rig.Draft.Text);
        Assert.Equal(rig.InitialWrites, rig.Settings.Writes);
    }

    private static string? Id(Control control) => AutomationProperties.GetAutomationId(control) is { Length: > 0 } id ? id : control.Name;
    private static T Find<T>(Control root, string id) where T : Control =>
        Assert.Single(AuthoredCuiControls.Enumerate(root).OfType<T>(), control => Id(control) == id);

    private static void AssertReachable(Control root, Control control)
    {
        Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled);
        var point = control.TranslatePoint(default, root); Assert.NotNull(point);
        Assert.True(point.Value.X >= -1 && point.Value.Y >= -1 &&
            point.Value.X + control.Bounds.Width <= root.Bounds.Width + 1 &&
            point.Value.Y + control.Bounds.Height <= root.Bounds.Height + 1,
            $"{Id(control)} must remain inside the current owner viewport.");
    }

    private sealed class SidebarTheme(string name) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new(name, 1, "spaces-layout", true,
            CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class SettingsStore : IVersionedSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];
        internal int Writes;
        public Task<T?> GetAsync<T>(string key, CancellationToken token) where T : class =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value as T : null);
        public Task SetAsync<T>(string key, T value, CancellationToken token) where T : class
        { Writes++; _values[key] = value; return Task.CompletedTask; }
        public Task RemoveAsync(string key, CancellationToken token)
        { Writes++; _values.Remove(key); return Task.CompletedTask; }
        public Task<SettingsExportManifest> ExportAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Navigation : ISpacesActionHost
    {
        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SidebarRig : IAsyncDisposable
    {
        internal readonly SettingsStore Settings = new();
        internal readonly SpaceRegistry Registry;
        internal readonly SpacesHomeConversationRow[] Rows = Enumerable.Range(0, 40)
            .Select(index => new SpacesHomeConversationRow(Guid.NewGuid(), $"Saved chat {index:00}", "Updated yesterday", index == 0)).ToArray();
        internal readonly TextBox Draft = new() { Text = "Keep this unsent draft" };
        internal readonly Border Workspace;
        internal readonly SpacesHomePage Page;
        internal readonly Window Window;
        private readonly CuiThemePreferenceContext _theme;
        private readonly CancellationToken _token;
        internal string? LastQuery;
        internal Guid[] InitialIds = [];
        internal int InitialWrites;

        private SidebarRig(string theme, int width, CancellationToken token)
        {
            _token = token; Registry = new(Settings);
            _theme = new(new SidebarTheme(theme));
            Workspace = new() { Child = Draft };
            Page = new(Registry, new Navigation(), SpacesHomePage.ImmediateReadinessInstance,
                conversationsProvider: (_, _) => Task.FromResult<IReadOnlyList<SpacesHomeConversationRow>>(Rows),
                conversationSearchProvider: (_, query, _) =>
                {
                    LastQuery = query;
                    return Task.FromResult<IReadOnlyList<SpacesHomeConversationRow>>(Rows.Where(row => row.Title.Contains(query, StringComparison.Ordinal)).ToArray());
                },
                workspaceCommandHost: (_, _, _, _) => Task.CompletedTask,
                interfaceTheme: _theme);
            Window = new() { Width = width, Height = 900, Content = Page };
        }

        internal static async Task<SidebarRig> CreateAsync(string theme, int width, CancellationToken token)
        {
            var rig = new SidebarRig(theme, width, token);
            try
            {
                rig.Window.Show();
                await rig.Page.ActivateAsync(token);
                Assert.True(rig.Page.TryMountSpaceWorkspace(rig.Workspace));
                await rig.Page.RefreshConversationsAsync(token);
                await rig.SettleAsync();
                rig.InitialIds = (await rig.Registry.GetAllAsync(cancellationToken: token)).Select(item => item.Id).Order().ToArray();
                rig.InitialWrites = rig.Settings.Writes;
                return rig;
            }
            catch { await rig.DisposeAsync(); throw; }
        }

        internal async Task ClickAsync(string id)
        {
            var button = Find<Button>(Page, id);
            button.BringIntoView(); await SettleAsync();
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Page.CaptureTaskSidebarActionsAsync().WaitAsync(TimeSpan.FromSeconds(10), _token);
            await SettleAsync();
        }

        internal async Task SettleAsync()
        {
            for (var pass = 0; pass < 3; pass++)
            {
                Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
                await Task.Delay(1, _token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Page.RequestRetirement();
            await Page.CloseAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(15), _token);
            Window.Content = null; Window.Close(); _theme.Dispose();
        }
    }
}
