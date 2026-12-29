using Haven.Core;

namespace Haven.Application;

/// <summary>One typed proposal after approval by the current conversation owner.
/// This is issued by the application, never deserialized from model content.</summary>
public sealed class ChatAssignment
{
    internal ChatAssignment(ChatCoordinationSnapshot scope, Guid inputId, Guid approvalId, string callId,
        ProviderModelDescriptor caller, string denId, string leaderId, long leaderRevision,
        string workerId, long workerRevision, string workerModel)
    {
        if (scope.IsSingleModel || scope.Roster is not { CoordinationMode: CollaborativeCoordinationMode.DesignatedLeader } roster ||
            roster.LeaderParticipantId != leaderId || workerId == leaderId || !roster.ParticipantIds.Contains(workerId, StringComparer.Ordinal) ||
            inputId == Guid.Empty || approvalId == Guid.Empty || string.IsNullOrWhiteSpace(callId) ||
            callId.Length > 512 || callId.Any(char.IsControl) || string.IsNullOrWhiteSpace(denId) ||
            leaderRevision <= 0 || workerRevision <= 0 || string.IsNullOrWhiteSpace(workerModel))
            throw new InvalidOperationException("The assignment does not match the active lead, worker and approval.");
        Scope = scope;
        InputId = inputId;
        ApprovalId = approvalId;
        CallId = callId;
        LeaderModel = caller.Key;
        DenId = denId;
        LeaderId = leaderId;
        LeaderRevision = leaderRevision;
        WorkerId = workerId;
        WorkerRevision = workerRevision;
        WorkerModel = workerModel;
    }

    public string TaskId { get; } = Guid.NewGuid().ToString("D");
    public ChatCoordinationSnapshot Scope { get; }
    public Guid InputId { get; }
    public Guid ApprovalId { get; }
    public string CallId { get; }
    public string LeaderModel { get; }
    public string DenId { get; }
    public string LeaderId { get; }
    public long LeaderRevision { get; }
    public string WorkerId { get; }
    public long WorkerRevision { get; }
    public string WorkerModel { get; }
}

/// <summary>Only a live admitted branch can record work. An old Running row is
/// unresolved evidence and never authorizes a restarted process to invoke a worker.</summary>
public interface IChatAssignmentJournal
{
    Task StartAssignmentAsync(ChatAssignment assignment, ChatMessage instruction, CancellationToken token);
    Task SettleAssignmentAsync(ChatAssignment assignment, CollaborativeAssignmentState state, ChatMessage? evidence, CancellationToken token);
}

public sealed record ChatAssignmentObservation(string TaskId, string LeaderId, string WorkerId,
    Guid InstructionId, Guid? EvidenceId, CollaborativeAssignmentState State, DateTimeOffset UpdatedAt);
