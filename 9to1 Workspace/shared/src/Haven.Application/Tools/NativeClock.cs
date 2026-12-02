using System.Diagnostics;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>A timezone observation supplied by a trusted session/device or configured-user owner,
/// never by tool arguments or provider text. Missing authority is an explicit UTC fallback.</summary>
public enum NativeClockZoneSource { ConfiguredUser, AuthenticatedDevice }
public sealed record NativeClockZone(string IanaId, NativeClockZoneSource Source);

public sealed record NativeClockSnapshot(DateTimeOffset LocalDateTime, string Weekday,
    string IanaTimezone, DateTimeOffset UtcInstant, long UnixSeconds, string ClockSource,
    string TimezoneSource);

/// <summary>Shared native read-only clock. Each read observes exactly one wall-clock instant;
/// elapsed time is measured separately by the runtime's monotonic timers.</summary>
public static class NativeClock
{
    public const string ToolName = "get_current_time";
    private const string SnapshotStart = "\n\n[9to1 trusted current-time snapshot]\nSnapshot at request capture, not a live tool result. UTC fallback does not identify the user's timezone.\n";
    private const string SnapshotEnd = "\n[/9to1 trusted current-time snapshot]";
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static OllamaToolDefinition Definition()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");
        return new(ToolName, "Read the actual current instant and the trusted session timezone (or explicitly labeled UTC fallback). No arguments, location or external service.",
            new Dictionary<string, object>(StringComparer.Ordinal), [], schema.RootElement.Clone());
    }

    public static NativeClockSnapshot Capture(NativeClockZone? trustedZone = null, TimeProvider? clock = null)
    {
        var instant = (clock ?? TimeProvider.System).GetUtcNow().ToUniversalTime();
        var zone = TimeZoneInfo.Utc;
        var iana = "Etc/UTC";
        var source = "utc_fallback_missing_timezone";
        if (trustedZone is not null)
        {
            source = "utc_fallback_invalid_timezone";
            // Do not accept device paths, Windows IDs, arbitrary provider text or an unknown source.
            // UTC is a supported IANA alias; all other inputs must resolve as IANA IDs.
            var id = trustedZone.IanaId;
            if (Enum.IsDefined(trustedZone.Source) && !string.IsNullOrWhiteSpace(id) &&
                (id == "UTC" || id == "Etc/UTC" ||
                 TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _)))
            {
                try
                {
                    if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var resolved))
                    {
                        zone = resolved;
                        iana = id == "UTC" ? "Etc/UTC" : id;
                        source = trustedZone.Source == NativeClockZoneSource.ConfiguredUser
                            ? "configured_user_timezone" : "authenticated_device_timezone";
                    }
                }
                catch (InvalidTimeZoneException) { }
            }
        }
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return new(local, local.DayOfWeek.ToString(), iana, instant, instant.ToUnixTimeSeconds(),
            "system_utc_clock", source);
    }

    public static string Serialize(NativeClockSnapshot snapshot) => JsonSerializer.Serialize(snapshot, Wire);

    /// <summary>Append a fresh trusted snapshot before actual request capture. On a resumed
    /// request replace only our reserved, exact serialized suffix, not historical messages.
    /// The suffix is context, not an authorization or a live tool result.</summary>
    public static string WithFreshSnapshot(string? systemPrompt, NativeClockZone? trustedZone = null,
        TimeProvider? clock = null)
    {
        var basis = systemPrompt ?? "";
        var previousStart = basis.LastIndexOf(SnapshotStart, StringComparison.Ordinal);
        if (previousStart >= 0 && basis.EndsWith(SnapshotEnd, StringComparison.Ordinal))
        {
            var from = previousStart + SnapshotStart.Length;
            var length = basis.Length - from - SnapshotEnd.Length;
            if (length >= 0)
            {
                var previous = basis.Substring(from, length);
                try
                {
                    var prior = JsonSerializer.Deserialize<NativeClockSnapshot>(previous, Wire);
                    if (prior is not null && Serialize(prior) == previous)
                        basis = basis[..previousStart];
                }
                catch (JsonException) { /* Preserve non-owned system prompt text. */ }
            }
        }
        return basis + SnapshotStart + Serialize(Capture(trustedZone, clock)) + SnapshotEnd; // No model-written content is interpreted as a clock reading.
    }

    public static WorkspaceToolResult Execute(OllamaToolCall call, NativeClockZone? trustedZone = null,
        CancellationToken cancellationToken = default, TimeProvider? clock = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        if (!string.Equals(call.Name, ToolName, StringComparison.Ordinal) || call.Arguments.Count != 0)
        {
            const string refusal = "The native clock requires get_current_time with no arguments.";
            return new(new ToolActivity(Guid.NewGuid(), "Current time", refusal, false,
                Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow), "Tool error: " + refusal);
        }
        var snapshot = Capture(trustedZone, clock);
        cancellationToken.ThrowIfCancellationRequested();
        return new(new ToolActivity(Guid.NewGuid(), "Current time", "Observed the native clock.",
            true, Stopwatch.GetElapsedTime(started), snapshot.UtcInstant), Serialize(snapshot));
    }
}
