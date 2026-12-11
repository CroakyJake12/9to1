using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Apps.Flow.Tests;

public sealed class FlowArtifactCodecTests
{
    // Deliberately selected by this fixture to exercise the existing whole-payload boundary
    // and Unicode cases. Production callers must supply their own resource-backed budget.
    private static readonly FlowArtifactByteBudget FixtureBudget = new(16 * 1024 * 1024,
        "This test fixture allows 16 MiB to exercise exact UTF-8 byte-count boundaries.");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void Blank_roundtrip_has_one_explicit_shared_paragraph_and_preserves_all_owner_identities()
    {
        var original = FlowArtifact.CreateBlank("First Flow");
        var source = Assert.Single(original.Content.Objects);
        var sourceRun = Assert.Single(HomeNotesSharedObjects.Read(source).Runs);
        var reopened = FlowArtifactCodec.Deserialize(FlowArtifactCodec.Serialize(original, FixtureBudget), FixtureBudget);
        var paragraph = Assert.Single(reopened.Content.Objects);
        var run = Assert.Single(HomeNotesSharedObjects.Read(paragraph).Runs);

        Assert.Equal("9to1.Flow", FlowArtifactCodec.CanonicalFormat);
        Assert.Equal(".9to1flow", FlowArtifactCodec.FileExtension); // New implementation choice; no OS association.
        Assert.Equal(original.ArtifactId, reopened.ArtifactId);
        Assert.Equal(original.RevisionId, reopened.RevisionId);
        Assert.Equal("First Flow", reopened.Title);
        Assert.Null(reopened.OwnerRevision.Sequence);
        Assert.Equal(reopened.RevisionId, reopened.OwnerRevision.VersionId);
        Assert.True(reopened.OwnerRevision.IsValid);
        Assert.Equal(source.ObjectId, paragraph.ObjectId);
        Assert.Equal("text.paragraph", paragraph.ObjectType);
        Assert.Equal(2, paragraph.SchemaVersion);
        Assert.Equal(sourceRun.Id, run.Id);
        Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Equal(string.Empty, run.Text);
        Assert.Equal(string.Empty, HomeNotesSharedObjects.Read(paragraph).PlainText);
        var rendered = new HomeProductivityEngine().RenderObject(paragraph);
        Assert.Equal(paragraph.ObjectId, Assert.Single(rendered.NotesBindings).ObjectId);
        Assert.Contains("spe.notes", rendered.CuiSource);
        var independent = FlowArtifact.CreateBlank("First Flow");
        Assert.NotEqual(original.ArtifactId, independent.ArtifactId);
        Assert.NotEqual(original.RevisionId, independent.RevisionId);
        Assert.NotEqual(source.ObjectId, Assert.Single(independent.Content.Objects).ObjectId);
        Assert.NotEqual(sourceRun.Id, Assert.Single(HomeNotesSharedObjects.Read(independent.Content.Objects[0]).Runs).Id);
    }

