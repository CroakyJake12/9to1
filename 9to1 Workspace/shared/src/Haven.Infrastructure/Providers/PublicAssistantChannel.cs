using System.Text;
using System.Text.Json;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>State is local to one response. Never publish private fields, or a
/// fragment of a private-channel tag split across two provider deltas.</summary>
public sealed class PublicAssistantChannel
{
    private readonly StringBuilder _tag = new();
    private readonly Stack<int> _hidden = new();
    private bool _public = true;
    private bool _suppressChannel;
    private int _attribute = -1;
    private bool _closing;
    private char _quote;

    private static readonly string[] Open =
    [
        "<think>", "<thinking>", "<analysis>", "<reasoning>", "<reason>", "<thought>", "<reasoning_content>",
        "<|begin_of_thought|>"
    ];
    private static readonly string[] Close =
    [
        "</think>", "</thinking>", "</analysis>", "</reasoning>", "</reason>", "</thought>", "</reasoning_content>",
        "<|end_of_thought|>"
    ];
    private const string Channel = "<|channel|>";
    private const string Final = "<|channel|>final<|message|>";
    private const string End = "<|end|>";
    private static readonly string[] Tags = [.. Open, .. Close, Channel, Final, End, "<|return|>", "<|start|>assistant"];

    private bool Visible => _public && !_suppressChannel && _hidden.Count == 0 && _attribute < 0;
    private bool PublicBoundary => Visible && _tag.Length == 0;

    public void DemandToolBoundary()
    {
        if (!PublicBoundary) throw new InvalidDataException("The model did not end its private channel before requesting an action.");
    }

    public static string Filter(string? content) => Filter(content, false);

    public static string Filter(string? content, bool requirePublicBoundary) =>
        Filter(content, requirePublicBoundary, null, false);

    // A provider can close a response without completing a public answer.
    // Only an explicit normal text finish can advance a live follow-up.
    public void ObserveFinish(ChatGenerationRate? generation, bool normal) =>
        generation?.ObserveTextFinish(normal && PublicBoundary);

    internal static string Filter(string? content, bool requirePublicBoundary, ChatGenerationRate? generation, bool normal)
    {
        var channel = new PublicAssistantChannel();
        var answer = channel.Append(content);
        if (requirePublicBoundary) channel.DemandToolBoundary();
        else channel.ObserveFinish(generation, normal && !string.IsNullOrWhiteSpace(answer));
        return answer;
    }

    private void Boundary(int index, bool closing)
    {
        if (closing)
        {
            // A different or stray closer cannot expose the remainder of a block.
            if (_hidden.TryPeek(out var current) && current == index) _hidden.Pop();
            return;
        }
        if (_hidden.Count >= 32) throw new InvalidDataException("The model nested too many private channels.");
        _hidden.Push(index);
    }

    public string Append(string? content)
    {
        if (string.IsNullOrEmpty(content)) return string.Empty;
        if (content.Contains('\0')) throw new InvalidDataException("The model returned invalid response text.");
        if (_tag.Length == 0 && Visible && !content.Contains('<')) return content;
        var result = new StringBuilder();
        foreach (var c in content)
        {
            // A private tag can include whitespace or quoted attributes. Discard
            // attributes as they arrive rather than accumulating private data.
            if (_attribute >= 0)
            {
                if (_quote != '\0')
                {
                    if (c == _quote) _quote = '\0';
                }
                else if (c is '"' or '\'') _quote = c;
                else if (c == '>')
                {
                    Boundary(_attribute, _closing);
                    _attribute = -1;
                }
                continue;
            }
            if (_tag.Length == 0 && c != '<')
            {
                if (Visible) result.Append(c);
                continue;
            }
            if (c == '<' && _tag.Length > 0 && !_tag.ToString().StartsWith(Channel, StringComparison.OrdinalIgnoreCase))
            {
                if (Visible) result.Append(_tag);
                _tag.Clear();
            }
            if (_tag.Length > 0 && char.IsWhiteSpace(c))
            {
                var prefix = _tag.ToString() + ">";
                _closing = prefix.StartsWith("</", StringComparison.Ordinal);
                _attribute = Array.FindIndex(_closing ? Close : Open, value => value.Equals(prefix, StringComparison.OrdinalIgnoreCase));
                if (_attribute >= 0) { _tag.Clear(); continue; }
            }
            var tag = _tag.Append(c).ToString();
            if (tag.Equals(Channel, StringComparison.OrdinalIgnoreCase))
            {
                // Until we see the complete final header, an unknown channel or
                // a split header cannot release text or native tool frames.
                _suppressChannel = true;
                continue;
            }
            if (tag.Equals(Final, StringComparison.OrdinalIgnoreCase) || tag.Equals(End, StringComparison.OrdinalIgnoreCase))
                _suppressChannel = false;
            else if (tag.EndsWith('>') && Array.FindIndex(Open, value => value.Equals(tag, StringComparison.OrdinalIgnoreCase)) is var start && start >= 0)
                Boundary(start, false);
            else if (tag.EndsWith('>') && Array.FindIndex(Close, value => value.Equals(tag, StringComparison.OrdinalIgnoreCase)) is var end && end >= 0)
                Boundary(end, true);
            else if (tag.Equals("<|start|>assistant", StringComparison.OrdinalIgnoreCase) || tag.Equals("<|return|>", StringComparison.OrdinalIgnoreCase))
            {
                _tag.Clear();
                continue;
            }
            else if (Tags.Any(value => value.StartsWith(tag, StringComparison.OrdinalIgnoreCase))) continue;
            else if (Visible) result.Append(_tag);
            _tag.Clear();
        }
        return result.ToString();
    }

