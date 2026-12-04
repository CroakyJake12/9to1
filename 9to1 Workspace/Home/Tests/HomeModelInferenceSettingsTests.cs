using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Inference Settings (s13.C.7): authored engine order and labels, real device-pool
/// projection, real capability validation, explicit global-default inheritance and profile-owned
/// durable compare-and-swap. A saved setting is a request, not a device reservation or a loaded
/// model.</summary>
public sealed class HomeModelInferenceSettingsTests
{
    private const string GpuId = "0000:01:00.0";

    [Fact]
    public void Authored_engine_order_and_labels_match_the_specification()
    {
        Assert.Equal(
        [
            HomeModelInferenceEngine.Thunder,
            HomeModelInferenceEngine.Lightning,
            HomeModelInferenceEngine.Galileo,
            HomeModelInferenceEngine.Silhouetto,
            HomeModelInferenceEngine.Fandango,
        ], HomeModelInferenceSettingsEditor.EngineOrder);
        Assert.Equal("Thunder — MoEs",
            HomeModelInferenceSettingsEditor.EngineLabel(HomeModelInferenceEngine.Thunder));
        Assert.Equal("Lightning — Dense",
            HomeModelInferenceSettingsEditor.EngineLabel(HomeModelInferenceEngine.Lightning));
        Assert.Equal("Galileo — Decision",
            HomeModelInferenceSettingsEditor.EngineLabel(HomeModelInferenceEngine.Galileo));
        Assert.Equal("Silhouetto — Vision",
            HomeModelInferenceSettingsEditor.EngineLabel(HomeModelInferenceEngine.Silhouetto));
        Assert.Equal("Fandango — Voice",
            HomeModelInferenceSettingsEditor.EngineLabel(HomeModelInferenceEngine.Fandango));
    }

    [Fact]
    public void Eligible_device_pool_keeps_real_capacities_and_retained_allocations()
    {
        var pool = new HomeModelInferenceDevicePool(DateTimeOffset.UtcNow, 96 * GiB, 80 * GiB,
            [new(GpuId, "NVIDIA RTX 5080", 16 * GiB, 14 * GiB)]);

        Assert.True(pool.HasObservation);
        Assert.Contains("96 GiB total", HomeModelInferenceSettingsEditor.DescribeSystemMemory(pool));
        Assert.Contains("80 GiB available", HomeModelInferenceSettingsEditor.DescribeSystemMemory(pool));

        var rows = HomeModelInferenceSettingsEditor.ProjectDevices(pool, [GpuId]);
        var gpu = Assert.Single(rows);
        Assert.True(gpu.Observed);
        Assert.True(gpu.Included);
        Assert.Contains("16 GiB total", gpu.Label);
        Assert.Contains("14 GiB available", gpu.Label);

        // Excluding the GPU does not disable the physical device.
        var excluded = Assert.Single(HomeModelInferenceSettingsEditor.ProjectDevices(pool, []));
        Assert.True(excluded.Observed);
        Assert.False(excluded.Included);
        Assert.Contains("physical device is unaffected", excluded.Explanation);

        // A saved device that is no longer observed is retained and disclosed, not drawn as usable.
        var retained = HomeModelInferenceSettingsEditor.ProjectDevices(pool, [GpuId, "0000:02:00.0"]);
        var missing = Assert.Single(retained, row => row.DeviceId == "0000:02:00.0");
        Assert.False(missing.Observed);
        Assert.True(missing.Included);
        Assert.Contains("not currently observed", missing.Explanation);
    }

    [Fact]
    public void Missing_observation_is_not_reported_as_zero_capacity()
    {
        var pool = new HomeModelInferenceDevicePool(DateTimeOffset.UtcNow, null, null, [],
            "GPU observation timed out.");

        Assert.False(pool.HasObservation);
        Assert.DoesNotContain("0 GiB", HomeModelInferenceSettingsEditor.DescribeSystemMemory(pool));
        Assert.Contains("GPU observation timed out",
            HomeModelInferenceSettingsEditor.DescribePool(pool));
        Assert.Empty(HomeModelInferenceSettingsEditor.ProjectDevices(pool, []));
    }

