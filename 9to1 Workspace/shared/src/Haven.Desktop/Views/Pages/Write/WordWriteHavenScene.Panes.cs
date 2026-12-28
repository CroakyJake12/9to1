using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Which right-hand pane is showing (s8.B.b.i.3, s8.B.b.iii.3, s8.B.b.iv.1).</summary>
internal enum WriteRightPaneMode { None, Properties, Review, Layout, Versions, Collaborate, Print, Tools, Styles }

/// <summary>
/// Right Properties / Review / Layout / Versions panes and compact-drawer
/// layout (s8.B.b.i.3, s8.B.b.i.6, s8.B.b.ii.7, s8.B.b.iii.3, s8.B.b.iv.1,
/// s8.B.b.v.5). Panes sit beside the document and never cover editable text;
/// at compact widths they become named drawers toggled from the toolbar and
/// status row, with X returning focus to the opener's neighbour state while
/// the document caret and reading anchor are retained.
/// </summary>
internal sealed partial class WordWriteHavenScene
{
    private WriteRightPaneMode _rightPaneMode = WriteRightPaneMode.None;
    private bool _compact;
    private bool? _pendingCompact;
    private bool _sectionsDrawerOpen;
    private bool _rightDrawerOpen;
    private string _reviewFilter = "Comments";
    private static readonly string[] ReviewViews =
        ["Comments", "Suggestions", "Proofread", "AI edits", "Sources", "Footnotes", "Read aloud", "All changes"];
    private int _reviewSelectedIndex = -1;
    private IReadOnlyList<NotesVersionInfo> _versions = [];
    private string? _paneError;
    private bool _layoutScopeSection;

    internal WriteRightPaneMode RightPaneMode => _rightPaneMode;
    internal bool Compact => _compact;

    internal void TogglePropertiesPane() =>
        OpenRightPane(_rightPaneMode == WriteRightPaneMode.Properties ? WriteRightPaneMode.None : WriteRightPaneMode.Properties);

    internal void ToggleReviewPane()
    {
        if (_rightPaneMode == WriteRightPaneMode.Review) CloseRightPane();
        else OpenReview(_editMode == WriteEditMode.Suggest ? "Suggestions" : "Comments");
    }

    internal void OpenReview(string view)
    {
        _reviewFilter = view;
        _reviewSelectedIndex = -1;
        _bulkEnumerated = [];
        RightPaneBody.ScrollY = 0;
        OpenRightPane(WriteRightPaneMode.Review);
    }

    internal void OpenVersionsPane()
    {
        // The host loads versions (repository custody) and calls SetVersions.
        OpenRightPane(WriteRightPaneMode.Versions);
        VersionsRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void SetVersions(IReadOnlyList<NotesVersionInfo> versions)
    {
        _versions = versions ?? [];
        if (_rightPaneMode == WriteRightPaneMode.Versions) RebuildRightPane();
    }

    internal void OpenRightPane(WriteRightPaneMode mode)
    {
        _rightPaneMode = mode;
        _rightDrawerOpen = mode != WriteRightPaneMode.None;
        if (_compact && _rightDrawerOpen) _sectionsDrawerOpen = false;
        _paneError = null;
        ApplyPaneLayout();
        RebuildRightPane();
        RefreshCommands();
    }

    internal void CloseRightPane()
    {
        _rightPaneMode = WriteRightPaneMode.None;
        _rightDrawerOpen = false;
        ApplyPaneLayout();
        RefreshCommands();
    }

    private void OnViewportWidthChanged(double surfaceWidth)
    {
        if (_windowWidth > 0) return;
        // Before the first host size, estimate the width from the visible columns.
        var approx = surfaceWidth
            + (SectionsPane.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible ? 256 : 0)
            + (_rightPaneMode != WriteRightPaneMode.None ? 336 : 0);
        var next = _compact ? approx <= 1180 : approx < 980;
        // Never mutate layout here: this runs inside the surface's layout pass,
        // and invalidating measure during Avalonia's render pass throws.
        // Record the pending state; ApplyPaneLayout consumes it from ordinary
        // interaction paths (RefreshCommands, toggles, rebuilds).
        if (next != _compact) _pendingCompact = next;
    }

    private void ConsumePendingCompact()
    {
        if (_pendingCompact is not { } next) return;
        _pendingCompact = null;
        _compact = next;
        if (_compact)
        {
            _sectionsDrawerOpen = false;
            _rightDrawerOpen = _rightPaneMode != WriteRightPaneMode.None;
        }
    }

    private void ApplyPaneLayout()
    {
        ConsumePendingCompact();
        if (_editor is null)
        {
            // Library (start) view: no side panes.
            Scroller.Columns = "0px 1fr 0px";
            SectionsPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            RightPane.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            return;
        }

        var sectionsColumn = _compact
            ? (_sectionsDrawerOpen ? 256 : 0)
            : (_sectionsVisible ? 256 : 0);
        var rightShown = _rightPaneMode != WriteRightPaneMode.None && (!_compact || _rightDrawerOpen);
        var rightColumn = rightShown ? Math.Min(336, _windowWidth > 0 ? (int)_windowWidth : 336) : 0;
        SectionsPane.SetValue(HavenProperties.Visibility,
            sectionsColumn > 0 ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        RightPane.SetValue(HavenProperties.Visibility,
            rightShown ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        Scroller.Columns = $"{sectionsColumn}px 1fr {rightColumn}px";
        UpdateStatusLayout();
        SectionsToggleButton.Variant = sectionsColumn > 0 ? ButtonVariant.Primary : ButtonVariant.Ghost;
        PropertiesButton.Variant = _rightPaneMode == WriteRightPaneMode.Properties ? ButtonVariant.Primary : ButtonVariant.Ghost;
    }

    private bool _applyingPaneField;

    private void ApplyPaneField(Action apply)
    {
        // The editor publishes its change synchronously. Keep the originating
        // text control, caret and selection alive through that notification.
        if (_applyingPaneField || _suppress) return;
        _applyingPaneField = true;
        try { apply(); }
        finally { _applyingPaneField = false; }
    }

    private void RebuildRightPane()
    {
        if (_applyingPaneField || _rightPaneMode == WriteRightPaneMode.None) return;
        foreach (var child in RightPaneBody.Children.ToList()) child.Parent?.Remove(child);
        foreach (var child in RightPaneHeader.Children.ToList())
        {
            if (!ReferenceEquals(child, RightPaneCloseButton)) child.Parent?.Remove(child);
        }
        RightPaneTitle.Content = _rightPaneMode switch
        {
            WriteRightPaneMode.Properties => "Properties",
            WriteRightPaneMode.Styles => "Edit styles",
            WriteRightPaneMode.Review when _editor is { } owner =>
                $"Review · {owner.Document.Comments.Count + owner.Document.Suggestions.Count(s => s.Status == WriteSuggestionStatus.Proposed)}",
            WriteRightPaneMode.Review => "Review",
            WriteRightPaneMode.Layout => "Document layout",
            WriteRightPaneMode.Versions => "Version history",
            WriteRightPaneMode.Collaborate => "Collaborate",
            WriteRightPaneMode.Print => "Print preview",
            WriteRightPaneMode.Tools => "Document tools",
            _ => "Properties"
        };
        // Re-insert title at column 0 (close button is column 2).
        RightPaneTitle.SetValue(HavenProperties.Column, 0);
        RightPaneHeader.Add(RightPaneTitle);
        if (_editor is null)
        {
            RightPaneBody.Add(Caption("Open a document to use this pane."));
            return;
        }

        switch (_rightPaneMode)
        {
            case WriteRightPaneMode.Properties: BuildPropertiesPane(); break;
            case WriteRightPaneMode.Styles: BuildStylesPane(_editor); break;
            case WriteRightPaneMode.Review: BuildReviewPane(); break;
            case WriteRightPaneMode.Layout: BuildLayoutPane(); break;
            case WriteRightPaneMode.Versions: BuildVersionsPane(); break;
            case WriteRightPaneMode.Collaborate: BuildCollaboratePane(); break;
            case WriteRightPaneMode.Print: BuildPrintPane(); break;
            case WriteRightPaneMode.Tools: BuildToolsPane(); break;
        }
    }

    /// <summary>Zoom percentage menu: exact presets plus Fit width, Fit page and Actual size (s8.B.b.ii.6). Zoom changes the viewport only.</summary>
    internal void OpenZoomMenu()
    {
        DismissPopup();
        var items = new List<PopupMenuItem>();
        foreach (var (label, zoom) in new[] { ("50%", .5), ("75%", .75), ("100%", 1d), ("125%", 1.25), ("150%", 1.5), ("200%", 2d) })
        {
            var target = zoom;
            var current = Math.Abs(DocumentSurface.Zoom - target) < .001;
            items.Add(new PopupMenuItem(label,
                () => OwnOriginalCallback(() => SetDocumentZoom(target)), IconKey: current ? "check" : "zoom-in"));
        }
        items.Add(new PopupMenuItem("Fit width", () => OwnOriginalCallback(() =>
        {
            DocumentSurface.ZoomToFitWidth();
            UpdateStats();
        })));
        items.Add(new PopupMenuItem("Fit page", () => OwnOriginalCallback(() =>
        {
            DocumentSurface.ZoomToFitPage();
            UpdateStats();
        })));
        items.Add(new PopupMenuItem("Actual size", () => OwnOriginalCallback(() => SetDocumentZoom(1))));
        ShowPopup(ZoomMenuButton, items, "Write.Status.Zoom.Menu", "Zoom options");
    }

    // ---- Properties (s8.B.b.iii.3) ----

    private void BuildPropertiesPane()
    {
        var editor = _editor!;
        var block = editor.SelectedBlock;
        var formatting = editor.FormattingAtSelection();
        var run = formatting.First;
        RightPaneBody.Add(Caption("Text selection"));
        var styles = editor.AvailableStyles;
        var styleIndex = block is null ? -1 : styles.FindIndex(value => value.Id.Equals(block.StyleId, StringComparison.OrdinalIgnoreCase));
        var style = Choice("Write.Properties.Style", "Style", styles.Select(value => value.Name).ToArray(), Math.Max(0, styleIndex));
        style.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (style.SelectedIndex >= 0 && style.SelectedIndex < styles.Count)
            {
                editor.ApplyStyle(styles[style.SelectedIndex].Id);
                RebuildAll();
            }
        });
        Searchable(style, Typography.Style);
        RightPaneBody.Add(style);
        if (editor.AllowsDirectEdit && !_hostReadOnly)
        {
            var modify = Btn("Write.Properties.EditStyles", "Edit styles");
            modify.IconKey = "pen";
            modify.Invoked += (_, _) => OwnOriginalCallback(OpenStyles);
            RightPaneBody.Add(modify);
        }

        var fontItems = CommonFonts.Contains(run?.FontFamily ?? "", StringComparer.OrdinalIgnoreCase)
            ? CommonFonts
            : [.. CommonFonts, run?.FontFamily ?? "Montserrat"];
        var fontIndex = Array.FindIndex(fontItems, value => value.Equals(run?.FontFamily, StringComparison.OrdinalIgnoreCase));
        var font = Choice("Write.Properties.Font", "Font", fontItems, Math.Max(0, fontIndex));
        font.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (font.SelectedItem is { } family) { editor.SetFontFamily(family); RebuildAll(); }
        });
        Searchable(font, Typography.Family);
        RightPaneBody.Add(font);

