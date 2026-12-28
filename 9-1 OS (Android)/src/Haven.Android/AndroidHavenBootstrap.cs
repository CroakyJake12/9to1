using Android.Content;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Android;

internal static class AndroidHavenBootstrap
{
    private static readonly SemaphoreSlim StartupGate = new(1, 1);
    private static bool _applicationStarted;
    private static string? _pendingSurface;
    private static string? _pendingPrompt;
    private static WeakReference<MainView>? _activeMainView;
    private static bool _activeMainViewReady;
    private static bool _safeModeStartup;
    private static int _meshWarmupStarted;

    public static void SetLaunchRequest(Intent? intent)
    {
        _pendingSurface = intent?.GetStringExtra("haven_surface");
        _pendingPrompt = intent?.GetStringExtra("haven_prompt");
    }

    public static void NotifyConfigurationChanged()
    {
        if (!_activeMainViewReady
            || _activeMainView is null
            || !_activeMainView.TryGetTarget(out var mainView))
            return;

        Dispatcher.UIThread.Post(mainView.RefreshMobileLayout);
    }

    public static void ApplyLaunchRequest(Intent? intent)
    {
        var surface = intent?.GetStringExtra("haven_surface");
        var prompt = intent?.GetStringExtra("haven_prompt");
        if (string.IsNullOrWhiteSpace(surface) && string.IsNullOrWhiteSpace(prompt))
            return;

        if (_activeMainViewReady
            && _activeMainView is not null
            && _activeMainView.TryGetTarget(out var mainView))
        {
            Dispatcher.UIThread.Post(() => _ = ApplyLaunchRequestToMainViewAsync(mainView, surface, prompt));
            return;
        }

        _pendingSurface = surface;
        _pendingPrompt = prompt;
    }

    private static async Task ApplyLaunchRequestToMainViewAsync(
        MainView mainView,
        string? surface,
        string? prompt)
    {
        try
        {
            await mainView.ApplyMobileLaunchRequestAsync(surface, prompt);
        }
        catch (Exception exception)
        {
            AndroidRuntimeDiagnostics.Record(
                exception,
                "Applying an Android launcher request to the active 9to1 surface",
                showDialog: false);
        }
    }

    private static (string? Surface, string? Prompt) TakeLaunchRequest()
    {
        var request = (_pendingSurface, _pendingPrompt);
        _pendingSurface = null;
        _pendingPrompt = null;
        return request;
    }

    public static Control CreateMainView()
    {
        try
        {
            var services = App.Services
                ?? throw new InvalidOperationException(
                    "9to1 services were not created before Android requested its main view.");

            var preferences = services.GetRequiredService<UserPreferencesService>();
            preferences.ApplyAppearance(preferences.Appearance, save: false);
            // Keyboard AI uses normal Haven model routing and stays off unless the
            // user enables it; secure fields never reach the executor regardless.
            HavenKeyboardAiController.Configure(new OllamaKeyboardAiExecutor(
                services.GetRequiredService<IOllamaClient>(),
                preferences.DefaultModel ?? string.Empty));
            _ = services.GetRequiredService<AndroidNotificationBridge>();
            _ = services.GetRequiredService<AndroidProjectorDisplayService>();

            // Android can recreate an Activity. Create a fresh Avalonia control graph while
            // reusing Haven's application and infrastructure services.
            var mainView = ActivatorUtilities.CreateInstance<MainView>(services);
            _activeMainView = new WeakReference<MainView>(mainView);
            _activeMainViewReady = false;

            // Keep the uninitialised desktop shell hidden. New Haven creates repository-backed
            // pages, so it must only be applied after the database lifecycle has completed.
            mainView.IsVisible = false;

            Dispatcher.UIThread.Post(() => _ = InitializeMainViewAsync(mainView, services));
            return mainView;
        }
        catch (Exception exception)
        {
            AndroidRuntimeDiagnostics.Record(
                exception,
                "9to1 main-view creation",
                showDialog: true);
            throw;
        }
    }

