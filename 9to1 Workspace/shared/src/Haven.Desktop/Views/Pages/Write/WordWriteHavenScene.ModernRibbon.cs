using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>The centre group follows the current selection. The Format menu
/// keeps typography and paragraph tools available on narrow windows.</summary>
internal sealed partial class WordWriteHavenScene
{
    private static readonly string[] CommonFonts = ["Montserrat", "Arial", "Calibri", "Cambria", "Georgia", "Times New Roman", "Cascadia Mono"];
    private static readonly string[] CommonSizes = ["8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "36", "48", "72"];

    private void OnDocumentSelectionChanged(object? sender, EventArgs e) => OwnOriginalCallback(() => OnDocumentSelectionChangedCore(sender, e));
    private void OnDocumentSelectionChangedCore(object? sender, EventArgs e)
    {
        if (_editor is null) return;
        RebuildRibbon();
        if (_rightPaneMode == WriteRightPaneMode.Properties) RebuildRightPane();
        RefreshCommands();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HomeModern()
    {
        var editor = _editor!;
        var block = editor.SelectedBlock;
        var formatting = editor.FormattingAtSelection();
        var run = formatting.First;
        // A whole group is admitted only when it fits. Object-specific commands
        // keep the horizontal viewport, with formatting available from More.
        var room = block is not null && IsObjectSelection(block) ? 0 : _commandSpace;
        if (room >= 445)
        {
            var styles = editor.Document.Styles;
            var index = block is null ? -1 : styles.FindIndex(value => value.Id.Equals(block.StyleId, StringComparison.OrdinalIgnoreCase));
            var style = Choice("Write.Home.Style", "Paragraph style", styles.Select(value => value.Name).ToArray(), Math.Max(0, index));
            StyleChoice(style, 110);
            style.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
            {
                if (_editor == editor && style.SelectedIndex >= 0 && style.SelectedIndex < styles.Count)
                { editor.ApplyStyle(styles[style.SelectedIndex].Id); DocumentSurface.InvalidateDocument(); }
            });
            RibbonContent.Add(style);
        }
        if (room >= 575)
        {
            var families = CommonFonts;
            var fontIndex = Array.FindIndex(families, family => family.Equals(run?.FontFamily, StringComparison.OrdinalIgnoreCase));
            if (fontIndex < 0 && !string.IsNullOrWhiteSpace(run?.FontFamily))
            {
                families = [run.FontFamily, .. families];
                fontIndex = 0;
            }
            var familyChoice = Choice("Write.Home.Font", "Font family", families, Math.Max(0, fontIndex));
            StyleChoice(familyChoice, 136);
            familyChoice.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
            { if (_editor == editor && familyChoice.SelectedItem is { } family) editor.SetFontFamily(family); });
            RibbonContent.Add(familyChoice);
        }
        if (room >= 270)
        {
            var currentSize = (run?.FontSize ?? 14).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            var sizes = CommonSizes.Contains(currentSize) ? CommonSizes : [currentSize, .. CommonSizes];
            var fontSize = Choice("Write.Home.Size", "Font size", sizes, Array.IndexOf(sizes, currentSize));
            StyleChoice(fontSize, 62);
            fontSize.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
            {
                if (_editor == editor && double.TryParse(fontSize.SelectedItem, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var size)) editor.SetFontSize(size);
            });
            RibbonContent.Add(fontSize);
        }
        if (room >= 194)
        {
            AddEmphasis("bold", "Bold", formatting.Bold, WriteCharacterFormat.Bold);
            AddEmphasis("italic", "Italic", formatting.Italic, WriteCharacterFormat.Italic);
            AddEmphasis("underline", "Underline", formatting.Underline, WriteCharacterFormat.Underline);
        }
        if (room >= 665)
            AddEmphasis("strikethrough", "Strikethrough", formatting.StrikeThrough, WriteCharacterFormat.StrikeThrough);

