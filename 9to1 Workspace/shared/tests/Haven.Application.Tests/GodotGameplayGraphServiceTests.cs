using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotGameplayGraphServiceTests
{
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-graph-store-" + Guid.NewGuid().ToString("N"));
        public GodotGameplayGraphService Service { get; }
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n");
            var workspace = new LocalGodotProjectWorkspace();
            Service = new(workspace, workspace);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private static GamesGameplayGraph Ready()
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        var ready = Guid.NewGuid();
        return graph.AddNode(new(ready, GamesGameplayGraph.OnReady), new(ready, 20, 30), graph.Graph.Revision);
    }

    [Fact]
    public async Task Saves_and_reopens_graph_with_conflict_checked_existing_workspace()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var graph = Ready();
        var saved = await fixture.Service.CreateAsync(fixture.Root, "logic.9to1graph.json", graph, token);
        var reopened = await fixture.Service.OpenAsync(fixture.Root, saved.Source.RelativePath, token);
        Assert.Equal(saved.Source.Sha256, reopened.Source.Sha256);
        var edited = graph.SetNodeState(graph.States.Single() with { X = 100 }, graph.Graph.Revision);
        var updated = await fixture.Service.SaveAsync(reopened, edited, token);
        Assert.Equal(edited.Serialize(), (await fixture.Service.OpenAsync(fixture.Root, saved.Source.RelativePath, token)).Graph.Serialize());
        Assert.NotEqual(saved.Source.Sha256, updated.Source.Sha256);
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.SaveAsync(saved, edited, token));
        Assert.Equal(edited.Serialize(), File.ReadAllText(Path.Combine(fixture.Root, saved.Source.RelativePath)));
    }

    [Fact]
    public async Task Export_is_explicit_pinned_nonoverwriting_and_does_not_attach_or_run()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var graph = Ready();
        var saved = await fixture.Service.CreateAsync(fixture.Root, "logic.9to1graph.json", graph, token);
        var config = File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot"));
        File.WriteAllText(Path.Combine(fixture.Root, "hand.cs"), "using Godot;\n\npublic partial class hand : Node2D\n{\n}\n");
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ExportNewScriptAsync(saved, "hand.cs", token));
        Assert.Equal("using Godot;\n\npublic partial class hand : Node2D\n{\n}\n", File.ReadAllText(Path.Combine(fixture.Root, "hand.cs")));
        var generated = await fixture.Service.ExportNewScriptAsync(saved, "generated.cs", token);
        Assert.Equal(graph.CompileCsharp("generated", graph.Graph.Revision), generated.Text);
        Assert.Equal(generated.Text, File.ReadAllText(Path.Combine(fixture.Root, "generated.cs")));
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ExportNewScriptAsync(saved, "generated.cs", token));
        Assert.Equal(config, File.ReadAllBytes(Path.Combine(fixture.Root, "project.godot")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".godot")));
    }

    [Fact]
    public async Task Stale_or_incomplete_graph_never_creates_script_and_wrong_identity_never_saves()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var graph = Ready();
        var saved = await fixture.Service.CreateAsync(fixture.Root, "logic.9to1graph.json", graph, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SaveAsync(saved, Ready(), token));
        var draft = graph.RemoveNode(graph.Graph.Nodes.Single().NodeID, graph.Graph.Revision);
        var updated = await fixture.Service.SaveAsync(saved, draft, token);
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ExportNewScriptAsync(saved, "stale.cs", token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExportNewScriptAsync(updated, "incomplete.cs", token));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "stale.cs")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "incomplete.cs")));
    }

    [Fact]
    public async Task Existing_graph_and_unrelated_file_cannot_be_overwritten_by_create()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var graph = Ready();
        var saved = await fixture.Service.CreateAsync(fixture.Root, "logic.9to1graph.json", graph, token);
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.CreateAsync(fixture.Root, saved.Source.RelativePath, Ready(), token));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.CreateAsync(fixture.Root, "project.godot", graph, token));
        Assert.Equal(saved.Source.Text, File.ReadAllText(Path.Combine(fixture.Root, saved.Source.RelativePath)));
    }
}
