using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Share review audience/restricted-original listing, owner access
/// flow/snapshot/restricted-link choices, export previews and explicit
/// snapshot publication under source export restrictions.</summary>
public sealed class SharingReferencesService : ISharingReferencesService
{
    private static readonly string[] Actions = ["share-original", "include-snapshot", "keep-restricted-link"];
    private const string DefaultPlaceholder = "Permission required to view this referenced original.";

    private readonly JsonState<SharingReferencesStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SharingReferencesService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<SharingReferencesStore>(rootDirectory, "info.sharing-references");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ShareReview> CreateReviewAsync(ShareReviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ShareId, nameof(request.ShareId));
        V10Guard.Required(request.Host.ResourceId, nameof(request.Host.ResourceId));
        V10Guard.NotNull(request.HostAudience, nameof(request.HostAudience));
        V10Guard.NotNull(request.LinkedOriginals, nameof(request.LinkedOriginals));
        if (request.HostAudience.Count == 0)
        {
            throw V10Guard.Validation("sharing.audience_required", "F-INFO",
                "A host share review must list its host audience.");
        }

        if (request.HostAudience.Any(member => string.IsNullOrWhiteSpace(member.PrincipalId)))
        {
            throw V10Guard.Validation("sharing.audience_member_required", "F-INFO",
                "Each host audience member must identify a principal.");
        }

        if (request.LinkedOriginals.Any(item => string.IsNullOrWhiteSpace(item.ReferenceId) ||
                                                string.IsNullOrWhiteSpace(item.Original.ResourceId) ||
                                                string.IsNullOrWhiteSpace(item.OriginalName)))
        {
            throw V10Guard.Validation("sharing.reference_required", "F-INFO",
                "Each linked original must identify its reference, owner resource and original name.");
        }

        if (request.LinkedOriginals.Select(item => item.ReferenceId).Distinct(StringComparer.Ordinal).Count() !=
            request.LinkedOriginals.Count)
        {
            throw V10Guard.Validation("sharing.reference_duplicate", "F-INFO",
                "Linked originals in a share review must have distinct reference identities.");
        }

        var references = new List<StoredReference>();
        foreach (var input in request.LinkedOriginals)
        {
            if (input.SnapshotRequested && !input.ExportAllowed)
            {
                throw V10Guard.Validation("sharing.snapshot_export_restricted", "F-INFO",
                    "Snapshot inclusion is explicit publication of captured content and follows its source's export restrictions.");
            }

            if (input.SnapshotRequested && string.IsNullOrWhiteSpace(input.SnapshotContent))
            {
                throw V10Guard.Validation("sharing.snapshot_content_required", "F-INFO",
                    "Explicit snapshot inclusion requires the captured content to publish.");
            }

            var mayPrevent = await MayPreventViewingAsync(input.Original, request.HostAudience, ctx, ct).ConfigureAwait(false);
            var published = input.SnapshotRequested;
            var placeholderText = string.IsNullOrWhiteSpace(input.PlaceholderText)
                ? DefaultPlaceholder
                : input.PlaceholderText.Trim();
            var state = new StoredReference
            {
                ReferenceId = input.ReferenceId,
                Original = input.Original.WithoutRevision(),
                OriginalName = input.OriginalName.Trim(),
                MayPreventViewing = mayPrevent,
                SnapshotRequested = input.SnapshotRequested,
                SnapshotPublished = published,
                SnapshotContent = input.SnapshotContent,
                ExportAllowed = input.ExportAllowed,
                KeepRestrictedLink = input.KeepRestrictedLink,
                PlaceholderPermitted = input.PlaceholderPermitted,
                PlaceholderText = placeholderText,
                State = published ? "snapshot-published-explicitly" : "reviewed",
                Message = published
                    ? "Snapshot explicitly published as part of this share review."
                    : "Share review lists this linked original separately; its source access is not widened by the host share.",
                At = DateTimeOffset.UtcNow
            };
            references.Add(state);
        }

        var review = new StoredReview
        {
            ShareId = request.ShareId,
            PrincipalId = ctx.Principal.PrincipalId,
            Host = request.Host.WithoutRevision(),
            HostAudience = request.HostAudience.ToList(),
            References = references,
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Reviews.ContainsKey(review.ShareId))
                {
                    throw V10Guard.Conflict("sharing.exists", "F-INFO",
                        "A share review with this identity already exists.", ctx.TraceId);
                }

