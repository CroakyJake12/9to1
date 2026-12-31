using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Cards.HomeIntegration;

/// <summary>A transient edit of one side, committed once by the Cards mutation gateway.
/// Only the selected object changes. Sibling payloads and bundle metadata remain opaque.</summary>
public sealed class CardSideComposition
{
    private readonly CardSide? _original;
    private readonly HomeProductivityObjectBundle _bundle;
    private readonly List<HomeProductivityObject> _items;
    private readonly long _revision;
    public IReadOnlyList<HomeProductivityObject> Items => _items;
    public bool Changed { get; private set; }
    public bool CanAppend => _items.Count < 256;
    public bool CanFlatten => _items.Count > 0 && _items.All(item =>
        item.AssetReferences.Count == 0 && item.Extensions is not { Count: > 0 } && Text(item) is not null) &&
        _bundle.AssetReferences.Count == 0 && _bundle.Extensions is not { Count: > 0 };

    public CardSideComposition(CardSide? original, long revision)
    {
        _original = original;
        _revision = revision;
        var empty = JsonSerializer.SerializeToElement(new { });
        _bundle = new(1, [], [], [], empty, empty);
        if (original is null) { _items = []; return; }
        original.Validate();
        if (original.DocumentFormat == CardHomeProductivityBridge.BundleFormat)
        {
            var bundle = original.Document.Deserialize<HomeProductivityObjectBundle>();
            if (bundle is not { FormatVersion: 1, Objects.Count: <= 256, Styles: not null, AssetReferences: not null }
                || bundle.Accessibility.ValueKind == JsonValueKind.Undefined ||
                bundle.PortableFallback.ValueKind == JsonValueKind.Undefined ||
                bundle.Objects.Any(item => item is null || item.ObjectId == Guid.Empty || string.IsNullOrEmpty(item.ObjectType)
                    || item.Content.ValueKind == JsonValueKind.Undefined || item.Formatting.ValueKind == JsonValueKind.Undefined
                    || item.Accessibility.ValueKind == JsonValueKind.Undefined || item.Layout.ValueKind == JsonValueKind.Undefined
                    || item.AssetReferences is null)
                || bundle.Objects.Select(item => item.ObjectId).Distinct().Count() != bundle.Objects.Count)
                throw new InvalidDataException("This side needs its original editor.");
            _bundle = bundle;
            _items = bundle.Objects.ToList();
            return;
        }
        if (original.DocumentFormat != "9to1.shared-productivity/1" ||
            original.Document.EnumerateObject().Count() != 1 ||
            !original.Document.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != JsonValueKind.Array ||
            blocks.GetArrayLength() is 0 or > 256) throw new NotSupportedException();
        _items = [];
        foreach (var entry in blocks.EnumerateArray())
        {
            // Lossless migration is possible only for the exact legacy text shape.
            if (entry.ValueKind != JsonValueKind.Object || entry.EnumerateObject().Count() != 2 ||
                !entry.TryGetProperty("type", out var type) || type.GetString() != "text" ||
                !entry.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
                throw new NotSupportedException();
            var text = value.GetString()!;
            var block = NotesBlock.CreateParagraph(text);
            block.Runs = [WorkTransfer.DefaultCharacter(block)];
            _items.Add(WorkTransfer.Project(block));
        }
    }

    public static NotesBlock Read(HomeProductivityObject item)
    {
        if (item.ObjectType == "math.equation" && item.SchemaVersion == 1)
        {
            var equation = HomeEquationObjectHandler.ReadCanonical(item.Content, item.ObjectId);
            return new() { Id = item.ObjectId, Kind = NotesBlockKind.Equation, Equation = equation, PlainText = equation.Source };
        }
        if (!WorkTransfer.TextTypes.Contains(item.ObjectType)) throw new NotSupportedException();
        // Check identities before the Notes deserialiser can supply any default IDs.
        _ = new HomeNotesObjectHandler(item.ObjectType).Create(item.ObjectId, item.Content);
        return WorkTransfer.ReadNotes(item);
    }

    public static string? Text(HomeProductivityObject item)
    {
        try { return WorkTransfer.PlainText(Read(item)); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException or
            JsonException or NotSupportedException or KeyNotFoundException) { return null; }
    }

    public static bool CanEdit(HomeProductivityObject item)
    {
        if (item.AssetReferences.Count != 0 || Text(item) is not { Length: <= 32768 }) return false;
        var block = Read(item);
        if (block.Equation is { } equation)
            return equation.VisualStructureJson is "" or "{}" && equation.SourceStrokes.Count == 0 &&
                equation.References.Count == 0 && equation.Macros.Count == 0;
        return block.ListMarker is null && block.Kind is (NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Code)
            && block.Runs.Count is > 0 and <= 128 && item.Content.TryGetProperty("Runs", out var runs)
            && runs.ValueKind == JsonValueKind.Array && runs.GetArrayLength() == block.Runs.Count
            && string.Concat(block.Runs.Select(run => run.Text)) == block.PlainText;
    }

    public void Append(NotesBlock block)
    {
        if (!CanAppend || _items.Any(item => item.ObjectId == block.Id)) throw new InvalidOperationException();
        _items.Add(block.Equation is null ? WorkTransfer.Project(block) : HomeEquationObjectHandler.Project(block));
        Changed = true;
    }

    public void Update(int index, string text, int runIndex)
    {
        var original = _items[index];
        if (!CanEdit(original) || text.Length > 32768 || text.Contains('\0')) throw new InvalidOperationException();
        var block = Read(original);
        if (block.Equation is null && (runIndex < 0 || runIndex >= block.Runs.Count)) throw new InvalidOperationException();
        if (text == (block.Equation?.Source ?? block.Runs[runIndex].Text)) return;
        HomeProductivityAction Action(string name, object arguments) => new(name, 1, original.ObjectType,
            [original.ObjectId], JsonSerializer.SerializeToElement(arguments), _revision);
        HomeProductivityObject result;
        if (block.Equation is { } equation)
        {
            var alternative = equation.AccessibleAlternative == equation.Source ? text[..Math.Min(4096, text.Length)]
                : equation.AccessibleAlternative;
            result = new HomeEquationObjectHandler().Transform(original,
                Action("equation.source", new { source = text, alternative }));
        }
        else
        {
            var handler = new HomeNotesObjectHandler(original.ObjectType);
            var run = block.Runs[runIndex];
            run.Text = text;
            var expected = string.Concat(block.Runs.Select(value => value.Text));
            if (expected.Length > 32768) throw new InvalidDataException();
            if (block.Kind == NotesBlockKind.Paragraph)
                result = handler.Transform(original, Action("text.run.text", new { runId = run.Id, text }));
            else
            {
                // Heading/code have no run-text verb. Patch only the selected text
                // in the detached payload, then validate with its canonical owner.
                var content = JsonNode.Parse(original.Content.GetRawText())!.AsObject();
                content["Runs"]![runIndex]!["Text"] = text;
                content["PlainText"] = expected;
                var validated = handler.Create(original.ObjectId, JsonSerializer.SerializeToElement(content));
                result = original with { Content = validated.Content };
            }
            if (Text(result) != expected) throw new InvalidDataException("The edited text could not be preserved.");
        }
        _items[index] = result;
        Changed = true;
    }

    public void Move(int index, int delta)
    {
        var next = index + delta;
        if (delta is not (-1 or 1) || next < 0 || next >= _items.Count) throw new InvalidOperationException();
        (_items[index], _items[next]) = (_items[next], _items[index]);
        Changed = true;
    }

    public void Remove(int index)
    {
        if (_items.Count < 2 || !CanEdit(_items[index])) throw new InvalidOperationException();
        _items.RemoveAt(index);
        Changed = true;
    }

    /// <summary>Text-only exports must derive content from the document. Never treat an
    /// unsupported object as a blank field or let an imported search hint replace content.</summary>
    public static CardSet PlainProjection(CardSet set)
    {
        CardSide Project(CardSide side)
        {
            var draft = new CardSideComposition(side, set.Revision);
            if (!draft.CanFlatten) throw new NotSupportedException();
            var text = string.Join("\n", draft.Items.Select(Text));
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\u001f')) throw new NotSupportedException();
            return side with { SearchText = text };
        }
        if (set.Assets.Count > 0) throw new NotSupportedException();
        return set with { Cards = set.Cards.Where(card => !card.IsDeleted).Select(card =>
            card with { Front = Project(card.Front), Back = Project(card.Back) }).ToArray() };
    }

    public CardSide Capture()
    {
        if (!Changed && _original is not null) return _original;
        if (_items.Count == 0) throw new InvalidOperationException();
        var parts = _items.Select(Text).ToArray();
        var search = string.Join("\n", parts.Where(value => value is not null));
        var fallback = _bundle.PortableFallback;
        if (parts.Any(value => value is null))
        {
            // Preserve opaque owners' fallback and search hints. Never derive
            // document content from either hint.
            if (!string.IsNullOrEmpty(_original?.SearchText))
            {
                var previous = _original.SearchText;
                var additions = parts.Where(part => !string.IsNullOrWhiteSpace(part) && !previous.Contains(part, StringComparison.Ordinal));
                search = string.Join("\n", additions.Prepend(previous));
            }
        }
        else if (fallback.ValueKind == JsonValueKind.Object)
        {
            var updated = JsonNode.Parse(fallback.GetRawText())!.AsObject();
            updated["text"] = search;
            fallback = JsonSerializer.SerializeToElement(updated);
        }
        var result = CardHomeProductivityBridge.CaptureBundle(
            _bundle with { Objects = _items.ToArray(), PortableFallback = fallback },
            search, _original?.FontFamily, _original?.BackgroundColor);
        return result with { Extensions = _original?.Extensions };
    }
}
