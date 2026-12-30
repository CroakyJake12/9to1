using System.Text;
using System.Text.Json;

namespace Haven.Infrastructure;

/// <summary>State is local to one response. Never publish private fields, or a
/// fragment of a private-channel tag split across two provider deltas.</summary>
public sealed class PublicAssistantChannel
{
    private readonly StringBuilder _tag = new();
    private int _hidden;
    private bool _public = true;
    private bool _suppressChannel;
    private static readonly string[] Open = ["<think>", "<thinking>", "<analysis>", "<reasoning>", "<reason>", "<thought>", "<|begin_of_thought|>"];
    private static readonly string[] Close = ["</think>", "</thinking>", "</analysis>", "</reasoning>", "</reason>", "</thought>", "<|end_of_thought|>"];
    private static readonly string[] Private = ["<|channel|>analysis<|message|>", "<|channel|>reasoning<|message|>", "<|channel|>commentary<|message|>"];
    private static readonly string[] Visible = ["<|channel|>final<|message|>", "<|end|>"];
    private static readonly string[] Tags = [.. Open, .. Close, .. Private, .. Visible];

    public static string Filter(string? content) => new PublicAssistantChannel().Append(content);

    public string Append(string? content)
    {
        if (string.IsNullOrEmpty(content) || content.Contains('\0')) return string.Empty;
        if (_tag.Length == 0 && _hidden == 0 && !_suppressChannel && !content.Contains('<')) return content;
        var result = new StringBuilder();
        foreach (var c in content)
        {
            if (_tag.Length == 0 && c != '<')
            {
                if (_hidden == 0 && !_suppressChannel) result.Append(c);
                continue;
            }
            if (c == '<' && _tag.Length > 0 && !_tag.ToString().StartsWith("<|channel|>", StringComparison.OrdinalIgnoreCase))
            {
                if (_hidden == 0 && !_suppressChannel) result.Append(_tag);
                _tag.Clear();
            }
            var tag = _tag.Append(c).ToString();
            if (Open.Contains(tag, StringComparer.OrdinalIgnoreCase)) _hidden++;
            else if (Close.Contains(tag, StringComparer.OrdinalIgnoreCase)) _hidden = Math.Max(0, _hidden - 1);
            else if (Private.Contains(tag, StringComparer.OrdinalIgnoreCase)) _suppressChannel = true;
            else if (Visible.Contains(tag, StringComparer.OrdinalIgnoreCase)) _suppressChannel = false;
            else if (Tags.Any(key => key.StartsWith(tag, StringComparison.OrdinalIgnoreCase))) continue;
            else if (_hidden == 0 && !_suppressChannel) result.Append(_tag);
            _tag.Clear();
        }
        return result.ToString();
    }

    public bool AllowsToolFrame(JsonElement root)
    {
        if (!_public || _suppressChannel || _hidden != 0 || _tag.Length != 0 ||
            root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1) return false;
        var choice = choices[0];
        return ProviderHttp.IsPublicTextChannel(root, "assistant") &&
            ProviderHttp.IsPublicTextChannel(choice, "assistant") && choice.TryGetProperty("delta", out var delta) &&
            ProviderHttp.IsPublicTextChannel(delta, "assistant");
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
        return _public && delta.TryGetProperty("content", out var value) && value.ValueKind == JsonValueKind.String
            ? Append(value.GetString()) : string.Empty;
    }

    internal static string ReadMessage(JsonElement root)
    {
        var choice = root.GetProperty("choices")[0];
        var message = choice.GetProperty("message");
        return ProviderHttp.IsPublicTextChannel(root, "assistant") && ProviderHttp.IsPublicTextChannel(choice, "assistant") &&
            ProviderHttp.IsPublicTextChannel(message, "assistant") && message.TryGetProperty("content", out var text) &&
            text.ValueKind == JsonValueKind.String ? Filter(text.GetString()) : string.Empty;
    }
}
