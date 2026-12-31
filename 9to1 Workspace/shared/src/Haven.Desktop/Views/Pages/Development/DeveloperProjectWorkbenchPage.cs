using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Existing-project Dev editor and commands over the SAME canonical Task/Run. A maintained
/// Files resolver supplies actual document identity; paths are never turned into new file IDs.
/// Retirement joins acquired business originals with their configured token unchanged. It
/// withdraws this view only, never the global Dev service or canonical work. The shell owns
/// constructor acquisition and the real frame/readiness producer for this exact host.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage : UserControl, IActivatablePage,
    ICuiWritableBindingContext, ICuiRepeatItemBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard, IAsyncDisposable, IBuildAnnotationSourceLink
{
    private readonly DeveloperTaskWorkspaceService _development;
    private readonly DeveloperSourceReviewSession? _review;
    private readonly TaskExecutionCoordinator _canonical;
    private readonly Func<DeveloperResolvedProject, string, CancellationToken, Task<DeveloperOperationResult<DeveloperCodeDocument>>> _resolveDocument;
    private readonly Action _demandOriginalDocumentSourceJoin;
    private readonly Guid _taskId, _runId, _contextId;
    private readonly CancellationToken _businessToken;
    private readonly ICuiSceneReadiness _readiness;
    private readonly CuiControlRegistry _controls;
    private readonly CuiSceneHost _host;
    private GamesCodeEditor? _presentationCodeEditor, _splitPresentation;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly object _gate = new();
    // Manual (no-AI) open: admits a resolved saved project by its real stored identity without a
    // Task/Run/context. Every source read/write and process uses its separate genuine Home
    // admission; saved metadata and declaration edits never substitute for those permissions.
    private readonly bool _manual;
    private readonly DeveloperManualSourceReadOwner? _manualReader;
    private readonly DeveloperManualSourceEditOwner? _manualEditor;
    private readonly DeveloperManualProjectProcessOwner? _manualProcessOwner;
    private readonly FileDeveloperWorkspaceStore? _editorSessionStore;
    private readonly FilesDeveloperOriginalCurrentProjectExecutionBridge? _editorSessionExecution;
    private bool _cleanSessionLoaded, _cleanSessionBlocked;
    private long _cleanSessionGeneration;
    private string _manualDraftText = "";
    private string _manualDraftBaseline = "";
    private string _manualBeforeText = "", _manualAfterText = "", _manualBeforeSha256 = "", _manualAfterSha256 = "";
    private long _manualDraftRevision;
    private long _manualReviewRevision = -1;
    private bool _manualReviewed;
    // View IDs select existing owned documents; they never mint Files resource identity or grants.
    private sealed class SourceTab(Guid id, string path, DeveloperEditorSnapshot? editor, ManualTabState? manual)
    {
        public Guid Id { get; } = id;
        public string Path { get; } = path;
        public DeveloperEditorSnapshot? Editor = editor;
        public ManualTabState? Manual = manual;
        public DeveloperSourceChangePass? Pass;
        public bool IsPinned;
        // A restored ordinary unpinned tab is distinct from a replaceable preview.
        public bool IsPreview = true;
        public string GroupId = "default";
        public DeveloperDraftHistory? DraftHistory;
        public string? DraftHistoryBasis;
        public SavedSourceConflict? SavedConflict;
        public DeveloperCuiSourceObservation? CuiAnalysis;
        public string? CuiAnalysisText;
        public long CuiAnalysisRevision;
        public int CuiProblemOffset;
    }
    private sealed record ManualTabState(string Draft, string Baseline, string Before, string After,
        string BeforeSha256, string AfterSha256, long DraftRevision, long ReviewRevision, bool Reviewed);
    private sealed record SourceTabItem(string SelectionKey, string Label, string AccessibleName,
        string CloseAccessibleName, bool CanSelect, bool CanClose) : ICuiBindingContext
    {
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                nameof(SelectionKey) => SelectionKey,
                nameof(Label) => Label,
                nameof(AccessibleName) => AccessibleName,
                nameof(CloseAccessibleName) => CloseAccessibleName,
                nameof(CanSelect) => CanSelect,
                nameof(CanClose) => CanClose,
                _ => null
            };
            return value is not null;
        }
    }
    private readonly List<SourceTab> _sourceTabs = [];
    private Guid? _selectedSourceTab;
    private const int ProjectExplorerPageSize = 100;
    private IReadOnlyList<DeveloperProjectTreeEntry>? _projectEntries;
    private IReadOnlyList<DeveloperProjectTreeEntry> _projectDirectoryEntries = [];
    private readonly HashSet<string> _collapsedProjectFolders = new(StringComparer.Ordinal);
    private string? _projectGeneratedCacheRoot;
    private bool _projectGeneratedCacheRevealed;
    private int _projectEntryPage;
    private sealed record ProjectEntryItem(string SelectionKey, string Name, string AccessibleName, bool CanOpen, string Indent);
    [ThreadStatic] private static List<DeveloperProjectWorkbenchPage>? _sourceCallbacks;
    private DeveloperResolvedProject _project;
    private DeveloperEditorSnapshot? _editor;
    private DeveloperSourceChangePass? _pass;
    private bool _active, _pending;
    private long _generation;
    private string _sourcePath = "", _searchQuery = "", _command = "", _testCommand = "";
    private string _sourceLocation = "1";
    private CuiTextSelection? _editorTextSelection;
    private long _editorNavigationRequest;
    private string _stageTaskId = "", _stageId = "", _branchName = "";
    private string _files = "", _searchResults = "", _status = "", _processStatus = "", _processOutput = "";
    private bool _searchUseRegex, _searchMatchCase = true;
    private long _searchGeneration;
    private DeveloperProjectSearchResult? _structuredSearch;
    private readonly Dictionary<string, DeveloperProjectSearchMatch> _searchMatches = [];
    private sealed record SearchResultItem(string SelectionKey, string Label, string AccessibleName, bool CanOpen);
    private sealed record SearchSelection(DeveloperProjectSearchResult Observation, DeveloperProjectSearchMatch Match, long Generation);
    private string _saveReviewedStatus = "";
    internal IReadOnlyList<DeveloperManualSaveOutcome> OriginalManualSaveBatch { get; private set; } = [];
    private readonly List<IReadOnlyList<DeveloperManualSaveOutcome>> _originalManualSaveBatches = [];
    private Task? _hostClose, _reviewClose, _readinessChildClose, _detachOriginalDispatcher;
    private IDesktopOriginalRetirementParticipant? _readinessChild;
    private IDesktopOriginalRetirementJoinGuard? _readinessChildGuard;
    private ICuiSceneReadiness? _unresolvedReadinessChild;

    public DeveloperProjectWorkbenchPage(DeveloperTaskWorkspaceService development, TaskExecutionCoordinator canonical,
        DeveloperResolvedProject actualProject, Guid actualTaskId, Guid actualExecutionId, Guid actualContextId,
        ICuiSceneReadiness readiness,
        Func<DeveloperResolvedProject, string, CancellationToken, Task<DeveloperOperationResult<DeveloperCodeDocument>>> resolveOriginalDocument,
        Action demandOriginalDocumentSourceExternalJoin,
        CancellationToken explicitBusinessCancellationToken = default)
        : this(development, canonical, actualProject, actualTaskId, actualExecutionId, actualContextId, readiness,
            resolveOriginalDocument, demandOriginalDocumentSourceExternalJoin, explicitBusinessCancellationToken, null) { }

    internal DeveloperProjectWorkbenchPage(DeveloperTaskWorkspaceService development, TaskExecutionCoordinator canonical,
        DeveloperResolvedProject actualProject, Guid actualTaskId, Guid actualExecutionId, Guid actualContextId,
        ICuiSceneReadiness readiness,
        Func<DeveloperResolvedProject, string, CancellationToken, Task<DeveloperOperationResult<DeveloperCodeDocument>>> resolveOriginalDocument,
        Action demandOriginalDocumentSourceExternalJoin, CancellationToken explicitBusinessCancellationToken,
        Action<DeveloperProjectWorkbenchPage>? retainOriginalAcquisition,
        DeveloperManualSourceReadOwner? sourceExplorerReader = null,
        FileDeveloperWorkspaceStore? editorSessionStore = null,
        FilesDeveloperOriginalCurrentProjectExecutionBridge? editorSessionExecution = null,
        DeveloperTaskDraftRecoveryOwner? taskRecoveryOwner = null,
        IDeveloperModelGateway? autonomousModelGateway = null,
        string? autonomousMissionStoreDirectory = null)
        : this(development, canonical, actualProject, actualTaskId, actualExecutionId, actualContextId, readiness,
            resolveOriginalDocument, demandOriginalDocumentSourceExternalJoin, explicitBusinessCancellationToken,
            retainOriginalAcquisition, null, sourceExplorerReader, editorSessionStore, editorSessionExecution, taskRecoveryOwner, autonomousModelGateway, autonomousMissionStoreDirectory) { }

    internal DeveloperProjectWorkbenchPage(DeveloperTaskWorkspaceService development, TaskExecutionCoordinator canonical,
        DeveloperResolvedProject actualProject, Guid actualTaskId, Guid actualExecutionId, Guid actualContextId,
        ICuiSceneReadiness? readiness,
        Func<DeveloperResolvedProject, string, CancellationToken, Task<DeveloperOperationResult<DeveloperCodeDocument>>> resolveOriginalDocument,
        Action demandOriginalDocumentSourceExternalJoin, CancellationToken explicitBusinessCancellationToken,
        Action<DeveloperProjectWorkbenchPage>? retainOriginalAcquisition,
        Func<DeveloperProjectWorkbenchPage, ICuiSceneReadiness>? createOriginalReadinessChild,
        DeveloperManualSourceReadOwner? sourceExplorerReader = null,
        FileDeveloperWorkspaceStore? editorSessionStore = null,
        FilesDeveloperOriginalCurrentProjectExecutionBridge? editorSessionExecution = null,
        DeveloperTaskDraftRecoveryOwner? taskRecoveryOwner = null,
        IDeveloperModelGateway? autonomousModelGateway = null,
        string? autonomousMissionStoreDirectory = null)
    {
        _development = development ?? throw new ArgumentNullException(nameof(development));
        _canonical = canonical ?? throw new ArgumentNullException(nameof(canonical));
        _project = actualProject ?? throw new ArgumentNullException(nameof(actualProject));
        _manualReader = sourceExplorerReader; // Optional genuine user-navigation reader; no new source authority.
        _editorSessionStore = editorSessionStore;
        _editorSessionExecution = editorSessionExecution;
        _taskRecoveryOwner = taskRecoveryOwner;
        _injectedAutonomousGateway = autonomousModelGateway;
        _autonomousMissionStoreDirectory = autonomousMissionStoreDirectory;
        if (actualTaskId == Guid.Empty || actualExecutionId == Guid.Empty || actualContextId == Guid.Empty)
            throw new ArgumentException("The existing canonical Task/Run/context must be supplied together.");
        _taskId = actualTaskId; _runId = actualExecutionId; _contextId = actualContextId;
        if (readiness is null && createOriginalReadinessChild is null) throw new ArgumentNullException(nameof(readiness));
        _readiness = readiness!; // Genuine child is acquired after exact Page/Host custody below.
        _resolveDocument = resolveOriginalDocument ?? throw new ArgumentNullException(nameof(resolveOriginalDocument));
        _demandOriginalDocumentSourceJoin = demandOriginalDocumentSourceExternalJoin ?? throw new ArgumentNullException(nameof(demandOriginalDocumentSourceExternalJoin));
        _businessToken = explicitBusinessCancellationToken;
        _review = new(development); Document = DeveloperWorkbenchCuiDocument.Load();
        // Each host gets its own registry with the canonical built-in ReadOnlyText contract.
        // The normal compiler admits the same typed properties without an app-specific factory.
        _controls = DeveloperBuildCuiControls.Create();
        _controls.RegisterObjectRenderer("DeveloperCuiDraftPreview", _ => CreateCuiPreviewSlot());
        RegisterOperationLiveTestTarget();
        RegisterCodePresentation();
        _host = new(_controls);
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        // Host custody precedes actual property/content publication callbacks. If a later
        // constructor setter fails, the host still owns this SAME partial acquisition.
        if (retainOriginalAcquisition is not null)
            InvokeOriginalSource(() => { retainOriginalAcquisition(this); return true; });
        if (createOriginalReadinessChild is not null)
        {
            // SAME partial Page is already retained. Capture a returned product before any
            // typed validation/publication: failed acquisition remains an explicit obligation.
            var actual = InvokeOriginalSource(() => { _work.DemandAdmission(); return createOriginalReadinessChild(this); });
            _unresolvedReadinessChild = actual;
            _readiness = actual ?? throw new InvalidOperationException("The genuine readiness child was not returned.");
            _readinessChild = actual as IDesktopOriginalRetirementParticipant;
            _readinessChildGuard = actual as IDesktopOriginalRetirementJoinGuard;
            if (_readinessChild is null || _readinessChildGuard is null)
                throw new InvalidOperationException("The original readiness child must supply its genuine typed retirement and pure join guard.");
            _unresolvedReadinessChild = null;
        }
        InvokeOriginalSource(() =>
        {
            _work.DemandAdmission();
            AutomationProperties.SetAutomationId(this, "DeveloperProjectWorkbench");
            _work.DemandAdmission();
            AutomationProperties.SetName(this, "Development project source and commands");
            _work.DemandAdmission();
            Content = _host;
            _work.DemandAdmission();
            GotFocus += (_, args) =>
            {
                if (args.Source is TextBox source && AutomationProperties.GetAutomationId(source) is "dev-code-editor" or "dev-code-split")
                    _focusedSource = source;
            };
            AddHandler(KeyDownEvent, OnWorkbenchKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyUpEvent, OnWorkbenchKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            LostFocus += (_, _) => _saveKeyHeld = false;
            _work.DemandAdmission();
            return true;
        });
    }

    /// <summary>Manual (no-AI) workbench admission. It opens a resolved saved project by its real
    /// stored identity with no Task/Run/context/model and no generation. Reads, source writes and
    /// declared console Run each require their genuine separately composed Home/Files owners.
    /// The same compiled-CUI workbench document and host are used.</summary>
    internal DeveloperProjectWorkbenchPage(DeveloperTaskWorkspaceService development, TaskExecutionCoordinator canonical,
        DeveloperResolvedProject actualProject, ICuiSceneReadiness? readiness,
        Func<DeveloperResolvedProject, string, CancellationToken, Task<DeveloperOperationResult<DeveloperCodeDocument>>> resolveOriginalDocument,
        Action demandOriginalDocumentSourceExternalJoin, CancellationToken explicitBusinessCancellationToken,
        Action<DeveloperProjectWorkbenchPage>? retainOriginalAcquisition,
        Func<DeveloperProjectWorkbenchPage, ICuiSceneReadiness>? createOriginalReadinessChild,
        DeveloperManualSourceReadOwner manualReader,
        DeveloperManualSourceEditOwner? manualEditor = null,
        FileDeveloperWorkspaceStore? editorSessionStore = null,
        FilesDeveloperOriginalCurrentProjectExecutionBridge? editorSessionExecution = null,
        IProviderSecretStore? originalRecoveryKeys = null,
        IAppPaths? originalRecoveryPaths = null,
        DeveloperManualProjectProcessOwner? manualProcessOwner = null,
        IDeveloperModelGateway? autonomousModelGateway = null,
        string? autonomousMissionStoreDirectory = null)
    {
        _development = development ?? throw new ArgumentNullException(nameof(development));
        _canonical = canonical ?? throw new ArgumentNullException(nameof(canonical));
        _project = actualProject ?? throw new ArgumentNullException(nameof(actualProject));
        // No Task/Run/context is fabricated. Saved identity selects a project; each read,
        // write and console Run still requires its genuine independent Home admission.
        _taskId = Guid.Empty; _runId = Guid.Empty; _contextId = Guid.Empty;
        if (readiness is null && createOriginalReadinessChild is null) throw new ArgumentNullException(nameof(readiness));
        _readiness = readiness!;
        _resolveDocument = resolveOriginalDocument ?? throw new ArgumentNullException(nameof(resolveOriginalDocument));
        _demandOriginalDocumentSourceJoin = demandOriginalDocumentSourceExternalJoin ?? throw new ArgumentNullException(nameof(demandOriginalDocumentSourceExternalJoin));
        _businessToken = explicitBusinessCancellationToken;
        _manual = true;
        _manualReader = manualReader ?? throw new ArgumentNullException(nameof(manualReader));
        _manualProcessOwner = manualProcessOwner;
        _manualEditor = manualEditor; // Optional: without it manual preview/apply fail closed (genuine owners unconfigured).
        _manualRecoveryKeys = originalRecoveryKeys;
        _manualRecoveryPaths = originalRecoveryPaths;
        _editorSessionStore = editorSessionStore;
        _editorSessionExecution = editorSessionExecution;
        _injectedAutonomousGateway = autonomousModelGateway;
        _autonomousMissionStoreDirectory = autonomousMissionStoreDirectory;
        _review = null; // No AI Task-backed review session; manual edits route through the genuine edit admission + kernel.
        Document = DeveloperWorkbenchCuiDocument.Load();
        _controls = DeveloperBuildCuiControls.Create();
        _controls.RegisterObjectRenderer("DeveloperCuiDraftPreview", _ => CreateCuiPreviewSlot());
        RegisterOperationLiveTestTarget();
        RegisterCodePresentation();
        _host = new(_controls);
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        if (retainOriginalAcquisition is not null)
            InvokeOriginalSource(() => { retainOriginalAcquisition(this); return true; });
        if (createOriginalReadinessChild is not null)
        {
            var actual = InvokeOriginalSource(() => { _work.DemandAdmission(); return createOriginalReadinessChild(this); });
            _unresolvedReadinessChild = actual;
            _readiness = actual ?? throw new InvalidOperationException("The genuine readiness child was not returned.");
            _readinessChild = actual as IDesktopOriginalRetirementParticipant;
            _readinessChildGuard = actual as IDesktopOriginalRetirementJoinGuard;
            if (_readinessChild is null || _readinessChildGuard is null)
                throw new InvalidOperationException("The original readiness child must supply its genuine typed retirement and pure join guard.");
            _unresolvedReadinessChild = null;
        }
        InvokeOriginalSource(() =>
        {
            _work.DemandAdmission();
            AutomationProperties.SetAutomationId(this, "DeveloperProjectWorkbench");
            _work.DemandAdmission();
            AutomationProperties.SetName(this, "Development project source and commands");
            _work.DemandAdmission();
            Content = _host;
            _work.DemandAdmission();
            GotFocus += (_, args) =>
            {
                if (args.Source is TextBox source && AutomationProperties.GetAutomationId(source) is "dev-code-editor" or "dev-code-split")
                    _focusedSource = source;
            };
            AddHandler(KeyDownEvent, OnWorkbenchKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyUpEvent, OnWorkbenchKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            LostFocus += (_, _) => _saveKeyHeld = false;
            _work.DemandAdmission();
            return true;
        });
    }

    public CuiDocument Document { get; }
    internal CuiSceneHost OriginalHost => _host;
    internal long OriginalReadinessGeneration { get { lock (_gate) return _generation; } }
    internal (Guid TaskId, Guid ExecutionId, Guid ContextId) OriginalReadinessContext => (_taskId, _runId, _contextId);
    internal bool IsOriginalReadinessPresentationCurrent(CuiSceneHost exactHost, long originalGeneration) =>
        ReferenceEquals(exactHost, _host) && IsCurrent(originalGeneration);
    /// <summary>True while the workbench holds unsaved authored work or an in-flight Dev command,
    /// so a tab owner can veto retirement instead of silently discarding it. A manual (no-AI)
    /// draft vetoes close until applied, reverted, or its exact latest complete protected
    /// recovery is acknowledged. An older acknowledged snapshot never clears a newer draft.</summary>
    internal bool HasUnsavedWork { get { lock (_gate) return _pending || HasLargeSectionDraft || IsAutonomousMissionActive || HasUnadoptedRecoveryMerge() ||
        (_sourceTabs.Any(IsTabDirty) || _editor is { IsDirty: true } ||
            (_manual && !StringComparer.Ordinal.Equals(_manualDraftText, _manualDraftBaseline))) &&
        !HasExactProtectedManualRecovery() && !HasExactProtectedTaskRecovery(); } }
    public new event PropertyChangedEventHandler? PropertyChanged;
    public DeveloperActionObservation? OriginalDeveloperObservation { get; private set; }
    public DeveloperSourceChangePass? OriginalSourcePass { get; private set; }
    // The Files resolver consumes this exact generation observer only to refuse stale
    // identity publication; it never grants content/resource/native readiness authority.
    internal Func<bool> CaptureOriginalDocumentObservationCurrentness()
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring) throw new ObjectDisposedException(nameof(DeveloperProjectWorkbenchPage));
            generation = _generation;
        }
        return () => IsCurrent(generation);
    }
    private bool IsCurrent(long generation)
    { lock (_gate) return !_work.IsRetiring && _active && _generation == generation; }

    private CuiThemePreferenceContext? _interfaceTheme;

    /// <summary>Borrows the actual Home observation before this native page activates.
    /// The scene owns its subscription; this page never owns Home preferences.</summary>
    internal void BindInterfaceTheme(CuiThemePreferenceContext? theme)
    {
        if (theme is null) return;
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_active) throw new InvalidOperationException("Bind the Home theme before page activation.");
            if (_interfaceTheme is not null && !ReferenceEquals(_interfaceTheme, theme))
                throw new InvalidOperationException("The page already borrows a different Home theme observation.");
            _interfaceTheme = theme;
        }
    }

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (_gate) { _work.DemandAdmission(); _active = true; generation = ++_generation; }
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
            var project = await ResolveProjectAsync(original, scope.Token).ConfigureAwait(false);
            await PublishAsync(original, () =>
            {
                _project = project;
                HydratePersistedAutonomousMissionLocked(project.Root.Location);
                _status = "Existing project opened. Source reads use its current Home permissions.";
            }).ConfigureAwait(false);
            if (_manual)
            {
                // Haven source tabs own separate open views. Do not load or overwrite the
                // older whole-project nested-tab snapshot from any of these views.
                if (_queueHavenSourceDocument is null)
                {
                    await RestoreCleanSessionAsync(original, project, scope.Token).ConfigureAwait(false);
                    await RestoreManualRecoveryAsync(original, project, scope.Token).ConfigureAwait(false);
                }
            }
            else
            {
                await RestoreTaskRecoveryAsync(original, project, scope.Token).ConfigureAwait(false);
                if (!_taskRecoveryHasSavedSnapshot) await RestoreCleanSessionAsync(original, project, scope.Token).ConfigureAwait(false);
            }
            // The canonical development context is independent of which source-tab
            // view restored the workspace; reattach its existing panel once.
            await RestoreDevelopmentContextAsync(original, project, scope.Token).ConfigureAwait(false);
            Task? show = null;
            var dispatcher = Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                show = InvokeOriginalSource(() => _host.ShowAsync(new("dev.project-workbench", project.Project.Name, "Dev",
                    Document, this, this, _readiness) { ThemePreference = _interfaceTheme, ControlRegistry = _controls, IsPublicationCurrent = () => IsCurrent(generation) }, scope.Token));
            }).GetTask();
            try { await original.AwaitAsync(dispatcher).ConfigureAwait(false); }
            catch (Exception error) { original.Capture(dispatcher, error); }
            if (show is not null)
                try { await original.AwaitAsync(show).ConfigureAwait(false); }
                catch (Exception error) { original.Capture(show, error); }
            else original.Retain(new InvalidOperationException("The original Dev host Show was not acquired."));
            original.DemandPublication();
            await ShowSharedAiBarAsync(original, generation, scope.Token).ConfigureAwait(false);
            original.ThrowRetained();
        });
    }
    // Withdraw the published bindings synchronously when the enclosing route closes, even if
    // its original picker action is still awaiting metadata settlement. This is only a state
    // fence; the normal owning close still stops timers and drains every original.
    internal void WithdrawPublication() { lock (_gate) { _active = false; _layoutRemoval = null; _generation++; } NotifyAnnotationChanged(); }
    public void Deactivate() { WithdrawPublication(); StopCuiLiveReload(); }

    public bool TryGetValue(string path, out object? value)
    {
        lock (_gate)
        {
            // Preserve source/outcome evidence in its actual owner; a withdrawn binding cannot disclose it.
            if (!_active || _work.IsRetiring) { value = null; return false; }
            if (TryGetCodeToolValue(path, out value)) return true;
            if (TryGetWorkbenchLayoutValue(path, out value)) return true;
            if (TryGetSharedAiBarValue(path, out value)) return true;
            if (TryGetDevelopmentContextValue(path, out value)) return true;
            if (TryGetDevelopmentReviewValue(path, out value)) return true;
            if (TryGetDevelopmentDesignValue(path, out value)) return true;
            if (TryGetOperationLiveTestTargetValue(path, out value)) return true;
            if (TryGetManualRecoveryConflictValue(path, out value)) return true;
            if (TryGetSavedSourceConflictValue(path, out value)) return true;
            if (TryGetNewFileValue(path, out value)) return true;
            if (TryGetRunTargetValue(path, out value)) return true;
            if (TryGetRunEditValue(path, out value)) return true;
            if (TryGetBuildStageEditValue(path, out value)) return true;
            if (TryGetCuiPositionValue(path, out value)) return true;
            if (TryGetCuiPropertyValue(path, out value)) return true;
            if (TryGetCuiChildrenValue(path, out value)) return true;
            if (TryGetCuiTextEditingValue(path, out value)) return true;
            if (TryGetLineEndingValue(path, out value)) return true;
            if (TryGetGitEnrollmentValue(path, out value)) return true;
            if (TryGetGitInspectionValue(path, out value)) return true;
            if (TryGetStacksValue(path, out value)) return true;
            if (TryGetCuiAnalysisValue(path, out value)) return true;
            if (TryGetCuiPreviewValue(path, out value)) return true;
            if (TryGetCuiLiveReloadValue(path, out value)) return true;
            if (TryGetReloadPresentationValue(path, out value)) return true;
            if (TryGetFileNavigationValue(path, out value)) return true;
            if (TryGetPagedDirectoryValue(path, out value)) return true;
            if (TryGetSelectedTextValue(path, out value)) return true;
            if (path == "ProjectFolderUpLabel") { value = "Expand all"; return true; }
            if (TryGetProjectSourceValue(path, out value)) return true;
            if (TryGetBuildProblemsValue(path, out value)) return true;
            if (TryGetSavedTestReportValue(path, out value)) return true;
            if (TryGetAutonomousValue(path, out value)) return true;
            value = path switch
            {
                "ProjectTitle" => _project.Project.Name,
                "ProjectSummary" => _project.Repository is { ProviderId: "git" } ? "Git connected" : "Git not connected",
                "Files" => _files, "SourcePath" => _sourcePath, "SearchQuery" => _searchQuery, "SearchResults" => _searchResults,
                "CanStructuredSearch" => !_pending && _manualReader is not null,
                "CanSearchNextPage" => IsActionAvailable("dev.search-next-page"),
                "SearchUseRegex" => _searchUseRegex, "SearchMatchCase" => _searchMatchCase,
                "ProjectSearchMatches" => (_structuredSearch?.Project == _project.Reference ? _searchMatches : new Dictionary<string, DeveloperProjectSearchMatch>()).Select(pair => new SearchResultItem(pair.Key,
                    $"{pair.Value.RelativePath}:{pair.Value.LineNumber}:{pair.Value.ColumnNumber} — {pair.Value.Preview}",
                    $"Open matched saved source {pair.Value.RelativePath}, line {pair.Value.LineNumber}, column {pair.Value.ColumnNumber}", !_pending)).ToArray(),
                "EditorTitle" => _manual
                    ? CurrentSourceTab() is not { } manualSource ? "Open a project file"
                        : manualSource.Path + (IsTabDirty(manualSource) ? " · Unsaved" : "")
                    : _editor is null ? "Choose an existing registered source document." : $"{_editor.Document.RelativePath}; draft revision {_editor.DraftRevision}" + (_editor.IsDirty ? " — unsaved draft" : ""),
                "DraftText" => _manual && _editor is null ? _manualDraftText : _editor?.DraftText ?? "",
                "SourceLocation" => _sourceLocation, "EditorTextSelection" => _editorTextSelection,
                "CanGoToSourceLocation" => IsActionAvailable("dev.go-to-source-location"),
                "CanUndoSourceEdit" => IsActionAvailable("dev.undo-source-edit"),
                "CanRedoSourceEdit" => IsActionAvailable("dev.redo-source-edit"),
                "SavedBuildStages" => SavedStageChoices(_project).Where(choice => choice.UnavailableReason is null).Select(choice => new SavedStageItem(choice.SelectionKey,
                    choice.Label, choice.Summary + (choice.UnavailableReason is { } reason ? "\n" + reason : ""),
                    "Inspect saved stage " + choice.Label, !_pending)).ToArray(),
                "SavedBuildStagesStatus" => DeveloperSavedStageSelection.Observe(_project).Error?.Message ?? (!SavedStageChoices(_project).Any(choice => choice.UnavailableReason is null) ? "No supported stages in this project."
                    : "Choose a saved stage to inspect its command and dependencies."),
                "SelectedBuildStageSummary" => _selectedSavedStage is not { } selectedStage ? "Choose a saved stage before running it."
                    : selectedStage.Summary + "\n" + (!IsSelectedSavedStageCurrent(_project) ? selectedStage.UnavailableReason ?? "This definition changed. Select the current stage again."
                        : _manual && _manualProcessOwner is not { SupportsSavedStages: true } ? "This session cannot run saved stages."
                        : "Run asks permission to execute this saved stage. Dependent pipelines are not supported here."),
                "CanRunSavedStage" => IsActionAvailable("dev.run-stage"),
                "SourceFindQuery" => _sourceFindQuery, "SourceReplaceText" => _sourceReplaceText,
                "SourceFindMatchCase" => _sourceFindMatchCase, "SourceFindStatus" => _sourceFindStatus,
                "CanFindSourceText" => IsActionAvailable("dev.find-next-source"),
                "CanReplaceSourceMatch" => IsActionAvailable("dev.replace-source-match"),
                "ShowReviewCommand" => !_manual || !_manualReviewed || !_workbenchReview,
                "ShowApplyCommand" => !_manual && IsActionAvailable("dev.apply-edit") == true,
                "ShowCurrentSave" => _manual && CurrentSourceTab() is { } selected && HasReviewedDraft(selected),
                "CanSaveCurrent" => IsActionAvailable("dev.save-current"),
                "ShowSaveReviewed" => _manual && _sourceTabs.Any(t => t.Id != _selectedSourceTab && HasReviewedDraft(t)),
                "SaveReviewedLabel" => $"Save all reviewed ({_sourceTabs.Count(HasReviewedDraft)})",
                "ReviewSummary" => _manual ? _manualReviewed ? "Check the changes before saving."
                    : _manualDraftText == _manualDraftBaseline ? "No unsaved changes." : "Choose Review changes when the draft is ready."
                    : _pass is null ? "Review the changes before applying." : $"Change · {_pass.State}" +
                        (_pass.RevertsChangeSetId is not null ? " · Reverts an earlier change" : ""),
                "BeforeText" => _manual ? _manualBeforeText : (_pass?.BeforeText ?? ""),
                "AfterText" => _manual ? (_manualReviewed ? _manualAfterText : _manualDraftText) : (_pass?.AfterText ?? ""),
                "Command" => _command, "TestCommand" => _testCommand, "StageTaskId" => _stageTaskId, "StageId" => _stageId,
                "CanRunCommand" => IsActionAvailable("dev.run-command"), "CanRunTests" => IsActionAvailable("dev.run-tests"),
                "StacksUnavailable" => _stacksUnavailable,
                "BranchName" => _branchName, "ProcessStatus" => _processStatus, "ProcessOutput" => _processOutput, "Status" => _status,
                "SourceTabs" => _sourceTabs.Select(tab => new SourceTabItem(tab.Id.ToString("D"),
                    (tab.Id == _selectedSourceTab ? "● " : "") + System.IO.Path.GetFileName(tab.Path) +
                        (IsTabDirty(tab) ? " *" : "") + (tab.IsPinned ? " (pinned)" : tab.IsPreview ? " (preview)" : ""),
                    tab.Path + (IsTabDirty(tab) ? ", unsaved changes" : ", saved") + (tab.IsPinned ? ", pinned" : tab.IsPreview ? ", preview" : ", open tab"),
                    "Close " + tab.Path + (IsTabDirty(tab) ? "; apply or revert its changes first" : ""),
                    !_pending, !_pending && !IsTabDirty(tab))).ToArray(),
                "SourceTabPinLabel" => CurrentSourceTab() is { IsPinned: true } ? "Unpin tab" : "Pin tab",
                "CanPinSourceTab" => IsActionAvailable("dev.toggle-source-tab-pin"),
                "CanEditSource" => CurrentSourceTab() is not null,
                "SourceTabsStatus" => $"{_sourceTabs.Count} / {DeveloperSourceReviewSession.MaximumOpenDocuments} open documents. Unsaved tabs are retained; closing never discards a draft.",
                "ProjectEntries" => ProjectFolderEntries().Skip(_projectEntryPage * ProjectExplorerPageSize).Take(ProjectExplorerPageSize)
                    .Select(entry =>
                    {
                        var collapsed = IsProjectFolderCollapsed(entry.RelativePath);
                        var generated = IsProjectGeneratedCache(entry.RelativePath);
                        var depth = entry.RelativePath.Count(character => character == '/');
                        var label = (entry.IsDirectory ? (collapsed ? "▸ " : "▾ ") : "") + entry.Name
                            + (generated ? " (generated)" : "");
                        var indent = $"{Math.Min(depth, 10) * 10 + (entry.IsDirectory ? 0 : 10)} 0 0 0";
                        return new ProjectEntryItem(entry.SelectionKey, label, entry.RelativePath +
                            (generated ? ", generated game files" : "") +
                            (entry.IsDirectory ? (collapsed ? ", expand folder" : ", collapse folder") : ", open source"), !_pending, indent);
                    }).ToArray(),
                "ProjectFolder" => "Project files",
                "ProjectExplorerStatus" => _projectEntries is null ? "Open a file or refresh Explorer to browse this folder."
                    : _projectDirectoryEntries.Count == 0 ? "No files here."
                    : _projectDirectoryEntries.Count <= ProjectExplorerPageSize ? ""
                    : $"Page {_projectEntryPage + 1} of {(_projectDirectoryEntries.Count + ProjectExplorerPageSize - 1) / ProjectExplorerPageSize}",
                "ShowProjectExplorer" => _manualReader is not null,
                "ShowLegacyFiles" => _manualReader is null,
                "CanProjectFolderUp" => IsActionAvailable("dev.project-folder-up"),
                "CanProjectEntriesPrevious" => IsActionAvailable("dev.project-entries-previous"),
                "CanProjectEntriesNext" => IsActionAvailable("dev.project-entries-next"),
                "CanOpenSource" => IsActionAvailable("dev.open-source"), "CanPreview" => IsActionAvailable("dev.preview-edit"),
                "CanApply" => IsActionAvailable("dev.apply-edit"), "CanRevert" => IsActionAvailable("dev.revert-pass"),
                "CanSaveReviewed" => IsActionAvailable("dev.save-reviewed"), "SaveReviewedStatus" => _saveReviewedStatus, _ => null
            };
        }
        return path is "CanSearchNextPage" or "CanStructuredSearch" or "SearchUseRegex" or "SearchMatchCase" or "ProjectSearchMatches" or
            "ProjectTitle" or "ProjectSummary" or "Files" or "SourcePath" or "SearchQuery" or "SearchResults" or
            "EditorTitle" or "DraftText" or "SourceLocation" or "EditorTextSelection" or "CanGoToSourceLocation" or "CanUndoSourceEdit" or "CanRedoSourceEdit" or "SavedBuildStages" or "SavedBuildStagesStatus" or "SelectedBuildStageSummary" or "CanRunSavedStage" or "SourceFindQuery" or "SourceReplaceText" or "SourceFindMatchCase" or "SourceFindStatus" or "CanFindSourceText" or "CanReplaceSourceMatch" or "ReviewSummary" or "BeforeText" or "AfterText" or "Command" or "TestCommand" or
            "StageTaskId" or "StageId" or "BranchName" or "ProcessStatus" or "ProcessOutput" or "Status" or "CanRunCommand" or "CanRunTests" or "CanOpenSource" or "CanPreview" or "CanApply" or "CanRevert" or
            "SourceTabs" or "SourceTabPinLabel" or "CanPinSourceTab" or "CanEditSource" or "SourceTabsStatus" or
            "ProjectEntries" or "ProjectFolder" or "ProjectExplorerStatus" or "ShowProjectExplorer" or "ShowLegacyFiles" or
            "CanProjectFolderUp" or "CanProjectEntriesPrevious" or "CanProjectEntriesNext" or "CanSaveReviewed" or "SaveReviewedStatus" or
            "ShowReviewCommand" or "ShowApplyCommand" or "ShowCurrentSave" or "CanSaveCurrent" or "ShowSaveReviewed" or "SaveReviewedLabel";
    }
    public bool TrySetValue(string path, object? value)
    {
        if (path == "WatchName" && value is string watch && OffersTool("watch"))
        {
            _watch = watch;
            return true;
        }
        if (path == "WorkspaceFilter" && value is string filter)
        {
            if (!_workspaceEditing || !_active || _work.IsRetiring) return false;
            if (_toolFilter == filter) return true;
            _toolFilter = filter;
            NotifyWorkspaceBindings();
            return true;
        }
        if (path == "LargeSectionDraft") return TrySetLargeSectionDraft(value);
        if (TrySetDevelopmentContextValue(path, value)) return true;
        if (TrySetDevelopmentReviewValue(path, value))
        {
            long reviewGeneration;
            lock (_gate) reviewGeneration = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(reviewGeneration));
                original.DemandPublication();
                NotifyOriginal(original);
            });
            return true;
        }
        if (TrySetDevelopmentDesignValue(path, value))
        {
            long designGeneration;
            lock (_gate) designGeneration = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(designGeneration));
                original.DemandPublication();
                NotifyOriginal(original);
            });
            return true;
        }
        if (TrySetAutonomousValue(path, value)) return true;
        if (path is "StageEditTaskId" or "StageEditStageId" or "StageEditCommand" or "StageEditTimeout") return SetBuildStageEditValue(path, value);
        if (path is "RunEditId" or "RunEditCommand" or "RunEditTimeout") return SetRunEditValue(path, value);
        if (path == "NewFileCuiTemplate") return SetNewFileTemplate(value);
        if (path == "SourceFindMatchCase")
        {
            if (value is not bool enabled) return false;
            long findGeneration; lock (_gate) findGeneration = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(findGeneration)); original.DemandPublication();
                lock (_gate) { _sourceFindMatchCase = enabled; _editorTextSelection = null; InvalidateSourceFind(); }
                NotifyOriginal(original);
            });
            return true;
        }
        if (path is "SearchUseRegex" or "SearchMatchCase")
        {
            if (value is not bool enabled || _manualReader is null) return false;
            long optionGeneration; lock (_gate) optionGeneration = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(optionGeneration)); original.DemandPublication();
                lock (_gate)
                {
                    if (path == "SearchUseRegex") _searchUseRegex = enabled; else _searchMatchCase = enabled;
                    InvalidateProjectSearch();
                }
                NotifyOriginal(original);
            });
            return true;
        }
        if (value is not string text || path is not ("SourcePath" or "SearchQuery" or "FileNavigationQuery" or "DraftText" or "RecoveredMergedDraft" or "SourceLocation" or "SourceFindQuery" or "SourceReplaceText" or "CuiPropertyDraftValue" or "CuiNewTextId" or "CuiNewTextValue" or "CuiNewCanvasWidth" or "CuiNewCanvasHeight" or "CuiCanvasSizeWidth" or "CuiCanvasSizeHeight" or "CuiCanvasPositionX" or "CuiCanvasPositionY" or "NewFileName" or "Command" or "TestCommand" or "StageTaskId" or "StageId" or "BranchName")) return false;
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            InvokeOriginalSource(() =>
            {
                lock (_gate)
                {
                    switch (path)
                    {
                        case "SourcePath":
                            // Typing another path is not permission to discard the current document.
                            // Its tab retains the exact draft/review; manual apply is unavailable
                            // until the path once again names the actually open source.
                            StoreSelectedTab(); _sourcePath = text; break;
                        case "NewFileName": ChangeNewFileName(text); break;
                        case "FileNavigationQuery": ChangeFileNavigationQuery(text); break;
                        case "CuiNewTextId":
                            if (AddingCanvas) _cuiNewCanvasId = text;
                            else if (AddingStack) _cuiNewStackId = text;
                            else _cuiNewTextId = text;
                            break;
                        case "CuiNewTextValue":
                            if (AddingStack) _cuiNewStackText = text; else if (!AddingCanvas) _cuiNewTextValue = text;
                            break;
                        case "CuiCanvasPositionX": case "CuiCanvasPositionY": ChangeCanvasPosition(path, text); break;
                        case "CuiCanvasSizeWidth": if (CanEditSelectedCanvasSize()) { _canvasSizeWidth = text; _canvasSizeStatus = ""; } break;
                        case "CuiCanvasSizeHeight": if (CanEditSelectedCanvasSize()) { _canvasSizeHeight = text; _canvasSizeStatus = ""; } break;
                        case "CuiNewCanvasWidth": if (AddingCanvas) _cuiNewCanvasWidth = text; break;
                        case "CuiNewCanvasHeight": if (AddingCanvas) _cuiNewCanvasHeight = text; break;
                        case "SearchQuery": if (!StringComparer.Ordinal.Equals(_searchQuery, text)) { _searchQuery = text; InvalidateProjectSearch(); } break;
                        case "RecoveredMergedDraft": UpdateRecoveryMerge(text); break;
                        case "SourceLocation": _sourceLocation = text; break;
                        case "SourceFindQuery":
                            if (!StringComparer.Ordinal.Equals(_sourceFindQuery, text)) { _sourceFindQuery = text; _editorTextSelection = null; InvalidateSourceFind(); }
                            break;
                        case "SourceReplaceText": _sourceReplaceText = text; break;
                        case "CuiPropertyDraftValue": _cuiPropertyDraftValue = text; break;
                        case "DraftText": UpdateCurrentDraftText(text, typing: true); break;
                        case "Command": _command = text; break; case "TestCommand": _testCommand = text; break;
                        case "StageTaskId": _stageTaskId = text; CaptureSelectedSavedStage(); break; case "StageId": _stageId = text; CaptureSelectedSavedStage(); break; case "BranchName": _branchName = text; break;
                    }
                }
                return true;
            });
            NotifyOriginal(original);
        });
        if (path == "DraftText") { ScheduleManualRecoverySave(); ScheduleTaskRecoverySave(); }
        return true;
    }
    public bool? IsActionAvailable(string command)
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring) return false;
            if (command.StartsWith("dev.code.", StringComparison.Ordinal)) return OffersTool(command[9..]);
            if (IsToolCardAction(command)) return _workspaceEditing;
            if (IsCuiLiveReloadCommand(command)) return true;
            if (IsDevelopmentContextCommand(command)) return IsDevelopmentContextActionAvailable(command);
            if (IsDevelopmentReviewCommand(command)) return IsDevelopmentReviewActionAvailable(command);
            if (IsDevelopmentDesignCommand(command)) return IsDevelopmentDesignActionAvailable(command);
            if (command is "dev.ai-bar.floating" or "dev.ai-bar.sidebar" or "dev.ai-bar.hidden") return _aiBarState is not null;
            if (command == "dev.layout.split-visual") return HasCuiDesignerSource();
            if (command == "dev.preview.open-components-full")
                return NeedsFullVisualForComponents && HasCuiDesignerSource();
            if (IsWorkbenchLayoutCommand(command)) return true;
            if (IsAutonomousCommand(command)) return IsAutonomousActionAvailable(command);
            if (command == "dev.stop-manual-run") return _manualRunStop is not null && !_manualRunStop.IsCancellationRequested;
            if (command == "dev.open-stacks") return !_pending;
            if (_pending) return false;
            if (IsLargeSourceCommand(command)) return IsLargeSourceActionAvailable(command);
            if (HasLargeSectionDraft && command is ("dev.open-source" or "dev.select-source-tab" or "dev.open-build-problem" or
                "dev.open-file-navigation-result" or "dev.open-search-match" or "dev.open-project-entry")) return false;
            if (command == "dev.git-connect") return CanEnrollOriginalGit();
            if (_manual && command is ("dev.git-status" or "dev.git-diff" or "dev.git-branches")) return CanInspectManualGit();
            if (command == "dev.check-line-endings") return CanInspectLineEndings();
            if (command == "dev.use-lf-endings") return CanUseLineEndings(DeveloperTextLineEndingTarget.Lf);
            if (command == "dev.use-crlf-endings") return CanUseLineEndings(DeveloperTextLineEndingTarget.CrLf);
            if (command == "dev.find-project-file") return _manualReader is not null && DeveloperProjectFileNavigation.IsValidQuery(_fileNavigationQuery);
            if (command == "dev.inspect-saved-test-report") return CanInspectSavedTestReport();
            if (command == "dev.open-build-problem") return CurrentBuildProblems() is { Report.Diagnostics.Count: > 0 } && (_manual ? _manualReader is not null : _review is not null);
            if (command == "dev.open-file-navigation-result") return _manualReader is not null && CurrentFileNavigationObservation() is { Result.Matches.Count: > 0 };
            if (command == "dev.file-navigation-previous") return CurrentFileNavigationObservation() is not null && _fileNavigationPage > 0;
            if (command == "dev.file-navigation-next") return CurrentFileNavigationObservation() is { } fileResults && fileResults.Result.Matches.Count > (_fileNavigationPage + 1) * FileNavigationPageSize;
            if (command is "dev.new-compile-stage" or "dev.new-test-stage") return CanConfigureBuildStage();
            if (command == "dev.edit-build-stage") return CanConfigureBuildStage() && CurrentStageEditChoice() is not null;
            if (command == "dev.review-build-stage") return CanConfigureBuildStage() && PrepareBuildStageEdit().Succeeded;
            if (command == "dev.save-build-stage") return CanConfigureBuildStage() && CurrentBuildStageEditReview();
            if (command == "dev.new-run-target") return CanConfigureRunTarget();
            if (command == "dev.edit-run-target") return CanConfigureRunTarget() && _selectedRunTarget is { } editable &&
                DeveloperRunConfigurationSelection.Observe(_project).Value?.Any(choice => choice.SelectionKey == editable.SelectionKey) == true;
            if (command == "dev.review-run-target") return CanConfigureRunTarget() && PrepareRunTargetEdit().Succeeded;
            if (command == "dev.save-run-target") return CanConfigureRunTarget() && CurrentRunTargetEditReview();
            if (command == "dev.select-run-target") return DeveloperRunConfigurationSelection.Observe(_project) is { Succeeded: true, Value.Count: > 0 };
            if (command == "dev.run-selected-target") return (!_manual || _manualProcessOwner is not null) && IsSelectedRunTargetCurrent(_project);
            if (command == "dev.create-new-source-file") return _manual && _manualEditor is not null && _project.Root.EnvironmentId == "local" && HasNewFileSlot(_newFileName) && DeveloperNewSourceFile.Prepare(_newFileName, _newFileCuiTemplate).Succeeded;
            if (command == "dev.move-cui-text-up") return CurrentCuiPropertyInspection() is { CanMoveTextUp: true };
            if (command == "dev.move-cui-text-down") return CurrentCuiPropertyInspection() is { CanMoveTextDown: true };
            if (command == "dev.begin-cui-layout-remove") return CanOfferLayoutRemoval() && CurrentLayoutRemoval() is null;
            if (command is "dev.cancel-cui-layout-remove" or "dev.remove-cui-layout-child") return CanOfferLayoutRemoval() && CurrentLayoutRemoval() is not null;
            if (command == "dev.remove-cui-text") return CurrentCuiPropertyInspection() is { CanRemoveText: true };
            if (command == "dev.add-cui-text-child") return CanConfigureCuiTextChild() && !string.IsNullOrWhiteSpace(_cuiNewTextId) &&
                _cuiNewTextId.Length <= DeveloperCuiPropertyEditor.MaximumTextChildIdCharacters && _cuiNewTextValue.Length <= DeveloperCuiPropertyEditor.MaximumPropertyCharacters;
            if (command == "dev.add-cui-stack-child") return CanConfigureCuiLayoutChild() && !string.IsNullOrWhiteSpace(_cuiNewStackId) &&
                _cuiNewStackId.Length <= DeveloperCuiPropertyEditor.MaximumStackChildIdCharacters && !string.IsNullOrWhiteSpace(_cuiNewStackText) &&
                _cuiNewStackText.Length <= DeveloperCuiPropertyEditor.MaximumPropertyCharacters;
            if (command == "dev.add-cui-canvas-child") return CanConfigureCuiLayoutChild() && !string.IsNullOrWhiteSpace(_cuiNewCanvasId) &&
                _cuiNewCanvasId.Length <= DeveloperCuiPropertyEditor.MaximumTextChildIdCharacters &&
                DeveloperCuiPropertyEditor.IsValidCanvasDimension(_cuiNewCanvasWidth) && DeveloperCuiPropertyEditor.IsValidCanvasDimension(_cuiNewCanvasHeight);
            if (command == "dev.select-cui-property") return CurrentCuiPropertyInspection()?.Properties.Take(100).Any(property => property.CanEdit) == true;
            if (command == "dev.begin-cui-canvas-position") return CanOfferCanvasPosition() && CurrentCanvasPositionForm() is null;
            if (command == "dev.cancel-cui-canvas-position") return CurrentCanvasPositionForm() is not null;
            if (command == "dev.set-cui-canvas-position") return CurrentCanvasPositionForm() is { } location &&
                ProposedCanvasPosition(location) is { } target && target != location.Before;
            if (command == "dev.resize-cui-canvas-child") return CanEditSelectedCanvasSize() && ProposedCanvasSize() is not null;
            if (command == "dev.change-cui-property") return SelectedCuiProperty() is { CanEdit: true } property && property.Value != _cuiPropertyDraftValue;
            if (command == "dev.preview-cui-draft") return _cuiLiveReloadMode != DeveloperLiveReloadMode.Paused && _cuiPreviewSlot is not null && CurrentSourceTab() is { } preview && DeveloperCuiDraftPreviewCompiler.Supports(preview.Path, CurrentEditorText());
            if (command == "dev.analyze-cui-draft") return CurrentSourceTab() is { } source && DeveloperCuiSourceAnalysis.Supports(source.Path, CurrentEditorText());
            if (command is "dev.cui-problems-previous" or "dev.cui-problems-next") return CanMoveCuiProblemPage(command);
            if (command == "dev.go-to-cui-problem") return CurrentCuiAnalysis() is { Problems.Count: > 0 };
            if (command == "dev.go-to-cui-element") return CurrentCuiAnalysis() is { Outline.Count: > 0 };
            if (command == "dev.undo-source-edit") return CurrentDraftHistory()?.CanUndo(CurrentEditorText()) == true;
            if (command == "dev.redo-source-edit") return CurrentDraftHistory()?.CanRedo(CurrentEditorText()) == true;
            if (command is "dev.find-next-source" or "dev.find-previous-source" or "dev.replace-all-source")
                return CurrentSourceTab() is not null && !string.IsNullOrEmpty(_sourceFindQuery);
            if (command == "dev.replace-source-match") return CanReplaceSourceMatch();
            if (command == "dev.run-stage" && _manual) return _manualProcessOwner is { SupportsSavedStages: true } && IsSelectedSavedStageCurrent(_project);
            if (command == "dev.select-build-stage") return SavedStageChoices(_project).Count != 0;
            if (command == "dev.use-saved-source-base") return _manualReader is not null && CurrentSavedSourceConflict() is not null;
            if (command == "dev.inspect-recovered-draft") return (_manual ? _manualReader is not null : _taskRecoveryOwner is not null) && _manualRecoveryCandidates.Count > 0;
            if (command == "dev.reconcile-recovered-draft") return (_manual ? _manualReader is not null : _taskRecoveryOwner is not null) && SelectedManualRecoveryCandidate() is not null;
            if (command == "dev.use-merged-recovered-draft") return (_manual ? _manualReader is not null : _taskRecoveryOwner is not null) && SelectedManualRecoveryCandidate() is { MergedDraftText: not null };
            if (command is "dev.select-source-tab" or "dev.close-source-tab") return _sourceTabs.Count > 0;
            if (command is "dev.toggle-source-tab-pin" or "dev.go-to-source-location") return CurrentSourceTab() is not null;
            if (CurrentDirectoryExplorer() is { } directory)
            {
                var page = directory.Navigation.Current.Page;
                if (command == "dev.open-project-entry") return page is not null;
                if (command == "dev.project-folder-up") return page?.Target.Folder is { Length: > 0 };
                if (command == "dev.project-entries-previous") return false;
                if (command == "dev.project-entries-next") return page?.Next == DeveloperPagedProjectExplorerProjection.Continuation.Available;
            }
            if (command == "dev.open-project-entry") return _manualReader is not null && _projectEntries is not null;
            if (command == "dev.search-next-page") return _manualReader is not null &&
                _structuredSearch is { HasMore: true, SourceRevisionSha256: not null } page && page.Project == _project.Reference;
            if (command == "dev.open-search-result") return _manualReader is not null && _structuredSearch?.Project == _project.Reference && _searchMatches.Count > 0;
            if (command == "dev.project-folder-up") return _projectEntries is not null &&
                (_collapsedProjectFolders.Count > 0 || _projectGeneratedCacheRoot is not null && !_projectGeneratedCacheRevealed);
            if (command == "dev.project-entries-previous") return _projectEntries is not null && _projectEntryPage > 0;
            if (command == "dev.project-entries-next") return _projectEntries is not null &&
                ProjectFolderEntries().Count() > (_projectEntryPage + 1) * ProjectExplorerPageSize;
            if (_manual)
            {
                // Manual editing and the separately admitted declared process routes are handled
                // above. Arbitrary commands and branch mutations remain unavailable here.
                return command switch
                {
                    "dev.refresh" => true,
                    "dev.tree" => true,
                    "dev.search" => !string.IsNullOrWhiteSpace(_searchQuery),
                    "dev.open-source" => !string.IsNullOrWhiteSpace(_sourcePath),
                    "dev.preview-edit" => _manualEditor is not null && CurrentSourceTab() is { SavedConflict: null } previewTab && StringComparer.Ordinal.Equals(previewTab.Path, _sourcePath) &&
                        !StringComparer.Ordinal.Equals(_manualDraftText, _manualDraftBaseline),
                    "dev.apply-edit" => _manualEditor is not null && _manualReviewed && CurrentSourceTab() is { SavedConflict: null } applyTab && StringComparer.Ordinal.Equals(applyTab.Path, _sourcePath),
                    "dev.save-current" => _manualEditor is not null && _originalManualSaveBatches.Count < 64 &&
                        CurrentSourceTab() is { } current && HasReviewedDraft(current),
                    "dev.save-reviewed" => _manualEditor is not null && _originalManualSaveBatches.Count < 64 && _sourceTabs.Any(HasReviewedDraft),
                    _ => false
                };
            }
            return command switch
            {
                "dev.refresh" or "dev.tree" or "dev.git-status" or "dev.git-diff" or "dev.git-branches" => true,
                "dev.open-source" => !string.IsNullOrWhiteSpace(_sourcePath),
                "dev.search" => !string.IsNullOrWhiteSpace(_searchQuery),
                "dev.preview-edit" => _editor is { IsDirty: true },
                "dev.apply-edit" => _editor?.PreparedChangeSetId is { } id && _pass?.ChangeSetId == id && _pass.State == DeveloperSourceChangeState.Reviewed,
                "dev.revert-pass" => _editor is { IsDirty: false, LastAppliedChangeSetId: not null },
                "dev.run-command" => !string.IsNullOrWhiteSpace(_command), "dev.run-tests" => !string.IsNullOrWhiteSpace(_testCommand),
                "dev.run-stage" => IsSelectedSavedStageCurrent(_project),
                "dev.create-branch" or "dev.switch-branch" => !string.IsNullOrWhiteSpace(_branchName), _ => false
            };
        }
    }

    // P0 (owner 12:27, lane 06): entering Visual must present a populated inspector, not a
    // blank rail. Layout dispatch remains the owner of panel/preview state; this wrapper only
    // (a) shows the component rail when entering Visual where it fits, and (b) when nothing is
    // selected yet, selects the first uniquely named outline element (the CUI root fallback),
    // synchronising outline, source caret and Properties exactly as an explicit outline click
    // does. An existing selection is never changed by a mode switch, and a draft whose elements
    // have no unique authored id is left unselected (the Properties status text explains why).
    private async ValueTask DispatchWorkbenchLayoutWithDefaultCuiSelectionAsync(string command, CancellationToken cancellationToken)
    {
        var entersVisual = command is "dev.layout.preview" or "dev.layout.preview-from-test" or
            "dev.layout.split-visual" or "dev.preview.open-components-full";
        if (entersVisual)
        {
            lock (_gate)
            {
                if (HasCuiDesignerSource() && !NeedsFullVisualForComponents)
                    _draftPreviewShowComponents = true;
            }
        }
        await DispatchWorkbenchLayout(command, cancellationToken);
        if (!entersVisual) return;
        string? key;
        lock (_gate)
        {
            key = null;
            if (!ShowsCuiVisualEditor || CurrentCuiPropertyInspection() is not null ||
                CurrentCuiAnalysis() is not { } analysis)
                return;
            var authoredIds = analysis.Outline.Select(element => element.AuthoredId)
                .Where(id => !string.IsNullOrEmpty(id)).GroupBy(id => id!, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < analysis.Outline.Count; index++)
            {
                if (analysis.Outline[index].AuthoredId is { } id && authoredIds.Contains(id))
                {
                    key = Key(analysis, "e", index);
                    break;
                }
            }
        }
        if (key is not null && IsActionAvailable("dev.go-to-cui-element") == true)
            await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", key, cancellationToken);
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (command.StartsWith("dev.code.", StringComparison.Ordinal)) return DispatchCodeTool(command[9..], parameter, cancellationToken);
        if (IsToolCardAction(command)) return DispatchToolCard(command, parameter, cancellationToken);
        if (IsDevelopmentContextCommand(command)) return DispatchDevelopmentContextAsync(command, cancellationToken);
        if (IsDevelopmentReviewCommand(command)) return DispatchDevelopmentReviewAsync(command, parameter, cancellationToken);
        if (IsDevelopmentDesignCommand(command)) return DispatchDevelopmentDesignAsync(command, parameter, cancellationToken);
        if (command is "dev.ai-bar.floating" or "dev.ai-bar.sidebar" or "dev.ai-bar.hidden")
            return DispatchAiBarPlacementAsync(command, cancellationToken);
        if (IsLargeSourceCommand(command)) return DispatchLargeSourceAsync(command, cancellationToken);
        if (IsWorkbenchLayoutCommand(command)) return DispatchWorkbenchLayoutWithDefaultCuiSelectionAsync(command, cancellationToken);
        if (IsCuiLiveReloadCommand(command)) return DispatchCuiLiveReloadMode(command, cancellationToken);
        RevealWorkbenchCommand(command, cancellationToken);
        if (IsAutonomousCommand(command)) return DispatchAutonomousAsync(command, parameter, cancellationToken);
        if (command is "dev.new-compile-stage" or "dev.new-test-stage" or "dev.edit-build-stage" or "dev.review-build-stage") return ConfigureBuildStage(command);
        if (command == "dev.save-build-stage") return SaveBuildStageAsync(cancellationToken);
        if (command is "dev.new-run-target" or "dev.edit-run-target" or "dev.review-run-target") return ConfigureRunTarget(command);
        if (command == "dev.save-run-target") return SaveRunTargetAsync(cancellationToken);
        if (command == "dev.select-run-target") return SelectRunTarget(parameter);
        if (command == "dev.run-selected-target") return RunSelectedTargetAsync(cancellationToken);
        if (command == "dev.stop-manual-run") return StopManualRun();
        if (command == "dev.open-stacks") return OpenFilesForStacksAsync(cancellationToken);
        if (command == "dev.create-new-source-file") return DispatchNewSourceFileAsync(cancellationToken);
        if (command == "dev.git-connect") return ConnectOriginalGitAsync(cancellationToken);
        if (_manual && command is ("dev.git-status" or "dev.git-diff" or "dev.git-branches")) return InspectManualGitAsync(command, cancellationToken);
        if (command == "dev.select-cui-property") return SelectCuiProperty(parameter);
        if (command is "dev.begin-cui-layout-remove" or "dev.cancel-cui-layout-remove")
        {
            SetLayoutRemovalConfirmation(command == "dev.begin-cui-layout-remove", cancellationToken);
            return ValueTask.CompletedTask;
        }
        if (command is "dev.begin-cui-canvas-position" or "dev.cancel-cui-canvas-position")
        {
            SetCanvasPositionForm(command == "dev.begin-cui-canvas-position", cancellationToken);
            return ValueTask.CompletedTask;
        }
        if (command == "dev.remove-cui-layout-child")
            return DispatchVisualDraftMutationAsync(command, cancellationToken, parameter: parameter);
        if (command is "dev.move-cui-text-up" or "dev.move-cui-text-down" or "dev.remove-cui-text" or "dev.add-cui-text-child" or "dev.add-cui-stack-child" or "dev.add-cui-canvas-child" or "dev.change-cui-property" or "dev.resize-cui-canvas-child" or "dev.set-cui-canvas-position")
            return DispatchVisualDraftMutationAsync(command, cancellationToken);
        if (command is "dev.check-line-endings" or "dev.use-lf-endings" or "dev.use-crlf-endings") return DispatchLineEndingsAsync(command, cancellationToken);
        if (command is "dev.cui-problems-previous" or "dev.cui-problems-next") return DispatchCuiProblemPage(command, parameter, cancellationToken);
        if (command == "dev.analyze-cui-draft") return DispatchCuiAnalysisAsync(cancellationToken);
        if (command == "dev.preview-cui-draft") return DispatchCuiPreviewAsync(cancellationToken);
        if (command == "dev.inspect-saved-test-report") return DispatchSavedTestReportAsync(cancellationToken);
        if (command is "dev.find-project-file" or "dev.file-navigation-previous" or "dev.file-navigation-next") return DispatchFileNavigationAsync(command, cancellationToken);
        if (command is "dev.go-to-cui-problem" or "dev.go-to-cui-element") return DispatchCuiSourceNavigationAsync(command, parameter, cancellationToken);
        if (command is "dev.undo-source-edit" or "dev.redo-source-edit") return DispatchDraftHistoryWithVisualRefreshAsync(command, cancellationToken);
        if (command is "dev.find-next-source" or "dev.find-previous-source" or "dev.replace-source-match" or "dev.replace-all-source")
            return DispatchSourceFindAsync(command, cancellationToken);
        if (command == "dev.select-build-stage") return SelectSavedBuildStage(parameter);
        if (_manual && command == "dev.run-stage") return RunManualSavedStageAsync(cancellationToken);
        if (command == "dev.go-to-source-location") return DispatchSourceLocationAsync(cancellationToken);
        if (command == "dev.use-saved-source-base") return UseSavedSourceBaseAsync(cancellationToken);
        if (command is "dev.inspect-recovered-draft" or "dev.reconcile-recovered-draft" or "dev.use-merged-recovered-draft")
            return DispatchManualRecoveryConflictAsync(command, parameter, cancellationToken);
        long generation; string path, query, terminal, test, stageTask, stage, branch; DeveloperEditorSnapshot? editor; DeveloperSourceChangePass? pass;
        string manualBeforeText, manualDraftText, manualBeforeSha256, manualAfterSha256; bool manualReviewed; long manualReviewRevision;
        Guid? requestedTab = null;
        string? projectFolder = null, entryPath = null;
        IReadOnlyList<DeveloperManualSaveRequest>? saveReviewed = null;
        SearchSelection? searchSelection = null;
        DeveloperProjectSearchResult? searchContinuation = null;
        FileNavigationSelection? fileNavigationSelection = null;
        BuildProblemSelection? buildProblemSelection = null;
        DeveloperProjectSearchOptions searchOptions; long searchGeneration;
        lock (_gate)
        {
            if (IsActionAvailable(command) != true)
            {
                // Another click can already be queued for this real file row when the
                // first Open marks the page busy or Haven transfers focus. Nothing has
                // been admitted for this second activation; do not turn it into an
                // original CUI failure that the host would retain through retirement.
                if (_manual && _queueHavenSourceDocument is not null && (_pending || !_active || _work.IsRetiring) &&
                    ((command == "dev.open-project-entry" && FindVisibleProjectEntry(parameter) is { IsDirectory: false }) ||
                     (command == "dev.open-file-navigation-result" && FindCurrentFileNavigationSelection(parameter, out _) is not null)))
                    return ValueTask.CompletedTask;
                throw new InvalidOperationException("This Dev operation is unavailable.");
            }
            if (command is "dev.select-source-tab" or "dev.close-source-tab")
            {
                if (parameter is not string key || !Guid.TryParse(key, out var tabId) || _sourceTabs.All(tab => tab.Id != tabId))
                    throw new InvalidOperationException("The source tab is not owned by this open project.");
                requestedTab = tabId;
            }
            if (command == "dev.open-build-problem")
            {
                buildProblemSelection = CaptureBuildProblemSelection(parameter);
                entryPath = buildProblemSelection.RelativePath; command = "dev.open-source";
            }
            if (command == "dev.open-file-navigation-result")
            {
                fileNavigationSelection = CaptureFileNavigationSelection(parameter);
                entryPath = fileNavigationSelection.RelativePath; command = "dev.open-source";
            }
            if (CurrentDirectoryExplorer() is { } paged && command is
                ("dev.tree" or "dev.project-folder-up" or "dev.project-entries-next" or "dev.open-project-entry"))
            {
                var page = paged.Navigation.Current.Page;
                if (command == "dev.open-project-entry" && (page is null || paged.Navigation.Select(page, parameter) is not { CanSelect: true }))
                    return ValueTask.CompletedTask;
                if (command != "dev.open-project-entry" || paged.Navigation.Select(page!, parameter)?.Kind == DeveloperProjectDirectoryMetadataKind.Directory)
                {
                    _pending = true;
                    try { return DispatchPagedDirectoryAsync(paged, page, command, parameter, _generation, cancellationToken); }
                    catch { _pending = false; throw; }
                }
            }
            if (command == "dev.open-project-entry")
            {
                if (FindVisibleProjectEntry(parameter) is not { } entry)
                    throw new InvalidOperationException("The selected entry is not in this captured project folder. Refresh the project files.");
                if (entry.IsDirectory) projectFolder = entry.RelativePath;
                else { entryPath = entry.RelativePath; command = "dev.open-source"; }
            }
            if (command == "dev.open-search-result")
            {
                if (parameter is not string searchKey || _structuredSearch is not { } observation ||
                    !_searchMatches.TryGetValue(searchKey, out var match))
                    throw new InvalidOperationException("Choose an original result from the current project search.");
                searchSelection = new(observation, match, _searchGeneration);
                entryPath = match.RelativePath; command = "dev.open-source";
            }
            if (command == "dev.search-next-page")
            {
                searchContinuation = _structuredSearch;
                command = "dev.search";
            }
            searchOptions = new(_searchUseRegex, _searchMatchCase); searchGeneration = _searchGeneration;
            if (command == "dev.project-folder-up")
            {
                projectFolder = ""; // Expand all, without leaving the hierarchy.
            }
            if (command is "dev.save-reviewed" or "dev.save-current")
            {
                StoreSelectedTab();
                var currentOnly = command == "dev.save-current";
                command = "dev.save-reviewed";
                saveReviewed = Array.AsReadOnly(_sourceTabs.Where(tab => (!currentOnly || tab.Id == _selectedSourceTab) &&
                    HasReviewedDraft(tab)).Select(tab =>
                {
                    var state = tab.Manual ?? throw new InvalidOperationException("This open source tab has no manual draft owner.");
                    return new DeveloperManualSaveRequest(tab.Id, tab.Path, state.Baseline, state.BeforeSha256,
                        state.Draft, state.AfterSha256, state.DraftRevision, state.ReviewRevision, state.Reviewed);
                }).ToArray());
            }
            if (command == "dev.run-command") RememberCommand(_command);
            _pending = true; generation = _generation; path = _sourcePath; query = _searchQuery; terminal = _command; test = _testCommand;
            stageTask = _stageTaskId; stage = _stageId; branch = _branchName; editor = _editor; pass = _pass;
            if (command == "dev.select-source-tab") path = _sourceTabs.Single(tab => tab.Id == requestedTab).Path;
            if (entryPath is not null) path = entryPath; // Normal Open below still performs the genuine fresh authorized read.
            manualBeforeText = _manualBeforeText; manualDraftText = _manualDraftText; manualBeforeSha256 = _manualBeforeSha256;
            manualAfterSha256 = _manualAfterSha256; manualReviewed = _manualReviewed; manualReviewRevision = _manualReviewRevision;
        }
        try
        {
            if (projectFolder is not null || command is "dev.project-entries-previous" or "dev.project-entries-next")
                return DispatchProjectFolderAsync(projectFolder, command, generation);
            if (command is "dev.close-source-tab" or "dev.toggle-source-tab-pin")
                return DispatchTabPresentationAsync(command, requestedTab, generation);
            if (command == "dev.open-source" && _queueHavenSourceDocument is not null &&
                !StringComparer.Ordinal.Equals(_havenSourceDocumentPath, path))
                return DispatchHavenSourceDocumentAsync(path, generation, cancellationToken);
            if (_manual)
                return DispatchManualAsync(command, path, query, manualBeforeText, manualDraftText, manualBeforeSha256,
                    manualAfterSha256, manualReviewed, manualReviewRevision, saveReviewed, generation,
                    searchOptions, searchGeneration, searchSelection, fileNavigationSelection, buildProblemSelection, searchContinuation, cancellationToken);
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    original.DemandPublication(); cancellationToken.ThrowIfCancellationRequested();
                    var project = await ResolveProjectAsync(original, cancellationToken).ConfigureAwait(false);
                    if (command == "dev.refresh")
                    { await PublishAsync(original, () => { _project = project; _status = "Existing project descriptors refreshed."; }).ConfigureAwait(false); return; }
                    if (command == "dev.tree" && _manualReader is not null)
                    {
                        var read = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader.CaptureProjectViewsAsync(project, cancellationToken))).ConfigureAwait(false);
                        await PublishAsync(original, () => PublishProjectSource(project, read)).ConfigureAwait(false); return;
                    }
                    if (command == "dev.search" && _manualReader is not null)
                    {
                        var results = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader.SearchMatchesAsync(project, query, searchOptions, cancellationToken, searchContinuation))).ConfigureAwait(false);
                        await PublishAsync(original, () => PublishProjectSearch(project, results, searchGeneration)).ConfigureAwait(false); return;
                    }
                    if (command == "dev.revert-pass")
                    {
                        original.DemandPublication();
                        var inverse = InvokeOriginalSource(() => _review!.PrepareRevert(editor!.EditorId, editor.LastAppliedChangeSetId!.Value, editor.DraftRevision));
                        await PublishAsync(original, () => { _editor = inverse; StoreSelectedTab(); _status = "Only the selected pass inverse was staged. Review it before applying."; }).ConfigureAwait(false); return;
                    }
                    var context = await CaptureContextAsync(original, cancellationToken).ConfigureAwait(false);
                    original.DemandPublication(); // Last presentation admission; business token remains explicit thereafter.
                    if (command is "dev.open-source" or "dev.select-source-tab")
                    {
                        // A tab switch performs the same genuine authorized fresh read as Open;
                        // it never discloses a cached document merely from a copied view ID.
                        if (searchSelection is not null) DemandSearchSelection(searchSelection, project);
                        if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                        if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                        var document = await original.AwaitAsync(InvokeOriginalSource(() => _resolveDocument(project, path, cancellationToken))).ConfigureAwait(false);
                        if (!document.Succeeded || document.Value is null) throw new InvalidOperationException(document.Error?.Message ?? "No current registered document identity was resolved.");
                        original.DemandPublication();
                        var preparedReply = await RunTaskSourceAsync(original, project, context,
                            () => _review!.PrepareOpenAsync(project.Reference, context, document.Value, _businessToken), _businessToken).ConfigureAwait(false);
                        var prepared = DemandValue(preparedReply); Exception? openFailure = null;
                        try
                        {
                            if (searchSelection is not null) DemandSearchOpenedContent(searchSelection, project, prepared.Snapshot.OriginalText);
                            if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                            if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                            var published = false;
                            await PublishAsync(original, () =>
                            {
                                original.DemandPublication();
                                if (searchSelection is not null) DemandSearchOpenedContent(searchSelection, project, prepared.Snapshot.OriginalText);
                                if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                                if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                                StoreSelectedTab();
                                var tab = _sourceTabs.SingleOrDefault(item => item.Editor is { } owned && owned.Project == project.Reference &&
                                    owned.Document == prepared.Snapshot.Document);
                                var group = CurrentSourceTab()?.GroupId ?? "default";
                                var preview = tab is null ? FindCleanPreview(group) : null;
                                if (tab is null && _sourceTabs.Count - (preview is null ? 0 : 1) >= DeveloperSourceReviewSession.MaximumOpenDocuments)
                                    throw new InvalidOperationException("Close a saved source tab before opening another document.");
                                if (preview is not null && preview.Editor is null)
                                    throw new InvalidOperationException("The preview has no current original source editor owner.");
                                // All view/query/hash/capacity checks precede enrollment. The owner
                                // atomically exchanges only this exact clean, settled preview.
                                var value = DemandValue(InvokeOriginalSource(() => _review!.AcceptPreparedOpen(prepared, preview?.Editor)));
                                if (tab is null)
                                {
                                    tab = new(value.EditorId, value.Document.RelativePath, value, null) { GroupId = group };
                                    if (preview is not null) _sourceTabs.Remove(preview);
                                    _sourceTabs.Add(tab);
                                }
                                else tab.Editor = value;
                                var previousBuildSelection = _selectedSourceTab == tab.Id ? _editorTextSelection : null;
                                _project = project; SelectTab(tab); published = true;
                                if (searchSelection is not null) NavigateOpenedSearchMatch(searchSelection);
                                _status = searchSelection is null ? "Source opened. Other unsaved drafts are kept."
                                    : $"Opened matched saved source at line {searchSelection.Match.LineNumber}; any existing unsaved draft is preserved and may differ from the saved match.";
                                if (buildProblemSelection is not null) NavigateOpenedBuildProblem(buildProblemSelection, prepared.Snapshot.OriginalText, previousBuildSelection);
                            }).ConfigureAwait(false);
                            if (published) await SaveCleanSessionAsync(original, project, cancellationToken).ConfigureAwait(false);
                            return;
                        }
                        catch (Exception error) { openFailure = error; throw; }
                        finally
                        {
                            try { InvokeOriginalSource(() => { _review!.AbandonPreparedOpen(prepared); return true; }); }
                            catch (Exception cleanup) when (openFailure is not null)
                            { throw new AggregateException("Source open refusal and pending observation cleanup both failed.", openFailure, cleanup); }
                        }
                    }
                    if (command is "dev.preview-edit" or "dev.apply-edit")
                    {
                        var actual = RunTaskSourceAsync(original, project, context, () => command == "dev.preview-edit"
                            ? _review!.PreviewAsync(editor!.EditorId, editor.DraftRevision, context, _businessToken)
                            : _review!.ApplyAsync(editor!.EditorId, pass!.ChangeSetId, editor.DraftRevision, context, _businessToken), _businessToken);
                        var reply = await original.AwaitAsync(actual).ConfigureAwait(false);
                        var value = DemandValue(reply); OriginalSourcePass = value; OriginalDeveloperObservation = value.OriginalObservation;
                        await PublishAsync(original, () => { _pass = value; _editor = _review!.GetSnapshot(editor!.EditorId); StoreSelectedTab(); _status = value.State == DeveloperSourceChangeState.Applied ? "This exact pass was acknowledged. Later repository changes were preserved." : "Exact before/after reviewed. Apply requires this current draft revision."; }).ConfigureAwait(false);
                        if (value.State == DeveloperSourceChangeState.Applied)
                            await SaveCleanSessionAsync(original, project, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    var selectedStage = command == "dev.run-stage" ? DemandSelectedSavedStage(project, stageTask, stage) : null;
                    Task<DeveloperOperationResult<DeveloperActionObservation>> operation = RunTaskSourceAsync(original, project, context, () => command switch
                    {
                        "dev.tree" => _development.ListFilesAsync(project.Reference, context, cancellationToken: _businessToken),
                        "dev.search" => _development.SearchFilesAsync(project.Reference, context, query, cancellationToken: _businessToken),
                        "dev.run-command" => _development.RunTerminalAsync(project.Reference, context, terminal, cancellationToken: _businessToken),
                        "dev.run-tests" => _development.RunTestsAsync(project.Reference, context, test, cancellationToken: _businessToken),
                        "dev.run-stage" => _development.RunInspectedStageAsync(project.Reference, context, stageTask,
                            selectedStage!.TaskRevision, stage, selectedStage.DefinitionHash, _businessToken),
                        "dev.git-status" => _development.GitAsync(project.Reference, context, DeveloperGitOperation.Status, cancellationToken: _businessToken),
                        "dev.git-diff" => _development.GitAsync(project.Reference, context, DeveloperGitOperation.Diff, cancellationToken: _businessToken),
                        "dev.git-branches" => _development.GitAsync(project.Reference, context, DeveloperGitOperation.Branches, cancellationToken: _businessToken),
                        "dev.create-branch" => _development.GitAsync(project.Reference, context, DeveloperGitOperation.CreateBranch, branch, _businessToken),
                        "dev.switch-branch" => _development.GitAsync(project.Reference, context, DeveloperGitOperation.SwitchBranch, branch, _businessToken),
                        _ => throw new InvalidOperationException("Unknown maintained Dev action.")
                    }, _businessToken);
                    var observed = DemandValue(await original.AwaitAsync(operation).ConfigureAwait(false));
                    OriginalDeveloperObservation = observed;
                    var buildProblems = command is "dev.run-command" or "dev.run-tests" or "dev.run-stage"
                        ? await CaptureBuildProblemsAsync(original, project, observed, observed.OriginalProcessResult).ConfigureAwait(false) : null;
                    await PublishAsync(original, () =>
                    {
                        _project = project;
                        if (command == "dev.tree") _files = observed.OriginalToolResult?.Output ?? "No original tree output was returned.";
                        else if (command == "dev.search") _searchResults = observed.OriginalToolResult?.Output ?? "No original search output was returned.";
                        else SetProcessObservation(observed, buildProblems);
                        _status = observed.RequiresOutcomeInspection ? "The original outcome requires inspection; it will not be automatically replayed." : "Original operation recorded in the same task.";
                    }).ConfigureAwait(false);
                }
                catch (Exception error) { original.Retain(error); }
                finally
                {
                    lock (_gate) _pending = false;
                    // Preserve the body's causes if a later notification also fails.
                    if (IsCurrent(generation))
                    {
                        Task? notification = null;
                        try { notification = PublishAsync(original, () => { }); await notification.ConfigureAwait(false); }
                        catch (Exception error) { original.Capture(notification, error); }
                    }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
    private void InvalidateProjectSearch()
    {
        ++_searchGeneration; _structuredSearch = null; _searchMatches.Clear();
        _searchResults = "Search changed. Run Search files to observe current saved source.";
    }
    private void PublishProjectSearch(DeveloperResolvedProject project, DeveloperProjectSearchResult result, long queryGeneration)
    {
        if (_searchGeneration != queryGeneration || !StringComparer.Ordinal.Equals(_searchQuery, result.Query) ||
            result.Options != new DeveloperProjectSearchOptions(_searchUseRegex, _searchMatchCase) ||
            project.Reference != result.Project || _project.Reference != project.Reference)
            throw new InvalidOperationException("The project or search changed while reading. Previous source tabs are preserved; search again.");
        _project = project; _structuredSearch = result; _searchMatches.Clear();
        for (var i = 0; i < result.Matches.Count; i++)
            _searchMatches.Add(result.ObservationId.ToString("D") + ":" + i, result.Matches[i]);
        _searchResults = (result.Matches.Count == 0 ? "No matching saved-source lines." :
            $"Matching lines {result.FirstMatchIndex + 1}–{result.FirstMatchIndex + result.Matches.Count}" +
            (result.HasMore ? "; more results available." : "; end of results.")) +
            $" Read {result.ReadableFiles} text files on this page; {result.SkippedFiles} non-text/unavailable captured files skipped. " +
            (result.Options.UseRegex ? "Per-line regular expression. " : "Literal text. ") + "Open a match to read its current saved source.";
        _status = "Searched saved project files. Your unsaved drafts are preserved.";
    }
    private void DemandSearchSelection(SearchSelection selection, DeveloperResolvedProject project)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_structuredSearch, selection.Observation) || _searchGeneration != selection.Generation ||
                selection.Observation.Project != project.Reference || _project.Reference != project.Reference ||
                !_searchMatches.Values.Any(value => ReferenceEquals(value, selection.Match)))
                throw new InvalidOperationException("This search result is stale. Search again before opening its source.");
        }
    }
    private void DemandSearchOpenedContent(SearchSelection selection, DeveloperResolvedProject project, string text)
    {
        DemandSearchSelection(selection, project);
        if (!StringComparer.Ordinal.Equals(DeveloperManualSourceEditOwner.Sha256(text), selection.Match.ContentSha256))
            throw new InvalidOperationException("The matched saved source changed. Its existing draft is preserved; search again.");
    }

    /// <summary>Normal manual source actions retain the genuine authorized read/edit owners.
    /// Declared process routes are separately admitted before this source dispatcher.</summary>
    private ValueTask DispatchManualAsync(string command, string path, string query,
        string manualBeforeText, string manualDraftText, string manualBeforeSha256, string manualAfterSha256,
        bool manualReviewed, long manualReviewRevision, IReadOnlyList<DeveloperManualSaveRequest>? saveReviewed,
        long generation, DeveloperProjectSearchOptions searchOptions, long searchGeneration,
        SearchSelection? searchSelection, FileNavigationSelection? fileNavigationSelection, BuildProblemSelection? buildProblemSelection,
        DeveloperProjectSearchResult? searchContinuation, CancellationToken cancellationToken)
    {
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = original.CreateOwnedLinkedScope(cancellationToken);
            var token = scope.Token;
            try
            {
                original.DemandPublication(); token.ThrowIfCancellationRequested();
                var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                if (command == "dev.refresh")
                { await PublishAsync(original, () => { _project = project; _status = "Existing project descriptors refreshed."; }).ConfigureAwait(false); return; }
                if (command == "dev.tree")
                {
                    if (_presentOriginalProjectRead is { } presenter &&
                        await original.AwaitAsync(InvokeOriginalSource(() =>
                            _manualReader!.SupportsOriginalDirectoryExplorerAsync(project, token))).ConfigureAwait(false))
                    {
                        await OpenOriginalPagedExplorerAsync(original, project, true, presenter, token).ConfigureAwait(false);
                        return;
                    }
                    var read = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.CaptureProjectViewsAsync(project, Array.Empty<string>(), token, _presentOriginalProjectRead))).ConfigureAwait(false);
                    await PublishAsync(original, () => PublishProjectSource(project, read)).ConfigureAwait(false); return;
                }
                if (command == "dev.search")
                {
                    var results = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.SearchMatchesAsync(project, query,
                        searchOptions, token, searchContinuation, _presentOriginalProjectRead))).ConfigureAwait(false);
                    await PublishAsync(original, () => PublishProjectSearch(project, results, searchGeneration)).ConfigureAwait(false); return;
                }
                if (command is "dev.open-source" or "dev.select-source-tab")
                {
                    if (searchSelection is not null) DemandSearchSelection(searchSelection, project);
                    if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                    if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                    DeveloperProjectViewRead? tree = null;
                    string text;
                    if (_presentOriginalProjectRead is { } filePresenter &&
                        await original.AwaitAsync(InvokeOriginalSource(() =>
                            _manualReader!.SupportsOriginalDirectoryExplorerAsync(project, token))).ConfigureAwait(false))
                    {
                        var selected = await original.AwaitAsync(InvokeOriginalSource(() =>
                            _manualReader!.OpenOriginalSelectedTextAsync(project, path, filePresenter, token))).ConfigureAwait(false);
                        if (selected == null)
                        {
                            await PublishAsync(original, () =>
                            {
                                if (_directoryExplorer == null) _automaticExplorerStatus = "Access declined. Choose Open file to try again.";
                                _status = "File not opened. Your existing drafts are unchanged.";
                            }).ConfigureAwait(false);
                            return;
                        }
                        try
                        {
                            if (selected.RequiresPagedViewer)
                            {
                                if (searchSelection is not null)
                                    throw new InvalidOperationException("This result no longer matches the same saved file. Search again.");
                                await PublishSelectedLargeSourceAsync(original, project, selected, () =>
                                {
                                    if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                                    if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                                }, token).ConfigureAwait(false);
                                return;
                            }
                            text = await original.AwaitAsync(InvokeOriginalSource(() =>
                                selected.ReadCompleteEditorTextAsync(token))).ConfigureAwait(false);
                            if (_queueHavenSourceDocument != null && _directoryExplorer == null &&
                                await original.AwaitAsync(InvokeOriginalSource(() => selected.PrepareExplorerAsync(token))).ConfigureAwait(false))
                            {
                                await PublishAsync(original, () =>
                                {
                                    if (_directoryExplorer != null || _project.Reference != project.Reference ||
                                        _project.Root != project.Root || _project.Repository != project.Repository) return;
                                    _directoryExplorer = selected.TransferExplorer();
                                    _automaticExplorerStatus = null;
                                }).ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            if (!ReferenceEquals(_largeText, selected))
                                await original.AwaitAsync(selected.DisposeAsync().AsTask()).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        tree = _queueHavenSourceDocument is not null && _havenSourceDocumentPath == path &&
                            CurrentProjectSourceObservation() is null && CurrentDirectoryExplorer() is null
                            ? await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.CaptureProjectViewsAsync(
                                project, [path], token, _presentOriginalProjectRead))).ConfigureAwait(false)
                            : null;
                        text = tree is null
                            ? await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.ReadFileAsync(
                                project, path, token, _presentOriginalProjectRead))).ConfigureAwait(false)
                            : tree.Source.Texts[path];
                    }
                    if (_largeText is { } openReadOnly)
                        await original.AwaitAsync(openReadOnly.DisposeAsync().AsTask()).ConfigureAwait(false);
                    if (searchSelection is not null) DemandSearchOpenedContent(searchSelection, project, text);
                    if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                    if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                    var beforeSha = DeveloperManualSourceEditOwner.Sha256(text);
                    await PublishAsync(original, () =>
                    {
                        if (searchSelection is not null) DemandSearchSelection(searchSelection, project);
                        if (fileNavigationSelection is not null) DemandFileNavigationSelection(fileNavigationSelection, project);
                        if (buildProblemSelection is not null) DemandBuildProblemSelection(buildProblemSelection, project);
                        _largeText = null; _largeTextPage = null; _largeSectionDraft = null; _largeTextStatus = "";
                        if (tree is not null) PublishProjectSource(project, tree);
                        StoreSelectedTab();
                        var tab = _sourceTabs.SingleOrDefault(item => StringComparer.Ordinal.Equals(item.Path, path));
                        var refreshedSavedSource = false;
                        if (tab?.Manual is { } retained && !StringComparer.Ordinal.Equals(retained.Baseline, text))
                        {
                            // Compare at publication, after storing the active tab: a draft may
                            // have changed while the original Home read was awaiting approval.
                            if (!StringComparer.Ordinal.Equals(retained.Draft, retained.Baseline))
                            {
                                tab.SavedConflict = new(project.Reference, project.Root.Location, text, beforeSha);
                                tab.Manual = retained with { After = "", AfterSha256 = "", Reviewed = false, ReviewRevision = -1 };
                                _project = project;
                                SelectTab(tab);
                                _workbenchReview = true;
                                _status = "Compare the saved version with your draft. Nothing was changed on disk.";
                                return;
                            }

                            tab.Manual = new(text, text, text, "", beforeSha, "",
                                checked(retained.DraftRevision + 1), -1, false);
                            tab.Pass = null;
                            tab.DraftHistory = null; tab.DraftHistoryBasis = null;
                            tab.CuiAnalysis = null; tab.CuiAnalysisText = null;
                            tab.CuiAnalysisRevision = 0; tab.CuiProblemOffset = 0;
                            refreshedSavedSource = true;
                        }
                        if (tab is null)
                        {
                            var group = CurrentSourceTab()?.GroupId ?? "default";
                            ReplaceCleanPreview(group);
                            if (_sourceTabs.Count >= DeveloperSourceReviewSession.MaximumOpenDocuments)
                                throw new InvalidOperationException("Close a saved source tab before opening another document.");
                            tab = new(Guid.NewGuid(), path, null, new(text, text, text, "", beforeSha, "", 1, -1, false)) { GroupId = group };
                            _sourceTabs.Add(tab);
                        }
                        tab.SavedConflict = null;
                        var previousBuildSelection = _selectedSourceTab == tab.Id ? _editorTextSelection : null;
                        _project = project; SelectTab(tab);
                        if (searchSelection is not null) NavigateOpenedSearchMatch(searchSelection);
                        _status = refreshedSavedSource ? "Reloaded the latest saved file. Other unsaved drafts are kept."
                            : searchSelection is null ? "Source opened. Other unsaved drafts are kept."
                            : $"Opened matched saved source at line {searchSelection.Match.LineNumber}; any existing unsaved draft is preserved and may differ from the saved match.";
                        if (buildProblemSelection is not null) NavigateOpenedBuildProblem(buildProblemSelection, text, previousBuildSelection);
                    }).ConfigureAwait(false);
                    await SaveCleanSessionAsync(original, project, token).ConfigureAwait(false); return;
                }
                if (command == "dev.save-reviewed")
                {
                    var editor = _manualEditor ?? throw new InvalidOperationException("The genuine manual edit owners are not configured.");
                    var requests = saveReviewed ?? throw new InvalidOperationException("No owned dirty-tab snapshot was captured.");
                    original.DemandPublication(); // Last UI admission; accepted business token is unchanged thereafter.
                    var batch = await original.AwaitAsync(InvokeOriginalSource(() => editor.SaveReviewedAsync(project, requests,
                        body => InvokeOriginalSource(() => { body(); return true; }), _businessToken, _presentOriginalProjectRead))).ConfigureAwait(false);
                    // Private custody/reconciliation must survive presentation withdrawal.
                    // PublishAsync alone may skip an inactive view after a real commit.
                    lock (_gate)
                    {
                        _originalManualSaveBatches.RemoveAll(prior => prior.All(value => value.OriginalFailures.Count == 0 &&
                            value.OriginalSources.All(source => source.IsCompletedSuccessfully)));
                        _originalManualSaveBatches.Add(batch); // Failed raw sources survive later user actions.
                        OriginalManualSaveBatch = batch;
                        ReconcileOriginalManualSaves(batch);
                        _saveReviewedStatus = string.Join("\n", batch.Where(value => value.State != DeveloperManualSaveState.Saved)
                            .Select(value => value.Request.RelativePath + " · " + value.Detail));
                        var saved = batch.Count(value => value.State == DeveloperManualSaveState.Saved);
                        var dirty = _sourceTabs.Count(IsTabDirty);
                        if (dirty == 0 && saved == batch.Count) _workbenchReview = false;
                        _status = saved == batch.Count && dirty == 0
                            ? saved == 1 ? "File saved and verified." : $"{saved} files saved and verified."
                            : $"Saved {saved} of {batch.Count} reviewed files · {dirty} unsaved.";
                    }
                    foreach (var failure in batch.SelectMany(value => value.OriginalFailures)) original.Retain(failure);
                    await PublishAsync(original, () => { }).ConfigureAwait(false);
                    // Existing canonical CAS/execution fence remains the sole layout
                    // persistence path and refuses while any live draft is dirty.
                    await SaveCleanSessionAsync(original, project, _businessToken).ConfigureAwait(false);
                    return;
                }
                if (command == "dev.preview-edit")
                {
                    var afterSha = DeveloperManualSourceEditOwner.Sha256(manualDraftText);
                    await PublishAsync(original, () =>
                    {
                        if (_manualDraftText != manualDraftText || _manualBeforeSha256 != manualBeforeSha256 ||
                            CurrentSourceTab()?.Path != path || _sourcePath != path)
                        {
                            _status = "The file changed. Review the current draft again.";
                            return;
                        }
                        _saveReviewedStatus = "";
                        _manualAfterText = manualDraftText; _manualAfterSha256 = afterSha; _manualReviewed = true;
                        // Bind the review to the exact draft revision it observed, so any later
                        // source/file/project/draft/revision change invalidates it.
                        _manualReviewRevision = _manualDraftRevision;
                        StoreSelectedTab();
                        _status = $"Reviewing {path}. Saving still requires approval.";
                    }).ConfigureAwait(false); return;
                }
                if (command == "dev.apply-edit")
                {
                    // Dirty/review correctness: the review is bound to the exact before hash and the
                    // draft revision it observed. Refuse if the file/draft/project changed after review.
                    if (!manualReviewed || manualReviewRevision < 0 || manualReviewRevision != _manualDraftRevision ||
                        !StringComparer.Ordinal.Equals(DeveloperManualSourceEditOwner.Sha256(manualDraftText), manualAfterSha256))
                        throw new InvalidOperationException("The reviewed edit is stale; source or draft changed after review — preview again before applying.");
                    var editor = _manualEditor ?? throw new InvalidOperationException("The genuine manual edit owners are not configured.");
                    var outcome = await original.AwaitAsync(InvokeOriginalSource(() =>
                        editor.ApplyReviewedIfCurrentAsync(project, path, manualBeforeSha256, manualDraftText, token))).ConfigureAwait(false);
                    if (outcome.ConflictingCurrentText is { } fresh)
                    {
                        await PublishAsync(original, () =>
                        {
                            StoreSelectedTab();
                            if (_project.Reference != project.Reference || CurrentSourceTab() is not { Manual: { } live } tab ||
                                !StringComparer.Ordinal.Equals(tab.Path, path)) return;
                            tab.SavedConflict = new(project.Reference, project.Root.Location, fresh, outcome.Sha256);
                            tab.Manual = live with { After = "", AfterSha256 = "", Reviewed = false, ReviewRevision = -1 };
                            SelectTab(tab);
                            _workbenchReview = true;
                            _status = "Another edit was saved first. No write was requested; compare the saved file with your draft.";
                        }).ConfigureAwait(false);
                        return;
                    }
                    var after = outcome.Sha256;
                    // Reopen verification: read the committed inode again through the genuine owner and
                    // confirm the exact reviewed text persisted with the same canonical identities.
                    var reopened = await original.AwaitAsync(InvokeOriginalSource(() => editor.ReadAsync(project, path, token))).ConfigureAwait(false);
                    if (!StringComparer.Ordinal.Equals(reopened.Text, manualDraftText))
                        throw new InvalidOperationException("The applied edit did not persist exactly; reopen verification failed.");
                    await PublishAsync(original, () =>
                    {
                        // Typing can continue while the original write settles. The confirmed
                        // baseline advances, but a newer unsaved draft stays in its own tab.
                        var newerDraft = _manualDraftRevision != manualReviewRevision;
                        var retainedDraft = _manualDraftText;
                        if (CurrentSourceTab() is { } justSaved) justSaved.SavedConflict = null;
                        _manualDraftBaseline = reopened.Text; _manualBeforeText = reopened.Text; _manualBeforeSha256 = after;
                        _manualDraftText = newerDraft ? retainedDraft : reopened.Text;
                        _manualAfterText = ""; _manualAfterSha256 = ""; _manualReviewed = false; _manualDraftRevision++; _manualReviewRevision = -1;
                        StoreSelectedTab();
                        _status = $"Reviewed edit applied and verified (post-write revision {after}); unrelated content preserved.";
                    }).ConfigureAwait(false);
                    await SaveCleanSessionAsync(original, project, token).ConfigureAwait(false); return;
                }
                throw new InvalidOperationException("This operation requires a current authorized Build Task/execution authority; not available in a manual no-AI open.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Expected owned-scope/close cancellation. The outer original Capture
                // still classifies exact token provenance and retains any foreign OCE.
                throw;
            }
            catch (Exception error) { original.Retain(error); }
            finally
            {
                lock (_gate) _pending = false;
                if (IsCurrent(generation))
                {
                    Task? notification = null;
                    try { notification = PublishAsync(original, () => { }); await notification.ConfigureAwait(false); }
                    catch (Exception error) { original.Capture(notification, error); }
                }
                original.ThrowRetained();
            }
        }));
    }

    private DeveloperProjectTreeEntry? FindVisibleProjectEntry(object? parameter)
    {
        if (CurrentDirectoryExplorer() is { } paged)
            return paged.Navigation.Current.Page is { } page && paged.Navigation.Select(page, parameter) is
                { Kind: DeveloperProjectDirectoryMetadataKind.File, RelativePath: { } file }
                ? new(file, false, null) : null;
        return FindVisibleCapturedProjectEntry(parameter);
    }

    private DeveloperProjectTreeEntry? FindVisibleCapturedProjectEntry(object? parameter) =>
        parameter is string entryKey && _projectEntries?.SingleOrDefault(entry => entry.SelectionKey == entryKey) is { } entry &&
        _projectDirectoryEntries.Skip(_projectEntryPage * ProjectExplorerPageSize)
            .Take(ProjectExplorerPageSize).Contains(entry) ? entry : null;

    private IEnumerable<DeveloperProjectTreeEntry> ProjectFolderEntries() => _projectDirectoryEntries;
    // A presentation rule over actual authorized observations: collapse the whole
    // exact root game cache, not arbitrary author directories named bin/obj/temp.
    // Keep the original manifest intact for Find, explicit open and normal folder expansion.
    private static string? IdentifyGeneratedProjectCache(IReadOnlyList<DeveloperProjectTreeEntry> entries)
    {
        const string gameCache = "Intermediate";
        return entries.Any(entry => !entry.IsDirectory && entry.RelativePath == "project.9to1game") &&
            entries.Any(entry => entry.IsDirectory && entry.RelativePath == gameCache)
            ? gameCache : null;
    }

    private bool IsProjectGeneratedCache(string path) => StringComparer.Ordinal.Equals(path, _projectGeneratedCacheRoot);
    private bool IsProjectFolderCollapsed(string path) => IsProjectGeneratedCache(path)
        ? !_projectGeneratedCacheRevealed : _collapsedProjectFolders.Contains(path);

    private void RebuildProjectFolderEntries()
    {
        var byParent = (_projectEntries ?? []).ToLookup(entry => entry.ParentPath, StringComparer.Ordinal);
        var visible = new List<DeveloperProjectTreeEntry>();
        void Visit(string parent)
        {
            foreach (var entry in byParent[parent].OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => IsProjectGeneratedCache(entry.RelativePath))
                .ThenBy(entry => entry.Name, StringComparer.Ordinal))
            {
                visible.Add(entry);
                if (entry.IsDirectory && !IsProjectFolderCollapsed(entry.RelativePath)) Visit(entry.RelativePath);
            }
        }
        Visit("");
        _projectDirectoryEntries = visible;
    }
    private void PublishProjectTree(IReadOnlyList<DeveloperProjectTreeEntry> entries)
    {
        _projectSource = null;
        _fileNavigationObservation = null;
        _fileNavigationStatus = "The file list changed. Find files again.";
        _projectEntries = entries;
        var generatedCache = IdentifyGeneratedProjectCache(entries);
        if (!StringComparer.Ordinal.Equals(_projectGeneratedCacheRoot, generatedCache))
        {
            _projectGeneratedCacheRoot = generatedCache;
            _projectGeneratedCacheRevealed = false;
        }
        _collapsedProjectFolders.RemoveWhere(folder => !entries.Any(entry => entry.IsDirectory && entry.RelativePath == folder));
        _projectEntryPage = 0; RebuildProjectFolderEntries();
        _status = "Project files refreshed.";
    }
    private ValueTask DispatchProjectFolderAsync(string? folder, string command, long generation) =>
        new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            try
            {
                await PublishAsync(original, () =>
                {
                    if (folder is not null)
                    {
                        if (folder.Length != 0 && _projectEntries?.Any(entry => entry.IsDirectory && entry.RelativePath == folder) != true)
                            throw new InvalidOperationException("The project folder is no longer in this captured tree. Refresh project files.");
                        if (folder.Length == 0)
                        {
                            _collapsedProjectFolders.Clear();
                            if (_projectGeneratedCacheRoot is not null) _projectGeneratedCacheRevealed = true;
                        }
                        else if (IsProjectGeneratedCache(folder)) _projectGeneratedCacheRevealed = !_projectGeneratedCacheRevealed;
                        else if (!_collapsedProjectFolders.Add(folder)) _collapsedProjectFolders.Remove(folder);
                        RebuildProjectFolderEntries();
                        _projectEntryPage = Math.Min(_projectEntryPage, Math.Max(0, (_projectDirectoryEntries.Count - 1) / ProjectExplorerPageSize));
                    }
                    else if (command == "dev.project-entries-previous") _projectEntryPage = Math.Max(0, _projectEntryPage - 1);
                    else if (command == "dev.project-entries-next" && ProjectFolderEntries().Count() > (_projectEntryPage + 1) * ProjectExplorerPageSize) _projectEntryPage++;
                    _status = "Browsing the captured project tree; source tabs and drafts remain unchanged.";
                }).ConfigureAwait(false);
            }
            catch (Exception error) { original.Retain(error); }
            finally
            {
                lock (_gate) _pending = false;
                if (IsCurrent(generation))
                    try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                    catch (Exception error) { original.Retain(error); }
                original.ThrowRetained();
            }
        }));

    private SourceTab? CurrentSourceTab() => _sourceTabs.SingleOrDefault(tab => tab.Id == _selectedSourceTab);
    private void ReconcileOriginalManualSaves(IReadOnlyList<DeveloperManualSaveOutcome> batch)
    {
        StoreSelectedTab();
        foreach (var outcome in batch.Where(value => value.State == DeveloperManualSaveState.Saved))
        {
            var request = outcome.Request;
            var tab = _sourceTabs.SingleOrDefault(value => value.Id == request.TabId && StringComparer.Ordinal.Equals(value.Path, request.RelativePath));
            if (tab?.Manual is not { } live || DeveloperManualSourceEditOwner.ReconcileSavedDraft(outcome,
                live.Baseline, live.BeforeSha256, live.Draft, live.DraftRevision) is not { } confirmed) continue;
            // Only actual exact reopened commits advance the baseline. Typing
            // during another file's approval preserves the newer draft verbatim.
            // A verified save may advance the editor revision with identical text.
            // Retain the mounted preview only for the same file and exact unchanged draft.
            if (tab.Id == _selectedSourceTab && confirmed.Baseline == live.Draft && confirmed.Draft == live.Draft &&
                tab.Id == _cuiPreviewTab && tab.Id == _cuiPreviewAttemptTab &&
                _cuiPreviewLastValid is not null && ReferenceEquals(_cuiPreviewLastValid, _cuiPreviewAttempt) &&
                _cuiPreviewDraftRevision == live.DraftRevision && _cuiPreviewAttemptRevision == live.DraftRevision &&
                _cuiPreviewAttemptText == live.Draft && _cuiPreviewText == live.Draft)
            {
                if (CurrentCuiAnalysis() != null) tab.CuiAnalysisRevision = confirmed.DraftRevision;
                _cuiPreviewDraftRevision = _cuiPreviewAttemptRevision = confirmed.DraftRevision;
            }
            tab.SavedConflict = null;
            tab.Manual = live with
            {
                Baseline = confirmed.Baseline, Before = confirmed.Baseline, BeforeSha256 = confirmed.BeforeSha256,
                Draft = confirmed.Draft, DraftRevision = confirmed.DraftRevision,
                After = "", AfterSha256 = "", Reviewed = false, ReviewRevision = -1
            };
        }
        if (CurrentSourceTab() is { } selected)
        {
            var typedPath = _sourcePath;
            SelectTab(selected); _sourcePath = typedPath; // Save never switches the user's current tab or path query.
        }
    }

    private bool HasReviewedDraft(SourceTab tab) =>
        _manual && tab.SavedConflict is null && IsTabDirty(tab) &&
        (tab.Id == _selectedSourceTab
            ? _manualReviewed && _manualReviewRevision == _manualDraftRevision && tab.Path == _sourcePath
            : tab.Manual is { Reviewed: true } state && state.DraftRevision == state.ReviewRevision);

    private bool IsTabDirty(SourceTab tab) => tab.Id == _selectedSourceTab
        ? _manual ? !StringComparer.Ordinal.Equals(_manualDraftText, _manualDraftBaseline) : _editor is { IsDirty: true }
        : tab.Editor?.IsDirty == true || tab.Manual is { } state && !StringComparer.Ordinal.Equals(state.Draft, state.Baseline);
    private void StoreSelectedTab()
    {
        if (CurrentSourceTab() is not { } tab) return;
        tab.Pass = _pass;
        if (_manual) tab.Manual = new(_manualDraftText, _manualDraftBaseline, _manualBeforeText, _manualAfterText,
            _manualBeforeSha256, _manualAfterSha256, _manualDraftRevision, _manualReviewRevision, _manualReviewed);
        else tab.Editor = _editor;
    }
    private void SelectTab(SourceTab tab)
    {
        var sameDocument = _selectedSourceTab == tab.Id;
        var retainedText = sameDocument ? CurrentEditorText() : null;
        // Save/recovery metadata may rebind the current source without changing the
        // user-selected view. Opening a different source retains the explicitly chosen
        // Split editor; other views reveal Code until the user opens Visual or Test again.
        if (!sameDocument && !ShowsEditorSplit) _workbenchPanel = "code";
        _selectedSourceTab = tab.Id; _sourcePath = tab.Path; _pass = tab.Pass;
        _editor = tab.Editor;
        if (tab.Manual is { } state)
        {
            _manualDraftText = state.Draft; _manualDraftBaseline = state.Baseline;
            _manualBeforeText = state.Before; _manualAfterText = state.After;
            _manualBeforeSha256 = state.BeforeSha256; _manualAfterSha256 = state.AfterSha256;
            _manualDraftRevision = state.DraftRevision; _manualReviewRevision = state.ReviewRevision; _manualReviewed = state.Reviewed;
        }
        var unsupportedVisualSplit = ShowsCodeAndVisual && !HasCuiDesignerSource();
        if (unsupportedVisualSplit) _workbenchPanel = "code";
        if (!sameDocument || unsupportedVisualSplit) PlaceOperationLiveTarget();
        if (!sameDocument || !StringComparer.Ordinal.Equals(retainedText, CurrentEditorText()))
        {
            _editorTextSelection = null;
            InvalidateSourceFind();
        }
    }
    private string CurrentEditorText() => _manual ? _manualDraftText : _editor?.DraftText ?? "";

    private void NavigateOpenedSearchMatch(SearchSelection selection)
    {
        var text = CurrentEditorText(); var match = selection.Match;
        // Search observes saved source, while an existing tab may retain a different unsaved draft.
        // Its offsets are usable only for exactly the text that produced that search observation.
        if (match.CharacterOffset < 0 || match.Length < 0 || (long)match.CharacterOffset + match.Length > text.Length ||
            !StringComparer.OrdinalIgnoreCase.Equals(DeveloperManualSourceEditOwner.Sha256(text), match.ContentSha256)) return;
        _editorTextSelection = CuiTextSelection.ForText(checked(++_editorNavigationRequest), text, match.CharacterOffset, match.Length);
    }

    private ValueTask DispatchSourceLocationAsync(CancellationToken token)
    {
        long generation; Guid tabId; string location;
        lock (_gate)
        {
            if (IsActionAvailable("dev.go-to-source-location") != true || CurrentSourceTab() is not { } tab)
                throw new InvalidOperationException("Open a source document before navigating to a line.");
            generation = _generation; tabId = tab.Id; location = _sourceLocation; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    token.ThrowIfCancellationRequested();
                    await PublishAsync(original, () =>
                    {
                        if (CurrentSourceTab()?.Id != tabId) return;
                        var text = CurrentEditorText();
                        if (!DeveloperTextNavigation.TryResolve(text, location, out var offset, token))
                        { _status = "Enter an existing line and optional column, such as 12 or 12:4. The current text and selection were preserved."; return; }
                        InvalidateSourceFind();
                        _editorTextSelection = CuiTextSelection.ForText(checked(++_editorNavigationRequest), text, offset, 0);
                        _status = "Moved to " + location + " in the current source draft.";
                    }).ConfigureAwait(false);
                }
                catch (Exception error) { original.Retain(error); }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }

    private SourceTab? FindCleanPreview(string group) => _sourceTabs.FirstOrDefault(tab =>
        tab.IsPreview && !tab.IsPinned && !IsTabDirty(tab) && StringComparer.Ordinal.Equals(tab.GroupId, group));

    private void ReplaceCleanPreview(string group)
    {
        if (FindCleanPreview(group) is { } preview) CloseTab(preview);
    }
    private void CloseTab(SourceTab tab)
    {
        if (IsTabDirty(tab)) throw new InvalidOperationException("Apply or revert this tab's unsaved draft before closing it.");
        if (tab.Editor is { } snapshot) _review!.CloseEditor(snapshot.EditorId, snapshot.DraftRevision);
        _sourceTabs.Remove(tab);
        if (_selectedSourceTab != tab.Id) return;
        _selectedSourceTab = null; _editor = null; _pass = null; _sourcePath = "";
        _manualDraftText = ""; _manualDraftBaseline = ""; _manualBeforeText = ""; _manualAfterText = "";
        _manualBeforeSha256 = ""; _manualAfterSha256 = ""; _manualReviewed = false; _manualDraftRevision++; _manualReviewRevision = -1;
    }
    private ValueTask DispatchTabPresentationAsync(string command, Guid? requestedTab, long generation) =>
        new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            try
            {
                await PublishAsync(original, () =>
                {
                    StoreSelectedTab();
                    if (command == "dev.toggle-source-tab-pin")
                    {
                        var tab = CurrentSourceTab() ?? throw new InvalidOperationException("Select an open source tab first.");
                        tab.IsPinned = !tab.IsPinned;
                        tab.IsPreview = !tab.IsPinned;
                        _status = tab.IsPinned ? "Source tab pinned." : "Source tab unpinned; unsaved drafts are still protected.";
                    }
                    else
                    {
                        var tab = _sourceTabs.Single(item => item.Id == requestedTab);
                        CloseTab(tab); _status = "Saved tab closed. Select another file to open it.";
                    }
                }).ConfigureAwait(false);
                await SaveCleanSessionAsync(original, _project, _businessToken).ConfigureAwait(false);
            }
            catch (Exception error) { original.Retain(error); }
            finally
            {
                lock (_gate) _pending = false;
                if (IsCurrent(generation))
                    try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                    catch (Exception error) { original.Retain(error); }
                original.ThrowRetained();
            }
        }));

    private async Task RestoreCleanSessionAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, CancellationToken token)
    {
        lock (_gate)
        {
            if (_cleanSessionLoaded || _sourceTabs.Count != 0 || _editorSessionStore is null || _manualReader is null) return;
        }
        var loaded = await original.AwaitAsync(InvokeOriginalSource(() =>
            _manualReader.RestoreCleanEditorSessionAsync(_editorSessionStore, project, token))).ConfigureAwait(false);
        if (!loaded.Succeeded)
        {
            await PublishAsync(original, () =>
            {
                _cleanSessionLoaded = true; _cleanSessionBlocked = true;
                _status = loaded.Error!.Message + " You can still open files and edit. Apply unsaved changes before closing.";
            }).ConfigureAwait(false);
            return;
        }
        if (loaded.Value is not { } restored)
        {
            await PublishAsync(original, () => { _cleanSessionLoaded = true; _cleanSessionGeneration = 0; }).ConfigureAwait(false);
            return;
        }
        var prepared = new List<SourceTab>();
        string? refused = null;
        DeveloperCanonicalActionContext? context = null;
        foreach (var item in restored.Tabs)
        {
            original.DemandPublication();
            if (!_manual) context = await CaptureContextAsync(original, token).ConfigureAwait(false);
            if (_manual)
            {
                prepared.Add(new(Guid.NewGuid(), item.Observation.RelativePath, null,
                    new(item.Text, item.Text, item.Text, "", item.Observation.ContentSha256, "", 1, -1, false))
                { IsPinned = item.Observation.IsPinned, IsPreview = item.Observation.IsPreview, GroupId = item.Observation.GroupId });
                continue;
            }
            // Task-backed restoration re-resolves genuine Files identity and opens through the
            // SAME canonical Task source owner. The manual capture is not a substitute grant.
            var document = await original.AwaitAsync(InvokeOriginalSource(() =>
                _resolveDocument(project, item.Observation.RelativePath, token))).ConfigureAwait(false);
            if (!document.Succeeded || document.Value is null) { refused = document.Error?.Message ?? "A restored canonical document is unavailable."; break; }
            var opened = await RunTaskSourceAsync(original, project, context!,
                () => _review!.OpenAsync(project.Reference, context!, document.Value, _businessToken), _businessToken).ConfigureAwait(false);
            if (!opened.Succeeded || opened.Value is null) { refused = opened.Error?.Message ?? "A restored canonical source read was refused."; break; }
            var editor = opened.Value;
            prepared.Add(new(editor.EditorId, editor.Document.RelativePath, editor, null) { IsPinned = item.Observation.IsPinned, IsPreview = item.Observation.IsPreview, GroupId = item.Observation.GroupId });
            if (!StringComparer.OrdinalIgnoreCase.Equals(editor.OriginalSha256, item.Observation.ContentSha256))
            { refused = "A saved tab changed during its canonical source rebind. The previous session was preserved."; break; }
        }
        if (refused is not null)
        {
            // These are clean, fully awaited products, never dirty user buffers. Release their
            // exact review slots when a later document refuses the all-or-nothing restoration.
            foreach (var tab in prepared)
                if (tab.Editor is { } editor) InvokeOriginalSource(() => { _review!.CloseEditor(editor.EditorId, editor.DraftRevision); return true; });
            await PublishAsync(original, () =>
            {
                _cleanSessionLoaded = true; _cleanSessionBlocked = true; _status = refused + " Open project files explicitly.";
            }).ConfigureAwait(false);
            return;
        }
        await PublishAsync(original, () =>
        {
            if (_sourceTabs.Count != 0) throw new InvalidOperationException("Live source tabs appeared during restoration; they were preserved.");
            _sourceTabs.AddRange(prepared);
            if (prepared.SingleOrDefault(tab => StringComparer.Ordinal.Equals(tab.Path, restored.Session.SelectedRelativePath)) is { } selected)
                SelectTab(selected);
            _cleanSessionGeneration = restored.Session.Generation; _cleanSessionLoaded = true;
            _status = $"Restored {prepared.Count} clean source tabs. Apply unsaved changes before closing.";
        }).ConfigureAwait(false);
    }

    private async Task SaveCleanSessionAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, CancellationToken token)
    {
        if (_queueHavenSourceDocument is not null) return;
        // Coalesce the same current tab payload after open/pin/close/apply. Its driver
        // waits for this command fence, so the two canonical metadata writes cannot race.
        ScheduleManualRecoverySave(); ScheduleTaskRecoverySave();
        IReadOnlyList<DeveloperCleanEditorTab>? tabs = null;
        string? selected = null; long expected = 0;
        await PublishAsync(original, () =>
        {
            // Task-backed source observations may retain execution bindings. They can restore
            // through fresh owners, but session writes require a future source-issued rebind.
            if (!_manual || !_cleanSessionLoaded || _cleanSessionBlocked || _editorSessionStore is null || _manualReader is null) return;
            StoreSelectedTab();
            // Persist no dirty payload, and do not replace the previous restart state while
            // live drafts exist. Normal close still refuses through HasUnsavedWork.
            if (_sourceTabs.Any(IsTabDirty)) return;
            tabs = Array.AsReadOnly(_sourceTabs.Select(tab => new DeveloperCleanEditorTab(tab.Path,
                tab.Manual?.BeforeSha256 ?? tab.Editor!.OriginalSha256, tab.IsPinned, tab.IsPreview, tab.GroupId)).ToArray());
            selected = CurrentSourceTab()?.Path; expected = _cleanSessionGeneration;
        }).ConfigureAwait(false);
        if (tabs is null || !original.IsPublicationCurrent) return;
        var saved = await original.AwaitAsync(InvokeOriginalSource(() =>
            _manualReader!.SaveCleanEditorSessionAsync(_editorSessionStore!, _editorSessionExecution, project, expected, tabs, selected, token))).ConfigureAwait(false);
        // A completed physical metadata update remains recorded even if the visible page was
        // withdrawn. This is private owner state, not publication to an inactive presentation.
        if (saved.Succeeded)
        { lock (_gate) _cleanSessionGeneration = saved.Value!.Generation; }
        else await PublishAsync(original, () =>
        {
            _cleanSessionBlocked = true;
            _status += " Tab layout was not saved: " + saved.Error!.Message;
        }).ConfigureAwait(false);
    }

    private async Task<DeveloperResolvedProject> ResolveProjectAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var value = DemandValue(await original.AwaitAsync(InvokeOriginalSource(() => _development.ResolveAsync(_project.Reference, token))).ConfigureAwait(false));
        if (value.Reference != _project.Reference) throw new InvalidDataException("A different project revision was returned.");
        return value;
    }
    private async Task<DeveloperCanonicalActionContext> CaptureContextAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var before = await original.AwaitAsync(InvokeOriginalSource(() => _canonical.GetAsync(_taskId, token))).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original task is missing.");
        DemandSameContext(before);
        var attemptId = before.Attempts.LastOrDefault()?.Id ?? throw new InvalidOperationException("No actual task attempt is issued.");
        var admission = await original.AwaitAsync(InvokeOriginalSource(() => _canonical.GetIssuedAttemptAsync(_taskId, _runId, attemptId, token))).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The actual task attempt issuer is unavailable.");
        await original.AwaitAsync(InvokeOriginalSource(() => admission.Lease.RevalidateAsync(token).AsTask())).ConfigureAwait(false);
        var current = await original.AwaitAsync(InvokeOriginalSource(() => _canonical.GetAsync(_taskId, token))).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The original task was withdrawn.");
        DemandSameContext(current);
        if (current.PersistenceRevision != before.PersistenceRevision || current.Attempts.LastOrDefault()?.Id != attemptId)
            throw new InvalidOperationException("The task revision changed during command admission. Refresh its current observation.");
        await original.AwaitAsync(InvokeOriginalSource(() => admission.Lease.RevalidateAsync(token).AsTask())).ConfigureAwait(false);
        return new(_taskId, _runId, _contextId, attemptId, current.PersistenceRevision, Guid.NewGuid());
    }
    private void DemandSameContext(TaskExecutionSnapshot snapshot)
    {
        if (snapshot.TaskId != _taskId || snapshot.ExecutionId != _runId || snapshot.ContextId != _contextId)
            throw new InvalidDataException("The original Task/Run/context was replaced; this view cannot open its replacement implicitly.");
    }
    private static T DemandValue<T>(DeveloperOperationResult<T> result) where T : class => result.Succeeded && result.Value is { } value
        ? value : throw new InvalidOperationException(result.Error?.Message ?? "No original Dev result was returned.");
    private void SetProcessObservation(DeveloperActionObservation observed, BuildProblemObservation? buildProblems = null)
    {
        _buildProblems = buildProblems;
        if (observed.OriginalProcessResult is not { } process)
        { _processStatus = "No original process result is available; no build or test success was inferred."; _processOutput = observed.OriginalToolResult?.Output ?? ""; return; }
        _processStatus = process.TimedOut ? "Original process timed out; outcome remains unresolved." : process.ExitCode == 0 ? "Original process exited 0." : $"Original process exited {process.ExitCode}; command/test failed.";
        _processOutput = process.StandardOutput + (string.IsNullOrEmpty(process.StandardError) ? "" : "\n[standard error]\n" + process.StandardError);
    }
    private Task PublishAsync(DesktopOriginalWorkLifetime.Original original, Action publication)
    {
        if (!original.IsPublicationCurrent) return Task.CompletedTask; // Actual observation already retained; presentation was withdrawn.
        var actual = Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent) return;
            InvokeOriginalSource(() => { lock (_gate) publication(); return true; });
            NotifyOriginal(original);
        }).GetTask();
        return original.AwaitAsync(actual);
    }
    // Borrow only the existing bounded native text decoration. CUI still binds the same
    // TextBox selection and draft, and the workbench remains the only source/edit owner.
    private void RegisterCodePresentation()
    {
        _controls.ObserveAuthoredControl<TextBox>("dev-code-editor", input =>
        {
            _codeInput = input;
            CuiPropertyPresentation.Set(input, nameof(TextBox.IsUndoEnabled), false, CuiPropertyLevel.Instance, "Document history");
            _presentationCodeEditor = new GamesCodeEditor(input);
            UpdatePresentationCodeLanguage();
        });
        _controls.ObserveAuthoredControl<TextBox>("dev-code-split", input =>
        {
            _splitCodeInput = input;
            CuiPropertyPresentation.Set(input, nameof(TextBox.IsUndoEnabled), false, CuiPropertyLevel.Instance, "Document history");
            _splitPresentation = new GamesCodeEditor(input);
            UpdatePresentationCodeLanguage();
        });
    }

    private void UpdatePresentationCodeLanguage()
    {
        if (_presentationCodeEditor is not { } editor || !Dispatcher.UIThread.CheckAccess()) return;
        string? path; lock (_gate) path = CurrentSourceTab()?.Path;
        var source = path?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true ? path : null;
        editor.SetLanguage(source);
        _splitPresentation?.SetLanguage(source);
    }

    private void NotifyOriginal(DesktopOriginalWorkLifetime.Original original)
    {
        if (original.IsPublicationCurrent)
        {
            UpdatePresentationCodeLanguage();
            RefreshCuiLiveReload();
            RefreshCuiResizeHandle();
            NotifyAnnotationChanged();
#if HAVEN_OPERATION_LIVE
            RefreshSavedLandingAuthoringSelection();
#endif
        }
        foreach (var callback in PropertyChanged?.GetInvocationList() ?? [])
        {
            if (!original.IsPublicationCurrent) break;
            try { InvokeOriginalSource(() => { ((PropertyChangedEventHandler)callback)(this, new(null)); return true; }); }
            catch (Exception error) { original.Retain(error); }
            if (!original.IsPublicationCurrent) break;
        }
        original.ThrowRetained();
    }
    private T InvokeOriginalSource<T>(Func<T> callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { return callback(); }
        catch (OperationCanceledException original) { throw new AggregateException("An actual synchronous Dev callback returned no canceled original Task.", original); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }
    public void DemandExternalOriginalRetirementJoin()
    {
        if (_sourceCallbacks?.Any(value => ReferenceEquals(value, this)) == true)
            throw new InvalidOperationException("An actual Dev page callback cannot join its encompassing close.");
        _work.DemandExternalClose(); _review?.DemandExternalOriginalRetirementJoin(); _development.DemandExternalOriginalRetirementJoin();
        _demandOriginalDocumentSourceJoin(); // Pure actual Files resolver guard; never global source retirement.
        _readinessChildGuard?.DemandExternalOriginalRetirementJoin();
        _taskRecoveryOwner?.DemandExternalOriginalJoin();
        _manualProcessOwner?.DemandExternalOriginalJoin();
    }
    public void RequestRetirement() => _work.RequestRetirement();
    public Task CloseAndDrainAsync() { DemandExternalOriginalRetirementJoin(); return _work.CloseAndDrainAsync(); }
    private Task StopOriginalPresentationAsync()
    {
        WithdrawPublication();
        StopCuiLiveReload();
        // These are presentation owners only; no global Dev/canonical retirement or token cancellation.
        var errors = new List<Exception>();
        if (_review is not null) try { _review.RequestRetirement(); } catch (Exception error) { errors.Add(error); }
        try { InvokeOriginalSource(() => { _readinessChild?.RequestRetirement(); return true; }); } catch (Exception error) { errors.Add(error); }
        if (_unresolvedReadinessChild is not null)
            errors.Add(new InvalidOperationException("An acquired readiness child has no validated original retirement port; teardown remains unresolved."));
        if (errors.Count != 0) throw new AggregateException("Dev presentation stop did not acknowledge all original owners.", errors);
        return Task.CompletedTask;
    }
    private async Task DetachOriginalPresentationAsync()
    {
        var errors = new List<Exception>();
        if (_largeText is { } selected)
            try { await selected.DisposeAsync().ConfigureAwait(false); _largeText = null; _largeTextPage = null; }
            catch (Exception error) { errors.Add(error); }
        if (_directoryExplorer is { } directory)
            try { await directory.DisposeAsync().ConfigureAwait(false); _directoryExplorer = null; }
            catch (Exception error) { errors.Add(error); }
        try { await CloseDebuggerAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try { await CloseAutonomousEngineAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try { await CloseCuiPreviewScenesAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        // Acquired business originals settled before this cleanup callback. Join the SAME
        // readiness and review children independently BEFORE the host/dispatcher resources.
        try { if (_review is not null) _reviewClose ??= _review.CloseAndDrainAsync(); } catch (Exception error) { errors.Add(error); }
        try { if (_readinessChild is not null) _readinessChildClose ??= _readinessChild.CloseAndDrainAsync(); }
        catch (Exception error) { errors.Add(error); }
        foreach (var actual in new[] { _reviewClose, _readinessChildClose }.Where(value => value is not null))
            try { await actual!.ConfigureAwait(false); }
            catch (Exception error) { foreach (var cause in actual!.Exception?.InnerExceptions ?? new[] { error }.AsEnumerable()) if (!errors.Any(value => ReferenceEquals(value, cause))) errors.Add(cause); }
        if (_taskRecoveryOwner is not null)
        {
            Task? close = null;
            try { close = _taskRecoveryOwner.CloseAndDrainAsync(); } catch (Exception error) { errors.Add(error); }
            if (close is not null) try { await close.ConfigureAwait(false); } catch (Exception error) { errors.Add(close.Exception ?? error); }
        }
        if (_unresolvedReadinessChild is not null) errors.Add(new InvalidOperationException("The original readiness child cannot certify its own terminal cleanup."));
        if (errors.Count != 0) throw new AggregateException("Dev child originals did not drain cleanly; the actual host is retained.", errors);
        // Restore borrowed tool bodies before the owning scene retires, including detached tools.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_workspaceControl is not null) ExitWorkspace(notify: false);
        }).GetTask().ConfigureAwait(false);
        try { _hostClose ??= _host.CloseOriginalAsync(); } catch (Exception error) { errors.Add(error); }
        if (_hostClose is not null)
            try { await _hostClose.ConfigureAwait(false); }
            catch (Exception error) { foreach (var cause in _hostClose.Exception?.InnerExceptions ?? new[] { error }.AsEnumerable()) if (!errors.Any(value => ReferenceEquals(value, cause))) errors.Add(cause); }
        try
        {
            if (_aiBarBridge is { } binding)
            {
                binding.PropertyChanged -= RefreshAiBar;
                binding.Dispose();
                _aiBarBridge = null;
            }
        }
        catch (Exception error) { errors.Add(error); }
        if (_aiComposer is { } composer)
        {
            try
            {
                var close = await Dispatcher.UIThread.InvokeAsync<Task>(composer.CloseAsync).GetTask().ConfigureAwait(false);
                await close.ConfigureAwait(false);
            }
            catch (Exception error) { errors.Add(error); }
        }
        try { _aiBarClose ??= _aiBarHost?.CloseOriginalAsync(); } catch (Exception error) { errors.Add(error); }
        if (_aiBarClose is not null)
            try { await _aiBarClose.ConfigureAwait(false); }
            catch (Exception error) { foreach (var cause in _aiBarClose.Exception?.InnerExceptions ?? new[] { error }.AsEnumerable()) if (!errors.Any(value => ReferenceEquals(value, cause))) errors.Add(cause); }
        if (errors.Count != 0) throw new AggregateException("Dev presentation originals did not drain cleanly.", errors);
        _detachOriginalDispatcher = InvokeOriginalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            InvokeOriginalSource(() => { if (ReferenceEquals(Content, _host) || ReferenceEquals(Content, _aiBarWrapper)) Content = null; _aiBarWrapper?.Dispose(); return true; })).GetTask());
        try { await _detachOriginalDispatcher.ConfigureAwait(false); }
        catch when (_detachOriginalDispatcher.IsFaulted) { throw _detachOriginalDispatcher.Exception!; }
    }
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
}
