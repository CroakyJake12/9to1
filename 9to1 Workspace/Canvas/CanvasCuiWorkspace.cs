using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using Haven.Application;

namespace HavenOS.Apps.Canvas;

public enum CanvasWorkspaceCommandKind { Open, Import, Flush, Export, Undo, Redo, FitView, ZoomIn, ZoomOut }
public enum CanvasExportFormat { Rnote, Canvas, Pdf, Svg, Png }
public sealed record CanvasWorkspaceCommand(CanvasWorkspaceCommandKind Kind, Guid? ArtifactId, Guid? BaseRevisionId)
{
    public CanvasExportFormat Format { get; init; } = CanvasExportFormat.Rnote;
}

/// <summary>App-owned semantic bindings; the native host supplies Home-brokered typed dispatch.</summary>
public sealed class CanvasCuiWorkspace : ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    private readonly Func<CanvasWorkspaceCommand, CancellationToken, ValueTask> _dispatch;
    private readonly Func<CanvasWorkspaceCommandKind, bool> _isAvailable;
    private readonly CanvasToolState? _tools;
    private readonly ICanvasEraserInput? _eraser;
    private readonly ICanvasSelectionInput? _selectionInput;
    private CanvasArtifact? _snapshot;
    private string _persistence = "No Canvas artifact is open";
    private string _compatibility = "";
    private string _selection = "No content selected";
    private string? _unavailableToolStatus;
    private int _viewZoomPercent = 100;
    private bool _showPenOptions;
    private bool _showDetails, _showExport;

    public void ShowNotice(string? text)
    {
        _unavailableToolStatus = text;
        RefreshAvailability();
    }
    private static readonly Dictionary<string, CanvasRnoteInkKind> Shapes = new(StringComparer.Ordinal)
    {
        ["Rectangle"] = CanvasRnoteInkKind.Rectangle,
        ["Ellipse"] = CanvasRnoteInkKind.Ellipse,
        ["Line"] = CanvasRnoteInkKind.Line,
        ["Arrow"] = CanvasRnoteInkKind.Arrow
    };
    private string _typedColour = "#000000";
    private static readonly IReadOnlyDictionary<string, string> InkColours =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Black"] = "#FF000000", ["Red"] = "#FFD53942", ["Blue"] = "#FF2563EB",
            ["Green"] = "#FF00866D", ["Purple"] = "#FF7E4ED4", ["Orange"] = "#FFF68920"
        };
    public string ViewZoomLabel => _viewZoomPercent.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    public event PropertyChangedEventHandler? PropertyChanged;
    public Func<bool>? RequestAsk { get; init; }

    public CanvasCuiWorkspace(Func<CanvasWorkspaceCommand, CancellationToken, ValueTask> dispatch,
        Func<CanvasWorkspaceCommandKind, bool> isAvailable, CanvasToolState? tools = null,ICanvasEraserInput? eraser = null, ICanvasSelectionInput? selection = null)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _isAvailable = isAvailable ?? throw new ArgumentNullException(nameof(isAvailable));
        _tools = tools;_eraser=eraser;_selectionInput=selection;
        if (_selectionInput is not null) _selectionInput.Changed += ToolsChanged;
        if(_eraser is not null)_eraser.Changed+=ToolsChanged;
        if (_tools is not null) _tools.Changed += ToolsChanged;
    }

    public const string WorkspaceSource = "UI/CanvasWorkspace.cui";
    public const string HostSource = "Host/UI/CanvasHost.cui";

    public static CuiDocument LoadDocument() =>
        new CuiEmbeddedViews(typeof(CanvasCuiWorkspace).Assembly).LoadStateful(WorkspaceSource);

    public void Refresh(CanvasArtifact? snapshot, string persistenceStatus, CanvasImportCompatibilityReport? report = null,
        IReadOnlyList<Guid>? selectedIds = null)
    {
        _snapshot = snapshot is null ? null : CanvasArtifactCodec.Deserialize(CanvasArtifactCodec.Serialize(snapshot));
        _persistence = persistenceStatus;
        _compatibility = report?.SourceFormat switch
        {
            "pdf" => "Imported PDF pages are background images.",
            "png" or "jpg" or "jpeg" or "svg" => "The imported picture is a single background.",
            "rnote" or "xopp" => "New ink is editable. Imported items stay together.",
            _ => ""
        };
        _selection = selectedIds is { Count: > 0 } ? $"{selectedIds.Count} selected" : "No content selected";
        _unavailableToolStatus = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public bool TryGetValue(string path, out object? value)
    {
        foreach (var definition in CanvasToolState.Definitions)
        {
            if (path == "Can" + definition.DisplayName + "Tool")
            {
                // Tool buttons stay pressable while a document is open so an
                // unavailable tool can report WHY (ToolCapabilityStatus)
                // instead of silently ignoring the press; dispatch still
                // refuses to select an unavailable tool.
                value = _snapshot is not null;
                return true;
            }
            if (path == definition.DisplayName + "ToolSelected")
            {
                value = _tools?.Selected == definition.Tool;
                return true;
            }
            if (path == definition.DisplayName + "ToolLabel")
            {
                value = definition.DisplayName;
                return true;
            }
        }
        if (path.StartsWith("ShapeChoice", StringComparison.Ordinal) &&
            Shapes.TryGetValue(path["ShapeChoice".Length..], out var kind))
        {
            value = _tools?.ShapeKind == kind;
            return true;
        }
        if (path.StartsWith("InkSwatch", StringComparison.Ordinal) && InkColours.TryGetValue(path[9..], out var colour))
        {
            value = string.Equals(_tools?.InkStyle.Color, colour, StringComparison.OrdinalIgnoreCase);
            return true;
        }
        value = path switch
        {
            "Notice" => _unavailableToolStatus ?? "",
            "StatusDetailsOpen" => _showDetails,
            "ExportMenuOpen" => _showExport && _isAvailable(CanvasWorkspaceCommandKind.Export),
            "HasNotice" => !string.IsNullOrEmpty(_unavailableToolStatus),
            "InkWidth" => _tools?.InkStyle.BaseWidth ?? 2.5,
            "InkWidthLabel" => $"{_tools?.InkStyle.BaseWidth:0.#} px",
            "InkOpacity" => (_tools?.InkStyle.Opacity ?? 1) * 100,
            "InkOpacityLabel" => $"{Math.Round((_tools?.InkStyle.Opacity ?? 1) * 100)}%",
            "InkSolid" => _tools?.InkStyle is { Kind: CanvasRnoteInkKind.Solid, TextureSeed: null },
            "InkPencil" => _tools?.InkStyle.TextureSeed.HasValue == true,
            "InkMarker" => _tools?.InkStyle.Kind == CanvasRnoteInkKind.Marker,
            "InkColourEntry" => _typedColour,
            "PenPresetsVisible" => _showPenOptions && _tools?.Selected is CanvasPrimaryTool.Pen or CanvasPrimaryTool.Insert,
            "EraserNatural" => _tools?.EraserOptions.Mode == CanvasEraserMode.Natural,
            "EraserQuick" => _tools?.EraserOptions.Mode == CanvasEraserMode.Quick,
            "EraserPartial" => _tools?.EraserOptions.NaturalStyle == CanvasNaturalEraserStyle.PartialStroke,
            "EraserWhole" => _tools?.EraserOptions.NaturalStyle == CanvasNaturalEraserStyle.WholeStroke,
            "EraserWidthLabel" => $"{_tools?.EraserOptions.Width:0.#} px",
            "HasSelection" => _selectionInput?.HasTarget == true,
            "HasMove" => _selectionInput?.HasMovePreview == true,
            "DisplayName" => _snapshot?.DisplayName ?? "Canvas",
            "ViewZoomLabel" => ViewZoomLabel,
            "PersistenceStatus" => _persistence,
            "CompatibilityStatus" => _compatibility,
            "SelectionSummary" => _selectionInput?.TargetSummary ?? _selection,
            "LayersSummary" => _snapshot is { Pages.Count: > 0 } snapshot
                ? string.Join("; ", snapshot.Pages[0].Layers.Select((layer, index) =>
                    $"{index + 1}. {layer.Name}{(layer.IsVisible ? string.Empty : " (hidden)")}{(layer.IsLocked ? " (locked)" : string.Empty)}"))
                : "No layers (no artifact open)", 
            "SelectionOptionsVisible" => _tools?.Selected == CanvasPrimaryTool.Select,
            "CanChooseSelection" => SelectionActionAvailable("9to1.Canvas.Selection.Next"),
            "CanClearSelection" => SelectionActionAvailable("9to1.Canvas.Selection.Clear"),
            "CanNudgeSelection" => SelectionActionAvailable("9to1.Canvas.Selection.Right"),
            "CanReviewSelectionMove" => SelectionActionAvailable("9to1.Canvas.Selection.Move"),
            "CanDeleteSelection" => SelectionActionAvailable("9to1.Canvas.Selection.Delete"),
            "SelectedStrokeSummary" => _selectionInput?.ShortLabel ?? "Select a stroke",
            "SelectionMoveSummary" => _selectionInput?.MoveSummary ?? "No move preview",
            "SelectionInputStatus" => _selectionInput?.Status ?? "The native selection port is unavailable",
            "SelectionFeedbackStatus" => _selectionInput?.FeedbackStatus ?? "Selection feedback is unavailable",
            "ArtifactId" => _snapshot?.ArtifactId,
            "RevisionId" => _snapshot?.RevisionId,
            // Open/Import/Save stay pressable while a document is open so a
            // press reports where the action lives (home screen / Home
            // approval commits) instead of silently doing nothing; dispatch
            // still refuses to run them from this surface.
            "CanOpen" => _snapshot is not null,
            "CanImport" => _snapshot is not null,
            "CanFlush" => _snapshot is not null,
            "CanExport" => IsActionAvailable("9to1.Canvas.Artifact.Export") == true,
            "CanUndo" => IsActionAvailable("9to1.Canvas.History.Undo") == true,
            "CanFitView" => IsActionAvailable("9to1.Canvas.View.Fit") == true,
            "CanZoomIn" => IsActionAvailable("9to1.Canvas.View.ZoomIn") == true,
            "CanZoomOut" => IsActionAvailable("9to1.Canvas.View.ZoomOut") == true,
            "CanRedo" => IsActionAvailable("9to1.Canvas.History.Redo") == true,
            "CanNaturalErase" => EraserOptionAvailable("9to1.Canvas.Erase.Natural"),
            "CanQuickErase" => EraserOptionAvailable("9to1.Canvas.Erase.Quick"),
            "CanWholeErase" => EraserOptionAvailable("9to1.Canvas.Erase.Whole"),
            "CanPartialErase" => EraserOptionAvailable("9to1.Canvas.Erase.Partial"),
            "CanEditEraser" => _eraser?.CanCapture==true && _tools?.EraserOptions.Mode==CanvasEraserMode.Natural,
            "CanChooseEraseTarget" => EraserOptionAvailable("9to1.Canvas.Erase.Next"),
            "CanEraseChosenTarget" => EraserOptionAvailable("9to1.Canvas.Erase.Chosen"),
            "EraseTargetSummary" => _eraser?.TargetSummary ?? "No stroke chosen",
            "EraseInputStatus" => _eraser?.Status ?? "Eraser input is unavailable",
            "PenOptionsVisible" => _tools?.Selected is CanvasPrimaryTool.Pen or CanvasPrimaryTool.Insert,
            "BrushChoicesVisible" => _tools?.Selected == CanvasPrimaryTool.Pen,
            "ShapesVisible" => _tools?.Selected == CanvasPrimaryTool.Insert,
            "EraserOptionsVisible" => _tools?.Selected==CanvasPrimaryTool.Eraser,
            "CanEditInk" => IsActionAvailable("9to1.Canvas.Ink.Solid") == true,
            "SelectedToolName" => _tools?.Selected.ToString() ?? "Select",
            "ToolOptionsVisible" => _tools?.Selected is CanvasPrimaryTool.Pen or CanvasPrimaryTool.Insert or CanvasPrimaryTool.Select or CanvasPrimaryTool.Eraser or CanvasPrimaryTool.Tools,
            "ToolOptionsSummary" => OptionsSummary(),
            "ToolCapabilityStatus" => _unavailableToolStatus ?? (_tools is null ? "Native tool input is unavailable" : _tools.Capability(_tools.Selected).Reason),
            "AiSurfaceVisible" => _tools?.Ai?.Snapshot.Visibility == CanvasAiSurfaceVisibility.Expanded,
            "AiIndicatorVisible" => _tools?.Ai?.Snapshot.Indicator is { } indicator && indicator != CanvasAiSessionIndicator.None,
            "AiIndicatorLabel" => _tools?.Ai?.Snapshot.Indicator.ToString() ?? "AI",
            _ => null
        };
        return path is "InkWidth" or "InkWidthLabel" or "InkOpacity" or "InkOpacityLabel" or "InkSolid" or "InkPencil" or "InkMarker"
            or "BrushChoicesVisible" or "ShapesVisible" or "InkColourEntry" or "PenPresetsVisible" or "EraserNatural" or "EraserQuick" or "EraserPartial" or "EraserWhole"
            or "EraserWidthLabel" or "HasSelection" or "HasMove" or "Notice" or "HasNotice" or "ExportMenuOpen" or "StatusDetailsOpen" or "DisplayName" or "ViewZoomLabel" or "PersistenceStatus" or "CompatibilityStatus" or "SelectionSummary" or "LayersSummary" or "ArtifactId" or "RevisionId"
            or "CanOpen" or "CanImport" or "CanFlush" or "CanExport" or "CanUndo" or "CanRedo" or "CanEditInk"
            or "CanFitView" or "CanZoomIn" or "CanZoomOut"
            or "CanNaturalErase" or "CanQuickErase" or "CanWholeErase" or "CanPartialErase" or "CanEditEraser" or "CanChooseEraseTarget" or "CanEraseChosenTarget" or "EraseTargetSummary" or "EraseInputStatus" or "EraserOptionsVisible" or "PenOptionsVisible"
            or "SelectionOptionsVisible" or "CanChooseSelection" or "CanClearSelection" or "CanNudgeSelection" or "CanReviewSelectionMove" or "CanDeleteSelection"
            or "SelectedStrokeSummary" or "SelectionMoveSummary" or "SelectionInputStatus" or "SelectionFeedbackStatus"
            or "SelectedToolName" or "ToolOptionsVisible" or "ToolOptionsSummary" or "ToolCapabilityStatus" or "AiSurfaceVisible" or "AiIndicatorVisible" or "AiIndicatorLabel";
    }

    /// <summary>Reflect the native viewport's transient zoom, without changing the document or admitting an action.</summary>
    public void RefreshViewZoom(double zoom)
    {
        if (!double.IsFinite(zoom) || zoom is < 0.25 or > 8) return;
        var percent = (int)Math.Round(zoom * 100, MidpointRounding.AwayFromZero);
        if (percent == _viewZoomPercent) return;
        _viewZoomPercent = percent;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ViewZoomLabel)));
    }

    /// <summary>The owning host calls this when its live Home/read-only/capability state changes.</summary>
    public void RefreshAvailability() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public bool SetToolValue(string path, object? value)
    {
        if (_tools is null || IsActionAvailable("9to1.Canvas.Ink.Solid") != true) return false;
        var style = _tools.InkStyle;
        if (path == "InkColourEntry" && value is string text && text.Length <= 32)
        {
            _typedColour = text;
            return true;
        }
        if (value is not double number || !double.IsFinite(number)) return false;
        var next = path switch
        {
            "InkWidth" when number is >= .5 and <= 200 => style with { BaseWidth = Math.Round(number * 2) / 2 },
            "InkOpacity" when number is >= 0 and <= 100 => style with { Opacity = Math.Round(number) / 100d },
            _ => null
        };
        if (next is null) return false;
        if (style != next) _tools.SetInkStyle(next);
        return true;
    }

    public bool? IsActionAvailable(string command)
    {
        if (command is "9to1.Canvas.DismissNotice" or "9to1.Canvas.Details") return true;
        if (command == "9to1.Canvas.ExportMenu") return _snapshot is not null && _isAvailable(CanvasWorkspaceCommandKind.Export);
        if (command == "9to1.Canvas.Tool.ai" && RequestAsk is not null) return _snapshot is not null;
        if (command.StartsWith("9to1.Canvas.Selection.", StringComparison.Ordinal)) return SelectionActionAvailable(command);
        if(command.StartsWith("9to1.Canvas.Erase.",StringComparison.Ordinal))return EraserOptionAvailable(command);
        if (command.StartsWith("9to1.Canvas.Shape.", StringComparison.Ordinal))
            return _snapshot is not null && _tools?.Selected == CanvasPrimaryTool.Insert &&
                _tools.Capability(CanvasPrimaryTool.Insert).Available && Shapes.ContainsKey(command["9to1.Canvas.Shape.".Length..]);
        if (IsInkOption(command)) return _snapshot is not null && _tools?.Selected is CanvasPrimaryTool.Pen or CanvasPrimaryTool.Insert &&
            _tools.Capability(_tools.Selected).Available;
        if (TryTool(command, out var tool)) return _snapshot is not null && _tools?.Capability(tool).Available == true;
        return TryCommand(command, out var kind) && _isAvailable(kind)
            && (_snapshot is not null || kind is CanvasWorkspaceCommandKind.Open or CanvasWorkspaceCommandKind.Import);
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (parameter is not null) throw new ArgumentException("Canvas document commands do not accept raw paths or caller identity arguments.", nameof(parameter));
        cancellationToken.ThrowIfCancellationRequested();
        if (command is "9to1.Canvas.Details" or "9to1.Canvas.ExportMenu")
        {
            if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
            _showDetails = command == "9to1.Canvas.Details" && !_showDetails;
            _showExport = command == "9to1.Canvas.ExportMenu" && !_showExport;
            ShowNotice(null);
            return ValueTask.CompletedTask;
        }
        if (command == "9to1.Canvas.DismissNotice")
        {
            _unavailableToolStatus = null;
            RefreshAvailability();
            return ValueTask.CompletedTask;
        }
        if (command.StartsWith("9to1.Canvas.Selection.", StringComparison.Ordinal))
        {
            if (!SelectionActionAvailable(command)) throw new NotSupportedException("This selection action is unavailable in the current original revision.");
            switch (command)
            {
                case "9to1.Canvas.Selection.Previous": _selectionInput!.ChooseTarget(-1); break;
                case "9to1.Canvas.Selection.Next": _selectionInput!.ChooseTarget(1); break;
                case "9to1.Canvas.Selection.Clear": _selectionInput!.ClearTarget(); break;
                case "9to1.Canvas.Selection.Left": _selectionInput!.AdjustMove(-10, 0); break;
                case "9to1.Canvas.Selection.Right": _selectionInput!.AdjustMove(10, 0); break;
                case "9to1.Canvas.Selection.Up": _selectionInput!.AdjustMove(0, -10); break;
                case "9to1.Canvas.Selection.Down": _selectionInput!.AdjustMove(0, 10); break;
                case "9to1.Canvas.Selection.Move": return new(_selectionInput!.RequestMoveAsync(cancellationToken));
                case "9to1.Canvas.Selection.Delete": return new(_selectionInput!.RequestDeleteAsync(cancellationToken));
            }
            return ValueTask.CompletedTask;
        }
        if(command.StartsWith("9to1.Canvas.Erase.",StringComparison.Ordinal))
        {
            if(!EraserOptionAvailable(command))throw new NotSupportedException("This eraser action is unavailable in the current document.");
            if(command=="9to1.Canvas.Erase.Previous" || command=="9to1.Canvas.Erase.Next")
                _eraser!.ChooseTarget(command.EndsWith("Previous",StringComparison.Ordinal) ? -1 : 1);
            else if(command=="9to1.Canvas.Erase.Chosen")return new ValueTask(_eraser!.RequestChosenTargetAsync(cancellationToken));
            else _tools!.SetEraserOptions(ProposedEraserOptions(command));
            return ValueTask.CompletedTask;
        }
        if (command.StartsWith("9to1.Canvas.Shape.", StringComparison.Ordinal))
        {
            if (IsActionAvailable(command) == true)
                _tools!.SetShape(Shapes[command["9to1.Canvas.Shape.".Length..]]);
            return ValueTask.CompletedTask;
        }
        if (IsInkOption(command))
        {
            if (IsActionAvailable(command) != true) throw new NotSupportedException("Rnote pen options require the active native pen adapter");
            _unavailableToolStatus = null;
            var style = _tools!.InkStyle;
            if (command == "9to1.Canvas.Ink.Presets")
            {
                _showPenOptions = !_showPenOptions;
                _typedColour = style.Color;
                RefreshAvailability();
                return ValueTask.CompletedTask;
            }
            if (command == "9to1.Canvas.Ink.ApplyColour")
            {
                var colour = _typedColour.Trim().TrimStart('#');
                if (colour.Length is not (6 or 8) || !colour.All(char.IsAsciiHexDigit))
                {
                    _unavailableToolStatus = "Use six hex digits for RGB or eight for ARGB.";
                    RefreshAvailability();
                    return ValueTask.CompletedTask;
                }
                _typedColour = (colour.Length == 6 ? "#FF" : "#") + colour.ToUpperInvariant();
                _tools.SetInkStyle(style with { Color = _typedColour });
                return ValueTask.CompletedTask;
            }
            if (InkColours.TryGetValue(command["9to1.Canvas.Ink.".Length..], out var selected))
            {
                _typedColour = selected;
                _tools.SetInkStyle(style with { Color = selected });
                return ValueTask.CompletedTask;
            }
            _tools.SetInkStyle(command switch
            {
                "9to1.Canvas.Ink.Solid" => style with { Kind = CanvasRnoteInkKind.Solid, TextureSeed = null },
                "9to1.Canvas.Ink.Marker" => style with { Kind = CanvasRnoteInkKind.Marker, TextureSeed = null },
                "9to1.Canvas.Ink.Pencil" => style with
                {
                    Kind = CanvasRnoteInkKind.Solid,
                    TextureSeed = style.TextureSeed.HasValue ? null : 0u
                },
                "9to1.Canvas.Ink.Fine" => style with { Kind = CanvasRnoteInkKind.Solid, BaseWidth = 2, Opacity = 1, TextureSeed = null },
                "9to1.Canvas.Ink.Bold" => style with { Kind = CanvasRnoteInkKind.Solid, BaseWidth = 7, Opacity = 1, TextureSeed = null },
                "9to1.Canvas.Ink.Highlight" => style with { Kind = CanvasRnoteInkKind.Marker, BaseWidth = 18, Opacity = .5, TextureSeed = null },
                "9to1.Canvas.Ink.Narrower" => style with { BaseWidth = Math.Max(0.5, style.BaseWidth - 0.5) },
                "9to1.Canvas.Ink.Wider" => style with { BaseWidth = Math.Min(200, style.BaseWidth + 0.5) },
                "9to1.Canvas.Ink.LessOpaque" => style with { Opacity = Math.Max(0, style.Opacity - 0.1) },
                "9to1.Canvas.Ink.MoreOpaque" => style with { Opacity = Math.Min(1, style.Opacity + 0.1) },
                _ => throw new NotSupportedException(),
            });
            return ValueTask.CompletedTask;
        }
        if (TryTool(command, out var tool))
        {
            if (tool == CanvasPrimaryTool.AI && RequestAsk is { } ask)
            {
                _unavailableToolStatus = ask() ? null : "Open a drawing in a standard Haven tab to use Ask.";
                RefreshAvailability();
                return ValueTask.CompletedTask;
            }
            if (IsActionAvailable(command) != true)
            {
                _unavailableToolStatus = tool == CanvasPrimaryTool.AI
                    ? "Use Ask in Haven’s address bar to start a conversation about this tab."
                    : _tools?.Capability(tool).Reason ?? "This tool is unavailable.";
                RefreshAvailability();
                return ValueTask.CompletedTask;
            }
            _unavailableToolStatus = null;
            _showPenOptions = tool is CanvasPrimaryTool.Pen or CanvasPrimaryTool.Insert && _tools!.Selected == tool && !_showPenOptions;
            _typedColour = _tools!.InkStyle.Color;
            _tools.Select(tool);
            return ValueTask.CompletedTask;
        }
        if (!TryCommand(command, out var kind) || IsActionAvailable(command) != true)
        {
            // Open/Import/Flush live on the Canvas home / Home approval flow,
            // not in this editor surface: report where the action belongs
            // instead of throwing invisibly. Other kinds keep fail-closed throws.
            var reason = kind switch
            {
                CanvasWorkspaceCommandKind.Open => "Open another Canvas from All canvases — this editor keeps the current Canvas open.",
                CanvasWorkspaceCommandKind.Import => "Import a Rnote or Xournal++ drawing from the Canvas home (Import drawing).",
                CanvasWorkspaceCommandKind.Flush => "Canvas changes save through Home approval as strokes commit — there is no separate Save step.",
                CanvasWorkspaceCommandKind.Export => "Export needs a desktop window with a file picker.",
                _ => null,
            };
            if (reason is null) throw new NotSupportedException("The Canvas action is unavailable in this host state.");
            _unavailableToolStatus = reason;
            RefreshAvailability();
            return ValueTask.CompletedTask;
        }
        _unavailableToolStatus = null;
        // Capture the target at invocation. Later focus/selection changes cannot
        // silently retarget the operation while Home is authorizing it.
        var format = command switch
        {
            "9to1.Canvas.Export.Native" => CanvasExportFormat.Canvas,
            "9to1.Canvas.Export.Pdf" => CanvasExportFormat.Pdf,
            "9to1.Canvas.Export.Svg" => CanvasExportFormat.Svg,
            "9to1.Canvas.Export.Png" => CanvasExportFormat.Png,
            _ => CanvasExportFormat.Rnote
        };
        _showExport = false;
        RefreshAvailability();
        return _dispatch(new(kind, _snapshot?.ArtifactId, _snapshot?.RevisionId) { Format = format }, cancellationToken);
    }

    private static bool TryCommand(string command, out CanvasWorkspaceCommandKind kind)
    {
        kind = command switch
        {
            "9to1.Canvas.Artifact.Open" => CanvasWorkspaceCommandKind.Open,
            "9to1.Canvas.Import" => CanvasWorkspaceCommandKind.Import,
            "9to1.Canvas.Artifact.Save" => CanvasWorkspaceCommandKind.Flush,
            "9to1.Canvas.Artifact.Export" or "9to1.Canvas.Export.Native" or "9to1.Canvas.Export.Pdf" or
                "9to1.Canvas.Export.Svg" or "9to1.Canvas.Export.Png" => CanvasWorkspaceCommandKind.Export,
            "9to1.Canvas.History.Undo" => CanvasWorkspaceCommandKind.Undo,
            "9to1.Canvas.History.Redo" => CanvasWorkspaceCommandKind.Redo,
            "9to1.Canvas.View.Fit" => CanvasWorkspaceCommandKind.FitView,
            "9to1.Canvas.View.ZoomIn" => CanvasWorkspaceCommandKind.ZoomIn,
            "9to1.Canvas.View.ZoomOut" => CanvasWorkspaceCommandKind.ZoomOut,
            _ => (CanvasWorkspaceCommandKind)(-1)
        };
        return Enum.IsDefined(kind);
    }

    private static bool TryTool(string command, out CanvasPrimaryTool tool)
    {
        foreach (var definition in CanvasToolState.Definitions)
            if (command == definition.ToolId) { tool = definition.Tool; return true; }
        tool = default;
        return false;
    }

    private static bool IsInkOption(string command) => command is "9to1.Canvas.Ink.Solid" or "9to1.Canvas.Ink.Marker" or "9to1.Canvas.Ink.Pencil"
        or "9to1.Canvas.Ink.Black" or "9to1.Canvas.Ink.Red" or "9to1.Canvas.Ink.Blue" or "9to1.Canvas.Ink.Narrower"
        or "9to1.Canvas.Ink.Green" or "9to1.Canvas.Ink.Purple" or "9to1.Canvas.Ink.Orange"
        or "9to1.Canvas.Ink.Presets" or "9to1.Canvas.Ink.ApplyColour" or "9to1.Canvas.Ink.Fine"
        or "9to1.Canvas.Ink.Bold" or "9to1.Canvas.Ink.Highlight"
        or "9to1.Canvas.Ink.Wider" or "9to1.Canvas.Ink.LessOpaque" or "9to1.Canvas.Ink.MoreOpaque";

    private CanvasEraserOptions ProposedEraserOptions(string command)
    {
        var options=_tools!.EraserOptions;
        return command switch
        {
            "9to1.Canvas.Erase.Natural"=>options with {Mode=CanvasEraserMode.Natural},
            "9to1.Canvas.Erase.Quick"=>options with {Mode=CanvasEraserMode.Quick},
            "9to1.Canvas.Erase.Whole"=>options with {Mode=CanvasEraserMode.Natural,NaturalStyle=CanvasNaturalEraserStyle.WholeStroke},
            "9to1.Canvas.Erase.Partial"=>options with {Mode=CanvasEraserMode.Natural,NaturalStyle=CanvasNaturalEraserStyle.PartialStroke},
            "9to1.Canvas.Erase.Narrower"=>options with {Width=Math.Max(1,options.Width-1)},
            "9to1.Canvas.Erase.Wider"=>options with {Width=Math.Min(500,options.Width+1)},
            _=>throw new NotSupportedException("Unknown eraser option.")
        };
    }
    private bool EraserOptionAvailable(string command)
    {
        if(_snapshot is null || _tools is null || _tools.Selected!=CanvasPrimaryTool.Eraser || _eraser?.HasSubmittedOperation==true)return false;
        if(command is "9to1.Canvas.Erase.Previous" or "9to1.Canvas.Erase.Next")return _eraser?.CanCapture==true && _tools.EraserOptions.Mode==CanvasEraserMode.Quick;
        if(command=="9to1.Canvas.Erase.Chosen")return _eraser?.CanCapture==true && _eraser.HasTarget &&
            _eraser.CanDeleteChosenTarget && _tools.EraserOptions.Mode==CanvasEraserMode.Quick;
        if(command is not ("9to1.Canvas.Erase.Natural" or "9to1.Canvas.Erase.Quick" or "9to1.Canvas.Erase.Whole" or "9to1.Canvas.Erase.Partial" or "9to1.Canvas.Erase.Narrower" or "9to1.Canvas.Erase.Wider"))return false;
        if((command is "9to1.Canvas.Erase.Narrower" or "9to1.Canvas.Erase.Wider") && _tools.EraserOptions.Mode!=CanvasEraserMode.Natural)return false;
        return _tools.EraserCapability(ProposedEraserOptions(command)).Available;
    }
    private bool SelectionActionAvailable(string command)
    {
        if (_snapshot is null || _tools?.Selected != CanvasPrimaryTool.Select || _selectionInput?.CanCapture != true) return false;
        return command switch
        {
            "9to1.Canvas.Selection.Previous" or "9to1.Canvas.Selection.Next" => true,
            "9to1.Canvas.Selection.Clear" => _selectionInput.HasTarget,
            "9to1.Canvas.Selection.Left" or "9to1.Canvas.Selection.Right" or "9to1.Canvas.Selection.Up" or "9to1.Canvas.Selection.Down" => _selectionInput.CanMove,
            "9to1.Canvas.Selection.Move" => _selectionInput.CanMove && _selectionInput.HasMovePreview,
            "9to1.Canvas.Selection.Delete" => _selectionInput.CanDelete,
            _ => false
        };
    }
    private string OptionsSummary() => _tools?.Selected switch
    {
        CanvasPrimaryTool.Select => _selectionInput?.TargetSummary ?? "No stroke selected",
        CanvasPrimaryTool.Pen => $"{(_tools.InkStyle.TextureSeed.HasValue ? "Pencil" : _tools.InkStyle.Kind.ToString())} · {_tools.InkStyle.BaseWidth}px · {(int)Math.Round(_tools.InkStyle.Opacity * 100)}%",
        CanvasPrimaryTool.Eraser => $"{_tools.EraserOptions.Mode} · {_tools.EraserOptions.NaturalStyle} · {_tools.EraserOptions.Width}px",
        // s8.B.d.vii.1/vii.6: name the catalogue and the actual capability
        // reason; never present an empty panel as if it were the tool.
        CanvasPrimaryTool.Insert => $"Drag to draw a {_tools.ShapeKind.ToString().ToLowerInvariant()}.",
        CanvasPrimaryTool.Tools => _tools.Capability(CanvasPrimaryTool.Tools).Reason,
        CanvasPrimaryTool.Pan => _tools.Capability(CanvasPrimaryTool.Pan).Reason,
        _ => _tools is null ? "" : _tools.Capability(_tools.Selected).Reason,
    };
    private void ToolsChanged(object? sender, EventArgs args) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_tools is not null) _tools.Changed -= ToolsChanged; if(_eraser is not null)_eraser.Changed-=ToolsChanged; if (_selectionInput is not null) _selectionInput.Changed -= ToolsChanged; }
}
