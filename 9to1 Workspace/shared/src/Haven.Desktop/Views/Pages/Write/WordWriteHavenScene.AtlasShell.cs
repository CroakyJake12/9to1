using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Current editing mode, shared between the document and omnibar.</summary>
internal enum WriteEditMode { Edit, Suggest, View }

internal sealed partial class WordWriteHavenScene
{
    private WriteEditMode _editMode = WriteEditMode.Edit;
    private bool _hostReadOnly;
    private bool _sectionsVisible = true;
    private PopupMenu? _openPopup;
    private readonly HashSet<HavenElement> _modeDisabled = [];

    public WriteEditMode EditMode => _editMode;
    public bool SectionsVisible => _sectionsVisible;

    /// <summary>Host-imposed read-only (embedded placement). Independent of the Edit/Suggest/View mode.</summary>
    internal void SetHostReadOnly(bool readOnly)
    {
        if (_hostReadOnly != readOnly) checked { ++_headerFooterAdmissionEpoch; }
        _hostReadOnly = readOnly;
        ApplySurfaceReadOnly();
    }

    private void ApplySurfaceReadOnly() =>
        DocumentSurface.SetInputMode(_editMode switch
        {
            WriteEditMode.Suggest => WriteEditingMode.Suggest,
            WriteEditMode.View => WriteEditingMode.View,
            _ => WriteEditingMode.Edit
        }, _hostReadOnly);

    public void SetSaveState(string? state)
    {
        SaveStateText.Content = state ?? string.Empty;
        var tone = state switch
        {
            null or "" => "TextMuted",
            _ when state.Contains("failed", StringComparison.OrdinalIgnoreCase) => "Danger",
            _ when state.StartsWith("Saving", StringComparison.OrdinalIgnoreCase) => "CuiAccentTextForegroundBrush",
            _ when state.StartsWith("Saved", StringComparison.OrdinalIgnoreCase) => "CuiSuccessBrush",
            _ => "Warning"
        };
        DocumentOmnibar.SetSaveState(SaveButton, _saveDot, "Save document", state ?? "", tone,
            !string.IsNullOrWhiteSpace(state));
    }

    internal void SetEditMode(WriteEditMode mode)
    {
        if (_editMode == mode)
        {
            StyleModeSegment();
            return;
        }

        checked { ++_headerFooterAdmissionEpoch; }
        _editMode = mode;
        // Keep the editor's own mode semantics (Mutate refuses outside Edit) in step
        // with the visible segment; the surface gate above remains as defence in depth.
        _editor?.SetMode(mode switch
        {
            WriteEditMode.Suggest => WriteEditingMode.Suggest,
            WriteEditMode.View => WriteEditingMode.View,
            _ => WriteEditingMode.Edit
        });
        ApplySurfaceReadOnly();
        if (mode != WriteEditMode.Edit && _rightPaneMode is WriteRightPaneMode.Styles or WriteRightPaneMode.Layout) CloseRightPane();
        if (mode == WriteEditMode.View && _rightPaneMode == WriteRightPaneMode.Review) OpenReview("Comments");
        if (mode == WriteEditMode.Suggest)
            OpenReview("Suggestions");
        RebuildSectionsPane();
        RebuildRibbon();
        RefreshCommands();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
        // Typing in Suggest records proposals through the editor (s8.B.b.iv.2);
        // nothing is applied until accepted in Review. View freezes authored
        // input while keeping reading, selection, copy and comments available.
        SetStatus(mode switch
        {
            WriteEditMode.Suggest => "Suggest mode: typing records proposals. Nothing is applied until accepted in Review.",
            WriteEditMode.View => "View mode: reading only. Comments are still available in Review.",
            _ => "Edit mode."
        });
    }

    private void StyleModeSegment()
    {
        SetModeCommand(ModeEditButton, "pen", "Edit", _editMode == WriteEditMode.Edit);
        SetModeCommand(ModeSuggestButton, "new-chat", "Suggest", _editMode == WriteEditMode.Suggest);
        SetModeCommand(ModeViewButton, "vision", "View", _editMode == WriteEditMode.View);
        void SetModeCommand(HavenButton command, string icon, string label, bool selected)
        {
            DocumentOmnibar.ConfigureCommand(command, _compactModes ? icon : "", label,
                _compactModes ? "" : label, selected ? ButtonVariant.Primary : ButtonVariant.Ghost);
        }
    }

