using CakeOS.Apps.Boards.Contract;
using CakeOS.Cui.Runtime;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CakeOS.Apps.Boards.App;

public sealed partial class BoardsViewModel
{
    // A Files document can accept the selected pixels without receiving any path,
    // directory, general attachment access or permission to create sidecars.
    internal Func<Task<RichImageView?>>? PickEmbeddedPictureAsync { get; set; }
    internal bool CanChoosePicture => PickEmbeddedPictureAsync is not null || PickFileAsync is not null;

    private WeakReference<Control>? _noticeOrigin;

    private void DismissEditIssue()
    {
        if (_attachedRoot is { IsEffectivelyVisible: true } root &&
            TopLevel.GetTopLevel(root) is Window { IsActive: true } window &&
            window.FocusManager?.GetFocusedElement() is Control current &&
            current.GetSelfAndVisualAncestors().OfType<Control>().Any(item => item.Name == "BoardIssueBanner") &&
            root.IsVisualAncestorOf(current))
        {
            if (_noticeOrigin is null || !_noticeOrigin.TryGetTarget(out var previous) ||
                !root.IsVisualAncestorOf(previous) || !previous.IsEffectivelyVisible ||
                !previous.IsEffectivelyEnabled || !previous.Focus())
                root.Focus();
        }
        ShowEditIssue("");
    }

    internal void ShowEditIssue(string message)
    {
        if (_disposed || EditorLifetimeEnded) return;
        _noticeOrigin = message.Length > 0 && _attachedRoot is { } root &&
            TopLevel.GetTopLevel(root)?.FocusManager?.GetFocusedElement() is Control active &&
            root.IsVisualAncestorOf(active) ? new WeakReference<Control>(active) : null;
        Set("BoardEditIssue", message);
        Set("HasBoardEditIssue", message.Length > 0);
    }

    internal static async Task<RichImageView?> PreparePictureAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var bytes = await CuiRasterAsset.ReadAsync(path).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var type = CuiRasterAsset.Inspect(bytes, decode: true).MediaType;
            if (type is null) throw new InvalidDataException("Choose a PNG, JPEG, GIF, BMP or WebP image.");
            return new RichImageView
            {
                DisplayName = Path.GetFileName(path),
                MediaType = type,
                DataBase64 = Convert.ToBase64String(bytes),
                SizeBytes = bytes.Length
            };
        }).ConfigureAwait(false);
    }

    private async Task<RichImageView?> ChoosePictureAsync()
    {
        ShowEditIssue("");
        try
        {
            if (PickEmbeddedPictureAsync is { } pick) return await pick();
            if (PickFileAsync is not null) return await PreparePictureAsync(await PickFileAsync("image"));
            ShowEditIssue("Open the board in an editable window to add an image.");
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException error) { ShowEditIssue(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or ArgumentException)
        {
            ShowEditIssue("Couldn’t add the image. Check the file and your access to this board.");
        }
        return null;
    }

    public Task ReplaceImageAsync(string blockId) => PutPictureAsync(blockId, replace: true);

    private async Task PutPictureAsync(string? blockId, bool replace = false, bool above = false)
    {
        if (!RequireEditMode() || !IsNativePage) return;
        var page = CurrentPage();
        var original = page.Blocks.FirstOrDefault(b => b.Id == blockId);
        if (replace && original?.Kind is not ("image" or "paragraph" or "heading")) return;
        if (blockId is not null && original is null)
        {
            ShowEditIssue("Choose the insertion point again.");
            return;
        }
        var adapter = _session as ContractSessionAdapter;
        var target = adapter?.CapturePageTarget(page.Id);
        var epoch = Interlocked.Read(ref _insertionOperationEpoch);
        var selection = _selectedBlockId;
        bool Current() => CanEdit && IsEditMode && SelectedPageId == page.Id &&
            epoch == Interlocked.Read(ref _insertionOperationEpoch) && _selectedBlockId == selection;
        var picture = await ChoosePictureAsync();
        if (picture is null) return;
        if (!Current() || !ReferenceEquals(page, CurrentPage()) ||
            original is not null && !page.Blocks.Contains(original))
        {
            ShowEditIssue("The page changed. Choose the insertion point again.");
            return;
        }
        if (replace && original?.Image is { } previous)
        {
            picture.Width = previous.Width;
            picture.Height = previous.Height;
            picture.KeepAspectRatio = previous.KeepAspectRatio;
            picture.Alignment = previous.Alignment;
            picture.RotationDegrees = previous.RotationDegrees;
            picture.CropTop = previous.CropTop;
            picture.CropLeft = previous.CropLeft;
            picture.CropRight = previous.CropRight;
            picture.CropBottom = previous.CropBottom;
            picture.FitMode = previous.FitMode;
            picture.AltText = previous.AltText;
            picture.Caption = previous.Caption;
            picture.LinkUri = previous.LinkUri;
        }
        var inserted = new RichBoardBlock { Kind = "image", Image = picture, Text = picture.DisplayName };
        if (replace) inserted.Id = original!.Id;
        if (adapter is not null)
        {
            var image = MergeDeltas.PrepareInsertion(inserted)?.Image;
            if (target is null || image is null) { ShowEditIssue("Choose an editable page first."); return; }
            try
            {
                var accepted = await adapter.ApplyPageEditAsync(target, Current, (notes, destination) =>
                {
                    var anchor = original?.Id.Split(':')[0];
                    var index = destination.Blocks.FindIndex(b => b.Id == anchor);
                    if (anchor is not null && index < 0) throw new InvalidOperationException("The block changed.");
                    if (replace)
                    {
                        var block = destination.Blocks[index];
                        if (block.Kind is not (HavenRichBlockKind.Image or HavenRichBlockKind.Paragraph or HavenRichBlockKind.Heading))
                            throw new InvalidOperationException("The block changed.");
                        if (block.Image is { } old) image.Id = old.Id;
                        block.Kind = HavenRichBlockKind.Image;
                        block.PlainText = string.Empty;
                        block.Runs.Clear();
                        block.Image = image;
                        HavenRichNotesOps.TouchNotes(notes);
                    }
                    else
                    {
                        var added = HavenRichNotesOps.AddImageBlock(notes, destination.Id, image);
                        inserted.Id = added.Id;
                        if (index < 0) return;
                        destination.Blocks.Remove(added);
                        destination.Blocks.Insert(above ? index : index + 1, added);
                        for (var i = 0; i < destination.Blocks.Count; i++) destination.Blocks[i].Order = i;
                    }
                });
                if (!accepted) { ShowEditIssue("The board changed. Choose the insertion point again."); return; }
            }
            catch (InvalidDataException)
            {
                ShowEditIssue("This picture won’t fit in the board. Choose a smaller image.");
                return;
            }
            catch (InvalidOperationException)
            {
                ShowEditIssue("The block changed or is no longer editable. Choose it again.");
                return;
            }
        }
        else
        {
            if (replace)
            {
                original!.Kind = "image";
                original.Image = picture;
                original.Text = picture.DisplayName;
            }
            else if (original is null) page.Blocks.Add(inserted);
            else page.Blocks.Insert(page.Blocks.IndexOf(original) + (above ? 0 : 1), inserted);
            _session.MarkDirty();
        }
        if (!CanEdit || SelectedPageId != page.Id) return;
        _selectedBlockId = inserted.Id;
        RefreshAfterEdit();
    }
}
