using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Study;

internal sealed record StudyPlanningSubject(ContainerDefinition Subject, IReadOnlyList<Lesson> Topics);
internal sealed record StudyPlanningSnapshot(bool Supported, IReadOnlyList<StudyPlanningSubject> Subjects,
    IReadOnlyList<PlannerCollection> Lists, StudyWorkspaceIntent Add, StudyWorkspaceIntent Revision, StudyWorkspaceIntent Refresh)
{
    internal bool CanCreate => Supported && Subjects.Count > 0 && Lists.Count > 0;
}
internal sealed record StudyPlanningRequest(StudyWorkspaceIntent Intent, DateTimeOffset RequestedAt,
    StudyPlanningSubject? Subject = null, Lesson? Topic = null, PlannerCollection? List = null,
    StudyPlanAssignmentDraft? Assignment = null, StudyRevisionScheduleRequest? Revision = null,
    StudyAssignmentTarget? Target = null, DateTimeOffset? Deadline = null);

internal sealed partial class StudyWorkspaceView
{
    private readonly Func<StudyPlanningRequest, CancellationToken, Task>? _planTask;
    private StudyWorkspaceIntent? _planEditor;
    private StudyPlanningRequest? _pendingPlan;
    private Control? _planReturnFocus, _planDiscardReturnFocus;
    private bool _planDiscardPrompt;
    private PlanDraftState? _initialPlanDraft;
    private sealed record PlanDraftState(int Subject, int Topic, int List, int Priority, string Title, string Notes,
        string Due, string Reminder, string Duration, string Start, string End);
    private PlanDraftState CurrentPlanDraft() => new(_planSubject, _planTopic, _planList, _planPriority,
        _planTitle, _planNotes, _planDue, _planReminder, _planDuration, _planStart, _planEnd);
    private bool PlanHasChanges => _initialPlanDraft is { } initial && CurrentPlanDraft() != initial;
    private int _planSubject, _planTopic, _planList, _planPriority = (int)PlannerPriority.Medium;
    private string _planTitle = "", _planNotes = "", _planDue = "", _planReminder = "", _planDuration = "",
        _planStart = "", _planEnd = "", _planError = "", _planStatus = "";
    private bool _planUncertain;
    private string _planZone = TimeZoneInfo.Local.Id;
    private bool PlanCreates => _planEditor?.Route is StudyWorkspaceRoute.PlanAssignment or StudyWorkspaceRoute.PlanRevision;
    private bool PlanRevision => _planEditor?.Route == StudyWorkspaceRoute.PlanRevision;
    private bool PlanDeadline => _planEditor?.Route == StudyWorkspaceRoute.PlanDeadline;
    private bool PlanComplete => _planEditor?.Route == StudyWorkspaceRoute.PlanComplete;
    private bool CanSubmitPlan => !_retiring && !_planUncertain && !_planDiscardPrompt && _planTask is not null && _pendingPlan is null &&
        _planEditor is { } intent && Owns(intent) && _current();
    private StudyPlanningSubject? PlanSubject => _snapshot.Planning is { } plan &&
        _planSubject >= 0 && _planSubject < plan.Subjects.Count ? plan.Subjects[_planSubject] : null;

    private static string[] DistinctLabels(IReadOnlyList<string> labels) =>
        labels.Select((name, index) => labels.Count(other => string.Equals(name, other, StringComparison.CurrentCultureIgnoreCase)) > 1
            ? $"{name} · {index + 1}" : name).ToArray();

