using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Contextual agents. Lists canonical contextual-agent
/// runtime state and exposes activate/stop/close-host through the shared
/// IContextualAgentService. Capability grants, resource leases and durable work
/// references remain owned by the canonical platform services.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10ContextualAgentService? V10ContextualAgents { get; init; }
    private IReadOnlyList<ContextualAgentRuntimeView> _v10AgentItems = [];
    private ContextualAgentRuntimeView? _v10AgentSelected;
    private bool _v10AgentBusy;
    private bool _v10AgentLoaded;
    private bool _v10AgentScheduled;
    private string? _v10AgentMessage;

    private static bool IsV10AgentCommand(string command) => command is
        "SettingsV10AgentRefresh" or "SettingsV10AgentSelect" or
        "SettingsV10AgentActivate" or "SettingsV10AgentStop" or "SettingsV10AgentCloseHost";

    private bool V10AgentActionAvailable(string command)
    {
        if (_category != "contextual-agents" || V10ContextualAgents is null || !_active || _work.IsRetiring ||
            _unavailable || IsBusy || _v10AgentBusy) return false;
        return command switch
        {
            "SettingsV10AgentRefresh" => true,
            "SettingsV10AgentSelect" => _v10AgentItems.Count > 0,
            "SettingsV10AgentActivate" => _v10AgentSelected is { State: "installed" or "stopped" or "activation-failed" },
            "SettingsV10AgentStop" => _v10AgentSelected is { State: "active" },
            "SettingsV10AgentCloseHost" => _v10AgentItems.Count > 0,
            _ => false
        };
    }

    private Task RunV10AgentActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            var service = V10ContextualAgents ?? throw new InvalidOperationException("The V10 contextual-agent owner is unavailable.");
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10AgentBusy = true;
            _v10AgentMessage = null;
            RefreshV10AgentPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10AgentPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();
                if (command == "SettingsV10AgentSelect")
                {
                    if (parameter is string agentId)
                    {
                        var chosen = _v10AgentItems.FirstOrDefault(item => string.Equals(item.AgentId, agentId, StringComparison.Ordinal));
                        if (chosen is not null) _v10AgentSelected = chosen;
                    }
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            _v10AgentBusy = false;
                            RefreshV10AgentPresentation();
                        });
                    return;
                }
                if (command == "SettingsV10AgentRefresh")
                {
                    var items = await original.AwaitAsync(service.ListAsync(token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10AgentItems = items;
                        if (_v10AgentSelected is { } current)
                            _v10AgentSelected = items.FirstOrDefault(item => item.AgentId == current.AgentId);
                        if (_v10AgentSelected is null && items.Count > 0) _v10AgentSelected = items[0];
                        _v10AgentMessage = items.Count == 0 ? null
                            : $"{items.Count} contextual agent{(items.Count == 1 ? string.Empty : "s")}.";
                        RefreshV10AgentPresentation();
                    });
                    return;
                }
                if (command == "SettingsV10AgentCloseHost")
                {
                    var receipt = await original.AwaitAsync(service.CloseHostAsync(token));
                    var items = await original.AwaitAsync(service.ListAsync(token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10AgentItems = items;
                        _v10AgentSelected = _v10AgentSelected is { } current
                            ? items.FirstOrDefault(item => item.AgentId == current.AgentId)
                            : items.FirstOrDefault();
                        _v10AgentMessage = $"Closed host: stopped {receipt.StoppedAgents} agent(s); resources released; durable work preserved.";
                        RefreshV10AgentPresentation();
                    });
                    return;
                }
                var currentAgent = _v10AgentSelected ?? throw new InvalidOperationException("Choose a contextual agent first.");
                var updated = command == "SettingsV10AgentActivate"
                    ? await original.AwaitAsync(service.ActivateAsync(currentAgent, token))
                    : await original.AwaitAsync(service.StopAsync(currentAgent.AgentId, token));
                if (!original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10AgentSelected = updated;
                    _v10AgentItems = _v10AgentItems.Select(item => item.AgentId == updated.AgentId ? updated : item).ToArray();
                    _v10AgentMessage = updated.Message ?? "Contextual-agent state updated.";
                    RefreshV10AgentPresentation();
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10AgentMessage = "Contextual agent did not complete the request: " + failure.Message;
                        RefreshV10AgentPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10AgentBusy = false;
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshV10AgentPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10AgentPresentation);
                    });
                }
            }
        });

    private void RefreshV10AgentPresentation()
    {
        RefreshV10AgentBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10AgentBindings()
    {
        var visible = _category == "contextual-agents" && V10ContextualAgents is not null;
        _bindings.Set("SettingsV10AgentVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10AgentAvailable", false);
            _bindings.Set("SettingsV10AgentEmpty", false);
            _bindings.Set("SettingsV10AgentStatus", string.Empty);
            _bindings.Set("SettingsV10AgentRows", Array.Empty<object>());
            _bindings.Set("SettingsV10AgentDetailVisible", false);
            _bindings.Set("SettingsV10AgentEmptyMessage", string.Empty);
            _bindings.Set("SettingsV10AgentCanActivate", false);
            _bindings.Set("SettingsV10AgentCanStop", false);
            return;
        }
        _bindings.Set("SettingsV10AgentAvailable", _v10AgentItems.Count > 0);
        _bindings.Set("SettingsV10AgentEmpty", _v10AgentItems.Count == 0 && !_v10AgentBusy);
        _bindings.Set("SettingsV10AgentEmptyMessage",
            _v10AgentMessage ?? "No contextual agents are installed yet. Agents registered by Haven or an app appear here.");
        _bindings.Set("SettingsV10AgentStatus", _v10AgentMessage ??
            (_v10AgentBusy ? "Reading contextual agents…" : "Contextual agents are read from the shared Haven runtime."));
        _bindings.Set("SettingsV10AgentRows", _v10AgentItems.Select(item => (object)new Dictionary<string, object?>
        {
            ["Key"] = item.AgentId,
            ["Title"] = item.DisplayName,
            ["StateBadge"] = item.State,
            ["Latest"] = item.EntryPoint + " · version " + item.InstalledVersion,
            ["Selected"] = string.Equals(item.AgentId, _v10AgentSelected?.AgentId, StringComparison.Ordinal),
            ["Failure"] = string.IsNullOrWhiteSpace(item.FailureComponent) ? string.Empty
                : "Failed: " + item.FailureComponent + (string.IsNullOrWhiteSpace(item.FailureRemedy) ? string.Empty : " · " + item.FailureRemedy)
        }).ToArray());
        var selected = _v10AgentSelected;
        _bindings.Set("SettingsV10AgentDetailVisible", selected is not null);
        _bindings.Set("SettingsV10AgentCanActivate",
            selected is { State: "installed" or "stopped" or "activation-failed" } && !_v10AgentBusy);
        _bindings.Set("SettingsV10AgentCanStop", selected is { State: "active" } && !_v10AgentBusy);
        if (selected is not null)
        {
            _bindings.Set("SettingsV10AgentDetailTitle", selected.DisplayName);
            _bindings.Set("SettingsV10AgentDetailState", selected.State + " · installed " + selected.InstalledVersion +
                (selected.ActiveVersion is null ? string.Empty : " · active " + selected.ActiveVersion));
            _bindings.Set("SettingsV10AgentDetailEntry", selected.EntryPoint);
            _bindings.Set("SettingsV10AgentDetailWorkspace", "Workspace " + (selected.ActiveWorkspaceId ?? selected.InstalledWorkspaceId));
            _bindings.Set("SettingsV10AgentDetailCapabilities",
                "Declared: " + (selected.DeclaredCapabilities.Count == 0 ? "none" : string.Join(", ", selected.DeclaredCapabilities)) +
                " · Granted: " + (selected.GrantedCapabilities.Count == 0 ? "none" : string.Join(", ", selected.GrantedCapabilities)));
            _bindings.Set("SettingsV10AgentDetailLease", selected.LeaseId is null
                ? "No active resource lease"
                : "Lease " + selected.LeaseId + (selected.AllocatedResources.Count == 0 ? string.Empty : " · " + string.Join(", ", selected.AllocatedResources)));
            _bindings.Set("SettingsV10AgentDetailWork", selected.DurableWorkRefs.Count == 0
                ? "No durable work references"
                : "Durable work: " + string.Join(" · ", selected.DurableWorkRefs));
            _bindings.Set("SettingsV10AgentDetailFailure", string.IsNullOrWhiteSpace(selected.FailureComponent)
                ? "No failure recorded."
                : "Failure: " + selected.FailureComponent + (string.IsNullOrWhiteSpace(selected.FailureRemedy) ? string.Empty : " · Remedy: " + selected.FailureRemedy));
        }
    }

    private void MaybeScheduleV10AgentLoad()
    {
        if (_category != "contextual-agents" || V10ContextualAgents is null || !_active || _work.IsRetiring)
        {
            _v10AgentLoaded = false;
            return;
        }
        if (_v10AgentLoaded || _v10AgentScheduled) return;
        _v10AgentScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10AgentScheduled = false;
            if (!_active || _work.IsRetiring || _category != "contextual-agents" ||
                V10ContextualAgents is null || _v10AgentLoaded) return;
            _v10AgentLoaded = true;
            _ = RunV10AgentActionAsync("SettingsV10AgentRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }
}
