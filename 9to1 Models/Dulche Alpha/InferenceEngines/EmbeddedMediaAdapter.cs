using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Dulche.Runtime;

public sealed partial class DulcheRuntime
{
    /// <summary>In-process models use the same endpoint queue without opening a listening socket.</summary>
    public Task<OperationResult<DulcheEndpoint>> StartEmbeddedAsync(ModelIdentity model, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!_adapters.TryGetValue(model.ProviderId, out var adapter) || !adapter.IsLocal ||
            !adapter.Capabilities.Contains("embedded") || string.IsNullOrWhiteSpace(model.ArtifactRevision))
            return Task.FromResult(Failure<DulcheEndpoint>(DulcheErrorCode.ProviderUnavailable,
                "Choose an installed in-process model revision.", model.ProviderId));
        return StartCoreAsync(model.ProviderId, "embedded:" + model.StableKey, null, false, model, token);
    }
}

/// <summary>One local, revision-bound model endpoint. Large binary results and private input
/// stay with the requesting action. Dulche retains queue, timing, stop and outcome observations.</summary>
public abstract class EmbeddedMediaAdapter<TRequest, TOutput> : IDulcheAdapter, IAsyncDisposable
    where TRequest : class where TOutput : class
{
    private sealed class Submission(TRequest input)
    {
        public TRequest Input { get; } = input;
        public TOutput? Output { get; set; }
        public Exception? Failure { get; set; }
    }

    private readonly ConcurrentDictionary<string, Submission> _calls = new(StringComparer.Ordinal);
    private readonly DulcheRuntime _runtime;
    private readonly Lazy<Task<OperationResult<DulcheEndpoint>>> _start;
    private readonly object _gate = new();
    private Task? _retiring;
    public ModelIdentity Model { get; }
    public string ProviderId => Model.ProviderId;
    public string RuntimeVersion => "1.0.0";
    public bool IsLocal => true;
    public IReadOnlySet<string> Capabilities { get; }

    protected EmbeddedMediaAdapter(ModelIdentity model, string capability)
    {
        Model = model;
        Capabilities = new HashSet<string>(StringComparer.Ordinal) { "embedded", capability };
        _runtime = new([this], maximumQueueDepth: 4);
        _start = new(() => _runtime.StartEmbeddedAsync(Model, CancellationToken.None));
    }

    protected abstract Task<TOutput> RenderAsync(TRequest input, int seed, CancellationToken token);
    protected abstract bool IsInstalled { get; }

    protected async Task<TOutput> SubmitAsync(TRequest request, int seed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task<OperationResult<DulcheEndpoint>> start;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_retiring is not null, this);
            if (!IsInstalled) throw new InvalidOperationException("Download and verify this model before generating.");
            start = _start.Value;
        }
        var endpoint = (await start.WaitAsync(token).ConfigureAwait(false)).Value ??
            throw new InvalidOperationException("Dulche could not open the local media adapter.");
        var ticket = Guid.NewGuid().ToString("N");
        var call = new Submission(request);
        if (!_calls.TryAdd(ticket, call)) throw new InvalidOperationException("Duplicate media request.");
        try
        {
            var submission = _runtime.Submit(new DulcheRequest(ticket, Model: Model, Settings: new(Seed: seed),
                QueueTimeoutSeconds: 90, Budget: new(MaximumDurationSeconds: 240), ContextSensitivity: ContextSensitivity.Private),
                endpoint.EndpointId);
            var handle = submission.Value ?? throw new InvalidOperationException(submission.Error?.Message);
            try
            {
                DulcheResult result;
                try { result = await handle.AwaitResult(token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    await _runtime.StopResponseAsync(handle.RequestId, CancellationToken.None).ConfigureAwait(false);
                    await handle.AwaitResult(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                token.ThrowIfCancellationRequested();
                if (call.Failure is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                return result.Status == RequestState.Completed && call.Output is not null
                    ? call.Output : throw new InvalidOperationException("Local generation stopped before it produced a result.");
            }
            finally { _runtime.CloseSession(handle.SessionId); }
        }
        finally { _calls.TryRemove(ticket, out _); }
    }

    async IAsyncEnumerable<AdapterDelta> IDulcheAdapter.GenerateAsync(DulcheEndpoint endpoint, DulcheRequest request,
        string requestId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (endpoint.IsRemote || endpoint.Model != Model || request.Model != Model ||
            request.Input is null || !_calls.TryGetValue(request.Input, out var call) || request.Settings?.Seed is not int seed)
            throw new InvalidOperationException("Unknown local media request.");
        try
        {
            call.Output = await RenderAsync(call.Input, seed, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            call.Failure = error;
            throw;
        }
        yield return new(Type: "MediaReady", FinishReason: "completed");
    }

    private static ValueTask<OperationResult<Unit>> Result(bool ok) => ValueTask.FromResult(ok
        ? OperationResult<Unit>.Success(Unit.Value) : OperationResult<Unit>.Failure(new(
            DulcheErrorCode.UnsupportedCapability, "Unsupported operation for this local media model.", "media", false)));

    ValueTask<OperationResult<Unit>> IDulcheAdapter.StartAsync(DulcheEndpoint endpoint, CancellationToken token) =>
        Result(!endpoint.IsRemote && endpoint.Port is null && endpoint.Model == Model);
    ValueTask<OperationResult<Unit>> IDulcheAdapter.LoadModelAsync(DulcheEndpoint endpoint, ModelIdentity model,
        CancellationToken token) => Result(endpoint.Model == model && model == Model && IsInstalled);
    // StopResponse cancels the token passed to RenderAsync before this acknowledgement.
    ValueTask<OperationResult<Unit>> IDulcheAdapter.CancelAsync(DulcheEndpoint endpoint, string requestId, CancellationToken token) => Result(true);
    ValueTask<OperationResult<Unit>> IDulcheAdapter.StopAsync(DulcheEndpoint endpoint, CancellationToken token) => Result(true);
    ValueTask<OperationResult<Unit>> IDulcheAdapter.PauseAsync(DulcheEndpoint endpoint, string requestId, CancellationToken token) => Result(false);
    ValueTask<OperationResult<Unit>> IDulcheAdapter.ResumeAsync(DulcheEndpoint endpoint, string requestId, CancellationToken token) => Result(false);
    IAsyncEnumerable<AdapterDelta> IDulcheAdapter.ContinueWithToolResultAsync(DulcheEndpoint endpoint, DulcheRequest request,
        string requestId, ToolInvocationResult result, CancellationToken token) => throw new NotSupportedException("The model has no tool access.");
    ValueTask<RuntimeHealth> IDulcheAdapter.HealthAsync(DulcheEndpoint endpoint, CancellationToken token) =>
        ValueTask.FromResult(new RuntimeHealth(endpoint.EndpointId, IsInstalled ? endpoint.State : EndpointState.Failed,
            DateTimeOffset.UtcNow, IsInstalled ? null : "Model files unavailable.", Metric<double>.Na, Metric<double>.Na, Metric<double>.Na));

    public ValueTask DisposeAsync()
    {
        lock (_gate) return new ValueTask(_retiring ??= RetireAsync());
    }

    private async Task RetireAsync()
    {
        if (!_start.IsValueCreated) return;
        var endpoint = (await _start.Value.ConfigureAwait(false)).Value;
        if (endpoint is null) return;
        var result = await _runtime.StopEndpointAsync(endpoint.EndpointId).ConfigureAwait(false);
        if (!result.Succeeded) throw new InvalidOperationException("Dulche could not confirm local media shutdown.");
    }
}
