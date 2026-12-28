using System.Text.RegularExpressions;
using Haven.Core;

namespace Haven.Application;

/// <summary>One anchored local check. A dictionary lookup for replacements
/// only runs when the user opens proofing or requests a particular word.</summary>
public sealed record WriteProofMark(Guid BlockId, int Start, string Original, string Reason, string? Replacement = null)
{
    public int End => Start + Original.Length;
    public bool Spelling => Replacement is null;

    public IReadOnlyList<string> Choices(IWriteSpellChecker? checker)
    {
        if (Replacement is not null) return [Replacement];
        if (checker is not { IsAvailable: true } || Original.Length > 64) return [];
        return checker.Suggest(Original).Select(s => MatchCase(Original, s)).Distinct().ToList();
    }

    internal static string MatchCase(string original, string text) =>
        text.Length > 0 && char.IsUpper(original[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
}

public static class WriteProofreader
{
    private static readonly Regex Word = new(@"\p{L}+(['’]\p{L}+)*", RegexOptions.NonBacktracking);

    public static IEnumerable<WriteProofMark> Inspect(NotesBlock block, string text, string? language, IWriteSpellChecker? dictionary)
    {
        if (block.Kind is not (NotesBlockKind.Heading or NotesBlockKind.Paragraph or NotesBlockKind.Quote)) yield break;
        bool english = language?.Equals("en", StringComparison.OrdinalIgnoreCase) == true
            || language?.StartsWith("en-", StringComparison.OrdinalIgnoreCase) == true;
        string prior = "";
        int end = 0;
        foreach (Match match in Word.Matches(text))
        {
            string original = match.Value;
            var current = original.ToLowerInvariant();
            var adjacent = prior.Length > 0 && match.Index > end && text.AsSpan(end, match.Index - end).Trim(' ').IsEmpty;
            if (english && adjacent && current == prior && current is "the" or "an" or "a" or "of" or "to" or "in" or "for" or "with")
            {
                yield return new(block.Id, end, text[end..(match.Index + match.Length)], "Repeated word", "");
            }
            else if (english && adjacent && Agreement(prior, current) is { } replacement)
            {
                yield return new(block.Id, match.Index, original, "Verb agreement", WriteProofMark.MatchCase(original, replacement));
            }
            else if (dictionary is { IsAvailable: true } && original.Length is >= 2 and <= 64
                && !original.All(char.IsUpper) && !dictionary.IsCorrect(original.Replace('’', '\'')))
            {
                yield return new(block.Id, match.Index, original, "Spelling");
            }
            prior = current;
            end = match.Index + match.Length;
        }
    }

    private static string? Agreement(string subject, string verb) => (subject, verb) switch
    {
        ("he" or "she" or "it" or "this" or "that", "are" or "am") => "is",
        ("we" or "you" or "they" or "these" or "those", "is" or "am") => "are",
        ("i", "is" or "are") => "am",
        ("he" or "she" or "it", "have") => "has",
        ("we" or "you" or "they" or "i", "has") => "have",
        ("we" or "you" or "they", "was") => "were",
        ("he" or "she" or "it", "don't" or "don’t") => "doesn't",
        ("we" or "you" or "they" or "i", "doesn't" or "doesn’t") => "don't",
        _ => null
    };
}

public sealed partial class WriteDocumentEditor
{
    public IEnumerable<WriteProofMark> Proofing(IWriteSpellChecker? dictionary)
    {
        foreach (var block in TextBlocks())
            foreach (var issue in WriteProofreader.Inspect(block, EditableText(block), Document.Language, dictionary))
                yield return issue;
    }

    public bool Correct(WriteProofMark issue, string replacement)
    {
        if (Mode == WriteEditingMode.View) return false;
        var block = TextBlocks().FirstOrDefault(b => b.Id == issue.BlockId);
        if (block is null) return false;
        var text = EditableText(block);
        if (issue.Start < 0 || issue.End > text.Length || text[issue.Start..issue.End] != issue.Original) return false;
        SetDocumentCaret(block.Id, issue.Start);
        SetDocumentCaret(block.Id, issue.End, extendSelection: true);
        if (Mode == WriteEditingMode.Suggest)
            return replacement.Length == 0 ? DeleteDocumentSelection() : InsertDocumentText(replacement);

        // Preserve the spelling target's marks, even at a boundary with an unstyled space.
        _typingFormat = WithText(RunAt(block, RunIndexAtCaret(block, issue.Start + 1)), string.Empty);
        return InsertDocumentText(replacement);
    }
}
