using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Development;
using Haven.Desktop.Views.Pages.Tasks;
using Haven.Desktop.Views.Shell.NativePresentation;
using Haven.Desktop.ViewModels;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Spaces.Development;
using HavenOS.Apps.Spaces.Tasks;
#if !ANDROID
using Haven.Infrastructure;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    // Root supplies the original graph before routing. No issuer, actor, native Ready,
    // project, conversation, Task or Run is manufactured by this presentation binding.
    private CanonicalSpaceRoutes? _canonicalSpaceRoutes;
    private readonly System.Collections.Concurrent.ConcurrentQueue<object> _canonicalSpaceTaskPages = new();
    private InvalidOperationException? _canonicalPageCapacityRefusal;

    internal void ConfigureCanonicalSpaceTaskRoutes(SpaceRegistry originalSpaces,
        TaskExecutionCoordinator originalCanonical,
        Func<SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness>? bindOriginalNativeTaskFrame,
        DeveloperTaskWorkspaceService? originalDeveloper = null,
        Func<SpaceDeveloperView, DeveloperProjectWorkbenchPage>? createOriginalDevPage = null,
        ExecutionTraceService? originalTraces = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        _originalShellWork.DemandAdmission();
        ArgumentNullException.ThrowIfNull(originalSpaces);
        ArgumentNullException.ThrowIfNull(originalCanonical);
        if (_canonicalSpaceRoutes is not null)
            throw new InvalidOperationException("The original canonical Space composition is already bound.");
        if (_spaceRegistry is not null && !ReferenceEquals(_spaceRegistry, originalSpaces))
            throw new InvalidOperationException("The shell already uses a different original Space registry.");
        if (originalDeveloper is null && createOriginalDevPage is not null)
            throw new ArgumentException("A native Dev factory requires its SAME original Dev service.");
        var source = new SpaceTaskWorkspaceService(originalSpaces, _conversations, originalCanonical, originalTraces);
        var development = originalDeveloper is null ? null : new SpaceDevelopmentWorkspace(originalSpaces, source, originalDeveloper);
        _spaceRegistry = originalSpaces;
        _canonicalSpaceRoutes = new(source, originalCanonical, development, bindOriginalNativeTaskFrame, createOriginalDevPage);
    }

    private void OpenOriginalCanonicalTaskDashboard() =>
        StartOriginalShellEvent(OpenOriginalCanonicalTaskDashboardAsync);

    private Task OpenOriginalCanonicalTaskDashboardAsync(DesktopOriginalWorkLifetime.Original original) =>
        OpenOriginalCanonicalTaskDashboardAsync(original, SpaceRegistry.TasksSpaceId);

    // An already admitted caller may explicitly navigate to the canonical
    // dashboard without issuing a new-work intent. Its source-specific checks
    // never replace the enclosing shell owner's lifetime guard.
    private sealed record OriginalTaskDashboardNavigation(CanonicalSpaceRoutes Routes, SpaceDefinition Space,
        Func<bool> SourceCurrent, Func<Task<bool>> RevalidateBeforeMount,
        Func<SpaceTasksDashboardPage, bool> DestinationOwnerCurrent);

    private async Task<bool> OpenOriginalCanonicalTaskDashboardAsync(DesktopOriginalWorkLifetime.Original original,
        Guid actualSpaceId, OriginalTaskDashboardNavigation? navigation = null)
    {
        var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("The original Space task services are unconfigured.");
        if (navigation is null) original.BindPublicationGuard(() => !IsDisposed);
        else if (!ReferenceEquals(navigation.Routes, routes) || navigation.Space.Id != actualSpaceId ||
            !navigation.SourceCurrent()) return false;
        original.DemandPublication();
        // A maintained built-in ID selects an existing stored Space, never a ContextId.
        var actualSpace = navigation?.Space ?? await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
            () => SpacesRegistry.ReadExistingAsync(actualSpaceId, original.Token)));
        if (actualSpace is null || actualSpace.IsArchived)
            throw new InvalidOperationException("The actual stored Tasks Space is unavailable; initialize it through its existing owner.");

        // Both navigation routes acquire the same actual dashboard and
        // existing explicit new-work binding; neither creates a Task or chat.
        SpaceTasksDashboardPage CreateDashboard(Action<SpaceTasksDashboardPage>? capture = null)
        {
            DemandCanonicalPageAcquisition();
            var page = new SpaceTasksDashboardPage(routes.Source, routes.Canonical, actualSpace.Id,
                observation => OpenOriginalCanonicalTaskAsync(observation), null, null, _preferences,
                observation => OpenOriginalAuthorizedTaskAsync(observation));
            RetainOriginalCanonicalPage(page); // Before any tab/property/activation callback.
            capture?.Invoke(page);
#if !ANDROID
            // The originating dashboard's actual registered Space is a fixed
            // creation witness, including when its list displays All Tasks.
            // The current selection and authority are re-observed on invocation.
            if (actualSpace.Kind == SpaceKind.Tasks && routes.Canonical.HasAttemptAuthority &&
                _originalTeamChatHost is { } host && ReferenceEquals(host.Registry, _spaceRegistry) &&
                !host.AppLifetime.IsCancellationRequested && !host.WindowLifetime.IsCancellationRequested)
                page.BindOriginalScopedNewWork((dashboard, intent) =>
                    OpenOriginalExplicitTaskAsync(routes, actualSpace, dashboard, intent));
#endif
            return page;
        }

        var key = $"space-tasks-{actualSpace.Id:N}";
        if (navigation is null)
        {
            // Preserve the maintained Tasks rail/Space-manager entry unchanged.
            await PublishOriginalCanonicalTabAsync(original, () =>
            {
                var existing = OpenTabs.FirstOrDefault(tab => tab.Key == key);
                if (existing is not null) { SelectedTab = existing; return; }
                var page = CreateDashboard();
                original.DemandPublication();
                AddOrSelectTab(key, "9to1 Tasks", page, true, HavenSurface.Tasks, forceNewTab: true);
                // ApplySelectedTab owns the one actual ActivateAsync; never activate twice.
            });
            return true;
        }

        Dispatcher.UIThread.VerifyAccess();
        bool SameKey(WorkspaceTabViewModel tab) => tab.Key.Equals(key, StringComparison.OrdinalIgnoreCase);
        bool SameBinding(SpaceTasksDashboardPage page) =>
            _canonicalSpaceTaskPages.Any(retained => ReferenceEquals(retained, page)) &&
            page.HasOriginalDashboardBinding(routes.Source, routes.Canonical, actualSpace.Id, _preferences);
        bool SameTab(WorkspaceTabViewModel tab, SpaceTasksDashboardPage page) =>
            OpenTabs.Contains(tab) && tab.IsOriginalNavigationCurrent && !ReferenceEquals(_secondaryTab, tab) &&
            SameKey(tab) && tab.Surface == HavenSurface.Tasks && ReferenceEquals(tab.Page, page) && SameBinding(page);
        bool DestinationCurrent(WorkspaceTabViewModel tab, SpaceTasksDashboardPage page) =>
            original.IsPublicationCurrent && navigation.DestinationOwnerCurrent(page) && SameTab(tab, page) &&
            OpenTabs.Count(SameKey) == 1 && ReferenceEquals(SelectedTab, tab) && ReferenceEquals(CurrentPage, page) &&
            ReferenceEquals(PageContent?.Content, page);

        if (!await navigation.RevalidateBeforeMount() || !navigation.SourceCurrent()) return false;
        var matching = OpenTabs.Where(SameKey).ToArray();
        if (matching.Length > 1) return false;
        if (matching.Length == 1)
        {
            var tab = matching[0];
            if (tab.Page is not SpaceTasksDashboardPage page || !SameTab(tab, page)) return false;
            original.DemandPublication();
            // Select only this actual unsealed retained dashboard, never the
            // similarly named unrelated tab that AddOrSelectTab could replace.
            AcquireOriginalShellSynchronous(original, () => { SelectedTab = tab; return true; });
            return DestinationCurrent(tab, page);
        }

        SpaceTasksDashboardPage? acquired = null;
        bool publicationAttempted = false;
        try
        {
            if (!navigation.SourceCurrent()) return false;
            var page = AcquireOriginalShellSynchronous(original, () => CreateDashboard(actual => acquired = actual));
            // Construction can reenter. Join fresh scope/profile/Task actor
            // observations again before the same synchronous UI mount.
            if (!await navigation.RevalidateBeforeMount() || !navigation.SourceCurrent() ||
                !SameBinding(page) || OpenTabs.Any(SameKey)) return false;
            original.DemandPublication();
            publicationAttempted = true;
            AcquireOriginalShellSynchronous(original, () =>
            {
                AddOrSelectTab(key, "9to1 Tasks", page, true, HavenSurface.Tasks, forceNewTab: true);
                return true;
            });
            return SelectedTab is { } destination && DestinationCurrent(destination, page);
        }
        finally
        {
            // Only a definitely unpublished control is retired here. A
            // partially attempted mount stays in the actual shell cohort.
            if (acquired is { } page && !publicationAttempted)
                await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.CloseAndDrainAsync));
        }
    }

