using System.Xml.Linq;

namespace Haven.Infrastructure;

internal static partial class NotesDocxFormatService
{
    // Word supports both paragraph pageBreakBefore and run-level br[type=page].
    // Writer can switch the representation during format conversion.
    // Leave ordinary line breaks and lastRenderedPageBreak hints alone.
    private static void NormalizeInlinePageBreaks(XElement body, CancellationToken token)
    {
        var remaining = 10_000;
        long markupBudget = 16 * 1024 * 1024;
        void Charge(long cost)
        {
            markupBudget -= cost;
            if (markupBudget < 0) throw new InvalidDataException("This document has too much repeated page formatting.");
        }
        static long Size(XElement source, XElement? style) =>
            24 + source.Attributes().Sum(a => 8L + a.Value.Length) + (style?.ToString(SaveOptions.DisableFormatting).Length ?? 0);

        foreach (var original in body.Elements(W + "p").ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (!original.Descendants(W + "br").Any(IsPage)) continue;
            var properties = original.Element(W + "pPr");
            var section = properties?.Element(W + "sectPr");
            var cost = Size(original, properties);
            var pieces = new List<XElement>();
            var current = Paragraph(false);
            var hasContent = false;
            var afterBreak = false;
            foreach (var child in original.Elements().Where(node => node.Name != W + "pPr"))
            foreach (var fragment in Fragments(child, 0))
            {
                if (fragment is null)
                {
                    if (--remaining < 0) throw new InvalidDataException("The document has too many manual page breaks.");
                    if (hasContent || afterBreak || original.PreviousNode is null || On(properties?.Element(W + "pageBreakBefore")))
                        pieces.Add(current);
                    current = Paragraph(true);
                    hasContent = false;
                    afterBreak = true;
                }
                else
                {
                    current.Add(fragment);
                    hasContent = true;
                }
            }
            // A terminal page break belongs at the next paragraph. Preserve
            // a blank page when a break is followed by another explicit break.
            if (afterBreak && !hasContent && section is null && original.NextNode is XElement next &&
                next.Name == W + "p" && !On(next.Element(W + "pPr")?.Element(W + "pageBreakBefore")))
                StartPage(next);
            else pieces.Add(current);
            if (section is not null) pieces[^1].Element(W + "pPr")!.Add(new XElement(section));
            original.ReplaceWith(pieces);

            XElement Paragraph(bool startPage)
            {
                Charge(cost);
                var p = new XElement(W + "p", original.Attributes());
                if (properties is not null)
                    p.Add(new XElement(W + "pPr", properties.Attributes(), properties.Elements().Where(el => el != section)));
                if (startPage) StartPage(p);
                return p;
            }
        }

        static bool IsPage(XElement node) => node.Name == W + "br" && Attr(node, "type") == "page";

        static void StartPage(XElement paragraph)
        {
            var pPr = paragraph.Element(W + "pPr");
            if (pPr is null) paragraph.AddFirst(pPr = new XElement(W + "pPr"));
            pPr.Elements(W + "pageBreakBefore").Remove();
            pPr.Add(new XElement(W + "pageBreakBefore"));
        }

        // Retain each run's style, link and revision container on both sides.
        // No attributes or remote relationship targets are interpreted here.
        IEnumerable<XElement?> Fragments(XElement item, int depth)
        {
            if (IsPage(item)) { yield return null; yield break; }
            if (depth >= 5 || (item.Name != W + "r" && item.Name != W + "hyperlink" &&
                item.Name != W + "ins" && item.Name != W + "del") || !item.Descendants(W + "br").Any(IsPage))
            {
                yield return item;
                yield break;
            }
            var style = item.Element(W + "rPr");
            var cost = Size(item, style);
            XElement? part = null;
            foreach (var child in item.Elements().Where(node => node != style))
            foreach (var fragment in Fragments(child, depth + 1))
            {
                if (fragment is null)
                {
                    if (part is not null) yield return part;
                    part = null;
                    yield return null;
                }
                else
                {
                    if (part is null)
                    {
                        Charge(cost);
                        part = new XElement(item.Name, item.Attributes(), style);
                    }
                    part.Add(fragment);
                }
            }
            if (part is not null) yield return part;
        }
    }
}
