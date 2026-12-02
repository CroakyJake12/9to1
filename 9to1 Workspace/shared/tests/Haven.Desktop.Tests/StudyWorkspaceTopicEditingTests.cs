using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Spaces;
using Haven.Desktop.Views.Pages.Study;
using Haven.Infrastructure;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class StudyWorkspaceTopicEditingTests
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Add_and_rename_round_trip_through_the_canonical_database_without_changing_topic_evidence()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject();
        var original = await repository.CreateSubjectAsync(subject, _token);
        original = original with { Name = "Original topic", TopicGroup = "Pure", SortOrder = 7,
            StructureJson = """{"sections":[{"id":"stable-section"}],"attempts":[{"id":"retained-answer","score":4}],"havenStudy":{"rag":"amber","sessions":[]}}""" };
        await repository.UpsertLessonAsync(original, _token);
        var addTarget = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var request = new StudyTopicEditRequest(addTarget, Guid.NewGuid(), "  Vectors  ", "  Mechanics  ", DateTimeOffset.UtcNow);
        var added = await StudyTopicEditing.SaveAsync(repository, request, Ready, _token);
        var replay = await StudyTopicEditing.SaveAsync(repository, request, Ready, _token);
        Assert.Equal(added, replay);
        Assert.Equal("Vectors", added.Name);
        Assert.Equal("Mechanics", added.TopicGroup);
        Assert.Equal("{}", added.StructureJson);
        Assert.Equal(8, added.SortOrder);
        Assert.Equal(original, (await repository.GetLessonsAsync(subject.Id, _token)).Single(row => row.Id == original.Id));

        var renameTarget = new StudyWorkspaceIntent(2, StudyWorkspaceRoute.RenameTopic, subject.Id, original.Id)
            { OriginalSubject = subject, OriginalTopic = original };
        var renamed = await StudyTopicEditing.SaveAsync(repository,
            new(renameTarget, original.Id, "Algebraic fractions", original.TopicGroup, DateTimeOffset.UtcNow), Ready, _token);
        Assert.Equal(original with { Name = renamed.Name, UpdatedAt = renamed.UpdatedAt }, renamed);
        Assert.Equal(original.StructureJson, renamed.StructureJson);
        var reopened = new ContainerRepository(new SqliteDatabase(paths));
        var durable = await reopened.GetLessonsAsync(subject.Id, _token);
        Assert.Equal(2, durable.Count);
        Assert.Equal(renamed, durable.Single(row => row.Id == original.Id));
        Assert.Equal(added, durable.Single(row => row.Id == added.Id));
    }

    [Fact]
    public async Task Rename_rejects_newer_saved_evidence_and_subject_revision_without_overwriting_it()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); var original = await repository.CreateSubjectAsync(subject, _token);
        var target = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.RenameTopic, subject.Id, original.Id)
            { OriginalSubject = subject, OriginalTopic = original };
        var newer = original with { StructureJson = """{"attempts":[{"id":"newer"}]}""", UpdatedAt = original.UpdatedAt.AddMinutes(1) };
        await repository.UpsertLessonAsync(newer, _token);
        var edit = new StudyTopicEditRequest(target, original.Id, "Changed label", "", DateTimeOffset.UtcNow);
        var stale = await Assert.ThrowsAsync<StudyTopicEditRefusal>(() => StudyTopicEditing.SaveAsync(repository, edit, Ready, _token));
        Assert.Contains("changed", stale.Message);
        Assert.Equal(newer, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
        await repository.UpsertAsync(subject with { Name = "Changed subject", UpdatedAt = subject.UpdatedAt.AddMinutes(1) }, _token);
        var staleSubject = await Assert.ThrowsAsync<StudyTopicEditRefusal>(() => StudyTopicEditing.SaveAsync(repository, edit, Ready, _token));
        Assert.Contains("subject changed", staleSubject.Message);
        Assert.Equal(newer, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
    }

    [Fact]
    public async Task Rename_keeps_evidence_and_order_saved_during_the_final_ownership_check()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); var original = await repository.CreateSubjectAsync(subject, _token);
        var target = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.RenameTopic, subject.Id, original.Id)
            { OriginalSubject = subject, OriginalTopic = original };
        var newer = original with { StructureJson = """{"attempts":[{"id":"concurrent-evidence"}]}""",
            TopicGroup = "Updated section", SortOrder = 12, UpdatedAt = DateTimeOffset.UtcNow };
        var checks = 0;
        async Task Demand(CancellationToken token)
        {
            if (++checks == 2) await repository.UpsertLessonAsync(newer, token);
        }
        var saved = await StudyTopicEditing.SaveAsync(repository,
            new(target, original.Id, "Renamed safely", original.TopicGroup, DateTimeOffset.UtcNow), Demand, _token);
        Assert.Equal(newer with { Name = "Renamed safely", UpdatedAt = saved.UpdatedAt }, saved);
        Assert.Equal(saved, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
    }

    [Fact]
    public async Task Ownership_loss_after_reads_prevents_add_from_writing()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); await repository.CreateSubjectAsync(subject, _token);
        var target = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var checks = 0;
        Task Demand(CancellationToken _) => ++checks == 1 ? Task.CompletedTask
            : Task.FromException(new InvalidOperationException("The original subject owner changed."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StudyTopicEditing.SaveAsync(repository,
            new(target, Guid.NewGuid(), "Must not save", "", DateTimeOffset.UtcNow), Demand, _token));
        Assert.Single(await repository.GetLessonsAsync(subject.Id, _token));
    }

    [Fact]
    public async Task Import_preview_retains_existing_identity_and_new_rows_are_durable_and_retryable()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject();
        var original = (await repository.CreateSubjectAsync(subject, _token)) with
        { Name = "Vectors", TopicGroup = "Pure", StructureJson = """{"attempts":[{"id":"retained"}]}""" };
        await repository.UpsertLessonAsync(original, _token);
        var intent = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var preview = await StudyTopicImport.PreviewAsync(repository, intent,
            "Pure > vectors\nMechanics > Forces\nStatistics > Probability > Trees", Ready, _token);
        Assert.Same(intent, preview.Intent);
        Assert.Equal(original.Id, preview.Rows[0].Id);
        Assert.True(preview.Rows[0].Existing);
        Assert.Equal("Statistics > Probability", preview.Rows[2].Section);
        Assert.Single(await repository.GetLessonsAsync(subject.Id, _token));
        var acknowledgements = new HashSet<Guid>();
        await StudyTopicImport.CommitAsync(repository, preview, acknowledgements, id => acknowledgements.Add(id), Ready, _token);
        Assert.Equal(2, acknowledgements.Count);
        var reopened = new ContainerRepository(new SqliteDatabase(paths));
        var records = await reopened.GetLessonsAsync(subject.Id, _token);
        Assert.Equal(3, records.Count);
        Assert.Equal(original, Assert.Single(records, row => row.Id == original.Id));
        Assert.All(records.Where(row => row.Id != original.Id), row => Assert.Equal("{}", row.StructureJson));
        // Simulate loss of the entire acknowledgement set after a completed write.
        acknowledgements.Clear();
        await StudyTopicImport.CommitAsync(reopened, preview, acknowledgements, id => acknowledgements.Add(id), Ready, _token);
        Assert.Equal(2, acknowledgements.Count);
        Assert.Equal(records, await reopened.GetLessonsAsync(subject.Id, _token));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("Pure > ")]
    [InlineData("Pure > Vectors\npure > vectors")]
    [InlineData("Pure > > Vectors")]
    public async Task Import_rejects_invalid_hierarchy_without_writing(string text)
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); var original = await repository.CreateSubjectAsync(subject, _token);
        var intent = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        await Assert.ThrowsAsync<StudyTopicEditRefusal>(() => StudyTopicImport.PreviewAsync(repository, intent, text, Ready, _token));
        Assert.Equal(original, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
    }

    [Fact]
    public async Task Import_partial_acknowledgement_retains_newer_evidence_and_reuses_the_reviewed_ids()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); await repository.CreateSubjectAsync(subject, _token);
        var intent = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var preview = await StudyTopicImport.PreviewAsync(repository, intent, "New one\nNew two", Ready, _token);
        var acknowledged = new HashSet<Guid>();
        Task Demand(CancellationToken token) => acknowledged.Count == 0 ? Ready(token) :
            Task.FromException(new StudyTopicEditRefusal("Original view changed."));
        await Assert.ThrowsAsync<StudyTopicEditRefusal>(() =>
            StudyTopicImport.CommitAsync(repository, preview, acknowledged, id => acknowledged.Add(id), Demand, _token));
        Assert.Equal(preview.Rows[0].Id, Assert.Single(acknowledged));
        var saved = Assert.Single(await repository.GetLessonsAsync(subject.Id, _token), row => row.Id == preview.Rows[0].Id);
        var newer = saved with { StructureJson = """{"attempts":[{"id":"new evidence"}]}""", UpdatedAt = saved.UpdatedAt.AddMinutes(1) };
        await repository.UpsertLessonAsync(newer, _token);
        await StudyTopicImport.CommitAsync(repository, preview, acknowledged, id => acknowledged.Add(id), Ready, _token);
        var rows = await repository.GetLessonsAsync(subject.Id, _token);
        Assert.Equal(3, rows.Count);
        Assert.Equal(newer, Assert.Single(rows, row => row.Id == saved.Id));
        Assert.Contains(rows, row => row.Id == preview.Rows[1].Id);
    }

    [Fact]
    public async Task Import_refuses_changed_mapping_before_creating_any_other_reviewed_rows()
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); var original = await repository.CreateSubjectAsync(subject, _token);
        var intent = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var preview = await StudyTopicImport.PreviewAsync(repository, intent, "First new\nSecond new", Ready, _token);
        var conflicting = original with { Name = "Second new", TopicGroup = "" };
        await repository.UpsertLessonAsync(conflicting, _token);
        var acknowledged = new HashSet<Guid>();
        await Assert.ThrowsAsync<StudyTopicEditRefusal>(() =>
            StudyTopicImport.CommitAsync(repository, preview, acknowledged, id => acknowledged.Add(id), Ready, _token));
        Assert.Empty(acknowledged);
        Assert.Equal(conflicting, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reviewed_import_checks_mapping_and_subject_again_inside_the_create_transaction(bool changeSubject)
    {
        using var paths = new StudyPaths();
        var database = new SqliteDatabase(paths); await database.InitializeAsync(_token);
        var repository = new ContainerRepository(database);
        var subject = Subject(); var original = await repository.CreateSubjectAsync(subject, _token);
        var intent = new StudyWorkspaceIntent(1, StudyWorkspaceRoute.AddTopic, subject.Id) { OriginalSubject = subject };
        var preview = await StudyTopicImport.PreviewAsync(repository, intent, "Pure > New topic", Ready, _token);
        var acknowledged = new HashSet<Guid>();
        var other = new ContainerRepository(new SqliteDatabase(paths));
        var conflicting = original with { TopicGroup = " pure ", Name = "NEW TOPIC" };
        var checks = 0;
        async Task Demand(CancellationToken token)
        {
            if (++checks != 4) return;
            // Runs after the import service's final read, but before the actual SQLite create.
            if (changeSubject)
                await other.UpsertAsync(subject with { Name = "Revised subject", UpdatedAt = subject.UpdatedAt.AddMinutes(1) }, token);
            else await other.UpsertLessonAsync(conflicting, token);
        }
        await Assert.ThrowsAsync<StudyTopicEditRefusal>(() =>
            StudyTopicImport.CommitAsync(repository, preview, acknowledged, id => acknowledged.Add(id), Demand, _token));
        Assert.Empty(acknowledged);
        Assert.Equal(changeSubject ? original : conflicting, Assert.Single(await repository.GetLessonsAsync(subject.Id, _token)));
    }

    [AvaloniaTheory]
    [InlineData(400, 700)]
    [InlineData(1000, 760)]
    public async Task Authored_import_reviews_real_mappings_invalidates_edited_preview_and_commits_only_after_confirmation(int width, int height)
    {
        await using var rig = await Rig.CreateAsync(width, height, _token);
        await rig.ActivateAsync(Find<Button>(rig.View, "study-import-open"));
        var field = Find<TextBox>(rig.View, "study-import-text");
        field.Text = "Pure > ";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-import-preview"));
        Assert.Contains("Line 1", Find<TextBlock>(rig.View, "study-import-error").Text);
        Assert.Equal("Pure > ", field.Text);
        Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token));
        field.Text = "Pure > Algebra\nMechanics > Forces";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-import-preview"));
        Assert.True(Find<Button>(rig.View, "study-import-commit").IsEffectivelyEnabled);
        Assert.Contains(rig.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Existing topic retained");
        Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token));
        Assert.True(rig.View.TryGetValue("study.importPreview", out var retiredPreview));
        field.Text = "Pure > Algebra\nMechanics > Motion";
        Assert.DoesNotContain(rig.View.GetVisualDescendants().OfType<Button>(), button =>
            AutomationProperties.GetAutomationId(button) == "study-import-commit" && button.IsEffectivelyVisible && button.IsAttachedToVisualTree());
        await rig.ActivateAsync(Find<Button>(rig.View, "study-import-preview"));
        await rig.View.DispatchAsync("study.import.commit", retiredPreview, _token);
        Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token));
        await rig.CaptureAsync("study-import-review-" + width);
        await rig.ActivateAsync(Find<Button>(rig.View, "study-import-commit"));
        var rows = await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token);
        Assert.Equal(2, rows.Count);
        Assert.Equal(rig.Original, Assert.Single(rows, row => row.Id == rig.Original.Id));
        var saved = Assert.Single(rows, row => row.Id != rig.Original.Id);
        Assert.Equal("Motion", saved.Name); Assert.Equal("Mechanics", saved.TopicGroup);
        Assert.Equal("{}", saved.StructureJson);
        Assert.False(rig.View.HasDraft);
        Assert.Contains("Import saved", Find<TextBlock>(rig.View, "study-topic-status").Text);
    }

    [AvaloniaTheory]
    [InlineData(400, 700)]
    [InlineData(1000, 760)]
    public async Task Authored_add_form_retains_invalid_input_then_saves_a_real_unassessed_topic(int width, int height)
    {
        await using var rig = await Rig.CreateAsync(width, height, _token);
        Find<TextBox>(rig.View, "study-topic-section").Text = "Pure";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        Assert.Contains("Enter a topic name", Find<TextBlock>(rig.View, "study-topic-status").Text);
        Assert.Equal("Pure", Find<TextBox>(rig.View, "study-topic-section").Text);
        Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token));

        Find<TextBox>(rig.View, "study-topic-name").Text = "Vectors";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        var added = (await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)).Single(topic => topic.Name == "Vectors");
        Assert.Equal("Pure", added.TopicGroup); Assert.Equal("{}", added.StructureJson);
        Assert.Equal("", Find<TextBox>(rig.View, "study-topic-name").Text);
        Assert.Equal("", Find<TextBox>(rig.View, "study-topic-section").Text);
        Assert.Contains("Not assessed", Find<TextBlock>(rig.View, "study-topic-status").Text);
        Assert.False(rig.View.HasDraft); Assert.Equal(0, rig.NavigationCalls);
        await rig.CaptureAsync("study-topic-added-" + width);
    }

    [AvaloniaTheory]
    [InlineData(400, 700)]
    [InlineData(1000, 760)]
    public async Task Rename_dialog_is_focused_validates_and_retains_the_same_topic_records(int width, int height)
    {
        await using var rig = await Rig.CreateAsync(width, height, _token);
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename"));
        Assert.True(rig.View.IsRenaming);
        var field = Find<TextBox>(rig.View, "study-topic-rename-name");
        Assert.True(field.IsFocused); Assert.Equal(rig.Original.Name, field.Text);
        var card = Find<Control>(rig.View, "study-topic-rename-dialog");
        Assert.InRange(card.Bounds.Width, 1, width - 31);
        AssertReachable(rig.Window, Find<Button>(rig.View, "study-topic-rename-save"));
        field.Text = " ";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename-save"));
        Assert.True(rig.View.IsRenaming);
        Assert.Equal(" ", field.Text);
        Assert.Contains("Enter a topic name", Find<TextBlock>(rig.View, "study-topic-rename-error").Text);
        Assert.Equal(rig.Original, Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)));

        field.Text = "Renamed topic";
        await rig.CaptureAsync("study-topic-rename-" + width);
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename-save"));
        Assert.False(rig.View.IsRenaming);
        var saved = Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token));
        Assert.Equal(rig.Original with { Name = "Renamed topic", UpdatedAt = saved.UpdatedAt }, saved);
        Assert.Equal(0, rig.NavigationCalls);
    }

    [AvaloniaFact]
    public async Task Enter_in_authored_topic_inputs_adds_and_renames_the_exact_saved_records()
    {
        await using var rig = await Rig.CreateAsync(400, 700, _token);
        var name = Find<TextBox>(rig.View, "study-topic-name");
        name.Text = "Keyboard topic";
        Find<TextBox>(rig.View, "study-topic-section").Text = "Keyboard section";
        name.BringIntoView(); await rig.SettleAsync();
        Assert.True(name.Focus());
        Assert.Same(name, rig.Window.FocusManager!.GetFocusedElement());

        // Exercise the authored Input SubmitAction through the native key route;
        // neither the Add button nor the view dispatcher submits this request.
        rig.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        rig.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await rig.View.CaptureActionSettlement().WaitAsync(TimeSpan.FromSeconds(15), _token);
        await rig.SettleAsync();

        var afterAdd = await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token);
        Assert.Equal(2, afterAdd.Count);
        var added = Assert.Single(afterAdd, topic => topic.Name == "Keyboard topic");
        Assert.Equal("Keyboard section", added.TopicGroup);
        Assert.Equal("{}", added.StructureJson);
        Assert.Equal(rig.Original, Assert.Single(afterAdd, topic => topic.Id == rig.Original.Id));
        var addRequest = Assert.Single(rig.TopicRequests);
        Assert.Equal(StudyWorkspaceRoute.AddTopic, addRequest.Intent.Route);
        Assert.Equal(added.Id, addRequest.TopicId);
        Assert.Equal("", Find<TextBox>(rig.View, "study-topic-name").Text);
        Assert.Equal("", Find<TextBox>(rig.View, "study-topic-section").Text);
        Assert.False(rig.View.HasDraft);

        var opener = rig.View.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Rename " + rig.Original.Name);
        await rig.ActivateAsync(opener);
        var rename = Find<TextBox>(rig.View, "study-topic-rename-name");
        Assert.Same(rename, rig.Window.FocusManager!.GetFocusedElement());
        Assert.Equal(rig.Original.Name, rename.Text);
        rename.Text = "Keyboard renamed topic";
        rig.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        rig.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await rig.View.CaptureActionSettlement().WaitAsync(TimeSpan.FromSeconds(15), _token);
        await rig.SettleAsync();

        Assert.False(rig.View.IsRenaming);
        Assert.Equal(2, rig.TopicRequests.Count);
        Assert.Equal(StudyWorkspaceRoute.RenameTopic, rig.TopicRequests[1].Intent.Route);
        Assert.Equal(rig.Original.Id, rig.TopicRequests[1].TopicId);
        var afterRename = await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token);
        Assert.Equal(2, afterRename.Count);
        var saved = Assert.Single(afterRename, topic => topic.Id == rig.Original.Id);
        Assert.Equal(rig.Original with { Name = "Keyboard renamed topic", UpdatedAt = saved.UpdatedAt }, saved);
        Assert.Equal(added, Assert.Single(afterRename, topic => topic.Id == added.Id));
        Assert.Equal(0, rig.NavigationCalls);
    }

    [AvaloniaFact]
    public async Task Rename_keyboard_cycles_both_directions_and_escape_restores_the_exact_opener_without_saving()
    {
        await using var rig = await Rig.CreateAsync(400, 700, _token);
        var opener = Find<Button>(rig.View, "study-topic-rename");
        await rig.ActivateAsync(opener);
        var dialog = Find<Control>(rig.View, "study-topic-rename-dialog");
        var name = Find<TextBox>(rig.View, "study-topic-rename-name");
        name.Text = "Unsaved keyboard draft";
        Control[] cycle = [name, Find<Button>(rig.View, "study-topic-rename-save"),
            Find<Button>(rig.View, "study-topic-rename-cancel"), Find<Button>(rig.View, "study-topic-rename-close")];
        Assert.Same(name, rig.Window.FocusManager!.GetFocusedElement());
        Assert.False(Find<Control>(rig.View, "study-workspace-content").IsEffectivelyEnabled);
        Assert.All(cycle, control => Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled));

        foreach (var reverse in new[] { false, true })
        {
            var modifiers = reverse ? RawInputModifiers.Shift : RawInputModifiers.None;
            for (var step = 1; step <= cycle.Length; step++)
            {
                rig.Window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                rig.Window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                await rig.SettleAsync();
                var expected = cycle[(reverse ? cycle.Length - step : step) % cycle.Length];
                var focused = Assert.IsAssignableFrom<Control>(rig.Window.FocusManager!.GetFocusedElement());
                Assert.Same(expected, focused);
                Assert.True(dialog.IsVisualAncestorOf(focused));
                Assert.True(rig.View.IsRenaming);
                Assert.False(opener.IsFocused);
            }
        }

        Assert.Equal("Unsaved keyboard draft", name.Text);
        rig.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        rig.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await rig.SettleAsync();
        Assert.False(rig.View.IsRenaming);
        Assert.Same(opener, rig.Window.FocusManager!.GetFocusedElement());
        Assert.True(opener.IsFocused);
        Assert.Empty(rig.TopicRequests);
        Assert.Equal(rig.Original, Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)));
        Assert.Equal(0, rig.NavigationCalls);
    }

    [AvaloniaTheory]
    [InlineData("escape")]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("backdrop")]
    public async Task Rename_dismissal_keeps_the_saved_topic_and_returns_keyboard_focus(string action)
    {
        await using var rig = await Rig.CreateAsync(900, 720, _token);
        var origin = Find<Button>(rig.View, "study-topic-rename");
        await rig.ActivateAsync(origin);
        Find<TextBox>(rig.View, "study-topic-rename-name").Text = "Unsaved rename";
        // Tab cannot enter the disabled underlying subject workspace.
        rig.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        rig.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await rig.SettleAsync();
        Assert.True(Find<Control>(rig.View, "study-topic-rename-dialog").IsVisualAncestorOf(
            Assert.IsAssignableFrom<Visual>(rig.Window.FocusManager!.GetFocusedElement())));
        if (action == "escape")
        {
            rig.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            rig.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await rig.SettleAsync();
        }
        else await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename-" + action), action == "backdrop");
        Assert.False(rig.View.IsRenaming);
        Assert.True(origin.IsFocused);
        Assert.Equal(rig.Original, Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)));
    }

    [AvaloniaFact]
    public async Task Stale_rename_view_keeps_the_entered_label_without_saving()
    {
        await using var rig = await Rig.CreateAsync(900, 720, _token);
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename"));
        Find<TextBox>(rig.View, "study-topic-rename-name").Text = "Useful unsaved label";
        await rig.RefreshAsync();
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-rename-save"));
        Assert.True(rig.View.IsRenaming);
        Assert.Equal("Useful unsaved label", Find<TextBox>(rig.View, "study-topic-rename-name").Text);
        Assert.Contains("older subject view", Find<TextBlock>(rig.View, "study-topic-rename-error").Text);
        Assert.Equal(rig.Original, Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)));
    }

    [AvaloniaFact]
    public async Task Lost_add_acknowledgement_retains_the_draft_and_retry_does_not_duplicate_the_saved_topic()
    {
        await using var rig = await Rig.CreateAsync(900, 720, _token);
        rig.LoseNextAcknowledgement = true;
        Find<TextBox>(rig.View, "study-topic-name").Text = "Retained topic";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        Assert.Equal("Retained topic", Find<TextBox>(rig.View, "study-topic-name").Text);
        Assert.Contains("acknowledgement", Find<TextBlock>(rig.View, "study-topic-status").Text);
        var persisted = (await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)).Single(topic => topic.Name == "Retained topic");
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        var retried = (await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)).Single(topic => topic.Name == "Retained topic");
        Assert.Equal(persisted, retried);
        Assert.False(rig.View.HasDraft);
    }

    [AvaloniaFact]
    public async Task Lost_add_acknowledgement_then_topic_move_refuses_retry_without_losing_the_draft_or_moved_records()
    {
        await using var rig = await Rig.CreateAsync(900, 720, _token);
        rig.LoseNextAcknowledgement = true;
        Find<TextBox>(rig.View, "study-topic-name").Text = "Retained topic";
        Find<TextBox>(rig.View, "study-topic-section").Text = "Initial section";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        var persisted = (await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)).Single(topic => topic.Name == "Retained topic");
        var request = Assert.Single(rig.TopicRequests);
        var destination = Subject() with { Name = "Destination subject" };
        await rig.Repository.CreateSubjectAsync(destination, _token);
        var moved = persisted with { SubjectId = destination.Id, TopicGroup = "Moved section", SortOrder = 23,
            StructureJson = """{"attempts":[{"id":"retained-after-move","score":5}]}""",
            UpdatedAt = persisted.UpdatedAt.AddMinutes(1) };
        // Simulate a completed move/evidence write by another owner after the Add
        // committed but before this view received its acknowledgement.
        await rig.Repository.UpsertLessonAsync(moved, _token);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
            Assert.Equal("Retained topic", Find<TextBox>(rig.View, "study-topic-name").Text);
            Assert.Equal("Initial section", Find<TextBox>(rig.View, "study-topic-section").Text);
            Assert.Contains("draft is retained", Find<TextBlock>(rig.View, "study-topic-status").Text);
            Assert.True(rig.View.HasDraft);
            Assert.Equal(rig.Original, Assert.Single(await rig.Repository.GetLessonsAsync(rig.Subject.Id, _token)));
            Assert.Equal(moved, (await rig.Repository.GetLessonsAsync(destination.Id, _token)).Single(topic => topic.Id == moved.Id));
        }
        Assert.Equal(3, rig.TopicRequests.Count);
        Assert.All(rig.TopicRequests, retried =>
        {
            Assert.Equal(request.TopicId, retried.TopicId);
            Assert.Equal(request.RequestedAt, retried.RequestedAt);
        });
    }

    [AvaloniaFact]
    public async Task Manually_erasing_add_fields_releases_old_subject_affinity()
    {
        await using var rig = await Rig.CreateAsync(900, 720, _token);
        Find<TextBox>(rig.View, "study-topic-name").Text = "Draft in A";
        Find<TextBox>(rig.View, "study-topic-section").Text = "Section in A";
        Find<TextBox>(rig.View, "study-topic-name").Text = "";
        Find<TextBox>(rig.View, "study-topic-section").Text = "";
        Assert.False(rig.View.HasDraft);
        var other = Subject() with { Name = "Subject B" };
        await rig.Repository.CreateSubjectAsync(other, _token);
        rig.Subject = other; await rig.RefreshAsync();
        Find<TextBox>(rig.View, "study-topic-name").Text = "Topic in B";
        await rig.ActivateAsync(Find<Button>(rig.View, "study-topic-add"));
        Assert.Contains(await rig.Repository.GetLessonsAsync(other.Id, _token), topic => topic.Name == "Topic in B");
        Assert.False(rig.View.HasDraft);
    }

    private static Task Ready(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static ContainerDefinition Subject()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), HavenMode.Study, "Maths", null, "", "", now, now);
    }
    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
    private static void AssertReachable(Window window, Control control)
    {
        var point = control.TranslatePoint(default, window); Assert.NotNull(point);
        Assert.True(control.IsEffectivelyVisible);
        Assert.InRange(point.Value.X, 0, window.Bounds.Width);
        Assert.InRange(point.Value.Y, 0, window.Bounds.Height);
        Assert.InRange(point.Value.Y + control.Bounds.Height, 0, window.Bounds.Height + 1);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly StudyPaths _paths;
        private readonly CancellationToken _token;
        private long _generation;
        internal ContainerRepository Repository { get; }
        internal ContainerDefinition Subject { get; set; }
        internal Lesson Original { get; }
        internal StudyWorkspaceView View { get; private set; } = null!;
        internal Window Window { get; private set; } = null!;
        internal bool Current = true, LoseNextAcknowledgement;
        internal int NavigationCalls;
        internal List<StudyTopicEditRequest> TopicRequests { get; } = [];
        private Rig(StudyPaths paths, ContainerRepository repository, ContainerDefinition subject, Lesson original, CancellationToken token)
        { _paths = paths; Repository = repository; Subject = subject; Original = original; _token = token; }
        internal static async Task<Rig> CreateAsync(int width, int height, CancellationToken token)
        {
            var paths = new StudyPaths();
            var database = new SqliteDatabase(paths); await database.InitializeAsync(token);
            var repository = new ContainerRepository(database); var subject = StudyWorkspaceTopicEditingTests.Subject();
            var original = await repository.CreateSubjectAsync(subject, token);
            original = original with { Name = "Algebra", TopicGroup = "Pure",
                StructureJson = """{"attempts":[{"id":"retained"}],"havenStudy":{"rag":"amber","sessions":[]}}""" };
            await repository.UpsertLessonAsync(original, token);
            var rig = new Rig(paths, repository, subject, original, token);
            var snapshot = await rig.SnapshotAsync();
            rig.View = new(snapshot, (_, _, _) => { rig.NavigationCalls++; return Task.CompletedTask; },
                () => rig.Current, () => rig.Current, rig.SaveAsync, rig.ImportAsync);
            rig.Window = new() { Width = width, Height = height, Content = rig.View };
            try
            {
                rig.Window.Show(); rig.Window.Activate();
                var availability = await rig.View.ShowAsync(SpacesHomePage.ImmediateReadinessInstance, token).WaitAsync(TimeSpan.FromSeconds(15), token);
                Assert.Equal(CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready, availability.State);
                await rig.SettleAsync(); return rig;
            }
            catch { await rig.DisposeAsync(); throw; }
        }
        private async Task<StudyWorkspaceSnapshot> SnapshotAsync()
        {
            var generation = ++_generation;
            var topics = await Repository.GetLessonsAsync(Subject.Id, _token);
            return new(generation, Subject.Name, "Recorded topics", "No topics yet.", false, false,
                topics.Select(topic => StudyWorkspaceProjection.Topic(generation, Subject, topic) with
                { Rename = new(generation, StudyWorkspaceRoute.RenameTopic, Subject.Id, topic.Id)
                    { OriginalSubject = Subject, OriginalTopic = topic } }).ToArray(),
                new(generation, StudyWorkspaceRoute.StartSession, Subject.Id), new(generation, StudyWorkspaceRoute.CreateSubject))
            { AddTopic = new(generation, StudyWorkspaceRoute.AddTopic, Subject.Id) { OriginalSubject = Subject } };
        }
        internal async Task RefreshAsync() { View.Update(await SnapshotAsync()); await SettleAsync(); }
        private async Task SaveAsync(StudyTopicEditRequest request, CancellationToken token)
        {
            TopicRequests.Add(request);
            Task Demand(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Current || !View.Owns(request.Intent) || request.Intent.SubjectId != Subject.Id)
                    throw new InvalidOperationException("The original Study view changed.");
                return Task.CompletedTask;
            }
            var saved = await StudyTopicEditing.SaveAsync(Repository, request, Demand, token);
            if (LoseNextAcknowledgement)
            { LoseNextAcknowledgement = false; throw new IOException("The save acknowledgement was lost. The draft is retained."); }
            View.AcknowledgeTopicSaved(request, saved); View.Update(await SnapshotAsync());
        }
        private async Task ImportAsync(StudyTopicImportRequest request, CancellationToken token)
        {
            Task Demand(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Current || !View.OwnsImport(request) || request.Intent.SubjectId != Subject.Id)
                    throw new InvalidOperationException("The original Study import view changed.");
                return Task.CompletedTask;
            }
            if (request.Preview is null)
                View.PublishImportPreview(request, await StudyTopicImport.PreviewAsync(Repository, request.Intent, request.Text, Demand, token));
            else
            {
                await StudyTopicImport.CommitAsync(Repository, request.Preview, View.ImportAcknowledgements,
                    id => View.AcknowledgeImportRow(request, id), Demand, token);
                await Demand(token);
                View.CompleteImport(request); View.Update(await SnapshotAsync());
            }
        }
        internal async Task ActivateAsync(Button button, bool backdrop = false)
        {
            button.BringIntoView(); await SettleAsync(); Assert.True(button.IsEffectivelyEnabled);
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR")))
            {
                var origin = button.TranslatePoint(default, Window); Assert.NotNull(origin);
                var point = backdrop ? new Point(4, 4) : origin.Value + new Vector(button.Bounds.Width / 2, button.Bounds.Height / 2);
                var hit = Window.InputHitTest(point) as Visual;
                Assert.True(ReferenceEquals(hit, button) || hit is not null && button.IsVisualAncestorOf(hit));
                Window.MouseMove(point); Window.MouseDown(point, MouseButton.Left); Window.MouseUp(point, MouseButton.Left);
            }
            else
            {
                Assert.True(button.Focus());
                Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }
            await View.CaptureActionSettlement().WaitAsync(TimeSpan.FromSeconds(15), _token);
            await SettleAsync();
        }
        internal async Task SettleAsync()
        {
            for (var pass = 0; pass < 3; pass++)
            { Dispatcher.UIThread.RunJobs(); Window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(1, _token); }
        }
        internal async Task CaptureAsync(string name)
        {
            var directory = Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return;
            await SettleAsync(); using var frame = Window.CaptureRenderedFrame(); Assert.NotNull(frame);
            Directory.CreateDirectory(directory); frame.Save(Path.Combine(directory, name + ".png"));
        }
        public async ValueTask DisposeAsync()
        {
            if (View is not null) await View.CloseAsync().WaitAsync(TimeSpan.FromSeconds(15), _token);
            if (Window is not null) { Window.Content = null; Window.Close(); }
            _paths.Dispose();
        }
    }

    private sealed class StudyPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "haven-study-topic-tests-" + Guid.NewGuid().ToString("N"));
        public StudyPaths() => Directory.CreateDirectory(DataDirectory);
        public string DatabasePath => Path.Combine(DataDirectory, "study.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
        public void Dispose() { try { Directory.Delete(DataDirectory, true); } catch (IOException) { } }
    }
}
