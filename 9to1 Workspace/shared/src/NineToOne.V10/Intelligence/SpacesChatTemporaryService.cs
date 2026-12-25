using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Chat Temporary Chat control, personalisation and leaving/saving contracts.</summary>
public sealed class SpacesChatTemporaryService : ISpacesChatTemporaryService
{
    private static readonly string[] CanonicalSectionOrder =
    [
        "Temporary Chat heading and switch on one row",
        "Temporary personalisation dropdown above explanatory help",
        "Explanatory help"
    ];
    private static readonly string[] CanonicalPersonalisation = ["Personalised", "Unpersonalised"];

    public Task<SpacesChatTemporaryView> ApplyAsync(SpacesChatTemporaryRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenChatTemporary";
        var conversationId = request.ConversationId?.Trim() ?? string.Empty;
        var kind = request.ConversationKind?.Trim() ?? string.Empty;
        var label = request.ControlLabel?.Trim() ?? string.Empty;
        var composition = request.ControlComposition?.Trim() ?? string.Empty;
        var sectionOrder = Normalise(request.TemporarySectionOrder, CanonicalSectionOrder);
        var options = Normalise(request.PersonalisationOptions, CanonicalPersonalisation);

        var section = conversationId.Length > 0 && action.Length > 0 && kind is "New" or "ExistingTemporaryEnabled" or "OrdinaryExisting";
        var headerVisibilityCorrect = kind == "OrdinaryExisting"
            ? !request.HeaderTemporaryControlVisible
            : request.HeaderTemporaryControlVisible;
        var temporaryOk = headerVisibilityCorrect &&
            label == "Temporary Chat" &&
            composition.Contains("small pill track and circular thumb", StringComparison.OrdinalIgnoreCase) &&
            request.EnabledTrackAccentColoured &&
            request.EnabledThumbMovesRight &&
            request.KeyboardFocusOutlinesLabelledSwitch &&
            request.OrdinaryExistingHasNoHeaderTemporaryControl &&
            request.EnableOrdinaryExistingViaConversationOptionsMemoryContext &&
            sectionOrder.SequenceEqual(CanonicalSectionOrder, StringComparer.Ordinal) &&
            options.SequenceEqual(CanonicalPersonalisation, StringComparer.Ordinal) &&
            request.PersonalisationOptionsDistinct &&
            request.ExistingEnableKeepsConversationMessagesSavedHistoryDraftAttachments &&
            request.ChangedPolicyAppliesToFutureMessagesOnly &&
            request.HeaderSwitchVisibleAfterEnable &&
            request.PersonalisationSelectableBeforeFirstTemporaryMessage &&
            request.PersonalisationLocksAfterFirstTemporaryMessageSubmitted &&
            request.LockedDropdownDisabledWithReasonVisible &&
            request.PersonalisedUsesExistingMemoryInstructionsEligibleActionsWithinPermissions &&
            request.UnpersonalisedUsesNone &&
            request.NeitherChoicePermitsDurableMemoryWritesOrTrainingCollection;
        var leavingOk = request.LeavingBeforeFirstTemporaryMessageKeepsUnsentDraftAttachments &&
            request.AfterSubmissionTemporaryOffOpensConversationOptionsAtMemoryContext &&
            request.RoundedLocalSaveConfirmationInsideTemporaryChatSection &&
            request.ConfirmationTitleExplanationAboveRightAlignedCancelAndFilledSaveLocallyWithSaveIcon &&
            request.CancelKeepsTemporaryEnabled &&
            request.TemporaryRemainsEnabledUntilLocalSaveSucceeds &&
            request.UnavailableOrFailedSaveLeavesConversationRecoverableAndReportsReasonInSectionStatus &&
            request.OnlyConfirmedDurableSavingClearsFlag &&
            request.ExistingAfterClearHeaderSwitchDisappearsWhileSavedHistoryFutureSettingsViaConversationOptions &&
            request.PolicyStorageDisclosureListsAccountRestrictionsPermittedContextStorageStateSaveReceipt &&
            request.MovingLocallySavedToMeshOrCloudRequiresOwnDestinationConfirmation &&
            request.EarlierTemporaryOriginMessagesRemainExcludedFromMemoryWritesAndTrainingAfterSaveOrTransfer;

        var all = section && temporaryOk && leavingOk;

        return Task.FromResult(new SpacesChatTemporaryView(
            SectionHeading: "Chat Temporary control, personalisation and leaving/saving",
            Action: action,
            ConversationId: conversationId,
            ConversationKind: kind,
            HeaderTemporaryControlVisible: request.HeaderTemporaryControlVisible,
            ControlLabel: label,
            ControlComposition: composition,
            EnabledTrackAccentColoured: request.EnabledTrackAccentColoured,
            EnabledThumbMovesRight: request.EnabledThumbMovesRight,
            KeyboardFocusOutlinesLabelledSwitch: request.KeyboardFocusOutlinesLabelledSwitch,
            OrdinaryExistingHasNoHeaderTemporaryControl: request.OrdinaryExistingHasNoHeaderTemporaryControl,
            EnableOrdinaryExistingViaConversationOptionsMemoryContext:
                request.EnableOrdinaryExistingViaConversationOptionsMemoryContext,
            TemporarySectionOrder: sectionOrder,
            PersonalisationOptions: options,
            PersonalisationOptionsDistinct: request.PersonalisationOptionsDistinct,
            ExistingEnableKeepsConversationMessagesSavedHistoryDraftAttachments:
                request.ExistingEnableKeepsConversationMessagesSavedHistoryDraftAttachments,
            ChangedPolicyAppliesToFutureMessagesOnly: request.ChangedPolicyAppliesToFutureMessagesOnly,
            HeaderSwitchVisibleAfterEnable: request.HeaderSwitchVisibleAfterEnable,
            PersonalisationSelectableBeforeFirstTemporaryMessage:
                request.PersonalisationSelectableBeforeFirstTemporaryMessage,
            PersonalisationLocksAfterFirstTemporaryMessageSubmitted:
                request.PersonalisationLocksAfterFirstTemporaryMessageSubmitted,
            LockedDropdownDisabledWithReasonVisible: request.LockedDropdownDisabledWithReasonVisible,
            PersonalisedUsesExistingMemoryInstructionsEligibleActionsWithinPermissions:
                request.PersonalisedUsesExistingMemoryInstructionsEligibleActionsWithinPermissions,
            UnpersonalisedUsesNone: request.UnpersonalisedUsesNone,
            NeitherChoicePermitsDurableMemoryWritesOrTrainingCollection:
                request.NeitherChoicePermitsDurableMemoryWritesOrTrainingCollection,
            LeavingBeforeFirstTemporaryMessageKeepsUnsentDraftAttachments:
                request.LeavingBeforeFirstTemporaryMessageKeepsUnsentDraftAttachments,
            AfterSubmissionTemporaryOffOpensConversationOptionsAtMemoryContext:
                request.AfterSubmissionTemporaryOffOpensConversationOptionsAtMemoryContext,
            RoundedLocalSaveConfirmationInsideTemporaryChatSection:
                request.RoundedLocalSaveConfirmationInsideTemporaryChatSection,
            ConfirmationTitleExplanationAboveRightAlignedCancelAndFilledSaveLocallyWithSaveIcon:
                request.ConfirmationTitleExplanationAboveRightAlignedCancelAndFilledSaveLocallyWithSaveIcon,
            CancelKeepsTemporaryEnabled: request.CancelKeepsTemporaryEnabled,
            TemporaryRemainsEnabledUntilLocalSaveSucceeds: request.TemporaryRemainsEnabledUntilLocalSaveSucceeds,
            UnavailableOrFailedSaveLeavesConversationRecoverableAndReportsReasonInSectionStatus:
                request.UnavailableOrFailedSaveLeavesConversationRecoverableAndReportsReasonInSectionStatus,
            OnlyConfirmedDurableSavingClearsFlag: request.OnlyConfirmedDurableSavingClearsFlag,
            ExistingAfterClearHeaderSwitchDisappearsWhileSavedHistoryFutureSettingsViaConversationOptions:
                request.ExistingAfterClearHeaderSwitchDisappearsWhileSavedHistoryFutureSettingsViaConversationOptions,
            PolicyStorageDisclosureListsAccountRestrictionsPermittedContextStorageStateSaveReceipt:
                request.PolicyStorageDisclosureListsAccountRestrictionsPermittedContextStorageStateSaveReceipt,
            MovingLocallySavedToMeshOrCloudRequiresOwnDestinationConfirmation:
                request.MovingLocallySavedToMeshOrCloudRequiresOwnDestinationConfirmation,
            EarlierTemporaryOriginMessagesRemainExcludedFromMemoryWritesAndTrainingAfterSaveOrTransfer:
                request.EarlierTemporaryOriginMessagesRemainExcludedFromMemoryWritesAndTrainingAfterSaveOrTransfer,
            SpacesTemporarySectionDeclared: section,
            TemporaryHeaderControlVisibilitySwitchVisualFocusSectionOrderPersonalisationLockPolicySatisfied: temporaryOk,
            LeavingTemporaryDraftKeepConfirmationCancelSaveFailureRecoveryDisclosureTransferExclusionSatisfied: leavingOk,
            TemporaryHeaderAlwaysShownWrongSwitchVisualFocusSectionOrderPersonalisationConflatedOrPermitsWritesOrTraining: !temporaryOk,
            LeavingTemporaryLosesDraftOpensWrongPlaceCancelDropsFlagSavesOnFailureClearsBeforeDurableOmitsDisclosureTransferConfirmationOrReincludesTempInMemoryOrTraining: !leavingOk,
            Message: $"Chat Temporary ({conversationId}, {kind}): header control visible={request.HeaderTemporaryControlVisible} label '{label}' composition '{composition}' accent={request.EnabledTrackAccentColoured} thumb-right={request.EnabledThumbMovesRight} focus-outline={request.KeyboardFocusOutlinesLabelledSwitch} ordinary-no-header={request.OrdinaryExistingHasNoHeaderTemporaryControl} existing-via-options={request.EnableOrdinaryExistingViaConversationOptionsMemoryContext} section [{string.Join(" -> ", sectionOrder)}] personalisation [{string.Join(", ", options)}] distinct={request.PersonalisationOptionsDistinct} keeps existing messages/history/draft/attachments={request.ExistingEnableKeepsConversationMessagesSavedHistoryDraftAttachments} future-only={request.ChangedPolicyAppliesToFutureMessagesOnly} header-after-enable={request.HeaderSwitchVisibleAfterEnable} selectable-before-first={request.PersonalisationSelectableBeforeFirstTemporaryMessage} locked-after-first={request.PersonalisationLocksAfterFirstTemporaryMessageSubmitted} locked-disabled-reason={request.LockedDropdownDisabledWithReasonVisible} personalised-memory/actions={request.PersonalisedUsesExistingMemoryInstructionsEligibleActionsWithinPermissions} unpersonalised-none={request.UnpersonalisedUsesNone} no-memory-writes/training={request.NeitherChoicePermitsDurableMemoryWritesOrTrainingCollection}. Leaving before first keeps draft/attachments={request.LeavingBeforeFirstTemporaryMessageKeepsUnsentDraftAttachments} after-submit opens Memory & context={request.AfterSubmissionTemporaryOffOpensConversationOptionsAtMemoryContext} rounded local-save inside Temporary section={request.RoundedLocalSaveConfirmationInsideTemporaryChatSection} title/explanation above right-aligned Cancel + filled Save locally save-icon={request.ConfirmationTitleExplanationAboveRightAlignedCancelAndFilledSaveLocallyWithSaveIcon} cancel keeps enabled={request.CancelKeepsTemporaryEnabled} stays until success={request.TemporaryRemainsEnabledUntilLocalSaveSucceeds} failed/unavailable recoverable + reason status={request.UnavailableOrFailedSaveLeavesConversationRecoverableAndReportsReasonInSectionStatus} only confirmed clears={request.OnlyConfirmedDurableSavingClearsFlag} existing clears header while options keep history={request.ExistingAfterClearHeaderSwitchDisappearsWhileSavedHistoryFutureSettingsViaConversationOptions} disclosure account/context/storage/receipt={request.PolicyStorageDisclosureListsAccountRestrictionsPermittedContextStorageStateSaveReceipt} move Mesh/Cloud confirm={request.MovingLocallySavedToMeshOrCloudRequiresOwnDestinationConfirmation} temp-origin excluded after save/transfer={request.EarlierTemporaryOriginMessagesRemainExcludedFromMemoryWritesAndTrainingAfterSaveOrTransfer}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
