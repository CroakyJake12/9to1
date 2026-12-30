using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Haven.Core;

namespace Haven.Application;

/// <summary>One insertion point including the side of adjacent items.</summary>
public readonly record struct ChatInlineAnchor(int Offset, int Preceding)
{
    public ChatInlinePosition[] Insert(IReadOnlyList<ChatInlinePosition> items, string text, string kind, Guid id)
    {
        var offset = ChatInlinePosition.Boundary(text, Offset);
        var ordered = items.Where(p => p.Kind != kind || p.Id != id).ToList();
        var index = ordered.Count(p => p.Offset < offset) +
            Math.Clamp(Preceding, 0, ordered.Count(p => p.Offset == offset));
        ordered.Insert(index, new(kind, id, offset));
        return ordered.ToArray();
    }
}

/// <summary>An ordered position in the plain draft, never a capability or grant.
/// The same position is used on both sides of a transfer between Chat and Team.</summary>
public sealed record ChatInlinePosition(string Kind, Guid Id, int Offset)
{
    [JsonIgnore] public string Key => $"{Kind}:{Id:D}";
    public bool IsValidFor(string text) => Id != Guid.Empty && Offset >= 0 && Offset <= text.Length &&
        Kind is "attachment" or "agent" or "instruction" or "app" or "capability" or "tab" &&
        !(Offset > 0 && Offset < text.Length && char.IsHighSurrogate(text[Offset - 1]) && char.IsLowSurrogate(text[Offset]));

    public static ChatInlinePosition? FromChip(string key, int offset)
    {
        if (Guid.TryParse(key, out var file)) return new("attachment", file, offset);
        var colon = key.IndexOf(':');
        if (colon <= 0) return null;
        var kind = key[..colon];
        // Team command IDs carry a conversation and branch prefix. Do not
        // persist that presentation prefix or a legacy local path.
        if (kind is not ("attachment" or "agent" or "instruction" or "app" or "capability" or "tab")) return null;
        var last = kind == "capability" ? key.LastIndexOf(':') : colon;
        return Guid.TryParse(key.AsSpan(last + 1), out var id) && id != Guid.Empty ? new(kind, id, offset) : null;
    }

    public static int Boundary(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        return offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) &&
            char.IsHighSurrogate(text[offset - 1]) ? offset + 1 : offset;
    }

    // For edits in secondary hosts that have a text signal but no native
    // caret, preserve the common prefix/suffix and move interior items with
    // the edit. The editor itself supplies precise side-of-pill positions.
    public static ChatInlinePosition[] Rebase(IEnumerable<ChatInlinePosition> prior, string before, string after)
    {
        var adjust = RebaseOffsets(before, after);
        return prior.Select(item => item with { Offset = adjust(item.Offset) }).ToArray();
    }

    public static Func<int, int> RebaseOffsets(string before, string after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var oldEnd = before.Length;
        var newEnd = after.Length;
        while (oldEnd > start && newEnd > start && before[oldEnd - 1] == after[newEnd - 1])
        { oldEnd--; newEnd--; }
        return offset => Boundary(after, offset <= start ? offset :
            offset >= oldEnd ? offset + newEnd - oldEnd : newEnd);
    }
}

/// <summary>Passive, display-only snapshot of a reference on one user message.</summary>
public sealed record ChatInlineChip(ChatInlinePosition Position, string Label, string Icon)
{
    public static string DisplayLabel(string value)
    {
        var label = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        if (label.Length == 0) return "Attachment";
        return label.Length <= 512 ? label : label[..ChatInlinePosition.Boundary(label, 510)] + "…";
    }

    internal bool IsValidFor(string text) => Position is not null && Position.IsValidFor(text) &&
        Label is { Length: > 0 and <= 512 } && !string.IsNullOrWhiteSpace(Label) && !Label.Any(char.IsControl) &&
        Icon is { Length: > 0 and <= 64 } && Icon.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}

/// <summary>Matches the exact admitted plain text. Display metadata is never
/// deserialised into a tool offer, a permission, a file path or an action.</summary>
public sealed class ChatInlineInput
{
    private const string Field = "inlineChips";
    private const int MaxCount = 256;
    private sealed record Envelope(int Version, string TextHash, ChatInlineChip[] Items);
    private readonly string _prompt;
    public IReadOnlyList<ChatInlineChip> Items { get; }

    private ChatInlineInput(string prompt, ChatInlineChip[] items)
    {
        _prompt = prompt;
        Items = Array.AsReadOnly(items);
    }

    private static string TextHash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Valid(IReadOnlyList<ChatInlineChip>? items, string content)
    {
        if (items is not { Count: > 0 and <= MaxCount }) return false;
        var prior = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || !item.IsValidFor(content) || item.Position.Offset < prior || !ids.Add(item.Position.Key))
                return false;
            prior = item.Position.Offset;
        }
        return true;
    }

    public static ChatInlineInput? Capture(string draft, string prompt, IReadOnlyList<ChatInlineChip> chips)
    {
        if (chips.Count == 0) return null;
        if (draft != prompt && draft.Trim() != prompt)
            throw new InvalidOperationException("The draft changed. Check its inline items before sending.");
        var trim = draft == prompt ? 0 : draft.Length - draft.TrimStart().Length;
        var frozen = chips.Select(chip => chip with
        {
            Label = ChatInlineChip.DisplayLabel(chip.Label),
            Position = chip.Position with { Offset = ChatInlinePosition.Boundary(prompt, chip.Position.Offset - trim) }
        }).ToArray();
        if (!Valid(frozen, prompt))
            throw new InvalidOperationException("Review the inline items before sending this message.");
        return new(prompt, frozen);
    }

    internal string MetadataFor(string prompt, string? existing = null)
    {
        if (prompt != _prompt)
            throw new InvalidOperationException("This inline selection belongs to a different message.");
        var metadata = existing is null ? new JsonObject() : JsonNode.Parse(existing)?.AsObject()
            ?? throw new InvalidDataException("The original message metadata is unavailable.");
        metadata[Field] = JsonSerializer.SerializeToNode(new Envelope(1, TextHash(prompt), Items.ToArray()));
        return metadata.ToJsonString();
    }

    public static IReadOnlyList<ChatInlineChip> Read(ChatMessage message)
    {
        if (message.Role != MessageRole.User || string.IsNullOrWhiteSpace(message.MetadataJson)) return [];
        try
        {
            if (!message.Metadata.TryGetValue(Field, out var raw) || raw.ValueKind != JsonValueKind.Object ||
                raw.Deserialize<Envelope>() is not { Version: 1 } stored || !Valid(stored.Items, message.Content) ||
                stored.TextHash != TextHash(message.Content)) return [];
            return Array.AsReadOnly(stored.Items);
        }
        catch (JsonException) { return []; }
    }
}
