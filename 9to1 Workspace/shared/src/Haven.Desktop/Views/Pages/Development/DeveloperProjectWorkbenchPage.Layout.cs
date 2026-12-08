using Avalonia.Controls;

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
    private bool _workbenchOutputVisible, _workbenchFind, _workbenchLineEndings, _workbenchReview;
    private const double SplitSideBySideWidth = 1050, SplitExplorerWidth = 1200, SingleExplorerWidth = 800;
    private double _workbenchWidth = 1440, _workbenchHeight = 900;

    private bool TryGetWorkbenchLayoutValue(string path, out object? value)
    {
        // The context tools are not document modes; the normal workspace always starts in Code.
        var code = _workbenchPanel == "code";
        var split = _workbenchPanel == "split";
        var test = _workbenchPanel == "test";
        var workspace = code || split || test;
        var splitAcross = split && _workbenchWidth >= SplitSideBySideWidth;
        var splitDown = split && !splitAcross;
        var explorer = !_workbenchExplorerHidden && _workbenchWidth >= (split ? SplitExplorerWidth : SingleExplorerWidth);
        var offset = workspace && explorer ? 1 : 0;
        var columns = offset + (splitAcross ? 2 : 1);
        // At laptop widths the source editor gets the entire available width. The
        // small no-target notice should not displace a second editor-sized pane.
        var editorWidth = Math.Max(0, _workbenchWidth - (offset == 1 ? 232 : 0)) * (splitAcross ? 0.6 : 1);
        var compactEditorHeader = editorWidth < 560;
        var preview = _workbenchPanel == "preview";
        var details = _workbenchFind || _workbenchLineEndings || _workbenchReview || _manualRecoveryCandidates.Count != 0;
        var detailsBesideEditor = details && !split && _workbenchWidth - (explorer ? 232 : 0) >= 900;
        var outputVisible = _workbenchOutputVisible || _manualRunStop is not null;
        value = path switch
        {
            "LayoutProjectLocation" => _project.Root.Location + " · " + _project.Root.EnvironmentId,
            "LayoutMainColumns" => (offset == 1 ? "232 " : "") + (splitAcross ? "3fr 2fr" : "1fr"),
            "LayoutMainRows" => splitDown ? _operationLiveTestView is null ? "1fr Auto Auto" : "3fr 2fr Auto" : "1fr Auto",
            "LayoutEditorColumn" => offset,
            "LayoutTestColumn" => offset + (splitAcross ? 1 : 0),
            "LayoutTestRow" => splitDown ? 1 : 0,
            "LayoutOutputRow" => splitDown ? 2 : 1,
            "LayoutConsoleSpan" => columns,
            "LayoutSideRowSpan" => 1,
            "LayoutOutputColumn" => 0,
            "LayoutPreviewColumn" => 0,
            "LayoutExplorerVisible" => _workbenchPanel == "files" || workspace && explorer,
            "LayoutEditorVisible" => code || split,
            "LayoutEditorContextColumns" => compactEditorHeader ? "1fr" : "1fr Auto",
            "LayoutEditorContextRows" => compactEditorHeader ? "Auto Auto" : "Auto",
            "LayoutEditorActionsRow" => compactEditorHeader ? 1 : 0,
            "LayoutEditorActionsColumn" => compactEditorHeader ? 0 : 1,
            "LayoutShowSourceTabsStatus" => _queueHavenSourceDocument is null && _sourceTabs.Count > 1,
            "LayoutShowLegacySourceTabs" => _queueHavenSourceDocument is null,
            "LayoutTestVisible" => split || test,
            "LayoutSplitSelected" => split,
            "LayoutTestSelected" => test,
            "LayoutToolsVisible" => _workbenchTools,
            "DraftPreviewShowDetails" => _draftPreviewShowDetails,
            "DraftPreviewShowComponents" => _draftPreviewShowComponents,
            "DraftPreviewShowTextTools" => _draftPreviewShowTextTools,
            "LayoutPreviewVisible" => preview,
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
            "LayoutOutputHeight" => _workbenchHeight <= 650 ? 150d : 210d,
            // Keep the current-draft action and revision status beside the scene when
            // Problems shares a short viewport. The scene remains independently scrollable.
            "LayoutCuiPreviewMinimumHeight" => outputVisible && _workbenchHeight <= 650 ? 120d : 200d,
            "LayoutOutputSelected" => outputVisible && _workbenchOutput == "output",
            "LayoutProblemsSelected" => outputVisible && _workbenchOutput == "problems",
            "LayoutTerminalSelected" => outputVisible && _workbenchOutput == "terminal",
            "LayoutTestsSelected" => outputVisible && _workbenchOutput == "tests",
            "LayoutTasksSelected" => outputVisible && _workbenchOutput == "tasks",
            "LayoutProcessVisible" => _workbenchOutput is "output" or "terminal" or "tests",
            "LayoutFindVisible" => _workbenchFind,
            "LayoutLineEndingsVisible" => _workbenchLineEndings,
            "LayoutReviewVisible" => _workbenchReview,
            "LayoutEditorBodyColumns" => detailsBesideEditor ? "1fr 320" : "1fr",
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
        "dev.layout.code" or "dev.layout.split" or "dev.layout.test" or
        "dev.layout.toggle-explorer" or "dev.layout.toggle-tools" or "dev.layout.files" or "dev.layout.preview" or "dev.layout.preview-from-test" or "dev.layout.mission" or "dev.layout.project" or
        "dev.layout.explorer-files" or "dev.layout.explorer-search" or "dev.layout.explorer-create" or
        "dev.layout.search-filenames" or "dev.layout.search-contents" or
        "dev.preview.details" or "dev.preview.components" or "dev.preview.text-tools" or "dev.preview.toggle-inspector" or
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
                switch (command)
                {
                    case "dev.layout.code": _workbenchPanel = "code"; _workbenchTools = false; break;
                    case "dev.layout.split": _workbenchPanel = "split"; _workbenchTools = false; break;
                    case "dev.layout.test": _workbenchPanel = "test"; _workbenchTools = false; break;
                    case "dev.layout.toggle-tools": _workbenchTools = !_workbenchTools; break;
                    case "dev.layout.toggle-explorer":
                        if (_workbenchWidth < (_workbenchPanel == "split" ? SplitExplorerWidth : SingleExplorerWidth))
                        {
                            _workbenchPanel = _workbenchPanel == "files" ? "code" : "files";
                            _workbenchExplorerHidden = false;
                        }
                        else if (_workbenchPanel is "code" or "split" or "test")
                            _workbenchExplorerHidden = !_workbenchExplorerHidden;
                        else { _workbenchPanel = "code"; _workbenchExplorerHidden = false; }
                        break;
                    case "dev.layout.files": _workbenchPanel = "files"; _workbenchTools = false; break;
                    case "dev.layout.preview":
                    case "dev.layout.preview-from-test":
                        _workbenchPanel = "preview"; _workbenchTools = false;
                        if (!_draftPreviewOpened) { _draftPreviewOpened = true; _draftPreviewShowComponents = _workbenchWidth >= CuiDesignerWideWidth; }
                        break;
                    case "dev.layout.mission": _workbenchPanel = "mission"; _workbenchTools = false; break;
                    case "dev.layout.project": _workbenchPanel = "project"; _workbenchTools = false; break;
                    case "dev.layout.explorer-files": _workbenchExplorer = "files"; break;
                    case "dev.layout.explorer-search": _workbenchExplorer = _workbenchExplorer == "search" ? "files" : "search"; break;
                    case "dev.preview.details": _draftPreviewShowDetails = !_draftPreviewShowDetails; break;
                    case "dev.preview.components": _draftPreviewShowComponents = !_draftPreviewShowComponents; break;
                    case "dev.preview.text-tools": _draftPreviewShowTextTools = !_draftPreviewShowTextTools; break;
                    case "dev.preview.toggle-inspector":
                        if (_workbenchPanel == "preview" && _workbenchWidth < CuiDesignerWideWidth &&
                            CurrentCuiPropertyInspection() is not null)
                            _draftPreviewInspectorProperties = !_draftPreviewInspectorProperties;
                        break;
                    case "dev.layout.search-filenames": _workbenchSearchContents = false; break;
                    case "dev.layout.search-contents": _workbenchSearchContents = true; break;
                    case "dev.layout.explorer-create": _workbenchExplorer = _workbenchExplorer == "create" ? "files" : "create"; break;
                    // A stale Hide click cannot conceal an admitted operation or its still
                    // settling process. This changes no execution or cancellation owner.
                    case "dev.layout.hide-output":
                        if (!_pending && _manualRunStop is null) _workbenchOutputVisible = false;
                        break;
                    case "dev.layout.find": _workbenchFind = !_workbenchFind; break;
                    case "dev.layout.line-endings": _workbenchLineEndings = !_workbenchLineEndings; break;
                    case "dev.layout.review": _workbenchReview = !_workbenchReview; break;
                    default: _workbenchOutput = command["dev.layout.".Length..]; _workbenchOutputVisible = true; break;
                }
            }
            PlaceOperationLiveTarget();
            NotifyOriginal(original);
        });
        // Opening Visual is an explicit request to render the current in-memory
        // draft, regardless of the preference for subsequent automatic refreshes.
        // Preserve a current rendering and never bypass Pause.
        if (command is "dev.layout.preview" or "dev.layout.preview-from-test")
        {
            if (_workbenchPanel == "preview" && !ShowsSavedLandingInVisual() && !IsCurrentCuiPreviewMounted() &&
                IsActionAvailable("dev.preview-cui-draft") == true)
                await DispatchCuiPreviewAsync(token);
            if (_workbenchPanel == "preview" && _draftPreviewShowComponents)
                await PopulateVisibleCuiOutlineAsync(token);
        }
        else if (command == "dev.preview.components" && _draftPreviewShowComponents)
            await PopulateVisibleCuiOutlineAsync(token);
    }

    private async ValueTask PopulateVisibleCuiOutlineAsync(CancellationToken token)
    {
        if (_workbenchPanel == "preview" && CurrentCuiAnalysis() is null &&
            IsActionAvailable("dev.analyze-cui-draft") == true)
            await DispatchCuiAnalysisAsync(token);
    }

    private async ValueTask DispatchVisualDraftMutationAsync(string command, CancellationToken token, Avalonia.Point? canvasDelta = null)
    {
        var tabId = CurrentSourceTab()?.Id;
        var revision = CurrentDraftRevision();
        var selectedId = command switch
        {
            "dev.add-cui-text-child" => _cuiNewTextId,
            "dev.remove-cui-text" => null,
            _ => CurrentCuiPropertyInspection()?.AuthoredId
        };
        await (command switch
        {
            "dev.add-cui-text-child" => DispatchCuiTextChildAsync(token),
            "dev.change-cui-property" => DispatchCuiPropertyChangeAsync(token, canvasDelta),
            _ => DispatchCuiTextEditingAsync(command, token)
        });
        await RefreshVisualAfterDraftChangeAsync(tabId, revision, selectedId, token);
    }

    private async ValueTask RefreshVisualAfterDraftChangeAsync(Guid? tabId, long priorRevision, string? selectedId, CancellationToken token)
    {
        bool SameEditedDraft() => _workbenchPanel == "preview" && tabId is not null &&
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
            "dev.open-file-navigation-result" or "dev.open-search-result")) return;
        if (IsActionAvailable(command) != true) return;
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (command == "dev.preview-edit")
                {
                    if (_workbenchPanel != "split") _workbenchPanel = "code";
                    _workbenchReview = true;
                }
                else if (command == "dev.preview-cui-draft") { _workbenchPanel = "preview"; }
                else if (command is "dev.open-source" or "dev.open-file-navigation-result" or "dev.open-search-result")
                { if (_workbenchPanel != "split") _workbenchPanel = "code"; }
                else if (command != "dev.analyze-cui-draft" || _workbenchPanel != "preview")
                {
                    _workbenchOutputVisible = true;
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
