using Haven.Application;
using CakeOS.Cui.Themes;

namespace CakeOS.Apps.Boards.App;

/// <summary>Host-owned access to the canonical Data artifact, never a copied row model.</summary>
public interface IBoardsDatabaseSource
{
    CuiThemePreferenceContext? DatabaseTheme => null;
    Task<DataRecordSession> CreateDatabaseAsync(string title, CancellationToken token = default);
    Task<DataRecordSession> OpenDatabaseAsync(Guid workbookID, CancellationToken token = default);
}

/// <summary>Only hosts able to list authorised originals can offer new Data links.</summary>
public interface IBoardsDataLibrary : IBoardsDatabaseSource
{
    Task<IReadOnlyList<DataWorkbookSummary>> ListWorkbooksAsync(CancellationToken token);
    Task<DataPinnedRevision> PinAsync(DataArtifactReference source, CancellationToken token);
    Task<DataRecordSession> OpenPinnedAsync(DataPinnedRevision pin, CancellationToken token);
}
