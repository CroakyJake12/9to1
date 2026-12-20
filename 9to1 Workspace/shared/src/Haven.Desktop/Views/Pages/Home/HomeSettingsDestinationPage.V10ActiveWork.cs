using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Active work. Lists canonical Haven active-work items,
/// their labelled state badges, latest activity, restored workspace details and
/// interruption state, and lets the owner open/close/return through the shared
/// IHavenActiveWorkService.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10HavenActiveWorkService? V10ActiveWork { get; init; }
    private IReadOnlyList<HavenActiveWorkView> _v10ActiveWorkItems = [];
    private HavenActiveWorkView? _v10ActiveWorkSelected;
    private bool _v10ActiveWorkBusy;
    private bool _v10ActiveWorkLoaded;
    private bool _v10ActiveWorkScheduled;
    private string? _v10ActiveWorkMessage;

    private static bool IsV10ActiveWorkCommand(string command) => command is
        "SettingsV10ActiveWorkRefresh" or "SettingsV10ActiveWorkSelect" or
        "SettingsV10ActiveWorkOpen" or "SettingsV10ActiveWorkReturn" or "SettingsV10ActiveWorkClose";

    private bool V10ActiveWorkActionAvailable(string command)
    {
        if (_category != "active-work" || V10ActiveWork is null || !_active || _work.IsRetiring ||
            _unavailable || IsBusy || _v10ActiveWorkBusy) return false;
        return command switch
        {
            "SettingsV10ActiveWorkRefresh" => true,
            "SettingsV10ActiveWorkSelect" => _v10ActiveWorkItems.Count > 0,
            "SettingsV10ActiveWorkOpen" or "SettingsV10ActiveWorkReturn" or "SettingsV10ActiveWorkClose" =>
                _v10ActiveWorkSelected is not null,
            _ => false
        };
    }

    private Task RunV10ActiveWorkActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            var service = V10ActiveWork ?? throw new InvalidOperationException("The V10 active-work owner is unavailable.");
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10ActiveWorkBusy = true;
            _v10ActiveWorkMessage = null;
            RefreshV10ActiveWorkPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10ActiveWorkPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();
                if (command == "SettingsV10ActiveWorkSelect")
                {
                    var selected = parameter is string id
                        ? _v10ActiveWorkItems.FirstOrDefault(item => string.Equals(item.WorkId, id, StringComparison.Ordinal))
                        : null;
                    if (selected is not null)
                        _v10ActiveWorkSelected = selected;
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            _v10ActiveWorkBusy = false;
                            RefreshV10ActiveWorkPresentation();
                        });
                    return;
                }
                if (command == "SettingsV10ActiveWorkRefresh")
                {
                    var items = await original.AwaitAsync(service.ListAsync(token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10ActiveWorkItems = items;
                        if (_v10ActiveWorkSelected is { } current)
                            _v10ActiveWorkSelected = items.FirstOrDefault(item => item.WorkId == current.WorkId);
                        if (_v10ActiveWorkSelected is null && items.Count > 0) _v10ActiveWorkSelected = items[0];
                        _v10ActiveWorkMessage = items.Count == 0 ? null
                            : $"{items.Count} active work item{(items.Count == 1 ? string.Empty : "s")}.";
                        RefreshV10ActiveWorkPresentation();
                    });
                    return;
                }
                var workId = _v10ActiveWorkSelected?.WorkId ??
                    throw new InvalidOperationException("Choose an active work item first.");
                var updated = command switch
                {
                    "SettingsV10ActiveWorkOpen" => await original.AwaitAsync(service.OpenAsync(workId, token)),
                    "SettingsV10ActiveWorkReturn" => await original.AwaitAsync(service.ReturnToAppAsync(workId, "haven", token)),
                    "SettingsV10ActiveWorkClose" => await original.AwaitAsync(service.CloseViewAsync(workId, token)),
                    _ => throw new InvalidOperationException("Unknown active-work action.")
                };
                if (!original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10ActiveWorkSelected = updated;
                    _v10ActiveWorkItems = _v10ActiveWorkItems
                        .Select(item => item.WorkId == updated.WorkId ? updated : item).ToArray();
                    _v10ActiveWorkMessage = updated.Message ?? "Active-work state updated.";
                    RefreshV10ActiveWorkPresentation();
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10ActiveWorkMessage = "Active work did not complete the request: " + failure.Message;
                        RefreshV10ActiveWorkPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10ActiveWorkBusy = false;
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshV10ActiveWorkPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10ActiveWorkPresentation);
                    });
                }
            }
        });

    private void RefreshV10ActiveWorkPresentation()
    {
        RefreshV10ActiveWorkBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10ActiveWorkBindings()
    {
        var visible = _category == "active-work" && V10ActiveWork is not null;
        _bindings.Set("SettingsV10ActiveWorkVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10ActiveWorkAvailable", false);
            _bindings.Set("SettingsV10ActiveWorkEmpty", false);
            _bindings.Set("SettingsV10ActiveWorkStatus", string.Empty);
            _bindings.Set("SettingsV10ActiveWorkRows", Array.Empty<object>());
            _bindings.Set("SettingsV10ActiveWorkDetailVisible", false);
            _bindings.Set("SettingsV10ActiveWorkEmptyMessage", string.Empty);
            return;
        }
        _bindings.Set("SettingsV10ActiveWorkAvailable", _v10ActiveWorkItems.Count > 0);
        _bindings.Set("SettingsV10ActiveWorkEmpty", _v10ActiveWorkItems.Count == 0 && !_v10ActiveWorkBusy);
        _bindings.Set("SettingsV10ActiveWorkEmptyMessage",
            _v10ActiveWorkMessage ?? "No active work is recorded yet. Start a task from Spaces and it will appear here.");
        _bindings.Set("SettingsV10ActiveWorkStatus", _v10ActiveWorkMessage ??
            (_v10ActiveWorkBusy ? "Reading active work…" : "Active work is read from the shared Haven runtime."));
        _bindings.Set("SettingsV10ActiveWorkRows", _v10ActiveWorkItems.Select(item => (object)new Dictionary<string, object?>
        {
            ["Key"] = item.WorkId,
            ["Title"] = item.TaskTitle,
            ["StateBadge"] = item.StateBadge,
            ["Latest"] = item.LatestActivityLine,
            ["Selected"] = string.Equals(item.WorkId, _v10ActiveWorkSelected?.WorkId, StringComparison.Ordinal),
            ["Interrupted"] = item.Interrupted ? "Interrupted · " + (item.InterruptionReason ?? item.InterruptionKind ?? "resource unavailable") : string.Empty
        }).ToArray());
        var selected = _v10ActiveWorkSelected;
        _bindings.Set("SettingsV10ActiveWorkDetailVisible", selected is not null);
        if (selected is not null)
        {
            _bindings.Set("SettingsV10ActiveWorkDetailTitle", selected.TaskTitle);
            _bindings.Set("SettingsV10ActiveWorkDetailState", selected.State + " · " + selected.StateBadge);
            _bindings.Set("SettingsV10ActiveWorkDetailLatest", selected.LatestActivityLine);
            _bindings.Set("SettingsV10ActiveWorkDetailInterruption", selected.Interrupted
                ? "Interrupted: " + (selected.InterruptionReason ?? selected.InterruptionKind ?? "selected resource unavailable") +
                  " · saved progress preserved"
                : "Selected resources are available.");
            _bindings.Set("SettingsV10ActiveWorkDetailWorkspace", selected.Workspace.Restored
                ? $"Workspace {selected.Workspace.WorkspaceId} · {selected.Workspace.SelectedPage} · draft preserved"
                : $"Workspace {selected.WorkId} · return to the owning app to reopen");
            _bindings.Set("SettingsV10ActiveWorkDetailDraft", string.IsNullOrWhiteSpace(selected.Workspace.Draft) ? "No draft" : selected.Workspace.Draft);
            _bindings.Set("SettingsV10ActiveWorkDetailPending", selected.PendingDecisions.Count == 0
                ? "No pending decisions"
                : "Pending decisions: " + string.Join(" · ", selected.PendingDecisions));
            _bindings.Set("SettingsV10ActiveWorkDetailPolicy", selected.ExecutionPolicyInEffect
                ? "Execution policy in effect: " + selected.ExecutionPolicy
                : "Execution policy recorded: " + selected.ExecutionPolicy);
        }
    }

    private void MaybeScheduleV10ActiveWorkLoad()
    {
        if (_category != "active-work" || V10ActiveWork is null || !_active || _work.IsRetiring)
        {
            _v10ActiveWorkLoaded = false;
            return;
        }
        if (_v10ActiveWorkLoaded || _v10ActiveWorkScheduled) return;
        _v10ActiveWorkScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10ActiveWorkScheduled = false;
            if (!_active || _work.IsRetiring || _category != "active-work" ||
                V10ActiveWork is null || _v10ActiveWorkLoaded) return;
            _v10ActiveWorkLoaded = true;
            _ = RunV10ActiveWorkActionAsync("SettingsV10ActiveWorkRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }
}
