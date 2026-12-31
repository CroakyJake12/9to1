using System.Text.Json;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Avalonia.Threading;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;
using HavenOS.Home.PermissionsTrustNotifications;
using HomePermissionTrustService = HavenOS.Home.PermissionsTrustNotifications.HomePermissionTrustService;

namespace HavenOS.Apps.Canvas;

/// <summary>ONE canonical Canvas CUI content owner, borrowed by native window and Haven tab adapters.</summary>
public sealed partial class CanvasHostSurface : ContentControl
{
    private readonly IServiceProvider _services;
    private readonly CancellationTokenSource _lifetime;
    private readonly CanvasOriginalWorkOwner _originalWork = new();
    private readonly Func<NativeFilesWorkspace, HomeResourceExecutionCapability, Func<bool>, CancellationToken, ValueTask<HomeClaimedResourceCommitFence>>? _captureHomeFence;
    private readonly CuiViewModel _model = new();
    private readonly CuiSceneHost _shell;
    private readonly ContentControl _content = new();
    private readonly HomeApprovalCuiSurface _approvals;
    private NativeFilesWorkspace? _workspace;
    private NativeFilesWorkspaceConfiguration? _configuration;
    private string? _pendingOwnership;
    private bool _requestUncertain;
    private HostedItemMetadata[] _documents = [];
    private int _selected;
    private string? _nextPage;
    private string _listedQuery = "";
    // Observe the authored CUI surfaces for native capture/currentness only. Navigation state
    // and every transition remain the CUI document's local variables and guarded Set actions.
    private Control? _launchSurface, _workspaceSurface;
    private CanvasLaunchRow[] _launchRows = [];
    private CanvasFilesArtifactBridge? _files;
    private CanvasHomeCreateOperation? _create;
    private CanvasHomeStrokeOperation? _stroke;
    private CanvasFilesOpenResult? _opened;
    private HostedItemId? _openedFile;
    private IDisposable? _view;
    private string? _pendingRequest;
    private string? _pendingBeginAudit;
    private JsonElement _pendingArguments;
    private Func<HomeResourceExecutionCapability, CancellationToken, Task<OwnerCommit>>? _pendingExecute;
    private IDisposable? _pendingDisposable;
    private sealed record OwnerCommit(CanvasFilesOpenResult Opened, HostedItemId FileId);
    private sealed record PendingAudit(HomeResourceExecutionCapability Capability, HomeExecutionOutcome Outcome);
    private PendingAudit? _pendingAudit;
    private CanvasOriginalFilesCommit? _retainedOriginalCommit;
    public CanvasOriginalFilesCommit? OriginalFilesAcknowledgement => _retainedOriginalCommit is { } original
        ? new(original.FileId, CanvasArtifactCodec.Deserialize(CanvasArtifactCodec.Serialize(original.Artifact)), original.Revision) : null;
    private volatile bool _busy, _ready, _closed;
    private Task? _initialization;
    private Task<CuiSceneAvailability>? _sceneInitialization;
    private readonly Action<Action>? _originalHostCallback;
    private readonly CuiThemePreferenceContext? _themePreference;
    private readonly object _sourceGate = new();
    private readonly List<Task> _sourceTasks = [];
    private Task<ClosePreparation?>? _preparation;
    private volatile ClosePreparation? _preparedClose;
    private bool _preparing;
    public Task Initialization => _initialization ?? Task.CompletedTask;
    public bool IsAlive => !_closed && !_lifetime.IsCancellationRequested && OriginalCloseTask is null;

    internal CanvasHostSurface(IServiceProvider services, CancellationToken originalProcess,
        Func<NativeFilesWorkspace, HomeResourceExecutionCapability, Func<bool>, CancellationToken, ValueTask<HomeClaimedResourceCommitFence>>? captureHomeFence,
        Action<Action>? originalHostCallback = null, CuiThemePreferenceContext? themePreference = null,
        CancellationToken originalPresentationLifetime = default)
    {
        _services = services; _captureHomeFence = captureHomeFence;
        _originalHostCallback = originalHostCallback; _themePreference = themePreference;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(originalProcess, originalPresentationLifetime);
        _approvals = new(Get<HomeCoreRuntime>(), Get<HomeLocalProfileIdentity>(), Get<HomePermissionTrustService>())
        { ThemePreference = _themePreference, FocusedReviewOnly = true };
        _approvals.DemandExternalOriginalRetirementJoin();
        var controls = new CuiControlRegistry();
        NineToOne.Web.BrowserCanonicalIcons.Register(controls);
        controls.BindAuthoredControl("canvas-native-content", _ => _content);
        controls.BindAuthoredControl("canvas-import-preview", _ => _importPreview);
        controls.BindAuthoredControl("canvas-home-approvals", _ => _approvals);
        _shell = new(controls, IsSettledNoEffectActionFailure);
        _model.Set("NewName", "Untitled canvas");
        _model.Set("PdfRange", "");
        _model.Set("PdfBorders", true);
        _model.Set("PdfBorderColour", "#63778E");
        _model.Set("SearchQuery", "");
        Content = _shell;
        AddHandler(KeyDownEvent, OnCanvasKey, RoutingStrategies.Tunnel);
        SetCanvasWidth(1120);
        SizeChanged += (_, args) => { if (!_closed && args.WidthChanged) SetCanvasWidth(args.NewSize.Width); };
    }
    private double _hostWidth;
    private void SetCanvasWidth(double width)
    {
        if (!double.IsFinite(width) || width < 1) return;
        _hostWidth = width;
        _model.Set("TitleRoom", Math.Clamp(width * .32, 70, 270));
        _model.Set("ShowDraftCount", width >= 680 && _view is CanvasNativeCuiSurface { PendingStrokes: > 0 } &&
            _pendingRequest is null && _pendingBeginAudit is null && _pendingAudit is null);
        _model.Set("ReviewWidth", Math.Clamp(width * .40, 285, 360));
    }

    /// <summary>The tab host calls this only when its selected document changes.
    /// A user's existing focus in a field or an approval always takes priority.</summary>
    public void RestoreDocumentFocus()
    {
        if (!IsAlive || _closed || _busy || _preparing || _preparedClose is not null || _requestUncertain ||
            _pendingRequest is not null || _pendingAudit is not null || _pendingBeginAudit is not null ||
            _pendingOwnership is not null || _embeddedTarget is not null || _embeddedChooser ||
            !EditorViewActive() || !this.IsAttachedToVisualTree() || _view is not CanvasNativeCuiSurface editor ||
            TopLevel.GetTopLevel(this) is not Window { IsActive: true }) return;
        editor.FocusDrawing();
    }

    private void OnCanvasKey(object? sender, KeyEventArgs args)
    {
        if (!args.Handled && args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None &&
            !_closed && !_preparing && _preparedClose is null && _launchSurface?.IsEffectivelyVisible == true)
        {
            if (_importPreparation is { Loading: true }) { StopPreparingImport(); args.Handled = true; return; }
            if (!_busy && ImportReviewAvailable)
            {
                args.Handled = true;
                var close = DispatchAsync("canvas.host.cancelImport", null, _lifetime.Token);
                if (!close.IsCompletedSuccessfully) _ = ObserveStatusOriginalAsync(close.AsTask());
                return;
            }
        }
        if (args.Handled || !EditorViewActive() || _busy || _closed || _preparing ||
            _preparedClose is not null || _requestUncertain || _pendingRequest is not null ||
            _pendingAudit is not null || _pendingBeginAudit is not null ||
            _view is not CanvasNativeCuiSurface { IsDrawing: false } editor) return;
        var command = args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (command && args.Key == Key.S && editor.StageInkForSave && editor.PendingStrokes > 0)
        {
            args.Handled = true;
            var save = DispatchAsync("canvas.host.save", null, _lifetime.Token);
            if (!save.IsCompletedSuccessfully) _ = ObserveStatusOriginalAsync(save.AsTask());
            return;
        }
        if (editor.HandleWorkKey(args)) { args.Handled = true; return; }
        if (args.KeyModifiers == KeyModifiers.None && (args.Key == Key.Escape || args.Key == Key.Enter && args.Source is TextBox) &&
            editor.UseInstrumentKey(args.Key)) { args.Handled = true; return; }
        if (args.Source is TextBox || args.Source is Control child && child.FindAncestorOfType<TextBox>() is not null) return;
        if (args.KeyModifiers == KeyModifiers.None && args.Key is Key.P or Key.H or Key.V or Key.E or Key.I or Key.T)
            args.Handled = editor.UseShortcut(args.Key.ToString());
        if (command && args.Key is Key.Z or Key.Y)
            args.Handled = editor.TryDraftHistory(args.Key == Key.Z);
    }

