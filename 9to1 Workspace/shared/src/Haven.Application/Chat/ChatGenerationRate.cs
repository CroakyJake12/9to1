using System.Diagnostics;

namespace Haven.Application;

/// <summary>One response, including its own review turns. A provider retry
/// starts a new measurement. No request, text, or account information is kept.</summary>
public sealed class ChatGenerationRate
{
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
