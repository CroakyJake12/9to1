using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

/// <summary>
/// The Trash flow the owner meets: an impact-before-action confirmation on the page row, and a Trash panel
/// where a trashed page can be put back. The requirement (UX27-BOARD-015) is not only that content survives -
/// the session layer already guarantees that - but that the owner is told what leaving navigation means, and
/// told plainly when a restore cannot return a page to where it was.
///
/// The counts come from the session's own impact query, which is the same operation the action performs, so a
/// confirmation cannot disagree with what actually happens.
/// </summary>
public sealed partial class BoardsViewModel
{
    private string? _pendingTrashPageId;
    private IReadOnlyList<RichBoardTrashEntry> _trashEntries = [];
    private long _trashPresentationEpoch;
    private RichBoardDocument? _trashConfirmDocument;
    private RichBoardDocument? _trashPanelDocument;

    // Keep the existing Edit-only command admission. Trash lists recoverable pages, but its present
    // command route does not admit opening it in View or on read-only sources. Do not broaden that policy.
    private bool CanManageTrash => !_headerPresentationDetached && HasOpenBoard && !IsLanding && CanEdit && IsEditMode;

    private void RefreshTrashAvailability()
    {
        var canManage = CanManageTrash;
        var document = _session.Document;
        if ((_trashConfirmDocument is not null && (!canManage || !ReferenceEquals(_trashConfirmDocument, document))) ||
            (_trashPanelDocument is not null && (!canManage || !ReferenceEquals(_trashPanelDocument, document))))
            RetireTrashPresentation();
        PublishHeaderAvailability("CanOpenTrash", canManage);
        PublishHeaderAvailability("CanRestoreTrashedPage", canManage && ReferenceEquals(_trashPanelDocument, document) &&
            Get("IsTrashPanelOpen") is true);
        PublishHeaderAvailability("CanConfirmTrashMove", canManage && ReferenceEquals(_trashConfirmDocument, document) &&
            _pendingTrashPageId is not null && Get("IsTrashConfirmOpen") is true);
    }

    private void RetireTrashPresentation()
    {
        // Cancel only the unaccepted decision and the detached list projection. Neither contains
        // unsaved Board content. The session still owns acknowledged changes and ordinary close/save.
        CancelTrashConfirm();
        CloseTrashPanel();
    }

    private bool TrashDocumentIsCurrent(RichBoardDocument document) =>
        !_headerPresentationDetached && !_disposed && !EditorLifetimeEnded && HasOpenBoard &&
        ReferenceEquals(_session.Document, document);

    private bool TrashPresentationIsCurrent(RichBoardDocument document, long epoch) =>
        CanManageTrash && TrashDocumentIsCurrent(document) && Interlocked.Read(ref _trashPresentationEpoch) == epoch;

