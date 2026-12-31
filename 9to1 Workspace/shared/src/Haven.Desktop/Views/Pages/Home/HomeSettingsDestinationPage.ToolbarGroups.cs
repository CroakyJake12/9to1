using System.Collections.Immutable;
using Haven.Desktop.Services;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private string? _selectedGroup;
    private int _selectedSection;
    private BrowseToolbarGroup? SelectedGroup => _toolbarDraft.Groups.FirstOrDefault(item => item.Key == _selectedGroup);
    private BrowseToolbarSection? SelectedSection => SelectedGroup?.Sections.ElementAtOrDefault(_selectedSection);

    private void RegisterGroupInputs()
    {
        _bindings.Set("DropdownName", "");
        _bindings.Set("DropdownSectionName", "");
        _bindings.OnInput("DropdownName", value => Rename(value, false));
        _bindings.OnInput("DropdownSectionName", value => Rename(value, true));
        foreach (var setting in new[] { "AllowSplitTabs", "DoubleClickClosesTab", "ShowNavigationHistory", "ShowBookmarkButton", "SnapSplitDivider",
            "RememberSplitRatio", "ShowResourceMonitor" })
            HomeSettingsInputs.BindSwitch(_bindings, setting, () =>
            {
                if (!CanArrange) return;
                var layout = _toolbarDraft;
                SetGroupDraft(setting switch
                {
                    "AllowSplitTabs" => layout with { AllowSplitTabs = !layout.AllowSplitTabs },
                    "DoubleClickClosesTab" => layout with { DoubleClickClosesTab = !layout.DoubleClickClosesTab },
                    "ShowNavigationHistory" => layout with { ShowNavigationHistory = !layout.ShowNavigationHistory },
                    "ShowBookmarkButton" => layout with { ShowBookmarkButton = !layout.ShowBookmarkButton },
                    "SnapSplitDivider" => layout with { SnapSplitDivider = !layout.SnapSplitDivider },
                    "RememberSplitRatio" => layout with { RememberSplitRatio = !layout.RememberSplitRatio },
                    _ => layout with { ShowResourceMonitor = !layout.ShowResourceMonitor }
                });
                RefreshToolbarEditor();
            });

        void Rename(object? value, bool section)
        {
            if (!CanArrange || SelectedGroup is not { } group || SelectedSection is not { } part ||
                value is not string name || name.Any(char.IsControl) || name.Length > 48) return;
            var key = section ? "DropdownSectionName" : "DropdownName";
            _bindings.Set(key, name);
            if (string.IsNullOrWhiteSpace(name))
            {
                _bindings.Set("ToolbarCanSave", false);
                _bindings.Set("ToolbarSaveStatus", "Enter a name for this menu and section.");
                return;
            }
            ReplaceGroup(section ? group with
            {
                Sections = group.Sections.SetItem(_selectedSection, part with { Name = name })
            } : group with { Name = name });
            RefreshToolbarEditor();
        }
    }

    private void SelectToolbarControl(string key)
    {
        _toolbarSelected = key;
        if (_toolbarDraft.Groups.Any(group => group.Key == key) && key != _selectedGroup)
        {
            _selectedGroup = key;
            _selectedSection = 0;
        }
    }

    private void SetGroupDraft(BrowseToolbarLayout layout)
    {
        if (!layout.IsValid() || layout.SameAs(_toolbarDraft)) return;
        _toolbarHistory.Record(_toolbarDraft);
        _toolbarDraft = layout;
        _toolbarMessage = "";
    }

    private void ReplaceGroup(BrowseToolbarGroup next)
    {
        if (SelectedGroup is not { } previous) return;
        SetGroupDraft(_toolbarDraft with { Groups = _toolbarDraft.Groups.Replace(previous, next) });
    }

    private bool GroupCommandAvailable(string command)
    {
        if (command == "Toolbar.GroupAdd") return _toolbarDraft.Groups.Length < 12;
        if (command is "Toolbar.GroupPreset" or "Toolbar.GroupShortcutPin" or "Toolbar.GroupShortcutUp" or "Toolbar.GroupShortcutDown") return true;
        if (SelectedGroup is not { } group) return false;
        return command switch
        {
            "Toolbar.GroupNewSection" => group.Sections.Length < 12,
            "Toolbar.GroupDeleteSection" => group.Sections.Length > 1,
            "Toolbar.GroupEarlier" => _selectedSection > 0,
            "Toolbar.GroupLater" => _selectedSection + 1 < group.Sections.Length,
            "Toolbar.GroupChoose" or "Toolbar.GroupIcon" or "Toolbar.GroupSection" or "Toolbar.GroupDelete" => true,
            _ => false
        };
    }

    private void ChangeGroup(string command, object? parameter)
    {
        if (command == "Toolbar.GroupPreset" && parameter is string option)
        {
            var draft = _toolbarDraft;
            SetGroupDraft(option switch
            {
                "Compact" or "Normal" or "Tall" => draft with { TabHeight = option },
                "Explore" or "Web" or "Files" or "Ask" => draft with { AddressMode = option },
                "2" or "5" or "10" => draft with { MonitorIntervalSeconds = int.Parse(option, System.Globalization.CultureInfo.InvariantCulture) },
                _ => draft
            });
            return;
        }
        if (command is "Toolbar.GroupShortcutPin" or "Toolbar.GroupShortcutUp" or "Toolbar.GroupShortcutDown")
        {
            if (parameter is not string shortcut || !BrowseToolbarLayout.SettingsLinks.Any(item => item.Key == shortcut)) return;
            var pinned = _toolbarDraft.PinnedSettings;
            var position = pinned.IndexOf(shortcut);
            if (command == "Toolbar.GroupShortcutPin") pinned = position < 0 ? pinned.Add(shortcut) : pinned.RemoveAt(position);
            else
            {
                var destination = position + (command == "Toolbar.GroupShortcutUp" ? -1 : 1);
                if (position < 0 || destination < 0 || destination >= pinned.Length) return;
                pinned = pinned.RemoveAt(position).Insert(destination, shortcut);
            }
            SetGroupDraft(_toolbarDraft with { PinnedSettings = pinned });
            return;
        }
        if (command == "Toolbar.GroupAdd")
        {
            var key = "menu-" + Guid.NewGuid().ToString("N");
            var added = new BrowseToolbarGroup(key, $"Menu {_toolbarDraft.Groups.Length + 1}", "layout",
                [new BrowseToolbarSection("Actions", [])]);
            SetGroupDraft(_toolbarDraft with { Groups = _toolbarDraft.Groups.Add(added), Bar = _toolbarDraft.Bar.Add(key) });
            SelectToolbarControl(key);
            return;
        }
        if (SelectedGroup is not { } group || SelectedSection is not { } section) return;
        var parts = group.Sections;
        switch (command)
        {
            case "Toolbar.GroupChoose" when parameter is string key && _toolbarDraft.Groups.Any(item => item.Key == key):
                SelectToolbarControl(key);
                return;
            case "Toolbar.GroupDelete":
                PlaceToolbar(group.Key, ToolbarArea.Available);
                return;
            case "Toolbar.GroupIcon" when parameter is string icon && BrowseToolbarLayout.GroupIcons.Contains(icon):
                ReplaceGroup(group with { Icon = icon });
                return;
            case "Toolbar.GroupSection" when parameter is int index && index >= 0 && index < parts.Length:
                _selectedSection = index;
                _toolbarSelected = null;
                return;
            case "Toolbar.GroupNewSection":
                _selectedSection = parts.Length;
                parts = parts.Add(new($"Section {parts.Length + 1}", []));
                break;
            case "Toolbar.GroupDeleteSection":
                parts = parts.RemoveAt(_selectedSection);
                _selectedSection = Math.Min(_selectedSection, parts.Length - 1);
                break;
            case "Toolbar.GroupEarlier":
            case "Toolbar.GroupLater":
                parts = parts.RemoveAt(_selectedSection);
                _selectedSection += command == "Toolbar.GroupEarlier" ? -1 : 1;
                parts = parts.Insert(_selectedSection, section);
                break;
            default: return;
        }
        ReplaceGroup(group with { Sections = parts });
        _toolbarSelected = null;
    }

    private void RefreshDropdownGroups()
    {
        if (SelectedGroup == null) _selectedGroup = _toolbarDraft.Groups.FirstOrDefault()?.Key;
        var selected = SelectedGroup;
        _selectedSection = Math.Clamp(_selectedSection, 0, (selected?.Sections.Length ?? 1) - 1);
        if (_toolbarSelected != null && !ToolbarCatalogue.Any(item => item.Key == _toolbarSelected)) _toolbarSelected = null;
        if (_toolbarSelected is { } key && ToolbarAreaFor(key) == ToolbarArea.Overflow &&
            SelectedSection?.Actions.Contains(key) != true) _toolbarSelected = null;
        _bindings.Set("DropdownPresent", selected != null);
        _bindings.Set("DropdownName", selected?.Name ?? "");
        _bindings.Set("DropdownSectionName", SelectedSection?.Name ?? "");
        _bindings.Set("DropdownGroups", _toolbarDraft.Groups.Select(group => new Dictionary<string, object?>
        {
            ["Key"] = group.Key, ["Icon"] = "icon:" + group.Icon, ["Name"] = group.Name,
            ["Selected"] = group.Key == _selectedGroup
        }).ToArray());
        _bindings.Set("DropdownIcons", BrowseToolbarLayout.GroupIcons.Select(icon => new Dictionary<string, object?>
        {
            ["Key"] = icon, ["Source"] = "icon:" + icon, ["Selected"] = selected?.Icon == icon
        }).ToArray());
        _bindings.Set("DropdownSections", (selected?.Sections ?? []).Select((section, index) =>
            new Dictionary<string, object?>
            {
                ["Key"] = index.ToString(), ["Index"] = index, ["Name"] = section.Name,
                ["Selected"] = _selectedSection == index
            }).ToArray());
        foreach (var action in new[] { "Add", "NewSection", "DeleteSection", "Earlier", "Later" })
            _bindings.Set("GroupCan" + action, ToolbarAvailable("Toolbar.Group" + action));
        var pinned = _toolbarDraft.PinnedSettings;
        _bindings.Set("PinnedSettingsRows", BrowseToolbarLayout.SettingsLinks.OrderBy(item =>
            pinned.Contains(item.Key) ? pinned.IndexOf(item.Key) : int.MaxValue).Select(item =>
        {
            var position = pinned.IndexOf(item.Key);
            return new Dictionary<string, object?>
            {
                ["Key"] = item.Key, ["Label"] = item.Label, ["Icon"] = "icon:" + item.Icon,
                ["Pin"] = position < 0 ? "Pin" : "Unpin", ["Earlier"] = position > 0,
                ["Later"] = position >= 0 && position < pinned.Length - 1
            };
        }).ToArray());
        _bindings.Set("AllowSplitTabs", _toolbarDraft.AllowSplitTabs);
        _bindings.Set("DoubleClickClosesTab", _toolbarDraft.DoubleClickClosesTab);
        Presets("AddressBarModes", _toolbarDraft.AddressMode, "Explore", "Web", "Files", "Ask");
        Presets("TabBarHeights", _toolbarDraft.TabHeight, "Compact", "Normal", "Tall");
        Presets("MonitorIntervals", _toolbarDraft.MonitorIntervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "2", "5", "10");
        void Presets(string name, string current, params string[] values) =>
            _bindings.Set(name, values.Select(option => new Dictionary<string, object?>
            {
                ["Key"] = option, ["Label"] = name == "MonitorIntervals" ? option + " s" : option, ["Selected"] = option == current
            }).ToArray());
        _bindings.Set("ShowBookmarkButton", _toolbarDraft.ShowBookmarkButton);
        _bindings.Set("ShowNavigationHistory", _toolbarDraft.ShowNavigationHistory);
        _bindings.Set("SnapSplitDivider", _toolbarDraft.SnapSplitDivider);
        _bindings.Set("RememberSplitRatio", _toolbarDraft.RememberSplitRatio);
        _bindings.Set("ShowResourceMonitor", _toolbarDraft.ShowResourceMonitor);
        _bindings.Set("DropdownEmptySection", _toolbarDraft.Groups.Any(group => group.Sections.Any(section => section.Actions.IsEmpty)));
    }
}
