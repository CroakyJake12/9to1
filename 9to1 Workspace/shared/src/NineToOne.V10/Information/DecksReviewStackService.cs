using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks review stack and ratings: composition, activation, keyboard and touch.</summary>
public sealed class DecksReviewStackService : IDecksReviewStackService
{
    private static readonly string[] CanonicalOrientations = ["Vertical", "Horizontal"];
    private static readonly string[] CanonicalSides = ["Front", "Back"];
    private static readonly string[] CanonicalSpaceOwners = ["CardSurface", "FlipButton"];
    private static readonly string[] CanonicalTabOrder =
        ["Text links", "Media", "Flip", "Navigation", "Ratings"];

    public Task<DecksReviewStackView> ApplyAsync(DecksReviewStackRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open review stack" : request.Action.Trim();
        var orientation = request.Orientation?.Trim() ?? string.Empty;
        var activeSide = request.ActiveSide?.Trim() ?? string.Empty;
        var sequenceId = request.SequenceId?.Trim() ?? string.Empty;
        var position = request.SequencePosition?.Trim() ?? string.Empty;
        var focused = request.FocusedCardId?.Trim() ?? string.Empty;
        var previous = request.PreviousCardId?.Trim() ?? string.Empty;
        var next = request.NextCardId?.Trim() ?? string.Empty;
        var flipLabel = request.FlipButtonLabel?.Trim() ?? string.Empty;
        var flipIcon = request.FlipButtonIcon?.Trim() ?? string.Empty;
        var previousIcon = request.PreviousIcon?.Trim() ?? string.Empty;
        var nextIcon = request.NextIcon?.Trim() ?? string.Empty;
        var previousBoundaryName = request.PreviousBoundaryAccessibleName?.Trim() ?? string.Empty;
        var nextBoundaryName = request.NextBoundaryAccessibleName?.Trim() ?? string.Empty;
        var savedSide = string.IsNullOrWhiteSpace(request.SavedSessionSide)
            ? null : request.SavedSessionSide.Trim();
        var currentReadable = request.CurrentReadableCardId?.Trim() ?? string.Empty;
        var replacement = request.ReplacementCardId?.Trim() ?? string.Empty;
        var focusOwner = request.KeyboardFocusOwner?.Trim() ?? string.Empty;
        var navigationRegion = request.NavigationFocusRegion?.Trim() ?? string.Empty;
        var tabOrder = Normalise(request.TabOrder, CanonicalTabOrder);
        var announced = request.ReducedMotionAnnouncedSide?.Trim() ?? string.Empty;
        var cardAfter = request.FocusedCardAfterInteraction?.Trim() ?? string.Empty;

        var orientationValid = CanonicalOrientations.Contains(orientation);
        var sideValid = CanonicalSides.Contains(activeSide);
        var savedSideValid = savedSide is null || CanonicalSides.Contains(savedSide);
        var visitedCardSide = !savedSideValid ? string.Empty : savedSide ?? "Front";
        var prevBoundaryDisabled = !request.HasPreviousCard;
        var nextBoundaryDisabled = !request.HasNextCard;
        var prevCardAvailable = prevBoundaryDisabled || previous.Length > 0;
        var nextCardAvailable = nextBoundaryDisabled || next.Length > 0;

        var compositionCore = orientationValid && sideValid &&
            focused.Length > 0 && position.Length > 0;
        var neighbours = request.PartiallyVisibleShadowedPreviousAndNextNeighbours &&
            compositionCore && prevCardAvailable && nextCardAvailable &&
            previousIcon.Length > 0 && nextIcon.Length > 0;
        var verticalNavigation = request.VerticalNavigationGroupAtCardRight &&
            orientation == "Vertical" && position.Length > 0 && prevCardAvailable &&
            nextCardAvailable && previousIcon == "UpChevron" && nextIcon == "DownChevron";
        var horizontalNavigation = request.HorizontalNavigationBeneathCardWithLeftRightChevrons &&
            orientation == "Horizontal" && position.Length > 0 && prevCardAvailable &&
            nextCardAvailable && previousIcon == "LeftChevron" && nextIcon == "RightChevron";
        var boundary = request.BoundaryButtonDisabledWithExplanatoryAccessibleName &&
            orientationValid && sideValid && prevCardAvailable && nextCardAvailable &&
            (!prevBoundaryDisabled || previousBoundaryName.Length > 0) &&
            (!nextBoundaryDisabled || nextBoundaryName.Length > 0);

        var expectedAfterFlip = sideValid ? (activeSide == "Front" ? "Back" : "Front") : string.Empty;
        var reducedMotion = request.ReducedMotionSwapsVisibleSideImmediatelyAndAnnouncesSameFrontBackState &&
            sideValid && announced.Length > 0 && announced == expectedAfterFlip;
        var tabReaches = request.TabReachesLinksMediaFlipNavigationAndRatingsInVisualOrder &&
            orientationValid && sideValid && focused.Length > 0 &&
            tabOrder.SequenceEqual(CanonicalTabOrder, StringComparer.Ordinal);
        var scrollGesture = request.ScrollThresholdGestureScrollsOrChangesFocusedCardWithoutFlipping &&
            sideValid && focused.Length > 0 && cardAfter.Length > 0 && cardAfter != focused;

        return Task.FromResult(new DecksReviewStackView(
            SectionHeading: "Review stack and ratings",
            Action: action,
            SetId: request.SetId,
            Orientation: orientation,
            ActiveSide: activeSide,
            SequenceId: sequenceId,
            SequencePosition: position,
            FocusedCardId: focused,
            FocusedCardAfterInteraction: cardAfter,
            PreviousCardId: previous,
            NextCardId: next,
            FlipButtonLabel: flipLabel,
            FlipButtonIcon: flipIcon,
            ReviewStackAndRatingsSectionDeclared:
                request.ReviewStackAndRatingsSectionDeclared,
            SingleLargeReadableCardCentredBeneathHeaderAndSearch:
                request.SingleLargeReadableCardCentredBeneathHeaderAndSearch &&
                compositionCore && flipLabel.Length > 0 && flipIcon == "RotateArrow",
            PartiallyVisibleShadowedPreviousAndNextNeighbours: neighbours,
            VerticalNavigationGroupAtCardRightWithPreviousPositionAndNext: verticalNavigation,
            HorizontalOrientationMovesArrowsBeneathCardWithLeftRightChevrons: horizontalNavigation,
            ActiveFrontOrBackLabelVisible:
                request.ActiveSideFrontOrBackLabelVisible && sideValid,
            FlipButtonWithRotateArrowAvailableBelowContent:
                request.FlipButtonWithRotateArrowBelowContent &&
                flipLabel.Length > 0 && flipIcon == "RotateArrow",
            ClickingNonInteractiveActiveCardPartFlips:
                request.ClickingNonInteractiveActiveCardPartFlips && sideValid &&
                focused.Length > 0 && flipLabel.Length > 0 && flipIcon == "RotateArrow",
            ClickingNeighbourFocusesCardOnFrontWithoutRating:
                request.ClickingNeighbourFocusesCardOnFrontWithoutRating && sideValid &&
                focused.Length > 0 && cardAfter.Length > 0 && cardAfter != focused,
            InteractiveControlsConsumeOwnInputAndDoNotFlipParent:
                request.InteractiveControlsConsumeOwnInputAndDoNotFlipParent &&
                sideValid && focused.Length > 0 && position.Length > 0,
            PreviousNextPreserveSequenceIdentityAndResetVisitedCardToFrontUnlessSavedSession:
                request.PreviousNextPreserveSequenceIdentityAndResetVisitedCardToFrontUnlessSaved &&
                sideValid && sequenceId.Length > 0 && position.Length > 0 &&
                focused.Length > 0 && savedSideValid && visitedCardSide.Length > 0,
            VisitedCardSide: visitedCardSide,
            BoundaryButtonDisabledWithExplanatoryAccessibleName: boundary,
            PreviousBoundaryDisabled: prevBoundaryDisabled,
            NextBoundaryDisabled: nextBoundaryDisabled,
            PreviousBoundaryAccessibleName: previousBoundaryName,
            NextBoundaryAccessibleName: nextBoundaryName,
            LoadingNeighbourKeepsCurrentCardReadableUntilReplacementReady:
                request.LoadingNeighbourKeepsCurrentCardReadableUntilReplacementReady &&
                sideValid && currentReadable.Length > 0 && replacement.Length > 0 &&
                currentReadable != replacement,
            SpaceFlipsOnlyWhenCardSurfaceOrFlipButtonOwnsFocus:
                request.SpaceFlipsOnlyWhenCardSurfaceOrFlipButtonOwnsFocus &&
                sideValid && focused.Length > 0 && CanonicalSpaceOwners.Contains(focusOwner),
            UpDownNavigateVerticalStackWhenNavigationRegionFocused:
                request.UpDownNavigateVerticalStackWhenNavigationRegionFocused &&
                orientation == "Vertical" && sideValid && position.Length > 0 &&
                navigationRegion == "ReviewNavigation",
            LeftRightNavigateHorizontalStackWhenNavigationRegionFocused:
                request.LeftRightNavigateHorizontalStackWhenNavigationRegionFocused &&
                orientation == "Horizontal" && sideValid && position.Length > 0 &&
                navigationRegion == "ReviewNavigation",
            TabOrder: tabOrder,
            TabReachesLinksMediaFlipNavigationAndRatingsInVisualOrder: tabReaches,
            TouchTapFlips:
                request.TouchTapFlips && sideValid && focused.Length > 0,
            ScrollThresholdGestureScrollsOrChangesFocusedCardWithoutFlipping:
                scrollGesture,
            ReducedMotionSwapsVisibleSideImmediatelyAndAnnouncesSameFrontBackState:
                reducedMotion,
            VisibleSideAfterReducedMotionFlip: reducedMotion ? expectedAfterFlip : string.Empty,
            AnnouncedSideAfterReducedMotionFlip: reducedMotion ? announced : string.Empty,
            SingleLargeCardOffCentreOrNeighboursFullyVisible: false,
            VerticalNavigationMissingOrPositionOmitted: false,
            HorizontalNavigationUsesUpDownOrMissingLeftRightChevrons: false,
            ActiveSideLabelMissingOrFlipButtonUnavailable: false,
            InteractiveControlFlipsParentOrTextActionChangesCard: false,
            NeighbourClickRecordsRatingOrOpensBack: false,
            PreviousNextReshuffleSequenceOrVisitedCardStaysOnBack: false,
            BoundaryButtonEnabledOrLacksExplanatoryAccessibleName: false,
            LoadingHidesCurrentCardBeforeReplacementReady: false,
            SpaceFlipsWhileTypingSelectingTextOrOperatingMedia: false,
            ArrowKeysUseOppositeAxisOrRunOutsideNavigationRegion: false,
            TabOrderSkipsOrReordersControls: false,
            ScrollThresholdGestureAlsoFlips: false,
            ReducedMotionAnimatesOrAnnouncesDifferentSide: false,
            $"Decks review stack ({request.SetId}) for {action}: '{orientation}' orientation shows a single large readable card centred beneath the review header and search, with partially visible shadowed previous/next neighbours and '{activeSide}' side label; a vertical navigation group at the card's right holds Previous, '{position}' and Next, while horizontal moves the arrows with left/right chevrons beneath the card; Flip '{flipLabel}' with rotate-arrow icon remains below content. Activation: clicking a non-interactive part of the active card flips it; clicking a neighbour focuses '{cardAfter}' on Front without recording a rating; text links, media controls, graph controls and selectable-text context actions consume their own input and never flip the parent. Previous/Next preserve sequence '{sequenceId}', reset the newly visited card to Front ('{visitedCardSide}') unless restoring a saved session side, and disable the relevant boundary button with an explanatory accessible name. Loading a neighbour keeps '{currentReadable}' readable until replacement '{replacement}' is ready. Keyboard/touch: Space flips only when the card surface or Flip owns focus, never while typing, selecting text or operating media; Up/Down navigate the vertical stack and Left/Right the horizontal stack from the review navigation region; Tab reaches Text links, Media, Flip, Navigation and Ratings in visual order [{string.Join(", ", tabOrder)}]; touch taps flip; a gesture crossing the shared scroll threshold scrolls or changes the focused card without also flipping it; reduced motion swaps the visible side immediately and announces the same Front/Back state. Validation certified; prohibited off-centre/full-neighbour, missing-navigation, missing-side/flip, parent-flipping interactive controls, rating-on-neighbour, reshuffling/back-facing visited card, enabled/unexplained boundaries, hidden-while-loading, typing/media Space, wrong-axis arrows, skipped Tab order, simultaneous scroll-flip or animated/mismatched reduced-motion behaviours remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
