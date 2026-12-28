using Haven.Core;

namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private CapabilityRegistryService? _chatCapabilities;

    /// <summary>Bind the same current catalogue as the composer. This is discovery,
    /// not a grant. Plain original readers never receive a dispatch source.</summary>
    public void BindChatCapabilityRegistry(CapabilityRegistryService registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var previous = Interlocked.CompareExchange(ref _chatCapabilities, registry, null);
        if (previous is not null && !ReferenceEquals(previous, registry))
            throw new InvalidOperationException("The active Chat catalogue cannot be replaced.");
    }

    private static OllamaToolDefinition[] RestrictOriginalRequestToolDefinitions(
        IReadOnlyList<OllamaToolDefinition> sameFreshDefinitions, GenerationOptions? originalOptions)
    {
        var constraints = originalOptions?.RequestedToolSelectionConstraints;
        return constraints is null ? sameFreshDefinitions.ToArray() : sameFreshDefinitions
            .Where(definition => constraints.Allows(definition.Name)).ToArray();
    }
}
