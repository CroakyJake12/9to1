using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Application;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>
/// Source-level and rendered proof for the authored Spaces rail's outlined, packaged-SVG
/// icon family. These tests run against the ACTUAL <c>SpacesHome.cui</c> document, the real
/// <see cref="SpacesHomeCuiBindings"/> projection and a control registry registered through
/// <see cref="SpacesRailPackagedIcons.Register"/> so the packaged assets are wired into the same
/// registry path the desktop host uses. Nothing here replaces acceptance: the tests are authored
/// and the .NET/native runner is dispatched by root.
/// </summary>
public sealed class SpacesRailSvgIconsTests
{
    private static readonly string[] RailAssets =
    [
        "spaces-rail-plus", "spaces-rail-manage-spaces", "spaces-rail-settings", "spaces-rail-chevron-right",
        "spaces-rail-home", "spaces-rail-chat", "spaces-rail-book", "spaces-rail-tasks",
        "spaces-rail-agents", "spaces-rail-cart", "spaces-rail-search", "spaces-rail-translate",
        "spaces-rail-experiences", "spaces-rail-unknown",
        "spaces-rail-core-chat",
        "spaces-rail-core-study",
        "spaces-rail-core-agent",
        "spaces-rail-core-assistant",
        "spaces-rail-core-shopping",
        "spaces-rail-core-research",
        "spaces-rail-core-translate",
        "spaces-rail-core-roleplay",
        "spaces-rail-core-browse",
        "spaces-rail-core-settings",
    ];

    [AvaloniaFact]
    public void Every_rail_asset_is_a_strict_filled_svg_resolving_to_an_image()
    {
        foreach (var asset in RailAssets)
        {
            var uri = SpacesRailPackagedIcons.AssetUriPrefix + asset + ".svg";
            using var mounted = NewTarget();
            var image = ResolvePackaged(uri, mounted.Target);
            Assert.NotNull(image);
            var group = GroupOf(image!);
            Assert.True(group.Children.Count > 0, $"{asset} paints no geometry.");
        }
    }

    [AvaloniaFact]
    public void Rail_icon_keys_resolve_to_distinct_packaged_svg()
    {
        using var mounted = NewTarget();
        var target = mounted.Target;
        string[] keys = ["plus", "manage-spaces", "settings", "chevron-right", "home", "chat", "book", "tasks",
            "agents", "cart", "search", "translate", "experiences", "unknown",
            "space-chat", "space-study", "space-agent", "space-assistant", "space-shopping", "space-research", "space-translate", "space-roleplay", "space-browse", "space-settings"];
        foreach (var key in keys)
        {
            var image = SpacesRailPackagedIcons.Resolve("icon:" + key, target);
            Assert.NotNull(image);
            Assert.IsType<DrawingImage>(image);
            Assert.Equal(new Rect(0, 0, 24, 24), ((DrawingImage)image!).Viewbox);
        }

        // Distinct authorship: plus is two rounded bars, home is three painted pieces, and the
        // legacy manager keeps its four custom-compatible rounded tiles.
        Assert.Equal(2, GroupOf(SpacesRailPackagedIcons.Resolve("icon:plus", target)!).Children.Count);
        Assert.Equal(4, GroupOf(SpacesRailPackagedIcons.Resolve("icon:manage-spaces", target)!).Children.Count);
        Assert.Equal(3, GroupOf(SpacesRailPackagedIcons.Resolve("icon:home", target)!).Children.Count);
        var chat = GroupOf(SpacesRailPackagedIcons.Resolve("icon:chat", target)!).GetBounds();
        var book = GroupOf(SpacesRailPackagedIcons.Resolve("icon:book", target)!).GetBounds();
        Assert.NotEqual(chat, book);
    }

