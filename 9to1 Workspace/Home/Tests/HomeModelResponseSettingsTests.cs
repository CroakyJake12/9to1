using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Advanced Response Settings (s13.C.9): the output limit separated from thinking
/// and agent work, temperature, Repeat Reasoning, repetition penalty, the System Prompt
/// App Default/Override boundary and honest support disclosure with durable CAS.</summary>
public sealed class HomeModelResponseSettingsTests
{
    [Fact]
    public void Authored_system_prompt_order_and_labels_match_the_specification()
    {
        Assert.Equal(
        [
            HomeModelSystemPromptMode.AppDefault,
            HomeModelSystemPromptMode.Override,
        ], HomeModelResponseSettingsEditor.SystemPromptOrder);
        Assert.Equal("App Default",
            HomeModelResponseSettingsEditor.SystemPromptLabel(HomeModelSystemPromptMode.AppDefault));
        Assert.Equal("Override",
            HomeModelResponseSettingsEditor.SystemPromptLabel(HomeModelSystemPromptMode.Override));
    }

    [Fact]
    public void Bounds_refusals_carry_the_real_values()
    {
        var output = HomeModelResponseSettingsEditor.Validate(
            Draft() with { OutputLimitTokens = 0 });
        var temperature = HomeModelResponseSettingsEditor.Validate(
            Draft() with { Temperature = 2.5m });
        var penalty = HomeModelResponseSettingsEditor.Validate(
            Draft() with { RepetitionPenalty = -0.1m });
        var prompt = HomeModelResponseSettingsEditor.Validate(
            Draft() with
            {
                SystemPromptMode = HomeModelSystemPromptMode.Override,
                SystemPromptOverride =
                    new string('p', HomeModelResponseSettingsEditor.MaximumSystemPromptOverrideLength + 1),
            });
        var missingPrompt = HomeModelResponseSettingsEditor.Validate(
            Draft() with { SystemPromptMode = HomeModelSystemPromptMode.Override, SystemPromptOverride = " " });

        Assert.False(output.Succeeded);
        Assert.Contains("0", output.Explanation);
        Assert.False(temperature.Succeeded);
        Assert.Contains("2.5", temperature.Explanation);
        Assert.False(penalty.Succeeded);
        Assert.Contains("-0.1", penalty.Explanation);
        Assert.False(prompt.Succeeded);
        Assert.Contains("8,001", prompt.Explanation);
        Assert.False(missingPrompt.Succeeded);
        Assert.Contains("override prompt", missingPrompt.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Output_limit_separation_is_disclosed_from_reported_capability()
    {
        var separated = HomeModelResponseSettingsEditor.Validate(Draft(),
            new(HomeModelSettingSupport.Supported, HomeModelSettingSupport.Supported));
        var unsupported = HomeModelResponseSettingsEditor.Validate(Draft(),
            new(HomeModelSettingSupport.Unsupported, HomeModelSettingSupport.Unknown));
        var unknown = HomeModelResponseSettingsEditor.Validate(Draft(), new());

        Assert.True(separated.Succeeded);
        Assert.Contains("separate", separated.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not bound thinking", separated.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.True(unsupported.Succeeded);
        Assert.Contains("cannot separate", unsupported.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("shared", unsupported.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.True(unknown.Succeeded);
        Assert.Contains("unverified", unknown.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Repeat_reasoning_is_refused_when_the_model_reports_no_support()
    {
        var unsupported = HomeModelResponseSettingsEditor.Validate(
            Draft() with { RepeatReasoning = true },
            new(SupportsRepeatReasoning: HomeModelSettingSupport.Unsupported));
        Assert.False(unsupported.Succeeded);
        Assert.Contains("not supported", unsupported.Explanation, StringComparison.OrdinalIgnoreCase);

        var unknown = HomeModelResponseSettingsEditor.Validate(
            Draft() with { RepeatReasoning = true }, new());
        Assert.True(unknown.Succeeded);
        Assert.Contains("unverified", unknown.Explanation, StringComparison.OrdinalIgnoreCase);

        var supported = HomeModelResponseSettingsEditor.Validate(
            Draft() with { RepeatReasoning = true },
            new(SupportsRepeatReasoning: HomeModelSettingSupport.Supported));
        Assert.True(supported.Succeeded);
        Assert.Contains("reported as supported", supported.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void System_prompt_states_the_configurable_app_prompt_boundary()
    {
        var validation = HomeModelResponseSettingsEditor.Validate(Draft());

        Assert.True(validation.Succeeded);
        Assert.Contains("configurable app prompt", validation.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not change mandatory permission", validation.Explanation,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Output Limit", validation.Explanation);
        Assert.Contains("thinking", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Advanced_response_settings_are_durable_cas_and_profile_scoped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-response-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var keyA = HomeModelResponseSettingsRepository.ProfileKey("profile-a", modelKey);
            var keyB = HomeModelResponseSettingsRepository.ProfileKey("profile-b", modelKey);
            var repository = new HomeModelResponseSettingsRepository(new FileHomeCoreStateStore(path));
            var saved = await repository.SaveAsync(Draft(keyA), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);
            Assert.True(saved.RepeatReasoning);
            Assert.Equal(HomeModelSystemPromptMode.Override, saved.SystemPromptMode);

            var reopened = new HomeModelResponseSettingsRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(keyA);
            Assert.NotNull(read);
            Assert.Equal(512L, read!.OutputLimitTokens);
            Assert.Equal(0.7m, read.Temperature);
            Assert.Equal(1.1m, read.RepetitionPenalty);
            Assert.Equal("Review the incoming plan before applying it.", read.SystemPromptOverride);

            var stale = await reopened.SaveAsync(Draft(keyA) with
            {
                Temperature = 0.2m,
                Revision = 2,
            }, expectedRevision: 0);
            Assert.Null(stale);
            Assert.Equal(0.7m, (await reopened.GetAsync(keyA))!.Temperature);

            var updated = await reopened.SaveAsync(Draft(keyA) with
            {
                Temperature = 0.2m,
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Equal(0.2m, updated!.Temperature);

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
    public async Task Invalid_advanced_response_settings_are_refused_by_the_durable_repository()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-response-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var key = HomeModelResponseSettingsRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelResponseSettingsRepository(new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                OutputLimitTokens = HomeModelResponseSettingsEditor.MaximumOutputLimitTokens + 1,
            }, 0));
            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                SystemPromptMode = HomeModelSystemPromptMode.Override,
                SystemPromptOverride = "",
            }, 0));
            Assert.Null(await repository.GetAsync(key));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HomeModelResponseSettingsRecord Draft(string stableKey = "9:profile-a22:provider:model:current") =>
        new(stableKey, "profile-a", "provider:model:current",
            OutputLimitTokens: 512,
            Temperature: 0.7m,
            RepeatReasoning: true,
            RepetitionPenalty: 1.1m,
            SystemPromptMode: HomeModelSystemPromptMode.Override,
            SystemPromptOverride: "Review the incoming plan before applying it.",
            Revision: 1);
}
