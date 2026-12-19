using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Anchored comment composer and threads with panel/quote
/// presentation, explicit reply/resolve/reopen, removed-anchor fallback
/// excerpt, per-comment delete permission and explicitly selected mention
/// resolution.</summary>
public sealed class AnchoredCommentService : IAnchoredCommentService
{
    private static readonly string[] EntryPoints = ["selection-context-menu", "Document tools"];

    private readonly JsonState<AnchoredCommentStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AnchoredCommentService(string rootDirectory, IResourceRegistry registry,
        IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<AnchoredCommentStore>(rootDirectory, "info.anchored-comments");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<CommentComposerState> OpenAddCommentAsync(CommentComposerRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ComposerId, nameof(request.ComposerId));
        V10Guard.Required(request.Host.ResourceId, nameof(request.Host.ResourceId));
        V10Guard.Required(request.Anchor, nameof(request.Anchor));
        V10Guard.NotNull(request.SelectedContent, nameof(request.SelectedContent));
        var host = request.Host.WithoutRevision();
        var resolved = await _registry.ResolveAsync(host, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("comments.host_unavailable", "F-INFO", "The commented document is not available.");
        }

        var composer = new StoredComposer
        {
            ComposerId = request.ComposerId,
            PrincipalId = ctx.Principal.PrincipalId,
            Host = host,
            HostRevision = resolved.Resource.Ref.Revision ?? string.Empty,
            Anchor = request.Anchor,
            SelectedContent = request.SelectedContent,
            CaptureExcerptPermitted = request.CaptureExcerptPermitted,
            State = "open",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Composers.ContainsKey(composer.ComposerId))
                {
                    throw V10Guard.Conflict("comments.composer_exists", "F-INFO",
                        "A comment composer with this identity already exists.", ctx.TraceId);
                }

                persisted.Composers[composer.ComposerId] = composer;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("comments.composer_opened", ctx, composer.Host, composer.Anchor, "open", ct).ConfigureAwait(false);
        return ToComposer(composer);
    }

