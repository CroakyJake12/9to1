using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>
/// Single-row Atlas toolbar (Specification V8 s8.B.b.iii.1): Insert and Pen at
/// the left, then Style, Font, Size, emphasis, text colour, highlight,
/// alignment, lists, spacing, Link and More (right, with Views at the far
/// right in its own cell). The former Home/Insert/Layout/Review ribbon tabs
/// are removed; their workflows continue in the Insert catalogue, the right
/// Properties/Review/Layout panes, and the Find &amp; replace form.
/// </summary>
internal sealed partial class WordWriteHavenScene
{
    private static readonly string[] CommonFonts = ["Montserrat", "Arial", "Calibri", "Cambria", "Georgia", "Times New Roman", "Cascadia Mono"];
    private static readonly string[] CommonSizes = ["8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "36", "48", "72"];

    private void OnDocumentSelectionChanged(object? sender, EventArgs e) => OwnOriginalCallback(() => OnDocumentSelectionChangedCore(sender, e));
    private void OnDocumentSelectionChangedCore(object? sender, EventArgs e)
    {
        if (_editor is null) return;
        RebuildRibbon();
        RefreshCommands();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HomeModern()
    {
        var editor = _editor!;
        var block = editor.SelectedBlock;
        var run = editor.ActiveRun;
        var styles = editor.Document.Styles;
        var styleIndex = block is null ? -1 : styles.FindIndex(value => value.Id.Equals(block.StyleId, StringComparison.OrdinalIgnoreCase));
        var style = Choice("Write.Home.Style", "Paragraph style", styles.Select(value => value.Name).ToArray(), Math.Max(0, styleIndex));
        style.SetValue(HavenProperties.MinWidth, HavenLength.Px(78));
        style.SelectionChanged += (_, _) =>
        OwnOriginalCallback(() => {
            if (style.SelectedIndex >= 0 && style.SelectedIndex < styles.Count) { editor.ApplyStyle(styles[style.SelectedIndex].Id); DocumentSurface.InvalidateDocument(); }
        });
        RibbonContent.Add(style);

        var fontIndex = Array.FindIndex(CommonFonts, value => value.Equals(run?.FontFamily, StringComparison.OrdinalIgnoreCase));
        var font = Choice("Write.Home.Font", "Font family", CommonFonts, Math.Max(0, fontIndex));
        font.SetValue(HavenProperties.MinWidth, HavenLength.Px(92));
        font.SelectionChanged += (_, _) => OwnOriginalCallback(() => { if (font.SelectedItem is { } family) editor.SetFontFamily(family); });
        RibbonContent.Add(font);

        var currentSize = Math.Round(run?.FontSize ?? 14).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sizeIndex = Array.IndexOf(CommonSizes, currentSize);
        var size = Choice("Write.Home.Size", "Font size", CommonSizes, Math.Max(0, sizeIndex));
        size.SetValue(HavenProperties.MinWidth, HavenLength.Px(44));
        size.SelectionChanged += (_, _) => OwnOriginalCallback(() => { if (double.TryParse(size.SelectedItem, out var points)) editor.SetFontSize(points); });
        RibbonContent.Add(size);

        RibbonContent.Add(Format("Write.Home.Bold", "B", run?.Bold == true, WriteCharacterFormat.Bold));
        RibbonContent.Add(Format("Write.Home.Italic", "I", run?.Italic == true, WriteCharacterFormat.Italic));
        RibbonContent.Add(Format("Write.Home.Underline", "U", run?.Underline == true, WriteCharacterFormat.Underline));
        RibbonContent.Add(Format("Write.Home.Strike", "S", run?.StrikeThrough == true, WriteCharacterFormat.StrikeThrough));

        var textColour = Btn("Write.Home.TextColourMenu", "A");
        textColour.Accessibility.AccessibleName = "Text colour";
        textColour.Accessibility.Description = "Choose a text colour for the selected text";
        textColour.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 7px"));
        textColour.Invoked += (_, _) => OwnOriginalCallback(() => OpenColourMenu(
            textColour, "Text colour",
            [("Black", "#FF1C222A"), ("Blue", "#FF246BCE"), ("Red", "#FFD64545"), ("Green", "#FF238B57")],
            value => editor.SetForeground(value)));
        RibbonContent.Add(textColour);

        var alignLabel = block?.Paragraph.Alignment switch
        {
            NotesTextAlignment.Center => "Align C",
            NotesTextAlignment.Right => "Align R",
            NotesTextAlignment.Justify => "Justify",
            _ => "Align"
        };
        var alignMenu = Btn("Write.Home.AlignMenu", alignLabel);
        alignMenu.Accessibility.AccessibleName = "Text alignment";
        alignMenu.Invoked += (_, _) => OwnOriginalCallback(() => OpenAlignmentMenu(alignMenu));
        RibbonContent.Add(alignMenu);

        var lists = Btn("Write.Home.ListsMenu", "Lists");
        lists.Accessibility.Description = "Insert a bulleted, numbered or checklist list";
        lists.Invoked += (_, _) => OwnOriginalCallback(() => OpenListsMenu(lists));
        RibbonContent.Add(lists);

        var paragraph = Btn("Write.Home.ParagraphMenu", "Paragraph");
        paragraph.Accessibility.AccessibleName = "Paragraph formatting: highlight, line spacing and indent";
        paragraph.Invoked += (_, _) => OwnOriginalCallback(() => OpenParagraphMenu(paragraph, block));
        RibbonContent.Add(paragraph);

        var link = Field("Write.Home.Link", "Link for selected text", "Link…");
        link.SetValue(HavenProperties.Width, HavenLength.Px(62));
        link.SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
        link.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px"));
        link.Invalidated += (_, _) => OwnOriginalCallback(() => { if (!_suppress && link.Text.Length > 0) editor.SetLink(link.Text); });
        RibbonContent.Add(link);
        AddContextualAuthoringControls(block);
    }

    private void OpenAlignmentMenu(HavenElement anchor)
    {
        if (_editor is null) return;
        DismissPopup();
        var items = new[]
        {
            new PopupMenuItem("Align left", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Left))),
            new PopupMenuItem("Align center", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Center))),
            new PopupMenuItem("Align right", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Right))),
            new PopupMenuItem("Justify", () => OwnOriginalCallback(() => _editor.SetAlignment(NotesTextAlignment.Justify)))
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
            new PopupMenuItem("Bulleted list", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Bulleted))),
            new PopupMenuItem("Numbered list", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Numbered))),
            new PopupMenuItem("Checklist", () => OwnOriginalCallback(() => InsertListBlock(NotesListKind.Checklist)))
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
            new("Document layout…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Layout))),
            new("Find & replace…", () => OwnOriginalCallback(OpenFindForm)),
            new("Review proposals…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Review))),
            new("Collaborate…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Collaborate))),
            new("Print preview…", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Print))),
            new("Read aloud", () => OwnOriginalCallback(() => ReadAloudRequested?.Invoke(this, EventArgs.Empty))),
            new(_sectionsVisible ? "\u2713 Sections pane" : "Sections pane", () => OwnOriginalCallback(ToggleSections)),
            new("Keyboard shortcuts", () => OwnOriginalCallback(OpenShortcutsForm))
        };
        ShowPopup(MoreButton, items, "Write.Toolbar.MoreMenu", "More commands");
    }

    private string _insertFilter = string.Empty;

    private bool InsertMatches(string label) =>
        _insertFilter.Length == 0 || label.Contains(_insertFilter, StringComparison.OrdinalIgnoreCase);
}
