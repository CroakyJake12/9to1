using Haven.Application;
using HavenOS.Apps.Dev;
using PageView = Haven.Desktop.Services.DeveloperPagedProjectExplorerProjection.Page;
using PageRequest = Haven.Desktop.Services.DeveloperPagedProjectExplorerProjection.Request;
using FolderScope = Haven.Desktop.Services.DeveloperPagedProjectExplorerProjection.Scope;

namespace Haven.Desktop.Services;

/// <summary>Consumes metadata only. The composing owner must supply the exact admitted
/// project/root pair, and keep the borrowed witness and original READ alive until RetireAsync
/// drains. A project switch retires this instance and obtains a separately admitted pair.
/// This owner never derives file or registration authority from directory metadata.</summary>
internal sealed class DeveloperPagedProjectExplorerOwner(
    DeveloperProjectReference project,
    Func<string, IDeveloperProjectDirectoryMetadataCursor?, CancellationToken,
        Task<DeveloperProjectDirectoryMetadataResult>> readPage)
{
    internal sealed record FolderRefusal(FolderScope Target, DeveloperProjectDirectoryMetadataRefusal Reason)
    {
        public bool CanRetry => Reason is DeveloperProjectDirectoryMetadataRefusal.FolderChanged or
            DeveloperProjectDirectoryMetadataRefusal.InvalidCursor;
    }
    internal sealed record Observation(PageView? Page, FolderRefusal? Refusal, bool IsLoading);

    private readonly object _gate = new();
    private readonly DeveloperPagedProjectExplorerProjection _view = new();
    private TaskCompletionSource? _inFlight;
    private FolderRefusal? _refusal;
    private bool _retired;
    private (Guid PageId, FolderScope Target, IDeveloperProjectDirectoryMetadataCursor Value)? _next;

    public Observation Current
    {
        get { lock (_gate) return new(_view.Current, _refusal, !_retired && _inFlight is not null); }
    }

    public DeveloperPagedProjectExplorerProjection.Row? Select(PageView visible, object? selection)
    {
        lock (_gate)
            return !_retired && _inFlight is null && ReferenceEquals(visible, _view.Current)
                ? _view.FindCurrentSelection(visible.Target, selection) : null;
    }

    public Task<bool> RootAsync(CancellationToken cancellationToken) =>
        NavigateAsync(() => _view.Restart(new(project, "")), cancellationToken);

    public Task<bool> UpAsync(PageView visible, CancellationToken cancellationToken) =>
        NavigateAsync(() =>
        {
            if (!ReferenceEquals(visible, _view.Current) || visible.Target.Folder.Length == 0) return null;
            var separator = visible.Target.Folder.LastIndexOf('/');
            return _view.Restart(visible.Target with { Folder = separator < 0 ? "" : visible.Target.Folder[..separator] });
        }, cancellationToken);

    public Task<bool> EnterAsync(PageView visible, object? selection, CancellationToken cancellationToken) =>
        NavigateAsync(() =>
        {
            if (!ReferenceEquals(visible, _view.Current)) return null;
            var row = _view.FindCurrentSelection(visible.Target, selection);
            return row is { Kind: DeveloperProjectDirectoryMetadataKind.Directory, RelativePath: { } path }
                ? _view.Restart(new(project, path))
                : null;
        }, cancellationToken);

    public Task<bool> RefreshAsync(PageView visible, CancellationToken cancellationToken) =>
        NavigateAsync(() => ReferenceEquals(visible, _view.Current) ? _view.Restart(visible.Target) : null,
            cancellationToken);

    public Task<bool> RetryAsync(FolderRefusal refusal, CancellationToken cancellationToken) =>
        NavigateAsync(() => ReferenceEquals(refusal, _refusal) && refusal.CanRetry
            ? _view.Restart(refusal.Target) : null, cancellationToken);

    public Task<bool> NextAsync(PageView visible, CancellationToken cancellationToken) =>
        NavigateAsync(() => ReferenceEquals(visible, _view.Current) && _next is { } next &&
                next.PageId == visible.Id && next.Target == visible.Target
            ? _view.TryTakeNext(visible.Target, visible.Id) : null, cancellationToken);

    private Task<bool> NavigateAsync(Func<PageRequest?> select, CancellationToken cancellationToken)
    {
        PageRequest request;
        IDeveloperProjectDirectoryMetadataCursor? cursor;
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_retired || _inFlight is not null || cancellationToken.IsCancellationRequested ||
                select() is not { } accepted) return Task.FromResult(false);
            request = accepted;
            cursor = request.AfterPageId.HasValue ? _next?.Value : null;
            _next = null; // Clear before any await, including forward consumption.
            _refusal = null;
            completion = _inFlight = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        return ReadAsync(request, cursor, completion, cancellationToken);
    }

    private async Task<bool> ReadAsync(PageRequest request, IDeveloperProjectDirectoryMetadataCursor? cursor,
        TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        try
        {
            var result = await readPage(request.Target.Folder, cursor, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_retired) return false;
                switch (result)
                {
                    case DeveloperProjectDirectoryMetadataResult.Observed observed when _view.TryPublish(request, observed.Page):
                        if (observed.Page.Next is { } continuation && _view.Current is { } visible)
                            _next = (visible.Id, visible.Target, continuation);
                        return true;
                    case DeveloperProjectDirectoryMetadataResult.Refused refused when Enum.IsDefined(refused.Reason):
                        _view.Invalidate();
                        _refusal = new(request.Target, refused.Reason);
                        return true;
                    default:
                        throw new InvalidOperationException("The directory witness returned an invalid page.");
                }
            }
        }
        catch
        {
            lock (_gate) _view.Invalidate();
            throw;
        }
        finally
        {
            lock (_gate)
            {
                completion.SetResult();
                _inFlight = null;
            }
        }
    }

    /// <summary>Immediately forgets the observation and cursor, then joins the original
    /// metadata operation. The caller observes that operation's original faults separately.
    /// Dispose the borrowed witness in the composing owner only after this join completes.</summary>
    public Task RetireAsync()
    {
        lock (_gate)
        {
            _retired = true;
            _view.Invalidate();
            _next = null;
            _refusal = null;
            return _inFlight?.Task ?? Task.CompletedTask;
        }
    }
}
