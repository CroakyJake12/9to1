using Haven.Core.Games;

namespace Haven.Application.Games;

/// <summary>Saved graph and exact source revision in an already admitted local Godot project.</summary>
public sealed record GodotGameplayGraphSnapshot(string Root, GodotSourceSnapshot Source, GamesGameplayGraph Graph);

/// <summary>
/// Explicit graph document persistence and source export over the existing project file service.
/// This is not an agent permission grant, a scene attachment, or a runtime launch.
/// </summary>
public sealed class GodotGameplayGraphService(IGodotProjectWorkspace workspace, IGodotProjectFileOperations files)
{
    public const string GraphSuffix = ".9to1graph.json";

    private static void DemandGraphPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(GraphSuffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .9to1graph.json graph document.");
    }

    public async Task<GodotGameplayGraphSnapshot> CreateAsync(string root, string relativePath,
        GamesGameplayGraph graph, CancellationToken token = default)
    {
        DemandGraphPath(relativePath);
        var captured = graph.Capture();
        var source = await files.CreateSourceAsync(root, relativePath, captured.Serialize(), token).ConfigureAwait(false);
        return new(root, source, captured);
    }

    public async Task<GodotGameplayGraphSnapshot> OpenAsync(string root, string relativePath,
        CancellationToken token = default)
    {
        DemandGraphPath(relativePath);
        var source = await workspace.ReadAsync(root, relativePath, token).ConfigureAwait(false);
        return new(root, source, GamesGameplayGraph.Deserialize(source.Text));
    }

    private async Task<GodotGameplayGraphSnapshot> RecheckAsync(GodotGameplayGraphSnapshot expected,
        CancellationToken token)
    {
        var current = await OpenAsync(expected.Root, expected.Source.RelativePath, token).ConfigureAwait(false);
        if (!string.Equals(current.Source.Sha256, expected.Source.Sha256, StringComparison.Ordinal)
            || current.Graph.Graph.GraphID != expected.Graph.Graph.GraphID
            || current.Graph.Graph.Revision != expected.Graph.Graph.Revision)
            throw new IOException("Graph changed on disk. Reload or retain the draft before continuing.");
        return current;
    }

    public async Task<GodotGameplayGraphSnapshot> SaveAsync(GodotGameplayGraphSnapshot expected,
        GamesGameplayGraph edited, CancellationToken token = default)
    {
        var captured = edited.Capture();
        var current = await RecheckAsync(expected, token).ConfigureAwait(false);
        if (captured.Graph.GraphID != current.Graph.Graph.GraphID
            || captured.Graph.Revision <= current.Graph.Graph.Revision)
            throw new InvalidOperationException("Graph identity or revision conflict.");
        var source = await workspace.SaveAsync(current.Root, current.Source, captured.Serialize(), token).ConfigureAwait(false);
        return new(current.Root, source, captured);
    }

    /// <summary>
    /// Export the exact saved graph revision to a new C# script. Never replace an existing
    /// hand-authored or previously generated script, attach it to a scene, or execute it as
    /// a side effect. The class name follows the destination file name because the engine's
    /// C# script loader binds the two.
    /// </summary>
    public async Task<GodotSourceSnapshot> ExportNewScriptAsync(GodotGameplayGraphSnapshot expected,
        string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetExtension(destination), GamesCsharpScript.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a new .cs gameplay script destination.");
        var current = await RecheckAsync(expected, token).ConfigureAwait(false);
        // Only the actual destination writer can advertise its source admission. A reader
        // or an unadvertised delegating writer does not establish this capacity.
        var capacity = (files as IGodotSourceWriteCapacity)?.MaximumSourceUtf8Bytes;
        var generated = current.Graph.CompileCsharp(GamesCsharpScript.ClassNameForPath(destination),
            current.Graph.Graph.Revision, capacity, token);
        token.ThrowIfCancellationRequested();
        // The generated source records the graph ID and revision even if the graph subsequently changes.
        return await files.CreateSourceAsync(current.Root, destination, generated, token).ConfigureAwait(false);
    }
}
