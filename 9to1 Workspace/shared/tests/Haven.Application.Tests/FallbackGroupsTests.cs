using Xunit;

namespace Haven.Application.Tests;

// s13.C.20 Fallback Groups: permanent Default, stable ids, scoped resolution that never
// silently substitutes another group. Eligibility is supplied by the caller, mirroring the
// capability/role/permission/admission gates of the real runtime; no policy is invented here.
public sealed class FallbackGroupsTests
{
    private static FallbackGroupCatalogue Catalogue() =>
        FallbackGroupCatalogue.WithDefaultOnly()
            .WithGroup(FallbackGroup.Create("default", "Default", "alpha", ["beta", "gamma"]))
            .WithGroup(FallbackGroup.Create("swarm", "Swarm", "delta", ["epsilon"]))
            .WithGroup(FallbackGroupCatalogue.NewRoleTemplate("Mentor", "mentor-1", ["mentor-2"]));

    private static Func<string, bool> Eligible(params string[] keys)
    {
        var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        return set.Contains;
    }

    [Fact]
    public void Default_group_is_always_present_and_cannot_be_removed()
    {
        var catalogue = Catalogue();
        Assert.NotNull(catalogue.Find("default"));
        Assert.True(catalogue.Find("default")!.IsDefault);
        Assert.Throws<InvalidOperationException>(() => catalogue.WithoutGroup("default"));
        Assert.Throws<InvalidOperationException>(() => catalogue.WithoutGroup("DEFAULT"));
    }

    [Fact]
    public void Direct_group_reference_resolves_highest_priority_eligible_member()
    {
        Assert.Equal("beta", Catalogue().ResolveGroup("default", Eligible("beta", "gamma")));
        Assert.Equal("alpha", Catalogue().ResolveGroup("default", Eligible("alpha", "beta")));
        Assert.Null(Catalogue().ResolveGroup("default", Eligible()));
        Assert.Null(Catalogue().ResolveGroup("unknown-group", Eligible("alpha", "beta")));
    }

    [Fact]
    public void Inherited_binding_uses_default_group_only()
    {
        Assert.Equal("gamma", Catalogue().ResolveGroup(null, Eligible("gamma", "delta")));
        Assert.Null(Catalogue().ResolveGroup(null, Eligible("delta")));
    }

    [Fact]
    public void Explicit_model_keeps_authored_model_then_uses_its_group_chain()
    {
        var catalogue = Catalogue();
        Assert.Equal("alpha", catalogue.ResolveExplicitModel("alpha", "default", Eligible("alpha", "beta")));
        Assert.Equal("beta", catalogue.ResolveExplicitModel("alpha", "default", Eligible("beta")));
        Assert.Equal("epsilon", catalogue.ResolveExplicitModel("delta", "swarm", Eligible("epsilon")));
    }

    [Fact]
    public void Explicit_model_never_substitutes_another_group_or_disabled_failover()
    {
        var catalogue = Catalogue();
        Assert.Null(catalogue.ResolveExplicitModel("alpha", "missing", Eligible("beta")));
        Assert.Null(catalogue.ResolveExplicitModel("alpha", "default", Eligible("beta"), failoverEnabled: false));
        Assert.Null(catalogue.ResolveExplicitModel("alpha", "swarm", Eligible("beta", "gamma")));
    }

    [Fact]
    public void A_profile_may_belong_to_multiple_groups_at_different_positions()
    {
        var catalogue = Catalogue()
            .WithGroup(FallbackGroup.Create("review", "Review", "beta", ["alpha"]));
        Assert.Equal("beta", catalogue.ResolveGroup("review", Eligible("alpha", "beta")));
        Assert.Equal("alpha", catalogue.ResolveGroup("default", Eligible("alpha", "beta")));
    }

    [Fact]
    public void Role_template_group_uses_stable_template_identity()
    {
        var catalogue = Catalogue();
        var template = catalogue.Find("role:Mentor");
        Assert.NotNull(template);
        Assert.Equal("Mentor", template!.Name);
        Assert.Equal("mentor-2", catalogue.ResolveGroup("role:Mentor", Eligible("mentor-2")));
        Assert.Throws<ArgumentException>(() => FallbackGroupCatalogue.NewRoleTemplate("NoSuchRole"));
    }

    [Fact]
    public void Duplicate_membership_is_refused_and_removal_keeps_other_groups()
    {
        Assert.Throws<ArgumentException>(() =>
            FallbackGroup.Create("g", "G", "alpha", ["beta", "ALPHA"]));
        var catalogue = Catalogue().WithoutGroup("swarm");
        Assert.Null(catalogue.Find("swarm"));
        Assert.NotNull(catalogue.Find("default"));
        Assert.Throws<ArgumentException>(() => catalogue.WithoutGroup("swarm"));
    }

    [Fact]
    public void Chain_is_primary_then_ordered_distinct_fallbacks()
    {
        var group = FallbackGroup.Create("g", "G", "alpha", ["beta", "gamma"]);
        Assert.Equal(["alpha", "beta", "gamma"], group.Chain.ToArray());
        var unset = FallbackGroup.Create("default", "Default");
        Assert.Empty(unset.Chain);
        Assert.Null(FallbackGroupCatalogue.WithDefaultOnly().ResolveGroup(null, Eligible("alpha")));
    }
}