    public sealed record DocumentLocation(Guid StoreId, Guid FileId, string Title);
    private (Guid StoreId, HostedItemId FileId)? _requestedDocument;
    public DocumentLocation? CurrentDocument { get; private set; }
    public event EventHandler? CurrentDocumentChanged;
    public Func<bool>? RequestAsk { get; set; }

    // A location is only a request to read through Canvas's own file bridge.
    // The Files tab lends no credentials, selection or writer to the destination.
    public Task InitializeFromFilesAsync(Guid storeId, Guid fileId, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_initialization is not null || _embeddedChooser || _embeddedTarget is not null || _closed ||
            storeId == Guid.Empty || fileId == Guid.Empty)
            throw new InvalidOperationException("Open a saved drawing in a new Canvas tab.");
        _requestedDocument = (storeId, new HostedItemId(fileId));
        return InitializeAsync(token);
    }

    private void PublishLocation()
    {
        if (_closed || _embeddedTarget is not null || _embeddedChooser) return;
        var location = _workspaceSurface?.IsVisible == true && _opened is { } opened &&
            _openedFile is { } file && HasRetainedCanvas() && ReferenceEquals(_content.Content, _view)
            ? new DocumentLocation(opened.StoreId, file.Value, opened.Artifact.DisplayName)
            : null;
        if (location == CurrentDocument) return;
        CurrentDocument = location;
        Original(() => { CurrentDocumentChanged?.Invoke(this, EventArgs.Empty); return true; });
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_closed, this);
        return _initialization ??= _originalWork.RunOriginalAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken, _lifetime.Token);
            await InitializeCoreAsync(linked.Token);
        }, _lifetime.Token);
    }
    public Task RefreshOnActivationAsync(CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_closed && ImportReviewAvailable && _importPreparation is { } preparation)
            return RefreshImportOnActivationAsync(preparation, cancellationToken);
        if (_closed || _view is not CanvasNativeCuiSurface surface || !EditorViewActive()) return Task.CompletedTask;
        return _originalWork.RunOriginalAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
            if (!await Original(() => surface.RefreshAsync(linked.Token)))
            {
                await _originalWork.ObserveOriginalAsync(Original(surface.CloseAndDrainAsync));
                _view = null; _content.Content = null; _opened = null; _openedFile = null;
                RefreshBindings();
            }
        }, _lifetime.Token);
    }
    internal Task ObserveStatusOriginalAsync(Task actual) => ObserveStatusAsync(actual);
    internal void PresentCloseFailure(Exception error)
    { SetStatus("Canvas close needs recovery: " + error.Message); }
    internal bool RetainKnownNoEffectWindowClose(Task actual, Exception error)
    {
        if (!CanCompleteKnownNoEffectClose(actual, error)) return false;
        RecoveredNoEffectCloseFailure = error; return true;
    }
    /// <summary>External native-host retirement only. A private preparation freezes new
    /// document mutation admission; it neither grants permission nor changes authored view state.</summary>
    public Task<ClosePreparation?> PrepareCloseAsync(CancellationToken cancellationToken = default)
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        Dispatcher.UIThread.VerifyAccess();
        if (_closed) return Task.FromResult<ClosePreparation?>(null);
        if (_preparedClose is { IsCurrent: true } prepared) return Task.FromResult<ClosePreparation?>(prepared);
        if (_preparation is { IsCompletedSuccessfully: false }) return _preparation;
        _preparing = true; RefreshBindings();
        try { return _preparation = _originalWork.RunOriginalAsync(PrepareOriginalCloseAsync, cancellationToken); }
        catch { _preparing = false; RefreshBindings(); throw; }
    }
    private async Task<ClosePreparation?> PrepareOriginalCloseAsync(CancellationToken token)
    {
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        try
        {
            if (_initialization is null || _sceneInitialization is null) return null;
            await _originalWork.ObserveOriginalAsync(_initialization);
            await _originalWork.ObserveOriginalAsync(Original(() => _shell.CaptureOriginalActionSettlement(_sceneInitialization)));
            token.ThrowIfCancellationRequested();
            if (_closed || _busy || _requestUncertain || _pendingRequest is not null || _pendingOwnership is not null ||
                _pendingAudit is not null || _pendingBeginAudit is not null || _pendingExecute is not null || _pendingDisposable is not null ||
                _importPreparation is not null)
                return null;
            if (_view is CanvasNativeCuiSurface { PendingStrokes: > 0 } or CanvasNativeCuiSurface { IsDrawing: true })
            {
                SetStatus("Save your strokes or undo them before closing this drawing.");
                return null;
            }
            return _preparedClose = new ClosePreparation(this);
        }
        finally { _preparing = false; RefreshBindings(); }
    }
    public sealed class ClosePreparation
    {
        private readonly CanvasHostSurface _owner;
        private bool _accepted, _aborted;
        private Task? _abort;
        internal ClosePreparation(CanvasHostSurface owner) => _owner = owner;
        public bool IsCurrent => !_accepted && !_aborted && _owner.IsAlive && ReferenceEquals(_owner._preparedClose, this);
        public Task AbortAsync()
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(_owner);
            Dispatcher.UIThread.VerifyAccess();
            if (_abort is not null) return _abort;
            if (_accepted) return Task.FromException(new InvalidOperationException("An accepted Canvas close cannot be reversed."));
            if (!IsCurrent) return Task.FromException(new InvalidOperationException("The original Canvas preparation is no longer current."));
            return _abort = _owner._originalWork.RunOriginalAsync(_ =>
            {
                _owner._preparedClose = null; _aborted = true;
                _owner.Original(() => { _owner.RefreshBindings(); return true; });
                return Task.CompletedTask;
            });
        }
        public Task BeginClose()
        {
            CloudflareOriginalExecutionGuard.DemandExternalJoin(_owner);
            Dispatcher.UIThread.VerifyAccess();
            if (_accepted) return _owner.OriginalCloseTask ?? throw new InvalidOperationException("The accepted Canvas close is absent.");
            if (!IsCurrent) throw new InvalidOperationException("The original Canvas preparation is no longer current.");
            _accepted = true;
            return _owner.CloseAndDrainAsync();
        }
    }
    /// <summary>Finite native-host source scope, including real lifetime cancellation callbacks.
    /// This provides a join guard only, never action or resource authority.</summary>
    public void RunOriginalHostSource(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Original(() => { callback(); return true; });
    }
    private T Original<T>(Func<T> callback)
    {
        T result = default!; var invoked = false;
        void Invoke()
        {
            if (invoked) throw new InvalidOperationException("A Canvas source callback must be invoked exactly once.");
            invoked = true; result = CloudflareOriginalExecutionGuard.InvokeOriginal(this, callback);
            // Capture a returned original before a containing finite scope can fail.
            if (result is Task actual) RetainOriginalSource(actual);
        }
        if (_originalHostCallback is { } host) host(Invoke); else Invoke();
        if (!invoked) throw new InvalidOperationException("The actual Canvas host did not invoke its source callback.");
        return result;
    }
    private void RetainOriginalSource(Task actual)
    {
        if (ReferenceEquals(actual, _originalWork.OriginalCloseTask)) return;
        lock (_sourceGate)
        {
            _sourceTasks.RemoveAll(task => task.IsCompletedSuccessfully);
            if (!_sourceTasks.Any(task => ReferenceEquals(task, actual))) _sourceTasks.Add(actual);
        }
    }
    private ValueTask<AuthenticatedResourceActor?> ObserveOriginalActorAsync(HomeLocalProfileIdentity profiles, CancellationToken token)
        => Original(() => profiles.GetCurrentAsync(RunOriginalHostSource, RetainOriginalSource, token));
    private ValueTask Original(Func<ValueTask> callback) => new(Original(() => callback().AsTask()));
    private ValueTask<T> Original<T>(Func<ValueTask<T>> callback) => new(Original(() => callback().AsTask()));
    private T Get<T>() where T : notnull => Original(() => _services.GetRequiredService<T>());
    // The platform picker belongs to the actual attached native top-level or a supplied OS adapter.
    private IStorageProvider NativePicker => Original(() => _services.GetService<IStorageProvider>())
        ?? TopLevel.GetTopLevel(this)?.StorageProvider
        ?? throw new InvalidOperationException("Canvas has no attached native picker.");
    private bool WriteAvailable() => !_closed && _preparedClose is null && _ready && _workspace is not null &&
        (_embeddedTarget is null || _embeddedMutationsAllowed);
    private bool HasRetainedCanvas() => _view is CanvasNativeCuiSurface { OriginalCloseTask: null } && _opened is not null && _openedFile is not null;
    private bool EditorViewActive() => !_closed && _workspaceSurface?.IsEffectivelyVisible == true &&
        HasRetainedCanvas() && ReferenceEquals(_content.Content, _view);
    private Control FindAuthoredSurface(string id) => AuthoredTree(_shell).Single(control => CuiRuntimeIdentity.GetStableId(control) == "id:" + id);
    private static IEnumerable<Control> AuthoredTree(Control root)
    {
        yield return root;
        // Embedded content initializes before attachment creates native visual presenters.
        IEnumerable<Control> children = root switch
        {
            CuiContainerControl container => container.AuthoredChildren,
            ContentControl { Content: Control content } => [content],
            _ => root.GetVisualChildren().OfType<Control>()
        };
        foreach (var child in children)
            foreach (var descendant in AuthoredTree(child)) yield return descendant;
    }
    private async Task InitializeCoreAsync(CancellationToken ct)
    {
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        ct.ThrowIfCancellationRequested();
        var document = CanvasNativeCuiSurface.Views.LoadStateful(CanvasCuiWorkspace.HostSource);
        CanvasFilesOpenResult? initial = null;
        if (_requestedDocument is { } requested)
        {
            await RefreshAsync(null, ct);
            if (_workspace is { } workspace && workspace.Configuration.StoreId == requested.StoreId)
            {
                var reference = await Original(() => workspace.Provider.GetArtifactAsync(requested.FileId, ct));
                if (reference.IsSuccess && reference.Value is { OwnerAppId: "canvas", ArtifactType: nameof(FilesArtifactType.Canvas) } item &&
                    item.FileId == requested.FileId)
                    initial = await Original(() => _files!.OpenAsync(requested.FileId, requested.StoreId, ct));
            }
        }
        if (_embeddedTarget is not null || initial is not null)
        {
            var variables = new Dictionary<string, CuiVariableDeclaration>(document.Variables, StringComparer.Ordinal);
            if (!variables.TryGetValue("ShowStart", out var showStart) || !variables.TryGetValue("ShowWorkspace", out var showWorkspace))
                throw new InvalidDataException("The Canvas host CUI has no embedded presentation state.");
            variables["ShowStart"] = showStart with { Value = "False" };
            variables["ShowWorkspace"] = showWorkspace with { Value = "True" };
            document = document with { Variables = variables };
        }
        else if (_embeddedChooser)
        {
            var variables = new Dictionary<string, CuiVariableDeclaration>(document.Variables, StringComparer.Ordinal);
            if (!variables.TryGetValue("ShowStart", out var showStart) || !variables.TryGetValue("ShowWorkspace", out var showWorkspace))
                throw new InvalidDataException("The Canvas host CUI has no embedded chooser presentation state.");
            variables["ShowStart"] = showStart with { Value = "True" };
            variables["ShowWorkspace"] = showWorkspace with { Value = "False" };
            document = document with { Variables = variables };
        }
        _sceneInitialization = Original(() => _shell.ShowAsync(new("canvas", "Canvas", "Canvas", document, _model, new Actions(this), new HostReadiness(this))
        { ThemePreference = _themePreference, IsPublicationCurrent = () => !_closed && !_lifetime.IsCancellationRequested }, ct));
        await _originalWork.ObserveOriginalAsync(_sceneInitialization);
        _launchSurface = FindAuthoredSurface("canvas-launch");
        _workspaceSurface = FindAuthoredSurface("canvas-active-workspace");
        _workspaceSurface.PropertyChanged += (_, args) =>
        {
            // Active=False is authored navigation. Detach native input to cancel unsubmitted
            // captures while retaining the exact document/session for a later genuine resume.
            if (args.Property != IsVisibleProperty) return;
            if (args.NewValue is false && ReferenceEquals(_content.Content, _view)) _content.Content = null;
            PublishLocation();
        };
        await _originalWork.ObserveOriginalAsync(Original(() => _approvals.InitializeAsync(ct)));
        if (_requestedDocument is { } location)
        {
            if (initial is not null) await OpenAsync(location.FileId, initial, ct);
            else SetStatus("This drawing is no longer available here. Choose another canvas or check Files.");
            RefreshBindings();
        }
        else
        {
            await RefreshAsync(null, ct);
            if (_embeddedTarget is { } target) await OpenEmbeddedTargetAsync(target, ct);
        }
    }
    private async ValueTask<CuiSceneAvailability> CheckHostAsync(CancellationToken ct)
    {
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        var profiles = Get<HomeLocalProfileIdentity>();
        var actor = await ObserveOriginalActorAsync(profiles, ct);
        var snapshot = await Original(() => Get<HomeCoreRuntime>().StartAsync(ct));
        _ready = actor is not null && actor == await ObserveOriginalActorAsync(profiles, ct) &&
            new[] { "home.core", "home.state", "permissions.trust" }.All(id => snapshot.Services.Any(service => service.ServiceId == id &&
                service.IsAvailable && service.State == HomeServiceLifecycleState.Ready &&
                service.ContractVersion.Major == HomeCoreServiceCatalog.CurrentContractVersion.Major &&
                service.ContractVersion.Minor >= HomeCoreServiceCatalog.CurrentContractVersion.Minor));
        return new(_ready ? CuiSceneAvailabilityState.Ready : CuiSceneAvailabilityState.Unavailable,
            _ready ? "CanvasHomeReady" : "CanvasHomeUnavailable", _ready ? "Canvas is ready." : "Open Home to recover this profile and its services.");
    }
    private async Task RefreshAsync(string? page, CancellationToken ct, NoEffectReadProof? proof = null)
    {
        var query = _model.TryGetValue("SearchQuery", out var search) ? search?.ToString()?.Trim() ?? "" : "";
        if (query.Length > 256) throw RejectBeforeEffect(proof, new ArgumentException("Canvas search must be at most 256 characters."));
        if (page is not null && query != _listedQuery)
            throw new InvalidOperationException("Choose Search before loading another page of changed search results.");
        await CheckHostAsync(ct);
        var authority = Get<NativeFilesWorkspaceAuthority>();
        _workspace = await Original(() => authority.GetCurrentAsync(ct));
        _configuration = await Original(() => Get<NativeFilesWorkspaceService>().GetConfigurationAsync(ct));
        _documents = []; _selected = 0; _nextPage = null;
        if (_workspace is not { } workspace) { SetStatus("Configure Canvases in Files or review its ownership in Home."); RefreshBindings(); return; }
        var actors = Get<IAuthenticatedResourceActorSource>(); var resources = Get<ResourceAuthorizationService>();
        DurableDriveProvider? Provider(AuthenticatedResourceActor actor) => actor == workspace.Actor ? workspace.Provider : null;
        ValueTask<FilesCommitAuthorityGuard> Guard(AuthenticatedResourceActor actor, DurableDriveProvider provider, CancellationToken token) =>
            Original(() => authority.CaptureCommitAuthorityAsync(actor, provider, WriteAvailable, token));
        _files = new(actors, Provider, workspace.Directories, resources, WriteAvailable, Guard,
            _captureHomeFence is null ? null : (actor, provider, capability, token) =>
            {
                if (actor != workspace.Actor || !ReferenceEquals(provider, workspace.Provider))
                    throw new UnauthorizedAccessException("The original Canvas Files owner changed before Home commit capture.");
                return Original(() => _captureHomeFence(workspace, capability, () => !_closed && !_lifetime.IsCancellationRequested, token));
            }, _captureHomeFence is null ? null : workspace.Configuration.RootDirectory);
        _create = new(_files, Get<HomeResourceOperationBroker>(), actors);
        _stroke = new(_files, Get<HomeResourceOperationBroker>(), actors);
        if (!workspace.Configuration.AppFolders.TryGetValue("canvas", out var folder)) throw new InvalidDataException("The Files workspace has no Canvases folder.");
        var listed = await Original(() => workspace.Provider.ListAsync(folder, new FilesSearchQuery(query, Limit: 100), page, ct));
        var documents = new List<HostedItemMetadata>();
        foreach (var item in listed.Items.Where(item => item.Kind == HostedItemKind.Artifact))
        {
            var reference = await Original(() => workspace.Provider.GetArtifactAsync(item.Id, ct));
            if (reference.IsSuccess && reference.Value!.OwnerAppId == "canvas") documents.Add(item);
        }
        if (await Original(() => authority.GetCurrentAsync(ct)) is not { } current || current.Actor != workspace.Actor || !ReferenceEquals(current.Provider, workspace.Provider))
            throw new UnauthorizedAccessException("The Files workspace changed while listing Canvases.");
        _documents = documents.OrderByDescending(item => item.ModifiedAt).ThenBy(item => item.Id.Value).ToArray();
        _listedQuery = query; _nextPage = listed.NextPageToken;
        SetStatus("");
        RefreshBindings();
    }
    private void RefreshBindings() => Original(() => { RefreshBindingsCore(); return true; });
    private void RefreshBindingsCore()
    {
        var idle = !_busy && !_closed && !_requestUncertain && !_preparing && _preparedClose is null;
        var noHomePending = _pendingRequest is null && _pendingOwnership is null && _pendingAudit is null && _pendingBeginAudit is null;
        var noPending = noHomePending && _importPreparation is null;
        var retained = HasRetainedCanvas();
        _model.Set("HasRetainedCanvas", retained);
        _model.Set("HasNoRetainedCanvas", !retained);
        var standalone = _embeddedTarget is null && !_embeddedChooser;
        var chooser = _embeddedChooser;
        var canBrowse = standalone || chooser &&
            (_embeddedChoiceMode is CanvasEmbeddedArtifactChoiceMode.SelectExisting or CanvasEmbeddedArtifactChoiceMode.SelectOrCreate);
        _model.Set("IsStandalone", standalone);
        _model.Set("IsEmbeddedChooser", chooser);
        var editor = _view as CanvasNativeCuiSurface;
        var dirty = editor?.PendingStrokes > 0;
        var drawing = editor?.IsDrawing == true;
        editor?.SetReviewPending(!noHomePending || _requestUncertain || _preparing || _preparedClose is not null);
        editor?.RefreshActions();
        _model.Set("CanReturnStart", standalone && idle && noPending && !dirty && !drawing);
        _model.Set("CanSaveInk", standalone && idle && noPending && dirty && !drawing && WriteAvailable());
        _model.Set("ShowInkSave", standalone && retained && WriteAvailable());
        _model.Set("InkChanges", dirty || drawing);
        _model.Set("InkSaved", !dirty && !drawing && noPending && !_requestUncertain);
        _model.Set("InkStatus", !noHomePending || _requestUncertain ? "Review pending"
            : drawing ? "Drawing…" : dirty ? $"Save {editor!.PendingStrokes} change{(editor.PendingStrokes == 1 ? "" : "s")} (Ctrl+S)"
            : "Saved in Files");
        _model.Set("CanResume", idle && noPending && retained);
        _model.Set("OpenedName", _opened?.Artifact.DisplayName ?? "Canvas");
        _model.Set("HasPendingRequest", !noHomePending || _requestUncertain);
        _model.Set("CanImport", standalone && idle && WriteAvailable() && noPending);
        _model.Set("HasImportReview", ImportReviewAvailable);
        var loading = standalone && _importPreparation is { Loading: true, Retiring: false, ReviewReady: false };
        _model.Set("PreparingImport", loading);
        _model.Set("CanStopImport", loading && _importPreparation?.StopRequested == false);
        _model.Set("CanCreateImportedCopy", standalone && idle && noHomePending && ImportReviewAvailable);
        _model.Set("CanCancelImport", standalone && idle && noHomePending && ImportReviewAvailable);
        _model.Set("CanBrowse", canBrowse && idle && noPending);
        _model.Set("CanSearch", canBrowse && idle && noPending);
        _model.Set("HasNoDocuments", _documents.Length == 0);
        _model.Set("HasMoreDocuments", _nextPage is not null);
        if (_launchRows.Length != _documents.Length ||
            _launchRows.Where((row, index) => !ReferenceEquals(row.Item, _documents[index])).Any())
            _launchRows = _documents.Select(item => new CanvasLaunchRow(item)).ToArray();
        _model.Set("Canvases", _launchRows);
        _model.Set("CanNavigate", canBrowse && idle && noPending);
        _model.Set("CanSetup", (standalone || chooser) && idle && _ready && _configuration is null && noPending);
        var choiceAllowsCreate = !chooser ||
            (_embeddedChoiceMode is CanvasEmbeddedArtifactChoiceMode.CreateNew or CanvasEmbeddedArtifactChoiceMode.SelectOrCreate);
        var choiceAllowsSelect = !chooser ||
            (_embeddedChoiceMode is CanvasEmbeddedArtifactChoiceMode.SelectExisting or CanvasEmbeddedArtifactChoiceMode.SelectOrCreate);
        var choicePending = !_embeddedChoice.Task.IsCompleted;
        _model.Set("CanWrite", (standalone || chooser) && choiceAllowsCreate && (!chooser || choicePending) && idle && WriteAvailable() && noPending);
        _model.Set("CanCreate", (standalone || chooser) && choiceAllowsCreate && (!chooser || choicePending) && idle && WriteAvailable() && noPending);
        _model.Set("CanFinish", idle && !noHomePending);
        _model.Set("CanReviewWorkspace", (standalone || chooser) && idle && _ready && _workspace is null && _configuration is not null && noPending);
        _model.Set("CanPrevious", idle && _selected > 0); _model.Set("CanNext", idle && _selected + 1 < _documents.Length);
        _model.Set("CanOpen", standalone && idle && _documents.Length > 0 && noPending);
        _model.Set("CanSelect", chooser && choiceAllowsSelect && choicePending && idle && _documents.Length > 0 && noPending);
        _model.Set("CanPage", canBrowse && idle && _nextPage is not null && noPending);
        _model.Set("SelectedName", _documents.Length == 0 ? "No document selected" : _documents[_selected].Name);
        PublishLocation();
    }
    private void SetStatus(string message) => Original(() =>
    {
        _model.Set("Status", message);
        _model.Set("ShowStatus", !string.IsNullOrWhiteSpace(message) &&
            message != "Review the change, then choose Continue.");
        return true;
    });
    private async Task ShowViewAsync(Control control, IDisposable owner, Func<Task> validatePublication)
    {
        var previous = _view;
        if (previous is CanvasNativeCuiSurface native) await _originalWork.ObserveOriginalAsync(Original(native.CloseAndDrainAsync));
        else previous?.Dispose();
        await validatePublication();
        if (_closed) throw new OperationCanceledException("Canvas closed before native publication.");
        _content.Content = control;
        _view = owner;
    }
    private async Task OpenAsync(HostedItemId fileId, CanvasFilesOpenResult opened, CancellationToken ct, NoEffectReadProof? proof = null)
    {
        var files = _files!; var captured = opened with { Artifact=CanvasArtifactCodec.Deserialize(CanvasArtifactCodec.Serialize(opened.Artifact)) };
        var original=_workspace ?? throw new UnauthorizedAccessException("The original Files workspace is unavailable.");
        if(captured.StoreId!=original.Configuration.StoreId)throw new UnauthorizedAccessException("Canvas store identity differs from its original workspace.");
        // Reject this unsupported payload before constructing/acquiring any native owner.
        // Only an explicitly admitted read command can supply the private proof; Finish
        // and all post-commit callers leave it null and can never acquire this stamp.
        if (!captured.Artifact.DocumentSettings.Properties.ContainsKey("9to1.Canvas.RnoteState"))
            throw RejectBeforeEffect(proof, new NotSupportedException(
                "The artifact has no Rnote engine state; open it using the registered native Canvas renderer."));
        var readiness = new CanvasOriginalResourceReadiness(Get<HomeCoreRuntime>(), Get<IAuthenticatedResourceActorSource>(), Get<ResourceAuthorizationService>(),
            "canvas.file.open", _ => ValueTask.FromResult<IReadOnlyList<ResourceScope>>([new("files.item", fileId.ToString(), captured.CasRevisionId.ToString(), ResourceAccess.Read)]),
            RunOriginalHostSource, RetainOriginalSource);
        var originalReadiness=new OriginalCanvasReadiness(readiness,async token=>
        {
            await RequireOriginalOwnerAsync(original,captured.StoreId,token);
            var current=await Original(() => files.OpenAsync(fileId,captured.StoreId,token));
            if(current.CasRevisionId!=captured.CasRevisionId || current.Artifact.ArtifactId!=captured.Artifact.ArtifactId || current.Artifact.RevisionId!=captured.Artifact.RevisionId)
                throw new InvalidOperationException("This Canvas revision changed; reopen it.");
        });
        var strokeOwner = _stroke!;
        var allowEmbeddedMutation = _embeddedChooser
            ? false
            : _embeddedTarget is null || _embeddedMutationsAllowed;
        CanvasNativeInkContext? ink = allowEmbeddedMutation
            ? new(fileId, opened.CasRevisionId, opened.Artifact.ArtifactId, opened.Artifact.RevisionId,
                () => WriteAvailable() && _pendingRequest is null && _pendingAudit is null && _pendingBeginAudit is null && !_requestUncertain,
                async (intent, token) =>
                {
                    if (!EditorViewActive() || _busy || !WriteAvailable() || _pendingRequest is not null || _pendingAudit is not null || _pendingBeginAudit is not null || _requestUncertain)
                        throw new UnauthorizedAccessException("Finish the current Home request before drawing.");
                    _busy = true; RefreshBindings();
                    try
                    {
                        SetStatus(await RequestAsync(CanvasStrokeWriteIntent.ActionId, intent.Scopes, intent.Arguments,
                            "Add this exact captured stroke to the displayed Canvas revision", async (cap, cancel) =>
                            {
                                var committed = await Original(() => strokeOwner.ExecuteAsync(intent, cap, cancel));
                                await RequireOriginalOwnerAsync(original,captured.StoreId,cancel);
                                var current = await Original(() => files.OpenAsync(committed.FileId,captured.StoreId, cancel));
                                if (current.Artifact.ArtifactId != committed.Artifact.ArtifactId || current.Artifact.RevisionId != committed.Artifact.RevisionId)
                                    throw new InvalidOperationException("The Canvas changed after the stroke commit. Reopen its current revision.");
                                return new(current, committed.FileId);
                            }, null, token));
                    }
                    finally { _busy = false; RefreshBindings(); }
                }, captured.StoreId)
            : null;
        var eraser = allowEmbeddedMutation ? CreateEraserContext(fileId, captured, files, original) : null;
        _nativeOwnerAcquired = true; // Monotonic native custody, never a document-discard witness.
        var surface = new CanvasNativeCuiSurface(async token =>
        {
            await RequireOriginalOwnerAsync(original,captured.StoreId,token);
            var current = await Original(() => files.OpenAsync(fileId,captured.StoreId, token));
            if (current.CasRevisionId != captured.CasRevisionId || current.Artifact.ArtifactId != captured.Artifact.ArtifactId ||
                current.Artifact.RevisionId != captured.Artifact.RevisionId) throw new InvalidOperationException("This Canvas changed. Refresh and reopen it.");
            return CanvasRnoteDocument.Open(CanvasArtifactCodec.Serialize(current.Artifact));
        }, originalReadiness, ink, eraser, _themePreference)
        {
            WorkEngine = Get<HomeProductivityEngineService>().Engine,
            StageInkForSave = ink is not null && _embeddedTarget is null && !_embeddedChooser,
            RequestAsk = _embeddedTarget is null && !_embeddedChooser
                ? () => EditorViewActive() && !_busy && _pendingRequest is null && RequestAsk?.Invoke() == true
                : null
        };
        await InitializeOwnedSurfaceAsync(surface, ct);
        Task? publication = null;
        try
        {
            // Preserve the camera and pen across an approved commit's fresh native surface.
            // Never transfer presentation state between different Files stores/items/artifacts.
            var presentation = _openedFile == fileId && _opened is { } previous &&
                previous.StoreId == captured.StoreId && previous.Artifact.ArtifactId == captured.Artifact.ArtifactId &&
                _view is CanvasNativeCuiSurface prior
                    ? prior.CapturePresentationState() : null;
            publication = ShowViewAsync(surface, surface, async () =>
            {
                await RequireOriginalOwnerAsync(original, captured.StoreId, ct);
                if (!await _originalWork.ObserveOriginalAsync(Original(() => surface.RefreshAsync(ct))))
                    throw new UnauthorizedAccessException("Canvas source changed before native publication.");
                ct.ThrowIfCancellationRequested();
                if (presentation is not null) surface.RestorePresentationState(presentation);
            });
            await publication;
            _opened = captured; _openedFile = fileId;
            surface.DraftChanged += OnDraftChanged;
            if (_pendingAudit is null && _pendingBeginAudit is null) SetStatus("");
            if (_embeddedTarget is { } embedded)
            {
                if (captured.Artifact.ArtifactId != embedded.ArtifactId)
                    throw new InvalidOperationException("Canvas cannot replace the artifact identity pinned by its containing page.");
                // The ordinary Canvas Home/Files operation has reopened the actual
                // acknowledged current revision. Advance the private owner pin only now.
                _embeddedTarget = embedded with { ExpectedRevisionId = captured.Artifact.RevisionId };
                _embeddedSelection = new(fileId, captured);
            }
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            CaptureOriginalFailure(failures, publication, error);
            if (ReferenceEquals(_content.Content, surface))
                try { _content.Content = null; } catch (Exception detachError) { AddOriginalFailure(failures, detachError); }
            if (ReferenceEquals(_view, surface))
            { _view = null; _opened = null; _openedFile = null; }
            Task? close = null;
            try { close = surface.CloseAndDrainAsync(); await close; }
            catch (Exception closeError) { CaptureOriginalFailure(failures, close, closeError); }
            if (failures.Count == 1 && failures[0] is not OperationCanceledException)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            throw new AggregateException("Canvas publication and acquired surface cleanup failed.", failures);
        }
    }
    private void OnDraftChanged(object? sender, EventArgs args)
    {
        if (_closed || !ReferenceEquals(sender, _view)) return;
        if (_pendingRequest is null && _pendingAudit is null && _pendingBeginAudit is null && !_requestUncertain) SetStatus("");
        RefreshBindings();
    }

    private async Task RequestInkSaveAsync(CancellationToken token)
    {
        if (!EditorViewActive() || _view is not CanvasNativeCuiSurface editor || !editor.StageInkForSave ||
            _opened is not { } opened || _openedFile is not { } file || _workspace is not { } original ||
            !WriteAvailable() || _stroke is not { } owner || _files is not { } files || editor.IsDrawing)
            throw new InvalidOperationException("Finish drawing before saving.");
        if (editor.PendingStrokes == 0) { SetStatus("This canvas is saved in Files."); return; }
        // Freeze the displayed operations before the first yield. They must
        // still match this exact file, actor and revision at publication time.
        var batch = editor.CaptureDrawingSave();
        editor.SetReviewPending(true);
        await RequireOriginalOwnerAsync(original, opened.StoreId, token);
        if (!EditorViewActive() || !ReferenceEquals(editor, _view) || !WriteAvailable())
            throw new UnauthorizedAccessException("The active Canvas document changed.");
        var label = batch.Description;
        SetStatus(await RequestAsync(CanvasStrokeWriteIntent.ActionId, batch.Scopes, batch.Arguments,
            $"{label} “{opened.Artifact.DisplayName}”.", async (cap, cancel) =>
            {
                if (!ReferenceEquals(_view, editor) || editor.PendingStrokes != batch.Count || _openedFile != file || _opened != opened)
                    throw new InvalidOperationException("The reviewed Canvas document changed.");
                await RequireOriginalOwnerAsync(original, opened.StoreId, cancel);
                var committed = await Original(() => owner.ExecuteDrawingAsync(batch, cap, cancel));
                await RequireOriginalOwnerAsync(original, opened.StoreId, cancel);
                var current = await Original(() => files.OpenAsync(file, opened.StoreId, cancel));
                if (current.Artifact.ArtifactId != committed.Artifact.ArtifactId ||
                    current.Artifact.RevisionId != committed.Artifact.RevisionId ||
                    current.Revision.Id != committed.FilesRevision.Id)
                    throw new InvalidOperationException("The drawing changed after saving. Reopen it in Files.");
                return new(current, file);
            }, null, token));
    }

    private async Task<string> RequestAsync(string action, IReadOnlyList<ResourceScope> scopes, JsonElement arguments, string preview,
        Func<HomeResourceExecutionCapability, CancellationToken, Task<OwnerCommit>> execute, IDisposable? owned, CancellationToken ct)
    {
        if (_pendingRequest is not null || _pendingOwnership is not null || _pendingAudit is not null || _pendingBeginAudit is not null || _requestUncertain) { owned?.Dispose(); throw new InvalidOperationException("Finish the existing Home request first."); }
        // Preserve the exact snapshot/delegate BEFORE authorization can outlive or fail
        // its acknowledgement. No request ID exists yet, so Finish cannot dispatch it.
        _pendingDisposable = owned; _pendingArguments = arguments.Clone(); _pendingExecute = execute;
        _requestUncertain = true; RefreshBindings();
        var pending = await Original(() => Get<HomeResourceOperationBroker>().AuthorizeAsync("canvas", action, scopes, _pendingArguments, preview, null, "canvas-native-host", ct));
        _pendingRequest = pending.RequestId; _requestUncertain = false;
        await Original(() => _approvals.FocusRequestAsync(pending.RequestId, ct));
        RefreshBindings(); return "Review the change, then choose Continue.";
    }
    private async Task<bool> FinishAuditAsync(CancellationToken ct)
    {
        var pending = _pendingAudit ?? throw new InvalidOperationException("There is no execution receipt to record.");
        try
        {
            var result = await Original(() => Get<HomeResourceOperationBroker>().CompleteExecutionAsync(pending.Capability, pending.Outcome, ct));
            if (!result.Succeeded)
            {
                if (result.Code == "HOME_EXECUTION_COMPLETION_NOT_OWNED")
                {
                    var aborted = await Original(() => Get<HomeResourceOperationBroker>().AbortUnclaimedExecutionAsync(pending.Capability, ct));
                    if (aborted.Succeeded)
                    {
                        _pendingAudit = null;
                        SetStatus("Home ended this request without issuing an execution claim. " + aborted.Message);
                        return true;
                    }
                    if (aborted.Code != "HOME_EXECUTION_ABORT_NOT_OWNED")
                    {
                        SetStatus("The operation will not run again. Home could not record the unclaimed request's outcome: " + aborted.Message + " Choose Finish to retry recording only.");
                        return false;
                    }
                    var rejected = await Original(() => Get<HomeResourceOperationBroker>().RetryRejectedClaimAuditAsync(pending.Capability, ct));
                    if (rejected.Succeeded)
                    {
                        _pendingAudit = null;
                        SetStatus("Home recorded the rejected claim. No owning operation will run again. " + rejected.Message);
                        return true;
                    }
                    if (rejected.Code != "HOME_CLAIM_REJECTION_NOT_OWNED")
                    {
                        SetStatus("The operation will not run again. Home rejection recording needs recovery: " + rejected.Message + " Choose Finish to retry recording only.");
                        return false;
                    }
                    var state = await Original(() => Get<HomePermissionTrustService>().GetAuthorizationAsync(pending.Capability.RequestId, ct));
                    if (state.State is HomePermissionRequestState.Denied or HomePermissionRequestState.Blocked or
                        HomePermissionRequestState.Cancelled or HomePermissionRequestState.Failed)
                    {
                        // This issuer never successfully claimed the capability. Read Home's actual terminal decision;
                        // do not rewrite it as an owning commit or repeat the denied operation.
                        _pendingAudit = null;
                        SetStatus("Home ended this request before a successful execution claim. " + state.Message);
                        return false;
                    }
                }
                SetStatus("The operation will not run again. Home could not record its outcome: " + result.Message + " Choose Finish to retry recording only.");
                return false;
            }
            _pendingAudit = null;
            SetStatus(pending.Outcome.State == HomePermissionRequestState.Succeeded
                ? "Saved in Files."
                : pending.Outcome.Message);
        }
        catch (Exception error)
        {
            SetStatus("The operation will not run again. Home outcome recording needs recovery: " + error.Message + " Choose Finish to retry recording only.");
        }
        return false;
    }

    private async Task FinishRejectedBeginAuditAsync(CancellationToken ct)
    {
        var request = _pendingBeginAudit ?? throw new InvalidOperationException("There is no failed dispatch admission to record.");
        try
        {
            var result = await Original(() => Get<HomeResourceOperationBroker>().RetryRejectedBeginAuditAsync(request, ct));
            if (result.Succeeded) _pendingBeginAudit = null;
            else if (result.Code == "HOME_BEGIN_AUDIT_NOT_OWNED")
            {
                // The initial automatic audit may already have finished. Read its actual terminal state.
                var state = await Original(() => Get<HomePermissionTrustService>().GetAuthorizationAsync(request, ct));
                if (state.State is HomePermissionRequestState.Failed or HomePermissionRequestState.Denied or
                    HomePermissionRequestState.Blocked or HomePermissionRequestState.Cancelled) _pendingBeginAudit = null;
            }
            SetStatus(_pendingBeginAudit is null
                ? "Home ended dispatch admission. No owning operation was issued or replayed."
                : "Dispatch admission recording needs recovery. Choose Finish to retry recording only. " + result.Message);
        }
        catch (Exception error)
        {
            SetStatus("Dispatch admission recording needs recovery. Choose Finish to retry recording only. " + error.Message);
        }
    }

    private async Task<bool> ReleaseTerminalRequestAsync(string requestId, bool ownershipRequest, CancellationToken ct)
    {
        var decision = await Original(() => Get<HomePermissionTrustService>().GetAuthorizationAsync(requestId, ct));
        if (decision.State is not (HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Denied or
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Blocked or
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Cancelled or
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Failed or
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Succeeded or
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.PartiallyCompleted)) return false;
        if (ownershipRequest) _pendingOwnership = null;
        else
        {
            _pendingRequest = null; _pendingExecute = null; _pendingArguments = default;
            _pendingDisposable?.Dispose(); _pendingDisposable = null;
        }
        // Reads a terminal Home decision; never converts a denial into permission or claims a commit.
        SetStatus(_view is CanvasNativeCuiSurface { PendingStrokes: > 0 }
            ? "Your changes are still here. Save again when ready."
            : "The request ended. " + decision.Message);
        return true;
    }

    private ValueTask DispatchAsync(string action, object? parameter, CancellationToken ct)
    {
        if (_preparing || _preparedClose is not null) throw new InvalidOperationException("Canvas is preparing to close.");
        if (action == "canvas.host.stopImport" && parameter is null && _launchSurface?.IsEffectivelyVisible == true)
        {
            // This command only retires the pending preview. It never submits
            // a second request or replaces the original operation's receipt.
            StopPreparingImport();
            return ValueTask.CompletedTask;
        }
        var proof = CaptureReadAdmission(action);
        var actual = _originalWork.RunOriginalAsync(token => DispatchOriginalAsync(action, parameter, token, proof), ct);
        _latestOriginalCommand = actual;
        // The callback may already have begun. It only records its private exact cause;
        // this proof becomes observable to close policy AFTER binding the actual issued Task.
        lock (_noEffectGate)
        {
            _noEffectReads.RemoveAll(previous => previous.Original?.IsCompletedSuccessfully == true);
            if (proof is not null) { proof.Original = actual; _noEffectReads.Add(proof); }
        }
        return new(actual);
    }
    private async Task DispatchOriginalAsync(string action, object? parameter, CancellationToken ct, NoEffectReadProof? proof)
    {
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        if (_busy || _closed || parameter is not null && action is not ("canvas.host.openItem" or "canvas.host.selectItem"))
            throw new InvalidOperationException("This Canvas action is unavailable.");
        var startOnly = action is "canvas.host.openItem" or "canvas.host.selectItem" or "canvas.host.open" or "canvas.host.create" or
            "canvas.host.search" or "canvas.host.page" or "canvas.host.previous" or "canvas.host.next" or
            "canvas.host.setup" or "canvas.host.reviewOwnership" or "canvas.host.import" or "canvas.host.pdf" or "canvas.host.createImportedCopy" or "canvas.host.cancelImport";
        if (startOnly && _launchSurface?.IsEffectivelyVisible != true ||
            action == "canvas.host.resume" && _launchSurface?.IsEffectivelyVisible != true ||
            action == "canvas.host.start" && _workspaceSurface?.IsEffectivelyVisible != true)
            throw new InvalidOperationException("This Canvas command does not belong to the active view.");
        // CUI passes the actual row from this current Files listing. A caller
        // cannot turn an arbitrary path, ID or stale row into an open command.
        var selectedRow = parameter as CanvasLaunchRow;
        if ((action is "canvas.host.openItem" or "canvas.host.selectItem") && (selectedRow is null ||
            !_launchRows.Any(row => ReferenceEquals(row, selectedRow))))
            throw new InvalidOperationException("Choose a Canvas from the current Files listing.");
        if (action == "canvas.host.selectItem" && !_embeddedChooser)
            throw new InvalidOperationException("Canvas selection is available only in the owning embedded chooser.");
        if (_embeddedChooser && action == "canvas.host.selectItem" &&
            _embeddedChoiceMode == CanvasEmbeddedArtifactChoiceMode.CreateNew)
            throw new InvalidOperationException("This embedded Canvas chooser is only accepting a new Canvas creation.");
        if (_embeddedChooser && action == "canvas.host.openItem")
            throw new InvalidOperationException("An embedded Canvas chooser cannot open a pre-existing document for editing.");
        if (_embeddedChooser && action == "canvas.host.create" &&
            _embeddedChoiceMode == CanvasEmbeddedArtifactChoiceMode.SelectExisting)
            throw new InvalidOperationException("This embedded Canvas chooser is only accepting an existing Canvas selection.");
        if (_embeddedChooser && (action is "canvas.host.create" or "canvas.host.selectItem") && _embeddedChoice.Task.IsCompleted)
            throw new InvalidOperationException("This embedded Canvas choice has already been completed or cancelled.");
        if ((action is "canvas.host.import" or "canvas.host.pdf" or "canvas.host.createImportedCopy" or "canvas.host.cancelImport") &&
            (_embeddedTarget is not null || _embeddedChooser))
            throw new InvalidOperationException("Native copy import is available only in standalone Canvas.");
        CanvasEmbeddedArtifactTarget? completedEmbeddedChoice = null;
        _busy = true; RefreshBindings();
        try
        {
            if (action == "canvas.host.finish" && _pendingBeginAudit is not null)
            {
                await FinishRejectedBeginAuditAsync(ct);
            }
            else if (action == "canvas.host.finish" && _pendingAudit is not null)
            {
                await FinishAuditAsync(ct);
            }
            else if (action == "canvas.host.finish" && _pendingOwnership is { } ownershipRequest)
            {
                if (await ReleaseTerminalRequestAsync(ownershipRequest, true, ct)) return;
                await Original(() => Get<HomeLocalStoreOwnership>().CompleteImportAsync(ownershipRequest, ct));
                _pendingOwnership = null; await RefreshAsync(null, ct);
            }
            else if (action == "canvas.host.finish")
            {
                if (_pendingRequest is null || _pendingExecute is null) throw new InvalidOperationException("There is no captured request to finish.");
                if (await ReleaseTerminalRequestAsync(_pendingRequest, false, ct)) return;
                HomeResourceExecutionCapability? cap;
                try { cap = await Original(() => Get<HomeResourceOperationBroker>().BeginExecutionCapabilityAsync(_pendingRequest, _pendingArguments, ct)); }
                catch
                {
                    // Admission may have consumed the intent before storage failed. Never dispatch it again.
                    _pendingBeginAudit = _pendingRequest;
                    _pendingRequest = null; _pendingExecute = null; _pendingArguments = default;
                    _pendingDisposable?.Dispose(); _pendingDisposable = null;
                    await FinishRejectedBeginAuditAsync(CancellationToken.None);
                    return;
                }
                if (cap is null) { SetStatus("Home has not approved this exact request. Review it in Home."); return; }
                var execute = _pendingExecute; _pendingExecute = null; _pendingRequest = null;
                OwnerCommit? committed = null;
                try
                {
                    var actual = Original(() => execute(cap, ct));
                    committed = await _originalWork.ObserveOriginalAsync(actual);
                    if (_files!.TryGetOriginalCommit(cap, out var known)) _retainedOriginalCommit = known;
                    _pendingAudit = new(cap, new(HomePermissionRequestState.Succeeded, "CANVAS_COMMITTED",
                        "The owning Canvas operation returned its durable Files commit.", [new("files.item", committed.FileId.ToString())]));
                }
                catch (Exception error)
                {
                    // A thrown operation may have published before a later read failed. Never repeat its mutation.
                    if (_files!.TryGetOriginalCommit(cap, out var acknowledged)) _retainedOriginalCommit = acknowledged;
                    _pendingAudit = acknowledged is not null
                        ? new(cap, new(HomePermissionRequestState.PartiallyCompleted, "CANVAS_COMMITTED_RECOVERY_REQUIRED",
                            "Files acknowledged this exact commit before a later failure. Retry Home recording only; the mutation will not run again.",
                            [new("files.item", acknowledged.FileId.ToString())]))
                        : new(cap, new(HomePermissionRequestState.PartiallyCompleted, "CANVAS_RESULT_UNCERTAIN",
                            "The operation did not return a complete receipt. Inspect Files and Home before attempting another change.", []));
                    var abortedBeforeClaim = await FinishAuditAsync(CancellationToken.None);
                    throw new InvalidOperationException((abortedBeforeClaim
                        ? "Home ended this request before an execution claim. Refresh the document before another change. "
                        : "Canvas did not return a complete commit receipt. The operation will not run again. Inspect Files and Home. ") + error.Message, error);
                }
                finally { _pendingDisposable?.Dispose(); _pendingDisposable = null; }
                await FinishAuditAsync(CancellationToken.None);
                await OpenAsync(committed.FileId, committed.Opened, ct);
                if (_embeddedChooser)
                    completedEmbeddedChoice = PrepareEmbeddedCreationChoice(committed.Opened, committed.FileId);
            }
            else if (_pendingRequest is not null || _pendingOwnership is not null || _pendingAudit is not null || _pendingBeginAudit is not null || _requestUncertain) throw new InvalidOperationException("Finish the captured Home request first.");
            else if (action == "canvas.host.save") await RequestInkSaveAsync(ct);
            else if (_view is CanvasNativeCuiSurface { PendingStrokes: > 0 } or CanvasNativeCuiSurface { IsDrawing: true })
                SetStatus("Save your changes or undo them before leaving the drawing.");
            else if (action == "canvas.host.cancelImport") await CancelImportAsync();
            else if (action == "canvas.host.createImportedCopy") await CreateImportedCopyAsync(ct);
            else if (_importPreparation is not null) throw new InvalidOperationException("Create the reviewed native copy or cancel its import first.");
            else if (action == "canvas.host.import") await PrepareImportAsync(ct);
            else if (action == "canvas.host.pdf")
            {
                if (TryReadPdfOptions(out var pages)) await PrepareImportAsync(ct, pages);
            }
            else if (action == "canvas.host.start")
            {
                // Navigation retains the same canonical document and its native
                // lifetime. It is neither a close nor permission to discard work.
                await RefreshAsync(null, ct);
            }
            else if (action == "canvas.host.resume" && _view is CanvasNativeCuiSurface retained && _opened is not null)
            {
                if (!await _originalWork.ObserveOriginalAsync(Original(() => retained.RefreshAsync(ct))))
                {
                    await _originalWork.ObserveOriginalAsync(Original(retained.CloseAndDrainAsync));
                    _view = null; _content.Content = null;
                    _opened = null; _openedFile = null;
                    throw new UnauthorizedAccessException("This Canvas source changed. Open its current version from Files.");
                }
                _content.Content = retained;
                SetStatus("");
            }
            else if (action == "canvas.host.search") await RefreshAsync(null, ct, proof);
            else if (action == "canvas.host.refresh") await RefreshAsync(null, ct, proof);
            else if (action == "canvas.host.page") await RefreshAsync(_nextPage, ct, proof);
            else if (action == "canvas.host.previous" && _selected > 0) _selected--;
            else if (action == "canvas.host.next" && _selected + 1 < _documents.Length) _selected++;
            else if (action == "canvas.host.open" && _documents.Length > 0) await OpenAsync(_documents[_selected].Id, await Original(() => _files!.OpenAsync(_documents[_selected].Id, ct)), ct, proof);
            else if (action == "canvas.host.openItem" && selectedRow is not null)
                await OpenAsync(selectedRow.Item.Id, await Original(() => _files!.OpenAsync(selectedRow.Item.Id, ct)), ct, proof);
            else if (action == "canvas.host.selectItem" && selectedRow is not null)
            {
                completedEmbeddedChoice = await SelectEmbeddedArtifactAsync(selectedRow, ct);
                SetStatus("The current Canvas reference is ready for the containing Board.");
            }
            else if (action == "canvas.host.create" && WriteAvailable())
            {
                if (!_model.TryGetValue("NewName", out var value) || string.IsNullOrWhiteSpace(value?.ToString()))
                    throw new ArgumentException("Enter a name for the new canvas.");
                var name = value.ToString()!.Trim();
                if (name.Length > 256) throw new ArgumentException("Canvas names must be at most 256 characters.");
                var workspace = _workspace!; var originalStoreId = workspace.Configuration.StoreId;
                var folderId = workspace.Configuration.AppFolders["canvas"];
                await RequireOriginalOwnerAsync(workspace, originalStoreId, ct);
                await Original(() => workspace.Provider.GetStoreEvidenceAsync(originalStoreId, ct));
                var folder = await Original(() => workspace.Provider.GetAsync(folderId, ct));
                if (!folder.IsSuccess) throw new InvalidOperationException(folder.Error!.Message);
                _nativeOwnerAcquired = true; // Even an uncommitted blank owns a real native document.
                using var blank = CanvasRnoteDocument.Create(name);
                var intent = CanvasCreateIntent.Capture(blank.Snapshot, new(folderId, folder.Value!.CurrentRevisionId) { ExpectedStoreId = originalStoreId });
                var create = _create!; var files = _files!;
                SetStatus(await RequestAsync(CanvasCreateIntent.ActionId, intent.Scopes, intent.Arguments,
                    $"Create “{name}” in your Canvases folder.", async (cap, cancel) =>
                    {
                        await RequireOriginalOwnerAsync(workspace, originalStoreId, cancel);
                        var committed = await Original(() => create.ExecuteAsync(intent, cap, cancel));
                        await RequireOriginalOwnerAsync(workspace, originalStoreId, cancel);
                        var opened = await Original(() => files.OpenAsync(committed.FileId, originalStoreId, cancel));
                        if (opened.Artifact.ArtifactId != committed.Artifact.ArtifactId || opened.Artifact.RevisionId != committed.Artifact.RevisionId)
                            throw new InvalidOperationException("The new Canvas changed after its commit. Reopen its current revision.");
                        _model.Set("NewName", "Untitled canvas");
                        return new(opened, committed.FileId);
                    }, null, ct));
            }
            else if (action == "canvas.host.reviewOwnership" && _workspace is null && _configuration is { } configuration)
            {
                var pending = await Original(() => Get<HomeLocalStoreOwnership>().RequestImportAsync("files", configuration.StoreId.ToString("D"), "canvas-native-host", ct));
                _pendingOwnership = pending.RequestId;
                await Original(() => _approvals.FocusRequestAsync(pending.RequestId, ct));
                SetStatus("Review the existing Files workspace in Home, then finish the approved request.");
            }
            else if (action == "canvas.host.setup" && _configuration is null)
            {
                var selected = await Original(() => NativePicker.OpenFolderPickerAsync(new() { Title = "Choose an empty Files workspace folder", AllowMultiple = false }));
                if (selected.Count == 0) return;
                using var folder = selected.Single();
                var path = folder.TryGetLocalPath() ?? throw new NotSupportedException("Files setup needs a local folder selected by the native picker.");
                await Original(() => Get<NativeFilesWorkspaceService>().ConfigureNewAsync(path, Get<HomeLocalStoreOwnership>(), ct));
                await RefreshAsync(null, ct);
            }
            else throw new InvalidOperationException("This Canvas action is unavailable.");
        }
        catch (Exception error) { SetStatus(error.Message); throw; }
        finally
        {
            _busy = false;
            RefreshBindings();
            if (action is "canvas.host.import" or "canvas.host.pdf" && _importPreparation is { ReviewReady: true } preparation)
                FocusImportStep(preparation);
            if (action is "canvas.host.finish" or "canvas.host.openItem" or "canvas.host.resume" &&
                _view is CanvasNativeCuiSurface editor)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closed || _busy || _preparing || _pendingRequest is not null || _requestUncertain ||
                        _pendingAudit is not null || _pendingBeginAudit is not null || _pendingOwnership is not null ||
                        !ReferenceEquals(editor, _view) || !EditorViewActive() ||
                        TopLevel.GetTopLevel(this) is not Window { IsActive: true } window) return;
                    if (window.FocusManager?.GetFocusedElement() is Control focus &&
                        !ReferenceEquals(focus, this) && !this.IsVisualAncestorOf(focus)) return;
                    editor.FocusDrawing();
                }, DispatcherPriority.Input);
        }
        if (completedEmbeddedChoice is not null)
        {
            CompleteEmbeddedChoice(completedEmbeddedChoice);
            RefreshBindings();
        }
    }
    private sealed class Actions(CanvasHostSurface owner) : ICuiResultReportingDispatcher
    {
        public ValueTask DispatchAsync(string action, object? parameter, CancellationToken cancellationToken = default) => owner.DispatchAsync(action, parameter, cancellationToken);
        public async ValueTask<CuiCommandOutcome> DispatchWithOutcomeAsync(string action, object? parameter, CancellationToken cancellationToken = default)
        {
            var priorSurface = owner._view;
            if (action == "canvas.host.start" && priorSurface is CanvasNativeCuiSurface draft &&
                (draft.PendingStrokes != 0 || draft.IsDrawing))
                return new(false, false, "UnsavedChanges", "Save or undo your changes before leaving the drawing.", null);
            await owner.DispatchAsync(action, parameter, cancellationToken);
            var pending = owner._pendingRequest is not null || owner._pendingOwnership is not null ||
                owner._pendingAudit is not null || owner._pendingBeginAudit is not null || owner._requestUncertain;
            if (pending) return new(false, false, "PendingHomeApproval", "Review the exact request in Home.", null);
            if (action is "canvas.host.open" or "canvas.host.openItem" or "canvas.host.finish" or "canvas.host.resume")
            {
                var published = owner.HasRetainedCanvas() && ReferenceEquals(owner._content.Content, owner._view) &&
                    (action == "canvas.host.resume" || !ReferenceEquals(priorSurface, owner._view));
                return new(published, false, published ? "CanvasSessionPublished" : "NoCanvasSessionPublished", null, null);
            }
            return new(true, false, "Completed", null, null);
        }
    }
    private sealed class HostReadiness(CanvasHostSurface owner) : ICuiSceneReadiness
    { public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) => owner.CheckHostAsync(cancellationToken); }

    private sealed class CanvasLaunchRow(HostedItemMetadata item) : ICuiBindingContext
    {
        internal HostedItemMetadata Item { get; } = item;
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Id" => Item.Id.ToString(),
                "Name" => Item.Name.EndsWith(".9to1c", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(Item.Name) : Item.Name,
                "Modified" => Item.ModifiedAt.ToLocalTime().ToString("d MMM yyyy · HH:mm"),
                _ => null
            };
            return path is "Id" or "Name" or "Modified";
        }
    }
}
