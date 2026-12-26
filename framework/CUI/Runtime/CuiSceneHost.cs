using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Language;
using CakeOS.Cui.Themes;

namespace CakeOS.Cui.Runtime;

public enum CuiSceneAvailabilityState { Ready, Degraded, Unavailable }
public sealed record CuiSceneAvailability(CuiSceneAvailabilityState State, string Code, string Message);

/// <summary>Native host performs the real Home compatibility, authentication and required service handshake here.</summary>
public interface ICuiSceneReadiness
{
    ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken);
}

public sealed record CuiNativeScene(string AppId, string Title, string Surface, CuiDocument Document,
    ICuiBindingContext Bindings, ICuiActionDispatcher Actions, ICuiSceneReadiness Readiness)
{
    // Supplied by the host's canonical profile/theme authority; null inherits the current canonical appearance.
    public CuiAppearance? Appearance { get; init; }
    /// <summary>Borrowed canonical Home preference context, including authorised offline cache.
    /// The source owner retains its lifetime; a scene retires only its own subscriptions.</summary>
    public CuiThemePreferenceContext? ThemePreference { get; init; }
    /// <summary>Optional selected-app chrome scope. The scene keeps its original
    /// content, readiness and action owners while its presentation follows this app.</summary>
    public CuiScenePresentationScope? PresentationScope { get; init; }
    /// <summary>Trusted in-process owning app factories for typed native Object controls.</summary>
    public CuiControlRegistry? ControlRegistry { get; init; }
    /// <summary>Optional synchronous native-owner observation for each publication notification.
    /// False retires this attempt; neither true nor absence grants authority or establishes readiness.
    /// The callback must not await, acquire owner locks, or publish UI. Predicate errors remain original failures.</summary>
    public Func<bool>? IsPublicationCurrent { get; init; }
}

/// <summary>Retained canonical CUI scene adapter, shared by native app windows and embedded Desktop surfaces.</summary>
public sealed class CuiSceneHost : ContentControl, IDisposable
{
    /// <summary>Embedded scenes inherit the containing window’s notification
    /// destination. Reporting affects presentation only, never the action result.</summary>
    public static readonly AttachedProperty<Action<CuiActionFailure>?> ActionNoticeProperty =
        AvaloniaProperty.RegisterAttached<CuiSceneHost, Control, Action<CuiActionFailure>?>("ActionNotice", inherits: true);

    private readonly CuiControlRegistry _registry;
    private readonly Func<Exception, bool>? _isSettledActionFailure;

    public CuiSceneHost(CuiControlRegistry? registry = null, Func<Exception, bool>? isSettledActionFailure = null)
    {
        _registry = registry ?? new();
        _isSettledActionFailure = isSettledActionFailure;
        // Inherited chrome defaults also apply when an existing shell embeds this host.
        // A content control with its own authored font retains that local value.
        FontFamily = new Avalonia.Media.FontFamily(CuiNativeHost.BundledInterfaceFontFamily);
        FontWeight = CuiTypography.BodyWeight;
    }
    private CuiControlLoader? _loader;
    private CuiControlLoader? _failureLoader;
    private CuiViewModel? _failureModel;
    // Transient action-failure notice state (owner directive 21 November).
    private Grid? _actionBannerLayout;
    private Control? _actionBannerOriginal;
    private Control? _actionBannerControl;
    private DispatcherTimer? _actionBannerTimer;
    private CancellationTokenSource? _actionBannerCts;
    private int _actionBannerGeneration;
    internal TimeSpan GuardedActionBannerDuration { get; set; } = TimeSpan.FromSeconds(6);
    public CuiActionFailure? LastActionFailure { get; private set; }
    private Avalonia.Controls.ResourceDictionary? _visualResources;
    private CuiSceneThemeBinding? _themeBinding;
    private CuiNativeScene? _currentScene;
    private bool _ownsBackdrop;
    private bool _publishingPresentation;
    private CuiScenePresentationScope? _pendingPresentation, _appliedPresentation;

    private readonly CancellationTokenSource _lifetime = new();
    private long _generation;
    private bool _disposed;
    public CuiSceneAvailability? Availability { get; private set; }
    public IReadOnlyList<CuiDiagnostic> Diagnostics { get; private set; } = [];


    private const int MaximumOriginalPublications = 128;
    private sealed class OriginalPublication
    {
        internal Task<CuiSceneAvailability>? Show;
        internal Func<bool>? IsPublicationCurrent;
        internal long Generation;
        internal Task<CuiSceneAvailability>? Readiness;
        internal Task? ShowBody;
        internal Task? NativePublication;
        internal Exception? ReadinessCancellation;
        internal List<OperationCanceledException> SourceWithdrawals { get; } = [];
        internal List<(Exception Wrapper, Exception[] Causes)> ProducedShowFailures { get; } = [];
        internal CuiControlLoader? Loader;
        internal Control? Root;
        // A failure banner decorates the same primary Root; it never becomes a new
        // action owner. Retain the exact composed mount separately from that root.
        internal Grid? FailureLayout;
        internal Avalonia.Controls.ResourceDictionary? Resources;
        internal CuiSceneThemeBinding? ThemeBinding;
        internal Task? Actions;
        internal Task? TerminalActions;
        internal bool Retired;
        internal bool DisposeAttempted;
        internal List<Exception> Errors { get; } = [];
        internal Exception[] ReportedShowErrors = []; // Immutable original-cause refs already reported by this Show.
    }

    private readonly object _originalGate = new();
    private readonly List<OriginalPublication> _originalPublications = [];
    private int _ownerMode; // 0 fresh, 1 legacy-only, 2 optional guarded owner.
    private Task? _originalClose;
    private Exception? _capacityRefusal;
    private OperationCanceledException? _ownerClosedRefusal;
    private CuiControlLoader? _contentLoader;
    private Control? _contentRoot;

