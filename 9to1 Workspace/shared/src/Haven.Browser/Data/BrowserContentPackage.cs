using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Haven.Browser;

// Preserve script-to-site associations. Never merge separate match lists or
// execute these packages through the old page-world script conversion path.
public sealed record BrowserContentRule(string[] Matches, string[] Scripts, string[] Styles, string RunAt);

public sealed record BrowserContentPackage(Guid Id, string Profile, bool Firefox, int ManifestVersion,
    string Name, string Version, BrowserContentRule[] Rules, bool Enabled)
{
    private const int MaximumContent = 512_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static bool ValidMatch(string pattern)
    {
        var slash = pattern.IndexOf('/', "https://".Length);
        if (slash < 0 || pattern.Length > 512 || pattern.Contains('\\') ||
            pattern.Any(c => !char.IsAscii(c) || char.IsControl(c) || char.IsWhiteSpace(c))) return false;
        if (!Uri.TryCreate(pattern, UriKind.Absolute, out var address) ||
            address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)) return false;
        return address.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 &&
            address.UserInfo.Length == 0 && address.IsDefaultPort && address.Fragment.Length == 0 &&
            address.Scheme + "://" + address.IdnHost == pattern[..slash] &&
            !address.Host.Contains('*') && !address.Host.EndsWith('.');
    }

    internal bool WellFormed()
    {
        try { Validate(); return true; }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return false; }
    }

    public void Validate()
    {
        if (Id == Guid.Empty || Profile is null || ManifestVersion != 3 && !(Firefox && ManifestVersion == 2) ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 75 || Name.Any(c => char.IsControl(c) ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
            string.IsNullOrEmpty(Version) || Version.Length > 23 || Version.Split('.').Length > 4 ||
            Version.Split('.').Any(part => !ushort.TryParse(part, out var n) || n.ToString() != part) ||
            !Version.Any(c => c is >= '1' and <= '9') || Rules is not { Length: > 0 and <= 16 })
            throw new InvalidOperationException("Use a named Manifest V3 extension or Firefox WebExtension with a numeric version and content scripts.");
        long total = 0;
        foreach (var rule in Rules)
        {
            if (rule is null || rule.Matches is not { Length: > 0 and <= 16 } ||
                rule.Matches.Any(match => string.IsNullOrEmpty(match) || match.Length < 9 || !ValidMatch(match)) ||
                rule.RunAt is not ("document_start" or "document_end" or "document_idle") ||
                rule.Scripts is null || rule.Styles is null || rule.Scripts.Length + rule.Styles.Length is < 1 or > 32)
                throw new InvalidOperationException("Use content scripts for specific HTTPS sites. Global access and wildcard domains are unsupported.");
            foreach (var file in rule.Scripts.Concat(rule.Styles))
                if (string.IsNullOrWhiteSpace(file) || (total += Utf8.GetByteCount(file)) > MaximumContent)
                    throw new InvalidOperationException("Extension files must be non-empty and total at most 512 KB.");
        }
    }

    internal static async Task<BrowserContentPackage> ImportAsync(string path, string profile, bool firefox, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidOperationException("Choose an extension package or manifest.");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 4_000_000 || file.LinkTarget != null)
            throw new InvalidOperationException("Choose a regular extension file up to 4 MB.");
        var unpacked = file.Name == "manifest.json";
        if (!unpacked && file.Extension.ToLowerInvariant() is not (".zip" or ".xpi"))
            throw new InvalidOperationException("Choose a ZIP, XPI or manifest.json file.");
        using var archive = unpacked ? null : ZipFile.OpenRead(file.FullName);
        if (archive?.Entries.Count > 256) throw new InvalidOperationException("Extensions can have up to 256 entries.");
        var remaining = MaximumContent + 64_000;
        async Task<string> Read(string name)
        {
            token.ThrowIfCancellationRequested();
            var parts = name.Split('/');
            if (name.Length > 256 || parts.Any(part => part is "" or "." or ".." ||
                part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))))
                throw new InvalidOperationException("Extension files must use simple relative paths.");
            Stream stream;
            if (archive != null)
            {
                var entries = archive.Entries.Where(item => item.FullName == name).ToArray();
                if (entries.Length != 1 || entries[0].Length > remaining)
                    throw new InvalidOperationException("A package file is missing, duplicated or too large.");
                stream = entries[0].Open();
            }
            else
            {
                var current = file.DirectoryName!;
                foreach (var part in parts)
                {
                    current = Path.Combine(current, part);
                    BrowserProfileStorage.DemandNotReparsePoint(current);
                }
                stream = File.OpenRead(current);
            }
            await using var owned = stream;
            using var buffer = new MemoryStream();
            var block = new byte[8192];
            int count;
            while ((count = await owned.ReadAsync(block, token).ConfigureAwait(false)) > 0)
            {
                remaining -= count;
                if (remaining < 0 || name == "manifest.json" && buffer.Length + count > 64_000)
                    throw new InvalidOperationException("The extension exceeds the content or manifest size limit.");
                buffer.Write(block, 0, count);
            }
            return Utf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
        }

        static void Only(JsonElement value, params string[] fields)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in value.EnumerateObject())
                if (!seen.Add(item.Name) || !fields.Contains(item.Name))
                    throw new InvalidOperationException("This package uses an unsupported manifest field or API. Only site-specific content scripts are supported.");
        }
        static string[] List(JsonElement value, string key) => value.TryGetProperty(key, out var array)
            ? array.EnumerateArray().Select(v => v.GetString() ?? "").ToArray() : [];

        using var document = JsonDocument.Parse(await Read("manifest.json").ConfigureAwait(false));
        var root = document.RootElement;
        Only(root, "name", "version", "description", "icons", "manifest_version", "content_scripts", "permissions", "host_permissions");
        if (List(root, "permissions").Length != 0 || List(root, "host_permissions").Length != 0)
            throw new InvalidOperationException("This extension asks for extra permissions. Only access declared by content scripts is supported.");
        var rules = new List<BrowserContentRule>();
        foreach (var item in root.GetProperty("content_scripts").EnumerateArray())
        {
            Only(item, "matches", "js", "css", "run_at");
            var scripts = new List<string>();
            var styles = new List<string>();
            foreach (var name in List(item, "js"))
            {
                if (!name.EndsWith(".js", StringComparison.Ordinal)) throw new InvalidOperationException("Choose JavaScript files ending in .js.");
                scripts.Add(await Read(name).ConfigureAwait(false));
            }
            foreach (var name in List(item, "css"))
            {
                if (!name.EndsWith(".css", StringComparison.Ordinal)) throw new InvalidOperationException("Choose style files ending in .css.");
                styles.Add(await Read(name).ConfigureAwait(false));
            }
            rules.Add(new(List(item, "matches"), scripts.ToArray(), styles.ToArray(),
                item.TryGetProperty("run_at", out var timing) ? timing.GetString() ?? "" : "document_idle"));
        }
        var package = new BrowserContentPackage(Guid.NewGuid(), profile, firefox,
            root.GetProperty("manifest_version").GetInt32(), root.GetProperty("name").GetString() ?? "",
            root.GetProperty("version").GetString() ?? "", rules.ToArray(), false);
        package.Validate();
        return package;
    }
}

