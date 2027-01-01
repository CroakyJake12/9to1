#if !ANDROID
using CakeOS.Apps.Boards.App;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Application.Compatibility;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Dashboard;
using Haven.Desktop.Services;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Home;
using Haven.Desktop.Views.Pages.Browser;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using HavenOS.Home.Discover;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    private UnifiedWorkspaceHost? _actualUnifiedWorkspace;

    /// <summary>The normal Windows product borrows the existing App/Home graph.
    /// Selected standalone products retain their own existing entry admission.</summary>
    private UnifiedWorkspaceHost CreateOriginalUnifiedWorkspace(MainWindow window)
    {
        UnifiedWorkspaceHost? host = null;
        _originalAppWork.RunSynchronous(original => AcquireOriginalAppSynchronous(original, () =>
        {
            original.DemandPublication();
            var services = _services ?? throw new InvalidOperationException("The original provider is unavailable.");
            var home = _actualWindowsHome ?? throw new InvalidOperationException("The original Home owner is unavailable.");
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home);
            if (_actualUnifiedWorkspace is not null) throw new InvalidOperationException("The original unified host already exists.");
            host = _actualUnifiedWorkspace = new(this, services, home, window, original.Token, window.AcquireOriginalWindowLifetime());
            return true;
        }));
        return host ?? throw new InvalidOperationException("No original unified host was retained.");
    }

    /// <summary>Source-owned device appearance observation over the SAME actual Home graph.
    /// No Chrome/tab state, cache, readiness flag or caller-supplied grant is consulted.</summary>
    internal static Task<bool> ObserveOriginalHomeAppearanceAuthorityAsync(IServiceProvider services,
        HomeNativeWindowsComposition home, AuthenticatedResourceActor expectedActor,
        CancellationToken appLifetime, CancellationToken windowLifetime,
        Action<Action> runWithinOriginalSource, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expectedActor); ArgumentNullException.ThrowIfNull(runWithinOriginalSource);
        if (!appLifetime.CanBeCanceled || !windowLifetime.CanBeCanceled)
            throw new ArgumentException("Borrow the actual App and window work lifetimes.");
        var originals = new CloudflareOriginalTaskLedger();
        originals.BindOriginalOwner(home); originals.BindOriginalCallerCallback(runWithinOriginalSource);
        return originals.RunToOriginalSettlementAsync(async () =>
        {
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(home);
            // Source cancellation belongs to the async source body and actual principal tasks.
            // Do not manufacture a linked token or turn private cancellation into a finite
            // synchronous caller-scope fault. App/window/Home remain the original owners.
            void DemandOwner()
            {
                appLifetime.ThrowIfCancellationRequested(); windowLifetime.ThrowIfCancellationRequested();
                runWithinOriginalSource(() => WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home));
                if (home.OriginalCloseTask is not null || home.OriginalProcessRetirementRequestTask is not null)
                    throw new ObjectDisposedException("The original Home appearance owner is retiring.");
            }
            void Demand() { token.ThrowIfCancellationRequested(); DemandOwner(); }
            void Own(Action body) => originals.Invoke(() => { DemandOwner(); body(); return true; });
            void Retain(Task actual) { _ = originals.Track(actual); }
            bool ServicesCurrent(HomeCoreStateSnapshot snapshot)
            {
                // Same actual three required Home services as standalone Appearance; no Ready
                // flag, peer grant, cached service result or additional settings provider.
                if (snapshot.Revision < 0 || snapshot.Services is null || snapshot.Services.Count > 128 ||
                    snapshot.Services.Any(service => service is null || service.Revision < 0 ||
                        string.IsNullOrWhiteSpace(service.ServiceId) || !Enum.IsDefined(service.State)) ||
                    snapshot.Services.Select(service => service.ServiceId).Distinct(StringComparer.Ordinal).Count() != snapshot.Services.Count)
                    throw new InvalidDataException("The original Home appearance services supplied invalid observations.");
                return new[] { "home.core", "home.state", "permissions.trust" }.All(id =>
                    snapshot.Services.Any(service => service.ServiceId == id &&
                        new HomeServiceRequirement(id, 1).Accepts(service.ContractVersion) && service.IsAvailable &&
                        service.State == HomeServiceLifecycleState.Ready));
            }
            async Task<AuthenticatedResourceActor?> ReadActorAsync() =>
                await originals.AwaitAsync(originals.Invoke(() =>
                    home.Profiles.GetCurrentAsync(Own, Retain, token).AsTask())).ConfigureAwait(false);
            Demand();
            var start = home.OriginalStartTask;
            if (start is not { IsCompletedSuccessfully: true }) return false;
            if (home.IsOriginalBorrowedHomeExpected)
            {
                var remote = await originals.AwaitAsync(originals.Invoke(() => home.ObserveOriginalBorrowedHomeWithinSourceAsync(Own, Retain, token))).ConfigureAwait(false);
                Demand();
                if (remote.Actor != expectedActor || !remote.RequiredServicesAvailable || !home.IsCurrentOriginalBorrowedHomeObservation(remote)) return false;
                var currentActor = await ReadActorAsync().ConfigureAwait(false); Demand();
                return currentActor == expectedActor && ReferenceEquals(start, home.OriginalStartTask) &&
                    home.IsCurrentOriginalBorrowedHomeObservation(remote);
            }
            var before = originals.Invoke(() => { DemandOwner(); return home.Runtime.Current; });
            if (!ServicesCurrent(before)) return false;
            var actor = await ReadActorAsync().ConfigureAwait(false);
            Demand();
            if (actor != expectedActor) return false;
            var after = originals.Invoke(() => { DemandOwner(); return home.Runtime.Current; });
            if (after.Revision != before.Revision || !ServicesCurrent(after)) return false;
            var finalActor = await ReadActorAsync().ConfigureAwait(false);
            Demand();
            var final = originals.Invoke(() => { DemandOwner(); return home.Runtime.Current; });
            return ReferenceEquals(start, home.OriginalStartTask) && start.IsCompletedSuccessfully &&
                finalActor == expectedActor && final.Revision == after.Revision && ServicesCurrent(final);
        });
    }

    /// <summary>One real Browse content host; no hidden MainView, second provider,
    /// app catalogue, or workspace repository. The App retains this owner before startup.</summary>
    internal sealed partial class UnifiedWorkspaceHost : ContentControl, IDesktopOriginalRetirementParticipant,
        IDesktopOriginalRetirementJoinGuard, ICuiSceneReadiness
    {
        private readonly App _app;
        private readonly IServiceProvider _services;
        private readonly HomeNativeWindowsComposition _home;
        private readonly MainWindow _actualWindow;
        private readonly CancellationToken _appLifetime, _windowLifetime;
        private readonly CancellationTokenSource _startupCancellation = new();
        private readonly object _gate = new();
        private readonly HashSet<Task> _sources = new(ReferenceEqualityComparer.Instance);
        private CuiSceneHost? _scene;
        private NativeHomeThemePreferences? _homeTheme;
        private LocalFontLibrary? _fontLibrary;
        internal CuiThemePreferenceContext? RecoveryTheme => _homeTheme?.Context;
        private CuiControlLoader? _startupLoadingLoader;
        private Task? _initialization, _close, _pendingClose, _workspaceClose, _sceneClose, _sessionClose;
        private readonly List<Task> _closeAttempts = [];
        private sealed record PreparedBoardRead(AppContentAddress Address, Guid Token, bool Writable);
        private Task<CuiSceneAvailability>? _sceneInitialization;
        private Task<BrowseChrome>? _chromeCreation;
        private BrowseChrome? _chrome;
        private BrowseNativeWorkspace? _workspace;
        private HavenLayoutPreferences<ConversationLayout>? _contentLayout;

        private void ApplyContentWidth(HavenLayoutPreferences<ConversationLayout>.Snapshot snapshot)
        {
            if (IsCurrent) Resources[CuiContentWidth.ResourceKey] = snapshot.Value.ContentWidth;
        }

        private void DetachContentWidth()
        {
            if (_contentLayout is { } layout) layout.Committed -= ApplyContentWidth;
            _contentLayout = null;
        }

        private BrowserContextualAgentHost? _contextualAgentHost;
        private UnifiedWorkspaceSession? _session;
        private AuthenticatedResourceActor? _actor;
        private NativeHomeFilesBoardReadSource? _boardReadSource;
        private NativeHomeFilesBoardWriteSource? _boardWriteSource;
        private HavenOS.Files.NativeHost.FilesNativeBrowserService.BoardDocumentWriteOwner? _boardDocumentWriteOwner;
        private volatile bool _closed;
        private volatile bool _startupRetirement;

        internal UnifiedWorkspaceHost(App app, IServiceProvider services, HomeNativeWindowsComposition home,
            MainWindow actualWindow, CancellationToken appLifetime, CancellationToken windowLifetime)
        {
            Dispatcher.UIThread.VerifyAccess();
            ArgumentNullException.ThrowIfNull(actualWindow);
            _app = app; _services = services; _home = home;
            _actualWindow = actualWindow;
            _appLifetime = appLifetime; _windowLifetime = windowLifetime;
            KeyDown += OnWorkspaceKeyDown;
            AddHandler(KeyDownEvent, OnWebShortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            ShowStartupLoading();
        }

        internal Task? OriginalInitialization => _initialization;
        internal Task? OriginalClose => _close ?? (_chrome?.OriginalClose is not null ? _pendingClose : null);
        internal IReadOnlyList<Task> OriginalCloseAttempts => _closeAttempts.ToArray();
        // Close preparation must still see the real current owners. Publication ends
        // when Browse accepts retirement, not when its outer close request is allocated.
        private bool IsCurrent => !_closed && !_startupRetirement && !_appLifetime.IsCancellationRequested &&
            !_windowLifetime.IsCancellationRequested && _chrome?.OriginalClose is null;

        internal bool IsOriginalReadyBrowseMount(MainWindow actualWindow) =>
            ReferenceEquals(_actualWindow, actualWindow) && IsCurrent && OriginalClose is null
            && _sceneInitialization is { IsCompletedSuccessfully: true } show
            && show.Result.State == CuiSceneAvailabilityState.Ready
            && _workspace is { IsReady: true }
            && _scene is { Availability: { State: CuiSceneAvailabilityState.Ready } } scene
            && ReferenceEquals(TopLevel.GetTopLevel(this), actualWindow)
            && this.IsVisualAncestorOf(scene);

        // This is an observation of the actual mounted unified host, not an
        // action, question issuer or approval. Alternate factory callers never
        // receive this source. The Spaces owner separately reads Home principal state.
        private bool MatchesOriginalSpacesQuestionHost(BrowseNativeWorkspace workspace,
            BrowseAppContentRequest request, AuthenticatedResourceActor actor, long homeRevision)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!ReferenceEquals(_app._actualUnifiedWorkspace, this) || !IsOriginalReadyBrowseMount(_actualWindow) ||
                OriginalClose is not null || !ReferenceEquals(_workspace, workspace) ||
                !ReferenceEquals(_chrome, workspace.OriginalChrome) || _actor != actor ||
                request.Privacy != BrowserTabPrivacy.Standard || request.TabId == Guid.Empty ||
                !string.Equals(request.ProfileId, actor.ProfileId, StringComparison.Ordinal) ||
                actor.AccountId is not null || actor.OrganisationId is not null || _home.Runtime.Current.Revision != homeRevision)
                return false;
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
            return true;
        }

        private BrowseNativeWorkspace.OriginalSelectedNativeAppVisit? CaptureOriginalSpacesQuestionVisit(
            SpacesBrowseAppContentSession spaces, BrowseAppContentRequest request, AuthenticatedResourceActor actor,
            long homeRevision)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_workspace is not { } workspace || !MatchesOriginalSpacesQuestionHost(workspace, request, actor, homeRevision))
                return null;
            var visit = workspace.CaptureOriginalSelectedNativeAppVisit(request.TabId, actor.ProfileId);
            return visit is not null && IsOriginalSpacesQuestionVisitCurrent(spaces, request, actor, homeRevision, visit)
                ? visit : null;
        }

        private bool IsOriginalSpacesQuestionVisitCurrent(SpacesBrowseAppContentSession spaces,
            BrowseAppContentRequest request, AuthenticatedResourceActor actor, long homeRevision,
            BrowseNativeWorkspace.OriginalSelectedNativeAppVisit visit)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_workspace is not { } workspace || !MatchesOriginalSpacesQuestionHost(workspace, request, actor, homeRevision) ||
                request.TabId != visit.TabId || !string.Equals(request.ProfileId, visit.ProfileId, StringComparison.Ordinal) ||
                !workspace.IsOriginalSelectedNativeAppVisitCurrent(visit)) return false;
            if (!NativeAppContentRegistry.IsOriginalSpacesQuestionSession(visit.Session, spaces, request, visit.Address))
                return false;
            // A callback or retirement may have changed the outer owner. Confirm the
            // same actual workspace and selected visit again, not just the tab ID.
            return MatchesOriginalSpacesQuestionHost(workspace, request, actor, homeRevision) &&
                workspace.IsOriginalSelectedNativeAppVisitCurrent(visit);
        }

        private void OnOriginalBrowseSceneAttached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            if (!ReferenceEquals(sender, _scene) || !ReferenceEquals(args.RootVisual, _actualWindow)
                || !IsCurrent || OriginalClose is not null) return;
            using var callback = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            _actualWindow.UseOriginalUnifiedWorkspaceStaticFallback(this);
        }


        internal static void ShowStartupFailure(Window window, string correlationId, Exception exception,
            string? recoveryGuidance = null)
        {
            ArgumentNullException.ThrowIfNull(window);
            ArgumentNullException.ThrowIfNull(exception);
            if (!Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("Startup failure presentation requires the UI thread.");
            var application = Avalonia.Application.Current ?? throw new InvalidOperationException("Avalonia application is unavailable.");
            if (!application.Resources.TryGetResource("CuiBackgroundBrush", application.ActualThemeVariant, out _))
                CuiNativeHost.InitialisePrimitiveTheme(application, "Home", CakeOS.Cui.Themes.CuiAppearance.Dark);
            var model = new CuiViewModel();
            model.Set("Message", exception.Message);
            model.Set("CorrelationId", correlationId);
            model.Set("DiagnosticReference", "Diagnostic reference: " + correlationId);
            model.Set("Guidance", recoveryGuidance ?? "Close this window, resolve the reported issue, and restart 9to1 Haven.");
            var handlerAlreadyAttached = window.Tag is CuiControlLoader;
            if (window.Tag is CuiControlLoader existingLoader) existingLoader.Dispose();
            window.Tag = null;
            var loader = new CuiControlLoader();
            const string markup = "<Cui><Theme Name=\"user_preference\"><Page AccessibleName=\"9to1 Haven startup failure\"><Container Type=\"Vertical Stack\" CellGap=\"12\" Padding=\"24\"><Text Text=\"9to1 Haven could not start\" FontSize=\"24\" FontWeight=\"Bold\" Foreground=\"{Resource CuiTextBrush}\" /><Text Text=\"{Binding Message}\" TextWrapping=\"Wrap\" Foreground=\"{Resource CuiTextBrush}\" /><Text Text=\"{Binding DiagnosticReference}\" Foreground=\"{Resource CuiTextSoftBrush}\" /><Text Text=\"{Binding Guidance}\" Foreground=\"{Resource CuiTextSoftBrush}\" /></Container></Page></Theme></Cui>";
            loader.SetBindingContext(model);
            loader.SetActionDispatcher(model);
            var (root, diagnostics) = loader.LoadMarkup(markup, "StartupFailure.cui");
            if (root is null || diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
            {
                loader.Dispose();
                throw new InvalidDataException("The canonical startup-failure CUI did not produce a usable control: " +
                    string.Join("; ", diagnostics));
            }
            loader.WireBindings(root);
            window.Tag = loader;
            window.Content = root;
            if (application.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!handlerAlreadyAttached)
                window.Closed += (_, _) =>
                {
                    if (window.Tag is CuiControlLoader ownedLoader)
                    {
                        ownedLoader.Dispose();
                        window.Tag = null;
                    }
                };
        }

        internal static void ShowPreferenceRecovery(Window window, string diagnostic)
        {
            ArgumentNullException.ThrowIfNull(window);
            if (!Dispatcher.UIThread.CheckAccess()) throw new InvalidOperationException("Preference recovery presentation requires the UI thread.");
            var application = Avalonia.Application.Current ?? throw new InvalidOperationException("Avalonia application is unavailable.");
            if (!application.Resources.TryGetResource("CuiBackgroundBrush", application.ActualThemeVariant, out _))
                CuiNativeHost.InitialisePrimitiveTheme(application, "Home", CakeOS.Cui.Themes.CuiAppearance.Dark);
            var model = new CuiViewModel();
            model.Set("Message", diagnostic);
            model.Set("Guidance", "The original preferences file was preserved. 9to1 is using a safe Professional fallback; unrelated workflows remain available.");
            var handlerAlreadyAttached = window.Tag is CuiControlLoader;
            if (window.Tag is CuiControlLoader existingLoader) existingLoader.Dispose();
            window.Tag = null;
            using var stream = typeof(UnifiedWorkspaceHost).Assembly.GetManifestResourceStream("Haven.Desktop.PreferenceRecovery.cui")
                ?? throw new InvalidDataException("The preference recovery CUI document is missing.");
            using var reader = new StreamReader(stream);
            var parser = new CuiRichParser();
            var document = parser.Parse(reader.ReadToEnd(), "PreferenceRecovery.cui");
            if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            {
                throw new InvalidDataException("The preference recovery CUI document is invalid: " +
                    string.Join("; ", parser.Diagnostics.Diagnostics));
            }
            var loader = new CuiControlLoader();
            loader.SetBindingContext(model);
            loader.SetActionDispatcher(model);
            var loaded = loader.TryLoad(document);
            if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            {
                loader.Dispose();
                throw new InvalidDataException("The canonical preference-recovery CUI did not produce a usable control: " +
                    string.Join("; ", loaded.Diagnostics));
            }
            loader.WireBindings(loaded.Root);
            window.Tag = loader;
            window.Content = loaded.Root;
            if (!handlerAlreadyAttached)
                window.Closed += (_, _) =>
                {
                    if (window.Tag is CuiControlLoader ownedLoader)
                    {
                        ownedLoader.Dispose();
                        window.Tag = null;
                    }
                };
        }

        internal void ShowStartupFailureForHost(string correlationId, Exception exception)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_closed) return;
            ReleaseStartupHarness(restoreWindowCaption: true);
            var window = TopLevel.GetTopLevel(this) as Window;
            if (window is not null)
                ShowStartupFailure(window, correlationId, exception);
            // Presentation does not retire App or bypass the configured native
            // Closing/preflight/shutdown owner. That graph owns all borrowers.
        }

        /// <summary>Compatibility admission wrapper preserving the prior genuine-invalid-admission
        /// semantics (throws <see cref="ObjectDisposedException"/> when the host is no longer admitting).
        /// The App startup path uses <see cref="TryAcquireInitialization"/> instead so an EXPECTED accepted
        /// retirement can be distinguished from a genuine unexpected fault; this wrapper keeps the prior
        /// contract available for any existing caller.</summary>
        internal Task InitializeAsync(CancellationToken token)
        {
            var initialization = TryAcquireInitialization(token);
            if (initialization is null) throw new ObjectDisposedException(nameof(UnifiedWorkspaceHost));
            return initialization;
        }

        /// <summary>Gates late startup source admission on this host's OWN admission/retirement state,
        /// not just the App parent token. The host can accept a cooperative startup retirement (with
        /// <c>_initialization</c> still null) while the App owner remains open and its token is NOT yet
        /// canceled — <c>JoinOriginalAppProducers</c> drains the host before the App lifetime. In that
        /// window a late initialization must not fault into the disposed host. This returns null for
        /// exactly that expected accepted retirement (benign, no task issued, no fabricated completion
        /// witness); genuine unexpected faults inside real initialization still propagate through the
        /// returned task.</summary>
        internal Task? TryAcquireInitialization(CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            lock (_gate)
            {
                if (_initialization is not null) return _initialization;
                // Expected accepted retirement (startup retirement accepted, close pending, or closed)
                // → no source is issued and no completion is fabricated.
                if (OriginalClose is not null || _pendingClose is not null || _startupRetirement || _closed)
                    return null;
                ShowStartupLoading();
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _initialization = InitializeCoreAsync(start.Task, token);
                start.SetResult(); return _initialization;
            }
        }

        private async Task InitializeCoreAsync(Task start, CancellationToken token)
        {
            await start;
            // The cooperative retirement control flow lives INSIDE the body checkpoints (raw task status
            // + accepted-retirement qualification). There is intentionally NO outer catch-all waiver here:
            // a genuine FAULTED source carrying a same-token OCE, a mixed/foreign fault, or an independent
            // disposal/drain failure must propagate and stay retained, never erased by token/type alone.
            await InitializeCoreBodyAsync(token);
        }

        private async Task InitializeCoreBodyAsync(CancellationToken token)
        {
            using var source = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _appLifetime, _windowLifetime, _startupCancellation.Token);
            var currentToken = linked.Token;
            var startupClock = System.Diagnostics.Stopwatch.StartNew();
            void Stage(string name, string message)
            {
                WriteStartupStageDiagnostic("workspace/" + name + ": +" + startupClock.ElapsedMilliseconds + "ms");
                PublishStartupStage(message);
            }
            Stage("profile", "Opening your profile…");
            _actor = await ObserveActorAsync(currentToken);
            _boardReadSource = new NativeHomeFilesBoardReadSource(
                _services.GetRequiredService<HavenOS.Files.NativeHost.FilesNativeBrowserService>(), _actor);
            var filesBrowser = _services.GetRequiredService<HavenOS.Files.NativeHost.FilesNativeBrowserService>();
            if (OperatingSystem.IsLinux() && filesBrowser.HasNativeMutationOwner &&
                _services.GetService<IFilesOriginalBoardDocumentPhysicalOwner>() is { } boardPhysicalOwner)
            {
                _boardDocumentWriteOwner = filesBrowser.CreateOriginalBoardDocumentWriteOwner(boardPhysicalOwner);
                _boardWriteSource = new NativeHomeFilesBoardWriteSource(filesBrowser, _boardDocumentWriteOwner, _actor);
            }
            Stage("services", "Connecting your local workspace services…");
            var availability = await CheckAsync(currentToken);
            if (availability.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(availability.Message);
            DemandCurrent();
            var userPreferences = _services.GetRequiredService<UserPreferencesService>();
            Stage("fonts", "Loading your fonts…");
            var fontScope = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_actor.ProfileId));
            _fontLibrary = new LocalFontLibrary(_actor.ProfileId,
                Path.Combine(_services.GetRequiredService<IAppPaths>().DataDirectory, "Fonts", Convert.ToHexStringLower(fontScope)),
                ObserveAppearanceAuthorityAsync);
            await Track(LoadProfileFontsAsync(_fontLibrary, currentToken));
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested(); DemandCurrent();
            _homeTheme = new NativeHomeThemePreferences(userPreferences.HomeThemePreferencePath,
                new HomeThemeScope(HomeDataScope.DeviceLocal, _actor.ProfileId), UserPreferencesService.ProjectLegacyHomeTheme,
                lifetime => new ValueTask<bool>(ObserveAppearanceAuthorityAsync(lifetime)),
                callback => Dispatcher.UIThread.Post(callback), userPreferences.ApplyHomeThemePresentation);
            Stage("appearance", "Applying your appearance settings…");
            await Track(_homeTheme.RefreshAsync(currentToken));
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested(); DemandCurrent();
            // First-run gate: a fresh profile must complete (or recover) onboarding before normal
            // Home/Browse publication. Returning completed profiles bypass directly.
            Stage("welcome", "Restoring your workspace setup…");
            await RunFirstRunOnboardingGateAsync(_actor.ProfileId, currentToken);
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested(); DemandCurrent();
            // Mesh, Files and restored tabs can all write to the shared settings store.
            // Home must observe it before its first writer. Existing stores are never claimed here.
            if (_actor is { AccountId: null, OrganisationId: null } &&
                _services.GetService<SpacesOriginalStoreSetupBackend>() is { } setup)
            {
                var initialSpacesStore = await setup.EnsureOriginalNewEmptyStoreAsync(currentToken);
                if (initialSpacesStore.Actor != _actor) throw new UnauthorizedAccessException("The current Home profile changed during setup.");
                currentToken.ThrowIfCancellationRequested();
                DemandCurrent();
                _services.GetRequiredService<WorkspaceMeshAccess>().Bind(_home, initialSpacesStore, _windowLifetime, _appLifetime);
            }
            var coordinator = _services.GetRequiredService<WorkspaceSessionCoordinator>();
            await Track(_services.GetRequiredService<KeybindingService>().LoadAsync(currentToken));
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested(); DemandCurrent();
            Stage("session", "Reading your saved tabs…");
            var restored = await Track(coordinator.LoadAsync(currentToken));
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested(); DemandCurrent();
            _session = new UnifiedWorkspaceSession(coordinator, restored);
            var persistence = _session.OpenWindow(_session.MainWindowId, _actor.ProfileId);
            var actualTheme = _homeTheme
                ?? throw new InvalidOperationException("The original Home theme owner is unavailable.");
            var stacks = new StacksBuildContentBinding(_actor, this, actualTheme.Context, _windowLifetime, () => IsCurrent,
                (intent, settlement) => IsCurrent && _workspace is { } workspace &&
                    workspace.TryQueueNavigationOriginal(intent, settlement, out var navigation) ? navigation : null,
                actual => { _ = Track(actual); },
                (BuildStackVirtualReadAdmission)(_home.Services.GetService(typeof(BuildStackVirtualReadAdmission))
                    ?? throw new InvalidOperationException("The original Home Stacks review is unavailable.")),
                PresentOriginalStackReadReviewAsync,
                _home.Services.GetService(typeof(HomeResourceOperationBroker)) as HomeResourceOperationBroker,
                PresentOriginalStackBranchSaveAsync);
            Task PresentOriginalStackBranchSaveAsync(string requestId, CancellationToken token)
            {
                token.ThrowIfCancellationRequested(); DemandCurrent();
                var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
                if (!approvals.IsBoundToOriginalComposition(_home))
                    throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                return approvals.PresentInlineOriginalAsync(_actualWindow, requestId, token, theme: _homeTheme?.Context);
            }
            Task PresentOriginalStackReadReviewAsync(string requestId, Task originalSettlement, CancellationToken token)
            {
                token.ThrowIfCancellationRequested(); DemandCurrent();
                var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
                if (!approvals.IsBoundToOriginalComposition(_home))
                    throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                return approvals.PresentCancellableStacksReadAsync(_actualWindow, requestId, token,
                    () => this.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(button => button.Name == "BrowseWindowCloseButton" && button.IsEffectivelyVisible),
                    () => _app.RequestOriginalPrimaryUserClose(_actualWindow),
                    () => { _ = Track(ResumeOwnerCloseAfterReviewAsync(originalSettlement)); });
            }
            async Task ResumeOwnerCloseAfterReviewAsync(Task originalSettlement)
            {
                await originalSettlement.ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (IsCurrent) _app.RequestOriginalPrimaryUserClose(_actualWindow);
                });
            }
            var files = FilesBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime,
                actualTheme.Context, CreateFilesBoardOpenHost,
                presentCreateFolderReview: async (requestId, token) =>
                {
                    var pending = await Dispatcher.UIThread.InvokeAsync<Task>(() =>
                    {
                        token.ThrowIfCancellationRequested(); DemandCurrent();
                        var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
                        if (!approvals.IsBoundToOriginalComposition(_home))
                            throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                        return approvals.PresentInlineOriginalAsync(_actualWindow, requestId, token, theme: _homeTheme?.Context);
                    }, DispatcherPriority.Normal, token);
                    await pending;
                }, stackHost: stacks.ForFilesTab, artifactHost: source => new NativeFilesArtifactOpenHost((actor, location, settlement) =>
                {
                    DemandCurrent();
                    if (_actor != actor || actor.ProfileId != source.ProfileId || source.Privacy != BrowserTabPrivacy.Standard ||
                        OriginalClose is not null || _workspace is not { } workspace ||
                        _chrome?.ObserveOriginalAppContent(source.TabId) is not { IsPublicationCurrent: true } original ||
                        original.Address.Authority != "files") return false;
                    return workspace.QueueNavigation(new(source.TabId, location,
                        OpenInNewTab: true), settlement);
                }));
            var spaces = SpacesBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime,
                (intent, settlement) => OriginalClose is null && _workspace is { } workspace && workspace.QueueNavigation(intent, settlement),
                actualApp: _app, actualWindow: _actualWindow, interfaceTheme: actualTheme.Context,
                openModelPicker: token => _sharedGateway is { } gateway
                    ? gateway.OpenModelPickerAsync(token)
                    : Task.FromResult(Haven.Application.Haven.HavenSharedOpenResult.Refused("ModelPickerUnavailable",
                        "The shared model picker is not ready.")));
            spaces.BindOriginalQuestionVisitSource(new(CaptureOriginalSpacesQuestionVisit, IsOriginalSpacesQuestionVisitCurrent));
            var build = BuildBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime,
                (intent, settlement) => OriginalClose is null && _workspace is { } workspace && workspace.QueueNavigation(intent, settlement),
                interfaceTheme: actualTheme.Context, approvalHost: _actualWindow, stackHost: stacks.ForFilesTab);
            var boards = BoardsBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime,
                () => actualTheme.Current.Accessibility.ReduceMotion, actualTheme.Context,
                (token, store, folder, file, revision) => (_boardReadSource ?? throw new UnauthorizedAccessException(
                    "The original Home Files board reader is unavailable."))
                    .TakePrepared(token, store, folder, file, revision),
                (token, store, folder, file, revision) => (_boardWriteSource ?? throw new UnauthorizedAccessException(
                    "The original Home Files board writer is unavailable."))
                    .TakePrepared(token, store, folder, file, revision),
                createAndOpenBoard: CreateAndOpenBoardAsync,
                restoreBoardRead: async (request, address, token) =>
                {
                    var prepared = BoardsBrowseAppContentAddress.Parse(await PrepareRestoredFilesBoardAsync(request, address, token));
                    return (_boardReadSource ?? throw new UnauthorizedAccessException("The Home Files reader retired."))
                        .TakePrepared(prepared.ReadToken!.Value, prepared.StoreId!.Value, prepared.ParentFolderId!.Value,
                            prepared.FileId!.Value, prepared.RevisionId!.Value);
                },
                restoreBoardWrite: async (request, address, token) =>
                {
                    var prepared = BoardsBrowseAppContentAddress.Parse(await PrepareRestoredFilesBoardAsync(request, address, token));
                    return (_boardWriteSource ?? throw new UnauthorizedAccessException("The Home Files writer retired."))
                        .TakePrepared(prepared.ReadToken!.Value, prepared.StoreId!.Value, prepared.ParentFolderId!.Value,
                            prepared.FileId!.Value, prepared.RevisionId!.Value);
                }, openLocalBoard: OpenLocalBoardAsync, recentFiles: ReadRecentFilesBoardsAsync);
            var canvas = CanvasBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime, actualTheme.Context);
            canvas.RequestAsk = tabId => IsCurrent && _workspace?.TryStartAppQuestion(tabId) == true;
            var present = PresentBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime);
            var write = WriteBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime);
            write.EditorTheme = actualTheme.Context;
            var mesh = MeshBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime);
            var games = GamesBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime, actualTheme.Context,
                (intent, settlement) => OriginalClose is null && _workspace is { } workspace && workspace.QueueNavigation(intent, settlement), build: build);
            var data = DataBrowseAppContentFactory.BindOriginalSameProcess(_services, _home, _appLifetime, _windowLifetime);
            var automations = AutomationsBrowseAppContentFactory.BindOriginalSameProcess(
                _services, _home, _actualWindow, _appLifetime, _windowLifetime);
            var modes = _services.GetRequiredService<IModeRegistry>();
            // The SAME production registration helper builds the genuine native-app set (files, spaces,
            // dev, boards, canvas, present); legacy callers retain their existing registration set.
            // Chat is canonicalized to the Spaces Chat resource by HomeLaunchRouteResolver before admission.
            var preview = new HavenLayoutPreferences<PreviewApps>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "preview-apps",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, new(false), _ => true);
            await preview.RestoreAsync(currentToken);
            DemandCurrent();
            var apps = new NativeAppContentRegistry(modes,
                NativeAppContentRegistry.NativeAppContentRegistrations.Build(files, spaces, stacks.Alongside(build), boards, canvas, present, write, mesh, games)
                    .Append(DataBrowseAppContentFactory.Registration(data))
                    .Append(AutomationsBrowseAppContentFactory.Registration(automations))
                    .Append(ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                        "forms", "Forms", HavenAppRouteKind.Forms, (actor, run) =>
                            new Views.Pages.Forms.FormsWorkspace(new LocalFormLibrary(_services, _home, actor),
                                run, actualTheme.Context)))
                    .Append(ModelWorkspaceAppContentFactory.Planner(_services, _home, _appLifetime, _windowLifetime,
                        (actor, run, taskId) =>
                            new Views.Pages.Plan.PlannerWorkspace(_services.GetRequiredService<IPlannerRepository>(),
                                _services.GetRequiredService<PlannerStructuredEntityService>(), run,
                                new HavenLayoutPreferences<Views.Pages.Plan.PlannerGroups>(
                                    _services.GetRequiredService<IVersionedSettingsStore>(), actor.ProfileId, "planner-groups",
                                    ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, new([]), groups => groups.Valid),
                                _services.GetRequiredService<PlannerCalendarConnections>(), actualTheme.Context, taskId)))
                    .Append(ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                        "imagine", "Frame", HavenAppRouteKind.Imagine, (actor, run) =>
                            new Views.Pages.Imagine.FrameWorkspace(_services, _home, actor, run, actualTheme.Context,
                                new(ToggleCreativeBriefAsync, RefreshCreativeBrief))))
                    .Append(ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                        "wave", "Wave", HavenAppRouteKind.ModeWorkspace, (actor, run) =>
                            new Views.Pages.Wave.WaveGenerator(_services, _home, actor, run, actualTheme.Context,
                                new(ToggleCreativeBriefAsync, RefreshCreativeBrief))))
                    .Append(ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                        "motion", "Motion", HavenAppRouteKind.ModeWorkspace, (actor, run) =>
                            new Views.Pages.Motion.MotionGenerator(_services, _home, actor, run, actualTheme.Context,
                                new(ToggleCreativeBriefAsync, RefreshCreativeBrief))))
                    .Concat(TerminalRegistration(actualTheme.Context))
                    .Concat(ExperimentRegistrations(actualTheme.Context))
                    .Append(ModelWorkspaceAppContentFactory.Native(_services, _home, _appLifetime, _windowLifetime,
                        "connect", "Connect", HavenAppRouteKind.ModeWorkspace,
                        request => (ledger, actor, retain) => ledger.Invoke(() =>
                        {
                            bool Current() => IsCurrent && OriginalClose is null && _actor == actor &&
                                _chrome?.State.SelectedTabId == request.TabId &&
                                _chrome.ObserveOriginalAppContent(request.TabId) is { IsPublicationCurrent: true } source &&
                                source.Address == request.Address;
                            var text = _services.GetService<HomeModelSelectionSource>() is { } selection
                                ? new SelectedLocalText(_services.GetRequiredService<IProviderModelClient>(), selection,
                                    _services.GetRequiredService<UserPreferencesService>(), actor, Current) : null;
                            return new Views.Pages.Mail.ConnectPage(_services, null, page => retain(page))
                            {
                                InterfaceTheme = actualTheme.Context,
                                CheckProfile = async token => Current() && await _home.Profiles.GetCurrentAsync(token) == actor && Current(),
                                OpenConnections = () => Current() && _workspace is { } workspace &&
                                    workspace.QueueNavigation(new BrowseNavigationIntent(request.TabId,
                                        AppContentAddress.Parse("browse://home/settings/settings-plugins"), OpenInNewTab: true),
                                        Task.CompletedTask),
                                ReviewModel = async token =>
                                {
                                    if (text is null || await text.ResolveAsync(token) is not { } chosen) return null;
                                    return new(chosen.DisplayName ?? chosen.ModelId!, async (system, input, ct) =>
                                        (await text.CompleteAsync(chosen, system, input, ct))?.Text);
                                }
                            };
                        })))
                    .Append(ModelWorkspaceAppContentFactory.Voice(_services, _home, _appLifetime, _windowLifetime))
                    .Append(ModelWorkspaceAppContentFactory.Train(_services, _home, _appLifetime, _windowLifetime)), () => IsCurrent)
            {
                Preview = preview
            };
            apps.ReviewUnsaved = ReviewUnsavedAsync;
            build.DestinationAvailable = key => IsCurrent && apps.HasNativeBinding(key);
            var catalogue = _app.RetainOriginalModelCatalogueRegistry(_services.GetRequiredService<IServiceProvider>());
            var privacy = _services.GetRequiredService<IPrivacyPreferenceStore>();
            var defaultKeyboard = HavenKeyboardLayout.Default(_services.GetRequiredService<KeybindingService>().GetBinding("SearchTabs"));
            var keyboard = new HavenLayoutPreferences<HavenKeyboardLayout>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "keyboard",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, defaultKeyboard, layout => layout.IsValid());
            await keyboard.RestoreAsync(currentToken);
            DemandCurrent();
            var toolbar = new HavenLayoutPreferences<BrowseToolbarLayout>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "toolbar",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, BrowseToolbarLayout.Default, value => value.IsValid());
            var sidebar = new HavenLayoutPreferences<HomeSidebarLayout>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "sidebar",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, HomeSidebarLayout.Default, value => value.IsValid());
            var conversationLayout = new HavenLayoutPreferences<ConversationLayout>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "conversation",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, ConversationLayout.Default, layout => Enum.IsDefined(layout.Width));
            var chatDiagnostics = new HavenLayoutPreferences<ChatDiagnostics>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "chat-diagnostics",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, new(false), _ => true);
            await chatDiagnostics.RestoreAsync(currentToken);
            DemandCurrent();
            var blitzPreferences = new HavenLayoutPreferences<BlitzPreferences>(
                _services.GetRequiredService<IVersionedSettingsStore>(), _actor.ProfileId, "blitz",
                ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync, new(), value => value.IsValid());
            await blitzPreferences.RestoreAsync(currentToken);
            DemandCurrent();
            var liveBlitz = _services.GetServices<Haven.Application.IPlatformToolProvider>().OfType<BlitzLiveEngine>().SingleOrDefault();
            liveBlitz?.Attach(blitzPreferences, _actualWindow);
            await conversationLayout.RestoreAsync(currentToken);
            DemandCurrent();
            _contentLayout = conversationLayout;
            Resources[CuiContentWidth.ResourceKey] = (conversationLayout.Current?.Value ?? ConversationLayout.Default).ContentWidth;
            conversationLayout.Committed += ApplyContentWidth;
            _services.GetRequiredService<ConversationLayoutService>().Attach(_actor, conversationLayout, chatDiagnostics, apps.CanSuggestInChat);
            var outcomes = _services.GetRequiredService<HomeModelOutcomes>();
            await outcomes.RestoreAsync(_actor, OutcomePreferences(_actor), currentToken);
            DemandCurrent();
            await toolbar.RestoreAsync(currentToken);
            DemandCurrent();
            await sidebar.RestoreAsync(currentToken);
            DemandCurrent();
            var home = new UnifiedHomeContentFactory(modes, CreateDashboard,
                () => new Haven.Desktop.Views.Pages.Home.HomeDiscoverPage(new HomeDiscoverCatalog(catalogue.Providers.Select(provider =>
                    new HomeRegisteredModelCatalogueSource(catalogue, provider.Id, () => !privacy.Current.LocalOnlyMode, new HomeDulchePackagedModelEvidenceSource()))),
                    _services.GetRequiredService<IHuggingFaceModelService>(), _home.Profiles, _services.GetRequiredService<DulcheLocalClient>(),
                    _services.GetRequiredService<ICatalogRepository>(), actualTheme.Context,
                    async token => (await OpenModelPickerPanelAsync(token)).Opened, UseDiscoveredModelAsync,
                    modelProfiles: new HomeModelProfileRepository(_home.StateStore),
                    contextPolicies: new HomeModelContextPolicyRepository(_home.StateStore),
                    providerSetups: new HomeModelProviderSetupRepository(_home.StateStore),
                    localArtifactValidator: path => !string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path),
                    meshPreferences: new HomeModelMeshPreferenceRepository(_home.StateStore),
                    responsePreferences: new HomeModelResponsePreferenceRepository(_home.StateStore),
                    roleSettings: new HomeModelRoleSettingsRepository(_home.StateStore),
                    inferenceSettings: new HomeModelInferenceSettingsRepository(_home.StateStore),
                    inferenceDevicePool: async token => HomeInferenceDevicePoolSource.Read(
                        await new Haven.Infrastructure.LocalModelHardwareProbe().ReadAsync(token)),
                    responseSettings: new HomeModelResponseSettingsRepository(_home.StateStore),
                    advancedInferenceSettings: new HomeModelAdvancedInferenceSettingsRepository(_home.StateStore),
                    permissionSettings: new HomeModelPermissionSettingsRepository(_home.StateStore),
                    recommendations: new HomeDashboardModelSource(new Haven.Infrastructure.LocalModelHardwareProbe(),
                        _services.GetRequiredService<IHuggingFaceModelService>(), async token => await ObserveActorAsync(token),
                        () => IsCurrent && !privacy.Current.LocalOnlyMode))
                    .WithDiagnostics(chatDiagnostics)
                    .WithCloudModels(new DesktopCloudModels(_services, _actor.ProfileId)),
                (intent, settlement) => OriginalClose is null && _workspace is { } workspace && workspace.QueueNavigation(intent, settlement),
                PrepareNewTabChatDraftAsync, AdmitHomeAsync, () => IsCurrent, _windowLifetime,
                aiAvailable: _services.GetRequiredService<IConversationProductionRepository>().SupportsUnsentChatDraft,
                events: request =>
                {
                    DemandCurrent();
                    var actor = _actor ?? throw new UnauthorizedAccessException("The original Home profile is unavailable.");
                    var foundation = _services.GetRequiredService<V10FoundationService>();
                    HomePermissionAuditReader platformAudit = async token =>
                    {
                        var runtime = await foundation.GetRuntimeAsync(token).ConfigureAwait(false);
                        return await V10PermissionActivityProjection.ReadAsync(runtime, token).ConfigureAwait(false);
                    };
                    var activity = new HavenOS.Home.PermissionsTrustNotifications.HomePermissionActivitySource(
                        _home.Permissions, _home.Profiles, actor, platformAudit);
                    HomeEventsDestinationPage? eventsPage = null;
                    var links = new HomeEventsPermissionLinkRouter(token => AdmitHomeAsync(request, token),
                        () => IsCurrent,
                        (address, settlement) => _workspace is { } workspace &&
                            workspace.QueueNavigation(new(request.TabId, address, OpenInNewTab: false), settlement),
                        () => eventsPage?.WhenActionsIdleAsync() ?? Task.CompletedTask);
                    eventsPage = new HomeEventsDestinationPage(new HomeEventsService([activity], activity),
                        token => AdmitHomeAsync(request, token), links);
                    return eventsPage;
                },
                settings: request => new HomeSettingsDestinationPage(actualTheme,
                    token => AdmitHomeSettingsAsync(request, token), _services.GetRequiredService<DulcheLocalClient>(),
                    _actor is { } connectionsActor && connectionsActor.ProfileId == request.ProfileId
                        ? new DesktopCloudModels(_services, connectionsActor) : null)
                {
                    FontLibrary = _fontLibrary,
                    ToolbarPreferences = toolbar,
                    BrowserOwner = () => IsCurrent && request.Privacy == BrowserTabPrivacy.Standard &&
                        request.ProfileId == _actor?.ProfileId && _workspace is { IsReady: true } ? _chrome : null,
                    KeyboardPreferences = keyboard,
                    ReadKeyboardAutomations = ReadKeyboardAutomationsAsync,
                    ConversationPreferences = conversationLayout,
                    DebugPreferences = chatDiagnostics,
                    BlitzPreferencesStore = liveBlitz is not null && request.Privacy == BrowserTabPrivacy.Standard &&
                        request.ProfileId == _actor?.ProfileId ? blitzPreferences : null,
                    MemoryOwner = _services.GetService<OriginalSpaceRequestPolicySource>(),
                    SidebarPreferences = sidebar,
                    SidebarLocations = bookmarks => SidebarLocations(request, bookmarks),
                    AppPaths = _services.GetRequiredService<IAppPaths>(),
                    LocalPreferences = _services.GetRequiredService<UserPreferencesService>(),
                    V10Sandbox = _services.GetRequiredService<V10SandboxSettingsService>(),
                    NativeAppAvailable = apps.HasImplementation,
                    SpacesStoreSetup = _services.GetRequiredService<SpacesOriginalStoreSetupBackend>(),
                    ToolLibrary = _actor is { AccountId: null, OrganisationId: null } local &&
                        local.ProfileId == request.ProfileId && request.Privacy == BrowserTabPrivacy.Standard
                        ? () => _actor == local && IsCurrent
                            ? new OriginalToolLibraryHost(_services.GetRequiredService<ToolLibrarySource>(), _home,
                                _services.GetRequiredService<HomeNativeApprovalWindowOwner>(), _actualWindow, local, actualTheme.Context)
                            : null
                        : null,
                    V10Guardian = _services.GetRequiredService<V10GuardianService>(),
                    ModelPermissions = _services.GetService<IModelPermissionStore>(),
                    ReadRuleModelAsync = _actor is { } ruleActor && ruleActor.ProfileId == request.ProfileId &&
                        _services.GetService<HomeModelSelectionSource>() is { } ruleSource
                        ? async (generation, token) =>
                        {
                            var saved = await ruleSource.ResolveConfiguredAsync(generation, token);
                            if (saved is not { RouteRevision: > 0, ProviderId.Length: > 0, ModelId.Length: > 0 } ||
                                saved.Generation != generation || saved.Actor != ruleActor || _actor != ruleActor ||
                                saved.AuthenticationRevision != ruleActor.AuthenticationRevision) return null;
                            return $"{saved.ProviderId}:{saved.ModelId}";
                        } : null,
                    V10Compaction = _services.GetRequiredService<V10ContextCompactionService>(),
                    V10ActiveWork = _services.GetRequiredService<V10HavenActiveWorkService>(),
                    V10ScheduledWork = _services.GetRequiredService<V10ScheduledWorkService>(),
                    V10ContextualAgents = _services.GetRequiredService<V10ContextualAgentService>(),
                    LocalAssistant = _actor is { } settingsActor
                        ? DesktopEditorAi.Create(_services, _home, settingsActor) : null,
                    OpenPermissionReviewAsync = async token =>
                    {
                        await AdmitHomeSettingsAsync(request, token);
                        var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
                        if (!approvals.IsBoundToOriginalComposition(_home))
                            throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                        await approvals.OpenOriginalAsync(cancellationToken: _windowLifetime);
                    },
                    OpenOwnerAsync = async (owner, token) =>
                    {
                        await AdmitHomeSettingsAsync(request, token);
                        return await (owner switch
                        {
                            HomeSettingsOwner.ModelPicker => OpenModelPickerPanelAsync(token),
                            HomeSettingsOwner.Profile => OpenProfilePanelAsync(token),
                            HomeSettingsOwner.Notifications => OpenNotificationsPanelAsync(token),
                            _ => throw new ArgumentOutOfRangeException(nameof(owner))
                        });
                    }
                },
                library: request => CreateHomeLibraryPage(request, actualTheme.Context),
                filesAvailable: true,
                newTabLayout: request => new NewTabLayoutPreferences(
                    _services.GetRequiredService<IVersionedSettingsStore>(), request.ProfileId,
                    token => AdmitHomeAsync(request, token),
                    new NewTabBackgroundAssets(_services.GetRequiredService<IAppPaths>().DataDirectory, request.ProfileId))
                {
                    PrepareFirstWrite = EnsureLayoutStoreAsync
                },
                assistantsAvailable: true, shortcutAppAvailable: apps.HasImplementation,
                interfaceTheme: actualTheme.Context,
                appPins: _services.GetRequiredService<IPinRepository>(),
                appHubs: request => new HomeAppHubPreferences(
                    _services.GetRequiredService<IVersionedSettingsStore>(), request.ProfileId,
                    token => AdmitHomeAsync(request, token)),
                savedModels: request => new HomeSavedModelPreferences(
                    _services.GetRequiredService<IVersionedSettingsStore>(), request.ProfileId,
                    token => AdmitHomeAsync(request, token)),
                explore: request => new HomeExploreDestinationPage(modes,
                    _services.GetService<IProviderModelClient>() is { } exploreModels &&
                        _services.GetService<HomeModelSelectionSource>() is { } exploreSelection
                        ? new HomeExplorePlanner(exploreModels, exploreSelection) : null,
                    token => AdmitHomeAsync(request, token), apps.HasImplementation,
                    (address, brief, conversationId, settlement) => OriginalClose is null && _workspace is { } workspace &&
                        workspace.QueueNavigation(new(request.TabId, address, true)
                        { Brief = new(conversationId, brief) }, settlement), actualTheme.Context),
                specialists: request => new HomeSpecialistsDestinationPage(_services.GetRequiredService<ICatalogRepository>(),
                    token => AdmitHomeAsync(request, token), actualTheme.Context))
            {
                SidebarPreferences = sidebar,
                Preview = preview,
                Suggestions = ExploreSuggestions,
                Briefing = request => new HomeBriefingSource(_services.GetService<HavenNotificationService>(),
                    _services.GetService<IPlannerRepository>(), token => AdmitHomeAsync(request, token)),
                SubmitQuestion = async (origin, question, token) =>
                {
                    if (_chrome is not { } chrome || chrome.State.SelectedTab is not { } selected ||
                        selected.Id != origin.TabId || selected.ProfileId != origin.ProfileId ||
                        selected.Privacy != BrowserTabPrivacy.Standard ||
                        !UnifiedHomeContentFactory.IsExploreLocation(selected.Address) ||
                        chrome.ObserveOriginalAppContent(selected.Id) is not { IsPublicationCurrent: true } owner ||
                        owner.Address != selected.Address)
                        return "Return to Explore to send your question.";
                    return await new SharedHostContext(this).AskAsync(selected, question, [], token);
                }
            };
            IBrowseEngineHostFactory? engines = null;
