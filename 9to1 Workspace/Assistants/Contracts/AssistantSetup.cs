using System.Collections.Immutable;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Assistants.Contracts;

public enum AssistantIntegrationMode { Inherit, Allowlist, Blocklist }

/// <summary>Preferences narrow the current registry, never confer resource
/// permission. Exclusions are separate from the legacy positive selections.</summary>
public sealed record AssistantSetup
{
    public bool Advanced { get; init; }
    public AssistantIntegrationMode Integrations { get; init; }
    // Den registers a general string-enum converter ahead of type-level
    // attributes. This field owns the migration of the earlier three modes.
    [System.Text.Json.Serialization.JsonConverter(typeof(ApprovalModeJsonConverter))]
    public ConversationApprovalLevel Approval { get; init; } = ConversationApprovalPolicyService.DefaultLevel;
    public bool AllowMesh { get; init; }
    public ImmutableArray<Guid> Exclusions { get; init; } = [];

    public void Validate()
    {
        if (!Enum.IsDefined(Integrations) || !Enum.IsDefined(Approval) || Exclusions.IsDefault ||
            Exclusions.Length > 1024 || Exclusions.Any(id => id == Guid.Empty) ||
            Exclusions.Distinct().Count() != Exclusions.Length)
            throw new AssistantCommandRefusedException("Review this assistant’s integration and permission choices.");
    }

    internal static bool UsesMesh(CapabilityDefinition item) =>
        item.ProviderId.Equals(MeshDeviceActionProvider.MeshProviderId, StringComparison.OrdinalIgnoreCase) ||
        item.ProviderId.Equals(MeshRemoteModelProvider.MeshProviderId, StringComparison.OrdinalIgnoreCase) ||
        item.OwnerAppKey.Equals("mesh", StringComparison.OrdinalIgnoreCase) ||
        item.Key.StartsWith("mesh-", StringComparison.OrdinalIgnoreCase) ||
        item.ImplementationKey.StartsWith("mesh.", StringComparison.OrdinalIgnoreCase);
}
