using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Study;

internal enum StudyWorkspaceRoute { Overview, Subjects, Progress, RevisionBank, Planner, Subject, StartSession, CreateSubject, AddTopic, RenameTopic, RateConfidence, PlanAssignment, PlanRevision, PlanDeadline, PlanComplete }
internal sealed record StudyWorkspaceIntent(long Generation, StudyWorkspaceRoute Route, Guid? SubjectId = null, Guid? LessonId = null)
{
    internal ContainerDefinition? OriginalSubject { get; init; }
    internal PlannerStudyAssignment? OriginalAssignment { get; init; }
    internal PlannerCollection? OriginalList { get; init; }
    internal Lesson? OriginalTopic { get; init; }
    internal int? Rating { get; init; }
    internal int PreviousRating { get; init; }
    internal StudyWorkspaceRoute ReturnRoute { get; init; }
}
internal sealed record StudyWorkspaceRow(string Id, string Title, string Detail, string OpenLabel, StudyWorkspaceIntent? Intent)
{
    internal StudyWorkspaceIntent? Rename { get; init; }
    internal StudyWorkspaceIntent? EditDeadline { get; init; }
    internal StudyWorkspaceIntent? CompleteAssignment { get; init; }
    internal StudyWorkspaceIntent[] Ratings { get; init; } = [];
    internal string TopicName { get; init; } = "";
    internal string Section { get; init; } = "";
    internal int Stars { get; init; }
    internal StudyWorkspaceRow WithRating(long generation, StudyWorkspaceRoute route, int stars,
        ContainerDefinition subject, Lesson? lesson = null) => this with
    {
        Stars = stars,
        Ratings = Enumerable.Range(1, 5).Select(value =>
            new StudyWorkspaceIntent(generation, StudyWorkspaceRoute.RateConfidence, subject.Id, lesson?.Id)
            {
                OriginalTopic = lesson, OriginalSubject = subject, ReturnRoute = route,
                Rating = stars == value ? 0 : value, PreviousRating = stars
            }).ToArray()
    };
}
internal sealed record StudyWorkspaceSnapshot(long Generation, string Title, string Summary, string EmptyMessage,
    bool CanCreateSubject, bool UseCards, IReadOnlyList<StudyWorkspaceRow> Rows, StudyWorkspaceIntent NewSession, StudyWorkspaceIntent CreateSubject)
{
    internal StudyWorkspaceIntent? AddTopic { get; init; }
    internal StudyPlanningSnapshot? Planning { get; init; }
    internal bool ShowsProgress { get; init; }
    internal string? RecentActivity { get; init; }
    internal bool Owns(StudyWorkspaceIntent intent) => intent.Generation == Generation &&
        (ReferenceEquals(intent, NewSession) || ReferenceEquals(intent, CreateSubject) || ReferenceEquals(intent, AddTopic) ||
         ReferenceEquals(Planning?.Add, intent) || ReferenceEquals(Planning?.Revision, intent) || ReferenceEquals(Planning?.Refresh, intent) ||
         Rows.Any(row => ReferenceEquals(row.Intent, intent) || ReferenceEquals(row.Rename, intent) ||
             ReferenceEquals(row.EditDeadline, intent) || ReferenceEquals(row.CompleteAssignment, intent) ||
             row.Ratings.Any(choice => ReferenceEquals(choice, intent))));
}

internal sealed record StudyTopicEditRequest(StudyWorkspaceIntent Intent, Guid TopicId,
    string Name, string Section, DateTimeOffset RequestedAt);
internal sealed class StudyTopicEditRefusal(string message) : InvalidOperationException(message) { }

// The canonical repository owns both atomic topic writes. Add never replaces an
// existing identity, and Rename changes only the name and update time.
internal static class StudyTopicEditing
{
    internal static string? Validate(string name, string section) =>
        string.IsNullOrWhiteSpace(name) ? "Enter a topic name." :
        name.Trim().Length > 200 ? "Use a topic name of 200 characters or fewer." :
        section.Trim().Length > 200 ? "Use a section of 200 characters or fewer." : null;

    internal static async Task<Lesson> SaveAsync(IContainerRepository repository, StudyTopicEditRequest edit,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        var intent = edit.Intent;
        if (Validate(edit.Name, intent.Route == StudyWorkspaceRoute.RenameTopic ? "" : edit.Section) is { } validation)
            throw new StudyTopicEditRefusal(validation);
        var subject = intent.OriginalSubject;
        if (subject is null || subject.Id == Guid.Empty || subject.Id != intent.SubjectId ||
            subject.Mode != HavenMode.Study || subject.IsArchived || edit.TopicId == Guid.Empty ||
            intent.Route is not (StudyWorkspaceRoute.AddTopic or StudyWorkspaceRoute.RenameTopic))
            throw new StudyTopicEditRefusal("Reopen the subject before editing its topics.");
        if (repository is not IStudyTopicRepository topics)
            throw new StudyTopicEditRefusal("This subject store cannot safely edit topics. Its records are unchanged.");
        await demandCurrent(token);
        var subjects = await repository.GetByModeAsync(HavenMode.Study, token);
        if (subjects.SingleOrDefault(item => item.Id == subject.Id) != subject)
            throw new StudyTopicEditRefusal("The subject changed or is unavailable. Reopen it before saving.");
        var name = edit.Name.Trim();
        var section = edit.Section.Trim();
        if (intent.Route == StudyWorkspaceRoute.RenameTopic)
        {
            var original = intent.OriginalTopic;
            if (original is null || original.Id != edit.TopicId || original.SubjectId != subject.Id || intent.LessonId != original.Id)
                throw new StudyTopicEditRefusal("This rename does not identify the original topic.");
            var lessons = await repository.GetLessonsAsync(subject.Id, token);
            var current = lessons.SingleOrDefault(item => item.Id == edit.TopicId);
            // A lost acknowledgement can be retried without writing the same label
            // again or changing evidence saved since the first successful rename.
            if (current is not null && current.Name == name && original.Name != name)
            { await demandCurrent(token); return current; }
            if (current != original)
                throw new StudyTopicEditRefusal("The topic changed or was removed. Close this dialog and reopen Rename; your draft is retained here.");
            if (name == original.Name) { await demandCurrent(token); return original; }
            await demandCurrent(token);
            return await topics.RenameTopicAsync(subject.Id, original.Id, original.Name, name, DateTimeOffset.UtcNow, token)
                ?? throw new StudyTopicEditRefusal("The topic or subject changed before its name was saved. Your draft is retained; reopen Rename to review the current topic.");
        }
        else
        {
            if (intent.OriginalTopic is not null || intent.LessonId is not null)
                throw new StudyTopicEditRefusal("Reopen Add a topic for this subject.");
            // The store checks this stable identity globally in the same transaction
            // as its insert. A lost acknowledgement followed by a move or evidence
            // write must not recreate, reparent or overwrite the existing topic.
            await demandCurrent(token);
            return await topics.CreateTopicAsync(subject.Id, edit.TopicId, name, section, edit.RequestedAt, token)
                ?? throw new StudyTopicEditRefusal("The topic could not be added safely to this subject. Your draft is retained; reopen the subject to review its saved topics.");
        }
    }
}

