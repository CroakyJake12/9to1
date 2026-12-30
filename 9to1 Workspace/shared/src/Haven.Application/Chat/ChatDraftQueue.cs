using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Application;

/// <summary>One branch-owned follow-up. Never store file contents, local
/// paths, resolved tools or permission grants. A decision to continue after a
/// successful reply belongs only to the originating live page.</summary>
public sealed record ChatQueuedText(Guid Id, string Text)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogueReferencesJson { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? AttachmentIds { get; init; }
    [JsonIgnore] public IReadOnlyList<Guid> Files => AttachmentIds ?? [];

    internal bool Valid()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Text) || Files.Any(id => id == Guid.Empty)) return false;
        if (CatalogueReferencesJson is null) return true;
        if (ChatDraftCatalogue.Read(CatalogueReferencesJson) is not { } catalogue) return false;
        return catalogue.Inline is null || catalogue.Positions(Text, Files).SequenceEqual(catalogue.Inline);
    }
}

public sealed record ChatDraftQueueChange(string? Before, string? After)
{
    public const int Capacity = 8;

    public static IReadOnlyList<ChatQueuedText> Read(string? payload)
    {
        if (payload is null) return [];
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() is < 1 or > Capacity)
            throw new InvalidDataException("The saved follow-up queue has an invalid size.");
        var items = document.RootElement.Deserialize<ChatQueuedText[]>();
        var files = new HashSet<Guid>();
        if (items is null || items.Any(item => item is null || !item.Valid() || item.Files.Any(id => !files.Add(id))) ||
            items.Select(item => item.Id).Distinct().Count() != items.Length)
            throw new InvalidDataException("The saved follow-up queue could not be read.");
        return Array.AsReadOnly(items);
    }

    public static Guid[] PendingFiles(string? payload) =>
        Read(payload).SelectMany(item => item.Files).ToArray();

    public static string? Encode(IReadOnlyList<ChatQueuedText> items) =>
        items.Count == 0 ? null : JsonSerializer.Serialize(items);
}
