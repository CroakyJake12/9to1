using HavenOS.Apps.Canvas;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Avalonia;

namespace Haven.Desktop.Views.Pages.Present;

/// <summary>Project inert, editable Work content. Presentation actions, linked sources,
/// native media handles and application markup are never imported from OS data.</summary>
internal static class PresentTransfer
{
    internal static (string Text, byte[]? Portable) Export(HomeProductivityEngine engine,
        HomeProductivityContext context, IReadOnlyList<PresentElement> elements, PresentSlideSize slideSize)
    {
        var selection = new List<HomeProductivityObject>();
        var fallback = new List<string>();
        var complete = true;
        foreach (var element in elements)
        {
            switch (element.Kind)
            {
                case PresentElementKind.Group:
                    // The group container has no additional visual content.
                    break;
                case PresentElementKind.Text:
                    var block = NotesBlock.CreateParagraph(element.Text);
                    block.Id = element.Id;
                    block.Paragraph.Alignment = (NotesTextAlignment)element.TextStyle.HorizontalAlignment;
                    block.Runs = element.TextRuns.Count == 0
                        ? [Run(element.Text, element.TextStyle)]
                        : element.TextRuns.Select(run => Run(run.Text, run.Style)).ToList();
                    RestoreStructure(element, block);
                    selection.Add(WorkTransfer.Project(block));
                    fallback.Add(element.Text);
                    break;
                case PresentElementKind.Table:
                    var table = new NotesBlock { Id = element.Id, Kind = NotesBlockKind.Table,
                        Table = DocumentTable.FromPresentation(element.ReadTable()) };
                    selection.Add(WorkTransfer.Project(table));
                    fallback.Add(WorkTransfer.PlainText(table));
                    break;
                case PresentElementKind.Shape when element.VectorShape is { } shape:
                    var frame = new WorkShapeFrame(element.Width * slideSize.WidthInches * 96,
                        element.Height * slideSize.HeightInches * 96);
                    var copy = DocumentVectorShapes.Clone(shape);
                    copy.Transform.RotationDegrees += element.RotationDegrees;
                    selection.Add(frame.Project(copy));
                    fallback.Add(string.IsNullOrWhiteSpace(shape.Name) ? "Shape" : shape.Name);
                    break;
                case PresentElementKind.SharedObject when element.SharedProductivityBundle is { } bundle:
                    selection.AddRange(engine.ParseBundle(bundle.GetRawText()).Objects);
                    fallback.Add("Drawing");
                    break;
                default:
                    complete = false;
                    fallback.Add(string.IsNullOrWhiteSpace(element.AlternativeText) ? element.Kind.ToString() : element.AlternativeText);
                    break;
            }
        }
        var text = string.Join(Environment.NewLine, fallback);
        return (text, complete && selection.Count > 0 ? WorkTransfer.Encode(engine, context, selection, text) : null);
    }

    private static void RestoreStructure(PresentElement element, NotesBlock block)
    {
        if (element.TextStructure is not { } structure) return;
        if (structure.Kind == NotesBlockKind.List)
        {
            if (ReadList(element.Text, structure) is not { } list) return;
            block.Kind = NotesBlockKind.List;
            block.List = list;
            block.Runs.Clear();
            block.PlainText = "";
            return;
        }
        if (structure.Kind is not (NotesBlockKind.Heading or NotesBlockKind.Quote or
            NotesBlockKind.Code or NotesBlockKind.Paragraph)) return;
        block.Kind = structure.Kind;
        block.StyleId = structure.StyleId;
        if (structure.Marker is not { Level: >= 0 and <= 100 } marker || !Enum.IsDefined(marker.Kind)) return;
        var prefix = marker.Prefix();
        if (!element.Text.StartsWith(prefix, StringComparison.Ordinal)) return;
        // Range formatting may have split the original prefix over several runs.
        var remaining = prefix.Length;
        foreach (var run in block.Runs)
        {
            var skip = Math.Min(run.Text.Length, remaining);
            run.Text = run.Text[skip..];
            remaining -= skip;
            if (remaining == 0) break;
        }
        block.Runs.RemoveAll(run => run.Text.Length == 0);
        block.ListMarker = marker;
        block.PlainText = element.Text[prefix.Length..];
    }

