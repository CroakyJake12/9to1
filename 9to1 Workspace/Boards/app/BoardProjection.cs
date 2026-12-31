// Lossless-by-merge projection between the contract rich model and the
// CUI editor working model. Reads project everything the editor supports;
// writes apply ONLY deltas versus the baseline, so contract-only state
// (multi-run styling, extra table cells, canvas, attachments, image/divider
// blocks, ink strokes) survives editor round-trips untouched.

using CakeOS.Apps.Boards.Contract;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CakeOS.Apps.Boards.App;

internal static class Projector
{
    public static void Project(HavenRichNotes rich, RichBoardDocument view)
    {
        ArgumentNullException.ThrowIfNull(rich);
        ArgumentNullException.ThrowIfNull(view);
        view.Title = rich.Title;
        view.IconKey = rich.IconKey;
        view.IconColor = rich.IconColor;
        view.IconEmoji = rich.IconEmoji;
        view.RecentIconEmoji = rich.RecentIconEmoji.ToList();
        // Group roots only, with the counts the owner was shown when the action was taken. A section that has
        // since gone away is labelled honestly rather than dropped, because the page is still recoverable
        // content the owner may want to find.
        view.Trash = rich.Trash.Where(entry => entry.IsGroupRoot).Select(entry => new RichBoardTrashEntry
        {
            PageId = entry.Page.Id,
            GroupId = entry.GroupId,
            Title = string.IsNullOrWhiteSpace(entry.Page.Title) ? "Untitled page" : entry.Page.Title.Trim(),
            IconKey = entry.Page.IconKey,
            IconEmoji = entry.Page.IconEmoji,
            SectionId = entry.SectionId,
            SectionTitle = rich.Sections.FirstOrDefault(section => section.Id == entry.SectionId)?.Title
                ?? "(section no longer in this board)",
            SubtreePageCount = rich.Trash.Count(other => other.GroupId == entry.GroupId) - 1,
            BlockCount = rich.Trash.Where(other => other.GroupId == entry.GroupId)
                .Sum(other => other.Page.Blocks.Count),
            TrashedUtc = entry.TrashedUtc,
            // The store-backed path restores through the contract, so it does not need the retained pages here;
            // carrying them across the projection would only invite a second copy of the same subtree.
        }).OrderByDescending(entry => entry.TrashedUtc).ToList();
        view.Sections = rich.Sections.Select(s => new RichBoardSection
        {
            Id = s.Id,
            Title = s.Title,
            IconKey = s.IconKey,
            IconColor = s.IconColor,
            IconEmoji = s.IconEmoji,
            GeneratedIcon = s.GeneratedIcon is null ? null : HavenRichSectionIconGeometry.Copy(s.GeneratedIcon),
            Pages = s.Pages.Select(page => ProjectPage(rich, page)).ToList()
        }).ToList();
    }

    private static RichBoardPage ProjectPage(HavenRichNotes notes, HavenRichPage page) => new()
    {
        Id = page.Id,
        ParentPageId = page.ParentPageId,
        TabberOwnerBlockId = page.TabberOwnerBlockId,
        Title = page.Title,
        IconKey = page.IconKey,
        IconColor = page.IconColor,
        IconEmoji = page.IconEmoji,
        PageType = page.PageType,
        EmbeddedArtifact = page.EmbeddedArtifact,
        IsCanvasLocked = page.IsCanvasLocked,
        SnapToGrid = page.SnapToGrid,
        LayoutMode = page.LayoutMode,
        InkPanX = page.InkView?.PanX ?? 0,
        InkPanY = page.InkView?.PanY ?? 0,
        InkZoom = page.InkView?.Zoom ?? 1,
        Blocks = ProjectBlocks(notes, page)
    };

    private static List<RichBoardBlock> ProjectBlocks(HavenRichNotes notes, HavenRichPage page)
    {
        var blocks = new List<RichBoardBlock>();
        foreach (var block in page.Blocks)
        {
            var firstProjectedBlock = blocks.Count;
            switch (block.Kind)
            {
                case HavenRichBlockKind.Paragraph:
                case HavenRichBlockKind.Heading:
                    blocks.Add(new RichBoardBlock
                    {
                        Id = block.Id,
                        Kind = block.Kind == HavenRichBlockKind.Heading ? "heading" : "paragraph",
                        Text = block.PlainText,
                        Runs = BoardTextRanges.Copy(block.Runs),
                        StyleId = block.StyleId,
                        Bold = AllStyled(block, r => r.Bold),
                        Italic = AllStyled(block, r => r.Italic),
                        Underline = AllStyled(block, r => r.Underline),
                        Strike = AllStyled(block, r => r.StrikeThrough),
                        Baseline = CommonBaseline(block),
                        FontFamily = CommonText(block, r => r.FontFamily),
                        FontSize = CommonFontSize(block),
                        Foreground = CommonText(block, r => r.Foreground),
                        Background = CommonText(block, r => r.Background),
                        Alignment = block.Alignment.ToString().ToLowerInvariant(),
                        LineSpacing = block.LineSpacing,
                        SpaceBefore = block.SpaceBefore,
                        SpaceAfter = block.SpaceAfter,
                        IndentLevel = block.IndentLevel,
                        AttachmentId = block.Attachment?.Id,
                        AttachmentName = block.Attachment?.DisplayName,
                        AttachmentSize = block.Attachment?.SizeBytes ?? 0
                    });
                    break;
                case HavenRichBlockKind.Checklist:
                case HavenRichBlockKind.BulletList:
                case HavenRichBlockKind.NumberedList:
                    // Each item becomes its own view block so the editor can treat a row as a
                    // block. The kind is preserved: a bulleted row must render as a bullet and a
                    // numbered row as a number, not as a checkbox.
                    foreach (var item in block.Items)
                        blocks.Add(new RichBoardBlock
                        {
                            Id = $"{block.Id}:{item.Id}",
                            Kind = block.Kind switch
                            {
                                HavenRichBlockKind.BulletList => "bulleted",
                                HavenRichBlockKind.NumberedList => "numbered",
                                _ => "checklist",
                            },
                            Text = item.Text,
                            StyleId = block.StyleId,
                            IsChecked = item.Checked,
                            Level = item.Level,
                            Bold = item.Bold,
                            Italic = item.Italic,
                            Underline = item.Underline,
                            Strike = item.StrikeThrough,
                            Baseline = item.Baseline.ToString().ToLowerInvariant(),
                            Foreground = item.Foreground,
                            FontFamily = item.FontFamily,
                            FontSize = item.FontSize,
                            Background = item.Background,
                            LineSpacing = item.LineSpacing > 0 ? item.LineSpacing : block.LineSpacing,
                            Alignment = block.Alignment.ToString().ToLowerInvariant(),
                            IndentLevel = block.IndentLevel,
                            // Parent paragraph spacing belongs outside the whole list.
                            SpaceBefore = ReferenceEquals(item, block.Items[0]) ? block.SpaceBefore : 0,
                            SpaceAfter = ReferenceEquals(item, block.Items[^1]) ? block.SpaceAfter : 0
                        });
                    break;
                case HavenRichBlockKind.Tabber when block.Tabber is not null:
                    blocks.Add(new RichBoardBlock { Id = block.Id, Kind = "tabber", Tabber =
                        new HavenTabber { SelectedPaneId = block.Tabber.SelectedPaneId, Panes = block.Tabber.Panes.ToList() } });
                    break;
                case HavenRichBlockKind.Database when block.Database is not null:
                    blocks.Add(new RichBoardBlock { Id = block.Id, Kind = "database", Database = block.Database });
                    break;
                case HavenRichBlockKind.Table when block.Table is not null:
                    blocks.Add(ProjectTable(notes, page, block));
                    break;
                case HavenRichBlockKind.Image when block.Image is not null:
                    blocks.Add(new RichBoardBlock
                    {
                        Id = block.Id,
                        Kind = "image",
                        Text = block.Image.DisplayName,
                        StyleId = block.StyleId,
                        Image = new RichImageView
                        {
                            DisplayName = block.Image.DisplayName,
                            MediaType = block.Image.MediaType,
                            SizeBytes = block.Image.SizeBytes,
                            DataBase64 = null,
                            Width = block.Image.Width,
                            Height = block.Image.Height,
                            KeepAspectRatio = block.Image.KeepAspectRatio,
                            RotationDegrees = block.Image.RotationDegrees,
                            CropLeft = block.Image.CropLeft,
                            CropTop = block.Image.CropTop,
                            CropRight = block.Image.CropRight,
                            CropBottom = block.Image.CropBottom,
                            FitMode = block.Image.FitMode,
                            Alignment = block.Image.Alignment.ToString().ToLowerInvariant(),
                            AltText = block.Image.AltText,
                            Caption = block.Image.Caption,
                            LinkUri = block.Image.LinkUri
                        },
                        AttachmentId = block.Attachment?.Id,
                        AttachmentName = block.Attachment?.DisplayName,
                        AttachmentSize = block.Attachment?.SizeBytes ?? 0
                    });
                    break;
                case HavenRichBlockKind.Divider when block.Divider is not null:
                    blocks.Add(new RichBoardBlock
                    {
                        Id = block.Id,
                        Kind = "divider",
                        StyleId = block.StyleId,
                        Divider = new RichDividerView
                        {
                            Thickness = block.Divider.Thickness,
                            LineStyle = block.Divider.LineStyle.ToString().ToLowerInvariant(),
                            Color = block.Divider.Color
                        }
                    });
                    break;
                case HavenRichBlockKind.Graph when block.Graph is not null:
                    blocks.Add(new RichBoardBlock
                    {
                        Id = block.Id,
                        Kind = "graph",
                        StyleId = block.StyleId,
                        Graph = ProjectGraph(block.Graph)
                    });
                    break;
                default:
                    break;
            }
            for (var index = firstProjectedBlock; index < blocks.Count; index++)
            {
                blocks[index].Layout = block.Layout;
                blocks[index].X = block.X;
                blocks[index].Y = block.Y;
                blocks[index].Width = block.Width;
                blocks[index].Height = block.Height;
                blocks[index].ZOrder = block.ZOrder;
            }
        }
        return blocks;
    }

