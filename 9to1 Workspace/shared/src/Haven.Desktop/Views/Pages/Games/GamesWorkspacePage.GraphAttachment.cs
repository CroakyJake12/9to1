using Avalonia.Controls;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    // This receipt is transient provenance for an acknowledged export. It owns no
    // source buffer, journal, project file or engine session. Existing source custody
    // and the page's authorization/lifetime gate continue to own every edit.
    private sealed record GeneratedGraphExport(GodotGameplayGraphSnapshot Graph, GodotSourceSnapshot Script);
    private sealed record GraphAttachmentRequest(string Action, GeneratedGraphExport? Export,
        GodotProjectSnapshot? Project, GodotSourceSnapshot? Source, long SourceRevision, long SourceSession,
        string SourceText, string View, GodotSceneDocument? Scene, string? NodePath, string? SceneToOpen);

    private GeneratedGraphExport? _generatedGraphExport;
    private GodotGameplayScriptAttachmentDraft? _lastGraphAttachment;
    private string? _graphAttachmentNotice, _graphAttachmentNoticeRoot;
    private bool _presentingGraphAttachment, _checkingGraphAttachment;

    private void MountGraphAttachmentControls()
    {
        Mount("graph-attachment-status", new TextBlock());
        Mount("graph-attachment-target", new TextBlock());
        Mount("graph-attach-scene", new ComboBox());
        foreach (var key in new[] { "graph-attach-open-scene", "graph-attach-prepare" })
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
    }

    private void InitializeGraphAttachment()
    {
        Select("graph-attach-scene").SelectionChanged += (_, _) =>
        { if (!_presentingGraphAttachment) PresentGraphAttachment(); };
        Select("authoring-nodes").SelectionChanged += (_, _) =>
        { if (!_presentingAuthoring) PresentGraphAttachment(); };
        _sceneViewport.SelectionChanged += (_, _) =>
        { if (!_presentingAuthoring) PresentGraphAttachment(); };
    }

    private void RememberGeneratedGraphExport(GodotGameplayGraphSnapshot savedGraph, GodotSourceSnapshot verifiedScript)
    {
        if (_disposed || _retiring || _project?.Root != savedGraph.Root || _source != savedGraph.Source
            || HasDirtySource || (Input("source").Text ?? "") != savedGraph.Source.Text)
            throw new InvalidOperationException("The saved graph changed before its verified export could be retained. The created file remains on disk.");
        _generatedGraphExport = new(savedGraph with { Graph = savedGraph.Graph.Capture() }, verifiedScript);
        _lastGraphAttachment = null; _graphAttachmentNotice = null; _graphAttachmentNoticeRoot = null;
        PresentGraphAttachment();
    }

    private void RetireGeneratedGraphExport(GeneratedGraphExport expected, string reason)
    {
        if (!ReferenceEquals(expected, _generatedGraphExport)) return;
        _generatedGraphExport = null; _lastGraphAttachment = null;
        _checkingGraphAttachment = false;
        _graphAttachmentNotice = "Created " + expected.Script.RelativePath + " remains on disk. " + reason +
            " Review and export the intended saved graph to a new script path before preparing another generated attachment.";
        _graphAttachmentNoticeRoot = _project?.Root;
    }

    private void PresentGraphAttachment()
    {
        if (!_controls.ContainsKey("graph-attach-prepare") || _presentingGraphAttachment) return;
        if (_generatedGraphExport is { } retained)
        {
            if (_project?.Root != retained.Graph.Root)
                RetireGeneratedGraphExport(retained, "The selected project changed; the earlier export is no longer selected for attachment.");
            else if (_source is { } observed &&
                (observed.RelativePath == retained.Graph.Source.RelativePath &&
                    (observed != retained.Graph.Source || (Input("source").Text ?? "") != retained.Graph.Source.Text)
                || observed.RelativePath == retained.Script.RelativePath &&
                    (observed != retained.Script || (Input("source").Text ?? "") != retained.Script.Text)))
                RetireGeneratedGraphExport(retained, "Its graph or generated source has changed in the editor.");
        }
        if (_generatedGraphExport is null && _graphAttachmentNoticeRoot != _project?.Root)
        { _graphAttachmentNotice = null; _graphAttachmentNoticeRoot = null; }
        var export = _generatedGraphExport;
        var graphContext = IsGraphPath(_source?.RelativePath) || IsSceneSource && IsAuthoring;
        var visible = !_disposed && !_retiring && !IsPreview && _project is not null && graphContext
            && (export is not null || _graphAttachmentNotice is not null);
        _bindings.Set("Games.GraphAttachmentStatusVisible", visible);
        _bindings.Set("Games.GraphAttachment", visible);
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed && !IsPreview;
        _presentingGraphAttachment = true;
        try
        {
            var previous = (Select("graph-attach-scene").SelectedItem as SceneChoice)?.RelativePath;
            var choices = _project?.Files.Where(file => file.Kind == GodotFileKind.Scene && file.CanEdit
                && file.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                .Select(file => new SceneChoice(file.RelativePath)).ToArray() ?? [];
            Select("graph-attach-scene").ItemsSource = choices;
            Select("graph-attach-scene").SelectedItem = choices.FirstOrDefault(choice => choice.RelativePath == previous)
                ?? choices.FirstOrDefault(choice => choice.RelativePath == _source?.RelativePath) ?? choices.FirstOrDefault();
        }
        finally { _presentingGraphAttachment = false; }
        var sceneCurrent = IsSceneSource && _sceneDocument!.SourceText == (Input("source").Text ?? "");
        var selected = sceneCurrent ? SelectedSceneNode() : null;
        var targetReady = IsAuthoring && !IsPreview && selected?.IsEditable == true
            && _sceneDocument?.IsEditable == true && selected.Type == "Node2D"
            && (selected.Property("script") is not { } existing || existing.RawValue.Trim() == "null");
        Enabled("graph-attach-scene", ready && export is not null && !HasDirtySource);
        Enabled("graph-attach-open-scene", ready && export is not null && !HasDirtySource
            && Select("graph-attach-scene").SelectedItem is SceneChoice);
        Enabled("graph-attach-prepare", ready && export is not null && !HasDirtySource && targetReady);
        Label("graph-attachment-target", IsSceneSource && !sceneCurrent ? "The scene draft changed. Review its current source before choosing an attachment target."
            : selected is null ? "Open a scene, then select a script-free Node2D in its existing hierarchy."
            : "Current target: " + _sceneDocument!.SceneRelativePath + " · " + selected.NodePath + " · " + (selected.Type ?? "inherited node")
                + (targetReady ? ". Attach prepares a scene draft; Save scene publishes it." : ". Select a script-free declared Node2D in a scene authoring view."));
        var last = _lastGraphAttachment;
        var hasAttachment = last is not null && sceneCurrent && _sceneDocument!.ProjectRoot == last.ProjectRoot
            && _sceneDocument!.SceneRelativePath == last.OriginalScene.RelativePath
            && _sceneDocument.Nodes.FirstOrDefault(node => node.NodePath == last.Target.NodePath)?.ScriptPath == last.GeneratedScript.RelativePath;
        Label("graph-attachment-status", _checkingGraphAttachment ? "Checking the exact saved graph, generated script and selected scene…"
            : hasAttachment ? (HasDirtySource ? "Unsaved attachment draft: " : "Saved scene attachment: ")
                + last!.GeneratedScript.RelativePath + " → " + last.Target.NodePath
                + (HasDirtySource ? ". Review the scene and save explicitly. No game was started." : ". Execution remains an explicit Play action.")
            : export is not null ? "Created " + export.Script.RelativePath + " from " + export.Graph.Source.RelativePath
                + " revision " + export.Graph.Graph.Graph.Revision + ". Select a scene and object to prepare an attachment; export alone did not attach or execute it."
            : _graphAttachmentNotice ?? "");
    }

    private GraphAttachmentRequest? CaptureGraphAttachmentAction(string action)
    {
        if (action is not ("graph-attach-open-scene" or "graph-attach-prepare")) return null;
        RefreshGraphProjection(); PresentGraphAttachment();
        return new(action, _generatedGraphExport, _project, _source, _sourceRevision, _graphSourceSession,
            Input("source").Text ?? "", _activeView, IsSceneSource ? _sceneDocument : null, _selectedSceneNode,
            (Select("graph-attach-scene").SelectedItem as SceneChoice)?.RelativePath);
    }

    private void DemandGraphAttachmentContext(GraphAttachmentRequest request)
    {
        _lifetime.Token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || _loadingProject || !_initialized || IsPreview
            || !ReferenceEquals(_project, request.Project) || !ReferenceEquals(_source, request.Source)
            || _sourceRevision != request.SourceRevision || _graphSourceSession != request.SourceSession
            || _activeView != request.View || (Input("source").Text ?? "") != request.SourceText)
            throw new InvalidOperationException("The project, source session or draft changed while attachment was pending. The current draft was retained.");
        if (request.Export is null || !ReferenceEquals(request.Export, _generatedGraphExport))
            throw new InvalidOperationException("Create and verify a generated script from the intended saved graph first. No current export is available for attachment.");
        if (request.Action == "graph-attach-open-scene")
        {
            if ((Select("graph-attach-scene").SelectedItem as SceneChoice)?.RelativePath != request.SceneToOpen)
                throw new InvalidOperationException("The selected attachment scene changed. Choose the intended scene and open it again.");
        }
        else if (request.Scene is null || !IsSceneSource || !IsAuthoring || _sceneDocument is null
            || request.Scene.ProjectRoot != _sceneDocument.ProjectRoot || request.Scene.SceneRelativePath != _sceneDocument.SceneRelativePath
            || request.Scene.SourceSha256 != _sceneDocument.SourceSha256 || _selectedSceneNode != request.NodePath)
            throw new InvalidOperationException("The selected scene object changed while attachment was pending. Select it again; its draft was retained.");
    }

    private async Task<GodotSourceSnapshot> ReadGraphAttachmentSnapshotAsync(GraphAttachmentRequest request,
        GodotSourceSnapshot expected, string label, CancellationToken token)
    {
        GodotSourceSnapshot actual;
        try { actual = await _workspace.ReadAsync(request.Project!.Root, expected.RelativePath, token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DemandGraphAttachmentContext(request);
            RetireGeneratedGraphExport(request.Export!, "The saved " + label + " could not be re-read: " + error.Message);
            throw;
        }
        token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request);
        if (actual != expected)
        {
            RetireGeneratedGraphExport(request.Export!, "The saved " + label + " no longer matches the acknowledged export.");
            throw new IOException("The saved " + label + " changed after script creation. No scene attachment was applied; the created file remains on disk.");
        }
        return actual;
    }

    private async Task ActGraphAttachmentAsync(GraphAttachmentRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request); DemandSaved();
        _checkingGraphAttachment = true; PresentGraphAttachment();
        try
        {
            // Finish actor admission before reading the evidence used below. An
            // arbitrarily delayed authorization must not leave earlier disk snapshots
            // standing in for the current generated resource. Each subsequent await
            // is fenced by this page's linked lifetime and exact editor session.
            await _authorize(token);
            token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request); DemandSaved();
            var export = request.Export!;
            var graph = await ReadGraphAttachmentSnapshotAsync(request, export.Graph.Source, "graph", token);
            var script = await ReadGraphAttachmentSnapshotAsync(request, export.Script, "generated script", token);
            if (request.Action == "graph-attach-open-scene")
            {
                await OpenGraphAttachmentSceneAsync(request, token);
                return;
            }
            var source = request.Source ?? throw new InvalidOperationException("Open a scene before preparing an attachment.");
            var scene = await _workspace.ReadAsync(request.Project!.Root, source.RelativePath, token);
            token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request); DemandSaved();
            if (scene != source)
                throw new IOException("The selected scene changed on disk. Reload and review it before preparing the generated attachment; the current draft was retained.");
            // These are checked snapshots, not a filesystem lease across three files.
            // No further asynchronous actor admission separates them from this draft.
            // Explicit scene Save still owns its original-source conflict check.
            var draft = request.Scene!.PrepareGeneratedGameplayScriptAttachment(request.SourceText,
                request.Scene.GetNode(request.NodePath!).Identity, scene, export.Graph with { Source = graph }, script);
            token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request);
            EditScene((current, selected) =>
            {
                if (current.SourceText != request.SourceText || selected.Identity != draft.Target)
                    throw new InvalidOperationException("The scene draft or selected object changed before attachment. Its current source was retained.");
                return draft.EditedText;
            });
            _lastGraphAttachment = draft;
            Label("status", "Prepared " + script.RelativePath + " on " + draft.Target.NodePath +
                " as an unsaved scene draft. Review it and Save scene explicitly; nothing was executed.");
            PersistDraftNow(); // The existing journal owns recovery; it does not save the project scene.
        }
        finally { _checkingGraphAttachment = false; if (!_disposed) PresentGraphAttachment(); }
    }

    private async Task OpenGraphAttachmentSceneAsync(GraphAttachmentRequest request, CancellationToken token)
    {
        var relative = request.SceneToOpen ?? throw new InvalidOperationException("Choose a scene for the generated attachment.");
        if (request.Project!.Files.Any(file => file.RelativePath == relative && file.Kind == GodotFileKind.Scene
            && file.CanEdit && relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) != true)
            throw new InvalidOperationException("The selected scene is not in this project's editable file list. Refresh and choose it again.");
        var expected = await _workspace.ReadAsync(request.Project.Root, relative, token);
        token.ThrowIfCancellationRequested(); DemandGraphAttachmentContext(request); DemandSaved();
        GodotSourceSnapshot? admitted = null; long revision = 0, sourceSession = 0;
        void CaptureOpenedScene()
        {
            token.ThrowIfCancellationRequested(); _lifetime.Token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || _loadingProject || !ReferenceEquals(_project, request.Project) || _source?.RelativePath != relative
                || !ReferenceEquals(_generatedGraphExport, request.Export))
                throw new InvalidOperationException("The project or source changed while admitting the attachment scene. The current source was retained.");
            RefreshGraphProjection();
            admitted = _source; revision = _sourceRevision; sourceSession = _graphSourceSession;
        }
        void DemandOpenedScene()
        {
            token.ThrowIfCancellationRequested(); _lifetime.Token.ThrowIfCancellationRequested();
            if (admitted is null || _disposed || _retiring || _loadingProject || !ReferenceEquals(_project, request.Project) || !ReferenceEquals(_source, admitted)
                || _sourceRevision != revision || _graphSourceSession != sourceSession
                || !ReferenceEquals(_generatedGraphExport, request.Export))
                throw new InvalidOperationException("The attachment scene changed while its authoring view opened. Its current draft was retained.");
        }
        // Capture the existing source owner's actual admission before its preference
        // write awaits. A later byte-identical reopened file is still another session.
        await OpenSourceAsync(relative, token, sourceAdmitted: CaptureOpenedScene);
        DemandOpenedScene();
        if (_source != expected || HasDirtySource)
        {
            SetWorkspaceView("development");
            Label("status", "The selected scene has recovered, changed or unsaved source. Review it in Development and save or reload explicitly before attaching; its draft was retained.");
            return;
        }
        await ShowSceneViewAsync("auto", token, validateContext: DemandOpenedScene);
        DemandOpenedScene(); DemandSaved();
        Label("status", "Opened " + relative + ". Select a script-free Node2D in its hierarchy, then attach the reviewed generated script as a draft.");
    }
}
