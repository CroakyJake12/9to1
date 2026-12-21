using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Scheduled work. Reads and manages canonical scheduled-work
/// records and the Repeat detail through the shared IScheduledWorkService. Every
/// state, scheduler acknowledgement, check result, next check and recovery
/// decision is owned by the canonical service; this page owns only input drafts,
/// selection and presentation bindings.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10ScheduledWorkService? V10ScheduledWork { get; init; }
    private readonly TextBox _v10ScheduleWorkId = new() { Name = "home-settings-v10-scheduled-work-id" };
    private readonly TextBox _v10ScheduleObjective = new() { Name = "home-settings-v10-scheduled-objective" };
    private readonly TextBox _v10ScheduleTriggerKind = new() { Name = "home-settings-v10-scheduled-trigger-kind" };
    private readonly TextBox _v10ScheduleTrigger = new() { Name = "home-settings-v10-scheduled-trigger" };
    private readonly TextBox _v10ScheduleTimezone = new() { Name = "home-settings-v10-scheduled-timezone" };
    private readonly TextBox _v10ScheduleLocation = new() { Name = "home-settings-v10-scheduled-location" };
    private readonly TextBox _v10ScheduleNextCheck = new() { Name = "home-settings-v10-scheduled-next-check" };
    private readonly TextBox _v10RepeatTarget = new() { Name = "home-settings-v10-repeat-target" };
    private readonly TextBox _v10RepeatInterval = new() { Name = "home-settings-v10-repeat-interval" };
    private readonly TextBox _v10RepeatWork = new() { Name = "home-settings-v10-repeat-work" };
    private readonly TextBox _v10RepeatObserved = new() { Name = "home-settings-v10-repeat-observed" };
    private readonly TextBox _v10RepeatAction = new() { Name = "home-settings-v10-repeat-action" };
    private ScheduledWorkManagementView? _v10ScheduleRecord;
    private RepeatDetailView? _v10RepeatDetail;
    private bool _v10ScheduleWorkBusy;
    private string? _v10ScheduleWorkMessage;

    private static bool IsV10ScheduledWorkCommand(string command) => command is
        "SettingsV10ScheduledWorkRefresh" or "SettingsV10ScheduledWorkOpen" or
        "SettingsV10ScheduledWorkRegister" or "SettingsV10ScheduledWorkAcknowledge" or
        "SettingsV10ScheduledWorkPause" or "SettingsV10ScheduledWorkResume" or
        "SettingsV10ScheduledWorkStop" or "SettingsV10ScheduledWorkRepeatSave" or
        "SettingsV10ScheduledWorkRepeatStart" or "SettingsV10ScheduledWorkRepeatCheck" or
        "SettingsV10ScheduledWorkRepeatStop";

    private void RegisterV10ScheduledWorkControls()
    {
        var inputs = new (string Id, TextBox Input, string Name)[]
        {
            ("home-settings-v10-scheduled-work-id", _v10ScheduleWorkId, "Scheduled work identity"),
            ("home-settings-v10-scheduled-objective", _v10ScheduleObjective, "Scheduled work objective"),
            ("home-settings-v10-scheduled-trigger-kind", _v10ScheduleTriggerKind, "Scheduled work trigger kind"),
            ("home-settings-v10-scheduled-trigger", _v10ScheduleTrigger, "Scheduled work trigger or interval"),
            ("home-settings-v10-scheduled-timezone", _v10ScheduleTimezone, "Scheduled work timezone"),
            ("home-settings-v10-scheduled-location", _v10ScheduleLocation, "Scheduled work execution location"),
            ("home-settings-v10-scheduled-next-check", _v10ScheduleNextCheck, "Scheduled work next check"),
            ("home-settings-v10-repeat-target", _v10RepeatTarget, "Repeat monitoring target"),
            ("home-settings-v10-repeat-interval", _v10RepeatInterval, "Repeat interval in minutes"),
            ("home-settings-v10-repeat-work", _v10RepeatWork, "Repeat conditional work"),
            ("home-settings-v10-repeat-observed", _v10RepeatObserved, "Check now observed result"),
            ("home-settings-v10-repeat-action", _v10RepeatAction, "Check now applicable action")
        };
        foreach (var (id, input, name) in inputs)
        {
            AutomationProperties.SetName(input, name);
            input.TextChanged += (_, _) => { if (_category == "scheduled-work") RefreshV10ScheduledWorkBindings(); };
            _loader.BindAuthoredControl(id, _ => input);
        }
    }

    private string V10ScheduleWorkIdText => _v10ScheduleWorkId.Text?.Trim() ?? string.Empty;

    private bool V10ScheduledWorkRegistrationFilled()
    {
        static bool Has(TextBox input) => !string.IsNullOrWhiteSpace(input.Text);
        return Has(_v10ScheduleWorkId) && Has(_v10ScheduleObjective) && Has(_v10ScheduleTriggerKind) &&
            Has(_v10ScheduleTrigger) && Has(_v10ScheduleTimezone) && Has(_v10ScheduleLocation) &&
            Has(_v10ScheduleNextCheck);
    }

    private bool V10ScheduledWorkActionAvailable(string command)
    {
        if (_category != "scheduled-work" || V10ScheduledWork is null || !_active || _work.IsRetiring ||
            _unavailable || IsBusy || _v10ScheduleWorkBusy) return false;
        return command switch
        {
            "SettingsV10ScheduledWorkRefresh" or "SettingsV10ScheduledWorkRegister" => true,
            "SettingsV10ScheduledWorkOpen" => V10ScheduleWorkIdText.Length > 0,
            "SettingsV10ScheduledWorkAcknowledge" => _v10ScheduleRecord is { State: "configured-inactive" },
            "SettingsV10ScheduledWorkPause" => _v10ScheduleRecord is { State: "active" },
            "SettingsV10ScheduledWorkResume" => _v10ScheduleRecord is { State: "paused" },
            "SettingsV10ScheduledWorkStop" => _v10ScheduleRecord is { State: "active" or "paused" },
            "SettingsV10ScheduledWorkRepeatSave" => _v10RepeatDetail is not null &&
                _v10RepeatDetail.WorkId.Length > 0 &&
                !string.IsNullOrWhiteSpace(_v10RepeatTarget.Text) &&
                int.TryParse(_v10RepeatInterval.Text?.Trim(), out var minutes) && minutes > 0 &&
                !string.IsNullOrWhiteSpace(_v10RepeatWork.Text),
            "SettingsV10ScheduledWorkRepeatStart" => _v10RepeatDetail is not null && _v10RepeatDetail.ScheduleState != "Stopped",
            "SettingsV10ScheduledWorkRepeatCheck" => _v10RepeatDetail is { ScheduleState: "Active" } &&
                !string.IsNullOrWhiteSpace(_v10RepeatObserved.Text),
            "SettingsV10ScheduledWorkRepeatStop" => _v10RepeatDetail is not null &&
                _v10RepeatDetail.ScheduleState != "Stopped",
            _ => false
        };
    }

    private Task RunV10ScheduledWorkActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            var service = V10ScheduledWork ??
                throw new InvalidOperationException("The V10 scheduled-work owner is unavailable.");
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10ScheduleWorkBusy = true;
            _v10ScheduleWorkMessage = null;
            RefreshV10ScheduledWorkPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10ScheduledWorkPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();

                var workId = V10ScheduleWorkIdText;
                if (_v10ScheduleRecord is { } currentRecord && workId.Length == 0)
                    workId = currentRecord.WorkId;

                ScheduledWorkManagementView? record = _v10ScheduleRecord;
                RepeatDetailView? repeat = _v10RepeatDetail;
                string message;
                if (command == "SettingsV10ScheduledWorkRegister")
                {
                    var registered = await original.AwaitAsync(service.RegisterAsync(new ScheduledWorkRegisterRequest(
                        V10ScheduleWorkIdText,
                        _v10ScheduleObjective.Text?.Trim() ?? string.Empty,
                        _v10ScheduleTriggerKind.Text?.Trim() ?? string.Empty,
                        _v10ScheduleTrigger.Text?.Trim() ?? string.Empty,
                        _v10ScheduleTimezone.Text?.Trim() ?? string.Empty,
                        _v10ScheduleLocation.Text?.Trim() ?? string.Empty,
                        _v10ScheduleNextCheck.Text?.Trim() ?? string.Empty), token));
                    record = registered;
                    repeat = string.Equals(registered.TriggerKind, "repeat", StringComparison.OrdinalIgnoreCase)
                        ? await original.AwaitAsync(service.OpenRepeatDetailAsync(registered.WorkId, token))
                        : null;
                    message = registered.Message;
                }
                else if (command == "SettingsV10ScheduledWorkRefresh" ||
                    command == "SettingsV10ScheduledWorkOpen")
                {
                    if (string.IsNullOrWhiteSpace(workId))
                        throw new InvalidOperationException("Enter a scheduled work ID to open.");
                    var opened = await original.AwaitAsync(service.OpenAsync(workId, token));
                    record = opened;
                    repeat = string.Equals(opened.TriggerKind, "repeat", StringComparison.OrdinalIgnoreCase)
                        ? await original.AwaitAsync(service.OpenRepeatDetailAsync(opened.WorkId, token))
                        : null;
                    message = opened.Message;
                }
                else if (command is "SettingsV10ScheduledWorkRepeatSave" or
                    "SettingsV10ScheduledWorkRepeatStart" or "SettingsV10ScheduledWorkRepeatCheck" or
                    "SettingsV10ScheduledWorkRepeatStop")
                {
                    if (record is null || repeat is null)
                        throw new InvalidOperationException("Open a Repeat schedule before using Repeat controls.");
                    if (command == "SettingsV10ScheduledWorkRepeatSave")
                    {
                        if (!int.TryParse(_v10RepeatInterval.Text?.Trim(), NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out var minutes))
                            throw new InvalidOperationException("Enter a positive interval in minutes.");
                        repeat = await original.AwaitAsync(service.SaveRepeatSettingsAsync(record.WorkId,
                            _v10RepeatTarget.Text?.Trim() ?? string.Empty, minutes,
                            _v10RepeatWork.Text?.Trim() ?? string.Empty, token));
                    }
                    else if (command == "SettingsV10ScheduledWorkRepeatStart")
                    {
                        repeat = await original.AwaitAsync(service.StartRepeatScheduleAsync(record.WorkId, token));
                    }
                    else if (command == "SettingsV10ScheduledWorkRepeatCheck")
                    {
                        repeat = await original.AwaitAsync(service.CheckRepeatNowAsync(record.WorkId,
                            _v10RepeatObserved.Text?.Trim() ?? string.Empty,
                            string.IsNullOrWhiteSpace(_v10RepeatAction.Text) ? null : _v10RepeatAction.Text!.Trim(),
                            token));
                    }
                    else
                    {
                        repeat = await original.AwaitAsync(service.StopRepeatScheduleAsync(record.WorkId, token));
                    }
                    record = await original.AwaitAsync(service.OpenAsync(record.WorkId, token));
                    message = repeat.Message;
                }
                else
                {
                    if (record is null)
                        throw new InvalidOperationException("Open or register scheduled work before using management controls.");
                    var updated = command switch
                    {
                        "SettingsV10ScheduledWorkAcknowledge" =>
                            await original.AwaitAsync(service.AcknowledgeAsync(record.WorkId, token)),
                        "SettingsV10ScheduledWorkPause" =>
                            await original.AwaitAsync(service.PauseAsync(record.WorkId, token)),
                        "SettingsV10ScheduledWorkResume" =>
                            await original.AwaitAsync(service.ResumeAsync(record.WorkId, token)),
                        "SettingsV10ScheduledWorkStop" =>
                            await original.AwaitAsync(service.StopAsync(record.WorkId, token)),
                        _ => throw new InvalidOperationException("Unknown scheduled-work action.")
                    };
                    record = updated;
                    repeat = string.Equals(updated.TriggerKind, "repeat", StringComparison.OrdinalIgnoreCase)
                        ? await original.AwaitAsync(service.OpenRepeatDetailAsync(updated.WorkId, token))
                        : null;
                    message = updated.Message;
                }

                if (!original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10ScheduleRecord = record;
                    _v10RepeatDetail = repeat;
                    _v10ScheduleWorkMessage = message;
                    if (record is not null)
                    {
                        _v10ScheduleWorkId.Text = record.WorkId;
                        _v10ScheduleObjective.Text = record.Objective;
                        _v10ScheduleTriggerKind.Text = record.TriggerKind;
                        _v10ScheduleTrigger.Text = record.TriggerOrInterval;
                        _v10ScheduleTimezone.Text = record.Timezone;
                        _v10ScheduleLocation.Text = record.ExecutionLocation;
                        _v10ScheduleNextCheck.Text = record.NextCheck ?? string.Empty;
                    }
                    if (repeat is not null)
                    {
                        if (!string.IsNullOrEmpty(repeat.MonitoringTarget)) _v10RepeatTarget.Text = repeat.MonitoringTarget;
                        if (repeat.IntervalMinutes > 0)
                            _v10RepeatInterval.Text = repeat.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(repeat.ConditionalWork)) _v10RepeatWork.Text = repeat.ConditionalWork;
                    }
                    RefreshV10ScheduledWorkPresentation();
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10ScheduleWorkMessage = "Scheduled work did not complete the request: " + failure.Message;
                        RefreshV10ScheduledWorkPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10ScheduleWorkBusy = false;
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshV10ScheduledWorkPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10ScheduledWorkPresentation);
                    });
                }
            }
        });

    private void RefreshV10ScheduledWorkPresentation()
    {
        RefreshV10ScheduledWorkBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10ScheduledWorkBindings()
    {
        var visible = _category == "scheduled-work" && V10ScheduledWork is not null;
        _bindings.Set("SettingsV10ScheduledWorkVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10ScheduledWorkStatus", string.Empty);
            _bindings.Set("SettingsV10ScheduledWorkCanOpen", false);
            _bindings.Set("SettingsV10ScheduledWorkDetailVisible", false);
            _bindings.Set("SettingsV10ScheduledWorkResultRows", Array.Empty<object>());
            _bindings.Set("SettingsV10RepeatVisible", false);
            _bindings.Set("SettingsV10RepeatCheckRows", Array.Empty<object>());
            _bindings.Set("SettingsV10ScheduledWorkCanAcknowledge", false);
            _bindings.Set("SettingsV10ScheduledWorkCanPause", false);
            _bindings.Set("SettingsV10ScheduledWorkCanResume", false);
            _bindings.Set("SettingsV10ScheduledWorkCanStop", false);
            _bindings.Set("SettingsV10RepeatCanSave", false);
            _bindings.Set("SettingsV10RepeatCanStart", false);
            _bindings.Set("SettingsV10RepeatCanCheck", false);
            _bindings.Set("SettingsV10RepeatCanStop", false);
            return;
        }

        _bindings.Set("SettingsV10ScheduledWorkStatus", _v10ScheduleWorkMessage ??
            (_v10ScheduleWorkBusy ? "Updating scheduled work…" :
                "Enter a schedule identity to open existing work or fill the fields to register a new record."));
        _bindings.Set("SettingsV10ScheduledWorkCanOpen", V10ScheduleWorkIdText.Length > 0);
        var record = _v10ScheduleRecord;
        _bindings.Set("SettingsV10ScheduledWorkDetailVisible", record is not null);
        if (record is not null)
        {
            _bindings.Set("SettingsV10ScheduledWorkDetailTitle", record.Objective);
            _bindings.Set("SettingsV10ScheduledWorkDetailState", StateBadge(record.State));
            _bindings.Set("SettingsV10ScheduledWorkDetailIdentity", "Identity: " + record.WorkId);
            _bindings.Set("SettingsV10ScheduledWorkDetailObjective", "Objective: " + record.Objective);
            _bindings.Set("SettingsV10ScheduledWorkDetailTrigger",
                "Trigger: " + record.TriggerOrInterval + " (" + record.TriggerKind + ")");
            _bindings.Set("SettingsV10ScheduledWorkDetailTimezone", "Timezone: " + record.Timezone);
            _bindings.Set("SettingsV10ScheduledWorkDetailLocation", "Execution location: " + record.ExecutionLocation);
            _bindings.Set("SettingsV10ScheduledWorkDetailNextCheck",
                "Next check: " + (record.NextCheck ?? "None"));
            _bindings.Set("SettingsV10ScheduledWorkDetailLastOutcome",
                "Last outcome: " + (record.LastOutcome ?? "No check recorded yet"));
            _bindings.Set("SettingsV10ScheduledWorkDetailScheduler", record.SchedulerAcknowledged
                ? "Scheduler acknowledged · active scheduling is registered"
                : "Configured inactive — waiting for scheduler acknowledgement");
            _bindings.Set("SettingsV10ScheduledWorkDetailFlags",
                record.PreventsNewChecks ? "Prevents new checks" : "Eligible scheduling" +
                (record.CancelsFutureChecks ? " · cancels future checks" : " · future checks not cancelled"));
            _bindings.Set("SettingsV10ScheduledWorkDetailMessage", record.Message);
            _bindings.Set("SettingsV10ScheduledWorkResultRows", record.Results.Select(result =>
                (object)new Dictionary<string, object?>
                {
                    ["Key"] = result.CheckId,
                    ["Outcome"] = "Outcome: " + result.Outcome,
                    ["Detail"] = result.Detail ?? string.Empty,
                    ["Time"] = result.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)
                }).ToArray());
        }
        _bindings.Set("SettingsV10ScheduledWorkCanAcknowledge", record is { State: "configured-inactive" });
        _bindings.Set("SettingsV10ScheduledWorkCanPause", record is { State: "active" });
        _bindings.Set("SettingsV10ScheduledWorkCanResume", record is { State: "paused" });
        _bindings.Set("SettingsV10ScheduledWorkCanStop", record is { State: "active" or "paused" });

        var repeat = _v10RepeatDetail;
        _bindings.Set("SettingsV10RepeatVisible", repeat is not null);
        if (repeat is not null)
        {
            _bindings.Set("SettingsV10RepeatTarget", string.IsNullOrWhiteSpace(repeat.MonitoringTarget)
                ? "Monitoring target not configured" : "Monitoring target: " + repeat.MonitoringTarget);
            _bindings.Set("SettingsV10RepeatIntervalLabel", "Interval: " + repeat.IntervalLabel);
            _bindings.Set("SettingsV10RepeatWork", string.IsNullOrWhiteSpace(repeat.ConditionalWork)
                ? "Conditional work not configured" : "Conditional work: " + repeat.ConditionalWork);
            _bindings.Set("SettingsV10RepeatStateLine", "Schedule state: " + repeat.ScheduleState +
                " · " + repeat.RecentChecks.Count + " recorded check" +
                (repeat.RecentChecks.Count == 1 ? string.Empty : "s"));
            _bindings.Set("SettingsV10RepeatSleepState", repeat.Sleeping
                ? "Sleeping until the next scheduled check" : "Not sleeping");
            _bindings.Set("SettingsV10RepeatNextCheck", "Next check: " + (repeat.NextCheck ?? "None"));
            _bindings.Set("SettingsV10RepeatLastCheck", "Last check: " + (repeat.LastCheckAt ?? "No check recorded yet"));
            _bindings.Set("SettingsV10RepeatLastObserved", "Last observed result: " +
                (repeat.LastObservedResult ?? "No check recorded yet"));
            _bindings.Set("SettingsV10RepeatMessage", repeat.Message);
            _bindings.Set("SettingsV10RepeatHistoryText", string.Join("\n\n",
                repeat.RecentChecks.Select(check => "▍ " + check.ObservedResult + "\n  " +
                    check.ApplicableAction + "\n  " + check.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))));
            _bindings.Set("SettingsV10RepeatCheckRows", repeat.RecentChecks.Select(check =>
                (object)new Dictionary<string, object?>
                {
                    ["Key"] = check.CheckId,
                    ["ObservedResult"] = check.ObservedResult,
                    ["ApplicableAction"] = check.ApplicableAction,
                    ["Time"] = check.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)
                }).ToArray());
        }
        else
        {
            _bindings.Set("SettingsV10RepeatCheckRows", Array.Empty<object>());
        }
        _bindings.Set("SettingsV10RepeatCanSave", repeat is not null &&
            !string.IsNullOrWhiteSpace(_v10RepeatTarget.Text) &&
            int.TryParse(_v10RepeatInterval.Text?.Trim(), out var saveMinutes) && saveMinutes > 0 &&
            !string.IsNullOrWhiteSpace(_v10RepeatWork.Text));
        _bindings.Set("SettingsV10RepeatCanStart", repeat is not null && repeat.ScheduleState != "Stopped");
        _bindings.Set("SettingsV10RepeatCanCheck", repeat is { ScheduleState: "Active" } &&
            !string.IsNullOrWhiteSpace(_v10RepeatObserved.Text));
        _bindings.Set("SettingsV10RepeatCanStop", repeat is not null && repeat.ScheduleState != "Stopped");
    }

    private static string StateBadge(string state) => state switch
    {
        "configured-inactive" => "Configured inactive",
        "active" => "Active",
        "paused" => "Paused",
        "stopped" => "Stopped",
        _ => state
    };

    private void MaybeScheduleV10ScheduledWorkLoad()
    {
        // The panel opens on the real open/register form. No canonical list
        // operation exists; Refresh/Open reads the record selected by its ID.
    }
}
