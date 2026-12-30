using Dulche.Runtime;
using Haven.Core;
using HavenOS.Home.Core;

namespace HavenOS.Home;

public sealed partial class HomeModelPickerCuiSurface
{
    private string _modelQuery = "";
    private HomeModelPickerRuntimeSnapshot? _runtimeState;
    private bool _preparationWaiting;
    private bool _canStopPreparationWait;
    private string? _operationMessage;
    // Requested reasoning scale (s4.C.b.i.9): 0-100 step 10, retained per role
    // independently of the effective advertised level. Session retention on
    // this surface; cross-restart persistence stays with the route/profile
    // owners that already store the effective SelectedReasoningId.
    private readonly Dictionary<string, int> _requestedReasoningByRole = new(StringComparer.Ordinal);

    public bool TryGetReasoningSelection(double value, out HomeModelPickerReasoningLevelSelection? selection)
    {
        selection = null;
        if (!double.IsFinite(value) || _preparationWaiting || State.IsBusy ||
            State.HasUnsavedChanges || State.RouteRefreshRequired || State.PendingAuditRequestId is not null) return false;
        var choices = CompactReasoningChoices;
        var requested = ReasoningScale.SnapRequestedPercentage((int)Math.Round(value));
        if (!ReasoningScale.TryMapRequestedToEffectiveOrdinal(requested, choices.Count, out var ordinal)) return false;
        _requestedReasoningByRole[CompactRole] = requested;
        if (choices[ordinal].IsSelected) return true;
        return choices[ordinal].TryGetValue("Selection", out var row) &&
            (selection = row as HomeModelPickerReasoningLevelSelection) is not null;
    }

    private int RequestedReasoningForCurrentRole()
    {
        if (_requestedReasoningByRole.TryGetValue(CompactRole, out var stored)) return stored;
        var choices = CompactReasoningChoices;
        if (choices.Count <= 1) return ReasoningScale.RequestedMinimumPercentage;
        var effective = Math.Max(0, choices.ToList().FindIndex(choice => choice.IsSelected));
        return ReasoningScale.SnapRequestedPercentage(
            (int)Math.Round(100.0 * effective / (choices.Count - 1)));
    }

    /// <summary>Applies a V7 0–100 step-10 requested percentage onto the effective model's actual
    /// advertised levels. The requested position is retained per role even when it maps to a different
    /// supported level, and a no-op selection still records the request. Returns false when no
    /// interactive slider is available; otherwise a null selection means the mapped level is already
    /// the current effective selection and no commit is required.</summary>
    public bool TryGetRequestedReasoningSelection(double value, out HomeModelPickerReasoningLevelSelection? selection)
    {
        selection = null;
        if (!HasCompactReasoningSlider || !CanSetCompactRequestedReasoning) return false;
        if (!ReasoningRequestMapping.TrySnapRequestedPercentage(value, out var requested)) return false;
        var mapping = ReasoningRequestMapping.Map(requested, EffectiveAdvertisedReasoningIds);
        if (!mapping.HasEffectiveLevel || mapping.EffectiveLevelId is not { } levelId) return false;
        if (EffectiveProviderId is not { } providerId || EffectiveModelId is not { } modelId) return false;

        _requestedReasoningPercentages[CompactRole] = requested;
        NotifyChanged();
        if (string.Equals(levelId, EffectiveSelectedReasoningId, StringComparison.Ordinal)) return true;
        selection = new HomeModelPickerReasoningLevelSelection(providerId, modelId, EffectiveArtifactRevision, levelId);
        return true;
    }