    /// <summary>Asks for confirmation, stating the impact, before anything leaves navigation.</summary>
    public async Task PromptMovePageToTrashAsync(string sectionId, string pageId,
        CancellationToken cancellationToken = default)
    {
        if (!RequireEditMode() || !CanManageTrash) return;
        // One transient decision at a time; neither closure changes Board content.
        CloseTrashPanel();
        CancelTrashConfirm();
        var document = _session.Document;
        _trashConfirmDocument = document;
        var epoch = Interlocked.Read(ref _trashPresentationEpoch);
        BoardsTrashImpact? impact;
        try { impact = await _session.GetTrashImpactAsync(pageId, cancellationToken); }
        catch
        {
            if (TrashPresentationIsCurrent(document, epoch)) CancelTrashConfirm();
            throw;
        }
        // A late impact query must not reopen a confirmation after View or host retirement.
        if (!TrashPresentationIsCurrent(document, epoch)) return;
        if (impact is null)
        {
            CancelTrashConfirm();
            Set("StatusText", "That page is not in this board any more.");
            return;
        }
        if (!impact.CanTrash)
        {
            // Refuse before offering: canonical v2 line 9397 requires visible actions to have real
            // implementations, so a confirmation whose accept button is known in advance to do nothing is not
            // allowed. The reason is what the owner reads instead.
            CancelTrashConfirm();
            Set("StatusText", impact.Refusal);
            return;
        }
        var page = _session.Document.Sections.FirstOrDefault(item => item.Id == sectionId)?.Pages
            .FirstOrDefault(item => item.Id == pageId);
        if (page is null)
        {
            CancelTrashConfirm();
            Set("StatusText", "That page is not in this board any more.");
            return;
        }
        _pendingTrashPageId = pageId;
        Set("TrashConfirmTitle", $"Move {(string.IsNullOrWhiteSpace(page.Title) ? "this page" : page.Title.Trim())} to Trash?");
        var (subpages, blocks) = (impact.SubpageCount, impact.BlockCount);
        Set("TrashConfirmImpact", (subpages, blocks) switch
        {
            // A page with nothing in it still leaves navigation, and the confirmation has to say that plainly
            // instead of staying blank or reading like a placeholder count.
            (0, 0) => "No subpages, and this page has no blocks of its own.",
            (0, 1) => "No subpages. 1 block will move with it.",
            (0, _) => $"No subpages. {blocks} blocks will move with it.",
            (1, 0) => "1 subpage will move with it, and this page has no blocks of its own.",
            (1, 1) => "1 subpage and 1 block will move with it.",
            (1, _) => $"1 subpage and {blocks} blocks will move with it.",
            (_, 0) => $"{subpages} subpages will move with it, and this page has no blocks of its own.",
            (_, 1) => $"{subpages} subpages and 1 block will move with it.",
            (_, _) => $"{subpages} subpages and {blocks} blocks will move with it.",
        });
        Set("IsTrashConfirmOpen", true);
        RefreshTrashAvailability();
    }

    public void CancelTrashConfirm()
    {
        Interlocked.Increment(ref _trashPresentationEpoch);
        _pendingTrashPageId = null;
        _trashConfirmDocument = null;
        PublishHeaderAvailability("CanConfirmTrashMove", false);
        Set("IsTrashConfirmOpen", false);
        Set("TrashConfirmTitle", string.Empty);
        Set("TrashConfirmImpact", string.Empty);
    }

    public async Task ConfirmMovePageToTrashAsync(CancellationToken cancellationToken = default)
    {
        if (!RequireEditMode() || !CanManageTrash) return;
        var document = _session.Document;
        var pageId = Get("IsTrashConfirmOpen") is true && ReferenceEquals(_trashConfirmDocument, document)
            ? _pendingTrashPageId : null;
        CancelTrashConfirm();
        if (pageId is null)
        {
            Set("StatusText", "Nothing was chosen to move to the Trash.");
            return;
        }
        var result = await _session.MovePageToTrashAsync(pageId, cancellationToken);
        // The original session owns the admitted mutation; an old host cannot publish onto a replacement.
        if (!TrashDocumentIsCurrent(document)) return;
        if (!result.Succeeded)
        {
            Set("StatusText", result.Reason ?? "The page could not be moved to the Trash.");
            return;
        }
        ReselectAfterNavChange();
        RefreshAfterEdit();
        NavRebuildRequested?.Invoke();
        Set("StatusText", "Moved to the Trash. Open Trash from the Board menu to restore it.");
    }

    /// <summary>Shows the trashed pages. The list is projected from the file, so it cannot invent entries.</summary>
    public void OpenTrashPanel()
    {
        if (!RequireEditMode() || !CanManageTrash) return;
        CancelTrashConfirm();
        _trashPanelDocument = _session.Document;
        _trashEntries = _trashPanelDocument.Trash.ToArray();
        Set("TrashEntries", _trashEntries);
        Set("HasTrashEntries", _trashEntries.Count > 0);
        // The panel's empty state is its own published key rather than a negation written into the markup:
        // an authored <If> condition has to read a value the view model actually holds.
        Set("HasNoTrashEntries", _trashEntries.Count == 0);
        Set("IsTrashPanelOpen", true);
        RefreshTrashAvailability();
    }

