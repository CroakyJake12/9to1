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

    private bool IsSelected(HomeModelPickerCatalogueEntry entry) => CompactIdentity is { } selected &&
        selected.ProviderId == entry.ProviderId && selected.ModelId == entry.ModelId &&
        selected.ArtifactRevision == entry.ArtifactRevision;

    private HomeModelPickerRuntimeSnapshot? CurrentRuntime => _runtimeState is { } runtime &&
        CompactIdentity is { } selected && runtime.ProviderId == selected.ProviderId &&
        runtime.ModelId == selected.ModelId ? runtime : null;

    internal HomeModelPickerCatalogueEntry? SelectedCatalogueModel => CompactCatalogueModel;
    // The saved identity remains visible and can be observed even while the current
    // provider catalogue cannot admit it. It is never treated as a selectable entry.
    internal HomeModelPickerCatalogueEntry? SelectedRuntimeModel => CompactCatalogueModel ??
        (CompactIdentity is { } saved ? new(saved.ProviderId, saved.ModelId, saved.ArtifactRevision,
            saved.ModelId, saved.ProviderId, null, null, null, null, null, null) : null);

    private HomeModelPickerCatalogueRow[] CompactCatalogueRows()
    {
        var rows = Catalogue.Where(entry => MatchesCompactCapability(entry, CompactRole) && MatchesModelQuery(entry))
            .Select(entry => new HomeModelPickerCatalogueRow(entry, CompactRole, IsSelected(entry),
                canChoose: CanEditCompactRoute && !_preparationWaiting)).ToList();
        if (CompactCatalogueModel is null && SelectedRuntimeModel is { } saved && MatchesModelQuery(saved))
            rows.Insert(0, new(saved, CompactRole, selected: true, available: false, canChoose: false));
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

    private bool TryGetRuntimeValue(string path, out object? value)
    {
        switch (path)
        {
            case "CompactModelQuery": value = _modelQuery; return true;
            case "CompactReasoningMaximum":
                value = CompactReasoningChoices.Count > 0 ? ReasoningScale.RequestedMaximumPercentage : 0; return true;
            case "CompactReasoningOrdinal":
                value = RequestedReasoningForCurrentRole(); return true;
            case "CompactModelsEmpty":
                value = _catalogueObserved && CompactCatalogueRows().Length == 0; return true;
            case "CompactModelsEmptyMessage":
                value = string.IsNullOrWhiteSpace(_modelQuery) ? CompactCatalogueMessage : "No matching models."; return true;
            case "CompactModelPreparing": value = _preparationWaiting; return true;
            case "CompactCanStopWaiting": value = _canStopPreparationWait; return true;
            case "CompactRuntimeBusy": value = _preparationWaiting || CurrentRuntime?.IsBusy == true; return true;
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
            var state = await _runtimeSource.ObserveAsync(model, token).ConfigureAwait(false);
            if (CanPublish()) Surface.ApplyRuntime(state);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            if (CanPublish()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "unavailable",
                "Runtime status unavailable: " + error.Message, false, true));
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
                await Task.Delay(TimeSpan.FromSeconds(1), observation.Token).ConfigureAwait(false);
                if (!Current()) return;
                var state = await _runtimeSource.ObserveAsync(model, observation.Token).ConfigureAwait(false);
                if (!Current()) return;
                Surface.ApplyRuntime(state);
                if (state?.IsBusy != true) return;
            }
        }
        catch (OperationCanceledException) when (observation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (Current()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "unavailable",
                "Runtime status unavailable: " + error.Message, false, true));
        }
        finally
        {
            observation.Cancel();
            await retirement.ConfigureAwait(false);
        }
    }

    private static async Task MonitorObservationLifetimeAsync(CancellationTokenSource observation, Func<bool> current)
    {
        try
        {
            while (!observation.IsCancellationRequested)
            {
                if (!current()) { observation.Cancel(); return; }
                await Task.Delay(TimeSpan.FromMilliseconds(100), observation.Token).ConfigureAwait(false);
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
            }, observation.Token).ConfigureAwait(false);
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
        catch (Exception error)
        {
            var message = "Could not load " + model.DisplayName + ": " + error.Message;
            if (CanPublish()) Surface.ApplyRuntime(new(model.ProviderId, model.ModelId, "failed", message, false, true));
            return Failure<object>("ModelLoadFailed", message);
        }
        finally
        {
            if (ReferenceEquals(_preparationObservation, observation)) _preparationObservation = null;
            if (CanPublish()) Surface.SetPreparationWaiting(false);
            observation.Cancel();
            await retirement.ConfigureAwait(false);
        }
    }
}
