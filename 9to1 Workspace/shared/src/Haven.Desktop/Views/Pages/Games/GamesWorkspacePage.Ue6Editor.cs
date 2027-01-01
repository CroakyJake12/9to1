using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Haven.Infrastructure.Games.Unreal;
using Haven.SceneGraph;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Real Unreal Engine 6 editor session hosted inside the Games CUI workspace.
/// Launches only the UnrealEditor process started for the open canonical project, adopts
/// that process's X11 window into a native host, and drives the same editor through the
/// authenticated UE6 bridge (Scene Graph entities/components/properties/transforms,
/// selection, transactions undo/redo, save and PIE Play/Pause/Resume/Stop). A different
/// manually-started editor is never killed or attached by this session.</summary>
internal sealed partial class GamesWorkspacePage
{
    private sealed record Ue6EntityRow(string Id, string Name, string? ParentId, double[] Position, double[] Rotation, double[] Scale)
    {
        public override string ToString() => Name + (ParentId is null ? " · root" : " · child");
    }

    private sealed record Ue6PropertyRow(string Name, string RawName, string Type, string Value, bool Overridden)
    {
        public override string ToString() => Name + " · " + Type + " = " + (Value.Length > 60 ? Value[..60] + "…" : Value);
    }

    private sealed record Ue6ComponentRow(string Id, string Name, string ClassName, string ClassPath, Ue6PropertyRow[] Properties)
    {
        public override string ToString() => Name + " · " + ClassName;
    }

    private bool _ue6EditorOpen;
    private readonly ContentControl _ue6EditorHost = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly UnrealEmbeddedEditorHost _ue6NativeHost = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private Border? _ue6ViewportPlaceholder;
    private TextBlock? _ue6ViewportPlaceholderText;
    private TextBlock? _ue6StatusText;
    private TextBlock? _ue6NoticeText;
    private Control? _ue6RetryButton;
    private string _ue6Failure = "";
    private TextBlock? _ue6InspectorNote;
    private TextBlock? _ue6EntityCount;
    private ListBox? _ue6EntityList;
    private ListBox? _ue6ComponentList;
    private ListBox? _ue6PropertyList;
    private ComboBox? _ue6ClassSelect;
    private TextBox? _ue6NewEntityName;
    private TextBox? _ue6PropertyValue;
    private readonly Dictionary<string, TextBox> _ue6TransformFields = new(StringComparer.Ordinal);
    private Ue6EditorBridgeClient? _ue6Bridge;
    private Ue6EditorLaunch? _ue6Launch;
    private CancellationTokenSource? _ue6SessionCts;
    private DispatcherTimer? _ue6PollTimer;
    private string _ue6Notice = "";
    private string _ue6EngineVersion = "";
    private string _ue6Level = "";
    private bool _ue6Busy, _ue6Playing, _ue6Paused, _ue6Polling, _ue6StatusConfirmed;
    private int _ue6Pid;
    private List<Ue6EntityRow> _ue6Entities = [];
    private List<Ue6ComponentRow> _ue6Components = [];
    private List<Ue6PropertyRow> _ue6Properties = [];
    private Ue6EntityRow? _ue6SelectedEntity;
    private Ue6ComponentRow? _ue6SelectedComponent;
    private Ue6PropertyRow? _ue6SelectedProperty;
    private List<string> _ue6ClassNames = [];
    private bool _ue6UpdatingLists;

    private void SetUe6Notice(string message)
    {
        _ue6Notice = message;
        if (_ue6NoticeText is not null)
        {
            _ue6NoticeText.Text = message;
            _ue6NoticeText.IsVisible = !string.IsNullOrWhiteSpace(message);
        }
        if (_ue6StatusText is not null) UpdateUe6StatusLine();
    }

    private void UpdateUe6StatusLine()
    {
        if (_ue6StatusText is null) return;
        var connection = HasLiveUe6Session ? "Editor connected (pid " + _ue6Pid + ")" : _ue6Launch is { HasExited: false } ? "Starting editor (pid " + _ue6Pid + ")" : "Editor session closed";
        var play = !HasLiveUe6Session || !_ue6StatusConfirmed ? "Status unavailable" : _ue6Playing ? (_ue6Paused ? "Paused" : "Playing") : "Editing";
        _ue6StatusText.Text = "Unreal Engine " + (_ue6EngineVersion.Length > 0 ? _ue6EngineVersion : "6") + " · " + connection +
            (_ue6Level.Length > 0 ? " · " + _ue6Level : "") + " · " + play;
    }

    private bool _ue6Starting, _ue6Closing;
    private Task? _ue6OpeningTask, _ue6CloseTask;

    private Task OpenUe6EditorSessionAsync()
    {
        if (_ue6Starting || _ue6Closing || _loadingProject || _retiring || _disposed || _busy || _ue6EditorOpen ||
            _canonicalProjectRoot is null || _canonicalProject is null || !CanLeaveResource()) return Task.CompletedTask;
        _ue6Starting = true;
        return _ue6OpeningTask = StartQualifiedEditorAsync();
    }

    private async Task StartQualifiedEditorAsync()
    {
        try { await StartEditorCoreAsync(); }
        finally { _ue6Starting = false; }
    }

