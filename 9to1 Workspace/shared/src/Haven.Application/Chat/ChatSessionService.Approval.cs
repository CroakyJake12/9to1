namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private ConversationApprovalPolicyService? _conversationApprovalPolicies;
    public ConversationApprovalPolicyService? ConversationApprovalPolicies => _conversationApprovalPolicies;

    /// <summary>Bind the same scoped writer used by native Chat to the actual tool loop.
    /// Compatibility constructors remain unchanged; the production composition root always binds it.</summary>
    public void BindConversationApprovalPolicies(ConversationApprovalPolicyService policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var prior = Interlocked.CompareExchange(ref _conversationApprovalPolicies, policies, null);
        if (prior is not null && !ReferenceEquals(prior, policies))
            throw new InvalidOperationException("The original chat approval owner is already bound.");
    }
}
