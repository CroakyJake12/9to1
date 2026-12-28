using Avalonia.Reactive;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Haven.Application;
using HomePermissionRequestState = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState;

namespace HavenOS.Home.NativeUI;

/// <summary>The original inline decision wait reached its own deadline without an observed decision.</summary>
public sealed class HomeInlineReviewExpiredException : TimeoutException
{
    internal HomeInlineReviewExpiredException(OperationCanceledException inner)
        : base("Build review expired. Open the script again.", inner) { }
}

/// <summary>The user dismissed a pending Stacks read, rather than making a Home decision.</summary>
public sealed class HomePendingStacksReadDismissedException : OperationCanceledException
{
    internal HomePendingStacksReadDismissedException(OperationCanceledException inner)
        : base("The pending Stacks file review was cancelled.", inner) { }
}

/// <summary>The current shell supplies its real window and profile, never the active OS window.</summary>
public sealed record HomeApprovalHavenHost(Window Window, AuthenticatedResourceActor Actor,
    CakeOS.Cui.Themes.CuiThemePreferenceContext? Theme, CancellationToken Lifetime);

public sealed partial class HomeNativeApprovalWindowOwner
{
    public Func<HomeApprovalHavenHost?>? ResolveHavenHost { get; init; }
    private HostedApproval? _hosted;

    private sealed class HostedApproval(HomeApprovalHavenHost host, string requestId, AuthenticatedResourceActor? expectedActor)
    {
        internal HomeApprovalHavenHost Host { get; } = host;
        internal string RequestId { get; } = requestId;
        internal AuthenticatedResourceActor? ExpectedActor { get; } = expectedActor;
        internal readonly TaskCompletionSource Mounted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<HomeNativeApprovalDecisionObservation?> Decision = null!;

        internal async Task WaitForMountAsync(CancellationToken token)
        {
            var settled = await Task.WhenAny(Mounted.Task, Decision).WaitAsync(token).ConfigureAwait(false);
            await settled.ConfigureAwait(false);
        }

        internal async Task<HomeNativeApprovalDecisionObservation> ObserveAsync(CancellationToken token)
        {
            var observed = await Decision.WaitAsync(token).ConfigureAwait(false);
            if (observed is null || !observed.MatchesRequest(RequestId, Host.Actor))
                throw new UnauthorizedAccessException("The request or profile changed during review.");
            return observed;
        }
    }

    private HostedApproval OpenHosted(HomeApprovalHavenHost host, string id,
        AuthenticatedResourceActor? expected, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ObjectDisposedException.ThrowIf(_retiring || _close is not null, this);
        host.Lifetime.ThrowIfCancellationRequested();
        if (expected is not null && expected != host.Actor)
            throw new UnauthorizedAccessException("This request belongs to another profile.");
        // A caller can ask to focus a prompt, then observe it after a fast
        // click. Join only the exact original, including its retirement.
        if (_hosted is { } active && active.RequestId == id && active.Host == host &&
            (expected is null || expected == active.ExpectedActor) &&
            (!active.Decision.IsCompleted || active.Decision is { IsCompletedSuccessfully: true, Result.DecisionRecorded: true }))
            return active;
        var prompt = new HostedApproval(host, id, expected);
        prompt.Decision = StartInlineOriginal(host.Window, id, token, false, null, theme: host.Theme, hosted: prompt);
        _hosted = prompt;
        return prompt;
    }

    private readonly CancellationTokenSource _inlineLifetime = new();
    private Task? _inlineApproval;
    private static readonly AttachedProperty<int> InlineReviewShieldCountProperty =
        AvaloniaProperty.RegisterAttached<HomeNativeApprovalWindowOwner, Window, int>("InlineReviewShieldCount");
    private static readonly AttachedProperty<Func<bool>?> PendingStacksReadCloseProperty =
        AvaloniaProperty.RegisterAttached<HomeNativeApprovalWindowOwner, Window, Func<bool>?>("PendingStacksReadClose");

    /// <summary>Defers this actual window's ordinary close only while its exact owned Stacks review can cancel.</summary>
    public static bool TryDeferCloseForPendingStacksRead(Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        return window.GetValue(PendingStacksReadCloseProperty)?.Invoke() == true;
    }

    private sealed record StacksCloseControls(Func<Control?> FindAuthoredClose, Action RequestAuthoredClose,
        Action ResumeOwnerCloseAfterOriginalSettlement);

    public Task PresentCancellableStacksReadAsync(Window owner, string requestId, CancellationToken token,
        Func<Control?> findAuthoredClose, Action requestAuthoredClose, Action resumeOwnerCloseAfterOriginalSettlement) =>
        StartInlineOriginal(owner, requestId, token, true,
            new(findAuthoredClose, requestAuthoredClose, resumeOwnerCloseAfterOriginalSettlement));


