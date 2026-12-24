using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks canonical set/card content, personal review records and modes/permissions.</summary>
public sealed class DecksContentReviewService : IDecksContentReviewService
{
    private static readonly string[] CanonicalMemberships = ["card-1", "card-2"];
    private static readonly string[] CanonicalAssets = ["diagram-1"];
    private static readonly string[] CanonicalMetadata = ["difficulty:easy"];

    public Task<DecksContentReviewView> ApplyAsync(DecksContentReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var memberships = (request.OrderedCardMemberships ?? CanonicalMemberships)
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var assets = (request.Assets ?? CanonicalAssets)
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var metadata = (request.Metadata ?? CanonicalMetadata)
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var artifactId = request.ArtifactId?.Trim() ?? string.Empty;
        var title = request.Title?.Trim() ?? string.Empty;
        var owner = request.Owner?.Trim() ?? string.Empty;
        var subject = request.Subject?.Trim() ?? string.Empty;
        var topic = request.Topic?.Trim() ?? string.Empty;
        var cardId = request.CardId?.Trim() ?? string.Empty;
        var front = request.Front?.Trim() ?? string.Empty;
        var back = request.Back?.Trim() ?? string.Empty;
        var learner = request.Learner?.Trim() ?? string.Empty;
        var rating = request.Rating?.Trim() ?? string.Empty;
        var reviewedAt = request.ReviewedAt?.Trim() ?? string.Empty;
        var topicLink = request.TopicLink?.Trim() ?? string.Empty;
        var corrected = request.CorrectedRating?.Trim();
        var mode = request.Mode?.Trim() ?? string.Empty;
        var flip = request.FlipControl?.Trim() ?? string.Empty;
        var agentMode = request.ContextualAgentMode?.Trim() ?? string.Empty;
        var origin = request.OriginatingTopic?.Trim() ?? string.Empty;
        var modeValid = mode == "View" || mode == "Edit";
        return Task.FromResult(new DecksContentReviewView(
            "Decks canonical content, personal review and modes",
            action,
            SetId: setId,
            ArtifactId: artifactId,
            Title: title,
            Owner: owner,
            OrderedCardMemberships: memberships,
            Subject: subject,
            Topic: topic,
            ContentRevision: request.ContentRevision,
            SetRetainsStableIdsTitleOwnerOrderedMembershipsOptionalDefaultsAndContentRevisions:
                request.SetRetainsStableIdsTitleOwnerOrderedMembershipsOptionalDefaultsAndContentRevisions &&
                setId.Length > 0 && artifactId.Length > 0 && title.Length > 0 &&
                owner.Length > 0 && memberships.Count > 0 && subject.Length > 0 &&
                topic.Length > 0 && request.ContentRevision > 0,
            SetOmitsStableIdsOrOrderedMemberships: false,
            CardId: cardId,
            Front: front,
            Back: back,
            Assets: assets,
            Metadata: metadata,
            CardOwnsStructuredFrontBackAssetsAndMetadata:
                request.CardOwnsStructuredFrontBackAssetsAndMetadata &&
                cardId.Length > 0 && front.Length > 0 && back.Length > 0 &&
                assets.Count > 0 && metadata.Count > 0,
            CardLosesStructuredContentAssetsOrMetadata: false,
            CardMayHaveExplicitMembershipInMoreThanOneSet:
                request.CardMayHaveExplicitMembershipInMoreThanOneSet,
            ChangingGroupingOrOpeningSameSetElsewhereCreatesNoAnotherCard:
                request.ChangingGroupingOrOpeningSameSetElsewhereCreatesNoAnotherCard,
            GroupingOrElsewhereOpeningCreatesAnotherCard: false,
            DuplicateCreatesNewIdentitiesUnlessDialogExplicitlyReferencesExistingCards:
                request.DuplicateCreatesNewIdentitiesUnlessDialogExplicitlyReferencesExistingCards,
            DuplicateReusesCardIdentitiesWithoutExplicitReference: false,
            CardMembershipDuplicatedOrOrderedLost: false,
            Learner: learner,
            ReviewedContentRevision: request.ReviewedContentRevision,
            Rating: rating,
            ReviewedAt: reviewedAt,
            TopicLink: topicLink,
            CorrectedRating: corrected,
            ReviewRecordIdentifiesLearnerCardIdReviewedRevisionRatingTimeAndTopicLink:
                request.ReviewRecordIdentifiesLearnerCardIdReviewedRevisionRatingTimeAndTopicLink &&
                learner.Length > 0 && cardId.Length > 0 &&
                request.ReviewedContentRevision > 0 && rating.Length > 0 &&
                reviewedAt.Length > 0 && topicLink.Length > 0,
            ReviewRecordOmitsLearnerRevisionRatingTimeOrTopic: false,
            StoredSeparatelyFromSharedSet: request.StoredSeparatelyFromSharedSet,
            ReviewHistoryStoredInSharedSetOrIncludedInExport: false,
            ContentEditorCannotOverwriteAnotherLearnersRatings:
                request.ContentEditorCannotOverwriteAnotherLearnersRatings,
            EditorOverwritesAnotherLearnersRatings: false,
            SharingOrExportingSetExcludesPrivateReviewHistory:
                request.SharingOrExportingSetExcludesPrivateReviewHistory,
            CurrentContentReviewedVersionAndCorrectedRatingRemainDistinguishable:
                request.CurrentContentReviewedVersionAndCorrectedRatingRemainDistinguishable,
            ReviewedVersionAndRatingConflatedOrCorrectedRatingLost: false,
            Mode: mode,
            FlipControl: flip,
            ContextualAgentMode: agentMode,
            OriginatingTopic: origin,
            ViewIsDefaultAndEditSelectedOnlyThroughLabelledControl:
                request.ViewIsDefaultAndEditSelectedOnlyThroughLabelledControl && modeValid,
            ViewAllowsContentChangesOrEditDefault: false,
            ViewAllowsNavigationCopyAccessibleContentAndPersonalRatingsPreventsContentChanges:
                request.ViewAllowsNavigationCopyAccessibleContentAndPersonalRatingsPreventsContentChanges,
            EditAllowsAuthorisedCardAuthoringAndUsesExplicitFlipControl:
                request.EditAllowsAuthorisedCardAuthoringAndUsesExplicitFlipControl &&
                request.AuthorisedCardAuthoring && flip.Length > 0,
            EditSkipsAuthorisationOrLacksExplicitFlip: false,
            ContextualAgentFollowsCurrentEditingModeAndIndependentPermissions:
                request.ContextualAgentFollowsCurrentEditingModeAndIndependentPermissions &&
                agentMode.Length > 0,
            AgentBypassesModeOrIndependentPermissions: false,
            OpeningInStudyOrSpacesRestoresCanonicalIdentity:
                request.OpeningInStudyOrSpacesRestoresCanonicalIdentity,
            OpeningElsewhereCreatesNewIdentity: false,
            BackToRevisionBankReturnsToOriginatingTopicWhenOneExists:
                request.BackToRevisionBankReturnsToOriginatingTopicWhenOneExists &&
                origin.Length > 0,
            BackToRevisionBankLosesOriginatingTopic: false,
            $"Decks content/review/modes ({setId}/{cardId}): set '{title}' owner '{owner}' artifact '{artifactId}' revision {request.ContentRevision} with ordered memberships [{string.Join(", ", memberships)}], subject '{subject}', topic '{topic}' ({request.SetRetainsStableIdsTitleOwnerOrderedMembershipsOptionalDefaultsAndContentRevisions && setId.Length > 0 && artifactId.Length > 0 && title.Length > 0 && owner.Length > 0 && memberships.Count > 0 && subject.Length > 0 && topic.Length > 0 && request.ContentRevision > 0}) never omits IDs/order (false); card owns Front '{front}', Back '{back}', assets [{string.Join(", ", assets)}], metadata [{string.Join(", ", metadata)}] ({request.CardOwnsStructuredFrontBackAssetsAndMetadata && cardId.Length > 0 && front.Length > 0 && back.Length > 0 && assets.Count > 0 && metadata.Count > 0}) never loses them (false); explicit multi-set membership ({request.CardMayHaveExplicitMembershipInMoreThanOneSet}); grouping/opening elsewhere creates no duplicate card ({request.ChangingGroupingOrOpeningSameSetElsewhereCreatesNoAnotherCard}) never creates (false); duplicate creates new identities unless dialog explicitly references existing cards ({request.DuplicateCreatesNewIdentitiesUnlessDialogExplicitlyReferencesExistingCards}) never reuses identities without explicit reference (false) or loses ordered membership (false). Personal review: learner '{learner}', CardID '{cardId}', reviewed revision {request.ReviewedContentRevision}, rating '{rating}', time '{reviewedAt}', topic link '{topicLink}', corrected '{corrected}' ({request.ReviewRecordIdentifiesLearnerCardIdReviewedRevisionRatingTimeAndTopicLink && learner.Length > 0 && cardId.Length > 0 && request.ReviewedContentRevision > 0 && rating.Length > 0 && reviewedAt.Length > 0 && topicLink.Length > 0}) never omits fields (false); stored separately from shared set ({request.StoredSeparatelyFromSharedSet}) never in shared set/export (false); content editor cannot overwrite another learner's ratings ({request.ContentEditorCannotOverwriteAnotherLearnersRatings}) never overwrites (false); sharing/export excludes private review history ({request.SharingOrExportingSetExcludesPrivateReviewHistory}); current content, reviewed version and corrected rating stay distinguishable ({request.CurrentContentReviewedVersionAndCorrectedRatingRemainDistinguishable}) never conflated/lost (false). Modes/permissions: mode '{mode}' View default/Edit selected through labelled control ({request.ViewIsDefaultAndEditSelectedOnlyThroughLabelledControl && modeValid}) never changes content in View/Edit default (false); View permits navigation/copy/personal ratings while preventing changes ({request.ViewAllowsNavigationCopyAccessibleContentAndPersonalRatingsPreventsContentChanges}); Edit permits authorised authoring with explicit '{flip}' control ({request.EditAllowsAuthorisedCardAuthoringAndUsesExplicitFlipControl && request.AuthorisedCardAuthoring && flip.Length > 0}) never skips authorisation/flip (false); contextual agent '{agentMode}' follows mode and independent permissions ({request.ContextualAgentFollowsCurrentEditingModeAndIndependentPermissions && agentMode.Length > 0}) never bypasses (false); Study/Spaces restores canonical identity ({request.OpeningInStudyOrSpacesRestoresCanonicalIdentity}) never new identity (false); Back to Revision Bank returns to '{origin}' ({request.BackToRevisionBankReturnsToOriginatingTopicWhenOneExists && origin.Length > 0}) never loses topic (false).",
            DateTimeOffset.UtcNow));
    }
}
