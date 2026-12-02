using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

public sealed class HomeProductivityEngineTests
{
    [Fact]
    public void Bundle_round_trip_preserves_unknown_optional_properties_and_stable_styles()
    {
        var engine = new HomeProductivityEngine();
        var extension = JsonDocument.Parse("{\"future\":\"keep\"}").RootElement.Clone();
        var content = JsonDocument.Parse("{\"text\":\"Hello\"}").RootElement.Clone();
        var item = new HomeProductivityObject(Guid.NewGuid(), "text.paragraph", 1, content,
            JsonDocument.Parse("{}").RootElement.Clone(), JsonDocument.Parse("{}").RootElement.Clone(), [],
            JsonDocument.Parse("{}").RootElement.Clone(), new Dictionary<string, JsonElement> { ["x-extra"] = extension });
        var context = new HomeProductivityContext("write", "doc-1", 4, [item.ObjectId], new HashSet<string>(["text.paragraph"]));
        var parsed = engine.ParseBundle(engine.SerializeBundle(engine.SerializeSelection(context, [item])));
        Assert.Equal("keep", parsed.Objects.Single().Extensions!["x-extra"].GetProperty("future").GetString());
        Assert.True(engine.CanPaste(parsed, context, out var code));
        Assert.Equal("CanPaste", code);
        Assert.NotEqual(item.ObjectId, engine.Paste(parsed, context).Single().ObjectId);
    }

    [Fact]
    public void Compatibility_and_typed_actions_report_conflicts_without_silent_loss()
    {
        var engine = new HomeProductivityEngine();
        var compatibility = engine.GetCompatibility("write", "1.0", ["text.paragraph", "future.required"]);
        Assert.False(compatibility.Compatible);
        Assert.Equal("NeedsAttention", compatibility.State);
        var id = Guid.NewGuid();
        var context = new HomeProductivityContext("write", "doc-1", 7, [id], new HashSet<string>(["text.paragraph"]));
        var action = new HomeProductivityAction("format.bold", 1, "text.paragraph", [id],
            JsonDocument.Parse("{}").RootElement.Clone(), 6);
        Assert.Equal("RevisionConflict", engine.ApplyAction(context, action).Code);
        var unsupported = new HomeProductivityObject(id, "unknown.required", 2,
            JsonDocument.Parse("{}").RootElement.Clone(), JsonDocument.Parse("{}").RootElement.Clone(),
            JsonDocument.Parse("{}").RootElement.Clone(), [], JsonDocument.Parse("{}").RootElement.Clone());
        Assert.Throws<InvalidDataException>(() => engine.ParseBundle(engine.SerializeBundle(new HomeProductivityObjectBundle(
            1, [unsupported], [], [], JsonDocument.Parse("{}").RootElement.Clone(), JsonDocument.Parse("{}").RootElement.Clone()))));
    }

