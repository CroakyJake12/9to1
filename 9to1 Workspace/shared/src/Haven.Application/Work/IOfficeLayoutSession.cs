namespace Haven.Application;

/// <summary>Read-only layout and conversion of one detached document. The caller
/// owns the local editor, the permissions and the final destination.</summary>
public interface IOfficeLayoutSession : IAsyncDisposable
{
    string SourceFormat { get; }
    IReadOnlyList<OfficePage> Pages { get; }
    Task<WriteEngineTile> RenderPageAsync(int index, int longestEdge, CancellationToken cancellationToken);
    Task<byte[]> ConvertAsync(string format, CancellationToken cancellationToken);
}

public readonly record struct OfficePage(int WidthTwips, int HeightTwips);
