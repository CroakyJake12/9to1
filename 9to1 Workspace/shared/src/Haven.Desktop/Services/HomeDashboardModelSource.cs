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
        IReadOnlyList<HuggingFaceModelSummary>? popularity = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            popularity = await catalogue.ReadPopularityAsync(actor.ProfileId, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (HuggingFaceModelException) { }
        token.ThrowIfCancellationRequested();
        if (!Equals(actor, await profile(token))) throw new UnauthorizedAccessException("The active Home profile changed.");
        if (!networkAllowed()) return new(device, [], "Local-only mode is on.", actor);
        var models = ApprovedLocalModels.ForDevice(device, limit, popularity);
        var status = models.Count == 0
            ? device.AvailableRamBytes is null ? "Available memory is unknown. Open Model Hub to browse."
                : "No approved models fit the available memory."
            : popularity is null ? "Showing the last reviewed list. Live popularity is unavailable."
            : "Based on current Hugging Face downloads and available memory.";
        return new(device, models, status, actor);
    }
}
