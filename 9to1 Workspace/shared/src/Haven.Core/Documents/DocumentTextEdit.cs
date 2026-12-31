namespace Haven.Core;

public interface IDocumentTextRun
{
    string Text { get; set; }
}

/// <summary>Apply one contiguous edit while retaining the existing run identities,
/// formatting and links outside it. Owners keep their own selection and history.</summary>
public static class DocumentTextEdit
{
    /// <summary>Move over a complete displayed character or to the next word
    /// boundary. Both editors and table cells store UTF-16 caret offsets.</summary>
    public static int Boundary(string text, int caret, bool forward, bool word)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        if (forward && caret == text.Length || !forward && caret == 0) return caret;
        var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        var index = Array.BinarySearch(offsets, caret);
        var next = index < 0 ? ~index : index;
        bool Space(int at) => char.IsWhiteSpace(text, offsets[at]);
        if (!word)
        {
            if (forward && index >= 0) next++;
            if (!forward) next--;
        }
        else if (forward)
        {
            while (next < offsets.Length && !Space(next)) next++;
            while (next < offsets.Length && Space(next)) next++;
        }
        else
        {
            while (next > 0 && Space(next - 1)) next--;
            while (next > 0 && !Space(next - 1)) next--;
        }
        return next < 0 ? 0 : next >= offsets.Length ? text.Length : offsets[next];
    }

    /// <summary>Clip exactly the selected text and its run attributes. The detached
    /// fragment carries no outside text or reusable identities.</summary>
    public static NotesBlock Fragment(NotesBlock block, int from, int to)
    {
        var text = block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
        if (from < 0 || to < from || to > text.Length) throw new InvalidDataException("The selection changed.");
        var result = new NotesBlock
        {
            Kind = block.Kind, StyleId = block.StyleId, Paragraph = block.Paragraph.Copy(),
            ListMarker = from == 0 && to > 0 ? block.ListMarker : null, PlainText = text[from..to]
        };
        var at = 0;
        foreach (var run in block.Runs)
        {
            var left = Math.Max(0, from - at);
            var right = Math.Min(run.Text.Length, to - at);
            if (right > left)
            {
                var part = run.Copy();
                part.Id = Guid.NewGuid();
                part.Text = run.Text[left..right];
                result.Runs.Add(part);
            }
            at += run.Text.Length;
        }
        if (block.Runs.Count == 0) result.Runs.Add(new NotesTextRun { Text = result.PlainText });
        return result;
    }

    public static void Replace(IReadOnlyList<IDocumentTextRun> runs, string value)
    {
        if (runs.Count == 0) throw new ArgumentException("A text edit needs a destination run.", nameof(runs));
        var original = string.Concat(runs.Select(run => run.Text));
        if (value == original) return;
        var common = Math.Min(original.Length, value.Length);
        var start = 0;
        while (start < common && original[start] == value[start]) start++;
        if (start > 0 && start < original.Length && char.IsLowSurrogate(original[start])) start--;
        var tail = 0;
        while (tail < common - start && original[^(tail + 1)] == value[^(tail + 1)]) tail++;
        if (tail > 0 && char.IsLowSurrogate(original[^tail])) tail--;
        var end = original.Length - tail;
        var inserted = value[start..(value.Length - tail)];

        // At a boundary, typing continues the preceding run. A replacement
        // inherits the formatting of the first character it replaces.
        var target = end > start ? start + 1 : start;
        var offset = 0;
        foreach (var run in runs)
        {
            var limit = offset + run.Text.Length;
            var left = Math.Max(start, offset);
            var right = Math.Min(end, limit);
            if (right > left) run.Text = run.Text.Remove(left - offset, right - left);
            if (inserted.Length > 0 && target <= limit)
            {
                run.Text = run.Text.Insert(start - offset, inserted);
                inserted = string.Empty;
            }
            offset = limit;
        }
    }
}
