using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Study;
using HavenOS.Apps.Spaces;
using HavenOS.Apps.Spaces.Home;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    private StudyWorkspaceView? _studyPage;
    private long _studyGeneration;
    private long _studyPublishedEpoch;
    private string _activeStudySidebarId = "study:overview";
    private bool IsStudyMountedCurrent() => !_closing && !_token.IsCancellationRequested && _studyPage is { } view &&
        _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.StudySpaceId &&
        ReferenceEquals(_spacesPage.SpaceWorkspaceContent, view) && _studyPublishedEpoch == _routeEpoch && view.Generation == _studyGeneration;
    private async Task WithStudyNavigationPreparationAsync(Func<Task> transition, CancellationToken token)
    {
        if (_studyPage?.HasDraft == true) throw new SpacesWorkspaceActionRefusal("Save or clear the Study draft before leaving this view.");
        await WithCurrentEditorPreparationAsync(async () =>
        {
            var chat = _chatPage;
            if (chat is not null) await chat.PrepareWorkspaceNavigationAsync();
            token.ThrowIfCancellationRequested(); DemandAlive();
            if (!ReferenceEquals(chat, _chatPage)) throw new SpacesWorkspaceActionRefusal("The current chat changed while its draft was saved.");
            await transition();
        }, token);
    }
    private sealed record StudyCommand(StudyWorkspaceView Owner, StudyWorkspaceIntent Intent, string SubjectName,
        StudyTopicEditRequest? TopicEdit = null, StudyTopicImportRequest? Import = null, StudyPlanningRequest? Planning = null);
    private sealed record StudyAuthority(HistoryHomeAuthority Home, SpacesHomeSelection Selection, long Epoch);

    private async Task<StudyAuthority> ReadStudyAuthorityAsync(CancellationToken token)
    {
        try
        {
            var home = await ReadHistoryHomeAuthorityAsync(token);
            var selection = _spacesPage?.Controller.State.Selection;
            if (selection?.Id != SpaceRegistry.StudySpaceId)
                throw new SpacesWorkspaceActionRefusal("Select Study before opening its workspace.");
            var space = await _services.GetRequiredService<SpaceRegistry>().ReadExistingAsync(selection.Id, token);
            if (space is null || space.IsArchived || space.Kind != SpaceKind.Study)
                throw new SpacesWorkspaceActionRefusal("The selected Study Space is unavailable.");
            long epoch; lock (_gate) epoch = _routeEpoch;
            return new(home, selection, epoch);
        }
        catch (SpacesHistoryAuthorityRefusal refusal) { throw new SpacesWorkspaceActionRefusal(refusal.Message); }
    }
    private async Task DemandStudyAuthorityAsync(StudyAuthority captured, CancellationToken token)
    {
        var current = await ReadStudyAuthorityAsync(token);
        if (current.Home != captured.Home || !ReferenceEquals(current.Selection, captured.Selection) || current.Epoch != captured.Epoch)
            throw new SpacesWorkspaceActionRefusal("Study context changed; reopen the current Study workspace.");
    }

    private async Task<IReadOnlyList<SpacesHomeSidebarRow>> ReadStudySidebarAsync(SpacesHomeSelection selection, CancellationToken token)
    {
        if (selection.Id != SpaceRegistry.StudySpaceId) return [];
        var authority = await ReadStudyAuthorityAsync(token);
        var subjects = await _services.GetRequiredService<IContainerRepository>().GetByModeAsync(HavenMode.Study, token);
        await DemandStudyAuthorityAsync(authority, token);
        var rows = new List<SpacesHomeSidebarRow>
        {
            new("study:overview", "Study Home", "study", "Study", "overview", true) { IsSelected = _activeStudySidebarId == "study:overview" },
            new("study:subjects", "Subjects", "folder", "Study", "subjects", true) { IsSelected = _activeStudySidebarId == "study:subjects" },
            new("study:progress", "My Progress", "chart", "Study", "progress", true) { IsSelected = _activeStudySidebarId == "study:progress" },
            new("study:revision", "Revision Bank", "library", "Study", "revision", true) { IsSelected = _activeStudySidebarId == "study:revision" },
            new("study:planner", "Planner", "calendar", "Study", "planner", true) { IsSelected = _activeStudySidebarId == "study:planner" }
        };
        rows.AddRange(subjects.Where(subject => !subject.IsArchived).OrderBy(subject => subject.Name)
            .Select(subject =>
            {
                var itemId = "study:subject:" + subject.Id.ToString("N");
                return new SpacesHomeSidebarRow(itemId, subject.Name, "book", "Study", subject.Id.ToString("N"), true)
                {
                    IsSelected = _activeStudySidebarId == itemId
                };
            }));
        return rows;
    }

    private async Task OpenStudySidebarAsync(string id, CancellationToken token)
    {
        var route = id switch
        {
            "study:overview" => StudyWorkspaceRoute.Overview, "study:subjects" => StudyWorkspaceRoute.Subjects,
            "study:progress" => StudyWorkspaceRoute.Progress, "study:revision" => StudyWorkspaceRoute.RevisionBank,
            "study:planner" => StudyWorkspaceRoute.Planner, _ => StudyWorkspaceRoute.Subject
        };
        Guid? subject = null;
        if (route == StudyWorkspaceRoute.Subject)
        {
            if (!id.StartsWith("study:subject:", StringComparison.Ordinal) || !Guid.TryParseExact(id[14..], "N", out var actual))
                throw new SpacesWorkspaceActionRefusal("This Study sidebar destination is unavailable.");
            subject = actual;
        }
        await WithStudyNavigationPreparationAsync(() => OpenStudyWorkspaceAsync(route, subject, token), token);
    }

    private async Task OpenStudyWorkspaceAsync(StudyWorkspaceRoute route, Guid? subjectId, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var authority = await ReadStudyAuthorityAsync(token);
        var repository = _services.GetRequiredService<IContainerRepository>();
        var canEditTopics = repository is IStudyTopicRepository;
        var subjects = (await repository.GetByModeAsync(HavenMode.Study, token)).Where(item => !item.IsArchived).OrderBy(item => item.Name).ToArray();
        var selected = subjectId is { } id ? subjects.SingleOrDefault(item => item.Id == id) : null;
        if (subjectId is not null && selected is null) throw new SpacesWorkspaceActionRefusal("That Study subject is no longer available.");
        var generation = _studyGeneration + 1;
        var rows = new List<StudyWorkspaceRow>();
        var planningSubjects = new List<StudyPlanningSubject>();
        var planningService = route == StudyWorkspaceRoute.Planner ? _services.GetRequiredService<IStudyPlannerService>() : null;
        var capturedPlanning = planningService as IStudyPlannerCapturedOperations;
        var planningLists = capturedPlanning is null ? Array.Empty<PlannerCollection>() :
            (await capturedPlanning.ReadActiveListsAsync(token)).Where(list => !list.IsArchived).ToArray();
        var topicCount = 0;
        var recordedMinutes = 0;
        var rated = 0;
        var sessions = 0;
        var latestByTopic = new Dictionary<(Guid, Guid), DateTimeOffset>();
        string? recentActivity = null;
        if (route == StudyWorkspaceRoute.Progress)
        {
            // Conversation history is engagement only. A conversation is not
            // evidence of elapsed study time, proficiency or an assessed grade.
            var history = await _services.GetRequiredService<IConversationRepository>()
                .GetBySpaceAsync(SpaceRegistry.StudySpaceId, 250, token);
            await DemandStudyAuthorityAsync(authority, token);
            var recent = history.Where(item => !item.IsArchived && !item.IsTemporary &&
                item.Mode == HavenMode.Study && item.SpaceId == SpaceRegistry.StudySpaceId)
                .OrderByDescending(item => item.UpdatedAt).ToArray();
            foreach (var item in recent)
                if (item.ContainerId is { } course && item.LessonId is { } topic)
                    latestByTopic.TryAdd((course, topic), item.UpdatedAt);
            recentActivity = recent.Length == 0 ? "No saved Study chats" :
                $"{recent.Length}{(history.Count == 250 ? "+" : "")} recent Study {(recent.Length == 1 ? "chat" : "chats")} · Last updated {recent[0].UpdatedAt.ToLocalTime():g}";
        }
        var ratings = repository is IStudyConfidenceRepository self &&
            route is StudyWorkspaceRoute.Subjects or StudyWorkspaceRoute.Overview
            ? await self.SubjectRatingsAsync(token) : null;
        foreach (var subject in selected is not null ? new[] { selected } : subjects)
        {
            var lessons = await repository.GetLessonsAsync(subject.Id, token);
            topicCount += lessons.Count;
            recordedMinutes += lessons.Sum(lesson => StudyLessonMetadata.Read(lesson).TotalMinutes);
            if (route is StudyWorkspaceRoute.Overview or StudyWorkspaceRoute.Subjects)
            {
                var subjectRow = new StudyWorkspaceRow(subject.Id.ToString("N"), subject.Name,
                    lessons.Count == 1 ? "1 topic" : $"{lessons.Count} topics", "Open subject",
                    new(generation, StudyWorkspaceRoute.Subject, subject.Id));
                rows.Add(ratings is null ? subjectRow : subjectRow.WithRating(generation, route,
                    ratings.GetValueOrDefault(subject.Id), subject));
            }
            else if (route is StudyWorkspaceRoute.Subject or StudyWorkspaceRoute.Progress)
            {
                foreach (var lesson in lessons.OrderBy(item => item.SortOrder))
                {
                    var row = StudyWorkspaceProjection.Topic(generation, subject, lesson);
                    var state = StudyLessonMetadata.Read(lesson);
                    if (repository is IStudyConfidenceRepository)
                        row = row.WithRating(generation, route, state.Stars, subject, lesson);
                    if (route == StudyWorkspaceRoute.Progress)
                    {
                        sessions += state.Sessions.Count;
                        if (state.Stars > 0) rated++;
                        row = StudyWorkspaceProjection.Progress(row, state,
                            latestByTopic.TryGetValue((subject.Id, lesson.Id), out var chat) ? chat : null);
                    }
                    if (route == StudyWorkspaceRoute.Subject && canEditTopics)
                        row = row with { Rename = new(generation, StudyWorkspaceRoute.RenameTopic, subject.Id, lesson.Id)
                            { OriginalSubject = subject, OriginalTopic = lesson } };
                    rows.Add(row);
                }
            }
            else if (route == StudyWorkspaceRoute.RevisionBank)
            {
                var resources = await _services.GetRequiredService<IContainerResourceRepository>().GetByContainerAsync(subject.Id, token);
                rows.AddRange(resources.Select(resource => new StudyWorkspaceRow(resource.Id.ToString("N"), resource.Name,
                    subject.Name + " · " + resource.MediaType, "", null)));
            }
            else if (route == StudyWorkspaceRoute.Planner)
            {
                var topics = lessons.Where(item => item.SubjectId == subject.Id)
                    .OrderBy(item => item.TopicGroup).ThenBy(item => item.Name).ToArray();
                planningSubjects.Add(new(subject, topics));
                var assignments = await planningService!.GetAssignmentsAsync(subject.Id, includeCompleted: true, token);
                foreach (var item in assignments)
                {
                    var list = planningLists.SingleOrDefault(actual => actual.Id == item.Task.CollectionId);
                    var topic = item.Link.LessonId is { } topicId ? topics.SingleOrDefault(actual => actual.Id == topicId) : null;
                    var validLink = item.Link.SubjectId == subject.Id && (item.Link.LessonId is null || topic is not null);
                    rows.Add(StudyPlanningRow(generation, subject, topic, item, list, validLink, capturedPlanning is not null));
                }
            }
        }
        await DemandStudyAuthorityAsync(authority, token);
        var title = route switch { StudyWorkspaceRoute.Subject => selected!.Name, StudyWorkspaceRoute.Progress => "My Progress",
            StudyWorkspaceRoute.RevisionBank => "Revision Bank", StudyWorkspaceRoute.Planner => "Study Planner", StudyWorkspaceRoute.Subjects => "Subjects", _ => "Study" };
        var subjectTotal = selected is null ? subjects.Length : 1;
        var summary = route switch { StudyWorkspaceRoute.Progress =>
                $"{rated} of {topicCount} topics rated · {sessions} recorded {(sessions == 1 ? "session" : "sessions")} · {recordedMinutes} min studied",
            StudyWorkspaceRoute.RevisionBank => "Resources attached to your Study subjects.", StudyWorkspaceRoute.Planner => "Assignments linked to the same Planner tasks.",
            _ when subjectTotal == 0 => "Add a subject or open Study chat to get started.",
            _ when selected is not null => $"{topicCount} {(topicCount == 1 ? "topic" : "topics")} · Choose a topic to begin.",
            _ => $"{subjectTotal} {(subjectTotal == 1 ? "subject" : "subjects")} · {topicCount} {(topicCount == 1 ? "topic" : "topics")} · {recordedMinutes} min studied" };
        var emptyMessage = route switch
        {
            StudyWorkspaceRoute.Progress => "Open Subjects and add a topic to track your confidence.",
            StudyWorkspaceRoute.RevisionBank => "Attach PDFs, notes or links to a subject to collect revision materials here.",
            StudyWorkspaceRoute.Planner => "Add an assignment or schedule revision to create a task shared with Planner.",
            _ => "Add a topic or import your course outline to get started."
        };
        var snapshot = new StudyWorkspaceSnapshot(generation, title, summary, emptyMessage,
            route is StudyWorkspaceRoute.Overview or StudyWorkspaceRoute.Subjects,
            route != StudyWorkspaceRoute.RevisionBank && (route != StudyWorkspaceRoute.Subject || !canEditTopics), rows,
            new(generation, StudyWorkspaceRoute.StartSession, subjectId), new(generation, StudyWorkspaceRoute.CreateSubject))
        {
            ShowsProgress = route == StudyWorkspaceRoute.Progress,
            Planning = route == StudyWorkspaceRoute.Planner ? new(capturedPlanning is not null, planningSubjects, planningLists,
                new(generation, StudyWorkspaceRoute.PlanAssignment), new(generation, StudyWorkspaceRoute.PlanRevision),
                new(generation, StudyWorkspaceRoute.Planner)) : null,
            RecentActivity = recentActivity,
            AddTopic = route == StudyWorkspaceRoute.Subject && canEditTopics ? new(generation, StudyWorkspaceRoute.AddTopic, selected!.Id)
                { OriginalSubject = selected } : null
        };
        if (_studyPage is null)
        {
            var page = new StudyWorkspaceView(snapshot, ExecuteStudyCommandAsync, IsStudyMountedCurrent,
                () => !_closing && !_token.IsCancellationRequested && _spacesPage?.Controller.State.Selection?.Id == SpaceRegistry.StudySpaceId,
                ExecuteStudyTopicCommandAsync, ExecuteStudyImportCommandAsync,
                _services.GetService<Haven.Desktop.Services.V10StudyService>(), ExecuteStudyPlanningCommandAsync);
            _studyPage = page;
            var available = await page.ShowAsync(Haven.Desktop.Views.Pages.Spaces.SpacesHomePage.ImmediateReadinessInstance, token);
            if (available.State != CuiSceneAvailabilityState.Ready)
            {
                page.ReportLoadProblem();
                await page.CloseAsync();
                _studyPage = null;
                throw new InvalidOperationException(available.Message);
            }
        }
        await DemandStudyAuthorityAsync(authority, token);
        lock (_gate)
        {
            DemandAlive(); token.ThrowIfCancellationRequested();
            _studyGeneration = generation;
            if (_spacesPage is null || !_spacesPage.TryMountSpaceWorkspace(_studyPage)) throw new InvalidOperationException("The shared Study workspace mount is unavailable.");
            SetRootContent(_spacesPage);
            _publishedChatRoute = null; _chatPage = null;
            _publishedDetailsRoute = null; _publishedBuilderRoute = null; _publishedTaskRoute = null;
#if !ANDROID
            _publishedAssistantRoute = null;
#endif
            _routeEpoch++; _studyPublishedEpoch = _routeEpoch;
            _activeStudySidebarId = route switch
            {
                StudyWorkspaceRoute.Subjects => "study:subjects",
                StudyWorkspaceRoute.Progress => "study:progress",
                StudyWorkspaceRoute.RevisionBank => "study:revision",
                StudyWorkspaceRoute.Planner => "study:planner",
                StudyWorkspaceRoute.Subject when subjectId is { } sid => "study:subject:" + sid.ToString("N"),
                _ => "study:overview"
            };
            UpdateAddress(SpaceRegistry.StudySpaceId);
            // Refresh only after the exact view, generation and route epoch are
            // mounted/published, so first-render actions observe current ownership.
            _studyPage.Update(snapshot);
            // Study is a published workspace too; never leave its mounted view behind the manager.
            _spacesPage.NotifyNavigationPublished();
            _ = _spacesPage.RefreshSidebarItemsAsync(_token);
        }
        PublishStateChanged();
    }

    private Task ExecuteStudyCommandAsync(StudyWorkspaceIntent intent, string subjectName, CancellationToken token)
        => AdmitStudyCommandAsync(intent, subjectName, null, token);
    private Task ExecuteStudyTopicCommandAsync(StudyTopicEditRequest edit, CancellationToken token)
        => AdmitStudyCommandAsync(edit.Intent, "", edit, token);
    private Task ExecuteStudyImportCommandAsync(StudyTopicImportRequest request, CancellationToken token)
        => AdmitStudyCommandAsync(request.Intent, "", null, token, request);
    private Task ExecuteStudyPlanningCommandAsync(StudyPlanningRequest request, CancellationToken token)
        => AdmitStudyCommandAsync(request.Intent, "", null, token, planning: request);
    private Task AdmitStudyCommandAsync(StudyWorkspaceIntent intent, string subjectName, StudyTopicEditRequest? edit, CancellationToken token,
        StudyTopicImportRequest? import = null, StudyPlanningRequest? planning = null)
    {
        lock (_gate)
        {
            DemandAlive(); token.ThrowIfCancellationRequested();
            if (_activeDetailsPreparation is not null)
                throw new SpacesWorkspaceActionRefusal("Finish the current close preparation before changing Study.");
            if (!IsStudyMountedCurrent() || _studyPage is null || !_studyPage.Owns(intent) || intent.Generation != _studyGeneration)
            {
                if (edit is not null || import is not null || planning is not null)
                    throw new SpacesWorkspaceActionRefusal("This editor belongs to an older Study view. Reopen it before saving.");
                ReportWorkspaceActionRefusal("This Study action belongs to an older workspace.");
                return Task.CompletedTask;
            }
            if (import is not null && !_studyPage.OwnsImport(import))
                throw new SpacesWorkspaceActionRefusal("The reviewed import no longer belongs to this subject view.");
            if (planning is not null && !_studyPage.OwnsPlanning(planning))
                throw new SpacesWorkspaceActionRefusal("This Study task draft is no longer current. Refresh the list before saving.");
            if (planning is null && intent.Route is (StudyWorkspaceRoute.PlanAssignment or StudyWorkspaceRoute.PlanRevision or
                StudyWorkspaceRoute.PlanDeadline or StudyWorkspaceRoute.PlanComplete))
                throw new SpacesWorkspaceActionRefusal("Open the corresponding Study task editor before saving.");
            var command = new StudyCommand(_studyPage, intent, subjectName, edit, import, planning);
            return AdmitWorkspaceDriver((start, execution) => ExecuteStudyDriverAsync(start, execution, command, token));
        }
    }
    private async Task ExecuteStudyDriverAsync(Task start, CommandExecution execution, StudyCommand command, CancellationToken caller)
    {
        await start.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _token);
        await _commandSerial.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await OnUiAsync(async () =>
            {
                var previous = ExecutingCommand.Value; ExecutingCommand.Value = execution; Volatile.Write(ref execution.Active, true);
                try
                {
                    try
                    {
                        var authority = await ReadStudyAuthorityAsync(linked.Token);
                        if (!IsStudyMountedCurrent() || !ReferenceEquals(_studyPage, command.Owner) || !command.Owner.Owns(command.Intent) || command.Intent.Generation != _studyGeneration)
                            throw new SpacesWorkspaceActionRefusal("This Study action is stale.");
                        if (command.Planning is { } planning)
                            await ExecuteStudyPlanningAsync(command.Owner, authority, planning, linked.Token);
                        else if (command.Import is { } import)
                        {
                            async Task DemandCurrent(CancellationToken token)
                            {
                                await DemandStudyAuthorityAsync(authority, token);
                                if (!IsStudyMountedCurrent() || !ReferenceEquals(_studyPage, command.Owner) ||
                                    !command.Owner.OwnsImport(import) || command.Intent.Generation != _studyGeneration)
                                    throw new SpacesWorkspaceActionRefusal("The original Study import view changed. Your review is retained.");
                            }
                            var repository = _services.GetRequiredService<IContainerRepository>();
                            if (import.Preview is null)
                            {
                                var preview = await StudyTopicImport.PreviewAsync(repository, import.Intent, import.Text, DemandCurrent, linked.Token);
                                await DemandCurrent(linked.Token);
                                command.Owner.PublishImportPreview(import, preview);
                            }
                            else
                            {
                                await StudyTopicImport.CommitAsync(repository, import.Preview, command.Owner.ImportAcknowledgements,
                                    id => command.Owner.AcknowledgeImportRow(import, id), DemandCurrent, linked.Token);
                                await DemandCurrent(linked.Token);
                                command.Owner.CompleteImport(import);
                                await OpenStudyWorkspaceAsync(StudyWorkspaceRoute.Subject, import.Intent.SubjectId, linked.Token);
                            }
                        }
                        else if (command.TopicEdit is { } edit)
                        {
                            async Task DemandCurrent(CancellationToken token)
                            {
                                await DemandStudyAuthorityAsync(authority, token);
                                if (!IsStudyMountedCurrent() || !ReferenceEquals(_studyPage, command.Owner) ||
                                    !command.Owner.Owns(command.Intent) || command.Intent.Generation != _studyGeneration)
                                    throw new SpacesWorkspaceActionRefusal("The original Study subject view changed. Your topic draft is retained.");
                            }
                            var saved = await StudyTopicEditing.SaveAsync(_services.GetRequiredService<IContainerRepository>(), edit,
                                DemandCurrent, linked.Token);
                            await DemandCurrent(linked.Token);
                            command.Owner.AcknowledgeTopicSaved(edit, saved);
                            try { await OpenStudyWorkspaceAsync(StudyWorkspaceRoute.Subject, saved.SubjectId, linked.Token); }
                            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
                            { command.Owner.ReportTopicFailure(edit, "The topic was saved, but the list could not refresh: " + error.Message); }
                        }
                        else if (command.Intent.Route == StudyWorkspaceRoute.RateConfidence)
                        {
                            var intent = command.Intent;
                            if (intent is not { OriginalSubject: { } ratedSubject, Rating: { } stars } ||
                                intent.SubjectId != ratedSubject.Id || intent.OriginalTopic?.Id != intent.LessonId ||
                                _services.GetRequiredService<IContainerRepository>() is not IStudyConfidenceRepository confidence)
                                throw new SpacesWorkspaceActionRefusal("Reopen this page to rate your confidence.");
                            await DemandStudyAuthorityAsync(authority, linked.Token);
                            var saved = intent.OriginalTopic is { } ratedTopic
                                ? ratedTopic.SubjectId == ratedSubject.Id && await confidence.SetConfidenceAsync(
                                    ratedTopic, stars, DateTimeOffset.UtcNow, linked.Token)
                                : await confidence.SetSubjectConfidenceAsync(ratedSubject, intent.PreviousRating, stars,
                                    DateTimeOffset.UtcNow, linked.Token);
                            if (!saved) throw new SpacesWorkspaceActionRefusal("The subject or topic changed. Reopen it and try again.");
                            await DemandStudyAuthorityAsync(authority, linked.Token);
                            await OpenStudyWorkspaceAsync(intent.ReturnRoute,
                                intent.ReturnRoute == StudyWorkspaceRoute.Subject ? ratedSubject.Id : null, linked.Token);
                        }
                        else if (command.Intent.Route == StudyWorkspaceRoute.CreateSubject)
                        {
                            var name = command.SubjectName.Trim();
                            if (name.Length is < 1 or > 120) throw new SpacesWorkspaceActionRefusal("Enter a subject name of 1–120 characters.");
                            await DemandStudyAuthorityAsync(authority, linked.Token);
                            var now = DateTimeOffset.UtcNow;
                            var subject = new ContainerDefinition(Guid.NewGuid(), HavenMode.Study, name, null, "", "", now, now);
                            await _services.GetRequiredService<IContainerRepository>().CreateSubjectAsync(subject, linked.Token);
                            command.Owner.ClearSavedDraft(command.SubjectName);
                            await WithStudyNavigationPreparationAsync(() => OpenStudyWorkspaceAsync(StudyWorkspaceRoute.Subject, subject.Id, linked.Token), linked.Token);
                            await (_spacesPage?.RefreshSidebarItemsAsync(linked.Token) ?? Task.CompletedTask);
                        }
                        else if (command.Intent.Route == StudyWorkspaceRoute.StartSession)
                            await WithStudyNavigationPreparationAsync(() => StartStudySessionAsync(command.Intent.SubjectId, command.Intent.LessonId, linked.Token), linked.Token);
                        else await WithStudyNavigationPreparationAsync(() => OpenStudyWorkspaceAsync(command.Intent.Route, command.Intent.SubjectId, linked.Token), linked.Token);
                    }
                    catch (SpacesWorkspaceActionRefusal refusal)
                    {
                        if (command.Planning is { } planning) command.Owner.ReportPlanningFailure(planning, refusal.Message);
                        else if (command.Import is { } import) command.Owner.ReportImportFailure(import, refusal.Message);
                        else if (command.TopicEdit is { } edit) command.Owner.ReportTopicFailure(edit, refusal.Message);
                        else ReportWorkspaceActionRefusal(refusal.Message);
                    }
                    catch (StudyTopicEditRefusal refusal) when (command.Import is not null)
                    { command.Owner.ReportImportFailure(command.Import, refusal.Message); }
                    catch (StudyTopicEditRefusal refusal) when (command.TopicEdit is not null)
                    { command.Owner.ReportTopicFailure(command.TopicEdit, refusal.Message); }
                }
                finally { ExecutingCommand.Value = previous; Volatile.Write(ref execution.Active, false); }
            });
        }
        finally { _commandSerial.Release(); }
    }

    private async Task StartStudySessionAsync(Guid? subjectId, Guid? lessonId, CancellationToken token)
    {
        var authority = await ReadStudyAuthorityAsync(token);
        var repository = _services.GetRequiredService<IContainerRepository>();
        string? subjectName = null, topicName = null, lessonDraft = null;
        if (subjectId is { } id)
        {
            var subjects = await repository.GetByModeAsync(HavenMode.Study, token);
            var subject = subjects.SingleOrDefault(item => item.Id == id && !item.IsArchived)
                ?? throw new SpacesWorkspaceActionRefusal("The Study subject is unavailable.");
            subjectName = subject.Name;
            if (lessonId is { } lesson)
            {
                var topic = (await repository.GetLessonsAsync(id, token)).SingleOrDefault(item => item.Id == lesson && item.SubjectId == id)
                    ?? throw new SpacesWorkspaceActionRefusal("The Study topic is unavailable.");
                topicName = topic.Name;
                // Use the current row from this exact subject, not a cached
                // My Progress tile. The whole suggestion is editable before Send.
                lessonDraft = StudyWorkspaceProjection.LessonDraft(subject, topic);
            }
        }
        else if (lessonId is not null) throw new SpacesWorkspaceActionRefusal("A Study topic requires its subject.");
        await DemandStudyAuthorityAsync(authority, token);
        var page = await NewChatSessionFactory().CreateNewAsync(token);
        _ownedChats.Add(page);
        var published = false;
        try
        {
            await page.StartStudyConversationAsync(subjectId, lessonId, subjectName, topicName, lessonDraft);
            await DemandStudyAuthorityAsync(authority, token);
            lock (_gate)
            {
                DemandAlive(); token.ThrowIfCancellationRequested(); PublishChatPage(page);
                _chatsBySpace[SpaceRegistry.StudySpaceId] = page; ObserveConversationRoute(page); published = true;
            }
            PublishStateChanged(); await RefreshSpacesConversationsAsync(token);
        }
        finally
        {
            if (!published)
            {
#if !ANDROID
                UnwireChatAssistants(page);
#endif
                await page.DisposeAsync(); _ownedChats.Remove(page);
            }
        }
    }
}