// Authoring lives in StudyWorkspace.cui. This adapter provides typed values and
// delegates every command to the original Spaces session's serial work owner.
internal sealed partial class StudyWorkspaceView : UserControl, ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private readonly CuiSceneHost _host;
    private readonly Func<StudyWorkspaceIntent, string, CancellationToken, Task> _execute;
    private readonly Func<StudyTopicEditRequest, CancellationToken, Task>? _editTopic;
    private readonly Func<bool> _current;
    private readonly Func<bool> _lifetime;
    private readonly Haven.Desktop.Services.V10StudyService? _v10Study;
    private NineToOne.V10.Contracts.SpacesStudyView? _v10StudyView;
    private NineToOne.V10.Contracts.SpacesStudyAssessmentView? _v10StudyAssessment;
    private string _v10StudyMessage = "Canonical V10 Study contract has not loaded yet.";
    private bool _v10StudyBusy;
    private StudyWorkspaceSnapshot _snapshot;
    private string _subjectName = "";
    private string _topicName = "", _topicSection = "", _topicStatus = "", _renameName = "", _renameError = "";
    private Guid _newTopicId = Guid.NewGuid();
    private DateTimeOffset _topicRequestedAt = DateTimeOffset.UtcNow, _renameRequestedAt;
    private Guid? _topicDraftSubject;
    private StudyWorkspaceIntent? _rename;
    private StudyTopicEditRequest? _pendingEdit;
    private Control? _renameReturnFocus;
    private bool _retiring;
    private bool _wideTopics;
    private double _dialogWidth = 440, _dialogHeight = 420;
    private double _topicFieldWidth = 240;
    private double _cardWidth = 330;
    private Task? _close;
    private Task<CuiSceneAvailability>? _show;
    internal StudyWorkspaceView(StudyWorkspaceSnapshot snapshot, Func<StudyWorkspaceIntent, string, CancellationToken, Task> execute,
        Func<bool> current, Func<bool> lifetime, Func<StudyTopicEditRequest, CancellationToken, Task>? editTopic = null,
        Func<StudyTopicImportRequest, CancellationToken, Task>? importTopics = null,
        Haven.Desktop.Services.V10StudyService? v10Study = null,
        Func<StudyPlanningRequest, CancellationToken, Task>? planTask = null)
    {
        var registry = new CuiControlRegistry();
        NineToOne.Web.BrowserCanonicalIcons.Register(registry);
        _host = new CuiSceneHost(registry);
        _snapshot = snapshot; _execute = execute; _current = current; _lifetime = lifetime; _editTopic = editTopic; _importTopics = importTopics; _v10Study = v10Study; _planTask = planTask; Content = _host;
        AddHandler(InputElement.KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        LayoutUpdated += OnEditorLayout;
    }
    public new event PropertyChangedEventHandler? PropertyChanged;
    internal string SubjectName => _subjectName;
    internal bool HasDraft => !string.IsNullOrWhiteSpace(_subjectName) || HasTopicDraft || _rename is not null || _importOpen || _planEditor is not null;
    private bool HasTopicDraft => !string.IsNullOrEmpty(_topicName) || !string.IsNullOrEmpty(_topicSection);
    private bool CanInteract => !_retiring && _pendingEdit is null && _pendingImport is null && _rename is null && _planEditor is null && _pendingPlan is null && _current();
    internal bool IsRenaming => _rename is not null;
    internal long Generation => _snapshot.Generation;
    internal void ClearSavedDraft(string saved) { if (_subjectName == saved) _subjectName = ""; }
    internal void Update(StudyWorkspaceSnapshot snapshot)
    {
        // Topic notices belong to the actual subject editor that produced
        // them, not the Planner, overview or another subject's workspace.
        if (snapshot.AddTopic is null || snapshot.AddTopic.SubjectId != _snapshot.AddTopic?.SubjectId)
            _topicStatus = "";
        if (snapshot.Planning is null) _planStatus = "";
        _snapshot = snapshot;
        if (_planEditor is { } plan && !Owns(plan)) { _planError = "This Study view changed. Close the draft and refresh before saving."; _planUncertain = true; }
        if (_importOpen && (_importIntent is null || !Owns(_importIntent)))
        { _importError = "The subject view changed. Dismiss the review and reopen Import structure."; }
        if (_rename is { } rename && !Owns(rename)) _renameError = "The topic view changed. Close this dialog and reopen Rename; your draft is retained here.";
        Notify();
    }
    internal void ReportLoadProblem()
    {
        if (Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE") is { Length: > 0 })
            foreach (var issue in _host.Diagnostics.Take(5))
                Console.Error.WriteLine($"[Study CUI] {issue.Code} at {issue.Span.Start.Line}:{issue.Span.Start.Column}");
    }
    internal Task<CuiSceneAvailability> ShowAsync(ICuiSceneReadiness readiness, CancellationToken token)
    {
        if (_show is not null) return _show;
        using var stream = typeof(StudyWorkspaceView).Assembly.GetManifestResourceStream("Haven.Desktop.Study.Workspace.cui")
            ?? throw new InvalidOperationException("The authored Study workspace is unavailable.");
        using var reader = new StreamReader(stream);
        var document = new CuiRichParser().Parse(reader.ReadToEnd(), "StudyWorkspace.cui");
        return _show = _host.ShowAsync(new("study.workspace", "Study", "Study", document, this, this, readiness)
            { IsPublicationCurrent = _lifetime }, token);
    }
    internal Task CloseAsync()
    {
        if (_close is not null) return _close;
        _retiring = true; _rename = null; _planEditor = null;
        RemoveHandler(InputElement.KeyDownEvent, OnEditorKeyDown); LayoutUpdated -= OnEditorLayout;
        return _close = _host.CloseOriginalAsync();
    }
    internal Task CaptureActionSettlement() => _show?.IsCompletedSuccessfully == true &&
        _show.Result.State == CuiSceneAvailabilityState.Ready && !_retiring
            ? _host.CaptureOriginalActionSettlement(_show)
            : throw new InvalidOperationException("The current Study action owner is unavailable.");
    public bool TryGetValue(string path, out object? value)
    {
        if (TryGetV10StudyValue(path, out value)) return true;
        if (TryGetImportValue(path, out value)) return true;
        if (TryGetPlanningValue(path, out value)) return true;
        value = path switch
        {
            "study.title" => _snapshot.Title, "study.summary" => _snapshot.Summary,
            "study.rows" => _snapshot.Rows, "study.cards" => _snapshot.UseCards && !_snapshot.ShowsProgress && _snapshot.Planning is null && _snapshot.Rows.Count > 0,
            "study.progress" => _snapshot.ShowsProgress,
            "study.recent" => _snapshot.RecentActivity ?? "",
            "study.resourceRows" => !_snapshot.UseCards && _snapshot.AddTopic is null && _snapshot.Rows.Count > 0,
            "study.empty" => !_snapshot.CanCreateSubject && _snapshot.Rows.Count == 0,
            "study.emptyHeading" => _snapshot.Title switch
            {
                "My Progress" => "No sessions recorded yet",
                "Revision Bank" => "No materials yet",
                "Study Planner" => "No upcoming study tasks",
                _ => "No topics yet"
            },
            "study.addSubjectHeading" => _snapshot.Rows.Count == 0 ? "Start with your first subject" : "Add a subject",
            "study.firstSubject" => _snapshot.CanCreateSubject && _snapshot.Rows.Count == 0,
            "study.hasSubjectName" => _subjectName.Length != 0,
            "study.validSubject" => _subjectName.Trim().Length is > 0 and <= 120 && CanInteract,
            "study.nameTooLong" => _subjectName.Trim().Length > 120,
            "study.hasTopicDraft" => HasTopicDraft,
            "study.developerDiagnostics" => System.Diagnostics.Debugger.IsAttached && _v10Study is not null,
            "study.emptyMessage" => _snapshot.EmptyMessage, "study.canCreateSubject" => _snapshot.CanCreateSubject,
            "study.subjectName" => _subjectName, "study.newSession" => _snapshot.NewSession,
            "study.createSubject" => _snapshot.CreateSubject,
            "study.canInteract" => CanInteract, "study.topicManagement" => _snapshot.AddTopic is not null,
            "study.canEditTopics" => CanInteract && !_importOpen && _editTopic is not null,
            "study.topicName" => _topicName, "study.topicSection" => _topicSection, "study.addTopic" => _snapshot.AddTopic,
            "study.topicStatus" => _topicStatus, "study.hasTopicStatus" => _snapshot.AddTopic is not null && _topicStatus.Length != 0,
            "study.renameOpen" => _rename is not null, "study.renameName" => _renameName,
            "study.renameSubject" => _rename?.OriginalSubject?.Name ?? "",
            "study.renameError" => _renameError, "study.hasRenameError" => _renameError.Length != 0,
            "study.canEditRename" => !_retiring && _pendingEdit is null && _current(),
            "study.dialogWidth" => _dialogWidth, "study.dialogHeight" => _dialogHeight,
            "study.cardWidth" => _cardWidth, "study.topicNameWidth" => _topicFieldWidth, "study.topicSectionWidth" => Math.Min(200, _topicFieldWidth),
            "study.topicWide" => _wideTopics, "study.topicNarrow" => !_wideTopics,
            "study.tileColumns" => _wideTopics ? "1fr Auto" : "1fr",
            "study.tileActionsColumn" => _wideTopics ? 1 : 0,
            "study.tileActionsRow" => _wideTopics ? 0 : 1,
            "study.topicNameColumn" => _wideTopics ? 1 : 0, "study.topicNameRow" => _wideTopics ? 0 : 1,
            "study.topicEvidenceColumn" => _wideTopics ? 2 : 0, "study.topicEvidenceRow" => _wideTopics ? 0 : 2,
            _ => null
        };
        return value is not null;
    }
    public bool TrySetValue(string path, object? value)
    {
        if (_retiring || !_current() || _pendingEdit is not null || _pendingImport is not null || _pendingPlan is not null) return false;
        if (path.StartsWith("study.plan.", StringComparison.Ordinal)) return SetPlanningValue(path, value);
        if (_planEditor is not null) return false;
        if (path == "study.importText") return SetImportText(value as string ?? "");
        if (_importOpen) return false;
        var text = value as string ?? "";
        switch (path)
        {
            case "study.subjectName" when _rename is null: _subjectName = text; break;
            case "study.topicName" when _rename is null && _snapshot.AddTopic is not null:
                _topicDraftSubject ??= _snapshot.AddTopic.SubjectId; _topicName = text; break;
            case "study.topicSection" when _rename is null && _snapshot.AddTopic is not null:
                _topicDraftSubject ??= _snapshot.AddTopic.SubjectId; _topicSection = text; break;
            case "study.renameName" when _rename is not null: _renameName = text; break;
            default: return false;
        }
        if ((path is "study.topicName" or "study.topicSection") && !HasTopicDraft) ClearTopicDraft();
        if (path is "study.subjectName" or "study.topicName" or "study.topicSection") Notify();
        else PropertyChanged?.Invoke(this, new(path));
        return true;
    }
    public bool? IsActionAvailable(string command) => command switch
    {
        "spaces.study.open" or "study.clear-subject" or "study.submit-subject" => CanInteract && !_importOpen,
        "study.import.open" => CanInteract && !_importOpen && _importTopics is not null && _snapshot.AddTopic is not null,
        "study.import.preview" => CanInteract && ImportCurrent && !_importAttempted,
        "study.import.commit" => CanInteract && ImportCurrent && _importPreview is not null,
        "study.import.cancel" => !_retiring && _importOpen && _pendingImport is null,
        "study.topic.add" or "study.topic.rename" or "study.topic.clear" => CanInteract && !_importOpen && _editTopic is not null,
        "study.topic.save" => !_retiring && _rename is not null && _pendingEdit is null && _current() && _editTopic is not null,
        "study.topic.cancel" => !_retiring && _rename is not null && _pendingEdit is null,
        "study.plan.open" => CanInteract && !_importOpen && _snapshot.Planning is { Supported: true } && _planTask is not null,
        "study.plan.submit" => CanSubmitPlan,
        "study.plan.cancel" => !_retiring && _planEditor is not null && _pendingPlan is null && !_planDiscardPrompt,
        "study.plan.keep" or "study.plan.discard" => !_retiring && _planEditor is not null && _pendingPlan is null && _planDiscardPrompt,
        "study.v10.refresh" => _v10Study is not null && !_retiring && _current() && !_v10StudyBusy,
        _ => null
    };
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command.StartsWith("study.plan.", StringComparison.Ordinal)) return DispatchPlanningAsync(command, parameter, token);
        if (command == "study.v10.refresh") return RefreshV10StudyAsync(token);
        if (command.StartsWith("study.import.", StringComparison.Ordinal)) return DispatchImportAsync(command, parameter, token);
        if (command.StartsWith("study.topic.", StringComparison.Ordinal))
        {
            if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
            if (parameter is CuiInputSubmitRequest submit)
            {
                if (submit.Key != Key.Enter || submit.Modifiers != CuiInputSubmitModifiers.None ||
                    !submit.Sender.IsAttachedToVisualTree() || !submit.Sender.IsEffectivelyEnabled ||
                    !submit.Sender.IsEffectivelyVisible || submit.Sender.IsReadOnly) return ValueTask.CompletedTask;
                // CUI supplies the actual input event instead of a button's typed
                // parameter. Only these current editors may resolve that event to
                // the existing Add target or the retained original Rename target.
                if (command == "study.topic.add" &&
                    (ReferenceEquals(submit.Sender, FindEditorControl("study-topic-name")) ||
                     ReferenceEquals(submit.Sender, FindEditorControl("study-topic-section"))))
                    parameter = _snapshot.AddTopic;
                else if (command != "study.topic.save" ||
                    !ReferenceEquals(submit.Sender, FindEditorControl("study-topic-rename-name")))
                    return ValueTask.CompletedTask;
            }
            if (command == "study.topic.cancel") { CloseRename(); return ValueTask.CompletedTask; }
            if (command == "study.topic.clear") { ClearTopicDraft(); _topicStatus = ""; Notify(); return ValueTask.CompletedTask; }
            if (command == "study.topic.save") return SaveTopicAsync(_rename!, true, token);
            if (parameter is not StudyWorkspaceIntent target || !Owns(target)) return ValueTask.CompletedTask;
            if (command == "study.topic.rename" && target.Route == StudyWorkspaceRoute.RenameTopic && target.OriginalTopic is { } topic)
            {
                _renameReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
                _rename = target; _renameName = topic.Name; _renameError = ""; _renameRequestedAt = DateTimeOffset.UtcNow;
                Notify();
                Dispatcher.UIThread.Post(() =>
                {
                    if (_retiring || !_current() || !ReferenceEquals(_rename, target)) return;
                    if (FindEditorControl("study-topic-rename-name") is TextBox input) { input.Focus(); input.SelectAll(); }
                }, DispatcherPriority.Input);
                return ValueTask.CompletedTask;
            }
            if (command == "study.topic.add" && target.Route == StudyWorkspaceRoute.AddTopic) return SaveTopicAsync(target, false, token);
            return ValueTask.CompletedTask;
        }
        if (command == "study.submit-subject")
        {
            if (parameter is not CuiInputSubmitRequest request || request.Key != Key.Enter ||
                request.Modifiers != CuiInputSubmitModifiers.None || !request.Sender.IsAttachedToVisualTree() ||
                !request.Sender.IsEffectivelyVisible || !request.Sender.IsEffectivelyEnabled || request.Sender.IsReadOnly ||
                !ReferenceEquals(request.Sender, FindEditorControl("study-subject-name")) || !_snapshot.CanCreateSubject ||
                _subjectName.Trim().Length is < 1 or > 120 || !CanInteract || _importOpen)
                return ValueTask.CompletedTask;
            return new(_execute(_snapshot.CreateSubject, _subjectName, token));
        }
        if (command == "study.clear-subject")
        {
            if (CanInteract && !_importOpen) { _subjectName = ""; Notify(); }
            return ValueTask.CompletedTask;
        }
        if (command != "spaces.study.open" || parameter is not StudyWorkspaceIntent intent)
            throw new InvalidOperationException("The Study action has no typed workspace target.");
        if (!CanInteract || _importOpen || !Owns(intent)) return ValueTask.CompletedTask;
        return new(_execute(intent, _subjectName, token));
    }
    internal bool Owns(StudyWorkspaceIntent intent) => _snapshot.Owns(intent);

    // Snapshot rows are immutable; edits belong to the explicitly writable subject draft.
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is StudyTopicImportRow importRow) return TryGetImportRow(importRow, path, out value);
        value = null;
        if (item is not StudyWorkspaceRow row || !_snapshot.Rows.Any(actual => ReferenceEquals(actual, row))) return false;
        value = path switch { "id" => row.Id, "title" => row.Title, "detail" => row.Detail,
            "canRate" => row.Ratings.Length == 5,
            "confidence" => row.Stars == 0 ? "Rate your confidence" : $"Confidence {row.Stars} of 5. Select the same star to clear.",
            "pillTitle" => row.TopicName.Length > 0 && !_snapshot.ShowsProgress ? row.TopicName : row.Title,
            "pillDetail" => row.TopicName.Length > 0 && !_snapshot.ShowsProgress && !string.IsNullOrWhiteSpace(row.Section)
                ? row.Section + " · " + row.Detail : row.Detail,
            "star1" => row.Ratings.ElementAtOrDefault(0), "star2" => row.Ratings.ElementAtOrDefault(1),
            "star3" => row.Ratings.ElementAtOrDefault(2), "star4" => row.Ratings.ElementAtOrDefault(3),
            "star5" => row.Ratings.ElementAtOrDefault(4),
            "icon1" => row.Stars >= 1 ? "★" : "☆", "icon2" => row.Stars >= 2 ? "★" : "☆",
            "icon3" => row.Stars >= 3 ? "★" : "☆", "icon4" => row.Stars >= 4 ? "★" : "☆",
            "icon5" => row.Stars >= 5 ? "★" : "☆",
            "openLabel" => row.OpenLabel, "intent" => row.Intent, "canOpen" => row.Intent is not null,
            "rename" => row.Rename, "canRename" => row.Rename is not null && _editTopic is not null,
            "planDeadline" => row.EditDeadline, "planComplete" => row.CompleteAssignment,
            "canPlanDeadline" => row.EditDeadline is not null, "canPlanComplete" => row.CompleteAssignment is not null,
            "renameLabel" => "Rename " + row.TopicName, "topicName" => row.TopicName,
            "section" => string.IsNullOrWhiteSpace(row.Section) ? "Unsectioned" : row.Section, _ => null };
        return value is not null;
    }

    private bool TryGetV10StudyValue(string path, out object? value)
    {
        var view = _v10StudyView;
        value = path switch
        {
            "study.v10.available" => _v10Study is not null,
            "study.v10.status" => _v10Study is null ? string.Empty : _v10StudyBusy ? "Refreshing canonical V10 Study contract…" : _v10StudyMessage,
            "study.v10.catalogue" => view is null ? "Study contract has not loaded yet." : $"Overview views [{string.Join(", ", view.RetainedViews)}] · shared composer below={view.SharedComposerBelowMainContent} · sidebar [{string.Join(", ", view.ContextSidebar)}] · action row [{string.Join(" | ", view.ActionRow)}] · overview panels [{string.Join(", ", view.OverviewPanels)}] / below [{string.Join(", ", view.OverviewBelow)}] · Response [{string.Join(", ", view.ResponseSection)}] · modes [{string.Join(", ", view.StudyModes)}] accent={view.SelectedModeAccentTinted} wide-icons/narrow-labels={view.WideModesCarryIconsNarrowOmitsIconsRetainingLabels} sources-below={view.AnswerSourceGroupBelowModeGroup} mode-change-preserves={view.ChangingModePreservesConversationTopicSourcesAndAnswerDraft}.",
            "study.v10.cataloguePanel" => view is null ? string.Empty : $"Subject catalogue '{view.CatalogueHeading}': create-plus-upper-right={view.CreateSubjectFilledPlusUpperRight} · find-full-width-below-header={view.FindSubjectFullWidthBelowHeader} · cards rounded 2->1 narrow={view.SubjectCardsRoundedTwoColumnsThenOneNarrow} · card name/course/ref/count-pill/source-version={view.SubjectCardNameAboveCourseReferenceTopicCountPillSourceVersion} · open up-right/edit details={view.OpenSubjectUpRightArrowAndUnfilledEditDetailsUnderneath} · create panel '{view.CreateSubjectPanel}' fields [{string.Join(", ", view.SubjectIdentityFields)}] · save tick before cancel={view.SaveSubjectTickBeforeCancelBelowFields} · label not official coverage={view.UserEnteredLabelShownAsLabelNotOfficialCoverage}.",
            "study.v10.import" => view is null ? string.Empty : $"Import '{view.ImportPanel}': hierarchy top/preview eye below={view.HierarchyTextFieldLargeLabelledAtTopAndPreviewBelowWithEyeIcon} · preview keeps text/table={view.PreviewKeepsSuppliedTextVisibleAndAddsSectionTopicMappingTable} · mappings [{string.Join(", ", view.ImportMappings)}] pills={view.MappingUsesExplicitPills} · note then filled add tick={view.ExplanatoryNoteFollowsTableThenFilledAddReviewedTopicsWithTick} · commit only reviewed preserves identities/attempts/resources={view.CommitOnlyReviewedHierarchyPreservesExistingIdentitiesAttemptsResources} · invalid/empty inline issue keeps hierarchy no commit={view.InvalidOrEmptyTextInlineIssueKeepsHierarchyNoCommit}.",
            "study.v10.topics" => view is null ? string.Empty : $"Topics '{view.TopicsHeading}': subject/heading above table/import right file-upload={view.SubjectNameAndTopicsHeadingAboveTableImportStructureRightFileUpload} · columns [{string.Join(", ", view.TopicColumns)}] · actions [{string.Join(", ", view.TopicRowActions)}] always-visible={view.RowActionsAlwaysVisible} · rename/move dialogs={view.RenameAndMoveOpenFocusedDialogs} · arrows reorder={view.ArrowButtonsChangeDisplayedOrdering} · unlink retains identity/evidence/resources={view.UnlinkRemovesDisplayedSyllabusAppearanceRetainsIdentityEvidenceResources} · add panel '{view.AddTopicPanel}' fields [{string.Join(", ", view.AddTopicFields)}] name required={view.TopicNameRequired} filled plus wraps narrow={view.AddTopicFilledPlusWrapsNarrow} · new/imported Not assessed={view.NewOrImportedTopicsRemainNotAssessedUntilEvidence}.",
            "study.v10.outcome" => view is null ? string.Empty : $"Study contract {view.SubjectId} ({view.SubjectName}) · all sections satisfied={view.StudyOverviewViewsSidebarActionRowResponsePanelModesChangePreservesSatisfied && view.SubjectCatalogueCreateIdentityLabelCoverageSearchCardsOpenEditSatisfied && view.ImportReviewHierarchyPreviewMappingPillsCommitInvalidIssueSatisfied && view.TopicManagementColumnsActionsRenameMoveArrowsUnlinkAddTopicNotAssessedSatisfied}.",
            "study.v10.assessment" => _v10StudyAssessment is null ? "Study assessment contract has not loaded yet." : BuildAssessmentSummary(_v10StudyAssessment),
            "study.v10.assessmentOutcome" => _v10StudyAssessment is null ? string.Empty : $"Study assessment contract {_v10StudyAssessment.SubjectId} ({_v10StudyAssessment.SubjectName}) '{_v10StudyAssessment.AssessmentTitle}' · all sections satisfied={_v10StudyAssessment.TestPreparationAssessmentRulesPanelTimedPauseSummaryStartOpenFormsNoAutoStartUnavailableSatisfied && _v10StudyAssessment.AttemptTimingQuestionPanelsAnswerWorkingPauseResumeReviewSubmitOnceSameAttemptSatisfied && _v10StudyAssessment.ResultRetainedBadgeQuestionAnswersMarkingWarningRetryFormsStudyNoInventMarksConfidenceRawPolicySatisfied && _v10StudyAssessment.LearnPractiseActionsHintSourcesEvidenceDrawerDraftSeparateSubmissionFeedbackHintsNotUnaidedSuccessFailedEvaluatorSatisfied && _v10StudyAssessment.TrackerChipsPaperBuilderCardsSearchFiltersRowsProficiencyEvidenceConfidenceProgressReviseTheseRawPolicySatisfied && _v10StudyAssessment.SourcePolicyPanelSegmentsMySourcesWiderKnowledgeInspectionUnreadyDraftProvenanceHoldSatisfied && _v10StudyAssessment.RevisionBankCategoriesCreateCardsOpenEditRemoveDecksReviewPlannerNoLearningCompletionSatisfied}.",
            "study.v10.canRefresh" => IsActionAvailable("study.v10.refresh") == true,
            _ => null
        };
        return value is not null;
    }

    private async ValueTask RefreshV10StudyAsync(CancellationToken token)
    {
        if (_v10Study is null || _v10StudyBusy) return;
        _v10StudyBusy = true; Notify();
        try
        {
            var view = await _v10Study.ApplyAsync(new NineToOne.V10.Contracts.SpacesStudyRequest(Action: "RefreshStudyContract"), token);
            var assessment = await _v10Study.ApplyAssessmentAsync(new NineToOne.V10.Contracts.SpacesStudyAssessmentRequest(
                Action: "RefreshStudyAssessmentContract", SubjectId: view.SubjectId, SubjectName: view.SubjectName), token);
            _v10StudyView = view;
            _v10StudyAssessment = assessment;
            _v10StudyMessage = $"Study contract refreshed for {view.SubjectName} ({view.SubjectId}) from the canonical V10 runtime.";
        }
        catch (OperationCanceledException)
        {
            _v10StudyMessage = "Study contract refresh was cancelled; the previous Study workspace remains available.";
        }
        catch (Exception failure)
        {
            _v10StudyMessage = "Study contract refresh failed: " + failure.Message;
        }
        finally
        {
            _v10StudyBusy = false; Notify();
        }
    }

    private static string BuildAssessmentSummary(NineToOne.V10.Contracts.SpacesStudyAssessmentView a) =>
        $"Assessment '{a.AssessmentTitle}': scope '{a.QuestionScope}' · aid '{a.PermittedAidSummary}' · Test prep timed-row/time-limit-below/pause-row/Forms-owner-rubric/submission/evaluation/filled-start-before-Open-Forms/Test-alone-no-start={a.TimedAttemptLabelledRowCheckboxRight}/{a.EnablingTimedRevealsTimeLimitDirectlyBelow}/{a.AllowPauseSeparateCheckboxRow}/{a.SummaryIdentifiesFormsOwnerRubricSubmissionEvaluation}/{a.FilledStartWithPlayTriangleBeforeOpenFormsUpRightArrow}/{a.SelectingTestModeAloneStartsNoAttemptOrTimer} · unavailable-explained-reviewable={a.UnavailableCapabilitiesExplainedWhileQuestionsScopeRulesRubricReviewable}. Attempt strip/panels-side-stack/actions [{string.Join(" | ", a.AttemptActions)}] pause-disable/resume-same={a.PauseOnlyWhenAllowedAndPausedFieldsDisabled}/{a.PausedActionBecomesResumeAttemptWithPlayTriangleAndContinuesSameAttempt} review-unanswered-cancel-before-submit={a.ReviewOpensCentredConfirmationUnansweredQuestionsCancelBeforeFilledSubmitAnswers} submit-once/same-attempt={a.SubmissionRecordsAttemptOnceRetainsActualAnswersAndSameAttemptResolvesThroughStudyOrForms}. Result '{a.ResultPanel}' badge-above/answer-warning/actions [{string.Join(" | ", a.EvaluationActions)}]={a.RoundedAwaitingEvaluationOrCompletedBadgeAboveQuestionAnswerSections}/{a.MarkingUnavailableWarningStatesNoScoreGradeProficiencyUpdate} retry-retains-no-invent={a.RetryRetainsExistingSubmissionNoNewAttemptNoInventedMarks} confidence-separate={a.SelfConfidenceSeparateFromDemonstratedProficiency} undefined-policy-raw-unassigned={a.UndefinedScoringPolicyRetainsRawEvidenceLeavesDerivedProficiencyAndDueDatesUnassigned}. Practise Learn/scaffolding/panel-number-unanswered-question-expression-answer-working={a.LearnExplanationSourceBackedExamplesProgressiveScaffoldingInConversation}/{a.PractiseRoundedQuestionPanelNumberUnansweredQuestionExpressionAnswerWorkingTextarea} hint-left/use-text/check-right/visible/focus={a.PractiseActionRowUnfilledShowHintLightbulbLeftHintUseTextFilledCheckAnswerRight}/{a.PractiseActionsVisibleBeneathAnswerFieldAndKeyboardFocusOutline} question-sources-link/files={a.QuestionSourcesRowLinkIconCompactFileReferencesImmediatelyBelowPanel} topic-evidence/inspect/confidence/drawer={a.TopicEvidencePanelRecordedResultInspectAttemptsSlotAndSelfConfidenceLower}/{a.MobileTopicEvidenceLabelledDrawerXCloseWhileActivityBehind} draft-separate={a.SavingDraftSeparateFromSubmittingAttempt} retain-question/rubric/working/sources/hints={a.SubmissionRetainsQuestionRubricRevisionWorkingSourcesHintsUsed} feedback-mistake/basis={a.FeedbackIdentifiesObservedMistakeAndEvaluationBasis} hint-not-unaided={a.LessonSolutionOrHintNotRecordedAsUnaidedAssessedSuccess} failed-evaluator-retains/recovery={a.FailedEvaluatorRetainsSubmittedAttemptRecoveryOrMarkingReview}. Tracker chips/PaperBuilder/cards={a.TrackerSubjectChipsBeneathHeaderWithPaperBuilderRightThenThreeSummaryCards} search-left/filters-right-sliders={a.TrackerFindTopicSearchLeftCategoryStatusFiltersSlidersRight} columns [{string.Join(", ", a.TrackerColumns)}] rows-open-always/context={a.TrackerRowsShowTopicCurrentEvidenceLatestPracticeReviewOpenUpRightAlwaysVisibleWithSubjectDate} proficiency [{string.Join(", ", a.ProficiencyLabels)}] colour+label={a.ProficiencyPairsColourWithWrittenLabel} attempts-events={a.TopicDetailsExposeContributingAttemptsOrReviewEvents} confidence [{string.Join(", ", a.SelfConfidenceChoices)}] accent-focus/not-proficiency={a.SelfConfidenceSelectedAccentTintedAndKeyboardFocusOutline}/{a.SelfConfidenceDoesNotDirectlySetProficiency} progress-distinguishes={a.ProgressDistinguishesAssessedCoverageRecordedResultsReviewActivityFromTimeEngagement} ReviseThese [{string.Join(" | ", a.ReviseThese)}] max3/context/no-weak={a.ReviseTheseAtMostThreeEligibleAcrossAllSubjectsWithReasonContextNoUntouchedAsWeak} raw-policy-no-invent={a.UnavailableDerivedPolicyRetainsRawEvidenceNoInventedLabelReviewDate}. Source policy [{string.Join(" > ", a.ResponseSectionOrder)}] segments [{string.Join(", ", a.SourcePolicySegments)}] panel-floating/refs-visible={a.SourcePolicyInsideFloatingPanelWhileQuestionSourceReferencesVisible} rounded-soft-accent-strong={a.SourceSegmentsRoundedSoftFilledSelectedAccentTintedStrongerText} my-sources-only/insufficient={a.MySourcesOnlyRestrictsNextAnswerToAuthorisedCorpusAndIdentifiesInsufficientSupport} wider-distinguishes/no-new-access={a.WiderKnowledgeDistinguishesSuppliedMaterialPermittedOutsideResearchGeneralExplanationNoNewAccess} inspection-revision/readiness={a.SourceInspectionIdentifiesArtifactFileRevisionAndReadiness} unready-revoked-draft/provenance/hold={a.UnreadableUnreadyOrRevokedSourceLeavesAnswerDraftAndEarlierProvenanceIntactExplainsMissingHoldsRetrievalOrEvaluation}. Revision categories [{string.Join(", ", a.RevisionCategories)}] CreateNew [{string.Join(", ", a.CreateNewOptions)}] row-accent/create-plus-right={a.RevisionBankCategoryRowSelectedAccentTintedCreateNewPlusRight} card-owner-icon/ellipsis={a.ResourceCardsOwnerAppIconUpperLeftEllipsisOptionsUpperRight} title-metadata-reason/open={a.ResourceCardTitleTypeTopicMetadataReasonAboveOpeningActionUpRight} create-canonical/no-phantom={a.SuccessfulCreationAddsCanonicalArtifactReferenceCancellationFailureRetainsDraftNoPhantom} owner-viewer-edit-explicit={a.OpeningDefaultsOwnerViewerInteractorEditAndOpenInAppExplicit} remove-detaches-no-delete={a.RemoveFromBankDetachesCatalogueLinkWithoutDeletingSource} decks-flip-not-recall={a.CardReviewExposesRevealFlipRecallRatingNextItemThroughDecksFlipAloneNotSuccessfulRecall} planner-schedule-not-completion={a.PlannerUsesSameStudyScheduleSchedulingReschedulingNotLearningCompletion}.";

    private async ValueTask SaveTopicAsync(StudyWorkspaceIntent target, bool rename, CancellationToken token)
    {
        var name = rename ? _renameName : _topicName;
        var section = rename ? target.OriginalTopic?.TopicGroup ?? "" : _topicSection;
        var issue = !Owns(target) || !rename && _topicDraftSubject is { } subject && subject != target.SubjectId
            ? "This topic draft belongs to an older subject view. Reopen that subject or clear the draft."
            : StudyTopicEditing.Validate(name, rename ? "" : section);
        if (issue is not null) { SetTopicError(rename, issue); return; }
        var request = new StudyTopicEditRequest(target, rename ? target.LessonId!.Value : _newTopicId,
            name, section, rename ? _renameRequestedAt : _topicRequestedAt);
        _pendingEdit = request; Notify();
        try { await _editTopic!(request, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { SetTopicError(rename, "Saving was interrupted. The draft is retained; reopen the subject to check the saved topic."); }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        { SetTopicError(rename, error.Message); }
        finally
        {
            if (ReferenceEquals(_pendingEdit, request)) _pendingEdit = null;
            Notify();
            if (rename && _rename is null && !_retiring && _current()) FindEditorControl("study-topic-name")?.Focus();
        }
    }

    internal void AcknowledgeTopicSaved(StudyTopicEditRequest request, Lesson saved)
    {
        if (!ReferenceEquals(_pendingEdit, request) || saved.Id != request.TopicId || saved.SubjectId != request.Intent.SubjectId) return;
        _topicStatus = request.Intent.Route == StudyWorkspaceRoute.RenameTopic ? "Topic renamed. Its saved study records are retained." : "Topic added. It is Not assessed.";
        if (request.Intent.Route == StudyWorkspaceRoute.RenameTopic) CloseRename();
        else ClearTopicDraft();
        Notify();
    }
    internal void ReportTopicFailure(StudyTopicEditRequest request, string error)
    { if (ReferenceEquals(_pendingEdit, request)) SetTopicError(request.Intent.Route == StudyWorkspaceRoute.RenameTopic && _rename is not null, error); }
    private void SetTopicError(bool rename, string error) { if (rename) _renameError = error; else _topicStatus = error; Notify(); }
    private void ClearTopicDraft()
    { _topicName = ""; _topicSection = ""; _topicDraftSubject = null; _newTopicId = Guid.NewGuid(); _topicRequestedAt = DateTimeOffset.UtcNow; }
    private void Notify() => PropertyChanged?.Invoke(this, new(null));
    private Control? FindEditorControl(string id) => _host.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
    private void CloseRename()
    {
        _rename = null; _renameError = ""; var previous = _renameReturnFocus; _renameReturnFocus = null; Notify();
        Dispatcher.UIThread.Post(() =>
        {
            if (_retiring || !_current() || _rename is not null) return;
            if (previous?.IsAttachedToVisualTree() == true && previous.IsEffectivelyEnabled) previous.Focus();
            else FindEditorControl("study-topic-name")?.Focus();
        }, DispatcherPriority.Input);
    }
    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_planEditor is not null && !_retiring) { OnPlanningKeyDown(e); return; }
        if (_rename is null || _retiring) return;
        if (e.Key == Key.Escape) { if (_pendingEdit is null) CloseRename(); e.Handled = true; return; }
        if (e.Key != Key.Tab) return;
        var controls = new[] { "study-topic-rename-name", "study-topic-rename-save", "study-topic-rename-cancel", "study-topic-rename-close" }
            .Select(FindEditorControl).OfType<Control>().Where(control => control.IsEffectivelyVisible && control.IsEffectivelyEnabled).ToArray();
        if (controls.Length != 0)
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            var index = Array.FindIndex(controls, control => ReferenceEquals(control, focused));
            var reverse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var next = index < 0 ? (reverse ? controls.Length - 1 : 0)
                : (index + (reverse ? controls.Length - 1 : 1)) % controls.Length;
            controls[next].Focus();
        }
        e.Handled = true;
    }
    private void OnEditorLayout(object? sender, EventArgs e)
    {
        if (_retiring) return;
        var scale = CuiInterfaceScale.For(_host);
        var width = Math.Max(1, Math.Min(480, Bounds.Width / scale - 32));
        var height = Math.Max(1, Bounds.Height / scale - 32);
        var fieldWidth = Math.Max(1, Math.Min(240, Bounds.Width / scale - 84));
        var cardWidth = Math.Clamp(Bounds.Width / scale - 64, 1, 330);
        var wide = Bounds.Width / scale >= 620;
        if (Math.Abs(width - _dialogWidth) < .5 && Math.Abs(height - _dialogHeight) < .5 &&
            Math.Abs(fieldWidth - _topicFieldWidth) < .5 && Math.Abs(cardWidth - _cardWidth) < .5 && wide == _wideTopics) return;
        _dialogWidth = width; _dialogHeight = height; _topicFieldWidth = fieldWidth; _cardWidth = cardWidth; _wideTopics = wide; Notify();
    }
}

