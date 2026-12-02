using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeUiTests
{
    [AvaloniaFact]
    public async Task Native_tab_context_menu_opens_on_right_click_and_targets_background_tab()
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths(), tabSessionPersistence: new MemoryTabSessionPersistence());
        var background = chrome.State.SelectedTabId;
        var selected = (await chrome.NewTabAsync(false)).SelectedTabId;
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            Assert.True(workspace.TrySetValue("Address", "Keep this unsubmitted address"));
            var button = TabButton(window, workspace, background.ToString("D"));
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right); Settle(window);
            var menu = ContextMenuForTab(button);
            Assert.True(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Open in split view"));
            await Invoke("Pin tab");
            Assert.True(chrome.State.Tabs.Single(tab => tab.Id == background).IsPinned);
            Assert.Equal(selected, chrome.State.SelectedTabId);
            Assert.True(workspace.TryGetValue("Address", out var draft)); Assert.Equal("Keep this unsubmitted address", draft);

            await Invoke("Rename tab…");
            var input = Assert.IsType<TextBox>(Authored(window, "BrowseTabNameInput"));
            Assert.True(input.IsFocused); input.Text = "Research notes"; Settle(window);
            SendSearchKey(window, Key.Enter);
            await Observe(Loader(window).WhenActionsIdleAsync(), window);
            await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            Assert.Equal("Research notes", chrome.State.Tabs.Single(tab => tab.Id == background).Title);
            Assert.Equal(selected, chrome.State.SelectedTabId);
            Assert.False(IsTrue(workspace, "TabNameOpen"));

            await Invoke("Duplicate tab");
            Assert.Equal(3, chrome.State.Tabs.Count);
            Assert.NotEqual(background, chrome.State.SelectedTabId);
            Assert.NotEqual(selected, chrome.State.SelectedTabId);
            Assert.Equal("Research notes", chrome.State.SelectedTab.Title);

            async Task Invoke(string label)
            {
                var current = TabButton(window, workspace, background.ToString("D"));
                var currentMenu = ContextMenuForTab(current);
                currentMenu.Open(ContextOwnerForTab(current)); Settle(window);
                var action = Assert.Single(currentMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, label));
                Assert.True(action.IsEffectivelyEnabled);
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                currentMenu.Close();
                await Observe(Loader(window).WhenActionsIdleAsync(), window);
                await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            }
        }
        finally { await Retire(window); }
    }

    [AvaloniaFact]
    public async Task Split_tabs_share_a_visible_strip_container_and_keep_independent_tab_controls()
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths(), tabSessionPersistence: new MemoryTabSessionPersistence());
        var first = chrome.State.SelectedTabId; var outside = (await chrome.NewTabAsync(false)).SelectedTabId;
        var second = (await chrome.NewTabAsync(false)).SelectedTabId;
        await chrome.OpenSplitViewForTabsAsync(first, second);
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            Assert.InRange(Authored(window, "BrowseTabStrip").Bounds.Height, 47.5, 48.5);
            var left = TabButton(window, workspace, first.ToString("D"));
            var right = TabButton(window, workspace, second.ToString("D"));
            var combined = left.GetVisualAncestors().OfType<CuiContainerControl>().First(item => item.Name == "BrowseTabPresentationGroup");
            Assert.Same(combined, right.GetVisualAncestors().OfType<CuiContainerControl>().First(item => item.Name == "BrowseTabPresentationGroup"));
            Assert.Equal(2, combined.GetVisualDescendants().OfType<Button>().Count(item => item.Name == "BrowseTabButton"));
            Assert.Equal(2, combined.GetVisualDescendants().OfType<Button>().Count(item => item.Name == "BrowseCloseTabRowButton"));
            await Observe(workspace.DispatchAsync("9to1.Browse.SelectTab", Rows(workspace).Single(row => row.Key == outside.ToString("D")).Target).AsTask(), window);
            await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            Assert.Empty(chrome.State.PaneTabIds);
            Assert.Single(chrome.State.SplitViews);
            left = TabButton(window, workspace, first.ToString("D"));
            right = TabButton(window, workspace, second.ToString("D"));
            Assert.Same(left.GetVisualAncestors().OfType<CuiContainerControl>().First(item => item.Name == "BrowseTabPresentationGroup"),
                right.GetVisualAncestors().OfType<CuiContainerControl>().First(item => item.Name == "BrowseTabPresentationGroup"));
        }
        finally { await Retire(window); }
    }

    [AvaloniaFact]
    public async Task Tab_selection_can_continue_while_previous_selection_save_is_pending_and_close_waits()
    {
        var persistence = new ContextSelectionHeldPersistence();
        var chrome = await BrowseChrome.CreateAsync(new Paths(), tabSessionPersistence: persistence);
        var first = chrome.State.SelectedTabId; var second = (await chrome.NewTabAsync(false)).SelectedTabId;
        var third = (await chrome.NewTabAsync(false)).SelectedTabId;
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        Task? initial = null, subsequent = null;
        var selectedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSelected(object? sender, BrowseChromeSnapshot snapshot)
        { if (snapshot.SelectedTabId == second) selectedSecond.TrySetResult(); }
        chrome.StateChanged += OnSelected;
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            persistence.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            initial = workspace.DispatchAsync("9to1.Browse.SelectTab", Rows(workspace).Single(row => row.Key == first.ToString("D")).Target).AsTask();
            await Observe(persistence.FirstSave.Task, window);
            await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            Assert.Equal(first, chrome.State.SelectedTabId); Assert.False(initial.IsCompleted);
            Assert.True(workspace.IsActionAvailable("9to1.Browse.SelectTab"));
            subsequent = workspace.DispatchAsync("9to1.Browse.SelectTab", Rows(workspace).Single(row => row.Key == second.ToString("D")).Target).AsTask();
            await Observe(selectedSecond.Task, window);
            await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            Assert.Equal(second, chrome.State.SelectedTabId);
            Assert.False(workspace.CanAdmitClose());
            Assert.False(workspace.IsActionAvailable("9to1.Browse.CloseTab"));
            Assert.NotEqual(third, chrome.State.SelectedTabId);
            persistence.Gate.SetResult();
            await Observe(Task.WhenAll(initial, subsequent), window); Settle(window);
            Assert.Equal(second, chrome.State.SelectedTabId);
            Assert.True(workspace.CanAdmitClose());
        }
        finally
        {
            chrome.StateChanged -= OnSelected;
            persistence.Gate?.TrySetResult();
            if (initial is not null) await Observe(initial, window);
            if (subsequent is not null) await Observe(subsequent, window);
            await Retire(window);
        }
    }

    [AvaloniaFact]
    public async Task Empty_strip_padding_above_window_buttons_moves_window_without_taking_button_clicks()
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths());
        var controls = new CaptionFixtureControls();
        var workspace = new BrowseNativeWorkspace(chrome, _ => true, null, null, null, controls);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            var strip = Authored(window, "BrowseTabStrip");
            var close = Find(window, "BrowseWindowCloseButton");
            var closeOrigin = close.TranslatePoint(default, window)!.Value;
            var stripOrigin = strip.TranslatePoint(default, window)!.Value;
            Assert.True(closeOrigin.Y > stripOrigin.Y);
            var blank = new Point(closeOrigin.X + close.Bounds.Width / 2, stripOrigin.Y + 1);
            window.MouseMove(blank); window.MouseDown(blank, MouseButton.Left); window.MouseUp(blank, MouseButton.Left); Settle(window);
            Assert.Equal(1, controls.Moves); Assert.Equal(0, controls.Closes);
            await SearchClick(window, close);
            Assert.Equal(1, controls.Moves); Assert.Equal(1, controls.Closes);
        }
        finally { await Retire(window); }
    }
    [AvaloniaFact]
    public async Task Native_toolbar_reload_recreates_the_actual_app_owner_without_a_web_navigation_fault()
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths(), internalContentFactory: new TabSurfaceInternalFixtureFactory());
        var tab = chrome.State.SelectedTabId; var original = chrome.ObserveOriginalAppContent(tab);
        Assert.NotNull(original);
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            await SearchClick(window, Find(window, "BrowseReloadButton"));
            Assert.Equal(tab, chrome.State.SelectedTabId);
            Assert.NotSame(original, chrome.ObserveOriginalAppContent(tab));
            Assert.True(original.OriginalClose?.IsCompletedSuccessfully);
            Assert.True(workspace.OriginalCommand?.IsCompletedSuccessfully);
            Assert.True(workspace.CanAdmitClose());
        }
        finally { await Retire(window); }
    }

    [AvaloniaFact]
    public async Task Native_tab_context_moves_its_tab_into_an_existing_group()
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths(), tabSessionPersistence: new MemoryTabSessionPersistence());
        var grouped = chrome.State.SelectedTabId;
        await chrome.CreateTabGroupForTabAsync(grouped, "Reference");
        var groupId = chrome.State.SelectedTab.GroupId;
        var target = (await chrome.NewTabAsync(false)).SelectedTabId;
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            var button = TabButton(window, workspace, target.ToString("D"));
            var menu = ContextMenuForTab(button); menu.Open(ContextOwnerForTab(button)); Settle(window);
            var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Move to group…"));
            Assert.True(action.IsEffectivelyEnabled);
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.Close();
            await Observe(Loader(window).WhenActionsIdleAsync(), window); Settle(window);
            var choice = Find(window, "BrowseJoinContextGroupButton");
            Assert.True(choice.IsFocused);
            await SearchClick(window, choice);
            Assert.Equal(target, chrome.State.SelectedTabId);
            Assert.Equal(groupId, chrome.State.SelectedTab.GroupId);
            Assert.False(IsTrue(workspace, "TabGroupMoveOpen"));
        }
        finally { await Retire(window); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dragging_background_tab_to_page_edge_previews_and_opens_a_linked_split(bool rightEdge)
    {
        var chrome = await BrowseChrome.CreateAsync(new Paths(), tabSessionPersistence: new MemoryTabSessionPersistence());
        var dragged = chrome.State.SelectedTabId;
        var receiving = (await chrome.NewTabAsync(false)).SelectedTabId;
        var workspace = new BrowseNativeWorkspace(chrome, _ => true);
        var window = BrowseNativeSurface.CreateWindow(workspace, new FixtureReadiness());
        RegisterProductionImageResolver(window);
        try
        {
            window.Show(); await Observe(window.InitializeAsync(), window); Settle(window);
            var title = TabButton(window, workspace, dragged.ToString("D"));
            var viewport = Authored(window, "BrowseEngineView");
            var start = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
            var end = viewport.TranslatePoint(new Point(rightEdge ? viewport.Bounds.Width - 12 : 12, viewport.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X + 12, start.Y + 12), RawInputModifiers.LeftMouseButton);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton); Settle(window);
            var preview = window.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "BrowsePaneSplitDropPreview");
            var actualViewport = window.GetVisualDescendants().OfType<Control>().Single(control => control.GetType().Name == "BrowseEngineViewport");
            object? DragField(string name) => actualViewport.GetType().GetField(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(actualViewport);
            var scope = DragField("_findKeyScope") as Control;
            var scopePoint = scope is not null ? window.TranslatePoint(end, scope) : null;
            var actualHit = scopePoint is { } scoped ? scope!.InputHitTest(scoped) as Visual : null;
            var ancestry = string.Join(" > ", actualHit?.GetSelfAndVisualAncestors().OfType<Control>()
                .Select(control => control.GetType().Name + "/" + control.Name + ":" + control.Bounds) ?? []);
            var sourceRow = DragField("_tabDragSource") as BrowseNativeWorkspace.TabRow;
            workspace.TryGetCurrentTabRow(workspace.State.SelectedTabId.ToString("D"), out var targetRow);
            var canDrop = sourceRow is not null && targetRow is not null && workspace.CanDropTabRows(sourceRow, targetRow,
                rightEdge ? BrowseNativeWorkspace.TabDropZone.SplitAfter : BrowseNativeWorkspace.TabDropZone.SplitBefore);
            var dragActive = DragField("_tabDragActive");
            var transient = workspace.GetType().GetProperty("HasOpenTransientMenu",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(workspace);
            Assert.True(preview.IsVisible,
                $"drag active={dragActive}; source={sourceRow?.Key}; expected source={dragged}; " +
                $"target={targetRow?.Key}; selected={workspace.State.SelectedTabId}; canDrop={canDrop}; " +
                $"scope={scope?.GetType().Name}/{scope?.Name}:{scope?.Bounds}; start={start}; end={end}; " +
                $"actualViewport={actualViewport.Bounds}; authoredViewport={viewport.Bounds}; local={window.TranslatePoint(end, actualViewport)}; " +
                $"openTransient={transient}; panes={workspace.State.PaneTabIds.Count}; " +
                $"sameHit={ReferenceEquals(actualHit, actualViewport)}; descendantHit={actualHit is not null && actualViewport.IsVisualAncestorOf(actualHit)}; " +
                $"ancestorHit={actualHit is not null && actualHit.IsVisualAncestorOf(actualViewport)}; hit={ancestry}.");
            Assert.InRange(preview.Bounds.Width, viewport.Bounds.Width / 2 - 1, viewport.Bounds.Width / 2 + 1);
            window.MouseUp(end, MouseButton.Left);
            await Observe(Loader(window).WhenActionsIdleAsync(), window);
            Assert.NotNull(workspace.OriginalCommand);
            await Observe(workspace.OriginalCommand!, window);
            await Observe(Task.WhenAll(workspace.OriginalNotifications), window); Settle(window);
            Assert.Equal(rightEdge ? new[] { receiving, dragged } : new[] { dragged, receiving }, chrome.State.PaneTabIds);
            Assert.False(preview.IsVisible);
            Assert.False(title.IsPressed);
            var first = TabButton(window, workspace, dragged.ToString("D")).GetVisualAncestors()
                .OfType<CuiContainerControl>().First(control => control.Name == "BrowseTabPresentationGroup");
            Assert.Same(first, TabButton(window, workspace, receiving.ToString("D")).GetVisualAncestors()
                .OfType<CuiContainerControl>().First(control => control.Name == "BrowseTabPresentationGroup"));
        }
        finally { await Retire(window); }
    }

    private static CuiContainerControl ContextOwnerForTab(Button title) =>
        title.GetVisualAncestors().OfType<CuiContainerControl>().First(item => item.Name == "BrowseTabRow");
    private static ContextMenu ContextMenuForTab(Button title) => Assert.IsType<ContextMenu>(ContextOwnerForTab(title).ContextMenu);

    private sealed class ContextSelectionHeldPersistence : IBrowseTabSessionPersistence
    {
        public TaskCompletionSource? Gate;
        public TaskCompletionSource FirstSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _heldSaves;
        public Task<BrowseTabSessionProjection?> LoadAsync(CancellationToken token) => Task.FromResult<BrowseTabSessionProjection?>(null);
        public Task SaveAsync(BrowseTabSessionProjection value, CancellationToken token)
        {
            if (Gate is null) return Task.CompletedTask;
            if (Interlocked.Increment(ref _heldSaves) == 1) FirstSave.TrySetResult();
            else SecondSave.TrySetResult();
            return Gate.Task;
        }
    }
}
