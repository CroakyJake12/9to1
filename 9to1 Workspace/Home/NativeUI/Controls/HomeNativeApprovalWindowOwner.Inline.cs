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

public sealed partial class HomeNativeApprovalWindowOwner
{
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
        bool reportReviewExpiry = false) =>
        StartInlineOriginal(owner, requestId, cancellationToken, reportReviewExpiry, null);

    private Task StartInlineOriginal(Window owner, string requestId, CancellationToken cancellationToken,
        bool reportReviewExpiry, StacksCloseControls? stacksClose)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        cancellationToken.ThrowIfCancellationRequested();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task actual;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_retiring || _close is not null, this);
            if (_inlineApproval is { IsCompleted: false })
                throw new InvalidOperationException("Finish the permission request already open in Haven.");
            actual = _inlineApproval = PresentInlineCoreAsync(start.Task, owner, requestId, cancellationToken, reportReviewExpiry, stacksClose);
        }
        start.SetResult();
        return actual;
    }

    private async Task PresentInlineCoreAsync(Task start, Window owner, string requestId, CancellationToken caller,
        bool reportReviewExpiry, StacksCloseControls? stacksClose)
    {
        await start.ConfigureAwait(false);
        using var origin = CancellationTokenSource.CreateLinkedTokenSource(caller, _inlineLifetime.Token);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var dismissed = new CancellationTokenSource();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(origin.Token, deadline.Token, dismissed.Token);
        using var originalScope = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        HomeApprovalCuiSurface? surface = null;
        OverlayLayer? overlay = null;
        Grid? shield = null;
        var shieldCounted = false;
        InputElement? focus = null;
        Task? decision = null;
        OperationCanceledException? expiredWait = null;
        OperationCanceledException? dismissedWait = null;
        var deferredOwnerClose = false;
        var scopedHandlersInstalled = false;
        bool DismissPending()
        {
            if (dismissed.IsCancellationRequested) return true;
            if (origin.IsCancellationRequested || deadline.IsCancellationRequested || surface is null ||
                !surface.IsPendingStacksBuildRead(requestId) || surface.HasOriginalDecisionSource(requestId) ||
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
            if (args.Key == Key.Escape && DismissPending()) args.Handled = true;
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
                    throw new InvalidOperationException("Open Build in the Haven window to review this permission.");
                overlay = actualOverlay;
                var originalSurface = surface = new HomeApprovalCuiSurface(_runtime, _profiles, _permissions)
                {
                    InlineRequestId = requestId,
                    OriginalOwnerAdmissionCurrent = () => !_retiring && !lifetime.IsCancellationRequested,
                    Focusable = true
                };
                focus = owner.FocusManager?.GetFocusedElement() as InputElement;
                var card = new Border
                {
                    Child = originalSurface, MaxWidth = 560, Margin = new Thickness(20), CornerRadius = new CornerRadius(16),
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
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
            var select = await OnUi(() => surface!.FocusRequestAsync(requestId, lifetime.Token)).ConfigureAwait(false);
            if (!await select.ConfigureAwait(false))
                throw new InvalidOperationException("This permission request is no longer pending.");
            decision = await OnUi(() =>
            {
                lifetime.Token.ThrowIfCancellationRequested();
                if (!owner.IsVisible || !ReferenceEquals(overlay, OverlayLayer.GetOverlayLayer(owner)))
                    throw new InvalidOperationException("The Haven window closed before this request could be reviewed.");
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
                return wait;
            }).ConfigureAwait(false);
            await decision.ConfigureAwait(false);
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
        if (dismissedWait is not null)
            throw new HomePendingStacksReadDismissedException(dismissedWait);
        if (expiredWait is not null)
        {
            origin.Token.ThrowIfCancellationRequested();
            throw new HomeInlineReviewExpiredException(expiredWait);
        }
    }
}
