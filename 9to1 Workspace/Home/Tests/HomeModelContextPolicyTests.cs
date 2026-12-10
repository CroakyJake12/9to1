using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 first-time context policy: honest Auto mapping to the model's actual capacity,
/// exact manual validation, common-level stepping, and durable profile persistence through Home's
/// canonical state store.</summary>
public sealed class HomeModelContextPolicyTests
{
    [Fact]
    public void Auto_chooses_the_generous_target_when_the_model_supports_it()
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Auto), 262_144);

        Assert.True(decision.Succeeded);
        Assert.Equal(128_000, decision.EffectiveTokens);
        Assert.Contains("128,000", decision.Explanation);
        Assert.Equal(262_144L, decision.ModelCapacity);
    }

    [Fact]
    public void Auto_discloses_the_largest_allocation_the_model_reports_when_the_target_exceeds_capacity()
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Auto), 32_768);

        Assert.True(decision.Succeeded);
        Assert.Equal(32_768, decision.EffectiveTokens);
        Assert.Contains("32,768", decision.Explanation);
        Assert.DoesNotContain("128,000", decision.Explanation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Auto_is_unavailable_when_the_model_reports_no_capacity(long? capacity)
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Auto), capacity);

        Assert.False(decision.Succeeded);
        Assert.Equal("ContextCapacityUnknown", decision.Code);
        Assert.Null(decision.EffectiveTokens);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-4)]
    public void Manual_requires_a_positive_whole_token_allocation(int? requested)
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Manual, requested), 32_768);

        Assert.False(decision.Succeeded);
        Assert.Equal("ContextTokensRequired", decision.Code);
        Assert.Equal(requested, decision.RequestedTokens);
        Assert.Null(decision.EffectiveTokens);
    }

    [Fact]
    public void Manual_rejects_an_allocation_above_the_models_actual_capacity()
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Manual, 65_536), 32_768);

        Assert.False(decision.Succeeded);
        Assert.Equal("ContextTokensUnsupported", decision.Code);
        Assert.Contains("32,768", decision.Explanation);
        Assert.Equal(65_536, decision.RequestedTokens);
    }

    [Fact]
    public void Manual_accepts_an_exact_custom_value_within_capacity()
    {
        var decision = HomeModelContextPolicy.Evaluate(
            new(HomeModelContextPolicyMode.Manual, 12_345), 32_768);

        Assert.True(decision.Succeeded);
        Assert.Equal(12_345, decision.EffectiveTokens);
        Assert.Contains("12,345", decision.Explanation);
    }

    [Fact]
    public void Manual_initial_value_is_the_highest_common_level_the_capacity_can_admit()
    {
        Assert.Equal(32_000, HomeModelContextPolicy.InitialManualTokens(32_768));
        Assert.Equal(128_000, HomeModelContextPolicy.InitialManualTokens(131_072));
        Assert.Equal(2_048, HomeModelContextPolicy.InitialManualTokens(2_048));
        Assert.Null(HomeModelContextPolicy.InitialManualTokens(null));
    }

    [Fact]
    public void Stepping_moves_to_the_next_common_supported_level_and_refuses_beyond_capacity()
    {
        Assert.True(HomeModelContextPolicy.TryStep(4_000, 32_768, 1, out var higher));
        Assert.Equal(8_000, higher);
        Assert.False(HomeModelContextPolicy.TryStep(32_000, 32_768, 1, out _));
        Assert.True(HomeModelContextPolicy.TryStep(32_000, 32_768, -1, out var lower));
        Assert.Equal(16_000, lower);
        Assert.True(HomeModelContextPolicy.TryStep(12_345, 32_768, 1, out var nextCommon));
        Assert.Equal(16_000, nextCommon);
        Assert.True(HomeModelContextPolicy.TryStep(12_345, 32_768, -1, out var previousCommon));
        Assert.Equal(8_000, previousCommon);
        Assert.False(HomeModelContextPolicy.TryStep(4_000, 32_768, -1, out _));
    }

    [Fact]
    public async Task Saved_policy_is_durable_across_store_instances_and_cas_rejects_a_stale_revision()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-policy-{Guid.NewGuid():N}.json");
        try
        {
            var first = new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path));
            var saved = await first.SaveAsync(new("provider\0model\0rev", HomeModelContextPolicyMode.Auto,
                32_768, 32_768, 1), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);

            var reopened = new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync("provider\0model\0rev");
            Assert.NotNull(read);
            Assert.Equal(HomeModelContextPolicyMode.Auto, read!.Mode);
            Assert.Equal(32_768, read.EffectiveTokens);
            Assert.Equal(32_768, read.ModelCapacity);
            Assert.Equal(1, read.Revision);

            var stale = await reopened.SaveAsync(new("provider\0model\0rev", HomeModelContextPolicyMode.Manual,
                16_000, 32_768, 2), expectedRevision: 0);
            Assert.Null(stale);
            Assert.Equal(32_768, (await reopened.GetAsync("provider\0model\0rev"))!.EffectiveTokens);

            var updated = await reopened.SaveAsync(new("provider\0model\0rev", HomeModelContextPolicyMode.Manual,
                16_000, 32_768, 2), expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Equal(2, updated!.Revision);
            Assert.Equal(HomeModelContextPolicyMode.Manual, updated.Mode);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Repository_never_persists_an_unsupported_allocation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-policy-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path));
            var refused = await repository.SaveAsync(new("provider\0model", HomeModelContextPolicyMode.Manual,
                65_536, 32_768, 1), expectedRevision: 0);

            Assert.Null(refused);
            Assert.Null(await repository.GetAsync("provider\0model"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
