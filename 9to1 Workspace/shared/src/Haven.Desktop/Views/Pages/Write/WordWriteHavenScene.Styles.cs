using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private string _editingStyle = "normal";

    private void OpenStyles()
    {
        if (_editor is not { AllowsDirectEdit: true, PageScopeId: null } editor || _hostReadOnly) return;
        _editingStyle = editor.SelectedBlock?.StyleId ?? "normal";
        RightPaneBody.ScrollY = 0;
        OpenRightPane(WriteRightPaneMode.Styles);
    }

    private void BuildStylesPane(WriteDocumentEditor editor)
    {
        var styles = editor.AvailableStyles;
        int index = Math.Max(0, styles.FindIndex(s => s.Id == _editingStyle));
        var selected = styles[index];
        var style = Choice("Write.Styles.Current", "Style to change", styles.Select(s => s.Name).ToArray(), index);
        style.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (style.SelectedIndex < 0 || style.SelectedIndex >= styles.Count) return;
            _editingStyle = styles[style.SelectedIndex].Id;
            RebuildRightPane();
        });
        RightPaneBody.Add(style);
        var count = editor.StyleUseCount(selected.Id);
        RightPaneBody.Add(Caption(count switch
        {
            0 => "This document · for new uses of this style",
            1 => "This document · 1 paragraph uses this style",
            _ => $"This document · {count} paragraphs use this style"
        }));

        var sample = Caption("Aa  Light");
        sample.SetValue(HavenProperties.Height, HavenLength.Px(52));
        sample.SetValue(HavenProperties.Clip, true);
        sample.Name = "Write.Styles.Sample";
        sample.SetValue(HavenProperties.Foreground, "TextPrimary");
        sample.SetValue(HavenProperties.Margin, HavenThickness.Parse("10px 0px"));
        RightPaneBody.Add(sample);
        var face = selected.Character;
        var fonts = DocumentFonts().Append(face.FontFamily).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RightPaneBody.Add(Caption("Font"));
        var family = Choice("Write.Styles.Font", "Style font", fonts,
            Array.FindIndex(fonts, f => f.Equals(face.FontFamily, StringComparison.OrdinalIgnoreCase)));
        RightPaneBody.Add(family);

        var numberRow = new Container { Name = "Write.Styles.Measurements", Layout = HavenLayout.Grid, Columns = "1fr 1fr", Rows = "Auto Auto" };
        numberRow.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        Input Number(int col, string id, string label, double value)
        {
            var name = Caption(label);
            name.SetValue(HavenProperties.Column, col);
            numberRow.Add(name);
            var input = Field(id, label, "Value");
            input.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
            input.SetValue(HavenProperties.Column, col);
            input.SetValue(HavenProperties.Row, 1);
            input.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
            input.SetValue(HavenProperties.Responsive, true);
            numberRow.Add(input);
            return input;
        }
        var size = Number(0, "Write.Styles.Size", "Size (pt)", face.FontSize);
        var line = Number(1, "Write.Styles.Spacing", "Line spacing", selected.Paragraph.LineSpacing);
        RightPaneBody.Add(numberRow);
        RightPaneBody.Add(Caption("Paragraph alignment"));
        var alignment = Choice("Write.Styles.Alignment", "Paragraph alignment", ["Left", "Centre", "Right", "Justified"],
            (int)selected.Paragraph.Alignment);
        RightPaneBody.Add(alignment);

        Toggle Flag(string id, string label, bool value)
        {
            var row = new Container { Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
            var name = Caption(label);
            name.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            row.Add(name);
            var flag = new Toggle { Name = id, IsChecked = value };
            flag.Accessibility.AccessibleName = label;
            flag.SetValue(HavenProperties.Column, 1);
            row.Add(flag);
            RightPaneBody.Add(row);
            return flag;
        }
        var bold = Flag("Write.Styles.Bold", "Bold", face.Bold);
        var italic = Flag("Write.Styles.Italic", "Italic", face.Italic);
        var underline = Flag("Write.Styles.Underline", "Underline", face.Underline);
        var strike = Flag("Write.Styles.StrikeThrough", "Strikethrough", face.StrikeThrough);
        var note = Caption("Individual overrides stay in place.");
        var apply = Btn("Write.Styles.Apply", "Apply to document", ButtonVariant.Primary);
        bool Read(out double points, out double spacing)
        {
            spacing = 0;
            return TrySize(size.Text, out points) && double.TryParse(line.Text.Trim(), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out spacing) && spacing is >= .7 and <= 4;
        }
        void Preview()
        {
            bool valid = Read(out var points, out _);
            apply.SetValue(HavenProperties.Enabled, valid);
            apply.SetState(HavenElementState.Disabled, !valid);
            note.Content = valid ? "Individual overrides stay in place." : "Use 4–300 pt and line spacing of 0.7–4.";
            if (!valid) return;
            sample.SetValue(HavenProperties.FontFamily, family.SelectedItem ?? face.FontFamily);
            sample.SetValue(HavenProperties.FontSize, Math.Clamp(points, 8, 36));
            sample.SetValue(HavenProperties.FontWeight, bold.IsChecked ? 700 : 400);
            sample.SetValue(HavenProperties.Italic, italic.IsChecked);
        }
        size.TextChanged += (_, _) => OwnOriginalCallback(Preview);
        line.TextChanged += (_, _) => OwnOriginalCallback(Preview);
        family.SelectionChanged += (_, _) => OwnOriginalCallback(Preview);
        bold.CheckedChanged += (_, _) => OwnOriginalCallback(Preview);
        italic.CheckedChanged += (_, _) => OwnOriginalCallback(Preview);
        var adopt = Btn("Write.Styles.Capture", "Use selection as preview");
        adopt.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.FormattingAtSelection().First is not { } current) return;
            var found = Array.FindIndex(fonts, f => f.Equals(current.FontFamily, StringComparison.OrdinalIgnoreCase));
            if (found < 0) { note.Content = "The selected font is unavailable."; return; }
            family.SelectedIndex = found;
            size.Text = current.FontSize.ToString("0.##", CultureInfo.InvariantCulture);
            line.Text = (editor.SelectedBlock?.Paragraph.LineSpacing ?? 1.25).ToString("0.##", CultureInfo.InvariantCulture);
            bold.IsChecked = current.Bold;
            italic.IsChecked = current.Italic;
            alignment.SelectedIndex = (int)(editor.SelectedBlock?.Paragraph.Alignment ?? NotesTextAlignment.Left);
            underline.IsChecked = current.Underline;
            strike.IsChecked = current.StrikeThrough;
            Preview();
            note.Content = "Selection formatting loaded. Alignment, underline and strikethrough are not shown in the preview.";
        });
        RightPaneBody.Add(adopt);
        RightPaneBody.Add(note);
        apply.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor != _editor || _hostReadOnly || !Read(out var points, out var spacing)) return;
            if (!editor.UpdateStyle(selected.Id, family.SelectedItem ?? face.FontFamily, points,
                    bold.IsChecked, italic.IsChecked, spacing, underline.IsChecked, strike.IsChecked,
                    alignment.SelectedIndex is >= 0 and <= 3 ? (NotesTextAlignment)alignment.SelectedIndex : null)) return;
            RebuildAll();
            SetStatus($"Updated {selected.Name} in this document. Undo to restore.");
        });
        RightPaneBody.Add(apply);
        Preview();
    }
}
