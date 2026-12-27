namespace HavenOS.Apps.Browse;

/// <summary>Maps the shared surface's DOM key names to W3C WebDriver key values
/// used by Firefox WebDriver BiDi input.performActions. Printable symbols keep
/// the platform-provided shifted character; special keys use the standard
/// private-use WebDriver codes.</summary>
internal static class GeckoKeyMap
{
    internal static string ToWebDriverKey(ChromiumKeyArgs args)
    {
        switch (args.Key)
        {
            case "Enter": return "\uE007";
            case "Backspace": return "\uE003";
            case "Tab": return "\uE004";
            case "Escape": return "\uE00C";
            case " ": return " ";
            case "PageUp": return "\uE00E";
            case "PageDown": return "\uE00F";
            case "End": return "\uE010";
            case "Home": return "\uE011";
            case "ArrowLeft": return "\uE012";
            case "ArrowUp": return "\uE013";
            case "ArrowRight": return "\uE014";
            case "ArrowDown": return "\uE015";
            case "Insert": return "\uE016";
            case "Delete": return "\uE017";
            case "Shift": return "\uE008";
            case "Control": return "\uE009";
            case "Alt": return "\uE00A";
            case "Meta": return "\uE03D";
            case "F1": return "\uE031"; case "F2": return "\uE032"; case "F3": return "\uE033";
            case "F4": return "\uE034"; case "F5": return "\uE035"; case "F6": return "\uE036";
            case "F7": return "\uE037"; case "F8": return "\uE038"; case "F9": return "\uE039";
            case "F10": return "\uE03A"; case "F11": return "\uE03B"; case "F12": return "\uE03C";
        }
        if (args.Text is { Length: 1 } text) return text;
        if (args.Key.Length == 1) return args.Key;
        return args.Key;
    }
}
