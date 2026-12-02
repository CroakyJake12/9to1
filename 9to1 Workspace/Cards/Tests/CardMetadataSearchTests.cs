using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.Tests;

public sealed class CardMetadataSearchTests
{
    private static CardSide Side(string text) => new()
    {
        DocumentFormat = "9to1.shared-productivity/1",
        Document = JsonSerializer.SerializeToElement(new { text }),
        SearchText = text,
    };

    private static CardSet Sample()
    {
        CardSet set = CardSetOperations.Create("test:owner", "Disposable deck");
        set = CardSetOperations.AddCards(set,
            [(Side("front text"), Side("back text")), (Side("other"), Side("answer")),
             (Side("deleted"), Side("hidden"))], set.Revision, CardInteractionMode.Edit);
        set = CardSetOperations.AssignGrouping(set, set.Cards[0].CardId,
            "Biology", "Cell structure", new Dictionary<string, string> { ["exam"] = "Paper Two" },
            set.Revision, CardInteractionMode.Edit);
        set = CardSetOperations.AssignGrouping(set, set.Cards[2].CardId,
            "Biology", "Cell structure", new Dictionary<string, string> { ["exam"] = "Paper Two" },
            set.Revision, CardInteractionMode.Edit);
        return CardSetOperations.SoftDelete(set,
            CardSetOperations.PreviewDelete(set, [set.Cards[2].CardId]), CardInteractionMode.Edit);
    }

    [Theory]
    [InlineData("BIOLOGY")]
    [InlineData("  cell STRUCTURE  ")]
    [InlineData("paper two")]
    [InlineData("front text")]
    [InlineData("back text")]
    public void AllSearchSurfacesUseSameVisibleMetadataAndText(string query)
    {
        CardSet set = Sample();
        Guid expected = set.Cards[0].CardId;
        Assert.Equal(expected, Assert.Single(CardSetOperations.Search(set, query)).CardId);
        Assert.Equal(expected, Assert.Single(CardSetOperations.GetPage(set, 0, 1, query).Cards).CardId);
        var navigation = new CardNavigationSession();
        navigation.Load(set);
        navigation.SetSearch(query);
        Assert.Equal(expected, navigation.Current?.CardId);
        Assert.Equal(1, navigation.Count);
        Assert.False(navigation.HasRevealedCurrentBack);
        Assert.Equal(CardInteractionMode.View, navigation.Mode);
        Assert.Equal(5, set.Revision);
    }

    [Fact]
    public void SearchDoesNotInspectUnknownMetadataOrDeletedRowsAndRetainsExplicitScope()
    {
        CardSet set = Sample();
        CardEntry first = set.Cards[0] with
        {
            Extensions = new() { ["private"] = JsonSerializer.SerializeToElement("secret-token") }
        };
        set = set with { Cards = [first, set.Cards[1], set.Cards[2]] };
        Assert.Empty(CardSetOperations.Search(set, "secret-token"));
        Assert.Empty(CardSetOperations.Search(set, "deleted"));
        Assert.Empty(CardSetOperations.GetPage(set, 0, 2, "paper two", subjectId: "Other").Cards);
        Assert.Empty(CardSetOperations.GetPage(set, 0, 2, "paper two", topicId: "Other").Cards);
        Assert.Equal(2, CardSetOperations.Search(set, " ").Count);
    }
}
