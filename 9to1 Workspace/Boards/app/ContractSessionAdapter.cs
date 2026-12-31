// Bridges the CUI editor's working model to the durable contract session.
// The worker RichBoardDocument stays the editable surface; every merge projects
// user deltas into HavenRichNotes through typed contract ops, preserving
// contract-only state (runs, extra table cells, canvas, attachments, unknown
// block kinds) by writing back ONLY fields that changed versus the baseline.
// Single persistence path: JsonFileHavenBoardStore (.9to1board schema v2).

using System.Text.Json;
using CakeOS.Apps.Boards.Contract;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace CakeOS.Apps.Boards.App;

public enum BoardBlockAction { MoveUp, MoveDown, Duplicate, Delete }
public enum BoardTableCellAction { MergeRight, MergeDown, Split }
public sealed record BoardBlockActionRequest(BoardBlockActionTarget Target, BoardBlockAction Action);
public sealed record BoardBlockMoveRequest(BoardBlockActionTarget Target, int DestinationIndex);
public sealed record BoardBlockActionTarget(Guid OwnerId, long Revision, string PageId, string BlockId,
    string ViewStamp, int ViewIndex, int ViewCount);
public sealed record BoardBlockActionResult(bool Applied, string Code, string? SelectedBlockId, string? Message = null);
public sealed record BoardBlockConversionCapability(bool CanApply, string Code);

