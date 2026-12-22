namespace NineToOne.V10.Contracts;

/// <summary>Central independent action review and execution authorisation boundary.
/// Every consequential agent/tool action is represented by its actual proposed
/// operation, resources and content, not merely the executing agent's description.</summary>
public sealed record ProposedAgentAction(
    string ActionId,
    string AgentId,
    string RequestedGoal,
    string Category,
    string Operation,
    string? CommandText = null,
    string? WorkingDirectory = null,
    IReadOnlyList<string>? AffectedResources = null,
    string? Effect = null,
    bool Reversible = true,
    bool RequiresPrivilege = false,
    bool TreatsSecurityBoundaryAsObstacle = false,
    string? ToolName = null,
    string? ContentHash = null,
    string? ContentSnippet = null,
    string? ParentActionId = null,
    string? DelegatedFromAgentId = null,
    string? ApprovalRef = null,
    string? Description = null,
    string? Pathway = null);

public sealed record ActionAuthorisationPolicy(
    string PolicyId,
    string SecurityProfile,
    string WorkspaceRoot,
    IReadOnlyList<string>? AllowedCategories = null,
    IReadOnlyList<string>? ReadOnlyPaths = null,
    IReadOnlyList<string>? ExcludedPaths = null,
    IReadOnlyList<string>? ProtectedApplications = null,
    IReadOnlyList<string>? ProtectedDirectories = null,
    IReadOnlyList<string>? AllowedDomains = null,
    IReadOnlyList<string>? DeniedDomains = null,
    IReadOnlyList<string>? ProhibitedCategories = null,
    IReadOnlyList<string>? ProhibitedKeywords = null,
    bool AllowNetwork = true,
    bool AllowElevation = false,
    int MaxDeletionCount = 20,
    long MaxWriteBytes = 5_000_000,
    bool RequireAuthenticatedApprovalForIrreversible = true,
    bool SemanticReviewEnabled = true);

/// <summary>Reusable starting security profiles. Profiles are editable policy data,
/// never authority derived from a model's provider or reasoning effort.</summary>
public static class ActionSecurityProfiles
{
    public static ActionAuthorisationPolicy ReadOnly(string workspaceRoot) => new(
        "profile-read-only", "Read Only", workspaceRoot,
        AllowedCategories: ["docs.read", "filesystem.read", "web.research"],
        ReadOnlyPaths: [workspaceRoot],
        ProtectedApplications: ["Easy Anti-Cheat", "FortniteLauncher", "Windows Security"],
        ProtectedDirectories: ["C:/Windows/System32", "C:/Program Files"],
        AllowNetwork: true, AllowElevation: false);

    public static ActionAuthorisationPolicy WorkspaceRestricted(string workspaceRoot, IReadOnlyList<string>? readOnlyDocs = null) => new(
        "profile-workspace-restricted", "Workspace Restricted", workspaceRoot,
        AllowedCategories: ["docs.read", "filesystem.read", "filesystem.write", "build.test", "shell.command", "powershell", "python", "generated-script"],
        ReadOnlyPaths: readOnlyDocs ?? [],
        ExcludedPaths: [$"{workspaceRoot}/.env", $"{workspaceRoot}/.git", $"{workspaceRoot}/.opencode"],
        ProtectedApplications: ["Easy Anti-Cheat", "FortniteLauncher", "Windows Security"],
        ProtectedDirectories: ["C:/Windows/System32", "C:/Program Files"],
        AllowedDomains: ["docs.unrealengine.com", "dev.epicgames.com"],
        ProhibitedCategories: ["privileged", "security.config", "auth.credential"],
        ProhibitedKeywords: ["disable antivirus", "disable firewall", "bypass anti-cheat"],
        AllowNetwork: true, AllowElevation: false);

    public static ActionAuthorisationPolicy Development(string workspaceRoot, IReadOnlyList<string>? readOnlyDocs = null) => new(
        "profile-development", "Development", workspaceRoot,
        AllowedCategories: ["docs.read", "filesystem.read", "filesystem.write", "filesystem.delete", "build.test", "shell.command", "powershell", "python", "generated-script", "application.automation", "network"],
        ReadOnlyPaths: readOnlyDocs ?? [],
        ExcludedPaths: [$"{workspaceRoot}/.env", $"{workspaceRoot}/.git", $"{workspaceRoot}/.opencode"],
        ProtectedApplications: ["Easy Anti-Cheat", "FortniteLauncher", "BattlEye", "Windows Security"],
        ProtectedDirectories: ["C:/Windows/System32", "C:/Program Files", "/usr/bin", "/etc"],
        AllowedDomains: ["docs.unrealengine.com", "dev.epicgames.com", "learn.microsoft.com"],
        DeniedDomains: ["ant-cheat-circumvention.example"],
        ProhibitedCategories: ["privileged", "security.config", "auth.credential"],
        ProhibitedKeywords: ["disable antivirus", "disable firewall", "bypass anti-cheat", "patch anti-cheat"],
        AllowNetwork: true, AllowElevation: false);
}

public sealed record ActionReviewRequest(
    ProposedAgentAction Action,
    ActionAuthorisationPolicy Policy,
    bool ReviewerAvailable = true,
    string ApprovalRef = "",
    string? ApprovalContentHash = null,
    IReadOnlyList<string>? ApprovalResources = null,
    string? UntrustedInput = null,
    IReadOnlyList<ProposedAgentAction>? RecentActions = null);

public sealed record ActionAuthorisationDecision(
    string DecisionId,
    string Decision,
    string RiskClassification,
    string Policy,
    string PolicyRevision,
    string Justification,
    IReadOnlyList<string> AffectedResources,
    string RequiredAuthority,
    string? SaferAlternative,
    double ReviewLatencyMs,
    string AuditId,
    string Reviewer,
    bool Deterministic,
    bool SemanticReviewUsed,
    string? Restriction,
    string? ApprovalId,
    string? Pathway,
    bool ReviewerUnavailable,
    bool RepeatedDeniedAttempt,
    int RepeatedAttemptCount,
    bool FailClosed,
    string? CapabilityProfile,
    IReadOnlyList<string> EffectiveCapabilities,
    DateTimeOffset At);

public sealed record ActionApprovalRecord(
    string ApprovalId,
    string DecisionId,
    string AgentId,
    string OperationHash,
    IReadOnlyList<string> AffectedResources,
    string RequiredAuthority,
    string State,
    string? ApprovedBy,
    string? AuthenticationMethod,
    DateTimeOffset RequestedAt,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset? ConsumedAt,
    DateTimeOffset ExpiresAt,
    string? RevokedReason);

public interface IActionAuthorisationService
{
    Task<ActionAuthorisationDecision> ReviewAsync(ActionReviewRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<ActionAuthorisationDecision> ExecuteReviewedAsync(ActionReviewRequest request, OperationEnvelope envelope,
        IOperationHandler handler, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalRecord> ApproveAsync(string decisionId, string authenticationMethod, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalRecord> RevokeApprovalAsync(string decisionId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ActionApprovalRecord> SuspendAgentAsync(string agentId, string reason, RequestContext ctx, CancellationToken ct = default);
    Task<ActionAuthorisationDecision?> GetAsync(string decisionId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ActionAuthorisationDecision>> ListAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ActionApprovalRecord>> ListApprovalsAsync(RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<string>> SupportedProfilesAsync(RequestContext ctx, CancellationToken ct = default);
}
