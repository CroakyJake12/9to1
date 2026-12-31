using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<BrowseToolbarLayout>? ToolbarPreferences { get; init; }
    private enum ToolbarArea { Bar, Overflow, Available }
    private HavenLayoutPreferences<BrowseToolbarLayout>.Snapshot? _toolbarOriginal;
    private BrowseToolbarLayout _toolbarDraft = BrowseToolbarLayout.Default;
    private readonly LayoutDraftHistory<BrowseToolbarLayout> _toolbarHistory = new();
    private string? _toolbarSelected;
    private bool _toolbarSaving, _toolbarConflict;
    private string _toolbarMessage = "";
    private bool ToolbarDirty => _toolbarOriginal is { } saved && !saved.Value.SameAs(_toolbarDraft);
    private bool CanArrange => !_editingSidebar && IsAlive && _active && _category == "layout" && !_toolbarSaving &&
        !_toolbarConflict && _toolbarOriginal is not null;
    private IEnumerable<BrowseToolbarEntry> ToolbarCatalogue => BrowseToolbarLayout.Catalogue.Concat(
        _toolbarDraft.Groups.Select(group => new BrowseToolbarEntry(group.Key, group.Name, group.Icon, "")));

    private double _toolbarStripWidth;
    private bool _toolbarMeasurePending;

    private void RegisterToolbarEditor()
    {
        _loader.BindAuthoredControl("settings-drag-plane", _ => _layoutDragPlane = new("Overlay"));
        _loader.BindAuthoredControl("settings-drag-copy", _ => new CuiContainerControl("Horizontal Stack")
        {
            RenderTransform = _layoutDragTransform
        });
        RegisterGroupInputs();
        _bindings.Set("LayoutDragging", false);
        _bindings.Set("LayoutDragIcon", "icon:home");
        _bindings.Set("LayoutDragName", "");
        _loader.BindAuthoredControl("settings-bar-strip", _ =>
        {
            var strip = new CuiContainerControl("Horizontal Stack");
            strip.SizeChanged += (_, change) =>
            {
                if (change.NewSize.Width < 1 || !IsAlive) return;
                var width = CuiInterfaceScale.LogicalWidth(change.NewSize.Width, _source.Context.Current.Accessibility.DisplayScale);
                if (_toolbarStripWidth == width) return;
                _toolbarStripWidth = width;
                if (_toolbarMeasurePending) return;
                _toolbarMeasurePending = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _toolbarMeasurePending = false;
                    if (_active && IsAlive && _category == "layout") RefreshToolbarEditor();
                }, DispatcherPriority.Loaded);
            };
            return strip;
        });
        AddHandler(PointerPressedEvent, PressToolbar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, DragToolbar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, ReleaseToolbar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, ToolbarKey, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => EndLayoutDrag();
        RefreshToolbarEditor();
    }

    private ToolbarArea ToolbarAreaFor(string key) => _toolbarDraft.Bar.Contains(key)
        ? ToolbarArea.Bar : _toolbarDraft.Groups.Any(group => group.Sections.Any(section => section.Actions.Contains(key))) ? ToolbarArea.Overflow : ToolbarArea.Available;

    private ImmutableArray<string> ToolbarKeys(ToolbarArea area) => area switch
    {
        ToolbarArea.Bar => _toolbarDraft.Bar,
        ToolbarArea.Overflow => SelectedSection?.Actions ?? [],
        _ => ToolbarCatalogue.Where(item => ToolbarAreaFor(item.Key) == ToolbarArea.Available)
            .Select(item => item.Key).ToImmutableArray()
    };

    private bool ToolbarAvailable(string command)
    {
        if (_editingSidebar || _category != "layout" || _toolbarSaving) return false;
        if (command == "Toolbar.Reload") return ToolbarPreferences is not null && (_toolbarOriginal is null || _toolbarConflict);
        if (command == "Toolbar.Cancel") return ToolbarDirty || _toolbarConflict;
        if (!CanArrange) return false;
        if (command == "Toolbar.Select") return true;
        if (command == "Toolbar.Reset") return !_toolbarDraft.SameAs(BrowseToolbarLayout.Default);
        if (command == "Toolbar.Save") return ToolbarDirty && _toolbarDraft.Groups.All(group =>
            group.Sections.All(section => !section.Actions.IsEmpty));
        if (command.StartsWith("Toolbar.Group", StringComparison.Ordinal)) return GroupCommandAvailable(command);
        if (command == "Toolbar.Undo") return _toolbarHistory.CanUndo;
        if (command == "Toolbar.Redo") return _toolbarHistory.CanRedo;
        if (_toolbarSelected is not { } key) return false;
        var area = ToolbarAreaFor(key);
        var items = ToolbarKeys(area);
        return command switch
        {
            "Toolbar.Left" => area != ToolbarArea.Available && items.IndexOf(key) > 0,
            "Toolbar.Right" => area != ToolbarArea.Available && items.IndexOf(key) < items.Length - 1,
            "Toolbar.Pin" => area != ToolbarArea.Bar,
            "Toolbar.Overflow" => SelectedSection is { } section && !section.Actions.Contains(key) &&
                key != BrowseToolbarLayout.Address && !_toolbarDraft.Groups.Any(group => group.Key == key),
            "Toolbar.Remove" => area != ToolbarArea.Available && key != BrowseToolbarLayout.Address,
            _ => false
        };
    }

    private ValueTask DispatchToolbar(string command, object? parameter, CancellationToken token)
    {
        if (!ToolbarAvailable(command)) return ValueTask.CompletedTask;
        if (command is "Toolbar.Save" or "Toolbar.Reload")
            return new(RunAuthorizedAsync(inner => PersistToolbarAsync(command == "Toolbar.Save", inner), token));
        _toolbarMessage = "";
        if (command.StartsWith("Toolbar.Group", StringComparison.Ordinal))
        {
            ChangeGroup(command, parameter);
            RefreshToolbarEditor();
            return ValueTask.CompletedTask;
        }
        if (command == "Toolbar.Select" && parameter is string key && ToolbarCatalogue.Any(item => item.Key == key))
            SelectToolbarControl(key);
        else if (command == "Toolbar.Reset")
        {
            _toolbarHistory.Record(_toolbarDraft);
            _toolbarDraft = BrowseToolbarLayout.Default;
            _toolbarSelected = null;
        }
        else if (command is "Toolbar.Undo" or "Toolbar.Redo")
        {
            _toolbarDraft = _toolbarHistory.Step(_toolbarDraft, command == "Toolbar.Redo");
            if (_toolbarSelected is { } keyToFocus) FollowToolbarItem(keyToFocus);
            else FollowToolbarItem(BrowseToolbarLayout.Address);
        }
        else if (command == "Toolbar.Cancel")
        {
            _toolbarConflict = false;
            _toolbarHistory.Reset();
            _toolbarOriginal = ToolbarPreferences?.Current;
            _toolbarDraft = _toolbarOriginal?.Value.UpgradeMenus() ?? BrowseToolbarLayout.Default;
            _toolbarSelected = null;
        }
        else if (_toolbarSelected is { } selected)
        {
            var area = ToolbarAreaFor(selected);
            var index = ToolbarKeys(area).IndexOf(selected);
            switch (command)
            {
                case "Toolbar.Left": PlaceToolbar(selected, area, index - 1); break;
                case "Toolbar.Right": PlaceToolbar(selected, area, index + 1); break;
                case "Toolbar.Pin": PlaceToolbar(selected, ToolbarArea.Bar); break;
                case "Toolbar.Overflow": PlaceToolbar(selected, ToolbarArea.Overflow); break;
                case "Toolbar.Remove": PlaceToolbar(selected, ToolbarArea.Available); break;
            }
        }
        RefreshToolbarEditor();
        return ValueTask.CompletedTask;
    }

    private async Task PersistToolbarAsync(bool save, CancellationToken token)
    {
        if (_toolbarSaving || ToolbarPreferences is not { } owner || !IsAlive) return;
        _toolbarSaving = true;
        EndToolbarDrag();
        _toolbarMessage = save ? "Saving…" : "Loading…";
        RefreshToolbarEditor();
        try
        {
            if (save && _toolbarOriginal is { } before)
            {
                var result = await owner.SaveAsync(before, _toolbarDraft, token);
                if (!IsAlive) return;
                if (!result.Saved)
                {
                    _toolbarMessage = result.Message ?? "The toolbar could not be saved.";
                    _toolbarConflict = before.Serialized != result.Current.Serialized;
                    return;
                }
                _toolbarOriginal = result.Current;
                _toolbarMessage = "Toolbar saved";
            }
            else
            {
                var latest = await owner.RestoreAsync(token);
                if (!IsAlive) return;
                if (latest is null)
                {
                    _toolbarMessage = "Couldn’t load the saved layout. Please try again.";
                    return;
                }
                _toolbarOriginal = latest;
                _toolbarMessage = "";
                _toolbarSelected = null;
            }
            _toolbarHistory.Reset();
            _toolbarConflict = false;
            _toolbarDraft = _toolbarOriginal?.Value.UpgradeMenus() ?? BrowseToolbarLayout.Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { _toolbarMessage = "The toolbar could not be saved. Your changes are still here."; }
        finally { _toolbarSaving = false; if (IsAlive && _active) RefreshToolbarEditor(); }
    }

    private void RefreshToolbarEditor()
    {
        if (!_toolbarSaving && !ToolbarDirty && !_toolbarConflict && ToolbarPreferences?.Current is { } latest &&
            _toolbarOriginal != latest)
        {
            _toolbarOriginal = latest;
            _toolbarDraft = latest.Value.UpgradeMenus();
            _toolbarHistory.Reset();
        }
        // Size the field after the insets and fixed targets. Dense custom
        // toolbars scroll on one axis just like the shell tab strip.
        var addressWidth = Math.Max(128, Math.Floor(_toolbarStripWidth) - 30 - 43 * (_toolbarDraft.Bar.Length - 1));
        Dictionary<string, object?> Row(string key, ToolbarArea area)
        {
            var entry = ToolbarCatalogue.FirstOrDefault(item => item.Key == key) ??
                new BrowseToolbarEntry(key, "Unavailable action", "settings", "");
            var address = key == BrowseToolbarLayout.Address;
            return new()
            {
                ["Key"] = key, ["Label"] = entry.Label, ["Icon"] = "icon:" + entry.Icon,
                ["Width"] = address ? addressWidth : area == ToolbarArea.Bar ? 39d : area == ToolbarArea.Available ? 98d : 116d,
                ["Address"] = address, ["Field"] = address && _toolbarSelected != key, ["Selected"] = _toolbarSelected == key,
                ["OpenName"] = $"Select {entry.Label}"
            };
        }
        _bindings.Set("SideSwitchable", !_sideSaving && !_toolbarSaving);
        _bindings.Set("ToolbarPresent", !_editingSidebar && ToolbarPreferences is not null);
        RefreshDropdownGroups();
        _bindings.Set("ToolbarBar", _toolbarDraft.Bar.Select(key => Row(key, ToolbarArea.Bar)).ToArray());
        _bindings.Set("ToolbarExtra", ToolbarKeys(ToolbarArea.Overflow).Select(key => Row(key, ToolbarArea.Overflow)).ToArray());
        _bindings.Set("ToolbarUnused", ToolbarKeys(ToolbarArea.Available).Select(key => Row(key, ToolbarArea.Available)).ToArray());
        _bindings.Set("ToolbarEmpty", ToolbarKeys(ToolbarArea.Overflow).IsEmpty);
        _bindings.Set("ToolbarChoose", _toolbarSelected is not null);
        _bindings.Set("ToolbarHint", _toolbarSelected is null);
        _bindings.Set("ToolbarCanMove", ToolbarAvailable("Toolbar.Left") || ToolbarAvailable("Toolbar.Right"));
        _bindings.Set("ToolbarSelection", ToolbarCatalogue.FirstOrDefault(item => item.Key == _toolbarSelected)?.Label ?? "Select a control");
        _bindings.Set("ToolbarSaveStatus", _toolbarOriginal is null && !_toolbarSaving
            ? "The saved layout is unavailable. Reload it before editing."
            : _toolbarMessage != "" ? _toolbarMessage : ToolbarDirty ? "Unsaved changes" : "");
        _bindings.Set("ToolbarNeedsReload", _toolbarConflict || _toolbarOriginal is null);
        foreach (var action in new[] { "Left", "Right", "Pin", "Overflow", "Remove", "Save", "Cancel", "Reset", "Reload", "Select", "Undo", "Redo" })
            _bindings.Set("ToolbarCan" + action, ToolbarAvailable("Toolbar." + action));
    }

    // The slot is an insertion index in the destination AFTER removing this key.
    private void PlaceToolbar(string key, ToolbarArea area, int? slot = null)
    {
        if (!CanArrange || key == BrowseToolbarLayout.Address && area != ToolbarArea.Bar ||
            !ToolbarCatalogue.Any(item => item.Key == key)) return;
        var bar = _toolbarDraft.Bar.Remove(key);
        var groups = _toolbarDraft.Groups;
        var movingGroup = groups.FirstOrDefault(item => item.Key == key);
        if (movingGroup != null)
        {
            if (area == ToolbarArea.Overflow) return;
            if (area == ToolbarArea.Available) groups = groups.Remove(movingGroup);
        }
        if (area == ToolbarArea.Bar) bar = bar.Insert(Math.Clamp(slot ?? bar.Length, 0, bar.Length), key);
        if (area == ToolbarArea.Overflow && SelectedSection == null) return;
        groups = groups.Select(group => group with
        {
            Sections = group.Sections.Select((section, index) =>
            {
                var actions = section.Actions.Remove(key);
                if (area == ToolbarArea.Overflow && group.Key == _selectedGroup && index == _selectedSection)
                    actions = actions.Insert(Math.Clamp(slot ?? actions.Length, 0, actions.Length), key);
                return section with { Actions = actions };
            }).ToImmutableArray()
        }).ToImmutableArray();
        var next = _toolbarDraft with { Bar = bar, Groups = groups };
        if (!next.IsValid()) { _toolbarMessage = "There’s no more room for pinned controls."; return; }
        if (!_toolbarDraft.SameAs(next)) _toolbarHistory.Record(_toolbarDraft);
        _toolbarDraft = next;
        _toolbarSelected = key;
        _toolbarMessage = "";
        FollowToolbarItem(key);
    }

    private void FollowToolbarItem(string key)
    {
        var expected = _toolbarDraft;
        // A transfer across Repeat scopes retires the focused button. Move
        // focus to its successor only once the destination has materialised.
        Dispatcher.UIThread.Post(() =>
        {
            if (!CanArrange || !ReferenceEquals(expected, _toolbarDraft) || !this.IsAttachedToVisualTree() ||
                TopLevel.GetTopLevel(this)?.FocusManager is not { } manager) return;
            if (manager.GetFocusedElement() is Control current && current.IsEffectivelyVisible &&
                !current.GetSelfAndVisualAncestors().OfType<Control>().Any(c => c.Name == "settings-toolbar-editor"))
                return;
            var target = this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && KeyForHandle(button) == key);
            target?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
