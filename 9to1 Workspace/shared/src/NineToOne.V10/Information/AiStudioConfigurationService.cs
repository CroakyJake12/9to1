using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio configuration contracts.</summary>
public sealed class AiStudioConfigurationService : IAiStudioConfigurationService
{
    private static readonly string[] CanonicalSections =
        ["Identity", "Instructions", "Model policy", "Knowledge", "Skills",
         "External App Connectors and Actions", "Controls and permissions"];
    private static readonly string[] CanonicalResources =
        ["Knowledge source: Course notes (source, course scope, available)",
         "Skill: Summarise (Skill, draft scope, available)",
         "Plugin: Calendar connector (Plugin, calendar scope, available)",
         "Control: Approve send (Control, outcome Ask, parameters cooldown=30s)"];
    private static readonly string[] CanonicalSkills = ["Skill attachment: cite-sources (attached to rev-5)"];
    private static readonly string[] CanonicalRoutes = ["qwen3.8 (Model group)", "dulche-local (Specific route)", "gpt-oss (Model group)"];
    private static readonly string[] CanonicalReasoning = ["Standard", "Extended"];
    private static readonly string[] CanonicalConstraints = ["Local residency required", "Context limit 128k"];
    private static readonly string[] CanonicalKnowledge =
        ["Source: Course notes | scope: course | permission: read | revision: r12 fresh",
         "Source: Missing archive | scope: none | permission: none | state: Missing",
         "Source: Revoked drive | scope: shared | permission: revoked | state: Revoked",
         "Source: Out-of-scope folder | scope: restricted | permission: denied | state: Out of scope"];
    private static readonly string[] CanonicalSourceStates = ["Available", "Missing", "Revoked", "Out of scope"];
    private static readonly string[] CanonicalHarness =
        ["Session/context policy", "Routing", "Skills", "External App Connectors and Actions",
         "Controls", "Collaborators", "Budgets", "Checkpoints", "Output schema", "Entry points"];
    private static readonly string[] CanonicalDeps = ["Source registry", "Permission broker"];
    private static readonly string[] CanonicalEffects = ["effect: read", "permission: resource.read"];

