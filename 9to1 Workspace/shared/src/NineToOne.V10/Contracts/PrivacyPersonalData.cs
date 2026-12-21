namespace NineToOne.V10.Contracts;

/// <summary>Privacy and data page plus remote processing, diagnostics,
/// memory/learning entry points, account export and delete-selected-data
/// flows. Preferences never widen access, never retrospectively upload
/// unrelated retained records, and never claim more removal or retention than
/// the owning stores can verify.</summary>
public sealed record PrivacyPageRequest(
    string? SelectedContext = null,
    string? ChosenProcessor = null);

public sealed record PrivacyRowView(
    string RowId,
    string Label,
    string ShortExplanation,
    string ControlKind,
    string ControlValue,
    bool Selected,
    string Badge,
    bool BadgeQuiet,
    bool ControlBesideExplanation);

public sealed record PrivacyGroupView(
    string Name,
    IReadOnlyList<PrivacyRowView> Rows);

public sealed record PrivacyPageView(
    string Heading,
    IReadOnlyList<PrivacyGroupView> Groups,
    IReadOnlyList<string> GroupOrder,
    string SelectedContext,
    string ChosenProcessor,
    string FlowExplanation,
    bool FlowExplanationRefersToCurrentAuthorisedRoute,
    bool FlowExplanationDoesNotImplyAllPersonalInformationSent,
    string CloudProcessing,
    IReadOnlyList<string> CloudProcessingOptions,
    bool CloudProcessingConstrainsFutureAffectedRequests,
    bool CloudProcessingDoesNotAlterExistingRecordStorageLocation,
    bool ProductAnalyticsEnabled,
    IReadOnlyList<string> DeclaredMinimisedMeasurements,
    bool RoutineAnalyticsExcludesMessageAndDocumentContent,
    string CrashReports,
    IReadOnlyList<string> CrashReportsOptions,
    bool CrashReportInspectableBeforeSend,
    string MemoryDisplayPreference,
    IReadOnlyList<string> MemoryDisplayOptions,
    string MemoryFrequency,
    bool BackgroundLearningEnabled,
    bool BackgroundLearningSeparateFromMemoryFrequency,
    bool ChangingMemoryDisplayPreferenceDoesNotEnableTraining,
    bool PrivacyShowsActualScopeInspected,
    bool PreservesPersonalVsOrganisationOwned,
    bool ManageMemoryScopedToCanonicalGmpGuardian,
    bool DisplayAndLearningPreferencesDoNotWidenAccessOrInitiateTraining,
    bool TurningAnalyticsSwitchOnDoesNotRetrospectivelyUploadRecords,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyProcessorsRequest(
    string? ProviderId = null);

public sealed record PrivacyProcessorView(
    string ProcessorId,
    string Purpose,
    IReadOnlyList<string> PermittedDataCategories,
    string ProcessingLocation,
    string KnownRetention,
    bool InformationUnknown,
    IReadOnlyList<string> UnknownFields);

public sealed record PrivacyProcessorsView(
    IReadOnlyList<PrivacyProcessorView> Processors,
    bool MissingProviderInformationRemainsUnknown,
    bool DoesNotAssumeGuarantees,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyCloudProcessingRequest(
    string Choice);

public sealed record PrivacyDiagnosticsRequest(
    bool ProductAnalyticsEnabled,
    string CrashReportsChoice);

public sealed record PrivacyCrashReportRequest(
    string? Details = null);

public sealed record PrivacyCrashReportView(
    string ReportId,
    string Content,
    IReadOnlyList<string> Exclusions,
    bool InspectableBeforeSend,
    string SendLabel,
    string DiscardLabel,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyMemoryDisplayRequest(
    string Preference);

public sealed record PrivacyMemoryFrequencyRequest(
    string Frequency);

public sealed record PrivacyLearningRequest(
    bool BackgroundLearningEnabled);

public sealed record PrivacyMemoryScopeRequest(
    string Scope);

public sealed record PrivacyMemoryEntryView(
    string ActualScopeInspected,
    bool InspectionAvailable,
    bool CorrectionAvailable,
    bool DeletionAvailable,
    bool ScopedToCanonicalGmpGuardian,
    bool PreservesPersonalVsOrganisationOwned,
    bool DisplayAndLearningPreferencesDoNotWidenAccess,
    bool DoesNotInitiateTraining,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyExportPrepareRequest(
    string SubjectId,
    IReadOnlyList<string> SelectedRecords,
    IReadOnlyList<string> AuthorisedAttachments,
    string Destination,
    string ExpectedFormat,
    IReadOnlyList<string>? UnavailableSources = null,
    IReadOnlyList<string>? Redactions = null,
    IReadOnlyList<string>? DependentAttachments = null);

public sealed record PrivacyExportView(
    string ExportId,
    string SubjectId,
    IReadOnlyList<string> SelectedRecords,
    IReadOnlyList<string> AuthorisedAttachments,
    string Destination,
    string ExpectedFormat,
    string InclusionPreview,
    IReadOnlyList<string> UnavailableSources,
    IReadOnlyList<string> Redactions,
    IReadOnlyList<string> DependentAttachments,
    bool ReviewIdentifiedSourcesBeforeCreate,
    string Phase,
    bool Preparing,
    bool Completed,
    bool FileExists,
    bool OpenAvailable,
    IReadOnlyList<string> MissingSelectedItems,
    bool ReportsPreparationAndCompletionSeparately,
    string CreateExportLabel,
    string OpenExportLabel,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyExportCompleteRequest(
    string ExportId,
    bool FileExists,
    IReadOnlyList<string>? MissingSelectedItems = null);

public sealed record PrivacyDeletionReviewRequest(
    string Scope,
    IReadOnlyList<string> SelectedRecords,
    IReadOnlyList<string> AssociatedReplicas,
    IReadOnlyList<string>? RetentionConsequences = null,
    IReadOnlyList<string>? PendingCleanupConsequences = null);

public sealed record PrivacyReplicaView(
    string ReplicaId,
    string Kind,
    string State,
    bool PendingRemoval,
    bool Acknowledged);

public sealed record PrivacyDeletionReviewView(
    string ReviewId,
    string Scope,
    IReadOnlyList<string> ExactRecords,
    IReadOnlyList<PrivacyReplicaView> AssociatedReplicas,
    IReadOnlyList<string> RetentionConsequences,
    IReadOnlyList<string> PendingCleanupConsequences,
    bool ConfirmationNamesChosenScope,
    bool DoesNotAffectUnrelatedAccountsOrOrganisations,
    bool OfflineReplicasMayRemainPendingRemoval,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyDeletionConfirmRequest(
    string ReviewId,
    string ConfirmedScope,
    bool LocalDeletionSucceeded,
    string? FailureReason = null);

public sealed record PrivacyDeletionConfirmationView(
    string ReviewId,
    string Scope,
    string State,
    IReadOnlyList<string> ExactRecords,
    IReadOnlyList<PrivacyReplicaView> Replicas,
    IReadOnlyList<OwnerOutcome> AttributableOutcomes,
    bool ConfirmationNamesChosenScope,
    bool DoesNotAffectUnrelatedAccountsOrOrganisations,
    bool LocalActionDoesNotClaimAllCopiesRemoved,
    bool RetryAvailable,
    string RetryLabel,
    IReadOnlyList<string> OfflineReplicasPendingRemoval,
    string Message,
    DateTimeOffset At);

public sealed record PrivacyReplicaAckRequest(
    string ReviewId,
    string ReplicaId);

public interface IPrivacyPersonalDataService
{
    Task<PrivacyPageView> OpenPageAsync(PrivacyPageRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyProcessorsView> OpenProcessorsAsync(PrivacyProcessorsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyPageView> SaveCloudProcessingAsync(PrivacyCloudProcessingRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyPageView> SaveDiagnosticsAsync(PrivacyDiagnosticsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyCrashReportView> PrepareCrashReportAsync(PrivacyCrashReportRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyPageView> SaveMemoryDisplayPreferenceAsync(PrivacyMemoryDisplayRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyPageView> SaveMemoryFrequencyAsync(PrivacyMemoryFrequencyRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyPageView> SaveBackgroundLearningAsync(PrivacyLearningRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyMemoryEntryView> OpenMemoryEntryAsync(PrivacyMemoryScopeRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyExportView> PrepareExportAsync(PrivacyExportPrepareRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyExportView> CreateExportAsync(string exportId, RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyExportView> CompleteExportAsync(PrivacyExportCompleteRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<PrivacyExportView> OpenExportAsync(string exportId, RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyDeletionReviewView> ReviewDeletionAsync(PrivacyDeletionReviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyDeletionConfirmationView> ConfirmDeletionAsync(PrivacyDeletionConfirmRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<PrivacyDeletionConfirmationView> AcknowledgeReplicaAsync(PrivacyReplicaAckRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
