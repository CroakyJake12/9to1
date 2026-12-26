using Haven.Application;

namespace Haven.Desktop.Services;

public sealed record HomeDashboardModels(LocalModelHardware Hardware, IReadOnlyList<LocalModelRecommendation> Models, string Status,
    AuthenticatedResourceActor Actor);

/// <summary>Borrows Home's profile/credential/catalogue owners. Hardware stays local; only a public
/// catalogue query and repository identities leave the device. No model download or inference.</summary>
public sealed class HomeDashboardModelSource(ILocalModelHardwareProbe hardware, IHuggingFaceModelService catalogue,
    Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>> profile, Func<bool> networkAllowed)
{
    public IHuggingFaceModelService Catalogue => catalogue;
    public Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>> Profile => async token =>
        networkAllowed() ? await profile(token) : null;

    public async Task<HomeDashboardModels> ReadAsync(CancellationToken token)
    {
        var actor = await profile(token);
        if (actor is null) throw new UnauthorizedAccessException("The active Home profile is unavailable.");
        var device = await hardware.ReadAsync(token).ConfigureAwait(false);
        if (!Equals(actor, await profile(token))) throw new UnauthorizedAccessException("The active Home profile changed.");
        if (!networkAllowed()) return new(device, [], "Local-only mode is on. Open Model Hub to inspect your installed models.", actor);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var observed = new List<(HuggingFaceModelSummary, HuggingFaceModelDetails)>();
        var failures = 0;
        try
        {
            var repositories = await catalogue.SearchAsync(actor.ProfileId, string.Empty, deadline.Token).ConfigureAwait(false);
            foreach (var item in repositories.Take(12))
            {
                if (!networkAllowed()) return new(device, [], "Local-only mode is on. Online recommendations were cleared.", actor);
                if (!Equals(actor, await profile(deadline.Token))) throw new UnauthorizedAccessException("The active Home profile changed.");
                try
                {
                    var details = await catalogue.GetDetailsAsync(actor.ProfileId, item.RepositoryId, deadline.Token).ConfigureAwait(false);
                    observed.Add((item, details));
                }
                catch (HuggingFaceModelException) { failures++; }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { failures++; }
        catch (HuggingFaceModelException) { failures++; }
        token.ThrowIfCancellationRequested();
        if (!Equals(actor, await profile(token))) throw new UnauthorizedAccessException("The active Home profile changed.");
        if (!networkAllowed()) return new(device, [], "Local-only mode is on. Online recommendations were cleared.", actor);
        var models = LocalModelMemoryEstimator.Rank(device, observed);
        var status = models.Count == 0
            ? device.AvailableRamBytes is null ? "Couldn’t measure available memory. You can still browse Model Hub."
                : failures > 0 ? "Couldn’t find a match in the available results. Refresh or browse Model Hub."
                : "No matching language models in this selection. Try Model Hub."
            : "Estimates use available memory. Compatibility is checked when a model loads.";
        if (models.Count > 0 && failures > 0) status += " Some results were unavailable.";
        return new(device, models, status, actor);
    }
}
