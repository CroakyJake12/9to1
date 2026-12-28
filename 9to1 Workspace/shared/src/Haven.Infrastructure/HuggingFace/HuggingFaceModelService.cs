using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Bounded HF catalogue/download client. Its production factory disables automatic
/// redirects; every hop is validated and credentials are attached only to the HF origin.</summary>
public sealed partial class HuggingFaceModelService : IHuggingFaceModelService, IDisposable
{
    public const long MaximumModelBytes = 64L * 1024 * 1024 * 1024;
    private const int MaximumMetadataBytes = 8 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly IProviderSecretStore _secrets;
    private readonly IAppPaths _paths;
    private readonly IHuggingFaceModelImporter _importer;
    private readonly bool _ownsClient;
    private readonly Action<string> _deleteStaging;

    /// <summary>Production entry point. Reuses only the maintained protected platform stores.</summary>
    public static HuggingFaceModelService Create(IProviderSecretStore secrets, IAppPaths paths)
    {
        if (secrets is not (LinuxProviderSecretStore or WindowsProviderSecretStore or UnavailableProviderSecretStore) &&
            !(OperatingSystem.IsAndroid() && secrets is IAndroidKeystoreProviderSecretStore))
            throw Error(HuggingFaceModelError.SecureStorageUnavailable);
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30), MaxResponseContentBufferSize = MaximumMetadataBytes };
        return new(http, secrets, paths, new HuggingFaceModelCtlImporter(), ownsClient: true);
    }

    /// <summary>Test-only transport/cleanup seams; production callers use the fixed-policy factory.</summary>
    internal HuggingFaceModelService(HttpClient http, IProviderSecretStore secrets, IAppPaths paths,
        IHuggingFaceModelImporter importer, bool ownsClient = false, Action<string>? deleteStaging = null)
    {
        _http = http; _secrets = secrets; _paths = paths; _importer = importer; _ownsClient = ownsClient;
        _deleteStaging = deleteStaging ?? (directory => Directory.Delete(directory, recursive: true));
        if (http.DefaultRequestHeaders.Authorization is not null || http.DefaultRequestHeaders.Contains("Cookie"))
            throw Error(HuggingFaceModelError.InvalidRequest);
    }

    private readonly object _popularityGate = new();
    private (DateTimeOffset Expires, IReadOnlyList<HuggingFaceModelSummary>? Rows) _popular;

    // This request is public and identical on every device. No account token,
    // hardware measurements or free-form search notes go to the ranking API.
    public Task<IReadOnlyList<HuggingFaceModelSummary>> ReadPopularityAsync(string profileId, CancellationToken cancellationToken)
    {
        Profile(profileId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_popularityGate)
            if (_popular.Rows is { } cached && _popular.Expires > DateTimeOffset.UtcNow)
                return Task.FromResult(cached);
        return Guard(async () =>
        {
            const string url = "https://huggingface.co/api/models?filter=gguf&limit=1000&sort=downloads&direction=-1" +
                "&expand%5B%5D=downloads&expand%5B%5D=gated&expand%5B%5D=disabled&expand%5B%5D=private";
            using var document = await MetadataAsync(new Uri(url), null, cancellationToken);
            var data = document.RootElement;
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() is 0 or > 1000)
                throw Error(HuggingFaceModelError.InvalidMetadata);
            var rows = new List<HuggingFaceModelSummary>();
            foreach (var item in data.EnumerateArray())
            {
                var id = Text(item, "id");
                if (!RepositoryPattern().IsMatch(id) || !ApprovedLocalModels.IsEligibleName(id) ||
                    !item.TryGetProperty("private", out var hidden) || hidden.ValueKind != JsonValueKind.False ||
                    !item.TryGetProperty("disabled", out var disabled) || disabled.ValueKind != JsonValueKind.False ||
                    !item.TryGetProperty("gated", out var gated) || gated.ValueKind != JsonValueKind.False) continue;
                var count = Number(item, "downloads");
                if (count > 0) rows.Add(new(id, count, 0, false));
            }
            IReadOnlyList<HuggingFaceModelSummary> result = rows.AsReadOnly();
            if (result.Count == 0) throw Error(HuggingFaceModelError.InvalidMetadata);
            lock (_popularityGate) _popular = (DateTimeOffset.UtcNow.AddMinutes(10), result);
            return result;
        });
    }

    public async Task<IReadOnlyList<HuggingFaceModelSummary>> SearchAsync(string profileId, string query, CancellationToken cancellationToken)
    {
        Profile(profileId);
        if (query is null || query.Length > 200 || query.Any(char.IsControl)) throw Error(HuggingFaceModelError.InvalidRequest);
        return await Guard(async () =>
        {
            using var json = await MetadataAsync(new Uri("https://huggingface.co/api/models?filter=gguf&limit=40&sort=downloads&direction=-1&search=" + Uri.EscapeDataString(query)), null, cancellationToken);
            if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() > 40)
                throw Error(HuggingFaceModelError.InvalidMetadata);
            var rows = new List<HuggingFaceModelSummary>();
            foreach (var row in json.RootElement.EnumerateArray())
            {
                var id = Text(row, "id");
                if (!RepositoryPattern().IsMatch(id) || !ApprovedLocalModels.IsEligibleName(id)) continue;
                rows.Add(new(id, Number(row, "downloads"), Number(row, "likes"), Gated(row)));
            }
            return (IReadOnlyList<HuggingFaceModelSummary>)rows.AsReadOnly();
        });
    }

    public Task<HuggingFaceModelDetails> GetDetailsAsync(string profileId, string repositoryId, CancellationToken cancellationToken)
    {
        Profile(profileId); Repository(repositoryId);
        return Guard(async () => await DetailsAsync(profileId, repositoryId, null, cancellationToken));
    }

    public Task<HuggingFaceModelDetails> GetRecommendationAsync(string profileId, LocalModelRecommendation recommendation,
        CancellationToken cancellationToken)
    {
        Profile(profileId);
        if (recommendation?.Repository.ForRecommendation != true ||
            !ApprovedLocalModels.Contains(recommendation.Repository, recommendation.File))
            throw Error(HuggingFaceModelError.InvalidRequest);
        return Guard(() => DetailsAsync(profileId, recommendation.Repository.RepositoryId,
            recommendation.Repository.CommitSha, cancellationToken, recommendation.File));
    }

    private static bool PublicReleaseIsClear(JsonElement row) =>
        row.TryGetProperty("private", out var hidden) && hidden.ValueKind == JsonValueKind.False &&
        row.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.False &&
        row.TryGetProperty("gated", out var gated) && gated.ValueKind == JsonValueKind.False &&
        row.TryGetProperty("securityRepoStatus", out var scan) && scan.ValueKind == JsonValueKind.Object &&
        scan.TryGetProperty("scansDone", out var scanned) && scanned.ValueKind == JsonValueKind.True &&
        scan.TryGetProperty("filesWithIssues", out var issues) && issues.ValueKind == JsonValueKind.Array &&
        issues.GetArrayLength() == 0;

    private async Task<HuggingFaceModelDetails> DetailsAsync(string profileId, string repositoryId, string? commit,
        CancellationToken ct, HuggingFaceModelFile? recommended = null)
    {
        var token = recommended is not null || _secrets is UnavailableProviderSecretStore
            ? null
            : await ReadTokenAsync(profileId, ct);
        var route = "https://huggingface.co/api/models/" + RepoRoute(repositoryId) +
            (commit is null ? "" : "/revision/" + commit) + "?blobs=true" +
            (recommended is null ? "" : "&securityStatus=true");
        using var json = await MetadataAsync(new Uri(route), token, ct);
        var row = json.RootElement;
        var sha = Text(row, "sha");
        if (!CommitPattern().IsMatch(sha) || (commit is not null && !string.Equals(commit, sha, StringComparison.OrdinalIgnoreCase)) ||
            Text(row, "id") != repositoryId) throw Error(HuggingFaceModelError.InvalidMetadata);
        var files = new List<HuggingFaceModelFile>();
        if (row.TryGetProperty("siblings", out var siblings) && siblings.ValueKind == JsonValueKind.Array)
            foreach (var sibling in siblings.EnumerateArray())
            {
                var path = Text(sibling, "rfilename");
                if (!SafeFile(path) || !ApprovedLocalModels.IsEligibleName(path) || !sibling.TryGetProperty("lfs", out var lfs) || lfs.ValueKind != JsonValueKind.Object) continue;
                var hash = Text(lfs, "sha256"); var size = Number(lfs, "size");
                if (HashPattern().IsMatch(hash) && size >= 8 && size <= MaximumModelBytes)
                    files.Add(new(path, size, hash.ToLowerInvariant()));
            }
        if (files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != files.Count)
            throw Error(HuggingFaceModelError.InvalidMetadata);
        var license = "review-required";
        if (row.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object)
        {
            var value = Text(card, "license");
            if (value.Length is > 0 and <= 128 && !value.Any(char.IsControl)) license = value;
        }
        var task = Text(row, "pipeline_tag");
        var details = new HuggingFaceModelDetails(repositoryId, sha.ToLowerInvariant(), license, Gated(row), files.AsReadOnly())
        {
            PipelineTag = task.Length is > 0 and <= 80 && !task.Any(char.IsControl) ? task : null
        };
        if (recommended is null) return details;
        // Reject stale, inaccessible or flagged releases before any staging,
        // and never promote a sibling file to the recommendation flow.
        if (!PublicReleaseIsClear(row) || !ApprovedLocalModels.Contains(details, recommended))
            throw new HuggingFaceModelException(HuggingFaceModelError.InvalidMetadata,
                "The recommended release could not be verified. Choose a different model.");
        return details with { Files = Array.AsReadOnly(new[] { recommended }), ForRecommendation = true };
    }

    public Task<HuggingFaceInstallResult> InstallAsync(string profileId, HuggingFaceModelDetails model,
        HuggingFaceModelFile file, IProgress<HuggingFaceInstallProgress>? progress, CancellationToken cancellationToken)
    {
        Profile(profileId);
        if (model is null || file is null) throw Error(HuggingFaceModelError.InvalidRequest);
        Repository(model.RepositoryId);
        if (!CommitPattern().IsMatch(model.CommitSha) || !SafeFile(file.Path) || !HashPattern().IsMatch(file.Sha256) ||
            file.Size < 8 || file.Size > MaximumModelBytes) throw Error(HuggingFaceModelError.InvalidRequest);
        return Guard(async () =>
        {
            if (model.ForRecommendation && !ApprovedLocalModels.Contains(model, file))
                throw Error(HuggingFaceModelError.InvalidMetadata);
            var pinned = await DetailsAsync(profileId, model.RepositoryId, model.CommitSha, cancellationToken,
                model.ForRecommendation ? file : null);
            var selected = pinned.Files.SingleOrDefault(f => f.Path == file.Path);
            if (selected is null || selected.Size != file.Size || !selected.Sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw Error(HuggingFaceModelError.InvalidMetadata);
            var staging = CreateStaging();
            HuggingFaceInstallResult result;
            var cleanupPending = false;
            var installed = false;
            try
            {
                var target = Path.Combine(staging, "download.gguf");
                var token = pinned.ForRecommendation || _secrets is UnavailableProviderSecretStore
                    ? null
                    : await ReadTokenAsync(profileId, cancellationToken);
                var uri = new Uri("https://huggingface.co/" + RepoRoute(pinned.RepositoryId) + "/resolve/" + pinned.CommitSha + "/" +
                    string.Join('/', selected.Path.Split('/').Select(Uri.EscapeDataString)));
                using (var response = await SendAsync(uri, token, cancellationToken))
                {
                    if (response.Content.Headers.ContentLength is { } length && length != selected.Size)
                        throw Error(HuggingFaceModelError.IntegrityFailure);
                    if (response.Content.Headers.ContentEncoding.Count != 0) throw Error(HuggingFaceModelError.DownloadRejected);
                    await DownloadAsync(response, target, selected, progress, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new(HuggingFaceInstallPhase.Importing, selected.Size, selected.Size));
                var source = "https://huggingface.co/" + pinned.RepositoryId + "/blob/" + pinned.CommitSha + "/" +
                    string.Join('/', selected.Path.Split('/').Select(Uri.EscapeDataString));
                var id = "hf-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pinned.RepositoryId + "\n" + selected.Path + "\n" + selected.Sha256)))[..32];
                await _importer.ImportAsync(new(target, id, pinned.RepositoryId + "/" + selected.Path, pinned.License,
                    source, selected.Sha256, selected.Size), cancellationToken);
                installed = true;
                result = new HuggingFaceInstallResult(id, pinned.RepositoryId, pinned.CommitSha, selected.Path, selected.Sha256, selected.Size);
                // The committed installation receipt takes priority over a cancelled or broken UI
                // progress observer. Nothing after this point turns an installation into a failure.
                try { progress?.Report(new(HuggingFaceInstallPhase.Installed, selected.Size, selected.Size)); }
                catch { }
            }
            finally
            {
                try { _deleteStaging(staging); }
                catch
                {
                    cleanupPending = true;
                    RetainCleanupReason(staging, installed);
                }
            }
            return result with { CleanupPending = cleanupPending };
        });
    }

    private static void RetainCleanupReason(string staging, bool installed)
    {
        // Best-effort private recovery marker. Never retain exception text, credentials, HTTP
        // addresses or signed URLs. The download already lives beneath a verified private parent.
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var output = new FileStream(Path.Combine(staging, "cleanup-pending.json"), options);
            JsonSerializer.Serialize(output, new { reason = "temporary-download-cleanup-failed", installed, recordedAt = DateTimeOffset.UtcNow });
        }
        catch { } // Recovery recording must also preserve the original operation outcome.
    }

    private static async Task DownloadAsync(HttpResponseMessage response, string target, HuggingFaceModelFile file,
        IProgress<HuggingFaceInstallProgress>? progress, CancellationToken ct)
    {
        var header = await DownloadVerifiedAsync(response, target, file, progress, ct);
        if (!header.AsSpan(0, 4).SequenceEqual("GGUF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) is not (2 or 3))
            throw Error(HuggingFaceModelError.IntegrityFailure);
    }

    private static async Task<byte[]> DownloadVerifiedAsync(HttpResponseMessage response, string target, HuggingFaceModelFile file,
        IProgress<HuggingFaceInstallProgress>? progress, CancellationToken ct)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var header = new byte[8]; var headerCount = 0; long received = 0;
        progress?.Report(new(HuggingFaceInstallPhase.Downloading, 0, file.Size));
        await using (var output = new FileStream(target, options))
        {
            var buffer = new byte[128 * 1024];
            while (true)
            {
                var count = await input.ReadAsync(buffer, ct);
                if (count == 0) break;
                if (count > file.Size - received) throw Error(HuggingFaceModelError.IntegrityFailure);
                var take = Math.Min(count, 8 - headerCount);
                buffer.AsSpan(0, take).CopyTo(header.AsSpan(headerCount)); headerCount += take;
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), ct);
                received += count;
                progress?.Report(new(HuggingFaceInstallPhase.Downloading, received, file.Size));
            }
            await output.FlushAsync(ct);
        }
        progress?.Report(new(HuggingFaceInstallPhase.Validating, received, file.Size));
        if (received != file.Size || headerCount != 8 ||
            !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw Error(HuggingFaceModelError.IntegrityFailure);
        return header;
    }

    private sealed class PackageProgress(long prior, long total, IProgress<HuggingFaceInstallProgress> observer)
        : IProgress<HuggingFaceInstallProgress>
    {
        private long _published = -1;
        public void Report(HuggingFaceInstallProgress value)
        {
            var received = prior + value.ReceivedBytes;
            if (value.ReceivedBytes != value.TotalBytes && received / 1_048_576 == _published) return;
            _published = received / 1_048_576;
            observer.Report(new(value.Phase, received, total));
        }
    }

    public Task<string> InstallPackageAsync(string profileId, PinnedModelPackage package,
        IProgress<HuggingFaceInstallProgress>? progress, CancellationToken token)
    {
        Profile(profileId);
        ArgumentNullException.ThrowIfNull(package);
        return Guard(async () =>
        {
            var root = package.Root(_paths);
            var drive = DriveInfo.GetDrives().Where(d => root.StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal))
                .OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
            if (drive is null || drive.AvailableFreeSpace < package.Bytes + 2147483648L)
                throw Error(HuggingFaceModelError.DownloadRejected);
            var staging = CreateStaging();
            try
            {
                PrivateDirectory(Path.Combine(_paths.DataDirectory, "Dulche"), true);
                PrivateDirectory(Path.GetDirectoryName(root)!, true);
                // Never overwrite a pre-existing installation. The registry
                // verifies it before the host reports it as usable.
                if (Directory.Exists(root)) { PrivateDirectory(root, false); return root; }
                long prior = 0;
                foreach (var file in package.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var parts = file.Path.Split('/');
                    if (parts.Length > 2 || parts.Any(p => p.Length == 0 || p is "." or ".." ||
                        p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))))
                        throw Error(HuggingFaceModelError.InvalidMetadata);
                    if (parts.Length == 2) PrivateDirectory(Path.Combine(staging, parts[0]), true);
                    var url = "https://huggingface.co/" + RepoRoute(package.Repository) + "/resolve/" +
                        package.Revision + "/" + string.Join('/', parts.Select(Uri.EscapeDataString));
                    // Pinned public packages never read the profile's Hub token.
                    using var response = await SendAsync(new Uri(url), null, token);
                    if (response.Content.Headers.ContentEncoding.Count != 0 ||
                        response.Content.Headers.ContentLength is long size && size != file.Size)
                        throw Error(HuggingFaceModelError.IntegrityFailure);
                    await DownloadVerifiedAsync(response, Path.Combine(staging, file.Path), file,
                        progress is null ? null : new PackageProgress(prior, package.Bytes, progress), token);
                    prior += file.Size;
                }
                token.ThrowIfCancellationRequested();
                Directory.Move(staging, root);
                return root;
            }
            finally
            {
                if (Directory.Exists(staging))
                    try { _deleteStaging(staging); } catch (IOException) { RetainCleanupReason(staging, false); }
            }
        });
    }

    public async Task<bool> HasTokenAsync(string profileId, CancellationToken cancellationToken)
    {
        if (_secrets is UnavailableProviderSecretStore)
            throw Error(HuggingFaceModelError.SecureStorageUnavailable);
        return !string.IsNullOrEmpty(await ReadTokenAsync(profileId, cancellationToken));
    }

    public async Task SaveTokenAsync(string profileId, string token, CancellationToken cancellationToken)
    {
        if (_secrets is UnavailableProviderSecretStore)
            throw Error(HuggingFaceModelError.SecureStorageUnavailable);
        var identity = Profile(profileId);
        if (token is null || token.Length is < 8 or > 512 || !token.StartsWith("hf_", StringComparison.Ordinal) ||
            token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw Error(HuggingFaceModelError.InvalidRequest);
        try { await _secrets.SetAsync(identity, "access-token", token, cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch { throw Error(HuggingFaceModelError.SecureStorageUnavailable); }
    }

    public async Task RemoveTokenAsync(string profileId, CancellationToken cancellationToken)
    {
        if (_secrets is UnavailableProviderSecretStore)
            throw Error(HuggingFaceModelError.SecureStorageUnavailable);
        var identity = Profile(profileId);
        try { await _secrets.DeleteAsync(identity, "access-token", cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch { throw Error(HuggingFaceModelError.SecureStorageUnavailable); }
    }

    private async Task<string?> ReadTokenAsync(string profileId, CancellationToken ct)
    {
        var identity = Profile(profileId);
        try { return await _secrets.GetAsync(identity, "access-token", ct); }
        catch (OperationCanceledException) { throw; }
        catch { throw Error(HuggingFaceModelError.SecureStorageUnavailable); }
    }

    private async Task<JsonDocument> MetadataAsync(Uri uri, string? token, CancellationToken ct)
    {
        using var response = await SendAsync(uri, token, ct, metadata: true);
        if (response.Content.Headers.ContentLength > MaximumMetadataBytes) throw Error(HuggingFaceModelError.InvalidMetadata);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var bytes = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, ct);
            if (count == 0) break;
            if (bytes.Length + count > MaximumMetadataBytes) throw Error(HuggingFaceModelError.InvalidMetadata);
            bytes.Write(buffer, 0, count);
        }
        return JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, string? token, CancellationToken ct, bool metadata = false)
    {
        for (var hop = 0; hop <= 5; hop++)
        {
            if (!Allowed(uri) || (metadata && uri.Host != "huggingface.co")) throw Error(HuggingFaceModelError.DownloadRejected);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("9to1-Haven-ModelBrowser/1.0");
            if (token is not null && uri.Host == "huggingface.co") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            // Also refuse injected handlers that followed a redirect behind this boundary.
            if (response.RequestMessage?.RequestUri is { } actual && actual != uri)
            { response.Dispose(); throw Error(HuggingFaceModelError.DownloadRejected); }
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location; response.Dispose();
                if (location is null || hop == 5 || !Uri.TryCreate(uri, location, out var next)) throw Error(HuggingFaceModelError.DownloadRejected);
                uri = next; continue;
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized) { response.Dispose(); throw Error(HuggingFaceModelError.AuthenticationRequired); }
            if (response.StatusCode == HttpStatusCode.Forbidden) { response.Dispose(); throw Error(HuggingFaceModelError.AccessDenied); }
            if (response.StatusCode != HttpStatusCode.OK) { response.Dispose(); throw Error(HuggingFaceModelError.Unavailable); }
            return response;
        }
        throw Error(HuggingFaceModelError.DownloadRejected);
    }

    // Explicit download origins published by https://huggingface.co/.well-known/meta.json.
    // Metadata and credentials remain limited to huggingface.co in SendAsync.
    private static bool Allowed(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.Host is "huggingface.co" or "cdn-lfs.huggingface.co" or "cdn-lfs-us-1.hf.co" or "cdn-lfs-eu-1.hf.co" or "cdn-lfs.hf.co" or "cas-bridge.xethub.hf.co" or "transfer.xethub.hf.co"
            or "aws.cdn.hf.co" or "us.aws.cdn.hf.co" or "us-east-1.aws.cdn.hf.co" or "us-west-2.aws.cdn.hf.co"
            or "eu-west-3.aws.cdn.hf.co" or "ap-southeast-1.aws.cdn.hf.co" or "us.gcp.cdn.hf.co"
            or "us-east1.us.gcp.cdn.hf.co" or "us-central1.us.gcp.cdn.hf.co" or "us-west4.us.gcp.cdn.hf.co"
            or "europe-west4.us.gcp.cdn.hf.co" or "asia-southeast1.us.gcp.cdn.hf.co";

    private string CreateStaging()
    {
        var data = Path.GetFullPath(_paths.DataDirectory);
        for (var current = new DirectoryInfo(data); current is not null; current = current.Parent)
            if (!current.Exists || current.LinkTarget is not null || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw Error(HuggingFaceModelError.DownloadRejected);
        PrivateDirectory(data, create: false);
        var parent = Path.Combine(data, "HuggingFaceStaging"); PrivateDirectory(parent, create: true);
        var staging = Path.Combine(parent, Guid.NewGuid().ToString("N")); PrivateDirectory(staging, create: true);
        return staging;
    }

    private static void PrivateDirectory(string path, bool create)
    {
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (create && !Directory.Exists(path))
        {
            if (OperatingSystem.IsWindows())
            {
                var owner = WindowsIdentity.GetCurrent().User ?? throw Error(HuggingFaceModelError.DownloadRejected);
                var security = new DirectorySecurity();
                security.SetOwner(owner); security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(path).Create(security);
            }
            else Directory.CreateDirectory(path, mode);
        }
        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget is not null || (directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~mode) != 0))
            throw Error(HuggingFaceModelError.DownloadRejected);
        if (OperatingSystem.IsWindows() && create)
        {
            var owner = WindowsIdentity.GetCurrent().User ?? throw Error(HuggingFaceModelError.DownloadRejected);
            var security = directory.GetAccessControl();
            if (!security.AreAccessRulesProtected || !Equals(security.GetOwner(typeof(SecurityIdentifier)), owner))
                throw Error(HuggingFaceModelError.DownloadRejected);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !rule.IdentityReference.Equals(owner))
                    throw Error(HuggingFaceModelError.DownloadRejected);
        }
    }

    private static string Profile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 256 || profileId.Any(char.IsControl)) throw Error(HuggingFaceModelError.InvalidRequest);
        return "huggingface-profile-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
    }
    private static void Repository(string value)
    { if (value is null || !RepositoryPattern().IsMatch(value)) throw Error(HuggingFaceModelError.InvalidRequest); }
    private static string RepoRoute(string id) => string.Join('/', id.Split('/').Select(Uri.EscapeDataString));
    private static bool SafeFile(string value) => value.Length is > 5 and <= 512 && value.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) &&
        !SplitFilePattern().IsMatch(value) &&
        !value.Any(c => char.IsControl(c) || c is '\\' or ':' or '%' or '?' or '#') &&
        value.Split('/').All(p => p.Length is > 0 and <= 255 && p is not "." and not ".." && !p.EndsWith(' ') && !p.EndsWith('.'));
    private static string Text(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static long Number(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? Math.Max(0, number) : 0;
    private static bool Gated(JsonElement row) => row.TryGetProperty("gated", out var value) && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString() is not (null or "false")));
    private static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (HuggingFaceModelException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (JsonException) { throw Error(HuggingFaceModelError.InvalidMetadata); }
        catch { throw Error(HuggingFaceModelError.Unavailable); }
    }
    internal static HuggingFaceModelException Error(HuggingFaceModelError code) => new(code, code switch
    {
        HuggingFaceModelError.AuthenticationRequired => "Hugging Face requires an access token for this model.",
        HuggingFaceModelError.AccessDenied => "Access denied. Check the token and accept the model's access conditions on Hugging Face.",
        HuggingFaceModelError.InvalidRequest => "The model browser request is invalid.",
        HuggingFaceModelError.InvalidMetadata => "Hugging Face did not provide complete pinned GGUF metadata. Refresh the model details.",
        HuggingFaceModelError.DownloadRejected => "The model download location or staging directory was refused.",
        HuggingFaceModelError.IntegrityFailure => "The downloaded model failed its size, SHA-256 or GGUF validation.",
        HuggingFaceModelError.ImportFailed => "The canonical local model importer could not install this model.",
        HuggingFaceModelError.SecureStorageUnavailable => "Protected credential storage is unavailable. No plaintext fallback is used.",
        _ => "The Hugging Face model operation is unavailable. Try again later."
    });
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPattern();
    [GeneratedRegex(@"\A[0-9a-fA-F]{40}\z", RegexOptions.CultureInvariant)] private static partial Regex CommitPattern();
    [GeneratedRegex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant)] private static partial Regex HashPattern();
    [GeneratedRegex(@"-\d{5}-of-\d{5}\.gguf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SplitFilePattern();
    public void Dispose() { if (_ownsClient) _http.Dispose(); }
}
