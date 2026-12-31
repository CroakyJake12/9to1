using Avalonia.Input;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

public sealed partial class WritePage
{
    private void OnDocumentContext(object? sender, ContextRequestedEventArgs args)
    {
        if (!CanPublishOriginal || args.Handled || _route.Document is null) return;
        HavenPoint? point = args.TryGetPosition(Scene, out var p) ? new(p.X, p.Y) : null;
        args.Handled = _route.OpenDocumentContext(point, () => Scene.FocusElement(_route.DocumentSurface));
    }
}

internal sealed partial class WriteDocumentSurface
{
    internal bool ContextAt(HavenPoint? pointer, out HavenPoint point, out WriteProofMark? mark,
        out WriteLinkRange? link)
    {
        point = default;
        mark = null;
        link = null;
        if (_editor is null || _retiring) return false;
        BuildLayout();
        var position = _editor.DocumentCaret;
        if (pointer is { } press)
        {
            var local = new HavenPoint(press.X - Bounds.X, press.Y - Bounds.Y);
            var target = HitTableCell(local)?.Block ?? _layouts.LastOrDefault(layout =>
                layout.Block.Kind == NotesBlockKind.Shape && DisplayRectLocal(layout).Contains(local))?.Block;
            if (target is not null)
            {
                if (target.Id != _editor.SelectedBlockId)
                {
                    _editor.SelectBlock(target.Id);
                    _activeTableCellId = null;
                    _tableCellSelection = null;
                    _pointerSelecting = false;
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                    Invalidate();
                }
                point = press;
                return true;
            }
            if (HitTextPosition(local) is not { } hit) return false;
            position = hit;
            point = press;
        }
        else
        {
            if (!State.HasFlag(HavenElementState.Focused)) return false;
            var layout = _layouts.FirstOrDefault(l => l.Block.Id == _editor.SelectedBlockId)
                ?? _layouts.FirstOrDefault(l => l.Block.Id == position.BlockId);
            if (layout?.Block.Kind is NotesBlockKind.Table or NotesBlockKind.Shape)
            {
                point = new(Bounds.X + layout.ContentRect.X, Bounds.Y + layout.ContentRect.Y);
                return true;
            }
            if (layout?.Paragraph is not { } paragraph) return false;
            var caret = paragraph.CaretRect(position.Offset);
            point = new(Bounds.X + layout.ContentRect.X + caret.X, Bounds.Y + layout.ContentRect.Y + caret.Bottom);
        }

        var block = _editor.TextBlocks().FirstOrDefault(b => b.Id == position.BlockId);
        if (block is null) return false;
        link = _editor.LinkAt(position);
        mark = ProofMarks(block, TextOf(block)).FirstOrDefault(m => position.Offset >= m.Start && position.Offset <= m.End);
        if (_editor.SelectionForBlock(block.Id) is not { } range || position.Offset < range.Start || position.Offset > range.End)
        {
            _activeTableCellId = null;
            _tableCellSelection = null;
            _editor.SetDocumentCaret(block.Id, position.Offset);
            if (link == null && mark is { } issue)
            {
                _editor.SetDocumentCaret(block.Id, issue.Start);
                _editor.SetDocumentCaret(block.Id, issue.End, true);
            }
            _pointerSelecting = false;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }
        return true;
    }
}