        var sizeItems = CommonSizes.Contains(Math.Round(run?.FontSize ?? 14).ToString(CultureInfo.InvariantCulture))
            ? CommonSizes
            : [.. CommonSizes, Math.Round(run?.FontSize ?? 14).ToString(CultureInfo.InvariantCulture)];
        var size = Choice("Write.Properties.Size", "Size", sizeItems,
            Math.Max(0, Array.IndexOf(sizeItems, Math.Round(run?.FontSize ?? 14).ToString(CultureInfo.InvariantCulture))));
        size.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (double.TryParse(size.SelectedItem, NumberStyles.Float, CultureInfo.InvariantCulture, out var points))
            {
                editor.SetFontSize(points);
                RebuildAll();
            }
        });
        Searchable(size, Typography.Size);
        RightPaneBody.Add(size);
        var marks = new List<string>();
        if (formatting.Bold) marks.Add("Bold");
        if (formatting.Italic) marks.Add("Italic");
        if (formatting.Underline) marks.Add("Underline");
        if (formatting.StrikeThrough) marks.Add("Strikethrough");
        if (marks.Count > 0) RightPaneBody.Add(Caption(string.Join(" · ", marks)));

        RightPaneBody.Add(Caption("Paragraph"));
        var spacingValues = new[] { "1.0", "1.15", "1.25", "1.5", "2.0" };
        var currentSpacing = block?.Paragraph.LineSpacing ?? 1.25;
        var spacingIndex = Math.Max(0, Array.IndexOf(spacingValues,
            spacingValues.OrderBy(value => Math.Abs(double.Parse(value, CultureInfo.InvariantCulture) - currentSpacing)).First()));
        var spacing = Choice("Write.Properties.LineSpacing", "Line spacing", spacingValues, spacingIndex);
        spacing.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (double.TryParse(spacing.SelectedItem, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                editor.SetLineSpacing(value);
                RebuildAll();
            }
        });
        RightPaneBody.Add(spacing);
        AddPropertiesNumberField("Write.Properties.SpaceBefore", "Spacing before (pt)", block?.Paragraph.SpaceBefore ?? 0, value => editor.SetSpaceBefore(value));
        AddPropertiesNumberField("Write.Properties.SpaceAfter", "Spacing after (pt)", block?.Paragraph.SpaceAfter ?? 8, value => editor.SetSpaceAfter(value));
        AddPropertiesToggle("Write.Properties.KeepWithNext", "Keep with next", block?.Paragraph.KeepWithNext == true, value => editor.SetKeepWithNext(value));
        AddPropertiesToggle("Write.Properties.KeepLinesTogether", "Keep lines together", block?.Paragraph.KeepLinesTogether != false, value => editor.SetKeepLinesTogether(value));
        AddPropertiesToggle("Write.Properties.WidowOrphan", "Widow/orphan control", block?.Paragraph.WidowOrphanControl != false, value => editor.SetWidowOrphanControl(value));
        if (_paneError is { } error)
        {
            var errorText = Caption(error);
            errorText.Name = "Write.Properties.Error";
            RightPaneBody.Add(errorText);
        }
        var reviewSelection = Btn("Write.Properties.ReviewSelection", "Review selection");
        reviewSelection.Invoked += (_, _) => OwnOriginalCallback(() => OpenReview("Comments"));
        RightPaneBody.Add(reviewSelection);
        if (block?.List is not null)
        {
            RightPaneBody.Add(Caption("List"));
            var listKind = Choice("Write.Properties.ListKind", "List kind", Enum.GetNames<NotesListKind>(), (int)block.List.Kind);
            listKind.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
            {
                if (Enum.TryParse<NotesListKind>(listKind.SelectedItem, out var kind))
                {
                    editor.SetListKind(kind);
                    RebuildAll();
                }
            });
            RightPaneBody.Add(listKind);
            AddPropertiesNumberField("Write.Properties.ListStart", "Start value", block.List.StartNumber, value => { _editor!.SetListStart((int)Math.Round(value)); });
        }
    }

    private void AddPropertiesNumberField(string name, string label, double value, Action<double> apply)
    {
        RightPaneBody.Add(Caption(label));
        var field = Field(name, label, "0");
        field.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        var error = Caption("Enter a number from 0 to 1,000.");
        error.Name = name + ".Error";
        error.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        // Hover, motion and keyboard focus are not document edits.
        field.TextChanged += (_, _) => OwnOriginalCallback(() =>
        {
            var valid = double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= 0 and <= 1000;
            error.SetValue(HavenProperties.Visibility, valid ? HavenVisibility.Collapsed : HavenVisibility.Visible);
            if (!valid || parsed == value) return;
            ApplyPaneField(() => { apply(parsed); value = parsed; });
        });
        RightPaneBody.Add(field);
        RightPaneBody.Add(error);
    }

    private void AddPropertiesToggle(string name, string label, bool isChecked, Action<bool> apply)
    {
        var row = new Container { Name = name + ".Row", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        var text = Caption(label);
        row.Add(text);
        var toggle = new Toggle { Name = name, IsChecked = isChecked };
        toggle.Accessibility.AccessibleName = label;
        toggle.SetValue(HavenProperties.Column, 1);
        toggle.CheckedChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (!_suppress) { apply(toggle.IsChecked); RebuildAll(); }
        });
        row.Add(toggle);
        RightPaneBody.Add(row);
    }

    // ---- Review (s8.B.b.iv.1-iv.5) ----

    private void BuildReviewPane()
    {
        var editor = _editor!;
        var views = _hostReadOnly || _editMode == WriteEditMode.View
            ? ReviewViews.Where(v => v is not ("AI edits" or "Sources")).ToArray() : ReviewViews;
        if (!views.Contains(_reviewFilter)) _reviewFilter = "Comments";
        var filter = Choice("Write.ReviewPane.Filter", "Review tools", views, Array.IndexOf(views, _reviewFilter));
        filter.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        filter.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (filter.SelectedItem is { } view) OpenReview(view);
        });
        RightPaneBody.Add(filter);
        switch (_reviewFilter)
        {
            case "Proofread": BuildDocumentCheckSection(editor); return;
            case "AI edits": BuildAiProposalSection(editor); return;
            case "Footnotes": BuildFootnotesSection(editor); return;
            case "Sources": BuildSourcesSection(editor); return;
            case "Read aloud": AddReadAloudControls(RightPaneBody); return;
        }

        var pending = editor.Document.Suggestions.Where(s => s.Status == WriteSuggestionStatus.Proposed && _reviewFilter != "Comments").ToList();
        var comments = editor.Document.Comments.Where(_ => _reviewFilter != "Suggestions").ToList();
        if (_reviewFilter == "Comments" && !_hostReadOnly) BuildNewCommentSection(editor);
        var total = pending.Count + comments.Count;
        if (total == 0)
        {
            RightPaneBody.Add(Caption(_reviewFilter switch
            {
                "Comments" => "No comments yet.",
                "Suggestions" when _editMode == WriteEditMode.Suggest => "Edit a passage to propose a change.",
                "Suggestions" => "Switch to Suggest and edit a passage to propose a change.",
                _ => "No suggestions or comments yet."
            }));
            return;
        }
        if (total > 1)
        {
            var nav = new Container { Name = "Write.ReviewPane.Nav", Layout = HavenLayout.Horizontal };
            var previous = Btn("Write.ReviewPane.Previous", "Previous");
            previous.Invoked += (_, _) => OwnOriginalCallback(() => NavigateReview(-1));
            nav.Add(previous);
            var next = Btn("Write.ReviewPane.Next", "Next");
            next.Invoked += (_, _) => OwnOriginalCallback(() => NavigateReview(1));
            nav.Add(next);
            RightPaneBody.Add(nav);
        }
        if (pending.Count > 1 && _editMode != WriteEditMode.View && !_hostReadOnly) BuildBulkReviewControls(pending);
        int ordinal = 0;
        foreach (var suggestion in pending) BuildSuggestionCard(suggestion, ordinal++);
        foreach (var comment in comments) BuildCommentCard(comment, ordinal++);
    }

    private bool _bulkConfirmAccept;
    private List<Guid> _bulkEnumerated = [];

    private void BuildBulkReviewControls(List<WriteSuggestion> pending)
    {
        var editor = _editor!;
        var row = new Container { Name = "Write.ReviewPane.Bulk", Layout = HavenLayout.Horizontal };
        var acceptAll = Btn("Write.ReviewPane.AcceptAll", $"Accept all ({pending.Count})", ButtonVariant.Primary);
        acceptAll.Invoked += (_, _) => OwnOriginalCallback(() => BeginBulkConfirm(accept: true, pending));
        row.Add(acceptAll);
        var dismissAll = Btn("Write.ReviewPane.DismissAll", $"Dismiss all ({pending.Count})");
        dismissAll.Invoked += (_, _) => OwnOriginalCallback(() => BeginBulkConfirm(accept: false, pending));
        row.Add(dismissAll);
        RightPaneBody.Add(row);
        if (_bulkEnumerated.Count == 0) return;

        // Enumerated confirmation (s8.B.b.iv.4): exactly the proposals listed
        // here are decided; later arrivals are never included automatically.
        var descriptions = pending.Where(value => _bulkEnumerated.Contains(value.Id))
            .Select(value => $"{value.Author}: {value.Kind} \u201C{TruncateReview(value.OriginalText)}\u201D");
        var staleCount = pending.Count(value => _bulkEnumerated.Contains(value.Id) && editor.AnchorStateOf(value) != WriteSuggestionAnchorState.Exact);
        RightPaneBody.Add(Caption($"Confirm: {(_bulkConfirmAccept ? "accept" : "dismiss")} {string.Join("; ", descriptions)}. "
            + (staleCount > 0 ? $"{staleCount} stale item(s) cannot be accepted and will be skipped." : "All enumerated items are ready.")));
        var confirmRow = new Container { Name = "Write.ReviewPane.BulkConfirm", Layout = HavenLayout.Horizontal };
        var confirm = Btn("Write.ReviewPane.BulkConfirmApply", _bulkConfirmAccept ? "Confirm accept" : "Confirm dismiss", ButtonVariant.Primary);
        confirm.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            var ids = _bulkEnumerated.ToArray();
            _bulkEnumerated = [];
            var applied = 0;
            foreach (var id in ids)
            {
                if (_bulkConfirmAccept ? editor.AcceptSuggestion(id) : editor.DismissSuggestion(id)) applied++;
            }
            RebuildAll();
            SetStatus($"{(_bulkConfirmAccept ? "Accepted" : "Dismissed")} {applied} of {ids.Length} enumerated proposal(s). Later proposals are untouched.");
        });
        confirmRow.Add(confirm);
        var cancel = Btn("Write.ReviewPane.BulkCancel", "Cancel");
        cancel.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _bulkEnumerated = [];
            RebuildRightPane();
            SetStatus("Bulk decision cancelled. All proposals are unchanged.");
        });
        confirmRow.Add(cancel);
        RightPaneBody.Add(confirmRow);
    }

    private void BeginBulkConfirm(bool accept, List<WriteSuggestion> pending)
    {
        _bulkConfirmAccept = accept;
        _bulkEnumerated = pending.Select(value => value.Id).ToList();
        RebuildRightPane();
    }

    private void BuildAiProposalSection(WriteDocumentEditor editor)
    {
        RightPaneBody.Add(Caption($"AI proposal · {editor.Statistics.Words} words in document"));
        var modelIndex = _aiModels.ToList().FindIndex(value => value.Equals(_selectedAiModel, StringComparison.Ordinal));
        var aiModel = Choice("Write.Review.AiModel", "AI model", _aiModels, modelIndex);
        aiModel.SelectionChanged += (_, _) => OwnOriginalCallback(() => { _selectedAiModel = aiModel.SelectedItem ?? string.Empty; });
        RightPaneBody.Add(aiModel);
        var aiInstruction = Field("Write.Review.AiInstruction", "AI edit instruction", "Describe the edit");
        aiInstruction.Text = _aiInstruction;
        aiInstruction.TextChanged += (_, _) => OwnOriginalCallback(() => { _aiInstruction = aiInstruction.Text; });
        RightPaneBody.Add(aiInstruction);
        var aiContextRow = new Container { Name = "Write.Review.AiContextRow", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        aiContextRow.Add(Caption("Allow full document context"));
        var aiContext = new Toggle { Name = "Write.Review.AiContext", IsChecked = _allowAiDocumentContext };
        aiContext.Accessibility.AccessibleName = "Allow full document context for AI proposal";
        aiContext.SetValue(HavenProperties.Column, 1);
        aiContext.CheckedChanged += (_, _) => OwnOriginalCallback(() => { _allowAiDocumentContext = aiContext.IsChecked; });
        aiContextRow.Add(aiContext);
        RightPaneBody.Add(aiContextRow);
        var propose = Btn("Write.Review.AiPropose", "Propose edit", ButtonVariant.Primary);
        propose.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _aiInstruction = aiInstruction.Text;
            if (string.IsNullOrWhiteSpace(_aiInstruction) || string.IsNullOrWhiteSpace(_selectedAiModel))
            {
                SetStatus("Choose a model and describe the edit first.");
                return;
            }
            AiProposalRequested?.Invoke(_aiInstruction.Trim(), _allowAiDocumentContext, _selectedAiModel);
        });
        RightPaneBody.Add(propose);
        if (_pendingAiChange is { Status: NotesAiChangeStatus.Proposed } pending)
        {
            RightPaneBody.Add(Caption("Original"));
            var original = Field("Write.Review.AiOriginal", "Original content", "Original");
            original.Text = pending.OriginalContent;
            original.Multiline = true;
            original.SetValue(HavenProperties.Enabled, false);
            RightPaneBody.Add(original);
            RightPaneBody.Add(Caption("Proposed"));
            var proposed = Field("Write.Review.AiProposed", "Proposed content", "Proposal");
            proposed.Text = pending.ProposedContent;
            proposed.Multiline = true;
            proposed.SetValue(HavenProperties.Enabled, false);
            RightPaneBody.Add(proposed);
            RightPaneBody.Add(Caption(string.IsNullOrWhiteSpace(pending.Explanation) ? "AI proposal ready for review. Nothing has been applied." : pending.Explanation));
            var apply = Btn("Write.Review.AiApply", "Apply proposal", ButtonVariant.Primary);
            apply.Invoked += (_, _) => OwnOriginalCallback(() => { if (ApplyPendingAiChange()) AiApplyRequested?.Invoke(this, EventArgs.Empty); });
            RightPaneBody.Add(apply);
            var reject = Btn("Write.Review.AiReject", "Reject proposal", ButtonVariant.Danger);
            reject.Invoked += (_, _) => OwnOriginalCallback(() => { if (RejectPendingAiChange()) AiRejectRequested?.Invoke(this, EventArgs.Empty); });
            RightPaneBody.Add(reject);
        }
    }

    private void BuildNewCommentSection(WriteDocumentEditor editor)
    {
        var anchor = editor.CommentTarget();
        var scope = anchor is { Passage.Length: > 0 } selected ? $"“{TruncateReview(selected.Passage)}”" : "Current paragraph";
        if (editor.HasDocumentSelection && editor.DocumentAnchor?.BlockId != editor.DocumentCaret.BlockId)
            scope = "First paragraph · " + scope;
        RightPaneBody.Add(Caption(scope));
        var comment = Field("Write.Review.Comment", "Comment", "Write a comment");
        comment.Text = _comment;
        comment.TextChanged += (_, _) => OwnOriginalCallback(() => { _comment = comment.Text; });
        RightPaneBody.Add(comment);
        var addComment = Btn("Write.Review.AddComment", "Add comment", ButtonVariant.Primary);
        addComment.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _comment = comment.Text;
            if (string.IsNullOrWhiteSpace(_comment))
            {
                SetStatus("Write a comment first.");
                return;
            }
            if (anchor is null || anchor != editor.CommentTarget())
            {
                SetStatus("The selected passage changed. Check the new selection before commenting.");
                RebuildRightPane();
                return;
            }
            editor.AddComment(_comment);
            _comment = string.Empty;
            RebuildAll();
        });
        RightPaneBody.Add(addComment);
    }

    private void BuildSourcesSection(WriteDocumentEditor editor)
    {
        RightPaneBody.Add(Caption($"Sources ({editor.Document.Citations.Count})"));
        var sourceTitle = Field("Write.Review.SourceTitle", "Source title", "Source title");
        sourceTitle.Text = _citationTitle;
        sourceTitle.TextChanged += (_, _) => OwnOriginalCallback(() => { _citationTitle = sourceTitle.Text; });
        RightPaneBody.Add(sourceTitle);
        var authors = Field("Write.Review.Authors", "Source authors", "Authors");
        authors.Text = _citationAuthors;
        authors.TextChanged += (_, _) => OwnOriginalCallback(() => { _citationAuthors = authors.Text; });
        RightPaneBody.Add(authors);
        var url = Field("Write.Review.Url", "Source URL", "https://");
        url.Text = _citationUrl;
        url.TextChanged += (_, _) => OwnOriginalCallback(() => { _citationUrl = url.Text; });
        RightPaneBody.Add(url);
        var cite = Btn("Write.Review.AddSource", "Add source and cite selection");
        cite.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _citationTitle = sourceTitle.Text;
            _citationAuthors = authors.Text;
            _citationUrl = url.Text;
            var before = editor.Document.Citations.Count;
            editor.AddCitation(_citationTitle, _citationAuthors, _citationUrl);
            if (editor.Document.Citations.Count > before)
            {
                _citationTitle = _citationAuthors = _citationUrl = string.Empty;
                RebuildAll();
            }
            else SetStatus("Enter a source title or URL first.");
        });
        RightPaneBody.Add(cite);
        foreach (var citation in editor.Document.Citations)
        {
            RightPaneBody.Add(Caption($"{citation.Key} · {citation.Title} ({citation.Authors})"));
        }
    }

    private void BuildFootnotesSection(WriteDocumentEditor editor)
    {
        var footnotes = editor.FootnotesInDocumentOrder();
        RightPaneBody.Add(Caption($"Footnotes ({footnotes.Count})"));
        foreach (var endnote in editor.EndnotesInDocumentOrder())
        {
            var endMarker = editor.FootnoteMarker(endnote);
            RightPaneBody.Add(Caption($"Endnote {endMarker}: {TruncateReview(endnote.Text)} (renders at the end of its section in Continuous view)"));
        }
        foreach (var footnote in footnotes)
        {
            var marker = editor.FootnoteMarker(footnote);
            var row = new Container { Name = $"Write.ReviewPane.Footnote.{footnote.Id:N}", Layout = HavenLayout.Vertical };
            row.SetValue(HavenProperties.Gap, HavenLength.Px(4));
            var reveal = Btn($"Write.ReviewPane.Footnote.{footnote.Id:N}.Reveal", $"{marker}. {TruncateReview(footnote.Text)}");
            reveal.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
            var blockId = footnote.BlockId;
            var offset = footnote.Offset;
            reveal.Invoked += (_, _) => OwnOriginalCallback(() => RevealSuggestionRange(blockId, offset, offset));
            row.Add(reveal);
            var delete = Btn($"Write.ReviewPane.Footnote.{footnote.Id:N}.Delete", $"Delete footnote {marker} and its marker", ButtonVariant.Danger);
            delete.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (editor.DeleteFootnote(footnote.Id))
                {
                    RebuildAll();
                    SetStatus($"Deleted footnote {marker}; later notes renumber automatically. Undo restores it.");
                }
            });
            row.Add(delete);
            RightPaneBody.Add(row);
        }
    }

    private void BuildDocumentCheckSection(WriteDocumentEditor editor)
    {
        if (_spellChecker?.IsAvailable != true)
            RightPaneBody.Add(Caption("Spelling is unavailable. Install a local dictionary to enable it."));
        var marks = editor.Proofing(_spellChecker).Where(DocumentSurface.ShowProofMark).Take(21).ToList();
        RightPaneBody.Add(Caption(marks.Count switch
        {
            0 => "No spelling or grammar flags.",
            > 20 => "First 20 spelling and grammar flags",
            _ => $"Spelling and grammar · {marks.Count}"
        }));
        foreach (var mark in marks.Take(20))
        {
            var key = $"Write.ReviewPane.Spell.{mark.BlockId:N}.{mark.Start}";
            var reveal = Btn(key, $"{mark.Reason} · {TruncateReview(mark.Original.Trim())}");
            reveal.Invoked += (_, _) => OwnOriginalCallback(() => RevealSuggestionRange(mark.BlockId, mark.Start, mark.End));
            RightPaneBody.Add(reveal);
            if (_editMode == WriteEditMode.View || _hostReadOnly) continue;
            int ordinal = 0;
            foreach (var replacement in mark.Choices(_spellChecker))
            {
                var replace = Btn($"{key}.Replace.{ordinal++}", CorrectionLabel(replacement));
                replace.Invoked += (_, _) => OwnOriginalCallback(() => ApplyCorrection(mark, replacement));
                RightPaneBody.Add(replace);
            }
            if (mark.Spelling)
            {
                var ignore = Btn($"{key}.Ignore", "Add to dictionary");
                ignore.Invoked += (_, _) => OwnOriginalCallback(() => RememberWord(mark.Original));
                RightPaneBody.Add(ignore);
            }
        }
        var issues = editor.DocumentCheckIssues();
        RightPaneBody.Add(Caption($"Document check · {issues.Count}"));
        int issueNumber = 0;
        foreach (var issue in issues)
        {
            var reveal = Btn($"Write.ReviewPane.Check.{issue.BlockId:N}.{issue.Kind}.{issueNumber++}", issue.Message);
            reveal.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
            var blockId = issue.BlockId;
            reveal.Invoked += (_, _) => OwnOriginalCallback(() => RevealSuggestionRange(blockId, 0, 0));
            RightPaneBody.Add(reveal);
        }
    }

    private void BuildSuggestionCard(WriteSuggestion suggestion, int ordinal)
    {
        var editor = _editor!;
        var anchor = editor.AnchorStateOf(suggestion);
        var card = new Container { Name = $"Write.ReviewPane.Suggestion.{suggestion.Id:N}", Layout = HavenLayout.Vertical };
        card.SetValue(HavenProperties.Background, "Surface");
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        card.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var reveal = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Reveal",
            $"{suggestion.Author} · {suggestion.Kind} suggestion");
        reveal.Accessibility.AccessibleName = $"Reveal suggestion by {suggestion.Author}: {TruncateReview(suggestion.OriginalText)}";
        reveal.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        reveal.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _reviewSelectedIndex = ordinal;
            RevealSuggestion(suggestion);
        });
        card.Add(reveal);
        if (suggestion.Format != WriteSuggestionFormat.None)
        {
            card.Add(Caption($"{suggestion.Format} {(suggestion.ProposedFormatEnabled ? "on" : "off")} · \u201C{TruncateReview(suggestion.OriginalText)}\u201D"));
        }
        else
        {
            card.Add(Caption($"\u201C{TruncateReview(suggestion.OriginalText)}\u201D \u2192 \u201C{TruncateReview(suggestion.ProposedText)}\u201D"));
        }
        if (anchor != WriteSuggestionAnchorState.Exact)
        {
            card.Add(Caption("Anchor changed since this suggestion was made. Refresh to re-find it, or select the original text and reattach."));
            var refresh = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Refresh", "Refresh change");
            refresh.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                var refreshed = editor.TryRefreshSuggestionAnchor(suggestion.Id);
                RebuildAll();
                SetStatus(refreshed
                    ? "Suggestion anchor refreshed. It can now be accepted."
                    : "Could not refresh this anchor: the original text was not found exactly once. Select the original text and choose Reattach to selection.");
            });
            card.Add(refresh);
            var reattach = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Reattach", "Reattach to selection");
            reattach.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                var caret = editor.DocumentCaret;
                if (editor.DocumentAnchor is not { } anchorPosition || anchorPosition.BlockId != caret.BlockId || !editor.HasDocumentSelection)
                {
                    SetStatus("Select the original passage first, then choose Reattach to selection.");
                    return;
                }
                var start = Math.Min(anchorPosition.Offset, caret.Offset);
                var end = Math.Max(anchorPosition.Offset, caret.Offset);
                var block = editor.TextBlocks().FirstOrDefault(value => value.Id == caret.BlockId);
                var expected = block is null ? string.Empty
                    : block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
                expected = expected.Length >= end ? expected[start..end] : string.Empty;
                var reattached = editor.ReattachSuggestion(suggestion.Id, caret.BlockId, start, end, expected);
                RebuildAll();
                SetStatus(reattached
                    ? "Suggestion reattached to your selection."
                    : "That selection does not match the suggestion's original text, so it was not reattached.");
            });
            card.Add(reattach);
        }
        var actions = new Container { Name = $"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Actions", Layout = HavenLayout.Horizontal };
        var accept = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Accept", "Accept", ButtonVariant.Primary);
        accept.IconKey = "check";
        accept.SetValue(HavenProperties.Enabled, anchor == WriteSuggestionAnchorState.Exact && _editMode != WriteEditMode.View);
        accept.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.AcceptSuggestion(suggestion.Id))
            {
                RebuildAll();
                SetStatus("Suggestion accepted.");
            }
            else SetStatus("That suggestion could not be accepted. Refresh or reattach its anchor first.");
        });
        actions.Add(accept);
        var dismiss = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.Dismiss", "Dismiss");
        dismiss.IconKey = "close";
        dismiss.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.DismissSuggestion(suggestion.Id))
            {
                RebuildAll();
                SetStatus("Suggestion dismissed. The original is unchanged.");
            }
        });
        actions.Add(dismiss);
        var copyLink = Btn($"Write.ReviewPane.Suggestion.{suggestion.Id:N}.CopyLink", "Copy link");
        copyLink.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            ClipboardTextRequested?.Invoke($"9to1-write://document/{editor.Document.Id:N}/suggestion/{suggestion.Id:N}");
            SetStatus("Suggestion link copied.");
        });
        actions.Add(copyLink);
        card.Add(actions);
        RightPaneBody.Add(card);
    }

    private void BuildCommentCard(NotesComment comment, int ordinal)
    {
        var editor = _editor!;
        var card = new Container { Name = $"Write.ReviewPane.Comment.{comment.Id:N}", Layout = HavenLayout.Vertical };
        card.SetValue(HavenProperties.Background, "Surface");
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        card.SetValue(HavenProperties.Padding, HavenThickness.Parse("10px"));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var block = editor.Blocks().FirstOrDefault(value => value.Id == comment.BlockId);
        var excerpt = block is null
            ? "Original passage unavailable (its anchor was deleted)."
            : ExcerptOf(block, comment.StartOffset, comment.EndOffset);
        var reveal = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.Reveal", $"{comment.Author} · Comment · {comment.State}");
        reveal.Accessibility.AccessibleName = $"Reveal comment by {comment.Author}";
        reveal.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        reveal.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _reviewSelectedIndex = ordinal;
            if (block is not null) RevealSuggestionRange(comment.BlockId, comment.StartOffset, comment.EndOffset);
            else SetStatus("This comment's anchor block no longer exists; its excerpt is shown here.");
        });
        card.Add(reveal);
        card.Add(Caption($"\u201C{TruncateReview(excerpt)}\u201D"));
        card.Add(Caption(comment.Text));
        foreach (var reply in comment.Replies)
        {
            card.Add(Caption($"{reply.Author}: {reply.Text}"));
        }
        var replyField = Field($"Write.ReviewPane.Comment.{comment.Id:N}.ReplyText", "Reply to comment", "Reply…");
        card.Add(replyField);
        var actions = new Container { Name = $"Write.ReviewPane.Comment.{comment.Id:N}.Actions", Layout = HavenLayout.Horizontal };
        var replyButton = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.Reply", "Reply");
        replyButton.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.ReplyToComment(comment.Id, replyField.Text))
            {
                SetStatus("Reply added.");
                RebuildAll();
            }
            else SetStatus("Write a reply first.");
        });
        actions.Add(replyButton);
        var resolved = comment.State == NotesCommentState.Resolved;
        var toggle = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.ResolveToggle", resolved ? "Reopen" : "Resolve");
        toggle.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            editor.SetCommentResolved(comment.Id, !resolved);
            SetStatus(resolved ? "Comment reopened." : "Comment resolved.");
            RebuildAll();
        });
        actions.Add(toggle);
        var more = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.More", "");
        DocumentOmnibar.ConfigureCommand(more, "more", "Comment actions");
        var editField = Field($"Write.ReviewPane.Comment.{comment.Id:N}.EditText", "Edit comment", "Comment text");
        editField.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        editField.Text = comment.Text;
        card.Add(editField);
        var saveEdit = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.SaveEdit", "Save edit");
        saveEdit.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.EditComment(comment.Id, editField.Text))
            {
                RebuildAll();
                SetStatus("Comment updated.");
            }
            else SetStatus("Comment text was unchanged or empty; nothing was saved.");
        });
        saveEdit.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        card.Add(saveEdit);
        more.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            DismissPopup();
            ShowPopup(more,
            [
                new("Edit comment", () => OwnOriginalCallback(() =>
                {
                    editField.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
                    saveEdit.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
                }), IconKey: "pen"),
                new("Copy link", () => OwnOriginalCallback(() =>
                {
                    ClipboardTextRequested?.Invoke($"9to1-write://document/{editor.Document.Id:N}/comment/{comment.Id:N}");
                    SetStatus("Comment link copied.");
                }), IconKey: "copy"),
                new("Delete comment", () => OwnOriginalCallback(() =>
                {
                    editor.DeleteComment(comment.Id);
                    RebuildAll();
                    SetStatus("Comment deleted. Undo to restore.");
                }), Destructive: true)
            ], $"Write.ReviewPane.Comment.{comment.Id:N}.Menu", "Comment actions");
        });
        actions.Add(more);
        if (block is null)
        {
            var reattach = Btn($"Write.ReviewPane.Comment.{comment.Id:N}.Reattach", "Reattach to selection");
            reattach.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                var caret = editor.DocumentCaret;
                if (editor.DocumentAnchor is not { } anchor || anchor.BlockId != caret.BlockId || !editor.HasDocumentSelection)
                {
                    SetStatus("Select the passage this comment belongs to, then choose Reattach to selection.");
                    return;
                }
                var start = Math.Min(anchor.Offset, caret.Offset);
                var end = Math.Max(anchor.Offset, caret.Offset);
                var targetBlock = editor.TextBlocks().FirstOrDefault(value => value.Id == caret.BlockId);
                var expected = targetBlock is null ? string.Empty
                    : (targetBlock.Runs.Count > 0 ? string.Concat(targetBlock.Runs.Select(run => run.Text)) : targetBlock.PlainText);
                expected = expected.Length >= end ? expected[start..end] : string.Empty;
                var ok = editor.ReattachComment(comment.Id, caret.BlockId, start, end, expected);
                RebuildAll();
                SetStatus(ok ? "Comment reattached to your selection." : "Reattachment refused: the selected text could not be verified. Nothing changed.");
            });
            card.Add(reattach);
        }
        card.Add(actions);
        RightPaneBody.Add(card);
    }

    private void NavigateReview(int direction)
    {
        var editor = _editor;
        if (editor is null) return;
        var targets = new List<Action>();
        if (_reviewFilter != "Comments")
        {
            foreach (var suggestion in editor.Document.Suggestions.Where(value => value.Status == WriteSuggestionStatus.Proposed).ToList())
            {
                var captured = suggestion;
                targets.Add(() => RevealSuggestion(captured));
            }
        }
        if (_reviewFilter != "Suggestions")
        {
            foreach (var comment in editor.Document.Comments.ToList())
            {
                var captured = comment;
                targets.Add(() => RevealSuggestionRange(captured.BlockId, captured.StartOffset, captured.EndOffset));
            }
        }
        if (targets.Count == 0)
        {
            SetStatus("No changes to navigate.");
            return;
        }
        _reviewSelectedIndex = _reviewSelectedIndex < 0
            ? (direction > 0 ? 0 : targets.Count - 1)
            : (_reviewSelectedIndex + direction + targets.Count) % targets.Count;
        targets[_reviewSelectedIndex]();
        RebuildRightPane();
    }

    private void RevealSuggestion(WriteSuggestion suggestion) =>
        RevealSuggestionRange(suggestion.BlockId, suggestion.StartOffset, suggestion.EndOffset);

    private void RevealSuggestionRange(Guid blockId, int start, int end)
    {
        if (_editor is null) return;
        var block = _editor.Blocks().FirstOrDefault(value => value.Id == blockId);
        if (block is null)
        {
            SetStatus("That passage no longer exists in the document.");
            return;
        }
        _editor.SetDocumentCaret(blockId, Math.Max(0, start));
        if (end > start) _editor.SetDocumentCaret(blockId, end, extendSelection: true);
        DocumentSurface.InvalidateDocument();
        RevealBlock(blockId);
        RebuildSectionsPane();
        RefreshCommands();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string ExcerptOf(NotesBlock block, int start, int end)
    {
        var text = block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        return text[start..end];
    }

    private static string TruncateReview(string text) => text.Length <= 64 ? text : text[..64] + "\u2026";

    // ---- Layout (s8.B.b.ii.7) ----

    private void BuildLayoutPane()
    {
        var editor = _editor!;
        var selectedSection = editor.SelectedSection;
        var scope = Choice("Write.LayoutPane.Scope", "Layout scope",
            ["Whole document", $"Selected section: {(string.IsNullOrWhiteSpace(selectedSection?.Title) ? "Section 1" : selectedSection!.Title)}"],
            _layoutScopeSection && selectedSection is not null ? 1 : 0);
        scope.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            _layoutScopeSection = scope.SelectedIndex == 1;
            RebuildRightPane();
        });
        RightPaneBody.Add(scope);
        var setup = _layoutScopeSection && selectedSection is not null
            ? editor.EffectivePageSetup(selectedSection)
            : editor.Document.PageSetup;
        var preset = Choice("Write.LayoutPane.Preset", "Page size",
            ["A4", "Letter", "Custom"],
            setup.WidthPoints == 612 && setup.HeightPoints == 792 ? 1
            : setup.WidthPoints == 595 && setup.HeightPoints == 842 ? 0 : 2);
        RightPaneBody.Add(preset);
        var width = LayoutNumberField("Write.LayoutPane.Width", "Width (pt)", setup.WidthPoints);
        var height = LayoutNumberField("Write.LayoutPane.Height", "Height (pt)", setup.HeightPoints);
        var orientation = Choice("Write.LayoutPane.Orientation", "Orientation",
            ["Portrait", "Landscape"],
            setup.Orientation.Equals("Landscape", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        RightPaneBody.Add(orientation);
        var margins = new[]
        {
            LayoutNumberField("Write.LayoutPane.MarginTop", "Top margin (pt)", setup.MarginTopPoints),
            LayoutNumberField("Write.LayoutPane.MarginBottom", "Bottom margin (pt)", setup.MarginBottomPoints),
            LayoutNumberField("Write.LayoutPane.MarginLeft", "Left margin (pt)", setup.MarginLeftPoints),
            LayoutNumberField("Write.LayoutPane.MarginRight", "Right margin (pt)", setup.MarginRightPoints)
        };
        var presetValues = new Dictionary<string, (double Width, double Height)>
        {
            ["A4"] = (595, 842),
            ["Letter"] = (612, 792)
        };
        preset.SelectionChanged += (_, _) => OwnOriginalCallback(() =>
        {
            if (preset.SelectedItem is { } item && presetValues.TryGetValue(item, out var size))
            {
                width.Text = size.Width.ToString("0", CultureInfo.InvariantCulture);
                height.Text = size.Height.ToString("0", CultureInfo.InvariantCulture);
            }
        });
        var preview = Caption(setup.WidthPoints.ToString("0", CultureInfo.InvariantCulture) + " \u00D7 " + setup.HeightPoints.ToString("0", CultureInfo.InvariantCulture) + " pt");
        preview.Name = "Write.LayoutPane.Preview";
        RightPaneBody.Add(preview);
        if (_paneError is { } error)
        {
            var errorText = Caption(error);
            errorText.Name = "Write.LayoutPane.Error";
            RightPaneBody.Add(errorText);
        }
        RightPaneBody.Add(Caption("Page numbers"));
        var numberFormat = Choice("Write.LayoutPane.PageNumberFormat", "Page number format",
            ["Decimal", "LowerRoman", "UpperRoman", "LowerAlpha", "UpperAlpha"],
            Math.Max(0, new[] { "Decimal", "LowerRoman", "UpperRoman", "LowerAlpha", "UpperAlpha" }.IndexOf(setup.PageNumberFormat)));
        RightPaneBody.Add(numberFormat);
        var numberStart = Field("Write.LayoutPane.PageNumberStart", "Starting page number", "1");
        numberStart.Text = setup.PageNumberStart.ToString(System.Globalization.CultureInfo.InvariantCulture);
        numberStart.SetValue(HavenProperties.Width, HavenLength.Px(120));
        RightPaneBody.Add(numberStart);
        var applyNumbering = Btn("Write.LayoutPane.ApplyNumbering", "Apply page numbering");
        applyNumbering.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (!int.TryParse(numberStart.Text, out var start) || start < 1 || start > 100000)
            {
                _paneError = "Enter a starting page number between 1 and 100000. Numbering is unchanged.";
                RebuildRightPane();
                return;
            }
            var scoped = _layoutScopeSection ? editor.SelectedSection : null;
            if (editor.SetPageNumbering(numberFormat.SelectedItem, start, scoped?.Id))
            {
                RebuildAll();
                SetStatus(scoped is not null ? "Page numbering updated for the selected section." : "Page numbering updated for the document.");
            }
        });
        RightPaneBody.Add(applyNumbering);
        RightPaneBody.Add(Caption($"Header and footer apply to section '{(string.IsNullOrWhiteSpace(selectedSection?.Title) ? "Section 1" : selectedSection!.Title)}'. Page-number fields stay fields; hiding decoration in Continuous does not delete them."));
        var headerField = Field("Write.LayoutPane.SectionHeader", "Section header text", "Header text");
        headerField.Text = selectedSection?.Header ?? string.Empty;
        headerField.TextChanged += (_, _) => OwnOriginalCallback(() =>
        {
            ApplyPaneField(() => editor.SetSectionHeaderFooter(header: true, headerField.Text));
        });
        RightPaneBody.Add(headerField);
        var footerField = Field("Write.LayoutPane.SectionFooter", "Section footer text", "Footer text");
        footerField.Text = selectedSection?.Footer ?? string.Empty;
        footerField.TextChanged += (_, _) => OwnOriginalCallback(() =>
        {
            ApplyPaneField(() => editor.SetSectionHeaderFooter(header: false, footerField.Text));
        });
        RightPaneBody.Add(footerField);

        var apply = Btn("Write.LayoutPane.Apply", "Apply", ButtonVariant.Primary);
        apply.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            var values = new[] { width, height, margins[0], margins[1], margins[2], margins[3] };
            var parsed = new double[values.Length];
            for (var index = 0; index < values.Length; index++)
            {
                if (!double.TryParse(values[index].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[index])
                    || parsed[index] < 0 || parsed[index] > 5760)
                {
                    _paneError = "Correct the highlighted values: enter dimensions between 0 and 5760 pt. Nothing was applied.";
                    RebuildRightPane();
                    return;
                }
            }
            var landscape = orientation.SelectedIndex == 1;
            var scopedSection = _layoutScopeSection ? editor.SelectedSection : null;
            var ok = scopedSection is not null
                ? editor.ApplyPageLayoutToSection(scopedSection.Id, parsed[0], parsed[1], landscape ? "Landscape" : "Portrait", parsed[2], parsed[3], parsed[4], parsed[5])
                : editor.ApplyPageLayout(parsed[0], parsed[1], landscape ? "Landscape" : "Portrait", parsed[2], parsed[3], parsed[4], parsed[5]);
            _paneError = ok ? null : "Those dimensions are not supported. Correct them and apply again; the last layout is unchanged.";
            if (ok) SetStatus(scopedSection is not null ? $"Page layout applied to section '{scopedSection.Title}'." : "Page layout applied to the whole document.");
            RebuildAll();
        });
        RightPaneBody.Add(apply);
        var cancel = Btn("Write.LayoutPane.Cancel", "Cancel");
        cancel.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            _paneError = null;
            RebuildRightPane();
            SetStatus("Layout unchanged.");
        });
        RightPaneBody.Add(cancel);
    }

    private Input LayoutNumberField(string name, string label, double value)
    {
        RightPaneBody.Add(Caption(label));
        var field = Field(name, label, "0");
        field.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        field.SetValue(HavenProperties.Width, HavenLength.Px(160));
        RightPaneBody.Add(field);
        return field;
    }

    // ---- Collaborate (s8.B.b.iv.6, local document record) ----

    private void BuildCollaboratePane()
    {
        var editor = _editor!;
        var collaborators = editor.Document.Collaboration.Collaborators;
        RightPaneBody.Add(Caption(collaborators.Count == 0
            ? "Only you are editing this document. People you add are recorded on the document; live presence and invites are provided by the shared collaboration owner."
            : $"{collaborators.Count} collaborator(s) recorded on this document. Agent proposals appear in Review under their author name."));
        foreach (var collaborator in collaborators)
        {
            var row = new Container { Name = $"Write.Collaborate.Row.{collaborator.Id}", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto", Rows = "Auto" };
            row.Add(Caption($"{collaborator.DisplayName} · {collaborator.Role}"));
            var roleButton = Btn($"Write.Collaborate.Role.{collaborator.Id}", collaborator.Role == "Editor" ? "Make viewer" : "Make editor");
            var collaboratorId = collaborator.Id;
            roleButton.SetValue(HavenProperties.Column, 1);
            roleButton.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                var current = editor.Document.Collaboration.Collaborators.FirstOrDefault(value => value.Id == collaboratorId);
                if (current is not null && editor.SetCollaboratorRole(collaboratorId, current.Role == "Editor" ? "Viewer" : "Editor"))
                    RebuildAll();
            });
            row.Add(roleButton);
            var remove = Btn($"Write.Collaborate.Remove.{collaboratorId}", "Remove", ButtonVariant.Danger);
            remove.SetValue(HavenProperties.Column, 2);
            remove.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (editor.RemoveCollaborator(collaboratorId))
                {
                    RebuildAll();
                    SetStatus("Collaborator removed from this document.");
                }
            });
            row.Add(remove);
            RightPaneBody.Add(row);
        }
        var name = Field("Write.Collaborate.Name", "Collaborator name", "Name");
        RightPaneBody.Add(name);
        var role = Choice("Write.Collaborate.RoleChoice", "Access", ["Viewer", "Editor"], 0);
        RightPaneBody.Add(role);
        var add = Btn("Write.Collaborate.Add", "Add collaborator", ButtonVariant.Primary);
        add.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (editor.AddCollaborator(name.Text, role.SelectedItem))
            {
                RebuildAll();
                SetStatus($"Added '{name.Text?.Trim()}' as {role.SelectedItem}.");
            }
            else SetStatus("Enter a name that is not already listed.");
        });
        RightPaneBody.Add(add);
    }

    // ---- Print preview (s8.B.b.v.3) ----

    private void BuildPrintPane()
    {
        var editor = _editor!;
        var laidPages = DocumentSurface.LaidOutPages.Count;
        var logicalPages = Math.Max(1, editor.Document.Sections.Sum(section => section.Pages.Count));
        var pageCount = editor.View == WriteDocumentView.Continuous ? logicalPages : Math.Max(laidPages, 1);
        // In Continuous view there is no laid-out pagination, so the count
        // is the document's logical pages — presenting it as printed preview
        // pages would mislead for long documents (one logical page can print
        // as many). Say so honestly; printed pagination follows the setup.
        var pageSummary = editor.View == WriteDocumentView.Continuous
            ? $"Document pages: {logicalPages}; printed pagination follows the page setup above."
            : $"Preview pages: {pageCount}.";
        RightPaneBody.Add(Caption($"Print uses the document's page setup ({editor.Document.PageSetup.WidthPoints:0} \u00D7 {editor.Document.PageSetup.HeightPoints:0} pt) even in Continuous view. {pageSummary}"));
        var pageRow = new Container { Name = "Write.Print.Pages", Layout = HavenLayout.Wrap };
        pageRow.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var previewPages = editor.Document.Sections.SelectMany(section => section.Pages).ToList();
        for (var pageNumber = 1; pageNumber <= Math.Min(pageCount, 24); pageNumber++)
        {
            var target = pageNumber;
            var lineCount = Math.Min(12, System.Linq.Enumerable.ElementAtOrDefault(previewPages, target - 1)?.Blocks.Count ?? 0);
            var thumbnail = new PrintThumbnailElement(pageNumber, lineCount)
            {
                Name = $"Write.Print.Page.{pageNumber}",
                RevealRequested = () => OwnOriginalCallback(() =>
                {
                    var firstBlock = System.Linq.Enumerable.ElementAtOrDefault(previewPages, target - 1)?.Blocks.FirstOrDefault();
                    if (firstBlock is not null) RevealSectionBlock(firstBlock.Id);
                })
            };
            thumbnail.Accessibility.AccessibleName = $"Print preview page {pageNumber}";
            pageRow.Add(thumbnail);
        }
        RightPaneBody.Add(pageRow);
        RightPaneBody.Add(Caption("Destination: system print host. Printing uses the document's page setup above; any failure is reported here and these settings are kept."));
        var copies = Field("Write.Print.Copies", "Copies", "1");
        copies.Text = "1";
        RightPaneBody.Add(copies);
        var range = Field("Write.Print.Range", "Page range", "All pages");
        RightPaneBody.Add(range);
        var comments = new Toggle { Name = "Write.Print.IncludeComments", IsChecked = false };
        comments.Accessibility.AccessibleName = "Include comments in print";
        RightPaneBody.Add(comments);
        RightPaneBody.Add(Caption("Include comments"));
        var suggestions = new Toggle { Name = "Write.Print.IncludeSuggestions", IsChecked = false };
        suggestions.Accessibility.AccessibleName = "Include suggestions in print";
        RightPaneBody.Add(suggestions);
        RightPaneBody.Add(Caption("Include suggestions (shown as pending proposals in Review; the print service prints accepted content)"));
        if (_paneError is { } error)
        {
            var errorText = Caption(error);
            errorText.Name = "Write.Print.Error";
            RightPaneBody.Add(errorText);
        }
        var print = Btn("Write.Print.Go", "Print", ButtonVariant.Primary);
        print.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            var copiesText = copies.Text?.Trim() ?? string.Empty;
            if (!int.TryParse(copiesText, out var copiesCount) || copiesCount < 1 || copiesCount > 99)
            {
                _paneError = "Enter copies between 1 and 99. Nothing was printed.";
                RebuildRightPane();
                return;
            }
            _paneError = null;
            PrintRequested?.Invoke(this, EventArgs.Empty);
        });
        RightPaneBody.Add(print);
        RightPaneBody.Add(Caption("One-off print settings stay here and never change the document's authored page setup."));
    }

    // ---- Document tools (s8.B.b.i.4; shared panel absent in tree — Write-local tools with real actions) ----

    private void BuildToolsPane()
    {
        var editor = _editor!;
        RightPaneBody.Add(Caption("Document tools available for this document. The shared document-tools panel is not part of this build yet; these actions are the Write-local equivalents."));
        var saveTemplate = Btn("Write.Tools.SaveTemplate", "Save as template", ButtonVariant.Primary);
        saveTemplate.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            SaveTemplateRequested?.Invoke(this, EventArgs.Empty);
        });
        RightPaneBody.Add(saveTemplate);
        RightPaneBody.Add(Caption("Templates are started from the document library's Templates section."));
        RightPaneBody.Add(Caption("Document theme (page background)"));
        foreach (var (label, color) in new[] { ("Paper", "#FFFFFFFF"), ("Warm", "#FFFFF3E2"), ("Slate", "#FFE9EEF3") })
        {
            var theme = Btn($"Write.Tools.Theme.{label}", label);
            theme.SetValue(HavenProperties.Enabled, _editMode == WriteEditMode.Edit);
            var captured = color;
            theme.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                editor.SetPageBackground(captured);
                RebuildAll();
                SetStatus($"Document theme '{label}' applied to page backgrounds.");
            });
            RightPaneBody.Add(theme);
        }
        var addComment = Btn("Write.Tools.AddComment", "Add comment…");
        addComment.Invoked += (_, _) => OwnOriginalCallback(() => OpenReview("Comments"));
        RightPaneBody.Add(addComment);
    }

    /// <summary>Raised by the Document tools pane; the host owns template file IO.</summary>
    public event EventHandler? SaveTemplateRequested;

    // ---- Versions (s8.B.b.v.5) ----

    private void BuildVersionsPane()
    {
        if (_versions.Count == 0)
        {
            RightPaneBody.Add(Caption("No saved versions yet. Versions are kept for documents saved in the document library; save first, then reopen version history."));
            return;
        }
        var editor = _editor!;
        foreach (var version in _versions.OrderByDescending(value => value.Version))
        {
            var row = new Container { Name = $"Write.Versions.Row.{version.VersionId}", Layout = HavenLayout.Vertical };
            row.Add(Caption($"v{version.Version} · {version.CreatedAt.ToLocalTime():g}"));
            if (!string.IsNullOrWhiteSpace(version.Reason)) row.Add(Caption(version.Reason));
            var restore = Btn($"Write.Versions.Restore.{version.VersionId}", "Restore this version", ButtonVariant.Primary);
            restore.SetValue(HavenProperties.Enabled, _editMode == WriteEditMode.Edit);
            restore.Invoked += (_, _) => OwnOriginalCallback(() => VersionRestoreRequested?.Invoke(version.VersionId));
            row.Add(restore);
            RightPaneBody.Add(row);
        }
        _ = editor;
    }

    /// <summary>Raised when the Versions pane opens so the host can load repository versions.</summary>
    public event EventHandler? VersionsRequested;
}

