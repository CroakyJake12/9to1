// NavBuilder renders the product navigation pane: collapsible sections,
// selectable pages with selected/hover states, inline rename, context menus,
// search filtering and subtle add affordances. No implementation ids shown.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using System.Runtime.CompilerServices;

namespace CakeOS.Apps.Boards.App;

public static class NavBuilder
{
    // Each real navigation mount owns its own session/document, collapse state and inline draft.
    // A different alive board/tab must not reset or commit this host's transient navigation state.
    private static readonly ConditionalWeakTable<StackPanel, NavigationOwner> Owners = new();

    private sealed record RenameTarget(bool IsSection, string SectionId, string? PageId);

    private sealed class NavigationOwner
    {
        private BoardsViewModel? _vm;
        private IRichBoardSession? _session;
        private RichBoardDocument? _document;
        private bool _released;
        internal HashSet<string> CollapsedSections { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> CollapsedPages { get; } = new(StringComparer.Ordinal);
        internal (string SectionId, string PageId)? LastRevealedSelection;
        internal RenameTarget? PendingRename;
        internal RenameTarget? ActiveRename;
        internal long Epoch { get; private set; }

        internal void Admit(BoardsViewModel vm)
        {
            if (IsOwner(vm)) return;
            // Retire the old draft and callback capabilities BEFORE clearing old controls; removing a
            // focused old TextBox can synchronously produce LostFocus and must not rename a new board.
            Epoch++;
            _released = false;
            ActiveRename = null;
            PendingRename = null;
            CollapsedSections.Clear();
            CollapsedPages.Clear();
            LastRevealedSelection = null;
            _vm = vm;
            _session = vm.Session;
            _document = vm.Session.Document;
        }

        internal bool IsOwner(BoardsViewModel vm) => !_released && ReferenceEquals(_vm, vm) &&
            ReferenceEquals(_session, vm.Session) && ReferenceEquals(_document, vm.Session.Document);

        internal bool IsCurrent(BoardsViewModel vm, long epoch) => epoch == Epoch && IsOwner(vm);
        internal void BeginRebuild() { Epoch++; ActiveRename = null; }
        internal void Release() { _released = true; Epoch++; PendingRename = null; ActiveRename = null; }

        internal bool TargetExists(BoardsViewModel vm, RenameTarget target)
        {
            var section = vm.Session.Document.Sections.FirstOrDefault(s => s.Id == target.SectionId);
            return section is not null && (target.IsSection || section.Pages.Any(p => p.Id == target.PageId));
        }

        internal bool KeepRename(BoardsViewModel vm) => ActiveRename is { } target &&
            vm.CanEdit && vm.IsEditMode && TargetExists(vm, target);

        internal void RequestRename(BoardsViewModel vm, long epoch, RenameTarget target)
        {
            if (!IsCurrent(vm, epoch) || !vm.CanEdit || !vm.IsEditMode || !TargetExists(vm, target)) return;
            PendingRename = target;
            vm.RequestNavRebuild();
        }

        internal bool FinishRename(BoardsViewModel vm, long epoch, RenameTarget target)
        {
            if (!IsCurrent(vm, epoch) || !ReferenceEquals(ActiveRename, target)) return false;
            ActiveRename = null;
            return true;
        }
    }

