using System.Globalization;
using CakeOS.Cui.Themes.Fonts;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private enum Typography { Style, Family, Size }
    internal event Action<HavenElement>? FocusRequested;
    private static string[] DocumentFonts() =>
        new[] { "Montserrat", "Carlito", "Calibri" }
          .Concat(CuiFontLibrary.GetFamilies().Select(f => f.Name))
          .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void Searchable(Select field, Typography type)
    {
        field.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            field.IsExpanded = false;
            OpenTypography(field, type);
        });
    }

    private void OpenTypography(HavenElement anchor, Typography type)
    {
        if (_editor is not { AllowsDirectEdit: true } editor || _hostReadOnly) return;
        var label = type switch
        {
            Typography.Style => "Find a style",
            Typography.Family => "Find a font",
            _ => "Font size"
        };
        var popup = ToolCard(anchor, "Write.Format." + type, label, type == Typography.Size ? 190 : 266, 432);
        var search = Field("Write.Format.Search." + type, label, type == Typography.Size ? "Size in points" : label);
        var card = popup.Card;
        card.Add(search);
        var styles = editor.AvailableStyles;
        var names = type switch
        {
            Typography.Style => styles.Select(s => s.Name).ToArray(),
            Typography.Family => DocumentFonts(),
            _ => CommonSizes
        };
        void Rebuild()
        {
            foreach (var child in card.Children.Skip(1).ToArray()) card.Remove(child);
            card.ScrollY = 0;
            var term = search.Text.Trim();
            if (type == Typography.Style && term.Length == 0)
            {
                var edit = Btn("Write.Style.Edit", "Edit styles");
                edit.IconKey = "pen";
                edit.Invoked += (_, _) => OwnOriginalCallback(() => { popup.Dismiss(); OpenStyles(); });
                card.Add(edit);
            }

            IEnumerable<string> matches = names.Where(n => n.Contains(term, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(n => n.Equals(term, StringComparison.CurrentCultureIgnoreCase))
                .ThenByDescending(n => n.StartsWith(term, StringComparison.CurrentCultureIgnoreCase));
            if (type == Typography.Size && term.Length > 0)
            {
                if (!TrySize(term, out var value))
                {
                    card.Add(Caption("Enter 4 to 300 pt."));
                    return;
                }
                matches = [value.ToString("0.##", CultureInfo.InvariantCulture)];
            }
            int index = 0;
            foreach (var name in matches.Take(48))
            {
                var style = type == Typography.Style ? styles.First(s => s.Name == name) : null;
                var title = type == Typography.Size ? name + " pt" : name;
                var row = Btn($"Write.Format.Result.{index++}", title);
                row.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
                row.SetValue(HavenProperties.FontSize, style is null ? 13d : Math.Clamp(style.Character.FontSize * .8, 13, 20));
                row.SetValue(HavenProperties.FontWeight, style?.Character.Bold == true ? 700 : 500);
                if (type == Typography.Family || style is not null)
                    row.SetValue(HavenProperties.FontFamily, style?.Character.FontFamily ?? name);
                row.Invoked += (_, _) => OwnOriginalCallback(() => CommitTool(popup, editor, () =>
                {
                    if (style is not null) editor.ApplyStyle(style.Id);
                    else if (type == Typography.Family) editor.SetFontFamily(name);
                    else if (TrySize(name, out var points)) editor.SetFontSize(points);
                }));
                card.Add(row);
            }
            if (index == 0) card.Add(Caption("No match. Try another name."));
        }
        search.TextChanged += (_, _) => OwnOriginalCallback(() => { if (_openPopup == popup) Rebuild(); });
        Rebuild();
        Root.Add(popup);
        FocusRequested?.Invoke(search);
    }

    private static bool TrySize(string input, out double size) =>
        double.TryParse(input.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out size) && size is >= 4 and <= 300;
}

public sealed partial class WritePage
{
    private void FocusWriteElement(HavenElement field)
    {
        if (CanPublishOriginal) Scene.FocusElement(field);
    }
}
