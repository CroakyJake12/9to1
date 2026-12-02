using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.CUI.Tests;

public sealed class CardCuiWorkspaceTests
{
    private static CardSide Side(string text) => new()
    {
        DocumentFormat = "9to1.home-productivity-bundle/1",
        Document = JsonDocument.Parse("{}").RootElement.Clone(),
        SearchText = text,
    };

    private static SceneState Build(bool useCanonicalReviews = false)
    {
        var empty = CardSetOperations.Create("owner:alpha", "A Level Law");
        var original = CardSetOperations.AddCards(empty,
            [(Side("Mens rea"), Side("Guilty mind")),
             (Side("Actus reus"), Side("Guilty act")),
             (Side("Causation"), Side("Result"))],
            empty.Revision, CardInteractionMode.Edit);
        var state = new SceneState(original);
        ICardCuiReviewOwner reviews = useCanonicalReviews
            ? new CardCuiStudyReviewOwner(new CardStudyReviewCoordinator(state, state, state, state, state), state)
            : state;
        state.ReviewOwner = reviews;
        state.Ui = new CardCuiWorkspace(state,
            new CardMutationGateway(state, state, state),
            state, reviews, creator: state, deletion: state);
        return state;
    }

    [Fact]
    public void RealCuiDocumentParsesWithExistingParser()
    {
        Assert.NotNull(CardCuiWorkspace.LoadDocument());
    }