    [Theory]
    [InlineData("Revised paragraph")]
    [InlineData("Caf\u00e9 e\u0301 \U0001F469\U0001F3FD\u200d\U0001F4BB \u4e2d\u6587\nSecond line")]
    [InlineData("")]
    public async Task Paragraph_text_action_preserves_rich_identity_and_unknown_data_through_bundle_reopen(string replacement)
    {
        var source = RichParagraph();
        var before = HomeNotesSharedObjects.Read(source);
        var owner = new RecordingParagraphOwner(source);
        var engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(source);
        var action = TextAction(context, before.Runs[1].Id, replacement);

        var proposed = engine.ApplyAction(context, action);
        Assert.False(proposed.Succeeded);
        Assert.Equal("ArtifactExecutionRequired", proposed.Code);
        Assert.Equal(0, owner.Calls);
        var result = await engine.ApplyActionAsync(context, action);

        Assert.True(result.Succeeded);
        Assert.Equal(HomeProductivityArtifactOutcome.Committed, result.Outcome);
        Assert.Equal(owner.CommittedRevision, result.ArtifactRevision);
        Assert.Equal([source.ObjectId], result.AffectedObjectIds);
        Assert.Equal(1, owner.Calls);
        var transformed = Assert.IsType<HomeProductivityObject>(owner.Transformed);
        var bundle = new HomeProductivityObjectBundle(1, [transformed], [], source.AssetReferences,
            JsonSerializer.SerializeToElement(new { }), JsonSerializer.SerializeToElement(new { text = "portable fallback" }));
        var reopened = Assert.Single(engine.ParseBundle(engine.SerializeBundle(bundle)).Objects);
        var paragraph = HomeNotesSharedObjects.Read(reopened);

        Assert.Equal(source.ObjectId, reopened.ObjectId);
        Assert.Equal(2, reopened.SchemaVersion);
        Assert.Equal(before.Runs.Select(run => run.Id), paragraph.Runs.Select(run => run.Id));
        Assert.Equal("Before ", paragraph.Runs[0].Text);
        Assert.Equal(replacement, paragraph.Runs[1].Text);
        Assert.Equal(" after", paragraph.Runs[2].Text);
        Assert.Equal("Before " + replacement + " after", paragraph.PlainText);
        Assert.True(paragraph.Runs[1].Bold);
        Assert.True(paragraph.Runs[1].Italic);
        Assert.True(paragraph.Runs[1].Underline);
        Assert.Equal("Test authored font", paragraph.Runs[1].FontFamily);
        Assert.Equal(18d, paragraph.Runs[1].FontSize);
        Assert.Equal("#FF123456", paragraph.Runs[1].Foreground);
        Assert.Equal("#FFEEDDCC", paragraph.Runs[1].Background);
        Assert.Equal("https://example.test/source", paragraph.Runs[1].Link);
        Assert.Equal(1.5d, paragraph.Paragraph.LineSpacing);
        Assert.Equal("keep-paragraph", reopened.Content.GetProperty("FutureParagraph").GetProperty("value").GetString());
        Assert.Equal("keep-run", reopened.Content.GetProperty("Runs")[1].GetProperty("FutureRun").GetProperty("value").GetString());
        Assert.True(JsonElement.DeepEquals(source.Formatting, reopened.Formatting));
        Assert.True(JsonElement.DeepEquals(source.Layout, reopened.Layout));
        Assert.True(JsonElement.DeepEquals(source.Accessibility, reopened.Accessibility));
        Assert.Equal(source.AssetReferences, reopened.AssetReferences);
        Assert.Equal("keep-envelope", reopened.Extensions!["x-future"].GetString());
        Assert.Equal("Before old after", HomeNotesSharedObjects.Read(source).PlainText);
        Assert.Equal("old", HomeNotesSharedObjects.Read(source).Runs[1].Text);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("malformed")]
    public async Task Paragraph_text_action_refuses_missing_or_ambiguous_run_without_publishing_a_transformation(string invalidTarget)
    {
        var source = RichParagraph();
        var runId = HomeNotesSharedObjects.Read(source).Runs[1].Id;
        if (invalidTarget == "duplicate")
        {
            // A corrupt stored payload must be refused; deserialisation must not
            // repair its identities or let the edit choose an arbitrary run.
            var content = JsonNode.Parse(source.Content.GetRawText())!.AsObject();
            content["Runs"]![2]!["Id"] = runId;
            source = source with { Content = JsonSerializer.SerializeToElement(content) };
        }
        var owner = new RecordingParagraphOwner(source);
        var engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(source);
        var target = invalidTarget == "missing" ? Guid.NewGuid().ToString("D") :
            invalidTarget == "malformed" ? "not-a-run-id" : runId.ToString("D");
        var action = TextAction(context, runId, "replacement") with
        { Arguments = JsonSerializer.SerializeToElement(new { runId = target, text = "replacement" }) };
        var original = source.Content.GetRawText();

        await Assert.ThrowsAsync<InvalidDataException>(() => engine.ApplyActionAsync(context, action).AsTask());

        Assert.Equal(1, owner.Calls);
        Assert.Null(owner.Transformed);
        Assert.Equal(original, source.Content.GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paragraph_text_action_keeps_revision_and_selection_admission_before_owner_dispatch(bool staleRevision)
    {
        var source = RichParagraph();
        var owner = new RecordingParagraphOwner(source);
        var engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(source);
        var action = TextAction(context, HomeNotesSharedObjects.Read(source).Runs[1].Id, "replacement");
        if (staleRevision) action = action with { ExpectedArtifactRevision = new(VersionId: Guid.NewGuid()) };
        else context = context with { SelectedObjectIds = [] };

        var result = await engine.ApplyActionAsync(context, action);

        Assert.False(result.Succeeded);
        Assert.Equal(staleRevision ? "RevisionConflict" : "SelectionMismatch", result.Code);
        Assert.Equal(context.CanonicalRevision, result.ArtifactRevision);
        Assert.Equal(0, owner.Calls);
        Assert.Null(owner.Transformed);
        Assert.Equal("Before old after", HomeNotesSharedObjects.Read(source).PlainText);
    }

    [Theory]
    [InlineData("{\"text\":null}")]
    [InlineData("{\"text\":42}")]
    [InlineData("{\"text\":\"replacement\",\"unexpected\":true}")]
    public async Task Paragraph_text_action_rejects_invalid_arguments_before_owner_dispatch(string arguments)
    {
        var source = RichParagraph();
        var owner = new RecordingParagraphOwner(source);
        var engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(source);
        var runId = HomeNotesSharedObjects.Read(source).Runs[1].Id;
        var invalid = JsonNode.Parse(arguments)!.AsObject(); invalid["runId"] = runId;
        var action = TextAction(context, runId, "unused") with { Arguments = JsonSerializer.SerializeToElement(invalid) };

        var result = await engine.ApplyActionAsync(context, action);

        Assert.False(result.Succeeded);
        Assert.Equal("ObjectActionInvalid", result.Code);
        Assert.Equal(0, owner.Calls);
        Assert.Null(owner.Transformed);
    }

    [Fact]
    public async Task Paragraph_text_action_requires_an_artifact_executor()
    {
        var source = RichParagraph();
        var engine = new HomeProductivityEngine();
        var context = Context(source);

        var result = await engine.ApplyActionAsync(context,
            TextAction(context, HomeNotesSharedObjects.Read(source).Runs[1].Id, "unsaved"));

        Assert.False(result.Succeeded);
        Assert.Equal("ArtifactExecutorUnavailable", result.Code);
        Assert.Equal(HomeProductivityArtifactOutcome.NotExecuted, result.Outcome);
        Assert.Equal("Before old after", HomeNotesSharedObjects.Read(source).PlainText);
    }

    [Theory]
    [InlineData(NotesBlockKind.Heading)]
    [InlineData(NotesBlockKind.Code)]
    public async Task Run_text_action_does_not_expand_other_Notes_family_capabilities(NotesBlockKind kind)
    {
        var block = HomeNotesSharedObjects.Read(RichParagraph()); block.Kind = kind;
        var source = HomeNotesSharedObjects.Project(block);
        var owner = new RecordingParagraphOwner(source);
        var engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(source);
        var action = TextAction(context, block.Runs[1].Id, "unsupported") with { ObjectType = source.ObjectType };

        var result = await engine.ApplyActionAsync(context, action);

        Assert.False(result.Succeeded);
        Assert.Equal("ObjectActionInvalid", result.Code);
        Assert.Equal(0, owner.Calls);
        Assert.Null(owner.Transformed);
    }

    [Fact]
    public async Task Legacy_paragraph_retains_its_bold_action_and_cannot_accept_a_rich_run_text_action()
    {
        var engine = new HomeProductivityEngine();
        var legacy = engine.CreateObject("text.paragraph", Guid.NewGuid(), JsonSerializer.SerializeToElement(new { text = "Legacy text" }), 1);
        var owner = new RecordingParagraphOwner(legacy);
        engine = new HomeProductivityEngine(artifactActions: [owner]);
        var context = Context(legacy);

        await Assert.ThrowsAsync<InvalidDataException>(() => engine.ApplyActionAsync(context,
            TextAction(context, Guid.NewGuid(), "unsupported")).AsTask());
        Assert.Null(owner.Transformed);
        var bold = TextAction(context, Guid.NewGuid(), "unused") with
        { ActionId = "format.bold", Arguments = JsonSerializer.SerializeToElement(new { value = true }) };
        var result = await engine.ApplyActionAsync(context, bold);

        Assert.True(result.Succeeded);
        var formatted = Assert.IsType<HomeProductivityObject>(owner.Transformed);
        Assert.Equal(1, formatted.SchemaVersion);
        Assert.Equal("Legacy text", formatted.Content.GetProperty("text").GetString());
        Assert.True(formatted.Formatting.GetProperty("bold").GetBoolean());
    }

    private static HomeProductivityObject RichParagraph()
    {
        var block = new NotesBlock
        {
            PlainText = "Before old after",
            Runs =
            [
                new() { Text = "Before " },
                new() { Text = "old", FontFamily = "Test authored font", FontSize = 18, Bold = true,
                    Italic = true, Underline = true, Foreground = "#FF123456", Background = "#FFEEDDCC",
                    Link = "https://example.test/source" },
                new() { Text = " after" }
            ],
            Paragraph = new() { LineSpacing = 1.5 }
        };
        var projected = HomeNotesSharedObjects.Project(block);
        var content = JsonNode.Parse(projected.Content.GetRawText())!.AsObject();
        content["FutureParagraph"] = new JsonObject { ["value"] = "keep-paragraph" };
        content["Runs"]![1]!["FutureRun"] = new JsonObject { ["value"] = "keep-run" };
        return projected with
        {
            Content = JsonSerializer.SerializeToElement(content),
            Formatting = JsonSerializer.SerializeToElement(new { futureFormat = "keep" }),
            Layout = JsonSerializer.SerializeToElement(new { futureLayout = "keep" }),
            Accessibility = JsonSerializer.SerializeToElement(new { description = "Keep this description" }),
            AssetReferences = ["asset:preserved"],
            Extensions = new Dictionary<string, JsonElement> { ["x-future"] = JsonSerializer.SerializeToElement("keep-envelope") }
        };
    }

    private static HomeProductivityContext Context(HomeProductivityObject source) =>
        new(RecordingParagraphOwner.OwnerId, "test-artifact", 0, [source.ObjectId], new HashSet<string>([source.ObjectType]))
        { ArtifactRevision = new(VersionId: Guid.NewGuid()) };

    private static HomeProductivityAction TextAction(HomeProductivityContext context, Guid runId, string text) =>
        new("text.run.text", 1, "text.paragraph", context.SelectedObjectIds,
            JsonSerializer.SerializeToElement(new { runId, text }), context.Revision)
        { ExpectedArtifactRevision = context.CanonicalRevision };

    // An I/O-free owner probe for the real shared transformation/dispatch contract.
    // These tests do not represent a Files commit or grant production Home authority.
    private sealed class RecordingParagraphOwner(HomeProductivityObject source) : IHomeProductivityArtifactActionProvider
    {
        internal const string OwnerId = "test.paragraph-owner";
        public string AppId => OwnerId;
        internal int Calls;
        internal HomeProductivityObject? Transformed;
        internal HomeProductivityArtifactRevision CommittedRevision { get; } = new(VersionId: Guid.NewGuid());
        public ValueTask<HomeProductivityActionResult> ApplyAsync(HomeProductivityContext context, HomeProductivityAction action,
            Func<HomeProductivityObject, HomeProductivityObject> sharedTransformation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            Transformed = sharedTransformation(source);
            return ValueTask.FromResult(new HomeProductivityActionResult(true, "Committed", "Test owner observation", context.Revision, [source.ObjectId])
            { ArtifactRevision = CommittedRevision, Outcome = HomeProductivityArtifactOutcome.Committed });
        }
    }
}