    private bool TryGetPlanningValue(string path, out object? value)
    {
        var plan = _snapshot.Planning;
        value = path switch
        {
            "study.plan.visible" => plan is not null,
            "study.plan.canCreate" => plan?.CanCreate == true && _planTask is not null,
            "study.plan.unavailable" => plan is not null && (!plan.CanCreate || _planTask is null),
            "study.plan.unavailableText" => plan is null ? "" :
                !plan.Supported || _planTask is null ? "Safe Study task editing is unavailable in this workspace." :
                plan.Subjects.Count == 0 ? "Create a Study subject before adding a task." : "Create or restore an active list in Planner, then refresh here.",
            "study.plan.add" => plan?.Add, "study.plan.revision" => plan?.Revision, "study.plan.refresh" => plan?.Refresh,
            "study.plan.status" => _planStatus, "study.plan.hasStatus" => _planStatus.Length != 0,
            "study.plan.open" => _planEditor is not null,
            "study.plan.creates" => PlanCreates,
            "study.plan.isRevision" => PlanRevision,
            "study.plan.hasDeadline" => PlanCreates || PlanDeadline,
            "study.plan.heading" => _planEditor?.Route switch
            {
                StudyWorkspaceRoute.PlanAssignment => "Add assignment",
                StudyWorkspaceRoute.PlanRevision => "Schedule revision",
                StudyWorkspaceRoute.PlanDeadline => "Edit deadline",
                StudyWorkspaceRoute.PlanComplete => "Complete task",
                _ => ""
            },
            "study.plan.hint" => _planEditor?.Route switch
            {
                StudyWorkspaceRoute.PlanAssignment => "Add the same task to Study and Planner.",
                StudyWorkspaceRoute.PlanRevision => "Choose a time window. Planner finds the first free slot that fits; scheduling is not study completion.",
                StudyWorkspaceRoute.PlanDeadline => "Change the deadline only. Scheduled work and task history stay unchanged.",
                StudyWorkspaceRoute.PlanComplete => "Mark this task occurrence complete in Planner. This does not record a Study assessment or study session.",
                _ => ""
            },
            "study.plan.taskName" => _planEditor?.OriginalAssignment?.Task.Title ?? "",
            "study.plan.existing" => PlanDeadline || PlanComplete,
            "study.plan.zone" => $"Local time · {_planZone}. Use yyyy-MM-dd HH:mm; leave optional times blank.",
            "study.plan.subjects" => DistinctLabels(plan?.Subjects.Select(item => item.Subject.Name).ToArray() ?? []),
            "study.plan.topics" => new[] { "Whole subject" }.Concat(DistinctLabels(PlanSubject?.Topics.Select(item =>
                string.IsNullOrWhiteSpace(item.TopicGroup) ? item.Name : item.TopicGroup + " · " + item.Name).ToArray() ?? [])).ToArray(),
            "study.plan.lists" => DistinctLabels(plan?.Lists.Select(list => list.Name).ToArray() ?? []),
            "study.plan.priorities" => Enum.GetNames<PlannerPriority>(),
            "study.plan.subjectIndex" => _planSubject, "study.plan.topicIndex" => _planTopic,
            "study.plan.listIndex" => _planList, "study.plan.priorityIndex" => _planPriority,
            "study.plan.title" => _planTitle, "study.plan.notes" => _planNotes, "study.plan.due" => _planDue,
            "study.plan.reminder" => _planReminder, "study.plan.duration" => _planDuration,
            "study.plan.start" => _planStart, "study.plan.end" => _planEnd,
            "study.plan.error" => _planError, "study.plan.hasError" => _planError.Length != 0,
            "study.plan.canSubmit" => CanSubmitPlan,
            "study.plan.canCancel" => _pendingPlan is null && !_planDiscardPrompt,
            "study.plan.discardPrompt" => _planDiscardPrompt,
            "study.plan.ordinaryActions" => !_planDiscardPrompt,
            "study.plan.submitLabel" => _pendingPlan is not null ? (PlanRevision ? "Finding free time…" : "Saving…") :
                PlanRevision ? "Find free time" : PlanDeadline ? "Save deadline" : PlanComplete ? "Mark complete" : "Add to Study + Planner",
            _ => null
        };
        return value is not null;
    }