internal sealed partial class WordWriteHavenScene
{
    internal bool OpenDocumentContext(HavenPoint? pointer, Action focus)
    {
        if (_editor is null || _formLayer is not null) return false;
        if (pointer is { } point && !ReferenceEquals(new HavenInputRouter(Root).HitTest(point), DocumentSurface)) return false;
        bool shown = false;
        OwnOriginalCallback(() =>
        {
            DismissPopup();
            if (!DocumentSurface.ContextAt(pointer, out var at, out var mark, out var link)) return;
            focus();
            var target = DocumentSurface.GetTarget();
            if (target is null) return;
            var actions = new List<PopupMenuItem>();
            var groups = new List<(int Index, string Title)>();
            void Group(string title, int start)
            {
                if (actions.Count > start) groups.Add((start, title));
            }
            void Add(string label, Action invoke, string icon = "") =>
                actions.Add(new(label, () => OwnOriginalCallback(() =>
                {
                    if (target == DocumentSurface.GetTarget()) invoke();
                    else SetStatus("The selection changed. Open the menu again.");
                }), IconKey: icon));
            var groupStart = actions.Count;
            if (link != null)
            {
                if (WriteDocumentEditor.SafeLink(link.Destination) is { } address)
                    Add("Copy link address", () => ClipboardTextRequested?.Invoke(address), "copy");
                if (target.Formatted && !_hostReadOnly)
                {
                    Add("Edit link", () =>
                    {
                        if (target.Editor.SelectLink(link)) OpenLinkForm();
                    }, "link");
                    Add("Remove link", () =>
                    {
                        if (!target.Editor.SelectLink(link)) return;
                        target.Editor.SetLink(null);
                        DocumentSurface.RefreshAfterEdit();
                        SetStatus("Link removed.");
                    });
                }
            }
            else if (target.Formatted && !_hostReadOnly && DocumentSurface.SelectedText.Length > 0)
                Add("Insert link", OpenLinkForm, "link");
            Group("Link", groupStart);
            groupStart = actions.Count;
            if (mark is not null && !target.Frozen)
            {
                foreach (var replacement in mark.Choices(_spellChecker))
                    Add(CorrectionLabel(replacement), () => ApplyCorrection(mark, replacement));
                if (mark.Spelling && !_hostReadOnly)
                {
                    Add("Ignore in this document", () =>
                    {
                        DocumentSurface.IgnoreWord(mark.Original);
                        RebuildRightPane();
                    });
                    Add("Add to dictionary", () => RememberWord(mark.Original));
                }
            }
            Group("Spelling and grammar", groupStart);
            groupStart = actions.Count;
            if (target.Editor.SelectedBlock is { Kind: NotesBlockKind.Table or NotesBlockKind.Shape } selected)
                Add(selected.Kind == NotesBlockKind.Table ? "Copy table" : "Copy shape",
                    () => DocumentSurface.RequestClipboard(WriteClipboardCommand.CopyBlock), "copy");
            if (DocumentSurface.SelectedText.Length > 0)
            {
                if (!target.Frozen) Add("Cut", () => DocumentSurface.RequestClipboard(WriteClipboardCommand.Cut), "cut");
                Add("Copy", () => DocumentSurface.RequestClipboard(WriteClipboardCommand.Copy), "copy");
            }
            if (!target.Frozen)
            {
                Add("Paste", () => DocumentSurface.RequestClipboard(WriteClipboardCommand.Paste), "paste");
                if (target.Formatted) Add("Paste as plain text", () => DocumentSurface.RequestClipboard(WriteClipboardCommand.PasteText));
            }
            Group("Clipboard", groupStart);
            groupStart = actions.Count;
            if (!_hostReadOnly) Add("Comment", () => OpenReview("Comments"), "chat");
            Add("Select all", () => { _editor.SelectAllDocumentText(); DocumentSurface.RefreshAfterEdit(); });
            Add("Proofread", () => OpenReview("Proofread"), "check");
            Group("Document", groupStart);

            var menu = new PopupMenu(DocumentSurface, Root, actions, 236, "Text actions", .86) { Name = "Write.Document.Context" };
            var rows = menu.Card.Children.ToArray();
            foreach (var row in rows) menu.Card.Remove(row);
            for (var i = 0; i < rows.Length; i++)
            {
                foreach (var group in groups.Where(value => value.Index == i))
                {
                    var heading = Caption(group.Title);
                    heading.SetValue(HavenProperties.Margin, HavenThickness.Parse("8px 12px 2px 12px"));
                    heading.SetValue(HavenProperties.FontWeight, 650);
                    menu.Card.Add(heading);
                }
                menu.Card.Add(rows[i]);
            }
            var height = menu.NaturalHeight(actions.Count) + groups.Count * 27;
            var left = Math.Clamp(at.X - Root.Bounds.X + 2, 6, Math.Max(6, Root.Bounds.Width - 242));
            var y = at.Y - Root.Bounds.Y;
            var top = y + height + 12 <= Root.Bounds.Height ? y + 6 : y - height - 6;
            top = Math.Clamp(top, 6, Math.Max(6, Root.Bounds.Height - height - 6));
            menu.Card.SetValue(HavenProperties.Left, HavenLength.Px(left));
            menu.Card.SetValue(HavenProperties.Top, HavenLength.Px(top));
            menu.Card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Max(80, Root.Bounds.Height - top - 6)));
            menu.Dismissed += (_, _) =>
            {
                if (!ReferenceEquals(_openPopup, menu)) return;
                _openPopup = null;
                focus();
            };
            _openPopup = menu;
            Root.Add(menu);
            shown = true;
        });
        return shown;
    }

    private static string CorrectionLabel(string replacement) =>
        replacement.Length == 0 ? "Remove repeated word" : $"Use “{replacement}”";

    private void ApplyCorrection(WriteProofMark mark, string replacement)
    {
        if (_hostReadOnly || _editor?.Correct(mark, replacement) != true)
        {
            SetStatus("This text changed or is read-only. Check the passage again.");
            return;
        }
        DocumentSurface.RefreshAfterEdit();
        if (_editMode == WriteEditMode.Suggest) OpenReview("Suggestions");
        SetStatus(_editMode == WriteEditMode.Suggest ? "Proposed a correction." : "Corrected text. Undo to restore.");
    }

    private void RememberWord(string word)
    {
        if (_hostReadOnly || _spellChecker is null) return;
        try
        {
            _spellChecker.AddToUserDictionary(word);
            DocumentSurface.SetSpellChecker(_spellChecker);
            RebuildRightPane();
            SetStatus($"“{word}” is in your dictionary.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus("Couldn't save your dictionary. The word is unchanged.");
        }
    }
}