    /// <summary>The SAME optional-owner close, once requested. Completion is settlement, not action success.</summary>
    public Task? OriginalClose { get { lock (_originalGate) return _originalClose; } }

    /// <summary>
    /// Captures the actual loader action settlement for this same successfully shown,
    /// currently mounted guarded publication. Call on the UI thread after action admission.
    /// The snapshot includes already accepted actions, not future clicks, and is not a
    /// success or authority witness. An external navigation owner must join it; an action
    /// must never await a snapshot containing itself. A replacement Show cannot stand in
    /// for the supplied original, and closing or retired publications refuse capture.
    /// </summary>
    public Task CaptureOriginalActionSettlement(Task<CuiSceneAvailability> originalShow)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(originalShow);
        OriginalPublication publication;
        lock (_originalGate)
        {
            publication = _originalPublications.FirstOrDefault(item => ReferenceEquals(item.Show, originalShow))
                ?? throw new InvalidOperationException("Retain the exact guarded scene Show task to capture its actions.");
            DemandSameMountedPublication();
        }

        bool current;
        // The owner predicate is external code. Do not call it while holding the
        // publication lock, and recheck custody if it retires or replaces the scene.
        try { current = publication.IsPublicationCurrent!(); }
        catch (Exception error) { AddOriginal(publication.Errors, error); throw; }
        lock (_originalGate)
        {
            DemandSameMountedPublication();
            if (!current)
                throw new InvalidOperationException("The original scene owner no longer admits action settlement capture.");
            return publication.Loader!.WhenActionsIdleAsync();
        }

