using System;
using System.Text.RegularExpressions;

namespace CakeOS.Cui.Runtime;

/// <summary>Text projection for common lesson maths. Both conversation renderers use
/// the same source. The saved Markdown and code blocks are never changed.</summary>
internal static class CuiMathText
{
    internal const string Inline = @"(?:\\\([^\r\n]+?\\\)|\$\$[^$\n]+\$\$|\$[^$\n]+\$)";

    internal static string InlineText(string token) =>
        Format(token.StartsWith("$$", StringComparison.Ordinal) || token.StartsWith(@"\(", StringComparison.Ordinal)
            ? token[2..^2] : token[1..^1]);

    internal static bool TryDisplay(string[] lines, ref int index, out string equation)
    {
        equation = "";
        var line = lines[index].Trim();
        var closing = line.StartsWith("$$", StringComparison.Ordinal) ? "$$" :
            line.StartsWith(@"\[", StringComparison.Ordinal) ? @"\]" : null;
        if (closing is null) return false;
        if (line.Length > 2)
        {
            if (line.Length < 5 || !line.EndsWith(closing, StringComparison.Ordinal) ||
                line[2..^2].Contains(closing, StringComparison.Ordinal)) return false;
            equation = line[2..^2];
            return true;
        }
        // A half-streamed or unmatched opener must not swallow the rest of the message.
        for (int end = index + 1; end < lines.Length; end++)
        {
            var next = lines[end].Trim();
            if (next.StartsWith("```", StringComparison.Ordinal) || next.Length == 0) break;
            if (next != closing) continue;
            equation = string.Join("\n", lines, index + 1, end - index - 1);
            index = end;
            return true;
        }
        return false;
    }

    private static readonly Regex Commands = new(@"\\[a-zA-Z]+", RegexOptions.CultureInvariant);
    private static readonly Regex Fractions = new(@"\\[dt]?frac\s*\{([^{}]+)\}\s*\{([^{}]+)\}", RegexOptions.CultureInvariant);
    private static string Operand(string expression)
    {
        var text = expression.Trim();
        return text.Length == 1 || Regex.IsMatch(text, @"^[0-9]+$") ? text : "(" + text + ")";
    }

    internal static string Format(string input)
    {
        var text = input.Trim();
        if (text.StartsWith(@"\begin{aligned}", StringComparison.Ordinal) && text.EndsWith(@"\end{aligned}", StringComparison.Ordinal))
            text = text[15..^13].Replace(@"\\", "\n").Replace("&", "").Trim();
        text = Commands.Replace(text, match => match.Value switch
        {
            @"\times" => "×", @"\cdot" => "·", @"\div" => "÷", @"\pm" => "±", @"\approx" => "≈",
            @"\le" or @"\leq" => "≤", @"\ge" or @"\geq" => "≥", @"\ne" or @"\neq" => "≠",
            @"\rightarrow" or @"\to" => "→", @"\leftarrow" => "←", @"\Rightarrow" or @"\implies" => "⇒",
            @"\therefore" => "∴", @"\infty" => "∞", @"\sum" => "∑", @"\int" => "∫",
            @"\alpha" => "α", @"\beta" => "β", @"\gamma" => "γ", @"\delta" => "δ", @"\theta" => "θ",
            @"\lambda" => "λ", @"\pi" => "π", @"\sigma" => "σ", @"\omega" => "ω",
            @"\sin" => "sin ", @"\cos" => "cos ", @"\tan" => "tan ", @"\log" => "log ", @"\ln" => "ln ",
            @"\quad" => "  ", @"\qquad" => "    ", _ => match.Value
        });
        text = Regex.Replace(text, @"\\sqrt\{([^{}]+)\}", "√($1)");
        text = Regex.Replace(text, @"\^(?:\{([0-9])\}|([0-9])(?![0-9]))", match =>
            "⁰¹²³⁴⁵⁶⁷⁸⁹"[(match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value[0] - '0'].ToString());
        text = Regex.Replace(text, @"\^\{([^{}]+)\}", "^($1)");
        text = Regex.Replace(text, @"_\{([^{}]+)\}", "_($1)");
        // Preserve grouping for e.g. (x + 1) / (x - 1). Bound nested recovery.
        for (int i = 0; i < 4 && Fractions.IsMatch(text); i++)
            text = Fractions.Replace(text, m =>
            {
                var fraction = Operand(m.Groups[1].Value) + "⁄" + Operand(m.Groups[2].Value);
                // Keep an exponent, subscript or implicit product attached
                // to the complete fraction rather than just its denominator.
                var end = m.Index + m.Length;
                return end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '^' or '_' or '(' or '\\'
                    || "⁰¹²³⁴⁵⁶⁷⁸⁹".Contains(text[end])) ? "(" + fraction + ")" : fraction;
            });
        return text;
    }
}
