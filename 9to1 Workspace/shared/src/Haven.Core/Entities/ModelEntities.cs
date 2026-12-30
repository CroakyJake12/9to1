namespace Haven.Core;

/// <summary>Typed identity and locality retained from the admitted provider catalogue.
/// Human-readable labels never determine dispatch identity or whether a model is remote.</summary>
public sealed record ModelProviderIdentity(string ProviderId, string ModelId, bool IsLocal);

public enum ModelEvidenceSource { Unknown, Runtime, Probed, Provider, Estimated, UserOverride }

/// <summary>One exact route in a local model profile. Null means automatic.
/// A user capability preference is never a tool permission or a model grant.</summary>
public sealed record ModelCapabilityPreference(string Route, bool? Tools, bool? Vision)
{
    public bool IsValid() => Route is { Length: 64 } && Route.All(char.IsAsciiHexDigit) &&
        (Tools.HasValue || Vision.HasValue);
}

/// <summary>Observed on the actual registered model row. A configured
/// assignment and a loaded instance are distinct states.</summary>
public sealed record ModelRuntimeAssignment(string Engine, string? Device, bool Loaded, bool FixedEngine);

/// <summary>Source tags describe a capability observation, not a tool or device permission.</summary>
public sealed record ModelCapabilityEvidence(
    ModelEvidenceSource Context, ModelEvidenceSource Tools, ModelEvidenceSource Vision,
    int? LoadedContext = null, int? TrainedContext = null, bool? ToolFormatAccepted = null)
{
    public string? Route { get; init; }
    public ModelRuntimeAssignment? Assignment { get; init; }
    /// <summary>True only for an adapter that can encode the numeric setting.</summary>
    public bool CanRequestRepetitionPenalty { get; init; }
    /// <summary>The adapter encodes a context allocation from the shared local effort profile.</summary>
    public bool UsesEffortContext { get; init; }
    public bool? DetectedTools { get; init; }
    public bool? DetectedVision { get; init; }
    public ModelEvidenceSource DetectedToolSource { get; init; }
    public ModelEvidenceSource DetectedVisionSource { get; init; }

    public static string Label(ModelEvidenceSource source) => source switch
    {
        ModelEvidenceSource.UserOverride => "User Override",
        ModelEvidenceSource.Unknown => "Unknown",
        _ => source.ToString()
    };
}

/// <summary>
/// Represents a model descriptor.
/// </summary>
public sealed record ModelDescriptor(
    string Name,
    long SizeBytes,
    string Family,
    string ParameterSize,
    string Quantization,
    IReadOnlySet<ToolCapability> Capabilities,
    DateTimeOffset ModifiedAt)
{
    /// <summary>The provider's human-readable catalogue label. Name remains the exact
    /// dispatch identity; presentation never rewrites a request or saved selection.</summary>
    public string? DisplayName { get; init; }
    public ModelProviderIdentity? ProviderIdentity { get; init; }
    public int? ReportedContextWindow { get; init; }
    public ModelCapabilityEvidence? Evidence { get; init; }
    public int? InitialCloudBudget { get; init; }
    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;

    /// <summary>
    /// Checks whether the model supports a capability.
    /// </summary>
    public bool Supports(ToolCapability capability) => Capabilities.Contains(capability);
    /// <summary>
    /// Human-readable size label.
    /// </summary>
    public string SizeLabel => FormatBytes(SizeBytes);
    /// <summary>
    /// Estimated RAM label.
    /// </summary>
    public string EstimatedRamLabel => $"Approx. {FormatBytes((long)(SizeBytes * 1.25))} RAM";

    /// <summary>
    /// Formats bytes into a human-readable string.
    /// </summary>
    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }
}

/// <summary>
/// A capability registered for discovery during one model turn. Registration
/// makes it discoverable; permission policy and runtime availability still
/// decide whether any concrete tool may execute.
/// </summary>
public sealed record ActiveCapability(
    string Key,
    string Name,
    string IconKey,
    string Instructions,
    string ImplementationKey,
    string OwnerAppKey)
{
    public static ActiveCapability FromDefinition(CapabilityDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new(
            definition.Key,
            definition.Name,
            definition.IconKey,
            definition.Instructions,
            definition.ImplementationKey,
            definition.OwnerAppKey);
    }

}
/// <summary>
/// Represents an active prompt.
/// </summary>
public sealed record ActivePrompt(string Name, string IconKey, bool Persists, string Instructions = "");

/// <summary>
/// Represents a capability requirement.
/// </summary>
public sealed record CapabilityRequirement(ToolCapability Capability, string Reason);

/// <summary>
/// Represents a capability preflight result.
/// </summary>
public sealed record CapabilityPreflightResult(
    bool IsCompatible,
    IReadOnlyList<CapabilityRequirement> Requirements,
    IReadOnlyList<CapabilityRequirement> Missing,
    ModelDescriptor? SuggestedModel)
{
    /// <summary>
    /// Creates a compatible result.
    /// </summary>
    public static CapabilityPreflightResult Compatible(IReadOnlyList<CapabilityRequirement> requirements) =>
        new(true, requirements, Array.Empty<CapabilityRequirement>(), null);
}

/// <summary>
/// Represents tool activity.
/// </summary>
public sealed record ToolActivity(
    Guid Id,
    string Title,
    string Detail,
    bool Succeeded,
    TimeSpan Duration,
    DateTimeOffset Timestamp,
    int LinesAdded = 0,
    int LinesRemoved = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRunning { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WasStopped { get; init; }
    public int? ExitCode { get; init; }
    public string? OutputExcerpt { get; init; }
    public string? ArtifactPath { get; init; }
    public string? PermissionBasis { get; init; }
    public string? ArgumentSummary { get; init; }

    /// <summary>Exact owning-dispatch facts. Null denotes an unsupported legacy observation.</summary>
    public IReadOnlyList<ToolInvocationEvidence>? InvocationEvidence { get; init; }
    /// <summary>Registered continuations may invoke again after the enclosing chat stream finishes.</summary>
    public bool HasDeferredInvocations { get; init; }
}
