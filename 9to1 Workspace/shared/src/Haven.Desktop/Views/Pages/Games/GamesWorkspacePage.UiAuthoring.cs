using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record UiStyleBaseline(decimal? FontSize, string FontColor, string FillColor);
    private UiStyleBaseline? _uiStyleBaseline;
    private sealed record UiPaletteDrag(string Type, GodotSceneNodeIdentity Parent, string SourceSha, long Revision, IPointer Pointer);
    private sealed record UiDrop(string Type, GodotSceneNodeIdentity Parent, string SourceSha, long Revision, Point CanvasPoint);
    private UiPaletteDrag? _uiPaletteDrag;
    private UiDrop? _pendingUiDrop;
    private static readonly (string Key, string Type)[] UiPalette =
    [("control", "Control"), ("label", "Label"), ("button", "Button"), ("image", "TextureRect"), ("rectangle", "ColorRect"), ("panel", "Panel"), ("text", "TextEdit")];

    private void MountUiAuthoringControls()
    {
        Mount("hud-font-size", new NumericUpDown { Minimum = 1, Maximum = 256, Increment = 1, FormatString = "0" });
        Mount("hud-font-color", new TextBox()); Mount("hud-fill-color", new TextBox());
        var apply = new Button(); Mount("apply-style", apply);
        apply.Click += async (_, _) => await ActAsync("apply-style");
        foreach (var item in UiPalette)
        {
            var button = new Button(); Mount("palette-" + item.Key, button);
            button.AddHandler(PointerPressedEvent, (_, args) => BeginUiPaletteDrag(item.Type, button, args), RoutingStrategies.Tunnel);
            button.AddHandler(PointerReleasedEvent, (_, args) => EndUiPaletteDrag(args), RoutingStrategies.Tunnel);
            button.PointerCaptureLost += (_, _) => _uiPaletteDrag = null;
            button.KeyDown += (_, args) =>
            { if (args.Key == Key.Escape) { CancelUiPaletteDrag(); args.Handled = true; } };
        }
    }

    private void PresentUiStyle(GodotSceneDocumentNode? node, bool newIdentity, bool editable)
    {
        var text = node?.Type is "Label" or "Button" or "TextEdit";
        var fill = node?.Type == "ColorRect";
        _bindings.Set("Games.TextStyle", _activeView == "ui" && text && !IsPreview);
        _bindings.Set("Games.FillStyle", _activeView == "ui" && fill && !IsPreview);
        _bindings.Set("Games.ControlStyle", _activeView == "ui" && (text || fill) && !IsPreview);
        if (newIdentity)
        {
            _uiStyleBaseline = new(node?.Property("theme_override_font_sizes/font_size")?.Number is { } value
                    && value is >= 1 and <= 256 && Math.Truncate(value) == value ? (decimal)value : null,
                StyleHex(node?.Property("theme_override_colors/font_color")), StyleHex(node?.Property("color")));
            Number("hud-font-size").Value = _uiStyleBaseline.FontSize;
            Input("hud-font-color").Text = _uiStyleBaseline.FontColor;
            Input("hud-fill-color").Text = _uiStyleBaseline.FillColor;
        }
        Enabled("hud-font-size", editable && text);
        Input("hud-font-color").IsReadOnly = !editable || !text;
        Input("hud-fill-color").IsReadOnly = !editable || !fill;
        Enabled("apply-style", editable && (text || fill));
        var canPlace = editable && CanPlaceUiComponent(node);
        foreach (var item in UiPalette) Enabled("palette-" + item.Key, canPlace);
    }

    private static string StyleHex(GodotSceneDocumentProperty? property)
    {
        if (property is not { Kind: GodotSceneValueKind.Color, Components.Count: 4 }) return "";
        var channels = property.Components;
        if (channels.Any(x => x is < 0 or > 1)) return "";
        return "#" + string.Concat(channels.Select(x => ((byte)Math.Round(x * 255)).ToString("X2", CultureInfo.InvariantCulture)));
    }

    private static GodotAuthoringColor? ReadStyleHex(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text[0] != '#' || text.Length is not (7 or 9) || text.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF"))
            throw new InvalidDataException("Use #RRGGBB or #RRGGBBAA for a colour, or leave it blank to keep its existing value.");
        double Channel(int index) => byte.Parse(text.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
        return new(Channel(1), Channel(3), Channel(5), text.Length == 9 ? Channel(7) : 1);
    }

    private void ApplyUiStyle()
    {
        var node = DemandEditableSceneNode();
        var baseline = _uiStyleBaseline ?? throw new InvalidOperationException("Select a UI object before editing its style.");
        var size = Number("hud-font-size").Value;
        int? requestedSize = size == baseline.FontSize || size is null ? null :
            decimal.Truncate(size.Value) == size.Value && size is >= 1 and <= 256 ? (int)size.Value :
            throw new InvalidDataException("Use a whole-number font size from 1 to 256.");
        var fontText = Input("hud-font-color").Text ?? "";
        var fillText = Input("hud-fill-color").Text ?? "";
        var font = fontText == baseline.FontColor ? null : ReadStyleHex(fontText);
        var fill = fillText == baseline.FillColor ? null : ReadStyleHex(fillText);
        if (node.Type == "ColorRect") { requestedSize = null; font = null; }
        else fill = null;
        EditScene((document, selected) => document.SetControlStyle(document.SourceText, selected.Identity, requestedSize, font, fill));
    }

    private void BeginUiPaletteDrag(string type, Control control, PointerPressedEventArgs args)
    {
        if (_busy || _loadingProject || _retiring || _activeView != "ui" || !args.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        var parent = SelectedSceneNode();
        if (!CanPlaceUiComponent(parent)) return;
        CancelUiPaletteDrag();
        _uiPaletteDrag = new(type, parent!.Identity, _sceneDocument!.SourceSha256, _sourceRevision, args.Pointer);
        control.Focus(); args.Pointer.Capture(control); args.Handled = true;
        Label("status", "Drag " + type + " onto the UI canvas. Escape cancels placement.");
    }

    private void EndUiPaletteDrag(PointerReleasedEventArgs args)
    {
        if (_uiPaletteDrag is not { } drag || drag.Pointer != args.Pointer) return;
        var canvasPoint = UiCanvasPoint(args);
        CancelUiPaletteDrag(); args.Handled = true;
        if (canvasPoint is null)
        { Label("status", "Placement cancelled outside the UI canvas."); return; }
        _pendingUiDrop = new(drag.Type, drag.Parent, drag.SourceSha, drag.Revision, canvasPoint.Value);
        _ = ActAsync("place-ui-component");
    }

    private Point? UiCanvasPoint(PointerEventArgs args)
    {
        if (_activeView != "ui") return null;
        if (!_authoringVisible)
            return _sceneViewport.TryGetHudCanvasPoint(args.GetPosition(_sceneViewport), out var point) ? point : null;
        var local = args.GetPosition(_embeddedHost); var canvas = _sceneViewport.HudCanvasSize;
        var factor = Math.Min(_embeddedHost.Bounds.Width / canvas.Width, _embeddedHost.Bounds.Height / canvas.Height);
        if (!double.IsFinite(factor) || factor <= 0) return null;
        var left = (_embeddedHost.Bounds.Width - canvas.Width * factor) / 2;
        var top = (_embeddedHost.Bounds.Height - canvas.Height * factor) / 2;
        var result = new Point((local.X - left) / factor, (local.Y - top) / factor);
        return new Rect(default(Point), canvas).Contains(result) ? result : null;
    }

    private void CancelUiPaletteDrag()
    {
        var drag = _uiPaletteDrag; _uiPaletteDrag = null;
        drag?.Pointer.Capture(null);
    }

    private void PlaceUiComponent()
    {
        var drop = _pendingUiDrop; _pendingUiDrop = null;
        var parent = DemandEditableSceneNode();
        if (drop is null || _activeView != "ui" || parent.Identity != drop.Parent || _sourceRevision != drop.Revision
            || _sceneDocument!.SourceSha256 != drop.SourceSha || parent.Type != "Control"
            || !CanPlaceUiComponent(parent))
            throw new InvalidOperationException("The UI scene or parent changed during placement. The source draft was preserved.");
        var geometry = UiPlacementGeometry(parent);
        if (!geometry.CanvasBounds.Contains(drop.CanvasPoint)) throw new InvalidOperationException("Drop the component within the selected Control's bounds.");
        var local = geometry.ToLocal(drop.CanvasPoint);
        var x = local.X; var y = local.Y;
        var width = Math.Min(drop.Type == "TextureRect" ? 96 : 200, geometry.LocalSize.X - x);
        var height = Math.Min(drop.Type is "TextureRect" or "Control" or "Panel" ? 96 : 48, geometry.LocalSize.Y - y);
        if (width < 1 || height < 1) throw new InvalidOperationException("Drop the component inside the available parent area.");
        var name = drop.Type; var index = 1;
        string PathFor(string candidate) => parent.NodePath == "." ? candidate : parent.NodePath + "/" + candidate;
        while (_sceneDocument.Nodes.Any(node => node.NodePath == PathFor(name))) name = drop.Type + (++index).ToString(CultureInfo.InvariantCulture);
        var path = PathFor(name);
        EditScene((document, node) =>
        {
            var text = document.AddNode(document.SourceText, node.Identity, name, drop.Type);
            var next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
            text = next.SetControlOffsets(text, next.GetNode(path).Identity, x, y, x + width, y + height);
            if (drop.Type is "Label" or "Button" or "TextEdit")
            {
                next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
                text = next.SetControlText(text, next.GetNode(path).Identity, drop.Type == "Button" ? "New button" : "New text");
            }
            return text;
        });
        _selectedSceneNode = path;
    }
}
