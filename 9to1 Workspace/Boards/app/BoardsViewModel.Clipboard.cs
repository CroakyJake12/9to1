using Avalonia.Controls;
using Avalonia.Input;
using CakeOS.Apps.Boards.Contract;
using Haven.Core;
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
        "paragraph" or "heading" or "table" or "checklist" or "bulleted" or "numbered";

    internal bool RouteBlockClipboard(KeyEventArgs e)
    {
        if (_clipboard is not { } owner || !CanPasteBlocks || !owner.Current() || IsDrawMode) return false;
        var field = e.Source as TextBox;
        if (field is not null)
        {
            // Keep ordinary text selection local. Titles, property inputs, search and
            // other app pickers must never act on a board's last focused block.
            if (field.IsReadOnly || field.SelectionStart != field.SelectionEnd ||
                field.Name is not { } name || name != "t_" + SelectedBlockId &&
                !name.StartsWith("cell_" + SelectedBlockId + "_", StringComparison.Ordinal)) return false;
        }
        else if (!ReferenceEquals(e.Source, owner.Root)) return false;
        var id = SelectedBlockId;
        if (string.IsNullOrEmpty(id) || e.Key == Key.C && !CanCopyBlock(id)) return false;
        _ = TransferBlockAsync(id, e.Key == Key.C, field);
        return true;
    }

    internal Task TransferBlockAsync(string id, bool copy, TextBox? field = null,
        BoardsEngine.PasteFormat format = BoardsEngine.PasteFormat.Original)
    {
        if (_clipboard is not { } owner || !owner.Work.IsCompleted) return Task.CompletedTask;
        return owner.Work = TransferCoreAsync(owner, id, copy, field, format);
    }

    private async Task TransferCoreAsync(ClipboardOwner owner, string id, bool copy, TextBox? field,
        BoardsEngine.PasteFormat format)
    {
        var ct = owner.Lifetime;
        if (ct.IsCancellationRequested || !owner.Current() || !CanPasteBlocks ||
            _session is not ContractSessionAdapter adapter || FindBlock(id) is null ||
            adapter.CapturePageTarget(SelectedPageId) is not { } target) return;
        var pageId = SelectedPageId;
        var epoch = Interlocked.Read(ref _insertionOperationEpoch);
        var selectionEpoch = Interlocked.Read(ref _clipboardSelectionEpoch);
        var selection = SelectedBlockId;
        var start = field?.SelectionStart;
        var end = field?.SelectionEnd;
        var window = TopLevel.GetTopLevel(owner.Root);
        if (window?.Clipboard is not { } clipboard)
        { ShowEditIssue("The clipboard is unavailable in this window."); return; }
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
            var identity = WorkTransfer.Context("boards", owner.Document, target.Revision);
            var split = id.Split(':', 2);
            if (copy)
            {
                var document = await adapter.GetDetachedContractDocumentAsync(ct);
                if (!Current() || document.DocumentId != owner.Document || document.RichNotes is not { } notes)
                { ShowEditIssue("The selection changed. Copy it again."); return; }
                var page = notes.Sections.SelectMany(section => section.Pages).Single(p => p.Id == pageId);
                var source = page.Blocks.Single(b => b.Id == split[0]);
                var selected = BoardWorkContent.Export(source, notes.Styles.FirstOrDefault(s => s.Id == source.StyleId),
                    split.Length == 2 ? split[1] : null);
                var text = WorkTransfer.PlainText(selected);
                var bytes = WorkTransfer.Encode(owner.Engine, identity, [WorkTransfer.Project(selected)], text);
                await owner.Demand();
                if (!Current()) return;
                await clipboard.SetDataAsync(WorkClipboard.Create(text, bytes));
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
                additions = objects.Select(WorkTransfer.ReadNotes).Select(BoardWorkContent.Import).ToList();
            }
            var snapshot = await adapter.GetDetachedContractDocumentAsync(ct);
            if (!Current() || snapshot.DocumentId != owner.Document || snapshot.RichNotes is not { } original)
            { ShowEditIssue("The board changed. Choose the insertion point again."); return; }
            var destination = original.Sections.SelectMany(section => section.Pages).Single(p => p.Id == pageId);
            var anchor = destination.Blocks.FindIndex(b => b.Id == split[0]);
            if (anchor < 0) { ShowEditIssue("Choose a block to paste below."); return; }
            var at = await BoardsEngine.InsertIndexAsync(destination, anchor + 1, additions, ct);
            await owner.Demand();
            if (!Current()) { ShowEditIssue("The board changed. Choose the insertion point again."); return; }
            var applied = await adapter.ApplyPageEditAsync(target, Active, (notes, page) =>
            {
                if (at < 1 || at > page.Blocks.Count || page.Blocks[at - 1].Id != split[0])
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