    [Theory]
    [InlineData("Revised text")]
    [InlineData("Café e\u0301 👩🏽‍💻 中文\nSecond line")]
    [InlineData("")]
    public void Canonical_shared_run_edit_roundtrips_without_flattening_siblings_or_unknown_data(string replacement)
    {
        var original = RichFlow();
        var source = Assert.Single(original.Content.Objects);
        var runs = HomeNotesSharedObjects.Read(source).Runs;
        var action = new HomeProductivityAction("text.run.text", 1, "text.paragraph", [source.ObjectId],
            JsonSerializer.SerializeToElement(new { runId = runs[1].Id, text = replacement }), 0)
        { ExpectedArtifactRevision = original.OwnerRevision };
        var transformed = new HomeNotesObjectHandler("text.paragraph").Transform(source, action);
        var nextRevision = Guid.NewGuid();
        var draft = new FlowArtifact(original.ArtifactId, nextRevision, original.Title,
            original.Content with { Objects = [transformed] }, original.Extensions);
        var reopened = FlowArtifactCodec.Deserialize(FlowArtifactCodec.Serialize(draft, FixtureBudget), FixtureBudget);
        var paragraph = Assert.Single(reopened.Content.Objects);
        var block = HomeNotesSharedObjects.Read(paragraph);

        Assert.Equal(original.ArtifactId, reopened.ArtifactId);
        Assert.Equal(nextRevision, reopened.RevisionId);
        Assert.Equal(runs.Select(run => run.Id), block.Runs.Select(run => run.Id));
        Assert.Equal("Before " + replacement + " after", block.PlainText);
        Assert.Equal("Before ", block.Runs[0].Text);
        Assert.Equal(" after", block.Runs[2].Text);
        Assert.True(block.Runs[1].Bold);
        Assert.True(block.Runs[1].Italic);
        Assert.True(block.Runs[1].Underline);
        Assert.Equal("Authored font", block.Runs[1].FontFamily);
        Assert.Equal(18d, block.Runs[1].FontSize);
        Assert.Equal("keep-run", paragraph.Content.GetProperty("Runs")[1].GetProperty("FutureRun").GetString());
        Assert.Equal("keep-paragraph", paragraph.Content.GetProperty("FutureParagraph").GetString());
        Assert.Equal("keep-object", paragraph.Extensions!["futureObject"].GetString());
        Assert.Equal("keep-bundle", reopened.Content.Extensions!["futureBundle"].GetString());
        Assert.Equal("keep-envelope", reopened.Extensions["futureEnvelope"].GetString());
        Assert.True(JsonElement.DeepEquals(source.Formatting, paragraph.Formatting));
        Assert.True(JsonElement.DeepEquals(source.Layout, paragraph.Layout));
        Assert.True(JsonElement.DeepEquals(source.Accessibility, paragraph.Accessibility));
        Assert.Equal(source.AssetReferences, paragraph.AssetReferences);
        Assert.Equal("Before old after", HomeNotesSharedObjects.Read(source).PlainText);
        Assert.Equal("old", HomeNotesSharedObjects.Read(source).Runs[1].Text);
    }

    [Theory]
    [InlineData("future.object", 1)]
    [InlineData("text.paragraph", 99)]
    public void Unsupported_object_payload_is_retained_opaque_without_claiming_shared_render_support(string type, int version)
    {
        var root = NativeNode();
        var source = root["content"]!["objects"]![0]!.AsObject();
        source["objectType"] = type; source["schemaVersion"] = version;
        source["content"] = JsonNode.Parse("{\"FutureChildren\":[{\"Id\":\"not-an-interpreted-notes-id\",\"value\":123}],\"asset\":\"future:ref\"}");
        source["futureEnvelope"] = JsonNode.Parse("{\"mode\":\"retain\"}");
        var encoded = Encode(root);
        var reopened = FlowArtifactCodec.Deserialize(encoded, FixtureBudget);
        var retained = Assert.Single(reopened.Content.Objects);
        var roundtrip = JsonNode.Parse(FlowArtifactCodec.Serialize(reopened, FixtureBudget))!;

        Assert.Equal(type, retained.ObjectType);
        Assert.Equal(version, retained.SchemaVersion);
        Assert.True(JsonNode.DeepEquals(source, roundtrip["content"]!["objects"]![0]));
        Assert.Throws<NotSupportedException>(() => new HomeProductivityEngine().RenderObject(retained));
        Assert.Equal(encoded, Encode(root));
    }

    [Fact]
    public void Snapshot_owns_mutable_collections_styles_extensions_and_disposed_JSON_documents()
    {
        var seed = FlowArtifact.CreateBlank();
        var objectAssets = new List<string> { "asset:original" };
        var bundleAssets = new List<string> { "asset:original" };
        var styleDependencies = new List<string>();
        FlowArtifact captured;
        using (var document = JsonDocument.Parse("{\"retained\":\"yes\"}"))
        {
            var value = document.RootElement;
            var objectExtensions = new Dictionary<string, JsonElement> { ["futureObject"] = value };
            var bundleExtensions = new Dictionary<string, JsonElement> { ["futureBundle"] = value };
            var envelopeExtensions = new Dictionary<string, JsonElement> { ["futureEnvelope"] = value };
            var objects = new List<HomeProductivityObject> { seed.Content.Objects[0] with
            { AssetReferences = objectAssets, Formatting = value, Extensions = objectExtensions } };
            var styles = new List<HomeProductivityStyle>
            { new("body", 1, "Body", "shared", value, value) { BasedOnStyleIds = styleDependencies } };
            captured = new(seed.ArtifactId, seed.RevisionId, seed.Title,
                new(1, objects, styles, bundleAssets, value, value) { Extensions = bundleExtensions }, envelopeExtensions);
            objects.Clear(); styles.Clear(); objectAssets[0] = "asset:changed"; bundleAssets.Clear();
            styleDependencies.Add("changed"); objectExtensions.Clear(); bundleExtensions.Clear(); envelopeExtensions.Clear();
        }
        var reopened = FlowArtifactCodec.Deserialize(FlowArtifactCodec.Serialize(captured, FixtureBudget), FixtureBudget);
        Assert.Equal("asset:original", Assert.Single(Assert.Single(reopened.Content.Objects).AssetReferences));
        Assert.Equal("asset:original", Assert.Single(reopened.Content.AssetReferences));
        Assert.Empty(Assert.Single(reopened.Content.Styles).BasedOnStyleIds);
        Assert.Equal("yes", reopened.Content.Styles[0].Properties.GetProperty("retained").GetString());
        Assert.Equal("yes", reopened.Content.Styles[0].AppExtensions!.Value.GetProperty("retained").GetString());
        Assert.Equal("yes", reopened.Content.Objects[0].Extensions!["futureObject"].GetProperty("retained").GetString());
        Assert.Equal("yes", reopened.Content.Extensions!["futureBundle"].GetProperty("retained").GetString());
        Assert.Equal("yes", reopened.Extensions["futureEnvelope"].GetProperty("retained").GetString());
    }

