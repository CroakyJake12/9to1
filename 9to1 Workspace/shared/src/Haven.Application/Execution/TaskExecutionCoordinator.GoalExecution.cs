using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Goal execution semantics for canonical tasks. A Goal turn is durable progress toward an
/// objective; it is not completion merely because a model stopped or a bounded scheduler slice ended.
/// </summary>
internal sealed partial class TaskRunInvocationCustody
{
    /// <summary>Prevents a Goal turn from being reported as the task's verified completion.</summary>
    internal bool PreventCanonicalCompletion;
    internal string? ObjectiveEvidence;
    internal GoalBlockerReview? IndependentBlocker;
}

/// <summary>Recognizes an explicit leading Goal marker on canonical Tasks input.</summary>
public static class GoalExecutionSemantics
{
    public static bool IsGoalPrompt(string? prompt) => GoalPromptParser.IsGoalPrompt(prompt);

    public static string StripGoalMarker(string? prompt) => GoalPromptParser.StripGoalMarker(prompt);
}

public static class GoalPromptParser
{
    public static bool IsGoalPrompt(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        var trimmed = prompt.TrimStart();
        if (trimmed.StartsWith("@goal", StringComparison.OrdinalIgnoreCase))
            return trimmed.Length == 5 || char.IsWhiteSpace(trimmed[5]);
        if (trimmed.StartsWith("/goal", StringComparison.OrdinalIgnoreCase))
            return trimmed.Length == 5 || char.IsWhiteSpace(trimmed[5]);
        return false;
    }

    public static string StripGoalMarker(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return prompt ?? string.Empty;
        var trimmed = prompt.TrimStart();
        foreach (var marker in new[] { "@goal", "/goal" })
        {
            if (trimmed.StartsWith(marker, StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == marker.Length || char.IsWhiteSpace(trimmed[marker.Length])))
            {
                return trimmed[marker.Length..].TrimStart();
            }
        }
        return prompt.Trim();
    }
}

// Compatibility aliases for callers/tests that use a more specific name.
public static class GoalPrompt
{
    public static bool IsGoalPrompt(string? prompt) => GoalPromptParser.IsGoalPrompt(prompt);
    public static string StripGoalMarker(string? prompt) => GoalPromptParser.StripGoalMarker(prompt);
}

public static class GoalMarker
{
    public static bool IsGoalPrompt(string? prompt) => GoalPromptParser.IsGoalPrompt(prompt);
    public static string StripGoalMarker(string? prompt) => GoalPromptParser.StripGoalMarker(prompt);
}

public static class GoalExecution
{
    public static bool IsGoalPrompt(string? prompt) => GoalPromptParser.IsGoalPrompt(prompt);
    public static string StripGoalMarker(string? prompt) => GoalPromptParser.StripGoalMarker(prompt);
}
