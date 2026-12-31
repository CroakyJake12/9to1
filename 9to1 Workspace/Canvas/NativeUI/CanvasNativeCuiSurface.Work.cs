using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using BlockFocus = HavenOS.Apps.Canvas.CanvasNativeViewport.BlockFocus;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasNativeCuiSurface
{
    internal HomeProductivityEngine? WorkEngine { get; init; }
    private sealed record Step(CanvasObject[] Before, CanvasObject[] After, BlockFocus? From, BlockFocus? To,
        int Strokes, bool Typing, long Timestamp);
    private readonly List<Step> _past = [];
    private readonly Stack<Step> _future = new();
    private CanvasPage? _page;
    private CanvasObject[] _blocks = [];
    private Dictionary<Guid, CanvasObject> _saved = [];
    private BlockFocus? _activeBlock;
    private long _workGeneration;
    private bool _bindingWork;
    private int _blockChanges;

    private CanvasObject? SelectedBlock => _activeBlock is { } focus ? _blocks.FirstOrDefault(item => item.ObjectId == focus.Id) : null;
    private bool WorkEditable => WorkEngine is not null && StageInkForSave && CanChangeDraft && _page is not null;
    private bool EditableLayer(Guid layer) => _page?.Layers.Any(item => item.LayerId == layer && item.IsVisible && !item.IsLocked) == true;

    private void AttachBlocks(CanvasArtifact artifact)
    {
        var viewport = _viewport!;
        _page = artifact.Pages[0];
        _blocks = DisplayedBlocks(_page);
        _saved = _blocks.ToDictionary(item => item.ObjectId);
        var layer = viewport.Blocks;
        layer.Preference = theme;
        layer.Writable = () => WorkEditable && SelectedBlock is { } item && EditableLayer(item.LayerId);
        layer.Selected = SelectBlock;
        layer.Edited = EditBlock;
        layer.Moved = (id, rect) =>
        {
            if (SelectedBlock is { } item && item.ObjectId == id && WorkEditable && EditableLayer(item.LayerId))
                ReplaceBlock(item with { Geometry = rect });
        };
        layer.Display(_blocks);
        viewport.InkDraft.StrokeAdded = () =>
            RecordStep(_blocks, null, 1, typing: false);
        _tools!.Changed += ToolChangedForBlocks;
    }

    internal static CanvasObject[] DisplayedBlocks(CanvasPage page)
    {
        var visible = page.Layers.Where(item => item.IsVisible).Select(item => item.LayerId).ToHashSet();
        var items = page.Objects.Where(item => CanvasWorkContent.IsBlock(item) && visible.Contains(item.LayerId))
            .ToDictionary(item => item.ObjectId);
        return page.ObjectOrder.Where(items.ContainsKey).Select(id => items[id]).ToArray();
    }

    private void ToolChangedForBlocks(object? sender, EventArgs args)
    {
        if (_disposed || _viewport is null) return;
        _copyAll = false;
        if (_tools?.Selected != CanvasPrimaryTool.Select)
        {
            _choices = [];
            _activeBlock = null;
        }
        RefreshBlockSelection();
    }

    private void RefreshBlockSelection()
    {
        var selecting = _tools?.Selected == CanvasPrimaryTool.Select && StageInkForSave && !_draftLocked && _available && !_disposed;
        _viewport?.Blocks.Interact(selecting, _activeBlock?.Id);
        _bindings?.RefreshAvailability();
    }

    private void SelectBlock(BlockFocus target, TextBox? input)
    {
        if (_bindingWork || !_available || _draftLocked || _disposed || _tools?.Selected != CanvasPrimaryTool.Select) return;
        if (_selection is { CanCapture: true, HasTarget: true }) _selection.ClearTarget();
        if (_activeBlock != target) _choices = [];
        _activeBlock = target;
        _copyAll = false;
        if (input is not null) input.IsReadOnly = !WorkEditable || SelectedBlock is not { } item || !EditableLayer(item.LayerId);
        RefreshBlockSelection();
    }

    private void ShowBlocks(Guid? keepInput = null)
    {
        if (_viewport is null || _disposed) return;
        _bindingWork = true;
        try { _viewport.Blocks.Display(_blocks, keepInput); }
        finally { _bindingWork = false; }
        RefreshBlockSelection();
    }

    private void FocusBlock(BlockFocus focus, bool selectAll = false, int? caret = null)
    {
        var expected = _workGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _draftLocked || _workGeneration != expected || _activeBlock != focus ||
                _tools?.Selected != CanvasPrimaryTool.Select || _viewport is null || !IsEffectivelyVisible) return;
            var input = _viewport.Blocks.Input(focus);
            if (input is null) { _viewport.Focus(); return; }
            input.Focus();
            if (selectAll) input.SelectAll();
            else if (caret.HasValue)
                input.SelectionStart = input.SelectionEnd = input.CaretIndex = Math.Clamp(caret.Value, 0, input.Text?.Length ?? 0);
        }, DispatcherPriority.Loaded);
    }

    private void RecordStep(CanvasObject[] next, BlockFocus? to, int strokes = 0, bool typing = false)
    {
        var now = Environment.TickCount64;
        var step = new Step(_blocks, next, _activeBlock, to, strokes, typing, now);
        if (typing && _future.Count == 0 && _past.LastOrDefault() is { Typing: true } previous &&
            previous.To == to && now - previous.Timestamp <= 850)
            _past[^1] = previous with { After = next, Timestamp = now };
        else
        {
            _past.Add(step);
            // Combine the oldest gestures so even a large unsaved draft can
            // still undo back to the original file without unbounded stacks.
            if (_past.Count > 2048)
            {
                var a = _past[0];
                var b = _past[1];
                _past[1] = b with { Before = a.Before, From = a.From, Strokes = a.Strokes + b.Strokes, Typing = false };
                _past.RemoveAt(0);
            }
        }
        _future.Clear();
        _viewport!.InkDraft.DiscardRedo();
        ApplyStep(next, to, typing);
    }

    private void ApplyStep(CanvasObject[] blocks, BlockFocus? focus, bool typing)
    {
        _workGeneration++;
        _choices = [];
        _copyAll = false;
        var changed = !ReferenceEquals(_blocks, blocks);
        _blocks = blocks;
        _activeBlock = focus;
        if (changed)
        {
            _blockChanges = _blocks.Count(item => !_saved.TryGetValue(item.ObjectId, out var old) || !ReferenceEquals(old, item))
                + _saved.Keys.Except(_blocks.Select(item => item.ObjectId)).Count();
            ShowBlocks(typing ? focus?.Id : null);
        }
        if (focus.HasValue && _tools?.Selected != CanvasPrimaryTool.Select && _tools?.Capability(CanvasPrimaryTool.Select).Available == true)
            _tools.Select(CanvasPrimaryTool.Select);
        InkChanged(this, EventArgs.Empty);
    }

    private void ReplaceBlock(CanvasObject next, bool typing = false)
    {
        var index = Array.FindIndex(_blocks, item => item.ObjectId == next.ObjectId);
        if (index < 0 || !WorkEditable || !EditableLayer(next.LayerId)) return;
        var items = (CanvasObject[])_blocks.Clone();
        items[index] = next;
        RecordStep(items, _activeBlock, typing: typing);
    }

    private bool WorkHistory(bool undo)
    {
        if (_viewport is null || !CanChangeDraft) return false;
        Step step;
        if (undo)
        {
            if (_past.Count == 0) return false;
            step = _past[^1];
            _past.RemoveAt(_past.Count - 1);
            _future.Push(step);
        }
        else
        {
            if (!_future.TryPop(out var next)) return false;
            step = next;
            _past.Add(step);
        }
        for (var i = 0; i < step.Strokes; i++)
            if (!_viewport.InkDraft.TryHistory(undo)) throw new InvalidOperationException("The drawing history changed.");
        ApplyStep(undo ? step.Before : step.After, undo ? step.From : step.To, typing: false);
        if (_activeBlock is { } focus) FocusBlock(focus);
        return true;
    }

    internal CanvasDrawingBatch CaptureDrawingSave()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!StageInkForSave || !CanChangeDraft || !HasDraft || _viewport is null || _page is null ||
            ink is null || _document?.Identity != (ink.ArtifactId, ink.ArtifactRevision))
            throw new InvalidOperationException("Finish editing before saving.");
        var added = _blocks.Where(item => !_saved.ContainsKey(item.ObjectId)).ToArray();
        var updated = _blocks.Where(item => _saved.TryGetValue(item.ObjectId, out var old) && !ReferenceEquals(old, item)).ToArray();
        var removed = _saved.Keys.Except(_blocks.Select(item => item.ObjectId)).ToArray();
        return new(ink.FileId, ink.FilesRevision, ink.ExpectedStoreId, ink.ArtifactId, ink.ArtifactRevision,
            _page.PageId, added, updated, removed, _viewport.InkDraft.Count == 0 ? null : _viewport.InkDraft.Capture());
    }

    private void EditBlock(BlockFocus target, TextBox input)
    {
        if (_bindingWork || _disposed) return;
        var original = _blocks.FirstOrDefault(item => item.ObjectId == target.Id);
        if (original is null) return;
        var block = WorkTransfer.ReadNotes(CanvasWorkContent.Read(original));
        var text = input.Text ?? "";
        var before = block.Table?.Rows[target.Row].Cells[target.Column].Text ?? WorkTransfer.PlainText(block);
        if (text == before) return;
        try
        {
            if (!WorkEditable || !EditableLayer(original.LayerId))
                throw new InvalidOperationException("Finish the current request before editing.");
            if (block.Table is { } grid)
                grid.Rows[target.Row].Cells[target.Column].Text = text;
            else if (block.List is { } list)
            {
                var rows = text.Split('\n');
                var next = new List<NotesListItem>();
                for (var index = 0; index < rows.Length; index++)
                {
                    var row = index < list.Items.Count ? list.Items[index] : new NotesListItem();
                    var value = rows[index];
                    var uncheckedPrefix = WorkTransfer.ListPrefix(list.Kind, row.Level, list.StartNumber + index, false);
                    var checkedPrefix = WorkTransfer.ListPrefix(list.Kind, row.Level, list.StartNumber + index, true);
                    if (value.StartsWith(uncheckedPrefix, StringComparison.Ordinal))
                    {
                        row.Checked = false;
                        value = value[uncheckedPrefix.Length..];
                    }
                    else if (value.StartsWith(checkedPrefix, StringComparison.Ordinal))
                    {
                        row.Checked = true;
                        value = value[checkedPrefix.Length..];
                    }
                    row.Text = value;
                    next.Add(row);
                }
                list.Items = next;
            }
            else
            {
                var value = text;
                if (block.ListMarker is { } marker)
                {
                    if (value.StartsWith(marker.Prefix(), StringComparison.Ordinal)) value = value[marker.Prefix().Length..];
                    else block.ListMarker = null;
                }
                if (block.Runs.Count == 0) block.Runs.Add(WorkTransfer.DefaultCharacter(block));
                DocumentTextEdit.Replace(block.Runs, value);
                block.PlainText = value;
            }
            var revised = CanvasWorkContent.Edit(original, block);
            if (revised.SharedPayload!.Value.GetRawText().Length > WorkTransfer.MaxBytes)
                throw new InvalidDataException("Choose a smaller block.");
            _activeBlock = target;
            ReplaceBlock(revised, typing: true);
            if (block.Table is null) WorkBlockView.ApplyText(input, block);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            _bindingWork = true;
            try { input.Text = before; }
            finally { _bindingWork = false; }
            _bindings?.ShowNotice(error.Message);
        }
    }
}
