using System.Text.Json;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Present;

/// <summary>Project inert, editable Work content. Presentation actions, linked sources,
/// native media handles and application markup are never imported from OS data.</summary>
internal static class PresentTransfer
{
    internal static (string Text, byte[]? Portable) Export(HomeProductivityEngine engine,
        HomeProductivityContext context, IReadOnlyList<PresentElement> elements)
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
                    selection.Add(new HomeVectorShapeObjectHandler().Project(shape));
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

    private static NotesTextRun Run(string text, PresentTextStyle style) => new()
    {
        Text = text, FontFamily = style.FontFamily, FontSize = style.FontSizePoints,
        Bold = style.Bold, Italic = style.Italic, Underline = style.Underline,
        Foreground = style.Color
    };

    internal static List<PresentElement> Import(HomeProductivityEngine engine, HomeProductivityContext context,
        IReadOnlyList<HomeProductivityObject> objects)
    {
        var result = new List<PresentElement>(objects.Count);
        var step = .76 / Math.Max(1, objects.Count);
        foreach (var item in objects)
        {
            var element = new PresentElement
            {
                Id = item.ObjectId, X = .10, Y = .14 + step * result.Count,
                Width = .80, Height = Math.Min(.55, step * .9)
            };
            if (item.ObjectType == "drawing.vector")
            {
                element.Kind = PresentElementKind.Shape;
                element.VectorShape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                element.ShapeType = "custom-vector";
                element.AlternativeText = element.VectorShape.AccessibilityDescription;
                element.Width = .35;
            }
            else if (item.ObjectType == "drawing.ink")
            {
                element.Kind = PresentElementKind.SharedObject;
                var single = engine.SerializeSelection(context with { SelectedObjectIds = [item.ObjectId] }, [item]);
                element.SharedProductivityBundle = JsonSerializer.SerializeToElement(single, JsonSerializerOptions.Web);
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
                    element.Height = Math.Min(element.Height, Math.Max(.12, (1 + element.Text.Count(c => c == '\n')) * .08));
                    element.AutoFit = true;
                    if (block.ListMarker is { } marker)
                        element.TextRuns.Add(new PresentTextRunData { Text = marker.Prefix() });
                    foreach (var run in block.Runs)
                    {
                        var style = new PresentTextStyle
                        {
                            FontFamily = run.FontFamily, FontSizePoints = run.FontSize, Color = run.Foreground,
                            Bold = run.Bold, Italic = run.Italic, Underline = run.Underline,
                            HorizontalAlignment = (PresentTextHorizontalAlignment)block.Paragraph.Alignment
                        };
                        element.TextRuns.Add(new PresentTextRunData { Text = run.Text, Style = style });
                    }
                    if (element.TextRuns.Count > 0) element.TextStyle = element.TextRuns[0].Style;
                }
            }
            result.Add(element);
        }
        return result;
    }
}
