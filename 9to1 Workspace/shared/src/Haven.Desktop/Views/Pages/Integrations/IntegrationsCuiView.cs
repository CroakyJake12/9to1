using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Integrations;

internal sealed record IntegrationTabChip(string Key, string Label, bool Selected);
internal sealed record IntegrationPackageRow(string PackageId, string Name, string StateLabel, string Meta, bool Enabled, string ToggleLabel);
internal sealed record IntegrationServerRow(string ServerId, string Name, string StateLabel, string Meta, bool CanDisconnect);

/// <summary>Customer-facing Integrations &amp; Connectors drawer (R-0025 / V10-REQ-00534..00555).
/// Backed exclusively by canonical <see cref="V10IntegrationService"/>.</summary>
internal sealed partial class IntegrationsCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10IntegrationService? _service;
    private readonly CuiSceneHost _host;
    private IntegrationPackageRow[] _packages = [];
    private IntegrationServerRow[] _servers = [];
    private string _tab = "connectors";
    private string _status = "Manage Actions, Skills and external connectors.";
    private bool _busy;
    private bool _disposed;

    public IntegrationsCuiView(V10IntegrationService? service, DesktopConnectors? connectors = null)
    {
        _service = service;
        _connectors = connectors;
        if (_connectors == null) _tab = "packages";
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry);
        registry.BindAuthoredControl("connection-name", _ => _name);
        registry.BindAuthoredControl("connection-target", _ => _target);
        registry.BindAuthoredControl("connection-token", _ => _secret);
        registry.BindAuthoredControl("connection-input", _ => _input);
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened()
    {
        if (!_busy) ClearForm();
        _ = RefreshAsync();
    }
    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(IntegrationsCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Integrations.Manage.cui")
                ?? throw new InvalidDataException("The authored Integrations CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Integrations.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("intel.integration-management", "Integrations", "Integrations",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[Integrations] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[Integrations] could not start ({exception.GetType().Name}).");
            _status = "Integrations could not start. Reopen this window.";
            Notify();
        }
    }

    private IntegrationTabChip[] Tabs =>
    [
        new("connectors", "Connectors", _tab == "connectors"),
        new("packages", "Packages", _tab == "packages")
    ];

    public bool TrySetValue(string path, object? value)
    {
        if (path != "Links.Filter" || value is not string filter || _disposed || _busy) return false;
        if (_filter != filter)
        {
            _filter = filter;
            PropertyChanged?.Invoke(this, new("Links.Presets"));
            PropertyChanged?.Invoke(this, new("Links.Empty"));
        }
        return true;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Integrations.Status" => _status,
            "Integrations.Tabs" => Tabs,
            "Integrations.ShowPackages" => _tab == "packages",
            "Integrations.ShowConnectors" => _tab == "connectors",
            "Integrations.Packages" => _packages,
            "Integrations.NoPackages" => _packages.Length == 0,
            "Integrations.Servers" => _servers,
            "Integrations.NoServers" => _servers.Length == 0 && _connectors == null,
            "Integrations.CanRefresh" => !_busy && _service is not null && _page == "list",
            _ => ConnectorValue(path)
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (ConnectorItem(item, path, out value)) return true;
        if (item is IntegrationTabChip tab)
        {
            value = path switch { "Key" => tab.Key, "Label" => tab.Label, "Selected" => tab.Selected, _ => null };
            return value is not null;
        }
        if (item is IntegrationPackageRow pkg)
        {
            value = path switch { "PackageId" => pkg.PackageId, "Name" => pkg.Name, "StateLabel" => pkg.StateLabel, "Meta" => pkg.Meta, "ToggleLabel" => pkg.ToggleLabel, _ => null };
            return value is not null;
        }
        if (item is IntegrationServerRow srv)
        {
            value = path switch { "ServerId" => srv.ServerId, "Name" => srv.Name, "StateLabel" => srv.StateLabel, "Meta" => srv.Meta, "CanDisconnect" => srv.CanDisconnect, _ => null };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "int.close" or "int.tab" => !_busy,
        "connector.cancel" => _request is { IsCancellationRequested: false },
        _ when command.StartsWith("connector.", StringComparison.Ordinal) => _connectors != null && !_busy && !_disposed,
        "int.refresh" or "int.toggle-pkg" or "int.stop-server" => !_busy && _service is not null,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (IsActionAvailable(command) != true) return;
        if (command == "connector.cancel") { _request?.Cancel(); return; }
        if (command.StartsWith("connector.", StringComparison.Ordinal))
        { await DoConnectorAsync(command, parameter, token); return; }
        if (command == "int.close") { ClearForm(); CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (command == "int.tab" && parameter is string tab) { ClearForm(); _tab = tab; Overview(); Notify(); return; }
        if (command == "int.refresh") { await RefreshAsync(token); return; }
        if (_service is null) return;

        _busy = true;
        Notify();
        try
        {
            if (command == "int.toggle-pkg" && parameter is string packageId)
            {
                var current = _packages.FirstOrDefault(p => p.PackageId == packageId);
                var next = current is null || !current.Enabled;
                await _service.SetEnabledAsync(packageId, next, token);
                await RefreshCoreAsync(token);
                _status = next ? "Package enabled." : "Package disabled.";
            }
            else if (command == "int.stop-server" && parameter is string serverId)
            {
                await _service.StopConnectionAsync(serverId, "Disconnected by user", token);
                await RefreshCoreAsync(token);
                _status = "Connector disconnected.";
            }
        }
        catch (Exception ex) { _status = ex.Message; }
        finally { _busy = false; Notify(); }
    }

    private async Task RefreshAsync(CancellationToken token = default)
    {
        if (_service is null || _disposed || _busy) return;
        _busy = true;
        Notify();
        try { await RefreshCoreAsync(token); }
        catch (Exception ex) { _status = ex.Message; }
        finally { _busy = false; Notify(); }
    }

    private async Task RefreshCoreAsync(CancellationToken token)
    {
        if (_service is null) return;
        if (_connectors != null) _saved = await _connectors.Registry.ListForProfileAsync(_connectors.Owner, token);
        var pkgs = await _service.ListPackagesAsync(null, token);
        _packages = pkgs.Packages.Select(p =>
        {
            var enabled = p.Enabled;
            return new IntegrationPackageRow(p.PackageId, p.Name, p.LifecycleStateBadge,
                $"{p.TypeLabel} · v{p.ActiveVersion ?? p.InstalledVersion ?? p.Version}", enabled, enabled ? "Disable" : "Enable");
        }).ToArray();

        var srvs = await _service.ListServersAsync(null, null, token);
        _servers = srvs.Servers.Select(s =>
            new IntegrationServerRow(s.ServerId, s.Name, s.ConnectionState,
                $"{s.RoleLabel} · {s.Transport} · {s.AuthorisedScopes.Count} scope(s)",
                s.ConnectionState.ToLowerInvariant() is "connected" or "ready" or "degraded"))
            .ToArray();
        Overview();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _request?.Cancel();
        ClearForm();
        _host.Dispose();
    }
}
