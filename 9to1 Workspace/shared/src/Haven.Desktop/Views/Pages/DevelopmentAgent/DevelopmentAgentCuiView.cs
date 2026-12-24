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

namespace Haven.Desktop.Views.Pages.DevelopmentAgent;

internal sealed record DevPermissionChip(string Key, string Label, bool Selected);

/// <summary>Customer-facing Development Agent companion (R-0022 / V10-REQ-00528..00531).
/// Backed exclusively by canonical <see cref="V10DevelopmentAgentService"/>.</summary>
internal sealed class DevelopmentAgentCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10DevelopmentAgentService? _service;
    private readonly CuiSceneHost _host;
    private string _contextId = string.Empty;
    private string _permission = "ask";
    private string _detailHeading = string.Empty;
    private string _detailBody = string.Empty;
    private string _status = "Open a Build, Code, Sites or Stacks project to bind the development agent.";
    private bool _busy;
    private bool _disposed;

    public DevelopmentAgentCuiView(V10DevelopmentAgentService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(DevelopmentAgentCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Development.Agent.cui")
                ?? throw new InvalidDataException("The authored Development agent CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "DevelopmentAgent.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("dev.contextual-agent", "Development agent", "Dev Agent",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[DevelopmentAgent] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[DevelopmentAgent] {exception}");
            _status = "Development agent could not start: " + exception.Message;
            Notify();
        }
    }

    private DevPermissionChip[] Permissions =>
    [
        new("ask", "Ask before edits", _permission == "ask"),
        new("review", "Review diffs", _permission == "review"),
        new("read", "Read only", _permission == "read")
    ];

    private bool CanInspect => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_contextId);

    public bool TrySetValue(string path, object? value) => false;

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "DevAgent.Status" => _status,
            "DevAgent.Permissions" => Permissions,
            "DevAgent.ContextSummary" => string.IsNullOrWhiteSpace(_contextId)
                ? "No active development context attached yet. Start from a saved project in Build to inspect placement, design inputs and write boundaries."
                : $"Active context: {_contextId}",
            "DevAgent.CanInspect" => CanInspect,
            "DevAgent.HasDetail" => !string.IsNullOrEmpty(_detailHeading),
            "DevAgent.DetailHeading" => _detailHeading,
            "DevAgent.DetailBody" => _detailBody,
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is DevPermissionChip chip)
        {
            value = path switch { "Key" => chip.Key, "Label" => chip.Label, "Selected" => chip.Selected, _ => null };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "devagent.close" or "devagent.set-permission" => true,
        "devagent.open-placement" or "devagent.open-design" or "devagent.open-spaces" => CanInspect,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "devagent.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (command == "devagent.set-permission" && parameter is string mode)
        {
            _permission = mode;
            if (CanInspect && _service is not null)
            {
                try
                {
                    await _service.SelectAgentPermissionLevelAsync(_contextId, mode, token);
                    _status = $"Approval mode updated to {mode}.";
                }
                catch (Exception ex) { _status = ex.Message; }
            }
            else
            {
                _status = $"Default approval mode set to {mode} for the next project session.";
            }
            Notify();
            return;
        }
        if (_service is null || !CanInspect) return;

        _busy = true;
        Notify();
        try
        {
            if (command == "devagent.open-placement")
            {
                var placement = await _service.OpenAgentPlacementAsync(_contextId, token);
                _detailHeading = "PLACEMENT";
                _detailBody = placement.Message;
                _status = "Placement details loaded.";
            }
            else if (command == "devagent.open-design")
            {
                var design = await _service.OpenDesignInputsAsync(_contextId, token);
                _detailHeading = "DESIGN INPUTS";
                _detailBody = design.Message;
                _status = "Design inputs loaded.";
            }
            else if (command == "devagent.open-spaces")
            {
                var spaces = await _service.OpenInSpacesAsync(_contextId, token);
                _detailHeading = "SPACES CONTINUATION";
                _detailBody = spaces.Message;
                _status = "Continued in Spaces.";
            }
        }
        catch (Exception ex) { _status = ex.Message; }
        finally { _busy = false; Notify(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
