namespace NineToOne.V10.Contracts;

/// <summary>External App Connector MCP server registry, configuration form,
/// connection states and capability snapshots. Server records are MIP
/// transport configurations separate from model providers. Add server creates
/// only configuration; saving changed configuration leaves the connection
/// Stopped until re-established. Connection states follow actual transport
/// and discovery results; failed or stopped servers never present tools as
/// ready. Reconnect revalidates server identity and schemas without replaying
/// completed side effects, and enumeration never registers a second authority
/// or grants access.</summary>
public sealed record McpServerRegisterRequest(
    string ServerId,
    string Name,
    string Role,
    string Transport,
    string? Endpoint,
    string? ProcessCommand,
    string CredentialReference,
    string Owner,
    IReadOnlyList<string> AuthorisedScopes,
    string Trust);

public sealed record McpCapabilityInput(
    string Type,
    string Name,
    string QualifiedName,
    string Description,
    string? InputSchema = null,
    string? ResourceUri = null,
    bool Enabled = true);

public sealed record McpTransportResult(
    bool Connected,
    bool Degraded,
    string? Protocol,
    IReadOnlyList<McpCapabilityInput>? Capabilities,
    string? FailureReason = null,
    bool IdentityMatches = true,
    bool SchemasMatch = true);

public sealed record McpCapabilityView(
    string ServerId,
    string ServerName,
    string CapabilityId,
    string Type,
    string TypeLabel,
    string TypeBadge,
    string Name,
    string QualifiedName,
    string ServerQualifiedName,
    string Description,
    string? InputSchema,
    string? ResourceUri,
    bool Enabled,
    bool Ready,
    string StateBadge,
    string ActionLabel,
    string ActionId,
    bool ActionEnabled,
    bool SchemaDisplayedWithoutHover,
    bool ActionVisibleWithoutHover,
    string Identity);

public sealed record McpConnectionEventView(
    string EventId,
    string ServerId,
    string Transition,
    string PreviousState,
    string NewState,
    string? FailureReason,
    string? Detail,
    bool HasShortVerticalRule,
    string TimestampStyle,
    DateTimeOffset At);

public sealed record McpConnectionView(
    string ServerId,
    string State,
    string StateBadge,
    string Column,
    string Position,
    string StateBadgePosition,
    string ButtonOrder,
    string ButtonLayout,
    bool ButtonsVisible,
    bool ShowsSaveInstructionInsteadOfButtons,
    string? SaveInstruction,
    IReadOnlyList<AssumptionActionView> Actions,
    bool ButtonsRemainVisibleAfterSave,
    bool StateFollowsTransport,
    bool SideEffectsReplayed,
    IReadOnlyList<string> VisibleStates,
    bool FailedOrStoppedToolsReady,
    string Message);

public sealed record McpCapabilitySnapshotView(
    int Revision,
    string NegotiatedProtocol,
    IReadOnlyList<McpCapabilityView> Entries,
    string Position,
    string HeaderOrder,
    string CardListLayout,
    bool RoundedCards,
    bool NameTopLeft,
    bool TypeBadgeTopRight,
    bool DescriptionAboveSchema,
    bool SchemaShadedFixedWidth,
    bool StateBadgeAtBottom,
    bool ActionAtBottom,
    bool VisibleWithoutHover,
    bool StableMipIdentities,
    bool RegistersSecondAuthority,
    bool GrantsAccessOnEnumeration,
    string Message,
    DateTimeOffset At);

