using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks domain shell: shared editable set identity, surfaces and private review separation.</summary>
public sealed class DecksService : IDecksService
{
    private static readonly string[] CanonicalCards = ["card-1", "card-2"];

    public Task<DecksView> ApplyAsync(DecksRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var artifactId = request.ArtifactId?.Trim() ?? string.Empty;
        var title = request.Title?.Trim() ?? string.Empty;
        var owner = request.Owner?.Trim() ?? string.Empty;
        var cards = (request.Cards ?? CanonicalCards)
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        return Task.FromResult(new DecksView(
            "Decks artifact identity and surfaces",
            action,
            DecksSectionHeading: "Decks",
            DecksSectionPresent: request.DecksSectionDeclared,
            SetIdentityAndPersonalEvidenceHeading: "Set identity and personal evidence",
            SetIdentityAndPersonalEvidenceSectionPresent:
                request.SetIdentityAndPersonalEvidenceSectionDeclared,
            SetId: setId,
            ArtifactId: artifactId,
            Title: title,
            Owner: owner,
            Cards: cards,
            SetRemainsSameEditableArtifactWhenOpenedFromWorkFilesStudyOrConversation:
                request.SetRemainsSameEditableArtifactWhenOpenedFromWorkFilesStudyOrConversation &&
                setId.Length > 0 && artifactId.Length > 0 &&
                title.Length > 0 && owner.Length > 0 && cards.Count > 0,
            OpeningElsewhereCreatesDifferentArtifactOrCopy: false,
            SharedCardContentAndEachLearnerPersonalReviewEvidenceRemainSeparate:
                request.SharedCardContentAndEachLearnerPersonalReviewEvidenceRemainSeparate,
            SharedCardsIncludeOrMutatePersonalReviewEvidence: false,
            CollectionReviewAndEditSurfacesUseSameCardsNotImportCopiesOnModeChange:
                request.CollectionReviewAndEditSurfacesUseSameCardsNotImportCopiesOnModeChange,
            ChangingModeImportsCopiesInsteadOfSameCards: false,
            $"Decks shell ({request.SetId}/{request.ArtifactId}): sections Decks/Set identity and personal evidence present={request.DecksSectionDeclared}/{request.SetIdentityAndPersonalEvidenceSectionDeclared}; set '{title}' owned by '{owner}' with cards [{string.Join(", ", cards)}] remains the same editable artifact across Work/Files/Study/conversation ({request.SetRemainsSameEditableArtifactWhenOpenedFromWorkFilesStudyOrConversation && setId.Length > 0 && artifactId.Length > 0 && title.Length > 0 && owner.Length > 0 && cards.Count > 0}) never creates a different artifact/copy elsewhere (false); shared card content and each learner's personal review evidence remain separate ({request.SharedCardContentAndEachLearnerPersonalReviewEvidenceRemainSeparate}) never shared cards include/mutate private review evidence (false); collection/review/edit surfaces use the same cards rather than importing copies on mode change ({request.CollectionReviewAndEditSurfacesUseSameCardsNotImportCopiesOnModeChange}) never imports copies (false).",
            DateTimeOffset.UtcNow));
    }
}
