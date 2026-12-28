using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Views.Pages.Files;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Spaces.Development;
using HavenOS.Apps.Spaces.Tasks;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Files.NativeUI;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

/// <summary>
/// The genuine borrowed native Build/Dev host resources. The production implementation borrows
/// them from a real <see cref="NativeFilesDesktopRoute"/> over the SAME Home graph. The seam
/// exposes the REAL admission/current-profile custody (never merely observation): the caller must
/// admit the original shell initialization and revalidate the actual authenticated profile before
/// publication and on live access. Tests may supply a deterministic implementation to drive the
/// session's structural paths.
/// </summary>
internal interface IBuildBorrowedResources
{
    ICuiSceneReadiness BorrowOriginalHomeReadiness();
    void DemandOriginalHomeJoin();
    Task CloseAndDrainAsync();
    /// <summary>Admits the genuine same-process Home/Files shell initialization (no Files UI is
    /// shown) and retains/joins its ORIGINAL task. The returned task is the actual admission task.</summary>
    Task AdmitOriginalShellInitializationAsync(CancellationToken cancellationToken);
    /// <summary>Revalidates that the request's profile label matches the ACTUAL admitted actor.
    /// A non-blank profile label is never authorization by itself.</summary>
    void CheckOriginalAppContentProfile(string expectedProfile);
    /// <summary>Genuine retained async revalidation around awaited acquisition/publication. Unlike
    /// the cached sync check, it re-reads the current actor and Home runtime and verifies the actual
    /// authenticated profile (revocation/actor-replacement aware). It never copies actors or treats a
    /// matching cached label as authorization.</summary>
    Task RevalidateOriginalAppContentAsync(string expectedProfile, CancellationToken cancellationToken);
    /// <summary>The genuine original admission task retained by <see cref="AdmitOriginalShellInitializationAsync"/>.</summary>
    Task? OriginalAdmission { get; }
}

/// <summary>Production borrowed resources rooted in an authentic same-process Files route.</summary>
internal sealed class BuildRouteBorrowedResources(NativeFilesDesktopRoute route) : IBuildBorrowedResources
{
    private Task? _admission;

    public ICuiSceneReadiness BorrowOriginalHomeReadiness() => route.BorrowOriginalHomeReadinessForMetadata();
    public void DemandOriginalHomeJoin() => route.DemandExternalOriginalRetirementJoin();
    public Task CloseAndDrainAsync() => route.CloseAndDrainAsync();

    public Task AdmitOriginalShellInitializationAsync(CancellationToken cancellationToken)
    {
        var admission = route.AdmitOriginalShellInitializationAsync(cancellationToken);
        _admission ??= admission;
        return admission;
    }

    public void CheckOriginalAppContentProfile(string expectedProfile) => route.CheckOriginalAppContentProfile(expectedProfile);
    public Task RevalidateOriginalAppContentAsync(string expectedProfile, CancellationToken cancellationToken) =>
        route.RevalidateOriginalAppContentForBuildAsync(expectedProfile, cancellationToken);
    public Task? OriginalAdmission => _admission;
}

/// <summary>Typed native Build (Dev) content factory. It resolves every pure prerequisite BEFORE
/// acquiring the native Files route (which owns a linked CTS/retirement), so a resolution failure
/// cannot leak an acquired route. After the route is acquired only the trivial composition/session
/// wrapping remains (no fallible step), so the session always becomes the route's owner and its
/// cleanup is genuinely settled by the session lifecycle. It borrows the shared canonical
/// Dev/coordinator/Files owners and opens the real saved-project landing or the real compiled-CUI
/// workbench for an addressed canonical project. It creates no project, task, grant or readiness.
/// </summary>
internal sealed partial class BuildBrowseAppContentFactory : IBrowseAppContentFactory
{
    private readonly IServiceProvider _services;
    private readonly HomeNativeWindowsComposition _home;
    private readonly CancellationToken _appLifetime, _hostLifetime;
    private readonly Func<BrowseNavigationIntent, Task, bool>? _queueNavigation;
    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly Window? _approvalHost;
    private readonly Func<BrowseAppContentRequest, FilesNativeBrowserService, AuthenticatedResourceActor, IFilesNativeStackOpenHost?>? _stackHost;

