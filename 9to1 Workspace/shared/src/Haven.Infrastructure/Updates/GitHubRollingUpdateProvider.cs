/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/GitHubRollingUpdateProvider.cs, in the Infrastructure layer.
 * What: This file owns GitHubRollingOptions and GitHubRollingUpdateProvider — the architecture-specific GitHub rolling lane behind the existing IUpdateProvider/IUpdateService contracts.
 * How: Check = GET the rolling release tag, take the signed manifest asset for (channel, actual process platform), validate it intrinsically and against the pinned RSA public key, refuse downgrades. Download = GET that asset from the API (token from the credential store via AccessTokenProvider, applied only to api.github.com requests), stream it through the proven HavenDirectUpdateProvider staging path (size cap + incremental SHA-256), then write a rolling sidecar beside the staged zip for the installer. Cancellation removes partial files via the shared staging path.
 * Why: Private rolling releases need authenticated, architecture-specific selection with independently trusted authenticity — the signed manifest — while reusing the one staging pipeline instead of inventing a second download system.
 * Maintenance: Never store or log a token; it exists only in the Authorization header of API requests for the lifetime of one call. Never weaken signature, platform, channel or digest checks. The legacy placeholder feed stays available when GitHub rolling is not configured.
 */

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Configuration for <see cref="GitHubRollingUpdateProvider"/>.</summary>
public sealed record GitHubRollingOptions
{
    /// <summary>App data directory under which <c>updates/staging</c> and <c>updates/pending</c> live. Required.</summary>
    public required string DataDirectory { get; init; }

    /// <summary>GitHub repository in <c>owner/repo</c> form hosting the PRIVATE rolling releases, or <c>null</c> when rolling is not configured.</summary>
    public string? Repository { get; init; }

    /// <summary>GitHub API base URL. Must stay HTTPS.</summary>
    public string ApiBaseUrl { get; init; } = "https://api.github.com";

    /// <summary>Pinned manifest-signing public key (SPKI PEM). Required for a configured rolling lane; fail-closed when absent.</summary>
    public string? SigningPublicKeyPem { get; init; }

    /// <summary>
    /// Supplies a GitHub access token at request time (from the user credential store / provider secret store).
    /// The token is never persisted by this type and never written to disk or logs. <c>null</c> means unauthenticated
    /// (only valid for public assets; private releases will honestly fail with HTTP 401/404).
    /// </summary>
    public Func<CancellationToken, Task<string?>>? AccessTokenProvider { get; init; }

    /// <summary>Supplies the running (version, build) for downgrade comparison. Defaults to the entry-assembly probe info.</summary>
    public Func<(string Version, long Build)>? CurrentBuildProvider { get; init; }

    /// <summary>Uses an explicit platform id instead of detecting the process platform (tests and diagnostics).</summary>
    public string? PlatformIdOverride { get; init; }

    /// <summary>Maximum accepted package size in bytes (bounded download; default 1 GiB).</summary>
    public long MaxPackageBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Returns whether repository + pinned key are both configured.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Repository) && !string.IsNullOrWhiteSpace(SigningPublicKeyPem);

    /// <summary>Validates repository form (<c>owner/repo</c>, no whitespace/slashes beyond the separator).</summary>
    public void ValidateRepository()
    {
        if (string.IsNullOrWhiteSpace(Repository))
        {
            throw new InvalidOperationException("GitHub rolling updates are not configured (no repository). Configure a private releases repository or use the legacy feed.");
        }
        var parts = Repository.Split('/');
        if (parts.Length != 2 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException($"GitHub rolling repository '{Repository}' must be in 'owner/repo' form.", nameof(Repository));
        }
        if (!Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out var api) || api.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("GitHub API base URL must be absolute HTTPS.", nameof(ApiBaseUrl));
        }
    }
}

/// <summary>
/// GitHub rolling-release provider: signed per-platform manifests from a private repository's rolling release,
/// staged through the shared verified-staging pipeline. See file documentation for the security contract.
/// </summary>
public sealed class GitHubRollingUpdateProvider(GitHubRollingOptions options, HttpClient httpClient) : IChannelAwareUpdateProvider
{
    /// <summary>Suggested named HttpClient registration for dependency-injected clients.</summary>
    public const string HttpClientName = "haven-github-updates";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly object _stateLock = new();
    private RollingReleaseManifest? _verifiedManifest;
    private long _verifiedAssetId;