    private bool SetPlanningValue(string path, object? value)
    {
        if (!CanSubmitPlan) return false;
        if (value is int index && PlanCreates && _snapshot.Planning is { } plan)
        {
            switch (path)
            {
                case "study.plan.subjectIndex" when index >= 0 && index < plan.Subjects.Count:
                    if (_planSubject == index) return true;
                    _planSubject = index; _planTopic = 0; Notify(); return true;
                case "study.plan.topicIndex" when index >= 0 && index <= (PlanSubject?.Topics.Count ?? 0):
                    _planTopic = index; return true;
                case "study.plan.listIndex" when index >= 0 && index < plan.Lists.Count:
                    _planList = index; return true;
                case "study.plan.priorityIndex" when Enum.IsDefined((PlannerPriority)index):
                    _planPriority = index; return true;
                default: return false;
            }
        }
        if (value is not string text) return false;
        switch (path)
        {
            case "study.plan.title" when PlanCreates: _planTitle = text; break;
            case "study.plan.notes" when PlanCreates: _planNotes = text; break;
            case "study.plan.due" when PlanCreates || PlanDeadline: _planDue = text; break;
            case "study.plan.reminder" when PlanCreates: _planReminder = text; break;
            case "study.plan.duration" when PlanCreates: _planDuration = text; break;
            case "study.plan.start" when PlanRevision: _planStart = text; break;
            case "study.plan.end" when PlanRevision: _planEnd = text; break;
            default: return false;
        }
        // Do not replace the focused input on every keystroke.
        return true;
    }

