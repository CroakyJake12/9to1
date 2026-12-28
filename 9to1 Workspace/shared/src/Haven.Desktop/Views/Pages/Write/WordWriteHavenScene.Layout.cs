using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private static readonly (string Name, double Short, double Long)[] PaperSizes =
        [("A4", 595, 842), ("A3", 842, 1191), ("A5", 420, 595), ("Letter", 612, 792), ("Legal", 612, 1008)];
    private static readonly string[] NumberFormats = ["Decimal", "LowerRoman", "UpperRoman", "LowerAlpha", "UpperAlpha"];
    private static readonly (string Name, double Points)[] PaperUnits = [("mm", 72d / 25.4), ("in", 72d), ("pt", 1d)];
    private int _layoutUnits;
    private int _layoutPage;

    private static Container LayoutPair(string name, HavenElement first, HavenElement second, string columns = "1fr 1fr")
    {
        var pair = new Container { Name = "Write.LayoutPane." + name, Layout = HavenLayout.Grid, Columns = columns, Rows = "Auto" };
        pair.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        second.SetValue(HavenProperties.Column, 1);
        foreach (var item in new[] { first, second })
        {
            item.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
            item.SetValue(HavenProperties.Responsive, true);
            item.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            pair.Add(item);
        }
        return pair;
    }

    private void BuildLayoutPane()
    {
        if (_editor is not { } editor) return;
        var section = editor.SelectedSection;
        var sectionName = string.IsNullOrWhiteSpace(section?.Title) ? "Section 1" : section.Title;
        var scoped = _layoutScopeSection && section is not null;
        var scope = Choice("Write.LayoutPane.Scope", "Apply to", ["Whole document", sectionName], scoped ? 1 : 0);
        scope.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            _layoutScopeSection = scope.SelectedIndex == 1;
            RebuildRightPane();
        });
        var units = Choice("Write.LayoutPane.Units", "Paper and margin units", PaperUnits.Select(u => u.Name).ToArray(), _layoutUnits);
        RightPaneBody.Add(LayoutPair("Target", scope, units, "1fr 82px"));
        var setup = scoped ? editor.EffectivePageSetup(section!) : editor.Document.PageSetup;
        var original = WritePageLayout.From(setup);
        var drawing = new WritePagePreview();
        RightPaneBody.Add(drawing);
        var measurements = Caption("");
        RightPaneBody.Add(measurements);
        var tabs = new Container { Layout = HavenLayout.Grid, Columns = "1fr 1fr 1fr 1fr", Rows = "34px" };
        tabs.SetValue(HavenProperties.Gap, HavenLength.Px(2));
        RightPaneBody.Add(tabs);
        var groups = new List<Container>();
        foreach (var title in new[] { "Paper", "Margins", "Columns", "Pages" })
        {
            var index = groups.Count;
            var tab = Btn("Write.LayoutPane.Tab." + title, title);
            tab.SetValue(HavenProperties.Column, index);
            tab.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 4px"));
            tab.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(15)));
            tab.SetValue(HavenProperties.OutlineOnHover, true);
            tab.Invoked += (_, _) => OwnOriginalCallback(() => ShowTab(index));
            tabs.Add(tab);
            var group = new Container { Name = "Write.LayoutPane." + title, Layout = HavenLayout.Vertical };
            group.SetValue(HavenProperties.Gap, HavenLength.Px(7));
            groups.Add(group);
            RightPaneBody.Add(group);
        }
        void ShowTab(int index)
        {
            _layoutPage = index;
            for (int i = 0; i < groups.Count; i++)
            {
                ((HavenButton)tabs.Children[i]).Variant = i == index ? ButtonVariant.Primary : ButtonVariant.Ghost;
                groups[i].SetValue(HavenProperties.Visibility, i == index ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            }
        }
        ShowTab(_layoutPage);

        var unit = PaperUnits[_layoutUnits];
        string Display(double value)
        {
            var length = value / unit.Points;
            // A-series presets in legacy Notes files use whole points, e.g.
            // 595 × 842 for A4. Display their nominal metric paper size.
            if (unit.Name == "mm" && value is 420 or 595 or 842 or 1191) length = Math.Round(length);
            return length.ToString("0.##", CultureInfo.InvariantCulture);
        }
        bool syncing = false;
        var fields = new List<Input>();
        var values = new[] { original.Width, original.Height, original.Top, original.Bottom, original.Left, original.Right, original.Gap };
        Input Dimension(string id, string label)
        {
            int index = fields.Count;
            var field = Field("Write.LayoutPane." + id, label, "0");
            field.Text = Display(values[index]);
            field.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
            fields.Add(field);
            return field;
        }
        var paper = groups[0];
        var first = Math.Min(original.Width, original.Height);
        var last = Math.Max(original.Width, original.Height);
        var presetIndex = Array.FindIndex(PaperSizes, item => Math.Abs(item.Short - first) < .6 && Math.Abs(item.Long - last) < .6);
        var preset = Choice("Write.LayoutPane.Preset", "Page size", [.. PaperSizes.Select(p => p.Name), "Custom"],
            presetIndex < 0 ? PaperSizes.Length : presetIndex);
        var orientation = Choice("Write.LayoutPane.Orientation", "Orientation", ["Portrait", "Landscape"], original.Width > original.Height ? 1 : 0);
        paper.Add(LayoutPair("PaperOptions", preset, orientation, "112px 1fr"));
        paper.Add(LayoutPair("SizeLabels", Caption("Width"), Caption("Height")));
        paper.Add(LayoutPair("Size", Dimension("Width", "Page width"), Dimension("Height", "Page height")));
        paper.Add(Caption("Choose a size or enter custom dimensions."));

        var margins = groups[1];
        var marginPreset = Choice("Write.LayoutPane.MarginsPreset", "Margin preset",
            ["Normal", "Narrow", "Wide", "Custom"], 3);
        margins.Add(marginPreset);
        margins.Add(LayoutPair("TopLabels", Caption("Top"), Caption("Bottom")));
        margins.Add(LayoutPair("TopBottom", Dimension("MarginTop", "Top margin"), Dimension("MarginBottom", "Bottom margin")));
        margins.Add(LayoutPair("SideLabels", Caption("Left"), Caption("Right")));
        margins.Add(LayoutPair("LeftRight", Dimension("MarginLeft", "Left margin"), Dimension("MarginRight", "Right margin")));

        var columns = groups[2];
        bool equal = original.Weights.All(w => w == original.Weights[0]) && original.Weights.Length <= 3;
        var count = Choice("Write.LayoutPane.Count", "Column count", ["One", "Two", "Three", "Custom"],
            equal ? original.Weights.Length - 1 : 3);
        columns.Add(LayoutPair("ColumnLabels", Caption("Columns"), Caption("Gap")));
        var gap = Dimension("Gap", "Column gap");
        columns.Add(LayoutPair("ColumnGrid", count, gap));
        var ratio = Field("Write.LayoutPane.Widths", "Relative widths from left to right", "1 : 2");
        // Starting Custom from an existing equal-width layout must preserve
        // its actual column count and proportions rather than inventing 1:2.
        // A single-column document needs a valid two-column starting point.
        ratio.Text = original.Weights.Length < 2 ? "1 : 1" :
            string.Join(" : ", original.Weights.Select(w => w.ToString("0.###", CultureInfo.InvariantCulture)));
        columns.Add(ratio);
        var hint = Caption("Set relative widths, e.g. 1 : 2 for a wider right column.");
        columns.Add(hint);
        var widths = Caption("");
        columns.Add(widths);
        var pages = groups[3];
        var format = Choice("Write.LayoutPane.PageNumberFormat", "Numbering style",
            ["Off", "1, 2, 3", "i, ii, iii", "I, II, III", "a, b, c", "A, B, C"],
            original.Numbered ? Math.Max(0, Array.IndexOf(NumberFormats, original.NumberFormat)) + 1 : 0);
        var start = Field("Write.LayoutPane.PageNumberStart", "First page number", "1");
        start.Text = original.StartNumber.ToString(CultureInfo.InvariantCulture);
        pages.Add(LayoutPair("NumberLabels", Caption("Page numbers"), Caption("Start at")));
        pages.Add(LayoutPair("Numbering", format, start));
        var header = Field("Write.LayoutPane.SectionHeader", "Header", "Header text");
        var footer = Field("Write.LayoutPane.SectionFooter", "Footer", "Footer text");
        header.Text = section?.Header ?? string.Empty;
        footer.Text = section?.Footer ?? string.Empty;
        if (scoped)
        {
            pages.Add(header);
            pages.Add(footer);
        }
        else
        {
            var sectionButton = Btn("Write.LayoutPane.EditSection", "Section header and footer");
            sectionButton.Invoked += (_, _) => OwnOriginalCallback(() => scope.SelectedIndex = 1);
            pages.Add(sectionButton);
        }

        var notice = Caption("");
        notice.Name = "Write.LayoutPane.Validation";
        RightPaneBody.Add(notice);
        var reset = Btn("Write.LayoutPane.Cancel", "Cancel");
        var apply = Btn("Write.LayoutPane.Apply", scoped ? "Apply to section" : "Apply layout", ButtonVariant.Primary);
        RightPaneBody.Add(LayoutPair("Actions", reset, apply, "82px 1fr"));
        if (editor.View == WriteDocumentView.Continuous)
            RightPaneBody.Add(Caption("Pages and Book show print layout. Continuous keeps a single reading column."));

        static double ReadNumber(string text) =>
            double.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                && double.IsFinite(number) ? number : double.NaN;
        WritePageLayout Draft()
        {
            var weights = count.SelectedIndex == 3
                ? ratio.Text.Split(':', 7).Select(ReadNumber).ToArray()
                : Enumerable.Repeat(1d, count.SelectedIndex + 1).ToArray();
            var number = int.TryParse(start.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            return new(values[0], values[1], values[2], values[3], values[4], values[5], weights, values[6],
                format.SelectedIndex != 0, NumberFormats[Math.Max(0, format.SelectedIndex - 1)],
                format.SelectedIndex == 0 ? original.StartNumber : number);
        }

        bool Validate()
        {
            var draft = Draft();
            var error = draft.Error();
            if (count.SelectedIndex == 3 && draft.Weights.Length < 2) error = "Separate two to six widths with a colon.";
            if (!editor.AllowsDirectEdit || _hostReadOnly || editor.PageScopeId is not null)
                error = "Switch to Edit in Write to apply a layout.";
            notice.Content = error ?? (!scoped && editor.Document.Sections.Any(s => s.PageSetup is not null)
                ? "Applies to all sections, including custom layouts." : "");
            notice.SetValue(HavenProperties.Foreground, error is not null ? "Warning" : "TextSecondary");
            apply.SetValue(HavenProperties.Enabled, error is null);
            apply.SetState(HavenElementState.Disabled, error is not null);
            gap.SetValue(HavenProperties.Enabled, count.SelectedIndex != 0);
            ratio.SetValue(HavenProperties.Visibility, count.SelectedIndex == 3 ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            hint.SetValue(HavenProperties.Visibility, count.SelectedIndex == 3 ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            start.SetValue(HavenProperties.Enabled, format.SelectedIndex != 0);
            if (error is not null)
            {
                measurements.Content = "Last valid preview";
                widths.Content = "";
                return false;
            }
            measurements.Content = $"{Display(draft.Width)} × {Display(draft.Height)} {unit.Name} · {draft.Weights.Length} " +
                (draft.Weights.Length == 1 ? "column" : "columns");
            widths.Content = "Widths  " + string.Join(" / ", draft.ColumnWidths().Select(Display)) + " " + unit.Name;
            drawing.Show(draft, measurements.Content);
            return true;
        }

        void RefreshDimensions()
        {
            syncing = true;
            try
            {
                for (var i = 0; i < fields.Count; i++)
                    fields[i].Text = double.IsFinite(values[i]) ? Display(values[i]) : "";
                if (double.IsFinite(values[0]) && double.IsFinite(values[1])) orientation.SelectedIndex = values[0] > values[1] ? 1 : 0;
                var match = Array.FindIndex(new double[] { 72, 36, 108 },
                    m => values.Skip(2).Take(4).All(v => Math.Abs(m - v) < .01));
                marginPreset.SelectedIndex = match < 0 ? 3 : match;
            }
            finally { syncing = false; }
            Validate();
        }
        for (int i = 0; i < fields.Count; i++)
        {
            var index = i;
            fields[index].TextChanged += (_, _) => OwnOriginalCallback(() =>
            {
                if (syncing) return;
                values[index] = ReadNumber(fields[index].Text) * unit.Points;
                syncing = true;
                try
                {
                    if (index < 2)
                    {
                        preset.SelectedIndex = PaperSizes.Length;
                        if (double.IsFinite(values[0]) && double.IsFinite(values[1]))
                            orientation.SelectedIndex = values[0] > values[1] ? 1 : 0;
                    }
                    else if (index < 6) marginPreset.SelectedIndex = 3;
                }
                finally { syncing = false; }
                Validate();
            });
        }
        units.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (units.SelectedIndex < 0) return;
            _layoutUnits = units.SelectedIndex;
            unit = PaperUnits[_layoutUnits];
            RefreshDimensions();
        });
        preset.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (syncing || preset.SelectedIndex < 0 || preset.SelectedIndex >= PaperSizes.Length) return;
            var paperSize = PaperSizes[preset.SelectedIndex];
            (values[0], values[1]) = orientation.SelectedIndex == 1
                ? (paperSize.Long, paperSize.Short) : (paperSize.Short, paperSize.Long);
            RefreshDimensions();
        });
        orientation.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (syncing) return;
            if ((values[0] > values[1]) != (orientation.SelectedIndex == 1))
                (values[0], values[1]) = (values[1], values[0]);
            RefreshDimensions();
        });
        marginPreset.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (syncing || marginPreset.SelectedIndex is < 0 or > 2) return;
            Array.Fill(values, marginPreset.SelectedIndex switch { 1 => 36d, 2 => 108d, _ => 72d }, 2, 4);
            RefreshDimensions();
        });
        count.SelectionChanged += (_, _) => OwnOriginalCallback(() => Validate());
        ratio.TextChanged += (_, _) => OwnOriginalCallback(() => Validate());
        format.SelectionChanged += (_, _) => OwnOriginalCallback(() => Validate());
        start.TextChanged += (_, _) => OwnOriginalCallback(() => Validate());
        reset.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            CloseRightPane();
            SetStatus("Layout unchanged.");
        });
        apply.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (!ReferenceEquals(_editor, editor) || !Validate()) return;
            if (!editor.ApplyLayout(Draft(), scoped ? section!.Id : null,
                scoped ? header.Text : null, scoped ? footer.Text : null))
            {
                notice.Content = "The section is no longer available. Reopen the layout pane.";
                return;
            }
            RebuildAll();
            SetStatus(scoped ? $"Applied layout to {sectionName}." : "Applied layout to all sections.");
            FocusDocumentRequested?.Invoke();
        });
        if (original.Error() is null) drawing.Show(original, "Page preview");
        RefreshDimensions();
    }
}
