using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Application.Games;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>The registered Games route borrows the genuine Home/profile admission used by Build.
/// Opening the route does not create a project, grant a tool scope or execute project code.</summary>
internal sealed class GamesBrowseAppContentFactory : IBrowseAppContentFactory
{
    private readonly IServiceProvider _services;
    private readonly HomeNativeWindowsComposition _home;
    private readonly CancellationToken _appLifetime, _hostLifetime;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly Func<BrowseNavigationIntent, Task, bool>? _navigate;
    private readonly BuildBrowseAppContentFactory? _build;
    private readonly GamesProjectListingChanges _listingChanges = new();
    private GamesBrowseAppContentFactory(IServiceProvider services, HomeNativeWindowsComposition home,
        CancellationToken appLifetime, CancellationToken hostLifetime, CuiThemePreferenceContext? theme,
        Func<BrowseNavigationIntent, Task, bool>? navigate, BuildBrowseAppContentFactory? build)
    { _services = services; _home = home; _appLifetime = appLifetime; _hostLifetime = hostLifetime; _theme = theme; _navigate = navigate; _build = build; }

    internal static GamesBrowseAppContentFactory BindOriginalSameProcess(IServiceProvider services,
        HomeNativeWindowsComposition home, CancellationToken appLifetime, CancellationToken hostLifetime,
        CuiThemePreferenceContext? theme = null, Func<BrowseNavigationIntent, Task, bool>? navigate = null,
        BuildBrowseAppContentFactory? build = null)
    {
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home);
        if (!appLifetime.CanBeCanceled || !hostLifetime.CanBeCanceled)
            throw new ArgumentException("Games retains the original application and host lifetimes.");
        return new(services, home, appLifetime, hostLifetime, theme, navigate, build);
    }
    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        _appLifetime.ThrowIfCancellationRequested(); _hostLifetime.ThrowIfCancellationRequested();
        if (request.TabId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProfileId))
            throw new UnauthorizedAccessException("Games requires the original tab and authenticated Home profile.");
        if (request.Privacy != BrowserTabPrivacy.Standard)
            throw new NotSupportedException("The persistent local Games workspace is unavailable in a private tab.");
        if (request.Address.Namespace != AppContentNamespace.NativeApp || request.Address.Authority != "games")
            throw new NotSupportedException("Open 9to1://games and select an existing project.");
        // A zero-segment route is the Manage Game destination. A level or code
        // route names one project-bound document and is parsed as identity only;
        // the page still needs the project in this profile's saved projects to
        // open it.
        GamesLevelDocumentRoute? level = null;
        GamesCodeDocumentRoute? code = null;
        GamesPictureDocumentRoute? picture = null;
        if (request.Address.ResourceSegments.Count > 0)
        {
            if (GamesLevelDocumentRoute.IsLevelAddress(request.Address))
                level = GamesLevelDocumentRoute.Parse(request.Address);
            else if (GamesCodeDocumentRoute.IsCodeAddress(request.Address))
                code = GamesCodeDocumentRoute.Parse(request.Address);
            else if (GamesPictureDocumentRoute.IsPictureAddress(request.Address))
                picture = GamesPictureDocumentRoute.Parse(request.Address);
            else throw new NotSupportedException("Open 9to1://games for Manage Game or one of its project-bound level, code or picture documents.");
        }
        var paths = _services.GetRequiredService<IAppPaths>();
        var projectTasks = GamesOriginalProjectTaskOwners.Inspect(_services, _home);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_appLifetime, _hostLifetime);
        try
        {
            var session = new GamesBrowseAppContentSession(request, paths, lifetime, _theme, _navigate,
                _services.GetRequiredService<IConversationProductionRepository>(), _services.GetRequiredService<SpaceRegistry>(),
                projectTasks.Owners, projectTasks.Message, level: level, code: code, picture: picture,
                buildWorkspaces: _services.GetService<IDeveloperWorkspaceStore>(), build: _build, listingChanges: _listingChanges,
                qualifyCompletedHud: (root, scene, operation, token) => QualifyOriginalGamesHudAsync(request.ProfileId, root, scene, operation, token),
                existingHud: new GamesExistingHudOperation(_services, _home, request.ProfileId, lifetime.Token));
            var route = NativeFilesDesktopRoute.BindOriginalSameProcess(_services, _home, _appLifetime, lifetime.Token);
            session.AttachBorrowed(new BuildRouteBorrowedResources(route));
            return session;
        }
        catch { lifetime.Dispose(); throw; }
    }
    private async Task<HomeCompletedGamesHudReview> QualifyOriginalGamesHudAsync(string profile, string root,
        GodotSourceSnapshot scene, Guid operation, CancellationToken token)
    {
        _appLifetime.ThrowIfCancellationRequested();
        _hostLifetime.ThrowIfCancellationRequested();
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
        var actor = await _home.Profiles.GetCurrentAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original local game owner is unavailable.");
        if (actor.ProfileId != profile)
            throw new UnauthorizedAccessException("The active profile does not own this game setup.");
        var completed = await _home.Broker.ReadCompletedGamesHudForPlayAsync(_home.StateStore, _home.Profiles,
            actor, operation, token).ConfigureAwait(false);
        var intent = completed.Checkpoint.Intent;
        if (intent.Effects[3].Path != scene.RelativePath || intent.Effects[3].AfterSha256 != scene.Sha256)
            throw new UnauthorizedAccessException("The saved scene differs from the exact completed HUD setup.");
        var workspaces = _services.GetService<IDeveloperWorkspaceStore>()
            ?? throw new UnauthorizedAccessException("The original registered game workspace is unavailable.");
        var saved = await workspaces.ListAsync(token).ConfigureAwait(false);
        if (!saved.Succeeded || saved.Value is null)
            throw new UnauthorizedAccessException("The actual registered game workspace could not be read.");
        var choices = DeveloperSavedProjectChoices.Build(saved.Value, token);
        var references = choices.Succeeded && choices.Value is { } actual
            ? actual.Where(choice => choice.Reference.ProjectId == intent.ProjectId
                && choice.Reference.ProjectRevision.ToString(System.Globalization.CultureInfo.InvariantCulture) == intent.RegisteredProjectRevision)
                .Select(choice => choice.Reference).Take(2).ToArray()
            : Array.Empty<DeveloperProjectReference>();
        if (references is not [var reference])
            throw new UnauthorizedAccessException("The completed HUD setup must match one current registered game project.");
        var development = _services.GetService<DeveloperTaskWorkspaceService>()
            ?? throw new UnauthorizedAccessException("The original saved project resolver is unavailable.");
        var resolved = await development.ResolveAsync(reference, token).ConfigureAwait(false);
        if (!resolved.Succeeded || resolved.Value is not { } project || project.Root.Location != root)
            throw new UnauthorizedAccessException("This is not the registered game folder from the completed HUD setup.");
        var files = _services.GetService<FilesDeveloperOriginalSourceSelection>()
            ?? throw new UnauthorizedAccessException("The original Files owner is unavailable.");
        await using var selected = await files.OpenOriginalGamesHudSelectionAsync(intent.FilesStoreId, project, token)
            .ConfigureAwait(false);
        var selection = selected.OriginalSelection;
        await files.DemandOriginalCompletedGamesHudProjectAsync(selection, actor, completed, root, token).ConfigureAwait(false);
        var latest = await _home.Broker.ReadCompletedGamesHudForPlayAsync(_home.StateStore, _home.Profiles,
            actor, operation, token).ConfigureAwait(false);
        if (latest.Checkpoint.IntentSha256 != completed.Checkpoint.IntentSha256
            || !latest.Checkpoint.Receipts.SequenceEqual(completed.Checkpoint.Receipts))
            throw new UnauthorizedAccessException("The completed HUD review changed before Play.");
        _appLifetime.ThrowIfCancellationRequested();
        _hostLifetime.ThrowIfCancellationRequested();
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
        return latest;
    }
}

