using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Xunit;

namespace Haven.Application.Tests;

public sealed class DeveloperProjectRootOnlySetupIntentTests
{
    [Fact]
    public void Root_only_intent_round_trips_the_exact_four_metadata_purposes_and_identity_preimage()
    {
        var intent = RootOnly();
        Assert.Null(intent.Validate());
        var json = JsonSerializer.Serialize(intent);
        var recovered = Assert.IsType<DeveloperProjectSetupIntent>(JsonSerializer.Deserialize<DeveloperProjectSetupIntent>(json));
        Assert.Null(recovered.Validate());
        Assert.Equal(intent.Digest(), recovered.Digest());
        Assert.Equal(intent.OriginalRootIdentity, recovered.OriginalRootIdentity);
        Assert.NotEqual(intent.Digest(),
            (intent with { OriginalRootIdentity = intent.OriginalRootIdentity! with { Sha256 = new string('d', 64) } }).Digest());
        Assert.NotEqual(intent.Digest(), (intent with { OriginalSourceDigest = new string('e', 64) }).Digest());
    }

    [Fact]
    public void Root_only_intent_refuses_unbound_root_or_noncanonical_witness_metadata()
    {
        var intent = RootOnly();
        var root = intent.OriginalExistingProjectRoot!;
        var ready = intent.OriginalRootIdentity!;
        DeveloperProjectSetupIntent[] refused =
        [
            intent with { OriginalRootIdentity = null },
            intent with { OriginalRootIdentity = ready with { Algorithm = "path-only" } },
            intent with { OriginalRootIdentity = ready with { Sha256 = new string('A', 64) } },
            intent with { OriginalExistingProjectRoot = "relative-root" },
            intent with { OriginalExistingProjectRoot = Path.Combine(root, "..", "another") },
            intent with { OriginalExistingProjectRoot = Path.GetPathRoot(root) },
            intent with { OriginalSourceCaptureReference = "dev-source-capture:" + Guid.NewGuid().ToString("D") },
            intent with { OriginalSourceCaptureReference = DeveloperProjectSetupRootIdentity.RootReadReferencePrefix + Guid.Empty.ToString("D") },
            intent with { OriginalSourceDigest = new string('A', 64) },
            intent with { ProjectFolderId = intent.OriginalDestinationFolderId },
            intent with { ExpectedWorkspaceRevision = 1 }
        ];
        Assert.All(refused, candidate => Assert.NotNull(candidate.Validate()));
    }

    [Fact]
    public void Root_only_intent_refuses_manifest_copy_legacy_and_extra_effects()
    {
        var intent = RootOnly();
        var duplicate = intent.Steps[1] with { StepId = intent.Steps[0].StepId };
        var child = new DeveloperProjectSetupFolder(Guid.NewGuid(), intent.ProjectFolderId, "child");
        var file = new DeveloperProjectSetupFile(Guid.NewGuid(), intent.ProjectFolderId, Guid.NewGuid(),
            "demo.cui", 1, new string('a', 64), "synthetic");
        DeveloperProjectSetupIntent[] refused =
        [
            intent with { Folders = default },
            intent with { Files = default },
            intent with { Folders = [child] },
            intent with { Files = [file] },
            intent with { Steps = intent.Steps.SetItem(1, duplicate) },
            intent with { Steps = intent.Steps.SetItem(1, intent.Steps[1] with { FileId = file.FileId }) },
            intent with { Steps = intent.Steps.SetItem(2, intent.Steps[2] with { FolderId = intent.OriginalDestinationFolderId }) },
            intent with { Steps = intent.Steps.SetItem(0, intent.Steps[0] with { Kind = DeveloperProjectSetupStepKind.CreateProjectDirectory }) },
            intent with { Steps = intent.Steps.SetItem(1, intent.Steps[1] with { Kind = DeveloperProjectSetupStepKind.RegisterMaterialization }) },
            intent with { Steps = intent.Steps.SetItem(3, intent.Steps[3] with { Kind = DeveloperProjectSetupStepKind.SaveDevWorkspace }) },
            intent with { Steps = intent.Steps.Reverse().ToImmutableArray() },
            intent with { Steps = intent.Steps.Add(new(Guid.NewGuid(), DeveloperProjectSetupStepKind.PublishMaterializedFile, file.FileId, intent.ProjectFolderId)) }
        ];
        Assert.All(refused, candidate => Assert.NotNull(candidate.Validate()));
    }

