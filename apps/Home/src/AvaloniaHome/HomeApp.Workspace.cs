using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.HavenUI.Tokens;
using System.Text.Json.Nodes;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using HomePermissionRequest = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest;

namespace AvaloniaHome;

internal sealed partial class HomeApp
{
    private ListBox _workspaceTiles = new();
    private ListBox _workspaceRequests = new();
    private AuthenticatedResourceActor? _workspaceActor;
    private Window? _workspaceWindow;
    private NativeHomeThemePreferences? _homeTheme;
    private NativeHomeThemeCreator? _homeThemeCreator;
    private NativeHomeAccentEditor? _homeAccentEditor;
    private Task? _homeAppearanceClose;
    private bool _homeAppearanceClosing;
    private string? _homeAppearanceStatus;
    private bool _homeAppearanceProjectionUnavailable;
    private HomeThemeOperationResult? _lastConfirmedAppearanceWrite;
    private readonly List<NativeHomeThemePreferences.SettingsWriteOutcome> _homeAppearanceWriteObservations = [];
    private bool _workspaceBusy;
    private bool _workspaceInitialized;
    private IReadOnlyList<HomePermissionRequest> _displayedRequests = [];
    private readonly List<Button> _workspaceReviewButtons = [];

    private static readonly string[] LayoutActions =
    [
        "EnableAIGeneratedTiles", "DisableAIGeneratedTiles", "EnableAIReorder", "DisableAIReorder",
        "UndoAiDashboardLayout", "ResetDashboardLayout", "AddDashboardTile", "RemoveSelectedDashboardTile",
        "MoveSelectedDashboardTileUp", "MoveSelectedDashboardTileDown", "PinSelectedDashboardTile",
        "UnpinSelectedDashboardTile", "LockSelectedDashboardTile", "UnlockSelectedDashboardTile",
        "HideSelectedDashboardTile", "ShowSelectedDashboardTile", "RefreshSelectedDashboardTile",
        "ResizeSelectedDashboardTileSmall", "ResizeSelectedDashboardTileMedium",
        "ResizeSelectedDashboardTileLarge", "ResizeSelectedDashboardTileWide"
    ];

    private async Task InitializeWorkspaceAsync()
    {
        var actor = await _nativeComposition.Profiles.GetCurrentAsync(CancellationToken.None).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The current operating-system Home profile is unavailable.");
        var store = new HomeOwnedDashboardStateStore(_coreStateStore, _nativeComposition.Profiles, actor);
        var layouts = new HomeDashboardLayoutService(new HomeCoreDashboardLayoutStore(store),
            new CoreTileRegistry(_homeCore));
        var activity = new HomePermissionActivitySource(_nativeComposition.Permissions, _nativeComposition.Profiles, actor);
        InitializeOriginalLibrary(actor);
        _controller = new HomeCuiController(_dashboard, layoutService: layouts, libraryService: _homeLibrary,
            eventsService: new HomeEventsService([activity], activity), featureNavigation: _featureNavigation);
        _workspaceActor = actor;
        await InitializeHomeAppearanceAsync(actor).ConfigureAwait(false);
        foreach (var route in new[] { HomeRoute.Dashboard, HomeRoute.Events, HomeRoute.Settings, HomeRoute.Permissions, HomeRoute.Library })
        {
            var registered = _featureNavigation.Register(new OwnedRoute(this, HomeRouteIds.For(route)));
            if (!registered.Succeeded) throw new InvalidOperationException(registered.Message);
        }
        await _controller.RefreshLayoutAsync().ConfigureAwait(false);
        foreach (var tile in _controller.Surface.Layout!.Tiles.Where(tile => tile.Visibility == HomeTileVisibility.Visible))
            await _controller.RefreshTileAsync(tile.TileInstanceId).ConfigureAwait(false);
        _workspaceInitialized = true;
    }

    private async Task InitializeHomeAppearanceAsync(AuthenticatedResourceActor actor)
    {
        // Only the SAME trusted producer's captured binding selects a write path. The startup
        // reader remains intact when a default candidate has not supplied genuine path custody.
        var binding = _nativeComposition.Services.GetService(typeof(HomeNativePreferenceBinding)) as HomeNativePreferenceBinding;
        if (binding is null || !binding.CanWrite)
        {
            _homeAppearanceStatus = binding?.Diagnostic ?? "Appearance changes require the installed Home settings owner. Your saved appearance is preserved.";
            return;
        }
        HomeThemePreference Project(JsonObject document, HomeThemeScope scope) =>
            HomeNativePreferenceFile.ProjectLegacyTheme(document, scope, (name, appearance) =>
            {
                var colour = AccentColourCatalog.Parse(name)
                    ?? throw new InvalidDataException("The saved native accent is unsupported and was preserved.");
                return "#" + AccentColourCatalog.Resolve(colour, (HavenUiAppearance)appearance).Primary[^6..];
            });
        _homeTheme = new NativeHomeThemePreferences(binding.Path,
            new HomeThemeScope(HomeDataScope.DeviceLocal, actor.ProfileId), Project,
            async token =>
            {
                if (!HomeAppearanceServicesCurrent()) return false;
                var current = await _nativeComposition.Profiles.GetCurrentAsync(token).ConfigureAwait(false);
                return current == actor && HomeAppearanceServicesCurrent();
            },
            action => Dispatcher.UIThread.Post(action));
        await _homeTheme.RefreshAsync().ConfigureAwait(false);
        _homeTheme.Changed += OnHomeAppearanceChanged;
    }

