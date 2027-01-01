using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Core.Games;

/// <summary>Canvas position and typed literal for one existing Gameplay graph node.</summary>
public sealed record GamesGameplayNodeState(Guid NodeID, double X, double Y, double? Number = null, string? Text = null);

/// <summary>
/// Gameplay graph for the managed component host. Drafts may be incomplete, but all stored edges must be legal.
/// This owns only the graph and its layout: generating source never writes or executes a project.
/// </summary>
public sealed record GamesGameplayGraph(int SchemaVersion, GamesGraphDocument Graph, IReadOnlyList<GamesGameplayNodeState> States)
{
    public const int CurrentSchemaVersion = 1;
    public const string OnReady = "OnReady";
    public const string Number = "Number";
    public const string Text = "Text";
    public const string SetPosition2D = "SetPosition2D";
    public const string PrintText = "PrintText";

    private static readonly IReadOnlyList<GamesNodeType> Types = Array.AsReadOnly(
        new[] { OnReady, Number, Text, SetPosition2D, PrintText }
            .Select(name => new GamesNodeType(name, Array.AsReadOnly(new[] { GamesGraphKind.Gameplay }))).ToArray());
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static GamesGameplayGraph Create(Guid graphID) =>
        new GamesGameplayGraph(CurrentSchemaVersion, GamesGraphDocument.Create(graphID, GamesGraphKind.Gameplay, Types), []).Capture();

    private static InvalidOperationException Invalid(string message) => new(message);

    private void RequireRevision(int expected)
    {
        if (Graph.Revision != expected) throw Invalid("GamesGraphRevisionConflict");
    }

    // The persisted node registration cannot introduce executable node types or ports.
    public GamesGameplayGraph Capture()
    {
        if (SchemaVersion != CurrentSchemaVersion || Graph is null || States is null)
            throw new InvalidDataException("Unsupported Gameplay graph schema.");
        var graph = Graph.Capture();
        if (graph.Kind != GamesGraphKind.Gameplay || graph.RegisteredNodeTypes.Count != Types.Count ||
            !graph.RegisteredNodeTypes.All(t => Types.Any(c => c.Name == t.Name &&
                t.LegalKinds.SequenceEqual(c.LegalKinds))))
            throw Invalid("Unsupported Gameplay graph registry.");

        var nodes = graph.Nodes.ToDictionary(n => n.NodeID);
        var states = new Dictionary<Guid, GamesGameplayNodeState>();
        foreach (var state in States)
        {
            if (state is null || !nodes.TryGetValue(state.NodeID, out var node) ||
                !states.TryAdd(state.NodeID, state) || !double.IsFinite(state.X) || !double.IsFinite(state.Y))
                throw Invalid("Invalid Gameplay graph node state.");
            switch (node.TypeName)
            {
                case Number:
                    // Position inputs use 32-bit floating-point coordinates.
                    if (state.Number is not double number || !double.IsFinite(number) ||
                        !float.IsFinite((float)number) || state.Text is not null)
                        throw Invalid("Invalid Gameplay number literal.");
                    break;
                case Text:
                    if (state.Text is null || state.Number is not null || state.Text.Contains('\0'))
                        throw Invalid("Invalid Gameplay text literal.");
                    // Reject malformed UTF-16 rather than changing it on source generation.
                    _ = StrictUtf8.GetByteCount(state.Text);
                    break;
                default:
                    if (state.Number is not null || state.Text is not null)
                        throw Invalid("Unexpected Gameplay node literal.");
                    break;
            }
        }
        if (states.Count != nodes.Count || graph.Nodes.Count(n => n.TypeName == OnReady) > 1)
            throw Invalid("Invalid Gameplay node identity or entry point.");

        var incoming = new HashSet<(Guid, string)>();
        var flow = new Dictionary<Guid, Guid>();
        var flowTargets = new HashSet<Guid>();
        foreach (var edge in graph.Connections)
        {
            var source = Output(nodes[edge.FromNodeID].TypeName, edge.FromPort);
            var target = Input(nodes[edge.ToNodeID].TypeName, edge.ToPort);
            if (source is null || source != target || !incoming.Add((edge.ToNodeID, edge.ToPort)))
                throw Invalid("Invalid or multiply connected Gameplay port.");
            if (source == Port.Flow)
            {
                if (!flow.TryAdd(edge.FromNodeID, edge.ToNodeID))
                    throw Invalid("Gameplay flow output already connected.");
                flowTargets.Add(edge.ToNodeID);
            }
        }
        // Each flow node has at most one incoming and outgoing flow edge.
        // Walk each root iteratively; any remaining edge belongs to a cycle.
        var visited = 0;
        foreach (var root in flow.Keys.Where(id => !flowTargets.Contains(id)))
        {
            var current = root;
            while (flow.TryGetValue(current, out var next))
            {
                visited++;
                current = next;
            }
        }
        if (visited != flow.Count) throw Invalid("Gameplay flow cycle.");

        // Do not retain caller-mutable collections or executable registration tables.
        return this with
        {
            Graph = graph with
            {
                RegisteredNodeTypes = Types,
                Nodes = Array.AsReadOnly(graph.Nodes.ToArray()),
                Connections = Array.AsReadOnly(graph.Connections.ToArray())
            },
            States = Array.AsReadOnly(states.Values.ToArray())
        };
    }

