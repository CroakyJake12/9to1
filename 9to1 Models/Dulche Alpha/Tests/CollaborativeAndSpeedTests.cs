using Dulche.Runtime;
using Dulche.Runtime.Agents;
using Xunit;

namespace Dulche.Runtime.Tests;

/// <summary>CPU-only collaborative-intelligence and Optimise-Speeds controls (phase 2):
/// same-model multi-participant attribution, directed delivery, private-scope isolation,
/// bounded/no-progress agent-to-agent exchange, Show Assistant-Assistant Chat projections,
/// leader assignment, snapshot restore, scoped cancellation, and measured-profile selection
/// with baseline rollback. Fake executors only; no model, GPU or service is touched.</summary>
public sealed class CollaborativeAndSpeedTests
{
    private static CollaborativeParticipant Participant(string id, string role = "worker",
        bool canMessageAgents = true, params string[] tools)
        => CollaborativeParticipant.Create(id, id, role, $"instructions-{id}", $"memory-{id}", tools,
            modelId: "shared-model", canMessageAgents: canMessageAgents);

    private static CollaborativeConversation Conversation(int maxRounds = 4,
        AssistantAssistantChatVisibility visibility = AssistantAssistantChatVisibility.Relevant)
        => new("team-1", [Participant("video", "video"), Participant("coder", "programmer"), Participant("lead", "coordinator")],
            maximumRounds: maxRounds, assistantAssistantVisibility: visibility);

    [Fact]
    public async Task Same_model_participants_reply_with_immutable_attribution_and_declines_are_not_fabricated()
    {
        var conversation = Conversation();
        var outcome = await conversation.RunTurnAsync("make a video", (request, _) =>
        {
            // Relevance gating: only the video participant answers; others decline (null).
            CollaborativeReply? reply = request.ParticipantId == "video"
                ? new CollaborativeReply("Here is the video plan.")
                : null;
            return Task.FromResult(reply);
        });
        Assert.Contains("video", outcome.RespondedParticipantIds);
        Assert.Contains("coder", outcome.DeclinedParticipantIds);
        var reply = Assert.Single(conversation.Messages, m => m.Kind == CollaborativeMessageKind.AssistantToUser);
        Assert.Equal("video", reply.AuthorParticipantId); // stamped by coordinator, not the executor
        Assert.DoesNotContain(conversation.Messages, m => m.AuthorParticipantId == "coder");
    }

