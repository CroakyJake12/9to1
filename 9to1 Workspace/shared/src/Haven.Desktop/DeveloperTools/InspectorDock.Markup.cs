#if !ANDROID
using System.Xml;
using System.Xml.Linq;
using Haven.CUI.DevTools;
using NineToOne.V10.Information;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    // Project only what the current inspector is allowed to expose. Never
    // serialize a data context, input value, event handler or hidden subtree.
    private string? _markupSelector;
    private string _baseMarkup = "";

    private string Preview(HavenInspectorElement row)
    {
        var text = _web == null ? row.Styles.GetValueOrDefault("text") : WebNode(row.Id)?.SafeText;
        if (string.IsNullOrWhiteSpace(text))
            return row.Name;
        var excerpt = Limit(string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 80);
        return row.Name.Length > 0 && row.Name != row.Tag ? $"{row.Name}  “{excerpt}”" : $"“{excerpt}”";
    }

    private XElement Markup(HavenInspectorElement row)
    {
        var tag = row.Tag.Length > 0 && char.IsAsciiLetter(row.Tag[0]) &&
            row.Tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') ? row.Tag : "Element";
        var element = new XElement(tag);
        var rules = Rules(row);
        if (_web == null)
        {
            foreach (var item in rules.Where(r => r.Key != "text" && r.Value != "unset"))
                element.SetAttributeValue(item.Key, item.Value);
        }
        else if (WebNode(row.Id) is { } web)
        {
            var css = web.Styles.Inline.Where(r => PaintValues.WebProperty(r.Key))
                .Select(r => $"{r.Key}: {r.Value}");
            var style = string.Join("; ", css);
            if (style.Length != 0) element.SetAttributeValue("style", style);
        }
        element.Value = rules.GetValueOrDefault("text") ?? "";
        return element;
    }

    private void LoadMarkup()
    {
        _markupSelector = Picked?.Selector;
        _baseMarkup = Picked is { } row ? Markup(row).ToString(SaveOptions.DisableFormatting) : "";
        _markup.Text = _baseMarkup;
    }

    private static Dictionary<string, string> ReadProperties(XElement element, bool web)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None) throw new FormatException();
            if (!web)
            {
                if (!CuiSurfaceTree.IsVisualProperty(attribute.Name.LocalName)) throw new FormatException();
                result.Add(attribute.Name.LocalName, attribute.Value);
                continue;
            }
            if (attribute.Name.LocalName != "style") throw new FormatException();
            foreach (var pair in attribute.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var i = pair.IndexOf(':');
                if (i <= 0) throw new FormatException();
                var name = pair[..i].Trim().ToLowerInvariant();
                if (!PaintValues.WebProperty(name)) throw new FormatException();
                result.Add(name, pair[(i + 1)..].Trim());
            }
        }
        return result;
    }

    private async Task ApplyMarkupAsync(CancellationToken token)
    {
        if (!Editable || Picked is not { } row || row.Selector != _markupSelector ||
            _baseMarkup != Markup(row).ToString(SaveOptions.DisableFormatting))
        { Message("Refresh and select the element again."); return; }
        var web = _web != null;
        List<PaintRule> edits = [];
        try
        {
            using var input = new StringReader(_markup.Text ?? "");
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16000
            });
            var draft = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
            var before = Markup(row);
            if (draft == null || draft.Name != before.Name || draft.Nodes().Any(n => n is not XText))
                throw new FormatException();
            var prior = ReadProperties(before, web);
            var next = ReadProperties(draft, web);
            if (prior.Keys.Any(k => !next.ContainsKey(k)))
            { Message("Use Undo to remove a previous override. Keep inherited attributes in place."); return; }
            foreach (var pair in next.Where(p => prior.GetValueOrDefault(p.Key) != p.Value))
            {
                var rule = new PaintRule(row.Selector, pair.Key, pair.Value);
                if (!PaintValues.Valid(rule, web)) throw new FormatException();
                edits.Add(rule);
            }
            if (before.Value != draft.Value)
            {
                if (before.Value.Length == 0 || string.IsNullOrWhiteSpace(draft.Value))
                { Message("Choose a visible plain text leaf to change its text."); return; }
                edits.Add(new(row.Selector, "text", draft.Value));
            }
        }
        catch (Exception error) when (error is XmlException or FormatException or ArgumentException)
        { Message("Keep the same tag and use supported visual properties and plain text only."); return; }
        if (edits.Count == 0) { Message("No change to apply."); return; }
        var start = _changes.Count;
        var generation = _generation;
        foreach (var edit in edits)
        {
            if (await ApplyRuleAsync(edit, token)) continue;
            if (Current(generation) && _changes.Count > start) await RevertAsync(start, token);
            return;
        }
        if (!Current(generation)) return;
        await CaptureAsync(token);
        Message("Applied locally. Use Changes to undo or export.");
    }
}
#endif
