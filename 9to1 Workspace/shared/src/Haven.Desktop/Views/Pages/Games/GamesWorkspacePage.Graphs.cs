using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    // A graph is a projection of the existing source editor. Its JSON, save baseline,
    // recovery lease and conflict handling have exactly the same owner as other source.
    private sealed record GraphNodeChoice(Guid Id, string Type, string Label)
    { public override string ToString() => Label; }
    private sealed record GraphEdgeChoice(Guid Id, string Label)
    { public override string ToString() => Label; }
    private sealed record GraphPreview(GamesGraphGestureToken Token, string Text, string Destination);
    private sealed record GraphFields(string X, string Y, string Number, string Text,
        Guid? From, string? FromPort, Guid? To, string? ToPort, string Destination);
    private sealed record GraphActionRequest(string Action, GodotProjectSnapshot? Project,
        GodotSourceSnapshot? Source, long SourceRevision, string SourceText, bool FromDevelopment,
        GamesGraphGestureToken? Token, GamesGraphSelection Selection, GraphFields Fields,
        string NewPath, GamesGraphCanvasRequest? CanvasRequest, GraphPreview? Preview);

    private static readonly UTF8Encoding GraphUtf8 = new(false, true);
    private readonly GamesGraphCanvas _graphCanvas = new();
    private GamesGameplayGraph? _gameplayGraph;
    private GamesGraphGestureToken? _graphToken, _graphSelectorToken, _graphInspectorToken;
    private GamesGraphSelection _graphSelection = new(), _graphInspectorSelection = new();
    private GodotSourceSnapshot? _graphParsedSource;
    private string? _graphParsedRoot, _graphParsedText;
    private long _graphSourceSession;
    private string _graphParseNotice = "";
    private bool _presentingGraph, _showGraphJson;
    private GraphPreview? _graphPreview;
    private GamesGraphCanvasRequest? _pendingGraphCanvasRequest;

    private static bool IsGraphPath(string? path) => path?.EndsWith(
        GodotGameplayGraphService.GraphSuffix, StringComparison.OrdinalIgnoreCase) == true;

    private void MountGraphControls()
    {
        Mount("graph-canvas", _graphCanvas);
        foreach (var key in "graph-status graph-selected graph-preview-state".Split(' ')) Mount(key, new TextBlock());
        foreach (var key in "graph-x graph-y graph-number graph-text graph-output-path".Split(' '))
            Mount(key, new TextBox());
        _loader.ObserveAuthoredControl<TextBox>("games-graph-generated", input =>
        {
            input.IsReadOnly = true;
            _controls["graph-generated"] = input;
        });
        foreach (var key in "graph-nodes graph-connections graph-from-node graph-from-port graph-to-node graph-to-port".Split(' '))
            Mount(key, new ComboBox());
        foreach (var key in ("graph-new graph-add-ready graph-add-number graph-add-text graph-add-position graph-add-print " +
            "graph-apply-node graph-remove-node graph-connect graph-disconnect graph-fit graph-toggle-source graph-generate graph-create-output").Split(' '))
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
        MountGraphAttachmentControls();
    }

    private void InitializeGraphs()
    {
        new GamesCodeEditor(Input("graph-generated")).SetLanguage("generated.cs");
        _graphCanvas.Requested += async request => await SubmitGraphCanvasRequestAsync(request);
        Select("graph-nodes").SelectionChanged += (_, _) =>
        {
            if (_presentingGraph || Select("graph-nodes").SelectedItem is not GraphNodeChoice choice || _graphToken is null) return;
            SelectGraph(new(choice.Id));
        };
        Select("graph-connections").SelectionChanged += (_, _) =>
        {
            if (_presentingGraph || Select("graph-connections").SelectedItem is not GraphEdgeChoice choice || _graphToken is null) return;
            SelectGraph(new(ConnectionId: choice.Id));
        };
        foreach (var key in new[] { "graph-from-node", "graph-to-node" })
            Select(key).SelectionChanged += (_, _) => { if (!_presentingGraph) PresentGraphPorts(); };
        InitializeGraphAttachment();
    }

    private static void DemandGraphSourceBudget(string text, bool bom = false)
    {
        if ((long)GraphUtf8.GetByteCount(text) + (bom ? 3 : 0) > LocalGodotProjectWorkspace.MaximumSourceBytes)
            throw new InvalidDataException("This graph or generated script exceeds the workspace source byte limit. The complete source was retained.");
    }

    private void RefreshGraphProjection()
    {
        var text = Input("source").Text ?? "";
        if (ReferenceEquals(_graphParsedSource, _source) && _graphParsedRoot == _project?.Root
            && _graphParsedText == text && (_graphToken is null || _graphToken.SourceRevision == _sourceRevision)) return;
        var previous = _graphToken;
        if (!ReferenceEquals(_graphParsedSource, _source) || _graphParsedRoot != _project?.Root)
            _graphSourceSession = checked(_graphSourceSession + 1);
        _graphParsedSource = _source; _graphParsedRoot = _project?.Root; _graphParsedText = text;
        _gameplayGraph = null; _graphToken = null; _graphParseNotice = "";
        if (_source is not null && _project is not null && IsGraphPath(_source.RelativePath))
        {
            try
            {
                DemandGraphSourceBudget(text, _source.Utf8Bom);
                var graph = GamesGameplayGraph.Deserialize(text);
                _gameplayGraph = graph;
                _graphToken = new(_project.Root, _source.RelativePath, _sourceRevision,
                    Convert.ToHexString(SHA256.HashData(GraphUtf8.GetBytes(text))), _source.Sha256,
                    graph.Graph.GraphID, graph.Graph.Revision, _graphSourceSession);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException
                or ArgumentException or OverflowException)
            { _graphParseNotice = "Visual graph unavailable: " + error.Message + " The JSON source remains available for repair."; }
        }
        if (previous?.ProjectRoot != _graphToken?.ProjectRoot || previous?.RelativePath != _graphToken?.RelativePath
            || previous?.GraphId != _graphToken?.GraphId)
        {
            _graphSelection = new(); _showGraphJson = false;
            Input("graph-output-path").Text = _graphToken is null ? "" :
                _graphToken.RelativePath[..^GodotGameplayGraphService.GraphSuffix.Length] + GamesCsharpScript.Extension;
        }
        if (_graphSelection.NodeId is { } node && _gameplayGraph?.Graph.Nodes.Any(item => item.NodeID == node) != true
            || _graphSelection.ConnectionId is { } edge && _gameplayGraph?.Graph.Connections.Any(item => item.ConnectionID == edge) != true)
            _graphSelection = new();
        if (!Equals(_graphPreview?.Token, _graphToken)) _graphPreview = null;
    }

    private void PresentGraphs()
    {
        RefreshGraphProjection();
        var isFile = IsGraphPath(_source?.RelativePath);
        // The asset drawer also owns graph creation, so its create action must be live
        // there; the graph surface itself stays with the contextual source pane.
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed && _activeView is "development" or "assets";
        var valid = isFile && _gameplayGraph is not null && _graphToken is not null;
        var selected = _gameplayGraph?.Graph.Nodes.FirstOrDefault(node => node.NodeID == _graphSelection.NodeId);
        _bindings.Set("Games.GraphFile", isFile);
        _bindings.Set("Games.GraphValid", valid);
        _bindings.Set("Games.GraphNodeSelected", selected is not null);
        _bindings.Set("Games.GraphNumber", selected?.TypeName == GamesGameplayGraph.Number);
        _bindings.Set("Games.GraphText", selected?.TypeName == GamesGameplayGraph.Text);
        _bindings.Set("Games.GraphHasPreview", _graphPreview is not null);
        _bindings.Set("Games.ShowSource", _source is not null && (!isFile || _showGraphJson || !valid));
        Label("graph-status", !valid ? _graphParseNotice : "Gameplay · revision " + _gameplayGraph!.Graph.Revision
            + " · " + _gameplayGraph.Graph.Nodes.Count + " nodes · " + _gameplayGraph.Graph.Connections.Count
            + " connections. Edits share the source draft; use Save source to persist them.");
        Label("graph-selected", selected is not null ? selected.TypeName + " · " + selected.NodeID.ToString("D")
            : _graphSelection.ConnectionId is { } edge ? "Connection · " + edge.ToString("D") : "Select a node or connection.");
        Label("graph-preview-state", "C# gameplay source for this exact graph revision. The class name matches the .cs file name the engine loads. Create it at a new .cs path after saving the graph. Scene attachment and engine execution are separate actions.");
        Input("graph-generated").Text = _graphPreview?.Text ?? "";
        Input("graph-generated").IsReadOnly = true;
        _presentingGraph = true;
        try
        {
            if (!Equals(_graphSelectorToken, _graphToken))
            {
                var from = (Select("graph-from-node").SelectedItem as GraphNodeChoice)?.Id;
                var to = (Select("graph-to-node").SelectedItem as GraphNodeChoice)?.Id;
                var nodes = _gameplayGraph?.Graph.Nodes.Select(node => new GraphNodeChoice(node.NodeID, node.TypeName,
                    node.TypeName + " · " + node.NodeID.ToString("N")[..8])).ToArray() ?? [];
                Select("graph-nodes").ItemsSource = nodes;
                Select("graph-from-node").ItemsSource = nodes.Where(node => GraphOutputPorts(node.Type).Length != 0).ToArray();
                Select("graph-to-node").ItemsSource = nodes.Where(node => GraphInputPorts(node.Type).Length != 0).ToArray();
                Select("graph-from-node").SelectedItem = Choices("graph-from-node").FirstOrDefault(node => node.Id == from) ?? Choices("graph-from-node").FirstOrDefault();
                Select("graph-to-node").SelectedItem = Choices("graph-to-node").FirstOrDefault(node => node.Id == to) ?? Choices("graph-to-node").FirstOrDefault();
                var names = nodes.ToDictionary(node => node.Id, node => node.Label);
                Select("graph-connections").ItemsSource = _gameplayGraph?.Graph.Connections.Select(edge =>
                    new GraphEdgeChoice(edge.ConnectionID, names[edge.FromNodeID] + "." + edge.FromPort + " → "
                        + names[edge.ToNodeID] + "." + edge.ToPort)).ToArray() ?? [];
                _graphSelectorToken = _graphToken;
                PresentGraphPorts();
            }
            Select("graph-nodes").SelectedItem = Choices("graph-nodes").FirstOrDefault(node => node.Id == _graphSelection.NodeId);
            Select("graph-connections").SelectedItem = (Select("graph-connections").ItemsSource as IEnumerable<GraphEdgeChoice>)?
                .FirstOrDefault(edge => edge.Id == _graphSelection.ConnectionId);
            if (!Equals(_graphInspectorToken, _graphToken) || _graphInspectorSelection != _graphSelection)
            {
                var state = _gameplayGraph?.States.FirstOrDefault(item => item.NodeID == selected?.NodeID);
                Input("graph-x").Text = state?.X.ToString("R", CultureInfo.InvariantCulture) ?? "";
                Input("graph-y").Text = state?.Y.ToString("R", CultureInfo.InvariantCulture) ?? "";
                Input("graph-number").Text = state?.Number?.ToString("R", CultureInfo.InvariantCulture) ?? "";
                Input("graph-text").Text = state?.Text ?? "";
                _graphInspectorToken = _graphToken; _graphInspectorSelection = _graphSelection;
            }
        }
        finally { _presentingGraph = false; }
        _graphCanvas.SetGraph(_gameplayGraph, _graphToken, _graphSelection);
        Enabled("graph-canvas", ready && valid);
        foreach (var key in "graph-add-ready graph-add-number graph-add-text graph-add-position graph-add-print graph-connect graph-fit graph-generate graph-nodes graph-connections graph-from-node graph-from-port graph-to-node graph-to-port".Split(' '))
            Enabled(key, ready && valid);
        Enabled("graph-add-ready", ready && valid && !_gameplayGraph!.Graph.Nodes.Any(node => node.TypeName == GamesGameplayGraph.OnReady));
        foreach (var key in "graph-x graph-y graph-number graph-text graph-apply-node graph-remove-node".Split(' ')) Enabled(key, ready && selected is not null);
        Enabled("graph-disconnect", ready && valid && _graphSelection.ConnectionId is not null);
        Enabled("graph-toggle-source", ready && isFile);
        Enabled("graph-new", ready && _project is not null && !HasDirtySource && _workspace is IGodotProjectFileOperations);
        Enabled("graph-create-output", ready && valid && _graphPreview is not null && !HasDirtySource && _workspace is IGodotProjectFileOperations);
        Enabled("graph-output-path", ready && valid);
        PresentGraphAttachment();
    }

    private IEnumerable<GraphNodeChoice> Choices(string key) => Select(key).ItemsSource as IEnumerable<GraphNodeChoice> ?? [];
    // Presentation of the canonical five-node catalog only; Connect validates ports and types.
    private static string[] GraphOutputPorts(string type) => type switch
    { GamesGameplayGraph.Number or GamesGameplayGraph.Text => ["value"], _ => ["next"] };
    private static string[] GraphInputPorts(string type) => type switch
    { GamesGameplayGraph.SetPosition2D => ["in", "x", "y"], GamesGameplayGraph.PrintText => ["in", "text"], _ => [] };

    private void PresentGraphPorts()
    {
        foreach (var direction in new[] { "from", "to" })
        {
            var key = "graph-" + direction + "-port";
            var selected = Select(key).SelectedItem as string;
            var node = Select("graph-" + direction + "-node").SelectedItem as GraphNodeChoice;
            var ports = node is null ? [] : direction == "from" ? GraphOutputPorts(node.Type) : GraphInputPorts(node.Type);
            Select(key).ItemsSource = ports;
            Select(key).SelectedItem = ports.Contains(selected) ? selected : ports.FirstOrDefault();
        }
    }

    private void LayoutGraphs(bool narrow)
    {
        _bindings.Set("Games.GraphColumns", narrow ? "1fr" : "1fr 250");
        // The graph work area keeps a measured height. Selecting a node grows the
        // scrolling inspector; that must not resize the canvas or shift pointer
        // coordinates inside it.
        _bindings.Set("Games.GraphHeight", Math.Max(320, (Bounds.Height > 0 ? Bounds.Height : 900) - 303));
        _bindings.Set("Games.GraphRows", narrow ? "1fr 300" : "1fr");
        _bindings.Set("Games.GraphInspectorColumn", narrow ? 0 : 1);
        _bindings.Set("Games.GraphInspectorRow", narrow ? 1 : 0);
    }

    private void SelectGraph(GamesGraphSelection selection)
    {
        if (_gameplayGraph is null || _graphToken is null) return;
        if (selection.NodeId is not null && selection.ConnectionId is not null
            || selection.NodeId is { } node && !_gameplayGraph.Graph.Nodes.Any(item => item.NodeID == node)
            || selection.ConnectionId is { } edge && !_gameplayGraph.Graph.Connections.Any(item => item.ConnectionID == edge))
            throw new InvalidOperationException("The graph selection no longer exists.");
        _graphSelection = selection; PresentGraphs();
    }

    private GraphFields CaptureGraphFields() => new(Input("graph-x").Text ?? "", Input("graph-y").Text ?? "",
        Input("graph-number").Text ?? "", Input("graph-text").Text ?? "",
        (Select("graph-from-node").SelectedItem as GraphNodeChoice)?.Id, Select("graph-from-port").SelectedItem as string,
        (Select("graph-to-node").SelectedItem as GraphNodeChoice)?.Id, Select("graph-to-port").SelectedItem as string,
        Input("graph-output-path").Text ?? "");

    private GraphActionRequest CaptureGraphAction(string action) => new(action, _project, _source, _sourceRevision,
        Input("source").Text ?? "", _activeView is "development" or "assets", _graphToken, _graphSelection,
        CaptureGraphFields(), Input("new-path").Text ?? "", _pendingGraphCanvasRequest, _graphPreview);

    private void DemandGraphContext(GraphActionRequest request)
    {
        if (_disposed || _retiring || !_initialized || _activeView is not ("development" or "assets") || !request.FromDevelopment
            || !ReferenceEquals(_project, request.Project) || !ReferenceEquals(_source, request.Source)
            || _sourceRevision != request.SourceRevision || (Input("source").Text ?? "") != request.SourceText)
            throw new InvalidOperationException("The graph source or project changed while this action was pending. The current draft was retained; retry in the intended graph.");
    }

    private GamesGameplayGraph DemandGraphAction(GraphActionRequest request)
    {
        DemandGraphContext(request); RefreshGraphProjection();
        if (_gameplayGraph is null || request.Token is null || !Equals(request.Token, _graphToken))
            throw new InvalidOperationException("The graph identity or source revision changed. The current draft was retained.");
        return _gameplayGraph;
    }

    // This is the same admission path used by the native canvas. Selection is view state;
    // every source-changing proposal goes through the page's authorized action gate.
    internal Task SubmitGraphCanvasRequestAsync(GamesGraphCanvasRequest request)
    {
        if (_busy || _loadingProject || _disposed || _retiring) return Task.CompletedTask;
        try
        {
            RefreshGraphProjection();
            if (_activeView != "development" || !Equals(request.Token, _graphToken))
                throw new InvalidOperationException("That graph gesture belongs to an earlier source, file or project. The current draft was retained.");
            if (request is GamesGraphSelectRequest select)
            { SelectGraph(select.Selection); return Task.CompletedTask; }
            _pendingGraphCanvasRequest = request;
            try { return ActAsync("graph-canvas"); }
            finally { _pendingGraphCanvasRequest = null; }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { Label("status", error.Message); return Task.CompletedTask; }
    }

    private static string DemandGraphScriptDestination(string text)
    {
        var destination = GodotDiagnostics.SafeProjectRelativePath(text.Trim())
            ?? throw new InvalidDataException("Enter a safe relative .cs gameplay script path in an existing project folder.");
        if (!destination.EndsWith(GamesCsharpScript.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Generated gameplay scripts need a new .cs path.");
        return destination;
    }

    private static double GraphNumber(string text, string label)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new InvalidDataException("Enter a finite " + label + " using a decimal point.");
        return value;
    }

    private void CommitGraph(GraphActionRequest request, GamesGameplayGraph edited, GamesGraphSelection selection)
    {
        DemandGraphAction(request);
        var text = edited.Serialize(); DemandGraphSourceBudget(text, _source!.Utf8Bom);
        _graphSelection = selection;
        Input("source").Text = text; // Existing synchronous source revision and journal handler owns this mutation.
        Label("status", "Graph draft updated. Save source to persist this revision.");
    }

    private async Task ActGraphAsync(GraphActionRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); DemandGraphContext(request);
        if (request.Action == "graph-new") { await CreateGraphAsync(request, token); return; }
        if (request.Action == "graph-toggle-source") { _showGraphJson = !_showGraphJson; return; }
        var graph = DemandGraphAction(request);
        var revision = graph.Graph.Revision;
        var selection = request.Selection;
        switch (request.Action)
        {
            case "graph-fit": _graphCanvas.FitGraph(); return;
            case "graph-add-ready": case "graph-add-number": case "graph-add-text": case "graph-add-position": case "graph-add-print":
            {
                var type = request.Action switch
                {
                    "graph-add-ready" => GamesGameplayGraph.OnReady, "graph-add-number" => GamesGameplayGraph.Number,
                    "graph-add-text" => GamesGameplayGraph.Text, "graph-add-position" => GamesGameplayGraph.SetPosition2D,
                    _ => GamesGameplayGraph.PrintText
                };
                var id = Guid.NewGuid(); var index = graph.Graph.Nodes.Count;
                var state = new GamesGameplayNodeState(id, index % 3 * 280d, index / 3 * 180d,
                    type == GamesGameplayGraph.Number ? 0 : null, type == GamesGameplayGraph.Text ? "" : null);
                CommitGraph(request, graph.AddNode(new(id, type), state, revision), new(id)); return;
            }
            case "graph-apply-node":
            {
                if (_graphSelection != selection || CaptureGraphFields() != request.Fields)
                    throw new InvalidOperationException("The selected node or its fields changed while this edit was pending. Review the current fields and apply again.");
                var node = graph.Graph.Nodes.SingleOrDefault(item => item.NodeID == selection.NodeId)
                    ?? throw new InvalidOperationException("Select a graph node first.");
                if (node.TypeName == GamesGameplayGraph.Text) DemandGraphSourceBudget(request.Fields.Text);
                var state = graph.States.Single(item => item.NodeID == node.NodeID) with
                {
                    X = GraphNumber(request.Fields.X, "canvas X position"), Y = GraphNumber(request.Fields.Y, "canvas Y position"),
                    Number = node.TypeName == GamesGameplayGraph.Number ? GraphNumber(request.Fields.Number, "number literal") : null,
                    Text = node.TypeName == GamesGameplayGraph.Text ? request.Fields.Text : null
                };
                CommitGraph(request, graph.SetNodeState(state, revision), selection); return;
            }
            case "graph-remove-node":
                if (_graphSelection != selection || selection.NodeId is not { } removed) throw new InvalidOperationException("Select the intended graph node again.");
                CommitGraph(request, graph.RemoveNode(removed, revision), new()); return;
            case "graph-connect":
                if (CaptureGraphFields() != request.Fields) throw new InvalidOperationException("The connection fields changed. Review the intended endpoints and connect again.");
                var fields = request.Fields;
                var edge = new GamesGraphConnection(Guid.NewGuid(), fields.From ?? throw new InvalidOperationException("Choose an output node."),
                    fields.FromPort ?? throw new InvalidOperationException("Choose an output port."),
                    fields.To ?? throw new InvalidOperationException("Choose an input node."), fields.ToPort ?? throw new InvalidOperationException("Choose an input port."));
                CommitGraph(request, graph.Connect(edge, revision), new(ConnectionId: edge.ConnectionID)); return;
            case "graph-disconnect":
                if (_graphSelection != selection || selection.ConnectionId is not { } disconnected) throw new InvalidOperationException("Select the intended connection again.");
                CommitGraph(request, graph.Disconnect(disconnected, revision), new()); return;
            case "graph-canvas":
                if (request.CanvasRequest is not { } proposal || !Equals(proposal.Token, request.Token))
                    throw new InvalidOperationException("The graph gesture expired before admission.");
                switch (proposal)
                {
                    case GamesGraphMoveRequest move:
                        if (_graphSelection.NodeId != move.NodeId || !double.IsFinite(move.X) || !double.IsFinite(move.Y))
                            throw new InvalidOperationException("The selected node or proposed canvas position changed.");
                        var moved = graph.States.Single(item => item.NodeID == move.NodeId) with { X = move.X, Y = move.Y };
                        CommitGraph(request, graph.SetNodeState(moved, revision), new(move.NodeId)); return;
                    case GamesGraphConnectRequest connect:
                        var connection = new GamesGraphConnection(Guid.NewGuid(), connect.FromNodeId, connect.FromPort, connect.ToNodeId, connect.ToPort);
                        CommitGraph(request, graph.Connect(connection, revision), new(ConnectionId: connection.ConnectionID)); return;
                    case GamesGraphDeleteRequest delete:
                        if (_graphSelection != delete.Selection) throw new InvalidOperationException("The graph selection changed before removal.");
                        var edited = delete.Selection.NodeId is { } node ? graph.RemoveNode(node, revision)
                            : delete.Selection.ConnectionId is { } selectedEdge ? graph.Disconnect(selectedEdge, revision)
                            : throw new InvalidOperationException("Select a node or connection first.");
                        CommitGraph(request, edited, new()); return;
                    default: throw new InvalidOperationException("Unsupported graph gesture.");
                }
            case "graph-generate":
                var destination = DemandGraphScriptDestination(request.Fields.Destination);
                DemandGraphGeneratedBudget(graph);
                var generated = graph.CompileCsharp(GamesCsharpScript.ClassNameForPath(destination), revision);
                DemandGraphSourceBudget(generated);
                DemandGraphAction(request); _graphPreview = new(request.Token!, generated, destination);
                Label("status", HasDirtySource ? "Generated C# source previewed from the current draft. Save the graph and generate again before creating a script."
                    : "Generated C# source previewed. Create the .cs script explicitly when this path is confirmed."); return;
            case "graph-create-output": await ExportGraphAsync(request, graph, token); return;
        }
    }

    // A shared Text literal may be emitted by many PrintText nodes. Estimate its actual
    // base64 payload before the canonical generator allocates the output. This is a
    // proven lower bound, so it cannot reject a script that actually fits. The exact
    // final UTF-8 count includes all generated syntax after canonical compilation.
    internal static void DemandGraphGeneratedBudget(GamesGameplayGraph graph)
    {
        long bytes = 0;
        var states = graph.States.ToDictionary(state => state.NodeID);
        var inputs = graph.Graph.Connections.ToDictionary(edge => (edge.ToNodeID, edge.ToPort));
        foreach (var node in graph.Graph.Nodes)
        {
            if (node.TypeName == GamesGameplayGraph.PrintText && inputs.TryGetValue((node.NodeID, "text"), out var edge)
                && states[edge.FromNodeID].Text is { } text)
                bytes += 4L * ((GraphUtf8.GetByteCount(text) + 2L) / 3L);
            if (bytes > LocalGodotProjectWorkspace.MaximumSourceBytes)
                throw new InvalidDataException("The complete generated script would exceed the workspace source byte limit. Reduce repeated generated content before exporting.");
        }
    }

    // The canonical application service may resume away from the UI dispatcher. This
    // adapter admits its only publication back on the page's UI ownership thread.
    private sealed class AdmittedGraphFiles(Func<string, string, string, CancellationToken, Task<GodotSourceSnapshot>> create)
        : IGodotProjectFileOperations
    {
        public Task<GodotSourceSnapshot> CreateSourceAsync(string root, string path, string text, CancellationToken token = default) => create(root, path, text, token);
        public Task CreateDirectoryAsync(string root, string path, CancellationToken token = default) => throw new NotSupportedException();
        public Task<GodotProjectFile> ImportAssetAsync(string root, string source, string path, CancellationToken token = default) => throw new NotSupportedException();
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string path, CancellationToken token = default) => throw new NotSupportedException();
    }

    private GodotGameplayGraphService GraphService(GraphActionRequest request, string destination, string expectedText, bool exporting)
        => new(_workspace, new AdmittedGraphFiles((root, path, text, token) =>
        {
            async Task<GodotSourceSnapshot> Publish()
            {
                token.ThrowIfCancellationRequested(); await _authorize(token);
                DemandGraphContext(request); DemandSaved();
                if (exporting)
                {
                    DemandGraphAction(request);
                    if (request.Preview is null || !ReferenceEquals(request.Preview, _graphPreview)
                        || !Equals(request.Preview.Token, _graphToken) || Input("graph-output-path").Text != request.Fields.Destination)
                        throw new InvalidOperationException("The generated preview or destination changed before script creation. Nothing was created; review it and retry.");
                }
                else if (Input("new-path").Text != request.NewPath)
                    throw new InvalidOperationException("The graph destination changed before creation. Review it and retry.");
                if (root != request.Project!.Root || path != destination || text != expectedText)
                    throw new InvalidDataException("The graph service returned different publication content or identity.");
                DemandGraphSourceBudget(text);
                return await FileOperations().CreateSourceAsync(root, path, text, token);
            }
            return Dispatcher.UIThread.CheckAccess() ? Publish()
                : Dispatcher.UIThread.InvokeAsync<Task<GodotSourceSnapshot>>(Publish).GetTask().Unwrap();
        }));

    private async Task CreateGraphAsync(GraphActionRequest request, CancellationToken token)
    {
        var project = request.Project ?? throw new InvalidOperationException("Open a game project first.");
        DemandSaved();
        var relative = GodotDiagnostics.SafeProjectRelativePath(request.NewPath.Trim())
            ?? throw new InvalidDataException("Enter a safe relative .9to1graph.json path in an existing project folder.");
        if (!IsGraphPath(relative)) throw new InvalidDataException("A visual script filename must end in .9to1graph.json.");
        var graph = GamesGameplayGraph.Create(Guid.NewGuid()); var text = graph.Serialize(); DemandGraphSourceBudget(text);
        var created = await GraphService(request, relative, text, false).CreateAsync(project.Root, relative, graph, token);
        try
        {
            token.ThrowIfCancellationRequested(); DemandGraphContext(request); DemandSaved();
            if (created.Root != project.Root || created.Source.RelativePath != relative || created.Source.Text != text)
                throw new InvalidDataException("The graph service returned a different created document.");
            var refreshed = await _workspace.OpenAsync(project.Root, token);
            token.ThrowIfCancellationRequested(); DemandGraphContext(request); DemandSaved();
            if (refreshed.Root != project.Root || !refreshed.Files.Any(file => file.RelativePath == relative && file.CanEdit))
                throw new InvalidDataException("The created graph was not admitted into the project's editable file list.");
            _project = refreshed; PresentFiles();
            await OpenSourceAsync(relative, token, created.Source);
            var admitted = _source;
            if (admitted is null || admitted.RelativePath != relative || admitted.Sha256 != created.Source.Sha256 || HasDirtySource)
                throw new InvalidOperationException("The created graph could not be selected with its exact source baseline.");
            token.ThrowIfCancellationRequested();
            DemandSceneCreationContext(refreshed, admitted, request.SourceRevision);
            SetWorkspaceView("development");
            if (Input("new-path").Text == request.NewPath) Input("new-path").Text = "";
            Label("status", "Created " + relative + ". Add Gameplay nodes; Save source persists their graph and layout.");
        }
        catch (Exception error)
        { throw new InvalidOperationException("Created " + relative + " in " + project.Root + ", but could not finish opening it. " + error.Message, error); }
    }

    private async Task ExportGraphAsync(GraphActionRequest request, GamesGameplayGraph graph, CancellationToken token)
    {
        DemandSaved();
        var preview = request.Preview;
        if (preview is null || !ReferenceEquals(preview, _graphPreview) || !Equals(preview.Token, request.Token))
            throw new InvalidOperationException("Generate a complete preview for the current saved graph first.");
        var destination = DemandGraphScriptDestination(request.Fields.Destination);
        if (!string.Equals(preview.Destination, destination, StringComparison.Ordinal))
            throw new InvalidOperationException("That preview was generated for another path. Generate the preview for this .cs destination again.");
        DemandGraphGeneratedBudget(graph); DemandGraphSourceBudget(preview.Text);
        var project = request.Project!;
        var expected = new GodotGameplayGraphSnapshot(project.Root, request.Source!, graph);
        var created = await GraphService(request, destination, preview.Text, true).ExportNewScriptAsync(expected, destination, token);
        var paired = await ScaffoldCsharpProjectAsync(destination, token);
        try
        {
            token.ThrowIfCancellationRequested(); DemandGraphAction(request); DemandSaved();
            if (created.RelativePath != destination || created.Text != preview.Text)
                throw new InvalidDataException("The created script differs from its reviewed generated preview.");
            var actual = await _workspace.ReadAsync(project.Root, destination, token);
            token.ThrowIfCancellationRequested(); DemandGraphAction(request);
            if (actual.Sha256 != created.Sha256 || actual.Text != preview.Text)
                throw new IOException("The created script changed before verification.");
            var refreshed = await _workspace.OpenAsync(project.Root, token);
            token.ThrowIfCancellationRequested(); DemandGraphAction(request);
            if (refreshed.Root != project.Root) throw new InvalidDataException("The refreshed project identity changed.");
            _project = refreshed; PresentFiles();
            RememberGeneratedGraphExport(expected, actual);
            Label("status", "Created " + destination + " from graph revision " + graph.Graph.Revision + ". Review the C# in Development. It has not been attached to a scene or executed." + paired);
        }
        catch (Exception error)
        { throw new InvalidOperationException("Created " + destination + " in " + project.Root + ", but could not finish verification. " + error.Message, error); }
    }
}
