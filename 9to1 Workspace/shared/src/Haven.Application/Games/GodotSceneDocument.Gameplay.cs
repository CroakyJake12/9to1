using System.Security.Cryptography;
using Haven.Core.Games;

namespace Haven.Application.Games;

/// <summary>
/// An explicit generated-script attachment proposal for one unchanged saved scene.
/// Source snapshots retain their exact project-relative paths, UTF-8/BOM hashes and
/// text. This is a scene draft, not a file write, execution request or permission grant.
/// </summary>
public sealed record GodotGameplayScriptAttachmentDraft(string ProjectRoot, Guid GraphId, int GraphRevision,
    GodotSourceSnapshot GraphSource, GodotSourceSnapshot GeneratedScript, GodotSourceSnapshot OriginalScene,
    GodotSceneNodeIdentity Target, string EditedText);

public sealed partial class GodotSceneDocument
{
    /// <summary>
    /// Prepares an attachment of the exact canonical output of a saved Gameplay graph
    /// to an explicitly declared, script-free Node2D. Existing source spans are retained
    /// by the common external-resource editor. No filesystem or engine operation occurs.
    /// The caller must obtain all snapshots through the workspace for this project,
    /// retain/recheck their identities across asynchronous work, and admit EditedText
    /// through the existing scene draft owner. Explicit save still uses OriginalScene
    /// as the workspace's conflict-check baseline; this method cannot attest to later
    /// changes to the graph, generated file or scene on disk.
    /// </summary>
    public GodotGameplayScriptAttachmentDraft PrepareGeneratedGameplayScriptAttachment(string currentSourceText,
        GodotSceneNodeIdentity target, GodotSourceSnapshot savedScene, GodotGameplayGraphSnapshot savedGraph,
        GodotSourceSnapshot generatedScript)
    {
        ArgumentNullException.ThrowIfNull(savedScene);
        ArgumentNullException.ThrowIfNull(savedGraph);
        ArgumentNullException.ThrowIfNull(generatedScript);
        var node = DemandCurrent(currentSourceText, target);
        DemandGameplaySnapshot(savedScene, ".tscn", "scene");
        if (savedScene.RelativePath != SceneRelativePath || savedScene.Text != SourceText)
            throw new IOException("The saved scene no longer matches this inspected source. Save or reload the current draft before attaching a generated script.");

        var root = savedGraph.Root;
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.Contains('\0'))
            throw new InvalidDataException("The saved graph requires the selected project's absolute identity.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        if (root != ProjectRoot)
            throw new InvalidDataException("The generated graph belongs to another project.");
        DemandGameplaySnapshot(savedGraph.Source, GodotGameplayGraphService.GraphSuffix, "graph");
        var generatedByteCount = DemandGameplaySnapshot(generatedScript, GamesCsharpScript.Extension, "generated script");

        // The public snapshot record is not an authority to substitute a newer in-memory
        // graph. Compare the complete saved graph, including layout and typed literals,
        // rather than trusting only its ID/revision or the generated comment header.
        var saved = GamesGameplayGraph.Deserialize(savedGraph.Source.Text);
        if (savedGraph.Graph is null || savedGraph.Graph.Capture().Serialize() != saved.Serialize())
            throw new IOException("The graph draft differs from its saved snapshot. Save or reload it before attaching a generated script.");
        DemandGameplayOutputCanMatch(saved, generatedByteCount);
        if (generatedScript.Text != saved.CompileCsharp(
            GamesCsharpScript.ClassNameForPath(generatedScript.RelativePath), saved.Graph.Revision))
            throw new InvalidDataException("The selected script is not the exact canonical output of this saved graph revision. Existing script text was preserved.");

        if (node.Type != "Node2D")
            throw new InvalidDataException("Generated Gameplay scripts currently attach only to an explicitly declared 2D entity.");
        if (node.Property("script") is { } script && script.RawValue.Trim() != "null")
            throw new InvalidDataException("This node already declares a script. Generated attachment never replaces an existing script assignment.");

        // An explicitly typed child can still be an override within an instanced or
        // inherited scene. Require its complete locally declared parent chain; never
        // infer the base scene's type, script or ownership from an unexpanded outline.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var ancestor = node;
        while (true)
        {
            if (!visited.Add(ancestor.NodePath) || !ancestor.IsEditable || ancestor.Type is null ||
                !RegisteredNodeTypes.Contains(ancestor.Type, StringComparer.Ordinal))
                throw new InvalidDataException("The target has an inherited, unsupported or ambiguous parent chain. Its source was preserved.");
            var section = _nodeSections[ancestor.NodePath];
            if (section.Attributes.ContainsKey("instance") || section.Attributes.ContainsKey("instance_placeholder"))
                throw new InvalidDataException("Generated attachment does not edit scene instances or their inherited children.");
            if (ancestor.Parent is null) break;
            var parent = GetNode(ancestor.Parent);
            if (_nodeSections[parent.NodePath].Header.Number >= section.Header.Number)
                throw new InvalidDataException("The target's parent must be declared before its child in this scene.");
            ancestor = parent;
        }

        var edited = AssignExternalResource(currentSourceText, target, SourceSha256, generatedScript.RelativePath);
        return new(ProjectRoot, saved.Graph.GraphID, saved.Graph.Revision, savedGraph.Source,
            generatedScript, savedScene, target, edited);
    }

