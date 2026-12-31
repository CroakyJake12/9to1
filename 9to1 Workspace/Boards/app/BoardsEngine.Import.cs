using System.Text.Json;
using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

internal static partial class BoardsEngine
{
    internal enum PasteFormat { Original, Table, Markdown }

    internal static async Task<List<HavenRichBlock>> ImportAsync(PasteFormat format, string page,
        string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500_000 || text.Contains('\0'))
            throw new BoardEngineException("Copy some text first. Choose up to 500,000 characters.");
        try
        {
            if (format == PasteFormat.Table)
            {
                var separator = Separator(text);
                var table = await SendAsync(new { op = "importTable", text, separator }, ct).ConfigureAwait(false);
                return [ReadTable(table)];
            }
            if (format != PasteFormat.Markdown) throw new ArgumentOutOfRangeException(nameof(format));
            var result = await SendAsync(new { op = "importMarkdown", page, text }, ct).ConfigureAwait(false);
            return await Task.Run(() => new Markdown(result, page).Read(ct), ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or
            InvalidDataException or FormatException or ArgumentException)
        {
            throw new BoardEngineException(format == PasteFormat.Table
                ? "Copy a table with a header and matching columns in every row."
                : "This Markdown includes content that can’t be added here. Try pasting as text.", error);
        }
    }

    private static char Separator(string text)
    {
        var quoted = false;
        var comma = 0;
        var semicolon = 0;
        foreach (var value in text)
        {
            if (value == '"') quoted = !quoted;
            if (quoted) continue;
            if (value is '\r' or '\n') break;
            if (value == '\t') return value;
            if (value == ',') comma++;
            if (value == ';') semicolon++;
        }
        if (comma + semicolon == 0) throw new InvalidDataException();
        return comma >= semicolon ? ',' : ';';
    }

    private static HavenRichBlock ReadTable(JsonElement result)
    {
        var header = result.GetProperty("header");
        var body = result.GetProperty("rows");
        var width = header.GetArrayLength();
        var height = body.GetArrayLength() + 1;
        if (width is < 1 or > 50 || height is < 1 or > 100) throw new InvalidDataException();
        var table = HavenRichTable.Create(height, width);
        for (var y = 0; y < height; y++)
        {
            var fields = y == 0 ? header : body[y - 1];
            if (fields.GetArrayLength() != width) throw new InvalidDataException();
            for (var x = 0; x < width; x++)
                table.Rows[y].Cells[x].Text = fields[x].GetString() ?? throw new InvalidDataException();
        }
        return new HavenRichBlock { Kind = HavenRichBlockKind.Table, Table = table };
    }

    // The upstream document is a detached graph. Its stable IDs locate child order
    // and text deltas only. Fresh board identities are allocated on projection.
    private sealed class Markdown
    {
        private readonly string _page;
        private readonly Dictionary<string, JsonElement> _blocks, _children, _text;
        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private readonly List<HavenRichBlock> _output = [];

        internal Markdown(JsonElement result, string page)
        {
            if (result.GetProperty("page_id").GetString() != page) throw new InvalidDataException();
            _page = page;
            static Dictionary<string, JsonElement> Index(JsonElement source) =>
                source.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
            _blocks = Index(result.GetProperty("blocks"));
            var meta = result.GetProperty("meta");
            _children = Index(meta.GetProperty("children_map"));
            _text = Index(meta.GetProperty("text_map"));
        }

        internal List<HavenRichBlock> Read(CancellationToken ct)
        {
            foreach (var child in Children(_blocks[_page])) Visit(child, 0, ct);
            if (_output.Count == 0 || _visited.Count + 1 != _blocks.Count)
                throw new InvalidDataException();
            return _output;
        }

        private IEnumerable<JsonElement> Children(JsonElement owner)
        {
            var key = owner.GetProperty("children").GetString() ?? throw new InvalidDataException();
            if (!_children.TryGetValue(key, out var rows)) yield break;
            var parent = owner.GetProperty("id").GetString();
            foreach (var row in rows.EnumerateArray())
            {
                var id = row.GetString() ?? throw new InvalidDataException();
                if (!_visited.Add(id) || _visited.Count > 12000) throw new InvalidDataException();
                var child = _blocks[id];
                if (child.GetProperty("parent").GetString() != parent || child.GetProperty("id").GetString() != id)
                    throw new InvalidDataException();
                yield return child;
            }
        }

