using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Explicit open contract over canonical resources: opening the original, following a
/// placement reference or making an independent copy, with the requested revision policy and
/// view/edit mode. Missing owners preserve the original target and offer install/connect/repair;
/// denied targets stay neutral and never disclose metadata.</summary>
public sealed class ResourceOpenService : IResourceOpenService
{
    private const string PolicyLatest = "latest";
    private const string PolicyPinned = "pinned";
    private const string ModeView = "view";
    private const string ModeEdit = "edit";
    private const string IntentOriginal = "open-original";
    private const string IntentFollowReference = "follow-reference";
    private const string IntentIndependentCopy = "independent-copy";

    private static readonly string[] Policies = [PolicyLatest, PolicyPinned];
    private static readonly string[] Modes = [ModeView, ModeEdit];
    private static readonly string[] Intents = [IntentOriginal, IntentFollowReference, IntentIndependentCopy];

    private readonly IResourceRegistry _registry;
    private readonly IReferenceService _references;
    private readonly IFileService _files;
    private readonly IPlatformHost _platformHost;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;

    public ResourceOpenService(
        IResourceRegistry registry,
        IReferenceService references,
        IFileService files,
        IPlatformHost platformHost,
        IPermissionAuthority permissions,
        IAuditService audit)
    {
        _registry = registry;
        _references = references;
        _files = files;
        _platformHost = platformHost;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<OpenResourceResult> OpenAsync(OpenResourceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Owner, nameof(request.Owner));
        ValidateChoice(request.RevisionPolicy, Policies, "revision policy", "open.revision_policy_invalid");
        ValidateChoice(request.ViewMode, Modes, "view mode", "open.view_mode_invalid");
        ValidateChoice(request.Intent, Intents, "identity intent", "open.intent_invalid");
        var supplied = request.Resource ?? (string.IsNullOrWhiteSpace(request.ProviderReference)
            ? null
            : ParseProviderReference(request.ProviderReference!));
        if (request.Intent == IntentFollowReference)
        {
            if (string.IsNullOrWhiteSpace(request.ReferenceId))
            {
                throw V10Guard.Validation("open.reference_required", "F-INFO", "Following a reference requires the reference identity.");
            }

            if (supplied is not null && !string.Equals(supplied.Owner, request.Owner, StringComparison.Ordinal))
            {
                throw V10Guard.Validation("open.owner_mismatch", "F-INFO", "The open request owner does not match the target owner.");
            }

            return await FollowReferenceAsync(request, supplied?.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        }

        if (supplied is null)
        {
            throw V10Guard.Validation("open.target_required", "F-INFO", "An open request must identify exactly one canonical resource or provider-qualified reference.");
        }

        var target = supplied.WithoutRevision();
        if (!string.Equals(target.Owner, request.Owner, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("open.owner_mismatch", "F-INFO", "The open request owner does not match the target owner.");
        }

        if (request.Intent == IntentIndependentCopy && request.CopyDestination is null)
        {
            throw V10Guard.Validation("open.copy_destination_required", "F-INFO", "An independent copy requires an explicit destination.");
        }

        // The owning application is resolved before any resource lookup so a missing owner can
        // preserve the original target and offer installation, connection or repair.
        var ownerApp = await _platformHost.FindApplicationAsync(request.Owner, ctx, ct).ConfigureAwait(false);
        if (ownerApp is null || !ownerApp.ResourceTypes.Contains(target.Type, StringComparer.Ordinal))
        {
            return await MissingOwnerAsync(request, target, request.Owner, retainsSourceLink: false, ctx, ct).ConfigureAwait(false);
        }

        var resolved = await _registry.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            return await UnavailableAsync(request, target, resolved.Availability, resolved.Message,
                resolved.CurrentRevision, ctx, ct).ConfigureAwait(false);
        }

        var current = resolved.Resource;
        var policy = request.RevisionPolicy;
        if (policy == PolicyPinned)
        {
            var pinned = request.Revision ?? request.Resource?.Revision;
            if (string.IsNullOrWhiteSpace(pinned))
            {
                throw V10Guard.Validation("open.pinned_revision_required", "F-INFO", "A pinned open request requires the pinned revision.");
            }

            if (!string.Equals(pinned, current.Ref.Revision, StringComparison.Ordinal))
            {
                return await StaleAsync(request, target, current, pinned, ctx, ct).ConfigureAwait(false);
            }
        }

        if (request.ViewMode == ModeEdit)
        {
            var allowed = await IsAllowedAsync(current.Ref, "resource.write", "write", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAsync("resource.open_denied", ctx, target, "denied", ct).ConfigureAwait(false);
                return Denied(request, target);
            }
        }

        if (request.Intent == IntentIndependentCopy)
        {
            var copy = await _files.CopyAsync(current.Ref, request.CopyDestination!, fork: true, ctx, ct).ConfigureAwait(false);
            await AuditAsync("resource.open_independent_copy", ctx, copy.Target, "copied", ct).ConfigureAwait(false);
            return new OpenResourceResult(
                "copied",
                request.Intent,
                request.ViewMode,
                policy,
                copy.Target,
                current.Ref.WithoutRevision(),
                copy.Target.Revision,
                Owner: request.Owner,
                ReferenceId: request.ReferenceId,
                ProviderReference: request.ProviderReference,
                RetainsSourceLink: false,
                Copy: copy,
                Message: "An independent copy was created with its own identity and provenance.");
        }

        await AuditAsync("resource.opened", ctx, current.Ref, "allowed", ct).ConfigureAwait(false);
        return new OpenResourceResult(
            "opened",
            request.Intent,
            request.ViewMode,
            policy,
            current.Ref,
            target,
            current.Ref.Revision,
            Owner: request.Owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            RetainsSourceLink: false);
    }

    private async Task<OpenResourceResult> FollowReferenceAsync(OpenResourceRequest request, ResourceRef? requestTarget, RequestContext ctx, CancellationToken ct)
    {
        ReferenceResolution resolution;
        try
        {
            resolution = await _references.ResolveAsync(request.ReferenceId!, ctx, ct).ConfigureAwait(false);
        }
        catch (V10Exception error) when (error.Error.Code == "info.reference_not_found")
        {
            return new OpenResourceResult(
                "missing-resource",
                request.Intent,
                request.ViewMode,
                request.RevisionPolicy,
                Target: null,
                OriginalTarget: requestTarget,
                Revision: null,
                Owner: request.Owner,
                ReferenceId: request.ReferenceId,
                ProviderReference: request.ProviderReference,
                RetainsSourceLink: true,
                Message: "The requested placement is not available.",
                Offers: [new("repair", "repair-owner", "Repair or reconnect the owning application to restore this placement.")]);
        }

        var referenceTarget = resolution.Reference.Target.WithoutRevision();
        if (!string.Equals(referenceTarget.Owner, request.Owner, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("open.owner_mismatch", "F-INFO", "The open request owner does not match the target owner.");
        }

        if (requestTarget is not null && requestTarget.IdentityKey != referenceTarget.IdentityKey)
        {
            throw V10Guard.Validation("open.reference_target_mismatch", "F-INFO", "The open request target does not match the referenced target.");
        }

        if (resolution.TargetAvailability == ResourceAvailability.Denied)
        {
            await AuditAsync("resource.open_denied", ctx, referenceTarget, "denied", ct).ConfigureAwait(false);
            return Denied(request, referenceTarget, retainsSourceLink: true);
        }

        var targetOwnerApp = await _platformHost.FindApplicationAsync(referenceTarget.Owner, ctx, ct).ConfigureAwait(false);
        if (targetOwnerApp is null || !targetOwnerApp.ResourceTypes.Contains(referenceTarget.Type, StringComparer.Ordinal))
        {
            return await MissingOwnerAsync(request, referenceTarget, referenceTarget.Owner, retainsSourceLink: true, ctx, ct).ConfigureAwait(false);
        }

        if (resolution.TargetAvailability != ResourceAvailability.Available || resolution.CurrentTargetRevision is null)
        {
            await AuditAsync("resource.open_missing", ctx, referenceTarget, "missing", ct).ConfigureAwait(false);
            return new OpenResourceResult(
                "missing-resource",
                request.Intent,
                request.ViewMode,
                request.RevisionPolicy,
                Target: null,
                OriginalTarget: referenceTarget,
                Revision: null,
                Owner: referenceTarget.Owner,
                ReferenceId: request.ReferenceId,
                ProviderReference: request.ProviderReference,
                RetainsSourceLink: true,
                Message: "The target is not available.",
                Offers:
                [
                    new("connect", "connect-provider", "Connect the provider account that owns this target."),
                    new("repair", "repair-owner", "Repair or reconnect the owning application to restore this target.")
                ]);
        }

        var currentRevision = resolution.CurrentTargetRevision;
        var linked = referenceTarget.WithRevision(currentRevision);
        if (request.RevisionPolicy == PolicyPinned)
        {
            var pinned = request.Revision ?? resolution.Reference.PinnedTargetRevision;
            if (string.IsNullOrWhiteSpace(pinned))
            {
                throw V10Guard.Validation("open.pinned_revision_required", "F-INFO", "A pinned open request requires the pinned revision.");
            }

            if (!string.Equals(pinned, currentRevision, StringComparison.Ordinal))
            {
                await AuditAsync("resource.open_stale", ctx, referenceTarget, "stale", ct).ConfigureAwait(false);
                return new OpenResourceResult(
                    "stale",
                    request.Intent,
                    request.ViewMode,
                    PolicyPinned,
                    linked,
                    referenceTarget,
                    currentRevision,
                    Owner: request.Owner,
                    ReferenceId: request.ReferenceId,
                    ProviderReference: request.ProviderReference,
                    RetainsSourceLink: true,
                    Message: "The pinned revision is no longer current; refresh the reference or open the current revision.",
                    Offers:
                    [
                        new("refresh", "open-current", "Open the current revision of the target."),
                        new("refresh", "update-pin", "Update the reference to follow the current revision.")
                    ]);
            }
        }

        if (request.ViewMode == ModeEdit)
        {
            var allowed = await IsAllowedAsync(linked, "resource.write", "write", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                await AuditAsync("resource.open_denied", ctx, linked, "denied", ct).ConfigureAwait(false);
                return Denied(request, referenceTarget, retainsSourceLink: true);
            }
        }

        await AuditAsync("resource.opened_following_reference", ctx, linked, "allowed", ct).ConfigureAwait(false);
        return new OpenResourceResult(
            "opened",
            request.Intent,
            request.ViewMode,
            request.RevisionPolicy == PolicyPinned ? PolicyPinned : "follow",
            linked,
            referenceTarget,
            currentRevision,
            Owner: request.Owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            RetainsSourceLink: true);
    }

    private async Task<OpenResourceResult> MissingOwnerAsync(OpenResourceRequest request, ResourceRef target, string owner,
        bool retainsSourceLink, RequestContext ctx, CancellationToken ct)
    {
        await AuditAsync("resource.open_owner_missing", ctx, target, "missing_owner", ct).ConfigureAwait(false);
        return new OpenResourceResult(
            "missing-owner",
            request.Intent,
            request.ViewMode,
            request.RevisionPolicy,
            Target: null,
            OriginalTarget: target,
            Revision: null,
            Owner: owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            RetainsSourceLink: retainsSourceLink,
            Message: "The owning application for this target is not available.",
            Offers:
            [
                new("install", "install-owner", "Install the owning application for this target."),
                new("connect", "connect-provider", "Connect the provider account that owns this target."),
                new("repair", "repair-registration", "Repair the owning application registration.")
            ]);
    }

    private async Task<OpenResourceResult> StaleAsync(OpenResourceRequest request, ResourceRef target, ResourceRecord current, string pinned, RequestContext ctx, CancellationToken ct)
    {
        await AuditAsync("resource.open_stale", ctx, target, "stale", ct).ConfigureAwait(false);
        return new OpenResourceResult(
            "stale",
            request.Intent,
            request.ViewMode,
            PolicyPinned,
            current.Ref,
            target,
            current.Ref.Revision,
            Owner: request.Owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            Message: $"The pinned revision '{pinned}' is no longer current; open the current revision or pin it explicitly.",
            Offers:
            [
                new("refresh", "open-current", "Open the current revision of the target."),
                new("refresh", "pin-current", "Pin the request to the current revision.")
            ]);
    }

    private static OpenResourceResult Denied(OpenResourceRequest request, ResourceRef target, bool retainsSourceLink = false) =>
        new(
            "denied",
            request.Intent,
            request.ViewMode,
            request.RevisionPolicy,
            Target: null,
            OriginalTarget: target,
            Revision: null,
            Owner: request.Owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            RetainsSourceLink: retainsSourceLink,
            Message: "The target is not available.");

    private async Task<OpenResourceResult> UnavailableAsync(OpenResourceRequest request, ResourceRef target,
        ResourceAvailability availability, string? message, ResourceRevision? currentRevision, RequestContext ctx, CancellationToken ct)
    {
        if (availability == ResourceAvailability.Denied)
        {
            await AuditAsync("resource.open_denied", ctx, target, "denied", ct).ConfigureAwait(false);
            return Denied(request, target);
        }

        var outcome = availability switch
        {
            ResourceAvailability.Stale => "stale",
            ResourceAvailability.Unavailable => "unavailable",
            _ => "missing-resource"
        };
        var offers = new List<OpenOwnerOffer>
        {
            new("connect", "connect-provider", "Connect the provider account that owns this target."),
            new("repair", "repair-owner", "Repair or reconnect the owning application to restore this target.")
        };
        if (availability == ResourceAvailability.Stale && currentRevision is not null)
        {
            offers.Add(new("refresh", "open-current", "Open the current revision of the target."));
        }

        await AuditAsync("resource.open_unavailable", ctx, target, outcome, ct).ConfigureAwait(false);
        return new OpenResourceResult(
            outcome,
            request.Intent,
            request.ViewMode,
            request.RevisionPolicy,
            currentRevision is null ? null : target.WithRevision(currentRevision.Revision),
            target,
            currentRevision?.Revision,
            Owner: request.Owner,
            ReferenceId: request.ReferenceId,
            ProviderReference: request.ProviderReference,
            Message: string.IsNullOrWhiteSpace(message) ? "The target is not available." : message,
            Offers: offers);
    }

    private static ResourceRef ParseProviderReference(string reference)
    {
        var text = reference.Trim();
        if (text.StartsWith("provider://", StringComparison.Ordinal))
        {
            text = text["provider://".Length..];
        }

        var parts = text.Split('/', 3);
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("open.provider_reference_invalid", "F-INFO", "A provider-qualified reference must have owner/type/resource identity segments.");
        }

        return new ResourceRef(parts[2], parts[0], parts[1]);
    }

    private static void ValidateChoice(string value, IReadOnlyList<string> allowed, string label, string code)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            throw V10Guard.Validation(code, "F-INFO", $"The open {label} must be one of: {string.Join(", ", allowed)}.");
        }
    }

    private async Task<bool> IsAllowedAsync(ResourceRef target, string capability, string scope, EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, [scope], effect),
            ctx,
            ct).ConfigureAwait(false);
        return decision.Kind == PolicyDecisionKind.Allow;
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }
}