    /// <summary>Creates a provider with a privately owned HttpClient when none is supplied.</summary>
    public GitHubRollingUpdateProvider(GitHubRollingOptions options)
        : this(options, new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
    {
    }

    /// <summary>Options this provider was constructed with.</summary>
    public GitHubRollingOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public UpdateChannel Channel { get; set; } = UpdateChannel.RollingPreview;

    /// <inheritdoc />
    public Task<UpdateStatusReport> GetStatusAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(new UpdateStatusReport(
            InstallationSource.DirectInstall,
            Channel,
            CurrentVersion: string.Empty,
            AvailableVersion: null,
            UpdateState.Idle,
            DownloadPercent: null,
            Message: Options.IsConfigured ? "Ready to check the rolling release feed." : "GitHub rolling updates are not configured in this build.",
            StoreManaged: false));
    }

    /// <inheritdoc />
    public async Task<UpdateManifest?> CheckForUpdateAsync(string currentVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);
        Options.ValidateRepository();
        if (string.IsNullOrWhiteSpace(Options.SigningPublicKeyPem))
        {
            throw new InvalidOperationException("GitHub rolling updates need a pinned manifest-signing public key; refusing to trust unsigned manifests.");
        }

        var platformId = Options.PlatformIdOverride ?? RollingPlatform.GetCurrentPlatformId();
        var wireChannel = RollingUpdateChannelNames.ToWireName(Channel);
        var tag = RollingUpdateChannelNames.ReleaseTag(Channel);
        var manifestAssetName = RollingUpdateChannelNames.ManifestAssetName(Channel, platformId);

        var release = await GetReleaseByTagAsync(tag, cancellationToken).ConfigureAwait(false);
        if (release.ValueKind != JsonValueKind.Object) return null; // No rolling release published for this channel yet.
        long? manifestAssetId = null;
        JsonElement? assets = null;
        if (release.TryGetProperty("assets", out var assetsElement)) assets = assetsElement;
        if (assets is null) return null;
        foreach (var asset in assets.Value.EnumerateArray())
        {
            if (asset.TryGetProperty("name", out var name)
                && string.Equals(name.GetString(), manifestAssetName, StringComparison.Ordinal)
                && asset.TryGetProperty("id", out var id)
                && id.TryGetInt64(out var assetId))
            {
                manifestAssetId = assetId;
                break;
            }
        }
        if (manifestAssetId is null) return null; // No signed manifest offered for this (channel, platform).

        var manifestJson = await DownloadAssetStringCappedAsync(manifestAssetId.Value, RollingReleaseManifestCodec.MaxManifestBytes, cancellationToken).ConfigureAwait(false);
        var manifest = RollingReleaseManifestCodec.ParseAndValidate(manifestJson, DateTimeOffset.UtcNow);
        RollingReleaseManifestCodec.ValidateExpectations(manifest, wireChannel, platformId);
        if (!RollingReleaseManifestCodec.VerifySignature(manifest, Options.SigningPublicKeyPem))
        {
            throw new InvalidDataException("Signed rolling manifest verification failed against the pinned public key; refusing this release feed.");
        }
        if (manifest.Asset.SizeBytes > Options.MaxPackageBytes)
        {
            throw new InvalidDataException($"Rolling package is {manifest.Asset.SizeBytes} bytes, exceeding the {Options.MaxPackageBytes}-byte download limit.");
        }

        var (runningVersion, runningBuild) = Options.CurrentBuildProvider?.Invoke() ?? ((currentVersion), CurrentBuildFallback(currentVersion));
        if (!RollingReleaseManifestCodec.IsNewer(manifest, runningVersion, runningBuild))
        {
            lock (_stateLock) { _verifiedManifest = null; _verifiedAssetId = 0; }
            return null; // Equal build or older: no silent downgrade, nothing to offer.
        }

        // Resolve the package asset id now so DownloadAndStage can use exactly the signed asset.
        var packageAssetId = FindAssetId(assets.Value, manifest.Asset.Name);
        if (packageAssetId is null)
        {
            throw new InvalidDataException($"Rolling release does not contain the signed asset '{manifest.Asset.Name}'.");
        }
        lock (_stateLock)
        {
            _verifiedManifest = manifest;
            _verifiedAssetId = packageAssetId.Value;
        }

