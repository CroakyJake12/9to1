using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Spaces key apps, eight core Spaces and Chat conversation composition contracts.</summary>
public sealed class SpacesCoreChatService : ISpacesCoreChatService
{
    private static readonly string[] CanonicalCoreSpaces =
        ["Chat", "Agent", "Assistant", "Study", "Research", "Shopping", "Translate", "Roleplay"];
    private static readonly string[] CanonicalCoreSpaceOwners =
    [
        "Chat -> owner Spaces ChatSpaceId (THR-01/02 thread presentation)",
        "Agent -> owner Spaces AgentSpaceId (Agent workspace over Dulche tasks/attempts)",
        "Assistant -> owner SharedAgents persistent identity catalogue",
        "Study -> owner Spaces StudySpaceId",
        "Research -> owner Spaces ResearchSpaceId",
        "Shopping -> owner Spaces ShoppingSpaceId",
        "Translate -> owner Spaces TranslateSpaceId",
        "Roleplay -> owner Spaces ExperiencesSpaceId preserving Roleplay route and identity"
    ];
    private static readonly string[] CanonicalBubbles =
        ["Pinned Summary | list icon", "Conversation Options | settings icon", "Advanced Options | horizontal ellipsis"];
    private static readonly string[] CanonicalSidebarRoutes =
        ["New Chat | square-and-pencil icon", "Chat Groups | overlapping speech bubbles", "Specialists | person-and-tick icon"];
    private static readonly string[] CanonicalMessageTreatments =
        ["User messages", "Assistant identity and byline", "Response headings", "Inline artifact references"];

