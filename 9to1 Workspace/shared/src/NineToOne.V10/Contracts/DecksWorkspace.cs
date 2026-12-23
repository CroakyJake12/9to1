namespace NineToOne.V10.Contracts;

/// <summary>Decks domain shell: shared flashcard artifact identity, surfaces and personal-evidence separation.</summary>
public sealed record DecksRequest(
    string Action = "Open",
    string SetId = "deck-set-1",
    string ArtifactId = "artifact-deck-1",
    string Title = "Biology essentials",
    string Owner = "learner-1",
    IReadOnlyList<string>? Cards = null,
    bool SetRemainsSameEditableArtifactWhenOpenedFromWorkFilesStudyOrConversation = true,
    bool OpeningElsewhereCreatesDifferentArtifactOrCopy = false,
    bool SharedCardContentAndEachLearnerPersonalReviewEvidenceRemainSeparate = true,
    bool SharedCardsIncludeOrMutatePersonalReviewEvidence = false,
    bool CollectionReviewAndEditSurfacesUseSameCardsNotImportCopiesOnModeChange = true,
    bool ChangingModeImportsCopiesInsteadOfSameCards = false,
    bool DecksSectionDeclared = true,
    bool SetIdentityAndPersonalEvidenceSectionDeclared = true);

public interface IDecksService
{
    Task<DecksView> ApplyAsync(DecksRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record DecksView(
    string SectionHeading,
    string Action,
    string DecksSectionHeading,
    bool DecksSectionPresent,
    string SetIdentityAndPersonalEvidenceHeading,
    bool SetIdentityAndPersonalEvidenceSectionPresent,
    string SetId,
    string ArtifactId,
    string Title,
    string Owner,
    IReadOnlyList<string> Cards,
    bool SetRemainsSameEditableArtifactWhenOpenedFromWorkFilesStudyOrConversation,
    bool OpeningElsewhereCreatesDifferentArtifactOrCopy,
    bool SharedCardContentAndEachLearnerPersonalReviewEvidenceRemainSeparate,
    bool SharedCardsIncludeOrMutatePersonalReviewEvidence,
    bool CollectionReviewAndEditSurfacesUseSameCardsNotImportCopiesOnModeChange,
    bool ChangingModeImportsCopiesInsteadOfSameCards,
    string Message,
    DateTimeOffset At);
