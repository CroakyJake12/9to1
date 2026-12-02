using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

public enum FlowArtifactFormatError { InvalidJson, InvalidDocument, UnsupportedFormat, UnsupportedVersion, TooLarge }

public sealed class FlowArtifactFormatException(FlowArtifactFormatError code, string message, Exception? inner = null)
    : IOException(message, inner)
{
    public FlowArtifactFormatError Code { get; } = code;
}

/// <summary>
/// A caller-owned processing budget, never serialized as part of the native document.
/// The real owner must choose its byte limit and explain the resource contract that supports it.
/// </summary>
public sealed class FlowArtifactByteBudget
{
    public FlowArtifactByteBudget(int maximumBytes, string reason)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes), "The Flow byte budget must be positive.");
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        MaximumBytes = maximumBytes;
        Reason = reason;
    }

    public int MaximumBytes { get; }
    public string Reason { get; }
}

/// <summary>
/// Versioned native exchange only: no file access, identity reassignment, save receipt or app registration.
/// V6 names Native Flow without assigning its extension. "9to1.Flow" / ".9to1flow" are this first
/// implementation's explicit format choice, not a pre-existing specification or registered file type.
/// Unknown object data remains opaque for recovery; successful decoding does not admit its renderer.
/// </summary>
public static class FlowArtifactCodec
{
    public const string CanonicalFormat = "9to1.Flow";
    public const string FileExtension = ".9to1flow";
    public const int CurrentSchemaVersion = 1;
    // No default byte cap: the actual owner supplies its immutable processing budget per call.
    // Owned input, a JSON tree, defensive snapshots and shared-validation output amplify memory
    // beyond serialized size. The owner must account for that amplification in its real reader
    // and memory contract; another app's unrelated reader does not establish Flow's capacity.
    // Refusal leaves input unchanged. Keep larger originals for an adequately resourced owner.
    // Keep the JSON parser and recursive duplicate/property validation finitely bounded at
    // System.Text.Json's default nesting depth. This implementation guard is not format schema.
    public const int MaximumDepth = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] EnvelopeFields = ["format", "schemaVersion", "artifactId", "revisionId", "title", "content"];
    // This is standalone native JSON, never an HTML/script fragment. Preserve Unicode as UTF-8
    // while measuring the bytes actually written, including all JSON syntax and escaping.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = MaximumDepth
    };

    public static byte[] Serialize(FlowArtifact artifact, FlowArtifactByteBudget budget)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(budget);
        try
        {
            _ = StrictUtf8.GetByteCount(artifact.Title);
            ValidateBundle(artifact.Content, budget);
            ValidateExtensions(artifact.Extensions);
            var bytes = WriteBounded(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("format", CanonicalFormat);
                writer.WriteNumber("schemaVersion", CurrentSchemaVersion);
                writer.WriteString("artifactId", artifact.ArtifactId);
                writer.WriteString("revisionId", artifact.RevisionId);
                writer.WriteString("title", artifact.Title);
                writer.WritePropertyName("content");
                JsonSerializer.Serialize(writer, artifact.Content, JsonOptions);
                foreach (var extension in artifact.Extensions)
                {
                    writer.WritePropertyName(extension.Key);
                    extension.Value.WriteTo(writer);
                }
                writer.WriteEndObject();
            }, budget);
            // The same admission catches caller-created extension collisions and the complete
            // document depth. Validation never repairs or modifies the supplied snapshot.
            _ = ReadOwned(bytes, budget);
            return bytes;
        }
        catch (FlowArtifactFormatException) { throw; }
        catch (Exception error) when (IsDataError(error))
        { throw Invalid("The Flow snapshot cannot be encoded losslessly.", error); }
    }

    public static FlowArtifact Deserialize(ReadOnlySpan<byte> utf8, FlowArtifactByteBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if (utf8.Length > budget.MaximumBytes) throw TooLarge(budget);
        if (utf8.IsEmpty) throw new FlowArtifactFormatException(FlowArtifactFormatError.InvalidJson, "The native Flow envelope is empty.");
        return ReadOwned(utf8.ToArray(), budget);
    }

    private static FlowArtifact ReadOwned(byte[] bytes, FlowArtifactByteBudget budget)
    {
        if (bytes.Length > budget.MaximumBytes) throw TooLarge(budget);
        JsonDocument document;
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaximumDepth });
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        { throw new FlowArtifactFormatException(FlowArtifactFormatError.InvalidJson, "The native Flow envelope is not bounded, valid UTF-8 JSON.", error); }

        using (document)
        {
            try
            {
                var root = document.RootElement;
                ValidateJson(root);
                RequireObject(root);
                var format = Field(root, "format");
                if (format.ValueKind != JsonValueKind.String || format.GetString() != CanonicalFormat)
                    throw new FlowArtifactFormatException(FlowArtifactFormatError.UnsupportedFormat, "This is not a native Flow envelope.");
                var version = Field(root, "schemaVersion");
                if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema) || schema != CurrentSchemaVersion)
                    throw new FlowArtifactFormatException(FlowArtifactFormatError.UnsupportedVersion, "The native Flow envelope version is unsupported; keep its original bytes.");
                var artifactId = Identity(Field(root, "artifactId"));
                var revisionId = Identity(Field(root, "revisionId"));
                var title = Field(root, "title");
                if (title.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(title.GetString()))
                    throw Invalid("Flow requires an explicit document title.");
                var content = Field(root, "content");
                RequireWireBundle(content);
                // Existing shared style/source types intentionally reject unknown style fields.
                // Do not invent a style representation or discard those fields to make a file open.
                var bundle = content.Deserialize<HomeProductivityObjectBundle>(JsonOptions)
                    ?? throw Invalid("Flow requires its existing shared object bundle.");
                ValidateBundle(bundle, budget);
                var extensions = root.EnumerateObject().Where(property =>
                        !EnvelopeFields.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
                return new(artifactId, revisionId, title.GetString()!, bundle, extensions);
            }
            catch (FlowArtifactFormatException) { throw; }
            catch (Exception error) when (IsDataError(error))
            { throw Invalid("The Flow document or shared style metadata is invalid or unsupported; its original bytes are unchanged.", error); }
        }
    }

    private static void RequireWireBundle(JsonElement value)
    {
        RequireObject(value);
        foreach (var name in new[] { "formatVersion", "objects", "styles", "assetReferences", "accessibility", "portableFallback" })
            _ = Field(value, name);
        var objects = Field(value, "objects");
        if (objects.ValueKind != JsonValueKind.Array) throw Invalid("Flow's ordered shared objects must be an array.");
        foreach (var item in objects.EnumerateArray())
        {
            RequireObject(item);
            foreach (var name in new[] { "objectId", "objectType", "schemaVersion", "content", "formatting", "accessibility", "assetReferences", "layout" })
                _ = Field(item, name);
            _ = Identity(Field(item, "objectId"));
        }
    }

    private static void ValidateBundle(HomeProductivityObjectBundle bundle, FlowArtifactByteBudget budget)
    {
        // These are the current HomeProductivityEngine bundle/style admission bounds, not new
        // Flow product limits: keep this codec compatible with that existing shared owner and
        // its style-dependency validation. A future owner must revise the shared contract
        // deliberately before it can admit larger collections; never drop objects to fit.
        if (bundle.FormatVersion != 1 || bundle.Objects is null || bundle.Objects.Count > 10000 ||
            bundle.Styles is null || bundle.Styles.Count > 500 || bundle.AssetReferences is null ||
            bundle.Accessibility.ValueKind != JsonValueKind.Object || bundle.PortableFallback.ValueKind == JsonValueKind.Undefined)
            throw Invalid("The existing shared bundle version, collections or metadata are invalid.");
        ValidateStrings(bundle.AssetReferences);
        ValidateJson(bundle.Accessibility); ValidateJson(bundle.PortableFallback);
        ValidateExtensions(bundle.Extensions);
        var ids = new HashSet<Guid>();
        foreach (var item in bundle.Objects)
        {
            if (item is null || item.ObjectId == Guid.Empty || !ids.Add(item.ObjectId) ||
                string.IsNullOrWhiteSpace(item.ObjectType) || item.SchemaVersion < 1 ||
                item.Content.ValueKind == JsonValueKind.Undefined || item.Formatting.ValueKind != JsonValueKind.Object ||
                item.Accessibility.ValueKind != JsonValueKind.Object || item.Layout.ValueKind != JsonValueKind.Object || item.AssetReferences is null)
                throw Invalid("Shared Flow objects require explicit, unique identities and typed metadata.");
            _ = StrictUtf8.GetByteCount(item.ObjectType);
            ValidateStrings(item.AssetReferences);
            ValidateJson(item.Content); ValidateJson(item.Formatting); ValidateJson(item.Accessibility); ValidateJson(item.Layout);
            ValidateExtensions(item.Extensions);
        }
        foreach (var style in bundle.Styles)
        {
            if (style is null || style.BasedOnStyleIds is null) throw Invalid("Shared styles and their dependencies must be explicit.");
            ValidateStrings([style.StyleId, style.Scope]);
            if (style.DisplayName is null) throw Invalid("A shared style display name must be explicit.");
            _ = StrictUtf8.GetByteCount(style.DisplayName);
            ValidateStrings(style.BasedOnStyleIds);
            ValidateJson(style.Properties);
            if (style.AppExtensions is { } extension) ValidateJson(extension);
            if (style.Source is { } source) ValidateStrings([source.AppId, source.ArtifactId, source.OwningRevision]);
        }

        var engine = new HomeProductivityEngine();
        // ParseBundle rejects future object schemas. Validate the currently declared subset
        // through that real shared port; retain every omitted object in the original bundle.
        var known = bundle.Objects.Where(item => engine.GetObjectSchema(item.ObjectType) is { } schema &&
            item.SchemaVersion <= schema.SchemaVersion).ToArray();
        var validation = bundle with { Objects = known };
        _ = engine.ParseBundle(StrictUtf8.GetString(WriteBounded(writer => JsonSerializer.Serialize(writer, validation, JsonOptions), budget)));
        foreach (var item in known)
            if (item.ObjectType == "text.paragraph" && (item.SchemaVersion is 1 or 2) ||
                item.SchemaVersion == 1 && (item.ObjectType is "text.heading" or "text.list" or "text.checklist" or "code.block" or "table"))
                _ = engine.RenderObject(item); // Pure canonical Notes validation; no scene is mounted.
    }

    private static void ValidateStrings(IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value)) throw Invalid("Shared identifiers and asset references must be explicit strings.");
            _ = StrictUtf8.GetByteCount(value);
        }
    }

    private static void ValidateExtensions(IEnumerable<KeyValuePair<string, JsonElement>>? extensions)
    {
        if (extensions is null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            if (!names.Add(extension.Key)) throw Invalid("Extension property names must be unambiguous.");
            _ = StrictUtf8.GetByteCount(extension.Key);
            ValidateJson(extension.Value);
        }
    }

    private static void ValidateJson(JsonElement value, int depth = 0)
    {
        if (depth > MaximumDepth || value.ValueKind == JsonValueKind.Undefined)
            throw Invalid("Flow JSON is undefined or exceeds its finite nesting bound.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Invalid("Flow property names must be unique, including case aliases.");
                _ = StrictUtf8.GetByteCount(property.Name);
                ValidateJson(property.Value, depth + 1);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) ValidateJson(item, depth + 1);
        else if (value.ValueKind == JsonValueKind.String) _ = StrictUtf8.GetByteCount(value.GetString()!);
    }

    private static JsonElement Field(JsonElement value, string name)
    {
        RequireObject(value);
        foreach (var property in value.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        throw Invalid("A required Flow field is absent: " + name + ".");
    }

    private static Guid Identity(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty
            ? id : throw Invalid("Native Flow identities must be explicit, nonempty GUIDs.");

    private static void RequireObject(JsonElement value)
    { if (value.ValueKind != JsonValueKind.Object) throw Invalid("A native Flow object was required."); }

    private static bool IsDataError(Exception error) => error is JsonException or InvalidDataException or
        ArgumentException or InvalidOperationException or NotSupportedException or FormatException;
    private static FlowArtifactFormatException Invalid(string message, Exception? inner = null) =>
        new(FlowArtifactFormatError.InvalidDocument, message, inner);
    private static FlowArtifactFormatException TooLarge(FlowArtifactByteBudget budget) =>
        new(FlowArtifactFormatError.TooLarge,
            $"Native Flow exceeds the caller's {budget.MaximumBytes} byte UTF-8 processing budget: {budget.Reason} " +
            "This is not a native format limit. The source document is unchanged; retain the original for an owner with a supported larger budget.");

    private static byte[] WriteBounded(Action<Utf8JsonWriter> write, FlowArtifactByteBudget budget)
    {
        using var stream = new BoundedBuffer(budget);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JsonOptions.Encoder }))
        { write(writer); writer.Flush(); }
        return stream.ToArray();
    }

    private sealed class BoundedBuffer(FlowArtifactByteBudget budget) : Stream
    {
        private readonly MemoryStream _bytes = new();
        public byte[] ToArray() => _bytes.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _bytes.Length;
        public override long Position { get => _bytes.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > budget.MaximumBytes - _bytes.Length) throw TooLarge(budget);
            _bytes.Write(buffer);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        { if (disposing) _bytes.Dispose(); base.Dispose(disposing); }
    }
}
