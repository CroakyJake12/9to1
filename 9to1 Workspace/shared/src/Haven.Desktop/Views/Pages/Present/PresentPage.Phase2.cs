using System.Text.Json;
using Avalonia.Controls;
using HavenOS.Home.Core;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Desktop.Views.Pages.Work;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Present;

public sealed partial class PresentPage
{
    private IPresentImportService? _importer;
    private PresentEditor? _editor;
    private PresentPlaybackSession? _playback;

    internal PresentEditor? Editor => _editor;
    internal PresentPlaybackSession? PlaybackSession => _playback;

    private void InitializePhase2(IPresentImportService? importer)
    {
        _importer = importer;
        _route.ImportRequested += OnImportRequested;
        _route.PresentRequested += OnPresentRequested;
        _route.PresentFromBeginningRequested += OnPresentFromBeginningRequested;
        _route.PresentLastSavedRequested += OnPresentLastSavedRequested;
        _route.UndoRequested += OnUndoRequested;
        _route.RedoRequested += OnRedoRequested;
        _route.DuplicateSlideRequested += OnDuplicateSlideRequested;
        _route.MoveSlideEarlierRequested += OnMoveSlideEarlierRequested;
        _route.MoveSlideLaterRequested += OnMoveSlideLaterRequested;
        _route.AddTextRequested += OnAddTextRequested;
        _route.AddShapeRequested += OnAddShapeRequested;
        _route.SlideCanvas.ObjectClipboardRequested += OnObjectClipboard;
        _route.StageFocusRequested += FocusSelectedSlide;
        _route.CopyRequested += OnCopyRequested;
        _route.PasteRequested += OnPasteRequested;
        _route.SlideNavigator.PasteRequested += OnPasteRequested;
        _route.DeleteObjectRequested += OnDeleteObjectRequested;
        _route.GroupRequested += OnGroupRequested;
        _route.UngroupRequested += OnUngroupRequested;
        _route.BringFrontRequested += OnBringFrontRequested;
        _route.SendBackRequested += OnSendBackRequested;
        _route.BoldRequested += OnBoldRequested;
        _route.FormatRequested += OnFormatRequested;
        _route.ItalicRequested += OnItalicRequested;
        _route.MoveObjectLeftRequested += OnMoveObjectLeftRequested;
        _route.MoveObjectRightRequested += OnMoveObjectRightRequested;
        _route.MoveObjectUpRequested += OnMoveObjectUpRequested;
        _route.MoveObjectDownRequested += OnMoveObjectDownRequested;
        _route.GrowObjectRequested += OnGrowObjectRequested;
        _route.ShrinkObjectRequested += OnShrinkObjectRequested;
        _route.RotateLeftRequested += OnRotateLeftRequested;
        _route.RotateRightRequested += OnRotateRightRequested;
        _route.AlignLeftRequested += OnAlignLeftRequested;
        _route.AlignCenterRequested += OnAlignCenterRequested;
        _route.AlignTopRequested += OnAlignTopRequested;
        _route.AlignMiddleRequested += OnAlignMiddleRequested;
        _route.BringForwardRequested += OnBringForwardRequested;
        _route.SendBackwardRequested += OnSendBackwardRequested;
        _route.CutRequested += OnCutRequested;
        _route.DuplicateObjectRequested += OnDuplicateObjectRequested;
        _route.SelectAllObjectsRequested += OnSelectAllObjectsRequested;
        _route.UnderlineRequested += OnUnderlineRequested;
        _route.SkipSlideRequested += OnSkipSlideRequested;
        _route.SaveCopyRequested += OnSaveCopyRequested;
        _route.VersionHistoryRequested += OnVersionHistoryRequested;
        _route.SlidesSelectionChanged += OnSlidesSelectionChanged;
        _route.SlidesReorderRequested += OnSlidesReorderRequested;
        _route.PreciseGeometryRequested += OnPreciseGeometryRequested;
        _route.PreciseOpacityRequested += OnPreciseOpacityRequested;
        _route.ShapePresetRequested += OnShapePresetRequested;
        _route.ElementVisibilityRequested += OnElementVisibilityRequested;
        _route.ElementLockRequested += OnElementLockRequested;
        _route.SlideCanvas.ShapeInsertionRequested += OnShapeInsertionRequested;
        _route.ViewStateChanged += OnViewStateChanged;
        _route.ConnectorModeRequested += OnConnectorModeRequested;
        _route.EquationInsertRequested += OnEquationInsertRequested;
        _route.AutoFitRequested += OnAutoFitRequested;
        _route.OverflowActionRequested += OnOverflowActionRequested;
        _route.SlideCanvas.ConnectorTargetRequested += OnConnectorTargetRequested;
        _route.SlideSelected += OnSlideSelected;
        _route.SlideReorderRequested += OnSlideReorderRequested;
        _route.ObjectSelectionToggled += OnObjectSelectionToggled;
        _route.CanvasSelectionRequested += OnCanvasSelectionRequested;
        _route.CanvasSelectionSetRequested += OnCanvasSelectionSetRequested;
        _route.CanvasMoveSelectionRequested += OnCanvasMoveSelectionRequested;
        _route.CanvasTransformSelectionRequested += OnCanvasTransformSelectionRequested;
        _route.CanvasVectorHandleMoveRequested += OnCanvasVectorHandleMoveRequested;
        _route.CanvasTitleTextPreviewRequested += OnCanvasTitleTextPreviewRequested;
        _route.CanvasElementTextPreviewRequested += OnCanvasElementTextPreviewRequested;
        _route.SlideCanvas.TableCellPreviewRequested += OnTableCellPreview;
        _route.CanvasTextEditCommitRequested += OnCanvasTextEditCommitRequested;
        _route.CanvasTextEditCancelRequested += OnCanvasTextEditCancelRequested;
        InitializeDesignPlayback();
    }

