namespace Haven.Application;

/// <summary>
/// Exact target context handed to an Agent proposal source when the user asks
/// for a proposed Data cell edit (Specification s5.B.d.iv). The proposal is a
/// draft only: it becomes a <see cref="DataMutationReview"/> and still needs
/// the separate per-action approval before anything executes.
/// </summary>
public sealed record DataAgentProposalRequest(
    string Instruction,
    Guid WorkbookId,
    string WorkbookTitle,
    Guid SheetId,
    string SheetName,
    int Row,
    int Column,
    string Address,
    string CurrentValue,
    string CurrentFormula);

/// <summary>Result of one Agent proposal attempt. <see cref="Supported"/> is
/// false when no model/provider is available in this host; <see cref="Message"/>
/// always explains which model produced the proposal or why none did.</summary>
public sealed record DataAgentProposalResult(bool Supported, string? ProposedText, string Message);

/// <summary>Producer port for Agent-proposed Data edits. Implementations must
/// go through the canonical Dulche/model-provider stack (AGENTS.md Dulche
/// rules); Data owns review and execution, never inference.</summary>
public interface IDataAgentProposalSource
{
    Task<DataAgentProposalResult> ProposeAsync(DataAgentProposalRequest request, CancellationToken cancellationToken = default);
}