public sealed partial class BrowserDataService
{
    public IReadOnlyList<BrowserContentPackage> ContentPackagesFor(string profile) =>
        _data.ContentPackages.Where(p => p != null && p.Profile == profile).Select(p => p with
        {
            Rules = p.Rules.Select(rule => rule with
            {
                Matches = rule.Matches.ToArray(), Scripts = rule.Scripts.ToArray(), Styles = rule.Styles.ToArray()
            }).ToArray()
        }).ToArray();

    public async Task ImportContentPackageAsync(string profile, string path, bool firefox, CancellationToken token)
    {
        BrowserContentPackage imported;
        try { imported = await BrowserContentPackage.ImportAsync(path, profile, firefox, token).ConfigureAwait(false); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or
            ArgumentException or UnauthorizedAccessException or IOException or InvalidDataException)
        {
            throw new InvalidOperationException("Could not read the package. Check its manifest, file types and file permissions.");
        }
        await MutateAndSaveAsync(data =>
        {
            if (data.ContentPackages.Count >= 32)
                throw new InvalidOperationException("Remove another package before importing more extensions.");
            return data with { ContentPackages = data.ContentPackages.Append(imported).ToArray() };
        }, token).ConfigureAwait(false);
    }

    public Task ChangeContentPackageAsync(string profile, Guid id, bool? enabled, CancellationToken token) =>
        MutateAndSaveAsync(data =>
        {
            var original = data.ContentPackages.SingleOrDefault(p => p.Profile == profile && p.Id == id)
                ?? throw new InvalidOperationException("This extension is no longer installed.");
            if (enabled == true)
            {
                if (!data.Settings.EnableExtensions) throw new InvalidOperationException("Extensions are disabled in this profile.");
                original.Validate();
            }
            var retained = data.ContentPackages.Where(p => p.Profile != profile || p.Id != id);
            if (enabled.HasValue) retained = retained.Append(original with { Enabled = enabled.Value });
            return data with { ContentPackages = retained.ToArray() };
        }, token);
}