#if !ANDROID
    private Task<string?> OpenOriginalTasksFromAutomationAsync(CanonicalSpaceRoutes routes, OriginalTeamChatHost host,
        NativeAutomationsPage source, Func<bool> intentCurrent)
    {
        Dispatcher.UIThread.VerifyAccess();
        const string unavailable = "Tasks navigation is unavailable or the original view changed. No new task was created. Check Home and reopen Automations.";
        if (IsDisposed || _originalShellWork.IsRetiring || !intentCurrent()) return Task.FromResult<string?>(unavailable);
        return _originalShellWork.RunAsync<string?>(async original =>
        {
            Dispatcher.UIThread.VerifyAccess();
            if (SelectedTab is not { } sourceTab ||
                host.Provider.GetService<HostLocalTaskActorSource>() is not { } actorSource ||
                host.Provider.GetService<TaskRunPermissionAuthority>() is not { } authority)
                return unavailable;
            var edition = _edition;
            // This guard remains valid across the intended change of tab.
            // Withdrawn presentation is an expected refusal checked separately
            // before each read and mount, not a synthetic original-work fault.
            original.BindPublicationGuard(() => !IsDisposed && !host.AppLifetime.IsCancellationRequested &&
                !host.WindowLifetime.IsCancellationRequested);
            using var linked = original.CreateOwnedLinkedScope(host.AppLifetime, host.WindowLifetime);
            var token = linked.Token;
            bool CompositionCurrent()
            {
                Dispatcher.UIThread.VerifyAccess();
                return original.IsPublicationCurrent && !IsSplitView && _edition == edition &&
                    IsOriginalTeamChatHomeCurrent(host) && ReferenceEquals(_canonicalSpaceRoutes, routes) &&
                    ReferenceEquals(_spaceRegistry, host.Registry) && host.Registry.HasOriginalSettingsStore(_versionedSettings) &&
                    ReferenceEquals(host.Provider.GetService<SpaceRegistry>(), host.Registry) &&
                    ReferenceEquals(host.Provider.GetService<IConversationRepository>(), _conversations) &&
                    ReferenceEquals(host.Provider.GetService<UserPreferencesService>(), _preferences) &&
                    ReferenceEquals(host.Provider.GetService<TaskExecutionCoordinator>(), routes.Canonical) &&
                    ReferenceEquals(host.Provider.GetService<HostLocalTaskActorSource>(), actorSource) &&
                    ReferenceEquals(host.Provider.GetService<TaskRunPermissionAuthority>(), authority) &&
                    routes.Canonical.HasAttemptAuthority && routes.Canonical.HasOriginalAdmissionAuthority(authority);
            }
            bool SourceCurrent() => CompositionCurrent() && intentCurrent() && sourceTab.IsOriginalNavigationCurrent &&
                OpenTabs.Contains(sourceTab) && ReferenceEquals(SelectedTab, sourceTab) &&
                sourceTab.Surface == HavenSurface.Automations && ReferenceEquals(sourceTab.Page, source) &&
                ReferenceEquals(CurrentPage, source) && ReferenceEquals(PageContent?.Content, source) &&
                ReferenceEquals(TopLevel.GetTopLevel(source), host.Window);

            if (!SourceCurrent()) return unavailable;
            var homeRevision = host.Home.Runtime.Current.Revision;
            void OwnSource(Action action) => AcquireOriginalShellSynchronous(original, () => { action(); return true; });
            void RetainSource(Task actual) => _ = original.AwaitAsync(actual);
            static bool ValidLocalActor(AuthenticatedResourceActor? actor) => actor is not null &&
                actor.AccountId is null && actor.OrganisationId is null &&
                !string.IsNullOrWhiteSpace(actor.ActorId) && !string.IsNullOrWhiteSpace(actor.ProfileId) &&
                !string.IsNullOrWhiteSpace(actor.AuthenticationRevision);

            async Task<AuthenticatedResourceActor?> ReadHomeActorAsync()
            {
                if (!SourceCurrent() || host.Home.Runtime.Current.Revision != homeRevision) return null;
                var stored = await original.AwaitAsync(AcquireOriginalShellSynchronous(original, () => host.Home.StateStore.ReadAsync(token)));
                if (!stored.IsSuccess || stored.State is null)
                    throw new InvalidDataException("The original Home profile state is unavailable; preserve it for recovery.");
                // The same existing-profile admission as the scoped Tasks
                // owner. Never create an absent local identity for navigation.
                if (!SourceCurrent() || stored.State.Records.Count(row => row.RecordId == "home.local-profile") != 1) return null;
                var actor = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Home.Profiles.GetCurrentAsync(OwnSource, RetainSource, token).AsTask()));
                if (!ValidLocalActor(actor) || !SourceCurrent()) return null;
                var allowed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Home.Profiles.CheckAsync(stored.State, actor!, HomeStateCommitPhase.Publication,
                        OwnSource, RetainSource, token).AsTask()));
                return allowed && SourceCurrent() && host.Home.Runtime.Current.Revision == homeRevision ? actor : null;
            }

            var homeActor = await ReadHomeActorAsync();
            if (homeActor is null || !SourceCurrent()) return unavailable;
            var taskObservation = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => routes.Canonical.ObserveOriginalTaskActorWithinSourceAsync(OwnSource, RetainSource, token)));
            if (!SourceCurrent() || !taskObservation.IsConfigured || !ValidLocalActor(taskObservation.Actor) ||
                !routes.Canonical.IsIssuedOriginalTaskActorObservation(taskObservation, actorSource)) return unavailable;
            var taskActor = taskObservation.Actor!;
            var readiness = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => WindowsHomeSameProcessRuntimeObservation.CheckAsync(host.Provider, host.Home,
                    host.AppLifetime, host.WindowLifetime, OwnSource, original.DemandPublication, token)));
            bool ReadyNow() => CompositionCurrent() && readiness.State == CuiSceneAvailabilityState.Ready &&
                host.Home.Runtime.Current.Revision == homeRevision &&
                WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(host.Provider, host.Home, readiness).State
                    == CuiSceneAvailabilityState.Ready;
            async Task<bool> SameTaskActorAtBoundaryAsync()
            {
                if (!SourceCurrent() || !ReadyNow()) return false;
                // The actual configured OS actor observation is synchronous.
                // A delayed observation is joined/refused, not a later hidden
                // tab publication after the user changed the presentation.
                var actual = AcquireOriginalShellSynchronous(original, () => actorSource.GetCurrentAsync(token).AsTask());
                var synchronous = actual.IsCompletedSuccessfully;
                var actor = await original.AwaitAsync(actual);
                return synchronous && actor == taskActor && SourceCurrent() && ReadyNow();
            }
            if (!SourceCurrent() || !ReadyNow() || await ReadHomeActorAsync() != homeActor ||
                !await SameTaskActorAtBoundaryAsync()) return unavailable;

            // The named Open Tasks action chooses the maintained built-in
            // dashboard, not a Task/Run, container or inferred conversation.
            var observedSpace = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Registry.ReadExistingAsync(SpaceRegistry.TasksSpaceId, token)));
            if (observedSpace is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Tasks } ||
                observedSpace.Id != SpaceRegistry.TasksSpaceId || !SourceCurrent() || !ReadyNow()) return unavailable;

            async Task<bool> RevalidateBeforeMount()
            {
                if (!SourceCurrent() || !ReadyNow() || await ReadHomeActorAsync() != homeActor ||
                    !await SameTaskActorAtBoundaryAsync()) return false;
                var fresh = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => host.Registry.ReadExistingAsync(observedSpace.Id, token)));
                if (fresh is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Tasks } ||
                    fresh.Id != observedSpace.Id || fresh.Revision != observedSpace.Revision ||
                    !SourceCurrent() || !ReadyNow()) return false;
                return await SameTaskActorAtBoundaryAsync();
            }

            var navigation = new OriginalTaskDashboardNavigation(routes, observedSpace,
                () => SourceCurrent() && ReadyNow(), RevalidateBeforeMount,
                page => ReadyNow() && ReferenceEquals(TopLevel.GetTopLevel(page), host.Window));
            return await OpenOriginalCanonicalTaskDashboardAsync(original, observedSpace.Id, navigation)
                ? null : unavailable;
        });
    }
