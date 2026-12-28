using Haven.Application;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    internal Container DrawingHost { get; } = new() { Name = "Write.Document.DrawingHost", Layout = HavenLayout.Canvas };
    internal WriteDocumentEditor? SharedInkEditor => _editor;

    // Native Canvas controls composite above the retained document. Their
    // clipping and input must follow the same topmost surface as the ribbon.
    internal HavenRect? InkOccluder => _openPopup?.Card.Bounds ?? _formPanel?.Bounds ??
        Root.DescendantsAndSelf().OfType<Select>().FirstOrDefault(select => select.IsExpanded)
            ?.GetPopupLayout(Root.Bounds)?.Bounds;
    internal event EventHandler? DrawingRequested;
    internal event EventHandler? PageDrawingRequested;
    private WriteDocumentEditor? _drawingEditor;
    private Guid? _drawingPage, _dismissedBlock;
    internal Guid? PageDrawingId => CanDraw && ReferenceEquals(_drawingEditor, _editor) ? _drawingPage : null;

    internal void SetPageDrawing(Guid? page)
    {
        _drawingEditor = _editor;
        _drawingPage = page;
        _dismissedBlock = page == null ? _editor?.SelectedBlockId : null;
        RebuildRibbon();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }
    internal event EventHandler? PresentationChanged;
    private bool _sharedInkConfigured;
    internal bool CanDraw => _sharedInkConfigured && !_hostReadOnly && _editMode == WriteEditMode.Edit &&
        _editor is { AllowsDirectEdit: true };
    /// <summary>The ribbon Pen button from the latest RebuildRibbon, kept so
    /// RefreshCommands can re-assert its configured Enabled state after
    /// SetBusy blanket-enables every button (see WordWriteHavenScene.SetBusy).</summary>
    internal Haven.UI.Components.Button? PenButton { get; private set; }
    internal HavenElement DrawingToolsHost { get; } = CreateDrawingToolsHost();
    private readonly Container _inkCommands = new() { Name = "Write.InkCommands", Layout = HavenLayout.Horizontal };
    private static HavenElement CreateDrawingToolsHost()
    {
        // NativeHost (not Container): HavenSceneControl.RefreshNativeControls
        // only realizes registered native controls for NativeHost/Video/Web
        // elements, so a plain Container host would never show the tools.
        var host = new Haven.UI.Components.NativeHost { Name = "Write.Drawing.Tools" };
        host.Accessibility.AccessibleName = "Shared drawing tools";
        host.SetValue(HavenProperties.Width, HavenLength.Px(750));
        host.SetValue(HavenProperties.Height, HavenLength.Px(34));
        host.SetValue(HavenProperties.Clip, true);
        return host;
    }

    internal void ConfigureSharedInk(bool configured)
    {
        _sharedInkConfigured = configured;
        RebuildRibbon();
    }

    internal void SelectSharedInk(Guid blockId)
    {
        if (_editor is null) return;
        _dismissedBlock = null;
        _editor.SelectBlock(blockId);
        OnDocumentSelectionChangedCore(this, EventArgs.Empty);
    }

    internal bool InsertSharedInkDrawing()
    {
        if (_editor is null) return false;
        _drawingPage = _dismissedBlock = null;
        _editor.InsertSharedInk();
        RebuildAll();
        return true;
    }

    private void AddSharedInkInsertion()
    {
        var drawing = Btn("Write.Insert.Drawing", "Drawing");
        drawing.Accessibility.Description = _sharedInkConfigured
            ? "Insert a shared drawing when the native drawing engine is available."
            : "Shared drawing is unavailable because a compatible Home drawing engine is not connected.";
        drawing.SetValue(HavenProperties.Enabled, _sharedInkConfigured);
        drawing.Invoked += (_, _) => OwnOriginalCallback(() => DrawingRequested?.Invoke(this, EventArgs.Empty));
        RibbonContent.Add(drawing);
    }

    private bool AddSharedInkControls()
    {
        if (_drawingEditor != null && (!CanDraw || !ReferenceEquals(_editor, _drawingEditor)))
        {
            _drawingEditor = null;
            _drawingPage = _dismissedBlock = null;
        }
        var drawing = CanDraw && (PageDrawingId != null || _editor?.SelectedBlock?.SharedProductivityBundles is not null &&
            _editor.SelectedBlockId != _dismissedBlock);
        _inkCommands.SetValue(HavenProperties.Visibility, drawing ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (!drawing) return false;
        // Composition, tools, labels and selected state are owned by WriteSharedInk.cui.
        // This is only its existing native mounting boundary within the Write chrome.
        DrawingToolsHost.Parent?.Remove(DrawingToolsHost);
        // Give the native CUI toolbar the visible width so its own horizontal
        // scrolling remains usable in a narrow centre group.
        DrawingToolsHost.SetValue(HavenProperties.Width, HavenLength.Px(_commandSpace > 0 ? Math.Min(750, _commandSpace) : 750));
        _inkCommands.Add(DrawingToolsHost);
        return true;
    }
}
