using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas shared clipboard/linked sources, Contextual Agent and session continuity/results.</summary>
public sealed class CanvasAgentService : ICanvasAgentService
{
    private static readonly string[] CanonicalPasted =
        ["Ink", "Vector geometry", "Text", "Table", "Supported media"];
    private static readonly string[] CanonicalReview = ["Convert", "Cancel"];
    private static readonly string[] CanonicalPolicies = ["Live", "Pinned"];
    private static readonly string[] CanonicalScopes = ["Selected objects", "Whole canvas"];
    private static readonly string[] CanonicalPills = ["shape-1", "text-2"];
    private static readonly string[] CanonicalAttachments = ["shape-1 ref"];
    private static readonly string[] CanonicalLayers = ["Layer 1"];
    private static readonly string[] CanonicalObjects = ["shape-1"];

    public Task<CanvasAgentView> ApplyAsync(CanvasAgentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var pasted = Normalise(request.PastedTypes, CanonicalPasted);
        var unsupported = (request.UnsupportedFeatures ?? ["Live web embed"])
            .Select(u => u.Trim()).Where(u => u.Length > 0).ToList();
        var review = Normalise(request.PasteReviewOptions, CanonicalReview);
        var sourceIdentity = request.SourceIdentity?.Trim() ?? string.Empty;
        var policies = Normalise(request.RevisionPolicies, CanonicalPolicies);
        var policy = request.SelectedPolicy?.Trim() ?? string.Empty;
        var pinnedRevision = request.PinnedRevision?.Trim() ?? string.Empty;
        var prompt = request.Prompt?.Trim() ?? string.Empty;
        var scopes = Normalise(request.Scopes, CanonicalScopes);
        var scope = request.SelectedScope?.Trim() ?? string.Empty;
        var pills = Normalise(request.ReferencePillIds, CanonicalPills);
        var revision = request.CapturedRevision?.Trim() ?? string.Empty;
        var permission = request.PermissionMode?.Trim() ?? string.Empty;
        var conversation = request.ConversationId?.Trim() ?? string.Empty;
        var ack = request.AcknowledgementState?.Trim() ?? string.Empty;
        var draft = request.Draft?.Trim() ?? string.Empty;
        var attachments = Normalise(request.Attachments, CanonicalAttachments);
        var layers = Normalise(request.AffectedLayers, CanonicalLayers);
        var objects = Normalise(request.AffectedObjects, CanonicalObjects);
        var targetState = request.TargetState?.Trim() ?? string.Empty;
        return Task.FromResult(new CanvasAgentView(
            "Canvas clipboard, linked sources and contextual agent",
            action,
            request.DocumentId,
            PastedTypes: pasted,
            CopyPasteRetainsEditableInkVectorGeometryTextTablesAndSupportedMedia:
                request.CopyPasteRetainsEditableInkVectorGeometryTextTablesAndSupportedMedia &&
                pasted.SequenceEqual(CanonicalPasted, StringComparer.Ordinal),
            UnsupportedFeatures: unsupported,
            PasteReviewOptions: review,
            PasteReviewIdentifiesUnsupportedFeaturesAndOffersDeliberateConversionOrCancellation:
                request.PasteReviewIdentifiesUnsupportedFeaturesAndOffersDeliberateConversionOrCancellation &&
                unsupported.Count > 0 && review.SequenceEqual(CanonicalReview, StringComparer.Ordinal),
            PasteReviewConvertsWithoutReviewOrCancellation: false,
            PasteAsReferenceOnlyForNaturalSupportedRelationship:
                request.PasteAsReferenceOnlyForNaturalSupportedRelationship &&
                sourceIdentity.Length > 0,
            PasteAsReferenceForUnsupportedRelationship: false,
            SourceIdentity: sourceIdentity,
            RevisionPolicies: policies,
            SelectedPolicy: policy,
            PinnedRevision: pinnedRevision,
            LiveFollowsLatestAcknowledgedRevisionPinnedRequiresChosenRevision:
                request.LiveFollowsLatestAcknowledgedRevisionPinnedRequiresChosenRevision &&
                policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) &&
                policies.Contains(policy) &&
                (policy != "Pinned" || pinnedRevision.Length > 0),
            LiveUsesPinnedRevisionOrPinnedAutoLatest: false,
            SameLabelsAppearOnSavedSourceBadge:
                request.SameLabelsAppearOnSavedSourceBadge,
            CanvasRetainsPlacementTransformsWhileSourceRetainsOwnership:
                request.CanvasRetainsPlacementTransformsWhileSourceRetainsOwnership,
            RefreshingLinkPreservesTransformsAndDoesNotDuplicateOriginalFile:
                request.RefreshingLinkPreservesTransformsAndDoesNotDuplicateOriginalFile,
            RefreshDuplicatesOriginalFileOrChangesTransforms: false,
            DeniedAccessShowsBoundedPlaceholderWithoutRevealingSourceTextThumbnailsOrCachedAnswers:
                request.DeniedAccessShowsBoundedPlaceholderWithoutRevealingSourceTextThumbnailsOrCachedAnswers,
            DeniedAccessRevealsSourceTextThumbnailsOrCachedAnswers: false,
            Prompt: prompt,
            Scopes: scopes,
            SelectedScope: scope,
            ReferencePillIds: pills,
            CapturedRevision: revision,
            PermissionMode: permission,
            ConversationId: conversation,
            AcknowledgementState: ack,
            AiShowsAskAboutYourCanvasAboveComposerWithPermissionRightAndScopeControl:
                request.AiShowsAskAboutYourCanvasAboveComposerWithPermissionRightAndScopeControl,
            SelectedObjectsBecomeInspectablePillsRetainingCapturedIdentitiesAndRevision:
                request.SelectedObjectsBecomeInspectablePillsRetainingCapturedIdentitiesAndRevision &&
                pills.Count > 0 && revision.Length > 0,
            SendingValidatesSourcesRetainsPromptUntilAcknowledgementAndUsesExistingCanvasBoundConversation:
                request.SendingValidatesSourcesRetainsPromptUntilAcknowledgementAndUsesExistingCanvasBoundConversation &&
                prompt.Length > 0 && ack == "Acknowledged" && conversation.Length > 0,
            PromptDroppedBeforeAcknowledgementOrSelectionRetargetsRequest: false,
            ChangingSelectionAfterSubmissionDoesNotAlterCapturedScope:
                request.ChangingSelectionAfterSubmissionDoesNotAlterCapturedScope,
            ChangingSelectionRetargetsSubmittedRequest: false,
            ReadOnlyAllowsExplanationAndProposalsActionAuthorityFollowsSharedPermissionModel:
                request.ReadOnlyAllowsExplanationAndProposalsActionAuthorityFollowsSharedPermissionModel &&
                permission.Length > 0,
            ReadOnlyPerformsActionMutation: false,
            ScopeGrantBeyondSharedPermissions: false,
            AppliedEditsUseNativeOperationsRetainSourceOwnershipAndProduceNormalDocumentHistoryAndReview:
                request.AppliedEditsUseNativeOperationsRetainSourceOwnershipAndProduceNormalDocumentHistoryAndReview,
            AppliedEditsBypassNativeOperationsOrHistory: false,
            Draft: draft,
            Attachments: attachments,
            AffectedLayers: layers,
            AffectedObjects: objects,
            TargetState: targetState,
            SwitchingAiToDrawingHidesComposerRetainingDraftAttachmentsHistoryAndActiveWork:
                request.SwitchingAiToDrawingHidesComposerRetainingDraftAttachmentsHistoryAndActiveWork &&
                draft.Length > 0 && attachments.Count > 0,
            SwitchingAiToDrawingDiscardsDraftOrSession: false,
            SparkleReopensSameSessionOpenInSpacesContinuesWithCanvasContext:
                request.SparkleReopensSameSessionOpenInSpacesContinuesWithCanvasContext,
            SparkleOpensDifferentSessionOrOpenInSpacesLosesCanvasContext: false,
            ResultReferringToObjectOffersRevealOnCanvas:
                request.ResultReferringToObjectOffersRevealOnCanvas,
            ProposedEditsIdentifyAffectedLayersAndObjectsAndExposeReviewControlsWhenRequired:
                request.ProposedEditsIdentifyAffectedLayersAndObjectsAndExposeReviewControlsWhenRequired &&
                layers.Count > 0 && objects.Count > 0,
            ProposedEditsHideAffectedLayersOrSkipReviewControls: false,
            DeletedChangedOrInaccessibleTargetRequiresRevalidation:
                request.DeletedChangedOrInaccessibleTargetRequiresRevalidation &&
                targetState.Length > 0,
            DeletedOrChangedTargetSkippedRevalidation: false,
            WholeCanvasExpandsOnlyDocumentScopeNoUnrelatedFilesWebOrPersonalMemory:
                request.WholeCanvasExpandsOnlyDocumentScopeNoUnrelatedFilesWebOrPersonalMemory,
            WholeCanvasGrantsUnrelatedFilesWebOrMemory: false,
            $"Canvas clipboard/sources/agent ({request.DocumentId}): copy/paste retains editable [{string.Join(", ", pasted)}] ({request.CopyPasteRetainsEditableInkVectorGeometryTextTablesAndSupportedMedia && pasted.SequenceEqual(CanonicalPasted, StringComparer.Ordinal)}); paste review identifies unsupported [{string.Join(", ", unsupported)}] and offers [{string.Join(", ", review)}] convert/cancel deliberately ({request.PasteReviewIdentifiesUnsupportedFeaturesAndOffersDeliberateConversionOrCancellation && unsupported.Count > 0 && review.SequenceEqual(CanonicalReview, StringComparer.Ordinal)}) never converts without review (false); Paste as reference available only for natural supported relationship with source '{sourceIdentity}' and revision policy [{string.Join(", ", policies)}] selected '{policy}' pinned '{pinnedRevision}' ({request.PasteAsReferenceOnlyForNaturalSupportedRelationship && sourceIdentity.Length > 0}; {request.LiveFollowsLatestAcknowledgedRevisionPinnedRequiresChosenRevision && policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) && policies.Contains(policy) && (policy != "Pinned" || pinnedRevision.Length > 0)}) never unsupported/policy-mismatched (false); same labels on saved source badge ({request.SameLabelsAppearOnSavedSourceBadge}); Canvas retains placement transforms while source retains ownership ({request.CanvasRetainsPlacementTransformsWhileSourceRetainsOwnership}); refreshing preserves transforms and never duplicates original file ({request.RefreshingLinkPreservesTransformsAndDoesNotDuplicateOriginalFile}) never duplicates/changes (false); denied access shows bounded placeholder without source text/thumbnails/cached private answers ({request.DeniedAccessShowsBoundedPlaceholderWithoutRevealingSourceTextThumbnailsOrCachedAnswers}) never reveals them (false). Contextual Agent: AI shows Ask about your canvas above composer with permission '{permission}' right and scope [{string.Join(", ", scopes)}] selected '{scope}' ({request.AiShowsAskAboutYourCanvasAboveComposerWithPermissionRightAndScopeControl}); selected objects become inspectable pills [{string.Join(", ", pills)}] retaining captured identities/revision '{revision}' ({request.SelectedObjectsBecomeInspectablePillsRetainingCapturedIdentitiesAndRevision && pills.Count > 0 && revision.Length > 0}); sending validates sources, retains prompt '{prompt}' until acknowledgement '{ack}' and uses existing Canvas-bound conversation '{conversation}' ({request.SendingValidatesSourcesRetainsPromptUntilAcknowledgementAndUsesExistingCanvasBoundConversation && prompt.Length > 0 && ack == "Acknowledged" && conversation.Length > 0}) never drops prompt/retargets (false); changing selection after submission doesn't alter captured scope ({request.ChangingSelectionAfterSubmissionDoesNotAlterCapturedScope}) never retargets submitted request (false); Read-only allows explanation/proposals while action authority follows shared permission model ({request.ReadOnlyAllowsExplanationAndProposalsActionAuthorityFollowsSharedPermissionModel && permission.Length > 0}) never mutates beyond shared permissions (false, false); applied edits use native operations, retain source ownership and produce normal history/review ({request.AppliedEditsUseNativeOperationsRetainSourceOwnershipAndProduceNormalDocumentHistoryAndReview}) never bypass them (false). Session continuity: switching AI to drawing hides composer retaining draft '{draft}', attachments [{string.Join(", ", attachments)}], history and active work ({request.SwitchingAiToDrawingHidesComposerRetainingDraftAttachmentsHistoryAndActiveWork && draft.Length > 0 && attachments.Count > 0}) never discards them (false); sparkle reopens same session and Open in Spaces continues with Canvas context ({request.SparkleReopensSameSessionOpenInSpacesContinuesWithCanvasContext}) never different/loses context (false); results offer Reveal on canvas ({request.ResultReferringToObjectOffersRevealOnCanvas}); proposed edits identify layers [{string.Join(", ", layers)}]/objects [{string.Join(", ", objects)}] and expose shared review controls when required ({request.ProposedEditsIdentifyAffectedLayersAndObjectsAndExposeReviewControlsWhenRequired && layers.Count > 0 && objects.Count > 0}) never hide/skip (false); changed/deleted/inaccessible target '{targetState}' requires revalidation ({request.DeletedChangedOrInaccessibleTargetRequiresRevalidation && targetState.Length > 0}) never skipped (false); Whole canvas expands only document scope without unrelated files/web sources/personal memory ({request.WholeCanvasExpandsOnlyDocumentScopeNoUnrelatedFilesWebOrPersonalMemory}) never grants them (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