        var spent = (room >= 535 ? 120 : 74) + (room >= 445 ? 113 : 0) + (room >= 575 ? 139 : 0)
            + (room >= 270 ? 65 : 0) + (room >= 194 ? 111 : 0) + (room >= 665 ? 37 : 0);
        void AddIfRoom(string id, string icon, string label, Action<HavenButton> command)
        {
            if (room - spent < 39) return;
            var button = Btn(id, label);
            button.Invoked += (_, _) => OwnOriginalCallback(() => command(button));
            FormatCommand(button, icon, label);
            spent += 37;
        }
        AddIfRoom("Write.Home.TextColourMenu", "text-color", "Text colour", OpenTextColourMenu);
        var alignIcon = block?.Paragraph.Alignment switch
        {
            NotesTextAlignment.Center => "align-center", NotesTextAlignment.Right => "align-right",
            NotesTextAlignment.Justify => "align-justify", _ => "align-left"
        };
        AddIfRoom("Write.Home.AlignMenu", alignIcon, "Text alignment", OpenAlignmentMenu);
        AddIfRoom("Write.Home.ListsMenu", "bulleted-list", "Lists", OpenListsMenu);
        AddIfRoom("Write.Home.ParagraphMenu", "highlighter", "Spacing and highlight", anchor => OpenParagraphMenu(anchor, block));
        AddIfRoom("Write.Home.Link", "link", "Insert or edit a link", _ => OpenLinkForm());
    }

    private static void StyleChoice(Haven.UI.Components.Select choice, double width)
    {
        choice.SetValue(HavenProperties.MinWidth, HavenLength.Px(width));
        choice.SetValue(HavenProperties.Width, HavenLength.Px(width));
        choice.SetValue(HavenProperties.MaxWidth, HavenLength.Px(width));
        choice.SetValue(HavenProperties.Height, HavenLength.Px(34));
        choice.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        choice.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        choice.SetValue(HavenProperties.FontSize, 13d);
        choice.SetValue(HavenProperties.FontWeight, 600);
        choice.SetValue(HavenProperties.Background, "Transparent");
        choice.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        choice.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 7px"));
        choice.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        choice.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
    }

    private void OpenTextColourMenu(HavenElement anchor) =>
        OpenColourMenu(anchor, "Text colour",
            [("Black", "#FF1C222A"), ("Blue", "#FF246BCE"), ("Red", "#FFD64545"), ("Green", "#FF238B57")],
            value => _editor?.SetForeground(value));

    private void OpenAlignmentMenu(HavenElement anchor)
    {
        if (_editor is null) return;
        DismissPopup();
        var items = new[]
        {
            new PopupMenuItem("Align left", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Left)), IconKey: "align-left"),
            new PopupMenuItem("Align centre", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Center)), IconKey: "align-center"),
            new PopupMenuItem("Align right", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Right)), IconKey: "align-right"),
            new PopupMenuItem("Justify", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Justify)), IconKey: "align-justify")
        };
        ShowPopup(anchor, items, "Write.Toolbar.AlignMenu", "Alignment");
    }

    private void OpenParagraphMenu(HavenElement anchor, NotesBlock? block)
    {
        if (_editor is null) return;
        DismissPopup();
        var items = new[]
        {
            new PopupMenuItem("Highlight · None", () => OwnOriginalCallback(() => _editor.SetBackground("#00000000"))),
            new PopupMenuItem("Highlight · Yellow", () => OwnOriginalCallback(() => _editor.SetBackground("#FFFFE66D"))),
            new PopupMenuItem("Highlight · Mint", () => OwnOriginalCallback(() => _editor.SetBackground("#FFBCEFD0"))),
            new PopupMenuItem("Highlight · Pink", () => OwnOriginalCallback(() => _editor.SetBackground("#FFFFC8DD"))),
            new PopupMenuItem("Line spacing · 1.0", () => OwnOriginalCallback(() => _editor.SetLineSpacing(1.0))),
            new PopupMenuItem("Line spacing · 1.15", () => OwnOriginalCallback(() => _editor.SetLineSpacing(1.15))),
            new PopupMenuItem("Line spacing · 1.5", () => OwnOriginalCallback(() => _editor.SetLineSpacing(1.5))),
            new PopupMenuItem("Line spacing · 2.0", () => OwnOriginalCallback(() => _editor.SetLineSpacing(2.0))),
            new PopupMenuItem("Outdent", () => OwnOriginalCallback(() => _editor.SetLeftIndent(Math.Max(0, (block?.Paragraph.IndentLeft ?? 0) - 24)))),
            new PopupMenuItem("Indent", () => OwnOriginalCallback(() => _editor.SetLeftIndent((block?.Paragraph.IndentLeft ?? 0) + 24)))
        };
        ShowPopup(anchor, items, "Write.Toolbar.ParagraphMenu", "Paragraph");
    }

    private void OpenColourMenu(HavenElement anchor, string title, (string Label, string Value)[] colours, Action<string> apply)
    {
        DismissPopup();
        var items = colours.Select(colour => new PopupMenuItem(colour.Label, () => OwnOriginalCallback(() => apply(colour.Value)))).ToList();
        ShowPopup(anchor, items, "Write.Toolbar.ColourMenu", title);
    }

    private void OpenListsMenu(HavenElement anchor)
    {
        DismissPopup();
        var items = new[]
        {
            new PopupMenuItem("Bulleted list", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Bulleted)), IconKey: "bulleted-list"),
            new PopupMenuItem("Numbered list", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Numbered)), IconKey: "numbered-list"),
            new PopupMenuItem("Checklist", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Checklist)), IconKey: "tasks")
        };
        ShowPopup(anchor, items, "Write.Toolbar.ListsMenu", "Lists");
    }

    private void InsertListBlock(NotesListKind kind)
    {
        if (_editor is null) return;
        _editor.InsertBlock(NotesBlockKind.List, kind);
        RebuildAll();
    }

    /// <summary>More menu at the toolbar's right (s8.B.b.iii.1): secondary workflows that continue in panes/forms.</summary>
    internal void OpenMoreMenu()
    {
        if (_editor is null) return;
        DismissPopup();
        var items = new List<PopupMenuItem>
        {
            new("Format selection", () => OwnOriginalCallback(OpenFormatMenu), IconKey: "format-text",
                Enabled: _editMode == WriteEditMode.Edit && !_hostReadOnly),
            new("Document layout…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Layout)), IconKey: "layout"),
            new("Find & replace…", () => OwnOriginalCallback(OpenFindForm), IconKey: "search"),
            new("Review proposals…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Review)), IconKey: "messages-square"),
            new("Collaborate…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Collaborate)), IconKey: "collaborate"),
            new("Print preview…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Print)), IconKey: "print"),
            new("Read aloud", () => OwnOriginalCallback(() => ReadAloudRequested?.Invoke(this, EventArgs.Empty)), IconKey: "volume"),
            new(SectionsPane.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible ? "Hide sections" : "Show sections",
                () => OwnOriginalCallback(ToggleSections), IconKey: "section"),
            new("Keyboard shortcuts", () => OwnOriginalCallback(OpenShortcutsForm), IconKey: "keyboard")
        };
        if (_windowWidth < 910) items.Insert(1, new("Views", () => OwnOriginalCallback(OpenViewsMenu), IconKey: "layout"));
        if (_windowWidth < 610) items.Insert(1, new("Properties", () => OwnOriginalCallback(TogglePropertiesPane), IconKey: "properties"));
        if (_windowWidth < 760)
        {
            items.Add(new("Undo", () => OwnOriginalCallback(() => Apply(editor => editor.Undo())), IconKey: "undo",
                Enabled: UndoButton.GetValue(HavenProperties.Enabled)));
            items.Add(new("Redo", () => OwnOriginalCallback(() => Apply(editor => editor.Redo())), IconKey: "redo",
                Enabled: RedoButton.GetValue(HavenProperties.Enabled)));
        }
        ShowPopup(MoreButton, items, "Write.Toolbar.MoreMenu", "More commands");
    }

    private string _insertFilter = string.Empty;

    private bool InsertMatches(string label) =>
        _insertFilter.Length == 0 || label.Contains(_insertFilter, StringComparison.OrdinalIgnoreCase);
}
