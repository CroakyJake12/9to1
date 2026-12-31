using Avalonia.Controls;
using Avalonia.Input;
using CakeOS.Apps.Boards.Contract;
using Haven.Core;
using HavenOS.Apps.Canvas;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace CakeOS.Apps.Boards.App;

public sealed partial class BoardsViewModel
{
    private sealed record ClipboardOwner(Control Root, Guid Document, HomeProductivityEngine Engine,
        Func<bool> Current, Func<Task> Demand, CancellationToken Lifetime)
    {
        public Task Work { get; set; } = Task.CompletedTask;
    }

    private ClipboardOwner? _clipboard;
    internal void BindWorkClipboard(Control root, Guid documentId, HomeProductivityEngine engine,
        Func<bool> current, Func<Task> demandCurrent, CancellationToken lifetime) =>
        _clipboard = new(root, documentId, engine, current, demandCurrent, lifetime);

    internal Task SettleClipboardAsync(CancellationToken ct) =>
        _clipboard is { } clipboard ? clipboard.Work.WaitAsync(ct) : Task.CompletedTask;

    internal bool CanPasteBlocks => _clipboard is not null && CanEdit && IsEditMode && IsNativePage &&
        _session is ContractSessionAdapter;
    internal bool CanCopyBlock(string id) => CanPasteBlocks && FindBlock(id)?.Kind is
        "paragraph" or "heading" or "table" or "checklist" or "bulleted" or "numbered" or "drawing";

    internal bool RouteBlockClipboard(KeyEventArgs e)
    {
        if (_clipboard is not { } owner || !CanPasteBlocks || !owner.Current()) return false;
        if (IsDrawMode)
        {
            if (e.Source is TextBox || e.Key != Key.C || !CanCopyPageInk) return false;
            _ = CopyPageInkAsync();
            return true;
        }
        if (e.Key == Key.V && e.Source is not TextBox && PageBlocks.Count == 0 &&
            (ReferenceEquals(e.Source, owner.Root) || e.Source is Button { Name: "EmptyPageAdd" or "EmptyPagePaste" }))
        {
            _ = TransferBlockAsync("", copy: false);
            return true;
        }
        var field = e.Source as TextBox;
        if (field is not null)
        {
            // Titles, property inputs, search and other pickers must never act on
            // a board's last focused block. Cell text keeps its local selection.
            if (field.IsReadOnly || field.Name is not { } name) return false;
            var range = field.SelectionStart != field.SelectionEnd;
            if (name != "t_" + SelectedBlockId &&
                (range || !name.StartsWith("cell_" + SelectedBlockId + "_", StringComparison.Ordinal))) return false;
            if (!range && e.Key == Key.X) return false;
        }
        else if (!ReferenceEquals(e.Source, owner.Root)) return false;
        var id = SelectedBlockId;
        if (string.IsNullOrEmpty(id) || (e.Key is Key.C or Key.X && !CanCopyBlock(id))) return false;
        _ = TransferBlockAsync(id, e.Key is Key.C or Key.X, field, cut: e.Key == Key.X);
        return true;
    }

    internal bool CanCopyPageInk => IsDrawMode && CanPasteBlocks && CurrentPage().DrawingStrokeCount > 0;
    internal string InkCopyLabel => CurrentPage().SelectedInk.Length > 0 ? "Copy selected ink" : "Copy all ink";

    internal Task CopyPageInkAsync()
    {
        if (!CanCopyPageInk || _clipboard is not { } owner || !owner.Work.IsCompleted || !owner.Current())
            return Task.CompletedTask;
        return owner.Work = CopyPageInkCoreAsync(owner);
    }

