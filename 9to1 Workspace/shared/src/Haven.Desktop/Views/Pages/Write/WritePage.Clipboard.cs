using Avalonia.Controls;
using Avalonia.Input;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Write;

internal enum WriteClipboardCommand { Copy, Cut, Paste, PasteText }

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
        if (_frozen && command != WriteClipboardCommand.Copy) return true;
        if (ClipboardRequested is not { } send) return false;
        send(command);
        return true;
    }

    internal void RefreshAfterEdit()
    {
        InvalidateDocument();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed partial class WritePage
{
    private static readonly DataFormat<byte[]> HtmlFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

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

        if (command is WriteClipboardCommand.Copy or WriteClipboardCommand.Cut)
        {
            if (surface.Copy() is not { Length: > 0 } text) return;
            IReadOnlyList<NotesBlock> blocks = target.Cell is null && text.Length <= 500_000 ? target.Editor.CopySelectionBlocks() : [];
            if (blocks.Any(block => block.ListMarker != null))
                text = string.Join(Environment.NewLine, blocks.Select(block => block.ListMarker is { } marker
                    ? marker.Prefix() + block.PlainText
                    : block.PlainText));
            var item = DataTransferItem.CreateText(text);
            if (blocks.Count > 0) item.Set(HtmlFormat, WriteClipboardHtml.Encode(blocks));
            var copy = new DataTransfer();
            copy.Add(item);
            await ObserveOriginalAsync(() => clipboard.SetDataAsync(copy));
            if (command == WriteClipboardCommand.Cut && StillEditing(target, owner))
                Publish(() => { if (surface.DeleteSelection()) surface.RefreshAfterEdit(); });
            return;
        }

        using var data = await ObserveOriginalAsync(clipboard.TryGetDataAsync);
        if (data is null || !StillEditing(target, owner)) return;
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