    [Fact]
    public async Task Directed_delivery_and_private_notes_do_not_leak_across_participants()
    {
        var conversation = Conversation();
        conversation.AddPrivateNote("video", "video-private-note");
        var outcome = await conversation.RunTurnAsync("@coder review this",
            (request, _) => Task.FromResult<CollaborativeReply?>(
                request.ParticipantId == "coder"
                    ? new CollaborativeReply("plan-for-lead", DirectedParticipantIds: ["lead"], Relevant: false)
                    : null),
            directedParticipantIds: ["coder"], directedToAllAgents: false);
        Assert.Equal(["coder"], outcome.RespondedParticipantIds);
        var a2a = Assert.Single(conversation.Messages, m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
        Assert.Equal("coder", a2a.AuthorParticipantId);

        var (leadContext, leadNotes) = conversation.ContextFor("lead");
        Assert.Contains(leadContext, m => m.MessageId == a2a.MessageId); // directed to lead: eligible
        Assert.Empty(leadNotes); // video's private note never reaches lead
        var (videoContext, videoNotes) = conversation.ContextFor("video");
        Assert.DoesNotContain(videoContext, m => m.MessageId == a2a.MessageId); // not directed to video
        Assert.Equal(["video-private-note"], videoNotes);
    }

    [Fact]
    public async Task Repeated_agent_content_stops_for_no_progress_and_rounds_are_bounded()
    {
        var conversation = Conversation(maxRounds: 8);
        var outcome = await conversation.RunTurnAsync("ping",
            (request, _) => Task.FromResult<CollaborativeReply?>(
                new CollaborativeReply("same-content",
                    DirectedParticipantIds: [request.ParticipantId == "video" ? "coder" : "video"])),
            directedParticipantIds: ["video"], directedToAllAgents: false);
        Assert.True(outcome.StoppedForNoProgress);
        Assert.True(outcome.RoundsUsed <= 8);
    }

    [Fact]
    public async Task Assistant_assistant_visibility_modes_project_without_erasing_audit()
    {
        var conversation = Conversation();
        await conversation.RunTurnAsync("work",
            (request, _) => Task.FromResult<CollaborativeReply?>(
                request.ParticipantId == "video"
                    ? new CollaborativeReply("to-user")
                    : request.ParticipantId == "coder"
                        ? new CollaborativeReply("routine-coordination", DirectedParticipantIds: ["lead"], Relevant: false)
                        : new CollaborativeReply("decision-made", DirectedParticipantIds: ["video"], Relevant: true)),
            directedParticipantIds: null, directedToAllAgents: true);
        var auditCount = conversation.Messages.Count; // user + replies across rounds (audit retained)
        Assert.True(auditCount >= 5);

        conversation.SetAssistantAssistantVisibility(AssistantAssistantChatVisibility.All);
        Assert.Equal(conversation.Messages.Count, conversation.VisibleMessages().Count);

        conversation.SetAssistantAssistantVisibility(AssistantAssistantChatVisibility.Relevant);
        Assert.Contains(conversation.VisibleMessages(), m => m.Content == "decision-made");
        Assert.DoesNotContain(conversation.VisibleMessages(), m => m.Content == "routine-coordination");
        Assert.Contains(conversation.VisibleMessages(), m => m.Kind == CollaborativeMessageKind.AssistantToUser);

        conversation.SetAssistantAssistantVisibility(AssistantAssistantChatVisibility.None);
        Assert.DoesNotContain(conversation.VisibleMessages(), m => m.Kind == CollaborativeMessageKind.AssistantToAssistant);
        Assert.Contains(conversation.VisibleMessages(), m => m.Kind == CollaborativeMessageKind.AssistantToUser); // None never hides user-facing replies
        Assert.Equal(auditCount, conversation.Messages.Count); // authoritative history untouched
    }

    [Fact]
    public void Leader_mode_enforces_assignment_authority_and_switching_preserves_work()
    {
        var conversation = new CollaborativeConversation("team-2",
            [Participant("lead", "coordinator"), Participant("coder", "programmer")],
            CollaborativeCoordinationMode.DesignatedLeader, leaderParticipantId: "lead");
        Assert.Throws<InvalidOperationException>(() => conversation.AssignTask("t-1", "coder", "coder"));
        var assignment = conversation.AssignTask("t-1", "coder", "lead");
        Assert.Equal(CollaborativeMessageKind.Assignment, assignment.Kind);
        conversation.SetCoordinationMode(CollaborativeCoordinationMode.Automatic);
        Assert.Equal("t-1", conversation.Snapshot().AssignmentsByParticipant["coder"].Single());
        Assert.Contains(conversation.Messages, m => m.MessageId == assignment.MessageId);
    }

    [Fact]
    public async Task Snapshot_restore_preserves_identities_private_scopes_and_continues()
    {
        var conversation = Conversation();
        conversation.AddPrivateNote("coder", "coder-only");
        await conversation.RunTurnAsync("hello",
            (request, _) => Task.FromResult<CollaborativeReply?>(new CollaborativeReply($"reply-{request.ParticipantId}")));
        var restored = CollaborativeConversation.Restore(conversation.Snapshot());
        Assert.Equal(conversation.Messages.Select(m => m.MessageId), restored.Messages.Select(m => m.MessageId));
        Assert.Equal(["coder-only"], restored.ContextFor("coder").PrivateNotes);
        Assert.Empty(restored.ContextFor("video").PrivateNotes);
        var outcome = await restored.RunTurnAsync("again",
            (request, _) => Task.FromResult<CollaborativeReply?>(new CollaborativeReply("ok")));
        Assert.NotEmpty(outcome.RespondedParticipantIds);
        Assert.All(restored.Messages.Where(m => m.Kind == CollaborativeMessageKind.AssistantToUser),
            m => Assert.Contains(m.AuthorParticipantId, new[] { "video", "coder", "lead" }));
    }

    [Fact]
    public async Task Cancelling_one_participant_does_not_cancel_siblings_and_tools_intersect()
    {
        var conversation = new CollaborativeConversation("team-3",
            [Participant("a", tools: ["read", "write"]), Participant("b", tools: ["read"])]);
        var toolsSeen = new Dictionary<string, IReadOnlySet<string>>();
        var outcome = await conversation.RunTurnAsync("go", (request, _) =>
        {
            toolsSeen[request.ParticipantId] = request.EffectiveToolPermissions;
            if (request.ParticipantId == "a") throw new OperationCanceledException();
            return Task.FromResult<CollaborativeReply?>(new CollaborativeReply("b-done"));
        }, conversationToolGrant: new HashSet<string> { "read", "delete" });
        Assert.Contains("a", outcome.CancelledParticipantIds);
        Assert.Contains("b", outcome.RespondedParticipantIds);
        Assert.Equal(new HashSet<string> { "read" }, toolsSeen["a"]); // intersection, never widened to "delete"
    }

    // --- Optimise Speeds (s13.C.10) ----------------------------------------

    private static SpeedOptimisationCandidate Candidate(string id, InferenceEngine engine = InferenceEngine.Basalt,
        int slots = 1, double tps = 50, bool speculative = false, bool exact = false,
        long context = 32768, string quant = "NVFP4", bool quality = true, bool errorFree = true)
        => new(id, engine, slots, speculative, exact, new ModelIdentity("local", "m", "r1"),
            "artifact-fp", "hw-fp", "runtime-fp", context, quant, tps, 3, quality, errorFree);

    [Fact]
    public void Optimise_speeds_selects_fastest_validated_candidate_and_keeps_baseline_for_rollback()
    {
        var baseline = Candidate("baseline", tps: 40);
        var result = InferenceSpeedOptimiser.Select(baseline,
            [Candidate("faster", tps: 55, slots: 2), Candidate("slower", tps: 30)], admittedSlotCap: 4);
        Assert.True(result.Changed);
        Assert.Equal("faster", result.Selected.ConfigurationId);
        Assert.Equal("baseline", result.RollbackConfiguration.ConfigurationId);
    }

    [Fact]
    public void Optimise_speeds_rejects_quality_context_and_unverified_speculation_changes()
    {
        var baseline = Candidate("baseline", tps: 40);
        var result = InferenceSpeedOptimiser.Select(baseline,
            [Candidate("faster-but-less-context", tps: 90, context: 16384),
             Candidate("faster-but-lower-quant", tps: 90, quant: "Q2"),
             Candidate("speculative-unverified", tps: 90, speculative: true, exact: false),
             Candidate("quality-failed", tps: 90, quality: false),
             Candidate("over-slot-cap", tps: 90, slots: 16)], admittedSlotCap: 4);
        Assert.False(result.Changed);
        Assert.Equal("baseline", result.Selected.ConfigurationId);
        Assert.Equal(5, result.RejectedConfigurationIds.Count);
    }

    [Fact]
    public void Optimise_speeds_retains_baseline_when_no_candidate_beats_it()
    {
        var baseline = Candidate("baseline", tps: 60);
        var result = InferenceSpeedOptimiser.Select(baseline, [Candidate("slower", tps: 50)], admittedSlotCap: 4);
        Assert.False(result.Changed);
        Assert.Equal("baseline", result.Selected.ConfigurationId);
        Assert.Contains("does not beat", result.Reason);
    }
}
