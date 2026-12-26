using Avalonia.Controls;
using Avalonia.Input;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    internal Func<BrowseAppContentRequest, string, CancellationToken, Task<string?>>? SubmitQuestion { get; init; }
    private enum ExploreMode { Web, Ask, Content }
    private ExploreMode _exploreMode;
    private readonly TextBlock _greeting = new();
    private static readonly string[] WelcomeMessages = [string.Empty, "What should we work on?", "Ready when you are.", "What’s on your mind?"];
    private static int _lastWelcome = -1;
    private int _welcome = -1;

    private static int ChooseWelcome()
    {
        // Home views are created on the UI thread. Revisit the greeting only
        // for a new tab, never on resize, focus or the clock's minute tick.
        var next = Random.Shared.Next(WelcomeMessages.Length - (_lastWelcome < 0 ? 0 : 1));
        if (_lastWelcome >= 0 && next >= _lastWelcome) next++;
        return _lastWelcome = next;
    }

    private static string TimeGreeting(int hour) =>
        hour switch { < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening" };

    private void SelectSearchMode(ExploreMode mode, bool focus = true)
    {
        _exploreMode = mode;
        var (placeholder, label, icon) = mode switch
        {
            ExploreMode.Web => ("Search the web or enter an address", "Search the web", "icon:globe"),
            ExploreMode.Ask => ("Ask a question or describe a task", "Send to a new Spaces chat", "icon:sparkles"),
            _ => ("Find files, projects and conversations", "Search your content", "icon:search")
        };
        _railBindings.SetExplore("Web", mode == ExploreMode.Web);
        _railBindings.SetExplore("Ask", mode == ExploreMode.Ask);
        _railBindings.SetExplore("Content", mode == ExploreMode.Content);
        _railBindings.SetExplore("Prompt", placeholder);
        _railBindings.SetExplore("SubmitLabel", label);
        _railBindings.SetExplore("Icon", icon);
        _railBindings.SetExplore("Prompts", Suggestions);
        Set(_newTabAiUnavailable, "IsVisible", mode == ExploreMode.Ask && !_aiAvailable);
        RefreshNewTabSearchActions();
        if (focus) FocusAfterSelection(() => _search.Focus(NavigationMethod.Tab));
    }

    // Authored prompt starters contain no personal data and only fill the draft.
    private static readonly Dictionary<string, object?>[] Suggestions =
    [
        new() { ["Key"] = "outline", ["Label"] = "Plan a presentation", ["Text"] = "Help me plan a presentation about " },
        new() { ["Key"] = "compare", ["Label"] = "Compare options", ["Text"] = "Compare the advantages and drawbacks of " },
        new() { ["Key"] = "explain", ["Label"] = "Explain a topic", ["Text"] = "Explain this topic step by step: " }
    ];

    private void ApplySuggestion(object? parameter)
    {
        if (_exploreMode != ExploreMode.Ask || !string.IsNullOrWhiteSpace(_search.Text) ||
            parameter is not string id || Suggestions.FirstOrDefault(row => Equals(row["Key"], id))?["Text"] is not string draft) return;
        _search.Text = draft;
        _search.CaretIndex = draft.Length;
        _search.Focus(NavigationMethod.Tab);
    }

    private async Task SubmitExploreAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var text = _search.Text?.Trim();
        if (_section != "newtab" || _preparingAiDraft || string.IsNullOrEmpty(text)) return;
        Set(_status, "Text", string.Empty);
        switch (_exploreMode)
        {
            case ExploreMode.Web:
                SubmitSearch(original, token);
                break;
            case ExploreMode.Ask:
                if (!_aiAvailable) return;
                if (text.Length > 8192) { Set(_status, "Text", "Shorten your question to 8,192 characters or fewer."); return; }
                await AskAiAsync(original, token);
                break;
            case ExploreMode.Content:
                if (text.Length > 256 || text.Any(char.IsControl))
                {
                    Set(_status, "Text", "Enter a single line of up to 256 characters.");
                    return;
                }
                Queue(BrowseOmniboxSearchRoute.Create(text, filesOnly: false), original);
                break;
        }
    }
}