    private static RichBoardBlock ProjectTable(HavenRichNotes notes, HavenRichPage page, HavenRichBlock block)
    {
        var table = block.Table!;
        var cells = new Dictionary<string, string>(StringComparer.Ordinal);
        var styles = new Dictionary<string, RichCellStyleView>(StringComparer.Ordinal);
        var spans = new Dictionary<string, RichTableCellSpanView>(StringComparer.Ordinal);
        for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Rows[r].Cells.Count; c++)
            {
                var cell = table.Rows[r].Cells[c];
                var key = $"{r},{c}";
                cells[key] = cell.Text;
                styles[key] = new RichCellStyleView
                {
                    AlignH = cell.AlignmentH.ToString().ToLowerInvariant(),
                    AlignV = cell.AlignmentV.ToString().ToLowerInvariant(),
                    Background = cell.Background,
                    Foreground = cell.Foreground,
                    Bold = cell.Bold,
                    Italic = cell.Italic,
                    Underline = cell.Underline,
                    Baseline = cell.Baseline.ToString().ToLowerInvariant()
                };
                spans[key] = new RichTableCellSpanView
                {
                    RowSpan = cell.RowSpan,
                    ColumnSpan = cell.ColumnSpan,
                    CoveredByCellId = cell.CoveredByCellId,
                    CanMergeRight = cell.CoveredByCellId is null &&
                        HavenRichNotesOps.CanMergeTableCellRight(notes, page.Id, block.Id, r, c),
                    CanMergeDown = cell.CoveredByCellId is null &&
                        HavenRichNotesOps.CanMergeTableCellDown(notes, page.Id, block.Id, r, c),
                    CanSplit = cell.CoveredByCellId is null && (cell.RowSpan > 1 || cell.ColumnSpan > 1)
                };
            }
        return new RichBoardBlock
        {
            Id = block.Id,
            Kind = "table",
            StyleId = block.StyleId,
            TableCells = cells,
            CellSpans = spans,
            HasMergedCells = spans.Values.Any(span => span.CoveredByCellId is not null ||
                span.RowSpan > 1 || span.ColumnSpan > 1),
            TableStyle = new RichTableStyleView
            {
                Background = table.Background,
                BorderColor = table.BorderColor,
                BorderWidth = table.BorderWidth,
                BorderStyle = table.BorderStyle.ToString().ToLowerInvariant(),
                CornerRadius = table.CornerRadius,
                AlternatingRows = table.AlternatingRows,
                HasHeaderRow = table.HasHeaderRow,
                HasHeaderColumn = table.HasHeaderColumn,
                Width = table.Width,
                Alignment = table.Alignment.ToString().ToLowerInvariant()
            },
            CellStyles = styles,
            TableRows = table.Rows.Count,
            TableCols = table.Rows.Count > 0 ? table.Rows[0].Cells.Count : 0,
            ColumnWidths = [.. table.ColumnWidths],
            RowHeights = [.. table.RowHeights],
            AttachmentId = block.Attachment?.Id,
            AttachmentName = block.Attachment?.DisplayName,
            AttachmentSize = block.Attachment?.SizeBytes ?? 0
        };
    }

    private static RichGraphView ProjectGraph(HavenRichGraph graph) => new()
    {
        GraphId = graph.GraphId,
        Sliders = graph.Sliders.Select(slider => new RichGraphSliderView
        {
            VariableId = slider.VariableId,
            Name = slider.Name,
            Minimum = slider.Minimum,
            Maximum = slider.Maximum,
            Step = slider.Step,
            DefaultValue = slider.DefaultValue
        }).ToList(),
        Expressions = graph.Expressions.Select(e => new RichGraphExpressionView
        {
            Id = e.Id,
            Text = e.Text,
            Visible = e.Visible,
            Color = e.Color,
            LineWidth = e.LineWidth,
            DomainMin = e.DomainMin,
            DomainMax = e.DomainMax
        }).ToList(),
        XMin = graph.Viewport.XMin,
        XMax = graph.Viewport.XMax,
        YMin = graph.Viewport.YMin,
        YMax = graph.Viewport.YMax,
        ShowGrid = graph.ShowGrid,
        ShowAxes = graph.ShowAxes,
        XLabel = graph.XLabel,
        YLabel = graph.YLabel,
        Points = graph.Points.Select(p => new RichGraphPointView { X = p.X, Y = p.Y, Label = p.Label }).ToList()
    };

    private static bool AllStyled(HavenRichBlock block, Func<HavenRichTextRun, bool> style) =>
        block.Runs.Count > 0 && block.Runs.All(style);

    private static string CommonBaseline(HavenRichBlock block)
    {
        if (block.Runs.Count == 0) return "normal";
        var first = block.Runs[0].Baseline;
        return block.Runs.All(r => r.Baseline == first) ? first.ToString().ToLowerInvariant() : "normal";
    }

    private static string CommonText(HavenRichBlock block, Func<HavenRichTextRun, string> pick)
    {
        if (block.Runs.Count == 0) return string.Empty;
        var first = pick(block.Runs[0]) ?? string.Empty;
        return block.Runs.All(r => (pick(r) ?? string.Empty) == first) ? first : string.Empty;
    }

    private static double CommonFontSize(HavenRichBlock block)
    {
        if (block.Runs.Count == 0) return 0;
        var first = block.Runs[0].FontSize;
        return block.Runs.All(r => r.FontSize == first) ? first : 0;
    }
}

internal static class MergeDeltas
{
    /// <summary>Use the existing import mapping without merging into an unrelated list or publishing
    /// an incomplete placeholder. The returned block belongs to a future atomic insertion.</summary>
    internal static HavenRichBlock? PrepareInsertion(RichBoardBlock viewBlock)
    {
        var temporary = new HavenRichPage { Blocks = [] };
        ImportViewBlockInner(temporary, viewBlock, new Dictionary<string, HavenRichBlock>(StringComparer.Ordinal));
        if (temporary.Blocks.Count != 1) return null;
        var block = temporary.Blocks[0];
        block.Id = viewBlock.Id;
        block.Layout = viewBlock.Layout; block.X = viewBlock.X; block.Y = viewBlock.Y;
        block.Width = viewBlock.Width; block.Height = viewBlock.Height; block.ZOrder = viewBlock.ZOrder;
        return block;
    }

    public static bool HasChanges(RichBoardDocument view, RichBoardDocument baseline) =>
        !WorkerJson(view).Equals(WorkerJson(baseline), StringComparison.Ordinal);

    public static void Apply(HavenRichNotes rich, RichBoardDocument view, RichBoardDocument baseline)
    {
        ArgumentNullException.ThrowIfNull(rich);
        if (view.Title != baseline.Title)
            rich.Title = view.Title;

        var baselineSections = baseline.Sections.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var contractSections = rich.Sections.ToDictionary(s => s.Id, StringComparer.Ordinal);

        if (view.Sections.Count > 0 && rich.Sections.Count > 0 &&
            !view.Sections.Any(s => contractSections.ContainsKey(s.Id)))
        {
            // Full replacement (e.g. New board): rebuild from the working model.
            rich.Sections.Clear();
            foreach (var section in view.Sections)
            {
                ImportSectionTree(rich, section);
            }
            HavenRichNotesOps.TouchNotes(rich);
            return;
        }

        foreach (var viewSection in view.Sections)
        {
            if (!contractSections.TryGetValue(viewSection.Id, out var contractSection))
            {
                contractSection = HavenRichNotesOps.ImportSection(rich, viewSection.Id, viewSection.Title);
                ApplySectionIcon(rich, contractSection.Id, viewSection);
                foreach (var viewPage in viewSection.Pages)
                    ImportPageTree(contractSection, viewPage);
                continue;
            }
            if (baselineSections.TryGetValue(viewSection.Id, out var baselineSection) &&
                viewSection.Title != baselineSection.Title)
                HavenRichNotesOps.RenameSection(rich, contractSection.Id, viewSection.Title);
            if (baselineSections.TryGetValue(viewSection.Id, out baselineSection) &&
                (viewSection.IconKey != baselineSection.IconKey || viewSection.IconColor != baselineSection.IconColor ||
                 !HavenRichSectionIconGeometry.AreEqual(viewSection.GeneratedIcon, baselineSection.GeneratedIcon)))
                ApplySectionIcon(rich, contractSection.Id, viewSection);
            MergePages(rich, contractSection, viewSection,
                baselineSection?.Pages.ToDictionary(p => p.Id, StringComparer.Ordinal)
                ?? new Dictionary<string, RichBoardPage>(StringComparer.Ordinal));
        }
        HavenRichNotesOps.TouchNotes(rich);
    }

    private static void MergePages(
        HavenRichNotes rich, HavenRichSection section, RichBoardSection viewSection,
        Dictionary<string, RichBoardPage> baselinePages)
    {
        var contractPages = section.Pages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        if (viewSection.Pages.Count > 0 && section.Pages.Count > 0 &&
            !viewSection.Pages.Any(p => contractPages.ContainsKey(p.Id)))
        {
            section.Pages.Clear();
            foreach (var viewPage in viewSection.Pages)
                ImportPageTree(section, viewPage);
            return;
        }

        foreach (var viewPage in viewSection.Pages)
        {
            if (!contractPages.TryGetValue(viewPage.Id, out var contractPage))
            {
                ImportPageTree(section, viewPage);
                continue;
            }
            if (baselinePages.TryGetValue(viewPage.Id, out var baselinePage) &&
                viewPage.Title != baselinePage.Title)
                HavenRichNotesOps.RenamePage(rich, contractPage.Id, viewPage.Title);
            if (baselinePages.TryGetValue(viewPage.Id, out baselinePage) &&
                viewPage.ParentPageId != baselinePage.ParentPageId)
                HavenRichNotesOps.SetPageParent(rich, contractPage.Id, viewPage.ParentPageId);
            if (baselinePages.TryGetValue(viewPage.Id, out baselinePage) &&
                viewPage.IsCanvasLocked != baselinePage.IsCanvasLocked)
                HavenRichNotesOps.SetCanvasLocked(rich, contractPage.Id, viewPage.IsCanvasLocked);
            if (baselinePages.TryGetValue(viewPage.Id, out baselinePage) &&
                viewPage.LayoutMode != baselinePage.LayoutMode)
                HavenRichNotesOps.SetPageLayoutMode(rich, contractPage.Id, viewPage.LayoutMode);
            if (baselinePages.TryGetValue(viewPage.Id, out baselinePage) &&
                viewPage.SnapToGrid != baselinePage.SnapToGrid)
                HavenRichNotesOps.SetSnapToGrid(rich, contractPage.Id, viewPage.SnapToGrid);
            if (baselinePages.TryGetValue(viewPage.Id, out baselinePage) &&
                (viewPage.PageType != baselinePage.PageType || !Equals(viewPage.EmbeddedArtifact, baselinePage.EmbeddedArtifact)))
                HavenRichNotesOps.SetEmbeddedArtifact(rich, contractPage.Id,
                    viewPage.PageType, viewPage.EmbeddedArtifact);
            MergeBlocks(rich, contractPage, viewPage,
                baselinePage?.Blocks.ToDictionary(b => b.Id, StringComparer.Ordinal)
                ?? new Dictionary<string, RichBoardBlock>(StringComparer.Ordinal));
        }
    }

