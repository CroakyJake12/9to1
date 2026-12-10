using System.Linq;
using Haven.Core;

namespace Haven.Core.Tests;

public sealed class ReasoningScaleTests
{
    [Theory]
    [InlineData(EffortLevel.Low, 25)]
    [InlineData(EffortLevel.Medium, 50)]
    [InlineData(EffortLevel.High, 75)]
    [InlineData(EffortLevel.Max, 100)]
    public void EffortMapsToExpectedPercentage(EffortLevel effort, int percentage)
    {
        Assert.Equal(percentage, ReasoningScale.ToPercentage(effort));
        Assert.Equal(effort, ReasoningScale.FromPercentage(percentage));
    }

    [Theory]
    [InlineData(1, 25)]
    [InlineData(37, 25)]
    [InlineData(38, 50)]
    [InlineData(62, 50)]
    [InlineData(63, 75)]
    [InlineData(87, 75)]
    [InlineData(88, 100)]
    [InlineData(140, 100)]
    public void SliderSnapsToFourSteps(double value, int expected)
    {
        Assert.Equal(expected, ReasoningScale.SnapPercentage(value));
    }

    [Fact]
    public void MaximumProfilePreservesRequestedContextAndPreloads()
    {
        var profile = LocalInferenceRuntimeProfile.Create(EffortLevel.Max, 131_072);

        Assert.Equal(131_072, profile.ContextLimit);
        Assert.True(profile.PreloadModel);
        Assert.Equal("45m", profile.KeepAlive);
        Assert.True(profile.PreserveExactWeights);
    }

    [Theory]
    [InlineData(EffortLevel.Low, 8_192)]
    [InlineData(EffortLevel.Medium, 16_384)]
    [InlineData(EffortLevel.High, 32_768)]
    public void LowerProfilesRemainLatencyBounded(EffortLevel effort, int expectedLimit)
    {
        var profile = LocalInferenceRuntimeProfile.Create(effort, 131_072);

        Assert.Equal(expectedLimit, profile.ContextLimit);
        Assert.False(profile.PreloadModel);
        Assert.True(profile.PreserveExactWeights);
    }

    [Theory]
    [InlineData(3, "35%", "70%", "100%")]
    [InlineData(4, "25%", "50%", "75%", "100%")]
    [InlineData(5, "20%", "40%", "60%", "80%", "100%")]
    public void Fixed_tier_scales_are_bijective(int levelCount, params string[] expected)
    {
        var tiers = ReasoningScale.TierPercentages(levelCount);
        Assert.Equal(levelCount, tiers.Count);
        Assert.Equal(expected.Select(e => int.Parse(e.TrimEnd('%'))), tiers);
        for (var ordinal = 0; ordinal < levelCount; ordinal++)
        {
            Assert.True(ReasoningScale.TryTierPercentage(levelCount, ordinal, out var percentage));
            Assert.Equal(tiers[ordinal], percentage);
        }
        Assert.False(ReasoningScale.TryTierPercentage(levelCount, levelCount, out _));
        Assert.False(ReasoningScale.TryTierPercentage(levelCount, -1, out _));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    public void Other_tier_scales_are_distinct_evenly_distributed_and_stable(int levelCount)
    {
        var tiers = ReasoningScale.TierPercentages(levelCount);
        Assert.Equal(levelCount, tiers.Count);
        // Distinct, strictly ascending, within (0,100], and ending at 100.
        Assert.Equal(levelCount, tiers.Distinct().Count());
        Assert.Equal(tiers.OrderBy(t => t), tiers);
        Assert.All(tiers, t => Assert.InRange(t, 1, 100));
        Assert.Equal(100, tiers[^1]);
        for (var ordinal = 0; ordinal < levelCount; ordinal++)
        {
            Assert.True(ReasoningScale.TryTierPercentage(levelCount, ordinal, out var percentage));
            Assert.Equal(tiers[ordinal], percentage);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Too_small_or_invalid_scales_stay_unknown(int levelCount)
    {
        Assert.Empty(ReasoningScale.TierPercentages(levelCount));
        Assert.False(ReasoningScale.TryTierPercentage(levelCount, 0, out _));
    }

    // s4.C.b.i.9 requested scale: 0-100 in steps of 10, mapped onto advertised levels.
    [Theory]
    [InlineData(-20, 0)]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 10)]
    [InlineData(14, 10)]
    [InlineData(15, 20)]
    [InlineData(95, 100)]
    [InlineData(140, 100)]
    public void Requested_reasoning_snaps_to_step_ten(int requested, int expected)
    {
        Assert.Equal(expected, ReasoningScale.SnapRequestedPercentage(requested));
    }

    [Theory]
    [InlineData(0, 4, 0)]
    [InlineData(10, 4, 0)]
    [InlineData(30, 4, 1)]
    [InlineData(50, 4, 2)]
    [InlineData(70, 4, 2)]
    [InlineData(90, 4, 3)]
    [InlineData(100, 4, 3)]
    [InlineData(0, 3, 0)]
    [InlineData(50, 3, 1)]
    [InlineData(100, 3, 2)]
    [InlineData(0, 1, 0)]
    [InlineData(100, 1, 0)]
    public void Requested_reasoning_maps_onto_advertised_levels(int requested, int levelCount, int expectedOrdinal)
    {
        Assert.True(ReasoningScale.TryMapRequestedToEffectiveOrdinal(requested, levelCount, out var ordinal));
        Assert.Equal(expectedOrdinal, ordinal);
    }

    [Fact]
    public void Requested_mapping_is_monotonic_and_endpoints_are_lowest_and_highest()
    {
        foreach (var levelCount in new[] { 2, 3, 4, 5, 6, 8 })
        {
            var previous = -1;
            for (var requested = 0; requested <= 100; requested += 10)
            {
                Assert.True(ReasoningScale.TryMapRequestedToEffectiveOrdinal(requested, levelCount, out var ordinal));
                Assert.InRange(ordinal, 0, levelCount - 1);
                Assert.True(ordinal >= previous, $"levelCount {levelCount} requested {requested} went backwards");
                previous = ordinal;
            }
            Assert.Equal(0, MapOrdinal(0, levelCount));
            Assert.Equal(levelCount - 1, MapOrdinal(100, levelCount));
        }
    }

    private static int MapOrdinal(int requested, int levelCount)
    {
        Assert.True(ReasoningScale.TryMapRequestedToEffectiveOrdinal(requested, levelCount, out var ordinal));
        return ordinal;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Unusable_reasoning_capability_has_no_effective_level(int levelCount)
    {
        Assert.False(ReasoningScale.TryMapRequestedToEffectiveOrdinal(50, levelCount, out var ordinal));
        Assert.Equal(0, ordinal);
    }

    [Fact]
    public void Colliding_tier_scale_is_unavailable_not_invented()
    {
        // 200 advertised levels cannot get distinct 0-100 tier labels (TierPercentages empty):
        // the mapping must refuse rather than present an ambiguous level.
        Assert.Empty(ReasoningScale.TierPercentages(200));
        Assert.False(ReasoningScale.TryMapRequestedToEffectiveOrdinal(50, 200, out _));
    }
}
