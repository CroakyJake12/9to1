using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    private readonly HavenLayoutPreferences<HomeSidebarLayout>? _sidebarPreferences;
    private bool _openingSidebarItem;

    private void SidebarChanged(HavenLayoutPreferences<HomeSidebarLayout>.Snapshot snapshot)
    {
        if (IsAlive) _railBindings.Apply(snapshot.Value);
    }

    private async Task OpenSidebarLinkAsync(HomeSidebarItem entry, DesktopOriginalWorkLifetime.Original original,
        CancellationToken token)
    {
        if (_openingSidebarItem || _sidebarPreferences is not { } preferences ||
            !ReferenceEquals(_railBindings.Find(entry.Key), entry) || entry.BuiltIn || !entry.IsValid()) return;
        var visit = _selection;
        original.BindPublicationGuard(() => IsAlive && _selection == visit && ReferenceEquals(_railBindings.Find(entry.Key), entry));
        _openingSidebarItem = true;
        try
        {
            var saved = await original.AwaitAsync(preferences.ReadAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            if (!saved.Value.Items.Contains(entry))
            {
                Set(_status, "Text", "This shortcut changed. Reopen the sidebar editor to review it.");
                return;
            }
            var address = AppContentAddress.Parse(entry.Target!);
            if (entry.AppId is { } id)
            {
                var mode = await original.AwaitAsync(_modes.GetModeByIdAsync(id, token));
                if (!original.IsAcceptedPublicationCurrent) return;
                if (mode is null || mode.Id != id || _shortcutAppAvailable?.Invoke(mode) != true ||
                    HomeLaunchRouteResolver.Resolve(mode.Key).Authority != address.Authority)
                {
                    Set(_status, "Text", "This app is unavailable. Check the shortcut in Customise sidebar.");
                    return;
                }
            }
            // The ordinary browser and app owners still admit the specific destination.
            Set(_status, "Text", "");
            Queue(address, original, newTab: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (original.IsAcceptedPublicationCurrent)
                Set(_status, "Text", "This shortcut couldn’t be opened. Check the location in Customise sidebar.");
        }
        finally { _openingSidebarItem = false; }
    }
}