#endif

    private Task OpenOriginalCanonicalTaskAsync(SpaceTaskObservation captured) =>
        _originalShellWork.RunAsync(original => OpenOriginalCanonicalTaskAsync(original, captured));

    private async Task OpenOriginalCanonicalTaskAsync(DesktopOriginalWorkLifetime.Original original, SpaceTaskObservation captured)
    {
        var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("The original Space task services are unconfigured.");
        original.BindPublicationGuard(() => !IsDisposed);
        original.DemandPublication();
        void OwnRawSource(Action callback) => AcquireOriginalShellSynchronous(original, () => { callback(); return true; });
        var current = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
            () => routes.Source.ReadAsync(captured.SpaceId, captured.Conversation.Id, original.Token, OwnRawSource)));
        if (current.Snapshot?.TaskId != captured.Snapshot?.TaskId || current.Snapshot?.ExecutionId != captured.Snapshot?.ExecutionId)
            throw new InvalidOperationException("The acknowledged Task/Run changed. Reopen the current observation rather than replace work.");
        var actualSpace = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
            () => SpacesRegistry.ReadExistingAsync(current.SpaceId, original.Token)));
        if (actualSpace is null || actualSpace.IsArchived || actualSpace.Revision != current.SpaceRevision)
            throw new InvalidOperationException("The original Space changed during task open.");
        var projectReferences = (actualSpace.ContextReferences ?? [])
            .Where(reference => reference.Kind == SpaceContextReferenceKind.ConnectedEntity && reference.OwnerAppId == "dev")
            .Where(reference => SpaceDevelopmentWorkspace.ReadLink(reference).ConversationId == current.Conversation.Id).ToArray();
        if (projectReferences.Length > 1)
            throw new InvalidDataException("The original task has ambiguous Dev project references; select one through the owning Space editor.");
        SpaceTaskWidgetPage? acquiredPage = null;
        OriginalTaskFrameReadiness? acquiredReadiness = null;
        Task<NativeCanonicalTaskSceneReadiness>? actualReadinessAcquisition = null;
        await PublishOriginalCanonicalTabAsync(original, () =>
        {
            var key = $"space-task-{current.Conversation.Id:N}-{current.Snapshot?.TaskId:N}-{current.Snapshot?.ExecutionId:N}";
            var existing = OpenTabs.FirstOrDefault(tab => tab.Key == key);
            if (existing is not null) { SelectedTab = existing; return; }
            var bindFrame = routes.BindOriginalFrame ?? throw new InvalidOperationException("The genuine native Task frame/readiness owner is unconfigured.");
            DemandCanonicalPageAcquisition();
            var readiness = new OriginalTaskFrameReadiness();
            SpaceTaskWidgetPage? page = null;
            page = new SpaceTaskWidgetPage(routes.Source, routes.Canonical, current.SpaceId, current.Conversation.Id,
                readiness, routes.Development, projectReferences.SingleOrDefault()?.ContextId,
                routes.CreateOriginalDevPage is null && _captureOriginalCanonicalDevPage is null ? null :
                    view => OpenOriginalCanonicalDevAsync(page!, view),
                current.Snapshot?.TaskId, current.Snapshot?.ExecutionId);
            RetainOriginalCanonicalPage(page); // Late acquisition stays in the shell cohort even if binding seals it.
            acquiredPage = page; acquiredReadiness = readiness;
            page.BindOriginalComposerPreferences(_preferences);
            actualReadinessAcquisition = page.AcquireOriginalNativeReadinessAsync(bindFrame);
        });
        if (actualReadinessAcquisition is null || acquiredPage is null || acquiredReadiness is null)
            return; // Existing tab selection acquired no new product/source.
        var actualReadiness = await original.AwaitAsync(actualReadinessAcquisition);
        await PublishOriginalCanonicalTabAsync(original, () =>
        {
            acquiredReadiness.Bind(actualReadiness);
            original.DemandPublication();
            var key = $"space-task-{current.Conversation.Id:N}-{current.Snapshot?.TaskId:N}-{current.Snapshot?.ExecutionId:N}";
            AddOrSelectTab(key, current.Conversation.Title, acquiredPage, true, HavenSurface.Tasks, forceNewTab: true);
        });
    }

    private Task OpenOriginalAuthorizedTaskAsync(AuthorizedTaskContextObservation captured) =>
        _originalShellWork.RunAsync(original => OpenOriginalAuthorizedTaskAsync(original, captured));

    // A displayed context selects the task; fresh source authorization grants the read.
    // Keep the exact Task/Run/context across the await, never the latest task in a chat.
    internal Task OpenOriginalTaskWorkspaceAsync(ProviderExecutionContext captured)
    {
        ArgumentNullException.ThrowIfNull(captured);
        if (captured.TaskId == Guid.Empty || captured.ExecutionId == Guid.Empty || captured.ContextId == Guid.Empty)
            throw new ArgumentException("An exact Task/Run/context is required.", nameof(captured));
        return _originalShellWork.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed); original.DemandPublication();
            var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("The original Task services are unconfigured.");
            void OwnRawSource(Action callback) => AcquireOriginalShellSynchronous(original, () => { callback(); return true; });
            var current = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => routes.Source.ReadTaskAsync(captured.TaskId, original.Token, OwnRawSource)));
            if (current.Snapshot.TaskId != captured.TaskId || current.Snapshot.ExecutionId != captured.ExecutionId ||
                current.ContextId != captured.ContextId)
                throw new InvalidOperationException("The selected original Task/Run/context changed before navigation.");
            await OpenOriginalAuthorizedTaskAsync(original, current);
        });
    }

    private async Task OpenOriginalAuthorizedTaskAsync(DesktopOriginalWorkLifetime.Original original,
        AuthorizedTaskContextObservation captured)
    {
        var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("The original Task services are unconfigured.");
        original.BindPublicationGuard(() => !IsDisposed); original.DemandPublication();
        void OwnRawSource(Action callback) => AcquireOriginalShellSynchronous(original, () => { callback(); return true; });
        var current = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
            () => routes.Source.ReadSelectionAsync(captured.Selection, original.Token, OwnRawSource)));
        SpaceTaskWidgetPage? acquiredPage = null;
        OriginalTaskFrameReadiness? acquiredReadiness = null;
        Task<NativeCanonicalTaskSceneReadiness>? actualReadinessAcquisition = null;
        var key = $"space-task-{current.ContextId:N}-{current.Snapshot.TaskId:N}-{current.Snapshot.ExecutionId:N}";
        await PublishOriginalCanonicalTabAsync(original, () =>
        {
            var existing = OpenTabs.FirstOrDefault(tab => tab.Key == key);
            if (existing is not null) { SelectedTab = existing; return; }
            var bindFrame = routes.BindOriginalFrame ?? throw new InvalidOperationException("The genuine native Task frame/readiness owner is unconfigured.");
            DemandCanonicalPageAcquisition();
            var readiness = new OriginalTaskFrameReadiness();
            var page = new SpaceTaskWidgetPage(routes.Source, routes.Canonical, current.Selection, readiness);
            RetainOriginalCanonicalPage(page); // Same genuine native owner cohort, before any callback.
            acquiredPage = page; acquiredReadiness = readiness;
            page.BindOriginalComposerPreferences(_preferences);
            actualReadinessAcquisition = page.AcquireOriginalNativeReadinessAsync(bindFrame);
        });
        if (actualReadinessAcquisition is null || acquiredPage is null || acquiredReadiness is null) return;
        var actualReadiness = await original.AwaitAsync(actualReadinessAcquisition);
        await PublishOriginalCanonicalTabAsync(original, () =>
        {
            acquiredReadiness.Bind(actualReadiness); original.DemandPublication();
            AddOrSelectTab(key, current.Title, acquiredPage, true, HavenSurface.Tasks, forceNewTab: true);
        });
        // This opens the SAME authorized task. It never configures Tasks mode, creates
        // a conversation, changes nullable Space origin, resumes, or submits new work.
    }

    private Task OpenOriginalCanonicalTaskSpaceAsync(Guid actualSpaceId) =>
        _originalShellWork.RunAsync(original => OpenOriginalCanonicalTaskDashboardAsync(original, actualSpaceId));

    private Task OpenOriginalSpaceTaskConversationAsync(Conversation conversation) =>
        _originalShellWork.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed);
            var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("Canonical Space services are unconfigured.");
            if (conversation.Mode != HavenMode.Tasks || conversation.SpaceId is not { } spaceId)
                throw new InvalidOperationException("An existing Tasks conversation and its actual Space are required.");
            void OwnRawSource(Action callback) => AcquireOriginalShellSynchronous(original, () => { callback(); return true; });
            var actual = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => routes.Source.ReadAsync(spaceId, conversation.Id, original.Token, OwnRawSource)));
            // Reopen only; this path never calls ConfigureTaskMode, Submit or Begin.
            await OpenOriginalCanonicalTaskAsync(original, actual);
        });

    private Task OpenOriginalCanonicalDevAsync(SpaceDeveloperView captured) =>
        OpenOriginalCanonicalDevAsync(null, captured); // Exact old Func caller remains source compatible.

    private Task OpenOriginalCanonicalDevAsync(SpaceTaskWidgetPage? originalTaskPage, SpaceDeveloperView captured) =>
        _originalShellWork.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed);
            var routes = _canonicalSpaceRoutes ?? throw new InvalidOperationException("Canonical Space services are unconfigured.");
            var development = routes.Development ?? throw new InvalidOperationException("The SAME original Dev owner is unconfigured.");
            var factory = routes.CreateOriginalDevPage;
            if (factory is null && _captureOriginalCanonicalDevPage is null)
                throw new InvalidOperationException("The genuine native Dev document/frame factory is unconfigured.");
            void OwnRawSource(Action callback) => AcquireOriginalShellSynchronous(original, () => { callback(); return true; });
            var current = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => development.OpenAsync(captured.Space.Id, captured.ContextReferenceId, original.Token, OwnRawSource)));
            if (current.Link != captured.Link || current.Project.Reference != captured.Project.Reference)
                throw new InvalidOperationException("The original embedded project reference changed; refresh before opening it.");
            await PublishOriginalCanonicalTabAsync(original, () =>
            {
                var key = $"space-dev-{current.Space.Id:N}-{current.ContextReferenceId:N}-{current.Task.Snapshot!.ExecutionId:N}";
                var existing = OpenTabs.FirstOrDefault(tab => tab.Key == key);
                if (existing is not null) { SelectedTab = existing; return; }
                DemandCanonicalPageAcquisition();
                DeveloperProjectWorkbenchPage page;
                if (_captureOriginalCanonicalDevPage is { } captureFactory)
                {
                    var actualOrigin = originalTaskPage ?? throw new InvalidOperationException("A genuine originating native Task binder is required for Dev child readiness.");
                    var issuer = actualOrigin.GetOriginalDevelopmentReadinessIssuer();
                    DeveloperProjectWorkbenchPage? retained = null;
                    void CapturePartial(DeveloperProjectWorkbenchPage actual)
                    {
                        RetainOriginalCanonicalPage(actual); // Before any constructor publication or later refusal.
                        if (retained is not null && !ReferenceEquals(retained, actual))
                            throw new InvalidOperationException("The native factory returned multiple different partial Dev pages.");
                        retained = actual;
                    }
                    page = AcquireOriginalShellSynchronous(original, () => captureFactory(current,
                        actual => AcquireOriginalShellSynchronous(original, () => issuer.BindOriginalDevelopment(actual)),
                        CapturePartial, CancellationToken.None));
                    if (!ReferenceEquals(retained, page))
                    {
                        if (page is not null) RetainOriginalCanonicalPage(page);
                        throw new InvalidOperationException("The SAME actual partial Dev page was not captured before constructor publication.");
                    }
                }
                else
                {
                    page = AcquireOriginalShellSynchronous(original, () => factory!(current));
                    RetainOriginalCanonicalPage(page); // Maintained old Func path has its original constructor prerequisite.
                }
                original.DemandPublication();
                AddOrSelectTab(key, current.Project.Project.Name, page, true, HavenSurface.Studio, forceNewTab: true);
                // The factory keeps the original explicit business token, never original.Token.
            });
        });

