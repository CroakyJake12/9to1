namespace HavenOS.Home.Core;

/// <summary>Observed runtime state is separate from the saved model route. Busy states carry
/// no invented completion percentage. Preparation never changes another model's residency.</summary>
public sealed record HomeModelPickerRuntimeSnapshot(string ProviderId, string ModelId,
    string State, string Message, bool IsBusy, bool CanPrepare, bool IsReady = false);

public interface IHomeModelPickerRuntimeSource
{
    Task<HomeModelPickerRuntimeSnapshot?> ObserveAsync(HomeModelPickerCatalogueEntry model,
        CancellationToken cancellationToken);
    Task<HomeModelPickerRuntimeSnapshot> PrepareAsync(HomeModelPickerCatalogueEntry model,
        Action<HomeModelPickerRuntimeSnapshot> progress, CancellationToken observationToken);
}
