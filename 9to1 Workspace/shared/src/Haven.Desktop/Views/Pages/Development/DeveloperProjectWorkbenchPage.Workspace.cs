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
    private StackPanel? _workspaceSidebar;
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

    private static Panel? ParentPanel(Control control) => control.Parent as Panel;

    private void CaptureWorkspaceSections()
    {
        if (_workspaceCaptured) return;
        var main = FindAuthored("dev-workbench-main") as CuiContainerControl;
        _workspaceMainLayout = main?.Layout;
        if (_workspaceMainLayout is null || main == null) return;
        // CUI unmounts invisible cells from the visual tree. Traverse the original
        // authored children before moving any section, including nested Properties.
        static IEnumerable<Control> Walk(CuiContainerControl node)
        {
            foreach (var child in node.AuthoredChildren)
            {
                yield return child;
                if (child is CuiContainerControl sub)
                    foreach (var nested in Walk(sub)) yield return nested;
            }
        }
        var authored = Walk(main).ToArray();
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
        RefreshWorkspaceSidebarCards();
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
                    ? running ? ["test", "visual", "props"] : ["visual", "props", "test"] : ["test"];
            }
            else
            {
                groups["code"] = ["code", "test", "output"];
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
            _workspaceControl.LayoutChanged += (_, _) =>
            {
                if (_work.IsRetiring || !_active) return;
                lock (_gate) SaveWorkspaceState();
                RefreshWorkspaceSidebarCards();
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
        if (editing) EnsureWorkspaceSidebar();
        else if (_workspaceSidebar is not null && _workspaceMainLayout is not null)
        {
            _workspaceMainLayout.Children.Remove(_workspaceSidebar);
            _workspaceSidebar = null;
        }
        if (notify) NotifyWorkspaceBindings();
    }

    private void SetWorkspaceKind(CuiWorkspaceLayoutKind kind, bool notify = true)
    {
        if (_workspaceControl is null) return;
        SaveWorkspaceState();
        LoadWorkspaceState(kind);
        RefreshWorkspaceSidebarCards();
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
            if (_workspaceSidebar is not null && _workspaceMainLayout is not null)
            {
                _workspaceMainLayout.Children.Remove(_workspaceSidebar);
                _workspaceSidebar = null;
            }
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

    private void ShowWorkspacePoppedMenu()
    {
        if (_workspaceControl is null || FindAuthored("dev-workspace-popped") is not Control anchor) return;
        var menu = new ContextMenu();
        foreach (var tool in _workspaceControl.Model.Popped.ToArray())
        {
            var title = WorkspaceTools.FirstOrDefault(t => t.Tool == tool) is { } e ? e.Title : tool;
            var moveIn = new MenuItem { Header = "Move in: " + title };
            moveIn.Click += (_, _) =>
            {
                _workspaceControl?.Model.MoveIn(tool);
                _workspaceControl?.Refresh();
                lock (_gate) SaveWorkspaceState();
                RefreshWorkspaceSidebarCards();
                NotifyWorkspaceBindings();
            };
            var delete = new MenuItem { Header = "Delete: " + title };
            delete.Click += (_, _) =>
            {
                _workspaceControl?.Model.DeleteTool(tool);
                _workspaceControl?.Refresh();
                lock (_gate) SaveWorkspaceState();
                RefreshWorkspaceSidebarCards();
                NotifyWorkspaceBindings();
            };
            menu.Items.Add(moveIn);
            menu.Items.Add(delete);
        }
        if (menu.Items.Count > 0) menu.Open(anchor);
    }

    private void EnsureWorkspaceSidebar()
    {
        if (_workspaceSidebar is not null || _workspaceMainLayout is null || _workspaceControl is null) return;
        var sidebar = new StackPanel { Spacing = 12, Width = 252, Margin = new Thickness(14, 8, 8, 0) };
        AutomationProperties.SetAutomationId(sidebar, "dev-workspace-sidebar");
        sidebar.Children.Add(new TextBlock { Text = "Workspace", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.Bold });
        var search = new TextBox { PlaceholderText = "Find windows…" };
        AutomationProperties.SetName(search, "Find windows");
        sidebar.Children.Add(search);
        var cards = new WrapPanel { };
        AutomationProperties.SetAutomationId(cards, "dev-workspace-catalogue");
        sidebar.Children.Add(cards);
        search.TextChanged += (_, _) => RefreshWorkspaceSidebarCards(search.Text ?? "");
        _workspaceSidebar = sidebar;
        _workspaceMainLayout.Children.Add(sidebar);
        Grid.SetColumn(sidebar, 1);
        Grid.SetRow(sidebar, 0);
        RefreshWorkspaceSidebarCards();
    }

    private void RefreshWorkspaceSidebarCards(string filter = "")
    {
        if (_workspaceSidebar?.Children.OfType<WrapPanel>().FirstOrDefault() is not WrapPanel cards) return;
        cards.Children.Clear();
        if (_workspaceControl is null) return;
        foreach (var (tool, title, _) in WorkspaceTools)
        {
            if (filter.Length > 0 && !title.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (tool is "visual" or "props" && !HasCuiDesignerSource()) continue;
            var placed = _workspaceControl.Model.IsPlaced(tool);
            var card = new Button
            {
                Content = placed ? title + " ✓" : title,
                MinHeight = 40, MinWidth = 111, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 6, 6),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left
            };
            AutomationProperties.SetAutomationId(card, "dev-workspace-card-" + tool);
            AutomationProperties.SetName(card, placed ? title + " (in workspace)" : title + " (add to workspace)");
            var capturedTool = tool;
            card.Click += (_, _) =>
            {
                _workspaceControl?.Model.ToggleTool(capturedTool);
                _workspaceControl?.Refresh();
                lock (_gate) SaveWorkspaceState();
                RefreshWorkspaceSidebarCards(filter);
                NotifyWorkspaceBindings();
            };
            card.PointerPressed += (_, e) =>
            {
                if (_workspaceControl is null) return;
                if (this.TranslatePoint(e.GetPosition(card), _workspaceControl) is { } point)
                    _workspaceControl.BeginCatalogueDrag(capturedTool, e.Pointer, point);
            };
            cards.Children.Add(card);
        }
    }

    private bool TryGetWorkspaceLayoutValue(string path, out object? value)
    {
        value = path switch
        {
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
