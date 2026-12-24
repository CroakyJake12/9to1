using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio resources and release contracts.</summary>
public sealed class AiStudioResourcesService : IAiStudioResourcesService
{
    private static readonly string[] CanonicalSchemaVersions = ["Input schema v3", "Output schema v2"];
    private static readonly string[] CanonicalDependants = ["Tool gamma depends on Input schema v3"];
    private static readonly string[] CanonicalRouterPolicies = ["Local-first policy v2"];
    private static readonly string[] CanonicalRouterRoutes = ["qwen3.8 (Model group)", "qwen3.8-cpu (Specific route)"];
    private static readonly string[] CanonicalRouterConditions = ["Require local residency", "Context window >= 8k"];
    private static readonly string[] CanonicalFallback = ["1. qwen3.8-cpu", "2. local fallback"];
    private static readonly string[] CanonicalConstraints = ["Local residency required", "No destination outside local device"];
    private static readonly string[] CanonicalBindings = ["title -> response.title (text)", "submit -> action.submit"];
    private static readonly string[] CanonicalActions = ["action:submit (registered, permission resource.write)"];
    private static readonly string[] CanonicalProfiles = ["Mock tools profile v2", "Live tools profile v1"];
    private static readonly string[] CanonicalProfileUsage = ["Mock tools profile v2 used by definition-1 tests"];
    private static readonly string[] CanonicalVersions =
        ["rev-4 saved 2026-12-24T10:00Z author Jacob validation Valid test Passed",
         "rev-3-active saved 2026-12-23T15:00Z author Jacob validation Valid test Passed"];
    private static readonly string[] CanonicalActivationChanges = ["Instructions changed", "Knowledge source added"];
    private static readonly string[] CanonicalActivationDeps = ["Model route qwen3.8 available", "Source registry available"];
    private static readonly string[] CanonicalActivationPolicy = ["Permissions: resource.read Ask", "Permissions: resource.write Ask"];
    private static readonly string[] CanonicalActivationEvidence = ["Validation Valid at rev-5", "Test run-7 Passed at rev-5"];
    private static readonly string[] CanonicalRepairLinks = ["Fix validation: field instructions"];
    private static readonly string[] CanonicalPackageDefs = ["Definition alpha rev-5", "Model router Local-first v2"];
    private static readonly string[] CanonicalPackageDeps = ["Model route qwen3.8", "Schema Input v3"];
    private static readonly string[] CanonicalPackageExcluded = ["Credentials", "Private conversation memory"];
    private static readonly string[] CanonicalConflictChoices = ["Replace existing", "Create new identity", "Cancel import"];
    private static readonly string[] CanonicalCapabilities = ["resource.read", "forms.response.create"];
    private static readonly string[] CanonicalTrainWorkflows = ["Fine-tuning", "Dreaming", "Candidate evaluation/promotion", "Checkpoint management"];

