using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>
/// Software-only scripted gateway fixtures with a real mission store and disposable
/// Git worktree. These tests do not constitute live model or backend qualification.
/// </summary>
public sealed class DeveloperWorkerCompletionProvenanceTests
{
    [Fact]
    public async Task Received_binding_is_persisted_before_edit_and_survives_store_reload()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway { Content = EditAction(), Reasoning = "private-reasoning-marker" };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);
        var task = mission.ActiveTask!;
        var target = Path.Combine(task.WorktreePath!, "src", "Target.cs");
        var sawBeforeEdit = false;
        engine.EventRecorded += ev =>
        {
            if (ev.Kind != DeveloperWorkerCompletionBinding.EventKind) return;
            Assert.Equal(Baseline, File.ReadAllText(target));
            Assert.Equal(ev, Assert.Single(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind));
            sawBeforeEdit = true;
        };

        await engine.RunSingleStepAsync();

        Assert.True(sawBeforeEdit);
        Assert.Equal(Edited, File.ReadAllText(target));
        var reloaded = new DeveloperAutonomousMissionStore(fixture.Options.StoreDirectory!);
        var events = reloaded.ReadEvents(mission.MissionId);
        var ev = Assert.Single(events, item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        var binding = ReadBinding(ev);
        var transcript = reloaded.ReadTranscript(mission.MissionId);
        var assistant = Assert.Single(transcript, message => message.Role == "assistant");
        Assert.Equal(mission.MissionId, binding.MissionId);
        Assert.Equal(task.TaskId, binding.TaskId);
        Assert.Equal(task.TaskId, ev.TaskId);
        Assert.Equal("worker", ev.ModelId);
        Assert.Equal("worker", binding.RequestedModelId);
        Assert.Equal(gateway.CompletionModelId, binding.CompletionReportedModelId);
        Assert.Equal(gateway.RunId, binding.CompletionReportedRunId);
        Assert.Equal(assistant.Index, binding.AssistantMessageIndex);
        Assert.Equal(assistant.Sha256, binding.AssistantMessageSha256);
        Assert.Equal(assistant.ChainSha256, binding.AssistantChainSha256);
        Assert.Equal(Digest(gateway.Content), binding.ContentSha256);
        Assert.Equal(Digest($"assistant\n{gateway.Content}\n{gateway.Reasoning}"), assistant.Sha256);
        var previousChain = assistant.Index == 0 ? "" : transcript[assistant.Index - 1].ChainSha256;
        Assert.Equal(Digest($"{mission.MissionId}|{assistant.Index}|{assistant.Sha256}|{previousChain}"), assistant.ChainSha256);
        Assert.True(binding.ParsedJsonObject);
        Assert.True(reloaded.VerifyTranscriptIntegrity(mission.MissionId, out var error), error);
        Assert.True(ev.Sequence < Assert.Single(events, item => item.Kind == "worker_action").Sequence);
        Assert.DoesNotContain("private-reasoning-marker", ev.Details!);
        Assert.DoesNotContain("private-edit-marker", ev.Details!);
        Assert.DoesNotContain("private-objective-marker", ev.Details!);
        Assert.DoesNotContain("private-memory-marker", ev.Details!);
        var saved = reloaded.LoadMission(mission.MissionId)!;
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Empty(gateway.StoppedRuns);
    }

    [Fact]
    public async Task Parse_error_reply_is_bound_without_claiming_a_dispatched_action()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway { Content = "private-malformed-reply-marker λ", Reasoning = "private-reasoning-marker" };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);

        await engine.RunSingleStepAsync();

        var ev = Assert.Single(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        var binding = ReadBinding(ev);
        var assistant = Assert.Single(fixture.Store.ReadTranscript(mission.MissionId), message => message.Role == "assistant");
        Assert.False(binding.ParsedJsonObject);
        Assert.Equal(gateway.RunId, binding.CompletionReportedRunId);
        Assert.Equal(assistant.Index, binding.AssistantMessageIndex);
        Assert.Equal(assistant.Sha256, binding.AssistantMessageSha256);
        Assert.Equal(assistant.ChainSha256, binding.AssistantChainSha256);
        Assert.Equal(Digest(gateway.Content), binding.ContentSha256);
        Assert.DoesNotContain("private-malformed-reply-marker", ev.Details!);
        Assert.DoesNotContain("private-reasoning-marker", ev.Details!);
        var action = Assert.Single(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "worker_action");
        Assert.Contains("parse_error", action.Message);
        Assert.True(ev.Sequence < action.Sequence);
        Assert.Equal(1, engine.CurrentMission!.ActiveTask!.TurnCount);
        Assert.Equal(Baseline, File.ReadAllText(Path.Combine(mission.ActiveTask!.WorktreePath!, "src", "Target.cs")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t")]
    public async Task Missing_completion_run_id_remains_unknown_even_with_an_acknowledged_id(string runId)
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway { Content = "{\"op\":\"list_files\"}", RunId = runId,
            AcknowledgedRunId = "scripted-acknowledgement-only" };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);

        await engine.RunSingleStepAsync();

        var ev = Assert.Single(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        Assert.Null(ReadBinding(ev).CompletionReportedRunId);
        using var details = JsonDocument.Parse(ev.Details!);
        Assert.Equal(JsonValueKind.Null, details.RootElement.GetProperty("completionReportedRunId").ValueKind);
        Assert.DoesNotContain(gateway.AcknowledgedRunId, ev.Details!);
        Assert.Null(engine.CurrentMission!.ActiveDulcheRunId);
        Assert.False(engine.CurrentMission!.CompletionStopUnconfirmed);
        Assert.Empty(gateway.StoppedRuns);
    }

    [Fact]
    public async Task Cancellation_at_received_event_retains_binding_without_notes_or_tool_effects()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        var gateway = new ScriptedGateway { Content = EditAction() };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);
        engine.EventRecorded += ev =>
        {
            if (ev.Kind == DeveloperWorkerCompletionBinding.EventKind) cancellation.Cancel();
        };

        await engine.RunSingleStepAsync(cancellation.Token);

        var saved = fixture.Store.LoadMission(mission.MissionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Paused, saved.State);
        Assert.Equal(0, saved.ActiveTask!.TurnCount);
        Assert.Empty(saved.Notes);
        Assert.Equal(Baseline, File.ReadAllText(Path.Combine(saved.ActiveTask!.WorktreePath!, "src", "Target.cs")));
        Assert.Single(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "worker_action");
        Assert.Single(fixture.Store.ReadTranscript(mission.MissionId), message => message.Role == "assistant");
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
        Assert.Empty(gateway.StoppedRuns);
    }

    [Fact]
    public async Task Failed_event_append_leaves_unbound_transcript_and_prevents_dispatch()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway { Content = EditAction() };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);
        var eventsPath = Path.Combine(fixture.Store.GetMissionDirectory(mission.MissionId), "events.jsonl");
        var retainedPath = eventsPath + ".retained-test-preimage";
        var previousEvents = File.ReadAllBytes(eventsPath);
        var injected = false;
        engine.MissionChanged += state =>
        {
            if (injected || fixture.Store.ReadTranscript(state.MissionId).LastOrDefault()?.Role != "assistant") return;
            // A real filesystem append failure after transcript persistence, without
            // changing the production store or discarding earlier fixture events.
            File.Move(eventsPath, retainedPath);
            Directory.CreateDirectory(eventsPath);
            injected = true;
        };

        Exception? failure;
        try { failure = await Record.ExceptionAsync(() => engine.RunSingleStepAsync()); }
        finally
        {
            if (injected)
            {
                Directory.Delete(eventsPath);
                File.Move(retainedPath, eventsPath);
            }
        }

        Assert.True(injected);
        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.Equal(previousEvents, File.ReadAllBytes(eventsPath));
        var saved = fixture.Store.LoadMission(mission.MissionId)!;
        Assert.Equal(DeveloperAutonomousMissionState.Failed, saved.State);
        Assert.Equal(0, saved.ActiveTask!.TurnCount);
        Assert.Empty(saved.Notes);
        Assert.Equal(Baseline, File.ReadAllText(Path.Combine(saved.ActiveTask!.WorktreePath!, "src", "Target.cs")));
        Assert.Single(fixture.Store.ReadTranscript(mission.MissionId), message => message.Role == "assistant");
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "worker_action");
        Assert.Null(saved.ActiveDulcheRunId);
        Assert.False(saved.CompletionStopUnconfirmed);
    }

    [Fact]
    public async Task Cancellation_before_canonical_append_does_not_fabricate_a_binding()
    {
        using var fixture = await Fixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        var gateway = new ScriptedGateway { Content = EditAction(), BeforeReturn = cancellation.Cancel };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);

        await engine.RunSingleStepAsync(cancellation.Token);

        Assert.DoesNotContain(fixture.Store.ReadTranscript(mission.MissionId), message => message.Role == "assistant");
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        Assert.Equal(Baseline, File.ReadAllText(Path.Combine(mission.ActiveTask!.WorktreePath!, "src", "Target.cs")));
        Assert.Null(engine.CurrentMission!.ActiveDulcheRunId);
        Assert.False(engine.CurrentMission!.CompletionStopUnconfirmed);
        Assert.Empty(gateway.StoppedRuns);
    }

    [Fact]
    public async Task Incomplete_transport_reply_has_no_canonical_completion_binding_or_edit()
    {
        using var fixture = await Fixture.CreateAsync();
        var gateway = new ScriptedGateway { Content = EditAction(), FinishReason = "length" };
        await using var engine = fixture.Engine(gateway);
        var mission = await AdmitAsync(engine);

        await Assert.ThrowsAsync<InvalidDataException>(() => engine.RunSingleStepAsync());

        Assert.DoesNotContain(fixture.Store.ReadTranscript(mission.MissionId), message => message.Role == "assistant");
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == DeveloperWorkerCompletionBinding.EventKind);
        Assert.Contains(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "model_output_incomplete");
        Assert.Equal(Baseline, File.ReadAllText(Path.Combine(mission.ActiveTask!.WorktreePath!, "src", "Target.cs")));
        Assert.Null(engine.CurrentMission!.ActiveDulcheRunId);
        Assert.False(engine.CurrentMission!.CompletionStopUnconfirmed);
    }

    private const string Baseline = "// initial\n";
    private const string Edited = "// private-edit-marker λ\n";
    private static string EditAction() => new JsonObject
    {
        ["op"] = "edit_file", ["path"] = "src/Target.cs", ["old"] = Baseline, ["new"] = Edited,
        ["memory"] = new JsonObject { ["finding"] = "private-memory-marker" }
    }.ToJsonString();

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static DeveloperWorkerCompletionBinding ReadBinding(DeveloperMissionEvent ev)
    {
        using var payload = JsonDocument.Parse(ev.Details!);
        Assert.Equal(DeveloperWorkerCompletionBinding.CurrentSchema, payload.RootElement.GetProperty("schema").GetString());
        var binding = Assert.IsType<DeveloperWorkerCompletionBinding>(JsonSerializer.Deserialize<DeveloperWorkerCompletionBinding>(
            ev.Details!, DeveloperAutonomousMissionStore.JsonOptions));
        Assert.Equal(DeveloperWorkerCompletionBinding.CurrentSchema, binding.Schema);
        return binding;
    }

    private static async Task<DeveloperAutonomousMission> AdmitAsync(DeveloperAutonomousMissionEngine engine)
    {
        await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        Assert.NotNull(engine.CurrentMission!.ActiveTask);
        return engine.CurrentMission!;
    }

    private sealed class ScriptedGateway : IDeveloperModelGateway
    {
        internal string Content { get; init; } = "";
        internal string Reasoning { get; init; } = "";
        internal string RunId { get; init; } = "scripted-completion-run";
        internal string AcknowledgedRunId { get; init; } = "scripted-acknowledged-run";
        internal string CompletionModelId { get; init; } = "scripted-completion-model";
        internal string FinishReason { get; init; } = "stop";
        internal Action? BeforeReturn { get; init; }
        internal List<string> StoppedRuns { get; } = [];
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeveloperDulcheStatus("ready", false,
                [new("worker", "Scripted software test worker", "loaded", null, 32768, 1, null, null)],
                new(24000, 64000, 100L * 1024 * 1024 * 1024, null, []), 0));
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages,
            CancellationToken cancellationToken = default) => Task.FromResult(128);
        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            onRunStarted?.Invoke(AcknowledgedRunId);
            BeforeReturn?.Invoke();
            return Task.FromResult(new DeveloperCompletionResult(RunId, CompletionModelId,
                Content, Reasoning, FinishReason, 128, 32, 1, TimeSpan.Zero));
        }
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default)
        {
            StoppedRuns.Add(dulcheRunId);
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal DeveloperAutonomousMissionEngine Engine(ScriptedGateway gateway) => new(Options, gateway, Store);
        internal static async Task<Fixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("9to1-completion-provenance-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                File.WriteAllText(Path.Combine(repo, "src", "Target.cs"), Baseline);
                File.WriteAllText(Path.Combine(repo, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "tests", "Acceptance.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(programme, "provenance.md"), "## DEV-PROVENANCE-001 — Retain completion provenance\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Provenance Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                return new Fixture(root, new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorkerModelId = "worker", SupervisorModelId = "worker", GuardedIntegration = false,
                    RequireSupervisorReview = false, MaxCompletionTokens = 128, Objective = "private-objective-marker",
                    SdkLockPath = Path.Combine(root.FullName, "sdk.lock"),
                    DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet")
                });
            }
            catch { root.Delete(true); throw; }
        }
        public void Dispose() => root.Delete(true);
    }
}
