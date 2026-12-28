using System.Text.Json;
using Haven.Application.Games;
using HavenOS.Apps.Dev.Autonomous;
using static Haven.Desktop.Services.DeveloperWorkforceSession;
using static HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Only names, hierarchy indices and local transforms travel with the brief.
/// The renderer, staging bridge, assets, paths, IDs and scripts stay with the owner.</summary>
internal static class GamesSceneProposal
{
    internal const string Assignment =
        "Respond with one JSON object only. Example: {\"edits\":[{\"op\":\"box\",\"name\":\"Gate\",\"value\":[2,0,3]}]}. " +
        "Propose 1 to 12 operations. Add a box or plane using op, unique name and a position triple in value. " +
        "To modify an existing node use op (move, rotate, scale or rename), target (the integer Index) and value. " +
        "Rename value is text. Others use absolute local [x,y,z] triples. Rotation uses degrees. " +
        "Use Z=0 for 2D positions, rotate 2D about Z only. No extra fields, deletion, scripts or commands.";

    private sealed record Node(int Index, string Name, int? Parent, string Kind, GamesCanonicalTransform Transform);
    private sealed record Graph(string Dimension, int? Selected, Node[] Nodes);
    private sealed record Change(string Op, int Index, string? Name, double[]? Vector);

    internal static string? Describe(GamesCanonicalScene scene, string? selected)
    {
        if (scene.Entities.Length > 100) return null;
        var map = scene.Entities.Select((e, i) => (e.Id, Index: i + 1)).ToDictionary(e => e.Id, e => e.Index);
        var nodes = scene.Entities.Select(e => new Node(map[e.Id], e.Name, e.Parent == null ? null : map[e.Parent],
            e.Metadata?.TryGetValue("9to1.blockout", out var shape) == true && shape.ValueKind == JsonValueKind.String
                && shape.GetString() is "box" or "plane" ? shape.GetString()! : "entity", e.Transform)).ToArray();
        return JsonSerializer.Serialize(new Graph(scene.Dimension, selected == null ? null : map.GetValueOrDefault(selected), nodes));
    }

    internal static string Summary(string contents)
    {
        var graph = JsonSerializer.Deserialize<Graph>(contents)!;
        var lines = graph.Nodes.Select(n => $"#{n.Index}  {n.Name} · {n.Kind}" +
            (n.Index == graph.Selected ? " · selected" : "") +
            (n.Parent == null ? "" : $" · parent #{n.Parent}") +
            $"\nPosition {JsonSerializer.Serialize(n.Transform.Position)}  Rotation {JsonSerializer.Serialize(n.Transform.Rotation)}  Scale {JsonSerializer.Serialize(n.Transform.Scale)}");
        return graph.Dimension.ToUpperInvariant() + " · " + graph.Nodes.Length +
            (graph.Nodes.Length == 1 ? " entity\n" : " entities\n") + string.Join("\n", lines);
    }

    internal static Proposal? Validate(Target target, string answer, CancellationToken token) =>
        Read(target, answer, token) is { } batch ? new(answer, batch.Review) : null;