        var apiBase = Options.ApiBaseUrl.TrimEnd('/');
        return new UpdateManifest(
            manifest.Version,
            wireChannel,
            $"{apiBase}/repos/{Options.Repository}/releases/assets/{packageAssetId.Value}",
            manifest.Asset.Sha256,
            manifest.Asset.SizeBytes,
            manifest.ReleaseNotes,
            manifest.PublishedAt);
    }

    /// <inheritdoc />
    public async Task<string> DownloadAndStageAsync(UpdateManifest manifest, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Options.ValidateRepository();
        RollingReleaseManifest verified;
        long assetId;
        lock (_stateLock)
        {
            if (_verifiedManifest is null)
            {
                throw new InvalidOperationException("No verified rolling manifest is pending. Check for updates first.");
            }
            verified = _verifiedManifest;
            assetId = _verifiedAssetId;
        }
        if (!string.Equals(verified.Version, manifest.Version, StringComparison.Ordinal)
            || !string.Equals(verified.Asset.Sha256, manifest.Sha256, StringComparison.Ordinal)
            || verified.Asset.SizeBytes != manifest.SizeBytes)
        {
            throw new InvalidOperationException("The rolling manifest changed since the check. Run the check again before downloading.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, AssetUrl(assetId));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        await ApplyAuthorizationAsync(request, cancellationToken).ConfigureAwait(false);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Rolling package download failed with HTTP {(int)response.StatusCode} (private releases require a valid credential in the credential store).");
        }
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        // Reuse the one proven staging pipeline: size cap, incremental SHA-256, atomic move to pending.
        var staging = new HavenDirectUpdateProvider(new DirectUpdateOptions { DataDirectory = Options.DataDirectory });
        var stagedPath = await staging.StageFromStreamAsync(content, manifest, progress, cancellationToken).ConfigureAwait(false);

        // Rolling sidecar consumed by the orchestrator/installer; contains the signed manifest only — never a token.
        var sidecarPath = RollingSidecarPath(Options.DataDirectory, verified.Version);
        var tempSidecar = sidecarPath + $".tmp-{Guid.NewGuid():n}";
        await File.WriteAllTextAsync(tempSidecar, RollingReleaseManifestCodec.Serialize(verified), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        File.Move(tempSidecar, sidecarPath, overwrite: true);
        return stagedPath;
    }

    /// <summary>Returns the rolling sidecar path for a staged version (<c>updates/pending/{version}.rolling.json</c>).</summary>
    public static string RollingSidecarPath(string dataDirectory, string version) =>
        Path.Combine(dataDirectory, "updates", "pending", $"{version}.rolling.json");

    private static long CurrentBuildFallback(string _currentVersion) => 0;

    private string AssetUrl(long assetId) =>
        $"{Options.ApiBaseUrl.TrimEnd('/')}/repos/{Options.Repository}/releases/assets/{assetId}";

    private async Task ApplyAuthorizationAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Options.AccessTokenProvider is null) return;
        var token = await Options.AccessTokenProvider(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }
    }

    private async Task<JsonElement> GetReleaseByTagAsync(string tag, CancellationToken cancellationToken)
    {
        var url = $"{Options.ApiBaseUrl.TrimEnd('/')}/repos/{Options.Repository}/releases/tags/{Uri.EscapeDataString(tag)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        await ApplyAuthorizationAsync(request, cancellationToken).ConfigureAwait(false);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return default;
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Rolling release feed request failed with HTTP {(int)response.StatusCode} (tag '{tag}').");
        }
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private async Task<string> DownloadAssetStringCappedAsync(long assetId, int maxBytes, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AssetUrl(assetId));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        await ApplyAuthorizationAsync(request, cancellationToken).ConfigureAwait(false);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Rolling manifest download failed with HTTP {(int)response.StatusCode}.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffered = new MemoryStream(capacity: 4096);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffered.Length + read > maxBytes)
            {
                throw new InvalidDataException($"Rolling manifest exceeds the {maxBytes}-byte limit.");
            }
            buffered.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(buffered.ToArray());
    }

    private static long? FindAssetId(JsonElement assets, string name)
    {
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.TryGetProperty("name", out var assetName)
                && string.Equals(assetName.GetString(), name, StringComparison.Ordinal)
                && asset.TryGetProperty("id", out var id)
                && id.TryGetInt64(out var assetId))
            {
                return assetId;
            }
        }
        return null;
    }
}
