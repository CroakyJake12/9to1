using Haven.Core;

namespace Haven.Application;

/// <summary>One immutable selection issued from the current capability owner.
/// Neither a prompt nor discovery of a connector selects its external account.</summary>
internal sealed class ChatToolSelection(CapabilityRegistryService registry, CapabilityPlatform platform,
    IReadOnlyList<CapabilityDefinition> sources, Func<CancellationToken, Task>? revalidateSource = null,
    Func<CancellationToken, Task<CapabilityOriginalCatalogueObservation>>? refresh = null, string? profile = null)
{
    internal IReadOnlyList<ActiveCapability> Capabilities { get; } =
        Array.AsReadOnly(sources.Select(ActiveCapability.FromDefinition).ToArray());

    // A list of the actual function names is useful on models whose chat
    // templates do not describe tools to the assistant. Never list the raw
    // catalogue, a blocked capability, an account name or a connection secret.
    internal static string DescribeOffer(IReadOnlyList<OllamaToolDefinition> offered) =>
        offered.Count == 0
            ? "\nNo functions were supplied for this turn. If asked, distinguish this turn from the tools 9to1 may support in other modes or profiles."
            : ToolRegister.Prefix(offered) +
                " When asked what is available, use these functions. Listing them does not require an action. " +
                "Request actions only when useful and wait for the actual result before reporting success.";

    // The reviewer is deliberately unable to act. It must judge the original
    // assistant's answer against that turn's actual policy-filtered inventory.
    internal static string DescribeReviewOffer(IReadOnlyList<OllamaToolDefinition> offered) =>
        "\nThe original assistant received these callable function names for this turn: " +
        System.Text.Json.JsonSerializer.Serialize(new ToolRegister(offered).Overview()) +
        ". This list is authoritative for questions about what the assistant can use. " +
        "Your review runs without functions. Do not substitute the reviewer's empty tool list. " +
        "Availability alone does not mean a function ran. Only recorded results establish that.";

    internal static async Task<ChatToolSelection> CaptureAsync(CapabilityRegistryService registry,
        IReadOnlyCollection<ActiveCapability> available, OriginalSpacePolicySnapshot? space, CancellationToken token,
        CapabilityOriginalCatalogueObservation? original = null, Func<CancellationToken, Task>? revalidate = null,
        Func<CancellationToken, Task<CapabilityOriginalCatalogueObservation>>? refresh = null)
    {
        var platform = CapabilityRegistryCatalog.CurrentPlatform;
        var policy = space?.Policy;
        var mayUseConnections = policy is null || policy.Context.WebAccess == SpaceWebAccessPolicy.Allowed &&
            !policy.DisabledCapabilityKinds.Contains(SpaceCapabilityKind.ConnectedApp) &&
            !policy.Capabilities.Any(row => row.Kind == SpaceCapabilityKind.ConnectedApp &&
                row.Override == SpaceCapabilityOverride.Disabled);
        // The caller supplies the active scope or authenticated participant
        // ceiling. Attaching a tool never changes this set.
        var candidates = available.Where(item => item.Key switch
        {
            "web-search" or "current-time" or "browser-use" or "tool-register" or
                "dulche-sandbox" or "dulche-ritz" or "blitz-surface" => true,
            _ when item.ImplementationKey.StartsWith(PluginToolRuntime.ImplementationKeyPrefix, StringComparison.Ordinal) =>
                policy?.DisabledCapabilityKinds.Contains(SpaceCapabilityKind.Plugin) != true,
            _ when mayUseConnections && original is { State: CapabilityOriginalCatalogueState.Available } =>
                item.ImplementationKey switch
                {
                    "connection.calendar" => true,
                    "connection.mcp" => policy is null || !policy.DisabledCapabilityKinds.Contains(SpaceCapabilityKind.Mcp)
                        && !policy.Capabilities.Any(row => row.Kind == SpaceCapabilityKind.Mcp &&
                            row.Override == SpaceCapabilityOverride.Disabled),
                    _ => false
                },
            _ => false
        }).ToHashSet();
        if (candidates.Count == 0 || RuntimeSafetyState.IsSafeMode || space?.CapturedContext is not null)
            return new(registry, platform, []);
        var catalogue = await CurrentCatalogueAsync(registry, platform, original, token).ConfigureAwait(false);
        var admitted = catalogue.Where(item => item.IsEnabled && item.IsAgentUsable && item.Platforms.HasFlag(platform) &&
            item.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired &&
            candidates.Contains(ActiveCapability.FromDefinition(item)) &&
            (item.IsBuiltIn
                ? CapabilityRegistryCatalog.BuiltIns.Any(builtIn => builtIn.Id == item.Id &&
                    builtIn.Key == item.Key && builtIn.ImplementationKey == item.ImplementationKey)
                : item.ImplementationKey.StartsWith(PluginToolRuntime.ImplementationKeyPrefix, StringComparison.Ordinal) ||
                    item.Key == ExternalConnectionNaming.CapabilityKey(item.Id) && item.ProviderId == "haven.connections"))
            .ToArray();
        if (admitted.GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() != 1))
            throw new InvalidOperationException("Multiple providers identify the same Chat tool. Refresh the capability list.");
        return new(registry, platform, admitted, revalidate, refresh, original?.Actor.ProfileId);
    }

    internal string? Profile => profile;

    internal IReadOnlyDictionary<string, Guid> FunctionOwners(ToolAvailabilityPlan plan,
        IReadOnlyList<OllamaToolDefinition> offered, IReadOnlyList<PluginToolBinding> plugins)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var tool in offered)
        {
            if (!plan.TryGetRuntime(tool.Name, out var runtime)) continue;
            var key = runtime switch
            {
                ToolRuntimeKind.NativeClock => "current-time",
                ToolRuntimeKind.Browser => tool.Name is "web_search" or "web_fetch" ? "web-search" : "browser-use",
                ToolRuntimeKind.Platform => PlatformToolRuntime.CapabilityFor(tool.Name),
                ToolRuntimeKind.Mcp => sources.FirstOrDefault(row => row.ImplementationKey == "connection.mcp" &&
                    tool.Name.StartsWith($"mcp_{row.Id:N}_", StringComparison.Ordinal))?.Key,
                ToolRuntimeKind.Calendar => sources.FirstOrDefault(row => row.ImplementationKey == "connection.calendar" &&
                    tool.Name.StartsWith($"calendar_{row.Id:N}_", StringComparison.Ordinal))?.Key,
                ToolRuntimeKind.Plugin => plugins.FirstOrDefault(row => row.Definition.Name == tool.Name)?.RegistryCapabilityKey,
                _ => null
            };
            if (key is not null && sources.FirstOrDefault(row => row.Key == key) is { } owner)
                result.Add(tool.Name, owner.Id);
        }
        return result;
    }

    // Apply model deny rules before constructing the register, provider
    // schemas or review prompt. This cannot widen the supplied intersection.
    internal static async Task<OllamaToolDefinition[]> RestrictOfferAsync(OllamaToolDefinition[] offered,
        ModelDescriptor model, Func<Task<ModelPermissionPolicy>> readPolicy)
    {
        if (!offered.Any(tool => ModelToolPermissionMap.Map(tool.Name) is not null)) return offered;
        var descriptor = ProviderModelDescriptor.FromRequestDescriptor(model);
        var policy = await readPolicy().ConfigureAwait(false);
        var permitted = offered.Where(tool => ModelToolPermissionMap.EvaluateHere(policy, descriptor, tool.Name).Allowed).ToArray();
        if (!permitted.Any(tool => tool.Name == "ritz_exec"))
            permitted = permitted.Where(tool => tool.Name != "blitz_invoke_ritz").ToArray();
        return permitted;
    }

    internal bool Offers(ToolRuntimeKind runtime, string name) => runtime switch
    {
        ToolRuntimeKind.NativeClock => name == NativeClock.ToolName && Has("current-time"),
        ToolRuntimeKind.Browser => name is "web_search" or "web_fetch" ? Has("web-search") : Has("browser-use"),
        ToolRuntimeKind.Platform => PlatformToolRuntime.CapabilityFor(name) is { } key && Has(key) &&
            (name != "blitz_invoke_ritz" || Has("dulche-ritz")),
        ToolRuntimeKind.Mcp => sources.Any(row => row.ImplementationKey == "connection.mcp"),
        ToolRuntimeKind.Calendar => sources.Any(row => row.ImplementationKey == "connection.calendar"),
        ToolRuntimeKind.Plugin => sources.Any(row => row.ImplementationKey.StartsWith(
            PluginToolRuntime.ImplementationKeyPrefix, StringComparison.Ordinal)),
        _ => false
    };

    private bool Has(string key) => sources.Any(row => row.IsBuiltIn && row.Key == key);

    /// <summary>Validate the whole typed batch before dispatching its first member.
    /// Provider text, repeated ids, unoffered names and partial batches cannot act.</summary>
    internal static OllamaToolResponse RequireOfferedResponse(OllamaToolResponse? response,
        IReadOnlyList<OllamaToolDefinition> offered, HashSet<string> issued, int remaining)
    {
        if (response?.EffectiveModel is not { } model || response.ToolCalls is null ||
            !model.Supports(ToolCapability.Tools) || response.ToolCalls.Count > remaining)
            throw new InvalidOperationException("The model did not return an eligible tool response within the action limit.");
        var verified = new List<OllamaToolCall>(response.ToolCalls.Count);
        foreach (var call in response.ToolCalls)
        {
            if (call is null || call.Arguments is null || string.IsNullOrWhiteSpace(call.Name) ||
                offered.FirstOrDefault(item => item.Name == call.Name) is not { } definition ||
                PlatformToolRuntime.CapabilityFor(call.Name) is not null && !PlatformToolRuntime.ArgumentsMatch(definition, call) ||
                call.Id is { } id && (string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.Trim() != id || id.Any(char.IsControl) || !issued.Add(id)))
                throw new InvalidDataException("The model returned a repeated, invalid or unrequested tool call.");
            var arguments = call.Arguments.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
            verified.Add(call with { Arguments = new System.Collections.ObjectModel.ReadOnlyDictionary<string,
                System.Text.Json.JsonElement>(arguments) });
        }
        return response with { ToolCalls = verified.AsReadOnly() };
    }

    private static Task<IReadOnlyList<CapabilityDefinition>> CurrentCatalogueAsync(CapabilityRegistryService registry,
        CapabilityPlatform platform, CapabilityOriginalCatalogueObservation? original, CancellationToken token)
    {
        if (original is null) return registry.DiscoverAsync(platform, token);
        token.ThrowIfCancellationRequested();
        if (!registry.IsIssuedOriginalCatalogue(original) || original.Platform != platform)
            throw new UnauthorizedAccessException("The current profile does not own these tool selections.");
        return Task.FromResult(original.Definitions);
    }

    internal async Task ValidateAsync(Conversation conversation, ChatMessage input,
        IConversationBranchInvocation? branch, CancellationToken token, CapabilityOriginalCatalogueObservation? original = null)
    {
        token.ThrowIfCancellationRequested();
        if (revalidateSource is not null) await revalidateSource(token).ConfigureAwait(false);
        if (RuntimeSafetyState.IsSafeMode || sources.Count == 0)
            throw new InvalidOperationException("Tools are no longer available for this message.");
        if (refresh is not null)
        {
            original = await refresh(token).ConfigureAwait(false);
            if (original.Actor.ProfileId != profile || original.State != CapabilityOriginalCatalogueState.Available)
                throw new UnauthorizedAccessException("The current profile or tool library changed before dispatch.");
        }
        var current = await CurrentCatalogueAsync(registry, platform, original, token).ConfigureAwait(false);
        if (sources.Any(source => !current.Contains(source)))
            throw new InvalidOperationException("The selected tools changed. Review the current tools and ask again.");
        if (!conversation.IsTemporary)
        {
            if (branch is not IConversationPendingInput pending)
                throw new InvalidOperationException("Chat cannot verify the original pending message.");
            await pending.ValidatePendingInputAsync(conversation, input, token).ConfigureAwait(false);
        }
    }
}