    private static void MergeBlocks(
        HavenRichNotes rich, HavenRichPage page, RichBoardPage viewPage,
        Dictionary<string, RichBoardBlock> baselineBlocks)
    {
        var contractBlocks = page.Blocks.ToDictionary(b => b.Id, StringComparer.Ordinal);
        for (var position = 0; position < viewPage.Blocks.Count; position++)
        {
            var viewBlock = viewPage.Blocks[position];
            baselineBlocks.TryGetValue(viewBlock.Id, out var baselineBlock);
            if (viewBlock.Kind == "ink")
                continue;
            if (TrySplitItemId(viewBlock.Id, out var parentId, out var itemId))
            {
                MergeBlockLayout(rich, page.Id, parentId, viewBlock, baselineBlock);
                MergeItem(rich, page, parentId, itemId, viewBlock, baselineBlock,
                    PreviousListItemId(viewPage.Blocks, position, parentId));
                continue;
            }
            if (!contractBlocks.TryGetValue(viewBlock.Id, out var contractBlock))
            {
                ImportViewBlock(rich, page, viewBlock);
                continue;
            }
            MergeBlockLayout(rich, page.Id, contractBlock.Id, viewBlock, baselineBlock);
            if (baselineBlock is not null && viewBlock.StyleId != baselineBlock.StyleId)
                HavenRichNotesOps.ApplyStyleToBlock(rich, page.Id, contractBlock.Id, viewBlock.StyleId);
            switch (viewBlock.Kind)
            {
                case "tabber":
                    if (viewBlock.Tabber is null) throw new InvalidDataException("Tabber metadata missing.");
                    contractBlock.Tabber = new HavenTabber { SelectedPaneId = viewBlock.Tabber.SelectedPaneId, Panes = viewBlock.Tabber.Panes.ToList() };
                    break;
                case "database":
                    viewBlock.Database?.Validate();
                    if (viewBlock.Database is null) throw new InvalidDataException("Database reference missing.");
                    contractBlock.Database = viewBlock.Database;
                    break;
                case "paragraph":
                case "heading":
                    MergeTextBlock(rich, page, contractBlock, viewBlock, baselineBlock);
                    break;
                case "checklist":
                    // Plain-id checklist block created in the editor: a brand-new item.
                    MergeNewItem(rich, page, viewBlock, null);
                    break;
                case "bulleted":
                    MergeNewItem(rich, page, viewBlock, HavenRichBlockKind.BulletList);
                    break;
                case "numbered":
                    MergeNewItem(rich, page, viewBlock, HavenRichBlockKind.NumberedList);
                    break;
                case "table":
                    MergeTableStructure(rich, page, contractBlock, viewBlock, baselineBlock);
                    MergeTableCells(rich, page, contractBlock, viewBlock, baselineBlock);
                    MergeTableStyle(rich, page, contractBlock, viewBlock, baselineBlock);
                    break;
                case "image":
                    MergeImage(rich, page, contractBlock, viewBlock, baselineBlock);
                    break;
                case "divider":
                    MergeDivider(rich, page, contractBlock, viewBlock, baselineBlock);
                    break;
                case "graph":
                    MergeGraph(rich, page, contractBlock, viewBlock, baselineBlock);
                    break;
            }
        }
        PreserveProjectedBlockOrder(page, viewPage);
    }

    private static void PreserveProjectedBlockOrder(HavenRichPage page, RichBoardPage viewPage)
    {
        var byId = page.Blocks.ToDictionary(block => block.Id, StringComparer.Ordinal);
        var ordered = new List<HavenRichBlock>(page.Blocks.Count);
        var included = new HashSet<string>(StringComparer.Ordinal);
        foreach (var viewBlock in viewPage.Blocks)
        {
            var contractId = TrySplitItemId(viewBlock.Id, out var parentId, out _)
                ? parentId
                : viewBlock.Id;
            if (included.Add(contractId) && byId.TryGetValue(contractId, out var contractBlock))
                ordered.Add(contractBlock);
        }
        foreach (var contractBlock in page.Blocks)
            if (included.Add(contractBlock.Id))
                ordered.Add(contractBlock);

        page.Blocks.Clear();
        page.Blocks.AddRange(ordered);
        for (var index = 0; index < page.Blocks.Count; index++)
            page.Blocks[index].Order = index;
    }

    private static void MergeTextBlock(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (baselineBlock is null || viewBlock.Text != baselineBlock.Text ||
            !System.Text.Json.JsonSerializer.Serialize(viewBlock.Runs).Equals(
                System.Text.Json.JsonSerializer.Serialize(baselineBlock.Runs), StringComparison.Ordinal))
        {
            if (viewBlock.Runs.Count > 0 && BoardTextRanges.Matches(viewBlock))
                HavenRichNotesOps.SetBlockRuns(rich, page.Id, contractBlock.Id, BoardTextRanges.Copy(viewBlock.Runs));
            else
                HavenRichNotesOps.UpdateParagraphText(rich, page.Id, contractBlock.Id, viewBlock.Text);
        }
        if (baselineBlock is null || FormatChanged(viewBlock, baselineBlock))
        {
            // A later font, colour or baseline edit must not flatten a previously
            // selected character range or overwrite its unrelated run properties.
            var runs = contractBlock.Runs.Count > 0 ? BoardTextRanges.Copy(contractBlock.Runs)
                : new List<HavenRichTextRun> { new() { Text = viewBlock.Text } };
            foreach (var run in runs)
            {
                if (baselineBlock is null || viewBlock.Bold != baselineBlock.Bold) run.Bold = viewBlock.Bold;
                if (baselineBlock is null || viewBlock.Italic != baselineBlock.Italic) run.Italic = viewBlock.Italic;
                if (baselineBlock is null || viewBlock.Underline != baselineBlock.Underline) run.Underline = viewBlock.Underline;
                if (baselineBlock is null || viewBlock.Strike != baselineBlock.Strike) run.StrikeThrough = viewBlock.Strike;
                if (baselineBlock is null || viewBlock.Baseline != baselineBlock.Baseline) run.Baseline = ParseBaseline(viewBlock.Baseline);
                if (baselineBlock is null || viewBlock.FontFamily != baselineBlock.FontFamily) run.FontFamily = viewBlock.FontFamily;
                if (baselineBlock is null || viewBlock.FontSize != baselineBlock.FontSize) run.FontSize = viewBlock.FontSize;
                if (baselineBlock is null || viewBlock.Foreground != baselineBlock.Foreground) run.Foreground = viewBlock.Foreground;
                if (baselineBlock is null || viewBlock.Background != baselineBlock.Background) run.Background = viewBlock.Background;
            }
            HavenRichNotesOps.SetBlockRuns(rich, page.Id, contractBlock.Id, runs);
        }
        if (baselineBlock is null || ParagraphChanged(viewBlock, baselineBlock))
            HavenRichNotesOps.SetBlockParagraph(rich, page.Id, contractBlock.Id,
                ParseAlignment(viewBlock.Alignment), viewBlock.LineSpacing,
                viewBlock.SpaceBefore, viewBlock.SpaceAfter, viewBlock.IndentLevel);
    }

    private static void MergeBlockLayout(
        HavenRichNotes rich, string pageId, string contractBlockId,
        RichBoardBlock current, RichBoardBlock? baseline)
    {
        if (baseline is null)
            return;
        if (current.Layout == baseline.Layout && current.X == baseline.X && current.Y == baseline.Y &&
            current.Width == baseline.Width && current.Height == baseline.Height && current.ZOrder == baseline.ZOrder)
            return;
        if (current.Layout == HavenRichBlockLayouts.Absolute)
        {
            HavenRichNotesOps.PlaceBlock(rich, pageId, contractBlockId,
                current.X, current.Y, current.Width, current.Height, current.ZOrder);
        }
        else if (current.Layout == HavenRichBlockLayouts.Flow && baseline.Layout == HavenRichBlockLayouts.Absolute)
        {
            HavenRichNotesOps.SetBlockFlowLayout(rich, pageId, contractBlockId);
        }
    }

    private static bool FormatChanged(RichBoardBlock current, RichBoardBlock baseline) =>
        current.Bold != baseline.Bold || current.Italic != baseline.Italic ||
        current.Underline != baseline.Underline || current.Strike != baseline.Strike ||
        current.Baseline != baseline.Baseline || current.FontFamily != baseline.FontFamily ||
        current.FontSize != baseline.FontSize || current.Foreground != baseline.Foreground ||
        current.Background != baseline.Background;

    private static bool ParagraphChanged(RichBoardBlock current, RichBoardBlock baseline) =>
        current.Alignment != baseline.Alignment || current.LineSpacing != baseline.LineSpacing ||
        current.SpaceBefore != baseline.SpaceBefore || current.SpaceAfter != baseline.SpaceAfter ||
        current.IndentLevel != baseline.IndentLevel;

    /// <summary>The item id of the nearest preceding view row in the same list block. A newly
    /// created row is inserted after this anchor so splitting keeps rows in the order the owner
    /// sees them. Returns null when the previous row belongs to a different block.</summary>
    private static string? PreviousListItemId(IReadOnlyList<RichBoardBlock> blocks, int position, string parentId)
    {
        if (position <= 0 || position >= blocks.Count)
            return null;
        if (!TrySplitItemId(blocks[position - 1].Id, out var candidateParent, out var candidateItem))
            return null;
        return string.Equals(candidateParent, parentId, StringComparison.Ordinal) ? candidateItem : null;
    }