internal static class StudyWorkspaceProjection
{
    internal static StudyWorkspaceRow Topic(long generation, Haven.Core.ContainerDefinition subject, Haven.Core.Lesson lesson)
    {
        if (lesson.SubjectId != subject.Id) throw new InvalidOperationException("The Study topic does not belong to this subject.");
        var state = StudyLessonMetadata.Read(lesson);
        var reviewed = state.LastReviewedAt is { } date ? $"Reviewed {date.ToLocalTime():d}" : "No recorded sessions";
        return new(lesson.Id.ToString("N"), subject.Name + " · " + lesson.Name,
            state.Sessions.Count == 0 && state.LastReviewedAt is null ? "Ready to study" :
                state.TotalMinutes > 0 ? $"{reviewed} · {state.TotalMinutes} min studied" : reviewed,
            "Study", new(generation, StudyWorkspaceRoute.StartSession, subject.Id, lesson.Id))
        { TopicName = lesson.Name, Section = lesson.TopicGroup };
    }

    internal static string LessonDraft(ContainerDefinition subject, Lesson topic)
    {
        if (topic.SubjectId != subject.Id) throw new InvalidOperationException("Reopen this Study topic.");
        static string Label(string name) => "“" + string.Join(" ", name.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries)).Replace('“', '‘').Replace('”', '’') + "”";
        var state = StudyLessonMetadata.Read(topic);
        var how = state.Stars switch
        {
            4 or 5 => "I feel very sure. Give me a harder practice question first. If I get stuck, work through a similar example.",
            3 => "I feel fairly sure. Work through a short example, then give me one to try on my own.",
            1 or 2 => "I’m not sure yet. Explain the idea from the basics, show one worked example, then ask me to try the first step.",
            _ => "Explain the method with a worked example, then give me one similar question."
        };
        var practice = state.Sessions.Count switch
        {
            0 => "",
            1 => " I’ve recorded one session on this topic.",
            var n => $" I’ve recorded {n} sessions on this topic."
        };
        return $"Help me study {Label(topic.Name)} in {Label(subject.Name)}.{practice} {how} Give one hint at a time and wait for my attempt.";
    }

    internal static StudyWorkspaceRow Progress(StudyWorkspaceRow row, StudyLessonState state, DateTimeOffset? lastChat)
    {
        var evidence = new List<string>();
        if (state.Sessions.Count > 0)
        {
            evidence.Add($"{state.TotalMinutes} min studied");
            evidence.Add($"Last session {state.Sessions[^1].StartedAt.ToLocalTime():d}");
        }
        if (lastChat is { } chat) evidence.Add($"Last chat {chat.ToLocalTime():d}");
        return row with { Detail = evidence.Count > 0 ? string.Join(" · ", evidence) : "No recorded sessions" };
    }
}