    private async Task StartEditorCoreAsync()
    {
        if (_canonicalProjectRoot is null || _canonicalProject is null || _busy || _retiring || _disposed || _ue6EditorOpen) return;
        if (_ue6Launch is not null || _ue6Bridge is not null)
        {
            // A session is still running though its overlay was hidden with Back to project:
            // bring the same session and embedded editor window back instead of launching another editor.
            _creationGalleryOpen = false;
            _componentDirectoryOpen = false;
            _creationGalleryHost.Content = null;
            _componentDirectoryHost.Content = null;
            _ue6EditorOpen = true;
            Present();
            if (_ue6SessionCts is not null)
                await ResumeUe6EditorEmbedAsync(_ue6SessionCts.Token);
            return;
        }
        _creationGalleryOpen = false;
        _componentDirectoryOpen = false;
        _creationGalleryHost.Content = null;
        _componentDirectoryHost.Content = null;
        _ue6EditorOpen = true;
        _ue6Failure = "";
        _ue6Notice = "Starting Unreal Engine 6 for " + _canonicalProject.Name + "…";
        _ue6EngineVersion = "";
        _ue6Level = "";
        _ue6StatusConfirmed = false;
        _ue6Playing = false;
        _ue6Paused = false;
        _ue6Entities = [];
        _ue6Components = [];
        _ue6Properties = [];
        _ue6SelectedEntity = null;
        _ue6SelectedComponent = null;
        _ue6SelectedProperty = null;
        _ue6SessionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            BuildUe6EditorSurface();
            Present();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _ue6EditorOpen = false;
            _ue6Failure = error.Message;
            _ue6Notice = "Unreal Engine 6 editor surface could not be built: " + error.Message;
            _canonicalNotice = "UE6 editor surface failed: " + error.Message;
            try { _ue6SessionCts?.Dispose(); } catch (Exception) { }
            _ue6SessionCts = null;
            if (!_disposed) Present();
            return;
        }
        var token = _ue6SessionCts.Token;
        var root = _canonicalProjectRoot;
        try
        {
            await _authorize(token);
            if (!_engineCatalog.Get(GameEngineKind.Unreal).CanAuthorProjects)
                throw new Ue6EditorBridgeException("editor_unavailable", "A qualified UE6 checkout is required to start a session.");
            var verified = Ue6EngineProbe.Discover().Qualify();
            if (!verified.EditorAvailable)
                throw new Ue6EditorBridgeException("editor_unavailable", verified.UnavailableReason ?? "Check the UE6 installation.");
            var current = await _canonicalStore.OpenProjectAsync(root, token);
            if (!GameEngineFoundation.IsQualifiedRevision(current.Engine.Revision))
                throw new Ue6EditorBridgeException("engine_mismatch", "This project requires a different UE6 revision. No editor was started.");
            if (current.Id != _canonicalProject.Id || _canonicalProjectRoot != root)
                throw new Ue6EditorBridgeException("project_changed", "Reopen the game before starting the editor.");
            var projectFiles = Directory.EnumerateFiles(root, "*.uproject", SearchOption.TopDirectoryOnly).Take(2).ToArray();
            if (projectFiles.Length > 1 || projectFiles.Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new Ue6EditorBridgeException("project_ambiguous", "Use a single, unlinked UE6 project file in this game.");
            var projectFile = projectFiles.FirstOrDefault();
            if (projectFile is null)
            {
                SetUe6Notice("Creating the UE6 project skeleton for " + _canonicalProject.Name + "…");
                var layout = await GamesUe6ProjectScaffold.EnsureAsync(root, null, token);
                projectFile = layout.ProjectFile;
            }
            token.ThrowIfCancellationRequested();
            await _authorize(token);
            token.ThrowIfCancellationRequested();
            var launch = Ue6EditorProcess.Start(root, projectFile, verified.Root);
            _ue6Launch = launch;
            _ue6Pid = launch.Process.Id;
            SetUe6Notice("Unreal Editor started (pid " + _ue6Pid + "). Waiting for the authenticated 9to1 bridge handshake…");
            await Ue6EditorProcess.WaitForHandshakeAsync(launch, TimeSpan.FromSeconds(600), token, elapsed =>
            {
                if (!_ue6EditorOpen || _disposed) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_ue6EditorOpen || _disposed || _ue6Launch is null) return;
                    SetUe6Notice("Unreal Editor started (pid " + _ue6Pid + "). Waiting for the authenticated 9to1 bridge handshake… " +
                        (int)elapsed.TotalSeconds + "s elapsed" +
                        (elapsed.TotalSeconds >= 40 ? ". A first launch in a new profile compiles engine shaders; this can take several minutes." : ""));
                });
            });
            token.ThrowIfCancellationRequested();
            var client = new Ue6EditorBridgeClient();
            await client.ConnectAsync(launch.HandshakePath, token);
            _ue6Bridge = client;
            _ue6EngineVersion = client.Welcome?.EngineVersion ?? "";
            await EnsureUe6ProjectLevelAsync(client, root, token);
            SetUe6Notice("Connected to Unreal Engine 6. Attaching the real editor window inside the 9to1 surface…");
            _ue6NativeHost.IsVisible = true;
            var attached = await _ue6NativeHost.AttachAsync(launch.Process, TimeSpan.FromSeconds(25), token);
            if (attached)
            {
                _ue6NativeHost.IsVisible = true;
                _ue6NativeHost.HideSecondaryWindows();
                if (_ue6ViewportPlaceholder is not null) _ue6ViewportPlaceholder.IsVisible = false;
            }
            else if (_ue6ViewportPlaceholderText is not null)
            {
                _ue6NativeHost.IsVisible = false;
                _ue6ViewportPlaceholderText.Text = "Unreal Editor opened in a separate window. You can still use the controls here.";
            }
            if (_ue6RetryButton is not null) _ue6RetryButton.IsVisible = false;
            await RefreshUe6Async(token);
            SetUe6Notice(attached
                ? "Unreal Engine 6 editor embedded. Scene Tree, Inspector, transforms, undo/redo, Save and Play operate on the real editor through the authenticated bridge."
                : "Connected to Unreal Engine 6, but the editor window could not be embedded in this session. Bridge controls remain active.");
            StartUe6Polling();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_ue6Closing) await StopEditorCoreAsync();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var launch = _ue6Launch;
            var bridge = _ue6Bridge;
            _ue6Launch = null;
            _ue6Bridge = null;
            if (launch is not null) await Ue6EditorProcess.StopAsync(launch, bridge, CancellationToken.None);
            else if (bridge is not null) await bridge.DisposeAsync();
            try { _ue6NativeHost.Detach(); } catch (Exception) { }
            _ue6NativeHost.IsVisible = false;
            _ue6Failure = error.Message;
            _ue6Pid = 0;
            _ue6StatusConfirmed = false;
            _ue6Playing = false;
            _ue6Paused = false;
            try { _ue6SessionCts?.Dispose(); } catch (Exception) { }
            _ue6SessionCts = null;
            if (_ue6ViewportPlaceholderText is not null)
                _ue6ViewportPlaceholderText.Text = "The Unreal Engine 6 editor session did not start: " + error.Message;
            if (_ue6RetryButton is not null) _ue6RetryButton.IsVisible = true;
            SetUe6Notice("Unreal Engine 6 editor session failed: " + error.Message);
            _canonicalNotice = "UE6 editor session failed: " + error.Message;
            UpdateUe6StatusLine();
        }
        finally
        {
            if (!_disposed) Present();
        }
    }

    /// <summary>Hides the UE6 editor overlay while keeping the launched editor process and
    /// authenticated bridge alive, so authoring tools (the creation gallery) can use the live
    /// editor to create native UE6 assets and the editor tab can return to the same session.</summary>
    private void HideUe6EditorToProject()
    {
        if (!_ue6EditorOpen) return;
        _ue6NativeHost.Suspend();
        _ue6EditorOpen = false;
        if (!_disposed) Present();
    }

    private async Task ResumeUe6EditorEmbedAsync(CancellationToken token)
    {
        if (!_ue6EditorOpen || _disposed || _ue6Launch is not { HasExited: false }) return;
        if (_ue6NativeHost.HasAttachedEditor)
        {
            _ue6NativeHost.IsVisible = true;
            if (_ue6ViewportPlaceholder is not null) _ue6ViewportPlaceholder.IsVisible = false;
            _ue6NativeHost.HideSecondaryWindows();
            return;
        }
        try
        {
            var attached = await _ue6NativeHost.AttachAsync(_ue6Launch.Process, TimeSpan.FromSeconds(8), token);
            if (attached && _ue6EditorOpen)
            {
                _ue6NativeHost.IsVisible = true;
                _ue6NativeHost.HideSecondaryWindows();
                if (_ue6ViewportPlaceholder is not null) _ue6ViewportPlaceholder.IsVisible = false;
                if (_ue6RetryButton is not null) _ue6RetryButton.IsVisible = false;
                _ue6Failure = "";
                SetUe6Notice("Unreal Engine 6 editor window embedded. Scene Tree, Inspector, transforms, undo/redo, Save and Play operate on the real editor through the authenticated bridge.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    private bool HasLiveUe6Session => _ue6Bridge is { IsConnected: true } && _ue6Launch is { HasExited: false } && _ue6SessionCts is not null;

    private static readonly Dictionary<string, string> Ue6AssetFolders = new(StringComparer.Ordinal)
    {
        ["material.base"] = "Materials",
        ["material.object"] = "Materials",
        ["sound.effect"] = "Audio",
        ["sound.looping"] = "Audio",
        ["sound.pgc"] = "Audio",
        ["vfx.niagara"] = "VFX",
        ["mesh.imported"] = "Meshes",
        ["mesh.modelled"] = "Meshes",
        ["animation.skeletal"] = "Animations",
        ["animation.object"] = "Animations",
        ["animation.graph"] = "Animations",
        ["animation.sequence"] = "Sequences",
        ["data.table"] = "Data",
        ["texture.2d"] = "Textures",
        ["other.video"] = "Media",
        ["other.font"] = "Fonts",
        ["other.data-asset"] = "Data",
        ["other.physical-material"] = "Physics"
    };

    private static readonly HashSet<string> Ue6SourceAssetKinds = new(StringComparer.Ordinal)
    {
        "texture.2d", "sound.effect", "sound.looping", "mesh.imported", "mesh.modelled",
        "animation.skeletal", "other.video", "other.font"
    };

    private static string Ue6AssetName(string name)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var character in (name ?? "").Trim())
            builder.Append(char.IsAsciiLetterOrDigit(character) || character == '_' ? character : '_');
        var text = builder.ToString().Trim('_');
        if (text.Length == 0) text = "Asset";
        if (char.IsAsciiDigit(text[0])) text = "A_" + text;
        return text.Length > 80 ? text[..80] : text;
    }

    /// <summary>After the canonical project resource has been written, also creates the matching
    /// native Unreal Engine 6 asset through the live editor bridge's AssetTools factory command
    /// when a UE6 editor session is running (including a session hidden with Back to project).</summary>
    private async Task<string> TryCreateUe6NativeAssetAsync(GamesCanonicalAssetRef asset, string tileId, string name, CancellationToken token)
    {
        if (!HasLiveUe6Session || _canonicalProject is null || _canonicalProjectRoot is null || _ue6Bridge is null || _ue6SessionCts is null)
            return "UE6 native asset: no editor session is running; open UE6 Editor to also create the engine asset.";
        var contentPlugin = GamesUe6ProjectScaffold.SafeProjectIdentifier(_canonicalProject.Name) + "Game";
        var folder = Ue6AssetFolders.TryGetValue(tileId, out var mapped) ? mapped : "Misc";
        var packagePath = "/" + contentPlugin + "/9to1/" + folder;
        var args = new Dictionary<string, JsonElement>
        {
            ["kind"] = SceneGraphDefinitionFactory.Json(tileId),
            ["name"] = SceneGraphDefinitionFactory.Json(Ue6AssetName(name)),
            ["packagePath"] = SceneGraphDefinitionFactory.Json(packagePath)
        };
        if (Ue6SourceAssetKinds.Contains(tileId))
        {
            var absolute = Path.GetFullPath(Path.Combine(_canonicalProjectRoot, asset.Path));
            var extension = Path.GetExtension(absolute);
            if (File.Exists(absolute) && extension is not (".json" or ".9json"))
                args["sourcePath"] = SceneGraphDefinitionFactory.Json(absolute);
        }
        try
        {
            var result = await _ue6Bridge.SendAsync("asset.create", args, token);
            _ue6NativeHost.HideSecondaryWindows();
            var assetPath = result.TryGetProperty("assetPath", out var pathElement) && pathElement.ValueKind == JsonValueKind.String
                ? pathElement.GetString() : packagePath + "/" + Ue6AssetName(name);
            var className = result.TryGetProperty("className", out var classElement) && classElement.ValueKind == JsonValueKind.String
                ? classElement.GetString() : "asset";
            return "UE6 native " + className + " created at " + assetPath + ".";
        }
        catch (Ue6EditorBridgeException error) when (error.Code is "canonical_only" or "source_required")
        {
            return "UE6 native asset: " + error.Message;
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            _ue6NativeHost.HideSecondaryWindows();
            return "UE6 native asset was not created: " + error.Message;
        }
    }

    private async Task EnsureUe6ProjectLevelAsync(Ue6EditorBridgeClient client, string root, CancellationToken token)
    {
        if (_canonicalProject is null) return;
        var status = await client.SendAsync("status", null, token);
        var current = status.TryGetProperty("currentLevel", out var level) && level.ValueKind == JsonValueKind.String
            ? level.GetString() ?? "" : "";
        var contentPlugin = GamesUe6ProjectScaffold.SafeProjectIdentifier(_canonicalProject.Name) + "Game";
        var mapPath = GamesUe6ProjectScaffold.MapPathForScene(contentPlugin, "Main");
        if (current.StartsWith(mapPath + ".", StringComparison.Ordinal)) return;
        var transient = current.Length == 0
            || current.StartsWith("/Temp/", StringComparison.Ordinal)
            || current.StartsWith("Untitled", StringComparison.OrdinalIgnoreCase);
        if (!transient) return;
        var mapFile = Path.Combine(root, "Plugins", contentPlugin, "Content", "Maps", "Main.umap");
        if (File.Exists(mapFile))
        {
            await client.SendAsync("level.open", new Dictionary<string, JsonElement>
            {
                ["path"] = SceneGraphDefinitionFactory.Json(mapPath),
                ["discardUnsaved"] = SceneGraphDefinitionFactory.Json(false)
            }, token);
        }
        else
        {
            await client.SendAsync("level.create", new Dictionary<string, JsonElement>
            {
                ["path"] = SceneGraphDefinitionFactory.Json(mapPath)
            }, token);
        }
    }

    private async Task RetryUe6EditorSessionAsync()
    {
        if (_busy || _disposed || _ue6Launch is not null || _ue6Bridge is not null) return;
        _ue6EditorOpen = false;
        await OpenUe6EditorSessionAsync();
    }

    internal Task CloseUe6EditorSessionAsync()
    {
        if (_ue6CloseTask is { IsCompleted: false }) return _ue6CloseTask;
        return _ue6CloseTask = StopQualifiedEditorAsync();
    }

    private async Task StopQualifiedEditorAsync()
    {
        _ue6Closing = true;
        try
        {
            _ue6SessionCts?.Cancel();
            if (_ue6OpeningTask is { IsCompleted: false } opening) await opening;
            await StopEditorCoreAsync();
        }
        finally { _ue6Closing = false; }
    }

    private async Task StopEditorCoreAsync()
    {
        if (!_ue6EditorOpen && _ue6Launch is null && _ue6Bridge is null) return;
        _ue6PollTimer?.Stop();
        _ue6PollTimer = null;
        try { _ue6SessionCts?.Cancel(); } catch (Exception) { }
        _ue6SessionCts?.Dispose();
        _ue6SessionCts = null;
        var launch = _ue6Launch;
        var bridge = _ue6Bridge;
        _ue6Launch = null;
        _ue6Bridge = null;
        try { _ue6NativeHost.Suspend(); } catch (Exception) { }
        _ue6NativeHost.IsVisible = false;
        if (launch is not null) await Ue6EditorProcess.StopAsync(launch, bridge, CancellationToken.None);
        else if (bridge is not null) await bridge.DisposeAsync();
        try { _ue6NativeHost.Detach(); } catch (Exception) { }
        _ue6EditorOpen = false;
        _ue6StatusConfirmed = false;
        _ue6Playing = false;
        _ue6Paused = false;
        _ue6Busy = false;
        _ue6Pid = 0;
        _ue6EditorHost.Content = null;
        _ue6StatusText = null;
        _ue6NoticeText = null;
        _ue6RetryButton = null;
        _ue6EntityList = null;
        _ue6ComponentList = null;
        _ue6PropertyList = null;
        _ue6InspectorNote = null;
        _ue6ViewportPlaceholder = null;
        _ue6ViewportPlaceholderText = null;
        _ue6EntityCount = null;
        _ue6ClassSelect = null;
        _ue6NewEntityName = null;
        _ue6PropertyValue = null;
        _ue6TransformFields.Clear();
        if (!_disposed) Present();
    }

    private void DisposeUe6EditorSession()
    {
        try { _ue6PollTimer?.Stop(); } catch (Exception) { }
        _ue6PollTimer = null;
        try { _ue6SessionCts?.Cancel(); } catch (Exception) { }
        _ue6SessionCts?.Dispose();
        _ue6SessionCts = null;
        try { _ue6NativeHost.Detach(); _ue6NativeHost.Dispose(); } catch (Exception) { }
        var bridge = _ue6Bridge;
        var launch = _ue6Launch;
        _ue6Bridge = null;
        _ue6Launch = null;
        if (bridge is not null)
        {
            try { bridge.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
        if (launch is not null)
        {
            try
            {
                if (!launch.HasExited)
                {
                    launch.Process.Kill(entireProcessTree: true);
                    launch.Process.WaitForExit(3000);
                }
            }
            catch (Exception) { }
        }
    }

    private void StartUe6Polling()
    {
        _ue6PollTimer?.Stop();
        _ue6PollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _ue6PollTimer.Tick += async (_, _) => await PollUe6StatusAsync();
        _ue6PollTimer.Start();
    }

    private async Task PollUe6StatusAsync()
    {
        if (_ue6Polling || _ue6Busy || _busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        _ue6Polling = true;
        var bridge = _ue6Bridge;
        var token = _ue6SessionCts.Token;
        try
        {
            var status = await bridge.SendAsync("status", null, token);
            if (token.IsCancellationRequested || !ReferenceEquals(bridge, _ue6Bridge) || _ue6Busy || _disposed) return;
            ApplyUe6Status(status);
            if (status.TryGetProperty("engineVersion", out var version) && version.ValueKind == JsonValueKind.String)
                _ue6EngineVersion = version.GetString() ?? _ue6EngineVersion;
            if (_ue6EditorOpen && !_ue6NativeHost.HasAttachedEditor && _ue6Launch is { HasExited: false } && _ue6SessionCts is not null)
            {
                try
                {
                    if (await _ue6NativeHost.AttachAsync(_ue6Launch.Process, TimeSpan.FromMilliseconds(500), _ue6SessionCts.Token))
                    {
                        _ue6NativeHost.IsVisible = true;
                        _ue6NativeHost.HideSecondaryWindows();
                        if (_ue6ViewportPlaceholder is not null) _ue6ViewportPlaceholder.IsVisible = false;
                        if (_ue6RetryButton is not null) _ue6RetryButton.IsVisible = false;
                        _ue6Failure = "";
                        SetUe6Notice("Unreal Engine 6 editor window embedded. Scene Tree, Inspector, transforms, undo/redo, Save and Play operate on the real editor through the authenticated bridge.");
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception) { }
            }
            else if (_ue6Launch is { HasExited: false })
            {
                _ue6NativeHost.HideSecondaryWindows();
            }
            UpdateUe6StatusLine();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Ue6EditorBridgeException error) when (error.Code is "editor_closed" or "connection_lost" or "not_connected" or "connection_failed")
        {
            _ue6Polling = false;
            if (ReferenceEquals(bridge, _ue6Bridge)) await HandleUe6ConnectionLostAsync(error.Message);
        }
        catch (IOException error)
        {
            _ue6Polling = false;
            if (ReferenceEquals(bridge, _ue6Bridge)) await HandleUe6ConnectionLostAsync(error.Message);
        }
        catch (Exception error) when (error is InvalidOperationException or Ue6EditorBridgeException)
        {
            if (!ReferenceEquals(bridge, _ue6Bridge) || token.IsCancellationRequested) return;
            _ue6StatusConfirmed = false;
            SetUe6Notice("Editor status unavailable. " + error.Message);
            UpdateUe6StatusLine();
        }
        finally { _ue6Polling = false; }
    }

    private async Task HandleUe6ConnectionLostAsync(string reason)
    {
        if (_ue6Bridge is null && _ue6Launch is null) return;
        _ue6PollTimer?.Stop();
        _ue6PollTimer = null;
        try { _ue6SessionCts?.Cancel(); } catch (Exception) { }
        try { _ue6SessionCts?.Dispose(); } catch (Exception) { }
        _ue6SessionCts = null;
        var launch = _ue6Launch;
        var bridge = _ue6Bridge;
        _ue6Launch = null;
        _ue6Bridge = null;
        if (_ue6EditorOpen) { try { _ue6NativeHost.Detach(); } catch (Exception) { } }
        else { try { _ue6NativeHost.Suspend(); } catch (Exception) { } }
        _ue6NativeHost.IsVisible = false;
        if (launch is not null) await Ue6EditorProcess.StopAsync(launch, bridge, CancellationToken.None);
        else if (bridge is not null) await bridge.DisposeAsync();
        try { _ue6NativeHost.Detach(); } catch (Exception) { }
        _ue6Failure = reason;
        _ue6Pid = 0;
        _ue6StatusConfirmed = false;
        _ue6Playing = false;
        _ue6Paused = false;
        if (_ue6ViewportPlaceholder is not null) _ue6ViewportPlaceholder.IsVisible = true;
        if (_ue6ViewportPlaceholderText is not null)
            _ue6ViewportPlaceholderText.Text = "The Unreal Engine 6 editor connection was lost: " + reason +
                " Start the editor again to open a new Unreal Editor session for this project.";
        if (_ue6RetryButton is not null) _ue6RetryButton.IsVisible = true;
        SetUe6Notice("Unreal Engine 6 editor session ended: " + reason);
        _canonicalNotice = "UE6 editor session ended: " + reason;
        UpdateUe6StatusLine();
    }

    private void BuildUe6EditorSurface()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Background = StudioBrush("CuiWorkspaceBrush", Color.Parse("#111214")) };
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 10, 16, 4) };
        var title = new StackPanel { Spacing = 2 };
        title.Children.Add(StudioText("Unreal Engine 6 Editor · " + (_canonicalProject?.Name ?? "Canonical project"), 17, FontWeight.Bold, "CuiTextBrush"));
        _ue6StatusText = StudioText("Starting editor…", 12.5, FontWeight.Medium, "CuiTextSoftBrush");
        title.Children.Add(_ue6StatusText);
        titleRow.Children.Add(title);
        var titleButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleButtons.Children.Add(StudioButton("Back to project", false, HideUe6EditorToProject, "arrow-left", compact: true));
        titleButtons.Children.Add(StudioButton("Close session", false, () => _ = CloseUe6EditorSessionAsync(), "close", compact: true));
        Grid.SetColumn(titleButtons, 1);
        titleRow.Children.Add(titleButtons);
        root.Children.Add(titleRow);

        var actionScroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(16, 4, 16, 8) };
        actions.Children.Add(StudioButton("Save", false, () => _ = RunUe6CommandAsync("save", null, "Saved dirty levels in Unreal Engine 6."), "save", compact: true));
        actions.Children.Add(StudioButton("Undo", false, () => _ = RunUe6CommandAsync("undo", null, "Undo sent to the Unreal Engine transactional stack."), "undo", compact: true));
        actions.Children.Add(StudioButton("Redo", false, () => _ = RunUe6CommandAsync("redo", null, "Redo sent to the Unreal Engine transactional stack."), "redo", compact: true));
        actions.Children.Add(StudioButton("Play", true, () => _ = RunUe6PlayAsync("play"), "play", compact: true));
        actions.Children.Add(StudioButton("Pause", false, () => _ = RunUe6PlayAsync("pause"), "pause", compact: true));
        actions.Children.Add(StudioButton("Resume", false, () => _ = RunUe6PlayAsync("resume"), "play", compact: true));
        actions.Children.Add(StudioButton("Stop", false, () => _ = RunUe6PlayAsync("stop"), "stop", compact: true));
        actions.Children.Add(StudioButton("Refresh scene", false, () => _ = RefreshUe6Async(_ue6SessionCts?.Token ?? CancellationToken.None), "refresh", compact: true));
        actions.Children.Add(StudioButton("Materialize scene", true, () => _ = MaterializeCanonicalSceneAsync(), "copy", compact: true));
        actions.Children.Add(StudioButton("Scene", false, () => _ = RunUe6CommandAsync("scene.describe", new Dictionary<string, JsonElement>
        {
            ["maxEntities"] = SceneGraphDefinitionFactory.Json(200),
            ["includeProperties"] = SceneGraphDefinitionFactory.Json(true)
        }, "Refreshed the real UE6 Scene Graph."), "layers", compact: true));
        actionScroll.Content = actions;
        Grid.SetRow(actionScroll, 1);
        root.Children.Add(actionScroll);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("270,*,330"), Margin = new Thickness(12, 0, 12, 12), ColumnSpacing = 10 };
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        body.Children.Add(BuildUe6ScenePanel());
        var viewport = BuildUe6Viewport();
        Grid.SetColumn(viewport, 1);
        body.Children.Add(viewport);
        var inspector = BuildUe6InspectorPanel();
        Grid.SetColumn(inspector, 2);
        body.Children.Add(inspector);
        _ue6EditorHost.Content = root;
    }

    private Control BuildUe6ScenePanel()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(StudioText("Scene Tree", 14, FontWeight.Bold, "CuiTextBrush"));
        _ue6EntityCount = StudioText("Connect to the editor to list Scene Graph entities.", 12, FontWeight.Normal, "CuiTextSoftBrush");
        stack.Children.Add(_ue6EntityCount);
        _ue6EntityList = new ListBox { MinHeight = 180, Height = 360, FontSize = 13 };
        _ue6EntityList.SelectionChanged += async (_, _) =>
        {
            if (_ue6UpdatingLists) return;
            _ue6SelectedEntity = _ue6EntityList.SelectedItem as Ue6EntityRow;
            PopulateUe6EntityDetails();
            if (_ue6SelectedEntity is not null) await SendUe6SelectionAsync(_ue6SelectedEntity.Id);
        };
        stack.Children.Add(_ue6EntityList);
        var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        _ue6NewEntityName = StudioInput("New entity name", "", _ => { });
        nameRow.Children.Add(_ue6NewEntityName);
        var addEntity = StudioButton("Add entity", false, () => _ = AddUe6EntityAsync(), "square-plus", compact: true);
        Grid.SetColumn(addEntity, 1);
        nameRow.Children.Add(addEntity);
        stack.Children.Add(nameRow);
        var entityActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        entityActions.Children.Add(StudioButton("Delete entity", false, () => _ = DeleteUe6EntityAsync(), "delete", compact: true));
        entityActions.Children.Add(StudioButton("New level", false, () => _ = CreateUe6LevelAsync(), "layers", compact: true));
        stack.Children.Add(entityActions);
        stack.Children.Add(StudioText("Entity operations wrap real Scene Graph editor transactions; Undo/Redo use Unreal's transactional stack.", 12, FontWeight.Normal, "CuiTextSoftBrush"));
        return StudioSurface(StudioScroll(stack), new Thickness(12), 14);
    }

    private Control BuildUe6Viewport()
    {
        var grid = new Grid { ClipToBounds = true };
        grid.SizeChanged += (_, _) =>
        {
            var bounds = grid.Bounds;
            if (bounds.Width >= 32 && bounds.Height >= 32)
                _ue6NativeHost.FallbackSize = ((int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height));
            if (_ue6NativeHost.HasAttachedEditor && _ue6NativeHost.IsVisible && _ue6ViewportPlaceholder is not null)
                _ue6ViewportPlaceholder.IsVisible = false;
        };
        grid.Children.Add(StudioSurface(new StackPanel(), new Thickness(0), 14));
        var placeholderContent = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        placeholderContent.Children.Add(StudioText("Unreal Engine 6", 24, FontWeight.Bold, "CuiTextBrush"));
        _ue6ViewportPlaceholderText = StudioText("Opening the project in Unreal Editor…", 13, FontWeight.Normal, "CuiTextSoftBrush", true, maxWidth: 480);
        placeholderContent.Children.Add(_ue6ViewportPlaceholderText);
        placeholderContent.Children.Add(StudioText("The first launch can take several minutes while shaders compile.", 12.5, FontWeight.Medium, "CuiTextSoftBrush", true, maxWidth: 480));
        _ue6RetryButton = StudioButton("Start editor again", true, () => _ = RetryUe6EditorSessionAsync(), "play", compact: true);
        _ue6RetryButton.HorizontalAlignment = HorizontalAlignment.Center;
        _ue6RetryButton.IsVisible = _ue6Failure.Length > 0;
        placeholderContent.Children.Add(_ue6RetryButton);
        _ue6ViewportPlaceholder = StudioSurface(placeholderContent, new Thickness(20), 14);
        grid.Children.Add(_ue6ViewportPlaceholder);
        _ue6NativeHost.IsVisible = false;
        if (_ue6NativeHost.Parent is Panel previousParent)
            previousParent.Children.Remove(_ue6NativeHost);
        grid.Children.Add(_ue6NativeHost);
        return grid;
    }

    private Control BuildUe6InspectorPanel()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(StudioText("Inspector", 14, FontWeight.Bold, "CuiTextBrush"));
        _ue6NoticeText = StudioText(_ue6Notice, 12, FontWeight.Medium, "CuiTextSoftBrush");
        _ue6NoticeText.IsVisible = !string.IsNullOrWhiteSpace(_ue6Notice);
        stack.Children.Add(_ue6NoticeText);
        _ue6InspectorNote = StudioText("Select an entity in the Scene Tree to inspect its transform and components.", 12, FontWeight.Normal, "CuiTextSoftBrush");
        stack.Children.Add(_ue6InspectorNote);
        stack.Children.Add(StudioText("Transform", 13, FontWeight.SemiBold, "CuiTextBrush"));
        foreach (var (rowName, fields) in new[]
        {
            ("Position", new[] { "pos-x", "pos-y", "pos-z" }),
            ("Rotation", new[] { "rot-pitch", "rot-yaw", "rot-roll" }),
            ("Scale", new[] { "scale-x", "scale-y", "scale-z" })
        })
        {
            var row = new StackPanel { Spacing = 3 };
            row.Children.Add(StudioText(rowName, 12, FontWeight.Medium, "CuiTextSoftBrush"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5 };
            for (var column = 0; column < 3; column++)
            {
                var key = fields[column];
                var normalized = key.Replace('-', '_');
                var box = StudioInput(key switch
                {
                    "pos-x" or "rot-pitch" or "scale-x" => "X / Pitch",
                    "pos-y" or "rot-yaw" or "scale-y" => "Y / Yaw",
                    _ => "Z / Roll"
                }, "", value => _ue6TransformFields[normalized].Text = value);
                AutomationProperties.SetName(box, "Transform " + key);
                _ue6TransformFields[normalized] = box;
                Grid.SetColumn(box, column);
                grid.Children.Add(box);
            }
            row.Children.Add(grid);
            stack.Children.Add(row);
        }
        var transformActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        transformActions.Children.Add(StudioButton("Apply transform", true, () => _ = ApplyUe6TransformAsync(), "check", compact: true));
        transformActions.Children.Add(StudioButton("Read transform", false, () => _ = RefreshUe6Async(_ue6SessionCts?.Token ?? CancellationToken.None), "refresh", compact: true));
        stack.Children.Add(transformActions);
        stack.Children.Add(StudioText("Components", 13, FontWeight.SemiBold, "CuiTextBrush"));
        _ue6ComponentList = new ListBox { MinHeight = 90, MaxHeight = 160, FontSize = 12.5 };
        _ue6ComponentList.SelectionChanged += (_, _) =>
        {
            if (_ue6UpdatingLists) return;
            _ue6SelectedComponent = _ue6ComponentList.SelectedItem as Ue6ComponentRow;
            PopulateUe6Properties();
        };
        stack.Children.Add(_ue6ComponentList);
        var classRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        _ue6ClassSelect = new ComboBox { MinHeight = 34, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Stretch };
        _ue6ClassSelect.SelectionChanged += (_, _) => { };
        classRow.Children.Add(_ue6ClassSelect);
        var addComponent = StudioButton("Add", false, () => _ = AddUe6ComponentAsync(), "plus", compact: true);
        Grid.SetColumn(addComponent, 1);
        classRow.Children.Add(addComponent);
        stack.Children.Add(classRow);
        stack.Children.Add(StudioButton("Remove selected component", false, () => _ = RemoveUe6ComponentAsync(), "delete", compact: true));
        stack.Children.Add(StudioText("Properties", 13, FontWeight.SemiBold, "CuiTextBrush"));
        _ue6PropertyList = new ListBox { MinHeight = 100, MaxHeight = 170, FontSize = 12.5 };
        _ue6PropertyList.SelectionChanged += (_, _) =>
        {
            if (_ue6UpdatingLists) return;
            _ue6SelectedProperty = _ue6PropertyList.SelectedItem as Ue6PropertyRow;
            if (_ue6PropertyValue is not null && _ue6SelectedProperty is not null)
                _ue6PropertyValue.Text = Ue6EditableValue(_ue6SelectedProperty);
        };
        stack.Children.Add(_ue6PropertyList);
        var propertyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        _ue6PropertyValue = StudioInput("Property value", "", _ => { });
        propertyRow.Children.Add(_ue6PropertyValue);
        var setProperty = StudioButton("Set property", true, () => _ = SetUe6PropertyAsync(), "check", compact: true);
        Grid.SetColumn(setProperty, 1);
        propertyRow.Children.Add(setProperty);
        stack.Children.Add(propertyRow);
        stack.Children.Add(StudioText("Logical descriptor names are resolved to reflected UE6 UPROPERTY names. Booleans accept true/false; numbers use invariant decimals.", 12, FontWeight.Normal, "CuiTextSoftBrush"));
        return StudioSurface(StudioScroll(stack), new Thickness(12), 14);
    }

    private static string Ue6EditableValue(Ue6PropertyRow property) => property.Value;

    private async Task SendUe6SelectionAsync(string entityId)
    {
        if (_ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null) return;
        try
        {
            await _ue6Bridge.SendAsync("selection.set", new Dictionary<string, JsonElement>
            {
                ["entityIds"] = SceneGraphDefinitionFactory.Json(new[] { entityId })
            }, _ue6SessionCts.Token);
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException)
        {
            SetUe6Notice("Could not select the entity in Unreal Engine 6: " + error.Message);
        }
    }

    private async Task RefreshUe6Async(CancellationToken token)
    {
        if (_ue6Bridge is not { IsConnected: true }) return;
        try
        {
            token.ThrowIfCancellationRequested();
            var bridge = _ue6Bridge;
            var status = await bridge.SendAsync("status", null, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(bridge, _ue6Bridge) || _disposed) return;
            ApplyUe6Status(status);
            if (status.TryGetProperty("engineVersion", out var version) && version.ValueKind == JsonValueKind.String)
                _ue6EngineVersion = version.GetString() ?? _ue6EngineVersion;
            var level = status.TryGetProperty("currentLevel", out var levelElement) && levelElement.ValueKind == JsonValueKind.String
                ? levelElement.GetString() ?? "" : "";
            _ue6Level = level.Length > 0 ? level : "no level open";
            var describe = await _ue6Bridge.SendAsync("scene.describe", new Dictionary<string, JsonElement>
            {
                ["maxEntities"] = SceneGraphDefinitionFactory.Json(250),
                ["includeProperties"] = SceneGraphDefinitionFactory.Json(true)
            }, token);
            _ue6LastDescribe = describe;
            var parsed = ParseUe6Entities(describe);
            _ue6Entities = parsed;
            var classes = await _ue6Bridge.SendAsync("scene.componentClasses", new Dictionary<string, JsonElement>
            {
                ["maxResults"] = SceneGraphDefinitionFactory.Json(200)
            }, token);
            _ue6ClassNames = ParseUe6ClassNames(classes);
            var previousEntityId = _ue6SelectedEntity?.Id;
            var previousComponentId = _ue6SelectedComponent?.Id;
            _ue6SelectedEntity = _ue6Entities.FirstOrDefault(entity => entity.Id == previousEntityId);
            if (_ue6SelectedEntity is not null)
            {
                SetUe6TransformFields(_ue6SelectedEntity);
                _ue6Components = ParseUe6Components(describe, _ue6SelectedEntity.Id);
                _ue6SelectedComponent = _ue6Components.FirstOrDefault(component => component.Id == previousComponentId);
                _ue6Properties = _ue6SelectedComponent?.Properties.ToList() ?? [];
                _ue6SelectedProperty = _ue6Properties.FirstOrDefault(property => property.Name == _ue6SelectedProperty?.Name);
                if (_ue6InspectorNote is not null)
                    _ue6InspectorNote.Text = _ue6SelectedEntity.Name + " · " + _ue6Level + ". Applying a transform calls Unreal's real SetEntityTransform transaction; component and property edits call SceneGraphEditorSubsystem.";
                if (_ue6PropertyValue is not null)
                    _ue6PropertyValue.Text = _ue6SelectedProperty is null ? "" : Ue6EditableValue(_ue6SelectedProperty);
            }
            else
            {
                _ue6Components = [];
                _ue6Properties = [];
                _ue6SelectedComponent = null;
                _ue6SelectedProperty = null;
                ClearUe6SelectionFields();
                if (_ue6InspectorNote is not null) _ue6InspectorNote.Text = "Select an entity in the Scene Tree to inspect its transform and components.";
            }
            UpdateUe6Lists();
            if (_ue6EntityCount is not null)
                _ue6EntityCount.Text = _ue6Entities.Count == 0
                    ? "No Scene Graph entities in " + _ue6Level + ". Open or create a level with a Scene Graph root, or add an entity."
                    : _ue6Entities.Count + " entities in " + _ue6Level + ". Selecting one also selects it in the real editor.";
            UpdateUe6StatusLine();
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            UpdateUe6StatusLine();
            SetUe6Notice(error.Message.Contains("No level open for editing has a scene graph", StringComparison.Ordinal)
                ? "Choose Materialize scene to load this project’s entities into the Unreal level."
                : "Refresh failed. " + error.Message);
        }
    }

    private List<string> ParseUe6ClassNames(JsonElement result)
    {
        var names = new List<string>();
        _ue6ClassPaths.Clear();
        if (!result.TryGetProperty("classes", out var classes) || classes.ValueKind != JsonValueKind.Array) return names;
        foreach (var entry in classes.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var name = entry.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
            var path = entry.TryGetProperty("path", out var pathElement) && pathElement.ValueKind == JsonValueKind.String ? pathElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
            if (names.Contains(name!)) continue;
            names.Add(name!);
            _ue6ClassPaths[name!] = path!;
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    private static List<Ue6EntityRow> ParseUe6Entities(JsonElement result)
    {
        var rows = new List<Ue6EntityRow>();
        if (!result.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Array) return rows;
        foreach (var entity in entities.EnumerateArray())
        {
            if (entity.ValueKind != JsonValueKind.Object) continue;
            var id = entity.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() ?? "" : "";
            if (id.Length == 0) continue;
            var name = entity.TryGetProperty("entity", out var info) && info.ValueKind == JsonValueKind.Object
                && info.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString() ?? id : id;
            var parent = entity.TryGetProperty("parentId", out var parentElement) && parentElement.ValueKind == JsonValueKind.String ? parentElement.GetString() : null;
            var position = entity.TryGetProperty("translation", out var translation) && translation.ValueKind == JsonValueKind.Array
                ? translation.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : 0).ToArray() : [0, 0, 0];
            var scale = entity.TryGetProperty("scale", out var scaleElement) && scaleElement.ValueKind == JsonValueKind.Array
                ? scaleElement.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : 1).ToArray() : [1, 1, 1];
            var rotation = new[] { 0.0, 0.0, 0.0 };
            if (entity.TryGetProperty("rotation", out var rotationElement) && rotationElement.ValueKind == JsonValueKind.Object)
            {
                rotation[0] = rotationElement.TryGetProperty("pitch", out var pitch) && pitch.ValueKind == JsonValueKind.Number ? pitch.GetDouble() : 0;
                rotation[1] = rotationElement.TryGetProperty("yaw", out var yaw) && yaw.ValueKind == JsonValueKind.Number ? yaw.GetDouble() : 0;
                rotation[2] = rotationElement.TryGetProperty("roll", out var roll) && roll.ValueKind == JsonValueKind.Number ? roll.GetDouble() : 0;
            }
            rows.Add(new Ue6EntityRow(id, name, parent, position, rotation, scale));
        }
        return rows;
    }

    private void ClearUe6SelectionFields()
    {
        foreach (var box in _ue6TransformFields.Values) box.Text = "";
        if (_ue6PropertyValue is not null) _ue6PropertyValue.Text = "";
    }

    private void PopulateUe6EntityDetails()
    {
        if (_ue6SelectedEntity is null)
        {
            _ue6Components = [];
            _ue6Properties = [];
            _ue6SelectedComponent = null;
            _ue6SelectedProperty = null;
            ClearUe6SelectionFields();
            UpdateUe6Lists();
            if (_ue6InspectorNote is not null) _ue6InspectorNote.Text = "Select an entity in the Scene Tree to inspect its transform and components.";
            return;
        }
        if (_ue6InspectorNote is not null)
            _ue6InspectorNote.Text = _ue6SelectedEntity.Name + " · " + _ue6Level + ". Applying a transform calls Unreal's real SetEntityTransform transaction; component edits call SceneGraphEditorSubsystem.";
        SetUe6TransformFields(_ue6SelectedEntity);
        var describe = _ue6LastDescribe;
        _ue6Components = describe is { } doc ? ParseUe6Components(doc, _ue6SelectedEntity.Id) : [];
        _ue6SelectedComponent = _ue6Components.FirstOrDefault(component => component.Id == _ue6SelectedComponent?.Id);
        UpdateUe6Lists();
        PopulateUe6Properties();
    }

    private JsonElement? _ue6LastDescribe;

    private void SetUe6TransformFields(Ue6EntityRow entity)
    {
        void Set(string key, double value)
        {
            if (_ue6TransformFields.TryGetValue(key, out var box))
                box.Text = value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }
        Set("pos_x", entity.Position.ElementAtOrDefault(0));
        Set("pos_y", entity.Position.ElementAtOrDefault(1));
        Set("pos_z", entity.Position.ElementAtOrDefault(2));
        Set("rot_pitch", entity.Rotation.ElementAtOrDefault(0));
        Set("rot_yaw", entity.Rotation.ElementAtOrDefault(1));
        Set("rot_roll", entity.Rotation.ElementAtOrDefault(2));
        Set("scale_x", entity.Scale.ElementAtOrDefault(0));
        Set("scale_y", entity.Scale.ElementAtOrDefault(1));
        Set("scale_z", entity.Scale.ElementAtOrDefault(2));
    }

    private static List<Ue6ComponentRow> ParseUe6Components(JsonElement describe, string entityId)
    {
        var rows = new List<Ue6ComponentRow>();
        if (!describe.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Array) return rows;
        foreach (var entity in entities.EnumerateArray())
        {
            if (entity.ValueKind != JsonValueKind.Object) continue;
            var id = entity.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
            if (id != entityId) continue;
            if (!entity.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array) break;
            foreach (var component in components.EnumerateArray())
            {
                if (component.ValueKind != JsonValueKind.Object) continue;
                if (!component.TryGetProperty("component", out var info) || info.ValueKind != JsonValueKind.Object) continue;
                var componentId = info.TryGetProperty("id", out var cid) && cid.ValueKind == JsonValueKind.String ? cid.GetString() ?? "" : "";
                var componentName = info.TryGetProperty("name", out var cname) && cname.ValueKind == JsonValueKind.String ? cname.GetString() ?? componentId : componentId;
                var className = "";
                var classPath = "";
                if (info.TryGetProperty("class", out var klass) && klass.ValueKind == JsonValueKind.Object)
                {
                    className = klass.TryGetProperty("name", out var kn) && kn.ValueKind == JsonValueKind.String ? kn.GetString() ?? "" : "";
                    classPath = klass.TryGetProperty("path", out var kp) && kp.ValueKind == JsonValueKind.String ? kp.GetString() ?? "" : "";
                }
                var properties = new List<Ue6PropertyRow>();
                if (component.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
                {
                    foreach (var property in props.EnumerateArray())
                    {
                        if (property.ValueKind != JsonValueKind.Object) continue;
                        var propName = property.TryGetProperty("name", out var pn) && pn.ValueKind == JsonValueKind.String ? pn.GetString() ?? "" : "";
                        if (propName.Length == 0) continue;
                        var rawName = property.TryGetProperty("rawName", out var rn) && rn.ValueKind == JsonValueKind.String ? rn.GetString() ?? propName : propName;
                        var type = property.TryGetProperty("type", out var pt) && pt.ValueKind == JsonValueKind.String ? pt.GetString() ?? "" : "";
                        var value = property.TryGetProperty("value", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() ?? "" : pv.ToString();
                        var overridden = property.TryGetProperty("overridden", out var ov) && ov.ValueKind == JsonValueKind.True;
                        properties.Add(new Ue6PropertyRow(propName, rawName, type, value, overridden));
                    }
                }
                rows.Add(new Ue6ComponentRow(componentId, componentName, className.Length == 0 ? "component" : className, classPath, properties.ToArray()));
            }
            break;
        }
        return rows;
    }

    private void UpdateUe6Lists()
    {
        if (_ue6UpdatingLists) return;
        _ue6UpdatingLists = true;
        try
        {
            if (_ue6EntityList is not null)
            {
                _ue6EntityList.ItemsSource = _ue6Entities;
                _ue6EntityList.SelectedItem = _ue6SelectedEntity;
            }
            if (_ue6ComponentList is not null)
            {
                _ue6ComponentList.ItemsSource = _ue6Components;
                _ue6ComponentList.SelectedItem = _ue6SelectedComponent;
            }
            if (_ue6PropertyList is not null)
            {
                _ue6PropertyList.ItemsSource = _ue6Properties;
                _ue6PropertyList.SelectedItem = _ue6SelectedProperty;
            }
            if (_ue6ClassSelect is not null && !ReferenceEquals(_ue6ClassSelect.ItemsSource, _ue6ClassNames))
                _ue6ClassSelect.ItemsSource = _ue6ClassNames;
        }
        finally { _ue6UpdatingLists = false; }
    }

    private void PopulateUe6Properties()
    {
        _ue6Properties = _ue6SelectedComponent?.Properties.ToList() ?? [];
        _ue6SelectedProperty = _ue6Properties.FirstOrDefault(property => property.Name == _ue6SelectedProperty?.Name);
        _ue6UpdatingLists = true;
        try
        {
            if (_ue6PropertyList is not null)
            {
                _ue6PropertyList.ItemsSource = _ue6Properties;
                _ue6PropertyList.SelectedItem = _ue6SelectedProperty;
            }
        }
        finally { _ue6UpdatingLists = false; }
        if (_ue6PropertyValue is not null)
            _ue6PropertyValue.Text = _ue6SelectedProperty is null ? "" : Ue6EditableValue(_ue6SelectedProperty);
    }

    private async Task RunUe6CommandAsync(string command, Dictionary<string, JsonElement>? arguments, string successMessage)
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync(command, arguments, _ue6SessionCts.Token);
            SetUe6Notice(successMessage);
            await RefreshUe6Async(_ue6SessionCts.Token);
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Unreal Engine 6 refused " + command + ": " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private void ApplyUe6Status(JsonElement status)
    {
        _ue6StatusConfirmed = false;
        (_ue6Playing, _ue6Paused) = ReadConfirmedUe6Status(status);
        _ue6StatusConfirmed = true;
    }

    internal static (bool Playing, bool Paused) ReadConfirmedUe6Status(JsonElement status)
    {
        if (status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("isPlaying", out var playing) || playing.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !status.TryGetProperty("isPaused", out var paused) || paused.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            (paused.GetBoolean() && !playing.GetBoolean()))
            throw new InvalidOperationException("The editor did not confirm a consistent Play state.");
        return (playing.GetBoolean(), paused.GetBoolean());
    }

    private async Task RunUe6PlayAsync(string command)
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        _ue6Busy = true;
        try
        {
            if (command is not ("play" or "pause" or "resume" or "stop"))
                throw new InvalidOperationException("Choose an available Play action.");
            var bridge = _ue6Bridge;
            var token = _ue6SessionCts.Token;
            await _authorize(token);
            _ue6StatusConfirmed = false;
            UpdateUe6StatusLine();
            await bridge.SendAsync(command, null, token);
            await Task.Delay(command is "play" ? 1200 : 350, token);
            var status = await bridge.SendAsync("status", null, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(bridge, _ue6Bridge) || !HasLiveUe6Session)
                throw new InvalidOperationException("The UE6 session changed before the action was confirmed.");
            ApplyUe6Status(status);
            SetUe6Notice(command switch
            {
                "play" => _ue6Playing ? "Play-in-Editor started in the real Unreal Engine 6 editor." : "Play was requested. The editor has not confirmed it yet.",
                "pause" => _ue6Paused ? "Play-in-Editor paused." : "Pause was requested.",
                "resume" => _ue6Playing && !_ue6Paused ? "Play-in-Editor resumed." : "Resume was requested.",
                "stop" => !_ue6Playing ? "Play-in-Editor stopped." : "Stop was requested.",
                _ => "PIE command sent."
            });
            if (command == "stop") await RefreshUe6Async(token);
            UpdateUe6StatusLine();
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            UpdateUe6StatusLine();
            SetUe6Notice("Play-in-Editor command " + command + " was not confirmed. " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    /// <summary>Materialises the selected canonical scene into the real Unreal Engine 6 level
    /// through the authenticated bridge: entities and hierarchy are created with real
    /// SceneGraphEditorSubsystem transactions, components with a declared native UE6 class mapping
    /// are added and their authored property values written through reflection, and built-in
    /// components that have no native UE6 class are reported truthfully (they remain authored in
    /// .scene and executed by the shared canonical runtime). Running it again updates transforms
    /// and only adds components that are missing.</summary>
    private async Task MaterializeCanonicalSceneAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed || _canonicalProject is null || _canonicalProjectRoot is null) return;
        _ue6Busy = true;
        try
        {
            var root = _canonicalProjectRoot;
            var project = _canonicalProject;
            var token = _ue6SessionCts.Token;
            var sceneRef = project.Scenes.FirstOrDefault(scene => scene.Id == _canonicalSelectedSceneId)
                ?? project.Scenes.FirstOrDefault(scene => scene.Id == project.MainScene)
                ?? project.Scenes.FirstOrDefault();
            if (sceneRef is null) { SetUe6Notice("This canonical project has no scene to materialise."); return; }
            var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
            var registry = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true);
            var contentPluginName = GamesUe6ProjectScaffold.SafeProjectIdentifier(project.Name) + "Game";
            var payload = new List<Dictionary<string, object?>>();
            foreach (var entity in scene.Entities)
            {
                var components = new List<Dictionary<string, object?>>();
                foreach (var component in entity.Components)
                {
                    if (component.Type != "component" || string.IsNullOrWhiteSpace(component.Definition)) continue;
                    var definition = registry.Resolve(component.Definition!);
                    if (definition is null) continue;
                    if (definition.Id == "9to1.core.transform") continue; // applied as the native entity transform
                    var native = definition.NativeMapping;
                    var extensionClassPath = GamesUe6ExtensionRuntime.ExtensionClassPath(contentPluginName, definition.Id);
                    var nativeClassPath = extensionClassPath
                        ?? (!string.IsNullOrWhiteSpace(native) && native!.StartsWith('/') ? native : null);
                    var properties = new Dictionary<string, object?>();
                    if (component.Properties is not null)
                    {
                        foreach (var pair in component.Properties)
                        {
                            // The project Verse extension components mirror scalar configuration and runtime
                            // state; complex authored value types (arrays, nested structs, assets, colours) stay
                            // in the shared canonical runtime and are not reported as missing native properties.
                            if (extensionClassPath is not null && pair.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) continue;
                            object? value;
                            try { value = JsonSerializer.Deserialize<object?>(pair.Value.GetRawText()); }
                            catch (JsonException) { value = pair.Value.GetRawText(); }
                            // Unset asset references carry no native value; skip them so the native
                            // component keeps its default instead of receiving an empty reference.
                            if (value is null || (value is string text && text.Length == 0)) continue;
                            var key = definition.Id == "9to1.rendering.mesh" && pair.Key == "MeshAsset" ? "mesh" : pair.Key;
                            properties[key] = value;
                        }
                    }
                    // Property values travel as a JSON string so arbitrarily nested authored
                    // values stay within the bridge protocol's bounded JSON nesting depth.
                    components.Add(new Dictionary<string, object?>
                    {
                        ["definition"] = definition.Id,
                        ["nativeClassPath"] = nativeClassPath,
                        ["propertiesJson"] = JsonSerializer.Serialize(properties)
                    });
                }
                payload.Add(new Dictionary<string, object?>
                {
                    ["key"] = entity.Id,
                    ["name"] = entity.Name,
                    ["parentKey"] = entity.Parent,
                    ["transform"] = new Dictionary<string, object?>
                    {
                        ["location"] = entity.Transform.Position,
                        ["rotation"] = new Dictionary<string, object?>
                        {
                            ["pitch"] = entity.Transform.Rotation.ElementAtOrDefault(0),
                            ["yaw"] = entity.Transform.Rotation.ElementAtOrDefault(1),
                            ["roll"] = entity.Transform.Rotation.ElementAtOrDefault(2)
                        },
                        ["scale"] = entity.Transform.Scale
                    },
                    ["components"] = components
                });
            }
            if (payload.Count == 0) { SetUe6Notice("The selected scene " + sceneRef.Name + " has no entities to materialise."); return; }
            var result = await _ue6Bridge.SendAsync("scene.materialize", new Dictionary<string, JsonElement>
            {
                ["entities"] = SceneGraphDefinitionFactory.Json(payload)
            }, token);
            _ue6NativeHost.HideSecondaryWindows();
            int Number(string name) => result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
            var propertyIssues = 0;
            var componentIssues = 0;
            if (result.TryGetProperty("entities", out var report) && report.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in report.EnumerateArray())
                {
                    if (item.TryGetProperty("propertyIssues", out var propertyList) && propertyList.ValueKind == JsonValueKind.Array)
                        propertyIssues += propertyList.GetArrayLength();
                    if (item.TryGetProperty("componentIssues", out var componentList) && componentList.ValueKind == JsonValueKind.Array)
                        componentIssues += componentList.GetArrayLength();
                }
            }
            await RefreshUe6Async(token);
            SetUe6Notice("Materialised scene " + sceneRef.Name + " into the UE6 level: " + Number("created") + " entities created, " +
                Number("reused") + " reused, " + Number("nativeComponentsAdded") + " native components added, " +
                Number("nativeComponentsExisting") + " already present; " + Number("canonicalOnly") +
                " built-in component instances remain in the shared canonical runtime (no native UE6 class yet)" +
                (propertyIssues > 0 ? "; " + propertyIssues + " authored property value(s) have no matching native UE6 property and stay canonical" : "") +
                (componentIssues > 0 ? "; " + componentIssues + " native component(s) could not be added alongside another component of the same key type" : "") +
                ". Use Save to persist the level.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or Ue6EditorBridgeException
            or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Materialise failed: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task RefreshUe6AfterChangeAsync(string message)
    {
        SetUe6Notice(message);
        if (_ue6SessionCts is not null) await RefreshUe6Async(_ue6SessionCts.Token);
    }

    private async Task AddUe6EntityAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        var name = (_ue6NewEntityName?.Text ?? "").Trim();
        if (name.Length == 0) name = "Entity " + (_ue6Entities.Count + 1);
        var previousIds = _ue6Entities.Select(entity => entity.Id).ToHashSet(StringComparer.Ordinal);
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync("entity.create", new Dictionary<string, JsonElement>
            {
                ["name"] = SceneGraphDefinitionFactory.Json(name),
                ["transform"] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?>
                {
                    ["location"] = new[] { 0.0, 0.0, 100.0 },
                    ["rotation"] = new Dictionary<string, object?> { ["pitch"] = 0.0, ["yaw"] = 0.0, ["roll"] = 0.0 },
                    ["scale"] = new[] { 1.0, 1.0, 1.0 }
                })
            }, _ue6SessionCts.Token);
            if (_ue6NewEntityName is not null) _ue6NewEntityName.Text = "";
            await RefreshUe6Async(_ue6SessionCts.Token);
            var created = _ue6Entities.FirstOrDefault(entity => !previousIds.Contains(entity.Id))
                ?? _ue6Entities.FirstOrDefault(entity => string.Equals(entity.Name, name, StringComparison.Ordinal));
            if (created is not null)
            {
                _ue6SelectedEntity = created;
                UpdateUe6Lists();
                PopulateUe6EntityDetails();
                await SendUe6SelectionAsync(created.Id);
                SetUe6Notice("Created Scene Graph entity " + created.Name + " in Unreal Engine 6 and selected it in the editor.");
            }
            else SetUe6Notice("Created Scene Graph entity " + name + " in Unreal Engine 6.");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Could not add entity: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task DeleteUe6EntityAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        if (_ue6SelectedEntity is null) { SetUe6Notice("Select an entity to delete."); return; }
        _ue6Busy = true;
        try
        {
            var name = _ue6SelectedEntity.Name;
            await _ue6Bridge.SendAsync("entity.delete", new Dictionary<string, JsonElement>
            {
                ["entityId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedEntity.Id)
            }, _ue6SessionCts.Token);
            _ue6SelectedEntity = null;
            _ue6SelectedComponent = null;
            _ue6SelectedProperty = null;
            await RefreshUe6Async(_ue6SessionCts.Token);
            SetUe6Notice("Deleted entity " + name + " in Unreal Engine 6 (transactional; Undo restores it).");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Could not delete entity: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task CreateUe6LevelAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed || _canonicalProject is null) return;
        _ue6Busy = true;
        try
        {
            var project = _canonicalProject;
            var mainScene = project.Scenes.FirstOrDefault(scene => scene.Id == project.MainScene) ?? project.Scenes.FirstOrDefault();
            if (mainScene is null) { SetUe6Notice("This canonical project has no scene."); return; }
            var contentPlugin = GamesUe6ProjectScaffold.SafeProjectIdentifier(project.Name) + "Game";
            var levelPath = GamesUe6ProjectScaffold.MapPathForScene(contentPlugin, "Main");
            await _ue6Bridge.SendAsync("level.create", new Dictionary<string, JsonElement>
            {
                ["path"] = SceneGraphDefinitionFactory.Json(levelPath)
            }, _ue6SessionCts.Token);
            await RefreshUe6Async(_ue6SessionCts.Token);
            SetUe6Notice("Created and saved UE6 level " + levelPath + ". The canonical .scene remains the 9to1 authored source.");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Could not create a UE6 level: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task ApplyUe6TransformAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        if (_ue6SelectedEntity is null) { SetUe6Notice("Select an entity to transform."); return; }
        double Read(string key, double fallback)
        {
            return _ue6TransformFields.TryGetValue(key, out var box)
                && double.TryParse(box.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value) ? value : fallback;
        }
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync("entity.setTransform", new Dictionary<string, JsonElement>
            {
                ["entityId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedEntity.Id),
                ["worldSpace"] = SceneGraphDefinitionFactory.Json(true),
                ["transform"] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?>
                {
                    ["location"] = new[] { Read("pos_x", 0), Read("pos_y", 0), Read("pos_z", 0) },
                    ["rotation"] = new Dictionary<string, object?> { ["pitch"] = Read("rot_pitch", 0), ["yaw"] = Read("rot_yaw", 0), ["roll"] = Read("rot_roll", 0) },
                    ["scale"] = new[] { Math.Max(0.001, Read("scale_x", 1)), Math.Max(0.001, Read("scale_y", 1)), Math.Max(0.001, Read("scale_z", 1)) }
                })
            }, _ue6SessionCts.Token);
            await RefreshUe6Async(_ue6SessionCts.Token);
            SetUe6Notice("Applied transform to " + _ue6SelectedEntity.Name + " through the real UE6 transactional API.");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Transform failed: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task AddUe6ComponentAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        if (_ue6SelectedEntity is null) { SetUe6Notice("Select an entity before adding a component."); return; }
        var className = _ue6ClassSelect?.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(className)) { SetUe6Notice("Choose a native UE6 component class in the list."); return; }
        var match = _ue6ClassPaths.FirstOrDefault(pair => string.Equals(pair.Key, className, StringComparison.OrdinalIgnoreCase));
        if (match.Key is null) { SetUe6Notice("The selected component class has no reflected path from the editor."); return; }
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync("component.add", new Dictionary<string, JsonElement>
            {
                ["entityId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedEntity.Id),
                ["classPath"] = SceneGraphDefinitionFactory.Json(match.Value)
            }, _ue6SessionCts.Token);
            await RefreshUe6AfterChangeAsync("Added native UE6 component " + className + " to " + _ue6SelectedEntity.Name + ".");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Could not add component " + className + ": " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private readonly Dictionary<string, string> _ue6ClassPaths = new(StringComparer.OrdinalIgnoreCase);

    private async Task RemoveUe6ComponentAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        if (_ue6SelectedEntity is null || _ue6SelectedComponent is null) { SetUe6Notice("Select a component on the entity to remove."); return; }
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync("component.remove", new Dictionary<string, JsonElement>
            {
                ["entityId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedEntity.Id),
                ["componentId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedComponent.Id),
                ["classPath"] = SceneGraphDefinitionFactory.Json(_ue6SelectedComponent.ClassPath)
            }, _ue6SessionCts.Token);
            _ue6SelectedComponent = null;
            _ue6SelectedProperty = null;
            await RefreshUe6AfterChangeAsync("Removed component " + _ue6Components.FirstOrDefault()?.Name + " in Unreal Engine 6.");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Could not remove component: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }

    private async Task SetUe6PropertyAsync()
    {
        if (_ue6Closing || _retiring || _ue6Busy || _ue6Bridge is not { IsConnected: true } || _ue6SessionCts is null || _disposed) return;
        if (_ue6SelectedEntity is null || _ue6SelectedComponent is null || _ue6SelectedProperty is null)
        {
            SetUe6Notice("Select an entity, component and property before applying a value.");
            return;
        }
        var text = _ue6PropertyValue?.Text?.Trim() ?? "";
        var type = _ue6SelectedProperty.Type.ToLowerInvariant();
        object value;
        if (type == "bool")
        {
            if (!bool.TryParse(text, out var parsedBool)) { SetUe6Notice("Enter true or false for property " + _ue6SelectedProperty.Name + "."); return; }
            value = parsedBool;
        }
        else if (type is "int" or "int32" or "int64" or "uint32" or "uint64")
        {
            if (!long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedInt))
            { SetUe6Notice("Enter a whole number for property " + _ue6SelectedProperty.Name + "."); return; }
            value = parsedInt;
        }
        else if (type is "double" or "float")
        {
            if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedDouble) || !double.IsFinite(parsedDouble))
            { SetUe6Notice("Enter a finite number for property " + _ue6SelectedProperty.Name + "."); return; }
            value = parsedDouble;
        }
        else value = text;
        _ue6Busy = true;
        try
        {
            await _ue6Bridge.SendAsync("property.set", new Dictionary<string, JsonElement>
            {
                ["entityId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedEntity.Id),
                ["componentId"] = SceneGraphDefinitionFactory.Json(_ue6SelectedComponent.Id),
                ["name"] = SceneGraphDefinitionFactory.Json(_ue6SelectedProperty.Name),
                ["value"] = SceneGraphDefinitionFactory.Json(value)
            }, _ue6SessionCts.Token);
            var propertyName = _ue6SelectedProperty.Name;
            await RefreshUe6AfterChangeAsync("Set " + propertyName + " on " + _ue6SelectedComponent.Name + ". The real UE6 reflected property was updated.");
        }
        catch (Exception error) when (error is Ue6EditorBridgeException or IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetUe6Notice("Property update failed: " + error.Message);
        }
        finally { _ue6Busy = false; }
    }
}
