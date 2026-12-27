using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>Acquire a separately published editor installer. Never install an unsigned
/// package, launch downloaded code or send profile credentials to the release host.</summary>
public static class GamesEditorDownload
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseCookies = false, UseDefaultCredentials = false, AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromMinutes(2) };

    private sealed record Part(string Name, long Size, string Sha256);
    private sealed record Index(string Version, string Platform, string Revision, Part[] Parts);
    private const string Release = "https://github.com/CroakyJake12/9to1/releases/download/ue6-editor-6.0.0/";

    private static async Task<HttpResponseMessage> RequestAsync(string name, CancellationToken token)
    {
        var uri = new Uri(Release + name);
        for (var hop = 0; hop < 4; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("9to1-Games/1.0");
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is < 300 or >= 400) return response;
            using (response)
            {
                if (response.Headers.Location is not { } location) throw new InvalidDataException();
                uri = new Uri(uri, location);
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                    uri.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException();
            }
        }
        throw new InvalidDataException();
    }

    public static async Task<string> FetchAsync(CancellationToken token)
    {
        var platform = RuntimeInformation.RuntimeIdentifier;
        if (platform is not ("linux-x64" or "win-x64" or "osx-arm64"))
            return "No 9to1 editor download is available for this platform.";
        var stem = $"9to1-editor-{GameEngineFoundation.PinnedUe6EngineVersion}-{platform}";
        using var response = await RequestAsync(stem + ".json", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return "No editor package is available from 9to1 GitHub Releases yet.";
        response.EnsureSuccessStatusCode();
        var key = ServiceCollectionExtensions.LoadPinnedSigningPublicKey();
        if (string.IsNullOrWhiteSpace(key)) return "This build has no trusted release key. The editor was not downloaded.";
        await response.Content.LoadIntoBufferAsync(65536, token);
        using var envelope = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var bytes = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key);
        if (!rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException();
        var index = JsonSerializer.Deserialize<Index>(bytes);
        if (index is not { Parts.Length: > 0 and <= 48 } || index.Platform != platform ||
            index.Version != GameEngineFoundation.PinnedUe6EngineVersion || !GameEngineFoundation.IsQualifiedRevision(index.Revision))
            throw new InvalidDataException();
        var total = 0L;
        for (var i = 0; i < index.Parts.Length; ++i)
        {
            if (index.Parts[i] is not { Sha256.Length: 64, Size: > 0 and <= 2000000000 } part ||
                !part.Sha256.All(Uri.IsHexDigit) || part.Name != $"{stem}.zip.{i+1:D3}") throw new InvalidDataException();
            total += part.Size;
        }
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidDataException();
        Directory.CreateDirectory(folder);
        var final = Path.Combine(folder, stem + ".zip");
        if (File.Exists(final)) return "The editor archive already exists in Downloads. Check it before downloading again.";
        var drive = DriveInfo.GetDrives().Where(d => folder.StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal))
            .OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
        if (drive == null || drive.AvailableFreeSpace < total + 2147483648L) return "Free up space in Downloads and try again.";
        var pending = final + "." + Guid.NewGuid().ToString("N") + ".partial";
        await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            131072, FileOptions.Asynchronous))
        {
            try
            {
                var buffer = new byte[131072];
                foreach (var part in index.Parts)
                {
                    using var asset = await RequestAsync(part.Name, token);
                    asset.EnsureSuccessStatusCode();
                    await using var stream = await asset.Content.ReadAsStreamAsync(token);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long written = 0;
                    int count;
                    while ((count = await stream.ReadAsync(buffer.AsMemory(), token)) != 0)
                    {
                        written += count;
                        if (written > part.Size) throw new InvalidDataException();
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), token);
                    }
                    if (written != part.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), part.Sha256,
                        StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                }
                await output.FlushAsync(token);
            }
            catch { await output.DisposeAsync(); File.Delete(pending); throw; }
        }
        try { token.ThrowIfCancellationRequested(); File.Move(pending, final, overwrite: false); }
        catch { File.Delete(pending); throw; }
        return "Verified editor package saved to Downloads. Open the archive to finish setup.";
    }
}
