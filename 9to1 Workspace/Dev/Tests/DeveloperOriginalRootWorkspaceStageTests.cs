using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperOriginalRootWorkspaceStageTests
{
    [Fact]
    public async Task Hidden_stage_keeps_exact_Dev_bytes_while_normal_open_and_list_remain_absent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-root-workspace-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new FileDeveloperWorkspaceStore(directory);
            var root = Directory.CreateDirectory(Path.Combine(directory, "disposable-project")).FullName;
            var token = CancellationToken.None;
            var profile = Guid.NewGuid();
            var folder = Guid.NewGuid();
            var nativeHash = new string('a', 64);
            var intent = new DeveloperProjectSetupIntent(Guid.NewGuid(), new("local-profile:" + profile.ToString("D"),
                profile.ToString("D"), null, null, "fixture-auth"), Guid.NewGuid(), nativeHash, Guid.NewGuid(),
                Guid.NewGuid().ToString("D"), DeveloperProjectSetupRootIdentity.RootReadReferencePrefix + Guid.NewGuid().ToString("D"),
                nativeHash, Guid.NewGuid(), 0, Guid.NewGuid(), Guid.NewGuid(), folder, "Private root",
                [], [], new[]
                {
                    DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder,
                    DeveloperProjectSetupStepKind.ObserveRootOnlyExistingDirectory,
                    DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder,
                    DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace
                }.Select(kind => new DeveloperProjectSetupStep(Guid.NewGuid(), kind, FolderId: folder)).ToImmutableArray())
            {
                Mode = DeveloperProjectSetupMode.RegisterExistingRootOnly,
                OriginalExistingProjectRoot = root,
                OriginalRootIdentity = new(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1, nativeHash)
            };
            Assert.Null(intent.Validate());
            var shape = new DeveloperProjectSetupCheckpoint(intent, 5, [
                new(intent.Steps[0].StepId, DeveloperProjectSetupStepState.Acknowledged, "fixture-folder", nativeHash, null),
                new(intent.Steps[1].StepId, DeveloperProjectSetupStepState.Acknowledged, intent.OriginalSourceCaptureReference, nativeHash, null),
                new(intent.Steps[2].StepId, DeveloperProjectSetupStepState.Acknowledged,
                    "dev-original-root-binding:" + intent.Steps[2].StepId.ToString("N"), nativeHash, null),
                new(intent.Steps[3].StepId, DeveloperProjectSetupStepState.NotStarted, null, null, null)
            ]);
            // This exact storage fixture uses a controlled guard, never Home or native bind authority.
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.StageOriginalRootWorkspaceDocumentAsync(
                shape, _ => ValueTask.FromResult(false), token));
            Assert.False(Directory.Exists(store.OriginalWorkspaceMetadataDirectory));
            var guards = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.StageOriginalRootWorkspaceDocumentAsync(
                shape, _ => ValueTask.FromResult(++guards < 3), token));
            Assert.Equal(3, guards); // after the original staged bytes are flushed, before rename
            Assert.Empty(Directory.GetFiles(store.OriginalWorkspaceMetadataDirectory, "*.root-pending"));

            var stage = await store.StageOriginalRootWorkspaceDocumentAsync(shape, _ => ValueTask.FromResult(true), token);
            await store.VerifyOriginalRootWorkspaceStageAsync(stage, token);
            var path = Assert.Single(Directory.GetFiles(store.OriginalWorkspaceMetadataDirectory, "*.root-pending"));
            var bytes = await File.ReadAllBytesAsync(path, token);
            Assert.Equal(stage.DocumentSha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            Assert.Equal(intent.SetupId, stage.SetupId);
            Assert.Throws<UnauthorizedAccessException>(() => { _ = store.EncodeOriginalRootWorkspaceForActivation(shape, bytes); });
            var done = new DeveloperProjectSetupCheckpoint(intent, 7, shape.Observations.SetItem(3,
                new(intent.Steps[3].StepId, DeveloperProjectSetupStepState.Acknowledged,
                    "dev-original-root-workspace:" + intent.Steps[3].StepId.ToString("N"), stage.DocumentSha256, null)));
            var active = store.EncodeOriginalRootWorkspaceForActivation(done, bytes);
            using var parsed = JsonDocument.Parse(active);
            var ordinary = parsed.RootElement;
            Assert.Equal(1, ordinary.GetProperty("schemaVersion").GetInt32());
            Assert.False(ordinary.TryGetProperty("intent", out _));
            Assert.False(ordinary.TryGetProperty("stagedBinding", out _));
            var actualWorkspace = ordinary.GetProperty("workspace");
            Assert.Equal(intent.WorkspaceId, actualWorkspace.GetProperty("workspaceId").GetGuid());
            var actualRoot = Assert.Single(actualWorkspace.GetProperty("roots").EnumerateArray());
            Assert.Equal(intent.RootId, actualRoot.GetProperty("rootId").GetGuid());
            Assert.Equal(root, actualRoot.GetProperty("location").GetString());
            var actualProject = Assert.Single(actualWorkspace.GetProperty("projects").EnumerateArray());
            Assert.Equal(intent.ProjectId, actualProject.GetProperty("projectId").GetGuid());
            Assert.Throws<UnauthorizedAccessException>(() => { _ = store.EncodeOriginalRootWorkspaceForActivation(done, bytes[..^1]); });

            // A substituted staged project does not become canonical even when a
            // fixture pairs the forged bytes with a matching bare checksum.
            var alternate = JsonNode.Parse(bytes)!;
            alternate["workspace"]!["projects"]![0]!["name"] = "Substituted";
            var alternateBytes = JsonSerializer.SerializeToUtf8Bytes(alternate);
            var alternateReceipt = done.Observations[3] with
            { OriginalOutcomeDigest = Convert.ToHexString(SHA256.HashData(alternateBytes)).ToLowerInvariant() };
            var alternateDone = done with { Observations = done.Observations.SetItem(3, alternateReceipt) };
            Assert.Throws<InvalidDataException>(() => { _ = store.EncodeOriginalRootWorkspaceForActivation(alternateDone, alternateBytes); });
            var reader = new ControlledPublication();
            var cold = new FileDeveloperWorkspaceStore(directory, () => reader);
            Assert.False((await cold.GetAsync(intent.WorkspaceId, token)).Succeeded);
            Assert.Empty((await cold.ListAsync(token)).Value!);
            var marker = new DeveloperRootPublication(intent.SetupId, intent.WorkspaceId, intent.ProjectId, intent.RootId,
                profile, intent.OriginalFilesStoreId, intent.ProjectFolderId, root, nativeHash, intent.Digest(),
                done.Observations[2].OriginalOutcomeDigest!, stage.DocumentSha256,
                Convert.ToHexString(SHA256.HashData(active)).ToLowerInvariant());
            reader.Marker = marker with { OrdinaryWorkspaceSha256 = nativeHash };
            Assert.False((await cold.GetAsync(intent.WorkspaceId, token)).Succeeded);
            reader.Marker = marker;
            var reopened = (await cold.GetAsync(intent.WorkspaceId, token)).Value!;
            Assert.Equal(intent.WorkspaceId, reopened.WorkspaceId);
            Assert.Equal(intent.ProjectId, Assert.Single(reopened.Projects).ProjectId);
            Assert.Equal(root, Assert.Single(reopened.Roots).Location);
            Assert.Equal(intent.WorkspaceId, Assert.Single((await cold.ListAsync(token)).Value!).WorkspaceId);
            reader.Marker = null;
            Assert.False((await cold.GetAsync(intent.WorkspaceId, token)).Succeeded);
            Assert.Empty((await cold.ListAsync(token)).Value!);


            Assert.False((await store.GetAsync(intent.WorkspaceId, token)).Succeeded);
            Assert.Empty((await store.ListAsync(token)).Value!);
            var unaffiliated = new FileDeveloperWorkspaceStore(directory);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => unaffiliated.VerifyOriginalRootWorkspaceStageAsync(stage, token));
            await Assert.ThrowsAsync<IOException>(() => store.StageOriginalRootWorkspaceDocumentAsync(shape,
                _ => ValueTask.FromResult(true), token));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path, token));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    private sealed class ControlledPublication : IDeveloperRootPublicationReader
    {
        internal DeveloperRootPublication? Marker { get; set; }
        public Task<DeveloperRootPublication?> ReadWorkspacePublicationAsync(Guid workspaceId, CancellationToken token)
            => Task.FromResult(Marker?.WorkspaceId == workspaceId ? Marker : null);
        public Task<DeveloperRootPublication?> ReadProjectPublicationAsync(Guid projectId, CancellationToken token)
            => Task.FromResult(Marker?.ProjectId == projectId ? Marker : null);
    }
}
