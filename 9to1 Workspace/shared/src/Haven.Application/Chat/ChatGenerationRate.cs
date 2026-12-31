using System.Diagnostics;
using Haven.Core;

namespace Haven.Application;

/// <summary>One response, including its own review turns. A provider retry
/// starts a new measurement. No request, text, or account information is kept.</summary>
public sealed class ChatGenerationRate
{
    // One in-memory observation for this reply. A stored assistant row can
    // also be a limit notice, partial response or cancelled review. It cannot
    // authorise the next turn. An unknown or changed route always parks it.
    private readonly object _finishGate = new();
    private ModelProviderIdentity? _route;
    private bool _stoppedNormally, _needsReview;
    internal ModelProviderIdentity? ConfirmedFinish
    {
        get { lock (_finishGate) return _stoppedNormally && !_needsReview ? _route : null; }
    }

    /// <summary>True only when the public stream ended normally on the
    /// requested provider and model, with no unknown or changed route.</summary>
    public bool ConfirmsFinish(ModelProviderIdentity expected) =>
        expected is not null && ConfirmedFinish == expected;

    public void ObserveProviderAttempt(ProviderModelDescriptor? selected)
    {
        lock (_finishGate)
        {
            _stoppedNormally = false;
            if (selected is null) { _needsReview = true; return; }
            var identity = new ModelProviderIdentity(selected.ProviderId, selected.Name, selected.IsLocal);
            if (_route is not null && _route != identity) _needsReview = true;
            _route = identity;
        }
    }

    public void ObserveTextFinish(bool stoppedNormally)
    {
        lock (_finishGate)
        {
            if (!stoppedNormally || _stoppedNormally) _needsReview = true;
            _stoppedNormally = stoppedNormally;
        }
    }

    private ChatContextUsage? _context;
    public ChatContextUsage? Context => Volatile.Read(ref _context);
    private long _publicBytes;
    internal void SetContext(ChatContextUsage value)
    {
        Interlocked.Exchange(ref _publicBytes, 0);
        Volatile.Write(ref _context, value);
    }

    // Estimates use byte length, never a one-chunk/one-token assumption.
    // A late reader cannot overwrite a newer provider-confirmed measurement.
    public void ObservePublicOutput(string? text)
    {
        if (string.IsNullOrEmpty(text) || Context is not { Estimated: true } basis) return;
        var bytes = Interlocked.Add(ref _publicBytes, System.Text.Encoding.UTF8.GetByteCount(text));
        var next = basis with { Output = (int)Math.Min(int.MaxValue, (bytes + 2) / 3) };
        Interlocked.CompareExchange(ref _context, next, basis);
    }

    public void ObserveUsage(long? input, long? output)
    {
        if (Context is not { } current || input is not (> 0 and <= int.MaxValue)) return;
        Volatile.Write(ref _context, current with
        {
            Input = (int)input,
            Output = (int)Math.Clamp(output ?? current.Output, 0, int.MaxValue),
            Estimated = output is null
        });
    }

    private long _started;
    private double? _reported;
    public double? TokensPerSecond { get; private set; }

    public void Start()
    {
        _started = Stopwatch.GetTimestamp();
        _reported = TokensPerSecond = null;
    }

    public void Observe(double? reportedRate, long? outputTokens)
    {
        if (reportedRate is > 0 and < 1_000_000) _reported = reportedRate;
        if (_reported != null) { TokensPerSecond = _reported; return; }
        if (_started == 0 || outputTokens is not (> 0 and <= int.MaxValue)) return;
        // When the provider gives only token usage, measure the entire call,
        // including initial latency. Never equate a stream chunk with a token.
        var seconds = Stopwatch.GetElapsedTime(_started).TotalSeconds;
        if (seconds > 0 && outputTokens.Value / seconds is > 0 and < 1_000_000)
            TokensPerSecond = outputTokens.Value / seconds;
    }
}
