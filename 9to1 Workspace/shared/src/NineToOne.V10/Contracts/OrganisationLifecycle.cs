namespace NineToOne.V10.Contracts;

/// <summary>Organisation jobs, audit and lifecycle over the canonical
/// Organisation Admin store: bulk job review/run/cancel, audit list/detail/
/// export, configuration export/import and ownership transfer/closure
/// previews.</summary>
public sealed record OrganisationLifecycleStartRequest(
    string OrganisationId,
    IReadOnlyList<string> Assets,
    IReadOnlyList<string> Schedules,
    IReadOnlyList<string> RetainedRecords,
    IReadOnlyList<string> ActiveJobs,
    string ActorDelegationLimit = "team");

public sealed record OrganisationBulkJobTargetInput(
    string TargetId,
    bool Eligible = true,
    string? IneligibleReason = null,
    string Outcome = "Completed",
    string? Detail = null,
    bool EffectCommitted = true);

public sealed record OrganisationBulkJobRequest(
    string OrganisationId,
    string Action,
    string RequestedChange,
    string PolicyRevision,
    IReadOnlyList<OrganisationBulkJobTargetInput> Targets);

public sealed record BulkJobTargetEligibilityView(
    string TargetId,
    bool Eligible,
    string? Reason);

public sealed record OrganisationBulkJobReviewView(
    string OrganisationId,
    string Action,
    string RequestedChange,
    string PolicyRevision,
    IReadOnlyList<BulkJobTargetEligibilityView> Targets,
    int SelectedTargetCount,
    int EligibleCount,
    int IneligibleCount,
    bool PerTargetEligibilityBeforeConfirmation,
    bool PolicyRevisionShown,
    string ConfirmLabel,
    string Message,
    DateTimeOffset At);

public sealed record BulkJobItemView(
    string TargetId,
    string State,
    string Detail,
    bool EffectCommitted);