    [Fact]
    public void Input_and_output_byte_arrays_do_not_retain_mutable_ownership_of_the_document()
    {
        var artifact = RichFlow();
        var input = FlowArtifactCodec.Serialize(artifact, FixtureBudget);
        var expected = input.ToArray();
        var reopened = FlowArtifactCodec.Deserialize(input, FixtureBudget);
        Array.Fill(input, (byte)0);
        Assert.Equal(expected, FlowArtifactCodec.Serialize(reopened, FixtureBudget));
        Assert.Equal(expected, FlowArtifactCodec.Serialize(artifact, FixtureBudget));
    }

    [Theory]
    [InlineData("format", "other.Flow", FlowArtifactFormatError.UnsupportedFormat)]
    [InlineData("schemaVersion", "2", FlowArtifactFormatError.UnsupportedVersion)]
    [InlineData("schemaVersion", "0", FlowArtifactFormatError.UnsupportedVersion)]
    [InlineData("schemaVersion", "-1", FlowArtifactFormatError.UnsupportedVersion)]
    public void Foreign_or_future_envelopes_are_refused_without_repair(string field, string replacement, FlowArtifactFormatError code)
    {
        var root = NativeNode();
        root[field] = field == "format" ? JsonValue.Create(replacement) : JsonValue.Create(int.Parse(replacement));
        AssertRejected(Encode(root), code);
    }

    [Theory]
    [InlineData("artifactId")]
    [InlineData("revisionId")]
    [InlineData("title")]
    [InlineData("content")]
    public void Missing_document_fields_are_not_defaulted_or_given_new_identities(string field)
    {
        var root = NativeNode(); root.Remove(field);
        AssertRejected(Encode(root), FlowArtifactFormatError.InvalidDocument);
    }

    [Theory]
    [InlineData("empty-artifact")]
    [InlineData("empty-revision")]
    [InlineData("duplicate-object")]
    [InlineData("missing-object")]
    [InlineData("duplicate-run")]
    [InlineData("missing-run")]
    [InlineData("mismatched-paragraph")]
    public void Ambiguous_or_missing_canonical_identities_never_generate_a_repaired_document(string fault)
    {
        var root = NativeNode();
        var objects = root["content"]!["objects"]!.AsArray();
        var paragraph = objects[0]!.AsObject();
        var runs = paragraph["content"]!["Runs"]!.AsArray();
        switch (fault)
        {
            case "empty-artifact": root["artifactId"] = Guid.Empty; break;
            case "empty-revision": root["revisionId"] = Guid.Empty; break;
            case "duplicate-object": objects.Add(paragraph.DeepClone()); break;
            case "missing-object": paragraph.Remove("objectId"); break;
            case "duplicate-run": runs.Add(runs[0]!.DeepClone()); break;
            case "missing-run": runs[0]!.AsObject().Remove("Id"); break;
            case "mismatched-paragraph": paragraph["content"]!["Id"] = Guid.NewGuid(); break;
            default: throw new InvalidOperationException();
        }
        AssertRejected(Encode(root), FlowArtifactFormatError.InvalidDocument);
    }

