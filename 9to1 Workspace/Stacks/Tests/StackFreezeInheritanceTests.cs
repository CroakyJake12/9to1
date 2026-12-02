using System.Text;
using Xunit;

namespace HavenOS.Apps.Stacks.Tests;

public sealed class StackFreezeInheritanceTests
{
    private static readonly StackActor Manager = new("freeze-owner", Enum.GetValues<StackCapability>().ToHashSet());
    private static readonly StackActor Contributor = new("domain-author",
        new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute, StackCapability.CreateDomain });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task New_descendants_persist_and_enforce_inherited_scope_through_both_creation_interfaces(
        bool genericCreation, bool timeElapsed)
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stacks-freeze-inheritance", Guid.NewGuid().ToString("N"));
        var clock = new FreezeClock(new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero));
        var store = new JsonFileStackProjectStore(directory);
        var engine = new StackEngine(store, clock);
        var main = await engine.CreateProjectAsync(new("Inherited boundary", StackStorageMode.Files, directory), Manager);
        await engine.ApplyChangeAsync(main.Id, Change("locked/source.txt", "held source"), Manager);
        await engine.CreateCommitAsync(main.Id, "Base", Manager);
        var selected = await engine.CreateDomainAsync(main.Id, "Selected", Contributor);
        var neighbour = await engine.CreateDomainAsync(main.Id, "Neighbour", Contributor);
        var freeze = await engine.CreateFreezeAsync(main.Id, "locked", [selected.Id],
            "Keep the selected subtree stable", clock.Now.AddMinutes(1), null, Manager);
        await engine.ApplyChangeAsync(main.Id, Change("locked/source.txt", "incoming source"), Manager);
        await engine.CreateCommitAsync(main.Id, "Held upstream", Manager);
        if (timeElapsed) clock.Now = clock.Now.AddMinutes(2);

        Task<StackDomainSnapshot> CreateTwig(Guid parent, string name) => genericCreation
            ? engine.CreateDomainAsync(parent, name, Contributor) : engine.CreateTwigAsync(parent, name, Contributor);
        Task<StackDomainSnapshot> CreateLeaf(Guid parent, string name) => genericCreation
            ? engine.CreateDomainAsync(parent, name, Contributor) : engine.CreateLeafAsync(parent, name, Contributor);
        var twig = await CreateTwig(selected.Id, "New twig");
        var leaf = await CreateLeaf(twig.Id, "New leaf");
        var neighbourTwig = await CreateTwig(neighbour.Id, "Outside twig");
        var neighbourLeaf = await CreateLeaf(neighbourTwig.Id, "Outside leaf");

        // Read the durable manifest and reopen the production engine. Neither the
        // caller's authority nor elapsed wall time creates a boundary exception.
        var recorded = Assert.Single((await store.LoadAsync()).Freezes);
        Assert.Equal(freeze.Id, recorded.Id);
        Assert.Equal(StackFreezeState.Active, recorded.State);
        Assert.True(recorded.DescendantDomainIds.SetEquals([selected.Id, twig.Id, leaf.Id]));
        engine = new StackEngine(new JsonFileStackProjectStore(directory), clock);
        await engine.OpenProjectAsync();
        foreach (var domain in new[] { twig.Id, leaf.Id })
        {
            var effective = await engine.GetEffectiveTreeAsync(domain, Contributor);
            Assert.Equal("held source", Encoding.UTF8.GetString(effective.Files["locked/source.txt"].Content));
            var blocked = await Assert.ThrowsAsync<StackFailureException>(() =>
                engine.ApplyChangeAsync(domain, Change("locked/new.txt", "must not write"), Contributor));
            Assert.Equal(StackFailureCode.FreezeActive, blocked.Code);
            await engine.ApplyChangeAsync(domain, Change("outside.txt", "ordinary editable source"), Contributor);
            var rename = await Assert.ThrowsAsync<StackFailureException>(() => engine.ApplyChangeAsync(domain,
                new(StackMutationKind.Rename, "outside.txt", RenameTo: "locked/moved.txt"), Contributor));
            Assert.Equal(StackFailureCode.FreezeActive, rename.Code);
        }
        await engine.ApplyChangeAsync(neighbourLeaf.Id, Change("locked/new.txt", "outside the selected subtree"), Contributor);
        Assert.Equal("outside the selected subtree", Encoding.UTF8.GetString(
            (await engine.GetEffectiveTreeAsync(neighbourLeaf.Id, Contributor)).Files["locked/new.txt"].Content));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Thawed_or_reconciled_expired_boundaries_do_not_expand_into_new_descendants(bool early)
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stacks-freeze-inheritance", Guid.NewGuid().ToString("N"));
        var clock = new FreezeClock(new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero));
        var store = new JsonFileStackProjectStore(directory);
        var engine = new StackEngine(store, clock);
        var main = await engine.CreateProjectAsync(new("Completed boundary", StackStorageMode.Files, directory), Manager);
        var branch = await engine.CreateDomainAsync(main.Id, "Selected", Contributor);
        var freeze = await engine.CreateFreezeAsync(main.Id, null, [branch.Id], "Review complete",
            clock.Now.AddMinutes(1), null, Manager);
        if (!early) clock.Now = clock.Now.AddMinutes(2);
        await engine.ThawFreezeAsync(freeze.Id, early, hasInProgressOperations: false, Manager);
        var twig = await engine.CreateTwigAsync(branch.Id, "After review", Contributor);
        var leaf = await engine.CreateDomainAsync(twig.Id, "Editable leaf", Contributor);
        await engine.ApplyChangeAsync(leaf.Id, Change("source.txt", "saved"), Contributor);

        var recorded = Assert.Single((await store.LoadAsync()).Freezes);
        Assert.Equal(early ? StackFreezeState.Thawed : StackFreezeState.Expired, recorded.State);
        Assert.True(recorded.DescendantDomainIds.SetEquals([branch.Id]));
        Assert.Equal("saved", Encoding.UTF8.GetString(
            (await engine.GetEffectiveTreeAsync(leaf.Id, Contributor)).Files["source.txt"].Content));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Typed_child_creation_refuses_pruned_parents_without_source_effects(bool twigParent)
    {
        var directory = Path.Combine(Path.GetTempPath(), "9to1-stacks-freeze-inheritance", Guid.NewGuid().ToString("N"));
        var store = new JsonFileStackProjectStore(directory);
        var engine = new StackEngine(store);
        var main = await engine.CreateProjectAsync(new("Pruned hierarchy", StackStorageMode.Files, directory), Manager);
        var branch = await engine.CreateDomainAsync(main.Id, "Branch", Contributor);
        var parent = twigParent ? await engine.CreateTwigAsync(branch.Id, "Twig", Contributor) : branch;
        await engine.PruneDomainAsync(parent.Id, Manager with { TwoFactorVerified = true });
        var manifest = Path.Combine(directory, JsonFileStackProjectStore.ManifestRelativePath);
        var before = await File.ReadAllBytesAsync(manifest);

        var refused = await Assert.ThrowsAsync<StackFailureException>(() => twigParent
            ? engine.CreateLeafAsync(parent.Id, "Must not create", Contributor)
            : engine.CreateTwigAsync(parent.Id, "Must not create", Contributor));

        Assert.Equal(StackFailureCode.DomainNotFound, refused.Code);
        Assert.Equal(before, await File.ReadAllBytesAsync(manifest));
        Assert.DoesNotContain((await store.LoadAsync()).Domains, domain => domain.Name == "Must not create");
    }

    private static StackMutation Change(string path, string text) =>
        new(StackMutationKind.Upsert, path, new(Encoding.UTF8.GetBytes(text)));

    private sealed class FreezeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