#if !ANDROID
    private Task<string?> OpenOriginalExplicitTaskAsync(CanonicalSpaceRoutes routes, SpaceDefinition observedSpace,
        SpaceTasksDashboardPage dashboard, SpaceTasksDashboardPage.OriginalNewWorkIntent intent) =>
        _originalShellWork.RunAsync<string?>(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed);
            // Dashboard work can resume off the UI thread after its own busy
            // publication. Join both the real UI dispatch and the actual shell
            // operation it acquires, with no inferred CurrentChat target.
            var dispatch = AcquireOriginalShellSynchronous(original, () =>
                Dispatcher.UIThread.InvokeAsync<Task<string?>>(() =>
                    AcquireOriginalShellSynchronous(original, () =>
                        OpenOriginalExplicitTaskOnUiAsync(original, routes, observedSpace, dashboard, intent))).GetTask());
            return await original.AwaitAsync(await original.AwaitAsync(dispatch));
        });

    private async Task<string?> OpenOriginalExplicitTaskOnUiAsync(DesktopOriginalWorkLifetime.Original original,
        CanonicalSpaceRoutes routes, SpaceDefinition observedSpace, SpaceTasksDashboardPage dashboard,
        SpaceTasksDashboardPage.OriginalNewWorkIntent intent)
    {
        Dispatcher.UIThread.VerifyAccess();
        const string unavailable = "The selected Tasks Space or authenticated task owner is unavailable or changed. Check Home, then close and reopen this Tasks dashboard before trying again.";
        const string acknowledged = "A new task draft save was acknowledged in the selected Space, but its workspace or authority changed. The instruction was not handed off. Check the existing Tasks Space before creating another task.";
        const string uncertain = "The new task draft could not be confirmed. No automatic instruction was handed off. Check the existing Tasks Space before trying again.";
        // Reuse the actual primary Windows composition already bound for
        // native Space routes. This is not Team Chat admission, a global DI
        // fallback, a fabricated actor or a second task authority.
        if (_originalTeamChatHost is not { } host || !IsOriginalTeamChatHomeCurrent(host) ||
            observedSpace.Kind != SpaceKind.Tasks || observedSpace.Id == Guid.Empty || observedSpace.IsArchived ||
            SelectedTab is not { } sourceTab ||
            host.Provider.GetService<HostLocalTaskActorSource>() is not { } actorSource ||
            host.Provider.GetService<TaskRunPermissionAuthority>() is not { } authority)
            return unavailable;
        var edition = _edition;
        original.BindPublicationGuard(() => !IsDisposed && !host.AppLifetime.IsCancellationRequested &&
            !host.WindowLifetime.IsCancellationRequested);
        using var linked = original.CreateOwnedLinkedScope(host.AppLifetime, host.WindowLifetime);
        var token = linked.Token;

        bool CompositionCurrent()
        {
            Dispatcher.UIThread.VerifyAccess();
            return original.IsPublicationCurrent && !IsSplitView && _edition == edition &&
                IsOriginalTeamChatHomeCurrent(host) && ReferenceEquals(_canonicalSpaceRoutes, routes) &&
                ReferenceEquals(_spaceRegistry, host.Registry) && host.Registry.HasOriginalSettingsStore(_versionedSettings) &&
                ReferenceEquals(host.Provider.GetService<SpaceRegistry>(), host.Registry) &&
                ReferenceEquals(host.Provider.GetService<IConversationRepository>(), _conversations) &&
                ReferenceEquals(host.Provider.GetService<UserPreferencesService>(), _preferences) &&
                ReferenceEquals(host.Provider.GetService<TaskExecutionCoordinator>(), routes.Canonical) &&
                ReferenceEquals(host.Provider.GetService<HostLocalTaskActorSource>(), actorSource) &&
                ReferenceEquals(host.Provider.GetService<TaskRunPermissionAuthority>(), authority) &&
                routes.Canonical.HasAttemptAuthority && routes.Canonical.HasOriginalAdmissionAuthority(authority);
        }

        bool SourceCurrent() => CompositionCurrent() && ReferenceEquals(SelectedTab, sourceTab) &&
            ReferenceEquals(sourceTab.Page, dashboard) && ReferenceEquals(CurrentPage, dashboard) &&
            ReferenceEquals(PageContent?.Content, dashboard) && OpenTabs.Contains(sourceTab) &&
            dashboard.IsCurrentOriginalNewWorkIntent(intent);

        bool SameSpace(SpaceDefinition? space) => space is { IsArchived: false, Kind: SpaceKind.Tasks } &&
            space.Id == observedSpace.Id && space.IsBuiltIn == observedSpace.IsBuiltIn &&
            space.Revision == observedSpace.Revision;

        var homeRevision = host.Home.Runtime.Current.Revision;
        AuthenticatedResourceActor? admittedHomeActor = null, admittedTaskActor = null;
        CuiSceneAvailability? readiness = null;
        void OwnSource(Action action) => AcquireOriginalShellSynchronous(original, () => { action(); return true; });
        void RetainSource(Task actual) => _ = original.AwaitAsync(actual);
        static bool ValidLocalActor(AuthenticatedResourceActor? actor) => actor is not null &&
            actor.AccountId is null && actor.OrganisationId is null &&
            !string.IsNullOrWhiteSpace(actor.ActorId) && !string.IsNullOrWhiteSpace(actor.ProfileId) &&
            !string.IsNullOrWhiteSpace(actor.AuthenticationRevision);

        async Task<AuthenticatedResourceActor?> ReadHomeActorAsync(Func<bool> current)
        {
            if (!current() || host.Home.Runtime.Current.Revision != homeRevision) return null;
            var stored = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Home.StateStore.ReadAsync(token)));
            if (!stored.IsSuccess || stored.State is null)
                throw new InvalidDataException("The original Home profile state is unavailable; preserve it for recovery.");
            // Like the existing primary native Space route, never create a
            // missing local identity merely to open a new Task workspace.
            if (!current() || stored.State.Records.Count(row => row.RecordId == "home.local-profile") != 1)
                return null;
            var actor = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Home.Profiles.GetCurrentAsync(OwnSource, RetainSource, token).AsTask()));
            if (!ValidLocalActor(actor) || !current()) return null;
            var allowed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Home.Profiles.CheckAsync(stored.State, actor!, HomeStateCommitPhase.Publication,
                    OwnSource, RetainSource, token).AsTask()));
            return allowed && current() && host.Home.Runtime.Current.Revision == homeRevision ? actor : null;
        }

        bool ReadyNow() => CompositionCurrent() && readiness is not null &&
            host.Home.Runtime.Current.Revision == homeRevision &&
            WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(host.Provider, host.Home, readiness).State
                == CuiSceneAvailabilityState.Ready;

        async Task<bool> SameTaskActorAtBoundaryAsync(Func<bool> current, AuthenticatedResourceActor expected)
        {
            if (!current()) return false;
            // The configured HostLocalTaskActorSource performs its actual OS
            // token/profile read synchronously. Preserve that exact observation;
            // an unexpectedly deferred source is joined but cannot authorize
            // an automatic post-mount composer handoff across an input gap.
            var actual = AcquireOriginalShellSynchronous(original, () => actorSource.GetCurrentAsync(token).AsTask());
            var synchronous = actual.IsCompletedSuccessfully;
            var actor = await original.AwaitAsync(actual);
            return synchronous && current() && actor == expected;
        }

        async Task<bool> RevalidateAsync(Func<bool> current)
        {
            if (!current() || !SameSpace(await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Registry.ReadExistingAsync(observedSpace.Id, token)))) || !current())
                return false;
            var homeActor = await ReadHomeActorAsync(current);
            if (homeActor is null || admittedHomeActor is not null && homeActor != admittedHomeActor) return false;
            // Observe the SAME authority's actually configured Task actor.
            // Home and Task identities are different independent domains.
            var observed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => routes.Canonical.ObserveOriginalTaskActorWithinSourceAsync(OwnSource, RetainSource, token)));
            if (!current() || !observed.IsConfigured || !ValidLocalActor(observed.Actor) ||
                !routes.Canonical.IsIssuedOriginalTaskActorObservation(observed, actorSource) ||
                admittedTaskActor is not null && observed.Actor != admittedTaskActor)
                return false;
            if (readiness is null)
            {
                readiness = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => WindowsHomeSameProcessRuntimeObservation.CheckAsync(host.Provider, host.Home,
                        host.AppLifetime, host.WindowLifetime, OwnSource, original.DemandPublication, token)));
            }
            if (!current() || readiness is not { State: CuiSceneAvailabilityState.Ready } ||
                await ReadHomeActorAsync(current) != homeActor || !current()) return false;
            var confirmed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => host.Registry.ReadExistingAsync(observedSpace.Id, token)));
            if (!current() || !SameSpace(confirmed) ||
                !await SameTaskActorAtBoundaryAsync(current, observed.Actor!) || !ReadyNow()) return false;
            admittedHomeActor ??= homeActor;
            admittedTaskActor ??= observed.Actor;
            return true;
        }

        string Refuse(string message)
        {
            // Once the original dashboard is withdrawn, its own generation
            // cannot legitimately publish a refusal into a replacement view.
            if (!IsDisposed && (message != unavailable || !SourceCurrent()))
                _notifications.Show("Task workspace", message, ToastKind.Warning, TimeSpan.FromSeconds(8));
            return message;
        }

        if (!await RevalidateAsync(SourceCurrent)) return Refuse(unavailable);
        NewChatPage? page = null;
        bool publicationAttempted = false, assignmentAttempted = false, assignmentAcknowledged = false,
            handoffAttempted = false;
        try
        {
            if (!SourceCurrent() || !ReadyNow()) return Refuse(unavailable);
            DemandCanonicalPageAcquisition();
            page = AcquireOriginalShellSynchronous(original, CreateNewChatPage);
            RetainOriginalCanonicalPage(page); // Capture the actual acquired owner before its later work.
            await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.JoinAdmittedOriginalWorkAsync));
            if (!SourceCurrent()) return Refuse(unavailable);
            page.ConfigureTaskMode(); // Same fresh in-memory Tasks target as the canonical Spaces host.
            var fresh = page.CurrentConversation;
            if (fresh.Id == Guid.Empty || fresh.Mode != HavenMode.Tasks || fresh.Kind != ConversationKind.Task ||
                fresh.SpaceId is not null || fresh.ContainerId is not null || fresh.IsArchived || fresh.IsTemporary || page.HasStarted)
                return Refuse(unavailable);
            using var opening = _nativeOrganisationSessions?.TryBeginOriginalConversationOpening(fresh.Id);
            if (opening is null) return Refuse(unavailable);
            await original.AwaitAsync(ConfigureOriginalCanonicalTaskCatalogueAsync(original, page));
            if (!SourceCurrent() || page.CurrentConversation != fresh || page.HasStarted) return Refuse(unavailable);
            // An existing row cannot become the fresh task's assignment target
            // even on an unexpected identity collision. This is an observation,
            // not a new cross-store CAS or a replacement repository.
            if (await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => _conversations.GetAsync(fresh.Id, token))) is not null ||
                !await RevalidateAsync(SourceCurrent) || page.CurrentConversation != fresh || page.HasStarted ||
                !SourceCurrent() || !ReadyNow()) return Refuse(unavailable);

            // The user's actual Blank/Delegate action already requested a new
            // conversation. Exactly the established generic ConfigureTaskMode
            // -> AssignSpace owner persists that fresh row once and only in
            // this Space. No extra Fresh/flush, unassigned save or default fallback.
            assignmentAttempted = true;
            await original.AwaitAsync(AcquireOriginalShellSynchronous(original, () => page.AssignSpaceAsync(observedSpace.Id)));
            assignmentAcknowledged = true;
            var assigned = page.CurrentConversation;
            bool AssignedCurrent() => page.CanRestoreWorkspace && page.CurrentConversation == assigned &&
                assigned.Id == fresh.Id && assigned.SpaceId == observedSpace.Id && assigned.Mode == HavenMode.Tasks &&
                assigned.Kind == ConversationKind.Task && assigned.ContainerId is null &&
                !assigned.IsArchived && !assigned.IsTemporary && !page.HasStarted && !page.IsSending &&
                !page.HasWorkDraft && page.PendingComposerAttachments.Count == 0;

            async Task<bool> ReadAssignedAsync(Func<bool> current)
            {
                if (!current() || !AssignedCurrent()) return false;
                var saved = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                    () => _conversations.GetAsync(assigned.Id, token)));
                return current() && AssignedCurrent() && saved == assigned;
            }

            if (!await ReadAssignedAsync(SourceCurrent) || !await RevalidateAsync(SourceCurrent) ||
                !SourceCurrent() || !AssignedCurrent() || !ReadyNow()) return Refuse(acknowledged);

            // We are still on the actual UI continuation after the final fresh
            // scope/authority read. No intervening dispatch before this mount.
            var key = "task-run-" + fresh.Id.ToString("N");
            var originalTarget = page.CaptureOriginalShellConversationTarget();
            if (originalTarget is null || OpenTabs.Any(tab => tab.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                return Refuse(acknowledged); // No replacement of an unrelated tab.
            original.DemandPublication();
            publicationAttempted = true;
            AcquireOriginalShellSynchronous(original, () =>
            {
                AddOrSelectTab(key, "Run Task", page, true, HavenSurface.Tasks, forceNewTab: true);
                ApplyShellVisualState();
                return true;
            });
            var mounted = CaptureShellConversation();
            if (mounted is not { New: { } destination } || !ReferenceEquals(destination, page) ||
                mounted.Tab.Key != key || !Equals(mounted.NewTarget, originalTarget)) return Refuse(acknowledged);
            bool DestinationCurrent() => CompositionCurrent() && IsCurrentShellConversation(mounted) &&
                OpenTabs.Contains(mounted.Tab) && AssignedCurrent();

            if (intent.Instruction is null)
            {
                if (!DestinationCurrent() || !ReadyNow()) return Refuse(acknowledged);
                page.FocusComposer(); // Blank CTA is not execution.
                return null;
            }

            // The complete fresh row/Space/Home/issued Task-actor revalidation
            // immediately preceded this synchronous mount. Native callbacks
            // can reenter, so confirm the actual mounted original target and
            // the SAME actual OS Task actor again, with no asynchronous input
            // gap before the handoff. A delayed actor read is joined/refused.
            if (admittedTaskActor is null || !await SameTaskActorAtBoundaryAsync(DestinationCurrent, admittedTaskActor) ||
                !DestinationCurrent() || !ReadyNow()) return Refuse(acknowledged);
            original.DemandPublication();
            handoffAttempted = true;
            await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                () => page.SubmitOriginalInstructionAsync(intent.Instruction)));
            return null; // Actual composer handoff, not provider/task completion.
        }
        catch
        {
            // A real fault is still retained by the existing lifetime. Never
            // classify an ambiguous storage exception as no-write or retry it.
            if (handoffAttempted)
                Refuse("The explicit instruction handoff could not be confirmed. No retry was attempted; inspect the existing task workspace.");
            else if (assignmentAcknowledged) Refuse(acknowledged);
            else if (assignmentAttempted) Refuse(uncertain);
            throw;
        }
        finally
        {
            if (page is not null && !publicationAttempted)
            {
                // Retire only an actually unpublished native control. Never
                // auto-delete an acknowledged (or ambiguous) saved task row;
                // a partially published owner stays in the original shell cohort.
                await original.AwaitAsync(AcquireOriginalShellSynchronous(original, page.CloseAndDrainAsync));
            }
        }
    }
