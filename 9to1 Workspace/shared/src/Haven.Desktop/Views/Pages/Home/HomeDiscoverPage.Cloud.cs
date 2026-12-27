using Avalonia.Controls;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class HomeDiscoverPage
{
    private DesktopCloudModels? _cloud;
    private readonly TextBox _cloudAddress = new() { IsUndoEnabled = false, MaxLength = 1024 };
    private readonly TextBox _cloudKey = new() { PasswordChar = '•', RevealPassword = false, IsUndoEnabled = false, MaxLength = 4096 };
    private string _cloudId = "openai-compatible";
    private bool _cloudBusy, _forget;
    private int _cloudGeneration;

    internal HomeDiscoverPage WithCloudModels(DesktopCloudModels models)
    {
        _cloud = models;
        _bindings.Set("models.cloudAvailable", true);
        return this;
    }

    private void ClearCloudInput()
    {
        _cloudKey.Text = "";
        _cloudKey.RevealPassword = false;
        _forget = false;
        _cloudGeneration++;
    }

    private async Task CloudActionAsync(string command, CancellationToken ct)
    {
        if (_cloud is null || _cloudBusy || _view != "catalogue") return;
        if (command != "models.catalogue-cloud" && _catalogueSource != "cloud") return;
        if (command == "models.cloud-forget" && !_forget)
        {
            _forget = true;
            _bindings.Set("cloud.disconnect", "Remove saved key");
            _bindings.Set("cloud.status", "This disconnects the provider on this device. Select Remove saved key to confirm.");
            return;
        }
        var save = command == "models.cloud-connect";
        var forget = command == "models.cloud-forget";
        var secret = save ? _cloudKey.Text?.Trim() ?? "" : "";
        var endpoint = _cloudAddress.Text?.Trim() ?? "";
        ClearCloudInput();
        _catalogueSource = "cloud";
        _cloudId = command switch
        {
            "models.cloud-openai" => "openai", "models.cloud-openrouter" => "openrouter",
            "models.cloud-custom" => "openai-compatible", _ => _cloudId
        };
        _cloudBusy = true;
        var generation = _cloudGeneration;
        bool CurrentPanel() => generation == _cloudGeneration && !_disposed && _active && !ct.IsCancellationRequested;
        var custom = _cloudId == "openai-compatible";
        _bindings.Set("cloud.custom", custom);
        _bindings.Set("cloud.openai", _cloudId == "openai");
        _bindings.Set("cloud.router", _cloudId == "openrouter");
        _bindings.Set("cloud.disconnect", "Disconnect");
        _bindings.Set("cloud.status", save ? "Checking models…" : "");
        _bindings.Set("cloud.connected", false);
        _bindings.Set("cloud.connect", save ? "Connecting…" : "Connect");
        _cloudAddress.IsReadOnly = true;
        _cloudKey.IsReadOnly = true;
        ShowView("catalogue");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var message = "";
        try
        {
            if (save || forget)
            {
                var count = await _cloud.SaveAsync(_cloudId, endpoint, secret, forget, timeout.Token);
                message = forget ? "Disconnected." : count == 0 ? "Connected. No chat models were listed." :
                    $"Connected · {count} chat {(count == 1 ? "model" : "models")}. Open Build → Ask AI → Workforce to choose one.";
            }
        }
        catch (ArgumentException) { message = "Enter an HTTPS base URL without credentials or a query, and a valid API key."; }
        catch (HttpRequestException) { message = "Couldn’t load models. Check your base URL, key and network, then try again."; }
        catch (OperationCanceledException) { message = "Provider check timed out."; }
        catch (InvalidOperationException error) when (error.Message is "Disconnect before changing endpoints." or "Local-only mode is on.")
        { message = error.Message; }
        catch { message = "Couldn’t update the connection. Check your profile and device credential storage."; }
        finally
        {
            secret = "";
            try
            {
                var cfg = await _cloud.ReadAsync(_cloudId, ct);
                if (CurrentPanel())
                {
                    var connected = cfg?.IsEnabled == true;
                    _cloudAddress.Text = custom ? save ? endpoint : cfg?.Endpoint ?? "" : DesktopCloudModels.BaseUrl(_cloudId, "");
                    _cloudAddress.IsReadOnly = !custom || connected;
                    _bindings.Set("cloud.connected", connected);
                    _bindings.Set("cloud.connect", connected ? "Check connection" : "Connect");
                    if (connected && message.Length == 0) message = "Key saved on this device. Leave it blank to reuse it.";
                }
            }
            catch { message = "Provider settings are unavailable for this profile."; }
            _cloudBusy = false;
            _cloudKey.IsReadOnly = false;
            if (CurrentPanel()) _bindings.Set("cloud.status", message);
        }
    }
}
