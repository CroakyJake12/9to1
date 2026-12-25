namespace NineToOne.V10.Contracts;

/// <summary>Assistant catalogue Team message visibility presentation contract (s4.B.a.ii.3.6).</summary>
public sealed record SpacesTeamVisibilityRequest(
    string Action = "SetTeamVisibility",
    string SelectedVisibility = "Relevant",
    IReadOnlyList<string>? VisibilityOptions = null,
    string Label = "Team message visibility",
    bool SelectedChoiceFilledPrimaryOthersSofterSecondary = true,
    bool SentenceBelowNamesCurrentSelection = true,
    bool ButtonsRemainVisibleNotHoverOnly = true,
    bool FiltersTeamMessagePresentation = true,
    bool DoesNotRemoveConsequentialActivityRecords = true,
    bool DoesNotChangeTeamMembership = true,
    bool DoesNotShareAnotherAssistantPrivateMemory = true,
    bool IdentityConfigurationAndConversationPermissionsAvailableIndependently = true,
    bool PersistsAcrossCloseReopen = true,
    string Message = "Assistant catalogue Team message visibility");

public interface ISpacesTeamVisibilityService
{
    Task<SpacesTeamVisibilityView> ApplyAsync(SpacesTeamVisibilityRequest request, RequestContext ctx, CancellationToken ct = default);
}

public sealed record SpacesTeamVisibilityView(
    string SectionHeading,
    string Action,
    string SelectedVisibility,
    IReadOnlyList<string> VisibilityOptions,
    string Label,
    bool SelectedChoiceFilledPrimaryOthersSofterSecondary,
    bool SentenceBelowNamesCurrentSelection,
    bool ButtonsRemainVisibleNotHoverOnly,
    bool FiltersTeamMessagePresentation,
    bool DoesNotRemoveConsequentialActivityRecords,
    bool DoesNotChangeTeamMembership,
    bool DoesNotShareAnotherAssistantPrivateMemory,
    bool IdentityConfigurationAndConversationPermissionsAvailableIndependently,
    bool PersistsAcrossCloseReopen,
    bool SpacesTeamVisibilitySectionDeclared,
    bool TeamVisibilityHorizontalLabelledAllRelevantNoneSelectedPrimarySentenceVisibleNotHoverSatisfied,
    bool FiltersPresentationPreservesActivityMembershipPrivateMemoryIdentityAndPermissionsIndependentSatisfied,
    bool TeamVisibilityMissingOptionsWrongSelectionHoverOnlyOrMutatesActivityMembershipPrivateMemoryOrBlocksIdentityPermissions,
    string Message,
    DateTimeOffset At);
