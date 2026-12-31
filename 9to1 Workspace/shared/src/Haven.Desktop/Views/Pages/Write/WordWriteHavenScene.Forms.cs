using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>
/// Anchored forms for Write (Specification V8 s8.B.b.i.4, s8.B.b.ii.2, s8.B.b.ii.6):
/// the Name and Destination first-save form, explicit Rename, the New section
/// Name/Destination form with Before/After/Inside, section rename/move/delete
/// forms, and Go to page. Invalid input stays in its field with a local error;
/// Cancel and Escape paths leave the document unchanged. File picking stays
/// with the host (WritePage) through <see cref="DestinationFileRequested"/>.
/// </summary>
internal sealed partial class WordWriteHavenScene
{
    private enum NameDestinationPurpose { FirstSave, SaveAs, SaveCopy }

    private Container? _formPanel;
    private Container? _formLayer;
    private sealed record FindFormDismissalOwner(Container Layer, WriteDocumentEditor Editor);
    private FindFormDismissalOwner? _findFormDismissalOwner;
    private Input? _formNameInput;
    internal string? ProposedFileName => _formNameInput?.Text;
    private Select? _formDestinationSelect;
    private HavenText? _formDestinationPath;
    private HavenText? _formError;
    private NameDestinationPurpose _formPurpose;
    private string? _formFilePath;

    internal void ShowFirstSaveForm() => ShowNameDestinationForm(NameDestinationPurpose.FirstSave);
    internal void ShowSaveAsForm() => ShowNameDestinationForm(NameDestinationPurpose.SaveAs);
    internal void ShowSaveCopyForm() => ShowNameDestinationForm(NameDestinationPurpose.SaveCopy);

