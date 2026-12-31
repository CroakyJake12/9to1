using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using HavenOS.Files.NativeHost;

namespace HavenOS.Files.NativeUI;

// Presentation of the same issued folder page. Switching view never performs a provider read,
// replaces an item, changes a reviewed mutation, or creates another navigation/operation owner.
public sealed partial class FilesNativeBrowserSurface
{
    private bool _gridView;
    private bool _detailsVisible;
    private bool? _expandSidebar;
    private bool _nameEditorVisible;
    private string _newKind = "Folder";
    private string RequestedCreation => "9to1.Files.Create" + (InDrive ? "Folder" : _newKind);

    private static bool IsNewKindCommand(string command) => command is
        "9to1.Files.New.Folder" or "9to1.Files.New.Project" or "9to1.Files.New.Sheet" or
        "9to1.Files.New.Tree" or "9to1.Files.New.Smart" or "9to1.Files.New.Timeline" or
        "9to1.Files.New.Pipeline" or "9to1.Files.New.Catalogue" or "9to1.Files.New.Stash" or "9to1.Files.New.Matrix";
    private string _organisationTab = "Contents";
    private FilesNativeBrowserPage? _organisationTabPage;

    private readonly CuiContainerControl _organisationHost = new("Vertical Stack");
    private string? _organisationViewSignature;

    // Spec s6.B.a.iii.1: an organisation folder carries its specialised view on a
    // labelled tab beside Contents. Pipeline defaults to its specialised tab;
    // other types default to Contents. Selecting a non-Pipeline specialised tab
    // must never hide Contents behind a blank void (s6.B.a.iii.5): every type
    // renders its persisted sections with their items grouped under them.
    private bool OrganisationSpecialisedSelected => _page?.Organisation is not null &&
        (ReferenceEquals(_organisationTabPage, _page)
            ? _organisationTab == "Specialised"
            : _page.Organisation.Type == FilesOrganisation.PipelineType);
    private bool ContentsVisible => _page?.Organisation is null || !OrganisationSpecialisedSelected;
    private bool OrganisationSpecialisedVisible => _page?.Organisation is not null && OrganisationSpecialisedSelected;

    // The section after the item's current section, or null when already in the
    // last section. ItemSections (the issued page placement) wins over the
    // organisation's first-section fallback, mirroring the specialised view.
    private string? NextOrganisationSectionName(FilesOrganisation organisation, HostedItemMetadata item)
    {
        var sections = organisation.Sections.OrderBy(section => section.Order).ToArray();
        if (sections.Length < 2) return null;
        var current = _page?.ItemSections is not null
            && _page.ItemSections.TryGetValue(item.Id.Value.ToString("D"), out var placed)
            ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"));
        var index = Array.FindIndex(sections, section => section.Name == current);
        return index >= 0 && index + 1 < sections.Length ? sections[index + 1].Name : null;
    }

    // Next unused "Stage N" name for the reviewed Add-stage mutation. The exact
    // name is shown in the Home review before anything is committed.
    private static string NextOrganisationStageName(FilesOrganisation organisation)
    {
        var next = organisation.Sections.Count + 1;
        while (organisation.Sections.Any(section =>
            section.Name.Equals($"Stage {next}", StringComparison.OrdinalIgnoreCase)))
            next++;
        return $"Stage {next}";
    }

    // Next unused "Row N" name for a Matrix row added through the same
    // reviewed AddOrganisationSection mutation as Pipeline stages.
    private static string NextMatrixRowName(FilesOrganisation organisation)
    {
        var next = organisation.Sections.Count + 1;
        while (organisation.Sections.Any(section =>
            section.Name.Equals($"Row {next}", StringComparison.OrdinalIgnoreCase)))
            next++;
        return $"Row {next}";
    }

    // Stash reader position (Spec s6.B.a.iv.9): the current selection when it
    // is in this page's sequence, otherwise the organisation's saved position
    // setting clamped into range (default 0). Selection is personal session
    // state; the shared organisation record is never rewritten by reading.
    private int StashReaderIndex()
    {
        if (_page is null || _page.Items.Count == 0) return 0;
        if (_items.SelectedItem is HostedItemMetadata selected)
        {
            for (var i = 0; i < _page.Items.Count; i++)
                if (ReferenceEquals(_page.Items[i], selected)) return i;
        }
        var saved = _page.Organisation?.Setting("position");
        var position = int.TryParse(saved, out var parsed) ? parsed : 0;
        return Math.Clamp(position, 0, _page.Items.Count - 1);
    }

    private bool CanMoveStashReader(bool previous)
    {
        if (!OrganisationSpecialisedVisible || _page?.Organisation?.Type != FilesOrganisation.StashType
            || _page.Items.Count == 0) return false;
        var index = StashReaderIndex();
        return previous ? index > 0 : index < _page.Items.Count - 1;
    }

    // Stash reorder availability (Spec s6.B.a.iv.9): the selected entry can
    // move one place while it is not already at that end of the sequence.
    private bool CanReorderStash(bool up)
    {
        if (_page?.Organisation?.Type != FilesOrganisation.StashType || _page.Items.Count < 2) return false;
        var selected = SelectedPresentationItem;
        if (selected is null) return false;
        for (var i = 0; i < _page.Items.Count; i++)
        {
            if (!ReferenceEquals(_page.Items[i], selected)) continue;
            return up ? i > 0 : i < _page.Items.Count - 1;
        }
        return false;
    }

    private void MoveStashReader(int delta)
    {
        if (_page is null) return;
        var target = StashReaderIndex() + delta;
        if (target < 0 || target >= _page.Items.Count) return;
        _items.SelectedItem = _page.Items[target];
    }

    // Sheet zoom steps (Spec s6.B.a.v.1 readable zoom controls): presentation
    // only — appearance block width for this session, never saved geometry.
    private static readonly (double Width, int Percent)[] SheetZoomSteps =
        [(160, 80), (200, 100), (260, 130), (340, 170)];
    private int _sheetZoomIndex = 1;

    // Project section collapse (Spec s6.B.a.iv.2) is personal view state for
    // this session (s6.B.a.iii.4: expanded groups belong to the individual
    // user); it never rewrites the shared organisation record.
    private readonly HashSet<string> _collapsedProjectSections = new(StringComparer.Ordinal);

    // Stash comparison (Spec s6.B.a.iv.10): two independently selected pane
    // positions for this session. Moving a pane never advances the main
    // reading position (the retained selection), and pane positions are
    // personal view state, never written to the shared organisation record.
    private bool _stashCompareOpen;
    private int _stashCompareA;
    private int _stashCompareB;

    private bool CanZoomSheet(bool inward) =>
        OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.SheetType
        && (inward ? _sheetZoomIndex < SheetZoomSteps.Length - 1 : _sheetZoomIndex > 0);