#if HAVEN_LINUX_CHROMIUM
            if (!OperatingSystem.IsWindows())
                engines = new LinuxBrowseEngineFactory(
                    _services.GetRequiredService<BrowserDownloadTransport>(),
                    _services.GetRequiredService<IBrowserNativeDownloadService>());
#endif
#if HAVEN_WINDOWS_DESKTOP
            engines = new WindowsChromiumEngineFactory((tab, engine, origin, kind) =>
                (_chrome ?? throw new InvalidOperationException("The original Browse owner is not published."))
                    .ObserveOriginPermission(tab, engine, origin, kind),
                _services.GetRequiredService<BrowserDownloadTransport>(), _services.GetRequiredService<IBrowserNativeDownloadService>());
#endif
            Stage("tabs", "Restoring your open tabs…");
            var chromeCreation = Track(BrowseChrome.CreateAsync(_services.GetRequiredService<IAppPaths>(), engines,
                _services.GetRequiredService<IBrowserAutomationService>(), currentToken, apps, home, _actor.ProfileId, persistence,
                deferBackgroundRestoration: true,
                recoveryLedger: _services.GetService<IRuntimeRecoveryLedger>()));
            _chromeCreation = chromeCreation;
            try { _chrome = await chromeCreation; }
            catch (OperationCanceledException error) when (IsAcceptedStartupRetirement(currentToken) &&
                chromeCreation.IsCanceled && IsOwnerTokenCancellation(currentToken, error))
            {
                // Startup retirement canceled restored-tab admission; BrowseChrome already
                // retired its failed startup and joined its cleanup. Stop without publishing.
                lock (_gate)
                {
                    _sources.Remove(chromeCreation);
                    _chromeCreation = null;
                }
                WriteStartupStageDiagnostic("workspace/chrome-retired: restored chrome admission canceled by accepted startup retirement");
                return;
            }
            if (IsAcceptedStartupRetirement(currentToken)) return;
            Stage("chrome", "Opening the workspace…");
            DemandCurrent();
            _sharedGateway = new HavenGateway(this);
            _contextualAgentHost = new BrowserContextualAgentHost(_chrome,
                _services.GetService<V10HavenBrowserContextService>(),
                _services.GetService<Haven.Application.IOllamaClient>(),
                _services.GetService<UserPreferencesService>());
            _workspace = new BrowseNativeWorkspace(_chrome, _ => IsCurrent,
                CaptureOriginalDownloadFilesService(), sharedContext: new SharedHostContext(this), tabIconSource: TabIconSource,
                windowControls: _startupCaption ??= new UnifiedWindowControls(this),
                tabSearchShortcut: () => _services.GetRequiredService<KeybindingService>().GetBinding("SearchTabs"),
                contextualAgent: _contextualAgentHost,
                organiseConversationView: new Haven.Desktop.Views.Pages.Organise.OrganiseConversationCuiView(
                    _services.GetService<V10OrganiseContextService>()),
                taskEffectsView: new Haven.Desktop.Views.Pages.TaskEffects.TaskEffectActivityCuiView(
                    _services.GetService<V10TaskEffectActivityService>()),
                blitzView: new Haven.Desktop.Views.Pages.Blitz.BlitzWorkspaceCuiView(
                    liveBlitz, blitzPreferences),
                createView: new Haven.Desktop.Views.Pages.Create.CreateWorkspaceCuiView(
                    _services.GetService<V10CreateCandidateService>(),
                    CaptureActiveCreateTarget, actualTheme.Context, AdmitCreativeBriefAsync, DraftCreativeBriefAsync),
                workView: new Haven.Desktop.Views.Pages.Work.WorkDocumentContextCuiView(
                    _services.GetService<V10WorkDocumentContextService>(),
                    CaptureActiveWorkDocument, CreateChartReferences(), task => Track(task)),
                outputsView: new Haven.Desktop.Views.Pages.Outputs.EditableOutputsCuiView(
                    _services.GetService<V10EditableOutputService>()),
                experimentsView: new Haven.Desktop.Views.Pages.Experiments.ExperimentsCuiView(
                    _services.GetService<V10ExperimentService>()),
                manageView: new Haven.Desktop.Views.Pages.TaskInventory.TaskInventoryCuiView(
                    _services.GetService<V10TaskInventoryService>()),
                devAgentView: new Haven.Desktop.Views.Pages.DevelopmentAgent.DevelopmentAgentCuiView(
                    _services.GetService<V10DevelopmentAgentService>()),
                actionsView: new Haven.Desktop.Views.Pages.ActionsReview.ActionsReviewCuiView(
                    _services.GetService<V10OrganisationActionService>()),
                integrationsView: new Haven.Desktop.Views.Pages.Integrations.IntegrationsCuiView(
                    _services.GetService<V10IntegrationService>(),
                    new DesktopConnectors(_services, _home, _actor, _actualWindow, _windowLifetime)));
            if (_actor is { } savedBoardActor)
                _workspace.BindOriginalSavedBoardLocation(origin => ResolveMissingSavedBoardFolder(origin, savedBoardActor),
                    _appLifetime, _windowLifetime);
            ApplyKeyboard(keyboard.Current?.Value ?? defaultKeyboard);
            keyboard.Committed += saved => { if (IsCurrent) ApplyKeyboard(saved.Value); };
            if (toolbar.Current is { } loaded) _workspace.ApplyToolbar(loaded.Value);
            toolbar.Committed += saved => { if (IsCurrent) _workspace?.ApplyToolbar(saved.Value); };
            var theme = _homeTheme?.Context
                ?? throw new InvalidOperationException("The original Home theme owner is unavailable.");
            var scene = BrowseNativeSurface.CreateScene(_workspace, this, appearance: null, theme)
                with { PresentationScope = PresentationForAddress(_workspace.State.SelectedTab.Address) };
            _workspace.PropertyChanged += OnSelectedAppPresentationChanged;
            var controlRegistry = scene.ControlRegistry
                ?? throw new InvalidOperationException("The original Browse CUI control registry is unavailable.");
            RegisterBrowseImages(controlRegistry);
            _scene = new CuiSceneHost(controlRegistry, _chrome.IsVerifiedSettledActionFailure);
            _scene.SetValue(CuiSceneHost.ActionNoticeProperty, (Action<CuiActionFailure>)OnSceneActionNotice);
            _workspace.TabCloseDeclined += OnTabCloseDeclined;
            _scene.AttachedToVisualTree += OnOriginalBrowseSceneAttached;
            // Keep the authored opening screen attached while the new
            // scene checks readiness and prepares its own controls. Mount
            // the frame and retire the old caption in one UI turn.
            _sceneInitialization = Track(_scene.ShowAsync(scene, currentToken));
            var ready = await _sceneInitialization;
            if (IsAcceptedStartupRetirement(currentToken)) return;
            currentToken.ThrowIfCancellationRequested();
            DemandCurrent();
            ComposeSharedFrame();
            ReleaseStartupHarness();
            Stage("ready", "Workspace ready");
            RefreshSelectedAppPresentation();
            _workspace.ObserveReadiness(ready);
            if (ready.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(ready.Message);
            // Only this completed, genuinely mounted Browse owner chooses a static
            // legacy fallback. It may remain visible in a transient action-status
            // strip; no opacity inference or change to the CUI material is made.
            _actualWindow.UseOriginalUnifiedWorkspaceStaticFallback(this);
            BindDocumentInspector();
        }

        private Views.Pages.Create.ICreateBriefSource? ActiveCreateEditor()
        {
            if (!IsCurrent || OriginalClose is not null || _chrome is null || _workspace is not { IsReady: true } ||
                _actor is null) return null;
            var tab = _chrome.State.SelectedTab;
            if (tab.Privacy != BrowserTabPrivacy.Standard || tab.ProfileId != _actor.ProfileId) return null;
            return _chrome.ObserveOriginalAppContent(tab.Id) is IBrowseNativeAppContentSession
            {
                IsPublicationCurrent: true,
                OriginalNativeView: LocalWorkspaceContent
                {
                    IsEnabled: true,
                    Content: Views.Pages.Create.ICreateBriefSource source
                }
            } ? source : null;
        }

        private Views.Pages.Create.CreateWorkspaceTarget? CaptureActiveCreateTarget()
        {
            var selected = ActiveCreateEditor()?.CaptureBriefTarget();
            if (selected is null || _chrome is null || !Guid.TryParse(_actor?.ProfileId, out var profile) ||
                profile == Guid.Empty) return null;
            return selected with { TabId = _chrome.State.SelectedTabId, ProfileId = profile };
        }

        private void RefreshCreativeBrief(Views.Pages.Create.ICreateBriefSource editor)
        {
            if (_workspace?.CreateView is Views.Pages.Create.CreateWorkspaceCuiView { IsVisible: true } drawer &&
                ReferenceEquals(editor, ActiveCreateEditor()))
                drawer.OnActiveContextChanged();
        }

        private async Task<bool> ToggleCreativeBriefAsync(Views.Pages.Create.ICreateBriefSource editor,
            CancellationToken token)
        {
            const string action = "9to1.Browse.ToggleCreate";
            if (!ReferenceEquals(editor, ActiveCreateEditor()) || CaptureActiveCreateTarget() is null ||
                _workspace is not { } workspace || workspace.IsActionAvailable(action) != true) return false;
            await workspace.DispatchAsync(action, null, token);
            return true;
        }

        private async Task AdmitCreativeBriefAsync(Views.Pages.Create.CreateWorkspaceTarget target, CancellationToken token)
        {
            if (_actor is not { } actor || await _home.Profiles.GetCurrentAsync(token) != actor ||
                !target.Matches(CaptureActiveCreateTarget()))
                throw new UnauthorizedAccessException("The active project changed.");
        }

        private async Task<string> DraftCreativeBriefAsync(Views.Pages.Create.CreateWorkspaceTarget target, string text,
            CancellationToken token)
        {
            await AdmitCreativeBriefAsync(target, token);
            var tab = _chrome!.State.SelectedTab;
            var origin = new BrowseAppContentRequest(tab.Id, tab.Address, tab.ProfileId, tab.Privacy);
            bool Current() => target.Matches(CaptureActiveCreateTarget());
            var address = await CreateChatDraftAsync(origin, text, Current, token);
            if (Current() && _workspace is { } workspace &&
                workspace.TryQueueNavigationOriginal(new(tab.Id, address, OpenInNewTab: true), Task.CompletedTask,
                    out var movement) && movement is not null)
                await movement;
            return "Draft saved in Spaces. Review it there before sending.";
        }

        private WorkChartReferences CreateChartReferences()
        {
            var actor = _actor ?? throw new UnauthorizedAccessException();
            void Source(Action action) => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandCurrent(); action(); return true; });
            var data = new ProfileBoundDataServices(_services.GetRequiredService<IDataWorkbookRepository>(),
                _services.GetRequiredService<IDataWorkbookFormatService>(), _services.GetRequiredService<IDataWorkbookQueryService>(),
                _home.Profiles, actor, Source, task => Track(task), () => IsCurrent && _actor == actor);
            return new(_services.GetRequiredService<V10FoundationService>(), actor.ProfileId,
                data.LoadAsync, async token =>
                {
                    if (await ObserveActorAsync(token) != actor) throw new UnauthorizedAccessException();
                });
        }

        private Haven.Desktop.Views.Pages.Work.WorkDocumentSnapshot? CaptureActiveWorkDocument() =>
            _chrome is null ? null : CaptureWorkDocument(_chrome.State.SelectedTab);

        private Haven.Desktop.Views.Pages.Work.WorkDocumentSnapshot? CaptureWorkDocument(BrowseTabSnapshot tab)
        {
            if (_chrome is null || _workspace is null || tab.Privacy != BrowserTabPrivacy.Standard ||
                tab.ProfileId != _actor?.ProfileId) return null;
            var authority = tab.Address.Authority?.ToLowerInvariant() ?? string.Empty;
            var app = authority switch
            {
                "data" or "write" or "present" or "boards" or "canvas" or "flow" or "decks" or "forms" => authority,
                _ => string.Empty
            };
            if (app.Length == 0) return null;

            var appLabel = char.ToUpperInvariant(app[0]) + app[1..];
            var session = _chrome.ObserveOriginalAppContent(tab.Id);
            if (app == "data" && session is IBrowseNativeAppContentSession { IsPublicationCurrent: true } data &&
                data.OriginalNativeView is Haven.Desktop.Views.Pages.Data.DataPage { Workbook: { } book } page)
            {
                var chart = page.SavedChartForLink;
                var cells = page.SelectedTextForChat();
                return new("data", "Data", book.Id.ToString("N"), book.Title, $"v{book.Version}",
                    "workbook", cells, "chart", chart?.Id.ToString("N") ?? "", chart?.Title ?? "Save a chart first", cells, cells.Length > 0);
            }
            if (app == "data") return null;
            if (app == "boards" && NativeAppContentRegistry.CurrentBoardPage(session, tab.Id, tab.ProfileId) is { } board)
                return new("boards", "Boards", board.Document, tab.Title, "current", "board", "",
                    "page", board.Page, "Current page", board.Text, board.Text.Length > 0);
            if (app == "present" && session is IBrowseNativeAppContentSession { IsPublicationCurrent: true } slides &&
                slides.OriginalNativeView is Haven.Desktop.Views.Pages.Present.PresentPage present)
                return present.CaptureActiveSlide();
            if (app == "write" && session is IBrowseNativeAppContentSession { IsPublicationCurrent: true } writeSession &&
                writeSession.OriginalNativeView is Haven.Desktop.Views.Pages.Write.WritePage writePage &&
                (writePage.Route.Document ?? writePage.Document) is { } doc)
            {
                var content = string.Join("\n\n", doc.Sections
                    .SelectMany(section => section.Pages)
                    .SelectMany(page => page.Blocks)
                    .Select(block => block.PlainText)
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
                var selectedText = writePage.Route.SelectedText ?? string.Empty;
                var hasSelection = !string.IsNullOrWhiteSpace(selectedText);
                var revision = $"v{Math.Max(1, doc.Version)}";
                var blockId = writePage.Route.SelectedBlockId?.ToString("N") ?? "document";
                return new(
                    "write",
                    "Write",
                    doc.Id.ToString("N"),
                    string.IsNullOrWhiteSpace(doc.Title) ? "Untitled document" : doc.Title,
                    revision,
                    "rich-text",
                    content,
                    hasSelection ? "text" : "document",
                    hasSelection ? $"sel-{blockId}" : $"doc-{doc.Id:N}",
                    hasSelection ? "Selected text" : "Whole document",
                    selectedText,
                    true);
            }

            // When Write is open on its Start screen without an active document, do not fabricate
            // a placeholder "Write · Write | current | Current view" snapshot (UI-066).
            if (app == "write") return null;

            var docId = tab.Address.ResourceSegments.Count > 0
                ? string.Join("-", tab.Address.ResourceSegments)
                : $"{app}-{tab.Id:N}";
            var title = string.IsNullOrWhiteSpace(tab.Title) ? $"{appLabel} document" : tab.Title;
            return new(
                app,
                appLabel,
                docId,
                title,
                "current",
                app,
                string.Empty,
                "view",
                $"view-{docId}",
                "Current view",
                string.Empty,
                false);
        }

        // Keep the registered 9UI icon vocabulary and the two packaged image
        // owners together for every desktop Browse scene.
        internal static void RegisterBrowseImages(CuiControlRegistry controlRegistry) =>
            NineToOne.Web.BrowserCanonicalIcons.Register(controlRegistry, (source, target) =>
                source == HavenTabLogo && HomeAppBrandingIcons.PackagedBitmap.TryResolve(source, out var logo)
                    ? logo : HomeAppBrandingIcons.Resolve(source, target) ?? HavenPackagedSvgResolver.Resolve(source, target));

        private const string HavenTabLogo = "avares://HavenOS.Apps.Browse.NativeUI/Assets/9to1-logo.png";
        private const string LocationIcons = "avares://HavenOS.Apps.Browse.NativeUI/Assets/chrome-";

        private static string? TabIconSource(AppContentAddress address)
        {
            if (address is { Namespace: AppContentNamespace.Browse, Authority: "home", ResourceSegments: [] or ["explore"] })
                return "icon:compass";
            if (address is { Namespace: AppContentNamespace.Browse, Authority: "home", ResourceSegments: ["models"] })
                return "icon:cpu";
            if (address.Namespace == AppContentNamespace.Browse)
                return LocationIcons + (address.Authority switch
                {
                    "newtab" or "private-newtab" => "newtab",
                    "bookmarks" => "bookmark",
                    "history" => "clock",
                    "downloads" => "download",
                    "settings" => "settings",
                    _ => address.ResourceSegments.FirstOrDefault() switch
                    {
                        "settings" => "settings", "library" => "library", "models" => "layers",
                        "dashboard" => "dashboard", "assistants" => "assistant",
                        "explore" => "home", "briefing" => "page", _ => "apps"
                    }
                }) + ".svg";
            if (address.Namespace != AppContentNamespace.NativeApp) return null;
            if (address.Authority == "mesh") return "icon:devices-network";
            var mode = BuiltInModeSeed.Modes.FirstOrDefault(item => item.Key == address.Authority);
            return mode is null ? null : HomeAppBrandingIcons.SourceFor(mode.IconKey, mode.Id, mode.Source);
        }

        /// <summary>
        /// First-run gate. A fresh profile (or one with structured damaged/unavailable completion)
        /// must complete or recover the authored onboarding flow before Home/Browse is published.
        /// Returning completed profiles bypass directly. The durable read runs off the UI thread;
        /// all loader/control/Content work is marshaled back onto the UI thread. The loader is owned
        /// by this host before any callback/await, action admission is closed on retirement, and the
        /// same actual origin/disposal task pipeline is joined from outside dispatch (the host
        /// shutdown awaits it via <see cref="_sources"/>). No Home is published for a damaged or
        /// failed state.
        /// </summary>
        private async Task RunFirstRunOnboardingGateAsync(string profileId, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            var onboarding = _services.GetRequiredService<HomeOnboardingService>();

            // Genuine durable I/O reads off the UI thread; marshal back before touching controls.
            var read = await onboarding.ReadCompletionAsync(profileId, token).ConfigureAwait(false);
            if (read.IsCompleted) return; // healthy returning profile bypasses.
            token.ThrowIfCancellationRequested();

            // Marshal the ENTIRE mount + wait + retirement onto the UI thread and await the SAME
            // mount+retirement task (never a void/async-void/two-level-yield surrogate). Passing the
            // method group directly makes InvokeAsync's returned task represent the full mount,
            // including the loader drain, so the gate cannot publish Home before real retirement.
            await Dispatcher.UIThread.InvokeAsync(() => MountOnboardingUiAsync(onboarding, read, token));
        }

        /// <summary>Mounts the authored onboarding CUI on the UI thread and awaits durable completion
        /// (or cancellation). Structured damaged/unavailable reads project a recovery page; bytes are
        /// preserved, never auto-completed and never published as fresh/complete. It uses the SAME
        /// thin production helper (<see cref="FirstRunOnboardingFlow.Mount"/>) as the normal Desktop
        /// owning tests, and retains+awaits the SAME real drain before returning.</summary>
        private async Task MountOnboardingUiAsync(HomeOnboardingService onboarding,
            HomeOnboardingCompletionRead read, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess(); DemandCurrent();

            var recovery = read.State switch
            {
                HomeOnboardingReadState.Corrupt or HomeOnboardingReadState.IncompatibleSchema
                    or HomeOnboardingReadState.Conflict or HomeOnboardingReadState.Unavailable =>
                    new HomeOnboardingRecoveryInfo(read.Code ?? "DamagedState",
                        read.Message ?? "The local onboarding state could not be read safely."),
                _ => null,
            };

            var actor = _actor ?? throw new InvalidOperationException("The current Home profile is unavailable.");
            var session = FirstRunOnboardingFlow.Mount(onboarding, actor.ProfileId, recovery,
                onQuit: () => Dispatcher.UIThread.Post(RequestRetirement));

            // Retain ownership IMMEDIATELY after acquisition, before any fallible operation (the
            // startup-loader dispose below or any fault in DemandCurrent/registration). If retention
            // fails, retire the freshly mounted session so it is never leaked, then propagate.
            Task run;
            try
            {
                lock (_gate)
                {
                    DemandCurrent();
                    run = RunSessionToPublicationAsync(session, token);
                    _sources.Add(run);
                }
            }
            catch
            {
                try { await session.RetireAsync(); }
                catch { /* best-effort cleanup; the original fault propagates */ }
                throw;
            }

            // Unconditional cleanup after retirement: the run task itself retires the session in its
            // own finally and propagates wait/cleanup faults. The startup-loader dispose must not
            // abort the run (which would abandon the already-mounted session); its faults are
            // retained and aggregated with the run's.
            var failures = new List<Exception>();
            try
            {
                try { ReleaseStartupHarness(restoreWindowCaption: true); }
                catch (Exception exception) { failures.Add(exception); }
                try { await run; }
                catch (Exception exception) { failures.Add(exception); }
            }
            finally
            {
                if (!run.IsCompleted)
                {
                    try { await run; }
                    catch (Exception exception) { failures.Add(exception); }
                }
            }
            if (failures.Count > 0)
            {
                if (failures.Count == 1)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
                throw new AggregateException("Onboarding mount/cleanup failed.", failures);
            }
        }

        /// <summary>Runs a mounted onboarding session to durable completion (or cancellation) and
        /// retires it via the helper's real drain. Content is published only on genuine completion;
        /// cleanup runs unconditionally even after retirement (no DemandCurrent gate) and every
        /// wait/cleanup fault is retained and propagated, never swallowed.</summary>
        private async Task RunSessionToPublicationAsync(FirstRunOnboardingSession session, CancellationToken token)
        {
            var root = session.Root;
            Content = root;
            var completed = false;
            var failures = new List<Exception>();
            try
            {
                // Stay on the UI thread through the wait and retirement: ConfigureAwait(default)
                // re-captures the UI SynchronizationContext, so dispose/drain/Content below never
                // run off-UI.
                var wait = session.CompletionTask.WaitAsync(token);
                try { await wait; completed = true; }
                catch (Exception exception)
                {
                    // FULL raw-source custody at the publication boundary: a FAULTED wait retains its
                    // entire original cause group (wait.Exception), never just the first exception surfaced
                    // by await — so a sibling IOException next to an owner OCE is never lost, and a sole
                    // faulted owner OCE remains a genuine fault (never a TaskCanceled, never clean). Only a
                    // genuinely CANCELED raw wait plus pure owner-token accepted-retirement qualification is
                    // benign here.
                    ObserveWaitFailure(failures, wait, exception, token,
                        _startupRetirement || _closed || OriginalClose is not null);
                }
            }
            finally
            {
                try { await session.RetireAsync(); }
                catch (Exception exception) { failures.Add(exception); }
                if (!completed && ReferenceEquals(Content, root)) Content = null;
            }
            if (failures.Count > 0)
            {
                if (failures.Count == 1)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
                throw new AggregateException("Onboarding mount/cleanup failed.", failures);
            }

            // The retired first-run scene no longer renders. Keep real
            // startup feedback and the window controls until Browse mounts.
            if (completed && IsCurrent && !token.IsCancellationRequested && ReferenceEquals(Content, root))
            {
                Content = null;
                ShowStartupLoading();
                PublishStartupStage("Preparing your workspace…");
            }
        }

        /// <summary>True ONLY for a genuinely CANCELED raw wait observation (raw-task status, not type/type)
        /// caused by a PURE owner-token cancellation while the host is actually in (or past) its own
        /// cooperative retirement. This is the sole benign cooperative-stop qualification at the onboarding
        /// wait boundary. A FAULTED wait (underlying session fault carrying even the same owner-token OCE),
        /// foreign/mixed cancellation and any independent cleanup/retirement fault never qualify and stay
        /// genuine retained failures. Awaiting a faulted same-token OCE through an async wrapper can present
        /// the INTERMEDIATE task as canceled, so production passes the RAW wait task captured before await.</summary>
        internal static bool IsBenignCooperativeWaitCancellation(Task wait, CancellationToken token, Exception failure, bool retiring)
        {
            if (!wait.IsCanceled || !retiring || !token.IsCancellationRequested) return false;
            return IsOwnerTokenCancellation(token, failure);
        }

        /// <summary>Captures a wait-observation failure with FULL raw-source custody at the onboarding
        /// publication boundary. A FAULTED raw wait retains its ENTIRE original cause group
        /// (<see cref="Task.Exception"/>), never just the first exception surfaced by await, and is NEVER
        /// normalized — even for a same-token OCE or an all-owner-OCE aggregate. Only a genuinely CANCELED
        /// raw wait (<see cref="Task.IsCanceled"/>) that additionally satisfies the pure owner-token
        /// accepted-retirement qualification is benign and contributes no failure.</summary>
        internal static void ObserveWaitFailure(IList<Exception> failures, Task wait, Exception surfaced,
            CancellationToken token, bool retiring)
        {
            if (wait.IsFaulted)
            {
                failures.Add(wait.Exception ?? surfaced);
                return;
            }
            if (!IsBenignCooperativeWaitCancellation(wait, token, surfaced, retiring))
                failures.Add(surfaced);
        }

        /// <summary>True when the host is committed to (or past) its own cooperative retirement AND the
        /// effective startup token is canceled. Used at the startup checkpoints to STOP progress before late
        /// Home/publication via a benign control-flow return (never by erasing a genuine faulted source).</summary>
        private bool IsAcceptedStartupRetirement(CancellationToken token)
            => (_startupRetirement || _closed || OriginalClose is not null) && token.IsCancellationRequested;

        /// <summary>Compiled Canvas/Boards entry after the SAME Home/onboarding/workspace startup.
        /// Selection is not authority; the existing Browse registration and owning app admit it.</summary>
        internal Task? TryAcquireInitialUnifiedProductRoute(OriginalUnifiedProduct product, CancellationToken token)
        {
            // Boards routes to its own native app surface, like Canvas and Present. The old
            // "browse://home/library/boards" override landed every Boards open on the Home
            // Files Library filter view — the confusing Library splash the owner reported —
            // so the compiled product route wins now. Home's genuine Library list still
            // opens saved boards through its own prepared board links.
            var route = OriginalUnifiedProductRoute(product);
            Dispatcher.UIThread.VerifyAccess(); DemandExternalOriginalRetirementJoin();
            lock (_gate)
            {
                if (_startupRetirement || _closed || OriginalClose is not null) return null;
                if (_initialization is not { IsCompletedSuccessfully: true } || _chrome is not { } chrome || _workspace is not { IsReady: true })
                    throw new InvalidOperationException("The actual unified workspace must complete startup before native product navigation.");
                return RunObservation(async ledger =>
                {
                    var dispatch = ledger.Invoke(() => Dispatcher.UIThread.InvokeAsync<Task>(() =>
                    {
                        DemandCurrent(); token.ThrowIfCancellationRequested();
                        return ledger.Invoke(() => chrome.NavigateAsync(route, token));
                    }).GetTask());
                    var original = await ledger.AwaitAsync(dispatch).ConfigureAwait(false);
                    await ledger.AwaitAsync(original).ConfigureAwait(false);
                    // Navigation settlement cannot certify a host that retired while it was awaited.
                    // Re-enter the same finite physical owner before startup consumes this result.
                    return ledger.Invoke(() =>
                    {
                        DemandCurrent(); token.ThrowIfCancellationRequested();
                        return true;
                    });
                });
            }
        }

        private NewDashboardPage CreateDashboard()
        {
            Dispatcher.UIThread.VerifyAccess(); DemandCurrent();
            var actor = _actor ?? throw new UnauthorizedAccessException("The original Home profile is unavailable.");
            var page = new NewDashboardPage(_services.GetRequiredService<HavenEventBus>(),
                _services.GetRequiredService<IModeRegistry>(), _services.GetRequiredService<IModeUsageRepository>(),
                _services.GetRequiredService<IPinRepository>(), _services.GetRequiredService<IConversationRepository>(),
                _services.GetRequiredService<IVersionedSettingsStore>(), _services.GetRequiredService<IDashboardRepository>(),
                _services.GetRequiredService<IDashboardLayoutRepository>(), _services.GetServices<IDashboardTileProvider>(),
                _homeTheme?.Context);
            if (_services.GetService<IProviderModelClient>() is { } routedModels &&
                _services.GetService<HomeModelSelectionSource>() is { } selection)
                page.EnableDashboardAssistant(new DashboardEditPlanner(routedModels, selection));
            page.BindHostedWidgetActions(token =>
            {
                DemandCurrent();
                if (_workspace is not { } workspace ||
                    workspace.IsActionAvailable("9to1.Browse.NewPrivateTab") != true) return Task.FromResult(false);
                return OpenPrivateAsync();
                async Task<bool> OpenPrivateAsync()
                {
                    await workspace.DispatchAsync("9to1.Browse.NewPrivateTab", null, token);
                    return true;
                }
            });
            page.EnableDeviceModelRecommendations(new HomeDashboardModelSource(new Haven.Infrastructure.LocalModelHardwareProbe(),
                _services.GetRequiredService<IHuggingFaceModelService>(), async token => await ObserveActorAsync(token),
                () => !_services.GetRequiredService<IPrivacyPreferenceStore>().Current.LocalOnlyMode));
            page.EnableHomeBriefing(_services.GetService<IPlannerRepository>(), _services.GetService<IContainerRepository>());
            page.ConfigureHomeBriefingTaskLinks(async token =>
            {
                if (await ObserveActorAsync(token) != actor)
                    throw new UnauthorizedAccessException("The original Home profile changed.");
                var ready = await CheckAsync(token);
                if (ready.State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException(ready.Message);
                var planId = BuiltInModeSeed.Modes.Single(mode => mode.Key == "plan").Id;
                var plan = await _services.GetRequiredService<IModeRegistry>().GetModeByIdAsync(planId, token);
                if (await ObserveActorAsync(token) != actor)
                    throw new UnauthorizedAccessException("The original Home profile changed.");
                return plan is { Key: "plan", IsEnabled: true };
            });
            page.ConfigureHomeBriefingAttention(new HomeDashboardAttentionSource(
                _home.Permissions, _home.Profiles, actor, ReviewDashboardAttentionAsync));
            return page;
        }

        private IReadOnlyList<ExploreSuggestion> SidebarLocations(BrowseAppContentRequest request, bool bookmarks)
        {
            if (!IsCurrent || _chrome is not { } chrome || request.Privacy != BrowserTabPrivacy.Standard ||
                request.ProfileId != _actor?.ProfileId || chrome.State.SelectedTabId != request.TabId ||
                chrome.State.SelectedTab.ProfileId != request.ProfileId) return [];
            var snapshot = chrome.State;
            var items = new List<ExploreSuggestion>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (bookmarks)
            {
                foreach (var saved in snapshot.Bookmarks.OrderByDescending(entry => entry.CreatedAt))
                {
                    if (!AppContentAddress.TryParse(saved.Address, out var address) || address is null) continue;
                    if (address.IsWeb)
                    {
                        if (saved.AppProfileId is not null || !HomeSidebarItem.WebAddress(saved.Address, out _)) continue;
                    }
                    else if (address.Namespace != AppContentNamespace.NativeApp || saved.AppProfileId != request.ProfileId ||
                        address.ResourceSegments.Count == 0) continue;
                    if (!seen.Add(address.Value)) continue;
                    items.Add(new(saved.Title, address.IsWeb ? "icon:globe" : "icon:file", address));
                }
            }
            else
            {
                items.AddRange(OpenAppLocations(chrome, request.ProfileId, HomeSidebarLayout.Limit));
                foreach (var tab in snapshot.Tabs.Reverse())
                {
                    if (tab.ProfileId != request.ProfileId || tab.Privacy != BrowserTabPrivacy.Standard ||
                        !tab.Address.IsWeb || tab.IsLoading || tab.RestoreGuidance is not null ||
                        !HomeSidebarItem.WebAddress(tab.Address.Value, out _) || !seen.Add(tab.Address.Value))
                        continue;
                    items.Add(new(tab.Title, "icon:globe", tab.Address));
                }
            }
            return items;
        }

        private IReadOnlyList<ExploreSuggestion> OpenAppLocations(BrowseChrome chrome, string profileId, int count)
        {
            var items = new List<ExploreSuggestion>();
            foreach (var tab in chrome.State.Tabs.Reverse())
            {
                if (tab.Privacy != BrowserTabPrivacy.Standard || tab.ProfileId != profileId ||
                    !tab.CanSaveLocation || tab.Address.Namespace != AppContentNamespace.NativeApp ||
                    tab.Address.ResourceSegments.Count == 0 || items.Any(item => item.Address == tab.Address) ||
                    chrome.ObserveOriginalAppContent(tab.Id) is not { IsPublicationCurrent: true } active ||
                    active.Address != tab.Address) continue;
                items.Add(new(tab.Title, TabIconSource(tab.Address) ?? "icon:file", tab.Address));
                if (items.Count == count) break;
            }
            return items;
        }

        private IReadOnlyList<ExploreSuggestion> ExploreSuggestions(BrowseAppContentRequest request, bool web)
        {
            if (!IsCurrent || _chrome is not { } chrome || request.Privacy != BrowserTabPrivacy.Standard ||
                request.ProfileId != _actor?.ProfileId) return [];
            var snapshot = chrome.State;
            if (snapshot.SelectedTabId != request.TabId || snapshot.SelectedTab.ProfileId != request.ProfileId ||
                !UnifiedHomeContentFactory.IsExploreLocation(snapshot.SelectedTab.Address)) return [];
            var items = new List<ExploreSuggestion>();
            if (web)
            {
                // Stay local. Never request a remote favicon or a suggestion
                // endpoint merely because a new tab became visible.
                var savedSites = snapshot.Bookmarks.Where(entry => entry.AppProfileId is null)
                    .OrderByDescending(entry => entry.CreatedAt).Select(entry => entry.Address);
                var visits = snapshot.History.OrderByDescending(entry => entry.VisitedAt).Select(entry => entry.Address);
                var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var url in savedSites.Concat(visits))
                {
                    if (!AppContentAddress.TryParse(url, out var address) || address?.WebUri is not { } uri ||
                        !string.IsNullOrEmpty(uri.UserInfo) || !BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed ||
                        !hosts.Add(uri.IdnHost)) continue;
                    items.Add(new(uri.IdnHost, "icon:globe", address));
                    if (items.Count == 3) break;
                }
            }
            else return OpenAppLocations(chrome, request.ProfileId, 3);
            return items;
        }

        private async Task<bool> EnsureLayoutStoreAsync(CancellationToken token)
        {
            if (!IsCurrent || _actor is not { } actor || !await ObserveAppearanceAuthorityAsync(token)) return false;
            var store = await _services.GetRequiredService<SpacesOriginalStoreSetupBackend>()
                .EnsureOriginalNewEmptyStoreAsync(token);
            return store.Actor == actor && store.IsOwned && await ObserveAppearanceAuthorityAsync(token);
        }

        private async Task<AppContentAddress> PrepareNewTabChatDraftAsync(BrowseAppContentRequest origin, string prompt,
            CancellationToken token)
        {
            var chrome = _chrome ?? throw new UnauthorizedAccessException("The original New Tab is no longer available.");
            var owner = chrome.ObserveOriginalAppContent(origin.TabId);
            if (origin.Privacy != BrowserTabPrivacy.Standard || origin.Address.Namespace != AppContentNamespace.Browse ||
                !UnifiedHomeContentFactory.IsExploreLocation(origin.Address) || owner is null ||
                !UnifiedHomeContentFactory.IsExploreLocation(owner.Address))
                throw new UnauthorizedAccessException("Open a standard New Tab to prepare a Spaces draft.");

            return await CreateChatDraftAsync(origin, prompt, () =>
                ReferenceEquals(chrome.ObserveOriginalAppContent(origin.TabId), owner) && owner.IsPublicationCurrent, token);
        }

        private async Task<AppContentAddress> CreateChatDraftAsync(BrowseAppContentRequest origin, string prompt,
            Func<bool> originCurrent, CancellationToken token)
        {
            var chrome = _chrome ?? throw new UnauthorizedAccessException("This workspace is no longer open.");
            if (origin.Privacy != BrowserTabPrivacy.Standard || !originCurrent())
                throw new UnauthorizedAccessException("Use a current, standard tab to ask in Spaces.");
            await AdmitHomeAsync(origin, token);
            // The registry seeds the built-in Chat Space on its first read.
            // Ask and New Tab can reach it before Spaces has ever been opened.
            // Give Home the same chance to bind a genuinely new, empty store.
            // Existing stores still require their actual ownership receipt.
            var setup = _services.GetRequiredService<SpacesOriginalStoreSetupBackend>();
            var storage = await setup.EnsureOriginalNewEmptyStoreAsync(token);
            if (storage.Actor != _actor || !storage.IsOwned)
                throw new UnauthorizedAccessException("Review Spaces storage in Settings under Security & Privacy → Permissions before starting a new conversation.");
            await AdmitHomeAsync(origin, token);
            if (!originCurrent()) throw new UnauthorizedAccessException("Return to the original tab before starting a conversation.");
            var registry = _services.GetRequiredService<SpaceRegistry>();
            var chat = await registry.GetAsync(SpaceRegistry.ChatSpaceId, token);
            if (chat is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Chat })
                throw new UnauthorizedAccessException("The built-in Chat Space is unavailable.");

            async Task AdmitDraftAsync(CancellationToken cancellation)
            {
                await AdmitHomeAsync(origin, cancellation).ConfigureAwait(false);
                var current = await registry.ReadExistingAsync(chat.Id, cancellation).ConfigureAwait(false);
                if (current is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Chat } || current.Revision != chat.Revision)
                    throw new UnauthorizedAccessException("The Chat Space changed. Reopen it to try again.");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    DemandCurrent();
                    if (chrome.State.SelectedTabId != origin.TabId || chrome.State.SelectedTab.Address != origin.Address ||
                        !originCurrent())
                        throw new UnauthorizedAccessException("The original tab is no longer selected.");
                });
            }

            var now = DateTimeOffset.UtcNow;
            var conversation = new Conversation(Guid.NewGuid(), HavenMode.Chat, ConversationKind.Chat, "New chat",
                null, null, false, false, now, now, SpaceId: chat.Id);
            var repository = _services.GetRequiredService<IConversationProductionRepository>();
            var draft = await repository.CreateUnsentChatDraftAsync(conversation, prompt, AdmitDraftAsync, token);
            return AppContentAddress.Parse($"9to1://spaces/selected/{chat.Id:D}/chat/{draft.ConversationId:D}");
        }

        private async Task AdmitHomeAsync(BrowseAppContentRequest request, CancellationToken token)
        {
            var actor = await ObserveActorAsync(token).ConfigureAwait(false);
            if (_actor is null || actor != _actor || !StringComparer.Ordinal.Equals(actor.ProfileId, request.ProfileId))
                throw new UnauthorizedAccessException("The Home tab does not belong to the current authenticated profile.");
            var ready = await CheckAsync(token).ConfigureAwait(false);
            if (ready.State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException(ready.Message);
        }

        private async Task<BoardsHomeBoardCreationResult> CreateAndOpenLocalBoardAsync(BrowseAppContentRequest origin,
            ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            if (_localCreatedBoards.TryGetValue(origin.TabId, out var retained))
                return await OpenRetainedLocalBoardAsync(origin, retained, token);
            using var documents = new BoardsLocalDocuments(origin.ProfileId,
                Path.Combine(_services.GetRequiredService<IAppPaths>().DataDirectory, "Boards"),
                cancel => BoardsWorkspaceFolders.ResolveAppDirectoryAsync(_services, "boards", cancel));
            var id = await documents.CreateAsync(bytes, token);
            var notice = documents.PlacedPath is { } placed ? "Saved in " + placed
                : CakeOS.Apps.Boards.App.BoardsWritablePresentation.StorageNoticeFor(documents, id);
            var created = (id, notice);
            _localCreatedBoards[origin.TabId] = created;
            return await OpenRetainedLocalBoardAsync(origin, created, token);
        }

        private readonly Dictionary<Guid, (Guid Id, string Notice)> _localCreatedBoards = [];
        private async Task<BoardsHomeBoardCreationResult> OpenRetainedLocalBoardAsync(BrowseAppContentRequest origin,
            (Guid Id, string Notice) created, CancellationToken token)
        {
            try
            {
                await OpenLocalBoardAsync(origin, created.Id, token);
                _localCreatedBoards.Remove(origin.TabId);
                return new(BoardsHomeBoardCreationOutcome.Opened, "LocalBoardOpened", created.Notice);
            }
            catch (Exception error)
            {
                return new(BoardsHomeBoardCreationOutcome.CreatedOpenFailed, "LocalDraftRetained",
                    "The draft is saved locally. Retry opening it. " + error.Message.Split('\n')[0]);
            }
        }

        private async Task OpenLocalBoardAsync(BrowseAppContentRequest origin, Guid documentId, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess(); DemandCurrent(); token.ThrowIfCancellationRequested();
            var current = _chrome?.ObserveOriginalAppContent(origin.TabId);
            if (origin.Privacy != BrowserTabPrivacy.Standard || origin.ProfileId != _actor?.ProfileId ||
                current is not IBrowseNativeAppContentSession { IsPublicationCurrent: true })
                throw new UnauthorizedAccessException("Open the local board from its current profile-owned tab.");
            using var documents = new BoardsLocalDocuments(origin.ProfileId,
                Path.Combine(_services.GetRequiredService<IAppPaths>().DataDirectory, "Boards"),
                cancel => BoardsWorkspaceFolders.ResolveAppDirectoryAsync(_services, "boards", cancel));
            var localRead = documents.Store.LoadDocumentAtPathAsync(documents.PathFor(documentId), token);
            _ = Track(localRead);
            var document = await localRead;
            if (document?.DocumentId != documentId) throw new InvalidDataException("This local board is unavailable in the current profile.");
            var address = BoardsBrowseAppContentAddress.ForLocalDocument(documentId);
            var priorTabs = _chrome!.State.Tabs.Select(tab => tab.Id).ToHashSet();
            if (_workspace is null || !_workspace.TryQueueNavigationOriginal(
                new(origin.TabId, address, OpenInNewTab: true), localRead, out var navigation) || navigation is null)
            {
                NotifyWorkspace("Board saved", "Wait for the current tab to finish opening, then open the saved board.", origin.TabId);
                return;
            }
            _ = Track(navigation);
            await navigation;
            DemandCurrent();
            if (!PublishedNewBoard(priorTabs, origin.ProfileId, address))
                throw new InvalidOperationException("The requested local board could not be opened.");
        }

        private bool PublishedNewBoard(HashSet<Guid> priorTabs, string profileId, AppContentAddress address) =>
            _chrome!.State.Tabs.Count(tab => !priorTabs.Contains(tab.Id) &&
                NativeAppContentRegistry.PublishedWritableBoard(_chrome.ObserveOriginalAppContent(tab.Id),
                    tab.Id, profileId, address)) == 1;

        private readonly Dictionary<Guid, BoardCreationState> _boardCreations = [];
        private readonly List<BoardCreationState> _retainedBoardCreations = [];
        private sealed class BoardCreationState
        {
            internal HomeLibraryDestinationPage? Page;
            internal NativeHomeFilesLibrarySource? Source;
            internal HavenOS.Files.NativeHost.FilesNativeBrowserService.BoardDocumentCreateOwner? Creator;
            internal NativeHomeFilesLibrarySource.NativeHomeFilesBoardCreateResult? Result;
            internal Task<BoardsHomeBoardCreationResult>? Driver;
            internal Task? OriginalSource, Navigation;
            internal bool CreateDispatched, Opened;
            /// <summary>The Files boards folder for this create, once provisioned; null when the store
            /// cannot be reached, which is what routes creation to the recoverable draft instead.</summary>
            internal string? BoardsFolder;
            internal Exception? UnknownFailure;
            internal string? DisplayName;
        }
        private Task<BoardsHomeBoardCreationResult> CreateAndOpenBoardAsync(BrowseAppContentRequest origin,
            BoardsHomeBoardCreationRequest request, CancellationToken token)
        {
            var creating = request.Operation == BoardsHomeBoardCreationOperation.Create;
            var issuedOrigin = origin; // only this original registered request can revalidate the current Board owner
            var isBoards = origin.Address.Namespace == AppContentNamespace.NativeApp && origin.Address.Authority == "boards";
            var isBoardsLibrary = origin.Address.Namespace == AppContentNamespace.Browse && origin.Address.Authority == "home" &&
                origin.Address.ResourceSegments.SequenceEqual(new[] { "library", "boards" }, StringComparer.Ordinal);
            // A new action that is refused here has never acquired a destination or crossed the Files
            // create claim. Return its known no-create outcome; do not quarantine it as unknown.
            Task<BoardsHomeBoardCreationResult> RefuseOrigin()
            {
                const string message = "Create a board only from its actual current standard Home tab.";
                if (!creating) throw new UnauthorizedAccessException(message); // retained recovery remains retained
                return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                    "OriginalBoardCreateOriginChanged", message));
            }
            try { Dispatcher.UIThread.VerifyAccess(); DemandCurrent(); }
            catch (Exception failure) when (creating && failure is InvalidOperationException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Board create refused before admission: {0}", failure.Message);
                return RefuseOrigin();
            }
            if (creating && token.IsCancellationRequested)
                return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate,
                    "BoardCreateCancelled", "No Board was created."));
            if ((!isBoards && !isBoardsLibrary) || origin.Privacy != BrowserTabPrivacy.Standard || origin.ProfileId != _actor?.ProfileId)
                return RefuseOrigin();
            if (_chrome is null || !_chrome.TryObserveOriginalAppContent(origin.TabId, out var current) ||
                current is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } admittedOrigin) return RefuseOrigin();
            if (isBoards)
            {
                // Registry proves the issued request object is the exact current registered writable
                // Board owner. It returns only that owner's current lease-backed canonical address,
                // so stripping a prepared token/advancing a committed revision is not an authority change.
                var canonical = NativeAppContentRegistry.CaptureOriginalBoardCreationAddress(admittedOrigin, origin);
                if (canonical is null) return RefuseOrigin();
                origin = origin with { Address = canonical };
            }
            // Preserve the existing exact checks for the current canonical Board or Home Library.
            if (admittedOrigin.Address != origin.Address) return RefuseOrigin();
            bool OriginStillCurrent() => IsCurrent && _chrome is not null &&
                _chrome.TryObserveOriginalAppContent(origin.TabId, out var observed) && ReferenceEquals(observed, admittedOrigin) &&
                admittedOrigin.IsPublicationCurrent && admittedOrigin.Address == origin.Address && origin.ProfileId == _actor?.ProfileId;
            // Owner model, corrected 29 October: automatic provisioning of Documents/9to1 removes the
            // Files *connect* requirement, but it does NOT cancel destination selection when creating a
            // board. Create still presents the destination surface hosted in the Boards window, the owner
            // chooses the folder and clicks Create, and the board is saved into that folder. Provisioning
            // runs first so that surface always has a real workspace to browse without any setup step.
            // A retry has no draft. It can only resume its saved local ID or its
            // original Files settlement, even if Files is now unavailable.
            if (_localCreatedBoards.TryGetValue(origin.TabId, out var retainedLocal))
                return request.Operation == BoardsHomeBoardCreationOperation.RetryOpenExisting
                    ? OpenRetainedLocalBoardAsync(origin, retainedLocal, token)
                    : Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CreatedOpenFailed,
                        "LocalDraftRetained", "Retry opening the saved board first."));
            if (creating && request.ValidatedDraft.IsEmpty)
                return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                    "BoardDraftRequired", "This board could not be created. Try again."));
            lock (_gate)
            {
                _boardCreations.TryGetValue(origin.TabId, out var state);
                if (state?.Driver is { IsCompleted: false })
                    return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.OperationInProgress,
                        "BoardCreateOperationInProgress", "A Board operation is already in progress."));
                if (!creating && state is null)
                    return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                        "NoRetainedBoardCreate", "There is no board operation to resume."));
                if (!creating && state is { Opened: true }) return Task.FromResult(OpenedBoard(state));
                if (creating && state is { CreateDispatched: true, Opened: false } &&
                    state.Result?.State != FilesOriginalBoardDocumentCreateSettlementState.NotCreated)
                    return Task.FromResult(DescribeBoardCreation(state, "RetainedCreateRequiresRecovery",
                        "Finish opening the previous board first."));
                // Every new create gets a new picker/source. Old sources remain retained
                // because an opened document still borrows its exact read/write lease.
                if (state is null || creating)
                {
                    if (_retainedBoardCreations.Count >= 64)
                        return Task.FromResult(new BoardsHomeBoardCreationResult(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                            "BoardCreateSourceLimit", "Close this Home window before creating more Boards."));
                    state = new(); _boardCreations[origin.TabId] = state; _retainedBoardCreations.Add(state);
                }
                var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var actual = Run(); state.Driver = actual; _sources.Add(actual); begin.SetResult(); return actual;
                async Task<BoardsHomeBoardCreationResult> Run()
                {
                    await begin.Task;
                    if (creating && token.IsCancellationRequested)
                        return new(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate, "BoardCreateCancelled", "No Board was created.");
                    if (!OriginStillCurrent()) return await RefuseOrigin();
                    if (isBoards)
                    {
                        bool admitted;
                        try { admitted = await NativeAppContentRegistry.DemandOriginalBoardCreationAddressAsync(
                            admittedOrigin, issuedOrigin, origin.Address, token); }
                        catch (Exception failure) when (creating && failure is IOException or InvalidOperationException or UnauthorizedAccessException)
                        {
                            state.UnknownFailure = failure;
                            return await RefuseOrigin();
                        }
                        if (creating && token.IsCancellationRequested)
                            return new(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate, "BoardCreateCancelled", "No Board was created.");
                        if (!admitted) return await RefuseOrigin();
                    }
                    if (!OriginStillCurrent()) return await RefuseOrigin();
                    if (BoardsCreateRouting.OffersDestinationSelection(request.Operation, BoardsDestinationSelectionAvailable()))
                    {
                        // This is workspace provisioning, before a Board create is dispatched. A known
                        // cancellation/refusal here must not create a phantom uncertain Board receipt.
                        try { state.BoardsFolder = await BoardsWorkspaceFolders.ResolveAppDirectoryAsync(_services, "boards", token); }
                        catch (OperationCanceledException) when (creating && token.IsCancellationRequested)
                        { return new(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate, "BoardCreateCancelled", "No Board was created."); }
                        catch (Exception failure) when (creating && failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            state.UnknownFailure = failure;
                            return new(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit, "BoardDestinationUnavailable",
                                "The Board destination could not be opened. No Board was created.");
                        }
                    }
                    if (!OriginStillCurrent()) return await RefuseOrigin();
                    if (Haven.Desktop.Services.BoardsCreateRouting.FallsBackToRecoverableDraft(request.Operation, state.BoardsFolder))
                    {
                        // No reachable boards folder: the board is still created, as a recoverable draft
                        // that Boards also places in the default workspace folder when it can. Creation is
                        // never gated on Files setup, and the surface states where the board really is.
                        return await CreateAndOpenLocalBoardAsync(origin, request.ValidatedDraft, token);
                    }
                    return await CreateAndOpenBoardCoreAsync(origin, request, state, admittedOrigin, token);
                }
            }
        }
        /// <summary>Whether destination selection can be offered at all right now. It stays off only for a
        /// profile with no reachable Files workspace service; an unconfigured workspace is provisioned on
        /// demand instead of asking the owner to connect anything.</summary>
        private bool BoardsDestinationSelectionAvailable() =>
            _services.GetService<HavenOS.Files.NativeHost.NativeFilesWorkspaceAuthority>() is not null &&
            _services.GetService<HavenOS.Files.NativeHost.NativeFilesWorkspaceService>() is not null;

        private async Task<BoardsHomeBoardCreationResult> CreateAndOpenBoardCoreAsync(BrowseAppContentRequest origin,
            BoardsHomeBoardCreationRequest request, BoardCreationState state, IBrowseAppContentSession admittedOrigin,
            CancellationToken token)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _appLifetime, _windowLifetime);
            var caller = lifetime.Token;
            try
            {
                if (request.Operation == BoardsHomeBoardCreationOperation.Create)
                {
                    state.Source ??= CreateBoardCreationSource(origin, state);
                    var theme = _homeTheme ?? throw new InvalidOperationException("The actual Home theme owner is absent.");
                    state.Page ??= state.Source.CreateBoardFolderPickerPage(token => AdmitHomeAsync(origin, token), theme.Context);
                    var originalSession = _chrome?.ObserveOriginalAppContent(origin.TabId);
                    if (originalSession is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } native ||
                        !ReferenceEquals(originalSession, admittedOrigin) || originalSession.Address != origin.Address)
                        throw new UnauthorizedAccessException("The originating tab no longer owns Board creation.");
                    // Bind the stable container before transient admission; never reparent an
                    // already mounted app view or replace its OriginalNativeView identity.
                    // Native apps are registered sessions. Their published view is the
                    // inner app’s own stable presentation, not the registry wrapper.
                    var originalView = native.OriginalNativeView;
                    var presentation = (originalSession as IOriginalTabTransientPresentationOwner)?.TransientPresentation
                        ?? originalView as OriginalTabTransientPresentation
                        ?? throw new InvalidOperationException("The Boards folder picker is unavailable in this tab.");
                    var folder = await presentation.PresentAsync(state.Page, async selectionToken =>
                    {
                        state.Page.SetFilesSetupContinuation(setupToken => OpenBoardFilesSetupAsync(origin, originalSession, state.Page, selectionToken, setupToken));
                        await state.Page.ActivateAsync(selectionToken);
                        return await state.Page.FolderSelection.WaitAsync(selectionToken);
                    }, caller);
                    if (folder is null) return new(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate, "BoardCreateCancelled", "No Board was created.");
                    state.DisplayName = state.Page.SelectedBoardCreateDisplayName
                        ?? throw new InvalidOperationException("The original Board picker did not retain its accepted file name.");
                    caller.ThrowIfCancellationRequested();
                    // A destination decision cannot outlive its exact original tab/source, even when a
                    // replacement tab coincidentally publishes the same canonical address.
                    if (!ReferenceEquals(_chrome?.ObserveOriginalAppContent(origin.TabId), admittedOrigin) ||
                        !admittedOrigin.IsPublicationCurrent || admittedOrigin.Address != origin.Address ||
                        origin.ProfileId != _actor?.ProfileId)
                        throw new UnauthorizedAccessException("The originating Board tab changed before creation.");
                    var namedDraft = BoardsViewModel.NameNewBoardDraft(request.ValidatedDraft, state.DisplayName);
                    state.CreateDispatched = true;
                    try
                    {
                        var original = state.Source.CreateInSelectedFolderAsync(folder, state.DisplayName, namedDraft, caller);
                        state.OriginalSource = original; _ = Track(original);
                        state.Result = await original;
                    }
                    catch (UnauthorizedAccessException declinedBeforeClaim)
                    {
                        // This source boundary refuses review/row/actor BEFORE issuing a
                        // Files create claim. Post-claim failures carry retained settlement.
                        state.CreateDispatched = false; state.UnknownFailure = declinedBeforeClaim;
                        return new(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                            "BoardCreateReviewRefused", "This Board was not created. Try again.");
                    }
                }
                else
                {
                    if (state.Source is null || !state.CreateDispatched)
                        return new(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit, "NoRetainedBoardCreate", "There is no Board operation to resume.");
                    if (request.Operation == BoardsHomeBoardCreationOperation.RetrySettlement)
                    {
                        if (state.Result is not { State: FilesOriginalBoardDocumentCreateSettlementState.HomeAuditPending, SettlementAttempt: { } attempt })
                            return DescribeBoardCreation(state, "PendingOriginalSettlementRequired", "Retry settlement only for the retained pending Home audit.");
                        var retry = state.Source.RetryCreateSettlementAndPrepareAsync(attempt, caller);
                        state.OriginalSource = retry; _ = Track(retry); state.Result = await retry;
                    }
                    else if (request.Operation == BoardsHomeBoardCreationOperation.InspectOutcome)
                    {
                        if (state.Result is not { State: FilesOriginalBoardDocumentCreateSettlementState.OutcomeUnknown, SettlementAttempt: { } attempt })
                            return DescribeBoardCreation(state, "UnknownOriginalOutcomeRequired", "Inspect only the retained unknown create outcome.");
                        var inspect = state.Source.ObserveCreateSettlementAsync(attempt, caller);
                        state.OriginalSource = inspect; _ = Track(inspect); state.Result = await inspect;
                        return DescribeBoardCreation(state, "RecordedCreateObserved", "The recorded create was inspected. Open it separately through the current Files read review.");
                    }
                    else if (request.Operation is BoardsHomeBoardCreationOperation.RetryOpenExisting or BoardsHomeBoardCreationOperation.OpenRecordedExisting)
                    {
                        var allowed = request.Operation == BoardsHomeBoardCreationOperation.RetryOpenExisting
                            ? state.Result?.State is FilesOriginalBoardDocumentCreateSettlementState.Committed or FilesOriginalBoardDocumentCreateSettlementState.CommittedWithCleanupIssues
                            : state.Result?.State == FilesOriginalBoardDocumentCreateSettlementState.CommittedWithUncertainAudit;
                        if (!allowed || state.Result?.Receipt is not { } receipt)
                            return DescribeBoardCreation(state, "RecordedBoardSettlementRequired", "Complete the original audit or inspect its unknown outcome before opening the exact recorded board.");
                        var prepare = state.Source.PrepareCreatedBoardOpenAsync(receipt, caller);
                        state.OriginalSource = prepare; _ = Track(prepare);
                        var prepared = await prepare;
                        state.Result = state.Result with { PreparedAddress = prepared };
                    }
                    else throw new ArgumentOutOfRangeException(nameof(request.Operation));
                }
                if (state.Result?.PreparedAddress is not { } address)
                    return DescribeBoardCreation(state, "CreatedBoardNotOpened", "The retained board needs settlement or fresh Files read preparation before opening.");
                // Creation and its Home audit have independently settled. Never wait
                // on this encompassing UI action to permit its own navigation.
                var settlement = state.OriginalSource ?? throw new InvalidOperationException("The original Files preparation source is absent.");
                await settlement;
                DemandCurrent(); caller.ThrowIfCancellationRequested();
                var receiptToOpen = state.Result.Receipt ?? throw new InvalidDataException("The prepared Board address has no exact original Files receipt.");
                var selectedAddress = BoardsBrowseAppContentAddress.Parse(address);
                if (!selectedAddress.Writable || selectedAddress.StoreId != receiptToOpen.FilesStoreId || selectedAddress.ParentFolderId != receiptToOpen.ParentFolderId ||
                    selectedAddress.FileId != receiptToOpen.FileId || selectedAddress.RevisionId != receiptToOpen.FilesCasRevisionId)
                    throw new UnauthorizedAccessException("Publish only the writable Board address prepared from the exact retained Files receipt.");
                var priorTabs = _chrome!.State.Tabs.Select(tab => tab.Id).ToHashSet();
                if (_workspace is null || !_workspace.TryQueueNavigationOriginal(new(origin.TabId, address, OpenInNewTab: true), settlement, out var navigation) || navigation is null)
                    return DescribeBoardCreation(state, "BoardOpenNotAdmitted", "The board exists. Retry opening this same created board.");
                state.Navigation = navigation; _ = Track(navigation);
                await navigation; // actual admitted driver, including native initialization/publication
                DemandCurrent();
                if (!PublishedNewBoard(priorTabs, origin.ProfileId, address))
                    return DescribeBoardCreation(state, "BoardPublicationNotCurrent", "The board exists, but its exact writable rich session was not published. Retry the same board.");
                state.Opened = true;
                return OpenedBoard(state);
            }
            catch (OperationCanceledException cause) when (!state.CreateDispatched && caller.IsCancellationRequested && cause.CancellationToken == caller)
            { return new(BoardsHomeBoardCreationOutcome.CancelledBeforeCreate, "BoardCreateCancelled", "No Board was created."); }
            catch (Exception cause)
            {
                state.UnknownFailure = cause;
                if (state.Result is not null)
                    return DescribeBoardCreation(state, "RetainedBoardOperationFailed", "The original outcome is retained. Resume only its permitted audit, inspection or exact recorded open.");
                return state.CreateDispatched
                    ? new(BoardsHomeBoardCreationOutcome.OutcomeUnknown, "BoardCreateOutcomeUnconfirmed", "Check whether the Board was saved.")
                    : new(BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit, "BoardCreateNotStarted", "This Board was not created. Try again.");
            }
        }
        private static BoardsHomeBoardCreationResult OpenedBoard(BoardCreationState state)
        {
            var warning = state.Result?.State != FilesOriginalBoardDocumentCreateSettlementState.Committed ||
                state.Result.CleanupFailures.Count != 0;
            return new(warning ? BoardsHomeBoardCreationOutcome.OpenedWithAuditWarning : BoardsHomeBoardCreationOutcome.Opened,
                warning ? "BoardOpenedWithRecordedAuditWarning" : "BoardOpened", "Board opened.");
        }

        private static BoardsHomeBoardCreationResult DescribeBoardCreation(BoardCreationState state, string code, string message)
        {
            var outcome = state.Result?.State switch {
                FilesOriginalBoardDocumentCreateSettlementState.HomeAuditPending => BoardsHomeBoardCreationOutcome.HomeAuditPending,
                FilesOriginalBoardDocumentCreateSettlementState.OutcomeUnknown => BoardsHomeBoardCreationOutcome.OutcomeUnknown,
                FilesOriginalBoardDocumentCreateSettlementState.CommittedWithUncertainAudit => BoardsHomeBoardCreationOutcome.CommittedWithUncertainAudit,
                FilesOriginalBoardDocumentCreateSettlementState.NotCreated => BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit,
                _ => state.Result?.Receipt is not null ? BoardsHomeBoardCreationOutcome.CreatedOpenFailed : BoardsHomeBoardCreationOutcome.OutcomeUnknown
            };
            return new(outcome, code, outcome switch {
                BoardsHomeBoardCreationOutcome.HomeAuditPending => "Finish saving this Board.",
                BoardsHomeBoardCreationOutcome.OutcomeUnknown or BoardsHomeBoardCreationOutcome.CommittedWithUncertainAudit => "Check whether the Board was saved.",
                BoardsHomeBoardCreationOutcome.CreatedOpenFailed => "Your Board was saved. Try opening it again.",
                BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit => "This Board was not created. Try again.",
                _ => message
            });
        }
        private NativeHomeFilesLibrarySource CreateBoardCreationSource(BrowseAppContentRequest origin, BoardCreationState state)
        {
            var actor = _actor ?? throw new UnauthorizedAccessException("The actual Home actor is absent.");
            var browser = _services.GetRequiredService<HavenOS.Files.NativeHost.FilesNativeBrowserService>();
            var physical = _services.GetRequiredService<IFilesOriginalBoardDocumentPhysicalOwner>();
            if (physical is not IFilesOriginalBoardDocumentCreatePhysicalOwner createPhysical)
                throw new NotSupportedException("The actual existing Files physical owner has no original board-create port.");
            var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
            if (!approvals.IsBoundToOriginalComposition(_home)) throw new UnauthorizedAccessException("The actual Home review owner changed.");
            if (!browser.IsBoundToOriginalComposition(
                _services.GetRequiredService<HavenOS.Files.NativeHost.NativeFilesWorkspaceAuthority>(),
                _home.Profiles, _home.Resources, _services.GetRequiredService<ICompatibilityPackageContentSource>()))
                throw new UnauthorizedAccessException("Board creation must borrow the actual Files/Home owner tuple.");
            // Retain the actual issuer before any later page/source construction can fail.
            // The browser returns the SAME issuer across picker sources in this window.
            var create = state.Creator = browser.CreateOriginalBoardDocumentCreateOwner(createPhysical);
            bool Alive() => IsCurrent;
            void Parent(Action body) => (state.Page ?? throw new InvalidOperationException("The original folder-picker page is not retained."))
                .InvokeOriginalSource(() => { DemandCurrent(); body(); });
            void WriteScope(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
            { DemandCurrent(); body(); return true; });
            void Retain(Task raw) => Track(raw);
            return new NativeHomeFilesLibrarySource(browser, actor, _home.StateStore, ObserveAppearanceAuthorityAsync,
                Parent, Alive, _boardReadSource, _boardWriteSource,
                (authorization, token) => PresentBoardReviewAsync(approvals, authorization, token), WriteScope, Retain, create);
        }
        private async Task OpenBoardFilesSetupAsync(BrowseAppContentRequest origin, IBrowseAppContentSession original,
            HomeLibraryDestinationPage picker, CancellationToken selectionLifetime, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess(); DemandCurrent();
            var chrome = _chrome ?? throw new InvalidOperationException("The canonical workspace is unavailable.");
            if (!ReferenceEquals(chrome.ObserveOriginalAppContent(origin.TabId), original) || !original.IsPublicationCurrent)
                throw new UnauthorizedAccessException("The originating Board tab retired.");
            await AdmitHomeAsync(origin, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(chrome.ObserveOriginalAppContent(origin.TabId), original) || !original.IsPublicationCurrent)
                throw new UnauthorizedAccessException("The originating Board tab retired during setup admission.");
            var address = AppContentAddress.Parse("9to1://files");
            var existing = chrome.State.Tabs.FirstOrDefault(tab => tab.Address == address &&
                tab.ProfileId == origin.ProfileId && tab.Privacy == BrowserTabPrivacy.Standard);
            var snapshot = existing is null ? await chrome.OpenContentAsync(address, true, sourceTabId: origin.TabId, cancellationToken: token) :
                await chrome.SelectTabAsync(existing.Id, token);
            var files = chrome.ObserveOriginalAppContent(snapshot.SelectedTabId);
            var continuation = NativeAppContentRegistry.ContinueAfterFilesSetupAsync(files,
                snapshot.SelectedTabId, origin.ProfileId, address, async () =>
            {
                DemandCurrent(); selectionLifetime.ThrowIfCancellationRequested();
                if (!ReferenceEquals(chrome.ObserveOriginalAppContent(origin.TabId), original) || !original.IsPublicationCurrent)
                    return;
                // A previously configured Files tab may complete immediately. Join the
                // original Set up Files click before admitting the picker refresh.
                await picker.WhenActionsIdleAsync().WaitAsync(selectionLifetime);
                await AdmitHomeAsync(origin, selectionLifetime);
                if (!ReferenceEquals(chrome.ObserveOriginalAppContent(origin.TabId), original) || !original.IsPublicationCurrent) return;
                await chrome.SelectTabAsync(origin.TabId, selectionLifetime);
                await picker.RefreshBoardFoldersAsync(selectionLifetime);
            }, selectionLifetime);
            _ = Track(continuation);
        }

        private async Task CloseBoardCreationSourcesAsync(List<Exception> failures)
        {
            BoardCreationState[] states; lock (_gate) states = _retainedBoardCreations.ToArray();
            foreach (var state in states)
            {
                if (state.Driver is { } driver) try { await driver; } catch (Exception cause) { AddAppCause(failures, cause); }
                if (state.Page is { } page) try { await page.CloseAndDrainAsync(); } catch (Exception cause) { AddAppCause(failures, cause); }
                else if (state.Source is { } source) try { await source.DisposeAsync(); } catch (Exception cause) { AddAppCause(failures, cause); }
            }
            // The create owner retains its own claim/materialization/audit originals;
            // source disposal alone cannot certify their drain. It is shared, so close
            // it only after every retained page/source has independently drained.
            foreach (var creator in states.Select(state => state.Creator).OfType<HavenOS.Files.NativeHost.FilesNativeBrowserService.BoardDocumentCreateOwner>()
                .Distinct<HavenOS.Files.NativeHost.FilesNativeBrowserService.BoardDocumentCreateOwner>(ReferenceEqualityComparer.Instance))
                try { await creator.CloseAndDrainAsync(); } catch (Exception cause) { AddAppCause(failures, cause); }
        }

        private HomeLibraryDestinationPage CreateHomeLibraryPage(BrowseAppContentRequest request, CuiThemePreferenceContext theme)
        {
            DemandCurrent();
            var actor = _actor ?? throw new UnauthorizedAccessException("The original Library profile is unavailable.");
            if (request.Privacy != BrowserTabPrivacy.Standard || request.ProfileId != actor.ProfileId)
                throw new UnauthorizedAccessException("Library belongs to the actual standard Home profile.");
            var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
            if (!approvals.IsBoundToOriginalComposition(_home))
                throw new UnauthorizedAccessException("Retain the original Home review-window owner.");
            HomeLibraryDestinationPage? page = null;
            NativeCompositeHomeLibrarySource? source = null;
            Task Admit(CancellationToken token)
            { token.ThrowIfCancellationRequested(); DemandAppearanceOwner(); return Task.CompletedTask; }
            bool Alive() => !_closed && !_appLifetime.IsCancellationRequested && !_windowLifetime.IsCancellationRequested;
            void Parent(Action body) => (page ?? throw new InvalidOperationException("Retain the original Library page before source work."))
                .InvokeOriginalSource(() => CloudflareOriginalExecutionGuard.InvokeOriginal(
                    source ?? throw new InvalidOperationException("Retain the original source composition before source work."),
                    () => { body(); return true; }));
            void WriteScope(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
            { DemandCurrent(); body(); return true; });
            void WriteRetain(Task actual) { _ = Track(actual); }
            var notes = _services.GetRequiredService<Haven.Infrastructure.NotesRepository>();
            var verified = _services.GetRequiredService<Haven.Infrastructure.VerifiedNotesRepository>();
            var notesSetup = _services.GetRequiredService<BoardsOriginalStoreSetupBackend>();
            if (!notesSetup.HasOriginalComposition(notes,
                    _services.GetRequiredService<Haven.Infrastructure.NotesLocalStoreEvidenceProvider>(), _home, approvals))
                throw new UnauthorizedAccessException("Reconnect Library from the current Home profile.");
            NativeHomeArtifactLibrarySource LocalDocuments(bool write) => new(_home, notes, verified,
                _services.GetRequiredService<HomeNotesResourceAdmissionSource>(), actor,
                (write ? "home-write-library:" : "home-library:") + request.TabId.ToString("D"),
                (authorization, token) => PresentHomeLibraryReviewAsync(approvals, authorization, token),
                Admit, Parent, Alive, openWrite: write)
            {
                PresentInLibrary = (authorization, title, token) => PresentHomeLibraryReviewAsync(approvals, authorization, token, title)
            };
            var boardsSource = LocalDocuments(false);
            var writeSource = LocalDocuments(true);
            var browser = _services.GetRequiredService<HavenOS.Files.NativeHost.FilesNativeBrowserService>();
            var boardRead = _boardReadSource ?? throw new UnauthorizedAccessException("The original Home Files board reader is unavailable.");
            if (!browser.IsBoundToOriginalComposition(
                _services.GetRequiredService<HavenOS.Files.NativeHost.NativeFilesWorkspaceAuthority>(),
                _home.Profiles, _home.Resources, _services.GetRequiredService<ICompatibilityPackageContentSource>()))
                throw new UnauthorizedAccessException("Library must borrow the actual Files/Home metadata owner tuple.");
            var filesSource = new NativeHomeFilesLibrarySource(browser, actor, _home.StateStore,
                ObserveAppearanceAuthorityAsync, Parent, Alive, boardRead, _boardWriteSource,
                (authorization, token) => PresentBoardReviewAsync(approvals, authorization, token),
                WriteScope, WriteRetain);
            var presentations = new NativeHomeLocalLibrarySource(_home.StateStore, actor, ObserveAppearanceAuthorityAsync,
                present: _services.GetRequiredService<IPresentRepository>());
            var workbooks = new NativeHomeLocalLibrarySource(_home.StateStore, actor, ObserveAppearanceAuthorityAsync,
                data: new ProfileBoundDataServices(_services.GetRequiredService<IDataWorkbookRepository>(),
                    _services.GetRequiredService<IDataWorkbookFormatService>(), _services.GetRequiredService<IDataWorkbookQueryService>(),
                    _home.Profiles, actor, Parent, WriteRetain, Alive));
            var conversations = new NativeHomeLocalLibrarySource(_home.StateStore, actor, ObserveAppearanceAuthorityAsync,
                conversations: _services.GetRequiredService<IConversationRepository>(),
                spaces: _services.GetRequiredService<SpacesOriginalStoreSetupBackend>());
            source = new(_home.StateStore, new("boards", "Boards", boardsSource), new("files", "Files", filesSource),
                new("write", "Write", writeSource), new("present", "Present", presentations), new("data", "Data", workbooks),
                new("spaces", "Spaces", conversations));
            var preparedFiles = new System.Runtime.CompilerServices.ConditionalWeakTable<HomeDeepLink, AppContentAddress>();
            var preparedBoards = new System.Runtime.CompilerServices.ConditionalWeakTable<HomeDeepLink, PreparedBoardRead>();
            async Task PrepareFilesNavigation(HomeDeepLink link, CancellationToken token)
            {
                if (link.OwnerApp != "files" || link.TargetRouteId is not ("files.folder" or "files.preview" or "files.board")) return;
                lock (preparedFiles) preparedFiles.Remove(link);
                lock (preparedBoards)
                    if (preparedBoards.TryGetValue(link, out var previous))
                    {
                        preparedBoards.Remove(link);
                        _ = Track(previous.Writable
                            ? (_boardWriteSource?.DiscardPreparedAsync(previous.Token) ?? Task.CompletedTask)
                            : boardRead.DiscardPreparedAsync(previous.Token));
                    }
                var target = await filesSource.ResolveOriginalOpenTargetAsync(link, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (target is null) return;
                if (link.TargetRouteId == "files.board")
                {
                    var writable = filesSource.HasWritableBoardSource;
                    var prepared = writable
                        ? await filesSource.PrepareOriginalBoardWriteAsync(link, token).ConfigureAwait(false)
                        : await filesSource.PrepareOriginalBoardReadAsync(link, token).ConfigureAwait(false);
                    if (prepared is not { } tokenId) return;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var boardAddress = writable
                            ? BoardsBrowseAppContentAddress.ForWritableFile(target.StoreId, target.FolderId,
                                target.FileId!.Value, target.RevisionId!.Value, tokenId)
                            : BoardsBrowseAppContentAddress.ForFile(target.StoreId, target.FolderId,
                                target.FileId!.Value, target.RevisionId!.Value, tokenId);
                        lock (preparedBoards) { preparedBoards.Remove(link); preparedBoards.Add(link, new(boardAddress, tokenId, writable)); }
                    }
                    catch
                    {
                        _ = Track(writable
                            ? (_boardWriteSource?.DiscardPreparedAsync(tokenId) ?? Task.CompletedTask)
                            : boardRead.DiscardPreparedAsync(tokenId));
                        throw;
                    }
                    return;
                }
                var address = target.FileId is { } file && target.RevisionId is { } revision
                    ? FilesBrowseAppContentAddress.ForTextPreview(target.StoreId, target.FolderId, file, revision)
                    : FilesBrowseAppContentAddress.For(target.StoreId, target.FolderId);
                lock (preparedFiles) { preparedFiles.Remove(link); preparedFiles.Add(link, address); }
            }
            page = new(source.CreateService, source.RevalidateAsync, (link, settlement) =>
            {
                AppContentAddress address;
                PreparedBoardRead? queuedBoard = null;
                if (presentations.TryGetLocation(link, out var presentation)) address = presentation;
                else if (workbooks.TryGetLocation(link, out var workbook)) address = workbook;
                else if (conversations.TryGetLocation(link, out var chat)) address = chat;
                else if (link.OwnerApp == "write" && link.TargetRouteId == "write.document" &&
                    Guid.TryParseExact(link.ObjectId, "D", out var doc) && doc != Guid.Empty && link.ObjectId == doc.ToString("D"))
                    address = EditorDocumentLocation.For("write", "Write", doc, null).Address;
                else if (link.OwnerApp == "boards" && link.TargetRouteId == "boards.notebook" &&
                    Guid.TryParseExact(link.ObjectId, "D", out var id) && id != Guid.Empty && link.ObjectId == id.ToString("D"))
                    address = AppContentAddress.Parse("9to1://boards/notebooks/" + id.ToString("D"));
                else if (link.OwnerApp == "files" && link.TargetRouteId == "files.board")
                {
                    if (!preparedBoards.TryGetValue(link, out var prepared)) return false;
                    queuedBoard = prepared;
                    address = prepared.Address;
                    preparedBoards.Remove(link);
                }
                else if (link.OwnerApp == "files" && (link.TargetRouteId is "files.folder" or "files.preview"))
                {
                    // Issued-link resolution already rechecked this exact row through the actual
                    // source. The queued destination still independently obtains its fresh row/READ.
                    if (!preparedFiles.TryGetValue(link, out var issuedAddress)) return false;
                    address = issuedAddress;
                }
                else return false;
                var accepted = IsCurrent && _workspace is { } workspace && workspace.QueueNavigation(
                    new(request.TabId, address, true), settlement);
                if (!accepted && queuedBoard is not null) Track(queuedBoard.Writable
                    ? (_boardWriteSource?.DiscardPreparedAsync(queuedBoard.Token) ?? Task.CompletedTask)
                    : boardRead.DiscardPreparedAsync(queuedBoard.Token));
                return accepted;
            }, source, theme, PrepareFilesNavigation)
            {
                ConfigureDocuments = async (operation, expected, token) =>
                {
                    DemandCurrent();
                    if (expected is not null && expected.Actor != actor || !await ObserveAppearanceAuthorityAsync(token))
                        throw new UnauthorizedAccessException("Reopen Library to review this profile.");
                    var result = await notesSetup.ExecuteWithinOriginalSourceAsync(operation, expected, Parent, WriteRetain, token,
                        (id, current) =>
                        {
                            DemandCurrent();
                            return approvals.PresentLibraryReviewAsync(_actualWindow, id, current, theme, null);
                        });
                    DemandCurrent();
                    if (result.Actor != actor || !await ObserveAppearanceAuthorityAsync(token))
                        throw new UnauthorizedAccessException("Reopen Library to review this profile.");
                    return result;
                },
                QueueFilesSetup = settlement => IsCurrent && _workspace is { } workspace &&
                    workspace.QueueNavigation(new(request.TabId, AppContentAddress.Parse("9to1://files"), true), settlement)
            };
            if (request.Address.ResourceSegments.SequenceEqual(new[] { "library", "boards" }, StringComparer.Ordinal))
            {
                page.SetInitialQuery("files", "9to1 board document");
                page.SetBoardCreationHost(BoardsBrowseAppContentFactory.CreateOriginalHomeBoardCreationHost(
                    CreateAndOpenBoardAsync, request, _windowLifetime), BoardsViewModel.CreateNewBoardDraftBytes);
            }
            else if (BrowseOmniboxSearchRoute.TryParseView(request.Address, out var searchText, out var app, out var view))
                page.SetInitialView(searchText, app, view);
            return page;
        }
        private async Task PresentBoardReviewAsync(HomeNativeApprovalWindowOwner approvals,
            HomePermissionAuthorization authorization, CancellationToken token)
        {
            var originals = new CloudflareOriginalTaskLedger();
            originals.BindOriginalOwner(this);
            originals.BindOriginalCallerCallback(body => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandAppearanceOwner(); body(); return true; }));
            await originals.RunToOriginalSettlementAsync(async () =>
            {
                var dispatch = originals.Invoke(() => Dispatcher.UIThread.InvokeAsync<Task>(() =>
                {
                    token.ThrowIfCancellationRequested();
                    DemandCurrent();
                    if (!approvals.IsBoundToOriginalComposition(_home))
                        throw new UnauthorizedAccessException("The original Home review is unavailable.");
                    // Only the matching Home request is shown. Files still checks and
                    // claims the broker decision after this presentation settles.
                    return approvals.PresentInlineOriginalAsync(_actualWindow, authorization.RequestId, token, theme: _homeTheme?.Context);
                }, DispatcherPriority.Normal, token).GetTask());
                var presentation = await originals.AwaitAsync(dispatch).ConfigureAwait(false);
                await originals.AwaitAsync(presentation).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }

        private Task PresentHomeLibraryReviewAsync(HomeNativeApprovalWindowOwner approvals,
            HomePermissionAuthorization authorization, CancellationToken token, string? title = null) =>
            PresentExactFileReviewAsync(approvals, authorization.RequestId, token, title);

        internal Task PresentAttachmentReviewAsync(string id, string name, CancellationToken token)
        {
            var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
            if (!approvals.IsBoundToOriginalComposition(_home))
                throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
            return PresentExactFileReviewAsync(approvals, id, token, name);
        }

        private async Task PresentExactFileReviewAsync(HomeNativeApprovalWindowOwner approvals,
            string requestId, CancellationToken token, string? title)
        {
            var originals = new CloudflareOriginalTaskLedger(); originals.BindOriginalOwner(this);
            originals.BindOriginalCallerCallback(body => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandAppearanceOwner(); body(); return true; }));
            await originals.RunToOriginalSettlementAsync(async () =>
            {
                var dispatch = originals.Invoke(() => Dispatcher.UIThread.InvokeAsync<Task<HomeNativeApprovalDecisionObservation>>(
                    () =>
                    {
                        DemandCurrent();
                        return approvals.PresentLibraryReviewAsync(_actualWindow, requestId, token,
                            _homeTheme?.Context ?? throw new InvalidOperationException("File review needs its original theme."), title);
                    }).GetTask());
                var actual = await originals.AwaitAsync(dispatch).ConfigureAwait(false);
                var decision = await originals.AwaitAsync(actual).ConfigureAwait(false);
                if (_actor is not { } current || !decision.MatchesRequest(requestId, current))
                    throw new InvalidDataException("The Home review belongs to another request or profile.");
                // The original Notes or attachment owner checks the broker
                // decision separately, including dismissal or explicit denial.
                return true;
            }).ConfigureAwait(false);
        }

        /// <summary>Resolve saved metadata through a NEW original Home Library read. A URI,
        /// including a previously used prepared token, never supplies read/write authority.</summary>
        private async Task<AppContentAddress> PrepareRestoredFilesBoardAsync(BrowseAppContentRequest request,
            BoardsBrowseAppContentAddress saved, CancellationToken token)
        {
            if (saved.ReadToken is not null || !saved.IsFilesDocument || request.Privacy != BrowserTabPrivacy.Standard ||
                _actor is not { } actor || !StringComparer.Ordinal.Equals(actor.ProfileId, request.ProfileId))
                throw new UnauthorizedAccessException("Reopen this board with its original Home profile.");
            DemandCurrent();
            var browser = _services.GetRequiredService<HavenOS.Files.NativeHost.FilesNativeBrowserService>();
            if (!browser.IsBoundToOriginalComposition(
                _services.GetRequiredService<HavenOS.Files.NativeHost.NativeFilesWorkspaceAuthority>(),
                _home.Profiles, _home.Resources, _services.GetRequiredService<ICompatibilityPackageContentSource>()))
                throw new UnauthorizedAccessException("The original Home Files composition is unavailable.");
            var read = _boardReadSource ?? throw new UnauthorizedAccessException("The original Home Files reader is unavailable.");
            var approvals = _services.GetRequiredService<HomeNativeApprovalWindowOwner>();
            bool Alive() => IsCurrent && !token.IsCancellationRequested;
            void Own(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandCurrent(); body(); return true; });
            void Retain(Task actual) { _ = Track(actual); }
            // Only the awaited source owns metadata/read operations. The writable lease's
            // later save retains its real task in the host and still uses Home review.
            Guid? issued = null;
            try
            {
            await using var source = new NativeHomeFilesLibrarySource(browser, actor, _home.StateStore,
                ObserveAppearanceAuthorityAsync, Own, Alive, read, _boardWriteSource,
                (authorization, cancellation) => PresentBoardReviewAsync(approvals, authorization, cancellation),
                Own, Retain);
            var entries = await source.SearchAsync(new HomeLibraryQuery(OwnerApp: "files"), token).ConfigureAwait(false);
            var key = saved.StoreId!.Value.ToString("D") + "/" + saved.FileId!.Value.ToString("D");
            var entry = entries.SingleOrDefault(candidate => candidate.ArtifactId == key && candidate.OpenLink.TargetRouteId == "files.board")
                ?? throw new FileNotFoundException("This saved board is deleted, unavailable, or no longer a Board document. Find it in Home Library.");
            var target = await source.ResolveOriginalOpenTargetAsync(entry.OpenLink, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The saved board is no longer authorized. Reopen it from Home Library.");
            // The already authorized exact store/file may give a neutral saved-link
            // explanation, not resolved item metadata or a lease. Preserve the
            // original refusal and its ordinary cleanup; do not open another item.
            if (target.StoreId == saved.StoreId && target.FileId == saved.FileId &&
                (target.FolderId != saved.ParentFolderId || target.RevisionId != saved.RevisionId) &&
                Alive() && _actor == actor)
                throw new BrowseSavedBoardLinkUnavailable(request);
            if (target.StoreId != saved.StoreId || target.FolderId != saved.ParentFolderId || target.FileId != saved.FileId)
                throw new InvalidOperationException("This saved board moved. Reopen its current location from Home Library.");
            if (target.RevisionId != saved.RevisionId)
                throw new InvalidOperationException("This saved board has a newer revision. Reopen the current revision from Home Library.");
            var prepared = saved.Writable
                ? await source.PrepareOriginalBoardWriteAsync(entry.OpenLink, token).ConfigureAwait(false)
                : await source.PrepareOriginalBoardReadAsync(entry.OpenLink, token).ConfigureAwait(false);
            if (prepared is not { } id)
                throw new UnauthorizedAccessException("The board's current read/write permission is unavailable. Reopen it from Home Library.");
            issued = id;
            return saved.Writable
                ? BoardsBrowseAppContentAddress.ForWritableFile(target.StoreId, target.FolderId, target.FileId!.Value, target.RevisionId!.Value, id)
                : BoardsBrowseAppContentAddress.ForFile(target.StoreId, target.FolderId, target.FileId!.Value, target.RevisionId!.Value, id);
            }
            catch
            {
                if (issued is { } id)
                    await (saved.Writable
                        ? (_boardWriteSource?.DiscardPreparedAsync(id) ?? Task.CompletedTask)
                        : read.DiscardPreparedAsync(id)).ConfigureAwait(false);
                throw;
            }
        }

        private async Task AdmitHomeSettingsAsync(BrowseAppContentRequest request, CancellationToken token)
        {
            if (request.Privacy != BrowserTabPrivacy.Standard || _actor is not { } actor ||
                !StringComparer.Ordinal.Equals(actor.ProfileId, request.ProfileId))
                throw new HomeSettingsAuthorityRefusal("Settings belongs to the original authenticated Home profile.");
            if (!await ObserveAppearanceAuthorityAsync(token).ConfigureAwait(false))
                throw new HomeSettingsAuthorityRefusal("Home settings is unavailable for the current profile or services.");
        }

        // Appearance is owned by this actual App/window/Home composition, not by browser-tab
        // publication. Chrome drains first; admitted preference work remains owned until its
        // SAME source is explicitly sealed and joined below. UI guards keep DemandCurrent.
        private void DemandAppearanceOwner()
        {
            _appLifetime.ThrowIfCancellationRequested(); _windowLifetime.ThrowIfCancellationRequested();
            if (_closed) throw new ObjectDisposedException(nameof(UnifiedWorkspaceHost));
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
        }

        private static async Task LoadProfileFontsAsync(LocalFontLibrary library, CancellationToken token)
        {
            // Unreadable private storage must not prevent the profile from opening.
            // A failed registration cannot accept new files. Settings reports this
            // explicitly and the original catalogue remains intact.
            try { await library.LoadAsync(token); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                WriteStartupStageDiagnostic("workspace/fonts: private fonts unavailable (" + error.GetType().Name + ")");
            }
        }

        private Task<bool> ObserveAppearanceAuthorityAsync(CancellationToken token)
        {
            var actor = _actor ?? throw new UnauthorizedAccessException("The original Home appearance actor is unavailable.");
            // The actual preference source/page owns and joins this authority Task. Do not also
            // retain its cooperative private cancellation as an independent host failure.
            return ObserveOriginalHomeAppearanceAuthorityAsync(_services, _home, actor, _appLifetime, _windowLifetime,
                body => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                    () => { DemandAppearanceOwner(); body(); return true; }), token);
        }

        private Task<AuthenticatedResourceActor> ObserveActorAsync(CancellationToken token) => RunObservation(async ledger =>
        {
            using var homeSource = CloudflareOriginalExecutionGuard.EnterOriginal(_home);
            void Scope(Action callback) => ledger.Invoke(() => { DemandCurrent(); callback(); return true; });
            void Retain(Task actual) { _ = ledger.Track(actual); }
            var actor = await ledger.AwaitAsync(ledger.Invoke(() =>
                _home.Profiles.GetCurrentAsync(Scope, Retain, token).AsTask())).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The authenticated Home profile is unavailable.");
            DemandCurrent();
            if (_actor is { } original && actor != original)
                throw new UnauthorizedAccessException("The original Home profile changed.");
            return actor;
        });

        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token) => new(RunObservation(async ledger =>
        {
            var ready = await ledger.AwaitAsync(ledger.Invoke(() => WindowsHomeSameProcessRuntimeObservation.CheckAsync(
                _services, _home, _appLifetime, _windowLifetime,
                callback => ledger.Invoke(() => { DemandCurrent(); callback(); return true; }), DemandCurrent, token))).ConfigureAwait(false);
            var actor = await ObserveActorAsync(token).ConfigureAwait(false);
            if (_actor is { } original && actor != original) throw new UnauthorizedAccessException("The original Home profile changed.");
            DemandCurrent();
            return WindowsHomeSameProcessRuntimeObservation.RevalidateBeforePublication(_services, _home, ready);
        }));

        private Task<T> RunObservation<T>(Func<CloudflareOriginalTaskLedger, Task<T>> body)
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<T> result;
            lock (_gate)
            {
                DemandCurrent();
                _sources.RemoveWhere(task => task.IsCompletedSuccessfully);
                if (_sources.Count >= 128) throw new InvalidOperationException("Original host observations must settle before more are admitted.");
                result = Run(start.Task); _sources.Add(result);
            }
            start.SetResult(); return result;
            async Task<T> Run(Task gate)
            {
                await gate.ConfigureAwait(false);
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                var ledger = new CloudflareOriginalTaskLedger(); ledger.BindOriginalOwner(this);
                ledger.BindOriginalCallerCallback(callback => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                    () => { DemandCurrent(); callback(); return true; }));
                return await ledger.RunToOriginalSettlementAsync(() => body(ledger)).ConfigureAwait(false);
            }
        }

        private async void ObserveKeyboardSource(Task actual)
        {
            try { await actual; }
            catch (Exception failure)
            {
                // Browse checks the exact witnessed admission, its task lineage and
                // every fault. A refused action stays in its diagnostic history.
                if (failure is BrowseNativeAdmissionRefusal && _chrome?.TryRetireAdmissionSource(actual) == true)
                {
                    lock (_gate) _sources.Remove(actual);
                    return;
                }
                System.Diagnostics.Trace.TraceError("Unified Browse retained keyboard failure: {0}", failure);
            }
        }

        private Task Track(Task actual) { lock (_gate) _sources.Add(actual); return actual; }
        private Task<T> Track<T>(Task<T> actual) { lock (_gate) _sources.Add(actual); return actual; }
        private void DemandCurrent()
        {
            if (!IsCurrent) throw new ObjectDisposedException(nameof(UnifiedWorkspaceHost));
            WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(_services, _home);
        }

        internal async Task<bool> TryPrepareToCloseAsync(CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess(); DemandExternalOriginalRetirementJoin();
            if (OriginalClose is not null) return true;
            var preparation = await PrepareCloseAsync(token);
            if (preparation is null) return false;
            await preparation.AbortAsync(); // A bool caller cannot retain a strong lease.
            return true;
        }

        public void DemandExternalOriginalRetirementJoin()
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
            _originalDownloadFiles?.DemandExternalOriginalRetirementJoin();
            if (_workspace is { } workspace) workspace.DemandExternalOriginalRetirementJoin();
            else _chrome?.DemandExternalOriginalRetirementJoin();
        }
        public void RequestRetirement() { DemandExternalOriginalRetirementJoin(); _ = CloseAndDrainAsync(); }
        public Task CloseAndDrainAsync()
        {
            Dispatcher.UIThread.VerifyAccess(); DemandExternalOriginalRetirementJoin();
            lock (_gate)
            {
                if (OriginalClose is { } accepted) return accepted;
                if (_pendingClose is not null) return _pendingClose;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingClose = CloseCoreAsync(start.Task); _closeAttempts.Add(_pendingClose);
                start.SetResult(); return _pendingClose;
            }
        }
        private async Task CloseCoreAsync(Task start)
        {
            await start;
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            var failures = new List<Exception>();
            async Task Join(Task? source) { if (source is not null) await JoinOriginalAppTaskAsync(source, failures); }
            try
            {
                if (_initialization is null or { IsCompleted: false })
                {
                    // Retain the exact accepted owner before cancellation callbacks
                    // run. App/window authority remains alive for late acquisitions.
                    _startupRetirement = true; _close = _pendingClose;
                    lock (_gate) AcceptPreparation(_activePreparation ?? new ClosePreparation(this, captureOwners: false));
                    DetachContentWidth();
                    KeyDown -= OnWorkspaceKeyDown;
                    RemoveHandler(KeyDownEvent, OnWebShortcut);
                    _actualWindow.RemoveHandler(KeyDownEvent, OnSharedPanelKeyDown);
                    try { await Join(RetireWorkWidgetAsync()); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    try { await Join(RetireDocumentInspector()); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    if (_scene is { } startupScene) startupScene.AttachedToVisualTree -= OnOriginalBrowseSceneAttached;
                    try { _startupCancellation.Cancel(); } catch (Exception error) { AddAppCause(failures, error); }
                    try { _sceneClose = _scene?.CloseOriginalAsync(); } catch (Exception error) { AddAppCause(failures, error); }
                }
                if (!_startupRetirement && _close is null && HasStrongOwner(_chrome))
                {
                    var preparation = await AcquirePreparation(CancellationToken.None);
                    if (preparation is null) throw new CloseVetoException();
                    _ = BeginPreparedClose(preparation); // SAME pending host driver; never join itself.
                }
                else if (!_startupRetirement && _close is null && _activePreparation is { } weak && !weak.IsCurrent)
                    throw new CloseVetoException();
                await TimeOriginalCloseStageAsync("unified retirement: initialization", Join(_initialization));
                try
                {
                    if (_workspace is not null) _workspaceClose = _workspace.DisposeAsync().AsTask();
                    else if (_chrome is not null) _workspaceClose = _chrome.DisposeAsync().AsTask();
                    if (_workspaceClose is not null) await TimeOriginalCloseStageAsync("unified retirement: browser owners", _workspaceClose);
                }
                catch (BrowseCloseVetoException) when (!_startupRetirement && _chrome?.OriginalClose is null)
                {
                    // A genuine declined save is an attempt, not an accepted close.
                    // Keep the original task inspectable without poisoning later work.
                    throw;
                }
                catch (Exception error)
                {
                    if (!_startupRetirement && _chrome is not null && _chrome.OriginalClose is null)
                    {
                        if (_workspaceClose is not null) lock (_gate) _sources.Add(_workspaceClose);
                        throw; // A real preflight fault is never reclassified as a veto.
                    }
                    if (_workspaceClose is not null) await Join(_workspaceClose);
                    else AddAppCause(failures, error);
                }
                _close ??= _pendingClose;
                lock (_gate) AcceptPreparation(_activePreparation ?? new ClosePreparation(this, captureOwners: false));
                foreach (var cause in _acceptedPreparationFailures) AddAppCause(failures, cause);
                foreach (var actual in _acceptedChromeSources.Distinct()) await Join(actual);
                DetachContentWidth();
                KeyDown -= OnWorkspaceKeyDown;
                RemoveHandler(KeyDownEvent, OnWebShortcut);
                _actualWindow.RemoveHandler(KeyDownEvent, OnSharedPanelKeyDown);
                try { await Join(RetireWorkWidgetAsync()); }
                catch (Exception error) { AddAppCause(failures, error); }
                try { await Join(RetireDocumentInspector()); }
                catch (Exception error) { AddAppCause(failures, error); }
                if (_scene is { } scene) scene.AttachedToVisualTree -= OnOriginalBrowseSceneAttached;
                if (_workspace is not null)
                {
                    _workspace.PropertyChanged -= OnSelectedAppPresentationChanged;
                    _workspace.TabCloseDeclined -= OnTabCloseDeclined;
                }
                try { ReleaseStartupHarness(); }
                catch (Exception error) { AddAppCause(failures, error); }
                // A failed CreateAsync can retain an owner whose own cleanup failed.
                // A null returned owner is therefore not proof that producers stopped.
                var producersStopped = _workspaceClose is { IsCompletedSuccessfully: true } ||
                    (_chromeCreation is null && _chrome is null);
                await TimeOriginalCloseStageAsync("unified retirement: shared panels", JoinSharedPanelSettlementAsync(failures));
                if (producersStopped)
                {
                    // Browser admission/commands and native engines have drained. Only
                    // then retire this Files registration cohort; Home/Files are borrowed.
                    try { await CloseBoardCreationSourcesAsync(failures); } catch (Exception error) { AddAppCause(failures, error); }
                    try { await JoinOriginalDownloadFilesAsync(failures); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    try { if (_boardReadSource is not null) await _boardReadSource.DrainPreparedAsync(); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    try { if (_boardWriteSource is not null) await _boardWriteSource.DrainPreparedAsync(); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    try { if (_boardDocumentWriteOwner is not null) await _boardDocumentWriteOwner.CloseAndDrainAsync(); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    try { _sceneClose ??= _scene?.CloseOriginalAsync(); } catch (Exception error) { AddAppCause(failures, error); }
                    await Join(_sceneClose);
                    if (_sceneClose is null or { IsCompletedSuccessfully: true })
                    {
                        try { if (_homeTheme is not null) await _homeTheme.DisposeAsync(); }
                        catch (Exception error) { AddAppCause(failures, error); }
                        try { if (_fontLibrary is not null) await _fontLibrary.DisposeAsync(); }
                        catch (Exception error) { AddAppCause(failures, error); }
                    }
                    if (_session != null && _actor != null && _acceptedPreparation is { } accepted &&
                        _workspaceClose is { IsCompletedSuccessfully: true })
                    {
                        try { await Join(_session.RetainClosedDraftsAsync(_actor.ProfileId, accepted.ClosedDraftRoutes(_actor.ProfileId))); }
                        catch (Exception error) { AddAppCause(failures, error); }
                    }
                    try { if (_session is not null) _sessionClose = _session.SealAndDrainAsync(); }
                    catch (Exception error) { AddAppCause(failures, error); }
                    await Join(_sessionClose);
                }
                Task[] originals; lock (_gate) originals = _sources.ToArray();
                foreach (var original in originals)
                {
                    if (!original.IsCompletedSuccessfully) WriteOriginalCloseDiagnostic("unified retirement: retained " + original.GetType() + " status=" + original.Status);
                    await Join(original);
                }
                ThrowAppCauses(failures);
                _closed = true;
            }
            catch (Exception failure) { AddAppCause(failures, failure); }
            finally
            {
                if (OriginalClose is null)
                {
                    if (_activePreparation is { Accepted: false } unaccepted)
                    {
                        try { await Join(AbortPreparation(unaccepted)); }
                        catch (Exception cleanup) { AddAppCause(failures, cleanup); }
                    }
                    _pendingClose = null; _workspaceClose = null;
                }
            }
            ThrowAppCauses(failures);
        }
    }
}
#endif
