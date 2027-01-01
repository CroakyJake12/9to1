using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>
/// Deterministic original-producer regression, not a productive-model qualification.
/// Only the local model response, actor identity and inert configuration are controlled.
/// Chat, routing, Task/Run/attempt issuance, SQLite CAS, native writer, review and Stop
/// use their maintained owners. No test creates a Task snapshot or a file-write receipt.
/// </summary>
public sealed class OriginalChatWorkspaceWriteStopTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false, PermissionMode.AutoSafe)]
    [InlineData(true, PermissionMode.AutoSafe)]
    [InlineData(false, PermissionMode.Ask)]
    [InlineData(true, PermissionMode.Ask)]
    public async Task Original_Stop_or_EndPass_joins_pending_review_sources_before_terminal_CAS_and_releases_native_custody(
        bool endPass, PermissionMode filePermission)
    {
        var token = TestContext.Current.CancellationToken;
        Rig? rig = null;
        var failures = new List<Exception>();
        try
        {
            rig = await Rig.CreateAsync(token);
            var consuming = rig.Start(filePermission, token);
            var review = await rig.WaitForReviewAsync(token);
            var issued = review.CanonicalTaskContext;
            Assert.Equal(rig.Conversation.Id, issued.ContextId);
            Assert.NotEqual(Guid.Empty, issued.TaskId);
            Assert.NotEqual(Guid.Empty, issued.ExecutionId);
            Assert.NotNull(issued.AttemptId);
            Assert.Equal(TaskRunWorkspaceWriteReviewState.Pending, review.State);
            Assert.True(review.CanRespond);
            Assert.Equal("write_file", review.ToolName);
            Assert.Equal(Path.GetFullPath(rig.Project), review.CanonicalWorkspaceRoot);
            var before = await rig.ReadPersistedAsync(issued.TaskId, token);
            Assert.Equal(TaskExecutionLifecycle.Running, before.State);
            Assert.Equal(TaskExecutionDurability.PersistedPlan, before.Durability);
            Assert.Equal(issued.AttemptId, Assert.Single(before.Attempts).Id);
            var pendingNode = Assert.Single(before.Plan, node => node.ActionId == review.ActionId);
            Assert.Equal(TaskPlanNodeState.Running, pendingNode.State);
            Assert.Null(pendingNode.Acceptance);
            var file = Assert.Single(review.Files);
            Assert.Equal("main.cs", file.RelativePath);
            Assert.True(file.Existed);
            Assert.Equal(Rig.OriginalSource, file.BeforeText);
            Assert.Equal(Rig.ProposedSource, file.AfterText);
            Assert.Equal(1, rig.Provider.Starts);
            var actualRequest = Assert.IsType<OllamaToolRequest>(rig.Provider.ActualRequest);
            Assert.Equal(issued.TaskId, actualRequest.ExecutionContext!.TaskId);
            Assert.Equal(issued.ExecutionId, actualRequest.ExecutionContext.ExecutionId);
            Assert.Equal(issued.AttemptId, actualRequest.ExecutionContext.AttemptId);
            Assert.Contains(actualRequest.Tools, definition => definition.Name == "write_file");
            Assert.True(rig.Provider.ActualResponse!.IsCompletedSuccessfully);
            Assert.Empty(rig.Policy.Grants);
            await rig.AssertSourcePreservedAsync(token);

            // Read-only observation of the SAME preparation issued by the producer. It
            // lets the test inspect the native close/result after that owner retires it.
            var preparation = Assert.IsAssignableFrom<IWorkspaceToolActionPreparation>(
                Assert.Single(OriginalCollection(rig.Tools, "_prepared")));
            Assert.Equal(review.ActionId, preparation.ActionId);
            var native = Assert.IsAssignableFrom<IWorkspaceOriginalInvocation>(preparation.OriginalInvocation);
            Assert.True(((IWorkspaceOriginalInvocationSource)rig.Workspace).IsIssuedOriginal(native));

            // Hold the exact first non-cancellable read acquired by an admitted decision.
            // The outer Task command still uses its own token. All later actor reads are
            // live, so Stop can authorize, request withdrawal and reach its actual join.
            rig.HoldNextDecisionActorRead();
            using var retired = rig.ObserveReviewInvalidation(issued, review.RequestId);
            var responding = rig.Track(rig.Tasks.RespondOriginalTaskWorkspaceWriteReviewAsync(review, approve: false, token));
            await rig.ActorReadEntered.Task.WaitAsync(Deadline, token);
            Assert.False(rig.HeldActorRead.Task.IsCompleted);
            Assert.False(responding.IsCompleted);
            Assert.False(consuming.IsCompleted);
            var withdrawing = rig.Track(endPass
                ? rig.Tasks.PauseOriginalRunAsync(issued.TaskId, issued.ExecutionId, token)
                : rig.Tasks.StopOriginalRunAsync(issued.TaskId, issued.ExecutionId, token));
            await retired.Observed.Task.WaitAsync(Deadline, token);
            Assert.False(withdrawing.IsCompleted);
            Assert.False(responding.IsCompleted);
            Assert.False(consuming.IsCompleted);
            Assert.Null(OriginalField(preparation, "OriginalPhysicalClose"));
            Assert.NotEqual(TaskExecutionLifecycle.Cancelled, (await rig.ReadPersistedAsync(issued.TaskId, token)).State);
            await rig.AssertSourcePreservedAsync(token);

            rig.ReleaseActorRead();
            Assert.Same(rig.Actors.Current, await rig.HeldActorRead.Task.WaitAsync(Deadline, token));
            var decision = await responding.WaitAsync(Deadline, token);
            Assert.Equal(TaskRunWorkspaceWriteReviewState.Retired, decision.State);
            Assert.Equal(review.RequestId, decision.RequestId);
            Assert.Equal(review.ActionId, decision.ActionId);
            var acknowledged = await withdrawing.WaitAsync(Deadline, token);
            await consuming.WaitAsync(Deadline, token);
            Assert.True(consuming.IsCompletedSuccessfully);

            if (endPass)
            {
                Assert.Equal(TaskRunOriginalRunControlDisposition.Suspended, acknowledged.Disposition);
                Assert.Equal(TaskExecutionLifecycle.Suspended, acknowledged.State);
                var controls = await rig.Tasks.GetOriginalRunControlAvailabilityAsync(issued.TaskId, issued.ExecutionId, token);
                Assert.True(controls.CanEndPass);
                acknowledged = await rig.Track(rig.Tasks.EndPausedOriginalRunAsync(controls.CanonicalTaskContext, token))
                    .WaitAsync(Deadline, token);
                Assert.Equal(TaskRunOriginalRunControlKind.EndPass, acknowledged.Kind);
                Assert.Equal(TaskRunOriginalRunControlDisposition.EndedAfterOriginalPause, acknowledged.Disposition);
            }
            else
            {
                Assert.Equal(TaskRunOriginalRunControlKind.Stop, acknowledged.Kind);
                Assert.Equal(TaskRunOriginalRunControlDisposition.CancelledAfterOriginalClose, acknowledged.Disposition);
            }

            Assert.Equal(TaskExecutionLifecycle.Cancelled, acknowledged.State);
            Assert.False(acknowledged.RequiresInspection);
            Assert.False(acknowledged.CanResumeUnstartedOriginal);
            Assert.Equal(issued.TaskId, acknowledged.CanonicalTaskContext.TaskId);
            Assert.Equal(issued.ExecutionId, acknowledged.CanonicalTaskContext.ExecutionId);
            Assert.Equal(issued.ContextId, acknowledged.CanonicalTaskContext.ContextId);
            Assert.Equal(issued.AttemptId, acknowledged.CanonicalTaskContext.AttemptId);
            // A fresh repository reads the committed SQLite row, not a cached presentation.
            var terminal = await rig.ReadPersistedAsync(issued.TaskId, token);
            Assert.Equal(TaskExecutionLifecycle.Cancelled, terminal.State);
            Assert.Equal(acknowledged.CanonicalTaskContext.PersistenceRevision, terminal.PersistenceRevision);
            Assert.True(terminal.PersistenceRevision > before.PersistenceRevision);
            Assert.Equal(before.OwnerBinding, terminal.OwnerBinding);
            Assert.Equal(before.ContextId, terminal.ContextId);
            Assert.Equal(before.ExecutionId, terminal.ExecutionId);
            Assert.Equal(before.Attempts[0].Id, Assert.Single(terminal.Attempts).Id);
            Assert.Equal(endPass ? "ORIGINAL_PASS_ENDED_BY_USER" : "ORIGINAL_RUN_STOPPED_BY_USER",
                terminal.RecoveryObservation!.ReasonCode);
            Assert.NotEmpty(terminal.RecoveryHistory);
            var declined = Assert.Single(terminal.Plan, node => node.ActionId == review.ActionId);
            Assert.Equal(TaskPlanNodeState.Failed, declined.State);
            Assert.Null(declined.Acceptance);
            Assert.False(declined.OriginalOperationOutcome!.RequestedOperationCompleted);
            Assert.Null(await rig.Tasks.ReadOriginalTaskWorkspaceWriteReviewAsync(issued.TaskId, issued.ExecutionId, token));
            Assert.DoesNotContain(rig.Stream, value => value.Kind == ChatStreamEventKind.AssistantCompleted);
            Assert.Single(await rig.Conversations.GetMessagesAsync(rig.Conversation.Id, token), message => message.Role == MessageRole.User);
            Assert.Equal(1, rig.Provider.Starts); // No replay or replacement provider attempt.
            Assert.Empty(rig.Policy.Grants);
            await rig.AssertSourcePreservedAsync(token);

            var nativeClose = Assert.IsAssignableFrom<Task>(OriginalField(preparation, "OriginalPhysicalClose"));
            await nativeClose.WaitAsync(Deadline, token);
            Assert.True(nativeClose.IsCompletedSuccessfully);
            var execution = Assert.IsAssignableFrom<Task<TaskRunToolActionResult>>(OriginalField(preparation, "OriginalExecution"));
            var result = await execution.WaitAsync(Deadline, token);
            Assert.True(result.KnownNoEffect);
            Assert.Null(result.OwnerReceiptReference);
            Assert.Null(OriginalField(preparation, "OriginalRuntime"));
            Assert.Null(OriginalField(preparation, "OriginalRuntimeBody"));
            var physicalOutcome = Assert.IsType<WorkspaceToolPhysicalOutcome>(OriginalField(preparation, "Outcome"));
            Assert.True(physicalOutcome.KnownNoEffect);
            Assert.False(physicalOutcome.OutcomeUnknown);
            Assert.Empty(physicalOutcome.Effects);
            Assert.Empty(physicalOutcome.OriginalErrors);
            Assert.True(((IWorkspaceOriginalInvocationSource)rig.Workspace).ValidateOriginalOutcome(native, physicalOutcome));
            Assert.Empty(OriginalCollection(rig.Tools, "_prepared"));
            Assert.Empty(OriginalCollection(rig.Tools, "_writeReviews"));
            Assert.Empty(OriginalCollection(rig.Effects, "_issued"));
            Assert.Empty(OriginalCollection(rig.Tasks, "_unresolvedOriginalActions"));
            Assert.Empty(OriginalCollection(rig.Tasks, "_retainedOriginalActionRegistrations"));
            Assert.Equal(0, rig.Tasks.LiveOriginalInvocationCount);
        }
        catch (Exception failure) { failures.Add(failure); }
        finally
        {
            if (rig is not null)
            {
                rig.ReleaseActorRead();
                try { await rig.CloseAsync(); }
                catch (Exception cleanup) { failures.Add(cleanup); }
            }
        }
        if (failures.Count != 0)
            throw new AggregateException($"Original Chat pending-write withdrawal or independent cleanup failed. Fixture: {rig?.Root}", failures);
    }

    private static object? OriginalField(object owner, string name) =>
        (owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.GetType().FullName, name)).GetValue(owner);

    private static object[] OriginalCollection(object owner, string name) =>
        Assert.IsAssignableFrom<IEnumerable>(OriginalField(owner, name)).Cast<object>().ToArray();

    private sealed class Rig
    {
        internal const string OriginalSource = "// Workspace source\nconst string EDIT_TARGET = \"original\";\n";
        internal const string ProposedSource = "// Workspace source\nconst string EDIT_TARGET = \"changed\";\n";
        private const string UnrelatedSource = "Owner fixture: this source is unrelated to the requested edit.\n";
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-chat-write-stop-" + Guid.NewGuid().ToString("N"));
        internal string Project { get; }
        internal Actors Actors { get; } = new();
        internal ControlledProvider Provider { get; } = new();
        internal PermissionDecisionEngine Policy { get; } = new();
        internal SqliteDatabase Database { get; }
        internal ConversationRepository Conversations { get; }
        internal Conversation Conversation { get; } = new(Guid.NewGuid(), HavenMode.Studio, ConversationKind.StudioChat,
            "Controlled provider / actual pending file review", null, null, false, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        internal WorkspaceToolService Workspace { get; }
        internal WorkspaceTaskRunEffectAuthority Effects { get; }
        internal WorkspaceTaskRunToolActionOwner Tools { get; }
        internal TaskExecutionCoordinator Tasks { get; }
        internal List<ChatStreamEvent> Stream { get; } = [];
        internal TaskCompletionSource ActorReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<AuthenticatedResourceActor?> HeldActorRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<TaskRunWorkspaceWriteReviewInvalidation> _review = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly ModelProviderRegistry _models;
        private readonly TaskRunPermissionAuthority _authority;
        private readonly TaskRunConfiguredCloudAdmissionSource _contexts;
        private readonly TaskRunOriginalFrameOwner _frames;
        private readonly ExecutionEventHub _events;
        private readonly ChatSessionService _chat;
        private readonly IDisposable _watch;
        private readonly List<Task> _raw = [];
        private Task? _producer;
        private Task? _close;

        private Rig()
        {
            Project = Path.Combine(Root, "project");
            var paths = new Paths(Path.Combine(Root, "profile"));
            Directory.CreateDirectory(Project);
            Directory.CreateDirectory(paths.DataDirectory);
            Database = new(paths);
            Conversations = new(Database);
            var configurations = new Configuration(Provider);
            var privacy = new Privacy();
            var modelPermissions = new ModelPermissionEvaluator(new ModelPermissions());
            _models = new([Provider]);
            _events = new(new ExecutionEventRepository(Database));
            TaskExecutionCoordinator? tasks = null;
            _contexts = new(Actors, configurations, new NoRemoteSecrets(), privacy, Conversations,
                (task, run, attempt, token) => tasks!.TryGetIssuedAttemptAsync(task, run, attempt, token));
            var receipts = new WorkspaceTaskRunReceiptAuthority();
            _authority = new(Actors, _models, configurations, privacy, modelPermissions, _contexts, receipts);
            _frames = new((task, run, attempt, token) => tasks!.TryGetIssuedAttemptAsync(task, run, attempt, token));
            Effects = new(_authority, Policy, Policy);
            Workspace = new(Effects);
            Tools = new(() => tasks!, _frames, Workspace, new CapabilityRegistryService(new CapabilityRepository(Database)),
                Effects, OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux, receipts);
            Tasks = tasks = new(new TaskExecutionRepository(Database), _events,
                admissionAuthority: _authority, runtimeSettlement: _frames, toolActionOwner: Tools);
            var router = new ResilientProviderRoutingModelClient(new ProviderRoutingModelClient(new NoLegacyTransport(), _models, privacy),
                _models, configurations, privacy, executionEvents: _events, taskCoordinator: Tasks,
                routeCapture: _authority, originalFrames: _frames, modelPermissions: modelPermissions, taskContextAuthority: _contexts);
            _chat = new(Conversations, router, new CapabilityPreflightService(), new ConversationSafetyService(Database),
                new WorkspaceToolRuntime(Workspace), new ComputerToolRuntime(new UnavailableComputer()), executionEvents: _events,
                modelPermissions: modelPermissions, taskCoordinator: Tasks, taskToolOwner: Tools, taskProviderContextCapture: _contexts);
            _watch = Tasks.WatchOriginalTaskWorkspaceWriteChanges(value => _review.TrySetResult(value));
        }

        internal static async Task<Rig> CreateAsync(CancellationToken token)
        {
            var rig = new Rig();
            try
            {
                await new ConversationProductionDatabase(rig.Database).InitializeAsync(token);
                await File.WriteAllTextAsync(Path.Combine(rig.Project, "main.cs"), OriginalSource, new UTF8Encoding(false), token);
                await File.WriteAllTextAsync(Path.Combine(rig.Project, "unrelated.txt"), UnrelatedSource, new UTF8Encoding(false), token);
                await rig.Conversations.UpsertConversationAsync(rig.Conversation, token);
                return rig;
            }
            catch (Exception primary)
            {
                try { await rig.CloseAsync(); }
                catch (Exception cleanup) { throw new AggregateException("Original Chat fixture setup and cleanup failed.", primary, cleanup); }
                throw;
            }
        }

        internal Task Start(PermissionMode permission, CancellationToken token)
        {
            if (_producer is not null) throw new InvalidOperationException("This fixture owns one original invocation.");
            _producer = Track(ConsumeAsync(permission, token));
            return _producer;
        }

        private async Task ConsumeAsync(PermissionMode permission, CancellationToken token)
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            var actual = _chat.SendAsync(Conversation, "Change only main.cs EDIT_TARGET from original to changed using write_file.",
                Provider.Model.Model with { Name = Provider.Model.Key }, EffortLevel.Medium, [], "Controlled regression", "",
                DuoMode.Solo, Project, null, null, null, caller.Token,
                filePermission: permission, commandPermission: PermissionMode.Ask, browserPermission: PermissionMode.Ask,
                explicitCapabilities: [ToolCapability.Text, ToolCapability.Tools], taskExecutionIntent: TaskRunExecutionIntent.CanonicalAgenticTask);
            await foreach (var value in actual.WithCancellation(caller.Token)) Stream.Add(value);
        }

        internal async Task<TaskRunWorkspaceWriteReview> WaitForReviewAsync(CancellationToken token)
        {
            var producer = _producer ?? throw new InvalidOperationException("The actual Chat producer was not started.");
            var first = await Task.WhenAny(_review.Task, producer).WaitAsync(Deadline, token);
            if (ReferenceEquals(first, producer))
            {
                await producer;
                throw new InvalidOperationException("The actual Chat producer ended without issuing a workspace review: " +
                    string.Join(", ", Stream.Select(value => value.Kind)));
            }
            var observed = await _review.Task;
            return await Tasks.ReadOriginalTaskWorkspaceWriteReviewAsync(observed.TaskId, observed.ExecutionId, token)
                ?? throw new InvalidOperationException("The actual source invalidation had no pending review.");
        }

        internal async Task<TaskExecutionSnapshot> ReadPersistedAsync(Guid taskId, CancellationToken token) =>
            await new TaskExecutionRepository(Database).GetAsync(taskId, token)
            ?? throw new InvalidOperationException("The actual Chat-issued Task has no durable row.");

        internal void HoldNextDecisionActorRead()
        {
            var captured = 0;
            Actors.Read = actualToken =>
            {
                if (!actualToken.CanBeCanceled && Interlocked.CompareExchange(ref captured, 1, 0) == 0)
                {
                    ActorReadEntered.TrySetResult();
                    return new(HeldActorRead.Task);
                }
                actualToken.ThrowIfCancellationRequested();
                return ValueTask.FromResult<AuthenticatedResourceActor?>(Actors.Current);
            };
        }

        internal void ReleaseActorRead() => HeldActorRead.TrySetResult(Actors.Current);
        internal T Track<T>(T actual) where T : Task { lock (_raw) _raw.Add(actual); return actual; }
        internal ReviewInvalidation ObserveReviewInvalidation(ProviderExecutionContext context, Guid requestId) => new(Tasks, context, requestId);

        internal async Task AssertSourcePreservedAsync(CancellationToken token)
        {
            Assert.Equal(new[] { "main.cs", "unrelated.txt" }, Directory.EnumerateFiles(Project, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(Project, path)).OrderBy(path => path, StringComparer.Ordinal).ToArray());
            Assert.Equal(Encoding.UTF8.GetBytes(OriginalSource), await File.ReadAllBytesAsync(Path.Combine(Project, "main.cs"), token));
            Assert.Equal(Encoding.UTF8.GetBytes(UnrelatedSource), await File.ReadAllBytesAsync(Path.Combine(Project, "unrelated.txt"), token));
        }

        internal Task CloseAsync() => _close ??= CloseCoreAsync();
        private async Task CloseCoreAsync()
        {
            var failures = new List<Exception>();
            async Task Join(Func<Task> acquire)
            {
                Task? actual = null;
                try { actual = acquire(); await actual.WaitAsync(Deadline, CancellationToken.None); }
                catch (Exception error) { failures.Add((Exception?)actual?.Exception ?? error); }
            }
            ReleaseActorRead();
            try { _lifetime.Cancel(); } catch (Exception error) { failures.Add(error); }
            try { _authority.RequestOriginalAdmissionSeal(); } catch (Exception error) { failures.Add(error); }
            await Join(Tasks.CloseAndSuspendOriginalProducersAsync);
            Task[] originals; lock (_raw) originals = _raw.ToArray();
            foreach (var actual in originals) await Join(() => actual);
            await Join(_frames.CloseAndDrainAsync);
            await Join(_contexts.CloseOriginalAttachmentFramesAndDrainAsync);
            await Join(_models.CloseOriginalCataloguesAndDrainAsync);
            if (failures.Count != 0)
                throw new AggregateException("Original producer/native/source owners did not close healthily; their private storage is retained.", failures);
            await Join(() => _events.DisposeAsync().AsTask());
            if (failures.Count != 0) throw new AggregateException("The original event repository did not drain; private storage is retained.", failures);
            _watch.Dispose();
            _lifetime.Dispose();
            await using (var connection = await Database.OpenAsync(CancellationToken.None)) SqliteConnection.ClearPool(connection);
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class ReviewInvalidation : IDisposable
    {
        internal TaskCompletionSource Observed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly IDisposable _subscription;
        internal ReviewInvalidation(TaskExecutionCoordinator tasks, ProviderExecutionContext context, Guid requestId) =>
            _subscription = tasks.WatchOriginalTaskWorkspaceWriteChanges(value =>
            {
                if (value.TaskId == context.TaskId && value.ExecutionId == context.ExecutionId && value.RequestId == requestId)
                    Observed.TrySetResult();
            });
        public void Dispose() => _subscription.Dispose();
    }

    private sealed class Actors : IAuthenticatedResourceActorSource
    {
        internal AuthenticatedResourceActor Current { get; } = new("controlled-actor", "controlled-profile", null, null, "controlled-session");
        internal Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>>? Read;
        public ValueTask<AuthenticatedResourceActor?> GetCurrentAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Read?.Invoke(token) ?? ValueTask.FromResult<AuthenticatedResourceActor?>(Current); }
    }

    private sealed class ControlledProvider : IModelProvider
    {
        public string Id => "controlled-original-write-stop";
        public string DisplayName => "TEST ONLY: deterministic pending write response";
        public ModelProviderKind Kind => ModelProviderKind.Ollama;
        public bool IsLocal => true;
        public bool CanManageModels => false;
        internal ProviderModelDescriptor Model { get; } = new("controlled-original-write-stop", true,
            new("controlled-tools", 0, "TEST-ONLY", "", "", new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UnixEpoch));
        internal int Starts;
        internal OllamaToolRequest? ActualRequest;
        internal Task<OllamaToolResponse>? ActualResponse;
        public Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyList<ProviderModelDescriptor>>([Model]); }
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref Starts) != 1) throw new InvalidOperationException("A pending-file Stop cannot start a replacement provider response.");
            ActualRequest = request;
            Assert.Contains(request.Tools, definition => definition.Name == "write_file");
            OllamaToolCall call = new("write_file", new Dictionary<string, JsonElement>
            {
                ["path"] = JsonSerializer.SerializeToElement("main.cs"),
                ["content"] = JsonSerializer.SerializeToElement(Rig.ProposedSource)
            });
            // Deliberately supply no Task/Run/attempt/context or acceptance. The actual
            // router and Chat producer must issue and acknowledge every such identity.
            return ActualResponse = Task.FromResult(new OllamaToolResponse("", [call]));
        }
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken token) => throw new NotSupportedException("No health or model transport is part of this regression.");
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken token) => throw new NotSupportedException("Only the controlled tool response is configured.");
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) => throw new NotSupportedException("No estimator or secondary response is configured.");
    }

    private sealed class Configuration(ControlledProvider provider) : IProviderConfigurationStore
    {
        private ProviderConfiguration Value => new(provider.Id, provider.Kind, provider.DisplayName, "http://controlled.invalid",
            true, true, false, new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        public Task<ProviderConfiguration?> GetAsync(string id, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult<ProviderConfiguration?>(id == provider.Id ? Value : null); }
        public Task<IReadOnlyList<ProviderConfiguration>> GetAllAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyList<ProviderConfiguration>>([Value]); }
        public Task UpsertAsync(ProviderConfiguration value, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Privacy : IPrivacyPreferenceStore
    {
        public PrivacyPreferences Current => PrivacyPreferences.Default;
        public Task UpdateAsync(PrivacyPreferences value, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class ModelPermissions : IModelPermissionStore
    {
        public Task<ModelPermissionPolicy> GetPolicyAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(ModelPermissionPolicy.Empty); }
        public Task SavePolicyAsync(ModelPermissionPolicy value, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class NoRemoteSecrets : IProviderSecretStore
    {
        public Task<string?> GetAsync(string providerId, string name, CancellationToken token) => throw new NotSupportedException("This regression has no remote provider or credentials.");
        public Task SetAsync(string providerId, string name, string value, CancellationToken token) => throw new NotSupportedException();
        public Task DeleteAsync(string providerId, string name, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class NoLegacyTransport : IOllamaClient
    {
        public Task<bool> IsAvailableAsync(CancellationToken token) => throw new NotSupportedException("Use the registered controlled provider, never a transport.");
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken token) => throw new NotSupportedException();
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class UnavailableComputer : IComputerToolService
    {
        public bool IsSupported => false;
        public Task<string> SnapshotAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> ListWindowsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<string> LaunchAppAsync(string name, CancellationToken token) => throw new NotSupportedException();
        public Task<string> FocusWindowAsync(string title, CancellationToken token) => throw new NotSupportedException();
        public Task<string> InvokeAsync(string window, string name, string id, CancellationToken token) => throw new NotSupportedException();
        public Task<string> ClickAsync(string window, int x, int y, string button, CancellationToken token) => throw new NotSupportedException();
        public Task<string> TypeAsync(string window, string text, CancellationToken token) => throw new NotSupportedException();
        public Task<string> PressAsync(string window, string keys, CancellationToken token) => throw new NotSupportedException();
        public Task<string> CloseWindowAsync(string title, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "regression.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "absent-state.json");
    }
}
