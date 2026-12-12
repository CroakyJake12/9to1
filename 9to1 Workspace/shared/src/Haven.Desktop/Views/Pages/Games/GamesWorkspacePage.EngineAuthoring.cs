using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    // The same native surface is leased by either the trusted authoring renderer or
    // the explicitly started game. The author's project is never an authoring process root.
    private GodotAuthoringBridge? _authoringBridge;
    private GodotProcessRunner? _authoringRunner;
    private CancellationTokenSource? _authoringCancellation;
    private IDisposable? _authoringLease;
    private Task<GodotRunResult>? _authoringRun;
    private Task? _authoringUpdate, _authoringStop;
    private bool _authoringVisible, _authoringUpdateRequested;
    private long _authoringSequence;
    private string? _authoringSceneId, _authoringSceneKey, _authoringPublishedKey;
    private string? _authoringCameraSceneKey;
    private GodotAuthoringCamera _authoringCamera = new(new(0, 0));
    private string _authoringNotice = "";
    private IReadOnlyDictionary<string, string> _authoringTextures = new Dictionary<string, string>();
    private AuthoringPublication? _authoringPublication;
    private GodotAuthoringProposal? _pendingEngineProposal;
    private AuthoringPublication? _pendingEnginePublication;
    private readonly Queue<(GodotAuthoringBridge Bridge, GodotAuthoringProposal Proposal)> _engineProposals = new();
    private bool _engineProposalDispatchQueued;
    private sealed record AuthoringPublication(GodotAuthoringBridge Bridge, GodotAuthoringState State,
        string ProjectRoot, string SceneRelativePath, string SourceSha);

    private bool WantsEngineAuthoring => _activeView is "2d" or "ui" && IsSceneSource && !_retiring && !_disposed;
    private bool HasNativeAuthoringPlatform => OperatingSystem.IsLinux()
        && TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.HandleDescriptor == "XID";

    private static bool ChangesAuthoringContext(string action) => action is
        "projects" or "development" or "assets" or "settings" or "3d" or "open" or "reopen" or "open-scene" or "scene-source"
        or "entity-source" or "inspect-asset" or "open-file" or "open-node-script" or "open-diagnostic"
        or "refresh" or "reload" or "check" or "run-engine" or "play" or "play-scene"
        or "choose-runtime" or "assign-asset" or "attach-script" or "import-asset"
        or "card-development" or "card-dev" or "card-3d" or "card-2d" or "card-ui" or "card-play";

    private async Task SynchronizeEngineAuthoringAsync(CancellationToken token)
    {
        if (!WantsEngineAuthoring)
        {
            if (_authoringBridge is not null) await StopEngineAuthoringAsync();
            return;
        }
        if (!HasNativeAuthoringPlatform)
        {
            _authoringNotice = "Game rendering requires the native X11 host on this build. The declarative viewport is limited to admitted scene geometry.";
            return;
        }
        // A saved preference is not the only engine source: the published
        // package stages its engine beside the app (engines/godot/godot), and
        // Play already resolves that packaged engine. Requiring a preference
        // here left a fresh ARM64 install with a blank viewport even though
        // the packaged .NET engine was present. Structural checks only
        // (existence + managed runtime for C# projects); the start below
        // re-resolves through Executable() and reports the exact reason.
        var requiresCsharp = _project is { } project && GamesCsharpGameplay.IsGameplayProject(project);
        var packaged = GodotProcessRunner.PackagedExecutable();
        var hasEngine = !string.IsNullOrWhiteSpace(_preferences.Executable)
            || packaged is not null && (!requiresCsharp || GodotProcessRunner.SupportsCsharpGameplay(packaged));
        if (!hasEngine)
        {
            _authoringNotice = _activeView == "ui"
                ? "No game engine is available to render the full scene here. The declarative viewport still shows this scene's supported layout and keeps legacy scene data unchanged; install the .NET game engine (or choose one in the Run output drawer) to render computed layouts."
                : requiresCsharp
                    ? "This project has C# gameplay, but no .NET-enabled game engine is packaged or chosen. Choose one from Engine override in the Run output drawer, then reopen the scene."
                    : "Choose the installed game engine to render this scene inside Games.";
            return;
        }
        Console.WriteLine($"[QA] SyncCore after-engine-check stopDone={_authoringStop?.IsCompleted}");
        if (_authoringStop is { IsCompleted: false }) await _authoringStop;
        Console.WriteLine("[QA] SyncCore stop-awaited");
        var document = _sceneDocument!;
        var key = document.ProjectRoot + "\0" + document.SceneRelativePath;
        if (_authoringBridge is not null && key != _authoringSceneKey) await StopEngineAuthoringAsync();
        if (_authoringBridge is null) await StartEngineAuthoringAsync(document, token);
        Console.WriteLine($"[QA] SyncCore after-start bridge={_authoringBridge is not null}");
        if (_authoringBridge is not null) await PublishEngineAuthoringAsync(token);
    }

    private async Task SynchronizeEngineAuthoringSafelyAsync(CancellationToken token)
    {
        if (_disposed || _retiring) return;
        Console.WriteLine($"[QA] Sync start wants={WantsEngineAuthoring} bridge={_authoringBridge is not null} updateDone={_authoringUpdate?.IsCompleted} stopDone={_authoringStop?.IsCompleted}");
        try { await SynchronizeEngineAuthoringAsync(token); Console.WriteLine("[QA] Sync done"); }
        catch (Exception error)
        {
            _authoringNotice = "Game authoring rendering is unavailable: " + error.Message;
            try { await StopEngineAuthoringAsync(); }
            catch (Exception cleanup) { _authoringNotice += " " + cleanup.Message; }
            if (!_disposed) Label("status", _authoringNotice);
        }
    }

    private async Task StartEngineAuthoringAsync(GodotSceneDocument document, CancellationToken token)
    {
        var sourceRevision = _sourceRevision;
        var sceneKey = document.ProjectRoot + "\0" + document.SceneRelativePath;
        var sceneId = Guid.NewGuid().ToString("N");
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        var assets = new List<GodotAuthoringAsset>();
        var missing = new List<string>();
        foreach (var relative in GamesAuthoringProjection.GetTextureRequests(document))
        {
            token.ThrowIfCancellationRequested();
            if (_workspace is not IGodotProjectFileOperations operations)
            { missing.Add("Texture admission is unavailable: " + relative); continue; }
            try
            {
                var preview = await operations.ReadAssetPreviewAsync(document.ProjectRoot, relative, token);
                if (preview.MimeType != "image/png")
                { missing.Add("The authoring renderer currently admits PNG textures: " + relative); continue; }
                var id = "texture_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative))).ToLowerInvariant();
                textures.Add(relative, id); assets.Add(new(id, preview.Bytes));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { missing.Add(relative + ": " + error.Message); }
        }
        DemandUnchangedSource(sourceRevision);
        if (!WantsEngineAuthoring || _sceneDocument?.SourceSha256 != document.SourceSha256
            || _sceneDocument.ProjectRoot != document.ProjectRoot || _sceneDocument.SceneRelativePath != document.SceneRelativePath)
            throw new InvalidOperationException("The scene changed while its authoring assets were loading.");
        using var runtimeOnly = await ReadAuthoringScriptLiteralsAsync(document, token);
        DemandUnchangedSource(sourceRevision);
        if (!WantsEngineAuthoring || !ReferenceEquals(_sceneDocument, document)) return;
        runtimeOnly?.DemandCurrent();
        var initial = BuildEngineAuthoringProjection(document, sceneId, textures, runtimeOnly);
        _authoringNotice = string.Join(" ", missing.Concat(initial.Warnings).Take(8));
        if (initial.State is null) return;

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        GodotAuthoringBridge? bridge = null;
        IDisposable? lease = null;
        try
        {
            bridge = await GodotAuthoringBridge.CreateAsync(Path.Combine(Path.GetDirectoryName(_statePath)!, "authoring"), assets, token);
            token.ThrowIfCancellationRequested();
            _authoringVisible = true;
            PresentAuthoring();
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (!_embeddedHost.IsReady && DateTime.UtcNow < deadline) await Task.Delay(25, token);
            token.ThrowIfCancellationRequested();
            DemandUnchangedSource(sourceRevision);
            // The Atlas editor opens onto its viewport. Bring the actual
            // embedded host into the scroll presenter before starting Godot.
            _embeddedHost.BringIntoView();
            lease = _embeddedHost.AcquireRun(out var target);
            var runner = new GodotProcessRunner();
            var run = runner.RunAsync(Executable(), bridge.StageRoot, GodotLaunchMode.Run,
                token: cancellation.Token, embeddedWindow: target, ensureEmbeddedAsync: _embeddedHost.EnsureAttachedAsync);
            var attachmentDeadline = DateTime.UtcNow.AddSeconds(8);
            // The callback captures this launch's CTS, never a mutable current-run field.
            bridge.BindExecution(run, cancellation.Cancel);
            _authoringBridge = bridge; _authoringRunner = runner; _authoringRun = run;
            _authoringCancellation = cancellation; _authoringLease = lease;
            _authoringTextures = textures; _authoringSceneId = sceneId; _authoringSceneKey = sceneKey;
            _authoringPublishedKey = null;
            var captured = bridge;
            bridge.ProposalReceived += proposal => Dispatcher.UIThread.Post(() => ReceiveEngineProposal(captured, proposal));
            bridge.Faulted += error => Dispatcher.UIThread.Post(async () =>
            {
                if (!ReferenceEquals(_authoringBridge, captured) || _disposed || _retiring
                    || _authoringStop is { IsCompleted: false }) return;
                _authoringNotice = "The authoring renderer stopped: " + error.Message;
                try { await StopEngineAuthoringAsync(); }
                catch (Exception cleanup) { _authoringNotice += " " + cleanup.Message; }
                if (!_disposed) { Label("status", _authoringNotice); PresentAuthoring(); }
            });
            await bridge.Ready.WaitAsync(TimeSpan.FromSeconds(8), token);
            // Ready is a protocol handshake. Require native attachment independently.
            while (!_embeddedHost.HasAttachedGame && !run.IsCompleted && DateTime.UtcNow < attachmentDeadline)
                await Task.Delay(25, token);
            if (!_embeddedHost.HasAttachedGame)
                throw new InvalidOperationException("The trusted renderer did not attach to the native Games surface.");
        }
        catch
        {
            if (ReferenceEquals(_authoringBridge, bridge) && bridge is not null) await StopEngineAuthoringAsync();
            else
            {
                cancellation.Cancel();
                if (bridge is not null) await bridge.DisposeAsync();
                lease?.Dispose(); cancellation.Dispose();
                _authoringVisible = false;
            }
            throw;
        }
    }

    private GamesAuthoringProjectionResult BuildEngineAuthoringProjection(GodotSceneDocument document,
        string sceneId, IReadOnlyDictionary<string, string> textures, GamesAuthoringScriptLiterals? runtimeOnly)
    {
        var view = _activeView == "ui" ? GodotAuthoringView.Ui : GodotAuthoringView.TwoD;
        var tool = _sceneViewport.Tool switch
        {
            GamesSceneTool.Move => GodotAuthoringTool.Move,
            GamesSceneTool.Pan when view == GodotAuthoringView.TwoD => GodotAuthoringTool.Pan,
            GamesSceneTool.Rotate when view == GodotAuthoringView.TwoD => GodotAuthoringTool.Rotate,
            GamesSceneTool.Scale when view == GodotAuthoringView.TwoD => GodotAuthoringTool.Scale,
            _ => _engineResizeTool ? GodotAuthoringTool.Resize : GodotAuthoringTool.Select
        };
        var canvas = _sceneViewport.HudCanvasSize;
        var result = GamesAuthoringProjection.Build(document, view, sceneId, checked(++_authoringSequence), _sourceRevision,
            new(canvas.Width, canvas.Height), _selectedSceneNode, tool, AuthoringTheme(), textures, runtimeOnly);
        var key = document.ProjectRoot + "\0" + document.SceneRelativePath;
        if (_authoringCameraSceneKey != key) { _authoringCameraSceneKey = key; _authoringCamera = new(new(0, 0)); }
        return result.State is { } state && view == GodotAuthoringView.TwoD
            ? result with { State = state with { Camera = _authoringCamera } } : result;
    }

    private GodotAuthoringTheme AuthoringTheme()
    {
        GodotAuthoringColor Read(string key, Color fallback)
        {
            var color = this.TryFindResource(key, out var value) && value is ISolidColorBrush brush ? brush.Color : fallback;
            return new(color.R / 255d, color.G / 255d, color.B / 255d, color.A / 255d);
        }
        var accent = Read("CuiAccentBrush", Color.FromRgb(98, 190, 255));
        return new(Read("CuiWorkspaceBrush", Color.FromRgb(22, 25, 32)), Read("CuiBorderBrush", Color.FromRgb(65, 73, 87)),
            accent, accent with { A = .12 });
    }

    private bool _engineResizeTool;
    private string EnginePublicationKey() => (_sceneDocument?.SourceSha256 ?? "") + "\0" + _activeView + "\0"
        + _selectedSceneNode + "\0" + _sceneViewport.Tool + "\0" + _engineResizeTool + "\0" + AuthoringTheme() + "\0" + _authoringCamera
        + "\0" + _sceneViewport.HudCanvasSize;

    private async Task PublishEngineAuthoringAsync(CancellationToken token)
    {
        Console.WriteLine($"[QA] Publish start updateDone={_authoringUpdate?.IsCompleted}");
        if (_authoringUpdate is { IsCompleted: false }) await _authoringUpdate;
        Console.WriteLine("[QA] Publish update-awaited");
        await PublishEngineAuthoringCoreAsync(token);
        Console.WriteLine("[QA] Publish done");
    }

    private async Task PublishEngineAuthoringCoreAsync(CancellationToken token)
    {
        var bridge = _authoringBridge;
        if (bridge is null || !WantsEngineAuthoring || _authoringSceneId is null) return;
        var document = _sceneDocument!;
        var key = EnginePublicationKey();
        var mayHaveScriptLiterals = document.Nodes.Any(IsAuthoringScriptLiteralCandidate);
        if (!mayHaveScriptLiterals && key == _authoringPublishedKey) return;
        // A drop can reference a PNG the renderer was not started with. Admit it into the
        // same private session instead of retiring a working preview with an admission error.
        if (!await AdmitEngineAuthoringTexturesAsync(bridge, document, token)) return;
        if (!ReferenceEquals(bridge, _authoringBridge) || !WantsEngineAuthoring || _authoringSceneId is null
            || _sceneDocument is not { } current || current.ProjectRoot != document.ProjectRoot
            || current.SceneRelativePath != document.SceneRelativePath || current.SourceSha256 != document.SourceSha256)
            return;
        var revision = _sourceRevision;
        using var runtimeOnly = mayHaveScriptLiterals ? await ReadAuthoringScriptLiteralsAsync(current, token) : null;
        if (!ReferenceEquals(bridge, _authoringBridge) || !WantsEngineAuthoring || _authoringSceneId is null
            || !ReferenceEquals(_sceneDocument, current) || _sourceRevision != revision)
            return;
        runtimeOnly?.DemandCurrent();
        key = EnginePublicationKey();
        if (runtimeOnly?.PublicationStamp() is { Length: > 0 } stamp) key += "\0saved-script:" + stamp;
        if (key == _authoringPublishedKey) return;
        var projection = BuildEngineAuthoringProjection(current, _authoringSceneId, _authoringTextures, runtimeOnly);
        if (projection.State is null)
        {
            _authoringNotice = string.Join(" ", projection.Warnings);
            throw new InvalidDataException(_authoringNotice);
        }
        var state = projection.State;
        runtimeOnly?.DemandCurrent();
        _authoringPublication = null;
        await bridge.PublishAsync(state, token);
        if (!ReferenceEquals(_authoringBridge, bridge) || !WantsEngineAuthoring) return;
        _authoringPublication = new(bridge, state, current.ProjectRoot, current.SceneRelativePath, current.SourceSha256);
        _authoringPublishedKey = key;
        _authoringNotice = string.Join(" ", projection.Warnings);
        RefreshEngineHudGeometry();
    }

    /// <summary>
    /// Admits PNGs that a live scene references but this renderer session was not started with.
    /// The project-scoped preview path supplies bounded PNG bytes and their real dimensions; the
    /// bridge re-checks its per-file and session limits before the identity can be published.
    /// A texture that cannot be admitted leaves the last working preview in place.
    /// </summary>
    private async Task<bool> AdmitEngineAuthoringTexturesAsync(GodotAuthoringBridge bridge,
        GodotSceneDocument document, CancellationToken token)
    {
        IReadOnlyList<string> requests;
        try { requests = GamesAuthoringProjection.GetTextureRequests(document); }
        catch (InvalidDataException error) { ReportAuthoringAdmission(error.Message); return false; }
        var missing = requests.Where(relative => !_authoringTextures.ContainsKey(relative)).ToArray();
        if (missing.Length == 0) return true;
        if (_workspace is not IGodotProjectFileOperations operations)
        { ReportAuthoringAdmission("Texture admission is unavailable for this project."); return false; }
        var assets = new List<GodotAuthoringAsset>();
        var admitted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var relative in missing)
        {
            token.ThrowIfCancellationRequested();
            GodotAssetPreview preview;
            try { preview = await operations.ReadAssetPreviewAsync(document.ProjectRoot, relative, token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { ReportAuthoringAdmission(relative + ": " + error.Message); return false; }
            if (preview.MimeType != "image/png")
            { ReportAuthoringAdmission("The authoring renderer currently admits PNG textures: " + relative); return false; }
            var id = "texture_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative))).ToLowerInvariant();
            admitted[relative] = id;
            assets.Add(new(id, preview.Bytes));
        }
        await bridge.AdmitAsync(assets, token);
        if (!ReferenceEquals(bridge, _authoringBridge) || !WantsEngineAuthoring) return false;
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in _authoringTextures) textures[pair.Key] = pair.Value;
        foreach (var pair in admitted) textures[pair.Key] = pair.Value;
        _authoringTextures = textures;
        return true;
    }

    private void ReportAuthoringAdmission(string message)
    {
        _authoringNotice = message;
        if (!_disposed && _controls.TryGetValue("status", out _)) Label("status", message);
    }

    private void QueueEngineAuthoringUpdate()
    {
        if (_busy || _disposed || _retiring || _authoringBridge is null) return;
        _authoringUpdateRequested = true;
        if (_authoringUpdate is { IsCompleted: false }) return;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _authoringUpdate = PumpEngineAuthoringAsync(start.Task); start.SetResult();
    }

    private async Task PumpEngineAuthoringAsync(Task start)
    {
        await start;
        Console.WriteLine("[QA] Pump start");
        try
        {
            while (_authoringUpdateRequested && !_busy && !_disposed && !_retiring && _authoringBridge is not null)
            {
                _authoringUpdateRequested = false;
                var bridge = _authoringBridge; var cancellation = _authoringCancellation;
                if (bridge is null || cancellation is null) break;
                Console.WriteLine("[QA] Pump iter authorize-start");
                await _authorize(cancellation.Token);
                Console.WriteLine("[QA] Pump iter authorize-done publish-start");
                cancellation.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(bridge, _authoringBridge) || !ReferenceEquals(cancellation, _authoringCancellation)) break;
                await PublishEngineAuthoringCoreAsync(cancellation.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _authoringNotice = "The authoring surface could not update: " + error.Message;
            if (!_disposed) Label("status", _authoringNotice);
            _authoringCancellation?.Cancel();
        }
        finally { ScheduleEngineProposalDispatch(); }
    }

    private void ReceiveEngineProposal(GodotAuthoringBridge bridge, GodotAuthoringProposal proposal)
    {
        if (_disposed || _retiring || !WantsEngineAuthoring || !ReferenceEquals(bridge, _authoringBridge)) return;
        if (proposal is GodotAuthoringPointerDownProposal)
        {
            if (_authoringPublication is { } publication && IsEnginePublicationCurrent(publication, proposal))
                _sceneTreePopup?.OnViewportPointerDown();
            return; // This only updates chrome; it must not occupy an edit dispatch slot.
        }
        // An edit can immediately follow the engine's selection acknowledgement.
        // Marshal first, then wait for the publishing action to finish and revalidate
        // against its installed publication. Never mutate a draft inside that action.
        if (_engineProposals.Count == 32) _engineProposals.Dequeue();
        _engineProposals.Enqueue((bridge, proposal));
        ScheduleEngineProposalDispatch();
    }

    private void ScheduleEngineProposalDispatch()
    {
        if (_engineProposalDispatchQueued || _engineProposals.Count == 0 || _disposed || _retiring) return;
        _engineProposalDispatchQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _engineProposalDispatchQueued = false;
            if (_busy || _authoringUpdate is { IsCompleted: false } || _disposed || _retiring) return;
            while (_engineProposals.TryDequeue(out var pending))
            {
                if (!ReferenceEquals(pending.Bridge, _authoringBridge) || !WantsEngineAuthoring
                    || _authoringPublication is not { } published || !IsEnginePublicationCurrent(published, pending.Proposal)) continue;
                _pendingEngineProposal = pending.Proposal; _pendingEnginePublication = published;
                _ = ActAsync("apply-engine-proposal");
                break;
            }
        });
    }

    private bool IsEnginePublicationCurrent(AuthoringPublication published, GodotAuthoringProposal proposal) =>
        ReferenceEquals(_authoringBridge, published.Bridge) && published.State.SceneId == proposal.SceneId
        && published.State.Sequence == proposal.Sequence && published.State.Revision == proposal.Revision
        && _sourceRevision == proposal.Revision && _sceneDocument?.ProjectRoot == published.ProjectRoot
        && _sceneDocument.SceneRelativePath == published.SceneRelativePath && _sceneDocument.SourceSha256 == published.SourceSha
        && Input("source").Text == _sceneDocument.SourceText;

    private async Task ApplyEngineProposalAsync()
    {
        var proposal = _pendingEngineProposal; var published = _pendingEnginePublication;
        _pendingEngineProposal = null; _pendingEnginePublication = null;
        if (proposal is null || published is null || !WantsEngineAuthoring || !IsEnginePublicationCurrent(published, proposal))
            throw new InvalidOperationException("The scene changed before the engine gesture was accepted. Its draft was preserved.");
        if (proposal is GodotAuthoringCameraProposal camera)
        {
            if (_activeView != "2d") throw new InvalidOperationException("Camera navigation belongs to the 2D viewport.");
            _authoringCamera = new(camera.Offset, camera.Zoom);
            return;
        }
        if (proposal is GodotAuthoringSelectProposal selection)
        {
            if (selection.NodeId is not null) _ = _sceneDocument!.GetNode(selection.NodeId);
            _selectedSceneNode = selection.NodeId;
            _sceneViewport.SelectedPath = selection.NodeId;
            if (selection.NodeId is null) ClearSceneSelection();
            else { _selectionCleared = false; _selectionClearedScene = null; }
            PresentAuthoring();
            await RememberSceneSelectionAsync();
            return;
        }
        var nodeId = proposal switch
        {
            GodotAuthoringMoveProposal move => move.NodeId, GodotAuthoringResizeProposal size => size.NodeId,
            GodotAuthoringRotateProposal turn => turn.NodeId, GodotAuthoringScaleProposal scale => scale.NodeId,
            _ => null
        };
        if (nodeId is null || nodeId != _selectedSceneNode || nodeId != published.State.SelectedNodeId
            || published.State.Nodes.FirstOrDefault(x => x.Id == nodeId)?.Editable != true)
            throw new InvalidOperationException("Select an editable node before transforming it.");
        switch (proposal)
        {
            case GodotAuthoringMoveProposal { Position: { } position }:
                EditScene((document, node) => document.SetPosition(document.SourceText, node.Identity, new Vector3((float)position.X, (float)position.Y, 0)));
                break;
            case GodotAuthoringMoveProposal { Offsets: { } offsets }:
                ApplyEngineControlBounds(offsets); break;
            case GodotAuthoringResizeProposal resize:
                ApplyEngineControlBounds(resize.Offsets); break;
            case GodotAuthoringRotateProposal turn:
                EditScene((document, node) =>
                {
                    if (node.RotationDegrees is not { } rotation) throw new InvalidOperationException("This entity's stored basis cannot be rotated.");
                    return document.SetRotationDegrees(document.SourceText, node.Identity, new Vector3(0, 0, rotation.Z + (float)turn.Degrees));
                });
                break;
            case GodotAuthoringScaleProposal size:
                EditScene((document, node) =>
                {
                    if (node.Scale is not { X: > 0, Y: > 0 } scale) throw new InvalidOperationException("This entity's stored basis cannot be scaled.");
                    return document.SetScale(document.SourceText, node.Identity, new Vector3(scale.X * (float)size.Factor, scale.Y * (float)size.Factor, 1));
                });
                break;
        }
    }

    private void ApplyEngineControlBounds(GodotAuthoringEdges offsets) => EditScene((document, node) =>
        document.SetControlOffsets(document.SourceText, node.Identity, offsets.Left, offsets.Top, offsets.Right, offsets.Bottom));

    private void ZoomEngineAuthoring(double factor)
    {
        if (!_authoringVisible || _activeView != "2d") throw new InvalidOperationException("Open the 2D authoring viewport before changing its zoom.");
        _authoringCamera = CalculateAuthoringZoom(_authoringCamera, _sceneViewport.HudCanvasSize, factor);
    }

    internal static GodotAuthoringCamera CalculateAuthoringZoom(GodotAuthoringCamera current, Avalonia.Size canvas, double factor)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!double.IsFinite(factor) || factor <= 0 || !double.IsFinite(current.Zoom) || current.Zoom is < .01 or > 100
            || !double.IsFinite(current.Offset.X) || !double.IsFinite(current.Offset.Y)
            || Math.Abs(current.Offset.X) > 1_000_000 || Math.Abs(current.Offset.Y) > 1_000_000
            || !double.IsFinite(canvas.Width) || !double.IsFinite(canvas.Height)
            || canvas.Width is < 1 or > 8192 || canvas.Height is < 1 or > 8192)
            throw new InvalidDataException("The authoring camera, canvas and zoom factor must be finite and within their supported bounds.");
        var next = Math.Clamp(current.Zoom * factor, .01, 100);
        var center = new GodotAuthoringVector(canvas.Width / 2, canvas.Height / 2);
        var ratio = next / current.Zoom;
        // Keep the entire candidate inside protocol bounds before publishing it.
        // At the edge, clamp exactly as Frame does rather than storing an invalid
        // camera that would stop the renderer and poison this scene's next launch.
        var x = center.X - (center.X - current.Offset.X) * ratio;
        var y = center.Y - (center.Y - current.Offset.Y) * ratio;
        return new(new(Math.Clamp(x, -1_000_000, 1_000_000), Math.Clamp(y, -1_000_000, 1_000_000)), next);
    }

    private void FrameEngineAuthoring()
    {
        if (_activeView == "ui") return; // The UI surface already fits the exact authored project canvas.
        var layout = _authoringBridge?.LastAppliedLayout;
        var publication = _authoringPublication;
        if (layout is null || publication is null || layout.SceneId != publication.State.SceneId
            || layout.Sequence != publication.State.Sequence || layout.Revision != publication.State.Revision)
            throw new InvalidOperationException("Wait for the engine's layout before framing the scene.");
        var points = layout.Nodes.Where(node => node.Visible && GamesAuthoringProjection.IsWorldCanvasItem(publication.State, node.Id))
            .SelectMany(node => node.Corners).ToArray();
        if (points.Length == 0) throw new InvalidOperationException("The engine reported no visible scene bounds to frame.");
        var current = publication.State.Camera ?? new GodotAuthoringCamera(new(0, 0));
        var minX = (points.Min(point => point.X) - current.Offset.X) / current.Zoom;
        var maxX = (points.Max(point => point.X) - current.Offset.X) / current.Zoom;
        var minY = (points.Min(point => point.Y) - current.Offset.Y) / current.Zoom;
        var maxY = (points.Max(point => point.Y) - current.Offset.Y) / current.Zoom;
        var canvas = _sceneViewport.HudCanvasSize;
        var zoom = Math.Clamp(Math.Min(Math.Max(1, canvas.Width - 64) / Math.Max(1, maxX - minX),
            Math.Max(1, canvas.Height - 64) / Math.Max(1, maxY - minY)), .01, 100);
        var x = canvas.Width / 2 - (minX + maxX) * .5 * zoom;
        var y = canvas.Height / 2 - (minY + maxY) * .5 * zoom;
        _authoringCamera = new(new(Math.Clamp(x, -1_000_000, 1_000_000), Math.Clamp(y, -1_000_000, 1_000_000)), zoom);
    }

    internal Task StopEngineAuthoringAsync()
    {
        if (_authoringStop is { IsCompleted: false }) return _authoringStop;
        if (_authoringBridge is null) return Task.CompletedTask;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _authoringStop = StopEngineAuthoringCoreAsync(start.Task, _authoringBridge); start.SetResult();
        return _authoringStop;
    }

    private async Task StopEngineAuthoringCoreAsync(Task start, GodotAuthoringBridge bridge)
    {
        await start;
        _authoringPublication = null; _authoringUpdateRequested = false; _engineProposals.Clear();
        // Mark the bridge as disposing before cancelling its owned run. The
        // old order could let the execution observer report an intentional
        // navigation/retirement as an unexpected engine exit.
        var disposal = bridge.DisposeAsync();
        _authoringCancellation?.Cancel();
        await disposal; // Owned run joins before private files or the native lease can be released.
        if (_authoringUpdate is { } update) await update;
        _authoringLease?.Dispose(); _authoringLease = null;
        _authoringCancellation?.Dispose(); _authoringCancellation = null;
        _authoringBridge = null; _authoringRunner = null; _authoringRun = null;
        _authoringPublishedKey = null; _authoringSceneKey = null; _authoringSceneId = null;
        _authoringTextures = new Dictionary<string, string>(); _authoringVisible = false;
        if (!_disposed) PresentAuthoring();
    }
}
