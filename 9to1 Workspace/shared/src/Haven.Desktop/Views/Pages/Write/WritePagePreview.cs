using Haven.Application;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Scale the draft to the available space without mutating the
/// document or the retained layout during the paint pass.</summary>
internal sealed class WritePagePreview : HavenElement, IHavenDrawCommandSource
{
    private WritePageLayout? _layout;
    public WritePagePreview()
    {
        Name = "Write.LayoutPane.Preview";
        Accessibility.Role = HavenAccessibleRole.Image;
        SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SetValue(HavenProperties.Height, HavenLength.Px(138));
        SetValue(HavenProperties.Background, "Surface");
        SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
    }

    public void Show(WritePageLayout layout, string description)
    {
        _layout = layout;
        Accessibility.AccessibleName = description;
        Invalidate();
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        if (_layout is not { } page || page.Error() is not null || Bounds.Width < 20 || Bounds.Height < 20) return;
        var scale = Math.Min((Bounds.Width - 20) / page.Width, (Bounds.Height - 20) / page.Height);
        var paper = new HavenRect(Bounds.X + (Bounds.Width - page.Width * scale) / 2,
            Bounds.Y + (Bounds.Height - page.Height * scale) / 2, page.Width * scale, page.Height * scale);
        context.Add(new HavenFillRoundedRectCommand(paper, new HavenSolidBrush(255, 251, 251, 252), 3, opacity));
        var top = paper.Y + scale * page.Top;
        var left = paper.X + scale * page.Left;
        var height = scale * (page.Height - page.Top - page.Bottom);
        foreach (var width in page.ColumnWidths())
        {
            var column = new HavenRect(left, top, width * scale, height);
            context.Add(new HavenFillRoundedRectCommand(column, new HavenSolidBrush(255, 223, 235, 253), 1, opacity));
            for (var row = 0; row * 6 + 6 < height && column.Width > 5; row++)
            {
                var length = (column.Width - 4) * (row % 5 == 4 ? .6 : 1);
                var bar = new HavenRect(left + 2, top + row * 6 + 3, length, 2);
                context.Add(new HavenFillRoundedRectCommand(bar, new HavenSolidBrush(255, 100, 141, 196), 1, opacity));
            }
            left += (width + page.Gap) * scale;
        }
        if (page.Numbered && page.Bottom * scale > 4 && paper.Width > 8)
            context.Add(new HavenFillRoundedRectCommand(new(paper.X + paper.Width / 2 - 2, paper.Bottom - page.Bottom * scale * .5, 4, 2),
                new HavenSolidBrush(255, 85, 96, 115), 1, opacity));
    }
}
