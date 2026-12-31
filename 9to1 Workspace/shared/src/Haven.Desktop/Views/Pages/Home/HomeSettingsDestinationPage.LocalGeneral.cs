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
    private bool _localGeneralScheduled, _localGeneralBusy, _savingProjectTasks;
    private string? _loadedDeviceCategory;
    private bool DevicePage => _category is "local-general" or "haven-performance" or "haven-storage-cache" or "local-models";
    private bool RuntimePage => _category is "haven-performance" or "local-models";
    private string _localGeneralStorage = string.Empty;
    private string _localGeneralRuntime = string.Empty;
    private string _localGeneralDiagnostics = string.Empty;
    private string _localGeneralStatus = string.Empty;

    private static bool IsLocalGeneralCommand(string command) => command is "SettingsLocalGeneralRefresh" or "SettingsProjectTasks";

    private bool LocalGeneralActionAvailable(string command) =>
        (command == "SettingsLocalGeneralRefresh" || command == "SettingsProjectTasks" && CanSetProjectTasks && _category == "local-general") && DevicePage && AppPaths is not null &&
        _active && IsAlive && !_work.IsRetiring && !_localGeneralBusy && !_savingProjectTasks;

    private void RefreshLocalGeneralBindings()
    {
        RefreshDebugMode();
        var visible = DevicePage && AppPaths != null && (!RuntimePage || _dulche != null);
        _bindings.Set("SettingsDeviceStorage", visible && !RuntimePage);
        _bindings.Set("SettingsDeviceRuntime", visible && RuntimePage);
        _bindings.Set("SettingsDeviceHeading", _category switch
        {
            "local-models" => "Local model library",
            "haven-performance" => "Device resources",
            _ => "Device storage"
        });
        _bindings.Set("SettingsLocalGeneralVisible", visible);
        _bindings.Set("ShowProjectTaskSetup", visible && _category == "local-general" && CanSetProjectTasks);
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
        if (!DevicePage || AppPaths is null || !_active || _work.IsRetiring || RuntimePage && _dulche == null)
        {
            _loadedDeviceCategory = null;
            return;
        }
        if (_loadedDeviceCategory == _category || _localGeneralScheduled || _localGeneralBusy) return;
        _localGeneralScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _localGeneralScheduled = false;
            if (!_active || _work.IsRetiring || !DevicePage || AppPaths is null ||
                _loadedDeviceCategory == _category || _localGeneralBusy || RuntimePage && _dulche == null) return;
            _loadedDeviceCategory = _category;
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
        _localGeneralStatus = "Reading device status…";
        ClearDeviceReadings();
        RefreshLocalGeneralBindings();
        _loader.RefreshBindings();
        try
        {
            if (!await original.AwaitAsync(IsAdmittedAsync(linked.Token))) return;
            if (!original.IsAcceptedPublicationCurrent) return;
            var storage = RuntimePage ? "" : DescribeLocalStorage(paths);
            var diagnostics = DebugPreferences?.Current?.Value.Enabled == true ? DescribeLocalDiagnostics(paths) : "";
            var runtime = RuntimePage ? await ReadLocalRuntimeAsync(original, linked.Token) : null;
            if (!original.IsAcceptedPublicationCurrent) return;
            original.RunAcceptedPublicationCallback(() =>
            {
                _localGeneralStorage = storage;
                if (runtime != null) PublishLocalRuntime(runtime);
                _localGeneralDiagnostics = diagnostics;
                _localGeneralStatus = RuntimePage && runtime == null ? "Could not read local model activity. Try refreshing." :
                    "Updated " + DateTimeOffset.Now.ToString("t", CultureInfo.CurrentCulture);
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            if (original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() =>
                    _localGeneralStatus = "Could not read device status. Try refreshing.");
        }
        finally
        {
            _localGeneralBusy = false;
            if (_active && IsAlive && original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() => { RefreshLocalGeneralBindings(); _loader.RefreshBindings(); });
            else if (_active && IsAlive)
            {
                _loadedDeviceCategory = null;
                MaybeScheduleLocalGeneralLoad();
            }
        }
    });

    private void ClearDeviceReadings()
    {
        _localGeneralStorage = _localGeneralRuntime = _localGeneralDiagnostics = "";
        _bindings.Set("DeviceGpuRows", Array.Empty<object>());
        _bindings.Set("DeviceModelRows", Array.Empty<object>());
        _bindings.Set("DeviceHasGpus", false);
        _bindings.Set("DeviceHasModels", false);
    }

    private async Task<DeveloperDulcheStatus?> ReadLocalRuntimeAsync(DesktopOriginalWorkLifetime.Original original,
        CancellationToken token)
    {
        if (_dulche == null) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            return await original.AwaitAsync(_dulche.GetStructuredStatusAsync(timeout.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException
            or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }

    private void PublishLocalRuntime(DeveloperDulcheStatus runtime)
    {
        var resources = runtime.Resources;
        var summary = new List<string>();
        if (resources.HostTotalMiB > 0 && resources.HostAvailableMiB >= 0 && resources.HostAvailableMiB <= resources.HostTotalMiB)
            summary.Add($"{resources.HostAvailableMiB / 1024d:N1} of {resources.HostTotalMiB / 1024d:N1} GiB RAM available");
        if (resources.CpuLoad1m is { } load && double.IsFinite(load) && load >= 0)
            summary.Add($"CPU load average (1 min) {load:N2}");
        var loaded = runtime.Models.Count(model => model.IsLoaded);
        summary.Add(loaded == 1 ? "1 model loaded" : $"{loaded} models loaded");
        _localGeneralRuntime = string.Join(" · ", summary);

        var devices = resources.Gpus.Where(gpu => !string.IsNullOrWhiteSpace(gpu.Name)).Select((gpu, index) =>
        {
            var details = new List<string>();
            if (gpu.TotalMiB > 0 && gpu.UsedMiB >= 0 && gpu.UsedMiB <= gpu.TotalMiB)
                details.Add($"{gpu.UsedMiB / 1024d:N1} of {gpu.TotalMiB / 1024d:N1} GiB VRAM in use");
            if (gpu.UtilizationPercent is >= 0 and <= 100) details.Add($"{gpu.UtilizationPercent:N0}% utilisation");
            if (gpu.TemperatureC is { } temperature && double.IsFinite(temperature)) details.Add($"{temperature:N0} °C");
            return new Dictionary<string, object?>
            {
                ["Key"] = index.ToString(CultureInfo.InvariantCulture), ["Name"] = gpu.Name,
                ["HasDetail"] = details.Count > 0, ["Detail"] = string.Join(" · ", details)
            };
        }).ToArray();
        _bindings.Set("DeviceHasGpus", _category == "haven-performance" && devices.Length != 0);
        _bindings.Set("DeviceGpuRows", devices);

        var models = runtime.Models.Where(model => !string.IsNullOrWhiteSpace(model.Name) &&
            (model.IsLoaded || model.IsAvailableForInference || model.State.Equals("installed", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(model => model.IsLoaded).ThenBy(model => model.Name).Select((model, index) =>
        {
            var details = new List<string> { model.IsLoaded ? "Loaded" : "Not loaded" };
            if (model.ContextLength > 0) details.Add($"{model.ContextLength:N0} context tokens");
            if (model.IsLoaded && !string.IsNullOrWhiteSpace(model.Gpu)) details.Add(model.Gpu);
            return new Dictionary<string, object?>
            {
                ["Key"] = index.ToString(CultureInfo.InvariantCulture), ["Name"] = model.Name,
                ["Detail"] = string.Join(" · ", details)
            };
        }).ToArray();
        _bindings.Set("DeviceHasModels", _category == "local-models" && models.Length != 0);
        _bindings.Set("DeviceModelRows", models);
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
        var disk = total > 0
            ? $"{FormatBytes(free)} free of {FormatBytes(total)}"
            : "disk capacity unavailable";
        return disk;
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
