using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Advanced Role Settings (s13.C.15–C.17): authored order and labels, honest
/// refusals for unsupported values, and profile-owned durable persistence with compare-and-swap.
/// These are saved orchestration preferences, not proof of a scheduled role or admitted worker.</summary>
public sealed class HomeModelRoleSettingsTests
{
    [Fact]
    public void Authored_orders_match_the_specified_role_settings()
    {
        Assert.Equal(
        [
            HomeModelRoleType.Default,
            HomeModelRoleType.Mentor,
            HomeModelRoleType.Coordinator,
            HomeModelRoleType.Worker,
            HomeModelRoleType.SwarmWorker,
            HomeModelRoleType.Review,
            HomeModelRoleType.Safety,
        ], HomeModelRoleSettingsEditor.TypeOrder);
        Assert.Equal(
        [
            HomeModelRoleLoadTrigger.Automatically,
            HomeModelRoleLoadTrigger.OnDemand,
            HomeModelRoleLoadTrigger.OnStartup,
            HomeModelRoleLoadTrigger.WhenIdle,
            HomeModelRoleLoadTrigger.WhenAssigned,
            HomeModelRoleLoadTrigger.OnFailover,
            HomeModelRoleLoadTrigger.Manually,
            HomeModelRoleLoadTrigger.PlanRequirement,
            HomeModelRoleLoadTrigger.Custom,
        ], HomeModelRoleSettingsEditor.LoadTriggerOrder);
        Assert.Equal(
        [
            HomeModelRoleUnloadTrigger.Automatically,
            HomeModelRoleUnloadTrigger.AfterTaskCompletion,
            HomeModelRoleUnloadTrigger.AfterInactivity,
            HomeModelRoleUnloadTrigger.WhenResourcesNeeded,
            HomeModelRoleUnloadTrigger.Never,
        ], HomeModelRoleSettingsEditor.UnloadTriggerOrder);
        Assert.Equal(
        [
            HomeModelRoleReviewRequirement.Automatically,
            HomeModelRoleReviewRequirement.AlwaysReview,
            HomeModelRoleReviewRequirement.ConsequentialActions,
            HomeModelRoleReviewRequirement.FinalOutput,
            HomeModelRoleReviewRequirement.None,
        ], HomeModelRoleSettingsEditor.ReviewOrder);
        Assert.Equal(
        [
            HomeModelCoordinationChoice.Automatic,
            HomeModelCoordinationChoice.None,
        ], HomeModelRoleSettingsEditor.CoordinationOrder);
        Assert.Equal("Swarm Worker", HomeModelRoleSettingsEditor.TypeLabel(HomeModelRoleType.SwarmWorker));
        Assert.Contains("Plan Requirement", HomeModelRoleSettingsEditor.LoadTriggerLabel(
            HomeModelRoleLoadTrigger.PlanRequirement));
        Assert.Equal("Auto", HomeModelRoleSettingsEditor.CoordinationLabel(
            HomeModelCoordinationChoice.Automatic));
    }

