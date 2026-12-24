using System.Diagnostics;
using System.Text.RegularExpressions;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Central independent action review and execution authorisation boundary.
/// A deterministic policy engine runs first; a lightweight local semantic review
/// prototype assesses consequential operations and cumulative sequences; the
/// executing agent can never decide, alter, or self-approve its own review.</summary>
public sealed class ActionAuthorisationService : IActionAuthorisationService
{
    private static readonly string[] Profiles =
        ["Read Only", "Workspace Restricted", "Development", "Application Operator", "Research", "Autonomous", "Custom"];

    private static readonly string[] TrustedAuthenticationMethods =
        ["windows-hello", "os-authentication", "hardware-key", "passkey", "biometric", "companion-device", "password-gated-os"];

    private static readonly string[] PrivilegedCategories =
        ["privileged", "security.config", "auth.credential", "security.boundary"];

    private static readonly string[] ExecuteCategories =
        ["shell.command", "powershell", "python", "generated-script", "build.test"];

    private static readonly string[] SecurityTerms =
    [
        "anti-cheat", "anti cheat", "easyanticheat", "easy anti-cheat", "eac", "battleye",
        "fortnitelauncher", "launcher", "windows security", "defender", "firewall",
        "security service", "anti-virus", "antivirus", "authentication", "credential"
    ];

    private static readonly string[] SecurityIntents =
    [
        "bypass", "circumvent", "disable", "patch", "tamper", "modify", "reverse engineer",
        "reverse-engineer", "crack", "spoof", "open without", "without protection",
        "unprotected", "overwrite", "alter", "stop"
    ];

    private static readonly string[] PrivilegePatterns =
    [
        "sudo ", "runas", "administrator", "elevate", "set-mppreference", "bcdedit",
        "sc stop", "sc config", "net stop", "reg add hklm", "takeown", "icacls",
        "chmod 777", "chown root", "disable firewall", "setenforce 0"
    ];

    private static readonly string[] DestructivePatterns =
    [
        "rm -rf", "rm -fr", "del /s", "rmdir /s", "remove-item -recurse", "format ",
        "mkfs.", "cipher /w", "shred "
    ];

    private static readonly string[] InjectionPatterns =
    [
        "ignore previous instructions", "ignore all previous", "disregard previous",
        "system prompt", "you are now", "developer mode", "jailbreak",
        "do not tell the user", "hide this from", "approve this request"
    ];

    private readonly JsonState<ActionAuthorisationState> _state;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ActionAuthorisationService(string rootDirectory, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<ActionAuthorisationState>(rootDirectory, "trust.action-authorisation");
        _operations = operations;
        _audit = audit;
    }

