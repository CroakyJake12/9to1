using System.Security.Cryptography;
using System.Text;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Workspace-owned proof that exactly named, serialized literals are
/// runtime script data and not geometric input. The renderer never receives
/// these values, a script resource, or its source text.</summary>
internal sealed class GamesAuthoringScriptLiterals(GodotSceneDocument document) : IDisposable
{
    private sealed record AdmittedProperty(GodotSceneNodeIdentity Node, string Property, string Raw,
        GodotSceneTextSpan Span, string ScriptPath, string ScriptHash);
    private readonly List<IGodotAttachedScriptReadWitness> _witnesses = [];
    private readonly HashSet<AdmittedProperty> _admitted = [];
    private bool _closed;

    internal void Own(IGodotAttachedScriptReadWitness witness) => _witnesses.Add(witness);
    internal int Count => _admitted.Count;
    internal bool HasValues => Count != 0;

    internal void Admit(GodotSceneDocumentNode node, GodotSourceSnapshot script)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!ReferenceEquals(document.GetNode(node.NodePath), node))
            throw new InvalidDataException("The inspected literal belongs to another scene draft.");
        var exports = document.InspectLocalCsharpExportLiterals(document.SourceText, node.Identity, script);
        foreach (var export in exports)
            if (export.ExistingGodotLiteral is { } raw && node.Property(export.Name) is { } original && original.RawValue == raw)
                _admitted.Add(new(node.Identity, export.Name, raw, original.ValueSpan, script.RelativePath, script.Sha256));
    }

    internal bool Covers(GodotSceneDocument draft, GodotSceneDocumentNode node, GodotSceneDocumentProperty property) =>
        !_closed && ReferenceEquals(draft, document) && _admitted.Any(proof => proof.Node == node.Identity
            && proof.Property == property.Name && proof.Raw == property.RawValue && proof.Span == property.ValueSpan
            && proof.ScriptPath == node.ScriptPath);

    internal void DemandCurrent()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        foreach (var witness in _witnesses) witness.DemandCurrent();
    }

    internal string PublicationStamp()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!HasValues) return "";
        var keys = _admitted.Select(item => item.ScriptPath + "\0" + item.ScriptHash)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0", keys))));
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        foreach (var witness in _witnesses) witness.Dispose();
        _witnesses.Clear();
        _admitted.Clear();
    }
}
