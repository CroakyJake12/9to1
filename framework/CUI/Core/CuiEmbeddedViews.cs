using System.Reflection;
using CakeOS.Cui.Language;

namespace CakeOS.Cui;

/// <summary>Reads one immutable V2 resource once. Each call reconstructs a
/// fresh view for the consumer. Runtime hosts supply whole-bundle admission
/// before any semantic view is constructed.</summary>
public sealed class CuiEmbeddedViews
{
    private readonly Lazy<CuiCompiledArtifact> _bundle;
    private CuiEmbeddedLayoutProvenance.Bundle? _diagnosticBundle;

    public CuiEmbeddedViews(Assembly assembly, Action<CuiCompiledArtifact>? admitHost = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        _bundle = new(() =>
        {
            using var stream = assembly.GetManifestResourceStream(CuiCompiledArtifactCodec.ResourceLogicalName)
                ?? throw new InvalidDataException($"The compiled CUI bundle is missing from {assembly.GetName().Name}.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            var bundle = CuiCompiledArtifactCodec.ReadArtifact(bytes);
            admitHost?.Invoke(bundle);
            _diagnosticBundle = CuiEmbeddedLayoutProvenance.CaptureBundle(assembly, CuiCompiledArtifactCodec.ResourceLogicalName, bytes);
            return bundle;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public CuiDocument LoadStateful(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var item = _bundle.Value.Documents.SingleOrDefault(document =>
            string.Equals(document.Source, source, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"The compiled CUI bundle does not contain '{source}'.");
        if (item.Metadata.RuntimeAbiVersion != CuiCompiledArtifactCodec.V2RuntimeAbiVersion)
            throw new InvalidDataException($"The stateful view '{source}' requires CUI ABI 2.");
        var view = item.Semantics.ToCuiDocument();
        if (view.Components.Count == 0) throw new InvalidDataException($"The compiled CUI view '{source}' is empty.");
        _diagnosticBundle?.RecordDocument(view, item.Source, item.Sha256);
        return view;
    }
}
