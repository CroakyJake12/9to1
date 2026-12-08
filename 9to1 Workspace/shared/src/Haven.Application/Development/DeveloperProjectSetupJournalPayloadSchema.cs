using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Haven.Application;

/// <summary>Raw-shape admission for the new root-only journal mode. This check does not issue
/// source, Home, or Files authority; a syntactically valid record is only recovery metadata.</summary>
public static class DeveloperProjectSetupJournalPayloadSchema
{
    private const int MaximumRootOnlyPayloadBytes = 16 * 1024;

    /// <summary>Returns false without applying new schema rules to legacy records.
    /// Recognizes attempted root-only routing before any last-property-wins deserialization.</summary>
    public static bool ValidateRootOnlyIfPresent(JsonElement payload)
    {
        if (!HasRootOnlyMarker(payload)) return false;
        DemandBounded(payload);
        var checkpoint = ExactObject(payload, "Intent", "Revision", "Observations");
        DemandInteger(checkpoint["Revision"], 1, long.MaxValue);
        var intent = ExactObject(checkpoint["Intent"], "SetupId", "OriginalActor", "OriginalFilesStoreId",
            "OriginalFilesConfigurationDigest", "OriginalDestinationFolderId", "OriginalDestinationFolderRevision",
            "OriginalSourceCaptureReference", "OriginalSourceDigest", "WorkspaceId", "ExpectedWorkspaceRevision",
            "ProjectId", "RootId", "ProjectFolderId", "ProjectName", "Folders", "Files", "Steps", "Mode",
            "OriginalExistingProjectRoot", "OriginalRootIdentity");
        DemandInteger(intent["Mode"], (int)DeveloperProjectSetupMode.RegisterExistingRootOnly,
            (int)DeveloperProjectSetupMode.RegisterExistingRootOnly);
        DemandInteger(intent["ExpectedWorkspaceRevision"], 0, 0);
        foreach (var key in new[] { "SetupId", "OriginalFilesStoreId", "OriginalDestinationFolderId", "OriginalDestinationFolderRevision",
                     "WorkspaceId", "ProjectId", "RootId", "ProjectFolderId" })
            DemandGuid(intent[key]);
        DemandHash(intent["OriginalFilesConfigurationDigest"]);
        DemandHash(intent["OriginalSourceDigest"]);
        DemandText(intent["OriginalSourceCaptureReference"], 256);
        DemandText(intent["ProjectName"], 120);
        DemandText(intent["OriginalExistingProjectRoot"], 2048);

        var actor = ExactObject(intent["OriginalActor"], "ActorId", "ProfileId", "AccountId", "OrganisationId", "AuthenticationRevision");
        DemandText(actor["ActorId"], 256);
        DemandGuid(actor["ProfileId"]);
        DemandNull(actor["AccountId"]);
        DemandNull(actor["OrganisationId"]);
        DemandText(actor["AuthenticationRevision"], 256);
        var identity = ExactObject(intent["OriginalRootIdentity"], "Algorithm", "Sha256");
        DemandText(identity["Algorithm"], 64);
        DemandHash(identity["Sha256"]);
        DemandArray(intent["Folders"], 0);
        DemandArray(intent["Files"], 0);
        DemandArray(intent["Steps"], 4);
        DemandArray(checkpoint["Observations"], 4);
        foreach (var step in intent["Steps"].EnumerateArray())
        {
            var fields = ExactObject(step, "StepId", "Kind", "FileId", "FolderId");
            DemandGuid(fields["StepId"]);
            DemandGuid(fields["FolderId"]);
            DemandNull(fields["FileId"]);
            DemandInteger(fields["Kind"], (int)DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder,
                (int)DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace);
        }

        foreach (var observation in checkpoint["Observations"].EnumerateArray())
        {
            var fields = ExactObject(observation, "StepId", "State", "OriginalReceiptReference", "OriginalOutcomeDigest", "ErrorCode");
            DemandGuid(fields["StepId"]);
            var state = (DeveloperProjectSetupStepState)DemandInteger(fields["State"], 0, (int)DeveloperProjectSetupStepState.Unresolved);
            if (state == DeveloperProjectSetupStepState.Acknowledged)
            {
                DemandText(fields["OriginalReceiptReference"], 256);
                DemandHash(fields["OriginalOutcomeDigest"]);
            }
            else
            {
                DemandNull(fields["OriginalReceiptReference"]);
                DemandNull(fields["OriginalOutcomeDigest"]);
            }
            if (state == DeveloperProjectSetupStepState.Unresolved) DemandText(fields["ErrorCode"], 128);
            else DemandNull(fields["ErrorCode"]);
        }
        return true;
    }

