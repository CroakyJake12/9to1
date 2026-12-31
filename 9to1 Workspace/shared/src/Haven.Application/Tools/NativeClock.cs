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
    internal const string DisplayName = "Current time";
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
        var prior = SnapshotOffset(basis);
        if (prior >= 0) basis = basis[..prior];
        return basis + SnapshotStart + Serialize(Capture(trustedZone, clock)) + SnapshotEnd; // No model-written content is interpreted as a clock reading.
    }

    /// <summary>Keep model, tool and interaction instructions in the stable prefix.
    /// Only the exact trusted time suffix changes between requests.</summary>
    public static string BeforeSnapshot(string? prompt, string instruction)
    {
        var text = prompt ?? "";
        var offset = SnapshotOffset(text);
        return offset < 0 ? text + instruction : text.Insert(offset, instruction);
    }

    private static int SnapshotOffset(string basis)
    {
        var start = basis.LastIndexOf(SnapshotStart, StringComparison.Ordinal);
        if (start < 0 || !basis.EndsWith(SnapshotEnd, StringComparison.Ordinal)) return -1;
        var from = start + SnapshotStart.Length;
        var length = basis.Length - from - SnapshotEnd.Length;
        if (length < 0) return -1;
        var previous = basis.Substring(from, length);
        try
        {
            var prior = JsonSerializer.Deserialize<NativeClockSnapshot>(previous, Wire);
            if (prior is not null && Serialize(prior) == previous) return start;
        }
        catch (JsonException) { /* A non-owned suffix must stay intact. */ }
        return -1;
    }

    public static WorkspaceToolResult Execute(OllamaToolCall call, NativeClockZone? trustedZone = null,
        CancellationToken cancellationToken = default, TimeProvider? clock = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        if (!string.Equals(call.Name, ToolName, StringComparison.Ordinal) || call.Arguments.Count != 0)
        {
            const string refusal = "The native clock requires get_current_time with no arguments.";
            return new(new ToolActivity(Guid.NewGuid(), DisplayName, refusal, false,
                Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow), "Tool error: " + refusal);
        }
        var snapshot = Capture(trustedZone, clock);
        cancellationToken.ThrowIfCancellationRequested();
        return new(new ToolActivity(Guid.NewGuid(), DisplayName, "Observed the native clock.",
            true, Stopwatch.GetElapsedTime(started), snapshot.UtcInstant), Serialize(snapshot));
    }
}