    [Fact]
    public async Task OpensCanonicalSetNavigatesFlipsAndFiltersWithoutMutatingCards()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        Assert.False(ui.CanNext);
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.Equal("A Level Law", ui.SetTitle);
        Assert.Equal("1 / 3", ui.PositionLabel);
        Guid first = ui.SelectedCardId!.Value;
        await ui.DispatchAsync("9to1.Cards.Next", null);
        Assert.Equal("2 / 3", ui.PositionLabel);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.Equal("Back", ui.SideLabel);
        Assert.True(ui.TrySetValue("SearchText", "Causation"));
        Assert.Equal("1 / 1", ui.PositionLabel);
        Assert.Equal(state.Canonical.Cards[2].CardId, ui.SelectedCardId);
        Assert.False(ui.CanNext);
        string unmatched = new string('z', 513);
        Assert.True(ui.TrySetValue("SearchText", unmatched));
        Assert.Equal(unmatched, ui.SearchText);
        Assert.Null(ui.SelectedCardId);
        Assert.True(ui.TrySetValue("SearchText", ""));
        Assert.Equal("1 / 3", ui.PositionLabel);
        Assert.Equal(first, state.Canonical.Cards[0].CardId);
        Assert.Equal(2, state.Canonical.Revision);
    }

    [Fact]
    public async Task LongSearchThroughCuiFindsExactCardWithoutTruncating()
    {
        string prefix = new string('x', 512);
        string query = prefix + " exact ending";
        CardSet empty = CardSetOperations.Create("owner:alpha", "Long passages");
        CardSet set = CardSetOperations.AddCards(empty,
            [(Side(prefix + " other ending"), Side("No match")),
             (Side("Prompt"), Side(query))], empty.Revision, CardInteractionMode.Edit);
        var state = new SceneState(set);
        var ui = new CardCuiWorkspace(state, new CardMutationGateway(state, state, state), state, state);
        state.Ui = ui;
        await ui.DispatchAsync("9to1.Cards.Open", null);

        Assert.True(ui.TrySetValue("SearchText", query));
        Assert.Equal(query, ui.SearchText);
        Assert.Equal(set.Cards[1].CardId, ui.SelectedCardId);
        Assert.Equal("1 / 1", ui.PositionLabel);
        Assert.Equal(0, state.Commits);
        Assert.Equal(set.Revision, state.Canonical.Revision);
    }

    [Fact]
    public async Task EditModeRequiresAndObservesCanonicalCommitBeforePublishingSuccess()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanEdit);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.True(ui.CanEdit);
        await ui.DispatchAsync("9to1.Cards.EditSide", null);
        Assert.Equal(1, state.Commits);
        Assert.Equal("Edited by canonical engine", state.Canonical.Cards[0].Front.SearchText);
        Assert.Contains("Saved revision", ui.Status);
        Assert.Equal(3, state.Canonical.Revision);
        Assert.Equal("Mens rea", state.Original.Cards[0].Front.SearchText);
    }

    [Fact]
    public async Task DeniedCommitLeavesCurrentDeckUntouchedAndReportsFailure()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        state.CanApprove = false;
        await ui.DispatchAsync("9to1.Cards.EditSide", null);
        Assert.Equal(0, state.Commits);
        Assert.Equal(2, state.Canonical.Revision);
        Assert.Contains("No changes saved", ui.Status);
    }

    [Fact]
    public async Task SubjectAndTopicSidebarFiltersWithoutDuplicatingOrSavingChanges()
    {
        CardSet empty = CardSetOperations.Create("owner:alpha", "Topics");
        CardSet set = CardSetOperations.AddCards(empty,
            [(Side("Card A"), Side("A")), (Side("Card B"), Side("B"))],
            empty.Revision, CardInteractionMode.Edit);
        Guid first = set.Cards[0].CardId;
        Guid second = set.Cards[1].CardId;
        set = CardSetOperations.AssignGrouping(set, first, "Law", "Mens rea",
            null, set.Revision, CardInteractionMode.Edit);
        set = CardSetOperations.AssignGrouping(set, second, "Maths", "Mechanics",
            null, set.Revision, CardInteractionMode.Edit);
        var state = new SceneState(set);
        var ui = new CardCuiWorkspace(state, new CardMutationGateway(state, state, state), state, state);
        state.Ui = ui;

        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.Equal("Grouping: set", ui.GroupModeLabel);
        await ui.DispatchAsync("9to1.Cards.CycleGrouping", null);
        Assert.Equal("Grouping: subject", ui.GroupModeLabel);
        Assert.Equal(new[] { "Law", "Maths" }, ui.GroupNames);
        Assert.Equal(first, ui.SelectedCardId);
        Assert.True(ui.TrySetValue("SelectedGroupIndex", 1));
        Assert.Equal(second, ui.SelectedCardId);
        Assert.False(ui.TrySetValue("SelectedGroupIndex", 100));
        Assert.Equal("1 / 1", ui.PositionLabel);
        await ui.DispatchAsync("9to1.Cards.CycleGrouping", null);
        Assert.Equal("Grouping: topic", ui.GroupModeLabel);
        Assert.Contains("Mens rea", ui.GroupNames);
        Assert.Contains("Mechanics", ui.GroupNames);
        Assert.Equal(set.SetId, state.Canonical.SetId);
        Assert.Equal(set.Revision, state.Canonical.Revision);
        Assert.Equal(0, state.Commits);
        Assert.Contains("session only", ui.Status);
    }

    [Fact]
    public async Task OrientationPreferencesOnlyAdvanceAfterCanonicalOwnerAcknowledgement()
    {
        SceneState state = Build();
        var ui = new CardCuiWorkspace(state,
            new CardMutationGateway(state, state, state), state, state, state);
        state.Ui = ui;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.Equal("Navigation: vertical", ui.OrientationLabel);

        state.CanWritePreferences = false;
        await ui.DispatchAsync("9to1.Cards.ToggleOrientation", null);
        Assert.Equal("Navigation: vertical", ui.OrientationLabel);
        Assert.Contains("not changed", ui.Status);

        state.CanWritePreferences = true;
        await ui.DispatchAsync("9to1.Cards.ToggleOrientation", null);
        Assert.Equal("Navigation: horizontal", ui.OrientationLabel);
        Assert.Equal(CardNavigationDirection.Horizontal,
            state.SavedPreferences?.Navigation);
        Assert.Contains("saved", ui.Status);
        Assert.Equal(0, state.Commits);
    }

    [Fact]
    public async Task CanonicalCreateAndDuplicateRetainStructuredSidesAndReloadCommittedRevisions()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanCreate);
        Assert.False(ui.CanDuplicate);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);

        Assert.True(ui.CanCreate);
        Assert.True(ui.CanDuplicate);
        await ui.DispatchAsync("9to1.Cards.Add", null);
        Assert.Equal(4, state.Canonical.Cards.Count);
        Assert.Equal(3, state.Canonical.Revision);
        Assert.Equal(1, state.Commits);
        Assert.Contains("Card created", ui.Status);
        var ids = state.Canonical.Cards.Select(card => card.CardId).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());

        await ui.DispatchAsync("9to1.Cards.Duplicate", null);
        Assert.Equal(5, state.Canonical.Cards.Count);
        Assert.Equal(4, state.Canonical.Revision);
        Assert.Equal(2, state.Commits);
        Assert.Contains("Card duplicated", ui.Status);
        Assert.Equal(state.Canonical.Cards[0].Front.Document.GetRawText(),
            state.Canonical.Cards[1].Front.Document.GetRawText());
    }

    [Fact]
    public async Task CancelledCreationAndDeniedWritesDoNotMutateCanonicalSet()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);

        state.CancelCreation = true;
        await ui.DispatchAsync("9to1.Cards.Add", null);
        Assert.Equal(0, state.Commits);
        Assert.Equal(3, state.Canonical.Cards.Count);
        Assert.Contains("cancelled", ui.Status);

        state.CancelCreation = false;
        state.CanApprove = false;
        await ui.DispatchAsync("9to1.Cards.Add", null);
        Assert.Equal(0, state.Commits);
        Assert.Contains("No changes saved", ui.Status);
        await ui.DispatchAsync("9to1.Cards.Duplicate", null);
        Assert.Equal(0, state.Commits);
        Assert.Equal(3, state.Canonical.Cards.Count);
    }

    [Fact]
    public async Task DeclinedDeletionDoesNotChangeCanonicalSetOrAskStoreToCommit()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanDelete);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.True(ui.CanDelete);
        state.CanApproveDeletion = false;

        await ui.DispatchAsync("9to1.Cards.Delete", null);

        Assert.Equal(0, state.Commits);
        Assert.Equal(3, state.Canonical.Cards.Count);
        Assert.All(state.Canonical.Cards, card => Assert.False(card.IsDeleted));
        Assert.Contains("cancelled", ui.Status);
    }

    [Fact]
    public async Task ApprovedDeletionStaysRecoverableAndUsesCanonicalGateway()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Guid selected = ui.SelectedCardId!.Value;

        await ui.DispatchAsync("9to1.Cards.Delete", null);

        Assert.Equal(1, state.Commits);
        Assert.Equal(3, state.Canonical.Cards.Count);
        Assert.True(state.Canonical.Cards.Single(card => card.CardId == selected).IsDeleted);
        Assert.Equal(2, state.Canonical.Cards.Count(card => !card.IsDeleted));
        Assert.NotEqual(selected, ui.SelectedCardId);
        Assert.Contains("recoverable", ui.Status);
    }

    [Fact]
    public async Task PreviewApprovalNeverOverridesDeniedCanonicalPermission()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        state.CanApprove = false;

        await ui.DispatchAsync("9to1.Cards.Delete", null);

        Assert.Equal(0, state.Commits);
        Assert.All(state.Canonical.Cards, card => Assert.False(card.IsDeleted));
        Assert.Contains("No changes saved", ui.Status);
    }

    [Fact]
    public async Task RecoverDeletedCardThroughAuthoredPickerAndCanonicalReceipt()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Guid first = ui.SelectedCardId!.Value;

        Assert.False(ui.CanRestore);
        await ui.DispatchAsync("9to1.Cards.Delete", null);
        Assert.True(ui.CanRestore);
        Assert.Single(ui.RecoveryNames);
        Assert.Contains("Mens rea", ui.RecoveryNames[0]);
        Assert.True(ui.TrySetValue("SelectedRecoveryIndex", 0));
        Assert.False(ui.TrySetValue("SelectedRecoveryIndex", 3));

        await ui.DispatchAsync("9to1.Cards.Restore", null);

        Assert.Equal(2, state.Commits);
        Assert.Equal(4, state.Canonical.Revision);
        Assert.Equal(first, state.Canonical.Cards[0].CardId);
        Assert.False(state.Canonical.Cards[0].IsDeleted);
        Assert.Empty(ui.RecoveryNames);
        Assert.False(ui.CanRestore);
        Assert.Contains("Card restored", ui.Status);
        Assert.True(ui.CanDelete);
    }

    [Fact]
    public async Task RestoreRespectsCanonicalPermissionAndRetainsDeletedCardOnDenial()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Guid first = ui.SelectedCardId!.Value;
        await ui.DispatchAsync("9to1.Cards.Delete", null);
        Assert.True(ui.CanRestore);
        state.CanApprove = false;

        await ui.DispatchAsync("9to1.Cards.Restore", null);

        Assert.Equal(1, state.Commits);
        Assert.True(state.Canonical.Cards.Single(card => card.CardId == first).IsDeleted);
        Assert.Single(ui.RecoveryNames);
        Assert.Contains("No changes saved", ui.Status);
    }

    [Fact]
    public async Task PersonalReviewRequiresActualReceiptButDoesNotMutateSharedDeck()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanRate);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.True(ui.CanRate);
        await ui.DispatchAsync("9to1.Cards.RateRed", null);
        Assert.Equal(CardReviewRating.Red, state.PersonalReview);
        Assert.Equal(2, state.Canonical.Revision);
        Assert.Contains("Review saved", ui.Status);
        state.CanWriteReview = false;
        await ui.DispatchAsync("9to1.Cards.RateGreen", null);
        Assert.Contains("Review not saved", ui.Status);
        Assert.Equal(CardReviewRating.Red, state.PersonalReview);
    }

    [Theory]
    [InlineData("9to1.Cards.RateRed")]
    [InlineData("9to1.Cards.RateAmber")]
    [InlineData("9to1.Cards.RateGreen")]
    public async Task RatingActionsCannotWriteBeforeRevealOrFromEditMode(string action)
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanRate);
        Assert.False(ui.IsActionAvailable(action));
        Assert.True(ui.TryGetValue("CanRate", out object? canRate));
        Assert.False(Assert.IsType<bool>(canRate));
        Assert.True(ui.TryGetValue("ReviewHint", out object? hint));
        Assert.Equal(ui.ReviewHint, Assert.IsType<string>(hint));
        Assert.Contains("Reveal Back", ui.ReviewHint);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.DispatchAsync(action, null).AsTask());

        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.Equal("Back", ui.SideLabel);
        Assert.False(ui.CanRate);
        Assert.Contains("Switch to View", ui.ReviewHint);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.DispatchAsync(action, null).AsTask());
        Assert.Equal(0, state.ReviewAttempts);
        Assert.Null(state.PersonalReview);

        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.Equal("Front", ui.SideLabel);
        Assert.False(ui.CanRate);
        Assert.True(ui.Navigate(CardNavigationInput.Flip));
        Assert.True(ui.CanRate);
        Assert.True(ui.IsActionAvailable(action));
        await ui.DispatchAsync(action, null);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.NotNull(state.PersonalReview);
        Assert.Equal(2, state.Canonical.Revision);
    }

    [Fact]
    public async Task ReturningToFrontRetainsReviewEligibilityButChangingCardsDoesNotTransferIt()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Guid first = ui.SelectedCardId!.Value;
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.Equal("Front", ui.SideLabel);
        Assert.True(ui.CanRate);

        await ui.DispatchAsync("9to1.Cards.Next", null);
        Assert.False(ui.CanRate);
        await ui.DispatchAsync("9to1.Cards.Previous", null);
        Assert.Equal(first, ui.SelectedCardId);
        Assert.Equal("Front", ui.SideLabel);
        Assert.True(ui.CanRate);

        Assert.True(ui.TrySetValue("SearchText", "Causation"));
        Assert.False(ui.CanRate);
        Assert.Equal(0, state.ReviewAttempts);
        Assert.Equal(0, state.Commits);
    }

    [Fact]
    public async Task EditModeBlocksRatingAnAnswerThatWasPreviouslyRevealedInView()
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.True(ui.CanRate);

        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);

        Assert.False(ui.CanRate);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ui.DispatchAsync("9to1.Cards.RateGreen", null).AsTask());
        Assert.Equal(0, state.ReviewAttempts);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.Equal("Front", ui.SideLabel);
        Assert.True(ui.CanRate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopeningChangedCardDisablesRatingUntilItsNewAnswerIsRevealed(bool returnToFront)
    {
        SceneState state = Build();
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Guid first = ui.SelectedCardId!.Value;
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        if (returnToFront) await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.True(ui.CanRate);
        state.ChangeAnswer(first, "A revised answer from another editor");

        await ui.DispatchAsync("9to1.Cards.Open", null);

        Assert.Equal(first, ui.SelectedCardId);
        Assert.Equal("Front", ui.SideLabel);
        Assert.False(ui.CanRate);
        Assert.Contains("Reveal Back", ui.ReviewHint);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ui.DispatchAsync("9to1.Cards.RateAmber", null).AsTask());
        Assert.Equal(0, state.ReviewAttempts);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.True(ui.CanRate);
        await ui.DispatchAsync("9to1.Cards.RateAmber", null);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal(CardReviewRating.Amber, state.PersonalReview);
    }

    [Fact]
    public async Task CanonicalReviewActionRejectsContentChangedAfterRevealAndAcceptsRevealedLatestVersion()
    {
        SceneState state = Build(useCanonicalReviews: true);
        CardCuiWorkspace ui = state.Ui!;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Guid first = ui.SelectedCardId!.Value;
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.True(ui.CanRate);
        state.ChangeAnswer(first, "Shared answer changed before rating was submitted");

        // The scene has not reloaded: action-level permission alone still
        // permits a click. The canonical owner must reject its stale revision.
        await ui.DispatchAsync("9to1.Cards.RateGreen", null);

        Assert.Contains("Review not saved", ui.Status);
        Assert.Contains("card has changed", ui.Status);
        Assert.Equal(0, state.ReviewAttempts);
        Assert.Null(state.PersonalReview);
        Assert.Null(state.SavedPrivateReview);
        Assert.Equal(0, state.StudyAttempts);

        await ui.DispatchAsync("9to1.Cards.Open", null);
        Assert.False(ui.CanRate);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        await ui.DispatchAsync("9to1.Cards.RateGreen", null);

        Assert.Contains("Review saved", ui.Status);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal(CardReviewRating.Green, state.PersonalReview);
        Assert.Equal(state.Canonical.Cards[0].Revision,
            state.SavedPrivateReview?.ReviewedCardRevision);
        Assert.Equal(first, state.SavedPrivateReview?.CardId);
        Assert.Equal("alpha", state.SavedPrivateReview?.PrincipalId);
        Assert.Equal(0, state.Commits);
        Assert.Equal(0, state.StudyAttempts);
    }

    [Fact]
    public async Task CheckRatingResultKeepsOriginalOperationAfterNavigationAndSharedContentChange()
    {
        SceneState state = Build(useCanonicalReviews: true);
        CardCuiWorkspace ui = state.Ui!;
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        state.LoseReviewAcknowledgement = true;
        await ui.DispatchAsync("9to1.Cards.Open", null);
        Guid first = ui.SelectedCardId!.Value;
        int reviewedRevision = state.Canonical.Cards[0].Revision;
        await ui.DispatchAsync("9to1.Cards.Flip", null);

        await ui.DispatchAsync("9to1.Cards.RateAmber", null);

        Assert.Contains("Rating pending", ui.Status);
        Assert.True(ui.CanCheckReview);
        Assert.False(ui.CanRate);
        Assert.Equal(1, state.ReviewAttempts);
        state.ChangeAnswer(first, "Changed after the retained rating");
        await ui.DispatchAsync("9to1.Cards.Next", null);
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        CardEntry next = state.Canonical.Cards[1];
        Assert.Equal(next.CardId, ui.SelectedCardId);
        Assert.False(ui.CanRate);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ui.DispatchAsync("9to1.Cards.RateGreen", null).AsTask());

        CardReviewWriteReceipt incompatible = await owner.RateCurrentAsync(state.Canonical.SetId,
            next.CardId, next.Revision, CardReviewRating.Green, CancellationToken.None);
        Assert.False(incompatible.Committed);
        Assert.Equal("ReviewPending", incompatible.Code);
        Assert.Single(state.LookedUpReviewOperations);

        await ui.DispatchAsync("9to1.Cards.CheckReview", null);

        Assert.Contains("Review saved: Amber", ui.Status);
        Assert.False(ui.CanCheckReview);
        Assert.True(ui.CanRate);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal(2, state.LookedUpReviewOperations.Count);
        Assert.Single(state.LookedUpReviewOperations.Distinct());
        Assert.Equal(first, state.SavedPrivateReview?.CardId);
        Assert.Equal(reviewedRevision, state.SavedPrivateReview?.ReviewedCardRevision);
        Assert.Equal(CardReviewRating.Amber, state.PersonalReview);
        Assert.Equal(next.CardId, ui.SelectedCardId);
        Assert.Equal(0, state.StudyAttempts);
    }

    [Fact]
    public async Task CompatibleAdapterRetryReusesOperationAfterAnUnavailableOwnerResult()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        state.PrivateReviewUnavailable = true;

        CardReviewWriteReceipt first = await owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Red, CancellationToken.None);

        Assert.False(first.Committed);
        Assert.Equal("ReviewPending", first.Code);
        Assert.True(owner.HasPendingReview);
        state.PrivateReviewUnavailable = false;

        CardReviewWriteReceipt replay = await owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Red, CancellationToken.None);

        Assert.True(replay.Committed);
        Assert.False(owner.HasPendingReview);
        Assert.Equal(2, state.ReviewAttempts);
        Assert.Single(state.RecordedReviewOperations.Distinct());
        Assert.Single(state.LookedUpReviewOperations.Distinct());
    }

    [Fact]
    public async Task PendingOperationCannotBeReboundToAnotherSignedInLearner()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        state.LoseReviewAcknowledgement = true;
        _ = await owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Green, CancellationToken.None);
        state.Principal = "another-learner";

        CardOperationException error = await Assert.ThrowsAsync<CardOperationException>(() =>
            owner.CheckPendingAsync(CancellationToken.None));

        Assert.Equal(CardFailureCode.InvalidState, error.Code);
        Assert.True(owner.HasPendingReview);
        Assert.Single(state.LookedUpReviewOperations);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal("alpha", state.SavedPrivateReview?.PrincipalId);
        state.Principal = "alpha";
        Assert.True((await owner.CheckPendingAsync(CancellationToken.None)).Committed);
        Assert.False(owner.HasPendingReview);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty-principal")]
    [InlineData("empty-session")]
    [InlineData("throws")]
    [InlineData("cancelled")]
    public async Task FailedInitialAuthenticationLeavesNoIntentForTheNextLearnerToSubmit(string failure)
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        state.ResolveCallerOverride = _ => failure switch
        {
            "missing" => ValueTask.FromResult<CardTrustedCaller?>(null),
            "empty-principal" => ValueTask.FromResult<CardTrustedCaller?>(new("", "verified-host")),
            "empty-session" => ValueTask.FromResult<CardTrustedCaller?>(new("alpha", "")),
            "throws" => ValueTask.FromException<CardTrustedCaller?>(new IOException("Caller resolution failed.")),
            "cancelled" => ValueTask.FromCanceled<CardTrustedCaller?>(new CancellationToken(true)),
            _ => throw new InvalidOperationException("Unknown caller fixture outcome."),
        };
        Func<Task> submit = () => owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Red, CancellationToken.None);

        if (failure == "throws")
            await Assert.ThrowsAsync<IOException>(submit);
        else if (failure == "cancelled")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(submit);
        else
            Assert.Equal(CardFailureCode.InvalidState,
                (await Assert.ThrowsAsync<CardOperationException>(submit)).Code);

        Assert.False(owner.HasPendingReview);
        Assert.Empty(state.LookedUpReviewOperations);
        Assert.Empty(state.RecordedReviewOperations);
        state.ResolveCallerOverride = null;
        state.Principal = "another-learner";

        CardReviewWriteReceipt check = await owner.CheckPendingAsync(CancellationToken.None);

        Assert.False(check.Committed);
        Assert.Equal("ReviewNotPending", check.Code);
        Assert.Null(check.Rating);
        Assert.False(owner.HasPendingReview);
        Assert.Equal(0, state.ReviewAttempts);
        Assert.Empty(state.LookedUpReviewOperations);
        Assert.Null(state.SavedPrivateReview);
        Assert.Null(state.PersonalReview);
    }

    [Fact]
    public async Task IncompatibleIntentFromAnotherLearnerCannotReadThePendingRating()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry first = state.Canonical.Cards[0];
        CardEntry other = state.Canonical.Cards[1];
        state.LoseReviewAcknowledgement = true;
        _ = await owner.RateCurrentAsync(state.Canonical.SetId,
            first.CardId, first.Revision, CardReviewRating.Red, CancellationToken.None);
        Assert.True(owner.HasPendingReview);
        state.Principal = "another-learner";

        CardOperationException error = await Assert.ThrowsAsync<CardOperationException>(() =>
            owner.RateCurrentAsync(state.Canonical.SetId,
                other.CardId, other.Revision, CardReviewRating.Green, CancellationToken.None));

        Assert.Equal(CardFailureCode.InvalidState, error.Code);
        Assert.True(owner.HasPendingReview);
        Assert.Single(state.LookedUpReviewOperations);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal("alpha", state.SavedPrivateReview?.PrincipalId);
        Assert.Equal(CardReviewRating.Red, state.SavedPrivateReview?.Rating);
        state.Principal = "alpha";
        Assert.True((await owner.CheckPendingAsync(CancellationToken.None)).Committed);
        Assert.False(owner.HasPendingReview);
        Assert.Equal(1, state.ReviewAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LearnerChangeDuringOwnerAwaitCannotPublishOrReleaseOriginalRating(bool loseAcknowledgement)
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.PrivateWriteEntered = entered;
        state.ReleasePrivateWrite = release;
        state.LoseReviewAcknowledgement = loseAcknowledgement;
        Task<CardReviewWriteReceipt> submission = owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Red, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        state.Principal = "another-learner";
        release.SetResult(true);

        CardOperationException error = await Assert.ThrowsAsync<CardOperationException>(() =>
            submission.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(CardFailureCode.InvalidState, error.Code);
        Assert.True(owner.HasPendingReview);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Single(state.LookedUpReviewOperations);
        Assert.Equal("alpha", state.SavedPrivateReview?.PrincipalId);
        Assert.Equal(CardReviewRating.Red, state.SavedPrivateReview?.Rating);
        await Assert.ThrowsAsync<CardOperationException>(() => owner.CheckPendingAsync(CancellationToken.None));
        Assert.Single(state.LookedUpReviewOperations);

        state.Principal = "alpha";
        CardReviewWriteReceipt recovered = await owner.CheckPendingAsync(CancellationToken.None);

        Assert.True(recovered.Committed);
        Assert.Equal(CardReviewRating.Red, recovered.Rating);
        Assert.False(owner.HasPendingReview);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal(2, state.LookedUpReviewOperations.Count);
        Assert.Single(state.LookedUpReviewOperations.Distinct());
    }

    [Fact]
    public async Task ConcurrentDuplicateAdapterCallsKeepTheSameCapturedOperation()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.PrivateWriteEntered = entered;
        state.ReleasePrivateWrite = release;
        Task<CardReviewWriteReceipt> first = owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Amber, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<CardReviewWriteReceipt> duplicate = owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Amber, CancellationToken.None);
        release.SetResult(true);

        CardReviewWriteReceipt[] results = await Task.WhenAll(first, duplicate)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.True(result.Committed));
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Equal(2, state.LookedUpReviewOperations.Count);
        Assert.Single(state.LookedUpReviewOperations.Distinct());
        Assert.False(owner.HasPendingReview);
    }

    [Fact]
    public async Task CancellationAfterCommitRetainsOperationForChecking()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        state.CancelAfterReviewCommit = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            owner.RateCurrentAsync(state.Canonical.SetId,
                card.CardId, card.Revision, CardReviewRating.Red, CancellationToken.None));

        Assert.True(owner.HasPendingReview);
        CardReviewWriteReceipt result = await owner.CheckPendingAsync(CancellationToken.None);
        Assert.True(result.Committed);
        Assert.False(owner.HasPendingReview);
        Assert.Equal(1, state.ReviewAttempts);
        Assert.Single(state.LookedUpReviewOperations.Distinct());
    }

    [Fact]
    public async Task ADefiniteOwnerDenialDoesNotLeaveAnUncertainPendingRating()
    {
        SceneState state = Build(useCanonicalReviews: true);
        ICardCuiReviewOwner owner = state.ReviewOwner!;
        CardEntry card = state.Canonical.Cards[0];
        state.CanWriteReview = false;

        CardReviewWriteReceipt denied = await owner.RateCurrentAsync(state.Canonical.SetId,
            card.CardId, card.Revision, CardReviewRating.Green, CancellationToken.None);

        Assert.False(denied.Committed);
        Assert.Equal("HomePermissionDenied", denied.Code);
        Assert.False(owner.HasPendingReview);
        Assert.Null(state.SavedPrivateReview);
        Assert.Equal("ReviewNotPending", (await owner.CheckPendingAsync(CancellationToken.None)).Code);
    }

    private sealed class SceneState(CardSet original) :
        ICardCuiSetSource, ICardCuiRichEditor, ICardCuiReviewOwner,
        ICardCuiPreferencesOwner, ICardCuiCardCreator, ICardCuiDeleteReviewer, ICardCanonicalMutationStore,
        ICardTrustedCallerSource, ICardMutationAdmission,
        ICardPrivateReviewOwner, ICardStudyTopicAuthority, ICardStudyEvidenceOwner
    {
        private readonly Dictionary<(string PrincipalId, string OperationId), CardPrivateReviewReceipt> _reviews = [];
        public CardCuiWorkspace? Ui { get; set; }
        public ICardCuiReviewOwner? ReviewOwner { get; set; }
        public string Principal { get; set; } = "alpha";
        public Func<CancellationToken, ValueTask<CardTrustedCaller?>>? ResolveCallerOverride { get; set; }
        public CardSet Original { get; } = original;
        public CardSet Canonical { get; private set; } = original;
        public int Commits { get; private set; }
        public int ReviewAttempts { get; private set; }
        public int StudyAttempts { get; private set; }
        public bool CanApprove { get; set; } = true;
        public bool CanWriteReview { get; set; } = true;
        public bool CanWritePreferences { get; set; } = true;
        public bool CancelCreation { get; set; }
        public bool CanApproveDeletion { get; set; } = true;
        public bool LoseReviewAcknowledgement { get; set; }
        public bool CancelAfterReviewCommit { get; set; }
        public bool PrivateReviewUnavailable { get; set; }
        public TaskCompletionSource<bool>? PrivateWriteEntered { get; set; }
        public TaskCompletionSource<bool>? ReleasePrivateWrite { get; set; }
        public List<string> LookedUpReviewOperations { get; } = [];
        public List<string> RecordedReviewOperations { get; } = [];
        public CardViewPreferences? SavedPreferences { get; private set; }
        public CardReviewRating? PersonalReview { get; private set; }
        public CardReviewRecord? SavedPrivateReview { get; private set; }

        public void ChangeAnswer(Guid cardId, string text)
        {
            CardEntry card = Canonical.Cards.Single(item => item.CardId == cardId);
            Canonical = CardSetOperations.BulkEditSides(Canonical,
                [new(cardId, card.Revision, Back: Side(text))],
                Canonical.Revision, CardInteractionMode.Edit);
        }

        public Task<CardSet?> OpenCurrentAsync(CancellationToken token) =>
            Task.FromResult<CardSet?>(Canonical);

        public Task<CardSide?> EditAsync(Guid setId, Guid cardId, bool front,
            CardSide current, CancellationToken token) =>
            Task.FromResult<CardSide?>(Side("Edited by canonical engine"));

        public Task<CardDraft?> CreateAsync(Guid setId, CancellationToken token) =>
            Task.FromResult<CardDraft?>(CancelCreation ? null
                : new CardDraft(Side("New question"), Side("New answer")));

        public Task<bool> ApproveAsync(CardDeletePreview preview, CancellationToken token)
        {
            Assert.Equal(1, preview.Count);
            Assert.Equal(Canonical.Revision, preview.ExpectedSetRevision);
            return Task.FromResult(CanApproveDeletion);
        }

        public Task<CardReviewWriteReceipt> RateCurrentAsync(Guid setId, Guid cardId,
            int expectedCardRevision, CardReviewRating rating, CancellationToken token)
        {
            ReviewAttempts++;
            if (!CanWriteReview)
                return Task.FromResult(new CardReviewWriteReceipt(false, "HomePermissionDenied"));
            if (Canonical.SetId != setId
                || Canonical.Cards.Single(card => card.CardId == cardId).Revision != expectedCardRevision)
                return Task.FromResult(new CardReviewWriteReceipt(false, "ReviewedCardChanged"));
            PersonalReview = rating;
            return Task.FromResult(new CardReviewWriteReceipt(true, "Committed"));
        }

        public Task<CardPrivateReviewReceipt?> FindReceiptAsync(CardTrustedCaller caller,
            CardReviewRequest request, string fingerprint, CancellationToken token)
        {
            LookedUpReviewOperations.Add(request.OperationId);
            if (!_reviews.TryGetValue((caller.PrincipalId, request.OperationId), out CardPrivateReviewReceipt? receipt))
                return Task.FromResult<CardPrivateReviewReceipt?>(null);
            if (receipt.RequestFingerprint != fingerprint)
                throw new CardOperationException(CardFailureCode.InvalidState, "Fixture operation conflict.");
            return Task.FromResult<CardPrivateReviewReceipt?>(receipt);
        }

        public async Task<CardPrivateReviewReceipt> RecordAsync(CardTrustedCaller caller,
            CardReviewRequest request, string fingerprint, CardReviewRecord proposed,
            long observedSetRevision, CancellationToken token)
        {
            ReviewAttempts++;
            RecordedReviewOperations.Add(request.OperationId);
            if (ReleasePrivateWrite is { } release)
            {
                PrivateWriteEntered?.TrySetResult(true);
                await release.Task;
            }
            if (PrivateReviewUnavailable)
                return new(CardPrivateReviewStatus.Unavailable,
                    caller.PrincipalId, request.SetId, request.CardId, request.OperationId,
                    fingerprint, null, "OwnerUnavailable");
            if (!CanWriteReview || Canonical.Revision != observedSetRevision)
                return new(CardPrivateReviewStatus.Denied,
                    caller.PrincipalId, request.SetId, request.CardId, request.OperationId,
                    fingerprint, null, "HomePermissionDenied");
            Assert.Equal(request.ExpectedCardRevision, proposed.ReviewedCardRevision);
            Assert.Equal(request.ExpectedCardRevision,
                Canonical.Cards.Single(card => card.CardId == request.CardId && !card.IsDeleted).Revision);
            var receipt = new CardPrivateReviewReceipt(CardPrivateReviewStatus.Committed,
                caller.PrincipalId, request.SetId, request.CardId, request.OperationId,
                fingerprint, proposed.ReviewedAt, "Committed", proposed);
            _reviews.Add((caller.PrincipalId, request.OperationId), receipt);
            SavedPrivateReview = proposed;
            PersonalReview = proposed.Rating;
            if (LoseReviewAcknowledgement)
                throw new IOException("The fixture retained the review but its acknowledgement was lost.");
            if (CancelAfterReviewCommit)
                throw new OperationCanceledException("The fixture committed before cancellation was observed.");
            return receipt;
        }

        public Task<CardStudyLinkDecision> CheckLinkAsync(CardTrustedCaller caller,
            CardReviewRecord review, CancellationToken token) =>
            Task.FromResult(new CardStudyLinkDecision(CardStudyLinkStatus.Unlinked, null, "TopicNotLinked"));

        public Task<CardStudyDeliveryReceipt> DeliverAsync(CardTrustedCaller caller,
            CardReviewRecord saved, CardPrivateReviewReceipt receipt, string canonicalTopicId,
            CancellationToken token)
        {
            StudyAttempts++;
            throw new InvalidOperationException("An unlinked fixture must never emit Study evidence.");
        }

        public Task<CardViewPreferences?> ReadCurrentAsync(Guid setId, CancellationToken token) =>
            Task.FromResult(SavedPreferences);

        public Task<CardPreferencesWriteReceipt> SaveCurrentAsync(Guid setId,
            CardViewPreferences preferences, CancellationToken token)
        {
            if (!CanWritePreferences)
                return Task.FromResult(new CardPreferencesWriteReceipt(false, "HomePermissionDenied"));
            SavedPreferences = preferences;
            return Task.FromResult(new CardPreferencesWriteReceipt(true, "Committed"));
        }

        public ValueTask<CardTrustedCaller?> ResolveAsync(CancellationToken token) =>
            ResolveCallerOverride is { } resolve ? resolve(token)
                : ValueTask.FromResult<CardTrustedCaller?>(new(Principal, "verified-host"));

        public Task<CardSet?> ReadForPrincipalAsync(CardTrustedCaller caller, Guid setId,
            CancellationToken token) =>
            Task.FromResult<CardSet?>(Canonical.SetId == setId ? Canonical : null);

        public Task<CardCommitReceipt?> FindReceiptAsync(CardTrustedCaller caller, Guid setId,
            string operationId, string fingerprint, CancellationToken token) =>
            Task.FromResult<CardCommitReceipt?>(null);

        public ValueTask<CardAdmissionDecision> CheckAsync(CardTrustedCaller caller,
            CardMutation request, CardSet current, CancellationToken token) =>
            ValueTask.FromResult(new CardAdmissionDecision(CanApprove,
                CanApprove ? "Allowed" : "HomePermissionDenied"));

        public async Task<CardCommitReceipt> CommitAsync(CardTrustedCaller caller,
            CardMutation request, string fingerprint, CardSet successor,
            Func<CancellationToken, ValueTask<CardAdmissionDecision>> recheckAdmission,
            CancellationToken token)
        {
            if (!(await recheckAdmission(token)).Allowed)
                return new(CardCommitStatus.AdmissionRevoked, request.SetId,
                    request.OperationId, null, "HomePermissionDenied");
            if (Canonical.Revision != request.ExpectedSetRevision)
                return new(CardCommitStatus.RevisionConflict, request.SetId,
                    request.OperationId, Canonical.Revision, "RevisionConflict");
            Canonical = successor;
            Commits++;
            return new(CardCommitStatus.Committed, request.SetId,
                request.OperationId, successor.Revision, "Committed");
        }
    }
}
