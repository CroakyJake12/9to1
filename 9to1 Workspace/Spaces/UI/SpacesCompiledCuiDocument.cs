using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Spaces.UI;

public static class SpacesCompiledCuiDocument
{
    private static readonly CuiEmbeddedViews Views = CuiRuntimeCompatibility.EmbeddedViews(typeof(SpacesCompiledCuiDocument));
    private static readonly Lazy<(byte[] Bytes, CuiEmbeddedLayoutProvenance.Bundle? Diagnostic)> StatelessBundle = new(LoadStatelessBytes, LazyThreadSafetyMode.ExecutionAndPublication);

    public static CuiDocument Load(string source) => Views.LoadStateful(source);

    /// <summary>Loads a genuine stateless compiled CUI document from <c>CUI.Compilation.v1</c>
    /// with full host-support admission and optional route-owner receipt provenance.</summary>
    public static CuiDocument LoadStateless(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var (bytes, diagnostic) = StatelessBundle.Value;
        var artifact = CuiV1ArtifactReader.ReadArtifact(bytes);
        CuiRuntimeCompatibility.ValidateArtifactHostSupport(artifact, CuiSourceSpan.At(source, 1, 1));
        var item = artifact.Documents.SingleOrDefault(document =>
            string.Equals(document.Source, source, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"The compiled stateless CUI bundle does not contain '{source}'.");
        if (item.Semantics.Components.Count == 0)
            throw new InvalidDataException($"The compiled CUI view '{source}' is empty.");
        diagnostic?.RecordDocument(item.Semantics, item.Source, item.Sha256);
        return item.Semantics;
    }

    private static (byte[] Bytes, CuiEmbeddedLayoutProvenance.Bundle? Diagnostic) LoadStatelessBytes()
    {
        var assembly = typeof(SpacesCompiledCuiDocument).Assembly;
        using var stream = assembly.GetManifestResourceStream(CuiCompiledArtifactCodec.V1ResourceLogicalName)
            ?? throw new InvalidDataException($"The compiled stateless CUI bundle is missing from {assembly.GetName().Name}.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var diagnostic = CuiEmbeddedLayoutProvenance.CaptureBundle(assembly, CuiCompiledArtifactCodec.V1ResourceLogicalName, bytes);
        return (bytes, diagnostic);
    }
}
