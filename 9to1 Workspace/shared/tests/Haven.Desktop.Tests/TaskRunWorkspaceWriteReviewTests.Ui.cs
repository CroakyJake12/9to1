using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Tasks;
using Haven.Infrastructure;
using HavenOS.Apps.Spaces.Tasks;
using Xunit;

namespace Haven.Desktop.Tests;

// These tests share the real SQLite Task/native-writer rig. The authored CUI is
// mounted against its actual page owner, but no native-frame or model claim is made.
public sealed partial class TaskRunWorkspaceWriteReviewTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Authored_file_review_returns_the_actual_one_use_decision_and_only_allow_changes_source(bool approve)
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var original = await run.ReviewAsync(token);
        await using var view = await WriteReviewView.CreateAsync(rig, token);

        Assert.True(view.Button("task-workspace-write-review-trigger").IsEffectivelyEnabled);
        Assert.False(run.Execution.IsCompleted);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        var displayed = Assert.IsType<TaskRunWorkspaceWriteReview>(view.Page.OriginalWorkspaceWriteReview);
        Assert.Equal(original.RequestId, displayed.RequestId);
        Assert.Equal(original.ActionId, displayed.ActionId);
        Assert.Equal(original.CanonicalTaskContext, displayed.CanonicalTaskContext);
        Assert.True(view.Before.IsReadOnly); Assert.True(view.After.IsReadOnly);
        Assert.Equal(Rig.OriginalSource, view.Before.Text);
        Assert.Equal(Assert.Single(displayed.Files).AfterText, view.After.Text);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));

        // Closing only the preview cannot imply either approval or denial.
        await view.ClickAsync("task-workspace-write-close", token);
        Assert.Null(view.Page.OriginalWorkspaceWriteReview);
        Assert.Null(view.Page.AcknowledgedWorkspaceWriteDecision);
        Assert.False(run.Execution.IsCompleted);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        displayed = Assert.IsType<TaskRunWorkspaceWriteReview>(view.Page.OriginalWorkspaceWriteReview);
        Assert.Equal(original.RequestId, displayed.RequestId);
        await view.ClickAsync(approve ? "task-workspace-write-allow" : "task-workspace-write-deny", token);

        var decision = Assert.IsType<TaskRunWorkspaceWriteDecision>(view.Page.AcknowledgedWorkspaceWriteDecision);
        Assert.Equal(displayed.RequestId, decision.RequestId);
        Assert.Equal(displayed.ActionId, decision.ActionId);
        Assert.Equal(displayed.CanonicalTaskContext, decision.CanonicalTaskContext);
        Assert.Equal(approve ? TaskRunWorkspaceWriteReviewState.Approved : TaskRunWorkspaceWriteReviewState.Denied, decision.State);
        Assert.Null(view.Page.OriginalWorkspaceWriteReview);
        Assert.False(view.Page.IsActionAvailable("task.allow-workspace-write"));
        await run.AcknowledgeAsync(token);
        Assert.Equal(approve ? Assert.Single(displayed.Files).AfterText : Rig.OriginalSource,
            await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Equal(0, rig.Provider.ModelStarts);
    }

    [AvaloniaFact]
    public async Task Authored_file_selector_presents_every_complete_before_and_after_without_mutating_the_request()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var secondPath = Path.Combine(rig.Project, "notes.txt");
        var secondBefore = "Original notes\r\n" + string.Concat(Enumerable.Repeat("é🙂 complete line\r\n", 900));
        var secondAfter = secondBefore + "Reviewed final line\r\n";
        await File.WriteAllTextAsync(secondPath, secondBefore, token);
        var firstAfter = Rig.OriginalSource.Replace("original", "changed", StringComparison.Ordinal);
        var call = new OllamaToolCall("apply_change_set", new Dictionary<string, JsonElement>
        {
            ["changes_json"] = JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new[]
            {
                new { path = "main.gd", content = firstAfter, expectedSha256 = WorkspaceToolOriginalDigest.Text(Rig.OriginalSource) },
                new { path = "notes.txt", content = secondAfter, expectedSha256 = WorkspaceToolOriginalDigest.Text(secondBefore) }
            }))
        });
        var run = await rig.StartAsync(call, token);
        _ = await run.ReviewAsync(token);
        await using var view = await WriteReviewView.CreateAsync(rig, token);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        var displayed = Assert.IsType<TaskRunWorkspaceWriteReview>(view.Page.OriginalWorkspaceWriteReview);
        Assert.Equal(2, displayed.Files.Count);
        Assert.Equal(displayed.Files.Count, view.Files.Items.Count);
        for (var index = 0; index < displayed.Files.Count; index++)
        {
            view.Files.SelectedIndex = index;
            view.Pump();
            Assert.Same(displayed, view.Page.OriginalWorkspaceWriteReview);
            Assert.Equal(displayed.Files[index].BeforeText, view.Before.Text);
            Assert.Equal(displayed.Files[index].AfterText, view.After.Text);
            Assert.True(view.Before.IsReadOnly); Assert.True(view.After.IsReadOnly);
        }
        Assert.False(run.Execution.IsCompleted);
        await view.ClickAsync("task-workspace-write-deny", token);
        await run.AcknowledgeAsync(token);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        Assert.Equal(secondBefore, await File.ReadAllTextAsync(secondPath, token));
        Assert.Equal(0, rig.Provider.ModelStarts);
    }

    [AvaloniaFact]
    public async Task A_renewed_actor_session_withdraws_the_displayed_write_without_responding_for_the_old_session()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("replace_in_file"), token);
        _ = await run.ReviewAsync(token);
        await using var view = await WriteReviewView.CreateAsync(rig, token);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        var actor = rig.Actors.Current;
        try
        {
            rig.Actors.Current = actor with { AuthenticationRevision = "renewed-review-test-session" };
            await view.ClickAsync("space-task-refresh", token);
            Assert.Null(view.Page.OriginalWorkspaceWriteReview);
            Assert.Null(view.Page.AcknowledgedWorkspaceWriteDecision);
            Assert.False(view.Page.IsActionAvailable("task.review-workspace-write"));
            Assert.False(view.Page.IsActionAvailable("task.allow-workspace-write"));
            Assert.False(view.Page.IsActionAvailable("task.deny-workspace-write"));
            Assert.False(run.Execution.IsCompleted);
            Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        }
        finally { rig.Actors.Current = actor; }
        await view.ClickAsync("space-task-refresh", token);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        await view.ClickAsync("task-workspace-write-deny", token);
        await run.AcknowledgeAsync(token);
    }

    [AvaloniaFact]
    public async Task A_new_task_revision_closes_the_old_preview_and_requires_an_explicit_new_review()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        _ = await run.ReviewAsync(token);
        await using var view = await WriteReviewView.CreateAsync(rig, token);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        var original = Assert.IsType<TaskRunWorkspaceWriteReview>(view.Page.OriginalWorkspaceWriteReview);
        // This source owns an actual admitted attempt, not a Chat follow-up input owner.
        // Publish its real progress through the coordinator's same-lease/CAS path while
        // preserving the pending native action and its original before/after capture.
        Assert.Equal(TaskRunAttemptState.Admitted, Assert.Single((await rig.CurrentAsync(token)).Attempts).State);
        var progressed = await rig.Tasks.MarkAttemptRunningAsync(original.CanonicalTaskContext.TaskId,
            original.CanonicalTaskContext.ExecutionId, rig.Attempt.AttemptId, token);
        Assert.Equal(TaskRunAttemptState.Running, Assert.Single(progressed.Attempts).State);
        Assert.True(progressed.PersistenceRevision > original.CanonicalTaskContext.PersistenceRevision);
        await view.ClickAsync("space-task-refresh", token);
        Assert.Null(view.Page.OriginalWorkspaceWriteReview);
        Assert.Null(view.Page.AcknowledgedWorkspaceWriteDecision);
        Assert.False(view.Page.IsActionAvailable("task.allow-workspace-write"));
        Assert.True(view.Page.IsActionAvailable("task.review-workspace-write"));
        Assert.False(run.Execution.IsCompleted);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        var current = Assert.IsType<TaskRunWorkspaceWriteReview>(view.Page.OriginalWorkspaceWriteReview);
        Assert.NotSame(original, current);
        Assert.Equal(original.RequestId, current.RequestId);
        Assert.Equal(original.ActionId, current.ActionId);
        Assert.Equal(progressed.PersistenceRevision, current.CanonicalTaskContext.PersistenceRevision);
        Assert.Equal(original.Files, current.Files);
        await view.ClickAsync("task-workspace-write-deny", token);
        await run.AcknowledgeAsync(token);
    }

    [AvaloniaFact]
    public async Task Retiring_the_actual_review_page_leaves_its_pending_business_action_owned_and_undecided()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = await Rig.CreateAsync(token);
        var run = await rig.StartAsync(Call("write_file"), token);
        var original = await run.ReviewAsync(token);
        await using var view = await WriteReviewView.CreateAsync(rig, token);
        await view.ClickAsync("task-workspace-write-review-trigger", token);
        await view.CloseAsync();
        Assert.False(run.Execution.IsCompleted);
        Assert.Null(view.Page.AcknowledgedWorkspaceWriteDecision);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
        var current = await run.ReviewAsync(token);
        Assert.Equal(original.RequestId, current.RequestId);
        Assert.True(current.CanRespond);
        var decision = await rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(current, approve: false, token);
        Assert.Equal(TaskRunWorkspaceWriteReviewState.Denied, decision.State);
        await run.AcknowledgeAsync(token);
        Assert.Equal(Rig.OriginalSource, await File.ReadAllTextAsync(rig.SourcePath, token));
    }

    private sealed class WriteReviewView : IAsyncDisposable
    {
        private readonly CuiControlLoader _loader;
        private readonly Control _root;
        private readonly Window _window;
        private Task? _close;
        internal SpaceTaskWidgetPage Page { get; }
        internal ComboBox Files => Field<ComboBox>(Page, "_workspaceWriteFiles");
        internal TextBox Before => Field<TextBox>(Page, "_workspaceWriteBefore");
        internal TextBox After => Field<TextBox>(Page, "_workspaceWriteAfter");

        private WriteReviewView(SpaceTaskWidgetPage page, CuiControlLoader loader, Control root)
        {
            Page = page; _loader = loader; _root = root;
            _window = new() { Width = 1180, Height = 900, Content = root };
        }

        internal static async Task<WriteReviewView> CreateAsync(Rig rig, CancellationToken token)
        {
            var source = new SpaceTaskWorkspaceService(new SpaceRegistry(new WriteReviewSettings()),
                new ConversationRepository(rig.Database), rig.Tasks);
            var actual = await source.ReadTaskAsync(rig.Attempt.Snapshot.TaskId, token);
            var page = new SpaceTaskWidgetPage(source, rig.Tasks, actual.Selection, new WriteReviewUnavailableReadiness());
            CuiControlLoader? loader = null;
            WriteReviewView? acquired = null;
            try
            {
                await page.ActivateAsync(token);
                var controls = new CuiControlRegistry();
                controls.RegisterImageSourceResolver(HavenPackagedSvgResolver.Resolve);
                // Mount the exact controls created and wired by the production page;
                // do not call its mount routine twice or substitute preview owners.
                controls.BindAuthoredControl("task-workspace-write-files", _ => Field<ComboBox>(page, "_workspaceWriteFiles"));
                controls.BindAuthoredControl("task-workspace-write-before", _ => Field<TextBox>(page, "_workspaceWriteBefore"));
                controls.BindAuthoredControl("task-workspace-write-after", _ => Field<TextBox>(page, "_workspaceWriteAfter"));
                loader = new(controls);
                loader.SetBindingContext(page); loader.SetActionDispatcher(page);
                var root = Assert.IsAssignableFrom<Control>(loader.Load(page.Document));
                loader.WireBindings(root);
                acquired = new(page, loader, root);
                acquired._window.Show(); acquired.Pump();
                return acquired;
            }
            catch (Exception primary)
            {
                try
                {
                    if (acquired is not null) await acquired.CloseAsync();
                    else
                    {
                        page.RequestRetirement(); await page.CloseAndDrainAsync(); loader?.Dispose();
                    }
                }
                catch (Exception cleanup) { throw new AggregateException("File-review UI setup and retained cleanup failed.", primary, cleanup); }
                throw;
            }
        }

        internal Button Button(string id) => AuthoredCuiControls.Enumerate(_root).OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == id);

        internal async Task ClickAsync(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Pump();
            var button = Button(id);
            Assert.True(button.IsEffectivelyEnabled, id + " must be enabled by its actual owner.");
            Assert.Same(_window, TopLevel.GetTopLevel(button));
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent, button));
            await _loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(20), token);
            Pump();
        }

        internal void Pump() { Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        internal Task CloseAsync() => _close ??= CloseCoreAsync();
        private async Task CloseCoreAsync()
        {
            var failures = new List<Exception>();
            Task? actions = null, pageClose = null;
            try { actions = _loader.WhenActionsIdleAsync(); }
            catch (Exception error) { failures.Add(error); }
            try { Page.RequestRetirement(); }
            catch (Exception error) { failures.Add(error); }
            try { pageClose = Page.CloseAndDrainAsync(); }
            catch (Exception error) { failures.Add(error); }
            // Capture both original joins before waiting. A failed authored action
            // cannot skip retirement of its page, and a pending one sees retirement.
            foreach (var actual in new[] { actions, pageClose }.OfType<Task>())
                try { await actual; }
                catch (Exception error) { failures.Add((Exception?)actual.Exception ?? error); }
            if (pageClose is { IsCompletedSuccessfully: true })
            {
                try { _window.Content = null; _window.Close(); }
                catch (Exception error) { failures.Add(error); }
                try { _loader.Dispose(); }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count != 0)
                throw new AggregateException("The exact authored actions and Task review page did not both close healthily.", failures);
        }
        public ValueTask DisposeAsync() => new(CloseAsync());
        private static T Field<T>(SpaceTaskWidgetPage page, string name) where T : class =>
            Assert.IsType<T>(typeof(SpaceTaskWidgetPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
    }

    private sealed class WriteReviewUnavailableReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Unavailable,
                "NO_ACTUAL_NATIVE_FRAME", "This source/control test does not establish native Home or provider readiness."));
        }
    }

    private sealed class WriteReviewSettings : IVersionedSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];
        public Task<T?> GetAsync<T>(string key, CancellationToken token) where T : class
        { token.ThrowIfCancellationRequested(); return Task.FromResult(_values.GetValueOrDefault(key) as T); }
        public Task SetAsync<T>(string key, T value, CancellationToken token) where T : class
        { token.ThrowIfCancellationRequested(); _values[key] = value; return Task.CompletedTask; }
        public Task RemoveAsync(string key, CancellationToken token)
        { token.ThrowIfCancellationRequested(); _values.Remove(key); return Task.CompletedTask; }
        public Task<SettingsExportManifest> ExportAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest value, CancellationToken token) => throw new NotSupportedException();
    }
}