    [Theory]
    [InlineData("envelope")]
    [InlineData("bundle")]
    [InlineData("object")]
    [InlineData("run")]
    [InlineData("unknown")]
    public void Duplicate_properties_and_case_aliases_are_rejected_in_every_payload_layer(string layer)
    {
        var json = Encoding.UTF8.GetString(FlowArtifactCodec.Serialize(FlowArtifact.CreateBlank(), FixtureBudget));
        json = layer switch
        {
            "envelope" => json.Replace("\"title\":", "\"TITLE\":\"earlier\",\"title\":", StringComparison.Ordinal),
            "bundle" => json.Replace("\"formatVersion\":", "\"FormatVersion\":1,\"formatVersion\":", StringComparison.Ordinal),
            "object" => json.Replace("\"objectId\":", "\"ObjectID\":\"earlier\",\"objectId\":", StringComparison.Ordinal),
            "run" => json.Replace("\"Runs\":[{", "\"Runs\":[{\"iD\":\"earlier\",", StringComparison.Ordinal),
            "unknown" => json[..^1] + ",\"future\":{\"value\":1,\"value\":2}}",
            _ => throw new InvalidOperationException()
        };
        AssertRejected(Encoding.UTF8.GetBytes(json), FlowArtifactFormatError.InvalidDocument);
    }

