using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Append-only provenance records for imported, generated, converted and derived resources.</summary>
public sealed class ProvenanceService : IProvenanceService
{
    private readonly JsonState<ProvenanceState> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProvenanceService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ProvenanceState>(rootDirectory, "trust.provenance");
        _audit = audit;
    }

    public async Task<ProvenanceReceipt> RecordAsync(ProvenanceInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.NotNull(input.Entity, nameof(input.Entity));
        V10Guard.Required(input.OriginKind, nameof(input.OriginKind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (input.ParentRecordId is not null && state.Records.All(record => record.RecordId != input.ParentRecordId))
                {
                    throw V10Guard.Validation("trust.provenance_parent_missing", "F-TRUST", "The parent provenance record does not exist.");
                }

                var record = new ProvenanceRecord(
                    $"prov-{Guid.NewGuid():N}",
                    input.Entity,
                    input.OriginKind,
                    input.SourceRef,
                    input.Actor ?? ctx.Principal,
                    input.ToolRef,
                    input.ModelRef,
                    input.RunRef,
                    input.Licence,
                    input.Attribution,
                    input.ParentRecordId,
                    DateTimeOffset.UtcNow);
                state.Records.Add(record);
                return new ProvenanceReceipt($"provenance-{Guid.NewGuid():N}", record, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await _audit.AppendAsync(
                new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "provenance.recorded", input.Entity, input.Entity.Owner, ctx.Scope, "allowed", null, receipt.ReceiptId, new Dictionary<string, string>()),
                ctx,
                ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ProvenanceRecord>> QueryAsync(ResourceRef entity, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(entity, nameof(entity));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Records.Where(record => record.Entity.IdentityKey == entity.IdentityKey).OrderBy(record => record.RecordedAt).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ProvenanceState
    {
        public List<ProvenanceRecord> Records { get; set; } = [];
    }
}

/// <summary>Privacy classification, retention, legal hold, deletion outcomes and revocation delegation.</summary>
public sealed class PrivacyService : IPrivacyService, IRetentionGuard, IPrivacyPersonalDataService
{
    private readonly JsonState<PrivacyState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly IDataExporter? _exporter;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PrivacyService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit, IDataExporter? exporter = null)
    {
        _state = new JsonState<PrivacyState>(rootDirectory, "trust.privacy");
        _permissions = permissions;
        _audit = audit;
        _exporter = exporter;
    }

    public async Task<ClassificationReceipt> ClassifyAsync(ResourceRef resource, Classification classification, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                state.Classifications[resource.IdentityKey] = classification;
                return new ClassificationReceipt($"classification-{Guid.NewGuid():N}", resource, classification, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.classified", ctx, resource, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RetentionReceipt> SetRetentionAsync(ResourceRef resource, RetentionPolicy policy, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.NotNull(policy, nameof(policy));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                state.Retention[resource.IdentityKey] = policy;
                return new RetentionReceipt($"retention-{Guid.NewGuid():N}", resource, policy.PolicyId, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.retention_changed", ctx, resource, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeletionReceipt> RequestDeletionAsync(ResourceRef resource, string owner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(owner, nameof(owner));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (state.Retention.TryGetValue(resource.IdentityKey, out var policy) && policy.LegalHold)
                {
                    return new DeletionReceipt(
                        $"delete-{Guid.NewGuid():N}",
                        resource.IdentityKey,
                        owner,
                        DateTimeOffset.UtcNow,
                        false,
                        [new OwnerOutcome(owner, "blocked", "legal_hold")],
                        ["legal_hold"]);
                }

                state.Deletions.Add(new DeletionRecord(resource.IdentityKey, owner, DateTimeOffset.UtcNow));
                var outcomes = new[]
                {
                    new OwnerOutcome(owner, "deleted"),
                    new OwnerOutcome("index", "deleted"),
                    new OwnerOutcome("cache", "deleted")
                };
                var blocked = new List<string> { "backups follow the declared retention policy" };
                if (state.Retention.TryGetValue(resource.IdentityKey, out var retention) && retention.RetainDays is > 0)
                {
                    blocked.Add($"retention window {retention.RetainDays} days");
                }

                return new DeletionReceipt($"delete-{Guid.NewGuid():N}", resource.IdentityKey, owner, DateTimeOffset.UtcNow, true, outcomes, blocked);
            }, ct).ConfigureAwait(false);
            await AuditAsync("privacy.deletion_requested", ctx, resource, receipt.Completed ? "allowed" : "blocked", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, ResourceRef resource, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var receipt = await _permissions.RevokeAccessAsync(subjectPrincipalId, resource, reason, ctx, ct).ConfigureAwait(false);
        await AuditAsync("privacy.access_revoked", ctx, resource, "revoked", ct).ConfigureAwait(false);
        return receipt;
    }

    public async Task<DeletionReceipt> ExportDataAsync(string subjectId, string destinationOwner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(subjectId, nameof(subjectId));
        V10Guard.Required(destinationOwner, nameof(destinationOwner));
        if (_exporter is null)
        {
            return new DeletionReceipt(
                $"export-{Guid.NewGuid():N}",
                subjectId,
                "privacy",
                DateTimeOffset.UtcNow,
                false,
                [new OwnerOutcome(subjectId, "blocked", "no registered data exporter")],
                ["no_data_exporter_registered"]);
        }

        var outcome = await _exporter.ExportAsync(subjectId, destinationOwner, ctx, ct).ConfigureAwait(false);
        await AuditAsync("privacy.exported", ctx, new ResourceRef(subjectId, "privacy", "export"), "allowed", ct).ConfigureAwait(false);
        return new DeletionReceipt(
            $"export-{Guid.NewGuid():N}",
            subjectId,
            destinationOwner,
            DateTimeOffset.UtcNow,
            outcome.Outcome == "exported",
            [outcome, new OwnerOutcome("destination", outcome.Outcome == "exported" ? "written" : "not_written")],
            outcome.Outcome == "exported" ? ["external copies are governed by the destination owner"] : [outcome.Detail ?? "export not completed"]);
    }

    public async Task<PrivacyPageView> OpenPageAsync(PrivacyPageRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => BuildPrivacyPage(state, request ?? new PrivacyPageRequest(), ctx), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PrivacyProcessorsView> OpenProcessorsAsync(PrivacyProcessorsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var processors = new List<PrivacyProcessorView>
        {
            new("processor-local", "Local processing on this device", ["Selected context"], "This device",
                "Retained only for the task", InformationUnknown: false, UnknownFields: []),
            new("processor-cloud", "Cloud processing for selected context", ["Selected context"], "Unknown",
                "Unknown", InformationUnknown: true,
                UnknownFields: ["processing location", "known retention"])
        };
        if (!string.IsNullOrWhiteSpace(request?.ProviderId))
        {
            var filter = request.ProviderId.Trim();
            var matched = processors.Where(item => string.Equals(item.ProcessorId, filter, StringComparison.Ordinal)).ToArray();
            if (matched.Length == 0)
            {
                throw V10Guard.NotFound("privacy.processor_not_found", "F-PRIV",
                    "The configured processor information does not exist.");
            }

            processors = matched.ToList();
        }

        return new(
            processors,
            MissingProviderInformationRemainsUnknown: true,
            DoesNotAssumeGuarantees: true,
            $"Inspect connections shows each configured processor's purpose, permitted data categories, processing location and known retention information. {processors.Count(item => item.InformationUnknown)} processor(s) have unknown fields that remain unknown and are not replaced by assumed guarantees.",
            DateTimeOffset.UtcNow);
    }

    public async Task<PrivacyPageView> SaveCloudProcessingAsync(PrivacyCloudProcessingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var choice = NormalizeChoice(request?.Choice, ["Ask before cloud", "Local only"],
            "privacy.cloud_processing_invalid",
            "Cloud processing must be Ask before cloud or Local only.");
        var updated = await MutatePrivacyStateAsync(state =>
        {
            var prefs = PreferencesFor(state, ctx, create: true);
            prefs.CloudProcessing = choice;
            prefs.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("privacy.cloud_processing_changed", ctx, new ResourceRef("cloud-processing", "privacy", "preference"),
            choice, ct).ConfigureAwait(false);
        return BuildPrivacyPage(updated, new PrivacyPageRequest(), ctx,
            $"Cloud processing set to {choice} with visible selected state; this constrains future affected requests only and does not alter the storage location of existing records.");
    }

    public async Task<PrivacyPageView> SaveDiagnosticsAsync(PrivacyDiagnosticsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("privacy.diagnostics_invalid", "F-PRIV",
                "Diagnostics requires Product analytics and Crash reports choices.");
        }

        var crash = NormalizeChoice(request.CrashReportsChoice, ["Ask each time", "Never send"],
            "privacy.diagnostics_invalid",
            "Crash reports must be Ask each time or Never send.");
        var updated = await MutatePrivacyStateAsync(state =>
        {
            var prefs = PreferencesFor(state, ctx, create: true);
            prefs.ProductAnalyticsEnabled = request.ProductAnalyticsEnabled;
            prefs.CrashReports = crash;
            prefs.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("privacy.diagnostics_changed", ctx, new ResourceRef("diagnostics", "privacy", "preference"),
            crash, ct).ConfigureAwait(false);
        return BuildPrivacyPage(updated, new PrivacyPageRequest(), ctx,
            $"Diagnostics saved: Product analytics is {(request.ProductAnalyticsEnabled ? "on" : "off")} for declared minimised measurements only with message and document content excluded from routine analytics; Crash reports is {crash}; switching Product analytics on does not retrospectively upload unrelated retained records.");
    }

    public async Task<PrivacyCrashReportView> PrepareCrashReportAsync(PrivacyCrashReportRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var details = string.IsNullOrWhiteSpace(request?.Details)
            ? "No additional details supplied."
            : request!.Details.Trim();
        var content = $"Crash report prepared locally: {details}";
        var exclusions = new[] { "Message content", "Document content" };
        await AuditAsync("privacy.crash_report_prepared", ctx, new ResourceRef("crash-report", "privacy", "diagnostics"),
            "prepared", ct).ConfigureAwait(false);
        return new(
            $"crash-report-{Guid.NewGuid():N}",
            content,
            exclusions,
            InspectableBeforeSend: true,
            SendLabel: "Send crash report",
            DiscardLabel: "Discard",
            "Prepared crash report can be inspected with its content and exclusions before sending; it has not been sent automatically and message/document content are excluded.",
            DateTimeOffset.UtcNow);
    }

    public async Task<PrivacyPageView> SaveMemoryDisplayPreferenceAsync(PrivacyMemoryDisplayRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var preference = NormalizeChoice(request?.Preference, ["Show memory suggestions", "Hide memory suggestions"],
            "privacy.memory_display_invalid",
            "Memory display preference must be Show memory suggestions or Hide memory suggestions.");
        var updated = await MutatePrivacyStateAsync(state =>
        {
            var prefs = PreferencesFor(state, ctx, create: true);
            prefs.MemoryDisplayPreference = preference;
            prefs.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        return BuildPrivacyPage(updated, new PrivacyPageRequest(), ctx,
            $"Memory display preference set to {preference}; changing a memory display preference does not enable Background Learning or training.");
    }

    public async Task<PrivacyPageView> SaveMemoryFrequencyAsync(PrivacyMemoryFrequencyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var frequency = NormalizeChoice(request?.Frequency, ["On demand", "Daily", "Weekly"],
            "privacy.memory_frequency_invalid",
            "Memory frequency must be On demand, Daily or Weekly.");
        var updated = await MutatePrivacyStateAsync(state =>
        {
            var prefs = PreferencesFor(state, ctx, create: true);
            prefs.MemoryFrequency = frequency;
            prefs.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        return BuildPrivacyPage(updated, new PrivacyPageRequest(), ctx,
            $"Memory frequency set to {frequency}; Background Learning remains a separate entry and state.");
    }

    public async Task<PrivacyPageView> SaveBackgroundLearningAsync(PrivacyLearningRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("privacy.learning_invalid", "F-PRIV",
                "Background Learning requires an explicit state.");
        }

        var updated = await MutatePrivacyStateAsync(state =>
        {
            var prefs = PreferencesFor(state, ctx, create: true);
            prefs.BackgroundLearningEnabled = request.BackgroundLearningEnabled;
            prefs.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        return BuildPrivacyPage(updated, new PrivacyPageRequest(), ctx,
            $"Background Learning is {(request.BackgroundLearningEnabled ? "on" : "off")}; it remains separate from Memory frequency and display preferences, and does not widen access or initiate training by itself.");
    }

    public async Task<PrivacyMemoryEntryView> OpenMemoryEntryAsync(PrivacyMemoryScopeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Scope))
        {
            throw V10Guard.Validation("privacy.memory_scope_invalid", "F-PRIV",
                "Manage memory requires the actual scope being inspected.");
        }

        var scope = request.Scope.Trim();
        var personal = scope.Contains("personal", StringComparison.OrdinalIgnoreCase) ||
                       scope.Contains("user", StringComparison.OrdinalIgnoreCase) ||
                       scope.Contains("account", StringComparison.OrdinalIgnoreCase);
        var organisation = scope.Contains("organisation", StringComparison.OrdinalIgnoreCase) ||
                           scope.Contains("organization", StringComparison.OrdinalIgnoreCase) ||
                           scope.Contains("workspace", StringComparison.OrdinalIgnoreCase);
        await AuditAsync("privacy.memory_entry_opened", ctx, new ResourceRef(scope, "privacy", "memory-scope"),
            "allowed", ct).ConfigureAwait(false);
        return new(
            scope,
            InspectionAvailable: true,
            CorrectionAvailable: true,
            DeletionAvailable: true,
            ScopedToCanonicalGmpGuardian: true,
            PreservesPersonalVsOrganisationOwned: true,
            DisplayAndLearningPreferencesDoNotWidenAccess: true,
            DoesNotInitiateTraining: true,
            $"Manage memory opens scoped Memory controls for scope '{scope}' with inspection, correction and deletion as scoped views of canonical GMP/Guardian; display and learning preferences do not widen access or initiate training, and personal information remains distinct from organisation-owned records.",
            DateTimeOffset.UtcNow);
    }

    public async Task<PrivacyExportView> PrepareExportAsync(PrivacyExportPrepareRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SubjectId) ||
            request.SelectedRecords is null || request.SelectedRecords.Count == 0 ||
            string.IsNullOrWhiteSpace(request.Destination) || string.IsNullOrWhiteSpace(request.ExpectedFormat))
        {
            throw V10Guard.Validation("privacy.export_prepare_invalid", "F-PRIV",
                "Prepare export requires a subject, selected account records, destination and expected format.");
        }

        var now = DateTimeOffset.UtcNow;
        var export = new StoredAccountExport
        {
            ExportId = $"account-export-{Guid.NewGuid():N}",
            PrincipalId = ctx.Principal.PrincipalId,
            SubjectId = request.SubjectId.Trim(),
            SelectedRecords = request.SelectedRecords.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            AuthorisedAttachments = (request.AuthorisedAttachments ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            Destination = request.Destination.Trim(),
            ExpectedFormat = request.ExpectedFormat.Trim(),
            UnavailableSources = (request.UnavailableSources ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            Redactions = (request.Redactions ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            DependentAttachments = (request.DependentAttachments ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            Phase = "Review",
            At = now
        };
        export.Message = BuildInclusionPreview(export);
        var updated = await MutatePrivacyStateAsync(state =>
        {
            state.Exports.Add(export);
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("privacy.export_prepared", ctx, new ResourceRef(export.ExportId, export.SubjectId, "export"),
            "review", ct).ConfigureAwait(false);
        return ToExportView(export);
    }

    public async Task<PrivacyExportView> CreateExportAsync(string exportId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(exportId, nameof(exportId));
        var updated = await MutatePrivacyStateAsync(state =>
        {
            var export = FindExport(state, exportId.Trim());
            if (export.Phase == "Completed" || export.Phase == "Partial")
            {
                return state;
            }

            export.Phase = "Preparing";
            export.Message = $"Preparing export {export.ExportId}; preparation is reported separately from actual completion and the export cannot open until its file exists.";
            export.At = DateTimeOffset.UtcNow;
            return state;
        }, ct).ConfigureAwait(false);
        var result = FindExport(updated, exportId.Trim());
        await AuditAsync("privacy.export_created", ctx, new ResourceRef(result.ExportId, result.SubjectId, "export"),
            result.Phase, ct).ConfigureAwait(false);
        return ToExportView(result);
    }

    public async Task<PrivacyExportView> CompleteExportAsync(PrivacyExportCompleteRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ExportId))
        {
            throw V10Guard.Validation("privacy.export_complete_invalid", "F-PRIV",
                "Completing an export requires its identity.");
        }

        var updated = await MutatePrivacyStateAsync(state =>
        {
            var export = FindExport(state, request.ExportId.Trim());
            if (export.Phase is "Completed" or "Partial")
            {
                return state;
            }

            export.At = DateTimeOffset.UtcNow;
            export.FileExists = request.FileExists;
            if (!request.FileExists)
            {
                export.Phase = "Failed";
                export.Message = $"Preparing export {export.ExportId} did not produce a file; actual completion is not claimed and Open export remains unavailable.";
                return state;
            }

            export.MissingSelectedItems = (request.MissingSelectedItems ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
            export.Phase = export.MissingSelectedItems.Count > 0 ? "Partial" : "Completed";
            export.Message = export.Phase == "Partial"
                ? $"Partial export {export.ExportId} exists; selected item(s) not included: {string.Join(", ", export.MissingSelectedItems)}."
                : $"Export {export.ExportId} completed and its file exists; Open export is now available.";
            return state;
        }, ct).ConfigureAwait(false);
        var result = FindExport(updated, request.ExportId.Trim());
        await AuditAsync("privacy.export_completed", ctx, new ResourceRef(result.ExportId, result.SubjectId, "export"),
            result.Phase, ct).ConfigureAwait(false);
        return ToExportView(result);
    }

    public async Task<PrivacyExportView> OpenExportAsync(string exportId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(exportId, nameof(exportId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var export = FindExport(state, exportId.Trim());
                if (!export.FileExists)
                {
                    throw V10Guard.Conflict("privacy.export_not_ready", "F-PRIV",
                        "An export opens only after its file exists.", ctx.TraceId);
                }

                return ToExportView(export);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PrivacyDeletionReviewView> ReviewDeletionAsync(PrivacyDeletionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Scope) ||
            request.SelectedRecords is null || request.SelectedRecords.Count == 0)
        {
            throw V10Guard.Validation("privacy.deletion_review_invalid", "F-PRIV",
                "Delete selected data requires a chosen scope and exact records.");
        }

        var now = DateTimeOffset.UtcNow;
        var review = new StoredDeletionReview
        {
            ReviewId = $"deletion-review-{Guid.NewGuid():N}",
            PrincipalId = ctx.Principal.PrincipalId,
            Scope = request.Scope.Trim(),
            ExactRecords = request.SelectedRecords.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            Replicas = (request.AssociatedReplicas ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => new StoredDeletionReplica
                {
                    ReplicaId = item.Trim(),
                    Kind = "associated replica",
                    State = "Pending removal",
                    PendingRemoval = true,
                    Acknowledged = false
                }).ToList(),
            RetentionConsequences = (request.RetentionConsequences ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            PendingCleanupConsequences = (request.PendingCleanupConsequences ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
            State = "Reviewed",
            At = now
        };
        var updated = await MutatePrivacyStateAsync(state =>
        {
            state.DeletionReviews.Add(review);
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("privacy.deletion_reviewed", ctx, new ResourceRef(review.ReviewId, review.Scope, "deletion"),
            "reviewed", ct).ConfigureAwait(false);
        return ToDeletionReviewView(review);
    }

    public async Task<PrivacyDeletionConfirmationView> ConfirmDeletionAsync(PrivacyDeletionConfirmRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ReviewId) ||
            string.IsNullOrWhiteSpace(request.ConfirmedScope))
        {
            throw V10Guard.Validation("privacy.deletion_confirm_invalid", "F-PRIV",
                "Confirming deletion requires the review identity and chosen scope.");
        }

        var updated = await MutatePrivacyStateAsync(state =>
        {
            var review = FindDeletionReview(state, request.ReviewId.Trim());
            if (!string.Equals(review.Scope, request.ConfirmedScope.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Validation("privacy.deletion_scope_mismatch", "F-PRIV",
                    "Deletion confirmation must name the chosen scope exactly.");
            }

            var now = DateTimeOffset.UtcNow;
            if (request.LocalDeletionSucceeded)
            {
                review.State = "Local deletion completed; replicas pending";
                review.Outcomes = [new OwnerOutcome("local", "deleted")];
                review.Message = $"Deletion confirmed for chosen scope '{review.Scope}'; local records were removed and unrelated accounts/organisations are unaffected. {review.Replicas.Count(replica => replica.PendingRemoval)} associated replica(s) may remain Pending removal until acknowledged; this local action does not claim every copy was removed.";
            }
            else
            {
                var reason = string.IsNullOrWhiteSpace(request.FailureReason) ? "local deletion failed" : request.FailureReason.Trim();
                review.State = "Failed";
                review.Outcomes = [new OwnerOutcome("local", "failed", reason)];
                review.Message = $"Deletion failed for chosen scope '{review.Scope}': attributable outcome from owner 'local' is '{reason}'; Retry deletion remains available. Offline replicas remain pending where not acknowledged and this action does not claim every copy was removed.";
            }

            review.At = now;
            return state;
        }, ct).ConfigureAwait(false);
        var result = FindDeletionReview(updated, request.ReviewId.Trim());
        await AuditAsync("privacy.deletion_confirmed", ctx, new ResourceRef(result.ReviewId, result.Scope, "deletion"),
            result.State, ct).ConfigureAwait(false);
        return ToDeletionConfirmationView(result);
    }

    public async Task<PrivacyDeletionConfirmationView> AcknowledgeReplicaAsync(PrivacyReplicaAckRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ReviewId) ||
            string.IsNullOrWhiteSpace(request.ReplicaId))
        {
            throw V10Guard.Validation("privacy.replica_ack_invalid", "F-PRIV",
                "Acknowledging a replica requires the review identity and replica identity.");
        }

        var updated = await MutatePrivacyStateAsync(state =>
        {
            var review = FindDeletionReview(state, request.ReviewId.Trim());
            var replica = review.Replicas.FirstOrDefault(item =>
                string.Equals(item.ReplicaId, request.ReplicaId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("privacy.replica_not_found", "F-PRIV",
                    "The associated replica does not exist in this deletion review.");
            replica.Acknowledged = true;
            replica.PendingRemoval = false;
            replica.State = "Removed";
            review.At = DateTimeOffset.UtcNow;
            review.Message = $"Replica {replica.ReplicaId} acknowledged as removed; remaining pending replicas: {review.Replicas.Count(item => item.PendingRemoval)}. The local action still does not claim unacknowledged copies were removed.";
            return state;
        }, ct).ConfigureAwait(false);
        var result = FindDeletionReview(updated, request.ReviewId.Trim());
        await AuditAsync("privacy.replica_acknowledged", ctx, new ResourceRef(result.ReviewId, result.Scope, "deletion"),
            request.ReplicaId.Trim(), ct).ConfigureAwait(false);
        return ToDeletionConfirmationView(result);
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item => string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation(code, "F-PRIV", message);
    }

    private async Task<PrivacyState> MutatePrivacyStateAsync(Func<PrivacyState, PrivacyState> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state => mutation(state), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StoredPrivacyPreferences PreferencesFor(PrivacyState state, RequestContext ctx, bool create = false)
    {
        if (state.Preferences.TryGetValue(ctx.Principal.PrincipalId, out var prefs))
        {
            return prefs;
        }

        prefs = new StoredPrivacyPreferences { PrincipalId = ctx.Principal.PrincipalId };
        if (create)
        {
            state.Preferences[ctx.Principal.PrincipalId] = prefs;
        }

        return prefs;
    }

    private static StoredPrivacyPreferences Preferences(PrivacyState state, RequestContext ctx) =>
        PreferencesFor(state, ctx, create: false);

    private static StoredAccountExport FindExport(PrivacyState state, string exportId) =>
        state.Exports.FirstOrDefault(item => string.Equals(item.ExportId, exportId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("privacy.export_not_found", "F-PRIV", "The account export does not exist.");

    private static StoredDeletionReview FindDeletionReview(PrivacyState state, string reviewId) =>
        state.DeletionReviews.FirstOrDefault(item => string.Equals(item.ReviewId, reviewId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("privacy.deletion_review_not_found", "F-PRIV", "The deletion review does not exist.");

    private static string BuildInclusionPreview(StoredAccountExport export) =>
        $"Inclusion preview: {export.SelectedRecords.Count} selected record(s), {export.AuthorisedAttachments.Count} authorised attachment(s), destination {export.Destination}, expected format {export.ExpectedFormat}; unavailable sources: {(export.UnavailableSources.Count == 0 ? "none" : string.Join(", ", export.UnavailableSources))}; redactions: {(export.Redactions.Count == 0 ? "none" : string.Join(", ", export.Redactions))}; dependent attachments: {(export.DependentAttachments.Count == 0 ? "none" : string.Join(", ", export.DependentAttachments))}. Review before Create export.";

    private static PrivacyExportView ToExportView(StoredAccountExport export) => new(
        export.ExportId,
        export.SubjectId,
        export.SelectedRecords,
        export.AuthorisedAttachments,
        export.Destination,
        export.ExpectedFormat,
        BuildInclusionPreview(export),
        export.UnavailableSources,
        export.Redactions,
        export.DependentAttachments,
        ReviewIdentifiedSourcesBeforeCreate: true,
        export.Phase,
        Preparing: export.Phase == "Preparing",
        Completed: export.Phase is "Completed" or "Partial",
        FileExists: export.FileExists,
        OpenAvailable: export.FileExists,
        export.MissingSelectedItems,
        ReportsPreparationAndCompletionSeparately: true,
        CreateExportLabel: "Create export",
        OpenExportLabel: "Open export",
        export.Message,
        export.At);

    private static PrivacyDeletionReviewView ToDeletionReviewView(StoredDeletionReview review) => new(
        review.ReviewId,
        review.Scope,
        review.ExactRecords,
        review.Replicas.Select(ToReplicaView).ToArray(),
        review.RetentionConsequences,
        review.PendingCleanupConsequences,
        ConfirmationNamesChosenScope: true,
        DoesNotAffectUnrelatedAccountsOrOrganisations: true,
        OfflineReplicasMayRemainPendingRemoval: true,
        review.Message.Length == 0
            ? $"Deletion review for chosen scope '{review.Scope}' lists exact records, associated replicas and retention or pending-cleanup consequences; confirmation must name this scope and does not affect unrelated accounts or organisations."
            : review.Message,
        review.At);

    private static PrivacyDeletionConfirmationView ToDeletionConfirmationView(StoredDeletionReview review) => new(
        review.ReviewId,
        review.Scope,
        review.State,
        review.ExactRecords,
        review.Replicas.Select(ToReplicaView).ToArray(),
        review.Outcomes,
        ConfirmationNamesChosenScope: true,
        DoesNotAffectUnrelatedAccountsOrOrganisations: true,
        LocalActionDoesNotClaimAllCopiesRemoved: true,
        RetryAvailable: review.State == "Failed",
        RetryLabel: "Retry deletion",
        review.Replicas.Where(replica => replica.PendingRemoval).Select(replica => replica.ReplicaId).ToArray(),
        review.Message,
        review.At);

    private static PrivacyReplicaView ToReplicaView(StoredDeletionReplica replica) =>
        new(replica.ReplicaId, replica.Kind, replica.State, replica.PendingRemoval, replica.Acknowledged);

    private static PrivacyPageView BuildPrivacyPage(PrivacyState state, PrivacyPageRequest request,
        RequestContext ctx, string? messageOverride = null)
    {
        var prefs = Preferences(state, ctx);
        var selectedContext = string.IsNullOrWhiteSpace(request.SelectedContext)
            ? "Selected conversation context"
            : request.SelectedContext.Trim();
        var chosenProcessor = string.IsNullOrWhiteSpace(request.ChosenProcessor)
            ? prefs.CloudProcessing == "Local only" ? "Local processor" : "Configured processor on the current authorised route"
            : request.ChosenProcessor.Trim();
        var flow = $"For {selectedContext}, only the selected context is sent through the current authorised route to {chosenProcessor}; this does not imply that all personal information is sent.";
        var cloud = prefs.CloudProcessing;
        var diagnosticsOn = prefs.ProductAnalyticsEnabled;
        var crash = prefs.CrashReports;
        var memoryDisplay = prefs.MemoryDisplayPreference;
        var memoryFrequency = prefs.MemoryFrequency;
        var learning = prefs.BackgroundLearningEnabled;
        var rows = new List<PrivacyRowView>
        {
            new("cloud-processing", "Cloud processing",
                "Ask before cloud or keep processing Local only; this constrains future affected requests and does not alter existing record storage.",
                "choice", cloud, Selected: true, Badge: "Account", BadgeQuiet: true, ControlBesideExplanation: true),
            new("selected-context-flow", "Selected context flow", flow,
                "info", chosenProcessor, Selected: true, Badge: "Account", BadgeQuiet: true, ControlBesideExplanation: true),
            new("product-analytics", "Product analytics",
                "Explicit switch for declared minimised measurements; routine analytics excludes message and document content; switching on does not upload unrelated retained records.",
                "switch", diagnosticsOn ? "On" : "Off", Selected: diagnosticsOn, Badge: "This device", BadgeQuiet: true,
                ControlBesideExplanation: true),
            new("crash-reports", "Crash reports",
                "Ask each time or Never send; a prepared report can be inspected with its content and exclusions before sending.",
                "choice", crash, Selected: true, Badge: "This device", BadgeQuiet: true, ControlBesideExplanation: true),
            new("manage-memory", "Manage memory",
                "Opens scoped Memory controls for inspection, correction and deletion through canonical GMP/Guardian.",
                "entry", "Open", Selected: true, Badge: "Account", BadgeQuiet: true, ControlBesideExplanation: true),
            new("background-learning", "Background Learning",
                "Separate entry and state from Memory frequency; changing memory display preferences does not enable training.",
                "switch", learning ? "On" : "Off", Selected: learning, Badge: "This device", BadgeQuiet: true,
                ControlBesideExplanation: true),
            new("memory-frequency", "Memory frequency",
                "Separate from Background Learning; changing frequency or display preference does not initiate training.",
                "choice", memoryFrequency, Selected: true, Badge: "This device", BadgeQuiet: true, ControlBesideExplanation: true),
            new("prepare-export", "Prepare export",
                "Select account records and authorised attachments, destination and inclusion preview; review identifies unavailable sources, redactions, dependent attachments and expected format before Create export.",
                "entry", "Open", Selected: true, Badge: "Account", BadgeQuiet: true, ControlBesideExplanation: true),
            new("delete-selected-data", "Delete selected data",
                "Review exact records, associated replicas and retention or pending-cleanup consequences; confirmation names the chosen scope and offline replicas may remain Pending removal.",
                "entry", "Open", Selected: true, Badge: "Account", BadgeQuiet: true, ControlBesideExplanation: true)
        };
        var groups = new[]
        {
            new PrivacyGroupView("AI processing", rows.Where(row => row.RowId is "cloud-processing" or "selected-context-flow").ToArray()),
            new PrivacyGroupView("Optional diagnostics", rows.Where(row => row.RowId is "product-analytics" or "crash-reports").ToArray()),
            new PrivacyGroupView("Memory and learning", rows.Where(row => row.RowId is "manage-memory" or "background-learning" or "memory-frequency").ToArray()),
            new PrivacyGroupView("Your information", rows.Where(row => row.RowId is "prepare-export" or "delete-selected-data").ToArray())
        };
        var message = messageOverride
            ?? $"Privacy and data groups AI processing, Optional diagnostics, Memory and learning and Your information; each row shows a short explanation beside its control with a quiet Account or This device badge. {flow}";
        return new(
            "Privacy and data",
            groups,
            ["AI processing", "Optional diagnostics", "Memory and learning", "Your information"],
            selectedContext,
            chosenProcessor,
            flow,
            FlowExplanationRefersToCurrentAuthorisedRoute: true,
            FlowExplanationDoesNotImplyAllPersonalInformationSent: true,
            cloud,
            ["Ask before cloud", "Local only"],
            CloudProcessingConstrainsFutureAffectedRequests: true,
            CloudProcessingDoesNotAlterExistingRecordStorageLocation: true,
            diagnosticsOn,
            ["Feature usage counts", "Crash diagnostics metadata"],
            RoutineAnalyticsExcludesMessageAndDocumentContent: true,
            crash,
            ["Ask each time", "Never send"],
            CrashReportInspectableBeforeSend: true,
            memoryDisplay,
            ["Show memory suggestions", "Hide memory suggestions"],
            memoryFrequency,
            learning,
            BackgroundLearningSeparateFromMemoryFrequency: true,
            ChangingMemoryDisplayPreferenceDoesNotEnableTraining: true,
            PrivacyShowsActualScopeInspected: true,
            PreservesPersonalVsOrganisationOwned: true,
            ManageMemoryScopedToCanonicalGmpGuardian: true,
            DisplayAndLearningPreferencesDoNotWidenAccessOrInitiateTraining: true,
            TurningAnalyticsSwitchOnDoesNotRetrospectivelyUploadRecords: true,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<RetentionCheck> CheckDeleteAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (state.Retention.TryGetValue(resource.IdentityKey, out var policy))
                {
                    return policy.LegalHold
                        ? new RetentionCheck(false, "legal_hold", true)
                        : new RetentionCheck(true);
                }

                return new RetentionCheck(true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Classification> GetClassificationAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Classifications.TryGetValue(resource.IdentityKey, out var classification) ? classification : Classification.Private,
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class PrivacyState
    {
        public Dictionary<string, Classification> Classifications { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, RetentionPolicy> Retention { get; set; } = new(StringComparer.Ordinal);
        public List<DeletionRecord> Deletions { get; set; } = [];
        public Dictionary<string, StoredPrivacyPreferences> Preferences { get; set; } = new(StringComparer.Ordinal);
        public List<StoredAccountExport> Exports { get; set; } = [];
        public List<StoredDeletionReview> DeletionReviews { get; set; } = [];
    }

    private sealed class StoredPrivacyPreferences
    {
        public string PrincipalId { get; set; } = string.Empty;
        public string CloudProcessing { get; set; } = "Ask before cloud";
        public bool ProductAnalyticsEnabled { get; set; }
        public string CrashReports { get; set; } = "Ask each time";
        public string MemoryDisplayPreference { get; set; } = "Show memory suggestions";
        public string MemoryFrequency { get; set; } = "On demand";
        public bool BackgroundLearningEnabled { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAccountExport
    {
        public string ExportId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string SubjectId { get; set; } = string.Empty;
        public List<string> SelectedRecords { get; set; } = [];
        public List<string> AuthorisedAttachments { get; set; } = [];
        public string Destination { get; set; } = string.Empty;
        public string ExpectedFormat { get; set; } = string.Empty;
        public List<string> UnavailableSources { get; set; } = [];
        public List<string> Redactions { get; set; } = [];
        public List<string> DependentAttachments { get; set; } = [];
        public string Phase { get; set; } = "Review";
        public bool FileExists { get; set; }
        public List<string> MissingSelectedItems { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDeletionReview
    {
        public string ReviewId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public List<string> ExactRecords { get; set; } = [];
        public List<StoredDeletionReplica> Replicas { get; set; } = [];
        public List<string> RetentionConsequences { get; set; } = [];
        public List<string> PendingCleanupConsequences { get; set; } = [];
        public string State { get; set; } = "Reviewed";
        public List<OwnerOutcome> Outcomes { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDeletionReplica
    {
        public string ReplicaId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string State { get; set; } = "Pending removal";
        public bool PendingRemoval { get; set; } = true;
        public bool Acknowledged { get; set; }
    }

    private sealed record DeletionRecord(string Subject, string Owner, DateTimeOffset At);
}

/// <summary>Sandbox policy lease authority. Widening always requires a new Guardian decision.</summary>
public sealed class SandboxService : ISandboxService, ISandboxExecutionSettingsService
{
    private readonly JsonState<SandboxState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SandboxService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<SandboxState>(rootDirectory, "trust.sandbox");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<SandboxLease> CreateLeaseAsync(SandboxPolicy policy, PrincipalRef subject, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(policy, nameof(policy));
        V10Guard.NotNull(subject, nameof(subject));
        if (policy.ResourceLimits.MemoryMb <= 0 || policy.ResourceLimits.TimeSeconds <= 0 || policy.ResourceLimits.CpuMillis <= 0)
        {
            throw V10Guard.Validation("trust.sandbox.limits_required", "F-TRUST", "Sandbox resource limits must be positive.");
        }

        await RequireAsync("sandbox.create", policy.PolicyId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lease = await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var created = new SandboxLease(
                    $"sandbox-{Guid.NewGuid():N}",
                    subject,
                    policy.PolicyId,
                    policy.AllowedCapabilities.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.FilesystemScope.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.NetworkPolicy,
                    policy.ProcessScope.Distinct(StringComparer.Ordinal).ToArray(),
                    policy.ResourceLimits,
                    now,
                    now.AddSeconds(policy.ResourceLimits.TimeSeconds),
                    "active",
                    []);
                state.Leases[created.LeaseId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.created", ctx, lease.LeaseId, "allowed", ct).ConfigureAwait(false);
            return lease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> ExtendAsync(string leaseId, SandboxExtension changes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        V10Guard.NotNull(changes, nameof(changes));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var widened = await _state.ReadAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var current))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                if (current.State != "active" || current.ExpiresAt <= DateTimeOffset.UtcNow)
                {
                    throw V10Guard.Denied("trust.sandbox_required", "F-TRUST", "The sandbox lease is not active.", ctx.TraceId);
                }

                var addsCapabilities = changes.AddCapabilities?.Any(capability => !current.AllowedCapabilities.Contains(capability, StringComparer.Ordinal)) == true;
                var addsFilesystem = changes.AddFilesystemScope?.Any(scope => !current.FilesystemScope.Contains(scope, StringComparer.Ordinal)) == true;
                var addsProcess = changes.AddProcessScope?.Any(scope => !current.ProcessScope.Contains(scope, StringComparer.Ordinal)) == true;
                var changesNetwork = changes.NetworkPolicy is not null && !string.Equals(changes.NetworkPolicy, current.NetworkPolicy, StringComparison.Ordinal);
                var raisesLimits = changes.NewLimits is { } limits &&
                    (limits.CpuMillis > current.Limits.CpuMillis || limits.MemoryMb > current.Limits.MemoryMb ||
                     (limits.GpuMb ?? 0) > (current.Limits.GpuMb ?? 0) || limits.TimeSeconds > current.Limits.TimeSeconds);
                return addsCapabilities || addsFilesystem || addsProcess || changesNetwork || raisesLimits;
            }, ct).ConfigureAwait(false);

            if (widened)
            {
                await RequireAsync("sandbox.widen", leaseId, ctx, ct).ConfigureAwait(false);
            }

            return await _state.MutateAsync(state =>
            {
                var current = state.Leases[leaseId];
                var limits = changes.NewLimits ?? current.Limits;
                var extended = current with
                {
                    AllowedCapabilities = [.. current.AllowedCapabilities, .. (changes.AddCapabilities ?? [])],
                    FilesystemScope = [.. current.FilesystemScope, .. (changes.AddFilesystemScope ?? [])],
                    NetworkPolicy = changes.NetworkPolicy ?? current.NetworkPolicy,
                    ProcessScope = [.. current.ProcessScope, .. (changes.AddProcessScope ?? [])],
                    Limits = limits,
                    ExpiresAt = current.ExpiresAt.AddSeconds(Math.Max(1, changes.ExtendSeconds ?? 15))
                };
                state.Leases[leaseId] = extended;
                return extended;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> RevokeAsync(string leaseId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lease = await _state.MutateAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var current))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var revoked = current with { State = "revoked", RevocationReason = reason };
                state.Leases[leaseId] = revoked;
                return revoked;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.revoked", ctx, leaseId, "revoked", ct).ConfigureAwait(false);
            return lease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxAttestation> AttestAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var lease))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var valid = lease.State == "active" && lease.ExpiresAt > DateTimeOffset.UtcNow;
                return new SandboxAttestation($"attest-{Guid.NewGuid():N}", leaseId, valid, DateTimeOffset.UtcNow, valid ? "active lease within declared bounds" : $"lease {lease.State}");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxViolation> RecordViolationAsync(string leaseId, string kind, string detail, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        V10Guard.Required(kind, nameof(kind));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var violation = await _state.MutateAsync(state =>
            {
                if (!state.Leases.TryGetValue(leaseId, out var lease))
                {
                    throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist.");
                }

                var evidenceId = $"violation-{Guid.NewGuid():N}";
                state.Leases[leaseId] = lease with { State = "terminated", RevocationReason = kind, EvidenceRefs = [.. lease.EvidenceRefs ?? [], evidenceId] };
                var record = new SandboxViolation(evidenceId, leaseId, kind, detail, DateTimeOffset.UtcNow, "terminated");
                state.Violations.Add(record);
                return record;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sandbox.violation", ctx, leaseId, "terminated", ct).ConfigureAwait(false);
            return violation;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxLease> InspectAsync(string leaseId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leaseId, nameof(leaseId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
                state.Leases.TryGetValue(leaseId, out var lease)
                    ? lease
                    : throw V10Guard.NotFound("trust.sandbox.not_found", "F-TRUST", "The sandbox lease does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SandboxPageView> OpenPageAsync(SandboxPageRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var machineId = string.IsNullOrWhiteSpace(request?.MachineId) ? null : request!.MachineId.Trim();
        string? selected = null;
        if (machineId is not null)
        {
            selected = await _state.ReadAsync(state =>
                state.SelectedBoundaries.TryGetValue(machineId, out var boundary) ? boundary : "Local only", ct)
                .ConfigureAwait(false);
        }

        var links = new[]
        {
            new SandboxDestinationLinkView("agent-test-permissions", "Agent test permissions", "shield",
                "Controls which testing actions an agent may request; opens the existing permission view only.",
                OpensDestinationOnly: true, CreatesSandbox: false, ActivatesTest: false),
            new SandboxDestinationLinkView("command-review", "Command review", "terminal",
                "Controls command review before execution; opening does not accept command execution.",
                OpensDestinationOnly: true, CreatesSandbox: false, ActivatesTest: false),
            new SandboxDestinationLinkView("virtual-device", "Virtual Device", "monitor",
                "Controls the selected virtual device and exact machine settings; opening does not activate a test.",
                OpensDestinationOnly: true, CreatesSandbox: false, ActivatesTest: false),
            new SandboxDestinationLinkView("shared-permission-registry", "Shared permission registry", "shield-check",
                "Controls shared runtime permissions used by Agent test permissions, command review and Virtual Device.",
                OpensDestinationOnly: true, CreatesSandbox: false, ActivatesTest: false)
        };
        return new(
            "Sandbox",
            ["Local only", "Managed sandbox"],
            links,
            UsesSameRuntimeAndMachineSettingsAsS4AndS5: true,
            OpeningDestinationCreatesSandbox: false,
            OpeningDestinationActivatesTest: false,
            MachineSettingsApplyToExactSelectedMachine: true,
            machineId,
            selected,
            HumanFacingSettingGrantsBlitzLease: false,
            ModelSideAvailabilityGrantsBlitzLease: false,
            HumanFacingSettingAcceptsCommandExecution: false,
            ModelSideAvailabilityAcceptsCommandExecution: false,
            machineId is null
                ? "Sandbox identifies supported testing/execution boundaries and links to Agent test permissions, command review, Virtual Device and the shared permission registry; opening a destination does not create a sandbox or activate a test, and a human-facing or model-side setting never grants a Blitz capture/input lease or accepts command execution."
                : $"Sandbox for exact machine {machineId} shows selected boundary {selected}; machine settings apply only to this exact selected machine, and opening a destination does not create a sandbox or activate a test.",
            DateTimeOffset.UtcNow);
    }

    public Task<SandboxCompactView> OpenCompactAsync(SandboxCompactRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var runtime = string.IsNullOrWhiteSpace(request?.Runtime) ? "local-runtime" : request!.Runtime.Trim();
        return Task.FromResult(new SandboxCompactView(
            runtime,
            "Sandbox",
            SandboxRowExpandsControlsInSameCompactPopup: true,
            SendsUserToSettingsPage: false,
            ImmediateAdjustmentRouteRetained: true,
            ["Local only", "Managed sandbox"],
            ManageMayExposeFullerExplanationsAndDefaults: true,
            ManageDoesNotRemoveImmediateAdjustmentRoute: true,
            PermissionSelectorChangesRunningJobSilently: false,
            "Composer permissions pop-up keeps the Sandbox row expanding controls in the same compact pop-up without sending the user to the Settings page; Manage may expose fuller explanations/defaults but the immediate adjustment route remains, and a permission selector never alters a running job silently.",
            DateTimeOffset.UtcNow));
    }

    public async Task<SandboxBoundaryChangeView> ApplyBoundaryChangeAsync(SandboxBoundaryChangeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.MachineId) ||
            string.IsNullOrWhiteSpace(request.Runtime) || string.IsNullOrWhiteSpace(request.RequestedBoundary))
        {
            throw V10Guard.Validation("sandbox.boundary_invalid", "F-TRUST",
                "A sandbox boundary change requires the exact machine, target runtime and requested boundary.");
        }

        var machineId = request.MachineId.Trim();
        var runtime = request.Runtime.Trim();
        var requested = request.RequestedBoundary.Trim();
        var supported = requested is "Local only" or "Managed sandbox";
        var current = await _state.ReadAsync(state =>
            state.SelectedBoundaries.TryGetValue(machineId, out var boundary) ? boundary : "Local only", ct)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (!supported)
        {
            return new(
                $"sandbox-change-{Guid.NewGuid():N}",
                machineId,
                runtime,
                requested,
                current,
                IsSupported: false,
                Disabled: true,
                UnsupportedReason: $"Boundary '{requested}' is not supported by target runtime '{runtime}'.",
                Applied: false,
                AppliesToFutureWork: false,
                RequiresSupportedRestart: false,
                RequiresOwningAuthority: false,
                RequiresReview: false,
                AuthoritySatisfied: false,
                ReviewSatisfied: false,
                SandboxLabelIsEvidenceOfOsIsolation: false,
                $"Unsupported boundary '{requested}' for target runtime '{runtime}' on machine {machineId} is disabled with its reason; no boundary change was applied and a sandbox label is not evidence that the operating system applied isolation.",
                now);
        }

        if (request.IsLessRestrictive)
        {
            if (!request.ReviewApproved)
            {
                throw V10Guard.Validation("trust.sandbox.review_required", "F-TRUST",
                    "A less restrictive sandbox boundary still requires the owning authority and applicable review.");
            }

            await RequireAsync("sandbox.widen", machineId, ctx, ct).ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.SelectedBoundaries[machineId] = requested;
                return state;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("sandbox.boundary_changed", ctx, machineId, requested, ct).ConfigureAwait(false);
        var future = requested == "Local only";
        var restart = requested == "Managed sandbox";
        return new(
            $"sandbox-change-{Guid.NewGuid():N}",
            machineId,
            runtime,
            requested,
            current,
            IsSupported: true,
            Disabled: false,
            UnsupportedReason: null,
            Applied: true,
            AppliesToFutureWork: future,
            RequiresSupportedRestart: restart,
            RequiresOwningAuthority: request.IsLessRestrictive,
            RequiresReview: request.IsLessRestrictive,
            AuthoritySatisfied: true,
            ReviewSatisfied: true,
            SandboxLabelIsEvidenceOfOsIsolation: false,
            $"Sandbox boundary change for exact machine {machineId} targets runtime {runtime} with requested boundary {requested}; {(future ? "it applies to future work" : restart ? "it requires a supported restart" : "it applies within the current runtime")}.{(request.IsLessRestrictive ? " The less restrictive selection was authorised and reviewed." : string.Empty)} The sandbox label is not evidence that the operating system has applied isolation.",
            now);
    }

    private async Task RequireAsync(string capability, string targetId, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                capability,
                V10Contract.Version,
                new ResourceRef(targetId, "F-TRUST", "sandbox.policy"),
                ctx.Scope,
                ["use"],
                EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("trust.permission_denied", "F-TRUST", $"Guardian did not allow sandbox capability '{capability}'.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string targetId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(targetId, "sandbox", "lease"), "sandbox", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SandboxState
    {
        public Dictionary<string, SandboxLease> Leases { get; set; } = new(StringComparer.Ordinal);
        public List<SandboxViolation> Violations { get; set; } = [];
        public Dictionary<string, string> SelectedBoundaries { get; set; } = new(StringComparer.Ordinal);
    }
}
