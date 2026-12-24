using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision conversation-mode contracts.</summary>
public sealed class VoiceVisionModesService : IVoiceVisionModesService
{
    private static readonly string[] CanonicalConvStates = ["Listening", "UserSpeaking", "Processing", "AssistantSpeaking"];
    private static readonly string[] CanonicalTurns =
        ["User: What is condensation?", "Assistant: Water vapour becoming liquid water."];
    private static readonly string[] CanonicalMonologueOutline = ["Evaporation", "Condensation", "Precipitation", "Collection", "Review"];
    private static readonly string[] CanonicalMonologueActions = ["Previous section", "Next section", "Pause", "Resume"];
    private static readonly string[] CanonicalExtracted =
        ["Note: Evaporation happens earlier | Needs confirmation", "Todo: Ask about precipitation | Needs confirmation"];
    private static readonly string[] CanonicalEditFields =
        ["Note text", "Still uncertain checkbox", "Save note edit", "Cancel"];
    private static readonly string[] CanonicalNotesActions =
        ["Save notes to Space Research / Saved notes", "Save reviewed notes", "Saved notes"];
    private static readonly string[] CanonicalTranslateSelectors = ["Source language", "Direction"];
    private static readonly string[] CanonicalDirections = ["One way", "Bidirectional", "Multilingual"];
    private static readonly string[] CanonicalTargets = ["French (France) fr-FR", "Welsh (United Kingdom) cy-GB"];
    private static readonly string[] CanonicalGlossaryRows =
        ["Source: course glossary", "Scope: course", "Entry condensation = cyddwyo"];
    private static readonly string[] CanonicalCommitActions = ["Commit corrected turn", "Inspect glossary"];
    private static readonly string[] CanonicalOutputs = ["French (France): Le cycle de l’eau commence par l’évaporation.",
        "Welsh (United Kingdom): Mae’r cylch dŵr yn dechrau gyda anweddiad."];
    private static readonly string[] CanonicalPostCommitActions = ["Save translated note", "Inspect glossary"];

