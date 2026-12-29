using System.Text.Json.Serialization;
using Haven.Core;
namespace Haven.Application;

/// <summary>Historical membership of the actual configuration captured by the original
/// permission issuer. This is neither a current lease/permission nor the later wire configuration.</summary>
public sealed class TaskRunOriginalIssuedRouteConfiguration
{
    internal TaskRunOriginalIssuedRouteConfiguration(TaskRunAttemptAdmission admission, ProviderConfiguration configuration,
        ProviderConfigurationSnapshot? providerStoreSnapshot = null)
    {
        if (providerStoreSnapshot is not null && (!ReferenceEquals(providerStoreSnapshot.Configuration, configuration) ||
            providerStoreSnapshot.ProviderId != configuration.Id))
            throw new InvalidOperationException("A historical provider-store observation must retain the SAME original route configuration.");
        OriginalAdmission = admission;
        OriginalCapturedConfiguration = configuration;
        OriginalCapturedProviderStoreSnapshot = providerStoreSnapshot;
    }
    [JsonIgnore] internal TaskRunAttemptAdmission OriginalAdmission { get; }
    [JsonIgnore] internal ProviderConfiguration OriginalCapturedConfiguration { get; }
    [JsonIgnore] internal ProviderConfigurationSnapshot? OriginalCapturedProviderStoreSnapshot { get; }
    /// <summary>The optional exact original provider metadata observation, not a current lease,
    /// key, authorization, physical pin or assertion about a later wire configuration.</summary>
    [JsonIgnore] public ProviderConfigurationRevision? ObservedProviderStoreRevision => OriginalCapturedProviderStoreSnapshot?.Revision;
    public Guid TaskId => OriginalAdmission.Snapshot.TaskId;
    public Guid ExecutionId => OriginalAdmission.Snapshot.ExecutionId;
    public Guid AttemptId => OriginalAdmission.AttemptId;
    public string ProviderId => OriginalCapturedConfiguration.Id;
    public ModelProviderKind ProviderKind => OriginalCapturedConfiguration.Kind;
}
public interface ITaskRunOriginalIssuedRouteConfigurationSource
{
    TaskRunOriginalIssuedRouteConfiguration? TryObserveOriginalIssuedRouteConfiguration(TaskRunAttemptAdmission sameAdmission);
    bool IsIssuedOriginalRouteConfiguration(TaskRunOriginalIssuedRouteConfiguration sameObservation, TaskRunAttemptAdmission sameAdmission);
}
