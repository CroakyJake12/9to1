using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Advanced Inference Settings (s13.C.10): KV cache, the Thunder-only Expert Cache,
/// Speculative Decoding, LoRA adapters with compatibility/ALORA/safeguard retention, the
/// Optimise Speeds baseline/rollback rule, honest capability disclosure and durable CAS.</summary>
public sealed class HomeModelAdvancedInferenceSettingsTests
{
    private const string GpuId = "0000:01:00.0";

    [Fact]
    public void Authored_kv_cache_order_and_labels_match_the_specification()
    {
        Assert.Equal(
        [
            HomeModelKvCacheMode.Auto,
            HomeModelKvCacheMode.On,
            HomeModelKvCacheMode.Off,
        ], HomeModelAdvancedInferenceSettingsEditor.KvCacheOrder);
        Assert.Equal("Auto",
            HomeModelAdvancedInferenceSettingsEditor.KvCacheLabel(HomeModelKvCacheMode.Auto));
        Assert.Equal("On",
            HomeModelAdvancedInferenceSettingsEditor.KvCacheLabel(HomeModelKvCacheMode.On));
        Assert.Equal("Off",
            HomeModelAdvancedInferenceSettingsEditor.KvCacheLabel(HomeModelKvCacheMode.Off));
    }

    [Fact]
    public void Kv_cache_limits_are_real_token_budgets_and_off_carries_no_limit()
    {
        var negative = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { KvCacheLimitTokens = 0 }, HomeModelInferenceEngine.Lightning);
        Assert.False(negative.Succeeded);
        Assert.Contains("positive", negative.Explanation, StringComparison.OrdinalIgnoreCase);

