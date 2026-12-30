using Avalonia.Threading;
using Dulche.Runtime;
using Haven.Desktop.Services;
using HavenOS.Home;
using HavenOS.Home.Discover;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// V7 s13.C My Models → Model Profiles and Roles. It lists only the saved model
/// profiles owned by the authenticated local profile, resolves each against the current
/// catalogue, and opens the real profile editor. A saved profile whose model is no longer in
/// the catalogue stays listed but is not presented as available.
/// </summary>
public sealed partial class HomeDiscoverPage
{
    private sealed record SavedProfileRow(HomeModelProfileListing Listing, HomeDiscoverModel? Current);

    private HomeModelProfileListing[] _savedProfiles = [];
    private SavedProfileRow[] _savedProfileRows = [];
    private string? _savedProfilesStatus;
    private bool _savedProfilesBusy;
    private long _savedProfilesEpoch;

    private readonly Dictionary<string, HomeModelContextPolicyRecord> _catalogueLimits = new(StringComparer.Ordinal);

    private string ContextSummary(HomeDiscoverModel model)
    {
        var key = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
        var estimated = model.Evidence?.Context == global::Haven.Core.ModelEvidenceSource.Estimated;
        if (_catalogueLimits.TryGetValue(key, out var policy) &&
            HomeModelContextPolicy.ForCurrentWindow(policy, model.ContextLimit, model.Locality == HomeDiscoverLocality.Cloud,
                estimated) is { } allocation)
            return $"{allocation.EffectiveTokens:N0} token limit";
        if (model.InitialCloudBudget is > 0 and var supplied && model.Locality == HomeDiscoverLocality.Cloud)
            return $"{supplied:N0} token budget";
        if (estimated && model.ContextLimit is > 0 and var working) return $"{working:N0} tokens · Estimated";
        return model.ContextLimit is > 0 and var capacity ? $"{capacity:N0} token capacity" : "Context unreported";
    }

    private async Task ReadSavedProfilesAsync(long epoch, CancellationToken token)
    {
        _catalogueLimits.Clear();
        if (_modelProfiles is null || _currentProfile is null)
        {
            _savedProfilesStatus = "Model profiles are unavailable in this view.";
            RefreshSavedProfiles();
            return;
        }
        _savedProfilesBusy = true;
        RefreshSavedProfiles();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile(token));
            if (epoch != _savedProfilesEpoch || !_active) return;
            if (actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _savedProfiles = [];
                _savedProfilesStatus = "Sign in to a local profile to read its saved model profiles.";
                return;
            }
            var saved = await AwaitDiscoverSourceAsync(_modelProfiles.ListAsync(profileId, token));
            if (epoch != _savedProfilesEpoch || !_active) return;
            _savedProfiles = HomeModelProfileCatalogue.Project(saved).ToArray();
            _savedProfilesStatus = null;
            if (_contextPolicies is not null)
            {
                var keys = _catalogueModels.Select(model => new ModelIdentity(
                        model.Identity.ProviderId, model.Identity.ModelId).StableKey)
                    .Distinct(StringComparer.Ordinal).ToDictionary(key => HomeModelContextPolicyRepository.ProfileKey(
                        profileId, key), key => key, StringComparer.Ordinal);
                try
                {
                    var policies = await AwaitDiscoverSourceAsync(_contextPolicies.GetManyAsync(keys.Keys, token));
                    if (epoch != _savedProfilesEpoch || !_active) return;
                    foreach (var (key, policy) in policies)
                        if (keys.TryGetValue(key, out var id)) _catalogueLimits[id] = policy;
                }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    if (epoch == _savedProfilesEpoch && _active)
                        _savedProfilesStatus = "Saved context limits are unavailable. Refresh to try again.";
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _savedProfiles = [];
            _savedProfilesStatus = "The saved model profiles are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _savedProfiles = [];
            _savedProfilesStatus = "Model-profile state is unavailable right now.";
        }
        finally
        {
            if (epoch == _savedProfilesEpoch)
            {
                _savedProfilesBusy = false;
                RefreshPresentation();
            }
        }
    }

    private void RefreshSavedProfiles()
    {
        var catalogue = _catalogueModels.ToDictionary(
            model => new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey,
            StringComparer.Ordinal);
        _savedProfileRows = _savedProfiles.Select(listing => new SavedProfileRow(listing,
            catalogue.GetValueOrDefault(listing.ModelStableKey))).ToArray();
        _bindings.Set("models.profileRows", _savedProfileRows);
        // A saved profile can outlive a provider outage. Only display saved
        // metadata here, never fabricate a usable route from a stale entry.
        var offline = _savedProfileRows.Where(row => row.Current == null &&
            row.Listing.DisplayName.Contains(_search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
        _bindings.Set("models.offlineProfiles", offline);
        _bindings.Set("models.hasOfflineProfiles", _view == "mine" && offline.Length != 0);
        _bindings.Set("models.profilesVisible", _view == "profiles");
        _bindings.Set("models.profilesEmpty", _view == "profiles" && !_savedProfilesBusy &&
            _savedProfileRows.Length == 0);
        _bindings.Set("models.profilesStatus", _savedProfilesStatus ?? (_savedProfilesBusy
            ? "Reading saved model profiles…" : ""));
        _bindings.Set("models.hasProfilesStatus",
            !string.IsNullOrWhiteSpace(_savedProfilesStatus) || _savedProfilesBusy);
    }

    private async Task OpenSavedProfileAsync(SavedProfileRow row, CancellationToken token)
    {
        if (_disposed || !_active || _savedProfilesBusy) return;
        if (row.Current is not { } model)
        {
            SetDiscoverValue(_status, "Text",
                "This saved profile's model is not in the current catalogue. Refresh its provider, then open the profile again.");
            return;
        }
        PrepareModelProfile(model, "profiles");
        ShowView("profile");
        await ReadModelProfileAsync(++_profileEpoch, token);
    }

    private static bool TryGetSavedProfileValue(object item, string path, out object? value)
    {
        value = null;
        if (item is not SavedProfileRow row) return false;
        var current = row.Current;
        value = path.ToLowerInvariant() switch
        {
            "key" => (row.Listing.ShowInPicker ? "visible:" : "hidden:") + row.Listing.StableKey,
            "target" => row,
            "name" => row.Listing.DisplayName,
            "model" => current is { } model
                ? $"{model.DisplayName ?? model.Name} · {model.Identity.ProviderId} · {model.Identity.ModelId}"
                : "Model not in the current catalogue",
            "role" => row.Listing.RoleSummary,
            "visibility" => row.Listing.ShowInPicker
                ? "Shown in the model picker" : "Not shown in the model picker",
            "canopen" => current is not null,
            "openlabel" => "Open profile " + row.Listing.DisplayName,
            "reason" => current is not null
                ? "Open this saved profile's settings."
                : "This saved profile's model is not in the current catalogue. Refresh its provider before opening the profile.",
            _ => null,
        };
        return value is not null;
    }
}