    private bool HomeAppearanceServicesCurrent() => !_homeAppearanceClosing &&
        _nativeComposition.OriginalCloseTask is null && _nativeComposition.OriginalProcessRetirementRequestTask is null &&
        _nativeComposition.OriginalStartTask is { IsCompletedSuccessfully: true } &&
        new[] { "home.core", "home.state", "permissions.trust" }.All(id =>
            _nativeComposition.Runtime.Current.Services.Any(service => service.ServiceId == id &&
                new HomeServiceRequirement(id, 1).Accepts(service.ContractVersion) && service.IsAvailable && service.State == HomeServiceLifecycleState.Ready));

    private void OnHomeAppearanceChanged(object? sender, EventArgs args) => _ = RunOriginalNativeWork(() =>
    {
        if (_homeAppearanceClosing || _homeAppearanceProjectionUnavailable || _originalLifetime.OriginalShutdown is not null)
            return Task.CompletedTask;
        try
        {
            ApplyHomeAppearanceToHost(); ApplyWorkspaceBindings(); _loader?.RefreshBindings();
            return Task.CompletedTask;
        }
        catch (Exception cause)
        {
            // This independent Changed notification is admitted original host work, never an
            // untracked dispatcher callback and never another attempt at the saved write.
            _homeAppearanceProjectionUnavailable = true;
            var saved = _lastConfirmedAppearanceWrite?.Value?.Preference;
            var sameSavedObservation = saved is not null && _homeTheme is { } source &&
                saved.Revision == source.Current.Revision && saved.ThemeName == source.Current.Name &&
                source.Current.ScopeId == "device:" + saved.Scope.OwnerId;
            _homeAppearanceStatus = sameSavedObservation
                ? NativeHomeThemePreferences.SettingsWriteOutcome.SavedObservationDiagnostic
                : "Appearance could not be displayed. Reopen Home to refresh the current profile or view.";
            var failures = new List<Exception> { cause };
            try { _controller.Surface.SetNavigationStatus(_homeAppearanceStatus); } catch (Exception error) { failures.Add(error); }
            try { ApplyWorkspaceBindings(); } catch (Exception error) { failures.Add(error); }
            try { _loader?.RefreshBindings(); } catch (Exception error) { failures.Add(error); }
            // Preserve a synchronous presentation fault as a faulted callback Task, including
            // a raw OCE. The existing host lifetime joins this exact callback before Core close.
            return Task.FromException(failures.Count == 1 ? cause :
                new AggregateException("Original Home appearance notification and presentation failures.", failures));
        }
    });

    private void ApplyHomeAppearanceToHost()
    {
        if (_homeTheme is not { } source) return;
        var resolved = source.Context.Current;
        CuiThemeScopeApplier.ApplyGlobalTheme(resolved.Theme.BaseTheme, "Home", resolved.Accessibility,
            appearanceOverride: resolved.Appearance, accentPreference: resolved.EffectiveAccent,
            customTheme: resolved.Theme.CustomTheme);
    }

    private Task PrepareOriginalHomeAppearanceClose()
    {
        if (_homeAppearanceClose is not null) return _homeAppearanceClose;
        _homeAppearanceClosing = true;
        if (_homeTheme is { } source) source.Changed -= OnHomeAppearanceChanged;
        var closeSource = _homeTheme?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var closeEditor = _homeThemeCreator?.CloseAndDrainAsync() ?? Task.CompletedTask;
        var closeAccent = _homeAccentEditor?.CloseAndDrainAsync() ?? Task.CompletedTask;
        return _homeAppearanceClose = Task.WhenAll(closeSource, closeEditor, closeAccent);
    }

    private Task RunHomeAppearanceActionAsync(object? target)
    {
        var write = _homeTheme?.CreateSettingsWriteOutcome();
        return RunWorkspaceActionAsync(() => ApplyHomeAppearanceAsync(target, write), write);
    }

    private async Task ApplyHomeAppearanceAsync(object? target, NativeHomeThemePreferences.SettingsWriteOutcome? write)
    {
        if (_homeTheme is null || write is null || _homeAppearanceClosing || _homeAppearanceProjectionUnavailable)
        { _homeAppearanceStatus ??= "Appearance changes are unavailable. Your saved settings have been preserved."; return; }
        var result = await write.ApplyAsync(target);
        if (result.Succeeded) _lastConfirmedAppearanceWrite = result;
        _homeAppearanceStatus = result.Succeeded
            ? (_homeAppearanceProjectionUnavailable ? NativeHomeThemePreferences.SettingsWriteOutcome.SavedObservationDiagnostic : "Appearance saved.")
            : result.Diagnostic ?? (result.Code == "SettingsRetired" ? "Appearance closed." : "Appearance changed. Refresh before choosing again.");
    }

