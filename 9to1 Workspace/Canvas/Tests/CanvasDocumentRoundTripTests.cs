using Haven.Application;
using HavenOS.Files;
using Xunit;

namespace HavenOS.Apps.Canvas.Tests;

/// <summary>
/// Focused round-trip tests for the canonical Canvas document/artifact path.
/// Verifies create → save → reopen preserves identity, content, and revision state.
/// </summary>
public sealed class CanvasDocumentRoundTripTests
{
    [Fact]
    public async Task Create_save_reopen_preserves_artifact_identity_and_content()
    {
        var root = Path.Combine(Path.GetTempPath(), "canvas-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Guid.NewGuid();
            var owner = "local-profile:" + profile.ToString("D");
            var actor = new TestActorSource(new(owner, profile.ToString("D"), null, null, "fixture-auth-1"));
            var location = new FilesLocationId(Guid.NewGuid());
            var providerPath = Path.Combine(root, "drive.json");
            var provider = new DurableDriveProvider(providerPath, location, owner);
            var now = DateTimeOffset.UtcNow;
            var folder = new FilesOperation(new(Guid.NewGuid()), owner, HostedItemId.New(), null, null, "CreateFolder", null, null,
                FilesOperationState.Pending, now, now, null, null);
            Assert.True((await provider.MutateAsync(folder, "Canvases", default)).IsSuccess);
            var bindingsPath = Path.Combine(root, "bindings.json");
            var directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            Assert.True((await directories.RegisterProfileAsync(profile, folder.ItemId, "canvas", root)).IsSuccess);
            var authority = new TestFilesResolver(() => provider);
            var authorization = new ResourceAuthorizationService(actor, [authority]);
            var bridge = new CanvasFilesArtifactBridge(actor, current => current == actor.Actor ? provider : null, directories, authorization, () => true);

            // Create
            var artifact = CanvasArtifact.Create("Round-trip test canvas");
            var created = await bridge.CreateAsync(artifact);
            Assert.NotEqual(Guid.Empty, created.FileId.Value);
            Assert.NotNull(created.Revision);

            // Open immediately after create
            var opened = await bridge.OpenAsync(created.FileId);
            Assert.Equal(artifact.ArtifactId, opened.Artifact.ArtifactId);
            Assert.Equal(artifact.RevisionId, opened.Artifact.RevisionId);
            Assert.Equal("Round-trip test canvas", opened.Artifact.DisplayName);
            Assert.Equal(created.Revision.Id, opened.Revision.Id);
            Assert.Equal(created.Revision.Id, opened.CasRevisionId);

            // Simulate restart: recreate provider/directories/bridge from same persisted state
            provider = new DurableDriveProvider(providerPath, location, owner);
            directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            bridge = new CanvasFilesArtifactBridge(actor, _ => provider, directories, authorization, () => true);

            // Reopen after restart
            var reopened = await bridge.OpenAsync(created.FileId);
            Assert.Equal(artifact.ArtifactId, reopened.Artifact.ArtifactId);
            Assert.Equal(artifact.RevisionId, reopened.Artifact.RevisionId);
            Assert.Equal("Round-trip test canvas", reopened.Artifact.DisplayName);
            Assert.Equal(created.Revision.Id, reopened.Revision.Id);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Create_edit_save_reopen_preserves_edited_content()
    {
        var root = Path.Combine(Path.GetTempPath(), "canvas-roundtrip-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Guid.NewGuid();
            var owner = "local-profile:" + profile.ToString("D");
            var actor = new TestActorSource(new(owner, profile.ToString("D"), null, null, "fixture-auth-1"));
            var location = new FilesLocationId(Guid.NewGuid());
            var providerPath = Path.Combine(root, "drive.json");
            var provider = new DurableDriveProvider(providerPath, location, owner);
            var now = DateTimeOffset.UtcNow;
            var folder = new FilesOperation(new(Guid.NewGuid()), owner, HostedItemId.New(), null, null, "CreateFolder", null, null,
                FilesOperationState.Pending, now, now, null, null);
            Assert.True((await provider.MutateAsync(folder, "Canvases", default)).IsSuccess);
            var bindingsPath = Path.Combine(root, "bindings.json");
            var directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            Assert.True((await directories.RegisterProfileAsync(profile, folder.ItemId, "canvas", root)).IsSuccess);
            var authority = new TestFilesResolver(() => provider);
            var authorization = new ResourceAuthorizationService(actor, [authority]);
            var bridge = new CanvasFilesArtifactBridge(actor, current => current == actor.Actor ? provider : null, directories, authorization, () => true);

            // Create
            var artifact = CanvasArtifact.Create("Edit round-trip");
            var created = await bridge.CreateAsync(artifact);

            // Edit via session
            var session = new CanvasArtifactSession(artifact);
            Assert.True(session.RenameArtifact(
                new(artifact.RevisionId, Guid.NewGuid(), new(owner, "Fixture actor")),
                "Edited round-trip canvas").IsSuccess);
            var edited = session.GetArtifactSnapshot();

            // Save
            var saved = await bridge.SaveAsync(created.FileId, edited, created.Revision.Id);
            Assert.NotEqual(created.Revision.Id, saved.Id);

            // Simulate restart
            provider = new DurableDriveProvider(providerPath, location, owner);
            directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            bridge = new CanvasFilesArtifactBridge(actor, _ => provider, directories, authorization, () => true);

            // Reopen and verify edited content
            var reopened = await bridge.OpenAsync(created.FileId);
            Assert.Equal(artifact.ArtifactId, reopened.Artifact.ArtifactId);
            Assert.Equal("Edited round-trip canvas", reopened.Artifact.DisplayName);
            Assert.Equal(edited.RevisionId, reopened.Artifact.RevisionId);
            Assert.Equal(saved.Id, reopened.Revision.Id);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Multiple_artifacts_round_trip_independently()
    {
        var root = Path.Combine(Path.GetTempPath(), "canvas-roundtrip-multi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var profile = Guid.NewGuid();
            var owner = "local-profile:" + profile.ToString("D");
            var actor = new TestActorSource(new(owner, profile.ToString("D"), null, null, "fixture-auth-1"));
            var location = new FilesLocationId(Guid.NewGuid());
            var providerPath = Path.Combine(root, "drive.json");
            var provider = new DurableDriveProvider(providerPath, location, owner);
            var now = DateTimeOffset.UtcNow;
            var folder = new FilesOperation(new(Guid.NewGuid()), owner, HostedItemId.New(), null, null, "CreateFolder", null, null,
                FilesOperationState.Pending, now, now, null, null);
            Assert.True((await provider.MutateAsync(folder, "Canvases", default)).IsSuccess);
            var bindingsPath = Path.Combine(root, "bindings.json");
            var directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            Assert.True((await directories.RegisterProfileAsync(profile, folder.ItemId, "canvas", root)).IsSuccess);
            var authority = new TestFilesResolver(() => provider);
            var authorization = new ResourceAuthorizationService(actor, [authority]);
            var bridge = new CanvasFilesArtifactBridge(actor, current => current == actor.Actor ? provider : null, directories, authorization, () => true);

            var artifact1 = CanvasArtifact.Create("First canvas");
            var artifact2 = CanvasArtifact.Create("Second canvas");
            var created1 = await bridge.CreateAsync(artifact1);
            var created2 = await bridge.CreateAsync(artifact2);

            // Simulate restart
            provider = new DurableDriveProvider(providerPath, location, owner);
            directories = new FilesWorkspaceDirectoryResolver(bindingsPath, _ => null, id => id == profile ? provider : null);
            bridge = new CanvasFilesArtifactBridge(actor, _ => provider, directories, authorization, () => true);

            var reopened1 = await bridge.OpenAsync(created1.FileId);
            var reopened2 = await bridge.OpenAsync(created2.FileId);

            Assert.Equal(artifact1.ArtifactId, reopened1.Artifact.ArtifactId);
            Assert.Equal("First canvas", reopened1.Artifact.DisplayName);
            Assert.Equal(artifact2.ArtifactId, reopened2.Artifact.ArtifactId);
            Assert.Equal("Second canvas", reopened2.Artifact.DisplayName);
            Assert.NotEqual(reopened1.Artifact.ArtifactId, reopened2.Artifact.ArtifactId);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class TestActorSource(AuthenticatedResourceActor actor) : IAuthenticatedResourceActorSource
    {
        public AuthenticatedResourceActor Actor { get; set; } = actor;
        public ValueTask<AuthenticatedResourceActor?> GetCurrentAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult<AuthenticatedResourceActor?>(Actor);
    }

    private sealed class TestFilesResolver(Func<DurableDriveProvider> provider) : ICanonicalResourceAccessResolver
    {
        public string ResourceKind => "files.item";
        public async ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor,
            string actionId, ResourceScope scope, CancellationToken cancellationToken)
        {
            var result = await provider().GetAsync(new(Guid.Parse(scope.Id)), cancellationToken);
            var allowed = result.IsSuccess && result.Value!.OwnerPrincipalId == actor.ActorId
                && (result.Value.CurrentRevisionId?.ToString() ?? "uncommitted") == scope.Revision
                && (actionId, scope.Access) is ("canvas.file.open", ResourceAccess.Read) or ("canvas.file.save", ResourceAccess.Write) or ("canvas.file.create", ResourceAccess.Write);
            return new(allowed, allowed ? "Allowed" : "Denied", actor.ActorId, scope.Revision, actor.OrganisationId);
        }
    }
}
