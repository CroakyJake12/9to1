using Haven.Core;

namespace Haven.Application;

/// <summary>One misspelled word found by the spell check (s8.B.b.iii.11), with replacement suggestions.</summary>
public sealed record WriteSpellIssue(string Word, Guid BlockId, int StartOffset, int Length, IReadOnlyList<string> Suggestions);

/// <summary>One accessibility/document-structure issue found by the Write document check (s8.B.b.ii.10).</summary>
public sealed record WriteDocumentCheckIssue(string Kind, string Message, Guid BlockId);

/// <summary>
/// Document check semantics (Specification V8 s8.B.b.ii.10): missing alternative
/// text on media, ambiguous link text, and heading-order jumps, each linked to
/// its exact editable block. Pure model inspection — no content is changed.
/// </summary>
public sealed partial class WriteDocumentEditor
{
    /// <summary>Tokenizes document text and reports words the checker rejects. Returns empty when the checker is unavailable (callers show that state honestly).</summary>
    public IReadOnlyList<WriteSpellIssue> SpellCheckIssues(IWriteSpellChecker? checker)
    {
        if (checker is null || !checker.IsAvailable) return [];
        var issues = new List<WriteSpellIssue>();
        foreach (var block in Blocks())
        {
            if (!IsTextKind(block.Kind)) continue;
            var text = EditableText(block);
            var index = 0;
            while (index < text.Length)
            {
                if (!char.IsLetter(text[index])) { index++; continue; }
                var start = index;
                while (index < text.Length && (char.IsLetter(text[index]) || text[index] == '\'')) index++;
                var word = text[start..index];
                if (word.Length < 2) continue;
                if (word.All(character => char.IsUpper(character))) continue; // Acronyms/proper shouty tokens.
                if (!checker.IsCorrect(word))
                    issues.Add(new WriteSpellIssue(word, block.Id, start, word.Length, checker.Suggest(word)));
            }
        }
        return issues;
    }

    private static bool IsTextKind(NotesBlockKind kind) =>
        kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code;

    public IReadOnlyList<WriteDocumentCheckIssue> DocumentCheckIssues()
    {
        var issues = new List<WriteDocumentCheckIssue>();
        var blocks = Blocks();
        var previousHeadingLevel = 0;
        foreach (var block in blocks)
        {
            if (block.Media is { } media
                && block.Kind is NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video
                && string.IsNullOrWhiteSpace(media.AltText))
            {
                var name = string.IsNullOrWhiteSpace(media.OriginalName) ? block.Kind.ToString() : media.OriginalName;
                issues.Add(new WriteDocumentCheckIssue("AlternativeText",
                    $"Missing alternative text for '{name}' — add a description in Properties.", block.Id));
            }

            foreach (var run in block.Runs)
            {
                if (string.IsNullOrWhiteSpace(run.Link)) continue;
                var text = run.Text?.Trim() ?? string.Empty;
                var vague = text.Equals("click here", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("here", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("link", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("this", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("more", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("read more", StringComparison.OrdinalIgnoreCase);
                if (vague || text.Length < 3 || string.Equals(text, run.Link.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new WriteDocumentCheckIssue("LinkText",
                        $"Ambiguous link text '{text}' — describe the destination instead of using the address or a short label.", block.Id));
                }
            }

            if (block.Kind == NotesBlockKind.Heading)
            {
                var level = block.StyleId.Equals("heading-2", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                if (level > previousHeadingLevel + 1)
                {
                    var text = EditableText(block);
                    issues.Add(new WriteDocumentCheckIssue("HeadingOrder",
                        $"Heading level jumps from H{previousHeadingLevel} to H{level} at '{(text.Length > 40 ? text[..40] + "\u2026" : text)}'.", block.Id));
                }
                previousHeadingLevel = level;
            }
        }
        return issues;
    }
}
