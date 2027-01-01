using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Haven.Desktop.Views.Pages.ActionGraph;
using Haven.UI;
using Haven.UI.Components;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Haven.Infrastructure.Tests;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Actual SQLite, approval owner and Chat loop; model/browser effects are controlled
/// fixtures. These tests do not assert installed browser, GPU or model qualification.</summary>
public sealed class ConversationApprovalPolicyTests
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    private static Conversation Chat(bool temporary = false) => new(Guid.NewGuid(), HavenMode.Chat,
        ConversationKind.Chat, "Approval fixture", null, null, false, temporary,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    private static OllamaToolCall Call(string name = "browser_snapshot") => new(name,
        new Dictionary<string, JsonElement>(), "original-call");
    private static WorkspaceToolResult Completed() => new(
        new ToolActivity(Guid.NewGuid(), "Observed action", "Actual controlled result", true, TimeSpan.Zero, DateTimeOffset.UtcNow),
        "Actual controlled result");

    [Fact]
    public async Task Legacy_defaults_to_ask_and_saved_choice_survives_store_restart_without_changing_other_chats()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        var store = new SqliteConversationApprovalPolicyStore(database.Database);
        var a = Chat(); var b = Chat();
        var initial = await store.ReadAsync(a.Id, _token);
        Assert.Equal(ConversationApprovalLevel.AlwaysAsk, initial.Level);
        Assert.Equal(0, initial.Revision);
        var saved = await store.CompareExchangeAsync(a.Id, initial.Revision, ConversationApprovalLevel.AllowBasicCommands, _token);
        var restarted = new SqliteConversationApprovalPolicyStore(database.Database);
        Assert.Equal(saved, await restarted.ReadAsync(a.Id, _token));
        Assert.Equal(ConversationApprovalLevel.AlwaysAsk, (await restarted.ReadAsync(b.Id, _token)).Level);
        Assert.Null(await database.Conversations.GetAsync(a.Id, _token));
        Assert.Empty(await database.Conversations.GetMessagesAsync(a.Id, _token));
    }

    [Fact]
    public async Task Two_stale_writers_cannot_overwrite_the_same_saved_revision()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        var first = new SqliteConversationApprovalPolicyStore(database.Database);
        var second = new SqliteConversationApprovalPolicyStore(database.Database);
        var id = Guid.NewGuid();
        var a = await first.ReadAsync(id, _token);
        var b = await second.ReadAsync(id, _token);
        var accepted = await first.CompareExchangeAsync(id, a.Revision, ConversationApprovalLevel.AllowBasicCommands, _token);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            second.CompareExchangeAsync(id, b.Revision, ConversationApprovalLevel.TrustedAccess, _token));
        Assert.Equal(accepted, await second.ReadAsync(id, _token));
    }

    [Fact]
    public async Task Temporary_choice_stays_in_session_until_the_same_chat_is_explicitly_saved()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        var chat = Chat(temporary: true);
        var initial = await rig.Owner.ReadAsync(chat, _token);
        var chosen = await rig.Owner.SetAsync(chat, initial, ConversationApprovalLevel.AllowBasicCommands, _token);
        Assert.True(chosen.SessionOnly);
        Assert.Equal(0, await database.ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE name='conversation_approval_policy';", _token));
        using var restarted = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        Assert.Equal(ConversationApprovalLevel.AlwaysAsk, (await restarted.Owner.ReadAsync(chat, _token)).Level);
        var saved = await rig.Owner.ReadAsync(chat with { IsTemporary = false }, _token);
        Assert.False(saved.SessionOnly);
        Assert.Equal(chosen.Level, saved.Level);
        Assert.Equal(saved, await new SqliteConversationApprovalPolicyStore(database.Database).ReadAsync(chat.Id, _token));
        Assert.Null(await database.Conversations.GetAsync(chat.Id, _token));
    }

    [Fact]
    public async Task Allow_basic_commands_accepts_only_known_read_only_pairs_without_a_prompt()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var chat = Chat();
        await rig.Owner.SetAsync(chat, await rig.Owner.ReadAsync(chat, _token), ConversationApprovalLevel.AllowBasicCommands, _token);
        using var permit = await rig.Owner.AcquireAsync(chat, Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Read the admitted browser snapshot.", _token);
        Assert.True(permit.Allowed);
        Assert.Empty(rig.Rows.Items);
        Assert.Equal(CapabilityRiskClass.Consequential, ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Mcp, "read_file"));
        Assert.Equal(CapabilityRiskClass.Consequential, ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Workspace, "run_command"));
        Assert.Equal(CapabilityRiskClass.Consequential, ConversationApprovalPolicyService.Risk(ToolRuntimeKind.Computer, "computer_close_window"));
    }

    [Fact]
    public async Task Ask_waits_for_exact_once_approval_and_acknowledges_only_the_original_result()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var chat = Chat(); var call = Call();
        var pending = rig.Owner.AcquireAsync(chat, call, ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Inspect this page.", _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(pending.IsCompleted);
        Assert.True(rig.Coordinator.CanResume(request.Id));
        var accepted = rig.Coordinator.ApproveAndResolveAsync(request.Id, _token);
        using var permit = await pending.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.True(permit.Allowed);
        Assert.False(accepted.IsCompleted); // Approval is not a tool completion receipt.
        await rig.Owner.ValidateAsync(chat, call, permit, _token);
        permit.Complete(Completed());
        await accepted.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(rig.Coordinator.CanResume(request.Id));
        await rig.Coordinator.ApproveAndResolveAsync(request.Id, _token);
        Assert.Single(rig.Rows.Items);
    }

    [Fact]
    public async Task A_policy_change_withdraws_the_pending_call_and_a_late_approval_cannot_replay_it()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var chat = Chat();
        var original = await rig.Owner.ReadAsync(chat, _token);
        var pending = rig.Owner.AcquireAsync(chat, Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Pending original action.", _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        await rig.Owner.SetAsync(chat, original, ConversationApprovalLevel.TrustedAccess, _token);
        var permit = await pending.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(permit.Allowed);
        Assert.Contains("changed", permit.Refusal);
        permit.Dispose();
        Assert.False(rig.Coordinator.CanResume(request.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Coordinator.ApproveAndResolveAsync(request.Id, _token));
        Assert.Equal(ConversationApprovalLevel.TrustedAccess, (await rig.Owner.ReadAsync(chat, _token)).Level);
    }

    [Fact]
    public async Task Stop_retires_the_original_waiter_and_retains_a_non_resumable_saved_blocker()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(_token);
        var pending = rig.Owner.AcquireAsync(Chat(), Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Pending action.", stopped.Token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.False(rig.Coordinator.CanResume(request.Id));
        Assert.NotNull(await rig.Rows.GetAsync(request.Id, _token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Coordinator.ApproveAndResolveAsync(request.Id, _token));
        Assert.Null(await rig.Continuations.TryResumeAsync(request.Id, new(Approved: true), _token));
        Assert.NotEqual(RemediationState.Completed, (await rig.Rows.GetAsync(request.Id, _token))!.State);
        Assert.False(rig.Coordinator.CanResume(request.Id));
    }

    [Fact]
    public async Task Automatic_policy_never_grants_the_underlying_sensitive_scope_and_changed_arguments_refuse()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var chat = Chat();
        var global = new PermissionDecisionEngine();
        await rig.Owner.SetAsync(chat, await rig.Owner.ReadAsync(chat, _token), ConversationApprovalLevel.TrustedAccess, _token);
        var arguments = new Dictionary<string, JsonElement> { ["address"] = JsonSerializer.SerializeToElement("https://example.invalid/original") };
        var call = new OllamaToolCall("browser_navigate", arguments);
        using var permit = await rig.Owner.AcquireAsync(chat, call, ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Original destination.", _token);
        Assert.True(permit.Allowed);
        Assert.Equal(PermissionDecisionKind.Ask, global.Evaluate("computeruse:foreign", CapabilityRiskClass.Consequential, true, "Protected").Kind);
        Assert.Empty(global.Grants);
        Assert.Equal(HavenPermissionPolicy.AlwaysAsk, global.Policy);
        arguments["address"] = JsonSerializer.SerializeToElement("https://example.invalid/replaced");
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Owner.ValidateAsync(chat, call, permit, _token));
        Assert.Empty(rig.Rows.Items);
    }

    [Fact]
    public async Task Another_conversations_choice_does_not_revoke_or_authorise_the_original_scope()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var a = Chat(); var b = Chat();
        var snapshot = await rig.Owner.ReadAsync(a, _token);
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Owner.SetAsync(b, snapshot, ConversationApprovalLevel.TrustedAccess, _token));
        await rig.Owner.SetAsync(a, snapshot, ConversationApprovalLevel.TrustedAccess, _token);
        using var permit = await rig.Owner.AcquireAsync(a, Call(), ToolRuntimeKind.Browser, Guid.NewGuid(), Guid.NewGuid(), "A", _token);
        await rig.Owner.SetAsync(b, await rig.Owner.ReadAsync(b, _token), ConversationApprovalLevel.AllowBasicCommands, _token);
        Assert.False(permit.Token.IsCancellationRequested);
        await rig.Owner.ValidateAsync(a, Call(), permit, _token);
    }

    [Fact]
    public async Task The_actual_chat_loop_waits_before_its_browser_runtime_and_keeps_the_original_result()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        var browser = new BrowserFixture(); var chat = Chat(temporary: true);
        var model = new ModelDescriptor("controlled-provider", 1, "fixture", "fixture", "fixture",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        var client = new ModelFixture(model, Call());
        var unavailable = new UnavailableTools();
        var session = new ChatSessionService(database.Conversations, client, new CapabilityPreflightService(),
            new Safety(), new WorkspaceToolRuntime(unavailable), new ComputerToolRuntime(unavailable),
            browserTools: new BrowserToolRuntime(browser, browser), executionEvents: rig.Events, remediations: rig.Coordinator);
        session.BindConversationApprovalPolicies(rig.Owner);
        var stream = ConsumeAsync(session, chat, model, PermissionMode.AutoSafe, _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.Equal(0, browser.Reads);
        var approved = rig.Coordinator.ApproveAndResolveAsync(request.Id, _token);
        var events = await stream.WaitAsync(TimeSpan.FromSeconds(10), _token);
        await approved.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.Equal(1, browser.Reads);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.ToolActivity && item.ToolActivity?.Succeeded == true);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.AssistantCompleted);
    }

    [Fact]
    public async Task Always_allow_conversation_policy_permits_the_browser_call_without_creating_a_remediation()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        var browser = new BrowserFixture(); var chat = Chat(temporary: true);
        var model = new ModelDescriptor("controlled-provider", 1, "fixture", "fixture", "fixture",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        await rig.Owner.SetAsync(chat, await rig.Owner.ReadAsync(chat, _token), ConversationApprovalLevel.TrustedAccess, _token);
        var unavailable = new UnavailableTools();
        var session = new ChatSessionService(database.Conversations, new ModelFixture(model, Call()), new CapabilityPreflightService(),
            new Safety(), new WorkspaceToolRuntime(unavailable), new ComputerToolRuntime(unavailable),
            browserTools: new BrowserToolRuntime(browser, browser));
        session.BindConversationApprovalPolicies(rig.Owner);
        await ConsumeAsync(session, chat, model, PermissionMode.Ask, _token).WaitAsync(TimeSpan.FromSeconds(10), _token);
        Assert.Equal(1, browser.Reads);
        Assert.Empty(rig.Rows.Items);
    }

    [Fact]
    public async Task Ask_browser_permission_emits_a_visible_request_and_waits_for_approval()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database));
        var browser = new BrowserFixture(); var chat = Chat(temporary: true);
        var model = new ModelDescriptor("controlled-provider", 1, "fixture", "fixture", "fixture",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        var unavailable = new UnavailableTools();
        var session = new ChatSessionService(database.Conversations, new ModelFixture(model, Call()), new CapabilityPreflightService(),
            new Safety(), new WorkspaceToolRuntime(unavailable), new ComputerToolRuntime(unavailable),
            browserTools: new BrowserToolRuntime(browser, browser), executionEvents: rig.Events, remediations: rig.Coordinator);
        session.BindConversationApprovalPolicies(rig.Owner);

        var stream = ConsumeAsync(session, chat, model, PermissionMode.Ask, _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.Equal(0, browser.Reads);
        // This chat is temporary. No thread-wide or profile-wide grant may be offered.
        Assert.Equal(new[] { "Deny", "Allow Once" }, request.AllowedActions);
        var approved = rig.Coordinator.ResolveActionAsync(request.Id, "Allow Once", _token);
        var events = await stream.WaitAsync(TimeSpan.FromSeconds(10), _token);
        await approved.WaitAsync(TimeSpan.FromSeconds(5), _token);

        Assert.Equal(1, browser.Reads);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.PermissionRequired && item.PermissionRequest?.Id == request.Id);
        Assert.Contains(events, item => item.Kind == ChatStreamEventKind.ToolActivity && item.ToolActivity?.Succeeded == true);
    }


    [Fact]
    public async Task Cancelling_the_actual_pending_chat_call_persists_the_decision_without_dispatch_or_late_replay()
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database),
            new RemediationRepository(database.Database));
        var browser = new BrowserFixture(); var chat = Chat(temporary: true);
        var model = new ModelDescriptor("controlled-provider", 1, "fixture", "fixture", "fixture",
            new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UtcNow);
        var unavailable = new UnavailableTools();
        var session = new ChatSessionService(database.Conversations, new ModelFixture(model, Call()),
            new CapabilityPreflightService(), new Safety(), new WorkspaceToolRuntime(unavailable),
            new ComputerToolRuntime(unavailable), browserTools: new BrowserToolRuntime(browser, browser),
            executionEvents: rig.Events, remediations: rig.Coordinator);
        session.BindConversationApprovalPolicies(rig.Owner);
        var stream = ConsumeAsync(session, chat, model, PermissionMode.AutoSafe, _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        var cancelled = await rig.Coordinator.CancelAsync(request.Id, _token);
        var output = await stream.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.Equal(RemediationState.Cancelled, cancelled.State);
        Assert.Equal(0, browser.Reads);
        Assert.Contains(output, item => item.Kind == ChatStreamEventKind.ToolActivity && item.ToolActivity?.Succeeded == false);
        Assert.False(rig.Coordinator.CanResume(request.Id));
        await rig.Coordinator.RecordInteractionAsync(request.Id, _token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Coordinator.ApproveAndResolveAsync(request.Id, _token));
        Assert.Equal(RemediationState.Cancelled,
            (await new RemediationRepository(database.Database).GetAsync(request.Id, _token))!.State);
        Assert.Null(await rig.Continuations.TryResumeAsync(request.Id, new(Approved: true), _token));
        Assert.Equal(0, browser.Reads);
    }

    [Fact]
    public async Task A_negative_registry_resolution_promptly_releases_the_exact_waiter()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var pending = rig.Owner.AcquireAsync(Chat(), Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Pending original.", _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        var result = await rig.Continuations.TryResumeAsync(request.Id, new(Approved: false), _token);
        using var permit = await pending.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(permit.Allowed);
        Assert.Contains("denied", permit.Refusal);
        Assert.Contains("No tool ran", permit.Refusal);
        Assert.False(result!.Succeeded);
        Assert.False(rig.Coordinator.CanResume(request.Id));
    }

    [Fact]
    public async Task Cancellation_never_calls_a_legacy_resume_callback_and_does_not_cancel_a_different_request()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var now = DateTimeOffset.UtcNow;
        RemediationRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            RemediationType.PermissionRequest, "Permission", "One original", "fixture", "Fixture", null,
            [], ["Approve once", "Cancel"], RemediationSensitivity.Normal, false, true,
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), RemediationState.Waiting, now, now);
        var first = Request(); var other = Request(); var calls = 0;
        Task<RemediationContinuationResult> Resume(RemediationResolution resolution, CancellationToken token)
        { calls++; return Task.FromResult(new RemediationContinuationResult(true, "Controlled original")); }
        await rig.Coordinator.RequestAsync(first, Resume, _token);
        await rig.Coordinator.RequestAsync(other, Resume, _token);
        await rig.Coordinator.CancelAsync(first.Id, _token);
        Assert.Equal(0, calls);
        Assert.True(rig.Coordinator.CanResume(other.Id));
        await rig.Coordinator.ApproveAndResolveAsync(other.Id, _token);
        Assert.Equal(1, calls);
        Assert.Equal(RemediationState.Cancelled, (await rig.Rows.GetAsync(first.Id, _token))!.State);
    }

    [Fact]
    public async Task A_durable_cancel_serializes_against_late_approval_and_interaction()
    {
        using var rig = new PolicyRig(new MemoryPolicyStore());
        var pending = rig.Owner.AcquireAsync(Chat(), Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Pending original.", _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Rows.BeforeUpsert = async (row, token) =>
        {
            if (row.State != RemediationState.Cancelled) return;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var cancel = rig.Coordinator.CancelAsync(request.Id, _token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        var approve = rig.Coordinator.ApproveAndResolveAsync(request.Id, _token);
        var interaction = rig.Coordinator.RecordInteractionAsync(request.Id, _token);
        Assert.False(approve.IsCompleted);
        Assert.False(interaction.IsCompleted);
        release.TrySetResult();
        await cancel;
        await Assert.ThrowsAsync<InvalidOperationException>(() => approve);
        await interaction;
        using var permit = await pending.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(permit.Allowed);
        Assert.Equal(RemediationState.Cancelled, (await rig.Rows.GetAsync(request.Id, _token))!.State);
        Assert.False(rig.Coordinator.CanResume(request.Id));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Action_graph_cancel_control_reaches_only_the_exact_pending_owner(bool foreignExecution)
    {
        using var database = await CompactionTestDatabase.CreateAsync(_token);
        using var rig = new PolicyRig(new SqliteConversationApprovalPolicyStore(database.Database),
            new RemediationRepository(database.Database));
        var pending = rig.Owner.AcquireAsync(Chat(), Call(), ToolRuntimeKind.Browser,
            Guid.NewGuid(), Guid.NewGuid(), "Pending original.", _token);
        var request = await rig.Rows.Created.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
        var feedback = new ActionFeedbackRepository(database.Database);
        var events = new ExecutionEventRepository(database.Database);
        var recorded = Assert.Single(rig.Events.Items);
        if (foreignExecution) recorded = recorded with { ExecutionId = Guid.NewGuid() };
        await events.AppendAsync([recorded], _token);
        using var page = new ActionGraphPage(new ExecutionTraceService(events, feedback),
            feedback, rig.Rows, rig.Coordinator, null, _ => throw new InvalidOperationException("Unexpected fix."),
            () => throw new InvalidOperationException("Unexpected settings."));
        await page.OpenAsync(recorded.ExecutionId, recorded.ActionId);
        // Join the same selected-node projection; do not bypass it by invoking its renderer.
        await (Task)typeof(ActionGraphPage).GetMethod("RenderDetailsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, null)!;
        var controls = page.HavenScene.Root.DescendantsAndSelf().OfType<Button>().ToArray();
        if (foreignExecution)
        {
            Assert.DoesNotContain(controls, button => button.Name is "ActionGraph.Remediation.Cancel" or "ActionGraph.Remediation.Approve");
            Assert.True(rig.Coordinator.CanResume(request.Id));
            await rig.Coordinator.CancelAsync(request.Id, _token); // Retire only the fixture's original pending call.
        }
        else
        {
            var cancel = Assert.Single(controls, button => button.Name == "ActionGraph.Remediation.Cancel");
            typeof(HavenElement).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(cancel, null);
        }
        using var permit = await pending.WaitAsync(TimeSpan.FromSeconds(5), _token);
        Assert.False(permit.Allowed);
        Assert.Equal(RemediationState.Cancelled, (await rig.Rows.GetAsync(request.Id, _token))!.State);
        Assert.False(rig.Coordinator.CanResume(request.Id));
    }

    private static async Task<List<ChatStreamEvent>> ConsumeAsync(ChatSessionService session, Conversation chat,
        ModelDescriptor model, PermissionMode browserPermission, CancellationToken token)
    {
        var output = new List<ChatStreamEvent>();
        await foreach (var item in session.SendAsync(chat, "Inspect the current page.", model, EffortLevel.Medium,
            [new ActiveCapability("web-search", "Web search", "fixture", "Read page", "web-search", "browse")],
            "Default", "", DuoMode.Solo, null, null, null, null, token, browserPermission: browserPermission))
            output.Add(item);
        return output;
    }

    internal sealed class PolicyRig : IDisposable
    {
        internal readonly RemediationRows Rows;
        internal readonly RecordingEvents Events = new();
        internal readonly RemediationContinuationRegistry Continuations = new();
        internal readonly RemediationCoordinator Coordinator;
        internal readonly ConversationApprovalPolicyService Owner;
        internal PolicyRig(IConversationApprovalPolicyStore store, IRemediationRepository? persisted = null)
        {
            Rows = new(persisted);
            Coordinator = new(Rows, new Secrets(), Events, Continuations);
            Owner = new(store, Coordinator, Continuations);
        }
        public void Dispose() => Coordinator.Dispose();
    }
    private sealed class MemoryPolicyStore : IConversationApprovalPolicyStore
    {
        private readonly Dictionary<Guid, ConversationApprovalSnapshot> _rows = [];
        public Task<ConversationApprovalSnapshot> ReadAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_rows) return Task.FromResult(_rows.GetValueOrDefault(id) ?? new(id, ConversationApprovalLevel.AlwaysAsk, 0));
        }
        public Task<ConversationApprovalSnapshot> CompareExchangeAsync(Guid id, long expected, ConversationApprovalLevel level, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_rows)
            {
                var prior = _rows.GetValueOrDefault(id) ?? new(id, ConversationApprovalLevel.AlwaysAsk, 0);
                if (prior.Revision != expected) throw new InvalidOperationException("Stale revision.");
                return Task.FromResult(_rows[id] = new(id, level, expected + 1));
            }
        }
    }
    internal sealed class RemediationRows(IRemediationRepository? persisted = null) : IRemediationRepository
    {
        internal readonly ConcurrentDictionary<Guid, RemediationRequest> Items = new();
        internal readonly TaskCompletionSource<RemediationRequest> Created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Func<RemediationRequest, CancellationToken, Task>? BeforeUpsert;
        public async Task UpsertAsync(RemediationRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (BeforeUpsert is { } before) await before(request, token);
            if (persisted is not null) await persisted.UpsertAsync(request, token);
            Items[request.Id] = request; Created.TrySetResult(request);
        }
        public Task<RemediationRequest?> GetAsync(Guid id, CancellationToken token) =>
            persisted is null ? Task.FromResult(Items.GetValueOrDefault(id)) : persisted.GetAsync(id, token);
        public Task<IReadOnlyList<RemediationRequest>> GetWaitingAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<RemediationRequest>>(Items.Values.Where(value => value.State is RemediationState.Waiting or RemediationState.Suspended).ToArray());
    }
    internal sealed class RecordingEvents : IExecutionEventSink
    {
        internal readonly ConcurrentQueue<ExecutionEvent> Items = new();
        public bool TryPublish(ExecutionEvent item) { Items.Enqueue(item); return true; }
    }
    private sealed class Secrets : IProviderSecretStore
    {
        public Task SetAsync(string providerId, string secretName, string secret, CancellationToken token) => throw new NotSupportedException();
        public Task<string?> GetAsync(string providerId, string secretName, CancellationToken token) => Task.FromResult<string?>(null);
        public Task DeleteAsync(string providerId, string secretName, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Safety : IConversationSafetyService
    {
        public Task<ConversationSafetySnapshot> GetSnapshotAsync(Guid id, CancellationToken token) => Task.FromResult(new ConversationSafetySnapshot(id, 0, ConversationSafetyState.Active, null, 0));
        public Task<ConversationSafetyFlagResult> RecordConfirmedFlagAsync(Guid id, ConfirmedSafetyFlag flag, CancellationToken token) => throw new NotSupportedException();
        public Task EnsureMayActAsync(Guid id, string operation, CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    }
    private sealed class ModelFixture(ModelDescriptor model, OllamaToolCall call) : IOllamaClient
    {
        private int _requests;
        public Task<bool> IsAvailableAsync(CancellationToken token) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ModelDescriptor>>([model]);
        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, [EnumeratorCancellation] CancellationToken token)
        { await Task.CompletedTask; yield return "No tool is available."; }
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) => Task.FromResult("");
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token) =>
            Task.FromResult(Interlocked.Increment(ref _requests) == 1
                ? new OllamaToolResponse("", [call]) : new OllamaToolResponse("Observed the original page.", []));
    }
    private sealed class BrowserFixture : IBrowserToolService, IBrowserAutomationService
    {
        internal int Reads;
        public Task<BrowserPageSnapshot> CapturePageAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); Interlocked.Increment(ref Reads); return Task.FromResult(new BrowserPageSnapshot(null, "Fixture", "Controlled original page", [], [], DateTimeOffset.UtcNow, false, false)); }
        public Task<string> ClickReferenceAsync(string reference, CancellationToken token) => throw new NotSupportedException();
        public Task<string> FillReferenceAsync(string reference, string value, CancellationToken token) => throw new NotSupportedException();
        public Task<BrowserPendingAction> RequestDownloadAsync(string address, string? name, CancellationToken token) => throw new NotSupportedException();
        public Task<BrowserActionExecutionResult> ApproveAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<BrowserActionExecutionResult> RejectAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<BrowserPendingAction>> GetPendingAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<BrowserPendingAction>>([]);
        public Task<IReadOnlyList<BrowserAuditEntry>> GetAuditAsync(int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<BrowserAuditEntry>>([]);
        public Task<IReadOnlyList<BrowserDownloadRecord>> GetDownloadsAsync(int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<BrowserDownloadRecord>>([]);
        public Task<string> ReadVisibleTextAsync(CancellationToken token) => Task.FromResult("Controlled page");
        public Task<string> NavigateAsync(string address, CancellationToken token) => throw new NotSupportedException();
        public Task<string> BackAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> ForwardAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> ReloadAsync(bool clear, CancellationToken token) => throw new NotSupportedException();
        public Task<string> ClickAsync(string selector, CancellationToken token) => throw new NotSupportedException();
        public Task<string> ClickTextAsync(string text, CancellationToken token) => throw new NotSupportedException();
        public Task<string> FillAsync(string selector, string value, CancellationToken token) => throw new NotSupportedException();
        public Task<string> ScrollAsync(double x, double y, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class UnavailableTools : IWorkspaceToolService, IComputerToolService
    {
        public bool IsSupported => false;
        public string ResolveWorkspacePath(string root, string path) => throw new NotSupportedException();
        public Task<string> ReadTextAsync(string root, string path, CancellationToken token) => throw new NotSupportedException();
        public Task WriteTextAtomicAsync(string root, string path, string content, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> SearchFilesAsync(string root, string pattern, CancellationToken token) => throw new NotSupportedException();
        public Task<ProcessResult> RunProcessAsync(ProcessRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<string> SnapshotAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> ListWindowsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> LaunchAppAsync(string name, CancellationToken token) => throw new NotSupportedException();
        public Task<string> FocusWindowAsync(string title, CancellationToken token) => throw new NotSupportedException();
        public Task<string> InvokeAsync(string title, string name, string id, CancellationToken token) => throw new NotSupportedException();
        public Task<string> ClickAsync(string title, int x, int y, string button, CancellationToken token) => throw new NotSupportedException();
        public Task<string> TypeAsync(string title, string text, CancellationToken token) => throw new NotSupportedException();
        public Task<string> PressAsync(string title, string keys, CancellationToken token) => throw new NotSupportedException();
        public Task<string> CloseWindowAsync(string title, CancellationToken token) => throw new NotSupportedException();
    }
}
