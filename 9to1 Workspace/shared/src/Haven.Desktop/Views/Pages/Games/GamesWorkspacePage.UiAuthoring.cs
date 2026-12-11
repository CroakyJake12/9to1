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

    /// <summary>User-facing CUI name for an internal engine UI type. The
    /// engine type stays the storage format (existing scenes are preserved
    /// untouched); the authoring contract presented to the user is CUI.</summary>
    private static string UiElementLabel(string type) => type switch
    {
        "Control" => "Canvas", "Label" => "Text", "TextureRect" => "Image",
        "ColorRect" => "Rectangle", "TextEdit" => "Text input", _ => type
    };

    /// <summary>The canvas surface a new UI element belongs to: the selected
    /// node's own placeable parent, or — when a leaf element (Text, Button,
    /// Image, Rectangle, Text input) is selected — that element's nearest
    /// placeable canvas ancestor. A container selection that cannot be
    /// placed into (unsupported ancestry) is not silently retargeted to a
    /// distant ancestor; it stays refused and its inspector notice explains.</summary>
    private GodotSceneDocumentNode? ResolveUiPlacementParent(GodotSceneDocumentNode? node)
    {
        var current = node;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current is not null && seen.Add(current.NodePath))
        {
            if (current.IsEditable && CanPlaceUiComponent(current)) return current;
            if (current.Type is not ("Label" or "Button" or "TextureRect" or "ColorRect" or "TextEdit")) return null;
            current = current.Parent is { } parent
                ? _sceneDocument?.Nodes.FirstOrDefault(n => n.NodePath == parent) : null;
        }
        return null;
    }

    private (string Type, DateTime At)? _paletteKeyboardActivation;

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
            // Tunnel so the activation flag is armed before the button's own
            // key handling raises Click.
            button.AddHandler(InputElement.KeyDownEvent, (_, args) =>
            {
                if (args.Key == Key.Escape) { CancelUiPaletteDrag(); args.Handled = true; }
                // Keyboard creation parity with pointer drag: Enter/Space on a
                // focused palette button arms exactly one click placement into
                // the resolved canvas parent. A plain pointer click never sets
                // this, so press-release on the button cannot double-place a
                // drag that was cancelled outside the canvas.
                else if (args.Key is Key.Enter or Key.Space)
                    _paletteKeyboardActivation = (item.Type, DateTime.UtcNow);
            }, RoutingStrategies.Tunnel);
            button.Click += (_, _) =>
            {
                if (_paletteKeyboardActivation is not { } activation || activation.Type != item.Type
                    || (DateTime.UtcNow - activation.At).TotalSeconds > 2) return;
                _paletteKeyboardActivation = null;
                PlaceUiComponentFromPalette(item.Type);
            };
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
        var placementParent = editable ? ResolveUiPlacementParent(node) : null;
        var canPlace = placementParent is not null;
        foreach (var item in UiPalette)
        {
            Enabled("palette-" + item.Key, canPlace);
            if (_controls.TryGetValue("palette-" + item.Key, out var paletteButton))
                ToolTip.SetTip(paletteButton, canPlace
                    ? "Add " + UiElementLabel(item.Type) + " inside "
                        + (placementParent!.NodePath == "." ? "the scene root canvas" : placementParent.Name)
                        + " (drag onto the canvas, or press Enter)"
                    : "Select a UI element whose canvas can hold new elements first");
        }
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
        var parent = ResolveUiPlacementParent(EnsureSceneSelection());
        if (parent is null) return;
        CancelUiPaletteDrag();
        _uiPaletteDrag = new(type, parent.Identity, _sceneDocument!.SourceSha256, _sourceRevision, args.Pointer);
        control.Focus(); args.Pointer.Capture(control); args.Handled = true;
        Label("status", "Drag " + UiElementLabel(type) + " onto the UI canvas. Escape cancels placement.");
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

    /// <summary>Keyboard placement: resolve the same canvas parent a drag
    /// would use, choose a default position inside it (cascaded past existing
    /// siblings, clamped to the available area), and run the identical
    /// pending-drop action so revision/sha safety checks apply unchanged.</summary>
    private void PlaceUiComponentFromPalette(string type)
    {
        if (_busy || _loadingProject || _retiring || _activeView != "ui" || IsPreview || !IsSceneSource
            || _sceneDocument is not { IsEditable: true }) return;
        var parent = ResolveUiPlacementParent(EnsureSceneSelection());
        if (parent is null)
        {
            Label("status", "Select a UI element whose canvas can hold new elements first.");
            return;
        }
        GamesAuthoringControlGeometry geometry;
        try { geometry = UiPlacementGeometry(parent); }
        catch (InvalidOperationException error) { Label("status", error.Message); return; }
        var siblings = _sceneDocument!.Nodes.Count(node => node.Parent == parent.NodePath);
        var localX = Math.Min(24 + 16 * (siblings % 4), Math.Max(0, geometry.LocalSize.X - 24));
        var localY = Math.Min(24 + 16 * ((siblings / 4) % 4), Math.Max(0, geometry.LocalSize.Y - 24));
        var canvasPoint = new Point(
            geometry.CanvasBounds.X + localX * geometry.CanvasBounds.Width / geometry.LocalSize.X,
            geometry.CanvasBounds.Y + localY * geometry.CanvasBounds.Height / geometry.LocalSize.Y);
        _pendingUiDrop = new(type, parent.Identity, _sceneDocument.SourceSha256, _sourceRevision, canvasPoint);
        _ = ActAsync("place-ui-component");
    }

    private void PlaceUiComponent()
    {
        var drop = _pendingUiDrop; _pendingUiDrop = null;
        var selected = DemandEditableSceneNode();
        var parent = ResolveUiPlacementParent(selected);
        if (drop is null || _activeView != "ui" || parent is null || parent.Identity != drop.Parent
            || _sourceRevision != drop.Revision
            || _sceneDocument!.SourceSha256 != drop.SourceSha || parent.Type != "Control"
            || !CanPlaceUiComponent(parent))
            throw new InvalidOperationException("The UI scene or parent changed during placement. The source draft was preserved.");
        // EditScene edits through the selected node; make the resolved canvas
        // parent the edit target for this placement only. The new element
        // becomes the selection immediately below.
        _selectedSceneNode = parent.NodePath;
        PlaceUiComponentCore(parent, drop.Type, drop.CanvasPoint);
    }

    private void PlaceUiComponentCore(GodotSceneDocumentNode parent, string dropType, Point canvasPoint)
    {
        var geometry = UiPlacementGeometry(parent);
        if (!geometry.CanvasBounds.Contains(canvasPoint)) throw new InvalidOperationException("Place the element within the selected canvas bounds.");
        var local = geometry.ToLocal(canvasPoint);
        var x = local.X; var y = local.Y;
        var width = Math.Min(dropType == "TextureRect" ? 96 : 200, geometry.LocalSize.X - x);
        var height = Math.Min(dropType is "TextureRect" or "Control" or "Panel" ? 96 : 48, geometry.LocalSize.Y - y);
        if (width < 1 || height < 1) throw new InvalidOperationException("Place the element inside the available parent area.");
        var name = dropType; var index = 1;
        string PathFor(string candidate) => parent.NodePath == "." ? candidate : parent.NodePath + "/" + candidate;
        while (_sceneDocument!.Nodes.Any(node => node.NodePath == PathFor(name))) name = dropType + (++index).ToString(CultureInfo.InvariantCulture);
        var path = PathFor(name);
        EditScene((document, node) =>
        {
            var text = document.AddNode(document.SourceText, node.Identity, name, dropType);
            var next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
            text = next.SetControlOffsets(text, next.GetNode(path).Identity, x, y, x + width, y + height);
            if (dropType is "Label" or "Button" or "TextEdit")
            {
                next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
                text = next.SetControlText(text, next.GetNode(path).Identity, dropType == "Button" ? "New button" : "New text");
            }
            return text;
        });
        _selectedSceneNode = path;
        Label("status", "Added " + UiElementLabel(dropType) + " inside "
            + (parent.NodePath == "." ? "the scene root canvas" : parent.Name)
            + ". Save scene to publish it.");
    }
}