    private enum Port { Flow, Number, Text }
    private static Port? Output(string type, string port) => (type, port) switch
    {
        (OnReady or SetPosition2D or PrintText, "next") => Port.Flow,
        (Number, "value") => Port.Number,
        (Text, "value") => Port.Text,
        _ => null
    };
    private static Port? Input(string type, string port) => (type, port) switch
    {
        (SetPosition2D or PrintText, "in") => Port.Flow,
        (SetPosition2D, "x" or "y") => Port.Number,
        (PrintText, "text") => Port.Text,
        _ => null
    };

    public GamesGameplayGraph AddNode(GamesGraphNode node, GamesGameplayNodeState state, int expectedRevision)
    {
        var current = Capture();
        current.RequireRevision(expectedRevision);
        if (node.NodeID != state.NodeID) throw Invalid("Gameplay node state identity mismatch.");
        return (current with
        {
            Graph = current.Graph.AddNode(node, expectedRevision),
            States = current.States.Append(state).ToArray()
        }).Capture();
    }

    public GamesGameplayGraph SetNodeState(GamesGameplayNodeState state, int expectedRevision)
    {
        var current = Capture();
        current.RequireRevision(expectedRevision);
        if (!current.States.Any(s => s.NodeID == state.NodeID)) throw Invalid("Gameplay node not found.");
        return (current with
        {
            Graph = current.Graph with { Revision = checked(expectedRevision + 1) },
            States = current.States.Select(s => s.NodeID == state.NodeID ? state : s).ToArray()
        }).Capture();
    }

    public GamesGameplayGraph RemoveNode(Guid nodeID, int expectedRevision)
    {
        var current = Capture();
        current.RequireRevision(expectedRevision);
        return (current with
        {
            Graph = current.Graph.RemoveNode(nodeID, expectedRevision),
            States = current.States.Where(s => s.NodeID != nodeID).ToArray()
        }).Capture();
    }

    public GamesGameplayGraph Connect(GamesGraphConnection edge, int expectedRevision)
    {
        var current = Capture();
        current.RequireRevision(expectedRevision);
        return (current with { Graph = current.Graph.Connect(edge, expectedRevision) }).Capture();
    }

    public GamesGameplayGraph Disconnect(Guid edgeID, int expectedRevision)
    {
        var current = Capture();
        current.RequireRevision(expectedRevision);
        return (current with { Graph = current.Graph.Disconnect(edgeID, expectedRevision) }).Capture();
    }

    public string Serialize() => JsonSerializer.Serialize(Capture(), JsonOptions);

    public static GamesGameplayGraph Deserialize(string json) =>
        (JsonSerializer.Deserialize<GamesGameplayGraph>(json, JsonOptions) ??
            throw new InvalidDataException("Missing Gameplay graph.")).Capture();

    /// <summary>Managed C# component exposing its final position and print output as scalar state. A complete, reachable graph is mandatory.</summary>
    public string CompileCsharp(string className, int expectedRevision) => CompileCsharp(className, expectedRevision, null);

    /// <summary>
    /// Compile the canonical C# gameplay source for this graph while a destination
    /// writer's capacity is applied to the same emitter. The class name must match
    /// the destination file stem. Generating a script never starts a runtime.
    /// Null capacity means no writer capacity was advertised. Generated source is ASCII and has no BOM.
    /// </summary>
    public string CompileCsharp(string className, int expectedRevision, long? maximumUtf8Bytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!GamesCsharpScript.IsIdentifier(className))
            throw new ArgumentException("A generated gameplay class name must be a plain C# identifier.", nameof(className));
        if (maximumUtf8Bytes is < 0) throw new ArgumentOutOfRangeException(nameof(maximumUtf8Bytes));
        var current = Capture();
        current.RequireRevision(expectedRevision);
        token.ThrowIfCancellationRequested();
        var nodes = current.Graph.Nodes.ToDictionary(n => n.NodeID);
        var states = current.States.ToDictionary(s => s.NodeID);
        var ready = current.Graph.Nodes.SingleOrDefault(n => n.TypeName == OnReady)
            ?? throw Invalid("Gameplay graph requires OnReady.");
        var inputs = current.Graph.Connections.ToDictionary(e => (e.ToNodeID, e.ToPort));
        var flow = current.Graph.Connections.Where(e => e.FromPort == "next").ToDictionary(e => e.FromNodeID);
        var usesText = nodes.Values.Any(node => node.TypeName == PrintText);
        static string Coordinate(double value)
        {
            // A C# float literal keeps the exact 32-bit value the position input stores.
            return ((float)value).ToString("R", CultureInfo.InvariantCulture) + "f";
        }

