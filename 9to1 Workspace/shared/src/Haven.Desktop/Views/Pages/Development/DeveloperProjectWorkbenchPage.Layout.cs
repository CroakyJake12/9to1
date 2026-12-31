using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>Presentation only. Project, editor, draft, process, mission and close owners remain
/// the existing workbench. Switching panels never submits work or changes a source selection.</summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private string _workbenchPanel = "code", _workbenchExplorer = "files", _workbenchOutput = "output";
    private bool _workbenchTools, _workbenchExplorerHidden, _workbenchSearchContents;
    private bool _draftPreviewOpened, _draftPreviewShowDetails, _draftPreviewShowComponents, _draftPreviewShowTextTools,
        _draftPreviewInspectorProperties;
    private const double CuiDesignerWideWidth = 940;
    // Stacked Visual already receives 3/5 of the workspace before chrome. Below
    // this height nesting the hierarchy beneath the canvas makes both unusably short.
    private const double MinimumStackedSplitInspectorWorkbenchHeight = 820;
    private bool _workbenchOutputVisible, _workbenchFind, _workbenchLineEndings, _workbenchReview;
    private const double SplitSideBySideWidth = 1050, SplitExplorerWidth = 1200, VisualSplitExplorerWidth = 1440, SingleExplorerWidth = 800;
    private const double WorkbenchExplorerWidth = 232, SplitSecondaryFraction = 0.4;
    private double _workbenchWidth = 1440, _workbenchHeight = 900;

    private bool ShowsCodeAndVisual => _workbenchPanel == "split-visual";
    private bool ShowsEditorSplit => _workbenchPanel == "split" || ShowsCodeAndVisual;
    private bool ShowsCuiVisualEditor => _workspaceActive
        ? _workspaceControl?.Model.IsPlaced("visual") == true : _workbenchPanel == "preview" || ShowsCodeAndVisual;
    private bool ShowsWorkbenchOutput => _workbenchOutputVisible || _manualRunStop is not null;
    private double WorkbenchOutputHeight => _workbenchHeight <= 650 ? 150d : 210d;
    private bool NeedsFullVisualForComponents => ShowsCodeAndVisual && _workbenchWidth < SplitSideBySideWidth &&
        _workbenchHeight - (ShowsWorkbenchOutput ? WorkbenchOutputHeight : 0) < MinimumStackedSplitInspectorWorkbenchHeight;
    private bool ShowsCuiComponentsRail => _draftPreviewShowComponents && !NeedsFullVisualForComponents;
    // Only the explicit Properties subview in a narrow, side-by-side designer
    // shares the short vertical rail with its canvas. Keep Tree/Add and the
    // already bounded short stacked editor on their established geometry.
    private bool GivesSplitPropertiesMoreRoom => ShowsCodeAndVisual && _workbenchWidth >= SplitSideBySideWidth &&
        CuiDesignerViewportWidth < CuiDesignerWideWidth && _draftPreviewInspectorProperties &&
        CurrentCuiPropertyInspection() is not null && !ShowsCuiChildForm;
    private bool HasCuiDesignerSource() => CurrentSourceTab() is { } tab && DeveloperCuiSourceAnalysis.Supports(tab.Path, CurrentEditorText());
    private double WorkbenchExplorerThreshold => ShowsCodeAndVisual ? VisualSplitExplorerWidth :
        ShowsEditorSplit ? SplitExplorerWidth : SingleExplorerWidth;
    private bool ShowsWideWorkbenchExplorer => !_workbenchExplorerHidden && _workbenchWidth >= WorkbenchExplorerThreshold;
    private double CuiDesignerViewportWidth => ShowsCodeAndVisual && _workbenchWidth >= SplitSideBySideWidth
        ? Math.Max(0, _workbenchWidth - (ShowsWideWorkbenchExplorer ? WorkbenchExplorerWidth : 0)) * SplitSecondaryFraction
        : _workbenchWidth;

    private bool TryGetWorkbenchLayoutValue(string path, out object? value)
    {
        // The context tools are not document modes; the normal workspace always starts in Code.
        var code = _workbenchPanel == "code";
        var splitTest = _workbenchPanel == "split";
        var splitVisual = ShowsCodeAndVisual;
        var split = splitTest || splitVisual;
        var test = _workbenchPanel == "test";
        var compactHeader = _workbenchWidth < 760;
        var workspace = code || split || test;
        var splitAcross = split && _workbenchWidth >= SplitSideBySideWidth;
        var splitDown = split && !splitAcross;
        var explorer = ShowsWideWorkbenchExplorer;
        var offset = workspace && explorer ? 1 : 0;
        var columns = offset + (splitAcross ? 2 : 1);
        // At laptop widths the source editor gets the entire available width. The
        // small no-target notice should not displace a second editor-sized pane.
        var editorWidth = Math.Max(0, _workbenchWidth - (offset == 1 ? WorkbenchExplorerWidth : 0)) *
            (splitAcross ? 1 - SplitSecondaryFraction : 1);
        var compactEditorHeader = editorWidth < 460;
        var preview = _workbenchPanel == "preview";
        var details = _toolsOpen || _workbenchFind || _workbenchLineEndings || _workbenchReview || _manualRecoveryCandidates.Count != 0;
        var detailsBesideEditor = details && !split && _workbenchWidth - (explorer ? WorkbenchExplorerWidth : 0) >= 900
            && (!_workbenchReview || !_workspaceActive && editorWidth >= 1180);
        var outputVisible = _workspaceActive || ShowsWorkbenchOutput;
        if (TryGetWorkspaceLayoutValue(path, out value)) return true;
        value = path switch
        {
            "StacksNotice" => _stacksUnavailable
                ? "This project is saved locally. Open a copy on a supported drive to use Stacks." : "",
            "ShowProjectVersions" => _stacksNavigator is not null && !_stacksUnavailable,
            "ProblemCount" => $"Problems ({(CurrentBuildProblems()?.Report.Diagnostics.Count ?? 0) + (CurrentCuiAnalysis()?.Problems.Count ?? 0)})",
            "LayoutProjectLocation" => _project.Root.Location + " · " + _project.Root.EnvironmentId,
            "LayoutMainColumns" => _workspaceActive ? (_workspaceEditing ? "1fr Auto" : "1fr") :
                (offset == 1 ? "232 " : "") + (splitAcross ? "3fr 2fr" : "1fr"),
            "LayoutMainRows" => _workspaceActive ? "1fr" : !splitDown ? "1fr Auto" : splitVisual ? "2fr 3fr Auto" :
                _operationLiveTestView is null ? "1fr Auto Auto" : "3fr 2fr Auto",
            "LayoutHeaderColumns" => compactHeader ? "1fr" : "Auto 1fr",
            "LayoutHeaderRows" => compactHeader ? "Auto Auto" : "Auto",
            "LayoutHeaderModesColumn" => compactHeader ? 0 : 1,
            "LayoutHeaderModesRow" => compactHeader ? 1 : 0,
            "LayoutHeaderModesAlignment" => compactHeader ? "Left" : "Right",
            "LayoutEditorColumn" => offset,
            "LayoutTestColumn" => offset + (splitAcross ? 1 : 0),
            "LayoutTestRow" => splitDown ? 1 : 0,
            "LayoutOutputRow" => splitDown ? 2 : 1,
            "LayoutConsoleSpan" => columns,
            "LayoutSideRowSpan" => 1,
            "LayoutOutputColumn" => 0,
            "LayoutPreviewColumn" => splitVisual && splitAcross ? offset + 1 : 0,
            "LayoutPreviewRow" => splitVisual && splitDown ? 1 : 0,
            "LayoutExplorerVisible" => _workspaceActive || _workbenchPanel == "files" || workspace && explorer,
            "LayoutEditorVisible" => _workspaceActive || code || split,
            "LayoutEditorContextColumns" => compactEditorHeader ? "1fr" : "1fr Auto",
            "LayoutEditorContextRows" => compactEditorHeader ? "Auto Auto" : "Auto",
            "LayoutEditorActionsRow" => compactEditorHeader ? 1 : 0,
            "LayoutEditorActionsColumn" => compactEditorHeader ? 0 : 1,
            "LayoutShowSourceTabsStatus" => _queueHavenSourceDocument is null && _sourceTabs.Count > 1,
            "LayoutShowLegacySourceTabs" => _queueHavenSourceDocument is null,
            "LayoutTestVisible" => _workspaceActive || splitTest || test,
            "LayoutSplitSelected" => splitTest,
            "LayoutCodeVisualSelected" => splitVisual,
            "LayoutTestSelected" => test,
            "LayoutToolsVisible" => _workbenchTools,
            "DraftPreviewShowDetails" => _draftPreviewShowDetails,
            "DraftPreviewShowComponents" => !_workspaceActive && ShowsCuiComponentsRail,
            "DraftPreviewShowTextTools" => _draftPreviewShowTextTools,
            "LayoutPreviewVisible" => _workspaceActive || preview || splitVisual,
            "LayoutMissionVisible" => _workbenchPanel == "mission",
            "LayoutProjectVisible" => _workbenchPanel == "project",
            "LayoutCodeSelected" => code,
            "LayoutFilesSelected" => _workbenchPanel == "files",
            "LayoutPreviewSelected" => _workbenchPanel == "preview",
            "LayoutMissionSelected" => _workbenchPanel == "mission",
            "LayoutProjectSelected" => _workbenchPanel == "project",
            // Search and Create reveal controls in Explorer without replacing its captured tree.
            "LayoutExplorerFiles" => true,
            "LayoutExplorerSearch" => _workbenchExplorer == "search",
            "LayoutSearchFiles" => !_workbenchSearchContents,
            "LayoutSearchContents" => _workbenchSearchContents,
            "LayoutShowFilenameSearchStatus" => !string.IsNullOrWhiteSpace(_fileNavigationQuery),
            "LayoutShowContentsSearchStatus" => !string.IsNullOrWhiteSpace(_searchQuery),
            "LayoutExplorerCreate" => _workbenchExplorer == "create",
            "LayoutOutputVisible" => outputVisible,
            "LayoutCanHideOutput" => outputVisible && !_pending && _manualRunStop is null,
            "LayoutOutputHeight" => WorkbenchOutputHeight,
            // Keep the current-draft action and revision status beside the scene when
            // Problems shares a short viewport. The scene remains independently scrollable.
            "LayoutCuiPreviewMinimumHeight" => outputVisible && _workbenchHeight <= 650 ? 120d : 200d,
            "LayoutOutputSelected" => outputVisible && _workbenchOutput == "output",
            "LayoutProblemsSelected" => outputVisible && _workbenchOutput == "problems",
            "LayoutTerminalSelected" => outputVisible && _workbenchOutput == "terminal",
            "LayoutTestsSelected" => outputVisible && _workbenchOutput == "tests",
            "LayoutAdHocCommands" => !_manual,
            "LayoutSavedCommands" => _manual,
            "LayoutTasksSelected" => outputVisible && _workbenchOutput == "tasks",
            "LayoutProcessVisible" => _workbenchOutput is "output" or "terminal" or "tests",
            "LayoutFindVisible" => _workbenchFind,
            "LayoutLineEndingsVisible" => _workbenchLineEndings,
            "LayoutReviewVisible" => _workbenchReview,
            "LayoutEditorBodyColumns" => detailsBesideEditor ? _workbenchReview ? "1fr 1fr" : "1fr 320" : "1fr",
            "LayoutEditorBodyRows" => details && !detailsBesideEditor ? "1fr 1fr" : "1fr",
            "LayoutEditorDetailsVisible" => details,
            "LayoutEditorDetailsColumn" => detailsBesideEditor ? 1 : 0,
            "LayoutEditorDetailsRow" => detailsBesideEditor ? 0 : 1,
            "LayoutEmptyEditor" => CurrentSourceTab() is null,
            _ => null
        };
        return value is not null;
    }

    private static bool IsWorkbenchLayoutCommand(string command) => command is
        "dev.layout.workspace-edit" or "dev.layout.workspace-done" or "dev.layout.workspace-popped" or
        "dev.layout.workspace-type-fixed" or "dev.layout.workspace-type-adaptive" or "dev.layout.workspace-type-fixedstates" or
        "dev.layout.code" or "dev.layout.split" or "dev.layout.split-visual" or "dev.layout.test" or
        "dev.layout.toggle-explorer" or "dev.layout.toggle-tools" or "dev.layout.files" or "dev.layout.preview" or "dev.layout.preview-from-test" or "dev.layout.mission" or "dev.layout.project" or
        "dev.layout.explorer-files" or "dev.layout.explorer-search" or "dev.layout.explorer-create" or
        "dev.layout.search-filenames" or "dev.layout.search-contents" or
        "dev.preview.details" or "dev.preview.components" or "dev.preview.open-components-full" or "dev.preview.text-tools" or "dev.preview.stack-tools" or "dev.preview.canvas-tools" or "dev.preview.toggle-inspector" or
        "dev.layout.output" or "dev.layout.problems" or "dev.layout.terminal" or "dev.layout.tests" or "dev.layout.tasks" or
        "dev.layout.hide-output" or "dev.layout.find" or "dev.layout.line-endings" or "dev.layout.review";

    private async ValueTask DispatchWorkbenchLayout(string command, CancellationToken token)
    {
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (IsActionAvailable(command) != true) throw new InvalidOperationException("The project view is no longer available.");
                CancelPendingCuiCanvasGesture();
                if (command.StartsWith("dev.layout.", StringComparison.Ordinal) ||
                    command is "dev.preview.components" or "dev.preview.open-components-full" or "dev.preview.toggle-inspector")
                    _layoutRemoval = null;
                if (command.StartsWith("dev.layout.", StringComparison.Ordinal) ||
                    command is "dev.preview.components" or "dev.preview.open-components-full" or "dev.preview.toggle-inspector" or
                    "dev.preview.text-tools" or "dev.preview.stack-tools" or "dev.preview.canvas-tools")
                    _canvasPositionForm = null;
                if (_workspaceActive && command is ("dev.layout.code" or "dev.layout.split" or "dev.layout.split-visual" or
                        "dev.layout.test" or "dev.layout.preview" or "dev.layout.preview-from-test" or
                        "dev.layout.files" or "dev.layout.mission" or "dev.layout.project"))
                    ExitWorkspace(notify: false);
                switch (command)
                {
                    case "dev.layout.workspace-edit": EnterWorkspace(notify: false); break;
                    case "dev.layout.workspace-done": SetWorkspaceEditing(false, notify: false); break;
                    case "dev.layout.workspace-popped": ShowWorkspacePoppedMenu(); break;
                    case "dev.layout.workspace-type-fixed": SetWorkspaceKind(CuiWorkspaceLayoutKind.Fixed, notify: false); break;
                    case "dev.layout.workspace-type-adaptive": SetWorkspaceKind(CuiWorkspaceLayoutKind.Adaptive, notify: false); break;
                    case "dev.layout.workspace-type-fixedstates": SetWorkspaceKind(CuiWorkspaceLayoutKind.FixedStates, notify: false); break;
                    case "dev.layout.code": _workbenchPanel = "code"; _workbenchTools = false; break;
                    case "dev.layout.split": _workbenchPanel = "split"; _workbenchTools = false; break;
                    case "dev.layout.split-visual":
                        if (!HasCuiDesignerSource()) break;
                        _workbenchPanel = "split-visual";
                        _workbenchTools = false;
                        if (!_draftPreviewOpened)
                        {
                            _draftPreviewOpened = true;
                            // P0: the component tree/properties rail is the primary
                            // authoring surface; show it on first opening at every
                            // laptop width instead of hiding it below 940px designer
                            // width. The Components toggle still hides it on request.
                            _draftPreviewShowComponents = true;
                        }
                        break;
                    case "dev.layout.test": _workbenchPanel = "test"; _workbenchTools = false; break;
                    case "dev.layout.toggle-tools": _workbenchTools = !_workbenchTools; break;
                    case "dev.layout.toggle-explorer":
                        if (_workspaceActive && _workspaceControl is not null)
                        {
                            ShowWorkspaceTool("explorer", toggle: true);
                        }
                        else if (_workbenchWidth < WorkbenchExplorerThreshold)
                        {
                            _workbenchPanel = _workbenchPanel == "files" ? "code" : "files";
                            _workbenchExplorerHidden = false;
                        }
                        else if (_workbenchPanel is "code" or "split" or "split-visual" or "test")
                            _workbenchExplorerHidden = !_workbenchExplorerHidden;
                        else { _workbenchPanel = "code"; _workbenchExplorerHidden = false; }
                        break;
                    case "dev.layout.files": _workbenchPanel = "files"; _workbenchTools = false; break;
                    case "dev.layout.preview":
                    case "dev.layout.preview-from-test":
                        _workbenchPanel = "preview"; _workbenchTools = false;
                        if (!_draftPreviewOpened) { _draftPreviewOpened = true; _draftPreviewShowComponents = true; }
                        break;
                    case "dev.layout.mission": _workbenchPanel = "mission"; _workbenchTools = false; break;
                    case "dev.layout.project": _workbenchPanel = "project"; _workbenchTools = false; break;
                    case "dev.layout.explorer-files": _workbenchExplorer = "files"; break;
                    case "dev.layout.explorer-search": _workbenchExplorer = _workbenchExplorer == "search" ? "files" : "search"; break;
                    case "dev.preview.details": _draftPreviewShowDetails = !_draftPreviewShowDetails; break;
                    case "dev.preview.components":
                        if (_workspaceActive) ShowWorkspaceTool("props");
                        else if (!NeedsFullVisualForComponents) _draftPreviewShowComponents = !_draftPreviewShowComponents;
                        break;
                    case "dev.preview.open-components-full":
                        if (!NeedsFullVisualForComponents || !HasCuiDesignerSource()) break;
                        _workbenchPanel = "preview";
                        _workbenchTools = false;
                        _draftPreviewOpened = true;
                        _draftPreviewShowComponents = true;
                        break;
                    case "dev.preview.text-tools": ToggleCuiChildForm(CuiChildFormKind.Text); break;
                    case "dev.preview.stack-tools": ToggleCuiChildForm(CuiChildFormKind.Stack); break;
                    case "dev.preview.canvas-tools": ToggleCuiChildForm(CuiChildFormKind.Canvas); break;
                    case "dev.preview.toggle-inspector":
                        if (ShowsCuiVisualEditor && CuiDesignerViewportWidth < CuiDesignerWideWidth &&
                            CurrentCuiPropertyInspection() is not null)
                            _draftPreviewInspectorProperties = !_draftPreviewInspectorProperties;
                        break;
                    case "dev.layout.search-filenames": _workbenchSearchContents = false; break;
                    case "dev.layout.search-contents": _workbenchSearchContents = true; break;
                    case "dev.layout.explorer-create": _workbenchExplorer = _workbenchExplorer == "create" ? "files" : "create"; break;
                    // A stale Hide click cannot conceal an admitted operation or its still
                    // settling process. This changes no execution or cancellation owner.
                    case "dev.layout.hide-output":
                        if (!_pending && _manualRunStop is null)
                        {
                            _workbenchOutputVisible = false;
                            if (_workspaceActive) ShowWorkspaceTool("output", toggle: true);
                        }
                        break;
                    case "dev.layout.find": _workbenchFind = !_workbenchFind; break;
                    case "dev.layout.line-endings": _workbenchLineEndings = !_workbenchLineEndings; break;
                    case "dev.layout.review": _workbenchReview = !_workbenchReview; break;
                    default:
                        _workbenchOutput = command["dev.layout.".Length..];
                        _workbenchOutputVisible = true;
                        RevealWorkspaceTool("output");
                        break;
                }
            }
            PlaceOperationLiveTarget();
            NotifyOriginal(original);
        });
        // Opening Visual is an explicit request to render the current in-memory
        // draft, regardless of the preference for subsequent automatic refreshes.
        // Preserve a current rendering and never bypass Pause.
        if (command == "dev.layout.workspace-done") await SaveLayoutPreferenceAsync(token);
        if (command is "dev.layout.preview" or "dev.layout.preview-from-test" or "dev.layout.split-visual" or "dev.preview.open-components-full")
        {
            if (ShowsCuiVisualEditor && !ShowsSavedLandingInVisual() && !IsCurrentCuiPreviewMounted() &&
                IsActionAvailable("dev.preview-cui-draft") == true)
                await DispatchCuiPreviewAsync(token);
            if (ShowsCuiVisualEditor && ShowsCuiComponentsRail)
                await PopulateVisibleCuiOutlineAsync(token);
        }
        else if (command == "dev.preview.components" && ShowsCuiComponentsRail)
            await PopulateVisibleCuiOutlineAsync(token);
    }

    private async ValueTask PopulateVisibleCuiOutlineAsync(CancellationToken token)
    {
        if (ShowsCuiVisualEditor && CurrentCuiAnalysis() is null &&
            IsActionAvailable("dev.analyze-cui-draft") == true)
            await DispatchCuiAnalysisAsync(token);
    }

    private async ValueTask DispatchVisualDraftMutationAsync(string command, CancellationToken token, Avalonia.Point? canvasDelta = null, object? parameter = null, Avalonia.Size? canvasGestureSize = null)
    {
        var tabId = CurrentSourceTab()?.Id;
        var revision = CurrentDraftRevision();
        var selectedId = command switch
        {
            "dev.add-cui-text-child" => _cuiNewTextId,
            "dev.add-cui-stack-child" => _cuiNewStackId,
            "dev.add-cui-canvas-child" => _cuiNewCanvasId,
            "dev.remove-cui-text" or "dev.remove-cui-layout-child" => null,
            _ => CurrentCuiPropertyInspection()?.AuthoredId
        };
        await (command switch
        {
            "dev.add-cui-text-child" => DispatchCuiChildAsync(CuiChildFormKind.Text, token),
            "dev.add-cui-stack-child" => DispatchCuiChildAsync(CuiChildFormKind.Stack, token),
            "dev.add-cui-canvas-child" => DispatchCuiChildAsync(CuiChildFormKind.Canvas, token),
            "dev.change-cui-property" => DispatchCuiPropertyChangeAsync(token, canvasDelta),
            "dev.set-cui-canvas-position" => DispatchCuiPropertyChangeAsync(token, setCanvasPosition: true),
            "dev.resize-cui-canvas-child" => DispatchCuiPropertyChangeAsync(token, resizeCanvas: true, canvasGestureSize: canvasGestureSize),
            _ => DispatchCuiTextEditingAsync(command, token, parameter)
        });
        await RefreshVisualAfterDraftChangeAsync(tabId, revision, selectedId, token);
    }

    private async ValueTask RefreshVisualAfterDraftChangeAsync(Guid? tabId, long priorRevision, string? selectedId, CancellationToken token)
    {
        bool SameEditedDraft() => ShowsCuiVisualEditor && tabId is not null &&
            CurrentSourceTab()?.Id == tabId && CurrentDraftRevision() == priorRevision + 1;
        if (!SameEditedDraft()) return;
        await PopulateVisibleCuiOutlineAsync(token);
        if (SameEditedDraft() && selectedId is not null && CurrentCuiAnalysis() is { } outline)
        {
            var matches = Enumerable.Range(0, outline.Outline.Count)
                .Where(index => StringComparer.Ordinal.Equals(outline.Outline[index].AuthoredId, selectedId)).Take(2).ToArray();
            if (matches.Length == 1 && IsActionAvailable("dev.go-to-cui-element") == true)
                await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", Key(outline, "e", matches[0]), token);
        }
        // The saved DeveloperLanding canvas cannot show an unsaved draft. Static
        // drafts can render without affecting the source, Test target or Pause mode.
        if (SameEditedDraft() && !ShowsSavedLandingInVisual() && !IsCurrentCuiPreviewMounted() &&
            IsActionAvailable("dev.preview-cui-draft") == true)
            await DispatchCuiPreviewAsync(token);
    }

    private void RevealWorkbenchCommand(string command, CancellationToken token)
    {
        // Reveal the actual destination of explicit work. This creates no ready state, execution
        // receipt, selected model or source authority; the existing command still admits itself.
        if (command is not ("dev.preview-edit" or "dev.analyze-cui-draft" or "dev.preview-cui-draft" or
            "dev.run-command" or "dev.run-tests" or "dev.run-selected-target" or "dev.run-stage" or
            "dev.git-status" or "dev.git-diff" or "dev.git-branches" or "dev.open-source" or
            "dev.open-file-navigation-result" or "dev.open-search-result" or "dev.open-build-problem")) return;
        if (IsActionAvailable(command) != true) return;
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (command is "dev.open-source" or "dev.open-build-problem" or
                    "dev.open-file-navigation-result" or "dev.open-search-result" or "dev.preview-edit")
                    RevealWorkspaceTool("code");
                if (command == "dev.preview-edit")
                {
                    if (!ShowsEditorSplit) _workbenchPanel = "code";
                    _workbenchReview = true;
                }
                else if (command == "dev.preview-cui-draft")
                { if (!ShowsCuiVisualEditor) _workbenchPanel = "preview"; }
                else if (command is "dev.open-source" or "dev.open-build-problem" or "dev.open-file-navigation-result" or "dev.open-search-result")
                { if (!ShowsEditorSplit) _workbenchPanel = "code"; }
                else if (command != "dev.analyze-cui-draft" || !ShowsCuiVisualEditor)
                {
                    _workbenchOutputVisible = true;
                    RevealWorkspaceTool("output");
                    _workbenchOutput = command switch
                    { "dev.analyze-cui-draft" => "problems", "dev.run-tests" => "tests", "dev.run-command" => "terminal", _ => "output" };
                }
            }
            NotifyOriginal(original);
        });
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        long generation;
        lock (_gate)
        {
            _workbenchWidth = e.NewSize.Width; _workbenchHeight = e.NewSize.Height;
            if (!_active || _work.IsRetiring) return; generation = _generation;
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            if (original.IsPublicationCurrent) NotifyOriginal(original);
        });
    }
}
