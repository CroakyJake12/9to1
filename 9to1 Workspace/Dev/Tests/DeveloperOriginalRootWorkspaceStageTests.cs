using System.Collections.Immutable;
using System.Security.Cryptography;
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
            var token = TestContext.Current.CancellationToken;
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
}