    private static void DemandGameplayOutputCanMatch(GamesGameplayGraph graph, int suppliedScriptBytes)
    {
        // A shared Text value is emitted once for each connected PrintText action.
        // Its exact base64 payload alone is a lower bound on canonical output size;
        // if that already exceeds the supplied source, equality is impossible. Use
        // the actual candidate size, not a new graph/source cap or a second compiler.
        var printNodes = graph.Graph.Nodes.Where(node => node.TypeName == GamesGameplayGraph.PrintText)
            .Select(node => node.NodeID).ToHashSet();
        var texts = graph.States.Where(state => state.Text is not null)
            .ToDictionary(state => state.NodeID, state => state.Text!);
        var payloadSizes = new Dictionary<Guid, long>();
        long minimum = 0;
        foreach (var edge in graph.Graph.Connections.Where(edge => edge.ToPort == "text" && printNodes.Contains(edge.ToNodeID)))
        {
            if (!payloadSizes.TryGetValue(edge.FromNodeID, out var bytes))
            {
                bytes = 4L * ((Utf8.GetByteCount(texts[edge.FromNodeID]) + 2L) / 3L);
                payloadSizes.Add(edge.FromNodeID, bytes);
            }
            minimum += bytes;
            if (minimum > suppliedScriptBytes)
                throw new InvalidDataException("The graph's generated text payload alone exceeds the supplied script's actual byte length. It cannot be this graph's canonical output.");
        }
    }

    private static int DemandGameplaySnapshot(GodotSourceSnapshot snapshot, string suffix, string label)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(snapshot.RelativePath) ||
            GodotDiagnostics.SafeProjectRelativePath(snapshot.RelativePath) != snapshot.RelativePath ||
            !snapshot.RelativePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The " + label + " requires its canonical project-relative source path.");
        if (snapshot.Text is null || snapshot.Text.Contains('\0'))
            throw new InvalidDataException("The " + label + " snapshot is not source text.");
        // SourceSha256 is the document's BOM-free editor-text hash. Workspace snapshots
        // instead hash the actual saved UTF-8 bytes, including any original BOM.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (snapshot.Utf8Bom) hash.AppendData(new byte[] { 0xef, 0xbb, 0xbf });
        var bytes = Utf8.GetBytes(snapshot.Text);
        hash.AppendData(bytes);
        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(snapshot.Sha256, actual, StringComparison.Ordinal))
            throw new IOException("The " + label + " snapshot's text, BOM and SHA-256 do not match. Refresh it before attaching a generated script.");
        return bytes.Length;
    }
}
