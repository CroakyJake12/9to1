using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// System-dictionary spelling checker (Specification V8 s8.B.b.iii.11). Loads the
/// first available hunspell dictionary from the system dictionary directory
/// (word lists; affix flags are ignored, with simple suffix stemming so common
/// inflections are not false-flagged) plus a per-user dictionary file that
/// "Add to dictionary" appends to. When no dictionary exists the checker
/// reports unavailable rather than guessing.
/// </summary>
public sealed class HunspellSpellChecker : IWriteSpellChecker
{
    private readonly HashSet<string> _words = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<char, List<string>> _byInitial = new();
    private readonly HashSet<string> _userWords = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _userDictionaryPath;
    private readonly object _gate = new();

    public HunspellSpellChecker(string? userDictionaryPath = null, string? dictionaryDirectory = null)
    {
        _userDictionaryPath = userDictionaryPath;
        var directory = dictionaryDirectory
            ?? (OperatingSystem.IsLinux() ? "/usr/share/hunspell" : null);
        if (directory is not null && Directory.Exists(directory))
        {
            foreach (var candidate in new[] { "en_US.dic", "en_GB.dic" })
            {
                var path = Path.Combine(directory, candidate);
                if (!File.Exists(path)) continue;
                LoadDictionary(path);
                break;
            }
            if (_words.Count == 0)
            {
                var first = Directory.EnumerateFiles(directory, "*.dic").OrderBy(path => path, StringComparer.Ordinal).FirstOrDefault();
                if (first is not null) LoadDictionary(first);
            }
        }
        if (_userDictionaryPath is { } userPath && File.Exists(userPath))
        {
            foreach (var line in File.ReadLines(userPath))
            {
                var word = line.Trim();
                if (word.Length > 0) _userWords.Add(word);
            }
        }
        foreach (var word in _words)
        {
            if (word.Length == 0) continue;
            var key = char.ToLowerInvariant(word[0]);
            if (!_byInitial.TryGetValue(key, out var bucket))
            {
                bucket = [];
                _byInitial[key] = bucket;
            }
            bucket.Add(word);
        }
    }

    public bool IsAvailable => _words.Count > 0;

    public bool IsCorrect(string word)
    {
        if (!IsAvailable) return true; // Unavailable must never flag every word.
        var candidate = word?.Trim().Trim('\'') ?? string.Empty;
        if (candidate.Length < 2) return true;
        lock (_gate) if (_userWords.Contains(candidate)) return true;
        if (_words.Contains(candidate)) return true;
        // Possessives and simple inflections: strip and re-check.
        if (candidate.EndsWith("'s", StringComparison.OrdinalIgnoreCase)
            && _words.Contains(candidate[..^2])) return true;
        foreach (var suffix in new[] { "ingly", "edly", "ingly", "ing", "edly", "ed", "ly", "ies", "es", "est", "er", "s", "d" })
        {
            if (candidate.Length <= suffix.Length + 1) continue;
            if (!candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            var stem = candidate[..^suffix.Length];
            if (_words.Contains(stem) || _words.Contains(stem + "e") || _words.Contains(stem + "y")) return true;
            if (suffix == "ies" && _words.Contains(stem + "y")) return true;
        }
        return false;
    }

    public IReadOnlyList<string> Suggest(string word, int maxResults = 3)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(word) || maxResults <= 0) return [];
        var target = word.Trim();
        var bucketKey = char.ToLowerInvariant(target[0]);
        var scored = new List<(int Distance, string Word)>();
        // An adjacent key transposition (e.g. "teh") should come ahead of
        // unrelated single substitutions from the same dictionary bucket.
        if (target.Length <= 64)
        {
            var letters = target.ToCharArray();
            for (var i = 1; i < letters.Length; i++)
            {
                (letters[i - 1], letters[i]) = (letters[i], letters[i - 1]);
                var correction = new string(letters);
                if (_words.Contains(correction)) scored.Add((0, correction));
                (letters[i - 1], letters[i]) = (letters[i], letters[i - 1]);
            }
        }
        if (_byInitial.TryGetValue(bucketKey, out var bucket))
        {
            foreach (var candidate in bucket)
            {
                if (Math.Abs(candidate.Length - target.Length) > 2) continue;
                var distance = EditDistance(target, candidate, 2);
                if (distance <= 2) scored.Add((distance, candidate));
            }
        }
        string[] personal;
        lock (_gate) personal = _userWords.ToArray();
        foreach (var userWord in personal)
        {
            if (Math.Abs(userWord.Length - target.Length) <= 2 && EditDistance(target, userWord, 2) <= 2)
                scored.Add((EditDistance(target, userWord, 2), userWord));
        }
        return scored
            .OrderBy(value => value.Distance)
            .ThenBy(value => value.Word, StringComparer.OrdinalIgnoreCase)
            .Select(value => value.Word)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToArray();
    }

    public bool AddToUserDictionary(string word)
    {
        var candidate = word?.Trim() ?? string.Empty;
        if (candidate.Length == 0) return false;
        lock (_gate)
        {
            if (_userWords.Contains(candidate) || candidate.Any(char.IsControl)) return false;
            if (_userDictionaryPath is { } path)
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.AppendAllText(path, candidate + Environment.NewLine);
            }
            return _userWords.Add(candidate);
        }
    }

    private void LoadDictionary(string path)
    {
        var lines = File.ReadLines(path);
        var first = true;
        foreach (var line in lines)
        {
            if (first) { first = false; continue; } // Header: word count.
            var word = line.Trim();
            if (word.Length == 0) continue;
            var slash = word.IndexOf('/');
            if (slash >= 0) word = word[..slash];
            if (word.Length > 0 && word.All(character => char.IsLetter(character) || character == '\''))
                _words.Add(word);
        }
    }

    private static int EditDistance(string left, string right, int maxDistance)
    {
        var a = left.ToLowerInvariant();
        var b = right.ToLowerInvariant();
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var best = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                best = Math.Min(best, current[j]);
            }
            if (best > maxDistance) return maxDistance + 1;
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
