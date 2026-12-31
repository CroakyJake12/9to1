using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using BlockFocus = HavenOS.Apps.Canvas.CanvasNativeViewport.BlockFocus;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasNativeCuiSurface
{
    private bool _readingClipboard;
    private bool _copyAll;
    private bool HasSelection => _activeBlock.HasValue || SelectedStroke.HasValue || _copyAll;
    private bool HasContent => _blocks.Length != 0 || _page?.Strokes.Count > 0 || _viewport?.InkDraft.Count > 0;

    private void SelectEverything()
    {
        if (!HasContent || !WorkEditable) return;
        _activeBlock = null;
        _copyAll = true;
        _viewport?.Focus();
        RefreshBlockSelection();
        _bindings?.ShowNotice("All visible blocks and editable strokes selected. Copy to use them in another document.");
    }

    private IReadOnlyList<HomeProductivityObject> CollectObjects(HomeProductivityEngine engine, bool all)
    {
        if (_page is not { } page || _viewport is null) return [];
        static HomeProductivityObject Project(CanvasObject block)
        {
            var item = CanvasWorkContent.Read(block);
            if (item.ObjectType != "drawing.vector") return item;
            var shape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
            var units = CanvasWorkContent.Units(block);
            return new WorkShapeFrame(block.Geometry.Width / units, block.Geometry.Height / units).Project(shape);
        }
        var values = new List<HomeProductivityObject>();
        if (all)
        {
            var visible = page.Layers.Where(item => item.IsVisible).Select(item => item.LayerId).ToHashSet();
            var strokes = page.Strokes.Where(item => visible.Contains(item.LayerId)).ToDictionary(item => item.StrokeId);
            foreach (var id in page.StrokeOrder)
                if (strokes.TryGetValue(id, out var stroke)) values.Add(CanvasWorkContent.Stroke(engine, stroke));
            foreach (var draft in _viewport.InkDraft.Pending)
                values.Add(CanvasWorkContent.PendingStroke(engine, draft, page.LayerOrder[0]));
            values.AddRange(_blocks.Select(Project));
        }
        else if (SelectedBlock is { } selected) values.Add(Project(selected));
        else if (SelectedStroke is { } id && page.Strokes.FirstOrDefault(item => item.StrokeId == id) is { } target)
            values.Add(CanvasWorkContent.Stroke(engine, target));
        return values;
    }

    private async Task ClipboardAsync(string command, TextBox? field, CancellationToken token)
    {
        if (_readingClipboard || !WorkEditable || WorkEngine is not { } engine || _document is not { } document) return;
        if (TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } window)
        { _bindings?.ShowNotice("No clipboard is available in this window."); return; }
        var identity = document.Identity;
        var context = CanvasWorkContent.Context(identity.ArtifactId, identity.RevisionId);
        var generation = _workGeneration;
        var focus = _activeBlock;
        var inkSelection = SelectedStroke;
        var all = _copyAll || command == "CopyAll";
        var selection = field is null ? default : (field.SelectionStart, field.SelectionEnd, field.CaretIndex);
        bool Current() => WorkEditable && !token.IsCancellationRequested && IsEffectivelyVisible &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) && ReferenceEquals(_document, document) &&
            document.Identity == identity && generation == _workGeneration && _activeBlock == focus &&
            SelectedStroke == inkSelection && (field is null || field.IsKeyboardFocusWithin &&
                selection == (field.SelectionStart, field.SelectionEnd, field.CaretIndex));
        _readingClipboard = true;
        try
        {
            if ((await readiness.CheckAsync(token)).State != CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready || !Current()) return;
            if (command != "Paste")
            {
                var cut = command == "Cut";
                if (cut && (all || SelectedBlock is { } locked && !EditableLayer(locked.LayerId) ||
                    SelectedBlock is null && _selection?.CanDelete != true))
                { _bindings?.ShowNotice("Select an editable object to cut."); return; }
                string text;
                IReadOnlyList<HomeProductivityObject> objects;
                var partial = field is not null && field.SelectionStart != field.SelectionEnd;
                if (partial && SelectedBlock is { } block)
                {
                    text = field!.SelectedText ?? "";
                    var source = WorkTransfer.ReadNotes(CanvasWorkContent.Read(block));
                    objects = source.List is null && source.ListMarker is null && source.Table is null
                        ? [WorkTransfer.Project(DocumentTextEdit.Fragment(source, Math.Min(field.SelectionStart, field.SelectionEnd),
                            Math.Max(field.SelectionStart, field.SelectionEnd)))]
                        : [WorkTransfer.Project(NotesBlock.CreateParagraph(text))];
                }
                else
                {
                    objects = CollectObjects(engine, all);
                    if (objects.Count == 0) { _bindings?.ShowNotice("Select a block or stroke first."); return; }
                    text = string.Join(Environment.NewLine, objects.Select(CanvasWorkContent.PlainText));
                }
                var raw = WorkTransfer.Encode(engine, context, objects, text);
                if (!Current()) return;
                await clipboard.SetDataAsync(WorkClipboard.Create(text, raw));
                if (!Current()) return;
                if (!cut) { _bindings?.ShowNotice(objects.Count == 1 ? "Copied." : $"Copied {objects.Count} items."); return; }
                if (partial) field!.SelectedText = "";
                else if (focus.HasValue) DeleteBlock();
                else if (_selection?.CanDelete == true) await _selection.RequestDeleteAsync(token);
                return;
            }
            using var data = await clipboard.TryGetDataAsync();
            if (!Current()) return;
            if (data is null) { _bindings?.ShowNotice("The clipboard is empty."); return; }
            var portable = await WorkClipboard.ReadAsync(data);
            if (!Current()) return;
            if (portable is not null)
            {
                var values = WorkTransfer.Decode(engine, portable, context);
                if (!Current()) return;
                if (field is not null && values is [{ ObjectType: "text.paragraph" }] &&
                    SelectedBlock?.ObjectTypeId == "table")
                    field.SelectedText = CanvasWorkContent.PlainText(values[0]);
                else InsertBlocks(values);
                return;
            }
            var plain = await data.TryGetTextAsync();
            if (!Current()) return;
            if (string.IsNullOrEmpty(plain) || plain.Length > 500_000)
            { _bindings?.ShowNotice("Copy a smaller block, table or drawing."); return; }
            if (field is not null) field.SelectedText = plain;
            else InsertBlocks([WorkTransfer.Project(NotesBlock.CreateParagraph(plain))]);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or
            ArgumentException or NotSupportedException or JsonException or UnauthorizedAccessException)
        {
            if (!_disposed) _bindings?.ShowNotice(command == "Paste" ? "This item couldn’t be pasted. Check the selection and try again."
                : "The selection couldn’t be copied. Your drawing is unchanged.");
        }
        finally { _readingClipboard = false; }
    }

    private void InsertBlocks(IReadOnlyList<HomeProductivityObject> source, bool selectText = false)
    {
        if (!WorkEditable || _page is not { } page || _viewport is null || ink is null ||
            WorkEngine is not { } engine || source.Count is < 1 or > 256) return;
        var layer = page.LayerOrder.FirstOrDefault(EditableLayer);
        if (layer == Guid.Empty) throw new InvalidOperationException("Choose an unlocked drawing layer.");
        var area = _viewport.Blocks.InsertionArea();
        var occupied = OccupiedInk(page);
        var inputs = new List<CanvasStrokeWriteIntent>();
        var strokes = source.Where(item => item.ObjectType == "drawing.ink").ToArray();
        if (strokes.Length != 0)
        {
            if (!EditableLayer(page.LayerOrder[0])) throw new InvalidOperationException("Unlock the ink layer first.");
            var context = CanvasWorkContent.Context(ink.ArtifactId, ink.ArtifactRevision);
            var placed = CanvasSharedInkStrokeFactory.PlaceWithin(engine, context, page.LayerOrder[0], strokes,
                Math.Min(100000, area.Width * area.Units), Math.Min(100000, Math.Min(area.Height, 440) * area.Units),
                (width, height) =>
                {
                    var frame = _viewport.Blocks.Place(width, height, 12 * area.Units, occupied);
                    occupied.Add(frame);
                    return (frame.Center.X, frame.Center.Y);
                });
            foreach (var value in strokes)
            {
                var item = engine.ParseBundle(placed[value.ObjectId].GetRawText()).Objects.Single();
                var (samples, style) = CanvasWorkContent.Ink(item);
                inputs.Add(CanvasStrokeWriteIntent.Capture(ink.FileId, ink.FilesRevision, ink.ArtifactId, ink.ArtifactRevision,
                    item.ObjectId, ink.ExpectedStoreId, samples, style));
            }
        }

        var incoming = new List<(HomeProductivityObject Value, double Width, double Height)>();
        foreach (var value in source.Where(item => item.ObjectType != "drawing.ink"))
        {
            double w, h;
            if (value.ObjectType == "drawing.vector")
            {
                var shape = HomeVectorShapeObjectHandler.ReadCanonical(value.Content, value.ObjectId);
                (w, h) = WorkShapeFrame.Read(value, shape).Fit(area.Width, area.Height);
            }
            else
            {
                var block = WorkTransfer.ReadNotes(value);
                if (block.Table is { } table)
                {
                    w = Math.Max(Math.Min(360, area.Width), Math.Min(area.Width, table.Rows[0].Cells.Count * 160));
                    h = DocumentTable.Layout(table, w).Height;
                }
                else
                {
                    var lines = WorkTransfer.PlainText(block).Split('\n');
                    w = Math.Min(380, area.Width);
                    var lineHeight = block.Kind == NotesBlockKind.Heading ? 40 : 24;
                    var length = Math.Max(5, (int)((w - 18) / (lineHeight * .4)));
                    h = Math.Clamp(18 + lines.Sum(line => Math.Max(1, (int)Math.Ceiling(line.Length / (double)length))) * lineHeight, 54, 520);
                }
            }
            incoming.Add((value, w, h));
        }
        if (_blocks.Length + incoming.Count > 512)
            throw new InvalidDataException("This page can’t fit the whole selection.");
        var next = new List<CanvasObject>(_blocks);
        if (incoming.Count > 0)
        {
            var width = incoming.Max(item => item.Width);
            var height = incoming.Sum(item => item.Height + 12) - 12;
            var units = area.Units;
            if (_document?.ExpandsWithContent != true) units *= Math.Min(1, area.Height / height);
            var frame = _viewport.Blocks.Place(width * units, height * units, 12 * units, occupied);
            var top = frame.Top;
            foreach (var block in incoming)
            {
                var rect = new CanvasRect(frame.Center.X - block.Width * units / 2, top,
                    block.Width * units, block.Height * units);
                next.Add(CanvasWorkContent.Create(block.Value, layer, rect, units));
                top += (block.Height + 12) * units;
            }
        }
        _bindings?.ShowNotice(null);
        _viewport.InkDraft.StageGroup(inputs);
        BlockFocus? selected = incoming.Count > 0 ? new(incoming[0].Value.ObjectId) : null;
        RecordStep(incoming.Count == 0 ? _blocks : next.ToArray(), selected, inputs.Count);
        if (selected.HasValue)
        {
            if (selectText) FocusBlock(selected.Value, selectAll: true);
            else _viewport.Focus();
        }
        else
        {
            _viewport.Focus();
            _bindings?.ShowNotice(inputs.Count == 1 ? "Stroke pasted." : $"Pasted {inputs.Count} strokes.");
        }
    }

    private static List<Rect> OccupiedInk(CanvasPage page)
    {
        var visible = page.Layers.Where(layer => layer.IsVisible).Select(layer => layer.LayerId).ToHashSet();
        var occupied = new List<Rect>();
        foreach (var stroke in page.Strokes)
        {
            if (!visible.Contains(stroke.LayerId) || stroke.Samples.Count == 0) continue;
            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;
            foreach (var point in stroke.Samples)
            {
                minX = Math.Min(minX, point.X); minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X); maxY = Math.Max(maxY, point.Y);
            }
            var bounds = new Rect(minX, minY, maxX - minX, maxY - minY)
                .Inflate(Math.Max(1, stroke.ResolvedBrushProperties.BaseWidth));
            if (occupied.Count < 512) occupied.Add(bounds);
            else occupied[^1] = occupied[^1].Union(bounds);
        }
        return occupied;
    }

    private void DeleteBlock()
    {
        if (SelectedBlock is not { } item || !WorkEditable || !EditableLayer(item.LayerId)) return;
        RecordStep(_blocks.Where(block => block.ObjectId != item.ObjectId).ToArray(), null);
        _viewport?.Focus();
    }

    internal bool HandleWorkKey(KeyEventArgs args)
    {
        if (_viewport is null || !WorkEditable || _disposed || !IsEffectivelyVisible) return false;
        var field = args.Source as TextBox ?? (args.Source as Control)?.FindAncestorOfType<TextBox>();
        if (field is not null && !_viewport.Blocks.Owns(field)) return false;
        if (field is not null && _activeBlock is { } at)
        {
            if (args.Key == Key.Tab && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
                return NavigateTable(at, args.KeyModifiers == KeyModifiers.Shift, vertical: false);
            if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None && SelectedBlock?.ObjectTypeId == "table")
            {
                if (!NavigateTable(at, false, vertical: true)) _viewport.Focus();
                return true;
            }
        }
        if (args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            args.Key is Key.B or Key.I or Key.U && SelectedBlock is not null)
        {
            StyleSelection(args.Key switch { Key.B => "Bold", Key.I => "Italic", _ => "Underline" });
            return true;
        }
        if (args.KeyModifiers == KeyModifiers.None && args.Key == Key.Escape && _activeBlock.HasValue)
        {
            if (_choices.Count > 0)
            {
                _choices = [];
                RefreshBlockSelection();
                return true;
            }
            _activeBlock = null;
            _copyAll = false;
            _viewport.Focus();
            RefreshBlockSelection();
            return true;
        }
        if (args.KeyModifiers == KeyModifiers.None && args.Key is Key.Delete or Key.Back && field is null && SelectedBlock is not null)
        { DeleteBlock(); return true; }
        if (args.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta)) return false;
        if (args.Key == Key.A && field is null) { SelectEverything(); return true; }
        if (args.Key is Key.Z or Key.Y && TryDraftHistory(args.Key == Key.Z)) return true;
        if (args.Key is not (Key.C or Key.X or Key.V)) return false;
        if (args.Key != Key.V && !HasSelection) return false;
        var command = args.Key switch { Key.C => "Copy", Key.X => "Cut", _ => "Paste" };
        _ = ObserveClipboardAsync(_originalWork.RunOriginalAsync(token => ClipboardAsync(command, field, token), _lifetime.Token));
        return true;
    }

    private static async Task ObserveClipboardAsync(Task actual)
    {
        try { await actual; }
        catch { /* The editor retains this exact operation for shutdown recovery. */ }
    }
}
