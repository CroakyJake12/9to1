using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Home;

/// <summary>
/// CUI binding owner for <c>SpacesHome.cui</c>.
///
/// The authored surface only reads values and raises commands. This class publishes the current
/// controller projection and dispatches every action back through the host so the CUI document never
/// calls domain methods directly.
/// </summary>
public sealed class SpacesHomeCuiBindings : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private static readonly IReadOnlySet<string> KnownCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "spaces.create", "spaces.open", "spaces.rename", "spaces.move", "spaces.fork",
        "spaces.archive", "spaces.restore", "spaces.add-context", "spaces.remove-file-source", "spaces.remove-context-reference", "spaces.clear-search", "spaces.select", "spaces.set-rename-draft",
        "spaces.confirm-rename", "spaces.cancel-rename", "spaces.set-query",
        "spaces.select-move-parent",
        "spaces.edit-extensions", "spaces.edit-graph", "spaces.edit-details",
        "spaces.new-chat", "spaces.open-conversation", "spaces.open-sidebar-item", "spaces.open-team-chat", "spaces.open-groups", "spaces.open-specialists",
        "spaces.toggle-sidebar", "spaces.toggle-space-switcher", "spaces.toggle-space-overflow",
        "spaces.toggle-selector-presentation",
        "spaces.close-space-switcher", "spaces.close-space-overflow",
        "spaces.manage", "spaces.open-manager", "spaces.settings", "spaces.set-conversation-query", "spaces.search-conversations", "spaces.clear-conversation-search"
    };

    private readonly Func<SpacesHomeViewState> _state;
    private readonly Func<string, object?, CancellationToken, ValueTask> _dispatch;
    private readonly Func<SpacesHomeViewState, SpacesHomeViewState, bool>? _isCurrent;
    private SpacesHomeViewState _snapshot = SpacesHomeViewState.Empty;

    // Presentation order is independent of the persisted registry and its stable IDs.
    // Translate participates in the same rail as the other conversation Spaces.
    private static readonly Guid[] CatalogueOrder =
    [
        Haven.Application.SpaceRegistry.ChatSpaceId,
        Haven.Application.SpaceRegistry.TasksSpaceId,
        Haven.Application.SpaceRegistry.AgentSpaceId,
        Haven.Application.SpaceRegistry.StudySpaceId,
        Haven.Application.SpaceRegistry.ResearchSpaceId,
        Haven.Application.SpaceRegistry.ShoppingSpaceId,
        Haven.Application.SpaceRegistry.TranslateSpaceId,
        Haven.Application.SpaceRegistry.ExperiencesSpaceId,
        Haven.Application.SpaceRegistry.StorySequencesSpaceId
    ];
    private IReadOnlyList<SpacesHomeItem> _orderedBuiltIns = [];
    private IReadOnlyList<SpacesHomeItem> _primaryRail = [];
    private IReadOnlyList<SpacesHomeItem> _catalogueItems = [];
    private Guid? _railSelection;

    public SpacesHomeCuiBindings(
        Func<SpacesHomeViewState> state,
        Func<string, object?, CancellationToken, ValueTask> dispatch,
        Func<SpacesHomeViewState, SpacesHomeViewState, bool>? isCurrent = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _isCurrent = isCurrent;
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SpacesHomeViewState Snapshot => Current ? _snapshot : SpacesHomeViewState.Empty;

    private bool Current => _isCurrent?.Invoke(_state(), _snapshot) ?? true;

    public void Refresh()
    {
        _snapshot = _state();
        var navigation = _snapshot.NavigationBuiltIns ?? _snapshot.BuiltIns;
        var catalogueChanged = !HasSameCatalogueItems(navigation);
        if (catalogueChanged)
        {
            // Retain a separate identity snapshot: IReadOnlyList can wrap a
            // mutable list, and equal replacement records still belong to the
            // latest controller projection. Unchanged status/task updates need
            // neither a new sort nor new repeat-source arrays for the rail.
            _catalogueItems = navigation.ToArray();
            _orderedBuiltIns = _catalogueItems.OrderBy(item =>
            {
                var index = Array.IndexOf(CatalogueOrder, item.Id);
                return index < 0 ? int.MaxValue : index;
            }).ToArray();
        }
        if (catalogueChanged || _railSelection != _snapshot.Selection?.Id)
        {
            _railSelection = _snapshot.Selection?.Id;
            _primaryRail = _orderedBuiltIns.Where(item =>
            {
                var index = Array.IndexOf(CatalogueOrder, item.Id);
                return index is >= 0 and < 7 || item.Id == _railSelection;
            }).ToArray();
        }
        // Hosts also publish their own conversation/task values through this
        // refresh, so always invalidate once even when controller state is the
        // same. The former unbound Revision event duplicated that notification.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private static string Summary(SpacesHomeItem item)
    {
        if (!item.IsBuiltIn) return item.Summary;
        var id = item.Id;
        if (id == Haven.Application.SpaceRegistry.ChatSpaceId) return "Ask questions and work through ideas.";
        if (id == Haven.Application.SpaceRegistry.StudySpaceId) return "Organise subjects, lessons and revision.";
        if (id == Haven.Application.SpaceRegistry.TasksSpaceId) return "Delegate tasks and follow their progress.";
        if (id == Haven.Application.SpaceRegistry.AgentSpaceId) return "Create and chat with personal assistants.";
        if (id == Haven.Application.SpaceRegistry.TranslateSpaceId) return "Translate text between languages.";
        if (id == Haven.Application.SpaceRegistry.ResearchSpaceId) return "Investigate topics and compare sources.";
        if (id == Haven.Application.SpaceRegistry.ShoppingSpaceId) return "Find and compare products.";
        if (id == Haven.Application.SpaceRegistry.StorySequencesSpaceId) return "Write, preview and read branching stories.";
        if (id == Haven.Application.SpaceRegistry.ExperiencesSpaceId) return "Explore interactive stories.";
        return item.Summary;
    }

    private bool HasSameCatalogueItems(IReadOnlyList<SpacesHomeItem> items)
    {
        if (_catalogueItems.Count != items.Count) return false;
        for (var index = 0; index < items.Count; index++)
            if (!ReferenceEquals(_catalogueItems[index], items[index])) return false;
        return true;
    }

    public bool TryGetValue(string path, out object? value)
    {
        var snapshot = _snapshot;
        value = path switch
        {
            "story.selected" or "story.visible" => false,
            "spaces.canMutate" => true, // The native owner overrides this with its actual reversible admission gate.
            // The domain surface has no mounted Space workspace. The native Haven owner overrides
            // this with the real authored `space-app-content` state so the rail and a Space chat,
            // builder or details workspace stay presented together.
            "spaces.hasAppContent" => false,
            "spaces.hasSpaceSummary" => true,
            // The contextual Space sidebar is served by the owning native surface from the real
            // conversation store. The domain projection has no conversation authority, so it
            // truthfully reports none rather than inventing rows.
            "spaces.isTasksSpace" => snapshot.Selection?.Id == Haven.Application.SpaceRegistry.TasksSpaceId,
            "spaces.newConversationLabel" => snapshot.Selection?.Id == Haven.Application.SpaceRegistry.TasksSpaceId ? "New task" :
                snapshot.Selection?.Id == Haven.Application.SpaceRegistry.StudySpaceId ? "Study chat" : "New chat",
            "spaces.newConversationAccessibleLabel" => snapshot.Selection?.Id == Haven.Application.SpaceRegistry.TasksSpaceId ? "Start a new explicit task in this Space" :
                snapshot.Selection?.Id == Haven.Application.SpaceRegistry.StudySpaceId ? "Open Study chat" : "Start a new chat in this Space",
            "spaces.taskRows" => Array.Empty<object>(),
            "spaces.hasTaskRows" => false,
            "spaces.taskScope" => "All tasks",
            "spaces.taskSpaceOnly" => false,
            "spaces.taskAll" => true,
            "spaces.taskNoticeVisible" => true,
            "spaces.taskHasPages" => false,
            "spaces.taskEmpty" => "No tasks yet.",
            "spaces.taskReviewOpen" or "spaces.taskCanRespond" => false,
            "spaces.taskReviewTitle" or "spaces.taskReviewQuestion" or "spaces.taskReviewRequester" or "spaces.taskReviewProvider" or "spaces.taskReviewExplanation" or "spaces.taskReviewStatus" => "",
            "spaces.canReadTasks" or "spaces.taskCanNext" or "spaces.taskCanPrevious" => false,
            "spaces.taskNotice" => "Task history is unavailable here.",
            "spaces.conversations" => Array.Empty<SpacesHomeConversationRow>(),
            "spaces.hasConversations" => false,
            "spaces.canSearchConversations" => false,
            "spaces.conversationQuery" => string.Empty,
            "spaces.conversationSearchIntent" => null,
            "spaces.conversationHistoryHeading" => "Recent chats",
            "spaces.conversationHistoryNotice" => "Chat title search is unavailable in this host.",
            "spaces.conversationHistoryEmpty" => "No chats yet",
            "spaces.conversationQueryActive" => false,
            "spaces.conversationNoticeVisible" => true,
            // Custom sidebar elements come from the extensions actually attached to the selected Space.
            // The domain surface has no extension authority, so it truthfully reports none rather than
            // inventing rows; the owning native surface serves the real projection.
            "spaces.sidebarItems" => Array.Empty<SpacesHomeSidebarRow>(),
            "spaces.hasSidebarItems" => false,
            "spaces.hasOrganisationDestinations" => false,
            "spaces.groupsSelected" or "spaces.specialistsSelected" => false,
            // The contextual sidebar's collapse/switcher/overflow state is canonical view state on the
            // controller, so the authored surface reads it here rather than keeping hidden state.
            "spaces.sidebarCollapsed" => !snapshot.IsManaging && snapshot.SidebarCollapsed,
            "spaces.sidebarOpacity" => 1d,
            "spaces.sidebarInteractive" => !snapshot.IsManaging && !snapshot.SidebarCollapsed,
            "spaces.sidebarExpanded" => !snapshot.IsManaging && !snapshot.SidebarCollapsed,
            "spaces.sidebarCommand" => snapshot.SidebarCollapsed ? "Show sidebar" : "Hide sidebar",
            "spaces.managerCatalogue" => snapshot.IsManaging && !snapshot.ShowingSpaceSettings,
            "spaces.managerSettings" => snapshot.ShowingSpaceSettings,
            "spaces.showDefinition" => !snapshot.IsManaging || snapshot.ShowingSpaceSettings,
            "spaces.hasQuery" => snapshot.Query.Length > 0,
            "spaces.mayFindChats" => !snapshot.IsManaging && !snapshot.SidebarCollapsed && snapshot.Selection?.Id == Haven.Application.SpaceRegistry.ChatSpaceId,
            "spaces.managerMessage" => snapshot.StatusMessage is not ("" or "Spaces ready" or "Manage Spaces." or
                "Quick actions closed." or "Opened Space." or "Returned to Space."),
            "spaces.spaceSwitcherOpen" => snapshot.SpaceSwitcherOpen,
            // V7 exclusive Space selector presentation. Sidebar mode renders the icon rail as the
            // only selector; Dropdown mode renders the title selector as the only selector.
            "spaces.sidebarSelector" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Sidebar,
            "spaces.dropdownSelector" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Dropdown,
            "spaces.selectorModeLabel" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Sidebar
                ? "Hide Space icons" : "Show Space icons",
            "spaces.selectorModeDescription" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Sidebar
                ? "Switch Spaces from the title dropdown instead of the rail."
                : "Switch Spaces from the rail instead of the title dropdown.",
            "spaces.spaceOverflowOpen" => snapshot.SpaceOverflowOpen,
            // Manager visibility is presentation-only: the authored space-details management surface
            // shows over a mounted workspace when IsManaging is true, and returns to the SAME mounted
            // workspace when false. The native Haven owner overrides these two derived projections with
            // its real mounted-content state (see SpacesHomePage.TryGetValue).
            "spaces.isManaging" => snapshot.IsManaging,
            "spaces.showWorkspace" => false,
            "spaces.showSummary" => true,
            // Dropdown mode omits the Space rail, so its column collapses and the title selector
            // takes the rail's place above the ordinary contextual sidebar.
            "spaces.layoutColumns" when snapshot.IsManaging =>
                snapshot.SelectorPresentation == SpacesSelectorPresentation.Dropdown ? "0 0 1fr" : "60 0 1fr",
            "spaces.layoutColumns" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Dropdown
                ? snapshot.SidebarCollapsed ? "0 0 1fr" : "0 236 1fr"
                : snapshot.SidebarCollapsed ? "60 0 1fr" : "60 236 1fr",
            "spaces.sidebarInnerColumns" when snapshot.IsManaging =>
                snapshot.SelectorPresentation == SpacesSelectorPresentation.Dropdown ? "0 0" : "60 0",
            "spaces.sidebarInnerColumns" => snapshot.SelectorPresentation == SpacesSelectorPresentation.Dropdown
                ? snapshot.SidebarCollapsed ? "0 0" : "0 236"
                : snapshot.SidebarCollapsed ? "60 0" : "60 236",
            "spaces.sidebarPanelVisible" when snapshot.IsManaging =>
                snapshot.SelectorPresentation != SpacesSelectorPresentation.Dropdown,
            "spaces.sidebarPanelVisible" =>
                snapshot.SelectorPresentation != SpacesSelectorPresentation.Dropdown || !snapshot.SidebarCollapsed,
            // The 60 DIP rail holds a 44 DIP button plus the 12 DIP scrollbar gutter, so the
            // rail keeps vertical breathing room only; horizontal padding would clip the
            // authored 44 DIP touch target inside the rail's scroll viewport.
            "spaces.railPadding" => "0 15",
            "spaces.railGap" => 13,
            "spaces.railButtonSize" => 44,
            "spaces.railCornerRadius" => 14,
            "spaces.navRowHeight" => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? 44 : 36,
            "spaces.historyRowHeight" => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? 44 : 34,
            "spaces.catalogueCardWidth" => 300,
            "spaces.query" => snapshot.Query,
            "spaces.builtIns" => _orderedBuiltIns,
            "spaces.primaryRail" => _primaryRail,
            "spaces.customSpaces" => snapshot.NavigationCustomSpaces ?? snapshot.CustomSpaces,
            "spaces.catalogueBuiltIns" => snapshot.BuiltIns,
            "spaces.catalogueCustomSpaces" => snapshot.CustomSpaces,
            "spaces.catalogueEmpty" => snapshot.BuiltIns.Count == 0 && snapshot.CustomSpaces.Count == 0,
            "spaces.hasCustomCatalogue" => snapshot.CustomSpaces.Count > 0,
            "spaces.archivedSpaces" => snapshot.ArchivedSpaces,
            "spaces.hasArchivedSpaces" => snapshot.ArchivedSpaces.Count > 0,
            "spaces.hasCustomSpaces" => (snapshot.NavigationCustomSpaces ?? snapshot.CustomSpaces).Count > 0,
            "spaces.moveParentOptions" => snapshot.MoveParentOptions,
            "spaces.pendingRenameSpaceId" => snapshot.PendingRenameSpaceId,
            "spaces.renameDraft" => snapshot.RenameDraft,
            "spaces.selectedMoveParentIndex" => snapshot.SelectedMoveParentIndex,
            "status.message" => snapshot.StatusMessage,
            "selection.id" => snapshot.Selection?.Id,
            "selection.name" => snapshot.Selection?.Name ?? string.Empty,
            "selection.iconSource" => IconSource(snapshot.Selection?.IconKey ?? snapshot.BuiltIns.Concat(snapshot.CustomSpaces).FirstOrDefault(item => item.Id == snapshot.Selection?.Id)?.IconKey),
            "selection.description" => snapshot.Selection?.Description ?? string.Empty,
            "selection.isBuiltIn" => snapshot.Selection?.IsBuiltIn ?? false,
            "selection.canEdit" => snapshot.Selection?.CanEdit ?? false,
            "selection.canEditActiveSources" => CanEditActiveSources(snapshot),
            "selection.hasSavedSourceDraft" => snapshot.Selection is { CanEdit: true, HasSavedDraft: true },
            "selection.isRenaming" => snapshot.Selection?.IsRenaming ?? false,
            "selection.hasExtensionEditor" => snapshot.Selection?.HasExtensionEditor ?? false,
            "selection.canEditExtensions" => snapshot.Selection?.CanEditExtensions ?? false,
            "selection.canEditGraph" => snapshot.Selection?.CanEditGraph ?? false,
            "selection.canEditDetails" => snapshot.Selection?.CanEditDetails ?? false,
            "selection.parentSpaceId" => snapshot.Selection?.ParentSpaceId,
            "selection.effectiveModelLabel" => snapshot.Selection?.EffectiveModelLabel ?? string.Empty,
            "selection.webAccessLabel" => snapshot.Selection?.WebAccessLabel ?? string.Empty,
            "selection.memoryScopeLabel" => snapshot.Selection?.MemoryScopeLabel ?? string.Empty,
            "selection.fileSources" => snapshot.Selection?.FileSources ?? [],
            "selection.hasSources" => snapshot.Selection is { } sourceSelection && (sourceSelection.ContextReferences.Count > 0 || sourceSelection.FileSources.Count > 0),
            "selection.contextReferences" => snapshot.Selection?.ContextReferences ?? [],
            "selection.hasContextReferences" => snapshot.Selection?.ContextReferences.Count > 0,
            "selection.capabilities" => snapshot.Selection?.Capabilities ?? [],
            "selection.hasCapabilities" => snapshot.Selection?.Capabilities.Count > 0,
            _ => Unresolved
        };
        return !ReferenceEquals(value, Unresolved);
    }

    public bool TrySetValue(string path, object? value)
    {
        switch (path)
        {
            case "spaces.query":
                _ = _dispatch("spaces.set-query", value, CancellationToken.None);
                return true;
            case "spaces.conversationQuery":
                _ = _dispatch("spaces.set-conversation-query", value, CancellationToken.None);
                return true;
            case "spaces.selectedMoveParentIndex":
                if (value is int index)
                    _ = _dispatch("spaces.select-move-parent", index, CancellationToken.None);
                return true;
            case "spaces.renameDraft":
                _ = _dispatch("spaces.set-rename-draft", value, CancellationToken.None);
                return true;
            default:
                return false;
        }
    }

    private static bool CanEditActiveSources(SpacesHomeViewState snapshot) =>
        !snapshot.IsLoading && snapshot.Selection is { CanEdit: true, HasSavedDraft: false };

    public bool? IsActionAvailable(string command)
    {
        if (!KnownCommands.Contains(command))
            return null;

        var snapshot = Snapshot;
        var selection = snapshot.Selection;
        return command switch
        {
            "spaces.rename" or "spaces.move" or "spaces.archive" => selection is { CanEdit: true },
            "spaces.fork" => selection is not null,
            "spaces.restore" => !snapshot.IsLoading && snapshot.ArchivedSpaces.Count > 0,
            "spaces.add-context" or "spaces.remove-file-source" or "spaces.remove-context-reference" => CanEditActiveSources(snapshot),
            "spaces.confirm-rename" => snapshot.PendingRenameSpaceId.HasValue,
            "spaces.edit-extensions" => selection is { CanEditExtensions: true },
            "spaces.edit-graph" => selection is { CanEditGraph: true },
            "spaces.edit-details" => !snapshot.IsLoading && selection is { CanEditDetails: true, IsBuiltIn: false },
            _ => true
        };
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!KnownCommands.Contains(command))
            throw new InvalidOperationException($"Spaces Home CUI command '{command}' is not owned by this binding.");

        await _dispatch(command, parameter, cancellationToken);
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        var snapshot = Snapshot;

        if (item is SpacesHomeItem homeItem && OwnsHomeItem(homeItem))
        {
            value = path.Equals("id", StringComparison.OrdinalIgnoreCase) ? homeItem.Id
                : path.Equals("restoreTarget", StringComparison.OrdinalIgnoreCase) ? homeItem
                : path.Equals("restoreLabel", StringComparison.OrdinalIgnoreCase) ? $"Restore {homeItem.Name}"
                : path.Equals("name", StringComparison.OrdinalIgnoreCase) ? homeItem.Name
                : path.Equals("iconSource", StringComparison.OrdinalIgnoreCase) ? IconSource(homeItem.IconKey)
                : path.Equals("navigationRole", StringComparison.OrdinalIgnoreCase) ? (snapshot.Selection?.Id == homeItem.Id ? "SelectedNavigation" : "Navigation")
                : path.Equals("isSelected", StringComparison.OrdinalIgnoreCase) ? snapshot.Selection?.Id == homeItem.Id
                : path.Equals("tooltip", StringComparison.OrdinalIgnoreCase) ?
                    string.IsNullOrWhiteSpace(homeItem.Summary) ? homeItem.Name : $"{homeItem.Name}\n{homeItem.Summary}"
                : path.Equals("openLabel", StringComparison.OrdinalIgnoreCase) ? $"Open {homeItem.Name}"
                : path.Equals("customLabel", StringComparison.OrdinalIgnoreCase) ? $"{homeItem.Name}, custom Space"
                : path.Equals("actionsLabel", StringComparison.OrdinalIgnoreCase) ? $"Actions for {homeItem.Name}"
                : path.Equals("renameLabel", StringComparison.OrdinalIgnoreCase) ? $"Rename {homeItem.Name}"
                : path.Equals("moveLabel", StringComparison.OrdinalIgnoreCase) ? $"Move {homeItem.Name}"
                : path.Equals("forkLabel", StringComparison.OrdinalIgnoreCase) ? $"Make a copy of {homeItem.Name}"
                : path.Equals("archiveLabel", StringComparison.OrdinalIgnoreCase) ? $"Archive {homeItem.Name}"
                : path.Equals("summary", StringComparison.OrdinalIgnoreCase) ? Summary(homeItem)
                : path.Equals("mayFindChats", StringComparison.OrdinalIgnoreCase) ? !snapshot.IsManaging && !snapshot.SidebarCollapsed && snapshot.Selection?.Id == homeItem.Id && homeItem.Id == Haven.Application.SpaceRegistry.ChatSpaceId
                : path.Equals("settingsLabel", StringComparison.OrdinalIgnoreCase) ? $"{homeItem.Name} settings"
                : path.Equals("scopeKey", StringComparison.OrdinalIgnoreCase) ? homeItem.ScopeKey
                : path.Equals("isBuiltIn", StringComparison.OrdinalIgnoreCase) ? homeItem.IsBuiltIn
                : path.Equals("parentSpaceId", StringComparison.OrdinalIgnoreCase) ? homeItem.ParentSpaceId
                : path.Equals("position", StringComparison.OrdinalIgnoreCase) ? homeItem.Position
                : path.Equals("revision", StringComparison.OrdinalIgnoreCase) ? homeItem.Revision
                : path.Equals("canEdit", StringComparison.OrdinalIgnoreCase) ? homeItem.CanEdit
                : null;
            return value is not null;
        }

        if (item is SpacesHomeConversationRow conversation)
        {
            value = path.Equals("id", StringComparison.OrdinalIgnoreCase) ? conversation.Id
                : path.Equals("title", StringComparison.OrdinalIgnoreCase) ? conversation.Title
                : path.Equals("detail", StringComparison.OrdinalIgnoreCase) ? conversation.Detail
                : path.Equals("hasDetail", StringComparison.OrdinalIgnoreCase) ? conversation.Detail.Length != 0
                : path.Equals("updatedLabel", StringComparison.OrdinalIgnoreCase) ? conversation.UpdatedLabel
                : path.Equals("tooltip", StringComparison.OrdinalIgnoreCase) ? $"{conversation.Title}\n{conversation.UpdatedLabel}"
                : path.Equals("navigationRole", StringComparison.OrdinalIgnoreCase) ? (conversation.IsCurrent ? "SelectedNavigation" : "Navigation")
                : path.Equals("isCurrent", StringComparison.OrdinalIgnoreCase) ? conversation.IsCurrent
                : path.Equals("openLabel", StringComparison.OrdinalIgnoreCase) ? conversation.Detail.Length == 0
                    ? $"Open conversation {conversation.Title}"
                    : $"Open conversation {conversation.Title}, {conversation.Detail}"
                : null;
            return value is not null;
        }

        if (item is SpacesHomeSidebarRow sidebarItem)
        {
            value = path.Equals("sidebarItemId", StringComparison.OrdinalIgnoreCase) ? sidebarItem.SidebarItemId
                : path.Equals("label", StringComparison.OrdinalIgnoreCase) ? sidebarItem.Label
                : path.Equals("iconSource", StringComparison.OrdinalIgnoreCase) ? IconSource(sidebarItem.IconKey)
                : path.Equals("targetKind", StringComparison.OrdinalIgnoreCase) ? sidebarItem.TargetKind
                : path.Equals("isActionable", StringComparison.OrdinalIgnoreCase) ? sidebarItem.IsActionable
                : path.Equals("openLabel", StringComparison.OrdinalIgnoreCase) ? sidebarItem.OpenLabel
                : null;
            return value is not null;
        }

        if (item is SpacesHomeFileSource source && snapshot.Selection?.FileSources.Any(current => ReferenceEquals(current, source)) == true)
        {
            value = path.ToLowerInvariant() switch
            {
                "path" => source.Path,
                "name" => source.Name,
                "accesslabel" => source.AccessLabel,
                "removelabel" => $"Remove {source.Name} from this Space",
                "removetarget" => source,
                _ => null
            };
            return value is not null;
        }

        if (item is SpacesHomeContextReference reference && OwnsContextReference(reference))
        {
            value = path.Equals("id", StringComparison.OrdinalIgnoreCase) ? reference.ContextId
                : path.Equals("label", StringComparison.OrdinalIgnoreCase) ? reference.Label
                : path.Equals("permissionLabel", StringComparison.OrdinalIgnoreCase) ? reference.PermissionLabel
                : path.Equals("indexStateLabel", StringComparison.OrdinalIgnoreCase) ? reference.IndexStateLabel
                : path.Equals("ownerLabel", StringComparison.OrdinalIgnoreCase) ? reference.OwnerLabel
                : path.Equals("revisionLabel", StringComparison.OrdinalIgnoreCase) ? reference.RevisionLabel
                : path.Equals("inclusionLabel", StringComparison.OrdinalIgnoreCase) ? reference.InclusionLabel
                : path.Equals("removeTarget", StringComparison.OrdinalIgnoreCase) ? reference
                : path.Equals("removeLabel", StringComparison.OrdinalIgnoreCase) ? $"Remove {reference.Label} from this Space"
                : null;
            return value is not null;
        }

        if (item is SpacesHomeCapability capability && snapshot.Selection?.Capabilities.Contains(capability) == true)
        {
            value = path.Equals("id", StringComparison.OrdinalIgnoreCase) ? capability.Id
                : path.Equals("label", StringComparison.OrdinalIgnoreCase) ? capability.Label
                : null;
            return value is not null;
        }

        return false;

        bool OwnsHomeItem(SpacesHomeItem candidate) =>
            (snapshot.NavigationBuiltIns ?? snapshot.BuiltIns).Contains(candidate) ||
            (snapshot.NavigationCustomSpaces ?? snapshot.CustomSpaces).Contains(candidate) ||
            snapshot.ArchivedSpaces.Contains(candidate);

        bool OwnsContextReference(SpacesHomeContextReference candidate) =>
            snapshot.Selection?.ContextReferences.Contains(candidate) == true;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    private static string IconSource(string? key)
    {
        // The existing resolver accepts bounded symbolic keys. Unknown or malformed
        // custom keys use the catalog's visible fallback without rewriting user data.
        var symbolic = key?.Trim() ?? string.Empty;
        return symbolic.Length is > 0 and <= 64 && symbolic.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
            ? "icon:" + symbolic : "icon:unknown";
    }

    private static readonly object Unresolved = new();
}
