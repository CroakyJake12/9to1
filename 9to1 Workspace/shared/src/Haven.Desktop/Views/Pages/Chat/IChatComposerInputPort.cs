using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Typed presentation-independent composer input port. The Chat engine depends on this
/// contract rather than a concrete control. The live composer supplies the canonical CUI
/// input without creating a parallel draft buffer.
/// </summary>
public interface IChatComposerInputPort
{
    string Text { get; set; }
    int CaretIndex { get; }
    int SelectionStart { get; }
    int SelectionLength { get; }
    string SelectedText { get; }
    bool IsFocused { get; }
    IReadOnlyList<ChatInlineChip> InlineItems => [];
    ChatInlineAnchor Insertion => new(CaretIndex, int.MaxValue);
    void RestoreInline(IReadOnlyList<ChatInlinePosition> positions) { }
    event EventHandler? FocusLeft { add { } remove { } }

    event EventHandler? TextChanged;
    event EventHandler? Invalidated;

    void PlaceCaretAtEnd(bool extendSelection = false);
    void SetSelection(int anchor, int caret);
    void ClearSelection();
    void Focus();
}

/// <summary>Operate on the mounted editor's live selection. No parallel draft buffer.</summary>
internal static class ChatComposerEditing
{
    internal static void Format(this IChatComposerInputPort input, string command)
    {
        if (input.SelectionLength <= 0) return;
        var start = input.SelectionStart;
        var text = input.Text;
        var selected = text.Substring(start, input.SelectionLength);
        var wrapped = command switch
        {
            "Bold" => $"**{selected}**",
            "Italic" => $"_{selected}_",
            "Code" => $"`{selected}`",
            "Link" => $"[{selected}](url)",
            "Quote" => $"> {selected}",
            "Bullet" => $"- {selected}",
            "Strikethrough" => $"~~{selected}~~",
            _ => selected
        };
        if (string.Equals(wrapped, selected, StringComparison.Ordinal)) return;
        input.Text = text.Remove(start, input.SelectionLength).Insert(start, wrapped);
        input.SetSelection(start, start + wrapped.Length);
    }

    /// <summary>Inserts a chosen emoji at the real caret, replacing any active selection and
    /// keeping focus in the composer input.</summary>
    internal static void InsertEmoji(this IChatComposerInputPort input, string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return;
        var text = input.Text ?? string.Empty;
        var start = Math.Clamp(input.SelectionStart, 0, text.Length);
        var length = Math.Clamp(input.SelectionLength, 0, text.Length - start);
        var next = text.Remove(start, length).Insert(start, emoji);
        input.Text = next;
        input.SetSelection(start + emoji.Length, start + emoji.Length);
        input.Focus();
    }
}