public sealed partial class ContractSessionAdapter : IRichBoardSession, IBoardTextRangeSession, IBoardSessionCapabilities,
    IBoardSessionLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly JsonFileHavenBoardStore? _store;
    private readonly RichBoardSession _real;
    private readonly SemaphoreSlim _mergeGate = new(1, 1);
    private readonly RichBoardDocument _view = new() { Title = "Untitled board", Sections = [] };
    private string _baselineJson = "{}";
    private string? _lastError;
    private volatile bool _disposed;
    bool IBoardSessionLifetime.IsDisposed => _disposed;
    private readonly bool _canSwitchBoard;
    private readonly bool _canSaveAs;
    private readonly Guid _textOwner = Guid.NewGuid();
    private BoardTextSelection? _issuedTextSelection;

    private ContractSessionAdapter(JsonFileHavenBoardStore? store, RichBoardSession real,
        bool canSwitchBoard = true, bool canSaveAs = true)
    {
        _store = store;
        _real = real;
        _canSwitchBoard = canSwitchBoard;
        _canSaveAs = canSaveAs;
        _real.StatusChanged += (_, status) => StatusChanged?.Invoke(this, Status);
    }

    public static async Task<ContractSessionAdapter> OpenAsync(
        JsonFileHavenBoardStore store, string? path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        RichBoardSession real;
        if (string.IsNullOrWhiteSpace(path))
        {
            var fallback = DefaultBoardPath();
            if (!File.Exists(fallback) && !File.Exists(fallback + ".bak"))
                return await CreateNewAtPathAsync(store, fallback, cancellationToken).ConfigureAwait(false);
            real = await RichBoardSession.OpenAtPathAsync(store, fallback, cancellationToken).ConfigureAwait(false);
        }
        else if (IsMemoryPath(path))
        {
            real = await RichBoardSession.CreateNewAsync(store, "Untitled board", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Opening is exact; creation normalizes to a visible .9to1board document.
            // A bare name whose .9to1board sibling exists opens that sibling.
            var full = Path.GetFullPath(path.Trim());
            if (!File.Exists(full) && !full.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(full + ".9to1board"))
                full = full + ".9to1board";
            real = File.Exists(full)
                ? await RichBoardSession.OpenAtPathAsync(store, full, cancellationToken).ConfigureAwait(false)
                : await CreateAtAsync(store, EnsureBoardExtension(full),
                    Path.GetFileNameWithoutExtension(full), cancellationToken).ConfigureAwait(false);
        }

        var adapter = new ContractSessionAdapter(store, real);
        adapter.RefreshView();
        return adapter;
    }

    /// <summary>Opens a detached, non-persisting view over an already validated document.</summary>
    public static Task<ContractSessionAdapter> OpenReadOnlyAsync(HavenBoardDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var adapter = new ContractSessionAdapter(null, RichBoardSession.OpenReadOnly(document));
        adapter.RefreshView();
        return Task.FromResult(adapter);
    }

    /// <summary>Opens an editable detached document whose only persistence path is the
    /// caller's explicit callback. The callback is invoked after projection and validation.</summary>
    public static Task<ContractSessionAdapter> OpenExternallyWritableAsync(
        HavenBoardDocument document,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<bool>> save)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(save);
        var adapter = new ContractSessionAdapter(null,
            RichBoardSession.OpenExternallyWritable(document, save), canSwitchBoard: false, canSaveAs: false);
        adapter.RefreshView();
        return Task.FromResult(adapter);
    }

    /// <summary>Opens the Boards splash placeholder: a detached document with no file and no store
    /// behind it, whose only save path is an honest refusal. Board switching deliberately stays
    /// enabled, because choosing which board to open IS the splash's job.</summary>
    public static Task<ContractSessionAdapter> OpenSplashPlaceholderAsync(HavenBoardDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var adapter = new ContractSessionAdapter(null, RichBoardSession.OpenExternallyWritable(document,
            (_, _) => ValueTask.FromException<bool>(
                new InvalidOperationException("No board is open to save. Choose a board or create one."))));
        adapter.RefreshView();
        return Task.FromResult(adapter);
    }

    /// <summary>Creates and durably saves a new board at a distinct local path.</summary>
    public static async Task<ContractSessionAdapter> CreateNewAtPathAsync(
        JsonFileHavenBoardStore store, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = EnsureBoardExtension(Path.GetFullPath(path.Trim()));
        if (Directory.Exists(fullPath) || File.Exists(fullPath) || File.Exists(fullPath + ".bak"))
            throw new IOException("A board or recovery backup already exists at that location. Choose a different file name.");

        var title = Path.GetFileNameWithoutExtension(fullPath);
        var real = await RichBoardSession.CreateNewAsync(store, title, cancellationToken).ConfigureAwait(false);
        try
        {
            await real.SaveAsAsync(fullPath, cancellationToken).ConfigureAwait(false);
            var adapter = new ContractSessionAdapter(store, real);
            adapter.RefreshView();
            return adapter;
        }
        catch
        {
            await real.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<RichBoardSession> CreateAtAsync(
        JsonFileHavenBoardStore store, string path, string title, CancellationToken cancellationToken)
    {
        var created = await RichBoardSession.CreateNewAsync(store, title, cancellationToken).ConfigureAwait(false);
        await created.SaveAsAsync(path, cancellationToken).ConfigureAwait(false);
        await created.SaveAsync(cancellationToken).ConfigureAwait(false);
        return created;
    }

    public static string DefaultBoardPath()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents) || !Directory.Exists(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(documents, "9to1 Boards", "Board.9to1board");
    }

    private string? _localRecoveryPath;
    internal void SetLocalRecoveryNotice(string message) => SetError(message);
    public bool IsLocalDraft => _localRecoveryPath is not null && string.Equals(_localRecoveryPath, _real.FilePath,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static async Task<ContractSessionAdapter> OpenLocalDraftAsync(JsonFileHavenBoardStore store,
        string recoveryPath, string? destination, string? expectedHash, Action<string, string> saved,
        CancellationToken token = default, LocalBoardWriteLease? heldLease = null)
    {
        var real = heldLease is null
            ? await RichBoardSession.OpenRecoverableAsync(store, recoveryPath, destination, expectedHash, token).ConfigureAwait(false)
            : await RichBoardSession.OpenRecoverableUnderLeaseAsync(store, recoveryPath, destination, expectedHash, heldLease, token).ConfigureAwait(false);
        real.LocalFileSaved += saved;
        var adapter = new ContractSessionAdapter(store, real) { _localRecoveryPath = Path.GetFullPath(recoveryPath) };
        adapter.RefreshView();
        return adapter;
    }

    public RichBoardDocument Document => _view;
    /// <summary>Returns a full detached contract document snapshot for host metadata.</summary>
    public async Task<HavenBoardDocument> GetDetachedContractDocumentAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            return HavenBoardDocumentCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(_real.Document, Json));
        }
        finally { _mergeGate.Release(); }
    }
    public string Snapshot => JsonSerializer.Serialize(_view, Json);
    public bool CanEdit => !_real.IsReadOnly;
    public bool CanImportLocalAttachments => !_disposed && _real.CanImportLocalAttachments;
    public bool CanSwitchBoard => _canSwitchBoard;
    public bool CanSaveAs => _canSaveAs;
    public bool HasUnsavedChanges => _real.HasUnsavedChanges ||
        !string.Equals(_baselineJson, ProjectedViewJson(), StringComparison.Ordinal);
    private void EnsureEditable()
    {
        if (!CanEdit) throw new InvalidOperationException("This board source is open read-only.");
    }
    public string Status => _lastError ?? (IsLocalDraft && !_real.HasUnsavedChanges ? "Saved locally — draft" : _real.Status);
    public string? FilePath => _real.FilePath;
    public string? ConflictRecoveryPath => _real.LastConflictRecoveryPath;
    public event EventHandler<string>? StatusChanged;

    /// <summary>Monotonic contract revision for cache invalidation.</summary>
    public long DocumentVersion => _real.HasRichNotes ? _real.Rich.Version : -1;

    public IReadOnlyList<RichStyleView> Styles =>
        _real.HasRichNotes
            ? _real.Rich.Styles
                .OrderBy(s => s.IsBuiltIn ? 0 : 1)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => new RichStyleView
                {
                    Id = s.Id,
                    Name = s.Name,
                    IsBuiltIn = s.IsBuiltIn,
                    BlockKind = s.BlockKind.ToString().ToLowerInvariant(),
                    Bold = s.Bold,
                    Italic = s.Italic,
                    Underline = s.Underline,
                    Strike = s.StrikeThrough,
                    Baseline = s.Baseline.ToString().ToLowerInvariant(),
                    FontFamily = s.FontFamily,
                    FontSize = s.FontSize,
                    LineSpacing = s.LineSpacing,
                    Foreground = s.Foreground,
                    Background = s.Background,
                    Alignment = s.Alignment.ToString().ToLowerInvariant(),
                    IndentLevel = s.IndentLevel
                }).ToArray()
            : [];

    private static string TextViewStamp(RichBoardBlock block) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(block, Json)));

    public BoardTextSelection? CaptureTextSelection(string pageId, string blockId, int anchor, int caret)
    {
        if (_disposed) { _issuedTextSelection = null; return null; }
        var block = _view.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == pageId)?
            .Blocks.FirstOrDefault(value => value.Id == blockId);
        if (block is null || block.Kind is not ("paragraph" or "heading") || !BoardTextRanges.Matches(block) ||
            anchor == caret || anchor < 0 || caret < 0 || anchor > block.Text.Length || caret > block.Text.Length)
        { _issuedTextSelection = null; return null; }
        var runs = BoardTextRanges.Selected(block, Math.Min(anchor, caret), Math.Max(anchor, caret));
        var candidate = new BoardTextSelection(_textOwner, DocumentVersion, pageId, blockId, block.Text,
            TextViewStamp(block), anchor, caret, BoardTextRanges.Mark(runs, BoardTextFormat.Bold),
            BoardTextRanges.Mark(runs, BoardTextFormat.Italic), BoardTextRanges.Mark(runs, BoardTextFormat.Underline),
            BoardTextRanges.Mark(runs, BoardTextFormat.StrikeThrough));
        if (candidate != _issuedTextSelection) _issuedTextSelection = candidate;
        return _issuedTextSelection;
    }

    public async ValueTask<BoardTextActionResult> ToggleTextSelectionAsync(BoardTextSelection selection,
        BoardTextFormat format, Func<bool> originStillCurrent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection); ArgumentNullException.ThrowIfNull(originStillCurrent);
        if (_disposed) return new(false, "Disposed");
        if (!Enum.IsDefined(format)) return new(false, "UnsupportedFormat");
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool CurrentView()
            {
                if (_disposed || !ReferenceEquals(selection, _issuedTextSelection) || selection.OwnerId != _textOwner || !originStillCurrent()) return false;
                var current = _view.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == selection.PageId)?
                    .Blocks.FirstOrDefault(block => block.Id == selection.BlockId);
                return current is not null && current.Text == selection.Text && TextViewStamp(current) == selection.ViewStamp;
            }
            if (!CurrentView() || DocumentVersion != selection.Revision) return new(false, "StaleOrReadOnly");
            // Already-typed changes keep their existing separate history entry.
            // Formatting itself remains one transaction of this same owner.
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            var actualBlock = _real.Rich.Sections.SelectMany(section => section.Pages).Single(page => page.Id == selection.PageId)
                .Blocks.Single(value => value.Id == selection.BlockId);
            if (actualBlock.PlainText != selection.Text) return new(false, "StaleText");
            var block = new RichBoardBlock { Text = actualBlock.PlainText, Runs = BoardTextRanges.Copy(actualBlock.Runs) };
            if (!BoardTextRanges.Matches(block)) return new(false, "InconsistentRuns");
            var changed = BoardTextRanges.Toggle(block, Math.Min(selection.Anchor, selection.Caret), Math.Max(selection.Anchor, selection.Caret), format);
            var applied = await _real.MutateIfAsync(rich => CurrentView() && rich.Version == version &&
                rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == selection.PageId)?
                    .Blocks.FirstOrDefault(value => value.Id == selection.BlockId) is { } actual && actual.PlainText == selection.Text,
                rich => HavenRichNotesOps.SetBlockRuns(rich, selection.PageId, selection.BlockId, changed), cancellationToken).ConfigureAwait(false);
            if (!applied) return new(false, "StaleOrReadOnly");
            _issuedTextSelection = null;
            RefreshView();
            return new(true, "Applied");
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> ToggleBlockTextFormatAsync(string pageId, string blockId,
        BoardTextFormat format, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var separator = blockId.IndexOf(':');
            var contractBlockId = separator > 0 ? blockId[..separator] : blockId;
            var actual = _real.Rich.Sections.SelectMany(section => section.Pages)
                .FirstOrDefault(page => page.Id == pageId)?.Blocks.FirstOrDefault(block => block.Id == contractBlockId);
            if (actual is null) return false;
            if (separator > 0)
            {
                if (actual.Kind is not (HavenRichBlockKind.Checklist or HavenRichBlockKind.BulletList or HavenRichBlockKind.NumberedList))
                    return false;
                var itemId = blockId[(separator + 1)..];
                var item = actual.Items.FirstOrDefault(candidate => candidate.Id == itemId);
                if (item is null) return false;
                var enabled = format switch
                {
                    BoardTextFormat.Bold => item.Bold,
                    BoardTextFormat.Italic => item.Italic,
                    BoardTextFormat.Underline => item.Underline,
                    BoardTextFormat.StrikeThrough => item.StrikeThrough,
                    _ => throw new ArgumentOutOfRangeException(nameof(format))
                };
                await _real.MutateAsync(rich => HavenRichNotesOps.SetListItemFormatting(rich, pageId,
                    contractBlockId, itemId,
                    bold: format == BoardTextFormat.Bold ? !enabled : null,
                    italic: format == BoardTextFormat.Italic ? !enabled : null,
                    underline: format == BoardTextFormat.Underline ? !enabled : null,
                    strike: format == BoardTextFormat.StrikeThrough ? !enabled : null), cancellationToken).ConfigureAwait(false);
                RefreshView();
                return true;
            }
            if (actual.Kind is not (HavenRichBlockKind.Paragraph or HavenRichBlockKind.Heading))
                return false;

            var block = new RichBoardBlock { Text = actual.PlainText, Runs = BoardTextRanges.Copy(actual.Runs) };
            if (!BoardTextRanges.Matches(block)) return false;
            List<HavenRichTextRun> changed;
            if (block.Text.Length == 0)
            {
                var runs = block.Runs.Count == 0 ? new List<HavenRichTextRun> { new() } : block.Runs;
                var enable = runs.Any(run => !BoardTextRanges.Enabled(run, format));
                foreach (var run in runs) BoardTextRanges.Set(run, format, enable);
                changed = BoardTextRanges.Copy(runs);
            }
            else
            {
                changed = BoardTextRanges.Toggle(block, 0, block.Text.Length, format);
            }

            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetBlockRuns(rich, pageId, contractBlockId, changed), cancellationToken).ConfigureAwait(false);
            RefreshView();
            return true;
        }
        finally { _mergeGate.Release(); }
    }

    // Each rendered grip gets one exact ticket for this view. Keep the whole
    // current-view set so rendering later rows cannot invalidate earlier ones.
    private readonly object _blockActionTicketGate = new();
    private readonly List<BoardBlockActionTarget> _issuedBlockActions = [];
    private string? _issuedBlockActionViewStamp;
    private bool IsIssuedBlockAction(BoardBlockActionTarget target)
    {
        lock (_blockActionTicketGate)
            return _issuedBlockActions.Any(issued => ReferenceEquals(target, issued));
    }
    private string BlockActionStamp() => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(_view, Json)));

    /// <summary>Content fence for one projected list row: the row's own content, its position
    /// inside its parent list and that list's row count.</summary>
    private static string ListRowStamp(RichBoardBlock row, int index, int count) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new object[] { index, count, row }, Json)));

    /// <summary>True while an issued row ticket still describes the row it was captured for.</summary>
    /// <remarks>
    /// Whole-block tickets are fenced on the whole page view (BlockActionStamp), which is the right
    /// rule for a block being reordered among its siblings. Projected list rows are different: they
    /// are children of one list block, not siblings of every block on the page. Under the whole-view
    /// rule ANY edit anywhere in the board invalidated a freshly captured row ticket - including the
    /// deferred merge that MarkDirty starts without awaiting for an ordinary typing edit, which
    /// refreshes the view a moment later and made the refusal timing-dependent. The result was the
    /// owner's list-row complaint: the grip's move/duplicate/delete and pointer drags answered
    /// StaleOrReadOnly. The row's own content and its position inside the list are what the grip and
    /// the pointer were actually measured against, so those are what must still hold. The real
    /// document is still re-checked after pending merges are joined (Applicable), and the mutation
    /// still runs under the merge gate against the version taken there; an edit to the row itself,
    /// or any change to the list's shape, continues to invalidate the ticket.
    /// </remarks>
    private bool CurrentListRowTicket(BoardBlockActionTarget target)
    {
        var split = target.BlockId.IndexOf(':');
        if (split < 1) return false;
        var parent = target.BlockId[..split] + ":";
        var page = _view.Sections.SelectMany(section => section.Pages)
            .FirstOrDefault(value => value.Id == target.PageId);
        var rows = page?.Blocks.Where(row => row.Id.StartsWith(parent, StringComparison.Ordinal)).ToArray();
        if (rows is null || rows.Length != target.ViewCount) return false;
        var at = Array.FindIndex(rows, row => row.Id == target.BlockId);
        return at == target.ViewIndex && ListRowStamp(rows[at], at, rows.Length) == target.ViewStamp;
    }

    /// <summary>A transient current-owner ticket, never another document/history.
    /// Projection child ids and ink identities are not whole contract blocks.</summary>
    public BoardBlockActionTarget? CaptureBlockAction(string pageId, string blockId)
    {
        if (_disposed) return null;
        var page = _view.Sections.SelectMany(section => section.Pages).FirstOrDefault(value => value.Id == pageId);
        var index = page?.Blocks.FindIndex(block => block.Id == blockId) ?? -1;
        if (page is null || index < 0 ||
            page.Blocks[index].Kind is not ("paragraph" or "heading" or "table" or "image" or "drawing" or "divider" or "graph" or
                "checklist" or "bulleted" or "numbered" or "database" or "tabber"))
        { return null; }
        var count = page.Blocks.Count;
        string? rowStamp = null;
        if (blockId.Contains(':'))
        {
            var parent = blockId[..blockId.IndexOf(':')];
            var rows = page.Blocks.Where(row => row.Id.StartsWith(parent + ":", StringComparison.Ordinal)).ToArray();
            index = Array.FindIndex(rows, row => row.Id == blockId); count = rows.Length;
            if (index < 0 || page.Blocks.First(row => row.Id == blockId).Kind is not ("checklist" or "bulleted" or "numbered")) return null;
            rowStamp = ListRowStamp(rows[index], index, count);
        }
        var viewStamp = BlockActionStamp();
        lock (_blockActionTicketGate)
        {
            if (!string.Equals(_issuedBlockActionViewStamp, viewStamp, StringComparison.Ordinal))
            {
                _issuedBlockActions.Clear();
                _issuedBlockActionViewStamp = viewStamp;
            }
            var candidate = new BoardBlockActionTarget(_textOwner, DocumentVersion, pageId, blockId,
                rowStamp ?? viewStamp, index, count);
            var issued = _issuedBlockActions.FirstOrDefault(value => value == candidate);
            if (issued is not null) return issued;
            _issuedBlockActions.Add(candidate);
            return candidate;
        }
    }

    public async ValueTask<BoardBlockActionResult> ApplyBlockActionAsync(BoardBlockActionTarget target,
        BoardBlockAction action, Func<bool> originStillEditable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(originStillEditable);
        if (_disposed) return new(false, "Disposed", null);
        if (!Enum.IsDefined(action)) return new(false, "UnsupportedAction", null);
        if (target.BlockId.Contains(':')) return await ApplyListActionAsync(target, action, null, originStillEditable, cancellationToken);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool CurrentView() => !_disposed && IsIssuedBlockAction(target) &&
                target.OwnerId == _textOwner && originStillEditable() && target.ViewStamp == BlockActionStamp();
            if (!CurrentView() || target.Revision != DocumentVersion) return new(false, "StaleOrReadOnly", null);
            if ((action == BoardBlockAction.MoveUp && target.ViewIndex == 0) ||
                (action == BoardBlockAction.MoveDown && target.ViewIndex == target.ViewCount - 1))
                return new(false, "AtBoundary", target.BlockId);
            // Pending typed edits retain their existing separate transaction.
            // Initial refusals never merge. A later refusal may leave that
            // typed-edit transaction, but never pushes an empty block action.
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich)
            {
                if (!CurrentView() || rich.Version != version) return false;
                var page = rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(value => value.Id == target.PageId);
                var index = page?.Blocks.FindIndex(block => block.Id == target.BlockId) ?? -1;
                return page is not null && index >= 0 &&
                    (action != BoardBlockAction.MoveUp || index > 0) &&
                    (action != BoardBlockAction.MoveDown || index < page.Blocks.Count - 1);
            }
            if (!Applicable(_real.Rich)) return new(false, "StaleOrBoundary", null);
            var source = _real.Rich.Sections.SelectMany(section => section.Pages).Single(p => p.Id == target.PageId);
            var index = source.Blocks.FindIndex(b => b.Id == target.BlockId);
            string? selected = target.BlockId;
            var destination = index;
            if (action is BoardBlockAction.MoveUp or BoardBlockAction.MoveDown)
                destination = await BoardsEngine.MoveIndexAsync(source, target.BlockId,
                    index + (action == BoardBlockAction.MoveUp ? -1 : 1), cancellationToken).ConfigureAwait(false);
            else if (action == BoardBlockAction.Delete)
                selected = await BoardsEngine.DeleteAsync(source, target.BlockId, cancellationToken).ConfigureAwait(false);

            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                switch (action)
                {
                    case BoardBlockAction.MoveUp:
                    case BoardBlockAction.MoveDown:
                        HavenRichNotesOps.MoveBlock(rich, target.PageId, target.BlockId, destination); break;
                    case BoardBlockAction.Duplicate:
                        selected = HavenRichNotesOps.DuplicateBlock(rich, target.PageId, target.BlockId).Id; break;
                    case BoardBlockAction.Delete:
                        HavenRichNotesOps.RemoveBlock(rich, target.PageId, target.BlockId); break;
                }
            }, cancellationToken).ConfigureAwait(false);
            if (!applied) return new(false, "StaleOrReadOnly", null);
            RefreshView();
            return new(true, "Applied", selected);
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Reports implemented lossless mappings; this is not mutation authority.</summary>
    public BoardBlockConversionCapability GetBlockConversionCapability(BoardBlockActionTarget target,
        HavenRichBlockKind kind)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_disposed) return new(false, "Disposed");
        return GetBlockConversionCapability(target.PageId, target.BlockId, kind);
    }

    /// <summary>Reports whether a whole canonical block can change kind without losing content.
    /// Projected parent:item identities are deliberately not whole-list conversion targets.</summary>
    public BoardBlockConversionCapability GetBlockConversionCapability(string pageId, string blockId,
        HavenRichBlockKind kind)
    {
        if (_disposed) return new(false, "Disposed");
        if (blockId.Contains(':')) return new(false, "UnsupportedConversion");
        var block = _real.Rich.Sections.SelectMany(section => section.Pages)
            .FirstOrDefault(page => page.Id == pageId)?.Blocks.FirstOrDefault(value => value.Id == blockId);
        if (block is null) return new(false, "TargetNotFound");
        return ConversionCapability(_real.Rich, block, kind);
    }

    /// <summary>Converts the exact menu target in one transaction without replacing its payload.</summary>
    public async ValueTask<BoardBlockActionResult> ApplyBlockConversionAsync(BoardBlockActionTarget target,
        HavenRichBlockKind kind, Func<bool> originStillEditable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(originStillEditable);
        if (_disposed) return new(false, "Disposed", null);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool CurrentView() => !_disposed && IsIssuedBlockAction(target) && target.OwnerId == _textOwner &&
                originStillEditable() && (target.BlockId.Contains(':') ? CurrentListRowTicket(target)
                    : target.ViewStamp == BlockActionStamp());
            if (!CurrentView() || target.Revision != DocumentVersion) return new(false, "StaleOrReadOnly", null);
            var capability = GetBlockConversionCapability(target, kind);
            if (!capability.CanApply) return new(false, capability.Code, target.BlockId);
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich)
            {
                if (!CurrentView() || rich.Version != version) return false;
                var block = rich.Sections.SelectMany(section => section.Pages)
                    .FirstOrDefault(page => page.Id == target.PageId)?.Blocks.FirstOrDefault(value => value.Id == target.BlockId);
                return block is not null && ConversionCapability(rich, block, kind).CanApply;
            }
            string? selected = target.BlockId;
            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                var block = rich.Sections.SelectMany(section => section.Pages).Single(page => page.Id == target.PageId)
                    .Blocks.Single(value => value.Id == target.BlockId);
                ConvertBlockPayload(rich, block, kind);
                selected = IsListKind(kind) && block.Items.Count > 0 ? block.Id + ":" + block.Items[0].Id : block.Id;
                HavenRichNotesOps.TouchNotes(rich);
            }, cancellationToken).ConfigureAwait(false);
            if (!applied) return new(false, "StaleOrReadOnly", null);
            RefreshView();
            return new(true, "Applied", selected);
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Moves one issued stable block ticket to a final page index as one undoable mutation.</summary>
    public async ValueTask<BoardBlockActionResult> ApplyBlockMoveAsync(BoardBlockActionTarget target,
        int destinationIndex, Func<bool> originStillEditable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(originStillEditable);
        if (_disposed) return new(false, "Disposed", null);
        if (destinationIndex < 0 || destinationIndex >= target.ViewCount)
            return new(false, "InvalidDestination", null);
        if (target.BlockId.Contains(':')) return await ApplyListActionAsync(target, null, destinationIndex, originStillEditable, cancellationToken);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool CurrentView() => !_disposed && IsIssuedBlockAction(target) &&
                target.OwnerId == _textOwner && originStillEditable() && target.ViewStamp == BlockActionStamp();
            if (!CurrentView() || target.Revision != DocumentVersion) return new(false, "StaleOrReadOnly", null);
            if (destinationIndex == target.ViewIndex) return new(false, "NoChange", target.BlockId);
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich)
            {
                if (!CurrentView() || rich.Version != version) return false;
                var page = rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(value => value.Id == target.PageId);
                var index = page?.Blocks.FindIndex(block => block.Id == target.BlockId) ?? -1;
                return page is not null && index >= 0 && destinationIndex < page.Blocks.Count;
            }
            if (!Applicable(_real.Rich)) return new(false, "StaleOrBoundary", null);
            var source = _real.Rich.Sections.SelectMany(section => section.Pages).Single(p => p.Id == target.PageId);
            var destination = await BoardsEngine.MoveIndexAsync(source, target.BlockId, destinationIndex, cancellationToken)
                .ConfigureAwait(false);
            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                HavenRichNotesOps.MoveBlock(rich, target.PageId, target.BlockId, destination);
            }, cancellationToken).ConfigureAwait(false);
            if (!applied) return new(false, "StaleOrReadOnly", null);
            RefreshView();
            return new(true, "Applied", target.BlockId);
        }
        finally { _mergeGate.Release(); }
    }

    private async ValueTask<BoardBlockActionResult> ApplyListActionAsync(BoardBlockActionTarget target,
        BoardBlockAction? action, int? destination, Func<bool> originStillEditable, CancellationToken token)
    {
        await _mergeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            bool Current() => !_disposed && IsIssuedBlockAction(target) && target.OwnerId == _textOwner &&
                originStillEditable() && CurrentListRowTicket(target);
            if (!Current()) return new(false, "StaleOrReadOnly", null);
            var split = target.BlockId.IndexOf(':'); var parentId = target.BlockId[..split]; var itemId = target.BlockId[(split + 1)..];
            var to = destination ?? (action == BoardBlockAction.MoveUp ? target.ViewIndex - 1 : target.ViewIndex + 1);
            if ((destination is not null || action is BoardBlockAction.MoveUp or BoardBlockAction.MoveDown) &&
                (to < 0 || to >= target.ViewCount || to == target.ViewIndex)) return new(false, "AtBoundary", target.BlockId);
            await MergeCoreAsync(token).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich) => Current() && rich.Version == version &&
                rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == target.PageId)?
                    .Blocks.Any(block => block.Id == parentId && block.Items.Any(item => item.Id == itemId)) == true;
            string? selected = target.BlockId;
            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                if (destination is not null || action is BoardBlockAction.MoveUp or BoardBlockAction.MoveDown)
                    HavenRichNotesOps.MoveListItemTo(rich, target.PageId, parentId, itemId, to);
                else if (action == BoardBlockAction.Duplicate)
                    selected = HavenRichNotesOps.DuplicateListItem(rich, target.PageId, parentId, itemId);
                else if (action == BoardBlockAction.Delete)
                    selected = HavenRichNotesOps.DeleteListItem(rich, target.PageId, parentId, itemId);
            }, token).ConfigureAwait(false);
            if (!applied) return new(false, "StaleOrReadOnly", null);
            RefreshView(); return new(true, "Applied", selected);
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string?> ExitEmptyListItemAsync(string pageId, string viewId, Func<bool> editable,
        CancellationToken token = default)
    {
        var split = viewId.IndexOf(':'); if (split < 1) return null;
        await _mergeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed || !editable()) return null;
            await MergeCoreAsync(token).ConfigureAwait(false);
            var parent = viewId[..split]; var item = viewId[(split + 1)..];
            bool Applicable(HavenRichNotes rich) => !_disposed && editable() &&
                rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == pageId)?
                    .Blocks.FirstOrDefault(block => block.Id == parent)?.Items.Any(row => row.Id == item && string.IsNullOrEmpty(row.Text)) == true;
            string? selected = null;
            var applied = await _real.MutateIfAsync(Applicable,
                rich => selected = HavenRichNotesOps.ExitEmptyListItem(rich, pageId, parent, item), token).ConfigureAwait(false);
            if (applied) RefreshView();
            return selected;
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Reorders a stable table axis as one guarded, undoable document mutation.</summary>
    public async ValueTask<bool> MoveTableAxisAsync(string pageId, string blockId, bool moveRow,
        int fromIndex, int toIndex, Func<bool> originStillSelected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originStillSelected);
        if (_disposed || string.IsNullOrWhiteSpace(pageId) || string.IsNullOrWhiteSpace(blockId) ||
            fromIndex < 0 || toIndex < 0 || fromIndex == toIndex || !originStillSelected())
            return false;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureEditable();
            if (!originStillSelected()) return false;
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich)
            {
                if (_disposed || !originStillSelected() || rich.Version != version) return false;
                var page = rich.Sections.SelectMany(section => section.Pages)
                    .FirstOrDefault(candidate => candidate.Id == pageId);
                var table = page?.Blocks.FirstOrDefault(candidate => candidate.Id == blockId)?.Table;
                if (table is null || table.Rows.Count == 0) return false;
                if (moveRow) return fromIndex < table.Rows.Count && toIndex < table.Rows.Count;
                var columnCount = table.Rows[0].Cells.Count;
                return table.Rows.All(row => row.Cells.Count == columnCount) &&
                    fromIndex < columnCount && toIndex < columnCount;
            }
            if (!Applicable(_real.Rich)) return false;
            var moved = false;
            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                moved = moveRow
                    ? HavenRichNotesOps.MoveTableRow(rich, pageId, blockId, fromIndex, toIndex)
                    : HavenRichNotesOps.MoveTableColumn(rich, pageId, blockId, fromIndex, toIndex);
            }, cancellationToken).ConfigureAwait(false);
            if (!applied || !moved) return false;
            RefreshView();
            return true;
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Applies one selected-cell merge or split as a guarded, undoable contract mutation.</summary>
    public async ValueTask<bool> ApplyTableCellActionAsync(string pageId, string blockId, int row, int column,
        BoardTableCellAction action, Func<bool> originStillSelected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originStillSelected);
        if (_disposed || string.IsNullOrWhiteSpace(pageId) || string.IsNullOrWhiteSpace(blockId) ||
            row < 0 || column < 0 || !originStillSelected())
            return false;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureEditable();
            if (!originStillSelected()) return false;
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            bool Applicable(HavenRichNotes rich)
            {
                if (_disposed || !originStillSelected() || rich.Version != version) return false;
                var page = rich.Sections.SelectMany(section => section.Pages)
                    .FirstOrDefault(candidate => candidate.Id == pageId);
                var table = page?.Blocks.FirstOrDefault(candidate => candidate.Id == blockId)?.Table;
                if (table is null || row >= table.Rows.Count || column >= table.Rows[row].Cells.Count)
                    return false;
                var cell = table.Rows[row].Cells[column];
                return action switch
                {
                    BoardTableCellAction.MergeRight => HavenRichNotesOps.CanMergeTableCellRight(rich, pageId, blockId, row, column),
                    BoardTableCellAction.MergeDown => HavenRichNotesOps.CanMergeTableCellDown(rich, pageId, blockId, row, column),
                    BoardTableCellAction.Split => cell.CoveredByCellId is null && (cell.RowSpan > 1 || cell.ColumnSpan > 1),
                    _ => false
                };
            }
            if (!Applicable(_real.Rich)) return false;
            var appliedAction = false;
            var applied = await _real.MutateIfAsync(Applicable, rich =>
            {
                appliedAction = action switch
                {
                    BoardTableCellAction.MergeRight => HavenRichNotesOps.MergeTableCellRight(rich, pageId, blockId, row, column),
                    BoardTableCellAction.MergeDown => HavenRichNotesOps.MergeTableCellDown(rich, pageId, blockId, row, column),
                    BoardTableCellAction.Split => HavenRichNotesOps.SplitTableCell(rich, pageId, blockId, row, column),
                    _ => false
                };
            }, cancellationToken).ConfigureAwait(false);
            if (!applied || !appliedAction) return false;
            RefreshView();
            return true;
        }
        finally { _mergeGate.Release(); }
    }

    public bool CanUndo => _real.CanUndo;
    public bool CanRedo => _real.CanRedo;

    public async ValueTask<bool> UndoAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Merge pending view edits first so undo steps back through them in order.
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var undone = await _real.UndoAsync(cancellationToken).ConfigureAwait(false);
            RefreshView();
            return undone;
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    public async ValueTask<bool> RedoAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var redone = await _real.RedoAsync(cancellationToken).ConfigureAwait(false);
            RefreshView();
            return redone;
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    public ValueTask OpenAsync(string? path, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Adapter sessions are opened via ContractSessionAdapter.OpenAsync.");

    /// <summary>
    /// Host-tunable typing undo grouping window, forwarded to the canonical session (see
    /// RichBoardSession.HistoryCoalescingWindow). Zero restores one history entry per merge.
    /// </summary>
    public TimeSpan HistoryCoalescingWindow
    {
        get => _real.HistoryCoalescingWindow;
        set => _real.HistoryCoalescingWindow = value;
    }

    public void MarkDirty()
    {
        ThrowIfDisposed();
        EnsureEditable();
        _ = MergeAsync();
        _ = _real.RequestAutosaveAsync();
    }

    public async ValueTask SaveAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureEditable();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var submittedView = JsonSerializer.Serialize(_view, Json);
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            _baselineJson = ProjectedViewJson();
            await _real.SaveAsync(cancellationToken).ConfigureAwait(false);
            await RefreshAfterSaveAsync(submittedView, CancellationToken.None).ConfigureAwait(false);
            _lastError = null;
        }
        catch (Exception error)
        {
            SetError("Save failed: " + FirstLine(error.Message));
            throw;
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    public async ValueTask SaveAsAsync(string path, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureEditable();
        if (!_canSaveAs) throw new InvalidOperationException("This source does not grant Save As access.");
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var submittedView = JsonSerializer.Serialize(_view, Json);
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            _baselineJson = ProjectedViewJson();
            await _real.SaveAsAsync(path, cancellationToken).ConfigureAwait(false);
            await RefreshAfterSaveAsync(submittedView, CancellationToken.None).ConfigureAwait(false);
            _lastError = null;
        }
        catch (Exception error)
        {
            SetError("Save failed: " + FirstLine(error.Message));
            throw;
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    /// <summary>Commits one pointer-drawn stroke as real persisted ink data.</summary>
    public async ValueTask CommitInkStrokeAsync(
        string pageId, IReadOnlyList<(double X, double Y)> points, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
            return;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            await _real.MutateAsync(rich =>
            {
                var target = rich.Sections.SelectMany(s => s.Pages).First(p => p.Id == page.Id);
                HavenRichNotesOps.AddInkStroke(rich, target.Id, new HavenRichInkStroke
                {
                    Points = points.Select(p => new HavenRichInkPoint { X = p.X, Y = p.Y }).ToList(),
                    Width = 2.5,
                    Color = "#FF111111"
                });
            }, cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    /// <summary>Keyboard/non-pointer fallback: appends a small but real ink stroke.</summary>
    public async ValueTask<int> EraseInkAtPageAsync(
        string pageId, double x, double y, double radius = 12, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            var removed = 0;
            await _real.MutateAsync(rich =>
                removed = HavenRichNotesOps.EraseInkAt(rich, page.Id, x, y, radius),
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    /// <summary>Keyboard/non-pointer fallback: appends a small but real ink stroke.</summary>
    public async ValueTask AddSampleInkStrokeAsync(string pageId, CancellationToken cancellationToken = default)
    {
        var random = new Random();
        var x = 40 + random.Next(0, 200);
        var y = 40 + random.Next(0, 80);
        await CommitInkStrokeAsync(pageId,
            [(x, y), (x + 60, y + 20), (x + 120, y - 10)], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Selection belongs to the current view. A focus change cannot
    /// create a document revision or consume an undo step.</summary>
    public ValueTask<bool> SelectInkAtPageAsync(
        string pageId, double x, double y, double radius = 14, CancellationToken cancellationToken = default) =>
        SelectInkAtPageAsync(pageId, x, y, radius, extend: false, cancellationToken);

    internal async ValueTask<bool> SelectInkAtPageAsync(
        string pageId, double x, double y, double radius, bool extend, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(radius) || radius < 0)
            throw new ArgumentException("Choose a point on the page.");
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            var view = _view.Sections.SelectMany(s => s.Pages).Single(p => p.Id == pageId);
            var best = -1;
            var nearest = radius;
            for (var i = 0; i < page.Ink.Count; i++)
            {
                var distance = HavenRichNotesOps.DistanceToInk(page.Ink[i], x, y);
                if (distance > nearest) continue;
                nearest = distance;
                best = i;
            }
            var selected = extend ? view.SelectedInk.ToHashSet() : new HashSet<int>();
            if (best >= 0 && !selected.Add(best)) selected.Remove(best);
            view.SelectedInk = selected.Order().ToArray();
            return selected.Count != 0;
        }
        finally { _mergeGate.Release(); }
    }

    public Task<HavenRichAttachmentRef> ImportAttachmentAsync(
        string sourcePath, CancellationToken cancellationToken = default) =>
        _real.ImportAttachmentAsync(sourcePath, cancellationToken);

    internal async Task<BoardDrawing> CaptureDrawingAsync(string pageId, string blockId, CancellationToken token)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var page = _real.Rich.Sections.SelectMany(section => section.Pages).SingleOrDefault(p => p.Id == pageId);
            if (page?.Blocks.SingleOrDefault(b => b.Id == blockId) is not
                { Kind: HavenRichBlockKind.Drawing, Drawing: { } drawing })
                throw new InvalidDataException("This drawing is no longer on the page.");
            return JsonSerializer.Deserialize<BoardDrawing>(JsonSerializer.SerializeToUtf8Bytes(drawing, Json), Json)
                ?? throw new InvalidDataException("Could not read the drawing.");
        }
        finally { _mergeGate.Release(); }
    }

    private HavenRichImage? ImageFor(string blockId)
    {
        ThrowIfDisposed();
        return _real.HasRichNotes
            ? _real.Rich.Sections.SelectMany(s => s.Pages).SelectMany(p => p.Blocks)
                .FirstOrDefault(b => b.Id == blockId)?.Image
            : null;
    }

    /// <summary>A local board can reference one digest in its own sibling media folder.
    /// A detached Files revision can only resolve embedded content.</summary>
    public async Task<byte[]?> GetImageBytesAsync(string blockId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var image = ImageFor(blockId);
        if (image is null) return null;
        if (image.DataBase64 is { Length: > 0 } data)
            return await Task.Run(() => DecodePicture(data), cancellationToken).ConfigureAwait(false);
        if (!_real.CanImportLocalAttachments || string.IsNullOrWhiteSpace(_real.FilePath) ||
            image.LocalReference is not { } reference || !reference.StartsWith("sidecar:", StringComparison.Ordinal))
            return null;
        var digest = reference["sidecar:".Length..];
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit)) return null;
        try
        {
            var folder = new DirectoryInfo(RichBoardSession.SidecarDirectoryFor(_real.FilePath));
            if (!folder.Exists || folder.LinkTarget is not null) return null;
            var blob = new FileInfo(Path.Combine(folder.FullName, digest + ".blob"));
            if (!blob.Exists || blob.LinkTarget is not null) return null;
            return await CuiRasterAsset.ReadAsync(blob.FullName, image.SizeBytes > 0 ? image.SizeBytes : null,
                digest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal static byte[]? DecodePicture(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 4 * ((CuiRasterAsset.MaxBytes + 2) / 3)) return null;
        try { return Convert.FromBase64String(data); }
        catch (FormatException) { return null; }
    }

    public byte[]? TryGetEmbeddedImageBytes(string blockId) => DecodePicture(ImageFor(blockId)?.DataBase64);

    public Task<HavenAttachmentResolution> ResolveAttachmentAsync(
        string attachmentId, CancellationToken cancellationToken = default)
    {
        var attachment = _real.Rich.Sections
            .SelectMany(s => s.Pages).SelectMany(p => p.Blocks)
            .Select(b => b.Attachment).FirstOrDefault(a => a?.Id == attachmentId)
            ?? throw new KeyNotFoundException("Attachment was not found on this board.");
        return _real.ResolveAttachmentAsync(attachment, cancellationToken);
    }

    public async ValueTask AttachFileToBlockAsync(
        string pageId, string blockId, string sourcePath, CancellationToken cancellationToken = default,
        Func<bool>? originStillEditable = null)
    {
        ThrowIfDisposed(); EnsureEditable();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool OriginCurrent() => !_disposed && (originStillEditable?.Invoke() ?? true);
            bool Current(HavenRichNotes rich) => OriginCurrent() &&
                rich.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == pageId)?.Blocks.Any(block => block.Id == blockId) == true;
            if (!OriginCurrent()) return;
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            if (!Current(_real.Rich)) return;
            var attachment = await _real.ImportAttachmentAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            var applied = await _real.MutateIfAsync(Current,
                rich => HavenRichNotesOps.AttachToBlock(rich, pageId, blockId, attachment),
                cancellationToken, requireReadableDocument: true).ConfigureAwait(false);
            if (applied) RefreshView();
        }
        finally
        {
            _mergeGate.Release();
        }
    }

    private HavenRichPage ContractPage(string pageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        return _real.Rich.Sections.SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == pageId)
            ?? throw new InvalidOperationException($"The selected board page '{pageId}' no longer exists.");
    }

    private async Task MergeAsync()
    {
        try
        {
            await _mergeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await MergeCoreAsync(CancellationToken.None).ConfigureAwait(false);
                RefreshView();
                _lastError = null;
            }
            finally
            {
                _mergeGate.Release();
            }
        }
        catch (Exception error)
        {
            SetError("Merge failed: " + FirstLine(error.Message));
        }
    }

    private async Task MergeCoreAsync(CancellationToken cancellationToken)
    {
        var baseline = JsonSerializer.Deserialize<RichBoardDocument>(_baselineJson, Json)
            ?? new RichBoardDocument();
        // The real session can await its gate. Never pass the live, mutable editor
        // graph into that later callback: this merge represents this exact draft.
        var submitted = JsonSerializer.Deserialize<RichBoardDocument>(
            JsonSerializer.Serialize(_view, Json), Json) ?? new RichBoardDocument();
        if (!MergeDeltas.HasChanges(submitted, baseline))
            return;
        // A single logical text surface may extend the session's existing typing window. Resolve
        // visible table-cell identity from this adapter's canonical document under its merge gate.
        // Every other change (structure, formatting, placement, styles, ink) retains its own step.
        await _real.MutateAsync(rich => MergeDeltas.Apply(rich, submitted, baseline), cancellationToken,
            MergeDeltas.SingleTextSurfaceGroup(submitted, baseline, _real.Rich)).ConfigureAwait(false);
    }

    private string ProjectedViewJson()
    {
        var projected = new RichBoardDocument();
        Projector.Project(_real.Rich, projected);
        return JsonSerializer.Serialize(projected, Json);
    }

    private async Task RefreshAfterSaveAsync(string submittedView, CancellationToken cancellationToken)
    {
        if (string.Equals(submittedView, JsonSerializer.Serialize(_view, Json), StringComparison.Ordinal))
        {
            RefreshView();
            return;
        }
        // The physical ACK belongs to the submitted draft. Keep newer editor
        // input intact and merge it as dirty; a later Save/autosave persists it.
        await MergeCoreAsync(cancellationToken);
        _baselineJson = ProjectedViewJson();
    }

    internal event Action? ViewReplaced;
    internal event Action<string, string>? TabberNameChanged;

    private void RefreshView()
    {
        // Undo/redo can restore equal revision/content; never revive an issued range.
        _issuedTextSelection = null;
        Projector.Project(_real.Rich, _view);
        _baselineJson = JsonSerializer.Serialize(_view, Json);
        lock (_blockActionTicketGate)
        {
            // A whole-block ticket is fenced on the whole view that this refresh has just replaced,
            // so it is dropped. A projected list-row ticket is fenced on its own row (see
            // CurrentListRowTicket), so it survives a refresh while the row it names is still the
            // same row in the same position of the same list. Dropping those too is what made the
            // owner's list-row moves, duplicates and deletes refuse with StaleOrReadOnly: an
            // ordinary typing edit calls MarkDirty, whose deferred merge lands here a moment after
            // the user grabbed a row grip, and the ticket vanished even though its row had nothing
            // to do with the edit. Pruning before the projection would have evaluated the fence
            // against the view it is replacing, hence the reordered statements.
            _issuedBlockActions.RemoveAll(issued =>
                !issued.BlockId.Contains(':') || !CurrentListRowTicket(issued));
            _issuedBlockActionViewStamp = null;
        }
        ViewReplaced?.Invoke();
    }

    private void SetError(string message)
    {
        _lastError = message;
        StatusChanged?.Invoke(this, Status);
    }

    private static string FirstLine(string message) =>
        message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? message;

    private static string EnsureBoardExtension(string fullPath) =>
        fullPath.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase)
            ? fullPath
            : fullPath + ".9to1board";

    private static bool IsMemoryPath(string path) =>
        path.StartsWith("memory://", StringComparison.OrdinalIgnoreCase);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    // ----- Additive UI wrappers (permitted single exception: see task brief) -----
    // These delegate straight to the tested contract ops via _real.MutateAsync with
    // the same merge-first/refresh discipline as UndoAsync. They exist because
    // deletions, style catalog edits, canvas objects and ink clearing cannot
    // round-trip through the view-document merge (which only adds/updates).

    public async ValueTask<string> CreateCustomStyleAsync(string name, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.CreateCustomStyle(rich, name).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask UpdateStyleAsync(string styleId, Action<HavenRichStyle> update, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(update);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.UpdateStyle(rich, styleId, update), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask DeleteCustomStyleAsync(string styleId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.DeleteCustomStyle(rich, styleId), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> DuplicateStyleAsync(string styleId, string? newName = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.DuplicateStyle(rich, styleId, newName).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> DeleteSectionAsync(string sectionId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var removed = false;
            await _real.MutateAsync(rich =>
                removed = HavenRichNotesOps.RemoveSection(rich, sectionId), cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> AddSectionAsync(string? title = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.AddSection(rich, title).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> AddPageAsync(string sectionId, string? title = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.AddPage(rich, sectionId, title).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> AddEmbeddedArtifactPageAsync(string sectionId, string pageType,
        BoardEmbeddedArtifactReference reference, string? title = null, string? parentPageId = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(reference);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich => id = HavenRichNotesOps.AddEmbeddedArtifactPage(
                rich, sectionId, pageType, reference, title, parentPageId).Id,
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetEmbeddedArtifactAsync(string pageId, string pageType,
        BoardEmbeddedArtifactReference? reference, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich => HavenRichNotesOps.SetEmbeddedArtifact(
                rich, pageId, pageType, reference), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> AddSubpageAsync(string sectionId, string parentPageId, string? title = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.AddSubpage(rich, sectionId, parentPageId, title).Id,
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetPageParentAsync(string pageId, string? parentPageId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetPageParent(rich, pageId, parentPageId), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> SplitTextBlockAtAsync(string pageId, string blockId, int caretIndex,
        CancellationToken cancellationToken = default)
        => await SplitTextBlockRangeAsync(pageId, blockId, caretIndex, caretIndex, cancellationToken).ConfigureAwait(false);

    public async ValueTask<string> SplitTextBlockRangeAsync(string pageId, string blockId, int anchor, int caret,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string createdId = string.Empty;
            await _real.MutateAsync(rich =>
                createdId = HavenRichNotesOps.SplitTextBlockRange(rich, pageId, blockId, anchor, caret).Id,
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return createdId;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> MergeTextBlockWithPreviousAsync(string pageId, string blockId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string mergedId = string.Empty;
            await _real.MutateAsync(rich =>
                mergedId = HavenRichNotesOps.MergeTextBlockWithPrevious(rich, pageId, blockId),
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return mergedId;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetCanvasLockedAsync(string pageId, bool locked,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetCanvasLocked(rich, pageId, locked), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Turns the page's Snap aid on or off. It decides where a spatial manipulation commits,
    /// not whether manipulation is allowed, so it stays independent of Edit/View and of the layout lock.</summary>
    public async ValueTask SetSnapAsync(string pageId, bool enabled,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetSnapToGrid(rich, pageId, enabled), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetLayoutModeAsync(string pageId, string layoutMode,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetPageLayoutMode(rich, pageId, layoutMode), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask PlaceBlockAsync(string pageId, string blockId,
        double x, double y, double width, double height, int zOrder,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich => HavenRichNotesOps.PlaceBlock(
                rich, pageId, blockId, x, y, width, height, zOrder), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetBlockFlowLayoutAsync(string pageId, string blockId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetBlockFlowLayout(rich, pageId, blockId), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask RenameSectionAsync(string sectionId, string title,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.RenameSection(rich, sectionId, title), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetSectionIconAsync(string sectionId, string iconKey, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetSectionIcon(rich, sectionId, iconKey, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Chooses a Unicode emoji as a section's identity icon.</summary>
    public async ValueTask SetSectionIconEmojiAsync(string sectionId, string emoji, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetSectionIconEmoji(rich, sectionId, emoji, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Chooses one of the closed Boards silhouettes for a page.</summary>
    public async ValueTask SetPageIconAsync(string pageId, string iconKey, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetPageIcon(rich, pageId, iconKey, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Chooses a Unicode emoji as a page's identity icon.</summary>
    public async ValueTask SetPageIconEmojiAsync(string pageId, string emoji, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetPageIconEmoji(rich, pageId, emoji, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<BoardsTrashImpact?> GetTrashImpactAsync(string pageId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var impact = HavenRichNotesOps.TrashImpact(_real.Rich, pageId);
            // A null from the contract means the page is not in this board, which is a different answer from
            // a page that is here and has nothing in it.
            return impact is { } counted
                ? new BoardsTrashImpact(counted.SubpageCount, counted.BlockCount,
                    HavenRichNotesOps.TrashRefusal(_real.Rich, pageId))
                : null;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<BoardsTrashResult> MovePageToTrashAsync(string pageId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            // A refusal is thrown rather than returned inside the mutation: the session rolls the head back
            // and records no history for a mutation that never happened, so a refused trash cannot consume an
            // undo step or leave a half-applied tree.
            try
            {
                await _real.MutateAsync(rich =>
                {
                    if (!HavenRichNotesOps.TryMovePageToTrash(rich, pageId, out var refusal))
                        throw new BoardsTrashRefusalException(refusal ?? "The page could not be trashed.");
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (BoardsTrashRefusalException refusal)
            {
                RefreshView();
                return BoardsTrashResult.Refused(refusal.Message);
            }
            RefreshView();
            return new BoardsTrashResult(true, null);
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<BoardsTrashRestoreResult> RestorePageFromTrashAsync(string pageId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            HavenRichTrashRestore? outcome = null;
            try
            {
                await _real.MutateAsync(rich =>
                {
                    var attempted = HavenRichNotesOps.RestorePageFromTrash(rich, pageId);
                    if (!attempted.Succeeded)
                        throw new BoardsTrashRefusalException(attempted.RefusalReason ??
                            "The page could not be restored.");
                    outcome = attempted;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (BoardsTrashRefusalException refusal)
            {
                RefreshView();
                return BoardsTrashRestoreResult.Refused(refusal.Message);
            }
            RefreshView();
            return new BoardsTrashRestoreResult(true, null, outcome?.SectionTitle, outcome?.ParentWasMissing == true);
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Chooses or clears the Board's identity icon through the contract operation.</summary>
    public async ValueTask SetBoardIconAsync(string? iconKey, string? iconEmoji, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetBoardIcon(rich, iconKey, iconEmoji, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Remove in the picker: the page returns to the default page mark and stays the same page.</summary>
    public async ValueTask ClearPageIconAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich => HavenRichNotesOps.ClearPageIcon(rich, pageId),
                cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetSectionGeneratedIconAsync(string sectionId,
        HavenRichSectionGeneratedIcon generatedIcon, string? iconColor,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(generatedIcon);
        var detachedIcon = HavenRichSectionIconGeometry.Copy(generatedIcon);
        HavenRichSectionIconGeometry.Validate(detachedIcon);
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich => HavenRichNotesOps.SetSectionGeneratedIcon(
                rich, sectionId, detachedIcon, iconColor), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask RenamePageAsync(string pageId, string title,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.RenamePage(rich, pageId, title), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> DuplicateSectionAsync(string sectionId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.DuplicateSection(rich, sectionId).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask MoveSectionAsync(string sectionId, int targetIndex, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.MoveSection(rich, sectionId, targetIndex), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> DeletePageAsync(string pageId, CancellationToken cancellationToken = default)    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var removed = false;
            await _real.MutateAsync(rich =>
                removed = HavenRichNotesOps.RemovePage(rich, pageId), cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<string> DuplicatePageAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.DuplicatePage(rich, pageId).Id, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public ValueTask MovePageAsync(string pageId, string targetSectionId, int targetIndex,
        CancellationToken cancellationToken = default) =>
        MovePageIfAsync(pageId, targetSectionId, targetIndex, () => true, cancellationToken);

    internal async ValueTask MovePageIfAsync(string pageId, string targetSectionId, int targetIndex,
        Func<bool> stillEditable, CancellationToken cancellationToken = default, string[]? siblings = null)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var version = DocumentVersion;
            var stamp = BlockActionStamp();
            var section = _real.Rich.Sections.Single(item => item.Id == targetSectionId);
            var parent = section.Id;
            var ids = section.Pages.Select(item => item.Id).ToArray();
            if (siblings is not null)
            {
                var page = section.Pages.SingleOrDefault(item => item.Id == pageId);
                if (page is null || page.TabberOwnerBlockId is not null)
                    throw new BoardEngineException("Choose a page in this section.");
                parent = page.ParentPageId ?? section.Id;
                ids = section.Pages.Where(item => item.ParentPageId == page.ParentPageId && item.TabberOwnerBlockId is null)
                    .Select(item => item.Id).ToArray();
                if (!ids.SequenceEqual(siblings) || targetIndex < 0 || targetIndex >= ids.Length)
                    throw new BoardEngineException("The page order changed. Choose the page again.");
            }
            var destination = await BoardsEngine.PageIndexAsync(parent, ids, pageId, targetIndex, cancellationToken)
                .ConfigureAwait(false);
            var applied = await _real.MutateIfAsync(rich => !_disposed && CanEdit && rich.Version == version &&
                    stillEditable() && stamp == BlockActionStamp(),
                rich =>
                {
                    if (siblings is null) HavenRichNotesOps.MovePage(rich, pageId, targetSectionId, destination);
                    else HavenRichNotesOps.ReorderSibling(rich, targetSectionId, pageId, destination);
                }, cancellationToken, requireReadableDocument: true)
                .ConfigureAwait(false);
            if (!applied) throw new BoardEngineException("The board changed. Choose the page again.");
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Changes a whole block's kind in one transaction, preserving geometry and all
    /// representable formatting. A projected list-row id is never promoted to its parent list.</summary>
    public async ValueTask<bool> ConvertBlockKindAsync(
        string pageId, string blockId, HavenRichBlockKind newKind, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (blockId.Contains(':')) return false;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            HavenRichBlock? Find(HavenRichNotes rich) => rich.Sections.SelectMany(section => section.Pages)
                .FirstOrDefault(page => page.Id == pageId)?.Blocks.FirstOrDefault(block => block.Id == blockId);
            var converted = await _real.MutateIfAsync(
                rich => Find(rich) is { } block && ConversionCapability(rich, block, newKind).CanApply,
                rich =>
                {
                    ConvertBlockPayload(rich, Find(rich)!, newKind);
                    HavenRichNotesOps.TouchNotes(rich);
                }, cancellationToken).ConfigureAwait(false);
            if (converted) RefreshView();
            return converted;
        }
        finally { _mergeGate.Release(); }
    }

    private static bool IsListKind(HavenRichBlockKind kind) =>
        kind is HavenRichBlockKind.Checklist or HavenRichBlockKind.BulletList or HavenRichBlockKind.NumberedList;

    private static bool IsTextKind(HavenRichBlockKind kind) =>
        kind is HavenRichBlockKind.Paragraph or HavenRichBlockKind.Heading;

    private static bool SameRunFormat(HavenRichTextRun left, HavenRichTextRun right) =>
        JsonSerializer.Serialize(BoardTextRanges.Copy(left, ""), Json) ==
        JsonSerializer.Serialize(BoardTextRanges.Copy(right, ""), Json);

    private static bool TryConversionRun(HavenRichNotes notes, HavenRichBlock block, out HavenRichTextRun run)
    {
        var style = notes.Styles.FirstOrDefault(value => value.Id == block.StyleId);
        var heading = block.Kind == HavenRichBlockKind.Heading;
        if (block.Runs.Count == 0)
        {
            // Text without explicit runs inherits named-style marks and the heading's
            // implicit bold. List booleans/baseline are explicit, so retain that appearance.
            run = new HavenRichTextRun
            {
                Text = block.PlainText, Bold = heading || style?.Bold == true,
                Italic = style?.Italic == true, Underline = style?.Underline == true,
                StrikeThrough = style?.StrikeThrough == true, Baseline = style?.Baseline ?? HavenRichBaseline.Normal
            };
        }
        else
        {
            run = BoardTextRanges.Copy(block.Runs[0]);
            if (string.Concat(block.Runs.Select(value => value.Text)) != block.PlainText) return false;
            var first = run;
            if (!block.Runs.All(value => SameRunFormat(value, first))) return false;
        }
        // Both surfaces inherit positive style sizes. Only a heading's no-style fallback
        // differs (26 versus the list's 14), including explicit runs with an inherited size.
        if (heading && run.FontSize == 0 && !(style?.FontSize > 0)) run.FontSize = 26;
        return true;
    }

    private static HavenRichTextRun ItemRun(HavenRichListItem item) => new()
    {
        Text = item.Text, Bold = item.Bold, Italic = item.Italic, Underline = item.Underline,
        StrikeThrough = item.StrikeThrough, Baseline = item.Baseline, FontFamily = item.FontFamily,
        FontSize = item.FontSize, Foreground = item.Foreground, Background = item.Background
    };

    private static BoardBlockConversionCapability ConversionCapability(HavenRichNotes notes, HavenRichBlock block, HavenRichBlockKind kind)
    {
        if (!Enum.IsDefined(kind)) return new(false, "UnsupportedConversion");
        if (block.Kind == kind) return new(false, "NoChange");
        // These mappings retain the entire existing object, including dormant payloads.
        if ((IsTextKind(block.Kind) && IsTextKind(kind)) || (IsListKind(block.Kind) && IsListKind(kind)))
            return new(true, "Ready");
        if (IsTextKind(block.Kind) && IsListKind(kind) && block.Attachment is null && TryConversionRun(notes, block, out var run))
        {
            // Do not overwrite dormant rows. Reusing an exactly matching retained row enables
            // a lossless text/list round trip without replacing its stable item identity.
            if (block.Items.Count == 0 || (block.Items.Count == 1 &&
                block.Items[0] is { Checked: false, Level: 0 } item && item.Text == block.PlainText &&
                SameRunFormat(ItemRun(item), run) && (item.LineSpacing == 0 || item.LineSpacing == block.LineSpacing)))
                return new(true, "Ready");
        }
        if (IsListKind(block.Kind) && IsTextKind(kind) && block.Items.Count == 1 &&
            block.Items[0] is { Checked: false, Level: 0 } single)
        {
            // A checked state or nesting level has no equivalent in a paragraph. Retained runs
            // must agree with the row, otherwise reactivating them would silently restore old text.
            if (block.Runs.Count == 0 || (string.Concat(block.Runs.Select(value => value.Text)) == single.Text &&
                block.Runs.All(value => SameRunFormat(value, ItemRun(single)))))
                return new(true, "Ready");
        }
        if (IsTextKind(block.Kind) && block.PlainText.Length == 0 &&
            block.Runs.All(value => value.Text.Length == 0) && block.Items.Count == 0 &&
            block.Table is null && block.Image is null && block.Graph is null && block.Divider is null &&
            block.Database is null && block.Tabber is null && block.Attachment is null &&
            kind is HavenRichBlockKind.Table or HavenRichBlockKind.Divider)
            return new(true, "Ready");
        return new(false, "UnsupportedConversion");
    }

    // The caller checks ConversionCapability under the merge gate. Mutating the existing block
    // keeps its stable id/order, complete layout, style, paragraph overrides and dormant payloads.
    private static void ConvertBlockPayload(HavenRichNotes notes, HavenRichBlock block, HavenRichBlockKind kind)
    {
        if (IsTextKind(block.Kind) && IsListKind(kind) && block.Items.Count == 0)
        {
            TryConversionRun(notes, block, out var run);
            block.Items = [new HavenRichListItem
            {
                Text = block.PlainText, Bold = run.Bold, Italic = run.Italic, Underline = run.Underline,
                StrikeThrough = run.StrikeThrough, Baseline = run.Baseline, FontFamily = run.FontFamily,
                FontSize = run.FontSize, Foreground = run.Foreground, Background = run.Background
            }];
        }
        else if (IsListKind(block.Kind) && IsTextKind(kind))
        {
            var item = block.Items[0];
            block.PlainText = item.Text;
            if (block.Runs.Count == 0) block.Runs = [ItemRun(item)];
            if (item.LineSpacing > 0) block.LineSpacing = item.LineSpacing;
        }
        else if (kind == HavenRichBlockKind.Table)
        {
            block.Table = HavenRichTable.Create(3, 3);
            foreach (var cell in block.Table.Rows.SelectMany(row => row.Cells)) cell.Text = "";
        }
        else if (kind == HavenRichBlockKind.Divider)
        {
            block.Divider = new HavenRichDivider();
        }
        block.Kind = kind;
    }

    /// <summary>
    /// Deletes a view block: checklist item ids ("parentId:itemId") remove one
    /// item, ink ids clear page ink, anything else removes the contract block.
    /// </summary>
    public async ValueTask<bool> DeleteViewBlockAsync(string pageId, string viewBlockId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var removed = false;
            await _real.MutateAsync(rich =>
            {
                var page = rich.Sections.SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == pageId)
                    ?? throw new KeyNotFoundException("Page was not found.");
                if (viewBlockId == $"{page.Id}:ink" || viewBlockId.EndsWith(":ink", StringComparison.Ordinal))
                {
                    if (page.Ink.Count > 0) { HavenRichNotesOps.ClearInk(rich, page.Id); removed = true; }
                    return;
                }
                var colon = viewBlockId.IndexOf(':');
                if (colon > 0)
                {
                    var parentId = viewBlockId[..colon];
                    var itemId = viewBlockId[(colon + 1)..];
                    removed = HavenRichNotesOps.RemoveListItem(rich, page.Id, parentId, itemId);
                    return;
                }
                removed = HavenRichNotesOps.RemoveBlock(rich, page.Id, viewBlockId);
            }, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Appends one checklist item to a specific parent list block.</summary>
    public async ValueTask<string> AddChecklistItemAsync(
        string pageId, string parentBlockId, string text, bool isChecked = false,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            string itemId = string.Empty;
            await _real.MutateAsync(rich =>
            {
                var page = rich.Sections.SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == pageId)
                    ?? throw new KeyNotFoundException("Page was not found.");
                var parent = page.Blocks.FirstOrDefault(b => b.Id == parentBlockId)
                    ?? throw new KeyNotFoundException("List block was not found.");
                do { itemId = "item-" + Guid.NewGuid().ToString("N")[..12]; }
                while (parent.Items.Any(i => i.Id == itemId));
                HavenRichNotesOps.ImportListItem(parent, itemId, text, isChecked);
            }, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return itemId;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask DetachAttachmentAsync(string pageId, string blockId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.RemoveAttachmentFromBlock(rich, pageId, blockId), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask ClearInkAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.ClearInk(rich, page.Id), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> RemoveLastInkStrokeAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            var removed = false;
            await _real.MutateAsync(rich =>
            {
                var target = rich.Sections.SelectMany(s => s.Pages).First(p => p.Id == page.Id);
                if (target.Ink.Count > 0)
                    removed = HavenRichNotesOps.RemoveInkStroke(rich, target.Id, target.Ink.Count - 1);
            }, cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally { _mergeGate.Release(); }
    }

    /// <summary>Pointer-drawn stroke with the selected tool/width/color/pressure.</summary>
    public async ValueTask CommitInkStrokeAsync(
        string pageId, IReadOnlyList<(double X, double Y, double Pressure)> points,
        double width, string color, string toolName,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
            return;
        if (!Enum.TryParse<HavenRichInkTool>(toolName, ignoreCase: true, out var tool))
            tool = HavenRichInkTool.Pen;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            await _real.MutateAsync(rich =>
            {
                var target = rich.Sections.SelectMany(s => s.Pages).First(p => p.Id == page.Id);
                HavenRichNotesOps.AddInkStroke(rich, target.Id, new HavenRichInkStroke
                {
                    Points = points.Select(p => new HavenRichInkPoint
                    {
                        X = p.X, Y = p.Y,
                        Pressure = double.IsFinite(p.Pressure) && p.Pressure > 0 ? Math.Clamp(p.Pressure, 0.05, 1) : 0.5
                    }).ToList(),
                    Width = Math.Clamp(width, 0.5, 64),
                    Color = string.IsNullOrWhiteSpace(color) ? "#FF111111" : color.Trim(),
                    Tool = tool
                });
            }, cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask SetInkViewAsync(string pageId, double panX, double panY, double zoom, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            await _real.MutateAsync(rich =>
                HavenRichNotesOps.SetInkView(rich, page.Id, panX, panY, zoom), cancellationToken).ConfigureAwait(false);
            RefreshView();
        }
        finally { _mergeGate.Release(); }
    }

    public Task<IReadOnlyList<CanvasBoxView>> GetCanvasObjectsAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var page = ContractPage(pageId);
        IReadOnlyList<CanvasBoxView> boxes = page.Canvas.Select(o => new CanvasBoxView
        {
            Id = o.Id, Kind = o.Kind, Text = o.Text,
            X = o.X, Y = o.Y, Width = o.Width, Height = o.Height, ZOrder = o.ZOrder,
            CanvasWidth = page.CanvasWidth, CanvasHeight = page.CanvasHeight
        }).ToArray();
        return Task.FromResult(boxes);
    }

    /// <summary>Copies persisted page ink for the transparent editor overlay.</summary>
    public Task<IReadOnlyList<InkStrokeView>> GetInkStrokesAsync(string pageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var page = ContractPage(pageId);
        var selected = _view.Sections.SelectMany(s => s.Pages).Single(p => p.Id == pageId).SelectedInk.ToHashSet();
        IReadOnlyList<InkStrokeView> strokes = page.Ink.Select((stroke, index) => new InkStrokeView
        {
            Points = stroke.Points.Select(point => new InkPointView
            {
                X = point.X,
                Y = point.Y,
                Pressure = point.Pressure,
            }).ToList(),
            Width = stroke.Width,
            Color = stroke.Color,
            Tool = stroke.Tool.ToString(),
            Selected = selected.Contains(index),
        }).ToArray();
        return Task.FromResult(strokes);
    }

    public async ValueTask<string> AddCanvasObjectAsync(
        string pageId, string kind, string? text, double x, double y,
        double width = 260, double height = 160, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            string id = string.Empty;
            await _real.MutateAsync(rich =>
                id = HavenRichNotesOps.AddCanvasObject(rich, page.Id, kind, text, x, y, width, height).Id,
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return id;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> MoveCanvasObjectAsync(string pageId, string objectId, double x, double y, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            var moved = false;
            await _real.MutateAsync(rich =>
                moved = HavenRichNotesOps.MoveCanvasObject(rich, page.Id, objectId, x, y),
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return moved;
        }
        finally { _mergeGate.Release(); }
    }

    public async ValueTask<bool> RemoveCanvasObjectAsync(string pageId, string objectId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var page = ContractPage(pageId);
            var removed = false;
            await _real.MutateAsync(rich =>
                removed = HavenRichNotesOps.RemoveCanvasObject(rich, page.Id, objectId),
                cancellationToken).ConfigureAwait(false);
            RefreshView();
            return removed;
        }
        finally { _mergeGate.Release(); }
    }

    public async Task<string> AddTabberAsync(string pageID, string? after, CancellationToken token = default)
    {
        ThrowIfDisposed(); EnsureEditable();
        await _mergeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await MergeCoreAsync(token).ConfigureAwait(false);
            string id = "";
            await _real.MutateAsync(notes => id = HavenTabberOps.Add(notes, pageID, after).Id, token).ConfigureAwait(false);
            RefreshView(); return id;
        }
        finally { _mergeGate.Release(); }
    }

    public Task ChangeTabberAsync(string pageID, string blockID, string action, string? paneID = null,
        string? title = null, CancellationToken token = default, Func<bool>? originStillEditable = null,
        string? pendingPaneTitle = null) =>
        TryChangeTabberAsync(pageID, blockID, action, paneID, title, token, originStillEditable, pendingPaneTitle);

    internal async Task<bool> TryChangeTabberAsync(string pageID, string blockID, string action, string? paneID = null,
        string? title = null, CancellationToken token = default, Func<bool>? originStillEditable = null,
        string? pendingPaneTitle = null)
    {
        ThrowIfDisposed(); EnsureEditable();
        await _mergeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (originStillEditable?.Invoke() == false) return false;
            await MergeCoreAsync(token).ConfigureAwait(false);
            var applied = await _real.MutateIfAsync(_ => !_disposed && (originStillEditable?.Invoke() ?? true),
                notes =>
                {
                    if (pendingPaneTitle is not null)
                    {
                        var tabs = notes.Sections.SelectMany(section => section.Pages).Single(page => page.Id == pageID)
                            .Blocks.Single(block => block.Id == blockID).Tabber!;
                        HavenTabberOps.Change(notes, pageID, blockID, "rename", tabs.SelectedPaneId, pendingPaneTitle);
                    }
                    HavenTabberOps.Change(notes, pageID, blockID, action, paneID, title);
                }, token).ConfigureAwait(false);
            if (applied)
            {
                if (action == "rename" && pendingPaneTitle is null) RefreshTabberName(pageID, blockID, paneID!);
                else RefreshView();
            }
            return applied;
        }
        finally { _mergeGate.Release(); }
    }

    private void RefreshTabberName(string pageID, string blockID, string paneID)
    {
        // A name edit must not replace every projected block: an unrelated live
        // insertion menu owns its exact row, and a child editor owns its focus.
        var canonicalPage = _real.Rich.Sections.SelectMany(section => section.Pages).Single(page => page.Id == pageID);
        var pane = canonicalPage.Blocks.Single(block => block.Id == blockID).Tabber!.Panes.Single(item => item.Id == paneID);
        var page = _view.Sections.SelectMany(section => section.Pages).Single(item => item.Id == pageID);
        var tabs = page.Blocks.Single(block => block.Id == blockID).Tabber!;
        var index = tabs.Panes.FindIndex(item => item.Id == paneID && item.PageId == pane.PageId);
        if (index < 0) throw new InvalidOperationException("The renamed pane is no longer present in the editor.");
        tabs.Panes[index] = pane;
        _view.Sections.SelectMany(section => section.Pages).Single(item => item.Id == pane.PageId).Title = pane.Title;
        _issuedTextSelection = null;
        // Baseline the canonical result, not the live editor graph: a later draft
        // typed while the canonical gate awaited must still be merged and saved.
        _baselineJson = ProjectedViewJson();
        TabberNameChanged?.Invoke(pageID, blockID);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        ViewReplaced?.Invoke();
        await _mergeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            try { await MergeCoreAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { /* Dispose must still flush via the real session. */ }
            await _real.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _mergeGate.Release();
            _mergeGate.Dispose();
        }
    }
}

/// <summary>Freeform canvas box surfaced to the CUI editor (read model only).</summary>
public sealed class CanvasBoxView
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = "Text";
    public string Text { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 260;
    public double Height { get; set; } = 160;
    public int ZOrder { get; set; }
    public double CanvasWidth { get; set; } = 1200;
    public double CanvasHeight { get; set; } = 900;
}
