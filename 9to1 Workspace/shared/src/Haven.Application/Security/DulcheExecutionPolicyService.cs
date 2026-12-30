using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haven.Core;

namespace Haven.Application;

public enum DulcheExecutionProviderKind { Native9to1, Blitz, DulcheSandbox, DulcheRitz, ExternalMcp }
public enum DulcheCommandRiskLevel { ReadOnly, BasicSandbox, NativeWrite, DeviceCommand, Dangerous }
public enum DulchePolicyVerdictKind { Allow, RequireUserGate, Deny }

public sealed record DulcheExecutionPolicyDecision(DulchePolicyVerdictKind Verdict, DulcheCommandRiskLevel Risk,
    DulcheExecutionProviderKind Provider, string Reason, string Scope, string Operation, bool CanRemember)
{
    internal bool FromSavedGrant { get; init; }
}

public interface IDulcheGrantStore
{
    Task<bool> ContainsAsync(string scope, string operation, CancellationToken token);
    Task RememberAsync(string scope, string operation, string tool, ConversationApprovalSnapshot expected, CancellationToken token);
    Task RevokeAsync(Guid conversation, bool profile, CancellationToken token);
}

/// <summary>One policy owner for native and nested requests. A grant changes the frequency
/// of prompts only. Source, model, branch, workspace and resource checks remain mandatory.</summary>
public sealed class DulcheExecutionPolicyService(IConversationApprovalPolicyStore? store = null)
{
    private readonly IDulcheGrantStore? _grants = store as IDulcheGrantStore;
    public bool CanManageSavedApprovals => _grants is not null;

    internal async Task ValidateSavedGrantAsync(DulcheExecutionPolicyDecision decision, CancellationToken token)
    {
        if (decision.FromSavedGrant && (_grants is null ||
            !await _grants.ContainsAsync(decision.Scope, decision.Operation, token).ConfigureAwait(false)))
            throw new InvalidOperationException("The saved approval was cleared. Request permission again.");
    }

