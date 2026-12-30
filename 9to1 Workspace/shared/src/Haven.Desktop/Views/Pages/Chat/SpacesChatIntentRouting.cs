using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Route classification for the Spaces primary prompt entry. This is a policy helper only:
/// it does not start work, mutate persisted conversations or replace the canonical task runtime.
/// </summary>
public static class SpacesChatIntentRouting
{
    private static readonly string[] TaskLeadingVerbs =
    {
        "create", "build", "make", "plan", "organize", "organise", "schedule", "write",
        "generate", "implement", "fix", "refactor", "analyse", "analyze", "research",
        "compare", "summarise", "summarize", "draft", "prepare", "setup", "set", "automate",
        "run", "execute", "complete", "finish", "update", "delete", "move", "rename",
        "convert", "export", "import", "install", "configure", "debug", "test", "deploy",
        "optimize", "optimise", "improve", "arrange", "calculate", "compute",
        "solve", "translate", "extract", "merge", "split", "sort", "filter"
    };

    private static readonly string[] TaskPhrases =
    {
        "action plan", "step-by-step", "step by step", "workflow"
    };

    public static bool IsExplicitGoal(string? instruction)
    {
        if (string.IsNullOrWhiteSpace(instruction)) return false;
        var trimmed = instruction.TrimStart();
        return trimmed.StartsWith("@goal", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("/goal", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAutomaticTaskIntent(string? instruction, ChatActionMode actionMode = ChatActionMode.AllowBasicActions)
    {
        if (actionMode == ChatActionMode.JustChat) return false;
        if (string.IsNullOrWhiteSpace(instruction)) return false;
        var trimmed = instruction.Trim();
        if (trimmed.EndsWith("?")) return false;
        if (IsExplicitGoal(trimmed)) return true;

        var lower = trimmed.ToLowerInvariant();
        var firstToken = lower.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        firstToken = firstToken.TrimStart('@', '/', '-', '*');
        if (TaskLeadingVerbs.Contains(firstToken)) return true;

        // Allow obvious imperative phrases that do not start with a bare verb.
        if (lower.StartsWith("please ") || lower.StartsWith("can you ") || lower.StartsWith("could you ") ||
            lower.StartsWith("i need ") || lower.StartsWith("i want "))
        {
            var remainder = lower;
            foreach (var prefix in new[] { "please ", "can you ", "could you ", "i need you to ", "i need ", "i want you to ", "i want " })
                if (remainder.StartsWith(prefix)) { remainder = remainder[prefix.Length..]; break; }
            var next = remainder.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            next = next.TrimStart('@', '/', '-', '*');
            if (TaskLeadingVerbs.Contains(next)) return true;
        }

        foreach (var phrase in TaskPhrases)
            if (lower.Contains(phrase, StringComparison.Ordinal)) return true;

        return false;
    }

    public static bool ShouldRouteToCanonicalTask(string? instruction, ChatActionMode actionMode, bool alreadyTask)
    {
        if (alreadyTask) return false; // already a task conversation; do not create another.
        if (actionMode == ChatActionMode.JustChat) return false;
        return IsExplicitGoal(instruction) || IsAutomaticTaskIntent(instruction, actionMode);
    }
}
