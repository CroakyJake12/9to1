namespace Haven.UI;

/// <summary>Shared transcript layout. Derive the side from the canonical role,
/// never the editable assistant name or a translated speaker label.</summary>
public readonly record struct ConversationMessageLayout(bool IsUser)
{
    public string MessageAlignment => IsUser ? "Right" : "Left";
    public string ActionAlignment => IsUser ? "Right" : "Left";
    public double MaximumWidth => IsUser ? 675d : 820d;
    public string Padding => IsUser ? "14 10" : "0";
}
