using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Bridge between the single CUI text input and the live chip owners.
/// Offsets count plain UTF-16 units. The editor alone sees object characters.
/// An object's identity can only come from a current owner-issued chip.</summary>
internal sealed partial class CuiComposerInputPort
{
    private sealed record Slot(ChatComposerChip Chip, int Offset);
    private ChatComposerBindings? _bindings;
    private Slot[] _slots = [];
    private CuiInlineText? _document;
    private ChatInlinePosition[] _restored = [];
    private string? _restoreText;
    private (string Display, int Position)? _move;
    private Task _chipAction = Task.CompletedTask;
    internal Task ChipAction => Volatile.Read(ref _chipAction);

    internal void Bind(ChatComposerBindings bindings)
    {
        _bindings = bindings;
        bindings.Editor = this;
    }

    private void SubscribeEditor(TextBox box)
    {
        box.AddHandler(InputElement.KeyDownEvent, OnInlineKey, RoutingStrategies.Tunnel);
        box.AddHandler(InputElement.PointerPressedEvent, OnInlinePointer, RoutingStrategies.Tunnel);
        UpdateHelp(box);
    }

    private void UnsubscribeEditor(TextBox box)
    {
        box.RemoveHandler(InputElement.KeyDownEvent, OnInlineKey);
        box.RemoveHandler(InputElement.PointerPressedEvent, OnInlinePointer);
    }

    private void UpdateHelp(TextBox box) => AutomationProperties.SetHelpText(box, _slots.Length == 0 ? "" :
        "Inline items in reading order. " + string.Join(", ", _slots.Select(slot => slot.Chip.DisplayLabel)) +
        ". Move with the arrow keys. Backspace or Delete removes an item. Alt+Shift+Enter opens the preceding item when available.");

    private static CuiInlineText? Layout(string text, Slot[] slots) => slots.Length == 0 ? null :
        new CuiInlineText(text, slots.Select(slot =>
            new CuiInlinePill(slot.Offset, slot.Chip.DisplayLabel, slot.Chip.Icon)).ToArray(),
            static (key, ink) => NineToOne.Web.BrowserCanonicalIcons.DrawCatalogIcon(key, ink), editable: true);

    private void SetLayout(string text, Slot[] slots)
    {
        if ((_document?.Plain == text || slots.Length == 0) && _slots.SequenceEqual(slots)) return;
        var namesChanged = !_slots.Select(s => s.Chip).SequenceEqual(slots.Select(s => s.Chip));
        _document = Layout(text, slots);
        _slots = slots;
        if (namesChanged && _attached is { } box) UpdateHelp(box);
    }

    private int Logical(int position) => _document?.PlainPosition(position) ?? position;
    private int Visual(int position) => _document?.DisplayPosition(position) ?? position;

    private string PlainText(TextBox box)
    {
        var raw = box.Text ?? string.Empty;
        if (_document is { } doc && raw == doc.Display) return doc.Plain;
        // During a host refresh the new layout can precede the native assignment.
        var prior = CuiFormattedTextInput.GetInline(box);
        return prior?.Display == raw ? prior.Plain : raw;
    }

    public ChatInlineAnchor Insertion
    {
        get
        {
            var offset = CaretIndex;
            var before = _document?.DisplayPosition(offset, afterPills: false) ?? offset;
            return new(offset, Math.Max(0, (_attached?.CaretIndex ?? offset) - before));
        }
    }

    public void RestoreInline(IReadOnlyList<ChatInlinePosition> positions) => RestoreInline(positions, Text);

    private void RestoreInline(IReadOnlyList<ChatInlinePosition> positions, string text)
    {
        if (_released || _withdrawn) return;
        _move = null;
        _restoreText = text;
        _restored = positions.Where(p => p is not null && p.IsValidFor(text))
            .DistinctBy(p => p.Key).OrderBy(p => p.Offset).ToArray();
        // The live catalogue can arrive in stages. The first intersection
        // belongs to this draft even for an ID repeated in the prior chat.
        _resetPositions = true;
    }

    private bool _resetPositions;
    private static string ChipKey(ChatComposerChip chip) => ChatInlinePosition.FromChip(chip.Id, 0)?.Key ?? chip.Id;

