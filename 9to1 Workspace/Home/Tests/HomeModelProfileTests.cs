using Dulche.Runtime;
using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Model Hub profile editor: the authored section order, honest validation and
/// profile-owned durable persistence with compare-and-swap.</summary>
public sealed class HomeModelProfileTests
{
    [Fact]
    public void Section_order_matches_the_authored_profile_editor_and_Model_Details_is_expanded_first()
    {
        Assert.Equal(
        [
            HomeModelProfileSection.ModelDetails,
            HomeModelProfileSection.ResponsePreferences,
            HomeModelProfileSection.ModelProfile,
            HomeModelProfileSection.BasicRoleSettings,
            HomeModelProfileSection.AdvancedRoleSettings,
            HomeModelProfileSection.InferenceSettings,
            HomeModelProfileSection.AdvancedResponseSettings,
            HomeModelProfileSection.AdvancedInferenceSettings,
            HomeModelProfileSection.AdvancedPermissionOptions,
            HomeModelProfileSection.Mesh,
        ], HomeModelProfileEditor.SectionOrder);
        Assert.True(HomeModelProfileEditor.IsExpandedByDefault(HomeModelProfileSection.ModelDetails));
        Assert.False(HomeModelProfileEditor.IsExpandedByDefault(HomeModelProfileSection.BasicRoleSettings));
        Assert.Equal("Model Details", HomeModelProfileEditor.Label(HomeModelProfileSection.ModelDetails));
        Assert.Equal("Advanced Permission Options", HomeModelProfileEditor.Label(HomeModelProfileSection.AdvancedPermissionOptions));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_profile_requires_a_non_blank_name(string? name)
    {
        var validation = HomeModelProfileEditor.Validate(name, "description", "review screenshots");

        Assert.False(validation.Succeeded);
        Assert.Equal("ProfileNameRequired", validation.Code);
        Assert.Null(validation.DisplayName);
    }

    [Fact]
    public void Profile_validation_trims_values_and_states_the_role_boundary()
    {
        var validation = HomeModelProfileEditor.Validate("  Review model  ", "  Reviews designs  ", "  visual review  ");

        Assert.True(validation.Succeeded);
        Assert.Equal("Review model", validation.DisplayName);
        Assert.Equal("Reviews designs", validation.Description);
        Assert.Equal("visual review", validation.RoleDescription);
        Assert.Contains("weights", validation.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permissions", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Oversized_profile_fields_are_refused_with_the_real_counts()
    {
        var name = HomeModelProfileEditor.Validate(new string('n', HomeModelProfileEditor.MaximumDisplayNameLength + 1), "", "");
        var description = HomeModelProfileEditor.Validate("Profile", new string('d', HomeModelProfileEditor.MaximumDescriptionLength + 1), "");
        var role = HomeModelProfileEditor.Validate("Profile", "", new string('r', HomeModelProfileEditor.MaximumRoleDescriptionLength + 1));

        Assert.Equal("ProfileNameTooLong", name.Code);
        Assert.Equal("ProfileDescriptionTooLong", description.Code);
        Assert.Equal("ProfileRoleTooLong", role.Code);
        Assert.Contains("121", name.Explanation);
        Assert.Contains("2,001", description.Explanation);
        Assert.Contains("4,001", role.Explanation);
    }

    [Fact]
    public async Task Profile_is_durable_across_store_instances_and_a_stale_revision_cannot_overwrite_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-profile-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var stableKey = HomeModelProfileRepository.ProfileKey("profile-a", modelKey);
            var first = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var saved = await first.SaveAsync(new(stableKey, "profile-a", modelKey,
                "Design review", "Reviews designs", "visual review", ShowInPicker: true, Revision: 1), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.True(saved!.ShowInPicker);

            var reopened = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(stableKey);
            Assert.NotNull(read);
            Assert.Equal("Design review", read!.DisplayName);
            Assert.Equal("visual review", read.RoleDescription);
            Assert.Equal(1, read.Revision);

            var stale = await reopened.SaveAsync(new(stableKey, "profile-a", modelKey,
                "Changed elsewhere", "", "", ShowInPicker: false, Revision: 2), expectedRevision: 0);
            Assert.Null(stale);
            var unchanged = await reopened.GetAsync(stableKey);
            Assert.Equal("Design review", unchanged!.DisplayName);
            Assert.True(unchanged.ShowInPicker);

            var updated = await reopened.SaveAsync(new(stableKey, "profile-a", modelKey,
                "Design review", "Reviews designs", "visual review", ShowInPicker: false, Revision: 2), expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Equal(2, updated!.Revision);
            Assert.False(updated.ShowInPicker);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task A_profile_is_owned_by_the_authenticated_profile_and_cannot_be_shared()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-profile-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var repository = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var keyA = HomeModelProfileRepository.ProfileKey("profile-a", modelKey);
            var keyB = HomeModelProfileRepository.ProfileKey("profile-b", modelKey);
            Assert.NotEqual(keyA, keyB);

            Assert.NotNull(await repository.SaveAsync(new(keyA, "profile-a", modelKey,
                "Profile A", "", "", ShowInPicker: true, Revision: 1), 0));
            // Claiming another profile's stable key is refused by the durable decode.
            var refused = await repository.SaveAsync(new(keyA, "profile-b", modelKey,
                "Profile B", "", "", ShowInPicker: false, Revision: 2), 1);
            Assert.Null(refused);
            Assert.Equal("Profile A", (await repository.GetAsync(keyA))!.DisplayName);
            Assert.Null(await repository.GetAsync(keyB));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Listing_profiles_returns_only_the_owners_records_with_their_picker_visibility()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-profile-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var shownKey = new ModelIdentity("Provider", "shown").StableKey;
            var hiddenKey = new ModelIdentity("Provider", "hidden").StableKey;
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey("profile-a", shownKey), "profile-a", shownKey,
                "Shown", "", "", ShowInPicker: true, Revision: 1), 0));
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey("profile-a", hiddenKey), "profile-a", hiddenKey,
                "Hidden", "", "", ShowInPicker: false, Revision: 1), 0));
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey("profile-b", shownKey), "profile-b", shownKey,
                "Other profile", "", "", ShowInPicker: false, Revision: 1), 0));

            var listed = await repository.ListAsync("profile-a");
            Assert.Equal(new[] { hiddenKey, shownKey }, listed.Select(record => record.ModelStableKey).ToArray());
            Assert.False(listed.Single(record => record.ModelStableKey == hiddenKey).ShowInPicker);
            Assert.True(listed.Single(record => record.ModelStableKey == shownKey).ShowInPicker);
            Assert.Empty(await repository.ListAsync("profile-c"));
            Assert.Empty(await repository.ListAsync(""));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Nicknames_are_trimmed_bounded_and_do_not_claim_a_capability_change()
    {
        var valid = HomeModelNicknameEditor.Validate("  Design reviewer  ", "  Jacob  ");
        Assert.True(valid.Succeeded);
        Assert.Equal("Design reviewer", valid.ModelNickname);
        Assert.Equal("Jacob", valid.UserNickname);
        Assert.Contains("weights", valid.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permissions", valid.Explanation, StringComparison.OrdinalIgnoreCase);

        var model = HomeModelNicknameEditor.Validate(
            new string('m', HomeModelNicknameEditor.MaximumNicknameLength + 1), "");
        var user = HomeModelNicknameEditor.Validate(
            "", new string('u', HomeModelNicknameEditor.MaximumNicknameLength + 1));
        Assert.False(model.Succeeded);
        Assert.False(user.Succeeded);
        Assert.Contains("81", model.Explanation);
        Assert.Contains("80", model.Explanation);
        Assert.Contains("81", user.Explanation);
        Assert.Contains("80", user.Explanation);
    }

    [Fact]
    public async Task Nicknames_are_persisted_with_the_profile_and_oversized_values_are_refused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-profile-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var stableKey = HomeModelProfileRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            Assert.NotNull(await repository.SaveAsync(new(stableKey, "profile-a", modelKey,
                "Design review", "", "visual review", ShowInPicker: true, Revision: 1,
                ModelNickname: "  Design reviewer  ", UserNickname: "  Jacob  "), 0));

            var reopened = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var saved = await reopened.GetAsync(stableKey);
            Assert.Equal("Design reviewer", saved!.ModelNickname);
            Assert.Equal("Jacob", saved.UserNickname);
            Assert.Equal(1, saved.Revision);

            Assert.Null(await reopened.SaveAsync(new(stableKey, "profile-a", modelKey,
                "Design review", "", "visual review", ShowInPicker: true, Revision: 2,
                ModelNickname: new string('m', HomeModelNicknameEditor.MaximumNicknameLength + 1),
                UserNickname: "Jacob"), 1));
            var unchanged = await reopened.GetAsync(stableKey);
            Assert.Equal("Design reviewer", unchanged!.ModelNickname);
            Assert.Equal(1, unchanged.Revision);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Downloaded_profile_listing_keeps_saved_order_role_and_visibility()
    {
        var firstKey = HomeModelProfileRepository.ProfileKey("profile-a", "provider:a:current");
        var secondKey = HomeModelProfileRepository.ProfileKey("profile-a", "provider:b:current");
        var records = new[]
        {
            new HomeModelProfileRecord(secondKey, "profile-a", "provider:b:current",
                "Audit", "Reviews a codebase", "codebase audit", ShowInPicker: false, Revision: 2),
            new HomeModelProfileRecord(firstKey, "profile-a", "provider:a:current",
                "Review", "", "", ShowInPicker: true, Revision: 1),
        };

        var listings = HomeModelProfileCatalogue.Project(records);

        Assert.Equal(new[] { firstKey, secondKey }, listings.Select(listing => listing.StableKey).ToArray());
        Assert.Equal("Review", listings[0].DisplayName);
        Assert.Equal(HomeModelProfileCatalogue.NoRoleSummary, listings[0].RoleSummary);
        Assert.True(listings[0].ShowInPicker);
        Assert.Equal("codebase audit", listings[1].RoleSummary);
        Assert.False(listings[1].ShowInPicker);
        Assert.Empty(HomeModelProfileCatalogue.Project([]));
    }

    [Fact]
    public void Downloaded_profile_listing_refuses_invalid_or_duplicate_saved_records()
    {
        var key = HomeModelProfileRepository.ProfileKey("profile-a", "provider:a:current");
        var valid = new HomeModelProfileRecord(key, "profile-a", "provider:a:current",
            "Review", "", "", ShowInPicker: true, Revision: 1);

        Assert.Throws<InvalidDataException>(() => HomeModelProfileCatalogue.Project(
            [valid, valid with { Revision = 2 }]));
        Assert.Throws<InvalidDataException>(() => HomeModelProfileCatalogue.Project(
            [valid with { ProfileId = "profile-b" }]));
        Assert.Throws<InvalidDataException>(() => HomeModelProfileCatalogue.Project(
            [valid with { DisplayName = "   " }]));
        Assert.Throws<InvalidDataException>(() => HomeModelProfileCatalogue.Project(
            [valid with { Revision = 0 }]));
    }

    [Fact]
    public async Task Repository_refuses_a_blank_profile_name()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-profile-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var stableKey = HomeModelProfileRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(new(stableKey, "profile-a", modelKey,
                "   ", "", "", ShowInPicker: true, Revision: 1), 0));
            Assert.Null(await repository.GetAsync(stableKey));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