    /// <summary>Observes only the actual inline review shield in this window.
    /// Native children in the visual tree can yield their airspace while it is open.
    /// This is presentation state, never a permission or a decision.</summary>
    public static IDisposable ObserveInlineReviewVisibility(Window window, Action<bool> changed)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(changed);
        return window.GetObservable(InlineReviewShieldCountProperty)
            .Subscribe(new AnonymousObserver<int>(count => changed(count > 0)));
    }

    /// <summary>Presents the exact Home request in the originating Haven window. This method
    /// cannot approve anything; its only decision source is the canonical Home surface.</summary>
    public Task PresentInlineOriginalAsync(Window owner, string requestId, CancellationToken cancellationToken,
        bool reportReviewExpiry = false, CakeOS.Cui.Themes.CuiThemePreferenceContext? theme = null) =>
        StartInlineOriginal(owner, requestId, cancellationToken, reportReviewExpiry, null, theme: theme);

    /// <summary>Present the exact Library request in its originating window.
    /// The optional title describes the caller’s selection. The Home owner
    /// supplies the request, impact, scope and decision independently.</summary>
    public async Task<HomeNativeApprovalDecisionObservation> PresentLibraryReviewAsync(
        Window owner, string requestId, CancellationToken token, CakeOS.Cui.Themes.CuiThemePreferenceContext theme,
        string? documentTitle)
    {
        var result = await StartInlineOriginal(owner, requestId, token, true, null, theme: theme,
            libraryReview: true, documentTitle: documentTitle).ConfigureAwait(false);
        if (result is null || result.RequestId != requestId)
            throw new UnauthorizedAccessException("Home did not return the selected Library review.");
        return result;
    }

    /// <summary>Show the actual pending Git link with only Connect Git, Decline and Cancel.
    /// False is a settled no-effect review; true is only a one-time decision observation,
    /// not a capability. The original Git owner must still revalidate and claim it.</summary>
    public async Task<bool> PresentOriginalGitEnrollmentAsync(Window owner, string requestId, CancellationToken token)
    {
        var observed = await StartInlineOriginal(owner, requestId, token, false, null, gitEnrollment: true)
            .ConfigureAwait(false);
        if (observed is not null && observed.RequestId != requestId)
            throw new UnauthorizedAccessException("Home observed a different Git connection review.");
        return observed is { DecisionRecorded: true, State: HomePermissionRequestState.Approved,
            Code: "HOME_PERMISSION_ACCEPTED" };
    }

    private Task<HomeNativeApprovalDecisionObservation?> StartInlineOriginal(Window owner, string requestId,
        CancellationToken cancellationToken, bool reportReviewExpiry, StacksCloseControls? stacksClose,
        bool gitEnrollment = false, CakeOS.Cui.Themes.CuiThemePreferenceContext? theme = null,
        bool libraryReview = false, string? documentTitle = null, HostedApproval? hosted = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        cancellationToken.ThrowIfCancellationRequested();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HomeNativeApprovalDecisionObservation?> actual;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_retiring || _close is not null, this);
            if (_inlineApproval is { IsCompleted: false })
                throw new InvalidOperationException("Finish the permission request already open in Haven.");
            actual = PresentInlineCoreAsync(start.Task, owner, requestId, cancellationToken, reportReviewExpiry, stacksClose, gitEnrollment, theme, libraryReview, documentTitle, hosted);
            _inlineApproval = actual;
        }
        start.SetResult();
        return actual;
    }

    private async Task<HomeNativeApprovalDecisionObservation?> PresentInlineCoreAsync(Task start, Window owner,
        string requestId, CancellationToken caller, bool reportReviewExpiry, StacksCloseControls? stacksClose,
        bool gitEnrollment, CakeOS.Cui.Themes.CuiThemePreferenceContext? theme, bool libraryReview, string? documentTitle,
        HostedApproval? hosted)
    {
        await start.ConfigureAwait(false);
        using var origin = CancellationTokenSource.CreateLinkedTokenSource(caller, _inlineLifetime.Token,
            hosted?.Host.Lifetime ?? CancellationToken.None);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var dismissed = new CancellationTokenSource();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(origin.Token, deadline.Token, dismissed.Token);
        using var originalScope = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        HomeApprovalCuiSurface? surface = null;
        OverlayLayer? overlay = null;
        Grid? shield = null;
        var shieldCounted = false;
        InputElement? focus = null;
        Task<HomeNativeApprovalDecisionObservation>? decision = null;
        HomeNativeApprovalDecisionObservation? observed = null;
        OperationCanceledException? expiredWait = null;
        OperationCanceledException? dismissedWait = null;
        var deferredOwnerClose = false;
        var scopedHandlersInstalled = false;
        var gitEscapeInstalled = false;
        bool DismissPending()
        {
            if (dismissed.IsCancellationRequested) return true;
            if (origin.IsCancellationRequested || deadline.IsCancellationRequested || surface is null ||
                !(gitEnrollment ? surface.IsPendingInlineGitEnrollment(requestId) : surface.IsPendingStacksBuildRead(requestId)) ||
                surface.HasOriginalDecisionSource(requestId) ||
                decision is not { IsCompleted: false }) return false;
            dismissed.Cancel();
            return true;
        }
        bool DeferOwnerClose()
        {
            if (!DismissPending()) return false;
            if (!deferredOwnerClose)
            {
                deferredOwnerClose = true;
                stacksClose!.ResumeOwnerCloseAfterOriginalSettlement();
            }
            return true;
        }
        void OnEscape(object? sender, KeyEventArgs args)
        {
            if (args.Key != Key.Escape) return;
            if (gitEnrollment && surface is not null && !surface.HasOriginalGitDisplayAcknowledgement(requestId))
            {
                // Before display ACK the scoped choices are disabled, including
                // their keyboard shortcut. Do not pass Escape to the obscured editor.
                args.Handled = true;
                return;
            }
            if (DismissPending()) args.Handled = true;
        }
        void OnAuthoredClosePointerReleased(object? sender, PointerReleasedEventArgs args)
        {
            // The modal still blocks every other underlying action. Only the
            // real visible caption control supplies the ordinary owner close.
            if (args.InitialPressMouseButton != MouseButton.Left ||
                stacksClose?.FindAuthoredClose() is not { IsEffectivelyVisible: true, IsEnabled: true } close ||
                !ReferenceEquals(TopLevel.GetTopLevel(close), owner) ||
                !new Rect(close.Bounds.Size).Contains(args.GetPosition(close))) return;
            args.Handled = true;
            stacksClose.RequestAuthoredClose();
        }
        void OnOwnerClosed(object? sender, EventArgs args) => origin.Cancel();

        async Task<T> OnUi<T>(Func<T> callback) =>
            await Dispatcher.UIThread.InvokeAsync(() =>
                CloudflareOriginalExecutionGuard.InvokeOriginal(this, callback)).GetTask().ConfigureAwait(false);

        try
        {
            var initialize = await OnUi(() =>
            {
                lifetime.Token.ThrowIfCancellationRequested();
                if (!owner.IsVisible || OverlayLayer.GetOverlayLayer(owner) is not { } actualOverlay)
                    throw new InvalidOperationException("Return to the original Haven window to review this permission.");
                overlay = actualOverlay;
                var originalSurface = surface = new HomeApprovalCuiSurface(_runtime, _profiles, _permissions)
                {
                    ThemePreference = theme,
                    InlineRequestId = requestId,
                    IsLibraryReview = libraryReview,
                    LibrarySelection = documentTitle,
                    DismissOriginalGitEnrollment = gitEnrollment ? DismissPending : null,
                    OriginalOwnerAdmissionCurrent = () => !_retiring && !lifetime.IsCancellationRequested,
                    Focusable = true
                };
                focus = owner.FocusManager?.GetFocusedElement() as InputElement;
                var card = new Border
                {
                    Child = originalSurface, MaxWidth = 728, Margin = new Thickness(16), CornerRadius = new CornerRadius(18), ClipToBounds = true,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                card.Bind(Border.BackgroundProperty, owner.GetResourceObservable("CuiPanelBrush"));
                shield = new Grid
                {
                    Background = new SolidColorBrush(Color.FromArgb(94, 0, 0, 0)),
                    Children = { card }
                };
                shield.Bind(Layoutable.WidthProperty, new Binding("Bounds.Width") { Source = actualOverlay });
                shield.Bind(Layoutable.HeightProperty, new Binding("Bounds.Height") { Source = actualOverlay });
                KeyboardNavigation.SetTabNavigation(shield, KeyboardNavigationMode.Cycle);
                owner.Closed += OnOwnerClosed;
                return originalSurface.InitializeAsync(lifetime.Token);
            }).ConfigureAwait(false);
            await initialize.ConfigureAwait(false);
            var select = await OnUi(() => hosted?.ExpectedActor is { } expected
                ? surface!.FocusRequestAsync(requestId, expected, lifetime.Token)
                : surface!.FocusRequestAsync(requestId, lifetime.Token)).ConfigureAwait(false);
            if (!await select.ConfigureAwait(false))
                throw new InvalidOperationException("This permission request is no longer pending.");
            decision = await OnUi(() =>
            {
                lifetime.Token.ThrowIfCancellationRequested();
                if (!owner.IsVisible || !ReferenceEquals(overlay, OverlayLayer.GetOverlayLayer(owner)))
                    throw new InvalidOperationException("The Haven window closed before this request could be reviewed.");
                if (hosted is not null && (ResolveHavenHost?.Invoke() != hosted.Host || !surface!.IsForActor(hosted.Host.Actor)))
                    throw new UnauthorizedAccessException("The original Haven profile changed during review.");
                if (gitEnrollment && !surface!.IsPendingInlineGitEnrollment(requestId))
                    throw new UnauthorizedAccessException("The exact pending Git connection review is required.");
                var shieldCount = checked(owner.GetValue(InlineReviewShieldCountProperty) + 1);
                shieldCounted = true;
                owner.SetValue(InlineReviewShieldCountProperty, shieldCount);
                overlay!.Children.Add(shield!);
                surface!.Focus();
                var wait = surface.ObserveOriginalDecisionAsync(requestId, lifetime.Token);
                // Assign before registering user callbacks (even re-entrant handlers).
                decision = wait;
                if (stacksClose is not null)
                {
                    if (!surface.IsPendingStacksBuildRead(requestId))
                        throw new UnauthorizedAccessException("The original pending Stacks file review is required.");
                    scopedHandlersInstalled = true;
                    owner.SetValue(PendingStacksReadCloseProperty, DeferOwnerClose);
                    owner.AddHandler(InputElement.KeyDownEvent, OnEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
                    shield!.AddHandler(InputElement.PointerReleasedEvent, OnAuthoredClosePointerReleased,
                        RoutingStrategies.Tunnel, handledEventsToo: true);
                }
                if (gitEnrollment)
                {
                    owner.AddHandler(InputElement.KeyDownEvent, OnEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
                    gitEscapeInstalled = true;
                }
                hosted?.Mounted.TrySetResult();
                return wait;
            }).ConfigureAwait(false);
            observed = await decision.ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (dismissed.IsCancellationRequested && decision is { IsCanceled: true }
            && !origin.IsCancellationRequested)
        {
            dismissedWait = error;
        }
        catch (OperationCanceledException error) when (reportReviewExpiry && decision is { IsCanceled: true }
            && deadline.IsCancellationRequested && !origin.IsCancellationRequested)
        {
            // Classify only an actual canceled decision wait at our deadline,
            // never a faulted decision or caller/owner cancellation.
            expiredWait = error;
        }
        finally
        {
            if (surface is not null)
            {
                try
                {
                    var close = await OnUi(() => surface.CloseAndDrainAsync()).ConfigureAwait(false);
                    await close.ConfigureAwait(false);
                }
                catch (OperationCanceledException error) when ((ReferenceEquals(error, expiredWait) ||
                    ReferenceEquals(error, dismissedWait)) && !origin.IsCancellationRequested)
                {
                    // The surface may replay the very same decision wait during
                    // drain. No distinct cleanup error or aggregate is absorbed.
                }
                finally
                {
                    await OnUi(() =>
                    {
                        if (scopedHandlersInstalled)
                        {
                            owner.ClearValue(PendingStacksReadCloseProperty);
                            owner.RemoveHandler(InputElement.KeyDownEvent, OnEscape);
                            shield!.RemoveHandler(InputElement.PointerReleasedEvent, OnAuthoredClosePointerReleased);
                        }
                        if (gitEscapeInstalled) owner.RemoveHandler(InputElement.KeyDownEvent, OnEscape);
                        if (shield is not null) overlay?.Children.Remove(shield);
                        if (shieldCounted)
                        {
                            shieldCounted = false;
                            owner.SetValue(InlineReviewShieldCountProperty, owner.GetValue(InlineReviewShieldCountProperty) - 1);
                        }
                        owner.Closed -= OnOwnerClosed;
                        if (focus is { IsEffectivelyVisible: true }) focus.Focus();
                        return true;
                    }).ConfigureAwait(false);
                }
            }
        }
        if (dismissedWait is not null && !gitEnrollment)
            throw new HomePendingStacksReadDismissedException(dismissedWait);
        if (expiredWait is not null)
        {
            origin.Token.ThrowIfCancellationRequested();
            throw new HomeInlineReviewExpiredException(expiredWait);
        }
        return observed;
    }
}
