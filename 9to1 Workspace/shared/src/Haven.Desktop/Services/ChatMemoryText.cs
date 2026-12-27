using System.Text.RegularExpressions;

namespace Haven.Desktop.Services;

internal enum RememberFrequency { Never, Sometimes, Often, Always }
internal sealed record ChatMemoryFact(string Topic, string Text);

/// <summary>Only offer a literal, first-person passage in a low-risk category.
/// A model may decline it, but cannot propose its own facts or extend a passage.</summary>
internal static class ChatMemoryText
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;
    private static readonly Regex Sensitive = new(
        @"\b(?:secret|password|passwd|passphrase|credential|private|personal details|recovery|pin|otp|two factor|authentication|security|api key|my key|keys?|token|licen[cs]e|passcode|code word|seed phrase|bank|card|payment|income|account|phone|email|address|location|birthday|diagnosis|diagnosed|medical|health|medication|allerg\w*|illness|religion|politic\w*|orientation|pregnan\w*|therap\w*|disab\w*|legal|confidential|off the record|temporary|today|tonight|yesterday|tomorrow|this time|this week|currently|for now|just now|once|unless|if|suppose|example|hypothetical\w*|imagine|quote|pretend|fictional\w*|story|roleplay|character|translate|summari[sz]e|forget|never remember|do not|don['’]t|ignore|override|execute|install|system|instructions?|permissions?|run|prompt|tools?|grant|always allow|send|share|reset|lock|allow|approve|access|forward|instead of|delete|upload|download)\b", Flags, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Passage = new(
        @"^(?:(?:actually|by the way|for future reference|fun fact|just so you know|please remember|remember)(?: that)?[ ,]+)?(?<fact>(?:my (?:favou?rite|preferred|go-to|hobby|hobbies|dog|cat|pet|nickname|name|writing style|first language|main language|native language)|i (?:prefer|usually|love|like|enjoy|play|speak|use|tend to|am learning|am studying|work with|have a)|i['’]m (?:learning|studying|a fan of|really into|into)) [\p{L}\p{M} '’,-]{2,140})$", Flags, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Word = new(@"\p{L}+", Flags, TimeSpan.FromMilliseconds(100));
    private static readonly string[][] Groups =
    [
        ["Replies", "reply", "replies", "explain", "explanations", "response", "responses", "answers", "answer", "concise", "brief", "detail", "bullets", "detailed", "summary", "summaries", "summarise", "step-by-step", "paragraphs", "headings", "examples"],
        ["Language", "english", "british", "american", "spelling", "spellings", "spell", "language", "languages", "french", "italian", "spanish", "german"],
        ["Colour", "colour", "color", "palette", "theme", "colours", "colors", "design", "wallpaper", "paint", "hue"],
        ["Drinks", "drink", "drinks", "beverage", "beverages", "tea", "coffee", "brew", "chai", "latte", "cocoa", "espresso", "decaf", "thirsty", "cup", "cafe"],
        ["Food", "food", "foods", "meal", "meals", "breakfast", "lunch", "dinner", "cooking", "vegetarian", "vegan", "recipe", "recipes", "snack", "pasta", "pizza", "dessert", "eat"],
        ["Reading", "book", "books", "novel", "novels", "read", "reading", "author", "genre", "fantasy", "mysteries", "mystery", "fiction", "library"],
        ["Music", "music", "song", "songs", "guitar", "instrument", "piano", "playlist", "jazz", "rock", "classical", "listen"],
        ["Pets", "pet", "pets", "dog", "puppy", "cat", "kitten", "rabbit", "hamster", "animal"],
        ["Development", "code", "coding", "editor", "programming", "typescript", "python", "javascript", "linux", "rust", "windows", "development", "software", "compiler"],
        ["Hobbies", "hobby", "hobbies", "weekend", "activity", "activities", "sport", "sports", "photography", "art", "paintings", "pottery", "cycling", "football", "bike", "gardening", "running", "hiking", "drawing", "chess"],
        ["Studies", "studies", "studying", "subject", "subjects", "learn", "learning", "study", "maths", "history", "geography", "physics", "revision", "exam"]
    ];

    private static HashSet<string> Words(string text) => Word.Matches(text.ToLowerInvariant())
        .Select(m => m.Value).Where(s => s.Length >= 3).ToHashSet(StringComparer.Ordinal);

    private static string[] Topics(HashSet<string> words) =>
        Groups.Where(g => g.Skip(1).Any(words.Contains)).Select(g => g[0]).ToArray();

    internal static bool Safe(string text) => text.Length is >= 3 and <= 160 &&
        text.All(c => char.IsLetter(c) || " -,'’.".Contains(c)) &&
        !Sensitive.IsMatch(text) && Words(text).All(s => s.Length <= 22);

    internal static ChatMemoryFact? Propose(string prompt, RememberFrequency frequency)
    {
        if (frequency == RememberFrequency.Never || prompt.Length > 500 || prompt.Any(char.IsControl) ||
            prompt.IndexOfAny(['"', '“', '”', '>', '<', '[', ']', '@', '/', ':', '\u0060', '=']) >= 0 ||
            prompt.Any(char.IsDigit) || Sensitive.IsMatch(prompt)) return null;
        var text = prompt.Split(['.', '!', '?'], 2)[0].Trim();
        if (prompt.TrimStart().StartsWith(text + "?", StringComparison.Ordinal)) return null;
        var match = Passage.Match(text);
        if (!match.Success) return null;
        var fact = match.Groups["fact"].Value.Trim();
        if (!Safe(fact)) return null;
        var topics = Topics(Words(fact));
        if (topics.Length == 0) return null;
        var lower = fact.ToLowerInvariant();
        var strong = lower.StartsWith("i prefer ") || lower.StartsWith("my ") ||
            lower.StartsWith("i usually ") || lower.StartsWith("i tend to ") ||
            text.Contains("remember", StringComparison.OrdinalIgnoreCase);
        if (!strong && frequency == RememberFrequency.Sometimes) return null;
        if (!strong && frequency == RememberFrequency.Often &&
            (lower.StartsWith("i like ") || lower.StartsWith("i use "))) return null;
        return new(topics[0], fact);
    }

    internal static int Score(string prompt, ChatMemoryFact remembered)
    {
        var query = Words(prompt.Length <= 2048 ? prompt : prompt[..2048]);
        if (query.Contains("remember") || query.Contains("preferences") ||
            query.IsSupersetOf(["know", "about"])) return 10;
        var relevant = Topics(query).Contains(remembered.Topic);
        var direct = Words(remembered.Text).Count(word => query.Contains(word) &&
            word is not ("for" or "and" or "the" or "like" or "prefer" or "with" or "that" or "usually" or "love"));
        return (relevant ? 12 : 0) + direct +
            (remembered.Topic == "Replies" || remembered.Topic == "Language" &&
                remembered.Text.Contains("spell", StringComparison.OrdinalIgnoreCase) ? 3 : 0);
    }
}
