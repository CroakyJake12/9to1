using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using Haven.Core.Forms;

namespace HavenOS.Forms;

/// <summary>Typed mounts of the 9UI primitives used for answers. Only the fixed templates
/// enter the parser. Titles, answers and option labels are assigned afterwards as data.</summary>
internal static class FormControls
{
    private static T Load<T>(string markup) where T : Control
    {
        var loader = new CuiControlLoader();
        if (loader.LoadMarkup(markup, "FormControls.cui").Root is not T control)
        {
            loader.Dispose();
            throw new InvalidDataException("The form input could not be displayed.");
        }
        control.DetachedFromVisualTree += (_, _) => loader.Dispose();
        return control;
    }

    public static CuiContainerControl Group(FormLayout? layout = null)
    {
        var group = new CuiContainerControl("Vertical Stack")
        {
            MinWidth = (double)(layout?.MinimumWidth ?? 0),
            MaxWidth = layout?.MaximumWidth is { } maximum ? (double)maximum : double.PositiveInfinity
        };
        group.SetCellGap((double)(layout?.Gap ?? 6));
        return group;
    }

    public static void Clear(CuiContainerControl group)
    {
        foreach (var child in group.AuthoredChildren.ToArray()) group.RemoveChild(child);
    }

    public static TextBlock Label(string? text = null)
    {
        var label = Load<TextBlock>("""<Cui><Text TextWrapping="Wrap" /></Cui>""");
        label.Text = text;
        return label;
    }

    public static Button Action(string content)
    {
        var button = Load<Button>("<Cui><Button /></Cui>");
        button.Content = content;
        return button;
    }

    public static TextBox Text(bool multiline = false) => Load<TextBox>(multiline
        ? """<Cui><Input Type="Long" /></Cui>""" : """<Cui><Input Type="Text" /></Cui>""");
    public static ComboBox Select() => Load<ComboBox>("""<Cui><Input Type="Select" /></Cui>""");
    public static ListBox List() => Load<ListBox>("""<Cui><Input Type="List" /></Cui>""");
    public static CheckBox Check() => Load<CheckBox>("""<Cui><Input Type="Checkbox" /></Cui>""");
    public static NumericUpDown Number() => Load<NumericUpDown>("""<Cui><Input Type="Number" /></Cui>""");
}