    public void CloseTrashPanel()
    {
        Interlocked.Increment(ref _trashPresentationEpoch);
        _trashEntries = [];
        _trashPanelDocument = null;
        PublishHeaderAvailability("CanRestoreTrashedPage", false);
        Set("TrashEntries", Array.Empty<RichBoardTrashEntry>());
        Set("HasTrashEntries", false);
        Set("HasNoTrashEntries", true);
        Set("IsTrashPanelOpen", false);
    }

    public async Task RestoreTrashedPageAsync(RichBoardTrashEntry entry, CancellationToken cancellationToken = default)
    {
        if (!RequireEditMode() || !CanManageTrash) return;
        if (Get("IsTrashPanelOpen") is not true || !ReferenceEquals(_trashPanelDocument, _session.Document) || entry is null ||
            !_trashEntries.Any(known => ReferenceEquals(known, entry)) ||
            !_session.Document.Trash.Any(current => current.PageId == entry.PageId && current.GroupId == entry.GroupId))
        {
            Set("StatusText", "That Trash entry is no longer on screen. Reopen Trash and try again.");
            return;
        }
        var document = _session.Document;
        var epoch = Interlocked.Read(ref _trashPresentationEpoch);
        var result = await _session.RestorePageFromTrashAsync(entry.PageId, cancellationToken);
        if (!TrashDocumentIsCurrent(document)) return;
        if (!result.Succeeded)
        {
            Set("StatusText", result.Reason ?? "The page could not be restored.");
            return;
        }
        RefreshAfterEdit();
        NavRebuildRequested?.Invoke();
        // A restore already admitted by the real session is still a document mutation. Publish the
        // document outcome, but do not revive a closed/retired list or attach it to a different board.
        if (TrashPresentationIsCurrent(document, epoch) && Get("IsTrashPanelOpen") is true)
        {
            _trashEntries = _session.Document.Trash.ToArray();
            Set("TrashEntries", _trashEntries);
            Set("HasTrashEntries", _trashEntries.Count > 0);
            Set("HasNoTrashEntries", _trashEntries.Count == 0);
        }
        // The outcome says where it actually went. A restore that had to relocate the page is reported as
        // such, because a page silently landing somewhere else is the failure mode the requirement calls out.
        Set("StatusText", result.RelocatedToSectionRoot
            ? $"Restored {entry.Title} to {result.SectionTitle}. Its original parent page is in the Trash, " +
              "so it came back at the top level."
            : $"Restored {entry.Title} to {result.SectionTitle}.");
    }

    private bool TryGetItemValueForTrash(string path, object item, out object? value)
    {
        if (item is RichBoardTrashEntry entry && _trashEntries.Any(known => ReferenceEquals(known, entry)))
        {
            value = path switch
            {
                "PageId" => entry.PageId,
                "Title" => entry.Title,
                "SectionTitle" => entry.SectionTitle,
                "TrashedLabel" => entry.TrashedLabel,
                "IconIsEmoji" => entry.IconIsEmoji,
                "IconGlyph" => entry.IconGlyph,
                "IconAccessibleName" => entry.IconIsEmoji ? $"{entry.Title} icon" : "Page",
                "Counts" => entry.SubtreePageCount == 0
                    ? $"1 page · {entry.BlockCount} {(entry.BlockCount == 1 ? "block" : "blocks")}"
                    : $"{entry.SubtreePageCount + 1} pages · {entry.BlockCount} {(entry.BlockCount == 1 ? "block" : "blocks")}",
                "Target" => entry,
                _ => null,
            };
            return value is not null;
        }
        value = null;
        return false;
    }
}
