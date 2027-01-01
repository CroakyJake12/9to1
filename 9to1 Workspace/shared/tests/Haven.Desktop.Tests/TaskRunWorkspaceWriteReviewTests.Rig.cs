using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Haven.Desktop.Tests;

// Real native workspace/SQLite/Task owners; controlled catalogue only, no model calls.
public sealed partial class TaskRunWorkspaceWriteReviewTests
{
    private static OllamaToolCall Call(string tool)
    {
        var arguments = tool switch
        {
            "write_file" => new Dictionary<string, JsonElement>
            {
                ["path"] = JsonSerializer.SerializeToElement("main.cs"),
                ["content"] = JsonSerializer.SerializeToElement("// Workspace source\nconst string EDIT_TARGET = \"changed\";\n")
            },
            "replace_in_file" => new Dictionary<string, JsonElement>
            {
                ["path"] = JsonSerializer.SerializeToElement("main.cs"),
                ["old_text"] = JsonSerializer.SerializeToElement("original"),
                ["new_text"] = JsonSerializer.SerializeToElement("changed")
            },
            "apply_change_set" => new Dictionary<string, JsonElement>
            {
                ["changes_json"] = JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new[]
                {
                    new { path = "main.cs", content = "// Workspace source\nconst string EDIT_TARGET = \"changed\";\n",
                        expectedSha256 = WorkspaceToolOriginalDigest.Text(Rig.OriginalSource) }
                }))
            },
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        return new(tool, arguments);
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal const string OriginalSource = "// Workspace source\nconst string EDIT_TARGET = \"original\";\n";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "9to1-reviewed-write-" + Guid.NewGuid().ToString("N"));
        internal string Project { get; }
        internal string SourcePath => Path.Combine(Project, "main.cs");
        internal readonly Actors Actors = new();
        internal readonly CatalogueOnlyProvider Provider = new();
        internal readonly ReviewPolicy Policy = new();
        internal readonly ObservedEvents Events = new();
        internal readonly WorkspaceToolService Workspace;
        internal readonly WorkspaceToolRuntime Runtime;
        private readonly List<PendingRun> _runs = [];
        private readonly HashSet<Exception> _expectedFailureCauses = new(ReferenceEqualityComparer.Instance);
        internal void ObserveExpectedFailure(Exception failure)
        { foreach (var cause in Leaves(failure)) _expectedFailureCauses.Add(cause); }
        private static IEnumerable<Exception> Leaves(Exception failure) => failure is AggregateException compound
            ? compound.InnerExceptions.SelectMany(Leaves) : [failure];
        internal readonly ModelProviderRegistry Models;
        internal readonly SqliteDatabase Database;
        internal readonly CapabilityRegistryService Capabilities;
        internal readonly RemediationRepository Remediations;
        internal readonly TaskRunPermissionAuthority Authority;
        internal readonly TaskRunOriginalFrameOwner Frames;
        internal readonly WorkspaceTaskRunToolActionOwner Tools;
        internal readonly TaskExecutionCoordinator Tasks;
        internal TaskRunAttemptAdmission Attempt { get; private set; } = null!;

        private Rig()
        {
            Project = Path.Combine(_root, "project");
            Directory.CreateDirectory(Project);
            var paths = new Paths(Path.Combine(_root, "profile"));
            Directory.CreateDirectory(paths.DataDirectory);
            Database = new(paths);
            Capabilities = new(new CapabilityRepository(Database));
            Remediations = new(Database);
            Models = new([Provider]);
            var receipts = new WorkspaceTaskRunReceiptAuthority();
            Authority = new(Actors, Models, new Configuration(Provider), new Privacy(),
                new ModelPermissionEvaluator(new ModelPermissions()), receipts: receipts);
            TaskExecutionCoordinator? tasks = null;
            Frames = new((task, run, attempt, token) => tasks!.TryGetIssuedAttemptAsync(task, run, attempt, token));
            var effects = new WorkspaceTaskRunEffectAuthority(Authority, Policy, Policy);
            Workspace = new(effects);
            Runtime = new(Workspace);
            Tools = new(() => tasks!, Frames, Workspace, Capabilities, effects,
                OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux, receipts);
            Tasks = tasks = new(new TaskExecutionRepository(Database), Events,
                admissionAuthority: Authority, runtimeSettlement: Frames, toolActionOwner: Tools);
        }

        internal static async Task<Rig> CreateAsync(CancellationToken token)
        {
            var rig = new Rig();
            try
            {
                await rig.Database.InitializeAsync(token);
                await File.WriteAllTextAsync(rig.SourcePath, OriginalSource, token);
                var task = await rig.Tasks.BeginAuthorizedAsync(Guid.NewGuid(), Guid.NewGuid(),
                    "Original reviewed workspace write regression", TaskExecutionDurability.PersistedPlan, [], token);
                var route = await rig.Authority.CaptureSelectedRouteAsync(task, rig.Provider.Model,
                    [ToolCapability.Text, ToolCapability.Tools], [], token);
                rig.Attempt = await rig.Tasks.StartAttemptAsync(task.TaskId, task.ExecutionId, route, token);
                return rig;
            }
            catch (Exception primary)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup) { throw new AggregateException("Ask regression setup and retained cleanup failed.", primary, cleanup); }
                throw;
            }
        }

        internal async Task<TaskExecutionSnapshot> CurrentAsync(CancellationToken token) =>
            await Tasks.GetAsync(Attempt.Snapshot.TaskId, token)
            ?? throw new InvalidOperationException("The actual issued fixture Task disappeared.");

        internal async Task<PendingRun> StartAsync(OllamaToolCall call, CancellationToken token)
        {
            var before = await CurrentAsync(token);
            var preparation = await Tools.PrepareOriginalAsync(Attempt, before, Guid.NewGuid(), call,
                ToolRuntimeKind.Workspace, PermissionMode.Ask, Project, token);
            _ = await Tasks.RegisterOriginalToolActionAsync(preparation, null, "Review actual fixture file change", token);
            var run = new PendingRun(this, preparation, call);
            _runs.Add(run);
            run.Start();
            return run;
        }

        public async ValueTask DisposeAsync()
        {
            var errors = new List<Exception>();
            async Task Join(Func<Task> acquire)
            {
                Task? actual = null;
                try { actual = acquire(); await actual; }
                catch (Exception error) { errors.Add((Exception?)actual?.Exception ?? error); }
            }
            foreach (var run in _runs) run.Withdraw.Cancel();
            foreach (var run in _runs) await Join(() => run.Execution.WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None));
            foreach (var run in _runs) run.Dispose();
            Authority.RequestOriginalAdmissionSeal();
            Task? coordinatorClose = null; Task? framesClose = null; Task? catalogueClose = null;
            await Join(() => coordinatorClose = Tasks.CloseAndSuspendOriginalProducersAsync());
            await Join(() => framesClose = Frames.CloseAndDrainAsync());
            await Join(() => catalogueClose = Models.CloseOriginalCataloguesAndDrainAsync());
            if (_expectedFailureCauses.Count != 0)
            {
                AssertExpectedFailedCustody(errors,
                    coordinatorClose ?? throw new InvalidOperationException("The actual coordinator close was not acquired."),
                    framesClose ?? throw new InvalidOperationException("The actual frame close was not acquired."),
                    catalogueClose ?? throw new InvalidOperationException("The actual catalogue close was not acquired."));
                // This is an asserted FAILED settlement, not successful owner retirement.
                // Keep its private SQLite/source evidence and the owners' original custody;
                // never erase that evidence through the healthy-fixture deletion below.
                Assert.True(Directory.Exists(_root));
                return;
            }
            else if (errors.Count != 0)
                throw new AggregateException("The real fixture owners did not drain; its private SQLite/source directory is retained.", errors);
            // Clear only this fixture's actual pool after all borrowers have joined.
            await using (var connection = await Database.OpenAsync(CancellationToken.None)) SqliteConnection.ClearPool(connection);
            Directory.Delete(_root, recursive: true);
        }

        private void AssertExpectedFailedCustody(IReadOnlyList<Exception> errors,
            Task coordinatorClose, Task framesClose, Task catalogueClose)
        {
            Assert.NotEmpty(errors);
            Assert.All(_runs, run => Assert.True(run.Execution.IsCompleted));
            Assert.True(coordinatorClose.IsFaulted);
            Assert.True(framesClose.IsFaulted);
            Assert.True(catalogueClose.IsCompletedSuccessfully);

            var source = (ITaskRunOriginalAttemptRegistrationSource)Frames;
            var registered = source.RegisterOriginalAttemptDisposition(Attempt, CancellationToken.None);
            Assert.True(source.IsIssuedOriginalAttemptRegistrationDisposition(registered, Attempt));
            Assert.Same(Attempt, registered.OriginalAdmission);
            Assert.Equal(TaskRunOriginalAttemptRegistrationKind.Registered, registered.Kind);
            Assert.Null(registered.OriginalRefusal);
            Assert.True(registered.OriginalRegistration is { IsCompletedSuccessfully: true });
            var settlement = registered.OriginalSettlement
                ?? throw new InvalidOperationException("The actual registered settlement was not retained.");
            Assert.True(settlement.IsFaulted);
            Assert.True(registered.OriginalLeaseClose is { IsCompletedSuccessfully: true });
            Assert.Null(registered.OriginalRetirementAcknowledgment);
            Assert.NotEmpty(Leaves(settlement.Exception!));
            Assert.All(Leaves(settlement.Exception!), cause => Assert.True(_expectedFailureCauses.Contains(cause),
                "The real failed settlement contains an unexpected source cause: " + cause));
            Assert.All(Leaves(framesClose.Exception!), cause => Assert.True(_expectedFailureCauses.Contains(cause),
                "The actual frame close contains an unexpected source cause: " + cause));

            // LateAdmissionCustody independently refuses successful whole settlement for
            // this SAME faulted registration even though its actual lease close succeeded.
            // Accept only that exact additional coordinator observation after proving the
            // issued registration/settlement/lease facts above; never any generic failure.
            var additional = errors.SelectMany(Leaves).Where(cause => !_expectedFailureCauses.Contains(cause))
                .Distinct(ReferenceEqualityComparer.Instance).ToArray();
            var refusal = Assert.IsType<InvalidOperationException>(Assert.Single(additional));
            Assert.Equal("Actual registered originals lack a successful whole settlement and lease close.", refusal.Message);
            Assert.Contains(Leaves(coordinatorClose.Exception!), cause => ReferenceEquals(cause, refusal));

            foreach (var run in _runs)
            {
                var preparation = Assert.IsAssignableFrom<IWorkspaceToolActionPreparation>(run.Preparation);
                var invocation = Assert.IsAssignableFrom<IWorkspaceOriginalInvocation>(preparation.OriginalInvocation);
                Assert.True(((IWorkspaceOriginalInvocationSource)Workspace).IsIssuedOriginal(invocation));
                var physicalClose = invocation.CloseAndDrainAsync();
                Assert.True(physicalClose.IsCompleted); // Already joined by its original execution.
                if (physicalClose.Exception is { } physicalFailure)
                    Assert.All(Leaves(physicalFailure), cause => Assert.True(_expectedFailureCauses.Contains(cause),
                        "The actual native close contains an unexpected source cause: " + cause));
                Assert.False(physicalClose.IsCanceled);
            }
        }
    }

    private sealed class PendingRun : IDisposable
    {
        private readonly Rig _rig;
        private readonly OllamaToolCall _call;
        private readonly TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly IDisposable _watch;
        internal readonly CancellationTokenSource Withdraw = new();
        internal ITaskRunToolActionPreparation Preparation { get; }
        internal Task<TaskRunToolActionResult> Execution { get; private set; } = null!;
        internal PendingRun(Rig rig, ITaskRunToolActionPreparation preparation, OllamaToolCall call)
        {
            _rig = rig; Preparation = preparation; _call = call;
            _watch = rig.Tasks.WatchOriginalTaskWorkspaceWriteChanges(hint =>
            {
                if (hint.TaskId == preparation.OriginalAttempt.Snapshot.TaskId &&
                    hint.ExecutionId == preparation.OriginalAttempt.Snapshot.ExecutionId) _published.TrySetResult();
            });
        }
        internal void Start() => Execution = _rig.Tools.ExecuteOriginalAsync(Preparation,
            token => _rig.Runtime.ExecuteOriginalAsync(_rig.Project, _call, Preparation, token), Withdraw.Token);
        internal async Task<TaskRunWorkspaceWriteReview> ReviewAsync(CancellationToken token)
        {
            await _published.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            return await _rig.Tasks.ReadOriginalTaskWorkspaceWriteReviewAsync(Preparation.OriginalAttempt.Snapshot.TaskId,
                Preparation.OriginalAttempt.Snapshot.ExecutionId, token)
                ?? throw new InvalidOperationException("The actual native review was not published.");
        }
        internal async Task<TaskExecutionSnapshot> AcknowledgeAsync(CancellationToken token)
        {
            var result = await Execution.WaitAsync(TimeSpan.FromSeconds(20), token);
            var snapshot = await _rig.Tasks.RecordOriginalToolActionOutcomeAsync(Preparation, result, token);
            await _rig.Tasks.RetireAcknowledgedToolOriginalAsync(Preparation, snapshot);
            return snapshot;
        }
        public void Dispose() { _watch.Dispose(); Withdraw.Dispose(); }
    }

    private sealed class Actors : IAuthenticatedResourceActorSource
    {
        internal AuthenticatedResourceActor Current { get; set; } = new("fixture-actor", "fixture-profile", null, null, "fixture-auth-revision");
        internal Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>>? Read;
        public ValueTask<AuthenticatedResourceActor?> GetCurrentAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Read?.Invoke(token) ?? ValueTask.FromResult<AuthenticatedResourceActor?>(Current); }
    }

    private sealed class ReviewPolicy : IPermissionDecisionEngine, IPermissionOriginalEffectFence
    {
        private readonly PermissionDecisionEngine _actual = new();
        internal bool DenyCapability;
        internal Action<int>? AfterNativeBoundary;
        private int _boundaries;
        public HavenPermissionPolicy Policy => _actual.Policy;
        public IReadOnlySet<string> Grants => _actual.Grants;
        public PermissionDecision Evaluate(string scope, CapabilityRiskClass risk, bool requiresPermission, string reason) =>
            DenyCapability && scope.StartsWith("capability:", StringComparison.Ordinal)
                ? new(PermissionDecisionKind.Denied, scope, "Explicit fixture denial") : _actual.Evaluate(scope, risk, requiresPermission, reason);
        public void SetPolicy(HavenPermissionPolicy policy) => _actual.SetPolicy(policy);
        public void Grant(string scope) => _actual.Grant(scope);
        public void Revoke(string scope) => _actual.Revoke(scope);
        public T RunOriginalEffect<T>(string scope, CapabilityRiskClass risk, bool requiresPermission, string reason, Func<T> body) =>
            _actual.RunOriginalEffect(scope, risk, requiresPermission, reason, () =>
            {
                var result = body(); AfterNativeBoundary?.Invoke(++_boundaries); return result;
            });
    }

    private sealed class CatalogueOnlyProvider : IModelProvider
    {
        public string Id => "games-ask-fixture";
        public string DisplayName => "Controlled catalogue only; no model transport";
        public bool IsLocal => true;
        public bool CanManageModels => false;
        public ModelProviderKind Kind => ModelProviderKind.Ollama;
        internal int ModelStarts;
        internal ProviderModelDescriptor Model { get; } = new("games-ask-fixture", true,
            new("fixture-model", 0, "TEST-ONLY", "", "", new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Tools }, DateTimeOffset.UnixEpoch));
        public Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyList<ProviderModelDescriptor>>([Model]); }
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken token) => throw new NotSupportedException("No provider health request is admitted.");
        private InvalidOperationException Invocation() { ModelStarts++; return new("No model invocation is admitted by this regression."); }
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken token) => throw Invocation();
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) => throw Invocation();
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token) => throw Invocation();
    }

    private sealed class Configuration(CatalogueOnlyProvider provider) : IProviderConfigurationStore
    {
        private ProviderConfiguration Value => new(provider.Id, provider.Kind, provider.DisplayName,
            "http://fixture.invalid", true, true, false, new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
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

    private sealed class ObservedEvents : IExecutionEventSink
    {
        internal List<ExecutionEvent> Observed { get; } = [];
        public bool TryPublish(ExecutionEvent entry) { Observed.Add(entry); return true; }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "fixture.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "absent-state.json");
    }
}
