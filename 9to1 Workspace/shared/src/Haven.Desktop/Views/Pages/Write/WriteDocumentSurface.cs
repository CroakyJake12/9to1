using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Retained, document-first Write editing surface. The document is the interaction target; blocks are layout data, not controls.</summary>
internal sealed partial class WriteDocumentSurface : HavenElement, IHavenDrawCommandSource, IHavenPointerInputTarget, IHavenKeyboardInputTarget, IHavenTextInputTarget, IHavenClipboardInputTarget
{
    private readonly List<BlockLayout> _layouts = [];
    private readonly List<HavenRect> _pages = [];
    private WriteDocumentEditor? _editor;
    private bool _pointerSelecting;
    private double _userZoom = 1;
    private double _paperScale = 1;
    private double _zoom => _userZoom * _paperScale;
    private HavenBrush? _workspaceForeground;
    private bool _readOnly;
    private bool _frozen;
    private bool _suggesting;
    private bool _workspaceLayoutLocked;

    private readonly Action<Action>? _originalCallbackOwner;
    private bool _retiring;
    private bool _layoutSyncPosted;
    private double? _pendingHeight;
    private double? _pendingViewportWidth;
    private (int Page, int Count) _lastPagination;
    private bool _pageStatusPending;
    internal event Action? PaginationChanged;

    public WriteDocumentSurface(Action<Action>? originalCallbackOwner = null)
    {
        _originalCallbackOwner = originalCallbackOwner;
        Name = "Write.Document.Surface";
        Accessibility.Role = HavenAccessibleRole.Input;
        Accessibility.Focusable = true;
        Accessibility.AccessibleName = "Document editor";
        Accessibility.Description = "Edit the document directly. Drag to select text across paragraphs.";
        SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SetValue(HavenProperties.MinHeight, HavenLength.Px(900));
        SetValue(HavenProperties.Background, "Transparent");
    }

    internal Func<Guid, bool>? SharedInkIsMounted { get; set; }

    private IWriteSpellChecker? _spellChecker;
    private readonly HashSet<string> _ignoredWords = new(StringComparer.OrdinalIgnoreCase);
    internal bool ShowProofMark(WriteProofMark mark) => !mark.Spelling || !_ignoredWords.Contains(mark.Original);
    internal void IgnoreWord(string word)
    {
        _ignoredWords.Add(word);
        _spellCache.Clear();
        Invalidate();
    }
    private readonly Dictionary<Guid, (string Text, string? Language, WriteProofMark[] Issues)> _spellCache = [];

    internal void SetSpellChecker(IWriteSpellChecker? checker)
    {
        _spellChecker = checker;
        _spellCache.Clear();
        InvalidateDocument();
    }

    private WriteProofMark[] ProofMarks(NotesBlock block, string text)
    {
        var language = _editor?.Document.Language;
        if (_spellCache.TryGetValue(block.Id, out var cached) && cached.Text == text && cached.Language == language)
            return cached.Issues;
        var issues = WriteProofreader.Inspect(block, text, language, _spellChecker).Where(ShowProofMark).ToArray();
        _spellCache[block.Id] = (text, language, issues);
        return issues;
    }

    public event EventHandler? SelectionChanged;
    public double Zoom => _userZoom;
    public string SelectedText => SelectedTableText ?? _editor?.SelectedDocumentText ?? string.Empty;

    /// <summary>Opt-in seamless shared-object presentation. This never changes stored page setup.</summary>
    public void SetWorkspaceAppearance(HavenBrush? foreground)
    {
        _workspaceForeground = foreground;
        SetValue(HavenProperties.MinHeight, HavenLength.Px(foreground is null ? 900 : 320));
        Accessibility.AccessibleName = foreground is null ? "Document editor" : "Board page editor";
        InvalidateDocument();
    }

    /// <summary>
    /// Raised when Suggest mode cannot safely record a typed operation
    /// (paragraph splits, in-table edits): the host explains the limitation
    /// instead of the keystroke silently doing nothing (s8.B.b.i.5).
    /// </summary>
    public event Action<string>? InputLimitation;
    /// <summary>When true, Tab/Shift+Tab move focus instead of indenting (set while a form is open so its fields are keyboard-reachable past the surface).</summary>
    internal bool KeyboardNavigationSuspended { get; set; }

    public event EventHandler? SaveShortcutRequested;
    public event EventHandler? FindShortcutRequested;
    /// <summary>Raised on double-click in a page header/footer band (s8.B.b.ii.9): section id + isHeader.</summary>
    public event Action<Guid, bool>? HeaderFooterEditRequested;

    /// <summary>Raised with the surface width when layout width actually changes; the scene uses it for compact-drawer breakpoints (s8.B.b.i.6).</summary>
    public event Action<double>? ViewportWidthChanged;
    private double _lastReportedWidth;

    public void SetReadOnly(bool readOnly)
    {
        if (_readOnly == readOnly && _frozen == readOnly && !_suggesting) return;
        _readOnly = readOnly; _frozen = readOnly; _suggesting = false; _pointerSelecting = false;
    }

    /// <summary>
    /// Mode-aware input gate (s8.B.b.i.5): View and host-imposed read-only freeze
    /// all input; Suggest keeps text input alive so the editor records typed
    /// proposals, while direct-edit specials (object drag, table-cell edits)
    /// stay gated by the editor's own mode checks as defence in depth.
    /// </summary>
    public void SetInputMode(WriteEditingMode mode, bool hostReadOnly)
    {
        var frozen = hostReadOnly || mode == WriteEditingMode.View;
        var suggesting = !hostReadOnly && mode == WriteEditingMode.Suggest;
        if (_frozen == frozen && _suggesting == suggesting && _readOnly == (frozen || suggesting)) return;
        _frozen = frozen; _suggesting = suggesting; _readOnly = frozen || suggesting; _pointerSelecting = false;
        Accessibility.Description = frozen
            ? "Document editor, read-only. Select and copy text to read."
            : suggesting
                ? "Document editor, Suggest mode. Typing records proposals for review; nothing is applied until accepted."
                : "Document editor. Select text, table cells, images or shapes to edit them directly.";
        Invalidate();
    }
    public void SetWorkspaceLayoutLocked(bool locked) { _workspaceLayoutLocked = locked; Invalidate(); }

    public void SetEditor(WriteDocumentEditor editor)
    {
        if (!ReferenceEquals(editor, _editor)) { _spellCache.Clear(); _ignoredWords.Clear(); }
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        Accessibility.Description = $"Document editor. {editor.Statistics.Words} words.";
        InvalidateDocument();
    }

    /// <summary>Zooms so the authored page width fits the viewport width (s8.B.b.ii.6).</summary>
    public void ZoomToFitWidth()
    {
        if (_editor is null || Bounds.Width <= 1) return;
        var pageWidth = Math.Max(72, _editor.Document.PageSetup.WidthPoints) * (96d / 72d);
        var spread = _editor.View == WriteDocumentView.Book ? 2 * pageWidth + 26 : pageWidth;
        SetZoom(Math.Clamp((Bounds.Width - 24) / Math.Max(1, spread * _paperScale), .5, 2.5));
    }

    /// <summary>Zooms so an authored page fits a typical 900px-tall reading viewport (s8.B.b.ii.6).</summary>
    public void ZoomToFitPage()
    {
        if (_editor is null) return;
        var pageHeight = Math.Max(72, _editor.Document.PageSetup.HeightPoints) * (96d / 72d) * _paperScale;
        SetZoom(Math.Clamp(820 / pageHeight, .5, 2.5));
    }

    public void SetZoom(double zoom)
    {
        var next = Math.Clamp(zoom, .5, 2.5);
        if (Math.Abs(next - _userZoom) < .001) return;
        _userZoom = next;
        InvalidateDocument();
    }

    public void InvalidateDocument()
    {
        BuildLayout();
        Invalidate();
    }

