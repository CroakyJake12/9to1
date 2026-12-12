using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Development;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Dev;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class CanonicalCompatibleTaskContextCompositionTests
{
    [AvaloniaFact]
    public async Task Build_rejects_a_foreign_catalogue_store_before_any_route_admission()
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var reference = JsonSerializer.Deserialize<DeveloperProjectReference>(rig.ProjectReference)!;
            var original = rig.Provider.GetRequiredService<IDeveloperWorkspaceStore>();
            var development = rig.Provider.GetRequiredService<DeveloperTaskWorkspaceService>();
            var foreign = new FileDeveloperWorkspaceStore(Path.Combine(rig.Root, "foreign-build-catalogue"));
            var workspace = (await original.GetAsync(reference.WorkspaceId, token)).Value!;
            Assert.True((await foreign.CreateAsync(workspace, token)).Succeeded);
            Assert.Equal(workspace.WorkspaceId, (await foreign.GetAsync(workspace.WorkspaceId, token)).Value!.WorkspaceId);
            Assert.True(development.IsBoundToOriginalWorkspaceStore(original));
            Assert.False(development.IsBoundToOriginalWorkspaceStore(foreign));
            var landing = BuildLanding(rig);
            using var lifetime = new CancellationTokenSource();
            var request = LandingRequest(rig);
            var failure = Assert.Throws<ArgumentException>(() => new BuildBrowseAppContentSession(
                request, BuildBrowseAppContentAddress.Parse(request.Address), foreign, development,
                rig.Provider.GetRequiredService<TaskExecutionCoordinator>(),
                rig.Provider.GetRequiredService<DeveloperProjectWorkbenchPageFactory>(),
                landing.Spaces, landing.Catalog, lifetime, null));
            Assert.Equal("workspaces", failure.ParamName);
            Assert.False(landing.Borrowed.AdmissionTask.IsCompleted);
            await landing.Borrowed.CloseAndDrainAsync();
        }, includeOriginalManualOwners: true);
    }

    [AvaloniaFact]
    public async Task Build_manual_open_publishes_on_the_UI_thread_after_asynchronous_AI_composition()
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var reference = await CreateAddressProjectAsync(rig, "async-open", "Repo/Async");
            var landing = BuildLanding(rig);
            using var lifetime = new CancellationTokenSource();
            var session = CreateSession(rig, landing, LandingRequest(rig), lifetime);
            var resolved = false;
            session.AttachSharedAiBarFactoryProvider(async cancellation =>
            {
                await Task.Yield();
                cancellation.ThrowIfCancellationRequested();
                resolved = true;
                return null;
            });
            try
            {
                await session.InitializeAsync(token);
                var view = Assert.IsType<Border>(session.OriginalNativeView);
                var picker = Assert.IsType<DeveloperSavedProjectsPage>(view.Child);
                await picker.DispatchAsync("dev.references.open-task", AddressProjectSelection(picker, reference), token);
                Assert.True(resolved);
                Assert.IsType<DeveloperProjectWorkbenchPage>(view.Child);
                Assert.Equal(BuildBrowseAppContentAddress.ForManual(reference), session.Address);
            }
            finally { await session.CloseAndDrainAsync(); }
        }, includeOriginalManualOwners: true);
    }

    [AvaloniaFact]
    public async Task Build_manual_open_publishes_the_exact_address_and_a_restored_tab_reopens_it_without_a_Task()
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var reference = await CreateAddressProjectAsync(rig, "address-restored-project", "Repo/Exact:α");
            var tasksBefore = await rig.ReadTasksPairsAsync();
            var landing = BuildLanding(rig);
            using var lifetime = new CancellationTokenSource();
            var session = CreateSession(rig, landing, LandingRequest(rig), lifetime);
            AppContentAddress saved;
            try
            {
                await session.InitializeAsync(token);
                var view = Assert.IsType<Border>(session.OriginalNativeView);
                var picker = Assert.IsType<DeveloperSavedProjectsPage>(view.Child);
                var observed = new List<(AppContentAddress Address, Control? View)>();
                session.StateChanged += (_, _) => observed.Add((session.Address, view.Child));
                await picker.DispatchAsync("dev.references.open-task", AddressProjectSelection(picker, reference), token);

                var page = Assert.IsType<DeveloperProjectWorkbenchPage>(view.Child);
                saved = session.Address;
                Assert.Equal(BuildBrowseAppContentAddress.ForManual(reference), saved);
                Assert.Equal(reference, BuildBrowseAppContentAddress.Parse(saved).ProjectReference);
                var publication = Assert.Single(observed);
                Assert.Equal(saved, publication.Address); Assert.Same(page, publication.View);
                Assert.Equal((Guid.Empty, Guid.Empty, Guid.Empty), page.OriginalReadinessContext);
                Assert.Null(page.OriginalDeveloperObservation); Assert.Null(page.OriginalSourcePass);
                Assert.True(page.TryGetValue("ProjectSummary", out var summary));
                // The repository-bound fixture project reports its Git binding
                // (the summary surface is the Git status, not an identity dump).
                Assert.Equal("Git connected", Assert.IsType<string>(summary));
                Assert.True(session.IsPublicationCurrent);
            }
            finally { await session.CloseAndDrainAsync(); }

            var restoredLanding = BuildLanding(rig);
            using var restoredLifetime = new CancellationTokenSource();
            var restored = CreateSession(rig, restoredLanding,
                new(Guid.NewGuid(), saved, rig.Actor.ProfileId, BrowserTabPrivacy.Standard), restoredLifetime);
            try
            {
                await restored.InitializeAsync(token);
                var page = Assert.IsType<DeveloperProjectWorkbenchPage>(Assert.IsType<Border>(restored.OriginalNativeView).Child);
                Assert.Equal(saved, restored.Address);
                Assert.True(restored.IsPublicationCurrent);
                Assert.Equal((Guid.Empty, Guid.Empty, Guid.Empty), page.OriginalReadinessContext);
                Assert.True(page.TryGetValue("ProjectTitle", out var title)); Assert.Equal("address-restored-project", title);
                Assert.Null(page.OriginalDeveloperObservation); Assert.Null(page.OriginalSourcePass);
                var tasksAfter = await rig.ReadTasksPairsAsync();
                Assert.Equal(tasksBefore.Conversations, tasksAfter.Conversations);
                Assert.Equal(tasksBefore.Containers, tasksAfter.Containers);
            }
            finally { await restored.CloseAndDrainAsync(); }
            Assert.True(landing.Borrowed.Closed); Assert.True(restoredLanding.Borrowed.Closed);
        }, includeOriginalManualOwners: true);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Build_cancelled_or_failed_manual_open_keeps_the_previous_published_project_and_address(bool cancel)
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var first = JsonSerializer.Deserialize<DeveloperProjectReference>(rig.ProjectReference)!;
            var next = await CreateAddressProjectAsync(rig, "address-unpublished-project");
            var landing = BuildLanding(rig);
            var borrowed = new AddressBorrowedResources(landing.Borrowed);
            using var lifetime = new CancellationTokenSource();
            using var attempt = new CancellationTokenSource();
            var session = CreateAddressSession(rig, landing, borrowed, lifetime);
            Task? opening = null;
            try
            {
                await session.InitializeAsync(token);
                var view = Assert.IsType<Border>(session.OriginalNativeView);
                var picker = Assert.IsType<DeveloperSavedProjectsPage>(view.Child);
                await picker.DispatchAsync("dev.references.open-task", AddressProjectSelection(picker, first), token);
                var previous = Assert.IsType<DeveloperProjectWorkbenchPage>(view.Child);
                var previousAddress = session.Address;
                var changes = 0; session.StateChanged += (_, _) => changes++;

                borrowed.HoldRevalidationAfter(3); // Original candidate is activated; publication still awaits Home.
                opening = OpenAddressProjectAsync(session, next, attempt.Token);
                await WaitForAddressGateAsync(borrowed.RevalidationEntered.Task, opening, token);
                Assert.Same(previous, view.Child); Assert.Equal(previousAddress, session.Address);
                if (cancel) attempt.Cancel();
                else borrowed.RevalidationFailure = new IOException("The original Home revalidation failed.");
                borrowed.RevalidationRelease.TrySetResult();
                var failure = await Record.ExceptionAsync(() => opening);
                Assert.NotNull(failure);
                if (cancel) Assert.Contains(Flatten(failure!), error => error is OperationCanceledException);
                else Assert.Contains(Flatten(failure!), error => ReferenceEquals(error, borrowed.RevalidationFailure));
                Assert.Same(previous, view.Child); Assert.Equal(previousAddress, session.Address);
                Assert.True(session.IsPublicationCurrent); Assert.Equal(0, changes);
                Assert.True(previous.TryGetValue("ProjectTitle", out var title)); Assert.Equal("actual Studio project", title);
            }
            finally
            {
                borrowed.RevalidationRelease.TrySetResult();
                if (opening is not null) await Record.ExceptionAsync(() => opening);
                await session.CloseAndDrainAsync();
            }
        }, includeOriginalManualOwners: true);
    }

    [AvaloniaFact]
    public async Task Build_late_manual_open_cannot_overwrite_a_newer_project_or_its_address()
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var delayed = await CreateAddressProjectAsync(rig, "address-delayed-project");
            var latest = await CreateAddressProjectAsync(rig, "address-latest-project", "latest-repository");
            var landing = BuildLanding(rig);
            var borrowed = new AddressBorrowedResources(landing.Borrowed);
            using var lifetime = new CancellationTokenSource();
            var session = CreateAddressSession(rig, landing, borrowed, lifetime);
            Task? opening = null;
            try
            {
                await session.InitializeAsync(token);
                var view = Assert.IsType<Border>(session.OriginalNativeView);
                var previous = view.Child; var previousAddress = session.Address;
                var published = new List<AppContentAddress>(); session.StateChanged += (_, _) => published.Add(session.Address);
                borrowed.HoldRevalidationAfter(3);
                opening = OpenAddressProjectAsync(session, delayed, token);
                await WaitForAddressGateAsync(borrowed.RevalidationEntered.Task, opening, token);
                Assert.Same(previous, view.Child); Assert.Equal(previousAddress, session.Address);

                await OpenAddressProjectAsync(session, latest, token);
                var current = Assert.IsType<DeveloperProjectWorkbenchPage>(view.Child);
                var currentAddress = BuildBrowseAppContentAddress.ForManual(latest);
                Assert.Equal(currentAddress, session.Address);
                borrowed.RevalidationRelease.TrySetResult();
                var failure = await Record.ExceptionAsync(() => opening);
                Assert.NotNull(failure);
                Assert.Contains(Flatten(failure!), error => error is InvalidOperationException &&
                    error.Message.Contains("earlier project was not published", StringComparison.Ordinal));
                Assert.Same(current, view.Child); Assert.Equal(currentAddress, session.Address);
                Assert.Equal(currentAddress, Assert.Single(published));
                Assert.True(current.TryGetValue("ProjectTitle", out var title)); Assert.Equal("address-latest-project", title);
            }
            finally
            {
                borrowed.RevalidationRelease.TrySetResult();
                if (opening is not null) await Record.ExceptionAsync(() => opening);
                await session.CloseAndDrainAsync();
            }
        }, includeOriginalManualOwners: true);
    }

    [AvaloniaFact]
    public async Task Build_manual_open_refuses_a_saved_revision_changed_during_actual_workbench_activation()
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var reference = await CreateAddressProjectAsync(rig, "address-stale-project");
            var landing = BuildLanding(rig);
            var borrowed = new AddressBorrowedResources(landing.Borrowed);
            using var lifetime = new CancellationTokenSource();
            var session = CreateAddressSession(rig, landing, borrowed, lifetime);
            Task? opening = null;
            try
            {
                await session.InitializeAsync(token);
                var view = Assert.IsType<Border>(session.OriginalNativeView);
                var previous = view.Child; var previousAddress = session.Address;
                borrowed.Readiness.HoldNext = true;
                opening = OpenAddressProjectAsync(session, reference, token);
                await WaitForAddressGateAsync(borrowed.Readiness.Entered.Task, opening, token);
                var store = rig.Provider.GetRequiredService<IDeveloperWorkspaceStore>();
                var before = (await store.GetAsync(reference.WorkspaceId, token)).Value!;
                var changed = await store.SaveAsync(before, before.Revision, token);
                Assert.True(changed.Succeeded); Assert.NotEqual(reference.WorkspaceRevision, changed.Value!.Revision);
                borrowed.Readiness.Release.TrySetResult();

                var failure = await Record.ExceptionAsync(() => opening);
                Assert.NotNull(failure);
                Assert.Contains(Flatten(failure!), error => error is InvalidDataException &&
                    error.Message.Contains("workspace changed", StringComparison.OrdinalIgnoreCase));
                Assert.Same(previous, view.Child); Assert.Equal(previousAddress, session.Address);
                Assert.True(session.IsPublicationCurrent);
            }
            finally
            {
                borrowed.Readiness.Release.TrySetResult();
                if (opening is not null) await Record.ExceptionAsync(() => opening);
                await session.CloseAndDrainAsync();
            }
        }, includeOriginalManualOwners: true);
    }

    [Fact]
    public void Build_task_document_address_round_trips_the_exact_document_and_repository()
    {
        var reference = new DeveloperProjectReference(Guid.NewGuid(), 3, Guid.NewGuid(), 2, Guid.NewGuid(), "repository:α");
        var taskId = Guid.NewGuid(); var executionId = Guid.NewGuid(); var contextId = Guid.NewGuid();
        var address = BuildBrowseAppContentAddress.ForTaskDocument(reference, taskId, executionId, contextId, "UI/Main.cui");
        var parsed = BuildBrowseAppContentAddress.Parse(address);
        Assert.Equal(reference, parsed.ProjectReference);
        Assert.Equal(taskId, parsed.TaskId);
        Assert.Equal(executionId, parsed.ExecutionId);
        Assert.Equal(contextId, parsed.ContextId);
        Assert.Equal("UI/Main.cui", parsed.DocumentPath);
        Assert.False(parsed.IsManualProject);
        // The plain Task address remains document-free and distinct.
        var plain = BuildBrowseAppContentAddress.Parse(BuildBrowseAppContentAddress.For(reference, taskId, executionId, contextId));
        Assert.Null(plain.DocumentPath);
        Assert.NotEqual(address, BuildBrowseAppContentAddress.For(reference, taskId, executionId, contextId));
        Assert.Throws<FormatException>(() => BuildBrowseAppContentAddress.ForTaskDocument(reference, taskId, executionId, contextId, "../outside.cui"));
        Assert.Throws<FormatException>(() => BuildBrowseAppContentAddress.ForTaskDocument(reference, Guid.Empty, executionId, contextId, "UI/Main.cui"));
    }

    [AvaloniaTheory]
    [InlineData("revision")]
    [InlineData("root")]
    [InlineData("repository")]
    public async Task Build_manual_restoration_rejects_stale_or_foreign_identity_without_falling_back_to_another_project(string changed)
    {
        await Run(async rig =>
        {
            var token = TestContext.Current.CancellationToken;
            var reference = JsonSerializer.Deserialize<DeveloperProjectReference>(rig.ProjectReference)!;
            reference = changed switch
            {
                "revision" => reference with { WorkspaceRevision = reference.WorkspaceRevision + 1 },
                "root" => reference with { RootId = Guid.NewGuid() },
                _ => reference with { RepositoryBindingId = "unregistered-repository" }
            };
            var address = BuildBrowseAppContentAddress.ForManual(reference);
            var landing = BuildLanding(rig);
            using var lifetime = new CancellationTokenSource();
            var session = CreateSession(rig, landing,
                new(Guid.NewGuid(), address, rig.Actor.ProfileId, BrowserTabPrivacy.Standard), lifetime);
            try
            {
                var failure = await Record.ExceptionAsync(() => session.InitializeAsync(token));
                Assert.NotNull(failure); Assert.False(session.IsPublicationCurrent);
                Assert.Equal(address, session.Address);
                Assert.Throws<InvalidOperationException>(() => session.OriginalNativeView);
            }
            finally
            {
                var closeFailure = await Record.ExceptionAsync(() => session.CloseAndDrainAsync());
                Assert.NotNull(closeFailure); // The failed original initialization remains owned diagnosis.
                Assert.True(landing.Borrowed.Closed);
            }
        }, includeOriginalManualOwners: true);
    }

    private static BuildBrowseAppContentSession CreateAddressSession(Rig rig, BuildLandingState landing,
        IBuildBorrowedResources borrowed, CancellationTokenSource lifetime)
    {
        var request = LandingRequest(rig);
        var session = new BuildBrowseAppContentSession(request, BuildBrowseAppContentAddress.Parse(request.Address),
            rig.Provider.GetRequiredService<IDeveloperWorkspaceStore>(), rig.Provider.GetRequiredService<DeveloperTaskWorkspaceService>(),
            rig.Provider.GetRequiredService<TaskExecutionCoordinator>(), rig.Provider.GetRequiredService<DeveloperProjectWorkbenchPageFactory>(),
            landing.Spaces, landing.Catalog, lifetime, null);
        session.AttachBorrowed(borrowed);
        return session;
    }

    private static string AddressProjectSelection(DeveloperSavedProjectsPage page, DeveloperProjectReference reference)
    {
        Assert.True(page.TryGetValue("Projects", out var value));
        var keys = Assert.IsType<object[]>(value).Select(row =>
        {
            Assert.True(((ICuiRepeatItemBindingContext)page).TryGetItemValue(row, "SelectionKey", out var key));
            return Assert.IsType<string>(key);
        });
        return Assert.Single(keys, key => key.Contains(reference.ProjectId.ToString("D"), StringComparison.Ordinal));
    }

    // Exercise the real acquisition body concurrently, without the picker's own single-action UI
    // guard hiding a stale completion. Every returned original is awaited before its owner closes.
    private static Task OpenAddressProjectAsync(BuildBrowseAppContentSession session,
        DeveloperProjectReference reference, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var method = typeof(BuildBrowseAppContentSession).GetMethod("OpenExistingManualProjectCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        // The core now also takes the template materialization, document path and
        // restored-explorer state (all absent for a plain manual open); reflection
        // invocation must supply every parameter explicitly.
        return (Task)method.Invoke(session, [reference, token, null, null, false])!;
    }

    private static async Task WaitForAddressGateAsync(Task entered, Task original, CancellationToken token)
    {
        await Task.WhenAny(entered, original).WaitAsync(TimeSpan.FromSeconds(15), token);
        if (!entered.IsCompleted) await original;
        Assert.True(entered.IsCompleted, "The actual asynchronous project-open boundary was not reached.");
    }

    private static async Task<DeveloperProjectReference> CreateAddressProjectAsync(Rig rig, string name, string? repository = null)
    {
        var token = TestContext.Current.CancellationToken;
        var files = (await rig.Provider.GetRequiredService<NativeFilesWorkspaceAuthority>().GetCurrentAsync(token))!;
        var root = Path.Combine(rig.Root, "chosen-files", name);
        Directory.CreateDirectory(root);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var projectId = Guid.NewGuid(); var rootId = Guid.NewGuid(); var folder = HostedItemId.New(); var now = DateTimeOffset.UtcNow;
        var operation = new FilesOperation(new(Guid.NewGuid()), files.Actor.ActorId, folder, null, null,
            "CreateFolder", null, null, FilesOperationState.Pending, now, now, null, null);
        Assert.True((await files.Provider.MutateAsync(operation, name, token)).IsSuccess);
        Assert.True((await files.Directories.RegisterProfileAsync(Guid.Parse(files.Actor.ProfileId), folder,
            "dev.project." + projectId.ToString("N"), root, token)).IsSuccess);
        var workspace = DeveloperWorkspace.Create([new(rootId, root)]) with
        {
            Projects = [new(projectId, "generic", name, [rootId], "C#", null, "none", [], [], [], [], null)],
            SourceControlBindings = repository is null ? [] : [new(repository, rootId, "git", "repository:" + projectId.ToString("D"))]
        };
        var saved = await rig.Provider.GetRequiredService<FileDeveloperWorkspaceStore>().CreateAsync(workspace, token);
        Assert.True(saved.Succeeded);
        return new(saved.Value!.WorkspaceId, saved.Value.Revision, projectId, saved.Value.Projects[0].Revision, rootId, repository);
    }

    private sealed class AddressBorrowedResources(IBuildBorrowedResources actual) : IBuildBorrowedResources
    {
        private int _revalidationCalls, _heldCall = -1;
        internal readonly AddressReadiness Readiness = new(actual.BorrowOriginalHomeReadiness());
        internal readonly TaskCompletionSource RevalidationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource RevalidationRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Exception? RevalidationFailure;
        internal void HoldRevalidationAfter(int calls) => _heldCall = _revalidationCalls + calls;
        public ICuiSceneReadiness BorrowOriginalHomeReadiness() => Readiness;
        public void DemandOriginalHomeJoin() => actual.DemandOriginalHomeJoin();
        public Task CloseAndDrainAsync() => actual.CloseAndDrainAsync();
        public Task AdmitOriginalShellInitializationAsync(CancellationToken token) => actual.AdmitOriginalShellInitializationAsync(token);
        public void CheckOriginalAppContentProfile(string profile) => actual.CheckOriginalAppContentProfile(profile);
        public Task? OriginalAdmission => actual.OriginalAdmission;
        public async Task RevalidateOriginalAppContentAsync(string profile, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (++_revalidationCalls == _heldCall)
            {
                RevalidationEntered.TrySetResult();
                await RevalidationRelease.Task; // Deliberately ignore cancellation until the SAME original settles.
                if (RevalidationFailure is { } failure) throw failure;
            }
            await actual.RevalidateOriginalAppContentAsync(profile, token);
        }
    }

    private sealed class AddressReadiness(ICuiSceneReadiness actual) : ICuiSceneReadiness
    {
        internal bool HoldNext;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            if (HoldNext)
            {
                HoldNext = false; Entered.TrySetResult();
                await Release.Task;
            }
            return await actual.CheckAsync(token);
        }
    }
}
