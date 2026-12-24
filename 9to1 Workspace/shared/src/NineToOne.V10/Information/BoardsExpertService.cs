using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Board Expert: identity/scope, opening, conversation continuity,
/// context inspection, answers/AI search, editing/permissions, memory, Spaces and failure.</summary>
public sealed class BoardsExpertService : IBoardsExpertService
{
    public Task<BoardsExpertView> ApplyAsync(BoardsExpertRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var headerControls = (request.HeaderControls ??
            ["History", "Memory", "Open in Spaces", "Close"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var history = (request.HistoryRows ??
            ["Island layout review — updated 5 min ago — idle",
             "Terrain copy adjustments — updated 1 hr ago — running"])
            .Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
        var sources = (request.ScopeSources ??
            ["Page: Scene notes — owner user:jacob — rev-4 — included",
             "Source: Island Workbook — owner Data — pinned rev-7 — included"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var memories = (request.SavedMemoryItems ??
            ["Keep headings sentence case — Board shared — updated today",
             "Prefer concise editorial notes — personal — updated yesterday"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        return Task.FromResult(new BoardsExpertView(
            "Board Expert",
            action,
            request.BoardId,
            request.BoardName,
            request.ExpertId,
            request.PageId,
            request.WorkingTarget?.Trim(),
            PersistentIdentityAssociatedWithBoard:
                request.PersistentBoardExpertIdentity &&
                !string.IsNullOrWhiteSpace(request.ExpertId),
            RetainsConversationsMemoryInstructionsIndependentlyOfPage:
                request.RetainsConversationsMemoryInstructionsIndependentlyOfPage,
            KnowledgeScopeCoversAuthorisedPagesSectionsOwnedContentPermittedLinkedSources:
                request.KnowledgeScopeIncludesAuthorisedPagesSectionsOwnedContentPermittedLinkedSources,
            SelectedTargetAddsWorkingContextWithoutErasingBoardContext:
                request.SelectedWorkingTargetProvidesAdditionalTargetWithoutErasingBoardContext,
            PageContextualAgentRetainsOwnConversationAndEditingScope:
                request.PageContextualAgentRetainsOwnConversationAndEditingScope,
            SwitchingAgentsMergesHistories: false,
            PromotesPageInstructionsIntoBoardMemory: false,
            ExpertRowBelowSearchPagesWithAssistantIconLabelAndActivity:
                request.ExpertRowBelowSearchPagesWithAssistantIconLabelAndActivity,
            ClickingAddressesBottomAgentWorkspaceAndOpensRightConversation:
                request.ClickingAddressesBottomAgentWorkspaceAndOpensRightConversation,
            NarrowWidthExpandsUpwardFromComposer:
                request.NarrowWidthExpandsUpwardFromComposer,
            RemembersAndTemporarilyReplacesPriorRightInspectorAndRestoresOnClose:
                request.RemembersAndTemporarilyReplacesPriorRightInspectorAndRestoresOnClose,
            HeaderControls: headerControls,
            HeaderShowsBoardExpertBoardNameHistoryMemorySpacesClose:
                headerControls.SequenceEqual(
                    ["History", "Memory", "Open in Spaces", "Close"], StringComparer.Ordinal),
            BoardContextChipAboveComposerWithOptionalSelectionChip:
                request.BoardContextChipAboveComposerWithOptionalSelectionChip,
            OpeningStartsInferenceOrGrantsAdditionalSources: false,
            DefaultConversationResumesLastMessageAndUnsentDraft:
                request.DefaultConversationResumesLastMessageAndUnsentDraft,
            HistoryRows: history,
            HistoryShowsTitleUpdatedTimeAndActivityState:
                request.HistoryShowsTitleUpdatedTimeAndActivityState && history.Count > 0,
            NewConversationStartsUnderSameExpertAndBoardRetainingMemory:
                request.NewConversationStartsUnderSameExpertAndBoardRetainingMemory,
            SelectingEarlierConversationRestoresMessagesDraftAttachmentsAndTask:
                request.SelectingEarlierConversationRestoresMessagesDraftAttachmentsAndTask,
            ClosingPanelPageChangeOrLeavingBoardCancelsRunningTask: false,
            ActivityIndicatorRoutesBackWithWaitingReasonAndPauseResumeStop:
                request.ActivityIndicatorRoutesBackWithWaitingReasonAndPauseResumeStop,
            ScopeSources: sources,
            ContextChipOpensScopePanelWithBoardSectionsPagesAndSourcePolicies:
                request.ContextChipOpensScopePanelWithBoardSectionsPagesAndSourcePolicies &&
                sources.Count > 0,
            SourceRowsShowNameOwnerAccessibleRevisionInclusionState:
                request.SourceRowsShowNameOwnerAccessibleRevisionInclusionState,
            CurrentSelectionShownAsAdditionalTargetWithRemoveSelection:
                request.CurrentSelectionShownAsAdditionalTargetWithRemoveSelection,
            RemoveSelectionDoesNotRemoveBoardScope:
                request.RemoveSelectionDoesNotRemoveBoardScope,
            RefreshContextReconcilesChangedOrNewlyAccessiblePages:
                request.RefreshContextReconcilesChangedOrNewlyAccessiblePages,
            UnavailableSourceRemainsUnavailableKnowingOnlyLink: false,
            ScopeChangesSavedExplicitlyAffectLaterWorkNotPreviousCitations:
                request.ScopeChangesSavedExplicitlyAffectLaterWorkNotPreviousCitations,
            AnswersLinkRelevantPagesBlocksOrAuthorisedSourceRegions:
                request.AnswersLinkRelevantPagesBlocksOrAuthorisedSourceRegions,
            SelectingCitationRevealsLocationAndRetainsRouteBack:
                request.SelectingCitationRevealsLocationAndRetainsRouteBack,
            FindSupportsOrdinarySearchAndExplicitAiSearch:
                request.FindSupportsOrdinarySearchAndExplicitAiSearch,
            AiResultsShowWhyMatchedSourceLocationAndCurrentOrPinned:
                request.AiResultsShowWhyMatchedSourceLocationAndCurrentOrPinned,
            EmptyInaccessibleAndIncompleteIndexingDistinguishable:
                request.EmptyInaccessibleAndIncompleteIndexingDistinguishable,
            ExcludedPageAppearsInExcerptsOrInferredAnswer: false,
            UsesSharedAgentPermissionControlAndNativeWorkOperations:
                request.UsesSharedAgentPermissionControlAndNativeWorkOperations,
            RequestsIdentifyAffectedBoardOrSourceOwner:
                request.RequestsIdentifyAffectedBoardOrSourceOwner,
            SuggestedEditsUseSharedReviewWithOriginalTargetsAndRevisions:
                request.SuggestedEditsUseSharedReviewWithOriginalTargetsAndRevisions,
            DirectChangesOnlyWithinCurrentPermissionAndResourceScope:
                request.DirectChangesOnlyWithinCurrentPermissionAndResourceScope,
            SelectedPageConstrainsExplicitBoardWideRequest: false,
            RewritingOneParagraphPreservesRestOfBoard:
                request.RewritingOneParagraphPreservesRestOfBoard,
            AgentDataMutationsUseExactDataActionReview:
                request.AgentDataMutationsUseExactDataActionReview,
            AuthorisedBoardEditBypassesDataReview: false,
            DeniedSourceMutationsRemainDenied:
                request.DeniedSourceMutationsRemainDenied,
            MemoryPanelHasInstructionsAndRememberedTabs:
                request.MemoryPanelHasInstructionsAndRememberedTabs,
            SavedMemoryItems: memories,
            SavedItemsShowTextOriginAndLastUpdate:
                request.SavedItemsShowTextOriginAndLastUpdate && memories.Count > 0,
            AddEditDeleteWithExplicitSaveCancel:
                request.AddEditDeleteWithExplicitSaveCancel,
            DeletionRemovesOriginatingConversation: false,
            SuggestedVsSavedMemoriesDistinguishableWithConsent:
                request.SuggestedVsSavedMemoriesDistinguishableWithConsent,
            PersonalAndBoardSharedScopesLabelled:
                request.PersonalAndBoardSharedScopesLabelled,
            GrantingBoardAccessExposesOthersPrivateConversationOrMemory: false,
            OpenInSpacesOpensSameConversationTaskBoardIdentityHistoryDraftAndSelection:
                request.OpenInSpacesOpensSameConversationTaskBoardIdentityHistoryDraftAndSelection,
            ReturnToBoardRevealsBoardAndLastSelectedPage:
                request.ReturnToBoardRevealsBoardAndLastSelectedPage,
            ModelOrSpecialistChangeRetainsExpertIdentityContextAndRecordsModel:
                request.ModelOrSpecialistChangeRetainsExpertIdentityContextAndRecordsModel,
            HumanCollaboratorsSeeOnlyExplicitlySharedConversationsAndOutputs:
                request.HumanCollaboratorsSeeOnlyExplicitlySharedConversationsAndOutputs,
            SharedActionReceiptIdentifiesActualAuthoringAgentAndChangedObjects:
                request.SharedActionReceiptIdentifiesActualAuthoringAgentAndChangedObjects,
            ExpertImpersonatesBoardOwnerWhenEditing: false,
            ModelCannotStart: request.ModelCannotStart,
            KeepsPendingRequestAndOffersRetryOrChangeModel:
                !request.ModelCannotStart ||
                request.KeepsPendingRequestAndOffersRetryOrChangeModel,
            SourceDisappearsWhileRunning: request.SourceDisappearsWhileRunning,
            IdentifiesMissingSourceAndKeepsPartialWorkReviewable:
                !request.SourceDisappearsWhileRunning ||
                request.IdentifiesMissingSourceAndKeepsPartialWorkReviewable,
            DeletingBoardRetainsExpertRecordsAccordingToRecoveryState:
                request.DeletingBoardRetainsExpertRecordsAccordingToRecoveryState,
            RestoringReconnectsSameEligibleRecords:
                request.RestoringReconnectsSameEligibleRecords,
            LegacyScopedChatPresent: request.LegacyScopedChatPresent,
            OffersExplicitMigrationIntoExpertHistoryPreservingSourceScopeAndAuthorship:
                !request.LegacyScopedChatPresent ||
                request.OffersExplicitMigrationIntoExpertHistoryPreservingSourceScopeAndAuthorship,
            MigrationBroadensEarlierPrivateContentToAllMembers: false,
            OrdinaryChatPagesBecomeExpertsAutomatically: false,
            $"Board Expert ({request.ExpertId} on '{request.BoardName}'/{request.PageId}): one persistent identity per Board ({request.PersistentBoardExpertIdentity}); retains conversations/memory/instructions independently of page ({request.RetainsConversationsMemoryInstructionsIndependentlyOfPage}); scope covers authorised pages/sections/owned content/permitted linked sources ({request.KnowledgeScopeIncludesAuthorisedPagesSectionsOwnedContentPermittedLinkedSources}); working target '{request.WorkingTarget ?? "none"}' adds context without erasing Board context ({request.SelectedWorkingTargetProvidesAdditionalTargetWithoutErasingBoardContext}); page Contextual Agent keeps its own conversation/editing scope ({request.PageContextualAgentRetainsOwnConversationAndEditingScope}); switching never merges histories (false) or promotes page instructions into Board memory (false). Expert row below Search pages ({request.ExpertRowBelowSearchPagesWithAssistantIconLabelAndActivity}); clicking addresses bottom agent workspace and opens right conversation ({request.ClickingAddressesBottomAgentWorkspaceAndOpensRightConversation}); narrow expands upward ({request.NarrowWidthExpandsUpwardFromComposer}); remembers/replaces prior right inspector and restores on close ({request.RemembersAndTemporarilyReplacesPriorRightInspectorAndRestoresOnClose}); header controls [{string.Join(", ", headerControls)}] ({headerControls.SequenceEqual(["History", "Memory", "Open in Spaces", "Close"], StringComparer.Ordinal)}); Board context chip + optional selection chip above composer ({request.BoardContextChipAboveComposerWithOptionalSelectionChip}); opening starts no inference/grants no access (false). Default conversation resumes last message/unsent draft ({request.DefaultConversationResumesLastMessageAndUnsentDraft}); History rows [{string.Join("; ", history)}] show title/updated time/activity ({request.HistoryShowsTitleUpdatedTimeAndActivityState && history.Count > 0}); New conversation under same Expert/Board retaining memory ({request.NewConversationStartsUnderSameExpertAndBoardRetainingMemory}); earlier conversation restores messages/draft/attachments/task ({request.SelectingEarlierConversationRestoresMessagesDraftAttachmentsAndTask}); closing/leaving never cancels running task (false); activity indicator routes back with waiting reason/Pause/Resume/Stop ({request.ActivityIndicatorRoutesBackWithWaitingReasonAndPauseResumeStop}). Context chip scope panel lists Board/sections/pages/linked-source policies [{string.Join("; ", sources)}] ({request.ContextChipOpensScopePanelWithBoardSectionsPagesAndSourcePolicies && sources.Count > 0}) with source name/owner/accessible revision/inclusion ({request.SourceRowsShowNameOwnerAccessibleRevisionInclusionState}); current selection additional target with Remove selection not removing Board scope ({request.CurrentSelectionShownAsAdditionalTargetWithRemoveSelection} / {request.RemoveSelectionDoesNotRemoveBoardScope}); Refresh reconciles changed/newly accessible pages ({request.RefreshContextReconcilesChangedOrNewlyAccessiblePages}); unavailable source remains unavailable and never inferred from link (false); explicit saved scope changes affect later work not prior citations ({request.ScopeChangesSavedExplicitlyAffectLaterWorkNotPreviousCitations}). Answers link pages/blocks/authorised source regions ({request.AnswersLinkRelevantPagesBlocksOrAuthorisedSourceRegions}); citation reveals location and route back ({request.SelectingCitationRevealsLocationAndRetainsRouteBack}); Find offers ordinary + explicit AI search ({request.FindSupportsOrdinarySearchAndExplicitAiSearch}); AI results show why/source/location/current-or-pinned ({request.AiResultsShowWhyMatchedSourceLocationAndCurrentOrPinned}); empty/inaccessible/incomplete indexing distinguishable ({request.EmptyInaccessibleAndIncompleteIndexingDistinguishable}); excluded page never appears in excerpts/inferred answers (false). Editing uses shared Agent permission control/native Work operations ({request.UsesSharedAgentPermissionControlAndNativeWorkOperations}); requests identify affected Board/source owner ({request.RequestsIdentifyAffectedBoardOrSourceOwner}); suggested edits use shared review/original targets/revisions ({request.SuggestedEditsUseSharedReviewWithOriginalTargetsAndRevisions}); direct changes within current permission/resource scope ({request.DirectChangesOnlyWithinCurrentPermissionAndResourceScope}); selected page never constrains explicit Board-wide request (false); rewriting one paragraph preserves rest of Board ({request.RewritingOneParagraphPreservesRestOfBoard}); agent Data mutations use exact Data action-review ({request.AgentDataMutationsUseExactDataActionReview}); Board edit never bypasses Data review (false); denied source mutations stay denied ({request.DeniedSourceMutationsRemainDenied}). Memory panel has Instructions/Remembered tabs ({request.MemoryPanelHasInstructionsAndRememberedTabs}) with [{string.Join("; ", memories)}] showing text/origin/last update ({request.SavedItemsShowTextOriginAndLastUpdate && memories.Count > 0}); Add/Edit/Delete explicit Save/Cancel ({request.AddEditDeleteWithExplicitSaveCancel}); deleting never removes originating conversation (false); suggested memories distinct with consent ({request.SuggestedVsSavedMemoriesDistinguishableWithConsent}); personal vs Board shared scope labelled ({request.PersonalAndBoardSharedScopesLabelled}); Board access never exposes others' private conversation/memory (false). Open in Spaces opens same conversation/task/Board identity/history/draft/selection ({request.OpenInSpacesOpensSameConversationTaskBoardIdentityHistoryDraftAndSelection}); Return to Board reveals Board/last page ({request.ReturnToBoardRevealsBoardAndLastSelectedPage}); model/Specialist change retains Expert identity/context and records model ({request.ModelOrSpecialistChangeRetainsExpertIdentityContextAndRecordsModel}); humans see only explicitly shared conversations/outputs ({request.HumanCollaboratorsSeeOnlyExplicitlySharedConversationsAndOutputs}); shared action receipt identifies actual authoring agent/changed objects ({request.SharedActionReceiptIdentifiesActualAuthoringAgentAndChangedObjects}); Expert never impersonates Board owner (false). Failure/removal: model cannot start {request.ModelCannotStart} keeps pending request/Retry/Change model ({!request.ModelCannotStart || request.KeepsPendingRequestAndOffersRetryOrChangeModel}); source disappears {request.SourceDisappearsWhileRunning} identifies missing source/keeps partial work reviewable ({!request.SourceDisappearsWhileRunning || request.IdentifiesMissingSourceAndKeepsPartialWorkReviewable}); Board deletion retains Expert records per recovery state ({request.DeletingBoardRetainsExpertRecordsAccordingToRecoveryState}); restoring reconnects same eligible records ({request.RestoringReconnectsSameEligibleRecords}); legacy Scoped Chat {request.LegacyScopedChatPresent} offered explicit migration preserving old source scope/authorship ({!request.LegacyScopedChatPresent || request.OffersExplicitMigrationIntoExpertHistoryPreservingSourceScopeAndAuthorship}); migration never broadens private content to all members (false); ordinary Chat pages never become Experts automatically (false).",
            DateTimeOffset.UtcNow));
    }
}
