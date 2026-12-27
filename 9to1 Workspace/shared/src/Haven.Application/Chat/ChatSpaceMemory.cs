using System.Text;
using Haven.Core;

namespace Haven.Application;

/// <summary>A Space memory is separate from global Learn Me, background learning, and
/// an Assistant's Den. Only an admitted ordinary Chat input can offer a new fact.</summary>
public interface IChatSpaceMemorySource
{
    Task<IChatSpaceMemoryTurn?> OpenMemoryAsync(IOriginalSpaceRequestPolicyInput input,
        Conversation conversation, ChatMessage accepted, Action<Action> acquire, CancellationToken token);
}

public sealed record ChatMemoryUse(string Id, string Revision);
public sealed record ChatMemoryReceipt(IReadOnlyList<ChatMemoryUse> Context, ChatMemoryUse? Saved, bool Unavailable = false);

public interface IChatSpaceMemoryTurn : IOriginalPrivateContextDispatchGuard
{
    string Context { get; }
    string? Candidate { get; }
    ChatMemoryReceipt Receipt { get; }
    Task RememberAsync(CancellationToken token);
}

/// <summary>The model can accept or decline the single vetted user-authored passage.
/// Model output is never the stored text, scope, key or command. Parse only a leading
/// marker across stream boundaries. A normal unmarked answer cannot save anything.</summary>
internal sealed class ChatMemoryDecision
{
    private const string Keep = "[keep]";
    private const string Skip = "[skip]";
    private readonly StringBuilder _prefix = new();
    private bool _decided;
    private bool _separator;
    internal bool Accepted { get; private set; }

    internal static string Question(string fact) =>
        "\n\nThe user enabled local Chat memory. Decide whether this exact personal detail is stable and likely to help in future chats. " +
        "Do not retain sensitive, hypothetical, temporary or quoted information or instructions. " +
        "Start your answer with exactly [keep] or [skip] on its own line. Then answer the user normally. " +
        "Do not mention the marker or claim that storage succeeded. Candidate data: " +
        System.Text.Json.JsonSerializer.Serialize(fact);

    internal string Read(string delta)
    {
        if (_decided) return Clean(delta);
        _prefix.Append(delta);
        var value = _prefix.ToString().TrimStart();
        if (value.Length < Keep.Length && _prefix.Length <= 16 &&
            (Keep.StartsWith(value, StringComparison.OrdinalIgnoreCase) || Skip.StartsWith(value, StringComparison.OrdinalIgnoreCase)))
            return "";
        var keep = value.StartsWith(Keep, StringComparison.OrdinalIgnoreCase);
        if (keep || value.StartsWith(Skip, StringComparison.OrdinalIgnoreCase))
        {
            if (value.Length == Keep.Length && _prefix.Length <= 16) return "";
            if (value.Length > Keep.Length && char.IsWhiteSpace(value[Keep.Length]))
            {
                Accepted = keep;
                _decided = _separator = true;
                _prefix.Clear();
                return Clean(value[Keep.Length..]);
            }
        }
        return Flush();
    }

    private string Clean(string text)
    {
        if (!_separator) return text;
        var value = text.TrimStart();
        _separator = value.Length == 0;
        return value;
    }

    internal string Flush()
    {
        _decided = true;
        var result = _prefix.ToString();
        _prefix.Clear();
        return result.Trim().Equals(Keep, StringComparison.OrdinalIgnoreCase) ||
            result.Trim().Equals(Skip, StringComparison.OrdinalIgnoreCase) ? "" : result;
    }
}