    public static void Rebuild(StackPanel host, BoardsViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(vm);
        var owner = Owners.GetValue(host, static _ => new NavigationOwner());
        owner.Admit(vm);
        // Actual generic Haven and standalone hosts use the same gate. An unrelated content, toolbar
        // or theme render must not replace the focused rename field and implicitly commit its draft.
        if (owner.KeepRename(vm)) return;
        RevealSelectedPageOnNavigation(owner, vm);
        owner.BeginRebuild();
        var epoch = owner.Epoch;
        host.Children.Clear();

        var filter = vm.SearchText?.Trim() ?? string.Empty;
        var sections = vm.Session.Document.Sections.Select(section => new RichBoardSection
        {
            Id = section.Id, Title = section.Title, IconKey = section.IconKey, IconColor = section.IconColor,
            IconEmoji = section.IconEmoji, GeneratedIcon = section.GeneratedIcon,
            Pages = section.Pages.Where(page => page.TabberOwnerBlockId is null ||
                !section.Pages.Any(parent => parent.Blocks.Any(block => block.Id == page.TabberOwnerBlockId &&
                    block.Tabber?.Panes.Any(pane => pane.PageId == page.Id) == true))).ToList()
        }).ToList();
        if (sections.Count == 0)
        {
            host.Children.Add(Hint("No sections yet — add one below."));
            return;
        }
        var anyMatch = false;
        foreach (var section in sections)
        {
            var matchCache = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool HasMatch(RichBoardPage page)
            {
                if (matchCache.TryGetValue(page.Id, out var cached)) return cached;
                matchCache[page.Id] = false; // Defensive cycle stop even for an in-memory malformed draft.
                var matched = Matches(section.Title, filter) || Matches(page.Title, filter) ||
                    section.Pages.Where(child => child.ParentPageId == page.Id).Any(HasMatch);
                matchCache[page.Id] = matched;
                return matched;
            }
            var showSection = Matches(section.Title, filter)
                || section.Pages.Where(p => p.ParentPageId is null).Any(HasMatch);
            if (!showSection)
                continue;
            anyMatch = true;
            var collapsed = owner.CollapsedSections.Contains(section.Id) && string.IsNullOrEmpty(filter);
            host.Children.Add(BuildSectionHeader(owner, epoch, vm, section, collapsed));
            if (collapsed)
                continue;
            if (section.Pages.Count == 0)
                host.Children.Add(Hint("No pages — add one below."));
            foreach (var page in section.Pages.Where(page => page.ParentPageId is null))
                AddPageTree(page, 0);

            void AddPageTree(RichBoardPage page, int depth)
            {
                var children = section.Pages.Where(child => child.ParentPageId == page.Id).ToArray();
                var matches = Matches(page.Title, filter) || children.Any(HasMatch);
                if (matches)
                    host.Children.Add(BuildPageRow(owner, epoch, vm, section, page, depth, children.Length > 0,
                        owner.CollapsedPages.Contains(page.Id) && string.IsNullOrEmpty(filter)));
                if (matches && (string.IsNullOrEmpty(filter) && !owner.CollapsedPages.Contains(page.Id) ||
                                !string.IsNullOrEmpty(filter)))
                    foreach (var child in children) AddPageTree(child, depth + 1);
            }
        }
        if (!anyMatch)
            host.Children.Add(Hint($"No matches for “{filter}”."));
        TakePendingRename(host, owner, epoch, vm);
    }

    private static void RevealSelectedPageOnNavigation(NavigationOwner owner, BoardsViewModel vm)
    {
        var selection = (vm.SelectedSectionId, vm.SelectedPageId);
        if (owner.LastRevealedSelection == selection) return;
        owner.LastRevealedSelection = selection;
        var section = vm.Session.Document.Sections.FirstOrDefault(item => item.Id == selection.SelectedSectionId);
        if (section is null) return;
        owner.CollapsedSections.Remove(section.Id);
        var pages = section.Pages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        if (!pages.TryGetValue(selection.SelectedPageId, out var page)) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (page.ParentPageId is { } parentId && seen.Add(parentId) && pages.TryGetValue(parentId, out var parent))
        {
            owner.CollapsedPages.Remove(parent.Id);
            page = parent;
        }
    }

    private static bool Matches(string title, string filter) =>
        string.IsNullOrEmpty(filter) || title.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static Control Hint(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        Foreground = BoardsTheme.SecondaryTextBrush,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 4, 4, 4),
    };