        private List<HavenRichTextRun> Runs(JsonElement block)
        {
            var runs = new List<HavenRichTextRun>();
            if (block.GetProperty("external_id").GetString() is not { } key ||
                !_text.TryGetValue(key, out var text)) return runs;
            using var delta = JsonDocument.Parse(text.GetString() ?? throw new InvalidDataException());
            foreach (var op in delta.RootElement.EnumerateArray())
            {
                var run = new HavenRichTextRun { Text = op.GetProperty("insert").GetString() ?? throw new InvalidDataException() };
                if (op.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                {
                    bool On(string name) => attrs.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;
                    run.Bold = On("bold");
                    run.Italic = On("italic");
                    run.StrikeThrough = On("strikethrough");
                    if (On("code")) run.FontFamily = "Cascadia Mono";
                    if (attrs.TryGetProperty("formula", out var formula)) run.Text = "$" + formula.GetString() + "$";
                    if (attrs.TryGetProperty("href", out var href) && href.GetString() is { Length: > 0 } address &&
                        run.Text != address) run.Text += " (" + address + ")";
                }
                runs.Add(run);
            }
            return runs;
        }

        private void Visit(JsonElement node, int depth, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 12 || _output.Count >= 256) throw new InvalidDataException();
            var data = node.GetProperty("data");
            var type = node.GetProperty("ty").GetString();
            if (type == "table") { _output.Add(Table(node, data, ct)); return; }
            var kind = type switch
            {
                "heading" => HavenRichBlockKind.Heading,
                "paragraph" or "code" or "quote" or "math_equation" => HavenRichBlockKind.Paragraph,
                "bulleted_list" => HavenRichBlockKind.BulletList,
                "numbered_list" => HavenRichBlockKind.NumberedList,
                "todo_list" => HavenRichBlockKind.Checklist,
                "divider" => HavenRichBlockKind.Divider,
                _ => throw new InvalidDataException()
            };
            var runs = Runs(node);
            var body = string.Concat(runs.Select(run => run.Text));
            if (kind is HavenRichBlockKind.BulletList or HavenRichBlockKind.NumberedList or HavenRichBlockKind.Checklist)
            {
                var list = _output.LastOrDefault();
                if (list is null || list.Kind != kind)
                {
                    list = new HavenRichBlock { Kind = kind };
                    _output.Add(list);
                }
                list.Items.Add(new HavenRichListItem
                {
                    Text = body, Level = depth,
                    Checked = data.TryGetProperty("checked", out var check) && check.ValueKind == JsonValueKind.True,
                    Bold = runs.Count > 0 && runs.All(run => run.Bold),
                    Italic = runs.Count > 0 && runs.All(run => run.Italic),
                    StrikeThrough = runs.Count > 0 && runs.All(run => run.StrikeThrough)
                });
            }
            else
            {
                if (type == "math_equation")
                {
                    body = "$$" + data.GetProperty("formula").GetString() + "$$";
                    runs = [new HavenRichTextRun { Text = body }];
                }
                var style = type switch
                {
                    "heading" => "heading-" + Math.Clamp(data.GetProperty("level").GetInt32(), 1, 6),
                    "code" or "quote" => type,
                    _ => "normal"
                };
                _output.Add(new HavenRichBlock
                {
                    Kind = kind, StyleId = style, PlainText = body, Runs = runs, IndentLevel = depth
                });
            }
            foreach (var child in Children(node)) Visit(child, depth + 1, ct);
        }

        private HavenRichBlock Table(JsonElement node, JsonElement data, CancellationToken ct)
        {
            var rows = data.GetProperty("rowsLen").GetInt32();
            var cols = data.GetProperty("colsLen").GetInt32();
            if (rows is < 1 or > 100 || cols is < 1 or > 50) throw new InvalidDataException();
            var table = HavenRichTable.Create(rows, cols);
            var seen = new HashSet<(int, int)>();
            foreach (var entry in Children(node))
            {
                ct.ThrowIfCancellationRequested();
                var info = entry.GetProperty("data");
                var y = info.GetProperty("rowPosition").GetInt32();
                var x = info.GetProperty("colPosition").GetInt32();
                if (entry.GetProperty("ty").GetString() != "table/cell" || (uint)y >= rows ||
                    (uint)x >= cols || !seen.Add((y, x))) throw new InvalidDataException();
                var target = table.Rows[y].Cells[x];
                target.Runs = Runs(Children(entry).Single());
                target.Text = string.Concat(target.Runs.Select(run => run.Text));
                if (info.TryGetProperty("align", out var align))
                    target.AlignmentH = align.GetString() switch
                    {
                        "right" => HavenRichAlignment.Right, "center" => HavenRichAlignment.Center,
                        _ => HavenRichAlignment.Left
                    };
            }
            if (seen.Count != rows * cols) throw new InvalidDataException();
            return new HavenRichBlock { Kind = HavenRichBlockKind.Table, Table = table };
        }
    }
}
