using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.Tests;

public sealed class CardJsonIntegrityTests
{
    private static CardSet Example()
    {
        var set = CardSetOperations.Create("fixture:owner", "Revision");
        var side = new CardSide
        {
            Document = JsonDocument.Parse("""{"nodes":[{"text":"Original"}]}""").RootElement.Clone(),
            DocumentFormat = "9to1.shared-productivity/1",
            SearchText = "Original",
        };
        return CardSetOperations.AddCards(set, [(side, side)], set.Revision, CardInteractionMode.Edit);
    }

    [Theory]
    [InlineData("\"SchemaVersion\":1", "\"SchemaVersion\":999,\"SchemaVersion\":1")]
    [InlineData("\"SchemaVersion\":1", "\"SchemaVersion\":1,\"Schema\\u0056ersion\":1")]
    [InlineData("\"OwnerScope\":\"fixture:owner\"", "\"OwnerScope\":\"other\",\"OwnerScope\":\"fixture:owner\"")]
    [InlineData("\"Revision\":1", "\"Revision\":99,\"Revision\":1")]
    [InlineData("\"text\":\"Original\"", "\"text\":\"Substituted\",\"text\":\"Original\"")]
    [InlineData("\"text\":\"Original\"", "\"text\":\"Original\",\"te\\u0078t\":\"Original\"")]
    [InlineData("\"Title\":\"Revision\"", "\"Title\":\"Revision\",\"Future\":{\"x\":1,\"x\":2}")]
    public void Ambiguous_members_are_rejected_before_a_deck_is_admitted(string original, string replacement)
    {
        string json = CardSetOperations.ExportJson(Example());
        Assert.Contains(original, json);
        string ambiguous = json.Replace(original, replacement, StringComparison.Ordinal);
        Assert.NotEqual(json, ambiguous);
        var error = Assert.Throws<CardOperationException>(() => CardSetOperations.ImportJson(ambiguous));
        Assert.Equal(CardFailureCode.InvalidContent, error.Code);
    }

    [Fact]
    public void Repeated_names_in_separate_objects_and_unknown_metadata_roundtrip()
    {
        var source = Example();
        string json = CardSetOperations.ExportJson(source).Replace(
            "\"Title\":\"Revision\"",
            "\"Title\":\"Revision\",\"Future\":{\"a\":{\"x\":1},\"b\":{\"x\":2}}",
            StringComparison.Ordinal);
        var loaded = CardSetOperations.ImportJson(json);
        Assert.Equal(source.SetId, loaded.SetId);
        Assert.Equal(source.Cards[0].CardId, loaded.Cards[0].CardId);
        Assert.True(JsonElement.DeepEquals(source.Cards[0].Front.Document, loaded.Cards[0].Front.Document));
        Assert.True(JsonElement.DeepEquals(source.Cards[0].Back.Document, loaded.Cards[0].Back.Document));
        var reopened = CardSetOperations.ImportJson(CardSetOperations.ExportJson(loaded));
        Assert.True(JsonElement.DeepEquals(loaded.Extensions!["Future"], reopened.Extensions!["Future"]));
    }

    [Fact]
    public void Export_rejects_extension_collision_instead_of_publishing_ambiguous_identity()
    {
        var set = Example() with
        {
            Extensions = new Dictionary<string, JsonElement>
            {
                ["OwnerScope"] = JsonSerializer.SerializeToElement("other"),
            },
        };
        var error = Assert.Throws<CardOperationException>(() => CardSetOperations.ExportJson(set));
        Assert.Equal(CardFailureCode.InvalidContent, error.Code);
    }

    [Fact]
    public void Export_rejects_ambiguous_nested_document_without_modifying_source()
    {
        var set = Example();
        var original = set.Cards[0];
        var document = JsonDocument.Parse("""{"nodes":[{"text":"One","text":"Two"}]}""").RootElement.Clone();
        var changed = set with { Cards = [original with { Front = original.Front with { Document = document } }] };
        var error = Assert.Throws<CardOperationException>(() => CardSetOperations.ExportJson(changed));
        Assert.Equal(CardFailureCode.InvalidContent, error.Code);
        Assert.Equal("""{"nodes":[{"text":"One","text":"Two"}]}""", changed.Cards[0].Front.Document.GetRawText());
        Assert.Equal("Original", original.Front.Document.GetProperty("nodes")[0].GetProperty("text").GetString());
    }
}
