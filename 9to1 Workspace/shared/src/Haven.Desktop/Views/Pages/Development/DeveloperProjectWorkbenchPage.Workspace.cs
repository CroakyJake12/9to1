using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>Build V4 workspace editor host (Specification V8). The existing
/// workbench sections become tiles in the shared CUI workspace layout:
/// Edit layout shows frames/handles/catalogue; Done presents the seamless
/// normal workspace. Tool bodies are the genuine existing sections (never
/// recreated), tab switches retain their state, and leaving workspace mode
/// for a legacy panel restores every section to its original cell.</summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record WorkspacePlacement(string Tool, Control Control, Avalonia.Visual Parent, int Index, int Column, int Row, int ColumnSpan, int RowSpan);

    private static readonly (string Tool, string Title, string SectionId)[] WorkspaceTools =
    [
        ("explorer", "Explorer", "dev-explorer-section"),
        ("code", "Code Editor", "dev-editor-section"),
        ("visual", "Visual Editor", "dev-cui-designer-section"),
        ("test", "Test", "dev-test-section"),
        ("props", "Properties", "dev-static-preview-inspector"),
        ("output", "Output", "dev-runtime-section")
    ];

    private bool _workspaceActive, _workspaceEditing, _workspaceCaptured;
    private CuiWorkspaceLayoutControl? _workspaceControl;
    private string _toolFilter = "";
    private bool _showPopped;
    private readonly List<WorkspacePlacement> _workspacePlacements = [];
    private Panel? _workspaceMainLayout;
    private readonly Dictionary<string, (List<string> Order, List<string> Popped, Dictionary<string, List<string>> Groups,
        Dictionary<string, string> ActiveTabs, Dictionary<int, (double[], double[])> Tracks)> _workspaceStates = new(StringComparer.Ordinal);
    private string _workspaceStateKey = "default";

    private string WorkspaceFileKind()
    {
        var path = CurrentSourceTab()?.Path ?? _havenSourceDocumentPath ?? "";
        if (path.EndsWith(".cui", StringComparison.OrdinalIgnoreCase)) return "cui";
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return "cs";
        return "other";
    }

    private string ComputeWorkspaceStateKey()
    {
        var kind = _workspaceControl?.Model.Kind ?? CuiWorkspaceLayoutKind.FixedStates;
        return kind switch
        {
            CuiWorkspaceLayoutKind.Fixed => "fixed",
            CuiWorkspaceLayoutKind.Adaptive => "adaptive",
            _ => WorkspaceFileKind() + ":" + (_operationLiveTestView is not null ? "running" : "editing")
        };
    }

    private Control? FindAuthored(string automationId) =>
        this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c =>
            AutomationProperties.GetAutomationId(c) == automationId);

    // Hidden 9UI cells are temporarily detached from the visual tree. Traverse the
    // author's retained layout without walking an input's implementation template.
    private static IEnumerable<Control> AuthoredControls(Control root)
    {
        yield return root;
        if (root is CuiSceneHost || root is CuiMaterialBorder and not CuiContainerControl) yield break;
        IEnumerable<Control> children = root switch
        {
            CuiContainerControl container => container.AuthoredChildren,
            Panel panel => panel.Children,
            Decorator { Child: { } child } => [child],
            ContentControl { Content: Control child } => [child],
            _ => []
        };
        foreach (var control in children)
            foreach (var item in AuthoredControls(control)) yield return item;
    }

    private static Panel? ParentPanel(Control control) => control.Parent as Panel;

    private void CaptureWorkspaceSections()
    {
        if (_workspaceCaptured) return;
        var main = FindAuthored("dev-workbench-main") as CuiContainerControl;
        _workspaceMainLayout = main?.Layout;
        if (_workspaceMainLayout is null || main == null) return;
        // CUI unmounts invisible cells from the visual tree. Traverse the original
        // authored children before moving any section, including nested Properties.
        var authored = AuthoredControls(main).ToArray();
        foreach (var (tool, _, sectionId) in WorkspaceTools)
        {
            var section = authored.FirstOrDefault(c => c.Name == sectionId || AutomationProperties.GetAutomationId(c) == sectionId);
            if (section == null) continue;
            if (section.Parent is not Avalonia.Visual parent) continue;
            // CUI cells host sections under a Border cell inside the layout
            // panel; record the real visual parent (and panel index when the
            // parent is a panel) so restoration returns the section exactly.
            var index = parent is Panel panel ? panel.Children.IndexOf(section) : -1;
            _workspacePlacements.Add(new WorkspacePlacement(tool, section, parent, index,
                Grid.GetColumn(section), Grid.GetRow(section), Grid.GetColumnSpan(section), Grid.GetRowSpan(section)));
        }
        _workspaceCaptured = _workspacePlacements.Count == WorkspaceTools.Length;
        if (!_workspaceCaptured) _workspacePlacements.Clear();
    }

    private Control WorkspaceSection(string tool) => _workspacePlacements.Single(p => p.Tool == tool).Control;

    private void DetachWorkspaceBodies()
    {
        foreach (var entry in _workspacePlacements)
        {
            var section = entry.Control;
            if (entry.Parent is Panel panel) panel.Children.Remove(section);
            else if (entry.Parent is ContentControl content && ReferenceEquals(content.Content, section)) content.Content = null;
            else if (entry.Parent is Decorator decorator && ReferenceEquals(decorator.Child, section)) decorator.Child = null;
        }
    }

    private void RevealWorkspaceTool(string tool)
    {
        if (!_workspaceActive || _workspaceControl is null) return;
        var model = _workspaceControl.Model;
        if (model.Popped.Contains(tool))
        {
            _workspaceControl.ActivateDetached(tool);
            return;
        }
        if (model.AnchorOf(tool) is { } anchor)
        {
            if (model.ActiveToolOf(anchor) != tool) ShowWorkspaceTool(tool);
        }
        else
        {
            // Respect a custom arrangement that deliberately omits this tool.
            // Use the existing full panel without adding a tile outside Edit layout.
            ExitWorkspace(notify: false);
            _workbenchPanel = "code";
        }
    }

    private void ShowWorkspaceTool(string tool, bool toggle = false)
    {
        if (_workspaceControl == null) return;
        var model = _workspaceControl.Model;
        var anchor = model.AnchorOf(tool);
        if (anchor == null) model.MoveIn(tool);
        else if (toggle && model.ActiveToolOf(anchor) == tool)
        {
            var other = model.MembersOf(anchor).FirstOrDefault(t => t != tool);
            if (other != null) model.SetActiveTab(anchor, other);
            else if (model.Order.Count > 1) model.DeleteTool(tool);
        }
        else model.SetActiveTab(anchor, tool);
        _workspaceControl.Refresh();
        SaveWorkspaceState();
    }

    private void SaveWorkspaceState()
    {
        if (_workspaceControl is null) return;
        _workspaceStates[_workspaceStateKey] = _workspaceControl.Model.Snapshot();
    }

    private void LoadWorkspaceState(CuiWorkspaceLayoutKind kind)
    {
        var control = _workspaceControl!;
        control.Model.Kind = kind;
        _workspaceStateKey = ComputeWorkspaceStateKey();
        if (_workspaceStates.TryGetValue(_workspaceStateKey, out var snapshot))
        {
            control.Model.LoadState(_workspaceStateKey, snapshot.Order, snapshot.Popped, snapshot.Groups, snapshot.ActiveTabs, snapshot.Tracks);
        }
        else
        {
            var designer = WorkspaceFileKind() == "cui" && HasCuiDesignerSource();
            var running = _operationLiveTestView != null;
            var defaults = designer || running ? new[] { "code", running ? "test" : "visual" } : new[] { "explorer", "code" };
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var tracks = new Dictionary<int, (double[], double[])>();
            if (designer || running)
            {
                groups["code"] = ["code", "explorer", "output"];
                groups[defaults[1]] = designer
                    ? running ? ["test", "visual", "props"] : ["visual", "props"] : ["test"];
            }
            else
            {
                groups["code"] = ["code", "output"];
                tracks[2] = ([.23, .77], [1d]);
            }
            control.Model.LoadState(_workspaceStateKey, defaults, [], groups, null, tracks);
        }
        control.Refresh();
    }

    private void EnterWorkspace(bool notify = true, bool editing = true)
    {
        CaptureWorkspaceSections();
        if (_workspaceMainLayout is null || !_workspaceCaptured)
        { _status = "The workspace is still loading. Try Edit layout again."; return; }
        if (_workspaceControl is null)
        {
            DetachWorkspaceBodies();
            AddHandler(PointerPressedEvent, OnCataloguePress, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _workspaceControl = new CuiWorkspaceLayoutControl
            {
                ContentFactory = WorkspaceSection,
                BodiesOwnScrolling = true,
                Margin = new Thickness(12, 4, 12, 12),
                TitleFactory = tool => WorkspaceTools.FirstOrDefault(t => t.Tool == tool) is { } entry ? entry.Title : tool,
                Name = "dev-workspace-layout"
            };
            AutomationProperties.SetAutomationId(_workspaceControl, "dev-workspace-layout");
            AutomationProperties.SetName(_workspaceControl, "Build workspace tiles");
            _workspaceControl.DetachedKeyDown += OnWorkbenchKeyDown;
            _workspaceControl.DetachedKeyUp += OnWorkbenchKeyUp;
            _workspaceControl.LayoutChanged += (_, _) =>
            {
                if (_work.IsRetiring || !_active) return;
                lock (_gate) SaveWorkspaceState();
                NotifyWorkspaceBindings();
            };
            _workspaceMainLayout.Children.Add(_workspaceControl);
            Grid.SetColumn(_workspaceControl, 0);
            Grid.SetRow(_workspaceControl, 0);
            Grid.SetColumnSpan(_workspaceControl, 1);
            Grid.SetRowSpan(_workspaceControl, 1);
            _workspaceControl.Model.Kind = _initialKind;
            _workspaceStateKey = ComputeWorkspaceStateKey();
            LoadWorkspaceState(_workspaceControl.Model.Kind);
        }
        else
        {
            // Recompute the state key (file kind / running may have changed).
            var kind = _workspaceControl.Model.Kind;
            SaveWorkspaceState();
            LoadWorkspaceState(kind);
        }
        _workspaceActive = true;
        _draftPreviewOpened |= HasCuiDesignerSource();
        SetWorkspaceEditing(editing, notify: false);
        if (notify) NotifyWorkspaceBindings();
    }

    private void SetWorkspaceEditing(bool editing, bool notify = true)
    {
        if (_workspaceControl is null) return;
        _workspaceEditing = editing;
        _workspaceControl.SetEditing(editing);
        if (!editing) { _toolFilter = ""; _showPopped = false; }
        if (notify) NotifyWorkspaceBindings();
    }

    private void SetWorkspaceKind(CuiWorkspaceLayoutKind kind, bool notify = true)
    {
        if (_workspaceControl is null) return;
        SaveWorkspaceState();
        LoadWorkspaceState(kind);
        if (notify) NotifyWorkspaceBindings();
    }

    private void ExitWorkspace(bool notify = true)
    {
        if (_workspaceControl is not null)
        {
            SaveWorkspaceState();
            foreach (var (tool, _, _) in WorkspaceTools) _workspaceControl.ReleaseBody(tool);
            if (_workspaceMainLayout is not null && _workspaceControl.Parent is Panel parent)
                parent.Children.Remove(_workspaceControl);
            RemoveHandler(PointerPressedEvent, OnCataloguePress);
            _toolFilter = "";
            _showPopped = false;
            _workspaceControl.Dispose();
            _workspaceControl = null;
        }
        _workspaceActive = false;
        _workspaceEditing = false;
        foreach (var placement in _workspacePlacements.OrderBy(p => p.Index))
        {
            if (placement.Control.Parent is Panel currentPanel) currentPanel.Children.Remove(placement.Control);
            else if (placement.Control.Parent is ContentControl currentContent && ReferenceEquals(currentContent.Content, placement.Control)) currentContent.Content = null;
            else if (placement.Control.Parent is Decorator currentDecorator && ReferenceEquals(currentDecorator.Child, placement.Control)) currentDecorator.Child = null;
            if (placement.Parent is Panel parentPanel)
            {
                var index = Math.Min(Math.Max(placement.Index, 0), parentPanel.Children.Count);
                parentPanel.Children.Insert(index, placement.Control);
            }
            else if (placement.Parent is Decorator parentDecorator) parentDecorator.Child = placement.Control;
            else if (placement.Parent is ContentControl parentContent) parentContent.Content = placement.Control;
            Grid.SetColumn(placement.Control, placement.Column);
            Grid.SetRow(placement.Control, placement.Row);
            Grid.SetColumnSpan(placement.Control, placement.ColumnSpan);
            Grid.SetRowSpan(placement.Control, placement.RowSpan);
        }
        if (notify) NotifyWorkspaceBindings();
    }

    private void NotifyWorkspaceBindings()
    {
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            if (original.IsPublicationCurrent) NotifyOriginal(original);
        });
    }

    private void ShowWorkspacePoppedMenu() => _showPopped = !_showPopped;

    private void OnCataloguePress(object? sender, PointerPressedEventArgs args)
    {
        if (!_active || _work.IsRetiring || !_workspaceEditing || _workspaceControl is null ||
            args.Source is not Visual source || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        foreach (var parent in source.GetSelfAndVisualAncestors().OfType<Control>())
        {
            if (parent.DataContext is not CakeOS.Cui.ICuiBindingContext context ||
                !context.TryGetValue("card.Tool", out var key) || key is not string tool ||
                !IsAvailableWorkspaceTool(tool) || _workspaceControl.Model.Popped.Contains(tool)) continue;
            _workspaceControl.BeginCatalogueDrag(tool, args.Pointer, args.GetPosition(_workspaceControl));
            args.Handled = true;
            break;
        }
    }

    private bool IsAvailableWorkspaceTool(string tool) => WorkspaceTools.Any(item => item.Tool == tool) &&
        (tool is not ("visual" or "props") || HasCuiDesignerSource()) &&
        (tool != "test" || _operationLiveTestView is not null || _workspaceControl?.Model.IsPlaced(tool) == true);

    private Dictionary<string, object?>[] ToolCards(bool popped)
    {
        if (!_workspaceEditing || _workspaceControl is null) return [];
        var model = _workspaceControl.Model;
        return WorkspaceTools.Where(item => model.Popped.Contains(item.Tool) == popped &&
                (popped || IsAvailableWorkspaceTool(item.Tool) && item.Title.Contains(_toolFilter, StringComparison.OrdinalIgnoreCase)))
            .Select(item => new Dictionary<string, object?>
            {
                ["Tool"] = item.Tool, ["Title"] = item.Title, ["Placed"] = model.IsPlaced(item.Tool),
                ["Hint"] = model.IsPlaced(item.Tool) ? $"Remove {item.Title} from layout" : $"Add {item.Title} to layout"
            }).ToArray();
    }

    private static bool IsToolCardAction(string command) => command is
        "dev.workspace.toggle" or "dev.workspace.move-in" or "dev.workspace.remove";

    private ValueTask DispatchToolCard(string command, object? parameter, CancellationToken token)
    {
        var generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            token.ThrowIfCancellationRequested();
            if (!_workspaceEditing || _workspaceControl is null || parameter is not string tool ||
                !WorkspaceTools.Any(item => item.Tool == tool)) return;
            var model = _workspaceControl.Model;
            if (command == "dev.workspace.toggle" && !model.Popped.Contains(tool) && IsAvailableWorkspaceTool(tool))
                model.ToggleTool(tool);
            else if (_showPopped && model.Popped.Contains(tool))
            {
                if (command == "dev.workspace.move-in") model.MoveIn(tool);
                else if (command == "dev.workspace.remove") model.DeleteTool(tool);
                else return;
            }
            else return;
            if (model.Popped.Count == 0) _showPopped = false;
            _workspaceControl.Refresh();
            SaveWorkspaceState();
            NotifyOriginal(original);
        });
        return ValueTask.CompletedTask;
    }

    private bool TryGetWorkspaceLayoutValue(string path, out object? value)
    {
        value = path switch
        {
            "WorkspaceFilter" => _toolFilter,
            "WorkspaceCards" => ToolCards(false),
            "WorkspaceFloatingCards" => ToolCards(true),
            "WorkspacePoppedVisible" => _showPopped && _workspaceControl is { Model.Popped.Count: > 0 },
            "WorkspaceCatalogueWidth" => Math.Clamp(_workbenchWidth * .25, 156, 246),
            "WorkspaceInactive" => !_workspaceEditing,
            "WorkspaceShortcuts" => !_workspaceActive || _workbenchTools,
            "WorkspaceNormal" => _workspaceActive && !_workspaceEditing,
            "WorkspaceEditing" => _workspaceActive && _workspaceEditing,
            "WorkspaceTypeFixed" => _workspaceControl?.Model.Kind == CuiWorkspaceLayoutKind.Fixed,
            "WorkspaceTypeAdaptive" => _workspaceControl?.Model.Kind == CuiWorkspaceLayoutKind.Adaptive,
            "WorkspaceTypeFixedStates" => _workspaceControl is null || _workspaceControl.Model.Kind == CuiWorkspaceLayoutKind.FixedStates,
            "WorkspaceHasPopped" => _workspaceControl is { Model.Popped.Count: > 0 },
            "WorkspacePoppedLabel" => _workspaceControl is { } c ? $"Popped-out windows ({c.Model.Popped.Count})" : "Popped-out windows",
            _ => null
        };
        return value is not null;
    }
}