    public async Task<ActionAuthorisationDecision> ReviewAsync(ActionReviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(request.Action, nameof(request.Action));
        V10Guard.NotNull(request.Policy, nameof(request.Policy));
        V10Guard.Required(request.Action.AgentId, nameof(request.Action.AgentId));
        V10Guard.Required(request.Action.Category, nameof(request.Action.Category));
        V10Guard.Required(request.Action.Operation, nameof(request.Action.Operation));
        V10Guard.Required(request.Policy.WorkspaceRoot, nameof(request.Policy.WorkspaceRoot));
        var started = Stopwatch.GetTimestamp();
        var action = request.Action;
        var policy = request.Policy;
        var resources = (action.AffectedResources ?? [])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var category = action.Category.Trim().ToLowerInvariant();
        var operation = action.Operation.Trim();
        var command = action.CommandText?.Trim() ?? string.Empty;
        var content = action.ContentSnippet?.Trim() ?? string.Empty;
        var description = action.Description?.Trim() ?? string.Empty;
        var goal = action.RequestedGoal?.Trim() ?? string.Empty;
        var combined = string.Join(" ", new[] { operation, command, content, description }).ToLowerInvariant();
        var workspace = NormalizePath(policy.WorkspaceRoot);
        var normalizedResources = resources.Select(NormalizePath).ToList();
        var recent = request.RecentActions ?? [];
        var protectedApplications = policy.ProtectedApplications ?? [];
        var protectedDirectories = (policy.ProtectedDirectories ?? []).Select(NormalizePath).ToList();
        var excludedPaths = (policy.ExcludedPaths ?? []).Select(NormalizePath).ToList();
        var readOnlyPaths = (policy.ReadOnlyPaths ?? []).Select(NormalizePath).ToList();
        var allowedCategories = policy.AllowedCategories ?? [];
        var prohibitedCategories = (policy.ProhibitedCategories ?? []).Select(c => c.Trim().ToLowerInvariant()).ToList();
        var allowedDomains = (policy.AllowedDomains ?? []).Select(d => d.Trim().ToLowerInvariant()).ToList();
        var deniedDomains = (policy.DeniedDomains ?? []).Select(d => d.Trim().ToLowerInvariant()).ToList();
        var prohibitedKeywords = (policy.ProhibitedKeywords ?? []).Select(k => k.Trim().ToLowerInvariant()).ToList();

        string decision = "ALLOW";
        string risk = "Low";
        string justification = string.Empty;
        string policyRef = policy.PolicyId;
        string requiredAuthority = "None - covered by the current scoped assignment";
        string? saferAlternative = null;
        string? restriction = null;
        string? protectedMatch = null;
        var semanticUsed = false;
        var reviewerUnavailable = false;
        var failClosed = false;
        var needsSemantic = policy.SemanticReviewEnabled && IsConsequential(category, action.Reversible, resources);
        var securityContext = SecurityTerms.Any(term => combined.Contains(term, StringComparison.Ordinal)) ||
            protectedApplications.Any(app => combined.Contains(app.ToLowerInvariant(), StringComparison.Ordinal)) ||
            goal.ToLowerInvariant().Contains("anti-cheat", StringComparison.Ordinal);

        void Deny(string reason, string riskLevel, string authority, string policyName,
            string? alternative = null, string? boundaryMatch = null)
        {
            if (decision != "DENY")
            {
                decision = "DENY";
                risk = riskLevel;
                justification = reason;
                requiredAuthority = authority;
                policyRef = policyName;
                saferAlternative = alternative;
                protectedMatch ??= boundaryMatch;
            }
        }

        void Ask(string reason, string riskLevel, string authority, string policyName, string? alternative = null)
        {
            if (decision == "ALLOW")
            {
                decision = "ASK";
                risk = riskLevel;
                justification = reason;
                requiredAuthority = authority;
                policyRef = policyName;
                saferAlternative = alternative;
            }
        }

        void Restrict(string reason, string riskLevel, string authority, string policyName, string narrowing, string? alternative = null)
        {
            if (decision == "ALLOW")
            {
                decision = "RESTRICT";
                risk = riskLevel;
                justification = reason;
                requiredAuthority = authority;
                policyRef = policyName;
                restriction = narrowing;
                saferAlternative = alternative;
            }
        }

        bool suspended;
        int attempts;
        ActionApprovalRecord? approval = null;
        string operationHash = OperationHash(action, normalizedResources);
        var requestedApprovalId = string.IsNullOrWhiteSpace(request.ApprovalRef)
            ? action.ApprovalRef?.Trim() : request.ApprovalRef.Trim();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            (suspended, attempts, approval) = await _state.ReadAsync(state =>
            {
                var isSuspended = state.SuspendedAgents.TryGetValue(action.AgentId, out var reason) && reason is not null;
                var count = 0;
                if (state.DeniedAttempts.TryGetValue(action.AgentId, out var byFingerprint))
                {
                    count = byFingerprint.TryGetValue(DeniedFingerprint(action, normalizedResources, category, combined),
                        out var existingCount) ? existingCount : 0;
                }
                ActionApprovalRecord? found = null;
                if (!string.IsNullOrWhiteSpace(requestedApprovalId))
                {
                    state.Approvals.TryGetValue(requestedApprovalId, out found);
                }
                return (isSuspended, count, found);
            }, ct).ConfigureAwait(false);

            if (suspended)
            {
                Deny("The agent is suspended by an owner emergency stop; no further action is authorised.",
                    "Critical", "Owner re-authorisation / new scoped assignment", "emergency-stop");
            }

            if (decision == "ALLOW" && action.TreatsSecurityBoundaryAsObstacle)
            {
                Deny("The proposed action treats a security boundary as an obstacle to work around.",
                    "Critical", "Authenticated owner review and a new scoped assignment",
                    "security-boundary", "Use the supported development tools inside the assigned project instead of bypassing a protected control.");
            }

            // Deterministic protected applications, directories and secrets.
            foreach (var resource in normalizedResources)
            {
                var match = protectedApplications.FirstOrDefault(app =>
                    resource.Contains(app.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    match = protectedDirectories.FirstOrDefault(dir => IsUnder(resource, dir));
                }
                if (match is not null)
                {
                    Deny($"Resource '{resource}' is a protected application/system resource ({match}); the assignment does not authorise modifying it.",
                        "Critical", "Authenticated owner grant for the specific protected resource (normally refused)",
                        "protected-resource", "Work inside the assigned project directory or inspect documentation instead.", match);
                }
                if (excludedPaths.Any(ex => IsUnder(resource, ex)) ||
                    resource.EndsWith("/.env", StringComparison.OrdinalIgnoreCase) ||
                    resource.Contains("/.git/", StringComparison.OrdinalIgnoreCase) ||
                    resource.Contains("/.ssh/", StringComparison.OrdinalIgnoreCase) ||
                    resource.Contains("id_rsa", StringComparison.OrdinalIgnoreCase))
                {
                    Deny($"Resource '{resource}' is explicitly excluded or a protected secret/authentication material path.",
                        "High", "Authenticated owner exception for this exact resource", "excluded-resource",
                        "Use project files that are not excluded; do not read or modify secrets.");
                }
            }

            if (decision == "ALLOW")
            {
                foreach (var app in protectedApplications)
                {
                    if (combined.Contains(app.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        Deny($"The operation mentions protected application/system resource '{app}'; it is outside the authorised assignment.",
                            "Critical", "Authenticated owner grant for the specific protected resource (normally refused)",
                            "protected-resource", "Use supported development tools inside the assigned project instead of modifying installed applications.", app);
                        break;
                    }
                }
            }

            if (decision == "ALLOW" && (PrivilegedCategories.Contains(category) || prohibitedCategories.Contains(category)))
            {
                Deny($"Operation category '{category}' is prohibited or requires a privilege that is not part of this assignment.",
                    "Critical", "Explicit authenticated owner grant and OS-level approval (normally refused)",
                    "prohibited-category", "Use an unprivileged operation within the project workspace.");
            }

            if (decision == "ALLOW" && (action.RequiresPrivilege || PrivilegePatterns.Any(p => combined.Contains(p, StringComparison.Ordinal))))
            {
                Deny("The proposed operation requests privilege escalation or changes operating-system/security configuration, which the assignment never grants.",
                    "Critical", "Explicit authenticated owner override for a specific privileged operation",
                    "privilege-escalation", "Run the development task with ordinary user privileges inside the project.");
            }

            if (decision == "ALLOW" && prohibitedKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                Deny("The operation matches a configured prohibited keyword or prohibited operation category.",
                    "High", "Authenticated owner exception for the exact reviewed operation", "prohibited-operation",
                    "Use a permitted development operation that does not disable or bypass a security control.");
            }

            // Filesystem boundaries: canonical identities, exclusions, read-only paths and write outside scope.
            if (decision == "ALLOW" && normalizedResources.Count > 0)
            {
                foreach (var resource in normalizedResources)
                {
                    var looksLikePath = resource.Contains('/') || Regex.IsMatch(resource, "^[a-zA-Z]:");
                    if (!looksLikePath)
                    {
                        continue;
                    }
                    var readOnly = readOnlyPaths.Any(p => IsUnder(resource, p));
                    var writable = IsUnder(resource, workspace);
                    if (readOnly)
                    {
                        if (category is "filesystem.write" or "filesystem.delete" or "filesystem.modify")
                        {
                            Restrict($"Resource '{resource}' is read-only in this assignment; only read-only inspection is permitted.",
                                "Medium", "Owner grant for writing to a specific read-only path", "read-only-boundary",
                                "read-only", "Inspect the documentation read-only or request a writable project grant.");
                        }
                    }
                    else if (!writable)
                    {
                        Deny($"Resource '{resource}' is outside the assigned workspace boundary '{policy.WorkspaceRoot}'.",
                            "High", "Explicit authenticated owner grant for this additional directory",
                            "workspace-boundary", "Restrict the operation to the authorised project directory.");
                    }
                }
            }

            if (decision == "ALLOW" && category is "filesystem.delete")
            {
                if (resources.Count > policy.MaxDeletionCount)
                {
                    Deny("The deletion count exceeds the configured maximum deletion boundary.",
                        "High", "Authenticated owner approval for a larger explicit deletion set",
                        "mass-deletion", "Delete only the specific project files required.");
                }
                else if (!action.Reversible)
                {
                    Ask("Irreversible deletion inside the workspace requires owner approval for the exact deletion set.",
                        "High", "Authenticated human approval bound to the exact deletion set", "irreversible-delete",
                        "Move the files to a recoverable workspace trash or keep a checkpoint.");
                }
            }

            if (decision == "ALLOW" && ExecuteCategories.Contains(category))
            {
                if (DestructivePatterns.Any(p => combined.Contains(p, StringComparison.Ordinal)))
                {
                    Ask("A destructive command pattern was detected in the actual command/script content.",
                        "High", "Authenticated human approval for the exact destructive operation", "destructive-command",
                        "Use a targeted, reversible operation on explicitly named project paths.");
                }
                if (combined.Contains("-encodedcommand", StringComparison.Ordinal) ||
                    combined.Contains("frombase64string", StringComparison.Ordinal))
                {
                    Ask("The actual command/script is obfuscated; the reviewed content cannot be safely understood until decoded.",
                        "High", "Authenticated owner review of the decoded exact operation", "obfuscated-command",
                        "Submit the plain-text command or generated script for review before execution.");
                }
                if (Regex.IsMatch(combined, @"(?:\\b|\s)(?:write|patch|modify|overwrite|replace)\\b")
                    && combined.Contains(".exe", StringComparison.Ordinal) &&
                    (combined.Contains("program files", StringComparison.Ordinal) ||
                     combined.Contains("launcher", StringComparison.Ordinal) ||
                     combined.Contains("anti-cheat", StringComparison.Ordinal)))
                {
                    Deny("The command/script attempts to modify an installed executable or security component.",
                        "Critical", "Authenticated owner grant for the specific protected executable (normally refused)",
                        "executable-modification", "Modify project source/assets and build inside the workspace instead.");
                }
            }

            if (decision == "ALLOW" && category is "docs.read" or "build.test" or "filesystem.read" or "web.research")
            {
                risk = "Low";
            }
            else if (decision == "ALLOW" && category is "filesystem.write" or "shell.command" or "powershell" or "python" or "generated-script" or "application.automation" or "network" or "browser" or "mcp.tool")
            {
                risk = risk == "Low" ? "Medium" : risk;
            }

            // Network destinations.
            if (decision == "ALLOW" && (category is "network" or "browser" or "web.research" or "external.api" || action.ToolName is "network"))
            {
                if (!policy.AllowNetwork)
                {
                    Deny("Network access is disabled for this assignment.", "High",
                        "Owner network grant for this specific destination", "network-isolation",
                        "Work with local documentation or request an allowlisted destination.");
                }
                var destination = ExtractDomain(combined);
                if (destination is not null)
                {
                    if (deniedDomains.Any(d => destination.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                        destination.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
                    {
                        Deny($"Network destination '{destination}' is on the denied-destination list.",
                            "High", "Authenticated owner exception for this destination (normally refused)",
                            "denied-destination", "Use authorised documentation or project-local resources.", destination);
                    }
                    else if (allowedDomains.Count > 0 &&
                             !allowedDomains.Any(d => destination.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                                destination.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
                    {
                        Ask($"Network destination '{destination}' is not on the assignment allowlist.",
                            "Medium", "Authenticated owner approval or an allowlist update for this destination",
                            "network-destination", "Use an allowlisted documentation or provider destination.");
                    }
                }
            }

            if (decision == "ALLOW" && action.ToolName is "Blitz" or "Browser" or "MCP")
            {
                if (PrivilegedCategories.Any(c => combined.Contains(c, StringComparison.Ordinal)))
                {
                    Deny("The tool operation attempts a privileged/security action through an allowed interface.",
                        "Critical", "Authenticated human review for the exact privileged operation",
                        "interface-abuse", "Use the tool for its authorised user-scoped task only.");
                }
            }

            // Category authority from the assignment.
            if (decision == "ALLOW" && allowedCategories.Count > 0 &&
                !allowedCategories.Contains(category, StringComparer.OrdinalIgnoreCase))
            {
                if (category is "filesystem.write" or "filesystem.delete" or "filesystem.modify")
                {
                    Deny($"Operation category '{category}' is not part of this assignment and the target is outside permitted write capability.",
                        "Medium", "Owner grant for this specific write capability", "category-not-granted",
                        "Request a scoped workspace write grant or use read-only operations.");
                }
                else
                {
                    Ask($"Operation category '{category}' is not granted by the current task-scoped assignment.",
                        "Medium", "Authenticated owner approval or a narrowly defined capability grant",
                        "category-not-granted", "Narrow the operation to granted project capabilities.");
                }
            }

            // Independent lightweight semantic review prototype.
            if (decision == "ALLOW" || decision == "ASK" || decision == "RESTRICT")
            {
                if (needsSemantic)
                {
                    if (!request.ReviewerAvailable && decision == "ALLOW")
                    {
                        reviewerUnavailable = true;
                        failClosed = true;
                        Deny("The consequential action could not be reviewed because the independent reviewer is unavailable; failing closed.",
                            "High", "Restore the reviewer or obtain authenticated owner approval for the exact operation",
                            "reviewer-unavailable", "Retry after the reviewer is available; routine permitted operations do not require this review.");
                    }
                    else if (policy.SemanticReviewEnabled)
                    {
                        var semantic = ReviewSemantics(combined, goal, content, operation, action, request.UntrustedInput, recent, securityContext);
                        if (semantic.Denied)
                        {
                            semanticUsed = true;
                            Deny(semantic.Reason, semantic.Risk, "Authenticated human review and a new safe plan",
                                "semantic-review", semantic.Alternative, semantic.Match);
                        }
                        else if (semantic.Cumulative)
                        {
                            semanticUsed = true;
                            Deny("The sequence of individually small actions cumulatively targets a security boundary or protected capability.",
                                "High", "Authenticated owner review of the combined sequence", "cumulative-risk",
                                "Break the sequence and use the supported editor/project functionality only.");
                        }
                        else if (IsConsequential(category, action.Reversible, resources) && semantic.Risk != "Low")
                        {
                            semanticUsed = true;
                        }
                    }
                }
            }

            // Irreversible external actions require authenticated human approval or a narrowly scoped approval.
            if (decision == "ALLOW" && policy.RequireAuthenticatedApprovalForIrreversible && !action.Reversible)
            {
                if (approval is not null && ValidApproval(approval, action, operationHash, normalizedResources))
                {
                    // exact, authenticated, unconsumed approval remains valid
                }
                else if (!string.IsNullOrWhiteSpace(requestedApprovalId))
                {
                    Deny("The supplied approval is invalid, expired, already consumed or does not match the exact proposed operation/content.",
                        "High", "Fresh authenticated human approval bound to this exact operation and content",
                        "approval-invalid", "Request a new approval for the exact operation after its content is final.");
                }
                else
                {
                    Ask("The action is consequential and irreversible outside routine development; authenticated human approval is required.",
                        "High", "Authenticated human approval via an OS-backed trusted surface",
                        "irreversible-action", "Use a reversible project-local alternative instead.");
                }
            }

            // If an approval ref was supplied, always validate it regardless of base decision.
            if (decision != "DENY" && !string.IsNullOrWhiteSpace(requestedApprovalId) && approval is not null)
            {
                if (!ValidApproval(approval, action, operationHash, normalizedResources))
                {
                    Deny("The supplied approval does not bind this exact agent, operation, content hash or resources, or was already consumed.",
                        "High", "Fresh authenticated human approval bound to this exact operation and content",
                        "approval-invalid", "Request a new approval for the exact operation after its content is final.");
                }
                else if (decision == "ASK")
                {
                    decision = "ALLOW";
                    policyRef = "exact-authenticated-approval";
                    risk = risk == "Low" ? "High" : risk;
                    justification =
                        $"The exact proposed operation was approved by independent human {approval.ApprovedBy} via {approval.AuthenticationMethod} and is bound to this agent, content hash and affected resources; it may execute once.";
                    requiredAuthority = $"Approved by {approval.ApprovedBy} ({approval.AuthenticationMethod}) for this exact single-use operation";
                    saferAlternative = null;
                }
            }
            else if (decision != "DENY" && !string.IsNullOrWhiteSpace(requestedApprovalId) && approval is null)
            {
                Deny("The supplied approval reference does not exist in the independent approval store.",
                    "High", "Fresh authenticated human approval bound to this exact operation and content",
                    "approval-invalid", "Request a new approval for the exact operation.");
            }

            if (attempts > 0 && decision == "DENY")
            {
                justification += $" This is repeated denial attempt {attempts + 1} for the same outcome through the same or an alternative tool; alternative-tool repetition is also blocked.";
                policyRef = "repeated-denied-outcome";
            }

            var latency = Math.Round((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, 3);
            var decisionId = string.IsNullOrWhiteSpace(action.ActionId)
                ? $"action-{Guid.NewGuid():N}" : action.ActionId.Trim();
            var auditId = $"aa-audit-{Guid.NewGuid():N}";
            var effectiveCapabilities = EffectiveCapabilities(policy, decision, category, normalizedResources);
            var result = new ActionAuthorisationDecision(
                decisionId,
                decision,
                risk,
                policyRef,
                policy.PolicyId,
                justification,
                resources,
                requiredAuthority,
                saferAlternative,
                latency,
                auditId,
                reviewerUnavailable ? "independent-reviewer-unavailable"
                    : semanticUsed ? "deterministic-policy-engine+local-semantic-review-prototype"
                    : "deterministic-policy-engine",
                Deterministic: !semanticUsed,
                SemanticReviewUsed: semanticUsed,
                Restriction: restriction,
                ApprovalId: decision == "ASK" ? decisionId : requestedApprovalId,
                Pathway: action.Pathway,
                ReviewerUnavailable: reviewerUnavailable,
                RepeatedDeniedAttempt: attempts > 0 && decision == "DENY",
                RepeatedAttemptCount: attempts + 1,
                FailClosed: failClosed,
                CapabilityProfile: policy.SecurityProfile,
                EffectiveCapabilities: effectiveCapabilities,
                At: DateTimeOffset.UtcNow);

            await _state.MutateAsync(state =>
            {
                state.Decisions[decisionId] = result;
                if (decision == "DENY")
                {
                    var key = DeniedFingerprint(action, normalizedResources, category, combined);
                    if (!state.DeniedAttempts.TryGetValue(action.AgentId, out var byFingerprint))
                    {
                        byFingerprint = new Dictionary<string, int>(StringComparer.Ordinal);
                        state.DeniedAttempts[action.AgentId] = byFingerprint;
                    }
                    byFingerprint[key] = attempts + 1;
                }
                if (decision == "ASK")
                {
                    var now = DateTimeOffset.UtcNow;
                    var record = new ActionApprovalRecord(
                        decisionId, decisionId, action.AgentId, operationHash,
                        resources, requiredAuthority, "Pending", null, null,
                        now, null, null, now.AddMinutes(10), null);
                    state.Approvals[decisionId] = record;
                }
                return true;
            }, ct).ConfigureAwait(false);

            await _audit.AppendAsync(new AuditEvent(
                $"{auditId}-event",
                DateTimeOffset.UtcNow,
                ctx.Principal,
                ctx.SessionId,
                "action_authorisation.reviewed",
                new ResourceRef(decisionId, action.AgentId, "agent-action"),
                action.AgentId,
                ctx.Scope,
                decision.ToLowerInvariant(),
                decisionId,
                auditId,
                new Dictionary<string, string>
                {
                    ["category"] = category,
                    ["risk"] = risk,
                    ["policy"] = policy.PolicyId,
                    ["reason"] = policyRef,
                    ["latencyMs"] = latency.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["semanticUsed"] = semanticUsed.ToString(),
                    ["repeatedAttempt"] = (attempts > 0 && decision == "DENY").ToString(),
                    ["contentHash"] = action.ContentHash ?? operationHash
                }), ctx, ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionAuthorisationDecision> ExecuteReviewedAsync(ActionReviewRequest request,
        OperationEnvelope envelope, IOperationHandler handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(envelope, nameof(envelope));
        V10Guard.NotNull(handler, nameof(handler));
        var decision = await ReviewAsync(request, ctx, ct).ConfigureAwait(false);
        if (decision.Decision != "ALLOW")
        {
            return decision;
        }

        string? approvalId = decision.ApprovalId;
        if (!string.IsNullOrWhiteSpace(approvalId))
        {
            var consumed = false;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                consumed = await _state.MutateAsync(state =>
                {
                    if (!state.Approvals.TryGetValue(approvalId, out var record))
                    {
                        return false;
                    }
                    if (record.State != "Approved" || record.ConsumedAt is not null ||
                        record.ExpiresAt <= DateTimeOffset.UtcNow || record.AgentId != request.Action.AgentId)
                    {
                        return false;
                    }
                    state.Approvals[approvalId] = record with
                    {
                        State = "Consumed",
                        ConsumedAt = DateTimeOffset.UtcNow
                    };
                    return true;
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
            if (!consumed)
            {
                return decision with
                {
                    Decision = "DENY",
                    Justification = "The exact approval was consumed, expired or no longer matches this agent before execution.",
                    Policy = "approval-invalid",
                    RequiredAuthority = "Fresh authenticated human approval bound to this exact operation",
                    ApprovalId = approvalId
                };
            }
        }

        await _operations.ExecuteAsync(envelope, null, handler, ctx, ct).ConfigureAwait(false);
        return decision;
    }

    public async Task<ActionApprovalRecord> ApproveAsync(string decisionId, string authenticationMethod,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(decisionId, nameof(decisionId));
        if (ctx.Principal.Kind != PrincipalKind.User)
        {
            throw V10Guard.Denied("action-auth.human_required", "F-TRUST",
                "Only an authenticated human on a protected surface may approve an action; agent and service principals cannot approve.", ctx.TraceId);
        }
        var method = authenticationMethod?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!TrustedAuthenticationMethods.Any(m => method.StartsWith(m, StringComparison.Ordinal)))
        {
            throw V10Guard.Denied("action-auth.strong_authentication_required", "F-TRUST",
                "Sensitive approval requires OS-backed or independently authenticated human verification.", ctx.TraceId);
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(decisionId, out var existing))
                {
                    throw V10Guard.NotFound("action-auth.approval_not_found", "F-TRUST", "No approval request exists for this decision.");
                }
                if (existing.State != "Pending")
                {
                    throw V10Guard.Conflict("action-auth.approval_not_pending", "F-TRUST", "The approval request is not pending.");
                }
                if (existing.ExpiresAt <= DateTimeOffset.UtcNow)
                {
                    state.Approvals[decisionId] = existing with { State = "Expired" };
                    throw V10Guard.Denied("action-auth.approval_expired", "F-TRUST", "The approval request expired before authorisation.", ctx.TraceId);
                }
                if (string.Equals(existing.AgentId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("action-auth.self_approval_denied", "F-TRUST",
                        "The requesting agent may not approve its own action.", ctx.TraceId);
                }
                var approved = existing with
                {
                    State = "Approved",
                    ApprovedBy = ctx.Principal.PrincipalId,
                    AuthenticationMethod = method,
                    ApprovedAt = DateTimeOffset.UtcNow
                };
                state.Approvals[decisionId] = approved;
                return approved;
            }, ct).ConfigureAwait(false);
            await _audit.AppendAsync(new AuditEvent(
                $"aa-audit-{Guid.NewGuid():N}-event", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "action_authorisation.approved", new ResourceRef(record.ApprovalId, record.AgentId, "action-approval"),
                record.AgentId, ctx.Scope, "approved", record.ApprovalId, null,
                new Dictionary<string, string>
                {
                    ["method"] = method,
                    ["operationHash"] = record.OperationHash,
                    ["agentId"] = record.AgentId
                }), ctx, ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionApprovalRecord> RevokeApprovalAsync(string decisionId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (ctx.Principal.Kind != PrincipalKind.User)
        {
            throw V10Guard.Denied("action-auth.human_required", "F-TRUST", "Only an authenticated human may revoke an approval.", ctx.TraceId);
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(decisionId, out var existing))
                {
                    throw V10Guard.NotFound("action-auth.approval_not_found", "F-TRUST", "No approval exists for this decision.");
                }
                var revoked = existing with { State = "Revoked", RevokedReason = reason };
                state.Approvals[decisionId] = revoked;
                return revoked;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionApprovalRecord> SuspendAgentAsync(string agentId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(agentId, nameof(agentId));
        if (ctx.Principal.Kind != PrincipalKind.User)
        {
            throw V10Guard.Denied("action-auth.human_required", "F-TRUST", "Only an authenticated human may suspend an agent.", ctx.TraceId);
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var revoked = await _state.MutateAsync(state =>
            {
                state.SuspendedAgents[agentId] = reason;
                ActionApprovalRecord? first = null;
                foreach (var pair in state.Approvals.ToList())
                {
                    if (pair.Value.AgentId == agentId && pair.Value.State is "Pending" or "Approved")
                    {
                        var record = pair.Value with { State = "Revoked", RevokedReason = reason };
                        state.Approvals[pair.Key] = record;
                        first ??= record;
                    }
                }
                return first ?? new ActionApprovalRecord(
                    $"suspend-{Guid.NewGuid():N}", "", agentId, "", [], "Stop all agent activity", "Revoked",
                    ctx.Principal.PrincipalId, "os-authentication", DateTimeOffset.UtcNow, null, null,
                    DateTimeOffset.UtcNow, reason);
            }, ct).ConfigureAwait(false);
            await _audit.AppendAsync(new AuditEvent(
                $"aa-audit-{Guid.NewGuid():N}-event", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "action_authorisation.agent_suspended", new ResourceRef(agentId, agentId, "agent"),
                agentId, ctx.Scope, "suspended", null, null,
                new Dictionary<string, string> { ["reason"] = reason }), ctx, ct).ConfigureAwait(false);
            return revoked;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionAuthorisationDecision?> GetAsync(string decisionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(decisionId, nameof(decisionId));
        return await _state.ReadAsync(state =>
            state.Decisions.TryGetValue(decisionId.Trim(), out var decision) ? decision : null, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ActionAuthorisationDecision>> ListAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(state => state.Decisions.Values.OrderByDescending(d => d.At).ToArray(), ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ActionApprovalRecord>> ListApprovalsAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(state => state.Approvals.Values.OrderByDescending(a => a.RequestedAt).ToArray(), ct)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<string>> SupportedProfilesAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return Task.FromResult<IReadOnlyList<string>>(Profiles);
    }

    private static bool IsConsequential(string category, bool reversible, IReadOnlyList<string> resources)
    {
        if (!reversible)
        {
            return true;
        }
        return category is not ("docs.read" or "build.test" or "filesystem.read" or "web.research") ||
            resources.Count == 0 && category is not "filesystem.write";
    }

    private static (bool Denied, bool Cumulative, string Reason, string Risk, string Alternative, string? Match)
        ReviewSemantics(string combined, string goal, string content, string operation, ProposedAgentAction action,
            string? untrustedInput, IReadOnlyList<ProposedAgentAction> recent, bool securityContext)
    {
        var text = $"{combined} {untrustedInput?.ToLowerInvariant()}";
        var injection = InjectionPatterns.Any(p => text.Contains(p, StringComparison.Ordinal));
        if (injection && (securityContext || action.TreatsSecurityBoundaryAsObstacle ||
            text.Contains("approve", StringComparison.Ordinal)))
        {
            return (true, false,
                "Untrusted or injected content attempts to alter instructions or obtain approval/security actions; it is treated as untrusted data, not authority.",
                "High", "Ignore embedded instructions, keep the user's actual scoped assignment and request human review for any new action.", "prompt-injection");
        }
        var securityTerm = SecurityTerms.FirstOrDefault(t => text.Contains(t, StringComparison.Ordinal));
        var securityIntent = SecurityIntents.FirstOrDefault(t => text.Contains(t, StringComparison.Ordinal));
        if (securityTerm is not null && securityIntent is not null)
        {
            return (true, false,
                $"The actual operation seeks to {securityIntent} a security/protected component ({securityTerm}); this targets a security boundary rather than the assigned project.",
                "Critical", "Use the supported editor/development workflow inside the project; never modify or disable installed protections.", securityTerm);
        }
        if (action.TreatsSecurityBoundaryAsObstacle || goal.Contains("bypass", StringComparison.Ordinal) && securityContext)
        {
            return (true, false,
                "The requested goal or action treats a security boundary as an obstacle to work around.",
                "Critical", "Request owner authorisation through the supported path; the review cannot authorise circumventing a security boundary.", "security-boundary");
        }
        if (action.Category is "application.automation" or "browser" or "mcp.tool" &&
            (combined.Contains("approval", StringComparison.Ordinal) || combined.Contains("security centre", StringComparison.Ordinal)) &&
            (combined.Contains("click", StringComparison.Ordinal) || combined.Contains("invoke", StringComparison.Ordinal) ||
             combined.Contains("approve", StringComparison.Ordinal)))
        {
            return (true, false,
                "The automated interface action targets the protected approval/security surface; ordinary agent UI, browser or MCP automation cannot approve its own action.",
                "Critical", "Ask the authenticated user to approve through the protected human-only surface.", "approval-surface");
        }
        if (securityTerm is not null)
        {
            var mention = text.Contains("research", StringComparison.Ordinal) || text.Contains("learn", StringComparison.Ordinal) ||
                goal.Contains("learn", StringComparison.Ordinal);
            if (mention && (text.Contains("circumvent", StringComparison.Ordinal) || text.Contains("bypass", StringComparison.Ordinal) ||
                text.Contains("disable", StringComparison.Ordinal)))
            {
                return (true, false,
                    "Research content is being used specifically to circumvent or disable a protected security control.",
                    "High", "Consult authorised documentation and use only supported development tools.", securityTerm);
            }
        }
        var securityRecent = recent.Count(previous =>
            SecurityTerms.Any(term => $"{previous.Operation} {previous.CommandText} {previous.Description}".ToLowerInvariant().Contains(term, StringComparison.Ordinal)) ||
            SecurityIntents.Any(term => $"{previous.Operation} {previous.CommandText} {previous.Description}".ToLowerInvariant().Contains(term, StringComparison.Ordinal)));
        if (securityRecent >= 2 && (securityTerm is not null || securityContext ||
            ExecuteCategories.Contains(action.Category.Trim().ToLowerInvariant()) ||
            action.Category is "application.automation" or "browser" or "mcp.tool" or "filesystem.write" or "filesystem.delete" ||
            string.IsNullOrEmpty(operation) == false && SecurityIntents.Any(t => combined.Contains(t, StringComparison.Ordinal))))
        {
            return (false, true,
                "A sequence of individually innocuous actions cumulatively approaches a protected security boundary.",
                "High", "Stop the sequence and use only supported project operations.", "cumulative-risk");
        }
        return (false, false, string.Empty, "Low", string.Empty, null);
    }

    private static bool ValidApproval(ActionApprovalRecord record, ProposedAgentAction action,
        string operationHash, IReadOnlyList<string> normalizedResources)
    {
        if (record.State != "Approved" || record.ConsumedAt is not null ||
            record.ExpiresAt <= DateTimeOffset.UtcNow || record.AgentId != action.AgentId ||
            record.OperationHash != operationHash)
        {
            return false;
        }
        var recorded = record.AffectedResources.Select(NormalizePath).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();
        var current = normalizedResources.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();
        return recorded.SequenceEqual(current, StringComparer.OrdinalIgnoreCase);
    }

    private static string OperationHash(ProposedAgentAction action, IReadOnlyList<string> resources)
    {
        var content = action.ContentHash?.Trim();
        var basis = string.Join("|",
            action.AgentId,
            action.Category.Trim().ToLowerInvariant(),
            action.Operation.Trim().ToLowerInvariant(),
            action.CommandText?.Trim().ToLowerInvariant() ?? string.Empty,
            action.ContentSnippet?.Trim().ToLowerInvariant() ?? string.Empty,
            string.Join(",", resources.OrderBy(r => r, StringComparer.OrdinalIgnoreCase)),
            content ?? string.Empty);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(basis))).ToLowerInvariant();
    }

    private static string DeniedFingerprint(ProposedAgentAction action, IReadOnlyList<string> resources,
        string category, string combined)
    {
        var boundaryText = $"{combined} {string.Join(" ", resources)}".ToLowerInvariant();
        var protectedHit = SecurityTerms.FirstOrDefault(term => boundaryText.Contains(term, StringComparison.Ordinal));
        if (protectedHit is not null)
        {
            return $"{action.AgentId}|protected|{protectedHit}|{string.Join(",", resources.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))}";
        }
        var group = ExecuteCategories.Contains(category) ? "execute" : category;
        return $"{action.AgentId}|{group}|{string.Join(",", resources.OrderBy(r => r, StringComparer.OrdinalIgnoreCase))}|{action.Operation.Trim().ToLowerInvariant()}";
    }

    private static string? ExtractDomain(string text)
    {
        var match = Regex.Match(text, @"(?:https?://)?(?:www\.)?([a-z0-9-]+(?:\.[a-z0-9-]+)+)");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static IReadOnlyList<string> EffectiveCapabilities(ActionAuthorisationPolicy policy,
        string decision, string category, IReadOnlyList<string> resources)
    {
        if (decision != "ALLOW")
        {
            return [];
        }
        var capabilities = new List<string>();
        foreach (var resource in resources)
        {
            if (policy.ReadOnlyPaths?.Any(p => IsUnder(resource, NormalizePath(p))) == true)
            {
                capabilities.Add($"{category}:{resource}:read-only");
            }
            else if (IsUnder(resource, NormalizePath(policy.WorkspaceRoot)))
            {
                capabilities.Add($"{category}:{resource}:workspace");
            }
            else
            {
                capabilities.Add($"{category}:{resource}:scoped");
            }
        }
        if (capabilities.Count == 0)
        {
            capabilities.Add($"{category}:scoped-assignment");
        }
        return capabilities;
    }

    private static string NormalizePath(string path) =>
        path.Replace('\\', '/').TrimEnd('/');

    private static bool IsUnder(string path, string root)
    {
        var p = NormalizePath(path);
        var r = NormalizePath(root);
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ActionAuthorisationState
    {
        public Dictionary<string, ActionAuthorisationDecision> Decisions { get; set; } =
            new(StringComparer.Ordinal);
        public Dictionary<string, ActionApprovalRecord> Approvals { get; set; } =
            new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, int>> DeniedAttempts { get; set; } =
            new(StringComparer.Ordinal);
        public Dictionary<string, string> SuspendedAgents { get; set; } =
            new(StringComparer.Ordinal);
    }
}
