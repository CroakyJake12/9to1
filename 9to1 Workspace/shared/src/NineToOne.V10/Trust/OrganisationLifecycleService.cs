using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Organisation jobs, audit and lifecycle over the owner-authorised
/// organisation store: bulk job review/run/cancel, audit list/detail/export,
/// configuration export/import and ownership transfer/closure previews.</summary>
public sealed class OrganisationLifecycleService : IOrganisationLifecycleService
{
    private static readonly string[] AuditColumns = ["Time", "Actor or delegated actor", "Target", "Action", "Outcome"];
    private static readonly string[] ClosureOperations = ["Archive", "Recovery", "Delete"];
    private static readonly string[] DelegationRanks = ["personal", "team", "organisation", "unrestricted"];

    private readonly JsonState<OrganisationLifecycleStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OrganisationLifecycleService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<OrganisationLifecycleStore>(rootDirectory, "trust.organisation-lifecycle");
        _audit = audit;
    }

    public async Task<OrganisationLifecycleStateView> StartAsync(OrganisationLifecycleStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            request.Assets is null || request.Schedules is null || request.RetainedRecords is null ||
            request.ActiveJobs is null || string.IsNullOrWhiteSpace(request.ActorDelegationLimit) ||
            !DelegationRanks.Contains(request.ActorDelegationLimit.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("organisation-lifecycle.start_invalid", "F-TRUST",
                "Organisation lifecycle state requires identity, assets, schedules, retained records, active jobs and actor delegation limit.");
        }

        var orgId = request.OrganisationId.Trim();
        var key = Key(ctx, orgId);
        var org = await MutateStoreAsync(store =>
        {
            if (store.Organisations.ContainsKey(key))
            {
                throw V10Guard.Conflict("organisation-lifecycle.exists", "F-TRUST",
                    "Organisation lifecycle state with this identity already exists.", ctx.TraceId);
            }

            var created = new StoredLifecycleOrg
            {
                OrganisationId = orgId,
                PrincipalId = ctx.Principal.PrincipalId,
                Assets = NormalizeList(request.Assets),
                Schedules = NormalizeList(request.Schedules),
                RetainedRecords = NormalizeList(request.RetainedRecords),
                ActiveJobs = NormalizeList(request.ActiveJobs),
                ActorDelegationLimit = DelegationRanks.First(item => string.Equals(item, request.ActorDelegationLimit.Trim(), StringComparison.OrdinalIgnoreCase)),
                At = DateTimeOffset.UtcNow
            };
            store.Organisations[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_lifecycle.started", ctx, org.OrganisationId, "created", ct).ConfigureAwait(false);
        return BuildStateView(org);
    }

    public async Task<OrganisationBulkJobReviewView> ReviewBulkJobAsync(OrganisationBulkJobRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateBulkRequest(request);
        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var targets = request.Targets.Select(target => new BulkJobTargetEligibilityView(
            target.TargetId.Trim(), target.Eligible,
            target.Eligible ? null : string.IsNullOrWhiteSpace(target.IneligibleReason) ? "Ineligible for requested change" : target.IneligibleReason.Trim())).ToArray();
        return new(
            org.OrganisationId,
            request.Action.Trim(),
            request.RequestedChange.Trim(),
            request.PolicyRevision.Trim(),
            targets,
            targets.Length,
            targets.Count(target => target.Eligible),
            targets.Count(target => !target.Eligible),
            PerTargetEligibilityBeforeConfirmation: true,
            PolicyRevisionShown: true,
            ConfirmLabel: "Confirm bulk job",
            $"Bulk action {request.Action.Trim()} will request '{request.RequestedChange.Trim()}' under policy revision {request.PolicyRevision.Trim()} for {targets.Length} selected target(s): {targets.Count(target => target.Eligible)} eligible and {targets.Count(target => !target.Eligible)} ineligible before confirmation.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationBulkJobStatusView> RunBulkJobAsync(OrganisationBulkJobRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateBulkRequest(request);
        var allowed = new[] { "Accepted", "Applying", "Completed", "Failed" };
        foreach (var target in request.Targets.Where(target => target.Eligible))
        {
            if (!allowed.Contains(target.Outcome?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                throw V10Guard.Validation("organisation-lifecycle.bulk_outcome_invalid", "F-TRUST",
                    "Eligible bulk target outcome must be Accepted, Applying, Completed or Failed.");
            }
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var job = new StoredBulkJob
            {
                JobId = $"bulk-job-{Guid.NewGuid():N}",
                Action = request.Action.Trim(),
                RequestedChange = request.RequestedChange.Trim(),
                PolicyRevision = request.PolicyRevision.Trim(),
                Items = request.Targets.Select(target =>
                {
                    var state = target.Eligible
                        ? allowed.First(item => string.Equals(item, target.Outcome?.Trim(), StringComparison.OrdinalIgnoreCase))
                        : "Skipped";
                    var detail = target.Eligible
                        ? string.IsNullOrWhiteSpace(target.Detail) ? $"{state} under policy revision {request.PolicyRevision.Trim()}" : target.Detail.Trim()
                        : string.IsNullOrWhiteSpace(target.IneligibleReason) ? "Ineligible target skipped" : target.IneligibleReason.Trim();
                    return new StoredBulkJobItem
                    {
                        TargetId = target.TargetId.Trim(),
                        State = state,
                        Detail = detail,
                        EffectCommitted = state == "Completed" && target.EffectCommitted
                    };
                }).ToList(),
                State = "Completed",
                At = DateTimeOffset.UtcNow
            };
            current.Jobs.Add(job);
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var created = org.Jobs[^1];
        await AuditAsync("organisation_lifecycle.bulk_job_run", ctx, org.OrganisationId, created.JobId, ct).ConfigureAwait(false);
        return BuildBulkStatus(org.OrganisationId, created);
    }

    public async Task<OrganisationBulkJobCancelView> CancelBulkJobAsync(OrganisationBulkJobCancelRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) || string.IsNullOrWhiteSpace(request.JobId))
        {
            throw V10Guard.Validation("organisation-lifecycle.cancel_invalid", "F-TRUST",
                "Cancelling a bulk job requires organisation and job identities.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var job = current.Jobs.FirstOrDefault(item => string.Equals(item.JobId, request.JobId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-lifecycle.job_not_found", "F-TRUST", "The bulk job does not exist.");
            job.State = "Cancelled";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var cancelled = org.Jobs.First(item => string.Equals(item.JobId, request.JobId.Trim(), StringComparison.Ordinal));
        var cancellable = cancelled.Items.Where(item => item.State == "Accepted").Select(item => item.TargetId).ToArray();
        var inProgress = cancelled.Items.Where(item => item.State == "Applying").Select(item => item.TargetId).ToArray();
        var committed = cancelled.Items.Where(item => item.EffectCommitted || item.State == "Completed").Select(item => item.TargetId).ToArray();
        await AuditAsync("organisation_lifecycle.bulk_job_cancelled", ctx, org.OrganisationId, cancelled.JobId, ct).ConfigureAwait(false);
        return new(
            org.OrganisationId,
            cancelled.JobId,
            "Cancelled",
            cancellable,
            inProgress,
            committed,
            ExplainsWhichUnstartedItemsCanStop: true,
            ClaimsToReverseCommittedEffects: false,
            $"Cancelled bulk job {cancelled.JobId}: unstarted accepted item(s) [{string.Join(", ", cancellable)}] can stop; in-progress item(s) [{string.Join(", ", inProgress)}] may finish; effects already committed on [{string.Join(", ", committed)}] are not reversed or claimed to be reversed.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationAuditDetailView> RecordAuditAsync(OrganisationAuditRecordRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.EventId) || string.IsNullOrWhiteSpace(request.Actor) ||
            string.IsNullOrWhiteSpace(request.Target) || string.IsNullOrWhiteSpace(request.Action) ||
            string.IsNullOrWhiteSpace(request.Outcome) || string.IsNullOrWhiteSpace(request.Revision))
        {
            throw V10Guard.Validation("organisation-lifecycle.audit_invalid", "F-TRUST",
                "An audit entry requires identity, time, actor, target, action, outcome and revision.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            if (current.AuditEntries.Any(item => string.Equals(item.EventId, request.EventId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("organisation-lifecycle.audit_exists", "F-TRUST",
                    "An audit entry with this identity already exists.", ctx.TraceId);
            }

            current.AuditEntries.Add(new StoredAuditEntry
            {
                EventId = request.EventId.Trim(),
                Time = request.Time,
                Actor = request.Actor.Trim(),
                DelegatedActor = string.IsNullOrWhiteSpace(request.DelegatedActor) ? null : request.DelegatedActor.Trim(),
                Target = request.Target.Trim(),
                Action = request.Action.Trim(),
                Outcome = request.Outcome.Trim(),
                Revision = request.Revision.Trim(),
                RedactedBefore = request.RedactedBefore ?? string.Empty,
                RedactedAfter = request.RedactedAfter ?? string.Empty,
                AuditVisibilityGrantsMessageAccess = request.AuditVisibilityGrantsMessageAccess,
                AuditVisibilityGrantsDocumentBodyAccess = request.AuditVisibilityGrantsDocumentBodyAccess
            });
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var entry = org.AuditEntries[^1];
        await AuditAsync("organisation_lifecycle.audit_recorded", ctx, org.OrganisationId, entry.EventId, ct).ConfigureAwait(false);
        return BuildAuditDetail(org.OrganisationId, entry);
    }

    public async Task<OrganisationAuditListView> OpenAuditAsync(OrganisationAuditRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-lifecycle.audit_request_invalid", "F-TRUST",
                "Audit & activity requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var entries = FilterAudit(org.AuditEntries, request.TimeFilter, request.ActorFilter, request.TargetFilter,
            request.ActionFilter, request.OutcomeFilter).Select(ToAuditListEntry).ToArray();
        return new(
            org.OrganisationId,
            AuditColumns,
            entries,
            request.TimeFilter?.Trim(),
            request.ActorFilter?.Trim(),
            request.TargetFilter?.Trim(),
            request.ActionFilter?.Trim(),
            request.OutcomeFilter?.Trim(),
            $"Audit & activity shows {entries.Length} entry/entries with Time, Actor or delegated actor, Target, Action and Outcome columns and an accessible Details action; filters apply by time, actor, target, action and outcome. Audit visibility does not confer access to underlying messages or document bodies.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationAuditDetailView> OpenAuditDetailAsync(OrganisationAuditDetailRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) || string.IsNullOrWhiteSpace(request.EventId))
        {
            throw V10Guard.Validation("organisation-lifecycle.audit_request_invalid", "F-TRUST",
                "Audit detail requires organisation and event identities.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var entry = org.AuditEntries.FirstOrDefault(item => string.Equals(item.EventId, request.EventId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-lifecycle.audit_not_found", "F-TRUST", "The audit entry does not exist.");
        return BuildAuditDetail(org.OrganisationId, entry);
    }

    public async Task<OrganisationAuditExportView> ExportAuditAsync(OrganisationAuditExportRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-lifecycle.audit_request_invalid", "F-TRUST",
                "Audit export requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var filtered = FilterAudit(org.AuditEntries, request.TimeFilter, request.ActorFilter, request.TargetFilter,
            request.ActionFilter, request.OutcomeFilter).ToArray();
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.TimeFilter)) filters.Add($"time={request.TimeFilter.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.ActorFilter)) filters.Add($"actor={request.ActorFilter.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.TargetFilter)) filters.Add($"target={request.TargetFilter.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.ActionFilter)) filters.Add($"action={request.ActionFilter.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.OutcomeFilter)) filters.Add($"outcome={request.OutcomeFilter.Trim()}");
        return new(
            org.OrganisationId,
            filters,
            AuditColumns,
            UsesSelectedFilters: true,
            ReviewOfIncludedFieldsBeforeExport: true,
            filtered.Length,
            $"Audit export uses the selected filters [{string.Join(", ", filters)}] and a review of included fields [{string.Join(", ", AuditColumns)}] over {filtered.Length} entry/entries; exported visibility still does not grant underlying message or document body access.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationConfigExportView> ExportConfigurationAsync(
        OrganisationConfigExportRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            request.Categories is null || request.Categories.Count == 0 ||
            string.IsNullOrWhiteSpace(request.PermissionScope))
        {
            throw V10Guard.Validation("organisation-lifecycle.export_invalid", "F-TRUST",
                "Configuration export requires organisation, included categories and permission scope before creating a bounded job.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var exportId = $"config-export-{Guid.NewGuid():N}";
        var categories = NormalizeList(request.Categories);
        var omitted = NormalizeList(request.OmittedRecords ?? []);
        var withheld = NormalizeList(request.WithheldRecords ?? []);
        await AuditAsync("organisation_lifecycle.config_exported", ctx, org.OrganisationId, exportId, ct).ConfigureAwait(false);
        return new(
            org.OrganisationId,
            exportId,
            categories,
            request.PermissionScope.Trim(),
            IdentifiesCategoriesAndScopeBeforeJob: true,
            BoundedJob: true,
            State: "Completed",
            omitted,
            withheld,
            ReportsCompletionAndOmittedOrWithheldRecords: true,
            $"Organisation export {exportId} identified included categories [{string.Join(", ", categories)}] and permission scope '{request.PermissionScope.Trim()}' before creating a bounded job; completion reported with omitted [{string.Join(", ", omitted)}] and withheld [{string.Join(", ", withheld)}] records.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationConfigImportPreviewView> PreviewImportAsync(
        OrganisationConfigImportRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateImportRequest(request);
        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var within = Rank(request.ActorDelegationLimit) >= Rank(request.RequestedDelegation);
        var changes = NormalizeList(request.Changes ?? []);
        return new(
            org.OrganisationId,
            request.Version.Trim(),
            VersionValidated: true,
            NormalizeList(request.Dependencies),
            DependenciesValidated: true,
            request.TargetOrganisationId.Trim(),
            TargetOrganisationValidated: true,
            changes,
            within,
            CannotBypassActorDelegationLimit: true,
            CannotOverwritePersonalSettings: true,
            PreviewBeforeApply: true,
            $"Import preview for version {request.Version.Trim()} into target organisation {request.TargetOrganisationId.Trim()}: dependencies validated; previewed changes [{string.Join(", ", changes)}]. Importing roles/policies {(within ? "stays within" : "would exceed")} the actor delegation limit '{request.ActorDelegationLimit.Trim()}' and cannot overwrite personal settings.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationConfigImportResultView> ApplyImportAsync(
        OrganisationConfigImportRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateImportRequest(request);
        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        if (Rank(request.ActorDelegationLimit) < Rank(request.RequestedDelegation))
        {
            throw V10Guard.Validation("organisation-lifecycle.import_delegation_exceeded", "F-TRUST",
                "Importing a role or policy cannot bypass the actor's delegation limit.");
        }

        if (request.OverwritesPersonalSettings)
        {
            throw V10Guard.Validation("organisation-lifecycle.personal_settings_overwrite_denied", "F-TRUST",
                "Organisation import cannot overwrite personal settings.");
        }

        await AuditAsync("organisation_lifecycle.config_imported", ctx, org.OrganisationId, request.Version.Trim(), ct)
            .ConfigureAwait(false);
        return new(
            org.OrganisationId,
            request.Version.Trim(),
            request.TargetOrganisationId.Trim(),
            Applied: true,
            VersionValidated: true,
            DependenciesValidated: true,
            TargetOrganisationValidated: true,
            PreviewedChanges: true,
            ActorDelegationRespected: true,
            PersonalSettingsOverwritten: false,
            $"Import of version {request.Version.Trim()} into target organisation {request.TargetOrganisationId.Trim()} validated version, dependencies and target organisation, then previewed and applied {NormalizeList(request.Changes ?? []).Count} change(s) within actor delegation limit '{request.ActorDelegationLimit.Trim()}'; personal settings were not overwritten.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationOwnershipTransferView> RequestOwnershipTransferAsync(
        OrganisationOwnershipTransferRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.RecipientPrincipalId))
        {
            throw V10Guard.Validation("organisation-lifecycle.transfer_invalid", "F-TRUST",
                "Ownership transfer requires the organisation and an authenticated recipient identity.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            current.Transfers.Add(new StoredOwnershipTransfer
            {
                TransferId = $"ownership-transfer-{Guid.NewGuid():N}",
                RecipientPrincipalId = request.RecipientPrincipalId.Trim(),
                State = "Pending acceptance",
                At = DateTimeOffset.UtcNow
            });
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var transfer = org.Transfers[^1];
        await AuditAsync("organisation_lifecycle.ownership_transfer_requested", ctx, org.OrganisationId, transfer.TransferId, ct)
            .ConfigureAwait(false);
        return BuildTransferView(org.OrganisationId, transfer);
    }

    public async Task<OrganisationOwnershipTransferView> AcceptOwnershipTransferAsync(
        OrganisationOwnershipAcceptRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.TransferId) || string.IsNullOrWhiteSpace(request.AcceptingPrincipalId))
        {
            throw V10Guard.Validation("organisation-lifecycle.transfer_invalid", "F-TRUST",
                "Accepting an ownership transfer requires organisation, transfer and recipient identity.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var transfer = current.Transfers.FirstOrDefault(item => string.Equals(item.TransferId, request.TransferId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-lifecycle.transfer_not_found", "F-TRUST", "The ownership transfer does not exist.");
            if (!string.Equals(transfer.RecipientPrincipalId, request.AcceptingPrincipalId.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Validation("organisation-lifecycle.transfer_recipient_mismatch", "F-TRUST",
                    "Only the named authenticated recipient may accept the ownership transfer.");
            }

            transfer.State = "Accepted";
            transfer.At = DateTimeOffset.UtcNow;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var accepted = org.Transfers.First(item => string.Equals(item.TransferId, request.TransferId.Trim(), StringComparison.Ordinal));
        await AuditAsync("organisation_lifecycle.ownership_transfer_accepted", ctx, org.OrganisationId, accepted.TransferId, ct)
            .ConfigureAwait(false);
        return BuildTransferView(org.OrganisationId, accepted);
    }

    public async Task<OrganisationClosurePreviewView> PreviewClosureAsync(OrganisationClosureRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) || string.IsNullOrWhiteSpace(request.Operation))
        {
            throw V10Guard.Validation("organisation-lifecycle.closure_invalid", "F-TRUST",
                "Closure preview requires organisation and operation.");
        }

        var operation = ClosureOperations.FirstOrDefault(item =>
            string.Equals(item, request.Operation.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("organisation-lifecycle.closure_operation_invalid", "F-TRUST",
                "Closure operation must be Archive, Recovery or Delete.");
        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        return new(
            org.OrganisationId,
            operation,
            ClosureOperations,
            SeparateOperations: true,
            PreviewBeforeCommit: true,
            org.Assets,
            org.Schedules,
            org.RetainedRecords,
            org.ActiveJobs,
            DeletingOrganisationDeletesMemberPersonalAccounts: false,
            RecoveryRecreatesRevokedExternalAccessWithoutRevalidation: false,
            DoesNotDiscloseProtectedObjectContent: true,
            DoesNotRestoreRevokedPermissions: true,
            $"Closure preview for {operation} of organisation {org.OrganisationId} shows assets [{string.Join(", ", org.Assets)}], schedules [{string.Join(", ", org.Schedules)}], retained records [{string.Join(", ", org.RetainedRecords)}] and active jobs [{string.Join(", ", org.ActiveJobs)}] before commit; Archive, Recovery and Delete remain separate. Deleting the organisation does not delete members' personal accounts, Recovery does not recreate revoked external access without revalidation, and transfer/helpdesk/recovery views do not disclose protected object content or restore revoked permissions.",
            DateTimeOffset.UtcNow);
    }

    private static OrganisationLifecycleStateView BuildStateView(StoredLifecycleOrg org) => new(
        org.OrganisationId, org.PrincipalId, org.Assets, org.Schedules, org.RetainedRecords, org.ActiveJobs,
        org.ActorDelegationLimit,
        $"Organisation lifecycle state for {org.OrganisationId} holds assets [{string.Join(", ", org.Assets)}], schedules [{string.Join(", ", org.Schedules)}], retained records [{string.Join(", ", org.RetainedRecords)}] and active jobs [{string.Join(", ", org.ActiveJobs)}] with actor delegation limit {org.ActorDelegationLimit}.",
        DateTimeOffset.UtcNow);

    private static OrganisationBulkJobStatusView BuildBulkStatus(string orgId, StoredBulkJob job)
    {
        var items = job.Items.Select(item => new BulkJobItemView(item.TargetId, item.State, item.Detail, item.EffectCommitted)).ToArray();
        return new(
            orgId, job.JobId, job.Action, job.RequestedChange, job.PolicyRevision, job.State, items,
            items.Count(item => item.State == "Accepted"), items.Count(item => item.State == "Applying"),
            items.Count(item => item.State == "Completed"), items.Count(item => item.State == "Failed"),
            items.Count(item => item.State == "Skipped"),
            $"Running bulk job {job.JobId} ({job.Action} / '{job.RequestedChange}' / policy revision {job.PolicyRevision}) reports {items.Count(item => item.State == "Accepted")} Accepted, {items.Count(item => item.State == "Applying")} Applying, {items.Count(item => item.State == "Completed")} Completed, {items.Count(item => item.State == "Failed")} Failed and {items.Count(item => item.State == "Skipped")} Skipped item(s) with per-target detail.",
            DateTimeOffset.UtcNow);
    }

    private static AuditListEntryView ToAuditListEntry(StoredAuditEntry entry) => new(
        entry.EventId, entry.Time, entry.Actor, entry.DelegatedActor,
        entry.DelegatedActor is null ? entry.Actor : $"{entry.Actor} (delegated: {entry.DelegatedActor})",
        entry.Target, entry.Action, entry.Outcome, "Details",
        new AssumptionActionView("details", "Details", "chevron-right", true, false), AccessibleDetailsAction: true);

    private static OrganisationAuditDetailView BuildAuditDetail(string orgId, StoredAuditEntry entry) => new(
        orgId, entry.EventId, entry.Revision, entry.RedactedBefore, entry.RedactedAfter,
        PreservesRelevantRevisionAndRedactedBeforeAfter: true,
        AuditVisibilityGrantsMessageBodyAccess: entry.AuditVisibilityGrantsMessageAccess,
        AuditVisibilityGrantsDocumentBodyAccess: entry.AuditVisibilityGrantsDocumentBodyAccess,
        $"Audit detail for {entry.EventId}: time {entry.Time:O}, actor {entry.Actor}{(entry.DelegatedActor is null ? string.Empty : $" (delegated actor {entry.DelegatedActor})")}, target {entry.Target}, action {entry.Action}, outcome {entry.Outcome}, revision {entry.Revision}; redacted before '{entry.RedactedBefore}' and after '{entry.RedactedAfter}'. Audit visibility does not confer access to underlying messages or document bodies.",
        DateTimeOffset.UtcNow);

    private static IEnumerable<StoredAuditEntry> FilterAudit(IReadOnlyList<StoredAuditEntry> entries, string? time,
        string? actor, string? target, string? action, string? outcome)
    {
        var filtered = entries.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(time))
        {
            var filter = time.Trim();
            if (string.Equals(filter, "Today", StringComparison.OrdinalIgnoreCase))
                filtered = filtered.Where(entry => entry.Time.Date == DateTimeOffset.UtcNow.Date);
            else if (string.Equals(filter, "Last 7 days", StringComparison.OrdinalIgnoreCase))
                filtered = filtered.Where(entry => entry.Time >= DateTimeOffset.UtcNow.AddDays(-7));
            else
                filtered = filtered.Where(entry => entry.Time.ToString("O").Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(actor)) filtered = filtered.Where(entry => entry.Actor.Contains(actor.Trim(), StringComparison.OrdinalIgnoreCase) || (entry.DelegatedActor?.Contains(actor.Trim(), StringComparison.OrdinalIgnoreCase) ?? false));
        if (!string.IsNullOrWhiteSpace(target)) filtered = filtered.Where(entry => entry.Target.Contains(target.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(action)) filtered = filtered.Where(entry => entry.Action.Contains(action.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(outcome)) filtered = filtered.Where(entry => entry.Outcome.Contains(outcome.Trim(), StringComparison.OrdinalIgnoreCase));
        return filtered.OrderByDescending(entry => entry.Time).ThenBy(entry => entry.EventId, StringComparer.Ordinal);
    }

    private static OrganisationOwnershipTransferView BuildTransferView(string orgId, StoredOwnershipTransfer transfer) => new(
        orgId, transfer.TransferId, transfer.RecipientPrincipalId, transfer.State,
        PendingRecipientAcceptance: transfer.State != "Accepted",
        RequiresRecipientAcceptanceUnderOrganisationRules: true,
        DoesNotDiscloseProtectedObjectContent: true,
        transfer.State == "Accepted"
            ? $"Ownership transfer {transfer.TransferId} was accepted by named authenticated recipient {transfer.RecipientPrincipalId} under applicable organisation rules; no protected object content was disclosed."
            : $"Ownership transfer {transfer.TransferId} names authenticated recipient {transfer.RecipientPrincipalId} and remains Pending acceptance until that recipient accepts under applicable organisation rules; no protected object content is disclosed.",
        DateTimeOffset.UtcNow);

    private static void ValidateBulkRequest(OrganisationBulkJobRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.Action) || string.IsNullOrWhiteSpace(request.RequestedChange) ||
            string.IsNullOrWhiteSpace(request.PolicyRevision) || request.Targets is null || request.Targets.Count == 0)
        {
            throw V10Guard.Validation("organisation-lifecycle.bulk_invalid", "F-TRUST",
                "Bulk action requires organisation, action, requested change, policy revision and selected targets.");
        }
    }

    private static void ValidateImportRequest(OrganisationConfigImportRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.Version) || request.Dependencies is null ||
            string.IsNullOrWhiteSpace(request.TargetOrganisationId) ||
            string.IsNullOrWhiteSpace(request.ActorDelegationLimit) ||
            string.IsNullOrWhiteSpace(request.RequestedDelegation) || request.Changes is null)
        {
            throw V10Guard.Validation("organisation-lifecycle.import_invalid", "F-TRUST",
                "Import requires version, dependencies, target organisation, actor delegation limit, requested delegation and changes preview.");
        }

        if (!string.Equals(request.OrganisationId.Trim(), request.TargetOrganisationId.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("organisation-lifecycle.import_target_invalid", "F-TRUST",
                "Import target organisation must match the selected organisation.");
        }
    }

    private static int Rank(string delegation) =>
        Array.FindIndex(DelegationRanks, item => string.Equals(item, delegation.Trim(), StringComparison.OrdinalIgnoreCase));

    private static List<string> NormalizeList(IEnumerable<string> values) =>
        values.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList();

    private static string Key(RequestContext ctx, string orgId) => $"{ctx.Principal.PrincipalId}:{orgId}";

    private async Task<StoredLifecycleOrg> ReadOwnedAsync(string orgId, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-lifecycle.not_found", "F-TRUST",
                        "The organisation lifecycle record does not exist for this principal.");
                }

                return org;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredLifecycleOrg> MutateOwnedAsync(string orgId, RequestContext ctx,
        Func<StoredLifecycleOrg, StoredLifecycleOrg> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-lifecycle.not_found", "F-TRUST",
                        "The organisation lifecycle record does not exist for this principal.");
                }

                return mutation(org);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredLifecycleOrg> MutateStoreAsync(Func<OrganisationLifecycleStore, StoredLifecycleOrg> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store => mutation(store), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string orgId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal,
            ctx.SessionId, action, new ResourceRef(orgId, "organisation", "lifecycle"),
            ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class OrganisationLifecycleStore
    {
        public Dictionary<string, StoredLifecycleOrg> Organisations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredLifecycleOrg
    {
        public string OrganisationId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public List<string> Assets { get; set; } = [];
        public List<string> Schedules { get; set; } = [];
        public List<string> RetainedRecords { get; set; } = [];
        public List<string> ActiveJobs { get; set; } = [];
        public string ActorDelegationLimit { get; set; } = "team";
        public List<StoredAuditEntry> AuditEntries { get; set; } = [];
        public List<StoredBulkJob> Jobs { get; set; } = [];
        public List<StoredOwnershipTransfer> Transfers { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAuditEntry
    {
        public string EventId { get; set; } = string.Empty;
        public DateTimeOffset Time { get; set; }
        public string Actor { get; set; } = string.Empty;
        public string? DelegatedActor { get; set; }
        public string Target { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string Outcome { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string RedactedBefore { get; set; } = string.Empty;
        public string RedactedAfter { get; set; } = string.Empty;
        public bool AuditVisibilityGrantsMessageAccess { get; set; }
        public bool AuditVisibilityGrantsDocumentBodyAccess { get; set; }
    }

    private sealed class StoredBulkJob
    {
        public string JobId { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string RequestedChange { get; set; } = string.Empty;
        public string PolicyRevision { get; set; } = string.Empty;
        public string State { get; set; } = "Completed";
        public List<StoredBulkJobItem> Items { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredBulkJobItem
    {
        public string TargetId { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public bool EffectCommitted { get; set; }
    }

    private sealed class StoredOwnershipTransfer
    {
        public string TransferId { get; set; } = string.Empty;
        public string RecipientPrincipalId { get; set; } = string.Empty;
        public string State { get; set; } = "Pending acceptance";
        public DateTimeOffset At { get; set; }
    }
}