// Invalidation only. The original workspace remains the only owner of the listing.
internal sealed class GamesProjectListingChanges
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Profile, string Root), long> _versions = new();

    private static (string Profile, string Root) Key(string profile, string root) =>
        (profile, OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root);

    internal long Version(string profile, string root) => _versions.TryGetValue(Key(profile, root), out var version) ? version : 0;

    internal long Changed(string profile, string root) =>
        _versions.AddOrUpdate(Key(profile, root), 1, static (_, current) => current + 1);
}

internal sealed class GamesBrowseAppContentSession : IBrowseNativeAppContentSession, IBrowseAppContentClosePreparationParticipant
{
    private readonly BrowseAppContentRequest _request;
    private readonly IAppPaths _paths;
    private readonly CancellationTokenSource _lifetime;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly Func<BrowseNavigationIntent, Task, bool>? _navigate;
    private readonly GamesChatDraftService? _helpDrafts;
    private readonly GamesOriginalProjectTaskOwners? _projectTaskOwners;
    private readonly string? _projectTaskUnavailable;
    private IGamesProjectTaskSession? _projectTasks;
    private readonly IGodotProjectWorkspace? _workspace;
    private readonly IDeveloperWorkspaceStore? _buildWorkspaces;
    private readonly BuildBrowseAppContentFactory? _build;
    private readonly GamesLevelDocumentRoute? _level;
    private readonly GamesCodeDocumentRoute? _code;
    private readonly GamesPictureDocumentRoute? _picture;
    private readonly GamesProjectListingChanges? _listingChanges;
    private readonly Func<string, GodotSourceSnapshot, Guid, CancellationToken, Task<HomeCompletedGamesHudReview>>? _qualifyCompletedHud;
    private readonly GamesExistingHudOperation? _existingHud;
    private readonly object _gate = new();
    private IBuildBorrowedResources? _borrowed;
    private GamesWorkspacePage? _page;
    private Task? _initialization, _close;
    private bool _closing, _published, _closed;
    private PreparedClose? _prepared;
    internal GamesBrowseAppContentSession(BrowseAppContentRequest request, IAppPaths paths,
        CancellationTokenSource lifetime, CuiThemePreferenceContext? theme,
        Func<BrowseNavigationIntent, Task, bool>? navigate,
        IConversationProductionRepository? conversations = null, SpaceRegistry? spaces = null,
        GamesOriginalProjectTaskOwners? projectTaskOwners = null, string? projectTaskUnavailable = null,
        IGodotProjectWorkspace? workspace = null, GamesLevelDocumentRoute? level = null,
        GamesCodeDocumentRoute? code = null, GamesPictureDocumentRoute? picture = null,
        IDeveloperWorkspaceStore? buildWorkspaces = null, BuildBrowseAppContentFactory? build = null,
        GamesProjectListingChanges? listingChanges = null,
        Func<string, GodotSourceSnapshot, Guid, CancellationToken, Task<HomeCompletedGamesHudReview>>? qualifyCompletedHud = null,
        GamesExistingHudOperation? existingHud = null)
    {
        _request = request; _paths = paths; _lifetime = lifetime; _theme = theme; _navigate = navigate;
        _projectTaskOwners = projectTaskOwners; _projectTaskUnavailable = projectTaskUnavailable;
        _qualifyCompletedHud = qualifyCompletedHud;
        _existingHud = existingHud;
        _workspace = workspace; _buildWorkspaces = buildWorkspaces; _build = build; _listingChanges = listingChanges; _level = level; _code = code; _picture = picture;
        if (conversations is not null && spaces is not null)
            _helpDrafts = new GamesChatDraftService(conversations, spaces, AdmitHelpDraftAsync);
    }

