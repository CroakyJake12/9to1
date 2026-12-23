using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Write review/collaboration: Review pane, suggestions, accept/dismiss,
/// bulk actions, comments/replies, collaborators and concurrency.</summary>
public sealed class WriteReviewService : IWriteReviewService
{
    public Task<WriteReviewView> ApplyAsync(WriteReviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var overflow = (request.SuggestionOverflowMenu ??
            ["Inspect provenance", "Copy link", "Author action", "Status action"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var commentMenu = (request.CommentCardMenu ?? ["Copy link", "Edit", "Delete"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var accept = request.AcceptIcon?.Trim();
        var dismiss = request.DismissIcon?.Trim();
        var range = request.SelectedRangeOrObject?.Trim();
        return Task.FromResult(new WriteReviewView(
            "Write suggestions, comments and collaboration",
            action,
            request.DocumentId,
            ReviewOpensRightPaneTitledReviewWithCountAndX:
                request.ReviewInStatusRowOpensRightPane &&
                request.PaneTitle == "Review" && request.PaneTitleHasActualCountAndX,
            PaneTitle: request.PaneTitle,
            ActualItemCount: request.ActualItemCount,
            AllChangesFiltersPreviousNextControls:
                request.AllChangesOpensTypeAuthorStatusFilters &&
                request.PreviousNextChangeBesideFilters,
            SuggestionCardsShowRequiredFields:
                request.SuggestionCardsShowAuthorTimeTypeExcerptProposedDiff,
            CommentsUseAnchoredNavigationAndDiscussionControls:
                request.CommentsUseSameAnchoredNavigationWithDiscussionControls,
            ClickingCardRevealsTargetHighlightsWithoutAccepting:
                request.ClickingCardRevealsTargetHighlightsMatchingContent,
            PaneScrollsIndependentlyPreservesSelectedRecord:
                request.PaneScrollsIndependentlyPreservesSelectedRecord,
            DistinguishesEmptyNoMatchesAndFailedToLoad:
                request.DistinguishesNoChangesNoMatchesFailedToLoad,
            TypingInSuggestCreatesProposalAgainstRetainedRange:
                request.TypingInSuggestCreatesProposalAgainstRetainedRange,
            InsertionsDeletionsDistinctMarksAccessibleDescriptionsAndAuthor:
                request.InsertionsDeletionsDistinctMarksAccessibleDescriptionsAndAuthor,
            FormattingSuggestionIdentifiesOldAndProposedValues:
                request.FormattingSuggestionIdentifiesOldAndProposedValues,
            SuggestionBecomesAcceptedOnAuthorLeavingOrPanelClose: false,
            ConsecutiveTypingGroupedUnrelatedSeparatelyReviewable:
                request.ConsecutiveCompatibleTypingGroupedUnrelatedReviewableSeparately,
            MovingSectionPreservesProposalAnchorOrReportsConflict:
                request.MovingContainingSectionPreservesProposalAnchorOrReportsConflict,
            OriginalAndProposedAvailableUntilDecision:
                request.OriginalAndProposedAvailableUntilDecisionCommit,
            AcceptIcon: accept,
            DismissIcon: dismiss,
            AcceptAndDismissBelowProposedChange:
                request.AcceptAndDismissBelowProposedChange &&
                accept == "check" && dismiss == "X",
            AcceptValidatesExactProposalAndCurrentTargetCommitsOnlyDisplayedChange:
                request.AcceptValidatesExactProposalAndCurrentTargetCommitsDisplayedChange,
            DismissRejectsProposalRetainsOriginal:
                request.DismissRejectsProposalRetainsOriginal,
            ButtonsShowPendingPreventDuplicateActivationWhileUncertain:
                request.ButtonsShowPendingPreventDuplicateActivationWhileUncertain,
            StaleTargetOffersRefreshAndInspectableDifferences:
                request.StaleTargetOffersRefreshChangeAndInspectableDifferences,
            OverwritesInterveningEdits: false,
            AfterCompletionFocusMovesToNextRemainingOrReviewHeading:
                request.AfterCompletionFocusNextItemOrReviewHeading,
            UndoReversesAcceptedEditPreservingAttributableHistory:
                request.UndoReversesAcceptedEditPreservingAttributableReviewHistory,
            SuggestionOverflowMenu: overflow,
            OverflowOffersProvenanceCopyLinkAndAuthorStatusActions:
                request.OverflowOffersProvenanceCopyLinkAndAuthorStatusActions,
            SelectedReviewFilter: request.SelectedReviewFilter,
            ReviewSelectionFiltersToIntersectingRange:
                request.ReviewSelectionFiltersToIntersectingCapturedRange,
            BulkEnumeratesSelectedProposalsShowsConflictsExclusions:
                request.BulkAcceptOrDismissEnumeratesSelectedProposalsShowsConflictsExclusions,
            ConfirmationAppliesOnlyEnumeratedSet:
                request.ConfirmationAppliesOnlyEnumeratedSet,
            LaterArrivingProposalsIncludedAutomatically: false,
            SelectingPreviewItemRevealsContentWithoutChangingSetOrCommitting:
                request.SelectingPreviewItemRevealsContentWithoutChangingSetOrCommitting,
            CancellingPreservesDocumentAndProposalStates:
                request.CancellingPreservesDocumentAndAllProposalStates,
            UnsupportedProposalTypesStateReason:
                request.UnsupportedProposalTypesStateDifferentReviewActionReason,
            SelectedRangeOrObject: range,
            NewCommentAttachesToSelectionOpensDraftCard:
                request.NewCommentAttachesToSelectionOpensDraftCardWithExcerptAuthorPostCancel &&
                !string.IsNullOrWhiteSpace(range),
            PostCreatesOneAnchoredDiscussion: request.PostCreatesAnchoredDiscussion,
            CancelRemovesOnlyUnsentDraft: request.CancelRemovesOnlyUnsentCommentDraft,
            ReplyAddsToSameDiscussion: request.ReplyAddsToSameDiscussion,
            ResolveAndReopenChangeStateWithoutAcceptingOrDeleting:
                request.ResolveAndReopenChangeStateWithoutAcceptingOrDeleting,
            CommentCardMenu: commentMenu,
            CardMenuExposesCopyLinkAndPermittedEditDelete:
                request.CardMenuExposesCopyLinkAndPermittedEditDelete &&
                commentMenu.SequenceEqual(["Copy link", "Edit", "Delete"], StringComparer.Ordinal),
            DeletedOrUnavailableAnchorShowsLastExcerptAndUnresolvedState:
                request.DeletedOrUnavailableAnchorShowsLastPermissibleExcerptAndUnresolvedState,
            AllowsExplicitReattachment: request.AllowsExplicitReattachment,
            DiscussionVisibilityRespectsPermissions:
                request.DiscussionVisibilityRespectsDocumentAndCommentPermissions,
            SelectedScopeName: request.SelectedScopeName,
            CollaborateOpensCommonParticipantPickerWithNamedDocumentScope:
                request.CollaborateOpensCommonParticipantPickerNamingDocumentAndScope &&
                !string.IsNullOrWhiteSpace(request.SelectedScopeName),
            HumanAccessAgentScopeAndUserModeDistinct:
                request.HumanAccessAgentWorkingScopeAndUserModeDistinct,
            PresenceIdentifiesCollaboratorsWithoutStealingCaret:
                request.PresenceIdentifiesCollaboratorsWithoutStealingLocalCaret,
            FollowCollaboratorExplicitAndExitedByStopOrNavigation:
                request.FollowCollaboratorExplicitAndExitedByStopFollowingOrLocalNavigation,
            AgentWorkShowsTaskAndStateInActivityView:
                request.AgentWorkShowsTaskAndStateInSharedActivityView,
            ProposedEditsAppearInReviewUnderAgentIdentity:
                request.ProposedEditsAppearInReviewUnderAgentIdentity,
            ClosingCollaboratorPanelStopsTaskOrRevokesAccess: false,
            IncomingEditsPreserveSurvivingSelectionAnchorsReadingPositionAndPendingInput:
                request.IncomingEditsPreserveSurvivingSelectionAnchorsReadingPositionAndPendingInput,
            OverlappingProposalBecomesConflictedRetainingBothVersions:
                request.OverlappingProposalBecomesConflictedRetainingBothVersions,
            ReviewFiltersAndSelectedCardsRemainPersonalState:
                request.ReviewFiltersAndSelectedCardsRemainPersonalState,
            HeaderOrEmbeddedEditIdentifiedWithThatScopeNotBodyParagraph:
                request.HeaderOrEmbeddedEditIdentifiedWithThatScopeNotBodyParagraph,
            SavingOrPaginationResetsCaretScrollOrActiveBuffer: false,
            UnmergeableOperationOffersComparisonAndRecoveryChoice:
                request.UnmergeableOperationOffersConcreteComparisonAndRecoveryChoice,
            $"Write review/collaboration ({request.DocumentId}): Review in status row opens right pane '{request.PaneTitle}' with count {request.ActualItemCount}/X ({request.ReviewInStatusRowOpensRightPane && request.PaneTitle == "Review" && request.PaneTitleHasActualCountAndX}); All changes filters type/author/status + Previous/Next ({request.AllChangesOpensTypeAuthorStatusFilters && request.PreviousNextChangeBesideFilters}); suggestion cards show author/time/type/excerpt/proposed difference ({request.SuggestionCardsShowAuthorTimeTypeExcerptProposedDiff}); comments share anchored navigation/discussion controls ({request.CommentsUseSameAnchoredNavigationWithDiscussionControls}); clicking card reveals target/highlights without accepting ({request.ClickingCardRevealsTargetHighlightsMatchingContent}); independent scrolling/selected record preserved ({request.PaneScrollsIndependentlyPreservesSelectedRecord}); No changes/No matches/Failed to load distinguished ({request.DistinguishesNoChangesNoMatchesFailedToLoad}). Suggesting: typing creates proposal against retained range ({request.TypingInSuggestCreatesProposalAgainstRetainedRange}); insertions/deletions have distinct marks/accessible descriptions/author ({request.InsertionsDeletionsDistinctMarksAccessibleDescriptionsAndAuthor}); formatting suggestion old/proposed values ({request.FormattingSuggestionIdentifiesOldAndProposedValues}); never accepted by leaving Suggest/closing pane (false); consecutive typing grouped/unrelated separate ({request.ConsecutiveCompatibleTypingGroupedUnrelatedReviewableSeparately}); moving section preserves anchor or reports conflict ({request.MovingContainingSectionPreservesProposalAnchorOrReportsConflict}); original/proposed available until decision ({request.OriginalAndProposedAvailableUntilDecisionCommit}). Accept/dismiss: icons {accept}/{dismiss} below proposed change ({request.AcceptAndDismissBelowProposedChange && accept == "check" && dismiss == "X"}); Accept validates exact proposal/current target and commits only displayed change ({request.AcceptValidatesExactProposalAndCurrentTargetCommitsDisplayedChange}); Dismiss rejects/retains original ({request.DismissRejectsProposalRetainsOriginal}); pending prevents duplicate activation ({request.ButtonsShowPendingPreventDuplicateActivationWhileUncertain}); stale target offers Refresh/inspectable differences ({request.StaleTargetOffersRefreshChangeAndInspectableDifferences}) never overwrites intervening edits (false); focus moves next remaining/Review heading ({request.AfterCompletionFocusNextItemOrReviewHeading}); Undo reverses accepted edit preserving attributable history ({request.UndoReversesAcceptedEditPreservingAttributableReviewHistory}). Options/bulk: overflow [{string.Join(", ", overflow)}] offers provenance/Copy link/permitted author/status ({request.OverflowOffersProvenanceCopyLinkAndAuthorStatusActions}); review selection filters to intersecting captured range ({request.ReviewSelectionFiltersToIntersectingCapturedRange}); bulk enumerates selected proposals/shows conflicts/exclusions ({request.BulkAcceptOrDismissEnumeratesSelectedProposalsShowsConflictsExclusions}); confirmation applies only enumerated set ({request.ConfirmationAppliesOnlyEnumeratedSet}); later proposals never auto-included (false); preview selection reveals content without changing set/committing ({request.SelectingPreviewItemRevealsContentWithoutChangingSetOrCommitting}); Cancel preserves doc/proposal states ({request.CancellingPreservesDocumentAndAllProposalStates}); unsupported proposal types explain different review action ({request.UnsupportedProposalTypesStateDifferentReviewActionReason}). Comments: New attaches to '{range ?? "none"}' opens draft card with excerpt/author/Post/Cancel ({request.NewCommentAttachesToSelectionOpensDraftCardWithExcerptAuthorPostCancel && !string.IsNullOrWhiteSpace(range)}); Post one anchored discussion ({request.PostCreatesAnchoredDiscussion}); Cancel removes only unsent draft ({request.CancelRemovesOnlyUnsentCommentDraft}); Reply same discussion ({request.ReplyAddsToSameDiscussion}); Resolve/Reopen changes state without accepting/deleting ({request.ResolveAndReopenChangeStateWithoutAcceptingOrDeleting}); card menu [{string.Join(", ", commentMenu)}] Copy link/permitted Edit/Delete ({request.CardMenuExposesCopyLinkAndPermittedEditDelete && commentMenu.SequenceEqual(["Copy link", "Edit", "Delete"], StringComparer.Ordinal)}); deleted/unavailable anchor shows last permissible excerpt/unresolved state ({request.DeletedOrUnavailableAnchorShowsLastPermissibleExcerptAndUnresolvedState}) with explicit reattachment ({request.AllowsExplicitReattachment}); visibility respects doc/comment permissions ({request.DiscussionVisibilityRespectsDocumentAndCommentPermissions}). Collaborators: Collaborate opens common participant picker naming document/selected scope '{request.SelectedScopeName}' ({request.CollaborateOpensCommonParticipantPickerNamingDocumentAndScope && !string.IsNullOrWhiteSpace(request.SelectedScopeName)}); human access/agent working scope/user mode distinct ({request.HumanAccessAgentWorkingScopeAndUserModeDistinct}); presence identifies collaborators without stealing caret ({request.PresenceIdentifiesCollaboratorsWithoutStealingLocalCaret}); Follow explicit with labelled stop/local navigation exit ({request.FollowCollaboratorExplicitAndExitedByStopFollowingOrLocalNavigation}); agent task/state in shared activity view ({request.AgentWorkShowsTaskAndStateInSharedActivityView}); proposed edits in Review under agent identity ({request.ProposedEditsAppearInReviewUnderAgentIdentity}); closing panel never stops task/revokes access (false). Concurrency: incoming edits preserve surviving selection anchors/reading position/pending input ({request.IncomingEditsPreserveSurvivingSelectionAnchorsReadingPositionAndPendingInput}); overlapping proposal conflicted with both versions ({request.OverlappingProposalBecomesConflictedRetainingBothVersions}); review filters/cards personal state ({request.ReviewFiltersAndSelectedCardsRemainPersonalState}); header/embedded edits identified with that scope not body paragraph ({request.HeaderOrEmbeddedEditIdentifiedWithThatScopeNotBodyParagraph}); saving/pagination never resets caret/scroll/buffer (false); unmergeable operation offers concrete comparison/recovery choice ({request.UnmergeableOperationOffersConcreteComparisonAndRecoveryChoice}).",
            DateTimeOffset.UtcNow));
    }
}
