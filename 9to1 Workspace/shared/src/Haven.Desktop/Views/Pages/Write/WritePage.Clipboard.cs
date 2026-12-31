using Avalonia.Controls;
using Avalonia.Input;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Apps.Canvas;

namespace Haven.Desktop.Views.Pages.Write;

internal enum WriteClipboardCommand { Copy, CopyBlock, CopyPageDrawing, Cut, Paste, PasteText }

internal sealed partial class WriteDocumentSurface
{
    internal event Action<WriteClipboardCommand>? ClipboardRequested;
    // Repository save receipts update Document.UpdatedAt without touching text.
    // Only editor mutations (including undo and redo) invalidate in-flight commands.
    private long _editRevision;
    internal void RecordEdit() => _editRevision++;
    internal sealed record ClipboardTarget(WriteDocumentEditor Editor, long EditRevision,
        WriteDocumentPosition Caret, WriteDocumentPosition? Anchor, Guid? Block, Guid? Cell, int CellCaret,
        (Guid CellId, int Start, int Length)? CellSelection, WriteEditingMode Mode, bool Frozen)
    {
        internal bool Formatted => !Frozen && Cell is null && Mode == WriteEditingMode.Edit;
    }

    internal ClipboardTarget? GetTarget() => _editor is null || _retiring ? null :
        new(_editor, _editRevision, _editor.DocumentCaret, _editor.DocumentAnchor,
            _editor.SelectedBlockId, ActiveTableCell()?.Id, _tableCellCaret, _tableCellSelection, _editor.Mode, _frozen);

    internal bool RequestClipboard(WriteClipboardCommand command)
    {
        if (_frozen && command is not (WriteClipboardCommand.Copy or WriteClipboardCommand.CopyBlock)) return true;
        if (ClipboardRequested is not { } send) return false;
        send(command);
        return true;
    }

    internal void FinishBlockPaste()
    {
        _activeTableCellId = null;
        _tableCellSelection = null;
        _tableCellCaret = 0;
        RefreshAfterEdit();
    }

