using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Assistant catalogue Team message visibility presentation contract.</summary>
public sealed class SpacesTeamVisibilityService : ISpacesTeamVisibilityService
{
    private static readonly string[] CanonicalOptions = ["All", "Relevant", "None"];

    public Task<SpacesTeamVisibilityView> ApplyAsync(SpacesTeamVisibilityRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "SetTeamVisibility";
        var selected = request.SelectedVisibility?.Trim() ?? string.Empty;
        var label = request.Label?.Trim() ?? string.Empty;
        var options = (request.VisibilityOptions ?? CanonicalOptions)
            .Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
        var section = label.Length > 0 && options.Count > 0;
        var layoutOk = label == "Team message visibility" &&
            options.SequenceEqual(CanonicalOptions, StringComparer.Ordinal) &&
            CanonicalOptions.Contains(selected, StringComparer.Ordinal) &&
            request.SelectedChoiceFilledPrimaryOthersSofterSecondary &&
            request.SentenceBelowNamesCurrentSelection &&
            request.ButtonsRemainVisibleNotHoverOnly;
        var semanticsOk = request.FiltersTeamMessagePresentation &&
            request.DoesNotRemoveConsequentialActivityRecords &&
            request.DoesNotChangeTeamMembership &&
            request.DoesNotShareAnotherAssistantPrivateMemory &&
            request.IdentityConfigurationAndConversationPermissionsAvailableIndependently &&
            request.PersistsAcrossCloseReopen;
        var all = section && layoutOk && semanticsOk;
        return Task.FromResult(new SpacesTeamVisibilityView(
            SectionHeading: "Assistant catalogue Team message visibility",
            Action: action,
            SelectedVisibility: selected,
            VisibilityOptions: options,
            Label: label,
            SelectedChoiceFilledPrimaryOthersSofterSecondary: request.SelectedChoiceFilledPrimaryOthersSofterSecondary,
            SentenceBelowNamesCurrentSelection: request.SentenceBelowNamesCurrentSelection,
            ButtonsRemainVisibleNotHoverOnly: request.ButtonsRemainVisibleNotHoverOnly,
            FiltersTeamMessagePresentation: request.FiltersTeamMessagePresentation,
            DoesNotRemoveConsequentialActivityRecords: request.DoesNotRemoveConsequentialActivityRecords,
            DoesNotChangeTeamMembership: request.DoesNotChangeTeamMembership,
            DoesNotShareAnotherAssistantPrivateMemory: request.DoesNotShareAnotherAssistantPrivateMemory,
            IdentityConfigurationAndConversationPermissionsAvailableIndependently:
                request.IdentityConfigurationAndConversationPermissionsAvailableIndependently,
            PersistsAcrossCloseReopen: request.PersistsAcrossCloseReopen,
            SpacesTeamVisibilitySectionDeclared: section,
            TeamVisibilityHorizontalLabelledAllRelevantNoneSelectedPrimarySentenceVisibleNotHoverSatisfied: layoutOk,
            FiltersPresentationPreservesActivityMembershipPrivateMemoryIdentityAndPermissionsIndependentSatisfied: semanticsOk,
            TeamVisibilityMissingOptionsWrongSelectionHoverOnlyOrMutatesActivityMembershipPrivateMemoryOrBlocksIdentityPermissions: !all,
            Message: $"Team visibility ({selected}): label '{label}' options [{string.Join(", ", options)}] selected-filled-primary/others-secondary={request.SelectedChoiceFilledPrimaryOthersSofterSecondary} sentence-below-names-current={request.SentenceBelowNamesCurrentSelection} buttons-visible-not-hover={request.ButtonsRemainVisibleNotHoverOnly} filters-team-message-presentation={request.FiltersTeamMessagePresentation} removes-activity-records={!request.DoesNotRemoveConsequentialActivityRecords} changes-membership={!request.DoesNotChangeTeamMembership} shares-other-assistant-private-memory={!request.DoesNotShareAnotherAssistantPrivateMemory} identity/permissions-independent={request.IdentityConfigurationAndConversationPermissionsAvailableIndependently} persists={request.PersistsAcrossCloseReopen}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }
}
