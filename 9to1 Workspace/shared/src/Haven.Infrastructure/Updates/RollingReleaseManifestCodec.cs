/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/RollingReleaseManifestCodec.cs, in the Infrastructure layer.
 * What: This file owns RollingReleaseManifestCodec: strict parse/validation of rolling manifests, the canonical signing payload, RSA PKCS#1 v1.5 + SHA-256 sign/verify, and downgrade comparison.
 * How: The canonical payload is a fixed-order newline join of every trusted field (schema, version, build, revision, channel, platform, published-at in round-trip "O" format, asset name, asset SHA-256, asset size). The signature covers exactly those bytes, encoded UTF-8 without BOM. The Python release generator (eng/release-delivery/rolling_release.py) produces byte-identical payloads; the verification tests pin both sides.
 * Why: Transport TLS alone is not independent authenticity for a private feed: the manifest must verify against a public key pinned in product configuration before any asset is trusted, and the asset digest inside the signed payload is what the download is checked against.
 * Maintenance: Never change field order or format without bumping SchemaVersion and updating the generator and its tests together. Never accept an unsigned manifest in a configured install.
 */

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Strict parsing, canonical signing payload and signature verification for <see cref="RollingReleaseManifest"/>.</summary>
public static partial class RollingReleaseManifestCodec
{
    /// <summary>Only manifest schema this build accepts.</summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>Maximum accepted rolling-manifest payload size in bytes.</summary>
    public const int MaxManifestBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private const string SemverishPattern = """^\d+\.\d+(\.\d+){0,2}(-[0-9A-Za-z.\-]+)?$""";
    private const string Sha256HexPattern = """^[0-9a-fA-F]{64}$""";
    private const string RevisionishPattern = """^[0-9A-Za-z][0-9A-Za-z.\-]{0,127}$""";

    [GeneratedRegex(SemverishPattern)]
    private static partial Regex Semverish();

    [GeneratedRegex(Sha256HexPattern)]
    private static partial Regex Sha256Hex();

    [GeneratedRegex(RevisionishPattern)]
    private static partial Regex RevisionPattern();

    /// <summary>
    /// Parses and strictly validates raw rolling-manifest JSON. Channel/platform/asset-name agreement with the
    /// caller's expectations is enforced by <see cref="ValidateExpectations"/>; this method enforces intrinsic rules.
    /// </summary>
    /// <param name="json">Raw manifest text.</param>
    /// <param name="utcNow">Current UTC time, injected for testability.</param>
    /// <returns>The validated manifest with normalized digest casing.</returns>
    /// <exception cref="InvalidDataException">On any rule violation.</exception>
    public static RollingReleaseManifest ParseAndValidate(string json, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
        {
            throw new InvalidDataException($"Rolling manifest exceeds the {MaxManifestBytes}-byte limit.");
        }

        RollingReleaseManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<RollingReleaseManifest>(json, JsonOptions)
                ?? throw new InvalidDataException("Rolling manifest was empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Rolling manifest is not valid JSON: {ex.Message}", ex);
        }