    /// <summary>The retained requested percentage's exact supported level for a newly chosen model,
    /// or null when there is no request, the mapping is unavailable/fixed, or the mapped level is
    /// already the effective selection. The controller uses this only to revalidate a model change.</summary>
    internal HomeModelPickerReasoningLevelSelection? RetainedRequestedAlignment()
    {
        if (!HasCompactReasoningSlider ||
            RequestedReasoningMapping is not { HasEffectiveLevel: true, EffectiveLevelId: { } levelId })
            return null;
        if (string.Equals(levelId, EffectiveSelectedReasoningId, StringComparison.Ordinal)) return null;
        if (EffectiveProviderId is not { } providerId || EffectiveModelId is not { } modelId) return null;
        return new HomeModelPickerReasoningLevelSelection(providerId, modelId, EffectiveArtifactRevision, levelId);
    }

    public bool SetModelQuery(string? query)
    {
        var next = query ?? "";
        if (_modelQuery == next) return true;
        _modelQuery = next;
        NotifyChanged();
        return true;
    }

    private bool MatchesModelQuery(HomeModelPickerCatalogueEntry entry) =>
        string.IsNullOrWhiteSpace(_modelQuery) || new[] { entry.DisplayName, entry.ProviderName,
            entry.ModelId, entry.Alias }.Any(value => value?.Contains(_modelQuery.Trim(),
                StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The V7 picker visibility choice saved in Model Hub for each configured profile.
    /// Keyed by exact model stable identity; a missing entry means no profile is saved yet.</summary>
    private readonly Dictionary<string, bool> _savedProfileVisibility = new(StringComparer.Ordinal);

    /// <summary>Applies the authenticated profile's saved model profiles. A profile with
    /// Show in picker off is hidden from the compact list while staying editable in Model
    /// Hub; an unconfigured downloaded model keeps its existing setup visibility.</summary>
    internal void ApplyModelProfiles(IReadOnlyList<HomeModelProfileRecord>? profiles)
    {
        var records = profiles ?? Array.Empty<HomeModelProfileRecord>();
        var changed = records.Count != _savedProfileVisibility.Count;
        if (!changed)
        {
            foreach (var profile in records)
            {
                if (!_savedProfileVisibility.TryGetValue(profile.ModelStableKey, out var visible) ||
                    visible != profile.ShowInPicker)
                {
                    changed = true;
                    break;
                }
            }
        }
        if (!changed) return;
        _savedProfileVisibility.Clear();
        foreach (var profile in records)
            _savedProfileVisibility[profile.ModelStableKey] = profile.ShowInPicker;
        NotifyChanged();
    }

    /// <summary>The V7 compact selection list shows only newly downloaded local models and model
    /// profiles the user has actually saved. A general remote catalogue entry is not picker-visible.
    /// A saved profile is identified by an exact provider/model (and pinned revision) candidate in
    /// the real current route snapshot; unknown locality alone never makes an entry visible. A saved
    /// profile is shown only when its Show in picker choice is on.</summary>
    internal bool IsPickerVisible(HomeModelPickerCatalogueEntry entry) =>
        IsSavedProfileVisible(entry) ?? (entry.IsLocal == true || IsSavedPickerProfile(entry));

    /// <summary>The saved Model Hub visibility for this exact model, or null when no profile
    /// has been configured for it yet.</summary>
    internal bool? IsSavedProfileVisible(HomeModelPickerCatalogueEntry entry) =>
        entry.ProviderId is { Length: > 0 } provider && entry.ModelId is { Length: > 0 } model &&
        _savedProfileVisibility.TryGetValue(new ModelIdentity(provider, model).StableKey, out var visible)
            ? visible : null;

    private bool IsSavedPickerProfile(HomeModelPickerCatalogueEntry entry) =>
        State.Snapshot?.Routes.Any(route => route.Candidates.Any(candidate =>
            StringComparer.Ordinal.Equals(candidate.ProviderId, entry.ProviderId)
            && StringComparer.Ordinal.Equals(candidate.ModelId, entry.ModelId)
            && (string.IsNullOrWhiteSpace(entry.ArtifactRevision)
                || string.IsNullOrWhiteSpace(candidate.ArtifactRevision)
                || StringComparer.Ordinal.Equals(candidate.ArtifactRevision, entry.ArtifactRevision)))) == true;

    private HomeModelPickerRuntimeSnapshot? CurrentRuntime => _runtimeState is { } runtime &&
        CompactIdentity is { } selected && runtime.ProviderId == selected.ProviderId &&
        runtime.ModelId == selected.ModelId ? runtime : null;

    internal HomeModelPickerCatalogueEntry? SelectedCatalogueModel => CompactCatalogueModel;

    /// <summary>The exact catalogue model whose first-time context policy is being configured or
    /// read. Null when no real picker-visible model is selected; the setup is then never exposed.</summary>
    internal HomeModelPickerCatalogueEntry? FirstTimeContextModel => CompactCatalogueModel;

    internal HomeModelPickerFirstTimeContext? FirstTimeContextSetup => _firstTimeContext;
    // The saved identity remains visible and can be observed even while the current
    // provider catalogue cannot admit it. It is never treated as a selectable entry.
    internal HomeModelPickerCatalogueEntry? SelectedRuntimeModel => CompactCatalogueModel ??
        (CompactIdentity is { } saved ? new(saved.ProviderId, saved.ModelId, saved.ArtifactRevision,
            CompactDisplayName, saved.ProviderId, null, null, null, null, null, null) : null);

    private HomeModelPickerCatalogueRow[] CompactCatalogueRows()
    {
        var current = SessionModel;
        var rows = Catalogue.Where(entry => MatchesCompactCapability(entry, CompactRole)
                && MatchesModelQuery(entry) && IsPickerVisible(entry) && (current == null ||
                    current.ProviderId != entry.ProviderId || current.ModelId != entry.ModelId ||
                    current.ArtifactRevision != entry.ArtifactRevision))
            .Select(entry => new HomeModelPickerCatalogueRow(entry, CompactRole, false,
                canChoose: CanEditCompactRoute && !_preparationWaiting)).ToList();
        return rows.ToArray();
    }

    internal bool HasBusyRuntime => CurrentRuntime?.IsBusy == true;

    internal void ApplyRuntime(HomeModelPickerRuntimeSnapshot? snapshot)
    {
        _runtimeState = snapshot;
        NotifyChanged();
    }

    internal void SetPreparationWaiting(bool waiting, string? message = null, bool canStopWaiting = false)
    {
        _preparationWaiting = waiting;
        _canStopPreparationWait = waiting && canStopWaiting;
        _operationMessage = message;
        NotifyChanged();
    }

    // A route, an installed file and a resident model are different states.
    // Only an observation for this selection can report that it is loaded.
    private string SessionLoadState => CurrentRuntime switch
    {
        { IsReady: true } => "Loaded",
        { State: "on-demand" } => "On demand",
        { State: "waiting_for_resources" } => "Waiting",
        { IsBusy: true } => "Loading…",
        { State: "suspended" } => "Suspended",
        { State: "suspending" or "unloading" } => "Stopping…",
        { State: "failed" } => "Failed",
        { State: "unloaded" or "stopped" } => "Unloaded",
        null when !_catalogueObserved => "Checking…",
        null when CompactIdentity == null && ConversationModel is { } active =>
            active.IsLocal == true ? "On device" : "Selected",
        _ => "Unavailable"
    };

    private string SessionContextHint => _savedContextPolicy is { } saved
        ? saved.Mode == HomeModelContextPolicyMode.Manual ? $"User Override · {saved.EffectiveTokens:N0} tokens"
            : $"Auto · {saved.EffectiveTokens:N0} tokens" + (SessionModel?.ContextEstimated == true ? " · Estimated" : "")
        : SessionModel?.InitialCloudBudget is > 0 and var initial
            ? $"Your limit · {initial:N0} tokens"
        : SessionModel?.ContextWindow is > 0 and var capacity
            ? SessionModel.ContextEstimated ? $"Estimated working limit · {capacity:N0} tokens"
                : $"Context limit · {capacity:N0} tokens" : SessionModel?.IsLocal == false
                ? "The provider manages context. Set a token limit in the model profile." : "Waiting for model context information";

    private bool TryGetRuntimeValue(string path, out object? value)
    {
        switch (path)
        {
            case "CompactModelQuery": value = _modelQuery; return true;
            case "HasModelRows": value = CompactCatalogueRows().Length > 0; return true;
            case "ShowModelSearch": value = !string.IsNullOrWhiteSpace(_modelQuery) ||
                Catalogue.Count(entry => MatchesCompactCapability(entry, CompactRole) && IsPickerVisible(entry)) > 4; return true;
            case "ShowModelOptions": value = CompactIdentity is not null ||
                CompactRole == MainRole && _conversation is not null; return true;
            case "CompactReasoningMaximum":
                value = CompactReasoningChoices.Count > 0 ? ReasoningScale.RequestedMaximumPercentage : 0; return true;
            case "CompactReasoningOrdinal":
                value = RequestedReasoningForCurrentRole(); return true;
            case "CompactModelsEmpty":
                // The unfiltered empty state is already stated once above the search box
                // (CompactCatalogueMessage); only a search with no matches needs this
                // second message below the list. Showing both duplicated the same line.
                value = _catalogueObserved && CompactCatalogueRows().Length == 0
                        && !string.IsNullOrWhiteSpace(_modelQuery); return true;
            case "CompactModelsEmptyMessage":
                value = "No matching models."; return true;
            case "CompactModelPreparing": value = _preparationWaiting; return true;
            case "CompactCanStopWaiting": value = _canStopPreparationWait; return true;
            case "CompactRuntimeBusy": value = _preparationWaiting || CurrentRuntime?.IsBusy == true; return true;
            case "SessionContext":
                value = _savedContextPolicy is { } saved ? $"{saved.EffectiveTokens:N0}" :
                    SessionModel?.InitialCloudBudget is > 0 and var initial ? $"{initial:N0}" :
                    SessionModel?.ContextWindow is > 0 and var capacity
                        ? (SessionModel.ContextEstimated ? "≈" : "") + $"{capacity:N0}" :
                    SessionModel?.IsLocal == false ? "Provider" : "Auto";
                return true;
            case "SessionContextHint": value = SessionContextHint; return true;
            case "SessionLoadState": value = SessionLoadState; return true;
            case "NeedsRuntimeAction": value = _operationMessage is not null ||
                CurrentRuntime is { IsReady: false, State: not "on-demand" }; return true;
            case "HasCompactRuntimeStatus": value = _operationMessage is not null || CurrentRuntime is not null; return true;
            case "CompactRuntimeStatus": value = _operationMessage ?? CurrentRuntime?.Message ?? ""; return true;
            case "CanRetryCompactModel":
                value = !_preparationWaiting && SelectedCatalogueModel is not null && CurrentRuntime is { IsReady: false } runtime && (runtime.CanPrepare || runtime.IsBusy); return true;
            case "CompactRuntimeActionLabel":
                value = CurrentRuntime?.IsBusy == true ? "Follow loading" : CurrentRuntime?.State == "failed" ? "Retry loading" : "Load model"; return true;
            default: value = null; return false;
        }
    }
}

public sealed partial class HomeModelPickerCuiController
{
    private readonly IHomeModelPickerRuntimeSource? _runtimeSource = runtimeSource;
    private CancellationTokenSource? _preparationObservation;
    private long _runtimeObservationGeneration;

    private async Task ObserveRuntimeAsync(CancellationToken token)
    {
        if (_runtimeSource is null || !CanPublish() || Surface.SelectedRuntimeModel is not { } model) return;
        try
        {
            var state = await _runtimeSource.ObserveAsync(model, token);
            if (CanPublish()) Surface.ApplyRuntime(state);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (CanPublish()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "unavailable",
                "Couldn’t check model readiness. Refresh models to try again.", false, false));
        }
    }

    /// <summary>Reopening a pending load follows the existing daemon operation using reads
    /// only. A new explicit choice invalidates this observer before it can publish.</summary>
    public async Task ObserveRuntimeUntilSettledAsync(CancellationToken token)
    {
        if (_runtimeSource is null || !CanPublish() || !Surface.HasBusyRuntime ||
            Surface.SelectedRuntimeModel is not { } model) return;
        var generation = Interlocked.Increment(ref _runtimeObservationGeneration);
        bool Current() => CanPublish() && generation == Volatile.Read(ref _runtimeObservationGeneration) &&
            Surface.SelectedRuntimeModel is { } selected && selected.ProviderId == model.ProviderId &&
            selected.ModelId == model.ModelId;
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var retirement = MonitorObservationLifetimeAsync(observation, Current);
        try
        {
            while (Current() && Surface.HasBusyRuntime)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), observation.Token);
                if (!Current()) return;
                var state = await _runtimeSource.ObserveAsync(model, observation.Token);
                if (!Current()) return;
                Surface.ApplyRuntime(state);
                if (state?.IsBusy != true) return;
            }
        }
        catch (OperationCanceledException) when (observation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "unavailable",
                "Couldn’t check model readiness. Refresh models to try again.", false, false));
        }
        finally
        {
            observation.Cancel();
            await retirement;
        }
    }

    private static async Task MonitorObservationLifetimeAsync(CancellationTokenSource observation, Func<bool> current)
    {
        try
        {
            while (!observation.IsCancellationRequested)
            {
                if (!current()) { observation.Cancel(); return; }
                await Task.Delay(TimeSpan.FromMilliseconds(100), observation.Token);
            }
        }
        catch (OperationCanceledException) when (observation.IsCancellationRequested) { }
    }

    private async Task<HomeCoreOperationResult<object>> PrepareSelectedModelAsync(CancellationToken token)
    {
        if (_runtimeSource is null) return new(true, "SelectionSaved", "Model selection saved.");
        if (!CanPublish() || Surface.SelectedCatalogueModel is not { } model)
            return Failure<object>("ModelUnavailable", "Refresh the catalogue before loading this model.");
        Interlocked.Increment(ref _runtimeObservationGeneration);
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _preparationObservation = observation;
        var retirement = MonitorObservationLifetimeAsync(observation, CanPublish);
        Surface.SetPreparationWaiting(true, "Checking model readiness…", canStopWaiting: true);
        try
        {
            var result = await _runtimeSource.PrepareAsync(model, state =>
            {
                if (!CanPublish()) { observation.Cancel(); return; }
                Surface.SetPreparationWaiting(true, canStopWaiting: true);
                Surface.ApplyRuntime(state);
            }, observation.Token);
            if (CanPublish()) Surface.ApplyRuntime(result);
            return result.IsReady || result.State == "on-demand"
                ? new(true, "ModelReady", result.Message)
                : Failure<object>("ModelNotReady", result.Message);
        }
        catch (OperationCanceledException) when (observation.IsCancellationRequested && !token.IsCancellationRequested)
        {
            if (CanPublish()) Surface.SetCompactStatus("Stopped waiting. Any admitted model loading continues in the background.");
            return new(true, "ObservationStopped", "Stopped waiting. Any admitted model loading continues in the background.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            var message = "Couldn’t load " + model.DisplayName + ". Check the model in Model Hub.";
            if (CanPublish()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "failed", message, false, true));
            return Failure<object>("ModelLoadFailed", message);
        }
        finally
        {
            if (ReferenceEquals(_preparationObservation, observation)) _preparationObservation = null;
            if (CanPublish()) Surface.SetPreparationWaiting(false);
            observation.Cancel();
            await retirement;
        }
    }
}
