using System.Linq;
using Haven.Core;

namespace Haven.Core.Tests;

/// <summary>
/// The V7 requested scale (0–100 in steps of 10, Quick to Deep) mapped onto a model's real
/// advertised provider levels. Tests cover zero, fixed, off, unavailable, nearest-level and
/// model-change retention without inventing a provider level or a measured compute value.
/// </summary>
public sealed class ReasoningRequestMappingTests
{
    private static string[] Levels(int count) =>
        Enumerable.Range(0, count).Select(index => "level-" + index).ToArray();

    [Theory]
    [InlineData(-12, 0)]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 10)]
    [InlineData(14, 10)]
    [InlineData(15, 20)]
    [InlineData(50, 50)]
    [InlineData(94, 90)]
    [InlineData(95, 100)]
    [InlineData(100, 100)]
    [InlineData(180, 100)]
    public void Requested_values_snap_to_zero_to_one_hundred_in_steps_of_ten(double value, int expected)
    {
        Assert.True(ReasoningRequestMapping.TrySnapRequestedPercentage(value, out var percentage));
        Assert.Equal(expected, percentage);
        Assert.Contains(percentage, ReasoningRequestMapping.RequestedPercentages);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Non_finite_requested_values_are_refused(double value)
    {
        Assert.False(ReasoningRequestMapping.TrySnapRequestedPercentage(value, out _));
    }

    [Fact]
    public void Requested_scale_is_the_v7_zero_to_one_hundred_step_ten_scale()
    {
        Assert.Equal(Enumerable.Range(0, 11).Select(index => index * 10),
            ReasoningRequestMapping.RequestedPercentages);
        Assert.Equal(11, ReasoningRequestMapping.RequestedPercentages.Count);
    }

    [Theory]
    [InlineData(3, 0, 0, 35)]
    [InlineData(3, 10, 0, 35)]
    [InlineData(3, 40, 0, 35)]
    [InlineData(3, 50, 0, 35)]
    [InlineData(3, 100, 2, 100)]
    [InlineData(4, 0, 0, 25)]
    [InlineData(4, 40, 1, 50)]
    [InlineData(4, 60, 1, 50)] // tie goes to the lower supported level
    [InlineData(4, 80, 2, 75)]
    [InlineData(4, 100, 3, 100)]
    [InlineData(5, 0, 0, 20)]
    [InlineData(5, 30, 0, 20)] // a tie goes to the lower supported level
    [InlineData(5, 50, 1, 40)]
    [InlineData(5, 100, 4, 100)]
    public void Requests_map_to_the_nearest_actual_supported_level(
        int count, int requested, int expectedOrdinal, int expectedPercentage)
    {
        var ids = Levels(count);
        var mapping = ReasoningRequestMapping.Map(requested, ids);

        Assert.Equal(ReasoningRequestState.Mapped, mapping.State);
        Assert.Equal(requested, mapping.RequestedPercentage);
        Assert.Equal(expectedOrdinal, mapping.EffectiveOrdinal);
        Assert.Equal(ids[expectedOrdinal], mapping.EffectiveLevelId);
        Assert.Equal(expectedPercentage, mapping.EffectivePercentage);
        Assert.True(mapping.HasEffectiveLevel);
        Assert.Single(ids, id => mapping.EffectiveLevelId == id);
    }

    [Fact]
    public void Zero_chooses_the_lowest_supported_level_when_there_is_no_actual_off()
    {
        var ids = Levels(4);
        var mapping = ReasoningRequestMapping.Map(0, ids);

        Assert.Equal(ReasoningRequestState.Mapped, mapping.State);
        Assert.Equal(0, mapping.EffectiveOrdinal);
        Assert.Equal(ids[0], mapping.EffectiveLevelId);
        Assert.Equal(25, mapping.EffectivePercentage);
        Assert.Contains("lowest", mapping.Explanation, StringComparison.Ordinal);
        Assert.Contains("no Off", mapping.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Zero_chooses_off_only_when_the_provider_actually_reports_off()
    {
        var ids = Levels(4);
        var mapping = ReasoningRequestMapping.Map(0, ids, hasActualOff: true);

        Assert.Equal(ReasoningRequestState.Off, mapping.State);
        Assert.Null(mapping.EffectiveOrdinal);
        Assert.Null(mapping.EffectiveLevelId);
        Assert.Equal(0, mapping.EffectivePercentage);
        Assert.False(mapping.HasEffectiveLevel);
        Assert.Contains("actual no-reasoning", mapping.Explanation, StringComparison.Ordinal);

        // A genuine off level does not turn a non-zero request into off.
        Assert.Equal(ReasoningRequestState.Mapped, ReasoningRequestMapping.Map(10, ids, hasActualOff: true).State);
    }

    [Fact]
    public void One_supported_level_is_fixed_and_does_not_turn_into_a_slider_scale()
    {
        var ids = new[] { "only-level" };
        foreach (var requested in ReasoningRequestMapping.RequestedPercentages)
        {
            var mapping = ReasoningRequestMapping.Map(requested, ids);
            Assert.Equal(ReasoningRequestState.Fixed, mapping.State);
            Assert.Equal(0, mapping.EffectiveOrdinal);
            Assert.Equal("only-level", mapping.EffectiveLevelId);
            Assert.Null(mapping.EffectivePercentage);
            Assert.True(mapping.HasEffectiveLevel);
            Assert.Contains("fixed", mapping.Explanation, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void No_advertised_levels_make_reasoning_unavailable_with_an_explanation()
    {
        foreach (var ids in new[] { null, Array.Empty<string>() })
        {
            var mapping = ReasoningRequestMapping.Map(50, ids);
            Assert.Equal(ReasoningRequestState.Unavailable, mapping.State);
            Assert.Null(mapping.EffectiveOrdinal);
            Assert.Null(mapping.EffectiveLevelId);
            Assert.Null(mapping.EffectivePercentage);
            Assert.False(mapping.HasEffectiveLevel);
            Assert.Contains("does not advertise", mapping.Explanation, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_pathological_scale_stays_unavailable_rather_than_inventing_a_level()
    {
        // 200 advertised levels produce colliding 1% tiers, so there is no stable level mapping.
        var ids = Levels(200);
        var mapping = ReasoningRequestMapping.Map(50, ids);

        Assert.Equal(ReasoningRequestState.Unavailable, mapping.State);
        Assert.Null(mapping.EffectiveLevelId);
        Assert.Contains("cannot be mapped", mapping.Explanation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(15)]
    [InlineData(105)]
    public void Off_scale_requested_values_are_rejected_structurally(int requested)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReasoningRequestMapping.Map(requested, Levels(3)));
    }

    [Fact]
    public void A_model_change_revalidates_the_mapping_while_retaining_the_requested_value()
    {
        const int requested = 90;
        var oldModel = ReasoningRequestMapping.Map(requested, Levels(3));   // 35/70/100 -> 100
        var newModel = ReasoningRequestMapping.Map(requested, Levels(5));   // 20/40/60/80/100 -> 80

        Assert.Equal(requested, oldModel.RequestedPercentage);
        Assert.Equal(requested, newModel.RequestedPercentage);
        Assert.Equal(2, oldModel.EffectiveOrdinal);
        Assert.Equal(3, newModel.EffectiveOrdinal);
        Assert.Equal(100, oldModel.EffectivePercentage);
        Assert.Equal(80, newModel.EffectivePercentage);
        Assert.NotEqual(oldModel.EffectiveLevelId, newModel.EffectiveLevelId);
    }
}