    private static async Task InitializeMainViewAsync(
        MainView mainView,
        IServiceProvider services)
    {
        try
        {
            await StartupGate.WaitAsync().ConfigureAwait(true);
            try
            {
                var recovery = services.GetRequiredService<IStartupRecoveryCoordinator>();
                StartupRecoveryState? recoveryState = null;

                if (!_applicationStarted)
                {
                    recoveryState = await recovery.BeginStartupAsync(CancellationToken.None);

                    BrowserAutomationRegistry.Register(
                        services.GetRequiredService<BrowserSessionService>(),
                        services.GetRequiredService<IBrowserAutomationService>());

                    var lifecycle = services.GetRequiredService<IApplicationLifecycle>();
                    await lifecycle.CrashRecoveryAsync(CancellationToken.None);
                    await lifecycle.StartupAsync(CancellationToken.None);
                    await services.GetRequiredService<ModeSeedService>()
                        .SeedBuiltInModesAsync(CancellationToken.None);

                    _applicationStarted = true;
                }

                // Apply the Android shell only after StartupAsync has created and migrated the
                // SQLite schema. Activity recreation still receives a fresh MainView instance.
                mainView.ApplyEdition(HavenShellEdition.New);
                mainView.ApplyMobileLayout();
                mainView.AttachProjectorControllerSession(
                    services.GetRequiredService<IProjectorSessionCoordinator>(),
                    services.GetRequiredService<AndroidProjectorControllerActionDispatcher>(),
                    services.GetRequiredService<IProjectorDisplayRegistry>());

                var migration = await services.GetRequiredService<ILegacyStateMigrator>()
                    .MigrateIfNeededAsync(CancellationToken.None);

                await mainView.InitializeAsync(migration, CancellationToken.None);

                var launchRequest = TakeLaunchRequest();
                await mainView.ApplyMobileLaunchRequestAsync(
                    launchRequest.Surface,
                    launchRequest.Prompt);
                mainView.IsVisible = true;
                _activeMainViewReady = true;

                var deferredLaunchRequest = TakeLaunchRequest();
                if (!string.IsNullOrWhiteSpace(deferredLaunchRequest.Surface)
                    || !string.IsNullOrWhiteSpace(deferredLaunchRequest.Prompt))
                {
                    await mainView.ApplyMobileLaunchRequestAsync(
                        deferredLaunchRequest.Surface,
                        deferredLaunchRequest.Prompt);
                }

                if (recoveryState?.IsSafeMode == true)
                {
                    _safeModeStartup = true;
                    services.GetRequiredService<NotificationService>().Show(
                        "9to1 recovery safe mode",
                        recoveryState.Reason
                            + " Local chat and read-only workspace inspection remain available.",
                        ToastKind.Warning,
                        TimeSpan.FromSeconds(30));
                }

                if (recoveryState is not null)
                {
                    await recovery.MarkStartupCompletedAsync(CancellationToken.None);
                }

                if (!_safeModeStartup)
                    StartTrustedPeerWarmup(services);
                // A living process can be the native crash reporter. Emit readiness only
                // after the actual mobile shell has finished its launch request.
                global::Android.Util.Log.Info("Haven", "9to1 mobile main view ready");
            }
            finally
            {
                StartupGate.Release();
            }
        }
        catch (Exception exception)
        {
            _activeMainViewReady = false;
            mainView.IsVisible = true;
            mainView.SetStartupError(exception.Message);
            AndroidRuntimeDiagnostics.Record(
                exception,
                "9to1 service and main-view startup",
                showDialog: true);
            System.Diagnostics.Debug.WriteLine("[9to1 Android startup] " + exception);

            services.GetService<NotificationService>()?.Show(
                "9to1 could not finish starting",
                exception.Message,
                ToastKind.Error,
                TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    /// Reconnects Mesh's already-trusted peers after startup without blocking the shell.
    /// WarmupTrustedPeersAsync is passive on a fresh or unpaired profile and never creates
    /// an identity or starts networking until trust already exists.
    /// </summary>
    private static void StartTrustedPeerWarmup(IServiceProvider services)
    {
        if (Interlocked.Exchange(ref _meshWarmupStarted, 1) != 0)
            return;

        try
        {
            var mesh = services.GetRequiredService<MeshCoordinator>();
            _ = Task.Run(async () =>
            {
                try
                {
                    var activation = await mesh.WarmupTrustedPeersAsync(CancellationToken.None).ConfigureAwait(false);
                    if (activation is MeshAutomaticStartResult.Started or MeshAutomaticStartResult.AlreadyRunning)
                        AndroidMeshLanDiscovery.EnsureMulticastLock();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    AndroidRuntimeDiagnostics.Record(
                        exception,
                        "Starting 9to1 Mesh trusted-peer connections on Android",
                        showDialog: false);
                }
            });
        }
        catch (Exception exception)
        {
            AndroidRuntimeDiagnostics.Record(
                exception,
                "Resolving 9to1 Mesh services on Android",
                showDialog: false);
        }
    }
}
