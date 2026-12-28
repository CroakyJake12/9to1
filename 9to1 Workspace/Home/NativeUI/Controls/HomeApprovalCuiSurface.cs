using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using HomePermissionTrustService = HavenOS.Home.PermissionsTrustNotifications.HomePermissionTrustService;
using HomePermissionManagementSnapshot = HavenOS.Home.PermissionsTrustNotifications.HomePermissionManagementSnapshot;
using HomePermissionCallerIdentity = HavenOS.Home.PermissionsTrustNotifications.HomePermissionCallerIdentity;
using HomePermissionOperationResult = HavenOS.Home.PermissionsTrustNotifications.HomePermissionOperationResult;
using HomeApprovalChoice = HavenOS.Home.PermissionsTrustNotifications.HomeApprovalChoice;
using HomeTrustGrantOptions = HavenOS.Home.PermissionsTrustNotifications.HomeTrustGrantOptions;
using HomeTemporaryGrantFallback = HavenOS.Home.PermissionsTrustNotifications.HomeTemporaryGrantFallback;
using HomePermissionRequest = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest;
using HomePermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;
using HomePermissionRequestState = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState;

namespace HavenOS.Home.NativeUI;

/// <summary>Trusted native Home front door. These decisions are never exposed as app/AI actions.
/// The displayed request digest and actual OS-profile session are rechecked before each decision.</summary>
public class HomeApprovalCuiSurface(HomeCoreRuntime runtime, HomeLocalProfileIdentity profiles,
    HomePermissionTrustService permissions) : UserControl, IDisposable, IAsyncDisposable
{
    private readonly CuiViewModel _model = new();
    private readonly CuiSceneHost _host = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private AuthenticatedResourceActor? _actor;
    private HomePermissionManagementSnapshot? _snapshot;
    private int _requestIndex;
    private int _grantIndex;
    private int _blockedIndex;
    private string? _shownDigest;
    private string? _warningRequest;
    private long _originalWarningGeneration;
    private HomeApprovalWarningFrame? _originalPublishedWarningFrame;
    private const string OriginalTrustWarningText = "Always Trust can allow this caller to read, modify or destroy user data within the displayed action and scope without asking again. Review the caller and affected objects carefully. You can go back without granting trust, and revoke granted trust below.";

    /// <summary>Optional maintained native-window observation source. Missing support refuses the
    /// warning audit. This does not create a platform producer or transfer Home authority.</summary>
    public HomeApprovalOriginalWarningPresentationSource? OriginalWarningPresentationSource { get; init; }
    internal Func<bool>? OriginalOwnerAdmissionCurrent { get; init; }
    public CakeOS.Cui.Themes.CuiThemePreferenceContext? ThemePreference { get; init; }
    internal string? InlineRequestId { get; init; }
    internal bool IsForActor(AuthenticatedResourceActor actor) => _actor == actor;
    internal bool IsLibraryReview { get; init; }
    internal string? LibrarySelection { get; init; }
    private bool _showDetails;
    private bool _keepPreview;

    private void SetDetails(bool show)
    {
        _showDetails = show;
        SetOriginalModel("ShowDetails", show);
        SetOriginalModel("DetailsLabel", show ? "Hide details" : "Details");
        SetOriginalModel("ShowPreview", _keepPreview || show);
    }
    /// <summary>Embedded review controls must never advance to an unrelated
    /// pending request after the host operation has been decided.</summary>
    public bool FocusedReviewOnly { get; init; }
    private string? _focusedReviewId;
    private bool InlinePresentation => FocusedReviewOnly || InlineRequestId is not null;
    internal Func<bool>? DismissOriginalGitEnrollment { get; init; }
    internal bool IsPendingInlineGitEnrollment(string requestId)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (InlineRequestId != requestId || _actor is not { } actor ||
            CurrentRequest is not { } request || request.RequestId != requestId ||
            request.State != HomePermissionRequestState.PendingApproval ||
            request.Scope is not { TargetAppId: "dev", ActionName: HomeDeveloperGitEnrollmentReview.ActionId,
                IncludesAllObjects: false, Objects.Count: 1 } ||
            !request.Policy.RequiresPerActionApproval || !request.Caller.IsVerified ||
            request.Caller.CallerId != actor.ActorId || request.Caller.Origin != actor.ProfileId ||
            request.Caller.IdentityVersion != actor.AuthenticationRevision ||
            request.Impact.ResourceBinding is not { SchemaVersion: 1, Scopes.Count: 1 } binding || binding.OriginalActor != actor)
            return false;
        var scope = binding.Scopes[0];
        var displayed = request.Scope.Objects[0];
        return scope.Kind == HomeDeveloperGitEnrollmentReview.ScopeKind && scope.Access == ResourceAccess.Write &&
            displayed.ObjectType == scope.Kind && displayed.ObjectId == scope.Id;
    }
    public void DemandExternalOriginalRetirementJoin() => CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
    private volatile bool _disposed;
    private readonly object _originalSync = new();
    private readonly List<OriginalOperation> _originalOperations = [];
    private Task? _originalInitialization;
    private Task? _originalClose;

    private sealed class DecisionWait(string requestId, AuthenticatedResourceActor actor)
    {
        internal string RequestId { get; } = requestId;
        internal AuthenticatedResourceActor Actor { get; } = actor;
        internal TaskCompletionSource<HomeNativeApprovalDecisionObservation> Signal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<HomeNativeApprovalDecisionObservation> Original = null!;
        internal DecisionDispatch? OriginalDispatch;
        internal bool ExpectedWaitCancellation;
        internal List<OperationCanceledException> OwnGuardCancellations { get; } = [];
    }
    private sealed class DecisionDispatch(string requestId, AuthenticatedResourceActor? actor)
    {
        internal string RequestId { get; } = requestId;
        internal AuthenticatedResourceActor? Actor { get; } = actor;
        internal Task Original = null!;
        internal Task Settlement = null!;
        internal Task? Source;
        internal Exception? Failure;
        internal bool OwnerPreBodyCancellation;
        internal HomeNativeApprovalDecisionObservation? Observation;
    }
    private readonly List<DecisionWait> _decisionWaits = [];
    private readonly List<DecisionDispatch> _decisionDispatches = [];
    private readonly Dictionary<string, HomeNativeApprovalDecisionObservation> _settledDecisions = new(StringComparer.Ordinal);

    internal bool HasOriginalSettledDecision(string requestId)
    { lock (_originalSync) return _settledDecisions.ContainsKey(requestId); }

    internal bool HasOriginalDecisionSource(string requestId)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_originalSync)
        {
            RequireOriginalCurrent(_lifetime.Token);
            return _actor is { } actor &&
                (_settledDecisions.TryGetValue(requestId, out var receipt) && receipt.Actor == actor ||
                    _decisionDispatches.Any(actual => actual.RequestId == requestId && actual.Actor == actor));
        }
    }

    // A visible button can precede its original durable display callback. Never
    // retire the scoped prompt or publish a decision while that callback owns it.
    internal bool HasOriginalGitDisplayAcknowledgement(string requestId)
    {
        Dispatcher.UIThread.VerifyAccess();
        return _originalPromptDisplay is { Original: { IsCompletedSuccessfully: true } task } frame &&
            StringComparer.Ordinal.Equals(frame.Request.RequestId, requestId) &&
            task.Result is { Succeeded: true, Code: "HOME_PROMPT_DISPLAY_ACKNOWLEDGED" } &&
            IsOriginalPromptVisiblyMounted(frame);
    }

    internal bool IsPendingStacksBuildRead(string requestId)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_originalSync)
            return _snapshot?.PendingRequests.Any(request => request.RequestId == requestId &&
                request.Scope is { TargetAppId: "dev", ActionName: "dev.project.stacks-virtual.read" }) == true;
    }

    /// <summary>Observation only, over this actual surface's settled CUI decision. Opening,
    /// focusing, cancellation and window closure cannot manufacture a decision or grant.</summary>
    internal Task<HomeNativeApprovalDecisionObservation> ObserveOriginalDecisionAsync(string requestId, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DecisionWait wait;
        lock (_originalSync)
        {
            RequireOriginalCurrent(token);
            var actor = _actor ?? throw new UnauthorizedAccessException("The original Home review actor is unavailable.");
            _decisionWaits.RemoveAll(item => item.Original.IsCompletedSuccessfully || item.ExpectedWaitCancellation && item.Original.IsCanceled);
            if (_decisionWaits.Count >= 128) throw new InvalidOperationException("Join original Home decision observations before another wait.");
            var pending = _snapshot?.PendingRequests.Any(item => item.RequestId == requestId) == true;
            _settledDecisions.TryGetValue(requestId, out var observed);
            if (observed is not null && observed.Actor != actor)
                throw new UnauthorizedAccessException("The original Home decision belongs to another actor.");
            // Capture the actual published dispatch under the same lock as its
            // settlement. Its refresh may already have removed the pending row.
            // A failed settled source must not turn into a generic focus refusal.
            var dispatch = observed is null ? _decisionDispatches.LastOrDefault(actual =>
                actual.RequestId == requestId && actual.Actor == actor && (!pending || !actual.Settlement.IsCompleted)) : null;
            if (observed is null && !pending && dispatch is null)
                throw new InvalidOperationException("The exact request is not owned by this original review surface.");
            wait = new(requestId, actor) { OriginalDispatch = dispatch };
            wait.Original = WaitForOriginalDecisionAsync(start.Task, wait, token);
            _decisionWaits.Add(wait);
            if (observed is not null)
                wait.Signal.TrySetResult(observed);
        }
        start.SetResult();
        return wait.Original;
    }

    private async Task<HomeNativeApprovalDecisionObservation> WaitForOriginalDecisionAsync(Task start, DecisionWait wait, CancellationToken caller)
    {
        await start.ConfigureAwait(false);
        using var originalPhase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
        var source = wait.OriginalDispatch is { } originalDispatch
            ? ObserveOriginalDispatchAsync(originalDispatch, linked.Token) : wait.Signal.Task.WaitAsync(linked.Token);
        HomeNativeApprovalDecisionObservation observed;
        try { observed = await source.ConfigureAwait(false); }
        catch (Exception error)
        {
            // Only this exact canceled wait is benign on retirement. An actual decision/profile
            // task fault (including faulted OCE) is retained independently and remains a failure.
            wait.ExpectedWaitCancellation = source.IsCanceled;
            ExceptionDispatchInfo.Capture(OriginalDecisionFailure(source, error)).Throw();
            throw;
        }
        void DemandWaitCurrent()
        {
            try { RequireOriginalCurrent(linked.Token); }
            catch (OperationCanceledException error)
            {
                if (error.CancellationToken != linked.Token || !linked.Token.IsCancellationRequested)
                    throw new AggregateException("The original Home wait guard faulted outside its cancellation lifetime.", error);
                wait.OwnGuardCancellations.Add(error);
                wait.ExpectedWaitCancellation = true; throw;
            }
        }
        DemandWaitCurrent();
        var originals = new CloudflareOriginalTaskLedger();
        originals.BindOriginalOwner(this);
        originals.BindOriginalCallerCallback(body => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
            () => { DemandWaitCurrent(); body(); return true; }));
        var actorSource = originals.RunToOriginalSettlementAsync(() => originals.AwaitAsync(originals.Invoke(() =>
            profiles.GetCurrentAsync(body => originals.Invoke(() => { DemandWaitCurrent(); body(); return true; }),
                actual => { _ = originals.Track(actual); }, linked.Token).AsTask())));
        AuthenticatedResourceActor? current;
        try { current = await actorSource.ConfigureAwait(false); }
        catch (Exception error)
        {
            // The existing ledger envelopes synchronous callback OCEs. Requalify ONLY the
            // complete actual error graph of exceptions issued by our direct own guard.
            // Any mixed source/cleanup/foreign/opaque failure remains a genuine fault.
            if (wait.OwnGuardCancellations.Count > 0 &&
                IsOnlyOwnGuardCancellation(actorSource.Exception ?? error, wait.OwnGuardCancellations))
            {
                ExceptionDispatchInfo.Capture(wait.OwnGuardCancellations[0]).Throw();
                throw;
            }
            if (actorSource.IsCanceled && error is OperationCanceledException canceled && canceled.CancellationToken == linked.Token)
                wait.ExpectedWaitCancellation = true;
            var failure = OriginalDecisionFailure(actorSource, error);
            if (!wait.ExpectedWaitCancellation && failure is OperationCanceledException)
                failure = new AggregateException("The original Home actor source canceled outside the decision wait lifetime.", failure);
            ExceptionDispatchInfo.Capture(failure).Throw(); throw;
        }
        DemandWaitCurrent();
        if (current != wait.Actor || observed.Actor != wait.Actor)
            throw new UnauthorizedAccessException("The original Home decision actor changed before observation.");
        return observed;
    }

    private static async Task<HomeNativeApprovalDecisionObservation> ObserveOriginalDispatchAsync(
        DecisionDispatch actual, CancellationToken token)
    {
        var wait = actual.Settlement.WaitAsync(token);
        try { await wait.ConfigureAwait(false); }
        catch (Exception error)
        {
            // Cancellation belongs to this observer only when its own wait was
            // canceled. The actual dispatch remains in independent close custody.
            if (wait.IsCanceled && token.IsCancellationRequested && !actual.Settlement.IsCanceled && !actual.Settlement.IsFaulted)
                throw;
            var failure = OriginalDecisionFailure(actual.Settlement, error);
            if (failure is OperationCanceledException)
                failure = new AggregateException("The actual Home decision settlement canceled outside its observer wait.", failure);
            ExceptionDispatchInfo.Capture(failure).Throw(); throw;
        }
        if (actual.Failure is { } originalFailure)
        {
            if (originalFailure is OperationCanceledException)
                throw new AggregateException("The actual Home decision source faulted with a cancellation exception.", originalFailure);
            ExceptionDispatchInfo.Capture(originalFailure).Throw();
        }
        return actual.Observation
            ?? throw new InvalidOperationException("The original Home decision settled without its actual observation.");
    }

    private static bool IsOnlyOwnGuardCancellation(Exception error, IReadOnlyList<OperationCanceledException> issued)
        => error is AggregateException aggregate
            ? aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(inner => IsOnlyOwnGuardCancellation(inner, issued))
            : issued.Any(original => ReferenceEquals(original, error));

    private static Exception OriginalDecisionFailure(Task? actual, Exception observed)
    {
        if (actual?.Exception is { } failures)
        {
            var errors = failures.InnerExceptions.Select(error => error is OperationCanceledException
                ? new AggregateException("The original Home decision source faulted with a cancellation exception.", error) : error).ToArray();
            return errors.Length == 1 ? errors[0] : new AggregateException("The original Home decision source failed.", errors);
        }
        return actual is null && observed is OperationCanceledException
            ? new AggregateException("The original Home decision callback synchronously faulted.", observed) : observed;
    }

    private bool _originalMountObserversAttached;
    private Control? _originalObservedPromptRoot;
    private WindowBase? _originalObservedPromptWindow;
    private string? _originalPublishedPromptDigest;
    private OriginalPromptDisplay? _originalPromptDisplay;
    private Exception? _originalMountAcquisitionError;

    private sealed class OriginalPromptDisplay(HomePermissionRequest request, string digest,
        Control root, WindowBase window)
    {
        internal HomePermissionRequest Request { get; } = request;
        internal string Digest { get; } = digest;
        internal Control Root { get; } = root;
        internal WindowBase Window { get; } = window;
        internal Task<HomePermissionOperationResult?>? Original;
        internal Task<HomePermissionOperationResult>? Acknowledgement;
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return RunOriginal(InitializeOriginalCoreAsync, static _ => true, cancellationToken,
            original => _originalInitialization = original, () => _originalInitialization as Task<bool>);
    }

    private async Task InitializeOriginalCoreAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireOriginalCurrent(cancellationToken);
        AttachOriginalMountObservers();
        Content = _host;
        RequireOriginalCurrent(cancellationToken);
        SetOriginalModel("Minutes", "15");
        SetOriginalModel("Actions", "5");
        SetOriginalModel("RetainTrust", false);
        SetOriginalModel("Status", "Checking Home permissions…");
        using var stream = typeof(HomeApprovalCuiSurface).Assembly.GetManifestResourceStream(!InlinePresentation
            ? "HavenOS.Home.NativeUI.Resources.Cui.HomeApprovals.cui"
            : "HavenOS.Home.NativeUI.Resources.Cui.HomeInlineApproval.cui")
            ?? throw new InvalidDataException("The canonical Home permissions scene is missing.");
        using var reader = new StreamReader(stream);
        var sceneText = await reader.ReadToEndAsync(cancellationToken);
        RequireOriginalCurrent(cancellationToken);
        var document = new CuiRichParser().Parse(sceneText);
        RequireOriginalCurrent(cancellationToken);
        var availability = await _host.ShowAsync(new("home.permissions", "Permissions", "Home", document,
            _model, new Decisions(this), new Readiness(this))
        {
            ThemePreference = ThemePreference,
            // One coalesced initialization owns this fresh host. This only refuses retired UI publication.
            IsPublicationCurrent = () => !_disposed && !_lifetime.IsCancellationRequested
        }, cancellationToken);
        RequireOriginalCurrent(cancellationToken);
        if (availability.State == CuiSceneAvailabilityState.Ready) await RefreshAsync(cancellationToken);
    }

    /// <summary>Navigation only. Selecting a displayed request does not approve, trust or begin execution.</summary>
    public Task<bool> FocusRequestAsync(string requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        return RunOriginal(token => FocusRequestOriginalCoreAsync(requestId, null, token),
            static original => ((Task<bool>)original).GetAwaiter().GetResult(), cancellationToken);
    }

    /// <summary>Navigation from an actor-bound observation must not bind to a different
    /// profile during delayed initialization. This remains navigation, never approval.</summary>
    public Task<bool> FocusRequestAsync(string requestId, AuthenticatedResourceActor expectedActor,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(expectedActor);
        return RunOriginal(token => FocusRequestOriginalCoreAsync(requestId, expectedActor, token),
            static original => ((Task<bool>)original).GetAwaiter().GetResult(), cancellationToken);
    }

    private async Task<bool> FocusRequestOriginalCoreAsync(string requestId,
        AuthenticatedResourceActor? expectedActor, CancellationToken cancellationToken)
    {
        RequireOriginalCurrent(cancellationToken);
        if (_actor is null || expectedActor is not null && _actor != expectedActor) return false;
        if (FocusedReviewOnly)
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RequireOriginalCurrent(cancellationToken);
                _focusedReviewId = null;
                if (_snapshot is not null) Update();
            });
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RequireOriginalCurrent(cancellationToken);
            if (_snapshot is null || expectedActor is not null && _actor != expectedActor) return false;
            var index = Array.FindIndex(_snapshot.PendingRequests.ToArray(), item => item.RequestId == requestId);
            if (index < 0) return false;
            if (expectedActor is not null && _snapshot.PendingRequests[index].Impact.ResourceBinding?.OriginalActor != expectedActor)
                return false;
            if (FocusedReviewOnly) _focusedReviewId = requestId;
            _requestIndex = index;
            Update();
            return true;
        });
    }

    private ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
        new(RunOriginal(token => CheckOriginalCoreAsync(token),
            static original => ((Task<CuiSceneAvailability>)original).GetAwaiter().GetResult(), cancellationToken));

    private async Task<CuiSceneAvailability> CheckOriginalCoreAsync(CancellationToken cancellationToken)
    {
        RequireOriginalCurrent(cancellationToken);
        var actor = await profiles.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        if (actor is null) return new(CuiSceneAvailabilityState.Unavailable, "HomeProfileUnavailable", "Open Home to recover this operating-system profile.");
        var snapshot = await runtime.StartAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in new[] { "home.core", "home.state", "permissions.trust" })
            if (!snapshot.Services.Any(service => service.ServiceId == id && service.IsAvailable &&
                service.State == HomeServiceLifecycleState.Ready && service.ContractVersion.Major == HomeCoreServiceCatalog.CurrentContractVersion.Major &&
                service.ContractVersion.Minor >= HomeCoreServiceCatalog.CurrentContractVersion.Minor))
                return new(CuiSceneAvailabilityState.Unavailable, "HomePermissionsUnavailable", "Home permissions are unavailable or need repair. Existing data was preserved.");
        await permissions.GetSnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (actor != await profiles.GetCurrentAsync(cancellationToken).ConfigureAwait(false))
            return new(CuiSceneAvailabilityState.Unavailable, "HomeProfileChanged", "The Home profile changed. Reopen permissions.");
        RequireOriginalCurrent(cancellationToken);
        _actor = actor;
        return new(CuiSceneAvailabilityState.Ready, "HomePermissionsReady", "Home permissions are ready.");
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await permissions.GetSnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RequireOriginalCurrent(cancellationToken);
            _snapshot = snapshot;
            _requestIndex = Clamp(_requestIndex, snapshot.PendingRequests.Count);
            _grantIndex = Clamp(_grantIndex, snapshot.Grants.Count);
            _blockedIndex = Clamp(_blockedIndex, snapshot.BlockedCallerIds.Count);
            Update();
        });
    }

    private string? _foregroundDecisionPresentationRequest;
    internal void SelectOriginalDecisionPresentation(string? requestId)
    {
        Dispatcher.UIThread.VerifyAccess();
        _foregroundDecisionPresentationRequest = requestId;
        SetOriginalModel("ShowManagementChrome", !IsForegroundHudReview(CurrentRequest));
    }

    private static bool IsHudAttachReview(HomePermissionRequest? request) =>
        request?.Scope is { TargetAppId: "games", ActionName: HomeGamesHudAttachmentIntent.HomeAction,
            IncludesAllObjects: false, Objects: [var target] }
        && target.ObjectType == HomeGamesHudAttachmentIntent.RequiredResourceKind;

    private bool IsForegroundHudReview(HomePermissionRequest? request) =>
        request is not null && request.RequestId == _foregroundDecisionPresentationRequest
        && IsHudAttachReview(request);

    private void Update()
    {
        RequireOriginalCurrent(_lifetime.Token);
        _originalPublishedPromptDigest = null;
        _originalPublishedWarningFrame = null;
        _originalWarningGeneration = checked(_originalWarningGeneration + 1);
        var snapshot = _snapshot!;
        var request = CurrentRequest;
        var hudAttach = IsHudAttachReview(request);
        SetOriginalModel("ShowManagementChrome", !IsForegroundHudReview(request));
        var grant = snapshot.Grants.Count == 0 ? null : snapshot.Grants[_grantIndex];
        var digest = request is null ? null : Digest(request);
        if (_shownDigest != digest) _showDetails = false;
        _shownDigest = digest;
        if (request?.RequestId != _warningRequest) _warningRequest = null;
        SetOriginalModel("HudAttachReview", hudAttach);
        SetOriginalModel("ShowGeneralReviewDetails", !hudAttach);
        SetOriginalModel("Status", hudAttach ? "Review the files below. Approval applies only to this attachment."
            : !InlinePresentation ? "Review the caller, action and affected objects before deciding." : "");
        SetOriginalModel("PendingCount", $"Pending requests: {snapshot.PendingRequests.Count}");
        SetOriginalModel("HasPending", request is not null);
        var workforce = request?.Scope is { TargetAppId: "dev", ActionName: "dev.workforce.apply" or "dev.workforce.publish" }
            or { TargetAppId: "games", ActionName: "games.workforce.scene" };
        SetOriginalModel("Caller", request is null ? "" : "Requested by " +
            (workforce && request.Caller.CallerId == _actor?.ActorId
                ? request.Scope.TargetAppId == "dev" ? "Build Workforce" : "Games Workforce" : CallerName(request.Caller)));
        SetOriginalModel("Identity", request is null ? "" : "Caller identity: " + request.Caller.CallerId +
            (request.Caller.Origin is { } origin ? " — origin: " + origin : "") +
            (request.Caller.IdentityVersion is { } version ? " — identity version: " + version : ""));
        SetOriginalModel("Target", request is null ? "" : "Target app: " + request.Scope.TargetAppId);
        var connectGit = request?.Scope is { TargetAppId: "dev", ActionName: HomeDeveloperGitEnrollmentReview.ActionId };
        var fileAction = request?.Scope is { TargetAppId: "files" } files ? FilesReviewLabel(files.ActionName) : null;
        SetOriginalModel("Action", request is null ? "" : fileAction ?? (connectGit ? "Connect Git to this Build project?"
            : "Action: " + request.Scope.ActionName));
        SetOriginalModel("Scope", request is null ? "" : "Scope: " + (request.Scope.IncludesAllObjects
            ? "All objects." : request.Scope.Objects.Count == 0 ? "No objects are listed." :
              string.Join(", ", request.Scope.Objects.Select(item => item.ObjectType + ":" + item.ObjectId))));
        var preview = request?.Impact.ChangePreview ?? "Review the impact before deciding.";
        var modelRoute = request?.Scope is
            { TargetAppId: HomeModelPickerFeatureProvider.AppId, ActionName: "models.routes.update" };
        var divider = modelRoute ? preview.IndexOf(HomeModelPickerFeatureProvider.DetailsHeading, StringComparison.Ordinal) : -1;
        var localModel = divider > 0 && InlineRequestId is not null && request is not null &&
            request.RequestId == InlineRequestId && request.Caller.IsVerified && _actor is { } requester &&
            request.Caller.CallerId == requester.ActorId && request.Caller.Origin == requester.ProfileId &&
            request.Caller.IdentityVersion == requester.AuthenticationRevision;
        var local = IsLibraryReview && InlineRequestId is not null && request is not null &&
            request.RequestId == InlineRequestId && request.Caller.IsVerified && _actor is { } trusted &&
            request.Caller.CallerId == trusted.ActorId && request.Caller.Origin == trusted.ProfileId &&
            request.Caller.IdentityVersion == trusted.AuthenticationRevision;
        var selected = local && LibrarySelection is { Length: > 0 and <= 128 } name &&
            !name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            ? name : null;
        var localTools = local && request!.Scope is
            { TargetAppId: "9to1.home.local-profile", ActionName: "home.profile.importStore",
                IncludesAllObjects: false, Objects: [{ ObjectType: "local-resource-store", ObjectId: var store }] } &&
            store?.StartsWith("canonical.sqlite:", StringComparison.Ordinal) == true &&
            Guid.TryParseExact(store["canonical.sqlite:".Length..], "D", out var libraryId) && libraryId != Guid.Empty;
        var localTitle = local ? request!.Scope switch
        {
            { TargetAppId: "9to1.home.local-profile", ActionName: "home.profile.importStore",
                Objects: [{ ObjectType: "local-resource-store", ObjectId: var target }] }
                when target?.StartsWith("notes:", StringComparison.Ordinal) == true => "Connect local documents?",
            _ when localTools => "Connect this device’s 9to1 library?",
            { TargetAppId: "assistants", ActionName: HomeCapabilityCatalogueInitializationWriteSource.WriteAction }
                => "Add built-in tools?",
            { TargetAppId: "assistants", ActionName: HomeCanonicalAssistantAttachmentReadSource.ReadAction } => "Read this file for your Assistant?",
            { TargetAppId: "assistants", ActionName: HomeCanonicalAssistantAttachmentImportSource.ImportAction } => "Attach this file to the draft?",
            { TargetAppId: "assistants", ActionName: HomeCanonicalAssistantAttachmentImportSource.DetachAction } => "Remove this attachment?",
            { TargetAppId: "write", ActionName: "write.library.read" } => "Show Write documents?",
            { TargetAppId: "boards", ActionName: "boards.library.read" } when selected is null => "Show Boards notebooks?",
            { TargetAppId: "boards", ActionName: "boards.library.read" } => "Open this notebook?",
            { TargetAppId: "write", ActionName: "write.document.read" } => "Open this document?",
            _ => null
        } : null;
        var compactReview = localTitle is not null || localModel;
        SetOriginalModel("HasOriginalPreview", compactReview);
        SetOriginalModel("LibraryReviewOriginal", localModel
            ? preview[(divider + HomeModelPickerFeatureProvider.DetailsHeading.Length)..] : localTitle is not null ? preview : "");
        SetOriginalModel("Preview", localModel ? preview[..divider] : localTitle is null ? preview : request!.Scope.ActionName switch
        {
            HomeCapabilityCatalogueInitializationWriteSource.WriteAction =>
                "Add missing tool definitions to this local library. Your disabled and custom tools are preserved. This does not authorise any tool to run.",
            "home.profile.importStore" when localTools => "Link the existing local database to this profile. This records ownership for 9to1 apps. Each tool still checks its own permissions.",
            "home.profile.importStore" => "Link the existing Write and Boards library on this device to the current profile.",
            "write.library.read" => "Show titles and document details in this Library tab. Document contents require a separate decision.",
            "boards.library.read" when selected is null => "Show notebook titles and details in this Library tab. Contents require a separate decision.",
            HomeCanonicalAssistantAttachmentReadSource.ReadAction or HomeCanonicalAssistantAttachmentImportSource.ImportAction
                or HomeCanonicalAssistantAttachmentImportSource.DetachAction =>
                    selected is null ? preview : "“" + selected + "”\n" + preview,
            _ when selected is not null => "Open “" + selected + "” in " + (request.Scope.TargetAppId == "write" ? "Write." : "Boards."),
            _ => preview
        });
        var registeredRead = request is not null && _actor is not null && InlineRequestId is not null &&
            HomePermissionTrustService.ShowsRegisteredProjectReadTrust(request, _actor);
        var createFilesFolder = request?.Scope is { TargetAppId: "files", ActionName: "9to1.Files.CreateFolder" };
        var boardCreate = request?.Scope is { TargetAppId: "files", ActionName: "files.board.create" };
        var boardSave = request?.Scope is { TargetAppId: "files", ActionName: "files.board.write" };
        var canvasCreate = request?.Scope is { TargetAppId: "canvas", ActionName: "canvas.file.create" };
        var canvasSave = request?.Scope is { TargetAppId: "canvas", ActionName: "canvas.file.save" };
        var readStacksFile = request?.Scope is { TargetAppId: "dev", ActionName: "dev.project.stacks-virtual.read" };
        var saveStacksBranch = request?.Scope is { TargetAppId: "files", ActionName: "files.stacks.branch-working-edit" };
        var title = localModel ? "Change your default model?"
            : modelRoute ? "Update model settings?" : localTitle is not null ? localTitle : registeredRead ? "Allow Build to read this folder?"
            : readStacksFile ? "Allow Build to read this Stacks file?"
            : saveStacksBranch ? "Save branch edit?"
            : request?.Scope is { TargetAppId: "train", ActionName: "train.workflow.register" } ? "Register this workflow?"
            : request?.Scope is { TargetAppId: "train", ActionName: "train.workflow.start" or "train.workflow.resume" } ? "Allow local training?"
            : request?.Scope is { TargetAppId: "home", ActionName: "home.media.acquire" } ? "Download this model?"
            : request?.Scope is { TargetAppId: "home", ActionName: "home.connector.invoke" } ? "Allow one connector call?"
            : request?.Scope is { TargetAppId: "dev", ActionName: "dev.workforce.apply" } ? "Let Build Workforce edit the reviewed files?"
            : request?.Scope is { TargetAppId: "dev", ActionName: "dev.workforce.publish" } ? "Let Build Workforce run the guarded build?"
            : request?.Scope is { TargetAppId: "games", ActionName: "games.workforce.scene" } ? "Let Games Workforce change this scene?"
            : hudAttach ? "Attach this HUD to the scene?"
            : connectGit ? "Connect Git to this Build project?"
            : request is null && FocusedReviewOnly ? "Review complete"
            : canvasCreate ? "Create this canvas?"
            : canvasSave ? "Save this change?"
            : boardCreate ? "Create this board?"
            : boardSave ? "Save these changes?"
            : createFilesFolder ? "Allow Files to create this folder?"
            : fileAction is not null ? fileAction + "?" : AccessTitleFor(request?.Scope.TargetAppId);
        SetOriginalModel("InlineRegisteredRead", registeredRead);
        var scopedGit = connectGit && DismissOriginalGitEnrollment is not null;
        SetOriginalModel("InlineGitEnrollment", scopedGit);
        SetOriginalModel("InlineOrdinaryChoicesReady", !scopedGit);
        SetOriginalModel("InlineAcceptLabel", localModel ? "Use model" : scopedGit ? "Connect Git" : "Allow once");
        var action = modelRoute ? "Your model preferences" : localTitle is not null ? "Library" : fileAction is not null && !createFilesFolder
            ? "Files" : request?.Scope.ActionName switch
        {
            "dev.project.source.read" or "dev.project.registered.source.read" => "Read project files",
            "dev.workforce.apply" => "Apply the reviewed Workforce edits",
            "dev.workforce.publish" => "Run a guarded desktop build",
            "home.connector.invoke" => "Run this connector tool once",
            "home.media.acquire" => "Install verified model files on this device",
            "train.workflow.register" => "Verify and register the selected workflow",
            "train.workflow.start" => "Run the reviewed local worker once",
            "train.workflow.resume" => "Resume from the verified checkpoint",
            "games.workforce.scene" => "Apply the reviewed scene changes",
            "dev.workforce.suggest" => "Save the assistant’s brief for review",
            "dev.project.selected-file.read" => "Open this source file",
            "dev.project.stacks-virtual.read" when readStacksFile => "Read this file once",
            "files.stacks.branch-working-edit" when saveStacksBranch => "Save this file to its branch",
            "dev.project.source.edit" => "Save the reviewed source edit",
            "dev.project.source.edit-section" => "Save this source section",
            HomeDeveloperGitEnrollmentReview.ActionId when connectGit => "Connect this project to Git",
            "dev.project.source.create" => "Create a project file",
            "dev.project.setup.commit" or "dev.project.existing-root.activate" => "Register this project in Build",
            "dev.project.existing-root.stage-workspace" => "Prepare the Build project",
            "dev.project.existing-root.bind-directory" => "Link the project folder",
            "dev.project.existing-root.record-folder" => "Register the project folder in Files",
            "9to1.Files.CreateFolder" when createFilesFolder => "Create a folder",
            "canvas.file.create" when canvasCreate => "New canvas in Files",
            "canvas.file.save" when canvasSave => "Save a new revision in Files",
            "home.profile.importStore" => "Connect this local store to your profile",
            "files.board.create" when boardCreate => "New board in Files",
            "files.board.write" when boardSave => "Save a new revision in Files",
            _ => request is null ? "" : request.Scope.ActionName
        };
        SetOriginalModel("InlineAction", action);
        // One primary question. Keep consequential targets and warnings in
        // view. Scope and identity remain reachable without leaving Haven.
        _keepPreview = request is not null && (request.Policy.HasExternalSideEffects ||
            !request.Policy.IsReversible || request.Policy.Risk == HomePermissionRisk.High ||
            request.Impact.IsUnknown || request.Scope.IncludesAllObjects || !request.Caller.IsVerified ||
            registeredRead || workforce || connectGit || hudAttach || selected is not null);
        if (request is not null)
        {
            if (title == AccessTitleFor(request.Scope.TargetAppId))
            {
                if (action != request.Scope.ActionName && !string.IsNullOrEmpty(action))
                    title = action + "?";
                else
                    _keepPreview = true;
            }
            if (request.Caller.CallerId != _actor?.ActorId || !request.Caller.IsVerified)
            {
                var callerLabel = request.Caller.IsVerified ? request.Caller.DisplayName : "Unverified caller";
                title = callerLabel + " · " + title;
            }
        }
        SetOriginalModel("InlineTitle", title);
        SetDetails(_showDetails);
        SetOriginalModel("Impact", request is null ? "" : request.Impact.IsUnknown
            ? "The affected objects are unknown." : $"Affected objects: {request.Impact.AffectedObjectCount?.ToString(CultureInfo.CurrentCulture) ?? "unknown"}. " +
              (request.Impact.BackupId is null ? "No backup is identified." : "A backup is available."));
        SetOriginalModel("Risk", request is null ? "" : $"{request.Policy.Risk} risk. " +
            (request.Policy.IsReversible ? "This action can be reversed. " : "This action may not be reversible. ") +
            (request.Policy.HasExternalSideEffects ? "It has effects outside this workspace." : ""));
        SetOriginalModel("WarningVisible", !hudAttach && request is not null && _warningRequest == request.RequestId);
        SetOriginalModel("GrantCount", $"Trusted access grants: {snapshot.Grants.Count}");
        SetOriginalModel("HasGrant", grant is not null);
        SetOriginalModel("GrantSummary", grant is null ? "" : $"{CallerName(grant.Caller)} — {grant.TrustLevel}. " +
            (grant.IsRevoked ? "Revoked." : grant.ExpiresAt is { } expiry ? "Expires " + expiry.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "No expiry.") +
            (grant.RemainingActions is { } count ? $" {count} actions remaining." : ""));
        SetOriginalModel("BlockedCount", $"Blocked callers: {snapshot.BlockedCallerIds.Count}");
        SetOriginalModel("HasBlocked", snapshot.BlockedCallerIds.Count != 0);
        SetOriginalModel("BlockedSummary", snapshot.BlockedCallerIds.Count == 0 ? "" : "Caller " + (_blockedIndex + 1) + " of " + snapshot.BlockedCallerIds.Count);
        SetOriginalModel("AuditSummary", "Recent permission activity\n" + string.Join("\n", snapshot.RecentAuditEvents.Take(20).Select(item => item.Timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) + " — " + item.Kind)));
        _originalPublishedPromptDigest = _shownDigest;
        ObserveOriginalPromptMount();
        if (scopedGit && request is not null && HasOriginalGitDisplayAcknowledgement(request.RequestId))
            SetOriginalModel("InlineOrdinaryChoicesReady", true);
    }

    private void AttachOriginalMountObservers()
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireOriginalCurrent(_lifetime.Token);
        if (_originalMountObserversAttached) return;
        _originalMountObserversAttached = true;
        Loaded += OnOriginalNativeMountChanged;
        Unloaded += OnOriginalNativeMountChanged;
        SizeChanged += OnOriginalNativeMountChanged;
        _host.Loaded += OnOriginalNativeMountChanged;
        _host.Unloaded += OnOriginalNativeMountChanged;
    }

    private void OnOriginalNativeMountChanged(object? sender, EventArgs args) =>
        ObserveOriginalPromptMount();

    private void ObserveOriginalPromptMount()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_originalMountObserversAttached || _disposed || _originalMountAcquisitionError is not null) return;
        try
        {
            // Closing or dismissing the original inline request seals its admission
            // before the still-attached overlay finishes sending native Loaded/SizeChanged.
            // A late observation has no audit work to start or failure to retain.
            if (!OriginalPromptMountAdmissionOpen()) return;
            var root = _host.Content as Control;
            var window = TopLevel.GetTopLevel(this) as WindowBase;
            if (!ReferenceEquals(root, _originalObservedPromptRoot))
            {
                if (_originalObservedPromptRoot is { } oldRoot)
                {
                    oldRoot.Loaded -= OnOriginalNativeMountChanged;
                    oldRoot.Unloaded -= OnOriginalNativeMountChanged;
                    oldRoot.SizeChanged -= OnOriginalNativeMountChanged;
                }
                _originalObservedPromptRoot = root;
                if (root is not null)
                {
                    root.Loaded += OnOriginalNativeMountChanged;
                    root.Unloaded += OnOriginalNativeMountChanged;
                    root.SizeChanged += OnOriginalNativeMountChanged;
                }
            }
            if (!ReferenceEquals(window, _originalObservedPromptWindow))
            {
                if (_originalObservedPromptWindow is { } oldWindow)
                {
                    oldWindow.Opened -= OnOriginalNativeMountChanged;
                    oldWindow.Loaded -= OnOriginalNativeMountChanged;
                    oldWindow.Unloaded -= OnOriginalNativeMountChanged;
                    oldWindow.Closed -= OnOriginalNativeMountChanged;
                }
                _originalObservedPromptWindow = window;
                if (window is not null)
                {
                    window.Opened += OnOriginalNativeMountChanged;
                    window.Loaded += OnOriginalNativeMountChanged;
                    window.Unloaded += OnOriginalNativeMountChanged;
                    window.Closed += OnOriginalNativeMountChanged;
                }
            }
            if (CurrentRequest is not { } request || _originalPublishedPromptDigest is not { } digest ||
                root is null || window is null) return;
            var frame = new OriginalPromptDisplay(request, digest, root, window);
            if (!IsOriginalPromptVisiblyMounted(frame)) return;
            if (_originalPromptDisplay is { } retained &&
                ReferenceEquals(retained.Root, root) && ReferenceEquals(retained.Window, window) &&
                retained.Request.RequestId == request.RequestId && retained.Digest == digest &&
                retained.Original is { } retainedTask &&
                (!retainedTask.IsCompletedSuccessfully || retained.Acknowledgement is not null)) return;
            // This native event has no external caller. The existing ledger publishes its task
            // before profile/audit callbacks; a detached or partially published view never gets an ACK.
            var original = RunOriginal(token => AcknowledgeOriginalPromptCoreAsync(frame, token),
                static actualBody => ((Task<HomePermissionOperationResult?>)actualBody).GetAwaiter().GetResult(),
                CancellationToken.None, publishedTask =>
                {
                    frame.Original = publishedTask;
                    _originalPromptDisplay = frame;
                }, omitRetiredPromptMount: true);
            if (DismissOriginalGitEnrollment is not null)
                _ = original.ContinueWith(_ => Dispatcher.UIThread.Post(() => PublishOriginalGitChoices(frame)),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
        catch (Exception error)
        {
            // A synchronous acquisition refusal has no returned task. Retain it for the same close,
            // stop additional mount admissions, and leave the canonical audit unacknowledged.
            lock (_originalSync) _originalMountAcquisitionError ??= error;
        }
    }

    private void PublishOriginalGitChoices(OriginalPromptDisplay frame)
    {
        // This notification only publishes UI readiness. The retained prompt
        // callback remains the sole source of the awaited Home audit result.
        if (!OriginalPromptMountAdmissionOpen()) return;
        try
        {
            if (ReferenceEquals(_originalPromptDisplay, frame) &&
                HasOriginalGitDisplayAcknowledgement(frame.Request.RequestId))
                SetOriginalModel("InlineOrdinaryChoicesReady", true);
        }
        catch (Exception error)
        {
            lock (_originalSync) _originalMountAcquisitionError ??= error;
        }
    }

    private bool OriginalPromptMountAdmissionOpen() => !_disposed && !_lifetime.IsCancellationRequested &&
        (OriginalOwnerAdmissionCurrent?.Invoke() ?? true);

    private bool IsOriginalPromptVisiblyMounted(OriginalPromptDisplay frame)
    {
        Dispatcher.UIThread.VerifyAccess();
        return !_disposed && _actor is not null && _host.Availability?.State == CuiSceneAvailabilityState.Ready &&
            ReferenceEquals(Content, _host) && ReferenceEquals(_host.Content, frame.Root) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), frame.Window) &&
            ReferenceEquals(TopLevel.GetTopLevel(_host), frame.Window) &&
            ReferenceEquals(TopLevel.GetTopLevel(frame.Root), frame.Window) &&
            IsLoaded && _host.IsLoaded && frame.Root.IsLoaded && frame.Window.IsLoaded &&
            frame.Window.PlatformImpl is not null && frame.Window.IsVisible &&
            (frame.Window is not Window actualWindow || actualWindow.WindowState != WindowState.Minimized) &&
            IsEffectivelyVisible && _host.IsEffectivelyVisible && frame.Root.IsEffectivelyVisible &&
            Bounds.Width > 0 && Bounds.Height > 0 && frame.Root.Bounds.Width > 0 && frame.Root.Bounds.Height > 0 &&
            CurrentRequest is { } request && request.RequestId == frame.Request.RequestId &&
            _shownDigest == frame.Digest && _originalPublishedPromptDigest == frame.Digest &&
            Digest(request) == frame.Digest;
    }

    private async Task<HomePermissionOperationResult?> AcknowledgeOriginalPromptCoreAsync(
        OriginalPromptDisplay frame, CancellationToken cancellationToken)
    {
        var errors = new List<Exception>();
        HomePermissionOperationResult? result = null;
        try
        {
            await RequireActorAsync(cancellationToken).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RequireOriginalCurrent(cancellationToken);
                if (!IsOriginalPromptVisiblyMounted(frame)) return;
                // Capture the actual canonical audit task on UI at the exact visible observation.
                // This method validates the same pending digest; its result is never an approval grant.
                frame.Acknowledgement = permissions.AcknowledgePromptDisplayedAsync(
                    frame.Request.RequestId, frame.Digest, cancellationToken)
                    ?? throw new InvalidOperationException("The canonical prompt observation returned no task.");
            });
        }
        catch (Exception error) { AddOriginalError(errors, error); }
        finally
        {
            // A dispatcher/acquisition failure cannot skip an already returned canonical audit task.
            if (frame.Acknowledgement is { } acknowledgement)
            {
                try { result = await acknowledgement.ConfigureAwait(false); }
                catch (Exception error) { AddOriginalError(errors, error); }
            }
        }
        try { RequireOriginalCurrent(cancellationToken); }
        catch (Exception error) { AddOriginalError(errors, error); }
        if (errors.Count == 1) throw errors[0];
        if (errors.Count > 1)
            throw new AggregateException("The original prompt observation and its drain failed.", errors);
        return result;
    }

    private void DetachOriginalMountObservers(List<Exception> errors)
    {
        void Retain(Action remove)
        {
            try { remove(); }
            catch (Exception error) { AddOriginalError(errors, error); }
        }
        Retain(() => Loaded -= OnOriginalNativeMountChanged);
        Retain(() => Unloaded -= OnOriginalNativeMountChanged);
        Retain(() => SizeChanged -= OnOriginalNativeMountChanged);
        Retain(() => _host.Loaded -= OnOriginalNativeMountChanged);
        Retain(() => _host.Unloaded -= OnOriginalNativeMountChanged);
        if (_originalObservedPromptRoot is { } root)
        {
            Retain(() => root.Loaded -= OnOriginalNativeMountChanged);
            Retain(() => root.Unloaded -= OnOriginalNativeMountChanged);
            Retain(() => root.SizeChanged -= OnOriginalNativeMountChanged);
        }
        if (_originalObservedPromptWindow is { } window)
        {
            Retain(() => window.Opened -= OnOriginalNativeMountChanged);
            Retain(() => window.Loaded -= OnOriginalNativeMountChanged);
            Retain(() => window.Unloaded -= OnOriginalNativeMountChanged);
            Retain(() => window.Closed -= OnOriginalNativeMountChanged);
        }
        lock (_originalSync)
            if (_originalMountAcquisitionError is { } error) AddOriginalError(errors, error);
        _originalMountObserversAttached = false;
        _originalObservedPromptRoot = null;
        _originalObservedPromptWindow = null;
        _originalPublishedPromptDigest = null;
        _originalPromptDisplay = null;
    }

    private HomePermissionRequest? CurrentRequest => InlineRequestId is { } exact
        ? _snapshot?.PendingRequests.SingleOrDefault(item => item.RequestId == exact)
        : FocusedReviewOnly
            ? _focusedReviewId is not null ? _snapshot?.PendingRequests.SingleOrDefault(item => item.RequestId == _focusedReviewId) : null
            : _snapshot?.PendingRequests.Count > 0 ? _snapshot.PendingRequests[_requestIndex] : null;
    private string CallerName(HomePermissionCallerIdentity caller) => caller.CallerId == _actor?.ActorId ? "You" : caller.DisplayName;

    private static string? FilesReviewLabel(string action) => action switch
    {
        "9to1.Files.CreateFolder" => "Create a folder",
        "9to1.Files.CreateProject" => "Create a project",
        "9to1.Files.CreateTree" => "Create a tree",
        "9to1.Files.CreateSmart" => "Create a smart folder",
        "9to1.Files.CreateTimeline" => "Create a timeline",
        "9to1.Files.CreatePipeline" => "Create a pipeline",
        "9to1.Files.CreateCatalogue" => "Create a catalogue",
        "9to1.Files.CreateStash" => "Create a stash",
        "9to1.Files.CreateMatrix" => "Create a matrix",
        "9to1.Files.CreateSheet" => "Create a sheet",
        "9to1.Files.Rename" => "Rename this item",
        "9to1.Files.Delete" => "Move this item to Trash",
        "9to1.Files.Restore" => "Restore this item",
        "9to1.Files.Purge" => "Permanently delete this item",
        "9to1.Files.Move" => "Move this item",
        "9to1.Files.Copy" => "Duplicate this item",
        _ => null
    };

    /// <summary>Name the target app even for actions without a specialised review.</summary>
    public static string AccessTitleFor(string? targetAppId) => targetAppId switch
    {
        "files" => "Allow Files access?",
        "dev" or "build" => "Allow Build access?",
        "games" => "Allow Games access?",
        { Length: > 0 } id => $"Allow {id} access?",
        _ => "Allow access?"
    };
    private static int Clamp(int index, int count) => count == 0 ? 0 : Math.Clamp(index, 0, count - 1);
    private static string Digest(HomePermissionRequest request) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

    private async Task RequireActorAsync(CancellationToken cancellationToken)
    {
        RequireOriginalCurrent(cancellationToken);
        if (_actor is null || await profiles.GetCurrentAsync(cancellationToken).ConfigureAwait(false) != _actor)
            throw new UnauthorizedAccessException("The trusted Home profile changed. Reopen permissions.");
        RequireOriginalCurrent(cancellationToken);
    }

    private ValueTask DispatchAsync(string command, CancellationToken cancellationToken)
    {
        if (DismissOriginalGitEnrollment is not null && InlineRequestId is { } gitRequest &&
            (command is "Accept" or "Decline" or "CancelGitEnrollment") &&
            !HasOriginalGitDisplayAcknowledgement(gitRequest))
            return ValueTask.CompletedTask; // Disabled input (including stale routed events); no decision or dismissal.
        if (command == "ToggleDetails")
        {
            Dispatcher.UIThread.VerifyAccess();
            RequireOriginalCurrent(cancellationToken);
            if (InlinePresentation && CurrentRequest is { } displayed &&
                displayed.RequestId == (InlineRequestId ?? _focusedReviewId) && Digest(displayed) == _shownDigest)
                SetDetails(!_showDetails);
            return ValueTask.CompletedTask;
        }
        if ((command is "AllowRegisteredRead" or "AllowRegisteredReadSession") && !_showDetails)
            return ValueTask.CompletedTask;
        if (command == "Close" && !InlinePresentation)
        {
            // The management window has no in-content close affordance otherwise:
            // under a window manager without decorations (or keyboard-only use)
            // it could not be dismissed at all. Closing routes through the
            // owner's Closing handler, which performs the original retirement.
            Dispatcher.UIThread.VerifyAccess();
            RequireOriginalCurrent(cancellationToken);
            (TopLevel.GetTopLevel(this) as Window)?.Close();
            return ValueTask.CompletedTask;
        }
        if (command == "CancelGitEnrollment")
        {
            Dispatcher.UIThread.VerifyAccess();
            RequireOriginalCurrent(cancellationToken);
            if (InlineRequestId is not { } exact || !IsPendingInlineGitEnrollment(exact) ||
                DismissOriginalGitEnrollment is not { } dismiss)
                throw new UnauthorizedAccessException("Only the exact pending Git review can be cancelled here.");
            _ = dismiss(); // A decision that already started keeps its original settlement.
            return ValueTask.CompletedTask;
        }
        DecisionDispatch? decision = null;
        if ((command is "Accept" or "AllowRegisteredRead" or "AllowRegisteredReadSession" or "Trust" or "Decline" or "DeclineBlock" or "ConfirmAlwaysTrust" or "TemporaryDuration" or "TemporaryActions") &&
            CurrentRequest is { } request)
        {
            lock (_originalSync)
            {
                RequireOriginalCurrent(cancellationToken);
                _decisionDispatches.RemoveAll(item => item.Settlement.IsCompletedSuccessfully && item.Failure is null);
                if (_decisionDispatches.Count >= 128 || _settledDecisions.Count >= 128)
                    throw new InvalidOperationException("Join original Home decisions before another admission.");
                decision = new(request.RequestId, _actor);
            }
        }
        var original = RunOriginal(token => DispatchOriginalCoreAsync(command, token, decision), static _ => true,
            cancellationToken, task =>
            {
                if (decision is not null)
                {
                    decision.Original = task;
                    decision.Settlement = SettleOriginalDecisionAsync(decision);
                    _decisionDispatches.Add(decision); // Only an actually published original task enters custody.
                }
            });
        return new(original);
    }

    private async Task SettleOriginalDecisionAsync(DecisionDispatch decision)
    {
        try { await decision.Original.ConfigureAwait(false); }
        catch (Exception error)
        {
            lock (_originalSync)
                decision.OwnerPreBodyCancellation = _originalOperations.Any(operation =>
                    ReferenceEquals(operation.Original, decision.Original) && ReferenceEquals(operation.OwnerPreBodyCancellation, error));
            decision.Failure ??= OriginalDecisionFailure(decision.Source?.IsFaulted == true ? decision.Source : decision.Original, error);
        }
        var failure = decision.Failure;
        var observation = decision.Observation;
        if (failure is null && observation is null)
            failure = decision.Failure = new InvalidOperationException("The original Home command returned without an observed canonical decision.");
        DecisionWait[] waits;
        lock (_originalSync)
        {
            if (failure is null && observation is { DecisionRecorded: true, State: not HomePermissionRequestState.PendingApproval })
                _settledDecisions[decision.RequestId] = observation;
            waits = _decisionWaits.Where(item => item.OriginalDispatch is null &&
                item.RequestId == decision.RequestId && item.Actor == decision.Actor).ToArray();
        }
        // The actual dispatch (including refresh and finally-release of its gate) settled above.
        // RunContinuationsAsynchronously prevents a target action reentering this Home callback.
        foreach (var wait in waits)
        {
            if (failure is not null) wait.Signal.TrySetException(failure);
            else wait.Signal.TrySetResult(observation!);
        }
    }

    private async Task DispatchOriginalCoreAsync(string command, CancellationToken cancellationToken, DecisionDispatch? decision)
    {
        RequireOriginalCurrent(cancellationToken);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RequireActorAsync(cancellationToken).ConfigureAwait(false);
            if (command == "Refresh") { await RefreshAsync(cancellationToken).ConfigureAwait(false); return; }
            if (command.StartsWith("Previous", StringComparison.Ordinal) || command.StartsWith("Next", StringComparison.Ordinal))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    RequireOriginalCurrent(cancellationToken);
                    var delta = command.StartsWith("Previous", StringComparison.Ordinal) ? -1 : 1;
                    switch (command)
                    {
                        case "PreviousRequest" or "NextRequest": _requestIndex = Clamp(_requestIndex + delta, _snapshot!.PendingRequests.Count); break;
                        case "PreviousGrant" or "NextGrant": _grantIndex = Clamp(_grantIndex + delta, _snapshot!.Grants.Count); break;
                        case "PreviousBlocked" or "NextBlocked": _blockedIndex = Clamp(_blockedIndex + delta, _snapshot!.BlockedCallerIds.Count); break;
                        default: throw new InvalidOperationException("Unknown Home navigation action.");
                    }
                    Update();
                });
                return;
            }
            HomePermissionOperationResult result;
            HomePermissionRequest? decidedRequest = null;
            if (command == "RevokeGrant")
            {
                if (_snapshot?.Grants.Count is not > 0) throw new InvalidOperationException("No access grant is selected.");
                result = await permissions.RevokeGrantAsync(_snapshot!.Grants[_grantIndex].GrantId, cancellationToken).ConfigureAwait(false);
            }
            else if (command == "UnblockCaller")
            {
                if (_snapshot?.BlockedCallerIds.Count is not > 0) throw new InvalidOperationException("No blocked caller is selected.");
                result = await permissions.UnblockCallerAsync(_snapshot!.BlockedCallerIds[_blockedIndex], cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var shown = CurrentRequest ?? throw new InvalidOperationException("No pending request is selected.");
                var fresh = (await permissions.GetSnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).PendingRequests.SingleOrDefault(item => item.RequestId == shown.RequestId);
                RequireOriginalCurrent(cancellationToken);
                if (fresh is null || Digest(fresh) != _shownDigest) throw new InvalidOperationException("The request changed. Refresh and review it again.");
                if (command == "BackFromTrustWarning")
                {
                    await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        RequireOriginalCurrent(cancellationToken);
                        if (CurrentRequest?.RequestId != shown.RequestId || _shownDigest != Digest(fresh))
                            throw new InvalidOperationException("The request changed. Refresh and review it again.");
                        _warningRequest = null;
                        Update();
                    });
                    return;
                }
                if (command == "ShowTrustWarning")
                {
                    result = await ShowOriginalTrustWarningAsync(shown, fresh,
                        cancellationToken).ConfigureAwait(false);
                }
                else if (command is "AllowRegisteredRead" or "AllowRegisteredReadSession")
                {
                    result = await DispatchRegisteredReadDecisionAsync(fresh, decision, command == "AllowRegisteredReadSession", cancellationToken).ConfigureAwait(false);
                    decidedRequest = shown;
                }
                else
                {
                    var choice = command switch
                    {
                        "Accept" => HomeApprovalChoice.AcceptOnce,
                        "Trust" => HomeApprovalChoice.AcceptAndTrust,
                        "Decline" => HomeApprovalChoice.Decline,
                        "DeclineBlock" => HomeApprovalChoice.DeclineAndBlock,
                        "ConfirmAlwaysTrust" => HomeApprovalChoice.AcceptAndAlwaysTrust,
                        "TemporaryDuration" or "TemporaryActions" => HomeApprovalChoice.GrantTemporaryTrustedAccess,
                        _ => throw new InvalidOperationException("Unknown Home decision action.")
                    };
                    var extended = choice is HomeApprovalChoice.AcceptAndAlwaysTrust or HomeApprovalChoice.GrantTemporaryTrustedAccess;
                    if (extended && _warningRequest != shown.RequestId) throw new InvalidOperationException("Review the extended trust warning first.");
                    HomeTrustGrantOptions? options = null;
                    if (choice == HomeApprovalChoice.GrantTemporaryTrustedAccess)
                    {
                        var text = (string?)_model.Get(command == "TemporaryDuration" ? "Minutes" : "Actions");
                        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) || value <= 0)
                            throw new InvalidOperationException("Enter a positive duration or action count.");
                        var fallback = _model.Get("RetainTrust") is true ? HomeTemporaryGrantFallback.AcceptAndTrust : HomeTemporaryGrantFallback.ManualApproval;
                        options = command == "TemporaryDuration" ? new(TimeSpan.FromMinutes(value), null, fallback) : new(null, value, fallback);
                    }
                    await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                    if (decision is not null && (decision.RequestId != shown.RequestId || decision.Actor != _actor))
                        throw new UnauthorizedAccessException("The original decision selection changed before dispatch.");
                    var actualDecision = permissions.DecideAsync(shown.RequestId, choice, extended, options, cancellationToken);
                    if (decision is not null) decision.Source = actualDecision;
                    result = await actualDecision.ConfigureAwait(false);
                    decidedRequest = shown;
                }
            }
            var actualRefresh = RefreshAsync(cancellationToken);
            if (decision is not null) decision.Source = actualRefresh;
            await actualRefresh.ConfigureAwait(false);
            if (decision is not null && decidedRequest is { } decided)
            {
                var actualState = permissions.GetAuthorizationAsync(decided.RequestId, cancellationToken);
                decision.Source = actualState;
                var state = await actualState.ConfigureAwait(false);
                await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                if (decision.RequestId != decided.RequestId || decision.Actor != _actor)
                    throw new UnauthorizedAccessException("The original Home decision request or actor changed.");
                decision.Observation = new(decided.RequestId, _actor!, state.State, result.Succeeded, result.Code, result.Message);
            }
            await Dispatcher.UIThread.InvokeAsync(() => SetOriginalModel("Status", result.Message));
        }
        catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException or InvalidDataException)
        {
            if (decision is not null) decision.Failure = OriginalDecisionFailure(decision.Source, exception);
            try { await Dispatcher.UIThread.InvokeAsync(() => SetOriginalModel("Status", exception.Message)); }
            catch (Exception publicationError)
            { throw new AggregateException("The Home decision and its status publication failed.", exception, publicationError); }
        }
        finally { _gate.Release(); }
    }

    private async Task<HomePermissionOperationResult> DispatchRegisteredReadDecisionAsync(
        HomePermissionRequest fresh, DecisionDispatch? decision, bool forSession, CancellationToken token)
    {
        OriginalPromptDisplay? frame = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RequireOriginalCurrent(token);
            if (InlineRequestId != fresh.RequestId || _actor is null ||
                !HomePermissionTrustService.ShowsRegisteredProjectReadTrust(fresh, _actor) ||
                _originalPromptDisplay is not { } mounted || mounted.Digest != Digest(fresh) ||
                !IsOriginalPromptVisiblyMounted(mounted) || mounted.Original is null)
                throw new InvalidOperationException("Review the visible folder permission before allowing it.");
            frame = mounted;
        });
        if ((await frame!.Original!.ConfigureAwait(false))?.Succeeded != true)
            throw new InvalidOperationException("The exact folder permission was not acknowledged as visible.");
        await RequireActorAsync(token).ConfigureAwait(false);
        Task<HomePermissionOperationResult>? actual = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RequireOriginalCurrent(token);
            if (decision is null || decision.RequestId != fresh.RequestId || _actor is null || decision.Actor != _actor ||
                !ReferenceEquals(_originalPromptDisplay, frame) || !IsOriginalPromptVisiblyMounted(frame))
                throw new UnauthorizedAccessException("The original folder or permission changed before approval.");
            actual = forSession
                ? permissions.DecideRegisteredProjectReadForSessionAsync(fresh.RequestId, _actor,
                    fresh.Scope.Objects[0].ObjectId, frame.Digest, token)
                : permissions.DecideRegisteredProjectReadTrustAsync(fresh.RequestId, _actor,
                    fresh.Scope.Objects[0].ObjectId, frame.Digest, token);
            decision.Source = actual;
        });
        return await actual!.ConfigureAwait(false);
    }

    private async Task<HomePermissionOperationResult> ShowOriginalTrustWarningAsync(
        HomePermissionRequest shown, HomePermissionRequest originalFresh, CancellationToken cancellationToken)
    {
        var source = OriginalWarningPresentationSource;
        var digest = Digest(originalFresh);
        HomeApprovalWarningFrame? frame = null;
        Task<HomeApprovalWarningPresentation?>? originalPresentation = null;
        HomeApprovalWarningPresentation? presentation = null;
        Task<HomePermissionOperationResult>? originalMark = null;
        HomePermissionOperationResult? result = null;
        var errors = new List<Exception>();
        try
        {
            await RequireActorAsync(cancellationToken).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RequireOriginalCurrent(cancellationToken);
                if (CurrentRequest is not { } current || current.RequestId != shown.RequestId ||
                    _shownDigest != digest || _originalPublishedPromptDigest != digest ||
                    Digest(current) != digest) return;
                // Invalidate the old observation BEFORE any notifying warning publication.
                _originalPublishedWarningFrame = null;
                _originalWarningGeneration = checked(_originalWarningGeneration + 1);
                _warningRequest = null;
                SetOriginalModel("WarningVisible", true);
                RequireOriginalCurrent(cancellationToken);
                if (_actor is not { } actor || _host.Content is not Control root ||
                    TopLevel.GetTopLevel(this) is not WindowBase window ||
                    window.PlatformImpl is not { } platform) return;
                var warnings = root.GetVisualDescendants().OfType<TextBlock>()
                    .Where(item => item.Name == "approval-trust-warning").Take(2).ToArray();
                if (warnings.Length != 1 || warnings[0].Text != OriginalTrustWarningText) return;
                frame = new(this, _host, root, warnings[0], window, platform, actor,
                    shown.RequestId, digest, OriginalTrustWarningText, _originalWarningGeneration,
                    () => frame is not null && IsOriginalWarningFrameCurrent(frame));
                // This marker is published only after the actual notify-and-postcheck above.
                _originalPublishedWarningFrame = frame;
            });
            if (source is null || frame is null)
                return new(false, "HomeWarningPresentationUnavailable",
                    "The native warning presentation could not be verified. Extended trust remains unavailable.");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RequireOriginalCurrent(cancellationToken);
                if (!IsOriginalWarningFrameCurrent(frame)) return;
                // Retain the SAME actual acquisition before awaiting or any subsequent UI publication.
                originalPresentation = source.AcquireOriginalAsync(frame, cancellationToken)
                    ?? throw new InvalidOperationException("The original warning presentation returned no task.");
            });
        }
        catch (Exception error) { AddOriginalError(errors, error); }
        finally
        {
            if (originalPresentation is not null)
            {
                try { presentation = await originalPresentation.ConfigureAwait(false); }
                catch (Exception error) { AddOriginalError(errors, error); }
            }
        }

        if (errors.Count == 0 && source is not null && frame is not null &&
            presentation is not null && presentation.IsBoundTo(source, frame))
        {
            try
            {
                await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                var current = (await permissions.GetSnapshotAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false)).PendingRequests.SingleOrDefault(item => item.RequestId == frame.RequestId);
                await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                if (current is not null && Digest(current) == frame.Digest)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        RequireOriginalCurrent(cancellationToken);
                        if (!IsOriginalWarningFrameCurrent(frame)) return;
                        // The actual canonical audit is acquired only after the bound native observation
                        // and a fresh actor/request/full-digest check. Its task always has an independent join.
                        originalMark = permissions.MarkAlwaysTrustWarningShownAsync(
                            frame.RequestId, cancellationToken)
                            ?? throw new InvalidOperationException("The canonical warning observation returned no task.");
                    });
                }
            }
            catch (Exception error) { AddOriginalError(errors, error); }
            finally
            {
                if (originalMark is not null)
                {
                    try { result = await originalMark.ConfigureAwait(false); }
                    catch (Exception error) { AddOriginalError(errors, error); }
                }
            }
            if (errors.Count == 0 && result?.Succeeded == true)
            {
                try
                {
                    await RequireActorAsync(cancellationToken).ConfigureAwait(false);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        RequireOriginalCurrent(cancellationToken);
                        if (IsOriginalWarningFrameCurrent(frame))
                            _warningRequest = frame.RequestId;
                    });
                }
                catch (Exception error) { AddOriginalError(errors, error); }
            }
        }

        if (errors.Count != 0)
            // Do not let the legacy handled-status filter discard a source, native or audit cleanup cause.
            throw new AggregateException("The original warning presentation, audit and drain failed.", errors);
        return result ?? new(false, "HomeWarningPresentationUnavailable",
            "The current native warning presentation could not be verified. Extended trust remains unavailable.");
    }

    private bool IsOriginalWarningFrameCurrent(HomeApprovalWarningFrame frame)
    {
        Dispatcher.UIThread.VerifyAccess();
        return !_disposed && !_lifetime.IsCancellationRequested &&
            ReferenceEquals(_originalPublishedWarningFrame, frame) &&
            frame.Generation == _originalWarningGeneration && _actor == frame.Actor &&
            ReferenceEquals(frame.Surface, this) && ReferenceEquals(frame.Host, _host) &&
            ReferenceEquals(Content, _host) && ReferenceEquals(_host.Content, frame.Root) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), frame.Window) &&
            ReferenceEquals(TopLevel.GetTopLevel(frame.Root), frame.Window) &&
            ReferenceEquals(TopLevel.GetTopLevel(frame.Warning), frame.Window) &&
            frame.Warning.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, frame.Root)) &&
            ReferenceEquals(frame.Window.PlatformImpl, frame.Platform) &&
            frame.Warning.Name == "approval-trust-warning" && frame.Warning.Text == frame.WarningText &&
            frame.WarningText == OriginalTrustWarningText && _model.Get("WarningVisible") is true &&
            CurrentRequest is { } request && request.RequestId == frame.RequestId &&
            _shownDigest == frame.Digest && _originalPublishedPromptDigest == frame.Digest &&
            Digest(request) == frame.Digest;
    }

    private void RequireOriginalCurrent(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (OriginalOwnerAdmissionCurrent is { } current)
        {
            ObjectDisposedException.ThrowIf(!current(), this);
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
    }

    private void SetOriginalModel(string key, object? value)
    {
        RequireOriginalCurrent(_lifetime.Token);
        CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
        {
            _model.Set(key, value);
            if (key == "Status") _model.Set("InlineHasStatus", !string.IsNullOrWhiteSpace(value as string));
            return true;
        });
        RequireOriginalCurrent(_lifetime.Token);
    }

    private abstract class OriginalOperation
    {
        internal abstract Task Original { get; }
        internal Task? Body;
        internal CancellationToken Caller;
        internal CancellationToken Token;
        internal OperationCanceledException? OwnerPreBodyCancellation;
    }

    private sealed class OriginalOperation<T> : OriginalOperation
    {
        internal readonly TaskCompletionSource<T> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal override Task Original => Completion.Task;
    }

    // The returned task is in the bounded ledger before acquiring its actual callback task.
    private Task<T> RunOriginal<T>(Func<CancellationToken, Task> acquire, Func<Task, T> result,
        CancellationToken cancellationToken, Action<Task<T>>? originalPublished = null, Func<Task<T>?>? alreadyPublished = null,
        bool omitRetiredPromptMount = false)
    {
        OriginalOperation<T> operation;
        lock (_originalSync)
        {
            if (omitRetiredPromptMount)
            {
                // Only the dispatcher-driven native prompt-display observer may decline
                // admission with no effect, before a task/budget/audit is acquired.
                cancellationToken.ThrowIfCancellationRequested();
                if (!OriginalPromptMountAdmissionOpen()) return Task.FromResult(default(T)!);
            }
            else RequireOriginalCurrent(cancellationToken);
            if (alreadyPublished?.Invoke() is { } retained) return retained;
            _originalOperations.RemoveAll(item => item.Original.IsCompletedSuccessfully && item.Body?.IsCompletedSuccessfully == true);
            if (_originalOperations.Count >= 128)
                throw new InvalidOperationException("Retain every original Home approval callback before another admission.");
            operation = new() { Caller = cancellationToken };
            _originalOperations.Add(operation);
            originalPublished?.Invoke(operation.Completion.Task);
        }
        _ = SettleOriginalAsync(operation, acquire, result);
        return operation.Completion.Task;
    }

    private async Task SettleOriginalAsync<T>(OriginalOperation<T> operation,
        Func<CancellationToken, Task> acquire, Func<Task, T> result)
    {
        var errors = new List<Exception>();
        CancellationTokenSource? linked = null;
        T value = default!;
        try
        {
            using var originalScope = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(operation.Caller, _lifetime.Token);
            operation.Token = linked.Token;
            // Only this directly executed owner check can identify an owner pre-body cancellation.
            // A callback's OCE is never reclassified using flags observed during a later close.
            try { operation.Token.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException error) when (_lifetime.IsCancellationRequested &&
                !operation.Caller.IsCancellationRequested)
            {
                operation.OwnerPreBodyCancellation = error;
                throw;
            }
            ObjectDisposedException.ThrowIf(_disposed, this);
            operation.Body = CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => acquire(operation.Token))
                ?? throw new InvalidOperationException("The original Home approval callback returned no task.");
            await operation.Body.ConfigureAwait(false);
            value = result(operation.Body);
        }
        catch (Exception error) { AddOriginalError(errors, error); }
        finally
        {
            try { linked?.Dispose(); }
            catch (Exception error) { AddOriginalError(errors, error); }
        }
        if (errors.Count == 0) operation.Completion.TrySetResult(value);
        else if (errors.Count == 1) operation.Completion.TrySetException(errors[0]);
        else operation.Completion.TrySetException(new AggregateException("Original Home approval callback and cleanup failed.", errors));
    }

    /// <summary>Seal callback admission before cancellation, join every original task, and retire only this surface.
    /// Destructive consumers must retain and await this same task while the UI dispatcher is running,
    /// outside accepted action/load bodies that depend on this close. Dispose only requests retirement.</summary>
    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin(); // Refuse self-join BEFORE sealing or changing lifetime state.
        TaskCompletionSource completion;
        OriginalOperation[] originals;
        lock (_originalSync)
        {
            if (_originalClose is not null) return _originalClose;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _originalClose = completion.Task;
            _disposed = true;
            originals = _originalOperations.ToArray();
        }
        _ = CloseOriginalCoreAsync(originals, completion);
        return completion.Task;
    }

    private async Task CloseOriginalCoreAsync(OriginalOperation[] originals, TaskCompletionSource completion)
    {
        var errors = new List<Exception>();
        Task? originalHostClose = null;
        // Our coalesced close and sealed native predicate are already published. Start the actual
        // host stop promptly, before a surface body could need that scoped cancellation to settle.
        try
        {
            originalHostClose = _host.CloseOriginalAsync()
                ?? throw new InvalidOperationException("The original CUI host close returned no task.");
        }
        catch (Exception error) { AddOriginalError(errors, error); }
        try { CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { _lifetime.Cancel(); return true; }); }
        catch (Exception error) { AddOriginalError(errors, error); }
        foreach (var original in originals)
        {
            try { await original.Original.ConfigureAwait(false); }
            catch (Exception error)
            {
                if (!IsOriginalRetirementCancellation(original, error)) AddOriginalError(errors, error);
            }
            if (original.Body is { } actual)
            {
                try { await actual.ConfigureAwait(false); }
                catch (Exception error)
                {
                    if (!IsOriginalRetirementCancellation(original, error)) AddOriginalError(errors, error);
                }
            }
        }
        DecisionWait[] decisionWaits; DecisionDispatch[] decisionDispatches;
        lock (_originalSync) { decisionWaits = _decisionWaits.ToArray(); decisionDispatches = _decisionDispatches.ToArray(); }
        foreach (var decision in decisionDispatches)
        {
            try { await decision.Settlement.ConfigureAwait(false); }
            catch (Exception error) { AddOriginalError(errors, OriginalDecisionFailure(decision.Settlement, error)); }
            if (!decision.OwnerPreBodyCancellation && decision.Failure is { } failure) AddOriginalError(errors, failure);
        }
        foreach (var wait in decisionWaits)
        {
            try { await wait.Original.ConfigureAwait(false); }
            catch (Exception error)
            {
                if (!(wait.ExpectedWaitCancellation && wait.Original.IsCanceled))
                    AddOriginalError(errors, OriginalDecisionFailure(wait.Original, error));
            }
        }
        // Join outside admitted action/load bodies; those bodies must never await their own owner close.
        if (originalHostClose is not null)
        {
            try { await originalHostClose.ConfigureAwait(false); }
            catch (Exception error) { AddOriginalError(errors, error); }
        }
        if (originalHostClose is not null && originalHostClose.IsCompleted)
        {
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
                {
                    DetachOriginalMountObservers(errors);
                    try { Content = null; }
                    catch (Exception error) { AddOriginalError(errors, error); }
                    // The SAME host close was observed above. No request-only Dispose substitutes for it.
                    _actor = null; _snapshot = null;
                    return true;
                }));
            }
            catch (Exception error) { AddOriginalError(errors, error); }
            try { _gate.Dispose(); }
            catch (Exception error) { AddOriginalError(errors, error); }
            try { _lifetime.Dispose(); }
            catch (Exception error) { AddOriginalError(errors, error); }
        }
        else
        {
            // Without an actual host task, retain native resources instead of claiming a destructive drain.
            AddOriginalError(errors, new InvalidOperationException(
                "Retain the actual CUI host close before retiring the native Home approval surface."));
        }
        if (errors.Count == 0) completion.TrySetResult();
        else if (errors.Count == 1) completion.TrySetException(errors[0]);
        else completion.TrySetException(new AggregateException("Original Home approval callbacks and retirement failed.", errors));
    }

    private static bool IsOriginalRetirementCancellation(OriginalOperation original, Exception error) =>
        ReferenceEquals(original.OwnerPreBodyCancellation, error);

    private static void AddOriginalError(List<Exception> errors, Exception error)
    {
        if (!errors.Any(prior => ReferenceEquals(prior, error))) errors.Add(error);
    }

    // Request-only: a synchronous IDisposable call supplies no proof that UI callbacks have settled.
    public void Dispose() => _ = CloseAndDrainAsync();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());

    private sealed class Readiness(HomeApprovalCuiSurface owner) : ICuiSceneReadiness
    { public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) => owner.CheckAsync(cancellationToken); }
    private sealed class Decisions(HomeApprovalCuiSurface owner) : ICuiActionDispatcher, ICuiActionAvailability
    {
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) => owner.DispatchAsync(command, cancellationToken);
        public bool HasAction(string command) => owner.InlinePresentation
            ? command == "ToggleDetails" || (owner.DismissOriginalGitEnrollment is not null
                ? command is "Accept" or "Decline" or "CancelGitEnrollment"
                : command is "Accept" or "Decline" or "AllowRegisteredRead" or "AllowRegisteredReadSession")
            :
            command is "Refresh" or "Close" or "PreviousRequest" or "NextRequest" or "PreviousGrant" or "NextGrant" or "PreviousBlocked" or "NextBlocked" or
            "Accept" or "Trust" or "Decline" or "DeclineBlock" or "ShowTrustWarning" or "BackFromTrustWarning" or "ConfirmAlwaysTrust" or "TemporaryDuration" or "TemporaryActions" or "RevokeGrant" or "UnblockCaller";
        public bool? IsActionAvailable(string command) => HasAction(command);
    }
}
