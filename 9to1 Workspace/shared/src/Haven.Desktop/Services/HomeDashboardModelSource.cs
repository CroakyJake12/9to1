using Haven.Application;

namespace Haven.Desktop.Services;

public sealed record HomeDashboardModels(LocalModelHardware Hardware, IReadOnlyList<LocalModelRecommendation> Models, string Status,
    AuthenticatedResourceActor Actor);

/// <summary>Ranks approved releases on this device. Resolving a recommendation
/// for download still requires the current profile and network policy.</summary>
public sealed class HomeDashboardModelSource(ILocalModelHardwareProbe hardware, IHuggingFaceModelService catalogue,
    Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>> profile, Func<bool> networkAllowed)
{
    public IHuggingFaceModelService Catalogue => catalogue;
    public Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>> Profile => async token =>
        networkAllowed() ? await profile(token) : null;

    public async Task<HomeDashboardModels> ReadAsync(CancellationToken token, int limit = 3)
    {
        var actor = await profile(token);
        if (actor is null) throw new UnauthorizedAccessException("The active Home profile is unavailable.");
        var device = await hardware.ReadAsync(token).ConfigureAwait(false);
        if (!Equals(actor, await profile(token))) throw new UnauthorizedAccessException("The active Home profile changed.");
        if (!networkAllowed()) return new(device, [], "Local-only mode is on. Open Model Hub to inspect your installed models.", actor);
        token.ThrowIfCancellationRequested();
        var models = ApprovedLocalModels.ForDevice(device, limit);
        var status = models.Count == 0
            ? device.AvailableRamBytes is null ? "Available memory is unknown. Open Model Hub to browse."
                : "No approved models fit the available memory."
            : "Estimated from available memory. Compatibility is checked at load time.";
        return new(device, models, status, actor);
    }
}
