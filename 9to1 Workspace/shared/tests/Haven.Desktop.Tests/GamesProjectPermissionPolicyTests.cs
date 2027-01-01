using HavenOS.Home.Core;
using HomePermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Tests;

/// <summary>Home classifies a read of the already-selected local project as the
/// read-only, reversible read it is. Writing a project setup remains an explicit,
/// non-reversible, per-action approval.</summary>
public sealed class GamesProjectPermissionPolicyTests
{
    [Fact]
    public void Reading_the_selected_or_current_project_is_a_reversible_read_without_a_write_effect()
    {
        var selected = new HomeDeveloperProjectReadActionPolicySource()
            .TryGet("dev", HomeDeveloperProjectReadAdmissionSource.ReadAction);
        var current = new HomeColdProjectReadActionPolicySource()
            .TryGet("dev", HomeColdProjectReadReconciliation.ReadAction);
        foreach (var policy in new[] { selected, current })
        {
            Assert.NotNull(policy);
            Assert.Equal(HomePermissionRisk.Routine, policy.Risk);
            Assert.True(policy.IsReversible);
            Assert.False(policy.HasExternalSideEffects);
            // Reading still needs its own explicit approval each time; this fixes the
            // classification, not the approval contract for a local read.
            Assert.True(policy.RequiresPerActionApproval);
        }
        // The read policy sources do not silently register the setup write action.
        Assert.Null(new HomeDeveloperProjectReadActionPolicySource()
            .TryGet("dev", HomeDeveloperProjectSetupPermissionSource.SetupAction));
        Assert.Null(new HomeColdProjectReadActionPolicySource()
            .TryGet("dev", HomeDeveloperProjectSetupPermissionSource.SetupAction));
    }

    [Fact]
    public void Creating_a_project_setup_remains_an_explicit_non_reversible_approval()
    {
        var setup = new HomeDeveloperProjectSetupActionPolicySource()
            .TryGet("dev", HomeDeveloperProjectSetupPermissionSource.SetupAction);
        Assert.NotNull(setup);
        Assert.Equal(HomePermissionRisk.High, setup.Risk);
        Assert.False(setup.IsReversible);
        Assert.True(setup.RequiresPerActionApproval);
        // Reading and writing are separate action contracts, not one blanket permission.
        Assert.Null(new HomeDeveloperProjectSetupActionPolicySource()
            .TryGet("dev", HomeDeveloperProjectReadAdmissionSource.ReadAction));
    }
}
