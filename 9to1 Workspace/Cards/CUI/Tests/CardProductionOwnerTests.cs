using System.Text.Json;
using Xunit;

namespace HavenOS.Apps.Cards.CUI.Tests;

/// <summary>
/// Production file-backed Cards owners: canonical store commit/replay/
/// conflict, private review separation between principals, and the CUI
/// workspace opening a real stored set through the production composition.
/// </summary>
public sealed class CardProductionOwnerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cards-prod-" + Guid.NewGuid().ToString("N"));
    private readonly CardTrustedCaller _caller = new("learner:one", "session:one");
    private readonly CardTrustedCaller _other = new("learner:two", "session:two");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class CallerSource(CardTrustedCaller caller) : ICardTrustedCallerSource
    {
        public ValueTask<CardTrustedCaller?> ResolveAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<CardTrustedCaller?>(caller);
    }

    private sealed class AllowAdmission : ICardMutationAdmission
    {
        public ValueTask<CardAdmissionDecision> CheckAsync(CardTrustedCaller caller,
            CardMutation request, CardSet current, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CardAdmissionDecision(true, "Allowed"));
    }

    private sealed class UnlinkedTopics : ICardStudyTopicAuthority
    {
        public Task<CardStudyLinkDecision> CheckLinkAsync(CardTrustedCaller caller,
            CardReviewRecord review, CancellationToken cancellationToken) =>
            Task.FromResult(new CardStudyLinkDecision(CardStudyLinkStatus.Unlinked, null, "NoStudyLink"));
    }

    private sealed class ExplodingStudy : ICardStudyEvidenceOwner
    {
        public Task<CardStudyDeliveryReceipt> DeliverAsync(CardTrustedCaller caller,
            CardReviewRecord savedReview, CardPrivateReviewReceipt savedReceipt,
            string canonicalTopicId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Study delivery must not run for an unlinked review.");
    }

    private static CardSide Side(string text) => new()
    {
        DocumentFormat = "9to1.home-productivity-bundle/1",
        Document = JsonDocument.Parse("{}").RootElement.Clone(),
        SearchText = text,
    };

    private async Task<CardSet> SeedSetAsync(CardFileCanonicalStore store)
    {
        var empty = CardSetOperations.Create("owner:alpha", "Law cards");
        var set = CardSetOperations.AddCards(empty,
            [(Side("Mens rea"), Side("Guilty mind")), (Side("Actus reus"), Side("Guilty act"))],
            empty.Revision, CardInteractionMode.Edit);
        return await store.CreateSetAsync(set);
    }

    [Fact]
    public async Task Canonical_store_commits_replays_and_rejects_stale_revision()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var gateway = new CardMutationGateway(store, new CallerSource(_caller), new AllowAdmission());

        var rename = new CardMutation.Rename("op-rename-1", set.SetId, set.Revision,
            CardInteractionMode.Edit, "Renamed law cards");
        var outcome = await gateway.ExecuteAsync(rename);
        Assert.True(outcome.Succeeded, outcome.Code);
        Assert.Equal(set.Revision + 1, outcome.CommittedRevision);

        // Fresh store instance over the same directory observes the commit.
        var reopened = await new CardFileCanonicalStore(_directory)
            .ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.NotNull(reopened);
        Assert.Equal("Renamed law cards", reopened!.Title);

        // Exact replay is recognised by the retained receipt, not re-applied.
        var replay = await gateway.ExecuteAsync(rename);
        Assert.True(replay.Succeeded);
        Assert.True(replay.Replayed);
        Assert.Equal(set.Revision + 1, replay.CommittedRevision);

        // Stale expected revision is refused by the gateway's revision check
        // and writes nothing (no successor is ever committed).
        var stale = new CardMutation.Rename("op-rename-2", set.SetId, set.Revision,
            CardInteractionMode.Edit, "Stale title");
        await Assert.ThrowsAsync<CardOperationException>(() => gateway.ExecuteAsync(stale));
        var after = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal("Renamed law cards", after!.Title);
    }

    [Fact]
    public async Task Private_reviews_persist_separately_per_principal()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var reviews = new CardFilePrivateReviewStore(_directory);
        var coordinator = new CardStudyReviewCoordinator(
            new CallerSource(_caller), store, reviews, new UnlinkedTopics(), new ExplodingStudy());
        var card = set.Cards[0];

        var outcome = await coordinator.RateAsync(new CardReviewRequest(
            "op-rate-1", set.SetId, card.CardId, CardReviewRating.Green, card.Revision));
        Assert.True(outcome.ReviewSaved, outcome.ReviewCode);
        Assert.Equal(CardStudyEvidenceState.Unlinked, outcome.StudyState);

        // A fresh store instance still sees exactly this principal's review...
        var mine = await new CardFilePrivateReviewStore(_directory)
            .ReadReviewsAsync(_caller, set.SetId);
        var record = Assert.Single(mine);
        Assert.Equal(CardReviewRating.Green, record.Rating);
        Assert.Equal(card.CardId, record.CardId);

        // ...and another learner sees none of it (shared deck unchanged).
        var theirs = await new CardFilePrivateReviewStore(_directory)
            .ReadReviewsAsync(_other, set.SetId);
        Assert.Empty(theirs);
        var deck = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal(set.Revision, deck!.Revision);
    }


    [Fact]
    public async Task Decks_catalogue_create_duplicate_trash_restore_roundtrip()
    {
        var catalogue = new CardFileSetCatalogue(_directory);
        var empty = CardSetOperations.Create("owner:alpha", "Geography");
        var seeded = await new CardFileCanonicalStore(_directory).CreateSetAsync(
            CardSetOperations.AddCards(empty,
                [(Side("Capital of France?"), Side("Paris"))], empty.Revision, CardInteractionMode.Edit));
        Assert.Equal(1, (await catalogue.ListAsync(default)).Single().CardCount);

        var copy = await catalogue.DuplicateSetAsync(seeded.SetId, null, default);
        Assert.NotEqual(seeded.SetId, copy.SetId);
        Assert.NotEqual(seeded.Cards[0].CardId, copy.Cards[0].CardId);
        Assert.Equal("Geography copy", copy.Title);
        Assert.Equal(2, (await catalogue.ListAsync(default)).Count);

        Assert.True(await catalogue.MoveSetToTrashAsync(copy.SetId, default));
        Assert.Single(await catalogue.ListAsync(default));
        Assert.Equal(copy.SetId, (await catalogue.ListTrashAsync(default)).Single().SetId);
        Assert.True(await catalogue.RestoreSetAsync(copy.SetId, default));
        Assert.Equal(2, (await catalogue.ListAsync(default)).Count);
        Assert.Equal(copy.SetId, (await catalogue.ListAsync(default)).Single(s => s.Title == "Geography copy").SetId);
    }

    [Fact]
    public async Task Decks_workspace_creates_lists_and_opens_sets()
    {
        Assert.NotNull(DecksCuiWorkspace.LoadDocument());
        var catalogue = new CardFileSetCatalogue(_directory);
        var ui = new DecksCuiWorkspace(catalogue, () => Task.FromResult("owner:alpha"));
        Guid opened = Guid.Empty;
        ui.SetOpenRequested += setId => opened = setId;
        await ui.DispatchAsync("9to1.Decks.Refresh", null);
        Assert.Contains("No sets yet", ui.Status, StringComparison.Ordinal);
        Assert.True(ui.TrySetValue("NewSetName", "History"));
        Assert.True(ui.CanCreate);
        await ui.DispatchAsync("9to1.Decks.CreateSet", null);
        Assert.NotEqual(Guid.Empty, opened);
        Assert.Single(ui.SetLabels);
        Assert.False(ui.CanCreate);
        // Fresh catalogue instance over same directory sees the created set.
        Assert.Single(await new CardFileSetCatalogue(_directory).ListAsync(default));
    }



    [Fact]
    public async Task Catalogue_native_json_export_import_roundtrips_losslessly()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var catalogue = new CardFileSetCatalogue(_directory);
        var json = await catalogue.ExportSetJsonAsync(set.SetId, default);
        Assert.Contains("SchemaVersion", json, StringComparison.Ordinal);
        var csv = await catalogue.ExportSetCsvAsync(set.SetId, default);
        Assert.Contains("Mens rea", csv, StringComparison.Ordinal);
        Assert.Contains("loses rich formatting", csv, StringComparison.Ordinal);

        var otherDirectory = Path.Combine(Path.GetTempPath(), "cards-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            var imported = await new CardFileSetCatalogue(otherDirectory).ImportSetJsonAsync(json, default);
            Assert.NotEqual(set.SetId, imported.SetId);
            Assert.Equal(set.Title, imported.Title);
            Assert.Equal(set.Cards.Select(card => card.CardId).OrderBy(id => id),
                imported.Cards.Select(card => card.CardId).OrderBy(id => id));
            Assert.Equal("Mens rea", imported.Cards[0].Front.SearchText);
        }
        finally
        {
            if (Directory.Exists(otherDirectory)) Directory.Delete(otherDirectory, recursive: true);
        }
    }



    [Fact]
    public async Task Decks_delimited_import_previews_then_creates_set()
    {
        var catalogue = new CardFileSetCatalogue(_directory);
        var ui = new DecksCuiWorkspace(catalogue, () => Task.FromResult("owner:alpha"));
        Assert.NotNull(DecksCuiWorkspace.LoadDocument());
        Assert.True(ui.TrySetValue("TransferText", "Front,Back,Topic\nMens rea?,Fault,Law\nBrokenRow\nActus reus?,Conduct,Law\n"));
        Assert.True(ui.TrySetValue("DelimitedTitle", "Law basics"));
        await ui.DispatchAsync("9to1.Decks.PreviewDelimitedImport", null);
        Assert.Contains("Import preview: 2 valid row(s), 1 invalid row(s)", ui.Status, StringComparison.Ordinal);
        // Without the explicit choice the invalid row blocks creation.
        await ui.DispatchAsync("9to1.Decks.ImportDelimited", null);
        Assert.Empty(ui.SetLabels);
        await ui.DispatchAsync("9to1.Decks.ToggleIncludeValid", null);
        await ui.DispatchAsync("9to1.Decks.ImportDelimited", null);
        Assert.Contains("Imported \u201cLaw basics\u201d with 2 card(s)", ui.Status, StringComparison.Ordinal);
        Assert.Single(ui.SetLabels);
        var stored = await catalogue.ExportSetTsvAsync(ui.Sets[ui.SelectedSetIndex].SetId, default);
        Assert.Contains("Mens rea?", stored, StringComparison.Ordinal);
        Assert.Contains("Actus reus?", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_bulk_create_paste_preview_include_valid_and_no_duplicates_on_retry()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var cardsBefore = set.Cards.Count;
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId, richEditor: new AcceptingRichEditor());
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.True(ui.TrySetValue("BulkCreatePaste", "Q1\tA1\nOnlyFront\nQ2\tA2\textra column\n"));
        await ui.DispatchAsync("9to1.Cards.PasteBulkCreate", null);
        Assert.Equal(3, ui.BulkCreateRowLabels.Count);
        await ui.DispatchAsync("9to1.Cards.PreviewBulkCreate", null);
        Assert.Contains("2 valid card(s) to create, 1 row(s) with errors", ui.Status, StringComparison.Ordinal);
        // Errors block creation until Include valid rows only is chosen.
        await ui.DispatchAsync("9to1.Cards.CreateBulkCards", null);
        Assert.Contains("Bulk create blocked", ui.Status, StringComparison.Ordinal);
        Assert.Equal(cardsBefore, (await store.ReadForPrincipalAsync(_caller, set.SetId, default))!.Cards.Count);
        await ui.DispatchAsync("9to1.Cards.ToggleBulkCreateIncludeValid", null);
        await ui.DispatchAsync("9to1.Cards.CreateBulkCards", null);
        Assert.Contains("Created 2 card(s)", ui.Status, StringComparison.Ordinal);
        var stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal(cardsBefore + 2, stored!.Cards.Count);
        Assert.Equal("Q1", stored.Cards[cardsBefore].Front.SearchText);
        Assert.Equal("A2", stored.Cards[cardsBefore + 1].Back.SearchText);
        Assert.Equal(2, ui.BulkCreateRowLabels.Count(label => label.Contains("Created", StringComparison.Ordinal)));
        // A second create without a fresh preview must not duplicate cards.
        await ui.DispatchAsync("9to1.Cards.CreateBulkCards", null);
        Assert.Equal(cardsBefore + 2, (await store.ReadForPrincipalAsync(_caller, set.SetId, default))!.Cards.Count);
    }

    private sealed class FakeTopics : ICardCuiTopicCatalogue
    {
        public Task<IReadOnlyList<CardTopicOption>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CardTopicOption>>(
                [new CardTopicOption("topic-law-mens-rea", "Law", "Mens rea"), new CardTopicOption("topic-law-actus", "Law", "Actus reus")]);
    }

    [Fact]
    public async Task Production_card_inspector_topic_link_and_background_apply_clear_and_undo()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId, topicCatalogue: new FakeTopics());
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.Equal(2, ui.TopicOptionLabels.Count);
        Assert.True(ui.CanApplyTopic);
        await ui.DispatchAsync("9to1.Cards.ApplyTopic", null);
        var stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal("topic-law-mens-rea", stored!.Cards[0].TopicId);
        Assert.Equal("Law", stored.Cards[0].SubjectId);
        Assert.Contains("Topic link updated", ui.Status, StringComparison.Ordinal);
        // Reload resets selection to the first card, which now carries the link.
        Assert.True(ui.CanClearTopic);
        await ui.DispatchAsync("9to1.Cards.ClearTopic", null);
        stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Null(stored!.Cards[0].TopicId);
        await ui.DispatchAsync("9to1.Cards.UndoTopic", null);
        stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal("topic-law-mens-rea", stored!.Cards[0].TopicId);
        Assert.True(ui.TrySetValue("SelectedInspectorBackgroundIndex", 1));
        await ui.DispatchAsync("9to1.Cards.ApplyInspectorBackground", null);
        stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal("#DCE8D8", stored!.Cards[0].Front.BackgroundColor);
        await ui.DispatchAsync("9to1.Cards.UndoInspectorBackground", null);
        stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Null(stored!.Cards[0].Front.BackgroundColor);
    }

    private sealed class AcceptingRichEditor : ICardCuiRichEditor
    {
        public Task<CardSide?> EditAsync(Guid setId, Guid cardId, bool front, CardSide current,
            CancellationToken cancellationToken) => Task.FromResult<CardSide?>(current);
    }

    [Fact]
    public async Task Production_bulk_text_through_rich_editor_apply_and_undo()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId, richEditor: new AcceptingRichEditor());
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        await ui.DispatchAsync("9to1.Cards.ToggleBulkSelect", null);
        await ui.DispatchAsync("9to1.Cards.Next", null);
        await ui.DispatchAsync("9to1.Cards.ToggleBulkSelect", null);
        Assert.True(ui.TrySetValue("BulkText", "Replaced front"));
        Assert.True(ui.CanBulkText);
        await ui.DispatchAsync("9to1.Cards.BulkTextPreview", null);
        Assert.Contains("Bulk text preview", ui.Status, StringComparison.Ordinal);
        await ui.DispatchAsync("9to1.Cards.BulkApplyText", null);
        var stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.All(stored!.Cards, card => Assert.Equal("Replaced front", card.Front.SearchText));
        Assert.All(stored.Cards, card => Assert.Equal("Replaced front", card.Back.SearchText));
        await ui.DispatchAsync("9to1.Cards.UndoBulk", null);
        var restored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.Equal("Mens rea", restored!.Cards[0].Front.SearchText);
    }

    [Fact]
    public async Task Production_review_session_prepares_rates_advances_and_shows_history()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId);
        await ui.DispatchAsync("9to1.Cards.Open", null);
        var firstCardId = ui.SelectedCardId!.Value;
        Assert.True(ui.TrySetValue("SelectedReviewOrderIndex", 0));
        await ui.DispatchAsync("9to1.Cards.PrepareReview", null);
        Assert.Contains("card 1 of 2", ui.ReviewSessionLabel, StringComparison.Ordinal);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        await ui.DispatchAsync("9to1.Cards.RateGreen", null);
        Assert.Contains("1 rated", ui.ReviewSessionLabel, StringComparison.Ordinal);
        Assert.NotEqual(firstCardId, ui.SelectedCardId);
        Assert.True(ui.CanUndoRating);
        await ui.DispatchAsync("9to1.Cards.ShowHistory", null);
        Assert.Single(ui.HistoryLabels);
        Assert.Contains("Green", ui.HistoryLabels[0], StringComparison.Ordinal);
        // Undo with no earlier rating explains honestly and stands.
        await ui.DispatchAsync("9to1.Cards.UndoRating", null);
        Assert.Contains("No earlier rating", ui.Status, StringComparison.Ordinal);
        // Correct the history record to Amber (superseding record).
        await ui.DispatchAsync("9to1.Cards.CorrectAmber", null);
        Assert.Contains("Corrected rating to Amber", ui.Status, StringComparison.Ordinal);
        Assert.Equal(2, ui.HistoryLabels.Count);
    }


    [Fact]
    public async Task Production_bulk_background_preview_apply_and_undo()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId);
        await ui.DispatchAsync("9to1.Cards.Open", null);
        await ui.DispatchAsync("9to1.Cards.ToggleMode", null);
        Assert.True(ui.TrySetValue("SelectedBulkBackgroundIndex", 1)); // Sage
        await ui.DispatchAsync("9to1.Cards.ToggleBulkSelect", null);
        await ui.DispatchAsync("9to1.Cards.Next", null);
        await ui.DispatchAsync("9to1.Cards.ToggleBulkSelect", null);
        Assert.Contains("2 card(s) selected", ui.BulkSelectionLabel, StringComparison.Ordinal);
        await ui.DispatchAsync("9to1.Cards.BulkPreview", null);
        Assert.Contains("Bulk preview", ui.Status, StringComparison.Ordinal);
        Assert.Contains("#DCE8D8", ui.Status, StringComparison.Ordinal);
        await ui.DispatchAsync("9to1.Cards.BulkApply", null);
        var stored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.All(stored!.Cards, card => Assert.Equal("#DCE8D8", card.Front.BackgroundColor));
        Assert.True(ui.CanUndoBulk);
        await ui.DispatchAsync("9to1.Cards.UndoBulk", null);
        var restored = await store.ReadForPrincipalAsync(_caller, set.SetId, default);
        Assert.All(restored!.Cards, card => Assert.Null(card.Front.BackgroundColor));
        Assert.False(ui.CanUndoBulk);
    }

    [Fact]
    public async Task Production_cui_opens_stored_set_and_navigates()
    {
        var store = new CardFileCanonicalStore(_directory);
        var set = await SeedSetAsync(store);
        var ui = CardProductionCui.Create(_directory, new CallerSource(_caller), new AllowAdmission(),
            new UnlinkedTopics(), new ExplodingStudy(), () => set.SetId);
        await ui.DispatchAsync("9to1.Cards.Open", null);
        // The seeded set was created through operations that bump revision;
        // the opened title is the stored canonical title.
        Assert.Equal("Law cards", ui.SetTitle);
        Assert.True(ui.CanNext);
        await ui.DispatchAsync("9to1.Cards.Next", null);
        Assert.Equal("2 / 2", ui.PositionLabel);
        await ui.DispatchAsync("9to1.Cards.Flip", null);
        Assert.Equal("Back", ui.SideLabel);
        // No rich editor is supplied by this composition, so Edit stays
        // honestly unavailable instead of flattening structured sides.
        Assert.False(ui.CanEdit);
    }
}
