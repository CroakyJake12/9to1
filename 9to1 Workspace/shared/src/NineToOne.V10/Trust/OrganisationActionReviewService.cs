using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Canonical ACT-01 review for real organisation actions. Drafting is
/// separate from edit/send authority; read-only agents can never acquire
/// execution authority; already authorised shared permission/Control policy is
/// retained without a redundant approval; authorised actions dispatch through
/// the canonical operation runtime to the owning service for a receipt.</summary>
public sealed class OrganisationActionReviewService : IOrganisationActionReviewService
{
    private static readonly string[] Kinds =
        ["file-move", "event-change", "message-submission", "automation-activation", "device-action"];
    private static readonly string[] KindLabels =
        ["File move", "Event change", "Message submission", "Automation activation", "Device action"];
    private static readonly string[] Authorities = ["read-only", "edit", "send"];

    private readonly JsonState<OrganisationActionStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OrganisationActionReviewService(string rootDirectory, IPermissionAuthority permissions,
        IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<OrganisationActionStore>(rootDirectory, "trust.organisation-actions");
        _permissions = permissions;
        _operations = operations;
        _audit = audit;
    }

    public async Task<OrganisationActionReviewView> DraftAsync(OrganisationActionDraftRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ActionId) ||
            string.IsNullOrWhiteSpace(request.Kind) || string.IsNullOrWhiteSpace(request.OwningService) ||
            string.IsNullOrWhiteSpace(request.TaskId) || string.IsNullOrWhiteSpace(request.ConversationId) ||
            string.IsNullOrWhiteSpace(request.AgentAuthority) || string.IsNullOrWhiteSpace(request.Target) ||
            string.IsNullOrWhiteSpace(request.ProposedEffect) ||
            request.DraftContent is null || string.IsNullOrWhiteSpace(request.ExactParametersHash) ||
            string.IsNullOrWhiteSpace(request.ExpectedRevision))
        {
            throw V10Guard.Validation("organisation-action.draft_invalid", "F-TRUST",
                "An organisation action draft requires identity, kind, owning service, task, conversation, agent authority, target, proposed effect, draft content, exact parameters hash and expected revision.");
        }

        var kind = NormalizeKind(request.Kind);
        var authority = NormalizeAuthority(request.AgentAuthority);
        ValidateAuthorityForKind(kind, authority);
        var shared = ValidateSharedPolicy(request.SharedPolicy);
        var actionId = request.ActionId.Trim();
        StoredAction? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Actions.ContainsKey(actionId))
                {
                    throw V10Guard.Conflict("organisation-action.exists", "F-TRUST",
                        "An organisation action with this identity already exists.", ctx.TraceId);
                }

                var action = new StoredAction
                {
                    ActionId = actionId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Kind = kind,
                    OwningService = request.OwningService.Trim(),
                    TaskId = request.TaskId.Trim(),
                    ConversationId = request.ConversationId.Trim(),
                    AgentAuthority = authority,
                    Target = request.Target.Trim(),
                    ProposedEffect = request.ProposedEffect.Trim(),
                    DraftContent = request.DraftContent,
                    ExactParametersHash = request.ExactParametersHash.Trim(),
                    ExpectedRevision = request.ExpectedRevision.Trim(),
                    SharedPolicy = shared,
                    State = "drafted",
                    Message =
                        $"Drafted {LabelForKind(kind)} for owning service {request.OwningService.Trim()} on {request.Target.Trim()} by a {authority} agent; drafting grants no edit/send authority.",
                    At = DateTimeOffset.UtcNow
                };
                persisted.Actions[actionId] = action;
                return action;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("organisation_action.drafted", ctx, created!, created!.State, ct).ConfigureAwait(false);
        return ToView(created!);
    }

    public async Task<OrganisationActionReviewView> OpenAsync(string actionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(actionId, nameof(actionId));
        return ToView(await ReadOwnedAsync(actionId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<OrganisationActionReviewView> ReviewAsync(string actionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(actionId, nameof(actionId));
        var current = await ReadOwnedAsync(actionId.Trim(), ctx, ct).ConfigureAwait(false);
        if (current.State == "executed")
        {
            return ToView(current);
        }

        if (current.AgentAuthority == "read-only")
        {
            var draftOnly = await MutateOwnedAsync(current.ActionId, ctx, action =>
            {
                action.State = "draft-only";
                action.ExecutionAuthorised = false;
                action.EditOrSendAuthorityGranted = false;
                action.NewApprovalRequired = false;
                action.ApprovalRequested = false;
                action.ApprovalRef = null;
                action.ExistingPolicyRetained = false;
                action.RedundantApprovalAvoided = false;
                action.PolicyRef = null;
                action.PermissionPolicyRef = null;
                action.ControlPolicyRef = null;
                action.PermissionDecisionId = null;
                action.PermissionReason = "read-only-agent";
                action.Message =
                    $"Read-only agent can draft {LabelForKind(action.Kind)} action {action.ActionId} for {action.OwningService}, but cannot acquire edit/send authority; execution is refused and the draft remains unexecuted.";
                action.At = DateTimeOffset.UtcNow;
                return action;
            }, ct).ConfigureAwait(false);
            await AuditAsync("organisation_action.reviewed", ctx, draftOnly, draftOnly.State, ct).ConfigureAwait(false);
            return ToView(draftOnly);
        }

        if (ReusesSharedPolicy(current))
        {
            var shared = current.SharedPolicy!;
            var reused = await MutateOwnedAsync(current.ActionId, ctx, action =>
            {
                action.State = "authorised";
                action.ExecutionAuthorised = true;
                action.EditOrSendAuthorityGranted = true;
                action.NewApprovalRequired = false;
                action.ApprovalRequested = false;
                action.ApprovalRef = null;
                action.ExistingPolicyRetained = true;
                action.RedundantApprovalAvoided = true;
                action.PolicyRef = shared.PolicyRef.Trim();
                action.PermissionPolicyRef = shared.PermissionPolicyRef.Trim();
                action.ControlPolicyRef = shared.ControlPolicyRef.Trim();
                action.PermissionDecisionId = null;
                action.PermissionReason = "shared-policy-retained";
                action.ExecutionReceiptId = null;
                action.ExecutionResultReference = null;
                action.ExecutionFailureReason = null;
                action.Message =
                    $"Retained shared permission policy {shared.PermissionPolicyRef.Trim()} and Control policy {shared.ControlPolicyRef.Trim()} for already authorised instruction {action.ActionId} ({LabelForKind(action.Kind)}); no redundant approval was requested for {action.Target}.";
                action.At = DateTimeOffset.UtcNow;
                return action;
            }, ct).ConfigureAwait(false);
            await AuditAsync("organisation_action.reviewed", ctx, reused, reused.State, ct).ConfigureAwait(false);
            return ToView(reused);
        }

        var target = BuildTarget(current);
        var decision = await _permissions.EvaluateAsync(BuildAuthorizationRequest(current, target, ctx), ctx, ct)
            .ConfigureAwait(false);
        if (decision.Kind == PolicyDecisionKind.Deny)
        {
            var denied = await MutateOwnedAsync(current.ActionId, ctx, action =>
            {
                action.State = "denied";
                action.ExecutionAuthorised = false;
                action.EditOrSendAuthorityGranted = false;
                action.NewApprovalRequired = false;
                action.ApprovalRequested = false;
                action.ApprovalRef = null;
                action.ExistingPolicyRetained = false;
                action.RedundantApprovalAvoided = false;
                action.PolicyRef = null;
                action.PermissionPolicyRef = null;
                action.ControlPolicyRef = null;
                action.PermissionDecisionId = decision.DecisionId;
                action.PermissionReason = decision.ReasonCode;
                action.Message =
                    $"Guardian denied {LabelForKind(action.Kind)} action {action.ActionId} on {action.Target} ({decision.ReasonCode}); the draft remains separate and no edit/send authority was granted.";
                action.At = DateTimeOffset.UtcNow;
                return action;
            }, ct).ConfigureAwait(false);
            await AuditAsync("organisation_action.reviewed", ctx, denied, denied.State, ct).ConfigureAwait(false);
            return ToView(denied);
        }

        if (decision.Kind == PolicyDecisionKind.ReviewRequired)
        {
            string? existingApproval = current.ApprovalRef;
            var approval = current.ApprovalRef is null
                ? await _permissions.RequestApprovalAsync(new ApprovalInput(
                    ctx.Principal,
                    CapabilityIdFor(current.Kind),
                    V10Contract.Version,
                    [target],
                    [current.ExpectedRevision],
                    ctx.Scope,
                    $"{LabelForKind(current.Kind)}: {current.ProposedEffect}",
                    ApprovalRisk.Medium,
                    current.ExactParametersHash,
                    SingleUse: true), ctx, ct).ConfigureAwait(false)
                : null;
            var approvalRef = existingApproval ?? approval!.ApprovalId;
            var reviewed = await MutateOwnedAsync(current.ActionId, ctx, action =>
            {
                action.State = "review-required";
                action.ExecutionAuthorised = false;
                action.EditOrSendAuthorityGranted = false;
                action.NewApprovalRequired = true;
                action.ApprovalRequested = true;
                action.ApprovalRef = approvalRef;
                action.ExistingPolicyRetained = false;
                action.RedundantApprovalAvoided = false;
                action.PolicyRef = null;
                action.PermissionPolicyRef = null;
                action.ControlPolicyRef = null;
                action.PermissionDecisionId = decision.DecisionId;
                action.PermissionReason = decision.ReasonCode;
                action.Message = existingApproval is null
                    ? $"{LabelForKind(action.Kind)} action {action.ActionId} for {action.OwningService} on {action.Target} requires review; exact approval {approvalRef} was requested for proposed effect '{action.ProposedEffect}'."
                    : $"{LabelForKind(action.Kind)} action {action.ActionId} for {action.OwningService} on {action.Target} still requires the existing exact approval {approvalRef}; no new approval was requested.";
                action.At = DateTimeOffset.UtcNow;
                return action;
            }, ct).ConfigureAwait(false);
            await AuditAsync("organisation_action.reviewed", ctx, reviewed, reviewed.State, ct).ConfigureAwait(false);
            return ToView(reviewed);
        }

        var authorised = await MutateOwnedAsync(current.ActionId, ctx, action =>
        {
            action.State = "authorised";
            action.ExecutionAuthorised = true;
            action.EditOrSendAuthorityGranted = true;
            action.NewApprovalRequired = false;
            action.ApprovalRequested = action.ApprovalRef is not null;
            action.ExistingPolicyRetained = false;
            action.RedundantApprovalAvoided = false;
            action.PolicyRef = null;
            action.PermissionPolicyRef = null;
            action.ControlPolicyRef = null;
            action.PermissionDecisionId = decision.DecisionId;
            action.PermissionReason = decision.ReasonCode;
            action.ExecutionReceiptId = null;
            action.ExecutionResultReference = null;
            action.ExecutionFailureReason = null;
            action.Message =
                $"Guardian authorised {LabelForKind(action.Kind)} action {action.ActionId} on {action.Target} ({decision.ReasonCode}) for {action.OwningService}; the shared permission/Control policy remains in force before execution.";
            action.At = DateTimeOffset.UtcNow;
            return action;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_action.reviewed", ctx, authorised, authorised.State, ct).ConfigureAwait(false);
        return ToView(authorised);
    }

    public async Task<OperationDispatchResult> ExecuteAsync(string actionId, IOperationHandler handler,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(actionId, nameof(actionId));
        V10Guard.NotNull(handler, nameof(handler));
        var current = await ReadOwnedAsync(actionId.Trim(), ctx, ct).ConfigureAwait(false);
        if (current.State == "executed")
        {
            throw V10Guard.Conflict("organisation-action.already_executed", "F-TRUST",
                "The organisation action was already executed with a recorded receipt.", ctx.TraceId);
        }

        if (current.AgentAuthority == "read-only" || current.State == "draft-only")
        {
            throw V10Guard.Denied("organisation-action.read_only_authority", "F-TRUST",
                $"A read-only agent can draft {LabelForKind(current.Kind)} action {current.ActionId} but cannot acquire edit/send authority or execute it.", ctx.TraceId);
        }

        if (!current.ExecutionAuthorised)
        {
            throw V10Guard.Denied("organisation-action.authority_required", "F-TRUST",
                $"{LabelForKind(current.Kind)} action {current.ActionId} is not authorised to execute (state {current.State}); an exact approval or retained shared permission/Control policy is required.", ctx.TraceId);
        }

        var target = BuildTarget(current);
        var operation = new OperationEnvelope(
            $"organisation-action-{current.ActionId}-{Guid.NewGuid():N}",
            ctx.Principal,
            CapabilityIdFor(current.Kind),
            V10Contract.Version,
            target,
            current.ExpectedRevision,
            ctx.Scope,
            EffectClassFor(current.Kind),
            $"organisation-action:{current.ActionId}:{current.ExpectedRevision}",
            current.ApprovalRef,
            current.ExactParametersHash,
            current.Kind,
            RiskClassFor(current.Kind),
            ctx.SessionId);
        var dispatch = await _operations.ExecuteAsync(operation, current.DraftContent, handler, ctx, ct)
            .ConfigureAwait(false);
        if (dispatch.Receipt.IsSuccess)
        {
            var executed = await MutateOwnedAsync(current.ActionId, ctx, action =>
            {
                action.State = "executed";
                action.ExecutionAuthorised = true;
                action.EditOrSendAuthorityGranted = true;
                action.ExecutionReceiptId = dispatch.Receipt.ReceiptId;
                action.ExecutionResultReference = dispatch.ResultReference;
                action.ExecutionFailureReason = null;
                action.Message =
                    $"Executed {LabelForKind(action.Kind)} action {action.ActionId} for {action.OwningService} through the canonical operation runtime; receipt {dispatch.Receipt.ReceiptId} confirms the destination result {dispatch.ResultReference ?? "(no reference)"}.";
                action.At = DateTimeOffset.UtcNow;
                return action;
            }, ct).ConfigureAwait(false);
            await AuditAsync("organisation_action.executed", ctx, executed, dispatch.Receipt.ReceiptId, ct).ConfigureAwait(false);
            return dispatch;
        }

        var failureReason = dispatch.Receipt.Error?.Message ?? "The owning service did not confirm the action.";
        var failed = await MutateOwnedAsync(current.ActionId, ctx, action =>
        {
            action.State = "execution-failed";
            action.ExecutionAuthorised = false;
            action.EditOrSendAuthorityGranted = false;
            action.ExecutionReceiptId = dispatch.Receipt.ReceiptId;
            action.ExecutionResultReference = dispatch.ResultReference;
            action.ExecutionFailureReason = failureReason;
            action.Message =
                $"{LabelForKind(action.Kind)} action {action.ActionId} for {action.OwningService} was not confirmed by the destination: {failureReason}; receipt {dispatch.Receipt.ReceiptId} records the failure state.";
            action.At = DateTimeOffset.UtcNow;
            return action;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_action.execution_unconfirmed", ctx, failed, dispatch.Receipt.ReceiptId, ct).ConfigureAwait(false);
        return dispatch;
    }

    public async Task<IReadOnlyList<OrganisationActionReviewView>> ListRecentActionsAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var actions = await _state.ReadAsync(persisted => persisted.Actions.Values
            .Where(action => string.Equals(action.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderByDescending(action => action.At)
            .Take(32)
            .Select(ToView)
            .ToArray(), ct).ConfigureAwait(false);
        return actions;
    }

    private async Task<StoredAction> ReadOwnedAsync(string actionId, RequestContext ctx, CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Actions.TryGetValue(actionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("organisation-action.not_found", "F-TRUST",
                "The organisation action does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredAction> MutateOwnedAsync(string actionId, RequestContext ctx,
        Func<StoredAction, StoredAction> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Actions.TryGetValue(actionId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-action.not_found", "F-TRUST",
                        "The organisation action does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Actions[actionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static AuthorizationRequest BuildAuthorizationRequest(StoredAction action, ResourceRef target,
        RequestContext ctx) =>
        new(
            ctx.Principal,
            ctx.SessionId,
            CapabilityIdFor(action.Kind),
            V10Contract.Version,
            target,
            ctx.Scope,
            [RequiredScopeFor(action.Kind)],
            EffectClassFor(action.Kind),
            action.ExactParametersHash,
            action.ApprovalRef,
            action.Kind,
            RiskClassFor(action.Kind),
            action.ExpectedRevision);

    private static bool ReusesSharedPolicy(StoredAction action) =>
        action.SharedPolicy is { Authorised: true, ControlActive: true } shared &&
        string.Equals(shared.ActionKind.Trim(), action.Kind, StringComparison.Ordinal) &&
        string.Equals(shared.Target.Trim(), action.Target, StringComparison.Ordinal) &&
        string.Equals(shared.ProposedEffect.Trim(), action.ProposedEffect, StringComparison.Ordinal) &&
        string.Equals(shared.ExpectedRevision.Trim(), action.ExpectedRevision, StringComparison.Ordinal) &&
        string.Equals(shared.ParametersHash.Trim(), action.ExactParametersHash, StringComparison.Ordinal);

    private static StoredSharedPolicy? ValidateSharedPolicy(OrganisationSharedActionPolicy? shared)
    {
        if (shared is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(shared.PolicyRef) ||
            string.IsNullOrWhiteSpace(shared.PermissionPolicyRef) ||
            string.IsNullOrWhiteSpace(shared.ControlPolicyRef) ||
            string.IsNullOrWhiteSpace(shared.ActionKind) || string.IsNullOrWhiteSpace(shared.Target) ||
            string.IsNullOrWhiteSpace(shared.ProposedEffect) ||
            string.IsNullOrWhiteSpace(shared.ExpectedRevision) ||
            string.IsNullOrWhiteSpace(shared.ParametersHash))
        {
            throw V10Guard.Validation("organisation-action.shared_policy_invalid", "F-TRUST",
                "A shared action policy requires its policy, permission and Control references plus exact action, target, effect, revision and parameters hash.");
        }

        var kind = NormalizeKind(shared.ActionKind);
        return new StoredSharedPolicy
        {
            PolicyRef = shared.PolicyRef.Trim(),
            PermissionPolicyRef = shared.PermissionPolicyRef.Trim(),
            ControlPolicyRef = shared.ControlPolicyRef.Trim(),
            ActionKind = kind,
            Target = shared.Target.Trim(),
            ProposedEffect = shared.ProposedEffect.Trim(),
            ExpectedRevision = shared.ExpectedRevision.Trim(),
            ParametersHash = shared.ParametersHash.Trim(),
            Authorised = shared.Authorised,
            ControlActive = shared.ControlActive
        };
    }

    private static void ValidateAuthorityForKind(string kind, string authority)
    {
        if (authority == "read-only")
        {
            return;
        }

        var expected = kind == "message-submission" ? "send" : "edit";
        if (!string.Equals(authority, expected, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("organisation-action.authority_invalid", "F-TRUST",
                $"Action kind {kind} requires agent authority {expected} or read-only; {authority} cannot acquire that authority.");
        }
    }

    private static string NormalizeKind(string? kind)
    {
        var index = Array.FindIndex(Kinds, value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw V10Guard.Validation("organisation-action.kind_invalid", "F-TRUST",
                "Organisation action kind must be file-move, event-change, message-submission, automation-activation or device-action.");
        }

        return Kinds[index];
    }

    private static string NormalizeAuthority(string? authority)
    {
        var match = Authorities.FirstOrDefault(value =>
            string.Equals(value, authority?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("organisation-action.authority_invalid", "F-TRUST",
            "Organisation agent authority must be read-only, edit or send.");
    }

    private static string LabelForKind(string kind)
    {
        var index = Array.IndexOf(Kinds, kind);
        return index >= 0 ? KindLabels[index] : kind;
    }

    private static string CapabilityIdFor(string kind) => kind switch
    {
        "file-move" => "organisation.file.move",
        "event-change" => "organisation.event.change",
        "message-submission" => "organisation.message.submit",
        "automation-activation" => "organisation.automation.activate",
        "device-action" => "organisation.device.action",
        _ => $"organisation.{kind}"
    };

    private static string RequiredScopeFor(string kind) => kind == "message-submission" ? "send" : "edit";

    private static EffectClass EffectClassFor(string kind) => kind switch
    {
        "file-move" => EffectClass.LocalWrite,
        "message-submission" => EffectClass.ExternalIrreversible,
        _ => EffectClass.ExternalReversible
    };

    private static RiskClass RiskClassFor(string kind) => RiskClass.Medium;

    private static ResourceRef BuildTarget(StoredAction action) =>
        new(action.Target, "F-TRUST", action.Kind);

    private static OrganisationActionReviewView ToView(StoredAction action) =>
        new(
            action.ActionId,
            action.PrincipalId,
            action.Kind,
            LabelForKind(action.Kind),
            action.OwningService,
            action.TaskId,
            action.ConversationId,
            action.AgentAuthority,
            action.Target,
            action.ProposedEffect,
            action.DraftContent,
            action.ExactParametersHash,
            action.ExpectedRevision,
            action.State,
            IsDraft: true,
            action.ExecutionAuthorised,
            action.EditOrSendAuthorityGranted,
            action.NewApprovalRequired,
            action.ApprovalRequested,
            action.ApprovalRef,
            action.ExistingPolicyRetained,
            action.RedundantApprovalAvoided,
            action.PolicyRef,
            action.PermissionPolicyRef,
            action.ControlPolicyRef,
            action.PermissionDecisionId,
            action.PermissionReason,
            action.ExecutionReceiptId,
            action.ExecutionResultReference,
            action.ExecutionFailureReason,
            action.Message,
            action.At);

    private async Task AuditAsync(string auditAction, RequestContext ctx, StoredAction action,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                auditAction, new ResourceRef(action.ActionId, action.PrincipalId, "organisation.action"),
                action.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class OrganisationActionStore
    {
        public Dictionary<string, StoredAction> Actions { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredAction
    {
        public string ActionId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string OwningService { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string AgentAuthority { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string ProposedEffect { get; set; } = string.Empty;
        public string DraftContent { get; set; } = string.Empty;
        public string ExactParametersHash { get; set; } = string.Empty;
        public string ExpectedRevision { get; set; } = string.Empty;
        public StoredSharedPolicy? SharedPolicy { get; set; }
        public string State { get; set; } = "drafted";
        public bool ExecutionAuthorised { get; set; }
        public bool EditOrSendAuthorityGranted { get; set; }
        public bool NewApprovalRequired { get; set; }
        public bool ApprovalRequested { get; set; }
        public string? ApprovalRef { get; set; }
        public bool ExistingPolicyRetained { get; set; }
        public bool RedundantApprovalAvoided { get; set; }
        public string? PolicyRef { get; set; }
        public string? PermissionPolicyRef { get; set; }
        public string? ControlPolicyRef { get; set; }
        public string? PermissionDecisionId { get; set; }
        public string? PermissionReason { get; set; }
        public string? ExecutionReceiptId { get; set; }
        public string? ExecutionResultReference { get; set; }
        public string? ExecutionFailureReason { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredSharedPolicy
    {
        public string PolicyRef { get; set; } = string.Empty;
        public string PermissionPolicyRef { get; set; } = string.Empty;
        public string ControlPolicyRef { get; set; } = string.Empty;
        public string ActionKind { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string ProposedEffect { get; set; } = string.Empty;
        public string ExpectedRevision { get; set; } = string.Empty;
        public string ParametersHash { get; set; } = string.Empty;
        public bool Authorised { get; set; }
        public bool ControlActive { get; set; }
    }
}