    private static void MergeItem(
        HavenRichNotes rich, HavenRichPage page, string parentId, string itemId,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock, string? afterItemId = null)
    {
        var parent = page.Blocks.FirstOrDefault(b => b.Id == parentId);
        var existing = parent?.Items.FirstOrDefault(i => i.Id == itemId);
        if (existing is not null)
        {
            var textChanged = baselineBlock is null || viewBlock.Text != baselineBlock.Text;
            var checkChanged = baselineBlock is null || viewBlock.IsChecked != baselineBlock.IsChecked;
            if (textChanged || checkChanged)
                HavenRichNotesOps.UpdateListItem(rich, page.Id, parent!.Id, itemId,
                    textChanged ? viewBlock.Text : null,
                    checkChanged ? viewBlock.IsChecked : null);
            if (baselineBlock is null || viewBlock.Level != baselineBlock.Level)
                HavenRichNotesOps.SetListItemLevel(rich, page.Id, parent!.Id, itemId, viewBlock.Level);
            if (baselineBlock is null || ItemFormatChanged(viewBlock, baselineBlock))
                HavenRichNotesOps.SetListItemFormatting(rich, page.Id, parent!.Id, itemId,
                    bold: viewBlock.Bold, italic: viewBlock.Italic, underline: viewBlock.Underline,
                    strike: viewBlock.Strike, baseline: ParseBaseline(viewBlock.Baseline),
                    foreground: viewBlock.Foreground, fontFamily: viewBlock.FontFamily,
                    fontSize: viewBlock.FontSize, background: viewBlock.Background,
                    lineSpacing: baselineBlock is null || viewBlock.LineSpacing != baselineBlock.LineSpacing
                        ? viewBlock.LineSpacing : null);
            return;
        }
        MergeNewItem(rich, page, NewViewBlock($"{parentId}:{itemId}", viewBlock), parent?.Kind, afterItemId, parentId);
    }

    private static bool ItemFormatChanged(RichBoardBlock current, RichBoardBlock baseline) =>
        FormatChanged(current, baseline) || current.LineSpacing != baseline.LineSpacing;

    private static void MergeNewItem(
        HavenRichNotes rich, HavenRichPage page, RichBoardBlock viewBlock, HavenRichBlockKind? preferredKind,
        string? afterItemId = null, string? preferredParentId = null)
    {
        var kind = preferredKind ?? ListKind(viewBlock.Kind);
        var styleId = string.IsNullOrEmpty(viewBlock.StyleId) ? "normal" : viewBlock.StyleId;
        var target = (preferredParentId is null
                ? null
                : page.Blocks.FirstOrDefault(b => b.Id == preferredParentId &&
                    b.Kind is HavenRichBlockKind.Checklist or HavenRichBlockKind.BulletList or HavenRichBlockKind.NumberedList))
            ?? page.Blocks.FirstOrDefault(b => b.Kind == kind && b.StyleId == styleId);
        if (target is null)
        {
            target = HavenRichNotesOps.ImportBlock(page, kind, NewBlockId(page));
            CopyListBlockFormatting(target, viewBlock);
        }
        var itemId = TrySplitItemId(viewBlock.Id, out _, out var item) ? item : NewItemId(target);
        if (target.Items.Any(i => i.Id == itemId))
            return;
        // A row created by splitting an existing row keeps its position: the anchor item is the
        // row it was split from. Without an anchor the row is appended at the end.
        HavenRichListItem added;
        if (afterItemId is not null && target.Items.Any(i => i.Id == afterItemId))
        {
            added = HavenRichNotesOps.InsertListItemAfter(rich, page.Id, target.Id, afterItemId, itemId, viewBlock.Text);
            if (viewBlock.IsChecked)
                added.Checked = true;
        }
        else
            added = HavenRichNotesOps.ImportListItem(target, itemId, viewBlock.Text, viewBlock.IsChecked);
        CopyListItemFormatting(added, viewBlock);
        // Projection shows effective parent spacing. An Enter-created sibling inherits
        // the source row's raw override instead of freezing that effective value.
        var source = afterItemId is null ? null : target.Items.FirstOrDefault(row => row.Id == afterItemId);
        if (source is not null && viewBlock.LineSpacing == (source.LineSpacing > 0 ? source.LineSpacing : target.LineSpacing))
            added.LineSpacing = source.LineSpacing;
    }

    private static void CopyListItemFormatting(HavenRichListItem added, RichBoardBlock viewBlock)
    {
        added.Level = Math.Clamp(viewBlock.Level, 0, 8);
        added.Bold = viewBlock.Bold;
        added.Italic = viewBlock.Italic;
        added.Underline = viewBlock.Underline;
        added.StrikeThrough = viewBlock.Strike;
        added.Baseline = ParseBaseline(viewBlock.Baseline);
        added.Foreground = viewBlock.Foreground;
        added.FontFamily = viewBlock.FontFamily;
        added.FontSize = viewBlock.FontSize;
        added.Background = viewBlock.Background;
        added.LineSpacing = viewBlock.LineSpacing;
    }

