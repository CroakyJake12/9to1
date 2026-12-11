using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.Tests;

public sealed class CardRecoveryQueriesTests
{
    private static CardSide Side(string name) => new()
    {
        DocumentFormat = "9to1.shared-productivity/1",
        Document = JsonDocument.Parse("""{"nodes":[{"kind":"text","weight":"bold"}]}""").RootElement.Clone(),
        SearchText = name,
    };

    private static CardSet WithDeletedCards(int count)
    {
        CardSet empty = CardSetOperations.Create("personal:owner", "Recovery");
        CardSet set = CardSetOperations.AddCards(empty,
            Enumerable.Range(0, count).Select(i => (Side($"Question {i}"), Side($"Answer {i}"))),
            empty.Revision, CardInteractionMode.Edit);
        CardDeletePreview preview = CardSetOperations.PreviewDelete(set,
            set.Cards.Where((_, i) => i % 2 == 0).Select(card => card.CardId));
        return CardSetOperations.SoftDelete(set, preview, CardInteractionMode.Edit);
    }

    [Fact]
    public void RecoveryWindowListsOnlyDeletedCardsWithOriginalMembershipPositions()
    {
        CardSet set = WithDeletedCards(7);
        CardRecoveryPage page = CardRecoveryQueries.GetPage(set, 0, 2);
        Assert.Equal(set.SetId, page.SetId);
        Assert.Equal(set.Revision, page.SetRevision);
        Assert.Equal(new[] { 0, 2 }, page.Items.Select(item => item.OriginalMembershipPosition));
        Assert.Equal(set.Cards[0].CardId, page.Items[0].CardId);
        Assert.Equal(set.Cards[2].CardId, page.Items[1].CardId);
        Assert.Equal("Question 0", page.Items[0].FrontPreview);
        Assert.True(page.HasMore);
        Assert.All(page.Items, item => Assert.True(set.Cards.Single(c => c.CardId == item.CardId).IsDeleted));
    }

    [Fact]
    public void SuccessiveBoundedPagesDoNotDuplicateOrSkipTombstones()
    {
        CardSet set = WithDeletedCards(12);
        var found = new List<Guid>();
        int offset = 0;
        while (true)
        {
            CardRecoveryPage page = CardRecoveryQueries.GetPage(set, offset, 2, set.Revision);
            found.AddRange(page.Items.Select(item => item.CardId));
            if (!page.HasMore) break;
            offset += page.Items.Count;
        }
        Assert.Equal(6, found.Count);
        Assert.Equal(found.Count, found.Distinct().Count());
        Assert.Equal(set.Cards.Where(card => card.IsDeleted).Select(card => card.CardId), found);
    }