    private void ShowNameDestinationForm(NameDestinationPurpose purpose)
    {
        if (_editor is null) return;
        _formPurpose = purpose;
        var title = purpose switch
        {
            NameDestinationPurpose.SaveAs => "Save as",
            NameDestinationPurpose.SaveCopy => "Save a copy",
            _ => "Save document"
        };
        _formFilePath = null;
        var caption = purpose == NameDestinationPurpose.SaveCopy
            ? "Keep this document open and save a separate copy."
            : "Choose a name and where to save your document.";
        BeginForm(title, caption, "Write.Form.");
        _formNameInput = Field("Write.Form.Name", "Document name", "Untitled document");
        _formNameInput.Text = purpose == NameDestinationPurpose.SaveCopy
            ? _editor.Document.Title + " copy" : _editor.Document.Title;
        _formPanel!.Add(_formNameInput);
        _formPanel.Add(Caption("Destination"));
        _formDestinationSelect = Choice("Write.Form.Destination", "Destination",
            ["Document library", "Write file (.9to1w)"], 0);
        _formDestinationSelect.SelectionChanged += (_, _) => OwnOriginalCallback(RefreshFormDestinationPath);
        _formPanel.Add(_formDestinationSelect);
        _formDestinationPath = Caption("Saved in your documents library on this device.");
        _formDestinationPath.Name = "Write.Form.DestinationPath";
        _formPanel.Add(_formDestinationPath);
        var browse = Btn("Write.Form.Browse", "Choose file…");
        browse.IconKey = "folder-open";
        void ShowBrowse() => browse.SetValue(HavenProperties.Visibility,
            _formDestinationSelect?.SelectedIndex == 1 ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        _formDestinationSelect.SelectionChanged += (_, _) => OwnOriginalCallback(ShowBrowse);
        ShowBrowse();
        browse.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _formDestinationSelect!.SelectedIndex = 1;
            DestinationFileRequested?.Invoke(this, EventArgs.Empty);
        });
        _formPanel.Add(browse);
        AddFormErrorAndButtons("Save", ConfirmNameDestinationForm, CloseForm);
    }

    /// <summary>Called by the host after the file picker returns a .9to1w destination.</summary>
    internal void SetDestinationPath(string? path)
    {
        _formFilePath = path;
        RefreshFormDestinationPath();
    }

    internal void RejectDestinationPath(string message)
    {
        SetDestinationPath(null);
        ShowFormError(message);
    }

    private void RefreshFormDestinationPath()
    {
        if (_formDestinationPath is null || _formDestinationSelect is null) return;
        _formDestinationPath.Content = _formDestinationSelect.SelectedIndex == 1
            ? (_formFilePath is { } path && path.Length > 0 ? Path.GetFileName(path) : "Choose the file name and folder.")
            : "Saved in your documents library on this device.";
        _formDestinationPath.Accessibility.Description = _formDestinationSelect.SelectedIndex == 1 ? _formFilePath ?? "" : "";
        ClearFormError();
    }

    private void ConfirmNameDestinationForm()
    {
        if (_formNameInput is null || _formDestinationSelect is null) return;
        var name = _formNameInput.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowFormError("Enter a name for this document.");
            return;
        }
        string? filePath = null;
        if (_formDestinationSelect.SelectedIndex == 1)
        {
            if (string.IsNullOrWhiteSpace(_formFilePath))
            {
                ShowFormError("Choose a .9to1w file destination first.");
                return;
            }
            filePath = _formFilePath;
        }
        var purpose = _formPurpose;
        CloseForm();
        if (purpose == NameDestinationPurpose.SaveCopy)
            SaveCopyRequested?.Invoke(name, filePath);
        else
            FirstSaveRequested?.Invoke(name, filePath);
    }

    internal void ShowRenameForm()
    {
        if (_editor is null) return;
        BeginForm("Rename document", "Renaming changes the document title everywhere it appears.", "Write.Rename.");
        var name = Field("Write.Form.RenameName", "Document name", "Document name");
        name.Text = _editor.Document.Title;
        _formPanel!.Add(name);
        _formNameInput = name;
        AddFormErrorAndButtons("Rename document", () =>
        {
            var next = name.Text?.Trim() ?? string.Empty;
            if (next.Length == 0)
            {
                ShowFormError("Enter a name — the current title is unchanged.");
                return;
            }
            _editor.SetTitle(next);
            CloseForm();
            RenameDocumentRequested?.Invoke(next);
        }, CloseForm);
    }

    private void BeginForm(string title, string caption, string namePrefix)
    {
        CloseForm();
        _formPanel = new Container { Name = namePrefix + "Panel", Layout = HavenLayout.Vertical };
        _formPanel.SetValue(HavenProperties.Background, "SurfaceRaised");
        _formPanel.SetValue(HavenProperties.Shadow, "Card");
        _formPanel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        _formPanel.SetValue(HavenProperties.Padding, HavenThickness.Parse("18px"));
        _formPanel.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        _formPanel.SetValue(HavenProperties.Width, HavenLength.Px(420));
        _formPanel.SetValue(HavenProperties.MaxWidth, HavenLength.Percent(94));
        _formPanel.SetValue(HavenProperties.MaxHeight, HavenLength.Percent(94));
        _formPanel.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _formPanel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        _formPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var heading = new HavenText(title) { Name = namePrefix + "Title", Level = TextLevel.Paragraph };
        heading.SetValue(HavenProperties.FontSize, 16d);
        heading.SetValue(HavenProperties.FontWeight, 700);
        _formPanel.Add(heading);
        _formPanel.Add(Caption(caption));
        _formLayer = new Container { Name = namePrefix + "Layer", Layout = HavenLayout.Overlay };
        _formLayer.SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        _formLayer.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        _formLayer.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        _formLayer.SetValue(HavenProperties.ZIndex, 350);
        _formLayer.SetValue(HavenProperties.Background, "Overlay");
        _formLayer.Add(_formPanel);
        Root.Add(_formLayer);
        DocumentSurface.KeyboardNavigationSuspended = true;
    }

    private void AddFormErrorAndButtons(string confirmLabel, Action confirm, Action cancel)
    {
        _formError = Caption(string.Empty);
        _formError.Name = "Write.Form.Error";
        _formError.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _formPanel!.Add(_formError);
        var row = new Container { Name = "Write.Form.Buttons", Layout = HavenLayout.Horizontal };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        row.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
        var cancelButton = Btn("Write.Form.Cancel", "Cancel");
        cancelButton.Invoked += (_, _) => OwnOriginalCallback(cancel);
        row.Add(cancelButton);
        var confirmButton = Btn("Write.Form.Confirm", confirmLabel, ButtonVariant.Primary);
        confirmButton.Invoked += (_, _) => OwnOriginalCallback(confirm);
        row.Add(confirmButton);
        _formPanel.Add(row);
    }

    private void ShowFormError(string message)
    {
        if (_formError is null) return;
        _formError.Content = message;
        _formError.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
    }

    private void ClearFormError()
    {
        if (_formError is null) return;
        _formError.Content = string.Empty;
        _formError.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
    }

    private void CloseForm()
    {
        _findFormDismissalOwner = null;
        DocumentSurface.KeyboardNavigationSuspended = false;
        if (_formLayer is { } layer) layer.Parent?.Remove(layer);
        _formLayer = null;
        _formPanel = null;
        _formNameInput = null;
        _formDestinationSelect = null;
        _formDestinationPath = null;
        _formError = null;
        _formFilePath = null;
    }

    internal bool FormIsOpen => _formPanel is not null;

    internal void CloseFormForTest() => CloseForm();

    /// <summary>Escape path for anchored forms: identical to Cancel, document unchanged.</summary>
    internal void CancelForm()
    {
        if (_findFormDismissalOwner is { } owner)
            OwnOriginalCallback(() => CloseFindForm(owner));
        else
            OwnOriginalCallback(CloseForm);
    }

    private void CloseFindForm(FindFormDismissalOwner owner)
    {
        if (_disposed || _retiring || !ReferenceEquals(_findFormDismissalOwner, owner) ||
            !ReferenceEquals(_formLayer, owner.Layer) || !ReferenceEquals(owner.Layer.Parent, Root) ||
            !ReferenceEquals(_editor, owner.Editor)) return;

        CloseForm();
        // A dismissed Find button is no longer a keyboard target. Return focus
        // to the exact original editor without collapsing its selected match.
        // Replacement/reset keep the no-focus CloseForm path; retired callbacks are refused.
        if (!_disposed && !_retiring && _findFormDismissalOwner is null && _formLayer is null && owner.Layer.Parent is null &&
            ReferenceEquals(_editor, owner.Editor))
            FocusDocumentRequested?.Invoke();
    }

    /// <summary>Focus-independent Ctrl+F entry (same callback ownership as the menu/surface paths).</summary>
    internal void RequestFindForm() => OwnOriginalCallback(OpenFindForm);

    // ---- Sections pane forms (s8.B.b.ii.2-ii.3) ----

    internal void OpenNewSectionForm()
    {
        if (_editor is null) return;
        BeginSectionForm("New section");
        var name = Field("Write.Sections.Form.Name", "Section name", "Section name");
        SectionFormHost.Add(name);
        var destination = Choice("Write.Sections.Form.Destination", "Destination",
            ["After selected section", "Before selected section", "Inside selected section", "At end"], 0);
        SectionFormHost.Add(destination);
        var error = SectionFormError();
        var create = Btn("Write.Sections.Form.Create", "Create section", ButtonVariant.Primary);
        create.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            var sectionName = name.Text?.Trim() ?? string.Empty;
            if (sectionName.Length == 0)
            {
                error.Content = "Enter a name for the new section.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
                return;
            }
            var target = SelectedSection() ?? _editor.Document.Sections.LastOrDefault();
            var (placement, placementTarget) = destination.SelectedIndex switch
            {
                1 => (WriteSectionPlacement.Before, target),
                2 => (WriteSectionPlacement.Inside, target),
                3 => (WriteSectionPlacement.After, (NotesSection?)null),
                _ => (WriteSectionPlacement.After, target)
            };
            var created = _editor.CreateSection(sectionName, placement, placementTarget?.Id);
            if (created is null)
            {
                error.Content = _editor.AllowsDirectEdit
                    ? "That section could not be created here."
                    : "Sections can only be created in Edit mode.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
                return;
            }
            CloseSectionForm();
            RevealSectionBlock(created.Pages.SelectMany(page => page.Blocks).FirstOrDefault()?.Id);
            RebuildAll();
            SetStatus($"Created section '{sectionName}'.");
        });
        SectionFormHost.Add(create);
        AddSectionFormCancel();
    }

    private NotesSection? SelectedSection()
    {
        if (_editor is null) return null;
        var selectedId = _editor.SelectedBlockId;
        return _editor.Document.Sections.FirstOrDefault(section =>
            selectedId is { } id && section.Pages.Any(page => page.Blocks.Any(block => block.Id == id)))
            ?? _editor.Document.Sections.FirstOrDefault();
    }

    internal void OpenSectionMenu(Guid sectionId, HavenElement anchor)
    {
        if (_editor is null) return;
        var section = _editor.Document.Sections.FirstOrDefault(value => value.Id == sectionId);
        if (section is null) return;
        var canEdit = _editMode == WriteEditMode.Edit;
        DismissPopup();
        var items = new List<PopupMenuItem>
        {
            new("Rename", () => OwnOriginalCallback(() => OpenSectionRenameForm(sectionId)), Enabled: canEdit),
            new("Add before", () => OwnOriginalCallback(() => OpenNewSectionFormFor(sectionId, WriteSectionPlacement.Before)), Enabled: canEdit),
            new("Add after", () => OwnOriginalCallback(() => OpenNewSectionFormFor(sectionId, WriteSectionPlacement.After)), Enabled: canEdit),
            new("Add subsection", () => OwnOriginalCallback(() => OpenNewSectionFormFor(sectionId, WriteSectionPlacement.Inside)), Enabled: canEdit),
            new("Move to…", () => OwnOriginalCallback(() => OpenMoveSectionForm(sectionId)), Enabled: canEdit),
            new("Duplicate", () => OwnOriginalCallback(() =>
            {
                var copy = _editor?.DuplicateSection(sectionId);
                if (copy is not null)
                {
                    SetStatus($"Duplicated section '{section.Title}'.");
                    RebuildAll();
                }
                else SetStatus("That section could not be duplicated.");
            }), Enabled: canEdit),
            new("Copy section link", () => OwnOriginalCallback(() =>
            {
                var link = $"9to1-write://document/{_editor!.Document.Id:N}/section/{sectionId:N}";
                ClipboardTextRequested?.Invoke(link);
                SetStatus("Section link copied.");
            })),
            new("Delete section", () => OwnOriginalCallback(() => OpenDeleteSectionForm(sectionId)), Enabled: canEdit),
        };
        ShowPopup(anchor, items, $"Write.Sections.Menu.{sectionId:N}", $"Actions for section {section.Title}");
    }

    private void OpenNewSectionFormFor(Guid targetSectionId, WriteSectionPlacement placement)
    {
        // Reuse the New section form but retarget its destination defaults.
        OpenNewSectionForm();
        if (_editor is null) return;
        foreach (var input in SectionFormHost.DescendantsAndSelf().OfType<Select>())
        {
            if (input.Name != "Write.Sections.Form.Destination") continue;
            input.SelectedIndex = placement switch
            {
                WriteSectionPlacement.Before => 1,
                WriteSectionPlacement.Inside => 2,
                _ => 0
            };
            // Point the form's target at the menu's section by selecting its first block.
            var target = _editor.Document.Sections.FirstOrDefault(section => section.Id == targetSectionId);
            var firstBlock = target?.Pages.SelectMany(page => page.Blocks).FirstOrDefault();
            if (firstBlock is not null) _editor.SelectBlock(firstBlock.Id);
        }
    }

    private void OpenSectionRenameForm(Guid sectionId)
    {
        if (_editor is null) return;
        var section = _editor.Document.Sections.FirstOrDefault(value => value.Id == sectionId);
        if (section is null) return;
        BeginSectionForm("Rename section");
        var name = Field("Write.Sections.Form.RenameName", "Section name", "Section name");
        name.Text = section.Title;
        SectionFormHost.Add(name);
        var error = SectionFormError();
        var save = Btn("Write.Sections.Form.RenameSave", "Rename", ButtonVariant.Primary);
        save.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (_editor.RenameAuthoredSection(sectionId, name.Text))
            {
                CloseSectionForm();
                RebuildAll();
                SetStatus($"Renamed section to '{name.Text?.Trim()}'.");
            }
            else
            {
                error.Content = "Enter a non-empty name. The section is unchanged.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            }
        });
        SectionFormHost.Add(save);
        AddSectionFormCancel();
    }

    internal void OpenHeadingRenameForm(Guid blockId)
    {
        if (_editor is null) return;
        var block = _editor.Document.Sections.SelectMany(section => section.Pages)
            .SelectMany(page => page.Blocks).FirstOrDefault(value => value.Id == blockId && value.Kind == NotesBlockKind.Heading);
        if (block is null) return;
        BeginSectionForm("Rename heading");
        var name = Field("Write.Sections.Form.HeadingName", "Heading text", "Heading text");
        name.Text = string.Concat(block.Runs.Select(run => run.Text));
        if (name.Text.Length == 0) name.Text = block.PlainText;
        SectionFormHost.Add(name);
        var error = SectionFormError();
        var save = Btn("Write.Sections.Form.HeadingSave", "Rename heading", ButtonVariant.Primary);
        save.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (_editor.RenameDerivedHeading(blockId, name.Text))
            {
                CloseSectionForm();
                RebuildAll();
                SetStatus("Renamed heading text.");
            }
            else
            {
                error.Content = _editMode == WriteEditMode.View
                    ? "Headings can't be renamed in View mode."
                    : "Enter heading text. The heading is unchanged.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            }
        });
        SectionFormHost.Add(save);
        AddSectionFormCancel();
    }

    private void OpenMoveSectionForm(Guid sectionId)
    {
        if (_editor is null) return;
        var section = _editor.Document.Sections.FirstOrDefault(value => value.Id == sectionId);
        if (section is null) return;
        BeginSectionForm($"Move '{section.Title}'");
        var targets = _editor.Document.Sections
            .Where(candidate => !_editor.IsSectionOrDescendant(candidate.Id, sectionId))
            .ToArray();
        if (targets.Length == 0)
        {
            SectionFormHost.Add(Caption("There is no other section to move this into."));
            AddSectionFormCancel();
            return;
        }
        var labels = targets.Select(candidate =>
        {
            var depth = 0;
            var current = candidate;
            while (current.ParentId is { } parent && _editor.Document.Sections.FirstOrDefault(value => value.Id == parent) is { } found)
            {
                depth++;
                current = found;
            }
            return new string(' ', depth * 2) + (string.IsNullOrWhiteSpace(candidate.Title) ? "Section" : candidate.Title);
        }).ToArray();
        var destination = Choice("Write.Sections.Form.MoveDestination", "Move destination", labels, 0);
        SectionFormHost.Add(destination);
        var placement = Choice("Write.Sections.Form.MovePlacement", "Placement",
            ["Before", "After", "Inside"], 1);
        SectionFormHost.Add(placement);
        var error = SectionFormError();
        var move = Btn("Write.Sections.Form.Move", "Move section", ButtonVariant.Primary);
        move.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            var target = targets[Math.Clamp(destination.SelectedIndex, 0, targets.Length - 1)];
            var how = placement.SelectedIndex switch
            {
                0 => WriteSectionPlacement.Before,
                2 => WriteSectionPlacement.Inside,
                _ => WriteSectionPlacement.After
            };
            if (_editor.MoveSection(sectionId, how, target.Id))
            {
                CloseSectionForm();
                RebuildAll();
                SetStatus($"Moved section '{section.Title}'.");
            }
            else
            {
                error.Content = "That move would create a cycle or the destination is no longer valid. The hierarchy is unchanged.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            }
        });
        SectionFormHost.Add(move);
        AddSectionFormCancel();
    }

    private void OpenDeleteSectionForm(Guid sectionId)
    {
        if (_editor is null) return;
        var preview = _editor.PreviewSectionDeletion(sectionId);
        if (preview is null) return;
        BeginSectionForm("Delete section");
        SectionFormHost.Add(Caption(preview.CanDelete
            ? $"Delete '{preview.Title}'? It contains {preview.PageCount} page(s) and {preview.BlockCount} block(s) ({preview.WordCount} words). It will move to document recovery and can be restored."
            : $"‘{preview.Title}’ can't be deleted because it is the document's last remaining section."));
        var error = SectionFormError();
        var delete = Btn("Write.Sections.Form.Delete", "Delete section", ButtonVariant.Danger);
        delete.SetValue(HavenProperties.Enabled, preview.CanDelete);
        delete.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (_editor.DeleteSection(sectionId))
            {
                CloseSectionForm();
                RebuildAll();
                SetStatus($"Deleted section '{preview.Title}' into recovery. Use Restore in the Sections pane to bring it back.");
            }
            else
            {
                error.Content = "That section could not be deleted. Nothing changed.";
                error.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            }
        });
        SectionFormHost.Add(delete);
        AddSectionFormCancel();
    }

    internal void OpenGoToPageForm()
    {
        if (_editor is null) return;
        var pages = DocumentSurface.PageStarts();
        BeginForm("Go to page", $"Page 1 to {Math.Max(1, pages.Count)}.", "Write.GoToPage.");
        var number = Field("Write.Form.GoToPageNumber", "Page number", "1");
        _formPanel!.Add(number);
        AddFormErrorAndButtons("Go", () =>
        {
            if (!int.TryParse(number.Text, out var pageNumber) || pageNumber < 1 || pageNumber > pages.Count)
            {
                ShowFormError($"Enter a page between 1 and {Math.Max(1, pages.Count)}.");
                return;
            }
            CloseForm();
            if (pages[pageNumber - 1] is { } firstBlock) RevealSectionBlock(firstBlock);
            else if (DocumentSurface.LaidOutPages.ElementAtOrDefault(pageNumber - 1) is { Height: > 0 } page)
                RevealRect(page, alignTop: true);
        }, CloseForm);
    }

    private void BeginSectionForm(string title)
    {
        foreach (var child in SectionFormHost.Children.ToList()) child.Parent?.Remove(child);
        var heading = new HavenText(title) { Name = "Write.Sections.Form.Title", Level = TextLevel.Paragraph };
        heading.SetValue(HavenProperties.FontWeight, 700);
        heading.SetValue(HavenProperties.Foreground, "TextPrimary");
        SectionFormHost.Add(heading);
        SectionFormHost.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
    }

    private HavenText SectionFormError()
    {
        var error = Caption(string.Empty);
        error.Name = "Write.Sections.Form.Error";
        error.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        SectionFormHost.Add(error);
        return error;
    }

    private void AddSectionFormCancel()
    {
        var cancel = Btn("Write.Sections.Form.Cancel", "Cancel");
        cancel.Invoked += (_, _) => OwnOriginalCallback(CloseSectionForm);
        SectionFormHost.Add(cancel);
    }

    private void CloseSectionForm()
    {
        foreach (var child in SectionFormHost.Children.ToList()) child.Parent?.Remove(child);
        SectionFormHost.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
    }

    internal void CaptureReadingAnchor()
    {
        if (_editor is not null) WriteDocumentSession.CaptureReadingAnchor(_editor, _editor.Document);
    }

    internal bool RestoreReadingAnchor()
    {
        if (_editor is not { } editor || !WriteDocumentSession.RestoreReadingAnchor(editor, editor.Document)) return false;
        DocumentSurface.RefreshAfterEdit();
        var caret = editor.DocumentCaret;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => OwnOriginalCallback(() =>
        {
            if (ReferenceEquals(editor, _editor) && editor.DocumentCaret == caret && DocumentSurface.TryCaretRect(out var rect))
                RevealRect(rect, alignTop: false);
        }), Avalonia.Threading.DispatcherPriority.Loaded);
        return true;
    }

    // ---- Insert catalogue, Find & replace, Link, Shortcuts (s8.B.b.iii.1/iii.4/iii.10/iii.11) ----

    private void OpenInsertCatalogue(HavenButton anchor)
    {
        if (_editor is null || _hostReadOnly || _editMode != WriteEditMode.Edit) return;
        DismissPopup();
        var popup = new PopupMenu(anchor, Root, [], menuWidth: 274, accessibleName: "Insert")
            { Name = "Write.InsertCatalogue" };
        _openPopup = popup;
        popup.Dismissed += (_, _) => { if (ReferenceEquals(_openPopup, popup)) _openPopup = null; };
        var card = popup.Card;
        card.SetValue(HavenProperties.Left, HavenLength.Px(Math.Clamp(
            anchor.Bounds.X - Root.Bounds.X, 8, Math.Max(8, Root.Bounds.Width - 282))));
        var top = anchor.Bounds.Bottom - Root.Bounds.Y + 6;
        card.SetValue(HavenProperties.Top, HavenLength.Px(top));
        card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Clamp(Root.Bounds.Height - top - 10, 84, 492)));
        _insertFilter = string.Empty;
        var search = Field("Write.Insert.Search", "Search insert options", "Search insert…");
        card.Add(search);
        void RebuildEntries()
        {
            foreach (var child in card.Children.Skip(1).ToArray()) card.Remove(child);
            string? group = null;
            void Entry(string label, Action action)
            {
                if (!InsertMatches(label)) return;
                if (group is not null)
                {
                    var heading = Caption(group);
                    heading.SetValue(HavenProperties.Margin, HavenThickness.Parse("10px 10px 4px 10px"));
                    heading.SetValue(HavenProperties.FontWeight, 650);
                    card.Add(heading);
                    group = null;
                }
                var button = Btn("Write.InsertCatalogue." + label.Replace(" ", string.Empty, StringComparison.Ordinal),
                    label, ButtonVariant.Navigation);
                button.SetValue(HavenProperties.Width, HavenLength.Percent(100));
                button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
                button.SetValue(HavenProperties.Padding, HavenThickness.Parse("7px 10px"));
                button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
                button.Invoked += (_, _) => OwnOriginalCallback(() =>
                {
                    if (!ReferenceEquals(_openPopup, popup)) return;
                    popup.Dismiss();
                    if (_editor != null && !_hostReadOnly && _editMode == WriteEditMode.Edit) action();
                });
                card.Add(button);
            }
            group = "Text and structure";
            Entry("Paragraph", () => InsertDocumentBlock(NotesBlockKind.Paragraph));
            foreach (var level in Enumerable.Range(1, 6))
                Entry($"Heading {level}", () => InsertDocumentBlock(NotesBlockKind.Heading, style: $"heading-{level}"));
            Entry("Quote", () => InsertDocumentBlock(NotesBlockKind.Quote));
            foreach (var option in ListInsertOptions)
                Entry(option.CatalogueLabel, () => InsertDocumentBlock(NotesBlockKind.List, option.Kind));
            group = "Tables";
            Entry("Table 2x2", () => InsertSizedTable(2, 2));
            Entry("Table 3x3", () => InsertSizedTable(3, 3));
            Entry("Table 4x4", () => InsertSizedTable(4, 4));
            group = "Media";
            Entry("Image", () => ImageRequested?.Invoke(this, EventArgs.Empty));
            group = "Drawing";
            Entry("Shape", () =>
            {
                _editor?.InsertCustomShape(DocumentVectorShapes.CreateEditableStarter());
                DocumentSurface.InvalidateDocument();
                RebuildAll();
            });
            Entry("Drawing", () =>
            {
                if (_sharedInkConfigured) DrawingRequested?.Invoke(this, EventArgs.Empty);
                else SetStatus("Shared drawing is unavailable because a compatible Home drawing engine is not connected.");
            });
            group = "Mathematics";
            Entry("Equation", () => InsertDocumentBlock(NotesBlockKind.Equation));
            group = "Structure";
            Entry("Divider", () => InsertDocumentBlock(NotesBlockKind.Divider));
            Entry("Page break", InsertPageBreak);
            group = "References";
            Entry("Footnote", () => OpenFootnoteForm(isEndnote: false));
            Entry("Endnote", () => OpenFootnoteForm(isEndnote: true));
            group = "Links";
            Entry("Hyperlink", OpenLinkForm);
            if (card.Children.Count == 1)
                card.Add(Caption("No matching items."));
        }
        search.TextChanged += (_, _) => OwnOriginalCallback(() =>
        {
            _insertFilter = search.Text;
            if (ReferenceEquals(_openPopup, popup)) RebuildEntries();
        });
        RebuildEntries();
        Root.Add(popup);
        FocusRequested?.Invoke(search);
    }

    private void InsertPageBreak()
    {
        if (_editor is not { AllowsDirectEdit: true } editor || _hostReadOnly) return;
        editor.InsertPageBreak();
        RebuildAll();
        DocumentSurface.FinishBlockPaste();
        FocusDocumentRequested?.Invoke();
        FollowInput();
        if (editor.View == WriteDocumentView.Continuous)
            SetStatus("Page break added. Choose Pages to see the boundary.");
    }

    // Shared insertion command for the searchable catalogue and the ribbon/overflow Lists menu.
    // Existing-list conversion in Properties remains a distinct editor operation.
    private void InsertDocumentBlock(NotesBlockKind kind, NotesListKind listKind = NotesListKind.Bulleted, string? style = null)
    {
        if (_editor is null) return;
        var block = _editor.InsertBlock(kind, listKind);
        if (style is not null)
        {
            _editor.SelectBlock(block.Id);
            _editor.ApplyStyle(style);
        }
        RebuildAll();
        if (kind is NotesBlockKind.Paragraph or NotesBlockKind.Quote or NotesBlockKind.Heading)
        {
            _editor.SelectBlock(block.Id, block.PlainText.Length);
            DocumentSurface.FinishBlockPaste();
            FocusDocumentRequested?.Invoke();
            FollowInput();
        }
    }

    private void InsertSizedTable(int rows, int columns)
    {
        if (_editor is null) return;
        // The browser/native common editor already owns dimension bounds and
        // atomic table insertion; never resize a default table in a loop.
        var block = _editor.InsertTable(rows, columns);
        if (block.Table?.Rows.FirstOrDefault()?.Cells.FirstOrDefault() is { } first)
            _editor.SelectTableCell(block.Id, first.Id);
        DocumentSurface.InvalidateDocument();
        RebuildAll();
    }

    internal void OpenLinkForm()
    {
        if (_hostReadOnly || _editor is not { AllowsDirectEdit: true } editor ||
            DocumentSurface.GetTarget() is not { Formatted: true }) return;
        if (!editor.HasDocumentSelection &&
            (editor.LinkAt(editor.DocumentCaret) is not { } link || !editor.SelectLink(link)))
        {
            SetStatus("Select the text to link first.");
            return;
        }
        var target = DocumentSurface.GetTarget();
        var existing = editor.SelectedLink;
        var selected = editor.SelectedDocumentText.ReplaceLineEndings(" ");
        if (selected.Length > 100) selected = selected[..100] + "…";
        BeginForm(existing == null ? "Insert link" : "Edit link", selected, "Write.LinkForm.");
        _formPanel!.Add(Caption("Destination"));
        var destination = Field("Write.Form.LinkDestination", "Destination", "https://");
        destination.Text = existing ?? "";
        _formPanel.Add(destination);
        AddFormErrorAndButtons(existing == null ? "Insert link" : "Save link", () =>
        {
            if (_hostReadOnly || !ReferenceEquals(editor, _editor) || target != DocumentSurface.GetTarget())
            {
                ShowFormError("The selection changed. Reopen the link editor.");
                return;
            }
            if (WriteDocumentEditor.SafeLink(destination.Text?.Trim()) is not { } address)
            {
                ShowFormError("Enter a complete http, https or mailto address.");
                return;
            }
            editor.SetLink(address);
            CloseForm();
            DocumentSurface.RefreshAfterEdit();
            RebuildAll();
            SetStatus("Link saved.");
        }, CloseForm);
    }

    internal void OpenFindForm()
    {
        if (_editor is not { } editor) return;
        BeginForm("Find & replace", "Searches the current document. Find reports the match count; Replace all shows how many matches were affected.", "Write.FindReplace.");
        var dismissalOwner = new FindFormDismissalOwner(_formLayer!, editor);
        _findFormDismissalOwner = dismissalOwner;
        var find = Field("Write.Form.FindText", "Find text", "Find");
        find.Text = _find;
        find.Invalidated += (_, _) => OwnOriginalCallback(() => _find = find.Text);
        _formPanel!.Add(find);
        var replace = Field("Write.Form.ReplaceText", "Replacement text", "Replace with");
        replace.Text = _replace;
        replace.Invalidated += (_, _) => OwnOriginalCallback(() => _replace = replace.Text);
        _formPanel.Add(replace);
        var result = Caption(string.Empty);
        result.Name = "Write.FindReplace.Result";
        _formPanel.Add(result);
        void RefreshResult() => result.Content = StatusText.Content?.ToString() ?? string.Empty;
        var row = new Container { Name = "Write.FindReplace.Buttons", Layout = HavenLayout.Horizontal };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var previous = Btn("Write.FindReplace.Previous", "Previous");
        previous.Invoked += (_, _) => OwnOriginalCallback(() => { _find = find.Text; NavigateFind(forward: false); RefreshResult(); });
        row.Add(previous);
        var next = Btn("Write.FindReplace.Next", "Next");
        next.Invoked += (_, _) => OwnOriginalCallback(() => { _find = find.Text; NavigateFind(forward: true); RefreshResult(); });
        row.Add(next);
        var replaceAll = Btn("Write.FindReplace.ReplaceAll", "Replace all", ButtonVariant.Primary);
        replaceAll.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _find = find.Text;
            _replace = replace.Text;
            var count = _editor!.ReplaceAll(_find, _replace);
            RebuildAll();
            SetStatus($"Replaced {count} match(es).");
            RefreshResult();
        });
        row.Add(replaceAll);
        var close = Btn("Write.FindReplace.Close", "Close");
        close.Invoked += (_, _) => OwnOriginalCallback(() => CloseFindForm(dismissalOwner));
        row.Add(close);
        _formPanel.Add(row);
    }

    internal void OpenShortcutsForm()
    {
        BeginForm("Keyboard shortcuts", "Selection and reading are retained when panes open or close.", "Write.Shortcuts.");
        foreach (var line in new[]
        {
            "Ctrl+S: Save (or choose a destination for a new draft)",
            "Ctrl+F: Find & replace",
            "Ctrl+Z / Ctrl+Y: Undo / Redo",
            "Ctrl+A: Select all text",
            "Arrow keys: move the caret (Shift extends the selection)",
            "Backspace / Delete: remove selected text (proposes a deletion in Suggest)",
            "Enter: new paragraph in Edit (explained limitation in Suggest)"
        })
        {
            _formPanel!.Add(Caption(line));
        }
        var close = Btn("Write.Shortcuts.Close", "Close", ButtonVariant.Primary);
        close.Invoked += (_, _) => OwnOriginalCallback(CloseForm);
        _formPanel!.Add(close);
    }

    internal void OpenFootnoteForm(bool isEndnote = false)
    {
        if (_editor is null) return;
        BeginForm(isEndnote ? "Endnote" : "Footnote", isEndnote
            ? "An endnote marker is inserted at the caret; endnotes render at the end of their section and renumber in their own sequence."
            : "A footnote marker is inserted at the caret and the note number follows document order.", "Write.FootnoteForm.");
        var text = Field("Write.Form.FootnoteText", "Footnote text", "Footnote text");
        text.Multiline = true;
        _formPanel!.Add(text);
        AddFormErrorAndButtons(isEndnote ? "Insert endnote" : "Insert footnote", () =>
        {
            var note = isEndnote ? _editor!.InsertEndnote(text.Text) : _editor!.InsertFootnote(text.Text);
            if (note is null)
            {
                ShowFormError(_editMode == WriteEditMode.Edit
                    ? "Enter footnote text. Nothing was inserted."
                    : "Footnotes can only be inserted in Edit mode. Stay in " + _editMode + " mode or switch to Edit.");
                return;
            }
            CloseForm();
            RebuildAll();
            SetStatus($"Inserted footnote {_editor.FootnoteMarker(note)}.");
        }, CloseForm);
    }

    // A header/footer form is an explicit in-session editing intent. A temporary
    // host freeze or a mode change invalidates it even if Edit is later restored.
    private long _headerFooterAdmissionEpoch;
    private sealed record HeaderFooterFormOwner(Container Layer, WriteDocumentEditor Editor,
        NotesSection Section, NotesBlock ScopeBlock, bool IsHeader, string InitialText, long AdmissionEpoch);

    private bool CanEditHeaderFooter(WriteDocumentEditor editor) => !_disposed && !_retiring &&
        !_hostReadOnly && _editMode == WriteEditMode.Edit && ReferenceEquals(_editor, editor) && editor.AllowsDirectEdit;

    private bool IsCurrentHeaderFooterForm(HeaderFooterFormOwner owner) => !_disposed && !_retiring &&
        ReferenceEquals(_formLayer, owner.Layer) && ReferenceEquals(owner.Layer.Parent, Root);

    private static NotesBlock? HeaderFooterScopeBlock(WriteDocumentEditor editor, NotesSection section)
    {
        var sections = editor.Document.Sections.Where(candidate => candidate.Id == section.Id).Take(2).ToArray();
        if (sections.Length != 1 || !ReferenceEquals(sections[0], section)) return null;
        var block = section.Pages.Where(page => editor.PageScopeId is null || page.Id == editor.PageScopeId)
            .SelectMany(page => page.Blocks).FirstOrDefault();
        if (block is null || !editor.Blocks().Any(candidate => ReferenceEquals(candidate, block))) return null;
        // SelectedSection uses the selected block ID. Refuse an ambiguous ID anywhere
        // in the document before selecting, rather than falling back to another section.
        var matching = editor.Document.Sections.SelectMany(candidate => candidate.Pages)
            .SelectMany(page => page.Blocks).Where(candidate => candidate.Id == block.Id).Take(2).ToArray();
        return matching.Length == 1 && ReferenceEquals(matching[0], block) ? block : null;
    }

    internal void OpenHeaderFooterForm(Guid sectionId, bool isHeader)
    {
        if (_editor is not { } editor || !CanEditHeaderFooter(editor)) return;
        var section = editor.Document.Sections.FirstOrDefault(value => value.Id == sectionId);
        if (section is null || HeaderFooterScopeBlock(editor, section) is not { } scopeBlock) return;
        var initialText = isHeader ? section.Header : section.Footer;
        var epoch = _headerFooterAdmissionEpoch;
        BeginForm(isHeader ? "Edit header" : "Edit footer", $"Section '{section.Title}'. Header and footer text use the document content; page numbers stay fields.", "Write.HeaderFooterForm.");
        var owner = new HeaderFooterFormOwner(_formLayer!, editor, section, scopeBlock, isHeader, initialText, epoch);
        var text = Field("Write.Form.HeaderFooterText", isHeader ? "Header text" : "Footer text", isHeader ? "Header text" : "Footer text");
        text.Text = initialText;
        _formPanel!.Add(text);
        AddFormErrorAndButtons("Save", () => SaveHeaderFooterForm(owner, text.Text), () =>
        {
            if (IsCurrentHeaderFooterForm(owner)) CloseForm();
        });
    }

    private void SaveHeaderFooterForm(HeaderFooterFormOwner owner, string? text)
    {
        if (!IsCurrentHeaderFooterForm(owner)) return;
        if (!CanEditHeaderFooter(owner.Editor) || owner.AdmissionEpoch != _headerFooterAdmissionEpoch ||
            !ReferenceEquals(HeaderFooterScopeBlock(owner.Editor, owner.Section), owner.ScopeBlock) ||
            !string.Equals(owner.IsHeader ? owner.Section.Header : owner.Section.Footer, owner.InitialText, StringComparison.Ordinal))
        {
            ShowFormError("The section or editing access changed. Close and reopen this form; your text hasn't been applied.");
            return;
        }
        var next = text ?? string.Empty;
        if (string.Equals(owner.InitialText, next, StringComparison.Ordinal))
        {
            ShowFormError("No change was made. The current text is retained.");
            return;
        }

        owner.Editor.SelectBlock(owner.ScopeBlock.Id);
        if (!ReferenceEquals(owner.Editor.SelectedSection, owner.Section) ||
            !owner.Editor.SetSectionHeaderFooter(owner.IsHeader, next))
        {
            ShowFormError("No change was made. The current text is retained.");
            return;
        }
        // The edit was made to the exact admitted owner. Do not publish a status
        // or dismiss any replacement form if a synchronous observer retired it.
        if (!IsCurrentHeaderFooterForm(owner) || !CanEditHeaderFooter(owner.Editor) ||
            owner.AdmissionEpoch != _headerFooterAdmissionEpoch) return;
        CloseForm();
        if (_formLayer is not null || owner.Layer.Parent is not null || !CanEditHeaderFooter(owner.Editor) ||
            owner.AdmissionEpoch != _headerFooterAdmissionEpoch) return;
        RebuildAll();
        if (_formLayer is null && CanEditHeaderFooter(owner.Editor) && owner.AdmissionEpoch == _headerFooterAdmissionEpoch)
            SetStatus(owner.IsHeader ? "Header updated." : "Footer updated.");
    }

    internal bool RestoreFromSnapshot(NotesDocument snapshot)
    {
        if (_editor is null || !_editor.RestoreContentFrom(snapshot)) return false;
        RebuildAll();
        return true;
    }
}