    /// <summary>
    /// Disables authored-content controls while the mode is Suggest or View. Only elements
    /// disabled here are tracked and restored, so deliberately disabled fields (for example
    /// the read-only AI original/proposal fields) keep their state. Find, read aloud, zoom
    /// and, in Suggest, the Review proposal controls stay available.
    /// </summary>
    private void ApplyEditModeGating()
    {
        foreach (var element in _modeDisabled)
            element.SetValue(HavenProperties.Enabled, true);
        _modeDisabled.Clear();
        if (_editMode == WriteEditMode.Edit && !_hostReadOnly || _editor is null)
        {
            StyleModeSegment();
            return;
        }

        foreach (var element in RibbonContent.DescendantsAndSelf().Concat(_createTools.DescendantsAndSelf()))
        {
            if (element is not (HavenButton or Input or Select or Toggle))
                continue;
            if (IsAllowedWhileNotEditing(element.Name) || !element.GetValue(HavenProperties.Enabled))
                continue;
            element.SetValue(HavenProperties.Enabled, false);
            _modeDisabled.Add(element);
        }

        foreach (var element in new HavenElement[] { SaveButton, UndoButton, RedoButton, TitleInput })
        {
            if (!element.GetValue(HavenProperties.Enabled))
                continue;
            element.SetValue(HavenProperties.Enabled, false);
            _modeDisabled.Add(element);
        }

        StyleModeSegment();
    }

    private bool IsAllowedWhileNotEditing(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (name is "Write.Review.Comment" or "Write.Review.AddComment")
            return true; // Comments stay available in View/Suggest (s8.B.b.i.5); they are separate anchored records.
        if (name.StartsWith("Write.Review.Find", StringComparison.Ordinal)
            || name.StartsWith("Write.Review.ReadAloud.", StringComparison.Ordinal)
            || name.StartsWith("Write.Zoom.", StringComparison.Ordinal))
            return true;
        // Suggest keeps the proposal workflow (AI propose/apply/reject, comments) available.
        // Replace and source/citation authoring are document edits, so they stay gated.
        if (_editMode == WriteEditMode.Suggest
            && (name is "Write.Home.Bold" or "Write.Home.Italic" or "Write.Home.Underline" or "Write.Home.Strike"))
            return true; // Formatting toggles record formatting proposals in Suggest (s8.B.b.iv.2).
        return _editMode == WriteEditMode.Suggest
            && name.StartsWith("Write.Review.", StringComparison.Ordinal)
            && !name.StartsWith("Write.Review.Replace", StringComparison.Ordinal)
            && !name.StartsWith("Write.Review.SourceTitle", StringComparison.Ordinal)
            && !name.StartsWith("Write.Review.Authors", StringComparison.Ordinal)
            && !name.StartsWith("Write.Review.Url", StringComparison.Ordinal)
            && !name.StartsWith("Write.Review.AddSource", StringComparison.Ordinal);
    }

    internal void SetDocumentView(WriteDocumentView view)
    {
        if (_editor is null || _editor.View == view)
            return;
        var readingAnchor = _editor.SelectedBlockId;
        _editor.SetView(view);
        RebuildAll();
        if (readingAnchor is { } anchor && DocumentSurface.TryGetBlockBounds(anchor, out var rect))
            RevealRect(rect, alignTop: false);
    }

    private IReadOnlyList<(Guid Id, string Title)> _recoverableDrafts = [];

    /// <summary>Offers journal-recovered drafts beside the library (s8.B.b.v.5); the host owns journal IO.</summary>
    private IReadOnlyList<(string Name, string Path)> _templates = [];

    /// <summary>Template files offered in the library Start view (s8.B.b.i.2); the host owns template IO.</summary>
    internal void SetTemplates(IReadOnlyList<(string Name, string Path)> templates)
    {
        _templates = templates ?? [];
        if (_editor is null) RebuildAll();
    }

