using System.Text.Json;
using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

internal static partial class BoardsEngine
{
    private sealed record Row(string Id, string Kind);
    private static Row Project(HavenRichBlock block) => new(block.Id, block.Kind switch
    {
        HavenRichBlockKind.BulletList => "bulleted_list",
        HavenRichBlockKind.NumberedList => "numbered_list",
        HavenRichBlockKind.Checklist => "todo_list",
        _ => block.Kind.ToString().ToLowerInvariant()
    });

    private static BoardEngineException Changed() => new("This page changed. Choose the position again.");

    private static async Task<string[]> OrderAsync(object request, IEnumerable<string> expected, CancellationToken ct)
    {
        var result = await SendAsync(request, ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("order", out var order) ||
            order.ValueKind != JsonValueKind.Array || order.EnumerateArray().Any(id => id.ValueKind != JsonValueKind.String))
            throw Changed();
        var ids = order.EnumerateArray().Select(id => id.GetString()!).ToArray();
        // Accept only the requested change. A duplicate, missing or displaced sibling
        // must fail before an insert, removal, history entry or save can occur.
        if (!ids.SequenceEqual(expected, StringComparer.Ordinal)) throw Changed();
        return ids;
    }

    internal static async Task<int> InsertIndexAsync(HavenRichPage page, int position,
        IReadOnlyList<HavenRichBlock> additions, CancellationToken ct)
    {
        if (!Supported) return position;
        var rows = page.Blocks.Select(Project).ToArray();
        if (position < 0 || position > rows.Length || additions.Count == 0) throw Changed();
        var added = additions.Select(Project).ToArray();
        var after = position == 0 ? null : rows[position - 1].Id;
        var order = await OrderAsync(new
        {
            op = "editBlocks", page = page.Id, rows, edit = new { action = "insert", after, rows = added }
        }, rows.Take(position).Concat(added).Concat(rows.Skip(position)).Select(row => row.Id), ct).ConfigureAwait(false);
        return Array.IndexOf(order, added[0].Id);
    }

    internal static async Task<int> MoveIndexAsync(HavenRichPage page, string id, int position, CancellationToken ct)
    {
        if (!Supported) return position;
        var rows = page.Blocks.Select(Project).ToArray();
        var remaining = rows.Where(row => row.Id != id).Select(row => row.Id).ToList();
        if (position < 0 || position > remaining.Count || remaining.Count + 1 != rows.Length) throw Changed();
        var after = position == 0 ? null : remaining[position - 1];
        remaining.Insert(position, id);
        var order = await OrderAsync(new
        {
            op = "editBlocks", page = page.Id, rows, edit = new { action = "move", id, after }
        }, remaining, ct).ConfigureAwait(false);
        return Array.IndexOf(order, id);
    }

    internal static async Task<string?> DeleteAsync(HavenRichPage page, string id, CancellationToken ct)
    {
        var index = page.Blocks.FindIndex(row => row.Id == id);
        if (index < 0) throw Changed();
        var rows = page.Blocks.Select(Project).ToArray();
        var remaining = rows.Where(row => row.Id != id).Select(row => row.Id).ToArray();
        var order = Supported ? await OrderAsync(new
        {
            op = "editBlocks", page = page.Id, rows, edit = new { action = "delete", id }
        }, remaining, ct).ConfigureAwait(false) : remaining;
        return order.Length == 0 ? null : order[Math.Min(index, order.Length - 1)];
    }

    internal static async Task<int> PageIndexAsync(HavenRichSection section, string page, int to, CancellationToken ct)
    {
        var ids = section.Pages.Select(item => item.Id).ToArray();
        var from = Array.IndexOf(ids, page);
        // Cross-section reparenting and tab ownership are handled by the board owner.
        if (!Supported || from < 0) return to;
        if (to < 0 || to >= ids.Length) throw Changed();
        var expected = ids.ToList();
        expected.RemoveAt(from);
        expected.Insert(to, page);
        var order = await OrderAsync(new { op = "movePage", parent = section.Id, ids, from, to }, expected, ct)
            .ConfigureAwait(false);
        return Array.IndexOf(order, page);
    }
}