    private static NotesListData? ReadList(string text, PresentTextStructure structure)
    {
        // Keep edits to the body and check marks. If the user replaced the list layout,
        // copy exactly what is on the slide as text rather than guessing row boundaries.
        if (structure.ListKind is not { } kind || !Enum.IsDefined(kind) ||
            structure.Rows is not { Length: > 0 and <= 10000 } rows || text.Length > 1_000_000) return null;
        var list = new NotesListData { Kind = kind, StartNumber = structure.StartNumber };
        var lines = text.Split('\n');
        var next = 0;
        foreach (var row in rows)
        {
            if (row is not { Level: >= 0 and <= 100, LineCount: > 0 } || row.LineCount > lines.Length - next)
                return null;
            var value = string.Join("\n", lines, next, row.LineCount);
            next += row.LineCount;
            var number = list.StartNumber + list.Items.Count;
            var check = kind == NotesListKind.Checklist &&
                value.StartsWith(WorkTransfer.ListPrefix(kind, row.Level, number, true), StringComparison.Ordinal);
            var prefix = WorkTransfer.ListPrefix(kind, row.Level, number, check);
            if (!value.StartsWith(prefix, StringComparison.Ordinal)) return null;
            list.Items.Add(new NotesListItem { Level = row.Level, Checked = check, Text = value[prefix.Length..] });
        }
        return next == lines.Length ? list : null;
    }

    private static NotesTextRun Run(string text, PresentTextStyle style) => new()
    {
        Text = text, FontFamily = style.FontFamily, FontSize = style.FontSizePoints,
        Bold = style.Bold, Italic = style.Italic, Underline = style.Underline,
        Foreground = style.Color
    };

