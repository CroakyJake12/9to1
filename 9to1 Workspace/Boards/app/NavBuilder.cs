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
using System.Text.Json;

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
        private readonly List<CuiControlLoader> _rowLoaders = [];
        private readonly List<(Button Anchor, ContextMenu Menu)> _editMenus = [];
        internal string? RenderKey;
        internal Control? ActiveRenameView;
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
            var sameSession = !_released && ReferenceEquals(_vm, vm) && ReferenceEquals(_session, vm.Session);
            Epoch++;
            _released = false;
            ActiveRename = null;
            ActiveRenameView = null;
            PendingRename = null;
            RetireRows();
            // The local in-memory session replaces its document projection on undo/redo. Keep the
            // same session's UI state, but retire the old draft and row capabilities above.
            if (!sameSession)
            {
                CollapsedSections.Clear();
                CollapsedPages.Clear();
                LastRevealedSelection = null;
            }
            _vm = vm;
            _session = vm.Session;
            _document = vm.Session.Document;
        }

        internal bool IsOwner(BoardsViewModel vm) => !_released && ReferenceEquals(_vm, vm) &&
            ReferenceEquals(_session, vm.Session) && ReferenceEquals(_document, vm.Session.Document);

        internal bool IsCurrent(BoardsViewModel vm, long epoch) => epoch == Epoch && IsOwner(vm);
        // Navigation remains available to a viewing/read-only board. Only actual mutating row
        // affordances use this stricter presentation predicate; domain commands retain their guards.
        internal bool CanMutate(BoardsViewModel vm, long epoch, RenameTarget target) =>
            IsCurrent(vm, epoch) && vm.CanEdit && vm.IsEditMode && TargetExists(vm, target);

        internal void Track(CuiControlLoader loader) => _rowLoaders.Add(loader);
        internal void AttachEditMenu(Button anchor, ContextMenu menu, Func<bool> canMutate)
        {
            if (!canMutate()) return;
            // Recheck on the real native context request, including keyboard context menus, rather
            // than exposing a still-mounted row's edit commands while a mode change is queued.
            menu.Opening += (_, args) => { if (!canMutate()) args.Cancel = true; };
            _editMenus.Add((anchor, menu));
            anchor.ContextMenu = menu;
        }
        private void RetireRows()
        {
            RenderKey = null;
            // The native menus are attached to compiled row controls by this host, not by the
            // authored document loader. Retire their publication with the same row epoch.
            foreach (var (anchor, menu) in _editMenus)
            {
                if (menu.IsOpen) menu.Close();
                if (ReferenceEquals(anchor.ContextMenu, menu)) anchor.ContextMenu = null;
            }
            _editMenus.Clear();
            foreach (var loader in _rowLoaders) loader.Dispose();
            _rowLoaders.Clear();
        }
        internal void BeginRebuild() { Epoch++; ActiveRename = null; ActiveRenameView = null; RetireRows(); }
        internal void Release()
        { _released = true; Epoch++; PendingRename = null; ActiveRename = null; ActiveRenameView = null; RetireRows(); }

        internal bool TargetExists(BoardsViewModel vm, RenameTarget target)
        {
            var section = vm.Session.Document.Sections.FirstOrDefault(s => s.Id == target.SectionId);
            return section is not null && (target.IsSection || section.Pages.Any(p => p.Id == target.PageId));
        }

        internal bool KeepRename(StackPanel host, BoardsViewModel vm) => ActiveRename is { } target &&
            ActiveRenameView is { } view && host.Children.Contains(view) &&
            CanMutate(vm, Epoch, target);

        internal void RequestRename(BoardsViewModel vm, long epoch, RenameTarget target)
        {
            if (!CanMutate(vm, epoch, target)) return;
            PendingRename = target;
            vm.RequestNavRebuild();
        }

        internal bool FinishRename(BoardsViewModel vm, long epoch, RenameTarget target)
        {
            if (!IsCurrent(vm, epoch) || !ReferenceEquals(ActiveRename, target)) return false;
            ActiveRename = null;
            ActiveRenameView = null;
            RenderKey = null;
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
        if (owner.KeepRename(host, vm)) return;
        RevealSelectedPageOnNavigation(owner, vm);
        var filter = vm.SearchText?.Trim() ?? string.Empty;
        var sections = vm.Session.Document.Sections.Select(section => new RichBoardSection
        {
            Id = section.Id, Title = section.Title, IconKey = section.IconKey, IconColor = section.IconColor,
            IconEmoji = section.IconEmoji, GeneratedIcon = section.GeneratedIcon,
            Pages = section.Pages.Where(page => page.TabberOwnerBlockId is null ||
                !section.Pages.Any(parent => parent.Blocks.Any(block => block.Id == page.TabberOwnerBlockId &&
                    block.Tabber?.Panes.Any(pane => pane.PageId == page.Id) == true))).ToList()
        }).ToList();
        // Do not rebuild a compiled navigation tree for a body keystroke. The key contains only the
        // actual visible navigation data, interaction/collapse state and owning theme, not document blocks.
        var key = NavigationRenderKey(owner, vm, filter, sections);
        if (owner.ActiveRename is null && owner.PendingRename is null && owner.RenderKey == key && host.Children.Count > 0)
            return;
        owner.BeginRebuild();
        var epoch = owner.Epoch;
        host.Children.Clear();
        try
        {
            if (sections.Count == 0)
            {
                host.Children.Add(Hint("No sections yet — add one below."));
                owner.PendingRename = null;
                owner.RenderKey = key;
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
            owner.RenderKey = key;
            TakePendingRename(host, owner, epoch, vm);
        }
        catch
        {
            owner.BeginRebuild();
            host.Children.Clear();
            throw;
        }
    }

    private static string NavigationRenderKey(NavigationOwner owner, BoardsViewModel vm, string filter, IReadOnlyList<RichBoardSection> sections) =>
        JsonSerializer.Serialize(new
        {
            Filter = filter, vm.CanEdit, vm.IsEditMode, vm.SelectedSectionId, vm.SelectedPageId,
            Theme = BoardsTheme.Current, StrongAccent = BoardsTheme.SharedPalette.AccentStrong,
            CollapsedSections = owner.CollapsedSections.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            CollapsedPages = owner.CollapsedPages.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            Sections = sections.Select(section => new
            {
                section.Id, section.Title, section.IconKey, section.IconColor, section.IconEmoji, section.GeneratedIcon,
                Pages = section.Pages.Select(page => new { page.Id, page.ParentPageId, page.Title, page.IconKey, page.IconColor, page.IconEmoji }).ToArray(),
            }).ToArray(),
        });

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
        bool Current() => owner.IsCurrent(vm, epoch);
        var target = new RenameTarget(true, section.Id, null);
        bool CanMutate() => owner.CanMutate(vm, epoch, target);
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
            () => { if (CanMutate()) vm.OpenSectionIconPicker(section.Id); }, CanMutate());
        var mount = NavCuiRows.LoadSection(section, collapsed, sectionIcon);
        owner.Track(mount.Loader);
        var title = mount.Title;
        mount.Disclosure.Click += (_, _) =>
        {
            if (!Current()) return;
            if (collapsed) owner.CollapsedSections.Remove(section.Id);
            else owner.CollapsedSections.Add(section.Id);
            vm.RequestNavRebuild();
        };
        title.Click += (_, _) => { if (Current()) vm.SelectSection(section.Id); };
        void Rename() => owner.RequestRename(vm, epoch, target);
        title.DoubleTapped += (_, _) => Rename();
        title.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F2 && CanMutate())
            {
                Rename();
                e.Handled = true;
            }
        };
        if (CanMutate())
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Rename", Rename, CanMutate);
            AddMenuItem(menu, "Icon and color…", () => vm.OpenSectionIconPicker(section.Id), CanMutate);
            AddMenuItem(menu, "Duplicate", async () => await vm.DuplicateSectionAsync(section.Id), CanMutate);
            AddMenuItem(menu, "Move up", async () => await vm.MoveSectionAsync(section.Id, -1), CanMutate);
            AddMenuItem(menu, "Move down", async () => await vm.MoveSectionAsync(section.Id, 1), CanMutate);
            AddMenuItem(menu, "Delete", async () => await vm.DeleteSectionAsync(section.Id), CanMutate);
            owner.AttachEditMenu(title, menu, CanMutate);
        }
        return mount.Root;
    }

    private static Control BuildPageRow(
        NavigationOwner owner, long epoch, BoardsViewModel vm, RichBoardSection section, RichBoardPage page,
        int depth, bool hasChildren, bool collapsed)
    {
        bool Current() => owner.IsCurrent(vm, epoch);
        var target = new RenameTarget(false, section.Id, page.Id);
        bool CanMutate() => owner.CanMutate(vm, epoch, target);
        var selected = vm.SelectedPageId == page.Id && vm.SelectedSectionId == section.Id;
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
            () => { if (CanMutate()) vm.OpenPageIconPicker(section.Id, page.Id); }, CanMutate());
        var mount = NavCuiRows.LoadPage(page, depth, hasChildren, collapsed, selected, pageIcon);
        owner.Track(mount.Loader);
        var button = mount.Title;
        if (hasChildren)
            mount.Disclosure.Click += (_, _) =>
            {
                if (!Current()) return;
                if (collapsed) owner.CollapsedPages.Remove(page.Id); else owner.CollapsedPages.Add(page.Id);
                vm.RequestNavRebuild();
            };
        CuiPropertyPresentation.Set(mount.Marker!, "Background",
            selected ? new SolidColorBrush(BoardsTheme.SharedPalette.AccentStrong) : Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards selected page marker");
        CuiPropertyPresentation.Set(mount.Root, "Background",
            selected ? BoardsTheme.CardBrush : Brushes.Transparent,
            CuiPropertyLevel.Instance, "Boards page row surface");
        button.Click += (_, _) => { if (Current()) vm.SelectPage(section.Id, page.Id); };
        void Rename() => owner.RequestRename(vm, epoch, target);
        button.DoubleTapped += (_, _) => Rename();
        button.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F2 && CanMutate())
            {
                Rename();
                e.Handled = true;
            }
        };
        if (CanMutate())
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Rename", Rename, CanMutate);
            AddMenuItem(menu, "Icon and color…", () => vm.OpenPageIconPicker(section.Id, page.Id), CanMutate);
            AddMenuItem(menu, "Duplicate", async () => await vm.DuplicatePageAsync(section.Id, page.Id), CanMutate);
            AddMenuItem(menu, "Move up", async () => await vm.MovePageAsync(section.Id, page.Id, -1), CanMutate);
            AddMenuItem(menu, "Move down", async () => await vm.MovePageAsync(section.Id, page.Id, 1), CanMutate);
            // Hard delete is replaced by the recoverable route. Two destructive-sounding rows in the same
            // menu invite the wrong click, and UX27-BOARD-015 describes the recoverable one; the impact
            // confirmation is raised by the view model before anything leaves navigation.
            AddMenuItem(menu, "Move to Trash…", () => vm.PromptMovePageToTrashAsync(section.Id, page.Id), CanMutate);
            AddMenuItem(menu, "Add subpage", async () => await vm.AddSubpageAsync(section.Id, page.Id), CanMutate);
            if (page.ParentPageId is not null)
                AddMenuItem(menu, "Move to section root", async () => await vm.SetPageParentAsync(section.Id, page.Id, null), CanMutate);
            var pageIndex = section.Pages.IndexOf(page);
            if (pageIndex > 0)
                AddMenuItem(menu, "Nest under previous page", async () => await vm.SetPageParentAsync(section.Id, page.Id, section.Pages[pageIndex - 1].Id), CanMutate);
            owner.AttachEditMenu(button, menu, CanMutate);
        }
        return mount.Root;
    }

    private static void TakePendingRename(StackPanel host, NavigationOwner owner, long epoch, BoardsViewModel vm)
    {
        var target = owner.PendingRename;
        owner.PendingRename = null;
        if (target is null || !owner.CanMutate(vm, epoch, target)) return;
        var (isSection, sectionId, pageId) = target;
        string current = isSection
            ? vm.Session.Document.Sections.FirstOrDefault(s => s.Id == sectionId)?.Title ?? string.Empty
            : vm.Session.Document.Sections.FirstOrDefault(s => s.Id == sectionId)?.Pages
                .FirstOrDefault(p => p.Id == pageId)?.Title ?? string.Empty;
        var mount = NavCuiRows.LoadRename(current);
        owner.Track(mount.Loader);
        var box = mount.Field;
        owner.ActiveRename = target;
        owner.ActiveRenameView = mount.Root;
        host.Children.Add(mount.Root);
        box.Focus();
        box.SelectAll();
        async Task CommitAsync(bool save)
        {
            // Enter, Escape, focus loss and stale callbacks can only settle this exact host-owned
            // draft once; a render or a different board cannot transfer its edit authority.
            if (!owner.FinishRename(vm, epoch, target)) return;
            if (save && owner.CanMutate(vm, epoch, target))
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

