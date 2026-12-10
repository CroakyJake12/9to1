using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record CanvasStackRow(string Id, Control Item, Border Cell, Rect Bounds);
    private sealed record CanvasStackFrame(string ParentId, string ChildId, CuiContainerControl Owner,
        StackPanel Panel, CanvasStackRow[] Rows, Rect Frame, Size OverlaySize, Size ClientSize);
    private sealed record CanvasStackDrop(string SiblingId, DeveloperCuiStackDropPlacement Placement, Rect Line);

    private bool CanShowExactStackDragHint(DeveloperCuiPropertyInspection inspection)
    {
        if (!Dispatcher.UIThread.CheckAccess() || inspection.UnavailableReason is not null ||
            _cuiGestureOverlay is not { } overlay || _cuiPreviewHost?.Content is not Control scene ||
            _cuiPreviewLastValid?.Document is not { } document)
            return false;
        var id = inspection.AuthoredId;
        var visible = scene.GetVisualDescendants().OfType<Control>().Prepend(scene)
            .Where(control => control.IsEffectivelyVisible && StringComparer.Ordinal.Equals(control.Name, id)).Take(2).ToArray();
        if (visible is not [var selected]) return false;
        var authored = document.Components.SelectMany(node => node.DescendantsAndSelf())
            .Where(node => !string.IsNullOrEmpty(node.AuthoredId))
            .GroupBy(node => node.AuthoredId!, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        return CaptureCanvasStackFrame(selected, overlay, authored)?.ChildId == id;
    }

    private static CanvasStackFrame? CaptureCanvasStackFrame(Control? picked, CanvasGestureOverlay overlay,
        IReadOnlyDictionary<string, CuiComponent> authored)
    {
        // The first actual authored layout cell decides the operation. In particular,
        // never reinterpret a direct Canvas or Grid child as its outer Stack ancestor.
        for (var child = picked; child is not null; child = child.GetVisualParent() as Control)
        {
            if (child.GetVisualParent() is not Border cell || cell.GetVisualParent() is not Panel panel ||
                panel.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault() is not { } owner ||
                !ReferenceEquals(owner.Layout, panel))
                continue;
            var children = owner.AuthoredChildren;
            if (!children.Any(item => ReferenceEquals(item, child))) continue;
            if (panel is not StackPanel { Orientation: Orientation.Vertical } stack || owner.Name is not { Length: > 0 } parentId ||
                !StringComparer.Ordinal.Equals(owner.LayoutType, "Vertical Stack") || child.Name is not { Length: > 0 } childId ||
                !authored.TryGetValue(parentId, out var model) || model.Type != "Container" ||
                !model.Properties.TryGetValue("Type", out var type) || type is not CuiLiteralValue { Value: "Vertical Stack" } ||
                children.Count < 2 || children.Count != model.Children.Count || children.Count != stack.Children.Count ||
                TopLevel.GetTopLevel(overlay) is not { } topLevel || VisibleCanvasStackFrame(stack, overlay) is not { } frame)
                return null;
            var rows = new CanvasStackRow[children.Count];
            for (var index = 0; index < children.Count; index++)
            {
                var item = children[index];
                if (item.Name is not { Length: > 0 } id || model.Children[index] is not { Type: "Text" or "Container" } sibling ||
                    sibling.AuthoredId != id || !authored.TryGetValue(id, out var named) || !ReferenceEquals(sibling, named) ||
                    stack.Children[index] is not Border row || !ReferenceEquals(item.GetVisualParent(), row) ||
                    !ReferenceEquals(row.Child, item) || !item.IsEffectivelyVisible ||
                    PreviewFrame(row, overlay) is not { Width: > 0, Height: > 0 } bounds ||
                    index > 0 && bounds.Top < rows[index - 1].Bounds.Bottom - .1)
                    return null;
                rows[index] = new(id, item, row, bounds);
            }
            return new(parentId, childId, owner, stack, rows, frame, overlay.Bounds.Size, topLevel.ClientSize);
        }
        return null;
    }

    private static Rect? VisibleCanvasStackFrame(StackPanel panel, CanvasGestureOverlay overlay)
    {
        if (PreviewFrame(panel, overlay) is not { } frame) return null;
        frame = frame.Intersect(new Rect(overlay.Bounds.Size));
        foreach (var ancestor in panel.GetVisualAncestors().OfType<Control>()
            .TakeWhile(ancestor => ancestor != overlay.GetVisualParent()).Where(ancestor => ancestor.ClipToBounds))
        {
            if (PreviewFrame(ancestor, overlay) is not { } clip) return null;
            frame = frame.Intersect(clip);
        }
        return frame.Width > 4 && frame.Height > 4 ? frame : null;
    }

    private static bool HasOriginalCanvasStackFrame(CanvasPress press)
    {
        if (press.Stack is not { } frame) return true;
        if (press.Overlay.Bounds.Size != frame.OverlaySize || TopLevel.GetTopLevel(press.Overlay)?.ClientSize != frame.ClientSize ||
            !ReferenceEquals(frame.Owner.Layout, frame.Panel) || !frame.Owner.IsEffectivelyVisible ||
            VisibleCanvasStackFrame(frame.Panel, press.Overlay) != frame.Frame ||
            frame.Panel.Children.Count != frame.Rows.Length)
            return false;
        for (var index = 0; index < frame.Rows.Length; index++)
        {
            var row = frame.Rows[index];
            if (!ReferenceEquals(frame.Panel.Children[index], row.Cell) || !ReferenceEquals(row.Cell.Child, row.Item) ||
                !row.Item.IsEffectivelyVisible || row.Item.Name != row.Id || PreviewFrame(row.Cell, press.Overlay) != row.Bounds)
                return false;
        }
        return true;
    }

    private static CanvasStackDrop? ProposedCanvasStackDrop(CanvasPress press, Point end)
    {
        if (press.Stack is not { } frame || Math.Abs(end.Y - press.Position.Y) < 6 ||
            !frame.Frame.Contains(end) || !HasOriginalCanvasStackFrame(press))
            return null;
        var sourceIndex = Array.FindIndex(frame.Rows, row => row.Id == frame.ChildId);
        if (sourceIndex < 0 || frame.Rows[sourceIndex].Bounds.Contains(end)) return null;
        var best = -1; var distance = double.PositiveInfinity;
        for (var index = 0; index < frame.Rows.Length; index++)
        {
            var row = frame.Rows[index];
            if (index == sourceIndex || row.Bounds.Intersect(frame.Frame).Height <= 0) continue;
            var next = Math.Abs(end.Y - row.Bounds.Center.Y);
            if (next < distance) { best = index; distance = next; }
        }
        if (best < 0) return null;
        var sibling = frame.Rows[best];
        var after = end.Y >= sibling.Bounds.Center.Y;
        var proposedIndex = best - (sourceIndex < best ? 1 : 0) + (after ? 1 : 0);
        var y = after ? sibling.Bounds.Bottom : sibling.Bounds.Top;
        if (proposedIndex == sourceIndex || y < frame.Frame.Top - .1 || y > frame.Frame.Bottom + .1) return null;
        y = Math.Clamp(y, frame.Frame.Top + 1, frame.Frame.Bottom - 1);
        return new(sibling.Id, after ? DeveloperCuiStackDropPlacement.After : DeveloperCuiStackDropPlacement.Before,
            new Rect(frame.Frame.Left + 2, y, frame.Frame.Width - 4, 1));
    }

    private async ValueTask ApplyCanvasStackDropAsync(CanvasPress press, CanvasStackDrop drop, CancellationToken token)
    {
        long generation; string text; DeveloperCuiPropertyInspection inspection;
        lock (_gate)
        {
            if (press.Stack is not { } frame || !IsCurrentCuiCanvasGesture(press) ||
                CurrentCuiPropertyInspection() is not { } selected || selected.AuthoredId != frame.ChildId)
                return;
            generation = _generation; text = CurrentEditorText(); inspection = selected; _pending = true;
        }
        var stack = press.Stack!;
        try
        {
            await _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); var changed = false;
                try
                {
                    var result = await original.AwaitAsync(Task.Run(() =>
                        DeveloperCuiPropertyEditor.MoveVerticalStackChild(inspection, text, stack.ParentId, drop.SiblingId, drop.Placement, token),
                        token)).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!ShowsCuiVisualEditor || !IsCurrentCuiPreviewMounted() || !ReferenceEquals(_cuiPreviewHost?.Content, press.Scene) ||
                            CurrentSourceTab()?.Id != press.TabId || CurrentDraftRevision() != press.Revision ||
                            CurrentEditorText() != text || !ReferenceEquals(CurrentCuiPropertyInspection(), inspection))
                            return;
                        if (result.Error is { } error) { SetCuiTextEditingStatus(error); _status = error; return; }
                        if (result.Text == text) return;
                        InvokeOriginalSource(() => { UpdateCurrentDraftText(result.Text); return true; }); changed = true;
                        SetCuiTextEditingStatus("Moved within the Vertical Stack. Undo restores the previous order.");
                        _status = _cuiTextEditingStatus;
                    }).ConfigureAwait(false);
                    if (changed) { ScheduleManualRecoverySave(); ScheduleTaskRecoverySave(); }
                }
                catch (Exception error) { original.Retain(error); }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }).ConfigureAwait(false);
        }
        catch { lock (_gate) _pending = false; throw; }
        // The source original can finish on a worker. The common visual refresh
        // reads the mounted Avalonia slot and must reenter its native dispatcher.
        await Dispatcher.UIThread.InvokeAsync<Task>(() =>
            RefreshVisualAfterDraftChangeAsync(press.TabId, press.Revision, stack.ChildId, token).AsTask()).GetTask().Unwrap();
    }
}
