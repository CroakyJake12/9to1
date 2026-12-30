/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/ModelProviderAbstractions.cs, in the Application layer, which coordinates use cases through abstractions without owning platform details.
 * What: This file owns IProviderModelClient, IModelProvider, IModelProviderRegistry, IModelRouter, IProviderConfigurationStore, IProviderSecretStore. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The implementation depends on interfaces so policy remains testable and platform-specific details can be replaced.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Core;

namespace Haven.Application;

/// <summary>
/// The compatibility model client used by user-facing surfaces that must see both
/// first-class local Ollama models and provider-qualified remote models.
/// </summary>
public interface IProviderModelClient : IOllamaClient
{
}

/// <summary>Perform discovery only against the named, currently eligible provider.
/// A restricted Space must not enumerate excluded providers and filter them later.</summary>
public interface IProviderScopedModelInventory
{
    Task<IReadOnlyList<ModelDescriptor>> GetProviderModelsAsync(string providerId, CancellationToken token);
}

/// <summary>
/// Defines the model provider contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IModelProvider
{
    string Id { get; }
    string DisplayName { get; }
    ModelProviderKind Kind { get; }
    bool IsLocal { get; }
    bool CanManageModels { get; }
    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken);
    IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken);
    Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken);
    Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken);
    Task PullModelAsync(string model, IProgress<double>? progress, CancellationToken cancellationToken) => Task.FromException(new NotSupportedException($"{DisplayName} does not support installing models."));
    Task DeleteModelAsync(string model, CancellationToken cancellationToken) => Task.FromException(new NotSupportedException($"{DisplayName} does not support removing models."));
}

/// <summary>Optional capability port implemented by a provider whose wire protocol carries the exact
/// advertised named-reasoning id verbatim (never guessed, mapped to an enum, or ignored). A provider
/// that does not implement this is unsupported for explicit named reasoning: callers return a typed
/// <see cref="DulcheErrorCode.UnsupportedCapability"/> BEFORE invoking it. Ordinary/no-explicit
/// reasoning generation never requires this port.</summary>
public interface INamedReasoningProvider : IModelProvider
{
    /// <summary>Streams a chat response carrying the exact named-reasoning id on the wire.</summary>
    IAsyncEnumerable<string> StreamChatWithReasoningAsync(OllamaChatRequest request, string reasoningId, CancellationToken cancellationToken);

    /// <summary>Executes a typed tool turn carrying the exact named-reasoning id on the wire.</summary>
    Task<OllamaToolResponse> ChatWithToolsWithReasoningAsync(OllamaToolRequest request, string reasoningId, CancellationToken cancellationToken);
}

/// <summary>Raised when an explicit named-reasoning selection cannot reach a provider/transport that
/// can carry the exact advertised id unchanged (non-advertised/non-member id, or a provider without a
/// faithful adapter). It is raised BEFORE any provider invocation — never a guessed enum, an ignored
/// request field, or a silent Medium substitute. Derives from <see cref="InvalidOperationException"/>
/// so existing callers that surface stream/operation failures keep working.</summary>
public sealed class UnsupportedCapabilityException(string message, string? target = null, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    /// <summary>The selected reasoning id (or other affected target) that is unsupported, if known.</summary>
    public string? Target { get; } = target;
}

/// <summary>
/// Defines the model provider registry contract so callers depend on a capability rather than one implementation.
/// </summary>
public sealed record ModelCataloguePolicy(bool AllowLocal = true, bool AllowRemote = true,
    IReadOnlySet<string>? AllowedProviderIds = null)
{
    // Shared projection of already-observed metadata, not provider selection,
    // catalogue execution, current authority or permission. Consumers continue
    // to enumerate this within their existing original callback/try scopes.
    internal IEnumerable<ProviderModelDescriptor> ProjectObservedRows(IModelProvider provider,
        IReadOnlyList<ProviderModelDescriptor> observed) =>
        observed.Where(model => model.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase) &&
            (model.IsLocal && provider.IsLocal ? AllowLocal : AllowRemote))
            .Select(model => provider.IsLocal ? model : model with { IsLocal = false });

    internal static ProviderModelDescriptor[] FirstObservedByKey(IEnumerable<ProviderModelDescriptor> models) =>
        models.GroupBy(model => model.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
}

public interface IModelProviderRegistry
{
    IReadOnlyList<IModelProvider> Providers { get; }
    IModelProvider? Find(string providerId);
    IModelProvider GetRequired(string providerId);
    Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken);
    async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(ModelCataloguePolicy policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);
        cancellationToken.ThrowIfCancellationRequested();
        var models = new List<ProviderModelDescriptor>();
        foreach (var provider in Providers.Where(p => (p.IsLocal ? policy.AllowLocal : policy.AllowRemote) &&
            (policy.AllowedProviderIds is null || policy.AllowedProviderIds.Contains(p.Id))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                models.AddRange(policy.ProjectObservedRows(provider,
                    await provider.GetModelsAsync(cancellationToken).ConfigureAwait(false)));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException) { }
        }
        return ModelCataloguePolicy.FirstObservedByKey(models);
    }
}

/// <summary>
/// Defines the model router contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IModelRouter
{
    Task<ModelRoutingDecision> RouteAsync(ModelRoutingRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the provider configuration store contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IProviderConfigurationStore
{
    Task<IReadOnlyList<ProviderConfiguration>> GetAllAsync(CancellationToken cancellationToken);
    Task<ProviderConfiguration?> GetAsync(string providerId, CancellationToken cancellationToken);
    Task UpsertAsync(ProviderConfiguration configuration, CancellationToken cancellationToken);
    Task DeleteAsync(string providerId, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the provider secret store contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IProviderSecretStore
{
    Task SetAsync(string providerId, string secretName, string secret, CancellationToken cancellationToken);
    Task<string?> GetAsync(string providerId, string secretName, CancellationToken cancellationToken);
    Task DeleteAsync(string providerId, string secretName, CancellationToken cancellationToken);
}

/// <summary>Platform registration for Android's non-exportable Keystore-backed
/// provider store. Only the Android composition root supplies this capability.</summary>
public interface IAndroidKeystoreProviderSecretStore : IProviderSecretStore { }
