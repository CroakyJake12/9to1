using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>The existing full Data workbook services, restricted to the actual admitted Home
/// actor. It owns no store, copy, grant or cache. Accepted writes retain their real result.</summary>
internal sealed class ProfileBoundDataServices : IDataWorkbookRepository, IDataWorkbookFormatService, IDataWorkbookQueryService
{
    private readonly IDataWorkbookRepository _inner;
    private readonly IDataWorkbookFormatService _formats;
    private readonly IDataWorkbookQueryService _queries;
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly AuthenticatedResourceActor _actor;
    private readonly Action<Action> _scope;
    private readonly Action<Task> _retain;
    private readonly Func<bool> _canAdmit;

    internal ProfileBoundDataServices(IDataWorkbookRepository inner, IDataWorkbookFormatService formats,
        IDataWorkbookQueryService queries, HomeLocalProfileIdentity profiles,
        AuthenticatedResourceActor actor, Action<Action> scope, Action<Task> retain, Func<bool> canAdmit)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _formats = formats ?? throw new ArgumentNullException(nameof(formats));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _retain = retain ?? throw new ArgumentNullException(nameof(retain));
        _canAdmit = canAdmit ?? throw new ArgumentNullException(nameof(canAdmit));
    }

    internal IDataWorkbookRepository OriginalRepository => _inner;

    private Task<T> Acquire<T>(Func<Task<T>> source)
    {
        Task<T>? actual = null;
        _scope(() => { if (!_canAdmit()) throw new ObjectDisposedException(nameof(ProfileBoundDataServices)); actual = source(); _retain(actual); });
        return actual ?? throw new InvalidOperationException("The actual Data source was not acquired.");
    }
    private Task Acquire(Func<Task> source)
    {
        Task? actual = null;
        _scope(() => { if (!_canAdmit()) throw new ObjectDisposedException(nameof(ProfileBoundDataServices)); actual = source(); _retain(actual); });
        return actual ?? throw new InvalidOperationException("The actual Data source was not acquired.");
    }
    private async Task DemandActorAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_canAdmit()) throw new ObjectDisposedException(nameof(ProfileBoundDataServices));
        var current = await Acquire(() => _profiles.GetCurrentAsync(_scope, _retain, token).AsTask()).ConfigureAwait(false);
        if (current != _actor || !_canAdmit())
            throw new UnauthorizedAccessException("Reopen Data from the current local Home profile.");
    }
    private async Task<T> ReadAsync<T>(Func<Task<T>> source, CancellationToken token)
    {
        await DemandActorAsync(token).ConfigureAwait(false);
        var result = await Acquire(source).ConfigureAwait(false);
        await DemandActorAsync(token).ConfigureAwait(false);
        return result;
    }
    private async Task<T> WriteAsync<T>(Func<Task<T>> source, CancellationToken token)
    {
        await DemandActorAsync(token).ConfigureAwait(false);
        // The operation was admitted for this actor. A post-commit identity check
        // must not disguise a real write receipt as failure or invite a duplicate retry.
        return await Acquire(source).ConfigureAwait(false);
    }
    private async Task WriteAsync(Func<Task> source, CancellationToken token)
    {
        await DemandActorAsync(token).ConfigureAwait(false);
        await Acquire(source).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<DataWorkbookSummary>> ListAsync(CancellationToken token) => ReadAsync(() => _inner.ListAsync(token), token);
    public Task<DataWorkbook?> LoadAsync(Guid id, CancellationToken token) => ReadAsync(() => _inner.LoadAsync(id, token), token);
    public Task<DataSaveResult> SaveAsync(DataWorkbook workbook, string reason, CancellationToken token) => WriteAsync(() => _inner.SaveAsync(workbook, reason, token), token);
    public Task DeleteAsync(Guid id, CancellationToken token) => WriteAsync(() => _inner.DeleteAsync(id, token), token);
    public IReadOnlyList<string> ImportExtensions => _formats.ImportExtensions;
    public IReadOnlyList<string> ExportExtensions => _formats.ExportExtensions;
    public Task<DataWorkbook> ImportAsync(string sourcePath, CancellationToken token) => ReadAsync(() => _formats.ImportAsync(sourcePath, token), token);
    public Task<string> ExportAsync(DataWorkbook workbook, string destinationPath, CancellationToken token) => WriteAsync(() => _formats.ExportAsync(workbook, destinationPath, token), token);
    public Task<DataQueryResult> ExecuteReadOnlyAsync(DataWorkbook workbook, string sql, int maxRows, CancellationToken token) => ReadAsync(() => _queries.ExecuteReadOnlyAsync(workbook, sql, maxRows, token), token);
}