public sealed record McpServerLayoutView(
    string ServerCardLayout,
    bool ServerCardsTwoColumnsDesktop,
    bool ServerCardsStackOnMobile,
    bool ServerCardRoundedBordered,
    bool ServerNameFirst,
    string ServerCardBadgeRow,
    bool BadgeRowWraps,
    string ServerCardInfoOrder,
    string ConfigureButtonLabel,
    string ConfigureButtonIcon,
    string ConfigureButtonPosition,
    string AddServerButtonLabel,
    string AddServerButtonIcon,
    string AddServerButtonPosition,
    bool AddServerButtonPersistent,
    bool AddServerCreatesConfigOnly,
    bool AddServerStartsProcessOrNetwork,
    string ExternalConnectorsIcon,
    string ExternalConnectorsPosition,
    bool LifecycleOnlyInConnectorDetail,
    bool McpFirstLifecycle,
    string ConfigFormLayout,
    string ConfigFieldOrder,
    string ConfigFieldOrderAfterName,
    bool ServerNameSpansCard,
    bool RoleTransportShareRow,
    string ConfigRemainingOrder,
    string SaveConfigurationButtonPosition,
    bool LabelsAboveRoundedInputs,
    bool PairedRoleTransportStackOnMobile,
    bool CredentialReferenceFromStorage,
    bool CredentialPlaintextShown,
    string AllServersBackLabel,
    string AllServersBackIcon,
    string AllServersBackPosition,
    string ConnectionCardColumn,
    string ConnectionCardPosition,
    string ConnectionStateBadgePosition,
    string ConnectionButtonOrder,
    string ConnectionButtonLayout,
    bool ConnectionButtonsVisibleAfterSave,
    string ConnectionEventsCardPosition,
    string ConnectionEventLayout,
    bool ConnectionEventVerticalRule,
    string ConnectionEventTimestampStyle,
    string CapabilitySnapshotPosition,
    string CapabilityHeaderOrder,
    string CapabilityCardListLayout,
    bool CapabilityCardsRounded,
    bool CapabilityNameTopLeft,
    bool CapabilityBadgeTopRight,
    bool CapabilityDescriptionAboveSchema,
    bool CapabilitySchemaShadedFixedWidth,
    bool CapabilityStateBadgeAtBottom,
    bool CapabilityActionAtBottom,
    bool CapabilityVisibleWithoutHover);

public sealed record McpServerView(
    string ServerId,
    string PrincipalId,
    string Name,
    string Role,
    string RoleLabel,
    string Transport,
    string? Endpoint,
    string? ProcessCommand,
    string CredentialReference,
    bool CredentialPlaintextShown,
    string Owner,
    IReadOnlyList<string> AuthorisedScopes,
    string Trust,
    string DiscoveryState,
    bool ConfigSaved,
    bool ModelProviderRecord,
    bool SeparateFromModelProviders,
    string ConnectionState,
    string? ConnectionFailureReason,
    McpConnectionView Connection,
    McpCapabilitySnapshotView? CapabilitySnapshot,
    IReadOnlyList<McpConnectionEventView> ConnectionEvents,
    McpServerLayoutView Layout,
    string Message,
    DateTimeOffset At);

public sealed record McpServerListView(
    string PrincipalId,
    IReadOnlyList<McpServerView> Servers,
    int TotalCount,
    int ReturnedCount,
    string? Search,
    string? ConnectionStateFilter,
    string AddServerButtonLabel,
    string AddServerButtonIcon,
    string AddServerButtonPosition,
    bool AddServerButtonPersistent,
    string ExternalConnectorsIcon,
    string ExternalConnectorsPosition,
    bool LifecycleOnlyInConnectorDetail,
    McpServerLayoutView Layout,
    string Message,
    DateTimeOffset At);

public interface IMcpConnectorService
{
    Task<McpServerView> AddServerAsync(McpServerRegisterRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerListView> ListServersAsync(string? search, string? connectionState, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerView> OpenServerAsync(string serverId, RequestContext ctx, CancellationToken ct = default);
    Task<McpServerView> UpdateConfigurationAsync(string serverId, McpServerRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<McpServerView> SaveConfigurationAsync(string serverId, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerView> ConnectAsync(string serverId, McpTransportResult result, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerView> ReconnectAsync(string serverId, McpTransportResult result, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerView> StopConnectionAsync(string serverId, string reason, RequestContext ctx,
        CancellationToken ct = default);
    Task<McpServerView> SetCapabilityEnabledAsync(string serverId, string capabilityId, bool enabled,
        RequestContext ctx, CancellationToken ct = default);
}