                state.Reviews[review.ShareId] = review;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("sharing.review_created", ctx, review, "reviewed", ct).ConfigureAwait(false);
        return ToReview(review);
    }

    public async Task<ShareReview> InspectReviewAsync(string shareId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(shareId, nameof(shareId));
        return ToReview(await ReadOwnedAsync(shareId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<ShareReferenceReview> SelectActionAsync(string shareId, string referenceId, string action,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(shareId, nameof(shareId));
        V10Guard.Required(referenceId, nameof(referenceId));
        V10Guard.Required(action, nameof(action));
        if (!Actions.Contains(action, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("sharing.action_invalid", "F-INFO",
                "A share review action must be share-original, include-snapshot or keep-restricted-link.");
        }

        var updated = await MutateOwnedAsync(shareId, ctx, review =>
        {
            var reference = review.References.FirstOrDefault(item => item.ReferenceId == referenceId);
            if (reference is null)
            {
                throw V10Guard.NotFound("sharing.reference_not_found", "F-INFO",
                    "The linked original reference does not exist in this share review.");
            }

            if (action == "include-snapshot")
            {
                if (!reference.ExportAllowed)
                {
                    throw V10Guard.Validation("sharing.snapshot_export_restricted", "F-INFO",
                        "Snapshot inclusion is explicit publication of captured content and follows its source's export restrictions.");
                }

                if (string.IsNullOrWhiteSpace(reference.SnapshotContent))
                {
                    throw V10Guard.Validation("sharing.snapshot_content_required", "F-INFO",
                        "Explicit snapshot inclusion requires captured content to publish.");
                }

                reference.SnapshotRequested = true;
                reference.SnapshotPublished = true;
                reference.State = "snapshot-published-explicitly";
                reference.Message = "Snapshot explicitly published for this share review under the source's export terms.";
            }
            else if (action == "share-original")
            {
                reference.State = "owner-access-flow-required";
                reference.Message = $"Share the original through {reference.Original.ResourceId}'s owner access flow; the host share does not widen source access.";
            }
            else
            {
                reference.KeepRestrictedLink = true;
                reference.State = "restricted-link-kept";
                reference.Message = "Restricted link kept; the host audience may not view the original and source access is not widened.";
            }

            reference.At = DateTimeOffset.UtcNow;
            review.At = DateTimeOffset.UtcNow;
            return review;
        }, ct).ConfigureAwait(false);
        var selected = updated.References.Single(item => item.ReferenceId == referenceId);
        await AuditAsync("sharing.action_selected", ctx, updated, referenceId + ":" + action, ct).ConfigureAwait(false);
        return ToReference(selected);
    }

    public async Task<ShareExportPreview> PreviewExportAsync(string shareId, string format, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(shareId, nameof(shareId));
        V10Guard.Required(format, nameof(format));
        var review = await ReadOwnedAsync(shareId, ctx, ct).ConfigureAwait(false);
        var entries = new List<ShareExportReference>();
        var included = new List<string>();
        var omitted = new List<string>();
        var placeholders = new List<string>();
        foreach (var reference in review.References)
        {
            if (reference.SnapshotPublished)
            {
                entries.Add(new ShareExportReference(reference.ReferenceId, "included", null,
                    reference.SnapshotContent, "Explicit published snapshot is included in the export."));
                included.Add(reference.ReferenceId);
            }
            else if (!reference.MayPreventViewing)
            {
                entries.Add(new ShareExportReference(reference.ReferenceId, "included", null, null,
                    "Linked original is viewable by the host audience and is included."));
                included.Add(reference.ReferenceId);
            }
            else if (reference.PlaceholderPermitted)
            {
                entries.Add(new ShareExportReference(reference.ReferenceId, "placeholder-replaced",
                    reference.PlaceholderText, null,
                    "Restricted reference is replaced with the permitted placeholder in export preview."));
                placeholders.Add(reference.ReferenceId);
            }
            else
            {
                entries.Add(new ShareExportReference(reference.ReferenceId, "omitted", null, null,
                    "Restricted reference has no permitted placeholder and is omitted from the export."));
                omitted.Add(reference.ReferenceId);
            }
        }

        var preview = new ShareExportPreview(shareId, format, entries, included, omitted, placeholders,
            SourceAccessWidened: false, DateTimeOffset.UtcNow);
        await AuditAsync("sharing.export_previewed", ctx, review, format, ct).ConfigureAwait(false);
        return preview;
    }

    private async Task<bool> MayPreventViewingAsync(ResourceRef original, IReadOnlyList<SharingAudienceMember> audience,
        RequestContext ctx, CancellationToken ct)
    {
        foreach (var member in audience)
        {
            var principal = new PrincipalRef(member.PrincipalId, member.Kind);
            var memberContext = RequestContext.For(principal,
                new Scope(ctx.Scope.TenantId, ctx.Scope.WorkspaceId, member.PrincipalId), ctx.SessionId);
            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(principal, ctx.SessionId, "resource.read", V10Contract.Version,
                    original.WithoutRevision(), memberContext.Scope, ["read"], EffectClass.LocalRead),
                memberContext,
                ct).ConfigureAwait(false);
            if (decision.Kind != PolicyDecisionKind.Allow)
            {
                return true;
            }
        }

        return false;
    }

    private static ShareReview ToReview(StoredReview review)
    {
        var references = review.References.Select(ToReference).ToArray();
        return new ShareReview(
            review.ShareId,
            review.PrincipalId,
            review.Host,
            review.HostAudience.ToArray(),
            references,
            references.Where(item => item.MayPreventViewing)
                .Select(item => item.ReferenceId).ToArray(),
            HostShareWidenedSourceAccess: false,
            review.At);
    }

    private static ShareReferenceReview ToReference(StoredReference reference)
    {
        var actions = new List<string> { "share-original" };
        if (reference.ExportAllowed && !reference.SnapshotPublished)
        {
            actions.Add("include-snapshot");
        }

        if (reference.MayPreventViewing)
        {
            actions.Add("keep-restricted-link");
        }

        return new ShareReferenceReview(
            reference.ReferenceId,
            reference.Original,
            reference.OriginalName,
            reference.MayPreventViewing,
            reference.SnapshotRequested,
            reference.SnapshotPublished,
            reference.SnapshotContent,
            reference.ExportAllowed,
            reference.KeepRestrictedLink,
            reference.PlaceholderPermitted,
            reference.PlaceholderText,
            actions,
            $"Share original through {reference.Original.Owner}'s access flow for {reference.OriginalName}",
            reference.State,
            reference.Message,
            reference.At);
    }

    private async Task<StoredReview> ReadOwnedAsync(string shareId, RequestContext ctx, CancellationToken ct)
    {
        var review = await _state.ReadAsync(persisted =>
            persisted.Reviews.TryGetValue(shareId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (review is null)
        {
            throw V10Guard.NotFound("sharing.not_found", "F-INFO", "The share review does not exist.");
        }

        if (!string.Equals(review.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("sharing.permission_denied", "F-INFO",
                "The share review belongs to another principal.", ctx.TraceId);
        }

        return review;
    }

    private async Task<StoredReview> MutateOwnedAsync(string shareId, RequestContext ctx,
        Func<StoredReview, StoredReview> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Reviews.TryGetValue(shareId, out var current))
                {
                    throw V10Guard.NotFound("sharing.not_found", "F-INFO", "The share review does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("sharing.permission_denied", "F-INFO",
                        "The share review belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Reviews[shareId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredReview review, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(review.ShareId, review.PrincipalId, "sharing.review"), review.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SharingReferencesStore
    {
        public Dictionary<string, StoredReview> Reviews { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredReview
    {
        public string ShareId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public ResourceRef Host { get; set; } = new("", "", "");
        public List<SharingAudienceMember> HostAudience { get; set; } = [];
        public List<StoredReference> References { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredReference
    {
        public string ReferenceId { get; set; } = string.Empty;
        public ResourceRef Original { get; set; } = new("", "", "");
        public string OriginalName { get; set; } = string.Empty;
        public bool MayPreventViewing { get; set; }
        public bool SnapshotRequested { get; set; }
        public bool SnapshotPublished { get; set; }
        public string? SnapshotContent { get; set; }
        public bool ExportAllowed { get; set; } = true;
        public bool KeepRestrictedLink { get; set; }
        public bool PlaceholderPermitted { get; set; } = true;
        public string PlaceholderText { get; set; } = DefaultPlaceholder;
        public string State { get; set; } = "reviewed";
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