    [Fact]
    public void A_default_settings_draft_is_valid_and_states_the_orchestration_boundary()
    {
        var validation = HomeModelRoleSettingsEditor.Validate(Draft());

        Assert.True(validation.Succeeded);
        Assert.Contains("scheduler admission", validation.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not prove", validation.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("worker", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_custom_load_condition_is_required_only_for_the_custom_trigger()
    {
        var missing = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            LoadTrigger = HomeModelRoleLoadTrigger.Custom,
            CustomLoadCondition = "  ",
        });
        Assert.False(missing.Succeeded);
        Assert.Contains("custom load condition", missing.Explanation, StringComparison.OrdinalIgnoreCase);

        var other = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            LoadTrigger = HomeModelRoleLoadTrigger.WhenIdle,
            CustomLoadCondition = "",
        });
        Assert.True(other.Succeeded);

        var custom = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            LoadTrigger = HomeModelRoleLoadTrigger.Custom,
            CustomLoadCondition = "When the review queue has more than three pending items",
        });
        Assert.True(custom.Succeeded);
        Assert.Contains("not translated", custom.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unknown_enum_values_are_refused_rather_than_mapped_to_a_supported_level()
    {
        var validation = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            RoleType = (HomeModelRoleType)99,
            PreferredMentor = (HomeModelCoordinationChoice)42,
        });

        Assert.False(validation.Succeeded);
        Assert.Contains("authored role settings", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Size_and_range_refusals_carry_the_real_counts()
    {
        var instructions = HomeModelRoleSettingsEditor.Validate(Draft() with
            { CustomRoleInstructions = new string('i', HomeModelRoleSettingsEditor.MaximumCustomRoleInstructionsLength + 1) });
        var condition = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            LoadTrigger = HomeModelRoleLoadTrigger.Custom,
            CustomLoadCondition = new string('c', HomeModelRoleSettingsEditor.MaximumCustomLoadConditionLength + 1),
        });
        var escalation = HomeModelRoleSettingsEditor.Validate(Draft() with
            { EscalationConditions = new string('e', HomeModelRoleSettingsEditor.MaximumEscalationConditionsLength + 1) });
        var independence = HomeModelRoleSettingsEditor.Validate(Draft() with { Independence = 101 });
        var priority = HomeModelRoleSettingsEditor.Validate(Draft() with { RolePriority = -1 });
        var instances = HomeModelRoleSettingsEditor.Validate(Draft() with { MaximumInstances = 0 });
        var inactivity = HomeModelRoleSettingsEditor.Validate(Draft() with
        {
            UnloadTrigger = HomeModelRoleUnloadTrigger.AfterInactivity,
            InactivityMinutes = 0,
        });

        Assert.False(instructions.Succeeded);
        Assert.Contains("4,001", instructions.Explanation);
        Assert.Contains("4,000", instructions.Explanation);
        Assert.False(condition.Succeeded);
        Assert.Contains("501", condition.Explanation);
        Assert.False(escalation.Succeeded);
        Assert.Contains("1,001", escalation.Explanation);
        Assert.False(independence.Succeeded);
        Assert.Contains("0–100", independence.Explanation);
        Assert.False(priority.Succeeded);
        Assert.Contains("0–100", priority.Explanation);
        Assert.False(instances.Succeeded);
        Assert.Contains("1–64", instances.Explanation);
        Assert.False(inactivity.Succeeded);
        Assert.Contains("inactivity interval", inactivity.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Disabling_the_role_does_not_claim_to_delete_the_role_or_profile()
    {
        var validation = HomeModelRoleSettingsEditor.Validate(Draft() with { RoleEnabled = false });

        Assert.True(validation.Succeeded);
        Assert.Contains("does not delete", validation.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Role_settings_are_durable_owner_scoped_and_refuse_a_stale_revision()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-role-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var keyA = HomeModelRoleSettingsRepository.ProfileKey("profile-a", modelKey);
            var keyB = HomeModelRoleSettingsRepository.ProfileKey("profile-b", modelKey);
            var first = new HomeModelRoleSettingsRepository(new FileHomeCoreStateStore(path));
            var saved = await first.SaveAsync(Draft(keyA, "profile-a", modelKey), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);

            var reopened = new HomeModelRoleSettingsRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(keyA);
            Assert.NotNull(read);
            Assert.Equal(HomeModelRoleType.Worker, read!.RoleType);
            Assert.Equal(HomeModelRoleLoadTrigger.WhenAssigned, read.LoadTrigger);
            Assert.Equal(42, read.Independence);
            Assert.Equal(HomeModelRoleReviewRequirement.ConsequentialActions, read.ReviewRequirements);

            var stale = await reopened.SaveAsync(Draft(keyA, "profile-a", modelKey) with
            {
                RoleType = HomeModelRoleType.Safety,
                Revision = 2,
            }, expectedRevision: 0);
            Assert.Null(stale);
            Assert.Equal(HomeModelRoleType.Worker, (await reopened.GetAsync(keyA))!.RoleType);

            var updated = await reopened.SaveAsync(Draft(keyA, "profile-a", modelKey) with
            {
                RoleType = HomeModelRoleType.Safety,
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Equal(HomeModelRoleType.Safety, updated!.RoleType);

            // Another authenticated profile cannot claim this key, and sees no record of its own.
            var claimed = await reopened.SaveAsync(Draft(keyA, "profile-b", modelKey) with { Revision = 3 }, 2);
            Assert.Null(claimed);
            Assert.Equal(HomeModelRoleType.Safety, (await reopened.GetAsync(keyA))!.RoleType);
            Assert.Null(await reopened.GetAsync(keyB));
            Assert.Null(await reopened.GetAsync(""));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Invalid_settings_are_refused_by_the_durable_repository()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-role-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var key = HomeModelRoleSettingsRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelRoleSettingsRepository(new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(Draft(key, "profile-a", modelKey) with
            {
                LoadTrigger = HomeModelRoleLoadTrigger.Custom,
                CustomLoadCondition = "",
            }, 0));
            Assert.Null(await repository.GetAsync(key));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HomeModelRoleSettingsRecord Draft(string stableKey = "1:a12:provider:model:current",
        string profileId = "profile-a", string modelKey = "provider:model:current") =>
        new(stableKey, profileId, modelKey,
            RoleEnabled: true,
            RoleType: HomeModelRoleType.Worker,
            CustomRoleInstructions: "Review incoming design screenshots before approving a release.",
            LoadTrigger: HomeModelRoleLoadTrigger.WhenAssigned,
            CustomLoadCondition: string.Empty,
            AllowModelAssignment: true,
            PreferredMentor: HomeModelCoordinationChoice.Automatic,
            PreferredCoordinator: HomeModelCoordinationChoice.None,
            Independence: 42,
            ReviewRequirements: HomeModelRoleReviewRequirement.ConsequentialActions,
            EscalationConditions: "Escalate when a release approval is blocked.",
            UnloadTrigger: HomeModelRoleUnloadTrigger.AfterTaskCompletion,
            InactivityMinutes: 15,
            RolePriority: 60,
            AllowResourcePreemption: false,
            AllowBackgroundExecution: true,
            MaximumInstances: 2,
            Revision: 1);
}
