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

    [Fact]
    public void Takeover_opt_in_gates_fallback_members_but_not_primary_or_authored()
    {
        var catalogue = FallbackGroupCatalogue.WithDefaultOnly()
            .WithGroup(FallbackGroup.Create("g", "G", "alpha", ["beta", "gamma"],
                takeoverProfileKeys: ["gamma"]));
        // beta is eligible but did not opt into takeover, so gamma wins for fallbacks.
        Assert.Equal("gamma", catalogue.ResolveGroup("g", Eligible("beta", "gamma")));
        Assert.Equal("gamma", catalogue.ResolveExplicitModel("alpha", "g", Eligible("beta", "gamma")));
        // The primary needs no takeover flag.
        Assert.Equal("alpha", catalogue.ResolveGroup("g", Eligible("alpha", "gamma")));
        Assert.Throws<ArgumentException>(() =>
            FallbackGroup.Create("bad", "Bad", "alpha", ["beta"], takeoverProfileKeys: ["delta"]));
    }

    [Fact]
    public void Binding_substitutes_persists_scope_and_fails_back_on_recovery_probe()
    {
        var catalogue = FallbackGroupCatalogue.WithDefaultOnly()
            .WithGroup(FallbackGroup.Create("workers", "Workers", "alpha", ["beta"]))
            .WithGroup(FallbackGroup.Create("review", "Review", "alpha", ["gamma"]));
        var binding = FallbackBinding.Resolve("proc-1:node:work", "alpha", "workers", catalogue,
            Eligible("beta", "gamma"));
        Assert.NotNull(binding);
        Assert.Equal("beta", binding!.EffectiveProfileKey);
        Assert.Null(FallbackBinding.Resolve("proc-1:node:work", "alpha", "workers", catalogue, Eligible()));

        // Probe while alpha is still down: no change, no spurious history.
        var probed = binding.ProbeForFailback(catalogue, Eligible("beta"));
        Assert.Equal("beta", probed.EffectiveProfileKey);
        Assert.Equal(binding.History.Count, probed.History.Count);

        // Alpha recovers: failback promotes it and records the transition.
        var recovered = binding.ProbeForFailback(catalogue, Eligible("alpha", "beta"));
        Assert.Equal("alpha", recovered.EffectiveProfileKey);
        Assert.Equal("failback", recovered.History[^1].Kind);
        Assert.Equal("beta", recovered.History[^1].FromProfileKey);
        Assert.Equal("alpha", recovered.History[^1].ToProfileKey);

        // Group scope: the same authored profile in the review group is unaffected.
        var reviewBinding = FallbackBinding.Resolve("proc-1:node:review", "alpha", "review", catalogue,
            Eligible("gamma"));
        Assert.Equal("gamma", reviewBinding!.EffectiveProfileKey);

        // Failure advances within the same chain only.
        var advanced = binding.AdvanceAfterFailure(catalogue, Eligible("alpha"));
        Assert.Null(advanced);
    }
}
