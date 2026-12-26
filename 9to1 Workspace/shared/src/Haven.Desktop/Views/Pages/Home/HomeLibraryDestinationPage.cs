using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Apps.Boards.App;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Browse;
using Haven.Desktop.Services;
using HavenOS.Home;
using HavenOS.Home.Core;
using System.ComponentModel;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Host adapter for the SAME canonical Home Library and shared domain/index owner.
/// The host keeps page work/navigation custody; Notes and Home remain the canonical owners.</summary>
internal sealed partial class HomeLibraryDestinationPage : UserControl, ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private sealed record LibraryRow(string Key, string DisplayName, string OwnerApp, string ArtifactType,
        string LastModified, string? Location, string? Owner, string? SharedBy, bool IsRecent, bool IsPinned,
        bool IsShared, bool IsGenerated, HomeDeepLink Target, string AppName, string IconSource,
        string FavouriteLabel, string FavouriteGlyph, int CardRow, int CardColumn);
    private sealed record AppChoice(string? Id, string Name)
    { public override string ToString() => Name; }

    private readonly HomeLibraryService _library;
    private readonly IHomeOriginalLibrarySource? _source;
    private readonly Func<CancellationToken, Task> _admit;
    private readonly Func<HomeDeepLink, Task, bool> _queue;
    private readonly Func<HomeDeepLink, CancellationToken, Task>? _prepareNavigation;
    private readonly Func<HomeArtifactReference, CancellationToken, Task<BoardEmbeddedArtifactReference?>>? _selectArtifact;
    private Func<HomeDeepLink, CancellationToken, Task<HomeDeepLink?>>? _selectBoardFolder;
    private HomeDeepLink? _selectedBoardFolder;
    private Func<CancellationToken, Task>? _openFilesSetup;
    private IBoardsHomeBoardCreationHost? _boardCreationHost;
    private Func<ReadOnlyMemory<byte>>? _createBoardDraft;
    private readonly TaskCompletionSource<BoardEmbeddedArtifactReference?> _selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<HomeDeepLink?> _folderSelection = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CuiControlLoader _loader;
    private readonly CuiViewModel _bindings = new();
    private readonly TextBox _search = new() { MaxLength = 256 };
    private readonly TextBox _boardCreateName = new() { MaxLength = 120, Text = "New board" };
    private readonly ComboBox _ownerFilter = new();
    private readonly Dictionary<string, AppChoice> _knownApps = new(StringComparer.Ordinal);
    private readonly AppChoice _allApps = new(null, "All apps");
    private readonly TextBox _typeFilter = new() { MaxLength = 256 };
    private readonly ComboBox _sort = new() { ItemsSource = new[] { "Recently modified", "Oldest first", "Name", "Type" }, SelectedIndex = 0 };
    private readonly ComboBox _pinnedFilter = new() { ItemsSource = new[] { "Any favourites", "Favourites", "Not favourites" }, SelectedIndex = 0 };
    private readonly ComboBox _sharedFilter = new() { ItemsSource = new[] { "Any sharing", "Shared", "Not shared" }, SelectedIndex = 0 };
    private readonly ComboBox _generatedFilter = new() { ItemsSource = new[] { "Any origin", "Generated", "Not generated" }, SelectedIndex = 0 };
    private readonly DesktopOriginalWorkLifetime _work;
    // Activation callers may stop waiting as soon as the page retires, while the actual
    // admitted query remains owned by _work and is still joined before the page detaches.
    private readonly CancellationTokenSource _activationObservers = new();
    private HomeLibraryPage? _page;
    private LibraryRow[] _rows = [];
    private HomeLibraryQuery _query = new(Limit: 25);
    private DesktopOriginalWorkLifetime.Original? _opening;
    private Task? _initialization;
    private Task<bool>? _preparation;
    private long _generation;
    private bool _active, _busy, _stopped;
    private bool _dashboardPresentation, _showFilters, _updatingFilters;
    private int _cardColumns = 1;
    private readonly double _initialInterfaceScale;
    private string _status = "Loading Library…";
    internal string? SelectedBoardCreateDisplayName { get; private set; }

    private event PropertyChangedEventHandler? _bindingPropertyChanged;
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => _bindingPropertyChanged += value;
        remove => _bindingPropertyChanged -= value;
    }

    internal HomeLibraryDestinationPage(Func<IHomeDeepLinkRouter, HomeLibraryService> create,
        Func<CancellationToken, Task> admit, Func<HomeDeepLink, Task, bool> queue,
        IHomeOriginalLibrarySource? ownedSource = null, CuiThemePreferenceContext? theme = null,
        Func<HomeDeepLink, CancellationToken, Task>? prepareNavigation = null,
        Func<HomeArtifactReference, CancellationToken, Task<BoardEmbeddedArtifactReference?>>? selectArtifact = null)
    {
        Dispatcher.UIThread.VerifyAccess(); _admit = admit; _queue = queue; _source = ownedSource;
        _prepareNavigation = prepareNavigation; _selectArtifact = selectArtifact;
        _initialInterfaceScale = theme?.Current.Accessibility.DisplayScale ?? 1;
        _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
        _loader.BindChoiceIcons(_ownerFilter, choice => choice is AppChoice app ? app.Id switch
        {
            null => "icon:apps", "write" => "icon:file-pen", "files" => "icon:folder",
            "data" => "icon:workbook", "boards" => "icon:boards", "present" => "icon:present",
            "spaces" => "icon:chat", _ => "icon:file"
        } : null);
        _loader.BindChoiceIcons(_sort, choice => choice switch
        {
            "Recently modified" => "icon:sort-desc", "Oldest first" => "icon:sort-asc",
            "Name" => "icon:text", _ => "icon:file"
        });
        _ownerFilter.ItemsSource = new[] { _allApps }; _ownerFilter.SelectedItem = _allApps;
        _bindings.PropertyChanged += (_, args) => _bindingPropertyChanged?.Invoke(this, args);
        if (ownedSource is NativeCompositeHomeLibrarySource mixed)
            RefreshOwnerChoices(mixed.OwnerApps);
        if (_selectArtifact is not null) _status = "Choose a Write document to embed. The selected reference does not grant content access.";
        _work = new(StopAsync, CleanupAsync); _library = create(new Router(this));
        var document = HomeCuiSurface.LoadDefault().Document;
        var scope = document.Components.Single(component => component.IsThemeScope);
        var fragment = Descendants(scope).Single(component => component.AuthoredId == "library-page");
        var themeScope = new CuiComponent(scope.Type, scope.Name, scope.Classes, scope.Properties, scope.Actions,
            [fragment], scope.Condition, scope.List, scope.Span, scope.DefaultTheme, scope.Repeat,
            scope.ElseChildren, scope.Groups, scope.IsDefinition, scope.PropertyRegion);
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _loader.SetActionDispatcher(this); _loader.SetBindingContext(this);
        _loader.BindAuthoredControl("library-search", _ => _search);
        _loader.BindAuthoredControl("library-board-create-name", _ => _boardCreateName);
        _loader.BindAuthoredControl("library-owner-filter", _ => _ownerFilter);
        _loader.BindAuthoredControl("library-type-filter", _ => _typeFilter);
        _loader.BindAuthoredControl("library-sort", _ => _sort);
        _loader.BindAuthoredControl("library-pinned-filter", _ => _pinnedFilter);
        _loader.BindAuthoredControl("library-shared-filter", _ => _sharedFilter);
        _loader.BindAuthoredControl("library-generated-filter", _ => _generatedFilter);
        _search.TextChanged += (_, _) => RefreshBindings();
        _search.KeyDown += OnLibrarySearchKey;
        _ownerFilter.SelectionChanged += (_, _) =>
        {
            if (_updatingFilters) return;
            if (!IsSelectionMode && !_dashboardPresentation && IsActionAvailable("SearchLibrary") == true)
                _ = DispatchAsync("SearchLibrary", null);
            else RefreshBindings();
        };
        _typeFilter.TextChanged += (_, _) => RefreshBindings();
        _sort.SelectionChanged += (_, _) => RefreshBindings(); _pinnedFilter.SelectionChanged += (_, _) => RefreshBindings();
        _sharedFilter.SelectionChanged += (_, _) => RefreshBindings(); _generatedFilter.SelectionChanged += (_, _) => RefreshBindings();
        var loaded = _loader.TryLoad(document with { Components = [themeScope] });
        if (loaded.Root is null || loaded.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The canonical Home Library fragment could not be loaded.");
        _loader.WireBindings(loaded.Root); Content = loaded.Root;
        _bindings.Set("IsLibraryBrowseMode", _selectBoardFolder is null && _selectArtifact is null);
        SizeChanged += (_, args) => ApplyLibraryWidth(args.NewSize.Width);
        loaded.Root.ResourcesChanged += (_, _) => ApplyLibraryWidth(Bounds.Width);
        ApplyLibraryWidth(Bounds.Width);
        RefreshBindings();
    }
    internal bool IsAlive => !_work.IsRetiring;
    /// <summary>Binds a native shell surface to the loaded Home CUI root's theme resources.
    /// The returned binding belongs to the caller and should live only as long as its shell.</summary>
    internal IDisposable BindWindowBackground(Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(window);
        if (Content is not Control root)
            throw new InvalidOperationException("The Home Library CUI root is not loaded.");
        return window.Bind(Window.BackgroundProperty, root.GetResourceObservable("CuiBackgroundBrush"));
    }
    internal HomeLibraryPage? Current => _page;
    internal Task? OriginalInitialization => _initialization;
    internal Task? OriginalClose => _work.OriginalClose;
    internal Task<BoardEmbeddedArtifactReference?> Selection => _selection.Task;
    internal void SetFilesSetupContinuation(Func<CancellationToken, Task> openFilesSetup) => _openFilesSetup = openFilesSetup;
    internal Task RefreshBoardFoldersAsync(CancellationToken token) => DispatchAsync("RefreshLibrary", null, token).AsTask();
    internal Task<HomeDeepLink?> FolderSelection => _folderSelection.Task;
    internal bool IsSelectionMode => _selectArtifact is not null || _selectBoardFolder is not null;
    internal Task WhenActionsIdleAsync() => _loader.WhenActionsIdleAsync();
    internal void SetDashboardPresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_active || _initialization is not null || IsSelectionMode || _boardCreationHost is not null)
            throw new InvalidOperationException("Choose the compact Library presentation before its first activation.");
        _dashboardPresentation = true;
        _query = _query with { Limit = 3 };
        ApplyLibraryWidth(Bounds.Width);
        RefreshBindings();
    }

    private void SelectOwnerApp(string? id)
    {
        if (id is not null && !_knownApps.ContainsKey(id)) _knownApps.Add(id, new(id, AppName(id)));
        _updatingFilters = true;
        try
        {
            _ownerFilter.ItemsSource = new[] { _allApps }.Concat(_knownApps.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)).ToArray();
            _ownerFilter.SelectedItem = id is null ? _allApps : _knownApps[id];
        }
        finally { _updatingFilters = false; }
    }

    private void RefreshOwnerChoices(IEnumerable<string> owners)
    {
        var selected = (_ownerFilter.SelectedItem as AppChoice)?.Id;
        var changed = false;
        foreach (var owner in owners.Distinct(StringComparer.Ordinal))
            if (!_knownApps.ContainsKey(owner)) { _knownApps.Add(owner, new(owner, AppName(owner))); changed = true; }
        if (changed) SelectOwnerApp(selected);
    }

    private static string AppName(string app) => app switch
    {
        "boards" => "Boards", "files" => "Files", "write" => "Write", "spaces" => "Spaces",
        "build" => "Build", "plan" => "Plan", "present" => "Present", "data" => "Data", _ => app
    };

    // These are canonical source-app IDs from permitted references, never display-title guesses.
    private static string ItemIcon(HomeArtifactReference item) => item.OpenLink.TargetRouteId switch
    {
        "files.board" => "ownerbrand:boards|boards",
        "files.preview" => Path.GetExtension(item.DisplayName).ToLowerInvariant() switch
        {
            ".htm" or ".html" => "icon:html",
            ".js" or ".cs" or ".py" or ".css" or ".xml" or ".json" or ".sql" or ".cui" => "icon:file-code",
            ".csv" => "icon:table",
            ".md" => "icon:file-pen",
            _ => "icon:file"
        },
        _ => AppIcon(item.OwnerApp)
    };

    private static string AppIcon(string app) => app switch
    {
        "boards" => "ownerbrand:boards|boards", "files" => "ownerbrand:files|folder",
        "write" => "ownerbrand:write|file", "present" => "ownerbrand:present|slides",
        "spaces" => "ownerbrand:spaces|chat", "data" => "ownerbrand:data|table", _ => "icon:file"
    };

    private void ApplyLibraryWidth(double physicalWidth)
    {
        if (_stopped || _work.IsRetiring) return;
        var scale = Content is Control root ? CuiInterfaceScale.For(root) : _initialInterfaceScale;
        var width = CuiInterfaceScale.LogicalWidth(physicalWidth, scale);
        var wide = width >= 780;
        var columns = _dashboardPresentation ? 1 : width >= 900 ? 3 : width >= 580 ? 2 : 1;
        _wideLibrary = wide;
        _bindings.Set("LibraryWide", wide);
        _bindings.Set("LibraryQueryWidth", Math.Clamp(width - (width >= 640 ? 426 : 65), 210, 475));
        _bindings.Set("LibraryShowHeaders", wide && _rows.Length > 0);
        _bindings.Set("LibraryPadding", _selectBoardFolder is not null ? width < 640 ? "20 26 24 30" : "36 48" :
            _dashboardPresentation || IsSelectionMode ? "0" :
            width < 780 ? "16 22 20 32" : "28 28 36 48");
        _bindings.Set("LibraryWidth", _selectBoardFolder is not null ? 660d :
            _dashboardPresentation || IsSelectionMode ? Math.Max(480, width) : 1040d);
        _bindings.Set("LibraryCellColumns", wide ? "2.4fr 1fr 1.8fr 1.3fr 1.4fr" : "1fr 1fr");
        _bindings.Set("LibraryCellRows", wide ? "Auto" : "Auto Auto Auto");
        _bindings.Set("LibraryNameSpan", wide ? 1 : 2);
        _bindings.Set("LibraryAppColumn", wide ? 1 : 0); _bindings.Set("LibraryAppRow", wide ? 0 : 1);
        _bindings.Set("LibraryLocationColumn", wide ? 2 : 1); _bindings.Set("LibraryLocationRow", wide ? 0 : 1);
        _bindings.Set("LibraryAvailabilityColumn", wide ? 3 : 0); _bindings.Set("LibraryAvailabilityRow", wide ? 0 : 2);
        _bindings.Set("LibraryDateColumn", wide ? 4 : 1); _bindings.Set("LibraryDateRow", wide ? 0 : 2);
        _bindings.Set("LibraryCardColumns", string.Join(" ", Enumerable.Repeat("1fr", columns)));
        _bindings.Set("LibraryScroll", !_dashboardPresentation);
        if (_cardColumns != columns) { _cardColumns = columns; RefreshBindings(); }
    }
    internal void InvokeOriginalSource(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { body(); return true; });
    internal event EventHandler? LocationChanged;

    internal AppContentAddress Location
    {
        get
        {
            if (_query is { OwnerApp: "files", ArtifactType: "9to1 board document", Text: null })
                return AppContentAddress.Parse("browse://home/library/boards");
            if ((_query.Text is not { } text || text.Length <= 256 && !text.Any(char.IsControl)) &&
                _query.OwnerApp is null or "data" or "files" or "write" or "boards" or "present" or "spaces")
                return BrowseOmniboxSearchRoute.ForView(_query.Text, _query.OwnerApp,
                    _query.Pinned == true ? "favourites" : _query.Shared == true ? "shared" : "recent");
            return AppContentAddress.Parse("browse://home/library");
        }
    }

    // Publish a clean, admitted Library shell without waiting for its first
    // search. The actual search remains owned by this page. Close preflight
    // still joins the original task. Pickers and Dashboard await their results.
    internal async Task ActivateWorkspaceAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsSelectionMode || _dashboardPresentation || _initialization is not null)
        {
            await ActivateAsync(token);
            return;
        }
        await _admit(token);
        token.ThrowIfCancellationRequested();
        if (!IsAlive) return;
        _active = true;
        _query = CurrentQuery(0);
        _ = _work.RunAsync(original => SearchAsync(original, original.Token, 0),
            actual => _initialization = actual);
    }

    internal Task ActivateAsync(CancellationToken token) =>
        ObserveActivationAsync(ActivateOriginalAsync(token), _activationObservers.Token);

    /// <summary>Returns the actual child original for an encompassing owner that must join
    /// source settlement. A departure observer is deliberately a different task contract.</summary>
    internal Task ActivateOriginalAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); _active = true;
        return _work.RunAsync(original => SearchAsync(original, token, _query.Offset), actualTask => _initialization ??= actualTask);
    }
    internal void SetInitialQuery(string ownerApp, string artifactType)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerApp);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactType);
        if (_active || _initialization is not null || _page is not null)
            throw new InvalidOperationException("Set the initial Library filters before its first activation.");
        SelectOwnerApp(ownerApp);
        _typeFilter.Text = artifactType;
    }
    internal void SetInitialView(string text, string? ownerApp, string view)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_active || _initialization is not null || _page is not null)
            throw new InvalidOperationException("Set Library filters before opening the view.");
        if (text.Length != 0) SetInitialSearch(text, ownerApp == "files", ownerApp);
        else SelectOwnerApp(ownerApp);
        _pinnedFilter.SelectedIndex = view == "favourites" ? 1 : 0;
        _sharedFilter.SelectedIndex = view == "shared" ? 1 : 0;
    }

    internal void SetInitialSearch(string text, bool filesOnly, string? ownerApp = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 256 || text.Any(char.IsControl))
            throw new ArgumentException("Use a search of at most 256 characters without control characters.", nameof(text));
        if (_active || _initialization is not null || _page is not null)
            throw new InvalidOperationException("Set the initial Library search before its first activation.");
        _search.Text = text;
        SelectOwnerApp(filesOnly ? "files" : ownerApp);
        _typeFilter.Text = string.Empty;
    }
    internal void SetFolderSelectionMode(Func<HomeDeepLink, CancellationToken, Task<HomeDeepLink?>> selectCurrentFolder)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(selectCurrentFolder);
        if (_active || _initialization is not null || _page is not null || _selectArtifact is not null || _selectBoardFolder is not null)
            throw new InvalidOperationException("Choose folder selection mode before the Library page is activated.");
        _selectBoardFolder = selectCurrentFolder;
        _bindings.Set("IsBoardFolderSelection", true);
        _bindings.Set("IsLibraryBrowseMode", false);
        _status = "Looking for your Boards folder…";
        ApplyLibraryWidth(Bounds.Width);
        SetInitialQuery("files", "Files folder");
        RefreshBindings();
    }
    internal void SetBoardCreationHost(IBoardsHomeBoardCreationHost host, Func<ReadOnlyMemory<byte>> createDraft)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(createDraft);
        if (_active || _initialization is not null || _page is not null || _boardCreationHost is not null ||
            _selectArtifact is not null || _selectBoardFolder is not null)
            throw new InvalidOperationException("Bind the original Boards creation host before activating the Library page.");
        if (!IsBoardsLibraryQuery())
            throw new InvalidOperationException("Expose Board creation only on the filtered Home Files Boards Library page.");
        _boardCreationHost = host;
        _createBoardDraft = createDraft;
        RefreshBindings();
    }
    public bool TryGetValue(string path, out object? value) => _bindings.TryGetValue(path, out value);
    public bool TrySetValue(string path, object? value) => _bindings.TrySetValue(path, value);
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        // The CUI Repeat may retain an item scope while bindings are refreshed (for example
        // when the page enters/leaves its busy state). Accept a re-materialized row only when
        // it still carries the same current Home link object and stable identity; the action
        // dispatcher independently resolves that exact link against the current page.
        if (item is not LibraryRow row || !_rows.Any(current =>
            StringComparer.Ordinal.Equals(current.Key, row.Key) && ReferenceEquals(current.Target, row.Target))) return false;
        value = path.ToLowerInvariant() switch
        {
            "key" => row.Key,
            "displayname" => row.DisplayName,
            "ownerapp" => row.OwnerApp,
            "artifacttype" => row.ArtifactType,
            "lastmodified" => row.LastModified,
            "location" => row.Location,
            "owner" => row.Owner,
            "sharedby" => row.SharedBy,
            "isrecent" => row.IsRecent,
            "ispinned" => row.IsPinned,
            "selected" => _selectedBoardFolder is not null && ReferenceEquals(_selectedBoardFolder, row.Target),
            "isshared" => row.IsShared,
            "isgenerated" => row.IsGenerated,
            "target" => row.Target,
            "appname" => row.AppName,
            "iconsource" => row.IconSource,
            "favouritelabel" => row.FavouriteLabel,
            "favouriteglyph" => row.FavouriteGlyph,
            "availability" => row.Target.TargetRouteId switch
            {
                "files.preview" => "Preview",
                "files.folder" => "Folder",
                "files.board" => "Open in Boards",
                _ => row.OwnerApp is "present" or "spaces" or "data" ? "Saved locally" : "Check on open"
            },
            "cardrow" => row.CardRow,
            "cardcolumn" => row.CardColumn,
            _ => null
        };
        return value is not null;
    }
    public bool TrySetItemValue(object item, string path, object? value) => false;
    private static async Task ObserveActivationAsync(Task actual, CancellationToken retirement) =>
        await actual.WaitAsync(retirement).ConfigureAwait(false);
    internal void Deactivate() { Dispatcher.UIThread.VerifyAccess(); _active = false; ++_generation; }
    public bool? IsActionAvailable(string command) => IsAlive && _active && !_busy && (command switch
    {
        "SearchLibrary" or "RefreshLibrary" => true,
        "SetUpLibraryFiles" => CanSetUpLibraryFiles,
        "LibraryDocumentStep" => ShowDocumentSetup,
        "LibraryWriteSummaries" => CanInclude("write"),
        "LibraryBoardSummaries" => CanInclude("boards"),
        "LibraryDocumentCheck" => ShowDocumentSetup && _documentSetup is not null,
        "ShowRecentLibrary" or "ShowFavouriteLibrary" or "ShowSharedLibrary" or "ToggleLibraryFilters" => !IsSelectionMode && !_dashboardPresentation,
        "OpenBoardFilesSetup" => _selectBoardFolder is not null && _source is Haven.Desktop.Services.NativeHomeFilesLibrarySource { RequiresWorkspaceSetup: true } && _openFilesSetup is not null,
        "ConfirmBoardFolder" => _selectBoardFolder is not null && _selectedBoardFolder is not null && !_folderSelection.Task.IsCompleted,
        "CancelBoardFolder" => _selectBoardFolder is not null && !_folderSelection.Task.IsCompleted,
        "CreateHomeLibraryBoard" => CanCreateHomeLibraryBoard,
        "RetryHomeLibraryBoardSettlement" => CanShowBoardCreationActions && _boardCreationHost?.CanRetryCreationSettlement == true,
        "InspectHomeLibraryBoardCreation" => CanShowBoardCreationActions && _boardCreationHost?.CanInspectUnknownCreation == true,
        "OpenRecordedHomeLibraryBoard" => CanShowBoardCreationActions && _boardCreationHost?.CanOpenRecordedBoard == true,
        "RetryOpenHomeLibraryBoard" => CanShowBoardCreationActions && _boardCreationHost?.CanRetryOpenCreatedBoard == true,
        "NextLibraryPage" => _page?.HasMore == true && QueryInputsMatchCurrentPage(),
        "PreviousLibraryPage" => _query.Offset > 0 && QueryInputsMatchCurrentPage(),
        "OpenHomeLibraryArtifact" => _page?.Items.Count > 0,
        "ToggleHomeLibraryPin" => _selectArtifact is null && _selectBoardFolder is null && _page?.Items.Count > 0,
        _ => false
    });
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsActionAvailable(command) != true) throw new InvalidOperationException("This Library action is unavailable.");
        if (command == "ToggleLibraryFilters")
        { _showFilters = !_showFilters; RefreshBindings(); return ValueTask.CompletedTask; }
        return new(_work.RunAsync(async original =>
        {
            var generation = _generation;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (command is "LibraryWriteSummaries" or "LibraryBoardSummaries")
                {
                    var app = command == "LibraryWriteSummaries" ? "write" : "boards";
                    if (CanInclude(app)) await SearchAsync(original, cancellationToken, 0, app);
                    return;
                }
                if (command is "LibraryDocumentCheck" or "LibraryDocumentStep")
                {
                    await ConfigureDocumentsAsync(original, command == "LibraryDocumentCheck", cancellationToken);
                    return;
                }
                if (command == "SetUpLibraryFiles")
                {
                    await original.AwaitAsync(_admit(original.Token));
                    if (original.IsAcceptedPublicationCurrent && CanSetUpLibraryFiles)
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            var accepted = QueueFilesSetup!(Task.WhenAll(original.Task, _loader.WhenActionsIdleAsync()));
                            _status = accepted ? "Finish setup in Files, then return here and refresh." : "Files couldn’t open. Try again.";
                        });
                    return;
                }
                if (command == "OpenBoardFilesSetup")
                {
                    _busy = true; RefreshBindings();
                    await original.AwaitAsync(_openFilesSetup!(original.Token));
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() => _status = "Complete Files setup in its tab. This Board choice is preserved; return here to refresh folders if setup is cancelled.");
                    return;
                }
                if (command == "CancelBoardFolder")
                {
                    original.RunAcceptedPublicationCallback(() => _folderSelection.TrySetResult(null));
                    return;
                }
                if (command == "ConfirmBoardFolder")
                {
                    var selectedLink = _selectedBoardFolder;
                    if (selectedLink is null || _page?.Items.Any(item => ReferenceEquals(item.OpenLink, selectedLink)) != true)
                        throw new UnauthorizedAccessException("Select a folder from the current Files results.");
                    _busy = true; RefreshBindings();
                    var checkedLink = await original.AwaitAsync(_selectBoardFolder!(selectedLink, original.Token));
                    await original.AwaitAsync(_admit(original.Token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    if (!ReferenceEquals(checkedLink, selectedLink))
                    {
                        original.RunAcceptedPublicationCallback(() => { _selectedBoardFolder = null; _status = "The selected folder changed. Select it again."; });
                        return;
                    }
                    var displayName = _boardCreateName.Text?.Trim();
                    if (displayName?.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase) == true)
                        displayName = displayName[..^".9to1board".Length].TrimEnd();
                    if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120 ||
                        displayName is "." or ".." || displayName.IndexOfAny(['/', '\\', '\0']) >= 0 || displayName.Any(char.IsControl))
                    {
                        original.RunAcceptedPublicationCallback(() => _status = "Enter a board file name of 1–120 characters without path separators.");
                        return;
                    }
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        SelectedBoardCreateDisplayName = displayName;
                        _folderSelection.TrySetResult(selectedLink);
                    });
                    return;
                }
                if (command is "ShowRecentLibrary" or "ShowFavouriteLibrary" or "ShowSharedLibrary")
                {
                    _pinnedFilter.SelectedIndex = command == "ShowFavouriteLibrary" ? 1 : 0;
                    _sharedFilter.SelectedIndex = command == "ShowSharedLibrary" ? 1 : 0;
                    _sort.SelectedIndex = 0;
                    await SearchAsync(original, cancellationToken, 0); return;
                }
                if (command is "NextLibraryPage" or "PreviousLibraryPage" or "SearchLibrary" or "RefreshLibrary")
                {
                    var offset = command == "NextLibraryPage" ? _query.Offset + _query.Limit :
                        command == "PreviousLibraryPage" ? Math.Max(0, _query.Offset - _query.Limit) : 0;
                    await SearchAsync(original, cancellationToken, offset); return;
                }
                if (command is "CreateHomeLibraryBoard" or "RetryHomeLibraryBoardSettlement" or
                    "InspectHomeLibraryBoardCreation" or "OpenRecordedHomeLibraryBoard" or "RetryOpenHomeLibraryBoard")
                {
                    _busy = true; RefreshBindings();
                    await RunBoardCreationActionAsync(command, original, cancellationToken);
                    return;
                }
                var selected = _page?.Items.SingleOrDefault(item => ReferenceEquals(item.OpenLink, parameter));
                if (selected is null) throw new UnauthorizedAccessException("Choose an actual item from the current Library page.");
                _busy = true; RefreshBindings();
                await original.AwaitAsync(_admit(original.Token));
                if (!original.IsAcceptedPublicationCurrent) return;
                if (_selectArtifact is { } select)
                {
                    var reference = await original.AwaitAsync(select(selected, original.Token));
                    await original.AwaitAsync(_admit(original.Token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    if (reference is not null)
                    {
                        reference.Validate();
                        if (reference.ApplicationId != selected.OwnerApp || reference.ArtifactId.ToString("D") != selected.ArtifactId)
                            throw new UnauthorizedAccessException("The selected reference does not match this Home Library row.");
                        original.RunAcceptedPublicationCallback(() => _selection.TrySetResult(reference));
                    }
                    return;
                }
                if (_selectBoardFolder is { } selectFolder)
                {
                    if (selected.OwnerApp != "files" || selected.ArtifactType != "Files folder" ||
                        selected.OpenLink.TargetRouteId != "files.folder")
                        throw new UnauthorizedAccessException("Choose a folder from the current Files Library results.");
                    var selectedFolder = await original.AwaitAsync(selectFolder(selected.OpenLink, original.Token));
                    await original.AwaitAsync(_admit(original.Token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    if (selectedFolder is not null)
                    {
                        if (!ReferenceEquals(selectedFolder, selected.OpenLink) || selectedFolder.OwnerApp != "files" ||
                            selectedFolder.TargetRouteId != "files.folder")
                            throw new UnauthorizedAccessException("The original Files folder selection no longer matches this Library row.");
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            _selectedBoardFolder = selectedFolder;
                            _status = "Folder selected. Choose Create to save your Board, or Cancel to return.";
                        });
                    }
                    else if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() => _status = "This row is not the currently configured Boards folder. Choose the registered Boards folder.");
                    return;
                }
                if (command == "ToggleHomeLibraryPin")
                {
                    var result = await original.AwaitAsync(_library.SetPinnedAsync(selected.OwnerApp, selected.ArtifactId,
                        !selected.IsPinned, original.Token));
                    await original.AwaitAsync(_admit(original.Token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    if (result.Succeeded)
                    {
                        // A confirmed preference changes no document. Preserve the
                        // exact issued open links, scroll position and query unless
                        // membership in a filtered result has actually changed.
                        if (_query.Pinned is null && _page is { } current)
                        {
                            original.RunAcceptedPublicationCallback(() => _page = current with
                            {
                                Items = current.Items.Select(row => ReferenceEquals(row, selected)
                                    ? row with { IsPinned = !selected.IsPinned } : row).ToArray()
                            });
                        }
                        else
                        {
                            var offset = _page is { Items.Count: 1, HasMore: false }
                                ? Math.Max(0, _query.Offset - _query.Limit) : _query.Offset;
                            await SearchAsync(original, cancellationToken, offset);
                        }
                        if (original.IsAcceptedPublicationCurrent && _page?.Succeeded == true)
                            original.RunAcceptedPublicationCallback(() => _status = selected.IsPinned
                                ? "Removed from favourites." : "Added to favourites.");
                    }
                    else if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() => _status = result.Message);
                    return;
                }
                _opening = original;
                // A deliberate decline is an outcome of the exact owner decision.
                // Join the actual task and inspect its complete terminal payload
                // before classifying it. AwaitAsync would retain even the expected
                // decline as a shutdown fault before the UI could handle it.
                var terminal = await original.ObserveTerminalAsync(
                    _library.OpenAsync(selected.OwnerApp, selected.ArtifactId, original.Token));
                if (!terminal.Succeeded)
                {
                    if (terminal.Causes is [HomeFeatureProviderException { Code: "LibraryReadDeclined" } decline] &&
                        _source?.IsExpectedRefusal(decline) == true)
                    {
                        await original.AwaitAsync(_admit(original.Token));
                        if (original.IsAcceptedPublicationCurrent)
                            original.RunAcceptedPublicationCallback(() => _status = decline.Message);
                        return;
                    }
                    foreach (var cause in terminal.Causes) original.Retain(cause);
                    if (terminal.Causes.Count == 1)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(terminal.Causes[0]).Throw();
                    throw new AggregateException("The Library operation did not settle cleanly.", terminal.Causes);
                }
                var opened = terminal.Value ?? throw new InvalidDataException("Missing Library open receipt.");
                await original.AwaitAsync(_admit(original.Token));
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        if (!opened.Succeeded) _page = null;
                        _status = opened.Succeeded ? "" : opened.Message;
                    });
            }
            catch (Exception cause) when (IsBoardCreationAction(command))
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() => _status =
                        "Home could not confirm the Board operation. Use the available recovery action before starting another Board. " + cause.Message);
            }
            catch (Exception cause) when (_source?.IsExpectedRefusal(cause) == true)
            { if (original.IsAcceptedPublicationCurrent) ClearUnavailable(cause.Message); }
            catch
            { if (original.IsAcceptedPublicationCurrent) ClearUnavailable("Library couldn’t refresh. Your items are unchanged."); throw; }
            finally
            {
                _opening = null; _busy = false;
                if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshBindings);
            }
        }));
    }
    private async Task SearchAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken caller, int offset, string? include = null)
    {
        _selectedBoardFolder = null;
        var generation = ++_generation;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
        caller.ThrowIfCancellationRequested();
        _busy = true;
        if (!_dashboardPresentation && !IsSelectionMode) _status = _page is null ? "Loading Library…" : "Updating results…";
        RefreshBindings();
        try
        {
            await original.AwaitAsync(_admit(original.Token));
            if (!original.IsAcceptedPublicationCurrent) return;
            var query = CurrentQuery(offset);
            if (include is not null && _source is NativeCompositeHomeLibrarySource mixed)
                mixed.OfferReviewFor(include, query);
            var page = await original.AwaitAsync(_library.SearchAsync(query, original.Token));
            await original.AwaitAsync(_admit(original.Token));
            caller.ThrowIfCancellationRequested();
            if (!original.IsAcceptedPublicationCurrent) return;
            original.RunAcceptedPublicationCallback(() =>
            {
                _query = query; _page = page.Succeeded ? page : null;
                _status = page.Code == "LibraryNeedsDocuments" && HasDocumentOptions ? "" : page.Message;
                // The create source can currently offer one registered destination.
                // Display it immediately. Confirmation still rechecks this same link
                // through the original Files owner before presenting a create request.
                if (_selectBoardFolder is not null && _page is { Items.Count: 1 } destinations &&
                    destinations.Items[0] is { OwnerApp: "files", ArtifactType: "Files folder" } choice)
                    _selectedBoardFolder = choice.OpenLink;
                if (include is not null && CanInclude(include)) _status = "Access declined. The titles remain hidden.";
                if (page.Succeeded || page.Code == "LibraryNeedsDocuments")
                {
                    RefreshOwnerChoices(page.Items.Select(item => item.OwnerApp));
                    if (!_dashboardPresentation && !IsSelectionMode) LocationChanged?.Invoke(this, EventArgs.Empty);
                }
            });
        }
        catch (Exception cause) when (_source?.IsExpectedRefusal(cause) == true)
        { if (original.IsAcceptedPublicationCurrent) ClearUnavailable(cause.Message); }
        catch
        { if (original.IsAcceptedPublicationCurrent) ClearUnavailable("Library couldn’t load. Try refreshing."); throw; }
        finally
        { _busy = false; if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshBindings); }
    }
    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static bool? ReadFilter(int selectedIndex) => selectedIndex switch { 1 => true, 2 => false, _ => null };
    private HomeLibraryQuery CurrentQuery(int offset) => _query with
    {
        Offset = offset,
        Text = Normalize(_search.Text),
        OwnerApp = (_ownerFilter.SelectedItem as AppChoice)?.Id,
        ArtifactType = Normalize(_typeFilter.Text),
        Pinned = ReadFilter(_pinnedFilter.SelectedIndex),
        Shared = ReadFilter(_sharedFilter.SelectedIndex),
        Generated = ReadFilter(_generatedFilter.SelectedIndex),
        Sort = _sort.SelectedIndex switch { 1 => "oldest", 2 => "name", 3 => "type", _ => "recent" }
    };
    private bool QueryInputsMatchCurrentPage() => _page is not null && CurrentQuery(_query.Offset) == _query;
    private void ClearUnavailable(string status) { _selectedBoardFolder = null; _page = null; _status = status; RefreshBindings(); }
    private void RefreshBindings()
    {
        var available = _active && IsAlive && !_busy;
        var queryMatches = QueryInputsMatchCurrentPage();
        _rows = _page?.Items.Select((item, index) => new LibraryRow(item.OwnerApp + "/" + item.ArtifactId,
            item.DisplayName, item.OwnerApp, item.ArtifactType, item.LastModified.ToLocalTime().ToString("d MMM yyyy, HH:mm"),
            item.Location, item.Owner, item.SharedBy, item.IsRecent, item.IsPinned, item.IsShared, item.IsGenerated,
            item.OpenLink, AppName(item.OwnerApp), ItemIcon(item),
            (item.IsPinned ? "Remove " : "Add ") + item.DisplayName + (item.IsPinned ? " from favourites" : " to favourites"),
            item.IsPinned ? "avares://HavenOS.Apps.Browse.NativeUI/Assets/chrome-favourite.svg" : "icon:heart", index / _cardColumns, index % _cardColumns)).ToArray() ?? [];
        _bindings.Set("LibraryRows", _rows);
        _bindings.Set("LibraryCardRows", string.Join(" ", Enumerable.Repeat("Auto", Math.Max(1, (_rows.Length + _cardColumns - 1) / _cardColumns))));
        _bindings.Set("IsLibraryBrowseMode", !IsSelectionMode && !_dashboardPresentation);
        _bindings.Set("IsLibraryTable", !_dashboardPresentation && _selectBoardFolder is null);
        _bindings.Set("IsDashboardLibrary", _dashboardPresentation);
        // Empty conditional hosts still occupy stack gaps. Compact cards have no
        // browse chrome; their optional source notice owns its own spacing instead.
        _bindings.Set("ShowLibraryBoardActions", CanShowBoardCreationActions);
        _bindings.Set("LibrarySectionGap", _dashboardPresentation || _selectBoardFolder is not null ? 0d : 16d);
        _bindings.Set("LibrarySummaryMargin", _dashboardPresentation ? new Thickness(0, 0, 0, 12) : default(Thickness));
        _bindings.Set("ShowLibraryFilters", _showFilters && !_dashboardPresentation && !IsSelectionMode);
        _bindings.Set("LibraryFilterLabel", _showFilters ? "Fewer filters" : "More filters");
        _bindings.Set("CanSelectLibraryView", available && !_dashboardPresentation && !IsSelectionMode);
        _bindings.Set("IsRecentLibrary", _pinnedFilter.SelectedIndex == 0 && _sharedFilter.SelectedIndex == 0 && _sort.SelectedIndex == 0);
        _bindings.Set("IsFavouriteLibrary", _pinnedFilter.SelectedIndex == 1 && _sharedFilter.SelectedIndex == 0);
        _bindings.Set("IsSharedLibrary", _sharedFilter.SelectedIndex == 1 && _pinnedFilter.SelectedIndex == 0);
        _bindings.Set("LibraryCount", _page is null ? string.Empty : _query.Offset == 0 && !_page.HasMore
            ? _rows.Length == 1 ? "1 item" : $"{_rows.Length} items"
            : $"{_query.Offset + 1}–{_query.Offset + _rows.Length}");
        _bindings.Set("HasLibraryResults", _rows.Length > 0);
        _bindings.Set("HasLibraryEmpty", _selectBoardFolder is null && (_dashboardPresentation || !HasDocumentOptions) &&
            _page is { Succeeded: true, Items.Count: 0 });
        _bindings.Set("IsBoardFolderSelection", _selectBoardFolder is not null);
        _bindings.Set("CanOpenBoardFilesSetup", available && _selectBoardFolder is not null && _source is Haven.Desktop.Services.NativeHomeFilesLibrarySource { RequiresWorkspaceSetup: true } && _openFilesSetup is not null);
        _bindings.Set("CanConfirmBoardFolder", available && _selectedBoardFolder is not null && !_folderSelection.Task.IsCompleted);
        _bindings.Set("CanCancelBoardFolder", available && _selectBoardFolder is not null && !_folderSelection.Task.IsCompleted);
        // Dashboard previews the recent items that are available. Provider
        // setup and per-source notices belong with their controls in Library.
        var notice = !_dashboardPresentation && !_busy && _selectBoardFolder is null &&
            _page?.Succeeded == true ? _source?.AvailabilityNotice : null;
        RefreshDocumentSetup(available);
        var status = _page?.Succeeded == true && _status == _page.Message ? null : _status;
        var summary = string.Join(" ", new[] { status, notice, !_busy && _page is not null && !queryMatches
            ? "Search to apply your changes." : null }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (_selectBoardFolder is not null && _page is { Items.Count: 0 } && string.IsNullOrWhiteSpace(summary))
            summary = available ? "Your Boards folder isn’t available. Check your Files workspace and refresh."
                : "Checking your Boards folder…";
        _bindings.Set("LibrarySummary", summary);
        _bindings.Set("LibraryEmptyMessage", _dashboardPresentation
            ? "Recently edited files and conversations will appear here." : "No items match these filters.");
        _bindings.Set("HasLibrarySummary", !string.IsNullOrWhiteSpace(summary));
        _bindings.Set("CanSearchLibrary", available);
        _bindings.Set("CanOpenHomeLibraryArtifact", available && _page?.Succeeded == true);
        _bindings.Set("CanToggleHomeLibraryPin", _selectArtifact is null && _selectBoardFolder is null && available && _page?.Succeeded == true);
        _bindings.Set("CanNextLibraryPage", available && queryMatches && _page?.HasMore == true);
        _bindings.Set("CanPreviousLibraryPage", available && queryMatches && _query.Offset > 0);
        _bindings.Set("CanCreateHomeLibraryBoard", available && CanCreateHomeLibraryBoard);
        _bindings.Set("CanRetryHomeLibraryBoardSettlement", available && CanShowBoardCreationActions && _boardCreationHost?.CanRetryCreationSettlement == true);
        _bindings.Set("CanInspectHomeLibraryBoardCreation", available && CanShowBoardCreationActions && _boardCreationHost?.CanInspectUnknownCreation == true);
        _bindings.Set("CanOpenRecordedHomeLibraryBoard", available && CanShowBoardCreationActions && _boardCreationHost?.CanOpenRecordedBoard == true);
        _bindings.Set("CanRetryOpenHomeLibraryBoard", available && CanShowBoardCreationActions && _boardCreationHost?.CanRetryOpenCreatedBoard == true);
        _bindings.Set("LibraryPageSummary", _page is { Items.Count: > 0 } page
            ? $"{_query.Offset + 1}–{_query.Offset + page.Items.Count}" : "No matching items.");
        RefreshResultPresentation(available);
        _loader.RefreshBindings();
    }
    private bool IsBoardsLibraryQuery() => StringComparer.Ordinal.Equals((_ownerFilter.SelectedItem as AppChoice)?.Id, "files") &&
        StringComparer.OrdinalIgnoreCase.Equals(Normalize(_typeFilter.Text), "9to1 board document");
    private bool CanShowBoardCreationActions => IsBoardsLibraryQuery() && _boardCreationHost is not null;
    private bool CanCreateHomeLibraryBoard => CanShowBoardCreationActions &&
        _boardCreationHost is { HasUnresolvedCreation: false } && _createBoardDraft is not null;
    private static bool IsBoardCreationAction(string command) => command is "CreateHomeLibraryBoard" or
        "RetryHomeLibraryBoardSettlement" or "InspectHomeLibraryBoardCreation" or
        "OpenRecordedHomeLibraryBoard" or "RetryOpenHomeLibraryBoard";
    private async Task RunBoardCreationActionAsync(string command, DesktopOriginalWorkLifetime.Original original,
        CancellationToken caller)
    {
        var host = _boardCreationHost ?? throw new InvalidOperationException("The original Boards creation host is unavailable.");
        caller.ThrowIfCancellationRequested();
        await original.AwaitAsync(_admit(original.Token));
        if (!original.IsAcceptedPublicationCurrent) return;
        BoardsHomeBoardCreationResult result = command switch
        {
            "CreateHomeLibraryBoard" => await original.AwaitAsync(host.CreateAndOpenAsync(
                (_createBoardDraft ?? throw new InvalidOperationException("The canonical Boards draft producer is unavailable."))(), original.Token)),
            "RetryHomeLibraryBoardSettlement" => await original.AwaitAsync(host.RetryCreationSettlementAsync(original.Token)),
            "InspectHomeLibraryBoardCreation" => await original.AwaitAsync(host.InspectUnknownCreationAsync(original.Token)),
            "OpenRecordedHomeLibraryBoard" => await original.AwaitAsync(host.OpenRecordedBoardAsync(original.Token)),
            "RetryOpenHomeLibraryBoard" => await original.AwaitAsync(host.RetryOpenCreatedBoardAsync(original.Token)),
            _ => throw new InvalidOperationException("This Boards creation action is not owned by Home Library.")
        };
        await original.AwaitAsync(_admit(original.Token));
        if (!original.IsAcceptedPublicationCurrent) return;
        original.RunAcceptedPublicationCallback(() =>
        {
            _status = BoardCreationStatus(result);
            RefreshBindings();
        });
    }
    private static string BoardCreationStatus(BoardsHomeBoardCreationResult result)
    {
        var detail = string.IsNullOrWhiteSpace(result.Message) ? string.Empty : " " + result.Message;
        return result.Outcome switch
        {
            BoardsHomeBoardCreationOutcome.OperationInProgress => "A Board creation or recovery action is already in progress.",
            BoardsHomeBoardCreationOutcome.CancelledBeforeCreate => "Board creation was cancelled before a file was created.",
            BoardsHomeBoardCreationOutcome.CreateFailedBeforeCommit => "The Board was not created." + detail,
            BoardsHomeBoardCreationOutcome.HomeAuditPending => "The create audit is still pending. Retry Home confirmation; do not create another Board." + detail,
            BoardsHomeBoardCreationOutcome.OutcomeUnknown => "The create outcome is uncertain. Check for the saved Board before starting another create." + detail,
            BoardsHomeBoardCreationOutcome.CommittedWithUncertainAudit => "The saved Board was found, but its audit remains uncertain. Open the recorded Board to continue." + detail,
            BoardsHomeBoardCreationOutcome.Opened => "The Board was created and opened." + detail,
            BoardsHomeBoardCreationOutcome.OpenedWithAuditWarning => "The Board was opened; a Home audit warning remains." + detail,
            BoardsHomeBoardCreationOutcome.CreatedOpenFailed => "The Board was created, but opening failed. Retry opening the same Board." + detail,
            _ => "The Board operation returned an unsupported result."
        };
    }
    private sealed class Router(HomeLibraryDestinationPage owner) : IHomeDeepLinkRouter
    {
        public async Task<HomeFeatureNavigationResult> OpenAsync(HomeDeepLink link, CancellationToken cancellationToken = default)
        {
            var dispatch = Dispatcher.UIThread.InvokeAsync<Task<HomeFeatureNavigationResult>>(async () =>
            {
                var original = owner._opening ?? throw new InvalidOperationException("Retain the original Library open action.");
                cancellationToken.ThrowIfCancellationRequested(); original.DemandPublication();
                if (owner._prepareNavigation is { } prepare)
                    await original.AwaitAsync(prepare(link, cancellationToken)); // Actual async source resolution belongs to this open.
                await original.AwaitAsync(owner._admit(original.Token));
                cancellationToken.ThrowIfCancellationRequested(); original.DemandPublication();
                var accepted = false;
                original.RunAcceptedPublicationCallback(() => accepted = owner._queue(link,
                    Task.WhenAll(original.Task, owner._loader.WhenActionsIdleAsync())));
                var request = new HomeFeatureNavigationRequest(link.TargetRouteId!, link.OwnerApp, link.ObjectId, link.Action);
                return new HomeFeatureNavigationResult(accepted, accepted ? "Queued" : "NavigationRefused",
                    accepted ? "Opening in the owning app." : "The original browser no longer accepts this item.", request);
            }).GetTask();
            var actual = await dispatch.ConfigureAwait(false);
            return await actual.ConfigureAwait(false);
        }
    }
    internal Task<bool> TryPrepareToCloseAsync(CancellationToken token)
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        _work.DemandExternalClose(); token.ThrowIfCancellationRequested();
        if (_preparation is null || _preparation.IsCompletedSuccessfully)
            _preparation = PrepareCurrentLibraryAsync();
        // Caller cancellation stops only this wait. The actual initialization, pin/open
        // effects and their retained failures remain owned by this page and preflight.
        return _preparation.WaitAsync(token);
    }
    private async Task<bool> PrepareCurrentLibraryAsync()
    {
        await _loader.WhenActionsIdleAsync().ConfigureAwait(false);
        await _work.JoinAdmittedOriginalsAsync().ConfigureAwait(false);
        return true;
    }
    internal Task CloseAndDrainAsync()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        _selection.TrySetResult(null);
        _folderSelection.TrySetResult(null);
        return _work.CloseAndDrainAsync();
    }
    private async Task StopAsync()
    {
        _activationObservers.Cancel();
        _active = false; ++_generation;
        var failures = new List<Exception>();
        async Task Join(Task task) { try { await task; } catch (Exception cause) { failures.Add(task.Exception ?? cause); } }
        await Join(_loader.WhenActionsIdleAsync());
        if (_preparation is { } preparation) await Join(preparation);
        var disposed = false;
        try { _loader.Dispose(); disposed = true; } catch (Exception cause) { failures.Add(cause); }
        await Join(_loader.WhenActionsIdleAsync());
        _stopped = disposed;
        if (failures.Count > 0) throw new AggregateException("Original Library work failed while closing.", failures);
    }
    private async Task CleanupAsync()
    {
        if (!_stopped) throw new InvalidOperationException("Join the original Library loader before detachment.");
        _search.KeyDown -= OnLibrarySearchKey;
        QueueFilesSetup = null;
        ConfigureDocuments = null;
        _documentSetup = null;
        // DesktopOriginalWorkLifetime invokes cleanup AFTER all admitted page originals,
        // including first activation, settle. Only then seal/join their private index adapter.
        // Sealing it in Stop would fault a delayed query's already-admitted authorization.
        try { if (_source is not null) await _source.DisposeAsync(); }
        finally { _activationObservers.Dispose(); Content = null; }
    }
    private static IEnumerable<CuiComponent> Descendants(CuiComponent node) => new[] { node }
        .Concat(node.Children.SelectMany(Descendants)).Concat(node.ElseChildren.SelectMany(Descendants));
}