    internal void RefreshAfterEdit()
    {
        InvalidateDocument();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed partial class WritePage
{
    private static DataFormat<byte[]> HtmlFormat => WorkClipboard.Html;

    private static HomeProductivityContext TransferContext(WriteDocumentSurface.ClipboardTarget target) =>
        WorkTransfer.Context("write", target.Editor.Document.Id, target.Editor.Document.Version,
            "drawing.vector", "drawing.ink");

    private bool StillEditing(WriteDocumentSurface.ClipboardTarget target, TopLevel owner) =>
        CanPublishOriginal && IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner)
        && ReferenceEquals(_route.Document, target.Editor.Document) && _route.DocumentSurface.GetTarget() == target;

    private void OnDocumentClipboard(WriteClipboardCommand command) => RunOriginalEvent(async () =>
    {
        var surface = _route.DocumentSurface;
        if (TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } owner || surface.GetTarget() is not { } target)
        {
            Publish(() => _route.SetStatus("The clipboard isn't available in this window."));
            return;
        }

        if (command == WriteClipboardCommand.CopyPageDrawing)
        {
            if (_route.PageDrawingId is not { } pageId || _sharedInkEngine is not { } sharedInk ||
                target.Editor.CapturePageSharedInk(pageId) is not { Bundles.Count: > 0 } pageDrawing) return;
            try
            {
                var strokes = pageDrawing.Bundles.SelectMany(bundle => sharedInk.ParseBundle(bundle.GetRawText()).Objects).ToArray();
                var bytes = WorkTransfer.Encode(sharedInk, TransferContext(target), strokes, "Drawing");
                if (!StillEditing(target, owner) || !target.Editor.IsPageSharedInkCurrent(pageDrawing)) return;
                await ObserveOriginalAsync(() => clipboard.SetDataAsync(WorkClipboard.Create("Drawing", bytes)));
                if (StillEditing(target, owner)) Publish(() => _route.SetStatus("Drawing copied."));
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            { Publish(() => _route.SetStatus("Choose a smaller drawing to copy.")); }
            return;
        }

        if (command is WriteClipboardCommand.Copy or WriteClipboardCommand.CopyBlock or WriteClipboardCommand.Cut)
        {
            var selected = target.Editor.SelectedBlock;
            var text = surface.Copy();
            var whole = command == WriteClipboardCommand.CopyBlock ||
                string.IsNullOrEmpty(text) && selected?.Kind is NotesBlockKind.Table or NotesBlockKind.Shape or
                    NotesBlockKind.List or NotesBlockKind.Canvas;
            if (whole && command == WriteClipboardCommand.Cut && (target.Cell is not null || !target.Formatted))
            {
                Publish(() => _route.SetStatus("Select the cell text you want to cut."));
                return;
            }
            if (whole && selected is null || !whole && string.IsNullOrEmpty(text)) return;
            IReadOnlyList<NotesBlock> blocks = whole ? [selected!] :
                target.Cell is null && text!.Length <= 500_000 ? target.Editor.CopySelectionBlocks() : [];
            var html = !whole && blocks.Count > 0 ? WriteClipboardHtml.Encode(blocks) : null;
            byte[]? transfer = null;
            try
            {
                if (blocks.Count > 0 && _sharedInkEngine is { } engine)
                {
                    IReadOnlyList<HomeProductivityObject> objects;
                    if (whole && selected?.VectorShape is { } shape)
                    {
                        objects = [WorkShapeFrame.WriteSize(selected).Project(WorkShapeFrame.WritePaths(selected))];
                        text = shape.Name;
                    }
                    else if (whole && selected?.Kind == NotesBlockKind.Canvas)
                    {
                        if (target.Editor.CaptureSharedInk(selected.Id) is not { Bundles.Count: > 0 } ink)
                        { Publish(() => _route.SetStatus("Select a drawing with strokes to copy.")); return; }
                        objects = ink.Bundles.SelectMany(bundle => engine.ParseBundle(bundle.GetRawText()).Objects).ToArray();
                        text = "Drawing";
                    }
                    else
                    {
                        objects = blocks.Select(WorkTransfer.Project).ToArray();
                        text = string.Join(Environment.NewLine, blocks.Select(WorkTransfer.PlainText));
                    }
                    transfer = WorkTransfer.Encode(engine, TransferContext(target), objects, text!, html is not null);
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            {
                if (whole) { Publish(() => _route.SetStatus("This object can’t be copied here.")); return; }
                // Keep the ordinary HTML and text path for selections with non-portable links.
            }
            if (whole && transfer is null) { Publish(() => _route.SetStatus("The clipboard is unavailable.")); return; }
            if (text is null) return;
            var copy = WorkClipboard.Create(text, transfer, html);
            await ObserveOriginalAsync(() => clipboard.SetDataAsync(copy));
            if (command == WriteClipboardCommand.Cut && StillEditing(target, owner))
                Publish(() =>
                {
                    if (whole)
                    {
                        if (target.Editor.DeleteSelected()) surface.FinishBlockPaste();
                        else _route.SetStatus("Copied. The last block on the page was kept.");
                    }
                    else if (surface.DeleteSelection()) surface.RefreshAfterEdit();
                });
            else if (whole) Publish(() => _route.SetStatus(selected?.Kind == NotesBlockKind.Table ? "Table copied." : "Object copied."));
            return;
        }

        using var data = await ObserveOriginalAsync(clipboard.TryGetDataAsync);
        if (data is null || !StillEditing(target, owner)) return;
        if (command == WriteClipboardCommand.Paste && !target.Frozen && target.Mode == WriteEditingMode.Edit &&
            _sharedInkEngine is { } shared && data.Contains(WorkClipboard.Format))
        {
            try
            {
                var raw = await WorkClipboard.ReadAsync(data);
                if (raw is null || !StillEditing(target, owner)) return;
                var incoming = WorkTransfer.Decode(shared, raw, TransferContext(target));
                var blocks = new List<NotesBlock>();
                foreach (var item in incoming)
                {
                    if (item.ObjectType == "drawing.vector")
                    {
                        var shape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                        blocks.Add(WorkShapeFrame.Read(item, shape).AsBlock(shape));
                    }
                    else if (item.ObjectType == "drawing.ink")
                    {
                        var canvas = new NotesBlock { Kind = NotesBlockKind.Canvas,
                            Canvas = new NotesCanvasData { Width = CanvasSharedInkStrokeFactory.LogicalWidth,
                                Height = CanvasSharedInkStrokeFactory.LogicalHeight, Infinite = false } };
                        var ink = incoming.Where(value => value.ObjectType == "drawing.ink").ToArray();
                        if (item.ObjectId != ink[0].ObjectId) continue;
                        var placement = CanvasSharedInkStrokeFactory.Place(shared, TransferContext(target), canvas.Id, ink);
                        canvas.SharedProductivityBundles = ink.Select(stroke => placement[stroke.ObjectId]).ToList();
                        blocks.Add(canvas);
                    }
                    else blocks.Add(WorkTransfer.ReadNotes(item));
                }
                if (!StillEditing(target, owner)) return;
                Publish(() =>
                {
                    if (target.Cell is not null && blocks.All(b => b.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Code or NotesBlockKind.Quote))
                    {
                        if (surface.Paste(string.Join(Environment.NewLine, blocks.Select(WorkTransfer.PlainText))))
                            surface.RefreshAfterEdit();
                    }
                    else if (target.Editor.PasteSelection(blocks)) surface.FinishBlockPaste();
                    else _route.SetStatus("Place the cursor where you want to insert these blocks.");
                });
            }
            catch (InvalidDataException error) { Publish(() => _route.SetStatus(error.Message)); }
            catch (Exception error) when (error is NotSupportedException or ArgumentException or System.Text.Json.JsonException)
            { Publish(() => _route.SetStatus("This selection can’t be inserted here.")); }
            return;
        }
        if (command == WriteClipboardCommand.Paste && target.Formatted)
        {
            var formats = data.Formats.OfType<DataFormat<byte[]>>().ToArray();
            var image = formats.FirstOrDefault(f => f.Identifier == "image/png")
                ?? formats.FirstOrDefault(f => f.Identifier == "image/jpeg");
            if (image is not null)
            {
                var bytes = await ObserveOriginalAsync(() => data.TryGetValueAsync(image));
                if (bytes is { Length: > 0 } && StillEditing(target, owner))
                {
                    await PasteImageAsync(target, owner, bytes, image.Identifier == "image/png" ? ".png" : ".jpg");
                    return;
                }
            }
            else if (data.Contains(DataFormat.Bitmap))
            {
                using var bitmap = await ObserveOriginalAsync(() => data.TryGetBitmapAsync());
                if (bitmap is not null && StillEditing(target, owner))
                {
                    using var output = new MemoryStream();
                    bitmap.Save(output);
                    await PasteImageAsync(target, owner, output.ToArray(), ".png");
                    return;
                }
            }

            var html = formats.FirstOrDefault(f => f == HtmlFormat || f.Identifier.StartsWith("text/html;", StringComparison.OrdinalIgnoreCase));
            if (html is not null && StillEditing(target, owner))
            {
                var markup = await ObserveOriginalAsync(() => data.TryGetValueAsync(html));
                if (markup is { Length: > 0 })
                {
                    var fragment = await ObserveOriginalAsync(() => Task.Run(() => WriteClipboardHtml.Parse(markup)));
                    if (!StillEditing(target, owner)) return;
                    if (fragment.Count > 0)
                    {
                        Publish(() => { if (target.Editor.PasteParagraphs(fragment)) surface.RefreshAfterEdit(); });
                        return;
                    }
                }
            }
        }
        if (!StillEditing(target, owner)) return;
        var plain = await ObserveOriginalAsync(() => data.TryGetTextAsync());
        if (!StillEditing(target, owner)) return;
        Publish(() =>
        {
            if (string.IsNullOrEmpty(plain)) _route.SetStatus("No text to paste here. Paste images in Edit mode.");
            else if (surface.Paste(plain)) surface.RefreshAfterEdit();
        });
    });

    private async Task PasteImageAsync(WriteDocumentSurface.ClipboardTarget target, TopLevel owner,
        byte[] bytes, string extension)
    {
        if (_wordAttachments is not { } store)
        {
            Publish(() => _route.SetStatus("The document picture store is unavailable."));
            return;
        }
        var (width, height) = WriteAttachmentImages.Measure(bytes);
        var path = Path.Combine(Path.GetTempPath(), $"write-{Guid.NewGuid():N}{extension}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        bool created = false;
        try
        {
            {
                var file = new FileStream(path, options);
                created = true;
                await using var disposal = OwnOriginalStreamDisposal(file);
                await ObserveOriginalAsync(() => file.WriteAsync(bytes.AsMemory()).AsTask());
            }
            if (!StillEditing(target, owner)) return;
            var media = await ObserveOriginalAsync(() => store.ImportAsync(path, CancellationToken.None));
            if (!StillEditing(target, owner)) return;
            media.OriginalName = "Pasted picture" + extension;
            media.AltText = string.Empty;
            double scale = Math.Min(1, Math.Min(480d / width, 360d / height));
            media.Width = width * scale;
            media.Height = height * scale;
            Publish(() =>
            {
                if (!target.Editor.PastePicture(media)) return;
                QueuePicture(target.Editor.Document, media);
                _route.DocumentSurface.RefreshAfterEdit();
                _route.SetStatus("Pasted picture. Add alternative text in Properties.");
            });
        }
        finally { if (created) DeleteTemporaryFile(path); }
    }
}
