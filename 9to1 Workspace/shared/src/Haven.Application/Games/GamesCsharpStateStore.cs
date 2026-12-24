using System.Text;
using System.Text.Json;

namespace Haven.Application.Games;

/// <summary>Runtime-only state for one ordinary 9to1 C# component instance. It is
/// stored outside the canonical project and staging files under a caller-owned
/// state directory (the profile Games RuntimeState folder), keyed by canonical
/// project id and component id. A saved state is ignored (stale) when the script
/// content hash or canonical exposed-property fingerprint differs, so editing
/// canonical files never silently reuses old runtime values. Malformed state
/// fails closed with state_invalid; this is not UE6/Verse persistence and does
/// not touch engine state or TIB transaction semantics.</summary>
public sealed class GamesCsharpStateStore
{
    public const string StateSchema = "9to1.game-runtime-state";
    public const int StateVersion = 1;
    private const int MaximumStateBytes = 256 * 1024;
    private const int MaximumValues = 128;
    private const int MaximumStringCharacters = 16 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _root;

    public GamesCsharpStateStore(string stateDirectory)
    {
        if (string.IsNullOrWhiteSpace(stateDirectory))
            throw new ArgumentException("The runtime state directory is required.", nameof(stateDirectory));
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stateDirectory));
    }

    public string Root => _root;

    public string StatePath(string projectId, string componentId)
    {
        ValidateId(projectId, "project");
        ValidateId(componentId, "component");
        return Path.Combine(_root, projectId, componentId + ".json");
    }

    /// <summary>Loads saved public scalar values for this component. Returns
    /// null when no state exists or when the saved script/canonical fingerprints
    /// no longer match (stale state is not an error). Corrupt or over-limit
    /// state throws state_invalid or state_unreadable.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Load(string projectId, string componentId, string script,
        string scriptSha256, string canonicalHash) =>
        Load(projectId, componentId, script, scriptSha256, canonicalHash, out _);

    /// <summary>Loads saved state and reports stale when a valid record exists but its
    /// script or canonical-property fingerprint no longer matches. Missing state is
    /// neither restored nor stale.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Load(string projectId, string componentId, string script,
        string scriptSha256, string canonicalHash, out bool stale)
    {
        stale = false;
        var path = StatePath(projectId, componentId);
        if (!File.Exists(path)) return null;
        byte[] bytes;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCsharpHostException("state_invalid", "The saved C# component state is a link; the host does not read linked state.");
            if (new FileInfo(path).Length > MaximumStateBytes)
                throw new GamesCsharpHostException("state_invalid", "The saved C# component state exceeds the 256 KiB host limit.");
            bytes = File.ReadAllBytes(path);
        }
        catch (GamesCsharpHostException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new GamesCsharpHostException("state_unreadable", "The saved C# component state could not be read: " + error.Message, error);
        }
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Invalid("The saved C# component state must be a JSON object.");
            if (!TryString(root, "schema", out var schema) || schema != StateSchema)
                throw Invalid("The saved C# component state has an unsupported schema.");
            if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var versionNumber) || versionNumber != StateVersion)
                throw Invalid("The saved C# component state has an unsupported version.");
            if (!TryString(root, "projectId", out var savedProject) || savedProject != projectId)
                throw Invalid("The saved C# component state belongs to a different project.");
            if (!TryString(root, "componentId", out var savedComponent) || savedComponent != componentId)
                throw Invalid("The saved C# component state belongs to a different component.");
            if (!TryString(root, "script", out var savedScript) || !TryString(root, "scriptSha256", out var savedScriptHash)
                || !TryString(root, "canonicalHash", out var savedCanonicalHash))
                throw Invalid("The saved C# component state is missing its script fingerprint.");
            if (savedScript != script || savedScriptHash != scriptSha256 || savedCanonicalHash != canonicalHash)
            {
                stale = true;
                return null;
            }
            if (!root.TryGetProperty("values", out var valuesElement) || valuesElement.ValueKind != JsonValueKind.Object)
                throw Invalid("The saved C# component state is missing its values object.");
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in valuesElement.EnumerateObject())
            {
                if (!IsIdentifier(property.Name) || !IsScalar(property.Value) || values.Count >= MaximumValues)
                    throw Invalid("The saved C# component state contains an invalid or over-limit value.");
                if (!values.TryAdd(property.Name, property.Value.Clone()))
                    throw Invalid("The saved C# component state repeats property '" + property.Name + "'.");
            }
            return values;
        }
        catch (GamesCsharpHostException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or DecoderFallbackException or InvalidOperationException)
        {
            throw new GamesCsharpHostException("state_invalid", "The saved C# component state is not valid JSON: " + error.Message, error);
        }
    }

    /// <summary>Atomically writes the component's public scalar values to the
    /// caller-owned runtime state directory. This never writes inside the
    /// canonical project folder or staging map.</summary>
    public void Save(string projectId, string componentId, string script, string scriptSha256, string canonicalHash,
        IReadOnlyDictionary<string, JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var path = StatePath(projectId, componentId);
        if (values.Count > MaximumValues)
            throw Invalid("A C# component can save at most " + MaximumValues + " state values.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", StateSchema);
            writer.WriteNumber("version", StateVersion);
            writer.WriteString("projectId", projectId);
            writer.WriteString("componentId", componentId);
            writer.WriteString("script", script);
            writer.WriteString("scriptSha256", scriptSha256);
            writer.WriteString("canonicalHash", canonicalHash);
            writer.WritePropertyName("values");
            writer.WriteStartObject();
            foreach (var (key, value) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!IsIdentifier(key) || !IsScalar(value))
                    throw Invalid("A C# component state value is not a bounded scalar under a valid property name.");
                writer.WritePropertyName(key);
                value.WriteTo(writer);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        if (stream.Length > MaximumStateBytes)
            throw Invalid("The C# component state exceeds the 256 KiB host limit.");
        var directory = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(directory, componentId + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temp, stream.ToArray());
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw new GamesCsharpHostException("state_save_failed", "The C# component state could not be saved: " + error.Message, error);
        }
    }

    /// <summary>Removes all saved runtime state files for one canonical project id
    /// from this state directory (never the canonical project folder). Active
    /// sessions should be released first so OnExit does not rewrite state. Returns
    /// the number of removed component state files.</summary>
    public int ResetProjectState(string projectId)
    {
        ValidateId(projectId, "project");
        var directory = Path.Combine(_root, projectId);
        if (!Directory.Exists(directory)) return 0;
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw Invalid("The saved C# component state folder is a link; the host does not clear linked state.");
            var removed = 0;
            foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw Invalid("A saved C# component state file is a link; the host does not delete linked state.");
                File.Delete(file);
                removed++;
            }
            foreach (var file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly))
                File.Delete(file);
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
            return removed;
        }
        catch (GamesCsharpHostException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new GamesCsharpHostException("state_delete_failed", "The saved C# component state could not be cleared: " + error.Message, error);
        }
    }

    private static GamesCsharpHostException Invalid(string message) => new("state_invalid", message);

    private static void ValidateId(string value, string description)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 32 || value.Any(character => !Uri.IsHexDigit(character))
            || !string.Equals(value, value.ToLowerInvariant(), StringComparison.Ordinal))
            throw new ArgumentException("The " + description + " canonical id must be 32 lowercase hex characters.", nameof(value));
    }

    private static bool TryString(JsonElement root, string name, out string value)
    {
        value = "";
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString() ?? "";
        return true;
    }

    private static bool IsScalar(JsonElement value) =>
        value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
        && (value.ValueKind != JsonValueKind.String || (value.GetString() ?? "").Length <= MaximumStringCharacters)
        && (value.ValueKind != JsonValueKind.Number || (value.TryGetDouble(out var number) && double.IsFinite(number)));

    private static bool IsIdentifier(string value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64
        && (char.IsAsciiLetter(value[0]) || value[0] == '_')
        && value.Skip(1).All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
