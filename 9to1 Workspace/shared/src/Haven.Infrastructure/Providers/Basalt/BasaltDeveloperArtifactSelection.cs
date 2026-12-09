using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dulche.Runtime;

namespace Haven.Infrastructure;

/// <summary>Untrusted nonsecret configuration only. Selection grants no read, model use,
/// publisher trust, installation status or native readiness. Home must review this FULL tuple;
/// the same current Task admission and an individual Home Accept remain mandatory (the Basalt
/// analogue of <c>StrataDeveloperArtifactSelection</c>).</summary>
public sealed record BasaltDeveloperArtifactSelection(ModelIdentity Model, string ServerRoot,
    StrataInstalledFile ServerFile, string PackRoot, StrataInstalledFile PackFile,
    StrataDeveloperRequirements Requirements, IReadOnlyList<int> CudaDeviceIndices,
    string LoopbackBaseAddress, long? KvBytesPerToken = null, string? ServePythonPath = null);

internal sealed record BasaltDeveloperArtifactCapture(BasaltDeveloperArtifactSelection Selection,
    JsonElement Arguments, string Digest, InferenceModelRequirements Requirements,
    Uri LoopbackBaseAddress, long? KvBytesPerToken, string? ServePythonPath)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    internal static BasaltDeveloperArtifactCapture Capture(string configurationJson)
    {
        if (Encoding.UTF8.GetByteCount(configurationJson) is < 1 or > 64 * 1024)
            throw new InvalidDataException("The explicit Basalt artifact tuple must fit 64 KiB.");
        var bytes = Encoding.UTF8.GetBytes(configurationJson);
        using (var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 })) DemandDistinctProperties(document.RootElement);
        var selected = JsonSerializer.Deserialize<BasaltDeveloperArtifactSelection>(bytes, Json)
            ?? throw new InvalidDataException("No explicit Basalt artifact selection was supplied.");
        if (selected.Model is null || string.IsNullOrWhiteSpace(selected.Model.ProviderId) ||
            string.IsNullOrWhiteSpace(selected.Model.ModelId) || selected.Model.ArtifactRevision is { } revision && string.IsNullOrWhiteSpace(revision) ||
            selected.Model.ProviderId.Length > 128 || selected.Model.ModelId.Length > 512 || selected.Model.ArtifactRevision is { Length: > 1024 } ||
            !Root(selected.ServerRoot) || !Root(selected.PackRoot) || selected.ServerRoot == selected.PackRoot ||
            selected.ServerFile is null || !File(selected.ServerFile) ||
            selected.PackFile is null || !File(selected.PackFile) ||
            !selected.PackFile.RelativeName.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase) ||
            selected.Requirements is null || !Sha(selected.Requirements.ArtifactFingerprint) ||
            string.IsNullOrWhiteSpace(selected.Requirements.Architecture) || string.IsNullOrWhiteSpace(selected.Requirements.Family) ||
            string.IsNullOrWhiteSpace(selected.Requirements.Quantization) || string.IsNullOrWhiteSpace(selected.Requirements.NativeRegistration) ||
            selected.Requirements.MinimumRamBytes < 0 || selected.Requirements.MinimumVramBytes < 0 || selected.Requirements.ContextTokens <= 0 ||
            !Strings(selected.Requirements.RequiredFeatures) || selected.CudaDeviceIndices is null || selected.CudaDeviceIndices.Count is < 1 or > 64 ||
            selected.CudaDeviceIndices.Any(device => device < 0) || selected.CudaDeviceIndices.Distinct().Count() != selected.CudaDeviceIndices.Count ||
            !Uri.TryCreate(selected.LoopbackBaseAddress, UriKind.Absolute, out var loopback) || !loopback.IsLoopback || loopback.Port <= 0 ||
            selected.KvBytesPerToken is <= 0 ||
            selected.ServePythonPath is { } pythonPath && (!IsCanonicalPosixRoot(pythonPath) || pythonPath.Length > 4096))
            throw new InvalidDataException("The explicit complete Basalt artifact tuple is invalid.");
        selected = selected with
        {
            ServerFile = selected.ServerFile with { }, PackFile = selected.PackFile with { },
            CudaDeviceIndices = Array.AsReadOnly(selected.CudaDeviceIndices.ToArray()),
            Requirements = selected.Requirements with { RequiredFeatures = Array.AsReadOnly(selected.Requirements.RequiredFeatures.ToArray()) }
        };
        var req = selected.Requirements;
        // Basalt packs are the v2 Basalt format on the centralized topology; the tuple
        // validator in BasaltNativeArtifactSource re-checks both independently.
        var requirements = new InferenceModelRequirements(selected.Model, req.ArtifactFingerprint, req.Architecture,
            req.Family, "Basalt", req.Quantization, req.RequiredFeatures.ToFrozenSet(StringComparer.Ordinal),
            req.MinimumRamBytes, req.MinimumVramBytes, req.ContextTokens, NativeRegistration: req.NativeRegistration);
        var args = JsonSerializer.SerializeToElement(selected, Json);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(args.GetRawText())));
        return new(selected, args, digest, requirements, loopback, selected.KvBytesPerToken, selected.ServePythonPath);
    }

    private static void DemandDistinctProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var properties = value.EnumerateObject().ToArray();
            if (properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length)
                throw new InvalidDataException("Duplicate Basalt artifact fields are not a reviewable tuple.");
            foreach (var property in properties) DemandDistinctProperties(property.Value);
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) DemandDistinctProperties(item);
    }
    private static bool Strings(IReadOnlyList<string>? values) => values is { Count: <= 128 } &&
        values.All(value => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl)) && values.Distinct(StringComparer.Ordinal).Count() == values.Count;
    private static bool Sha(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool Root(string? value) => value is { Length: > 1 and <= 4096 } && !value.Any(char.IsControl) &&
        (Path.IsPathFullyQualified(value) ? value == Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) : IsCanonicalPosixRoot(value));
    private static bool IsCanonicalPosixRoot(string value) => value[0] == '/' && !value.Contains('\\') && !value.EndsWith('/') &&
        value.Split('/').Skip(1).All(segment => segment is not ("" or "." or ".."));
    private static bool File(StrataInstalledFile file) => file.RelativeName is { Length: > 0 and <= 255 } && file.RelativeName is not ("." or "..") &&
        file.RelativeName.IndexOfAny(['/', '\\', '\0']) < 0 && file.Length is > 0 and <= 64L * 1024 * 1024 * 1024 && Sha(file.Sha256);
}