    [Fact]
    public Task Agent_asset_paints_an_outline_monitor_click_rays_and_hollow_pointer() => WithRealIconRenderer(() =>
    {
        using var mounted = NewTarget();
        var group = GroupOf(SpacesRailPackagedIcons.Resolve("icon:space-agent", mounted.Target)!);
        Assert.True(Paints(group, new Point(2, 8))); // Monitor frame.
        Assert.False(Paints(group, new Point(5, 8))); // Transparent display interior.
        Assert.True(Paints(group, new Point(11, 18))); // Monitor stand.
        Assert.True(Paints(group, new Point(13.3, 6))); // Click ray.
        Assert.True(Paints(group, new Point(21.5, 17.9))); // Pointer tip edge.
        Assert.False(Paints(group, new Point(16, 15.7))); // Hollow pointer interior.
        Assert.All(group.Children.OfType<GeometryDrawing>(), drawing => Assert.Null(drawing.Pen));
        // A custom Space that chose the original tasks key keeps its original clipboard glyph.
        var custom = GroupOf(SpacesRailPackagedIcons.Resolve("icon:tasks", mounted.Target)!);
        Assert.False(Paints(custom, new Point(2, 8)));
        Assert.True(Paints(custom, new Point(7, 8)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Agent_rail_heading_and_switcher_render_the_same_icon_and_keep_the_tasks_route() => WithRealIconRenderer(async () =>
    {
        var state = StateWithSelection(new SpacesHomeSelection(
            SpaceRegistry.TasksSpaceId, "Agent", "Supervise tasks", true, false, false, null,
            "Default", "Ask", "Conversation", [], [], false, false, false) { IconKey = "space-agent" });
        state = state with
        {
            BuiltIns = [.. state.BuiltIns,
                new SpacesHomeItem(SpaceRegistry.TasksSpaceId, "Agent", "Supervise tasks", "spaces.tasks", true, null, 2, 1, false) { IconKey = "space-agent" }]
        };
        var actions = new List<(string Command, object? Parameter)>();
        var bindings = new SpacesHomeCuiBindings(() => state,
            (command, parameter, _) => { actions.Add((command, parameter)); return ValueTask.CompletedTask; });
        using var loader = new CuiControlLoader(BuildRegistry());
        loader.SetBindingContext(bindings);
        loader.SetActionDispatcher(bindings);
        Window? window = null;
        try
        {
            var (tree, diagnostics) = loader.LoadMarkup(ReadAuthoredSource());
            Assert.Empty(diagnostics);
            var root = Assert.IsAssignableFrom<Control>(tree);
            loader.WireBindings(root);
            window = new Window { Content = root, Width = 1280, Height = 900 };
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var rail = Assert.Single(root.GetVisualDescendants().OfType<Button>(), button =>
                button.Name == "first-party-space-open" && AutomationProperties.GetName(button) == "Open Agent");
            var railIcon = Assert.Single(rail.GetVisualDescendants().OfType<Image>());
            state = state with { SelectorPresentation = SpacesSelectorPresentation.Dropdown, SpaceSwitcherOpen = true };
            bindings.Refresh();
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var choice = Assert.Single(root.GetVisualDescendants().OfType<Button>(), button =>
                button.Name == "space-switcher-builtin-row" && AutomationProperties.GetName(button) == "Open Agent");
            var heading = Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "space-switcher");
            var headingIcon = Assert.Single(heading.GetVisualDescendants().OfType<Image>(), icon => icon.Name == "space-heading-icon");
            foreach (var icon in new[] { railIcon, headingIcon, Assert.Single(choice.GetVisualDescendants().OfType<Image>()) })
            {
                var drawing = GroupOf(icon.Source!);
                Assert.True(Paints(drawing, new Point(2, 8)));
                Assert.False(Paints(drawing, new Point(5, 8)));
                Assert.True(Paints(drawing, new Point(13.3, 6)));
                Assert.True(Paints(drawing, new Point(21.5, 17.9)));
                Assert.False(Paints(drawing, new Point(16, 15.7)));
            }
            Assert.True(ImageViewportInsideButton(headingIcon, heading));
            Assert.Equal(25, headingIcon.Bounds.Width);
            Assert.Equal(66, heading.Bounds.Height);
            Assert.Equal("Agent", Assert.Single(heading.GetVisualDescendants().OfType<TextBlock>()).Text);
            choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync();
            Assert.Equal(("spaces.select", (object?)SpaceRegistry.TasksSpaceId), Assert.Single(actions));
            Assert.NotEqual(SpaceRegistry.AgentSpaceId, Assert.Single(actions).Parameter);
            actions.Clear();
            heading.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync();
            Assert.Equal(("spaces.toggle-space-switcher", (object?)null), Assert.Single(actions));
        }
        finally { window?.Close(); }
    });

    [AvaloniaFact]
    public void Custom_extension_and_non_rail_keys_fall_through_to_the_shared_catalog()
    {
        using var mounted = NewTarget();
        var target = mounted.Target;
        // Genuine custom/extension keys and non-rail glyphs are NOT swallowed by the rail mapper.
        Assert.Null(SpacesRailPackagedIcons.Resolve("icon:folder", target));
        Assert.Null(SpacesRailPackagedIcons.Resolve("icon:more", target));
        Assert.Null(SpacesRailPackagedIcons.Resolve("icon:chevron-left", target));
        Assert.Null(SpacesRailPackagedIcons.Resolve("icon:sparkles", target));
        // The bound malformed-custom fallback still resolves to the filled rounded SVG.
        Assert.NotNull(SpacesRailPackagedIcons.Resolve("icon:unknown", target));
    }

    [AvaloniaFact]
    public void Rail_icon_semantic_foreground_rethemes_with_the_live_theme()
    {
        var bright = ResolveForeground(CuiAppearance.Bright);
        var dark = ResolveForeground(CuiAppearance.Dark);
        Assert.NotEqual(bright, dark);
        Assert.True(bright.A != 0 && dark.A != 0);
    }

    [AvaloniaFact]
    public void Unsupported_svg_semantics_fail_loudly_rather_than_render_partially()
    {
        // The outline asset uses stroke/fill="none", which the strict decoder must reject loudly.
        var outlineUri = "avares://" + typeof(SpacesRailPackagedIcons).Assembly.GetName().Name + "/Assets/home.svg";
        using var mounted = NewTarget();
        var target = mounted.Target;
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = HavenPackagedSvgResolver.Resolve(outlineUri, target);
        });
        Assert.Contains("fill", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async System.Threading.Tasks.Task Authored_spaces_home_renders_the_rail_with_registered_svg_and_preserved_actions()
    {
        var state = StateWithSelection(NewSelection());
        var actions = new List<(string Command, object? Parameter)>();
        var bindings = new SpacesHomeCuiBindings(
            () => state,
            (command, parameter, _) => { actions.Add((command, parameter)); return ValueTask.CompletedTask; });

        using var loader = new CuiControlLoader(BuildRegistry());
        loader.SetBindingContext(bindings);
        loader.SetActionDispatcher(bindings);
        Window? window = null;
        try
        {
            var (tree, diagnostics) = loader.LoadMarkup(ReadAuthoredSource());
            Assert.Empty(diagnostics);
            var root = Assert.IsAssignableFrom<Control>(tree);
            loader.WireBindings(root);

            window = new Window { Content = root, Width = 1280, Height = 900 };
            window.Show();
            for (var pass = 0; pass < 3; pass++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

            var rail = Assert.Single(root.GetVisualDescendants().OfType<Control>(), c => c.Name == "spaces-sidebar");
            Assert.Equal(60, rail.Bounds.Width);

            var manageIcon = RailImage(rail, "manage-spaces-icon");
            Assert.NotNull(GroupOf(manageIcon.Source!));

            // Built-in Space icons resolve to distinct packaged SVG drawings placed inside their buttons.
            var firstParty = rail.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Name == "first-party-space-open").ToArray();
            Assert.Equal(2, firstParty.Length);
            var chatImage = Assert.Single(firstParty[0].GetVisualDescendants().OfType<Image>());
            var bookImage = Assert.Single(firstParty[1].GetVisualDescendants().OfType<Image>());
            Assert.NotEqual(GroupOf(chatImage.Source!).GetBounds(), GroupOf(bookImage.Source!).GetBounds());
            Assert.True(ImageViewportInsideButton(chatImage, firstParty[0]));

            // Genuine custom icon keeps its own catalog identity; malformed custom uses the SVG fallback.
            var custom = rail.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Name == "open-custom-space").ToArray();
            Assert.Equal(2, custom.Length);
            var folderImage = Assert.Single(custom[0].GetVisualDescendants().OfType<Image>());
            var brokenImage = Assert.Single(custom[1].GetVisualDescendants().OfType<Image>());
            // Non-rail custom icons genuinely come from the shared line-geometry catalog;
            // that catalog returns GeometryDrawing, while the packaged rail uses DrawingGroup.
            var customDrawing = Assert.IsType<DrawingImage>(folderImage.Source);
            Assert.Equal(new Rect(0, 0, 24, 24), customDrawing.Viewbox);
            var customGeometry = Assert.IsType<GeometryDrawing>(customDrawing.Drawing);
            Assert.NotNull(customGeometry.Geometry);
            Assert.NotNull(customGeometry.Pen);
            Assert.True(customGeometry.GetBounds().Width > 0 && customGeometry.GetBounds().Height > 0);
            Assert.NotNull(GroupOf(brokenImage.Source!));
            Assert.True(ImageViewportInsideButton(brokenImage, custom[1]));

            // Bound selected state and preserved navigation dispatch.
            Assert.True(CuiPropertyPresentation.For(firstParty[0]).Resolve("Selected").Value as bool? == true);
            Assert.False(CuiPropertyPresentation.For(firstParty[1]).Resolve("Selected").Value as bool? == true);
            // The bottom rail control is a viewing/managing action, never an immediate creation. It
            // opens the SAME canonical management presentation; explicit creation lives inside it.
            actions.Clear();
            var manageButton = Assert.Single(rail.GetVisualDescendants().OfType<Button>(), b => b.Name == "manage-spaces");
            Assert.Equal("Browse Spaces", AutomationProperties.GetName(manageButton));
            manageButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await loader.WhenActionsIdleAsync();
            Assert.Equal(("spaces.manage", (object?)null), Assert.Single(actions));

            // Accessible names are unchanged by the icon swap.
            Assert.Equal(new[] { "Open Chat", "Open Study", "Open Recipes", "Open Broken" },
                firstParty.Concat(custom).Select(AutomationProperties.GetName));
        }
        finally { window?.Close(); loader.Dispose(); }
    }

    [AvaloniaFact]
    public void Composite_registry_keeps_catalog_fallback_for_non_rail_glyphs()
    {
        // The overflow "more" and title-selector chevron glyphs are outside the rail family; they
        // must still resolve through the shared catalog in the SAME composite registry. Each is
        // authored in its exclusive presentation (the rail or the header selector), so each is
        // loaded in that presentation rather than inferred from the other one.
        AssertResolvesNonRailGlyph(
            StateWithSelection(NewSelection()) with { SelectorPresentation = SpacesSelectorPresentation.Sidebar },
            "space-overflow-icon");
        AssertResolvesNonRailGlyph(
            StateWithSelection(NewSelection()) with { SelectorPresentation = SpacesSelectorPresentation.Dropdown },
            "space-heading-chevron");
    }

    private static void AssertResolvesNonRailGlyph(SpacesHomeViewState state, string id)
    {
        var bindings = new SpacesHomeCuiBindings(() => state, (_, _, _) => ValueTask.CompletedTask);
        using var loader = new CuiControlLoader(BuildRegistry());
        loader.SetBindingContext(bindings);
        loader.SetActionDispatcher(bindings);
        Window? window = null;
        try
        {
            var (tree, diagnostics) = loader.LoadMarkup(ReadAuthoredSource());
            Assert.Empty(diagnostics);
            var root = Assert.IsAssignableFrom<Control>(tree);
            loader.WireBindings(root);
            window = new Window { Content = root, Width = 1280, Height = 900 };
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();

            var image = Assert.Single(root.GetVisualDescendants().OfType<Image>(), i => i.Name == id);
            Assert.NotNull(image.Source);
            Assert.IsType<DrawingImage>(image.Source);
        }
        finally { window?.Close(); loader.Dispose(); }
    }

    // ---- helpers ----

    private static CuiControlRegistry BuildRegistry()
    {
        var registry = new CuiControlRegistry();
        SpacesRailPackagedIcons.Register(registry);
        return registry;
    }

    private static SpacesHomeViewState StateWithSelection(SpacesHomeSelection selection) =>
        SpacesHomeViewState.Empty with
        {
            BuiltIns =
            [
                new SpacesHomeItem(SpaceRegistry.ChatSpaceId, "Chat", "General chat", "spaces.chat", true, null, 0, 1, false) { IconKey = "chat" },
                new SpacesHomeItem(SpaceRegistry.StudySpaceId, "Study", "Study space", "spaces.study", true, null, 1, 1, false) { IconKey = "book" },
            ],
            CustomSpaces =
            [
                new SpacesHomeItem(Guid.NewGuid(), "Recipes", "Dinner plans", "spaces.custom.1", false, null, 0, 1, true) { IconKey = "folder" },
                new SpacesHomeItem(Guid.NewGuid(), "Broken", "Malformed icon", "spaces.custom.2", false, null, 1, 2, true) { IconKey = "not/a/url" },
            ],
            Selection = selection,
        };

    private static SpacesHomeSelection NewSelection() => new(
        SpaceRegistry.ChatSpaceId, "Chat", "General chat", true, false, false, null,
        "Default", "Ask", "Conversation", [], [], false, false, false);

    private static string ReadAuthoredSource()
    {
        var assembly = typeof(SpacesHomeCuiBindings).Assembly;
        using var stream = assembly.GetManifestResourceStream(SpacesHomeCuiDocument.ResourceName)
            ?? throw new InvalidOperationException($"'{SpacesHomeCuiDocument.ResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static IImage? ResolvePackaged(string uri, Control target) =>
        HavenPackagedSvgResolver.TryResolve(uri, target, out var image) ? image : null;

    private static MountedTarget NewTarget() => new();

    private sealed class MountedTarget : IDisposable
    {
        private readonly Window _window;
        public Control Target { get; }

        public MountedTarget()
        {
            Target = new Border();
            _window = new Window { Content = Target };
            try
            {
                _window.Show();
                _window.UpdateLayout();
            }
            catch
            {
                _window.Close();
                throw;
            }
        }

        public void Dispose() => _window.Close();
    }

    private static DrawingGroup GroupOf(IImage image)
    {
        var drawing = Assert.IsType<DrawingImage>(image);
        Assert.Equal(new Rect(0, 0, 24, 24), drawing.Viewbox);
        var group = Assert.IsType<DrawingGroup>(drawing.Drawing);
        Assert.True(group.Children.Count > 0);
        return group;
    }

    // Filled outline holes need the real Skia geometry implementation. The normal
    // desktop headless stub approximates paths and ignores their nonzero fill rule.
    private static async Task WithRealIconRenderer(Func<Task> verify)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(IconRenderApplication));
        await session.Dispatch(async () => { await verify(); return true; }, CancellationToken.None);
    }

    public sealed class IconRenderApplication : Avalonia.Application
    {
        public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);
        public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(
            AppBuilder.Configure<IconRenderApplication>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
    }

    private static bool Paints(DrawingGroup group, Point point) =>
        group.Children.OfType<GeometryDrawing>().Any(drawing => drawing.Geometry?.FillContains(point) == true);

    private static Image RailImage(Control rail, string name) =>
        Assert.Single(rail.GetVisualDescendants().OfType<Image>(), i => i.Name == name);

    private static bool ImageViewportInsideButton(Image image, Button button)
    {
        var imageOrigin = image.TranslatePoint(default, button);
        if (imageOrigin is not { } origin) return false;
        if (image.Bounds.Width <= 0 || image.Bounds.Height <= 0) return false;
        return origin.X >= 0 && origin.Y >= 0
            && origin.X + image.Bounds.Width <= button.Bounds.Width + 0.5
            && origin.Y + image.Bounds.Height <= button.Bounds.Height + 0.5;
    }

    private static Color ResolveForeground(CuiAppearance appearance)
    {
        var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
        var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        try
        {
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional, appearanceOverride: appearance);
            using var mounted = NewTarget();
            var target = mounted.Target;
            var image = SpacesRailPackagedIcons.Resolve("icon:plus", target);
            var group = GroupOf(image!);
            var drawing = Assert.IsType<GeometryDrawing>(group.Children[0]);
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(drawing.Brush);
            return brush.Color;
        }
        finally
        {
            CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, appearanceOverride: previousAppearance);
        }
    }
}
