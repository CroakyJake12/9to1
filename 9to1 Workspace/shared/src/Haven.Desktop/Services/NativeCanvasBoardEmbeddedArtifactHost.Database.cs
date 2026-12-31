using CakeOS.Apps.Boards.App;
using Haven.Application;
using CakeOS.Cui.Themes;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class NativeCanvasBoardEmbeddedArtifactHost : IBoardsDataLibrary
{
    public CuiThemePreferenceContext? DatabaseTheme => _theme;
    public async Task<IReadOnlyList<DataWorkbookSummary>> ListWorkbooksAsync(CancellationToken token)
    {
        DemandAlive();
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(_appLifetime, _tabLifetime, token);
        var library = _provider.GetRequiredService<DataLocalRecordSessionFactory>();
        var result = await Task.Run(() => library.ListAsync(_profileId, scope.Token), scope.Token);
        DemandAlive();
        return result;
    }

    public Task<DataRecordSession> CreateDatabaseAsync(string title, CancellationToken token = default) =>
        _provider.GetRequiredService<DataLocalRecordSessionFactory>()
            .CreateAsync(_profileId, title, token, _tabLifetime);

    public Task<DataRecordSession> OpenDatabaseAsync(Guid workbookID, CancellationToken token = default) =>
        _provider.GetRequiredService<DataLocalRecordSessionFactory>()
            .OpenAsync(_profileId, workbookID, token, _tabLifetime);
}