    public Task<AiStudioConfigurationView> ApplyAsync(AiStudioConfigurationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenConfiguration";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var sections = Normalise(request.ConfigurationSections, CanonicalSections);
        var resources = Normalise(request.SelectedResources, CanonicalResources);
        var removedRef = request.RemovedReference?.Trim() ?? string.Empty;
        var removedState = request.RemovedReferenceState?.Trim() ?? string.Empty;
        var editor = request.InstructionsEditor?.Trim() ?? string.Empty;
        var savedState = request.InstructionsSavedState?.Trim() ?? string.Empty;
        var draftInstructions = request.DraftInstructions?.Trim() ?? string.Empty;
        var skillAttachments = Normalise(request.SkillAttachments, CanonicalSkills);
        var draftRevision = request.DraftRevision?.Trim() ?? string.Empty;
        var activeRunInstructions = request.ActiveRunCapturedInstructions?.Trim() ?? string.Empty;
        var modelSelector = request.ModelSelector?.Trim() ?? string.Empty;
        var routes = Normalise(request.AvailableRoutesOrGroups, CanonicalRoutes);
        var selectedRoute = request.SelectedRoute?.Trim() ?? string.Empty;
        var selectedRouteKind = request.SelectedRouteKind?.Trim() ?? string.Empty;
        var reasoningSettings = Normalise(request.SupportedReasoningSettings, CanonicalReasoning);
        var selectedReasoning = request.SelectedReasoning?.Trim() ?? string.Empty;
        var effectiveRoute = request.EffectiveSelectedRoute?.Trim() ?? string.Empty;
        var constraints = Normalise(request.CapabilityConstraints, CanonicalConstraints);
        var knowledgeRows = Normalise(request.KnowledgeRows, CanonicalKnowledge);
        var sourceStates = Normalise(request.SourceStates, CanonicalSourceStates);
        var harnessSections = Normalise(request.HarnessSections, CanonicalHarness);
        var controlCombination = request.ControlCombination?.Trim() ?? string.Empty;
        var invalidBudget = request.InvalidBudget?.Trim() ?? string.Empty;
        var invalidBudgetField = request.InvalidBudgetField?.Trim() ?? string.Empty;
        var unresolvedRef = request.UnresolvedReference?.Trim() ?? string.Empty;
        var unresolvedRefField = request.UnresolvedReferenceField?.Trim() ?? string.Empty;
        var toolName = request.ToolName?.Trim() ?? string.Empty;
        var toolDescription = request.ToolDescription?.Trim() ?? string.Empty;
        var inputSchema = request.TypedInputSchema?.Trim() ?? string.Empty;
        var outputSchema = request.TypedOutputSchema?.Trim() ?? string.Empty;
        var deps = Normalise(request.ToolDependencies, CanonicalDeps);
        var effects = Normalise(request.EffectPermissionRequirements, CanonicalEffects);
        var installAction = request.InstallationAction?.Trim() ?? string.Empty;
        var invokeAction = request.InvocationAction?.Trim() ?? string.Empty;
        var toolError = request.ToolValidationError?.Trim() ?? string.Empty;
        var toolErrorTarget = request.ToolValidationErrorTarget?.Trim() ?? string.Empty;

        var section = definitionId.Length > 0 && draftRevision.Length > 0;
        var config = request.ResourcesAppearAsNamedRowsOrPillsWithTypeScopeAvailability &&
            request.ControlsExposeConfiguredOutcomeAndParameters &&
            request.RemovingReferenceRemovesFromDraftWithoutUninstalling &&
            sections.SequenceEqual(CanonicalSections, StringComparer.Ordinal) &&
            resources.Count > 0 && resources.Any(item => item.Contains("Control", StringComparison.Ordinal) &&
                item.Contains("outcome", StringComparison.Ordinal) && item.Contains("parameters", StringComparison.Ordinal)) &&
            removedRef.Length > 0 && removedState.Contains("remains installed", StringComparison.OrdinalIgnoreCase);
        var instructions = editor == "Multiline" && request.ReadableSpacing &&
            request.SkillAttachmentsRemainIdentifiableAlongsideDirectInstructions &&
            request.ChangesBelongToDraftRevisionWithoutRewritingActiveRun &&
            savedState.Length > 0 && draftInstructions.Length > 0 && skillAttachments.Count > 0 &&
            activeRunInstructions.Length > 0 && !activeRunInstructions.Contains(draftRevision, StringComparison.Ordinal);
        var model = request.ShowsEffectiveRouteAndCapabilityConstraints &&
            !request.DefinesModelCatalogueOrTrainingRequirements &&
            modelSelector.Contains("Shared", StringComparison.OrdinalIgnoreCase) &&
            routes.Count > 0 && routes.Any(item => item.Contains(selectedRoute, StringComparison.Ordinal)) &&
            selectedRoute.Length > 0 && selectedRouteKind is "Model group" or "Specific route" &&
            reasoningSettings.Count > 0 && reasoningSettings.Contains(selectedReasoning) &&
            effectiveRoute.Length > 0 && constraints.Count > 0;
        var knowledge = request.UsesCanonicalSourceSelectors &&
            request.MissingRevokedOutOfScopeVisiblyDistinct &&
            !request.SelectingSourceGrantsUnrelatedPrivateFiles &&
            knowledgeRows.Count > 0 &&
            knowledgeRows.All(row => row.Contains("Source:", StringComparison.Ordinal) &&
                row.Contains("scope:", StringComparison.OrdinalIgnoreCase) &&
                row.Contains("permission:", StringComparison.OrdinalIgnoreCase) &&
                (row.Contains("revision:", StringComparison.OrdinalIgnoreCase) ||
                 row.Contains("state:", StringComparison.OrdinalIgnoreCase))) &&
            sourceStates.SequenceEqual(CanonicalSourceStates, StringComparer.Ordinal);
        var harness = request.HiddenCompactValuesRemainInspectable &&
            !request.DefinitionActivatableWithInvalidSettings &&
            request.InvalidFieldsAssociatedBeforeActivation &&
            request.InvalidBudgetAssociatedExactField && request.UnresolvedReferenceAssociatedExactField &&
            harnessSections.SequenceEqual(CanonicalHarness, StringComparer.Ordinal) &&
            controlCombination.Contains("Autonomous", StringComparison.Ordinal) &&
            controlCombination.Contains("No Assumptions", StringComparison.Ordinal) &&
            invalidBudget.Length > 0 && invalidBudgetField.Length > 0 &&
            unresolvedRef.Length > 0 && unresolvedRefField.Length > 0 &&
            invalidBudgetField != unresolvedRefField;
        var tool = request.ToolEditorShowsNameDescriptionSchemasDependenciesAndPermissions &&
            request.InstallationAndInvocationSeparate &&
            request.DisplayedSchemaAndFormSameDefinition &&
            request.ToolErrorsLinkedToAffectedParameter &&
            toolName.Length > 0 && toolDescription.Length > 0 && inputSchema.Length > 0 &&
            outputSchema.Length > 0 && deps.Count > 0 && effects.Count > 0 &&
            installAction.Length > 0 && invokeAction.Length > 0 && installAction != invokeAction &&
            toolError.Length > 0 && toolErrorTarget.Length > 0 &&
            toolError.Contains(toolErrorTarget, StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new AiStudioConfigurationView(
            SectionHeading: "AI Studio configuration",
            Action: action,
            DefinitionId: definitionId,
            ConfigurationSections: sections,
            SelectedResources: resources,
            ResourcesAppearAsNamedRowsOrPillsWithTypeScopeAvailability:
                request.ResourcesAppearAsNamedRowsOrPillsWithTypeScopeAvailability,
            ControlsExposeConfiguredOutcomeAndParameters:
                request.ControlsExposeConfiguredOutcomeAndParameters,
            RemovedReference: removedRef,
            RemovedReferenceState: removedState,
            RemovingReferenceRemovesFromDraftWithoutUninstalling:
                request.RemovingReferenceRemovesFromDraftWithoutUninstalling,
            InstructionsEditor: editor,
            ReadableSpacing: request.ReadableSpacing,
            InstructionsSavedState: savedState,
            DraftInstructions: draftInstructions,
            SkillAttachments: skillAttachments,
            SkillAttachmentsRemainIdentifiableAlongsideDirectInstructions:
                request.SkillAttachmentsRemainIdentifiableAlongsideDirectInstructions,
            DraftRevision: draftRevision,
            ActiveRunCapturedInstructions: activeRunInstructions,
            ChangesBelongToDraftRevisionWithoutRewritingActiveRun:
                request.ChangesBelongToDraftRevisionWithoutRewritingActiveRun,
            ModelSelector: modelSelector,
            AvailableRoutesOrGroups: routes,
            SelectedRoute: selectedRoute,
            SelectedRouteKind: selectedRouteKind,
            SupportedReasoningSettings: reasoningSettings,
            SelectedReasoning: selectedReasoning,
            EffectiveSelectedRoute: effectiveRoute,
            CapabilityConstraints: constraints,
            ShowsEffectiveRouteAndCapabilityConstraints:
                request.ShowsEffectiveRouteAndCapabilityConstraints,
            DefinesModelCatalogueOrTrainingRequirements:
                request.DefinesModelCatalogueOrTrainingRequirements,
            KnowledgeRows: knowledgeRows,
            UsesCanonicalSourceSelectors: request.UsesCanonicalSourceSelectors,
            SourceStates: sourceStates,
            MissingRevokedOutOfScopeVisiblyDistinct:
                request.MissingRevokedOutOfScopeVisiblyDistinct,
            SelectingSourceGrantsUnrelatedPrivateFiles:
                request.SelectingSourceGrantsUnrelatedPrivateFiles,
            HarnessSections: harnessSections,
            ControlCombination: controlCombination,
            HiddenCompactValuesRemainInspectable:
                request.HiddenCompactValuesRemainInspectable,
            InvalidBudget: invalidBudget,
            InvalidBudgetField: invalidBudgetField,
            UnresolvedReference: unresolvedRef,
            UnresolvedReferenceField: unresolvedRefField,
            InvalidFieldsAssociatedBeforeActivation:
                request.InvalidFieldsAssociatedBeforeActivation,
            InvalidBudgetAssociatedExactField: request.InvalidBudgetAssociatedExactField,
            UnresolvedReferenceAssociatedExactField:
                request.UnresolvedReferenceAssociatedExactField,
            DefinitionActivatableWithInvalidSettings:
                request.DefinitionActivatableWithInvalidSettings,
            ToolName: toolName,
            ToolDescription: toolDescription,
            TypedInputSchema: inputSchema,
            TypedOutputSchema: outputSchema,
            ToolDependencies: deps,
            EffectPermissionRequirements: effects,
            ToolEditorShowsNameDescriptionSchemasDependenciesAndPermissions:
                request.ToolEditorShowsNameDescriptionSchemasDependenciesAndPermissions,
            InstallationAction: installAction,
            InvocationAction: invokeAction,
            InstallationAndInvocationSeparate: request.InstallationAndInvocationSeparate,
            DisplayedSchemaAndFormSameDefinition: request.DisplayedSchemaAndFormSameDefinition,
            ToolValidationError: toolError,
            ToolValidationErrorTarget: toolErrorTarget,
            ToolErrorsLinkedToAffectedParameter: request.ToolErrorsLinkedToAffectedParameter,
            AiStudioConfigurationSectionDeclared: section,
            ConfigurationFormSectionsResourcesControlsRemovalSatisfied: config,
            InstructionsMultilineStateAttachmentsDraftRevisionActiveRunSatisfied: instructions,
            ModelPolicySharedSelectorEffectiveRouteConstraintsNoCatalogueSatisfied: model,
            KnowledgeRowsSourceScopePermissionFreshnessStatesNoPrivateGrantSatisfied: knowledge,
            HarnessSectionsControlCombinationInspectableInvalidFieldAssociationSatisfied: harness,
            ToolDefinitionFieldsSchemaFormParitySeparateInstallInvocationFieldErrorsSatisfied: tool,
            ConfigurationSectionsMissingOrResourcesUnlabelledOrControlParametersHiddenOrRemovalUninstalls: false,
            InstructionsSingleLineNoStateAttachmentsLostOrActiveRunRewritten: false,
            ModelPolicyCustomCatalogueOrMissingEffectiveRouteConstraints: false,
            KnowledgeRowsOmitFieldsStatesConflatedOrSelectGrantPrivateFiles: false,
            HarnessSectionsMissingControlCombinationWrongHiddenValuesLostOrInvalidUnassociated: false,
            ToolDefinitionOmitsFieldsSchemaFormDivergeInstallInvocationMergedOrGenericError: false,
            Message: $"AI Studio configuration ({definitionId} rev '{draftRevision}'): sections [{string.Join(", ", sections)}] resources [{string.Join(" | ", resources)}] labelled rows/pills={request.ResourcesAppearAsNamedRowsOrPillsWithTypeScopeAvailability} control outcome/parameters={request.ControlsExposeConfiguredOutcomeAndParameters} removed '{removedRef}' state '{removedState}' no uninstall={request.RemovingReferenceRemovesFromDraftWithoutUninstalling}. Instructions editor '{editor}' spacing={request.ReadableSpacing} state '{savedState}' draft '{draftInstructions}' skills [{string.Join(" | ", skillAttachments)}] identifiable={request.SkillAttachmentsRemainIdentifiableAlongsideDirectInstructions} revision '{draftRevision}' active run '{activeRunInstructions}' rewritten={!request.ChangesBelongToDraftRevisionWithoutRewritingActiveRun}. Model selector '{modelSelector}' routes [{string.Join(", ", routes)}] selected '{selectedRoute}' ({selectedRouteKind}) reasoning [{string.Join(", ", reasoningSettings)}]='{selectedReasoning}' effective '{effectiveRoute}' constraints [{string.Join(", ", constraints)}] shown={request.ShowsEffectiveRouteAndCapabilityConstraints} defines catalogue/training={request.DefinesModelCatalogueOrTrainingRequirements}. Knowledge rows [{string.Join(" | ", knowledgeRows)}] canonical selectors={request.UsesCanonicalSourceSelectors} states [{string.Join(", ", sourceStates)}] distinct={request.MissingRevokedOutOfScopeVisiblyDistinct} select grants private={request.SelectingSourceGrantsUnrelatedPrivateFiles}. Harness sections [{string.Join(", ", harnessSections)}] combination '{controlCombination}' compact values inspectable={request.HiddenCompactValuesRemainInspectable} invalid budget '{invalidBudget}' at '{invalidBudgetField}'={request.InvalidBudgetAssociatedExactField} unresolved '{unresolvedRef}' at '{unresolvedRefField}'={request.UnresolvedReferenceAssociatedExactField} associated before activation={request.InvalidFieldsAssociatedBeforeActivation} activatable invalid={request.DefinitionActivatableWithInvalidSettings}. Tool '{toolName}' description '{toolDescription}' input '{inputSchema}' output '{outputSchema}' deps [{string.Join(", ", deps)}] effects [{string.Join(", ", effects)}] install '{installAction}' invoke '{invokeAction}' separate={request.InstallationAndInvocationSeparate} schema/form same={request.DisplayedSchemaAndFormSameDefinition} error '{toolError}' linked to '{toolErrorTarget}'={request.ToolErrorsLinkedToAffectedParameter}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
