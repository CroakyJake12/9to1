// Mounts the declarative adaptive toolbar and retains the existing block insertion
// popup, destination preview and keyboard routing shared with block gutter controls.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using System.Runtime.CompilerServices;
using Avalonia.VisualTree;

namespace CakeOS.Apps.Boards.App;

public static class ToolbarBuilder
{
    private static readonly ConditionalWeakTable<Control, InsertMenuContext> InsertMenus = new();
    internal static InsertMenuContext? InsertMenuFor(Control control) =>
        InsertMenus.TryGetValue(control, out var context) ? context : null;

    public static void Rebuild(StackPanel host, BoardsViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(host);
        Rebuild((Panel)host, vm);
    }

    public static void Rebuild(WrapPanel host, BoardsViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(host);
        Rebuild((Panel)host, vm);
    }

    public static void Rebuild(Panel host, BoardsViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(vm);
        // The adaptive context already observes selection/formatting changes.
        // Replacing it during an unrelated block render closes active menus and
        // discards typed font drafts. Insert menus capture a page/document target,
        // so only retain the root while that complete target still matches.
        if (host.Children.Count == 1 && AdaptiveToolbar.TryReuse(host.Children[0], vm)) return;
        foreach (var child in host.Children.ToArray()) AdaptiveToolbar.Dispose(child);
        host.Children.Clear();
        host.Children.Add(AdaptiveToolbar.Build(vm));
    }

    public static Control CreateInsertButton(
        BoardsViewModel vm, string? tooltip = null, string? insertAfterBlockId = null, string? previewBlockId = null)
    {
        var button = BoardsIcons.IconButton(BoardsIcons.Add, "Insert", tooltip ?? "Insert a block (grouped menu with search)");
        SetQuietToolbarControl(button, selected: false, "Boards toolbar insert action");
        AttachInsertMenu(button, vm, insertAfterBlockId, previewBlockId);
        return button;
    }

