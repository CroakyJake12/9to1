using System.Collections.Frozen;
using Haven.Application;
using Haven.Core;

namespace Dulche.Runtime;

/// <summary>Raw local transport only. Must be wrapped by the SAME existing
/// ManagedProviderDulcheAdapter before canonical dispatch. It never runs tools, selects a
/// fallback, or advertises a capability the held worker has not actually observed: Tools
/// appears only after the same-worker correlated probe, Vision only after the loaded
/// server's own modality report.</summary>
public sealed class BasaltRawModelProvider : IModelProvider, IAsyncDisposable, IOriginalInferenceEngineModelSource
{
    private readonly IBasaltNativeWorker _worker;
    private readonly ProviderModelDescriptor _model;

    public BasaltRawModelProvider(string sameConfiguredProviderId, IBasaltNativeWorker actualLoadedWorker,
        ProviderModelDescriptor originalDescriptor)
    {
        _worker = actualLoadedWorker ?? throw new ArgumentNullException(nameof(actualLoadedWorker));
        if (string.IsNullOrWhiteSpace(sameConfiguredProviderId) || originalDescriptor.ProviderId != sameConfiguredProviderId
            || !originalDescriptor.IsLocal || originalDescriptor.Name != _worker.Model.Model.ModelId
            || originalDescriptor.Model.Capabilities.Any(value => value is not (ToolCapability.Text or ToolCapability.Streaming or ToolCapability.Tools or ToolCapability.Vision))
            || originalDescriptor.Model.Supports(ToolCapability.Tools) && !_worker.OriginalStructuredToolsAvailable
            || originalDescriptor.Model.Supports(ToolCapability.Vision) && !_worker.SupportsVision
            || !originalDescriptor.Model.Supports(ToolCapability.Text)
            || !originalDescriptor.Model.Supports(ToolCapability.Streaming))
            throw new ArgumentException("The Basalt raw provider requires its SAME local model and actual observed capabilities.", nameof(originalDescriptor));
        Id = sameConfiguredProviderId;
        _model = originalDescriptor with
        {
            Model = originalDescriptor.Model with { Capabilities = originalDescriptor.Model.Capabilities.ToFrozenSet() },
        };
    }

    public string Id { get; }
    public string DisplayName => "Basalt (bundled Dulche engine)";
    public ModelProviderKind Kind => ModelProviderKind.OpenAICompatible;
    public bool IsLocal => true;
    public bool CanManageModels => false;

    internal bool OriginalStructuredToolsAvailable => _model.Supports(ToolCapability.Tools) && _worker.OriginalStructuredToolsAvailable;
    internal bool OriginalVisionAvailable => _model.Supports(ToolCapability.Vision) && _worker.SupportsVision;

    public Task<OperationResult<Unit>> ObserveOriginalInitializedModelAsync(ModelIdentity sameModel, CancellationToken cancellationToken)
        => _worker.ObserveOriginalInitializedModelAsync(sameModel, cancellationToken);

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken)
        => _worker.CheckOriginalHealthAsync(Id, cancellationToken);

    public async Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken)
    {
        if (!(await CheckHealthAsync(cancellationToken).ConfigureAwait(false)).IsHealthy) return [];
        var capabilities = _model.Model.Capabilities;
        if (_model.Supports(ToolCapability.Tools) && !_worker.OriginalStructuredToolsAvailable)
            capabilities = capabilities.Where(value => value != ToolCapability.Tools).ToFrozenSet();
        if (_model.Supports(ToolCapability.Vision) && !_worker.SupportsVision)
            capabilities = capabilities.Where(value => value != ToolCapability.Vision).ToFrozenSet();
        return [_model with { Model = _model.Model with { Capabilities = capabilities } }];
    }

    public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        => _worker.StreamOriginalAsync(request, cancellationToken);

    public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        => _worker.CompleteOriginalAsync(request, cancellationToken);

    public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken)
        => _worker.ToolsOriginalAsync(request, cancellationToken);

    public ValueTask DisposeAsync() => _worker.DisposeAsync();
}
