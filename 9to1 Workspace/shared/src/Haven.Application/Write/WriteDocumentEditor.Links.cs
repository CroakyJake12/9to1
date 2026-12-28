using Haven.Core;

namespace Haven.Application;

public sealed record WriteLinkRange(Guid BlockId, int Start, int End, string Destination);

public sealed partial class WriteDocumentEditor
{
    // An imported URL is inert. Keep the original spelling for round trips,
    // but accept only complete unambiguous web addresses or a single mailbox.
    public static string? SafeLink(string? raw)
    {
        if (raw is not { Length: > 0 and <= 2048 } || raw.Any(c => char.IsControl(c) ||
            char.IsWhiteSpace(c) || c == '\\' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
            || !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || string.IsNullOrEmpty(uri.Host) || Uri.UnescapeDataString(raw).Any(char.IsControl)) return null;
        if (uri.Scheme is "http" or "https")
            return uri.UserInfo.Length == 0 ? raw : null;
        if (uri.Scheme != "mailto" || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
        var recipient = raw["mailto:".Length..];
        return System.Net.Mail.MailAddress.TryCreate(recipient, out var address) &&
            address.Address == recipient ? raw : null;
    }

    public string? SelectedLink
    {
        get
        {
            var links = SelectedRuns().Select(run => run.Link).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return links.Length == 1 ? links[0] : null;
        }
    }

    public WriteLinkRange? LinkAt(WriteDocumentPosition position)
    {
        var block = TextBlocks().FirstOrDefault(b => b.Id == position.BlockId);
        if (block == null) return null;
        WriteLinkRange? previous = null;
        int start = 0;
        for (var index = 0; index < block.Runs.Count; index++)
        {
            var run = block.Runs[index];
            var end = start + run.Text.Length;
            if (run.Link is { Length: > 0 } destination)
            {
                // One anchor may be split across font, emphasis and language runs.
                while (index + 1 < block.Runs.Count && block.Runs[index + 1].Link == destination)
                    end += block.Runs[++index].Text.Length;
                if (end > start && position.Offset >= start && position.Offset <= end)
                {
                    var current = new WriteLinkRange(block.Id, start, end, destination);
                    if (position.Offset < end) return current;
                    previous = current;
                }
            }
            if (end > position.Offset) break;
            start = end;
        }
        return previous;
    }

    public bool SelectLink(WriteLinkRange link)
    {
        if (LinkAt(new(link.BlockId, link.Start)) != link) return false;
        SetDocumentCaret(link.BlockId, link.Start);
        SetDocumentCaret(link.BlockId, link.End, extendSelection: true);
        return true;
    }
}
