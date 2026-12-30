using Haven.Core;

namespace Haven.Application;

/// <summary>An observation for a person inspecting the global tool set.
/// It contains no dispatch handle, permissions or external connection data.</summary>
public sealed record ChatToolRegisterPreview(ToolRegister? Register, string Notice, bool ReviewPermissions = false)
{
    public IReadOnlyDictionary<string, Guid> FunctionOwners { get; init; } = new Dictionary<string, Guid>();

    public static IReadOnlyList<ActiveCapability> VisibleCapabilities(IEnumerable<CapabilityDefinition> catalogue,
        ChatActionMode mode) => catalogue.Where(row => row.IsEnabled && row.IsAgentUsable &&
            row.Platforms.HasFlag(CapabilityRegistryCatalog.CurrentPlatform) &&
            row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired)
        .Where(row => mode switch
        {
            ChatActionMode.AllowAllActions => true,
            ChatActionMode.AllowBasicActions => row.RiskClass is CapabilityRiskClass.ReadOnly or CapabilityRiskClass.Low,
            _ => false
        }).Select(ActiveCapability.FromDefinition).ToArray();

    public static ChatToolRegisterPreview Unavailable(string reason) => new(null, reason);
}

public sealed partial class ChatSessionService
{
    // Never open a connector or construct a Computer pass for inspection.
    // A real model turn can further narrow the catalogue by context and role.
    public async Task<ChatToolRegisterPreview> InspectGlobalToolsAsync(Conversation chat, ModelDescriptor model,
        ChatActionMode mode, ConversationApprovalSnapshot expected, OriginalSpacePolicySnapshot space,
        CapabilityOriginalCatalogueObservation catalogue, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (chat is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false } ||
            chat.SpaceId != SpaceRegistry.ChatSpaceId || space.Lineage.SpaceId != chat.SpaceId ||
            _chatCapabilities is not { } registry || !registry.IsIssuedOriginalCatalogue(catalogue) ||
            catalogue.Platform != CapabilityRegistryCatalog.CurrentPlatform || _platformTools is null ||
            _conversationApprovalPolicies is not { } policies || modelPermissions is null || expected.SessionOnly ||
            expected.ConversationId != chat.Id || await policies.ReadAsync(chat, token).ConfigureAwait(false) != expected)
            return ChatToolRegisterPreview.Unavailable("Reopen the conversation to refresh its tool settings.");
        if (RuntimeSafetyState.IsSafeMode || expected.Level == ConversationApprovalLevel.BlockAllActions ||
            !Enum.IsDefined(expected.Level) || mode == ChatActionMode.JustChat)
            return ChatToolRegisterPreview.Unavailable("Tools are off for this conversation.");
        if (model.ProviderIdentity is not { } identity || !model.Supports(ToolCapability.Tools))
            return ChatToolRegisterPreview.Unavailable("Select a model with tool support.");
        if (space.Policy.ModelsCategoryDisabled || space.CapturedContext is not null ||
            SpaceRequestPolicyConstraints.RequiresTypedContext(space.Policy) || space.Policy.Context.SourceOnly ||
            !string.IsNullOrWhiteSpace(space.Policy.Model.ProviderConstraint) &&
                identity.ProviderId != space.Policy.Model.ProviderConstraint)
            return ChatToolRegisterPreview.Unavailable("This Space does not allow a global tool preview for the selected model.");
        SpaceRequestPolicyConstraints.ValidateModel(space, model);
        if (catalogue.State == CapabilityOriginalCatalogueState.SetupRequired)
            return new(null,
                "Home needs to verify this profile’s local library. In Permissions, choose Check tool library, then return here to inspect the tools.",
                ReviewPermissions: true);
        var visible = ChatToolRegisterPreview.VisibleCapabilities(catalogue.Definitions, mode);
        var selection = await ChatToolSelection.CaptureAsync(registry, visible, space, token, catalogue).ConfigureAwait(false);
        var plugins = pluginTools?.GetBindings(selection.Capabilities) ?? [];
        var plan = CreateAvailabilityPlan(chat.Mode, null, selection.Capabilities, PermissionMode.Ask,
            PermissionMode.Ask, PermissionMode.Ask, [], pluginBindings: plugins,
            nativeClockAvailable: selection.Offers(ToolRuntimeKind.NativeClock, NativeClock.ToolName)).RestrictToModel(model);
        var globals = plan.Definitions.Where(tool => plan.TryGetRuntime(tool.Name, out var runtime) &&
            selection.Offers(runtime, tool.Name)).ToArray();
        if (globals.Length == 0)
            return ChatToolRegisterPreview.Unavailable(
                "No installed global tools match this scope. Check the built-in tools in Assistants.");
        var allowed = SpaceRequestPolicyConstraints.IntersectForDispatch(space, plan, globals,
            selection.Capabilities, plugins, null, canAskForPublicWeb: true, canReviewDeviceCommands: remediations is not null);
        var scoped = globals.Where(tool => allowed.Allows(tool.Name)).ToArray();
        if (scoped.Length == 0)
            return ChatToolRegisterPreview.Unavailable("This Space restricts all of the selected global tools.");
        var offered = await ChatToolSelection.RestrictOfferAsync(scoped,
            model, () => modelPermissions.GetOriginalPolicyAsync(token)).ConfigureAwait(false);
        if (RuntimeSafetyState.IsSafeMode || await policies.ReadAsync(chat, token).ConfigureAwait(false) != expected)
            return ChatToolRegisterPreview.Unavailable("Tool settings changed. Reopen the register.");
        var register = new ToolRegister(offered);
        if (register.Count == 0)
            return new(null, "The model rules exclude these functions. Check Model rules in Permissions.", ReviewPermissions: true);
        var connections = selection.Capabilities.Count(row => ExternalConnectionNaming.IsConnectionCapability(row.Key));
        var note = connections == 0 ? "" : $" Connection tools are checked at send time ({connections} connections).";
        return new(register, $"{register.Count} functions for {model.Label}. Roles, context and permissions still apply.{note}")
        {
            FunctionOwners = selection.FunctionOwners(plan, offered, plugins)
        };
    }
}