        // Both passes use this emitter: syntax, graph reachability and literal selection
        // cannot drift between a separate size estimator and the actual compiler.
        void Emit(Action<string> append, Action<GamesGameplayNodeState> appendText)
        {
            var used = new HashSet<Guid> { ready.NodeID };
            GamesGameplayNodeState Literal(Guid id, string port)
            {
                if (!inputs.TryGetValue((id, port), out var edge))
                    throw Invalid("Gameplay graph has an unconnected required input: " + port);
                used.Add(edge.FromNodeID);
                return states[edge.FromNodeID];
            }

            append("// Generated by 9to1 Gameplay graph "); append(current.Graph.GraphID.ToString("D"));
            append(" revision "); append(expectedRevision.ToString(CultureInfo.InvariantCulture));
            append("\nnamespace NineToOne.Games.Gameplay;\n\npublic sealed class "); append(className); append("\n{\n");
            append("    public float PositionX { get; private set; }\n");
            append("    public float PositionY { get; private set; }\n");
            append("    public string Output { get; private set; } = string.Empty;\n");
            append("    public void OnReady()\n    {\n");
            if (usesText) append("        var log = new global::System.Text.StringBuilder();\n");
            var currentID = ready.NodeID;
            while (flow.TryGetValue(currentID, out var next))
            {
                token.ThrowIfCancellationRequested();
                currentID = next.ToNodeID;
                used.Add(currentID);
                switch (nodes[currentID].TypeName)
                {
                    case SetPosition2D:
                        append("        PositionX = "); append(Coordinate(Literal(currentID, "x").Number!.Value));
                        append(";\n        PositionY = "); append(Coordinate(Literal(currentID, "y").Number!.Value)); append(";\n");
                        break;
                    case PrintText:
                        // Fixed alphabet base64 is data, not a user-provided C# expression.
                        append("        log.Append(global::System.Text.Encoding.UTF8.GetString(global::System.Convert.FromBase64String(\"");
                        appendText(Literal(currentID, "text")); append("\"))).Append('\\n');\n");
                        break;
                    default: throw Invalid("Unsupported Gameplay action.");
                }
            }
            if (usesText) append("        Output = log.ToString();\n");
            append("    }\n}\n");
            if (used.Count != nodes.Count) throw Invalid("Gameplay graph contains unreachable nodes.");
        }

        long byteCount = 0;
        void Count(long bytes)
        {
            byteCount = checked(byteCount + bytes);
            if (maximumUtf8Bytes is long capacity && byteCount > capacity)
                throw new InvalidDataException("The complete generated Gameplay source exceeds the destination writer's UTF-8 source capacity of "
                    + capacity.ToString(CultureInfo.InvariantCulture) + " bytes. No source was generated or truncated.");
            // The public result is one .NET string. This is its representation limit,
            // independent of any destination writer's optional source admission.
            if (byteCount > int.MaxValue)
                throw new InvalidDataException("The complete generated Gameplay source cannot be represented by a single .NET string.");
        }
        var payloadSizes = new Dictionary<Guid, long>();
        Emit(fragment => Count(fragment.Length), literal =>
        {
            if (!payloadSizes.TryGetValue(literal.NodeID, out var bytes))
            {
                bytes = 4L * ((StrictUtf8.GetByteCount(literal.Text!) + 2L) / 3L);
                payloadSizes.Add(literal.NodeID, bytes);
            }
            Count(bytes);
        });
        token.ThrowIfCancellationRequested();
        // No generated buffer or base64 payload is materialised until every emitted
        // byte and every required/reachable node has passed the counting pass.
        var source = new StringBuilder(checked((int)byteCount));
        Emit(fragment => source.Append(fragment), literal =>
            source.Append(Convert.ToBase64String(StrictUtf8.GetBytes(literal.Text!))));
        token.ThrowIfCancellationRequested();
        return source.ToString();
    }
}
