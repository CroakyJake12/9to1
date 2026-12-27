using System.ComponentModel;
using CakeOS.Cui;
using Dulche.Runtime;
using Haven.Application;
using HavenOS.Home;

namespace Haven.Desktop.Services;

/// <summary>One profile's read-only shortlist and explicitly confirmed transfer.
/// The package owner revalidates the commit, path, declared size and content
/// hash. No call here changes the user's selected route or starts inference.</summary>
internal sealed class HomeModelSuggestions(HomeDashboardModelSource source, AuthenticatedResourceActor actor,
    ILocalModelHardwareProbe hardware, IModelProviderRegistry providers,
    IHomeModelContextPolicyRepository contexts, IHomeModelProfileRepository profiles,
    Func<bool> admitted, CancellationToken lifetime) : INotifyPropertyChanged
{
    internal sealed class Row(LocalModelRecommendation model) : ICuiBindingContext
    {
        internal LocalModelRecommendation Model => model;
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Key" => Model.Key,
                "Name" => Model.Name,
                "Summary" => $"{LocalModelMemoryEstimator.FormatBytes(Model.File.Size)}  ·  " +
                    (Model.Fit.Kind == LocalModelMemoryFit.Gpu ? "GPU fit" : "RAM fit"),
                "Details" => $"{Model.Publisher}  ·  {Model.Downloads:N0} downloads at review\n{Model.Fit.Explanation}",
                "Action" => $"Review download for {Model.Name}",
                "Ticket" => this,
                _ => null
            };
            return value is not null;
        }
    }

    private Row[] _rows = [];
    private Row? _selected;
    private DateTimeOffset _observed;
    private CancellationTokenSource? _transfer;
    private string _message = "";
    private bool _checking;
    private bool _details;
    private int _percent;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal bool TryGetValue(string path, out object? value)
    {
        var online = admitted();
        var selected = online ? _selected?.Model : null;
        var downloading = _transfer is not null;
        value = path switch
        {
            "ShowSuggestions" => online || downloading,
            "SuggestedModels" => online && selected is null ? _rows : Array.Empty<Row>(),
            "SuggestionStatus" => _message,
            "HasSuggestionStatus" => _message.Length != 0,
            "SuggestionRetry" => online && !_checking && !downloading && selected is null && _rows.Length == 0,
            "ReviewSuggestion" => selected is not null && !downloading,
            "SuggestionTicket" => _selected,
            "SuggestionName" => selected?.Name ?? "",
            "ShowSuggestionInfo" => _details,
            "DetailsLabel" => _details ? "Less" : "Details",
            "SuggestionInfo" => selected is null ? "" :
                $"{selected.Publisher}  ·  {selected.DownloadSize}",
            "SuggestionFile" => selected is null ? "" :
                $"Hugging Face · {selected.Repository.License}\n{selected.Format}",
            "SuggestionFit" => selected?.Fit.Explanation ?? "",
            "ModelDownloading" => downloading,
            "ModelProgress" => (double)_percent,
            _ => null
        };
        return value is not null;
    }

    internal void Review(Row? row)
    {
        if (_transfer is not null || !admitted() || row is not null && !_rows.Contains(row)) return;
        _details = false;
        _selected = row;
        Report("");
    }

    internal void ToggleDetails()
    {
        if (_selected is null || !admitted() || _transfer is not null) return;
        _details = !_details;
        Notify();
    }

    internal void CancelTransfer() => _transfer?.Cancel();

    internal async Task DiscoverAsync(bool force = false)
    {
        if (_checking || _transfer is not null || !admitted() || _selected is not null ||
            !force && DateTimeOffset.UtcNow - _observed < TimeSpan.FromMinutes(10)) return;
        _checking = true;
        Report("Finding popular models for this device…");
        try
        {
            var snapshot = await source.ReadAsync(lifetime);
            if (!admitted() || actor != snapshot.Actor) return;
            _rows = snapshot.Models.Where(model => ApprovedLocalModels.Contains(model.Repository, model.File))
                .Select(model => new Row(model)).ToArray();
            _observed = DateTimeOffset.UtcNow;
            _message = _rows.Length != 0 ? "" : snapshot.Models.Count == 0 ? snapshot.Status :
                "No public matches. Browse more models in Model Hub.";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _message = "Couldn’t load suggestions. Try again or open Model Hub.";
        }
        finally
        {
            _checking = false;
            Notify();
        }
    }

    internal async Task<bool> InstallAsync(Row selected)
    {
        if (!admitted() || _transfer is not null || !ReferenceEquals(selected, _selected) ||
            !_rows.Contains(selected)) return false;
        var model = selected.Model;
        if (!model.Repository.ForRecommendation || !ApprovedLocalModels.Contains(model.Repository, model.File))
        {
            _selected = null;
            _rows = [];
            Report("This release is no longer recommended. Refresh to see other models.");
            return false;
        }
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _transfer = transfer;
        _percent = 0;
        Report("Checking available memory…");
        var token = transfer.Token;
        var installed = false;
        try
        {
            if (!await CurrentAsync(token)) return false;
            var fit = LocalModelMemoryEstimator.Estimate(model.File.Size, await hardware.ReadAsync(token));
            if (fit.Kind is not (LocalModelMemoryFit.Cpu or LocalModelMemoryFit.Gpu))
            {
                _selected = null;
                _rows = [];
                _message = "Memory availability changed. Check suggestions again.";
                return false;
            }
            if (!await CurrentAsync(token)) return false;
            var progress = new Progress<HuggingFaceInstallProgress>(item =>
            {
                if (!ReferenceEquals(transfer, _transfer) || token.IsCancellationRequested) return;
                if (!admitted()) { transfer.Cancel(); return; }
                var percent = item.TotalBytes > 0
                    ? (int)Math.Clamp(100d * item.ReceivedBytes / item.TotalBytes, 0, 100) : 0;
                var status = item.Phase switch
                {
                    HuggingFaceInstallPhase.Validating => "Verifying the download…",
                    HuggingFaceInstallPhase.Importing or HuggingFaceInstallPhase.Installed => "Setting up the model…",
                    _ => $"Downloading {model.Name} · {percent}%"
                };
                if (status == _message) return;
                _percent = percent;
                Report(status);
            });
            Report("Checking the approved release…");
            var installation = source.Catalogue.InstallAsync(actor.ProfileId, model.Repository, model.File, progress, token);
            while (!installation.IsCompleted)
            {
                if (await Task.WhenAny(installation, Task.Delay(750, token)) == installation) break;
                if (token.IsCancellationRequested || !await CurrentAsync(token))
                {
                    transfer.Cancel();
                    break;
                }
            }
            var result = await installation;
            if (result.RepositoryId != model.Repository.RepositoryId || result.CommitSha != model.Repository.CommitSha ||
                result.FilePath != model.File.Path || result.Size != model.File.Size || result.Sha256 != model.File.Sha256)
            {
                _message = "Couldn’t confirm this release. Setup stopped.";
                return false;
            }
            installed = true;
            _selected = null;
            _rows = _rows.Where(row => !ReferenceEquals(row, selected)).ToArray();
            _message = "Downloaded. Open Model Hub to finish setup when the model is available.";
            if (!await CurrentAsync(token)) return false;
            var local = providers.Find(DulcheSocketModelProvider.ProviderId);
            if (local is null) return false;
            var entry = (await local.GetModelsAsync(token)).SingleOrDefault(item =>
                item.IsLocal && item.ProviderId == local.Id && item.Name == result.ModelId);
            if (entry?.ContextWindow is not > 0 || !await CurrentAsync(token)) return false;
            var key = new ModelIdentity(local.Id, result.ModelId).StableKey;
            var contextKey = HomeModelContextPolicyRepository.ProfileKey(actor.ProfileId, key);
            var auto = HomeModelContextPolicy.Evaluate(new(HomeModelContextPolicyMode.Auto), entry.ContextWindow);
            if (auto.EffectiveTokens is not { } tokens) return false;
            if (await contexts.GetAsync(contextKey, token) is null &&
                (!await CurrentAsync(token) || await contexts.SaveAsync(new(contextKey, auto.Mode, tokens,
                    entry.ContextWindow.Value, 1), 0, token) is null)) return false;
            var profileKey = HomeModelProfileRepository.ProfileKey(actor.ProfileId, key);
            if (await profiles.GetAsync(profileKey, token) is null &&
                (!await CurrentAsync(token) || await profiles.SaveAsync(new(profileKey, actor.ProfileId, key,
                    model.Name, string.Empty, string.Empty, true, 1), 0, token) is null)) return false;
            _message = $"{model.Name} is set up. Select it above to use it.";
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!installed) _message = "Download cancelled.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!installed) _message = error is HuggingFaceModelException safe
                ? safe.Message : "Couldn’t download this model. Try again or open Model Hub.";
        }
        finally
        {
            _transfer = null;
            Notify();
        }
        return false;
    }

    private async Task<bool> CurrentAsync(CancellationToken token)
    {
        try
        {
            if (admitted() && actor == await source.Profile(token) && admitted()) return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        _message = "The active profile or network setting changed. Reopen the picker.";
        return false;
    }

    private void Report(string message)
    {
        _message = message;
        Notify();
    }

    private void Notify()
    {
        if (!lifetime.IsCancellationRequested)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
