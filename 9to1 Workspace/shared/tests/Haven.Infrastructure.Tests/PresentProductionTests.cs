using System.IO.Compression;
using System.Xml.Linq;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Infrastructure.Tests;

public sealed class PresentProductionTests : IDisposable
{
    private readonly PresentTestPaths _paths = new();

    [Fact]
    public void Infrastructure_registers_present_repository_and_exporter()
    {
        var services = new ServiceCollection();
        services.AddHavenInfrastructure();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PresentRepository>(provider.GetRequiredService<IPresentRepository>());
        Assert.IsType<PresentPptxExportService>(provider.GetRequiredService<IPresentExportService>());
    }

    [Fact]
    public void Editor_transforms_multi_selection_atomically_and_undoes_the_direct_gesture()
    {
        var document = PresentDocument.Create("Direct manipulation");
        var editor = new PresentEditor(document);
        var slideId = document.Slides[0].Id;
        var first = editor.AddShape(slideId);
        var second = editor.AddText(slideId, "Caption");
        first.X = .10; first.Y = .10; first.Width = .20; first.Height = .20;
        second.X = .40; second.Y = .35; second.Width = .25; second.Height = .15;
        editor.SelectElements([first.Id, second.Id]);

        Assert.True(editor.TransformSelection(.05, .03, .04, .02, 15));
        Assert.Equal(.15, first.X, 3);
        Assert.Equal(.13, first.Y, 3);
        Assert.Equal(.24, first.Width, 3);
        Assert.Equal(.22, first.Height, 3);
        Assert.Equal(15, first.RotationDegrees, 3);
        Assert.Equal(.45, second.X, 3);
        Assert.Equal(15, second.RotationDegrees, 3);

        Assert.True(editor.Undo());
        var restoredFirst = editor.SelectedSlide.Elements.Single(element => element.Id == first.Id);
        var restoredSecond = editor.SelectedSlide.Elements.Single(element => element.Id == second.Id);
        Assert.Equal(.10, restoredFirst.X, 3);
        Assert.Equal(.40, restoredSecond.X, 3);
        Assert.Equal(0, restoredFirst.RotationDegrees, 3);
        Assert.Equal(0, restoredSecond.RotationDegrees, 3);
    }

