using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Haven.Infrastructure;

/// <summary>
/// Bounded PDF text extraction for common Tj/TJ text operators and FlateDecode streams.
/// It does not execute PDF actions, JavaScript, embedded files, or external references.
/// </summary>
internal static class PdfTextExtractor
{
    private const int MaximumStreamBytes = 4 * 1024 * 1024;
    private const int MaximumTextCharacters = 1_000_000;

    public static string Extract(byte[] pdf)
    {
        var source = Encoding.Latin1.GetString(pdf);
        var builder = new StringBuilder();
        var position = 0;
        while (position < source.Length)
        {
            var stream = Regex.Match(source[position..], "stream\\r?\\n", RegexOptions.CultureInvariant);
            if (!stream.Success) break;
            var contentStart = position + stream.Index + stream.Length;
            var contentEnd = source.IndexOf("endstream", contentStart, StringComparison.Ordinal);
            if (contentEnd < 0) break;
            var dictionaryStart = Math.Max(0, contentStart - 2048);
            var dictionary = source[dictionaryStart..contentStart];
            var raw = source[contentStart..contentEnd];
            byte[] content;
            if (dictionary.Contains("/FlateDecode", StringComparison.Ordinal))
            {
                try { content = Inflate(raw); }
                catch (InvalidDataException) { content = Encoding.Latin1.GetBytes(raw); }
            }
            else content = Encoding.Latin1.GetBytes(raw);
            AppendTextOperators(Encoding.Latin1.GetString(content), builder);
            position = contentEnd + "endstream".Length;
        }
        var text = Regex.Replace(builder.ToString(), "\\s+", " ").Trim();
        return text.Length > MaximumTextCharacters ? text[..MaximumTextCharacters] : text;
    }

    private static byte[] Inflate(string raw)
    {
        var bytes = Encoding.Latin1.GetBytes(raw);
        using var input = new MemoryStream(bytes, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaximumStreamBytes)
                throw new InvalidDataException("A PDF stream exceeds the bounded decompression size.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static void AppendTextOperators(string content, StringBuilder builder)
    {
        foreach (Match match in Regex.Matches(content, "\\(((?:\\\\.|[^\\\\)])*)\\)\\s*Tj", RegexOptions.CultureInvariant))
            builder.Append(DecodePdfString(match.Groups[1].Value)).Append(' ');
        foreach (Match array in Regex.Matches(content, "\\[((?:\\\\.|[^\\\\\\]])*)\\]\\s*TJ", RegexOptions.CultureInvariant))
        {
            foreach (Match text in Regex.Matches(array.Groups[1].Value, "\\(((?:\\\\.|[^\\\\)])*)\\)", RegexOptions.CultureInvariant))
                builder.Append(DecodePdfString(text.Groups[1].Value)).Append(' ');
        }
    }

    private static string DecodePdfString(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (current != '\\')
            {
                builder.Append(current);
                continue;
            }
            if (++index >= value.Length) break;
            var escaped = value[index];
            switch (escaped)
            {
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case '(': builder.Append('('); break;
                case ')': builder.Append(')'); break;
                case '\\': builder.Append('\\'); break;
                case '\r':
                    if (index + 1 < value.Length && value[index + 1] == '\n') index++;
                    break;
                case '\n': break;
                default:
                    if (escaped is >= '0' and <= '7')
                    {
                        var octal = escaped.ToString();
                        while (octal.Length < 3 && index + 1 < value.Length && value[index + 1] is >= '0' and <= '7')
                            octal += value[++index];
                        builder.Append((char)Convert.ToInt32(octal, 8));
                    }
                    else builder.Append(escaped);
                    break;
            }
        }
        return builder.ToString();
    }
}
