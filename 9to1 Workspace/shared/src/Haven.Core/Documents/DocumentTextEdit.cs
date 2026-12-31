namespace Haven.Core;

public interface IDocumentTextRun
{
    string Text { get; set; }
}

/// <summary>Apply one contiguous edit while retaining the existing run identities,
/// formatting and links outside it. Owners keep their own selection and history.</summary>
public static class DocumentTextEdit
{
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