#endif

    private async Task ConfigureOriginalCanonicalTaskCatalogueAsync(DesktopOriginalWorkLifetime.Original original, NewChatPage page)
    {
        // Same catalogue/domain inputs as the maintained ConfigureAddMenuAsync, with
        // every independently acquired raw Task joined even when a sibling fails.
        Task<IReadOnlyList<AgentDefinition>>? agents = null;
        Task<IReadOnlyList<CapabilityDefinition>>? capabilities = null;
        Task<IReadOnlyList<PromptDefinition>>? instructions = null;
        Task<IReadOnlyList<ModeDefinition>>? apps = null;
        try
        {
            original.DemandPublication(); agents = AcquireOriginalShellSynchronous(original, () => _catalog.GetAgentsAsync(CancellationToken.None));
            original.DemandPublication(); capabilities = AcquireOriginalShellSynchronous(original, () => _capabilityRegistry.DiscoverAsync(CurrentCapabilityPlatform, CancellationToken.None));
            original.DemandPublication(); instructions = AcquireOriginalShellSynchronous(original, () => _catalog.GetPromptsAsync(CancellationToken.None));
            original.DemandPublication(); apps = AcquireOriginalShellSynchronous(original, () => _modeRegistry.GetModesAsync(CancellationToken.None));
        }
        catch (Exception error) { original.Retain(error); }
        foreach (var actual in new Task?[] { agents, capabilities, instructions, apps }.OfType<Task>())
            try { await original.AwaitAsync(actual); } catch (Exception error) { original.Capture(actual, error); }
        original.ThrowRetained();
        if (agents is null || capabilities is null || instructions is null || apps is null)
            throw new InvalidOperationException("No complete original catalogue was acquired.");
        IReadOnlyList<ModeDefinition> actualApps = apps.Result;
#if ANDROID
        var installed = await original.AwaitAsync(AcquireOriginalShellSynchronous(original, GetInstalledAndroidAppDefinitionsAsync));
        actualApps = actualApps.Concat(installed).ToArray();
#endif
        await PublishOriginalCanonicalTabAsync(original, () =>
        {
            original.DemandPublication(); _availableCapabilities = capabilities.Result;
            original.DemandPublication(); page.SetAddCatalogue(agents.Result, capabilities.Result, instructions.Result, actualApps);
            original.DemandPublication(); RefreshContextualActions(); original.DemandPublication();
        });
    }

    private void DemandCanonicalPageAcquisition()
    {
        Dispatcher.UIThread.VerifyAccess();
        _originalShellWork.DemandAdmission();
        if (_canonicalPageCapacityRefusal is not null) throw _canonicalPageCapacityRefusal;
        if (_canonicalSpaceTaskPages.Count >= 128)
            throw _canonicalPageCapacityRefusal = new InvalidOperationException("The canonical page cohort requires external shell retirement at its finite bound.");
    }
    private void RetainOriginalCanonicalPage(object page)
    {
        ArgumentNullException.ThrowIfNull(page);
        // Capture first, even if a constructor/factory callback has just requested retirement.
        _canonicalSpaceTaskPages.Enqueue(page);
    }
    private Task PublishOriginalCanonicalTabAsync(DesktopOriginalWorkLifetime.Original original, Action callback) =>
        original.AwaitAsync(AcquireOriginalShellSynchronous(original, () => Dispatcher.UIThread.InvokeAsync(() =>
            AcquireOriginalShellSynchronous(original, () => { original.DemandPublication(); callback(); original.DemandPublication(); return true; })).GetTask()));

    private sealed record CanonicalSpaceRoutes(SpaceTaskWorkspaceService Source, TaskExecutionCoordinator Canonical,
        SpaceDevelopmentWorkspace? Development, Func<SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness>? BindOriginalFrame,
        Func<SpaceDeveloperView, DeveloperProjectWorkbenchPage>? CreateOriginalDevPage);
    private sealed class OriginalTaskFrameReadiness : ICuiSceneReadiness
    {
        private ICuiSceneReadiness? _original;
        public void Bind(ICuiSceneReadiness actual) => _original = actual ?? throw new InvalidOperationException("The actual native readiness owner returned no original.");
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token) =>
            (_original ?? throw new InvalidOperationException("The original native frame is unbound.")).CheckAsync(token);
    }
}
