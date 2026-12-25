using System.Threading;
using Haven.Application.Haven;

namespace HavenOS.Apps.Browse;

/// <summary>
/// Shared-control partition of the Browse/Haven workspace. The persistent Haven rail
/// exposes the genuine Home-owned model, notifications and profile controls. This
/// partial only wires those controls to the typed asynchronous gateway supplied by the
/// actual host. Shared opens are genuine retained operations: their real show/init/
/// account settlement is awaited and retained under the workspace's original-operation
/// ledger, so close joins actual faults/refusals rather than treating the open as an
/// instantaneous bool. A real fault is never turned into success: it is published as a
/// structured status and the original open task retains the fault so close joins it.
/// It never fabricates model/account/badge/usage state and never invokes inference.
/// </summary>
public sealed partial class BrowseNativeWorkspace
{
    private bool IsHavenSharedCommand(string command) => command is
        "9to1.Haven.OpenModel" or "9to1.Haven.OpenNotifications" or "9to1.Haven.OpenProfile"
        or "9to1.Haven.RefreshHostMenus" or "9to1.Browse.OpenWebAutomations";

    /// <summary>Runs one shared rail open as a retained original operation inside the same
    /// logical-driver invocation guard as ordinary commands, so a reentrant provider calling
    /// close cannot join its own in-flight action. The operation does not report success until
    /// the borrowed surface's real open has settled; a refused or failed open publishes its
    /// structured message and retains the original fault (never fabricates success).</summary>
    private async Task RunSharedOpenAsync(Task start, string command, object? parameter, CancellationToken token,
        CommandInvocation invocation)
    {
        var prior = LogicalDriver.Value; LogicalDriver.Value = invocation;
        try
        {
            await start; token.ThrowIfCancellationRequested();
            if (command == "9to1.Browse.RunPageCommand")
            {
                await RunPageCommandAsync(parameter, token);
                return;
            }
            if (command == "9to1.Haven.RefreshHostMenus")
            {
                if (_hostContext is IHavenHostMenusContext menus)
                    await RefreshV10HostMenusAsync(menus, "RefreshHostMenus", token);
                else
                {
                    _hostMenusOutcome = "V10 host menus owner is unavailable in this session.";
                    Changed();
                }
                return;
            }
            var context = _hostContext;
            HavenSharedOpenResult result;
            try
            {
                result = command switch
                {
                    "9to1.Haven.OpenModel" => context?.SharedControls is { } model
                        ? await model.OpenModelPickerAsync(token) : HavenSharedOpenResult.Denied,
                    "9to1.Haven.OpenNotifications" => context?.SharedControls is { } notifications
                        ? await notifications.OpenNotificationsAsync(token) : HavenSharedOpenResult.Denied,
                    "9to1.Haven.OpenProfile" => context?.SharedControls is { } profile
                        ? await profile.OpenProfileAsync(token) : HavenSharedOpenResult.Denied,
                    "9to1.Browse.OpenWebAutomations" => (context as IHavenProfileDataContext)?.Automations is { } automations
                        ? await automations.OpenAsync(token) : HavenSharedOpenResult.Denied,
                    _ => HavenSharedOpenResult.Refused("UnknownCommand", "Unknown shared control command.")
                };
            }
            catch (OperationCanceledException)
            {
                // Cancellation stays safe and is surfaced as a structured non-success status; it
                // is never reclassified as success and the open task completes without fault so
                // an accepted close can join an ignored-cancellation original.
                PublishSharedStatus("Cancelled", "The shared control open was cancelled.");
                return;
            }
            catch (Exception failure)
            {
                PublishSharedStatus("OpenFailed", failure.Message);
                throw; // retain the original fault so close joins it; never fabricate success
            }
            if (!result.Opened && !string.IsNullOrWhiteSpace(result.Message))
                PublishSharedStatus(result.Code ?? "Refused", result.Message);
        }
        finally
        {
            invocation.Active = false;
            LogicalDriver.Value = prior;
        }
    }

    private void PublishSharedStatus(string code, string message)
    {
        _status = code + ": " + message;
        Changed();
    }

    /// <summary>Surfaces a structured shared-panel command refusal (stale/malformed) from a
    /// borrowed shared surface to the rail status area. Genuine refusals are published, never
    /// silently swallowed as if the command succeeded.</summary>
    public void PublishSharedRefusal(string code, string message)
        => PublishSharedStatus(code, message);

    /// <summary>Publishes a model projection refresh to the real Browse consumer after the host
    /// recomputed the genuine selected model/provider/route/effort (initial compose, universal-picker
    /// change or panel close). The bindings read the snapshot live from <see cref="IHavenHostContext.ModelInfo"/>,
    /// so this only raises the bound-surface change notification; it never invents state.</summary>
    public void PublishModelProjectionChanged() => Changed();

    private bool? HavenSharedActionAvailable(string command) => command switch
    {
        "9to1.Haven.OpenModel" => _hostContext?.ModelSupported == true,
        "9to1.Haven.OpenNotifications" => _hostContext?.NotificationsSupported == true,
        "9to1.Haven.OpenProfile" => _hostContext?.ProfileSupported == true,
        "9to1.Haven.RefreshHostMenus" => _hostContext is IHavenHostMenusContext,
        _ => null
    };
}
