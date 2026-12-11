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
    private Input? _formNameInput;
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
            _ => "Name and Destination"
        };
        _formFilePath = null;
        var caption = purpose == NameDestinationPurpose.SaveCopy
            ? "Save a copy creates a new independent document; this document is unchanged."
            : "Choose where this document is saved. Until a destination is established it stays an unsaved draft, kept only in recovery.";
        BeginForm(title, caption, "Write.Form.");
        _formNameInput = Field("Write.Form.Name", "Document name", "Untitled document");
        _formNameInput.Text = _editor.Document.Title;
        _formPanel!.Add(_formNameInput);
        _formPanel.Add(Caption("Destination"));
        _formDestinationSelect = Choice("Write.Form.Destination", "Destination",
            ["Document library", "Native .9to1w file"], 0);
        _formDestinationSelect.SelectionChanged += (_, _) => OwnOriginalCallback(RefreshFormDestinationPath);
        _formPanel.Add(_formDestinationSelect);
        _formDestinationPath = Caption("Saved in your documents library on this device.");
        _formDestinationPath.Name = "Write.Form.DestinationPath";
        _formPanel.Add(_formDestinationPath);
        var browse = Btn("Write.Form.Browse", "Choose file…");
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

    private void RefreshFormDestinationPath()
    {
        if (_formDestinationPath is null || _formDestinationSelect is null) return;
        _formDestinationPath.Content = _formDestinationSelect.SelectedIndex == 1
            ? (_formFilePath is { } path && path.Length > 0 ? path : "No file chosen yet.")
            : "Saved in your documents library on this device.";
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
        _formPanel.SetValue(HavenProperties.BorderColor, "Border");
        _formPanel.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        _formPanel.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        _formPanel.SetValue(HavenProperties.Padding, HavenThickness.Parse("18px"));
        _formPanel.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        _formPanel.SetValue(HavenProperties.Width, HavenLength.Px(380));
        _formPanel.SetValue(HavenProperties.Row, 1);
        _formPanel.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        _formPanel.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var heading = new HavenText(title) { Name = namePrefix + "Title", Level = TextLevel.Paragraph };
        heading.SetValue(HavenProperties.FontSize, 16d);
        heading.SetValue(HavenProperties.FontWeight, 700);
        _formPanel.Add(heading);
        _formPanel.Add(Caption(caption));
        Root.Add(_formPanel);
    }

    private void AddFormErrorAndButtons(string confirmLabel, Action confirm, Action cancel)
    {
        _formError = Caption(string.Empty);
        _formError.Name = "Write.Form.Error";
        _formError.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _formPanel!.Add(_formError);
        var row = new Container { Name = "Write.Form.Buttons", Layout = HavenLayout.Horizontal };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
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
        if (_formPanel is { } panel)
        {
            panel.Parent?.Remove(panel);
            _formPanel = null;
        }
        _formNameInput = null;
        _formDestinationSelect = null;
        _formDestinationPath = null;
        _formError = null;
        _formFilePath = null;
    }

    internal bool FormIsOpen => _formPanel is not null;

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
        var pages = _editor.Document.Sections.SelectMany(section => section.Pages).ToList();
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
            var firstBlock = pages[pageNumber - 1].Blocks.FirstOrDefault();
            if (firstBlock is not null) RevealSectionBlock(firstBlock.Id);
        }, CloseForm);
    }

    private void BeginSectionForm(string title)
    {
        foreach (var child in SectionFormHost.Children.ToList()) child.Parent?.Remove(child);
        var heading = new HavenText(title) { Name = "Write.Sections.Form.Title", Level = TextLevel.Paragraph };
        heading.SetValue(HavenProperties.FontWeight, 700);
        heading.SetValue(HavenProperties.Foreground, "ButtonTextPrimary");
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

    internal bool RestoreReadingAnchor() => _editor is not null && WriteDocumentSession.RestoreReadingAnchor(_editor, _editor.Document);

    internal bool RestoreFromSnapshot(NotesDocument snapshot)
    {
        if (_editor is null || !_editor.RestoreContentFrom(snapshot)) return false;
        RebuildAll();
        return true;
    }
}