    private static Control BuildSectionHeader(
        NavigationOwner owner, long epoch, BoardsViewModel vm, RichBoardSection section, bool collapsed)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("24,20,*,Auto"),
            // Same 32-unit row rule as the page rows: the section row is part of the nested-page tree, so
            // the tree has one row pitch rather than two.
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var chevron = new Button
        {
            Content = BoardsIcons.Glyph(collapsed ? BoardsIcons.ChevronRight : BoardsIcons.ChevronDown, 11),
            Width = 24,
            Height = 30,
            Padding = new Thickness(2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetNavigationButtonPresentation(chevron, "Boards section disclosure", new CornerRadius(6));
        ToolTip.SetTip(chevron, collapsed ? "Expand section" : "Collapse section");
        Avalonia.Automation.AutomationProperties.SetName(chevron, (collapsed ? "Expand " : "Collapse ") + section.Title);
        bool Current() => owner.IsCurrent(vm, epoch);
        chevron.Click += (_, _) =>
        {
            if (!Current()) return;
            if (collapsed)
                owner.CollapsedSections.Remove(section.Id);
            else
                owner.CollapsedSections.Add(section.Id);
            vm.RequestNavRebuild();
        };
        row.Children.Add(chevron);
        Control sectionIcon;
        if (BoardsCuiIconResolver.TryCreateIdentityIcon(section.IconKey, section.IconEmoji,
                section.IconColor, 20, "Section icon") is { } sectionEmoji)
        {
            ToolTip.SetTip(sectionEmoji, section.Title);
            sectionIcon = sectionEmoji;
        }
        else if (section.GeneratedIcon is { } generatedIcon)
        {
            var image = new Image
            {
                Width = 16,
                Height = 16,
                Stretch = Avalonia.Media.Stretch.Uniform,
                Source = BoardsCuiIconResolver.CreateGeneratedIcon(generatedIcon,
                    BoardsCuiIconResolver.SemanticBrush("section", colorOverride: section.IconColor)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            BoardsCuiIconResolver.ObserveGeneratedIcon(image, generatedIcon, section.IconColor);
            ToolTip.SetTip(image, "Generated section icon");
            Avalonia.Automation.AutomationProperties.SetName(image, "Generated section icon");
            sectionIcon = image;
        }
        else
        {
            var image = new Image
            {
                Source = BoardsCuiIconResolver.CreateSectionIcon(section.IconKey,
                    BoardsCuiIconResolver.SemanticBrush(section.IconKey, colorOverride: section.IconColor)),
                Width = 16,
                Height = 16,
                Stretch = Avalonia.Media.Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            BoardsCuiIconResolver.ObserveSemanticIcon(image, section.IconKey, section.IconColor);
            Avalonia.Automation.AutomationProperties.SetName(image, "Section icon");
            ToolTip.SetTip(image, "Section icon");
            sectionIcon = image;
        }
        sectionIcon = ActivatableIcon(sectionIcon, "Choose section icon",
            () => { if (Current()) vm.OpenSectionIconPicker(section.Id); }, vm.CanEdit && vm.IsEditMode);
        Grid.SetColumn(sectionIcon, 1);
        row.Children.Add(sectionIcon);
        var title = new Button
        {
            Content = new TextBlock
            {
                Text = section.Title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = BoardsTheme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 0),
        };
        SetNavigationButtonPresentation(title, "Boards section row label", new CornerRadius(6));
        Grid.SetColumn(title, 2);
        ToolTip.SetTip(title, "Open first page of " + section.Title);
        Avalonia.Automation.AutomationProperties.SetName(title, "Section " + section.Title);
        title.Click += (_, _) => { if (Current()) vm.SelectSection(section.Id); };
        void Rename() => owner.RequestRename(vm, epoch, new RenameTarget(true, section.Id, null));
        title.DoubleTapped += (_, _) => Rename();
        title.KeyDown += (_, e) =>
        {
            if (vm.CanEdit && vm.IsEditMode && Current() && e.Key == Key.F2)
            {
                Rename();
                e.Handled = true;
            }
        };
        if (vm.CanEdit && vm.IsEditMode)
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Rename", Rename, Current);
            AddMenuItem(menu, "Icon and color…", () => vm.OpenSectionIconPicker(section.Id), Current);
            AddMenuItem(menu, "Duplicate", async () => await vm.DuplicateSectionAsync(section.Id), Current);
            AddMenuItem(menu, "Move up", async () => await vm.MoveSectionAsync(section.Id, -1), Current);
            AddMenuItem(menu, "Move down", async () => await vm.MoveSectionAsync(section.Id, 1), Current);
            AddMenuItem(menu, "Delete", async () => await vm.DeleteSectionAsync(section.Id), Current);
            title.ContextMenu = menu;
        }
        row.Children.Add(title);
        var header = new Border
        {
            Child = row,
            Margin = new Thickness(0, 1, 0, 1),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
        };
        CuiPropertyPresentation.Set(header, "Background", Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards section row surface");
        CuiPropertyPresentation.Set(header, "CornerRadius", new CornerRadius(6),
            CuiPropertyLevel.Instance, "Boards section row shape");
        return header;
    }

    private static Control BuildPageRow(
        NavigationOwner owner, long epoch, BoardsViewModel vm, RichBoardSection section, RichBoardPage page,
        int depth, bool hasChildren, bool collapsed)
    {
        bool Current() => owner.IsCurrent(vm, epoch);
        var selected = vm.SelectedPageId == page.Id && vm.SelectedSectionId == section.Id;
        var rowRadius = new CornerRadius(selected ? 8 : 4);
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("3,24,20,*,Auto"),
            // The Boards reference fixes the nested-page tree at 32-unit rows with 16-unit nesting
            // ("Sidebar is 256 logical units by default, with 32-unit rows and 16-unit nesting"), and the
            // disclosure/selection controls are sized to sit inside that row without growing it.
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var disclosure = new Button
        {
            Width = 24,
            Height = 30,
            Padding = new Thickness(2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetNavigationButtonPresentation(disclosure, "Boards page disclosure", rowRadius);
        if (hasChildren)
        {
            disclosure.Content = BoardsIcons.Glyph(collapsed ? BoardsIcons.ChevronRight : BoardsIcons.ChevronDown, 10);
            ToolTip.SetTip(disclosure, collapsed ? "Expand subpages" : "Collapse subpages");
            Avalonia.Automation.AutomationProperties.SetName(disclosure,
                (collapsed ? "Expand subpages of " : "Collapse subpages of ") + page.Title);
            disclosure.Click += (_, _) =>
            {
                if (!Current()) return;
                if (collapsed) owner.CollapsedPages.Remove(page.Id); else owner.CollapsedPages.Add(page.Id);
                vm.RequestNavRebuild();
            };
        }
        else
        {
            disclosure.IsEnabled = false;
            ToolTip.SetTip(disclosure, "No subpages");
            Avalonia.Automation.AutomationProperties.SetName(disclosure, "No subpages for " + page.Title);
        }
        var selectedMarker = new Border
        {
            Width = 3,
            Height = 18,
            CornerRadius = new CornerRadius(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        CuiPropertyPresentation.Set(selectedMarker, "Background",
            selected ? new SolidColorBrush(BoardsTheme.SharedPalette.AccentStrong) : Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards selected page marker");
        Grid.SetColumn(selectedMarker, 0);
        row.Children.Add(selectedMarker);
        row.Children.Add(disclosure);
        Grid.SetColumn(disclosure, 1);
        // UX27-BOARD-012 requires "an actual page/section icon" in every tree row. Until the page icon field
        // existed this row could only ever draw the one generic mark; it now draws whatever the owner chose,
        // and falls back to exactly that mark when they chose nothing.
        Control pageIcon = BoardsCuiIconResolver.TryCreateIdentityIcon(page.IconKey, page.IconEmoji,
            page.IconColor, 20, "Page icon")
            ?? new Image
            {
                Source = BoardsCuiIconResolver.CreateSectionIcon(page.IconKey,
                    BoardsCuiIconResolver.SemanticBrush(page.IconKey, colorOverride: page.IconColor)),
                Width = 16,
                Height = 16,
                Stretch = Avalonia.Media.Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        if (pageIcon is Image pageIconImage)
        {
            BoardsCuiIconResolver.ObserveSemanticIcon(pageIconImage, page.IconKey, page.IconColor);
            Avalonia.Automation.AutomationProperties.SetName(pageIconImage, "Page icon");
        }
        ToolTip.SetTip(pageIcon, page.Title);
        pageIcon = ActivatableIcon(pageIcon, "Choose page icon",
            () => { if (Current()) vm.OpenPageIconPicker(section.Id, page.Id); }, vm.CanEdit && vm.IsEditMode);
        Grid.SetColumn(pageIcon, 2);
        row.Children.Add(pageIcon);
        var button = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 0),
        };
        SetNavigationButtonPresentation(button, "Boards page row label", rowRadius);
        var pageTitle = new TextBlock
        {
            Text = page.Title,
            FontSize = 13,
            Foreground = BoardsTheme.TextBrush,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        CuiPropertyPresentation.Set(pageTitle, "Foreground", pageTitle.Foreground,
            CuiPropertyLevel.Instance, "Boards page title text");
        button.Content = pageTitle;
        Grid.SetColumn(button, 3);
        ToolTip.SetTip(button, page.Title);
        Avalonia.Automation.AutomationProperties.SetName(button, "Page " + page.Title);
        button.Click += (_, _) => { if (Current()) vm.SelectPage(section.Id, page.Id); };
        void Rename() => owner.RequestRename(vm, epoch, new RenameTarget(false, section.Id, page.Id));
        button.DoubleTapped += (_, _) => Rename();
        button.KeyDown += (_, e) =>
        {
            if (vm.CanEdit && vm.IsEditMode && Current() && e.Key == Key.F2)
            {
                Rename();
                e.Handled = true;
            }
        };
        if (vm.CanEdit)
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Rename", Rename, Current);
            AddMenuItem(menu, "Icon and color…", () => vm.OpenPageIconPicker(section.Id, page.Id), Current);
            AddMenuItem(menu, "Duplicate", async () => await vm.DuplicatePageAsync(section.Id, page.Id), Current);
            AddMenuItem(menu, "Move up", async () => await vm.MovePageAsync(section.Id, page.Id, -1), Current);
            AddMenuItem(menu, "Move down", async () => await vm.MovePageAsync(section.Id, page.Id, 1), Current);
            // Hard delete is replaced by the recoverable route. Two destructive-sounding rows in the same
            // menu invite the wrong click, and UX27-BOARD-015 describes the recoverable one; the impact
            // confirmation is raised by the view model before anything leaves navigation.
            AddMenuItem(menu, "Move to Trash…", () => vm.PromptMovePageToTrashAsync(section.Id, page.Id), Current);
            AddMenuItem(menu, "Add subpage", async () => await vm.AddSubpageAsync(section.Id, page.Id), Current);
            if (page.ParentPageId is not null)
                AddMenuItem(menu, "Move to section root", async () => await vm.SetPageParentAsync(section.Id, page.Id, null), Current);
            var pageIndex = section.Pages.IndexOf(page);
            if (pageIndex > 0)
                AddMenuItem(menu, "Nest under previous page", async () => await vm.SetPageParentAsync(section.Id, page.Id, section.Pages[pageIndex - 1].Id), Current);
            button.ContextMenu = menu;
        }
        row.Children.Add(button);
        var pageRow = new Border
        {
            Child = row,
            Margin = new Thickness((depth + 1) * 16, 1, 0, 1),
            CornerRadius = rowRadius,
            Background = selected ? BoardsTheme.CardBrush : Brushes.Transparent,
        };
        CuiPropertyPresentation.Set(pageRow, "Background",
            selected ? BoardsTheme.CardBrush : Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards page row surface");
        CuiPropertyPresentation.Set(pageRow, "CornerRadius", rowRadius,
            CuiPropertyLevel.Instance, "Boards page row shape");
        return pageRow;
    }

    private static void SetNavigationButtonPresentation(Button button, string source, CornerRadius rowRadius)
    {
        CuiPropertyPresentation.Set(button, "Background", Brushes.Transparent,
            CuiPropertyLevel.Instance, source + " surface");
        CuiPropertyPresentation.Set(button, "BorderWidth", new Thickness(0),
            CuiPropertyLevel.Instance, source + " border");
        // The canonical button template binds its hover frame to this property.
        // Share the owning row's geometry rather than painting square interaction states.
        CuiPropertyPresentation.Set(button, "CornerRadius", rowRadius,
            CuiPropertyLevel.Instance, source + " shape");
        CuiPropertyPresentation.Set(button, "HorizontalAlignment", HorizontalAlignment.Stretch,
            CuiPropertyLevel.Instance, source + " width");
        CuiPropertyPresentation.Set(button, "HorizontalContentAlignment", HorizontalAlignment.Left,
            CuiPropertyLevel.Instance, source + " text alignment");
        CuiPropertyPresentation.Set(button, "VerticalContentAlignment", VerticalAlignment.Center,
            CuiPropertyLevel.Instance, source + " vertical alignment");
        CuiPropertyPresentation.Set(button, "Padding", new Thickness(4, 0),
            CuiPropertyLevel.Instance, source + " padding");
    }

    private static void TakePendingRename(StackPanel host, NavigationOwner owner, long epoch, BoardsViewModel vm)
    {
        var target = owner.PendingRename;
        owner.PendingRename = null;
        if (target is null || !vm.CanEdit || !vm.IsEditMode || !owner.TargetExists(vm, target)) return;
        var (isSection, sectionId, pageId) = target;
        string current = isSection
            ? vm.Session.Document.Sections.FirstOrDefault(s => s.Id == sectionId)?.Title ?? string.Empty
            : vm.Session.Document.Sections.FirstOrDefault(s => s.Id == sectionId)?.Pages
                .FirstOrDefault(p => p.Id == pageId)?.Title ?? string.Empty;
        var box = BoardsTextUndoOwner.SingleUndoOwner(new TextBox
        {
            Text = current,
            FontSize = 13,
            Margin = new Thickness(24, 2, 4, 2),
        });
        Avalonia.Automation.AutomationProperties.SetName(box, "Rename to");
        owner.ActiveRename = target;
        host.Children.Add(box);
        box.Focus();
        box.SelectAll();
        async Task CommitAsync(bool save)
        {
            // Enter, Escape, focus loss and stale callbacks can only settle this exact host-owned
            // draft once; a render or a different board cannot transfer its edit authority.
            if (!owner.FinishRename(vm, epoch, target)) return;
            if (save && vm.CanEdit && vm.IsEditMode && owner.TargetExists(vm, target))
            {
                try
                {
                    if (isSection)
                        await vm.RenameSectionAsync(sectionId, box.Text ?? string.Empty);
                    else if (pageId is not null)
                        await vm.RenamePageAsync(sectionId, pageId, box.Text ?? string.Empty);
                }
                catch (Exception error)
                {
                    vm.Set("StatusText", "Rename failed: " + error.Message.Split('\n', '\r')[0]);
                    vm.RequestNavRebuild();
                }
            }
            else vm.RequestNavRebuild();
        }
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await CommitAsync(save: true);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                await CommitAsync(save: false);
            }
        };
        box.LostFocus += async (_, _) => await CommitAsync(save: true);
    }

    internal static void Release(StackPanel host)
    {
        if (Owners.TryGetValue(host, out var owner)) owner.Release();
        Owners.Remove(host);
    }

    /// <summary>
    /// Makes an icon in a tree row activatable in Edit mode without changing what the row looks like: the
    /// icon keeps its own size and slot, and only in Edit mode does it become the picker entry point. In
    /// View mode the same element stays a display-only mark, as the specification requires.
    /// </summary>
    private static Control ActivatableIcon(Control icon, string accessibleName, Action tapped, bool editable)
    {
        if (!editable) return icon;
        var button = new Button
        {
            Content = icon,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        CuiPropertyPresentation.Set(button, "Background", Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards row icon entry point");
        Avalonia.Automation.AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => tapped();
        return button;
    }

    private static void AddMenuItem(ContextMenu menu, string header, Action tapped, Func<bool> current)
    {
        var item = new MenuItem { Header = header };
        Avalonia.Automation.AutomationProperties.SetName(item, header);
        item.Click += (_, _) => { if (current()) tapped(); };
        menu.Items.Add(item);
    }

    private static void AddMenuItem(ContextMenu menu, string header, Func<Task> tapped, Func<bool> current)
    {
        var item = new MenuItem { Header = header };
        Avalonia.Automation.AutomationProperties.SetName(item, header);
        item.Click += async (_, _) => { if (current()) await tapped(); };
        menu.Items.Add(item);
    }
}

