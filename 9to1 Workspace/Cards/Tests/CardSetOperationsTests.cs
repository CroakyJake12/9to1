using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.Tests;

public sealed class CardSetOperationsTests
{
    private static CardSide Side(string value, string? search = null) => new()
    {
        DocumentFormat = "9to1.shared-productivity/1",
        Document = JsonDocument.Parse(value).RootElement.Clone(),
        SearchText = search ?? string.Empty,
    };

    private static CardSet NewSet() => CardSetOperations.Create("personal:owner-01", "Biology");

    private static CardSet WithTwoCards()
    {
        CardSet empty = NewSet();
        return CardSetOperations.AddCards(empty,
            [(Side("""{"blocks":[{"type":"text","value":"Cell"}]}""", "Cell"),
              Side("""{"blocks":[{"type":"text","value":"Basic unit"}]}""", "Basic unit")),
             (Side("""{"blocks":[{"type":"text","value":"Mitosis"}]}""", "Mitosis"),
              Side("""{"blocks":[{"type":"text","value":"Division"}]}""", "Division"))],
            empty.Revision, CardInteractionMode.Edit);
    }

    [Fact]
    public void BulkCreateKeepsStableDistinctIdsAndOrderedMembership()
    {
        CardSet set = WithTwoCards();
        Assert.Equal(2, set.Cards.Count);
        Assert.All(set.Cards, card => Assert.NotEqual(Guid.Empty, card.CardId));
        Assert.NotEqual(set.Cards[0].CardId, set.Cards[1].CardId);
        Assert.Equal(2, set.Revision);
        Assert.Equal("Cell", set.Cards[0].Front.SearchText);
    }

    [Fact]
    public void RichStructuredGraphAndInkSurviveExportImport()
    {
        CardSet start = NewSet();
        CardSide front = Side("""
            {"nodes":[{"kind":"text","runs":[{"bold":true,"value":"Cell"}]},
                      {"kind":"graph","axes":["x","y"],"points":[[1,2],[3,4]]},
                      {"kind":"ink","strokes":[{"points":[[0,1],[2,3]],"colour":"#ABCDEF"}]}],
             "unrecognisedEngineBlock":{"retain":true}}
            """, "Cell");
        CardSide back = Side("""{"nodes":[{"kind":"image","assetId":"asset-01"}]}""", "Illustration");
        CardSet set = CardSetOperations.AddCards(start, [(front, back)], start.Revision, CardInteractionMode.Edit);

        string json = CardSetOperations.ExportJson(set);
        CardSet reopened = CardSetOperations.ImportJson(json);
        Assert.Equal(set.SetId, reopened.SetId);
        Assert.Equal(set.ArtifactId, reopened.ArtifactId);
        Assert.Equal(set.Cards[0].CardId, reopened.Cards[0].CardId);
        Assert.True(JsonElement.DeepEquals(front.Document, reopened.Cards[0].Front.Document));
        Assert.Equal("asset-01", reopened.Cards[0].Back.Document.GetProperty("nodes")[0].GetProperty("assetId").GetString());
    }

    [Fact]
    public void ViewModeCannotMutateButCanPreparePersonalReview()
    {
        CardSet set = WithTwoCards();
        Guid id = set.Cards[0].CardId;
        CardOperationException failure = Assert.Throws<CardOperationException>(
            () => CardSetOperations.EditSide(set, id, true, Side("""{"blocks":[]}"""),
                set.Revision, CardInteractionMode.View));
        Assert.Equal(CardFailureCode.ViewIsReadOnly, failure.Code);
        CardReviewRecord learnerA = CardSetOperations.PreparePersonalReview(
            set, id, "student-A", CardReviewRating.Red, DateTimeOffset.Parse("2026-10-08T12:00:00+00:00"));
        CardReviewRecord learnerB = CardSetOperations.PreparePersonalReview(
            set, id, "student-B", CardReviewRating.Green, DateTimeOffset.Parse("2026-10-08T12:01:00+00:00"));
        Assert.Equal(set.Cards[0].CardId, learnerA.CardId);
        Assert.Equal(set.Cards[0].Revision, learnerA.ReviewedCardRevision);
        Assert.NotEqual(learnerA.PrincipalId, learnerB.PrincipalId);
        Assert.NotEqual(learnerA.Rating, learnerB.Rating);
        Assert.DoesNotContain("student-A", CardSetOperations.ExportJson(set));
    }

    [Fact]
    public void ReviewKeepsExactCardRevisionThroughSerializationAfterSetMetadataChanges()
    {
        CardSet original = WithTwoCards();
        CardSet renamed = CardSetOperations.RenameSet(original, "Renamed Biology",
            original.Revision, CardInteractionMode.Edit);
        CardEntry card = renamed.Cards[0];
        CardReviewRecord review = CardSetOperations.PreparePersonalReview(renamed,
            card.CardId, "learner", CardReviewRating.Amber, DateTimeOffset.UtcNow);

        CardReviewRecord? reopened = JsonSerializer.Deserialize<CardReviewRecord>(
            JsonSerializer.Serialize(review));

        Assert.NotEqual(renamed.Revision, card.Revision);
        Assert.Equal(card.Revision, review.ReviewedCardRevision);
        Assert.Equal(review, reopened);
    }

