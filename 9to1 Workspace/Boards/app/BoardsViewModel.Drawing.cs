using CakeOS.Apps.Boards.Contract;
using Haven.Application;
using Haven.Core;

namespace CakeOS.Apps.Boards.App;

public sealed partial class BoardsViewModel
{
    internal bool CanEditDrawing => !IsDrawMode && CanEdit && IsEditMode && IsNativePage && !IsCanvasLocked &&
        _session is ContractSessionAdapter && FindBlock(SelectedBlockId)?.Kind == "drawing";

    internal async Task EditDrawingAsync(string command, CancellationToken token)
    {
        if (_disposed || EditorLifetimeEnded || !CanEditDrawing || _session is not ContractSessionAdapter adapter ||
            adapter.CapturePageTarget(SelectedPageId) is not { } target || FindBlock(SelectedBlockId) is not { } original) return;
        var selection = Interlocked.Read(ref _clipboardSelectionEpoch);
        bool Same() => !_disposed && !EditorLifetimeEnded && !token.IsCancellationRequested && CanEdit && IsEditMode &&
            !IsDrawMode && ReferenceEquals(adapter, _session) && SelectedPageId == target.PageId && SelectedBlockId == original.Id &&
            selection == Interlocked.Read(ref _clipboardSelectionEpoch);
        var colour = command switch
        {
            "DrawingBlue" => "#FF1A73E8",
            "DrawingGreen" => "#FF1E8E3E",
            "DrawingPurple" => "#FF9334E6",
            "DrawingRed" => "#FFD32F2F",
            "DrawingBlack" => "#FF151619",
            _ => null
        };
        if (colour is null && command is not ("DrawingSmaller" or "DrawingLarger")) return;
        try
        {
            ShowEditIssue("");
            var applied = await adapter.ApplyPageEditAsync(target, Same, (notes, page) =>
            {
                if (page.IsCanvasLocked || page.Blocks.SingleOrDefault(block => block.Id == original.Id) is not
                    { Kind: HavenRichBlockKind.Drawing, Drawing: { } drawing } item)
                    throw new InvalidOperationException("The drawing changed.");
                if (colour is null)
                {
                    var width = Math.Clamp(item.Width * (command == "DrawingLarger" ? 1.25 : .8), 24, 720);
                    var height = Math.Clamp(item.Height * width / item.Width, 1, HavenRichBlockLayoutGeometry.CoordinateLimit);
                    if (item.Layout == HavenRichBlockLayouts.Absolute)
                    {
                        HavenRichNotesOps.PlaceBlock(notes, page.Id, item.Id, item.X, item.Y, width, height, item.ZOrder);
                        return;
                    }
                    item.Width = width;
                    item.Height = height;
                }
                else if (drawing.Shape is { } shape)
                {
                    foreach (var path in shape.Paths.Where(path => path.Id != shape.ClippingPathId))
                    {
                        if (path.Fill.Kind == DocumentVectorFillKind.None && path.Stroke.Enabled)
                            path.Stroke.Color = colour;
                        else
                        {
                            path.Fill.Color = colour;
                            path.Fill.Kind = DocumentVectorFillKind.Solid;
                        }
                    }
                }
                else
                {
                    item.Drawing = drawing with { Ink = drawing.Ink.Select(stroke => stroke with
                    {
                        RevisionId = Guid.NewGuid(),
                        ResolvedBrushProperties = stroke.ResolvedBrushProperties with { Color = colour }
                    }).ToList() };
                }
                HavenRichNotesOps.TouchNotes(notes);
            }, token);
            if (applied && !_disposed && !EditorLifetimeEnded) RefreshAfterEdit();
            else if (Same()) ShowEditIssue("The drawing changed. Select it again.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or BoardsFailureException)
        {
            ShowEditIssue("Couldn’t edit this drawing. Check the page and select it again.");
        }
    }
}
