using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

/// <summary>Captures an exact edit destination, including empty pages that have no block ticket.</summary>
internal sealed record BoardPageTarget(Guid Owner, long Revision, string PageId, string ViewStamp);

public sealed partial class ContractSessionAdapter
{
    internal BoardPageTarget? CapturePageTarget(string pageId)
    {
        if (_disposed || !CanEdit || !_view.Sections.SelectMany(section => section.Pages)
                .Any(page => page.Id == pageId && page.PageType == HavenRichPageTypes.Native))
            return null;
        return new(_textOwner, DocumentVersion, pageId, BlockActionStamp());
    }

    internal bool IsCurrent(BoardPageTarget target) =>
        !_disposed && CanEdit && target.Owner == _textOwner && target.Revision == DocumentVersion &&
        BlockActionStamp() == target.ViewStamp;

    /// <summary>Commit an already prepared edit in one history step. Neither a picker nor an OS
    /// clipboard read holds the merge gate. Revalidate on entry and under the real document lock.</summary>
    internal async ValueTask<bool> ApplyPageEditAsync(BoardPageTarget target, Func<bool> originStillEditable,
        Action<HavenRichNotes, HavenRichPage> edit, CancellationToken cancellationToken = default)
    {
        if (_disposed || !CanEdit || target.Owner != _textOwner) return false;
        await _mergeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool Current() => !_disposed && CanEdit && originStillEditable() && BlockActionStamp() == target.ViewStamp;
            if (!Current() || DocumentVersion != target.Revision) return false;
            await MergeCoreAsync(cancellationToken).ConfigureAwait(false);
            var revision = DocumentVersion;
            HavenRichPage? FindPage(HavenRichNotes notes) => notes.Sections.SelectMany(section => section.Pages)
                .FirstOrDefault(page => page.Id == target.PageId && page.PageType == HavenRichPageTypes.Native);
            var applied = await _real.MutateIfAsync(
                notes => notes.Version == revision && Current() && FindPage(notes) is not null,
                notes => edit(notes, FindPage(notes)!), cancellationToken, requireReadableDocument: true)
                .ConfigureAwait(false);
            if (applied) RefreshView();
            return applied;
        }
        finally { _mergeGate.Release(); }
    }
}
