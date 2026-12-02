using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

// Deterministic software checks of the production guard's exact comparison.
// These tests neither alter disk observations nor launch model/build processes.
public sealed class DeveloperDiskGuardPrecisionTests
{
    private const long GiB = 1024L * 1024 * 1024;
    private const long FloorBytes = 70 * GiB;

    [Theory]
    [InlineData(FloorBytes - 1, false)]
    [InlineData(FloorBytes, false)]
    [InlineData(FloorBytes + 1, true)]
    [InlineData(FloorBytes + 512L * 1024 * 1024, true)]
    [InlineData(71 * GiB - 1, true)]
    public void The_unchanged_seventy_GiB_floor_uses_exact_bytes(long availableBytes, bool admitted)
    {
        Assert.Equal(admitted, DeveloperGuardedCommandRunner.IsDiskAboveFloor(availableBytes, 70));
    }

    [Theory]
    [InlineData(-1L, 70L)]
    [InlineData(1L, -1L)]
    [InlineData(long.MaxValue, long.MaxValue / GiB + 1)]
    public void Invalid_observations_and_unrepresentable_floors_fail_closed(long availableBytes, long floorGiB)
    {
        Assert.False(DeveloperGuardedCommandRunner.IsDiskAboveFloor(availableBytes, floorGiB));
    }

    [Fact]
    public void The_largest_representable_whole_GiB_floor_does_not_overflow()
    {
        Assert.True(DeveloperGuardedCommandRunner.IsDiskAboveFloor(long.MaxValue, long.MaxValue / GiB));
    }

    [Fact]
    public void An_unreadable_disk_location_is_not_a_successful_observation()
    {
        Assert.False(DeveloperGuardedCommandRunner.TryReadDiskAvailableBytes("\0", out var availableBytes));
        Assert.Equal(0L, availableBytes);
    }
}