    private async ValueTask DispatchPlanningAsync(string command, object? parameter, CancellationToken token)
    {
        if (IsActionAvailable(command) != true) return;
        if (command == "study.plan.cancel") { RequestCancelPlanning(); return; }
        if (command == "study.plan.keep") { KeepPlanningDraft(); return; }
        if (command == "study.plan.discard") { ClosePlanningEditor(); return; }
        if (command == "study.plan.open")
        {
            if (parameter is not StudyWorkspaceIntent intent || !Owns(intent) || _snapshot.Planning is not { } plan) return;
            var creates = intent.Route is StudyWorkspaceRoute.PlanAssignment or StudyWorkspaceRoute.PlanRevision;
            if (creates ? !plan.CanCreate :
                intent.Route is not (StudyWorkspaceRoute.PlanDeadline or StudyWorkspaceRoute.PlanComplete) ||
                intent.OriginalAssignment is null || intent.OriginalList is null) return;
            _planReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
            _planEditor = intent;
            _planError = ""; _planUncertain = false; _planDiscardPrompt = false;
            _planDiscardReturnFocus = null; _initialPlanDraft = null;
            _planSubject = 0; _planTopic = 0; _planList = 0; _planPriority = (int)PlannerPriority.Medium;
            var preferredIndex = Array.FindIndex(plan.Lists.ToArray(), list => list.Id == PlannerDefaults.CollegeCollectionId);
            if (preferredIndex >= 0) _planList = preferredIndex;
            _planTitle = PlanRevision ? "Revision" : ""; _planNotes = ""; _planReminder = ""; _planDue = "";
            _planDuration = PlanRevision ? "45" : "";
            _planZone = intent.OriginalAssignment?.Task.TimeZoneId ?? TimeZoneInfo.Local.Id;
            if (string.IsNullOrWhiteSpace(_planZone)) _planZone = "UTC";
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(_planZone);
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.Now, zone).DateTime;
                var start = local.Date.AddHours(local.Hour + 1);
                _planStart = FormatPlanTime(start); _planEnd = FormatPlanTime(start.AddHours(3));
                if (intent.OriginalAssignment?.Task.DueAt is { } due)
                    _planDue = FormatPlanTime(TimeZoneInfo.ConvertTime(due, zone).DateTime);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            { _planError = "The task's time zone is unavailable. Refresh Planner before editing."; _planUncertain = true; }
            _initialPlanDraft = CurrentPlanDraft();
            Notify();
            Dispatcher.UIThread.Post(() =>
            {
                if (_retiring || !_current() || !ReferenceEquals(_planEditor, intent) || _planDiscardPrompt) return;
                if (FindEditorControl("study-plan-dialog") is { } dialog)
                    KeyboardNavigation.SetTabNavigation(dialog, KeyboardNavigationMode.Cycle);
                // CUI Container's actual child is its canonical retained
                // ScrollViewer for this authored vertical scrolling body.
                // A genuinely new editor starts at its top; Keep, refusal,
                // refresh and resize never run this opening callback.
                if (FindEditorControl("study-plan-form") is CuiContainerControl { Child: ScrollViewer viewport })
                    viewport.Offset = default;
                // Task title is in the fixed header; focus cannot scroll the
                // contextual heading, hint or title label above the viewport.
                FindEditorControl(creates && !_planUncertain ? "study-plan-title" :
                    PlanDeadline && !_planUncertain ? "study-plan-due" : "study-plan-cancel")?.Focus();
            }, DispatcherPriority.Input);
            return;
        }
        if (command != "study.plan.submit" || !CanSubmitPlan) return;
        StudyPlanningRequest request;
        try { request = ReadPlanningRequest(); }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException)
        { _planError = error.Message; Notify(); return; }
        _pendingPlan = request; _planError = ""; Notify();
        try { await _planTask!(request, token); }
        catch (OperationCanceledException)
        { ReportPlanningFailure(request, "Saving was interrupted. Close and refresh the list to check its result before trying again.", true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        { ReportPlanningFailure(request, error.Message + " Close and refresh to check the task before trying again.", true); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
        { ReportPlanningFailure(request, error.Message); }
        finally
        {
            if (ReferenceEquals(_pendingPlan, request)) _pendingPlan = null;
            Notify();
            if (_planEditor is null && !_retiring && _current())
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_retiring && _current() && _planEditor is null)
                        FindEditorControl("study-plan-refresh")?.Focus();
                }, DispatcherPriority.Input);
        }
    }

    private StudyPlanningRequest ReadPlanningRequest()
    {
        var intent = _planEditor!;
        var now = DateTimeOffset.UtcNow;
        if (PlanCreates)
        {
            if (_snapshot.Planning is not { CanCreate: true } plan || PlanSubject is not { } subject ||
                _planTopic < 0 || _planTopic > subject.Topics.Count || _planList < 0 || _planList >= plan.Lists.Count)
                throw new InvalidOperationException("Choose a current Study subject, topic and active Planner list.");
            var topic = _planTopic == 0 ? null : subject.Topics[_planTopic - 1];
            var list = plan.Lists[_planList];
            var title = _planTitle.Trim();
            if (title.Length == 0) throw new FormatException("Enter a task title.");
            var due = ParsePlanTime(_planDue, _planZone);
            var reminder = ParsePlanTime(_planReminder, _planZone);
            var minutes = ParsePlanMinutes(_planDuration);
            var priority = (PlannerPriority)_planPriority;
            if (!Enum.IsDefined(priority)) throw new FormatException("Choose a priority.");
            if (PlanRevision)
            {
                var start = ParsePlanTime(_planStart, _planZone) ?? throw new FormatException("Enter the earliest start.");
                var end = ParsePlanTime(_planEnd, _planZone) ?? throw new FormatException("Enter the latest finish.");
                if (end - start > TimeSpan.FromDays(366))
                    throw new FormatException("Choose a revision window of at most one year.");
                var revision = new StudyRevisionScheduleRequest(subject.Subject.Id, topic?.Id, list.Id, title,
                    _planNotes, start, end, minutes ?? throw new FormatException("Enter the revision duration."),
                    due, reminder, priority, _planZone);
                return new(intent, now, subject, topic, list, Revision: revision);
            }
            var assignment = new StudyPlanAssignmentDraft(subject.Subject.Id, topic?.Id, list.Id, title, _planNotes,
                due, reminder, minutes, priority, TimeZoneId: _planZone);
            return new(intent, now, subject, topic, list, Assignment: assignment);
        }
        var original = intent.OriginalAssignment ?? throw new InvalidOperationException("Refresh the original assignment.");
        var originalList = intent.OriginalList ?? throw new InvalidOperationException("Refresh the original list.");
        var target = new StudyAssignmentTarget(original.Link, new PlannerTaskTarget(original.Task, originalList));
        DateTimeOffset? deadline = null;
        if (PlanDeadline)
        {
            // An unchanged field preserves the persisted instant (including
            // sub-minute precision or a historically ambiguous offset).
            var zone = TimeZoneInfo.FindSystemTimeZoneById(_planZone);
            deadline = original.Task.DueAt is { } existing &&
                _planDue.Trim() == FormatPlanTime(TimeZoneInfo.ConvertTime(existing, zone).DateTime)
                ? existing : ParsePlanTime(_planDue, _planZone);
        }
        return new(intent, now, Target: target, Deadline: deadline);
    }

    private static string FormatPlanTime(DateTime value) => value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private static DateTimeOffset? ParsePlanTime(string value, string zoneId)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        if (!DateTime.TryParseExact(value.Trim(), new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) &&
            !DateTime.TryParseExact(value.Trim(), "g", CultureInfo.CurrentCulture, DateTimeStyles.None, out local))
            throw new FormatException("Use yyyy-MM-dd HH:mm, your local short date and time, or leave optional times blank.");
        return PlannerScheduleTimes.AtLocal(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local),
            TimeZoneInfo.FindSystemTimeZoneById(zoneId));
    }
    private static int? ParsePlanMinutes(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var minutes) || minutes <= 0)
            throw new FormatException("Enter a positive number of minutes.");
        return minutes;
    }

    internal bool OwnsPlanning(StudyPlanningRequest request)
    {
        if (_retiring || !ReferenceEquals(_pendingPlan, request) || !ReferenceEquals(_planEditor, request.Intent) ||
            !Owns(request.Intent) || _snapshot.Planning is not { Supported: true } plan) return false;
        if (request.Intent.Route is StudyWorkspaceRoute.PlanAssignment or StudyWorkspaceRoute.PlanRevision)
            return request.Subject is { } subject && plan.Subjects.Any(actual => ReferenceEquals(actual, subject)) &&
                (request.Topic is null || subject.Topics.Any(actual => ReferenceEquals(actual, request.Topic))) &&
                request.List is { IsArchived: false } list && plan.Lists.Any(actual => ReferenceEquals(actual, list));
        return request.Target is { } target && request.Intent.OriginalAssignment is { } original &&
            request.Intent.OriginalList is { IsArchived: false } originalList &&
            target.Link == original.Link && ReferenceEquals(target.Task.Task, original.Task) &&
            ReferenceEquals(target.Task.Collection, originalList);
    }
    internal void ReportPlanningFailure(StudyPlanningRequest request, string message, bool uncertain = false)
    {
        if (!ReferenceEquals(_pendingPlan, request)) return;
        if (_planEditor is null) _planStatus = message;
        else { _planError = message; _planUncertain |= uncertain; }
        Notify();
    }
    internal void AcknowledgePlanning(StudyPlanningRequest request, PlannerStudyAssignment saved)
    {
        if (!ReferenceEquals(_pendingPlan, request)) return;
        _planStatus = request.Intent.Route switch
        {
            StudyWorkspaceRoute.PlanRevision => "Revision scheduled in Planner. No study completion was recorded.",
            StudyWorkspaceRoute.PlanComplete when saved.Task.Status == PlannerTaskStatus.Completed => "Task completed in Study and Planner.",
            StudyWorkspaceRoute.PlanComplete => "Task occurrence completed. Planner retained its next occurrence.",
            StudyWorkspaceRoute.PlanDeadline => "Deadline saved in Study and Planner.",
            _ => "Assignment added to Study and Planner."
        };
        ClosePlanningEditor();
    }

    private void RequestCancelPlanning(bool keyboard = false)
    {
        if (_planEditor is not { } intent || _pendingPlan is not null) return;
        if (_planDiscardPrompt) { KeepPlanningDraft(keyboard); return; }
        if (!PlanHasChanges) { ClosePlanningEditor(keyboard); return; }
        _planDiscardReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        _planDiscardPrompt = true;
        Notify();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_retiring && _current() && ReferenceEquals(_planEditor, intent) && _planDiscardPrompt)
                FindEditorControl("study-plan-keep")?.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }, DispatcherPriority.Input);
    }

    private void KeepPlanningDraft(bool keyboard = false)
    {
        if (_planEditor is not { } intent || !_planDiscardPrompt || _pendingPlan is not null) return;
        _planDiscardPrompt = false;
        var previous = _planDiscardReturnFocus; _planDiscardReturnFocus = null;
        Notify();
        Dispatcher.UIThread.Post(() =>
        {
            if (_retiring || !_current() || !ReferenceEquals(_planEditor, intent) || _planDiscardPrompt) return;
            if (previous?.IsAttachedToVisualTree() == true && previous.IsEffectivelyVisible && previous.IsEffectivelyEnabled)
                previous.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
            else FindEditorControl(PlanCreates && !_planUncertain ? "study-plan-title" :
                PlanDeadline && !_planUncertain ? "study-plan-due" : "study-plan-cancel")
                ?.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }, DispatcherPriority.Input);
    }

    private void ClosePlanningEditor(bool keyboard = false)
    {
        _planEditor = null; _planError = ""; _planUncertain = false; _planDiscardPrompt = false;
        _initialPlanDraft = null; _planDiscardReturnFocus = null;
        var previous = _planReturnFocus; _planReturnFocus = null; Notify();
        Dispatcher.UIThread.Post(() =>
        {
            if (_retiring || !_current() || _planEditor is not null) return;
            if (previous?.IsAttachedToVisualTree() == true && previous.IsEffectivelyEnabled && previous.IsEffectivelyVisible)
                previous.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
            else FindEditorControl("study-plan-refresh")?.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }, DispatcherPriority.Input);
    }

    private void OnPlanningKeyDown(KeyEventArgs e)
    {
        // A noneditable native ComboBox focuses its popup row, not necessarily
        // the selector itself. The enclosing tunnel must defer to that exact
        // open native selector before handling the page editor's Escape.
        var expanded = new[] { "study-plan-subject", "study-plan-topic", "study-plan-list", "study-plan-priority" }
            .Select(FindEditorControl).OfType<ComboBox>()
            .FirstOrDefault(control => control.IsEffectivelyVisible && control.IsDropDownOpen);
        if (expanded is not null)
        {
            if (e.Key == Key.Escape)
            {
                // Same native owner/property and focus restoration as the
                // shared ComboBox Escape handler. Never cancel the draft.
                expanded.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                expanded.Focus(NavigationMethod.Tab);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_pendingPlan is null) RequestCancelPlanning(keyboard: true);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Tab) return;
        var ids = _planDiscardPrompt ? new[] { "study-plan-keep", "study-plan-discard" } :
            new[] { "study-plan-close", "study-plan-title", "study-plan-subject", "study-plan-topic", "study-plan-list",
                "study-plan-priority", "study-plan-duration", "study-plan-notes",
                "study-plan-start", "study-plan-end", "study-plan-due", "study-plan-reminder",
                "study-plan-cancel", "study-plan-submit" };
        var controls = ids.Select(FindEditorControl).OfType<Control>()
            .Where(control => control.IsEffectivelyEnabled && control.IsEffectivelyVisible).ToArray();
        if (controls.Length > 0)
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            var index = Array.FindIndex(controls, control => ReferenceEquals(control, focused));
            var reverse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var next = index < 0 ? (reverse ? controls.Length - 1 : 0) :
                (index + (reverse ? controls.Length - 1 : 1)) % controls.Length;
            // Preserve CUI's existing keyboard focus indicator. Unspecified
            // navigation suppresses the native focus adorner despite moving
            // real focus (observed in the dirty decision at 0cb2ce0d4).
            controls[next].Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
        e.Handled = true;
    }
}
