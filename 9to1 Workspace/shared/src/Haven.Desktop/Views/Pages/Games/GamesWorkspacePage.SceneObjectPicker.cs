using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private static readonly string[] ComponentCategories = ["All types", "2D", "3D", "Interface", "General"];
    private bool _resettingComponentPicker;
    private string? _componentNameSuggestion;

    private string ComponentDefaultFor(string view) => _componentTypesByView.GetValueOrDefault(view)
        ?? (view == "ui" ? "Control" : view == "2d" ? "Node2D" : "Node3D");

    private void InitializeComponentPicker()
    {
        Select("component-category").ItemsSource = ComponentCategories;
        Select("component-type").ItemTemplate = new FuncDataTemplate<string>((type, _) =>
            new TextBlock { FontFamily = EditorInterfaceFont(_controls["component-type"]), Text = ComponentLabel(type) });
        ResetComponentPicker("3d", "Node3D");
        Input("component-query").TextChanged += (_, _) => RefilterComponentPicker();
        Input("component-query").AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            var list = (ListBox)Select("component-type");
            if (!_showComponentDialog || args.Key != Key.Down || args.KeyModifiers != KeyModifiers.None
                || list.ItemCount == 0 || !list.IsEffectivelyVisible || !list.IsEffectivelyEnabled) return;
            var index = list.SelectedIndex >= 0 ? list.SelectedIndex : 0;
            list.ScrollIntoView(index);
            if (list.ContainerFromIndex(index) is null) list.UpdateLayout();
            // The actual ListBoxItem, not the list wrapper, owns keyboard focus.
            // Focus it first so native arrow selection works on subsequent presses.
            if (list.ContainerFromIndex(index) is not ListBoxItem result || !result.Focus(NavigationMethod.Directional)) return;
            list.SelectedIndex = index;
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        Select("component-category").SelectionChanged += (_, _) => RefilterComponentPicker();
        Select("component-type").SelectionChanged += (_, _) =>
        {
            if (_resettingComponentPicker) return;
            SuggestComponentName();
            Enabled("add-component", _initialized && !_busy && !_loadingProject && !_retiring && !IsPreview
                && IsSceneSource && SelectedSceneNode()?.IsEditable == true && Select("component-type").SelectedItem is string);
        };
    }

    private void ResetComponentPicker(string view, string selectedType)
    {
        _resettingComponentPicker = true;
        try
        {
            Input("component-query").Text = "";
            Select("component-category").SelectedIndex = 0;
            PresentComponentTypes(view, selectedType);
        }
        finally { _resettingComponentPicker = false; }
    }

    private void RefilterComponentPicker()
    {
        if (_resettingComponentPicker) return;
        PresentComponentTypes(_activeView, Select("component-type").SelectedItem as string);
    }

    private void PresentComponentTypes(string view, string? selectedType)
    {
        var preferredCategory = view == "ui" ? "Interface" : view == "2d" ? "2D" : "3D";
        var category = Select("component-category").SelectedItem as string ?? "All types";
        var tokens = (Input("component-query").Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var types = GodotSceneDocument.RegisteredNodeTypes.Where(type =>
                (category == "All types" || ComponentCategory(type) == category)
                && tokens.All(token => (ComponentLabel(type) + " " + type + " " + ComponentCategory(type))
                    .Contains(token, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(type => type == ComponentDefaultFor(view) ? 0 : ComponentCategory(type) == preferredCategory ? 1 : 2)
            .ThenBy(ComponentLabel, StringComparer.OrdinalIgnoreCase).ToArray();
        var list = Select("component-type");
        if (!list.Items.OfType<string>().SequenceEqual(types)) list.ItemsSource = types;
        list.SelectedItem = selectedType is not null && types.Contains(selectedType, StringComparer.Ordinal) ? selectedType : null;
        _bindings.Set("Games.NoComponentMatches", types.Length == 0);
    }

    private void SuggestComponentName()
    {
        if (!_showComponentDialog || Select("component-type").SelectedItem is not string type) return;
        var name = Input("component-name");
        if (!string.IsNullOrWhiteSpace(name.Text) && name.Text != _componentNameSuggestion) return;
        _componentNameSuggestion = ComponentLabel(type).Split(' ')[0];
        name.Text = _componentNameSuggestion;
    }

    private static string ComponentCategory(string type) => GodotSceneDocument.NodeTransformKind(type) switch
    {
        GodotSceneTransformKind.Canvas2D => "2D",
        GodotSceneTransformKind.Spatial3D => "3D",
        GodotSceneTransformKind.Control => "Interface",
        _ => "General"
    };

    private static string ComponentLabel(string type)
    {
        if (type is "Camera2D" or "Camera3D") return "Camera (" + ComponentCategory(type) + ")";
        var label = SceneGraphType(type);
        if (label == type)
            return Regex.Replace(Regex.Replace(type, "([A-Z])([A-Z][a-z])", "$1 $2"),
                "([a-z])([A-Z0-9])", "$1 $2");
        if (type is "CharacterBody2D" or "CharacterBody3D" or "StaticBody2D" or "StaticBody3D"
            or "RigidBody2D" or "RigidBody3D" or "CollisionShape2D" or "CollisionShape3D" or "Area2D" or "Area3D"
            or "Marker2D" or "Marker3D" or "AudioStreamPlayer2D" or "AudioStreamPlayer3D")
            return label + " (" + ComponentCategory(type) + ")";
        return label;
    }
}
