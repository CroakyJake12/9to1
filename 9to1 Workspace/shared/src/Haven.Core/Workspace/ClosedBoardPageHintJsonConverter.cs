using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Core;

/// <summary>Only the optional recently-closed Board metadata uses this converter.
/// A wrong-shaped hint may be ignored without accepting a malformed workspace,
/// changing another field's parsing, or reconstructing an app route/authority.</summary>
public sealed class ClosedBoardPageHintJsonConverter : JsonConverter<BoardPageRestoreHint>
{
    public override BoardPageRestoreHint? Read(ref Utf8JsonReader reader, Type typeToConvert,
        JsonSerializerOptions options)
    {
        // Consume the exact complete optional value first. A structurally invalid
        // workspace JSON stream still fails normally; a valid but bad hint does not.
        using var json = JsonDocument.ParseValue(ref reader);
        var value = json.RootElement;
        if (value.ValueKind != JsonValueKind.Object) return null;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!fields.Add(field.Name) || field.Value.ValueKind != JsonValueKind.String) return null;
        if (fields.Count != 6 ||
            !TryId(value, "tabId", out var tab) || !TryId(value, "documentId", out var document) ||
            !TryId(value, "revisionId", out var revision) ||
            !TryText(value, "profileId", out var profile) ||
            !TryText(value, "sourceAddress", out var source) ||
            !TryText(value, "pageId", out var page)) return null;
        var hint = new BoardPageRestoreHint(tab, document, revision, profile, source, page);
        // Self-consistency is syntax only. The window and Browse independently
        // compare the hint to the exact outer saved tab before fresh admission.
        return IsWellFormed(hint) ? hint : null;
    }

    public override void Write(Utf8JsonWriter writer, BoardPageRestoreHint value,
        JsonSerializerOptions options)
    {
        if (!IsWellFormed(value)) { writer.WriteNullValue(); return; }
        writer.WriteStartObject();
        writer.WriteString("tabId", value.TabId.ToString("D"));
        writer.WriteString("documentId", value.DocumentId.ToString("D"));
        writer.WriteString("revisionId", value.RevisionId.ToString("D"));
        writer.WriteString("profileId", value.ProfileId);
        writer.WriteString("sourceAddress", value.SourceAddress);
        writer.WriteString("pageId", value.PageId);
        writer.WriteEndObject();
    }

    private static bool IsWellFormed(BoardPageRestoreHint hint) =>
        AppContentAddress.TryParse(hint.SourceAddress, out var address) && address is not null &&
        hint.Matches(hint.TabId, hint.ProfileId, address);

    private static bool TryText(JsonElement value, string name, out string text)
    {
        text = string.Empty;
        if (!value.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String ||
            field.GetString() is not { } found) return false;
        text = found;
        return true;
    }

    private static bool TryId(JsonElement value, string name, out Guid id)
    {
        id = Guid.Empty;
        return TryText(value, name, out var text) && Guid.TryParseExact(text, "D", out id) &&
            id != Guid.Empty && text == id.ToString("D");
    }
}
