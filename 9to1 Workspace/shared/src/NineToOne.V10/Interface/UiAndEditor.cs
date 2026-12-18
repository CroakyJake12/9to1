using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Interface;

/// <summary>Canonical 9UI component runtime state and semantic tree inspection.</summary>
public sealed class UiRuntime : IUiRuntime
{
    private readonly JsonState<UiState> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UiRuntime(string rootDirectory)
    {
        _state = new JsonState<UiState>(rootDirectory, "interface.ui");
    }

    public async Task<MountedSurface> MountAsync(UiNode root, string hostKind, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(root, nameof(root));
        if (root.ComponentId.StartsWith("cui.", StringComparison.OrdinalIgnoreCase) && !root.ComponentId.StartsWith("9ui.", StringComparison.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("interface.legacy_component_alias", "F-IFACE", "CUI component identifiers are compatibility aliases; canonical runtime components use 9ui.");
        }

        V10Guard.Required(root.NodeId, nameof(root.NodeId));
        V10Guard.Required(root.ComponentId, nameof(root.ComponentId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var mounted = new MountedSurface($"surface-{Guid.NewGuid():N}", hostKind, root, "mounted", DateTimeOffset.UtcNow);
                state.Surfaces[mounted.SurfaceId] = mounted;
                return mounted;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UiReceipt> UpdateAsync(string surfaceId, UiNode root, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        V10Guard.NotNull(root, nameof(root));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Surfaces.TryGetValue(surfaceId, out var current))
                {
                    throw V10Guard.NotFound("interface.surface_not_found", "F-IFACE", "The mounted surface does not exist.");
                }

                state.Surfaces[surfaceId] = current with { Root = root, State = "mounted" };
                return new UiReceipt($"ui-{Guid.NewGuid():N}", surfaceId, "mounted", DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UiReceipt> UnmountAsync(string surfaceId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        if (mode is not ("preserve_state" or "dispose"))
        {
            throw V10Guard.Validation("interface.unmount_mode_invalid", "F-IFACE", "Unmount mode must be preserve_state or dispose.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Surfaces.TryGetValue(surfaceId, out var current))
                {
                    throw V10Guard.NotFound("interface.surface_not_found", "F-IFACE", "The mounted surface does not exist.");
                }

                state.Surfaces[surfaceId] = current with { State = mode == "preserve_state" ? "unmounted_preserved" : "disposed" };
                return new UiReceipt($"ui-{Guid.NewGuid():N}", surfaceId, state.Surfaces[surfaceId].State, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SemanticTree> InspectAsync(string surfaceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Surfaces.TryGetValue(surfaceId, out var current) || current.State != "mounted")
                {
                    throw V10Guard.NotFound("interface.surface_not_found", "F-IFACE", "The mounted surface does not exist.");
                }

                return Project(current.Root);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static SemanticTree Project(UiNode node)
    {
        var role = node.Props.TryGetValue("role", out var explicitRole) ? explicitRole : node.ComponentId;
        var name = node.Props.TryGetValue("name", out var explicitName) ? explicitName : node.NodeId;
        var states = node.Props
            .Where(pair => pair.Key.StartsWith("state.", StringComparison.Ordinal))
            .Select(pair => $"{pair.Key[6..]}={pair.Value}")
            .ToArray();
        return new SemanticTree(node.NodeId, role, name, states, node.Children.Select(Project).ToArray());
    }

    private sealed class UiState
    {
        public Dictionary<string, MountedSurface> Surfaces { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>One authoritative visual/source draft and one undo history per shared editor session.</summary>
public sealed class VisualEditorService : IVisualEditorService
{
    private readonly JsonState<EditorStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DraftSession> _sessions = new(StringComparer.Ordinal);

    public VisualEditorService(string rootDirectory)
    {
        _state = new JsonState<EditorStore>(rootDirectory, "interface.editor");
    }

    public async Task<EditorSession> OpenAsync(string documentId, string domainCodec, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(domainCodec, nameof(domainCodec));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _state.ReadAsync(state => state.Documents.TryGetValue(documentId, out var found) ? found : null, ct).ConfigureAwait(false);
            var session = new DraftSession
            {
                SessionId = $"editor-{Guid.NewGuid():N}",
                DocumentId = documentId,
                DomainCodec = domainCodec,
                Revision = existing?.Revision ?? "0",
                Nodes = existing is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(existing.SourceByNode, StringComparer.Ordinal),
                Unsupported = existing is null ? [] : existing.UnsupportedConstructs.ToList(),
                DraftState = "clean"
            };
            _sessions[session.SessionId] = session;
            return new EditorSession(session.SessionId, session.DocumentId, session.Revision, session.DomainCodec);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DraftPatchReceipt> ApplyAsync(string sessionId, AuthoringCommand command, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.NotNull(command, nameof(command));
        if (command.Kind is not ("visual.set" or "source.set"))
        {
            throw V10Guard.Validation("interface.authoring_command_invalid", "F-IFACE", "The authoring command must be visual.set or source.set.");
        }

        V10Guard.Required(command.TargetNodeId, nameof(command.TargetNodeId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw V10Guard.NotFound("interface.editor_session_not_found", "F-IFACE", "The editor session is not open.");
            }

            var before = session.Snapshot();
            session.Undo.Add(before);
            session.Redo.Clear();
            session.Nodes[command.TargetNodeId] = command.Payload;
            if (command.Kind == "source.set" && command.Payload.Contains("UNSUPPORTED", StringComparison.Ordinal))
            {
                var marker = $"{command.TargetNodeId}: unsupported source construct preserved";
                if (!session.Unsupported.Contains(marker, StringComparer.Ordinal))
                {
                    session.Unsupported.Add(marker);
                }

                session.DraftState = "invalid_source";
            }
            else
            {
                session.DraftState = "dirty";
            }

            var undoEntryId = $"undo-{Guid.NewGuid():N}";
            session.Revision = NextRevision(session);
            return new DraftPatchReceipt($"patch-{Guid.NewGuid():N}", sessionId, session.Revision, undoEntryId, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<RevisionReceipt> UndoAsync(string sessionId, RequestContext ctx, CancellationToken ct = default) =>
        StepAsync(sessionId, undo: true, ctx, ct);

    public Task<RevisionReceipt> RedoAsync(string sessionId, RequestContext ctx, CancellationToken ct = default) =>
        StepAsync(sessionId, undo: false, ctx, ct);

    public async Task<SaveReceipt> SaveAsync(string sessionId, string expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw V10Guard.NotFound("interface.editor_session_not_found", "F-IFACE", "The editor session is not open.");
            }

            if (session.Revision != expectedRevision)
            {
                throw V10Guard.Conflict("interface.draft_conflict", "F-IFACE", "The draft changed before saving; compare or reload before committing.", ctx.TraceId);
            }

            var document = new DesignDocument(
                session.DocumentId,
                session.Revision,
                new Dictionary<string, string>(session.Nodes, StringComparer.Ordinal),
                session.Unsupported.ToArray(),
                "clean");
            await _state.MutateAsync(state =>
            {
                state.Documents[session.DocumentId] = document;
                return true;
            }, ct).ConfigureAwait(false);
            session.DraftState = "clean";
            return new SaveReceipt($"save-{Guid.NewGuid():N}", session.DocumentId, session.Revision, DateTimeOffset.UtcNow, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PreviewHandle> PreviewAsync(string sessionId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(mode, nameof(mode));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw V10Guard.NotFound("interface.editor_session_not_found", "F-IFACE", "The editor session is not open.");
            }

            return session.DraftState == "invalid_source"
                ? new PreviewHandle($"preview-{Guid.NewGuid():N}", sessionId, mode, "invalid_source", "last_valid_preview_labelled_separately")
                : new PreviewHandle($"preview-{Guid.NewGuid():N}", sessionId, mode, "current", "draft_preview");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DesignDocument> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw V10Guard.NotFound("interface.editor_session_not_found", "F-IFACE", "The editor session is not open.");
            }

            return new DesignDocument(session.DocumentId, session.Revision, new Dictionary<string, string>(session.Nodes, StringComparer.Ordinal), session.Unsupported.ToArray(), session.DraftState);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<RevisionReceipt> StepAsync(string sessionId, bool undo, RequestContext ctx, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw V10Guard.NotFound("interface.editor_session_not_found", "F-IFACE", "The editor session is not open.");
            }

            var stack = undo ? session.Undo : session.Redo;
            if (stack.Count == 0)
            {
                throw V10Guard.Conflict(undo ? "interface.undo_empty" : "interface.redo_empty", "F-IFACE", undo ? "There is no draft undo entry." : "There is no draft redo entry.", ctx.TraceId);
            }

            var target = undo ? session.Redo : session.Undo;
            var snapshot = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            target.Add(session.Snapshot());
            session.Restore(snapshot);
            session.DraftState = "dirty";
            session.Revision = NextRevision(session);
            return new RevisionReceipt($"editor-{Guid.NewGuid():N}", sessionId, session.Revision, undo ? "undo" : "redo", DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NextRevision(DraftSession session) => $"d-{++session.Counter}";

    private sealed class DraftSession
    {
        public string SessionId { get; set; } = "";
        public string DocumentId { get; set; } = "";
        public string DomainCodec { get; set; } = "";
        public string Revision { get; set; } = "0";
        public int Counter { get; set; }
        public Dictionary<string, string> Nodes { get; set; } = new(StringComparer.Ordinal);
        public List<string> Unsupported { get; set; } = [];
        public List<Snapshot> Undo { get; set; } = [];
        public List<Snapshot> Redo { get; set; } = [];
        public string DraftState { get; set; } = "clean";

        public Snapshot Snapshot() => new(Revision, new Dictionary<string, string>(Nodes, StringComparer.Ordinal), Unsupported.ToArray(), DraftState);

        public void Restore(Snapshot snapshot)
        {
            Nodes = new Dictionary<string, string>(snapshot.Nodes, StringComparer.Ordinal);
            Unsupported = snapshot.Unsupported.ToList();
            DraftState = snapshot.DraftState;
        }
    }

    private sealed record Snapshot(string Revision, Dictionary<string, string> Nodes, string[] Unsupported, string DraftState);

    private sealed class EditorStore
    {
        public Dictionary<string, DesignDocument> Documents { get; set; } = new(StringComparer.Ordinal);
    }
}
