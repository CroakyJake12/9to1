using System.Numerics;
using Avalonia;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private bool TryEngineHudGeometry(GodotSceneDocumentNode node, out GamesAuthoringControlGeometry? geometry)
    {
        geometry = null;
        if (!_authoringVisible || _activeView != "ui" || !IsSceneSource || _authoringPublication is not { } publication
            || !ReferenceEquals(_authoringBridge, publication.Bridge) || publication.State.Revision != _sourceRevision
            || _sceneDocument!.ProjectRoot != publication.ProjectRoot || _sceneDocument.SceneRelativePath != publication.SceneRelativePath
            || _sceneDocument.SourceSha256 != publication.SourceSha || Input("source").Text != _sceneDocument.SourceText
            || node.Identity.ProjectRoot != publication.ProjectRoot || node.Identity.SceneRelativePath != publication.SceneRelativePath)
            return false;
        return GamesAuthoringControlGeometry.TryRead(publication.State, publication.Bridge.LastAppliedLayout,
            node.NodePath, out geometry);
    }

    private bool TryEngineHudInspection(GodotSceneDocumentNode node, out Vector2 parentSize, out Vector2 resolvedSize)
    {
        parentSize = resolvedSize = default;
        if (!TryEngineHudGeometry(node, out var geometry)) return false;
        var parent = !node.TopLevel && node.Parent is { } path
            ? _sceneDocument!.Nodes.FirstOrDefault(n => n.NodePath == path) : null;
        if (parent?.Control is not null)
        {
            if (!TryEngineHudGeometry(parent, out var parentGeometry)) return false;
            parentSize = new((float)parentGeometry!.LocalSize.X, (float)parentGeometry.LocalSize.Y);
        }
        else parentSize = new((float)_sceneViewport.HudCanvasSize.Width, (float)_sceneViewport.HudCanvasSize.Height);
        resolvedSize = new((float)geometry!.LocalSize.X, (float)geometry.LocalSize.Y);
        return true;
    }

    private GamesHudEditBaseline ReadHudInspection(GodotSceneDocumentNode node)
    {
        if (TryEngineHudInspection(node, out var parentSize, out var size))
            return GamesHudEditor.Read(_sceneDocument!, node, parentSize, true, size);
        var parent = HudParentRect(node, _sceneDocument!);
        return GamesHudEditor.Read(_sceneDocument!, node, new((float)parent.Width, (float)parent.Height),
            !_authoringVisible && HasSupportedHudAncestors(node, _sceneDocument!));
    }

    private void RefreshEngineHudGeometry()
    {
        if (_activeView != "ui" || SelectedSceneNode() is not { Control: not null } selected) return;
        var next = ReadHudInspection(selected);
        if (_hudBaseline == next || HasPendingHudInspectorInput()) return;
        _inspectorIdentity = null;
        PresentAuthoringInspector();
    }

    private bool HasPendingHudInspectorInput() => _hudBaseline is { } baseline
        && (Input("hud-text").Text != baseline.Text || Select("hud-anchor").SelectedIndex != baseline.AnchorIndex
            || Number("hud-x").Value != (decimal)baseline.X || Number("hud-y").Value != (decimal)baseline.Y
            || Number("hud-width").Value != (decimal)baseline.Width
            || Number("hud-height").Value != (decimal)baseline.Height
            || _uiStyleBaseline is { } style && (Number("hud-font-size").Value != style.FontSize
                || Input("hud-font-color").Text != style.FontColor || Input("hud-fill-color").Text != style.FillColor));

    private bool CanPlaceUiComponent(GodotSceneDocumentNode? node) => node?.Type == "Control"
        && node.Control?.IsSupported == true && _sceneDocument is not null
        && (_authoringVisible ? TryEngineHudGeometry(node, out _) : HasSupportedHudAncestors(node, _sceneDocument));

    private GamesAuthoringControlGeometry UiPlacementGeometry(GodotSceneDocumentNode parent)
    {
        if (_authoringVisible)
        {
            if (TryEngineHudGeometry(parent, out var geometry)) return geometry!;
            throw new InvalidOperationException("Wait for this scene's current UI layout before placing a component.");
        }
        if (!HasSupportedHudAncestors(parent, _sceneDocument!))
            throw new InvalidOperationException("This parent requires the engine's computed layout before placing a component.");
        var outer = HudParentRect(parent, _sceneDocument!);
        var layout = parent.Control!.ResolveRect(new((float)outer.Width, (float)outer.Height));
        return new(new Rect(outer.X + layout.X, outer.Y + layout.Y, layout.Width, layout.Height), new(layout.Width, layout.Height));
    }
}
