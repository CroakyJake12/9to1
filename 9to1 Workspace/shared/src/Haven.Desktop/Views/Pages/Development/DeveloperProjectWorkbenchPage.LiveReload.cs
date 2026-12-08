using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    // This target compiles only the already-open static CUI draft. Saved project builds,
    // processes and source writes keep their separate, existing admission interfaces.
    private DeveloperLiveReloadCoordinator? _cuiLiveReload;
    private DeveloperLiveReloadMode _cuiLiveReloadMode = DeveloperLiveReloadMode.Manual;
    private DispatcherTimer? _cuiLiveReloadTimer;
    private Guid _cuiLiveReloadTab;
    private long _cuiLiveReloadDraft = -1;
    private long _cuiLiveReloadGeneration = -1;
    private ContentControl? _cuiLiveReloadSlot;
    private string? _cuiLiveReloadPath;
    private string? _cuiLiveReloadSource;
    private long _cuiLiveReloadSequence;
    private long _cuiLiveReloadLastChange;
    private long _cuiLiveReloadPendingSince;
    private Task? _cuiLiveReloadOperation;

    private static bool IsCuiLiveReloadCommand(string command) => command is
        "dev.live-reload-automatic" or "dev.live-reload-manual" or "dev.live-reload-pause";

    private bool TryGetCuiLiveReloadValue(string path, out object? value)
    {
        value = path switch
        {
            "CuiLiveReloadAutomatic" => _cuiLiveReloadMode == DeveloperLiveReloadMode.Automatic,
            "CuiLiveReloadManual" => _cuiLiveReloadMode == DeveloperLiveReloadMode.Manual,
            "CuiLiveReloadPaused" => _cuiLiveReloadMode == DeveloperLiveReloadMode.Paused,
            "CuiLiveReloadStatus" => CuiLiveReloadStatus(),
            _ => null
        };
        return value is not null;
    }

    private string CuiLiveReloadStatus()
    {
        if (_cuiLiveReloadMode == DeveloperLiveReloadMode.Paused)
            return "Live Reload paused. Your draft and last valid preview are retained.";
        if (CurrentSourceTab() is not { } tab || !DeveloperCuiDraftPreviewCompiler.Supports(tab.Path, CurrentEditorText()))
            return "Open a supported CUI source file to preview its draft.";
        if (_cuiLiveReload?.BuildingRevision is not null) return "Compiling the captured draft preview…";
        if (_cuiLiveReload?.AutomaticRetryBlocked == true)
            return "Preview needs attention. Correct the draft or select Preview current draft to retry.";
        if (_cuiLiveReloadMode == DeveloperLiveReloadMode.Manual)
            return "Manual preview. Select Preview current draft to update it.";
        return _cuiLiveReload?.PendingRevision is not null
            ? "Live Reload queued. The preview updates after editing pauses."
            : "Live Reload watching this draft.";
    }

    private ValueTask DispatchCuiLiveReloadMode(string command, CancellationToken token)
    {
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                var resume = _cuiLiveReloadMode == DeveloperLiveReloadMode.Paused && command == "dev.live-reload-automatic";
                _cuiLiveReloadMode = command switch
                {
                    "dev.live-reload-automatic" => DeveloperLiveReloadMode.Automatic,
                    "dev.live-reload-manual" => DeveloperLiveReloadMode.Manual,
                    "dev.live-reload-pause" => DeveloperLiveReloadMode.Paused,
                    _ => throw new ArgumentOutOfRangeException(nameof(command))
                };
                _cuiLiveReload?.SetMode(_cuiLiveReloadMode);
                // Resuming is an explicit request to try the retained draft once. The
                // next failure still holds automatic retries until another user action.
                if (resume && _cuiLiveReload?.AutomaticRetryBlocked == true) _cuiLiveReloadGeneration = -1;
            }
            NotifyOriginal(original);
        });
        return ValueTask.CompletedTask;
    }

    private void CaptureCuiLiveReloadDraftLocked()
    {
        if (CurrentSourceTab() is not { } tab || _cuiPreviewSlot is null) return;
        var source = CurrentEditorText();
        if (!DeveloperCuiDraftPreviewCompiler.Supports(tab.Path, source)) return;
        var revision = CurrentDraftRevision();
        // Reactivation can replace the native slot without changing the source at all.
        // That presentation needs a fresh captured attempt, not an Idle result for a
        // successful compilation mounted in the previous host generation.
        var sameTarget = _cuiLiveReloadTab == tab.Id && _cuiLiveReloadGeneration == _generation &&
            ReferenceEquals(_cuiLiveReloadSlot, _cuiPreviewSlot) && StringComparer.Ordinal.Equals(_cuiLiveReloadPath, tab.Path);
        if (_cuiLiveReload is not null && sameTarget &&
            _cuiLiveReloadDraft == revision && StringComparer.Ordinal.Equals(_cuiLiveReloadSource, source)) return;
        if (_cuiLiveReload is null)
        {
            _cuiLiveReload = new(new(_project.Reference.ProjectId, "static-cui-draft-preview",
                _project.Root.EnvironmentId, "installed-cui-compiler", "native-static-cui",
                _project.Reference.RootId, int.MaxValue, TimeSpan.FromMilliseconds(350), TimeSpan.FromSeconds(2)));
            _cuiLiveReload.SetMode(_cuiLiveReloadMode);
        }
        var now = Stopwatch.GetTimestamp();
        // A failed/cancelled batch is held for explicit retry. A genuinely new capture
        // starts its own maximum-wait clock instead of inheriting hours of failure age.
        if (_cuiLiveReload.PendingRevision is null || _cuiLiveReload.AutomaticRetryBlocked || !sameTarget || _cuiLiveReloadPendingSince == 0)
            _cuiLiveReloadPendingSince = now;
        _cuiLiveReloadLastChange = now;
        _cuiLiveReloadTab = tab.Id; _cuiLiveReloadDraft = revision; _cuiLiveReloadSource = source;
        _cuiLiveReloadGeneration = _generation; _cuiLiveReloadSlot = _cuiPreviewSlot; _cuiLiveReloadPath = tab.Path;
        // Per-tab draft revisions can repeat. A page-owned capture sequence binds every
        // attempt to the actual tab/text capture without claiming a saved file revision.
        // Preview uses debounce/maximum wait, not a fabricated changed-line count.
        _cuiLiveReload.RecordChange(new(checked(++_cuiLiveReloadSequence), 0));
    }

    private void RefreshCuiLiveReload()
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || ShowsSavedLandingInVisual())
            { _cuiLiveReloadTimer?.Stop(); return; }
            CaptureCuiLiveReloadDraftLocked();
            if (_cuiPreviewSlot is null || CurrentSourceTab() is not { } tab ||
                !DeveloperCuiDraftPreviewCompiler.Supports(tab.Path, CurrentEditorText()))
            { _cuiLiveReloadTimer?.Stop(); _cuiLiveReloadPendingSince = 0; return; }
            if (_cuiLiveReloadMode != DeveloperLiveReloadMode.Automatic ||
                _cuiLiveReload?.PendingRevision is null || _cuiLiveReload.AutomaticRetryBlocked)
            { _cuiLiveReloadTimer?.Stop(); return; }
            if (_cuiLiveReloadTimer is null)
            {
                _cuiLiveReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _cuiLiveReloadTimer.Tick += OnCuiLiveReloadTick;
            }
            _cuiLiveReloadTimer.Start();
        }
    }

    private async void OnCuiLiveReloadTick(object? sender, EventArgs args)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || ShowsSavedLandingInVisual() || _cuiLiveReloadMode != DeveloperLiveReloadMode.Automatic)
            { _cuiLiveReloadTimer?.Stop(); return; }
            generation = _generation;
        }
        Task? operation = null;
        try
        {
            lock (_gate)
            {
                if (!IsCurrent(generation) || _cuiLiveReloadMode != DeveloperLiveReloadMode.Automatic) return;
                if (_pending || _cuiLiveReloadOperation is { IsCompleted: false }) return;
                if (_cuiPreviewSlot is null || CurrentSourceTab() is not { } tab ||
                    !DeveloperCuiDraftPreviewCompiler.Supports(tab.Path, CurrentEditorText()))
                { _cuiLiveReloadTimer?.Stop(); _cuiLiveReloadPendingSince = 0; return; }
                CaptureCuiLiveReloadDraftLocked();
                if (_cuiLiveReload is null || _cuiLiveReload.PendingRevision is null || _cuiLiveReload.AutomaticRetryBlocked)
                { _cuiLiveReloadTimer?.Stop(); return; }
                if (!_cuiLiveReload.ShouldBuildNow(Stopwatch.GetElapsedTime(_cuiLiveReloadLastChange),
                    Stopwatch.GetElapsedTime(_cuiLiveReloadPendingSince))) return;
            }
            // Observe the same operation enrolled by DispatchCuiPreviewAsync. The event
            // handler supplies no separate execution owner or replacement settlement task.
            operation = DispatchCuiPreviewAsync(CancellationToken.None).AsTask();
            lock (_gate) _cuiLiveReloadOperation = operation;
            await operation;
        }
        catch (ObjectDisposedException) when (_work.IsRetiring)
        {
            // Admission was withdrawn between the clock check and dispatch. The lifetime
            // already owns any admitted operation; retirement joins its exact result.
        }
        catch (Exception error)
        {
            ObserveCuiLiveReloadFailure(generation, operation, error);
        }
    }

    private void ObserveCuiLiveReloadFailure(long generation, Task? operation, Exception error)
    {
        lock (_gate)
        {
            // A withdrawn generation must not stop a new generation's timer or alter its
            // selected mode. Admitted failures remain retained by the actual work owner.
            if (!IsCurrent(generation)) return;
            _cuiLiveReloadTimer?.Stop();
            _cuiLiveReloadMode = DeveloperLiveReloadMode.Manual;
            _cuiLiveReload?.SetMode(_cuiLiveReloadMode);
            _cuiPreviewRuntimeStatus = "Live Reload stopped: " + error.Message;
            _status = _cuiPreviewRuntimeStatus;
        }
        try
        {
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try { if (original.IsPublicationCurrent) NotifyOriginal(original); }
                finally
                {
                    // Async faults are already retained by their exact enrolled task.
                    // A pre-admission callback fault also needs owned lifetime evidence;
                    // capacity refusals have already been recorded by the lifetime itself.
                    if (operation is null && !_work.IsOriginalAdmissionRefusal(error)) original.Retain(error);
                }
            });
        }
        catch (ObjectDisposedException) when (_work.IsRetiring) { }
        catch (Exception notification)
        {
            // The synchronous owner retains callback faults and admission refusals. Keep
            // their visible diagnostic too; never schedule another automatic retry here.
            lock (_gate)
                if (IsCurrent(generation))
                    _status = _cuiPreviewRuntimeStatus = "Live Reload stopped: " + error.Message +
                        " Status refresh failed: " + notification.Message;
        }
    }

    private void StopCuiLiveReload()
    {
        lock (_gate) _cuiLiveReloadTimer?.Stop();
    }
}