    private static bool HasRootOnlyMarker(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return false;
        // Inspect every direct Intent/Mode occurrence, including differently cased aliases.
        // An earlier root-only marker cannot be shadowed by a later legacy object or mode.
        foreach (var child in payload.EnumerateObject())
        {
            if (!child.Name.Equals("Intent", StringComparison.OrdinalIgnoreCase) || child.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var property in child.Value.EnumerateObject())
            {
                if (!property.Name.Equals("Mode", StringComparison.OrdinalIgnoreCase)) continue;
                var mode = property.Value;
                if ((mode.ValueKind == JsonValueKind.Number && mode.TryGetDouble(out var number) &&
                     number == (int)DeveloperProjectSetupMode.RegisterExistingRootOnly) ||
                    (mode.ValueKind == JsonValueKind.String &&
                     (mode.ValueEquals("2") || mode.ValueEquals(nameof(DeveloperProjectSetupMode.RegisterExistingRootOnly)))))
                    return true;
            }
        }
        return false;
    }

    private static void DemandBounded(JsonElement payload)
    {
        // Bound bytes/depth before decoding any accepted root-only strings or collections.
        // JsonElement.WriteTo retains every property, so duplicate occurrences cannot evade the byte cap.
        try
        {
            using var writer = new Utf8JsonWriter(new BoundedWriter(), new JsonWriterOptions { MaxDepth = 12 });
            payload.WriteTo(writer);
            writer.Flush();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        { throw new InvalidDataException("Root-only setup JSON exceeds the supported shape or size.", error); }
    }

    private static Dictionary<string, JsonElement> ExactObject(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid();
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var name = property.Name;
            if (Array.IndexOf(fields, name) < 0 || !result.TryAdd(name, property.Value)) throw Invalid();
        }
        if (result.Count != fields.Length) throw Invalid();
        return result;
    }
    private static void DemandArray(JsonElement value, int count)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count) throw Invalid();
    }
    private static void DemandNull(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Null) throw Invalid();
    }
    private static long DemandInteger(JsonElement value, long minimum, long maximum)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var integer) || integer < minimum || integer > maximum ||
            value.GetRawText() != integer.ToString(CultureInfo.InvariantCulture)) throw Invalid();
        return integer;
    }
    private static string DemandText(JsonElement value, int maximum)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text ||
            text.Length > maximum || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl)) throw Invalid();
        return text;
    }
    private static void DemandGuid(JsonElement value)
    {
        var text = DemandText(value, 36);
        if (!Guid.TryParseExact(text, "D", out var guid) || guid == Guid.Empty || text != guid.ToString("D")) throw Invalid();
    }
    private static void DemandHash(JsonElement value)
    {
        var text = DemandText(value, 64);
        if (text.Length != 64 || text.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("Root-only setup JSON has missing, duplicate, unknown or invalid fields.");

    private sealed class BoundedWriter : IBufferWriter<byte>
    {
        private readonly byte[] _bytes = new byte[MaximumRootOnlyPayloadBytes];
        private int _written;
        public void Advance(int count) { Check(count); _written += count; }
        public Memory<byte> GetMemory(int sizeHint = 0) { Check(Math.Max(1, sizeHint)); return _bytes.AsMemory(_written); }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        private void Check(int count)
        {
            if (count < 0 || count > _bytes.Length - _written)
                throw new InvalidDataException("Root-only setup JSON exceeds the supported byte limit.");
        }
    }
}