    internal void SetRecoverableDrafts(IReadOnlyList<(Guid Id, string Title)> drafts)
    {
        _recoverableDrafts = drafts ?? [];
        if (_editor is null) RebuildAll();
    }

    internal void ToggleSections()
    {
        ConsumePendingCompact();
        if (_compact)
        {
            _sectionsDrawerOpen = !_sectionsDrawerOpen;
            if (_sectionsDrawerOpen && _rightDrawerOpen) CloseRightPane();
        }
        else
        {
            _sectionsVisible = !_sectionsVisible;
        }
        ApplyPaneLayout();
        UpdateStats();
    }

    private void ApplySectionsPaneLayout() => ApplyPaneLayout();

    private readonly Dictionary<Guid, HavenElement> _sectionRowElements = [];
    private string? _dragStatus;
    private readonly HashSet<Guid> _foldedSections = [];
    private Guid? _sectionTarget, _outlineSelection;

    private static void OutlineLabel(HavenButton button, int column, bool selected)
    {
        button.SetValue(HavenProperties.Column, column);
        button.SetValue(HavenProperties.Responsive, true);
        button.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Stretch);
        button.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        button.SetValue(HavenProperties.Height, HavenLength.Px(32));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 7px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10)));
        button.SetValue(HavenProperties.FontWeight, selected ? 700 : 550);
        button.Variant = selected ? ButtonVariant.Primary : ButtonVariant.Ghost;
    }


    private void RebuildSectionsPane()
    {
        _sectionRowElements.Clear();
        SectionsRows.Children.ToList().ForEach(child => child.Parent?.Remove(child));
        if (_editor is null)
            return;

        var selectedId = _editor.SelectedBlockId;
        _outlineSelection = selectedId;
        var sectionIndex = 0;
        foreach (var section in _editor.Document.Sections)
        {
            var blocks = section.Pages.SelectMany(page => page.Blocks).ToList();
            var title = string.IsNullOrWhiteSpace(section.Title) ? $"Section {sectionIndex + 1}" : section.Title;
            sectionIndex++;
            var containsSelected = selectedId is { } selected && blocks.Any(block => block.Id == selected);
            bool folded = _foldedSections.Contains(section.Id);
            bool hasHeadings = blocks.Any(b => b.Kind == NotesBlockKind.Heading);
            var activeHeading = !folded && containsSelected && _sectionTarget != section.Id
                && blocks.Any(b => b.Id == selectedId && b.Kind == NotesBlockKind.Heading);
            var rowHost = new Container
            {
                Name = $"Write.Sections.RowHost.{section.Id:N}", Layout = HavenLayout.Grid,
                Columns = $"{(_editMode == WriteEditMode.Edit && !_hostReadOnly ? 18 : 0)}px {(hasHeadings ? 24 : 0)}px 1fr 34px",
                Rows = "36px"
            };
            if (_editMode == WriteEditMode.Edit && !_hostReadOnly)
            {
                var grip = new SectionGripElement(section.Id, OnSectionDragMoved, OnSectionDragEnded)
                {
                    Name = $"Write.Sections.Grip.{section.Id:N}"
                };
                grip.SetValue(HavenProperties.Column, 0);
                grip.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
                grip.Accessibility.AccessibleName = $"Drag to reorder section {title}. Hold Alt to nest inside a section.";
                rowHost.Add(grip);
            }
            if (hasHeadings)
            {
                var disclosure = Btn($"Write.Sections.Fold.{section.Id:N}", "");
                DocumentOmnibar.ConfigureCommand(disclosure, folded ? "chevron-right" : "chevron-down",
                    $"{(folded ? "Expand" : "Collapse")} {title}");
                disclosure.SetValue(HavenProperties.Column, 1);
                disclosure.SetValue(HavenProperties.Width, HavenLength.Px(24));
                disclosure.Invoked += (_, _) => OwnOriginalCallback(() =>
                {
                    if (!_foldedSections.Add(section.Id)) _foldedSections.Remove(section.Id);
                    RebuildSectionsPane();
                });
                rowHost.Add(disclosure);
            }
            var row = Btn($"Write.Sections.Section.{section.Id:N}", title);
            row.Accessibility.AccessibleName = $"Section {title}";
            OutlineLabel(row, 2, containsSelected && !activeHeading);
            var firstBlockId = blocks.FirstOrDefault()?.Id;
            row.Invoked += (_, _) => OwnOriginalCallback(() => RevealSectionBlock(firstBlockId, section.Id));
            _sectionRowElements[section.Id] = row;
            rowHost.Add(row);
            var sectionMenu = Btn($"Write.Sections.SectionMenu.{section.Id:N}", "");
            DocumentOmnibar.ConfigureCommand(sectionMenu, "more", $"Section actions for {title}");
            sectionMenu.SetValue(HavenProperties.Column, 3);
            sectionMenu.Invoked += (_, _) => OwnOriginalCallback(() => OpenSectionMenu(section.Id, sectionMenu));
            rowHost.Add(sectionMenu);
            SectionsRows.Add(rowHost);

            if (folded) continue;
            foreach (var heading in blocks.Where(block => block.Kind == NotesBlockKind.Heading))
            {
                var label = HeadingLabel(heading);
                var headingRow = Btn($"Write.Sections.Heading.{heading.Id:N}", label);
                headingRow.Accessibility.AccessibleName = $"Heading {label}";
                OutlineLabel(headingRow, 0, activeHeading && heading.Id == selectedId);
                var headingId = heading.Id;
                headingRow.Invoked += (_, _) => OwnOriginalCallback(() => RevealSectionBlock(headingId));
                var headingMenu = Btn($"Write.Sections.HeadingMenu.{headingId:N}", "");
                DocumentOmnibar.ConfigureCommand(headingMenu, "more", $"Heading actions for {label}");
                headingMenu.SetValue(HavenProperties.Column, 1);
                headingMenu.Invoked += (_, _) => OwnOriginalCallback(() => OpenHeadingMenu(headingId, headingMenu));
                var headingHost = new Container
                {
                    Name = $"Write.Sections.HeadingHost.{headingId:N}", Layout = HavenLayout.Grid,
                    Columns = "1fr 34px", Rows = "34px"
                };
                var indent = 18 + 4 * (NotesNamedStyle.HeadingLevel(heading.StyleId) - 1);
                headingHost.SetValue(HavenProperties.Margin, HavenThickness.Parse($"0px 0px 0px {indent}px"));
                headingHost.Add(headingRow);
                headingHost.Add(headingMenu);
                SectionsRows.Add(headingHost);
            }
        }

        var recoverable = _editor.RecoverableSections;
        if (recoverable.Count > 0)
        {
            SectionsRows.Add(Caption($"Recovered sections ({recoverable.Count})"));
            foreach (var section in recoverable)
            {
                var restore = Btn($"Write.Sections.Restore.{section.Id:N}", $"Restore {section.Title}");
                var restoreId = section.Id;
                restore.Invoked += (_, _) => OwnOriginalCallback(() =>
                {
                    if (_editor?.RestoreDeletedSection(restoreId) == true)
                    {
                        SetStatus($"Restored section '{section.Title}'.");
                        RebuildAll();
                    }
                    else SetStatus("That section could not be restored.");
                });
                SectionsRows.Add(restore);
            }
        }

        UpdateSectionsFooter();
    }

    private void OpenHeadingMenu(Guid blockId, HavenElement anchor)
    {
        DismissPopup();
        var items = new[]
        {
            new PopupMenuItem("Rename heading", () => OwnOriginalCallback(() => OpenHeadingRenameForm(blockId))),
            new PopupMenuItem("Reveal paragraph", () => OwnOriginalCallback(() => RevealSectionBlock(blockId)))
        };
        ShowPopup(anchor, items, $"Write.Sections.HeadingActions.{blockId:N}", "Heading actions");
    }

    private (NotesSection Target, WriteSectionPlacement Placement)? DragTargetAt(Guid draggedId, HavenPoint rootPoint, bool inside = false)
    {
        if (_editor is null) return null;
        foreach (var section in _editor.Document.Sections)
        {
            if (section.Id == draggedId) continue;
            if (!_sectionRowElements.TryGetValue(section.Id, out var row)) continue;
            var bounds = row.Bounds;
            if (bounds.Width <= 0) continue;
            if (inside)
            {
                if (rootPoint.Y >= bounds.Y && rootPoint.Y <= bounds.Bottom)
                    return (section, WriteSectionPlacement.Inside);
                continue;
            }
            var padding = bounds.Height; // Generous before/after bands around the row.
            if (rootPoint.Y >= bounds.Y - padding && rootPoint.Y < bounds.Y + bounds.Height / 2)
                return (section, WriteSectionPlacement.Before);
            if (rootPoint.Y >= bounds.Y + bounds.Height / 2 && rootPoint.Y <= bounds.Bottom + padding)
                return (section, WriteSectionPlacement.After);
        }
        return null;
    }

    private void OnSectionDragMoved(Guid sectionId, HavenPoint rootPoint, bool inside)
    {
        if (_editor is null) return;
        var dragged = _editor.Document.Sections.FirstOrDefault(section => section.Id == sectionId);
        if (dragged is null) return;
        var target = DragTargetAt(sectionId, rootPoint, inside);
        var message = target is { } hit
            ? $"Move '{dragged.Title}' {hit.Placement.ToString().ToLowerInvariant()} '{hit.Target.Title}'"
            : inside
                ? $"Move '{dragged.Title}' inside a section: release over a section row, or outside the list to cancel"
                : $"Move '{dragged.Title}': release over a section to drop (hold Alt to nest inside), or outside the list to cancel";
        if (message == _dragStatus) return;
        _dragStatus = message;
        SetStatus(message);
    }

    private void OnSectionDragEnded(Guid sectionId, HavenPoint rootPoint, bool inside)
    {
        _dragStatus = null;
        if (_editor is null) return;
        var dragged = _editor.Document.Sections.FirstOrDefault(section => section.Id == sectionId);
        if (dragged is null) return;
        var target = DragTargetAt(sectionId, rootPoint, inside);
        if (target is not { } hit)
        {
            SetStatus($"Move cancelled: '{dragged.Title}' stays where it was.");
            return;
        }
        if (_editor.MoveSection(sectionId, hit.Placement, hit.Target.Id))
        {
            RebuildAll();
            SetStatus($"Moved section '{dragged.Title}' {hit.Placement.ToString().ToLowerInvariant()} '{hit.Target.Title}'.");
        }
        else
        {
            SetStatus("That move is not valid here; the section order is unchanged.");
        }
    }

    private void RevealSectionBlock(Guid? blockId, Guid? sectionId = null)
    {
        if (_editor is null || blockId is not { } id) return;
        _sectionTarget = sectionId;
        _editor.SelectBlock(id);
        if (_compact && _sectionsDrawerOpen)
        {
            _sectionsDrawerOpen = false;
            ApplyPaneLayout();
        }
        DocumentSurface.InvalidateDocument();
        RebuildRibbon();
        RebuildSectionsPane();
        if (_rightPaneMode != WriteRightPaneMode.None) RebuildRightPane();
        RefreshCommands();
        FocusDocumentRequested?.Invoke();
        RevealBlock(id);
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RevealBlock(Guid blockId)
    {
        if (DocumentSurface.TryGetBlockBounds(blockId, out var block)) RevealRect(block, alignTop: true);
    }

    private void UpdateSectionsFooter()
    {
        if (_editor is null)
            return;
        var view = _editor.View;
        SectionsViewContinuousButton.Variant = view == WriteDocumentView.Continuous ? ButtonVariant.Primary : ButtonVariant.Ghost;
        SectionsViewPagesButton.Variant = view == WriteDocumentView.Pages ? ButtonVariant.Primary : ButtonVariant.Ghost;
        SectionsViewBookButton.Variant = view == WriteDocumentView.Book ? ButtonVariant.Primary : ButtonVariant.Ghost;
        SectionsFooterCounts.Content =
            $"{_editor.Document.Sections.Count} {(_editor.Document.Sections.Count == 1 ? "section" : "sections")} · {_editor.Statistics.Words} {(_editor.Statistics.Words == 1 ? "word" : "words")}";
    }

    private void UpdatePagePosition()
    {
        if (_editor is null)
        {
            PagePositionText.Content = string.Empty;
            return;
        }

        if (_editor.View is WriteDocumentView.Pages or WriteDocumentView.Book)
        {
            var (page, count) = DocumentSurface.PageOf(_editor.SelectedBlockId);
            PagePositionText.Content = $"Page {page} of {count}";
        }
        else PagePositionText.Content = $"Continuous · {_editor.SelectedSection?.Title ?? "Section 1"}";
    }

    private static string HeadingLabel(NotesBlock block)
    {
        var text = block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
        var label = string.IsNullOrWhiteSpace(text) ? Label(block) : text;
        return $"H{NotesNamedStyle.HeadingLevel(block.StyleId)} {label}";
    }

    internal void OpenViewsMenu()
    {
        _openPopup?.Dismiss();
        var items = new List<PopupMenuItem>();
        if (_editor is not null)
        {
            var view = _editor.View;
            foreach (var candidate in new[] { WriteDocumentView.Continuous, WriteDocumentView.Pages, WriteDocumentView.Book })
            {
                var target = candidate;
                items.Add(new PopupMenuItem(
                    target.ToString(), () => OwnOriginalCallback(() => SetDocumentView(target)),
                    IconKey: view == target ? "check" : "document"));
            }
        }

        items.Add(new PopupMenuItem(
            "Sections pane", () => OwnOriginalCallback(ToggleSections),
            IconKey: SectionsPane.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible ? "check" : "section"));
        items.Add(new PopupMenuItem(
            "Read aloud",
            () => OwnOriginalCallback(() => ReadAloudRequested?.Invoke(this, EventArgs.Empty)), IconKey: "volume"));
        ShowPopup(_windowWidth >= 910 ? ViewsButton : MoreButton, items, "Write.Views.Menu", "Document views");
    }

    internal void OpenFileMenu()
    {
        _openPopup?.Dismiss();
        var hasDocument = _editor is not null;
        var canEdit = hasDocument && _editMode == WriteEditMode.Edit && !_hostReadOnly;
        var items = new List<PopupMenuItem>
        {
            new("New document", () => OwnOriginalCallback(() => NewRequested?.Invoke(this, EventArgs.Empty)), IconKey: "new-document"),
            new("Document library", () => OwnOriginalCallback(() => LibraryRequested?.Invoke(this, EventArgs.Empty)), IconKey: "library", Enabled: hasDocument),
            new("Open file…", () => OwnOriginalCallback(() => OpenRequested?.Invoke(this, EventArgs.Empty)), IconKey: "folder-open"),
            new("Save", () => OwnOriginalCallback(() => SaveRequested?.Invoke(this, EventArgs.Empty)), IconKey: "save", Enabled: canEdit),
            new("Save as template…", () => OwnOriginalCallback(() => SaveTemplateRequested?.Invoke(this, EventArgs.Empty)), IconKey: "layout", Enabled: hasDocument),
            new("Save as…", () => OwnOriginalCallback(ShowSaveAsForm), IconKey: "file-pen", Enabled: canEdit),
            new("Save a copy…", () => OwnOriginalCallback(ShowSaveCopyForm), IconKey: "copy", Enabled: hasDocument),
            new("Rename…", () => OwnOriginalCallback(ShowRenameForm), IconKey: "rename", Enabled: canEdit),
            new("Import", () => OwnOriginalCallback(() => ImportRequested?.Invoke(this, EventArgs.Empty)), IconKey: "file-import", Enabled: hasDocument),
            new("Export", () => OwnOriginalCallback(() => ExportRequested?.Invoke(this, EventArgs.Empty)), IconKey: "file-export", Enabled: hasDocument),
            new("Print", () => OwnOriginalCallback(() => PrintRequested?.Invoke(this, EventArgs.Empty)), IconKey: "print", Enabled: hasDocument),
            new("Version history", () => OwnOriginalCallback(OpenVersionsPane), IconKey: "history", Enabled: hasDocument),
            new("Document tools", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Tools)), IconKey: "tools", Enabled: hasDocument),
            new("Document settings", () => OwnOriginalCallback(() => OpenRightPane(WriteRightPaneMode.Layout)), IconKey: "settings", Enabled: hasDocument),
        };
        if (hasDocument)
        {
            items.Add(new PopupMenuItem("Switch document", () => OwnOriginalCallback(() =>
            {
                var choices = new List<PopupMenuItem>
                {
                    new("Previous document", () => OwnOriginalCallback(() => PreviousRequested?.Invoke(this, EventArgs.Empty)), IconKey: "arrow-left"),
                    new("Next document", () => OwnOriginalCallback(() => NextRequested?.Invoke(this, EventArgs.Empty)), IconKey: "arrow-right"),
                    new("Document library", () => OwnOriginalCallback(() => LibraryRequested?.Invoke(this, EventArgs.Empty)), IconKey: "library")
                };
                ShowPopup(HeaderFileButton, choices, "Write.Header.Switch", "Switch document");
            }), IconKey: "window"));
        }
        ShowPopup(HeaderFileButton, items, "Write.Header.FileMenu", "Document file menu");
    }

    private void ShowPopup(HavenElement anchor, IReadOnlyList<PopupMenuItem> items, string name, string accessibleName)
    {
        var popup = new PopupMenu(anchor, Root, items, menuWidth: 258, accessibleName: accessibleName, scale: .86) { Name = name };
        // A tall menu should scroll beneath its toolbar button in a
        // short window, never move up to cover the button that opened it.
        if (anchor.Bounds.Y - Root.Bounds.Y < 56)
        {
            var top = anchor.Bounds.Bottom - Root.Bounds.Y + 6;
            popup.Card.SetValue(HavenProperties.Top, HavenLength.Px(top));
            popup.Card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Max(70, Root.Bounds.Height - top - 8)));
        }
        popup.Dismissed += (_, _) =>
        {
            if (ReferenceEquals(_openPopup, popup))
                _openPopup = null;
        };
        _openPopup = popup;
        Root.Add(popup);
    }

    private void DismissPopup()
    {
        _openPopup?.Dismiss();
        _openPopup = null;
    }
}