    private void AttachEditor(PresentDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        DetachSharedInkOwner();
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        _cellDraft = null;
        RestoreLegacyInkBounds(document);
        _editor = new PresentEditor(document);
        _slideIndex = Math.Clamp(_slideIndex, 0, document.Slides.Count - 1);
        if (_slideIndex > 0) _editor.SelectSlide(document.Slides[_slideIndex].Id);
        else
        {
            // The editor restores the last eligible selected slide on reopen
            // (s8.B.c.i.9); the page index must follow it instead of staying
            // at the open-time 0 so slide, objects and notes render together.
            Document = document;
            _slideIndex = IndexOfSlide(_editor.Selection.SlideId);
        }
        _editor.Changed += OnEditorChanged;
        _playback = null;
        RestorePersonalViewState();
    }

    private bool _editingField;

    // A text field already paints the new value. Do not rebuild the slide
    // canvas, inspector, masters and actions graph for each character.
    private void EditField(Action edit)
    {
        _route.SlideCanvas.CommitTextEdit();
        _editingField = true;
        try { edit(); }
        finally { _editingField = false; }
    }

    private void OnEditorChanged(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        Document = _editor.Document;
        _slideIndex = IndexOfSlide(_editor.Selection.SlideId);
        ++_editGeneration; _dirty = true;
        if (_editingField)
        {
            PublishOriginalPresentSource(() => _route.UpdateTextEdit(_editor.CanUndo, _editor.CanRedo));
            return;
        }
        RenderCurrent();
    });

    private int IndexOfSlide(Guid slideId)
    {
        if (Document is null) return 0;
        for (var index = 0; index < Document.Slides.Count; index++)
            if (Document.Slides[index].Id == slideId) return index;
        return Math.Clamp(_slideIndex, 0, Math.Max(0, Document.Slides.Count - 1));
    }

    private void EditDeckTitle(string value)
    {
        if (_editor is not null) _editor.SetDocumentTitle(value);
        else if (Document is not null && Document.Title != value) { Document.Title = value; MarkDirty(); RenderCurrent(); }
    }

    private void EditSlideTitle(string value)
    {
        var slide = CurrentSlide;
        if (slide is null) return;
        if (_editor is not null) _editor.SetSlideTitle(slide.Id, value);
        else if (slide.Title != value) { slide.Title = value; MarkDirty(); RenderCurrent(); }
    }

    private void EditBody(string value)
    {
        var slide = CurrentSlide;
        if (slide is null) return;
        var body = slide.GetOrCreateBodyText();
        if (_editor is not null) _editor.SetElementText(slide.Id, body.Id, value);
        else if (body.Text != value) { body.Text = value; MarkDirty(); RenderCurrent(); }
    }

    private void EditNotes(string value)
    {
        var slide = CurrentSlide;
        if (slide is null) return;
        if (_editor is not null) _editor.SetSpeakerNotes(slide.Id, value);
        else if (slide.SpeakerNotes != value) { slide.SpeakerNotes = value; MarkDirty(); RenderCurrent(); }
    }

    private void AddSlideWithEditor()
    {
        if (Document is null) return;
        if (_editor is null) { AttachEditor(Document); }
        var created = _editor!.AddSlide(CurrentSlide?.Id);
        _slideIndex = IndexOfSlide(created.Id);
        PublishOriginalPresentSource(() => _bus.Fire("Present.Slide.Added"));
    }

    private void DeleteSlideWithEditor()
    {
        var slide = CurrentSlide;
        if (slide is null) return;
        if (_editor is null) AttachEditor(Document!);
        if (_editor!.DeleteSlide(slide.Id)) PublishOriginalPresentSource(() => _bus.Fire("Present.Slide.Deleted"));
    }

    private void RenderPhase2()
    {
        if (Document is null) return;
        if (_editor is null || !ReferenceEquals(_editor.Document, Document)) AttachEditor(Document);
        PublishOriginalPresentSource(() => _route.SetPhase2Document(Document, _slideIndex, _editor!.Selection.ElementIds, _editor.CanUndo, _editor.CanRedo, _editor.SelectedSlideIds));
    }

    private void OnImportRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(PickImportAsync, "import this presentation");
    });

    private void OnPresentRequested(object? sender, EventArgs e)
    {
        // vi.1 start review: with unsaved edits, save first (acknowledged)
        // before creating the playback snapshot; the presenter handler
        // shows the frame for the synchronous path below.
        if (_dirty && Document is not null)
        {
            ObserveOriginalPresentEvent(async () =>
            {
                if (await SaveAsync("Save before presenting"))
                    RunOriginalPresentEvent(() =>
                    {
                        CreatePlaybackSession(fromBeginning: false);
                        ShowPresenterFrame();
                    });
            });
            return;
        }
        RunOriginalPresentEvent(() => CreatePlaybackSession(fromBeginning: false));
    }

    private void OnPresentFromBeginningRequested(object? sender, EventArgs e)
    {
        if (_dirty && Document is not null)
        {
            ObserveOriginalPresentEvent(async () =>
            {
                if (await SaveAsync("Save before presenting"))
                    RunOriginalPresentEvent(() =>
                    {
                        CreatePlaybackSession(fromBeginning: true);
                        ShowPresenterFrame();
                    });
            });
            return;
        }
        RunOriginalPresentEvent(() =>
        {
            CreatePlaybackSession(fromBeginning: true);
            ShowPresenterFrame();
        });
    }

    private void OnPresentLastSavedRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        if (Document is not { } document) return;
        var loaded = await AwaitOriginalPresentSource(() => _repository.LoadAsync(document.Id, CancellationToken.None));
        if (loaded is null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("No saved revision is available to present yet."));
            return;
        }
        RunOriginalPresentEvent(() =>
        {
            CreatePlaybackSession(fromBeginning: true, source: loaded);
            ShowPresenterFrame(loaded);
        });
    });

    private void CreatePlaybackSession(bool fromBeginning, PresentDocument? source = null)
    {
        if (Document is null) return;
        _playback = new PresentPlaybackSession(source ?? Document);
        if (!fromBeginning && CurrentSlide is { } slide) _playback.GoToSlide(slide.Id);
        var frame = _playback.Frame;
        PublishOriginalPresentSource(() => _route.SetStatus($"Presentation ready \u00b7 slide {frame.SlideNumber} of {frame.SlideCount} \u00b7 speaker notes and animation timing loaded"));
        PublishOriginalPresentSource(() => _bus.Fire("Present.Playback.Started"));
        RefreshFreehandMount();
    }

    internal bool AdvancePlayback() => RunOriginalPresentSynchronous(() =>
    {
        if (_playback is null || !_playback.Advance()) return false;
        var frame = _playback.Frame;
        PublishOriginalPresentSource(() => _route.SetStatus($"Presenting slide {frame.SlideNumber} of {frame.SlideCount} · {frame.Elapsed.ToString(@"mm\:ss")}"));
        return true;
    });

    internal bool PreviousPlayback() => RunOriginalPresentSynchronous(() =>
    {
        if (_playback is null || !_playback.Previous()) return false;
        var frame = _playback.Frame;
        PublishOriginalPresentSource(() => _route.SetStatus($"Presenting slide {frame.SlideNumber} of {frame.SlideCount} · {frame.Elapsed.ToString(@"mm\:ss")}"));
        return true;
    });

    private void OnUndoRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _route.SlideCanvas.CommitTextEdit();
        _editor?.Undo();
    });
    private void OnRedoRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _route.SlideCanvas.CommitTextEdit();
        _editor?.Redo();
    });

    private void OnDuplicateSlideRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        var slide = CurrentSlide;
        if (slide is null || _editor is null) return;
        var duplicate = _editor.DuplicateSlide(slide.Id);
        _slideIndex = IndexOfSlide(duplicate.Id);
        PublishOriginalPresentSource(() => _bus.Fire("Present.Slide.Duplicated"));
    });

    private void OnMoveSlideEarlierRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        MoveCurrentSlide(-1);
    });
    private void OnMoveSlideLaterRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        MoveCurrentSlide(1);
    });

    private void MoveCurrentSlide(int offset)
    {
        var slide = CurrentSlide;
        if (slide is null || _editor is null) return;
        var target = Math.Clamp(_slideIndex + offset, 0, Document!.Slides.Count - 1);
        if (_editor.MoveSlide(slide.Id, target)) _slideIndex = target;
    }

    private void OnAddTextRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var inserted = _editor.AddText(_editor.Selection.SlideId, "Text box");
        PublishOriginalPresentSource(() =>
        {
            _route.SlideCanvas.EditInsertedText(inserted);
            Scene.FocusElement(_route.SlideCanvas);
        });
        PublishOriginalPresentSource(() => _bus.Fire("Present.Object.Added"));
    });

    private void OnAddShapeRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.AddCustomShape(_editor.Selection.SlideId, DocumentVectorShapes.CreateEditableStarter());
        PublishOriginalPresentSource(() => _bus.Fire("Present.Object.Added"));
    });

    private void FocusSelectedSlide() => RunOriginalPresentEvent(() =>
    {
        if (_disposed || _busy || _closePreparing || _playback is not null || !IsEffectivelyVisible ||
            _editor?.Selection.ElementIds.Count != 1 || _route.SlideCanvas.IsTextEditing) return;
        PublishOriginalPresentSource(() => Scene.FocusElement(_route.SlideCanvas));
    });

    private void OnCopyRequested(object? sender, EventArgs e) => OnObjectClipboard(PresentClipboardCommand.Copy);
    private void OnPasteRequested(object? sender, EventArgs e) => OnObjectClipboard(PresentClipboardCommand.Paste);

    private void OnDeleteObjectRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.RemoveSelectedElements();
    });
    private void OnGroupRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.GroupSelection();
    });
    private void OnUngroupRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.UngroupSelection();
    });
    private void OnBringFrontRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.BringToFront();
    });
    private void OnSendBackRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.SendToBack();
    });
    private void OnBoldRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        ToggleSelectedTextStyle("bold");
    });
    private void OnItalicRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        ToggleSelectedTextStyle("italic");
    });

    // ii.9: with an active text selection in the canvas editor, styling
    // applies to that exact range; otherwise to the whole text object.
    private void OnFormatRequested(Action<PresentTextStyle> change) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected ||
            selected[0] is not { Kind: PresentElementKind.Text, Locked: false } text) return;
        var canvas = _route.SlideCanvas;
        if (canvas.TextEditElementId == text.Id && canvas.SelectedTextRange is { } range)
        {
            var style = CloneRangeStyle(StyleAtPosition(text, range.Start));
            change(style);
            _editor.SetTextRangeStyle(_editor.Selection.SlideId, text.Id, range.Start, range.Length, style);
        }
        else
        {
            var style = CloneRangeStyle(text.TextStyle);
            change(style);
            _editor.SetSelectedTextStyle(style);
        }
    });

    private void ToggleSelectedTextStyle(string field)
    {
        if (_editor is null) return;
        var text = _editor.SelectedElements.FirstOrDefault(element => element.Kind == PresentElementKind.Text);
        if (text is null) return;
        var canvas = _route.SlideCanvas;
        if (canvas.TextEditElementId == text.Id && canvas.SelectedTextRange is { } range)
        {
            var source = StyleAtPosition(text, range.Start);
            var next = CloneRangeStyle(source);
            switch (field)
            {
                case "bold": next.Bold = !source.Bold; break;
                case "italic": next.Italic = !source.Italic; break;
                case "underline": next.Underline = !source.Underline; break;
            }
            _editor.SetTextRangeStyle(_editor.Selection.SlideId, text.Id, range.Start, range.Length, next);
            return;
        }
        var whole = text.TextStyle;
        _editor.SetSelectedTextStyle(new PresentTextStyle
        {
            FontFamily = whole.FontFamily, FontSizePoints = whole.FontSizePoints,
            Bold = field == "bold" ? !whole.Bold : whole.Bold,
            Italic = field == "italic" ? !whole.Italic : whole.Italic,
            Underline = field == "underline" ? !whole.Underline : whole.Underline,
            Color = whole.Color, HorizontalAlignment = whole.HorizontalAlignment, VerticalAlignment = whole.VerticalAlignment
        });
    }

    private static PresentTextStyle CloneRangeStyle(PresentTextStyle style) => style.Copy();

    private static PresentTextStyle StyleAtPosition(PresentElement element, int position)
    {
        var offset = 0;
        foreach (var run in element.TextRuns)
        {
            if (position < offset + run.Text.Length) return run.Style;
            offset += run.Text.Length;
        }
        return element.TextStyle;
    }



    // s8.B.c.i.9: personal panel/zoom state persists in document metadata
    // (written without undo history) and is restored on reopen. It rides
    // the next ordinary save; it never marks authored content dirty.
    private void OnViewStateChanged(bool railVisible, bool notesVisible, bool inspectorVisible, double zoomScale) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.SetPersonalViewValue("view.rail", railVisible ? "1" : "0");
        _editor.SetPersonalViewValue("view.notes", notesVisible ? "1" : "0");
        _editor.SetPersonalViewValue("view.inspector", inspectorVisible ? "1" : "0");
        _editor.SetPersonalViewValue("view.zoom", zoomScale.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
    });

    private void RestorePersonalViewState()
    {
        if (_editor is null) return;
        if (_editor.GetPersonalViewValue("view.rail") is { } rail)
            _route.SetSlideRailVisible(rail == "1");
        if (_editor.GetPersonalViewValue("view.notes") is { } notes)
            _route.SetNotesVisible(notes == "1");
        if (_editor.GetPersonalViewValue("view.inspector") is { } inspector)
            _route.SetInspectorVisible(inspector == "1");
        if (_editor.GetPersonalViewValue("view.zoom") is { } zoom
            && double.TryParse(zoom, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale)
            && double.IsFinite(scale) && scale >= .1 && scale <= 4)
            _route.ApplyViewScale(scale);
    }



    private void OnAutoFitRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var element = _editor.SelectedElements.FirstOrDefault(item => item.Kind is PresentElementKind.Text or PresentElementKind.Shape);
        if (element is null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Select a text object to toggle Auto-fit."));
            return;
        }
        _editor.SetAutoFit(_editor.Selection.SlideId, element.Id, !element.AutoFit);
    });

    private void OnOverflowActionRequested(string action) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var element = _editor.SelectedElements.FirstOrDefault();
        if (element is null) return;
        switch (action)
        {
            case "resize":
                _editor.SetSelectionGeometry(height: Math.Min(1, element.Height * 1.5));
                break;
            case "font":
            {
                var style = element.TextStyle;
                _editor.SetSelectedTextStyle(new PresentTextStyle
                {
                    FontFamily = style.FontFamily,
                    FontSizePoints = Math.Max(6, style.FontSizePoints * .85),
                    Bold = style.Bold, Italic = style.Italic, Underline = style.Underline,
                    Color = style.Color, HorizontalAlignment = style.HorizontalAlignment,
                    VerticalAlignment = style.VerticalAlignment
                });
                break;
            }
            case "autofit":
                _editor.SetAutoFit(_editor.Selection.SlideId, element.Id, !element.AutoFit);
                break;
        }
    });


    private void OnEquationInsertRequested(string latex, string alternative) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var source = (latex ?? string.Empty).Trim();
        if (source.Length == 0)
        {
            PublishOriginalPresentSource(() =>
            {
                _route.SetEquationVisible(true);
                _route.SetStatus("Enter LaTeX source first; nothing was inserted.");
            });
            return;
        }
        var block = new NotesBlock
        {
            Id = Guid.NewGuid(),
            Kind = NotesBlockKind.Equation,
            StyleId = string.Empty,
            PlainText = source,
            Equation = new NotesEquationData
            {
                Source = source,
                AccessibleAlternative = (alternative ?? string.Empty).Trim()
            }
        };
        var projected = HomeEquationObjectHandler.Project(block);
        var bundle = JsonSerializer.SerializeToElement(projected);
        var result = _editor.TryInsertSharedObject(_editor.Selection.SlideId, bundle, new PresentHomeEquationBridge());
        PublishOriginalPresentSource(() => _route.SetStatus(result.Inserted
            ? "Equation inserted. It shows its LaTeX source until mathematical layout rendering is available."
            : $"Equation not inserted: {result.Message}"));
    });

    private void OnConnectorModeRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var source = _editor.SelectedElements.FirstOrDefault(element => element.Kind != PresentElementKind.Connector);
        if (source is null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Select an object first, then insert a connector from it."));
            return;
        }
        _route.SlideCanvas.BeginConnectorFrom(source.Id);
        PublishOriginalPresentSource(() => _route.SetStatus("Connector: click the target object. Escape cancels."));
    });

    private void OnConnectorTargetRequested(Guid fromElementId, Guid toElementId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.AddConnector(_editor.Selection.SlideId, fromElementId, toElementId);
        PublishOriginalPresentSource(() => _route.SetStatus("Connector inserted between the selected objects."));
    });

    private void OnBringForwardRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() => _editor?.BringForward());
    private void OnSendBackwardRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() => _editor?.SendBackward());

    // s8.B.c.i.5 Edit commands directed at the current object selection.
    private void OnCutRequested(object? sender, EventArgs e) => OnObjectClipboard(PresentClipboardCommand.Cut);

    private void OnDuplicateObjectRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var clipboard = _editor.CopySelection();
        if (clipboard.Length > 0) _editor.Paste(clipboard);
    });

    private void OnSelectAllObjectsRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.SelectElements(_editor.SelectedSlide.Elements.Select(element => element.Id));
    });

    private void OnUnderlineRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        ToggleSelectedTextStyle("underline");
    });

    // s8.B.c.i.5 Skip in presentation: the slide stays in the editor and in
    // exports; playback omits it from sequential navigation.
    private void OnSkipSlideRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        var slide = CurrentSlide;
        if (slide is null || _editor is null) return;
        _editor.SetSlideHidden(slide.Id, !slide.Hidden);
    });

    private void OnSlidesSelectionChanged(IReadOnlyList<int> indices) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null || indices.Count == 0) return;
        var valid = indices.Where(index => index >= 0 && index < Document.Slides.Count).ToArray();
        if (valid.Length == 0) return;
        // The range arrives in deck order. Keep the end clicked by the user primary.
        var primary = _route.SlideNavigator.SelectedIndex;
        _editor.SelectSlides(valid.OrderByDescending(index => index == primary).Select(index => Document.Slides[index].Id));
    });

    private void OnSlidesReorderRequested(IReadOnlyList<int> indices, int targetIndex) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null || indices.Count == 0) return;
        var ids = indices.Where(index => index >= 0 && index < Document.Slides.Count)
            .Select(index => Document.Slides[index].Id).ToArray();
        if (ids.Length == 0 || ids.Length == Document.Slides.Count) return;
        _editor.MoveSlides(ids, Math.Clamp(targetIndex, 0, Document.Slides.Count - 1));
    });

    // s8.B.c.ii.7 precise inspector values arrive in inches; the editor
    // stores fractions of the slide size.
    private void OnPreciseGeometryRequested(double? xInches, double? yInches, double? widthInches, double? heightInches, double? rotationDegrees) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null) return;
        var size = Document.SlideSize;
        _editor.SetSelectionGeometry(
            xInches is { } x ? x / size.WidthInches : null,
            yInches is { } y ? y / size.HeightInches : null,
            widthInches is { } w ? w / size.WidthInches : null,
            heightInches is { } h ? h / size.HeightInches : null,
            rotationDegrees);
    });

    private void OnPreciseOpacityRequested(double opacity) => RunOriginalPresentEvent(() => _editor?.SetSelectedOpacity(opacity));


    // s8.B.c.iii.3: gallery choice arms canvas placement; the canvas click/
    // drag then commits one editable shape at the captured bounds.
    private void OnShapePresetRequested(string presetId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _route.SlideCanvas.BeginShapeInsertion(presetId, DocumentShapePresets.Create(presetId));
        PublishOriginalPresentSource(() => _route.SetStatus("Click or drag on the slide to place the shape; Escape cancels."));
    });

    private void OnShapeInsertionRequested(string presetId, double x, double y, double width, double height) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.AddShapeAt(_editor.Selection.SlideId, presetId, x, y, width, height);
        PublishOriginalPresentSource(() => _bus.Fire("Present.Object.Added"));
    });

    private void OnElementVisibilityRequested(Guid elementId, bool visible) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.SetElementVisible(_editor.Selection.SlideId, elementId, visible);
    });

    private void OnElementLockRequested(Guid elementId, bool locked) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.SetElementLocked(_editor.Selection.SlideId, elementId, locked);
    });

    private void OnMoveObjectLeftRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.MoveSelection(-0.01, 0, snap: true);
    });
    private void OnMoveObjectRightRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.MoveSelection(0.01, 0, snap: true);
    });
    private void OnMoveObjectUpRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.MoveSelection(0, -0.01, snap: true);
    });
    private void OnMoveObjectDownRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.MoveSelection(0, 0.01, snap: true);
    });
    private void OnGrowObjectRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.ResizeSelection(0.02, 0.02);
    });
    private void OnShrinkObjectRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.ResizeSelection(-0.02, -0.02);
    });
    private void OnRotateLeftRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.RotateSelection(-15);
    });
    private void OnRotateRightRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.RotateSelection(15);
    });
    private void OnAlignLeftRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.AlignSelection(PresentAlignment.Left);
    });
    private void OnAlignCenterRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.AlignSelection(PresentAlignment.HorizontalCenter);
    });
    private void OnAlignTopRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.AlignSelection(PresentAlignment.Top);
    });
    private void OnAlignMiddleRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.AlignSelection(PresentAlignment.VerticalCenter);
    });

    private void OnSlideSelected(int index) => RunOriginalPresentEvent(() =>
    {
        if (Document is null || _editor is null) return;
        _slideIndex = Math.Clamp(index, 0, Document.Slides.Count - 1);
        var id = Document.Slides[_slideIndex].Id;
        if (_route.SlideNavigator.SelectedIndices.Count == 1) _editor.SelectSlides([id]);
        else _editor.SelectSlide(id);
        RenderCurrent();
    });

    private void OnSlideReorderRequested(int fromIndex, int toIndex) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null || Document.Slides.Count < 2) return;
        fromIndex = Math.Clamp(fromIndex, 0, Document.Slides.Count - 1);
        toIndex = Math.Clamp(toIndex, 0, Document.Slides.Count - 1);
        if (fromIndex == toIndex) return;
        var slide = Document.Slides[fromIndex];
        if (_editor.MoveSlide(slide.Id, toIndex)) _slideIndex = IndexOfSlide(slide.Id);
    });

    private void OnObjectSelectionToggled(Guid elementId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var selected = _editor.Selection.ElementIds.ToHashSet();
        if (!selected.Add(elementId)) selected.Remove(elementId);
        _editor.SelectElements(selected);
        RenderCurrent();
    });

    private void OnCanvasSelectionRequested(Guid? elementId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return; _editor.SelectElements(elementId is { } id ? [id] : []); RenderCurrent();
    });

    private void OnCanvasSelectionSetRequested(IReadOnlyCollection<Guid> elementIds) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || _editor.Selection.ElementIds.ToHashSet().SetEquals(elementIds)) return;
        _editor.SelectElements(elementIds);
        RenderCurrent();
    });

    private void OnCanvasMoveSelectionRequested(double deltaX, double deltaY, bool bypassSnap) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        // ii.6: Alt temporarily bypasses snapping.
        _editor.MoveSelection(deltaX, deltaY, snap: !bypassSnap);
    });

    private void OnCanvasTransformSelectionRequested(double deltaX, double deltaY, double deltaWidth, double deltaHeight, double deltaRotation) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.TransformSelection(deltaX, deltaY, deltaWidth, deltaHeight, deltaRotation);
    });

    private void OnCanvasVectorHandleMoveRequested(Guid elementId, Guid nodeId, PresentVectorHandleKind kind, double x, double y) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.UpdateCustomShape(_editor.Selection.SlideId, elementId, vectorEditor =>
        {
            if (kind == PresentVectorHandleKind.Node) vectorEditor.MoveNode(nodeId, x, y);
            else vectorEditor.MoveControlPoint(nodeId, kind == PresentVectorHandleKind.Control1 ? 1 : 2, x, y);
        });
    });

    private void OnCanvasTitleTextPreviewRequested(string value) => RunOriginalPresentEvent(() =>
    {
        var alreadyEditing = _editor?.IsLiveTextEditActive == true;
        if (_editor is null || !_editor.PreviewSlideTitle(_editor.Selection.SlideId, value)) return;
        ++_editGeneration; _dirty = true;
        PublishOriginalPresentSource(() => _route.UpdateTextEdit(true, false));
        if (!alreadyEditing)
            PublishOriginalPresentSource(() => _route.SetStatus("Editing slide title · Ctrl+Enter or Esc to commit"));
    });

    private void OnCanvasElementTextPreviewRequested(Guid elementId, string value) => RunOriginalPresentEvent(() =>
    {
        var alreadyEditing = _editor?.IsLiveTextEditActive == true;
        if (_editor is null || !_editor.PreviewElementText(_editor.Selection.SlideId, elementId, value)) return;
        ++_editGeneration; _dirty = true;
        PublishOriginalPresentSource(() => _route.UpdateTextEdit(true, false));
        if (!alreadyEditing)
            PublishOriginalPresentSource(() => _route.SetStatus("Editing text on slide · Ctrl+Enter or Esc to commit"));
    });

    private sealed record CellDraft(PresentEditor Owner, bool WasDirty, DateTimeOffset UpdatedAt, long Generation);
    private CellDraft? _cellDraft;

    private void OnTableCellPreview(Guid elementId, int row, int column, string value) => RunOriginalPresentEvent(() =>
    {
        if (_editor is not { } editor) return;
        var initial = _cellDraft is { } draft && draft.Owner == editor && draft.Generation == _editGeneration
            ? draft : new CellDraft(editor, _dirty, editor.Document.UpdatedAt, _editGeneration);
        if (!editor.PreviewTableCell(editor.Selection.SlideId, elementId, row, column, value)) return;
        _cellDraft = initial with { Generation = ++_editGeneration };
        _dirty = true;
        PublishOriginalPresentSource(() =>
        {
            _route.UpdateTextEdit(true, false);
            _route.SetStatus("Enter to finish editing the cell · Tab for the next cell · Esc to cancel");
        });
    });

    private void OnCanvasTextEditCommitRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        FinishPreview(cancel: false);
    });
    private void OnCanvasTextEditCancelRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        FinishPreview(cancel: true);
    });

    private void FinishPreview(bool cancel)
    {
        var initial = _cellDraft;
        _cellDraft = null;
        if (_editor is not { } editor) return;
        var generation = _editGeneration;
        var active = editor.IsLiveTextEditActive;
        var settled = cancel ? editor.CancelLiveTextEdit() : editor.CommitLiveTextEdit();
        if (initial is null)
        {
            if (active && ReferenceEquals(_editor, editor) && !editor.IsLiveTextEditActive)
                PublishOriginalPresentSource(() =>
                {
                    RefreshSaveIndicator();
                    _route.SetStatus(cancel ? "Text edit cancelled." : "");
                });
            return;
        }
        if (initial.Owner != editor || initial.Generation != generation) return;
        // Cancelling restores a snapshot and raises Changed. Do not mark an unchanged
        // deck as a fresh unsaved edit, or clear an unrelated pending change.
        if (cancel && settled && _editGeneration == generation + 1 ||
            !cancel && !settled && _editGeneration == generation)
        {
            editor.Document.UpdatedAt = initial.UpdatedAt;
            _dirty = initial.WasDirty;
        }
        PublishOriginalPresentSource(() =>
        {
            RefreshSaveIndicator();
            _route.SetStatus(cancel ? "Cell edit cancelled." : "");
        });
    }

    internal Task<bool> ImportFromPathAsync(string sourcePath, CancellationToken cancellationToken = default,
        string? displayName = null) => RunOriginalPresentAsync(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (_importer is null) { PublishOriginalPresentSource(() => _route.SetStatus("Presentation import service is unavailable.")); return false; }
        if (Document is not null && _dirty && !await SaveAsync("Autosave before presentation import", cancellationToken)) return false;
        try
        {
            var original = Document;
            var generation = _editGeneration;
            bool Current() => !_disposed && !_originalPresentWork.IsRetiring && CanAdmitOriginalPresentation &&
                ReferenceEquals(Document, original) && generation == _editGeneration && !_dirty;
            var format = OfficeExchange.FormatOf(sourcePath);
            PresentDocument imported;
            if (OfficeExchange.Supported && format is "pptx" or "odp")
            {
                var request = new OfficeReviewRequest("Present", Path.GetFileName(displayName ?? sourcePath), format,
                    true, "New deck in the Present library",
                    "Text, tables, rectangles and speaker notes are editable. Fonts, layouts and themes can change. " +
                    "Charts, custom shapes, media and animations may be omitted. Keep the original for these details.",
                    ct => OfficeExchange.ReadAsync(sourcePath, ct));
                var choice = await AwaitOriginalPresentSource(() => OfficeReview.ShowAsync(this, request, cancellationToken));
                if (choice is null) { PublishOriginalPresentSource(() => _route.SetStatus("Import cancelled.")); return false; }
                if (!Current()) return false;
                imported = await AwaitOriginalPresentSource(() => OfficeExchange.ImportAsync(choice,
                    request.ExchangeFormat, _importer.ImportAsync, cancellationToken));
                if (choice.OpenDocumentPresentation is { } source)
                    await AwaitOriginalPresentSource(() => Task.Run(() =>
                        Haven.Infrastructure.OpenDocumentPresentation.ApplyStyles(imported, source, cancellationToken),
                        cancellationToken));
                imported.Title = choice.Name;
            }
            else imported = await AwaitOriginalPresentSource(() => _importer.ImportAsync(sourcePath, cancellationToken));
            if (!Current()) return false;
            var saved = await AwaitOriginalPresentSource(() => _repository.SaveAsync(imported, "Imported presentation", cancellationToken));
            imported.Version = saved.Version;
            await RefreshDocumentsAsync(cancellationToken);
            if (!Current())
            {
                if (CanAdmitOriginalPresentation) PublishOriginalPresentSource(() =>
                    _route.SetStatus("The new copy is in the library. Your current presentation is still open."));
                return false;
            }
            Document = imported; _deckIndex = IndexOfDocument(imported.Id); _slideIndex = 0; _dirty = false;
            AttachEditor(imported); RenderCurrent();
            var nativePackage = Path.GetExtension(sourcePath).Equals(".9to1p", StringComparison.OrdinalIgnoreCase);
            PublishOriginalPresentSource(() => _route.SetStatus(nativePackage
                ? "Imported " + Path.GetFileName(sourcePath) + " · native presentation content and embedded assets preserved"
                : "Imported " + Path.GetFileName(displayName ?? sourcePath) + " · " + _importer.Support.Description));
            PublishOriginalPresentSource(() => _bus.Fire("Present.Document.Imported"));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { RetainHandledOriginalPresentCause(ex); PublishOriginalPresentSource(() => _route.SetStatus("Couldn’t import this presentation: " + ex.Message)); return false; }
    });

    private async Task PickImportAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) { PublishOriginalPresentSource(() => _route.SetStatus("Import isn’t available from this platform surface.")); return; }
        var files = await AwaitOriginalPresentSource(() => top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open or import presentation", AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Presentations") { Patterns = OfficeExchange.Available
                    ? ["*.9to1p", "*.pptx", "*.odp"] : ["*.9to1p", "*.pptx"] }
            ]
        }));
        if (files.Count == 0) return;
        var file = files[0]; var localPath = AcquireOriginalPresentSource(file.TryGetLocalPath);
        if (!string.IsNullOrWhiteSpace(localPath)) { await ImportFromPathAsync(localPath); return; }
        var temporaryExtension = Path.GetExtension(file.Name);
        if (!temporaryExtension.Equals(".pptx", StringComparison.OrdinalIgnoreCase) &&
            !temporaryExtension.Equals(".odp", StringComparison.OrdinalIgnoreCase) &&
            !temporaryExtension.Equals(".9to1p", StringComparison.OrdinalIgnoreCase))
            temporaryExtension = ".9to1p";
        var temporary = Path.Combine(Path.GetTempPath(), $"haven-present-import-{Guid.NewGuid():N}{temporaryExtension}");
        try
        {
            await UseOriginalPresentStreamAsync(() => file.OpenReadAsync(), source =>
                UseOriginalPresentStreamAsync(() => File.Create(temporary), destination =>
                    AwaitOriginalPresentSource(() => source.CopyToAsync(destination))));
            await ImportFromPathAsync(temporary, displayName: file.Name);
        }
        finally { AcquireOriginalPresentSource(() => { TryDeleteTemporary(temporary); return true; }); }
    }

    private void DisposePhase2()
    {
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        _route.ImportRequested -= OnImportRequested;
        _route.PresentRequested -= OnPresentRequested;
        _route.PresentFromBeginningRequested -= OnPresentFromBeginningRequested;
        _route.PresentLastSavedRequested -= OnPresentLastSavedRequested;
        _route.UndoRequested -= OnUndoRequested;
        _route.RedoRequested -= OnRedoRequested;
        _route.DuplicateSlideRequested -= OnDuplicateSlideRequested;
        _route.MoveSlideEarlierRequested -= OnMoveSlideEarlierRequested;
        _route.MoveSlideLaterRequested -= OnMoveSlideLaterRequested;
        _route.AddTextRequested -= OnAddTextRequested; _route.AddShapeRequested -= OnAddShapeRequested;
        _route.SlideCanvas.ObjectClipboardRequested -= OnObjectClipboard;
        _route.SlideNavigator.PasteRequested -= OnPasteRequested;
        _route.StageFocusRequested -= FocusSelectedSlide;
        _route.CopyRequested -= OnCopyRequested; _route.PasteRequested -= OnPasteRequested; _route.DeleteObjectRequested -= OnDeleteObjectRequested;
        _route.GroupRequested -= OnGroupRequested; _route.UngroupRequested -= OnUngroupRequested;
        _route.BringFrontRequested -= OnBringFrontRequested; _route.SendBackRequested -= OnSendBackRequested;
        _route.BoldRequested -= OnBoldRequested;
        _route.FormatRequested -= OnFormatRequested;
        _route.ItalicRequested -= OnItalicRequested;
        _route.MoveObjectLeftRequested -= OnMoveObjectLeftRequested; _route.MoveObjectRightRequested -= OnMoveObjectRightRequested;
        _route.MoveObjectUpRequested -= OnMoveObjectUpRequested; _route.MoveObjectDownRequested -= OnMoveObjectDownRequested;
        _route.GrowObjectRequested -= OnGrowObjectRequested; _route.ShrinkObjectRequested -= OnShrinkObjectRequested;
        _route.RotateLeftRequested -= OnRotateLeftRequested; _route.RotateRightRequested -= OnRotateRightRequested;
        _route.AlignLeftRequested -= OnAlignLeftRequested; _route.AlignCenterRequested -= OnAlignCenterRequested;
        _route.AlignTopRequested -= OnAlignTopRequested; _route.AlignMiddleRequested -= OnAlignMiddleRequested;
        _route.BringForwardRequested -= OnBringForwardRequested; _route.SendBackwardRequested -= OnSendBackwardRequested;
        _route.CutRequested -= OnCutRequested; _route.DuplicateObjectRequested -= OnDuplicateObjectRequested;
        _route.SelectAllObjectsRequested -= OnSelectAllObjectsRequested; _route.UnderlineRequested -= OnUnderlineRequested;
        _route.SkipSlideRequested -= OnSkipSlideRequested; _route.SaveCopyRequested -= OnSaveCopyRequested;
        _route.VersionHistoryRequested -= OnVersionHistoryRequested;
        _route.SlidesSelectionChanged -= OnSlidesSelectionChanged; _route.SlidesReorderRequested -= OnSlidesReorderRequested;
        _route.PreciseGeometryRequested -= OnPreciseGeometryRequested; _route.PreciseOpacityRequested -= OnPreciseOpacityRequested;
        _route.ShapePresetRequested -= OnShapePresetRequested; _route.ElementVisibilityRequested -= OnElementVisibilityRequested;
        _route.ElementLockRequested -= OnElementLockRequested; _route.SlideCanvas.ShapeInsertionRequested -= OnShapeInsertionRequested;
        _route.ViewStateChanged -= OnViewStateChanged;
        _route.ConnectorModeRequested -= OnConnectorModeRequested;
        _route.EquationInsertRequested -= OnEquationInsertRequested;
        _route.AutoFitRequested -= OnAutoFitRequested;
        _route.OverflowActionRequested -= OnOverflowActionRequested;
        _route.SlideCanvas.ConnectorTargetRequested -= OnConnectorTargetRequested;
        _route.SlideSelected -= OnSlideSelected; _route.SlideReorderRequested -= OnSlideReorderRequested; _route.ObjectSelectionToggled -= OnObjectSelectionToggled;
        _route.CanvasSelectionRequested -= OnCanvasSelectionRequested;
        _route.CanvasSelectionSetRequested -= OnCanvasSelectionSetRequested;
        _route.CanvasMoveSelectionRequested -= OnCanvasMoveSelectionRequested;
        _route.CanvasTransformSelectionRequested -= OnCanvasTransformSelectionRequested;
        _route.CanvasVectorHandleMoveRequested -= OnCanvasVectorHandleMoveRequested;
        _route.CanvasTitleTextPreviewRequested -= OnCanvasTitleTextPreviewRequested;
        _route.CanvasElementTextPreviewRequested -= OnCanvasElementTextPreviewRequested;
        _route.SlideCanvas.TableCellPreviewRequested -= OnTableCellPreview;
        _route.CanvasTextEditCommitRequested -= OnCanvasTextEditCommitRequested;
        _route.CanvasTextEditCancelRequested -= OnCanvasTextEditCancelRequested;
        DisposeDesignPlayback();
    }
}
