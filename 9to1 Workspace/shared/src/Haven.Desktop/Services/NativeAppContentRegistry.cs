using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Views.Shell;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

/// <summary>
/// Binds a real native surface owner to an existing canonical app registration.
/// This is an implementation binding, not a second app catalogue or a grant.
/// </summary>
internal sealed record NativeAppContentRegistration(Guid AppId, string AppKey,
    HavenAppRouteKind RouteKind, IBrowseAppContentFactory Factory)
{
    // Optional pure constraint on the exact request's supported route shape.
    // It must never acquire an owner, perform I/O, or grant permission.
    internal Func<BrowseAppContentRequest, bool>? RecognizesRequest { get; init; }
}

/// <summary>
/// Native tabs and standalone presentations use this same registry. The existing
/// IModeRegistry and HavenAppRoutePolicy remain authoritative. Unknown routes have
/// no generic Chat/ModeWorkspace fallback and cannot instantiate a web edition.
/// </summary>
internal sealed partial class NativeAppContentRegistry : IBrowseAppContentFactory
{
    private readonly IModeRegistry _apps;
    private readonly Func<bool> _hostIsCurrent;
    internal Func<string, bool, CancellationToken, Task<bool>>? ReviewUnsaved { get; set; }
    internal HavenLayoutPreferences<PreviewApps>? Preview { get; init; }
    private readonly IReadOnlyDictionary<string, NativeAppContentRegistration> _bindings;
    private readonly IReadOnlyDictionary<string, string> _displayNames;

