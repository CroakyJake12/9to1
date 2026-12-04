using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Desktop.Services;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    private const string HomeSidebarPrefix = "home.sidebar-";
    private readonly HomeSidebarPreferences? _homeSidebar;
    private HomeSidebarPreferences.Snapshot? _homeSidebarSnapshot;
    private bool _homeSidebarOpen, _homeSidebarSaving;
    private string _homeSidebarStatus = string.Empty;

    private static readonly (HomeSidebarPlacement Placement, string Key, string Label)[] SidebarOptions =
    [
        (HomeSidebarPlacement.Dashboard, "dashboard", "Dashboard"),
        (HomeSidebarPlacement.Models, "models", "Models"),
        (HomeSidebarPlacement.Assistants, "assistants", "Assistants"),
        (HomeSidebarPlacement.Devices, "devices", "Your Devices"),
        (HomeSidebarPlacement.Files, "files", "Files"),
        (HomeSidebarPlacement.Specialists, "specialists", "Specialists")
    ];

    private bool SidebarOwnerAvailable(HomeSidebarPlacement placement) => placement switch
    {
        HomeSidebarPlacement.Assistants => _assistantsAvailable,
        HomeSidebarPlacement.Files => _createLibrary is not null,
        HomeSidebarPlacement.Specialists => _createSpecialists is not null,
        HomeSidebarPlacement.Devices => _request.Privacy == BrowserTabPrivacy.Standard,
        _ => true
    };

    private void PublishHomeSidebar()
    {
        var current = _homeSidebarSnapshot?.Preference ?? HomeSidebarPreference.Default;
        foreach (var (placement, key, _) in SidebarOptions)
            _railBindings.SetSidebar(key, current.Placements.HasFlag(placement) && SidebarOwnerAvailable(placement));
        _railBindings.SetSidebar("open", _homeSidebarOpen);
        _railBindings.SetSidebar("canOpen", _homeSidebar?.CanEdit == true && _homeSidebarSnapshot is not null);
        _railBindings.SetSidebar("canEdit", !_homeSidebarSaving);
        _railBindings.SetSidebar("status", _homeSidebarStatus);
        _railBindings.SetSidebar("hasStatus", _homeSidebarStatus.Length != 0);
        _railBindings.SetSidebar("options", SidebarOptions.Where(option => SidebarOwnerAvailable(option.Placement))
            .Select(option => new Dictionary<string, object?>
            {
                ["key"] = option.Key,
                ["automationId"] = "home-sidebar-toggle-" + option.Key,
                ["label"] = option.Label,
                ["shown"] = current.Placements.HasFlag(option.Placement),
                ["description"] = current.Placements.HasFlag(option.Placement)
                    ? $"Remove {option.Label} from the sidebar" : $"Add {option.Label} to the sidebar"
            }).ToArray());
    }

    private void SetCompactNavigationOpen(bool open, bool restoreFocus)
    {
        _railBindings.SetNavigationOpen(open);
        if (!restoreFocus) return;
        var target = open ? "home-newtab" : "home-navigation-toggle";
        FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.Name == target && button.IsEffectivelyVisible)?.Focus(NavigationMethod.Tab));
    }

    private void OnCompactNavigationKey(object? sender, KeyEventArgs args)
    {
        if (!IsAlive || !_railBindings.NavigationOpen || args.Key != Key.Escape) return;
        args.Handled = true;
        SetCompactNavigationOpen(false, restoreFocus: true);
    }

    private async Task LoadHomeSidebarAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (_homeSidebar is not { } owner) return;
        try
        {
            var snapshot = await original.AwaitAsync(owner.ReadAsync(token));
            if (!original.IsAcceptedPublicationCurrent) return;
            _homeSidebarSnapshot = snapshot;
            PublishHomeSidebar();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            if (original.IsAcceptedPublicationCurrent)
                Set(_status, "Text", "Saved sidebar preferences could not be read. They have not been changed.");
        }
    }

    private bool HomeSidebarActionAvailable(string command) =>
        _section == "newtab" && !_homeSidebarSaving && _homeSidebar?.CanEdit == true && _homeSidebarSnapshot is not null &&
        (command switch
        {
            HomeSidebarPrefix + "open" => !_homeSidebarOpen,
            HomeSidebarPrefix + "close" or HomeSidebarPrefix + "toggle" or HomeSidebarPrefix + "reset" => _homeSidebarOpen,
            _ => false
        });

    private async Task DispatchHomeSidebarAsync(string command, object? parameter,
        DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (!HomeSidebarActionAvailable(command) || _homeSidebar is not { } owner || _homeSidebarSnapshot is not { } snapshot) return;
        _homeSidebarStatus = string.Empty;
        if (command is HomeSidebarPrefix + "open" or HomeSidebarPrefix + "close")
        {
            _homeSidebarOpen = command == HomeSidebarPrefix + "open";
            PublishHomeSidebar();
            var focusId = _homeSidebarOpen ? "home-sidebar-edit-done" : "home-sidebar-edit-open";
            FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == focusId)?.Focus(NavigationMethod.Tab));
            return;
        }

        var placements = HomeSidebarPreference.Default.Placements;
        if (command == HomeSidebarPrefix + "toggle")
        {
            var option = SidebarOptions.FirstOrDefault(option => string.Equals(option.Key, parameter as string, StringComparison.Ordinal));
            if (option.Placement == HomeSidebarPlacement.None || !SidebarOwnerAvailable(option.Placement)) return;
            placements = snapshot.Preference.Placements ^ option.Placement;
        }
        if (placements == snapshot.Preference.Placements) return;
        _homeSidebarSaving = true;
        PublishHomeSidebar();
        try
        {
            var saved = await original.AwaitAsync(owner.SaveAsync(snapshot, snapshot.Preference with { Placements = placements }, token));
            if (!original.IsAcceptedPublicationCurrent) return;
            _homeSidebarSnapshot = saved.Current;
            if (!saved.Saved) _homeSidebarStatus = "The sidebar changed in another tab. Review it and try again.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            if (original.IsAcceptedPublicationCurrent) _homeSidebarStatus = "The sidebar could not be saved. Its last saved arrangement is still in use.";
        }
        finally
        {
            _homeSidebarSaving = false;
            if (original.IsAcceptedPublicationCurrent) PublishHomeSidebar();
        }
    }
}
