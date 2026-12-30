using Haven.Core;

namespace HavenOS.Apps.Assistants.Contracts;

/// <summary>Pure selection over the current Home catalogue, shared by Assistants
/// and Chat. Saved preferences never constitute a grant to execute a capability.</summary>
public sealed record AssistantCapabilityPreferences(
    IReadOnlyList<CapabilityDefinition> Requested, IReadOnlyList<AssistantCapabilityObservation> Observations, bool Inherited)
{
    internal const int MaximumCatalogueEntries = 1024;

    public static bool PublicChatRead(CapabilityDefinition row) =>
        row.IsBuiltIn && row.IsEnabled && row.IsAgentUsable && row.RiskClass == CapabilityRiskClass.ReadOnly &&
        row.Key is "web-search" or "current-time";

    public static AssistantCapabilityPreferences Resolve(AssistantConfiguration configuration,
        IReadOnlyList<CapabilityDefinition> catalogue)
    {
        if (catalogue.Count > MaximumCatalogueEntries)
            throw new AssistantCommandRefusedException("The current capability catalogue exceeds its bounded presentation size.");
        var requested = new List<CapabilityDefinition>(); var observations = new List<AssistantCapabilityObservation>();
        foreach (var id in configuration.ToolIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var matches = catalogue.Where(value => value.Key.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                Guid.TryParse(id, out var actualId) && value.Id == actualId).ToArray();
            AddRequested(id, matches, requested, observations);
        }
        foreach (var id in configuration.ConnectedAppIds.Distinct(StringComparer.OrdinalIgnoreCase))
            AddRequested(id, catalogue.Where(value => !value.IsBuiltIn &&
                (value.Key.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                 Guid.TryParse(id, out var actualId) && value.Id == actualId ||
                 value.ProviderId.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                 value.OwnerAppKey.Equals(id, StringComparison.OrdinalIgnoreCase))).ToArray(), requested, observations);
        if (configuration.ComputerUseRequested && !requested.Any(value => value.Key == "computer-device-use"))
            AddRequested("computer-device-use", catalogue.Where(value => value.Key == "computer-device-use").ToArray(), requested, observations);
        var preferences = configuration.Setup;
        preferences?.Validate();
        var inherited = preferences is { Integrations: AssistantIntegrationMode.Inherit or AssistantIntegrationMode.Blocklist };
        if (inherited)
        {
            // Use only capabilities issued by this actor's current catalogue.
            // An unavailable optional integration must not block unrelated work.
            requested.Clear();
            observations.Clear();
            requested.AddRange(catalogue.Where(item => item.IsEnabled && item.IsAgentUsable &&
                item.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired &&
                item.Key != "computer-device-use" &&
                (preferences!.Integrations != AssistantIntegrationMode.Blocklist || !preferences.Exclusions.Contains(item.Id))));
        }
        if (preferences is { AllowMesh: false }) requested.RemoveAll(AssistantSetup.UsesMesh);
        var definitions = requested.DistinctBy(value => value.Id).ToArray();
        return new(Array.AsReadOnly(definitions), observations.AsReadOnly(), inherited);
    }

    private static void AddRequested(string savedId, CapabilityDefinition[] matches,
        List<CapabilityDefinition> selected, List<AssistantCapabilityObservation> observations)
    {
        if (matches.Length == 0)
            observations.Add(new(savedId, AssistantSupportState.NotConfigured, "The current owning catalogue did not observe this saved selection."));
        else selected.AddRange(matches);
    }
}
