using System.Diagnostics;
using System.Security.Cryptography;
using Haven.Application;
using Haven.Infrastructure;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using Microsoft.Extensions.DependencyInjection;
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

        string? canceledId = null;
        Assert.False(await enrollment.ReviewAndPublishAsync(review, exactSelection, (id, _) =>
        {
            canceledId = id;
            return Task.FromResult(false);
        }, (_, _) => throw new InvalidOperationException("Dismissing cannot enter metadata publication."), rig.Token));
        var canceled = await rig.Home.Broker.GetAuthorizationAsync(canceledId!, rig.Token);
        Assert.Equal(HomePermissionRequestState.Cancelled, canceled.State);
        Assert.Equal("HOME_DEV_GIT_ENROLLMENT_WITHDRAWN", canceled.Code);
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));

        var retry = rig.Keep(rig.ProcessOwner.PrepareOriginalGitEnrollmentAsync(project, rig.FilesStoreId,
            body => body(), rig.Token));
        await rig.DecideNextAsync(retry, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(retry, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var nextReview = Assert.IsType<DeveloperGitEnrollmentReview>(await retry);
        Assert.NotSame(review, nextReview);

        var presented = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = rig.Keep(enrollment.ReviewAndPublishAsync(nextReview, exactSelection, (id, _) =>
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

        // A refusal from separate Home management is still a no-effect outcome,
        // even if the originating presenter reports that a decision was recorded.
        var third = rig.Keep(rig.ProcessOwner.PrepareOriginalGitEnrollmentAsync(project, rig.FilesStoreId,
            body => body(), rig.Token));
        await rig.DecideNextAsync(third, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(third, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
        var blockedReview = Assert.IsType<DeveloperGitEnrollmentReview>(await third);
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var block = rig.Keep(enrollment.ReviewAndPublishAsync(blockedReview, exactSelection, (_, _) => signal.Task,
            (_, _) => throw new InvalidOperationException("Blocked approval cannot enter metadata publication."), rig.Token));
        try
        {
            var request = await rig.DecideNextAsync(block, HomeDeveloperGitEnrollmentReview.ActionId,
                HomeApprovalChoice.DeclineAndBlock);
            signal.TrySetResult(true);
            Assert.False(await block);
            var authorization = await rig.Home.Broker.GetAuthorizationAsync(request.RequestId, rig.Token);
            Assert.Equal(HomePermissionRequestState.Blocked, authorization.State);
            Assert.Equal("HOME_CALLER_BLOCKED", authorization.Code);
        }
        finally { signal.TrySetResult(false); }
        Assert.Equal(metadata, await File.ReadAllBytesAsync(rig.SavedMetadataPath, rig.Token));
        Assert.Empty((await rig.SavedStore.GetAsync(project.Reference.WorkspaceId, rig.Token)).Value!.SourceControlBindings);
    }

    [LinuxPublicationFact]
    public async Task Original_git_enrollment_accepts_once_on_a_published_large_root_and_reopens_the_binding()
    {
        HomeDeveloperNativeRootRegistration? registration = null;
        HomeDeveloperGitEnrollmentReview? enrollment = null;
        var channels = HomeDeveloperNativeRootRegistration.CreateOriginalReviewChannels(() => registration);
        await using var rig = await Rig.CreateWithManualReviewAsync(canonicalSavedProject: true,
            enableActualProjectSetup: true, rootActivationChannels: channels,
            gitEnrollment: new HomeDeveloperGitEnrollmentChannel(() => enrollment));
        var graph = rig.Graph;
        var token = rig.Token;
        var source = Directory.CreateDirectory(Path.Combine(Directory.GetParent(rig.ProjectRoot)!.FullName, "new-git-large-project")).FullName;
        await RunEnrollmentFixtureGitAsync(source, token, "init", "--initial-branch=feature/published-root");
        await RunEnrollmentFixtureGitAsync(source, token, "-c", "user.name=Git Fixture", "-c", "user.email=fixture@local.invalid",
            "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-m", "Disposable published fixture");
        var files = Enumerable.Range(0, 104).Select(index => Path.Combine(source, $"part-{index:000}.txt")).ToArray();
        foreach (var path in files) await File.WriteAllTextAsync(path, "untouched", token);
        var binary = Path.Combine(source, "oversized.bin");
        using (var data = File.Create(binary)) data.SetLength(5 * 1024 * 1024);
        var head = Path.Combine(source, ".git", "HEAD");
        var before = await HashSourceAsync();

        var owner = graph.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>();
        var cfg = (await graph.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var journal = graph.GetRequiredService<HomeDeveloperProjectSetupJournal>();
        var native = Assert.IsType<WorkspaceToolService>(graph.GetRequiredService<IWorkspaceToolService>());
        registration = new(rig.Home, journal, rig.Selections, rig.Reads, owner, rig.SavedStore,
            native.CreateOriginalRootWorkspaceStageOwner(() => rig.SavedStore, () => owner));
        var adapter = new DeveloperManualProjectEntryAdapter(rig.Selections, rig.Reads, owner, journal,
            graph.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
            graph.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(), rig.SavedStore,
            (_, _) => Task.CompletedTask, nativeLargeRegistration: registration);
        var publishing = rig.Keep(adapter.RegisterExistingFolderAsync(cfg.Configuration.StoreId,
            cfg.Configuration.AppFolders["write"].Value, source, token));
        await rig.DecideNextAsync(publishing, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(publishing, HomeDeveloperRootFolderReviewSource.Action, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(publishing, HomeDeveloperRootBindingReviewSource.Action, HomeApprovalChoice.Accept);
        await rig.DecideNextAsync(publishing, HomeDeveloperRootWorkspaceReviewSource.Action, HomeApprovalChoice.Accept);
        var final = await rig.ObservePendingAsync(publishing, HomeDeveloperProjectSetupJournal.RootPublicationAction);
        await rig.DecideNextAsync(publishing, HomeDeveloperProjectSetupJournal.RootPublicationAction, HomeApprovalChoice.Accept);
        var reference = await publishing;
        Assert.Equal(HomePermissionRequestState.Succeeded, (await rig.Home.Broker.GetAuthorizationAsync(final.RequestId, token)).State);
        var marker = Assert.IsType<DeveloperRootPublication>(await journal.ReadWorkspacePublicationAsync(reference.WorkspaceId, token));
        Assert.Equal(source, marker.CanonicalRoot);
        var metadata = rig.SavedStore.OriginalWorkspaceMetadataDirectory;
        var hidden = Path.Combine(metadata, "." + reference.WorkspaceId.ToString("N") + ".root-pending");
        var ordinary = Path.Combine(metadata, reference.WorkspaceId.ToString("N") + ".json");
        Assert.False(File.Exists(ordinary));
        var hiddenBytes = await File.ReadAllBytesAsync(hidden, token);
        Assert.Equal(marker.WorkspaceStageSha256, Convert.ToHexString(SHA256.HashData(hiddenBytes)).ToLowerInvariant());
        var workspace = (await rig.SavedStore.GetAsync(reference.WorkspaceId, token)).Value!;
        var project = new DeveloperResolvedProject(reference, workspace, Assert.Single(workspace.Projects),
            Assert.Single(workspace.Roots), null);

        enrollment = new(rig.Home.StateStore, rig.Home.Profiles, rig.Home.Broker, () => rig.Selections,
            rig.ProcessOwner.ValidateOriginalGitEnrollmentEvidenceAsync);
        var reader = new DeveloperManualSourceReadOwner(graph.GetRequiredService<NativeFilesWorkspaceService>(),
            rig.Selections, rig.Reads, rig.Kernel);
        var decision = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueReview = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = rig.Keep(reader.ReviewOriginalRegisteredGitEnrollmentAsync(rig.SavedStore, null,
            graph.GetRequiredService<IProviderSecretStore>(), graph.GetRequiredService<IAppPaths>(),
            project, rig.ProcessOwner, enrollment, 0, (id, _) =>
            {
                decision.TrySetResult(id);
                return continueReview.Task;
            }, body => body(), token));
        HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest? approval = null;
        try
        {
            await rig.DecideNextAsync(run, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
            await rig.DecideNextAsync(run, HomeDeveloperManualProjectExecutionAdmissionSource.RunAction, HomeApprovalChoice.Accept);
            var requestId = await decision.Task.WaitAsync(token);
            Assert.False(File.Exists(ordinary));
            Assert.Equal(HomePermissionRequestState.PendingApproval,
                (await rig.Home.Broker.GetAuthorizationAsync(requestId, token)).State);
            approval = await rig.DecideNextAsync(run, HomeDeveloperGitEnrollmentReview.ActionId, HomeApprovalChoice.Accept);
            Assert.Equal(requestId, approval.RequestId);
            continueReview.TrySetResult(true);
            await rig.DecideNextAsync(run, HomeDeveloperProjectReadAdmissionSource.ReadAction, HomeApprovalChoice.Accept);
        }
        finally { continueReview.TrySetResult(false); }
        var attached = await run;
        Assert.NotNull(attached);
        Assert.Empty(attached.OriginalErrors);
        var saved = Assert.IsType<DeveloperGitEnrollmentEditResult>(attached.OriginalStoreResult?.Value).Project;
        Assert.Equal(reference.WorkspaceRevision + 1, saved.Reference.WorkspaceRevision);
        Assert.Equal(reference.ProjectRevision + 1, saved.Reference.ProjectRevision);
        Assert.Equal(marker, await journal.ReadWorkspacePublicationAsync(reference.WorkspaceId, token));
        Assert.Equal(hiddenBytes, await File.ReadAllBytesAsync(hidden, token));
        Assert.True(File.Exists(ordinary));
        var completed = await rig.Home.Broker.GetAuthorizationAsync(approval!.RequestId, token);
        Assert.Equal(HomePermissionRequestState.Succeeded, completed.State);
        Assert.Equal("DEV_GIT_ENROLLMENT_SAVED", completed.Code);
        Assert.Single(rig.Decisions, item => item.Scope.ActionName == HomeDeveloperGitEnrollmentReview.ActionId);
        var cold = new FileDeveloperWorkspaceStore(Path.GetDirectoryName(metadata)!, () => journal);
        var reopened = (await cold.GetAsync(reference.WorkspaceId, token)).Value!;
        Assert.Equal(Assert.Single(saved.Workspace.SourceControlBindings), Assert.Single(reopened.SourceControlBindings));
        var coldProject = new DeveloperResolvedProject(saved.Reference, reopened, Assert.Single(reopened.Projects),
            Assert.Single(reopened.Roots), Assert.Single(reopened.SourceControlBindings));
        var rebound = await rig.Keep(rig.Selections.SelectOriginalRegisteredProjectAsync(rig.FilesStoreId, coldProject, token));
        var descriptor = rig.Selections.GetOriginalRegisteredDescriptor(rebound);
        Assert.Equal(source, descriptor.RegisteredProjectRoot);
        Assert.Equal(saved.Reference.RepositoryBindingId, descriptor.RepositoryBindingId);
        var coldRead = rig.Keep(rig.Reads.AcquireOriginalRegisteredProjectReadAsync(rebound, descriptor, token,
            (_, _) => Task.CompletedTask));
        await rig.DecideNextAsync(coldRead, HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction, HomeApprovalChoice.Accept);
        await using var read = await coldRead;
        await using var page = await rig.Keep(rig.Selections.CaptureOriginalRegisteredDirectoryReadAsync(rebound, descriptor, read, token));
        var names = ObservedDirectoryPage(await rig.Keep(page.ReadPageAsync("", null, token)));
        Assert.NotEmpty(names.Entries);
        Assert.Equal(before, await HashSourceAsync());

        async Task<string[]> HashSourceAsync()
        {
            var verified = new List<string>();
            foreach (var path in files.Append(binary).Append(head))
                verified.Add(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, token))));
            return verified.ToArray();
        }
    }

    private static Task EnrollmentFixtureGitAsync(Rig rig, params string[] arguments) =>
        RunEnrollmentFixtureGitAsync(rig.ProjectRoot, rig.Token, arguments);

    private static async Task RunEnrollmentFixtureGitAsync(string root, CancellationToken token, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Disposable Git fixture could not start.");
        await process.WaitForExitAsync(token);
        Assert.Equal(0, process.ExitCode);
    }
}
