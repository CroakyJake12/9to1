using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;

namespace HavenOS.Home.NativeUI;

/// <summary>Editable content for a Work block. The host supplies placement,
/// edit history and input commands. Document text is always data.</summary>
public static class WorkBlockView
{
    private const string TextInput = """
        <Cui>
          <Input Type="Text" AcceptsReturn="true" TextWrapping="Wrap" HorizontalAlignment="Stretch"
                 VerticalAlignment="Stretch" Padding="8 6" MinWidth="0" MinHeight="0" BorderWidth="0"
                 CornerRadius="0" Background="#FFFFFFFF" Foreground="#FF232A34" FontFamily="Montserrat" />
        </Cui>
        """;

    public static TextBox CreateText(NotesBlock block, CuiControlLoader loader)
    {
        try
        {
            var view = loader.LoadMarkup(TextInput, "WorkBlockView.cui");
            if (view.Root is not TextBox input || view.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("This text block cannot be displayed.");
            input.UndoLimit = 0;
            input.Text = WorkTransfer.PlainText(block);
            input.CaretBrush = new SolidColorBrush(Color.Parse(DocumentTable.Ink));
            AutomationProperties.SetName(input, block.Kind switch
            {
                NotesBlockKind.Heading => "Heading", NotesBlockKind.Code => "Code",
                NotesBlockKind.Quote => "Quote", NotesBlockKind.List => "List", _ => "Text block"
            });
            ApplyText(input, block);
            input.DetachedFromVisualTree += (_, _) => loader.Dispose();
            return input;
        }
        catch { loader.Dispose(); throw; }
    }

    public static void ApplyText(TextBox input, NotesBlock block)
    {
        var character = block.Runs.FirstOrDefault() ?? WorkTransfer.DefaultCharacter(block);
        CuiPropertyPresentation.Set(input, "FontSize", character.FontSize, CuiPropertyLevel.Instance, "Work block");
        CuiPropertyPresentation.Set(input, "FontWeight", (FontWeight)character.EffectiveFontWeight,
            CuiPropertyLevel.Instance, "Work block");
        input.TextAlignment = block.Paragraph.Alignment switch
        {
            NotesTextAlignment.Center => TextAlignment.Center,
            NotesTextAlignment.Right => TextAlignment.Right,
            NotesTextAlignment.Justify => TextAlignment.Justify,
            _ => TextAlignment.Left
        };
        var text = input.Text ?? "";
        if (block.List is not null || block.Runs.Count == 0 || text != WorkTransfer.PlainText(block))
        {
            CuiFormattedTextInput.SetPresentation(input, null);
            return;
        }
        var runs = new List<CuiFormattedTextRun>();
        if (block.ListMarker is { } marker) runs.Add(new(marker.Prefix()));
        foreach (var run in block.Runs)
        {
            if (run.Text.Length == 0) continue;
            var foreground = run.Foreground == NotesTextRun.AutomaticInk ? DocumentTable.Ink : run.Foreground;
            runs.Add(new(run.Text, (FontWeight)run.EffectiveFontWeight,
                run.Italic || block.Kind == NotesBlockKind.Quote ? FontStyle.Italic : FontStyle.Normal,
                run.FontFamily, run.FontSize,
                run.Underline, run.StrikeThrough,
                Foreground: WorkTableColours.Resolve(foreground, DocumentTable.Ink),
                Background: Color.TryParse(run.Background, out var fill) && fill.A != 0 ? fill : null));
        }
        CuiFormattedTextInput.SetPresentation(input, runs.Count == 0 ? null : new CuiFormattedText(text, runs));
    }

    /// <summary>Render only the document's bounded vector geometry. The surrounding
    /// editor supplies all controls, hit testing and selection feedback.</summary>
    public static Control CreateShape(DocumentVectorShape shape) => new ShapeContent(shape);

    /// <summary>A scalable picture for hosts that place authored content in
    /// a media frame. It shares the editable surface's exact geometry.</summary>
    public static IImage ShapeImage(DocumentVectorShape shape)
    {
        var content = new VectorPaths(shape);
        var drawing = new DrawingGroup();
        var size = new Size(shape.ViewBox.Width, shape.ViewBox.Height);
        using (var context = drawing.Open())
        {
            context.FillRectangle(Brushes.Transparent, new Rect(size));
            content.Paint(context, size);
        }
        return new DrawingImage(drawing);
    }

    /// <summary>Draw authored paths in a retained document scene. Handles
    /// and selection belong to the editor and never enter this drawing.</summary>
    public static void DrawShape(DrawingContext context, DocumentVectorShape shape, Rect destination)
    {
        using var translate = context.PushTransform(Matrix.CreateTranslation(destination.X, destination.Y));
        new VectorPaths(shape).Paint(context, destination.Size, clipToFrame: false);
    }

    private sealed class ShapeContent : Control
    {
        private readonly VectorPaths _content;

        internal ShapeContent(DocumentVectorShape shape)
        {
            AutomationProperties.SetName(this, shape.Name);
            _content = new VectorPaths(shape);
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            _content.Paint(context, Bounds.Size);
        }
    }

    private sealed class VectorPaths
    {
        private readonly DocumentVectorViewBox _box;
        private readonly List<(Guid Id, StreamGeometry Path, IBrush? Fill, Pen? Line)> _paths = [];
        private readonly StreamGeometry? _clip;

        internal VectorPaths(DocumentVectorShape shape)
        {
            _box = shape.ViewBox;
            foreach (var path in shape.Paths)
            {
                var geometry = new StreamGeometry();
                Point Map(DocumentVectorPoint source)
                {
                    var point = DocumentVectorShapes.TransformPoint(shape, source);
                    return new Point(point.X, point.Y);
                }
                using (var pen = geometry.Open())
                {
                    pen.SetFillRule(path.FillRule == DocumentVectorFillRule.NonZero ? FillRule.NonZero : FillRule.EvenOdd);
                    foreach (var sub in path.Subpaths.Where(sub => sub.Nodes.Count != 0))
                    {
                        pen.BeginFigure(Map(sub.Nodes[0].Point), true);
                        foreach (var node in sub.Nodes.Skip(1))
                        {
                            var end = Map(node.Point);
                            if (node.IncomingSegment == DocumentVectorSegmentKind.Cubic &&
                                node.Control1 is { } first && node.Control2 is { } second)
                                pen.CubicBezierTo(Map(first), Map(second), end);
                            else if (node.IncomingSegment == DocumentVectorSegmentKind.Quadratic && node.Control1 is { } control)
                                pen.QuadraticBezierTo(Map(control), end);
                            else pen.LineTo(end);
                        }
                        pen.EndFigure(sub.Closed);
                    }
                }
                if (shape.ClippingPathId == path.Id) { _clip = geometry; continue; }
                SolidColorBrush Colour(string value, double opacity) =>
                    new(Color.TryParse(value, out var color) ? color : Colors.Transparent, opacity * path.Opacity);
                var area = path.Fill.Kind == DocumentVectorFillKind.None ? null : Colour(path.Fill.Color, path.Fill.Opacity);
                var stroke = path.Stroke;
                var line = !stroke.Enabled || stroke.Width <= 0 ? null : new Pen(Colour(stroke.Color, stroke.Opacity), stroke.Width,
                    lineCap: stroke.Cap switch
                    {
                        DocumentVectorLineCap.Round => PenLineCap.Round, DocumentVectorLineCap.Square => PenLineCap.Square,
                        _ => PenLineCap.Flat
                    },
                    lineJoin: stroke.Join switch
                    {
                        DocumentVectorLineJoin.Round => PenLineJoin.Round, DocumentVectorLineJoin.Bevel => PenLineJoin.Bevel,
                        _ => PenLineJoin.Miter
                    });
                _paths.Add((path.Id, geometry, area, line));
            }
        }

        internal void Paint(DrawingContext context, Size size, bool clipToFrame = true)
        {
            if (size.Width <= 0 || size.Height <= 0 || _box.Width <= 0 || _box.Height <= 0) return;
            using var clip = clipToFrame ? context.PushClip(new Rect(size)) : default;
            using var layer = context.PushTransform(Matrix.CreateTranslation(-_box.X, -_box.Y) *
                Matrix.CreateScale(size.Width / _box.Width, size.Height / _box.Height));
            using var mask = _clip is null ? default : context.PushGeometryClip(_clip);
            foreach (var item in _paths) context.DrawGeometry(item.Fill, item.Line, item.Path);
        }
    }
}