    private static readonly Regex Destructive = new(
        @"\b(rm|rmdir|mkfs|wipefs|shred|diskpart|format|fdisk|shutdown|reboot|poweroff|halt|sudo|chown|chmod|drop|truncate|delete|erase|del|remove-item)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static DulcheExecutionProviderKind Provider(ToolRuntimeKind runtime, string name) => runtime switch
    {
        ToolRuntimeKind.Mcp or ToolRuntimeKind.Calendar or ToolRuntimeKind.Plugin => DulcheExecutionProviderKind.ExternalMcp,
        ToolRuntimeKind.Computer => DulcheExecutionProviderKind.Blitz,
        ToolRuntimeKind.Platform when name == "blitz_invoke_ritz" || name.StartsWith("ritz_", StringComparison.Ordinal)
            => DulcheExecutionProviderKind.DulcheRitz,
        ToolRuntimeKind.Platform when name.StartsWith("blitz_", StringComparison.Ordinal) || name == "annotate_surface"
            => DulcheExecutionProviderKind.Blitz,
        ToolRuntimeKind.Platform when name.StartsWith("sandbox_", StringComparison.Ordinal) || name.StartsWith("code_mode_", StringComparison.Ordinal)
            => DulcheExecutionProviderKind.DulcheSandbox,
        ToolRuntimeKind.Workspace when name is "run_command" or "run_tests" or "build_project" => DulcheExecutionProviderKind.DulcheRitz,
        _ => DulcheExecutionProviderKind.Native9to1
    };

    public static DulcheCommandRiskLevel Classify(ToolRuntimeKind runtime, OllamaToolCall call)
    {
        var provider = Provider(runtime, call.Name);
        if (ConversationApprovalPolicyService.Risk(runtime, call.Name) == CapabilityRiskClass.ReadOnly)
            return DulcheCommandRiskLevel.ReadOnly;
        if (provider == DulcheExecutionProviderKind.DulcheSandbox)
            return DulcheCommandRiskLevel.BasicSandbox;
        if (call.Name.Contains("delete", StringComparison.OrdinalIgnoreCase) ||
            call.Arguments.Values.Any(value => value.ValueKind == JsonValueKind.String && Destructive.IsMatch(value.GetString()!)))
            return DulcheCommandRiskLevel.Dangerous;
        return provider == DulcheExecutionProviderKind.Native9to1
            ? DulcheCommandRiskLevel.NativeWrite : DulcheCommandRiskLevel.DeviceCommand;
    }

    // The same table is used for the role ceiling and for the conversation.
    // A role can demand a closer review. It can never suppress a chat gate.
    internal static bool NeedsReview(ConversationApprovalLevel level, ToolRuntimeKind runtime, OllamaToolCall call) =>
        NeedsReview(level, Classify(runtime, call), call.Name);

    private static bool NeedsReview(ConversationApprovalLevel level, DulcheCommandRiskLevel risk, string name)
    {
        if (level == ConversationApprovalLevel.AllowAllActions) return false;
        if (risk == DulcheCommandRiskLevel.Dangerous) return true;
        return level switch
        {
            ConversationApprovalLevel.TrustedAccess => false,
            ConversationApprovalLevel.AllowBasicCommands =>
                risk is not (DulcheCommandRiskLevel.ReadOnly or DulcheCommandRiskLevel.BasicSandbox),
            ConversationApprovalLevel.AutoReview => risk != DulcheCommandRiskLevel.ReadOnly &&
                !(risk == DulcheCommandRiskLevel.BasicSandbox && name is "sandbox_write_file" or "sandbox_session_start"),
            _ => true
        };
    }

    public async Task<DulcheExecutionPolicyDecision> EvaluateAsync(ConversationApprovalSnapshot policy,
        Guid branch, ToolRuntimeKind runtime, OllamaToolCall call, bool requireOnce, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var provider = Provider(runtime, call.Name);
        var risk = Classify(runtime, call);
        var scope = $"{policy.ConversationId:N}/{branch:N}/{policy.Revision}";
        // Do not persist raw arguments or include a transient provider call ID in a future grant.
        var operation = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            provider, runtime, call.Name, args = call.Arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        })));
        var reusable = _grants is not null && !policy.SessionOnly && branch != Guid.Empty &&
            !requireOnce && risk != DulcheCommandRiskLevel.Dangerous && provider != DulcheExecutionProviderKind.ExternalMcp;
        DulcheExecutionPolicyDecision Allow(string basis) => new(DulchePolicyVerdictKind.Allow, risk, provider, basis, scope, operation, false);
        DulcheExecutionPolicyDecision Ask(string basis) => new(DulchePolicyVerdictKind.RequireUserGate, risk, provider, basis, scope, operation, reusable);
        if (policy.Level == ConversationApprovalLevel.BlockAllActions || !Enum.IsDefined(policy.Level) || RuntimeSafetyState.IsSafeMode)
            return new(DulchePolicyVerdictKind.Deny, risk, provider, "This conversation blocks actions.", scope, operation, false);
        if (requireOnce) return Ask("This action requires a separate, one-time decision.");
        if (!NeedsReview(policy.Level, risk, call.Name))
            return Allow(ConversationApprovalPolicyService.Label(policy.Level));
        if (risk == DulcheCommandRiskLevel.Dangerous) return Ask("This action may be destructive.");
        if (reusable && await _grants!.ContainsAsync(scope, operation, token).ConfigureAwait(false))
            return Allow("Saved approval for this exact tool and arguments") with { FromSavedGrant = true };
        return Ask(policy.Level switch
        {
            ConversationApprovalLevel.AlwaysAsk => "Always Ask",
            ConversationApprovalLevel.AutoReview => "Auto-Review could not verify this operation as low risk.",
            _ => "This operation goes beyond basic commands."
        });
    }

    public Task RememberAsync(DulcheExecutionPolicyDecision decision, ConversationApprovalSnapshot snapshot,
        string tool, bool profile, CancellationToken token) =>
        decision.CanRemember && _grants is not null
            ? _grants.RememberAsync(profile ? "profile" : decision.Scope, decision.Operation, tool, snapshot, token)
            : throw new InvalidOperationException("This approval cannot be reused.");

    public Task RevokeAsync(Guid conversation, bool profile, CancellationToken token) =>
        _grants?.RevokeAsync(conversation, profile, token)
            ?? throw new InvalidOperationException("This profile cannot manage saved approvals.");
}