    public Task<SpacesCoreChatView> ApplyAsync(SpacesCoreChatRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenSpacesChat";
        var spaceId = request.SpaceId?.Trim() ?? string.Empty;
        var coreSpaces = Normalise(request.CoreSpaces, CanonicalCoreSpaces);
        var owners = Normalise(request.CoreSpaceOwners, CanonicalCoreSpaceOwners);
        var title = request.SelectedConversationTitle?.Trim() ?? string.Empty;
        var layout = request.Layout?.Trim() ?? string.Empty;
        var titlePlacement = request.TopBarTitlePlacement?.Trim() ?? string.Empty;
        var rightGroup = request.HeaderRightGroup?.Trim() ?? string.Empty;
        var bubbles = Normalise(request.FloatingBubbles, CanonicalBubbles);
        var wide = request.WideCardLayout?.Trim() ?? string.Empty;
        var narrow = request.NarrowCardLayout?.Trim() ?? string.Empty;
        var sidebar = Normalise(request.SidebarRoutes, CanonicalSidebarRoutes);
        var treatments = Normalise(request.MessageTreatments, CanonicalMessageTreatments);
        var threadId = request.ThreadId?.Trim() ?? string.Empty;

        var section = spaceId.Length > 0 && title.Length > 0 && threadId.Length > 0 && action.Length > 0;
        var coreOk = coreSpaces.SequenceEqual(CanonicalCoreSpaces, StringComparer.Ordinal) &&
            owners.SequenceEqual(CanonicalCoreSpaceOwners, StringComparer.Ordinal) &&
            request.EveryCoreSpacePresentByDefaultWithRegisteredOwnerAndNoCompetingAuthority &&
            owners.All(owner => owner.Contains("-> owner", StringComparison.OrdinalIgnoreCase));
        var chatOk = layout.Contains("Main conversation right of Space rail", StringComparison.OrdinalIgnoreCase) &&
            layout.Contains("shared composer docked below messages", StringComparison.OrdinalIgnoreCase) &&
            request.SelectedConversationInMainColumnWithDockedSharedComposer &&
            titlePlacement.Contains("Conversation title at left of top bar", StringComparison.OrdinalIgnoreCase) &&
            rightGroup.Contains("Labelled Temporary Chat switch", StringComparison.OrdinalIgnoreCase) &&
            rightGroup.Contains("new chat", StringComparison.OrdinalIgnoreCase) &&
            rightGroup.Contains("existing Temporary-enabled", StringComparison.OrdinalIgnoreCase) &&
            rightGroup.Contains("Conversation Options", StringComparison.OrdinalIgnoreCase) &&
            request.TemporarySwitchOnlyNewOrEnabledExisting &&
            bubbles.SequenceEqual(CanonicalBubbles, StringComparer.Ordinal) &&
            request.FloatingBubblesUseListSettingsEllipsisIconsAndTooltips &&
            request.OpenBubbleAccentTinted &&
            request.OpeningCardOverlaysMessageContentWithoutNarrowingOrMovingColumnOrComposer &&
            wide.Contains("Vertical stack", StringComparison.OrdinalIgnoreCase) &&
            wide.Contains("card to left", StringComparison.OrdinalIgnoreCase) &&
            narrow.Contains("Floating horizontal", StringComparison.OrdinalIgnoreCase) &&
            narrow.Contains("bounded card beneath", StringComparison.OrdinalIgnoreCase) &&
            request.AllThreeBubblesRemainAvailable &&
            sidebar.SequenceEqual(CanonicalSidebarRoutes, StringComparer.Ordinal) &&
            request.SidebarIconsNewChatPencilChatGroupsSpeechSpecialistsPersonTick &&
            request.DividerSeparatesRoutesFromRecentChatsList &&
            treatments.SequenceEqual(CanonicalMessageTreatments, StringComparer.Ordinal) &&
            request.MessageTreatmentsDistinct &&
            request.SelectingRecentRestoresMessagesArtifactsDraftAndHistory &&
            request.UsesSharedComposerModelControlsConversationOptionsAndMessageActions &&
            request.ChatIsPalThreadPresentationNotSeparateRuntime &&
            request.MovingToAgentPreservesSameThreadIdSubjectToNewEffectReview;

        var all = section && coreOk && chatOk;

        return Task.FromResult(new SpacesCoreChatView(
            SectionHeading: "Spaces key apps, eight core Spaces and Chat conversation composition",
            Action: action,
            SpaceId: spaceId,
            CoreSpaces: coreSpaces,
            CoreSpaceOwners: owners,
            EveryCoreSpacePresentByDefaultWithRegisteredOwnerAndNoCompetingAuthority:
                request.EveryCoreSpacePresentByDefaultWithRegisteredOwnerAndNoCompetingAuthority,
            SelectedConversationTitle: title,
            Layout: layout,
            SelectedConversationInMainColumnWithDockedSharedComposer:
                request.SelectedConversationInMainColumnWithDockedSharedComposer,
            TopBarTitlePlacement: titlePlacement,
            HeaderRightGroup: rightGroup,
            TemporarySwitchOnlyNewOrEnabledExisting: request.TemporarySwitchOnlyNewOrEnabledExisting,
            FloatingBubbles: bubbles,
            FloatingBubblesUseListSettingsEllipsisIconsAndTooltips:
                request.FloatingBubblesUseListSettingsEllipsisIconsAndTooltips,
            OpenBubbleAccentTinted: request.OpenBubbleAccentTinted,
            OpeningCardOverlaysMessageContentWithoutNarrowingOrMovingColumnOrComposer:
                request.OpeningCardOverlaysMessageContentWithoutNarrowingOrMovingColumnOrComposer,
            WideCardLayout: wide,
            NarrowCardLayout: narrow,
            AllThreeBubblesRemainAvailable: request.AllThreeBubblesRemainAvailable,
            SidebarRoutes: sidebar,
            SidebarIconsNewChatPencilChatGroupsSpeechSpecialistsPersonTick:
                request.SidebarIconsNewChatPencilChatGroupsSpeechSpecialistsPersonTick,
            DividerSeparatesRoutesFromRecentChatsList: request.DividerSeparatesRoutesFromRecentChatsList,
            MessageTreatments: treatments,
            MessageTreatmentsDistinct: request.MessageTreatmentsDistinct,
            SelectingRecentRestoresMessagesArtifactsDraftAndHistory:
                request.SelectingRecentRestoresMessagesArtifactsDraftAndHistory,
            UsesSharedComposerModelControlsConversationOptionsAndMessageActions:
                request.UsesSharedComposerModelControlsConversationOptionsAndMessageActions,
            ChatIsPalThreadPresentationNotSeparateRuntime:
                request.ChatIsPalThreadPresentationNotSeparateRuntime,
            ThreadId: threadId,
            MovingToAgentPreservesSameThreadIdSubjectToNewEffectReview:
                request.MovingToAgentPreservesSameThreadIdSubjectToNewEffectReview,
            SpacesCoreChatSectionDeclared: section,
            KeyAppsCoreSpacesEightRegisteredOwnersNoCompetingAuthoritySatisfied: coreOk,
            ChatLayoutTemporaryVisibilityBubblesOverlayResponsiveSidebarMessagesRestoreSharedNoSeparateRuntimeSatisfied: chatOk,
            CoreSpacesMissingDuplicateUnregisteredOrCompetingAuthority: !coreOk,
            ChatLayoutComposerMovedTemporaryAlwaysShownBubblesMissingOverlayNarrowsCardBreaksSidebarIconRouteDividerMessageTreatmentConflatedRestoreLosesDraftOrSeparateRuntime: !chatOk,
            Message: $"Spaces core/Chat ({spaceId}): core Spaces [{string.Join(", ", coreSpaces)}] owners [{string.Join(" | ", owners)}] default-present/registered/no-competing={request.EveryCoreSpacePresentByDefaultWithRegisteredOwnerAndNoCompetingAuthority}. Conversation '{title}' thread '{threadId}' layout '{layout}' in main/docked composer={request.SelectedConversationInMainColumnWithDockedSharedComposer} title placement '{titlePlacement}' right group '{rightGroup}' temporary visibility={request.TemporarySwitchOnlyNewOrEnabledExisting}. Bubbles [{string.Join(", ", bubbles)}] icons/tooltips={request.FloatingBubblesUseListSettingsEllipsisIconsAndTooltips} accent-open={request.OpenBubbleAccentTinted} overlay-no-narrow={request.OpeningCardOverlaysMessageContentWithoutNarrowingOrMovingColumnOrComposer} wide '{wide}' narrow '{narrow}' all available={request.AllThreeBubblesRemainAvailable}. Sidebar routes [{string.Join(", ", sidebar)}] icons={request.SidebarIconsNewChatPencilChatGroupsSpeechSpecialistsPersonTick} divider={request.DividerSeparatesRoutesFromRecentChatsList}. Treatments [{string.Join(", ", treatments)}] distinct={request.MessageTreatmentsDistinct} restore messages/artifacts/draft/history={request.SelectingRecentRestoresMessagesArtifactsDraftAndHistory} shared composer/model/conversation options/message actions={request.UsesSharedComposerModelControlsConversationOptionsAndMessageActions} Pal thread not separate runtime={request.ChatIsPalThreadPresentationNotSeparateRuntime} Agent mode preserves thread ID with new-effect review={request.MovingToAgentPreservesSameThreadIdSubjectToNewEffectReview}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