    [Fact]
    public async Task Repository_round_trip_preserves_slides_notes_and_haven_elements()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Results presentation");
        var first = document.Slides[0];
        first.Title = "Opening";
        first.GetOrCreateBodyText().Text = "Key result";
        first.SpeakerNotes = "Explain the context.";
        first.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.GenUi, Order = 1,
            AlternativeText = "Interactive result card",
            GenUiMarkup = "<Card Name=\"Result\" />",
            X = 0.55, Y = 0.30, Width = 0.35, Height = 0.45
        });
        var second = PresentSlide.Create(1);
        second.Title = "Next steps";
        second.GetOrCreateBodyText().Text = "Follow-up actions";
        document.Slides.Add(second);

        var saved = await repository.SaveAsync(document, "Initial deck", CancellationToken.None);
        var loaded = await repository.LoadAsync(document.Id, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(1, saved.Version);
        Assert.Equal(2, loaded!.Slides.Count);
        Assert.Equal("Opening", loaded.Slides[0].Title);
        Assert.Equal("Key result", loaded.Slides[0].GetOrCreateBodyText().Text);
        Assert.Equal("Explain the context.", loaded.Slides[0].SpeakerNotes);
        var genUi = Assert.Single(loaded.Slides[0].Elements, x => x.Kind == PresentElementKind.GenUi);
        Assert.Equal("<Card Name=\"Result\" />", genUi.GenUiMarkup);
        Assert.Equal(0.55, genUi.X, 3);
        Assert.Equal("Next steps", loaded.Slides[1].Title);
        Assert.True(File.Exists(saved.CurrentPath));
        Assert.NotEqual(Guid.Empty, loaded.Slides[0].NotesId);
        Assert.NotEqual(loaded.Slides[0].NotesId, loaded.Slides[1].NotesId);
    }

    [Fact]
    public async Task Undo_redo_and_cancel_after_save_preserve_repository_revision_and_reopen()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Initial");
        await repository.SaveAsync(document, "Create", CancellationToken.None);
        var editor = new PresentEditor(document);
        Assert.True(editor.SetDocumentTitle("Edited"));
        await repository.SaveAsync(editor.Document, "Edit saved", CancellationToken.None);
        Assert.True(editor.Undo());
        Assert.Equal(2, editor.Document.Version);
        Assert.Equal("Edit saved", editor.Document.Metadata["lastSaveReason"]);
        Assert.Equal("Initial", editor.Document.Title);
        await repository.SaveAsync(editor.Document, "Undo saved", CancellationToken.None);
        Assert.True(editor.Redo());
        Assert.Equal(3, editor.Document.Version);
        await repository.SaveAsync(editor.Document, "Redo saved", CancellationToken.None);
        var slide = editor.SelectedSlide;
        var title = slide.Title;
        Assert.True(editor.PreviewSlideTitle(slide.Id, "Transient"));
        await repository.SaveAsync(editor.Document, "Preview saved", CancellationToken.None);
        Assert.True(editor.CancelLiveTextEdit());
        Assert.Equal(5, editor.Document.Version);
        Assert.Equal(title, editor.SelectedSlide.Title);
        await repository.SaveAsync(editor.Document, "Cancellation saved", CancellationToken.None);
        var reopened = await repository.LoadAsync(document.Id, CancellationToken.None);
        Assert.NotNull(reopened);
        Assert.Equal(6, reopened!.Version);
        Assert.Equal("Edited", reopened.Title);
        Assert.Equal(title, reopened.Slides[0].Title);
    }

    [Fact]
    public async Task Repository_rejects_stale_revision_without_overwriting_or_advancing_stale_copy()
    {
        var repository = new PresentRepository(_paths);
        var original = PresentDocument.Create("Shared deck");
        _ = await repository.SaveAsync(original, "Create", CancellationToken.None);
        var firstEditor = await repository.LoadAsync(original.Id, CancellationToken.None);
        var staleEditor = await repository.LoadAsync(original.Id, CancellationToken.None);
        Assert.NotNull(firstEditor);
        Assert.NotNull(staleEditor);

        firstEditor!.Title = "First edit";
        _ = await repository.SaveAsync(firstEditor, "First edit", CancellationToken.None);
        staleEditor!.Title = "Stale edit";
        var conflict = await Assert.ThrowsAsync<PresentRevisionConflictException>(
            () => repository.SaveAsync(staleEditor, "Stale edit", CancellationToken.None));

        Assert.Equal("RevisionConflict", conflict.Code);
        Assert.Equal(1, conflict.ExpectedVersion);
        Assert.Equal(2, conflict.ActualVersion);
        Assert.Equal(1, staleEditor.Version);
        var reopened = await repository.LoadAsync(original.Id, CancellationToken.None);
        Assert.NotNull(reopened);
        Assert.Equal("First edit", reopened!.Title);
        Assert.Equal(2, reopened.Version);
    }

    [Fact]
    public async Task Saving_unreadable_current_requires_explicit_recovery_and_preserves_its_bytes()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Original");
        var saved = await repository.SaveAsync(document, "Create", CancellationToken.None);
        await File.WriteAllTextAsync(saved.CurrentPath, "{ damaged", CancellationToken.None);

        var unsafelyOpen = PresentDocument.Create("Unrelated");
        unsafelyOpen.Id = document.Id;
        unsafelyOpen.Version = document.Version;
        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => repository.SaveAsync(unsafelyOpen, "Save", CancellationToken.None));
        Assert.Contains("unreadable", error.Message);
        Assert.Equal("{ damaged", await File.ReadAllTextAsync(saved.CurrentPath));
    }

    [Fact]
    public async Task Recovered_editor_cannot_replace_a_newer_valid_current()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("First");
        _ = await repository.SaveAsync(document, "First", CancellationToken.None);
        document.Title = "Second";
        var second = await repository.SaveAsync(document, "Second", CancellationToken.None);
        await File.WriteAllTextAsync(second.CurrentPath, "{ damaged", CancellationToken.None);
        var recovered = (await repository.LoadAsync(document.Id, CancellationToken.None))!;
        Assert.True(recovered.Recovery.RecoveredFromBackup);
        var otherRecovery = (await repository.LoadAsync(document.Id, CancellationToken.None))!;
        otherRecovery.Title = "Restored by another editor";
        _ = await repository.SaveAsync(otherRecovery, "Restored current", CancellationToken.None);

        await Assert.ThrowsAsync<PresentRevisionConflictException>(
            () => repository.SaveAsync(recovered, "Stale recovery", CancellationToken.None));
        Assert.Equal("Restored by another editor", (await repository.LoadAsync(document.Id, CancellationToken.None))!.Title);
    }

    [Fact]
    public void Duplicating_slide_allocates_new_slide_and_notes_identities()
    {
        var document = PresentDocument.Create("Identity");
        var source = document.Slides[0];
        var duplicate = new PresentEditor(document).DuplicateSlide(source.Id);

        Assert.NotEqual(source.Id, duplicate.Id);
        Assert.NotEqual(source.NotesId, duplicate.NotesId);
    }

    [Fact]
    public void AddSlide_without_anchor_inserts_after_selected_slide_and_selects_it()
    {
        // s8.B.c.ii.2: New slide inserts after the active slide.
        var document = PresentDocument.Create("Add order");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        var third = editor.AddSlide(second.Id);
        Assert.True(editor.SelectSlide(second.Id));

        var created = editor.AddSlide();

        Assert.Equal(
            [document.Slides[0].Id, second.Id, created.Id, third.Id],
            document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal(created.Id, editor.Selection.SlideId);
        Assert.Equal(4, document.Slides.Count);
    }

    [Fact]
    public void Deleting_non_selected_slide_preserves_slide_and_element_selection()
    {
        var document = PresentDocument.Create("Delete selection");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        var third = editor.AddSlide(second.Id);
        var chip = editor.AddShape(third.Id);
        Assert.True(editor.SelectSlide(third.Id));
        editor.SelectElements([chip.Id]);

        Assert.True(editor.DeleteSlide(document.Slides[0].Id));

        Assert.Equal([second.Id, third.Id], document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal(third.Id, editor.Selection.SlideId);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);
    }

    [Fact]
    public void Deleting_selected_slide_selects_its_neighbour()
    {
        var document = PresentDocument.Create("Delete selected");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        var third = editor.AddSlide(second.Id);
        Assert.True(editor.SelectSlide(second.Id));

        Assert.True(editor.DeleteSlide(second.Id));
        Assert.Equal(third.Id, editor.Selection.SlideId);

        Assert.True(editor.DeleteSlide(third.Id));
        Assert.Equal(document.Slides[0].Id, editor.Selection.SlideId);
        Assert.Single(document.Slides);
    }

    [Fact]
    public void Undo_add_slide_restores_previous_selection_and_redo_restores_new_slide()
    {
        var document = PresentDocument.Create("Undo add selection");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        var chip = editor.AddShape(second.Id);
        Assert.True(editor.SelectSlide(second.Id));
        editor.SelectElements([chip.Id]);

        var created = editor.AddSlide(second.Id);
        Assert.Equal(created.Id, editor.Selection.SlideId);

        Assert.True(editor.Undo());
        Assert.Equal(second.Id, editor.Selection.SlideId);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);
        Assert.DoesNotContain(editor.Document.Slides, slide => slide.Id == created.Id);

        Assert.True(editor.Redo());
        Assert.Equal(created.Id, editor.Selection.SlideId);
        Assert.Contains(editor.Document.Slides, slide => slide.Id == created.Id);
    }

    [Fact]
    public void Undo_delete_slide_restores_original_identity_and_selection()
    {
        var document = PresentDocument.Create("Undo delete selection");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        _ = editor.AddSlide(second.Id);
        var chip = editor.AddShape(second.Id);
        Assert.True(editor.SelectSlide(second.Id));
        editor.SelectElements([chip.Id]);

        Assert.True(editor.DeleteSlide(second.Id));
        Assert.NotEqual(second.Id, editor.Selection.SlideId);

        Assert.True(editor.Undo());
        Assert.Equal(second.Id, editor.Document.Slides[1].Id);
        Assert.Equal(second.Id, editor.Selection.SlideId);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);
    }

    [Fact]
    public void SelectSlides_and_MoveSlides_preserve_relative_order_and_selection()
    {
        // s8.B.c.ii.1/ii.2: multi-selection moves in existing relative order.
        var document = PresentDocument.Create("Multi move");
        var editor = new PresentEditor(document);
        var b = editor.AddSlide(document.Slides[0].Id);
        var c = editor.AddSlide(b.Id);
        var d = editor.AddSlide(c.Id);
        var e = editor.AddSlide(d.Id);
        var a = document.Slides[0];
        var chip = editor.AddShape(b.Id);
        Assert.True(editor.SelectSlide(b.Id));
        editor.SelectElements([chip.Id]);

        Assert.True(editor.SelectSlides([b.Id, d.Id]));
        Assert.Equal(b.Id, editor.Selection.SlideId);
        Assert.Equal([b.Id, d.Id], editor.SelectedSlideIds);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);

        Assert.True(editor.MoveSlides([d.Id, b.Id], 4));
        Assert.Equal(
            [a.Id, c.Id, e.Id, b.Id, d.Id],
            document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal([b.Id, d.Id], editor.SelectedSlideIds);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);

        Assert.True(editor.Undo());
        Assert.Equal(
            [a.Id, b.Id, c.Id, d.Id, e.Id],
            editor.Document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal([b.Id, d.Id], editor.SelectedSlideIds);

        Assert.False(editor.MoveSlides([b.Id], 1));
        Assert.False(editor.MoveSlides([Guid.NewGuid()], 0));
        Assert.False(editor.DeleteSlides([Guid.NewGuid()]));
    }

    [Fact]
    public void DuplicateSlides_inserts_fresh_identity_copies_after_each_source_as_one_undo_step()
    {
        // s8.B.c.i.5: Edit Duplicate with slide-rail focus applies to slides.
        var document = PresentDocument.Create("Multi duplicate");
        var editor = new PresentEditor(document);
        var b = editor.AddSlide(document.Slides[0].Id);
        var c = editor.AddSlide(b.Id);
        var d = editor.AddSlide(c.Id);
        var a = document.Slides[0];
        editor.SetSlideTitle(b.Id, "Beta");
        var shape = editor.AddShape(b.Id);
        var sourceElementIds = document.Slides.SelectMany(slide => slide.Elements)
            .Select(element => element.Id).ToHashSet();

        var newIds = editor.DuplicateSlides([d.Id, b.Id]);

        Assert.Equal(2, newIds.Count);
        var copyB = editor.Document.Slides.Single(slide => slide.Id == newIds[0]);
        var copyD = editor.Document.Slides.Single(slide => slide.Id == newIds[1]);
        Assert.Equal(
            [a.Id, b.Id, copyB.Id, c.Id, d.Id, copyD.Id],
            editor.Document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal("Beta copy", copyB.Title);
        Assert.Equal([copyB.Id, copyD.Id], editor.SelectedSlideIds);
        Assert.Equal(copyB.Id, editor.Selection.SlideId);
        var copyElementIds = editor.Document.Slides
            .Where(slide => newIds.Contains(slide.Id))
            .SelectMany(slide => slide.Elements).Select(element => element.Id).ToArray();
        Assert.Empty(sourceElementIds.Intersect(copyElementIds));
        Assert.Contains(copyB.Elements, element => element.Kind == PresentElementKind.Shape);
        Assert.Empty(editor.DuplicateSlides([Guid.NewGuid()]));

        Assert.True(editor.Undo());
        Assert.Equal(
            [a.Id, b.Id, c.Id, d.Id],
            editor.Document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal([shape.Id], editor.Selection.ElementIds);
    }

    [Fact]
    public void DeleteSlides_preserves_surviving_selection_and_is_one_undo_step()
    {
        var document = PresentDocument.Create("Multi delete");
        var editor = new PresentEditor(document);
        var b = editor.AddSlide(document.Slides[0].Id);
        var c = editor.AddSlide(b.Id);
        var d = editor.AddSlide(c.Id);
        var a = document.Slides[0];
        var chip = editor.AddShape(c.Id);
        Assert.True(editor.SelectSlide(c.Id));
        editor.SelectElements([chip.Id]);
        Assert.True(editor.SelectSlides([c.Id, d.Id]));

        Assert.True(editor.DeleteSlides([a.Id, b.Id]));
        Assert.Equal([c.Id, d.Id], document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal(c.Id, editor.Selection.SlideId);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);

        Assert.True(editor.Undo());
        Assert.Equal(
            [a.Id, b.Id, c.Id, d.Id],
            editor.Document.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal([c.Id, d.Id], editor.SelectedSlideIds);
        Assert.Equal([chip.Id], editor.Selection.ElementIds);

        Assert.True(editor.Redo());
        Assert.True(editor.DeleteSlides([c.Id]));
        Assert.Equal(d.Id, editor.Selection.SlideId);
        Assert.Empty(editor.Selection.ElementIds);

        Assert.True(editor.DeleteSlides([d.Id]));
        Assert.Single(editor.Document.Slides);
        Assert.Equal(editor.Document.Slides[0].Id, editor.Selection.SlideId);
        Assert.NotEqual(a.Id, editor.Document.Slides[0].Id);
    }

    [Fact]
    public async Task Repository_round_trip_restores_last_selected_slide_and_stable_identities()
    {
        // s8.B.c.i.9: saving includes the last eligible slide; reopening an
        // editor for the loaded document restores it by stable identity.
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Reopen selection");
        var editor = new PresentEditor(document);
        var second = editor.AddSlide(document.Slides[0].Id);
        var third = editor.AddSlide(second.Id);
        var chip = editor.AddShape(third.Id);
        Assert.True(editor.SelectSlide(third.Id));
        editor.SelectElements([chip.Id]);
        var slideIds = document.Slides.Select(slide => slide.Id).ToArray();
        var elementIds = document.Slides.SelectMany(slide => slide.Elements).Select(element => element.Id).ToArray();

        _ = await repository.SaveAsync(editor.Document, "Create", CancellationToken.None);
        var loaded = (await repository.LoadAsync(document.Id, CancellationToken.None))!;

        Assert.Equal(third.Id, loaded.LastSelectedSlideId);
        Assert.Equal(slideIds, loaded.Slides.Select(slide => slide.Id).ToArray());
        Assert.Equal(
            elementIds,
            loaded.Slides.SelectMany(slide => slide.Elements).Select(element => element.Id).ToArray());
        var reopenedEditor = new PresentEditor(loaded);
        Assert.Equal(third.Id, reopenedEditor.Selection.SlideId);

        loaded.LastSelectedSlideId = Guid.NewGuid();
        loaded.Normalize();
        Assert.Null(loaded.LastSelectedSlideId);
        Assert.Equal(loaded.Slides[0].Id, new PresentEditor(loaded).Selection.SlideId);
    }

    [Fact]
    public void Normalize_remints_only_duplicate_identities_across_the_document()
    {
        var document = PresentDocument.Create("Duplicate identities");
        var first = document.Slides[0];
        var firstElement = first.Elements[0];
        var second = PresentSlide.Create(1);
        document.Slides.Add(second);
        second.Id = first.Id;
        second.NotesId = first.NotesId;
        var sharedElement = second.Elements[0];
        sharedElement.Id = firstElement.Id;
        var cue = new PresentAnimationCue { TargetElementId = sharedElement.Id };
        second.Animations.Add(cue);
        var duplicateLayout = PresentLayoutDefinition.CreateBlank();
        duplicateLayout.Id = document.Layouts[0].Id;
        document.Layouts.Add(duplicateLayout);
        var duplicateSection = new PresentSection { Id = Guid.NewGuid() };
        document.Sections.Add(duplicateSection);
        document.Sections.Add(new PresentSection { Id = duplicateSection.Id });
        var firstSlideId = first.Id;
        var firstNotesId = first.NotesId;
        var firstElementId = firstElement.Id;
        var firstLayoutId = document.Layouts[0].Id;
        var firstSectionId = duplicateSection.Id;

        document.Normalize();

        Assert.Equal(firstSlideId, document.Slides[0].Id);
        Assert.NotEqual(firstSlideId, document.Slides[1].Id);
        Assert.Equal(firstNotesId, document.Slides[0].NotesId);
        Assert.NotEqual(firstNotesId, document.Slides[1].NotesId);
        Assert.Equal(firstElementId, document.Slides[0].Elements[0].Id);
        Assert.NotEqual(firstElementId, document.Slides[1].Elements[0].Id);
        Assert.Equal(document.Slides[1].Elements[0].Id, document.Slides[1].Animations[0].TargetElementId);
        Assert.Equal(firstLayoutId, document.Layouts[0].Id);
        Assert.NotEqual(firstLayoutId, document.Layouts[^1].Id);
        Assert.Equal(firstSectionId, document.Sections[0].Id);
        Assert.NotEqual(firstSectionId, document.Sections[1].Id);
        Assert.Equal(2, document.Slides.Select(slide => slide.Id).Distinct().Count());
        Assert.Equal(2, document.Slides.Select(slide => slide.NotesId).Distinct().Count());
        Assert.Equal(2, document.Slides.SelectMany(slide => slide.Elements).Select(element => element.Id).Distinct().Count());
    }

    [Fact]
    public void Duplicating_slide_remaps_element_group_and_animation_identities()
    {
        var document = PresentDocument.Create("Duplicate remap");
        var source = document.Slides[0];
        var editor = new PresentEditor(document);
        var shape = editor.AddShape(source.Id, "rect");
        var text = editor.AddText(source.Id, "Caption");
        editor.SelectElements([shape.Id, text.Id]);
        var groupId = editor.GroupSelection();
        Assert.NotNull(groupId);
        var group = source.Elements.Single(element => element.Id == groupId);
        var cue = new PresentAnimationCue { TargetElementId = shape.Id };
        source.Animations.Add(cue);
        var sourceElementIds = source.Elements.Select(element => element.Id).ToHashSet();
        var sourceCueId = cue.Id;

        var duplicate = editor.DuplicateSlide(source.Id);

        Assert.Equal(source.Id, document.Slides[0].Id);
        Assert.Equal(duplicate.Id, document.Slides[1].Id);
        Assert.NotEqual(source.NotesId, duplicate.NotesId);
        Assert.Equal(source.Elements.Count, duplicate.Elements.Count);
        Assert.Empty(sourceElementIds.Intersect(duplicate.Elements.Select(element => element.Id)));
        var duplicateGroup = Assert.Single(duplicate.Elements, element => element.Kind == PresentElementKind.Group);
        Assert.Equal(
            duplicateGroup.Id,
            duplicate.Elements.Single(element => element.Text == "Caption").ParentGroupId);
        var duplicateCue = Assert.Single(duplicate.Animations);
        Assert.NotEqual(sourceCueId, duplicateCue.Id);
        Assert.Contains(duplicate.Elements, element => element.Id == duplicateCue.TargetElementId);
        Assert.DoesNotContain(sourceElementIds, id => id == duplicateCue.TargetElementId);
        Assert.Contains(duplicate.Elements, element => element.Text == "Caption");
    }

    [Fact]
    public async Task Legacy_slide_without_notes_id_has_stable_identity_across_reopens()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Older deck");
        var saved = await repository.SaveAsync(document, "Create", CancellationToken.None);
        var json = await File.ReadAllTextAsync(saved.CurrentPath);
        json = System.Text.RegularExpressions.Regex.Replace(json,
            "\\\"notesId\\\"\\s*:\\s*\\\"[^\\\"]+\\\"\\s*,?", string.Empty);
        await File.WriteAllTextAsync(saved.CurrentPath, json);

        var first = (await repository.LoadAsync(document.Id, CancellationToken.None))!;
        var second = (await repository.LoadAsync(document.Id, CancellationToken.None))!;
        Assert.Equal(document.Slides[0].Id, first.Slides[0].Id);
        Assert.NotEqual(Guid.Empty, first.Slides[0].NotesId);
        Assert.Equal(first.Slides[0].NotesId, second.Slides[0].NotesId);
    }

    [Fact]
    public async Task Repository_recovers_previous_valid_deck_and_preserves_backup_when_recommitted()
    {
        var repository = new PresentRepository(_paths);
        var document = PresentDocument.Create("Version one");
        document.Slides[0].GetOrCreateBodyText().Text = "First body";
        _ = await repository.SaveAsync(document, "First", CancellationToken.None);
        document.Title = "Version two";
        document.Slides[0].GetOrCreateBodyText().Text = "Second body";
        var second = await repository.SaveAsync(document, "Second", CancellationToken.None);
        var backupBefore = await File.ReadAllTextAsync(second.BackupPath, CancellationToken.None);

        await File.WriteAllTextAsync(second.CurrentPath, "{ unreadable json", CancellationToken.None);
        var recovered = await repository.LoadAsync(document.Id, CancellationToken.None);

        Assert.NotNull(recovered);
        Assert.True(recovered!.Recovery.RecoveredFromBackup);
        Assert.Equal("Version one", recovered.Title);
        Assert.Equal("First body", recovered.Slides[0].GetOrCreateBodyText().Text);

        recovered.Title = "Recovered edit";
        var saved = await repository.SaveAsync(recovered, "Recovery confirmed", CancellationToken.None);
        Assert.Equal(backupBefore, await File.ReadAllTextAsync(saved.BackupPath, CancellationToken.None));
        Assert.Contains(Directory.EnumerateFiles(Path.GetDirectoryName(saved.CurrentPath)!, "unreadable-current-*.json"), File.Exists);
        var reopened = await repository.LoadAsync(document.Id, CancellationToken.None);
        Assert.NotNull(reopened);
        Assert.Equal("Recovered edit", reopened!.Title);
        Assert.False(reopened.Recovery.RecoveredFromBackup);
    }


    [Fact]
    public async Task Pptx_export_inherits_master_background_for_theme_slides()
    {
        var document = PresentDocument.Create("Master export deck");
        document.Normalize();
        var editor = new PresentEditor(document);
        var master = document.Masters.Single();
        Assert.True(editor.SetMasterBackground(master.Id, "#123ABC"));
        var destination = Path.Combine(_paths.DataDirectory, "master-deck.pptx");
        var exported = await new PresentPptxExportService()
            .ExportAsync(document, destination, CancellationToken.None);
        await using var file = File.OpenRead(exported);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        var slide = ReadXml(archive, "ppt/slides/slide1.xml");
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var srgb = slide.Descendants(a + "srgbClr").Select(element => element.Attribute("val")?.Value).ToArray();
        Assert.Contains("123ABC", srgb);
    }

    [Fact]
    public async Task Pptx_export_writes_real_parts_and_truthful_haven_fallbacks()
    {
        var document = PresentDocument.Create("Export deck");
        var first = document.Slides[0];
        first.Title = "Opening & evidence";
        first.SpeakerNotes = "Explain the evidence before moving to the conclusion.";
        first.GetOrCreateBodyText().Text = "First line\nSecond line";
        first.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.GenUi, Order = 1,
            AlternativeText = "Interactive chart", GenUiMarkup = "<Chart />"
        });
        first.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.Image, Order = 2,
            AlternativeText = "Results photograph", AssetId = "asset-1"
        });
        // Slide.Title is navigation metadata and is not synthesised into an
        // export title (fc82fabad); the visible title is the authored
        // title-role object, which PPTX export preserves (253b77367).
        // This assertion previously relied on the removed synthetic title
        // and failed at base 4d6c0aa9c before lane-06 changes.
        first.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.Text, Role = PresentElementRoles.Title, Order = 3,
            Text = "Opening & evidence"
        });
        var second = PresentSlide.Create(1);
        second.Title = "Conclusion";
        second.GetOrCreateBodyText().Text = "Finish clearly";
        document.Slides.Add(second);
        var destination = Path.Combine(_paths.DataDirectory, "deck.pptx");

        var exported = await new PresentPptxExportService()
            .ExportAsync(document, destination, CancellationToken.None);

        Assert.Equal(destination, exported, ignoreCase: true);
        await using var file = File.OpenRead(exported);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        foreach (var part in new[] { "[Content_Types].xml", "ppt/presentation.xml",
            "ppt/slides/slide1.xml", "ppt/slides/slide2.xml",
            "ppt/slideMasters/slideMaster1.xml", "ppt/slideLayouts/slideLayout1.xml",
            "ppt/theme/theme1.xml" })
            Assert.NotNull(archive.GetEntry(part));

        var presentation = ReadXml(archive, "ppt/presentation.xml");
        XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var slideIds = presentation.Descendants(p + "sldId").ToArray();
        Assert.Equal(2, slideIds.Length);
        Assert.Equal("rId2", slideIds[0].Attribute(r + "id")?.Value);
        Assert.Equal("rId3", slideIds[1].Attribute(r + "id")?.Value);

        var slide = ReadXml(archive, "ppt/slides/slide1.xml");
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var text = string.Join(" | ", slide.Descendants(a + "t").Select(x => x.Value));
        Assert.Contains("Opening & evidence", text, StringComparison.Ordinal);
        Assert.Contains("First line", text, StringComparison.Ordinal);
        Assert.Contains("Second line", text, StringComparison.Ordinal);
        Assert.Contains("[Interactive 9to1 content — open in 9to1 to use] Interactive chart", text, StringComparison.Ordinal);
        Assert.Contains("[Image preserved in 9to1] Results photograph", text, StringComparison.Ordinal);

        foreach (var entry in archive.Entries.Where(x => x.FullName.EndsWith(".xml", StringComparison.Ordinal)
            || x.FullName.EndsWith(".rels", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            _ = XDocument.Load(stream);
        }

        var report = new PresentPptxExportService().PreviewExport(document, destination);
        Assert.Contains(report.Issues, issue => issue.FeatureType == "object-type" && issue.SourceTargetId == first.Elements[1].Id);
        XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
        Assert.Contains(ReadXml(archive, "ppt/notesSlides/notesSlide1.xml").Descendants(drawing + "t"), text => text.Value == first.SpeakerNotes);
        Assert.DoesNotContain(report.Issues, issue => issue.FeatureType == "speaker-notes" && issue.SourceTargetId == first.Id);
        Assert.DoesNotContain(report.Issues, issue => issue.FeatureType == "speaker-notes" && issue.SourceTargetId == second.Id);
        Assert.False(report.HasBlockingIssues);
    }

    [Fact]
    public async Task Native_package_round_trips_presentation_state_and_embedded_assets()
    {
        var sourceAsset = Path.Combine(_paths.DataDirectory, "illustration.png");
        var assetBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 };
        await File.WriteAllBytesAsync(sourceAsset, assetBytes);

        var document = PresentDocument.Create("Package round trip");
        document.Theme.Name = "Warm editorial";
        document.Sections.Add(new PresentSection { Name = "Opening" });
        var slide = document.Slides[0];
        slide.Title = "Stable slide";
        slide.SpeakerNotes = "Notes with a decomposed accent: e\u0301 and emoji 👩🏽‍💻";
        slide.Hidden = true;
        slide.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.Image,
            AssetId = sourceAsset,
            AlternativeText = "A sample illustration",
            Order = 1
        });
        slide.Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.Chart,
            AlternativeText = "Quarterly results",
            Order = 2
        });

        var destination = Path.Combine(_paths.DataDirectory, "round-trip.9to1p");
        var exporter = new PresentPptxExportService();
        var exportResult = await exporter.ExportWithReportAsync(document, destination, CancellationToken.None);
        Assert.Empty(exportResult.CompatibilityReport.Issues);
        Assert.True(File.Exists(destination));

        await using var package = File.OpenRead(destination);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: false);
        Assert.NotNull(archive.GetEntry("manifest.json"));
        Assert.NotNull(archive.GetEntry("presentation.json"));
        Assert.Single(archive.Entries, entry => entry.FullName.StartsWith("assets/", StringComparison.Ordinal));

        var imported = await new PresentPptxImportService(_paths).ImportAsync(destination, CancellationToken.None);
        Assert.NotEqual(document.Id, imported.Id);
        Assert.Equal(document.Slides[0].Id, imported.Slides[0].Id);
        Assert.Equal(document.Slides[0].NotesId, imported.Slides[0].NotesId);
        Assert.Equal("Warm editorial", imported.Theme.Name);
        Assert.Equal("Stable slide", imported.Slides[0].Title);
        Assert.Equal(document.Slides[0].SpeakerNotes, imported.Slides[0].SpeakerNotes);
        Assert.True(imported.Slides[0].Hidden);
        Assert.Equal(PresentElementKind.Chart, imported.Slides[0].Elements.Single(element => element.Kind == PresentElementKind.Chart).Kind);

        var importedAsset = imported.Slides[0].Elements.Single(element => element.Kind == PresentElementKind.Image).AssetId;
        Assert.True(Path.IsPathFullyQualified(importedAsset));
        Assert.Equal(assetBytes, await File.ReadAllBytesAsync(importedAsset));

        var repository = new PresentRepository(_paths);
        var saved = await repository.SaveAsync(imported, "Imported native package", CancellationToken.None);
        var reopened = await repository.LoadAsync(imported.Id, CancellationToken.None);
        Assert.NotNull(reopened);
        Assert.Equal(imported.Id, reopened!.Id);
        Assert.Equal(importedAsset, reopened.Slides[0].Elements.Single(element => element.Kind == PresentElementKind.Image).AssetId);
        Assert.True(File.Exists(saved.CurrentPath));
    }

    [Fact]
    public async Task Native_package_refuses_to_omit_an_unavailable_asset()
    {
        var document = PresentDocument.Create("Missing asset");
        document.Slides[0].Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.Image,
            AssetId = Path.Combine(_paths.DataDirectory, "missing.png")
        });
        var destination = Path.Combine(_paths.DataDirectory, "missing.9to1p");

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            new PresentPptxExportService().ExportAsync(document, destination, CancellationToken.None));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.EnumerateFiles(_paths.DataDirectory, "*.tmp"));
    }

    private static XDocument ReadXml(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path) ?? throw new InvalidDataException($"Missing {path}");
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    public void Dispose() => _paths.Dispose();

    private sealed class PresentTestPaths : IAppPaths, IDisposable
    {
        public PresentTestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "haven-present-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
        }

        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