    private Task<GodotSourceSnapshot?> PublishExistingGamesHudAsync(string root, GodotSourceSnapshot scene, string path, string action,
        Action demandPageCurrent, CancellationToken token)
    {
        if (_existingHud is null) throw new UnauthorizedAccessException("The original Games HUD owner is unavailable.");
        return _existingHud.ReviewAndAttachAsync(root, scene, path, action, DemandCurrentAsync, token);

        Task DemandCurrentAsync(CancellationToken current) => Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            await AuthorizeAsync(current);
            if (!IsPublicationCurrent) throw new UnauthorizedAccessException("Games closed during the HUD review.");
            demandPageCurrent();
        }).GetTask().Unwrap();
    }

    private async Task<HomeCompletedGamesHudReview> AuthorizeCompletedHudAsync(string root, GodotSourceSnapshot saved,
        Guid operation, CancellationToken token)
    {
        await AuthorizeAsync(token);
        if (!IsPublicationCurrent || _qualifyCompletedHud is null)
            throw new UnauthorizedAccessException("The original Games project is no longer open.");
        var review = await _qualifyCompletedHud(root, saved, operation, token);
        await AuthorizeAsync(token);
        if (!IsPublicationCurrent)
            throw new UnauthorizedAccessException("The original Games project closed during HUD review.");
        return review;
    }

    private Task AdmitHelpDraftAsync(GodotHelpRequest request, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            // Repository admission is repeated from a pool thread inside its transaction.
            // The borrowed original Home/Files route requires UI access for revalidation too.
            await AuthorizeAsync(token);
            token.ThrowIfCancellationRequested();
            if (!IsPublicationCurrent || _page is null || !_page.IsHelpRequestCurrent(request))
                throw new UnauthorizedAccessException("The original Games project or source changed. Reopen the source and prepare help again.");
        }).GetTask().Unwrap();
    private Task AdmitProjectTaskActorAsync(CancellationToken token) => Dispatcher.UIThread.InvokeAsync<Task>(async () =>
    {
        token.ThrowIfCancellationRequested(); await AuthorizeAsync(token);
        if (!IsPublicationCurrent) throw new UnauthorizedAccessException("The original Games route is no longer current.");
    }).GetTask().Unwrap();
    private Task AdmitProjectTaskSelectionAsync(GamesProjectTaskSelection selection, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            token.ThrowIfCancellationRequested(); await AuthorizeAsync(token);
            var page = _page;
            if (!IsPublicationCurrent || page is null || !page.IsProjectTaskSelectionCurrent(selection))
                throw new UnauthorizedAccessException("The original Games source selection changed before project task admission.");
            await page.AdmitProjectTaskSelectionAsync(selection, token);
            await AuthorizeAsync(token);
            token.ThrowIfCancellationRequested();
            if (!IsPublicationCurrent || !ReferenceEquals(_page, page) || !page.IsProjectTaskSelectionCurrent(selection))
                throw new UnauthorizedAccessException("The original Games route or saved source changed during project task admission.");
        }).GetTask().Unwrap();
    private async Task<GamesBuildScriptHandoff.OpenDecision> ResolveBuildScriptAsync(string root, string relative, CancellationToken token)
    {
        if (!IsPublicationCurrent) return default;
        if (_build is not null)
            return await _build.RegisterGamesScriptAsync(_request.ProfileId, root, relative, AuthorizeAsync, token);
        if (_buildWorkspaces is null) return default;
        await AuthorizeAsync(token);
        var listed = await _buildWorkspaces.ListAsync(token);
        await AuthorizeAsync(token);
        token.ThrowIfCancellationRequested();
        if (!IsPublicationCurrent || !listed.Succeeded || listed.Value is null) return default;
        return new(GamesBuildScriptHandoff.Resolve(listed.Value, root, relative, token));
    }

    internal void AttachBorrowed(IBuildBorrowedResources borrowed) => _borrowed = borrowed;
    private IBuildBorrowedResources Borrowed => _borrowed ?? throw new InvalidOperationException("Games Home admission is unavailable.");
    public AppContentAddress Address => _request.Address;
    public string Title => _level?.Title ?? _code?.Title ?? _picture?.Title ?? "Manage Game";
    public string IconKey => _level is not null ? "layers" : _code is not null ? "code"
        : _picture is not null ? "image" : "gamepad";
    public event EventHandler? StateChanged;
    public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
    public Task? OriginalClose { get { lock (_gate) return _close; } }
    public bool IsPublicationCurrent => _published && !_closing && !_lifetime.IsCancellationRequested
        && OriginalInitialization is { IsCompletedSuccessfully: true };
    public bool CanRetireOriginalView => _closed && OriginalClose is { IsCompletedSuccessfully: true };
    public Control OriginalNativeView
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsPublicationCurrent || _page is null) throw new InvalidOperationException("The Games view is not ready.");
            Borrowed.CheckOriginalAppContentProfile(_request.ProfileId);
            _page.ActivatePublishedHudContents();
            _page.ScheduleChangedContentsListing();
            return _page;
        }
    }
    private async Task AuthorizeAsync(CancellationToken token)
    {
        if (_closing || _closed) throw new ObjectDisposedException(nameof(GamesBrowseAppContentSession));
        _lifetime.Token.ThrowIfCancellationRequested(); token.ThrowIfCancellationRequested();
        await Borrowed.RevalidateOriginalAppContentAsync(_request.ProfileId, token);
        _lifetime.Token.ThrowIfCancellationRequested(); token.ThrowIfCancellationRequested();
        if (_closing || _closed) throw new ObjectDisposedException(nameof(GamesBrowseAppContentSession));
    }
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_initialization is not null) return _initialization;
            if (_closing) throw new ObjectDisposedException(nameof(GamesBrowseAppContentSession));
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _initialization = InitializeDriverAsync(start.Task, cancellationToken); start.SetResult(); return _initialization;
        }
    }
    private async Task InitializeDriverAsync(Task start, CancellationToken caller)
    {
        await start.ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
            await Borrowed.AdmitOriginalShellInitializationAsync(linked.Token);
            await AuthorizeAsync(linked.Token);
            var projectTaskMessage = _projectTaskUnavailable;
            if (_projectTaskOwners is not null)
            {
                try
                {
                    _projectTasks = new GamesOriginalProjectTaskSession(_projectTaskOwners,
                        AdmitProjectTaskActorAsync, AdmitProjectTaskSelectionAsync, _lifetime.Token);
                }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
                { projectTaskMessage = "Project agents are unavailable in this native host: " + error.Message; }
            }
            _page = new GamesWorkspacePage(_paths, _request.ProfileId, AuthorizeAsync, _lifetime.Token, _theme,
                _navigate is null ? null : (address, settlement) => _navigate(new BrowseNavigationIntent(_request.TabId,
                    AppContentAddress.Parse(address), OpenInNewTab: true), settlement) == true,
                workspace: _workspace,
                prepareHelp: _helpDrafts?.IsAvailable == true ? _helpDrafts.PrepareAsync : null,
                projectTasks: _projectTasks, projectTasksUnavailable: projectTaskMessage,
                levelDocument: _level, codeDocument: _code, pictureDocument: _picture,
                resolveBuildScript: ResolveBuildScriptAsync,
                observeListingVersion: _listingChanges is null ? null : root => _listingChanges.Version(_request.ProfileId, root),
                signalListingChange: _listingChanges is null ? null : root => _listingChanges.Changed(_request.ProfileId, root),
                qualifyCompletedHud: _qualifyCompletedHud is null ? null : AuthorizeCompletedHudAsync,
                attachExistingHud: _existingHud is null ? null : PublishExistingGamesHudAsync);
            await _page.InitializeAsync(linked.Token);
            await AuthorizeAsync(linked.Token);
            if (_build != null && _code == null && _picture == null && _level == null &&
                await _build.CreateLevelAssistantAsync(_request.ProfileId, linked.Token) is { } editor)
            {
                await _page.BindLevelAssistantAsync(editor, Borrowed.BorrowOriginalHomeReadiness(), _theme, linked.Token);
                await AuthorizeAsync(linked.Token);
            }
            _published = true;
            CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { StateChanged?.Invoke(this, EventArgs.Empty); return true; });
        }).GetTask().Unwrap().ConfigureAwait(false);
    }
    public async Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
    {
        if (_initialization is { IsCompleted: false }) await _initialization.ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return !_closing && (_page?.PrepareToClose() ?? true);
        }).GetTask().ConfigureAwait(false);
    }
    public bool SupportsReversibleClosePreparation => IsPublicationCurrent;
    public async Task<IBrowseAppContentClosePreparation?> PrepareCloseAsync(CancellationToken cancellationToken = default)
    {
        if (!await TryPrepareToCloseAsync(cancellationToken).ConfigureAwait(false)) return null;
        return await Dispatcher.UIThread.InvokeAsync<IBrowseAppContentClosePreparation?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!SupportsReversibleClosePreparation || _page?.CaptureCloseSnapshot() is not { } snapshot) return null;
                return _prepared = new PreparedClose(this, snapshot);
            }
        }).GetTask().ConfigureAwait(false);
    }
    private sealed class PreparedClose(GamesBrowseAppContentSession owner, object snapshot) : IBrowseAppContentClosePreparation
    {
        private bool _aborted, _accepted;
        public IBrowseAppContentSession Session => owner;
        public bool IsCurrent => Dispatcher.UIThread.CheckAccess() && !_aborted && !_accepted
            && ReferenceEquals(owner._prepared, this) && owner.SupportsReversibleClosePreparation
            && owner._page?.IsCloseSnapshotCurrent(snapshot) == true;
        public Task AbortAsync()
        {
            lock (owner._gate)
            {
                if (_accepted) throw new InvalidOperationException("Accepted Games retirement cannot be aborted.");
                _aborted = true; if (ReferenceEquals(owner._prepared, this)) owner._prepared = null;
                return Task.CompletedTask;
            }
        }
        public Task BeginClose()
        {
            Dispatcher.UIThread.VerifyAccess();
            lock (owner._gate)
            {
                if (_accepted) return owner._close!;
                if (!IsCurrent) throw new InvalidOperationException("Games changed after preparation. Its draft remains open.");
                owner._page!.BeginPreparedClose(snapshot);
                owner._projectTasks?.RequestRetirement();
                _accepted = true; owner._closing = true; owner._published = false;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                owner._close = owner.CloseDriverAsync(start.Task); start.SetResult(); return owner._close;
            }
        }
    }
    public Task CloseAndDrainAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseDriverAsync(start.Task); start.SetResult(); return _close;
        }
    }
    private async Task CloseDriverAsync(Task start)
    {
        await start.ConfigureAwait(false);
        if (_initialization is { } initialization)
        { try { await initialization.ConfigureAwait(false); } catch { /* Original initialization retains its failure. */ } }
        var failures = new List<Exception>();
        await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            if (_page is { } page && !page.PrepareToClose()) throw new InvalidOperationException("Games still owns unsaved source or a running operation.");
            if (_page is { } current && !current.IsRetiring)
            {
                var snapshot = current.CaptureCloseSnapshot() ?? throw new InvalidOperationException("Games changed before retirement could begin.");
                current.BeginPreparedClose(snapshot);
            }
            _projectTasks?.RequestRetirement();
            _closing = true; _published = false;
            if (_page is { } retiring)
            {
                // Retirement itself cancels the authoring session (bridge
                // shutdown, run cancellation), so an OperationCanceledException
                // surfacing from stopping/disposing during THIS close is the
                // expected settlement, not a retained failure. Treating it as
                // one faulted the close after the page had already retired,
                // leaving the shell with a blank retained tab (Astra G-01).
                try { await retiring.StopEngineAuthoringAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception cause) { failures.Add(cause); }
                try { await retiring.CloseLevelAssistantAsync(); }
                catch (Exception cause) { failures.Add(cause); }
                try { retiring.Dispose(); }
                catch (OperationCanceledException) { }
                catch (Exception cause) { failures.Add(cause); }
            }
        }).GetTask().Unwrap().ConfigureAwait(false);
        // A genuine historical task failure remains a failure after its driver has drained.
        // Tasks borrow Home/Files admission: keep that route alive until task cleanup settles,
        // then attempt its close even when the first join reported a retained failure.
        if (_projectTasks is not null)
            await JoinAsync(_projectTasks.CloseAndDrainAsync).ConfigureAwait(false);
        await JoinAsync(Borrowed.CloseAndDrainAsync).ConfigureAwait(false);
        try { _lifetime.Cancel(); } catch (Exception cause) { failures.Add(cause); }
        finally { _lifetime.Dispose(); }
        if (failures.Count != 0) throw new AggregateException("Games retirement retained original source or borrower failures.", failures);
        _closed = true;

        async Task JoinAsync(Func<Task> acquire)
        {
            Task? actual = null;
            try { actual = acquire(); await actual.ConfigureAwait(false); }
            catch (Exception cause) { failures.AddRange(actual?.Exception?.InnerExceptions ?? new[] { cause }.AsEnumerable()); }
        }
    }
}
