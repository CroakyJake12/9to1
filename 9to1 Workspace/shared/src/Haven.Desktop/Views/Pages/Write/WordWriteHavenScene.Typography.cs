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
          .Concat(CuiFontLibrary.GetFamilies().OrderBy(f => f.Origin != CuiFontOrigin.BuiltIn)
              .Select(f => f.Name))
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
        var popup = ToolCard(anchor, "Write.Format." + type, label, type == Typography.Size ? 190 : type == Typography.Family ? 318 : 266, 440);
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
        var active = editor.FormattingAtSelection().First;
        void ShowWeights(string family, int[] weights)
        {
            foreach (var child in card.Children.Skip(1).ToArray()) card.Remove(child);
            card.ScrollY = 0;
            var back = Btn("Write.Font.Back", "All fonts");
            back.IconKey = "arrow-left";
            back.Invoked += (_, _) => OwnOriginalCallback(Rebuild);
            card.Add(back);
            foreach (var weight in weights)
            {
                var label = weight switch
                {
                    100 => "Thin", 200 => "Extra light", 300 => "Light", 400 => "Regular",
                    500 => "Medium", 600 => "Semi bold", 700 => "Bold", 800 => "Extra bold",
                    900 => "Black", 1000 => "Extra black", _ => "Weight"
                };
                var face = Btn($"Write.Font.Weight.{weight}", $"{family} · {label} {weight}");
                face.SetValue(HavenProperties.FontFamily, family);
                face.SetValue(HavenProperties.FontWeight, weight);
                face.SetValue(HavenProperties.FontSize, 15d);
                if (active?.FontFamily == family && active.EffectiveFontWeight == weight) face.IconKey = "check";
                face.Invoked += (_, _) => OwnOriginalCallback(() =>
                    CommitTool(popup, editor, () => editor.SetFontFace(family, weight)));
                card.Add(face);
            }
        }

        const int pageSize = 16;
        int page = 0;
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
            // Decorative Rubik families stay searchable but take a single
            // disclosure when browsing, so the base family stays easy to find.
            if (type == Typography.Family && term.Length == 0)
                matches = matches.Where(name => !name.StartsWith("Rubik ", StringComparison.Ordinal));
            var visibleNames = matches.Skip(page * pageSize).Take(pageSize + 1).ToArray();
            if (page > 0)
            {
                var previous = Btn("Write.Font.PreviousResults", "Previous results");
                previous.IconKey = "chevron-up";
                previous.Invoked += (_, _) => OwnOriginalCallback(() => { page--; Rebuild(); });
                card.Add(previous);
            }
            foreach (var name in visibleNames.Take(pageSize))
            {
                var style = type == Typography.Style ? styles.First(s => s.Name == name) : null;
                var title = type == Typography.Size ? name + " pt" : name;
                var row = Btn($"Write.Format.Result.{index++}", title);
                row.SetValue(HavenProperties.MinHeight, HavenLength.Px(32));
                row.SetValue(HavenProperties.FontSize, style is null ? (type == Typography.Family ? 16d : 13d) : Math.Clamp(style.Character.FontSize * .8, 13, 20));
                row.SetValue(HavenProperties.FontWeight, style?.Character.EffectiveFontWeight ?? (type == Typography.Family ? 400 : 500));
                if (type == Typography.Family || style is not null)
                    row.SetValue(HavenProperties.FontFamily, style?.Character.FontFamily ?? name);
                row.Invoked += (_, _) => OwnOriginalCallback(() => CommitTool(popup, editor, () =>
                {
                    if (style is not null) editor.ApplyStyle(style.Id);
                    else if (type == Typography.Family) editor.SetFontFamily(name);
                    else if (TrySize(name, out var points)) editor.SetFontSize(points);
                }));
                var weights = type == Typography.Family ? CuiFontLibrary.AvailableWeights(name, active?.Italic == true) : [];
                if (weights.Length > 1)
                {
                    var group = new Container { Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
                    group.SetValue(HavenProperties.Gap, HavenLength.Px(4));
                    group.Add(row);
                    var more = Btn($"Write.Font.Faces.{index}", "Weights");
                    more.Accessibility.AccessibleName = $"Choose a weight for {name}";
                    more.SetValue(HavenProperties.Column, 1);
                    more.Invoked += (_, _) => OwnOriginalCallback(() => ShowWeights(name, weights));
                    group.Add(more);
                    card.Add(group);
                }
                else card.Add(row);
                if (type == Typography.Family && name == "Rubik" && term.Length == 0)
                {
                    var variants = Btn("Write.Font.RubikVariants", "Rubik variants");
                    variants.IconKey = "chevron-right";
                    variants.Invoked += (_, _) => OwnOriginalCallback(() =>
                    {
                        search.Text = "Rubik";
                        FocusRequested?.Invoke(search);
                    });
                    card.Add(variants);
                }
            }
            if (visibleNames.Length > pageSize)
            {
                var moreResults = Btn("Write.Font.MoreResults", "Next results");
                moreResults.IconKey = "chevron-down";
                moreResults.Invoked += (_, _) => OwnOriginalCallback(() => { page++; Rebuild(); });
                card.Add(moreResults);
            }
            if (index == 0) card.Add(Caption("No match. Try another name."));
        }
        search.TextChanged += (_, _) => OwnOriginalCallback(() => { if (_openPopup == popup) { page = 0; Rebuild(); } });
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