    private static void MergeTableStructure(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Table is null)
            return;
        var table = contractBlock.Table;
        var targetRows = viewBlock.TableRows > 0 ? viewBlock.TableRows : table.Rows.Count;
        var targetCols = viewBlock.TableCols > 0 ? viewBlock.TableCols : table.Rows[0].Cells.Count;
        targetRows = Math.Clamp(targetRows, 1, 100);
        targetCols = Math.Clamp(targetCols, 1, 50);
        while (table.Rows.Count < targetRows)
            HavenRichNotesOps.InsertTableRow(rich, page.Id, contractBlock.Id, table.Rows.Count);
        while (table.Rows.Count > targetRows)
        {
            if (!HavenRichNotesOps.DeleteTableRow(rich, page.Id, contractBlock.Id, table.Rows.Count - 1))
                break;
        }
        while (table.Rows[0].Cells.Count < targetCols)
            HavenRichNotesOps.InsertTableColumn(rich, page.Id, contractBlock.Id, table.Rows[0].Cells.Count);
        while (table.Rows[0].Cells.Count > targetCols)
        {
            if (!HavenRichNotesOps.DeleteTableColumn(rich, page.Id, contractBlock.Id, table.Rows[0].Cells.Count - 1))
                break;
        }
        var baselineWidths = baselineBlock?.ColumnWidths ?? [];
        for (var c = 0; c < viewBlock.ColumnWidths.Count && c < table.Rows[0].Cells.Count; c++)
        {
            var old = c < baselineWidths.Count ? baselineWidths[c] : 0;
            if (viewBlock.ColumnWidths[c] != old)
                HavenRichNotesOps.SetColumnWidth(rich, page.Id, contractBlock.Id, c, viewBlock.ColumnWidths[c]);
        }
        var baselineHeights = baselineBlock?.RowHeights ?? [];
        for (var r = 0; r < viewBlock.RowHeights.Count && r < table.Rows.Count; r++)
        {
            var old = r < baselineHeights.Count ? baselineHeights[r] : 0;
            if (viewBlock.RowHeights[r] != old)
                HavenRichNotesOps.SetRowHeight(rich, page.Id, contractBlock.Id, r, viewBlock.RowHeights[r]);
        }
    }

    private static void MergeTableStyle(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Table is null)
            return;
        var current = viewBlock.TableStyle;
        var old = baselineBlock?.TableStyle;
        if (old is not null && current.Background == old.Background && current.BorderColor == old.BorderColor &&
            current.BorderWidth == old.BorderWidth && current.BorderStyle == old.BorderStyle &&
            current.CornerRadius == old.CornerRadius && current.AlternatingRows == old.AlternatingRows &&
            current.HasHeaderRow == old.HasHeaderRow && current.HasHeaderColumn == old.HasHeaderColumn &&
            current.Width == old.Width && current.Alignment == old.Alignment)
            return;
        HavenRichNotesOps.SetTableStyle(rich, page.Id, contractBlock.Id,
            background: current.Background, borderColor: current.BorderColor,
            borderWidth: current.BorderWidth, borderStyle: ParseBorderStyle(current.BorderStyle),
            cornerRadius: current.CornerRadius, alternatingRows: current.AlternatingRows,
            hasHeaderRow: current.HasHeaderRow, hasHeaderColumn: current.HasHeaderColumn,
            width: current.Width, alignment: ParseAlignment(current.Alignment));
    }

    private static void MergeTableCells(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Table is null)
            return;
        var baselineCells = baselineBlock?.TableCells ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var baselineStyles = baselineBlock?.CellStyles ?? new Dictionary<string, RichCellStyleView>(StringComparer.Ordinal);
        foreach (var (key, text) in viewBlock.TableCells)
        {
            if (!baselineCells.TryGetValue(key, out var old) || old != text)
            {
                if (TryCellPosition(key, contractBlock.Table, out var row, out var col))
                    HavenRichNotesOps.UpdateTableCell(
                        rich, page.Id, contractBlock.Id, contractBlock.Table.Rows[row].Cells[col].Id, text);
            }
            if (viewBlock.CellStyles.TryGetValue(key, out var style) &&
                (!baselineStyles.TryGetValue(key, out var oldStyle) || CellStyleChanged(style, oldStyle)) &&
                TryCellPosition(key, contractBlock.Table, out var styleRow, out var styleCol))
            {
                HavenRichNotesOps.SetCellStyle(
                    rich, page.Id, contractBlock.Id, contractBlock.Table.Rows[styleRow].Cells[styleCol].Id,
                    alignH: ParseAlignment(style.AlignH), alignV: ParseCellV(style.AlignV),
                    background: style.Background, foreground: style.Foreground,
                    bold: style.Bold, italic: style.Italic, underline: style.Underline,
                    baseline: ParseBaseline(style.Baseline));
            }
        }
    }

    private static bool TryCellPosition(string key, HavenRichTable table, out int row, out int col)
    {
        row = -1;
        col = -1;
        var parts = key.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out row) || !int.TryParse(parts[1], out col))
            return false;
        return row >= 0 && row < table.Rows.Count && col >= 0 && col < table.Rows[row].Cells.Count;
    }

    private static bool CellStyleChanged(RichCellStyleView current, RichCellStyleView baseline) =>
        current.AlignH != baseline.AlignH || current.AlignV != baseline.AlignV ||
        current.Background != baseline.Background || current.Foreground != baseline.Foreground ||
        current.Bold != baseline.Bold || current.Italic != baseline.Italic ||
        current.Underline != baseline.Underline || current.Baseline != baseline.Baseline;

    private static void ImportSectionTree(HavenRichNotes rich, RichBoardSection viewSection)
    {
        var section = HavenRichNotesOps.ImportSection(rich, viewSection.Id, viewSection.Title);
        ApplySectionIcon(rich, section.Id, viewSection);
        foreach (var viewPage in viewSection.Pages)
            ImportPageTree(section, viewPage);
    }

    private static void ApplySectionIcon(HavenRichNotes rich, string sectionId, RichBoardSection viewSection)
    {
        if (viewSection.IconKey == HavenRichSectionIcons.Generated)
        {
            if (viewSection.GeneratedIcon is null)
                throw new InvalidOperationException("A generated section icon requires validated geometry.");
            HavenRichNotesOps.SetSectionGeneratedIcon(rich, sectionId, viewSection.GeneratedIcon, viewSection.IconColor);
        }
        else if (viewSection.IconKey == HavenRichSectionIcons.Emoji)
        {
            if (string.IsNullOrEmpty(viewSection.IconEmoji))
                throw new InvalidOperationException("An emoji section icon requires the emoji value.");
            HavenRichNotesOps.SetSectionIconEmoji(rich, sectionId, viewSection.IconEmoji, viewSection.IconColor);
        }
        else
            HavenRichNotesOps.SetSectionIcon(rich, sectionId, viewSection.IconKey, viewSection.IconColor);
    }

    private static void ImportPageTree(HavenRichSection section, RichBoardPage viewPage)
    {
        var page = HavenRichNotesOps.ImportPage(section, viewPage.Id, viewPage.Title);
        // The icon is entity identity, not page content, so it is re-applied here the same way the page's
        // other identity dimensions are: an edit that touched only text must not silently drop the owner's
        // chosen icon.
        page.IconKey = viewPage.IconKey;
        page.IconColor = viewPage.IconColor;
        page.IconEmoji = viewPage.IconKey == HavenRichSectionIcons.Emoji ? viewPage.IconEmoji : null;
        page.ParentPageId = viewPage.ParentPageId;
        page.TabberOwnerBlockId = viewPage.TabberOwnerBlockId;
        page.IsCanvasLocked = viewPage.IsCanvasLocked;
        page.SnapToGrid = viewPage.SnapToGrid;
        page.LayoutMode = viewPage.LayoutMode;
        page.PageType = viewPage.PageType;
        page.EmbeddedArtifact = viewPage.EmbeddedArtifact;
        var checklistByParent = new Dictionary<string, HavenRichBlock>(StringComparer.Ordinal);
        foreach (var viewBlock in viewPage.Blocks)
        {
            if (viewBlock.Kind == "ink")
                continue;
            if (TrySplitItemId(viewBlock.Id, out var parentId, out var itemId))
            {
                if (!checklistByParent.TryGetValue(parentId, out var parent))
                {
                    parent = HavenRichNotesOps.ImportBlock(page, ListKind(viewBlock.Kind), parentId);
                    CopyListBlockFormatting(parent, viewBlock);
                    checklistByParent[parentId] = parent;
                }
                CopyListItemFormatting(HavenRichNotesOps.ImportListItem(parent, itemId, viewBlock.Text, viewBlock.IsChecked), viewBlock);
                parent.SpaceAfter = viewBlock.SpaceAfter;
                continue;
            }
            ImportViewBlockInner(page, viewBlock, checklistByParent);
        }
        var projectedBlocks = page.Blocks.ToDictionary(block => block.Id, StringComparer.Ordinal);
        foreach (var viewBlock in viewPage.Blocks)
        {
            var id = TrySplitItemId(viewBlock.Id, out var parentId, out _) ? parentId : viewBlock.Id;
            if (!projectedBlocks.TryGetValue(id, out var block)) continue;
            block.Layout = viewBlock.Layout;
            block.X = viewBlock.X;
            block.Y = viewBlock.Y;
            block.Width = viewBlock.Width;
            block.Height = viewBlock.Height;
            block.ZOrder = viewBlock.ZOrder;
        }
    }

    private static void ImportViewBlock(HavenRichNotes rich, HavenRichPage page, RichBoardBlock viewBlock)
    {
        ImportViewBlockInner(page, viewBlock, new Dictionary<string, HavenRichBlock>(StringComparer.Ordinal));
        CopyPlacementFromView(page, viewBlock);
    }

    private static void CopyPlacementFromView(HavenRichPage page, RichBoardBlock viewBlock)
    {
        var id = TrySplitItemId(viewBlock.Id, out var parentId, out _) ? parentId : viewBlock.Id;
        var block = page.Blocks.FirstOrDefault(candidate => candidate.Id == id);
        if (block is null) return;
        block.Layout = viewBlock.Layout;
        block.X = viewBlock.X;
        block.Y = viewBlock.Y;
        block.Width = viewBlock.Width;
        block.Height = viewBlock.Height;
        block.ZOrder = viewBlock.ZOrder;
    }

    private static HavenRichBlockKind ListKind(string kind) => kind switch
    {
        "bulleted" => HavenRichBlockKind.BulletList,
        "numbered" => HavenRichBlockKind.NumberedList,
        _ => HavenRichBlockKind.Checklist
    };

    private static void CopyListBlockFormatting(HavenRichBlock parent, RichBoardBlock row)
    {
        parent.StyleId = string.IsNullOrEmpty(row.StyleId) ? "normal" : row.StyleId;
        parent.Alignment = ParseAlignment(row.Alignment);
        parent.IndentLevel = row.IndentLevel;
        parent.SpaceBefore = row.SpaceBefore;
        parent.SpaceAfter = row.SpaceAfter;
    }

    private static void ImportViewBlockInner(
        HavenRichPage page, RichBoardBlock viewBlock, Dictionary<string, HavenRichBlock> checklistByParent)
    {
        switch (viewBlock.Kind)
        {
            case "tabber":
            {
                var tabber = viewBlock.Tabber ?? throw new InvalidDataException("Tabber metadata missing.");
                var block = HavenRichNotesOps.ImportBlock(page, HavenRichBlockKind.Tabber, viewBlock.Id);
                block.Tabber = new HavenTabber { SelectedPaneId = tabber.SelectedPaneId, Panes = tabber.Panes.ToList() };
                break;
            }
            case "database":
            {
                var reference = viewBlock.Database ?? throw new InvalidDataException("The database reference is missing.");
                reference.Validate();
                var block = HavenRichNotesOps.ImportBlock(page, HavenRichBlockKind.Database, viewBlock.Id);
                block.Database = reference;
                break;
            }
            case "paragraph":
            case "heading":
            {
                var kind = viewBlock.Kind == "heading" ? HavenRichBlockKind.Heading : HavenRichBlockKind.Paragraph;
                var block = HavenRichNotesOps.ImportBlock(page, kind, viewBlock.Id, viewBlock.Text);
                block.StyleId = string.IsNullOrEmpty(viewBlock.StyleId) ? "normal" : viewBlock.StyleId;
                block.Alignment = ParseAlignment(viewBlock.Alignment);
                block.LineSpacing = viewBlock.LineSpacing;
                block.SpaceBefore = viewBlock.SpaceBefore;
                block.SpaceAfter = viewBlock.SpaceAfter;
                block.IndentLevel = viewBlock.IndentLevel;
                if (viewBlock.Bold || viewBlock.Italic || viewBlock.Underline || viewBlock.Strike ||
                    viewBlock.Baseline != "normal" || !string.IsNullOrEmpty(viewBlock.FontFamily) ||
                    viewBlock.FontSize > 0 || !string.IsNullOrEmpty(viewBlock.Foreground) ||
                    !string.IsNullOrEmpty(viewBlock.Background))
                    block.Runs = [new HavenRichTextRun
                    {
                        Text = viewBlock.Text,
                        Bold = viewBlock.Bold,
                        Italic = viewBlock.Italic,
                        Underline = viewBlock.Underline,
                        StrikeThrough = viewBlock.Strike,
                        Baseline = ParseBaseline(viewBlock.Baseline),
                        FontFamily = viewBlock.FontFamily,
                        FontSize = viewBlock.FontSize,
                        Foreground = viewBlock.Foreground,
                        Background = viewBlock.Background
                    }];
                if (viewBlock.Runs.Count > 0 && BoardTextRanges.Matches(viewBlock))
                    block.Runs = BoardTextRanges.Copy(viewBlock.Runs);
                break;
            }
            case "checklist":
            case "bulleted":
            case "numbered":
            {
                var kind = viewBlock.Kind switch
                {
                    "bulleted" => HavenRichBlockKind.BulletList,
                    "numbered" => HavenRichBlockKind.NumberedList,
                    _ => HavenRichBlockKind.Checklist,
                };
                var parent = page.Blocks.LastOrDefault(b => b.Kind == kind && b.StyleId == viewBlock.StyleId);
                if (parent is null)
                {
                    parent = HavenRichNotesOps.ImportBlock(page, kind, NewBlockId(page));
                    CopyListBlockFormatting(parent, viewBlock);
                    checklistByParent[parent.Id] = parent;
                }
                CopyListItemFormatting(HavenRichNotesOps.ImportListItem(parent, NewItemId(parent), viewBlock.Text, viewBlock.IsChecked), viewBlock);
                parent.SpaceAfter = viewBlock.SpaceAfter;
                break;
            }
            case "table":
            {
                var block = HavenRichNotesOps.ImportBlock(page, HavenRichBlockKind.Table, viewBlock.Id);
                if (block.Table is not null)
                {
                    var targetRows = Math.Clamp(viewBlock.TableRows, 1, 100);
                    while (block.Table.Rows.Count < targetRows)
                    {
                        var row = new HavenRichTableRow();
                        for (var c = 0; c < 3; c++)
                            row.Cells.Add(new HavenRichTableCell());
                        block.Table.Rows.Add(row);
                    }
                    while (block.Table.Rows.Count > targetRows)
                        block.Table.Rows.RemoveAt(block.Table.Rows.Count - 1);
                    var targetCols = Math.Clamp(viewBlock.TableCols, 1, 50);
                    foreach (var row in block.Table.Rows)
                    {
                        while (row.Cells.Count < targetCols)
                            row.Cells.Add(new HavenRichTableCell());
                        while (row.Cells.Count > targetCols)
                            row.Cells.RemoveAt(row.Cells.Count - 1);
                    }
                    foreach (var (key, text) in viewBlock.TableCells)
                    {
                        if (TryCellPosition(key, block.Table, out var row, out var col))
                            block.Table.Rows[row].Cells[col].Text = text;
                    }
                    foreach (var (key, style) in viewBlock.CellStyles)
                    {
                        if (TryCellPosition(key, block.Table, out var row, out var col))
                        {
                            var cell = block.Table.Rows[row].Cells[col];
                            cell.AlignmentH = ParseAlignment(style.AlignH);
                            cell.AlignmentV = ParseCellV(style.AlignV);
                            cell.Background = style.Background;
                            cell.Foreground = style.Foreground;
                            cell.Bold = style.Bold;
                            cell.Italic = style.Italic;
                            cell.Underline = style.Underline;
                            cell.Baseline = ParseBaseline(style.Baseline);
                        }
                    }
                    block.Table.Background = viewBlock.TableStyle.Background;
                    block.Table.BorderColor = viewBlock.TableStyle.BorderColor;
                    block.Table.BorderWidth = viewBlock.TableStyle.BorderWidth;
                    block.Table.BorderStyle = ParseBorderStyle(viewBlock.TableStyle.BorderStyle);
                    block.Table.CornerRadius = viewBlock.TableStyle.CornerRadius;
                    block.Table.AlternatingRows = viewBlock.TableStyle.AlternatingRows;
                    block.Table.HasHeaderRow = viewBlock.TableStyle.HasHeaderRow;
                    block.Table.HasHeaderColumn = viewBlock.TableStyle.HasHeaderColumn;
                    block.Table.Width = viewBlock.TableStyle.Width;
                    block.Table.Alignment = ParseAlignment(viewBlock.TableStyle.Alignment);
                    block.Table.ColumnWidths = [.. viewBlock.ColumnWidths];
                    block.Table.RowHeights = [.. viewBlock.RowHeights];
                }
                if (!string.IsNullOrEmpty(viewBlock.StyleId))
                    block.StyleId = viewBlock.StyleId;
                break;
            }
            case "image":
            {
                if (viewBlock.Image?.DataBase64 is { Length: > 0 } data)
                {
                    var created = new HavenRichBlock
                    {
                        Id = viewBlock.Id,
                        Kind = HavenRichBlockKind.Image,
                        Order = page.Blocks.Count,
                        StyleId = string.IsNullOrEmpty(viewBlock.StyleId) ? "normal" : viewBlock.StyleId,
                        Image = new HavenRichImage
                        {
                            DisplayName = viewBlock.Image.DisplayName,
                            MediaType = viewBlock.Image.MediaType,
                            SizeBytes = viewBlock.Image.SizeBytes,
                            DataBase64 = data,
                            Width = viewBlock.Image.Width,
                            Height = viewBlock.Image.Height,
                            KeepAspectRatio = viewBlock.Image.KeepAspectRatio,
                            RotationDegrees = viewBlock.Image.RotationDegrees,
                            CropLeft = viewBlock.Image.CropLeft,
                            CropTop = viewBlock.Image.CropTop,
                            CropRight = viewBlock.Image.CropRight,
                            CropBottom = viewBlock.Image.CropBottom,
                            FitMode = viewBlock.Image.FitMode,
                            Alignment = ParseAlignment(viewBlock.Image.Alignment),
                            AltText = viewBlock.Image.AltText,
                            Caption = viewBlock.Image.Caption,
                            LinkUri = viewBlock.Image.LinkUri
                        }
                    };
                    page.Blocks.Add(created);
                }
                break;
            }
            case "divider":
            {
                var created = new HavenRichBlock
                {
                    Id = viewBlock.Id,
                    Kind = HavenRichBlockKind.Divider,
                    Order = page.Blocks.Count,
                    StyleId = string.IsNullOrEmpty(viewBlock.StyleId) ? "normal" : viewBlock.StyleId,
                    Divider = new HavenRichDivider
                    {
                        Thickness = viewBlock.Divider?.Thickness is double t and > 0 ? t : 1,
                        LineStyle = ParseBorderStyle(viewBlock.Divider?.LineStyle ?? "solid"),
                        Color = viewBlock.Divider?.Color ?? "#FF5F6368"
                    }
                };
                page.Blocks.Add(created);
                break;
            }
            case "graph":
            {
                var created = new HavenRichBlock
                {
                    Id = viewBlock.Id,
                    Kind = HavenRichBlockKind.Graph,
                    Order = page.Blocks.Count,
                    StyleId = string.IsNullOrEmpty(viewBlock.StyleId) ? "normal" : viewBlock.StyleId,
                    Graph = new HavenRichGraph { GraphId = viewBlock.Graph?.GraphId ?? string.Empty }
                };
                if (viewBlock.Graph is not null)
                {
                    var source = viewBlock.Graph;
                    created.Graph.Expressions = source.Expressions
                        .Select(expression => new HavenRichGraphExpression
                        {
                            Id = expression.Id,
                            Text = expression.Text,
                            Visible = expression.Visible,
                            Color = expression.Color,
                            LineWidth = expression.LineWidth,
                            DomainMin = expression.DomainMin,
                            DomainMax = expression.DomainMax
                        }).ToList();
                    if (created.Graph.Expressions.Count == 0)
                        created.Graph.Expressions.Add(new HavenRichGraphExpression());
                    created.Graph.Viewport = new HavenRichGraphViewport
                    {
                        XMin = source.XMin, XMax = source.XMax, YMin = source.YMin, YMax = source.YMax
                    };
                    created.Graph.ShowGrid = source.ShowGrid;
                    created.Graph.ShowAxes = source.ShowAxes;
                    created.Graph.XLabel = source.XLabel;
                    created.Graph.YLabel = source.YLabel;
                    created.Graph.Points = source.Points
                        .Select(p => new HavenRichGraphPoint { X = p.X, Y = p.Y, Label = p.Label }).ToList();
                    created.Graph.Sliders = source.Sliders.Select(slider => new HavenRichGraphSlider
                    {
                        VariableId = slider.VariableId,
                        Name = slider.Name,
                        Minimum = slider.Minimum,
                        Maximum = slider.Maximum,
                        Step = slider.Step,
                        DefaultValue = slider.DefaultValue
                    }).ToList();
                }
                page.Blocks.Add(created);
                break;
            }
        }
    }

    private static void MergeImage(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Image is null || viewBlock.Image is null)
            return;
        var current = viewBlock.Image;
        var old = baselineBlock?.Image;
        if (old is null || current.DisplayName != old.DisplayName || current.MediaType != old.MediaType ||
            current.Width != old.Width || current.Height != old.Height || current.KeepAspectRatio != old.KeepAspectRatio ||
            current.RotationDegrees != old.RotationDegrees || current.CropLeft != old.CropLeft ||
            current.CropTop != old.CropTop || current.CropRight != old.CropRight || current.CropBottom != old.CropBottom ||
            current.FitMode != old.FitMode || current.Alignment != old.Alignment || current.AltText != old.AltText ||
            current.Caption != old.Caption || current.LinkUri != old.LinkUri ||
            !string.IsNullOrEmpty(current.DataBase64))
        {
            HavenRichNotesOps.UpdateImage(rich, page.Id, contractBlock.Id, image =>
            {
                image.DisplayName = string.IsNullOrWhiteSpace(current.DisplayName) ? image.DisplayName : current.DisplayName;
                image.MediaType = string.IsNullOrWhiteSpace(current.MediaType) ? image.MediaType : current.MediaType;
                image.Width = current.Width;
                image.Height = current.Height;
                image.KeepAspectRatio = current.KeepAspectRatio;
                image.RotationDegrees = current.RotationDegrees;
                image.CropLeft = current.CropLeft;
                image.CropTop = current.CropTop;
                image.CropRight = current.CropRight;
                image.CropBottom = current.CropBottom;
                image.FitMode = current.FitMode;
                image.Alignment = ParseAlignment(current.Alignment);
                image.AltText = current.AltText ?? string.Empty;
                image.Caption = current.Caption ?? string.Empty;
                image.LinkUri = current.LinkUri ?? string.Empty;
                if (!string.IsNullOrEmpty(current.DataBase64))
                {
                    image.DataBase64 = current.DataBase64;
                    image.SizeBytes = current.SizeBytes;
                    image.LocalReference = null;
                }
            });
        }
    }

    private static void MergeDivider(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Divider is null || viewBlock.Divider is null)
            return;
        var current = viewBlock.Divider;
        var old = baselineBlock?.Divider;
        if (old is null || current.Thickness != old.Thickness || current.LineStyle != old.LineStyle || current.Color != old.Color)
            HavenRichNotesOps.UpdateDivider(rich, page.Id, contractBlock.Id,
                current.Thickness, ParseBorderStyle(current.LineStyle), current.Color);
    }

    private static void MergeGraph(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichBoardBlock viewBlock, RichBoardBlock? baselineBlock)
    {
        if (contractBlock.Graph is null || viewBlock.Graph is null)
            return;
        var graph = contractBlock.Graph;
        var current = viewBlock.Graph;
        var oldExpressions = baselineBlock?.Graph?.Expressions.ToDictionary(e => e.Id, StringComparer.Ordinal)
            ?? new Dictionary<string, RichGraphExpressionView>(StringComparer.Ordinal);
        var currentIds = new HashSet<string>(current.Expressions.Select(e => e.Id), StringComparer.Ordinal);
        foreach (var doomed in graph.Expressions.Where(e => !currentIds.Contains(e.Id)).Select(e => e.Id).ToArray())
            HavenRichNotesOps.RemoveGraphExpression(rich, page.Id, contractBlock.Id, doomed);
        foreach (var expression in current.Expressions)
        {
            var existing = graph.Expressions.FirstOrDefault(e => e.Id == expression.Id);
            if (existing is null)
            {
                var added = HavenRichNotesOps.AddGraphExpression(rich, page.Id, contractBlock.Id, expression.Text);
                added.Id = expression.Id;
                HavenRichNotesOps.UpdateGraphExpression(rich, page.Id, contractBlock.Id, expression.Id,
                    visible: expression.Visible, color: expression.Color, lineWidth: expression.LineWidth,
                    domainMin: expression.DomainMin, domainMax: expression.DomainMax);
                continue;
            }
            if (!oldExpressions.TryGetValue(expression.Id, out var old) || GraphExpressionChanged(expression, old))
                HavenRichNotesOps.UpdateGraphExpression(rich, page.Id, contractBlock.Id, expression.Id,
                    text: expression.Text, visible: expression.Visible, color: expression.Color,
                    lineWidth: expression.LineWidth, domainMin: expression.DomainMin, domainMax: expression.DomainMax,
                    clearDomain: expression.DomainMin is null && expression.DomainMax is null);
        }
        var oldGraph = baselineBlock?.Graph;
        if (oldGraph is null || current.XMin != oldGraph.XMin || current.XMax != oldGraph.XMax ||
            current.YMin != oldGraph.YMin || current.YMax != oldGraph.YMax)
            HavenRichNotesOps.SetGraphViewport(rich, page.Id, contractBlock.Id, new HavenRichGraphViewport
            {
                XMin = current.XMin, XMax = current.XMax, YMin = current.YMin, YMax = current.YMax
            });
        if (oldGraph is null || current.ShowGrid != oldGraph.ShowGrid || current.ShowAxes != oldGraph.ShowAxes ||
            current.XLabel != oldGraph.XLabel || current.YLabel != oldGraph.YLabel)
            HavenRichNotesOps.SetGraphOptions(rich, page.Id, contractBlock.Id,
                showGrid: current.ShowGrid, showAxes: current.ShowAxes,
                xLabel: current.XLabel, yLabel: current.YLabel);
        if (oldGraph is null || !current.Sliders.SequenceEqual(oldGraph.Sliders, RichGraphSliderComparer.Instance))
            HavenRichNotesOps.SetGraphSliders(rich, page.Id, contractBlock.Id, current.Sliders.Select(slider =>
                new HavenRichGraphSlider
                {
                    VariableId = slider.VariableId, Name = slider.Name, Minimum = slider.Minimum,
                    Maximum = slider.Maximum, Step = slider.Step, DefaultValue = slider.DefaultValue
                }).ToArray());
        MergeGraphPoints(rich, page, contractBlock, current, oldGraph);
    }

    private sealed class RichGraphSliderComparer : IEqualityComparer<RichGraphSliderView>
    {
        public static readonly RichGraphSliderComparer Instance = new();
        public bool Equals(RichGraphSliderView? left, RichGraphSliderView? right) => left is not null && right is not null &&
            left.VariableId == right.VariableId && left.Name == right.Name && left.Minimum == right.Minimum &&
            left.Maximum == right.Maximum && left.Step == right.Step && left.DefaultValue == right.DefaultValue;
        public int GetHashCode(RichGraphSliderView value) => HashCode.Combine(value.VariableId, value.Name,
            value.Minimum, value.Maximum, value.Step, value.DefaultValue);
    }

    private static bool GraphExpressionChanged(RichGraphExpressionView current, RichGraphExpressionView baseline) =>
        current.Text != baseline.Text || current.Visible != baseline.Visible || current.Color != baseline.Color ||
        current.LineWidth != baseline.LineWidth || current.DomainMin != baseline.DomainMin ||
        current.DomainMax != baseline.DomainMax;

    private static void MergeGraphPoints(
        HavenRichNotes rich, HavenRichPage page, HavenRichBlock contractBlock,
        RichGraphView current, RichGraphView? baseline)
    {
        var contracted = contractBlock.Graph!;
        var oldPoints = baseline?.Points ?? [];
        if (current.Points.Count == oldPoints.Count &&
            current.Points.Zip(oldPoints).All(pair =>
                pair.First.X == pair.Second.X && pair.First.Y == pair.Second.Y && pair.First.Label == pair.Second.Label))
            return;
        while (contracted.Points.Count > 0)
            HavenRichNotesOps.RemoveGraphPoint(rich, page.Id, contractBlock.Id, 0);
        foreach (var point in current.Points)
            HavenRichNotesOps.AddGraphPoint(rich, page.Id, contractBlock.Id, point.X, point.Y, point.Label);
    }

    private static HavenRichBaseline ParseBaseline(string value) =>
        value?.ToLowerInvariant() switch
        {
            "subscript" => HavenRichBaseline.Subscript,
            "superscript" => HavenRichBaseline.Superscript,
            _ => HavenRichBaseline.Normal
        };

    private static HavenRichAlignment ParseAlignment(string value) =>
        value?.ToLowerInvariant() switch
        {
            "left" => HavenRichAlignment.Left,
            "center" => HavenRichAlignment.Center,
            "right" => HavenRichAlignment.Right,
            "justify" => HavenRichAlignment.Justify,
            _ => HavenRichAlignment.Inherit
        };

    private static HavenRichCellVerticalAlignment ParseCellV(string value) =>
        value?.ToLowerInvariant() switch
        {
            "top" => HavenRichCellVerticalAlignment.Top,
            "middle" => HavenRichCellVerticalAlignment.Middle,
            "bottom" => HavenRichCellVerticalAlignment.Bottom,
            _ => HavenRichCellVerticalAlignment.Inherit
        };

    private static HavenRichBorderStyle ParseBorderStyle(string value) =>
        value?.ToLowerInvariant() switch
        {
            "none" => HavenRichBorderStyle.None,
            "solid" => HavenRichBorderStyle.Solid,
            "dashed" => HavenRichBorderStyle.Dashed,
            "dotted" => HavenRichBorderStyle.Dotted,
            _ => HavenRichBorderStyle.Inherit
        };

    private static bool TrySplitItemId(string id, out string parentId, out string itemId)
    {
        var index = id.IndexOf(':');
        if (index > 0 && index < id.Length - 1)
        {
            parentId = id[..index];
            itemId = id[(index + 1)..];
            return true;
        }
        parentId = string.Empty;
        itemId = string.Empty;
        return false;
    }

    private static string NewBlockId(HavenRichPage page)
    {
        string id;
        do { id = "block-" + Guid.NewGuid().ToString("N")[..12]; }
        while (page.Blocks.Any(b => b.Id == id));
        return id;
    }

    private static string NewItemId(HavenRichBlock block)
    {
        string id;
        do { id = "item-" + Guid.NewGuid().ToString("N")[..12]; }
        while (block.Items.Any(i => i.Id == id));
        return id;
    }

    private static RichBoardBlock NewViewBlock(string id, RichBoardBlock source) => new()
    {
        Id = id,
        Kind = source.Kind,
        Text = source.Text,
        StyleId = source.StyleId,
        IsChecked = source.IsChecked,
        Level = source.Level,
        Bold = source.Bold,
        Italic = source.Italic,
        Underline = source.Underline,
        Strike = source.Strike,
        Baseline = source.Baseline,
        FontFamily = source.FontFamily,
        FontSize = source.FontSize,
        Foreground = source.Foreground,
        Background = source.Background,
        Alignment = source.Alignment,
        LineSpacing = source.LineSpacing,
        SpaceBefore = source.SpaceBefore,
        SpaceAfter = source.SpaceAfter,
        IndentLevel = source.IndentLevel,
        TableCells = new Dictionary<string, string>(source.TableCells, StringComparer.Ordinal),
        TableStyle = new RichTableStyleView
        {
            Background = source.TableStyle.Background,
            BorderColor = source.TableStyle.BorderColor,
            BorderWidth = source.TableStyle.BorderWidth,
            BorderStyle = source.TableStyle.BorderStyle,
            CornerRadius = source.TableStyle.CornerRadius,
            AlternatingRows = source.TableStyle.AlternatingRows,
            HasHeaderRow = source.TableStyle.HasHeaderRow,
            HasHeaderColumn = source.TableStyle.HasHeaderColumn,
            Width = source.TableStyle.Width,
            Alignment = source.TableStyle.Alignment
        },
        CellStyles = source.CellStyles.ToDictionary(
            kv => kv.Key,
            kv => new RichCellStyleView
            {
                AlignH = kv.Value.AlignH,
                AlignV = kv.Value.AlignV,
                Background = kv.Value.Background,
                Foreground = kv.Value.Foreground,
                Bold = kv.Value.Bold,
                Italic = kv.Value.Italic,
                Underline = kv.Value.Underline,
                Baseline = kv.Value.Baseline
            }, StringComparer.Ordinal),
        TableRows = source.TableRows,
        TableCols = source.TableCols,
        ColumnWidths = [.. source.ColumnWidths],
        RowHeights = [.. source.RowHeights],
        Image = source.Image,
        Divider = source.Divider,
        Graph = source.Graph,
        AttachmentId = source.AttachmentId,
        AttachmentName = source.AttachmentName,
        AttachmentSize = source.AttachmentSize,
        InkStrokeCount = source.InkStrokeCount
    };

    /// <summary>
    /// Only one logical authoring surface and no other mutation may extend an undo group. A rich
    /// paragraph's text and deterministically updated styled runs are one surface, as is the text
    /// of one visible canonical table cell. Everything else (formatting, placement, structure,
    /// styles, ink, different surfaces) retains its independent undo boundary.
    /// </summary>
    /// <remarks>The adapter holds its merge gate, so the canonical document used to identify a cell
    /// is the same one the pending delta will edit. The session owns the existing time window.</remarks>
    public static string? SingleTextSurfaceGroup(RichBoardDocument submitted, RichBoardDocument baseline,
        HavenRichNotes rich)
    {
        var walk = new TextGroupWalker(rich);
        walk.Visit(JsonNode.Parse(WorkerJson(baseline)), JsonNode.Parse(WorkerJson(submitted)),
            SurfaceNode.Document, "document", pageId: null);
        return walk.Qualified && walk.Scope is not null ? "text-edit:" + walk.Scope : null;
    }

    // Only these actual editor containers may own an authoring text surface. A nested metadata
    // object's coincidentally named "text" or "title" is not a typing operation.
    private enum SurfaceNode { Document, Section, Page, Block }

    private sealed class TextGroupWalker(HavenRichNotes rich)
    {
        internal bool Qualified = true;
        internal string? Scope;

        private void Record(string scope)
        {
            if (Scope is not null) Qualified = false;
            else Scope = scope;
        }

        private static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String
            ? node.GetValue<string>() : null;

        // IDs may legally contain punctuation. Length-prefix each component to avoid group-key
        // collisions between distinct page/block/cell identities.
        private static string Segment(string id) => $"{id.Length}:{id}";

        internal void Visit(JsonNode? before, JsonNode? after, SurfaceNode kind, string scope, string? pageId)
        {
            if (!Qualified || JsonNode.DeepEquals(before, after)) return;
            if (before is not JsonObject left || after is not JsonObject right || left.Count != right.Count)
            { Qualified = false; return; }
            if (kind != SurfaceNode.Document)
            {
                var id = Text(right["id"]);
                if (string.IsNullOrEmpty(id) || Text(left["id"]) != id)
                { Qualified = false; return; }
                scope += $"/{kind}:{Segment(id)}";
                if (kind == SurfaceNode.Page) pageId = id;
            }

            foreach (var pair in left)
            {
                if (!right.TryGetPropertyValue(pair.Key, out var other))
                { Qualified = false; return; }
                if (JsonNode.DeepEquals(pair.Value, other)) continue;
                if ((kind == SurfaceNode.Document || kind == SurfaceNode.Section || kind == SurfaceNode.Page)
                    && pair.Key == "title" && Text(pair.Value) is not null && Text(other) is not null)
                    Record(scope + "/title");
                else if (kind == SurfaceNode.Block && pair.Key == "text" &&
                    Text(pair.Value) is not null && Text(other) is not null)
                    Record(scope + "/text");
                else if (kind == SurfaceNode.Block && pair.Key == "runs" && IsMirroredTextReplacement(left, right))
                {
                    // The accompanying changed block text is counted separately above. This exact
                    // derived mirror neither introduces a second surface nor relaxes style checks.
                }
                else if (kind == SurfaceNode.Block && pair.Key == "tableCells" && pageId is not null &&
                    TryVisibleCell(left, right, pageId, out var cellId))
                    Record(scope + "/cell:" + Segment(cellId) + "/text");
                else if (kind == SurfaceNode.Document && pair.Key == "sections")
                    VisitChildren(pair.Value, other, SurfaceNode.Section, scope, pageId);
                else if (kind == SurfaceNode.Section && pair.Key == "pages")
                    VisitChildren(pair.Value, other, SurfaceNode.Page, scope, pageId);
                else if (kind == SurfaceNode.Page && pair.Key == "blocks")
                    VisitChildren(pair.Value, other, SurfaceNode.Block, scope, pageId);
                else Qualified = false;
                if (!Qualified) return;
            }
        }

        private void VisitChildren(JsonNode? before, JsonNode? after, SurfaceNode kind, string scope, string? pageId)
        {
            if (before is not JsonArray left || after is not JsonArray right || left.Count != right.Count)
            { Qualified = false; return; }
            for (var index = 0; index < left.Count && Qualified; index++)
                Visit(left[index], right[index], kind, scope, pageId);
        }

        private static bool IsMirroredTextReplacement(JsonObject left, JsonObject right)
        {
            var kind = Text(left["kind"]);
            var next = Text(right["text"]);
            if (kind is not ("paragraph" or "heading") || Text(right["kind"]) != kind ||
                next is null || next == Text(left["text"])) return false;
            var previous = left.Deserialize<RichBoardBlock>(WorkerJsonOptions);
            if (previous is null || previous.Runs.Count == 0 || !BoardTextRanges.Matches(previous)) return false;
            BoardTextRanges.ReplaceText(previous, next);
            // Compare the complete array, not just concatenated text. The existing replacement
            // rule must reproduce every run boundary, all formatting, and the submitted text.
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(previous.Runs, WorkerJsonOptions), right["runs"]);
        }

        private bool TryVisibleCell(JsonObject left, JsonObject right, string pageId, out string cellId)
        {
            cellId = string.Empty;
            if (Text(left["kind"]) != "table" || Text(right["kind"]) != "table" ||
                left["tableCells"] is not JsonObject prior || right["tableCells"] is not JsonObject next ||
                prior.Count != next.Count) return false;
            string? coordinate = null;
            foreach (var pair in prior)
            {
                if (!next.TryGetPropertyValue(pair.Key, out var value) ||
                    Text(pair.Value) is null || Text(value) is null) return false;
                if (JsonNode.DeepEquals(pair.Value, value)) continue;
                if (coordinate is not null) return false;
                coordinate = pair.Key;
            }
            if (coordinate is null) return false;

            // Coordinate dictionaries are view data; the history identity belongs to the existing
            // rich contract. Never infer it from the coordinate or group text in a covered slot.
            var block = rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == pageId)
                ?.Blocks.FirstOrDefault(candidate => candidate.Id == Text(left["id"]));
            if (block?.Kind != HavenRichBlockKind.Table || block.Table is not { } table ||
                !TryCellPosition(coordinate, table, out var row, out var col) || coordinate != $"{row},{col}" ||
                left["tableRows"]?.GetValue<int>() != table.Rows.Count ||
                table.Rows.Any(r => r.Cells.Count != left["tableCols"]?.GetValue<int>()) ||
                left["cellSpans"] is not JsonObject spans || spans[coordinate] is not JsonObject span)
                return false;
            var cell = table.Rows[row].Cells[col];
            if (string.IsNullOrEmpty(cell.Id) || cell.CoveredByCellId is not null || span["coveredByCellId"] is not null ||
                cell.RowSpan != span["rowSpan"]?.GetValue<int>() || cell.ColumnSpan != span["columnSpan"]?.GetValue<int>() ||
                cell.Text != Text(prior[coordinate])) return false;
            cellId = cell.Id;
            // Visit still requires every other submitted view field (styles, span flags, dimensions,
            // widths and heights, layout, all other cells and blocks) to equal the baseline.
            return true;
        }
    }

    private static readonly JsonSerializerOptions WorkerJsonOptions = new(JsonSerializerDefaults.Web);
    private static string WorkerJson(RichBoardDocument document) => JsonSerializer.Serialize(document, WorkerJsonOptions);
}


