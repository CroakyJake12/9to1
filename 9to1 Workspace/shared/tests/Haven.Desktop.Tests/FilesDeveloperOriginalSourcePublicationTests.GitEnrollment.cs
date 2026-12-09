using System.Diagnostics;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Tests;

public sealed partial class FilesDeveloperOriginalSourcePublicationTests
{
    [LinuxPublicationFact]
    public async Task Original_git_enrollment_observes_unbound_large_repos_and_awaits_only_the_exact_later_Home_decision()
    {
        HomeDeveloperGitEnrollmentReview? enrollment = null;
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true,
            gitEnrollment: new HomeDeveloperGitEnrollmentChannel(() => enrollment));
        enrollment = new(rig.Home.StateStore, rig.Home.Profiles, rig.Home.Broker, () => rig.Selections,
            rig.ProcessOwner.ValidateOriginalGitEnrollmentEvidenceAsync);
        var before = rig.Saved;
        var written = await rig.SavedStore.SaveAsync(before.Workspace with { SourceControlBindings = [] },
            before.Reference.WorkspaceRevision, rig.Token);
        Assert.True(written.Succeeded, written.Error?.Message);
        var project = before with { Workspace = written.Value!, Repository = null, Reference = before.Reference with
            { WorkspaceRevision = written.Value!.Revision, RepositoryBindingId = null } };
        await EnrollmentFixtureGitAsync(rig, "init", "--initial-branch=feature/build-fixture");
        await EnrollmentFixtureGitAsync(rig, "-c", "user.name=Git Fixture", "-c", "user.email=fixture@local.invalid",
            "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-m", "Disposable fixture");
        for (var i = 0; i < 80; i++)
            await File.WriteAllTextAsync(Path.Combine(rig.ProjectRoot, $"fixture-{i:D2}.txt"), "untouched", rig.Token);
        var binary = Path.Combine(rig.ProjectRoot, "oversized.bin");
        using (var data = File.Create(binary)) data.SetLength(5 * 1024 * 1024);
        var read = rig.Keep(rig.ProcessOwner.PrepareOriginalGitEnrollmentAsync(project, rig.FilesStoreId,
            body => body(), rig.Token));
        await rig.DecideNextAsync(read, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(read, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var review = Assert.IsType<DeveloperGitEnrollmentReview>(await read);
        Assert.Equal("refs/heads/feature/build-fixture", review.FullReference);
        Assert.StartsWith("native-git:", review.NativeRepositoryId);
        var exactSelection = await rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, project, rig.Token);
        var metadata = await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token);

        var rejectedCopy = review with { };
        await rig.RefusesAsync(() => enrollment.ReviewAndPublishAsync(rejectedCopy, exactSelection,
            (_, _) => throw new InvalidOperationException("Copied evidence must not reach Home."),
            (_, _) => throw new InvalidOperationException("Copied evidence cannot publish."), rig.Token));

        var presented = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = rig.Keep(enrollment.ReviewAndPublishAsync(review, exactSelection, (id, _) =>
        {
            presented.TrySetResult(id);
            return decision.Task;
        }, (_, _) => throw new InvalidOperationException("Declining cannot enter metadata publication."), rig.Token));
        try
        {
            var requested = await presented.Task.WaitAsync(rig.Token);
            Assert.False(operation.IsCompleted);
            Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
            var homeDecision = await rig.DecideNextAsync(operation, HomeDeveloperGitEnrollmentReview.ActionId, HomeApprovalChoice.Decline);
            Assert.Equal(requested, homeDecision.RequestId);
            decision.TrySetResult(true);
            Assert.False(await operation);
        }
        finally { decision.TrySetResult(false); }
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.Equal(5 * 1024 * 1024L, new FileInfo(binary).Length);
        Assert.Empty((await rig.SavedStore.GetAsync(project.Reference.WorkspaceId, rig.Token)).Value!.SourceControlBindings);
    }

    private static async Task EnrollmentFixtureGitAsync(Rig rig, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = rig.ProjectRoot, UseShellExecute = false };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Disposable Git fixture could not start.");
        await process.WaitForExitAsync(rig.Token);
        Assert.Equal(0, process.ExitCode);
    }
}
