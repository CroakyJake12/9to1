using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using Haven.Desktop.Views.Pages.Tasks;
using HavenOS.Apps.Browse;
using Microsoft.Extensions.DependencyInjection;
using static Haven.Desktop.Tests.GamesNativeProjectTaskInput;

namespace Haven.Desktop.Tests;

/// <summary>
/// An opt-in native qualification borrower. Navigation mounts the maintained Spaces
/// factory and its source-issued Task selection; this fixture never creates a Task,
/// permission, grant, continuation, or file writer. An unsupported file-review owner
/// is an explicit failed qualification, not permission to reuse the cloud-use review.
/// </summary>
internal sealed class GamesNativeProjectTaskEditProbe
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly GamesNativeProjectTaskComposition _composition;
    private readonly GamesNativeProjectTaskInput _input;
    private readonly string _evidence;
    private readonly CancellationToken _appLifetime;
    private readonly CancellationTokenSource _lifetime;
    private readonly List<OwnedTaskView> _views = [];
    private readonly List<Task> _navigations = [];
    private readonly List<object> _observations = [];
    private readonly object _closeGate = new();
    private ProviderExecutionContext? _expected;
    private Task? _navigation;
    private Task? _close;
    private bool _retiring;

    private sealed class OwnedTaskView(ProviderExecutionContext expected, SpacesBrowseAppContentSession session)
    {
        internal ProviderExecutionContext Expected { get; } = expected;
        internal SpacesBrowseAppContentSession Session { get; } = session;
        internal Window? Window;
        internal SpaceTaskWidgetPage? Page;
        internal Task? Close;
    }

    internal GamesNativeProjectTaskEditProbe(GamesNativeProjectTaskComposition composition,
        GamesNativeProjectTaskInput input, string evidenceDirectory,
        CancellationToken appLifetime, CancellationToken hostLifetime)
    {
        ArgumentNullException.ThrowIfNull(composition); ArgumentNullException.ThrowIfNull(input);
        Require(Path.IsPathFullyQualified(evidenceDirectory) && Directory.Exists(evidenceDirectory),
            "Use the retained disposable qualification evidence directory.");
        Require(appLifetime.CanBeCanceled && hostLifetime.CanBeCanceled,
            "Borrow the real native application and host lifetimes.");
        appLifetime.ThrowIfCancellationRequested(); hostLifetime.ThrowIfCancellationRequested();
        _composition = composition; _input = input; _evidence = evidenceDirectory;
        _appLifetime = appLifetime;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(appLifetime, hostLifetime);
    }

    internal bool CanRetireOriginalViews => _close is { IsCompletedSuccessfully: true };
    internal Task? OriginalClose => _close;
    internal IReadOnlyList<object> Observations => _observations.ToArray();

    /// <summary>Pass this method directly to GamesBrowseAppContentFactory's navigate
    /// argument. It accepts only the exact Task route armed by the native Open action.</summary>
    internal bool QueueNavigation(BrowseNavigationIntent intent, Task actualGamesAction)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(intent); ArgumentNullException.ThrowIfNull(actualGamesAction);
        if (_retiring || _lifetime.IsCancellationRequested || _expected is not { } expected ||
            intent.Address.Value != Route(expected) || _navigation is not null) return false;
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _navigation = NavigateAsync(begin.Task, actualGamesAction, intent.Address, expected);
        _navigations.Add(_navigation);
        begin.SetResult();
        return true;
    }

    private async Task NavigateAsync(Task begin, Task actualGamesAction, AppContentAddress address,
        ProviderExecutionContext expected)
    {
        await begin;
        // This is the exact current Games action, not a timer or a replacement task.
        // The navigation owner cannot join it synchronously from inside its callback.
        await actualGamesAction;
        _lifetime.Token.ThrowIfCancellationRequested();
        await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            Require(!_retiring && _expected == expected, "The original Task navigation retired before mounting.");
            await ObserveExactAsync(expected, _lifetime.Token);
            var actor = await _composition.Home.Profiles.GetCurrentAsync(_lifetime.Token);
            Require(actor is not null && actor == _composition.Actor,
                "The original Home actor changed before native Tasks navigation.");
            var factory = SpacesBrowseAppContentFactory.BindOriginalSameProcess(_composition.Provider,
                _composition.Home, _appLifetime, _lifetime.Token);
            var session = factory.CreateSession(new(Guid.NewGuid(), address, actor!.ProfileId,
                BrowserTabPrivacy.Standard)) as SpacesBrowseAppContentSession
                ?? throw new InvalidOperationException("The actual Spaces factory did not supply its native session.");
            var owned = new OwnedTaskView(expected, session);
            _views.Add(owned); // Retain partial original before initialization or native callbacks.
            await session.InitializeAsync(_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            Require(!_retiring, "The original Task navigation retired during initialization.");
            var window = new Window
            {
                Title = "9to1 Games — original Task review qualification",
                Width = 1180, Height = 900, Content = session.OriginalNativeView
            };
            owned.Window = window;
            window.Show(); await SettleAsync(window, _lifetime.Token);
            await _input.VerifyWindowAsync(window, _lifetime.Token);
            var page = session.OriginalTaskViews.Single();
            owned.Page = page;
            Require(TopLevel.GetTopLevel(page) == window && page.IsEffectivelyVisible,
                "The source-issued Task widget was not mounted in its actual native window.");
            var selection = page.OriginalTaskSelection
                ?? throw new InvalidOperationException("The original Task widget has no source-issued selection.");
            Require(page.OriginalTaskSource.IsIssuedSelection(selection),
                "The native Task selection did not come from the maintained context owner.");
            var current = await page.OriginalTaskSource.ReadSelectionAsync(selection, _lifetime.Token);
            Require(Same(current.Snapshot, expected),
                "The actual native Task view resolved a different Task, Run or context.");
            await _input.CaptureAsync(window, "task-open-" + expected.TaskId.ToString("N"), _lifetime.Token);
            _observations.Add(new { Kind = "native-original-task-route", Address = address.Value,
                expected.TaskId, expected.ExecutionId, expected.ContextId, Window = Xid(window),
                SameHome = true, SourceIssuedSelection = true, Utc = DateTimeOffset.UtcNow });
        }).GetTask().Unwrap();
    }

    internal async Task<SpaceTaskWidgetPage> OpenOwnedTaskReviewAsync(GamesWorkspacePage games,
        Window gamesWindow, ProviderExecutionContext expected, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); DemandAlive(token);
        Require(TopLevel.GetTopLevel(games) == gamesWindow, "Use the actual admitted Games window.");
        var tasks = GamesTasks(games);
        Require(Same(tasks.State.AcknowledgedContext, expected) && tasks.State.TaskRoute == Route(expected),
            "Games no longer observes the exact original Task requested for review.");
        await ObserveExactAsync(expected, token);
        if (_views.SingleOrDefault(view => Same(view.Expected, expected)) is { Page: { } existing, Window: { IsVisible: true } })
            return existing;
        Require(_navigation is null, "A previous original Task navigation has not been retired or observed.");
        _expected = expected;
        await _input.ClickAsync(gamesWindow, GamesControl<Button>(games, "agent-open"), token);
        await WaitAsync(() => _navigation is not null, "The actual Games Open task action did not publish its navigation.", token);
        var navigation = _navigation!;
        await navigation; // Never detach this native session acquisition on a caller timeout.
        if (ReferenceEquals(_navigation, navigation)) _navigation = null;
        token.ThrowIfCancellationRequested();
        var view = _views.Single(value => Same(value.Expected, expected));
        return view.Page ?? throw new InvalidOperationException("The exact Task navigation returned without its native widget.");
    }

    /// <summary>Read-only mode observes absence without inventing a permission prompt:
    /// built-in read_file is a read-only capability. Edit mode refuses missing or
    /// unrelated review ownership. No current cloud-use response is a file grant.</summary>
    internal async Task<object> InspectPermissionAsync(ProviderExecutionContext expected,
        bool allowEdit, string project, string sourceRelativePath, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); DemandAlive(token);
        var sourcePath = FixtureSource(project, sourceRelativePath);
        var sourceHash = HashFile(sourcePath);
        var owned = _views.Single(value => Same(value.Expected, expected));
        var page = owned.Page ?? throw new InvalidOperationException("Open the original native Task view first.");
        var window = owned.Window ?? throw new InvalidOperationException("The original Task view has no native window.");
        await _input.ClickAsync(window, TaskControl<Button>(page, "space-task-refresh"), token);
        var canonical = _composition.Provider.GetRequiredService<TaskExecutionCoordinator>();
        var snapshot = await ObserveExactAsync(expected, token);
        var review = await canonical.ReadOriginalTaskPermissionReviewAsync(expected.TaskId, expected.ExecutionId, token);
        object observation;
        if (review is null)
        {
            observation = new { Kind = "no-source-issued-task-permission", expected.TaskId, expected.ExecutionId,
                expected.ContextId, snapshot.State, snapshot.PersistenceRevision, Source = sourceRelativePath,
                SourceSha256 = sourceHash, AllowEdit = allowEdit, ReviewDecisionIssued = false,
                ReadOnlyAbsenceIsNotFailure = !allowEdit, Utc = DateTimeOffset.UtcNow };
        }
        else
        {
            Require(Same(review.CanonicalTaskContext, expected) && review.Request.ExecutionId == expected.ExecutionId,
                "The source-issued permission review belongs to a different original Task or Run.");
            await WaitAsync(() => TaskControlOrNull<Button>(page, "task-permission-review-trigger")
                is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "The original Task review was not exposed by its actual native control.", token);
            await _input.ClickAsync(window, TaskControl<Button>(page, "task-permission-review-trigger"), token);
            await WaitAsync(() => page.TryGetValue("PermissionOpen", out var value) && value is true,
                "The actual Task permission review did not open.", token);
            var displayed = typeof(SpaceTaskWidgetPage).GetField("_permissionReview", PrivateInstance)?.GetValue(page)
                as TaskRunOriginalTaskPermissionReview
                ?? throw new InvalidOperationException("The mounted Task review retained no owner-issued request.");
            Require(Same(displayed.CanonicalTaskContext, expected) && displayed.Request.Id == review.Request.Id
                && displayed.Request.ActionId == review.Request.ActionId,
                "The displayed request changed between the original source read and native review.");
            var fresh = await canonical.ReadOriginalTaskPermissionReviewAsync(expected.TaskId, expected.ExecutionId, token);
            Require(fresh is not null && fresh.Request.Id == displayed.Request.Id && Same(fresh.CanonicalTaskContext, expected),
                "The actual request retired during native review; no decision was issued.");
            observation = new { Kind = "source-issued-task-permission-inspected", expected.TaskId, expected.ExecutionId,
                expected.ContextId, snapshot.State, snapshot.PersistenceRevision, Source = sourceRelativePath,
                SourceSha256 = sourceHash, Request = SafeRequest(displayed), AllowEdit = allowEdit,
                ReviewDecisionIssued = false, Utc = DateTimeOffset.UtcNow };
        }
        Require(HashFile(sourcePath) == sourceHash,
            "The fixture source changed while no reviewed file-edit response had been issued.");
        _observations.Add(observation);
        await WriteEvidenceAsync("task-review-" + expected.TaskId.ToString("N") + ".json", observation);
        await _input.CaptureAsync(window, "task-review-" + expected.TaskId.ToString("N"), token);
        if (allowEdit)
            throw new InvalidOperationException(review is null
                ? "Reviewed edit remains unqualified: this exact Task has no source-issued file-edit review. No grant or harness write was substituted."
                : "Reviewed edit remains unqualified: the maintained Task review has no typed original file/action/arguments/source-revision binding. A remote-model-use decision cannot grant a file edit.");
        Require(review is null,
            "The local read-only fixture unexpectedly requested another Task permission; inspect its actual owner instead of approving it as file access.");
        return observation;
    }

    /// <summary>Submits an actual model-owned request and approves one exact source-issued
    /// write through the native Task review. This helper only observes project bytes;
    /// the maintained original workspace owner remains the sole mutation producer.</summary>
    internal async Task<object> RunEditAsync(GamesWorkspacePage games, Window gamesWindow,
        string project, string sourceRelativePath, string baselineSource, string targetLiteral,
        Func<CancellationToken, Task> pumpHome, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); DemandAlive(token); ArgumentNullException.ThrowIfNull(pumpHome);
        var sourcePath = FixtureSource(project, sourceRelativePath);
        Require(targetLiteral.Length != 0 && targetLiteral.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'),
            "Use the disposable fixture's literal token, not source code or an expression.");
        var lines = baselineSource.Split('\n');
        var matches = lines.Where(line => line.StartsWith("    public const string EDIT_TARGET = \"", StringComparison.Ordinal)
            && line.TrimEnd('\r').EndsWith("\";", StringComparison.Ordinal)).ToArray();
        Require(matches.Length == 1, "The disposable script must contain exactly one typed EDIT_TARGET string constant.");
        var oldLine = matches[0]; var newlineSuffix = oldLine.EndsWith('\r') ? "\r" : "";
        lines[Array.IndexOf(lines, oldLine)] = "    public const string EDIT_TARGET = \"" + targetLiteral + "\";" + newlineSuffix;
        var expectedSource = string.Join('\n', lines);
        Require(expectedSource != baselineSource && File.ReadAllText(sourcePath) == baselineSource
            && HashFile(sourcePath) == HashText(baselineSource),
            "The requested one-line edit is not based on the exact current saved UTF-8 fixture source.");
        var selected = typeof(GamesWorkspacePage).GetField("_source", PrivateInstance)?.GetValue(games) as GamesSourceSnapshot;
        Require(selected is not null && selected.RelativePath == sourceRelativePath && selected.Text == baselineSource
            && selected.Sha256 == HashText(baselineSource) && !games.HasDirtySource,
            "Open the exact saved source in Games before the explicit reviewed-edit request.");
        var beforeFiles = FileHashes(project);
        var tasks = GamesTasks(games); var previous = tasks.State.AcknowledgedContext;
        ProviderExecutionContext? acknowledged = null;
        TaskExecutionSnapshot? final = null;
        SpaceTaskWidgetPage? reviewPage = null;
        Window? reviewWindow = null;
        TaskRunWorkspaceWriteReview? reviewed = null;
        TaskRunWorkspaceWriteDecision? decision = null;
        Exception? failure = null; var cleanup = new List<Exception>();
        var submitted = false; var exactStop = false; var nativeAllowInvoked = false;
        var exactAgentWrite = false; var fixtureIntegrity = false; object? receipt = null;
        var instruction = "In this disposable qualification project, read scripts/Logic.cs through the original project tools. " +
            "Request the existing reviewed file-edit permission, then change only the string literal of the existing " +
            "const string EDIT_TARGET to \"" + targetLiteral + "\". Preserve every other byte and every other file. " +
            "Do not run commands, browse, create files or change project settings. Do not work around a denied or unavailable " +
            "permission. Report the actual result and stop. This is test source, not assessed coursework.";
        try
        {
            Require(tasks.State.CanSubmit && !games.HasActiveWork,
                "The prior exact Task has not settled enough to admit a new explicit native edit request.");
            await _input.TypeAsync(gamesWindow, GamesControl<TextBox>(games, "agent-instruction"), instruction, token);
            await _input.CaptureAsync(gamesWindow, "edit-request-reviewed", token);
            await _input.ClickAsync(gamesWindow, GamesControl<Button>(games, "agent-submit"), token);
            submitted = true;
            var timer = Stopwatch.StartNew();
            while (tasks.State.AcknowledgedContext is not { } actual || Same(actual, previous))
            {
                token.ThrowIfCancellationRequested();
                Require(timer.Elapsed < TimeSpan.FromSeconds(120), "The native edit request produced no new canonical acknowledgement.");
                await pumpHome(token); DemandFixtureUnchanged(project, beforeFiles);
                await Task.Delay(30, token);
            }
            acknowledged = tasks.State.AcknowledgedContext!;
            Require(acknowledged.TaskId != Guid.Empty && acknowledged.ExecutionId != Guid.Empty && acknowledged.ContextId != Guid.Empty
                && !Same(acknowledged, previous), "The edit request did not acknowledge a distinct actual Task/Run/context.");
            await ObserveExactAsync(acknowledged, token);
            await WaitAsync(() => GamesControl<Button>(games, "agent-open").IsEffectivelyEnabled,
                "The acknowledged edit Task could not be opened through the actual Games control.", token);
            reviewPage = await OpenOwnedTaskReviewAsync(games, gamesWindow, acknowledged, token);
            reviewWindow = _views.Single(view => Same(view.Expected, acknowledged)).Window
                ?? throw new InvalidOperationException("The original Task review has no actual native window.");
            var canonical = _composition.Provider.GetRequiredService<TaskExecutionCoordinator>();
            timer.Restart();
            TaskRunWorkspaceWriteReview? pending = null;
            while (pending is null)
            {
                token.ThrowIfCancellationRequested(); await pumpHome(token);
                DemandFixtureUnchanged(project, beforeFiles);
                final = await ObserveExactAsync(acknowledged, token);
                pending = await canonical.ReadOriginalTaskWorkspaceWriteReviewAsync(acknowledged.TaskId, acknowledged.ExecutionId, token);
                if (pending is not null) break;
                if (Terminal(final.State) || final.State is TaskExecutionLifecycle.Blocked or TaskExecutionLifecycle.Suspended
                    || timer.Elapsed >= TimeSpan.FromSeconds(90))
                {
                    var missing = new { Kind = "no-original-workspace-write-review", acknowledged.TaskId,
                        acknowledged.ExecutionId, acknowledged.ContextId, final.State, final.PersistenceRevision,
                        Source = sourceRelativePath, BaselineSha256 = HashText(baselineSource),
                        ReviewDecisionIssued = false, Utc = DateTimeOffset.UtcNow };
                    _observations.Add(missing); await WriteEvidenceAsync("missing-workspace-write-review.json", missing);
                    await _input.CaptureAsync(reviewWindow, "missing-workspace-write-review", token);
                    throw new InvalidOperationException("Reviewed edit remains unqualified: the exact Task produced no genuine pending workspace file review. No cloud, manual or FullAccess grant was substituted.");
                }
                await Task.Delay(40, token);
            }
            DemandExactWriteReview(pending, acknowledged, await ObserveExactAsync(acknowledged, token),
                project, sourceRelativePath, baselineSource, expectedSource);
            await _input.ClickAsync(reviewWindow, TaskControl<Button>(reviewPage, "space-task-refresh"), token);
            await WaitAsync(() => TaskControlOrNull<Button>(reviewPage, "task-workspace-write-review-trigger")
                is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "The actual native Task page did not expose its pending workspace write.", token);
            await _input.ClickAsync(reviewWindow, TaskControl<Button>(reviewPage, "task-workspace-write-review-trigger"), token);
            await WaitAsync(() => reviewPage.TryGetValue("WorkspaceWriteOpen", out var open) && open is true,
                "The native workspace file review did not open.", token);
            reviewed = reviewPage.OriginalWorkspaceWriteReview
                ?? throw new InvalidOperationException("The displayed workspace review retained no exact owner-issued request.");
            DemandSameWriteReview(pending, reviewed);
            final = await ObserveExactAsync(acknowledged, token);
            DemandExactWriteReview(reviewed, acknowledged, final, project, sourceRelativePath, baselineSource, expectedSource);
            var before = TaskControl<TextBox>(reviewPage, "task-workspace-write-before");
            var after = TaskControl<TextBox>(reviewPage, "task-workspace-write-after");
            Require(before.IsReadOnly && after.IsReadOnly && before.Text == baselineSource && after.Text == expectedSource,
                "The actual native before/after controls do not display the complete exact file change.");
            Require(reviewPage.AcknowledgedWorkspaceWriteDecision is null,
                "A new native review unexpectedly retained an earlier workspace decision.");
            await _input.CaptureAsync(reviewWindow, "workspace-write-before-allow", token);
            var previewEvidence = new { Kind = "native-original-workspace-write-preview", Review = SafeWriteReview(reviewed),
                CompleteBeforeAndAfterText = true, SourceUnchanged = true, Window = Xid(reviewWindow), Utc = DateTimeOffset.UtcNow };
            // The actual source is re-read after the preview/capture await. This observation
            // never substitutes for the owner's independent final source/actor checks.
            var fresh = await canonical.ReadOriginalTaskWorkspaceWriteReviewAsync(acknowledged.TaskId, acknowledged.ExecutionId, token)
                ?? throw new InvalidOperationException("The exact workspace review retired before the native response.");
            DemandSameWriteReview(reviewed, fresh);
            DemandExactWriteReview(fresh, acknowledged, await ObserveExactAsync(acknowledged, token),
                project, sourceRelativePath, baselineSource, expectedSource);
            var actor = await _composition.Home.Profiles.GetCurrentAsync(token);
            Require(actor is not null && actor == _composition.Actor, "The actual Home actor changed before native file approval.");
            DemandFixtureUnchanged(project, beforeFiles);
            Require(ReferenceEquals(reviewPage.OriginalWorkspaceWriteReview, reviewed),
                "The displayed original request changed while its native approval was being prepared.");
            _observations.Add(previewEvidence); await WriteEvidenceAsync("workspace-write-preview.json", previewEvidence);
            DemandFixtureUnchanged(project, beforeFiles);
            nativeAllowInvoked = true;
            await _input.ClickAsync(reviewWindow, TaskControl<Button>(reviewPage, "task-workspace-write-allow"), token);
            await WaitAsync(() => reviewPage.AcknowledgedWorkspaceWriteDecision is not null,
                "The actual native workspace response returned no owning acknowledgement.", token);
            decision = reviewPage.AcknowledgedWorkspaceWriteDecision!;
            DemandWriteDecision(reviewed, decision);
            Require(decision.State == TaskRunWorkspaceWriteReviewState.Approved,
                "The original file owner did not acknowledge the requested one-use approval.");
            _observations.Add(new { Kind = "native-workspace-write-acknowledged", Decision = decision,
                Window = Xid(reviewWindow), Utc = DateTimeOffset.UtcNow });
            // Approval releases this SAME waiting action. No Resume, replacement task,
            // direct tool invocation or fixture write is used by the qualification.
            timer.Restart();
            while (true)
            {
                token.ThrowIfCancellationRequested(); await pumpHome(token);
                final = await ObserveExactAsync(acknowledged, token);
                var nextReview = await canonical.ReadOriginalTaskWorkspaceWriteReviewAsync(acknowledged.TaskId, acknowledged.ExecutionId, token);
                Require(nextReview is null || !nextReview.CanRespond,
                    "The model requested another file write; this fixture approves exactly one reviewed action.");
                if (Terminal(final.State) && !tasks.State.Observing && !tasks.State.Stopping) break;
                Require(timer.Elapsed < TimeSpan.FromSeconds(120), "The approved original action and Task did not settle within the native qualification deadline.");
                await Task.Delay(40, token);
            }
            Require(final.State == TaskExecutionLifecycle.Completed,
                "The reviewed agent edit did not complete its actual canonical Task.");
            DemandFixtureAfterDecision(project, beforeFiles, sourceRelativePath, expectedSource, requireChanged: true);
            Require(File.ReadAllText(sourcePath) == expectedSource && HashFile(sourcePath) == HashText(expectedSource),
                "The actual agent-owned saved edit does not equal the one reviewed constant change.");
            var action = final.Plan.SingleOrDefault(node => node.ActionId == reviewed.ActionId);
            Require(action is { State: TaskPlanNodeState.Completed, Acceptance: not null,
                OriginalOperationOutcome.RequestedOperationCompleted: true }
                && action.Acceptance.AttemptId == reviewed.CanonicalTaskContext.AttemptId
                && action.OriginalToolIntent is { } intent && intent.ToolName == reviewed.ToolName
                && SameHash(intent.CallDigest, reviewed.OriginalCallSha256),
                "The exact reviewed action has no canonical owning acceptance for the actual source mutation.");
            exactAgentWrite = true;
            await _input.ClickAsync(reviewWindow, TaskControl<Button>(reviewPage, "space-task-refresh"), token);
            await _input.CaptureAsync(reviewWindow, "workspace-write-completed", token);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            // The same actual reply is retained before UI publication. Recover it if
            // the caller withdrew after the native click but before observing the reply.
            if (reviewed is not null && nativeAllowInvoked && reviewPage?.AcknowledgedWorkspaceWriteDecision is { } response)
            {
                try { DemandWriteDecision(reviewed, response); decision = response; }
                catch (Exception error) { cleanup.Add(error); }
            }
            using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (acknowledged is not null)
            {
                try
                {
                    final = await ObserveExactAsync(acknowledged, stopDeadline.Token);
                    if (!Terminal(final.State))
                    {
                        var owned = _views.SingleOrDefault(view => Same(view.Expected, acknowledged));
                        if (owned?.Page is { } taskPage && owned.Window is { IsVisible: true } taskWindow)
                        {
                            await _input.ClickAsync(taskWindow, TaskControl<Button>(taskPage, "space-task-refresh"), stopDeadline.Token);
                            await WaitAsync(() => TaskControlOrNull<Button>(taskPage, "space-task-stop") is { IsEffectivelyEnabled: true },
                                "The exact original Task Stop did not become available.", stopDeadline.Token);
                            await _input.ClickAsync(taskWindow, TaskControl<Button>(taskPage, "space-task-stop"), stopDeadline.Token);
                        }
                        else
                        {
                            Require(Same(tasks.State.AcknowledgedContext, acknowledged),
                                "Games changed to another Task; failure cleanup must not stop it.");
                            await _input.ClickAsync(gamesWindow, GamesControl<Button>(games, "agent-stop"), stopDeadline.Token);
                        }
                        do
                        {
                            final = await ObserveExactAsync(acknowledged, stopDeadline.Token);
                            if (Terminal(final.State) && !tasks.State.Observing && !tasks.State.Stopping) break;
                            await Task.Delay(40, stopDeadline.Token);
                        } while (true);
                        Require(final.State == TaskExecutionLifecycle.Cancelled,
                            "The exact native Stop was not acknowledged as canonical cancellation.");
                        exactStop = true;
                    }
                    else
                        await WaitAsync(() => !tasks.State.Observing && !tasks.State.Stopping,
                            "The terminal Task still has an unsettled original Games observation.", stopDeadline.Token);
                }
                catch (Exception error) { cleanup.Add(error); }
            }
            // A decision can complete during the exact Stop join above. Never infer
            // permission from changed bytes, a disappeared prompt or an expected hash.
            if (reviewed is not null && nativeAllowInvoked && reviewPage?.AcknowledgedWorkspaceWriteDecision is { } settledResponse)
            {
                try { DemandWriteDecision(reviewed, settledResponse); decision = settledResponse; }
                catch (Exception error) { cleanup.Add(error); }
            }
            try
            {
                if (decision?.State == TaskRunWorkspaceWriteReviewState.Approved)
                    DemandFixtureAfterDecision(project, beforeFiles, sourceRelativePath, expectedSource, requireChanged: exactAgentWrite);
                else DemandFixtureUnchanged(project, beforeFiles);
                fixtureIntegrity = true;
            }
            catch (Exception error) { cleanup.Add(error); }
            string? observedSourceSha256 = null;
            try { if (File.Exists(sourcePath)) observedSourceSha256 = HashFile(sourcePath); }
            catch (Exception error) { cleanup.Add(error); }
            receipt = new
            {
                Kind = "native-agent-reviewed-edit", Submitted = submitted, Acknowledged = acknowledged,
                FinalTask = final, NativeFailureStopAcknowledged = exactStop, FixtureIntegrity = fixtureIntegrity,
                BaselineSha256 = HashText(baselineSource), ExpectedOneLineEditSha256 = HashText(expectedSource),
                ObservedSourceSha256 = observedSourceSha256, NativeAllowInvoked = nativeAllowInvoked,
                ReviewedFileDecision = decision, AgentWriteQualified = exactAgentWrite && failure is null && cleanup.Count == 0,
                ReloadCheckPlayReopenQualified = false,
                Failure = failure?.ToString(), Cleanup = cleanup.Select(error => error.ToString()).ToArray(),
                OriginalTaskUi = _observations.ToArray(), Utc = DateTimeOffset.UtcNow,
                Boundary = "Native pointer approval admits only the exact source-issued workspace action. Saved bytes and canonical action acceptance are independently observed. Reload, Check, Play and reopen remain the caller's separate qualification."
            };
            try { await WriteEvidenceAsync("native-reviewed-edit-receipt.json", receipt); }
            catch (Exception error) { cleanup.Add(error); }
        }
        if (cleanup.Count != 0)
            throw new AggregateException("The native reviewed-edit gate and retained exact cleanup did not both succeed.",
                failure is null ? cleanup : new[] { failure }.Concat(cleanup));
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Require(exactAgentWrite && decision?.State == TaskRunWorkspaceWriteReviewState.Approved && receipt is not null,
            "The actual reviewed agent write has no complete successful receipt.");
        return receipt!;
    }

    private static void DemandExactWriteReview(TaskRunWorkspaceWriteReview review,
        ProviderExecutionContext expected, TaskExecutionSnapshot current, string project,
        string relative, string before, string after)
    {
        Require(Same(review.CanonicalTaskContext, expected) && Same(current, expected)
            && review.CanonicalTaskContext.PersistenceRevision == current.PersistenceRevision
            && review.RequestId != Guid.Empty && review.ActionId != Guid.Empty
            && review.CanonicalTaskContext.AttemptId is { } attemptId && attemptId != Guid.Empty
            && current.Attempts.Any(attempt => attempt.Id == attemptId)
            && current.OwnerBinding is not null && review.Owner == current.OwnerBinding && review.CanRespond,
            "The pending workspace request is not bound to this current original Task, Run, attempt and actor.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        Require(Path.IsPathFullyQualified(review.CanonicalWorkspaceRoot)
            && Path.TrimEndingDirectorySeparator(Path.GetFullPath(review.CanonicalWorkspaceRoot)) == root
            && review.ToolName is "write_file" or "replace_in_file" or "apply_change_set"
            && ValidHash(review.OriginalCallSha256) && ValidHash(review.SourceManifestSha256),
            "The original workspace request does not name the exact disposable project and supported file action.");
        var action = current.Plan.SingleOrDefault(node => node.ActionId == review.ActionId);
        Require(action is { Acceptance: null, OriginalToolIntent: { } intent }
            && action.State is TaskPlanNodeState.Pending or TaskPlanNodeState.Running or TaskPlanNodeState.WaitingSafeBoundary
            && intent.ToolName == review.ToolName && intent.CanonicalWorkspaceRoot == review.CanonicalWorkspaceRoot
            && SameHash(intent.CallDigest, review.OriginalCallSha256),
            "The review is not attached to the actual registered original action and exact call digest.");
        Require(review.Files.Count == 1, "The fixture permits one scripts/Logic.cs edit, not a multi-file or created-file request.");
        var file = review.Files[0]; var utf8 = new UTF8Encoding(false, true);
        Require(file.RelativePath == relative && relative == "scripts/Logic.cs" && file.Existed && !file.BeforeHasUtf8Bom
            && file.BeforeText == before && file.AfterText == after
            && file.BeforeBytes == utf8.GetByteCount(before) && file.AfterBytes == utf8.GetByteCount(after)
            && SameHash(file.BeforeSha256, HashText(before)) && SameHash(file.AfterSha256, HashText(after)),
            "The genuine native review does not describe exactly the original UTF-8 file and one requested constant change.");
    }

    private static void DemandSameWriteReview(TaskRunWorkspaceWriteReview expected, TaskRunWorkspaceWriteReview actual) =>
        Require(expected.RequestId == actual.RequestId && expected.ActionId == actual.ActionId
            && Same(expected.CanonicalTaskContext, actual.CanonicalTaskContext)
            && expected.CanonicalTaskContext.AttemptId == actual.CanonicalTaskContext.AttemptId
            && expected.CanonicalTaskContext.PersistenceRevision == actual.CanonicalTaskContext.PersistenceRevision
            && expected.Owner == actual.Owner && expected.ToolName == actual.ToolName
            && expected.CanonicalWorkspaceRoot == actual.CanonicalWorkspaceRoot
            && SameHash(expected.OriginalCallSha256, actual.OriginalCallSha256)
            && SameHash(expected.SourceManifestSha256, actual.SourceManifestSha256)
            && expected.Files.SequenceEqual(actual.Files) && actual.CanRespond,
            "The exact source-issued workspace request changed during native review.");

    private static void DemandWriteDecision(TaskRunWorkspaceWriteReview reviewed, TaskRunWorkspaceWriteDecision response) =>
        Require(response.RequestId == reviewed.RequestId && response.ActionId == reviewed.ActionId
            && Same(response.CanonicalTaskContext, reviewed.CanonicalTaskContext)
            && response.CanonicalTaskContext.AttemptId == reviewed.CanonicalTaskContext.AttemptId
            && response.State is TaskRunWorkspaceWriteReviewState.Approved or TaskRunWorkspaceWriteReviewState.Denied or TaskRunWorkspaceWriteReviewState.Retired,
            "The actual native response did not acknowledge this exact original file request and action.");

    private static object SafeWriteReview(TaskRunWorkspaceWriteReview review) => new
    {
        review.RequestId, review.CanonicalTaskContext, review.ActionId, review.ToolName,
        review.CanonicalWorkspaceRoot, review.OriginalCallSha256, review.SourceManifestSha256, review.State,
        Files = review.Files.Select(file => new { file.RelativePath, file.Existed, file.BeforeSha256,
            file.BeforeBytes, file.BeforeHasUtf8Bom, file.AfterSha256, file.AfterBytes }).ToArray()
    };

    internal static void DemandFixtureAfterDecision(string project, IReadOnlyDictionary<string, string> baseline,
        string editedRelativePath, string expectedSource, bool requireChanged)
    {
        var current = FileHashes(project); var afterHash = HashText(expectedSource);
        Require(current.Count == baseline.Count && baseline.All(entry => current.TryGetValue(entry.Key, out var hash)
            && (entry.Key == editedRelativePath ? hash == afterHash || !requireChanged && hash == entry.Value : hash == entry.Value)),
            "The agent changed, created or removed bytes beyond the exact approved scripts/Logic.cs replacement.");
    }

    private static bool ValidHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool SameHash(string? first, string? second) => ValidHash(first) && ValidHash(second)
        && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal Task CloseAsync()
    {
        lock (_closeGate)
        {
            if (_close is not null) return _close;
            _retiring = true;
            var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseCoreAsync(begin.Task); begin.SetResult(); return _close;
        }
    }

    private async Task CloseCoreAsync(Task begin)
    {
        await begin;
        var errors = new List<Exception>();
        try { _lifetime.Cancel(); } catch (Exception error) { errors.Add(error); }
        // Join acquisition before taking the final cohort: it may have retained a
        // partially initialized Spaces session before cancellation became visible.
        foreach (var navigation in _navigations.ToArray())
            try { await navigation; }
            catch (OperationCanceledException error) when (navigation.IsCanceled && _lifetime.IsCancellationRequested
                && error.CancellationToken == _lifetime.Token) { }
            catch (Exception error) { errors.Add((Exception?)navigation.Exception ?? error); }
        foreach (var view in _views)
            try { view.Close ??= view.Session.CloseAndDrainAsync(); }
            catch (Exception error) { errors.Add(error); }
        foreach (var view in _views)
        {
            if (view.Close is null) continue;
            try { await view.Close; }
            catch (Exception error) { errors.Add((Exception?)view.Close.Exception ?? error); }
            if (view.Session.CanRetireOriginalView && view.Window is { } window)
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() => { window.Content = null; window.Close(); });
                }
                catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count != 0) throw new AggregateException("Original native Task views did not retire cleanly; retain Home and provider dependencies.", errors);
        _lifetime.Dispose();
    }

    private void DemandAlive(CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); _lifetime.Token.ThrowIfCancellationRequested();
        Require(!_retiring, "The original Task qualification borrower is retiring.");
    }

    private async Task<TaskExecutionSnapshot> ObserveExactAsync(ProviderExecutionContext expected, CancellationToken token)
    {
        var observed = await _composition.Provider.GetRequiredService<TaskExecutionCoordinator>()
            .ReadAuthorizedTaskObservationAsync(expected.TaskId, token);
        Require(observed.Disposition == TaskObservationDisposition.Authorized && Same(observed.Snapshot, expected),
            "The actual Task owner did not authorize this exact Task/Run/context observation.");
        return observed.Snapshot!;
    }

    private async Task WriteEvidenceAsync(string name, object evidence)
    {
        await File.WriteAllTextAsync(Path.Combine(_evidence, name), JsonSerializer.Serialize(evidence,
            new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
    }

    private static object SafeRequest(TaskRunOriginalTaskPermissionReview review) => new
    {
        review.CanonicalTaskContext, review.CanRespond, review.Request.Id, review.Request.ExecutionId,
        review.Request.ActionId, review.Request.Type, review.Request.Title, review.Request.Explanation,
        review.Request.RequestingComponentId, review.Request.RequestingComponentName,
        review.Request.ProviderName, review.Request.AllowedActions, review.Request.State,
        review.Request.CanResume, review.Request.CanRetry,
        AcknowledgedDecision = review.AcknowledgedDecision?.Kind
    };

    private static string FixtureSource(string project, string relative)
    {
        Require(Path.IsPathFullyQualified(project) && relative == "scripts/Logic.cs",
            "This disposable qualification reviews only its original scripts/Logic.cs fixture.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        Require(Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0,
            "The disposable project is unavailable or became a filesystem link.");
        var path = Path.Combine(root, relative);
        GamesProjectPaths.DemandUnlinkedPath(path);
        Require(File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0,
            "The exact source fixture is unavailable or became a filesystem link.");
        return path;
    }

    private static Dictionary<string, string> FileHashes(string project)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var directories = new Stack<string>(); directories.Push(Path.GetFullPath(project));
        while (directories.TryPop(out var directory))
        {
            Require((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0, "The fixture directory became a filesystem link.");
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                Require((attributes & FileAttributes.ReparsePoint) == 0, "The fixture entry became a filesystem link.");
                if ((attributes & FileAttributes.Directory) != 0) directories.Push(entry);
                else result.Add(Path.GetRelativePath(project, entry).Replace('\\', '/'), HashFile(entry));
            }
        }
        return result;
    }

    private static void DemandFixtureUnchanged(string project, IReadOnlyDictionary<string, string> expected)
    {
        var current = FileHashes(project);
        Require(current.Count == expected.Count && expected.All(entry => current.TryGetValue(entry.Key, out var hash) && hash == entry.Value),
            "The agent changed, created or removed fixture bytes before a genuine reviewed file decision. No such mutation is a successful qualification.");
    }

    private static bool Terminal(TaskExecutionLifecycle state) => state is
        TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Failed or TaskExecutionLifecycle.Cancelled;
    private static bool Same(TaskExecutionSnapshot? actual, ProviderExecutionContext? expected) => actual is not null && expected is not null
        && actual.TaskId == expected.TaskId && actual.ExecutionId == expected.ExecutionId && actual.ContextId == expected.ContextId;
    private static bool Same(ProviderExecutionContext? actual, ProviderExecutionContext? expected) => actual is not null && expected is not null
        && actual.TaskId == expected.TaskId && actual.ExecutionId == expected.ExecutionId && actual.ContextId == expected.ContextId;
    private static string Route(ProviderExecutionContext context) => $"9to1://spaces/task/{context.TaskId:D}/{context.ExecutionId:D}";
    private static IGamesProjectTaskSession GamesTasks(GamesWorkspacePage page) =>
        typeof(GamesWorkspacePage).GetField("_projectTasks", PrivateInstance)?.GetValue(page) as IGamesProjectTaskSession
        ?? throw new InvalidOperationException("The original Games task borrower is unavailable.");
    private static T GamesControl<T>(GamesWorkspacePage page, string key) where T : Control =>
        page.GetVisualDescendants().OfType<T>().Single(control => control.Name == "games-" + key);
    private static T? TaskControlOrNull<T>(SpaceTaskWidgetPage page, string name) where T : Control =>
        page.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);
    private static T TaskControl<T>(SpaceTaskWidgetPage page, string name) where T : Control =>
        TaskControlOrNull<T>(page, name) ?? throw new InvalidOperationException("The original native Task control is not mounted: " + name);
}
