using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed record HomeBriefingSource(HavenNotificationService? Notifications, IPlannerRepository? Calendar,
    Func<CancellationToken, Task> Admit);

internal sealed partial class UnifiedHomePage
{
    internal HomeBriefingSource? Briefing { get; init; }
    private bool _readingBriefing;
    private IReadOnlyList<AppContentAddress> _briefingLinks = [];

    private void ClearBriefing()
    {
        _briefingLinks = [];
        _railBindings.Set("briefing.messages", Array.Empty<object>());
        _railBindings.Set("briefing.agenda", Array.Empty<object>());
        // The binding store coalesces equal values, but dispatch authorises
        // the actual object issued for this refresh. Retire both together.
        _railBindings.Set("briefing.planner", null);
        _railBindings.Set("briefing.canOpenPlanner", false);
        _railBindings.Set("briefing.messageNote", string.Empty);
        _railBindings.Set("briefing.agendaNote", string.Empty);
    }

    private async Task RefreshBriefingAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (_readingBriefing || _section != "briefing") return;
        ClearBriefing();
        _railBindings.Set("briefing.updated", "Checking for updates…");
        _readingBriefing = true;
        try
        {
            if (Briefing is not { } source)
            {
                _railBindings.Set("briefing.updated", "Briefing is unavailable in this profile.");
                return;
            }
            var now = DateTimeOffset.Now;
            var messages = new List<Dictionary<string, object?>>();
            var events = new List<Dictionary<string, object?>>();
            var links = new List<AppContentAddress>();
            var messageNote = "Messages are unavailable.";
            var agendaNote = "Calendar is unavailable.";
            await original.AwaitAsync(source.Admit(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            if (source.Notifications is { } notifications)
            {
                try
                {
                    var recent = await original.AwaitAsync(notifications.GetRecentAsync(50, false, token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    foreach (var notice in recent.Where(item => !item.IsDismissed && !item.IsRead &&
                        item.Kind == HavenNotificationKind.ResponseReady && item.Target.ConversationId.HasValue).Take(8))
                    {
                        if (notice.Target.ConversationId is not { } conversation || conversation == Guid.Empty) continue;
                        var address = AppContentAddress.Parse($"9to1://spaces/chat/{conversation:D}");
                        links.Add(address);
                        messages.Add(new()
                        {
                            ["Key"] = notice.Id.ToString("D"), ["Title"] = notice.Title,
                            ["When"] = "Spaces · " + notice.UpdatedAt.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.CurrentCulture),
                            ["Target"] = address
                        });
                    }
                    messageNote = messages.Count == 0 ? "No unread replies in recent notifications." : string.Empty;
                }
                catch (Exception error) when (error is IOException or System.Data.Common.DbException or NotSupportedException)
                {
                    messageNote = "Couldn’t load recent messages. Refresh to try again.";
                }
            }
            if (source.Calendar is { } planner)
            {
                try
                {
                    await original.AwaitAsync(source.Admit(token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    var calendars = await original.AwaitAsync(planner.GetCalendarsAsync(true, token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    var visible = calendars.Where(calendar => calendar.IsVisible).ToDictionary(calendar => calendar.Id);
                    agendaNote = "No visible calendars.";
                    if (visible.Count > 0)
                    {
                        var entries = await original.AwaitAsync(planner.GetEventsAsync(now, now.AddDays(7), null, token));
                        if (!original.IsAcceptedPublicationCurrent) return;
                        foreach (var item in entries.Where(entry => entry.DeletedAt is null && visible.ContainsKey(entry.CalendarId) && entry.EndsAt >= now)
                            .OrderBy(entry => entry.StartsAt).Take(8))
                            events.Add(new()
                            {
                                // Each occurrence of a series shares the event ID.
                                ["Key"] = $"{item.Id:D}:{item.StartsAt.UtcTicks}", ["Title"] = item.Title,
                                ["When"] = (item.IsAllDay ?
                                    TimeZoneInfo.ConvertTime(item.StartsAt, TimeZoneInfo.FindSystemTimeZoneById(item.TimeZoneId))
                                        .ToString("ddd d MMM", CultureInfo.CurrentCulture) + " · All day" :
                                    item.StartsAt.ToLocalTime().ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture)) +
                                    " · " + visible[item.CalendarId].Name
                            });
                        agendaNote = events.Count == 0 ? "No events in the next seven days." : "Next seven days · Planner";
                    }
                }
                catch (Exception error) when (error is IOException or System.Data.Common.DbException or NotSupportedException
                    or TimeZoneNotFoundException or InvalidTimeZoneException)
                {
                    agendaNote = "Couldn’t load your calendar. Refresh to try again.";
                }
            }
            await original.AwaitAsync(source.Admit(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            var planId = BuiltInModeSeed.Modes.Single(item => item.Key == "plan").Id;
            var registered = await original.AwaitAsync(_modes.GetModeByIdAsync(planId, token));
            if (!original.IsAcceptedPublicationCurrent) return;
            if (source.Calendar is not null && registered is { Key: "plan", IsEnabled: true } &&
                _shortcutAppAvailable?.Invoke(registered) == true)
            {
                var plannerAddress = AppContentAddress.Parse("9to1://plan");
                links.Add(plannerAddress);
                _railBindings.Set("briefing.planner", plannerAddress);
                _railBindings.Set("briefing.canOpenPlanner", true);
            }
            _briefingLinks = links;
            _railBindings.Set("briefing.messages", messages);
            _railBindings.Set("briefing.messageNote", messageNote);
            _railBindings.Set("briefing.hasMessageNote", messageNote.Length > 0);
            _railBindings.Set("briefing.agenda", events);
            _railBindings.Set("briefing.agendaNote", agendaNote);
            _railBindings.Set("briefing.updated", $"Checked at {DateTimeOffset.Now:HH:mm}");
        }
        catch (UnauthorizedAccessException)
        {
            if (original.IsAcceptedPublicationCurrent) _railBindings.Set("briefing.updated", "Reopen Briefing with the current profile.");
        }
        finally
        {
            _readingBriefing = false;
            if (original.IsAcceptedPublicationCurrent) _loader.RefreshBindings();
        }
    }
}
