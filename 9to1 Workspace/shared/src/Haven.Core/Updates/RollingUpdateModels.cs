/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Core/Updates/RollingUpdateModels.cs, in the Core layer, which owns stable entities, enums, value objects, and contracts.
 * What: This file owns RollingAsset, RollingReleaseManifest, UpdatePackageDescriptor and RollingUpdateChannelNames for the signed GitHub rolling lane. The legacy UpdateManifest remains the generic staged-package contract; these records are the independently trusted, per-platform rolling contract that sits beside it.
 * How: Manifests are parsed and validated in Infrastructure; the canonical signing payload is defined there too and mirrored by the release generator. Records are immutable and serialized as JSON; property names are part of the wire/persistence contract.
 * Why: A rolling update must select exactly one signed asset for the actual process platform, refuse downgrades by (version, build), and carry enough identity (revision) for the post-swap probe to prove what actually restarted.
 * Maintenance: Extend additively only. Never accept a manifest whose platform, channel, asset name, digest or signature does not match the pinned expectation.
 */

namespace Haven.Core;

/// <summary>The single downloadable asset a rolling manifest offers.</summary>
/// <param name="Name">Asset file name; for rolling releases always <c>9to1-{version}-{platform}.zip</c>.</param>
/// <param name="Sha256">Lowercase 64-character hexadecimal SHA-256 of the asset bytes.</param>
/// <param name="SizeBytes">Exact asset size in bytes.</param>
public sealed record RollingAsset(string Name, string Sha256, long SizeBytes);

/// <summary>
/// A signed rolling-release manifest fetched from the private GitHub release. Authenticity comes from
/// <see cref="Signature"/> (RSA PKCS#1 v1.5 + SHA-256 over the canonical payload) verified against a public key
/// pinned in product configuration, never from the transport alone.
/// </summary>
/// <param name="SchemaVersion">Manifest schema version; only <c>1</c> is accepted.</param>
/// <param name="Version">Semver-ish product version, e.g. <c>1.4.0</c>.</param>
/// <param name="Build">Monotonically increasing build number for this version; equal-version downgrades compare on it.</param>
/// <param name="Revision">Source revision the build was produced from (display/probe identity).</param>
/// <param name="Channel">Wire channel name, e.g. <c>rolling-preview</c>.</param>
/// <param name="Platform">Platform identifier, e.g. <c>linux-arm64</c>.</param>
/// <param name="PublishedAt">Publication timestamp; implausible values are rejected.</param>
/// <param name="ReleaseNotes">Human-readable notes; may be empty.</param>
/// <param name="Asset">The one asset this manifest offers.</param>
/// <param name="Signature">Base64 RSA signature over the canonical payload (without this field).</param>
/// <param name="KeyId">Optional signing-key identifier for key rotation.</param>
public sealed record RollingReleaseManifest(
    int SchemaVersion,
    string Version,
    long Build,
    string Revision,
    string Channel,
    string Platform,
    DateTimeOffset PublishedAt,
    string ReleaseNotes,
    RollingAsset Asset,
    string Signature,
    string? KeyId = null);

/// <summary>
/// Descriptor stored at the root of every rolling zip. The installer re-checks it against the signed manifest,
/// so a wrong-architecture or mismatched archive is rejected before any pointer moves.
/// </summary>
/// <param name="Platform">Platform this archive was built for.</param>
/// <param name="Version">Product version inside the archive.</param>
/// <param name="Build">Build number inside the archive.</param>
/// <param name="Revision">Source revision inside the archive.</param>
/// <param name="Channel">Wire channel the archive belongs to.</param>
/// <param name="MainExecutable">Archive-relative path of the executable to probe and launch.</param>
public sealed record UpdatePackageDescriptor(
    string Platform,
    string Version,
    long Build,
    string Revision,
    string Channel,
    string MainExecutable);

/// <summary>Maps <see cref="UpdateChannel"/> values to the wire names used in rolling release tags, manifest file names and manifests.</summary>
public static class RollingUpdateChannelNames
{
    /// <summary>Returns the wire name (<c>stable</c>, <c>preview</c>, <c>development</c>, <c>rolling-preview</c>) for a channel.</summary>
    public static string ToWireName(UpdateChannel channel) => channel switch
    {
        UpdateChannel.Stable => "stable",
        UpdateChannel.Preview => "preview",
        UpdateChannel.Development => "development",
        UpdateChannel.RollingPreview => "rolling-preview",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown update channel."),
    };

    /// <summary>Returns the expected rolling asset name for a version/platform pair.</summary>
    public static string AssetName(string version, string platform) => $"9to1-{version}-{platform}.zip";

    /// <summary>Returns the rolling release tag for a channel, e.g. <c>rolling-preview</c> channel <c>rolling-preview</c> becomes tag <c>rolling-rolling-preview</c>.</summary>
    public static string ReleaseTag(UpdateChannel channel) => $"rolling-{ToWireName(channel)}";

    /// <summary>Returns the manifest asset name for a channel/platform pair, e.g. <c>rolling-manifest-rolling-preview-linux-arm64.json</c>.</summary>
    public static string ManifestAssetName(UpdateChannel channel, string platform) =>
        $"rolling-manifest-{ToWireName(channel)}-{platform}.json";
}
