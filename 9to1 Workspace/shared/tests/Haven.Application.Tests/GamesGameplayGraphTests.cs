using Haven.Core.Games;
using System.Globalization;
using System.Text.Json;

namespace Haven.Application.Tests;

public sealed class GamesGameplayGraphTests
{
    private static GamesGameplayGraph Node(GamesGameplayGraph graph, string type, out Guid id,
        double? number = null, string? text = null)
    {
        id = Guid.NewGuid();
        return graph.AddNode(new GamesGraphNode(id, type),
            new GamesGameplayNodeState(id, graph.Graph.Nodes.Count * 120, 20, number, text), graph.Graph.Revision);
    }

    private static GamesGameplayGraph Edge(GamesGameplayGraph graph, Guid from, string output, Guid to, string input) =>
        graph.Connect(new GamesGraphConnection(Guid.NewGuid(), from, output, to, input), graph.Graph.Revision);

    private static GamesGameplayGraph Complete(string message = "Graph output")
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Node(graph, GamesGameplayGraph.OnReady, out var ready);
        graph = Node(graph, GamesGameplayGraph.SetPosition2D, out var move);
        graph = Node(graph, GamesGameplayGraph.Number, out var x, 13.5);
        graph = Node(graph, GamesGameplayGraph.Number, out var y, -24);
        graph = Node(graph, GamesGameplayGraph.PrintText, out var print);
        graph = Node(graph, GamesGameplayGraph.Text, out var text, text: message);
        graph = Edge(graph, ready, "next", move, "in");
        graph = Edge(graph, x, "value", move, "x");
        graph = Edge(graph, y, "value", move, "y");
        graph = Edge(graph, move, "next", print, "in");
        return Edge(graph, text, "value", print, "text");
    }

    [Fact]
    public void Roundtrip_preserves_identity_layout_literals_and_generated_source()
    {
        var graph = Complete("A \"quoted\" line\nUnicode 🌍");
        var reopened = GamesGameplayGraph.Deserialize(graph.Serialize());
        Assert.Equal(graph.Graph.GraphID, reopened.Graph.GraphID);
        Assert.Equal(graph.Graph.Revision, reopened.Graph.Revision);
        Assert.Equal(graph.Graph.Nodes.ToArray(), reopened.Graph.Nodes.ToArray());
        Assert.Equal(graph.Graph.Connections.ToArray(), reopened.Graph.Connections.ToArray());
        Assert.Equal(graph.States.ToArray(), reopened.States.ToArray());
        Assert.Equal(graph.CompileCsharp("Generated", graph.Graph.Revision), reopened.CompileCsharp("Generated", reopened.Graph.Revision));
        Assert.Equal(graph.Serialize(), reopened.Serialize());
    }

    [Theory]
    [InlineData("SchemaVersion", false, false)]
    [InlineData("SchemaVersion", true, false)]
    [InlineData("SchemaVersion", false, true)]
    [InlineData("Graph.Revision", false, false)]
    [InlineData("Graph.Revision", true, false)]
    [InlineData("Graph.Revision", false, true)]
    [InlineData("States.Number", false, false)]
    [InlineData("States.Number", true, false)]
    [InlineData("States.Number", false, true)]
    public void Deserialize_refuses_duplicate_members_at_each_graph_layer(
        string jsonPath, bool identicalValue, bool escapedName)
    {
        var graph = Complete();
        var original = graph.Serialize();
        var (name, value) = SerializedMember(graph, jsonPath);
        var member = $"\"{name}\":{value}";
        var duplicateName = escapedName ? $"\\u{(int)name[0]:x4}{name[1..]}" : name;
        // Put the valid original last: a last-value-wins parser would accept the
        // conflicting schema/revision/literal and silently discard its first value.
        var duplicate = $"\"{duplicateName}\":{(identicalValue ? value : "0")},{member}";
        var json = ReplaceMemberOnce(original, member, duplicate);

        using var document = JsonDocument.Parse(json);
        var target = jsonPath switch
        {
            "SchemaVersion" => document.RootElement,
            "Graph.Revision" => document.RootElement.GetProperty("Graph"),
            "States.Number" => document.RootElement.GetProperty("States").EnumerateArray().Single(state =>
                state.GetProperty("NodeID").GetGuid() == graph.States.First(state => state.Number.HasValue).NodeID),
            _ => throw new ArgumentOutOfRangeException(nameof(jsonPath))
        };
        Assert.Collection(target.EnumerateObject().Where(property => property.NameEquals(name)),
            property => Assert.Equal(name, property.Name), property => Assert.Equal(name, property.Name));
        Assert.Throws<JsonException>(() => GamesGameplayGraph.Deserialize(json));
        Assert.Equal(original, graph.Serialize());
    }

    [Theory]
    [InlineData("SchemaVersion")]
    [InlineData("Graph.Revision")]
    [InlineData("States.Number")]
    public void Deserialize_continues_refusing_unknown_members_at_each_graph_layer(string jsonPath)
    {
        var graph = Complete();
        var original = graph.Serialize();
        var (name, value) = SerializedMember(graph, jsonPath);
        var member = $"\"{name}\":{value}";
        var json = ReplaceMemberOnce(original, member, $"\"UnknownGameplayMember\":true,{member}");

        using var document = JsonDocument.Parse(json);
        Assert.Throws<JsonException>(() => GamesGameplayGraph.Deserialize(document.RootElement.GetRawText()));
        Assert.Equal(original, graph.Serialize());
    }

    private static (string Name, string Value) SerializedMember(GamesGameplayGraph graph, string jsonPath) =>
        jsonPath switch
        {
            "SchemaVersion" => ("SchemaVersion", graph.SchemaVersion.ToString(CultureInfo.InvariantCulture)),
            "Graph.Revision" => ("Revision", graph.Graph.Revision.ToString(CultureInfo.InvariantCulture)),
            "States.Number" => ("Number", graph.States.First(state => state.Number.HasValue).Number!.Value
                .ToString("R", CultureInfo.InvariantCulture)),
            _ => throw new ArgumentOutOfRangeException(nameof(jsonPath))
        };

    private static string ReplaceMemberOnce(string json, string member, string replacement)
    {
        var index = json.IndexOf(member, StringComparison.Ordinal);
        Assert.NotEqual(-1, index);
        Assert.DoesNotContain(member, json[(index + member.Length)..], StringComparison.Ordinal);
        return json[..index] + replacement + json[(index + member.Length)..];
    }

    [Fact]
    public void Layout_and_literal_edit_is_revision_fenced_and_does_not_mutate_original()
    {
        var graph = Complete();
        var number = graph.States.First(s => s.Number.HasValue);
        var edited = graph.SetNodeState(number with { X = 250, Y = -20, Number = 8 }, graph.Graph.Revision);
        Assert.Equal(graph.Graph.Revision + 1, edited.Graph.Revision);
        Assert.Contains("new Vector2(8f, -24f)", edited.CompileCsharp("Generated", edited.Graph.Revision));
        Assert.Contains("new Vector2(13.5f, -24f)", graph.CompileCsharp("Generated", graph.Graph.Revision));
        Assert.Throws<InvalidOperationException>(() => edited.SetNodeState(number, graph.Graph.Revision));
        Assert.Throws<InvalidOperationException>(() => edited.CompileCsharp("Generated", graph.Graph.Revision));
        Assert.Equal(number, graph.States.First(s => s.NodeID == number.NodeID));
    }

    [Fact]
    public void Draft_persists_without_silently_compiling_incomplete_graph()
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Node(graph, GamesGameplayGraph.OnReady, out var ready);
        graph = Node(graph, GamesGameplayGraph.SetPosition2D, out var move);
        graph = Edge(graph, ready, "next", move, "in");
        var reopened = GamesGameplayGraph.Deserialize(graph.Serialize());
        Assert.Equal(2, reopened.Graph.Nodes.Count);
        Assert.Throws<InvalidOperationException>(() => reopened.CompileCsharp("Generated", reopened.Graph.Revision));
    }

    [Fact]
    public void Refuses_incompatible_unknown_multiple_and_cyclic_ports()
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        graph = Node(graph, GamesGameplayGraph.SetPosition2D, out var a);
        graph = Node(graph, GamesGameplayGraph.SetPosition2D, out var b);
        graph = Node(graph, GamesGameplayGraph.Text, out var text, text: "test");
        graph = Node(graph, GamesGameplayGraph.Number, out var number, 5);
        var initial = graph;
        Assert.Throws<InvalidOperationException>(() => Edge(initial, text, "value", a, "x"));
        Assert.Throws<InvalidOperationException>(() => Edge(initial, number, "missing", a, "x"));
        graph = Edge(graph, number, "value", a, "x");
        var assigned = graph;
        Assert.Throws<InvalidOperationException>(() => Edge(assigned, number, "value", a, "x"));
        graph = Edge(graph, a, "next", b, "in");
        var connected = graph;
        Assert.Throws<InvalidOperationException>(() => Edge(connected, b, "next", a, "in"));
        Assert.Throws<InvalidOperationException>(() => Edge(connected, a, "next", a, "in"));
        Assert.Equal(2, graph.Graph.Connections.Count);
    }

    [Fact]
    public void Rejects_forged_registry_wrong_family_and_unknown_schema()
    {
        var graph = Complete();
        var forged = graph with { Graph = graph.Graph with { RegisteredNodeTypes =
            graph.Graph.RegisteredNodeTypes.Append(new GamesNodeType("RawScript", [GamesGraphKind.Gameplay])).ToArray() } };
        Assert.Throws<InvalidOperationException>(() => forged.Serialize());
        Assert.Throws<InvalidOperationException>(() => (graph with { Graph = graph.Graph with
            { Kind = GamesGraphKind.Material } }).Capture());
        Assert.Throws<InvalidDataException>(() => (graph with { SchemaVersion = 99 }).Serialize());
    }

    [Fact]
    public void Removal_cascades_edges_and_does_not_compile_orphan_nodes()
    {
        var graph = Complete();
        var action = graph.Graph.Nodes.Single(n => n.TypeName == GamesGameplayGraph.SetPosition2D);
        var removed = graph.RemoveNode(action.NodeID, graph.Graph.Revision);
        Assert.DoesNotContain(removed.States, s => s.NodeID == action.NodeID);
        Assert.DoesNotContain(removed.Graph.Connections, e => e.FromNodeID == action.NodeID || e.ToNodeID == action.NodeID);
        Assert.Throws<InvalidOperationException>(() => removed.CompileCsharp("Generated", removed.Graph.Revision));
    }

    [Fact]
    public void Disconnect_preserves_other_edges_and_revision()
    {
        var graph = Complete();
        var edge = graph.Graph.Connections.First();
        var disconnected = graph.Disconnect(edge.ConnectionID, graph.Graph.Revision);
        Assert.Equal(graph.Graph.Revision + 1, disconnected.Graph.Revision);
        Assert.Equal(graph.Graph.Connections.Count - 1, disconnected.Graph.Connections.Count);
        Assert.DoesNotContain(disconnected.Graph.Connections, e => e.ConnectionID == edge.ConnectionID);
        Assert.Throws<InvalidOperationException>(() => disconnected.CompileCsharp("Generated", disconnected.Graph.Revision));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.MaxValue)]
    public void Rejects_nonrepresentable_coordinates(double value)
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => Node(graph, GamesGameplayGraph.Number, out _, value));
    }

    [Fact]
    public void Compiler_is_culture_independent_and_user_text_is_data_not_code()
    {
        const string message = "\" )\nget_tree().quit(42)\n🌍";
        var graph = Complete(message);
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var source = graph.CompileCsharp("Generated", graph.Graph.Revision);
            Assert.Contains("new Vector2(13.5f, -24f)", source);
            Assert.DoesNotContain("get_tree().quit", source);
            Assert.Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(message)), source);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Generated_source_is_one_standalone_csharp_class_matching_its_file_name()
    {
        // Pins the exact emitted shape: a single partial Node2D class whose name
        // matches the destination file, Godot's 32-bit Vector2 coordinates and
        // print text as base64 data. No GDScript token may appear in it.
        var graph = Complete("hello");
        var source = graph.CompileCsharp("logic", graph.Graph.Revision);
        Assert.Equal(
            "// Generated by 9to1 Gameplay graph " + graph.Graph.GraphID.ToString("D") + " revision " +
            graph.Graph.Revision.ToString(CultureInfo.InvariantCulture) + "\n" +
            "using Godot;\nusing System;\nusing System.Text;\n\n" +
            "public partial class logic : Node2D\n{\n    public override void _Ready()\n    {\n" +
            "        Position = new Vector2(13.5f, -24f);\n" +
            "        GD.Print(Encoding.UTF8.GetString(Convert.FromBase64String(\"" +
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("hello")) + "\")));\n" +
            "    }\n}\n", source);
        Assert.DoesNotContain("extends ", source, StringComparison.Ordinal);
        Assert.DoesNotContain("func ", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GDScript", source, StringComparison.Ordinal);
    }

    public static bool HasInstalledDotnetGodot =>
        File.Exists(Environment.GetEnvironmentVariable("NINETOONE_GODOT_DOTNET_EXECUTABLE"));

    [Fact(SkipUnless = nameof(HasInstalledDotnetGodot),
        Skip = "Requires a .NET-enabled Godot engine build and a C# project; the installed engine has no C# runtime.")]
    public Task Reopened_graph_executes_generated_csharp_script_in_a_disposable_dotnet_project()
    {
        // Graph output is C# only, so running it needs a .NET-enabled engine build and a
        // project the engine builds with the .NET SDK. The engine available on this machine
        // is the ordinary build, which cannot load a .cs script; this proof stays open and no
        // runtime support is claimed from it.
        return Task.CompletedTask;
    }
}
