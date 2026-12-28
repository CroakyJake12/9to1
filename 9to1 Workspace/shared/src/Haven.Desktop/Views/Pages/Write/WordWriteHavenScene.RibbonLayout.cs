using Haven.Core;
using Haven.Application;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using static Haven.UI.Components.DocumentOmnibar;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private readonly Container _saveGroup, _saveDot, _workspaceActions;
    private readonly Container _createTools = new() { Name = "Write.Toolbar.Create", Layout = HavenLayout.Horizontal };
    private double _windowWidth, _commandSpace;
    private bool _compactModes;

    internal void ApplyOmnibarWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0 || Math.Abs(width - _windowWidth) < .5) return;
        _windowWidth = width;
        _compactModes = width < 1080;
        var (left, right) = width switch
        {
            < 420 => (88, 84),
            < 610 => (136, 156),
            < 760 => (198, 190),
            < 910 => (206, 190),
            < 1080 => (236, 228),
            < 1260 => (261, 298),
            _ => (344, 298)
        };
        // Properties belongs to the selected element. Its 36px travel with it.
        var propertiesShown = width >= 610;
        if (propertiesShown) right -= 36;
        if (width < 420) right = 46;
        var middle = DocumentOmnibar.Arrange(Chrome, Header, Ribbon, _workspaceActions, width, left, right, _createTools);
        Ribbon.Columns = propertiesShown ? "1fr Auto Auto" : "1fr 0px Auto";
        _commandSpace = Math.Max(0, middle - (propertiesShown ? 86 : 50));
        RibbonContent.SetValue(HavenProperties.MaxWidth, HavenLength.Px(_commandSpace));
        ConfigureCommand(HeaderFileButton, "document", "File menu", width < 1040 ? "" : "File");
        Show(UndoButton, width >= 760);
        Show(RedoButton, width >= 760);
        Show(ViewsButton, width >= 910);
        Show(PropertiesButton, propertiesShown);
        Show(ModeSegment, width >= 420);
        StyleModeSegment();
        StatusBar.SetValue(HavenProperties.Padding, HavenThickness.Parse("2px 10px"));
        StatusBar.SetValue(HavenProperties.Gap, HavenLength.Px(width < 920 ? 4 : 10));
        StatusBar.Columns = "1fr Auto Auto Auto Auto Auto Auto Auto Auto";
        StatusText.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
        StatusText.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        UpdateStatusLayout();
        var compactPanes = width < 1000;
        if (_compact != compactPanes) _pendingCompact = compactPanes;
        ApplyPaneLayout();
        if (_editor is not null) RebuildRibbon();

        static void Show(HavenElement control, bool visible) => control.SetValue(HavenProperties.Visibility,
            visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }

    private void UpdateStatusLayout()
    {
        var editing = _editor is not null;
        static void Show(HavenElement element, bool visible) => element.SetValue(HavenProperties.Visibility,
            visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        Show(StatusBar, editing || !string.IsNullOrWhiteSpace(StatusText.Content));
        Show(PagePositionText, editing && _windowWidth >= 860 &&
            (_editor?.View != WriteDocumentView.Continuous || SectionsPane.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible));
        Show(GoToPageButton, editing && _windowWidth >= 940);
        Show(SectionsToggleButton, editing);
        Show(ReviewButton, editing && _windowWidth >= 560);
        Show(ZoomMenuButton, editing && _windowWidth >= 475);
        Show(ZoomStatusText, editing);
        Show(StatusZoomInButton, editing);
        Show(StatusZoomOutButton, editing);
    }

    private static bool IsObjectSelection(NotesBlock block) =>
        block.Kind is NotesBlockKind.Table or NotesBlockKind.Image or NotesBlockKind.Audio
            or NotesBlockKind.Video or NotesBlockKind.Shape;

    private void FormatCommand(HavenButton command, string icon, string name, bool selected = false)
    {
        ConfigureCommand(command, icon, name, variant: selected ? ButtonVariant.Primary : ButtonVariant.Ghost);
        RibbonContent.Add(command);
    }

    private void OpenFormatMenu()
    {
        if (_editor is not { } editor || _hostReadOnly || _editMode != WriteEditMode.Edit) return;
        DismissPopup();
        void Choose(string label, IEnumerable<string> options, Action<string> apply)
        {
            var menu = options.Select(option => new PopupMenuItem(option,
                () => OwnOriginalCallback(() =>
                {
                    if (_editor != editor || _hostReadOnly || _editMode != WriteEditMode.Edit) return;
                    apply(option);
                    RebuildRibbon();
                    DocumentSurface.InvalidateDocument();
                }))).ToArray();
            ShowPopup(MoreButton, menu, "Write.Format.Choices", label);
        }
        void Emphasis(WriteCharacterFormat kind) =>
            Apply(current => { current.ToggleSelectionCharacter(kind); return true; });
        var items = new List<PopupMenuItem>
        {
            new("Paragraph style", () => OwnOriginalCallback(() =>
            {
                if (_editor != editor) return;
                var options = editor.AvailableStyles.Select(style => new PopupMenuItem(style.Name, () =>
                    OwnOriginalCallback(() =>
                    {
                        if (_editor != editor || _hostReadOnly || _editMode != WriteEditMode.Edit) return;
                        editor.ApplyStyle(style.Id); DocumentSurface.InvalidateDocument(); RebuildRibbon();
                    }))).ToArray();
                ShowPopup(MoreButton, options, "Write.Format.Style", "Paragraph style");
            }), IconKey: "text"),
            new("Font", () => OwnOriginalCallback(() => Choose("Font", CommonFonts, editor.SetFontFamily)), IconKey: "format-text"),
            new("Size", () => OwnOriginalCallback(() => Choose("Font size", CommonSizes,
                size => editor.SetFontSize(double.Parse(size, System.Globalization.CultureInfo.InvariantCulture)))), IconKey: "font-increase"),
            new("Bold", () => OwnOriginalCallback(() => Emphasis(WriteCharacterFormat.Bold)), IconKey: "bold"),
            new("Italic", () => OwnOriginalCallback(() => Emphasis(WriteCharacterFormat.Italic)), IconKey: "italic"),
            new("Underline", () => OwnOriginalCallback(() => Emphasis(WriteCharacterFormat.Underline)), IconKey: "underline"),
            new("Strikethrough", () => OwnOriginalCallback(() => Emphasis(WriteCharacterFormat.StrikeThrough)), IconKey: "strikethrough"),
            new("Text colour", () => OwnOriginalCallback(() => OpenTextColourMenu(MoreButton)), IconKey: "text-color"),
            new("Alignment", () => OwnOriginalCallback(() => OpenAlignmentMenu(MoreButton)), IconKey: "align-left"),
            new("Lists", () => OwnOriginalCallback(() => OpenListsMenu(MoreButton)), IconKey: "bulleted-list"),
            new("Spacing and highlight", () => OwnOriginalCallback(() => OpenParagraphMenu(MoreButton, editor.SelectedBlock)), IconKey: "highlighter"),
            new("Link", () => OwnOriginalCallback(OpenLinkForm), IconKey: "link")
        };
        ShowPopup(MoreButton, items, "Write.Format.Menu", "Format selection");
    }
}
