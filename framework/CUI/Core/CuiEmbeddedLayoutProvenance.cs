using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CakeOS.Cui.Language;

namespace CakeOS.Cui;

/// <summary>Optional diagnostic receipt for a document reconstructed from the exact admitted
/// embedded bundle at its existing reader. It stores no source text or semantic tree and is
/// neither an admission rule nor a second source/bundle loader.</summary>
public static class CuiEmbeddedLayoutProvenance
{
    public sealed record Bundle(string Resource, string Assembly, string AssemblyName, Guid ModuleVersionId, string Sha256, int Size)
    {
        public void RecordDocument(CuiDocument document, string source, string declaredSourceSha256)
        {
            if (!SafeRelativeSource(source) || !IsSha256(declaredSourceSha256)) return;
            Origins.Remove(document);
            Origins.Add(document, new(this, source, declaredSourceSha256));
        }
    }

    public sealed record DocumentOrigin(Bundle EmbeddedBundle, string Source, string DeclaredSourceSha256);
    private static readonly ConditionalWeakTable<CuiDocument, DocumentOrigin> Origins = new();

    public static Bundle? CaptureBundle(Assembly assembly, string resource, byte[] admittedBytes)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("HAVEN_ROUTE_OWNER_RECEIPT"), "1", StringComparison.Ordinal) ||
            admittedBytes.Length is 0 or > 16_000_000 ||
            resource is not (CuiCompiledArtifactCodec.ResourceLogicalName or CuiCompiledArtifactCodec.V1ResourceLogicalName) || assembly.IsDynamic)
            return null;
        return new(resource, assembly.FullName ?? "", assembly.GetName().Name ?? "", assembly.ManifestModule.ModuleVersionId,
            Convert.ToHexString(SHA256.HashData(admittedBytes)), admittedBytes.Length);
    }

    public static DocumentOrigin? Observe(CuiDocument document) => Origins.TryGetValue(document, out var origin) ? origin : null;

    // A compiler's project-relative source ID is acceptable metadata. Never record arbitrary
    // paths or unbounded names from generated/third-party markup; the App also checks the assembly.
    private static bool SafeRelativeSource(string source) => source.Length is > 0 and <= 260 &&
        source.EndsWith(".cui", StringComparison.OrdinalIgnoreCase) && !source.StartsWith('/') &&
        source.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '/' or '_' or '-' or '.' or ' ') &&
        source.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));
    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
}
