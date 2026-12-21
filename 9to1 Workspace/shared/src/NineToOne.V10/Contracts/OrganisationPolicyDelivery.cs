namespace NineToOne.V10.Contracts;

/// <summary>Policy preview, publication/delivery, rollback/recovery and
/// organisation features/required-package views over the canonical
/// Organisation Admin policy store.</summary>
public sealed record OrganisationPolicyTargetInput(
    string TargetId,
    bool Online = true,
    int LastAcknowledgedRevision = 0);

public sealed record OrganisationPolicyPreviewView(
    string OrganisationId,
    string PolicyId,
    string Title,
    int Revision,
    string State,
    bool TitleRevisionStateAtTop,
    string AppliesTo,
    IReadOnlyList<string> EffectiveModelAppChoices,
    IReadOnlyList<string> RequiredActions,
    string ConnectorReadiness,
    IReadOnlyList<string> PackageDependencies,
    string ApprovalConstraints,
    string DeviceEnforcementSummary,
    bool CheckIconUsed,
    bool LockIconUsed,
    bool IntegrationIconUsed,
    string ReviewAffectedPeopleLabel,
    AssumptionActionView ReviewAffectedPeopleAction,
    IReadOnlyList<string> AffectedPeople,
    IReadOnlyList<string> Exceptions,
    bool ReviewAffectedPeopleOpensExactTargetListAndExceptions,
    bool IllustrativeDataNotFixedRequirements,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyPublishRequest(
    string OrganisationId,
    string PolicyId,
    int ValidatedRevision,
    bool Confirmed = true,
    IReadOnlyDictionary<string, string>? TargetErrors = null);

public sealed record PolicyTargetDeliveryView(
    string TargetId,
    bool Online,
    bool Delivered,
    bool Enforced,
    string State,
    int LastAcknowledgedRevision,
    bool Pending,
    bool CompliantClaimed,
    string? AttributableErrorDetail,
    bool RetryAvailable,
    string? RepairLabel);

public sealed record OrganisationPolicyPublishReviewView(
    string OrganisationId,
    string PolicyId,
    int Revision,
    string State,
    IReadOnlyList<string> TargetSet,
    bool ValidatedRevisionReviewed,
    bool TargetSetReviewed,
    bool ReviewBeforeConfirmation,
    bool CanPublish,
    string ConfirmPublishLabel,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyPublishResultView(
    string OrganisationId,
    string PolicyId,
    int PublishedRevision,
    string State,
    IReadOnlyList<PolicyTargetDeliveryView> Targets,
    bool PublicationCreatedDistinctOrganisationPolicyState,
    bool ServerPublicationOnly,
    bool OfflineEndpointCalledCompliant,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyRollbackRequest(
    string OrganisationId,
    string PolicyId,
    int PriorRevision,
    bool Confirmed = true);

public sealed record OrganisationPolicyRollbackPreviewView(
    string OrganisationId,
    string PolicyId,
    int CurrentRevision,
    int PriorRevision,
    IReadOnlyList<string> ChangedEffectiveValues,
    bool PreviewBeforeValidationAndPublication,
    bool RequiresValidationAndPublication,
    bool Supported,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationPolicyRetryRequest(
    string OrganisationId,
    string PolicyId,
    string TargetId);

public sealed record OrganisationPolicyRetryResultView(
    string OrganisationId,
    string PolicyId,
    string TargetId,
    string TargetState,
    bool Delivered,
    bool Enforced,
    string? AttributableErrorDetail,
    bool RetryAvailable,
    bool OtherTargetsUnchanged,
    bool ReplayedUnrelatedAdministrativeEffects,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationFeatureChoiceInput(
    string ChoiceId,
    string Label,
    string Surface,
    bool ModelSelection,
    string IndependentlyReviewableState = "Runtime and future catalogue authority");

public sealed record OrganisationRequiredPackageInput(
    string PackageId,
    string Name,
    string Origin,
    string Version,
    string Integrity,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> RequestedScopes,
    bool Required = true,
    string PackageValidationState = "Valid",
    string TargetPermissionState = "Review independently");

public sealed record OrganisationFeatureChoiceView(
    string ChoiceId,
    string Label,
    string Surface,
    bool ModelSelection,
    bool ModelSelectionRefersToExistingRuntimeAndFutureCatalogue,
    bool AddsNewModelRequirement,
    string IndependentlyReviewableState);

public sealed record OrganisationRequiredPackageView(
    string PackageId,
    string Name,
    string Origin,
    string Version,
    string Integrity,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> RequestedScopes,
    bool RequiredLabel,
    bool RequiredLabelBypassesPackageValidation,
    bool RequiredLabelBypassesTargetPermission,
    string PackageValidationState,
    string TargetPermissionState);

public sealed record OrganisationFeaturesRequest(
    string OrganisationId,
    string Surface = "Models, apps & features");

public sealed record OrganisationFeaturesView(
    string OrganisationId,
    string Surface,
    IReadOnlyList<OrganisationFeatureChoiceView> AllowedChoices,
    IReadOnlyList<OrganisationRequiredPackageView> RequiredPackages,
    string ConnectorConfiguration,
    string RegisteredActionAvailability,
    string PackageIntegrity,
    string ExactEffectPermission,
    bool IndependentlyReviewableMipGuardianStates,
    string Message,
    DateTimeOffset At);

public interface IOrganisationPolicyDeliveryService
{
    Task<OrganisationPolicyPreviewView> OpenPolicyPreviewAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyPublishReviewView> ReviewPublishPolicyAsync(OrganisationPolicyRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyPublishResultView> PublishPolicyAsync(OrganisationPolicyPublishRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyRollbackPreviewView> PreviewPolicyRollbackAsync(
        OrganisationPolicyRollbackRequest request, RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyDetailView> RollbackPolicyAsync(OrganisationPolicyRollbackRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationPolicyRetryResultView> RetryPolicyDeliveryAsync(OrganisationPolicyRetryRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationFeaturesView> OpenFeaturesAsync(OrganisationFeaturesRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