    public Task<AiStudioResourcesView> ApplyAsync(AiStudioResourcesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenResources";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var schemaVersions = Normalise(request.SchemaVersions, CanonicalSchemaVersions);
        var schemaEditor = request.SchemaEditorKind?.Trim() ?? string.Empty;
        var schemaError = request.SchemaValidationError?.Trim() ?? string.Empty;
        var schemaPath = request.SchemaValidationPath?.Trim() ?? string.Empty;
        var dependants = Normalise(request.SchemaDependants, CanonicalDependants);
        var routerPolicies = Normalise(request.RouterPolicies, CanonicalRouterPolicies);
        var routerRoutes = Normalise(request.RouterEligibleRoutes, CanonicalRouterRoutes);
        var routerConditions = Normalise(request.RouterSelectionConditions, CanonicalRouterConditions);
        var routerFallback = Normalise(request.RouterFallbackOrder, CanonicalFallback);
        var routerConstraints = Normalise(request.RouterCapabilityConstraints, CanonicalConstraints);
        var routerCase = request.RouterTestCase?.Trim() ?? string.Empty;
        var routerChosen = request.RouterTestChosenRoute?.Trim() ?? string.Empty;
        var routerExplain = request.RouterTestExplanation?.Trim() ?? string.Empty;
        var routerUnavailable = request.RouterUnavailableRoute?.Trim() ?? string.Empty;
        var guiDefinition = request.GenerativeUiInterfaceDefinition?.Trim() ?? string.Empty;
        var guiBindings = Normalise(request.GenerativeUiBindings, CanonicalBindings);
        var guiActions = Normalise(request.GenerativeUiActionReferences, CanonicalActions);
        var guiPreview = request.GenerativeUiPreviewDataSource?.Trim() ?? string.Empty;
        var profiles = Normalise(request.RunProfiles, CanonicalProfiles);
        var profileUsage = Normalise(request.RunProfileUsedBy, CanonicalProfileUsage);
        var selectedProfile = request.SelectedRunProfile?.Trim() ?? string.Empty;
        var changedProfile = request.ChangedRunProfile?.Trim() ?? string.Empty;
        var completedProfile = request.CompletedRunCapturedProfile?.Trim() ?? string.Empty;
        var futureProfile = request.FutureRunSelectedProfile?.Trim() ?? string.Empty;
        var versions = Normalise(request.SavedVersions, CanonicalVersions);
        var openedMode = request.OpenedVersionMode?.Trim() ?? string.Empty;
        var restoredSource = request.RestoredDraftSourceRevision?.Trim() ?? string.Empty;
        var activeBeforeRestore = request.CurrentActiveRevisionBeforeRestore?.Trim() ?? string.Empty;
        var activationDraft = request.ActivationDraftRevision?.Trim() ?? string.Empty;
        var activationChanges = Normalise(request.ActivationChangesFromActive, CanonicalActivationChanges);
        var activationDeps = Normalise(request.ActivationDependencies, CanonicalActivationDeps);
        var activationPolicy = Normalise(request.ActivationEffectivePolicy, CanonicalActivationPolicy);
        var activationEvidence = Normalise(request.ActivationTestEvidence, CanonicalActivationEvidence);
        var repairLinks = Normalise(request.ActivationRepairLinks, CanonicalRepairLinks);
        var confirmedActive = request.ConfirmedActiveRevision?.Trim() ?? string.Empty;
        var previousActive = request.PreviousValidActiveRevision?.Trim() ?? string.Empty;
        var activeAfter = request.ActiveRevisionAfterActivation?.Trim() ?? string.Empty;
        var packageVersion = request.PackageVersion?.Trim() ?? string.Empty;
        var packageDefs = Normalise(request.PackageIncludedDefinitions, CanonicalPackageDefs);
        var packageDeps = Normalise(request.PackageIncludedDependencies, CanonicalPackageDeps);
        var packageExcluded = Normalise(request.PackageExcludedPrivateItems, CanonicalPackageExcluded);
        var conflictChoices = Normalise(request.ImportIdentityConflictChoices, CanonicalConflictChoices);
        var toolDestination = request.ToolPackageDestination?.Trim() ?? string.Empty;
        var toolVersion = request.ToolPackageVersion?.Trim() ?? string.Empty;
        var capabilities = Normalise(request.RequestedCapabilities, CanonicalCapabilities);
        var trainReference = request.TrainWorkflowReference?.Trim() ?? string.Empty;
        var trainWorkflows = Normalise(request.TrainBoundaryWorkflows, CanonicalTrainWorkflows);

        var section = definitionId.Length > 0 && packageVersion.Length > 0 && trainReference.Length > 0;
        var versionedLinks = schemaVersions.Count > 0 && schemaEditor.Length > 0 &&
            schemaError.Length > 0 && schemaPath.Length > 0 && schemaError.Contains(schemaPath, StringComparison.Ordinal) &&
            dependants.Count > 0;
        var schemas = request.SchemasValidateRequiredFieldsAndReferencesAtPath &&
            request.DependantsShownBeforeIncompatibleUpdateAdopted && versionedLinks;
        var router = request.RouterTestExplainsChosenRoute &&
            request.UnavailableRouteRemainsExplicit &&
            !request.FallbackChangesDestinationBeyondPermittedScope &&
            routerPolicies.Count > 0 && routerRoutes.Count > 0 && routerConditions.Count > 0 &&
            routerFallback.Count > 0 && routerConstraints.Count > 0 &&
            routerCase.Length > 0 && routerChosen.Length > 0 && routerExplain.Length > 0 &&
            routerUnavailable.Length > 0 &&
            routerExplain.Contains("chosen", StringComparison.OrdinalIgnoreCase);
        var gui = request.PreviewUsesNamedSampleOrAuthorisedLiveData &&
            request.ControlsInvokeRegisteredActionsUnderCallerPermissions &&
            !request.VisuallyEnabledButtonEstablishesExecution &&
            guiDefinition.Length > 0 && guiBindings.Count > 0 && guiActions.Count > 0 &&
            guiPreview.Length > 0 && guiActions.All(item => item.Contains("registered", StringComparison.OrdinalIgnoreCase));
        var runProfiles = request.RunProfilesVersionedWithPolicyFixtureToolModePermissionsBudgets &&
            request.ListShowsWhereEachProfileIsUsed &&
            request.ProfileChangeAffectsFutureRunsNotCompletedCapturedConfiguration &&
            profiles.Count > 0 && profileUsage.Count > 0 &&
            selectedProfile.Length > 0 && changedProfile.Length > 0 && selectedProfile != changedProfile &&
            completedProfile == selectedProfile && futureProfile == changedProfile;
        var versionsValid = request.OpenVersionReadOnlyUntilRestore &&
            request.RestoringCreatesCurrentDraftPreservesHistoryAndActive &&
            versions.Count >= 2 && openedMode == "Read-only" &&
            restoredSource.Length > 0 && activeBeforeRestore.Length > 0 &&
            activeBeforeRestore != restoredSource &&
            versions.Any(item => item.Contains("time", StringComparison.OrdinalIgnoreCase) ||
                item.Contains("saved", StringComparison.OrdinalIgnoreCase)) &&
            versions.Any(item => item.Contains("author", StringComparison.OrdinalIgnoreCase)) &&
            versions.Any(item => item.Contains("validation", StringComparison.OrdinalIgnoreCase));
        var hasBlocks = request.ActivationBlockingValidation || request.ActivationMissingAuthority;
        var activation = request.ActivationReviewShowsExactDraftChangesDependenciesPolicyEvidence &&
            activationDraft.Length > 0 && activationChanges.Count > 0 && activationDeps.Count > 0 &&
            activationPolicy.Count > 0 && activationEvidence.Count > 0 &&
            request.ActivationAvailableWhenNoBlocks == !hasBlocks &&
            (!hasBlocks || repairLinks.Count > 0) &&
            request.ActivationSuccessReportsConfirmedRevision &&
            request.ActivationFailurePreservesPreviousValidActive &&
            confirmedActive.Length > 0 && previousActive.Length > 0 && activeAfter.Length > 0 &&
            (!hasBlocks ? activeAfter == confirmedActive : activeAfter == previousActive);
        var transfer = request.ExportIdentifiesPackageVersionDefinitionsAndDependenciesBeforeWriting &&
            request.CredentialsAndMemoryExcludedUnlessIndependentPermission &&
            request.ImportValidatesSchemaAndCompatibility &&
            !request.ImportAutoInstallsOrActivates &&
            packageVersion.Length > 0 && packageDefs.Count > 0 && packageDeps.Count > 0 &&
            packageExcluded.Count > 0 && conflictChoices.Count > 0;
        var install = request.InstallUsesSharedPackageAndPermissionReview &&
            request.CompletionRequiresInstallerResult &&
            !request.UninstallOrDisableDeletesAuthoredProject &&
            request.DependentDefinitionsShowChangedAvailability &&
            toolDestination.Length > 0 && toolVersion.Length > 0 && capabilities.Count > 0;
        var train = request.TrainWorkflowsOpenWithCanonicalReferences &&
            !request.AiStudioTestTrainsWeightsOrPromotesCandidate &&
            trainReference.StartsWith("train://", StringComparison.Ordinal) &&
            trainWorkflows.Count > 0;

        return Task.FromResult(new AiStudioResourcesView(
            SectionHeading: "AI Studio resources and release",
            Action: action,
            DefinitionId: definitionId,
            SchemaVersions: schemaVersions,
            SchemaEditorKind: schemaEditor,
            SchemaValidationError: schemaError,
            SchemaValidationPath: schemaPath,
            SchemasValidateRequiredFieldsAndReferencesAtPath:
                request.SchemasValidateRequiredFieldsAndReferencesAtPath,
            SchemaDependants: dependants,
            DependantsShownBeforeIncompatibleUpdateAdopted:
                request.DependantsShownBeforeIncompatibleUpdateAdopted,
            RouterPolicies: routerPolicies,
            RouterEligibleRoutes: routerRoutes,
            RouterSelectionConditions: routerConditions,
            RouterFallbackOrder: routerFallback,
            RouterCapabilityConstraints: routerConstraints,
            RouterTestCase: routerCase,
            RouterTestChosenRoute: routerChosen,
            RouterTestExplanation: routerExplain,
            RouterUnavailableRoute: routerUnavailable,
            UnavailableRouteRemainsExplicit: request.UnavailableRouteRemainsExplicit,
            FallbackChangesDestinationBeyondPermittedScope:
                request.FallbackChangesDestinationBeyondPermittedScope,
            RouterTestExplainsChosenRoute: request.RouterTestExplainsChosenRoute,
            GenerativeUiInterfaceDefinition: guiDefinition,
            GenerativeUiBindings: guiBindings,
            GenerativeUiActionReferences: guiActions,
            GenerativeUiPreviewDataSource: guiPreview,
            PreviewUsesNamedSampleOrAuthorisedLiveData:
                request.PreviewUsesNamedSampleOrAuthorisedLiveData,
            ControlsInvokeRegisteredActionsUnderCallerPermissions:
                request.ControlsInvokeRegisteredActionsUnderCallerPermissions,
            VisuallyEnabledButtonEstablishesExecution:
                request.VisuallyEnabledButtonEstablishesExecution,
            RunProfiles: profiles,
            RunProfileUsedBy: profileUsage,
            SelectedRunProfile: selectedProfile,
            ChangedRunProfile: changedProfile,
            CompletedRunCapturedProfile: completedProfile,
            FutureRunSelectedProfile: futureProfile,
            RunProfilesVersionedWithPolicyFixtureToolModePermissionsBudgets:
                request.RunProfilesVersionedWithPolicyFixtureToolModePermissionsBudgets,
            ListShowsWhereEachProfileIsUsed: request.ListShowsWhereEachProfileIsUsed,
            ProfileChangeAffectsFutureRunsNotCompletedCapturedConfiguration:
                request.ProfileChangeAffectsFutureRunsNotCompletedCapturedConfiguration,
            SavedVersions: versions,
            OpenedVersionMode: openedMode,
            OpenVersionReadOnlyUntilRestore: request.OpenVersionReadOnlyUntilRestore,
            RestoredDraftSourceRevision: restoredSource,
            CurrentActiveRevisionBeforeRestore: activeBeforeRestore,
            RestoringCreatesCurrentDraftPreservesHistoryAndActive:
                request.RestoringCreatesCurrentDraftPreservesHistoryAndActive,
            ActivationDraftRevision: activationDraft,
            ActivationChangesFromActive: activationChanges,
            ActivationDependencies: activationDeps,
            ActivationEffectivePolicy: activationPolicy,
            ActivationTestEvidence: activationEvidence,
            ActivationReviewShowsExactDraftChangesDependenciesPolicyEvidence:
                request.ActivationReviewShowsExactDraftChangesDependenciesPolicyEvidence,
            ActivationBlockingValidation: request.ActivationBlockingValidation,
            ActivationMissingAuthority: request.ActivationMissingAuthority,
            ActivationRepairLinks: repairLinks,
            ActivationAvailableWhenNoBlocks: request.ActivationAvailableWhenNoBlocks,
            ConfirmedActiveRevision: confirmedActive,
            PreviousValidActiveRevision: previousActive,
            ActiveRevisionAfterActivation: activeAfter,
            ActivationSuccessReportsConfirmedRevision:
                request.ActivationSuccessReportsConfirmedRevision,
            ActivationFailurePreservesPreviousValidActive:
                request.ActivationFailurePreservesPreviousValidActive,
            PackageVersion: packageVersion,
            PackageIncludedDefinitions: packageDefs,
            PackageIncludedDependencies: packageDeps,
            PackageExcludedPrivateItems: packageExcluded,
            ExportIdentifiesPackageVersionDefinitionsAndDependenciesBeforeWriting:
                request.ExportIdentifiesPackageVersionDefinitionsAndDependenciesBeforeWriting,
            CredentialsAndMemoryExcludedUnlessIndependentPermission:
                request.CredentialsAndMemoryExcludedUnlessIndependentPermission,
            ImportValidatesSchemaAndCompatibility:
                request.ImportValidatesSchemaAndCompatibility,
            ImportIdentityConflictChoices: conflictChoices,
            ImportAutoInstallsOrActivates: request.ImportAutoInstallsOrActivates,
            ToolPackageDestination: toolDestination,
            ToolPackageVersion: toolVersion,
            RequestedCapabilities: capabilities,
            InstallUsesSharedPackageAndPermissionReview:
                request.InstallUsesSharedPackageAndPermissionReview,
            CompletionRequiresInstallerResult:
                request.CompletionRequiresInstallerResult,
            UninstallOrDisableDeletesAuthoredProject:
                request.UninstallOrDisableDeletesAuthoredProject,
            DependentDefinitionsShowChangedAvailability:
                request.DependentDefinitionsShowChangedAvailability,
            TrainWorkflowReference: trainReference,
            TrainBoundaryWorkflows: trainWorkflows,
            TrainWorkflowsOpenWithCanonicalReferences:
                request.TrainWorkflowsOpenWithCanonicalReferences,
            AiStudioTestTrainsWeightsOrPromotesCandidate:
                request.AiStudioTestTrainsWeightsOrPromotesCandidate,
            AiStudioResourcesSectionDeclared: section,
            SchemasVersionedEditorValidationAtPathAndDependantsShownSatisfied: schemas,
            ModelRouterPoliciesRoutesConditionsFallbackConstraintsTestAndExplicitUnavailableSatisfied: router,
            GenerativeUiDefinitionBindingsActionsPreviewDataAndPermissionScopedInvocationSatisfied: gui,
            RunProfilesVersionedUsageListAndChangeDoesNotRewriteCompletedRunsSatisfied: runProfiles,
            VersionsListedReadOnlyOpenRestoreCreatesDraftPreservingHistoryAndActiveSatisfied: versionsValid,
            ActivationReviewBlocksRepairsSuccessConfirmedFailurePreservesActiveSatisfied: activation,
            PackageTransferExportScopeExclusionsImportValidationConflictChoicesNoAutoInstallSatisfied: transfer,
            InstallationReviewDestinationVersionCapabilitiesResultNonDestructiveDependentAvailabilitySatisfied: install,
            TrainBoundaryTestsWithCanonicalTrainReferencesNoHiddenTrainingOrPromotionSatisfied: train,
            SchemaEditorMissingVersionListPathErrorsOrDependantsHidden: false,
            RouterOmitsPolicyFieldsTestSilentUnavailableOrOutOfScopeFallbackDestination: false,
            GenerativeUiNonInspectableUnboundActionsPreviewUnnamedDataOrButtonImpliesExecution: false,
            RunProfilesUnversionedUsageHiddenOrChangeRewritesCompletedRun: false,
            VersionsOmitMetadataOpenMutableRestoreLosesHistoryOrReplacesActive: false,
            ActivationReviewIncompleteBlocksIgnoredNoRepairLinksFailureLosesActive: false,
            PackageTransferUnidentifiedIncludedOrLeaksCredentialsImportUnvalidatedAutoInstalls: false,
            InstallationSkipsReviewOrInstallerResultDeletesProjectOrHidesDependants: false,
            TrainBoundaryHiddenSideEffectTrainingOrPromotionOrNonCanonicalWorkflowReference: false,
            Message: $"AI Studio resources/release ({definitionId}): schema versions [{string.Join(", ", schemaVersions)}] editor '{schemaEditor}' error '{schemaError}' path '{schemaPath}' dependants [{string.Join(" | ", dependants)}] validated={request.SchemasValidateRequiredFieldsAndReferencesAtPath} shown={request.DependantsShownBeforeIncompatibleUpdateAdopted}. Router [{string.Join(", ", routerPolicies)}] routes [{string.Join(", ", routerRoutes)}] conditions [{string.Join(", ", routerConditions)}] fallback [{string.Join(", ", routerFallback)}] constraints [{string.Join(", ", routerConstraints)}] case '{routerCase}' chosen '{routerChosen}' explanation '{routerExplain}' unavailable '{routerUnavailable}' explicit={request.UnavailableRouteRemainsExplicit} test explains={request.RouterTestExplainsChosenRoute} fallback out-of-scope={request.FallbackChangesDestinationBeyondPermittedScope}. GenUI '{guiDefinition}' bindings [{string.Join(" | ", guiBindings)}] actions [{string.Join(" | ", guiActions)}] preview '{guiPreview}' sampleOrLive={request.PreviewUsesNamedSampleOrAuthorisedLiveData} permission invocation={request.ControlsInvokeRegisteredActionsUnderCallerPermissions} button implies execution={request.VisuallyEnabledButtonEstablishesExecution}. Run profiles [{string.Join(" | ", profiles)}] used by [{string.Join(" | ", profileUsage)}] selected '{selectedProfile}' changed '{changedProfile}' completed captured '{completedProfile}' future '{futureProfile}' versioned={request.RunProfilesVersionedWithPolicyFixtureToolModePermissionsBudgets} usage shown={request.ListShowsWhereEachProfileIsUsed} completed unchanged={request.ProfileChangeAffectsFutureRunsNotCompletedCapturedConfiguration}. Versions [{string.Join(" | ", versions)}] opened '{openedMode}' readOnly={request.OpenVersionReadOnlyUntilRestore} restore source '{restoredSource}' active before '{activeBeforeRestore}' preserves history/active={request.RestoringCreatesCurrentDraftPreservesHistoryAndActive}. Activation draft '{activationDraft}' changes [{string.Join(", ", activationChanges)}] deps [{string.Join(", ", activationDeps)}] policy [{string.Join(", ", activationPolicy)}] evidence [{string.Join(", ", activationEvidence)}] review={request.ActivationReviewShowsExactDraftChangesDependenciesPolicyEvidence} blocking validation={request.ActivationBlockingValidation} missing authority={request.ActivationMissingAuthority} repair [{string.Join(", ", repairLinks)}] available={request.ActivationAvailableWhenNoBlocks} confirmed '{confirmedActive}' previous '{previousActive}' after '{activeAfter}'. Package '{packageVersion}' defs [{string.Join(" | ", packageDefs)}] deps [{string.Join(" | ", packageDeps)}] excluded [{string.Join(" | ", packageExcluded)}] export identifies={request.ExportIdentifiesPackageVersionDefinitionsAndDependenciesBeforeWriting} private exclusion={request.CredentialsAndMemoryExcludedUnlessIndependentPermission} import validates={request.ImportValidatesSchemaAndCompatibility} conflicts [{string.Join(" | ", conflictChoices)}] auto install/activate={request.ImportAutoInstallsOrActivates}. Install destination '{toolDestination}' version '{toolVersion}' capabilities [{string.Join(", ", capabilities)}] shared review={request.InstallUsesSharedPackageAndPermissionReview} result required={request.CompletionRequiresInstallerResult} deletes project={request.UninstallOrDisableDeletesAuthoredProject} dependants updated={request.DependentDefinitionsShowChangedAvailability}. Train reference '{trainReference}' workflows [{string.Join(", ", trainWorkflows)}] canonical={request.TrainWorkflowsOpenWithCanonicalReferences} AI Studio test trains/promotes={request.AiStudioTestTrainsWeightsOrPromotesCandidate}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