    [Fact]
    public void Legacy_manifest_registration_retains_its_shape_and_distinct_validation()
    {
        var candidate = RootOnly();
        var folder = candidate.ProjectFolderId;
        var original = candidate with
        {
            Mode = DeveloperProjectSetupMode.RegisterExisting,
            OriginalSourceCaptureReference = "dev-source-capture:" + Guid.NewGuid().ToString("D"),
            OriginalRootIdentity = null,
            Steps =
            [
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.CreateProjectFolder, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.ObserveExistingProjectDirectory, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.RegisterProjectFolder, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.SaveDevWorkspace, null, folder)
            ]
        };
        Assert.Null(original.Validate());
        var oldJson = JsonSerializer.Serialize(original);
        Assert.DoesNotContain(nameof(DeveloperProjectSetupIntent.OriginalRootIdentity), oldJson);
        var recovered = Assert.IsType<DeveloperProjectSetupIntent>(JsonSerializer.Deserialize<DeveloperProjectSetupIntent>(oldJson));
        Assert.Null(recovered.Validate());
        Assert.Equal(original.Digest(), recovered.Digest());
        Assert.Equal(0, (int)DeveloperProjectSetupMode.CopyIntoFiles);
        Assert.Equal(1, (int)DeveloperProjectSetupMode.RegisterExisting);
        Assert.Equal(12, (int)DeveloperProjectSetupStepKind.RegisterExistingFileMetadata);
        Assert.NotNull((original with { Mode = DeveloperProjectSetupMode.CopyIntoFiles, OriginalExistingProjectRoot = null }).Validate());
        Assert.NotNull((original with { OriginalRootIdentity = candidate.OriginalRootIdentity }).Validate());
        Assert.NotNull((candidate with { Steps = original.Steps }).Validate());
    }

    [Fact]
    public void Raw_root_only_journal_shape_accepts_canonical_metadata_but_leaves_legacy_validation_to_its_owner()
    {
        Assert.True(DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(BuildRawCheckpoint()));
        using var legacy = JsonDocument.Parse("""{"Intent":{"Mode":1,"LegacyExtra":"unchanged"},"OuterExtra":true}""");
        Assert.False(DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(legacy.RootElement));
    }

    [Theory]
    [InlineData("\"Mode\":2,\"Mode\":1")]
    [InlineData("\"Mode\":1,\"Mode\":2")]
    [InlineData("\"mode\":2,\"Mode\":1")]
    [InlineData("\"Mode\":2.0")]
    [InlineData("\"Mode\":\"RegisterExistingRootOnly\"")]
    public void Raw_root_only_marker_cannot_be_shadowed_or_retyped_before_routing(string replacement)
    {
        var source = BuildRawCheckpoint().GetRawText().Replace("\"Mode\":2", replacement, StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(source);
        Assert.Throws<InvalidDataException>(() => DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(parsed.RootElement));
    }

    [Theory]
    [InlineData("Intent")]
    [InlineData("intent")]
    public void Raw_root_only_nested_intent_cannot_hide_behind_legacy_intent(string key)
    {
        var legacy = BuildRawCheckpoint().GetRawText().Replace("\"Mode\":2", "\"Mode\":1", StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse("{\"" + key + "\":{\"Mode\":2}," + legacy[1..]);
        Assert.Throws<InvalidDataException>(() => DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(parsed.RootElement));
    }

    [Fact]
    public void Raw_root_only_journal_rejects_missing_unknown_duplicate_nested_and_overbound_data()
    {
        Reject(node => node["Intent"]!.AsObject().Remove("OriginalRootIdentity"));
        Reject(node => node["Intent"]!["OriginalRootIdentity"]!["UncheckedPath"] = "/other/root");
        Reject(node => node["Intent"]!["OriginalActor"]!["ExtraAccountScope"] = "unreviewed");
        Reject(node => node["Intent"]!["Files"] = new JsonArray(new JsonObject { ["Bytes"] = "hidden" }));
        Reject(node => node["Intent"]!["Steps"] = null);
        Reject(node => node["Observations"]![0]!["State"] = (int)DeveloperProjectSetupStepState.Acknowledged);
        Reject(node => node["Intent"]!["OriginalExistingProjectRoot"] = "/" + new string('x', 17 * 1024));
        var repeated = BuildRawCheckpoint().GetRawText().Replace("\"Sha256\":", "\"Sha256\":\"shadowed\",\"Sha256\":", StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(repeated);
        Assert.Throws<InvalidDataException>(() => DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(parsed.RootElement));

        static void Reject(Action<JsonNode> change)
        {
            var root = JsonNode.Parse(BuildRawCheckpoint().GetRawText())!;
            change(root);
            Assert.Throws<InvalidDataException>(() =>
                DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(JsonSerializer.SerializeToElement(root)));
        }
    }

    private static JsonElement BuildRawCheckpoint()
    {
        var intent = RootOnly();
        var observations = intent.Steps.Select(step => new DeveloperProjectSetupStepObservation(
            step.StepId, DeveloperProjectSetupStepState.NotStarted, null, null, null)).ToImmutableArray();
        return JsonSerializer.SerializeToElement(new DeveloperProjectSetupCheckpoint(intent, 1, observations));
    }

    private static DeveloperProjectSetupIntent RootOnly()
    {
        var folder = Guid.NewGuid();
        return new(Guid.NewGuid(), new("synthetic-actor", Guid.NewGuid().ToString("D"), null, null, "synthetic-auth"),
            Guid.NewGuid(), new string('a', 64), Guid.NewGuid(), Guid.NewGuid().ToString("D"),
            DeveloperProjectSetupRootIdentity.RootReadReferencePrefix + Guid.NewGuid().ToString("D"), new string('b', 64),
            Guid.NewGuid(), 0, Guid.NewGuid(), Guid.NewGuid(), folder, "Synthetic root",
            [], [],
            [
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.ObserveRootOnlyExistingDirectory, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder, null, folder),
                new(Guid.NewGuid(), DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace, null, folder)
            ])
        {
            Mode = DeveloperProjectSetupMode.RegisterExistingRootOnly,
            OriginalExistingProjectRoot = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "synthetic-root"),
            OriginalRootIdentity = new(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1, new string('c', 64))
        };
    }
}
