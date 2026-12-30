namespace NineToOne.V10.Contracts;

/// <summary>Shared wire values and presentation copy for Guardian and Chat.
/// No entry grants a permission or decides whether a tool may run.</summary>
public sealed record ApprovalLevelDescriptor(int Code, string Key, string Label, string Description)
{
    public const int BlockAllActions = 0, AlwaysAsk = 1, AllowBasicCommands = 2,
        AutoReview = 3, TrustedAccess = 4, AllowAllActions = 5;

    public static IReadOnlyList<ApprovalLevelDescriptor> Levels { get; } = Array.AsReadOnly<ApprovalLevelDescriptor>(
    [
        new(BlockAllActions, "block-all-actions", "Block All Actions", "The model cannot take any actions."),
        new(AlwaysAsk, "always-ask", "Always Ask", "Ask before each action unless you saved an exact approval."),
        new(AllowBasicCommands, "allow-basic-commands", "Allow Basic Commands",
            "Allow reads and isolated work. Ask before changes and device commands."),
        new(AutoReview, "auto-review", "Auto-Review", "Check the risk of each action. Ask when it needs review."),
        new(TrustedAccess, "trusted-access", "Trusted Access", "Allow permitted actions. Ask before potentially destructive operations."),
        new(AllowAllActions, "allow-all-actions", "Allow All Actions", "Skip optional prompts. Source and device restrictions still apply.")
    ]);
}