    [Fact]
    public void LegacyReviewWithoutRecordedRevisionRemainsUnknown()
    {
        string legacyJson = JsonSerializer.Serialize(new
        {
            PrincipalId = "learner",
            CardId = Guid.NewGuid(),
            SetId = Guid.NewGuid(),
            TopicId = "original-topic",
            Rating = CardReviewRating.Green,
            EvidenceType = "CardsReview",
            ReviewedAt = DateTimeOffset.UtcNow,
        });

        CardReviewRecord? legacy = JsonSerializer.Deserialize<CardReviewRecord>(legacyJson);

        Assert.NotNull(legacy);
        Assert.Null(legacy.ReviewedCardRevision);
        Assert.Equal("original-topic", legacy.TopicId);
        Assert.Null(JsonSerializer.Deserialize<CardReviewRecord>(
            JsonSerializer.Serialize(legacy))!.ReviewedCardRevision);
    }

    [Fact]
    public void RevisionConflictsRefuseStaleUpdatesWithoutChangingInput()
    {
        CardSet set = WithTwoCards();
        Guid id = set.Cards[0].CardId;
        CardOperationException failure = Assert.Throws<CardOperationException>(
            () => CardSetOperations.EditSide(set, id, true, Side("""{"blocks":[]}"""),
                set.Revision - 1, CardInteractionMode.Edit));
        Assert.Equal(CardFailureCode.RevisionConflict, failure.Code);
        Assert.Equal(2, set.Revision);
        Assert.Equal("Cell", set.Cards[0].Front.SearchText);
    }

    [Fact]
    public void DeletionPreviewRequiresCurrentRevisionAndSupportsRestore()
    {
        CardSet set = WithTwoCards();
        Guid id = set.Cards[0].CardId;
        CardDeletePreview preview = CardSetOperations.PreviewDelete(set, [id]);
        Assert.Equal(1, preview.Count);
        CardSet updated = CardSetOperations.SoftDelete(set, preview, CardInteractionMode.Edit);
        Assert.Single(CardSetOperations.Search(updated, ""));
        Assert.Equal(id, updated.Cards[0].CardId);
        Assert.Throws<CardOperationException>(() =>
            CardSetOperations.SoftDelete(updated, preview, CardInteractionMode.Edit));
        CardSet restored = CardSetOperations.Restore(updated, id, updated.Revision, CardInteractionMode.Edit);
        Assert.Equal(2, CardSetOperations.Search(restored, "").Count);
        Assert.Equal(id, restored.Cards[0].CardId);
    }

    [Fact]
    public void GroupingNeverDuplicatesCardsOrChangesIdentity()
    {
        CardSet set = WithTwoCards();
        Guid id = set.Cards[0].CardId;
        set = CardSetOperations.AssignGrouping(set, id, "Science", "Cells",
            new Dictionary<string, string> { ["exam"] = "Paper 1" }, set.Revision, CardInteractionMode.Edit);
        var topic = CardSetOperations.Group(set, CardGroupingKind.Topic);
        var custom = CardSetOperations.Group(set, CardGroupingKind.Custom, "exam");
        Assert.Equal(2, topic.Sum(group => group.Value.Count));
        Assert.Equal(2, custom.Sum(group => group.Value.Count));
        Assert.Equal(id, topic["Cells"].Single().CardId);
        Assert.Equal(id, custom["Paper 1"].Single().CardId);
    }

    [Fact]
    public void BulkValidationIsAllOrNothingAndDuplicateCreatesNewIdentity()
    {
        CardSet set = WithTwoCards();
        Guid original = set.Cards[0].CardId;
        CardSide badSide = Side("""{"nodes":[]}""") with { DocumentFormat = "" };
        Assert.Throws<CardOperationException>(() =>
            CardSetOperations.AddCards(set, [(Side("""{"nodes":[]}"""), Side("""{"nodes":[]}""")),
                (badSide, Side("""{"nodes":[]}"""))], set.Revision, CardInteractionMode.Edit));
        Assert.Equal(2, set.Cards.Count);
        CardSet duplicate = CardSetOperations.Duplicate(set, original, set.Revision, CardInteractionMode.Edit);
        Assert.Equal(3, duplicate.Cards.Count);
        Assert.NotEqual(original, duplicate.Cards[1].CardId);
        Assert.Equal(set.Cards[0].Front.Document.GetRawText(),
            duplicate.Cards[1].Front.Document.GetRawText());
    }