    [Fact]
    public void RestorationPreservesSameCardIdentityAndRichContent()
    {
        CardSet set = WithDeletedCards(3);
        CardRecoveryItem item = CardRecoveryQueries.GetPage(set, 0, 10).Items[0];
        CardEntry original = set.Cards.Single(card => card.CardId == item.CardId);

        CardSet restored = CardSetOperations.Restore(set, item.CardId,
            set.Revision, CardInteractionMode.Edit);

        CardEntry result = restored.Cards.Single(card => card.CardId == item.CardId);
        Assert.False(result.IsDeleted);
        Assert.Equal(original.CardId, result.CardId);
        Assert.True(JsonElement.DeepEquals(original.Front.Document, result.Front.Document));
        Assert.True(JsonElement.DeepEquals(original.Back.Document, result.Back.Document));
        Assert.DoesNotContain(CardRecoveryQueries.GetPage(restored, 0, 10).Items,
            entry => entry.CardId == item.CardId);
        Assert.Equal(set.Revision + 1, restored.Revision);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public void InvalidRecoveryPagesAreRejected(int offset, int size)
    {
        CardSet set = WithDeletedCards(3);
        CardOperationException error = Assert.Throws<CardOperationException>(() =>
            CardRecoveryQueries.GetPage(set, offset, size));
        Assert.Equal(CardFailureCode.InvalidPage, error.Code);
    }

    [Fact]
    public void OldRecoveryPageRevisionCannotBeUsedAgainstNewDeck()
    {
        CardSet set = WithDeletedCards(3);
        CardRecoveryPage page = CardRecoveryQueries.GetPage(set, 0, 1);
        CardSet newer = CardSetOperations.RenameSet(set, "Changed",
            set.Revision, CardInteractionMode.Edit);
        CardOperationException error = Assert.Throws<CardOperationException>(() =>
            CardRecoveryQueries.GetPage(newer, 0, 1, page.SetRevision));
        Assert.Equal(CardFailureCode.RevisionConflict, error.Code);
    }

    [Fact]
    public void SearchQueryFiltersCaseInsensitivelyOnFrontAndBack()
    {
        CardSet set = WithDeletedCards(7);
        // WithDeletedCards deletes even-indexed cards (0, 2, 4, 6)
        // Front.SearchText = "Question 0", "Question 2", "Question 4", "Question 6"
        // Back.SearchText = "Answer 0", "Answer 2", "Answer 4", "Answer 6"
        // Search for "question 2" (lowercase) should match "Question 2" on front
        CardRecoveryPage page = CardRecoveryQueries.GetPage(set, 0, 10, "question 2");
        Assert.Single(page.Items);
        Assert.Equal(2, page.Items[0].OriginalMembershipPosition);
        Assert.Equal("Question 2", page.Items[0].FrontPreview);

        // Search for "ANSWER 4" (uppercase) should match "Answer 4" on back
        page = CardRecoveryQueries.GetPage(set, 0, 10, "ANSWER 4");
        Assert.Single(page.Items);
        Assert.Equal(4, page.Items[0].OriginalMembershipPosition);
        Assert.Equal("Answer 4", page.Items[0].BackPreview);
    }

    [Fact]
    public void SearchQueryPreservesOriginalMembershipPosition()
    {
        CardSet set = WithDeletedCards(7);
        // Search for "question" should match all deleted cards (0, 2, 4, 6)
        CardRecoveryPage page = CardRecoveryQueries.GetPage(set, 0, 10, "question");
        Assert.Equal(4, page.Items.Count);
        Assert.Equal(new[] { 0, 2, 4, 6 }, page.Items.Select(item => item.OriginalMembershipPosition));
    }

    [Fact]
    public void SearchQueryBoundedPaginationWithHasMore()
    {
        CardSet set = WithDeletedCards(7);
        // Search for "question" matches 4 cards (0, 2, 4, 6)
        // Request limit=2, should get first 2 with HasMore=true
        CardRecoveryPage page = CardRecoveryQueries.GetPage(set, 0, 2, "question");
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.HasMore);
        Assert.Equal(new[] { 0, 2 }, page.Items.Select(item => item.OriginalMembershipPosition));

        // Request next page
        page = CardRecoveryQueries.GetPage(set, 2, 2, "question");
        Assert.Equal(2, page.Items.Count);
        Assert.False(page.HasMore);
        Assert.Equal(new[] { 4, 6 }, page.Items.Select(item => item.OriginalMembershipPosition));
    }

    [Fact]
    public void NullOrWhitespaceSearchQueryReturnsAllDeletedTombstones()
    {
        CardSet set = WithDeletedCards(7);
        // Null searchQuery should return all deleted cards
        CardRecoveryPage nullPage = CardRecoveryQueries.GetPage(set, 0, 10, null);
        Assert.Equal(4, nullPage.Items.Count);

        // Whitespace searchQuery should also return all deleted cards
        CardRecoveryPage whitespacePage = CardRecoveryQueries.GetPage(set, 0, 10, "   ");
        Assert.Equal(4, whitespacePage.Items.Count);

        // Should match the original overload behavior
        CardRecoveryPage originalPage = CardRecoveryQueries.GetPage(set, 0, 10);
        Assert.Equal(originalPage.Items.Select(i => i.CardId), nullPage.Items.Select(i => i.CardId));
    }

    [Fact]
    public void SearchQueryRevisionConflictThrows()
    {
        CardSet set = WithDeletedCards(3);
        CardSet newer = CardSetOperations.RenameSet(set, "Changed",
            set.Revision, CardInteractionMode.Edit);
        CardOperationException error = Assert.Throws<CardOperationException>(() =>
            CardRecoveryQueries.GetPage(newer, 0, 10, "question", set.Revision));
        Assert.Equal(CardFailureCode.RevisionConflict, error.Code);
    }
}