    public IReadOnlyList<ChatInlineChip> InlineItems
    {
        get
        {
            var result = new List<ChatInlineChip>(_slots.Length);
            foreach (var slot in _slots)
                if (ChatInlinePosition.FromChip(slot.Chip.Id, slot.Offset) is { } position)
                    result.Add(new(position, slot.Chip.DisplayLabel, slot.Chip.Icon));
            return result;
        }
    }

    // No edge of the application is allowed to reconstruct an action from a
    // draft offset. Intersect saved positions with the current chips by ID.
    internal object Project(string plain, IReadOnlyList<ChatComposerChip> chips)
    {
        if (_released || _withdrawn) return (object?)_document ?? plain;
        if (_bindings?.Source.InlinePositions is { } positions &&
            !positions.SequenceEqual(InlineItems.Select(item => item.Position)))
            RestoreInline(positions, plain);
        if (!_resetPositions && _slots.Length == 0 && chips.Count == 0) return plain;
        if (_document is { } before && before.Plain != plain && !_resetPositions)
            RebasePlain(before.Plain, plain);
        var index = chips.DistinctBy(ChipKey).ToDictionary(ChipKey);
        var previous = _document;
        var caret = _attached?.CaretIndex ?? plain.Length;
        var offset = ChatInlinePosition.Boundary(plain, Logical(caret));
        var next = new List<Slot>(chips.Count);
        var insert = 0;
        if (!_resetPositions)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (!index.Remove(ChipKey(slot.Chip), out var current)) continue;
                next.Add(new(current, slot.Offset));
                if (previous!.DisplayIndex(i) < caret) insert++;
            }
        }

        var restoring = _resetPositions;
        _resetPositions = false;
        if (_restored.Length != 0)
        {
            if (_restoreText != plain)
                _restored = ChatInlinePosition.Rebase(_restored, _restoreText ?? plain, plain);
            _restoreText = plain;
            foreach (var item in _restored)
            {
                if (!index.Remove(item.Key, out var current)) continue;
                next.Add(new(current, item.Offset));
                restoring = true;
            }
            if (restoring)
            {
                var order = _restored.Select((p, i) => (p.Key, i)).ToDictionary(p => p.Key, p => p.i);
                next = next.OrderBy(p => p.Offset).ThenBy(p => order.GetValueOrDefault(ChipKey(p.Chip), int.MaxValue)).ToList();
                if (_restored.All(item => next.Any(p => ChipKey(p.Chip) == item.Key))) _restored = [];
            }
        }
        if (restoring) { offset = plain.Length; insert = next.Count; }
        var added = index.Count > 0;
        foreach (var chip in index.Values) next.Insert(insert++, new(chip, offset));
        var prior = _slots;
        SetLayout(plain, next.ToArray());
        var display = _document?.Display ?? plain;
        if (_attached is { } box && box.Text != display)
        {
            if (restoring)
            {
                var placed = next.FindLastIndex(slot => prior.All(old => old.Chip.Id != slot.Chip.Id));
                var position = display.Length;
                if ((previous?.Plain ?? box.Text) == plain)
                {
                    if (placed >= 0) position = next[placed].Offset + placed + 1;
                    else if (previous is not null)
                    {
                        var retained = prior.Where((slot, i) => previous.DisplayIndex(i) < caret &&
                            next.Any(current => current.Chip.Id == slot.Chip.Id)).Count();
                        position = previous.PlainPosition(caret) + retained;
                    }
                }
                _move = (display, position);
            }
            else if (previous?.Plain == plain || added && previous is null) _move = (display, offset + insert);
        }
        return (object?)_document ?? plain;
    }

    private void ApplyCaret(TextBox box)
    {
        if (_move is not { } move) return;
        _move = null;
        if (box.Text == move.Display) Move(box, move.Position);
    }

    private static void Move(TextBox box, int position)
    {
        position = Math.Clamp(position, 0, box.Text?.Length ?? 0);
        box.CaretIndex = position;
        box.SelectionStart = box.SelectionEnd = position;
    }

    // Plain formatting, emoji, @ consumption and restoration use the same
    // mounted box. They never accidentally delete an item or send its marker.
    internal bool WritingPlain { get; private set; }
    private void WritePlain(TextBox box, string plain)
    {
        if (PlainText(box) == plain) return;
        if (_document is { } old) RebasePlain(old.Plain, plain);
        CuiFormattedTextInput.SetInline(box, _document);
        var writing = WritingPlain;
        WritingPlain = true;
        try { box.Text = _document?.Display ?? plain; }
        finally { WritingPlain = writing; }
    }

    private void RebasePlain(string before, string after)
    {
        var adjust = ChatInlinePosition.RebaseOffsets(before, after);
        SetLayout(after, _slots.Select(s => s with { Offset = adjust(s.Offset) }).ToArray());
    }

    internal string AcceptEditorText(string raw, out ChatComposerChip[] removed)
    {
        removed = [];
        if (_document is not { } prior) return raw;
        if (raw == prior.Display) return prior.Plain;
        var prefix = 0;
        var old = prior.Display;
        while (prefix < raw.Length && prefix < old.Length && old[prefix] == raw[prefix]) prefix++;
        var end = old.Length;
        var after = raw.Length;
        while (end > prefix && after > prefix && raw[after - 1] == old[end - 1]) { end--; after--; }

        var plain = new StringBuilder(raw.Length);
        var next = new List<Slot>(_slots.Length);
        var cut = new List<ChatComposerChip>();
        var start = 0;
        for (var i = 0; i < _slots.Length; i++)
        {
            var at = prior.DisplayIndex(i);
            if (at >= prefix && at < end) { cut.Add(_slots[i].Chip); continue; }
            if (at >= end) at += after - end;
            plain.Append(raw, start, at - start);
            next.Add(_slots[i] with { Offset = plain.Length });
            start = at + 1;
        }
        var text = plain.Append(raw, start, raw.Length - start).ToString();
        removed = cut.ToArray();
        SetLayout(text, next.ToArray());
        return text;
    }

    private bool CurrentEditor(TextBox box) => !_withdrawn && !_released && ReferenceEquals(box, _attached) &&
        box.IsEffectivelyEnabled && _document?.Display == box.Text && _bindings?.CanEditItems == true;

    private void OnInlineKey(object? sender, KeyEventArgs args)
    {
        if (_document is not { } doc || sender is not TextBox box || !CurrentEditor(box) ||
            args.Handled || box.SelectionStart != box.SelectionEnd) return;
        var open = args.Key == Key.Enter && args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift);
        if (!open && (args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Back or Key.Delete or Key.Left or Key.Right))) return;
        var back = args.Key is Key.Back or Key.Left || open;
        var at = box.CaretIndex - (back ? 1 : 0);
        for (var i = 0; i < _slots.Length; i++)
        {
            if (at != doc.DisplayIndex(i)) continue;
            if (open && !_slots[i].Chip.Invokable) return;
            args.Handled = true;
            if (args.Key is Key.Left or Key.Right) Move(box, box.CaretIndex + (back ? -1 : 1));
            else ActOnChips([_slots[i].Chip], open);
            return;
        }
    }

    private void OnInlinePointer(object? sender, PointerPressedEventArgs args)
    {
        if (_document is null || sender is not TextBox box || !CurrentEditor(box) || args.Handled ||
            !args.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
        var presenter = box.GetVisualDescendants().OfType<CuiFormattedTextPresenter>().FirstOrDefault();
        if (presenter is null || !ReferenceEquals(presenter.Inline, _document) ||
            !presenter.TryHitPill(args.GetPosition(presenter), out var index, out var remove)) return;
        var chip = _slots[index].Chip;
        if (!remove && !chip.Invokable) return;
        args.Handled = true;
        ActOnChips([chip], !remove);
    }

    internal void ActOnChips(ChatComposerChip[] chips, bool open = false)
    {
        if (_bindings is not { CanEditItems: true } bindings || _withdrawn || _released || chips.Length == 0) return;
        var identity = bindings.Source.ActionIdentity;
        var previous = ChipAction;
        var start = new TaskCompletionSource();
        Volatile.Write(ref _chipAction, SettleAsync());
        start.SetResult();

        async Task SettleAsync()
        {
            await start.Task;
            await previous;
            try
            {
                foreach (var chip in chips)
                {
                    if (_withdrawn || _released || !bindings.CanEditItems ||
                        !Equals(identity, bindings.Source.ActionIdentity) || !bindings.Source.Chips.Contains(chip)) break;
                    await bindings.DispatchAsync(open ? "composer.invoke-chip" : "composer.remove-chip", chip.Id);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                if (!_withdrawn && !_released && Equals(identity, bindings.Source.ActionIdentity))
                    bindings.FileNotice("This item couldn’t be changed. Check the current draft and try again.");
            }
            finally
            {
                if (!_withdrawn && !_released) bindings.Refresh();
            }
        }
    }
}