/// <summary>Pure operations over the EXISTING persisted rich-run fields. No
/// document, store, history, layout or input engine lives here.</summary>
internal static class BoardTextRanges
{
    internal static HavenRichTextRun Copy(HavenRichTextRun run, string? text = null) => new()
    {
        Text = text ?? run.Text, Bold = run.Bold, Italic = run.Italic,
        Underline = run.Underline, StrikeThrough = run.StrikeThrough, Baseline = run.Baseline,
        FontFamily = run.FontFamily, FontSize = run.FontSize,
        Foreground = run.Foreground, Background = run.Background
    };
    internal static List<HavenRichTextRun> Copy(IEnumerable<HavenRichTextRun> runs) => runs.Select(run => Copy(run)).ToList();
    internal static bool Matches(RichBoardBlock block) => block.Runs.Count == 0 ||
        string.Concat(block.Runs.Select(run => run.Text)) == block.Text;
    internal static (List<HavenRichTextRun> Left, List<HavenRichTextRun> Right) SplitAt(
        IReadOnlyList<HavenRichTextRun> runs, string text, int caretIndex)
    {
        if (runs.Count == 0) return ([], []);
        if (!string.Equals(string.Concat(runs.Select(run => run.Text)), text, StringComparison.Ordinal))
            return ([], []);
        var left = new List<HavenRichTextRun>();
        var right = new List<HavenRichTextRun>();
        var offset = 0;
        foreach (var run in runs)
        {
            var split = Math.Clamp(caretIndex - offset, 0, run.Text.Length);
            if (split > 0) left.Add(Copy(run, run.Text[..split]));
            if (split < run.Text.Length) right.Add(Copy(run, run.Text[split..]));
            offset += run.Text.Length;
        }
        return (left, right);
    }
    internal static bool Enabled(HavenRichTextRun run, BoardTextFormat format) => format switch
    {
        BoardTextFormat.Bold => run.Bold, BoardTextFormat.Italic => run.Italic,
        BoardTextFormat.Underline => run.Underline, BoardTextFormat.StrikeThrough => run.StrikeThrough,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
    internal static void Set(HavenRichTextRun run, BoardTextFormat format, bool value)
    {
        switch (format)
        {
            case BoardTextFormat.Bold: run.Bold = value; break;
            case BoardTextFormat.Italic: run.Italic = value; break;
            case BoardTextFormat.Underline: run.Underline = value; break;
            case BoardTextFormat.StrikeThrough: run.StrikeThrough = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }
    internal static List<HavenRichTextRun> Selected(RichBoardBlock block, int start, int end)
    {
        var result = new List<HavenRichTextRun>();
        var runs = block.Runs.Count == 0 ? new List<HavenRichTextRun> { new() { Text = block.Text } } : block.Runs;
        var offset = 0;
        foreach (var run in runs)
        {
            if (offset < end && offset + run.Text.Length > start) result.Add(run);
            offset += run.Text.Length;
        }
        return result;
    }
    internal static BoardTextMark Mark(IReadOnlyList<HavenRichTextRun> runs, BoardTextFormat format) =>
        runs.Count == 0 ? BoardTextMark.Unavailable : runs.All(run => Enabled(run, format)) ? BoardTextMark.On
            : runs.Any(run => Enabled(run, format)) ? BoardTextMark.Mixed : BoardTextMark.Off;

    internal static List<HavenRichTextRun> Toggle(RichBoardBlock block, int start, int end, BoardTextFormat format)
    {
        var selected = Selected(block, start, end);
        if (selected.Count == 0) throw new InvalidOperationException("No actual text range is selected.");
        var enable = selected.Any(run => !Enabled(run, format));
        var runs = block.Runs.Count == 0 ? new List<HavenRichTextRun> { new() { Text = block.Text } } : block.Runs;
        var result = new List<HavenRichTextRun>(); var offset = 0;
        foreach (var run in runs)
        {
            var from = Math.Clamp(start - offset, 0, run.Text.Length);
            var to = Math.Clamp(end - offset, 0, run.Text.Length);
            if (to <= from) result.Add(Copy(run));
            else
            {
                if (from > 0) result.Add(Copy(run, run.Text[..from]));
                var middle = Copy(run, run.Text[from..to]); Set(middle, format, enable); result.Add(middle);
                if (to < run.Text.Length) result.Add(Copy(run, run.Text[to..]));
            }
            offset += run.Text.Length;
        }
        return result;
    }

    // Match the existing shared Write editor's prefix/suffix edit policy, but
    // retain this owner's complete rich-run fields (including Baseline).
    internal static void ReplaceText(RichBoardBlock block, string next)
    {
        if (block.Runs.Count == 0 || !Matches(block)) { block.Text = next; return; }
        var old = block.Text; var prefix = 0; var suffix = 0;
        while (prefix < Math.Min(old.Length, next.Length) && old[prefix] == next[prefix]) ++prefix;
        while (suffix < Math.Min(old.Length, next.Length) - prefix && old[^(suffix + 1)] == next[^(suffix + 1)]) ++suffix;
        var removedEnd = old.Length - suffix;
        var inserted = next.Substring(prefix, next.Length - prefix - suffix);
        var runs = Copy(block.Runs); var offset = 0; var target = runs.Count - 1; var local = 0; var found = false;
        for (var i = 0; i < runs.Count; ++i)
        {
            var run = runs[i]; var length = run.Text.Length;
            if (!found && prefix <= offset + length) { target = i; local = Math.Clamp(prefix - offset, 0, length); found = true; }
            var from = Math.Max(prefix, offset); var to = Math.Min(removedEnd, offset + length);
            if (to > from) run.Text = run.Text.Remove(from - offset, to - from);
            offset += length;
        }
        if (inserted.Length > 0) runs[target].Text = runs[target].Text.Insert(Math.Min(local, runs[target].Text.Length), inserted);
        block.Text = next; block.Runs = runs;
    }
}