public sealed record OrganisationBulkJobStatusView(
    string OrganisationId,
    string JobId,
    string Action,
    string RequestedChange,
    string PolicyRevision,
    string State,
    IReadOnlyList<BulkJobItemView> Items,
    int AcceptedCount,
    int ApplyingCount,
    int CompletedCount,
    int FailedCount,
    int SkippedCount,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationBulkJobCancelRequest(
    string OrganisationId,
    string JobId);

public sealed record OrganisationBulkJobCancelView(
    string OrganisationId,
    string JobId,
    string State,
    IReadOnlyList<string> CancellableUnstartedTargets,
    IReadOnlyList<string> ItemsInProgress,
    IReadOnlyList<string> AlreadyCommittedTargets,
    bool ExplainsWhichUnstartedItemsCanStop,
    bool ClaimsToReverseCommittedEffects,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationAuditRecordRequest(
    string OrganisationId,
    string EventId,
    DateTimeOffset Time,
    string Actor,
    string? DelegatedActor,
    string Target,
    string Action,
    string Outcome,
    string Revision,
    string RedactedBefore,
    string RedactedAfter,
    bool AuditVisibilityGrantsMessageAccess = false,
    bool AuditVisibilityGrantsDocumentBodyAccess = false);

public sealed record OrganisationAuditRequest(
    string OrganisationId,
    string? TimeFilter = null,
    string? ActorFilter = null,
    string? TargetFilter = null,
    string? ActionFilter = null,
    string? OutcomeFilter = null);

public sealed record AuditListEntryView(
    string EventId,
    DateTimeOffset Time,
    string Actor,
    string? DelegatedActor,
    string ActorOrDelegatedActor,
    string Target,
    string Action,
    string Outcome,
    string DetailsActionLabel,
    AssumptionActionView DetailsAction,
    bool AccessibleDetailsAction);

public sealed record OrganisationAuditListView(
    string OrganisationId,
    IReadOnlyList<string> Columns,
    IReadOnlyList<AuditListEntryView> Entries,
    string? TimeFilter,
    string? ActorFilter,
    string? TargetFilter,
    string? ActionFilter,
    string? OutcomeFilter,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationAuditDetailRequest(
    string OrganisationId,
    string EventId);

public sealed record OrganisationAuditDetailView(
    string OrganisationId,
    string EventId,
    string Revision,
    string RedactedBefore,
    string RedactedAfter,
    bool PreservesRelevantRevisionAndRedactedBeforeAfter,
    bool AuditVisibilityGrantsMessageBodyAccess,
    bool AuditVisibilityGrantsDocumentBodyAccess,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationAuditExportRequest(
    string OrganisationId,
    string? TimeFilter = null,
    string? ActorFilter = null,
    string? TargetFilter = null,
    string? ActionFilter = null,
    string? OutcomeFilter = null);

public sealed record OrganisationAuditExportView(
    string OrganisationId,
    IReadOnlyList<string> AppliedFilters,
    IReadOnlyList<string> IncludedFields,
    bool UsesSelectedFilters,
    bool ReviewOfIncludedFieldsBeforeExport,
    int EntryCount,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationConfigExportRequest(
    string OrganisationId,
    IReadOnlyList<string> Categories,
    string PermissionScope,
    IReadOnlyList<string>? OmittedRecords = null,
    IReadOnlyList<string>? WithheldRecords = null);

public sealed record OrganisationConfigExportView(
    string OrganisationId,
    string ExportId,
    IReadOnlyList<string> IncludedCategories,
    string PermissionScope,
    bool IdentifiesCategoriesAndScopeBeforeJob,
    bool BoundedJob,
    string State,
    IReadOnlyList<string> OmittedRecords,
    IReadOnlyList<string> WithheldRecords,
    bool ReportsCompletionAndOmittedOrWithheldRecords,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationConfigImportRequest(
    string OrganisationId,
    string Version,
    IReadOnlyList<string> Dependencies,
    string TargetOrganisationId,
    string ActorDelegationLimit,
    string RequestedDelegation,
    IReadOnlyList<string> Changes,
    bool OverwritesPersonalSettings = false);

public sealed record OrganisationConfigImportPreviewView(
    string OrganisationId,
    string Version,
    bool VersionValidated,
    IReadOnlyList<string> Dependencies,
    bool DependenciesValidated,
    string TargetOrganisationId,
    bool TargetOrganisationValidated,
    IReadOnlyList<string> PreviewedChanges,
    bool DelegationWithinActorBoundary,
    bool CannotBypassActorDelegationLimit,
    bool CannotOverwritePersonalSettings,
    bool PreviewBeforeApply,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationConfigImportResultView(
    string OrganisationId,
    string Version,
    string TargetOrganisationId,
    bool Applied,
    bool VersionValidated,
    bool DependenciesValidated,
    bool TargetOrganisationValidated,
    bool PreviewedChanges,
    bool ActorDelegationRespected,
    bool PersonalSettingsOverwritten,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationOwnershipTransferRequest(
    string OrganisationId,
    string RecipientPrincipalId);

public sealed record OrganisationOwnershipTransferView(
    string OrganisationId,
    string TransferId,
    string RecipientPrincipalId,
    string State,
    bool PendingRecipientAcceptance,
    bool RequiresRecipientAcceptanceUnderOrganisationRules,
    bool DoesNotDiscloseProtectedObjectContent,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationOwnershipAcceptRequest(
    string OrganisationId,
    string TransferId,
    string AcceptingPrincipalId);

public sealed record OrganisationClosureRequest(
    string OrganisationId,
    string Operation);

public sealed record OrganisationClosurePreviewView(
    string OrganisationId,
    string Operation,
    IReadOnlyList<string> SupportedOperations,
    bool SeparateOperations,
    bool PreviewBeforeCommit,
    IReadOnlyList<string> Assets,
    IReadOnlyList<string> Schedules,
    IReadOnlyList<string> RetainedRecords,
    IReadOnlyList<string> ActiveJobs,
    bool DeletingOrganisationDeletesMemberPersonalAccounts,
    bool RecoveryRecreatesRevokedExternalAccessWithoutRevalidation,
    bool DoesNotDiscloseProtectedObjectContent,
    bool DoesNotRestoreRevokedPermissions,
    string Message,
    DateTimeOffset At);

public interface IOrganisationLifecycleService
{
    Task<OrganisationLifecycleStateView> StartAsync(OrganisationLifecycleStartRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationBulkJobReviewView> ReviewBulkJobAsync(OrganisationBulkJobRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationBulkJobStatusView> RunBulkJobAsync(OrganisationBulkJobRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationBulkJobCancelView> CancelBulkJobAsync(OrganisationBulkJobCancelRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAuditDetailView> RecordAuditAsync(OrganisationAuditRecordRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAuditListView> OpenAuditAsync(OrganisationAuditRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAuditDetailView> OpenAuditDetailAsync(OrganisationAuditDetailRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAuditExportView> ExportAuditAsync(OrganisationAuditExportRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationConfigExportView> ExportConfigurationAsync(OrganisationConfigExportRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationConfigImportPreviewView> PreviewImportAsync(OrganisationConfigImportRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationConfigImportResultView> ApplyImportAsync(OrganisationConfigImportRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationOwnershipTransferView> RequestOwnershipTransferAsync(
        OrganisationOwnershipTransferRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationOwnershipTransferView> AcceptOwnershipTransferAsync(
        OrganisationOwnershipAcceptRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationClosurePreviewView> PreviewClosureAsync(OrganisationClosureRequest request,
        RequestContext ctx, CancellationToken ct = default);
}

public sealed record OrganisationLifecycleStateView(
    string OrganisationId,
    string PrincipalId,
    IReadOnlyList<string> Assets,
    IReadOnlyList<string> Schedules,
    IReadOnlyList<string> RetainedRecords,
    IReadOnlyList<string> ActiveJobs,
    string ActorDelegationLimit,
    string Message,
    DateTimeOffset At);