    [Fact]
    public void FutureSchemaIsRejectedAndUnknownFieldsRoundTrip()
    {
        CardSet set = WithTwoCards();
        string json = CardSetOperations.ExportJson(set);
        using JsonDocument future = JsonDocument.Parse("""{"futureValue":{"keep":"yes"}}""");
        CardSet augmented = set with
        {
            Extensions = new Dictionary<string, JsonElement>
            {
                ["FutureData"] = future.RootElement.GetProperty("futureValue").Clone(),
            },
        };
        string replay = CardSetOperations.ExportJson(CardSetOperations.ImportJson(
            CardSetOperations.ExportJson(augmented)));
        Assert.Contains("\"FutureData\"", replay);
        Assert.Equal("yes", CardSetOperations.ImportJson(replay).Extensions!["FutureData"].GetProperty("keep").GetString());
        CardOperationException failure = Assert.Throws<CardOperationException>(
            () => CardSetOperations.ExportJson(set with { SchemaVersion = 12 }));
        Assert.Equal(CardFailureCode.UnsupportedSchema, failure.Code);
    }

    [Fact]
    public void Delimited_preview_auto_maps_headers_and_reports_rows()
    {
        var preview = CardSetOperations.PreviewDelimitedImport(
            "Back,Front,Subject\n\"Answer, with comma\",Question,Law\n\nOnlyOneCell\n,NoFront,\n",
            ',', new CardDelimitedMapping(HasHeader: true));
        Assert.Equal(1, preview.Mapping.FrontColumn);
        Assert.Equal(0, preview.Mapping.BackColumn);
        Assert.Equal(2, preview.Mapping.SubjectColumn);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal("Question", preview.Rows[0].Front);
        Assert.Equal("Answer, with comma", preview.Rows[0].Back);
        Assert.Equal("Law", preview.Rows[0].Subject);
        Assert.False(preview.Rows[1].IsValid); // the blank row, excluded from failures
        Assert.Contains("Empty row", preview.Rows[1].Message, StringComparison.Ordinal);
        Assert.Equal(2, preview.InvalidCount); // one-cell row + empty-Back row
    }

    [Fact]
    public void Delimited_import_requires_explicit_include_valid_for_invalid_rows()
    {
        var text = "Front,Back,Topic\nQ1,A1,Law\nBroken\nQ2,A2,History\n";
        var mapping = new CardDelimitedMapping(HasHeader: true);
        Assert.Throws<CardOperationException>(() =>
            CardSetOperations.ImportDelimited(text, ',', "personal:owner-01", "Imported", mapping, includeValidRowsOnly: false));
        var imported = CardSetOperations.ImportDelimited(text, ',', "personal:owner-01", "Imported", mapping, includeValidRowsOnly: true);
        Assert.Equal(2, imported.Cards.Count);
        Assert.Equal("Q1", imported.Cards[0].Front.SearchText);
        Assert.Equal("Law", imported.Cards[0].TopicId);
        Assert.Equal("History", imported.Cards[1].TopicId);
        Assert.Contains("text", imported.Cards[0].Front.Document.GetProperty("blocks")[0].GetProperty("type").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Delimited_export_tsv_round_trips_through_preview()
    {
        var set = WithTwoCards();
        var tsv = CardSetOperations.ExportDelimited(set, '\t');
        Assert.Contains("loses rich formatting", tsv, StringComparison.Ordinal);
        Assert.Contains("Front\tBack", tsv, StringComparison.Ordinal);
        var preview = CardSetOperations.PreviewDelimitedImport(tsv, '\t', new CardDelimitedMapping(HasHeader: true));
        Assert.Equal(2, preview.ValidCount);
        Assert.Equal("Cell", preview.Rows[0].Front);
    }

    [Fact]
    public void Bulk_create_tsv_preview_maps_first_two_columns_and_reports()
    {
        var preview = CardSetOperations.PreviewBulkCreateTsv(
            "Cell\tBasic unit\n\u0009\nMitosis\nDivision\tCell division\tignored extra");
        Assert.Equal(1, preview.ExcludedEmptyCount);
        Assert.Equal(3, preview.Rows.Count);
        Assert.Equal("Cell", preview.Rows[0].Front);
        Assert.Null(preview.Rows[0].Error);
        Assert.Contains("Back is missing", preview.Rows[1].Error, StringComparison.Ordinal);
        Assert.Contains("Extra columns ignored", preview.Rows[2].Note, StringComparison.Ordinal);
        Assert.Null(preview.Rows[2].Error);
        Assert.Equal(2, preview.ValidRows.Count);
        var draft = CardSetOperations.PlainTextDraft("Q", "A");
        Assert.Equal("Q", draft.Front.SearchText);
        Assert.Equal("A", draft.Back.SearchText);
    }

    [Fact]
    public void Delimited_preview_rejects_duplicate_column_mapping()
    {
        Assert.Throws<CardOperationException>(() =>
            CardSetOperations.PreviewDelimitedImport("A,B\n1,2\n", ',',
                new CardDelimitedMapping(FrontColumn: 0, BackColumn: 0)));
    }
}