    [Fact]
    public void Engine_support_is_validated_against_reported_capability_not_the_label()
    {
        var unknown = HomeModelInferenceSettingsEditor.EvaluateEngine(
            HomeModelInferenceEngine.Thunder, capability: null);
        Assert.Equal(HomeModelEngineSupport.Unknown, unknown.Support);
        Assert.Contains("unverified", unknown.Explanation, StringComparison.OrdinalIgnoreCase);

        var supported = HomeModelInferenceSettingsEditor.EvaluateEngine(
            HomeModelInferenceEngine.Thunder,
            new([HomeModelInferenceEngine.Thunder, HomeModelInferenceEngine.Lightning]));
        Assert.Equal(HomeModelEngineSupport.Supported, supported.Support);

        var unsupported = HomeModelInferenceSettingsEditor.EvaluateEngine(
            HomeModelInferenceEngine.Silhouetto,
            new([HomeModelInferenceEngine.Thunder]));
        Assert.Equal(HomeModelEngineSupport.Unsupported, unsupported.Support);
        Assert.Contains("Thunder — MoEs", unsupported.Explanation);
        Assert.Contains("cannot be saved", unsupported.Explanation);
    }

    [Fact]
    public void Headroom_limits_carry_real_observed_counts_and_duplicate_devices_are_refused()
    {
        var pool = new HomeModelInferenceDevicePool(DateTimeOffset.UtcNow, 96 * GiB, 80 * GiB,
            [new(GpuId, "NVIDIA RTX 5080", 16 * GiB, 14 * GiB)]);

        var ramHeadroom = HomeModelInferenceSettingsEditor.Validate(
            Preferences() with { MinimumRamHeadroomBytes = 100 * GiB }, pool);
        Assert.False(ramHeadroom.Succeeded);
        Assert.Contains("100 GiB", ramHeadroom.Explanation);
        Assert.Contains("96 GiB", ramHeadroom.Explanation);

        var vramHeadroom = HomeModelInferenceSettingsEditor.Validate(
            Preferences() with { MinimumVramHeadroomBytes = 20 * GiB }, pool);
        Assert.False(vramHeadroom.Succeeded);
        Assert.Contains("20 GiB", vramHeadroom.Explanation);
        Assert.Contains("16 GiB", vramHeadroom.Explanation);

        var duplicate = HomeModelInferenceSettingsEditor.Validate(
            Preferences() with { IncludedDeviceIds = [GpuId, GpuId] });
        Assert.False(duplicate.Succeeded);
        Assert.Contains("twice", duplicate.Explanation, StringComparison.OrdinalIgnoreCase);

        var invalidEngine = HomeModelInferenceSettingsEditor.Validate(
            Preferences() with { Engine = (HomeModelInferenceEngine)99 });
        Assert.False(invalidEngine.Succeeded);

        var zeroLimit = HomeModelInferenceSettingsEditor.Validate(
            Preferences() with { VramLimitBytes = 0 });
        Assert.False(zeroLimit.Succeeded);
        Assert.Contains("positive", zeroLimit.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Global_defaults_reach_inheriting_profiles_without_overwriting_an_override()
    {
        var defaults = new HomeModelInferenceDefaultsRecord("17:profile-a", "profile-a",
            Preferences() with
            {
                Engine = HomeModelInferenceEngine.Thunder,
                IncludedDeviceIds = [GpuId],
            }, 1);
        var inheriting = new HomeModelInferenceSettingsRecord(
            HomeModelInferenceSettingsRepository.ProfileKey("profile-a", "provider:model:current"),
            "profile-a", "provider:model:current", InheritGlobalDefaults: true,
            Preferences() with { Engine = HomeModelInferenceEngine.Lightning, IncludedDeviceIds = [] }, 1);
        var overridden = inheriting with { InheritGlobalDefaults = false };

        var inherited = HomeModelInferenceSettingsEditor.Resolve(inheriting, defaults);
        Assert.True(inherited.Inherited);
        Assert.Equal(HomeModelInferenceEngine.Thunder, inherited.Preferences.Engine);
        Assert.Equal([GpuId], inherited.Preferences.IncludedDeviceIds);

        var own = HomeModelInferenceSettingsEditor.Resolve(overridden, defaults);
        Assert.False(own.Inherited);
        Assert.Equal(HomeModelInferenceEngine.Lightning, own.Preferences.Engine);
        Assert.Empty(own.Preferences.IncludedDeviceIds);
        Assert.Contains("does not overwrite", own.Explanation, StringComparison.OrdinalIgnoreCase);

        // A later default change reaches the inheriting profile and leaves the override untouched.
        var changed = defaults with
        {
            Preferences = defaults.Preferences with { Engine = HomeModelInferenceEngine.Galileo },
            Revision = 2,
        };
        Assert.Equal(HomeModelInferenceEngine.Galileo,
            HomeModelInferenceSettingsEditor.Resolve(inheriting, changed).Preferences.Engine);
        Assert.Equal(HomeModelInferenceEngine.Lightning,
            HomeModelInferenceSettingsEditor.Resolve(overridden, changed).Preferences.Engine);
    }

    [Fact]
    public async Task Inference_settings_and_global_defaults_are_durable_cas_and_profile_scoped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-inference-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var settingsKeyA = HomeModelInferenceSettingsRepository.ProfileKey("profile-a", modelKey);
            var settingsKeyB = HomeModelInferenceSettingsRepository.ProfileKey("profile-b", modelKey);
            var defaultsKeyA = HomeModelInferenceSettingsRepository.DefaultsKey("profile-a");
            var repository = new HomeModelInferenceSettingsRepository(new FileHomeCoreStateStore(path));

            var savedDefaults = await repository.SaveDefaultsAsync(new(
                defaultsKeyA, "profile-a", Preferences() with
                {
                    Engine = HomeModelInferenceEngine.Thunder,
                    IncludedDeviceIds = [GpuId],
                }, 1), expectedRevision: 0);
            Assert.NotNull(savedDefaults);
            var savedSettings = await repository.SaveAsync(new(
                settingsKeyA, "profile-a", modelKey, InheritGlobalDefaults: false,
                Preferences() with { Engine = HomeModelInferenceEngine.Lightning }, 1), expectedRevision: 0);
            Assert.NotNull(savedSettings);

            var reopened = new HomeModelInferenceSettingsRepository(new FileHomeCoreStateStore(path));
            var readDefaults = await reopened.GetDefaultsAsync(defaultsKeyA);
            var readSettings = await reopened.GetAsync(settingsKeyA);
            Assert.Equal(HomeModelInferenceEngine.Thunder, readDefaults!.Preferences.Engine);
            Assert.Equal(HomeModelInferenceEngine.Lightning, readSettings!.Preferences.Engine);
            Assert.False(readSettings.InheritGlobalDefaults);

            var stale = await reopened.SaveAsync(readSettings with
            {
                InheritGlobalDefaults = true,
                Revision = 3,
            }, expectedRevision: 1);
            Assert.Null(stale);
            Assert.False((await reopened.GetAsync(settingsKeyA))!.InheritGlobalDefaults);

            var updated = await reopened.SaveAsync(readSettings with
            {
                InheritGlobalDefaults = true,
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.True(updated!.InheritGlobalDefaults);
            // The deliberate override values remain stored after switching back to inherit.
            Assert.Equal(HomeModelInferenceEngine.Lightning, updated.Preferences.Engine);

            // Another authenticated profile cannot claim this key or read this record.
            var claimed = await reopened.SaveAsync(readSettings with
            {
                ProfileId = "profile-b",
                Revision = 3,
            }, 2);
            Assert.Null(claimed);
            Assert.Null(await reopened.GetAsync(settingsKeyB));
            Assert.Null(await reopened.GetDefaultsAsync(
                HomeModelInferenceSettingsRepository.DefaultsKey("profile-b")));
            Assert.Null(await reopened.GetAsync(""));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Invalid_inference_preferences_are_refused_by_the_durable_repository()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-inference-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var key = HomeModelInferenceSettingsRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelInferenceSettingsRepository(new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(new(
                key, "profile-a", modelKey, InheritGlobalDefaults: false,
                Preferences() with { IncludedDeviceIds = [GpuId, GpuId] }, 1), 0));
            Assert.Null(await repository.SaveDefaultsAsync(new(
                HomeModelInferenceSettingsRepository.DefaultsKey("profile-a"), "profile-a",
                Preferences() with { MinimumRamHeadroomBytes = -1 }, 1), 0));
            Assert.Null(await repository.GetAsync(key));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HomeModelInferencePreferences Preferences() => new(
        HomeModelInferenceEngine.Lightning, [GpuId], 12 * GiB, 64 * GiB, 2 * GiB, 1 * GiB);

    private const long GiB = HomeModelInferenceSettingsEditor.GiB;
}