/// <summary>
/// Drag grip for a Sections pane row (s8.B.b.ii.3). Captures the pointer via
/// the input router and reports root-space positions; the scene resolves the
/// before/after target and shows the pending move in the status row.
/// </summary>
internal sealed class SectionGripElement : HavenElement, IHavenPointerInputTarget, IHavenDrawCommandSource
{
    private readonly Action<Guid, HavenPoint, bool> _moved;
    private readonly Action<Guid, HavenPoint, bool> _ended;

    public SectionGripElement(Guid sectionId, Action<Guid, HavenPoint, bool> moved, Action<Guid, HavenPoint, bool> ended)
    {
        SectionId = sectionId;
        _moved = moved;
        _ended = ended;
        SetValue(HavenProperties.Width, HavenLength.Px(18));
        SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
        Accessibility.Focusable = false;
    }

    public Guid SectionId { get; }

    public bool PointerPressed(HavenPointerInput input) => true;

    public bool PointerMoved(HavenPointerInput input)
    {
        _moved(SectionId, input.Position, input.Modifiers.HasFlag(HavenKeyModifiers.Alt));
        return true;
    }

    public bool PointerReleased(HavenPointerInput input)
    {
        _ended(SectionId, input.Position, input.Modifiers.HasFlag(HavenKeyModifiers.Alt));
        return true;
    }

    public bool PointerCancelled(HavenPointerInput input)
    {
        _ended(SectionId, input.Position, input.Modifiers.HasFlag(HavenKeyModifiers.Alt));
        return true;
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        var rect = new HavenRect(Bounds.X + (Bounds.Width - 16) / 2, Bounds.Y + (Bounds.Height - 16) / 2, 16, 16);
        context.Add(new HavenIconCommand(rect, "grip", new HavenTokenBrush("TextSecondary"), opacity));
    }
}
