using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 s13.C.5 response preferences: the three memory choices, honest access
/// boundary, bounded personality/instructions and profile/model-scoped durable CAS.</summary>
public sealed class HomeModelResponsePreferenceTests
{
    [Fact]
    public void Memory_offers_the_three_choices_in_order_with_an_honest_access_boundary()
    {
        Assert.Equal(
        [
            HomeModelMemoryMode.On,
            HomeModelMemoryMode.Separate,
            HomeModelMemoryMode.Off,
        ], HomeModelResponsePreferenceEditor.MemoryChoices);
        Assert.Equal("On", HomeModelResponsePreferenceEditor.Label(HomeModelMemoryMode.On));
        Assert.Equal("Separate", HomeModelResponsePreferenceEditor.Label(HomeModelMemoryMode.Separate));
        Assert.Equal("Off", HomeModelResponsePreferenceEditor.Label(HomeModelMemoryMode.Off));
        Assert.Contains("isolated", HomeModelResponsePreferenceEditor.Description(HomeModelMemoryMode.Separate),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not read or write memory",
            HomeModelResponsePreferenceEditor.Description(HomeModelMemoryMode.Off), StringComparison.OrdinalIgnoreCase);

        var validation = HomeModelResponsePreferenceEditor.Validate(HomeModelMemoryMode.Separate,
            "  concise reviews  ", "  prefer short answers  ");
        Assert.True(validation.Succeeded);
        Assert.Equal("concise reviews", validation.Personality);
        Assert.Equal("prefer short answers", validation.CustomInstructions);
        Assert.Contains("do not grant access", validation.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("accounts", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Personality_and_custom_instructions_are_bounded_with_real_counts()
    {
        var personality = HomeModelResponsePreferenceEditor.Validate(HomeModelMemoryMode.On,
            new string('p', HomeModelResponsePreferenceEditor.MaximumPersonalityLength + 1), "");
        var instructions = HomeModelResponsePreferenceEditor.Validate(HomeModelMemoryMode.On, "",
            new string('i', HomeModelResponsePreferenceEditor.MaximumCustomInstructionsLength + 1));

        Assert.Equal("PersonalityTooLong", personality.Code);
        Assert.Equal("CustomInstructionsTooLong", instructions.Code);
        Assert.Contains("4,001", personality.Explanation);
        Assert.Contains("8,001", instructions.Explanation);
    }

    [Fact]
    public async Task Response_preferences_are_durable_profile_owned_and_cannot_overwrite_a_stale_revision()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-response-pref-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var repository = new HomeModelResponsePreferenceRepository(new FileHomeCoreStateStore(path));
            var key = HomeModelResponsePreferenceRepository.ProfileKey("profile-a", modelKey);
            var saved = await repository.SaveAsync(new(key, "profile-a", modelKey,
                HomeModelMemoryMode.Separate, "Concise", "Prefer examples", Revision: 1), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(HomeModelMemoryMode.Separate, saved!.Memory);

            var reopened = new HomeModelResponsePreferenceRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(key);
            Assert.NotNull(read);
            Assert.Equal("Prefer examples", read!.CustomInstructions);
            Assert.Equal(1, read.Revision);

            var stale = await reopened.SaveAsync(new(key, "profile-a", modelKey,
                HomeModelMemoryMode.Off, "", "", Revision: 2), expectedRevision: 0);
            Assert.Null(stale);
            Assert.Equal(HomeModelMemoryMode.Separate, (await reopened.GetAsync(key))!.Memory);

            var updated = await reopened.SaveAsync(new(key, "profile-a", modelKey,
                HomeModelMemoryMode.Off, "", "", Revision: 2), expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Equal(HomeModelMemoryMode.Off, updated!.Memory);

            // Another authenticated profile cannot read or claim this preference.
            var otherKey = HomeModelResponsePreferenceRepository.ProfileKey("profile-b", modelKey);
            Assert.Null(await reopened.GetAsync(otherKey));
            Assert.Null(await reopened.SaveAsync(new(key, "profile-b", modelKey,
                HomeModelMemoryMode.On, "", "", Revision: 3), expectedRevision: 2));
            Assert.Equal(HomeModelMemoryMode.Off, (await reopened.GetAsync(key))!.Memory);
            Assert.Null(await reopened.GetAsync(otherKey));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task An_oversized_or_invalid_preference_is_refused_without_overwriting_the_saved_one()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-response-pref-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelResponsePreferenceRepository(new FileHomeCoreStateStore(path));
            var key = HomeModelResponsePreferenceRepository.ProfileKey("profile-a", "provider:model:current");
            Assert.NotNull(await repository.SaveAsync(new(key, "profile-a", "provider:model:current",
                HomeModelMemoryMode.On, "Calm", "", Revision: 1), expectedRevision: 0));

            var refused = await repository.SaveAsync(new(key, "profile-a", "provider:model:current",
                HomeModelMemoryMode.On, new string('p', HomeModelResponsePreferenceEditor.MaximumPersonalityLength + 1),
                "", Revision: 2), expectedRevision: 1);
            Assert.Null(refused);
            Assert.Equal("Calm", (await repository.GetAsync(key))!.Personality);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