    public bool AllowsToolFrame(JsonElement root)
    {
        if (!PublicBoundary ||
            root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1) return false;
        var choice = choices[0];
        return ProviderHttp.IsPublicTextChannel(root, "assistant") &&
            ProviderHttp.IsPublicTextChannel(choice, "assistant") && choice.TryGetProperty("delta", out var delta) &&
            ProviderHttp.IsPublicTextChannel(delta, "assistant");
    }

    internal string ReadDelta(JsonElement root, ChatGenerationRate? generation)
    {
        var text = ReadDelta(root);
        if (generation is null || root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array) return text;
        if (choices.GetArrayLength() > 1) ObserveFinish(generation, false);
        if (choices.GetArrayLength() == 1 && choices[0].ValueKind == JsonValueKind.Object &&
            choices[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind != JsonValueKind.Null)
            ObserveFinish(generation, reason.ValueKind == JsonValueKind.String && reason.ValueEquals("stop"));
        return text;
    }

    public string ReadDelta(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1) return string.Empty;
        var choice = choices[0];
        if (!ProviderHttp.IsPublicTextChannel(root, "assistant") ||
            !ProviderHttp.IsPublicTextChannel(choice, "assistant") ||
            !choice.TryGetProperty("delta", out var delta) || !ProviderHttp.IsPublicTextChannel(delta, "assistant"))
        {
            _public = false;
            return string.Empty;
        }
        if (!_public) _public = root.TryGetProperty("channel", out _) || root.TryGetProperty("visibility", out _) ||
            choice.TryGetProperty("channel", out _) || choice.TryGetProperty("visibility", out _) ||
            delta.TryGetProperty("channel", out _) || delta.TryGetProperty("visibility", out _);
        return _public && delta.TryGetProperty("content", out var value)
            ? Append(PublicParts(value)) : string.Empty;
    }

    internal static string PublicParts(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Array => string.Concat(value.EnumerateArray()
            .Where(part => ProviderHttp.IsPublicTextChannel(part, "assistant", part: true, requireType: true) &&
                part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            .Select(part => part.GetProperty("text").GetString())),
        _ => string.Empty
    };

    internal static string ReadMessage(JsonElement root, bool requirePublicBoundary = false,
        ChatGenerationRate? generation = null)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
            throw new InvalidDataException("The provider did not return one message.");
        var choice = choices[0];
        var message = choice.GetProperty("message");
        return ProviderHttp.IsPublicTextChannel(root, "assistant") && ProviderHttp.IsPublicTextChannel(choice, "assistant") &&
            ProviderHttp.IsPublicTextChannel(message, "assistant") && message.TryGetProperty("content", out var text) &&
            text.ValueKind is JsonValueKind.String or JsonValueKind.Array
                ? Filter(PublicParts(text), requirePublicBoundary, generation,
                    choice.TryGetProperty("finish_reason", out var reason) &&
                    reason.ValueKind == JsonValueKind.String && reason.ValueEquals("stop"))
                : string.Empty;
    }
}