    private BuildBrowseAppContentFactory(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken appLifetime, CancellationToken hostLifetime,
        Func<BrowseNavigationIntent, Task, bool>? queueNavigation, CuiThemePreferenceContext? interfaceTheme, Window? approvalHost,
        Func<BrowseAppContentRequest, FilesNativeBrowserService, AuthenticatedResourceActor, IFilesNativeStackOpenHost?>? stackHost)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _home = home ?? throw new ArgumentNullException(nameof(home));
        _appLifetime = appLifetime;
        _hostLifetime = hostLifetime;
        _queueNavigation = queueNavigation;
        _interfaceTheme = interfaceTheme;
        _approvalHost = approvalHost;
        _stackHost = stackHost;
    }

    internal static BuildBrowseAppContentFactory BindOriginalSameProcess(IServiceProvider originalProvider,
        HomeNativeWindowsComposition sameHome, CancellationToken originalAppLifetime,
        CancellationToken originalHostLifetime, Func<BrowseNavigationIntent, Task, bool>? queueNavigation = null,
        CuiThemePreferenceContext? interfaceTheme = null, Window? approvalHost = null,
        Func<BrowseAppContentRequest, FilesNativeBrowserService, AuthenticatedResourceActor, IFilesNativeStackOpenHost?>? stackHost = null)
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(originalProvider, sameHome);
        ArgumentNullException.ThrowIfNull(originalProvider);
        originalAppLifetime.ThrowIfCancellationRequested();
        originalHostLifetime.ThrowIfCancellationRequested();
        if (!originalAppLifetime.CanBeCanceled || !originalHostLifetime.CanBeCanceled)
            throw new ArgumentException("Retain the actual native app and host lifetimes.");
        return new(originalProvider, sameHome, originalAppLifetime, originalHostLifetime, queueNavigation, interfaceTheme, approvalHost, stackHost);
    }

    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _hostLifetime.ThrowIfCancellationRequested();
        if (request.TabId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId))
            throw new UnauthorizedAccessException("Retain the original tab and authenticated Home profile.");
        if (request.Privacy != BrowserTabPrivacy.Standard)
            throw new NotSupportedException("Build is not available in a private browser session.");

        var location = BuildBrowseAppContentAddress.Parse(request.Address);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime);
        try
        {
            // 1) Resolve ALL pure prerequisites BEFORE constructing the session or acquiring the native
            //    route. None of these acquire a route/CTS/retirement, so a failure here disposes only
            //    the outer lifetime.
            var spaces = _services.GetRequiredService<SpaceRegistry>();
            var conversations = _services.GetRequiredService<IConversationRepository>();
            var coordinator = _services.GetRequiredService<TaskExecutionCoordinator>();
            var taskViews = new SpaceTaskWorkspaceService(spaces, conversations, coordinator,
                _services.GetService<ExecutionTraceService>());
            var development = _services.GetRequiredService<DeveloperTaskWorkspaceService>();
            var workspace = new SpaceDevelopmentWorkspace(spaces, taskViews, development);
            var actors = _services.GetRequiredService<IAuthenticatedResourceActorSource>();
            var catalog = new SpaceDevelopmentReferenceCatalog(spaces, taskViews, workspace, actors);
            var workspaces = _services.GetRequiredService<IDeveloperWorkspaceStore>();
            var startSettings = _services.GetRequiredService<IVersionedSettingsStore>();
            var workbenchFactory = _services.GetRequiredService<DeveloperProjectWorkbenchPageFactory>();
            var templateProviders = ResolveTemplateProviders(_services);
            var templateCatalog = new DeveloperProjectCatalog(templateProviders);
            var templateMaterializer = new DeveloperProjectTemplateMaterializer(templateProviders);

            // 2) Construct the session FIRST with a route-free ctor that verifies the original store binding. No native route has
            //    been acquired yet, so construction cannot leak an acquired resource.
            var session = new BuildBrowseAppContentSession(request, location,
                workspaces, development, coordinator, workbenchFactory,
                spaces, catalog, lifetime, _queueNavigation, _interfaceTheme, startSettings);
            session.AttachStacksNavigator((reference, projectName, token) =>
                OpenRegisteredStacksAsync(request, reference, projectName, token));

            // 3) Acquire the native route LAST. If acquisition throws, no route was retained and the
            //    outer lifetime is disposed; nothing leaks. Once acquired, attach it through the
            //    non-throwing AttachBorrowed so THIS session becomes the route's retained external
            //    owner and settles its asynchronous cleanup in the session lifecycle (never block or
            //    detach cleanup).
            var filesRoute = NativeFilesDesktopRoute.BindOriginalSameProcess(_services, _home, _appLifetime, lifetime.Token);
            session.AttachBorrowed(new BuildRouteBorrowedResources(filesRoute));
            // Attach the genuine manual (no-AI) project creation agent. It registers a fresh canonical
            // workspace/project from a selected existing Files folder through the real setup owners and
            // returns the saved reference for the SAME manual-open path. The landing exposes a typed
            // create action only when this agent is present.
            // Retain ONE adapter per session so a partially effected manual attempt keeps its
            // once-created setup/workspace identity across a user retry (no remint, no duplicate).
            var files = _services.GetRequiredService<NativeFilesWorkspaceService>();
            var approvals = _services.GetService<HomeNativeApprovalWindowOwner>();
            if (approvals is not null && _approvalHost is not null) session.AttachSourceReviewPresenter(PresentOriginalReviewAsync);
            if (OperatingSystem.IsLinux() && approvals is not null && _approvalHost is not null &&
                _services.GetService<HomeDeveloperGitEnrollmentReview>() is { } gitEnrollment)
                session.AttachGitEnrollment(gitEnrollment, ObserveOriginalGitEnrollmentDecisionAsync);
            var manualAdapter = CreateManualEntryAdapter(approvals is null ? null : PresentOriginalReviewAsync,
                allowNativeLargeRegistration: approvals is not null && _approvalHost is not null);
            var stacksPublisher = _services.GetService<FilesStacksPublisher>();
            session.AttachManualEntryAgent(async (root, ct) =>
            {
                var configuration = await files.GetConfigurationAsync(ct)
                    ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
                if (manualAdapter.RetainedSetupId is null &&
                    await FindOriginalRegisteredManualProjectAsync(workspaces, development, configuration.StoreId, root, ct)
                        .ConfigureAwait(false) is { } registered)
                    return registered;
                if (!configuration.AppFolders.TryGetValue("write", out var writeFolder) || writeFolder.Value == Guid.Empty)
                    throw new InvalidOperationException("The configured Files root has no canonical write destination folder for a new manual project.");
                var reference = await manualAdapter.RegisterExistingFolderAsync(configuration.StoreId, writeFolder.Value, root, ct);
                // Publish the exact registered Build project to Files/Stacks through the
                // owning-app publisher. A publication error is retained. Retrying the
                // same manual registration recovers the retained attempt and republishes
                // idempotently instead of duplicating the project.
                if (stacksPublisher is not null)
                    await PublishToStacksAsync(session, stacksPublisher, reference, ct);
                return reference;
            });
            if (stacksPublisher is not null)
            {
                // Template files are created after registration, so publication runs
                // from the session once those exact files exist and were verified.
                session.AttachStacksPublisher(async (reference, ct) =>
                    await PublishToStacksAsync(session, stacksPublisher, reference, ct));
            }
            var templateEntry = new DeveloperTemplateProjectEntryAdapter(manualAdapter, templateMaterializer);
            session.AttachTemplateProjectAgents(templateCatalog, templateMaterializer,
                async (root, materialization, ct) =>
                {
                    var configuration = await files.GetConfigurationAsync(ct)
                        ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
                    if (!configuration.AppFolders.TryGetValue("write", out var writeFolder) || writeFolder.Value == Guid.Empty)
                        throw new InvalidOperationException("The configured Files root has no canonical write destination folder for a template project.");
                    return await templateEntry.RegisterExistingFolderAsync(configuration.StoreId, writeFolder.Value,
                        root, materialization, ct);
                },
                session.OpenExistingManualTemplateProjectAsync,
                (owner, target, create, ct) => Dispatcher.UIThread.InvokeAsync<Task<string?>>(() =>
                    PrepareProjectDestinationAsync(filesRoute, owner, target, create, ct),
                    DispatcherPriority.Normal, ct).GetTask().Unwrap(),
                // Specification s5.B.a.ii.1: the destination begins at Projects inside
                // the configured Files workspace, so first use needs only a name. On a
                // clean profile the predicted default root is seeded WITHOUT creating
                // anything at landing-open time; Check and create provisions that exact
                // root through the Files preflight below before any folder effect.
                // The Files setup route demands UI-thread access (RunOriginalSetupAsync
                // verifies it); the landing refresh resolves this provider off-thread,
                // so marshal exactly like the destination-preparation delegate above.
                ct => Dispatcher.UIThread.InvokeAsync<Task<string?>>(
                    async () =>
                    {
                        if (await files.GetConfigurationAsync(ct) is { } existing)
                            return Path.Combine(existing.RootDirectory, "Projects");
                        var observation = await filesRoute.ObserveOriginalWorkspaceRootAsync(ct);
                        return observation.State == FilesWorkspaceRootState.NotRegistered
                            ? Path.Combine(observation.DefaultRoot, "Projects")
                            : null;
                    }, DispatcherPriority.Normal, ct).GetTask().Unwrap());
            // BUI-11: the shared floating AI bar factory comes from the same Home/Dulche
            // composition. A pre-registered factory wins; otherwise construct the
            // canonical HomeAppAiServices lazily per session from the SAME same-process
            // Home objects (current authenticated actor captured at first bind, the
            // session's own lifetime). Any missing piece leaves the bar honestly
            // absent instead of fabricating a Build-local composer. Lane08 contract:
            // per-actor caller capture at first use per session; durable approval
            // decisions still go through HomePermissionTrustService as that caller.
            session.CloudModels = new DesktopCloudModels(_services, request.ProfileId);
            if (OperatingSystem.IsLinux() && approvals != null && _approvalHost != null)
                session.LinkedTeam = new DeveloperWorkforceSession.Worktree(request.ProfileId, _home, session.CloudModels,
                    session.ResolveAiFactoryAsync, PresentOriginalReviewAsync);
            session.AttachSharedAiBarFactoryProvider(async ct =>
            {
                try
                {
                    var actor = await _home.Profiles.GetCurrentAsync(ct).ConfigureAwait(false);
                    if (actor is null || actor.ProfileId != request.ProfileId) return null;
                    session.BindAiMetadata(_home, _home.Services.GetRequiredService<BuildBrowseAppContentSession.MetadataResolver>(), actor);
                    return EditorCoordinator(actor);
                }
                catch (OperationCanceledException) { throw; }
                catch { return null; }
            });
            return session;

            Task<bool> ObserveOriginalGitEnrollmentDecisionAsync(string requestId, CancellationToken token)
                => Dispatcher.UIThread.InvokeAsync<Task<bool>>(() =>
                {
                    token.ThrowIfCancellationRequested();
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (_approvalHost is not { } owner || !approvals!.IsBoundToOriginalComposition(_home))
                        throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                    return approvals.PresentOriginalGitEnrollmentAsync(owner, requestId, token);
                }, DispatcherPriority.Normal, token).GetTask().Unwrap();

            Task PresentOriginalReviewAsync(string requestId, CancellationToken token) =>
                Dispatcher.UIThread.InvokeAsync<Task>(() =>
                {
                    token.ThrowIfCancellationRequested();
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (!approvals!.IsBoundToOriginalComposition(_home))
                        throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                    return _approvalHost is { } owner
                        ? approvals.PresentInlineOriginalAsync(owner, requestId, token)
                        : approvals.OpenOriginalAsync(requestId, _hostLifetime);
                }, DispatcherPriority.Normal, token).GetTask().Unwrap();
        }
        catch { lifetime.Dispose(); throw; }
    }

    private IAppAiCoordinatorFactory? EditorCoordinator(AuthenticatedResourceActor actor)
    {
        if (_services.GetService<IAppAiCoordinatorFactory>() is { } registered) return registered;
        var providers = _services.GetService<IModelProviderRegistry>();
        var graph = _services.GetService<IExecutionEventRepository>();
        var modes = _services.GetService<IModeRegistry>();
        var extensions = _services.GetService<IExtensionRepository>();
        if (providers is null || graph is null || modes is null || extensions is null) return null;
        var caller = new HomePermissionCallerIdentity(
            actor.ActorId, actor.ActorId, actor.ProfileId, actor.AuthenticationRevision, true).Validate();
        var routes = new HomePersonalModelRoutes(
            _home.Profiles, new HomeVersionedModelRouteRepository(_home.StateStore), _home.Resources);
        return new HomeAppAiServices(providers, _home.StateStore, caller, graph,
            new HomeInvocationCatalogue(modes, extensions),
            personalRoutes: routes,
            modelSelectionSource: _services.GetService<HomeModelSelectionSource>());
    }

    internal async Task<GamesLevelAssistantOwner?> CreateLevelAssistantAsync(string profile, CancellationToken token)
    {
        if (_approvalHost is not { } host || _services.GetService<HomeNativeApprovalWindowOwner>() is not { } approvals ||
            !approvals.IsBoundToOriginalComposition(_home)) return null;
        var actor = await _home.Profiles.GetCurrentAsync(token);
        if (actor == null || actor.ProfileId != profile || actor.AccountId != null || actor.OrganisationId != null ||
            EditorCoordinator(actor) is not { } factory) return null;
        return new GamesLevelAssistantOwner(factory, new DesktopCloudModels(_services, profile), _home, actor,
            (id, ct) => Dispatcher.UIThread.InvokeAsync<Task>(() =>
            {
                _hostLifetime.ThrowIfCancellationRequested();
                _appLifetime.ThrowIfCancellationRequested();
                if (!approvals.IsBoundToOriginalComposition(_home)) throw new UnauthorizedAccessException();
                return approvals.PresentInlineOriginalAsync(host, id, ct);
            }, DispatcherPriority.Normal, ct).GetTask().Unwrap());
    }

    // Canonical Build-to-Stacks navigation. The registered Build project is located through
    // its Files-owned Stacks folder and exact source link; the original Stacks binding then
    // issues the read lease and opens a new Stacks tab. No path is fabricated and no source
    // is read or changed until the owner admits the tab.
    private async Task<string> OpenRegisteredStacksAsync(BrowseAppContentRequest request,
        DeveloperProjectReference reference, string projectName, CancellationToken token)
    {
        if (_stackHost is null)
            return "Stacks navigation is unavailable in this window. Open Files, select the registered project folder and choose Open in Stacks.";
        var actor = await _home.Profiles.GetCurrentAsync(token).ConfigureAwait(false);
        if (actor is null || !StringComparer.Ordinal.Equals(actor.ProfileId, request.ProfileId))
            throw new UnauthorizedAccessException("The current Home profile changed before opening Stacks.");
        var files = _services.GetRequiredService<NativeFilesWorkspaceService>();
        var configuration = await files.GetConfigurationAsync(token).ConfigureAwait(false);
        if (configuration is null)
            return "Open Files to set up its workspace, then try Stacks again. No project was opened.";
        if (!configuration.AppFolders.TryGetValue("stacks", out var stacksRoot) || stacksRoot.Value == Guid.Empty)
            return "The Files workspace has no Stacks folder yet. Open Files to finish setup, then try Stacks again.";
        var publisher = _services.GetService<FilesStacksPublisher>();
        if (publisher is null)
            return "Stacks publication is unavailable in this host. No project was opened.";
        var browser = _services.GetRequiredService<FilesNativeBrowserService>();
        var page = await browser.ListForBrowserAsync(actor, parentID: stacksRoot.Value,
            token: token, expectedStoreId: configuration.StoreId).ConfigureAwait(false);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var row = page.Items.FirstOrDefault(item => item.Kind == HostedItemKind.Folder &&
            item.ParentId == stacksRoot && string.Equals(item.Name, projectName, comparison));
        if (row is null)
            return "This project is not in the registered Stacks folder yet. Reopen or re-register the project from Build, then try Stacks again.";
        var observed = await publisher.ObserveStackAsync(row.Id, actor, expectedProjectId: null, token).ConfigureAwait(false);
        if (!observed.IsSuccess || observed.Value is null)
            return "Stacks could not verify this project. Check the registered folder in Files.";
        var link = observed.Value.Registration.SourceRegistration;
        if (link is null || link.SourceProjectId != reference.ProjectId || link.BackingFolderId != row.Id.Value ||
            link.FilesStoreId != configuration.StoreId)
            return "The registered Stacks folder is not linked to this exact Build project. No project was opened.";
        var host = _stackHost(request, browser, actor);
        if (host is null || !host.IsAvailable)
            return "Stacks navigation is unavailable in this window. Open Files, select the registered project folder and choose Open in Stacks.";
        var settlement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued;
        try
        {
            queued = await Dispatcher.UIThread.InvokeAsync<Task<bool>>(() => host.OpenOriginalAsync(page, row, actor,
                () => !token.IsCancellationRequested, settlement.Task, token), DispatcherPriority.Normal, token)
                .GetTask().Unwrap().ConfigureAwait(false);
        }
        finally { settlement.TrySetResult(); }
        return queued
            ? "Opening " + projectName + " in Stacks in a new tab."
            : "Stacks could not admit this project. Refresh Build or Files and try again. No project was opened.";
    }

    private static async Task PublishToStacksAsync(BuildBrowseAppContentSession session, FilesStacksPublisher publisher,
        DeveloperProjectReference reference, CancellationToken token)
    {
        var published = await publisher.RegisterExistingBuildProjectAsync(reference, token);
        // Registration and source ownership have already been verified. Never
        // relax the writer fence or fault the whole editor for an unsupported store.
        if (published.IsSuccess || published.Error?.Code == FilesErrorCode.ProviderCapabilityUnsupported)
        {
            session.SetStacksUnavailable(reference.ProjectId, !published.IsSuccess);
            return;
        }
        throw new InvalidOperationException(
            "The Build project was registered, but its Files/Stacks publication did not complete: " +
            published.Error!.Message +
            " Retry the same project registration to publish it idempotently; no second project was created.");
    }

    // Build must not create a child and only THEN discover that the user's
    // first-use profile has no Files workspace. Use the same explicit picker and
    // guarded configuration route as Files itself; never mint a fallback store.
    internal static async Task<string?> PrepareProjectDestinationAsync(NativeFilesDesktopRoute route,
        Control owner, string target, bool create, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var configured = await route.ReadOriginalSetupConfigurationAsync(token);
        token.ThrowIfCancellationRequested();
        if (configured is null && create)
        {
            // Clean profile: provision the default Files workspace like Files
            // first-open before asking for a folder. A typed destination outside
            // the provisioned root is then refused by containment below, with
            // the picker retained only when provisioning itself is refused.
            if (await route.OpenOrProvisionOriginalDefaultWorkspaceAsync(token) is null)
                configured = await route.ReadOriginalSetupConfigurationAsync(token);
        }
        if (configured is null)
        {
            if (!create)
                return "Set up your Files workspace first, then open an existing project inside that workspace. No project was registered.";
            var selected = await FilesWorkspaceSetupPage.ChooseFolderAsync(owner);
            token.ThrowIfCancellationRequested();
            if (selected is null)
                return "No Files workspace folder was chosen. No project folder was created. Choose an empty workspace folder and try again.";
            // Check the exact project destination before configuring a root. No
            // silent relocation of a user's typed project path.
            var refusal = ValidateProjectDestination(selected, target, create);
            if (refusal is not null) return refusal;
            try
            {
                if (Directory.EnumerateFileSystemEntries(selected).Any())
                    return "Choose an existing empty Files workspace folder, and use that folder as your project destination. No project folder was created.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return "The selected Files workspace cannot be inspected: " + error.Message + " No project folder was created.";
            }
            // Another Files tab may have completed the first-use setup.
            configured = await route.ReadOriginalSetupConfigurationAsync(token);
            if (configured is null)
                configured = await route.ConfigureOriginalWorkspaceAsync(selected, token);
        }
        token.ThrowIfCancellationRequested();
        var invalid = ValidateProjectDestination(configured.RootDirectory, target, create);
        if (invalid is not null) return invalid;

        // Games or another app may have populated the root before first-use
        // Files setup. Apply the same app-folder backfill as opening Files
        // before Build registers a project or writes its template.
        if (!configured.AppFolders.TryGetValue("stacks", out var existing) || existing.Value == Guid.Empty)
        {
            var failure = await route.EnsureOriginalKnownAppFoldersAsync(token);
            if (failure is not null) return failure;
            var current = await route.ReadOriginalSetupConfigurationAsync(token);
            if (current is null || current.StoreId != configured.StoreId ||
                !StringComparer.Ordinal.Equals(current.RootDirectory, configured.RootDirectory) ||
                !current.AppFolders.TryGetValue("stacks", out var stacks) || stacks.Value == Guid.Empty)
                return "Open Files to verify the workspace and its Stacks folder, then try again.";
            return ValidateProjectDestination(current.RootDirectory, target, create);
        }
        return null;
    }

    // Usability preflight only. Registration, actual kernel-bound source capture,
    // Home READ/CREATE approvals and the original setup journal still authorise
    // all canonical effects. A lexical check is not an authorisation grant.
    internal static string? ValidateProjectDestination(string root, string target, bool create)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(target))
                return "Choose an absolute local project destination inside your Files workspace.";
            var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var canonicalTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            var relative = Path.GetRelativePath(canonicalRoot, canonicalTarget);
            if (relative == "." || relative == ".." || Path.IsPathRooted(relative) ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return "Choose a project destination inside the Files workspace: " + canonicalRoot + ". The project must be a child folder; no project was created.";
            var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (string.Equals(firstSegment, ".9to1-files", OperatingSystem.IsWindows() ?
                    StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return "Choose a project destination outside the internal Files metadata directory.";
            // Only existing, direct parents may be used before the original
            // registration owner independently opens the kernel-bound project.
            // The single exception is the app-created default Projects parent: a
            // missing folder directly inside the Files root, created by the same
            // explicit Check and create action after this containment check.
            var parent = create ? Path.GetDirectoryName(canonicalTarget) : canonicalTarget;
            var parentMissing = parent is not null && !Directory.Exists(parent);
            if (parent is null || !parentMissing && !Directory.Exists(parent))
                return "Choose an existing local " + (create ? "parent folder." : "project folder.");
            if (parentMissing &&
                !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(parent) ?? "")),
                    canonicalRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return "Choose an existing local parent folder.";
            for (string? path = parentMissing ? canonicalRoot : parent; path is not null; path = Path.GetDirectoryName(path))
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return "Choose a direct Files workspace folder rather than a symbolic link or redirected directory.";
            if (create)
            {
                try
                {
                    if ((File.GetAttributes(canonicalTarget) & FileAttributes.ReparsePoint) != 0)
                        return "The project destination is redirected. Choose a direct child folder.";
                }
                catch (FileNotFoundException) { } // A missing child is the expected new-project case.
                catch (DirectoryNotFoundException) { } // Existing parent was checked above.
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "The project destination could not be checked: " + error.Message;
        }
    }

    internal static IReadOnlyList<IDeveloperProjectTemplateContentProvider> ResolveTemplateProviders(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var providers = services.GetServices<IDeveloperProjectTemplateContentProvider>().ToList();
        var builtInInstances = providers.OfType<DeveloperCuiProjectTemplateProvider>().ToArray();
        if (builtInInstances.Length > 1)
            throw new InvalidOperationException("The built-in CUI template provider is registered more than once.");
        var builtIn = services.GetService<DeveloperCuiProjectTemplateProvider>() ?? builtInInstances.SingleOrDefault() ??
            new DeveloperCuiProjectTemplateProvider();
        if (!providers.Any(provider => ReferenceEquals(provider, builtIn))) providers.Add(builtIn);
        if (!providers.Any(provider => provider.ProviderId == "9to1.starters")) providers.Add(new DeveloperStarterProjectProvider());
        return providers.AsReadOnly();
    }
}
