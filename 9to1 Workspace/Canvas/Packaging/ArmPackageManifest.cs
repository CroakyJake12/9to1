using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HavenOS.Apps.Canvas.Packaging;

/// <summary>
/// Typed reason why manifest emission was refused.
/// </summary>
public sealed record ManifestEmissionFailure
{
    public required string ArtifactPath { get; init; }
    public required InventoryFailureKind Kind { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// Result of attempting to emit a deterministic package manifest.
/// </summary>
public sealed record ManifestEmissionResult
{
    public required bool Success { get; init; }
    public string? ManifestJson { get; init; }
    public IReadOnlyList<ManifestEmissionFailure> Failures { get; init; } = [];
}

/// <summary>
/// A single artifact entry in the emitted manifest.
/// </summary>
public sealed record ManifestArtifactEntry
{
    [JsonPropertyName("path")]
    public required string RelativePath { get; init; }

    [JsonPropertyName("architecture")]
    public required string Architecture { get; init; }

    [JsonPropertyName("length")]
    public required long Length { get; init; }

    [JsonPropertyName("sha256")]
    public required string Sha256 { get; init; }
}

/// <summary>
/// Top-level manifest document.
/// </summary>
public sealed record PackageManifest
{
    [JsonPropertyName("artifacts")]
    public required IReadOnlyList<ManifestArtifactEntry> Artifacts { get; init; }
}

/// <summary>
/// Emits deterministic sorted JSON manifests from validated ARM package layouts.
/// </summary>
public static class ArmPackageManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Enumerates files under packageRoot, classifies architecture, computes SHA-256 + length,
    /// and emits sorted deterministic JSON. Refuses when validation fails.
    /// </summary>
    public static ManifestEmissionResult Emit(string packageRoot)
    {
        var validation = ArmPackageInventory.Validate(packageRoot);
        if (!validation.IsValid)
        {
            var failures = validation.Failures.Select(f => new ManifestEmissionFailure
            {
                ArtifactPath = f.ArtifactPath,
                Kind = f.Kind,
                Message = f.Message
            }).ToList();

            return new ManifestEmissionResult
            {
                Success = false,
                Failures = failures
            };
        }

        var entries = new List<ManifestArtifactEntry>();
        var allFiles = Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories);

        foreach (var fullPath in allFiles)
        {
            var relativePath = Path.GetRelativePath(packageRoot, fullPath)
                .Replace(Path.DirectorySeparatorChar, '/');

            var arch = ClassifyArchitecture(relativePath);
            var bytes = File.ReadAllBytes(fullPath);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

            entries.Add(new ManifestArtifactEntry
            {
                RelativePath = relativePath,
                Architecture = arch.ToString(),
                Length = bytes.Length,
                Sha256 = hash
            });
        }

        entries.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.Ordinal));

        var manifest = new PackageManifest { Artifacts = entries };
        var json = JsonSerializer.Serialize(manifest, JsonOptions);

        return new ManifestEmissionResult
        {
            Success = true,
            ManifestJson = json
        };
    }

    /// <summary>
    /// Classifies architecture from runtimes/&lt;rid&gt; path segments and known artifact names.
    /// </summary>
    internal static ArtifactArchitecture ClassifyArchitecture(string relativePath)
    {
        var segments = relativePath.Split('/', '\\');

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals("runtimes", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < segments.Length)
            {
                var rid = segments[i + 1].ToLowerInvariant();
                if (rid.Contains("arm64")) return ArtifactArchitecture.Arm64;
                if (rid.Contains("x64")) return ArtifactArchitecture.X64;
                if (rid.Contains("any")) return ArtifactArchitecture.AnyCpu;
            }
        }

        var fileName = Path.GetFileName(relativePath).ToLowerInvariant();
        if (fileName.EndsWith(".dll") || fileName.EndsWith(".so") || fileName.EndsWith(".dylib"))
            return ArtifactArchitecture.AnyCpu;

        return ArtifactArchitecture.Unknown;
    }
}