        if (manifest.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException($"Rolling manifest schema version {manifest.SchemaVersion} is not supported (expected {SupportedSchemaVersion}).");
        }
        if (string.IsNullOrWhiteSpace(manifest.Version) || !Semverish().IsMatch(manifest.Version.Trim()))
        {
            throw new InvalidDataException("Rolling manifest version is missing or not semver-ish.");
        }
        if (manifest.Build < 1)
        {
            throw new InvalidDataException("Rolling manifest build must be a positive monotonically increasing number.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Revision) || !RevisionPattern().IsMatch(manifest.Revision.Trim()))
        {
            throw new InvalidDataException("Rolling manifest revision is missing or contains unsafe characters.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Channel))
        {
            throw new InvalidDataException("Rolling manifest channel is missing.");
        }
        if (!RollingPlatform.IsSupportedPlatformId(manifest.Platform))
        {
            throw new InvalidDataException($"Rolling manifest platform '{manifest.Platform}' is not a supported platform id.");
        }
        if (manifest.PublishedAt > utcNow.AddDays(1))
        {
            throw new InvalidDataException("Rolling manifest publish date lies implausibly far in the future.");
        }
        if (manifest.PublishedAt < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero))
        {
            throw new InvalidDataException("Rolling manifest publish date is missing or implausibly old.");
        }
        if (manifest.Asset is null || string.IsNullOrWhiteSpace(manifest.Asset.Name))
        {
            throw new InvalidDataException("Rolling manifest asset is missing.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Asset.Sha256) || !Sha256Hex().IsMatch(manifest.Asset.Sha256.Trim()))
        {
            throw new InvalidDataException("Rolling manifest asset SHA-256 must be exactly 64 hexadecimal characters.");
        }
        if (manifest.Asset.SizeBytes <= 0)
        {
            throw new InvalidDataException("Rolling manifest asset size must be positive.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Signature))
        {
            throw new InvalidDataException("Rolling manifest signature is missing; unsigned manifests are refused.");
        }

        return manifest with
        {
            Version = manifest.Version.Trim(),
            Revision = manifest.Revision.Trim(),
            Channel = manifest.Channel.Trim(),
            Platform = manifest.Platform.Trim(),
            ReleaseNotes = manifest.ReleaseNotes ?? string.Empty,
            Asset = manifest.Asset with
            {
                Name = manifest.Asset.Name.Trim(),
                Sha256 = manifest.Asset.Sha256.Trim().ToLowerInvariant(),
            },
            Signature = manifest.Signature.Trim(),
            KeyId = string.IsNullOrWhiteSpace(manifest.KeyId) ? null : manifest.KeyId.Trim(),
        };
    }

    /// <summary>Enforces that a manifest is exactly the release the caller asked the feed for.</summary>
    /// <param name="manifest">Validated manifest.</param>
    /// <param name="expectedWireChannel">Wire channel requested by the user preference.</param>
    /// <param name="expectedPlatform">Actual process platform id.</param>
    /// <exception cref="InvalidDataException">On channel, platform or asset-name mismatch.</exception>
    public static void ValidateExpectations(RollingReleaseManifest manifest, string expectedWireChannel, string expectedPlatform)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!string.Equals(manifest.Channel, expectedWireChannel, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Rolling manifest channel '{manifest.Channel}' does not match the requested channel '{expectedWireChannel}'.");
        }
        if (!string.Equals(manifest.Platform, expectedPlatform, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Rolling manifest platform '{manifest.Platform}' does not match this process platform '{expectedPlatform}'; refusing a wrong-architecture update.");
        }
        var expectedAssetName = RollingUpdateChannelNames.AssetName(manifest.Version, manifest.Platform);
        if (!string.Equals(manifest.Asset.Name, expectedAssetName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Rolling manifest asset name '{manifest.Asset.Name}' does not match the expected '{expectedAssetName}'.");
        }
    }

    /// <summary>
    /// Builds the canonical signing payload: fixed-order fields joined by <c>\n</c>, publish date in round-trip
    /// <c>"O"</c> format, UTF-8 without BOM, no trailing newline. Mirrored byte-for-byte by the Python generator.
    /// </summary>
    public static byte[] CanonicalPayload(RollingReleaseManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var text = string.Join("\n",
            "schemaVersion=" + manifest.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "version=" + manifest.Version,
            "build=" + manifest.Build.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "revision=" + manifest.Revision,
            "channel=" + manifest.Channel,
            "platform=" + manifest.Platform,
            "publishedAt=" + manifest.PublishedAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            "assetName=" + manifest.Asset.Name,
            "assetSha256=" + manifest.Asset.Sha256.ToLowerInvariant(),
            "assetSizeBytes=" + manifest.Asset.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Encoding.UTF8.GetBytes(text);
    }

    /// <summary>Verifies <see cref="RollingReleaseManifest.Signature"/> against a pinned RSA public key (SPKI PEM).</summary>
    /// <param name="manifest">Manifest to verify.</param>
    /// <param name="publicKeyPem">Pinned public key in SubjectPublicKeyInfo PEM form; this is configuration, never a secret.</param>
    /// <returns><c>true</c> only when the signature is valid for the canonical payload.</returns>
    public static bool VerifySignature(RollingReleaseManifest manifest, string publicKeyPem)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPem);
        byte[] signature;
        try { signature = Convert.FromBase64String(manifest.Signature); }
        catch (FormatException) { return false; }
        using var rsa = RSA.Create();
        try { rsa.ImportFromPem(publicKeyPem); }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException) { return false; }
        return rsa.VerifyData(CanonicalPayload(manifest), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>Signs a manifest with an RSA private key and returns it with <see cref="RollingReleaseManifest.Signature"/> set. Used by tests and local fixtures; production signing happens in the release pipeline.</summary>
    public static RollingReleaseManifest Sign(RollingReleaseManifest manifest, RSA rsa)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(rsa);
        var signature = rsa.SignData(CanonicalPayload(manifest), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return manifest with { Signature = Convert.ToBase64String(signature) };
    }

    /// <summary>
    /// Decides whether a candidate manifest may replace the current build. Newer version wins; equal version needs a
    /// strictly greater build. Older versions and equal/equal builds are downgrades or no-ops and never newer.
    /// </summary>
    /// <param name="candidate">Offered manifest.</param>
    /// <param name="currentVersion">Running version string.</param>
    /// <param name="currentBuild">Running build number (0 when the running build does not report one).</param>
    public static bool IsNewer(RollingReleaseManifest candidate, string currentVersion, long currentBuild)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);
        if (HavenDirectUpdateProvider.IsNewerVersion(candidate.Version, currentVersion)) return true;
        if (HavenDirectUpdateProvider.IsNewerVersion(currentVersion, candidate.Version)) return false;
        // Same version (string-equal modulo the normalizer): only a strictly newer build counts.
        return candidate.Build > currentBuild;
    }

    /// <summary>Serializes a manifest for sidecars/job files (never contains any credential).</summary>
    public static string Serialize(RollingReleaseManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest);
    }

    /// <summary>Deserializes a manifest previously written by <see cref="Serialize"/> and re-validates it intrinsically (signature checked separately by callers).</summary>
    public static RollingReleaseManifest Deserialize(string json, DateTimeOffset utcNow) => ParseAndValidate(json, utcNow);
}
