using System.Globalization;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev.Autonomous;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Local General reports real device storage, runtime and diagnostic facts for this
/// profile. It links to the existing owning settings views and never invents resource values.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal IAppPaths? AppPaths { get; init; }
    internal UserPreferencesService? LocalPreferences { get; init; }
    private bool CanSetProjectTasks => OperatingSystem.IsLinux() && LocalPreferences != null &&
        Environment.GetEnvironmentVariable(Haven.Infrastructure.NativePersonalTaskColdRecoveryConfiguration.OriginalEnvironmentSelector) is null;
    private bool _localGeneralLoaded, _localGeneralScheduled, _localGeneralBusy, _savingProjectTasks;
    private string _localGeneralStorage = string.Empty;
    private string _localGeneralRuntime = string.Empty;
    private string _localGeneralDiagnostics = string.Empty;
    private string _localGeneralStatus = string.Empty;

    private static bool IsLocalGeneralCommand(string command) => command is "SettingsLocalGeneralRefresh" or "SettingsProjectTasks";

    private bool LocalGeneralActionAvailable(string command) =>
        (command == "SettingsLocalGeneralRefresh" || command == "SettingsProjectTasks" && CanSetProjectTasks) && _category == "local-general" && AppPaths is not null &&
        _active && IsAlive && !_work.IsRetiring && !_localGeneralBusy && !_savingProjectTasks;

    private void RefreshLocalGeneralBindings()
    {
        RefreshDebugMode();
        var visible = _category == "local-general" && AppPaths is not null;
        _bindings.Set("SettingsLocalGeneralVisible", visible);
        _bindings.Set("ShowProjectTaskSetup", visible && CanSetProjectTasks);
        _bindings.Set("ProjectTasksEnabled", LocalPreferences?.EnableProjectTasks == true);
        _bindings.Set("SettingsProjectTasksCanChange", LocalGeneralActionAvailable("SettingsProjectTasks"));
        _bindings.Set("SettingsLocalGeneralCanRefresh", LocalGeneralActionAvailable("SettingsLocalGeneralRefresh"));
        _bindings.Set("SettingsLocalGeneralStorage", visible ? _localGeneralStorage : string.Empty);
        _bindings.Set("SettingsLocalGeneralRuntime", visible ? _localGeneralRuntime : string.Empty);
        _bindings.Set("SettingsLocalGeneralDiagnostics", visible ? _localGeneralDiagnostics : string.Empty);
        _bindings.Set("SettingsLocalGeneralStatus", visible ? _localGeneralStatus : string.Empty);
    }

    private void MaybeScheduleLocalGeneralLoad()
    {
        if (_category != "local-general" || AppPaths is null || !_active || _work.IsRetiring)
        {
            _localGeneralLoaded = false;
            return;
        }
        if (_localGeneralLoaded || _localGeneralScheduled) return;
        _localGeneralScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _localGeneralScheduled = false;
            if (!_active || _work.IsRetiring || _category != "local-general" || AppPaths is null || _localGeneralLoaded) return;
            _localGeneralLoaded = true;
            _ = LoadLocalGeneralAsync();
        }, DispatcherPriority.Background);
    }

    private Task RunLocalGeneralActionAsync(string command, CancellationToken caller) =>
        command == "SettingsLocalGeneralRefresh" ? LoadLocalGeneralAsync() : ChangeProjectTasksAsync(caller);

    private Task ChangeProjectTasksAsync(CancellationToken caller) => _work.RunAsync(async original =>
    {
        if (!CanSetProjectTasks || LocalPreferences is not { } preferences) return;
        var generation = _generation;
        var enable = !preferences.EnableProjectTasks;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && _category == "local-general");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
        _savingProjectTasks = true;
        try
        {
            RefreshLocalGeneralBindings();
            if (!await original.AwaitAsync(IsAdmittedAsync(lifetime.Token)) || !original.IsAcceptedPublicationCurrent) return;
            original.RunAcceptedPublicationCallback(() =>
            {
                try
                {
                    preferences.SetProjectTasks(enable);
                    _localGeneralStatus = "Restart 9to1 to apply the project task setting. Existing tasks are unchanged.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                { _localGeneralStatus = "Could not save the setting. Check access to your preferences."; }
            });
        }
        finally
        {
            _savingProjectTasks = false;
            if (original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() => { RefreshLocalGeneralBindings(); _loader.RefreshBindings(); });
        }
    });

    private Task LoadLocalGeneralAsync() => _work.RunAsync(async original =>
    {
        if (AppPaths is not { } paths) return;
        var generation = _generation;
        var category = _category;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token);
        _localGeneralBusy = true;
        _localGeneralStatus = "Reading device storage, runtime and diagnostics…";
        RefreshLocalGeneralBindings();
        _loader.RefreshBindings();
        try
        {
            if (!await original.AwaitAsync(IsAdmittedAsync(linked.Token))) return;
            if (!original.IsAcceptedPublicationCurrent) return;
            var storage = DescribeLocalStorage(paths);
            var diagnostics = DescribeLocalDiagnostics(paths);
            var runtime = await DescribeLocalRuntimeAsync(original, linked.Token);
            if (!original.IsAcceptedPublicationCurrent) return;
            original.RunAcceptedPublicationCallback(() =>
            {
                _localGeneralStorage = storage;
                _localGeneralRuntime = runtime;
                _localGeneralDiagnostics = diagnostics;
                _localGeneralStatus = "Device status refreshed " + DateTimeOffset.Now.ToString("g", CultureInfo.CurrentCulture) + ".";
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure)
        {
            if (original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() =>
                    _localGeneralStatus = "Device status could not be read completely: " + failure.Message);
        }
        finally
        {
            _localGeneralBusy = false;
            if (_active && IsAlive && original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() => { RefreshLocalGeneralBindings(); _loader.RefreshBindings(); });
        }
    });

    private async Task<string> DescribeLocalRuntimeAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (_dulche is null) return "Dulche local runtime is not configured in this session.";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var status = await original.AwaitAsync(_dulche.GetStructuredStatusAsync(timeout.Token)).ConfigureAwait(false);
            return DescribeRuntimeStatus(status);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return "Dulche runtime status did not respond within 3 seconds.";
        }
        catch (Exception failure) when (failure is IOException or HttpRequestException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException)
        {
            return "Dulche runtime status is unavailable: " + failure.Message;
        }
    }

    private static string DescribeRuntimeStatus(DeveloperDulcheStatus status)
    {
        var loaded = status.Models.Count(model => model.IsLoaded);
        var gpu = status.Resources.Gpus.FirstOrDefault();
        var gpuText = gpu is null ? string.Empty
            : $" · GPU {gpu.Name} {gpu.UsedMiB.ToString("N0", CultureInfo.InvariantCulture)}/{gpu.TotalMiB.ToString("N0", CultureInfo.InvariantCulture)} MiB";
        return $"Dulche phase {status.Phase} · {status.Models.Count.ToString(CultureInfo.InvariantCulture)} model(s), {loaded.ToString(CultureInfo.InvariantCulture)} loaded · RAM " +
            $"{status.Resources.HostAvailableMiB.ToString("N0", CultureInfo.InvariantCulture)} of {status.Resources.HostTotalMiB.ToString("N0", CultureInfo.InvariantCulture)} MiB available" + gpuText;
    }

    private static string DescribeLocalStorage(IAppPaths paths)
    {
        long free = 0, total = 0;
        try
        {
            var root = Path.GetPathRoot(paths.DataDirectory);
            if (!string.IsNullOrWhiteSpace(root) && new DriveInfo(root) is { IsReady: true } drive)
            {
                free = drive.AvailableFreeSpace;
                total = drive.TotalSize;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException) { }
        var database = SafeFileSize(paths.DatabasePath, out var databasePresent);
        var disk = total > 0
            ? $"{FormatBytes(free)} free of {FormatBytes(total)}"
            : "disk capacity unavailable";
        return $"Device storage: {disk} · profile data {paths.DataDirectory} · database " +
            (databasePresent ? FormatBytes(database) : "not created yet");
    }

    private static string DescribeLocalDiagnostics(IAppPaths paths)
    {
        var logs = 0;
        long bytes = 0;
        try
        {
            if (Directory.Exists(paths.LogsDirectory))
                foreach (var file in Directory.EnumerateFiles(paths.LogsDirectory))
                {
                    logs++;
                    bytes += SafeFileSize(file, out _);
                }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        return $"Diagnostics: {logs.ToString(CultureInfo.InvariantCulture)} log file(s) in {paths.LogsDirectory} ({FormatBytes(bytes)}) · legacy state " +
            (File.Exists(paths.LegacyStatePath) ? "present" : "not present");
    }

    private static long SafeFileSize(string path, out bool present)
    {
        try
        {
            var info = new FileInfo(path);
            present = info.Exists;
            return present ? info.Length : 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            present = false;
            return 0;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "unknown";
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