/// <summary>
/// Miniature print-preview page (s8.B.b.v.3): a drawn paper sheet whose line
/// count reflects the page's block count. Clicking reveals that page.
/// </summary>
internal sealed class PrintThumbnailElement : HavenElement, IHavenDrawCommandSource, IHavenPointerInputTarget
{
    private readonly int _pageNumber;
    private readonly int _lineCount;

    public PrintThumbnailElement(int pageNumber, int lineCount)
    {
        _pageNumber = pageNumber;
        _lineCount = Math.Clamp(lineCount, 0, 12);
        SetValue(HavenProperties.Width, HavenLength.Px(54));
        SetValue(HavenProperties.Height, HavenLength.Px(72));
        Accessibility.Focusable = false;
    }

    public Action? RevealRequested { get; set; }

    public bool PointerPressed(HavenPointerInput input) => true;

    public bool PointerMoved(HavenPointerInput input) => true;

    public bool PointerReleased(HavenPointerInput input)
    {
        RevealRequested?.Invoke();
        return true;
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        var rect = new HavenRect(Bounds.X + 1, Bounds.Y + 1, Math.Max(10, Bounds.Width - 2), Math.Max(10, Bounds.Height - 2));
        context.Add(new HavenFillRoundedRectCommand(rect, new HavenSolidBrush(255, 255, 255, 255), 2, opacity));
        context.Add(new HavenStrokeRoundedRectCommand(rect, new HavenPen(new HavenSolidBrush(160, 120, 130, 145), 1), 2, opacity));
        var lineBrush = new HavenSolidBrush(255, 170, 178, 190);
        var lineWidth = Math.Max(8, rect.Width - 16);
        for (var index = 0; index < _lineCount; index++)
        {
            var line = new HavenRect(rect.X + 8, rect.Y + 10 + index * 5, lineWidth - (index % 3 == 2 ? 10 : 0), 2);
            context.Add(new HavenFillRoundedRectCommand(line, lineBrush, 1, opacity));
        }
        var numberRect = new HavenRect(rect.X, rect.Bottom - 14, rect.Width, 12);
        context.Add(new HavenTextCommand(numberRect,
            new HavenTextLayout(_pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), "Montserrat", 8d, 600, rect.Width, true),
            new HavenSolidBrush(255, 90, 100, 112), opacity));
    }
}
