using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Core.Tests;

public sealed class NativeClockTests
{
    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public DateTimeOffset Instant { get; set; } = instant;
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow() { Reads++; return Instant; }
    }

    [Theory]
    [InlineData("2026-03-29T00:59:59Z", 0, 0)]
    [InlineData("2026-03-29T01:00:00Z", 1, 2)]
    [InlineData("2026-10-25T00:59:59Z", 1, 1)]
    [InlineData("2026-10-25T01:00:00Z", 0, 1)]
    public void LondonDstUsesOneCoherentInstant(string instant, int offset, int hour)
    {
        var clock = new Clock(DateTimeOffset.Parse(instant));
        var result = NativeClock.Capture(new("Europe/London", NativeClockZoneSource.ConfiguredUser), clock);
        Assert.Equal(1, clock.Reads);
        Assert.Equal(TimeSpan.FromHours(offset), result.LocalDateTime.Offset);
        Assert.Equal(hour, result.LocalDateTime.Hour);
        Assert.Equal("Sunday", result.Weekday);
        Assert.Equal("Europe/London", result.IanaTimezone);
        Assert.Equal("configured_user_timezone", result.TimezoneSource);
        Assert.Equal(clock.Instant.ToUnixTimeSeconds(), result.UnixSeconds);
        Assert.Equal(result.UtcInstant, result.LocalDateTime.ToUniversalTime());
    }

    [Fact]
    public void MissingAndInvalidZoneUseExplicitUtcFallback()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-11-29T18:00:00Z"));
        Assert.Equal("utc_fallback_missing_timezone", NativeClock.Capture(clock: clock).TimezoneSource);
        foreach (var id in new[] { "not/a/zone", "/etc/localtime", "GMT Standard Time", "" })
        {
            var result = NativeClock.Capture(new(id, NativeClockZoneSource.AuthenticatedDevice), clock);
            Assert.Equal("utc_fallback_invalid_timezone", result.TimezoneSource);
            Assert.Equal("Etc/UTC", result.IanaTimezone);
            Assert.Equal(TimeSpan.Zero, result.LocalDateTime.Offset);
        }
        Assert.Equal("utc_fallback_invalid_timezone", NativeClock.Capture(new("Europe/London", (NativeClockZoneSource)99), clock).TimezoneSource);
    }

    [Fact]
    public void IndependentSessionsKeepTheirOwnTimezoneAndWeekday()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-11-29T23:30:00Z"));
        var tokyo = NativeClock.Capture(new("Asia/Tokyo", NativeClockZoneSource.AuthenticatedDevice), clock);
        var london = NativeClock.Capture(new("Europe/London", NativeClockZoneSource.ConfiguredUser), clock);
        Assert.Equal("Monday", tokyo.Weekday);
        Assert.Equal("Sunday", london.Weekday);
        Assert.Equal("authenticated_device_timezone", tokyo.TimezoneSource);
        Assert.Equal(tokyo.UtcInstant, london.UtcInstant);
        Assert.Equal("Etc/UTC", NativeClock.Capture(clock: clock).IanaTimezone);
    }

    [Fact]
    public void ResumeRefreshesSnapshotRatherThanAccumulatingHistory()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-11-29T18:00:00Z"));
        var first = NativeClock.WithFreshSnapshot("Keep original objective.", clock: clock);
        clock.Instant = clock.Instant.AddSeconds(30);
        var second = NativeClock.WithFreshSnapshot(first, clock: clock);
        Assert.StartsWith("Keep original objective.", second);
        Assert.Contains("18:00:30", second);
        Assert.DoesNotContain("18:00:00", second);
        Assert.Equal(2, clock.Reads);
        Assert.Equal(1, second.Split("[9to1 trusted current-time snapshot]").Length - 1);
        Assert.Contains("not a live tool result", second);
        Assert.StartsWith("unrelated", NativeClock.WithFreshSnapshot("unrelated", clock: clock));
    }

    [Fact]
    public void PlannerRegistersOnlyOptedInClockAndDispatchReadsLiveTime()
    {
        var context = new ToolAvailabilityContext(HavenMode.Chat, null, [], PermissionMode.Ask,
            PermissionMode.Ask, PermissionMode.Ask, false, false, false, false);
        var sources = new ToolDefinitionSources([], [], [], [], [], []);
        var planner = new ToolAvailabilityPlanner();
        Assert.False(planner.Create(context, sources).TryGetRuntime(NativeClock.ToolName, out _));
        var plan = planner.Create(context with { NativeClockAvailable = true }, sources);
        Assert.True(plan.TryGetRuntime(NativeClock.ToolName, out var runtime));
        Assert.Equal(ToolRuntimeKind.NativeClock, runtime);
        var definition = Assert.Single(plan.Definitions);
        Assert.Equal(NativeClock.ToolName, definition.Name);
        Assert.Empty(definition.Properties);
        Assert.Empty(definition.Required);
        var call = new OllamaToolCall(definition.Name, new Dictionary<string, JsonElement>());
        var first = NativeClock.Execute(call);
        Assert.True(first.Activity.Succeeded);
        var firstTime = first.Activity.Timestamp;
        Assert.True(SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > firstTime, TimeSpan.FromSeconds(1)));
        var second = NativeClock.Execute(call);
        Assert.True(second.Activity.Succeeded);
        Assert.True(second.Activity.Timestamp > firstTime);
        using var json = JsonDocument.Parse(second.Output);
        Assert.Equal(second.Activity.Timestamp, json.RootElement.GetProperty("utc_instant").GetDateTimeOffset());
        Assert.Equal(second.Activity.Timestamp.ToUnixTimeSeconds(), json.RootElement.GetProperty("unix_seconds").GetInt64());
        Assert.Equal("utc_fallback_missing_timezone", json.RootElement.GetProperty("timezone_source").GetString());
    }

    [Fact]
    public void ClockRefusesModelSuppliedTimezoneAndHonorsCancellation()
    {
        var call = new OllamaToolCall(NativeClock.ToolName,
            new Dictionary<string, JsonElement> { ["timezone"] = JsonSerializer.SerializeToElement("Asia/Tokyo") });
        Assert.False(NativeClock.Execute(call).Activity.Succeeded);
        Assert.False(NativeClock.Execute(new("other", new Dictionary<string, JsonElement>())).Activity.Succeeded);
        Assert.Throws<OperationCanceledException>(() => NativeClock.Execute(call, cancellationToken: new(true)));
    }
}
