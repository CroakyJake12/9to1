using System.Text.Json.Nodes;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>The daemon owns admitted model transitions. A picker only observes them; closing
/// a panel, changing tabs or stopping its wait never sends unload/suspend or changes policy.</summary>
internal sealed class HomeDulcheModelPickerRuntime(DulcheLocalClient client,
    Func<CancellationToken, Task<bool>> canStart, CancellationToken ownerToken)
    : IHomeModelPickerRuntimeSource
{
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public async Task<HomeModelPickerRuntimeSnapshot?> ObserveAsync(HomeModelPickerCatalogueEntry model,
        CancellationToken cancellationToken)
    {
        if (model.ProviderId != DulcheSocketModelProvider.ProviderId)
            return new(model.ProviderId, model.ModelId, "on-demand",
                model.IsLocal == true ? "This provider connects when you send a message."
                    : "Selected provider connects when you send a message.", false, false);
        var row = await client.GetAsync("models/" + Uri.EscapeDataString(model.ModelId), cancellationToken).ConfigureAwait(false);
        return Project(model, row);
    }

    public async Task<HomeModelPickerRuntimeSnapshot> PrepareAsync(HomeModelPickerCatalogueEntry model,
        Action<HomeModelPickerRuntimeSnapshot> progress, CancellationToken observationToken)
    {
        var state = await ObserveAsync(model, observationToken).ConfigureAwait(false)
            ?? throw new IOException("The service returned no model state.");
        progress(state);
        if (state.IsReady || state.State == "on-demand") return state;
        if (!state.IsBusy)
        {
            if (!state.CanPrepare) return state;
            observationToken.ThrowIfCancellationRequested();
            if (!await canStart(observationToken).ConfigureAwait(false))
                return new(model.ProviderId, model.ModelId, "unavailable",
                    "The original model picker or signed-in profile changed before loading.", false, false);
            // Keep the short admission request owned by the host. Once admitted, the
            // daemon owns loading independently of this panel's observation token.
            var admitted = await client.PostAsync("models/" + Uri.EscapeDataString(model.ModelId) +
                (state.State == "suspended" ? "/resume" : "/load"), new { }, ownerToken).ConfigureAwait(false);
            state = Project(model, admitted);
            progress(state);
        }
        while (state.IsBusy)
        {
            await Task.Delay(PollInterval, observationToken).ConfigureAwait(false);
            state = await ObserveAsync(model, observationToken).ConfigureAwait(false)
                ?? throw new IOException("The service returned no model state.");
            progress(state);
        }
        return state;
    }

    internal static HomeModelPickerRuntimeSnapshot Project(HomeModelPickerCatalogueEntry model, JsonNode row)
    {
        if (row is not JsonObject || row["id"]?.GetValue<string>() != model.ModelId)
            throw new InvalidDataException("The runtime returned a different model identity.");
        var state = row["state"]?.GetValue<string>() ?? "unknown";
        var supported = row["serving_supported"] is not JsonValue support ||
            !support.TryGetValue<bool>(out var canServe) || canServe;
        var reserved = row["training_window"] is not null || row["swarm_residency"] is not null;
        var canStart = row["can_start"] is JsonValue start && start.TryGetValue<bool>(out var allowed) && allowed;
        var busy = state is "loading" or "resuming" or "recovering" or "waiting_for_resources";
        var ready = supported && !reserved && state is ("loaded" or "ready");
        var detail = row["error"]?.ToString() ?? row["detail"]?.ToString();
        var message = state switch
        {
            "loaded" or "ready" => "Ready · model loaded on this device",
            "loading" => "Loading model into memory…",
            "resuming" => "Resuming model…",
            "recovering" => "Recovering model…",
            "waiting_for_resources" => "Waiting for available memory or GPU resources…",
            "suspended" => "Model is suspended.",
            "failed" => "Model loading failed.",
            "unloading" or "suspending" => "Model is stopping…",
            "unloaded" or "stopped" => "Model is not loaded.",
            _ => "The service has not reported a ready model."
        };
        if (reserved) message = "A training or worker operation currently owns this model.";
        if (!string.IsNullOrWhiteSpace(detail)) message += " " + detail;
        if (!supported) message = "This installed model has no supported serving runtime.";
        return new(model.ProviderId, model.ModelId, state, message, busy,
            supported && !reserved && (canStart || state is "failed" or "suspended"), ready);
    }
}
