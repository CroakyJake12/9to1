#if !ANDROID
using System.ComponentModel;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Dulche.Runtime;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Application.Haven;
using Haven.Desktop.Accounts;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Automations;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Home;
using Haven.Desktop.Views.Shell;
using Haven.Core;
using Haven.SharedHeader;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.Discover;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.Accounts.Native;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        /// <summary>The embedded Haven frame owns the shared model/notifications/profile
        /// cluster. Availability is resolved from the real composed services; it is never
        /// invented from visual state or route text. It also implements the optional typed
        /// profile-data contract: the current principal is the genuine authenticated Home
        /// actor, and the automation gateway opens the real Home-owned library surface.
        /// Storage/usage windows are omitted when no canonical account-level service exists —
        /// they are never invented or claimed as globally un-tracked.</summary>
        private sealed partial class SharedHostContext(UnifiedWorkspaceHost host) : IHavenHostContext, IHavenProfileDataContext,
            IHavenHostMenusContext, IHavenResourceMonitorContext
        {
            private readonly UnifiedWorkspaceHost _host = host;
            private HavenHostMenusProjection? _hostMenus;

            public HavenHostMenusProjection? HostMenus => _hostMenus;

            public async Task<HavenHostMenusProjection?> RefreshHostMenusAsync(
                string action, CancellationToken cancellationToken = default)
            {
                var service = _host._services.GetService<V10HostMenusService>();
                if (service is null) return null;
                var model = ModelInfo;
                var unread = NotificationsUnreadCount;
                var principal = Profile;
                var view = await service.ApplyAsync(new NineToOne.V10.Contracts.HavenHostMenusRequest(
                    Action: string.IsNullOrWhiteSpace(action) ? "OpenProfileMenu" : action),
                    cancellationToken);
                if (!view.HavenHostMenusSectionDeclared) return null;
                var modelName = string.IsNullOrWhiteSpace(model?.Name) ? "Unknown" : model.Name;
                var modelLine = $"Model control: {modelName} · current selected route/status from Agent/runtime owner · opens shared picker (not a separate Haven configuration) · no illustrative loaded-model or context claim.";
                var monitorLine = $"Profile and resources: account menu items [{string.Join(", ", view.AccountMenuItems)}]; 9to1 Apps opens shared launcher for direct new Haven tab; model state {modelName} · observed generation speed Unknown · memory/resource availability Unknown · freshness Unknown (unavailable telemetry marked unknown).";
                var notificationLine = $"Notifications: shared list opens · actual unread {(unread is null ? "Unknown" : unread.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))} · select opens named source/action · mark read/dismiss change attention only · missing/revoked source explained without recreating item.";
                var settingsLine = $"Haven settings groups [{string.Join(", ", view.SettingsGroups)}] · General rows identify scope and open real controls/managers · Local services/model residency/storage cache lead to Local owner · Layout links canonical Appearance → Layout editor without duplicate config.";
                var keyboardLine = $"Keyboard/focus: [{string.Join(", ", view.KeyboardInputs)}] follow focused control · host shortcut no double dispatch · menu close restores trigger focus · tab close focuses selected content/address · shortcuts customise registered command IDs in canonical settings · conflicts detected/explained · contexts [{string.Join(", ", view.ShortcutContexts)}] · reserved bindings preserved · rebind/reset action available · {view.DefaultBindingCatalogueRefinementNote}.";
                var responsiveLine = $"Responsive: {view.TrailingActionBehaviour} · mobile floating bottom navigation separates App and Haven layers reachable by explicit switch/supported swipe · app navigation and host tab/address controls remain distinct preserving destination.";
                var customLine = $"Customisation/recovery: rearrangement preserves reachable account, Settings, navigation and recovery route · layout preferences have scoped undo/reset and never rewrite authored content · shared safe/unrestricted controls and canonical Appearance → Layout editor used · standard compositions remain defaults.";
                var workflowLine = $"Shared Home workflow: [{string.Join(", ", view.SharedHomeWorkflow)}] · permission scope checked by owner/Guardian (display grants no access) · failure preserves draft/previous valid state with owner remedy/reconciliation · negatives [{string.Join("; ", view.NegativeCases)}].";
                var anchoredLine = $"Anchored panels: menus float above content anchored to '{view.HostMenuAnchor}', choose available viewport position, avoid floating controls, never create a permanent sidebar or narrow the document, and scroll internally when long.";
                _hostMenus = new HavenHostMenusProjection(
                    Available: true,
                    Status: "Canonical V10 host menus, preferences and responsive behaviour loaded from the shared runtime.",
                    AnchoredPanels: anchoredLine,
                    ProfileResources: monitorLine,
                    ModelControl: modelLine,
                    Notifications: notificationLine,
                    Settings: settingsLine,
                    KeyboardFocus: keyboardLine,
                    Responsive: responsiveLine,
                    Customisation: customLine,
                    SharedWorkflow: workflowLine,
                    LastOutcome: $"Host menus refreshed for {view.Action} for {(principal?.DisplayName ?? "Account/User")}.");
                return _hostMenus;
            }

            public bool IsEmbedded => true;
            public bool ModelSupported => _host._services.GetService<IModelProviderRegistry>() is not null
                && _host._services.GetService<IPrivacyPreferenceStore>() is not null;
            public bool NotificationsSupported => _host._services.GetService<HavenNotificationService>() is not null;
            private bool _unreadKickStarted;
            public int? NotificationsUnreadCount
            {
                get
                {
                    if (!_unreadKickStarted) { _unreadKickStarted = true; _host.RefreshNotificationsUnread(); }
                    return _host.NotificationsUnreadSnapshot;
                }
            }
            public bool ProfileSupported => _host._services.GetService<NativeCakeAccountUiOwner>() is not null;
            public IHavenSharedControlGateway? SharedControls => _host._sharedGateway;
            public HavenTopBarModelInfo? ModelInfo => _host.ReadCurrentModelInfo();

            // IHavenProfileDataContext: genuine, optional ownership only. The principal display
            // name comes from the SAME current signed-in native CAKE account session (synchronous
            // snapshot — no network/admission/startup block is created), never a fabricated identity;
            // the local Home actor still supplies the profile id. An unknown/absent session falls
            // back truthfully to the generic Account/User label. Because the injected session
            // boundary may reenter Home and replace the current actor while a snapshot is read, we
            // re-fence actor freshness AFTER that call and refuse (return unknown) when the actor
            // changed — a stale actor/profile is never published with old metadata.
            public HavenProfileSummary? Profile
            {
                get
                {
                    var actorAtEntry = _host._actor;
                    if (actorAtEntry is null) return null;
                    var displayName = CurrentAccountDisplayName(); // may reenter and replace _actor
                    if (!ReferenceEquals(_host._actor, actorAtEntry)) return null;
                    return new HavenProfileSummary(displayName, actorAtEntry.ProfileId, null);
                }
            }

            private string? CurrentAccountDisplayName()
            {
                try
                {
                    var session = _host._services.GetService<INativeCakeAccountSession>();
                    if (session is not null && session.IsAvailable && session.TryGetCurrentSnapshot(out var snapshot)
                        && snapshot is not null && !string.IsNullOrWhiteSpace(snapshot.DisplayName))
                        return snapshot.DisplayName;
                }
                catch { /* genuine unavailable: fall back to generic Account/User */ }
                return null;
            }
            public HavenStorageQuota? Storage => null; // no canonical account storage-quota service
            public IReadOnlyList<HavenUsageWindow> UsageWindows => []; // no canonical usage-window service
            public IHavenAutomationControlGateway? Automations => new AutomationGateway(_host);

            public async Task<HavenResourceMonitorSnapshot?> ReadResourceMonitorAsync(
                CancellationToken cancellationToken = default)
            {
                var model = ModelInfo;
                var client = _host._services.GetService<DulcheLocalClient>();
                if (client is null) return null;
                DeveloperDulcheStatus? status = null;
                string? unavailable = null;
                try
                {
                    status = await client.GetStructuredStatusAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException
                    or InvalidDataException or System.Text.Json.JsonException or PlatformNotSupportedException)
                {
                    unavailable = "Local runtime unavailable. Check the model service and refresh.";
                }

                var resources = status?.Resources;
                var ramAvailable = resources?.HostAvailableMiB ?? 0;
                var ramTotal = resources?.HostTotalMiB ?? 0;
                var gpus = resources?.Gpus.Where(gpu => gpu.TotalMiB > 0 && gpu.FreeMiB >= 0 &&
                        gpu.UsedMiB >= 0 && gpu.UsedMiB <= gpu.TotalMiB && gpu.FreeMiB <= gpu.TotalMiB &&
                        (gpu.FreeMiB > 0 || gpu.UsedMiB == gpu.TotalMiB))
                    .Select(gpu => new HavenResourceGpu(gpu.Name, gpu.UsedMiB, gpu.TotalMiB, gpu.FreeMiB)).ToArray() ?? [];
                if (status is null)
                {
                    // The same read-only hardware observer as Home is available
                    // even with the model service offline. Never start a model.
                    var device = await new Haven.Infrastructure.LocalModelHardwareProbe().ReadAsync(cancellationToken)
                        .ConfigureAwait(false);
                    const int mib = 1024 * 1024;
                    if (device.TotalRamBytes is { } total && device.AvailableRamBytes is { } free)
                    {
                        ramAvailable = free / mib;
                        ramTotal = total / mib;
                    }
                    gpus = device.Gpus.Where(gpu => gpu.TotalBytes is > 0 && gpu.AvailableBytes is >= 0 &&
                            gpu.AvailableBytes <= gpu.TotalBytes)
                        .Select(gpu => new HavenResourceGpu(gpu.Name,
                            (int)((gpu.TotalBytes!.Value - gpu.AvailableBytes!.Value) / mib),
                            (int)(gpu.TotalBytes.Value / mib), (int)(gpu.AvailableBytes.Value / mib))).ToArray();
                }
                var activity = client.ReadActivitySnapshot();
                return new HavenResourceMonitorSnapshot(
                    model?.Name,
                    status?.Phase ?? "unavailable",
                    status?.Models.Where(item => item.IsLoaded).Select(item => item.Name).ToArray() ?? [],
                    activity.TokensPerSecond,
                    Math.Clamp(ramAvailable, 0L, Math.Max(0, ramTotal)),
                    ramTotal,
                    gpus,
                    activity.ActiveRequests,
                    status?.ActiveAgentsCount,
                    DateTimeOffset.UtcNow,
                    unavailable);
            }
        }

        /// <summary>Typed gateway to the genuine Home-owned automation library surface. It
        /// reuses the owning shell page/engine (never duplicates the list/app) and opens it as
        /// the real saved-library sidebar/tab, so focus/close/session/data stay with the genuine
        /// page. Refusals/faults surface as structured results.</summary>
        private sealed class AutomationGateway(UnifiedWorkspaceHost host) : IHavenAutomationControlGateway
        {
            private readonly UnifiedWorkspaceHost _host = host;
            public Task<HavenSharedOpenResult> OpenAsync(CancellationToken cancellationToken = default) =>
                _host.OpenAutomationsPanelAsync(cancellationToken);
        }

        /// <summary>Typed, asynchronous gateway to the genuine Home-owned shared surfaces.
        /// Every open returns the actual settlement of the borrowed surface's show/init/account
        /// operation; faults and refusals surface as structured results and are never swallowed
        /// as success. The host reserves admission into its original-task ledger before any
        /// external owner/callback is invoked, so close can join genuine failures.</summary>
        private sealed class HavenGateway(UnifiedWorkspaceHost host) : IHavenSharedControlGateway
        {
            private readonly UnifiedWorkspaceHost _host = host;

            public Task<HavenSharedOpenResult> OpenModelPickerAsync(CancellationToken cancellationToken = default) =>
                _host.ReportSharedOpenAsync("model", _host.OpenModelPickerPanelAsync(cancellationToken));
            public Task<HavenSharedOpenResult> OpenNotificationsAsync(CancellationToken cancellationToken = default) =>
                _host.ReportSharedOpenAsync("notifications", _host.OpenNotificationsPanelAsync(cancellationToken));
            public Task<HavenSharedOpenResult> OpenProfileAsync(CancellationToken cancellationToken = default) =>
                _host.ReportSharedOpenAsync("profile", _host.OpenProfilePanelAsync(cancellationToken));
        }

        /// <summary>Owner report 30 November 2026: an activated model control that refuses without
        /// any trace reads as a missing picker. Every shared-surface settlement now keeps actual
        /// evidence: refusals write one bounded diagnostic line and publish one retained live
        /// notification naming the surface, refusal code and the genuine message; a later success
        /// dismisses that same live card. The underlying result is returned unchanged so Browse's
        /// own ledger still joins the exact refusal.</summary>
        private async Task<HavenSharedOpenResult> ReportSharedOpenAsync(string surface, Task<HavenSharedOpenResult> open)
        {
            var result = await open.ConfigureAwait(false);
            if (result.Opened)
            {
                await DismissSharedOpenNoticeAsync(surface).ConfigureAwait(false);
                return result;
            }
            var code = string.IsNullOrWhiteSpace(result.Code) ? "Denied" : result.Code;
            var message = string.IsNullOrWhiteSpace(result.Message)
                ? "The " + surface + " control did not open for the current 9to1 session."
                : result.Message;
            Console.Error.WriteLine($"[9to1 shared-open refused] surface={surface} code={code}: {message}");
            await PublishSharedOpenNoticeAsync(surface, code, message).ConfigureAwait(false);
            return result;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Guid> _sharedOpenNoticeIds = new(StringComparer.Ordinal);

        private async Task PublishSharedOpenNoticeAsync(string surface, string code, string message)
        {
            var service = _services.GetService<HavenNotificationService>();
            if (service is null) return;
            var id = _sharedOpenNoticeIds.GetOrAdd(surface, static _ => Guid.NewGuid());
            var now = DateTimeOffset.UtcNow;
            var title = surface switch
            {
                "model" => "Model picker unavailable",
                "notifications" => "Notifications unavailable",
                _ => "Profile unavailable"
            };
            try
            {
                await service.PublishAsync(new Haven.Core.HavenNotification(
                    id, HavenNotificationKind.Failure, HavenNotificationPriority.Warning,
                    "haven.host.shared-controls", "9to1", title, title + " · " + code + " — " + message,
                    IsLive: true, IsRead: false, IsDismissed: false, RequiresAttention: true,
                    "shared-open:" + surface, new HavenNavigationTarget(), [], now, now), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception diagnosticFailure)
            {
                Console.Error.WriteLine($"[9to1 shared-open notice failed] surface={surface}: {diagnosticFailure.Message}");
            }
        }

        private async Task DismissSharedOpenNoticeAsync(string surface)
        {
            if (!_sharedOpenNoticeIds.TryRemove(surface, out var id)) return;
            var service = _services.GetService<HavenNotificationService>();
            if (service is null) return;
            try { await service.DismissAsync(id, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception diagnosticFailure)
            {
                Console.Error.WriteLine($"[9to1 shared-open notice dismiss failed] surface={surface}: {diagnosticFailure.Message}");
            }
        }

        /// <summary>Admission outcome for re-observing the current authenticated Home actor after
        /// an await. Current is the only state that may proceed to an owning operation; Changed
        /// means a different full actor/auth revision is now current; Cancelled/Faulted keep
        /// caller cancellation and source faults distinct from a changed actor.</summary>
        internal enum ActorAdmissionStatus { Current, Changed, Cancelled, Faulted }

        /// <summary>Monotonic generation for the currently mounted shared panel. A panel that
        /// opened earlier is retired the moment another panel or close replaces it; stale async
        /// completions from a retired panel must never mutate the replacement surface.</summary>
        private long _sharedPanelGeneration;

        /// <summary>The typed asynchronous gateway the authored rail uses to open the genuine
        /// Home-owned shared surfaces. Wired by the integration patch (lane5-owned host).</summary>
        private HavenGateway? _sharedGateway;

        /// <summary>Retained original-session leases for composed model providers; disposed at close.</summary>
        private readonly List<HomeModelPickerOriginalSessionProvider> _modelSessions = [];

        /// <summary>The single retained Home-owned resolved-selection source shared by the picker,
        /// top-bar and request construction. Created once per host lifetime (never recreated per
        /// refresh, which would lose committed selections), wired to the real personal routes and
        /// Den advertised reasoning levels when resolvable.</summary>
        private HomeModelSelectionSource? _homeModelSelectionSource;
        private HomeModelSuggestions? _modelSuggestions;

        /// <summary>The authored shared-panel shell loader/bindings and its named host elements.
        /// Host elements are the real CUI containers (AddChild/RemoveChild contract), never a
        /// donor Panel/Children escape.</summary>
        private CuiControlLoader? _shellLoader;
        private SharedPanelShellBindings? _shellBindings;
        private CuiContainerControl? _sharedPanelHost;

        /// <summary>The currently mounted shared panel loader (if any). Its retained action/disposal
        /// settlement is joined at close before borrowed owners are released.</summary>
        private CuiControlLoader? _sharedPanelLoader;

        /// <summary>The authored root control of the currently mounted shared panel. It is the ONLY
        /// child this host adds to the panel host; retirement removes exactly this view through real
        /// CuiContainerControl authored bookkeeping and never clears unrelated/new children.</summary>
        private Control? _sharedPanelRoot;

        /// <summary>The genuine Home-owned automation library page held in CUSTODY by this host
        /// (captured by <see cref="OriginalAutomationLibraryDesktopPage.BindOriginal"/>, reused
        /// across opens while its canonical binding matches and any prior close resolved). Holding
        /// custody is distinct from being MOUNTED: the page is retained until it is closed or
        /// replaced. Exactly one automation page is held at a time.</summary>
        private OriginalAutomationLibraryDesktopPage? _heldAutomationPage;

        /// <summary>The genuine Home-owned automation library page currently MOUNTED in the shared
        /// panel host as the sidebar occupant (real mount identity: it was AddChild'd into
        /// <see cref="_sharedPanelHost"/> and flipped HasOpenPanel). Exactly one of
        /// <see cref="_sharedPanelLoader"/> or <see cref="_mountedAutomationPage"/> occupies the
        /// shared host at a time; a held-but-not-yet-mounted page (still initializing) is tracked
        /// separately by <see cref="_heldAutomationPage"/>.</summary>
        private OriginalAutomationLibraryDesktopPage? _mountedAutomationPage;

        /// <summary>Reserves a slot in the host original-task ledger BEFORE invoking an external
        /// owner/callback, preserving the caller's synchronization context and the original task
        /// identity/failure so close can join it (pattern: Host.cs RunObservation start-barrier).</summary>
        private Task<T> AdmitOriginal<T>(Func<Task<T>> produce)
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
            start.SetResult();
            return result;

            async Task<T> Run(Task gate)
            {
                await gate;
                // Enter the same original execution guard/ledger protocol as ordinary host
                // observations so a reentrant provider callback requesting close cannot join its
                // own in-flight open.
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
                return await produce();
            }
        }

        /// <summary>Composes the authored main scene and the authored shared-panel shell. The
        /// whole frame structure, backdrop/dimming, spacing and visibility are authored in the
        /// packaged shell .cui; this host only mounts the scene control into the named scene
        /// host element and records the authored panel host element. It never builds grid/modal
        /// UI or visible chrome in C#. If the compiled shell bundle is unavailable (BLOCKED
        /// dependency), the host degrades truthfully: the scene mounts directly and shared
        /// panels remain unavailable until root emits the bundle.</summary>
        private void ComposeSharedFrame()
        {
            Dispatcher.UIThread.VerifyAccess();
            var theme = _homeTheme?.Context
                ?? throw new InvalidOperationException("The original Home theme owner is unavailable.");
            var shellBindings = new SharedPanelShellBindings(this);
            var shellRegistry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
            NineToOne.Web.BrowserCanonicalIcons.Register(shellRegistry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
            var shellLoader = new CuiControlLoader(shellRegistry);
            try
            {
                shellLoader.SetThemePreferenceContext(theme);
                shellLoader.SetBindingContext(shellBindings);
                // The persistent CUI-owned close button remains outside the scrolled panel body.
                // Its typed action reaches the SAME close/retirement owner as notifications.
                shellLoader.SetActionDispatcher(shellBindings);
                var loaded = shellLoader.TryLoad(HavenSharedPanelShellDocument.Load());
                if (loaded.Root is null || loaded.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
                {
                    shellLoader.Dispose();
                    SetSceneOnlyFallback();
                    return;
                }
                shellLoader.WireBindings(loaded.Root);
                // A choice may disable itself after commit and send focus back
                // to the active window. Escape must still reach this panel.
                _actualWindow.AddHandler(KeyDownEvent, OnSharedPanelKeyDown, RoutingStrategies.Tunnel);
                // Only anchored popovers light-dismiss. Larger decision panels
                // retain their explicit close actions and Escape semantics.
                if (FindNamedContainerRecursive(loaded.Root, SharedBackdropId) is { } sharedBackdrop)
                    HavenSharedPanelBackdropDismissal.Wire(sharedBackdrop,
                        () => IsCurrent && _shellBindings is { HasOpenPanel: true, IsPopover: true },
                        () => FindNamedContainerRecursive(loaded.Root, SharedPanelFrameId),
                        () => { if (IsCurrent && _shellBindings is { HasOpenPanel: true }) HideSharedPanel(); });
                var sceneHost = FindNamedContainer(loaded.Root, SharedSceneHostId);
                if (sceneHost is null)
                {
                    shellLoader.Dispose();
                    SetSceneOnlyFallback();
                    return;
                }
                sceneHost.AddChild(_scene!);
                try
                {
                    _workWidget = new WorkChatWidget(this);
                    sceneHost.AddChild(_workWidget);
                }
                catch (InvalidDataException error)
                {
                    // This optional tool must never prevent the workspace from opening.
                    _workWidget = null;
                    WriteStartupStageDiagnostic("workspace/work-chat: " + error.Message);
                    Console.Error.WriteLine(error.Message);
                }
                _shellLoader = shellLoader;
                _shellBindings = shellBindings;
                _sharedPanelHost = FindNamedContainer(loaded.Root, SharedPanelHostId);
                Content = loaded.Root;
                // Observe actual arranged opener geometry, including rail movement
                // and display-scale changes. No refresh is issued for equal geometry.
                loaded.Root.LayoutUpdated += (_, _) => shellBindings.UpdateCompactPlacement();
                // Populate the genuine selected-model projection for the top-bar cluster under the
                // host lifecycle; the real route read is retained so close joins its settlement.
                Track(RefreshModelInfoAsync(ModelProjectionToken));
            }
            catch (CuiRuntimeLoadException)
            {
                shellLoader.Dispose();
                SetSceneOnlyFallback();
            }
        }

        private const string SharedSceneHostId = "shared-scene-host";
        private const string SharedPanelHostId = "shared-panel-host";
        private const string SharedBackdropId = "shared-shell-backdrop";
        private const string SharedPanelFrameId = "shared-panel-frame";

        /// <summary>Truthful degradation when the authored shell cannot be mounted: the scene
        /// is shown directly and shared panels remain unavailable. No raw reparse fallback.</summary>
        private void SetSceneOnlyFallback()
        {
            _shellLoader = null;
            _shellBindings = null;
            _sharedPanelHost = null;
            Content = _scene;
        }

        /// <summary>Finds a named authored container by walking the RETAINED authored CUI graph,
        /// including closed/hidden nested containers. The shared-panel shell authors its backdrop
        /// and the nested panel host as children that are hidden while no panel is open: a hidden
        /// cell is removed from the active native layout (Layout.Children), but the authored child
        /// remains in the owning container's AuthoredChildren. Searching only live visual/logical
        /// descendants therefore misses the closed nested panel host and the shell silently reports
        /// an "available but never shown" panel. Traversing the retained authored children finds
        /// and validates the exact named hosts even before any panel opens.</summary>
        private static CuiContainerControl? FindNamedContainer(Control root, string name) =>
            FindNamedContainerRecursive(root, name);

        private static CuiContainerControl? FindNamedContainerRecursive(Control control, string name)
        {
            if (control is CuiContainerControl named && named.Name == name) return named;
            switch (control)
            {
                case CuiContainerControl container:
                    // Every authored child (including hidden cells no longer in the active layout)
                    // is part of the retained authored graph.
                    foreach (var child in container.AuthoredChildren)
                        if (FindNamedContainerRecursive(child, name) is { } found) return found;
                    break;
                case Panel panel:
                    foreach (var child in panel.Children)
                        if (FindNamedContainerRecursive(child, name) is { } found) return found;
                    break;
                case Decorator { Child: Control child }:
                    return FindNamedContainerRecursive(child, name);
                case ContentControl { Content: Control child }:
                    return FindNamedContainerRecursive(child, name);
            }
            return null;
        }

        /// <summary>Retires a panel loader and retains BOTH disposal phases: the synchronous
        /// Dispose runs unsubscribe/cancel callbacks (which may reenter and mount a replacement),
        /// and the post-Dispose cleanup task is retained through the host original-task ledger so
        /// close joins real cleanup and failures. Dispose failure is preserved by identity.</summary>
        private void RetireLoader(CuiControlLoader loader)
        {
            try { loader.Dispose(); }
            catch (Exception error) { Track(Task.FromException(error)); }
            Track(loader.WhenActionsIdleAsync());
        }

        /// <summary>Mounts a loaded panel's authored root into the validated panel host and flips
        /// the authored HasOpenPanel state. Returns true only when the panel was genuinely mounted.
        /// When the authored panel host is absent (or mounting/retirement failed), the incoming
        /// loader is retired, the panel is NOT shown, and the caller must publish a truthful refusal
        /// instead of reporting success.</summary>
        private bool ShowSharedPanel(CuiControlLoader loader, Control root, HomeModelPickerCuiSurface? modelPicker = null, bool compactNotificationPopover = false)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_sharedPanelHost is null) { RetireLoader(loader); return false; }
            var presentLoader = _sharedPanelLoader;
            var presentRoot = _sharedPanelRoot;
            var presentPage = _mountedAutomationPage;
            if ((presentLoader is not null && !ReferenceEquals(presentLoader, loader)) || presentPage is not null)
            {
                // Capture exactly the retiring occupant's ownership (loader+root OR automation page)
                // before any callback runs. Remove only that exact view through real CUI container
                // bookkeeping; never clear unrelated/new children.
                _sharedPanelLoader = null;
                _sharedPanelRoot = null;
                _mountedAutomationPage = null;
                if (presentRoot is not null) _sharedPanelHost.RemoveChild(presentRoot);
                if (presentPage is not null) _sharedPanelHost.RemoveChild(presentPage);
                // Dispose/retire the prior occupant; a callback may synchronously mount a
                // replacement B whose mount is preserved below. Do NOT bump the generation here:
                // B reserved its exact generation when it opened, so a bump would invalidate B's
                // own callbacks/controller PublicationGate. A's stale completions already refuse
                // because A's captured generation predates B's.
                if (presentLoader is not null) RetireLoader(presentLoader);
                if (presentPage is not null)
                {
                    if (ReferenceEquals(_heldAutomationPage, presentPage)) _heldAutomationPage = null;
                    Track(presentPage.CloseAndDrainAsync());
                }
                // Recheck the same incoming owner after callbacks before installing the new panel.
                if (_sharedPanelLoader is { } replacement && !ReferenceEquals(replacement, loader))
                { RetireLoader(loader); return false; }
                if (_mountedAutomationPage is not null) { RetireLoader(loader); return false; }
            }
            _sharedPanelLoader = loader;
            _sharedPanelRoot = root;
            _sharedPanelHost.AddChild(root);
            if (_shellBindings is { } shell)
            {
                shell.SetNotificationPopover(compactNotificationPopover);
                shell.SetModelPicker(modelPicker);
                shell.HasOpenPanel = true;
            }
            // Opening the picker by pointer or keyboard must land focus inside it;
            // leaving focus on the trigger made the first Tab escape to shell chrome
            // and Escape miss the panel entirely. Mirror ShowModelPickerView.
            if (modelPicker is not null)
                FocusModelPickerControl(root, "compact-model-main-role");
            else if (compactNotificationPopover)
                FocusModelPickerControl(root, "notifications-all");
            return true;
        }

        private void HideSharedPanel()
        {
            Dispatcher.UIThread.VerifyAccess();
            // Capture/detach exact occupant ownership (loader+root OR automation page) before any
            // callback runs, so a synchronous dispose/cancel that mounts a replacement is preserved.
            var loader = _sharedPanelLoader;
            var root = _sharedPanelRoot;
            var page = _mountedAutomationPage;
            var restoreModelFocus = root is not null && _shellBindings?.ModelPicker is not null;
            var restoreBellFocus = root is not null && _shellBindings?.IsNotificationPopover == true;
            _notificationRows = null;
            _sharedPanelLoader = null;
            _sharedPanelRoot = null;
            _mountedAutomationPage = null;
            if (loader is null && page is null)
            { if (_shellBindings is not null) _shellBindings.HasOpenPanel = false; return; }
            // Remove only the captured occupant view BEFORE any disposal callback runs. If a
            // replacement mounts synchronously it takes over the slot and adds its own view, so
            // retiring this exact view never clears the replacement and never bumps its generation.
            if (_sharedPanelHost is not null)
            {
                if (root is not null) _sharedPanelHost.RemoveChild(root);
                if (page is not null) _sharedPanelHost.RemoveChild(page);
            }
            if (loader is not null) RetireLoader(loader);
            if (page is not null)
            {
                if (ReferenceEquals(_heldAutomationPage, page)) _heldAutomationPage = null;
                Track(page.CloseAndDrainAsync());
            }
            // Only mutate shared-panel state if no replacement was mounted during settle.
            if (_sharedPanelLoader is null && _mountedAutomationPage is null)
            {
                Interlocked.Increment(ref _sharedPanelGeneration);
                if (_shellBindings is { } shell)
                {
                    shell.HasOpenPanel = false;
                    shell.SetNotificationPopover(false);
                    shell.SetModelPicker(null);
                }
                if (restoreModelFocus || restoreBellFocus)
                {
                    var opener = restoreBellFocus ? "HavenNotificationsButton" : "HavenModelButton";
                    _scene?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == opener)
                        ?.Focus(restoreBellFocus ? NavigationMethod.Unspecified : NavigationMethod.Tab);
                }
                RefreshAfterPanelJourney();
            }
            // If a replacement mounted, its own Show already set HasOpenPanel and reserved its
            // generation and view; the retired occupant's stale completions already refuse.
        }

        /// <summary>Full host currentness (app/window/chrome retirement) plus the mounted panel
        /// generation and the actual profile this panel was opened for. Never the weak
        /// _closed/_startupRetirement-only check.</summary>
        private bool IsPanelCurrent(long generation, string? profile) =>
            IsCurrent &&
            generation == Volatile.Read(ref _sharedPanelGeneration) &&
            StringComparer.Ordinal.Equals(profile, _actor?.ProfileId);

        private void OnSharedPanelKeyDown(object? sender, KeyEventArgs args)
        {
            if (args.Handled || args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
                !IsCurrent || _shellBindings is not { HasOpenPanel: true } shell) return;
            if (shell.ModelPicker is { IsSettingsOpen: true })
                args.Handled = ShowModelPickerView(settingsOpen: false);
            else if (shell.IsPopover)
            {
                args.Handled = true;
                HideSharedPanel();
            }
        }

        private bool ShowModelPickerView(bool settingsOpen)
        {
            if (!IsCurrent || _sharedPanelRoot is not { } root ||
                _shellBindings is not { HasOpenPanel: true, ModelPicker: { } modelPicker } shell)
                return false;
            modelPicker.SetSettingsOpen(settingsOpen);
            if (!ReferenceEquals(_sharedPanelRoot, root)) return false;
            shell.RefreshPanelPlacement();
            FocusModelPickerControl(root, settingsOpen ? "model-settings-back" : "compact-model-picker-edit");
            return true;
        }

        /// <summary>Opens Home's Models destination beside the originating app through the
        /// shared Browse navigation owner. The picker closes only after the navigation was actually
        /// queued, so a refusal leaves the current picker intact rather than stranding the user.</summary>
        private bool OpenModelHubDiscover()
        {
            if (!IsCurrent || _workspace is not { } workspace || _chrome?.State.SelectedTabId is not { } tabId)
                return false;
            var queued = workspace.QueueNavigation(
                new BrowseNavigationIntent(tabId, AppContentAddress.Parse("browse://home/models"), OpenInNewTab: true),
                Task.CompletedTask);
            if (queued) HideSharedPanel();
            return queued;
        }

        private void FocusModelPickerControl(Control root, string buttonName)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsCurrent || !ReferenceEquals(_sharedPanelRoot, root)) return;
                var button = root.GetVisualDescendants().OfType<Button>().FirstOrDefault(control => control.Name == buttonName);
                button?.BringIntoView();
                button?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Lifetime-owned snapshot of the genuine current selected model/provider/route for
        /// the top-bar cluster. It is populated from the REAL Home provider/route repository and is
        /// never fabricated; absent the genuine composition it stays null (truthful unavailable).</summary>
        private HavenTopBarModelInfo? _modelInfo;
        private HavenModelProjectionSnapshot? _modelProjectionSnapshot;

        private HavenTopBarModelInfo? ReadCurrentModelInfo()
        {
            Dispatcher.UIThread.VerifyAccess();
            var actor = _actor;
            var chrome = _chrome;
            if (actor is null || !IsCurrent) return null;
            var home = _modelProjectionSnapshot;
            if (home is null || home.Actor != actor || home.Generation != Volatile.Read(ref _modelProjectionGeneration))
                home = null;
            return NativeAppContentRegistry.ReadSelectedModelPresentation(chrome, actor,
                () => IsCurrent && _actor == actor && ReferenceEquals(_chrome, chrome),
                home, home is null ? null : _modelInfo);
        }

        /// <summary>Host-lifetime-linked cancellation for model-projection reads/publishes. It is
        /// derived from the app/window lifetime tokens AND is additionally cancelled/disposed at
        /// ACCEPTED host retirement from the shared-owned settlement seam, because that seam is
        /// joined before the App/window lifetimes retire; a declined (vetoed) close leaves this host
        /// live and does not cancel it.</summary>
        private CancellationTokenSource? _modelProjectionCts;
        private CancellationToken ModelProjectionToken =>
            (_modelProjectionCts ??= CancellationTokenSource.CreateLinkedTokenSource(_appLifetime, _windowLifetime)).Token;

        /// <summary>Refresh generation for the model projection. Each refresh captures the current
        /// generation and publishes only if it is still current, so an out-of-order completion never
        /// overwrites a newer selection.</summary>
        private long _modelProjectionGeneration;

        // Retained unread count for the bell badge: -1 = not yet loaded (badge hidden, never
        // fabricated as zero). Refreshed from the real notification service on panel journeys
        // and service changes; published to the Browse consumer like the model projection.
        private int _notificationsUnread = -1;
        private long _notificationsUnreadGeneration;
        private bool _notificationsHooked;
        private DispatcherTimer? _notificationReminder;
        private HavenNotificationsCuiBindings? _notificationRows;

        private void ScheduleNotificationReminder(long? due)
        {
            Dispatcher.UIThread.VerifyAccess();
            _notificationReminder?.Stop();
            if (due is null || !IsCurrent) return;
            _notificationReminder ??= CreateReminderTimer();
            // Recheck the durable UTC deadline on wake, including after a
            // laptop sleep or system clock change. Never rely on a live timer
            // for persistence. A fresh launch also queries the same store.
            _notificationReminder.Interval = TimeSpan.FromMilliseconds(
                Math.Clamp(due.Value - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 100, 60000));
            _notificationReminder.Start();
        }

        private DispatcherTimer CreateReminderTimer()
        {
            var timer = new DispatcherTimer();
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!IsCurrent) return;
                RefreshNotificationsUnread();
                if (_notificationRows is { } rows && _shellBindings?.IsNotificationPopover == true)
                    rows.RefreshAfterReminder(ModelProjectionToken);
            };
            return timer;
        }
        internal int? NotificationsUnreadSnapshot => Volatile.Read(ref _notificationsUnread) < 0
            ? null : Volatile.Read(ref _notificationsUnread);

        internal void RefreshNotificationsUnread()
        {
            if (!IsCurrent) return;
            var generation = Interlocked.Increment(ref _notificationsUnreadGeneration);
            _ = Track(AdmitOriginal(async () =>
            {
                try
                {
                    var service = _services.GetService<HavenNotificationService>();
                    if (service is null) return true;
                    if (!_notificationsHooked)
                    {
                        _notificationsHooked = true;
                        service.Changed += OnNotificationChanged;
                    }
                    var upcoming = await service.GetSnoozedAsync(ModelProjectionToken).ConfigureAwait(false);
                    var items = await service.GetRecentAsync(500, includeDismissed: false, ModelProjectionToken).ConfigureAwait(false);
                    var count = items.Count(item => !item.IsRead && !item.IsDismissed);
                    if (generation != Volatile.Read(ref _notificationsUnreadGeneration) || !IsCurrent) return true;
                    Volatile.Write(ref _notificationsUnread, count);
                    var publish = Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (generation == Volatile.Read(ref _notificationsUnreadGeneration) && IsCurrent)
                        {
                            ScheduleNotificationReminder(upcoming.FirstOrDefault()?.SnoozedUntilMs);
                            _workspace?.PublishModelProjectionChanged();
                        }
                    }).GetTask();
                    _ = Track(publish);
                    await publish.ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception) { /* keep previous snapshot; badge never fabricates */ }
                return true;
            }));
        }
        private long _chatRouteCommitGeneration;

        /// <summary>Composes the genuine selected-model projection from the real Home/Dulche route
        /// resolver and publishes it to the real Browse consumer. It reads the ACTUAL current user
        /// chat route through the actor-authorised positive-revision reader, then resolves the
        /// EFFECTIVE selection through the real ModelRouteRegistry/Resolver (availability,
        /// capabilities, provider policy, overrides) — never the first enabled *configured* candidate.
        /// Locality comes from the real provider registry (genuinely unknown when the provider is
        /// absent). Advertised reasoning tiers are surfaced only through a real advertised-metadata
        /// bridge; without one effort stays a truthful unknown (no fabricated scale). Unready/unknown
        /// states are published truthfully. It runs under the host lifecycle, is currentness-fenced,
        /// and supersedes any out-of-order refresh via the captured generation.</summary>
        private async Task RefreshModelInfoAsync(CancellationToken token)
        {
            var generation = Interlocked.Increment(ref _modelProjectionGeneration);
            try
            {
                var read = await ReadEffectiveModelProjectionAsync(token);
                // Reobserve the CURRENT full actor AFTER all async reads and immediately before
                // publication. This is the real publication fence, and it fails CLOSED: a null/failed
                // observation or an absent snapshot actor must never publish; only a full identity match
                // (fresh == snapshot.Actor) may proceed. It is compared to the projection's own actor
                // (never the startup-cached _actor), so a same-profile but superseded-auth session
                // cannot publish.
                AuthenticatedResourceActor? fresh;
                try { fresh = _home is null ? null : await ObserveActorAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch { fresh = null; }
                if (fresh is null || read.Actor is null || fresh != read.Actor)
                {
                    PublishModelProjectionAsync(new(null, null, null), generation);
                    return;
                }
                PublishModelProjectionAsync(read, generation);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { /* host retirement: no publish, no tracked fault */ }
        }

        /// <summary>The genuine model projection read plus the exact actor its snapshot was authored
        /// for (full object identity including the auth revision).</summary>
        private sealed record ModelProjectionRead(HavenTopBarModelInfo? Info, AuthenticatedResourceActor? Actor,
            HavenModelProjectionSnapshot? Snapshot);

        /// <summary>Reads the ACTUAL effective model projection from the real Home/Dulche producer:
        /// the canonical profile-scoped user-chat route resolved through the real route registry/
        /// resolver, resolved against the real provider registry for locality/availability. Every
        /// field stays truthful; nothing is fabricated or inferred from model names or legacy
        /// EffortLevel.</summary>
        private async Task<ModelProjectionRead> ReadEffectiveModelProjectionAsync(CancellationToken token)
        {
            try
            {
                if (!IsCurrent || _home is null) return new(null, null, null);
                var registry = _services.GetRequiredService<IModelProviderRegistry>();
                var routes = new HomeVersionedModelRouteRepository(_home.StateStore);
                // Actor-authorised, positive-revision personal route reader (never a fabricated/draft
                // route). Returns null when no saved personal route exists.
                var personal = new HomePersonalModelRoutes(_home.Profiles, routes, _home.Resources);
                var generation = Volatile.Read(ref _modelProjectionGeneration);
                // ONE retained Home-owned source shared by picker/top-bar/request construction, wired to
                // the real Den advertised reasoning levels when the Den factory is resolvable. It is
                // never recreated on refresh, so committed selections persist across refreshes. Its
                // typed live-change events are subscribed exactly once so a committed selection/route
                // immediately republishes the genuine projection.
                if (_homeModelSelectionSource is null)
                {
                    // Prefer the genuine production singleton registered in the Home composition; only
                    // fall back to a private ad-hoc source when that composition is not present (e.g.
                    // minimal test rigs). Either way there is exactly ONE retained instance.
                    var diSource = _services.GetService<HomeModelSelectionSource>();
                    if (diSource is not null)
                    {
                        diSource.SelectionChanged += OnSharedSelectionCommitted;
                        diSource.RouteChanged += OnSharedRouteCommitted;
                        _homeModelSelectionSource = diSource;
                    }
                    else
                    {
                        var source = new HomeModelSelectionSource(
                            registry, routes,
                            (category, ct) => personal.GetAsync(category, ct),
                            _ => Task.FromResult(_actor),
                            advertisedLevels: _services.GetService<HomePersonalDenFactory>() is { } denFactory
                                ? HomeDenAdvertisedLevels(denFactory)
                                : null);
                        source.SelectionChanged += OnSharedSelectionCommitted;
                        source.RouteChanged += OnSharedRouteCommitted;
                        _homeModelSelectionSource = source;
                    }
                }
                var snapshot = await _homeModelSelectionSource.ResolveAsync(generation, token)
                    ?? await _homeModelSelectionSource.ResolveConfiguredAsync(generation, token);
                return new(snapshot?.ToPresentation(), snapshot?.Actor, snapshot);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { return new(null, null, null); }
        }

        /// <summary>Live-change handler for a canonical selected-reasoning commit on the retained shared
        /// Home-owned selection source. It re-runs the genuine projection (generation- and
        /// actor-revision-fenced before publish); it never publishes directly.</summary>
        private void OnSharedSelectionCommitted(object? sender, HavenOS.Home.Core.SelectionChangedEventArgs e)
        {
            if (!IsCurrent) return;
            Track(RefreshModelInfoAsync(ModelProjectionToken));
        }

        /// <summary>Live-change handler for a committed canonical route on the retained shared Home-owned
        /// selection source. Identical republish behaviour to the selection handler.</summary>
        private void OnSharedRouteCommitted(object? sender, EventArgs e)
        {
            if (!IsCurrent) return;
            Track(RefreshModelInfoAsync(ModelProjectionToken));
        }

        /// <summary>Stops the retained shared Home-owned source from raising live-change updates. Called
        /// only at accepted retirement (the settlement seam), never on a declined/vetoed close, so the
        /// vetoed host stays live. Pending refreshes remain tracked and are joined by close.</summary>
        private void UnsubscribeModelSource()
        {
            _services.GetService<UserPreferencesService>()?.WithdrawHomeSelection(_homeSelectionOwner);
            if (_homeModelSelectionSource is { } source)
            {
                source.SelectionChanged -= OnSharedSelectionCommitted;
                source.RouteChanged -= OnSharedRouteCommitted;
            }
        }

        /// <summary>Wires the source's advertised reasoning-level resolver to the existing authorised
        /// single personal Den (never a second Den). It opens the Den for the current actor and reads
        /// the genuine <see cref="ModelRecord.ReasoningLevels"/> for the resolved model id; null on
        /// any transient open/read failure is a truthful unknown (no fabricated scale).</summary>
        private static Func<string, string, CancellationToken, Task<IReadOnlyList<string>?>> HomeDenAdvertisedLevels(HomePersonalDenFactory denFactory) =>
            async (providerId, modelId, ct) =>
            {
                try
                {
                    var session = await denFactory.OpenAsync(ct);
                    var record = await session.Den.GetModelByID(modelId, cancellationToken: ct);
                    // Guard against a provider-scoped store returning another provider's same-named
                    // model: only accept metadata for the exact resolved provider identity.
                    if (record is not null && !string.IsNullOrWhiteSpace(providerId)
                        && record.Provider is { } recordProvider
                        && !string.Equals(providerId, recordProvider, StringComparison.Ordinal))
                        return null;
                    return record?.ReasoningLevels;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { return null; }
            };

        /// <summary>The single bridge point for advertised reasoning-effort metadata is
        /// <see cref="HavenModelProjectionSnapshot.CreateValidated"/> plus the Home-owned source's
        /// advertised-level resolver (wired to the authorised Den model record). The source is the
        /// one retained Home-owned selection truth (DI singleton when present, else a private ad-hoc
        /// instance); its advertised list and selected id come from the real Den/service and the
        /// canonical selected-ID state, never an invented scale or legacy EffortLevel-derived tier.</summary>

        /// <summary>Marshals the genuine model projection to the UI thread, publishes it to the real
        /// Browse consumer, and retains the UI dispatcher operation under the host ledger so close
        /// joins it. Currentness AND the captured refresh generation are validated BEFORE any state
        /// is written or published, so an out-of-order refresh and a retired host never publish stale
        /// or replacement-surface state. A full actor/auth-revision recheck is also required at
        /// assignment+notification, so a same-profile but superseded-auth session cannot publish.</summary>
        private void PublishModelProjectionAsync(ModelProjectionRead read, long generation)
        {
            if (generation != Volatile.Read(ref _modelProjectionGeneration)) return;
            if (!IsCurrent) { _modelInfo = null; _modelProjectionSnapshot = null; return; }
            // Assign state AND notify on the UI thread together, so a consumer never observes a
            // published change before the matching state is assigned (and vice-versa). The genuine
            // actor/auth-revision publication fence runs in the refresh immediately before this call
            // (a fresh full-actor re-observation compared to the snapshot's own actor); no comparison
            // to a startup-cached actor is ever used here. Captured generation and currentness are
            // revalidated inside the dispatch so an out-of-order completion or retired host never
            // publishes stale/replacement-surface state.
            var publish = Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != Volatile.Read(ref _modelProjectionGeneration) || !IsCurrent) return;
                _modelInfo = read.Info;
                _modelProjectionSnapshot = read.Snapshot;
                if (read.Snapshot is { } snapshot && read.Actor is { } actor && _actor == actor)
                    ApplyProfileSelection(snapshot, actor);
                _workspace?.PublishModelProjectionChanged();
            }).GetTask();
            Track(publish);
        }

        /// <summary>Re-runs the genuine model projection after a shared panel journey (the universal
        /// picker change or a panel close) so owned updates are published to the real Browse consumer
        /// when actual selection/route/effort changes. It uses the host-lifetime token (never
        /// CancellationToken.None) and is tracked under the host ledger so close joins it.</summary>
        private void RefreshAfterPanelJourney()
        {
            if (!IsCurrent) return;
            Track(RefreshModelInfoAsync(ModelProjectionToken));
        }

        /// <summary>Re-observe the ACTUAL current Home actor/auth revision and require it to
        /// still equal the full authenticated actor/session/auth revision a shared panel was
        /// opened for (not merely the same profile string). Distinguished outcomes keep caller
        /// cancellation and source faults apart from a genuinely changed actor, so a caller can
        /// publish a precise structured refusal instead of conflating them.</summary>
        internal async Task<ActorAdmissionStatus> ReobserveActorAsync(AuthenticatedResourceActor expected, CancellationToken token)
        {
            if (expected is null) return ActorAdmissionStatus.Changed;
            try
            {
                var actor = await ObserveActorAsync(token);
                return actor is not null && actor == expected ? ActorAdmissionStatus.Current : ActorAdmissionStatus.Changed;
            }
            catch (OperationCanceledException) { return ActorAdmissionStatus.Cancelled; }
            catch { return ActorAdmissionStatus.Faulted; }
        }

        /// <summary>Structured status code for a failed actor admission, kept distinct from a
        /// changed actor so callers never masquerade a cancellation/source fault as a profile
        /// change (or vice versa).</summary>
        internal static string ActorAdmissionCode(ActorAdmissionStatus status) => status switch
        {
            ActorAdmissionStatus.Cancelled => "Cancelled",
            ActorAdmissionStatus.Faulted => "ActorReadFailed",
            _ => "ActorChanged"
        };

        /// <summary>Surfaces a structured shared-panel command refusal through the real rail
        /// status channel. Genuine stale/malformed command refusals are published, never
        /// silently swallowed.</summary>
        internal void PublishSharedRefusal(string code, string message)
        {
            if (code is null || message is null) return;
            _workspace?.PublishSharedRefusal(code, message);
        }

        /// <summary>Joins the shared-panel settlement for host close: the mounted panel's retained
        /// action/disposal settlement (including any post-Dispose async cleanup), then disposal of
        /// composed original-session leases. This is invoked by the lane5 close path via the
        /// exact-base integration patch (App.UnifiedWorkspaceHost.cs is lane5-owned).</summary>
        internal async Task JoinSharedPanelSettlementAsync(List<Exception> failures)
        {
            // ACCEPTED retirement: stop observing live shared-source changes before settling. The two
            // typed handlers are unsubscribed so a retired host never re-runs a refresh; pending
            // refreshes already admitted remain tracked and are joined below (failures preserved).
            UnsubscribeModelSource();
            _notificationReminder?.Stop();
            _notificationReminder = null;
            _notificationRows = null;
            if (_notificationsHooked && _services.GetService<HavenNotificationService>() is { } notifications)
            {
                notifications.Changed -= OnNotificationChanged;
                _notificationsHooked = false;
            }
            // Dispose FIRST so the post-Dispose cleanup task is reserved, then join the FULL
            // settlement (which includes that disposal task via WhenActionsIdleAsync). Awaits
            // before Dispose never captured the new disposal task.
            if (_sharedPanelLoader is { } panelLoader)
            {
                _sharedPanelLoader = null;
                _sharedPanelRoot = null;
                try { panelLoader.Dispose(); } catch (Exception error) { AddAppCause(failures, error); }
                try { await JoinOriginalAppTaskAsync(panelLoader.WhenActionsIdleAsync(), failures); }
                catch (Exception error) { AddAppCause(failures, error); }
            }
            // Retire the mounted automation occupant (remove its exact view and join its real close),
            // then any held-but-never-mounted page still in custody. Both retire through the typed
            // host ledger so close joins genuine release/faults.
            var mountedPage = _mountedAutomationPage;
            var heldPage = _heldAutomationPage;
            _mountedAutomationPage = null;
            _heldAutomationPage = null;
            if (mountedPage is not null)
            {
                if (_sharedPanelHost is not null)
                { try { _sharedPanelHost.RemoveChild(mountedPage); } catch (Exception error) { AddAppCause(failures, error); } }
                try { await JoinOriginalAppTaskAsync(mountedPage.CloseAndDrainAsync(), failures); }
                catch (Exception error) { AddAppCause(failures, error); }
            }
            if (heldPage is not null && !ReferenceEquals(heldPage, mountedPage))
            {
                try { await JoinOriginalAppTaskAsync(heldPage.CloseAndDrainAsync(), failures); }
                catch (Exception error) { AddAppCause(failures, error); }
            }
            foreach (var session in _modelSessions.ToArray())
            {
                try { session.Dispose(); } catch (Exception error) { AddAppCause(failures, error); }
            }
            _modelSessions.Clear();
            if (_shellLoader is not null)
            {
                try { _shellLoader.Dispose(); } catch (Exception error) { AddAppCause(failures, error); }
                try { await JoinOriginalAppTaskAsync(_shellLoader.WhenActionsIdleAsync(), failures); }
                catch (Exception error) { AddAppCause(failures, error); }
                _shellLoader = null;
            }
            // ACCEPTED retirement: cancel/dispose the model-projection subscription/read CTS here,
            // at the shared-owned settlement seam. This seam is joined by host close before the
            // App/window lifetimes retire, so the host never waits forever on its own uncancelled
            // projection; a declined (vetoed) close never reaches this seam and stays live.
            if (_modelProjectionCts is { } projectionCts)
            {
                try { projectionCts.Cancel(); } catch (ObjectDisposedException) { }
                try { projectionCts.Dispose(); } catch (ObjectDisposedException) { }
                _modelProjectionCts = null;
            }
        }

        private Task<HavenSharedOpenResult> OpenProfilePanelAsync(CancellationToken cancellationToken)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent) return Task.FromResult(HavenSharedOpenResult.Denied);
            var owner = _services.GetService<NativeCakeAccountUiOwner>();
            if (owner is null) return Task.FromResult(HavenSharedOpenResult.Refused("ProfileUnavailable", "The native profile owner is unavailable."));
            var window = TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException("The Haven host window is unavailable.");
            // Admission is reserved BEFORE the native owner is invoked (AdmitOriginal reserves a
            // slot in the host ledger before producing), so close joins the genuine open task.
            return AdmitOriginal(async () =>
            {
                Task original;
                try { original = owner.OpenAsync(window); }
                catch (Exception error) { return HavenSharedOpenResult.Refused("ProfileOpenFailed", error.Message); }
                original = Track(original);
                try { await original; }
                catch (Exception error) { return HavenSharedOpenResult.Refused("ProfileOpenFailed", error.Message); }
                return HavenSharedOpenResult.Succeeded();
            });
        }

        /// <summary>Opens the genuine Home-owned automation library as the real saved-library sidebar
        /// by mounting the owning <see cref="OriginalAutomationLibraryDesktopPage"/> (same canonical
        /// engine/data/permissions) into the shared-panel host — adapting only the chrome from the
        /// legacy tab presentation. Refusals/faults surface as structured results and the retained
        /// page close is joined at host/panel settlement. It never fabricates a sidebar or uses a
        /// synthetic actor/permission.</summary>
        private Task<HavenSharedOpenResult> OpenAutomationsPanelAsync(CancellationToken cancellationToken)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent) return Task.FromResult(HavenSharedOpenResult.Denied);
            if (_sharedPanelHost is null)
                return Task.FromResult(HavenSharedOpenResult.Refused("PanelHostUnavailable", "The authored shared-panel host is unavailable."));
            var window = TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException("The Haven host window is unavailable.");
            ICanonicalAutomationLibraryOriginalReadSource? source;
            HomeLocalProfileIdentity? profiles;
            ICanonicalAutomationDefinitionOriginalProcessSource? writer;
            try { (source, profiles, writer) = ResolveAutomationComposition(); }
            catch (Exception error)
            { return Task.FromResult(HavenSharedOpenResult.Refused("AutomationCompositionUnavailable", error.Message)); }
            if (source is null || profiles is null || writer is null)
                return Task.FromResult(HavenSharedOpenResult.Refused("AutomationCompositionUnavailable",
                    "The canonical automation library composition is unavailable in this session."));
            var generation = checked(++_sharedPanelGeneration);
            return AdmitOriginal(async () =>
            {
                OriginalAutomationLibraryDesktopPage? acquired = null;
                try
                {
                    // Reuse the held page only when it is genuinely reusable: same canonical binding
                    // AND any prior close resolved. An unresolved close is never reused.
                    var held = _heldAutomationPage;
                    if (held is { } existing)
                    {
                        var priorClose = existing.OriginalClose;
                        if (priorClose is not null && !priorClose.IsCompletedSuccessfully)
                            throw new InvalidOperationException("The actual saved-library close remains unresolved.");
                        if (!existing.HasOriginalBinding(source, profiles, window,
                            _appLifetime, _windowLifetime, writer))
                            throw new UnauthorizedAccessException("The actual library page composition changed.");
                        if (priorClose is not null) held = null;
                    }
                    var page = held;
                    if (page is null)
                    {
                        OriginalAutomationLibraryDesktopPage? retained = null;
                        void Capture(OriginalAutomationLibraryDesktopPage actual)
                        {
                            if (retained is not null && !ReferenceEquals(retained, actual))
                                throw new InvalidOperationException("The library factory returned different actual page owners.");
                            retained = actual;
                            _heldAutomationPage = actual;
                        }
                        page = OriginalAutomationLibraryDesktopPage.BindOriginal(source, profiles, window,
                            _appLifetime, _windowLifetime, Capture, writer, expectedActor: _actor,
                            library: _services.GetRequiredService<ToolLibrarySource>());
                        if (!ReferenceEquals(page, retained))
                            throw new InvalidOperationException("Retain the actual page before library publication.");
                        acquired = page;
                        await page.InitializeAsync(cancellationToken);
                    }
                    // Generation/owner fence: a stale open retires only the EXACT candidate it
                    // acquired/reused above, never a newer replacement another opener mounted.
                    if (!IsPanelCurrent(generation, _actor?.ProfileId))
                    {
                        RetireAutomationPage(page);
                        return HavenSharedOpenResult.Denied;
                    }
                    if (!ShowAutomationPanel(page))
                        return HavenSharedOpenResult.Refused("PanelHostUnavailable",
                            "The authored shared-panel host is unavailable.");
                    return HavenSharedOpenResult.Succeeded();
                }
                catch (Exception cause)
                {
                    if (acquired is not null && !ReferenceEquals(_mountedAutomationPage, acquired))
                    {
                        // Relinquish this operation's custody and retire the exact acquired page
                        // through the typed host ledger so close joins its real cleanup/faults. The
                        // primary fault below is preserved independently of any cleanup fault; a
                        // page another current owner mounted is never retired here.
                        if (ReferenceEquals(_heldAutomationPage, acquired)) _heldAutomationPage = null;
                        _ = Track(acquired.CloseAndDrainAsync());
                    }
                    ExceptionDispatchInfo.Capture(cause).Throw();
                    throw;
                }
            });
        }

        /// <summary>Resolves the genuine Home-owned automation composition from the real DI services
        /// (the singleton factories perform the actual ownership/auth/composition validation) and
        /// the current Home profiles. Returns null members when the canonical composition is
        /// unavailable in this session — never a fabricated provider.</summary>
        private (ICanonicalAutomationLibraryOriginalReadSource? Source, HomeLocalProfileIdentity? Profiles,
            ICanonicalAutomationDefinitionOriginalProcessSource? Writer) ResolveAutomationComposition()
        {
            var provider = _services;
            if (provider is null || _home is null) return (null, null, null);
            var source = provider.GetService<ICanonicalAutomationLibraryOriginalReadSource>();
            var writer = provider.GetService<ICanonicalAutomationDefinitionOriginalProcessSource>();
            return (source, _home.Profiles, writer);
        }

        /// <summary>Mounts the genuine automation library page as the shared-panel sidebar occupant.
        /// It retires any loader occupant first (single-slot rotation) using the same capture-before-
        /// callback discipline as <see cref="ShowSharedPanel"/>; reentrant replacement mounts are
        /// preserved. Returns true only when the page was genuinely mounted (AddChild + HasOpenPanel).
        /// A page the host already MOUNTED is recognized by <see cref="_mountedAutomationPage"/>
        /// (real mount identity), never by held-custody state.</summary>
        private bool ShowAutomationPanel(OriginalAutomationLibraryDesktopPage page)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_sharedPanelHost is null) return false;
            var presentLoader = _sharedPanelLoader;
            var presentRoot = _sharedPanelRoot;
            var presentPage = _mountedAutomationPage;
            if (presentLoader is not null || (presentPage is not null && !ReferenceEquals(presentPage, page)))
            {
                _sharedPanelLoader = null;
                _sharedPanelRoot = null;
                _mountedAutomationPage = null;
                if (presentRoot is not null) _sharedPanelHost.RemoveChild(presentRoot);
                if (presentPage is not null) _sharedPanelHost.RemoveChild(presentPage);
                if (presentLoader is not null) RetireLoader(presentLoader);
                if (presentPage is not null)
                {
                    if (ReferenceEquals(_heldAutomationPage, presentPage)) _heldAutomationPage = null;
                    Track(presentPage.CloseAndDrainAsync());
                }
                if (_sharedPanelLoader is not null) return false;
                if (_mountedAutomationPage is { } replacement && !ReferenceEquals(replacement, page)) return false;
            }
            if (_mountedAutomationPage is not null && ReferenceEquals(_mountedAutomationPage, page))
                return true; // genuinely already mounted
            _mountedAutomationPage = page;
            _sharedPanelHost.AddChild(page);
            if (_shellBindings is { } shell)
            {
                shell.SetNotificationPopover(false);
                shell.SetModelPicker(null);
                shell.HasOpenPanel = true;
            }
            return true;
        }

        /// <summary>Retires the EXACT automation sidebar candidate. If it is still the mounted
        /// occupant a current owner/panel uses it, so it is left mounted (a stale open never
        /// unmounts a replacement). Otherwise the candidate's held custody is released and its
        /// genuine close joins through the host ledger so close observes real release/faults.</summary>
        private void RetireAutomationPage(OriginalAutomationLibraryDesktopPage candidate)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (candidate is null) return;
            if (ReferenceEquals(_mountedAutomationPage, candidate)) return;
            if (ReferenceEquals(_heldAutomationPage, candidate)) _heldAutomationPage = null;
            Track(candidate.CloseAndDrainAsync());
        }

        private async Task<HavenSharedOpenResult> OpenNotificationsPanelAsync(CancellationToken cancellationToken)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent) return HavenSharedOpenResult.Denied;
            var service = _services.GetService<HavenNotificationService>();
            var theme = _homeTheme?.Context;
            if (service is null || theme is null)
                return HavenSharedOpenResult.Refused("NotificationsUnavailable", "The durable Home notification service is unavailable.");
            var actor = _actor;
            if (actor is null) return HavenSharedOpenResult.Denied;
            var generation = checked(++_sharedPanelGeneration);
            var bindings = new HavenNotificationsCuiBindings(this, service, generation, actor);
            var loader = new CuiControlLoader(HomeAppsCuiDocument.CreateControlRegistry());
            // Configure binding/theme/action context before loading so the authored Repeat
            // captures this panel's real notification source and the genuine Home theme.
            loader.SetThemePreferenceContext(theme);
            loader.SetBindingContext(bindings);
            loader.SetActionDispatcher(bindings);
            CuiDocument document;
            try { document = HavenNotificationsCuiDocument.Load(); }
            catch (CuiRuntimeLoadException error)
            {
                loader.Dispose();
                return HavenSharedOpenResult.Refused("PanelLoadBlocked", error.Message);
            }
            var loaded = loader.TryLoad(document);
            if (loaded.Root is null || loaded.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
            {
                loader.Dispose();
                return HavenSharedOpenResult.Refused("PanelLoadFailed", "The authored notifications panel failed to load.");
            }
            loader.WireBindings(loaded.Root);
            if (_sharedPanelHost is null)
            {
                RetireLoader(loader);
                return HavenSharedOpenResult.Refused("PanelHostUnavailable",
                    "The authored shared-panel host is unavailable.");
            }
            // Admission is reserved before invoking the durable provider read.
            var load = AdmitOriginal(async () =>
            {
                await bindings.LoadCoreAsync(cancellationToken);
                return HavenSharedOpenResult.Succeeded();
            });
            // Mount propagates the REAL outcome: a missing/retired/reentrant host is a structured
            // refusal (or fault), never a silent success while the panel stays closed. Every already
            // admitted read is always joined before this gateway settles a mount refusal or fault, so
            // the real read settlement/fault is retained and observable (and close joins it), rather
            // than abandoning the gateway invocation. A mount fault rethrows after joining (wrapping
            // a concurrent read fault), preserving the exact primary/read causes.
            bool mounted;
            try
            {
                mounted = ShowSharedPanel(loader, loaded.Root, compactNotificationPopover: true);
            }
            catch (Exception error)
            {
                await JoinReadPreservingFaultAsync(load, error);
                throw;
            }
            if (!mounted)
            {
                var settled = await JoinReadAsync(load);
                return settled.Opened
                    ? HavenSharedOpenResult.Refused("PanelHostUnavailable",
                        "The authored shared-panel host is unavailable.")
                    : settled;
            }
            var result = await JoinReadAsync(load);
            if (result.Opened && IsPanelCurrent(generation, actor.ProfileId))
            {
                _notificationRows = bindings;
                RefreshNotificationsUnread();
            }
            return result;
        }

        /// <summary>Joins an already-admitted shared-panel read so its real settlement/fault is
        /// retained and observable (and close joins it) before the gateway settles a mount refusal.
        /// Never abandons the admitted read when the mount refused.</summary>
        private static async Task<HavenSharedOpenResult> JoinReadAsync(Task load) => await ThenResult(load);

        /// <summary>Joins an already-admitted read when the mount faulted, then rethrows the mount
        /// fault. If the read also faulted, both causes are preserved as an AggregateException so
        /// neither the primary mount fault nor the read/cleanup fault is swallowed.</summary>
        private static async Task JoinReadPreservingFaultAsync(Task load, Exception mountFault)
        {
            Exception? readFault = null;
            try { await load.ConfigureAwait(false); }
            catch (Exception error) { readFault = error; }
            if (readFault is not null)
                throw new AggregateException(mountFault, readFault);
            ExceptionDispatchInfo.Capture(mountFault).Throw();
        }

        /// <summary>Opens the authentic Home Universal Model Picker for the current profile,
        /// composed from the REAL provider/repository/actor-session with the SAME Home profile/
        /// state/broker/authorization/provider-registry/privacy owners (User scope only).
        /// If the genuine composition is unavailable the rail model control stays truthfully
        /// refused — never a fixture catalogue or permanently disabled stand-in.</summary>
        private sealed record ModelPickerPanelOutcome(HavenSharedOpenResult OpenResult, HomeDiscoverModelUseResult? Selection = null);

        private HomeModelOutcomePreferences OutcomePreferences(AuthenticatedResourceActor actor) =>
            new(_services.GetRequiredService<IVersionedSettingsStore>(), actor.ProfileId, async token =>
            {
                if (_actor != actor || !await ObserveAppearanceAuthorityAsync(token))
                    throw new UnauthorizedAccessException("Reopen the model picker in the current profile.");
            });

        private async Task<HavenSharedOpenResult> OpenModelPickerPanelAsync(CancellationToken token) =>
            (await OpenModelPickerPanelCoreAsync(token, null)).OpenResult;

        private async Task<HomeDiscoverModelUseResult> UseDiscoveredModelAsync(HomeDiscoverIdentity identity, CancellationToken token)
        {
            var outcome = await OpenModelPickerPanelCoreAsync(token, identity);
            return outcome.Selection ?? new(false, outcome.OpenResult.Code,
                outcome.OpenResult.Message ?? "The model picker could not choose this model.");
        }

        private Task<ModelPickerPanelOutcome> OpenModelPickerPanelCoreAsync(CancellationToken cancellationToken, HomeDiscoverIdentity? modelToUse)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent) return Task.FromResult(new ModelPickerPanelOutcome(HavenSharedOpenResult.Denied));
            var theme = _homeTheme?.Context;
            if (theme is null) return Task.FromResult(new ModelPickerPanelOutcome(HavenSharedOpenResult.Refused("ThemeUnavailable", "The genuine Home theme is not ready.")));
            var generation = checked(++_sharedPanelGeneration);
            // Conversation tools belong only to the originating tab. The model
            // preference is profile-wide, including a selection from Model Hub.
            var originalChrome = _chrome;
            var originalTab = originalChrome?.State.SelectedTabId;
            var originalSession = originalChrome is not null && originalTab is { } originatingTab
                ? originalChrome.ObserveOriginalAppContent(originatingTab) : null;
            return AdmitOriginal<ModelPickerPanelOutcome>(async () =>
            {
                // Re-observe the ACTUAL current Home actor (not the startup-cached _actor) and
                // refuse before any work if this panel's profile no longer matches. The whole
                // open runs on the UI thread (no ConfigureAwait(false) after real profile/provider
                // I/O) so control load/mount and Surface.ApplyState/PropertyChanged publication
                // are fenced before visible mutation on the UI thread.
                var actor = await ObserveActorAsync(cancellationToken);
                if (actor is null || !IsPanelCurrent(generation, actor.ProfileId))
                    return new(HavenSharedOpenResult.Denied);
                // Capture conversation-specific controls before awaiting picker setup.
                // Moving focus cannot transfer their authority to a different chat.
                NativeAppContentRegistry.IOriginalChatModelTarget? originalChat = null;
                if (modelToUse is null && originalChrome is not null && originalTab is { } tabId && originalSession is not null &&
                    originalChrome.State.SelectedTabId == tabId &&
                    ReferenceEquals(originalChrome.ObserveOriginalAppContent(tabId), originalSession))
                {
                    originalChat = NativeAppContentRegistry.CaptureOriginalChatModelTarget(
                        originalSession, tabId, actor.ProfileId);
                    if (originalChat is not null &&
                        (originalChrome.State.SelectedTabId != tabId ||
                         !ReferenceEquals(originalChrome.ObserveOriginalAppContent(tabId), originalChat.OriginalSession)))
                        originalChat = null;
                }
                HomeModelPickerOriginalSessionProvider? incomingSession = null;
                CuiControlLoader? incomingLoader = null;
                var loaderTransferred = false;
                var sessionTransferred = false;
                Exception? openingFailure = null;
                try
                {
                    HomeModelPickerOriginalSessionProvider session;
                    try
                    {
                        var routes = new HomeVersionedModelRouteRepository(_home.StateStore);
                        var provider = new HomeModelPickerFeatureProvider(_home.Profiles, routes,
                            _services.GetRequiredService<IModelProviderRegistry>(),
                            _services.GetRequiredService<IPrivacyPreferenceStore>(),
                            _home.Resources, _home.Broker);
                        // The single shared route-commit seam: a successful guarded CAS save notifies the
                        // retained Home-owned selection source so the genuine projection republishes live.
                        var notifying = new RouteNotifyingModelPickerProvider(provider, async savedRoute =>
                        {
                            var source = _homeModelSelectionSource ?? _services.GetService<HomeModelSelectionSource>();
                            source?.NotifyRouteCommitted();
                            if (string.Equals(savedRoute.Category, "chat", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(savedRoute.Scope, "User", StringComparison.OrdinalIgnoreCase) &&
                                source is not null && originalChrome is not null)
                            {
                                var commit = Interlocked.Increment(ref _chatRouteCommitGeneration);
                                var applied = ApplyCommittedProfileRouteAsync(source, originalChrome,
                                    actor, commit, savedRoute,
                                    originalChat is { ReceivesPickerCommit: true } ? originalChat : null, ModelProjectionToken);
                                await Track(applied).ConfigureAwait(false);
                            }
                        });
                        session = new HomeModelPickerOriginalSessionProvider(notifying, _home.Profiles);
                        incomingSession = session;
                        var begun = await session.BeginAsync(cancellationToken);
                        if (!begun) return new(HavenSharedOpenResult.Refused("OriginalModelSessionUnavailable",
                            "The originating model manager session could not be bound to the current Home actor."));
                    }
                    catch (Exception error)
                    {
                        return new(HavenSharedOpenResult.Refused("ModelCompositionUnavailable", error.Message));
                    }

                    var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(session),
                        source: _homeModelSelectionSource, actor: actor,
                        conversationSource: originalChat?.CreateConversationPickerSource(actor),
                        runtimeSource: new HomeDulcheModelPickerRuntime(_services.GetRequiredService<DulcheLocalClient>(),
                            async token => await ReobserveActorAsync(actor, token) == ActorAdmissionStatus.Current &&
                                IsPanelCurrent(generation, actor.ProfileId), ModelProjectionToken),
                        contextPolicyRepository: new HomeModelContextPolicyRepository(_home.StateStore),
                        failureSink: _services.GetService<HavenNotificationService>() is { } notifications
                            ? new ModelPickerFailureSink(notifications, () => _chrome?.State.SelectedTabId)
                            : null,
                        modelProfileRepository: new HomeModelProfileRepository(_home.StateStore),
                        presentApproval: _services.GetService<HavenOS.Home.NativeUI.HomeNativeApprovalWindowOwner>() is { } approvals &&
                            approvals.IsBoundToOriginalComposition(_home)
                            ? (requestId, token) => approvals.PresentInlineOriginalAsync(_actualWindow, requestId, token, theme: _homeTheme?.Context)
                            : null);
                    // Fence publication BEFORE the controller mutates its surface: a retired panel or
                    // actor switch must never publish. Preserves standalone callers (gate null).
                    controller.PublicationGate = () => IsPanelCurrent(generation, actor.ProfileId);
                    // Owner repair 30 November 2026: the compact picker footer authors a settings
                    // gear glyph and a canonical chevron. The previous bare registry resolved
                    // neither, so every production open refused as PanelLoadFailed and the model
                    // picker was unreachable. Register the SAME canonical vector catalogue and
                    // packaged SVG resolver used by the other shipped CUI hosts.
                    var pickerRegistry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
                    NineToOne.Web.BrowserCanonicalIcons.Register(pickerRegistry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
                    var loader = new CuiControlLoader(pickerRegistry);
                    incomingLoader = loader;
                    loader.SetThemePreferenceContext(theme);
                    bool ActivityCurrent() => IsPanelCurrent(generation, actor.ProfileId) && _actor == actor &&
                        originalChrome is not null && ReferenceEquals(originalChrome, _chrome);
                    var activity = new HomeModelActivity(() => ActivityCurrent()
                        ? NativeAppContentRegistry.ObserveModelWork(originalChrome!, actor) : [], ActivityCurrent);
                    activity.Refresh();
                    HomeOutcomePicker? outcome = null;
                    if (originalTab is { } outcomeTab && modelToUse is null && originalChrome is not null)
                    {
                        var outcomes = _services.GetRequiredService<HomeModelOutcomes>();
                        var store = OutcomePreferences(actor);
                        if (!outcomes.CanSave)
                            await outcomes.RestoreAsync(actor, store, cancellationToken);
                        bool CurrentTarget() => ActivityCurrent() && outcomes.Current(actor) &&
                            originalChrome.State.SelectedTabId == outcomeTab &&
                            ReferenceEquals(originalChrome.ObserveOriginalAppContent(outcomeTab), originalSession) &&
                            (originalSession is null || Equals(NativeAppContentRegistry.CaptureOriginalChatModelTarget(
                                originalSession, outcomeTab, actor.ProfileId)?.PickerIdentity, originalChat?.PickerIdentity));
                        if (!CurrentTarget()) return new(HavenSharedOpenResult.Denied);
                        outcome = new HomeOutcomePicker(outcomes, store, controller.Surface, actor, outcomeTab,
                            originalChat?.ConversationId, CurrentTarget, EnsureLayoutStoreAsync);
                    }
                    HomeModelSuggestions? suggestions = null;
                    if (modelToUse is null && originalChrome?.State.SelectedTab.Privacy == BrowserTabPrivacy.Standard)
                    {
                        var hardware = new Haven.Infrastructure.LocalModelHardwareProbe();
                        bool Online() => IsCurrent && _actor == actor &&
                            !_services.GetRequiredService<IPrivacyPreferenceStore>().Current.LocalOnlyMode;
                        suggestions = _modelSuggestions ??= new HomeModelSuggestions(
                            new HomeDashboardModelSource(hardware, _services.GetRequiredService<IHuggingFaceModelService>(),
                                async ct => await ObserveActorAsync(ct), Online), actor, hardware,
                            _services.GetRequiredService<IModelProviderRegistry>(),
                            new HomeModelContextPolicyRepository(_home.StateStore),
                            new HomeModelProfileRepository(_home.StateStore), Online, ModelProjectionToken);
                    }
                    var pickerDispatcher = new HomeModelPickerDispatcher(controller, this, generation, actor, activity, outcome, suggestions);
                    loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface,
                        () => IsPanelCurrent(generation, actor.ProfileId),
                        choice => { Track(pickerDispatcher.DispatchAsync("SelectReasoningLevel", choice, ModelProjectionToken).AsTask()); }, activity, outcome, suggestions));
                    loader.SetActionDispatcher(pickerDispatcher);
                    var loaded = loader.TryLoad(controller.Surface.Document);
                    if (loaded.Root is null || loaded.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
                    {
                        return new(HavenSharedOpenResult.Refused("PanelLoadFailed", "The authored model-picker panel failed to load."));
                    }
                    loader.WireBindings(loaded.Root);
                    // Await the real session/controller/catalogue initialization BEFORE reporting
                    // success; surface its typed refusal/failure rather than discarding it.
                    var opened = await controller.OpenAsync("User", "chat", cancellationToken);
                    if (!opened.Succeeded || !IsPanelCurrent(generation, actor.ProfileId))
                    {
                        return new(opened.Succeeded ? HavenSharedOpenResult.Denied
                            : HavenSharedOpenResult.Refused(opened.Code ?? "ModelOpenFailed", opened.Message));
                    }
                    activity.Attach(loaded.Root);
                    var shown = ShowSharedPanel(loader, loaded.Root, controller.Surface);
                    loaderTransferred = true; // Show either mounted or retired the exact incoming loader.
                    if (!shown)
                        return new(HavenSharedOpenResult.Refused("PanelHostUnavailable",
                            "The authored shared-panel host is unavailable."));
                    _modelSessions.Add(session); sessionTransferred = true;
                    pickerDispatcher.DiscoverIfExpanded();
                    _ = Track(controller.ObserveRuntimeUntilSettledAsync(ModelProjectionToken));
                    HomeDiscoverModelUseResult? selection = null;
                    if (modelToUse is not null)
                        selection = await HomeDiscoverModelSelection.UseAsync(controller, modelToUse, cancellationToken, pickerDispatcher.ConfirmPickerClickAsync);
                    if (IsPanelCurrent(generation, actor.ProfileId))
                        FocusModelPickerControl(loaded.Root, "compact-model-main-role");
                    return new(HavenSharedOpenResult.Succeeded(), selection);
                }
                catch (Exception error) { openingFailure = error; throw; }
                finally
                {
                    try
                    {
                        if (incomingLoader is not null && !loaderTransferred)
                        {
                            if (ReferenceEquals(_sharedPanelLoader, incomingLoader))
                            {
                                // A throwing mount callback can follow the actual transfer.
                                // The host still owns that exact loader and its session.
                                if (!sessionTransferred && incomingSession is not null)
                                { _modelSessions.Add(incomingSession); sessionTransferred = true; }
                            }
                            else RetireLoader(incomingLoader);
                        }
                        if (!sessionTransferred) incomingSession?.Dispose();
                    }
                    catch (Exception cleanup) when (openingFailure is not null)
                    { throw new AggregateException("The original model-picker opening and incoming-resource cleanup failed.", openingFailure, cleanup); }
                }
            });
        }

        private async Task ApplyCommittedProfileRouteAsync(HomeModelSelectionSource source,
            HavenOS.Apps.Browse.BrowseChrome chrome, AuthenticatedResourceActor actor,
            long commit, HomeModelRouteContract savedRoute, NativeAppContentRegistry.IOriginalChatModelTarget? pickerTarget,
            CancellationToken token)
        {
            try
            {
                var hasConfiguredModel = savedRoute.Candidates.Any(candidate => candidate.Enabled);
                var snapshot = await source.ResolveAsync(commit, token);
                // A saved route whose provider/model cannot currently resolve still owns the
                // configured presentation identity; keep its name visible without enabling Send.
                if (snapshot is null && hasConfiguredModel)
                    snapshot = await source.ResolveConfiguredAsync(commit, token);
                // A temporary provider/catalogue failure is not an explicit clear.
                // Keep the original selection when a committed candidate still exists.
                if (snapshot is null && hasConfiguredModel) return;
                if (snapshot is not null && (snapshot.RouteId != savedRoute.RouteId ||
                    snapshot.RouteRevision != savedRoute.Version || snapshot.ScopeId != savedRoute.ScopeId)) return;
                var currentActor = await ObserveActorAsync(token);
                if (currentActor is null || currentActor != actor ||
                    snapshot is not null && snapshot.Actor != actor) return;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!IsCurrent || token.IsCancellationRequested || _actor != actor ||
                        commit != Volatile.Read(ref _chatRouteCommitGeneration) ||
                        !ReferenceEquals(_chrome, chrome)) return;
                    ApplyProfileSelection(snapshot, actor);
                    if (pickerTarget != null && ReferenceEquals(chrome.ObserveOriginalAppContent(chrome.State.SelectedTabId),
                        pickerTarget.OriginalSession))
                        pickerTarget.Apply(snapshot, actor);
                    _workspace?.PublishModelProjectionChanged();
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        /// <summary>Delegates a picker feature provider and notifies the shared Home-owned selection
        /// source ONLY after a real canonical route commit succeeds (the guarded CAS save). It forwards
        /// every other operation unchanged and never invents a commit. It preserves the originating
        /// actor port so the session provider's fenced route edits continue to work.</summary>
        private sealed class RouteNotifyingModelPickerProvider(IHomeModelPickerFeatureProvider inner, Func<HomeModelRouteContract, Task> onRouteCommitted)
            : IHomeModelPickerOriginalActorFeatureProvider
        {
            private readonly IHomeModelPickerFeatureProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            private readonly Func<HomeModelRouteContract, Task> _onRouteCommitted = onRouteCommitted ?? throw new ArgumentNullException(nameof(onRouteCommitted));

            public Task<HomeCoreOperationResult<HomeModelCataloguePage>> GetCatalogueAsync(string? query = null, CancellationToken cancellationToken = default) =>
                _inner.GetCatalogueAsync(query, cancellationToken);
            public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> GetSnapshotAsync(string scope, string category, CancellationToken cancellationToken = default) =>
                _inner.GetSnapshotAsync(scope, category, cancellationToken);
            public Task<HomeCoreOperationResult<HomeModelRoutePreview>> PreviewResolutionAsync(HomeModelRoutePreviewRequest request, CancellationToken cancellationToken = default) =>
                _inner.PreviewResolutionAsync(request, cancellationToken);
            public async Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteAsync(HomeModelRouteEdit edit, CancellationToken cancellationToken = default)
            {
                var result = await _inner.UpdateRouteAsync(edit, cancellationToken).ConfigureAwait(false);
                if (result.Succeeded) await _onRouteCommitted(edit.Route).ConfigureAwait(false);
                return result;
            }
            public async Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteForActorAsync(
                AuthenticatedResourceActor expectedActor, HomeModelRouteEdit edit, CancellationToken cancellationToken = default)
            {
                var result = _inner is IHomeModelPickerOriginalActorFeatureProvider bound
                    ? await bound.UpdateRouteForActorAsync(expectedActor, edit, cancellationToken).ConfigureAwait(false)
                    : new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Unsupported", "The underlying route owner is unavailable.");
                if (result.Succeeded) await _onRouteCommitted(edit.Route).ConfigureAwait(false);
                return result;
            }
            public Task<HomeCoreOperationResult<object>> RetryAuditAsync(string requestId, CancellationToken cancellationToken = default) =>
                _inner.RetryAuditAsync(requestId, cancellationToken);
            public Task<HomePermissionAuthorization?> GetApprovalAuthorizationAsync(string requestId, CancellationToken cancellationToken = default) =>
                _inner is IHomeModelPickerOriginalActorFeatureProvider bound
                    ? bound.GetApprovalAuthorizationAsync(requestId, cancellationToken)
                    : Task.FromResult<HomePermissionAuthorization?>(null);
        }

        private static async Task<HavenSharedOpenResult> ThenResult(Task load)
        {
            try { await load.ConfigureAwait(false); }
            catch (OperationCanceledException) { return HavenSharedOpenResult.Refused("Cancelled", "The shared panel load was cancelled."); }
            catch (Exception error) { return HavenSharedOpenResult.Refused("LoadFailed", error.Message); }
            return HavenSharedOpenResult.Succeeded();
        }

        /// <summary>Reads the authored Haven shared-panel shell CUI document from the GENUINE V1
        /// compiled transport owned by the Haven.SharedHeader component (hard format/ABI/registry/
        /// capability admission on the whole bundle) with no raw parser fallback.</summary>
        private static class HavenSharedPanelShellDocument
        {
            public static CuiDocument Load() => HavenSharedHeaderDocuments.LoadShell();
        }

        /// <summary>Reads the authored Haven notifications CUI document from the packaged compiled
        /// V1 transport. The compiled bundle is emitted by the CUI build target in the
        /// Haven.SharedHeader component; if the bundle or the requested source is absent this fails
        /// fast with a structured load exception rather than silently reparsing raw source.</summary>
        private static class HavenNotificationsCuiDocument
        {
            public static CuiDocument Load() => HavenSharedHeaderDocuments.LoadNotifications();
        }

        /// <summary>Nonvisual binding context for the authored shared-panel shell. The authored
        /// shell drives backdrop/visibility from HasOpenPanel; the host only changes this value and
        /// mounts the active panel control into the authored host element.</summary>
        private sealed partial class SharedPanelShellBindings(UnifiedWorkspaceHost host)
            : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
        {
            private bool _hasOpenPanel;
            private bool _isNotificationPopover;
            private Button? _modelOpener;
            private HavenSharedPanelPlacement _compactPlacement = HavenSharedPanelPlacement.Compact(default, null, 1);
            public HomeModelPickerCuiSurface? ModelPicker { get; private set; }
            public bool IsNotificationPopover => _isNotificationPopover;
            public bool IsPopover => _isNotificationPopover || ModelPicker is { IsSettingsOpen: false };
            public event PropertyChangedEventHandler? PropertyChanged;
            public void SetNotificationPopover(bool enabled)
            {
                if (_isNotificationPopover == enabled) return;
                _isNotificationPopover = enabled;
                _modelOpener = null;
                RefreshPanelPlacement();
            }
            public bool HasOpenPanel
            {
                get => _hasOpenPanel;
                set
                {
                    if (_hasOpenPanel == value) return;
                    _hasOpenPanel = value;
                    if (value) ClearNotice();
                    Notify("HasOpenPanel");
                    Notify("HasTabNotice");
                }
            }
            public bool TryGetValue(string path, out object? value)
            {
                value = path switch
                {
                    "HasOpenPanel" => _hasOpenPanel,
                    "InspectorVisible" => host._inspector?.Docked == true,
                    "InspectorColumns" => host._inspector?.FrameColumns ?? "0 1fr 0",
                    "InspectorRows" => host._inspector?.FrameRows ?? "1fr 0",
                    "InspectorColumn" => host._inspector?.DockColumn ?? 1,
                    "InspectorRow" => host._inspector?.DockRow ?? 1,
                    "ShowInspectorMode" => host._inspector?.Annotating == true && host._inspector.Visible,
                    "SelectingOne" => host._inspector?.Area != true,
                    "SelectingArea" => host._inspector is { Area: true, RectanglePick: false },
                    "SelectingRectangle" => host._inspector?.RectanglePick == true,
                    "PanelBackdrop" => IsPopover ? "#00000000" : "#667F7F7F",
                    "PanelHorizontalAlignment" => HorizontalAlignment.Stretch,
                    "PanelVerticalAlignment" => IsPopover ? _compactPlacement.VerticalAlignment : VerticalAlignment.Stretch,
                    "PanelMargin" => IsPopover ? _compactPlacement.Margin : new Thickness(16),
                    "PanelMinWidth" => 0d,
                    "PanelMaxWidth" => IsPopover ? _compactPlacement.MaxWidth : 1152d,
                    "PanelMaxHeight" => _isNotificationPopover ? Math.Min(574d, _compactPlacement.MaxHeight)
                        : IsPopover ? _compactPlacement.MaxHeight : 720d,
                    "PanelShowHeaderClose" => !IsPopover,
                    "HasTabNotice" => _noticeTitle is not null && !_hasOpenPanel,
                    "NoticeTitle" => _noticeTitle ?? "",
                    "NoticeDetail" => _noticeDetail ?? "",
                    "PanelHasSurface" => ModelPicker is not { IsSettingsOpen: false },
                    "PanelPadding" => _isNotificationPopover ? new Thickness(0, 12, 3, 12)
                        : new Thickness(ModelPicker is { IsSettingsOpen: false } ? 0 : 16),
                    _ => null
                };
                return value is not null;
            }

            public void SetModelPicker(HomeModelPickerCuiSurface? modelPicker)
            {
                if (ReferenceEquals(ModelPicker, modelPicker)) return;
                ModelPicker = modelPicker;
                _modelOpener = null;
                RefreshPanelPlacement();
            }

            public void RefreshPanelPlacement()
            {
                if (IsPopover) ReadCompactPlacement();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }

            public void UpdateCompactPlacement()
            {
                if (!HasOpenPanel || !IsPopover || !host.IsCurrent) return;
                var previous = _compactPlacement;
                ReadCompactPlacement();
                if (previous == _compactPlacement) return;
                // Only geometry changed: avoid refreshing unrelated live bindings
                // or replacing the mounted model picker and its retained draft.
                if (previous.Margin != _compactPlacement.Margin) Notify("PanelMargin");
                if (previous.VerticalAlignment != _compactPlacement.VerticalAlignment) Notify("PanelVerticalAlignment");
                if (previous.MaxWidth != _compactPlacement.MaxWidth) Notify("PanelMaxWidth");
                if (previous.MaxHeight != _compactPlacement.MaxHeight) Notify("PanelMaxHeight");
            }

            private void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

            public void UpdateInspector()
            {
                foreach (var key in new[] { "InspectorColumns", "InspectorRows", "InspectorColumn", "InspectorRow",
                    "InspectorVisible", "ShowInspectorMode", "SelectingOne", "SelectingArea", "SelectingRectangle" })
                    Notify(key);
            }

            private void ReadCompactPlacement()
            {
                if (host.Content is not Control root || host._scene is not { } scene) return;
                if (_modelOpener is not { IsEffectivelyVisible: true } || !_modelOpener.IsAttachedToVisualTree()
                    || !_modelOpener.GetVisualAncestors().Contains(scene))
                    _modelOpener = scene.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(button => button.Name == (_isNotificationPopover ? "HavenNotificationsButton" : "HavenModelButton")
                            && button.IsEffectivelyVisible);
                Rect? anchor = _modelOpener is { } opener && opener.TranslatePoint(default, root) is { } origin
                    ? new Rect(origin, opener.Bounds.Size) : null;
                _compactPlacement = HavenSharedPanelPlacement.Compact(root.Bounds.Size, anchor, CuiInterfaceScale.For(root), _isNotificationPopover);
            }
            public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Dispatcher.UIThread.VerifyAccess();
                if (command is "inspect.elementMode" or "inspect.areaMode" or "inspect.rectangleMode" or "inspect.endPick")
                {
                    if (host.IsCurrent && !HasOpenPanel) host._inspector?.ChangePickMode(command);
                    return ValueTask.CompletedTask;
                }
                if (command == "9to1.Haven.DismissNotice")
                {
                    ClearNotice();
                    return ValueTask.CompletedTask;
                }
                if (command == "9to1.Haven.ShowNotice")
                {
                    ClearNotice();
                    return new ValueTask(host.OpenNotificationsPanelAsync(cancellationToken));
                }
                if (command == "9to1.Haven.ClosePanel")
                {
                    // Dismissal is local presentation retirement, not a model/route mutation or
                    // account operation. Do not make a backend read a prerequisite for closing.
                    if (host.IsCurrent && HasOpenPanel) host.HideSharedPanel();
                }
                else host.PublishSharedRefusal("UnknownCommand", $"Unknown shared-panel command '{command}'.");
                return ValueTask.CompletedTask;
            }
        }

        /// <summary>Routes model-picker CUI actions through the Home controller using canonical
        /// named &lt;Action parameter=...&gt; declarations. Every command is fenced against the exact
        /// mounted panel generation/profile before any owning operation or surface mutation; a
        /// retired panel refuses and never reaches the service. Missing/malformed parameters refuse
        /// structurally rather than silently succeeding.</summary>
        private sealed class HomeModelPickerDispatcher(HomeModelPickerCuiController controller, UnifiedWorkspaceHost host,
            long generation, AuthenticatedResourceActor actor, HomeModelActivity activity, HomeOutcomePicker? outcome, HomeModelSuggestions? suggestions)
            : ICuiActionDispatcher
        {
            private readonly HomeModelPickerCuiController _controller = controller;

            // A click chooses a preference only. It authorises neither
            // dispatch, context sharing, provider access nor a future action.
            internal async Task<bool> ConfirmPickerClickAsync(string id, CancellationToken token)
            {
                if (!_host.IsPanelCurrent(_generation, _profile)) return false;
                var permissions = _host._home.Permissions;
                var request = await permissions.ReadRequestObservationAsync(id, token);
                if (request is not
                    {
                        State: HomePermissionRequestState.PendingApproval,
                        Scope: { TargetAppId: HomeModelPickerFeatureProvider.AppId, ActionName: "models.routes.update", IncludesAllObjects: false },
                        Policy: { Risk: HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.Routine, IsReversible: true, HasExternalSideEffects: false },
                        Caller.IsVerified: true
                    } || request.RequestId != id || request.Impact.ResourceBinding?.OriginalActor != _actor ||
                    request.Caller.CallerId != _actor.ActorId || request.Caller.Origin != _profile ||
                    request.SessionId != _actor.AuthenticationRevision ||
                    await _host.ReobserveActorAsync(_actor, token) != ActorAdmissionStatus.Current ||
                    !_host.IsPanelCurrent(_generation, _profile)) return false;
                return (await permissions.DecideAsync(id, HomeApprovalChoice.AcceptOnce, cancellationToken: token)).Succeeded;
            }

            internal void DiscoverIfExpanded()
            {
                if (suggestions is null || !_host.IsPanelCurrent(_generation, _profile) || _controller.Surface.CompactRole != "chat" ||
                    !_controller.Surface.TryGetValue("CompactModelOpen", out var flag) || flag is not true) return;
                _ = Dispatch(() => suggestions.DiscoverAsync());
            }
            private readonly UnifiedWorkspaceHost _host = host;
            private readonly long _generation = generation;
            private readonly AuthenticatedResourceActor _actor = actor;
            private readonly string? _profile = actor.ProfileId;

            public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
            {
                // Admission fence: refuse before invoking any owning operation when this panel is
                // no longer the mounted/current one.
                if (!_host.IsPanelCurrent(_generation, _profile))
                { _host.PublishSharedRefusal("StalePanel", "This model-picker panel is no longer current."); return; }
                if (command is "ShowModelSettings" or "ShowCompactPicker")
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _host.ShowModelPickerView(command == "ShowModelSettings");
                    return;
                }
                if (command == "GetMoreModels")
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_host.OpenModelHubDiscover())
                        _host.PublishSharedRefusal("ModelHubUnavailable", "Home's Models page is not available.");
                    return;
                }
                if (command == "StopModelPreparationWait")
                {
                    // Stopping a local observer performs no model transition. Keep it
                    // responsive even if an authentication read is currently unavailable.
                    await Dispatch(() => _controller.ExecuteAsync(new(HomeModelPickerAction.StopModelPreparationWait),
                        cancellationToken));
                    return;
                }
                // Full current actor/admission re-validation BEFORE calling the owner, so a
                // retired/actor-switched panel refuses before touching the owning service. The
                // exact mounted panel/generation is re-checked AFTER the await, because the panel
                // may retire during the awaited re-observation.
                var admission = await _host.ReobserveActorAsync(_actor, cancellationToken);
                if (admission != ActorAdmissionStatus.Current || !_host.IsPanelCurrent(_generation, _profile))
                {
                    _host.PublishSharedRefusal(ActorAdmissionCode(admission), admission == ActorAdmissionStatus.Cancelled
                        ? "The model-picker admission was cancelled."
                        : "This model-picker panel is no longer current for the authenticated profile.");
                    return;
                }
                if (suggestions is not null)
                {
                    switch (command)
                    {
                        case "ReviewSuggestion" when parameter is HomeModelSuggestions.Row choice:
                            suggestions.Review(choice);
                            return;
                        case "ToggleSuggestionInfo":
                            suggestions.ToggleDetails();
                            return;
                        case "BackToSuggestions":
                            suggestions.Review(null);
                            return;
                        case "CancelModelDownload":
                            suggestions.CancelTransfer();
                            return;
                        case "RetrySuggestions":
                            await Dispatch(() => suggestions.DiscoverAsync(force: true));
                            return;
                        case "InstallSuggestion" when parameter is HomeModelSuggestions.Row confirmed:
                            await Dispatch(async () =>
                            {
                                if (await suggestions.InstallAsync(confirmed) && _host.IsPanelCurrent(_generation, _profile))
                                    await _controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue), cancellationToken);
                            });
                            return;
                    }
                }
                if (command == "UseDefaultOutcome") { outcome?.Reset(); return; }
                if (command == "SaveDefaultOutcome")
                {
                    if (outcome is not null) await _host.Track(outcome.SaveAsync(cancellationToken));
                    return;
                }
                if (command is "OpenModelWork" or "PauseModelWork" or "ResumeModelWork" or "StopModelWork")
                {
                    if (parameter is not HomeModelActivity.Row row || !activity.Issued(row))
                    {
                        activity.Report("That activity has changed. Check the list again.");
                        return;
                    }
                    var control = command switch
                    {
                        "OpenModelWork" => ModelWorkCommand.Open,
                        "PauseModelWork" => ModelWorkCommand.Pause,
                        "ResumeModelWork" => ModelWorkCommand.Resume,
                        "StopModelWork" => ModelWorkCommand.Stop,
                        _ => throw new ArgumentOutOfRangeException(nameof(command))
                    };
                    await Dispatch(() => _host.ControlModelWorkAsync(activity, row, control, _actor, cancellationToken));
                    return;
                }
                switch (command)
                {
                    case "Refresh":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.Refresh,
                            Scope: (parameter as HomeModelPickerScopeSelection)?.Scope ?? _controller.Surface.Scope,
                            Category: (parameter as HomeModelPickerScopeSelection)?.Category ?? _controller.Surface.Category), cancellationToken));
                        return;
                    case "RefreshCatalogue":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.RefreshCatalogue), cancellationToken));
                        return;
                    case "RetryModelPreparation":
                        await Dispatch(() => _controller.ExecuteAsync(new(HomeModelPickerAction.RetryModelPreparation), cancellationToken));
                        return;
                    case "RefreshPickerConversation":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.RefreshConversation), cancellationToken));
                        return;
                    case "ToggleFamily" when parameter is HomeModelPickerFamilySelection family:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.ToggleFamily, FamilyKey: family.FamilyKey), cancellationToken));
                        return;
                    case "ToggleFamily":
                        RefuseMalformed(command);
                        return;
                    case "SelectCompactRole" when parameter is string role:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SelectCompactRole, Category: role), cancellationToken));
                        DiscoverIfExpanded();
                        return;
                    case "ToggleCompactSection" when parameter is string section:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.ToggleCompactSection, FamilyKey: section), cancellationToken));
                        DiscoverIfExpanded();
                        return;
                    case "ChooseCompactModel" when parameter is HomeModelPickerCatalogueSelection compactChoice:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.ChooseCompactModel, Category: compactChoice.CompactRole, ProviderId: compactChoice.ProviderId,
                            ModelId: compactChoice.ModelId, ArtifactRevision: compactChoice.ArtifactRevision)
                            { ConfirmPickerClick = ConfirmPickerClickAsync }, cancellationToken));
                        return;
                    case "ChooseCompactSpecialist" when parameter is HomeModelPickerSpecialistSelection specialist:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.ChooseCompactSpecialist, SpecialistSelection: specialist), cancellationToken));
                        return;
                    case "SelectCompactRole" or "ToggleCompactSection" or "ChooseCompactModel" or "ChooseCompactSpecialist":
                        RefuseMalformed(command);
                        return;
                    case "AddCatalogueCandidate" when parameter is HomeModelPickerCatalogueSelection candidate:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.AddCatalogueCandidate, ProviderId: candidate.ProviderId,
                            ModelId: candidate.ModelId, ArtifactRevision: candidate.ArtifactRevision), cancellationToken));
                        return;
                    case "AddCatalogueCandidate":
                        RefuseMalformed(command);
                        return;
                    case "SelectCategory" when parameter is string category:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SelectCategory, Category: category), cancellationToken));
                        return;
                    case "SelectCategory":
                        RefuseMalformed(command);
                        return;
                    case "SelectRoute" when parameter is HomeModelPickerRouteSelection route:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SelectRoute, RouteId: route.RouteId), cancellationToken));
                        return;
                    case "SelectRoute":
                        RefuseMalformed(command);
                        return;
                    case "SetCandidateEnabled" when parameter is HomeModelPickerCandidateToggleSelection toggle:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SetCandidateEnabled, ProviderId: toggle.ProviderId, ModelId: toggle.ModelId,
                            ArtifactRevision: toggle.ArtifactRevision, Enabled: toggle.Enabled), cancellationToken));
                        return;
                    case "SetCandidateEnabled":
                        RefuseMalformed(command);
                        return;
                    case "MoveCandidateUp" or "MoveCandidateDown" when parameter is HomeModelPickerCandidateSelection move:
                        var moveAction = command == "MoveCandidateUp" ? HomeModelPickerAction.MoveCandidateUp : HomeModelPickerAction.MoveCandidateDown;
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(moveAction,
                            ProviderId: move.ProviderId, ModelId: move.ModelId, ArtifactRevision: move.ArtifactRevision), cancellationToken));
                        return;
                    case "MoveCandidateUp" or "MoveCandidateDown":
                        RefuseMalformed(command);
                        return;
                    case "SetReasoningLevel" when parameter is HomeModelPickerReasoningLevelSelection level:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SetReasoningLevel, ProviderId: level.ProviderId, ModelId: level.ModelId,
                            ArtifactRevision: level.ArtifactRevision, ReasoningLevelId: level.ReasoningLevelId), cancellationToken));
                        return;
                    case "SetReasoningLevel":
                        RefuseMalformed(command);
                        return;
                    case "ClearReasoningLevel" when parameter is HomeModelPickerReasoningLevelSelection clear:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SetReasoningLevel, ProviderId: clear.ProviderId, ModelId: clear.ModelId,
                            ArtifactRevision: clear.ArtifactRevision, ReasoningLevelId: null), cancellationToken));
                        return;
                    case "ClearReasoningLevel":
                        RefuseMalformed(command);
                        return;
                    case "SelectReasoningLevel" when parameter is HomeModelPickerReasoningLevelSelection choice:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.CommitReasoningLevel, ProviderId: choice.ProviderId, ModelId: choice.ModelId,
                            ArtifactRevision: choice.ArtifactRevision, ReasoningLevelId: choice.ReasoningLevelId), cancellationToken));
                        return;
                    case "SelectReasoningLevel":
                        RefuseMalformed(command);
                        return;
                    case "SelectFirstTimeContextPolicy" when parameter is string policy:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SelectFirstTimeContextPolicy, ContextPolicy: policy), cancellationToken));
                        return;
                    case "SelectFirstTimeContextPolicy":
                        RefuseMalformed(command);
                        return;
                    case "StepFirstTimeContextTokens" when TryDirection(parameter, out var direction):
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.StepFirstTimeContextTokens, StepDirection: direction), cancellationToken));
                        return;
                    case "StepFirstTimeContextTokens":
                        RefuseMalformed(command);
                        return;
                    case "SaveFirstTimeContextPolicy":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.SaveFirstTimeContextPolicy), cancellationToken));
                        return;
                    case "BeginContextPolicyEdit":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.BeginContextPolicyEdit), cancellationToken));
                        return;
                    case "CancelContextPolicyEdit":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.CancelContextPolicyEdit), cancellationToken));
                        return;
                    case "SaveRoute":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(HomeModelPickerAction.SaveRoute), cancellationToken));
                        return;
                    case "DiscardRoute":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(HomeModelPickerAction.DiscardRoute), cancellationToken));
                        return;
                    case "FinishAudit":
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(HomeModelPickerAction.FinishAudit), cancellationToken));
                        return;
                    case "PreviewResolution" when parameter is string capability:
                        await Dispatch(() => _controller.ExecuteAsync(new HomeModelPickerActionRequest(
                            HomeModelPickerAction.PreviewResolution, Capability: capability), cancellationToken));
                        return;
                    case "PreviewResolution":
                        RefuseMalformed(command);
                        return;
                    default:
                        _host.PublishSharedRefusal("UnknownCommand", $"Unknown model-picker command '{command}'.");
                        return;
                }
            }

            private void RefuseMalformed(string command)
                => _host.PublishSharedRefusal("MalformedCommand", $"The model-picker command '{command}' received a malformed parameter.");

            private static bool TryDirection(object? parameter, out int direction)
            {
                direction = 0;
                if (parameter is int value) { direction = value; return value is 1 or -1; }
                if (parameter is long wide && wide is >= int.MinValue and <= int.MaxValue) { direction = (int)wide; return direction is 1 or -1; }
                if (parameter is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                { direction = parsed; return parsed is 1 or -1; }
                return false;
            }

            private ValueTask Dispatch(Func<Task> action)
            {
                // Reserve the retained original task slot in the host ledger BEFORE the owning
                // action begins, so close joins a synchronous fault as reliably as an async one;
                // never swallow a fault as successful dispatch.
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var retained = Run(gate.Task, action);
                _host.Track(retained);
                gate.SetResult();
                return new(retained);

                static async Task Run(Task start, Func<Task> body)
                {
                    await start;
                    await body();
                }
            }
        }

        /// <summary>Read-only CUI projection over the durable Home notification service. It
        /// fences every completion against the panel generation/profile it was opened for, so a
        /// retired panel can never publish or mutate a replacement surface. Commands revalidate
        /// currentness BEFORE invoking the owning service, so a retired panel refuses without
        /// service mutation.</summary>
        private sealed class HavenNotificationsCuiBindings(UnifiedWorkspaceHost host, HavenNotificationService service,
            long generation, AuthenticatedResourceActor actor)
            : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
        {
            private readonly UnifiedWorkspaceHost _host = host;
            private readonly HavenNotificationService _service = service;
            private readonly long _generation = generation;
            private readonly AuthenticatedResourceActor _actor = actor;
            private readonly string? _profile = actor.ProfileId;
            private HavenNotificationRow[] _allRows = [];
            private HavenNotificationRow[] _rows = [];
            private bool _attentionOnly, _showSnoozed, _showDurations;
            private long _loadGeneration;
            private HavenNotificationRow[] _deferred = [];
            private Guid? _latest;
            private string _error = "";
            internal void RefreshAfterReminder(CancellationToken token)
            {
                if (IsCurrent()) _ = RetainBeforeOwner(LoadCoreAsync, token);
            }


            public event PropertyChangedEventHandler? PropertyChanged;

            private bool IsCurrent() => _host.IsPanelCurrent(_generation, _profile);

            /// <summary>Re-observe the ACTUAL full current Home actor/session/auth revision (never
            /// the startup-cached profile alone) and require it to still equal the panel's opened
            /// actor before an owning read/mutation proceeds. Distinguished outcomes keep
            /// cancellation/source faults apart from a changed actor.</summary>
            private async Task<ActorAdmissionStatus> ReobserveActorAsync(CancellationToken token)
                => await _host.ReobserveActorAsync(_actor, token);

            public bool TryGetValue(string path, out object? value)
            {
                var last = _deferred.FirstOrDefault(row => row.Id == _latest);
                var unreadCount = _allRows.Count(row => row.Unread);
                var attentionCount = _allRows.Count(row => row.RequiresAttention);
                value = path switch
                {
                    "Notifications" => _rows,
                    "Empty" => _rows.Length == 0,
                    "HasUnread" => unreadCount > 0,
                    "HasNotifications" => _allRows.Length > 0,
                    "UnreadLabel" => unreadCount == 0 ? "All caught up" : $"{unreadCount} unread",
                    "FilterIsAll" => !_attentionOnly && !_showSnoozed,
                    "HasSnoozed" => _deferred.Length != 0,
                    "FilterIsSnoozed" => _showSnoozed,
                    "SnoozedLabel" => $"Snoozed  {_deferred.Length}",
                    "HasReminder" => last is not null && !_showSnoozed,
                    "LastReminder" => last is null ? "" : $"Snoozed until {last.Time}",
                    "ReminderChevron" => _showDurations ? "icon:chevron-up" : "icon:chevron-down",
                    "ShowDurations" => _showDurations,
                    "HasSnoozeError" => _error.Length > 0,
                    "SnoozeError" => _error,
                    "FilterIsAttention" => _attentionOnly,
                    "AllFilterLabel" => $"All  {_allRows.Length}",
                    "AttentionFilterLabel" => $"Needs attention  {attentionCount}",
                    "EmptyTitle" => _attentionOnly ? "Nothing needs attention" : "No new notifications",
                    "EmptyDetail" => _attentionOnly
                        ? "No active notifications require action right now."
                        : "Approvals, task updates and alerts will appear here.",
                    _ => null
                };
                return value is not null;
            }

            private void ApplyFilter()
            {
                if (_deferred.Length == 0) _showSnoozed = false;
                _rows = _showSnoozed ? _deferred : _attentionOnly
                    ? _allRows.Where(row => row.RequiresAttention).ToArray()
                    : _allRows;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }

            public Task LoadAsync(CancellationToken token) => LoadCoreAsync(token);

            public Task LoadCoreAsync(CancellationToken token) => LoadCoreCoreAsync(token);

            private async Task LoadCoreCoreAsync(CancellationToken token)
            {
                // Current actor admission FIRST, before any owning service read.
                if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                var admission = await ReobserveActorAsync(token);
                if (admission != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(admission), admission == ActorAdmissionStatus.Cancelled
                        ? "The notifications read was cancelled."
                        : "The authenticated profile changed; reopen notifications.");
                    return;
                }
                // Re-check exact panel/generation/full actor AFTER the admission await and
                // immediately BEFORE acquisition; a replacement panel mounted during the await
                // must never be read or published onto.
                if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                var read = Interlocked.Increment(ref _loadGeneration);
                var snoozed = await _service.GetSnoozedAsync(token).ConfigureAwait(false);
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                var items = await _service.GetRecentAsync(50, includeDismissed: false, token).ConfigureAwait(false);
                // Marshal the visible row mutation and PropertyChanged publication to the UI
                // thread (real async service reads resume off-UI). Revalidate the ACTUAL actor
                // (not merely the cached profile) immediately before publication so a retired
                // or actor-switched panel never publishes onto a replacement surface.
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!IsCurrent()) return;
                    if (read != Volatile.Read(ref _loadGeneration)) return;
                    HavenNotificationRow Row(global::Haven.Core.HavenNotification item, bool pending)
                    {
                        var timestamp = pending && item.SnoozedUntilMs is { } deadline
                            ? DateTimeOffset.FromUnixTimeMilliseconds(deadline) : item.CreatedAt;
                        var time = timestamp.LocalDateTime.ToString(timestamp.LocalDateTime.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture);
                        var source = item.SourceName switch
                        {
                            "task-coordination" => "Agent",
                            "chat" => "Chat",
                            _ => string.IsNullOrWhiteSpace(item.SourceName) ? "9to1" : item.SourceName.Trim()
                        };
                        var title = item.Title switch
                        {
                            "Canonical task completed after original runtime settlement" => "Task completed",
                            "Completed" when source == "Chat" => "Response ready",
                            _ => item.Title
                        };
                        var urgent = item.Priority is HavenNotificationPriority.Error or HavenNotificationPriority.AttentionRequired;
                        var message = item.Message == item.Title ? "" : item.Message;
                        return new(item.Id, title, message, time, $"{source} · {(pending ? "Until " : "")}{time}",
                            !item.IsRead && !pending, item.RequiresAttention, urgent, pending, item.UpdatedAt, _service.CanSnooze);
                    }
                    _allRows = items.Where(item => !item.IsDismissed).Select(item => Row(item, false)).ToArray();
                    _deferred = snoozed.Where(item => !IsMemberRow(item.Id)).Select(item => Row(item, true)).ToArray();
                    ApplyFilter();
                }).GetTask().ConfigureAwait(false);
            }

            public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
            {
                switch (command)
                {
                    case "9to1.Haven.ClosePanel":
                        if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                        _host.HideSharedPanel();
                        return;
                    case "9to1.Haven.FilterAll":
                        if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                        _showSnoozed = false;
                        _attentionOnly = false;
                        ApplyFilter();
                        return;
                    case "9to1.Haven.FilterAttention":
                        if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                        _showSnoozed = false;
                        _attentionOnly = true;
                        ApplyFilter();
                        return;
                    case "9to1.Haven.FilterSnoozed" when IsCurrent():
                        _attentionOnly = false;
                        _showSnoozed = true;
                        ApplyFilter();
                        return;
                    case "9to1.Haven.Snooze" when parameter is HavenNotificationRow selected && !selected.Snoozed && _rows.Contains(selected):
                        await RetainBeforeOwner(ct => SnoozeCoreAsync(selected, 60, ct), token);
                        return;
                    case "9to1.Haven.Restore" when parameter is HavenNotificationRow pending && pending.Snoozed && _rows.Contains(pending):
                        await RetainBeforeOwner(ct => SnoozeCoreAsync(pending, 0, ct), token);
                        return;
                    case "9to1.Haven.Durations" when IsCurrent():
                        _showDurations = !_showDurations;
                        ApplyFilter();
                        return;
                    case "9to1.Haven.AdjustSnooze" when parameter is string minutes &&
                        int.TryParse(minutes, out var delay) && delay is 0 or 15 or 30 or 60 or 120 &&
                        _deferred.FirstOrDefault(item => item.Id == _latest) is { } last:
                        await RetainBeforeOwner(ct => SnoozeCoreAsync(last, delay, ct), token);
                        return;
                    case "9to1.Haven.MarkAllRead":
                        await RetainBeforeOwner(MarkAllReadCoreAsync, token);
                        return;
                    case "9to1.Haven.OpenNotificationSettings":
                        if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                        token.ThrowIfCancellationRequested();
                        if (_host._chrome?.State.SelectedTabId is { } tab && _host._workspace is { } workspace &&
                            workspace.QueueNavigation(new BrowseNavigationIntent(tab,
                                AppContentAddress.Parse("browse://home/settings/settings-notifications"), OpenInNewTab: true),
                                _host._sharedPanelLoader?.WhenActionsIdleAsync() ?? Task.CompletedTask))
                            _host.HideSharedPanel();
                        else Refuse("OpenSettings", "Couldn’t open notification settings. Try again.");
                        return;
                    case "9to1.Haven.MarkRead" when TryNotificationId(parameter, out var readId):
                        await RetainBeforeOwner(ct => MarkReadCoreAsync(readId, true, ct), token);
                        return;
                    case "9to1.Haven.MarkRead":
                        Refuse("MalformedCommand", "The notifications mark-read command received a malformed identifier.");
                        return;
                    case "9to1.Haven.Dismiss" when TryNotificationId(parameter, out var dismissId):
                        await RetainBeforeOwner(ct => DismissCoreAsync(dismissId, ct), token);
                        return;
                    case "9to1.Haven.Dismiss":
                        Refuse("MalformedCommand", "The notifications dismiss command received a malformed identifier.");
                        return;
                    default:
                        Refuse("UnknownCommand", $"Unknown notifications command '{command}'.");
                        return;
                }
            }

            private void Refuse(string code, string message) => _host.PublishSharedRefusal(code, message);

            /// <summary>Reserves the retained original-task slot in the host ledger BEFORE the
            /// owning action begins, so a synchronous completion or reentrant close cannot acquire
            /// service work outside the reserved ledger. Mirrors the model-picker dispatcher's
            /// admission gate; faults/refusals are retained, never swallowed as success.</summary>
            private ValueTask RetainBeforeOwner(Func<CancellationToken, Task> produce, CancellationToken token)
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var retained = Run(gate.Task, produce, token);
                _host.Track(retained);
                gate.SetResult();
                return new(retained);

                static async Task Run(Task start, Func<CancellationToken, Task> body, CancellationToken ct)
                {
                    await start;
                    await body(ct);
                }
            }

            private async Task SnoozeCoreAsync(HavenNotificationRow item, int minutes, CancellationToken token)
            {
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current || !IsCurrent()) return;
                if (!(item.Snoozed ? _deferred : _allRows).Any(row => ReferenceEquals(item, row))) return;
                _error = "";
                try
                {
                    var updated = await _service.SetSnoozeAsync(item.Id, item.Revision, minutes, token);
                    if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current || !IsCurrent()) return;
                    _latest = updated?.SnoozedUntilMs is null ? null : updated.Id;
                    _showDurations = false;
                    if (updated is null) _error = "That notification has changed. Try again.";
                    await LoadCoreAsync(token);
                    _host.RefreshNotificationsUnread();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!IsCurrent()) return;
                    _error = "Couldn’t confirm the reminder. Reopen notifications to check.";
                    ApplyFilter();
                }
            }

            private async Task MarkReadCoreAsync(Guid id, bool read, CancellationToken token)
            {
                // Admission + exact currentness BEFORE any service/actor callback.
                if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                var before = await ReobserveActorAsync(token);
                if (before != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(before), before == ActorAdmissionStatus.Cancelled
                        ? "The notifications mark-read was cancelled."
                        : "The authenticated profile changed; reopen notifications.");
                    return;
                }
                // Validate the requested identifier against the current authorized row membership.
                if (!IsMemberRow(id)) { Refuse("MalformedCommand", "The notification is not in the current authorized list."); return; }
                // Re-check exact panel/generation/full actor AFTER the admission await and
                // immediately BEFORE acquisition; a panel retired (A→B) or actor switched during
                // the await must never allow A's stale mutation to proceed.
                var again = await ReobserveActorAsync(token);
                if (!IsCurrent() || again != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(again), again == ActorAdmissionStatus.Cancelled
                        ? "The notifications mark-read was cancelled."
                        : "This notifications panel is no longer current.");
                    return;
                }
                await _service.MarkReadAsync(id, read, token).ConfigureAwait(false);
                // Revalidate AFTER async acquisition and immediately before publication. If the
                // panel/actor retired AFTER the committed mutation, preserve the genuine committed
                // result and do not publish onto a replacement surface; never pretend the late
                // retirement rolled the commit back.
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                await LoadCoreAsync(token).ConfigureAwait(false);
                _host.RefreshNotificationsUnread();
            }

            private async Task DismissCoreAsync(Guid id, CancellationToken token)
            {
                if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                var before = await ReobserveActorAsync(token);
                if (before != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(before), before == ActorAdmissionStatus.Cancelled
                        ? "The notifications dismiss was cancelled."
                        : "The authenticated profile changed; reopen notifications.");
                    return;
                }
                if (!IsMemberRow(id)) { Refuse("MalformedCommand", "The notification is not in the current authorized list."); return; }
                // Re-check exact panel/generation/full actor AFTER the admission await and
                // immediately BEFORE acquisition (same fence as mark-read).
                var again = await ReobserveActorAsync(token);
                if (!IsCurrent() || again != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(again), again == ActorAdmissionStatus.Cancelled
                        ? "The notifications dismiss was cancelled."
                        : "This notifications panel is no longer current.");
                    return;
                }
                await _service.DismissAsync(id, token).ConfigureAwait(false);
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                await LoadCoreAsync(token).ConfigureAwait(false);
                _host.RefreshNotificationsUnread();
            }

            private async Task MarkAllReadCoreAsync(CancellationToken token)
            {
                if (!IsCurrent()) { Refuse("StalePanel", "This notifications panel is no longer current."); return; }
                var before = await ReobserveActorAsync(token);
                if (before != ActorAdmissionStatus.Current)
                {
                    Refuse(UnifiedWorkspaceHost.ActorAdmissionCode(before), before == ActorAdmissionStatus.Cancelled
                        ? "The notifications mark-all-read was cancelled."
                        : "The authenticated profile changed; reopen notifications.");
                    return;
                }
                var unreadIds = _allRows.Where(row => row.Unread).Select(row => row.Id).ToArray();
                foreach (var id in unreadIds)
                {
                    if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                    await _service.MarkReadAsync(id, true, token).ConfigureAwait(false);
                }
                if (!IsCurrent() || await ReobserveActorAsync(token) != ActorAdmissionStatus.Current) return;
                await LoadCoreAsync(token).ConfigureAwait(false);
                _host.RefreshNotificationsUnread();
            }

            private bool IsMemberRow(Guid id) => Array.Exists(_allRows, row => row.Id == id);

            private static bool TryNotificationId(object? parameter, out Guid id)
            {
                if (parameter is Guid guid) { id = guid; return true; }
                if (parameter is string text && Guid.TryParse(text, out var parsed)) { id = parsed; return true; }
                id = default;
                return false;
            }
        }

        private sealed record HavenNotificationRow(Guid Id, string Title, string Message, string Time, string Meta, bool Unread, bool RequiresAttention,
            bool Urgent, bool Snoozed, DateTimeOffset Revision, bool SupportsSnooze)
            : ICuiBindingContext
        {
            public bool TryGetValue(string path, out object? value)
            {
                value = path switch
                {
                    "Id" => Id,
                    "Title" => Title,
                    "Message" => Message,
                    "HasMessage" => !string.IsNullOrWhiteSpace(Message),
                    "Time" => Time,
                    "Meta" => Meta,
                    "Unread" => Unread,
                    "UnreadNormal" => Unread && !Urgent,
                    "UnreadUrgent" => Unread && Urgent,
                    "Snoozed" => Snoozed,
                    "CanDismiss" => !Snoozed,
                    "CanSnooze" => !Snoozed && SupportsSnooze,
                    "Ticket" => this,
                    "RequiresAttention" => RequiresAttention,
                    _ => null
                };
                return value is not null;
            }
        }

        /// <summary>V7 unified error presentation. A consequential model-picker failure is published
        /// through the SAME shared notification owner that feeds the notification centre, so recovery
        /// is reachable after the panel moves or closes. The shared service applies its own redaction,
        /// per-source rate limit and retained upsert; the deterministic identity makes repeated
        /// identical failures update one record instead of piling up.</summary>
        internal sealed class ModelPickerFailureSink(HavenNotificationService service, Func<Guid?> currentTab)
            : IHomeModelPickerFailureSink
        {
            public async Task PublishAsync(HomeModelPickerFailureNotification failure,
                CancellationToken cancellationToken = default)
            {
                ArgumentNullException.ThrowIfNull(failure);
                cancellationToken.ThrowIfCancellationRequested();
                var tab = currentTab();
                var target = new HavenNavigationTarget(TabId: tab);
                var actions = tab is null
                    ? Array.Empty<HavenNotificationAction>()
                    : [new HavenNotificationAction("navigation.open-model-picker", "Open model picker", target)];
                var now = DateTimeOffset.UtcNow;
                await service.PublishAsync(new Haven.Core.HavenNotification(
                    RetainedIdentity(failure.CoalescingKey),
                    Haven.Core.HavenNotificationKind.Failure,
                    failure.Recoverable ? Haven.Core.HavenNotificationPriority.Warning : Haven.Core.HavenNotificationPriority.AttentionRequired,
                    HomeModelPickerFailureBridge.SourceId, "Model picker", failure.Title, failure.Message,
                    IsLive: false, IsRead: false, IsDismissed: false, RequiresAttention: !failure.Recoverable,
                    failure.CoalescingKey, target, actions, now, now), cancellationToken).ConfigureAwait(false);
            }

            /// <summary>A deterministic retained identity from the stable coalescing key, so the
            /// repository upserts one notification per identical failure. A process-randomised string
            /// hash is deliberately not used because it would defeat dedup after a restart.</summary>
            private static Guid RetainedIdentity(string coalescingKey)
            {
                Span<byte> hash = stackalloc byte[32];
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(coalescingKey), hash);
                return new Guid(hash[..16]);
            }
        }
    }
}
#endif
