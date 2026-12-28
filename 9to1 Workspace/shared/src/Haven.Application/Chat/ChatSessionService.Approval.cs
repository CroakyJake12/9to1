namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private ConversationApprovalPolicyService? _conversationApprovalPolicies;
    private BoardsToolRuntime? _boardsTools;

    public void BindBoardsToolRuntime(BoardsToolRuntime boardsTools)
    {
        ArgumentNullException.ThrowIfNull(boardsTools);
        var prior = Interlocked.CompareExchange(ref _boardsTools, boardsTools, null);
        if (prior is not null && !ReferenceEquals(prior, boardsTools))
            throw new InvalidOperationException("The original Boards tool runtime is already bound.");
    }
    public ConversationApprovalPolicyService? ConversationApprovalPolicies => _conversationApprovalPolicies;
    /// <summary>The same remediation owner used by the tool loop, exposed for inline Chat permission cards.</summary>
    public RemediationCoordinator? Remediations => remediations;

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
