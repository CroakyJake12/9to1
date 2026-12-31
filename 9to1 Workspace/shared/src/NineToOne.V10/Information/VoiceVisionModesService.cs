using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Voice &amp; Vision conversation-mode contracts.</summary>
public sealed class VoiceVisionModesService : IVoiceVisionModesService
{
    private static readonly string[] CanonicalConvStates = ["Listening", "UserSpeaking", "Processing", "AssistantSpeaking"];
    private static readonly string[] CanonicalMonologueActions = ["Previous section", "Next section", "Pause", "Resume"];
    private static readonly string[] CanonicalEditFields =
        ["Note text", "Still uncertain checkbox", "Save note edit", "Cancel"];
    private static readonly string[] CanonicalTranslateSelectors = ["Source language", "Direction"];
    private static readonly string[] CanonicalDirections = ["One way", "Bidirectional", "Multilingual"];
    private static readonly string[] CanonicalCommitActions = ["Commit corrected turn", "Inspect glossary"];
    private static readonly string[] CanonicalPostCommitActions = ["Save translated note", "Inspect glossary"];

    public Task<VoiceVisionModesView> ApplyAsync(VoiceVisionModesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenMode";
        var sessionId = request.SessionId?.Trim() ?? string.Empty;
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var convHeading = request.ConversationalHeading?.Trim() ?? string.Empty;
        var convStates = Normalise(request.ConversationalStates, CanonicalConvStates);
        var convState = request.ConversationalState?.Trim() ?? string.Empty;
        var convInstruction = request.ConversationalInstruction?.Trim() ?? string.Empty;
        var convTurns = Normalise(request.ConversationalTurns, []);
        var monoObjective = request.MonologueObjective?.Trim() ?? string.Empty;
        var monoProgress = request.MonologueProgress?.Trim() ?? string.Empty;
        var monoPosition = request.MonologuePlaybackPosition?.Trim() ?? string.Empty;
        var monoOutline = Normalise(request.MonologueOutline, []);
        var monoTitle = request.MonologueCurrentTitle?.Trim() ?? string.Empty;
        var monoNarration = request.MonologueNarration?.Trim() ?? string.Empty;
        var monoActions = Normalise(request.MonologueActions, CanonicalMonologueActions);
        var monoNote = request.MonologueNote?.Trim() ?? string.Empty;
        var liveHeading = request.LiveNotesHeading?.Trim() ?? string.Empty;
        var draftBadge = request.DraftBadge?.Trim() ?? string.Empty;
        var liveExplanation = request.LiveNotesExplanation?.Trim() ?? string.Empty;
        var extracted = Normalise(request.ExtractedNotes, []);
        var editDrawer = request.EditNoteDrawer?.Trim() ?? string.Empty;
        var editFields = Normalise(request.EditNoteFields, CanonicalEditFields);
        var saveDestination = request.SaveNotesDestination?.Trim() ?? string.Empty;
        var notesActions = Normalise(request.LiveNotesActions, ["Save notes to", "Save reviewed notes", "Saved notes"]);
        var translateSelectors = Normalise(request.TranslateSelectors, CanonicalTranslateSelectors);
        var sourceLanguage = request.SourceLanguage?.Trim() ?? string.Empty;
        var directions = Normalise(request.DirectionOptions, CanonicalDirections);
        var direction = request.Direction?.Trim() ?? string.Empty;
        var targets = Normalise(request.TargetLanguages, []);
        var glossary = request.Glossary?.Trim() ?? string.Empty;
        var glossaryState = request.GlossaryState?.Trim() ?? string.Empty;
        var glossaryDrawer = request.GlossaryDrawer?.Trim() ?? string.Empty;
        var glossaryRows = Normalise(request.GlossaryPropertyRows, []);
        var partialLabel = request.PartialRecognitionLabel?.Trim() ?? string.Empty;
        var partialHypothesis = request.PartialHypothesis?.Trim() ?? string.Empty;
        var correctedLabel = request.CorrectedTextLabel?.Trim() ?? string.Empty;
        var correctedDraft = request.CorrectedTextDraft?.Trim() ?? string.Empty;
        var commitActions = Normalise(request.CommitActions, CanonicalCommitActions);
        var committedLabel = request.CommittedSourceLabel?.Trim() ?? string.Empty;
        var committedText = request.CommittedSourceText?.Trim() ?? string.Empty;
        var outputs = Normalise(request.CommittedOutputs, []);
        var postActions = Normalise(request.PostCommitActions, CanonicalPostCommitActions);

        var section = sessionId.Length > 0 && conversationId.Length > 0 && mode.Length > 0 && convState.Length > 0;
        var hasGlossary = glossaryState == "Selected" && glossary.Length > 0 && glossary != "None";
        if (!hasGlossary)
        {
            glossaryDrawer = string.Empty;
            glossaryRows.Clear();
            commitActions.Remove("Inspect glossary");
            postActions.Remove("Inspect glossary");
        }

        var canCommit = section && request.TranslationAvailable && !request.TranslationChangesWidenPermissions &&
            sourceLanguage.Length > 0 && correctedDraft.Length > 0 && targets.Count > 0 &&
            targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() == targets.Count &&
            CanonicalDirections.Contains(direction, StringComparer.Ordinal);
        var failed = !string.IsNullOrWhiteSpace(request.TranslationFailure);
        var hasResult = canCommit && !failed && committedText == correctedDraft &&
            MatchesTargets(targets, outputs);
        var translationState = !request.TranslationAvailable ? "Unavailable" : failed ? "Failed"
            : hasResult ? "Committed" : !canCommit || outputs.Count > 0 ? "Review required"
            : action == "CommitCorrectedTurn" ? "Pending" : "Ready";
        if (hasResult)
            partialHypothesis = string.Empty;
        else
        {
            committedText = string.Empty;
            outputs.Clear();
            postActions.Remove("Save translated note");
        }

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
            (!hasGlossary || (glossaryDrawer.Length > 0 && glossaryRows.Count > 0));
        var correctedTurn = request.PartialRecognitionBlockReplaceableAndCorrectedTextarea &&
            request.CommitRequiresTargetLanguageAndNonEmptySource &&
            request.CommitReplacesHypothesisWithReviewedSourceAndDistinctOutputs &&
            request.SaveTranslatedNoteRetainsReviewedSourceAndTranslations &&
            request.PreResultHelperExplainsCaptionsDoNotEnableRetention &&
            request.UnsupportedTranslationUnavailableNotInvented &&
            partialLabel.Contains("Partial recognition", StringComparison.OrdinalIgnoreCase) &&
            partialLabel.Contains("replaceable", StringComparison.OrdinalIgnoreCase) &&
            correctedLabel.Length > 0 && hasResult &&
            commitActions.Contains("Commit corrected turn", StringComparer.Ordinal) &&
            committedLabel == "Committed source" &&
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
            SavingNotesTurnsOnRecordingOrRetention: false,
            TranslateSelectors: translateSelectors,
            SourceLanguage: sourceLanguage,
            DirectionOptions: directions,
            Direction: direction,
            TargetLanguages: targets,
            Glossary: glossary,
            GlossaryState: glossaryState,
            SpeakTranslatedOutput: request.TranslationAvailable && request.SpeakTranslatedOutput,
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
            TranslationChangesWidenPermissions: false,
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
            Message: mode == "Live Translate" ? $"Translation status — {translationState}." : mode,
            DateTimeOffset.UtcNow, translationState, canCommit && translationState is not ("Pending" or "Committed"), hasGlossary));
    }

    // A result must contain exactly one non-empty translation per requested language.
    private static bool MatchesTargets(IReadOnlyList<string> targets, IReadOnlyList<string> outputs)
    {
        if (outputs.Count != targets.Count) return false;
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var output in outputs)
        {
            var separator = output.IndexOf(':');
            if (separator <= 0 || string.IsNullOrWhiteSpace(output[(separator + 1)..]) ||
                !labels.Add(output[..separator].Trim())) return false;
        }
        foreach (var target in targets)
        {
            var locale = target.LastIndexOf(')');
            if (!labels.Remove(target) && (locale < 0 || !labels.Remove(target[..(locale + 1)]))) return false;
        }
        return true;
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();
}
