using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Canonical Work selected-document-content context with context pills,
/// non-destructive proposed edits in editor/difference view, original-location
/// inspection and continuation of the same conversation in Spaces.</summary>
public sealed class WorkDocumentContextService : IWorkDocumentContextService
{
    private static readonly string[] Apps = ["write", "present", "boards", "canvas", "flow", "decks", "forms"];
    private static readonly string[] AppLabels = ["Write", "Present", "Boards", "Canvas", "Flow", "Decks", "Forms"];
    private static readonly string[] SelectionKinds = ["text", "slide", "objects", "range", "cards"];

    private readonly JsonState<WorkDocumentContextStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WorkDocumentContextService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<WorkDocumentContextStore>(rootDirectory, "platform.work-document-context");
        _audit = audit;
    }

    public async Task<WorkDocumentContextView> StartAsync(WorkDocumentContextStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ContextId) ||
            string.IsNullOrWhiteSpace(request.DocumentId) || string.IsNullOrWhiteSpace(request.DocumentTitle) ||
            string.IsNullOrWhiteSpace(request.DocumentRevision) || string.IsNullOrWhiteSpace(request.DocumentFormat) ||
            string.IsNullOrWhiteSpace(request.DocumentContent) || request.Selection is null)
        {
            throw V10Guard.Validation("work-document.context_invalid", "F-PLAT",
                "A Work document context requires identity, document identity/title/revision/format/content and a selection.");
        }

        var app = NormalizeChoice(request.App, Apps, "work-document.app_invalid",
            "Work document context app must be Write, Present, Boards, Canvas, Flow, Decks or Forms.");
        var label = AppLabels[Array.IndexOf(Apps, app)];
        var selection = ValidateSelection(request.Selection);
        var contextId = request.ContextId.Trim();
        var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? $"conversation-{app}-{contextId}"
            : request.ConversationId.Trim();
        StoredWorkDocument? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Contexts.ContainsKey(contextId))
                {
                    throw V10Guard.Conflict("work-document.exists", "F-PLAT",
                        "A Work document context with this identity already exists.", ctx.TraceId);
                }

                var context = new StoredWorkDocument
                {
                    ContextId = contextId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    App = app,
                    AppLabel = label,
                    DocumentId = request.DocumentId.Trim(),
                    DocumentTitle = request.DocumentTitle.Trim(),
                    DocumentRevision = request.DocumentRevision.Trim(),
                    DocumentFormat = request.DocumentFormat.Trim(),
                    DocumentContent = request.DocumentContent,
                    ConversationId = conversationId,
                    ConversationPosition = "beside-active-item",
                    Selection = selection,
                    Message = $"{label} opened the agent conversation beside active item {request.DocumentTitle.Trim()}; context pills identify the document and selected {selection.Kind} {selection.Label}@{selection.Revision}.",
                    At = DateTimeOffset.UtcNow
                };
                persisted.Contexts[contextId] = context;
                return context;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("work_document_context.started", ctx, created!, contextId, ct).ConfigureAwait(false);
        return ToView(created!);
    }

    public async Task<WorkDocumentContextView> OpenAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        return ToView(await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<WorkDocumentEditView> ProposeEditAsync(string contextId, WorkDocumentEditRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        if (request is null || string.IsNullOrWhiteSpace(request.EditId) ||
            string.IsNullOrWhiteSpace(request.Description) ||
            string.IsNullOrWhiteSpace(request.OriginalText) ||
            string.IsNullOrWhiteSpace(request.ProposedText))
        {
            throw V10Guard.Validation("work-document.edit_invalid", "F-PLAT",
                "A proposed edit requires identity, description, original content and proposed content.");
        }

        var editId = request.EditId.Trim();
        StoredWorkEdit? stored = null;
        var updated = await MutateOwnedAsync(contextId.Trim(), ctx, current =>
        {
            if (current.ProposedEdits.Any(edit => string.Equals(edit.EditId, editId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("work-document.edit_exists", "F-PLAT",
                    "A proposed edit with this identity already exists.", ctx.TraceId);
            }

            var index = current.DocumentContent.IndexOf(request.OriginalText, StringComparison.Ordinal);
            if (index < 0)
            {
                throw V10Guard.Conflict("work-document.original_not_found", "F-PLAT",
                    "The original selected content no longer exists in the document; refresh the selected content before proposing an edit.", ctx.TraceId);
            }

            var prefix = current.DocumentContent[..index];
            var suffix = current.DocumentContent[(index + request.OriginalText.Length)..];
            var proposed = prefix + request.ProposedText + suffix;
            var preservesSurrounding = proposed.StartsWith(prefix, StringComparison.Ordinal) &&
                proposed.EndsWith(suffix, StringComparison.Ordinal);
            stored = new StoredWorkEdit
            {
                EditId = editId,
                Description = request.Description.Trim(),
                OriginalText = request.OriginalText,
                ProposedText = request.ProposedText,
                OriginalDocumentContent = current.DocumentContent,
                ProposedDocumentContent = proposed,
                Difference = $"- {request.OriginalText}\n+ {request.ProposedText}",
                DocumentFormat = current.DocumentFormat,
                State = "proposed",
                PreservesSurroundingContent = preservesSurrounding,
                PreservesFormatting = true,
                Message = $"Proposed edit {editId} appears in the {current.AppLabel} editor and difference view, preserving surrounding content and {current.DocumentFormat} formatting.",
                At = DateTimeOffset.UtcNow
            };
            current.ProposedEdits.Add(stored);
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("work_document_context.edit_proposed", ctx, updated, editId, ct).ConfigureAwait(false);
        return ToEditView(updated.ContextId, stored!);
    }

    public async Task<WorkDocumentInspectionView> InspectAtOriginalLocationAsync(string contextId, string editId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        V10Guard.Required(editId, nameof(editId));
        var current = await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false);
        var edit = FindEdit(current, editId.Trim());
        var location = $"{current.DocumentId}:{current.Selection.Kind}:{current.Selection.SelectionId}@{current.Selection.Revision}";
        await AuditAsync("work_document_context.original_location_inspected", ctx, current, edit.EditId, ct).ConfigureAwait(false);
        return new(
            current.ContextId,
            current.DocumentId,
            current.DocumentTitle,
            current.DocumentRevision,
            location,
            current.Selection,
            ToEditView(current.ContextId, edit),
            current.ConversationId,
            CanContinueInSpaces: true,
            $"Inspected proposed edit {edit.EditId} at its original location {location}; the same conversation {current.ConversationId} can continue in Spaces.",
            DateTimeOffset.UtcNow);
    }

    public async Task<WorkDocumentContextView> ContinueInSpacesAsync(string contextId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(contextId, nameof(contextId));
        var current = await ReadOwnedAsync(contextId.Trim(), ctx, ct).ConfigureAwait(false);
        await AuditAsync("work_document_context.continued_in_spaces", ctx, current, current.ConversationId, ct).ConfigureAwait(false);
        return ToView(current, $"Continuing the same conversation {current.ConversationId} in Spaces with the Work document pills and proposed edits retained.");
    }

    private async Task<StoredWorkDocument> ReadOwnedAsync(string contextId, RequestContext ctx, CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Contexts.TryGetValue(contextId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("work-document.not_found", "F-PLAT",
                "The Work document context does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredWorkDocument> MutateOwnedAsync(string contextId, RequestContext ctx,
        Func<StoredWorkDocument, StoredWorkDocument> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Contexts.TryGetValue(contextId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("work-document.not_found", "F-PLAT",
                        "The Work document context does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Contexts[contextId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static WorkDocumentSelection ValidateSelection(WorkDocumentSelection selection)
    {
        var kind = NormalizeChoice(selection.Kind, SelectionKinds, "work-document.selection_kind_invalid",
            "Selected document content must be text, slide, objects, range or cards.");
        if (string.IsNullOrWhiteSpace(selection.SelectionId) || string.IsNullOrWhiteSpace(selection.Label) ||
            string.IsNullOrWhiteSpace(selection.Revision))
        {
            throw V10Guard.Validation("work-document.selection_invalid", "F-PLAT",
                "Selected document content requires identity, label and revision.");
        }

        var items = (selection.Items ?? []).Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (kind is "text" or "range" && string.IsNullOrWhiteSpace(selection.Excerpt))
        {
            throw V10Guard.Validation("work-document.selection_invalid", "F-PLAT",
                "Text and range selections require the selected excerpt.");
        }

        if (kind is "objects" or "cards" && items.Length == 0)
        {
            throw V10Guard.Validation("work-document.selection_invalid", "F-PLAT",
                "Object and card selections require at least one selected item.");
        }

        return new(kind, selection.SelectionId.Trim(), selection.Label.Trim(), selection.Revision.Trim(),
            selection.Excerpt, items);
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return match;
    }

    private static StoredWorkEdit FindEdit(StoredWorkDocument current, string editId) =>
        current.ProposedEdits.FirstOrDefault(edit =>
            string.Equals(edit.EditId, editId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("work-document.edit_not_found", "F-PLAT",
            "The proposed edit does not exist in this Work document context.");

    private static WorkDocumentEditView ToEditView(string contextId, StoredWorkEdit edit) =>
        new(
            contextId,
            edit.EditId,
            edit.Description,
            edit.OriginalText,
            edit.ProposedText,
            edit.OriginalDocumentContent,
            edit.ProposedDocumentContent,
            edit.Difference,
            edit.DocumentFormat,
            edit.State,
            AppearsInEditor: true,
            AppearsInDifferenceView: true,
            edit.PreservesSurroundingContent,
            edit.PreservesFormatting,
            edit.Message,
            edit.At);

    private static WorkDocumentContextView ToView(StoredWorkDocument current, string? messageOverride = null)
    {
        var documentPill = new DevelopmentContextPill(
            $"document:{current.DocumentId}",
            "document",
            current.DocumentId,
            current.DocumentTitle,
            current.DocumentRevision,
            "document",
            $"document:{current.DocumentId}@{current.DocumentRevision}");
        var selectionPill = new DevelopmentContextPill(
            $"{current.Selection.Kind}:{current.Selection.SelectionId}",
            current.Selection.Kind,
            current.Selection.SelectionId,
            current.Selection.Label,
            current.Selection.Revision,
            current.Selection.Kind,
            $"{current.Selection.Kind}:{current.Selection.SelectionId}@{current.Selection.Revision}");
        return new(
            current.ContextId,
            current.PrincipalId,
            current.App,
            current.AppLabel,
            current.DocumentId,
            current.DocumentTitle,
            current.DocumentRevision,
            current.DocumentFormat,
            current.DocumentContent,
            current.ConversationId,
            current.ConversationPosition,
            ConversationBesideActiveItem: true,
            current.Selection,
            [documentPill, selectionPill],
            current.ProposedEdits.Select(edit => ToEditView(current.ContextId, edit)).ToArray(),
            messageOverride ?? current.Message,
            current.At);
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredWorkDocument context,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(context.ContextId, context.PrincipalId, "work.document-context"),
                context.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class WorkDocumentContextStore
    {
        public Dictionary<string, StoredWorkDocument> Contexts { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredWorkDocument
    {
        public string ContextId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string App { get; set; } = string.Empty;
        public string AppLabel { get; set; } = string.Empty;
        public string DocumentId { get; set; } = string.Empty;
        public string DocumentTitle { get; set; } = string.Empty;
        public string DocumentRevision { get; set; } = string.Empty;
        public string DocumentFormat { get; set; } = string.Empty;
        public string DocumentContent { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string ConversationPosition { get; set; } = string.Empty;
        public WorkDocumentSelection Selection { get; set; } = new("", "", "", "");
        public List<StoredWorkEdit> ProposedEdits { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredWorkEdit
    {
        public string EditId { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string OriginalText { get; set; } = string.Empty;
        public string ProposedText { get; set; } = string.Empty;
        public string OriginalDocumentContent { get; set; } = string.Empty;
        public string ProposedDocumentContent { get; set; } = string.Empty;
        public string Difference { get; set; } = string.Empty;
        public string DocumentFormat { get; set; } = string.Empty;
        public string State { get; set; } = "proposed";
        public bool PreservesSurroundingContent { get; set; }
        public bool PreservesFormatting { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