    [Theory]
    [InlineData("objects")]
    [InlineData("styles")]
    [InlineData("assetReferences")]
    [InlineData("accessibility")]
    public void Invalid_shared_collection_or_metadata_shape_is_refused(string field)
    {
        var root = NativeNode(); root["content"]![field] = null;
        AssertRejected(Encode(root), FlowArtifactFormatError.InvalidDocument);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unsupported_strict_style_metadata_is_not_silently_discarded(bool nestedSource)
    {
        var root = NativeNode();
        var style = new JsonObject { ["styleId"] = "body", ["version"] = 1, ["displayName"] = "Body",
            ["scope"] = "shared", ["properties"] = new JsonObject() };
        if (nestedSource)
            style["source"] = new JsonObject { ["appId"] = "write", ["artifactId"] = "original", ["fileId"] = Guid.NewGuid(),
                ["filesRevisionId"] = Guid.NewGuid(), ["owningRevision"] = "original-revision", ["futureSource"] = true };
        else style["futureStyle"] = true;
        root["content"]!["styles"] = new JsonArray(style);
        AssertRejected(Encode(root), FlowArtifactFormatError.InvalidDocument);
    }

    [Fact]
    public void Future_shared_bundle_version_is_refused_without_downgrading_it()
    {
        var root = NativeNode(); root["content"]!["formatVersion"] = 2;
        AssertRejected(Encode(root), FlowArtifactFormatError.InvalidDocument);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{} {}")]
    public void Malformed_or_non_document_JSON_is_refused(string json) => AssertRejected(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Invalid_UTF8_and_unpaired_surrogates_cannot_be_normalised_into_different_text()
    {
        var json = Encoding.UTF8.GetString(FlowArtifactCodec.Serialize(FlowArtifact.CreateBlank(), FixtureBudget));
        var bytes = Encoding.UTF8.GetBytes(json);
        bytes[json.IndexOf("Untitled Flow", StringComparison.Ordinal)] = 0xff;
        AssertRejected(bytes, FlowArtifactFormatError.InvalidJson);
        AssertRejected(Encoding.UTF8.GetBytes(json.Replace("Untitled Flow", "\\uD800", StringComparison.Ordinal)));
        var invalid = FlowArtifact.CreateBlank("\uD800");
        Assert.Equal(FlowArtifactFormatError.InvalidDocument, Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Serialize(invalid, FixtureBudget)).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Input_bound_counts_the_whole_actual_UTF8_payload_including_trailing_whitespace(bool oversized)
    {
        var artifact = FlowArtifact.CreateBlank();
        var json = FlowArtifactCodec.Serialize(artifact, FixtureBudget);
        var input = new byte[FixtureBudget.MaximumBytes + (oversized ? 1 : 0)];
        Array.Fill(input, (byte)' '); json.CopyTo(input, 0);
        if (oversized) AssertRejected(input, FlowArtifactFormatError.TooLarge);
        else Assert.Equal(artifact.ArtifactId, FlowArtifactCodec.Deserialize(input, FixtureBudget).ArtifactId);
    }

    [Fact]
    public void Both_directions_bound_actual_UTF8_bytes_instead_of_character_count()
    {
        var title = new string('界', FixtureBudget.MaximumBytes / 3 + 1);
        Assert.True(title.Length < FixtureBudget.MaximumBytes);
        var artifact = FlowArtifact.CreateBlank(title);
        Assert.Equal(FlowArtifactFormatError.TooLarge, Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Serialize(artifact, FixtureBudget)).Code);
        var json = Encoding.UTF8.GetString(FlowArtifactCodec.Serialize(FlowArtifact.CreateBlank(), FixtureBudget));
        var input = Encoding.UTF8.GetBytes(json.Replace("Untitled Flow", title, StringComparison.Ordinal));
        Assert.True(input.Length > FixtureBudget.MaximumBytes);
        AssertRejected(input, FlowArtifactFormatError.TooLarge);
        Assert.Equal(title, artifact.Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_owner_budget_changes_admission_without_changing_the_same_native_payload_or_source(bool reading)
    {
        var original = RichFlow();
        var bytes = FlowArtifactCodec.Serialize(original, FixtureBudget);
        var unchanged = bytes.ToArray();
        var small = new FlowArtifactByteBudget(bytes.Length - 1, "The selected owner only reserves this smaller transfer buffer.");
        var exact = new FlowArtifactByteBudget(bytes.Length, "The selected owner reserves this complete payload and its decoded processing resources.");
        var roomy = new FlowArtifactByteBudget(bytes.Length + 128, "A different owner reserves a larger processing budget.");

        var error = reading
            ? Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Deserialize(bytes, small))
            : Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Serialize(original, small));
        Assert.Equal(FlowArtifactFormatError.TooLarge, error.Code);
        Assert.Contains(small.MaximumBytes.ToString(), error.Message);
        Assert.Contains(small.Reason, error.Message);
        var reopened = FlowArtifactCodec.Deserialize(bytes, exact);
        Assert.Equal(original.ArtifactId, reopened.ArtifactId);
        Assert.Equal(original.RevisionId, reopened.RevisionId);
        Assert.Equal(unchanged, FlowArtifactCodec.Serialize(reopened, exact));
        Assert.Equal(unchanged, FlowArtifactCodec.Serialize(original, roomy));
        Assert.Equal(unchanged, bytes);
        Assert.Equal(unchanged, FlowArtifactCodec.Serialize(original, FixtureBudget));
        Assert.Equal("Before old after", HomeNotesSharedObjects.Read(original.Content.Objects[0]).PlainText);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_owner_budget_requires_a_positive_byte_limit(int maximumBytes)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new FlowArtifactByteBudget(maximumBytes, "Explicit resource contract."));
        Assert.Equal("maximumBytes", error.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void An_owner_budget_requires_a_nonblank_resource_reason(string? reason)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => new FlowArtifactByteBudget(1, reason!));
        Assert.Equal("reason", error.ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_codec_direction_requires_an_explicit_budget(bool reading)
    {
        var original = RichFlow();
        var bytes = FlowArtifactCodec.Serialize(original, FixtureBudget);
        if (reading) Assert.Throws<ArgumentNullException>(() => FlowArtifactCodec.Deserialize(bytes, null!));
        else Assert.Throws<ArgumentNullException>(() => FlowArtifactCodec.Serialize(original, null!));
        Assert.Equal(bytes, FlowArtifactCodec.Serialize(original, FixtureBudget));
    }

    [Fact]
    public void Excessive_nesting_is_refused_before_recursive_semantic_admission()
    {
        var json = Encoding.UTF8.GetString(FlowArtifactCodec.Serialize(FlowArtifact.CreateBlank(), FixtureBudget));
        var nested = new string('[', FlowArtifactCodec.MaximumDepth + 1) + "0" + new string(']', FlowArtifactCodec.MaximumDepth + 1);
        AssertRejected(Encoding.UTF8.GetBytes(json[..^1] + ",\"future\":" + nested + "}"), FlowArtifactFormatError.InvalidJson);
    }

    [Theory]
    [InlineData("envelope")]
    [InlineData("bundle")]
    [InlineData("object")]
    public void Caller_extension_collisions_are_not_encoded_as_ambiguous_native_fields(string layer)
    {
        var seed = FlowArtifact.CreateBlank();
        var extensions = new Dictionary<string, JsonElement> { [layer == "envelope" ? "TITLE" : layer == "bundle" ? "Objects" : "ObjectId"] = JsonSerializer.SerializeToElement("collision") };
        var bundle = layer == "bundle" ? seed.Content with { Extensions = extensions } : layer == "object"
            ? seed.Content with { Objects = [seed.Content.Objects[0] with { Extensions = extensions }] } : seed.Content;
        var artifact = new FlowArtifact(seed.ArtifactId, seed.RevisionId, seed.Title, bundle, layer == "envelope" ? extensions : null);
        Assert.Equal(FlowArtifactFormatError.InvalidDocument, Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Serialize(artifact, FixtureBudget)).Code);
        Assert.Equal("collision", Assert.Single(extensions).Value.GetString());
    }

    private static JsonObject NativeNode() => JsonNode.Parse(FlowArtifactCodec.Serialize(FlowArtifact.CreateBlank(), FixtureBudget))!.AsObject();
    private static byte[] Encode(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString(JsonOptions));

    private static void AssertRejected(byte[] bytes, FlowArtifactFormatError? code = null)
    {
        var originalHash = SHA256.HashData(bytes);
        var error = Assert.Throws<FlowArtifactFormatException>(() => FlowArtifactCodec.Deserialize(bytes, FixtureBudget));
        if (code is { } expected) Assert.Equal(expected, error.Code);
        Assert.Equal(originalHash, SHA256.HashData(bytes));
    }


    [Fact]
    public void Artifact_block_transforms_insert_move_and_duplicate_preserve_identity_and_roundtrip()
    {
        var blank = FlowArtifact.CreateBlank("Blocks");
        var firstId = blank.Content.Objects[0].ObjectId;
        var inserted = blank.WithInsertedParagraph(firstId, "Inserted para");
        Assert.Equal(2, inserted.Content.Objects.Count);
        Assert.Equal(firstId, inserted.Content.Objects[0].ObjectId);
        Assert.Equal("Inserted para", HomeNotesSharedObjects.Read(inserted.Content.Objects[1]).PlainText);
        Assert.NotEqual(blank.RevisionId, inserted.RevisionId);

        var moved = inserted.WithMovedObject(inserted.Content.Objects[1].ObjectId, 0);
        Assert.Equal("Inserted para", HomeNotesSharedObjects.Read(moved.Content.Objects[0]).PlainText);
        Assert.Equal(inserted.Content.Objects[1].ObjectId, moved.Content.Objects[0].ObjectId);

        var duplicated = moved.WithDuplicatedObject(moved.Content.Objects[0].ObjectId);
        Assert.Equal(3, duplicated.Content.Objects.Count);
        var originalRun = Assert.Single(HomeNotesSharedObjects.Read(duplicated.Content.Objects[0]).Runs);
        var copyRun = Assert.Single(HomeNotesSharedObjects.Read(duplicated.Content.Objects[1]).Runs);
        Assert.NotEqual(originalRun.Id, copyRun.Id);
        Assert.Equal("Inserted para", copyRun.Text);
        Assert.NotEqual(duplicated.Content.Objects[0].ObjectId, duplicated.Content.Objects[1].ObjectId);

        // Transformed artifacts still round-trip through the strict codec.
        var bytes = FlowArtifactCodec.Serialize(duplicated, FixtureBudget);
        var restored = FlowArtifactCodec.Deserialize(bytes, FixtureBudget);
        Assert.Equal(3, restored.Content.Objects.Count);
        Assert.Equal("Inserted para", HomeNotesSharedObjects.Read(restored.Content.Objects[1]).PlainText);
    }


    [Fact]
    public void Artifact_source_placement_insert_and_policy_roundtrip()
    {
        var blank = FlowArtifact.CreateBlank("Placements");
        var source = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph, StyleId = string.Empty, PlainText = "Source section",
            Runs = [new NotesTextRun { Text = "Source section" }]
        });
        var placed = blank.WithInsertedObject(source, blank.Content.Objects[0].ObjectId)
            .WithPlacement(source.ObjectId, live: false, widthMode: "Full width", spaceBefore: 8, spaceAfter: 4);
        Assert.Equal(2, placed.Content.Objects.Count);
        Assert.Equal("Pinned", placed.PlacementPolicy(source.ObjectId));
        var live = placed.WithPlacement(source.ObjectId, live: true);
        Assert.Equal("Live", live.PlacementPolicy(source.ObjectId));
        // Placement policy lives on the placement, not the canonical source object.
        Assert.False(source.Extensions?.ContainsKey("flow.placement") ?? false);
        var bytes = FlowArtifactCodec.Serialize(live, FixtureBudget);
        var restored = FlowArtifactCodec.Deserialize(bytes, FixtureBudget);
        Assert.Equal("Live", restored.PlacementPolicy(source.ObjectId));
    }


    [Fact]
    public void Artifact_replaced_objects_preserve_placement_stamp()
    {
        var blank = FlowArtifact.CreateBlank("Refresh");
        var source = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph, StyleId = string.Empty, PlainText = "Old source",
            Runs = [new NotesTextRun { Text = "Old source" }]
        });
        var placed = blank.WithInsertedObject(source, blank.Content.Objects[0].ObjectId)
            .WithPlacement(source.ObjectId, live: true);
        var freshBlock = HomeNotesSharedObjects.Read(placed.Content.Objects[1]);
        freshBlock.PlainText = "New source";
        var fresh = HomeNotesSharedObjects.Project(freshBlock) with { ObjectId = source.ObjectId };
        var refreshed = placed.WithReplacedObjects([fresh]);
        Assert.Equal("Live", refreshed.PlacementPolicy(source.ObjectId));
        Assert.Equal("New source", HomeNotesSharedObjects.Read(refreshed.Content.Objects[1]).PlainText);
    }


    [Fact]
    public void Artifact_caption_and_source_replacement_preserve_placement_policy()
    {
        var blank = FlowArtifact.CreateBlank("Captions");
        var source = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph, StyleId = string.Empty, PlainText = "Original source",
            Runs = [new NotesTextRun { Text = "Original source" }]
        });
        var placed = blank.WithInsertedObject(source, blank.Content.Objects[0].ObjectId)
            .WithPlacement(source.ObjectId, live: true)
            .WithCaption(source.ObjectId, "Figure 1: original");
        Assert.Equal("Figure 1: original", placed.CaptionOf(source.ObjectId));
        var fresh = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph, StyleId = string.Empty, PlainText = "Replacement source",
            Runs = [new NotesTextRun { Text = "Replacement source" }]
        });
        var changed = placed.WithSourceReplacement(source.ObjectId, fresh);
        Assert.Equal("Live", changed.PlacementPolicy(fresh.ObjectId));
        Assert.Equal("Replacement source", HomeNotesSharedObjects.Read(changed.Content.Objects[1]).PlainText);
        Assert.Equal(placed.Content.Objects[0].ObjectId, changed.Content.Objects[0].ObjectId);
    }

    private static FlowArtifact RichFlow()
    {
        var block = new NotesBlock
        {
            StyleId = string.Empty, PlainText = "Before old after",
            Runs = [new() { Text = "Before " }, new() { Text = "old", Bold = true, Italic = true,
                Underline = true, FontFamily = "Authored font", FontSize = 18 }, new() { Text = " after" }]
        };
        var projected = HomeNotesSharedObjects.Project(block);
        var content = JsonNode.Parse(projected.Content.GetRawText())!.AsObject();
        content["FutureParagraph"] = "keep-paragraph"; content["Runs"]![1]!["FutureRun"] = "keep-run";
        var paragraph = projected with
        {
            Content = JsonSerializer.SerializeToElement(content),
            Formatting = JsonSerializer.SerializeToElement(new { futureFormat = "retained" }),
            Layout = JsonSerializer.SerializeToElement(new { futureLayout = 12 }),
            Accessibility = JsonSerializer.SerializeToElement(new { description = "Original paragraph" }),
            AssetReferences = ["asset:original"],
            Extensions = new Dictionary<string, JsonElement> { ["futureObject"] = JsonSerializer.SerializeToElement("keep-object") }
        };
        var empty = JsonSerializer.SerializeToElement(new { });
        var bundle = new HomeProductivityObjectBundle(1, [paragraph], [], paragraph.AssetReferences, empty, empty)
        { Extensions = new Dictionary<string, JsonElement> { ["futureBundle"] = JsonSerializer.SerializeToElement("keep-bundle") } };
        return new(Guid.NewGuid(), Guid.NewGuid(), "Rich Flow", bundle,
            new Dictionary<string, JsonElement> { ["futureEnvelope"] = JsonSerializer.SerializeToElement("keep-envelope") });
    }
}
