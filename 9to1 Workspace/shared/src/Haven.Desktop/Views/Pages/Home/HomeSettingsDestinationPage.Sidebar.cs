using Avalonia.Controls;
using Avalonia.Interactivity;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<HomeSidebarLayout>? SidebarPreferences { get; init; }
    internal Func<bool, IReadOnlyList<ExploreSuggestion>>? SidebarLocations { get; init; }

    private enum SideView { Destinations, Apps, Locations, Bookmarks, Link, Details }
    private readonly LayoutDraftHistory<HomeSidebarLayout> _sideHistory = new();
    private readonly TextBox _sideName = new(), _sideUrl = new(), _sideFilter = new();
    private readonly Dictionary<string, string> _sideChoiceIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HomeSidebarItem> _sideChoices = new(StringComparer.Ordinal);
    private HavenLayoutPreferences<HomeSidebarLayout>.Snapshot? _sideSaved;
    private HomeSidebarLayout _sideDraft = HomeSidebarLayout.Default;
    private bool _editingSidebar, _sideSaving, _sideConflict, _sideTyping;
    private SideView _sideView;
    private string? _sideSelected;
    private string _sideMessage = "";
    private bool SideDirty => _sideSaved is { } source && !source.Value.SameAs(_sideDraft);
    private HomeSidebarItem? SelectedSideItem => _sideDraft.Items.FirstOrDefault(item => item.Key == _sideSelected);
    private bool CanEditSide => _editingSidebar && _active && _category == "layout" && IsAlive &&
        !_sideSaving && !_sideConflict && _sideSaved is not null;
    private static bool WebLink(HomeSidebarItem? item) => item is { AppId: null, Target: not null };

    private void RegisterSidebarEditor()
    {
        _bindings.Set("SideLine", false);
        _bindings.Set("SideLineWidth", 200d);
        _loader.BindAuthoredControl("sidebar-drop-line", _ => new CuiContainerControl("Overlay")
        {
            RenderTransform = _sideLineOffset
        });
        _loader.BindAuthoredControl("side-name", _ => _sideName);
        _loader.BindAuthoredControl("side-url", _ => _sideUrl);
        _loader.BindAuthoredControl("side-filter", _ => _sideFilter);
        _sideName.TextChanged += OnSideText;
        _sideUrl.TextChanged += OnSideText;
        _sideFilter.TextChanged += (_, _) =>
        {
            if (CanEditSide && _sideView is SideView.Apps or SideView.Locations or SideView.Bookmarks) PublishSideChoices();
        };
        AddHandler(PointerPressedEvent, PressSidebar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, DragSidebar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, ReleaseSidebar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, SidebarKey, RoutingStrategies.Tunnel);
        PublishSidebar();
    }

    private void RefreshLayoutEditors()
    {
        if (_sideSaved != SidebarPreferences?.Current && !SideDirty && !_sideSaving && !_sideConflict)
            RestoreSidebarDraft();
        RefreshToolbarEditor();
        PublishSidebar();
    }

    private void RestoreSidebarDraft()
    {
        _sideSaved = SidebarPreferences?.Current;
        _sideDraft = _sideSaved?.Value ?? HomeSidebarLayout.Default;
        _sideHistory.Reset();
        _sideConflict = false;
        _sideMessage = "";
        SelectSide(null);
    }

    private bool SidebarAvailable(string command)
    {
        if (_category != "layout" || _sideSaving || _toolbarSaving || SidebarPreferences is null) return false;
        if (_sideExit)
            return command is "Sidebar.Stay" or "Sidebar.Discard" ||
                command == "Sidebar.SaveAndLeave" && CanEditSide && SideDirty && SideInputIssue() == "" && _sideView != SideView.Link;
        if (command is "Sidebar.Toolbar" or "Sidebar.Sidebar") return true;
        if (!_editingSidebar) return false;
        if (command == "Sidebar.Reload") return _sideConflict || _sideSaved is null;
        if (command == "Sidebar.Cancel") return SideDirty || _sideConflict || _sideView == SideView.Link || SideInputIssue() != "";
        if (!CanEditSide) return false;
        var item = SelectedSideItem;
        var row = SelectedSideRow;
        var index = row is null ? -1 : PreviewRows().IndexOf(row);
        return command switch
        {
            "Sidebar.Save" => SideDirty && SideInputIssue() == "" && _sideView != SideView.Link,
            "Sidebar.Reset" => !_sideDraft.SameAs(HomeSidebarLayout.Default),
            "Sidebar.Undo" => _sideHistory.CanUndo,
            "Sidebar.Redo" => _sideHistory.CanRedo,
            "Sidebar.Up" => AdjacentPosition(PreviewRows(), index, -1) >= 0,
            "Sidebar.Down" => AdjacentPosition(PreviewRows(), index, 1) >= 0,
            "Sidebar.Remove" => row is not null && row.Key != "explore",
            "Sidebar.Divider" => item is not null && index > 0,
            "Sidebar.AddDivider" => _sideView != SideView.Link && DividerPosition() >= 0,
            "Sidebar.Icon" => item is not null,
            "Sidebar.AddLink" => _sideView == SideView.Link && _sideDraft.Items.Length < HomeSidebarLayout.Limit,
            "Sidebar.Choose" => _sideDraft.Items.Length < HomeSidebarLayout.Limit,
            "Sidebar.Select" or "Sidebar.Destinations" or "Sidebar.Apps" or "Sidebar.Locations" or "Sidebar.Bookmarks" or "Sidebar.Link" => true,
            _ => false
        };
    }

    private ValueTask DispatchSidebar(string command, object? parameter, CancellationToken token)
    {
        if (!SidebarAvailable(command)) return ValueTask.CompletedTask;
        if (command is "Sidebar.Stay" or "Sidebar.Discard" or "Sidebar.SaveAndLeave")
            return new(ResolveSidebarExitAsync(command, token));
        if (command is "Sidebar.Save" or "Sidebar.Reload")
            return new(RunSidebarActionAsync(command == "Sidebar.Save", token));
        _sideMessage = "";
        var selected = SelectedSideItem;
        _sideTyping = false;
        switch (command)
        {
            case "Sidebar.Toolbar": case "Sidebar.Sidebar":
                EndLayoutDrag();
                _editingSidebar = command == "Sidebar.Sidebar";
                RefreshLayoutEditors();
                CategoryChanged?.Invoke(this, EventArgs.Empty);
                return ValueTask.CompletedTask;
            case "Sidebar.Select" when parameter is string id:
                ToggleSideSelection(id);
                break;
            case "Sidebar.Choose" when parameter is string key && _sideChoices.TryGetValue(key, out var choice):
                InsertSide(choice, PreviewRows().Count);
                break;
            case "Sidebar.Icon" when parameter is string name && selected is not null:
                ChangeSideItem(selected with { Icon = name });
                break;
            case "Sidebar.Divider" when selected is not null:
                ChangeSideItem(selected with { Divider = !selected.Divider });
                break;
            case "Sidebar.AddDivider":
                PlaceRow(SideRow.Rule("new"), DividerPosition(), insert: true);
                break;
            case "Sidebar.Up": case "Sidebar.Down":
                if (SelectedSideRow is { } row)
                {
                    var rows = PreviewRows();
                    PlaceRow(row, AdjacentPosition(rows, rows.IndexOf(row), command == "Sidebar.Up" ? -1 : 1));
                }
                break;
            case "Sidebar.Remove" when SelectedSideRow is { } remove:
                RemoveRow(remove);
                break;
            case "Sidebar.Reset":
                if (SetSideDraft(HomeSidebarLayout.Default)) SelectSide(null);
                break;
            case "Sidebar.Undo": case "Sidebar.Redo":
                _sideDraft = _sideHistory.Step(_sideDraft, command == "Sidebar.Redo");
                SelectSide(_sideSelected, follow: true);
                break;
            case "Sidebar.Cancel": RestoreSidebarDraft(); break;
            case "Sidebar.AddLink": AddSidebarLink(); break;
            case "Sidebar.Destinations": case "Sidebar.Apps": case "Sidebar.Locations": case "Sidebar.Bookmarks": case "Sidebar.Link":
                SelectSide(null);
                _sideFilter.Text = "";
                _sideView = command switch
                {
                    "Sidebar.Apps" => SideView.Apps, "Sidebar.Locations" => SideView.Locations,
                    "Sidebar.Bookmarks" => SideView.Bookmarks, "Sidebar.Link" => SideView.Link, _ => SideView.Destinations
                };
                if (_sideView == SideView.Link) FocusSideControl(_sideUrl);
                else if (_sideView == SideView.Apps) FocusSideControl(_sideFilter);
                break;
        }
        PublishSidebar();
        return ValueTask.CompletedTask;
    }

    private bool SetSideDraft(HomeSidebarLayout next, bool coalesce = false)
    {
        if (!CanEditSide || !next.IsValid()) return false;
        if (!_sideDraft.SameAs(next))
        {
            if (!coalesce || !_sideTyping) _sideHistory.Record(_sideDraft);
            _sideDraft = next;
            _sideMessage = "";
        }
        _sideTyping = coalesce;
        return true;
    }

    private void ChangeSideItem(HomeSidebarItem item, bool typing = false)
    {
        if (SelectedSideItem is { } previous)
            SetSideDraft(new(_sideDraft.Items.Replace(previous, item)), typing);
    }

    // A direct second activation closes the details panel. Internal calls that
    // follow a move or restore a selection continue to use SelectSide instead.
    private void ToggleSideSelection(string key) =>
        SelectSide(string.Equals(_sideSelected, key, StringComparison.Ordinal) ? null : key);

    private void SelectSide(string? key, bool follow = false)
    {
        _sideSelected = key;
        var row = SelectedSideRow;
        var item = row?.Shortcut;
        _sideSelected = row?.Key;
        _sideView = row is null ? SideView.Destinations : SideView.Details;
        _sideTyping = false;
        _sideName.Text = item?.Label ?? "";
        _sideUrl.Text = WebLink(item) ? item!.Target : "";
        if (follow) FollowSidebarItem(row?.Key ?? "explore");
    }

    private void InsertSide(HomeSidebarItem item, int index)
    {
        if (!CanEditSide || !(_sideChoices.Values.Contains(item) || _sideView == SideView.Link && WebLink(item))) return;
        if (_sideDraft.Items.Length == HomeSidebarLayout.Limit) { _sideMessage = "Remove a shortcut to make room."; return; }
        // Resolve open locations again at drop time. The app registry rechecks its owner on launch.
        if (item.AppId is { } id && !_nativeApps.Values.Any(app => app.CanonicalId == id)) return;
        if (_sideView is SideView.Locations or SideView.Bookmarks &&
            SidebarLocations?.Invoke(_sideView == SideView.Bookmarks).Any(open => open.Address.Value == item.Target) != true)
        { _sideMessage = "That location changed. Select it again."; return; }
        PlaceRow(SideRow.Link(item), index, insert: true);
    }

    private string SideInputIssue()
    {
        if (_sideView != SideView.Details || SelectedSideItem is not { } editing) return "";
        if (!HomeSidebarItem.IsLabel(_sideName.Text?.Trim())) return "Enter a name of up to 80 characters.";
        if (!WebLink(editing)) return "";
        if (!HomeSidebarItem.WebAddress(_sideUrl.Text, out var url)) return "Use a complete http or https address.";
        return _sideDraft.Items.Any(item => item.Key != editing.Key && item.Target == url!.Value)
            ? "That address is already in the sidebar." : "";
    }

    private void OnSideText(object? sender, TextChangedEventArgs args)
    {
        if (!CanEditSide || _sideView != SideView.Details || SelectedSideItem is not { } item) return;
        if (SideInputIssue() == "")
        {
            var target = WebLink(item) && HomeSidebarItem.WebAddress(_sideUrl.Text, out var url) ? url!.Value : item.Target;
            var next = item with { Label = _sideName.Text!.Trim(), Target = target };
            if (item != next) ChangeSideItem(next, typing: true);
        }
        PublishSidebar();
    }

    private void AddSidebarLink()
    {
        if (!HomeSidebarItem.WebAddress(_sideUrl.Text, out var address))
        { _sideMessage = "Use a complete http or https address."; FocusSideControl(_sideUrl); return; }
        if (_sideDraft.Items.Any(item => item.Target == address!.Value))
        { _sideMessage = "That address is already in the sidebar."; FocusSideControl(_sideUrl); return; }
        var label = _sideName.Text?.Trim();
        if (string.IsNullOrEmpty(label)) label = address!.Authority;
        if (!HomeSidebarItem.IsLabel(label))
        { _sideMessage = "Enter a short name of up to 80 characters."; FocusSideControl(_sideName); return; }
        InsertSide(new(Guid.NewGuid().ToString("N"), label, "globe", Target: address!.Value), PreviewRows().Count);
    }

    // An owner-admission refusal previously returned without feedback, leaving
    // a dirty draft that looked as if Save had been ignored. Keep the same
    // admission and guarded store; only surface the refusal to the user.
    private async Task RunSidebarActionAsync(bool save, CancellationToken token)
    {
        var invoked = false;
        var generation = _generation;
        await RunAuthorizedAsync(async inner =>
        {
            invoked = true;
            await SaveSidebarAsync(save, inner);
        }, token);
        if (!invoked && !token.IsCancellationRequested && _active && IsAlive &&
            generation == _generation && _category == "layout")
        {
            _sideMessage = "The current profile is unavailable. Reopen Home and try again.";
            PublishSidebar();
        }
    }

    private async Task SaveSidebarAsync(bool save, CancellationToken token)
    {
        if (_sideSaving || SidebarPreferences is not { } owner || !IsAlive) return;
        if (save && !SidebarAvailable("Sidebar.Save")) return;
        EndLayoutDrag();
        _sideSaving = true;
        _sideMessage = save ? "Saving…" : "Loading…";
        PublishSidebar();
        try
        {
            if (save && _sideSaved is { } previous)
            {
                var receipt = await owner.SaveAsync(previous, _sideDraft, token);
                if (!IsAlive) return;
                if (!receipt.Saved)
                {
                    _sideConflict = receipt.Current.Serialized != previous.Serialized;
                    _sideMessage = receipt.Message ?? "The sidebar couldn’t be saved.";
                    return;
                }
            }
            else if (await owner.RestoreAsync(token) is null)
            { _sideMessage = "The saved sidebar is unavailable. Try again."; return; }
            if (!IsAlive) return;
            RestoreSidebarDraft();
            if (save) _sideMessage = "Sidebar saved";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { _sideMessage = "Couldn’t update the sidebar. Your changes are still here."; }
        finally
        {
            _sideSaving = false;
            if (_active && IsAlive) PublishSidebar();
        }
    }

    private void PublishSidebar()
    {
        var shown = _editingSidebar && SidebarPreferences is not null;
        _bindings.Set("SideVisible", shown);
        _bindings.Set("SideExit", _sideExit);
        _bindings.Set("SideSwitcher", SidebarPreferences is not null && ToolbarPreferences is not null);
        _bindings.Set("SideOther", !shown);
        _bindings.Set("SideSwitchable", !_sideSaving && !_toolbarSaving);
        if (!shown) return;
        _bindings.Set("SidePreview", PreviewRows().Select(row => new Dictionary<string, object?>
        {
            ["Key"] = row.Key, ["Label"] = row.Label, ["Icon"] = "icon:" + row.Icon,
            ["Selected"] = row.Key == _sideSelected, ["Divider"] = row.Divider, ["Link"] = !row.Divider,
            ["Height"] = row.Divider ? 26 : 42, ["Inset"] = row.Divider ? "11 3" : "11 8",
            ["Hint"] = row.Divider ? "Move or remove divider" : "Edit " + row.Label
        }).ToArray());
        var current = SelectedSideRow;
        var chosen = current?.Shortcut;
        _bindings.Set("SideGroup", current is null);
        _bindings.Set("SideRule", current?.Divider == true);
        _bindings.Set("SideIconOptions", chosen is not null);
        _bindings.Set("SideBookmarks", _sideView == SideView.Bookmarks);
        _bindings.Set("SideLocations", _sideView == SideView.Locations);
        _bindings.Set("SideDestinations", _sideView == SideView.Destinations);
        _bindings.Set("SideApps", _sideView == SideView.Apps);
        _bindings.Set("SideLink", _sideView == SideView.Link);
        _bindings.Set("SideDetails", current is not null);
        _bindings.Set("SidePicker", _sideView is SideView.Destinations or SideView.Apps or SideView.Locations or SideView.Bookmarks);
        _bindings.Set("SideFind", _sideView is SideView.Apps or SideView.Locations or SideView.Bookmarks);
        _bindings.Set("SideHasUrl", WebLink(chosen) || _sideView == SideView.Link);
        _bindings.Set("SideFields", chosen is not null || _sideView == SideView.Link);
        _bindings.Set("SideSelectedDivider", chosen?.Divider == true);
        _bindings.Set("SideTitle", chosen is not null ? "Edit shortcut" : current is not null ? "Divider" : "Add to sidebar");
        _bindings.Set("SideExitHint", _backDestination is null
            ? "Save or discard your sidebar changes, then close the tab again."
            : "Save your new sidebar or discard these changes before going back.");
        _bindings.Set("SideSaveExitLabel", _backDestination is null ? "Save" : "Save and leave");
        _bindings.Set("SideIcons", HomeSidebarLayout.Icons.Select(icon => new Dictionary<string, object?>
        {
            ["Key"] = icon.Key, ["Source"] = "icon:" + icon.Key, ["Label"] = icon.Name,
            ["Selected"] = chosen?.Icon == icon.Key
        }).ToArray());
        var error = SideInputIssue();
        _bindings.Set("SideStatus", error != "" ? error : _sideMessage != "" ? _sideMessage :
            _sideSaved is null ? "Reload your saved sidebar before editing." :
            SideDirty ? "Unsaved changes · Save with Ctrl+S" : "Drag shortcuts or dividers to rearrange them.");
        _bindings.Set("SideCanEdit", CanEditSide);
        foreach (var name in new[] { "Save", "Reset", "Undo", "Redo", "Cancel", "Reload", "Choose", "Remove", "Up", "Down", "Divider", "AddDivider", "AddLink", "SaveAndLeave" })
            _bindings.Set("SideCan" + name, SidebarAvailable("Sidebar." + name));
        PublishSideChoices();
    }

    private void PublishSideChoices()
    {
        _sideChoices.Clear();
        string KeyFor(string address)
        {
            if (!_sideChoiceIds.TryGetValue(address, out var key))
                _sideChoiceIds.Add(address, key = Guid.NewGuid().ToString("N"));
            return key;
        }
        void Offer(HomeSidebarItem item)
        {
            if (!item.IsValid() || _sideDraft.Items.Any(existing => existing.Key == item.Key ||
                item.Target is not null && item.Target == existing.Target)) return;
            _sideChoices.TryAdd(item.Key, item);
        }

        if (_sideView == SideView.Destinations)
            foreach (var destination in HomeSidebarLayout.Destinations) Offer(destination);
        if (_sideView == SideView.Apps)
        {
            var filter = _sideFilter.Text?.Trim() ?? "";
            foreach (var app in _nativeApps.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (app.CanonicalId is not { } id || !app.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
                var address = HomeLaunchRouteResolver.Resolve(app.Key);
                if (app.Key == "files" || app.Key == "mesh")
                {
                    Offer(HomeSidebarLayout.Destinations.First(item => item.Key == app.Key));
                    continue;
                }
                Offer(new(KeyFor(address.Value), app.Name, HomeSidebarLayout.AppIcon(app.Key), Target: address.Value, AppId: id));
            }
        }
        if (_sideView is SideView.Locations or SideView.Bookmarks)
        {
            var filter = _sideFilter.Text?.Trim() ?? "";
            foreach (var open in SidebarLocations?.Invoke(_sideView == SideView.Bookmarks) ?? [])
            {
                var address = open.Address;
                var name = open.Label.ReplaceLineEndings(" ").Trim();
                if (!name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) &&
                    !address.Authority.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
                if (name.Length > 80) name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)].TrimEnd();
                if (address.IsWeb)
                {
                    if (!HomeSidebarItem.IsLabel(name)) name = address.Authority;
                    Offer(new(KeyFor(address.Value), name, "globe", Target: address.Value));
                }
                else if (_nativeApps.TryGetValue(address.Authority, out var app) && app.CanonicalId is { } id)
                {
                    if (!HomeSidebarItem.IsLabel(name)) name = app.Name;
                    Offer(new(KeyFor(address.Value), name, HomeSidebarLayout.AppIcon(app.Key), Target: address.Value, AppId: id));
                }
                if (_sideChoices.Count >= HomeSidebarLayout.Limit) break;
            }
        }
        string SourceLabel(HomeSidebarItem item)
        {
            if (item.Target is not { } raw || _sideView is not (SideView.Bookmarks or SideView.Locations)) return "";
            var address = Haven.Core.AppContentAddress.Parse(raw);
            return address.IsWeb ? address.Authority : _nativeApps.GetValueOrDefault(address.Authority)?.Name ?? "";
        }
        _bindings.Set("SideChoices", _sideChoices.Values.Select(item => new Dictionary<string, object?>
        {
            ["Key"] = item.Key, ["Label"] = item.Label, ["Icon"] = "icon:" + item.Icon,
            ["Hint"] = "Add " + item.Label + " to the sidebar",
            ["Source"] = SourceLabel(item)
        }).ToArray());
        _bindings.Set("SideEmpty", _sideChoices.Count == 0);
        _bindings.Set("SideEmptyMessage", _sideView switch
        {
            SideView.Apps => "No more apps match this search.",
            _ when !string.IsNullOrWhiteSpace(_sideFilter.Text) && _sideView is SideView.Locations or SideView.Bookmarks
                => "No matching locations. Try another name.",
            SideView.Locations => "Switch to a document or website to finish opening it, then choose Open tabs again.",
            SideView.Bookmarks => "Use the heart in the address bar to save a website or document first.",
            _ => "All destinations are in the sidebar."
        });
    }
}
