using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Actual local Data-session composition. The host passes its existing profile actor
/// source; this factory neither signs in nor turns another profile's files into local ownership.</summary>
public sealed class DataLocalRecordSessionFactory(DataWorkbookRepository repository, IAuthenticatedResourceActorSource actors)
{
    public Task<IReadOnlyList<DataWorkbookSummary>> ListAsync(string profileID, CancellationToken token) =>
        DataLocalWorkbookAuthority.ListOwnedAsync(repository, actors, profileID, token);

    public async Task<DataRecordSession> CreateAsync(string profileID, string title, CancellationToken token = default,
        CancellationToken ownerLifetime = default)
    {
        var authority = await DataLocalWorkbookAuthority.BindAsync(repository, actors, profileID, token).ConfigureAwait(false);
        var session = new DataRecordSession(repository, authority, actors, ownerLifetime);
        try { await session.CreateAsync(DataRecordSession.NewRecordDatabase(title), token).ConfigureAwait(false); return session; }
        catch { await session.DisposeAsync().ConfigureAwait(false); throw; }
    }
    public async Task<DataRecordSession> OpenAsync(string profileID, Guid workbookID, CancellationToken token = default,
        CancellationToken ownerLifetime = default)
    {
        var authority = await DataLocalWorkbookAuthority.BindAsync(repository, actors, profileID, token).ConfigureAwait(false);
        var reference = await authority.ResolveLocalAsync(workbookID, token).ConfigureAwait(false);
        var session = new DataRecordSession(repository, authority, actors, ownerLifetime);
        try { await session.OpenAsync(reference, token).ConfigureAwait(false); return session; }
        catch { await session.DisposeAsync().ConfigureAwait(false); throw; }
    }

    /// <summary>Only an explicit pin request may retain an edition. A preview never calls this method.</summary>
    public async Task<DataPinnedRevision> PinAsync(string profileID, DataArtifactReference source, CancellationToken token)
    {
        var actor = await actors.GetCurrentAsync(token).ConfigureAwait(false);
        if (actor is null || actor.ProfileId != profileID) throw new UnauthorizedAccessException("The Data profile changed.");
        var authority = await DataLocalWorkbookAuthority.BindAsync(repository, actors, profileID, token).ConfigureAwait(false);
        if (await authority.ResolveLocalAsync(source.WorkbookID, token).ConfigureAwait(false) != source)
            throw new InvalidOperationException("Choose the current Data revision.");
        var admission = await authority.CaptureAsync(source.StoreID, source.WorkbookID, source.Version, source.RevisionID,
            "data.views.pin", actor, token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Data could not retain this revision.");
        return await repository.RetainVersionAsync(source, admission, token).ConfigureAwait(false);
    }

    public async Task<DataRecordSession> OpenPinnedAsync(string profileID, DataPinnedRevision pin, CancellationToken token,
        CancellationToken ownerLifetime)
    {
        var authority = await DataLocalWorkbookAuthority.BindAsync(repository, actors, profileID, token).ConfigureAwait(false);
        var live = await authority.ResolveLocalAsync(pin.Source.WorkbookID, token).ConfigureAwait(false);
        if (live.StoreID != pin.Source.StoreID || live.WorkbookID != pin.Source.WorkbookID)
            throw new UnauthorizedAccessException("The original Data source changed.");
        var session = new DataRecordSession(repository, authority, actors, ownerLifetime);
        try { await session.OpenPinnedAsync(pin, token).ConfigureAwait(false); return session; }
        catch { await session.DisposeAsync().ConfigureAwait(false); throw; }
    }
}
