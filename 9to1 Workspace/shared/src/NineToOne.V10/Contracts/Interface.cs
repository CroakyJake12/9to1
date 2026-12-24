namespace NineToOne.V10.Contracts;

public sealed record ThemeDefinition(
    string ThemeId,
    string Name,
    string Variant,
    IReadOnlyDictionary<string, string> TokenBindings,
    IReadOnlyList<string> ContrastTargets,
    string Author,
    string Version);

public sealed record ThemeSelection(
    string ScopeKind,
    string ThemeId,
    string? InheritedFrom = null,
    IReadOnlyDictionary<string, string>? Overrides = null);

public sealed record TokenSet(string ThemeId, string Variant, IReadOnlyDictionary<string, string> Tokens, string ScopeKey);
public sealed record ThemeReceipt(string ThemeId, string ScopeKind, DateTimeOffset At, IReadOnlyDictionary<string, string> ChangedTokens);

public interface IThemeEngine
{
    Task<ThemeDefinition> DefineThemeAsync(ThemeDefinition definition, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ThemeDefinition>> ListThemesAsync(RequestContext ctx, CancellationToken ct = default);
    Task<TokenSet> ResolveAsync(string themeId, Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<ThemeReceipt> ApplyAsync(ThemeSelection selection, Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<ThemeReceipt> ResetScopeAsync(string scopeKind, Scope scope, RequestContext ctx, CancellationToken ct = default);
    Task<ThemeSelection?> GetSelectionAsync(string scopeKind, Scope scope, RequestContext ctx, CancellationToken ct = default);
}

public sealed record CommandRegistration(
    string CommandId,
    string Title,
    string OwningOwner,
    string HandlerRef,
    IReadOnlyList<string> DefaultBindings,
    IReadOnlyList<string> Context,
    bool RequiresReview,
    string RequiredCapability,
    string RequiredScope,
    string? EnabledWhen = null);

public sealed record CommandContext(
    string SurfaceId,
    PrincipalRef Principal,
    Scope Scope,
    ResourceRef? Target = null,
    IReadOnlyList<string>? Selection = null,
    string? Mode = null,
    string? ApprovalRef = null);

public sealed record CommandDescriptor(
    string CommandId,
    string Title,
    string Owner,
    bool Available,
    string? UnavailableReason,
    IReadOnlyList<string> EffectiveBindings,
    IReadOnlyList<string> Context,
    bool RequiresReview);

public sealed record CommandInvocationReceipt(
    string ReceiptId,
    string CommandId,
    OperationDispatchResult Dispatch,
    DateTimeOffset At);

public sealed record BindingReceipt(bool Success, string CommandId, IReadOnlyList<string> EffectiveBindings, IReadOnlyList<string> Conflicts, DateTimeOffset At);

public interface ICommandHandler
{
    Task<OperationDispatchResult> ExecuteAsync(CommandDescriptor descriptor, CommandContext context, string argsJson, RequestContext ctx, CancellationToken ct = default);
}

public interface ICommandRegistry
{
    Task<CommandDescriptor> RegisterAsync(CommandRegistration registration, ICommandHandler handler, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<CommandDescriptor>> QueryAsync(CommandContext context, RequestContext ctx, CancellationToken ct = default);
    Task<CommandInvocationReceipt> InvokeAsync(string commandId, CommandContext context, string argsJson, RequestContext ctx, CancellationToken ct = default);
    Task<BindingReceipt> RebindAsync(string workspaceId, string commandId, IReadOnlyList<string> bindings, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<BindingReceipt>> GetBindingsAsync(string workspaceId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SemanticNode(
    string Role,
    string Name,
    IReadOnlyDictionary<string, string> States,
    IReadOnlyList<SemanticNode> Children,
    bool Focusable = true,
    bool KeyboardOperable = true,
    bool VisibleFocus = true,
    string? ComponentId = null);

public sealed record AccessibilityReport(bool Valid, IReadOnlyList<string> Issues, int NodeCount);

public sealed record FocusState(string SurfaceId, string? FocusedTarget, bool FocusVisible, IReadOnlyList<string> SelectedIds, string? LastAnnouncement);

public interface IAccessibilityService
{
    Task<FocusState> FocusAsync(string surfaceId, string target, RequestContext ctx, CancellationToken ct = default);
    Task<FocusState> InspectFocusAsync(string surfaceId, RequestContext ctx, CancellationToken ct = default);
    Task<FocusState> AnnounceAsync(string surfaceId, string message, string politeness, RequestContext ctx, CancellationToken ct = default);
    Task<bool> SetReducedMotionAsync(bool reduced, RequestContext ctx, CancellationToken ct = default);
    Task<bool> GetReducedMotionAsync(RequestContext ctx, CancellationToken ct = default);
    Task<AccessibilityReport> ValidateTreeAsync(SemanticNode root, RequestContext ctx, CancellationToken ct = default);
}

public sealed record NotificationAction(string ActionId, string Label, bool RequiresReview = false);
public sealed record NotificationRequest(
    string Origin,
    string RecipientPrincipalId,
    string Category,
    string Urgency,
    string Title,
    string Body,
    IReadOnlyList<NotificationAction> Actions,
    string DedupeKey,
    DateTimeOffset? ExpiresAt = null,
    string? ScopeKey = null,
    bool ContainsSecretPayload = false);
public sealed record NotificationRecord(
    string NotificationId,
    string Origin,
    string RecipientPrincipalId,
    string Category,
    string Urgency,
    string Title,
    string Body,
    IReadOnlyList<NotificationAction> Actions,
    string DedupeKey,
    string State,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? PresentedAt = null,
    DateTimeOffset? AcknowledgedAt = null,
    DateTimeOffset? ActionedAt = null,
    string? ActionedId = null,
    bool Redacted = false);
public sealed record NotificationActionReceipt(string ReceiptId, string NotificationId, string ActionId, bool Accepted, string State, DateTimeOffset At, string? Reason = null, OperationDispatchResult? Dispatch = null);

public interface INotificationActionHandler
{
    Task<OperationDispatchResult> ExecuteAsync(NotificationRecord notification, NotificationAction action, RequestContext ctx, CancellationToken ct = default);
}

public interface INotificationService
{
    Task<NotificationRecord> PresentAsync(NotificationRequest request, INotificationActionHandler? handler, RequestContext ctx, CancellationToken ct = default);
    Task<NotificationRecord> DismissAsync(string notificationId, RequestContext ctx, CancellationToken ct = default);
    Task<NotificationActionReceipt> ActAsync(string notificationId, string actionId, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<NotificationRecord>> ListAsync(string recipientPrincipalId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record UiNode(
    string NodeId,
    string ComponentId,
    string ComponentVersion,
    IReadOnlyDictionary<string, string> Props,
    IReadOnlyList<UiNode> Children);

public sealed record MountedSurface(string SurfaceId, string HostKind, UiNode Root, string State, DateTimeOffset MountedAt);
public sealed record UiReceipt(string ReceiptId, string SurfaceId, string State, DateTimeOffset At);
public sealed record SemanticTree(string SurfaceId, string Role, string Name, IReadOnlyList<string> States, IReadOnlyList<SemanticTree> Children);

public interface IUiRuntime
{
    Task<MountedSurface> MountAsync(UiNode root, string hostKind, RequestContext ctx, CancellationToken ct = default);
    Task<UiReceipt> UpdateAsync(string surfaceId, UiNode root, RequestContext ctx, CancellationToken ct = default);
    Task<UiReceipt> UnmountAsync(string surfaceId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<SemanticTree> InspectAsync(string surfaceId, RequestContext ctx, CancellationToken ct = default);
}

public sealed record AuthoringCommand(string Kind, string TargetNodeId, string Payload);
public sealed record DesignDocument(
    string DocumentId,
    string Revision,
    IReadOnlyDictionary<string, string> SourceByNode,
    IReadOnlyList<string> UnsupportedConstructs,
    string DraftState);
public sealed record EditorSession(string SessionId, string DocumentId, string Revision, string DomainCodec);
public sealed record DraftPatchReceipt(string ReceiptId, string SessionId, string Revision, string UndoEntryId, DateTimeOffset At);
public sealed record SaveReceipt(string ReceiptId, string DocumentId, string Revision, DateTimeOffset At, bool Committed);
public sealed record PreviewHandle(string PreviewId, string SessionId, string Mode, string State, string Label);
public sealed record RevisionReceipt(string ReceiptId, string SessionId, string Revision, string Action, DateTimeOffset At);

public interface IVisualEditorService
{
    Task<EditorSession> OpenAsync(string documentId, string domainCodec, RequestContext ctx, CancellationToken ct = default);
    Task<DraftPatchReceipt> ApplyAsync(string sessionId, AuthoringCommand command, RequestContext ctx, CancellationToken ct = default);
    Task<RevisionReceipt> UndoAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<RevisionReceipt> RedoAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
    Task<SaveReceipt> SaveAsync(string sessionId, string expectedRevision, RequestContext ctx, CancellationToken ct = default);
    Task<PreviewHandle> PreviewAsync(string sessionId, string mode, RequestContext ctx, CancellationToken ct = default);
    Task<DesignDocument> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default);
}

/// <summary>Consistent shared interface: navigation, controls, menus, permission reviews,
/// saving states and recovery use shared 9UI behaviour across apps, while timeline,
/// spreadsheet, conversation and document keep recognisably different layouts.
/// Shared appearance updates surrounding chrome while preserving authored content.</summary>
public sealed record WorkspaceLayoutRegistration(
    string AppId,
    string WorkspaceKind,
    IReadOnlyList<string> SharedBehaviours);

public sealed record WorkspaceLayoutView(
    string AppId,
    string WorkspaceKind,
    IReadOnlyList<string> SharedBehaviours,
    IReadOnlyList<string> OwnedContentZones,
    string LayoutKey,
    string AppearanceTheme,
    IReadOnlyDictionary<string, string> ChromeTokens,
    IReadOnlyDictionary<string, string> ContentTokens,
    bool ContentPreserved,
    DateTimeOffset At);

public sealed record InterfaceAppearanceReceipt(
    string ThemeId,
    IReadOnlyList<string> UpdatedSharedBehaviours,
    IReadOnlyList<string> PreservedWorkspaceKinds,
    int PreservedContentZones,
    bool ContentPreserved,
    DateTimeOffset At);

public interface ISharedInterfaceService
{
    Task<WorkspaceLayoutView> RegisterWorkspaceAsync(WorkspaceLayoutRegistration request, RequestContext ctx, CancellationToken ct = default);
    Task<WorkspaceLayoutView> InspectWorkspaceAsync(string appId, RequestContext ctx, CancellationToken ct = default);
    Task<InterfaceAppearanceReceipt> ApplyAppearanceAsync(string themeId, RequestContext ctx, CancellationToken ct = default);
    Task<MotionPrimitiveView> GetMotionPrimitiveAsync(MotionPrimitiveRequest request, RequestContext ctx, CancellationToken ct = default);
}
