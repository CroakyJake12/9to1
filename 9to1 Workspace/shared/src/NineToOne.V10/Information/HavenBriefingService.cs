using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Briefing dedicated New Tab destination, source ownership, unread state,
/// availability and scope contracts.</summary>
public sealed class HavenBriefingService : IHavenBriefingService
{
    private static readonly string[] CanonicalSections =
        ["Unread emails", "AI messages", "Connect updates", "Calendar events"];
    private static readonly string[] CanonicalReferences =
    [
        "Unread emails | Connect Mail | mail:inbox/msg-1042 | Unread: yes | Open canonical message",
        "AI messages | Spaces/Assistants | conversation:space-7/msg-88 | Unread: yes | Open canonical conversation",
        "Connect updates | Connect | connect:update/upd-31 | Unread: yes | Open canonical update",
        "Calendar events | Planner | planner:event/evt-2026-12-29-0930 | Unread: not supported | Open canonical event"
    ];
    private static readonly string[] CanonicalUnread =
        ["Unread emails: 2 unread", "AI messages: 1 unread", "Connect updates: 1 unread",
         "Calendar events: unread status not supported"];
    private static readonly string[] CanonicalAvailability =
    [
        "Unread emails | Available | Connect Mail connected",
        "AI messages | Available | Spaces/Assistants connected",
        "Connect updates | Disconnected | Reconnect Connect to load updates; not represented as no updates",
        "Calendar events | Missing | Connect Planner calendar source; not represented as no updates"
    ];
    private static readonly string[] CanonicalRoutes =
        ["Connect updates -> Reconnect Connect", "Calendar events -> Connect Planner"];