        var oversized = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with
            {
                KvCacheLimitTokens =
                    HomeModelAdvancedInferenceSettingsEditor.MaximumKvCacheTokens + 1,
            }, HomeModelInferenceEngine.Lightning);
        Assert.False(oversized.Succeeded);
        Assert.Contains("1,000,001", oversized.Explanation);

        var offWithLimit = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with
            {
                KvCacheMode = HomeModelKvCacheMode.Off,
                KvCacheLimitTokens = 8_192,
            }, HomeModelInferenceEngine.Lightning);
        Assert.False(offWithLimit.Succeeded);
        Assert.Contains("Off", offWithLimit.Explanation);

        var aboveContext = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { KvCacheLimitTokens = 8_192 },
            HomeModelInferenceEngine.Lightning, modelContextCapacity: 4_096);
        Assert.False(aboveContext.Succeeded);
        Assert.Contains("8,192", aboveContext.Explanation);
        Assert.Contains("4,096", aboveContext.Explanation);

        var valid = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { KvCacheLimitTokens = 8_192 },
            HomeModelInferenceEngine.Lightning, modelContextCapacity: 32_768);
        Assert.True(valid.Succeeded);
        Assert.Contains("does not reduce the model's requested context", valid.Explanation);
    }

    [Fact]
    public void Expert_cache_is_available_only_while_thunder_is_selected()
    {
        var noEngine = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { ExpertCacheEnabled = true }, engine: null);
        Assert.False(noEngine.Succeeded);
        Assert.Contains("only when Thunder is selected", noEngine.Explanation);

        var lightning = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { ExpertCacheEnabled = true },
            HomeModelInferenceEngine.Lightning);
        Assert.False(lightning.Succeeded);
        Assert.Contains("Lightning — Dense", lightning.Explanation);

        var thunder = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { ExpertCacheEnabled = true },
            HomeModelInferenceEngine.Thunder);
        Assert.True(thunder.Succeeded);
        Assert.Contains("Thunder is selected", thunder.Explanation);
        Assert.Contains("not model weights", thunder.Explanation);

        var unsupported = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { ExpertCacheEnabled = true },
            HomeModelInferenceEngine.Thunder,
            new(ExpertCache: HomeModelSettingSupport.Unsupported));
        Assert.False(unsupported.Succeeded);
        Assert.Contains("not supported", unsupported.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Speculative_decoding_discloses_reported_support_honestly()
    {
        var unsupported = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { SpeculativeDecodingEnabled = true },
            HomeModelInferenceEngine.Lightning,
            new(SpeculativeDecoding: HomeModelSettingSupport.Unsupported));
        Assert.False(unsupported.Succeeded);
        Assert.Contains("Speculative Decoding is not supported", unsupported.Explanation);

        var unknown = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { SpeculativeDecodingEnabled = true },
            HomeModelInferenceEngine.Lightning);
        Assert.True(unknown.Succeeded);
        Assert.Contains("unverified", unknown.Explanation, StringComparison.OrdinalIgnoreCase);

        var supported = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { SpeculativeDecodingEnabled = true },
            HomeModelInferenceEngine.Lightning,
            new(SpeculativeDecoding: HomeModelSettingSupport.Supported));
        Assert.True(supported.Succeeded);
        Assert.Contains("reports Speculative Decoding as supported", supported.Explanation);
    }

    [Fact]
    public void Lora_adapters_retain_compatibility_lineage_and_activation_safeguards()
    {
        var blank = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { LoraAdapters = ["adapter-a", " "] },
            HomeModelInferenceEngine.Lightning);
        Assert.False(blank.Succeeded);
        Assert.Contains("blank", blank.Explanation, StringComparison.OrdinalIgnoreCase);

        var duplicate = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { LoraAdapters = [" adapter-a ", "adapter-a"] },
            HomeModelInferenceEngine.Lightning);
        Assert.False(duplicate.Succeeded);
        Assert.Contains("twice", duplicate.Explanation, StringComparison.OrdinalIgnoreCase);

        var oversized = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { LoraAdapters = [new string('a',
                HomeModelAdvancedInferenceSettingsEditor.MaximumAdapterLength + 1)] },
            HomeModelInferenceEngine.Lightning);
        Assert.False(oversized.Succeeded);
        Assert.Contains("201", oversized.Explanation);

        var missing = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { LoraAdaptersEnabled = true, LoraAdapters = [] },
            HomeModelInferenceEngine.Lightning);
        Assert.False(missing.Succeeded);
        Assert.Contains("at least one adapter", missing.Explanation);

        var incompatible = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences(), HomeModelInferenceEngine.Lightning,
            new(LoraAdapters: HomeModelSettingSupport.Unsupported));
        Assert.False(incompatible.Succeeded);
        Assert.Contains("not supported", incompatible.Explanation,
            StringComparison.OrdinalIgnoreCase);

        var noLineage = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences(), HomeModelInferenceEngine.Lightning,
            new(AloraLineage: HomeModelSettingSupport.Unsupported));
        Assert.False(noLineage.Succeeded);
        Assert.Contains("ALORA lineage", noLineage.Explanation);

        var noSafeguard = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences(), HomeModelInferenceEngine.Lightning,
            new(ActivationSafeguards: HomeModelSettingSupport.Unsupported));
        Assert.False(noSafeguard.Succeeded);
        Assert.Contains("activation safeguards", noSafeguard.Explanation);

        var unverified = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences(), HomeModelInferenceEngine.Lightning);
        Assert.True(unverified.Succeeded);
        Assert.Contains("not reported", unverified.Explanation);
        Assert.Contains("existing adapter compatibility, ALORA lineage and activation safeguards",
            unverified.Explanation);

        var supported = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences(), HomeModelInferenceEngine.Lightning,
            new(LoraAdapters: HomeModelSettingSupport.Supported,
                AloraLineage: HomeModelSettingSupport.Supported,
                ActivationSafeguards: HomeModelSettingSupport.Supported));
        Assert.True(supported.Succeeded);
        Assert.Contains("reported as supported", supported.Explanation);
        Assert.Contains("reported as retained", supported.Explanation);
        Assert.Contains("reported as verified", supported.Explanation);
    }

    [Fact]
    public void Optimise_speeds_selects_only_the_fastest_validated_stable_candidate()
    {
        var baseline = new HomeModelSpeedBaseline("baseline", "current", "workload-a", 20m,
            DateTimeOffset.UtcNow.AddMinutes(-5));

        var noBaseline = HomeModelAdvancedInferenceSettingsEditor.SelectFastestStable(
            null, [Candidate("fast", 40m)]);
        Assert.False(noBaseline.Applies);
        Assert.Null(noBaseline.SelectedCandidateId);
        Assert.Contains("no baseline exists", noBaseline.Explanation,
            StringComparison.OrdinalIgnoreCase);

        var none = HomeModelAdvancedInferenceSettingsEditor.SelectFastestStable(
            baseline, []);
        Assert.False(none.Applies);
        Assert.Equal("baseline", none.BaselineId);
        Assert.Contains("baseline", none.Explanation, StringComparison.OrdinalIgnoreCase);

        var rejected = HomeModelAdvancedInferenceSettingsEditor.SelectFastestStable(baseline,
        [
            Candidate("slower", 19m),
            Candidate("unstable", 50m) with { Stable = false },
            Candidate("quality-lost", 60m) with { QualityPreserved = false },
            Candidate("over-budget", 70m) with { WithinAuthorisedResources = false },
            Candidate("other-workload", 90m) with { WorkloadKey = "workload-b" },
        ]);
        Assert.False(rejected.Applies);
        Assert.Null(rejected.SelectedCandidateId);
        Assert.Contains("not stable", rejected.Explanation);
        Assert.Contains("did not preserve quality", rejected.Explanation);
        Assert.Contains("outside the authorised resources", rejected.Explanation);
        Assert.Contains("not faster", rejected.Explanation);
        Assert.Contains("workload-a", rejected.Explanation);

        var selected = HomeModelAdvancedInferenceSettingsEditor.SelectFastestStable(baseline,
        [
            Candidate("stable-fast", 40m),
            Candidate("stable-faster", 55m),
            Candidate("stable-fastest", 65m),
        ]);
        Assert.True(selected.Applies);
        Assert.Equal("baseline", selected.BaselineId);
        Assert.Equal("stable-fastest", selected.SelectedCandidateId);
        Assert.Contains("65 tokens/s", selected.Explanation);
        Assert.Contains("20 tokens/s", selected.Explanation);
        Assert.Contains("baseline remains available for rollback", selected.Explanation);
        Assert.Contains("no model weights, quantisation or requested context are changed",
            selected.Explanation);
    }

    [Fact]
    public void Optimise_speeds_request_is_stored_without_benchmark_evidence()
    {
        var validation = HomeModelAdvancedInferenceSettingsEditor.Validate(
            Preferences() with { OptimiseSpeeds = true },
            HomeModelInferenceEngine.Lightning);
        Assert.True(validation.Succeeded);
        Assert.Contains("baseline and rollback are preserved", validation.Explanation);
        Assert.Contains("no configuration is applied", validation.Explanation,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unverified quality equivalence", validation.Explanation);
    }

    [Fact]
    public async Task Advanced_inference_settings_are_durable_cas_and_profile_scoped()
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"home-advanced-inference-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var keyA = HomeModelAdvancedInferenceSettingsRepository.ProfileKey("profile-a", modelKey);
            var keyB = HomeModelAdvancedInferenceSettingsRepository.ProfileKey("profile-b", modelKey);
            var repository = new HomeModelAdvancedInferenceSettingsRepository(
                new FileHomeCoreStateStore(path));
            var saved = await repository.SaveAsync(Draft(keyA), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);
            Assert.Equal(HomeModelInferenceEngine.Thunder, saved.Engine);
            Assert.Equal(HomeModelKvCacheMode.On, saved.Preferences.KvCacheMode);
            Assert.Equal(8_192, saved.Preferences.KvCacheLimitTokens);
            Assert.True(saved.Preferences.ExpertCacheEnabled);

            var reopened = new HomeModelAdvancedInferenceSettingsRepository(
                new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(keyA);
            Assert.NotNull(read);
            Assert.Equal(["adapter-a", "adapter-b"], read!.Preferences.LoraAdapters);
            Assert.True(read.Preferences.SpeculativeDecodingEnabled);
            Assert.True(read.Preferences.LoraAdaptersEnabled);
            Assert.True(read.Preferences.OptimiseSpeeds);

            var stale = await reopened.SaveAsync(Draft(keyA) with
            {
                Preferences = Draft(keyA).Preferences with { OptimiseSpeeds = false },
                Revision = 2,
            }, expectedRevision: 0);
            Assert.Null(stale);
            Assert.True((await reopened.GetAsync(keyA))!.Preferences.OptimiseSpeeds);

            var updated = await reopened.SaveAsync(Draft(keyA) with
            {
                Preferences = Draft(keyA).Preferences with { OptimiseSpeeds = false },
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.False(updated!.Preferences.OptimiseSpeeds);

            var claimed = await reopened.SaveAsync(Draft(keyA) with
            {
                ProfileId = "profile-b",
                Revision = 3,
            }, expectedRevision: 2);
            Assert.Null(claimed);
            Assert.Null(await reopened.GetAsync(keyB));
            Assert.Null(await reopened.GetAsync(""));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Invalid_advanced_inference_settings_are_refused_by_the_durable_repository()
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"home-advanced-inference-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var key = HomeModelAdvancedInferenceSettingsRepository.ProfileKey(
                "profile-a", modelKey);
            var repository = new HomeModelAdvancedInferenceSettingsRepository(
                new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                Preferences = Draft(key).Preferences with
                {
                    ExpertCacheEnabled = true,
                },
                Engine = HomeModelInferenceEngine.Lightning,
            }, 0));
            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                Preferences = Draft(key).Preferences with
                {
                    LoraAdapters = ["adapter-a", "adapter-a"],
                },
            }, 0));
            Assert.Null(await repository.GetAsync(key));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HomeModelAdvancedInferencePreferences Preferences() => new(
        HomeModelKvCacheMode.On,
        KvCacheLimitTokens: 8_192,
        ExpertCacheEnabled: false,
        SpeculativeDecodingEnabled: true,
        LoraAdaptersEnabled: true,
        LoraAdapters: ["adapter-a", "adapter-b"],
        OptimiseSpeeds: true);

    private static HomeModelSpeedCandidate Candidate(string id, decimal speed) =>
        new(id, $"{id} configuration", "workload-a", speed, Stable: true,
            QualityPreserved: true, WithinAuthorisedResources: true,
            MeasuredAt: DateTimeOffset.UtcNow);

    private static HomeModelAdvancedInferenceSettingsRecord Draft(
        string stableKey = "9:profile-a22:provider:model:current") =>
        new(stableKey, "profile-a", "provider:model:current",
            HomeModelInferenceEngine.Thunder,
            Preferences() with { ExpertCacheEnabled = true }, Revision: 1);
}