    public async Task<CommentComposerState> CancelAsync(string composerId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(composerId, nameof(composerId));
        var composer = await MutateComposerAsync(composerId, ctx, current =>
        {
            if (current.State != "open")
            {
                throw V10Guard.Conflict("comments.composer_not_open", "F-INFO",
                    "Only an open comment composer can be cancelled.", ctx.TraceId);
            }

            current.State = "cancelled";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("comments.composer_cancelled", ctx, composer.Host, composer.Anchor, "cancelled", ct).ConfigureAwait(false);
        return ToComposer(composer);
    }

    public async Task<CommentThreadState> PostAsync(string composerId, CommentPostRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(composerId, nameof(composerId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Body, nameof(request.Body));
        var mentions = ValidateMentions(request.Body, request.Mentions);
        var composerSnapshot = await ReadOwnedComposerAsync(composerId, ctx, ct).ConfigureAwait(false);
        if (composerSnapshot.State != "open")
        {
            throw V10Guard.Conflict("comments.composer_not_open", "F-INFO",
                "Only an open comment composer can post a comment.", ctx.TraceId);
        }

        var commentId = "comment-" + Guid.NewGuid().ToString("N");
        var thread = new StoredThread
        {
            CommentId = commentId,
            ThreadId = "comment-thread-" + Guid.NewGuid().ToString("N"),
            PrincipalId = composerSnapshot.PrincipalId,
            Host = composerSnapshot.Host,
            Anchor = composerSnapshot.Anchor,
            SelectedContent = composerSnapshot.SelectedContent,
            State = "open",
            AnchorAvailable = true,
            AnchorStatus = "Original location available",
            CaptureExcerptPermitted = composerSnapshot.CaptureExcerptPermitted,
            CapturedExcerpt = composerSnapshot.CaptureExcerptPermitted ? composerSnapshot.SelectedContent : null,
            Entries =
            [
                new StoredEntry
                {
                    CommentId = commentId,
                    AuthorPrincipalId = ctx.Principal.PrincipalId,
                    Body = request.Body,
                    Mentions = mentions,
                    State = "open",
                    At = DateTimeOffset.UtcNow
                }
            ],
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (!persisted.Composers.TryGetValue(composerId, out var composer) ||
                    !string.Equals(composer.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("comments.permission_denied", "F-INFO",
                        "The comment composer belongs to another principal.", ctx.TraceId);
                }

                if (composer.State != "open")
                {
                    throw V10Guard.Conflict("comments.composer_not_open", "F-INFO",
                        "Only an open comment composer can post a comment.", ctx.TraceId);
                }

                composer.State = "posted";
                composer.ThreadId = thread.ThreadId;
                composer.CommentId = thread.CommentId;
                composer.At = DateTimeOffset.UtcNow;
                persisted.Threads[thread.CommentId] = thread;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("comments.posted", ctx, thread.Host, thread.CommentId, "open", ct).ConfigureAwait(false);
        return ToThread(thread);
    }

    public async Task<CommentThreadState> InspectThreadAsync(string commentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        return ToThread(await ReadOwnedThreadAsync(commentId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<CommentThreadState> ReplyAsync(string commentId, CommentReplyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Body, nameof(request.Body));
        var mentions = ValidateMentions(request.Body, request.Mentions);
        var thread = await MutateThreadAsync(commentId, ctx, current =>
        {
            var root = current.Entries.FirstOrDefault(entry => entry.ParentCommentId is null);
            if (root is null || root.State == "deleted")
            {
                throw V10Guard.Conflict("comments.thread_deleted", "F-INFO",
                    "The comment thread has no visible root comment.", ctx.TraceId);
            }

            current.Entries.Add(new StoredEntry
            {
                CommentId = "reply-" + Guid.NewGuid().ToString("N"),
                AuthorPrincipalId = ctx.Principal.PrincipalId,
                Body = request.Body,
                ParentCommentId = current.CommentId,
                Mentions = mentions,
                State = "open",
                At = DateTimeOffset.UtcNow
            });
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("comments.replied", ctx, thread.Host, thread.CommentId, "reply", ct).ConfigureAwait(false);
        return ToThread(thread);
    }

    public async Task<CommentThreadState> ResolveAsync(string commentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        var thread = await MutateThreadAsync(commentId, ctx, current =>
        {
            if (current.State == "resolved")
            {
                throw V10Guard.Conflict("comments.already_resolved", "F-INFO",
                    "The comment thread is already resolved.", ctx.TraceId);
            }

            current.State = "resolved";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("comments.resolved", ctx, thread.Host, thread.CommentId, "resolved", ct).ConfigureAwait(false);
        return ToThread(thread);
    }

    public async Task<CommentThreadState> ReopenAsync(string commentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        var thread = await MutateThreadAsync(commentId, ctx, current =>
        {
            if (current.State != "resolved")
            {
                throw V10Guard.Conflict("comments.not_resolved", "F-INFO",
                    "Only a resolved comment thread can be reopened.", ctx.TraceId);
            }

            current.State = "reopened";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("comments.reopened", ctx, thread.Host, thread.CommentId, "reopened", ct).ConfigureAwait(false);
        return ToThread(thread);
    }

    public async Task<CommentThreadState> RemoveAnchorAsync(string commentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        var thread = await MutateThreadAsync(commentId, ctx, current =>
        {
            current.AnchorAvailable = false;
            current.AnchorStatus = "Original location unavailable";
            current.CapturedExcerpt = current.CaptureExcerptPermitted ? current.SelectedContent : null;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("comments.anchor_removed", ctx, thread.Host, thread.CommentId, "original-unavailable", ct).ConfigureAwait(false);
        return ToThread(thread);
    }

    public async Task<CommentDeleteResult> DeleteAsync(string commentId, string entryId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(commentId, nameof(commentId));
        V10Guard.Required(entryId, nameof(entryId));
        var snapshot = await ReadThreadAsync(commentId, ct).ConfigureAwait(false);
        var target = snapshot.Entries.FirstOrDefault(entry => entry.CommentId == entryId);
        if (target is null)
        {
            throw V10Guard.NotFound("comments.entry_not_found", "F-INFO", "The comment entry does not exist.");
        }

        var permissionTarget = new ResourceRef(entryId, snapshot.Host.Owner, "comment");
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "comment.delete", V10Contract.Version,
                permissionTarget, ctx.Scope, ["delete"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("comments.delete_denied", "F-INFO",
                "Deleting this comment requires the comment's own delete permission.", ctx.TraceId);
        }

        var hostContext = string.Equals(snapshot.Host.Owner, ctx.Principal.PrincipalId, StringComparison.Ordinal)
            ? ctx
            : RequestContext.For(new PrincipalRef(snapshot.Host.Owner, PrincipalKind.User),
                new Scope(ctx.Scope.TenantId, ctx.Scope.WorkspaceId, snapshot.Host.Owner), ctx.SessionId);
        var hostBefore = await _registry.ResolveAsync(snapshot.Host, hostContext, ct).ConfigureAwait(false);
        var thread = await MarkEntryDeletedAsync(commentId, entryId, ctx, ct).ConfigureAwait(false);
        var hostAfter = await _registry.ResolveAsync(thread.Host, hostContext, ct).ConfigureAwait(false);
        var hostContent = hostAfter.Resource?.Content ?? string.Empty;
        var hostRevision = hostAfter.Resource?.Ref.Revision ?? string.Empty;
        var contentPreserved = hostBefore.Availability == hostAfter.Availability &&
                               hostBefore.Resource?.Content == hostAfter.Resource?.Content &&
                               hostBefore.Resource?.Ref.Revision == hostAfter.Resource?.Ref.Revision &&
                               thread.SelectedContent == snapshot.SelectedContent;
        await AuditAsync("comments.deleted", ctx, thread.Host, entryId, "deleted", ct).ConfigureAwait(false);
        return new CommentDeleteResult(
            commentId,
            entryId,
            Deleted: true,
            PermissionRequired: "comment.delete",
            SelectedContentPreserved: contentPreserved,
            thread.SelectedContent,
            hostContent,
            hostRevision,
            ToThread(thread),
            "The comment was marked deleted under its own permission; the selected content and document were not deleted.",
            DateTimeOffset.UtcNow);
    }

    private static IReadOnlyList<StoredMention> ValidateMentions(string body,
        IReadOnlyList<CommentMentionInput>? mentions)
    {
        var result = new List<StoredMention>();
        foreach (var mention in mentions ?? [])
        {
            if (string.IsNullOrWhiteSpace(mention.Token) || !body.Contains(mention.Token, StringComparison.Ordinal))
            {
                throw V10Guard.Validation("comments.mention_token_required", "F-INFO",
                    "A mention must identify its token as it appears in the comment body.");
            }

            if (string.IsNullOrWhiteSpace(mention.SelectedPrincipalId))
            {
                throw V10Guard.Validation("comments.mention_selection_required", "F-INFO",
                    "A mention must resolve the explicitly selected person rather than an arbitrary matching name.");
            }

            result.Add(new StoredMention
            {
                Token = mention.Token.Trim(),
                PrincipalId = mention.SelectedPrincipalId.Trim(),
                DisplayName = mention.SelectedDisplayName.Trim(),
                ResolutionSource = "selected-person"
            });
        }

        return result;
    }

    private static CommentComposerState ToComposer(StoredComposer composer) =>
        new(
            composer.ComposerId,
            composer.PrincipalId,
            composer.Host,
            composer.HostRevision,
            composer.Anchor,
            composer.SelectedContent,
            composer.SelectedContent,
            "right",
            EntryPoints,
            "Add comment",
            composer.State,
            composer.ThreadId,
            composer.CommentId,
            DocumentChanged: false,
            composer.At);

    private static CommentThreadState ToThread(StoredThread thread) =>
        new(
            thread.CommentId,
            thread.ThreadId,
            thread.PrincipalId,
            thread.Host,
            thread.Anchor,
            thread.SelectedContent,
            thread.State,
            thread.AnchorAvailable,
            thread.AnchorStatus,
            thread.CaptureExcerptPermitted,
            thread.CapturedExcerpt,
            "right",
            thread.CaptureExcerptPermitted ? thread.SelectedContent : null,
            thread.Entries.Select(ToEntry).ToArray(),
            thread.At);

    private static CommentEntryState ToEntry(StoredEntry entry) =>
        new(
            entry.CommentId,
            entry.AuthorPrincipalId,
            entry.Body,
            entry.ParentCommentId,
            entry.State,
            entry.Mentions.Select(item => new ResolvedCommentMention(item.Token, item.PrincipalId,
                item.DisplayName, item.ResolutionSource)).ToArray(),
            entry.At);

    private async Task<StoredComposer> ReadOwnedComposerAsync(string composerId, RequestContext ctx,
        CancellationToken ct)
    {
        var composer = await _state.ReadAsync(persisted =>
            persisted.Composers.TryGetValue(composerId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (composer is null)
        {
            throw V10Guard.NotFound("comments.composer_not_found", "F-INFO", "The comment composer does not exist.");
        }

        if (!string.Equals(composer.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("comments.permission_denied", "F-INFO",
                "The comment composer belongs to another principal.", ctx.TraceId);
        }

        return composer;
    }

    private async Task<StoredComposer> MutateComposerAsync(string composerId, RequestContext ctx,
        Func<StoredComposer, StoredComposer> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Composers.TryGetValue(composerId, out var current))
                {
                    throw V10Guard.NotFound("comments.composer_not_found", "F-INFO", "The comment composer does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("comments.permission_denied", "F-INFO",
                        "The comment composer belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Composers[composerId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredThread> ReadThreadAsync(string commentId, CancellationToken ct)
    {
        var thread = await _state.ReadAsync(persisted =>
            persisted.Threads.TryGetValue(commentId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (thread is null)
        {
            throw V10Guard.NotFound("comments.thread_not_found", "F-INFO", "The comment thread does not exist.");
        }

        return thread;
    }

    private async Task<StoredThread> ReadOwnedThreadAsync(string commentId, RequestContext ctx, CancellationToken ct)
    {
        var thread = await ReadThreadAsync(commentId, ct).ConfigureAwait(false);
        if (!string.Equals(thread.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("comments.permission_denied", "F-INFO",
                "The comment thread belongs to another principal.", ctx.TraceId);
        }

        return thread;
    }

    private async Task<StoredThread> MutateThreadAsync(string commentId, RequestContext ctx,
        Func<StoredThread, StoredThread> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Threads.TryGetValue(commentId, out var current))
                {
                    throw V10Guard.NotFound("comments.thread_not_found", "F-INFO", "The comment thread does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("comments.permission_denied", "F-INFO",
                        "The comment thread belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Threads[commentId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredThread> MarkEntryDeletedAsync(string commentId, string entryId, RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Threads.TryGetValue(commentId, out var current))
                {
                    throw V10Guard.NotFound("comments.thread_not_found", "F-INFO", "The comment thread does not exist.");
                }

                var entry = current.Entries.FirstOrDefault(item => item.CommentId == entryId);
                if (entry is null)
                {
                    throw V10Guard.NotFound("comments.entry_not_found", "F-INFO", "The comment entry does not exist.");
                }

                if (entry.State == "deleted")
                {
                    throw V10Guard.Conflict("comments.already_deleted", "F-INFO",
                        "The comment entry is already deleted.", ctx.TraceId);
                }

                entry.State = "deleted";
                entry.At = DateTimeOffset.UtcNow;
                current.At = DateTimeOffset.UtcNow;
                return current;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef host, string targetId,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(targetId, ctx.Principal.PrincipalId, "comment"), host.Owner, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class AnchoredCommentStore
    {
        public Dictionary<string, StoredComposer> Composers { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredThread> Threads { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredComposer
    {
        public string ComposerId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public ResourceRef Host { get; set; } = new("", "", "");
        public string HostRevision { get; set; } = string.Empty;
        public string Anchor { get; set; } = string.Empty;
        public string SelectedContent { get; set; } = string.Empty;
        public bool CaptureExcerptPermitted { get; set; } = true;
        public string State { get; set; } = "open";
        public string? ThreadId { get; set; }
        public string? CommentId { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredThread
    {
        public string CommentId { get; set; } = string.Empty;
        public string ThreadId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public ResourceRef Host { get; set; } = new("", "", "");
        public string Anchor { get; set; } = string.Empty;
        public string SelectedContent { get; set; } = string.Empty;
        public string State { get; set; } = "open";
        public bool AnchorAvailable { get; set; } = true;
        public string AnchorStatus { get; set; } = "Original location available";
        public bool CaptureExcerptPermitted { get; set; } = true;
        public string? CapturedExcerpt { get; set; }
        public List<StoredEntry> Entries { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredEntry
    {
        public string CommentId { get; set; } = string.Empty;
        public string AuthorPrincipalId { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string? ParentCommentId { get; set; }
        public string State { get; set; } = "open";
        public IReadOnlyList<StoredMention> Mentions { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredMention
    {
        public string Token { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string ResolutionSource { get; set; } = "selected-person";
    }
}