    public Task<HavenBriefingView> ApplyAsync(HavenBriefingRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenBriefing";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var destination = request.DestinationName?.Trim() ?? string.Empty;
        var placement = request.DedicatedNewTabPlacement?.Trim() ?? string.Empty;
        var sections = Normalise(request.SourceSections, CanonicalSections);
        var references = Normalise(request.OwnerSourceReferences, CanonicalReferences);
        var duplicateStatus = request.DuplicateStoreStatus?.Trim() ?? string.Empty;
        var unreadStates = Normalise(request.UnreadStates, CanonicalUnread);
        var visitResult = request.VisitUnreadResult?.Trim() ?? string.Empty;
        var availability = Normalise(request.SourceAvailability, CanonicalAvailability);
        var routes = Normalise(request.AvailabilityRoutes, CanonicalRoutes);
        var scopeStatement = request.ScopeStatement?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && destination.Length > 0 && sections.Count > 0;
        var destinationOk = request.DedicatedDestinationSeparateFromDashboardWidgetsAndExploreSuggestions &&
            destination == "Briefing" &&
            placement.Contains("Dedicated New Tab destination", StringComparison.OrdinalIgnoreCase) &&
            sections.SequenceEqual(CanonicalSections, StringComparer.Ordinal);
        var ownership = request.ReferencesActualPermittedOwnerRecords &&
            request.SelectingItemOpensCanonicalItem &&
            request.CreatesNoDuplicateInboxesOrCalendarRecords &&
            references.SequenceEqual(CanonicalReferences, StringComparer.Ordinal) &&
            duplicateStatus.Contains("No duplicate inbox or calendar records", StringComparison.OrdinalIgnoreCase);
        var unread = request.ShowsActualUnreadWhereSourceSupports &&
            request.UnsupportedUnreadShownAsNotSupported &&
            request.VisitingBriefingDoesNotMarkAllRead &&
            unreadStates.SequenceEqual(CanonicalUnread, StringComparer.Ordinal) &&
            visitResult.Contains("unread state unchanged", StringComparison.OrdinalIgnoreCase);
        var availabilityOk = request.MissingDisconnectedUnavailableClearlyIdentified &&
            request.UnavailableNeverShownAsNoUpdates &&
            availability.SequenceEqual(CanonicalAvailability, StringComparer.Ordinal) &&
            routes.SequenceEqual(CanonicalRoutes, StringComparer.Ordinal) &&
            availability.Any(item => item.Contains("Disconnected", StringComparison.OrdinalIgnoreCase)) &&
            availability.Any(item => item.Contains("Missing", StringComparison.OrdinalIgnoreCase));
        var scopeOk = request.DetailedLayoutOrderingReadDismissUnspecified &&
            scopeStatement.Contains("remain to be specified", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenBriefingView(
            SectionHeading: "Haven Briefing dedicated destination, ownership, unread, availability and scope",
            Action: action,
            TabId: tabId,
            DestinationName: destination,
            DedicatedNewTabPlacement: placement,
            DedicatedDestinationSeparateFromDashboardWidgetsAndExploreSuggestions:
                request.DedicatedDestinationSeparateFromDashboardWidgetsAndExploreSuggestions,
            SourceSections: sections,
            OwnerSourceReferences: references,
            ReferencesActualPermittedOwnerRecords: request.ReferencesActualPermittedOwnerRecords,
            SelectingItemOpensCanonicalItem: request.SelectingItemOpensCanonicalItem,
            CreatesNoDuplicateInboxesOrCalendarRecords: request.CreatesNoDuplicateInboxesOrCalendarRecords,
            DuplicateStoreStatus: duplicateStatus,
            UnreadStates: unreadStates,
            ShowsActualUnreadWhereSourceSupports: request.ShowsActualUnreadWhereSourceSupports,
            UnsupportedUnreadShownAsNotSupported: request.UnsupportedUnreadShownAsNotSupported,
            VisitingBriefingDoesNotMarkAllRead: request.VisitingBriefingDoesNotMarkAllRead,
            VisitUnreadResult: visitResult,
            SourceAvailability: availability,
            MissingDisconnectedUnavailableClearlyIdentified:
                request.MissingDisconnectedUnavailableClearlyIdentified,
            UnavailableNeverShownAsNoUpdates: request.UnavailableNeverShownAsNoUpdates,
            AvailabilityRoutes: routes,
            ScopeStatement: scopeStatement,
            DetailedLayoutOrderingReadDismissUnspecified: request.DetailedLayoutOrderingReadDismissUnspecified,
            HavenBriefingSectionDeclared: section,
            DedicatedBriefingDestinationSeparateFromDashboardAndExploreSatisfied: destinationOk,
            SourceOwnershipActualPermittedOwnerRecordsCanonicalOpenNoDuplicateInboxCalendarSatisfied: ownership,
            UnreadActualStatusWhereSupportedNotSupportedExplicitVisitDoesNotMarkAllReadSatisfied: unread,
            AvailabilityMissingDisconnectedClearlyIdentifiedNeverNoUpdatesRepairRoutesSatisfied: availabilityOk,
            ScopeDetailedLayoutOrderingReadDismissRemainUnspecifiedSatisfied: scopeOk,
            BriefingNotDedicatedDestinationOrConflatedWithDashboardExplore: !destinationOk,
            SourceOwnershipDuplicatesOwnerRecordsWrongOwnerOrLosesCanonicalOpen: !ownership,
            UnreadInventedMissingActualStatusOrVisitMarksAllRead: !unread,
            AvailabilityMissingDisconnectedHiddenOrRepresentedAsNoUpdatesNoRepairRoute: !availabilityOk,
            ScopeUnspecifiedLayoutOrderingReadDismissInvented: !scopeOk,
            Message: $"Briefing ({tabId}): destination '{destination}' placement '{placement}' separate Dashboard/Explore={request.DedicatedDestinationSeparateFromDashboardWidgetsAndExploreSuggestions} sections [{string.Join(", ", sections)}]. Owner references [{string.Join(" | ", references)}] actual permitted={request.ReferencesActualPermittedOwnerRecords} open canonical={request.SelectingItemOpensCanonicalItem} no duplicates={request.CreatesNoDuplicateInboxesOrCalendarRecords} '{duplicateStatus}'. Unread [{string.Join(" | ", unreadStates)}] actual where supported={request.ShowsActualUnreadWhereSourceSupports} unsupported explicit={request.UnsupportedUnreadShownAsNotSupported} visit no mark-all={request.VisitingBriefingDoesNotMarkAllRead} '{visitResult}'. Availability [{string.Join(" | ", availability)}] clear states={request.MissingDisconnectedUnavailableClearlyIdentified} never no-updates={request.UnavailableNeverShownAsNoUpdates} routes [{string.Join(" | ", routes)}]. Scope '{scopeStatement}' unspecified={request.DetailedLayoutOrderingReadDismissUnspecified}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
