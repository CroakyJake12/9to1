using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>Reuses the existing Planner widget source. Dashboard owns visibility and placement;
/// the former Explore placement is consulted only for its exact calendar selection.</summary>
internal sealed class DashboardUpNextProvider(NewTabWidgetSources plannerSource, NewTabLayoutPreferences legacyLayout)
    : IDashboardTileProvider
{
    internal const string Key = "planner-up-next";
    public DashboardTileDefinition Definition { get; } =
        new(Key, "Up next", "Upcoming events from your visible Planner calendars.", "calendar", "planner",
            string.Empty, DashboardTileSize.Standard, 30) { DefaultVisible = false };

    public async Task<DashboardTileData> GetDataAsync(DashboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        var saved = (await legacyLayout.ReadAsync(cancellationToken).ConfigureAwait(false)).Layout;
        var source = saved.Widgets.FirstOrDefault(item => item.Id == "up-next")?.SourceId
            ?? "planner:calendar";
        var content = await plannerSource.ReadCalendarForDashboardAsync(source, cancellationToken).ConfigureAwait(false);
        if (content.Items.FirstOrDefault() is not { } next)
            return new DashboardTileData("Planner", content.Status);
        return new DashboardTileData(next.Title, next.Detail);
    }
}