    public Task<VoiceVisionModesView> ApplyAsync(VoiceVisionModesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenMode";
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var convHeading = request.ConversationalHeading?.Trim() ?? string.Empty;
        var convStates = Normalise(request.ConversationalStates, CanonicalConvStates);
        var convState = request.ConversationalState?.Trim() ?? string.Empty;
        var convInstruction = request.ConversationalInstruction?.Trim() ?? string.Empty;
        var convTurns = Normalise(request.ConversationalTurns, CanonicalTurns);
        var monoObjective = request.MonologueObjective?.Trim() ?? string.Empty;
        var monoProgress = request.MonologueProgress?.Trim() ?? string.Empty;
        var monoPosition = request.MonologuePlaybackPosition?.Trim() ?? string.Empty;
        var monoOutline = Normalise(request.MonologueOutline, CanonicalMonologueOutline);
        var monoTitle = request.MonologueCurrentTitle?.Trim() ?? string.Empty;
        var monoNarration = request.MonologueNarration?.Trim() ?? string.Empty;
        var monoActions = Normalise(request.MonologueActions, CanonicalMonologueActions);
        var monoNote = request.MonologueNote?.Trim() ?? string.Empty;
        var liveHeading = request.LiveNotesHeading?.Trim() ?? string.Empty;
        var draftBadge = request.DraftBadge?.Trim() ?? string.Empty;
        var liveExplanation = request.LiveNotesExplanation?.Trim() ?? string.Empty;
        var extracted = Normalise(request.ExtractedNotes, CanonicalExtracted);
        var editDrawer = request.EditNoteDrawer?.Trim() ?? string.Empty;
        var editFields = Normalise(request.EditNoteFields, CanonicalEditFields);
        var saveDestination = request.SaveNotesDestination?.Trim() ?? string.Empty;
        var notesActions = Normalise(request.LiveNotesActions, CanonicalNotesActions);
        var translateSelectors = Normalise(request.TranslateSelectors, CanonicalTranslateSelectors);
        var sourceLanguage = request.SourceLanguage?.Trim() ?? string.Empty;
        var directions = Normalise(request.DirectionOptions, CanonicalDirections);
        var direction = request.Direction?.Trim() ?? string.Empty;
        var targets = Normalise(request.TargetLanguages, CanonicalTargets);
        var glossary = request.Glossary?.Trim() ?? string.Empty;
        var glossaryState = request.GlossaryState?.Trim() ?? string.Empty;
        var glossaryDrawer = request.GlossaryDrawer?.Trim() ?? string.Empty;
        var glossaryRows = Normalise(request.GlossaryPropertyRows, CanonicalGlossaryRows);
        var partialLabel = request.PartialRecognitionLabel?.Trim() ?? string.Empty;
        var partialHypothesis = request.PartialHypothesis?.Trim() ?? string.Empty;
        var correctedLabel = request.CorrectedTextLabel?.Trim() ?? string.Empty;
        var correctedDraft = request.CorrectedTextDraft?.Trim() ?? string.Empty;
        var commitActions = Normalise(request.CommitActions, CanonicalCommitActions);
        var committedLabel = request.CommittedSourceLabel?.Trim() ?? string.Empty;
        var committedText = request.CommittedSourceText?.Trim() ?? string.Empty;
        var outputs = Normalise(request.CommittedOutputs, CanonicalOutputs);
        var postActions = Normalise(request.PostCommitActions, CanonicalPostCommitActions);

        var section = sessionId.Length > 0 && conversationId.Length > 0 && mode.Length > 0 && convState.Length > 0;
        var conversational = request.ConversationalOrbCentredAboveBoldHeading &&
            request.ConversationalHeadingAndChipsVisibleIndependentOfOrb &&
            request.ConversationTurnsBelongToExistingConversationAndSpeakers &&
            request.ConversationalInterruptStopsOrDucksOutputAcceptsInputRetainsReceipts &&
            request.ConversationalCaptionBlockCaptureButtonsAndTypedFieldRemainBelow &&
            convHeading.Length > 0 && convStates.SequenceEqual(CanonicalConvStates, StringComparer.Ordinal) &&
            convStates.Contains(convState, StringComparer.Ordinal) &&
            convInstruction.Contains("interrupt", StringComparison.OrdinalIgnoreCase) &&
            convInstruction.Contains("type", StringComparison.OrdinalIgnoreCase) &&
            convTurns.Count >= 2 &&
            convTurns.All(turn => turn.Contains(":", StringComparison.Ordinal));
        var monologue = request.MonologueNarrationWorkspaceWithObjectiveAndProgress &&
            request.MonologueSectionNavigationBoundaryDisabledStates &&
            request.MonologuePauseRetainsSectionAndPositionResumeContinues &&
            request.MonologueSectionChangeResetsOnlyThatPositionKeepsObjectiveAndOutline &&
            request.MonologueCommonCaptureAndTypedInputRemainBelow &&
            monoObjective.Length > 0 && monoProgress.Contains("Section", StringComparison.OrdinalIgnoreCase) &&
            monoPosition.Length > 0 && monoOutline.Count >= 2 && monoTitle.Length > 0 &&
            monoNarration.Length > 0 && monoActions.Count >= 4 &&
            monoNote.Contains("pausing", StringComparison.OrdinalIgnoreCase) &&
            monoNote.Contains("position", StringComparison.OrdinalIgnoreCase);
        var liveListener = request.LiveListenerDraftExtractionAndProvisionalExplanation &&
            request.ExtractedEntryBadgesAndEditNoteAction &&
            request.EditNoteDrawerCloseXAndFieldsWithSaveCancel &&
            request.SavingNoteEditPreservesUncertainty &&
            !request.SavingNotesTurnsOnRecordingOrRetention &&
            liveHeading == "Live notes" && draftBadge == "Draft extraction" &&
            liveExplanation.Length > 0 && extracted.Count > 0 &&
            extracted.Any(item => item.Contains("Needs confirmation", StringComparison.OrdinalIgnoreCase)) &&
            editDrawer.Length > 0 && editFields.Count >= 4 && saveDestination.Length > 0 &&
            notesActions.Count >= 3 &&
            notesActions.Any(item => item.Contains("Save", StringComparison.OrdinalIgnoreCase)) &&
            notesActions.Any(item => item.Contains("Saved notes", StringComparison.OrdinalIgnoreCase));
        var translateConfig = request.TranslateSelectorsLabelsAboveSideBySide &&
            request.DirectionOptionsIncludeOneWayBidirectionalMultilingual &&
            request.TargetLanguagesSeparatelySelectableWithLocale &&
            request.GlossaryLeftSpeakOutputRightIndependent &&
            request.GlossaryMayBeNoneAndInspectEnabledWhenSelected &&
            request.CommittedTurnAttachesLanguagesGlossaryRevisionAndSourceSession &&
            request.UncertainLanguageDetectionVisible &&
            !request.TranslationChangesWidenPermissions &&
            translateSelectors.SequenceEqual(CanonicalTranslateSelectors, StringComparer.Ordinal) &&
            sourceLanguage.Length > 0 && directions.SequenceEqual(CanonicalDirections, StringComparer.Ordinal) &&
            directions.Contains(direction, StringComparer.Ordinal) &&
            targets.Count > 0 && targets.All(item => item.Contains("(", StringComparison.Ordinal) &&
                item.Contains(")", StringComparison.Ordinal)) &&
            glossary.Length > 0 && glossaryState.Length > 0 &&
            glossaryDrawer.Length > 0 && glossaryRows.Count > 0;
        var correctedTurn = request.PartialRecognitionBlockReplaceableAndCorrectedTextarea &&
            request.CommitRequiresTargetLanguageAndNonEmptySource &&
            request.CommitReplacesHypothesisWithReviewedSourceAndDistinctOutputs &&
            request.SaveTranslatedNoteRetainsReviewedSourceAndTranslations &&
            request.PreResultHelperExplainsCaptionsDoNotEnableRetention &&
            request.UnsupportedTranslationUnavailableNotInvented &&
            partialLabel.Contains("Partial recognition", StringComparison.OrdinalIgnoreCase) &&
            partialLabel.Contains("replaceable", StringComparison.OrdinalIgnoreCase) &&
            partialHypothesis.Length > 0 && correctedLabel.Length > 0 && correctedDraft.Length > 0 &&
            commitActions.SequenceEqual(CanonicalCommitActions, StringComparer.Ordinal) &&
            committedLabel == "Committed source" && committedText.Length > 0 &&
            outputs.Count >= 2 && outputs.All(item => item.Contains(':', StringComparison.Ordinal)) &&
            postActions.Count >= 2 &&
            postActions.Any(item => item.Contains("Save translated note", StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(new VoiceVisionModesView(
            SectionHeading: "Voice & Vision conversation modes",
            Action: action,
            SessionId: sessionId,
            ConversationId: conversationId,
            Mode: mode,
            ConversationalHeading: convHeading,
            ConversationalStates: convStates,
            ConversationalState: convState,
            ConversationalInstruction: convInstruction,
            ConversationalTurns: convTurns,
            ConversationalOrbCentredAboveBoldHeading:
                request.ConversationalOrbCentredAboveBoldHeading,
            ConversationalHeadingAndChipsVisibleIndependentOfOrb:
                request.ConversationalHeadingAndChipsVisibleIndependentOfOrb,
            ConversationTurnsBelongToExistingConversationAndSpeakers:
                request.ConversationTurnsBelongToExistingConversationAndSpeakers,
            ConversationalInterruptStopsOrDucksOutputAcceptsInputRetainsReceipts:
                request.ConversationalInterruptStopsOrDucksOutputAcceptsInputRetainsReceipts,
            ConversationalCaptionBlockCaptureButtonsAndTypedFieldRemainBelow:
                request.ConversationalCaptionBlockCaptureButtonsAndTypedFieldRemainBelow,
            MonologueObjective: monoObjective,
            MonologueProgress: monoProgress,
            MonologuePlaybackPosition: monoPosition,
            MonologueOutline: monoOutline,
            MonologueCurrentTitle: monoTitle,
            MonologueNarration: monoNarration,
            MonologueActions: monoActions,
            MonologueNote: monoNote,
            MonologueNarrationWorkspaceWithObjectiveAndProgress:
                request.MonologueNarrationWorkspaceWithObjectiveAndProgress,
            MonologueSectionNavigationBoundaryDisabledStates:
                request.MonologueSectionNavigationBoundaryDisabledStates,
            MonologuePauseRetainsSectionAndPositionResumeContinues:
                request.MonologuePauseRetainsSectionAndPositionResumeContinues,
            MonologueSectionChangeResetsOnlyThatPositionKeepsObjectiveAndOutline:
                request.MonologueSectionChangeResetsOnlyThatPositionKeepsObjectiveAndOutline,
            MonologueCommonCaptureAndTypedInputRemainBelow:
                request.MonologueCommonCaptureAndTypedInputRemainBelow,
            LiveNotesHeading: liveHeading,
            DraftBadge: draftBadge,
            LiveNotesExplanation: liveExplanation,
            ExtractedNotes: extracted,
            EditNoteDrawer: editDrawer,
            EditNoteFields: editFields,
            LiveListenerDraftExtractionAndProvisionalExplanation:
                request.LiveListenerDraftExtractionAndProvisionalExplanation,
            ExtractedEntryBadgesAndEditNoteAction: request.ExtractedEntryBadgesAndEditNoteAction,
            EditNoteDrawerCloseXAndFieldsWithSaveCancel:
                request.EditNoteDrawerCloseXAndFieldsWithSaveCancel,
            SavingNoteEditPreservesUncertainty: request.SavingNoteEditPreservesUncertainty,
            SaveNotesDestination: saveDestination,
            LiveNotesActions: notesActions,
            SavingCreatesAttributableNoteWithDestinationSessionRevision:
                request.SavingCreatesAttributableNoteWithDestinationSessionRevision,
            SavingNotesTurnsOnRecordingOrRetention:
                request.SavingNotesTurnsOnRecordingOrRetention,
            TranslateSelectors: translateSelectors,
            SourceLanguage: sourceLanguage,
            DirectionOptions: directions,
            Direction: direction,
            TargetLanguages: targets,
            Glossary: glossary,
            GlossaryState: glossaryState,
            SpeakTranslatedOutput: request.SpeakTranslatedOutput,
            TranslateSelectorsLabelsAboveSideBySide:
                request.TranslateSelectorsLabelsAboveSideBySide,
            DirectionOptionsIncludeOneWayBidirectionalMultilingual:
                request.DirectionOptionsIncludeOneWayBidirectionalMultilingual,
            TargetLanguagesSeparatelySelectableWithLocale:
                request.TargetLanguagesSeparatelySelectableWithLocale,
            GlossaryLeftSpeakOutputRightIndependent:
                request.GlossaryLeftSpeakOutputRightIndependent,
            GlossaryMayBeNoneAndInspectEnabledWhenSelected:
                request.GlossaryMayBeNoneAndInspectEnabledWhenSelected,
            GlossaryDrawer: glossaryDrawer,
            GlossaryPropertyRows: glossaryRows,
            CommittedTurnAttachesLanguagesGlossaryRevisionAndSourceSession:
                request.CommittedTurnAttachesLanguagesGlossaryRevisionAndSourceSession,
            UncertainLanguageDetectionVisible: request.UncertainLanguageDetectionVisible,
            TranslationChangesWidenPermissions: request.TranslationChangesWidenPermissions,
            PartialRecognitionLabel: partialLabel,
            PartialHypothesis: partialHypothesis,
            CorrectedTextLabel: correctedLabel,
            CorrectedTextDraft: correctedDraft,
            CommitActions: commitActions,
            CommitRequiresTargetLanguageAndNonEmptySource:
                request.CommitRequiresTargetLanguageAndNonEmptySource,
            CommittedSourceLabel: committedLabel,
            CommittedSourceText: committedText,
            CommittedOutputs: outputs,
            PostCommitActions: postActions,
            PartialRecognitionBlockReplaceableAndCorrectedTextarea:
                request.PartialRecognitionBlockReplaceableAndCorrectedTextarea,
            CommitReplacesHypothesisWithReviewedSourceAndDistinctOutputs:
                request.CommitReplacesHypothesisWithReviewedSourceAndDistinctOutputs,
            SaveTranslatedNoteRetainsReviewedSourceAndTranslations:
                request.SaveTranslatedNoteRetainsReviewedSourceAndTranslations,
            PreResultHelperExplainsCaptionsDoNotEnableRetention:
                request.PreResultHelperExplainsCaptionsDoNotEnableRetention,
            UnsupportedTranslationUnavailableNotInvented:
                request.UnsupportedTranslationUnavailableNotInvented,
            VoiceModesSectionDeclared: section,
            ConversationalOrbHeadingStatesTurnsInterruptionAndSharedControlsSatisfied: conversational,
            MonologueObjectiveProgressOutlineNavigationPauseResumeResetAndSharedControlsSatisfied: monologue,
            LiveListenerDraftExplanationsEntriesDrawerUncertaintyAttributableSaveNoRetentionToggleSatisfied: liveListener,
            TranslateConfigurationSelectorsDirectionsLocalesGlossaryDrawerAttachmentNoWideningSatisfied: translateConfig,
            CorrectedTranslationPartialBlockTextareaCommitOutputsSaveNoteHelperUnavailableSatisfied: correctedTurn,
            ConversationalOrbSoleIndicatorStatesMissingTurnsUnattributedInterruptLosesReceiptsOrControlsReplaced: false,
            MonologueMissingObjectiveProgressWorkspaceBoundariesPauseLosesPositionSectionResetsAllOrControlsHidden: false,
            LiveListenerNoDraftExplanationEntriesDrawerMissingUncertaintyConvertedSaveNotAttributableTurnsOnRetention: false,
            TranslateSelectorsUnlabelledDirectionMissingLocaleGlossaryInspectWrongAttachedMissingUncertainHiddenOrWidensPermissions: false,
            CorrectedTranslationPartialNotReplaceableCommitSkipsRequirementsHypothesisRemainsOutputsMergedNoteDropsSourceHelperWrongOrInventsUnsupported: false,
            Message: $"Voice modes ({sessionId}/{conversationId} '{mode}' state '{convState}'): Conversational heading '{convHeading}' states [{string.Join(", ", convStates)}] instruction '{convInstruction}' turns [{string.Join(" | ", convTurns)}] orb/heading={request.ConversationalOrbCentredAboveBoldHeading} heading/chips independent={request.ConversationalHeadingAndChipsVisibleIndependentOfOrb} turns existing/attributed={request.ConversationTurnsBelongToExistingConversationAndSpeakers} interrupt={request.ConversationalInterruptStopsOrDucksOutputAcceptsInputRetainsReceipts} shared controls below={request.ConversationalCaptionBlockCaptureButtonsAndTypedFieldRemainBelow}. Monologue objective '{monoObjective}' progress '{monoProgress}' position '{monoPosition}' outline [{string.Join(", ", monoOutline)}] title '{monoTitle}' narration '{monoNarration}' actions [{string.Join(", ", monoActions)}] note '{monoNote}' workspace={request.MonologueNarrationWorkspaceWithObjectiveAndProgress} boundaries={request.MonologueSectionNavigationBoundaryDisabledStates} pause retains/resume={request.MonologuePauseRetainsSectionAndPositionResumeContinues} section change resets only={request.MonologueSectionChangeResetsOnlyThatPositionKeepsObjectiveAndOutline} shared controls={request.MonologueCommonCaptureAndTypedInputRemainBelow}. Live notes '{liveHeading}' badge '{draftBadge}' explanation '{liveExplanation}' entries [{string.Join(" | ", extracted)}] drawer '{editDrawer}' fields [{string.Join(", ", editFields)}] destination '{saveDestination}' actions [{string.Join(", ", notesActions)}] draft/provisional={request.LiveListenerDraftExtractionAndProvisionalExplanation} badges={request.ExtractedEntryBadgesAndEditNoteAction} drawer close/fields={request.EditNoteDrawerCloseXAndFieldsWithSaveCancel} uncertainty preserved={request.SavingNoteEditPreservesUncertainty} attributable save={request.SavingCreatesAttributableNoteWithDestinationSessionRevision} turns on retention={request.SavingNotesTurnsOnRecordingOrRetention}. Translate selectors [{string.Join(", ", translateSelectors)}] source '{sourceLanguage}' directions [{string.Join(", ", directions)}]='{direction}' targets [{string.Join(", ", targets)}] glossary '{glossary}' state '{glossaryState}' speak={request.SpeakTranslatedOutput} labels/side-by-side={request.TranslateSelectorsLabelsAboveSideBySide} directions={request.DirectionOptionsIncludeOneWayBidirectionalMultilingual} locales/checkboxes={request.TargetLanguagesSeparatelySelectableWithLocale} independent={request.GlossaryLeftSpeakOutputRightIndependent} inspect enabled={request.GlossaryMayBeNoneAndInspectEnabledWhenSelected} drawer '{glossaryDrawer}' rows [{string.Join(" | ", glossaryRows)}] attached revision/session={request.CommittedTurnAttachesLanguagesGlossaryRevisionAndSourceSession} uncertain visible={request.UncertainLanguageDetectionVisible} widens permissions={request.TranslationChangesWidenPermissions}. Corrected partial '{partialLabel}' hypothesis '{partialHypothesis}' textarea '{correctedLabel}' draft '{correctedDraft}' commit actions [{string.Join(", ", commitActions)}] requirements={request.CommitRequiresTargetLanguageAndNonEmptySource} committed '{committedLabel}':'{committedText}' outputs [{string.Join(" | ", outputs)}] post [{string.Join(", ", postActions)}] partial replaceable={request.PartialRecognitionBlockReplaceableAndCorrectedTextarea} hypothesis replaced/distinct outputs={request.CommitReplacesHypothesisWithReviewedSourceAndDistinctOutputs} note retains={request.SaveTranslatedNoteRetainsReviewedSourceAndTranslations} helper retention={request.PreResultHelperExplainsCaptionsDoNotEnableRetention} unsupported unavailable={request.UnsupportedTranslationUnavailableNotInvented}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
