using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Application.Games;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure;
using Haven.Infrastructure.Games;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Tests;

/// <summary>Actual CUI, source/draft owner and factory admission, with explicit presentation
/// ports for deterministic races. No fixture submits a model or issues Task/Run receipts.</summary>
public sealed class GamesProjectTaskPageTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [AvaloniaFact]
    public async Task Missing_original_agent_owners_leave_the_editor_and_existing_help_controls_available()
    {
        var token = TestContext.Current.CancellationToken;
        using var project = await GamesProjectTaskTestProject.CreateAsync(token);
        GamesSourceHelpRequest? prepared = null;
        using var page = new GamesWorkspacePage(project.Paths, "test", _ => Task.CompletedTask, token,
            prepareHelp: (request, _) => { prepared = request; return Task.FromResult("9to1://spaces"); },
            navigate: (route, _) => route == "9to1://spaces",
            codeDocument: project.Code, projectTasksUnavailable: "The original project resource owner is unavailable.");
        using var mounted = new Mounted(page);
        await OpenAsync(page, token); mounted.Layout();
        Assert.Contains("original project resource owner", mounted.Get<TextBlock>("agent-status").Text, StringComparison.Ordinal);
        Assert.False(mounted.Get<Button>("agent-submit").IsEffectivelyEnabled);
        Assert.False(mounted.Get<Button>("agent-bind").IsEffectivelyEnabled);
        var source = mounted.Get<TextBox>("source");
        const string draft = "public class Logic { }\n// User draft remains in Games.\n";
        try
        {
            source.Text = draft;
            Assert.True(page.HasDirtySource);
            Assert.Equal(draft, source.Text);
            Assert.Equal("public class Logic { }\n", File.ReadAllText(project.SourcePath));
            // The existing saved-help controls are independent of the project-agent port.
            await page.ActAsync("agent-back");
            mounted.Layout();
            var help = mounted.Get<Button>("source-help");
            Assert.True(help.IsEffectivelyVisible && help.IsEffectivelyEnabled);
            await page.ActAsync("source-help");
            Assert.NotNull(prepared);
            Assert.True(prepared.HasUnsavedChanges);
            Assert.Equal(draft, prepared.SourceText);
            Assert.True(page.HasDirtySource);
            Assert.Equal("public class Logic { }\n", File.ReadAllText(project.SourcePath));
        }
        finally { source.Text = "public class Logic { }\n"; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Source_changed_and_restored_during_actor_admission_never_enters_the_captured_submission(bool reopenSource)
    {
        var token = TestContext.Current.CancellationToken;
        using var project = await GamesProjectTaskTestProject.CreateAsync(token);
        File.WriteAllText(Path.Combine(project.Root, "scripts/Other.cs"), "public class Logic { }\n// other\n");
        var entered = Gate(); var release = Gate(); var holdNext = false;
        Task Authorize(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!holdNext) return Task.CompletedTask;
            holdNext = false; entered.TrySetResult(); return release.Task.WaitAsync(cancellation);
        }
        var tasks = new PresentationPort(project.Root);
        using var page = new GamesWorkspacePage(project.Paths, "test", Authorize, token, codeDocument: project.Code, projectTasks: tasks);
        using var mounted = new Mounted(page);
        await OpenAsync(page, token); mounted.Layout();
        await page.ActAsync("agent-models"); mounted.Layout();
        mounted.Get<ComboBox>("agent-model").SelectedIndex = 0;
        mounted.Get<TextBox>("agent-instruction").Text = "Explain this exact saved script.";
        var source = mounted.Get<TextBox>("source");
        Assert.Equal("public class Logic { }\n", source.Text);
        holdNext = true;
        var pending = page.ActAsync("agent-submit");
        try
        {
            await entered.Task.WaitAsync(Bound, token);
            if (reopenSource)
            {
                await OpenSourceAsync(page, "scripts/Other.cs", token);
                await OpenSourceAsync(page, "scripts/Logic.cs", token);
            }
            else
            {
                source.Text += "// changed while original authorization was pending\n";
                source.Text = "public class Logic { }\n";
            }
            release.TrySetResult(); await pending.WaitAsync(Bound, token);
            Assert.Equal(0, tasks.Submissions);
            Assert.Equal("public class Logic { }\n", source.Text);
            Assert.False(page.HasDirtySource);
            Assert.Equal("public class Logic { }\n", File.ReadAllText(project.SourcePath));
            Assert.Contains("captured Games project", mounted.Get<TextBlock>("status").Text, StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            _ = await Record.ExceptionAsync(() => pending.WaitAsync(Bound, CancellationToken.None));
            source.Text = "public class Logic { }\n";
        }
    }

    [AvaloniaFact]
    public async Task Disk_changed_after_selection_refuses_entry_without_altering_the_editor_or_external_file()
    {
        var token = TestContext.Current.CancellationToken;
        using var project = await GamesProjectTaskTestProject.CreateAsync(token);
        var tasks = new PresentationPort(project.Root);
        using var page = new GamesWorkspacePage(project.Paths, "test", _ => Task.CompletedTask, token, codeDocument: project.Code, projectTasks: tasks);
        using var mounted = new Mounted(page);
        await OpenAsync(page, token); mounted.Layout();
        await page.ActAsync("agent-models");
        mounted.Get<ComboBox>("agent-model").SelectedIndex = 0;
        mounted.Get<TextBox>("agent-instruction").Text = "Explain the saved script.";
        File.WriteAllText(project.SourcePath, "// external newer file\n");
        await page.ActAsync("agent-submit");
        Assert.Equal(0, tasks.Submissions);
        Assert.Equal("public class Logic { }\n", mounted.Get<TextBox>("source").Text);
        Assert.Equal("// external newer file\n", File.ReadAllText(project.SourcePath));
        Assert.Contains("changed on disk", mounted.Get<TextBlock>("status").Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Factory_rechecks_the_original_actor_after_disk_admission_before_container_creation()
    {
        var token = TestContext.Current.CancellationToken;
        using var project = await GamesProjectTaskTestProject.CreateAsync(token);
        var borrowed = new BorrowedFixture();
        using var sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var session = Session(project, sessionLifetime);
        session.AttachBorrowed(borrowed);
        Mounted? mounted = null;
        Task<ContainerDefinition>? pending = null;
        try
        {
            await session.InitializeAsync(token);
            var page = Assert.IsType<GamesWorkspacePage>(session.OriginalNativeView);
            mounted = new(page);
            Assert.Equal("public class Logic { }\n", mounted.Get<TextBox>("source").Text);
            var selection = CaptureSelection(page);
            var database = new SqliteDatabase(project.Paths); await database.InitializeAsync(token);
            IContainerRepository rows = new ContainerRepository(database);
            var binding = new GamesProjectTaskContainerBinding(rows);
            borrowed.HoldAfterNextAdmission = true;
            pending = binding.GetOrCreateAsync(project.DescribeSavedProject(),
                cancellation => InvokeFactoryAdmission(session, selection, cancellation), token);
            await borrowed.Entered.Task.WaitAsync(Bound, token);
            var beforeFinalActorCheck = borrowed.Revalidations;
            borrowed.CurrentProfile = "different-original-profile";
            borrowed.Release.TrySetResult();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => pending.WaitAsync(Bound, token));
            Assert.True(borrowed.Revalidations > beforeFinalActorCheck);
            Assert.Empty(await rows.GetByModeAsync(HavenMode.Tasks, token));
            Assert.Equal("public class Logic { }\n", mounted.Get<TextBox>("source").Text);
            Assert.Equal("public class Logic { }\n", File.ReadAllText(project.SourcePath));
        }
        finally
        {
            borrowed.Release.TrySetResult();
            if (pending is not null) _ = await Record.ExceptionAsync(() => pending.WaitAsync(Bound, CancellationToken.None));
            borrowed.CurrentProfile = "test"; borrowed.ReleaseClose.TrySetResult();
            await session.CloseAndDrainAsync().WaitAsync(Bound, CancellationToken.None);
            mounted?.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Faulted_task_retirement_still_joins_the_borrowed_route_in_dependency_order(bool borrowedAlsoFails)
    {
        var token = TestContext.Current.CancellationToken;
        using var project = await GamesProjectTaskTestProject.CreateAsync(token);
        var taskFailure = new IOException("An original task source failure was retained after drain.");
        var routeFailure = borrowedAlsoFails ? new IOException("The original borrowed route also failed after drain.") : null;
        var tasks = new PresentationPort(project.Root) { CloseFailure = taskFailure, HoldClose = true };
        var borrowed = new BorrowedFixture { CloseFailure = routeFailure };
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var retiredToken = lifetime.Token;
        var session = Session(project, lifetime);
        session.AttachBorrowed(borrowed);
        Task? close = null;
        try
        {
            await session.InitializeAsync(token);
            // Fault injection at the existing per-session borrower boundary, not a second
            // Home, fake business-task producer or replacement of source/session admission.
            typeof(GamesBrowseAppContentSession).GetField("_projectTasks", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, tasks);
            close = session.CloseAndDrainAsync();
            await tasks.CloseEntered.Task.WaitAsync(Bound, token);
            Assert.False(borrowed.CloseEntered.Task.IsCompleted);
            Assert.False(close.IsCompleted);
            tasks.ReleaseClose.TrySetResult();
            await borrowed.CloseEntered.Task.WaitAsync(Bound, token);
            Assert.True(tasks.ActualClose?.IsCompleted);
            Assert.False(close.IsCompleted);
            borrowed.ReleaseClose.TrySetResult();
            var failure = await Assert.ThrowsAsync<AggregateException>(() => close.WaitAsync(Bound, token));
            Assert.Contains(failure.Flatten().InnerExceptions, cause => ReferenceEquals(cause, taskFailure));
            if (routeFailure is not null)
                Assert.Contains(failure.Flatten().InnerExceptions, cause => ReferenceEquals(cause, routeFailure));
            Assert.True(borrowed.ActualClose?.IsCompleted);
            Assert.True(retiredToken.IsCancellationRequested);
            Assert.False(session.CanRetireOriginalView);
            Assert.Same(close, session.OriginalClose);
        }
        finally
        {
            tasks.ReleaseClose.TrySetResult(); borrowed.ReleaseClose.TrySetResult();
            _ = await Record.ExceptionAsync(() => (close ?? session.CloseAndDrainAsync()).WaitAsync(Bound, CancellationToken.None));
        }
    }

    private static GamesBrowseAppContentSession Session(GamesProjectTaskTestProject project,
        CancellationTokenSource lifetime) => new(
            new(Guid.NewGuid(), GamesCodeDocumentRoute.For(project.Root, "scripts/Logic.cs"), "test", BrowserTabPrivacy.Standard),
            project.Paths, lifetime, null, null, code: project.Code);

    private static async Task OpenAsync(GamesWorkspacePage page, CancellationToken token)
    {
        await page.InitializeAsync(token);
        var show = page.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "games-source-task");
        Assert.True(show.IsEffectivelyVisible && show.IsEffectivelyEnabled);
        show.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task OpenSourceAsync(GamesWorkspacePage page, string path, CancellationToken token) =>
        (Task)typeof(GamesWorkspacePage).GetMethod("LoadStudioResourceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [path, token])!;
    private static GamesProjectTaskSelection CaptureSelection(GamesWorkspacePage page)
    {
        var action = typeof(GamesWorkspacePage).GetMethod("CaptureProjectTaskAction", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, ["agent-bind"])!;
        return (GamesProjectTaskSelection)action.GetType().GetProperty("Selection")!.GetValue(action)!;
    }
    private static Task InvokeFactoryAdmission(GamesBrowseAppContentSession session, GamesProjectTaskSelection selection, CancellationToken token) =>
        (Task)typeof(GamesBrowseAppContentSession).GetMethod("AdmitProjectTaskSelectionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [selection, token])!;

    private sealed class Mounted : IDisposable
    {
        private readonly Window _window;
        private readonly GamesWorkspacePage _page;
        internal Mounted(GamesWorkspacePage page) { _page = page; _window = new() { Content = page, Width = 1180, Height = 900 }; _window.Show(); Layout(); }
        internal void Layout() { Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        internal T Get<T>(string name) where T : Control => _page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + name);
        public void Dispose() => _window.Close();
    }
    private sealed class BorrowedFixture : IBuildBorrowedResources
    {
        internal string CurrentProfile = "test";
        internal int Revalidations;
        internal bool HoldAfterNextAdmission;
        internal readonly TaskCompletionSource Entered = Gate(), Release = Gate();
        internal Exception? CloseFailure;
        internal Task? ActualClose;
        internal readonly TaskCompletionSource CloseEntered = Gate(), ReleaseClose = Gate();
        public Task? OriginalAdmission { get; private set; }
        public ICuiSceneReadiness BorrowOriginalHomeReadiness() => throw new InvalidOperationException("No manufactured Home readiness.");
        public void DemandOriginalHomeJoin() { }
        public Task AdmitOriginalShellInitializationAsync(CancellationToken token)
        { Dispatcher.UIThread.VerifyAccess(); token.ThrowIfCancellationRequested(); return OriginalAdmission = Task.CompletedTask; }
        public void CheckOriginalAppContentProfile(string expectedProfile)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (CurrentProfile != expectedProfile) throw new UnauthorizedAccessException("The original profile changed during the disk read.");
        }
        public Task RevalidateOriginalAppContentAsync(string expectedProfile, CancellationToken token)
        {
            Revalidations++;
            token.ThrowIfCancellationRequested();
            CheckOriginalAppContentProfile(expectedProfile);
            if (!HoldAfterNextAdmission) return Task.CompletedTask;
            HoldAfterNextAdmission = false;
            Entered.TrySetResult();
            return Release.Task.WaitAsync(token);
        }
        public Task CloseAndDrainAsync() => ActualClose ??= CloseAsync();
        private async Task CloseAsync()
        { CloseEntered.TrySetResult(); await ReleaseClose.Task; if (CloseFailure is not null) throw CloseFailure; }
    }
    private sealed class PresentationPort(string root) : IGamesProjectTaskSession
    {
        internal int Submissions;
        internal bool HoldClose;
        internal Exception? CloseFailure;
        internal Task? ActualClose;
        internal readonly TaskCompletionSource CloseEntered = Gate(), ReleaseClose = Gate();
        private readonly ProviderModelDescriptor _model = GamesProjectTaskBindingTests.LocalModel();
        public GamesProjectTaskState State { get; } = new("Presentation fixture only: no submitted agent.", root, CanSubmit: true);
        public event EventHandler? StateChanged { add { } remove { } }
        public Task<IReadOnlyList<ProviderModelDescriptor>> ReadModelsAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyList<ProviderModelDescriptor>>([_model]); }
        public Task BindProjectAsync(GamesProjectTaskSelection selection, CancellationToken token)
            => throw new InvalidOperationException("This presentation fixture does not bind original production owners.");
        public Task SubmitAsync(GamesProjectTaskRequest request, CancellationToken token)
        { Submissions++; throw new InvalidOperationException("No model execution is permitted by this presentation fixture."); }
        public Task StopAsync(CancellationToken token) => throw new InvalidOperationException("The fixture has no acknowledged task to stop.");
        public void RequestRetirement() { }
        public Task CloseAndDrainAsync() => ActualClose ??= CloseAsync();
        private async Task CloseAsync()
        { CloseEntered.TrySetResult(); if (HoldClose) await ReleaseClose.Task; if (CloseFailure is not null) throw CloseFailure; }
    }
}