    private static (List<Change> Items, string Review)? Read(Target target, string answer, CancellationToken token)
    {
        if (target.Text == null || DeveloperWorkforceRedaction.ContainsSecret(answer)) return null;
        try
        {
            var graph = JsonSerializer.Deserialize<Graph>(target.Text)!;
            using var data = DeveloperEditorEdit.Parse(answer);
            if (data.RootElement.ValueKind != JsonValueKind.Object || data.RootElement.EnumerateObject().Count() != 1 ||
                !data.RootElement.TryGetProperty("edits", out var edits) || edits.ValueKind != JsonValueKind.Array ||
                edits.GetArrayLength() is < 1 or > 12) return null;
            var changes = new List<Change>();
            var lines = new List<string>();
            var names = graph.Nodes.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var edited = new HashSet<(string Op, int Index)>();
            foreach (var item in edits.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 3 ||
                    !item.TryGetProperty("op", out var action) || action.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("value", out var value)) return null;
                var op = action.GetString()!;
                var add = op is "box" or "plane";
                var index = 0;
                if (!add && (op is not ("move" or "rotate" or "scale" or "rename") ||
                    !item.TryGetProperty("target", out var id) || id.ValueKind != JsonValueKind.Number ||
                    !id.TryGetInt32(out index) || index < 1 || index > graph.Nodes.Length || !edited.Add((op, index))))
                    return null;
                var node = add ? null : graph.Nodes[index - 1];
                string? name = null;
                if (add || op == "rename")
                {
                    var field = value;
                    if (add && !item.TryGetProperty("name", out field)) return null;
                    if (field.ValueKind != JsonValueKind.String || field.GetString() is not { Length: > 0 and <= 60 } label ||
                        label.Trim() != label || !label.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_') ||
                        !names.Add(label)) return null;
                    name = label;
                }
                double[]? xyz = null;
                if (op == "rename") lines.Add($"#{index} · {node!.Name} → {name}");
                else
                {
                    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3) return null;
                    xyz = new double[3];
                    for (var i = 0; i < 3; i++)
                    {
                        if (value[i].ValueKind != JsonValueKind.Number || !value[i].TryGetDouble(out xyz[i]) ||
                            !double.IsFinite(xyz[i]) || Math.Abs(xyz[i]) > 100000 ||
                            op == "scale" && xyz[i] is < 0.001 or > 1000) return null;
                    }
                    if (graph.Dimension == "2d" && (op switch
                    {
                        "rotate" => xyz[0] != 0 || xyz[1] != 0,
                        "scale" => xyz[2] != 1,
                        _ => xyz[2] != 0
                    })) return null;
                    if (add) lines.Add($"Add {op} · {name} at {JsonSerializer.Serialize(xyz)}");
                    else
                    {
                        var old = op switch
                        {
                            "rotate" => node!.Transform.Rotation,
                            "scale" => node!.Transform.Scale,
                            _ => node!.Transform.Position
                        };
                        if (old.SequenceEqual(xyz)) return null;
                        lines.Add($"#{index} · {node.Name} · {op}   {JsonSerializer.Serialize(old)} → {JsonSerializer.Serialize(xyz)}");
                    }
                }
                changes.Add(new(op, index, name, xyz));
            }
            return (changes, target.EditablePath + "\n" + string.Join("\n", lines));
        }
        catch (JsonException) { return null; }
    }

    internal static GamesCanonicalScene Apply(GamesCanonicalScene scene, Target expected, Proposal proposal,
        CancellationToken token, out string? selection)
    {
        if (Read(expected, proposal.Text, token) is not { } batch || batch.Review != proposal.Review)
            throw new InvalidDataException("Recheck the scene and review the changes.");
        var entities = scene.Entities.ToList();
        selection = null;
        foreach (var edit in batch.Items)
        {
            if (edit.Op is "box" or "plane")
            {
                selection = Guid.NewGuid().ToString("N");
                entities.Add(new(selection, edit.Name!, null, new(edit.Vector!, [0, 0, 0], [1, 1, 1]), [],
                    new() { ["9to1.blockout"] = JsonSerializer.SerializeToElement(edit.Op) }));
                continue;
            }
            var entity = entities[edit.Index - 1];
            selection = entity.Id;
            entities[edit.Index - 1] = edit.Op switch
            {
                "rename" => entity with { Name = edit.Name! },
                "move" => entity with { Transform = entity.Transform with { Position = edit.Vector! } },
                "rotate" => entity with { Transform = entity.Transform with { Rotation = edit.Vector! } },
                "scale" => entity with { Transform = entity.Transform with { Scale = edit.Vector! } },
                _ => throw new InvalidDataException()
            };
        }
        return scene with { Entities = entities.ToArray() };
    }
}
