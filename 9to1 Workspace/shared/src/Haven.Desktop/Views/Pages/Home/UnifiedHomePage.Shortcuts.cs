using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    private const string NewTabShortcutPrefix = "home.newtab-shortcut-";
    private const string ShortcutAutomationPrefix = "new-tab-shortcut-tile-";
    private const string ShortcutEditAutomationPrefix = "new-tab-shortcut-edit-";
    private static readonly (string Target, string Label, string Icon)[] ShortcutDestinations =
    [
        (NewTabShortcutPlacement.Apps, "Apps", "apps"),
        (NewTabShortcutPlacement.Library, "Library", "library-shelves"),
        (NewTabShortcutPlacement.Dashboard, "Dashboard", "layout-dashboard"),
        (NewTabShortcutPlacement.Models, "Models", "cpu"),
        (NewTabShortcutPlacement.Events, "Events", "calendar"),
        (NewTabShortcutPlacement.Settings, "Settings", "settings")
    ];

    private readonly TextBox _shortcutName = new(), _shortcutAddress = new();
    private string? _editingShortcutId, _shortcutStatus;
    private NewTabShortcutPlacement? _shortcutExpected;
    private Task _shortcutReorderAction = Task.CompletedTask;
    private bool _shortcutEditorOpen, _shortcutCloseAfterRetry;
    private int _shortcutColumns = 1;
    private double _shortcutTileHeight = 80;

    private ImmutableArray<NewTabShortcutPlacement> SavedShortcuts =>
        EffectiveNewTabLayout.Shortcuts;
    private bool CanEditShortcuts => IsAlive && _section == "newtab" && CanCustomiseNewTab && CanChangeNewTabLayout;
    private bool ShortcutProjectionCanAdd => CanCustomiseNewTab && SavedShortcuts.Length < NewTabShortcutPlacement.MaximumCount;
    private bool ShortcutSurfaceOpen => _shortcutEditorOpen || _shortcutPickerOpen;

    private void RegisterNewTabShortcuts()
    {
        if (_newTabClock is null) return;
        _loader.BindAuthoredControl("home-newtab-shortcut-name", _ => _shortcutName);
        _loader.BindAuthoredControl("home-newtab-shortcut-target", _ => _shortcutAddress);
        AddHandler(KeyDownEvent, OnNewTabShortcutKey, RoutingStrategies.Tunnel);
        RegisterNewTabShortcutContextMenu();
        SizeChanged += OnShortcutPickerSizeChanged;
        RegisterNewTabShortcutDrag();
        PublishNewTabShortcuts();
    }

    private bool NewTabShortcutActionAvailable(string operation)
    {
        if (_section != "newtab" || _checkingShortcutApp) return false;
        return operation[NewTabShortcutPrefix.Length..] switch
        {
            "open" => !ShortcutSurfaceOpen && _shortcutContextMenu is null,
            "add" => CanOpenNewTabShortcutEditor && ShortcutProjectionCanAdd,
            "edit" => CanOpenNewTabShortcutEditor && IsNewTabCustomising,
            "options" => CanOpenNewTabShortcutEditor,
            "picker-close" => CanCloseShortcutPicker,
            "picker-custom" or "pick" => _shortcutPickerOpen && CanEditShortcuts && ShortcutProjectionCanAdd,
            "picker-retry" or "picker-revert" => _shortcutPickerOpen && !NewTabLayoutBusy &&
                _retryNewTabLayout is not null && _shortcutPendingPick is not null,
            "retry" or "revert" => _shortcutEditorOpen && !NewTabLayoutBusy && _retryNewTabLayout is not null,
            "cancel" or "save" or "choose" => _shortcutEditorOpen && CanEditShortcuts && !_shortcutIconsOpen,
            "move-up" => _shortcutEditorOpen && CanEditShortcuts && !_shortcutIconsOpen && CanMoveShortcut(_editingShortcutId, -1),
            "move-down" => _shortcutEditorOpen && CanEditShortcuts && !_shortcutIconsOpen && CanMoveShortcut(_editingShortcutId, 1),
            "remove" or "icon-open" => _shortcutEditorOpen && CanEditShortcuts && !_shortcutIconsOpen && _editingShortcutId is not null,
            "icon-select" or "icon-default" or "icon-apply" or "icon-cancel" => _shortcutIconsOpen && CanEditShortcuts,
            _ => false
        };
    }

    private async Task DispatchNewTabShortcutAsync(string operation, object? parameter,
        DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (!NewTabShortcutActionAvailable(operation)) return;
        var id = parameter as string;
        switch (operation[NewTabShortcutPrefix.Length..])
        {
            case "open":
                if (SavedShortcuts.FirstOrDefault(shortcut => shortcut.Id == id) is { } target)
                    await OpenNewTabShortcutAsync(target, original, token);
                return;
            case "add":
                var visit = _selection;
                await RefreshShortcutAppsAsync(original, token);
                if (original.IsAcceptedPublicationCurrent && _selection == visit && NewTabShortcutActionAvailable(operation)) OpenShortcutPicker();
                return;
            case "picker-close": CloseShortcutPicker(); return;
            case "picker-custom":
                HideShortcutPicker();
                _shortcutAddressFromPicker = true;
                OpenNewTabShortcutEditor(null);
                return;
            case "pick": await AddShortcutCandidateAsync(id, original, token); return;
            case "picker-retry":
                await RetryNewTabLayoutAsync(original, token);
                if (original.IsAcceptedPublicationCurrent) CompleteShortcutPick();
                return;
            case "picker-revert":
                _newTabLayoutPreview = null;
                _retryNewTabLayout = null;
                _newTabEditorStatus = _shortcutPickerStatus = null;
                _shortcutPendingPick = null;
                await RefreshNewTabLayoutAsync(original, token);
                if (original.IsAcceptedPublicationCurrent) FocusShortcutPicker("home-newtab-shortcut-picker-search");
                return;
            case "edit":
                if (SavedShortcuts.FirstOrDefault(shortcut => shortcut.Id == id) is { } selected)
                    OpenNewTabShortcutEditor(selected);
                return;
            case "options":
                if (id is not null && FindShortcutContextAnchor(id) is { } anchor)
                    ShowShortcutContextMenu(anchor, id, fromPointer: false);
                return;
            case "icon-open": OpenShortcutIcons(); return;
            case "icon-select": if (id is not null) SelectShortcutIcon(id); return;
            case "icon-default": SelectShortcutIcon(null); return;
            case "icon-apply": await ApplyShortcutIconAsync(original, token); return;
            case "icon-cancel": CloseShortcutIcons(); return;
            case "choose":
                var choice = ShortcutDestinations.FirstOrDefault(destination => destination.Target == id);
                if (choice.Target is not null && IsShortcutTargetAvailable(choice.Target))
                {
                    _shortcutAddress.Text = choice.Target;
                    if (string.IsNullOrWhiteSpace(_shortcutName.Text)) _shortcutName.Text = choice.Label;
                    _shortcutStatus = null;
                    PublishNewTabShortcuts();
                }
                return;
            case "cancel": CloseNewTabShortcutEditor(); return;
            case "save": await SaveNewTabShortcutAsync(original, token); return;
            case "remove":
                var removed = _editingShortcutId;
                await ChangeNewTabLayoutAsync(layout => layout with
                {
                    Shortcuts = layout.Shortcuts.RemoveAll(shortcut => shortcut.Id == removed)
                }, original, token);
                if (original.IsAcceptedPublicationCurrent) CompleteNewTabShortcutChange(close: true);
                return;
            case "move-up": case "move-down":
                if (_editingShortcutId is { } edited)
                    await MoveNewTabShortcutAsync(edited, operation.EndsWith("up", StringComparison.Ordinal) ? -1 : 1,
                        original, token, focusShortcut: null);
                return;
            case "retry":
                await RetryNewTabLayoutAsync(original, token);
                if (original.IsAcceptedPublicationCurrent)
                {
                    if (_shortcutIconPending) CompleteShortcutIconChange();
                    else CompleteNewTabShortcutChange(_shortcutCloseAfterRetry);
                }
                return;
            case "revert":
                _newTabLayoutPreview = null; _retryNewTabLayout = null; _newTabEditorStatus = null;
                await RefreshNewTabLayoutAsync(original, token);
                if (original.IsAcceptedPublicationCurrent)
                {
                    if (_shortcutIconsOpen) CloseShortcutIcons();
                    else CloseNewTabShortcutEditor();
                }
                return;
        }
    }

    private async Task OpenNewTabShortcutAsync(NewTabShortcutPlacement shortcut,
        DesktopOriginalWorkLifetime.Original original, CancellationToken token, bool openInNewTab = false)
    {
        if (IsNewTabCustomising)
        {
            OpenNewTabShortcutEditor(shortcut);
            return;
        }
        if (!IsShortcutAvailable(shortcut) || !await IsShortcutAppCurrentAsync(shortcut, original, token)) return;
        // Older shortcut records use the permanent Home address for Apps.
        // Keep those records intact and resolve the explicit Apps location.
        var target = AppContentAddress.Parse(shortcut.Target == NewTabShortcutPlacement.Apps
            ? "browse://home/apps" : shortcut.Target);
        token.ThrowIfCancellationRequested();
        if (openInNewTab)
        {
            Queue(target, original, newTab: true);
            return;
        }
        switch (shortcut.Target)
        {
            case NewTabShortcutPlacement.Apps when _request.Address.Authority == "home":
                await SelectAsync("apps", original, token); break;
            case NewTabShortcutPlacement.Events: await SelectAsync("events", original, token); break;
            case NewTabShortcutPlacement.Dashboard: await OpenDashboardAsync(original, token); break;
            default: Queue(target, original, newTab: false); break;
        }
    }

    private bool IsShortcutTargetAvailable(string address) => address switch
    {
        NewTabShortcutPlacement.Library => _createLibrary is not null,
        NewTabShortcutPlacement.Events => _createEvents is not null,
        NewTabShortcutPlacement.Settings => _createSettings is not null,
        _ => true
    };

    private void OpenNewTabShortcutEditor(NewTabShortcutPlacement? shortcut)
    {
        _shortcutEditorOpen = true;
        _editingShortcutId = shortcut?.Id;
        _shortcutName.Text = shortcut?.Label ?? string.Empty;
        _shortcutAddress.Text = shortcut?.Target ?? string.Empty;
        _shortcutStatus = null;
        _shortcutExpected = null;
        _shortcutCloseAfterRetry = false;
        PublishNewTabShortcuts();
        FocusAfterSelection(() => _shortcutName.Focus(NavigationMethod.Tab));
    }

    private void CloseNewTabShortcutEditor(bool returnToPicker = true)
    {
        var previous = _editingShortcutId;
        var fromMenu = _shortcutEditorFromMenu;
        var resumePicker = returnToPicker && _shortcutAddressFromPicker;
        _shortcutEditorOpen = false;
        _shortcutEditorFromMenu = false;
        ClearShortcutIconDraft();
        _shortcutAddressFromPicker = false;
        _editingShortcutId = _shortcutStatus = null;
        _shortcutExpected = null;
        _shortcutCloseAfterRetry = false;
        if (resumePicker)
        {
            OpenShortcutPicker(resume: true);
            return;
        }
        PublishNewTabShortcuts();
        if (previous is not null && SavedShortcuts.Any(shortcut => shortcut.Id == previous))
        {
            if (fromMenu) FocusShortcutContextAnchor(previous);
            else FocusNewTabShortcut(previous, edit: true);
        }
        else FocusAddShortcut();
    }

    private async Task SaveNewTabShortcutAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var label = _shortcutName.Text?.Trim() ?? string.Empty;
        if (label.Length is 0 or > NewTabShortcutPlacement.MaximumLabelLength || label.Any(char.IsControl))
        {
            ShowShortcutValidation("Enter a shortcut name.", _shortcutName);
            return;
        }
        var input = _shortcutAddress.Text?.Trim() ?? string.Empty;
        var app = _shortcutApps.GetValueOrDefault(input);
        var isStandardTarget = NewTabShortcutPlacement.TryParseTarget(input, out var target) && IsShortcutTargetAvailable(target!.Value);
        if (!isStandardTarget && app is null)
        {
            ShowShortcutValidation("Select an available destination or enter a complete http or https address.", _shortcutAddress);
            return;
        }
        var address = isStandardTarget ? target!.Value : input;
        if (SavedShortcuts.Any(shortcut => shortcut.Id != _editingShortcutId && shortcut.Target == address))
        {
            ShowShortcutValidation("This destination is already in Shortcuts.", _shortcutAddress);
            return;
        }
        var editing = _editingShortcutId;
        var previous = SavedShortcuts.FirstOrDefault(shortcut => shortcut.Id == editing);
        var item = new NewTabShortcutPlacement(editing ?? Guid.NewGuid().ToString("N"), label, address)
        { AppId = previous?.Target == address ? previous.AppId : app?.Id };
        if (!await IsShortcutAppCurrentAsync(item, original, token))
        {
            if (original.IsAcceptedPublicationCurrent) ShowShortcutValidation("This app is no longer available. Choose a different destination.", _shortcutAddress);
            return;
        }
        _shortcutExpected = item;
        await SaveNewTabShortcutPlacementAsync(item, editing, original, token);
        if (original.IsAcceptedPublicationCurrent) CompleteNewTabShortcutChange(close: true);
    }

    private Task SaveNewTabShortcutPlacementAsync(NewTabShortcutPlacement item, string? editing,
        DesktopOriginalWorkLifetime.Original original, CancellationToken token) =>
        ChangeNewTabLayoutAsync(layout =>
        {
            var index = FindShortcutIndex(layout.Shortcuts, editing);
            var duplicate = layout.Shortcuts.Any(shortcut => shortcut.Id != item.Id && shortcut.Target == item.Target);
            if (duplicate) return layout;
            if (index >= 0)
                return layout with { Shortcuts = layout.Shortcuts.SetItem(index, item with { IconKey = layout.Shortcuts[index].IconKey }) };
            return editing is null && layout.Shortcuts.Length < NewTabShortcutPlacement.MaximumCount
                ? layout with { Shortcuts = layout.Shortcuts.Add(item) }
                : layout;
        }, original, token);

    private void ShowShortcutValidation(string message, TextBox input)
    {
        _shortcutStatus = message;
        PublishNewTabShortcuts();
        input.Focus(NavigationMethod.Tab);
    }

    private void CompleteNewTabShortcutChange(bool close)
    {
        _shortcutCloseAfterRetry = close && _retryNewTabLayout is not null;
        _shortcutStatus = _retryNewTabLayout is null ? null : _newTabEditorStatus;
        if (close && _retryNewTabLayout is null)
        {
            if (_shortcutExpected is { } expected && !SavedShortcuts.Any(saved => (saved with { IconKey = null }) == expected))
                ShowShortcutValidation("Shortcuts changed in another tab. Review the destination and try again.", _shortcutAddress);
            else CloseNewTabShortcutEditor(returnToPicker: false);
        }
        else PublishNewTabShortcuts();
    }

    private async Task MoveNewTabShortcutAsync(string id, int direction, DesktopOriginalWorkLifetime.Original original,
        CancellationToken token, Action? focusShortcut)
    {
        if (!CanMoveShortcut(id, direction)) return;
        if (!await SaveNewTabShortcutOrderAsync(id, layout =>
        {
            var index = FindShortcutIndex(layout.Shortcuts, id);
            var neighbor = index + direction;
            if (index < 0 || neighbor < 0 || neighbor >= layout.Shortcuts.Length) return layout;
            return layout with { Shortcuts = layout.Shortcuts.SetItem(index, layout.Shortcuts[neighbor]).SetItem(neighbor, layout.Shortcuts[index]) };
        }, original, token)) return;

        if (focusShortcut is not null) focusShortcut();
        else if (!CanMoveShortcut(id, direction))
            FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == (direction < 0 ? "home-newtab-shortcut-move-down" : "home-newtab-shortcut-move-up"))
                ?.Focus(NavigationMethod.Tab));
    }

    private async Task<bool> SaveNewTabShortcutOrderAsync(string id, Func<NewTabLayoutPreference, NewTabLayoutPreference> change,
        DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        await ChangeNewTabLayoutAsync(change, original, token);
        if (!original.IsAcceptedPublicationCurrent) return false;
        if (_retryNewTabLayout is not null && !_shortcutEditorOpen)
        {
            _shortcutEditorOpen = true;
            _editingShortcutId = id;
            var shortcut = SavedShortcuts.FirstOrDefault(candidate => candidate.Id == id);
            _shortcutName.Text = shortcut?.Label ?? string.Empty;
            _shortcutAddress.Text = shortcut?.Target ?? string.Empty;
        }
        CompleteNewTabShortcutChange(close: false);
        if (_retryNewTabLayout is not null)
            FocusAfterSelection(() => this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == "home-newtab-shortcut-retry")?.Focus(NavigationMethod.Tab));
        return _retryNewTabLayout is null;
    }

    private static int FindShortcutIndex(ImmutableArray<NewTabShortcutPlacement> shortcuts, string? id)
    {
        for (var index = 0; index < shortcuts.Length; index++)
            if (shortcuts[index].Id == id) return index;
        return -1;
    }

    private bool CanMoveShortcut(string? id, int direction)
    {
        var index = FindShortcutIndex(SavedShortcuts, id);
        return index >= 0 && index + direction >= 0 && index + direction < SavedShortcuts.Length;
    }

    private void OnNewTabShortcutKey(object? sender, KeyEventArgs args)
    {
        if (_section != "newtab" || args.Handled) return;
        if (DismissShortcutContextMenu(args)) return;
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && _shortcutDrag is not null)
        {
            EndNewTabShortcutDrag();
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && ShortcutSurfaceOpen)
        {
            args.Handled = true;
            if (CanCloseShortcutPicker) CloseShortcutPicker();
            else if (!_shortcutPickerOpen && CanEditShortcuts)
            {
                if (_shortcutIconsOpen) CloseShortcutIcons();
                else CloseNewTabShortcutEditor();
            }
            return;
        }
        if (!CanReorderNewTabShortcuts || _shortcutDrag is not null || args.KeyModifiers != KeyModifiers.Alt ||
            args.Key is not (Key.Up or Key.Down or Key.Left or Key.Right) || args.Source is not Button button ||
            AutomationProperties.GetAutomationId(button) is not { } automation) return;
        var fromGrip = automation.StartsWith(ShortcutDragAutomationPrefix, StringComparison.Ordinal);
        if (!fromGrip && !automation.StartsWith(ShortcutAutomationPrefix, StringComparison.Ordinal)) return;
        var prefix = fromGrip ? ShortcutDragAutomationPrefix : ShortcutAutomationPrefix;
        var id = automation[prefix.Length..];
        var direction = args.Key is Key.Up or Key.Left ? -1 : 1;
        args.Handled = true;
        var visit = _selection;
        var order = SavedShortcuts;
        _ = _work.RunAsync(async original =>
        {
            // Match pointer reorder custody: an earlier visit or replaced order
            // must not dispatch a new reorder or restore focus into another view.
            original.BindPublicationGuard(() => IsAlive && _section == "newtab" && _selection == visit);
            if (!original.IsAcceptedPublicationCurrent || !CanReorderNewTabShortcuts ||
                _shortcutDrag is not null || SavedShortcuts != order)
                return;
            await MoveNewTabShortcutAsync(id, direction, original, original.Token,
                () => { if (fromGrip) FocusNewTabShortcutGrip(id); else FocusNewTabShortcut(id); });
        }, task => _shortcutReorderAction = task);
    }

    private void FocusNewTabShortcut(string id, bool edit = false) => FocusAfterSelection(() => this.GetVisualDescendants()
        .OfType<Button>().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) ==
            (edit && IsNewTabCustomising ? ShortcutEditAutomationPrefix : ShortcutAutomationPrefix) + id)
        ?.Focus(NavigationMethod.Tab));

    // Preserve the same placement when the user starts editing.
    internal static int NewTabShortcutColumnCount(double width) =>
        width >= 568 ? 4 : width >= 428 ? 3 : width >= 266 ? 2 : 1;

    private void UpdateNewTabShortcutWidth(double width)
    {
        _shortcutColumns = NewTabShortcutColumnCount(width);
        _shortcutTileHeight = 78;
        PublishNewTabShortcuts();
    }

    private void PublishNewTabShortcuts()
    {
        Set(_newTabCustomise, "IsEnabled", !ShortcutSurfaceOpen);
        _newTabEditor.Set("CanFinish", !NewTabLayoutBusy && _retryNewTabLayout is null && !ShortcutSurfaceOpen && _newTabImageCandidate is null);
        PublishNewTabEditorAvailability();
        var shortcuts = SavedShortcuts;
        if (_shortcutDrag is { } drag && (!CanReorderNewTabShortcuts || shortcuts != drag.Order))
            EndNewTabShortcutDrag();
        var columns = _shortcutColumns;
        var count = shortcuts.Length + (ShortcutProjectionCanAdd ? 1 : 0);
        var rows = Math.Max(1, (count + columns - 1) / columns);
        var editorTitle = _editingShortcutId is { } id && shortcuts.FirstOrDefault(shortcut => shortcut.Id == id) is { } edited
            ? "Edit " + edited.Label : "Add shortcut";
        var targets = ShortcutDestinations.Where(destination => IsShortcutTargetAvailable(destination.Target)).Select(destination =>
            new Dictionary<string, object?> { ["Id"] = destination.Target, ["Label"] = destination.Label, ["ChoiceLabel"] = "Use " + destination.Label }).ToArray();
        var tiles = shortcuts.Select((shortcut, index) =>
        {
            var available = IsShortcutAvailable(shortcut);
            return new Dictionary<string, object?>
            {
                ["Id"] = shortcut.Id, ["Label"] = available ? shortcut.Label : shortcut.Label + " (unavailable)", ["EditLabel"] = "Edit " + shortcut.Label,
                ["AutomationId"] = ShortcutAutomationPrefix + shortcut.Id, ["EditAutomationId"] = ShortcutEditAutomationPrefix + shortcut.Id,
                ["DragLabel"] = "Drag " + shortcut.Label, ["DragAutomationId"] = ShortcutDragAutomationPrefix + shortcut.Id,
                ["Icon"] = CurrentShortcutIcon(shortcut, shortcut.IconKey),
                ["CanOpen"] = !ShortcutSurfaceOpen && available,
                ["Unavailable"] = !available && CanCustomiseNewTab,
                ["OptionsLabel"] = "Options for " + shortcut.Label,
                ["OptionsAutomationId"] = ShortcutContextAutomationPrefix + shortcut.Id,
                ["HelpText"] = available ? "Open " + shortcut.Label + ". Open the context menu for shortcut actions." :
                    "This destination is unavailable. Open shortcut options to replace or remove it.",
                ["Row"] = index / columns, ["Column"] = index % columns
            };
        }).ToArray();
        _railBindings.SetNewTabShortcut("Tiles", tiles);
        _railBindings.SetNewTabShortcut("Targets", targets);
        _railBindings.SetNewTabShortcut("Rows", string.Join(' ', Enumerable.Repeat("Auto", rows)));
        _railBindings.SetNewTabShortcut("Columns", string.Join(' ', Enumerable.Repeat("1fr", columns)));
        _railBindings.SetNewTabShortcut("AddRow", shortcuts.Length / columns);
        _railBindings.SetNewTabShortcut("AddColumn", shortcuts.Length % columns);
        _railBindings.SetNewTabShortcut("TileHeight", _shortcutTileHeight);
        _railBindings.SetNewTabShortcut("CanAdd", ShortcutProjectionCanAdd);
        _railBindings.SetNewTabShortcut("CanEdit", CanEditShortcuts && !_shortcutIconsOpen);
        _railBindings.SetNewTabShortcut("Editing", IsNewTabCustomising);
        _railBindings.SetNewTabShortcut("EditorOpen", _shortcutEditorOpen);
        _railBindings.SetNewTabShortcut("ShowFields", !_shortcutIconsOpen);
        _railBindings.SetNewTabShortcut("ShowPlacementActions", _editingShortcutId is not null && !_shortcutIconsOpen);
        _railBindings.SetNewTabShortcut("EditorTitle", editorTitle);
        _railBindings.SetNewTabShortcut("CanMoveUp", CanEditShortcuts && !_shortcutIconsOpen && CanMoveShortcut(_editingShortcutId, -1));
        _railBindings.SetNewTabShortcut("CanMoveDown", CanEditShortcuts && !_shortcutIconsOpen && CanMoveShortcut(_editingShortcutId, 1));
        _railBindings.SetNewTabShortcut("CanRetry", _shortcutEditorOpen && _retryNewTabLayout is not null && !NewTabLayoutBusy);
        _railBindings.SetNewTabShortcut("Status", _shortcutStatus ?? string.Empty);
        _railBindings.SetNewTabShortcut("HasStatus", !string.IsNullOrEmpty(_shortcutStatus));
        PublishShortcutPicker();
        PublishShortcutIcons();
    }
}