    // The specialised view is built into the bound host control: a nested
    // Repeat inside the (initially hidden) specialised container is not
    // realised by the loader, whereas authored sections render reliably here.
    // Rebuilt only when the page organisation/items signature changes.
    private void RefreshOrganisationView()
    {
        if (!OrganisationSpecialisedVisible) return;
        var organisation = _page!.Organisation!;
        var signature = organisation.Id + "|" + organisation.Type + "|" + organisation.Settings + "|" +
            string.Join(",", organisation.Sections.OrderBy(section => section.Order).Select(section => section.Name)) + "|" +
            _page!.StoreRevision + "|" + string.Join(",",
            _page.Items.Select(item => item.Id.Value.ToString("D") + ":" +
                (_page.ItemSections?.TryGetValue(item.Id.Value.ToString("D"), out var placed) == true
                    ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"))) + ":" +
                item.CreatedAt.Ticks + ":" + item.ModifiedAt.Ticks)) +
            // The Stash reader heading follows the current selection, so its
            // position must invalidate the cached view for Stash only.
            (organisation.Type == FilesOrganisation.StashType
                ? "|selected=" + (_items.SelectedItem is HostedItemMetadata selectedStash
                    ? selectedStash.Id.Value.ToString("D") : "")
                    + "|reviewed=" + string.Join(",", (_page.ReviewedItemIds ?? [])
                        .OrderBy(id => id).Select(id => id.ToString("N")))
                    + "|compare=" + (_stashCompareOpen ? "1" : "0") + ":" + _stashCompareA + ":" + _stashCompareB
                : organisation.Type == FilesOrganisation.SheetType
                ? "|sheetzoom=" + _sheetZoomIndex + "|selected=" + (_items.SelectedItem is HostedItemMetadata selectedSheet
                    ? selectedSheet.Id.Value.ToString("D") : "")
                : organisation.Type == FilesOrganisation.ProjectType
                ? "|collapsed=" + string.Join(",", _collapsedProjectSections.OrderBy(id => id, StringComparer.Ordinal))
                : "");
        if (_organisationViewSignature == signature) return;
        _organisationViewSignature = signature;
        foreach (var child in _organisationHost.AuthoredChildren.ToArray()) _organisationHost.RemoveChild(child);
        var page = _page;
        // Type-specific saved settings are part of the specialised geometry
        // (s6.B.a.iv.4/.5/.8/.11, s6.B.a.v.3); surface the applicable one muted.
        var summary = organisation.Type switch
        {
            // Spec s6.B.a.iv.4: saved source locations shown above the results.
            // Results are this folder's membership, so an organisation with no
            // saved sources lists this folder by its actual title.
            FilesOrganisation.SmartType => $"Source: {(organisation.Setting("sources") is { Length: > 0 } sources ? sources : _page!.FolderTitle)}",
            // Spec s6.B.a.iv.5: timezone semantics stay visible beside the date source.
            FilesOrganisation.TimelineType when organisation.Setting("dateSource") is { Length: > 0 } dateSource => $"Date source: {dateSource} · Local time ({DateTimeOffset.Now.ToString("zzz", System.Globalization.CultureInfo.InvariantCulture)})",
            FilesOrganisation.CatalogueType when organisation.Setting("fields") is { Length: > 0 } fields => $"Fields: {fields}",
            FilesOrganisation.MatrixType when organisation.Setting("columns") is { Length: > 0 } columns => $"Columns: {columns}",
            FilesOrganisation.SheetType when organisation.Setting("openingPolicy") is { Length: > 0 } openingPolicy => $"Opening policy: {openingPolicy}",
            _ => null
        };
        if (summary is not null)
        {
            var summaryText = new TextBlock { Text = summary, Name = "files-organisation-summary" };
            if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                summaryText.Foreground = brush;
            _organisationHost.AddChild(summaryText);
        }
        // Spec s6.B.a.iv.3: Tree presents its groups and connections in a
        // visual hierarchy with an ordinary Contents alternative. Each group
        // heading carries its displayed count, and each child is drawn under a
        // connector from its group. Nested organisations retain their types
        // (labelled from the issued page), while ordinary folders show their
        // kind. Connections (Spec s6.B.a.iv.3) are the saved child->parent
        // edges: a connected child is drawn indented by its depth and names
        // the item it is connected under.
        if (organisation.Type == FilesOrganisation.TreeType)
        {
            var treeConnections = FilesNativeBrowserService.TreeConnections(organisation);
            int ConnectionDepth(string itemId)
            {
                var depth = 0;
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var current = itemId;
                while (treeConnections.TryGetValue(current, out var parent) && visited.Add(current))
                {
                    depth++;
                    current = parent;
                }
                return depth;
            }
            foreach (var section in organisation.Sections.OrderBy(section => section.Order))
            {
                var items = page.Items.Where(item =>
                    (page.ItemSections is not null &&
                        page.ItemSections.TryGetValue(item.Id.Value.ToString("D"), out var placed)
                        ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"))) == section.Name).ToArray();
                _organisationHost.AddChild(new TextBlock
                {
                    Text = $"{section.Name} · {items.Length}",
                    FontWeight = FontWeight.SemiBold
                });
                if (items.Length == 0)
                {
                    var empty = new TextBlock { Text = "No items yet" };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        empty.Foreground = brush;
                    _organisationHost.AddChild(empty);
                    continue;
                }
                foreach (var item in items)
                {
                    var row = new CuiContainerControl("Horizontal Stack");
                    row.SetCellGap(8);
                    _organisationHost.AddChild(row);
                    var depth = ConnectionDepth(item.Id.Value.ToString("D"));
                    var connector = new TextBlock { Text = string.Concat(Enumerable.Repeat("│  ", depth)) + "└─" };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        connector.Foreground = brush;
                    row.AddChild(connector);
                    AddOrganisationItemButton(row, item, page);
                    var label = new TextBlock
                    {
                        Text = page.ItemOrganisationTypes is not null
                            && page.ItemOrganisationTypes.TryGetValue(item.Id.Value.ToString("D"), out var orgType)
                            ? $"Organisation: {orgType}"
                            : $"Type: {KindLabel(item)}"
                    };
                    if (this.TryFindResource("CuiTextSoftBrush", out var labelMuted) && labelMuted is Avalonia.Media.IBrush labelBrush)
                        label.Foreground = labelBrush;
                    row.AddChild(label);
                    var itemIdText = item.Id.Value.ToString("D");
                    if (treeConnections.TryGetValue(itemIdText, out var parentIdText)
                        && page.Items.SingleOrDefault(parent => parent.Id.Value.ToString("D").Equals(parentIdText, StringComparison.OrdinalIgnoreCase)) is { } parentItem)
                    {
                        var connectedUnder = new TextBlock { Text = $"Connected under: {parentItem.Name}" };
                        if (this.TryFindResource("CuiTextSoftBrush", out var connectedMuted) && connectedMuted is Avalonia.Media.IBrush connectedBrush)
                            connectedUnder.Foreground = connectedBrush;
                        _organisationHost.AddChild(connectedUnder);
                    }
                }
            }
            return;
        }
        // Spec s6.B.a.iv.2: Project groups appearances into named sections
        // (with an Unsectioned area) whose headings carry collapse actions
        // and actual item counts. Collapsing hides a section's appearances
        // in this view only; Contents membership is unchanged.
        if (organisation.Type == FilesOrganisation.ProjectType)
        {
            foreach (var section in organisation.Sections.OrderBy(section => section.Order))
            {
                var items = page.Items.Where(item =>
                    (page.ItemSections is not null &&
                        page.ItemSections.TryGetValue(item.Id.Value.ToString("D"), out var placed)
                        ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"))) == section.Name).ToArray();
                var capturedSection = section;
                var collapsed = _collapsedProjectSections.Contains(section.Id);
                var heading = new Button
                {
                    Name = "files-project-section",
                    Content = collapsed ? $"{section.Name} · {items.Length} · collapsed" : $"{section.Name} · {items.Length}",
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
                };
                heading.Click += (_, _) =>
                {
                    if (!OriginalAlive() || !ReferenceEquals(_page, page)) return;
                    if (!_collapsedProjectSections.Remove(capturedSection.Id))
                        _collapsedProjectSections.Add(capturedSection.Id);
                    Changed();
                };
                _organisationHost.AddChild(heading);
                if (collapsed) continue;
                if (items.Length == 0)
                {
                    var empty = new TextBlock { Text = "No items yet" };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        empty.Foreground = brush;
                    _organisationHost.AddChild(empty);
                    continue;
                }
                foreach (var item in items) AddOrganisationItemButton(_organisationHost, item, page);
            }
            return;
        }
        // Spec s6.B.a.v.1/.v.4: Sheet shows its appearances as blocks with an
        // outline and a selection inspector, plus readable zoom controls.
        // Appearances lay out in a wrapping row at the current zoom width;
        // selecting a block (never opening it by itself, v.2) fills the
        // inspector with its source name, original location, opening policy
        // and type. Free geometry (position/size/layer) has no saved storage
        // yet (v.5), so the inspector says so instead of inventing values.
        if (organisation.Type == FilesOrganisation.SheetType)
        {
            var policy = FilesNativeBrowserService.SheetOpeningPolicyOf(organisation);
            // Spec s6.B.a.v.4/iii.2: a removed appearance deletes only its
            // Sheet placement; the original stays in Contents untouched.
            var removedAppearances = FilesNativeBrowserService.SheetRemovedAppearanceIds(organisation);
            var appearances = page.Items.Where(item =>
                !removedAppearances.Contains(item.Id.Value.ToString("D"))).ToArray();
            _organisationHost.AddChild(new TextBlock
            {
                Text = $"Appearances · {appearances.Length}",
                FontWeight = FontWeight.SemiBold
            });
            var zoomText = new TextBlock { Text = $"Zoom: {SheetZoomSteps[_sheetZoomIndex].Percent}%" };
            if (this.TryFindResource("CuiTextSoftBrush", out var zoomMuted) && zoomMuted is Avalonia.Media.IBrush zoomBrush)
                zoomText.Foreground = zoomBrush;
            _organisationHost.AddChild(zoomText);
            if (appearances.Length == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                _organisationHost.AddChild(empty);
                return;
            }
            var blocks = new CuiContainerControl("Wrap");
            blocks.SetCellGap(12);
            _organisationHost.AddChild(blocks);
            foreach (var item in appearances)
            {
                var block = new CuiContainerControl("Vertical Stack") { Width = SheetZoomSteps[_sheetZoomIndex].Width };
                block.SetCellGap(4);
                blocks.AddChild(block);
                AddOrganisationItemButton(block, item, page);
                var typeText = new TextBlock { Text = $"Type: {KindLabel(item)}" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    typeText.Foreground = brush;
                block.AddChild(typeText);
            }
            _organisationHost.AddChild(new TextBlock { Text = "Inspector", FontWeight = FontWeight.SemiBold });
            var selected = _items.SelectedItem as HostedItemMetadata;
            if (selected is null || !page.Items.Any(item => ReferenceEquals(item, selected)))
            {
                var hint = new TextBlock { Text = "Select an appearance to inspect it." };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    hint.Foreground = brush;
                _organisationHost.AddChild(hint);
                return;
            }
            foreach (var line in new[]
            {
                $"Source: {selected.Name}",
                $"Original location: {page.FolderTitle}",
                $"Opening policy: {policy}",
                $"Type: {KindLabel(selected)}",
                "Geometry: not placed yet",
                "Remove appearance removes only this placement; the original is preserved."
            })
            {
                var inspectorText = new TextBlock { Text = line };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    inspectorText.Foreground = brush;
                _organisationHost.AddChild(inspectorText);
            }
            return;
        }
        // Spec s6.B.a.iv.11: Matrix displays stable row and column axes with
        // appearances in their cells, counting the actual displayed items.
        // Rows are the organisation sections (entries place items in rows);
        // columns come from the saved columns setting (summary above). Entry
        // metadata carries no column assignment, so with exactly one column
        // every appearance in a row is in that sole cell, and with several
        // columns the appearance is honestly shown as not assigned rather
        // than being placed by an invented rule.
        if (organisation.Type == FilesOrganisation.MatrixType)
        {
            var columns = FilesNativeBrowserService.MatrixColumns(organisation);
            var cellColumns = FilesNativeBrowserService.MatrixCellColumns(organisation);
            var rowSections = organisation.Sections.OrderBy(section => section.Order).ToArray();
            _organisationHost.AddChild(new TextBlock
            {
                Text = $"Rows: {string.Join(", ", rowSections.Select(section => section.Name))}",
                FontWeight = FontWeight.SemiBold
            });
            foreach (var section in rowSections)
            {
                var items = page.Items.Where(item =>
                    (page.ItemSections is not null &&
                        page.ItemSections.TryGetValue(item.Id.Value.ToString("D"), out var placed)
                        ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"))) == section.Name).ToArray();
                _organisationHost.AddChild(new TextBlock
                {
                    Text = $"{section.Name} · {items.Length}",
                    FontWeight = FontWeight.SemiBold
                });
                if (items.Length == 0)
                {
                    var empty = new TextBlock { Text = "No items yet" };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        empty.Foreground = brush;
                    _organisationHost.AddChild(empty);
                    continue;
                }
                foreach (var item in items)
                {
                    AddOrganisationItemButton(_organisationHost, item, page);
                    var columnText = new TextBlock
                    {
                        // With several columns the cell assignment saved for
                        // this item wins; without one it stays not assigned.
                        Text = columns.Length == 1 ? $"Column: {columns[0]}"
                            : cellColumns.TryGetValue(item.Id.Value.ToString("D"), out var assignedColumn)
                                ? $"Column: {assignedColumn}"
                                : "Column: not assigned"
                    };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        columnText.Foreground = brush;
                    _organisationHost.AddChild(columnText);
                }
            }
            return;
        }
        // Spec s6.B.a.iv.9: Stash keeps an ordered sequence of separate sources
        // with a reader and item navigator. The sequence is the issued page
        // order (entry order from the organisation, then name). The reader
        // entry is the current selection, falling back to the saved position
        // setting when nothing is selected; Previous/Next move that same
        // retained selection, so reordering or selecting by button keeps the
        // open entry identity instead of resetting to the first item.
        if (organisation.Type == FilesOrganisation.StashType)
        {
            var sequence = page.Items.ToArray();
            if (sequence.Length == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                _organisationHost.AddChild(empty);
                return;
            }
            var currentIndex = StashReaderIndex();
            var current = sequence[currentIndex];
            var reviewedIds = new HashSet<Guid>(page.ReviewedItemIds ?? []);
            _organisationHost.AddChild(new TextBlock
            {
                Text = $"Reader · {currentIndex + 1} of {sequence.Length}: {current.Name}",
                FontWeight = FontWeight.SemiBold
            });
            var readerDetail = new TextBlock
            {
                Text = $"Type: {KindLabel(current)} · Modified: {current.ModifiedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture)}"
                    + (reviewedIds.Contains(current.Id.Value) ? " · Reviewed" : "")
            };
            if (this.TryFindResource("CuiTextSoftBrush", out var detailMuted) && detailMuted is Avalonia.Media.IBrush detailBrush)
                readerDetail.Foreground = detailBrush;
            _organisationHost.AddChild(readerDetail);
            if (sequence.Length >= 2)
            {
                // Spec s6.B.a.iv.10: Compare opens two independently selected
                // A and B panes without advancing the main reading position.
                // Each pane shows its source identity and its own Previous/Next
                // view controls; the labelled panes stack in the host, so at
                // narrow widths the A/B labels replace side-by-side panes
                // while each retained position is kept.
                var compareToggle = new Button
                {
                    Name = "files-stash-compare",
                    Content = _stashCompareOpen ? "Close compare" : "Compare A/B",
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
                };
                compareToggle.Click += (_, _) =>
                {
                    if (!OriginalAlive() || !ReferenceEquals(_page, page)) return;
                    _stashCompareOpen = !_stashCompareOpen;
                    if (_stashCompareOpen)
                    {
                        _stashCompareA = currentIndex;
                        _stashCompareB = (currentIndex + 1) % sequence.Length;
                    }
                    Changed();
                };
                _organisationHost.AddChild(compareToggle);
                if (_stashCompareOpen)
                {
                    _stashCompareA = Math.Clamp(_stashCompareA, 0, sequence.Length - 1);
                    _stashCompareB = Math.Clamp(_stashCompareB, 0, sequence.Length - 1);
                    void AddComparePane(string label, int index, Action<int> setIndex)
                    {
                        var paneItem = sequence[index];
                        _organisationHost.AddChild(new TextBlock
                        {
                            Text = $"Pane {label} · {index + 1} of {sequence.Length}: {paneItem.Name}",
                            FontWeight = FontWeight.SemiBold
                        });
                        var paneDetail = new TextBlock
                        {
                            Text = $"Type: {KindLabel(paneItem)} · Modified: {paneItem.ModifiedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture)}"
                                + (reviewedIds.Contains(paneItem.Id.Value) ? " · Reviewed" : "")
                        };
                        if (this.TryFindResource("CuiTextSoftBrush", out var paneMuted) && paneMuted is Avalonia.Media.IBrush paneBrush)
                            paneDetail.Foreground = paneBrush;
                        _organisationHost.AddChild(paneDetail);
                        var previous = new Button
                        {
                            Name = $"files-stash-compare-{label.ToLowerInvariant()}-previous",
                            Content = $"Previous in {label}",
                            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                            IsEnabled = index > 0
                        };
                        previous.Click += (_, _) =>
                        {
                            if (!OriginalAlive() || !ReferenceEquals(_page, page)) return;
                            setIndex(Math.Max(0, index - 1));
                            Changed();
                        };
                        var next = new Button
                        {
                            Name = $"files-stash-compare-{label.ToLowerInvariant()}-next",
                            Content = $"Next in {label}",
                            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                            IsEnabled = index < sequence.Length - 1
                        };
                        next.Click += (_, _) =>
                        {
                            if (!OriginalAlive() || !ReferenceEquals(_page, page)) return;
                            setIndex(Math.Min(sequence.Length - 1, index + 1));
                            Changed();
                        };
                        _organisationHost.AddChild(previous);
                        _organisationHost.AddChild(next);
                    }
                    AddComparePane("A", _stashCompareA, value => _stashCompareA = value);
                    AddComparePane("B", _stashCompareB, value => _stashCompareB = value);
                }
            }
            _organisationHost.AddChild(new TextBlock { Text = $"Sequence · {sequence.Length}", FontWeight = FontWeight.SemiBold });
            foreach (var item in sequence)
            {
                AddOrganisationItemButton(_organisationHost, item, page);
                if (!reviewedIds.Contains(item.Id.Value)) continue;
                var reviewedText = new TextBlock { Text = "Reviewed" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    reviewedText.Foreground = brush;
                _organisationHost.AddChild(reviewedText);
            }
            return;
        }
        // Spec s6.B.a.iv.8:
        // Catalogue presents entries as a configurable list of typed fields.
        // The configured fields (summary above) are rendered per entry from the
        // retained item metadata; the entry button already carries the Name
        // field, so the remaining fields form one muted line per entry. A
        // configured field with no metadata source is shown as not available
        // rather than given an invented value.
        if (organisation.Type == FilesOrganisation.CatalogueType)
        {
            var fieldDefinitions = FilesNativeBrowserService.CatalogueFieldDefinitions(organisation);
            var plainLocalFields = FilesNativeBrowserService.CataloguePlainFieldDisplays(organisation);
            var localValues = FilesNativeBrowserService.CatalogueLocalValues(organisation);
            _organisationHost.AddChild(new TextBlock { Text = $"Entries · {page.Items.Count}", FontWeight = FontWeight.SemiBold });
            if (page.Items.Count == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                _organisationHost.AddChild(empty);
                return;
            }
            foreach (var item in page.Items)
            {
                AddOrganisationItemButton(_organisationHost, item, page);
                var segments = new List<string>();
                foreach (var field in fieldDefinitions)
                {
                    // The label is the field's display name; the value comes
                    // from its mapped source property. The default Name field
                    // is carried by the entry button itself and not repeated.
                    string? value = field.Source.ToLowerInvariant() switch
                    {
                        "name" => field.Display.Equals("Name", StringComparison.OrdinalIgnoreCase) ? null : item.Name,
                        "type" => KindLabel(item),
                        "modified" => item.ModifiedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture),
                        "created" => item.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture),
                        "size" => item.SizeBytes is { } size
                            ? $"{size.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} bytes"
                            : "Not reported",
                        "availability" => AvailabilityLabel(item.Availability),
                        _ => plainLocalFields.Any(display =>
                                     display.Equals(field.Display, StringComparison.OrdinalIgnoreCase))
                            && localValues.TryGetValue(
                                $"{item.Id.Value.ToString("D")}|{field.Display.ToLowerInvariant()}", out var localValue)
                            ? localValue
                            : "Not available"
                    };
                    if (value is not null) segments.Add($"{field.Display}: {value}");
                }
                if (segments.Count == 0) continue;
                var line = new TextBlock { Text = string.Join(" · ", segments) };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    line.Foreground = brush;
                _organisationHost.AddChild(line);
            }
            return;
        }
        // Spec s6.B.a.iv.4: Smart shows its saved source locations (summary
        // above) and All/Any query rules above the results, and every result
        // explains why it matches. Rules are name terms evaluated against the
        // retained page items: All requires every term, Any requires one. A
        // pinned non-match stays listed and is labelled as pinned; an unpinned
        // non-match is labelled as not matching rather than hidden.
        if (organisation.Type == FilesOrganisation.SmartType)
        {
            var mode = FilesNativeBrowserService.SmartModeOf(organisation);
            var terms = FilesNativeBrowserService.SmartRuleTerms(organisation);
            var pins = FilesNativeBrowserService.SmartPinIds(organisation);
            _organisationHost.AddChild(new TextBlock { Text = $"Mode: {mode}", FontWeight = FontWeight.SemiBold });
            var rulesText = new TextBlock
            {
                Text = terms.Length == 0 ? "No rules yet" : $"Rules ({mode}): {string.Join(", ", terms)}"
            };
            if (this.TryFindResource("CuiTextSoftBrush", out var rulesMuted) && rulesMuted is Avalonia.Media.IBrush rulesBrush)
                rulesText.Foreground = rulesBrush;
            _organisationHost.AddChild(rulesText);
            _organisationHost.AddChild(new TextBlock { Text = $"Results · {page.Items.Count}", FontWeight = FontWeight.SemiBold });
            if (page.Items.Count == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                _organisationHost.AddChild(empty);
                return;
            }
            foreach (var item in page.Items)
            {
                AddOrganisationItemButton(_organisationHost, item, page);
                var matched = terms.Where(term =>
                    item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
                var matches = terms.Length == 0
                    || (mode == "Any" ? matched.Length > 0 : matched.Length == terms.Length);
                var pinned = pins.Contains(item.Id.Value.ToString("D"));
                string reason;
                if (!matches) reason = pinned ? "Pinned · does not match the rules" : "Does not match the rules";
                else if (terms.Length == 0) reason = pinned ? "Pinned · Matches · no rules" : "Matches · no rules";
                else
                {
                    var cited = mode == "Any" ? matched : terms;
                    reason = "Matches: " + string.Join(mode == "Any" ? " or " : " and ",
                        cited.Select(term => $"name contains '{term}'"));
                    if (pinned) reason = $"Pinned · {reason}";
                }
                var reasonText = new TextBlock { Text = reason };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    reasonText.Foreground = brush;
                _organisationHost.AddChild(reasonText);
            }
            return;
        }
        // Spec s6.B.a.iv.5: Timeline arranges appearances by the selected date
        // source instead of by section. Created/Modified read the item's own
        // timestamps; Assigned and Deadline read the local dates saved on
        // the organisation (all-day local dates, shown as such); appearances
        // without the selected source's date stay reachable in the Undated
        // tray rather than acquiring an invented date. Dates are grouped by local day and each appearance
        // shows its full local time with its UTC offset, keeping timezone
        // semantics visible.
        if (organisation.Type == FilesOrganisation.TimelineType)
        {
            var dateSource = FilesNativeBrowserService.TimelineDateSourceOf(organisation);
            var assignedDates = FilesNativeBrowserService.TimelineAssignedDates(organisation);
            var deadlineDates = FilesNativeBrowserService.TimelineDeadlineDates(organisation);
            DateTimeOffset AssignedOffset(DateOnly date)
            {
                var local = date.ToDateTime(TimeOnly.MinValue);
                return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
                    TimeZoneInfo.Local.GetUtcOffset(local));
            }
            DateTimeOffset? DateFor(HostedItemMetadata item) => dateSource switch
            {
                "Modified" => item.ModifiedAt == default ? null : item.ModifiedAt,
                "Created" => item.CreatedAt == default ? null : item.CreatedAt,
                "Assigned" => assignedDates.TryGetValue(item.Id.Value.ToString("D"), out var assignedDate)
                    ? AssignedOffset(assignedDate) : null,
                "Deadline" => deadlineDates.TryGetValue(item.Id.Value.ToString("D"), out var deadlineDate)
                    ? AssignedOffset(deadlineDate) : null,
                _ => null
            };
            var dated = page.Items
                .Select(item => (Item: item, Date: DateFor(item)))
                .Where(entry => entry.Date is not null)
                .OrderBy(entry => entry.Date!.Value)
                .ThenBy(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var undated = page.Items.Where(item => DateFor(item) is null)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (dated.Length == 0 && undated.Length == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                _organisationHost.AddChild(empty);
                return;
            }
            foreach (var group in dated.GroupBy(entry => entry.Date!.Value.ToLocalTime().Date))
            {
                _organisationHost.AddChild(new TextBlock
                {
                    Text = $"{group.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} · {group.Count()}",
                    FontWeight = FontWeight.SemiBold
                });
                foreach (var entry in group)
                {
                    AddOrganisationItemButton(_organisationHost, entry.Item, page);
                    var dateText = new TextBlock
                    {
                        // Assigned dates are all-day local placements, so their
                        // semantics stay visible instead of a midnight time.
                        Text = dateSource is "Assigned" or "Deadline"
                            ? entry.Date!.Value.ToLocalTime()
                                .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " · all-day local"
                            : entry.Date!.Value.ToLocalTime()
                                .ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture)
                    };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        dateText.Foreground = brush;
                    _organisationHost.AddChild(dateText);
                }
            }
            if (undated.Length > 0)
            {
                _organisationHost.AddChild(new TextBlock
                {
                    Text = $"Undated · {undated.Length}",
                    FontWeight = FontWeight.SemiBold
                });
                foreach (var item in undated)
                {
                    AddOrganisationItemButton(_organisationHost, item, page);
                    var dateText = new TextBlock { Text = $"No {dateSource.ToLowerInvariant()} date" };
                    if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                        dateText.Foreground = brush;
                    _organisationHost.AddChild(dateText);
                }
            }
            return;
        }
        // Spec s6.B.a.iv.6: Pipeline stages display as columns (one per stage,
        // wrapping when the viewport cannot fit them side by side). Other types
        // keep the vertical section list.
        var isPipeline = organisation.Type == FilesOrganisation.PipelineType;
        CuiContainerControl? pipelineColumns = null;
        if (isPipeline)
        {
            pipelineColumns = new CuiContainerControl("Wrap");
            pipelineColumns.SetCellGap(16);
            _organisationHost.AddChild(pipelineColumns);
        }
        foreach (var section in organisation.Sections.OrderBy(section => section.Order))
        {
            CuiContainerControl target;
            if (isPipeline)
            {
                target = new CuiContainerControl("Vertical Stack") { Width = 220 };
                target.SetCellGap(4);
                pipelineColumns!.AddChild(target);
            }
            else target = _organisationHost;
            var items = page.Items.Where(item =>
                (page.ItemSections is not null &&
                    page.ItemSections.TryGetValue(item.Id.Value.ToString("D"), out var placed)
                    ? placed : organisation.SectionNameForItem(item.Id.Value.ToString("D"))) == section.Name).ToArray();
            // Spec s6.B.a.iv.6: Pipeline stages display with item counts. The
            // count is the actual grouped item count on this page, never a
            // separately maintained tally that could drift from membership.
            var heading = isPipeline
                ? $"{section.Name} · {items.Length}"
                : section.Name;
            target.AddChild(new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold });
            if (items.Length == 0)
            {
                var empty = new TextBlock { Text = "No items yet" };
                if (this.TryFindResource("CuiTextSoftBrush", out var muted) && muted is Avalonia.Media.IBrush brush)
                    empty.Foreground = brush;
                target.AddChild(empty);
                continue;
            }
            foreach (var item in items) AddOrganisationItemButton(target, item, page);
        }
    }
    // One selectable appearance button for the specialised view. Selecting it
    // only changes the retained Files selection on the same issued page; it
    // never opens or mutates the item.
    private void AddOrganisationItemButton(CuiContainerControl target, HostedItemMetadata item, FilesNativeBrowserPage page)
    {
        var captured = item;
        var button = new Button
        {
            Name = "files-organisation-item",
            Content = item.Name,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
        };
        button.Click += (_, _) =>
        {
            if (!OriginalAlive() || !ReferenceEquals(_page, page) ||
                !page.Items.Any(candidate => ReferenceEquals(candidate, captured))) return;
            _items.SelectedItem = captured;
            Changed();
        };
        target.AddChild(button);
    }

    private (bool Grid, bool Wide, bool Stacked)? _publishedRowLayout;
    private readonly Dictionary<ListBoxItem, FileItemPaint> _fileItemPaint = [];

    private sealed record FileItemPaint(bool Selected, bool Grid, IDisposable Background, IDisposable Border) : IDisposable
    {
        public void Dispose() { Background.Dispose(); Border.Dispose(); }
    }

    private const string FileItemPresentationSource = "Files item presentation";

    private sealed class FileItemResourceBinding : IObserver<object?>, IDisposable
    {
        private readonly ListBoxItem _row;
        private readonly string _property;
        private readonly IDisposable _subscription;

        internal FileItemResourceBinding(ListBoxItem row, string property, string resource)
        {
            _row = row; _property = property;
            _subscription = row.GetResourceObservable(resource).Subscribe(this);
        }
        public void OnNext(object? value)
        {
            if (value is IBrush)
                CuiPropertyPresentation.Set(_row, _property, value, CuiPropertyLevel.Instance, FileItemPresentationSource);
            else
                CuiPropertyPresentation.Remove(_row, _property, CuiPropertyLevel.Instance, FileItemPresentationSource);
        }
        public void OnError(Exception error) => throw new InvalidOperationException("The Files item theme resource could not be observed.", error);
        public void OnCompleted() { }
        public void Dispose()
        {
            _subscription.Dispose();
            CuiPropertyPresentation.Remove(_row, _property, CuiPropertyLevel.Instance, FileItemPresentationSource);
        }
    }

    private bool AtRoot => !InDrive && _page is { ParentID: null, IsTrash: false };
    private bool WideSidebar => Bounds.Width > 520 && (_expandSidebar ?? Bounds.Width >= 850);
    private double RailWidth => WideSidebar ? Math.Min(220, Bounds.Width * .29) : 54;
    private double CommandsWidth => Bounds.Width - (Bounds.Width > 520 ? RailWidth : 0) - 24;
    private int TrailLength => Math.Clamp((int)((Bounds.Width - (Bounds.Width < 798 ? 572 : 710)) / 140), 0, 6);
    private static string ItemCount(int count) => count == 1 ? "1 item" : $"{count:N0} items";
    private bool HasCurrentSelection => OriginalAlive() && _page is { } page &&
        _items.SelectedItem is HostedItemMetadata row && page.Items.Any(item => ReferenceEquals(item, row));
    private HostedItemMetadata? SelectedPresentationItem => HasCurrentSelection ? (HostedItemMetadata)_items.SelectedItem! : null;
    // Keep the open desktop inspector in place across navigation. Changing the
    // grid width on the first tap would move the tile out from under a double tap.
    private bool DetailsShown => _detailsVisible && (HasCurrentSelection || SideBySideDetails && _page is not null);
    private bool SideBySideDetails => CommandsWidth >= 745;
    // The stacked Details pane scrolls internally; at compact heights the file list
    // keeps priority and the pane cannot exceed the available content area.
    private double StackedDetailsHeight => Math.Clamp(Bounds.Height * .36, 150, 260);
    private double ItemViewportWidth => Math.Max(180, _items.Bounds.Width > 0 ? _items.Bounds.Width - 20 :
        Bounds.Width - (Bounds.Width > 520 ? RailWidth : 0) - (SideBySideDetails && DetailsShown ? 250 : 0) - 64);
    private bool WideItemColumns => ItemViewportWidth >= 650;
    private bool StackedItemAvailability => ItemViewportWidth < 360;
    private string ListItemColumns => WideItemColumns ? "1fr 130 80 120" : StackedItemAvailability ? "1fr 0 0 0" : "1fr 0 0 115";

    private void InitializeFilesPresentation()
    {
        // One panel and one item template are retained across list/grid switches. The bounded
        // provider page remains the sole ItemsSource; no second selection projection exists.
        _items.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
        _items.SizeChanged += (_, change) => { if (change.WidthChanged) Changed(); };
        _items.ContainerClearing += (_, args) =>
        {
            if (args.Container is ListBoxItem row)
            {
                row.PropertyChanged -= OnFileItemPropertyChanged;
                if (_fileItemPaint.Remove(row, out var paint)) paint.Dispose();
            }
        };
    }

    private void PrepareFileItemContainer(ListBoxItem row)
    {
        // The shared primitive theme owns the presentation cascade. Declare the Files
        // container geometry there so its template cannot replace it with menu-row padding.
        CuiPropertyPresentation.Set(row, "Padding", new Thickness(0), CuiPropertyLevel.Instance, FileItemPresentationSource);
        CuiPropertyPresentation.Set(row, "HorizontalContentAlignment", HorizontalAlignment.Stretch, CuiPropertyLevel.Instance, FileItemPresentationSource);
        CuiPropertyPresentation.Set(row, "VerticalContentAlignment", VerticalAlignment.Stretch, CuiPropertyLevel.Instance, FileItemPresentationSource);
        row.PropertyChanged -= OnFileItemPropertyChanged;
        row.PropertyChanged += OnFileItemPropertyChanged;
        PaintFileItem(row);
    }

    private void OnFileItemPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ListBoxItem.IsSelectedProperty && sender is ListBoxItem row) PaintFileItem(row);
    }

    private void PaintFileItem(ListBoxItem row)
    {
        CuiPropertyPresentation.Set(row, "CornerRadius", new CornerRadius(_gridView ? 14 : 6), CuiPropertyLevel.Instance, FileItemPresentationSource);
        CuiPropertyPresentation.Set(row, "BorderWidth", new Thickness(0), CuiPropertyLevel.Instance, FileItemPresentationSource);
        if (_fileItemPaint.TryGetValue(row, out var previous) && previous.Selected == row.IsSelected && previous.Grid == _gridView) return;
        if (_fileItemPaint.Remove(row, out previous)) previous.Dispose();
        // Resources remain live through the original scene/theme scope. Instance paint
        // still yields to CUI's selected/focus/disabled overlays and contrast resources.
        var background = new FileItemResourceBinding(row, "Background",
            row.IsSelected ? "CuiSelectionBrush" : _gridView ? "CuiPanel2Brush" : "CuiTransparentBrush");
        var border = new FileItemResourceBinding(row, "BorderColor", row.IsSelected ? "CuiPrimaryBrush" : "CuiLineBrush");
        _fileItemPaint.Add(row, new(row.IsSelected, _gridView, background, border));
    }

    private void UpdateFilesPresentation()
    {
        if (!OriginalAlive()) return;
        RefreshOrganisationView();
        if (_items.ItemsPanelRoot is WrapPanel panel)
        {
            var width = ItemViewportWidth;
            var columns = _gridView ? Math.Clamp((int)Math.Floor((width + 12) / 154), 1, 12) : 1;
            panel.ItemSpacing = _gridView ? 12 : 0;
            panel.LineSpacing = _gridView ? 12 : 0;
            panel.ItemWidth = Math.Max(1, (width - (columns - 1) * panel.ItemSpacing) / columns);
            panel.ItemHeight = _gridView ? 154 : double.NaN;
            foreach (var row in panel.Children.OfType<ListBoxItem>()) PaintFileItem(row);
        }
        var layout = (_gridView, WideItemColumns, StackedItemAvailability);
        if (_publishedRowLayout == layout) return;
        _publishedRowLayout = layout;
        foreach (var row in _detailsRowLoaders.ToArray())
        {
            ApplyFileRowPresentation(row.Value);
            row.Key.RefreshBindings();
            RequireOriginalAlive(CancellationToken.None);
        }
    }

    private void RetireFileItemPresentation()
    {
        foreach (var row in _fileItemPaint.ToArray())
        {
            row.Key.PropertyChanged -= OnFileItemPropertyChanged;
            row.Value.Dispose();
            _fileItemPaint.Remove(row.Key);
        }
    }

    private void ApplyFileRowPresentation(CuiViewModel values)
    {
        values.Set("Columns", _gridView ? "1fr" : ListItemColumns);
        values.Set("Rows", _gridView || StackedItemAvailability ? "Auto Auto" : "Auto");
        values.Set("RowPadding", _gridView ? "12 10" : "14 9");
        values.Set("NameFontSize", 13);
        values.Set("AvailabilityFontSize", _gridView ? 11 : 12);
        values.Set("RowMinimumHeight", _gridView ? 150 : 44);
        values.Set("NameLines", _gridView ? 2 : 1);
        values.Set("NameColumns", _gridView ? "1fr" : "Auto 1fr");
        values.Set("NameRows", _gridView ? "70 Auto" : "Auto");
        values.Set("NameRow", _gridView ? 1 : 0);
        values.Set("NameColumn", _gridView ? 0 : 1);
        values.Set("NameAlignment", _gridView ? "Center" : "Left");
        values.Set("NameTextAlignment", _gridView ? "Center" : "Left");
        values.Set("ArtworkSize", _gridView ? 62 : 23);
        values.Set("ShowMetadata", !_gridView && WideItemColumns);
        values.Set("AvailabilityRow", _gridView || StackedItemAvailability ? 1 : 0);
        values.Set("AvailabilityColumn", _gridView || StackedItemAvailability ? 0 : 3);
        values.Set("AvailabilityAlignment", _gridView ? "Center" : "Left");
    }

    private static bool IsPresentationCommand(string command) => IsNewKindCommand(command) || command is
        "9to1.Files.New" or
        "9to1.Files.View.List" or "9to1.Files.View.Grid" or "9to1.Files.Details.Toggle" or
        "9to1.Files.Name.Show" or "9to1.Files.Name.Cancel" or "9to1.Files.Name.Rename" or
        "9to1.Files.ItemActions" or "9to1.Files.Locations" or "9to1.Files.Sidebar" or "9to1.Files.Providers" or
        "9to1.Files.OrganisationTab.Specialised" or "9to1.Files.OrganisationTab.Contents" or
        "9to1.Files.StashPrevious" or "9to1.Files.StashNext" or
        "9to1.Files.SheetZoomIn" or "9to1.Files.SheetZoomOut";

    private bool PresentationActionAvailable(string command) => Available && (command switch
    {
        "9to1.Files.View.List" or "9to1.Files.View.Grid" => _page is not null,
        "9to1.Files.Details.Toggle" => HasCurrentSelection || SideBySideDetails && _page is not null,
        _ when IsNewKindCommand(command) => (!InDrive || command == "9to1.Files.New.Folder") &&
            PresentationActionAvailable("9to1.Files.Name.Show"),
        "9to1.Files.New" or "9to1.Files.Name.Show" => _localRenameDraft is null && _pendingMutation is null && _page is { IsTrash: false } &&
            (InDrive ? DrivePageGrantCurrent && _driveRenameDraft is null : _page is { PageKind: "Folder", ParentID: not null } && _browser.HasNativeMutationOwner),
        "9to1.Files.Name.Cancel" => _pendingMutation is null,
        "9to1.Files.Name.Rename" => InDrive
            ? DrivePageGrantCurrent && _pendingMutation is null && _page is { IsTrash: false } && HasCurrentSelection &&
                (_driveRenameDraft is null && string.IsNullOrWhiteSpace(_editName.Text) || ReferenceEquals(_driveRenameDraft, SelectedPresentationItem))
            : CanBeginLocalRename(),
        "9to1.Files.Sidebar" => Bounds.Width > 520,
        "9to1.Files.ItemActions" => _page is not null && (HasCurrentSelection || HasDisplayedCut),
        "9to1.Files.Locations" or "9to1.Files.Providers" => _page is not null,
        "9to1.Files.OrganisationTab.Specialised" or "9to1.Files.OrganisationTab.Contents" =>
            _page?.Organisation is not null && _pendingMutation is null,
        "9to1.Files.StashPrevious" => CanMoveStashReader(previous: true),
        "9to1.Files.StashNext" => CanMoveStashReader(previous: false),
        "9to1.Files.SheetZoomIn" => CanZoomSheet(inward: true),
        "9to1.Files.SheetZoomOut" => CanZoomSheet(inward: false),
        _ => false
    });

    private Task InvokePresentationAsync(string command, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireOriginalAlive(token);
        if (!PresentationActionAvailable(command)) return Task.CompletedTask;
        switch (command)
        {
            case "9to1.Files.View.List": _gridView = false; break;
            case "9to1.Files.View.Grid": _gridView = true; break;
            case "9to1.Files.Details.Toggle": _detailsVisible = !_detailsVisible; break;
            case "9to1.Files.New": OpenOwnedMenu("files-new"); return Task.CompletedTask;
            case "9to1.Files.Name.Show":
            case var _ when IsNewKindCommand(command):
                _newKind = command == "9to1.Files.Name.Show" ? "Folder" : command["9to1.Files.New.".Length..];
                _nameEditorVisible = true;
                _nameWarning = null;
                _status = _page is { } page ? ItemCount(page.Items.Count) : "";
                break;
            case "9to1.Files.Name.Rename":
                _nameEditorVisible = true;
                if (InDrive && SelectedPresentationItem is { } driveItem)
                {
                    // Only prepare the displayed draft here. The retained Rename control
                    // still dispatches through the existing Drive operation owner.
                    if (_driveRenameDraft is null) _editName.Text = driveItem.Name;
                    _driveRenameDraft = driveItem;
                    _editName.SelectAll();
                    _status = "Enter a new name, then choose Rename to update this Google Drive item.";
                }
                else BeginLocalRename();
                break;
            case "9to1.Files.Name.Cancel":
                _localRenameDraft = null; _driveRenameDraft = null; _editName.Text = ""; _nameEditorVisible = false;
                _status = "Name draft discarded. No file was changed."; break;
            case "9to1.Files.Sidebar": _expandSidebar = !WideSidebar; break;
            case "9to1.Files.Providers": OpenOwnedMenu("files-providers-menu"); break;
            case "9to1.Files.ItemActions":
                OpenOwnedMenu("files-item-actions"); break;
            case "9to1.Files.Locations":
                OpenOwnedMenu("files-compact-locations"); break;
            case "9to1.Files.OrganisationTab.Specialised":
                _organisationTab = "Specialised"; _organisationTabPage = _page; break;
            case "9to1.Files.OrganisationTab.Contents":
                _organisationTab = "Contents"; _organisationTabPage = _page; break;
            // Spec s6.B.a.iv.9: the item navigator moves the retained selection
            // along the Stash sequence; the reader heading follows it.
            case "9to1.Files.StashPrevious": MoveStashReader(-1); break;
            case "9to1.Files.StashNext": MoveStashReader(1); break;
            // Spec s6.B.a.v.1: readable zoom controls change only the Sheet
            // appearance block width for this session.
            case "9to1.Files.SheetZoomIn": _sheetZoomIndex++; break;
            case "9to1.Files.SheetZoomOut": _sheetZoomIndex--; break;

        }
        Changed();
        RequireOriginalAlive(token);
        if (command == "9to1.Files.Name.Show" || IsNewKindCommand(command) ||
            command == "9to1.Files.Name.Rename" && InDrive) FocusNameEditor();
        return Task.CompletedTask;
    }

    // Owned ContextMenus open on context request (right-click) by default; these
    // command-bar buttons are left-click actions, so open the exact owned menu
    // programmatically (same pattern as Home Apps filters).
    private void OpenOwnedMenu(string buttonName)
    {
        var button = this.GetVisualDescendants().OfType<Button>().FirstOrDefault(item => item.Name == buttonName);
        if (button?.ContextMenu is not { } menu || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) return;
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        button.Focus(NavigationMethod.Tab);
        menu.Open(button);
    }

    private bool TryGetPresentationValue(string path, out object? value)
    {
        var selected = SelectedPresentationItem;
        value = path switch
        {
            "NavigationColumns" => Bounds.Width < 670 ? "Auto 1fr" : Bounds.Width < 980 ? "Auto 1fr 206" : "Auto 1fr 278",
            "FolderSearchWidth" => CommandsWidth < 485 ? 142 : 196,
            "SearchMargin" => Bounds.Width < 670 ? "0 7 0 0" : "10 0 0 0",
            "CanBrowseLocal" => IsActionAvailable("9to1.Files.Recent") == true,
            "SearchRow" => Bounds.Width < 670 ? 1 : 0,
            "SearchColumn" => Bounds.Width < 670 ? 0 : 2,
            "SearchColumnSpan" => Bounds.Width < 670 ? 2 : 1,
            "CompactLayout" => !WideSidebar,
            "SidebarVisible" => Bounds.Width > 520,
            "SidebarWidth" => RailWidth,
            "WideSidebar" => WideSidebar,
            "SidebarToggleLabel" => WideSidebar ? "Collapse sidebar" : "Expand sidebar",
            "ShowEditCommands" => _page?.IsTrash != true && CommandsWidth >= 732,
            "ShowNewLabel" => CommandsWidth >= 625,
            "ShowPreview" => _page?.IsTrash != true && CommandsWidth >= 527,
            "ShowPrimaryCommands" => _page?.IsTrash != true && CommandsWidth >= 457,
            "ShowViewControls" => CommandsWidth >= 385,
            "ShowSortControl" => CommandsWidth >= 322,
            "ShowRootName" => Bounds.Width >= 798,
            "NewHint" => AtRoot ? "Open a library to create a folder" : "New in this folder",
            "DeviceSelected" => AtRoot,
            "RecentSelected" => _page is { PageKind: "Recent" } && !InDrive,
            "FavouritesSelected" => _page is { PageKind: "Favourites" } && !InDrive,
            "TrashSelected" => _page is { IsTrash: true },
            "DriveSelected" => _page is { IsTrash: false } && InDrive,
            "SidebarButtonPadding" => WideSidebar ? "12 6" : "0",
            "SidebarButtonAlignment" => WideSidebar ? "Left" : "Center",
            "ShellColumns" => Bounds.Width > 520 ? (RailWidth + 6).ToString(System.Globalization.CultureInfo.InvariantCulture) + " 1fr" : "1fr",
            "BodyColumns" => "1fr" + (SideBySideDetails && DetailsShown ? " 250" : ""),
            "ListMargin" => _gridView ? "10 8 10 8" : "10 4 10 8",
            // A definite compact detail row gives its retained inner scroller a finite
            // viewport, while reserving the remaining height for the original file list.
            "BodyRows" => SideBySideDetails ? "1fr" : "1fr " +
                (DetailsShown ? StackedDetailsHeight : 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "MainColumn" => Bounds.Width > 520 ? 1 : 0,
            "DetailsColumn" => SideBySideDetails ? 1 : 0,
            "DetailsRow" => SideBySideDetails ? 0 : 1,
            "DetailsWidth" => SideBySideDetails ? 250d : double.NaN,
            "DetailsMaxHeight" => SideBySideDetails ? Math.Max(200, Bounds.Height) : StackedDetailsHeight,
            "DetailsPadding" => SideBySideDetails ? 22 : 12,
            "DetailsGap" => SideBySideDetails ? 12 : 6,
            "HasSelection" => HasCurrentSelection,
            "CanUseItemActions" => PresentationActionAvailable("9to1.Files.ItemActions"),
            "DetailsShown" => DetailsShown,
            "ListView" => !_gridView,
            "GridView" => _gridView,
            "ShowOrganisationTabs" => _page?.Organisation is not null,
            "OrganisationTabLabel" => _page?.Organisation?.Type ?? "",
            "OrganisationSpecialisedSelected" => OrganisationSpecialisedSelected,
            "OrganisationContentsSelected" => _page?.Organisation is not null && !OrganisationSpecialisedSelected,
            "CanSwitchOrganisationTab" => PresentationActionAvailable("9to1.Files.OrganisationTab.Contents"),
            "ContentsVisible" => ContentsVisible,
            "ListHeaderVisible" => ContentsVisible && !_gridView,
            "OrganisationSpecialisedVisible" => OrganisationSpecialisedVisible,
            "ShowAddStage" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.PipelineType,
            "ShowAddRow" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.MatrixType,
            "ShowRenameSection" => OrganisationSpecialisedVisible
                && (_page?.Organisation?.Type == FilesOrganisation.ProjectType
                    || _page?.Organisation?.Type == FilesOrganisation.MatrixType),
            "CanRenameOrganisationSection" => IsActionAvailable("9to1.Files.RenameOrganisationSection") == true,
            "CanRemoveOrganisationSection" => IsActionAvailable("9to1.Files.RemoveOrganisationSection") == true,
            "ShowProjectSort" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.ProjectType,
            "CanSortSectionByName" => IsActionAvailable("9to1.Files.SortOrganisationSectionByName") == true,
            "CanSortSectionByModified" => IsActionAvailable("9to1.Files.SortOrganisationSectionByModified") == true,
            "CanAddMatrixColumn" => IsActionAvailable("9to1.Files.AddMatrixColumn") == true,
            "CanAssignMatrixColumn" => IsActionAvailable("9to1.Files.AssignMatrixColumn") == true,
            "CanRemoveMatrixColumn" => IsActionAvailable("9to1.Files.RemoveMatrixColumn") == true,
            "CanAddOrganisationStage" => IsActionAvailable("9to1.Files.AddOrganisationSection") == true,
            "ShowMoveStage" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.PipelineType,
            "CanMoveOrganisationItem" => IsActionAvailable("9to1.Files.MoveOrganisationItem") == true,
            "ShowSmartControls" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.SmartType,
            "ShowTreeControls" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.TreeType,
            "CanConnectTreeItem" => IsActionAvailable("9to1.Files.ConnectTreeItem") == true,
            "CanDisconnectTreeItem" => IsActionAvailable("9to1.Files.DisconnectTreeItem") == true,
            "CanAddSmartRule" => IsActionAvailable("9to1.Files.AddSmartRule") == true,
            "CanRemoveSmartRule" => IsActionAvailable("9to1.Files.RemoveSmartRule") == true,
            "CanSetSmartMode" => IsActionAvailable("9to1.Files.SetSmartMode") == true,
            "ShowCatalogueControls" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.CatalogueType,
            "CanAddCatalogueField" => IsActionAvailable("9to1.Files.AddCatalogueField") == true,
            "CanSetCatalogueLocalValue" => IsActionAvailable("9to1.Files.SetCatalogueLocalValue") == true,
            "ShowTimelineControls" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.TimelineType,
            "CanSetTimelineDateSource" => IsActionAvailable("9to1.Files.SetTimelineDateSource") == true,
            "CanSetTimelineAssignedDate" => IsActionAvailable("9to1.Files.SetTimelineAssignedDate") == true,
            "CanSetTimelineDeadlineDate" => IsActionAvailable("9to1.Files.SetTimelineDeadlineDate") == true,
            "CanPinSmartItem" => IsActionAvailable("9to1.Files.PinSmartItem") == true,
            "CanUnpinSmartItem" => IsActionAvailable("9to1.Files.UnpinSmartItem") == true,
            "ShowStashNavigator" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.StashType,
            "CanStashPrevious" => PresentationActionAvailable("9to1.Files.StashPrevious"),
            "CanStashNext" => PresentationActionAvailable("9to1.Files.StashNext"),
            "CanMoveStashEntryUp" => IsActionAvailable("9to1.Files.ReorderStashItemUp") == true,
            "CanMoveStashEntryDown" => IsActionAvailable("9to1.Files.ReorderStashItemDown") == true,
            "CanToggleStashReviewed" => IsActionAvailable("9to1.Files.StashToggleReviewed") == true,
            "StashReviewedToggleLabel" => SelectedPresentationItem is { } reviewedItem
                && (_page?.ReviewedItemIds?.Contains(reviewedItem.Id.Value) ?? false)
                ? "Mark unreviewed" : "Mark reviewed",
            "ShowSheetControls" => OrganisationSpecialisedVisible && _page?.Organisation?.Type == FilesOrganisation.SheetType,
            "CanSheetZoomIn" => PresentationActionAvailable("9to1.Files.SheetZoomIn"),
            "CanSheetZoomOut" => PresentationActionAvailable("9to1.Files.SheetZoomOut"),
            "CanSetSheetOpeningPolicy" => IsActionAvailable("9to1.Files.SetSheetOpeningPolicy") == true,
            "CanRemoveSheetAppearance" => IsActionAvailable("9to1.Files.RemoveSheetAppearance") == true,

            "CanChangeView" => Available && _page is not null,
            "CanToggleDetails" => PresentationActionAvailable("9to1.Files.Details.Toggle"),
            "DetailsToggleLabel" => DetailsShown ? "Hide details" : "Details",
            "WideColumns" => WideItemColumns,
            "AvailabilityHeadingVisible" => !StackedItemAvailability,
            "ItemColumns" => ListItemColumns,
            "ItemCountLabel" => _page is { } page ? ItemCount(page.Items.Count) + (HasCurrentSelection ? " · 1 selected" : "") : "",
            "EmptyFolder" => ContentsVisible && !_busy && !_driveBusy && _page is { Items.Count: 0 },
            "EmptyTitle" => InDrive && !DrivePageGrantCurrent ? "Google Drive is unavailable"
                : InDrive && _driveIncomplete ? "Google Drive returned an incomplete listing"
                : InDrive && _driveNextPage is not null ? "More Drive items are available"
                : _query.Length > 0 ? "No matching items" : _page?.IsTrash == true ? "Trash is empty"
                : _page?.PageKind == "Recent" ? "No recent items" : _page?.PageKind == "Favourites" ? "No favourites yet"
                : "This folder is empty",
            "EmptyMessage" => InDrive && !DrivePageGrantCurrent ? "Retry Google Drive or choose a local folder."
                : InDrive && _driveIncomplete ? "Refresh Google Drive to check for remaining items."
                : InDrive && _driveNextPage is not null ? "Load more to continue browsing."
                : _page?.IsTrash == true && _query.Length == 0 ? "Items moved to Trash remain recoverable here."
                : _page?.PageKind == "Recent" && _query.Length == 0 ? "Recently changed files and folders will appear here."
                : _page?.PageKind == "Favourites" && _query.Length == 0 ? "Select an item and choose Add to favourites to pin it here."
                : _query.Length > 0
                ? "Try another name or clear the search to see this folder." : "Create a folder or open another location.",
            "UnavailableFolder" => ContentsVisible && !_busy && _initialized && _page is null,
            "AllowFolderTypes" => !InDrive && _localRenameDraft is null,
            "ShowCreateName" => _driveRenameDraft is null && _localRenameDraft is null,
            "ShowRenameName" => _driveRenameDraft is not null || _localRenameDraft is not null,
            "NameEditorVisible" => _nameEditorVisible || _localRenameDraft is not null || !string.IsNullOrWhiteSpace(_editName.Text),
            "CanShowNameEditor" => PresentationActionAvailable("9to1.Files.Name.Show"),
            "CanCancelName" => PresentationActionAvailable("9to1.Files.Name.Cancel"),
            "CanBeginRename" => PresentationActionAvailable("9to1.Files.Name.Rename"),
            "NameEditorHint" => _nameWarning ?? (InDrive ? _driveRenameDraft is { } draft
                ? ReferenceEquals(draft, selected) ? $"Rename ‘{draft.Name}’ in Google Drive." : $"Select ‘{draft.Name}’ again or cancel this rename."
                : $"New folder in {_page?.FolderTitle}."
                : _localRenameDraft is { } rename ? $"Rename ‘{rename.Item.Name}’"
                : _page?.ParentID is null ? "Open a folder to create a child folder. Configured app folders keep their registered names."
                : $"New {_newKind.ToLowerInvariant()} in {_page.FolderTitle}"),
            "CreateButtonLabel" => InDrive ? "Create folder" : "Create " + _newKind.ToLowerInvariant(),
            "CanCreateNamedItem" => IsActionAvailable(RequestedCreation),
            "CreateAccessibleName" => InDrive ? "Create a folder in Google Drive" : $"Create {_newKind.ToLowerInvariant()} in {_page?.FolderTitle}",
            "RenameAccessibleName" => InDrive ? "Rename the selected Google Drive item" : "Review renaming the selected item in Home",
            "TrashAccessibleName" => InDrive ? "Move the selected Google Drive item to recoverable Trash" : "Review moving the selected item to recoverable Trash in Home",
            "RestoreAccessibleName" => InDrive ? "Restore the selected item from Google Drive Trash" : "Review restoring the selected deleted item to its original folder in Home",
            "CutVisible" => HasDisplayedCut && _pendingMutation is null,
            "ReviewVisible" => _pendingMutation is not null && !_busy,
            "InTrash" => _page?.IsTrash == true,
            "InFolder" => _page?.IsTrash != true,
            "SelectedName" => selected?.Name ?? "Select an item",
            "ShowSelectionDetails" => selected is not null,
            "SelectedArtworkVisible" => selected is not null && SideBySideDetails && _textPreview is null,
            "OfferOpenSelection" => selected is not null && (_textPreview is null || !CanOpenTextSelection),
            "SelectedSummaryColumns" => SideBySideDetails ? "1fr" : "1fr Auto",
            "SelectedOpenColumn" => SideBySideDetails ? 0 : 1,
            "SelectedOpenRow" => SideBySideDetails ? 1 : 0,
            "SelectedKind" => selected is null ? "File information will appear here." : KindLabel(selected),
            "SelectedFolder" => selected?.Kind == HostedItemKind.Folder,
            "SelectedFile" => selected is not null && selected.Kind != HostedItemKind.Folder,
            "SelectedIcon" => selected is null ? "icon:file" : FileArtwork(selected),
            "SelectedAvailability" => selected is null ? "" : AvailabilityLabel(selected.Availability),
            "SelectedLocation" => selected is null ? "" : _page!.FolderTitle,
            "SelectedOpenLabel" => selected?.Kind == HostedItemKind.Folder ? "Open folder"
                : InDrive && selected is not null ? RequiresGoogleDrive(selected) ? "Open" : "Download and open"
                : selected is not null && FilesNativeBrowserService.IsBoardDocumentCandidate(selected) ? "Open in Boards"
                : selected is not null && SelectedArtifact(selected) is { } target ? $"Open in {_artifacts!.OwnerName(target)}"
                : CanOpenTextSelection ? "Preview text" : CanOpenSelection ? "Inspect package" : "Open",
            "SelectedOpenUnavailable" => selected is not null && (_page!.IsTrash || (InDrive ? RequiresGoogleDrive(selected) : !CanOpenSelection)),
            "SelectedOpenReason" => _page?.IsTrash == true ? "Restore this item to its original folder before opening it."
                : InDrive && selected is not null && RequiresGoogleDrive(selected)
                    ? selected.ContentType == "application/vnd.google-apps.shortcut"
                        ? "Open this shortcut in Google Drive to follow its target."
                        : "Export this document from Google Drive to open a copy here."
                : selected is not null && FilesNativeBrowserService.IsBoardDocumentCandidate(selected)
                    ? BoardOpenUnavailableReason
                    : selected?.Kind == HostedItemKind.File
                        ? "There’s no viewer for this file here yet."
                        : "This item can’t be opened here.",
            _ => null
        };
        return path is "FolderSearchWidth" or "SearchMargin" or "CanBrowseLocal" or "NavigationColumns" or "SearchRow" or "SearchColumn" or "SearchColumnSpan" or "CompactLayout" or
            "SidebarVisible" or "SidebarWidth" or "WideSidebar" or "SidebarToggleLabel" or "NewHint" or
            "ShowEditCommands" or "ShowNewLabel" or "ShowPreview" or "ShowPrimaryCommands" or "ShowViewControls" or "ShowSortControl" or "ShowRootName" or
            "DeviceSelected" or "RecentSelected" or "FavouritesSelected" or "TrashSelected" or "DriveSelected" or
            "SidebarButtonPadding" or "SidebarButtonAlignment" or "ShellColumns" or "BodyColumns" or "BodyRows" or "MainColumn" or "ListMargin" or
            "DetailsColumn" or "DetailsRow" or "DetailsWidth" or "DetailsMaxHeight" or "DetailsPadding" or "DetailsGap" or
            "HasSelection" or "DetailsShown" or "CanUseItemActions" or
            "ListView" or "GridView" or "CanChangeView" or "CanToggleDetails" or "DetailsToggleLabel" or "WideColumns" or "AvailabilityHeadingVisible" or
            "ShowOrganisationTabs" or "OrganisationTabLabel" or "OrganisationSpecialisedSelected" or "OrganisationContentsSelected" or "CanSwitchOrganisationTab" or "ContentsVisible" or "ListHeaderVisible" or "OrganisationSpecialisedVisible" or "ShowAddStage" or "ShowAddRow" or "ShowRenameSection" or "CanRenameOrganisationSection" or "CanRemoveOrganisationSection" or "ShowProjectSort" or "CanSortSectionByName" or "CanSortSectionByModified" or "CanAddMatrixColumn" or "CanAssignMatrixColumn" or "CanRemoveMatrixColumn" or "CanAddOrganisationStage" or "ShowMoveStage" or "CanMoveOrganisationItem" or "ShowSmartControls" or "ShowTreeControls" or "CanConnectTreeItem" or "CanDisconnectTreeItem" or "CanAddSmartRule" or "CanRemoveSmartRule" or "CanSetSmartMode" or "ShowCatalogueControls" or "CanAddCatalogueField" or "CanSetCatalogueLocalValue" or "ShowTimelineControls" or "CanSetTimelineDateSource" or "CanSetTimelineAssignedDate" or "CanSetTimelineDeadlineDate" or "CanPinSmartItem" or "CanUnpinSmartItem" or "ShowStashNavigator" or "CanStashPrevious" or "CanStashNext" or "CanMoveStashEntryUp" or "CanMoveStashEntryDown" or "CanToggleStashReviewed" or "StashReviewedToggleLabel" or "ShowSheetControls" or "CanSheetZoomIn" or "CanSheetZoomOut" or "CanSetSheetOpeningPolicy" or "CanRemoveSheetAppearance" or
            "ItemColumns" or "ItemCountLabel" or "EmptyFolder" or "EmptyTitle" or "EmptyMessage" or "UnavailableFolder" or
            "AllowFolderTypes" or "ShowCreateName" or "ShowRenameName" or "NameEditorVisible" or "CanShowNameEditor" or "CanCancelName" or "CanBeginRename" or "NameEditorHint" or "ReviewVisible" or "CutVisible" or "InTrash" or "InFolder" or
            "CreateButtonLabel" or "CanCreateNamedItem" or "CreateAccessibleName" or "RenameAccessibleName" or "TrashAccessibleName" or "RestoreAccessibleName" or
            "SelectedName" or "ShowSelectionDetails" or "OfferOpenSelection" or "SelectedArtworkVisible" or "SelectedSummaryColumns" or "SelectedOpenColumn" or "SelectedOpenRow" or "SelectedKind" or "SelectedFolder" or "SelectedFile" or "SelectedIcon" or "SelectedAvailability" or
            "SelectedLocation" or "SelectedOpenLabel" or "SelectedOpenUnavailable" or "SelectedOpenReason";
    }

    private string FileArtwork(HostedItemMetadata item)
    {
        if (item.Kind != HostedItemKind.Folder)
        {
            var extension = Path.GetExtension(item.Name).ToLowerInvariant();
            return extension switch
            {
                ".9to1board" => "files:document-boards",
                ".9to1c" => "files:document-canvas",
                ".9to1d" => "files:document-data",
                ".9to1p" => "files:document-present",
                ".9to1w" => "files:document-write",
                _ => "icon:" + ArtworkKey(extension)
            };
        }
        // A user's folder called "Boards" never acquires an app identity by name.
        var symbol = _page?.LibraryApps.GetValueOrDefault(item.Id) switch
        {
            "boards" => "boards", "canvas" => "pen", "games" => "gamepad", "media" => "play",
            "picture" => "image", "present" => "present", "sites" => "globe", "stacks" => "layers",
            "write" => "document", _ => ""
        };
        if (_page?.FolderColors.TryGetValue(item.Id.Value, out var color) == true)
            return "files:folder-color:" + color + ":" + symbol;
        return symbol.Length == 0 ? "files:folder" : "files:folder-" + symbol;
    }

    private static string ArtworkKey(string extension) => extension switch
    {
        ".ppt" or ".pptx" or ".odp" => "present",
        ".csv" or ".tsv" or ".xlsx" or ".ods" => "table",
        ".docx" or ".odt" or ".txt" or ".rtf" or ".md" or ".pdf" => "document",
        ".mp4" or ".webm" or ".mkv" or ".mov" => "file-video",
        ".mp3" or ".flac" or ".wav" or ".ogg" => "file-audio",
        ".png" or ".webp" or ".jpeg" or ".jpg" or ".gif" or ".svg" => "image",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bak" => "file-archive",
        ".html" or ".htm" or ".js" or ".json" or ".cs" or ".cui" or ".py" or ".xml" => "file-code",
        _ => "file"
    };

    private static string KindLabel(HostedItemMetadata item) => item.Kind == HostedItemKind.Folder ? "Folder" :
        Path.GetExtension(item.Name).ToLowerInvariant() switch
        {
            ".9to1c" => "Canvas drawing", ".9to1board" => "Board",
            ".9to1p" => "Presentation", ".9to1w" => "Write document", ".9to1d" => "Data workbook",
            ".bak" => "Backup", ".txt" => "Text document", ".md" => "Markdown document",
            { Length: > 1 } extension => extension[1..].ToUpperInvariant() + " file",
            _ => "File"
        };

    private static string FileSize(long? bytes) => bytes switch
    {
        null => "—",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GiB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):N1} MiB",
        >= 1L << 10 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes:N0} B"
    };

    private static string AvailabilityLabel(SyncAvailability value) => value switch
    {
        SyncAvailability.CloudOnly => "Cloud only",
        SyncAvailability.Hydrating => "Downloading",
        SyncAvailability.AvailableOffline => "Available offline",
        SyncAvailability.AlwaysAvailable => "On this device",
        SyncAvailability.LocalChanges => "Local changes",
        SyncAvailability.Uploading => "Uploading",
        SyncAvailability.Synced => "Synced",
        SyncAvailability.Conflict => "Sync conflict",
        SyncAvailability.Paused => "Sync paused",
        SyncAvailability.Error => "Sync error",
        _ => "Availability unknown"
    };
}
