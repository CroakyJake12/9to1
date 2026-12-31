using System.Globalization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Present;

public sealed partial class PresentPage : HavenOS.Apps.Browse.IBrowseDocumentAssistantEntry
{
    public event EventHandler? AssistantRequested;

    internal void SetSpacesChatMounted(bool mounted, double? measuredInset = null)
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _originalPresentWork.IsRetiring || !CanAdmitOriginalPresentation || _route is null ||
            _route.SharedAssistantMountMatches(mounted, measuredInset)) return;
        RunOriginalPresentEvent(() => _route.SetSharedAssistantMount(mounted, measuredInset));
    }

    internal Haven.Desktop.Views.Pages.Work.WorkDocumentSnapshot? CaptureActiveSlide()
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (_disposed || Document is not { } deck || CurrentSlide is not { } slide || _playback is not null ||
            _route.WorkspaceHost.GetValue<Haven.UI.HavenVisibility>(Haven.UI.HavenProperties.Visibility) != Haven.UI.HavenVisibility.Visible)
            return null;
        // Only visible slide text is in scope. Notes, hidden layers, linked
        // media, other slides and file paths never join this default excerpt.
        var text = string.Join("\n", slide.Elements.Where(item => item.Kind == PresentElementKind.Text &&
                PresentSlideCanvas.IsEffectivelyVisible(slide, item, forReference: true))
            .OrderBy(item => item.Order).Select(item => item.Text).Where(value => !string.IsNullOrWhiteSpace(value)));
        var number = $"Slide {_slideIndex + 1}";
        var name = slide.Title.Trim();
        var label = name.Length == 0 || name.Equals(number, StringComparison.OrdinalIgnoreCase)
            ? number : $"{number} · {name}";
        var excerpt = string.IsNullOrWhiteSpace(text) ? label : text;
        return new("present", "Present", deck.Id.ToString("N"), deck.Title,
            $"v{deck.Version}.{_editGeneration}", "presentation", excerpt, "slide", slide.Id.ToString("N"),
            label, excerpt, true);
    }

    private void InitializeWorkspace()
    {
        _route.OpenDocumentRequested += OnOpenDocumentRequested;
        _route.PinDocumentRequested += OnPinDocumentRequested;
        _route.TemplateRequested += OnTemplateRequested;
        _route.ReturnToLibraryRequested += OnReturnToLibraryRequested;
        _route.AiCreateRequested += OnAiCreateRequested;
        _route.AddImageRequested += OnAddImageRequested;
        _route.AddMediaRequested += OnAddMediaRequested;
        _route.AddTableRequested += OnAddTableRequested;
        _route.AddChartRequested += OnAddChartRequested;
        _route.InlineTextChanged += OnInlineTextChanged;
        _route.TableEditRequested += OnTableEdit;
        _route.TableSizeRequested += OnTableSizeRequested;
        _route.TableDataRequested += OnTableDataRequested;
        _route.ChartTypeRequested += OnChartTypeRequested;
        _route.ChartDataRequested += OnChartDataRequested;
        _route.ChartSourceRequested += OnChartSourceRequested;
        _route.ExportWithScopeRequested += OnExportWithScopeRequested;
        _route.ExportCompatibilityCheckRequested += OnExportCompatibilityCheckRequested;
        _route.DistributeHorizontalRequested += OnDistributeHorizontalRequested;
        _route.DistributeVerticalRequested += OnDistributeVerticalRequested;
        _route.AiEditRequested += OnAiEditRequested;
        _route.ShapeFillRequested += OnShapeFillRequested;
        _route.ShapeStrokeRequested += OnShapeStrokeRequested;
        _route.ShapeStrokeWidthRequested += OnShapeStrokeWidthRequested;
    }

    public Task<bool> OpenDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) => RunOriginalPresentAsync(async () =>
    {
        if (!_initialized) await InitializeAsync(cancellationToken);
        await RefreshDocumentsAsync(cancellationToken);
        var index = -1;
        for (var candidate = 0; candidate < _documents.Count; candidate++)
            if (_documents[candidate].Id == documentId) { index = candidate; break; }
        if (index < 0)
        {
            PublishOriginalPresentSource(() => _route.SetLibrary(_documents));
            PublishOriginalPresentSource(() => _route.SetStatus("That presentation is no longer available locally."));
            return false;
        }
        await OpenDeckAtAsync(index, cancellationToken, saveBeforeSwitch: Document is not null);
        return Document?.Id == documentId;
    });

    public PresentEditApplyResult ApplyAiProposal(PresentEditProposal proposal) => RunOriginalPresentSynchronous(() =>
    {
        if (_editor is null) throw new InvalidOperationException("Open a presentation before applying an AI edit proposal.");
        var result = PresentAiEdits.Apply(_editor, proposal);
        PublishOriginalPresentSource(() => _route.SetStatus($"Applied {result.AppliedOperations} semantic AI edit{(result.AppliedOperations == 1 ? string.Empty : "s")}."));
        PublishOriginalPresentSource(() => _bus.Fire("Present.Ai.Applied"));
        return result;
    });

    private void OnOpenDocumentRequested(Guid documentId) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(async () => { _ = await OpenDocumentAsync(documentId); }, "open this presentation");
    });

    private void OnPinDocumentRequested(Guid documentId) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(() => TogglePinnedAsync(documentId), "update the pinned presentation");
    });

    private async Task TogglePinnedAsync(Guid documentId)
    {
        var document = Document?.Id == documentId ? Document : await AwaitOriginalPresentSource(() => _repository.LoadAsync(documentId, CancellationToken.None));
        if (document is null) { await RefreshDocumentsAsync(CancellationToken.None); PublishOriginalPresentSource(() => _route.SetLibrary(_documents)); return; }
        var pinned = document.Metadata.TryGetValue("pinned", out var raw) && bool.TryParse(raw, out var parsed) && parsed;
        document.Metadata["pinned"] = (!pinned).ToString(CultureInfo.InvariantCulture);
        if (ReferenceEquals(document, Document))
        {
            // The live pin intent belongs to the current draft until the SAME
            // snapshot-save path acknowledges its exact edit generation.
            ++_editGeneration; _dirty = true;
            _ = await SaveAsync(pinned ? "Presentation unpinned" : "Presentation pinned");
            return;
        }
        var result = await AwaitOriginalPresentSource(() => _repository.SaveAsync(document, pinned ? "Presentation unpinned" : "Presentation pinned", CancellationToken.None));
        document.Version = result.Version;
        await RefreshDocumentsAsync(CancellationToken.None);
        if (Document?.Id == documentId) { Document = document; RenderCurrent(); }
        else PublishOriginalPresentSource(() => _route.SetLibrary(_documents));
    }

    private void OnTemplateRequested(string templateId) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(() => CreateTemplateAsync(templateId), "create this template");
    });

    private async Task CreateTemplateAsync(string templateId)
    {
        if (Document is not null && _dirty && !await SaveAsync("Autosave before creating presentation")) return;
        var document = templateId switch
        {
            "lesson" => CreateLessonTemplate(),
            "pitch" => CreatePitchTemplate(),
            _ => PresentDocument.Create("Untitled presentation")
        };
        var result = await AwaitOriginalPresentSource(() => _repository.SaveAsync(document, $"Created from {templateId} template", CancellationToken.None));
        document.Version = result.Version;
        await RefreshDocumentsAsync(CancellationToken.None);
        Document = document; _deckIndex = IndexOfDocument(document.Id); _slideIndex = 0; _dirty = false;
        AttachEditor(document); RenderCurrent();
        PublishOriginalPresentSource(() => _route.SetStatus("Template created."));
        PublishOriginalPresentSource(() => _bus.Fire("Present.Document.TemplateCreated"));
    }

    private static PresentDocument CreateLessonTemplate()
    {
        var document = PresentDocument.Create("Lesson presentation");
        document.Slides[0].Title = "Lesson title";
        document.Slides[0].GetOrCreateBodyText().Text = "Learning objectives";
        var content = PresentSlide.Create(1); content.LayoutId = document.Layouts[0].Id; content.Title = "Explain"; content.GetOrCreateBodyText().Text = "Key idea and worked example";
        var review = PresentSlide.Create(2); review.LayoutId = document.Layouts[0].Id; review.Title = "Review"; review.GetOrCreateBodyText().Text = "Check understanding and next steps";
        document.Slides.Add(content); document.Slides.Add(review); document.Normalize(); return document;
    }

    private static PresentDocument CreatePitchTemplate()
    {
        var document = PresentDocument.Create("Project pitch");
        document.Slides[0].Title = "The idea"; document.Slides[0].GetOrCreateBodyText().Text = "One clear sentence describing the proposal";
        foreach (var title in new[] { "The problem", "The solution", "Evidence", "Next step" })
        {
            var slide = PresentSlide.Create(document.Slides.Count); slide.LayoutId = document.Layouts[0].Id; slide.Title = title; document.Slides.Add(slide);
        }
        document.Normalize(); return document;
    }

    private void OnReturnToLibraryRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(ReturnToLibraryAsync, "return to the presentation library");
    });

    private async Task ReturnToLibraryAsync()
    {
        if (_dirty && !await SaveAsync("Autosave before returning to presentation library")) return;
        if (_editor is not null) _editor.Changed -= OnEditorChanged;
        Document = null; _editor = null; _playback = null; _slideIndex = 0; _dirty = false;
        await RefreshDocumentsAsync(CancellationToken.None);
        PublishOriginalPresentSource(() => _route.SetLibrary(_documents));
        PublishOriginalPresentSource(() =>
        {
            DocumentLocationChanged?.Invoke(null, null);
            _bus.Fire("Present.Library.Opened");
        });
    }

    private void OnAiCreateRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        PublishOriginalPresentSource(() => _bus.Fire("Present.Ai.CreateRequested"));
        PublishOriginalPresentSource(() => _route.SetStatus("AI deck generation is not connected to a generator in this build; no presentation was fabricated."));
    });

    private void OnAiEditRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        if (AssistantRequested is null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Open this presentation in Haven to use the document assistant."));
            return;
        }
        PublishOriginalPresentSource(() => AssistantRequested?.Invoke(this, EventArgs.Empty));
    });

    private void OnShapeFillRequested(string? color) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected || selected[0].Kind != PresentElementKind.Shape) return;
        if (selected[0].VectorShape is not null)
        {
            _editor.SetSelectedVectorFill(color);
            return;
        }
        var style = selected[0].Style;
        _editor.SetSelectedElementStyle(new PresentElementStyle
        {
            FillColor = string.IsNullOrWhiteSpace(color) ? "#00FFFFFF" : color!,
            StrokeColor = style.StrokeColor,
            StrokeWidth = style.StrokeWidth,
            CornerRadius = style.CornerRadius,
            Shadow = style.Shadow
        });
    });

    private void OnShapeStrokeRequested(string? color) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected || selected[0].Kind != PresentElementKind.Shape) return;
        if (selected[0].VectorShape is not null)
        {
            _editor.SetSelectedVectorStroke(color);
            return;
        }
        var style = selected[0].Style;
        _editor.SetSelectedElementStyle(new PresentElementStyle
        {
            FillColor = style.FillColor,
            StrokeColor = string.IsNullOrWhiteSpace(color) ? "#00000000" : color!,
            StrokeWidth = string.IsNullOrWhiteSpace(color) ? 0 : Math.Max(1, style.StrokeWidth),
            CornerRadius = style.CornerRadius,
            Shadow = style.Shadow
        });
    });

    private void OnShapeStrokeWidthRequested(double width) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected || selected[0].Kind != PresentElementKind.Shape) return;
        if (selected[0].VectorShape is not null)
        {
            _editor.SetSelectedVectorStrokeWidth(width);
            return;
        }
        var style = selected[0].Style;
        _editor.SetSelectedElementStyle(new PresentElementStyle
        {
            FillColor = style.FillColor,
            StrokeColor = style.StrokeColor,
            StrokeWidth = Math.Max(0, width),
            CornerRadius = style.CornerRadius,
            Shadow = style.Shadow
        });
    });

    private void OnAddTableRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return; _editor.AddTable(_editor.Selection.SlideId, 3, 3); PublishOriginalPresentSource(() => _bus.Fire("Present.Object.TableAdded"));
    });

    private void OnAddChartRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return; _editor.AddChart(_editor.Selection.SlideId); PublishOriginalPresentSource(() => _bus.Fire("Present.Object.ChartAdded"));
    });

    private void OnAddImageRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await PickAssetAsync(image: true);
    });
    private void OnAddMediaRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await PickAssetAsync(image: false);
    });

    private async Task PickAssetAsync(bool image)
    {
        if (_editor is null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) { PublishOriginalPresentSource(() => _route.SetStatus("File insertion is unavailable from this platform surface.")); return; }
        var files = await AwaitOriginalPresentSource(() => top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = image ? "Insert image" : "Insert media", AllowMultiple = false,
            FileTypeFilter = image
                ? [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif"] }]
                : [new FilePickerFileType("Media") { Patterns = ["*.mp4", "*.webm", "*.mp3", "*.wav", "*.m4a"] }]
        }));
        if (files.Count == 0) return;
        var file = files[0]; var localPath = AcquireOriginalPresentSource(file.TryGetLocalPath);
        if (string.IsNullOrWhiteSpace(localPath))
        {
            PublishOriginalPresentSource(() => _route.SetStatus("This storage provider does not expose a durable local asset path yet, so the object was not inserted."));
            return;
        }
        if (image) _editor.AddImage(_editor.Selection.SlideId, localPath, file.Name);
        else _editor.AddMedia(_editor.Selection.SlideId, localPath, MediaType(localPath), file.Name);
        PublishOriginalPresentSource(() => _bus.Fire(image ? "Present.Object.ImageAdded" : "Present.Object.MediaAdded"));
    }

    private static string MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4", ".webm" => "video/webm", ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".m4a" => "audio/mp4", _ => "application/octet-stream"
    };

    private void OnInlineTextChanged(Guid elementId, string text) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        EditField(() => _editor.SetElementText(_editor.Selection.SlideId, elementId, text));
    });

    private void OnTableEdit(Guid id, Func<NotesTableData, bool> edit) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not [{ Kind: PresentElementKind.Table, Locked: false } selected] ||
            selected.Id != id || _playback is not null || _busy || _closePreparing) return;
        _editor.EditTable(_editor.Selection.SlideId, id, edit);
    });

    private void OnTableSizeRequested(int rows, int columns) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected ||
            selected[0] is not { Kind: PresentElementKind.Table, Locked: false }) return;
        _route.SlideCanvas.CommitTextEdit();
        _editor.ResizeTable(_editor.Selection.SlideId, selected[0].Id, rows, columns);
    });

    private void OnTableDataRequested(string text) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected ||
            selected[0] is not { Kind: PresentElementKind.Table, Locked: false }) return;
        _route.SlideCanvas.CommitTextEdit();
        try
        {
            var parsed = DocumentTable.ParseRows(text ?? string.Empty, '|');
            if (parsed.Any(row => row.Length != parsed[0].Length))
            {
                PublishOriginalPresentSource(() => _route.SetStatus("Each row needs the same number of cells."));
                return;
            }
            if (_editor.UpdateTableValues(_editor.Selection.SlideId, selected[0].Id, parsed))
                PublishOriginalPresentSource(() => _route.SetStatus($"Updated the {parsed.Count} × {parsed[0].Length} table."));
        }
        catch (InvalidDataException error)
        {
            PublishOriginalPresentSource(() => _route.SetStatus(error.Message));
        }
    });


    private void OnChartSourceRequested(string workbookId, string title, string sheet, string range, bool live, long? revision) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var chart = _editor.SelectedElements.FirstOrDefault(element => element.Kind == PresentElementKind.Chart);
        if (chart is null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Select a chart before applying a Data source."));
            return;
        }
        _editor.SetChartSource(_editor.Selection.SlideId, chart.Id, workbookId, title, sheet, range,
            live ? PresentChartRevisionPolicy.Live : PresentChartRevisionPolicy.Pinned, revision);
        PublishOriginalPresentSource(() => _route.SetStatus(string.IsNullOrWhiteSpace(workbookId)
            ? "Chart Data source cleared; chart uses its local data."
            : $"Chart linked to Data \u00b7 {sheet} {range} \u00b7 {(live ? "Live (follow latest acknowledged revision)" : "Pinned")}. Refresh rows from Data to update pinned data."));
    });

    private (IReadOnlyList<Guid>? SlideIds, string? Error) ResolveExportScope(string scope, int fromSlide, int toSlide)
    {
        if (Document is null) return (null, "No presentation is open.");
        IReadOnlyList<Guid>? slideIds = scope switch
        {
            "Selected" => CurrentSlide is { } current ? [current.Id] : null,
            "Range" => ResolveExportRange(fromSlide, toSlide),
            _ => null
        };
        if (scope == "Range" && slideIds is null)
            return (null, $"Export range {fromSlide}\u2013{toSlide} is invalid for {Document.Slides.Count} slide(s).");
        if (scope == "Selected" && slideIds is null)
            return (null, "No slide is selected for the export scope.");
        return (slideIds, null);
    }

    private void OnExportWithScopeRequested(string scope, int fromSlide, int toSlide, bool includeNotes) => RunOriginalPresentEvent(() =>
    {
        if (Document is null) return;
        var (slideIds, error) = ResolveExportScope(scope, fromSlide, toSlide);
        if (error is not null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus(error + " Nothing was exported."));
            return;
        }
        _exportSlideIds = slideIds;
        _exportIncludeNotes = includeNotes;
        _exportExtension = _route.ExportExtension;
        ObserveOriginalPresentEvent(async () => await RunBusyAsync(PickExportAsync, "export this presentation"));
    });

    // viii.1 preflight: show the compatibility report for the scoped export
    // before any derived output is created.
    private void OnExportCompatibilityCheckRequested(string scope, int fromSlide, int toSlide, bool includeNotes, string extension) => RunOriginalPresentEvent(() =>
    {
        if (Document is not { } document) return;
        var (slideIds, error) = ResolveExportScope(scope, fromSlide, toSlide);
        if (error is not null)
        {
            PublishOriginalPresentSource(() => _route.SetExportCompatibilityText(error));
            return;
        }
        if (_exporter is not IPresentReportExportService reportExporter)
        {
            PublishOriginalPresentSource(() => _route.SetExportCompatibilityText(
                "Compatibility reporting is unavailable in this host; export will proceed without a preflight report."));
            return;
        }
        var snapshot = BuildExportSnapshot(document, slideIds, includeNotes);
        if (slideIds is not null && snapshot.Slides.Count == 0)
        {
            PublishOriginalPresentSource(() => _route.SetExportCompatibilityText(
                "Export scope contains no slides; nothing would be exported."));
            return;
        }
        var report = AcquireOriginalPresentSource(() => reportExporter.PreviewExport(snapshot,
            extension == ".9to1p" ? "export.9to1p" : "export.pptx")) with { Format = extension };
        LastCompatibilityReport = report;
        var text = PresentExportDetails(report, extension);
        PublishOriginalPresentSource(() => _route.SetExportCompatibilityText(text));
    });

    private static string PresentExportDetails(PresentCompatibilityReport? report, string extension)
    {
        var lines = report?.Issues.Select(issue => issue.FeatureType switch
        {
            "presentation-structure" or "slide-layout" => "Custom masters, layouts and sections stay in the original presentation.",
            "slide-background" => "Image backgrounds are replaced by the theme background.",
            "animation" or "transition" => "Animations and slide transitions are omitted.",
            _ => issue.Description
        }).Distinct().ToList() ?? [];
        if (extension is ".pdf" or ".png")
            lines.Insert(0, "Text and objects are flattened. Notes, actions and animations stay in Present.");
        if (extension == ".odp")
            lines.Insert(0, "Fonts and layout can change in OpenDocument.");
        if (report?.HasBlockingIssues == true) lines.Insert(0, "Resolve these issues before exporting.");
        return lines.Count == 0 ? "No known conversion issues for this selection." : string.Join("\n\n", lines);
    }

    private IReadOnlyList<Guid>? ResolveExportRange(int fromSlide, int toSlide)
    {
        if (Document is null || fromSlide < 1 || toSlide < fromSlide || toSlide > Document.Slides.Count) return null;
        return Document.Slides.Skip(fromSlide - 1).Take(toSlide - fromSlide + 1).Select(slide => slide.Id).ToArray();
    }

    private void OnChartTypeRequested(PresentChartType type) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected || selected[0].Kind != PresentElementKind.Chart) return;
        _editor.SetChartType(_editor.Selection.SlideId, selected[0].Id, type);
    });

    private void OnChartDataRequested(string text) => RunOriginalPresentEvent(() =>
    {
        if (_editor?.SelectedElements is not { Count: 1 } selected || selected[0].Kind != PresentElementKind.Chart) return;
        var categories = new List<string>(); var values = new List<double>();
        foreach (var line in (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var comma = line.LastIndexOf(','); if (comma <= 0) continue;
            if (!double.TryParse(line[(comma + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) continue;
            categories.Add(line[..comma].Trim()); values.Add(value);
        }
        if (categories.Count == 0) { PublishOriginalPresentSource(() => _route.SetStatus("Chart data needs lines in ‘Category, value’ format.")); return; }
        _editor.SetChartData(_editor.Selection.SlideId, selected[0].Id, categories, [new PresentChartSeries { Name = "Series 1", Values = values }]);
    });

    private void OnDistributeHorizontalRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.DistributeSelection(PresentDistribution.Horizontal);
    });
    private void OnDistributeVerticalRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.DistributeSelection(PresentDistribution.Vertical);
    });

    private void DisposeWorkspace()
    {
        _route.OpenDocumentRequested -= OnOpenDocumentRequested; _route.PinDocumentRequested -= OnPinDocumentRequested; _route.TemplateRequested -= OnTemplateRequested;
        _route.ReturnToLibraryRequested -= OnReturnToLibraryRequested; _route.AiCreateRequested -= OnAiCreateRequested; _route.AiEditRequested -= OnAiEditRequested;
        _route.AddImageRequested -= OnAddImageRequested; _route.AddMediaRequested -= OnAddMediaRequested; _route.AddTableRequested -= OnAddTableRequested; _route.AddChartRequested -= OnAddChartRequested;
        _route.TableEditRequested -= OnTableEdit;
        _route.InlineTextChanged -= OnInlineTextChanged; _route.TableSizeRequested -= OnTableSizeRequested; _route.TableDataRequested -= OnTableDataRequested; _route.ChartTypeRequested -= OnChartTypeRequested; _route.ChartDataRequested -= OnChartDataRequested;
        _route.ChartSourceRequested -= OnChartSourceRequested; _route.ExportWithScopeRequested -= OnExportWithScopeRequested; _route.ExportCompatibilityCheckRequested -= OnExportCompatibilityCheckRequested;
        _route.DistributeHorizontalRequested -= OnDistributeHorizontalRequested; _route.DistributeVerticalRequested -= OnDistributeVerticalRequested;
        _route.ShapeFillRequested -= OnShapeFillRequested; _route.ShapeStrokeRequested -= OnShapeStrokeRequested; _route.ShapeStrokeWidthRequested -= OnShapeStrokeWidthRequested;
    }
}