    internal NativeAppContentRegistry(IModeRegistry apps, IEnumerable<NativeAppContentRegistration> bindings,
        Func<bool> hostIsCurrent)
    {
        _apps = apps ?? throw new ArgumentNullException(nameof(apps));
        _hostIsCurrent = hostIsCurrent ?? throw new ArgumentNullException(nameof(hostIsCurrent));
        var registered = new Dictionary<string, NativeAppContentRegistration>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            ArgumentNullException.ThrowIfNull(binding.Factory);
            if (binding.AppId == Guid.Empty || binding.AppKey != binding.AppKey.ToLowerInvariant()
                || !AppContentAddress.TryParse("9to1://" + binding.AppKey, out var route)
                || route!.Authority != binding.AppKey || !registered.TryAdd(binding.AppKey, binding))
                throw new ArgumentException("Native app bindings require unique canonical app keys and identities.", nameof(bindings));
        }
        _bindings = registered;
        // A failed or still opening native tab has no published page title.
        // Use the same labels as Home, without treating them as admission.
        var records = BuiltInModeSeed.Modes
            .Where(mode => registered.TryGetValue(mode.Key, out var binding) && binding.AppId == mode.Id)
            .Select(mode => new Views.Pages.Home.HomeAppItem(mode.Key, mode.Name, mode.Description, mode.IconKey,
                CanonicalId: mode.Id, Source: mode.Source)).ToArray();
        _displayNames = Views.Pages.Home.HomeAppHubCatalogue.Catalogue(records)
            .Where(item => item.IsInstalled && item.CanonicalId.HasValue)
            .ToDictionary(item => item.Key, item => item.Name, StringComparer.Ordinal);
    }

    public string? RegisteredTitle(string authority) => _displayNames.GetValueOrDefault(authority);

    public bool PreviewRequired(string authority) => _bindings.ContainsKey(authority) &&
        Preview is { } preference && !PreviewApps.Allows(authority, preference.Current?.Value);

    public bool HasNativeBinding(string authority) => _bindings.ContainsKey(authority) && !PreviewRequired(authority);

    public bool RecognizesTypedRequest(BrowseAppContentRequest request) => Match(request) is not null;

    private NativeAppContentRegistration? Match(BrowseAppContentRequest request) =>
        request.Privacy == BrowserTabPrivacy.Standard && !PreviewRequired(request.Address.Authority) &&
        _bindings.TryGetValue(request.Address.Authority, out var binding) &&
        (binding.RecognizesRequest is null || binding.RecognizesRequest(request)) ? binding : null;

    internal bool HasImplementation(ModeDefinition app) => app.IsEnabled && !PreviewRequired(app.Key.ToLowerInvariant())
        && _bindings.TryGetValue(app.Key.ToLowerInvariant(), out var binding)
        && IsCurrentApp(app, binding);

    // Chat can also refer to the running host and its built-in Spaces.
    // App suggestions confer no tool permissions or navigation authority.
    internal bool CanSuggestInChat(ModeDefinition app)
    {
        if (!_hostIsCurrent() || !app.IsEnabled) return false;
        if (app.Source != ModeSource.BuiltIn || HasImplementation(app)) return true;
        return app.InstallState == ModeInstallState.BuiltIn &&
            app.Key is "browse" or "chat" or "study" or "tasks" or "translate" or "assistants" &&
            BuiltInModeSeed.Modes.Any(seed => seed.Id == app.Id && seed.Key == app.Key);
    }

    /// <summary>A receipt issued only by a current registered native owner. It keeps the
    /// outer Browse session identity without exposing or unwrapping the owned app.</summary>
    internal interface IOriginalChatModelTarget
    {
        IBrowseAppContentSession OriginalSession { get; }
        Guid? ConversationId { get; }
        object? PickerIdentity => ConversationId;
        bool ReceivesPickerCommit => false;
        HavenTopBarModelInfo? ReadPresentation(AuthenticatedResourceActor actor, HavenModelProjectionSnapshot? homeSnapshot = null);
        void Apply(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor);
        HavenOS.Home.Core.IHomeModelPickerConversationSource CreateConversationPickerSource(AuthenticatedResourceActor actor);
    }

    // Browse publishes the registered owner. Prove the request (including its one-use
    // read token) and the resulting durable location without exposing the inner session.
    // Metadata-only observation of the registered owner; this is never a new app registry,
    // a navigation action, or a reusable admission token. The caller must still prove mounting.
    internal sealed record MountedOwnerObservation(string AppKey, string RouteKind, Type Factory,
        Type Session, Control View);
    internal static MountedOwnerObservation? ObserveMountedOwner(IBrowseAppContentSession? session,
        Guid tabId, string profileId) => session is RegisteredSession owner
            ? owner.ObserveMountedOwner(tabId, profileId) : null;

    internal static string? ResumeClosedDraft(IBrowseAppContentSession session,
        Guid tabId, string profileId, AppContentAddress previous) =>
        session is RegisteredSession owner ? owner.ResumeClosedDraft(tabId, profileId, previous) : null;

    internal static (string Document, string Page, string Text)? CurrentBoardPage(IBrowseAppContentSession? session,
        Guid tabId, string profileId) => session is RegisteredSession owner
            ? owner.CurrentBoardPage(tabId, profileId) : null;

    internal static bool PublishedWritableBoard(IBrowseAppContentSession? session,
        Guid tabId, string profileId, AppContentAddress admitted) =>
        session is RegisteredSession owner && owner.PublishedWritableBoard(tabId, profileId, admitted);

    internal static AppContentAddress? CaptureOriginalBoardCreationAddress(IBrowseAppContentSession? session,
        BrowseAppContentRequest issued) => session is RegisteredSession owner
            ? owner.CaptureOriginalBoardCreationAddress(issued) : null;

    internal static Task<bool> DemandOriginalBoardCreationAddressAsync(IBrowseAppContentSession session,
        BrowseAppContentRequest issued, AppContentAddress canonical, CancellationToken token) =>
        session is RegisteredSession owner ? owner.DemandOriginalBoardCreationAddressAsync(issued, canonical, token) :
        Task.FromResult(false);

    /// <summary>Read-only canonical wrapper/inner identity. A selected tab or route
    /// string alone cannot identify an original Spaces owner. No page acquisition.</summary>
    internal static bool IsOriginalSpacesQuestionSession(IBrowseAppContentSession originalSession,
        SpacesBrowseAppContentSession sameSpaces, BrowseAppContentRequest request, AppContentAddress address)
    {
        Dispatcher.UIThread.VerifyAccess();
        return originalSession is RegisteredSession registered && registered.IsOriginalSpacesQuestionSession(sameSpaces, request, address);
    }

    internal static IOriginalChatModelTarget? CaptureOriginalChatModelTarget(
        IBrowseAppContentSession originalSession, Guid tabId, string profileId)
    {
        Dispatcher.UIThread.VerifyAccess();
        return originalSession is RegisteredSession registered
            ? registered.CaptureOriginalChatModelTarget(tabId, profileId) : null;
    }

    /// <summary>Synchronous projection through the current registered owner; no page
    /// unwrapping, catalogue refresh, route mutation or fallback over an unavailable Chat.</summary>
    internal static HavenTopBarModelInfo? ReadSelectedModelPresentation(BrowseChrome? chrome,
        AuthenticatedResourceActor actor, Func<bool> isCurrent, HavenModelProjectionSnapshot? homeSnapshot,
        HavenTopBarModelInfo? homePresentation = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!isCurrent()) return null;
        var fallback = homeSnapshot is { Actor: { } homeActor } && homeActor == actor
            ? homePresentation ?? homeSnapshot.ToPresentation() : null;
        if (chrome is null) return isCurrent() ? fallback : null;
        var tab = chrome.State.SelectedTabId;
        var session = chrome.ObserveOriginalAppContent(tab);
        if (session is not null && (!session.IsPublicationCurrent ||
            session is RegisteredSession registered && !registered.MatchesOriginalProfile(tab, actor.ProfileId)))
            return null;
        var target = session is null ? null : CaptureOriginalChatModelTarget(session, tab, actor.ProfileId);
        var result = target is null ? fallback : target.ReadPresentation(actor, homeSnapshot);
        return isCurrent() && chrome.State.SelectedTabId == tab &&
            ReferenceEquals(chrome.ObserveOriginalAppContent(tab), session) ? result : null;
    }

    public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        DemandHost();
        if (request.TabId == Guid.Empty || request.Address.Namespace != AppContentNamespace.NativeApp
            || string.IsNullOrWhiteSpace(request.ProfileId))
            throw new UnauthorizedAccessException("A native app requires an original tab and Home profile context.");
        if (Match(request) is not { } binding)
            throw new NativeAppContentAdmissionRefusal(request, this);
        return new RegisteredSession(this, request, binding);
    }

    /// <summary>The registry's own proof that no registered binding accepts the exact
    /// request's route shape. It is constructed only at that initial lookup/pure route
    /// check, before any session, owner or view exists, and names the exact request it
    /// answers. Nothing else may create this proof.</summary>
    internal sealed class NativeAppContentAdmissionRefusal(BrowseAppContentRequest request,
        IBrowseAppContentFactory issuingFactory) : BrowseNativeAdmissionRefusal(request, issuingFactory),
        CakeOS.Cui.Runtime.ICuiSettledActionFailure
    {
        /// <summary>The admission acquired no owner, session or view, so this refusal
        /// carries verified proof of having no effect. Verification by the host's
        /// validator (concrete type + witnessed instance) is still required.</summary>
        public bool IsVerified => true;
    }

    private void DemandHost()
    {
        if (!_hostIsCurrent()) throw new ObjectDisposedException(nameof(NativeAppContentRegistry), "The native host is retiring.");
    }

    private async Task<ModeDefinition> ResolveAsync(NativeAppContentRegistration binding, CancellationToken token)
    {
        DemandHost(); token.ThrowIfCancellationRequested();
        var app = await _apps.GetModeByIdAsync(binding.AppId, token);
        DemandHost(); token.ThrowIfCancellationRequested();
        if (app is null || PreviewRequired(binding.AppKey) || !IsCurrentApp(app, binding))
            throw new UnauthorizedAccessException("The app registration is unavailable, disabled or changed. Refresh Apps to continue.");
        return app;
    }

    private static bool IsCurrentApp(ModeDefinition app, NativeAppContentRegistration binding) =>
        app.Id == binding.AppId && app.IsEnabled && Enum.IsDefined(app.InstallState)
        && string.Equals(app.Key, binding.AppKey, StringComparison.OrdinalIgnoreCase)
        && HavenAppRoutePolicy.Resolve(app).Kind == binding.RouteKind;

    private sealed partial class RegisteredSession : IBrowseNativeAppContentSession, IBrowseAppContentClosePreparationParticipant, IBrowseAppUnavailableStatus, IBrowseOriginalStacksFilePublication,
        IBrowseBoardPageRestoreSource
    {
        private readonly NativeAppContentRegistry _registry;
        private readonly BrowseAppContentRequest _request;
        private readonly NativeAppContentRegistration _binding;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _lifetime = new();
        private IBrowseAppContentSession? _createdOwner;
        private IBrowseNativeAppContentSession? _inner;
        private Task? _initialization, _close;
        private Task<bool>? _preparation;
        private Task? _actualInitialization, _actualClose;
        private bool _diagnosedStartupFailure;
        private readonly HashSet<Task> _actualTasks = [];
        private IBrowseAppContentSession? _closeStartedFor;
        private volatile bool _retiring;
        private volatile bool _published;
        private volatile string _title = "Opening app";
        private volatile string _icon = "apps";

        public RegisteredSession(NativeAppContentRegistry registry, BrowseAppContentRequest request,
            NativeAppContentRegistration binding)
        { _registry = registry; _request = request; _binding = binding; }

        public AppContentAddress Address
        {
            get
            {
                if (_inner is { IsPublicationCurrent: true } inner)
                { var address = inner.Address; if (IsOwnedAddress(address)) return address; }
                return _request.Address;
            }
        }
        public BoardPageRestoreHint? BoardPageRestoreHint
        {
            get
            {
                if (_request.Privacy != BrowserTabPrivacy.Standard ||
                    !IsPublicationCurrent || _inner is not { } inner ||
                    inner is not IBrowseBoardPageRestoreSource source) return null;
                var hint = WithinOriginal(() => source.BoardPageRestoreHint);
                return ReferenceEquals(inner, _inner) && IsPublicationCurrent && hint is not null &&
                    hint.Matches(_request.TabId, _request.ProfileId, inner.Address) ? hint : null;
            }
        }
        public string Title => IsPublicationCurrent ? _inner!.Title : _title;
        public bool CanSaveLocation => IsPublicationCurrent && _inner!.CanSaveLocation &&
            _inner is not IBrowseOriginalStacksFilePublication;
        public string IconKey => IsPublicationCurrent ? _inner!.IconKey : _icon;
        public string? UnavailableStatus => _published && !_retiring && _inner is IBrowseAppUnavailableStatus status
            ? status.UnavailableStatus : null;
        public bool IsOriginalStacksReadRevoked => _published && !_retiring &&
            _inner is IBrowseOriginalStacksFilePublication { IsOriginalStacksReadRevoked: true };
        public event EventHandler? StateChanged;
        public bool IsPublicationCurrent => _published && !_retiring && _registry._hostIsCurrent()
            && OriginalInitialization is { IsCompletedSuccessfully: true }
            && _inner is { IsPublicationCurrent: true } native && IsOwnedAddress(native.Address);
        public bool CanRetireOriginalView => _close is { IsCompletedSuccessfully: true }
            && (_inner is null || _inner.CanRetireOriginalView);
        public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
        public Task? OriginalClose { get { lock (_gate) return _close; } }
        public bool OwnsContentColumn => _inner?.OwnsContentColumn == true;
        public Control OriginalNativeView
        {
            get
            {
                Dispatcher.UIThread.VerifyAccess();
                if (!IsPublicationCurrent || _initialization is not { IsCompletedSuccessfully: true } || _inner is null)
                    throw new InvalidOperationException("The original native app view is not ready for publication.");
                return _inner.OriginalNativeView;
            }
        }

        internal MountedOwnerObservation? ObserveMountedOwner(Guid tabId, string profileId)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                if (_request.Privacy != BrowserTabPrivacy.Standard || !MatchesOriginalProfile(tabId, profileId) ||
                    _inner is not { } inner) return null;
                var address = WithinOriginal(() => inner.Address);
                if (!IsExactOwnerCurrent(inner, address)) return null;
                var view = WithinOriginal(() => inner.OriginalNativeView);
                return IsExactOwnerCurrent(inner, address)
                    ? new(_binding.AppKey, _binding.RouteKind.ToString(), _binding.Factory.GetType(),
                        inner.GetType(), view) : null;
            }
        }

        internal bool MatchesOriginalProfile(Guid tabId, string profileId) =>
            _request.TabId == tabId && string.Equals(_request.ProfileId, profileId, StringComparison.Ordinal);

        internal string? ResumeClosedDraft(Guid tabId, string profileId, AppContentAddress previous)
        {
            if (!MatchesOriginalProfile(tabId, profileId) || _request.Privacy != BrowserTabPrivacy.Standard ||
                _close is not { IsCompletedSuccessfully: true } || _inner is not SpacesBrowseAppContentSession spaces ||
                !ReferenceEquals(_createdOwner, spaces) || !IsOwnedAddress(previous)) return null;
            return spaces.ResumeClosedDraft(tabId, profileId, previous);
        }

        internal (string Document, string Page, string Text)? CurrentBoardPage(Guid tabId, string profileId)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                if (!MatchesOriginalProfile(tabId, profileId) || _request.Privacy != BrowserTabPrivacy.Standard ||
                    _inner is not BoardsWritableRichDocumentBrowseAppContentSession board ||
                    !IsExactOwnerCurrent(board, WithinOriginal(() => board.Address))) return null;
                return WithinOriginal(() => board.ActiveChartHost);
            }
        }

        internal AppContentAddress? CaptureOriginalBoardCreationAddress(BrowseAppContentRequest issued)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                // The factory receives this same original request object, not an interchangeable URI
                // or a reconstructed request from another session in the same tab/profile.
                if (!ReferenceEquals(_request, issued) || !MatchesOriginalProfile(issued.TabId, issued.ProfileId) ||
                    _request.Privacy != BrowserTabPrivacy.Standard ||
                    _inner is not BoardsWritableRichDocumentBrowseAppContentSession board) return null;
                var address = WithinOriginal(() => board.CaptureBoardCreationAddress(issued));
                return address is not null && IsExactOwnerCurrent(board, address) ? address : null;
            }
        }

        internal async Task<bool> DemandOriginalBoardCreationAddressAsync(BrowseAppContentRequest issued,
            AppContentAddress canonical, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            if (CaptureOriginalBoardCreationAddress(issued) != canonical) return false;
            Task<bool> actual;
            lock (_gate)
            {
                if (_inner is not BoardsWritableRichDocumentBrowseAppContentSession board ||
                    !ReferenceEquals(_request, issued) || !IsExactOwnerCurrent(board, canonical)) return false;
                actual = WithinOriginal(() => board.DemandCapturedBoardCreationAddressAsync(issued, canonical, token));
                _ = Retain(actual);
            }
            return await actual && CaptureOriginalBoardCreationAddress(issued) == canonical;
        }

        internal bool PublishedWritableBoard(Guid tabId, string profileId, AppContentAddress admitted)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                if (!MatchesOriginalProfile(tabId, profileId) || _request.Privacy != BrowserTabPrivacy.Standard ||
                    _request.Address != admitted || _inner is not BoardsWritableRichDocumentBrowseAppContentSession board)
                    return false;
                var actual = WithinOriginal(() => board.Address);
                if (!IsExactOwnerCurrent(board, actual)) return false;
                var expected = BoardsBrowseAppContentAddress.Parse(admitted);
                var published = BoardsBrowseAppContentAddress.Parse(actual);
                return expected.Writable && (expected.IsLocalDocument
                    ? expected == published
                    : expected.IdentifiesSameFileRevision(published) && published.DocumentId.HasValue);
            }
        }

        internal bool IsOriginalSpacesQuestionSession(SpacesBrowseAppContentSession sameSpaces,
            BrowseAppContentRequest request, AppContentAddress address)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                return ReferenceEquals(_request, request) && _request.Privacy == BrowserTabPrivacy.Standard &&
                    MatchesOriginalProfile(request.TabId, request.ProfileId) && _binding.AppKey == "spaces" &&
                    _binding.RouteKind == HavenAppRouteKind.Spaces && _binding.Factory is SpacesBrowseAppContentFactory &&
                    IsExactOwnerCurrent(sameSpaces, address);
            }
        }

        internal IOriginalChatModelTarget? CaptureOriginalChatModelTarget(Guid tabId, string profileId)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                if (_request.TabId != tabId ||
                    !string.Equals(_request.ProfileId, profileId, StringComparison.Ordinal) ||
                    _inner is not SpacesBrowseAppContentSession spaces) return null;
                var address = WithinOriginal(() => spaces.Address);
                if (!IsExactOwnerCurrent(spaces, address)) return null;
                var target = WithinOriginal(spaces.CaptureSelectedChatModelTarget);
                if (!IsExactOwnerCurrent(spaces, address)) return null;
                if (target != null) return new RegisteredChatModelTarget(this, spaces, address, target, tabId, profileId);
                if (WithinOriginal(spaces.CaptureTeamModelTarget) is { } team && IsExactOwnerCurrent(spaces, address))
                    return new TeamModelTarget(this, spaces, address, team, tabId, profileId);
