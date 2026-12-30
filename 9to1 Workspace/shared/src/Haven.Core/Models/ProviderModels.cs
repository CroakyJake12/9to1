// Provider configuration, health, model descriptors, routing, and usage tracking.

using System.Text.Json.Serialization;

namespace Haven.Core;

/// <summary>
/// Lists the supported model provider kind values used to make state explicit and type-safe.
/// </summary>
public enum ModelProviderKind { Ollama = 0, OpenAI = 1, OpenAICompatible = 2, Anthropic = 3, Gemini = 4, OpenRouter = 5 }
/// <summary>
/// Lists the supported model routing mode values used to make state explicit and type-safe.
/// </summary>
public enum ModelRoutingMode { ManualFallback = 0, Automatic = 1 }
/// <summary>
/// Lists the supported usage measurement kind values used to make state explicit and type-safe.
/// </summary>
public enum UsageMeasurementKind { ProviderConfirmed = 0, LocallyCalculated = 1, Estimated = 2 }

/// <summary>
/// Opaque generation of one protected provider slot. This is an identifier, never credential
/// material, proof of storage, or permission. An authorised owner must not reuse a generation.
/// </summary>
public sealed record ProviderCredentialSlotId(string ProviderId, Guid Version)
{
    public bool IsCanonical() => Version != Guid.Empty && ProviderId is { Length: > 0 and <= 80 }
        && ProviderId.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.');
}

/// <summary>
/// An already-disabled remote provider's pending, non-active metadata reference. It cannot
/// authorize a provider, indicate key presence, or represent an admitted transport.
/// </summary>
public sealed record PendingProviderCredentialBinding(Guid OperationId, string OwnerProfileId, ProviderCredentialSlotId Slot);

/// <summary>
/// Represents provider configuration and keeps its related state and behavior together.
/// </summary>
public sealed record ProviderConfiguration(string Id, ModelProviderKind Kind, string DisplayName, string Endpoint, bool IsEnabled, bool IsLocal, bool AllowCloudFallback, IReadOnlyDictionary<string, string> Metadata, DateTimeOffset UpdatedAt)
{
    // Keep existing maintained rows/defaults byte-compatible when no pending reference exists.
    // Presence is a disabled-only preparation state, not a usable credential configuration.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingProviderCredentialBinding? PendingCredential { get; init; }

    /// <summary>
    /// Performs the local ollama step owned by this component.
    /// </summary>
    public static ProviderConfiguration LocalOllama(string endpoint) => new("ollama", ModelProviderKind.Ollama, "Ollama", endpoint, true, true, false, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), DateTimeOffset.UtcNow);
}

/// <summary>
/// Represents provider health status and keeps its related state and behavior together.
/// </summary>
public sealed record ProviderHealthStatus(string ProviderId, bool IsHealthy, string Message, TimeSpan Latency, DateTimeOffset CheckedAt);

/// <summary>
/// Represents provider model descriptor and keeps its related state and behavior together.
/// </summary>
public sealed record ProviderModelDescriptor(string ProviderId, bool IsLocal, ModelDescriptor Model, int? ContextWindow = null, string? DisplayName = null)
{
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => Model.Name;
    /// <summary>
    /// Gets or updates key, the bindable or domain state represented by this property.
    /// </summary>
    public string Key => $"{ProviderId}:{Model.Name}";

    /// <summary>Native tags can contain a colon. Only the registry decides
    /// whether a name is a route. Historical Ollama names remain unqualified.</summary>
    public static string RequestNameFor(string providerId, string modelId) =>
        providerId.Equals("ollama", StringComparison.OrdinalIgnoreCase) ? modelId : $"{providerId}:{modelId}";

    [System.Text.Json.Serialization.JsonIgnore]
    public string RequestName => RequestNameFor(ProviderId, Name);

    /// <summary>Prefer an exact qualified key. A native ID is usable only
    /// when it identifies one catalogue row. Labels never select a provider.</summary>
    public static ProviderModelDescriptor? FindUnique(IEnumerable<ProviderModelDescriptor> models, string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var key = requested.Trim();
        var exact = models.Where(row => row.Key == key || row.RequestName == key).Take(2).ToArray();
        if (exact.Length > 0) return exact.Length == 1 ? exact[0] : null;
        var bare = models.Where(row => row.Name == key).Take(2).ToArray();
        return bare.Length == 1 ? bare[0] : null;
    }

    /// <summary>Project the native catalogue row for Chat exactly once. Keep
    /// the native ID, locality and provider independent from the display label.</summary>
    public ModelDescriptor ToRequestDescriptor() => Model with
    {
        Name = RequestName, DisplayName = Label, ProviderIdentity = new(ProviderId, Name, IsLocal),
        ReportedContextWindow = ContextWindow ?? Model.ReportedContextWindow,
        Family = string.IsNullOrWhiteSpace(Model.Family) ? ProviderId : Model.Family
    };

    /// <summary>Do not split a native ID at a colon to infer a provider or
    /// locality. Tool policy uses the same identity as the selected route.</summary>
    public static ProviderModelDescriptor FromRequestDescriptor(ModelDescriptor request)
    {
        if (request.ProviderIdentity is not { } identity || string.IsNullOrWhiteSpace(identity.ProviderId) ||
            string.IsNullOrWhiteSpace(identity.ModelId) ||
            request.Name != RequestNameFor(identity.ProviderId, identity.ModelId))
            throw new InvalidOperationException("Choose a current model before requesting an action.");
        return new(identity.ProviderId, identity.IsLocal, request with { Name = identity.ModelId },
            request.ReportedContextWindow, request.DisplayName);
    }

    /// <summary>
    /// Gets or updates label, the bindable or domain state represented by this property.
    /// </summary>
    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Model.Label : DisplayName;
    /// <summary>
    /// Gets or updates capabilities, the bindable or domain state represented by this property.
    /// </summary>
    public IReadOnlySet<ToolCapability> Capabilities => Model.Capabilities;
    /// <summary>
    /// Performs the supports step owned by this component.
    /// </summary>
    public bool Supports(ToolCapability capability) => Model.Supports(capability);
    /// <summary>
    /// Performs the matches step owned by this component.
    /// </summary>
    public bool Matches(string? value) => !string.IsNullOrWhiteSpace(value) && (Name.Equals(value, StringComparison.OrdinalIgnoreCase) || Key.Equals(value, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Represents model routing policy and keeps its related state and behavior together.
/// </summary>
public sealed record ModelRoutingPolicy(ModelRoutingMode Mode, bool PreferLocal, bool AllowCloud, IReadOnlyList<string> PreferredModelKeys, bool AllowFallback = true);
/// <summary>
/// Represents model routing request and keeps its related state and behavior together.
/// </summary>
public sealed record ModelRoutingRequest(ProviderModelDescriptor? SelectedModel, IReadOnlySet<ToolCapability> RequiredCapabilities, ModelRoutingPolicy Policy);
/// <summary>
/// Represents model routing decision and keeps its related state and behavior together.
/// </summary>
public sealed record ModelRoutingDecision(ProviderModelDescriptor Model, string Reason, bool UsedFallback);
/// <summary>
/// Represents model usage record and keeps its related state and behavior together.
/// </summary>
public sealed record ModelUsageRecord(string ProviderId, string ModelName, long? InputTokens, long? OutputTokens, long? CachedTokens, long? ReasoningTokens, decimal? Cost, string? Currency, UsageMeasurementKind Measurement, TimeSpan Latency, DateTimeOffset RecordedAt);