    private async Task RefreshHomeAppearanceAsync()
    {
        if (_homeTheme is not { } source || _homeAppearanceClosing) return;
        NativeHomeThemePreferences.ReloadDisplayDraft(_viewModel);
        await source.RefreshAsync(); _homeAppearanceStatus = null;
    }

    private async Task RequireWorkspaceActorAsync()
    {
        if (_workspaceActor is null || await _nativeComposition.Profiles.GetCurrentAsync(CancellationToken.None)
                .ConfigureAwait(false) != _workspaceActor)
            throw new UnauthorizedAccessException("The original Home profile changed. Reopen Home.");
    }

    private void RegisterWorkspaceActions()
    {
        foreach (var command in new[] { "NavigateDashboard", "NavigateHome", "NavigateEvents", "NavigateSettings", "NavigatePermissions" })
            RegisterWorkspaceAction(command, () => DispatchWorkspaceAsync(command));
        foreach (var command in LayoutActions)
            RegisterWorkspaceAction(command, () => DispatchWorkspaceAsync(command));
        RegisterOriginalLibraryActions();
        RegisterWorkspaceAction("RefreshHomePermissions", RefreshWorkspacePermissionsAsync);
        RegisterWorkspaceAction("RefreshHomeAppearance", RefreshHomeAppearanceAsync);
        _viewModel.PropertyChanged += NativeHomeThemePreferences.UpdateDisplayReadout;
        _viewModel.On("HomeCreateTheme", _ => _homeThemeCreator?.Open());
        _viewModel.On("ApplyHomeAppearance", parameter => _ = RunOriginalNativeWork(() =>
            RunHomeAppearanceActionAsync(NativeHomeThemePreferences.CaptureDisplayDraft(parameter, _viewModel))));
        RegisterWorkspaceAction("RefreshHomeWorkspace", RefreshWorkspaceAsync);
        RegisterWorkspaceAction("RefreshEvents", RefreshWorkspaceEventsAsync);
        RegisterWorkspaceAction("OpenEventObject", OpenWorkspaceEventAsync);
        _viewModel.On("SelectEventObject", parameter => _ = RunOriginalNativeWork(() => RunWorkspaceActionAsync(() =>
        {
            if (parameter is string eventId && _controller.Surface.SelectEventObject(eventId, 0))
                _controller.Surface.SetNavigationStatus("Selected activity: " + _controller.Surface.EventItems.Single(item => item.EventId == eventId).Summary);
            else
            {
                if (_controller.Surface.EventsPage is { } current) _controller.Surface.ApplyEventsPage(current);
                _controller.Surface.SetNavigationStatus("This activity has no available linked object.");
            }
            return Task.CompletedTask;
        })));
        // Approval is native owning-window intent, not a Home CUI/AI action capability.
        _viewModel.SetActionAvailability("AcceptHomePermission", false);
        _viewModel.SetActionAvailability("DeclineHomePermission", false);
    }

    private void RegisterWorkspaceAction(string command, Func<Task> callback)
    {
        _viewModel.On(command, _ => _ = RunOriginalNativeWork(() => RunWorkspaceActionAsync(callback)));
        _viewModel.SetActionAvailability(command, _workspaceInitialized);
    }

