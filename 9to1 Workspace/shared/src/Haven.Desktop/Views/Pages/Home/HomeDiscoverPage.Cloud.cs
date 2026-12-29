using Avalonia.Controls;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class HomeDiscoverPage
{
    private DesktopCloudModels? _cloud;
    private readonly TextBox _cloudAddress = new() { IsUndoEnabled = false, MaxLength = 1024 };
    private readonly TextBox _cloudBudget = new() { IsUndoEnabled = false, MaxLength = 10 };
    private readonly TextBox _cloudModelId = new() { IsUndoEnabled = false, MaxLength = 256 };
    private readonly TextBox _cloudTitle = new() { IsUndoEnabled = false, MaxLength = 96 };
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

    private async Task CheckProfileToolsAsync(CancellationToken token)
    {
        if (_cloud is null || _profileModel is not { } model || _profileBusy || _cloudBusy ||
            !IsProfileView || !ProfileModelCurrent || !CanSetRemoteBudget) return;
        _profileBusy = true;
        _profileStatus = "Checking tool calling…";
        RefreshModelProfile();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        string message;
        try
        {
            var verified = await _cloud.CheckToolsAsync(model.Identity.ProviderId, model.Identity.ModelId, timeout.Token);
            message = verified ? "Tool calling verified. Refresh the model list before starting a new chat."
                : "This model didn’t confirm tool calling. No action ran.";
        }
        catch (OperationCanceledException) { message = "Tool check stopped. No action ran."; }
        catch (InvalidOperationException ex) when (ex.Message == "Local-only mode is on.") { message = ex.Message; }
        catch { message = "Couldn’t verify tool calling. Check this model and its connection."; }
        finally { _profileBusy = false; }
        if (!ReferenceEquals(model, _profileModel) || _disposed || !_active || !IsProfileView) return;
        _profileStatus = message;
        RefreshModelProfile();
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
        var model = _cloudModelId.Text?.Trim() ?? "";
        var title = _cloudTitle.Text?.Trim() ?? "";
        var budget = _cloudBudget.Text?.Trim() ?? "";
        _bindings.Set("cloud.choose", false);
        _bindings.Set("cloud.choices", Array.Empty<HavenOS.Home.Discover.HomeDiscoverModel>());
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
        _bindings.Set("cloud.connect", save ? "Saving…" : "Connect");
        _cloudAddress.IsReadOnly = true;
        _cloudKey.IsReadOnly = _cloudBudget.IsReadOnly = _cloudModelId.IsReadOnly = _cloudTitle.IsReadOnly = true;
        ShowView("catalogue");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var message = "";
        var configure = false;
        try
        {
            if (save || forget)
            {
                var count = await _cloud.SaveAsync(_cloudId, endpoint, secret, model, title, budget, forget, timeout.Token);
                configure = save && count > 0;
                message = forget ? "Disconnected." : model.Length != 0 ?
                    "Model saved. The provider will verify the ID and key on first use." : count == 0 ? "Connected. No chat models were listed." :
                    $"Connected · {count} chat {(count == 1 ? "model" : "models")}. Open Build → Ask AI → Workforce to choose one.";
            }
        }
        catch (ArgumentException) { message = budget.Length > 0 && (model.Length == 0 || !int.TryParse(budget, out var limit) || limit <= 0) ?
            "A context limit requires a model ID and a positive number of tokens." : title.Length > 0 && model.Length == 0 ?
            "Enter the provider’s model ID to use a custom title." : "Check the base URL, API key and model ID. Use HTTPS and keep credentials out of the URL."; }
        catch (HttpRequestException error)
        {
            message = error.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden =>
                    "The provider declined access. Check your key and account permissions.",
                System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed =>
                    "No model list found. Check the base URL or enter the model ID.",
                System.Net.HttpStatusCode.TooManyRequests => "The provider is busy or has reached a limit. Try again later.",
                _ => "Couldn’t load models. Check the address and your connection."
            };
        }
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
                    _cloudAddress.Text = custom ? save && !connected ? endpoint : cfg?.Endpoint ?? "" : DesktopCloudModels.BaseUrl(_cloudId, "");
                    if (!save)
                    {
                        _cloudModelId.Text = cfg?.Metadata.GetValueOrDefault("specifiedModel") ?? "";
                        _cloudTitle.Text = cfg?.Metadata.GetValueOrDefault("specifiedTitle") ?? "";
                        _cloudBudget.Text = cfg?.Metadata.GetValueOrDefault("contextBudget") ?? "";
                    }
                    _cloudAddress.IsReadOnly = !custom || connected;
                    _bindings.Set("cloud.connected", connected);
                    _bindings.Set("cloud.connect", connected ? "Save changes" : "Connect");
                    if (connected && message.Length == 0) message = "Key saved on this device. Leave it blank to reuse it.";
                }
            }
            catch { message = "Provider settings are unavailable for this profile."; }
            _cloudBusy = false;
            _cloudKey.IsReadOnly = _cloudBudget.IsReadOnly = _cloudModelId.IsReadOnly = _cloudTitle.IsReadOnly = false;
            if (CurrentPanel()) _bindings.Set("cloud.status", message);
        }
        if (configure && CurrentPanel())
            await OpenAddedModelAsync(_cloudId, model, ct, generation);
    }
}
