using Dulche.Runtime;
using Haven.Application;
using Xunit;

namespace Dulche.Runtime.Tests;

/// <summary>CPU-only collaborative-conversation controls with scripted executors: same-model
/// multi-participant attribution, directed delivery and private-scope isolation, bounded
/// agent-to-agent rounds with no-progress stop, per-participant cancellation, visibility
/// projection, leader assignment, and snapshot/restore identity stability.</summary>
public sealed class CollaborativeConversationTests
{
    private static CollaborativeParticipant Participant(string id, string role, string memory,
        IEnumerable<string>? tools = null, bool canMessageAgents = true)
        => CollaborativeParticipant.Create(id, id, role, $"{role} instructions", memory, tools,
            modelId: "shared-model", canMessageAgents: canMessageAgents);

    private static CollaborativeConversation Team(AssistantAssistantChatVisibility visibility = AssistantAssistantChatVisibility.Relevant)
        => new("team-1",
        [
            Participant("video-a", "video", "mem-video", ["create-video"]),
            Participant("dev-a", "programming", "mem-dev", ["run-code", "edit-files"]),
            Participant("quiet-a", "planning", "mem-plan"),
        ], assistantAssistantVisibility: visibility);

    [Fact]
    public async Task Same_model_participants_reply_with_immutable_individual_attribution()
    {
        var team = Team();
        var outcome = await team.RunTurnAsync("Make a launch video and the page code.", async (request, _) =>
        {
            await Task.Delay(10);
            return request.ParticipantId switch
            {
                "video-a" => new CollaborativeReply("Video cut rendered."),
                "dev-a" => new CollaborativeReply("Page updated."),
                _ => null, // planning legitimately declines: no fabricated reply
            };
        });
        Assert.Contains("video-a", outcome.RespondedParticipantIds);
        Assert.Contains("dev-a", outcome.RespondedParticipantIds);
        Assert.Contains("quiet-a", outcome.DeclinedParticipantIds);
        var replies = team.Messages.Where(m => m.Kind == CollaborativeMessageKind.AssistantToUser).ToArray();
        Assert.Equal(["dev-a", "video-a"], replies.Select(m => m.AuthorParticipantId).OrderBy(x => x).ToArray());
        Assert.DoesNotContain(team.Messages, m => m.AuthorParticipantId == "team-1" || m.Content.Contains("Team:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Directed_user_message_reaches_only_the_named_participant()
    {
        var team = Team();
        var seen = new List<string>();
        await team.RunTurnAsync("@video-a only", (request, _) =>
        {
            seen.Add(request.ParticipantId);
            return Task.FromResult<CollaborativeReply?>(new CollaborativeReply("done"));
        }, directedParticipantIds: ["video-a"], directedToAllAgents: false);
        Assert.Equal(["video-a"], seen);
    }

    [Fact]
    public void Private_notes_never_enter_another_participants_context()
    {
        var team = Team();
        team.AddPrivateNote("video-a", "client secret project codename");
        team.PostUserMessage("status?", directedParticipantIds: ["dev-a"], directedToAllAgents: false);
        var devContext = team.ContextFor("dev-a");
        Assert.DoesNotContain(devContext.Context, m => m.Content.Contains("codename", StringComparison.Ordinal));
        Assert.Empty(devContext.PrivateNotes);
        var videoContext = team.ContextFor("video-a");
        Assert.Contains("client secret project codename", videoContext.PrivateNotes);
    }

    [Fact]
    public async Task Agent_to_agent_chain_is_bounded_and_told_to_stop_on_no_progress()
    {
        var team = Team();
        team.AddPrivateNote("dev-a", "x");
        var calls = 0;
        var outcome = await team.RunTurnAsync("go", (request, _) =>
        {
            calls++;
            // dev always sends the identical A2A message to video; video always repeats it back.
            return Task.FromResult<CollaborativeReply?>(
                new CollaborativeReply("same observation", DirectedParticipantIds: [request.ParticipantId == "dev-a" ? "video-a" : "dev-a"], Relevant: true));
        }, directedParticipantIds: ["dev-a"], directedToAllAgents: false);
        Assert.True(outcome.StoppedForNoProgress || calls <= 2 * team.MaximumRounds);
        Assert.True(calls < 20, $"agent-to-agent loop was not bounded (executor calls={calls})");
        Assert.Contains(team.Messages, m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
    }

    [Fact]
    public async Task Cancelling_one_participant_does_not_cancel_siblings()
    {
        var team = Team();
        var outcome = await team.RunTurnAsync("go", async (request, token) =>
        {
            await Task.Yield();
            if (request.ParticipantId == "video-a") throw new OperationCanceledException();
            return new CollaborativeReply("ok from " + request.ParticipantId);
        });
        Assert.Contains("video-a", outcome.CancelledParticipantIds);
        Assert.Contains("dev-a", outcome.RespondedParticipantIds);
        Assert.Contains(team.Messages, m => m.AuthorParticipantId == "dev-a");
        Assert.DoesNotContain(team.Messages, m => m.AuthorParticipantId == "video-a" && m.Kind == CollaborativeMessageKind.AssistantToUser);
    }

    [Fact]
    public async Task Visibility_projection_hides_only_assistant_chat_never_user_messages_or_audit()
    {
        var team = Team(AssistantAssistantChatVisibility.None);
        await team.RunTurnAsync("go", (request, _) => Task.FromResult<CollaborativeReply?>(
            request.ParticipantId == "dev-a"
                ? new CollaborativeReply("ping", DirectedParticipantIds: ["video-a"], Relevant: true)
                : new CollaborativeReply("answer to user")) , directedParticipantIds: ["dev-a", "video-a"], directedToAllAgents: false);
        var visible = team.VisibleMessages();
        Assert.DoesNotContain(visible, m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
        Assert.Contains(visible, m => m.Kind == CollaborativeMessageKind.User);
        Assert.Contains(team.Messages, m => m.Kind == CollaborativeMessageKind.AssistantToAssistant); // audit intact

        team.SetAssistantAssistantVisibility(AssistantAssistantChatVisibility.Relevant);
        Assert.Contains(team.VisibleMessages(), m => m.Kind == CollaborativeMessageKind.AssistantToAssistant && m.Relevant);
        team.SetAssistantAssistantVisibility(AssistantAssistantChatVisibility.All);
        Assert.Contains(team.VisibleMessages(), m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
    }

    [Fact]
    public void Leader_mode_assignment_is_leader_only_and_scope_never_widens()
    {
        var team = new CollaborativeConversation("team-2",
            [Participant("lead", "coordinator", "mem-lead"), Participant("worker", "video", "mem-worker", ["create-video"])],
            CollaborativeCoordinationMode.DesignatedLeader, leaderParticipantId: "lead");
        Assert.Throws<InvalidOperationException>(() => team.AssignTask("t1", "worker", "worker"));
        var msg = team.AssignTask("t1", "worker", "lead");
        Assert.Equal("lead", msg.AuthorParticipantId);
        var snapshot = team.Snapshot();
        var restored = CollaborativeConversation.Restore(snapshot);
        Assert.Equal(team.ConversationId, restored.ConversationId);
        Assert.Equal(["lead", "worker"], restored.Participants.Select(p => p.ParticipantId).OrderBy(x => x).ToArray());
        Assert.Contains(restored.Messages, m => m.Kind == CollaborativeMessageKind.Assignment && m.TaskId == "t1");
        Assert.Equal(CollaborativeCoordinationMode.DesignatedLeader, restored.CoordinationMode);
    }

    [Fact]
    public void Assignment_lifecycle_requires_begun_execution_and_own_reply_evidence()
    {
        var team = Team();
        var assignment = team.AssignTask("t-exec", "dev-a", CollaborativeConversation.UserAuthorId, "Write the page");
        var record = Assert.Single(team.AssignmentsFor("dev-a"));
        Assert.Equal(CollaborativeAssignmentState.Assigned, record.State);
        Assert.Equal("user", record.AuthorParticipantId);

        // Completion cannot be forged before execution begins or without the assignee's reply.
        Assert.Throws<InvalidOperationException>(() =>
            team.CompleteAssignmentExecution("t-exec", "dev-a", assignment.MessageId));
        var running = team.BeginAssignmentExecution("t-exec", "dev-a");
        Assert.Equal(CollaborativeAssignmentState.Running, running.State);
        Assert.Equal(running, team.BeginAssignmentExecution("t-exec", "dev-a")); // idempotent resume

        var reply = team.AppendAssignmentReply("dev-a", "Page written.", assignment.MessageId, "t-exec");
        Assert.Equal(CollaborativeMessageKind.TaskResult, reply.Kind);
        Assert.Equal("t-exec", reply.TaskId);
        Assert.Throws<InvalidOperationException>(() =>
            team.CompleteAssignmentExecution("t-exec", "dev-a", assignment.MessageId)); // not own reply
        Assert.Throws<ArgumentException>(() =>
            team.CompleteAssignmentExecution("t-exec", "video-a", reply.MessageId)); // not assignee's assignment

        var completed = team.CompleteAssignmentExecution("t-exec", "dev-a", reply.MessageId);
        Assert.Equal(CollaborativeAssignmentState.Completed, completed.State);
        Assert.Equal(reply.MessageId, completed.EvidenceMessageId);

        // Completed is terminal: no re-execution, no decline afterwards.
        Assert.Throws<InvalidOperationException>(() => team.BeginAssignmentExecution("t-exec", "dev-a"));
        Assert.Throws<InvalidOperationException>(() => team.DeclineAssignmentExecution("t-exec", "dev-a", "late"));

        // Unknown task/participant fails loudly instead of fabricating a record.
        Assert.Throws<ArgumentException>(() => team.BeginAssignmentExecution("missing", "dev-a"));
        Assert.Throws<ArgumentException>(() => team.BeginAssignmentExecution("t-exec", "missing"));

        // Snapshot/restore keeps the assignment and its evidence-based completion.
        var restored = CollaborativeConversation.Restore(team.Snapshot());
        var restoredRecord = Assert.Single(restored.AssignmentsFor("dev-a"));
        Assert.Equal(CollaborativeAssignmentState.Completed, restoredRecord.State);
        Assert.Equal(reply.MessageId, restoredRecord.EvidenceMessageId);
    }

    [Fact]
    public void Assignment_decline_can_be_retried_by_beginning_again()
    {
        var team = Team();
        team.AssignTask("t-decline", "quiet-a", CollaborativeConversation.UserAuthorId);
        team.BeginAssignmentExecution("t-decline", "quiet-a");
        var declined = team.DeclineAssignmentExecution("t-decline", "quiet-a", "No capacity this turn.");
        Assert.Equal(CollaborativeAssignmentState.Declined, declined.State);
        Assert.Equal("No capacity this turn.", declined.DeclineReason);
        var retried = team.BeginAssignmentExecution("t-decline", "quiet-a");
        Assert.Equal(CollaborativeAssignmentState.Running, retried.State);
        Assert.Null(retried.DeclineReason);

        // AssignmentRequest carries the assignment trigger, task id and intersected tools.
        var request = team.AssignmentRequest("t-decline", "quiet-a", new HashSet<string> { "run-code" });
        Assert.Equal("t-decline", request.TaskId);
        Assert.Empty(request.EffectiveToolPermissions); // quiet-a has no tool permissions to widen
        Assert.Contains(request.EligibleContext, m => m.Kind == CollaborativeMessageKind.Assignment && m.TaskId == "t-decline");
    }

    [Fact]
    public void Procedure_graph_orders_dependencies_and_rejects_invalid_graphs()
    {
        var graph = new CollaborativeProcedureGraph(
        [
            new("d", "t-d", "quiet-a", "D", ["b", "c"]),
            new("b", "t-b", "dev-a", "B", ["a"]),
            new("c", "t-c", "video-a", "C", ["a"]),
            new("a", "t-a", "dev-a", "A"),
        ]);
        var ordered = graph.TopologicalOrder();
        Assert.Equal("a", ordered[0].StepId);
        Assert.Equal("d", ordered[^1].StepId);
        Assert.True(ordered.Select(s => s.StepId).ToList().IndexOf("b") < ordered.Select(s => s.StepId).ToList().IndexOf("d"));

        Assert.Throws<ArgumentException>(() => new CollaborativeProcedureGraph([]).TopologicalOrder());
        Assert.Throws<ArgumentException>(() => new CollaborativeProcedureGraph(
        [
            new("a", "t-1", "dev-a", "A"), new("a", "t-2", "dev-a", "A again"),
        ]).TopologicalOrder());
        Assert.Throws<ArgumentException>(() => new CollaborativeProcedureGraph(
        [
            new("a", "t-1", "dev-a", "A", ["missing"]),
        ]).TopologicalOrder());
        Assert.Throws<ArgumentException>(() => new CollaborativeProcedureGraph(
        [
            new("a", "t-1", "dev-a", "A", ["b"]), new("b", "t-2", "dev-a", "B", ["a"]),
        ]).TopologicalOrder());
    }

    [Fact]
    public void Blocked_assignment_cannot_be_completed_and_completed_cannot_be_blocked()
    {
        var team = Team();
        var assignment = team.AssignTask("t-block", "dev-a", CollaborativeConversation.UserAuthorId);
        var blocked = team.BlockAssignmentExecution("t-block", "dev-a", "Dependency step did not complete.");
        Assert.Equal(CollaborativeAssignmentState.Blocked, blocked.State);
        Assert.Equal(CollaborativeAssignmentState.Blocked,
            Assert.Single(team.AssignmentsFor("dev-a")).State);
        // Blocked is not Running: completion still requires a begun execution with evidence.
        var reply = team.AppendAssignmentReply("dev-a", "done anyway", assignment.MessageId, "t-block");
        Assert.Throws<InvalidOperationException>(() =>
            team.CompleteAssignmentExecution("t-block", "dev-a", reply.MessageId));

        var team2 = Team();
        var a2 = team2.AssignTask("t-done", "dev-a", CollaborativeConversation.UserAuthorId);
        team2.BeginAssignmentExecution("t-done", "dev-a");
        var r2 = team2.AppendAssignmentReply("dev-a", "done", a2.MessageId, "t-done");
        team2.CompleteAssignmentExecution("t-done", "dev-a", r2.MessageId);
        Assert.Throws<InvalidOperationException>(() =>
            team2.BlockAssignmentExecution("t-done", "dev-a", "too late"));
    }

    [Fact]
    public void Relevance_classifier_applies_assignment_direct_menion_broadcast_and_topical_rules()
    {
        var finance = CollaborativeParticipant.Create("fin-a", "Finance", "finance", "budget spreadsheets and figures", "mem-fin");
        var cooking = CollaborativeParticipant.Create("cook-a", "Cook", "cooking", "recipes menus and cooking", "mem-cook");
        CollaborativeMessage Msg(string author, string content,
            CollaborativeMessageKind kind = CollaborativeMessageKind.AssistantToAssistant,
            string[]? directed = null, bool all = false, string? task = null)
            => new("m1", "c1", author, kind, content, directed ?? [], all, false, 1, TaskId: task);

        var broadcast = Msg("dev-a", "can anyone check the budget spreadsheet figures?", all: true);
        var financeMatch = CollaborativeRelevanceClassifier.Classify(finance, broadcast);
        Assert.True(financeMatch.Relevant);
        Assert.StartsWith("topical-overlap:", financeMatch.Reason, StringComparison.Ordinal);
        Assert.True(financeMatch.Score > 0);
        var cookMiss = CollaborativeRelevanceClassifier.Classify(cooking, broadcast);
        Assert.False(cookMiss.Relevant);
        Assert.Equal("no-topical-overlap", cookMiss.Reason);
        Assert.Equal(0, cookMiss.Score);

        Assert.Equal("user-broadcast",
            CollaborativeRelevanceClassifier.Classify(cooking, Msg("user", "status everyone?", CollaborativeMessageKind.User, all: true)).Reason);
        Assert.Equal("directed",
            CollaborativeRelevanceClassifier.Classify(cooking, Msg("dev-a", "totally unrelated words", directed: ["cook-a"])).Reason);
        Assert.Equal("mention",
            CollaborativeRelevanceClassifier.Classify(cooking, Msg("dev-a", "@Cook can you look?", all: true)).Reason);
        Assert.Equal("assignment",
            CollaborativeRelevanceClassifier.Classify(cooking,
                Msg("user", "do the task", CollaborativeMessageKind.Assignment, directed: ["cook-a"], task: "t1")).Reason);
        Assert.Equal("assignment",
            CollaborativeRelevanceClassifier.Classify(cooking, Msg("dev-a", "continue please", all: true, task: "t1"),
                [new CollaborativeAssignmentRecord("t1", "cook-a", "user", "do the task", CollaborativeAssignmentState.Assigned, 1)]).Reason);
        Assert.False(CollaborativeRelevanceClassifier.Classify(finance, Msg("dev-a", "what is this about?", all: true)).Relevant);
    }

    [Fact]
    public async Task Agent_broadcast_dispatch_is_relevance_gated_beyond_direction()
    {
        var team = new CollaborativeConversation("team-rel",
        [
            CollaborativeParticipant.Create("dev-a", "Dev", "programming", "code reviews and debugging", "mem-dev"),
            CollaborativeParticipant.Create("video-a", "Video", "video", "video editing renders", "mem-video"),
            CollaborativeParticipant.Create("quiet-a", "Quiet", "planning", "planning roadmaps", "mem-quiet"),
        ]);
        var roundTwoSeen = new List<string>();
        await team.RunTurnAsync("start", (request, _) =>
        {
            if (request.Round == 2) roundTwoSeen.Add(request.ParticipantId);
            return Task.FromResult<CollaborativeReply?>(request.ParticipantId switch
            {
                "dev-a" => new CollaborativeReply("anyone able to render the video edit?", DirectedToAllAgents: true),
                "video-a" => new CollaborativeReply("rendering now"),
                _ => new CollaborativeReply("planning thoughts"),
            });
        }, directedParticipantIds: ["dev-a"], directedToAllAgents: false);

        // Round 2 is the agent @all broadcast: only the topical match (video) is dispatched;
        // the planning participant is gated out before any executor call.
        Assert.Equal(["video-a"], roundTwoSeen);
    }

    [Fact]
    public async Task Tool_permissions_intersect_instead_of_widening()
    {
        var team = Team();
        // Build a run request through a turn and inspect the effective grant seen by the executor.
        IReadOnlySet<string>? seenByDev = null;
        await team.RunTurnAsync("go", (request, _) =>
        {
            if (request.ParticipantId == "dev-a") seenByDev = request.EffectiveToolPermissions;
            return Task.FromResult<CollaborativeReply?>(null);
        }, conversationToolGrant: new HashSet<string> { "run-code" }, directedParticipantIds: ["dev-a"], directedToAllAgents: false);
        Assert.NotNull(seenByDev);
        Assert.Equal(["run-code"], seenByDev!.OrderBy(x => x).ToArray()); // edit-files NOT widened in
    }
}

public sealed class InferenceSpeedOptimisationTests
{
    private static readonly ModelIdentity Model = new("local-engine", "Qwen4-35B-A3B", "rev-1");

    private static SpeedOptimisationCandidate Candidate(string id, double tps, bool speculative = false,
        bool exact = true, long context = 32768, string quant = "NVFP4", bool quality = true,
        bool errorFree = true, int slots = 2, int observations = 3)
        => new(id, InferenceEngine.Basalt, slots, speculative, exact, Model, "fp-1", "hw-1",
            "basalt/0.7.2/test", context, quant, tps, observations, quality, errorFree);

    [Fact]
    public void Fastest_validated_stable_candidate_is_selected_with_baseline_rollback()
    {
        var baseline = Candidate("base", 40);
        var result = InferenceSpeedOptimiser.Select(baseline,
            [Candidate("fast-exact-spec", 65, speculative: true, exact: true), Candidate("slower", 30)], admittedSlotCap: 4);
        Assert.True(result.Changed);
        Assert.Equal("fast-exact-spec", result.Selected.ConfigurationId);
        Assert.Equal("base", result.Baseline.ConfigurationId); // baseline retained as rollback
    }

    [Fact]
    public void Unverified_speculation_and_quality_regressions_are_rejected()
    {
        var baseline = Candidate("base", 40);
        var result = InferenceSpeedOptimiser.Select(baseline,
            [
                Candidate("draft-unverified", 200, speculative: true, exact: false),
                Candidate("quality-drop", 180, quality: false),
                Candidate("context-cut", 170, context: 16384),
                Candidate("quant-drop", 160, quant: "Q2"),
                Candidate("too-many-slots", 150, slots: 8),
            ], admittedSlotCap: 4);
        Assert.False(result.Changed);
        Assert.Equal(baseline, result.Selected);
        Assert.Equal(5, result.RejectedConfigurationIds.Count);
    }

    [Fact]
    public void Candidate_not_beating_baseline_worst_rate_keeps_baseline()
    {
        var baseline = Candidate("base", 40);
        var result = InferenceSpeedOptimiser.Select(baseline, [Candidate("marginal", 39)], admittedSlotCap: 4);
        Assert.False(result.Changed);
        Assert.Equal("base", result.Selected.ConfigurationId);
    }
}
