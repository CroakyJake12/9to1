using System.Globalization;
using System.Text;

namespace Haven.UI;

/// <summary>Immutable authored runs supplied to the platform's paragraph shaper.</summary>
public sealed record HavenParagraphRun(string Text, string FontFamily, double FontSize, int FontWeight,
    bool Italic, HavenBrush Foreground, HavenBrush? Background = null, bool Underline = false, bool StrikeThrough = false);

public enum HavenParagraphAlignment { Left, Center, Right, Justify }
public sealed record HavenParagraphLine(int Start, int Length, int NewLineLength, HavenRect Bounds, double Baseline);
public sealed record HavenParagraphSegment(int Start, int Length, int RunIndex, HavenRect Bounds);

/// <summary>
/// One immutable styled paragraph and its actual platform-shaped geometry. Character offsets are
/// canonical UTF-16 document offsets; the platform determines glyph clusters and caret stops.
/// No document ownership, input dispatch or native rendering type crosses this boundary.
/// </summary>
public abstract class HavenParagraphLayout
{
    public abstract string Text { get; }
    public abstract IReadOnlyList<HavenParagraphRun> Runs { get; }
    public abstract HavenSize Size { get; }
    public abstract IReadOnlyList<HavenParagraphLine> Lines { get; }
    public abstract IReadOnlyList<HavenParagraphSegment> Segments { get; }
    public abstract HavenRect CaretRect(int offset);
    public abstract IReadOnlyList<HavenRect> SelectionRects(int start, int length);
    public abstract int HitTest(HavenPoint point);
    /// <summary>Resolve the grapheme under the pointer, including the trailing
    /// half of the last glyph of a word. The returned offsets are UTF-16.</summary>
    public (int Start, int End) WordAt(HavenPoint point)
    {
        var text = Text;
        if (text.Length == 0) return (0, 0);
        var offsets = StringInfo.ParseCombiningCharacters(text);
        int End(int i) => i + 1 < offsets.Length ? offsets[i + 1] : text.Length;
        var offset = Math.Clamp(HitTest(point), 0, text.Length);
        var index = Array.BinarySearch(offsets, offset);
        if (index < 0) index = ~index - 1;
        else if (index > 0 && SelectionRects(offsets[index - 1], offset - offsets[index - 1])
                     .Any(rect => rect.Contains(point))) index--;

        Rune At(int i) => Rune.TryGetRuneAt(text, offsets[i], out var rune) ? rune : Rune.ReplacementChar;
        bool LetterOrNumber(int i) => Rune.IsLetterOrDigit(At(i)) || At(i).Value == '_';
        bool InWord(int i) => LetterOrNumber(i) ||
            (At(i).Value is '\'' or '’' && i > 0 && i + 1 < offsets.Length && LetterOrNumber(i - 1) && LetterOrNumber(i + 1));

        if (!InWord(index) && !Rune.IsWhiteSpace(At(index))) return (offsets[index], End(index));
        var word = InWord(index);
        bool Match(int i) => word ? InWord(i) : Rune.IsWhiteSpace(At(i));
        var left = index;
        var right = index;
        while (left > 0 && Match(left - 1)) left--;
        while (right + 1 < offsets.Length && Match(right + 1)) right++;
        return (offsets[left], End(right));
    }

    public abstract int LineIndex(int offset);
    public abstract int NavigateVertical(int offset, int lineDelta);
}
