using Avalonia.Threading;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Projects the canonical V10 Sandbox page links into Settings. Opening a destination
/// is a view navigation only; it creates no sandbox lease or test admission.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10SandboxSettingsService? V10Sandbox { get; init; }
    private bool _v10SandboxLoaded, _v10SandboxScheduled, _v10SandboxBusy;
    private V10SandboxPageView? _v10SandboxPage;
    private string _v10SandboxStatus = string.Empty;

    private static bool IsV10SandboxCommand(string command) =>
        command is "SettingsV10SandboxRefresh" or "SettingsV10SandboxOpen";

    private bool V10SandboxActionAvailable(string command)
    {
        if (_category != "security-sandbox" || V10Sandbox is null || !_active || IsAlive == false || _work.IsRetiring)
            return false;
        return command switch
        {
            "SettingsV10SandboxRefresh" => !_v10SandboxBusy,
            "SettingsV10SandboxOpen" => !_v10SandboxBusy && _v10SandboxPage is not null,
            _ => false
        };
    }

    private void RefreshV10SandboxBindings()
    {
        var visible = _category == "security-sandbox" && V10Sandbox is not null;
        _bindings.Set("SettingsV10SandboxVisible", visible);
        _bindings.Set("SettingsV10SandboxMessage", _v10SandboxPage?.Message ??
            (_v10SandboxBusy ? "Reading sandbox boundaries…" : "Sandbox destination links are not loaded yet."));
        _bindings.Set("SettingsV10SandboxStatus", _v10SandboxStatus);
        _bindings.Set("SettingsV10SandboxCanRefresh", visible && !_v10SandboxBusy);
        _bindings.Set("SettingsV10SandboxRows", visible && _v10SandboxPage is not null
            ? _v10SandboxPage.DestinationLinks.Select(link => new Dictionary<string, object?>
            {
                ["Key"] = link.Key,
                ["Label"] = link.Label,
                ["Description"] = link.Description,
                ["OpensDestinationOnly"] = link.OpensDestinationOnly
            }).ToArray()
            : Array.Empty<object>());
        _bindings.Set("SettingsV10SandboxBoundarySummary", visible && _v10SandboxPage is not null
            ? "Supported boundaries: " + string.Join(", ", _v10SandboxPage.SupportedBoundaries) +
              (string.IsNullOrWhiteSpace(_v10SandboxPage.SelectedBoundary) ? string.Empty : " · selected " + _v10SandboxPage.SelectedBoundary)
            : string.Empty);
    }

    private void MaybeScheduleV10SandboxLoad()
    {
        if (_category != "security-sandbox" || V10Sandbox is null || !_active || _work.IsRetiring)
        {
            _v10SandboxLoaded = false;
            return;
        }
        if (_v10SandboxLoaded || _v10SandboxScheduled) return;
        _v10SandboxScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10SandboxScheduled = false;
            if (!_active || _work.IsRetiring || _category != "security-sandbox" ||
                V10Sandbox is null || _v10SandboxLoaded) return;
            _v10SandboxLoaded = true;
            _ = RunV10SandboxActionAsync("SettingsV10SandboxRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }

    private Task RunV10SandboxActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            if (V10Sandbox is not { } service) return;
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            if (command == "SettingsV10SandboxOpen")
            {
                if (parameter is not string destination || string.IsNullOrWhiteSpace(destination)) return;
                await OpenV10SandboxDestinationAsync(original, destination, token).ConfigureAwait(true);
                return;
            }
            _v10SandboxBusy = true;
            _v10SandboxStatus = "Reading sandbox destinations…";
            RefreshV10SandboxBindings();
            _loader.RefreshBindings();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)).ConfigureAwait(true)) return;
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();
                var page = await original.AwaitAsync(service.InspectAsync(token)).ConfigureAwait(true);
                if (!original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10SandboxPage = page;
                    _v10SandboxStatus = page.DestinationLinks.Count == 0
                        ? "No sandbox destinations are available."
                        : "Opening a destination shows the existing permission view; it does not create a sandbox or activate a test.";
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                        _v10SandboxStatus = "Sandbox destinations could not be read: " + failure.Message);
            }
            finally
            {
                _v10SandboxBusy = false;
                if (_active && IsAlive && original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() => { RefreshV10SandboxBindings(); _loader.RefreshBindings(); });
            }
        });

    private async Task OpenV10SandboxDestinationAsync(DesktopOriginalWorkLifetime.Original original,
        string destination, CancellationToken token)
    {
        if (_v10SandboxPage?.DestinationLinks.Any(link => link.Key == destination) != true) return;
        if (!await original.AwaitAsync(IsAdmittedAsync(token)).ConfigureAwait(true)) return;
        if (!original.IsAcceptedPublicationCurrent) return;
        token.ThrowIfCancellationRequested();
        string? status = null;
        switch (destination)
        {
            case "agent-test-permissions":
            case "shared-permission-registry":
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10SandboxStatus = destination == "shared-permission-registry"
                        ? "Opened the shared Permissions & trust registry."
                        : "Opened Permissions & trust for agent test permissions.";
                    SelectCategory("security-permissions");
                });
                return;
            case "command-review":
                if (NavigateContentAsync is not null)
                {
                    var address = AppContentAddress.Parse("9to1://terminal");
                    var opened = await original.AwaitAsync(NavigateContentAsync(address, token)).ConfigureAwait(true);
                    status = opened ? "Opened Terminal for command review." : "Haven could not open Terminal right now.";
                }
                else status = "Command review is available in the Terminal app from Home.";
                break;
            case "virtual-device":
                if (NavigateContentAsync is not null)
                {
                    var address = AppContentAddress.Parse("9to1://virtual-device");
                    var opened = await original.AwaitAsync(NavigateContentAsync(address, token)).ConfigureAwait(true);
                    status = opened ? "Opened Virtual Device." : "Virtual Device is not available in this workspace.";
                }
                else status = "Virtual Device is available from the Home app launcher.";
                break;
            default:
                status = "This sandbox destination is not available in this workspace.";
                break;
        }
        if (status is not null && original.IsAcceptedPublicationCurrent)
            original.RunAcceptedPublicationCallback(() =>
            {
                _v10SandboxStatus = status;
                RefreshV10SandboxBindings();
                _loader.RefreshBindings();
            });
    }
}
