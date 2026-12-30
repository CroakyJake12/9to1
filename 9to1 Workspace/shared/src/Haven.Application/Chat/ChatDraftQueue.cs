using System.Text.Json;

namespace Haven.Application;

/// <summary>Only text and a local editing identity can survive a restart.
/// The draft row already pins the conversation and branch. The live decision
/// to dispatch after a successful response is deliberately never serialised.</summary>
public sealed record ChatQueuedText(Guid Id, string Text);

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
        if (items is null || items.Any(item => item is null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Text))
            || items.Select(item => item.Id).Distinct().Count() != items.Length)
            throw new InvalidDataException("The saved follow-up queue could not be read.");
        return Array.AsReadOnly(items);
    }

    public static string? Encode(IReadOnlyList<ChatQueuedText> items) =>
        items.Count == 0 ? null : JsonSerializer.Serialize(items);
}