    internal static List<PresentElement> Import(HomeProductivityEngine engine, HomeProductivityContext context,
        IReadOnlyList<HomeProductivityObject> objects, PresentSlide slide, PresentSlideSize slideSize)
    {
        var ink = objects.Where(value => value.ObjectType == "drawing.ink").ToArray();
        var height = Math.Max(540, 960 * slideSize.HeightInches / slideSize.WidthInches);
        var width = height * slideSize.WidthInches / slideSize.HeightInches;
        var slideId = slide.Id;
        var area = new Rect(0, 0, width, height);
        static bool VisibleContent(PresentElement element) => element.Visible && element.Opacity > 0 &&
            element.Kind != PresentElementKind.Group &&
            (element.Kind != PresentElementKind.Text || !string.IsNullOrWhiteSpace(element.Text));
        Rect Bounds(PresentElement item) => new(item.X * width, item.Y * height, item.Width * width, item.Height * height);
        var occupied = slide.Elements.Where(VisibleContent).Select(item => Bounds(item).Inflate(6)).ToList();
        Rect? Open(double w, double h, Point target) => occupied.Count <= 512
            ? WorkPlacement.Find(area, w, h, target, occupied) : null;

        // Keep all of the strokes in one frame. Prefer the slide at full
        // size, then leave space for the existing title or picture.
        var mixed = ink.Length > 0 && ink.Length < objects.Count;
        var room = mixed ? new Rect(0, height * .52, width, height * .48) : area;
        if (ink.Length > 0 && occupied.Count > 0)
        {
            for (var percent = 100; percent >= 40; percent -= 5)
                if (Open(room.Width * percent / 100, room.Height * percent / 100, room.Center) is { } free)
                {
                    room = free;
                    break;
                }
        }
        var placement = ink.Length == 0 ? null : CanvasSharedInkStrokeFactory.PlaceAt(engine, context, slideId,
            ink, room.Width, room.Height, room.Center.X, room.Center.Y);
        if (mixed) occupied.Add(room);
        var result = new List<PresentElement>(objects.Count);
        var step = (mixed ? .44 : .76) / Math.Max(1, objects.Count - ink.Length);
        var nextTop = mixed ? .04 : .14;
        foreach (var item in objects)
        {
            var element = new PresentElement
            {
                Id = item.ObjectId, X = .10, Y = nextTop,
                Width = .80, Height = Math.Min(.55, step * .9)
            };
            if (item.ObjectType == "drawing.vector")
            {
                element.Kind = PresentElementKind.Shape;
                element.VectorShape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                element.ShapeType = "custom-vector";
                element.AlternativeText = element.VectorShape.AccessibilityDescription;
                var frame = WorkShapeFrame.Read(item, element.VectorShape)
                    .Fit(slideSize.WidthInches * 96 * .8, slideSize.HeightInches * 96 * step * .95);
                element.Width = frame.Width / (slideSize.WidthInches * 96);
                element.Height = frame.Height / (slideSize.HeightInches * 96);
            }
            else if (item.ObjectType == "drawing.ink")
            {
                element.Kind = PresentElementKind.SharedObject;
                var bundle = placement![item.ObjectId];
                var scene = CanvasSharedInkStrokeFactory.RenderScene(engine, context, slideId, [bundle]);
                element.SharedProductivityBundle = bundle;
                element.Properties["9to1.ink.crop"] = "1";
                element.AlternativeText = "Drawing stroke";
                element.X = scene.X / width;
                element.Y = scene.Y / height;
                element.Width = scene.Width / width;
                element.Height = scene.Height / height;
            }
            else
            {
                var block = WorkTransfer.ReadNotes(item);
                if (block.Table is { } table)
                {
                    var converted = DocumentTable.ToPresentation(table);
                    element.Kind = PresentElementKind.Table;
                    element.AlternativeText = $"{converted.Rows} by {converted.Columns} table";
                    element.WriteTable(converted);
                    element.Height = Math.Min(element.Height, Math.Max(.14, converted.Rows * .075));
                }
                else
                {
                    element.Kind = PresentElementKind.Text;
                    element.Text = WorkTransfer.PlainText(block);
                    element.TextStructure = new(block.Kind, block.StyleId, block.ListMarker,
                        block.List?.Kind, block.List?.StartNumber ?? 1, block.List?.Items.Select(row =>
                            new PresentListRow(row.Level, 1 + row.Text.Count(c => c == '\n'))).ToArray());
                    element.Height = Math.Min(element.Height, Math.Max(.12, (1 + element.Text.Count(c => c == '\n')) * .08));
                    element.AutoFit = true;
                    foreach (var run in block.Runs)
                    {
                        var style = new PresentTextStyle
                        {
                            FontFamily = run.FontFamily, FontSizePoints = run.FontSize,
                            Color = run.Foreground == NotesTextRun.AutomaticInk ? "" : run.Foreground,
                            Bold = run.Bold, Italic = run.Italic, Underline = run.Underline,
                            HorizontalAlignment = (PresentTextHorizontalAlignment)block.Paragraph.Alignment
                        };
                        element.TextRuns.Add(new PresentTextRunData { Text = run.Text, Style = style });
                    }
                    if (element.TextRuns.Count > 0) element.TextStyle = element.TextRuns[0].Style;
                    if (block.ListMarker is { } marker)
                        element.TextRuns.Insert(0, new PresentTextRunData { Text = marker.Prefix(), Style = element.TextStyle });
                }
            }
            if (item.ObjectType != "drawing.ink")
            {
                var frame = Bounds(element);
                if (occupied.Count > 0 && Open(frame.Width, frame.Height, frame.Center) is { } free)
                {
                    element.X = free.Left / width;
                    element.Y = free.Top / height;
                }
                occupied.Add(Bounds(element).Inflate(6));
                nextTop += step;
            }
            result.Add(element);
        }
        return result;
    }
}