        void DemandSameMountedPublication()
        {
            if (_ownerMode != 2 || _originalClose is not null || _disposed ||
                !originalShow.IsCompletedSuccessfully || publication.IsPublicationCurrent is null ||
                publication.Generation != Interlocked.Read(ref _generation) ||
                publication.Retired || publication.DisposeAttempted || publication.Loader is null || publication.Root is null ||
                !ReferenceEquals(_loader, publication.Loader) || !ReferenceEquals(_contentLoader, publication.Loader) ||
                !HasSameMountedOriginalRoot(publication))
                throw new InvalidOperationException("Only the same live mounted guarded scene can capture its action settlement.");
        }
    }

    public Task<CuiSceneAvailability> ShowAsync(CuiNativeScene scene, CancellationToken cancellationToken = default)
    {
        var predicate = scene?.IsPublicationCurrent;
        if (predicate is null)
        {
            lock (_originalGate)
            {
                if (_ownerMode == 2)
                    return Task.FromException<CuiSceneAvailability>(new InvalidOperationException(
                        "An optional guarded owner requires the same guarded lifetime for every scene."));
                if (scene is not null) _ownerMode = 1;
            }
            return ShowCoreAsync(scene!, null, null, cancellationToken); // Original legacy path.
        }

        var start = new TaskCompletionSource(); // Publish before any readiness/native callback.
        var original = AdmitOriginalShow(start.Task, scene!, predicate, cancellationToken);
        start.SetResult();
        return original;
    }

    private Task<CuiSceneAvailability> AdmitOriginalShow(Task start, CuiNativeScene scene,
        Func<bool> predicate, CancellationToken cancellationToken)
    {
        OriginalPublication publication;
        Task<CuiSceneAvailability> original;
        lock (_originalGate)
        {
            if (_ownerMode == 1 || _originalClose is not null || _disposed)
                return Task.FromException<CuiSceneAvailability>(new InvalidOperationException(
                    "Optional guarded publication requires a fresh, open host."));
            if (_originalPublications.Count >= MaximumOriginalPublications)
                return Task.FromException<CuiSceneAvailability>(OriginalCapacityRefusal());
            _ownerMode = 2;
            // Admission, not continuation scheduling, defines replacement order. The old
            // mounted root may remain visible while readiness waits, but cannot admit a
            // new action snapshot after this Show has taken publication custody.
            publication = new OriginalPublication
            {
                IsPublicationCurrent = predicate,
                Generation = Interlocked.Increment(ref _generation)
            };
            original = publication.Show = RunOriginalShowAsync(start, publication, scene, predicate, cancellationToken);
            _originalPublications.Add(publication);
        }
        return original;
    }

    private async Task<CuiSceneAvailability> RunOriginalShowAsync(Task start, OriginalPublication publication,
        CuiNativeScene scene, Func<bool> predicate, CancellationToken cancellationToken)
    {
        await start.ConfigureAwait(false);
        try
        {
            var actual = ShowCoreAsync(scene, publication, predicate, cancellationToken);
            publication.ShowBody = actual;
            return await actual.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            CaptureOriginalStage(publication, publication.ShowBody, error);
            // A faulted/synchronous OCE is a retained fault. Only an exact owner-produced
            // withdrawal or the actual canceled readiness Task keeps canceled Show status.
            ThrowOriginalShow(publication);
            throw;
        }
    }

    /// <summary>
    /// Seals optional-owner admission and publishes one original close before cancellation.
    /// The native owner MUST join this outside accepted load/action dependencies, while its dispatcher lives.
    /// Guarded Show retains retirement; it never joins the action that may be awaiting that same Show.
    /// Unsupported loader observer/partial-disposal outcomes remain explicit; this is no success witness.
    /// Legacy-only hosts continue to use their original Dispose contract.
    /// </summary>
    public Task CloseOriginalAsync()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task original;
        lock (_originalGate)
        {
            if (_originalClose is not null) return _originalClose;
            if (_ownerMode == 1)
                return Task.FromException(new InvalidOperationException("Legacy-only hosts retain the original Dispose contract."));
            _ownerMode = 2;
            _ownerClosedRefusal ??= new OperationCanceledException("The original CUI owner closed.");
            original = _originalClose = CloseOriginalCoreAsync(start.Task);
        }
        start.SetResult();
        return original;
    }

    private async Task CloseOriginalCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var errors = new List<Exception>();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _disposed = true;
                CancelActionBannerExpiry();
                _actionBannerControl = null;
                Interlocked.Increment(ref _generation);
                OriginalPublication[] admitted;
                lock (_originalGate) admitted = _originalPublications.ToArray();
                foreach (var publication in admitted) CaptureRetirement(publication, errors);
                AttemptOriginal(errors, _lifetime.Cancel);
                foreach (var publication in admitted) RetireOriginal(publication, errors);
            });
        }
        catch (Exception error) { AddOriginal(errors, error); }

        OriginalPublication[] originals;
        lock (_originalGate) originals = _originalPublications.ToArray();
        foreach (var publication in originals)
        {
            if (publication.Show is null) continue;
            try { await publication.Show.ConfigureAwait(false); }
            catch (Exception error) { CaptureOriginalStage(publication, publication.Show, error); }
        }
        // All admitted Show work has settled. No new loader/banner admission is permitted.
        // A pending readiness/action that ignores cancellation remains a genuinely pending close.
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var publication in originals) RetireOriginal(publication, errors);
            });
        }
        catch (Exception error) { AddOriginal(errors, error); }
        foreach (var publication in originals)
        {
            if (publication.Actions is { } pipeline)
                await JoinOriginalTaskAsync(pipeline, errors).ConfigureAwait(false);
            if (publication.TerminalActions is { } terminal)
                await JoinOriginalTaskAsync(terminal, errors).ConfigureAwait(false);
            // The original Show Task and every original stage are settled. Keep its exact
            // recorded causes, including faulted OCEs and known withdrawal causes; never
            // replace them with an await-generated TaskCanceledException or lose a sibling.
            foreach (var error in publication.Errors) AddOriginal(errors, error);
        }
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Sealed ownership, SAME assigned root and loader: no arbitrary Content alias cleanup.
                if (_contentLoader is not null && ReferenceEquals(Content, _contentRoot))
                    AttemptOriginal(errors, () => Content = null);
                _contentLoader = null; _contentRoot = null;
                _loader = null; _failureLoader = null; _failureModel = null;
                foreach (var publication in originals)
                {
                    if (publication.Resources is { } resources)
                        AttemptOriginal(errors, () => Resources.MergedDictionaries.Remove(resources));
                }
                _visualResources = null; _themeBinding = null; _currentScene = null;
                AttemptOriginal(errors, _lifetime.Dispose);
            });
        }
        catch (Exception error) { AddOriginal(errors, error); }
        ThrowOriginalClose(errors, originals);
    }

    private OriginalPublication AdmitOriginalBanner()
    {
        lock (_originalGate)
        {
            if (_originalClose is not null || _disposed)
                throw _ownerClosedRefusal ??= new OperationCanceledException("The original CUI owner closed.");
            if (_originalPublications.Count >= MaximumOriginalPublications)
                throw OriginalCapacityRefusal();
            var publication = new OriginalPublication();
            _originalPublications.Add(publication); // Custody BEFORE factory/load callbacks.
            return publication;
        }
    }

    // Called under _originalGate only AFTER checking the actual unchanged capacity boundary.
    // A stable refusal object bounds repeated refused-observation custody; it is no currentness grant.
    private Exception OriginalCapacityRefusal() => _capacityRefusal ??= new InvalidOperationException(
        "Join the original owner close before admitting more retained CUI publications.");

    private static void CaptureRetirement(OriginalPublication publication, List<Exception> errors)
    {
        if (publication.Retired || publication.Loader is not { } loader) return;
        publication.Retired = true;
        // Actual accepted pipeline snapshot, retained persistently before any owning cancellation.
        AttemptOriginal(errors, () => publication.Actions = loader.WhenActionsIdleAsync());
    }

    private static void RetireOriginal(OriginalPublication publication, List<Exception> errors)
    {
        CaptureRetirement(publication, errors);
        AttemptOriginal(errors, () => publication.ThemeBinding?.Dispose());
        if (publication.DisposeAttempted || publication.Loader is not { } loader) return;
        publication.DisposeAttempted = true; // One original close attempt before callbacks.
        AttemptOriginal(errors, loader.Dispose);
        // Dispose publishes its terminal completion before cancellation/cleanup callbacks.
        // Capture even after a synchronous failure; the earlier action snapshot predates it.
        AttemptOriginal(errors, () => publication.TerminalActions = loader.WhenActionsIdleAsync());
    }

    private OriginalPublication? PublicationFor(CuiControlLoader? loader)
    {
        if (loader is null) return null;
        lock (_originalGate)
            return _originalPublications.FirstOrDefault(publication => ReferenceEquals(publication.Loader, loader));
    }

    // Pure identity checks only. A host-owned banner may wrap the original root, but
    // detached/foreign Content or a substituted child must never acquire capture authority.
    private bool HasSameMountedOriginalRoot(OriginalPublication publication)
    {
        var mounted = (Control?)publication.FailureLayout ?? publication.Root;
        if (mounted is null || !ReferenceEquals(_contentRoot, mounted) || !ReferenceEquals(Content, mounted)) return false;
        if (publication.FailureLayout is not { } layout) return true;
        var banner = PublicationFor(_failureLoader);
        return layout.Children.Count == 2 && ReferenceEquals(layout.Children[1], publication.Root) &&
            banner is { Retired: false, DisposeAttempted: false } && ReferenceEquals(banner.Root, layout);
    }

    private async Task<CuiSceneAvailability> ShowCoreAsync(CuiNativeScene scene, OriginalPublication? publication,
        Func<bool>? isPublicationCurrent, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(scene.AppId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scene.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(scene.Surface);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var generation = publication?.Generation ?? Interlocked.Increment(ref _generation);
        CuiSceneAvailability availability;
        try
        {
            if (publication is null)
                availability = await scene.Readiness.CheckAsync(request.Token).ConfigureAwait(false);
            else
            {
                var originalReadiness = scene.Readiness.CheckAsync(request.Token).AsTask();
                publication.Readiness = originalReadiness; // SAME raw owner Task, materialized once.
                availability = await originalReadiness.ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            if (publication is not null)
            {
                if (publication.Readiness?.IsCanceled == true) publication.ReadinessCancellation = error;
                CaptureOriginalStage(publication, publication.Readiness, error);
            }
            throw;
        }
        if (!Enum.IsDefined(availability.State) || string.IsNullOrWhiteSpace(availability.Code) || string.IsNullOrWhiteSpace(availability.Message))
            throw new InvalidOperationException("The scene readiness handshake returned an invalid result.");
        var originalNativePublication = Dispatcher.UIThread.InvokeAsync(() =>
        {
            request.Token.ThrowIfCancellationRequested();
            if (isPublicationCurrent is not null)
            {
                ShowGuarded(scene, availability, generation, publication!, isPublicationCurrent, request.Token);
                return;
            }
            if (_disposed || generation != Interlocked.Read(ref _generation)) return;
            var (next, root, diagnostics, nextTheme) = LoadLegacyScene(scene, availability);
            var old = _loader;
            var oldTheme = _themeBinding;
            next.ActionFailed += (_, failure) => ShowActionFailure(next, failure);
            _failureLoader?.Dispose(); _failureLoader = null; _failureModel = null; LastActionFailure = null;
            _loader = next;
            _currentScene = scene;
            _appliedPresentation = null;
            _themeBinding = nextTheme;
            _ownsBackdrop = next.RootOwnsBackdrop;
            if (_visualResources is not null) Resources.MergedDictionaries.Remove(_visualResources);
            _visualResources = nextTheme.Resources;
            Resources.MergedDictionaries.Add(_visualResources);
            nextTheme.SynchronizeCurrent();
            ApplySceneChrome(_visualResources, () => !_disposed && ReferenceEquals(_themeBinding, nextTheme));
            Content = root;
            Diagnostics = diagnostics;
            Availability = availability;
            oldTheme?.Dispose();
            old?.Dispose();
        }).GetTask();
        if (publication is not null) publication.NativePublication = originalNativePublication;
        try { await originalNativePublication.ConfigureAwait(false); }
        catch (Exception error)
        {
            if (publication is not null) CaptureOriginalStage(publication, originalNativePublication, error);
            throw;
        }
        return availability;
    }

    private (CuiControlLoader Loader, Control Root, IReadOnlyList<CuiDiagnostic> Diagnostics, CuiSceneThemeBinding Theme)
        LoadLegacyScene(CuiNativeScene scene, CuiSceneAvailability availability)
    {
        var next = new CuiControlLoader(_registry);
        CuiSceneThemeBinding? theme = null;
        try
        {
            ConfigureSceneLoader(next, scene);
            if (availability.State == CuiSceneAvailabilityState.Ready)
            {
                next.SetBindingContext(scene.Bindings);
                next.SetActionDispatcher(scene.Actions);
            }
            else
            {
                var status = new CuiViewModel();
                status.Set("AvailabilityMessage", availability.Message);
                next.SetBindingContext(status);
                next.SetActionDispatcher(status);
            }
            var document = availability.State == CuiSceneAvailabilityState.Ready ? scene.Document :
                new CuiRichParser().Parse("<Cui><Container Type=\"Vertical Stack\"><Text id=\"scene-availability\" text=\"{Binding AvailabilityMessage}\" accessible-name=\"Application availability\" /></Container></Cui>");
            var loaded = next.TryLoad(document);
            if (loaded.Root is null || loaded.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The canonical CUI scene did not produce a usable root control. " +
                    string.Join("; ", loaded.Diagnostics.Where(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error)
                        .Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
            next.WireBindings(loaded.Root);
            // A failed replacement attempt must not freeze the retained scene.
            // Liveness follows the exact mounted binding, not the latest Show generation.
            bool CanPublish() => !_disposed && ReferenceEquals(_themeBinding, theme);
            theme = new CuiSceneThemeBinding(scene, CanPublish, resources => ApplySceneChrome(resources, CanPublish));
            return (next, loaded.Root, loaded.Diagnostics, theme);
        }
        catch (Exception error)
        {
            var errors = new List<Exception> { error };
            AttemptOriginal(errors, () => theme?.Dispose());
            AttemptOriginal(errors, next.Dispose);
            ThrowOriginal(errors);
            throw;
        }
    }

    private void ShowActionFailure(CuiControlLoader sender, CuiActionFailure failure)
    {
        if (_disposed || !ReferenceEquals(sender, _loader)) return;
        LastActionFailure = failure;
        Diagnostics = Diagnostics.Append(new CuiDiagnostic(failure.Code, failure.Cancelled ? CuiDiagnosticSeverity.Info : CuiDiagnosticSeverity.Error,
            failure.Message, default)).ToArray();
        if (GetValue(ActionNoticeProperty) is { } notify)
        {
            notify(failure);
            return;
        }
        // Owner directive 21 November: an action failure is a NOTIFICATION, not a persistent
        // banner. The scene used to keep the status row mounted forever (a stale "could not
        // complete" sentence outliving its cause by hours). It now shows briefly and removes
        // itself; a newer failure restarts the notice. Diagnostics and LastActionFailure are
        // untouched, so tests, tooling and the retained-cause chain keep the full record.
        var bannerLayout = _actionBannerLayout;
        if (bannerLayout is null || !ReferenceEquals(Content, bannerLayout))
        {
            if (_failureModel is null)
            {
                _failureModel = new CuiViewModel();
                _failureLoader = new CuiControlLoader(_registry);
                if (_currentScene is { } currentScene) ConfigureSceneLoader(_failureLoader, currentScene);
                _failureLoader.SetBindingContext(_failureModel);
            }
            var banner = _failureLoader!.Load(new CuiRichParser().Parse(
                "<Cui><Text id=\"scene-action-status\" text=\"{Binding ActionStatus}\" text-wrapping=\"Wrap\" margin=\"12\" /></Cui>")) ?? throw new InvalidDataException("The action status CUI did not produce a control.");
            var original = Content as Control;
            Content = null;
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            layout.Children.Add(banner);
            if (original is not null) { Grid.SetRow(original, 1); layout.Children.Add(original); }
            Content = bannerLayout = layout;
            _actionBannerLayout = layout;
            _actionBannerOriginal = original;
        }
        _failureModel!.Set("ActionStatus", failure.Message);
        _actionBannerTimer?.Stop();
        _actionBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        var generation = ++_actionBannerGeneration;
        _actionBannerTimer.Tick += (_, _) =>
        {
            _actionBannerTimer!.Stop();
            if (_disposed || generation != _actionBannerGeneration) return;
            _failureModel?.Set("ActionStatus", string.Empty);
            if (ReferenceEquals(Content, _actionBannerLayout) && _actionBannerOriginal is not null)
                Content = _actionBannerOriginal;
            _actionBannerLayout = null;
        };
        _actionBannerTimer.Start();
    }



    private void ShowGuarded(CuiNativeScene scene, CuiSceneAvailability availability, long generation,
        OriginalPublication publication, Func<bool> isPublicationCurrent, CancellationToken cancellationToken)
    {
        CuiControlLoader? next = null;
        Control? root = null;
        Avalonia.Controls.ResourceDictionary? visualResources = null;
        OriginalPublication? previous = null;
        OriginalPublication? previousFailure = null;
        var transferred = false;
        var complete = false;
        var errors = publication.Errors;
        try
        {
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
            bool CanPublish() => !_disposed && !publication.Retired &&
                ReferenceEquals(_themeBinding, publication.ThemeBinding) && isPublicationCurrent();
            publication.ThemeBinding = new CuiSceneThemeBinding(scene, CanPublish,
                resources => ApplySceneChrome(resources, CanPublish));
            visualResources = publication.Resources = publication.ThemeBinding.Resources;
            next = publication.Loader = new CuiControlLoader(_registry);
            ConfigureSceneLoader(next, scene);
            if (availability.State == CuiSceneAvailabilityState.Ready)
            {
                next.SetBindingContext(scene.Bindings);
                next.SetActionDispatcher(scene.Actions);
            }
            else
            {
                var status = new CuiViewModel();
                status.Set("AvailabilityMessage", availability.Message);
                next.SetBindingContext(status);
                next.SetActionDispatcher(status);
            }
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
            var document = availability.State == CuiSceneAvailabilityState.Ready ? scene.Document :
                new CuiRichParser().Parse("<Cui><Container Type=\"Vertical Stack\"><Text id=\"scene-availability\" text=\"{Binding AvailabilityMessage}\" accessible-name=\"Application availability\" /></Container></Cui>");
            var loaded = next.TryLoad(document);
            root = publication.Root = loaded.Root;
            var ownsBackdrop = next.RootOwnsBackdrop;
            if (root is null || loaded.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The canonical CUI scene did not produce a usable root control. " +
                    string.Join("; ", loaded.Diagnostics.Where(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error)
                        .Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
            next.WireBindings(root);
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
            var originalLoader = next;
            next.ActionFailed += (_, failure) => ShowGuardedActionFailure(originalLoader, failure, generation, isPublicationCurrent);
            if (_visualResources is { } oldResources)
                Publish(() => Resources.MergedDictionaries.Remove(oldResources));
            _visualResources = visualResources;
            Publish(() => Resources.MergedDictionaries.Add(visualResources));
            Publish(() => SetValue(ThemeVariantScope.RequestedThemeVariantProperty,
                SceneResource<Avalonia.Styling.ThemeVariant>(visualResources, "CuiSceneThemeVariant")));
            Publish(() => { _ownsBackdrop = ownsBackdrop; Background = ownsBackdrop ? Avalonia.Media.Brushes.Transparent : SceneResource<Avalonia.Media.IBrush>(visualResources, "CuiBackgroundBrush"); });
            Publish(() => Foreground = SceneResource<Avalonia.Media.IBrush>(visualResources, "CuiTextBrush"));

            previous = PublicationFor(_loader);
            previousFailure = PublicationFor(_failureLoader);
            CancelActionBannerExpiry();
            _actionBannerControl = null;
            _failureLoader = null; _failureModel = null; LastActionFailure = null;
            _loader = next;
            _currentScene = scene;
            _appliedPresentation = null;
            _themeBinding = publication.ThemeBinding;
            _contentLoader = next; _contentRoot = root; // Exact assigned Content custody before its notification.
            transferred = true;
            Publish(publication.ThemeBinding.SynchronizeCurrent);
            Publish(() => Content = root);
            Publish(() => Diagnostics = loaded.Diagnostics);
            Publish(() => Availability = availability);
            complete = true;
        }
        catch (Exception error) { AddOriginal(errors, error); }

        if (!complete)
        {
            var ownsContent = transferred && ReferenceEquals(_loader, next) &&
                ReferenceEquals(_contentLoader, next) && ReferenceEquals(Content, _contentRoot);
            if (ReferenceEquals(_loader, next)) _loader = null;
            if (ownsContent)
            {
                _contentLoader = null; _contentRoot = null;
                AttemptOriginal(errors, () => Content = null);
            }
            if (visualResources is not null)
            {
                if (ReferenceEquals(_visualResources, visualResources)) _visualResources = null;
                AttemptOriginal(errors, () => Resources.MergedDictionaries.Remove(visualResources));
            }
            RetireOriginal(publication, errors);
        }
        if (transferred)
        {
            if (previousFailure is not null) RetireOriginal(previousFailure, errors);
            if (previous is not null) RetireOriginal(previous, errors);
        }
        if (complete) AttemptOriginal(errors, () => DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication));
        publication.ReportedShowErrors = errors.ToArray(); // Preserve prefix without clearing later error custody.
        ThrowOriginalShow(publication);

        void Publish(Action write)
        {
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
            write();
            DemandPublicationCurrent(generation, isPublicationCurrent, cancellationToken, publication);
        }
    }


    private void ShowGuardedActionFailure(CuiControlLoader sender, CuiActionFailure failure,
        long generation, Func<bool> isPublicationCurrent)
    {
        if (_disposed || !ReferenceEquals(sender, _loader)) return;
        lock (_originalGate)
            if (_originalClose is not null) return; // Sealed observer retires before any host history/model mutation.
        var originalOwner = PublicationFor(sender);
        OriginalPublication? publication = null;
        CuiControlLoader? acquired = null;
        CuiViewModel? model = null;
        Grid? layout = null;
        var complete = false;
        var errors = new List<Exception>();
        try
        {
            var notify = GetValue(ActionNoticeProperty);
            // A notification does not create a scene child. Retain the
            // callback under this actual scene without reserving a banner.
            publication = notify is not null && originalOwner is not null ? originalOwner : AdmitOriginalBanner();
            errors = publication.Errors;
            DemandPublicationCurrent(generation, isPublicationCurrent, CancellationToken.None, publication);
            if (originalOwner is null || originalOwner.Retired || originalOwner.DisposeAttempted ||
                !ReferenceEquals(originalOwner.Loader, sender) || !ReferenceEquals(_contentLoader, sender) ||
                !HasSameMountedOriginalRoot(originalOwner))
                throw new InvalidOperationException("Only the same mounted primary CUI scene can acquire its failure banner.");
            Publish(() => LastActionFailure = failure);
            Publish(() => Diagnostics = Diagnostics.Append(new CuiDiagnostic(failure.Code,
                failure.Cancelled ? CuiDiagnosticSeverity.Info : CuiDiagnosticSeverity.Error, failure.Message, default)).ToArray());
            if (notify is not null)
            {
                Publish(() => notify(failure));
                return;
            }
            model = _failureModel;
            if (model is null)
            {
                model = new CuiViewModel();
                acquired = publication.Loader = new CuiControlLoader(_registry);
                if (_currentScene is { } currentScene) ConfigureSceneLoader(acquired, currentScene);
                acquired.SetBindingContext(model);
                var banner = acquired.Load(new CuiRichParser().Parse(
                    "<Cui><Text id=\"scene-action-status\" text=\"{Binding ActionStatus}\" IsVisible=\"{Binding ActionStatusVisible}\" text-wrapping=\"Wrap\" margin=\"12\" /></Cui>"))
                    ?? throw new InvalidDataException("The action status CUI did not produce a control.");
                acquired.WireBindings(banner);
                DemandPublicationCurrent(generation, isPublicationCurrent, CancellationToken.None, publication);
                var original = Content as Control;
                _failureLoader = acquired; _failureModel = model;
                Publish(() => Content = null);
                layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
                Publish(() => layout.Children.Add(banner));
                if (original is not null)
                {
                    Publish(() => Grid.SetRow(original, 1));
                    Publish(() => layout.Children.Add(original));
                }
                publication.Root = layout;
                originalOwner.FailureLayout = layout;
                _actionBannerControl = banner;
                _contentLoader = sender; _contentRoot = layout;
                Publish(() => Content = layout);
            }
            Publish(() =>
            {
                model.Set("ActionStatus", failure.Message);
                model.Set("ActionStatusVisible", true);
            });
            // Auto-expire the visual notice after 6 seconds on guarded scenes too (owner directive 21 November),
            // collapsing row 0 without detaching the mounted layout or clearing retained Diagnostics/LastActionFailure.
            CancelActionBannerExpiry();
            var bannerCts = new CancellationTokenSource();
            _actionBannerCts = bannerCts;
            var bannerGeneration = ++_actionBannerGeneration;
            var bannerModel = model;
            var bannerWidget = _actionBannerControl;
            var bannerDuration = GuardedActionBannerDuration;
            _ = ExpireGuardedActionBannerAsync(Dispatcher.UIThread, sender, bannerModel, bannerWidget, bannerGeneration, bannerDuration, bannerCts.Token);
            complete = true;
        }
        catch (Exception error)
        {
            AddOriginal(errors, error);
            if (publication is null && originalOwner is not null) AddOriginal(originalOwner.Errors, error);
        }

        if (!complete && acquired is not null)
        {
            var ownsContent = ReferenceEquals(_loader, sender) && ReferenceEquals(_failureLoader, acquired) &&
                ReferenceEquals(_contentLoader, sender) && layout is not null &&
                ReferenceEquals(Content, layout) && ReferenceEquals(_contentRoot, layout);
            if (ReferenceEquals(_failureLoader, acquired)) _failureLoader = null;
            if (ReferenceEquals(_failureModel, model)) _failureModel = null;
            if (ownsContent)
            {
                _contentLoader = null; _contentRoot = null;
                AttemptOriginal(errors, () => Content = null);
            }
            RetireOriginal(publication!, errors);
        }
        // Our own observer errors remain in persistent owner custody. The loader's safe diagnostics
        // still cannot establish complete original dispatcher/observer exception fidelity.
        ThrowOriginal(errors);

        void Publish(Action write)
        {
            DemandPublicationCurrent(generation, isPublicationCurrent, CancellationToken.None, publication);
            write();
            DemandPublicationCurrent(generation, isPublicationCurrent, CancellationToken.None, publication);
        }
    }

    private void DemandPublicationCurrent(long generation, Func<bool> isPublicationCurrent,
        CancellationToken cancellationToken, OriginalPublication? publication = null)
    {
        DemandOwnerBeforeOrAfterPredicate();
        var current = isPublicationCurrent(); // A callback-thrown OCE remains an original fault.
        DemandOwnerBeforeOrAfterPredicate();
        if (!current) Withdraw(new OperationCanceledException("The original CUI scene publication retired."));

        void DemandOwnerBeforeOrAfterPredicate()
        {
            try { cancellationToken.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException error) { Withdraw(error); }
            lock (_originalGate)
                if (_originalClose is not null) Withdraw(_ownerClosedRefusal!);
            if (_disposed || generation != Interlocked.Read(ref _generation))
                Withdraw(new OperationCanceledException("The original CUI scene publication retired."));
        }
        void Withdraw(OperationCanceledException cause)
        {
            publication?.SourceWithdrawals.Add(cause); // Exact cause produced by this source check only.
            throw cause;
        }
    }

    private static void CaptureOriginalStage(OriginalPublication publication, Task? actual, Exception caught)
    {
        if (actual?.Exception is { InnerExceptions.Count: > 0 } group)
        {
            foreach (var cause in group.InnerExceptions)
            {
                var produced = publication.ProducedShowFailures.FirstOrDefault(item => ReferenceEquals(item.Wrapper, cause));
                if (produced.Wrapper is not null)
                    foreach (var original in produced.Causes) AddOriginal(publication.Errors, original);
                else AddOriginal(publication.Errors, cause); // Unknown/empty Aggregate stays opaque.
            }
        }
        else if (publication.Errors.Count == 0)
            AddOriginal(publication.Errors, caught); // Canceled Task with no earlier captured stage cause.
    }

    private static void ThrowOriginalShow(OriginalPublication publication)
    {
        var causes = publication.Errors.ToArray();
        publication.ReportedShowErrors = causes;
        if (causes.Length == 0) return;
        var sourceCanceled = causes.Length == 1 &&
            (ReferenceEquals(causes[0], publication.ReadinessCancellation) ||
             publication.SourceWithdrawals.Any(cause => ReferenceEquals(cause, causes[0])));
        if (causes.Length > 1 || causes[0] is OperationCanceledException && !sourceCanceled)
        {
            var failure = new AggregateException("Original CUI publication and independent cleanup failed.", causes);
            publication.ProducedShowFailures.Add((failure, causes)); // Exact own wrapper provenance, no Flatten.
            throw failure;
        }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(causes[0]).Throw();
    }

    private static void ThrowOriginalClose(List<Exception> errors, OriginalPublication[] originals)
    {
        // Reuse ONLY our own actually reported aggregate whose complete input sequence is
        // this final set. Independent later causes require a new compound result.
        foreach (var original in originals.Reverse())
            foreach (var produced in original.ProducedShowFailures.AsEnumerable().Reverse())
                if (produced.Causes.Length == errors.Count &&
                    produced.Causes.All(cause => errors.Any(error => ReferenceEquals(cause, error))))
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(produced.Wrapper).Throw();
        // Preserve the existing sole source-withdrawal cancellation result and exact cause.
        // It remains retained in this owner's publication ledger, never a success proof.
        // A faulted/synchronous OCE or canceled-readiness observation is not this source witness.
        if (errors.Count == 1 && errors[0] is OperationCanceledException &&
            !originals.Any(original => original.SourceWithdrawals.Any(cause => ReferenceEquals(cause, errors[0]))))
            throw new AggregateException("Original CUI close retained its exact original cancellation/fault cause.", errors);
        ThrowOriginal(errors);
    }

    private async Task JoinOriginalTaskAsync(Task original, List<Exception> errors)
    {
        try { await original.ConfigureAwait(false); }
        catch (Exception error)
        {
            // Await selects one cause from WhenAll. Preserve every actual fault payload,
            // including a payload that is itself an empty/unknown AggregateException.
            IEnumerable<Exception> causes;
            if (original.Exception is { } fault && fault.InnerExceptions.Count != 0)
                causes = fault.InnerExceptions;
            else causes = [error];

            // A conclusively effect-free settled action failure (verified by the host's
            // typed proof validator) is retained in the diagnostics ledger by its owner
            // but must not be counted as an outstanding retirement duty. It is honoured
            // only when EVERY cause of this task is verified; any mixed or unverified
            // fault graph stays a conservative retirement failure.
            var causeList = causes.ToList();
            var allSettled = causeList.Count > 0 && _isSettledActionFailure is { } validator
                && causeList.All(validator);
            if (allSettled) return;
            foreach (var cause in causeList) AddOriginal(errors, cause);
        }
    }

    private static void AddOriginal(List<Exception> errors, Exception error)
    {
        if (!errors.Any(original => ReferenceEquals(original, error))) errors.Add(error);
    }

    private static void AttemptOriginal(List<Exception> errors, Action callback)
    {
        try { callback(); }
        catch (Exception error) { AddOriginal(errors, error); }
    }

    private static void ThrowOriginal(List<Exception> errors)
    {
        if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException("Original CUI publication and independent cleanup failed.", errors);
    }

    public static async Task<Window> CreateWindowAsync(CuiNativeScene scene, double width = 1100, double height = 760,
        CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.IsPublicationCurrent is not null)
            throw new InvalidOperationException("Optional guarded scenes require a fresh explicit host and an independently joined native-owner CloseOriginalAsync.");
        var host = new CuiSceneHost(scene.ControlRegistry);
        try { await host.ShowAsync(scene, cancellationToken); }
        catch { host.Dispose(); throw; }
        var window = new Window { Title = scene.Title, Width = width, Height = height, Content = host };
        window.Closed += (_, _) => host.Dispose();
        return window;
    }

    private void ApplySceneChrome(ResourceDictionary resources, Func<bool> canPublish)
    {
        if (!canPublish()) return;
        SetValue(ThemeVariantScope.RequestedThemeVariantProperty,
            SceneResource<Avalonia.Styling.ThemeVariant>(resources, "CuiSceneThemeVariant"));
        if (!canPublish()) return;
        Background = _ownsBackdrop ? Avalonia.Media.Brushes.Transparent : SceneResource<Avalonia.Media.IBrush>(resources, "CuiBackgroundBrush");
        if (!canPublish()) return;
        Foreground = SceneResource<Avalonia.Media.IBrush>(resources, "CuiTextBrush");
    }

    /// <summary>
    /// Updates only the currently retained scene's visual app scope. Drafts,
    /// focus, native views, readiness and accepted actions keep their owners.
    /// False means the original publication was absent or revoked; no replacement
    /// scene is created and callers must not interpret this as route admission.
    /// </summary>
    public bool UpdatePresentationScope(CuiScenePresentationScope presentation)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(presentation);
        if (_disposed || _currentScene is null || _loader is null || _themeBinding is null ||
            _currentScene.IsPublicationCurrent?.Invoke() == false) return false;
        // Resource notifications can synchronously re-enter through the shared
        // host's bindings. Coalesce that observation; keep the latest selected
        // app without recursively rebuilding resources or losing a newer scope.
        _pendingPresentation = presentation;
        if (_publishingPresentation) return true;
        _publishingPresentation = true;
        try
        {
            while (_pendingPresentation is { } next)
            {
                _pendingPresentation = null;
                if (_appliedPresentation == next) continue;
                if (_currentScene is not { } scene || _loader is not { } loader || _themeBinding is not { } binding)
                    return false;
                bool Current() => !_disposed && ReferenceEquals(_loader, loader) &&
                    ReferenceEquals(_themeBinding, binding) && scene.IsPublicationCurrent?.Invoke() != false;
                if (!Current()) return false;
                // A revoked or failed publication may already have changed one provider. Do not
                // retain the earlier cache key and skip repainting that scope on readmission.
                _appliedPresentation = null;
                _currentScene = scene with { PresentationScope = next };
                binding.UpdatePresentationScope(next);
                if (!Current()) return false;
                loader.UpdatePresentationScope(next);
                if (!Current()) return false;
                _failureLoader?.UpdatePresentationScope(next);
                if (!Current()) return false;
                _appliedPresentation = next;
            }
            return true;
        }
        finally { _publishingPresentation = false; }
    }

    private static T SceneResource<T>(ResourceDictionary resources, string key) =>
        resources.TryGetResource(key, null, out var value) && value is T typed ? typed :
            throw new InvalidOperationException($"CUI_SCENE_THEME_RESOURCE: missing '{key}'.");

    private static void ConfigureSceneLoader(CuiControlLoader loader, CuiNativeScene scene)
    {
        var presentation = CuiSceneVisualResources.PresentationScope(scene);
        loader.SetSurface(presentation.Surface, presentation.AppId);
        if (scene.ThemePreference is { } context) loader.SetThemePreferenceContext(context);
        // An explicit scene appearance is a preview override. Otherwise leave
        // it unset so live Home appearance updates remain reactive.
        if (scene.Appearance is { } appearance) loader.SetAppearance(appearance);
    }

    public void Dispose()
    {
        lock (_originalGate)
        {
            if (_ownerMode == 2)
            {
                // The actual task is retained in OriginalClose. Native owners MUST independently join it.
                CloseOriginalAsync();
                return;
            }
        }
        if (_disposed) return;
        _disposed = true;
        CancelActionBannerExpiry();
        _actionBannerControl = null;
        Interlocked.Increment(ref _generation);
        _lifetime.Cancel();
        _themeBinding?.Dispose(); _themeBinding = null; _currentScene = null;
        _loader?.Dispose();
        _failureLoader?.Dispose(); _failureLoader = null; _failureModel = null;
        _loader = null;
        _lifetime.Dispose();
    }

    private void CancelActionBannerExpiry()
    {
        _actionBannerTimer?.Stop();
        _actionBannerTimer = null;
        var cts = _actionBannerCts;
        _actionBannerCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    private async Task ExpireGuardedActionBannerAsync(
        Dispatcher dispatcher,
        CuiControlLoader sender,
        CuiViewModel bannerModel,
        Control? bannerWidget,
        int bannerGeneration,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(duration, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancellationToken.IsCancellationRequested || _disposed) return;
        dispatcher.Post(() =>
        {
            if (cancellationToken.IsCancellationRequested || _disposed || bannerGeneration != _actionBannerGeneration) return;
            lock (_originalGate)
                if (_originalClose is not null) return;
            if (!ReferenceEquals(_loader, sender) || !ReferenceEquals(_failureModel, bannerModel)) return;
            bannerModel.Set("ActionStatus", string.Empty);
            bannerModel.Set("ActionStatusVisible", false);
        }, DispatcherPriority.Normal);
    }
}
