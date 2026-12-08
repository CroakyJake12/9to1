using System.Collections.Immutable;
using System.Text.Json;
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