    public bool PointerPressed(HavenPointerInput input) => OwnOriginalInput(() => PointerPressedCore(input));
    private bool PointerPressedCore(HavenPointerInput input)
    {
        if (_editor is null) return false;
        BuildLayout();
        if (!_readOnly && input.ClickCount >= 2 && TryHeaderFooterAt(input.LocalPosition, out var headerSectionId, out var isHeader))
        {
            HeaderFooterEditRequested?.Invoke(headerSectionId, isHeader);
            return true;
        }
        if (!_readOnly && (_workspaceForeground is null || !_workspaceLayoutLocked || HitTableCell(input.LocalPosition) is not null)
            && TryPointerPressSpecial(input)) return true;
        if (HitTextPosition(input.LocalPosition) is { } position)
        {
            _activeTableCellId = null;
            _tableCellSelection = null;
            var extend = input.Modifiers.HasFlag(HavenKeyModifiers.Shift);
            if (input.ClickCount >= 2 && !extend)
            {
                var layout = _layouts.First(item => item.Block.Id == position.BlockId);
                var paragraph = layout.Paragraph!;
                var point = new HavenPoint(input.LocalPosition.X - layout.ContentRect.X, input.LocalPosition.Y - layout.ContentRect.Y);
                var (start, end) = input.ClickCount >= 3 ? (0, paragraph.Text.Length) : paragraph.WordAt(point);
                _editor.SetDocumentCaret(position.BlockId, start);
                _editor.SetDocumentCaret(position.BlockId, end, extendSelection: true);
                _pointerSelecting = false;
            }
            else
            {
                _editor.SetDocumentCaret(position.BlockId, position.Offset, extend);
                _pointerSelecting = true;
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            return true;
        }
        if (_layouts.LastOrDefault(layout => layout.Rect.Contains(input.LocalPosition)) is { } blockLayout
            && !IsTextBlock(blockLayout.Block))
        {
            _activeTableCellId = null;
            _tableCellSelection = null;
            _editor.SelectBlock(blockLayout.Block.Id);
            _pointerSelecting = false;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            return true;
        }
        // Clicks below/above text (or in a text block's padding) collapse the
        // selection to the nearest caret, matching drag behaviour. Returning
        // false here previously retained a SelectAll selection, so the next
        // typed character replaced the whole document.
        if (HitTextPosition(input.LocalPosition, nearest: true) is { } nearestPosition)
        {
            _activeTableCellId = null;
            _tableCellSelection = null;
            _editor.SetDocumentCaret(nearestPosition.BlockId, nearestPosition.Offset, input.Modifiers.HasFlag(HavenKeyModifiers.Shift));
            _pointerSelecting = true;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            return true;
        }
        return false;
    }

    public bool PointerMoved(HavenPointerInput input) => OwnOriginalInput(() => PointerMovedCore(input));
    private bool PointerMovedCore(HavenPointerInput input)
    {
        if (_editor is null) return false;
        if (!_readOnly && TryPointerMoveSpecial(input)) return true;
        if (!_pointerSelecting) return false;
        BuildLayout();
        if (HitTextPosition(input.LocalPosition, nearest: true) is not { } position) return false;
        _editor.SetDocumentCaret(position.BlockId, position.Offset, extendSelection: true);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
        return true;
    }

    public bool PointerReleased(HavenPointerInput input) => OwnOriginalInput(() => PointerReleasedCore(input));
    private bool PointerReleasedCore(HavenPointerInput input)
    {
        if (!_readOnly && TryPointerReleaseSpecial(input)) return true;
        if (!_pointerSelecting) return false;
        _pointerSelecting = false;
        if (_editor is not null && HitTextPosition(input.LocalPosition, nearest: true) is { } position)
            _editor.SetDocumentCaret(position.BlockId, position.Offset, extendSelection: true);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
        return true;
    }

    public bool TextInput(string? text) => OwnOriginalInput(() => TextInputCore(text));
    private bool TextInputCore(string? text)
    {
        if (_frozen) return false;
        if (_suggesting && ActiveTableCell() is not null)
        {
            InputLimitation?.Invoke("Table cells can't be suggested yet. Switch to Edit mode to change this cell, or leave Suggest mode and propose the change as text.");
            return true;
        }
        if (TryTableTextInput(text)) return true;
        if (_editor?.SelectedBlock is { } selected && !IsTextBlock(selected))
        {
            InputLimitation?.Invoke("Select a paragraph or a table cell to type.");
            return true;
        }
        if (text == " " && _editor?.TryHeadingShortcut() == true) { RefreshAfterEdit(); return true; }
        if (_editor?.InsertDocumentText(text) != true)
        {
            if (_suggesting && text is not null && text.Contains('\n'))
                InputLimitation?.Invoke("Suggest can't create a new paragraph yet. Edit within the paragraph, or switch to Edit mode to split it.");
            return false;
        }
        InvalidateDocument();
        return true;
    }

    public bool KeyDown(HavenKey key, HavenInputModifiers modifiers) => OwnOriginalInput(() => KeyDownCore(key, modifiers));
    private bool KeyDownCore(HavenKey key, HavenInputModifiers modifiers)
    {
        if (_editor is null) return false;
        if (modifiers.Meta) modifiers = modifiers with { Control = true };
        if (modifiers.Control && !modifiers.Alt)
        {
            if (key == HavenKey.C) return RequestClipboard(WriteClipboardCommand.Copy);
            if (key == HavenKey.X) return RequestClipboard(WriteClipboardCommand.Cut);
            if (key == HavenKey.V) return RequestClipboard(modifiers.Shift ? WriteClipboardCommand.PasteText : WriteClipboardCommand.Paste);
        }
        if (_frozen && !(modifiers.Control && key is HavenKey.A or HavenKey.F) &&
            key is not (HavenKey.Left or HavenKey.Right or HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End)) return false;
        if (_suggesting && ActiveTableCell() is not null && key is HavenKey.Backspace or HavenKey.Delete or HavenKey.Enter)
        {
            InputLimitation?.Invoke("Table cells can't be suggested yet. Switch to Edit mode to change this cell.");
            return true;
        }
        if (TryTableKeyDown(key, modifiers)) return true;
        if (_editor.SelectedBlock is { } selected && !IsTextBlock(selected) &&
            key is HavenKey.Backspace or HavenKey.Delete or HavenKey.Enter)
        {
            if (key == HavenKey.Enter && selected.Table?.Rows.FirstOrDefault()?.Cells.FirstOrDefault() is { } first)
            {
                _editor.SelectTableCell(selected.Id, first.Id);
                _activeTableCellId = first.Id;
                _tableCellSelection = null;
                _tableCellCaret = 0;
                RefreshAfterEdit();
            }
            else if (key == HavenKey.Delete && _activeTableCellId is null && !modifiers.Control &&
                !_suggesting && _editor.DeleteSelected()) FinishBlockPaste();
            return true;
        }
        if (modifiers.Control)
        {
            if (key == HavenKey.A) { _editor.SelectAllDocumentText(); SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true; }
            if (!modifiers.Alt && key is HavenKey.B or HavenKey.I or HavenKey.U)
            {
                if (ActiveTableCell() is not null) { InputLimitation?.Invoke("Cell text uses the table style."); return true; }
                _editor.ToggleSelectionCharacter(key switch
                {
                    HavenKey.B => WriteCharacterFormat.Bold,
                    HavenKey.I => WriteCharacterFormat.Italic,
                    _ => WriteCharacterFormat.Underline
                });
                RefreshAfterEdit();
                return true;
            }
            if (key is HavenKey.Z or HavenKey.Y)
            {
                if (key == HavenKey.Y || modifiers.Shift ? _editor.Redo() : _editor.Undo()) RefreshAfterEdit();
                return true;
            }
            if (key == HavenKey.S) { SaveShortcutRequested?.Invoke(this, EventArgs.Empty); return true; }
            if (key == HavenKey.F) { FindShortcutRequested?.Invoke(this, EventArgs.Empty); return true; }
            if (key == HavenKey.Home) { _editor.MoveDocumentCaretToDocumentBoundary(false, modifiers.Shift); SelectionChanged?.Invoke(this, EventArgs.Empty); InvalidateDocument(); return true; }
            if (key == HavenKey.End) { _editor.MoveDocumentCaretToDocumentBoundary(true, modifiers.Shift); SelectionChanged?.Invoke(this, EventArgs.Empty); InvalidateDocument(); return true; }
        }
        switch (key)
        {
            case HavenKey.Left: if (_editor.MoveDocumentCaret(-1, modifiers.Shift)) { SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true; } break;
            case HavenKey.Right: if (_editor.MoveDocumentCaret(1, modifiers.Shift)) { SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true; } break;
            case HavenKey.Up: if (MoveVertical(-1, modifiers.Shift)) return true; break;
            case HavenKey.Down: if (MoveVertical(1, modifiers.Shift)) return true; break;
            case HavenKey.Home: _editor.MoveDocumentCaretToBoundary(false, modifiers.Shift); SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true;
            case HavenKey.End: _editor.MoveDocumentCaretToBoundary(true, modifiers.Shift); SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true;
            case HavenKey.Backspace: if (_editor.BackspaceDocument()) { InvalidateDocument(); return true; } break;
            case HavenKey.Delete: if (_editor.DeleteForwardDocument()) { InvalidateDocument(); return true; } break;
            case HavenKey.Enter:
                if (_editor.InsertDocumentText("\n")) { RefreshAfterEdit(); return true; }
                if (_suggesting)
                {
                    InputLimitation?.Invoke("Suggest can't create a new paragraph yet. Edit within the paragraph, or switch to Edit mode to split it.");
                    return true;
                }
                break;
            case HavenKey.Tab:
                if (KeyboardNavigationSuspended) return false;
                if (_editor.SelectedBlock is { } block)
                {
                    var next = Math.Max(0, block.Paragraph.IndentLeft + (modifiers.Shift ? -24 : 24));
                    _editor.SetLeftIndent(next);
                    InvalidateDocument();
                    return true;
                }
                break;
        }
        return false;
    }

    bool IHavenKeyboardInputTarget.KeyDown(HavenKeyInput input) => KeyDown(input.Key, ToInputModifiers(input));

    bool IHavenKeyboardInputTarget.KeyUp(HavenKeyInput input) => KeyUp(input.Key);

    public string? Copy() => string.IsNullOrEmpty(SelectedText) ? null : SelectedText;

    public string? Cut() => OwnOriginalInput(CutCore);
    private string? CutCore()
    {
        var selected = Copy();
        if (selected is not null) DeleteSelection();
        return selected;
    }

    public bool Paste(string? text) => OwnOriginalInput(() =>
    {
        if (_frozen || string.IsNullOrEmpty(text)) return false;
        if (ActiveTableCell() is not null) return TextInputCore(text);
        if (_editor?.SelectedBlock is { } selected && !IsTextBlock(selected))
        {
            InputLimitation?.Invoke("Select a paragraph or a table cell to paste text.");
            return false;
        }
        if (_editor?.InsertDocumentText(text) != true)
        {
            if (_suggesting) InputLimitation?.Invoke("Suggest text within a paragraph, or use Edit mode to paste multiple paragraphs.");
            return false;
        }
        InvalidateDocument();
        return true;
    });

    public bool KeyUp(HavenKey key) => key is HavenKey.Left or HavenKey.Right or HavenKey.Up or HavenKey.Down or HavenKey.Home or HavenKey.End or HavenKey.Backspace or HavenKey.Delete or HavenKey.Enter or HavenKey.Tab or HavenKey.A or HavenKey.Z or HavenKey.Y;

    private static HavenInputModifiers ToInputModifiers(HavenKeyInput input) => new(
        Shift: input.Shift,
        Control: input.Control,
        Alt: input.Alt,
        Meta: input.Meta);

    public bool DeleteSelection() => OwnOriginalInput(DeleteSelectionCore);
    private bool DeleteSelectionCore()
    {
        if (_frozen) return false;
        if (_suggesting && _activeTableCellId is not null)
        {
            InputLimitation?.Invoke("Table cells can't be suggested yet. Switch to Edit mode to change this cell.");
            return true;
        }
        if (DeleteTableCellSelection()) return true;
        if (_editor?.DeleteDocumentSelection() != true) return false;
        InvalidateDocument();
        return true;
    }

    public bool InsertText(string? text) => TextInput(text);

    private T? OwnOriginalInput<T>(Func<T> callback)
    {
        if (_retiring) return default;
        if (_originalCallbackOwner is not { } owner) return callback();
        T? result = default;
        owner(() => { if (!_retiring) result = callback(); });
        return result;
    }

    internal void RequestOriginalRetirement()
    {
        _retiring = true;
        _pointerSelecting = false;
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        if (_editor is null || Bounds.Width <= 1) return;
        // Never mutate HavenProperties.Height or raise layout callbacks inside Avalonia's
        // render pass; doing so throws "Visual was invalidated during the render pass".
        BuildLayout(allowInvalidation: false);
        foreach (var page in _workspaceForeground is null ? _pages : [])
        {
            var absolute = Absolute(page);
            context.Add(new HavenShadowCommand(absolute, new HavenShadow(new HavenSolidBrush(45, 0, 0, 0), 18, 0, 5, 0, .28), 4));
            // Page fill follows the section setup background (Document tools themes);
            // unknown/transparent values fall back to paper white.
            var pageSection = _layouts.FirstOrDefault(layout => layout.Rect.Y < page.Bottom && layout.Rect.Bottom > page.Y && layout.Rect.X < page.Right && layout.Rect.Right > page.X) is { } firstLayout
                ? _editor.Document.Sections.FirstOrDefault(candidate => candidate.Pages.Any(pg => pg.Blocks.Any(block => block.Id == firstLayout.Block.Id)))
                : null;
            var fill = pageSection is not null
                ? Colour(_editor.EffectivePageSetup(pageSection).Background, transparentFallback: true)
                : new HavenSolidBrush(255, 255, 255, 255);
            context.Add(new HavenFillRoundedRectCommand(absolute, fill is HavenSolidBrush { A: > 0 } solid ? solid : new HavenSolidBrush(255, 255, 255, 255), 3, opacity));
            context.Add(new HavenStrokeRoundedRectCommand(absolute, new HavenPen(new HavenSolidBrush(35, 25, 35, 45), 1), 3, opacity));
        }
        foreach (var layout in _layouts) DrawBlock(context, layout, opacity);
        if (_workspaceForeground is null && _layouts.Count == 1 && IsTextBlock(_layouts[0].Block) && string.IsNullOrEmpty(TextOf(_layouts[0].Block)))
        {
            var hintRect = Absolute(_layouts[0].ContentRect);
            HavenBrush hintBrush = _editor.View == WriteDocumentView.Continuous
                ? new HavenTokenBrush("TextMuted")
                : new HavenSolidBrush(160, 90, 100, 112);
            context.Add(new HavenTextCommand(hintRect,
                new HavenTextLayout("Start writing…", "Montserrat", 14 * _zoom, 400, Math.Max(120, hintRect.Width)),
                hintBrush, opacity));
        }
        DrawPageFurniture(context, opacity);
        DrawContinuousEndnotes(context, opacity);
    }

    /// <summary>Endnotes render at the end of their section in Continuous view (s8.B.b.iii.8); Pages/Book list them in Review without displacing page furniture.</summary>
    private void DrawContinuousEndnotes(HavenDrawingContext context, double opacity)
    {
        if (_editor is null || _editor.View != WriteDocumentView.Continuous || _workspaceForeground is not null) return;
        var brush = DefaultTextBrush();
        foreach (var section in _editor.Document.Sections)
        {
            var endnotes = _editor.EndnotesInDocumentOrder().Where(note =>
                section.Pages.Any(pg => pg.Blocks.Any(block => block.Id == note.BlockId))).ToList();
            if (endnotes.Count == 0) continue;
            var sectionLayouts = _layouts.Where(layout => section.Pages.Any(pg => pg.Blocks.Contains(layout.Block))).ToList();
            if (sectionLayouts.Count == 0) continue;
            var last = sectionLayouts.OrderByDescending(layout => layout.Rect.Bottom).First();
            var y = last.Rect.Bottom + 12 * _zoom;
            var x = sectionLayouts.OrderBy(layout => layout.Rect.Y).First().Rect.X;
            var width = sectionLayouts.Max(layout => layout.Rect.Right) - x;
            foreach (var note in endnotes)
            {
                var marker = _editor.FootnoteMarker(note);
                var rect = new HavenRect(Absolute(new HavenRect(x, y, Math.Max(80, width), 18 * _zoom)).X,
                    Absolute(new HavenRect(x, y, Math.Max(80, width), 18 * _zoom)).Y, Math.Max(80, width), 18 * _zoom);
                context.Add(new HavenTextCommand(rect,
                    new HavenTextLayout($"{marker}. {note.Text}", "Montserrat", 10 * _zoom, 400, Math.Max(80, width)), brush, opacity));
                y += 22 * _zoom;
            }
        }
    }

    /// <summary>Draws per-section header/footer text and page numbers inside the authored
    /// margins on Pages/Book sheets (s8.B.b.ii.9). Continuous keeps the values in the
    /// document without repeating page decoration; hiding it never deletes it or
    /// converts page-number fields into static text.</summary>
    private void DrawPageFurniture(HavenDrawingContext context, double opacity)
    {
        if (_editor is null || _workspaceForeground is not null) return;
        var brush = new HavenSolidBrush(255, 90, 100, 112);
        // Last rendered page per section hosts that section's endnotes (s8.B.b.iii.8).
        var lastPageBySection = new Dictionary<Guid, int>();
        for (var index = 0; index < _pages.Count; index++)
        {
            var candidatePage = _pages[index];
            var candidateLayout = _layouts.FirstOrDefault(layout => layout.Rect.Y < candidatePage.Bottom && layout.Rect.Bottom > candidatePage.Y && layout.Rect.X < candidatePage.Right && layout.Rect.Right > candidatePage.X);
            var candidateSection = candidateLayout is null ? null : _editor.Document.Sections.FirstOrDefault(candidate =>
                candidate.Pages.Any(pg => pg.Blocks.Any(block => block.Id == candidateLayout.Block.Id)));
            if (candidateSection is not null) lastPageBySection[candidateSection.Id] = index;
        }
        for (var pageIndex = 0; pageIndex < _pages.Count; pageIndex++)
        {
            var page = _pages[pageIndex];
            var firstLayout = _layouts.FirstOrDefault(layout => layout.Rect.Y < page.Bottom && layout.Rect.Bottom > page.Y && layout.Rect.X < page.Right && layout.Rect.Right > page.X);
            if (firstLayout is null) continue;
            var section = _editor.Document.Sections.FirstOrDefault(candidate =>
                candidate.Pages.Any(pg => pg.Blocks.Any(block => block.Id == firstLayout.Block.Id)));
            if (section is null) continue;
            var setup = _editor.EffectivePageSetup(section);
            var absolute = Absolute(page);
            var marginLeft = setup.MarginLeftPoints * (96d / 72d) * _zoom;
            var marginRight = setup.MarginRightPoints * (96d / 72d) * _zoom;
            var marginTop = setup.MarginTopPoints * (96d / 72d) * _zoom;
            var marginBottom = setup.MarginBottomPoints * (96d / 72d) * _zoom;
            var textWidth = Math.Max(60, page.Width - marginLeft - marginRight);
            if (!string.IsNullOrWhiteSpace(section.Header))
            {
                var rect = new HavenRect(absolute.X + marginLeft, absolute.Y + marginTop / 2, textWidth, 16 * _zoom);
                context.Add(new HavenTextCommand(rect,
                    new HavenTextLayout(section.Header, "Montserrat", 10 * _zoom, 500, textWidth), brush, opacity));
            }
            if (!string.IsNullOrWhiteSpace(section.Footer))
            {
                var footerWidth = Math.Max(1, textWidth - (setup.ShowPageNumbers ? 68 * _zoom : 0));
                var rect = new HavenRect(absolute.X + marginLeft, absolute.Bottom - marginBottom / 2 - 16 * _zoom, footerWidth, 16 * _zoom);
                context.Add(new HavenTextCommand(rect,
                    new HavenTextLayout(section.Footer, "Montserrat", 10 * _zoom, 500, footerWidth), brush, opacity));
            }
            if (lastPageBySection.TryGetValue(section.Id, out var lastPage) && lastPage == pageIndex)
            {
                var sectionEndnotes = _editor.EndnotesInDocumentOrder().Where(note =>
                    section.Pages.Any(pg => pg.Blocks.Any(block => block.Id == note.BlockId))).ToList();
                var endnoteY = absolute.Bottom - marginBottom - (sectionEndnotes.Count + 1) * 18 * _zoom;
                foreach (var note in sectionEndnotes)
                {
                    var marker = _editor.FootnoteMarker(note);
                    var rect = new HavenRect(absolute.X + marginLeft, endnoteY, textWidth, 16 * _zoom);
                    context.Add(new HavenTextCommand(rect,
                        new HavenTextLayout($"{marker}. {note.Text}", "Montserrat", 9 * _zoom, 400, textWidth), brush, opacity));
                    endnoteY += 18 * _zoom;
                }
            }
            if (setup.ShowPageNumbers)
            {
                var number = FormatPageNumber(PageNumberValueFor(section, page, pageIndex), setup.PageNumberFormat);
                var numberWidth = Math.Min(textWidth, Math.Max(14, 8 * number.Length) * _zoom);
                var rect = new HavenRect(absolute.Right - marginRight - numberWidth,
                    absolute.Bottom - marginBottom / 2 - 16 * _zoom, numberWidth, 16 * _zoom);
                context.Add(new HavenTextCommand(rect,
                    new HavenTextLayout(number, "Montserrat", 10 * _zoom, 500, numberWidth, CenterVertically: true), brush, opacity));
            }
        }
    }

    private void DrawBlock(HavenDrawingContext context, BlockLayout layout, double opacity)
    {
        var block = layout.Block;
        var rect = Absolute(DisplayRectLocal(layout));
        switch (block.Kind)
        {
            case NotesBlockKind.Paragraph:
            case NotesBlockKind.Heading:
            case NotesBlockKind.Quote:
            case NotesBlockKind.Code:
                DrawTextBlock(context, layout, opacity);
                break;
            case NotesBlockKind.List:
                DrawList(context, layout, opacity);
                break;
            case NotesBlockKind.Table:
                DrawTable(context, layout, opacity);
                break;
            case NotesBlockKind.Image:
            case NotesBlockKind.Audio:
            case NotesBlockKind.Video:
                if (block.Media is { } media)
                {
                    context.Add(new HavenFillRoundedRectCommand(rect, new HavenSolidBrush(255, 247, 249, 252), 6, opacity));
                    if (block.Kind == NotesBlockKind.Image && media.AttachmentId != Guid.Empty && media.Sha256 is { Length: 64 })
                        context.Add(new HavenImageCommand(rect, new HavenImage(WriteAttachmentImages.Key(media)), HavenImageLayout.Contain, opacity));
                    else context.Add(new HavenTextCommand(rect, new HavenTextLayout(string.IsNullOrWhiteSpace(media.AltText) ? media.OriginalName : media.AltText, "Montserrat", 14 * _zoom, 500, rect.Width, true), new HavenSolidBrush(255, 50, 60, 72), opacity));
                    if (!string.IsNullOrWhiteSpace(media.Caption)) context.Add(new HavenTextCommand(new HavenRect(rect.X, rect.Bottom + 4, rect.Width, 22 * _zoom), new HavenTextLayout(media.Caption, "Montserrat", 11 * _zoom, 400, rect.Width), new HavenSolidBrush(255, 75, 82, 94), opacity));
                }
                break;
            case NotesBlockKind.Shape:
                context.Add(new HavenFillRoundedRectCommand(rect, new HavenSolidBrush(26, 57, 110, 220), 10, opacity));
                context.Add(new HavenStrokeRoundedRectCommand(rect, new HavenPen(new HavenSolidBrush(255, 57, 110, 220), 2), 10, opacity));
                context.Add(new HavenTextCommand(rect, new HavenTextLayout(block.VectorShape?.Name ?? "Shape", "Montserrat", 14 * _zoom, 600, rect.Width, true), new HavenSolidBrush(255, 30, 45, 65), opacity));
                break;
            case NotesBlockKind.Canvas when block.SharedProductivityBundles is not null:
                context.Add(new HavenFillRoundedRectCommand(rect, new HavenSolidBrush(255, 255, 255, 255), 4, opacity));
                if (SharedInkIsMounted?.Invoke(block.Id) != true) context.Add(new HavenTextCommand(rect, new HavenTextLayout("Shared drawing is retained. This drawing view is unavailable.", "Montserrat", 12 * _zoom, 400, rect.Width, true), new HavenSolidBrush(255, 90, 96, 106), opacity));
                break;
            case NotesBlockKind.Equation:
                context.Add(new HavenTextCommand(rect, new HavenTextLayout(block.Equation?.RenderedText is { Length: > 0 } rendered ? rendered : block.Equation?.Source ?? string.Empty, "Cambria Math", 18 * _zoom, 400, rect.Width, true), new HavenSolidBrush(255, 24, 28, 34), opacity));
                break;
            case NotesBlockKind.Divider:
                context.Add(new HavenLineCommand(new HavenPoint(rect.X, rect.Y + rect.Height / 2), new HavenPoint(rect.Right, rect.Y + rect.Height / 2), new HavenPen(new HavenSolidBrush(75, 80, 90, 105), 1), opacity));
                break;
            default:
                context.Add(new HavenTextCommand(rect, new HavenTextLayout(block.Kind.ToString(), "Montserrat", 12 * _zoom, 500, rect.Width), new HavenSolidBrush(255, 90, 96, 106), opacity));
                break;
        }

        if (_editor?.SelectedBlockId == block.Id && !IsTextBlock(block))
        {
            context.Add(new HavenStrokeRoundedRectCommand(Absolute(DisplayRectLocal(layout)), new HavenPen(new HavenSolidBrush(255, 57, 110, 220), 2), 5, opacity));
            if (!_readOnly && (_workspaceForeground is null || !_workspaceLayoutLocked)) DrawObjectHandles(context, layout, opacity);
        }
        if (_editor?.Document.Comments.Any(comment => comment.BlockId == block.Id) == true)
            context.Add(new HavenEllipseCommand(new HavenRect(Absolute(layout.Rect).Right + 6, Absolute(layout.Rect).Y + 4, 8, 8), new HavenSolidBrush(255, 255, 166, 0), null, opacity));
    }

    private static double MarkerWidth(NotesListMarker marker) => Math.Max(24, 11 + marker.Label().Length * 9);

    private void DrawTextBlock(HavenDrawingContext context, BlockLayout layout, double opacity)
    {
        if (_editor is null) return;
        var block = layout.Block;
        var text = TextOf(block);
        var rect = Absolute(layout.ContentRect);
        var paragraph = layout.Paragraph!;
        var origin = new HavenPoint(rect.X, rect.Y);
        var fullLayout = ParagraphDescriptor(paragraph, origin, rect.Width);
        if (block.ListMarker is { } item)
        {
            var width = MarkerWidth(item) * _zoom;
            var bounds = new HavenRect(rect.X - width, rect.Y, width, 24 * _zoom);
            context.Add(new HavenTextCommand(bounds, new HavenTextLayout(item.Label(), "Montserrat",
                13 * _zoom, 600, width), DefaultTextBrush(), opacity));
        }
        if (_editor.SelectionForBlock(block.Id) is { } selected && selected.End > selected.Start)
            context.Add(new HavenTextSelectionCommand(rect, fullLayout, selected.Start, selected.End - selected.Start, new HavenTokenBrush("Accent"), opacity * .45));

        // Pending suggestion marks (s8.B.b.iv.2): deletions strike through in red,
        // insertions/replacements/highlight marks use amber/green tints. The
        // proposal itself lives in Review; the mark only anchors it visibly and
        // never changes authored content or layout.
        foreach (var suggestion in _editor.Document.Suggestions.Where(
                     value => value.Status == WriteSuggestionStatus.Proposed && value.BlockId == block.Id))
        {
            var start = Math.Clamp(suggestion.StartOffset, 0, text.Length);
            var length = Math.Clamp(suggestion.EndOffset - suggestion.StartOffset, 0, text.Length - start);
            if (length <= 0 && suggestion.Kind != WriteSuggestionKind.Insertion) continue;
            var brush = suggestion.Kind == WriteSuggestionKind.Deletion
                ? new HavenSolidBrush(120, 214, 69, 69)
                : suggestion.Kind == WriteSuggestionKind.Formatting
                    ? new HavenSolidBrush(95, 99, 102, 241)
                    : new HavenSolidBrush(95, 35, 158, 90);
            context.Add(new HavenTextSelectionCommand(rect, fullLayout, start, Math.Max(1, length), brush, opacity));
        }

        if (paragraph.Runs.Count <= 1)
        {
            context.Add(new HavenTextCommand(rect, fullLayout, paragraph.Runs[0].Foreground, opacity));
        }
        else
        {
            foreach (var segment in paragraph.Segments)
            {
                var run = paragraph.Runs[segment.RunIndex];
                var bounds = segment.Bounds;
                var segmentRect = new HavenRect(origin.X + bounds.X, origin.Y + bounds.Y, bounds.Width, bounds.Height);
                var descriptor = new HavenTextLayout(text.Substring(segment.Start, segment.Length), run.FontFamily,
                    run.FontSize, run.FontWeight, bounds.Width, false, run.Italic)
                {
                    Paragraph = paragraph, ParagraphOrigin = origin,
                    ParagraphStart = segment.Start, ParagraphLength = segment.Length
                };
                context.Add(new HavenTextCommand(segmentRect, descriptor, run.Foreground, opacity));
            }
        }

        // Footnote markers (s8.B.b.iii.8): superscript numbers at anchor offsets.
        foreach (var footnote in _editor.Document.Footnotes.Where(value => value.BlockId == block.Id))
        {
            var marker = _editor.FootnoteMarker(footnote);
            if (marker <= 0) continue;
            var caretRect = paragraph.CaretRect(Math.Clamp(footnote.Offset, 0, text.Length));
            var markerRect = new HavenRect(origin.X + caretRect.X, origin.Y + caretRect.Y - 8 * _zoom, 16 * _zoom, 12 * _zoom);
            context.Add(new HavenTextCommand(markerRect,
                new HavenTextLayout(marker.ToString(System.Globalization.CultureInfo.InvariantCulture), "Montserrat", 9 * _zoom, 700, 16 * _zoom),
                DefaultTextBrush(), opacity));
        }

        foreach (var mark in ProofMarks(block, text))
        {
            var startRect = paragraph.CaretRect(mark.Start);
            var endRect = paragraph.CaretRect(mark.End);
            var width = Math.Max(4, endRect.X - startRect.X);
            var underline = new HavenRect(origin.X + startRect.X, origin.Y + startRect.Y + startRect.Height - 2, width, 1.5);
            var colour = mark.Spelling ? new HavenSolidBrush(255, 225, 86, 86) : new HavenSolidBrush(255, 85, 156, 236);
            context.Add(new HavenFillRoundedRectCommand(underline, colour, 1, opacity));
        }

        if (State.HasFlag(HavenElementState.Focused) && _editor.SelectedBlockId == block.Id && _editor.DocumentCaret.BlockId == block.Id)
        {
            var caret = Math.Clamp(_editor.DocumentCaret.Offset, 0, text.Length);
            context.Add(new HavenCaretCommand(rect, fullLayout, DefaultTextBrush(), opacity)
            {
                FullLayout = fullLayout,
                CaretIndex = caret
            });
        }
    }

    private void DrawList(HavenDrawingContext context, BlockLayout layout, double opacity)
    {
        if (layout.Block.List is not { } list) return;
        var rect = Absolute(layout.ContentRect);
        var y = rect.Y;
        for (var index = 0; index < list.Items.Count; index++)
        {
            var item = list.Items[index];
            var indent = item.Level * 22 * _zoom;
            var marker = list.Kind switch { NotesListKind.Numbered => $"{list.StartNumber + index}.", NotesListKind.Checklist => item.Checked ? "☑" : "☐", _ => "•" };
            context.Add(new HavenTextCommand(new HavenRect(rect.X + indent, y, 26 * _zoom, 24 * _zoom), new HavenTextLayout(marker, "Montserrat", 13 * _zoom, 600, 26 * _zoom), DefaultTextBrush(), opacity));
            context.Add(new HavenTextCommand(new HavenRect(rect.X + indent + 28 * _zoom, y, Math.Max(20, rect.Width - indent - 28 * _zoom), 24 * _zoom), new HavenTextLayout(item.Text, "Montserrat", 13 * _zoom, 400, Math.Max(20, rect.Width - indent - 28 * _zoom)), DefaultTextBrush(), opacity));
            y += 27 * _zoom;
        }
    }

    private void DrawTable(HavenDrawingContext context, BlockLayout layout, double opacity)
    {
        if (layout.Block.Table is not { Rows.Count: > 0 } table) return;
        foreach (var cellLayout in BuildTableCellLayouts(layout))
        {
            var cell = cellLayout.Cell;
            var cellRect = Absolute(cellLayout.Rect);
            if (cellLayout.Row == 0 && table.HeaderRow && _workspaceForeground is null)
                context.Add(new HavenFillRoundedRectCommand(cellRect, new HavenSolidBrush(255, 244, 246, 250), 0, opacity));
            if (Colour(cell.Background, transparentFallback: true) is HavenSolidBrush { A: > 0 } background)
                context.Add(new HavenFillRoundedRectCommand(cellRect, background, 0, opacity));
            var selected = _editor?.SelectedBlockId == layout.Block.Id && _activeTableCellId == cell.Id;
            if (selected)
                context.Add(new HavenFillRoundedRectCommand(cellRect, new HavenSolidBrush(28, 57, 110, 220), 0, opacity));
            context.Add(new HavenStrokeRoundedRectCommand(cellRect, new HavenPen(selected ? new HavenSolidBrush(210, 57, 110, 220) : new HavenSolidBrush(80, 92, 103, 117), selected ? 2 : 1), 0, opacity));
            var textRect = new HavenRect(cellRect.X + 6, cellRect.Y + 4, Math.Max(1, cellRect.Width - 12), Math.Max(1, cellRect.Height - 8));
            var paragraph = ShapeTableCell(cellLayout);
            var textOrigin = new HavenPoint(textRect.X, textRect.Y + Math.Max(0, (textRect.Height - paragraph.Size.Height) / 2));
            var textLayout = ParagraphDescriptor(paragraph, textOrigin, textRect.Width);
            if (selected && _tableCellSelection is { } tableSelection && tableSelection.CellId == cell.Id && tableSelection.Length > 0)
                context.Add(new HavenTextSelectionCommand(textRect, textLayout, tableSelection.Start, tableSelection.Length, new HavenTokenBrush("Accent"), opacity * .45));
            context.Add(new HavenTextCommand(textRect, textLayout, cellLayout.Foreground, opacity));
            if (State.HasFlag(HavenElementState.Focused) && selected)
            {
                var caret = Math.Clamp(_tableCellCaret, 0, cell.Text.Length);
                context.Add(new HavenCaretCommand(textRect, textLayout, cellLayout.Foreground, opacity)
                { FullLayout = textLayout, CaretIndex = caret });
            }
        }
    }

    private void BuildLayout(bool allowInvalidation = true)
    {
        _layouts.Clear();
        _pages.Clear();
        _paperScale = 1;
        if (Math.Abs(Bounds.Width - _lastReportedWidth) > 2)
        {
            _lastReportedWidth = Bounds.Width;
            if (allowInvalidation) ViewportWidthChanged?.Invoke(Bounds.Width);
            else SchedulePostRenderLayoutSync(height: null, viewportWidth: Bounds.Width);
        }
        if (_editor is null) return;
        if (_workspaceForeground is not null)
        {
            // Boards owns the outer continuous surface; only content is laid out here.
            // Window changes affect this view geometry, never canonical page coordinates.
            var width = Math.Max(120, Math.Min(960, Bounds.Width - 48));
            var left = Math.Max(24, (Bounds.Width - width) / 2);
            var top = 18d;
            foreach (var block in _editor.Blocks())
            {
                var measure = Measure(block, width);
                var rect = new HavenRect(left + measure.Indent, top, Math.Max(80, width - measure.Indent), measure.Height);
                _layouts.Add(new BlockLayout(block, rect, new HavenRect(rect.X, rect.Y + measure.TopInset,
                    rect.Width, Math.Max(1, rect.Height - measure.TopInset)), measure.Paragraph, measure.Table));
                top += measure.Height + 10 * _zoom;
            }
            ApplyMeasuredHeight(Math.Max(320, top + 80), allowInvalidation);
            return;
        }
        // One document, three views of it (s8.B.b.ii.4-ii.6): Continuous is one
        // unpaginated flowing column with no paper rects; Pages stacks authored
        // paper sheets; Book places facing pages in spreads (left page, then
        // right page, then the next spread) while retaining logical order.
        // Geometry is per section (s8.B.b.ii.7): a section with its own page
        // setup lays out with that setup and starts on a fresh page slot when
        // its setup differs from the preceding section or StartOnNewPage is set.
        var view = _editor.View;
        var viewportWidth = Math.Max(160, Bounds.Width);
        var twoUp = view == WriteDocumentView.Book;
        var paginated = view is WriteDocumentView.Pages or WriteDocumentView.Book;

        const double pointsToDip = 96d / 72d;
        if (paginated)
        {
            var widest = _editor.Document.Sections.Select(s => _editor.EffectivePageSetup(s).WidthPoints)
                .Where(double.IsFinite).DefaultIfEmpty(595).Max();
            var spread = Math.Clamp(widest, 72, 5760) * pointsToDip * (twoUp ? 2 : 1) + (twoUp ? 26 : 0);
            _paperScale = Math.Clamp((viewportWidth - 24) / spread, .05, 1);
        }
        var pageGap = 26 * _zoom;
        SectionGeometry GeometryFor(NotesSection section)
        {
            // Continuous editing reflows to the space left by both panes.
            // Only Pages and Book should inherit the authored print margins.
            if (!paginated)
            {
                var column = Math.Max(140, Math.Min(viewportWidth - 20, 828 * _zoom));
                var inset = Math.Clamp(column * .056, 10, 46);
                return new SectionGeometry(section, column, 480, inset, inset, 36, 54, column - 2 * inset);
            }
            var draft = WritePageLayout.From(_editor!.EffectivePageSetup(section));
            if (draft.Error() is not null) draft = WritePageLayout.From(new NotesPageSetup());
            double scale = pointsToDip * _zoom;
            return new SectionGeometry(section, draft.Width * scale, draft.Height * scale,
                draft.Left * scale, draft.Right * scale, draft.Top * scale, draft.Bottom * scale,
                (draft.Width - draft.Left - draft.Right) * scale)
            {
                Columns = draft.ColumnWidths().Select(width => width * scale).ToArray(),
                Gap = draft.Weights.Length == 1 ? 0 : draft.Gap * scale
            };
        }

        var entries = new List<(NotesBlock Block, SectionGeometry Geom, NotesSection Section)>();
        foreach (var section in _editor.Document.Sections)
        {
            var geom = GeometryFor(section);
            foreach (var block in section.Pages.SelectMany(page => page.Blocks.OrderBy(block => block.Order)))
                entries.Add((block, geom, section));
        }
        // Editor page scope may filter blocks; keep surface order identical when scoped.
        if (_editor.PageScopeId is { } scopeId)
        {
            var scopePage = _editor.Document.Sections.SelectMany(section => section.Pages).FirstOrDefault(page => page.Id == scopeId);
            if (scopePage is not null)
                entries = entries.Where(entry => scopePage.Blocks.Contains(entry.Block)).ToList();
        }

        var pageY = 4d;
        var occupiedBottom = pageY;
        var columnIndex = 0;
        var cursorY = entries.Count > 0 ? entries[0].Geom.MarginTop : 0;
        var slot = 0; // Book slot within the current spread: 0 = left page, 1 = right page.
        NotesSection? currentSection = null;
        SectionGeometry? currentGeom = null;
        void EnsurePage(int slotIndex, double y, SectionGeometry geom)
        {
            var rect = new HavenRect(geom.PageXFor(slotIndex, viewportWidth, twoUp, pageGap), y, geom.PageWidth, geom.PageHeight);
            if (!_pages.Contains(rect)) _pages.Add(rect);
            occupiedBottom = Math.Max(occupiedBottom, rect.Bottom);
        }
        void AdvancePage(SectionGeometry geom)
        {
            columnIndex = 0;
            if (twoUp && slot == 0)
            {
                slot = 1;
            }
            else
            {
                slot = 0;
                pageY = occupiedBottom + pageGap;
            }
            cursorY = geom.MarginTop;
            if (paginated) EnsurePage(slot, pageY, geom);
        }

        if (paginated && entries.Count > 0) EnsurePage(0, pageY, entries[0].Geom);
        for (var index = 0; index < entries.Count; index++)
        {
            var (block, geom, section) = entries[index];
            if (!ReferenceEquals(section, currentSection))
            {
                var setupChanged = currentSection is not null &&
                    !ReferenceEquals(_editor.EffectivePageSetup(currentSection), _editor.EffectivePageSetup(section));
                if (paginated && currentSection is not null && cursorY > (currentGeom?.MarginTop ?? 0) + 2
                    && (setupChanged || section.StartOnNewPage))
                {
                    AdvancePage(geom);
                }
                currentSection = section;
                currentGeom = geom;
                if (!paginated) cursorY = Math.Max(cursorY, geom.MarginTop);
            }

            if (paginated && block.Paragraph.PageBreakBefore && (cursorY > geom.MarginTop + 2 || columnIndex > 0))
                AdvancePage(geom);

            var available = geom.Columns[columnIndex];
            var measure = Measure(block, available);
            var pageLimit = geom.PageHeight - geom.MarginBottom;
            var blockFits = cursorY + measure.Height <= pageLimit;
            var keepWithNext = paginated && blockFits && block.Paragraph.KeepWithNext && index + 1 < entries.Count
                && ReferenceEquals(entries[index + 1].Section, section)
                && cursorY + measure.Height + 7 * _zoom + Measure(entries[index + 1].Block, available).Height > pageLimit;
            if (paginated && (!blockFits || keepWithNext) && cursorY > geom.MarginTop + 2)
            {
                if (columnIndex + 1 < geom.Columns.Length)
                {
                    columnIndex++;
                    cursorY = geom.MarginTop;
                }
                else AdvancePage(geom);
                // Wrapping can change when a paragraph flows into a column
                // with a different width, including the first on a new page.
                if (available != geom.Columns[columnIndex])
                {
                    available = geom.Columns[columnIndex];
                    measure = Measure(block, available);
                }
            }
            var left = geom.PageXFor(slot, viewportWidth, twoUp, pageGap) + geom.ColumnStart(columnIndex) + measure.Indent;
            var width = Math.Max(1, available - measure.Indent);
            var rect = new HavenRect(left, pageY + cursorY, width, measure.Height);
            var content = new HavenRect(rect.X, rect.Y + measure.TopInset, rect.Width, Math.Max(1, rect.Height - measure.TopInset));
            _layouts.Add(new BlockLayout(block, rect, content, measure.Paragraph, measure.Table));
            cursorY += measure.Height + 7 * _zoom;
            if (paginated)
            {
                // An atomic wrapped block can be taller than one page. Reserve its actual
                // occupied extent so neither the canvas nor a following block truncates it.
                EnsurePage(slot, pageY, geom);
                var coverageY = pageY;
                while (coverageY + geom.PageHeight < rect.Bottom + geom.MarginBottom)
                {
                    coverageY += geom.PageHeight + pageGap;
                    EnsurePage(slot, coverageY, geom);
                }
            }
        }

        var totalHeight = paginated && _pages.Count > 0
            ? _pages.Max(page => page.Bottom) + 10
            : Math.Max(entries.Count > 0 ? entries[^1].Geom.PageHeight : 480, cursorY + (entries.Count > 0 ? entries[^1].Geom.MarginBottom : 0));
        ApplyMeasuredHeight(Math.Max(700, totalHeight), allowInvalidation);
        if (paginated && _lastPagination != PageOf(_editor.SelectedBlockId))
        {
            // A startup measure can run before the host assigns its final
            // width. Coalesce the count with the existing safe layout sync.
            _lastPagination = PageOf(_editor.SelectedBlockId);
            _pageStatusPending = true;
            SchedulePostRenderLayoutSync(null, null);
        }
    }

    private void ApplyMeasuredHeight(double targetHeight, bool allowInvalidation)
    {
        var current = GetValue(HavenProperties.Height);
        if (current.Unit == HavenLengthUnit.Pixel && Math.Abs(current.Value - targetHeight) < 0.5) return;
        if (allowInvalidation)
        {
            SetValue(HavenProperties.Height, HavenLength.Px(targetHeight));
            return;
        }
        SchedulePostRenderLayoutSync(height: targetHeight, viewportWidth: null);
    }

    private void SchedulePostRenderLayoutSync(double? height, double? viewportWidth)
    {
        if (height is not null) _pendingHeight = height;
        if (viewportWidth is not null) _pendingViewportWidth = viewportWidth;
        if (_layoutSyncPosted || _retiring) return;
        _layoutSyncPosted = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _layoutSyncPosted = false;
            if (_retiring) { _pendingHeight = null; _pendingViewportWidth = null; return; }
            var nextHeight = _pendingHeight;
            var nextWidth = _pendingViewportWidth;
            _pendingHeight = null;
            _pendingViewportWidth = null;
            if (_pageStatusPending)
            {
                _pageStatusPending = false;
                PaginationChanged?.Invoke();
            }
            if (nextWidth is { } width) ViewportWidthChanged?.Invoke(width);
            if (nextHeight is { } h)
            {
                var current = GetValue(HavenProperties.Height);
                if (current.Unit != HavenLengthUnit.Pixel || Math.Abs(current.Value - h) >= 0.5)
                    SetValue(HavenProperties.Height, HavenLength.Px(h));
            }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private MeasureResult Measure(NotesBlock block, double width)
    {
        var listInset = block.ListMarker is { } item ? MarkerWidth(item) + Math.Clamp(item.Level, 0, 8) * 20 : 0;
        var indent = Math.Clamp((block.Paragraph.IndentLeft + listInset) * _zoom, 0, width * .65);
        var available = Math.Max(1, width - indent);
        var paragraph = IsTextBlock(block) ? ShapeTextBlock(block, available) : null;
        var table = block.Kind == NotesBlockKind.Table ? MeasureTable(block, available) : null;
        var topInset = Math.Max(0, block.Paragraph.SpaceBefore * _zoom);
        var height = block.Kind switch
        {
            NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code => paragraph!.Size.Height + topInset + Math.Max(4, block.Paragraph.SpaceAfter) * _zoom,
            NotesBlockKind.List => Math.Max(34 * _zoom, (block.List?.Items.Count ?? 1) * 27 * _zoom + 4 * _zoom),
            NotesBlockKind.Table => table!.Height + topInset,
            NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video => Math.Clamp((block.Media?.Height ?? 240) * _zoom, 120 * _zoom, 380 * _zoom) + (string.IsNullOrWhiteSpace(block.Media?.Caption) ? 0 : 28 * _zoom),
            NotesBlockKind.Canvas when block.SharedProductivityBundles is not null => available * 540 / 960,
            NotesBlockKind.Shape => 180 * _zoom,
            NotesBlockKind.Equation => 70 * _zoom,
            NotesBlockKind.Divider => 18 * _zoom,
            _ => 54 * _zoom
        };
        return new MeasureResult(height, topInset, indent, paragraph, table);
    }

    private WriteDocumentPosition? HitTextPosition(HavenPoint point, bool nearest = false)
    {
        var textLayouts = _layouts.Where(layout => IsTextBlock(layout.Block)).ToArray();
        if (textLayouts.Length == 0) return null;
        var layout = textLayouts.LastOrDefault(value => value.ContentRect.Contains(point));
        if (layout is null && nearest) layout = textLayouts.OrderBy(value => DistanceToRectY(point.Y, value.ContentRect)).First();
        if (layout is null) return null;
        return new WriteDocumentPosition(layout.Block.Id, layout.Paragraph!.HitTest(
            new HavenPoint(point.X - layout.ContentRect.X, point.Y - layout.ContentRect.Y)));
    }

    private bool MoveVertical(int direction, bool extend)
    {
        if (_editor is null) return false;
        BuildLayout();
        var caret = _editor.DocumentCaret;
        var layout = _layouts.FirstOrDefault(value => value.Block.Id == caret.BlockId);
        if (layout is null || !IsTextBlock(layout.Block)) return false;
        var paragraph = layout.Paragraph!;
        var targetLine = paragraph.LineIndex(caret.Offset) + direction;
        if (targetLine >= 0 && targetLine < paragraph.Lines.Count)
        {
            _editor.SetDocumentCaret(layout.Block.Id, paragraph.NavigateVertical(caret.Offset, direction), extend);
            SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true;
        }
        var textLayouts = _layouts.Where(value => IsTextBlock(value.Block)).ToArray();
        var index = Array.FindIndex(textLayouts, value => value.Block.Id == layout.Block.Id);
        var target = index + direction;
        if (target < 0 || target >= textLayouts.Length) return false;
        var next = textLayouts[target];
        var nextParagraph = next.Paragraph!;
        var nextLine = nextParagraph.Lines[direction < 0 ? nextParagraph.Lines.Count - 1 : 0];
        var position = paragraph.CaretRect(caret.Offset);
        _editor.SetDocumentCaret(next.Block.Id, nextParagraph.HitTest(new HavenPoint(position.X,
            nextLine.Bounds.Y + nextLine.Bounds.Height / 2)), extend);
        SelectionChanged?.Invoke(this, EventArgs.Empty); Invalidate(); return true;
    }

    private HavenRect Absolute(HavenRect local) => new(Bounds.X + local.X, Bounds.Y + local.Y, local.Width, local.Height);
    private static double DistanceToRectY(double y, HavenRect rect) => y < rect.Y ? rect.Y - y : y > rect.Bottom ? y - rect.Bottom : 0;
    private static string TextOf(NotesBlock block) => block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
    private static bool IsTextBlock(NotesBlock block) => block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code;

    private static HavenBrush Colour(string? value, bool transparentFallback = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return transparentFallback ? new HavenSolidBrush(0, 0, 0, 0) : new HavenSolidBrush(255, 28, 34, 42);
        var text = value.Trim().TrimStart('#');
        if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return new HavenSolidBrush(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        if (text.Length == 8 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
            return new HavenSolidBrush((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        return transparentFallback ? new HavenSolidBrush(0, 0, 0, 0) : new HavenSolidBrush(255, 28, 34, 42);
    }

    private int PageNumberValueFor(NotesSection section, HavenRect page, int pageIndex)
    {
        var setup = _editor!.EffectivePageSetup(section);
        if (section.PageSetup is null) return Math.Max(1, setup.PageNumberStart) + pageIndex;
        var sectionPageIndex = 0;
        for (var index = 0; index < pageIndex; index++)
        {
            var prior = _pages[index];
            var priorLayout = _layouts.FirstOrDefault(layout => layout.Rect.Y < prior.Bottom && layout.Rect.Bottom > prior.Y && layout.Rect.X < prior.Right && layout.Rect.Right > prior.X);
            var priorSection = priorLayout is null ? null : _editor.Document.Sections.FirstOrDefault(candidate =>
                candidate.Pages.Any(pg => pg.Blocks.Any(block => block.Id == priorLayout.Block.Id)));
            if (ReferenceEquals(priorSection, section)) sectionPageIndex++;
        }
        _ = page;
        return Math.Max(1, setup.PageNumberStart) + sectionPageIndex;
    }

    internal static string FormatPageNumber(int value, string? format) => format switch
    {
        "LowerRoman" => ToRoman(Math.Max(1, value)).ToLowerInvariant(),
        "UpperRoman" => ToRoman(Math.Max(1, value)),
        "LowerAlpha" => ToAlpha(Math.Max(1, value)).ToLowerInvariant(),
        "UpperAlpha" => ToAlpha(Math.Max(1, value)),
        _ => Math.Max(1, value).ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    private static string ToRoman(int value)
    {
        var result = string.Empty;
        foreach (var (number, glyph) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
        {
            while (value >= number) { result += glyph; value -= number; }
        }
        return result;
    }

    private static string ToAlpha(int value)
    {
        var result = string.Empty;
        while (value > 0)
        {
            value--;
            result = (char)('A' + value % 26) + result;
            value /= 26;
        }
        return result;
    }

    private bool TryHeaderFooterAt(HavenPoint point, out Guid sectionId, out bool isHeader)
    {
        sectionId = Guid.Empty;
        isHeader = true;
        if (_editor is null || _editor.View is not (WriteDocumentView.Pages or WriteDocumentView.Book)) return false;
        BuildLayout();
        foreach (var page in _pages)
        {
            if (!page.Contains(point)) continue;
            var firstLayout = _layouts.FirstOrDefault(layout => layout.Rect.Y < page.Bottom && layout.Rect.Bottom > page.Y && layout.Rect.X < page.Right && layout.Rect.Right > page.X);
            if (firstLayout is null) return false;
            var section = _editor.Document.Sections.FirstOrDefault(candidate =>
                candidate.Pages.Any(pg => pg.Blocks.Any(block => block.Id == firstLayout.Block.Id)));
            if (section is null) return false;
            var setup = _editor.EffectivePageSetup(section);
            var marginTop = setup.MarginTopPoints * (96d / 72d) * _zoom;
            var marginBottom = setup.MarginBottomPoints * (96d / 72d) * _zoom;
            if (point.Y < page.Y + marginTop)
            {
                sectionId = section.Id; isHeader = true; return true;
            }
            if (point.Y > page.Bottom - marginBottom)
            {
                sectionId = section.Id; isHeader = false; return true;
            }
            return false;
        }
        return false;
    }

    private HavenBrush DocumentTextColour(string? value, string? highlight, HavenBrush? fallback = null)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized)
            || normalized.Equals("#FFEEEEEE", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("#EEEEEE", StringComparison.OrdinalIgnoreCase))
        {
            if (Colour(highlight, transparentFallback: true) is HavenSolidBrush { A: >= 192 } fill)
            {
                static double Linear(byte channel)
                {
                    var c = channel / 255d;
                    return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
                }
                var luminance = .2126 * Linear(fill.R) + .7152 * Linear(fill.G) + .0722 * Linear(fill.B);
                return luminance > .179 ? new HavenSolidBrush(255, 0, 0, 0) : new HavenSolidBrush(255, 255, 255, 255);
            }
            return fallback ?? DefaultTextBrush();
        }
        return Colour(normalized);
    }

    /// <summary>Default authored-text brush: dark on white paper (Pages/Book), the
    /// workspace foreground on embedded surfaces, and the current theme text
    /// colour in standalone Continuous (which has no paper rect behind it, so
    /// dark text would vanish on a dark theme).</summary>
    private HavenBrush DefaultTextBrush()
    {
        if (_workspaceForeground is not null) return _workspaceForeground;
        if (_editor?.View == WriteDocumentView.Continuous) return ThemeForegroundBrush();
        return new HavenSolidBrush(255, 28, 34, 42);
    }

    private HavenBrush ThemeForegroundBrush()
    {
        try
        {
            var token = GetValue(HavenProperties.Foreground) as string;
            if (string.IsNullOrWhiteSpace(token)) token = "TextPrimary";
            var color = Haven.Desktop.HavenUI.Backend.HavenAvaloniaThemeResolver.ResolveColor(token);
            return new HavenSolidBrush(color.A, color.R, color.G, color.B);
        }
        catch (Exception)
        {
            return new HavenSolidBrush(255, 238, 238, 238);
        }
    }

    private sealed record BlockLayout(NotesBlock Block, HavenRect Rect, HavenRect ContentRect, HavenParagraphLayout? Paragraph, MeasuredTable? Table);
    private readonly record struct MeasureResult(double Height, double TopInset, double Indent, HavenParagraphLayout? Paragraph, MeasuredTable? Table);
}