    private async Task RunWorkspaceActionAsync(Func<Task> callback,
        NativeHomeThemePreferences.SettingsWriteOutcome? appearanceWrite = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_workspaceBusy)
        {
            _controller.Surface.SetNavigationStatus("A Home operation is still running. Wait for its result.");
            ApplyWorkspaceBindings();
            _loader?.RefreshBindings();
            return;
        }
        _workspaceBusy = true;
        var failures = new List<Exception>();
        try
        {
            ApplyWorkspaceBindings();
            await RequireWorkspaceActorAsync();
            await callback();
            if (appearanceWrite?.ConfirmedWrite is not null)
            {
                await appearanceWrite.ObserveAfterWriteAsync(RequireWorkspaceActorAsync);
                if (appearanceWrite.PostCommitObservations.Count != 0) RetireAppearanceProjection();
            }
            else await RequireWorkspaceActorAsync();
        }
        catch (Exception cause)
        {
            if (appearanceWrite?.RetainPostCommitFailure(null, cause) == true) RetireAppearanceProjection();
            else
            {
                failures.Add(cause);
                try { _controller.Surface.SetNavigationStatus($"Home operation failed: {cause.Message}"); }
                catch (Exception projection) { failures.Add(projection); }
            }
        }
        finally
        {
            _workspaceBusy = false;
            if (appearanceWrite?.ConfirmedWrite is not null)
            {
                await appearanceWrite.ObserveAfterWriteAsync(() => { ApplyWorkspaceBindings(); return Task.CompletedTask; });
                await appearanceWrite.ObserveAfterWriteAsync(() => { _loader?.RefreshBindings(); return Task.CompletedTask; });
                if (appearanceWrite.PostCommitObservations.Count != 0)
                {
                    RetireAppearanceProjection();
                    // Best-effort scoped redaction/diagnostic only. This never repeats Set/CAS.
                    await appearanceWrite.ObserveAfterWriteAsync(() =>
                    {
                        _controller.Surface.SetNavigationStatus(_homeAppearanceStatus!);
                        ApplyWorkspaceBindings(); _loader?.RefreshBindings(); return Task.CompletedTask;
                    });
                    // The existing native-host lifetime joins this action before Core close,
                    // which retains these SAME failures independently of the saved-write result.
                    _homeAppearanceWriteObservations.Add(appearanceWrite);
                }
            }
            else
            {
                try { ApplyWorkspaceBindings(); } catch (Exception projection) { failures.Add(projection); }
                try { _loader?.RefreshBindings(); } catch (Exception projection) { failures.Add(projection); }
            }
        }
        if (failures.Count == 1)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1)
            throw new AggregateException("Original Home operation and presentation failures.", failures);
    }

    private void RetireAppearanceProjection()
    {
        _homeAppearanceProjectionUnavailable = true;
        _homeAppearanceStatus = NativeHomeThemePreferences.SettingsWriteOutcome.SavedObservationDiagnostic;
    }

    private async Task DispatchWorkspaceAsync(string command)
    {
        // This owning callback preserves source failures; the generic status-only dispatcher
        // catches them, so it is not used for our persisted Home layout operations.
        var route = command switch
        {
            "NavigateDashboard" or "NavigateHome" => HomeRoute.Dashboard,
            "NavigateSettings" => HomeRoute.Settings,
            "NavigateEvents" => HomeRoute.Events,
            "NavigatePermissions" => HomeRoute.Permissions,
            "NavigateLibrary" => HomeRoute.Library,
            _ => (HomeRoute?)null
        };
        if (route.HasValue)
        {
            var navigation = await _controller.NavigateFeatureAsync(route.Value);
            _controller.Surface.SetNavigationStatus($"{navigation.Code}: {navigation.Message}");
            if (_controller.Navigation.Current == HomeRoute.Permissions) await RefreshWorkspacePermissionsAsync();
            if (_controller.Navigation.Current == HomeRoute.Events) await RefreshWorkspaceEventsAsync();
            if (_controller.Navigation.Current == HomeRoute.Library) await RefreshOriginalLibraryAsync();
            return;
        }
        var layout = _controller.Surface.Layout ?? (await _controller.RefreshLayoutAsync()).Layout;
        HomeLayoutResult changed;
        if (command is "EnableAIGeneratedTiles" or "DisableAIGeneratedTiles" or "EnableAIReorder" or "DisableAIReorder")
        {
            var generated = command.EndsWith("AIGeneratedTiles", StringComparison.Ordinal)
                ? command.StartsWith("Enable", StringComparison.Ordinal) : layout.AllowAiGeneratedTiles;
            var reorder = command.EndsWith("AIReorder", StringComparison.Ordinal)
                ? command.StartsWith("Enable", StringComparison.Ordinal) : layout.AllowAiReorder;
            changed = await _controller.SetAiLayoutControlsAsync(layout.Revision, generated, reorder);
        }
        else if (command == "AddDashboardTile")
        {
            var provider = _controller.ListTileProviders().FirstOrDefault(item => item.CanInstantiateManually)
                ?? throw new InvalidOperationException("No original Home tile provider is available.");
            changed = await _controller.AddTileAsync(layout.Revision, provider.ProviderId, "tile:" + Guid.NewGuid().ToString("N"));
            if (changed.Succeeded && changed.Layout.Tiles.Count > 0)
                _controller.Surface.SelectDashboardTile(changed.Layout.Tiles[^1].TileInstanceId);
        }
        else if (command is "ResetDashboardLayout" or "UndoAiDashboardLayout")
            changed = command == "ResetDashboardLayout"
                ? await _controller.ResetLayoutAsync(layout.Revision) : await _controller.UndoAiLayoutAsync(layout.Revision);
        else
        {
            if (_controller.Surface.SelectedDashboardTileId is not { } tile)
            {
                _controller.Surface.SetNavigationStatus("TileNotSelected: Select a dashboard tile first.");
                return;
            }
            if (command == "RefreshSelectedDashboardTile")
            {
                var content = await _controller.RefreshTileAsync(tile);
                _controller.Surface.SetNavigationStatus($"{content.State}: {content.Summary}");
                return;
            }
            changed = command switch
            {
                "RemoveSelectedDashboardTile" => await _controller.RemoveTileAsync(layout.Revision, tile),
                "PinSelectedDashboardTile" => await _controller.SetTilePinnedAsync(layout.Revision, tile, true),
                "UnpinSelectedDashboardTile" => await _controller.SetTilePinnedAsync(layout.Revision, tile, false),
                "LockSelectedDashboardTile" => await _controller.SetTileLockedAsync(layout.Revision, tile, true),
                "UnlockSelectedDashboardTile" => await _controller.SetTileLockedAsync(layout.Revision, tile, false),
                "HideSelectedDashboardTile" => await _controller.SetTileVisibilityAsync(layout.Revision, tile, HomeTileVisibility.Hidden),
                "ShowSelectedDashboardTile" => await _controller.SetTileVisibilityAsync(layout.Revision, tile, HomeTileVisibility.Visible),
                "MoveSelectedDashboardTileUp" => await _controller.MoveTileAsync(layout.Revision, tile, -1),
                "MoveSelectedDashboardTileDown" => await _controller.MoveTileAsync(layout.Revision, tile, 1),
                "ResizeSelectedDashboardTileSmall" => await _controller.ResizeTileAsync(layout.Revision, tile, HomeTileSize.Small),
                "ResizeSelectedDashboardTileMedium" => await _controller.ResizeTileAsync(layout.Revision, tile, HomeTileSize.Medium),
                "ResizeSelectedDashboardTileLarge" => await _controller.ResizeTileAsync(layout.Revision, tile, HomeTileSize.Large),
                "ResizeSelectedDashboardTileWide" => await _controller.ResizeTileAsync(layout.Revision, tile, HomeTileSize.Wide),
                _ => throw new InvalidOperationException("The owning Home layout action is unknown.")
            };
        }
        _controller.Surface.SetNavigationStatus($"{changed.Code}: {changed.Message}");
        if (_controller.Surface.SelectedDashboardTileId is { } selected &&
            changed.Layout.Tiles.Any(tile => tile.TileInstanceId == selected))
            await _controller.RefreshTileAsync(selected);
    }

    private async Task RefreshWorkspaceAsync()
    {
        await _controller.RefreshLayoutAsync();
        foreach (var tile in _controller.Surface.Layout!.Tiles.Where(tile => tile.Visibility == HomeTileVisibility.Visible))
            await _controller.RefreshTileAsync(tile.TileInstanceId);
        await RefreshWorkspaceEventsAsync();
        if (_controller.Navigation.Current == HomeRoute.Permissions) await RefreshWorkspacePermissionsAsync();
    }

    private async Task RefreshWorkspaceEventsAsync()
    {
        var selected = _controller.Surface.SelectedEventObject;
        await _controller.RefreshEventsAsync(new HomeEventsQuery(Limit: 200));
        if (selected is not null) _controller.Surface.SelectEventObject(selected.EventId, selected.ObjectIndex);
    }

    private async Task OpenWorkspaceEventAsync()
    {
        if (_controller.Surface.SelectedEventObject is not { } selected)
        {
            _controller.Surface.SetNavigationStatus("Select an activity item first.");
            return;
        }
        var opened = await _controller.OpenEventObjectAsync(selected.EventId, selected.ObjectIndex,
            new HomeFeatureDeepLinkRouter(_featureNavigation));
        _controller.Surface.SetNavigationStatus($"{opened.Code}: {opened.Message}");
        if (opened.Succeeded && _controller.Navigation.Current == HomeRoute.Permissions)
            await RefreshWorkspacePermissionsAsync();
    }

    private async Task RefreshWorkspacePermissionsAsync()
    {
        await RequireWorkspaceActorAsync();
        var snapshot = await _nativeComposition.Permissions.GetSnapshotAsync(cancellationToken: CancellationToken.None);
        await RequireWorkspaceActorAsync();
        // Only requests already bound by the real resource broker to this original local actor.
        // An account claim, public caller ID or another profile never lends approval authority.
        _displayedRequests = snapshot.PendingRequests.Where(request =>
            request.Impact.ResourceBinding?.OriginalActor == _workspaceActor).ToArray();
        _workspaceRequests.ItemsSource = _displayedRequests;
        var selectedId = _controller.Navigation.State(HomeRoute.Permissions).SelectedObjectId;
        if (selectedId is not null)
            _workspaceRequests.SelectedItem = _displayedRequests.FirstOrDefault(request => request.RequestId == selectedId);
        _viewModel.Set("HomePermissionSummary", $"{_displayedRequests.Count} requests for this device profile. " +
            "Select a request to review its exact action and affected objects.");
        UpdateSelectedPermissionDetails();
        if (selectedId is not null && _workspaceRequests.SelectedItem is null)
        {
            var historical = await _nativeComposition.Permissions.ReadRequestObservationAsync(selectedId);
            await RequireWorkspaceActorAsync();
            if (historical is not null && _workspaceActor is not null &&
                historical.Impact.ResourceBinding?.OriginalActor == _workspaceActor)
                _viewModel.Set("SelectedHomePermission", $"{historical.Caller.DisplayName}\n" +
                    $"{historical.Scope.TargetAppId}: {historical.Scope.ActionName}\n{historical.State}: {historical.ResultMessage}\n" +
                    "This activity is historical. It does not grant permission to run the action again.");
        }
    }

    private void RegisterWorkspaceControls(CuiControlLoader loader, Window window)
    {
        _workspaceWindow = window;
        NativeHomeThemePreferences.BindAppearanceLayout(loader, _viewModel, target =>
        {
            if (ReferenceEquals(_workspaceWindow, window) && window.IsVisible && !_homeAppearanceClosing &&
                _controller.Surface.CurrentRoute == HomeRoute.Settings && _viewModel.IsActionAvailable("ApplyHomeAppearance") == true)
                _viewModel.Dispatch("ApplyHomeAppearance", target);
        });
        if (_homeTheme is { } source)
        {
            var creator = new NativeHomeThemeCreator(source, _viewModel,
                () => ReferenceEquals(_workspaceWindow, window) && window.IsVisible && !_homeAppearanceClosing &&
                    _controller.Surface.CurrentRoute == HomeRoute.Settings && _viewModel.Get("HomeAppearanceAvailable") is true,
                (change, _) => RunOriginalNativeWork(() => RunHomeAppearanceActionAsync(change)) ?? Task.CompletedTask);
            _homeThemeCreator = creator;
            creator.Register(loader);
            window.Closed += (_, _) => { _ = RunOriginalNativeWork(creator.CloseAndDrainAsync); };
            var accent = new NativeHomeAccentEditor(source, _viewModel,
                (change, _) => RunOriginalNativeWork(() => RunHomeAppearanceActionAsync(change)) ?? Task.CompletedTask);
            _homeAccentEditor = accent;
            accent.Register(loader);
            window.Closed += (_, _) => { _ = RunOriginalNativeWork(accent.CloseAndDrainAsync); };
        }
        _workspaceReviewButtons.Clear();
        Func<CakeOS.Cui.CuiComponent, Control> dashboardTiles = component =>
        {
            var list = new ListBox();
            list.ItemTemplate = new FuncDataTemplate<HomeTileInstance>((tile, _) => new TextBlock
            { Text = tile is null ? "" : $"{tile.TileType} · {tile.Size} · {tile.Visibility}" });
            list.SelectionChanged += (_, _) =>
            {
                if (ReferenceEquals(_workspaceWindow, window) && list.SelectedItem is HomeTileInstance selected &&
                    _controller.Surface.Layout?.Tiles.Any(tile => ReferenceEquals(tile, selected)) == true)
                    _controller.Surface.SelectDashboardTile(selected.TileInstanceId);
            };
            _workspaceTiles = list;
            ApplyWorkspaceBindings();
            return list;
        };
        Func<CakeOS.Cui.CuiComponent, Control> permissionRequests = component =>
        {
            var list = new ListBox();
            list.ItemTemplate = new FuncDataTemplate<HomePermissionRequest>((request, _) => new TextBlock
            { Text = request is null ? "" : $"{request.Caller.DisplayName} · {request.Scope.ActionName}" });
            list.SelectionChanged += (_, _) =>
            { if (ReferenceEquals(_workspaceWindow, window)) UpdateSelectedPermissionDetails(); };
            _workspaceRequests = list;
            list.ItemsSource = _displayedRequests;
            return list;
        };
        Func<CakeOS.Cui.CuiComponent, Control> reviewButton = component =>
        {
            var accept = component.AuthoredId == "home-permission-accept";
            var button = new Button { Content = accept ? "Allow once" : "Decline", IsEnabled = false, Name = component.AuthoredId };
            _workspaceReviewButtons.RemoveAll(existing => existing.Name == component.AuthoredId);
            _workspaceReviewButtons.Add(button);
            button.Click += (_, _) =>
            {
                if (!ReferenceEquals(_workspaceWindow, window) || !window.IsVisible) return;
                var selected = _workspaceRequests.SelectedItem as HomePermissionRequest;
                _ = RunOriginalNativeWork(() => RunWorkspaceActionAsync(() =>
                    DecideDisplayedPermissionAsync(window, selected, accept ? HomeApprovalChoice.Accept : HomeApprovalChoice.Decline)));
            };
            return button;
        };
        loader.BindAuthoredControl("dashboard-tiles", dashboardTiles);
        loader.BindAuthoredControl("home-permission-requests", permissionRequests);
        loader.BindAuthoredControl("home-permission-accept", reviewButton);
        loader.BindAuthoredControl("home-permission-decline", reviewButton);
        RegisterOriginalLibraryControls(loader);
        ApplyWorkspaceBindings();
    }

    private void UpdateSelectedPermissionDetails()
    {
        var selected = _workspaceRequests.SelectedItem as HomePermissionRequest;
        var retained = selected is not null && _displayedRequests.Any(request => ReferenceEquals(request, selected));
        _viewModel.Set("SelectedHomePermission", retained
            ? $"{selected!.Caller.DisplayName}\n{selected.Scope.TargetAppId}: {selected.Scope.ActionName}\n" +
                string.Join("\n", selected.Impact.KnownObjects.Select(item => $"{item.ObjectType}: {item.ObjectId}")) +
                $"\n{selected.Impact.ChangePreview}\nRisk: {selected.Policy.Risk}"
            : "Select a current permission request.");
        ApplyReviewAvailability();
        _loader?.RefreshBindings();
    }

    private void ApplyReviewAvailability()
    {
        var selected = _workspaceRequests.SelectedItem as HomePermissionRequest;
        var available = !_workspaceBusy && _workspaceInitialized && _controller.Navigation.Current == HomeRoute.Permissions &&
            selected is not null && _displayedRequests.Any(request => ReferenceEquals(request, selected));
        foreach (var button in _workspaceReviewButtons) button.IsEnabled = available;
    }

    private async Task DecideDisplayedPermissionAsync(Window originalWindow, HomePermissionRequest? selected, HomeApprovalChoice choice)
    {
        bool DisplayCurrent() => selected is not null && ReferenceEquals(_workspaceWindow, originalWindow) && originalWindow.IsVisible &&
            _controller.Navigation.Current == HomeRoute.Permissions &&
            ReferenceEquals(_workspaceRequests.SelectedItem, selected) &&
            _displayedRequests.Any(request => ReferenceEquals(request, selected));
        if (!DisplayCurrent())
        {
            _controller.Surface.SetNavigationStatus("Select a displayed permission request first.");
            return;
        }
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(selected)));
        var current = await _nativeComposition.Permissions.ReadRequestObservationAsync(selected!.RequestId);
        await RequireWorkspaceActorAsync();
        if (!DisplayCurrent() || current is null || current.Impact.ResourceBinding?.OriginalActor != _workspaceActor ||
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(current))) != digest)
            throw new UnauthorizedAccessException("The displayed permission request changed. Refresh and review it again.");
        var shown = await _nativeComposition.Permissions.AcknowledgePromptDisplayedAsync(selected.RequestId, digest);
        await RequireWorkspaceActorAsync();
        if (!shown.Succeeded || !DisplayCurrent())
            throw new UnauthorizedAccessException(shown.Succeeded ? "The original Home review retired." : shown.Message);
        var result = await _nativeComposition.Permissions.DecideAsync(selected.RequestId, choice);
        _controller.Surface.SetNavigationStatus($"{result.Code}: {result.Message}");
        await RefreshWorkspacePermissionsAsync();
    }

    private void ApplyWorkspaceBindings()
    {
        var surface = _controller.Surface;
        _viewModel.Set(nameof(HomeCuiSurface.IsDashboard), surface.IsDashboard);
        _viewModel.Set(nameof(HomeCuiSurface.IsLibrary), surface.IsLibrary);
        ApplyOriginalLibraryBindings();
        _viewModel.Set(nameof(HomeCuiSurface.IsEvents), surface.IsEvents);
        _viewModel.Set("IsSettings", surface.CurrentRoute == HomeRoute.Settings);
        _viewModel.Set("IsPermissions", surface.CurrentRoute == HomeRoute.Permissions);
        _viewModel.Set("NavigationStatus", surface.NavigationStatus);
        _viewModel.Set("BriefSummary", surface.BriefSummary);
        _viewModel.Set("DashboardTilesSummary", surface.DashboardTilesSummary);
        _viewModel.Set("EventsSummary", surface.EventsSummary);
        _viewModel.Set("EventItemsSummary", surface.EventItemsSummary);
        _viewModel.Set("EventItems", surface.EventItems.Select(item => new Dictionary<string, object?>
        {
            ["EventId"] = item.EventId, ["Timestamp"] = item.Timestamp.ToString("g"),
            ["SourceApp"] = item.SourceApp, ["EventType"] = item.EventType,
            ["ActorDisplayName"] = item.ActorDisplayName ?? item.ActorIdentity ?? "Unknown actor",
            ["Severity"] = item.Severity, ["Category"] = item.Category, ["Summary"] = item.Summary,
            ["IsSelected"] = surface.SelectedEventObject?.EventId == item.EventId
        }).ToArray());
        var selectedEvent = surface.EventItems.FirstOrDefault(item => item.EventId == surface.SelectedEventObject?.EventId);
        var selectedLink = selectedEvent?.Objects.ElementAtOrDefault(surface.SelectedEventObject?.ObjectIndex ?? -1);
        var canOpen = _workspaceInitialized && !_workspaceBusy && selectedLink is not null &&
            _featureNavigation.AvailableRoutes.Contains(selectedLink.TargetRouteId ?? HomeRouteIds.For(selectedLink.Destination));
        _viewModel.Set("CanOpenEventObject", canOpen);
        _viewModel.Set("CanRefreshEvents", _workspaceInitialized && !_workspaceBusy);
        _viewModel.Set("CanSelectEventObject", _workspaceInitialized && !_workspaceBusy);
        _viewModel.SetActionAvailability("OpenEventObject", canOpen);
        _viewModel.SetActionAvailability("RefreshEvents", _workspaceInitialized && !_workspaceBusy);
        _viewModel.SetActionAvailability("SelectEventObject", _workspaceInitialized && !_workspaceBusy);
        if (_homeTheme is { } appearance && !_homeAppearanceProjectionUnavailable)
            appearance.ApplyEditorBindings(_viewModel);
        else
        {
            _viewModel.Set("HomeAppearanceScope", "Applies to this device profile.");
            _viewModel.Set("HomeThemeChoices", Array.Empty<object>());
            _viewModel.Set("HomeAppearanceChoices", Array.Empty<object>());
            HomeSettingsInputs.SetChoices(_viewModel, "HomeModeChoices", []);
            _viewModel.Set("HomeDisplayTarget", null);
            _viewModel.Set("HomeAccessibilityChoices", Array.Empty<object>());
            HomeSettingsInputs.SetChoices(_viewModel, "HomeAccentModeChoices", []);
            _viewModel.Set("HomeGlobalAccentChoices", Array.Empty<object>());
            _viewModel.Set("HomeAccentPerApp", false);
            _viewModel.Set("HomeAccentEditorTarget", null);
            _viewModel.Set("HomeAccentResetTarget", null);
            _viewModel.Set("HomeAccentCanReset", false);
        }
        var canEditAppearance = _homeTheme is not null && _workspaceInitialized && !_workspaceBusy && !_homeAppearanceClosing && !_homeAppearanceProjectionUnavailable;
        _viewModel.Set("HomeAppearanceAvailable", canEditAppearance);
        _viewModel.Set("HomeAppearanceCanRefresh", canEditAppearance);
        if (_homeAppearanceStatus is not null) _viewModel.Set("HomeAppearanceStatus", _homeAppearanceStatus);
        _viewModel.SetActionAvailability("ApplyHomeAppearance", canEditAppearance);
        _viewModel.SetActionAvailability("RefreshHomeAppearance", canEditAppearance);
        _viewModel.SetActionAvailability("HomeCreateTheme", canEditAppearance && _homeThemeCreator is not null);
        _viewModel.Set("HomeProfileSummary", _workspaceActor is null ? "Local profile is unavailable." :
            $"Device profile {_workspaceActor.ProfileId}. CAKE ID sign-in is separate from Home permissions. Open CAKE ID account to connect your session.");
        _viewModel.Set("HomeLayoutSummary", surface.Layout is null ? "Dashboard preferences have not loaded." :
            $"Saved revision {surface.Layout.Revision}. AI tiles: {(surface.Layout.AllowAiGeneratedTiles ? "allowed" : "off")}. " +
            $"AI rearrangement: {(surface.Layout.AllowAiReorder ? "allowed" : "off")}.");
        if (_workspaceTiles.ItemsSource != surface.Layout?.Tiles)
        {
            _workspaceTiles.ItemsSource = surface.Layout?.Tiles;
            _workspaceTiles.SelectedItem = surface.Layout?.Tiles.FirstOrDefault(tile => tile.TileInstanceId == surface.SelectedDashboardTileId);
        }
        foreach (var action in LayoutActions)
            _viewModel.SetActionAvailability(action, _workspaceInitialized && !_workspaceBusy);
        ApplyReviewAvailability();
    }

    private sealed class OwnedRoute(HomeApp owner, string routeId) : IHomeFeatureRouteHandler
    {
        public string RouteId => routeId;
        public async Task<HomeFeatureNavigationResult> OpenAsync(HomeFeatureNavigationRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await owner.RequireWorkspaceActorAsync();
            return new(true, "HomeDestinationOpened", "Opened this device's Home workspace.", request);
        }
    }

    private sealed class CoreTileRegistry(HomeCoreRuntime originalCore) : IHomeTileProviderRegistry
    {
        private readonly IHomeTileProvider _provider = new CoreStatusTile(originalCore);
        public IReadOnlyList<IHomeTileProvider> GetProviders() => [_provider];
        public IHomeTileProvider? Find(string providerId) => providerId == _provider.Descriptor.ProviderId ? _provider : null;
    }

    private sealed class CoreStatusTile(HomeCoreRuntime originalCore) : IHomeTileProvider
    {
        public HomeTileProviderDescriptor Descriptor { get; } = new(1, "home.original-core", "Home services", "home",
            new HashSet<HomeTileSize> { HomeTileSize.Small, HomeTileSize.Medium, HomeTileSize.Large, HomeTileSize.Wide },
            ["home.core"], [], TimeSpan.FromMinutes(1), [], true, false);
        public Task<HomeTileContent> RefreshAsync(HomeTileInstance tile, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var actual = originalCore.Current;
            var available = actual.Services.Count(service => service.IsAvailable);
            return Task.FromResult(new HomeTileContent("observed", $"Home: {available} of {actual.Services.Count} services available.",
                ["home.core"], new Dictionary<string, string> { ["revision"] = actual.Revision.ToString() }, []));
        }
    }
}


