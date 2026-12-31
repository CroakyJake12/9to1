using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace HavenOS.Home.NativeUI;

/// <summary>Shared paint choices for scene and input-backed tables. Authored paper
/// colours are independent of the surrounding app theme.</summary>
public static class WorkTableColours
{
    public static Color Resolve(string? value, string fallback) =>
        Color.TryParse(value ?? "", out var colour) && colour.A != 0 ? colour : Color.Parse(fallback);

    public static Color Ink(DocumentCellLayout cell)
    {
        if (!string.IsNullOrWhiteSpace(cell.Foreground)) return Resolve(cell.Foreground, DocumentTable.Ink);
        var fill = Resolve(cell.Background, DocumentTable.Paper);
        static double Linear(byte channel)
        {
            var c = channel / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        var luminance = .2126 * Linear(fill.R) + .7152 * Linear(fill.G) + .0722 * Linear(fill.B);
        return Color.Parse(luminance > .179 ? DocumentTable.Ink : DocumentTable.Paper);
    }
}

/// <summary>Editable 9UI grid for flow and spatial work surfaces. The document supplies
/// text and track geometry, never markup. The owner binds edits to its one history.</summary>
public static class WorkTableView
{
    private const string Template = """
        <Cui>
          <Container Type="Grid" CellGap="0" Padding="0" HorizontalAlignment="Stretch" AccessibleName="Table">
            <Input Type="Text" AcceptsReturn="true" TextWrapping="Wrap" HorizontalAlignment="Stretch"
                   VerticalAlignment="Stretch" Padding="6 4" MinHeight="0" MinWidth="0"
                   CornerRadius="0" FontFamily="Montserrat" />
          </Container>
        </Cui>
        """;
    private static readonly Lazy<CuiDocument> Definition = new(() =>
        new CuiRichParser().Parse(Template, "WorkTableView.cui"));

    public static Control Create(NotesTableData source, CuiControlLoader loader,
        Action<TextBox, DocumentCellLayout> bind)
    {
        try
        {
            var table = DocumentTable.Expand(source);
            var format = table.Format;
            var rows = table.Rows.Count;
            var columns = table.Rows[0].Cells.Count;
            var cells = DocumentTable.Layout(table, format?.Width > 0 ? format.Width : 1).Cells;
            var document = Definition.Value;
            var template = document.Components.Single();
            var input = template.Children.Single();
            var children = cells.Select((cell, i) =>
            {
                var properties = new Dictionary<string, CuiValue>(input.Properties, StringComparer.OrdinalIgnoreCase);
                void Track(string name, int value) =>
                    properties[name] = new CuiLiteralValue(value.ToString(CultureInfo.InvariantCulture), input.Span);
                Track("Row", cell.Row);
                Track("Column", cell.Column);
                Track("RowSpan", cell.Cell.RowSpan);
                Track("ColumnSpan", cell.Cell.ColumnSpan);
                return new CuiComponent(input.Type, "WorkCell" + i, input.Classes, properties, input.Actions,
                    [], null, null, input.Span);
            }).ToArray();
            var grid = new CuiComponent(template.Type, template.Name, template.Classes, template.Properties,
                template.Actions, children, null, null, template.Span);
            var (root, _) = loader.TryLoad(document with { Components = [grid] });
            if (root is not CuiContainerControl { Layout: Grid layout } view ||
                view.AuthoredChildren.Count != cells.Count)
                throw new InvalidDataException("The editable table could not be displayed.");
            var inputs = view.AuthoredChildren;
            var edges = DocumentTable.Edges(columns, columns, format?.ColumnWidths);
            for (var i = 0; i < columns; i++)
                layout.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(edges[i + 1] - edges[i], GridUnitType.Star)));
            for (var i = 0; i < rows; i++)
            {
                var h = format?.RowHeights is { } heights && i < heights.Length ? heights[i] : 0;
                layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = h > 0 ? h : DocumentTable.RowHeight });
            }
            view.HorizontalAlignment = format?.Alignment.ToLowerInvariant() switch
            {
                "left" => HorizontalAlignment.Left,
                "right" => HorizontalAlignment.Right,
                "center" => HorizontalAlignment.Center,
                _ => HorizontalAlignment.Stretch
            };
            if (format?.Width > 0) view.Width = format.Width;
            view.CornerRadius = new CornerRadius(Math.Clamp(format?.CornerRadius ?? 0, 0, 128));
            view.ClipToBounds = true;
            loader.WireBindings(view);
            for (var i = 0; i < cells.Count; i++)
            {
                if (inputs[i] is not TextBox box) throw new InvalidDataException("The selected cell is unavailable.");
                Present(box, cells[i]);
                bind(box, cells[i]);
            }
            view.DetachedFromVisualTree += (_, _) => loader.Dispose();
            return view;
        }
        catch { loader.Dispose(); throw; }
    }

    private static void Present(TextBox input, DocumentCellLayout cell)
    {
        var style = cell.Cell.Format;
        var ink = WorkTableColours.Ink(cell);
        var fill = WorkTableColours.Resolve(cell.Background, DocumentTable.Paper);
        var rule = WorkTableColours.Resolve(cell.Border, DocumentTable.Rule);
        var width = Math.Clamp(cell.LineWidth, 0, 16);
        var weight = style?.Bold == true || cell.Header ? FontWeight.SemiBold : FontWeight.Normal;
        var italic = style?.Italic == true ? FontStyle.Italic : FontStyle.Normal;
        input.Text = cell.Cell.Text;
        input.UndoLimit = 0;
        void Set(string key, object value) =>
            CuiPropertyPresentation.Set(input, key, value, CuiPropertyLevel.Instance, "Work table cell");
        Set("Foreground", new SolidColorBrush(ink));
        Set("Background", new SolidColorBrush(fill));
        Set("BorderBrush", new SolidColorBrush(rule));
        Set("BorderWidth", new Thickness(cell.Column == 0 ? width : 0, cell.Row == 0 ? width : 0, width, width));
        Set("FontSize", DocumentTable.TextSize);
        Set("FontWeight", weight);
        Set("FontStyle", italic);
        input.CaretBrush = new SolidColorBrush(ink);
        input.TextAlignment = style?.Alignment.ToLowerInvariant() switch
        {
            "center" => TextAlignment.Center, "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify, _ => TextAlignment.Left
        };
        input.VerticalContentAlignment = cell.Cell.VerticalAlignment?.ToLowerInvariant() switch
        {
            "top" => VerticalAlignment.Top, "bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Center
        };
        AutomationProperties.SetName(input, $"Table cell row {cell.Row + 1} column {cell.Column + 1}");
        if (style is not null && (style.Underline || style.Baseline is "superscript" or "subscript"))
        {
            var baseline = style.Baseline switch
            {
                "superscript" => BaselineAlignment.Superscript, "subscript" => BaselineAlignment.Subscript,
                _ => BaselineAlignment.Baseline
            };
            void UpdateText()
            {
                var text = input.Text ?? "";
                CuiFormattedTextInput.SetPresentation(input, new CuiFormattedText(text, text.Length == 0 ? [] :
                    [new CuiFormattedTextRun(text, weight, italic, Underline: style.Underline, Baseline: baseline)]));
            }
            UpdateText();
            input.TextChanged += (_, _) => UpdateText();
        }
    }
}