    private async Task CopyPageInkCoreAsync(ClipboardOwner owner)
    {
        var token = owner.Lifetime;
        if (_session is not ContractSessionAdapter adapter || adapter.CapturePageTarget(SelectedPageId) is not { } target ||
            TopLevel.GetTopLevel(owner.Root) is not { Clipboard: { } clipboard } window) return;
        var selected = CurrentPage().SelectedInk;
        bool Current() => !token.IsCancellationRequested && owner.Current() && ReferenceEquals(owner, _clipboard) &&
            ReferenceEquals(TopLevel.GetTopLevel(owner.Root), window) && ReferenceEquals(_session, adapter) &&
            SelectedPageId == target.PageId && CanCopyPageInk && ReferenceEquals(selected, CurrentPage().SelectedInk) && adapter.IsCurrent(target);
        try
        {
            ShowEditIssue("");
            await owner.Demand();
            if (!Current()) return;
            var document = await adapter.GetDetachedContractDocumentAsync(token);
            if (!Current() || document.DocumentId != owner.Document || document.RichNotes is not { } notes) return;
            var page = notes.Sections.SelectMany(section => section.Pages).Single(p => p.Id == target.PageId);
            if (selected.Any(i => i < 0 || i >= page.Ink.Count)) return;
            var strokes = selected.Length > 0 ? selected.Select(i => page.Ink[i]).ToArray() : page.Ink.ToArray();
            var identity = WorkTransfer.Context("boards", owner.Document, target.Revision, "drawing.ink");
            var text = strokes.Length == 1 ? "Drawing" : $"Drawing with {strokes.Length} strokes";
            var bytes = await Task.Run(() => CopyPageInk(owner.Engine, identity, strokes, text, token), token);
            await owner.Demand();
            if (!Current()) { ShowEditIssue("The drawing changed. Select it again."); return; }
            await clipboard.SetDataAsync(WorkClipboard.Create(text, bytes));
            if (Current()) ShowEditIssue(strokes.Length == 1 ? "Stroke copied." : $"Copied {strokes.Length} strokes.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.Text.Json.JsonException)
        {
            if (!token.IsCancellationRequested) ShowEditIssue("Couldn’t copy the drawing. Try selecting a single stroke.");
        }
    }

    private static byte[] CopyPageInk(HomeProductivityEngine engine, HomeProductivityContext context,
        IReadOnlyList<HavenRichInkStroke> strokes, string text, CancellationToken token)
    {
        if (strokes.Count is < 1 or > CanvasSharedInkStrokeFactory.MaximumObjects ||
            strokes.Sum(stroke => (long)Math.Max(2, stroke.Points.Count)) > CanvasSharedInkStrokeFactory.MaximumSamples)
            throw new InvalidDataException("Choose a smaller drawing.");
        var points = strokes.SelectMany(stroke => stroke.Points);
        var left = points.Min(point => point.X);
        var top = points.Min(point => point.Y);
        var layer = Guid.NewGuid();
        var objects = new List<HomeProductivityObject>();
        foreach (var stroke in strokes)
        {
            token.ThrowIfCancellationRequested();
            var samples = stroke.Points.Select(point =>
                new RnotePointerSample(point.X - left, point.Y - top, point.Pressure)).ToList();
            if (samples.Count == 1) samples.Add(samples[0]);
            var highlighter = stroke.Tool == HavenRichInkTool.Highlighter;
            var style = new CanvasRnoteInkStyle(highlighter ? CanvasRnoteInkKind.Marker : CanvasRnoteInkKind.Solid,
                stroke.Color, stroke.Width, highlighter ? .42 : 1);
            var captured = CanvasSharedInkStrokeFactory.Capture(engine, context, layer, samples, style, 100000, 100000);
            objects.Add(engine.ParseBundle(captured.GetRawText()).Objects.Single());
        }
        return WorkTransfer.Encode(engine, context, objects, text);
    }

    internal Task TransferBlockAsync(string id, bool copy, TextBox? field = null,
        BoardsEngine.PasteFormat format = BoardsEngine.PasteFormat.Original, bool cut = false)
    {
        if (_clipboard is not { } owner || !owner.Work.IsCompleted) return Task.CompletedTask;
        return owner.Work = TransferCoreAsync(owner, id, copy, field, format, cut);
    }

    private static List<HavenRichBlock> ImportTransferredBlocks(IReadOnlyList<HomeProductivityObject> objects)
    {
        var result = new List<HavenRichBlock>();
        for (var i = 0; i < objects.Count; i++)
        {
            var item = objects[i];
            if (item.ObjectType == "drawing.vector")
            {
                var shape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                var frame = WorkShapeFrame.Read(item, shape).Fit(720, 720);
                result.Add(new HavenRichBlock
                {
                    Kind = HavenRichBlockKind.Drawing, Drawing = new BoardDrawing { Shape = shape },
                    Width = frame.Width, Height = frame.Height
                });
            }
            else if (item.ObjectType == "drawing.ink")
            {
                // One board block owns a group. Rebind the layer after Home
                // remints stroke identities. Keep coordinates, timing and brush.
                var layer = Guid.NewGuid();
                var drawing = new BoardDrawing();
                var remaining = CanvasSharedInkStrokeFactory.MaximumSamples;
                while (i < objects.Count && objects[i].ObjectType == "drawing.ink")
                {
                    var stroke = CanvasWorkContent.ReadInk(objects[i++]);
                    if (stroke.Samples.Count > remaining || stroke.Samples.Any(p =>
                        Math.Abs(p.X) > 100000 || Math.Abs(p.Y) > 100000))
                        throw new InvalidDataException("Choose a smaller group of strokes.");
                    remaining -= stroke.Samples.Count;
                    drawing.Ink.Add(stroke with { LayerId = layer });
                }
                i--;
                result.Add(new HavenRichBlock { Kind = HavenRichBlockKind.Drawing, Drawing = drawing });
            }
            else result.Add(BoardWorkContent.Import(WorkTransfer.ReadNotes(item)));
        }
        return result;
    }

    private async Task TransferCoreAsync(ClipboardOwner owner, string id, bool copy, TextBox? field,
        BoardsEngine.PasteFormat format, bool cut)
    {
        var ct = owner.Lifetime;
        var empty = !copy && !cut && field is null && id.Length == 0 && PageBlocks.Count == 0;
        if (ct.IsCancellationRequested || !owner.Current() || !CanPasteBlocks ||
            _session is not ContractSessionAdapter adapter || !empty && FindBlock(id) is null ||
            adapter.CapturePageTarget(SelectedPageId) is not { } target) return;
        var pageId = SelectedPageId;
        var epoch = Interlocked.Read(ref _insertionOperationEpoch);
        var selectionEpoch = Interlocked.Read(ref _clipboardSelectionEpoch);
        var selection = SelectedBlockId;
        var start = field?.SelectionStart;
        var end = field?.SelectionEnd;
        var from = Math.Min(start ?? 0, end ?? 0);
        var to = Math.Max(start ?? 0, end ?? 0);
        var removal = cut && from == to ? adapter.CaptureBlockAction(pageId, id) : null;
        if (cut && from == to && (removal is null || PageBlocks.Count <= 1 || !AllowDatabaseStructureChange()))
        { ShowEditIssue("Select the text to cut or choose a different block."); return; }
        var window = TopLevel.GetTopLevel(owner.Root);
        if (window?.Clipboard is not { } clipboard)
        { ShowEditIssue("The clipboard is unavailable in this window."); return; }
        var cutOrigin = cut ? window.FocusManager?.GetFocusedElement() : null;
        bool Active() => !ct.IsCancellationRequested && CanEdit && IsEditMode &&
            SelectedPageId == pageId && selection == SelectedBlockId &&
            Interlocked.Read(ref _insertionOperationEpoch) == epoch &&
            Interlocked.Read(ref _clipboardSelectionEpoch) == selectionEpoch;
        bool Current() => Active() && owner.Current() && ReferenceEquals(TopLevel.GetTopLevel(owner.Root), window) &&
            (field is null || field.IsFocused && field.SelectionStart == start && field.SelectionEnd == end) &&
            adapter.IsCurrent(target);
        try
        {
            ShowEditIssue("");
            await owner.Demand();
            if (!Current()) { ShowEditIssue("The block changed. Choose it again."); return; }
            var identity = WorkTransfer.Context("boards", owner.Document, target.Revision, "drawing.vector", "drawing.ink");
            var split = id.Split(':', 2);
            if (copy)
            {
                var document = await adapter.GetDetachedContractDocumentAsync(ct);
                if (!Current() || document.DocumentId != owner.Document || document.RichNotes is not { } notes)
                { ShowEditIssue("The selection changed. Copy it again."); return; }
                var page = notes.Sections.SelectMany(section => section.Pages).Single(p => p.Id == pageId);
                var source = page.Blocks.Single(b => b.Id == split[0]);
                string text;
                IReadOnlyList<HomeProductivityObject> objects;
                if (source.Kind == HavenRichBlockKind.Drawing && source.Drawing is { } drawing)
                {
                    if (field is not null || split.Length > 1) return;
                    objects = drawing.Shape is { } shape ? [new WorkShapeFrame(source.Width, source.Height).Project(shape)] :
                        drawing.Ink.Select(stroke => CanvasWorkContent.Stroke(owner.Engine, stroke)).ToArray();
                    text = drawing.Shape?.Name ?? "Drawing";
                }
                else
                {
                    var selected = BoardWorkContent.Export(source, notes.Styles.FirstOrDefault(s => s.Id == source.StyleId),
                        split.Length == 2 ? split[1] : null);
                    if (from != to && field is not null)
                    {
                        if (field.Text != source.PlainText || to > source.PlainText.Length)
                        { ShowEditIssue("The text changed. Select it again."); return; }
                        selected = DocumentTextEdit.Fragment(selected, from, to);
                        if (from != 0 || to != source.PlainText.Length)
                        {
                            selected.Kind = NotesBlockKind.Paragraph;
                            selected.StyleId = "normal";
                        }
                    }
                    text = WorkTransfer.PlainText(selected);
                    objects = [WorkTransfer.Project(selected)];
                }
                var bytes = WorkTransfer.Encode(owner.Engine, identity, objects, text);
                await owner.Demand();
                if (!Current()) return;
                await clipboard.SetDataAsync(WorkClipboard.Create(text, bytes));
                if (!cut) return;
                await owner.Demand();
                if (!Current()) { ShowEditIssue("Copied. The board changed, so nothing was removed."); return; }
                if (field is not null && from != to)
                {
                    if (!field.IsReadOnly && field.SelectedText == text) field.SelectedText = string.Empty;
                    else ShowEditIssue("Copied. Select the text again to remove it.");
                    return;
                }
                var result = await adapter.ApplyBlockActionAsync(removal!, BoardBlockAction.Delete,
                    () => Active() && !HasUnsettledDatabaseWork, ct);
                if (!result.Applied) { ShowEditIssue("Copied. The block could not be removed."); return; }
                // A cut removes the focused control. Transfer focus to the
                // stable document first, so Undo still has its original route.
                if (cutOrigin is not null && ReferenceEquals(window.FocusManager?.GetFocusedElement(), cutOrigin) &&
                    owner.Current() && owner.Root.IsKeyboardFocusWithin &&
                    ReferenceEquals(TopLevel.GetTopLevel(owner.Root), window))
                    owner.Root.Focus();
                _selectedBlockId = result.SelectedBlockId ?? "";
                InvalidateTextRange();
                RefreshAfterEdit();
                return;
            }

            using var data = await clipboard.TryGetDataAsync();
            if (!Current()) return;
            if (data is null) { ShowEditIssue("Copy a block or some text first."); return; }
            var raw = format == BoardsEngine.PasteFormat.Original ? await WorkClipboard.ReadAsync(data) : null;
            if (!Current()) return;
            List<HavenRichBlock> additions;
            if (raw is null)
            {
                var text = await data.TryGetTextAsync();
                if (!Current()) return;
                if (string.IsNullOrEmpty(text) || text.Length > 500_000)
                { ShowEditIssue("Copy a shorter text selection or a compatible block."); return; }
                if (field is not null)
                {
                    await owner.Demand();
                    if (!Current() || field.IsReadOnly) return;
                    field.SelectedText = text;
                    return;
                }
                additions = format == BoardsEngine.PasteFormat.Original
                    ? [BoardWorkContent.Import(NotesBlock.CreateParagraph(text))]
                    : await BoardsEngine.ImportAsync(format, pageId, text, ct);
                if (!Current()) { ShowEditIssue("The page changed. Paste again."); return; }
            }
            else
            {
                var objects = WorkTransfer.Decode(owner.Engine, raw, identity);
                additions = ImportTransferredBlocks(objects);
            }
            if (field is not null && field.Name == "t_" + id &&
                additions is [{ Kind: HavenRichBlockKind.Paragraph, StyleId: "normal" } paragraph] &&
                field.Text is { } originalText)
            {
                await owner.Demand();
                if (!Current() || field.IsReadOnly || field.Text != originalText) return;
                var inserted = await adapter.ApplyPageEditAsync(target, Active, (notes, page) =>
                {
                    var block = page.Blocks.Single(b => b.Id == id);
                    if (block.PlainText != originalText || to > originalText.Length)
                        throw new InvalidOperationException("The text changed.");
                    List<HavenRichTextRun> existing = block.Runs.Count == 0
                        ? [new HavenRichTextRun { Text = originalText }] : block.Runs;
                    var (left, tail) = BoardTextRanges.SplitAt(existing, originalText, from);
                    var (_, right) = BoardTextRanges.SplitAt(tail, originalText[from..], to - from);
                    if (string.Concat(existing.Select(r => r.Text)) != originalText)
                        throw new InvalidOperationException("The text formatting changed.");
                    HavenRichNotesOps.SetBlockRuns(notes, pageId, id, [.. left, .. paragraph.Runs, .. right]);
                }, ct);
                if (inserted)
                {
                    _pendingTextFocus = (pageId, id, from + paragraph.PlainText.Length);
                    RefreshAfterEdit();
                }
                else ShowEditIssue("The text changed. Select it again.");
                return;
            }
            if (from != to)
            { ShowEditIssue("To paste this block, click where you want it without selecting text."); return; }
            var snapshot = await adapter.GetDetachedContractDocumentAsync(ct);
            if (!Current() || snapshot.DocumentId != owner.Document || snapshot.RichNotes is not { } original)
            { ShowEditIssue("The board changed. Choose the insertion point again."); return; }
            var destination = original.Sections.SelectMany(section => section.Pages).Single(p => p.Id == pageId);
            var anchor = destination.Blocks.FindIndex(b => b.Id == split[0]);
            if (empty ? destination.Blocks.Count != 0 : anchor < 0)
            { ShowEditIssue("Choose a block to paste below."); return; }
            // A new native page begins with one unformatted paragraph. Pasting
            // into that field replaces it. The explicit Paste below action
            // keeps the anchor even if the user intentionally left it blank.
            bool Starter(HavenRichPage page) =>
                page.Blocks is [{ Kind: HavenRichBlockKind.Paragraph, Layout: HavenRichBlockLayouts.Flow,
                    StyleId: "normal", PlainText.Length: 0, Runs.Count: 0, Items.Count: 0,
                    Attachment: null, Table: null, Database: null, Tabber: null, Image: null,
                    Drawing: null, Graph: null, Divider: null, IndentLevel: -1, LineSpacing: 0,
                    Alignment: HavenRichAlignment.Inherit, SpaceBefore: 0, SpaceAfter: 0 } first] && first.Id == id;
            var replace = field is not null && field.Name == "t_" + id &&
                string.IsNullOrEmpty(field.Text) && Starter(destination);
            if (replace)
            {
                await BoardsEngine.DeleteAsync(destination, id, ct);
                if (!Current()) { ShowEditIssue("The page changed. Paste again."); return; }
                destination.Blocks.RemoveAt(0);
                additions[0].Id = id;
                anchor = -1;
            }
            var at = await BoardsEngine.InsertIndexAsync(destination, anchor + 1, additions, ct);
            await owner.Demand();
            if (!Current()) { ShowEditIssue("The board changed. Choose the insertion point again."); return; }
            var applied = await adapter.ApplyPageEditAsync(target, Active, (notes, page) =>
            {
                if (replace)
                {
                    if (!Starter(page)) throw new InvalidOperationException("The paragraph changed.");
                    page.Blocks.RemoveAt(0);
                }
                if (empty || replace ? at != 0 || page.Blocks.Count != 0 :
                    at < 1 || at > page.Blocks.Count || page.Blocks[at - 1].Id != split[0])
                    throw new InvalidOperationException("Block changed.");
                page.Blocks.InsertRange(at, additions);
                for (var i = at; i < page.Blocks.Count; i++) page.Blocks[i].Order = i;
                HavenRichNotesOps.TouchNotes(notes);
            }, ct);
            if (!applied) { ShowEditIssue("The insertion point changed. Try pasting again."); return; }
            if (!ct.IsCancellationRequested && CanEdit && SelectedPageId == pageId)
            {
                var first = additions[0];
                _selectedBlockId = first.Items.Count > 0 ? first.Id + ":" + first.Items[0].Id : first.Id;
                RefreshAfterEdit();
            }
        }
        catch (BoardEngineException error) { ShowEditIssue(error.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (OperationCanceledException) { ShowEditIssue("Clipboard operation cancelled."); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException or
            UnauthorizedAccessException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            ShowEditIssue(copy ? "Couldn’t copy this block. Check the selection and your access."
                : "This selection can’t be pasted here. Check the page and try a smaller selection.");
        }
    }
}
