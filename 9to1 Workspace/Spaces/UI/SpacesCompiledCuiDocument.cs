using CakeOS.Cui;
using CakeOS.Cui.Compiler;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Spaces.UI;

/// <summary>Loads fresh view documents from the immutable, admitted Spaces V2 bundle.
/// Stateful views never fall back to raw source. Bundle parsing and host admission are shared
/// across views; each caller receives its own semantic document for its own binding owner.</summary>
public static class SpacesCompiledCuiDocument
{
    private static readonly Lazy<CuiCompiledArtifact> Admitted = new(ReadAndAdmit,
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static CuiDocument Load(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var compiled = Admitted.Value.Documents.SingleOrDefault(document =>
            string.Equals(document.Source, source, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"The compiled Spaces bundle does not contain '{source}'.");
        if (!string.Equals(compiled.Metadata.RuntimeAbiVersion, CuiCompiledArtifactCodec.V2RuntimeAbiVersion,
            StringComparison.Ordinal))
            throw new InvalidDataException($"The stateful Spaces view '{source}' requires the V2 runtime ABI.");
        var document = compiled.Semantics.ToCuiDocument();
        if (document.Components.Count == 0)
            throw new InvalidDataException($"The compiled Spaces view '{source}' is empty.");
        return document;
    }

    private static CuiCompiledArtifact ReadAndAdmit()
    {
        using var stream = typeof(SpacesCompiledCuiDocument).Assembly.GetManifestResourceStream(
            CuiCompiledArtifactCodec.ResourceLogicalName)
            ?? throw new InvalidDataException("The compiled Spaces V2 bundle is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var artifact = CuiCompiledArtifactCodec.ReadArtifact(buffer.ToArray());
        // Validate the whole required bundle, including sibling capabilities/ABI, before
        // constructing any view or admitting its local actions.
        CuiRuntimeCompatibility.ValidateArtifactHostSupport(artifact,
            CuiSourceSpan.At("Spaces compiled views", 1, 1));
        return artifact;
    }
}