    internal static void AttachInsertMenu(Button button, BoardsViewModel vm,
        string? insertAfterBlockId = null, string? previewBlockId = null, bool keepUntilReplaced = false)
    {
        // Overlay hosting with the framework light dismiss replaced by Boards-owned outside-press closing.
        // Measured on this platform: with light dismiss on, presses aimed at a drawn menu row never reached
        // the row and the insertion route could not be completed at all (see BoardsPopupHosting).
        var preferenceContext = BoardsTheme.SurfaceThemeContext;
        var popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Bottom };
        BoardsPopupHosting.ConfigureOverlayPopup(popup);
        // A manually owned Popup needs the trigger's logical theme ancestry.
        button.AttachedToVisualTree += (_, _) => ((ISetLogicalParent)popup).SetParent(button);
        ((ISetLogicalParent)popup).SetParent(button);
        CuiPopupPresentation.RequestTransparency(popup);
        if (Environment.GetEnvironmentVariable("BOARDS_DIAG") == "1")
        {
            // Same opt-in instrument as BlockRenderer's: an overlay-hosted popup cannot be found by walking
            // the window's visual tree (measured: "open popups seen from window then root: 0" while the menu
            // was demonstrably on screen), and pixel aiming at a menu row from a screenshot has repeatedly
            // produced clicks that landed on the wrong element. So the popup reports its own geometry: the
            // trigger's bounds and position in window coordinates, then the panel's position and size after
            // layout, in the application's logical units. Diagnostic only, console only, behind BOARDS_DIAG.
            popup.Opened += (_, _) =>
            {
                void Report()
                {
                    var reference = (Avalonia.Visual?)button.GetSelfAndVisualAncestors().OfType<Avalonia.Controls.Window>().FirstOrDefault() ?? button;
                    Avalonia.Visual rootRef = reference;
                    while (rootRef.GetVisualParent() is { } parent) rootRef = parent;
                    var panelRoot = popup.Child?.GetSelfAndVisualAncestors().LastOrDefault();
                    Console.WriteLine($"[BOARDS-DIAG] insert popup: trigger {button.Bounds.Width:0.##}x{button.Bounds.Height:0.##} @" +
                        (button.TranslatePoint(default, reference) is { } tp ? $"({tp.X:0.##},{tp.Y:0.##})" : "no-transform") +
                        $" | panel {(popup.Child is null ? "(null)" : $"{popup.Child.Bounds.Width:0.##}x{popup.Child.Bounds.Height:0.##}")} @" +
                        (popup.Child is not null && panelRoot is not null && popup.Child.TranslatePoint(default, rootRef) is { } cp
                            ? $"({cp.X:0.##},{cp.Y:0.##}) relative to {panelRoot.GetType().Name}" : "no-transform") +
                        $" placement={popup.Placement} lightDismiss={popup.IsLightDismissEnabled}");
                }
                Report();
                Avalonia.Threading.Dispatcher.UIThread.Post(Report, Avalonia.Threading.DispatcherPriority.Loaded);
            };
        }
        var (context, surface, panel, list) = InsertMenuContext.CreateSurface(vm, popup,
            insertAfterBlockId, previewBlockId ?? insertAfterBlockId, preferenceContext);
        var search = context.Search;
        button.Tag = context;
        InsertMenus.Add(button, context);
        popup.Closed += (_, _) => context.Close();
        button.DetachedFromVisualTree += (_, _) =>
        {
            if (keepUntilReplaced) context.Close(); else context.Dispose();
            ((ISetLogicalParent)popup).SetParent(null);
        };
        panel.Tag = button.Tag;
        list.Tag = button.Tag;
        panel.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Handled || !popup.IsOpen || args.KeyModifiers != KeyModifiers.None) return;
            if (args.Key == Key.Escape) { context.Close(); button.Focus(); args.Handled = true; return; }
            var choices = (context.TypeKeyboardChoices ?? list.GetVisualDescendants().OfType<Control>())
                .Where(item => item is Button or MenuItem && item.IsEffectivelyEnabled &&
                    item.IsEffectivelyVisible && item.IsHitTestVisible && item.Focusable).ToArray();
            if (choices.Length == 0) return;
            var current = Array.FindIndex(choices, item => item.IsKeyboardFocusWithin);
            if (args.Key == Key.Enter && (current >= 0 || search.IsKeyboardFocusWithin))
            {
                var choice = choices[current < 0 ? 0 : current];
                // The row that is about to act must be the row that looks chosen, otherwise Enter from the
                // search field applies an item the user cannot see.
                if (current < 0) choice.Focus();
                choice.RaiseEvent(new RoutedEventArgs(choice is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
                args.Handled = true; return;
            }
            // Home and End belong to the search field while the caret is in it: they are text-editing
            // keys there, not menu navigation.
            if ((args.Key == Key.Home || args.Key == Key.End) && search.IsKeyboardFocusWithin) return;
            var next = args.Key switch { Key.Down => Math.Min(current + 1, choices.Length - 1),
                Key.Up => current < 0 ? choices.Length - 1 : Math.Max(0, current - 1),
                Key.Home => 0, Key.End => choices.Length - 1, _ => -1 };
            if (next < 0) return;
            choices[next].Focus(); choices[next].BringIntoView(); args.Handled = true;
        }, RoutingStrategies.Tunnel);
        void Fill(string filter)
        {
            // Refill also runs after the owner surface's render scope has returned. Borrow the
            // actual attached trigger's palette, not a process-wide standalone Light fallback.
            using var palette = BoardsTheme.UseSurface(button, preferenceContext);
            CuiPropertyPresentation.Set(search, "Foreground", BoardsTheme.TextBrush,
                CuiPropertyLevel.Instance, "Boards insertion search text");
            CuiPropertyPresentation.Set(search, "Background", BoardsTheme.CardBrush,
                CuiPropertyLevel.Instance, "Boards insertion search surface");
            context.RetireStage();
            list.Children.Clear();
            if (context.AnchorBlockId is not null && context.Owner is null) return;
            if (context.AnchorBlockId is not null && context.Placement is null)
            {
                list.Children.Add(context.CreateDestination());
                return;
            }
            list.Children.Add(context.CreateTypes(filter, button, preferenceContext));
        }
        context.Refill = () => Fill(search.Text ?? string.Empty);
        search.TextChanged += (_, _) => Fill(search.Text ?? string.Empty);
        // The popup's first real Open owns the initial content version and loads its compiled stage.
        // Closed gutter triggers should not eagerly build a type catalogue that cannot be invoked.
        popup.Child = surface;
        button.Click += (_, _) =>
        {
            OpenInsertMenu(button);
        };
    }

    public static bool OpenInsertMenu(Control button)
    {
        ArgumentNullException.ThrowIfNull(button);
        return InsertMenuFor(button)?.Open() == true;
    }

    public static bool HasInsertMenu(Control button) => InsertMenuFor(button) is not null;

    internal static void SetQuietToolbarControl(Control control, bool selected, string source, Control? paletteOwner = null)
    {
        using var palette = BoardsTheme.UseSurface(paletteOwner);
        CuiPropertyPresentation.Set(control, "Foreground", BoardsTheme.TextBrush,
            CuiPropertyLevel.Instance, source + " text");
        CuiPropertyPresentation.Set(control, "Background", selected ? BoardsTheme.CardBrush : Brushes.Transparent,
            CuiPropertyLevel.Instance, source + " surface");
        CuiPropertyPresentation.Set(control, "BorderWidth", new Thickness(0),
            CuiPropertyLevel.Instance, source + " border");
        CuiPropertyPresentation.Set(control, "CornerRadius", new CornerRadius(8),
            CuiPropertyLevel.Instance, source + " shape");
    }
}

