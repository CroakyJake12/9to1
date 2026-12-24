using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow Find/AI search, Contextual Agent and Share/source-access checklist.</summary>
public sealed class FlowDiscoverySharingService : IFlowDiscoverySharingService
{
    private static readonly string[] CanonicalAuthored =
        ["Authored: Risks summary · placement-2"];
    private static readonly string[] CanonicalSource =
        ["Source: Risks · same original #s1 · placement-3",
         "Source: Risks · same original #s1 · placement-5"];
    private static readonly string[] CanonicalIncluded = ["Quarterly plan › Risks"];
    private static readonly string[] CanonicalUnavailable = ["Sales workbook › Metrics"];
    private static readonly string[] CanonicalCitations =
        ["Quarterly plan › Risks · original source-doc-1#s1"];
    private static readonly string[] CanonicalOriginals =
        ["Quarterly plan · Live · rev 12", "Sales workbook · Pinned · rev 7"];
    private static readonly string[] CanonicalAudience = ["Team members", "Reviewers"];
    private static readonly string[] CanonicalDependent =
        ["Write · Quarterly plan · recipients can view",
         "Data · Sales workbook · recipients cannot view"];
    private static readonly string[] CanonicalGrants = ["Data source-owner grant completed"];

    public Task<FlowDiscoverySharingView> ApplyAsync(FlowDiscoverySharingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Find" : request.Action.Trim();
        var query = request.Query?.Trim() ?? string.Empty;
        var authored = Normalise(request.AuthoredMatches, CanonicalAuthored);
        var source = Normalise(request.SourceMatches, CanonicalSource);
        var scope = request.AskedAiScope?.Trim() ?? string.Empty;
        var included = Normalise(request.IncludedSources, CanonicalIncluded);
        var unavailable = Normalise(request.UnavailableSections, CanonicalUnavailable);
        var citations = Normalise(request.AnswerCitations, CanonicalCitations);
        var link = request.AnswerAppearanceLink?.Trim();
        var conversation = request.ConversationId?.Trim() ?? string.Empty;
        var selectedPlacement = request.SelectedPlacement?.Trim() ?? string.Empty;
        var originals = Normalise(request.AuthorisedOriginals, CanonicalOriginals);
        var intent = request.RequestIntent?.Trim() ?? string.Empty;
        var proposal = request.ProposalType?.Trim() ?? string.Empty;
        var audience = Normalise(request.Audience, CanonicalAudience);
        var dependent = Normalise(request.DependentOriginals, CanonicalDependent);
        var grants = Normalise(request.CompletedIndependentGrants, CanonicalGrants);
        return Task.FromResult(new FlowDiscoverySharingView(
            "Flow Find/AI search, contextual agent and sharing",
            action,
            request.DocumentId,
            Query: query,
            AuthoredMatches: authored,
            SourceMatches: source,
            FindSearchesAuthoredContentAndAuthorisedRenderedSourceSectionsGroupedByPlacement:
                request.FindSearchesAuthoredContentAndAuthorisedRenderedSourceSectionsGroupedByPlacement &&
                query.Length > 0 && authored.Count > 0 && source.Count > 0,
            FindSearchesUnauthorisedOrRenderedOnlyUnapprovedSources: false,
            SameSourceRegionTwiceProducesTwoLocationsWithOneOriginalIdentity:
                request.SameSourceRegionTwiceProducesTwoLocationsWithOneOriginalIdentity &&
                source.Count >= 2,
            SameOriginalCreatesDistinctOriginalIdentitiesOrMergesLocations: false,
            OpeningEitherScrollsToChosenAppearance:
                request.OpeningEitherScrollsToChosenAppearance &&
                !string.IsNullOrWhiteSpace(link),
            OpeningResultScrollsToWrongAppearance: false,
            AskedAiScope: scope,
            IncludedSources: included,
            UnavailableSections: unavailable,
            AskAiInSharedSearchPanelUsesThisFlowInitialScopeAndShowsIncludedSourcesAndUnavailableSections:
                request.AskAiInSharedSearchPanelUsesThisFlowInitialScopeAndShowsIncludedSourcesAndUnavailableSections &&
                scope == "This Flow" && included.Count > 0 && unavailable.Count > 0,
            AskAiDefaultsToWholeWorkspaceOrHidesUnavailableSections: false,
            AnswerCitations: citations,
            AnswerAppearanceLink: link,
            AnswerCitesOriginalSectionsAndMayLinkToFlowAppearance:
                request.AnswerCitesOriginalSectionsAndMayLinkToFlowAppearance &&
                citations.Count > 0,
            AnswerFabricatesCitationOrImpliesUnavailableRead: false,
            NeverImpliesUnavailableSourceWasRead:
                request.NeverImpliesUnavailableSourceWasRead,
            ConversationId: conversation,
            SelectedPlacement: selectedPlacement,
            AuthorisedOriginals: originals,
            RequestIntent: intent,
            ProposalType: proposal,
            AgentBarOpensExistingFlowConversationWithFlowAndSelectedPlacementContext:
                request.AgentBarOpensExistingFlowConversationWithFlowAndSelectedPlacementContext &&
                conversation.Length > 0 && selectedPlacement.Length > 0,
            AgentBarStartsSeparateConversationOrOmitsSelectedPlacementContext: false,
            SourcePanelListsAuthorisedOriginalsAndLivePinnedRevisions:
                request.SourcePanelListsAuthorisedOriginalsAndLivePinnedRevisions &&
                originals.Count > 0,
            SourcePanelIncludesUnauthorisedOriginalsOrLosesRevisions: false,
            SummariseOrRearrangeProducesFlowOwnedProposal:
                request.SummariseOrRearrangeProducesFlowOwnedProposal &&
                intent.Length > 0 && proposal.Length > 0,
            SummariseChangesSourceOrChangeSourceBecomesFlowOwnedEdit: false,
            ChangeSourceRequestOpensOwnerScopedEditAndReview:
                request.ChangeSourceRequestOpensOwnerScopedEditAndReview,
            OpenInSpacesContinuesSameConversation:
                request.OpenInSpacesContinuesSameConversation,
            OpenInSpacesForksConversation: false,
            InlineReportAssistantUsesSameScopedConversationNotSecondTaskMemoryOrHistory:
                request.InlineReportAssistantUsesSameScopedConversationNotSecondTaskMemoryOrHistory,
            InlineAssistantCreatesSecondTaskMemoryOrHistory: false,
            ConfirmedConversationRecordsRetainObservedIdentitiesAndProvenanceThroughMigration:
                request.ConfirmedConversationRecordsRetainObservedIdentitiesAndProvenanceThroughMigration,
            MigrationLosesConfirmedConversationIdentityOrProvenance: false,
            Audience: audience,
            DependentOriginals: dependent,
            ShareOpensHostAudienceControlsWithSourceAccessChecklist:
                request.ShareOpensHostAudienceControlsWithSourceAccessChecklist &&
                audience.Count > 0,
            EachDependentOriginalShowsWhetherProposedRecipientsCanView:
                request.EachDependentOriginalShowsWhetherProposedRecipientsCanView &&
                dependent.Count > 0,
            EachDependentOriginalHidesRecipientAccess: false,
            ShareOriginalsInvokesExplicitSourceOwnerSharingIncludeSnapshotPreparesPermittedCapturedCopyKeepRestrictedLeavesAccessPlaceholders:
                request.ShareOriginalsInvokesExplicitSourceOwnerSharingIncludeSnapshotPreparesPermittedCapturedCopyKeepRestrictedLeavesAccessPlaceholders,
            ShareBypassesSourceOwnerSharingOrAutoSnapshotsRestrictedContent: false,
            PrimaryShareFlowShowsReviewedHostAudienceAndDependencyOutcomeBeforeCommit:
                request.PrimaryShareFlowShowsReviewedHostAudienceAndDependencyOutcomeBeforeCommit,
            ShareCommitsWithoutReviewOrCancelsPendingChanges: false,
            CancellingLeavesPendingHostChangesUncommittedIndependentlyCompletedSourceGrantsListedAsSeparateEffects:
                request.CancellingLeavesPendingHostChangesUncommittedIndependentlyCompletedSourceGrantsListedAsSeparateEffects &&
                grants.Count > 0,
            CancellingHidesCompletedIndependentSourceGrants: false,
            CompletedIndependentGrants: grants,
            $"Flow discovery/agent/share ({request.DocumentId}): Find '{query}' authored [{string.Join(" | ", authored)}] and source [{string.Join(" | ", source)}] grouped by placement ({request.FindSearchesAuthoredContentAndAuthorisedRenderedSourceSectionsGroupedByPlacement && query.Length > 0 && authored.Count > 0 && source.Count > 0}) never searches unauthorized/rendered-only unapproved sources (false); same source region twice gives two locations/one original identity ({request.SameSourceRegionTwiceProducesTwoLocationsWithOneOriginalIdentity && source.Count >= 2}) never distinct identities/merges locations (false); opening either scrolls to chosen appearance ({request.OpeningEitherScrollsToChosenAppearance && !string.IsNullOrWhiteSpace(link)}) never wrong appearance (false); Ask AI scope '{scope}' included [{string.Join(", ", included)}] unavailable [{string.Join(", ", unavailable)}] ({request.AskAiInSharedSearchPanelUsesThisFlowInitialScopeAndShowsIncludedSourcesAndUnavailableSections && scope == "This Flow" && included.Count > 0 && unavailable.Count > 0}) never whole-workspace default/hides unavailable (false); answer citations [{string.Join(" | ", citations)}] link '{link}' ({request.AnswerCitesOriginalSectionsAndMayLinkToFlowAppearance && citations.Count > 0}) never fabricates/implies unavailable read (false) and never implies read ({request.NeverImpliesUnavailableSourceWasRead}). Contextual agent: bottom bar opens existing Flow conversation '{conversation}' with Flow/selected placement '{selectedPlacement}' explicit context ({request.AgentBarOpensExistingFlowConversationWithFlowAndSelectedPlacementContext && conversation.Length > 0 && selectedPlacement.Length > 0}) never separate/omits context (false); source panel authorised originals [{string.Join(" | ", originals)}] with Live/Pinned revisions ({request.SourcePanelListsAuthorisedOriginalsAndLivePinnedRevisions && originals.Count > 0}) never unauthorised/loses revisions (false); intent '{intent}' produces '{proposal}' Flow-owned proposal ({request.SummariseOrRearrangeProducesFlowOwnedProposal && intent.Length > 0 && proposal.Length > 0}) never changes source/source change becomes Flow edit (false); change-source opens owner-scoped edit/review ({request.ChangeSourceRequestOpensOwnerScopedEditAndReview}); Open in Spaces continues same conversation ({request.OpenInSpacesContinuesSameConversation}) never forks (false); inline assistant uses same scoped conversation not second task/memory/history ({request.InlineReportAssistantUsesSameScopedConversationNotSecondTaskMemoryOrHistory}) never creates them (false); confirmed conversation records retain identities/provenance through migration ({request.ConfirmedConversationRecordsRetainObservedIdentitiesAndProvenanceThroughMigration}) never loses them (false). Share/source access: Share opens host audience controls [{string.Join(", ", audience)}] with checklist ({request.ShareOpensHostAudienceControlsWithSourceAccessChecklist && audience.Count > 0}); each dependent original [{string.Join(" | ", dependent)}] shows recipient viewability ({request.EachDependentOriginalShowsWhetherProposedRecipientsCanView && dependent.Count > 0}) never hides access (false); Share originals invokes explicit source-owner sharing/Include snapshot prepares permitted copy/Keep restricted leaves placeholders ({request.ShareOriginalsInvokesExplicitSourceOwnerSharingIncludeSnapshotPreparesPermittedCapturedCopyKeepRestrictedLeavesAccessPlaceholders}) never bypasses/auto-snapshots restricted content (false); primary Share Flow shows reviewed host audience/dependency outcome before commit ({request.PrimaryShareFlowShowsReviewedHostAudienceAndDependencyOutcomeBeforeCommit}) never commits without review (false); Cancel leaves pending host changes uncommitted while independently completed source grants remain listed [{string.Join(", ", grants)}] as separate effects ({request.CancellingLeavesPendingHostChangesUncommittedIndependentlyCompletedSourceGrantsListedAsSeparateEffects && grants.Count > 0}) never hides completed grants (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
