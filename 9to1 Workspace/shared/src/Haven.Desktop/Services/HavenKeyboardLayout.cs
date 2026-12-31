using Avalonia.Input;

namespace Haven.Desktop.Services;

/// <summary>Profile preferences for the existing Haven and Browse commands.
/// A binding never carries command parameters, automation content or run authority.</summary>
internal sealed record HavenShortcut(string Command, string Gesture, bool Enabled);
internal sealed record HavenShortcutChoice(string Command, string Label, string Default = "");
internal sealed record HavenKeyboardLayout(HavenShortcut[] Bindings)
{
    internal const string SearchTabs = "9to1.Browse.ToggleTabSearch";
    internal const string Address = "FocusAddress";
    internal const string AutomationLibrary = "9to1.Browse.OpenWebAutomations";
    private const string AutomationPrefix = "automation.open.";
    internal static readonly HavenShortcutChoice[] Actions =
    [
        new("9to1.Browse.NewTab", "New tab", "Ctrl+T"),
        new("9to1.Browse.NewPrivateTab", "New private tab", "Ctrl+Shift+P"),
        new("9to1.Browse.CloseTab", "Close tab", "Ctrl+W"),
        new("9to1.Browse.ReopenClosedTab", "Reopen closed tab", "Ctrl+Shift+T"),
        new("9to1.Browse.NextTab", "Next tab", "Ctrl+Tab"),
        new("9to1.Browse.PreviousTab", "Previous tab", "Ctrl+Shift+Tab"),
        new(SearchTabs, "Search open tabs", "Ctrl+Shift+A"),
        new(Address, "Focus address bar", "Ctrl+L"),
        new("9to1.Browse.Back", "Go back", "Alt+Left"),
        new("9to1.Browse.Forward", "Go forward", "Alt+Right"),
        new("9to1.Browse.Reload", "Reload", "Ctrl+R"),
        new("9to1.Browse.HardReload", "Reload without cache", "Ctrl+Shift+R"),
        new("9to1.Browse.ToggleSplitView", "Toggle split view"),
        new("9to1.Browse.SearchAsk", "Ask in the address bar"),
        new("9to1.Browse.AskReferences", "Attach context to Ask"),
        new("9to1.Browse.Home", "Go home"),
        new("9to1.Browse.OpenAllSettings", "Open settings"),
        new("9to1.Browse.OpenHistoryPage", "Open history"),
        new("9to1.Browse.OpenBookmarksPage", "Open bookmarks"),
        new("9to1.Browse.OpenDownloadsPage", "Open downloads"),
        new("9to1.Haven.OpenModel", "Choose model"),
        new("9to1.Haven.OpenNotifications", "Show notifications"),
        new(AutomationLibrary, "Open automations")
    ];

    internal static string AutomationKey(Guid id) => AutomationPrefix + id.ToString("N");
    internal static bool TryAutomation(string key, out Guid id)
    {
        id = default;
        return key.StartsWith(AutomationPrefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(key.AsSpan(AutomationPrefix.Length), "N", out id) && id != Guid.Empty &&
            key == AutomationKey(id);
    }

    internal static HavenKeyboardLayout Default(string search)
    {
        var layout = new HavenKeyboardLayout(Actions.Where(item => item.Default.Length > 0)
            .Select(item => new HavenShortcut(item.Command, item.Default, true)).ToArray());
        // Carry forward a safe customised tab-search gesture from KeybindingService.
        if (string.IsNullOrWhiteSpace(search)) return layout.With(new(SearchTabs, "Ctrl+Shift+A", false));
        if (!TryGesture(search, out var parsed)) return layout;
        // A pre-existing tab-search shortcut has priority over newer defaults.
        if (parsed == "Ctrl+Shift+R")
            layout = layout.With(new("9to1.Browse.HardReload", parsed, false));
        var legacy = layout.With(new(SearchTabs, parsed, true));
        return legacy.IsValid() ? legacy : layout;
    }

    internal HavenKeyboardLayout With(HavenShortcut change)
    {
        var retained = Bindings.Where(item => item.Command != change.Command);
        return new((change.Gesture.Length == 0 ? retained : retained.Append(change)).ToArray());
    }

    internal bool IsValid()
    {
        if (Bindings == null || Bindings.Length > 512) return false;
        var commands = new HashSet<string>(StringComparer.Ordinal);
        var gestures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Bindings)
        {
            if (entry?.Command == null || !commands.Add(entry.Command) ||
                (!Actions.Any(action => action.Command == entry.Command) && !TryAutomation(entry.Command, out _)) ||
                !TryGesture(entry.Gesture, out var parsed) || parsed != entry.Gesture ||
                (entry.Enabled && !gestures.Add(parsed))) return false;
        }
        return true;
    }

    // Keep platform shortcuts, typing, editing, navigation and inspection intact.
    // Reject malformed input before KeyGesture.Parse can interpret a partial chord.
    internal static bool TryGesture(string? input, out string normalized)
    {
        normalized = "";
        if (input is not { Length: > 0 and <= 40 }) return false;
        var words = input.Split('+', StringSplitOptions.TrimEntries);
        if (words.Length is < 2 or > 3) return false;
        var key = words[^1].ToUpperInvariant();
        var modifiers = KeyModifiers.None;
        foreach (var word in words[..^1])
        {
            var flag = word.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => KeyModifiers.Control,
                "ALT" => KeyModifiers.Alt,
                "SHIFT" => KeyModifiers.Shift,
                _ => KeyModifiers.None
            };
            if (flag == KeyModifiers.None || modifiers.HasFlag(flag)) return false;
            modifiers |= flag;
        }
        if (modifiers == KeyModifiers.Alt && key is "LEFT" or "RIGHT")
            normalized = key == "LEFT" ? "Alt+Left" : "Alt+Right";
        else
        {
            if (modifiers != KeyModifiers.Control && modifiers != (KeyModifiers.Control | KeyModifiers.Shift) ||
                key != "TAB" && (key.Length != 1 || !char.IsAsciiLetterUpper(key[0]))) return false;
            if (key is "A" or "B" or "C" or "F" or "I" or "K" or "N" or "O" or "P" or "Q" or "S" or "U" or "V" or "X" or "Y" or "Z")
            {
                if (modifiers == KeyModifiers.Control || key is "C" or "F" or "S" or "V" or "Z") return false;
            }
            normalized = (modifiers == KeyModifiers.Control ? "Ctrl+" : "Ctrl+Shift+") + (key == "TAB" ? "Tab" : key);
        }
        return true;
    }
}
