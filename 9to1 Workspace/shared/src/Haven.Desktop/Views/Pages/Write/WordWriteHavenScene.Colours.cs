using Avalonia.Media;
using Haven.Application;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private PopupMenu ToolCard(HavenElement anchor, string id, string label, double width, double maxHeight)
    {
        DismissPopup();
        var popup = new PopupMenu(anchor, Root, [], width, label) { Name = id };
        _openPopup = popup;
        popup.Dismissed += (_, _) => { if (ReferenceEquals(_openPopup, popup)) _openPopup = null; };
        var card = popup.Card;
        var left = Math.Clamp(anchor.Bounds.X - Root.Bounds.X, 8, Math.Max(8, Root.Bounds.Width - width - 8));
        var top = Math.Max(6, anchor.Bounds.Bottom - Root.Bounds.Y + 6);
        card.SetValue(HavenProperties.Left, HavenLength.Px(left));
        card.SetValue(HavenProperties.Top, HavenLength.Px(top));
        card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Clamp(Root.Bounds.Height - top - 10, 88, maxHeight)));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(5));
        card.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px"));
        return popup;
    }

    private void CommitTool(PopupMenu popup, WriteDocumentEditor editor, Action apply)
    {
        if (!ReferenceEquals(_openPopup, popup) || _editor != editor || _hostReadOnly || _editMode != WriteEditMode.Edit) return;
        popup.Dismiss();
        apply();
        DocumentSurface.RefreshAfterEdit();
        FocusDocumentRequested?.Invoke();
    }

    private void OpenTextColourMenu(HavenElement anchor) => OpenColourMenu(anchor, highlight: false);
    private void OpenHighlightMenu(HavenElement anchor) => OpenColourMenu(anchor, highlight: true);

    private void OpenColourMenu(HavenElement anchor, bool highlight)
    {
        if (_editor is not { AllowsDirectEdit: true } editor || _hostReadOnly) return;
        var active = editor.FormattingAtSelection().First;
        var label = highlight ? "Highlight" : "Text colour";
        ShowSpectrum(anchor, label, highlight ? active?.Background : active?.Foreground,
            highlight ? "Remove highlight" : "Automatic text colour", highlight ? "#00000000" : "#FFEEEEEE",
            (popup, colour) => CommitTool(popup, editor, () =>
            {
                if (highlight) editor.SetBackground(colour);
                else editor.SetForeground(colour);
            }), highlight);
    }

    internal void OpenDrawingColour(string colour, Action<string> accept)
    {
        if (!CanDraw) return;
        ShowSpectrum(DrawingToolsHost, "Drawing colour", colour, "Reset to black", "#FF000000",
            (popup, value) =>
            {
                if (!CanDraw || _openPopup != popup) return;
                popup.Dismiss();
                accept(value);
            });
    }

    private void ShowSpectrum(HavenElement anchor, string label, string? previous, string reset, string defaultColour,
        Action<PopupMenu, string> accept, bool highlight = false)
    {
        var popup = ToolCard(anchor, "Write.Toolbar.ColourMenu", label, 292, 476);
        var card = popup.Card;
        card.Add(Caption(label));
        var initial = Color.TryParse(previous, out var selected) && selected.A > 0 && previous != "#FFEEEEEE"
            ? selected : highlight ? Color.FromRgb(255, 226, 110) : Color.FromRgb(87, 151, 250);
        var palette = new WriteColourSpectrum(initial) { Name = "Write.Ink.Picker" };
        var field = new WriteColourSpectrum(initial, advancedOnly: true) { Name = "Write.Ink.Spectrum" };
        var hex = Field("Write.Ink.Hex", "Hex colour", "#RRGGBB");
        var apply = Btn("Write.Ink.Apply", "Apply colour", ButtonVariant.Primary);
        var clear = Btn("Write.Ink.Clear", reset);
        card.Add(palette);
        var advanced = Btn("Write.Ink.Advanced", "Advanced colour");
        advanced.IconKey = "chevron-down";
        advanced.Accessibility.AccessibleName = "Show advanced colour controls";
        card.Add(advanced);
        card.Add(field);
        card.Add(hex);
        card.Add(apply);
        card.Add(clear);
        bool expanded = false;
        void SetAdvanced(bool open)
        {
            expanded = open;
            field.SetValue(HavenProperties.Visibility, open ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            hex.SetValue(HavenProperties.Visibility, open ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            apply.SetValue(HavenProperties.Visibility, open ? HavenVisibility.Visible : HavenVisibility.Collapsed);
            advanced.IconKey = open ? "chevron-up" : "chevron-down";
            advanced.Accessibility.AccessibleName = open ? "Hide advanced colour controls" : "Show advanced colour controls";
        }
        SetAdvanced(false);
        advanced.Invoked += (_, _) => OwnOriginalCallback(() => SetAdvanced(!expanded));
        bool fromSpectrum = false;
        void Display(Color colour)
        {
            fromSpectrum = true;
            try { hex.Text = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}"; }
            finally { fromSpectrum = false; }
        }
        bool Valid(out Color colour)
        {
            var digits = hex.Text.Trim().TrimStart('#');
            colour = default;
            return digits.Length == 6 && digits.All(Uri.IsHexDigit) && Color.TryParse("#" + digits, out colour);
        }
        void Set(string value) => accept(popup, value);

        Display(initial);
        palette.Changed += colour => { field.SetColour(colour); Display(colour); };
        field.Changed += colour => { palette.SetColour(colour); Display(colour); };
        palette.Picked += colour => OwnOriginalCallback(() => Set($"#FF{colour.R:X2}{colour.G:X2}{colour.B:X2}"));
        hex.TextChanged += (_, _) => OwnOriginalCallback(() =>
        {
            bool valid = Valid(out var colour);
            if (!fromSpectrum && valid) { field.SetColour(colour); palette.SetColour(colour); }
            apply.SetValue(HavenProperties.Enabled, valid);
            apply.SetState(HavenElementState.Disabled, !valid);
            apply.Content = valid ? "Apply colour" : "Enter six hex digits";
        });
        apply.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (Valid(out var colour)) Set($"#FF{colour.R:X2}{colour.G:X2}{colour.B:X2}");
        });
        clear.Invoked += (_, _) => OwnOriginalCallback(() => Set(defaultColour));
        Root.Add(popup);
    }
}