#if !ANDROID
                if (WithinOriginal(() => spaces.CurrentAssistantWork()) is { } page &&
                    page.OriginalSurface is { CurrentConversationBinding: { } binding } surface &&
                    IsExactOwnerCurrent(spaces, address))
                    return new AssistantModelTarget(this, spaces, address, page, binding, surface.PresentationGeneration,
                        tabId, profileId, surface.Bindings.ProfileVisible);
#endif
                return null;
            }
        }

        private sealed class RegisteredChatModelTarget(RegisteredSession owner,
            SpacesBrowseAppContentSession spaces, AppContentAddress address,
            SpacesBrowseAppContentSession.OriginalModelTarget target, Guid tabId, string profileId)
            : IOriginalChatModelTarget
        {
            public IBrowseAppContentSession OriginalSession => owner;
            public Guid? ConversationId => target.ConversationId;

            public HavenTopBarModelInfo? ReadPresentation(AuthenticatedResourceActor actor,
                HavenModelProjectionSnapshot? homeSnapshot = null)
            {
                ArgumentNullException.ThrowIfNull(actor);
                Dispatcher.UIThread.VerifyAccess();
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(owner);
                lock (owner._gate)
                {
                    if (!owner.MatchesOriginalProfile(tabId, profileId) ||
                        !string.Equals(actor.ProfileId, profileId, StringComparison.Ordinal) ||
                        !owner.IsExactOwnerCurrent(spaces, address)) return null;
                    var result = owner.WithinOriginal(() =>
                        spaces.ReadSelectedChatModelPresentation(target, actor, homeSnapshot));
                    return owner.IsExactOwnerCurrent(spaces, address) ? result : null;
                }
            }

            public HavenOS.Home.Core.IHomeModelPickerConversationSource CreateConversationPickerSource(AuthenticatedResourceActor actor)
            {
                ArgumentNullException.ThrowIfNull(actor);
                return new RegisteredConversationPickerSource(owner, spaces, address, target, tabId, profileId, actor);
            }

            public void Apply(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
            {
                Dispatcher.UIThread.VerifyAccess();
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(owner);
                lock (owner._gate)
                {
                    if (owner._request.TabId != tabId ||
                        !string.Equals(owner._request.ProfileId, profileId, StringComparison.Ordinal) ||
                        !string.Equals(actor.ProfileId, profileId, StringComparison.Ordinal) ||
                        !owner.IsExactOwnerCurrent(spaces, address)) return;
                    owner.WithinOriginal(() =>
                    {
                        spaces.ApplySelectedChatModelTarget(target, snapshot, actor);
                        return true;
                    });
                }
            }
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_initialization is not null) return _initialization;
                if (_retiring) throw new ObjectDisposedException(nameof(RegisteredSession));
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _initialization = InitializeDriverAsync(start.Task, cancellationToken);
                start.SetResult(); return _initialization;
            }
        }

        private async Task InitializeDriverAsync(Task start, CancellationToken token)
        {
            await start.ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            token = linked.Token;
            await OnUiAsync(async () =>
            {
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                var awaitingOriginalInitialization = false;
                Task? firstReportedInitialization = null;
                var observedInitializationReceipt = false;
                try
                {
                var app = await WithinOriginal(() => _registry.ResolveAsync(_binding, token));
                if (_retiring) throw new ObjectDisposedException(nameof(RegisteredSession));
                _title = app.Name; _icon = app.IconKey;
                var actual = WithinOriginal(() => _binding.Factory.CreateSession(_request));
                _createdOwner = actual;
                if (actual is not IBrowseNativeAppContentSession native)
                {
                    throw new InvalidOperationException("The registered app did not supply its actual native CUI view.");
                }
                _inner = native;
                if (native.Address != _request.Address) throw new UnauthorizedAccessException("The native app changed its admitted resource address.");
                WithinOriginal(() => { native.StateChanged += OnInnerChanged; return true; });
                _actualInitialization = Retain(WithinOriginal(() => native.InitializeAsync(token)));
                var reported = native.OriginalInitialization;
                firstReportedInitialization = reported;
                observedInitializationReceipt = true;
                if (reported is not null) _ = Retain(reported);
                if (!ReferenceEquals(_actualInitialization, reported))
                    throw new InvalidOperationException("Retain the original native initialization task.");
                awaitingOriginalInitialization = true;
                await _actualInitialization;
                awaitingOriginalInitialization = false;
                if (token.IsCancellationRequested)
                {
                    // Close/startup retirement canceled this admission after the inner owner
                    // already completed initialization. There is no publication to perform;
                    // the retained owner is closed by the normal retirement path.
                    return;
                }
                await WithinOriginal(() => _registry.ResolveAsync(_binding, token));
                if (_retiring || !native.IsPublicationCurrent || !IsOwnedAddress(native.Address))
                    throw new UnauthorizedAccessException("The original app admission changed before publication.");
                _published = true;
                PublishChanged();
                }
                catch (Exception failure)
                {
                    _published = false;
                    if (Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE") is { Length: > 0 })
                    {
                        var cause = failure is AggregateException errors ? errors.Flatten().InnerExceptions.FirstOrDefault() ?? failure : failure;
                        // Only source frame names in local development. No user content or file paths.
                        var frames = new System.Diagnostics.StackTrace(cause, false).GetFrames()
                            .Select(frame => frame.GetMethod()).Where(method => method is not null)
                            .Select(method => method!.DeclaringType?.Name + "." + method.Name).Take(12);
                        Console.Error.WriteLine("[native mount] {0} {1} {2}", _binding.AppKey, cause.GetType().Name, string.Join(" > ", frames));
                    }
                    // Keep the failed original task as diagnosis, separate from resource cleanup.
                    // Only a failure before a returned owner, or the exact acknowledged native
                    // initialization task, qualifies. Contract/publication failures stay blocking.
                    _diagnosedStartupFailure = failure is not OperationCanceledException &&
                        (_createdOwner is null || awaitingOriginalInitialization && _actualInitialization is { IsFaulted: true });
                    try
                    {
                        if (_inner is { } inner)
                        {
                            var reported = inner.OriginalInitialization;
                            if (reported is not null) _ = Retain(reported);
                            // A stable wrong (including null) receipt is the already
                            // diagnosed mismatch, not an independent receipt change.
                            // Compare with the first actual observation when available.
                            var expected = observedInitializationReceipt ? firstReportedInitialization : _actualInitialization;
                            if (_actualInitialization is not null && !ReferenceEquals(reported, expected))
                                throw new InvalidOperationException("The native initialization receipt changed during failure observation.");
                        }
                    }
                    catch (Exception observation)
                    {
                        // A broken task getter/receipt is an independent ownership failure.
                        // It must never inherit the diagnosed startup's cleanup exemption.
                        _diagnosedStartupFailure = false;
                        throw new AggregateException("Native initialization and original task observation failed.", failure, observation);
                    }
                    throw;
                }
            }).ConfigureAwait(false);
        }

        // The optional token belongs to this exact wrapper and inner owner. It is
        // never an app registration, a permission grant or a reusable bool receipt.
        private Task<IBrowseAppContentClosePreparation?>? _strongPreparation;
        private RegisteredPreparation? _activePreparation;
        private Task? _acceptedOwnerClose;

        public bool SupportsReversibleClosePreparation
        {
            get
            {
                lock (_gate)
                    return _inner is { } inner && IsExactOwnerCurrent(inner, WithinOriginal(() => inner.Address))
                        && WithinOriginal(() => inner is IBrowseAppContentClosePreparationParticipant { SupportsReversibleClosePreparation: true });
            }
        }

        private bool IsExactOwnerCurrent(IBrowseNativeAppContentSession inner, AppContentAddress address) =>
            !_retiring && _published && _close is null && _registry._hostIsCurrent()
            && _initialization is { IsCompletedSuccessfully: true }
            && ReferenceEquals(_inner, inner) && ReferenceEquals(_createdOwner, inner)
            && WithinOriginal(() => inner.IsPublicationCurrent && inner.Address == address && IsOwnedAddress(address));

        public Task<IBrowseAppContentClosePreparation?> PrepareCloseAsync(CancellationToken cancellationToken = default)
        {
            DemandExternalJoin();
            lock (_gate)
            {
                if (_strongPreparation is { } existing && (!existing.IsCompletedSuccessfully || _activePreparation is not null))
                    return existing;
                if (!SupportsReversibleClosePreparation)
                    throw new InvalidOperationException("The exact initialized native owner does not support reversible preparation.");
                var inner = _inner!;
                var attempt = new RegisteredPreparation(this, inner, WithinOriginal(() => inner.Address));
                _activePreparation = attempt;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _strongPreparation = PrepareRegisteredAsync(start.Task, attempt, cancellationToken);
                Retain(_strongPreparation); start.SetResult(); return _strongPreparation;
            }
        }

        private static bool HasUnsavedDocument(IBrowseNativeAppContentSession native)
        {
            if (native is BoardsWritableRichDocumentBrowseAppContentSession board) return board.HasPendingBoardEdits;
            if (native is not (WriteBrowseAppContentSession or DataBrowseAppContentSession or PresentBrowseAppContentSession))
                return false;
            return native.OriginalNativeView switch
            {
                Views.Pages.Write.WritePage write => write.IsDirty,
                Views.Pages.Data.DataPage data => data.IsDirty,
                Views.Pages.Present.PresentPage present => present.IsDirty,
                _ => false
            };
        }

        private async Task<IBrowseAppContentClosePreparation?> PrepareRegisteredAsync(Task start,
            RegisteredPreparation attempt, CancellationToken token)
        {
            await start.ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            token = linked.Token;
            var failures = new List<Exception>();
            try
            {
                return await OnUiAsync(async () =>
                {
                    using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                    token.ThrowIfCancellationRequested();
                    lock (_gate)
                        if (!ReferenceEquals(_activePreparation, attempt) || !IsExactOwnerCurrent(attempt.Inner, attempt.Address))
                            throw new InvalidOperationException("The exact native owner changed before preparation.");
                    var review = _registry.ReviewUnsaved;
                    var dirty = review != null && WithinOriginal(() => HasUnsavedDocument(attempt.Inner));
                    if (dirty)
                    {
                        // Ask before acquiring the editor close lease, while all
                        // original controls, save channels and recovery journals are alive.
                        if (!await review!(Title, false, token) || !IsExactOwnerCurrent(attempt.Inner, attempt.Address))
                        {
                            lock (_gate) if (ReferenceEquals(_activePreparation, attempt)) _activePreparation = null;
                            return null;
                        }
                        token.ThrowIfCancellationRequested();
                    }
                    var participant = (IBrowseAppContentClosePreparationParticipant)attempt.Inner;
                    var actual = WithinOriginal(() => participant.PrepareCloseAsync(token))
                        ?? throw new InvalidOperationException("No actual inner preparation task was returned.");
                    attempt.Preparation = actual; _ = Retain(actual);
                    try { attempt.InnerLease = await actual; }
                    catch (Exception error) { AddOriginalCauses(failures, actual, error); ThrowRegisteredCauses(failures); }
                    if (attempt.InnerLease is null)
                    {
                        if (dirty && IsExactOwnerCurrent(attempt.Inner, attempt.Address) &&
                            WithinOriginal(() => HasUnsavedDocument(attempt.Inner)))
                            await review!(Title, true, token);
                        lock (_gate) if (ReferenceEquals(_activePreparation, attempt)) _activePreparation = null;
                        return null;
                    }
                    // Register the acquired lease before inspecting any of its getters.
                    token.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        if (!ReferenceEquals(_activePreparation, attempt) || !IsExactOwnerCurrent(attempt.Inner, attempt.Address)
                            || !WithinOriginal(() => ReferenceEquals(attempt.InnerLease.Session, attempt.Inner) && attempt.InnerLease.IsCurrent))
                            throw new InvalidOperationException("The acquired preparation is foreign or no longer current.");
                    }
                    return (IBrowseAppContentClosePreparation)attempt;
                }).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                if (!failures.Any(cause => ReferenceEquals(cause, error))) failures.Add(error);
                try { await AbortRegistered(attempt).ConfigureAwait(false); }
                catch (Exception cleanup) { AddOriginalCauses(failures, attempt.Abort, cleanup); }
                ThrowRegisteredCauses(failures); throw;
            }
        }

        private sealed class RegisteredPreparation(RegisteredSession owner, IBrowseNativeAppContentSession inner,
            AppContentAddress address) : IBrowseAppContentClosePreparation
        {
            internal readonly RegisteredSession Owner = owner;
            internal readonly IBrowseNativeAppContentSession Inner = inner;
            internal readonly AppContentAddress Address = address;
            internal IBrowseAppContentClosePreparation? InnerLease;
            internal Task? Preparation, Abort;
            internal readonly List<Task> CloseSources = [];
            internal readonly List<Exception> BeginFailures = [];
            internal bool Aborting, Accepted;
            public IBrowseAppContentSession Session => Owner;
            public bool IsCurrent => Dispatcher.UIThread.CheckAccess()
                ? CheckOnOwnerThread()
                : Dispatcher.UIThread.Invoke(CheckOnOwnerThread);

            private bool CheckOnOwnerThread()
            {
                lock (Owner._gate) return Owner.IsPreparationCurrent(this);
            }
            public Task AbortAsync() { Owner.DemandExternalJoin(); return Owner.AbortRegistered(this); }
            public Task BeginClose() { Owner.DemandExternalJoin(); return Owner.BeginRegistered(this); }
        }
        private bool IsPreparationCurrent(RegisteredPreparation attempt) =>
            ReferenceEquals(_activePreparation, attempt) && !attempt.Aborting && !attempt.Accepted
            && _strongPreparation is { IsCompletedSuccessfully: true }
            && IsExactOwnerCurrent(attempt.Inner, attempt.Address)
            && attempt.InnerLease is { } inner && WithinOriginal(() => ReferenceEquals(inner.Session, attempt.Inner) && inner.IsCurrent);

        private Task AbortRegistered(RegisteredPreparation attempt)
        {
            lock (_gate)
            {
                if (attempt.Abort is { } original) return original;
                if (attempt.Accepted) throw new InvalidOperationException("An accepted native retirement cannot be rolled back.");
                attempt.Aborting = true;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                attempt.Abort = AbortRegisteredAsync(start.Task, attempt);
                Retain(attempt.Abort); start.SetResult(); return attempt.Abort;
            }
        }
        private async Task AbortRegisteredAsync(Task start, RegisteredPreparation attempt)
        {
            await start.ConfigureAwait(false);
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            if (attempt.InnerLease is { } inner)
            {
                var actual = WithinOriginal(inner.AbortAsync)
                    ?? throw new InvalidOperationException("No actual inner abort task was returned.");
                _ = Retain(actual); var failures = new List<Exception>();
                try { await actual.ConfigureAwait(false); }
                catch (Exception error) { AddOriginalCauses(failures, actual, error); }
                ThrowRegisteredCauses(failures);
            }
            lock (_gate) if (ReferenceEquals(_activePreparation, attempt)) _activePreparation = null;
        }

        private Task BeginRegistered(RegisteredPreparation attempt)
        {
            // Native prepared-close acceptance is a finite UI operation. Return its
            // actual original task; joining the asynchronous retirement remains external.
            if (!Dispatcher.UIThread.CheckAccess())
                return Dispatcher.UIThread.Invoke(() => BeginRegistered(attempt));
            lock (_gate)
            {
                if (attempt.Accepted) return _close!;
                if (!IsPreparationCurrent(attempt)) throw new InvalidOperationException("The exact registered preparation is stale or aborted.");
                // This async source executes acquisition synchronously before its first
                // await. Its original phase stays live for actual asynchronous child
                // callbacks, without leaking that phase into the external caller.
                _acceptedOwnerClose = BeginPreparedOwnerAsync(attempt);
                Retain(_acceptedOwnerClose);
                if (!attempt.Accepted)
                {
                    ThrowRegisteredCauses(attempt.BeginFailures);
                    throw new InvalidOperationException("The native owner did not accept retirement.");
                }
                _closeStartedFor = attempt.Inner;
                _retiring = true; _published = false;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = CloseDriverAsync(start.Task); start.SetResult(); return _close;
            }
        }
        private async Task BeginPreparedOwnerAsync(RegisteredPreparation attempt)
        {
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            Task? returned = null, reported = null;
            void Capture(Task task) { attempt.CloseSources.Add(task); Retain(task); attempt.Accepted = true; }
            try
            {
                returned = WithinOriginal(attempt.InnerLease!.BeginClose)
                    ?? throw new InvalidOperationException("No actual prepared inner close task was returned.");
                Capture(returned); _actualClose = returned;
            }
            catch (Exception failure) { attempt.BeginFailures.Add(failure); }
            try { reported = WithinOriginal(() => attempt.Inner.OriginalClose); if (reported is not null) Capture(reported); }
            catch (Exception observation)
            {
                attempt.BeginFailures.Add(observation);
                // Retain any original exposed by a subsequent supported observation;
                // the first getter failure remains a failure, never a clean receipt.
                try { reported = WithinOriginal(() => attempt.Inner.OriginalClose); if (reported is not null) Capture(reported); }
                catch (Exception recoveryObservation) { attempt.BeginFailures.Add(recoveryObservation); }
            }
            if (!ReferenceEquals(returned, reported))
                attempt.BeginFailures.Add(new InvalidOperationException("Retain the same actual prepared inner close task."));
            var failures = new List<Exception>(attempt.BeginFailures);
            foreach (var actual in attempt.CloseSources.Distinct())
                try { await actual.ConfigureAwait(false); } catch (Exception error) { AddOriginalCauses(failures, actual, error); }
            ThrowRegisteredCauses(failures);
        }
        private static void AddOriginalCauses(List<Exception> failures, Task? actual, Exception caught)
        {
            foreach (var cause in actual?.Exception is { } raw ? raw.InnerExceptions : [caught])
                if (!failures.Any(prior => ReferenceEquals(prior, cause))) failures.Add(cause);
        }
        private static void ThrowRegisteredCauses(List<Exception> failures)
        {
            if (failures.Count > 0) throw new AggregateException("Actual registered preparation, abort or close did not settle cleanly.", failures);
        }

        public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
        {
            DemandExternalJoin();
            lock (_gate)
            {
                if (_close is not null) return _preparation ??= Task.FromResult(false);
                if (_preparation is not null && !_preparation.IsCompletedSuccessfully) return _preparation;
                if (_activePreparation is not null) return Task.FromResult(false);
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _preparation = PrepareDriverAsync(start.Task, cancellationToken);
                start.SetResult(); return _preparation;
            }
        }

        private async Task<bool> PrepareDriverAsync(Task start, CancellationToken token)
        {
            await start.ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            token = linked.Token;
            if (SupportsReversibleClosePreparation)
            {
                var lease = await PrepareCloseAsync(token).ConfigureAwait(false);
                if (lease is null) return false;
                // A bool caller cannot own a retained token. Join its real abort
                // before reporting compatibility success, leaving edits admitted.
                await lease.AbortAsync().ConfigureAwait(false);
                return true;
            }
            return await OnUiAsync(async () =>
            {
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                token.ThrowIfCancellationRequested();
                if (_retiring || OriginalInitialization is { IsCompleted: false }) return false;
                if (_inner is not { } native) return true;
                if (_registry.ReviewUnsaved is { } review && WithinOriginal(() => HasUnsavedDocument(native)) &&
                    !await review(Title, false, token)) return false;
                if (_retiring || !ReferenceEquals(native, _inner)) return false;
                var actual = WithinOriginal(() => native.TryPrepareToCloseAsync(token));
                _ = Retain(actual);
                return await actual;
            }).ConfigureAwait(false);
        }

        public Task CloseAndDrainAsync()
        {
            DemandExternalJoin();
            lock (_gate)
            {
                if (_close is not null) return _close;
                _retiring = true; _published = false;
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = CloseDriverAsync(start.Task); start.SetResult(); return _close;
            }
        }

        private async Task CloseDriverAsync(Task start)
        {
            await start.ConfigureAwait(false);
            await OnUiAsync(async () =>
            {
                var failures = new List<Exception>();
                async Task Join(Task? task)
                {
                    if (task is null) return;
                    try { await task; }
                    catch (Exception error)
                    {
                        if (!_diagnosedStartupFailure ||
                            !ReferenceEquals(task, _initialization) && !ReferenceEquals(task, _actualInitialization))
                            AddOriginalCauses(failures, task, error);
                    }
                }
                try { WithinOriginal(() => { _lifetime.Cancel(); return true; }); }
                catch (Exception error) { failures.Add(error); }
                // The owner's close cancels its lifetime. Joining initialization or save work
                // before starting that close can wait forever on the cancellation we withheld.
                BeginOwnerClose();
                await Join(_preparation);
                await Join(_strongPreparation);
                if (_activePreparation is { Accepted: false } abandoned)
                {
                    try { await Join(AbortRegistered(abandoned)); }
                    catch (Exception error) { AddOriginalCauses(failures, abandoned.Abort, error); }
                }
                await Join(_initialization);
                // A factory already entering acquisition when retirement began may publish
                // its owner late. It is still retained and must receive its original close.
                BeginOwnerClose();
                if (_inner is { } native)
                    try { WithinOriginal(() => { native.StateChanged -= OnInnerChanged; return true; }); }
                    catch (Exception error) { failures.Add(error); }
                Task[] originals; lock (_gate) originals = _actualTasks.Concat(_acceptedOwnerClose is { } accepted ? [accepted] : []).Distinct().ToArray();
                foreach (var actual in originals) await Join(actual);
                try { _lifetime.Dispose(); } catch (Exception error) { failures.Add(error); }
                if (failures.Count > 0) throw new AggregateException("Native app initialization or retirement did not complete cleanly.", failures);

                void BeginOwnerClose()
                {
                    if (_createdOwner is not { } owner || ReferenceEquals(_closeStartedFor, owner)) return;
                    _closeStartedFor = owner;
                    var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Retain(CloseOwnerAsync(begin.Task, owner)); begin.SetResult();
                }
            }).ConfigureAwait(false);
        }

        private async Task CloseOwnerAsync(Task start, IBrowseAppContentSession owner)
        {
            await start;
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            List<Exception> failures = [];
            HashSet<Task> originals = [];
            void Capture(Task actual) { originals.Add(Retain(actual)); }
            try
            {
                _actualClose = WithinOriginal(owner.CloseAndDrainAsync); Capture(_actualClose);
                var reported = owner.OriginalClose;
                if (reported is not null) Capture(reported);
                if (!ReferenceEquals(_actualClose, reported))
                    throw new InvalidOperationException("Retain the original native close task.");
            }
            catch (Exception error)
            {
                failures.Add(error);
                // A throwing callback can still have acquired and published owner work.
                try { if (owner.OriginalClose is { } reported) Capture(reported); }
                catch (Exception observation) { failures.Add(observation); }
            }
            foreach (var actual in originals)
                try { await actual; } catch (Exception error) { AddOriginalCauses(failures, actual, error); }
            if (failures.Count > 0) throw new AggregateException("The native owner's original close did not settle cleanly.", failures);
        }

        private void OnInnerChanged(object? sender, EventArgs args)
        {
            if (!_published || _retiring || !ReferenceEquals(sender, _inner)) return;
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            PublishChanged();
        }

        private void PublishChanged()
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Retain(completion.Task);
            try
            {
                if (_inner is null || !IsOwnedAddress(_inner.Address))
                    throw new UnauthorizedAccessException("The native owner changed its admitted app namespace or authority.");
                WithinOriginal(() => { StateChanged?.Invoke(this, EventArgs.Empty); return true; });
                if (!IsOwnedAddress(_inner.Address))
                    throw new UnauthorizedAccessException("The native owner changed its admitted app during publication.");
                completion.SetResult();
            }
            catch (Exception error) { _published = false; completion.SetException(error); throw; }
        }

        private bool IsOwnedAddress(AppContentAddress address) => address.Namespace == AppContentNamespace.NativeApp
            && address.Authority == _request.Address.Authority;
        private T WithinOriginal<T>(Func<T> callback) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, callback);
        private void DemandExternalJoin() => CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        private Task Retain(Task original)
        {
            ArgumentNullException.ThrowIfNull(original);
            lock (_gate)
            {
                _actualTasks.RemoveWhere(actual => actual.IsCompletedSuccessfully);
                _actualTasks.Add(original);
            }
            return original;
        }

        private static async Task OnUiAsync(Func<Task> action)
        {
            if (Dispatcher.UIThread.CheckAccess()) { await action(); return; }
            var actual = await Dispatcher.UIThread.InvokeAsync<Task>(action).GetTask();
            await actual.ConfigureAwait(false);
        }
        private static async Task<T> OnUiAsync<T>(Func<Task<T>> action)
        {
            if (Dispatcher.UIThread.CheckAccess()) return await action();
            var actual = await Dispatcher.UIThread.InvokeAsync<Task<T>>(action).GetTask();
            return await actual.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds the real native-app registration set shared by the production host
    /// (<c>App.ConfigureOriginalWindowsHomeRegistrations</c>) and the routing regression.
    /// Chat is NOT registered directly: the Home launch route helper
    /// (<see cref="HomeLaunchRouteResolver"/>) canonicalizes the real Chat catalogue identity to the
    /// canonical Spaces Chat resource (<see cref="SpaceRegistry.ChatSpaceId"/>) BEFORE strict native
    /// admission, so it flows through the real Spaces registration. Every registration here keeps its
    /// genuine catalogue identity (id/key from <see cref="BuiltInModeSeed"/>); no unrelated app is made
    /// available, so unregistered modes stay refused.
    /// </summary>
    internal static class NativeAppContentRegistrations
    {
        private static readonly ModeDefinition Files = BuiltInModeSeed.Modes.Single(mode => mode.Key == "files");
        private static readonly ModeDefinition Spaces = BuiltInModeSeed.Modes.Single(mode => mode.Key == "spaces");
        private static readonly ModeDefinition Dev = BuiltInModeSeed.Modes.Single(mode => mode.Key == "dev");
        private static readonly ModeDefinition Boards = BuiltInModeSeed.Modes.Single(mode => mode.Key == "boards");
        private static readonly ModeDefinition Canvas = BuiltInModeSeed.Modes.Single(mode => mode.Key == "canvas");
        private static readonly ModeDefinition Write = BuiltInModeSeed.Modes.Single(mode => mode.Key == "write");
        private static readonly ModeDefinition Mesh = BuiltInModeSeed.Modes.Single(mode => mode.Key == "mesh");
        private static readonly ModeDefinition Games = BuiltInModeSeed.Modes.Single(mode => mode.Key == "games");
        private static readonly ModeDefinition Present = BuiltInModeSeed.Modes.Single(mode => mode.Key == "present");
        private static readonly ModeDefinition Flow = BuiltInModeSeed.Modes.Single(mode => mode.Key == "flow");
        private static readonly ModeDefinition Cards = BuiltInModeSeed.Modes.Single(mode => mode.Key == "cards");

        public static IEnumerable<NativeAppContentRegistration> Build(
            IBrowseAppContentFactory files,
            IBrowseAppContentFactory spaces,
            IBrowseAppContentFactory build,
            IBrowseAppContentFactory? boards = null,
            IBrowseAppContentFactory? canvas = null) => Build(files, spaces, build, boards, canvas, null);

        // Keep the original five-argument CLR entrypoint; native composition supplies Present explicitly.
        public static IEnumerable<NativeAppContentRegistration> Build(
            IBrowseAppContentFactory files, IBrowseAppContentFactory spaces, IBrowseAppContentFactory build,
            IBrowseAppContentFactory? boards, IBrowseAppContentFactory? canvas, IBrowseAppContentFactory? present)
            => Build(files, spaces, build, boards, canvas, present, null, null);

        public static IEnumerable<NativeAppContentRegistration> Build(
            IBrowseAppContentFactory files, IBrowseAppContentFactory spaces, IBrowseAppContentFactory build,
            IBrowseAppContentFactory? boards, IBrowseAppContentFactory? canvas, IBrowseAppContentFactory? present,
            IBrowseAppContentFactory? write, IBrowseAppContentFactory? mesh)
            => Build(files, spaces, build, boards, canvas, present, write, mesh, null);

        public static IEnumerable<NativeAppContentRegistration> Build(
            IBrowseAppContentFactory files, IBrowseAppContentFactory spaces, IBrowseAppContentFactory build,
            IBrowseAppContentFactory? boards, IBrowseAppContentFactory? canvas, IBrowseAppContentFactory? present,
            IBrowseAppContentFactory? write, IBrowseAppContentFactory? mesh, IBrowseAppContentFactory? games)
            => Build(files, spaces, build, boards, canvas, present, write, mesh, games, null, null);

        // Flow/Cards factories are supplied by their owning lane when their host pages land
        // (contract in lane 04 receipt); null keeps those catalogue identities truthfully
        // unavailable instead of inventing a launchable surface.
        public static IEnumerable<NativeAppContentRegistration> Build(
            IBrowseAppContentFactory files, IBrowseAppContentFactory spaces, IBrowseAppContentFactory build,
            IBrowseAppContentFactory? boards, IBrowseAppContentFactory? canvas, IBrowseAppContentFactory? present,
            IBrowseAppContentFactory? write, IBrowseAppContentFactory? mesh, IBrowseAppContentFactory? games,
            IBrowseAppContentFactory? flow, IBrowseAppContentFactory? cards)
        {
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(spaces);
            ArgumentNullException.ThrowIfNull(build);
            NativeAppContentRegistration[] registered =
            [
                new(Files.Id, Files.Key, HavenAppRouteKind.Files, files),
                new(Spaces.Id, Spaces.Key, HavenAppRouteKind.Spaces, spaces),
                new(Dev.Id, Dev.Key, HavenAppRouteKind.Dev, build),
            ];
            List<NativeAppContentRegistration> result = [.. registered];
            if (boards is not null) result.Add(new(Boards.Id, Boards.Key, HavenAppRouteKind.ModeWorkspace, boards));
            if (canvas is not null) result.Add(new(Canvas.Id, Canvas.Key, HavenAppRouteKind.ModeWorkspace, canvas));
            if (present is not null) result.Add(new(Present.Id, Present.Key, HavenAppRouteKind.ModeWorkspace, present));
            if (write is not null) result.Add(new(Write.Id, Write.Key, HavenAppRouteKind.Write, write));
            if (mesh is not null) result.Add(new(Mesh.Id, Mesh.Key, HavenAppRouteKind.Mesh, mesh));
            if (games is not null) result.Add(new(Games.Id, Games.Key, HavenAppRouteKind.ModeWorkspace, games));
            if (flow is not null) result.Add(new(Flow.Id, Flow.Key, HavenAppRouteKind.ModeWorkspace, flow));
            if (cards is not null) result.Add(new(Cards.Id, Cards.Key, HavenAppRouteKind.ModeWorkspace, cards));
            return result;
        }
    }
}
