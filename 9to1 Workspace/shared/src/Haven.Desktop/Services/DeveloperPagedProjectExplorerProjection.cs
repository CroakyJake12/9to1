using System.Collections.Immutable;
using System.Globalization;
using Haven.Application;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>Presentation state only. This never owns or exposes the native cursor, issues a
/// Home admission, claims a whole-project manifest, or performs either directory or file IO.</summary>
internal sealed class DeveloperPagedProjectExplorerProjection
{
    internal sealed record Scope(DeveloperProjectReference Project, string Folder);
    internal sealed record Request(Guid Id, Scope Target, Guid? AfterPageId);
    internal enum Continuation { End, Available, Consumed }
    internal sealed record Row(string Name, DeveloperProjectDirectoryMetadataKind Kind,
        string SelectionKey, string? RelativePath)
    {
        // Selectable is only a current metadata row; the caller still needs exact source admission.
        public bool CanSelect => RelativePath is not null;
    }
    internal sealed record Page(Guid Id, Scope Target, ImmutableArray<Row> Rows,
        int OmittedUnsafeNames, Continuation Next);

    private const int MaximumNativePageRows = 100;
    private const int MaximumRelativePathCharacters = 2048;
    private readonly object _gate = new();
    private Request? _pending;
    private Page? _current;

    public Page? Current { get { lock (_gate) return _current; } }

    /// <summary>A navigation or explicit retry invalidates the prior page and any in-flight result.
    /// The separate source owner decides whether the resulting request can actually be admitted.</summary>
    public Request Restart(Scope target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(target.Project);
        ArgumentNullException.ThrowIfNull(target.Folder);
        if (!IsSafeFolder(target.Folder)) throw new ArgumentException("Expected a bounded project-relative folder.", nameof(target));
        lock (_gate)
        {
            _current = null;
            return _pending = new(Guid.NewGuid(), target, AfterPageId: null);
        }
    }

    public void Invalidate()
    {
        lock (_gate) { _pending = null; _current = null; }
    }

    /// <summary>Only the exact admitted presentation request may replace the visible page.
    /// Store only whether the native owner supplied a continuation, not its token.</summary>
    public bool TryPublish(Request request, DeveloperProjectDirectoryMetadataPage observed)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(observed);
        lock (_gate)
        {
            if (!ReferenceEquals(request, _pending)) return false;
            // One issued request has one terminal response. A malformed response
            // cannot leave an old page actionable or be retried on the same ticket.
            _pending = null;
            _current = null;
            var entries = observed.Entries.Take(MaximumNativePageRows + 1).ToArray();
            if (observed.OmittedUnsafeNames < 0 || entries.Length > MaximumNativePageRows ||
                observed.OmittedUnsafeNames > MaximumNativePageRows - entries.Length)
                return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            var rows = ImmutableArray.CreateBuilder<Row>(entries.Length);
            var pageId = Guid.NewGuid();
            foreach (var entry in entries)
            {
                if (entry is null || !IsSafeLeaf(entry.Name) || !Enum.IsDefined(entry.Kind) || !names.Add(entry.Name))
                    return false;
                var suffix = request.Target.Folder.Length == 0 ? entry.Name : request.Target.Folder + "/" + entry.Name;
                var canSelect = entry.Kind != DeveloperProjectDirectoryMetadataKind.Unavailable &&
                    suffix.Length <= MaximumRelativePathCharacters &&
                    (entry.Kind != DeveloperProjectDirectoryMetadataKind.Directory || IsSafeFolder(suffix));
                rows.Add(new(entry.Name, entry.Kind, SelectionKey(pageId, rows.Count), canSelect ? suffix : null));
            }
            _current = new(pageId, request.Target, rows.MoveToImmutable(), observed.OmittedUnsafeNames,
                observed.Next is null ? Continuation.End : Continuation.Available);
            return true;
        }
    }

    /// <summary>Consumes the visible page's presentation continuation before any async source
    /// operation can start. The source owner must independently consume its actual native cursor.</summary>
    public Request? TryTakeNext(Scope currentTarget, Guid visiblePageId)
    {
        lock (_gate)
        {
            if (_pending is not null || _current is not { Next: Continuation.Available } visible ||
                visible.Id != visiblePageId || visible.Target != currentTarget)
                return null;
            _current = visible with { Next = Continuation.Consumed };
            return _pending = new(Guid.NewGuid(), visible.Target, visible.Id);
        }
    }

    public Row? FindCurrentSelection(Scope currentTarget, object? selectionKey)
    {
        lock (_gate)
        {
            if (_pending is not null || _current is not { } visible || visible.Target != currentTarget ||
                selectionKey is not string key || key.Length is < 34 or > 35 || key[32] != ':' ||
                !int.TryParse(key.AsSpan(33), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                (uint)index >= (uint)visible.Rows.Length)
                return null;
            var row = visible.Rows[index];
            return row.CanSelect && StringComparer.Ordinal.Equals(key, row.SelectionKey) ? row : null;
        }
    }

    private static string SelectionKey(Guid pageId, int index) =>
        pageId.ToString("N") + ":" + index.ToString(CultureInfo.InvariantCulture);

    private static bool IsSafeFolder(string folder) =>
        folder.Length <= MaximumRelativePathCharacters && (folder.Length == 0 ||
            folder.Split('/') is { Length: <= 16 } parts && parts.All(IsSafeLeaf));

    private static bool IsSafeLeaf(string leaf) =>
        !string.IsNullOrWhiteSpace(leaf) && leaf.Length <= 255 && leaf is not ("." or "..") &&
        !leaf.Any(c => c is '/' or '\\' or ':' || char.IsControl(c));
}
