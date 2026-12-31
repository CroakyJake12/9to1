using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Files.NativeUI;

/// <summary>The native host supplies its same Home service graph and captures the original actor before awaiting.
/// This surface owns no provider, storage root, Home graph or installation authority.</summary>
public sealed partial class FilesNativeBrowserSurface : UserControl, IDisposable, IAsyncDisposable,
    ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly FilesNativeBrowserService _browser;
    // Immutable presentation ownership from the trusted host. This is not an access grant.
    private readonly bool _havenOwnsTabs;
    private readonly Func<string, Control, Avalonia.Media.IImage?>? _documentArtwork;
    private readonly FilesCompatibilityPackageOpenCoordinator? _packages;
    private readonly AuthenticatedResourceActor _originalActor;
    private readonly ICuiSceneReadiness _readiness;
    private readonly Func<string, CancellationToken, Task>? _presentCreateFolderReview;
    private readonly CuiThemePreferenceContext? _interfaceTheme;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _originalHostLifetime;
    private CancellationTokenRegistration _originalHostRetirement;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly List<(Guid? ID, string Title, bool IsTrash)> _history = [(null, "Files", false)];
    private readonly ListBox _items = new();
    private long _selectionEpoch;
    private readonly TextBox _search = new() { PlaceholderText = "Search this folder", Width = 280 };
    private readonly TextBox _v10ShareRecipient = new() { PlaceholderText = "Recipient email", MaxLength = 256 };
    private string _canonicalGrantSummary = "Share with a viewer or an editor.";
    private Guid? _canonicalGrantItemId;
    private string? _latestCanonicalGrantId;
    private readonly TextBox _editName = new() { PlaceholderText = "Folder or item name", Width = 210, MaxLength = 255 };
    private readonly string _mutationSession = Guid.NewGuid().ToString("N");
    private FilesNativeBrowserService.PreparedMutation? _pendingMutation;
    private static readonly TimeSpan CutLifetime = TimeSpan.FromMinutes(15);
    private readonly DispatcherTimer _cutExpiry = new() { Interval = CutLifetime };
    private sealed record MoveSource(FilesNativeBrowserPage Page, HostedItemMetadata Item, DateTimeOffset ExpiresAt);
    // Only the alternate (non-Haven) tab owner retains this legacy local intent.
    private MoveSource? _moveSource;
    private bool _havenCutSubscribed;
    // Source-only presentation witness for a committed move notification. It
    // never participates in Paste admission or is a second cut authority.
    private FilesNativeBrowserService.HavenCutIntent? _lastOwnedHavenCut;
    private sealed record LocalRenameDraft(FilesNativeBrowserPage Page, HostedItemMetadata Item);
    private LocalRenameDraft? _localRenameDraft;
    private string? _nameWarning;

    private void FocusNameEditor()
    {
        var page = _page;
        var rename = _localRenameDraft;
        Dispatcher.UIThread.Post(() =>
        {
            if (OriginalAlive() && Available && _pendingMutation is null && ReferenceEquals(_page, page) &&
                _nameEditorVisible && ReferenceEquals(rename, _localRenameDraft))
                RunOriginalNativeMutation(() => { _editName.Focus(); _editName.SelectAll(); });
        }, DispatcherPriority.Input);
    }

    private bool IsCurrentRenameDraft(LocalRenameDraft draft) =>
        ReferenceEquals(_page, draft.Page) && ReferenceEquals(_items.SelectedItem, draft.Item);

    private bool CanBeginLocalRename() => Available && _pendingMutation is null && !InDrive &&
        _page is { } page && _items.SelectedItem is HostedItemMetadata row &&
        _browser.CanRenameNativeSelection(page, row) &&
        (string.IsNullOrWhiteSpace(_editName.Text) ||
            _localRenameDraft is { } draft && IsCurrentRenameDraft(draft));

    private void BeginLocalRename()
    {
        if (!CanBeginLocalRename()) return;
        RunOriginalNativeMutation(() =>
        {
            if (_localRenameDraft is not { } draft || !IsCurrentRenameDraft(draft))
            {
                _nameEditorVisible = true;
                _nameWarning = null;
                _localRenameDraft = new(_page!, (HostedItemMetadata)_items.SelectedItem!);
                _editName.Text = _localRenameDraft.Item.Name;
            }
            if (_localRenameDraft is not { } original || !IsCurrentRenameDraft(original)) return;
            _editName.SelectAll();
            _status = "Enter a new name, then choose Rename to request Home review.";
            Changed();
            // A popup returns keyboard focus on close; transfer it only once closed and
            // only to the same live Files draft, never to a newly selected row.
            Dispatcher.UIThread.Post(() =>
            {
                if (OriginalAlive() && Available && _pendingMutation is null &&
                    ReferenceEquals(_localRenameDraft, original) && IsCurrentRenameDraft(original))
                    RunOriginalNativeMutation(() => _editName.Focus());
            }, DispatcherPriority.Input);
        });
    }

    private void SetCutSource(MoveSource? source)
    {
        _cutExpiry.Stop();
        _moveSource = source;
        if (source is null) return;
        var remaining = source.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return;
        _cutExpiry.Interval = remaining;
        _cutExpiry.Start();
    }

    private FilesNativeBrowserService.HavenCutIntent? ObservedHavenCut =>
        _havenOwnsTabs && OriginalAlive() && !InDrive && _page is { } page
            ? _browser.ObserveHavenCut(page, _originalActor) : null;

    private bool HasDisplayedCut => _havenOwnsTabs ? ObservedHavenCut is not null : _moveSource is not null;

    private bool HasOwnedCut => _havenOwnsTabs
        ? _browser.HasHavenCutSource(_mutationSession, _originalActor, _lifetime.Token) : _moveSource is not null;

    private FilesNativeBrowserService.HavenCutIntent? HavenCutExpiryObservation =>
        ObservedHavenCut ?? (_havenOwnsTabs ? _browser.ObserveHavenCutSource(_mutationSession, _originalActor, _lifetime.Token) : null);

    private void RefreshHavenCutExpiry()
    {
        _cutExpiry.Stop();
        if (HavenCutExpiryObservation is not { IsExpired: false } cut) return;
        var remaining = cut.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return;
        _cutExpiry.Interval = remaining < CutLifetime ? remaining : CutLifetime;
        _cutExpiry.Start();
    }

    private void ObserveHavenCutChanges()
    {
        // No actor/item data traverses this event. Rebind only on this exact view's
        // UI thread and within its already-retained native lifetime.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_havenCutSubscribed || !OriginalAlive()) return;
            RunOriginalNativeMutation(() =>
            {
                if (_lastOwnedHavenCut is { } previous &&
                    !ReferenceEquals(_browser.ObserveHavenCutSource(_mutationSession, _originalActor, _lifetime.Token), previous))
                {
                    if (!_busy && _pendingMutation is null && !InDrive)
                        _status = _page is { } page &&
                            _browser.HasCommittedHavenCutFromPage(previous, page, _originalActor, _mutationSession, _lifetime.Token)
                            ? "Item moved in Files. Refresh this folder to see its current contents."
                            : previous.IsExpired ? "Cut expired. Select and cut the item again."
                            : "The original cut selection is no longer pending.";
                    _lastOwnedHavenCut = null;
                }
                Changed();
            });
        });
    }

    private void SubscribeHavenCutChanges()
    {
        if (!_havenOwnsTabs || _havenCutSubscribed) return;
        _browser.HavenCutChanged += ObserveHavenCutChanges;
        _havenCutSubscribed = true;
    }

    private void RetireHavenCutView()
    {
        if (!_havenOwnsTabs) return;
        if (_havenCutSubscribed)
        {
            _browser.HavenCutChanged -= ObserveHavenCutChanges;
            _havenCutSubscribed = false;
        }
        _cutExpiry.Stop();
        _lastOwnedHavenCut = null;
        _browser.RetireHavenCutView(_mutationSession, _originalActor, _lifetime.Token);
    }

    private string ClipboardLabel => _havenOwnsTabs
        ? ObservedHavenCut is { } shared && _page is { } sharedPage
            ? _browser.DescribeHavenCut(shared, sharedPage, _originalActor) : ""
        : _moveSource is not { } cut ? "" :
        cut.ExpiresAt <= DateTimeOffset.UtcNow ? "Cut expired. Select and cut the item again." :
        _page is not { } page ? "Cut kept. Refresh Files before pasting." :
        page.StoreID != cut.Page.StoreID ? "This location cannot receive the cut item." :
        page.StoreRevision != cut.Page.StoreRevision ? "Files changed. Select and cut the original item again." :
        _browser.CanPrepareNativeMove(cut.Page, cut.Item, page)
            ? $"Move ‘{cut.Item.Name}’ here?"
            : $"‘{cut.Item.Name}’ cut. Choose another folder.";
    private bool _showTechnicalDetails;
    private static readonly string[] SortChoices =
        ["Name A–Z", "Name Z–A", "Newest first", "Oldest first", "Largest first", "Smallest first"];
    // A tab with no user choice follows the destination's default. Visiting Recent
    // must not change the sort order of the next ordinary folder.
    private int? _sortOverride;
    private int DisplayedSortIndex => _sortOverride ?? (_page?.PageKind == "Recent" ? 2 : 0);
    private bool CanSortDisplayedPage => Available && _page is not null && !IsPendingShareReview;
    private CuiSceneHost? _scene;
    private FilesNativeBrowserPage? _page;
    private Func<CancellationToken, ValueTask<bool>>? _originalPageCurrent;
    private Guid? _boundStoreId;
    private int _historyIndex;
    private bool _busy;
    private bool _disposed;
    private bool _initialized;
    private readonly object _originalTasksSync = new();
    private readonly HashSet<Task> _originalTasks = [];
    private readonly List<Exception> _originalFailures = [];
    private Task? _originalClose;
    private bool _closing;
    private string _status = "Opening Files";
    private string _query = "";
    private IReadOnlyList<CanonicalSearchRow> _canonicalSearchResults = [];
    private string _canonicalSearchSummary = "";
    private bool _canonicalSearchVisible;
    public sealed record CanonicalSearchRow(string Id, string Title, string AnchorLabel, string OpenName, bool Available, Guid? ParentId, Guid ItemId, string AnchorId, string? Snippet);
    public new event PropertyChangedEventHandler? PropertyChanged;

    public FilesNativeBrowserSurface(FilesNativeBrowserService browser, FilesCompatibilityPackageOpenCoordinator? packages,
        AuthenticatedResourceActor originalActor, ICuiSceneReadiness readiness, CancellationToken hostLifetime,
        CuiThemePreferenceContext? interfaceTheme = null, IFilesNativeBoardOpenHost? boards = null,
        Func<string, CancellationToken, Task>? presentCreateFolderReview = null, IFilesNativeStackOpenHost? stacks = null,
        IFilesNativeArtifactOpenHost? artifacts = null,
        Func<string, Control, Avalonia.Media.IImage?>? documentArtwork = null)
        : this(browser, packages, originalActor, readiness, hostLifetime, interfaceTheme,
            boards, presentCreateFolderReview, stacks, artifacts, documentArtwork, null) { }

    public FilesNativeBrowserSurface(FilesNativeBrowserService browser, FilesCompatibilityPackageOpenCoordinator? packages,
        AuthenticatedResourceActor originalActor, ICuiSceneReadiness readiness, CancellationToken hostLifetime,
        CuiThemePreferenceContext? interfaceTheme, IFilesNativeBoardOpenHost? boards,
        Func<string, CancellationToken, Task>? presentCreateFolderReview, IFilesNativeStackOpenHost? stacks,
        IFilesNativeArtifactOpenHost? artifacts, Func<string, Control, Avalonia.Media.IImage?>? documentArtwork,
        IOAuthBrowserLauncher? driveBrowserLauncher)
        : this(browser, packages, originalActor, readiness, hostLifetime, interfaceTheme,
            boards, presentCreateFolderReview, stacks, artifacts, documentArtwork, driveBrowserLauncher,
            havenOwnsTabs: false) { }

    // The outer native Haven tab owns navigation between distinct Files views.
    // Keep both existing standalone constructors and their behaviour unchanged.
    public FilesNativeBrowserSurface(FilesNativeBrowserService browser, FilesCompatibilityPackageOpenCoordinator? packages,
        AuthenticatedResourceActor originalActor, ICuiSceneReadiness readiness, CancellationToken hostLifetime,
        CuiThemePreferenceContext? interfaceTheme, IFilesNativeBoardOpenHost? boards,
        Func<string, CancellationToken, Task>? presentCreateFolderReview, IFilesNativeStackOpenHost? stacks,
        IFilesNativeArtifactOpenHost? artifacts, Func<string, Control, Avalonia.Media.IImage?>? documentArtwork,
        IOAuthBrowserLauncher? driveBrowserLauncher, bool havenOwnsTabs)
        : this(browser, packages, originalActor, readiness, hostLifetime, interfaceTheme, boards,
            presentCreateFolderReview, stacks, artifacts, documentArtwork, driveBrowserLauncher, havenOwnsTabs, null) { }

    public FilesNativeBrowserSurface(FilesNativeBrowserService browser, FilesCompatibilityPackageOpenCoordinator? packages,
        AuthenticatedResourceActor originalActor, ICuiSceneReadiness readiness, CancellationToken hostLifetime,
        CuiThemePreferenceContext? interfaceTheme, IFilesNativeBoardOpenHost? boards,
        Func<string, CancellationToken, Task>? presentCreateFolderReview, IFilesNativeStackOpenHost? stacks,
        IFilesNativeArtifactOpenHost? artifacts, Func<string, Control, Avalonia.Media.IImage?>? documentArtwork,
        IOAuthBrowserLauncher? driveBrowserLauncher, bool havenOwnsTabs, FilesDriveAccess? driveAccess)
    {
        _driveAccess = driveAccess;
        _havenOwnsTabs = havenOwnsTabs;
        _driveBrowserLauncher = driveBrowserLauncher;
        _documentArtwork = documentArtwork;
        _browser = browser; _packages = packages; _originalActor = originalActor; _readiness = readiness;
        _boards = boards;
        _stacks = stacks;
        _artifacts = artifacts;
        _presentCreateFolderReview = presentCreateFolderReview;
        _interfaceTheme = interfaceTheme; // Borrowed from the original host; this surface never disposes it.
        ArgumentNullException.ThrowIfNull(originalActor);
        _originalHostLifetime = hostLifetime;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostLifetime);
        _search.Width = double.NaN;
        InitializeFilesPresentation();
        _items.ContainerPrepared += (_, args) =>
        {
            if (args.Container is ListBoxItem row)
            {
                row.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                PrepareFileItemContainer(row);
            }
        };
        _items.ItemTemplate = new FuncDataTemplate<HostedItemMetadata>((item, _) => BuildDetailsRow(item));
        SizeChanged += (_, _) => Changed();
        _items.SelectionChanged += (_, _) =>
        {
            _selectionEpoch++;
            if (!OriginalAlive()) { Changed(); return; }
            RunOriginalNativeMutation(() => { ClearOriginalTextPreview(); SharingSelectionChanged(); Changed(); });
        };
        _items.DoubleTapped += async (_, _) => await InvokeFromNativeEventAsync("9to1.Files.Open");
        // Drive-style right-click menu. Avalonia raises ContextRequested from the
        // pointer-capture target, which for list selection is the generated
        // ListBoxItem container (never the row content below it), so the menu is
        // attached to each prepared container exactly once. Enabled states are
        // re-read from the canonical command gate on every opening, so local pages
        // and the Drive provider only ever offer operations they genuinely support.
        _items.ContainerPrepared += (_, e) =>
        {
            if (e.Container is Control container && container.ContextMenu is null)
                container.ContextMenu = BuildRowContextMenu(container);
        };
        _items.KeyDown += async (_, args) =>
        { if (args.Key == Key.Enter) { args.Handled = true; await InvokeFromNativeEventAsync("9to1.Files.Open"); } };
        _v10ShareRecipient.TextChanged += (_, _) => { if (OriginalAlive()) Changed(); };
        _search.KeyDown += async (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None || !Available || _pendingMutation is not null) return;
            if (args.Key == Key.Escape)
            {
                args.Handled = true; _search.Text = "";
                if (_query.Length > 0) await InvokeFromNativeEventAsync("9to1.Files.Search");
                if (OriginalAlive()) _items.Focus();
            }
            else if (args.Key == Key.Enter)
            { args.Handled = true; await InvokeFromNativeEventAsync("9to1.Files.Search"); }
        };
        _search.TextChanged += (_, _) => { if (OriginalAlive()) RunOriginalNativeMutation(Changed); };
        _editName.TextChanged += (_, _) =>
        {
            if (OriginalAlive()) RunOriginalNativeMutation(() =>
            {
                if (_nameWarning is not null)
                {
                    _nameWarning = null;
                    _status = _page is { } current ? ItemCount(current.Items.Count) : "";
                }
                Changed();
            });
        };
        _editName.KeyDown += async (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None || !Available || _pendingMutation is not null) return;
            if (args.Key == Key.Enter && _nameEditorVisible)
            {
                args.Handled = true;
                await InvokeFromNativeEventAsync(_localRenameDraft is null && _driveRenameDraft is null ? RequestedCreation : "9to1.Files.Rename");
                return;
            }
            if (args.Key != Key.Escape || !_nameEditorVisible && _localRenameDraft is null) return;
            args.Handled = true;
            RunOriginalNativeMutation(() =>
            {
                _localRenameDraft = null;
                _driveRenameDraft = null;
                _editName.Text = "";
                _nameEditorVisible = false;
                _status = _page is { } page ? ItemCount(page.Items.Count) : "";
                if (_items.SelectedItem is { } selected && _items.ContainerFromItem(selected) is Control row)
                    row.Focus();
                else
                    _items.Focus();
                Changed();
            });
        };
        _cutExpiry.Tick += (_, _) =>
        {
            _cutExpiry.Stop();
            if (!OriginalAlive()) return;
            if (_havenOwnsTabs && HavenCutExpiryObservation is { IsExpired: true } expired)
                _browser.ExpireHavenCut(expired);
            RunOriginalNativeMutation(Changed);
        };
        KeyDown += async (_, args) =>
        {
            if (args.Handled) return;
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && DriveActionAvailable("9to1.Files.Drive.Cancel"))
            { args.Handled = true; await InvokeFromNativeEventAsync("9to1.Files.Drive.Cancel"); return; }
            if (!Available) return;
            if (args.Key == Key.N && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) &&
                IsActionAvailable("9to1.Files.Name.Show") == true)
            { args.Handled = true; await InvokeFromNativeEventAsync("9to1.Files.Name.Show"); return; }
            if (GetOwnedFolderTabShortcut(args) is { } tabCommand)
            { args.Handled = true; await InvokeFolderTabFromNativeEventAsync(tabCommand); return; }
            if (args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None && InDrive &&
                _items.IsKeyboardFocusWithin && IsActionAvailable("9to1.Files.Name.Rename") == true)
            { args.Handled = true; await InvokeFromNativeEventAsync("9to1.Files.Name.Rename"); return; }
            if (args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None &&
                _items.IsKeyboardFocusWithin && CanBeginLocalRename())
            { args.Handled = true; BeginLocalRename(); return; }
            if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control)
            { args.Handled = true; _search.Focus(); return; }
            var command = args.Key switch
            {
                Key.F5 => "9to1.Files.Refresh",
                Key.Delete when _items.IsKeyboardFocusWithin => "9to1.Files.Delete",
                Key.X when (args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) && _items.IsKeyboardFocusWithin => "9to1.Files.ChooseMove",
                Key.D when (args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) && _items.IsKeyboardFocusWithin => "9to1.Files.Duplicate",
                Key.V when (args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) && _items.IsKeyboardFocusWithin => "9to1.Files.Move",
                Key.Left when args.KeyModifiers == KeyModifiers.Alt => "9to1.Files.Back",
                Key.Right when args.KeyModifiers == KeyModifiers.Alt => "9to1.Files.Forward",
                Key.Up when args.KeyModifiers == KeyModifiers.Alt => "9to1.Files.Up",
                _ => null
            };
            if (command is null || IsActionAvailable(command) != true) return;
            args.Handled = true;
            await InvokeFromNativeEventAsync(command);
        };
    }

    public Task InitializeAsync(CancellationToken token = default)
        => TrackOriginalAsync(() => InitializeOriginalAsync(token));

    private async Task InitializeOriginalAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException("The original Files view is already mounted.");
        _initialized = true;
        // Registration occurs inside the already-published original initialization Task.
        // Close awaits that task, so the exact registration settles before it is disposed.
        _originalHostRetirement = _originalHostLifetime.Register(
            static state => _ = ((FilesNativeBrowserSurface)state!).CloseAndDrainAsync(), this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            await RequireReadyAsync(linked.Token);
            var page = await _browser.ListForBrowserAsync(_originalActor, token: linked.Token);
            await _browser.RevalidateAsync(page, _originalActor, linked.Token);
            _scene = CreateOriginalCanonicalSceneHost();
            var available = await _scene.ShowAsync(new("files", "Files", "Files", LoadDocument(), this, this, _readiness)
                { ThemePreference = _interfaceTheme }, linked.Token);
            if (available.State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException(available.Message);
            await _browser.RevalidateAsync(page, _originalActor, linked.Token);
            var current = await _browser.CaptureOriginalPageReadCheckAsync(page, _originalActor,
                OriginalAlive, linked.Token);
            await RequireReadyAsync(linked.Token);
            await RequireOriginalOwnerAsync(current, linked.Token);
            _boundStoreId = page.StoreID; _page = page; _originalPageCurrent = current;
            SubscribeHavenCutChanges();
            ApplyDisplayedNameSort();
            RequireOriginalAlive(linked.Token);
            Content = _scene;
            RequireOriginalAlive(linked.Token);
            _status = ItemCount(page.Items.Count);
            Changed();
            RequireOriginalAlive(linked.Token);
        }
        catch (Exception primary)
        {
            lock (_originalTasksSync) _closing = true;
            List<Exception> failures = [primary];
            try { ClearSources(); } catch (Exception cleanup) { Add(failures, cleanup); }
            ThrowOriginalFailures(failures, "Original Files initialization and refusal cleanup failed.");
            throw;
        }
    }

    public Task RefreshAsync(CancellationToken token = default)
        => TrackOriginalAsync(() => RefreshOriginalAsync(token));

    private async Task RefreshOriginalAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token);
        List<Exception> failures = [];
        try
        {
            _busy = true; Changed();
            await RequireReadyAsync(linked.Token);
            var retained = _page ?? throw new InvalidOperationException("The Files browser is not open.");
            var local = InDrive ? _localPageBeforeDrive ?? throw new UnauthorizedAccessException("The original Files workspace is unavailable.") : retained;
            await _browser.RevalidateAsync(local, _originalActor, linked.Token);
            var current = _originalPageCurrent
                ?? throw new UnauthorizedAccessException("Retain the original Files page owner check.");
            await RequireOriginalOwnerAsync(current, linked.Token);
            if (!ReferenceEquals(_page, retained) || !ReferenceEquals(_originalPageCurrent, current))
                throw new UnauthorizedAccessException("The displayed Files page owner changed.");
        }
        catch (Exception error)
        {
            if (!_closing && !_disposed && !_lifetime.IsCancellationRequested)
            {
                _status = "Refresh failed. Retry to reload this folder.";
            }
            else
            {
                lock (_originalTasksSync) _closing = true;
            }
            Add(failures, error);
        }
        if (failures.Count != 0)
            try { ClearSources(); } catch (Exception error) { Add(failures, error); }
        _busy = false;
        try { Changed(); } catch (Exception error) { Add(failures, error); }
        try { _operations.Release(); } catch (Exception error) { Add(failures, error); }
        ThrowOriginalFailures(failures, "Original Files refresh and cleanup failed.");
    }

    private Guid? SelectedShareableId => _items.SelectedItem is HostedItemMetadata item ? item.Id.Value : null;
    private bool CanonicalSharingVisible => !InDrive && OriginalAlive() && _page is { IsTrash: false } page &&
        _items.SelectedItem is HostedItemMetadata item && page.Items.Any(row => ReferenceEquals(row, item));

    public bool TryGetValue(string path, out object? value)
    {
        if (TryGetSidebarAndDrivesValue(path, out value) || TryGetPresentationValue(path, out value) || TryGetDriveValue(path, out value) || TryGetFolderTabsValue(path, out value) || TryGetSharingValue(path, out value) || TryGetTextPreviewValue(path, out value)) return true;
        value = path switch
        {
            "SidebarHeading" => InDrive ? "Folders" : "Libraries",
            "SidebarFolders" => InDrive && _page is { IsTrash: false } cloud
                ? cloud.Items.Where(item => item.Kind == HostedItemKind.Folder).ToArray() : _page?.Locations ?? [],
            "ShowLibraryFolders" => WideSidebar && (_page?.Locations.Count > 0 ||
                InDrive && _page is { IsTrash: false } remote && remote.Items.Any(row => row.Kind == HostedItemKind.Folder)),
            "Trail" => (_page?.Ancestors ?? []).TakeLast(TrailLength).ToArray(),
            "FolderTitle" => AtRoot ? "This device" : _page?.FolderTitle ?? "Files",
            "SortChoices" => SortChoices,
            "SortIndex" => DisplayedSortIndex,
            "CanSort" => CanSortDisplayedPage,
            "ShowRootLink" => !InDrive && !AtRoot,
            "AccessPanelVisible" => SharingVisible,
            "CanonicalSharingVisible" => CanonicalSharingVisible && (SharingVisible ||
                _page is { } current && _items.SelectedItem is HostedItemMetadata row &&
                !_browser.CanReviewNativeShares(current, row)),
            "CanonicalGrantSummary" => _canonicalGrantSummary,
            "CanonicalGrantLatest" => CanonicalSharingVisible && _canonicalGrantItemId == SelectedShareableId
                ? (!_showTechnicalDetails || _latestCanonicalGrantId is null ? "" : $"Latest grant ID: {_latestCanonicalGrantId}")
                : "",
            "CanGrantV10Share" => Available && _pendingMutation is null && CanonicalSharingVisible && !string.IsNullOrWhiteSpace(_v10ShareRecipient.Text),
            "CanRevokeV10Share" => Available && _pendingMutation is null && CanonicalSharingVisible && _latestCanonicalGrantId is not null && _canonicalGrantItemId == SelectedShareableId,
            "CanonicalSearchVisible" => _canonicalSearchVisible,
            "CanonicalSearchSummary" => _canonicalSearchSummary,
            "CanonicalSearchResults" => _canonicalSearchResults,
            "CanonicalSearchPrimary" => _canonicalSearchResults.Count > 0 ? _canonicalSearchResults[0] : null,
            "HasDocumentResult" => _canonicalSearchResults.Count > 0,
            "CanonicalSearchPrimaryAvailable" => _canonicalSearchResults.FirstOrDefault()?.Available == true,
            "CanonicalSearchPrimaryTitle" => _canonicalSearchResults.Count > 0 ? _canonicalSearchResults[0].Title : "",
            "CanonicalSearchPrimaryAnchor" => _canonicalSearchResults.Count > 0 ? _canonicalSearchResults[0].AnchorLabel : "",
            "CanonicalSearchPrimaryOpenName" => _canonicalSearchResults.Count > 0 ? _canonicalSearchResults[0].OpenName : "",
            "SelectedDetails" => SelectedDetails,
            "Status" => _localRenameDraft is { } draft && !IsCurrentRenameDraft(draft)
                ? ReferenceEquals(_page, draft.Page)
                    ? $"Draft for ‘{draft.Item.Name}’ retained. Reselect it or cancel the rename."
                    : "The displayed folder changed. Cancel the rename before starting another change."
                : _page is { } listing && _status == ItemCount(listing.Items.Count) && HasCurrentSelection
                    ? _status + "  ·  1 selected" : _status,
            "CanNavigate" => IsActionAvailable("9to1.Files.Refresh"),
            "CanUp" => IsActionAvailable("9to1.Files.Up"),
            "CanBack" => IsActionAvailable("9to1.Files.Back"),
            "CanForward" => IsActionAvailable("9to1.Files.Forward"),
            "CanMore" => IsActionAvailable("9to1.Files.More"),
            "CanOpen" => IsActionAvailable("9to1.Files.Open"),
            "CanEditItemName" => Available && _pendingMutation is null,
            "CanCreateFolder" => IsActionAvailable("9to1.Files.CreateFolder"),
            "CanCreateProject" => IsActionAvailable("9to1.Files.CreateProject"),
            "CanCreateTree" => IsActionAvailable("9to1.Files.CreateTree"),
            "CanCreateSmart" => IsActionAvailable("9to1.Files.CreateSmart"),
            "CanCreateTimeline" => IsActionAvailable("9to1.Files.CreateTimeline"),
            "CanCreatePipeline" => IsActionAvailable("9to1.Files.CreatePipeline"),
            "CanCreateCatalogue" => IsActionAvailable("9to1.Files.CreateCatalogue"),
            "CanCreateStash" => IsActionAvailable("9to1.Files.CreateStash"),
            "CanCreateMatrix" => IsActionAvailable("9to1.Files.CreateMatrix"),
            "CanCreateSheet" => IsActionAvailable("9to1.Files.CreateSheet"),

            "CanRename" => IsActionAvailable("9to1.Files.Rename"),
            "CanDelete" => IsActionAvailable("9to1.Files.Delete"),
            "CanRestore" => IsActionAvailable("9to1.Files.Restore"),
            "CanDuplicate" => IsActionAvailable("9to1.Files.Duplicate"),
            "CanPurge" => IsActionAvailable("9to1.Files.Purge"),
            "CanFavourite" => IsActionAvailable("9to1.Files.ToggleFavourite"),
            "CanColorFolder" => IsActionAvailable("9to1.Files.FolderColor.Blue"),
            "FavouriteLabel" => _items.SelectedItem is HostedItemMetadata favouriteRow
                && _page?.FavouriteIds?.Contains(favouriteRow.Id.Value) == true
                ? "Remove from favourites" : "Add to favourites",
            "CanChooseMove" => IsActionAvailable("9to1.Files.ChooseMove"),
            "CanMove" => IsActionAvailable("9to1.Files.Move"),
            "CanCancelMove" => IsActionAvailable("9to1.Files.CancelMove"),
            "CanShowDetails" => IsActionAvailable("9to1.Files.TechnicalDetails"),
            "TechnicalDetailsLabel" => _showTechnicalDetails ? "Hide technical details" : "Technical details",
            "MoveSelection" => ClipboardLabel,
            "CanApply" => IsActionAvailable("9to1.Files.Apply"),
            "CanCancelReview" => IsActionAvailable("9to1.Files.CancelReview"),
            "CanRetryAudit" => IsActionAvailable("9to1.Files.RetryAudit"),
            "PendingChange" => _page is null ? "" : _pendingMutation?.Description ?? "",
            _ => null
        };
        return path is "SidebarHeading" or "SidebarFolders" or "ShowLibraryFolders" or "Trail" or "SelectedDetails" or "FolderTitle" or "ShowRootLink" or "Status" or "CanonicalSearchVisible" or "CanonicalSearchSummary" or "AccessPanelVisible" or "CanonicalSharingVisible" or "CanonicalGrantSummary" or "CanonicalGrantLatest" or "CanGrantV10Share" or "CanRevokeV10Share" or "CanonicalSearchResults" or "CanonicalSearchPrimary" or "HasDocumentResult" or "CanonicalSearchPrimaryAvailable" or "CanonicalSearchPrimaryTitle" or "CanonicalSearchPrimaryAnchor" or "CanonicalSearchPrimaryOpenName" or "CanNavigate" or "CanUp" or "CanBack" or "CanForward" or "CanMore" or "CanOpen"
            or "CanEditItemName" or "CanCreateFolder" or "CanCreateProject" or "CanCreateTree" or "CanCreateSmart" or "CanCreateTimeline" or "CanCreatePipeline" or "CanCreateCatalogue" or "CanCreateStash" or "CanCreateMatrix" or "CanCreateSheet" or "CanRename" or "CanDelete" or "CanRestore" or "CanDuplicate" or "CanPurge" or "CanFavourite" or "CanColorFolder" or "FavouriteLabel" or "CanApply" or "CanCancelReview" or "CanRetryAudit" or "PendingChange"
            or "CanChooseMove" or "CanMove" or "CanCancelMove" or "MoveSelection" or "CanShowDetails" or "TechnicalDetailsLabel"
            or "SortChoices" or "SortIndex" or "CanSort";
    }
    private static string FileDate(DateTimeOffset value) =>
        value == default ? "Not reported" : value.ToLocalTime().ToString("g");

    private string SelectedDetails
    {
        get
        {
            if (_disposed || _lifetime.IsCancellationRequested || _page is null ||
                _items.SelectedItem is not HostedItemMetadata selected ||
                !_page.Items.Any(item => ReferenceEquals(item, selected))) return "Select an item to view its displayed details.";
            var size = selected.SizeBytes is { } bytes ? $"{bytes:N0} bytes\n\n" : "";
            var access = InDrive ? "Google Drive · Sharing not checked" : selected.IsShared ? "Shared" : "Private";
            var details = size + access +
                $"\n\nCreated\n{FileDate(selected.CreatedAt)}\n\n" +
                $"{(_page.IsTrash && !InDrive ? "Deleted" : "Modified")}\n{FileDate(selected.ModifiedAt)}";
            if (InDrive && _showTechnicalDetails)
                return details + $"\nProvider: Google Drive\nType: {selected.ContentType}\nOwner: Not reported";
            if (_page.Organisation is { } organisation
                && _page.ItemSections?.TryGetValue(selected.Id.Value.ToString("D"), out var sectionName) == true)
            {
                var groupLabel = organisation.Type switch
                {
                    FilesOrganisation.PipelineType => "Stage",
                    FilesOrganisation.TreeType => "Group",
                    FilesOrganisation.MatrixType => "Row",
                    _ => "Section"
                };
                details += $"\n{organisation.Type}: {organisation.Name}\n{groupLabel}: {sectionName}";
                if (organisation.Settings.Length > 0)
                    details += $"\n{organisation.Type} settings: {organisation.Settings.Replace(";", ", ")}";
            }
            return !_showTechnicalDetails ? details : details + $"\nIdentity: {selected.Id}\nLocation: {selected.LocationId}\n" +
                $"Parent: {selected.ParentId?.ToString() ?? "Root"}\nOwner principal: {selected.OwnerPrincipalId}\n" +
                $"Revision: {selected.CurrentRevisionId?.ToString() ?? "Not reported"}\nContent hash: {selected.ContentHash ?? "Not reported"}";
        }
    }
    private bool Available => !_closing && !_disposed && !_busy && !_driveBusy && !_lifetime.IsCancellationRequested && _scene is not null;
    private readonly IFilesNativeArtifactOpenHost? _artifacts;
    private FilesArtifactReference? SelectedArtifact(HostedItemMetadata row) =>
        !InDrive && _artifacts is not null && _page is { IsTrash: false } page &&
        row.Kind == HostedItemKind.Artifact && row.CurrentRevisionId is not null &&
        page.Items.Any(item => ReferenceEquals(item, row))
            ? page.Artifacts.FirstOrDefault(item => item.FileId == row.Id && _artifacts.OwnerName(item) is not null)
            : null;

    private bool CanOpenSelection => _page is { IsTrash: false } && _items.SelectedItem is HostedItemMetadata selected &&
        (selected.Kind == HostedItemKind.Folder || SelectedArtifact(selected) is not null ||
         (FilesNativeBrowserService.IsBoardDocumentCandidate(selected)
             ? CanOpenBoardSelection
             : CanOpenTextSelection || selected.Kind == HostedItemKind.File && _packages is not null &&
                 Path.GetExtension(selected.Name).ToLowerInvariant() is ".exe" or ".msi" or ".apk"));
    public bool? IsActionAvailable(string command) => _havenOwnsTabs && IsFolderTabCommand(command) ? false
        : command == "9to1.Files.Name.Create"
        ? _nameEditorVisible && IsActionAvailable(RequestedCreation) == true
        : IsSidebarTreeOrDriveCommand(command) ? SidebarTreeOrDriveActionAvailable(command)
        : IsPresentationCommand(command) ? PresentationActionAvailable(command)
        : IsDriveCommand(command) ? DriveActionAvailable(command)
        : InDrive ? DriveInPageActionAvailable(command)
        : IsFolderTabCommand(command) ? FolderTabActionAvailable(command)
        : IsSharingCommand(command) ? SharingActionAvailable(command) : command switch
    {
        "9to1.Files.OpenSidebarFolder" or "9to1.Files.Home" or "9to1.Files.Trash" or "9to1.Files.Recent" or "9to1.Files.Favourites" or "9to1.Files.Refresh" or "9to1.Files.Search" => Available && _pendingMutation is null,
        "OpenCanonicalSearchResult" => Available && _pendingMutation is null && _canonicalSearchResults.Count > 0,
        "V10ShareGrantViewer" or "V10ShareGrantEditor" => Available && _pendingMutation is null && CanonicalSharingVisible && !string.IsNullOrWhiteSpace(_v10ShareRecipient.Text),
        "V10ShareRevokeLatest" => Available && _pendingMutation is null && CanonicalSharingVisible && _latestCanonicalGrantId is not null && _canonicalGrantItemId == SelectedShareableId,
        "9to1.Files.FolderColor.Blue" or "9to1.Files.FolderColor.Green" or "9to1.Files.FolderColor.Purple" or
        "9to1.Files.FolderColor.Red" or "9to1.Files.FolderColor.Default" => Available && _pendingMutation is null &&
            _page is { IsTrash: false } colorPage && _items.SelectedItem is HostedItemMetadata { Kind: HostedItemKind.Folder } colorRow
            && colorPage.Items.Any(item => ReferenceEquals(item, colorRow)),
        "9to1.Files.ToggleFavourite" => Available && _pendingMutation is null && _page is { IsTrash: false }
            && _items.SelectedItem is HostedItemMetadata favouriteRow && _page.Items.Any(item => ReferenceEquals(item, favouriteRow)),
        "9to1.Files.StashToggleReviewed" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.StashType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata reviewedRow && _page.Items.Any(item => ReferenceEquals(item, reviewedRow)),
        "9to1.Files.Up" => Available && _pendingMutation is null && _page is { ParentID: not null, PageKind: "Folder" },
        "9to1.Files.Back" => Available && _pendingMutation is null && _historyIndex > 0,
        "9to1.Files.Forward" => Available && _pendingMutation is null && _historyIndex + 1 < _history.Count,
        "9to1.Files.More" => Available && _pendingMutation is null && _page?.Next is not null,
        "9to1.Files.OpenStacks" => Available && _pendingMutation is null && CanOpenStackSelection,
        "9to1.Files.Open" => Available && _pendingMutation is null && CanOpenSelection,
        "9to1.Files.Preview" => Available && _pendingMutation is null && CanOpenTextSelection &&
            _items.SelectedItem is HostedItemMetadata previewRow && !FilesNativeBrowserService.IsBoardDocumentCandidate(previewRow),
        "9to1.Files.Preview.Close" => Available && _textPreview is not null,
        "9to1.Files.CreateFolder" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateProject" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateTree" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateSmart" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateTimeline" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreatePipeline" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateCatalogue" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateStash" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateMatrix" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.CreateSheet" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page is { PageKind: "Folder", ParentID: not null } && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.AddOrganisationSection" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && (_page?.Organisation?.Type == FilesOrganisation.PipelineType
                || _page?.Organisation?.Type == FilesOrganisation.MatrixType) && _page.ParentID is not null,
        "9to1.Files.MoveOrganisationItem" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.PipelineType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata moveRow && _page.Items.Any(item => ReferenceEquals(item, moveRow))
            && NextOrganisationSectionName(_page.Organisation, moveRow) is not null,
        // Spec s6.B.a.iv.4: Add rule takes its term from the name box (typed in
        // the specialised view); Pin/Unpin act on the retained selection only.
        "9to1.Files.AddSmartRule" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.SmartType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.RemoveSmartRule" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.SmartType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && FilesNativeBrowserService.SmartRuleTerms(_page.Organisation)
                .Any(term => term.Equals(_editName.Text.Trim(), StringComparison.OrdinalIgnoreCase)),
        "9to1.Files.SetSmartMode" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.SmartType && _page.ParentID is not null,
        "9to1.Files.SetSheetOpeningPolicy" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.SheetType && _page.ParentID is not null,
        "9to1.Files.RemoveSheetAppearance" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.SheetType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata sheetAppearanceRow && _page.Items.Any(item => ReferenceEquals(item, sheetAppearanceRow))
            && !FilesNativeBrowserService.SheetRemovedAppearanceIds(_page.Organisation).Contains(sheetAppearanceRow.Id.Value.ToString("D")),
        "9to1.Files.AddMatrixColumn" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.MatrixType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text),
        "9to1.Files.RemoveMatrixColumn" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.MatrixType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && FilesNativeBrowserService.MatrixColumns(_page.Organisation).Length > 1
            && FilesNativeBrowserService.MatrixColumns(_page.Organisation)
                .Any(column => column.Equals(_editName.Text.Trim(), StringComparison.OrdinalIgnoreCase)),
        "9to1.Files.AssignMatrixColumn" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.MatrixType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && _items.SelectedItem is HostedItemMetadata assignColumnRow && _page.Items.Any(item => ReferenceEquals(item, assignColumnRow)),
        "9to1.Files.SortOrganisationSectionByName" or "9to1.Files.SortOrganisationSectionByModified"
            => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.ProjectType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata sortRow && _page.Items.Any(item => ReferenceEquals(item, sortRow)),
        "9to1.Files.RemoveOrganisationSection" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && (_page?.Organisation?.Type == FilesOrganisation.ProjectType
                || _page?.Organisation?.Type == FilesOrganisation.MatrixType)
            && _page.ParentID is not null && _page.Organisation!.Sections.Count > 1
            && _items.SelectedItem is HostedItemMetadata removeRow && _page.Items.Any(item => ReferenceEquals(item, removeRow)),
        "9to1.Files.RenameOrganisationSection" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null
            && (_page?.Organisation?.Type == FilesOrganisation.ProjectType
                || _page?.Organisation?.Type == FilesOrganisation.MatrixType)
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && _items.SelectedItem is HostedItemMetadata renameRow && _page.Items.Any(item => ReferenceEquals(item, renameRow)),
        "9to1.Files.ReorderStashItemUp" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.StashType && _page.ParentID is not null
            && CanReorderStash(up: true),
        "9to1.Files.ReorderStashItemDown" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.StashType && _page.ParentID is not null
            && CanReorderStash(up: false),
        "9to1.Files.SetCatalogueLocalValue" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.CatalogueType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && _items.SelectedItem is HostedItemMetadata localValueRow && _page.Items.Any(item => ReferenceEquals(item, localValueRow))
            && FilesNativeBrowserService.TryParseCatalogueLocalValueName(_editName.Text, out var localField, out _, out _)
            && FilesNativeBrowserService.CataloguePlainFieldDisplays(_page.Organisation)
                .Any(display => display.Equals(localField, StringComparison.OrdinalIgnoreCase)),
        "9to1.Files.AddCatalogueField" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.CatalogueType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text),
        // Spec s6.B.a.iv.5: date-source switching cycles Created/Modified/
        // Assigned/Deadline; assigning takes its yyyy-MM-dd date from the name
        // box for the selected item (keyboard equivalent of drag-under-Assigned).
        "9to1.Files.SetTimelineDateSource" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.TimelineType && _page.ParentID is not null,
        "9to1.Files.SetTimelineDeadlineDate" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.TimelineType
            && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata deadlineRow && _page.Items.Any(item => ReferenceEquals(item, deadlineRow))
            && DateOnly.TryParseExact(_editName.Text?.Trim() ?? "", "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _),
        "9to1.Files.SetTimelineAssignedDate" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.TimelineType
            && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata assignRow && _page.Items.Any(item => ReferenceEquals(item, assignRow))
            && DateOnly.TryParseExact(_editName.Text?.Trim() ?? "", "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _),
        "9to1.Files.ConnectTreeItem" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _localRenameDraft is null && _page?.Organisation?.Type == FilesOrganisation.TreeType
            && _page.ParentID is not null && !string.IsNullOrWhiteSpace(_editName.Text)
            && _items.SelectedItem is HostedItemMetadata connectRow && _page.Items.Any(item => ReferenceEquals(item, connectRow))
            && _page.Items.Any(item => !ReferenceEquals(item, connectRow)
                && item.Name.Equals(_editName.Text.Trim(), StringComparison.OrdinalIgnoreCase)),
        "9to1.Files.DisconnectTreeItem" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.TreeType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata disconnectRow && _page.Items.Any(item => ReferenceEquals(item, disconnectRow))
            && FilesNativeBrowserService.TreeConnections(_page.Organisation).ContainsKey(disconnectRow.Id.Value.ToString("D")),
        "9to1.Files.PinSmartItem" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.SmartType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata pinRow && _page.Items.Any(item => ReferenceEquals(item, pinRow))
            && !FilesNativeBrowserService.SmartPinIds(_page.Organisation).Contains(pinRow.Id.Value.ToString("D")),
        "9to1.Files.UnpinSmartItem" => Available && _pendingMutation is null && _browser.HasNativeMutationOwner
            && _page?.Organisation?.Type == FilesOrganisation.SmartType && _page.ParentID is not null
            && _items.SelectedItem is HostedItemMetadata unpinRow && _page.Items.Any(item => ReferenceEquals(item, unpinRow))
            && FilesNativeBrowserService.SmartPinIds(_page.Organisation).Contains(unpinRow.Id.Value.ToString("D")),

        "9to1.Files.Rename" => Available && _pendingMutation is null && !string.IsNullOrWhiteSpace(_editName.Text)
            && _page is { } page && _items.SelectedItem is HostedItemMetadata row && _browser.CanRenameNativeSelection(page, row)
            && (_localRenameDraft is not { } rename || IsCurrentRenameDraft(rename)
                && !string.Equals(_editName.Text!.Trim(), row.Name, StringComparison.Ordinal)),
        "9to1.Files.Delete" => Available && _pendingMutation is null && _page is { } deletePage
            && _items.SelectedItem is HostedItemMetadata deleteRow && _browser.CanDeleteNativeSelection(deletePage, deleteRow),
        "9to1.Files.Restore" => Available && _pendingMutation is null && _page is { } restorePage
            && _items.SelectedItem is HostedItemMetadata restoreRow && _browser.CanRestoreNativeSelection(restorePage, restoreRow),
        "9to1.Files.Duplicate" => Available && _pendingMutation is null && _page is { } copyPage
            && _items.SelectedItem is HostedItemMetadata copyRow && _browser.CanCopyNativeSelection(copyPage, copyRow),
        "9to1.Files.Purge" => Available && _pendingMutation is null && _page is { } purgePage
            && _items.SelectedItem is HostedItemMetadata purgeRow && _browser.CanPurgeNativeSelection(purgePage, purgeRow),
        "9to1.Files.ChooseMove" => Available && _pendingMutation is null && _page is { } movePage
            && _items.SelectedItem is HostedItemMetadata moveRow && (_havenOwnsTabs
                ? _browser.CanCaptureHavenCut(movePage, moveRow, _originalActor)
                : _browser.CanMoveNativeSelection(movePage, moveRow)),
        "9to1.Files.Move" => Available && _pendingMutation is null && _page is { } destination && (_havenOwnsTabs
            ? ObservedHavenCut is { } cut && _browser.CanPasteHavenCut(cut, destination, _originalActor)
            : _moveSource is { } source && source.ExpiresAt > DateTimeOffset.UtcNow &&
                _browser.CanPrepareNativeMove(source.Page, source.Item, destination)),
        "9to1.Files.CancelMove" => Available && _pendingMutation is null && (_havenOwnsTabs
            ? _page is { } clearPage && ObservedHavenCut is { } clearCut &&
                _browser.CanClearHavenCut(clearCut, clearPage, _originalActor)
            : _moveSource is not null),
        "9to1.Files.TechnicalDetails" => Available && _page is { } detailsPage
            && _items.SelectedItem is HostedItemMetadata detailsRow && detailsPage.Items.Any(item => ReferenceEquals(item, detailsRow)),
        "9to1.Files.Properties" => Available && _page is { } propertiesPage
            && _items.SelectedItem is HostedItemMetadata propertiesRow && propertiesPage.Items.Any(item => ReferenceEquals(item, propertiesRow)),
        "9to1.Files.Apply" => Available && _pendingMutation is { HasObservedOutcome: false } pending
            && (pending.Approval.IsAllowed || pending.Approval.State == HomePermissionRequestState.PendingApproval),
        "9to1.Files.CancelReview" => Available && _pendingMutation is { HasObservedOutcome: false },
        "9to1.Files.RetryAudit" => Available && _pendingMutation is { HasObservedOutcome: true },
        _ => false
    };
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (command == "9to1.Files.Drive.Cancel")
        {
            Dispatcher.UIThread.VerifyAccess();
            if (parameter is null && DriveActionAvailable(command)) _driveCancellation!.Cancel();
            return ValueTask.CompletedTask;
        }
        // A former nested-tab action cannot start an operation in a Haven-owned view,
        // including while an existing provider or modal state is displayed.
        if (_havenOwnsTabs && IsFolderTabCommand(command))
        { Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        if (command == "9to1.Files.Name.Create")
        {
            Dispatcher.UIThread.VerifyAccess();
            if (parameter is not null || IsActionAvailable(command) != true) return ValueTask.CompletedTask;
            command = RequestedCreation;
        }
        if (command == "9to1.Files.OrganisationSelectItem")
        {
            Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested();
            if (!Available || _pendingMutation is not null || _page?.Organisation is null ||
                parameter is not string itemId || !Guid.TryParseExact(itemId, "D", out var itemGuid) ||
                _page.Items.FirstOrDefault(item => item.Id.Value == itemGuid) is not { } selectedItem)
                throw new UnauthorizedAccessException("Choose an item issued by the current Files organisation page.");
            return new(TrackOriginalAsync(() =>
            {
                _organisationTab = "Specialised"; _organisationTabPage = _page;
                _items.SelectedItem = selectedItem;
                Changed();
                return Task.CompletedTask;
            }));
        }
        if (command is "V10ShareGrantViewer" or "V10ShareGrantEditor" or "V10ShareRevokeLatest")
            return new(TrackOriginalAsync(() => InvokeCanonicalShareAsync(command, cancellationToken)));
        if (command == "OpenCanonicalSearchResult")
        {
            if (parameter is not CanonicalSearchRow result)
                throw new ArgumentException("Choose a canonical V10 search result from the current results.");
            return new(TrackOriginalAsync(() => OpenCanonicalSearchResultAsync(result, cancellationToken)));
        }
        if (IsSidebarTreeOrDriveCommand(command))
            return new(TrackOriginalAsync(() => InvokeSidebarTreeOrDriveAsync(command, parameter, cancellationToken)));
        if (IsPresentationCommand(command))
        {
            if (parameter is not null) throw new ArgumentException("Files presentation commands retain the current selection.");
            return new(TrackOriginalAsync(() => InvokePresentationAsync(command, cancellationToken)));
        }
        if (InDrive || IsDriveCommand(command))
        {
            Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested();
            if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
            var original = CaptureDriveInvocation(command, parameter);
            return new(TrackOriginalAsync(() => InvokeDriveAsync(original, cancellationToken)));
        }
        if (command == "9to1.Files.OpenSidebarFolder")
        {
            Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested();
            if (!Available || _pendingMutation is not null || _page is not { } current ||
                parameter is not HostedItemMetadata { Kind: HostedItemKind.Folder } folder ||
                !current.Locations.Concat(current.Ancestors).Any(item => ReferenceEquals(item, folder)))
                throw new UnauthorizedAccessException("Choose a folder from this page’s navigation.");
            return new(TrackOriginalAsync(settlement => InvokeOriginalAsync(command, cancellationToken, settlement, folder)));
        }
        if (IsFolderTabCommand(command))
            return new(TrackOriginalAsync(() => InvokeFolderTabOriginalAsync(command, parameter, cancellationToken)));
        if (IsSharingCommand(command) || command == "9to1.Files.Apply" && IsPendingShareReview)
        {
            ClearOriginalTextPreview();
            if (command is not ("9to1.Files.Share.Revoke" or "9to1.Files.Share.ChangeRole" or "9to1.Files.Share.EditScope") && parameter is not null)
                throw new ArgumentException("Access commands retain the original canonical selection.");
            return new(TrackOriginalAsync(() => InvokeSharingOriginalAsync(command, parameter, cancellationToken)));
        }
        if (parameter is not null) throw new ArgumentException("Files commands use the owning canonical selection, not caller paths or identity.");
        return new(InvokeAsync(command, cancellationToken));
    }

    private Task InvokeAsync(string command, CancellationToken token)
        => TrackOriginalAsync(settlement => InvokeOriginalAsync(command, token, settlement));

    private async Task InvokeCanonicalShareAsync(string command, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsActionAvailable(command) != true || _items.SelectedItem is not HostedItemMetadata item ||
            _page is not { } sharePage || !sharePage.Items.Any(row => ReferenceEquals(row, item)))
            throw new UnauthorizedAccessException("Select an owned Files item before changing V10 access grants.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token);
        try
        {
            RequireOriginalAlive(linked.Token);
            if (command == "V10ShareRevokeLatest")
            {
                var revoked = await _browser.RevokeCanonicalGrantAsync(item.Id.Value, _latestCanonicalGrantId!, linked.Token);
                if (!revoked) { _status = "Access changed. Refresh Files before trying again."; Changed(); return; }
                _latestCanonicalGrantId = null;
                _status = $"Revoked the last access grant for ‘{item.Name}’. Previously copied content cannot be recalled.";
            }
            else
            {
                var role = command == "V10ShareGrantEditor" ? "Editor" : "Viewer";
                var recipient = _v10ShareRecipient.Text!.Trim();
                await _browser.EnsureCanonicalSharingItemAsync(item.Id.Value, item.Name,
                    item.ParentId?.Value, _page.StoreID,
                    item.Kind == HostedItemKind.Folder ? "folder" : "document", linked.Token);
                var grant = await _browser.GrantCanonicalAsync(item.Id.Value, recipient, role, linked.Token);
                _latestCanonicalGrantId = grant.GrantId;
                _canonicalGrantItemId = item.Id.Value;
                _status = $"Granted {role} access to {recipient} on ‘{item.Name}’.";
            }
            var grants = await _browser.ListCanonicalGrantsAsync(item.Id.Value, linked.Token);
            var directGrants = grants
                .Where(grant => !string.Equals(grant.PrincipalId, _originalActor.ActorId, StringComparison.Ordinal))
                .ToArray();
            _canonicalGrantItemId = item.Id.Value;
            _latestCanonicalGrantId = directGrants.LastOrDefault()?.GrantId;
            _canonicalGrantSummary = directGrants.Length == 0
                ? "No one has direct access yet."
                : $"Direct access ({directGrants.Length}): " + string.Join("; ", directGrants.Select(grant => $"{grant.PrincipalId} · {grant.Role}"));
            Changed();
        }
        finally { _operations.Release(); }
    }

    private async Task ApplyCanonicalSearchAsync(string query, bool isTrash, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query) || isTrash)
        {
            _canonicalSearchResults = [];
            _canonicalSearchSummary = "";
            _canonicalSearchVisible = false;
            return;
        }

        try
        {
            var results = await _browser.SearchCanonicalAsync(query, token);
            var rows = results.Select(item => new CanonicalSearchRow(item.ResultId, item.Title, item.AnchorLabel,
                $"Open {item.Title} at {item.AnchorLabel}", item.Available, item.ParentId, item.ItemId, item.AnchorId ?? "", item.Snippet)).ToArray();
            _canonicalSearchResults = rows;
            // Name matches are already in the file list. Only announce content
            // matches here, so an empty content index never contradicts that list.
            _canonicalSearchVisible = rows.Length > 0;
            _canonicalSearchSummary = rows.Length > 1 ? $"Top match in documents · {rows.Length:N0} results"
                : "In documents";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            _canonicalSearchResults = [];
            _canonicalSearchVisible = true;
            _canonicalSearchSummary = "Content search is unavailable. File name results are still shown.";
        }
    }

    private async Task OpenCanonicalSearchResultAsync(CanonicalSearchRow result, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!result.Available || !_canonicalSearchResults.Any(row => ReferenceEquals(row, result)) ||
            IsActionAvailable("OpenCanonicalSearchResult") != true || _page is not { } page)
            throw new UnauthorizedAccessException("Canonical search is unavailable while a change is pending or no page is displayed.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token);
        try
        {
            RequireOriginalAlive(linked.Token);
            if (!ReferenceEquals(page, _page) || _originalPageCurrent is null || !_canonicalSearchResults.Any(row => ReferenceEquals(row, result)))
                throw new UnauthorizedAccessException("The retained Files page is unavailable.");
            var anchor = await _browser.ResolveCanonicalAnchorAsync(result.Id, result.AnchorId, linked.Token);
            if (!anchor.Available)
            {
                _status = anchor.Message ?? "This result is no longer available. Search again.";
                Changed();
                return;
            }

            if (_page.ParentID != result.ParentId)
            {
                if (result.ParentId is not { } parentId)
                {
                    _status = "Open This device to locate that result.";
                    Changed();
                    return;
                }

                var destination = (ID: (Guid?)parentId, Title: "Files", IsTrash: false);
                var target = await _browser.ListForBrowserAsync(_originalActor, parentId, "", null, linked.Token,
                    expectedStoreId: _boundStoreId ?? _page.StoreID, isTrash: false);
                await _browser.RevalidateAsync(target, _originalActor, linked.Token);
                var current = await _browser.CaptureOriginalPageReadCheckAsync(target, _originalActor, OriginalAlive, linked.Token);
                await RequireReadyAsync(linked.Token);
                var removeCount = _history.Count - _historyIndex - 1;
                if (removeCount > 0) _history.RemoveRange(_historyIndex + 1, removeCount);
                _history.Add(destination);
                _historyIndex = _history.Count - 1;
                _page = target;
                _originalPageCurrent = current;
                _query = "";
                _search.Text = "";
                _items.SelectedItem = null;
                ApplyDisplayedNameSort();
            }

            var selected = _page.Items.FirstOrDefault(item => item.Id.Value == result.ItemId);
            _items.SelectedItem = selected;
            _selectionEpoch++;
            _status = selected is null
                ? "This result is on a different page of the folder."
                : $"Selected ‘{selected.Name}’.";
            Changed();
        }
        finally
        {
            _operations.Release();
        }
    }

    private async Task InvokeFromNativeEventAsync(string command)
    {
        if (IsActionAvailable(command) != true) return;
        try { await DispatchAsync(command, null, _lifetime.Token); }
        catch (Exception)
        {
            // The exact original operation and any UI cleanup fault remain retained by the owner.
            // Native event observation performs no additional work after the owned Task settles.
        }
    }

    private async Task InvokeOriginalAsync(string command, CancellationToken token, Task originalSettlement,
        HostedItemMetadata? location = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsActionAvailable(command) != true) return;
        var originalPage = _page;
        var originalSelection = _items.SelectedItem as HostedItemMetadata;
        var originalSelectionEpoch = _selectionEpoch;
        var originalHistoryIndex = _historyIndex;
        var originalSearch = _search.Text ?? "";
        var originalName = _editName.Text ?? "";
        var originalRename = _localRenameDraft;
        var originalMove = _moveSource;
        var originalHavenCut = ObservedHavenCut;
        string? completedMessage = null;
        var applyInlineFolder = false;
        var renameCommitted = false;
        var moveCommitted = false;
        var restoreSelectionOnReload = false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token);
        Exception? handled = null;
        List<Exception> originalFailures = [];
        try
        {
            if (IsActionAvailable(command) != true) return;
            if (command == "9to1.Files.Preview.Close")
            { ClearOriginalTextPreview(); Changed(); return; } // Redaction requires no new content grant/read.
            RequireRetainedPage();
            ClearOriginalTextPreview();
            _busy = true; Changed(); RequireOriginalAlive(linked.Token);
            await RequireReadyAsync(linked.Token);
            RequireRetainedPage();
            if (command is not ("9to1.Files.Refresh" or "9to1.Files.RetryAudit" or "9to1.Files.CancelReview") &&
                originalPage is not null && !await _browser.IsListingCurrentAsync(originalPage, _originalActor, linked.Token))
            {
                RequireRetainedPage();
                var check = _originalPageCurrent ?? throw new UnauthorizedAccessException("The Files tab has retired.");
                await RequireOriginalOwnerAsync(check, linked.Token);
                RequireRetainedPage();
                if (_pendingMutation is not null)
                {
                    _status = "Files changed during review. Cancel the pending review and refresh before continuing.";
                    return;
                }
                // Read-only destinations use ListForBrowserAsync below, which admits the
                // destination afresh. A selected file or change is never replayed on
                // another revision. In particular, don't promote a stale row by name.
                var navigating = command is "9to1.Files.Home" or "9to1.Files.Recent" or "9to1.Files.Trash"
                    or "9to1.Files.Favourites" or "9to1.Files.Back" or "9to1.Files.Forward"
                    or "9to1.Files.Search" or "9to1.Files.OpenSidebarFolder";
                if (!navigating)
                {
                    command = "9to1.Files.Refresh";
                    completedMessage = "Files changed. The folder has been refreshed. Choose the item again.";
                }
            }
            RequireRetainedPage();
            if (command == "9to1.Files.OpenStacks")
            {
                var stackHost = _stacks ?? throw new UnauthorizedAccessException("Stacks is unavailable here.");
                bool SelectionCurrent() => originalSelectionEpoch == _selectionEpoch &&
                    ReferenceEquals(_page, originalPage) && ReferenceEquals(_items.SelectedItem, originalSelection) &&
                    OriginalAlive();
                var stacksPage = originalPage!; var folder = originalSelection!;
                if (!SelectionCurrent() || !_browser.HasOriginalStacksSelection(stacksPage, folder, _originalActor, directChildOnly: true))
                    throw new UnauthorizedAccessException("Choose a registered Stacks project folder.");
                var stacksPageOwner = _originalPageCurrent ?? throw new UnauthorizedAccessException("The selected Files folder changed.");
                await RequireOriginalOwnerAsync(stacksPageOwner, linked.Token);
                var queued = await stackHost.OpenOriginalAsync(stacksPage, folder, _originalActor, SelectionCurrent, originalSettlement, linked.Token);
                _status = queued ? "Opening in Stacks…" : "Could not open this project in Stacks. Refresh Files and try again.";
                return;
            }
            if (command == "9to1.Files.Preview")
            { await PreviewOriginalTextAsync(originalPage!, originalSelection!, linked.Token); return; }
            if (command == "9to1.Files.TechnicalDetails")
            { _detailsVisible = true; _showTechnicalDetails = !_showTechnicalDetails; return; }
            if (command == "9to1.Files.Properties")
            { _detailsVisible = true; _showTechnicalDetails = false; return; }
            if (command == "9to1.Files.ChooseMove")
            {
                if (_havenOwnsTabs)
                {
                    var candidate = await _browser.CaptureHavenCutAsync(originalPage!, originalSelection!,
                        _originalActor, _mutationSession, _lifetime.Token, OriginalAlive, linked.Token);
                    RequireRetainedPage();
                    if (candidate is null || !_browser.PublishHavenCut(candidate))
                    { _status = "Files changed or a move is already being reviewed. Choose the current item again."; return; }
                    _lastOwnedHavenCut = candidate;
                }
                else SetCutSource(new(originalPage!, originalSelection!, DateTimeOffset.UtcNow + CutLifetime));
                _status = $"Cut ‘{originalSelection!.Name}’. It remains in the original folder until a move is confirmed.";
                return;
            }
            if (command == "9to1.Files.CancelMove")
            {
                if (_havenOwnsTabs)
                {
                    if (originalHavenCut is null || originalPage is null ||
                        !_browser.ClearHavenCut(originalHavenCut, originalPage, _originalActor))
                    { _status = "The cut item changed or is already being reviewed. Inspect the original move."; return; }
                }
                else SetCutSource(null);
                _status = "Cut cleared. The item remains in its original folder."; return;
            }
            if (command == "9to1.Files.Move")
            {
                if (_havenOwnsTabs)
                {
                    if (originalHavenCut is null || originalPage is null)
                    { _status = "The original cut is unavailable. Choose the source item again."; return; }
                    var preparation = await _browser.PrepareHavenCutMoveAsync(originalHavenCut, originalPage,
                        _originalActor, _mutationSession, _lifetime.Token,
                        () => OriginalAlive() && ReferenceEquals(Volatile.Read(ref _page), originalPage), linked.Token);
                    // Retain the exact issued review before checking UI publication or
                    // cancellation, so the real close can retire it after its work drains.
                    _pendingMutation = preparation.Mutation;
                    RequireRetainedPage();
                    if (_pendingMutation is null)
                    { _status = preparation.Refusal ?? "The original cut or destination changed."; return; }
                }
                else
                {
                    _pendingMutation = await _browser.PrepareNativeMoveAsync(originalMove!.Page, originalMove.Item,
                        originalPage!, _originalActor, OriginalAlive, _mutationSession, linked.Token);
                    RequireRetainedPage();
                }
                _status = _pendingMutation.Approval.IsAllowed ? "Ready to apply this change."
                    : _pendingMutation.Approval.State == HomePermissionRequestState.PendingApproval
                        ? "Review this move in Home, then choose Apply." : _pendingMutation.Approval.Message;
                // Present the Home decision for the prepared move, exactly like the
                // mutation commands below: without this, Paste (move) left a
                // PendingApproval with no visible decision surface and the inline
                // Apply button could never claim it.
                if (_presentCreateFolderReview is null) return;
                var originalMoveMutation = _pendingMutation;
                if (originalMoveMutation.Approval.State == HomePermissionRequestState.PendingApproval)
                {
                    await _presentCreateFolderReview(originalMoveMutation.Approval.RequestId, linked.Token);
                    RequireRetainedPage();
                    if (!ReferenceEquals(_pendingMutation, originalMoveMutation))
                        throw new InvalidOperationException("The original Files move request changed during review.");
                }
                else if (!originalMoveMutation.Approval.IsAllowed)
                {
                    _browser.RetireNativeMutationReview(originalMoveMutation);
                    _pendingMutation = null;
                    return;
                }
                applyInlineFolder = true;
            }
            if (command == "9to1.Files.ToggleFavourite")
            {
                var selection = originalSelection!;
                var favourite = !(_page!.FavouriteIds?.Contains(selection.Id.Value) ?? false);
                await _browser.SetNativeFavouriteAsync(originalPage!, selection, _originalActor, favourite, linked.Token);
                RequireRetainedPage();
                completedMessage = favourite
                    ? $"Added ‘{selection.Name}’ to favourites."
                    : $"Removed ‘{selection.Name}’ from favourites.";
            }
            if (command is "9to1.Files.FolderColor.Blue" or "9to1.Files.FolderColor.Green" or
                "9to1.Files.FolderColor.Purple" or "9to1.Files.FolderColor.Red" or "9to1.Files.FolderColor.Default")
            {
                var selection = originalSelection!;
                var color = command switch
                {
                    "9to1.Files.FolderColor.Blue" => "#3978D4", "9to1.Files.FolderColor.Green" => "#258B57",
                    "9to1.Files.FolderColor.Purple" => "#8652C8", "9to1.Files.FolderColor.Red" => "#C74747", _ => null
                };
                await _browser.SetNativeFolderColorAsync(originalPage!, selection, _originalActor, color,
                    () => Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!OriginalAlive() || !ReferenceEquals(_page, originalPage) ||
                            originalSelectionEpoch != _selectionEpoch || !ReferenceEquals(_items.SelectedItem, selection))
                            throw new InvalidOperationException("The selected folder changed. Choose it again.");
                    }).GetTask(), linked.Token);
                RequireRetainedPage();
                restoreSelectionOnReload = true; // retain the same selected identity after reading the new presentation
                completedMessage = color is null ? "Folder colour reset." : "Folder colour updated.";
            }
            if (command == "9to1.Files.StashToggleReviewed")
            {
                // Personal reviewed state (Spec s6.B.a.iv.9): like favourites,
                // no Home review and no canonical effect; keep the open entry
                // selected across the reload via the reorder restore path.
                var selection = originalSelection!;
                var reviewed = !(_page!.ReviewedItemIds?.Contains(selection.Id.Value) ?? false);
                await _browser.SetNativeStashReviewedAsync(originalPage!, selection, _originalActor, reviewed, linked.Token);
                RequireRetainedPage();
                restoreSelectionOnReload = true;
                completedMessage = reviewed
                    ? $"Marked ‘{selection.Name}’ reviewed."
                    : $"Marked ‘{selection.Name}’ unreviewed.";
            }
            if (command is "9to1.Files.CreateFolder" or "9to1.Files.CreateProject" or "9to1.Files.CreateTree" or "9to1.Files.CreateSmart" or "9to1.Files.CreateTimeline" or "9to1.Files.CreatePipeline" or "9to1.Files.CreateCatalogue" or "9to1.Files.CreateStash" or "9to1.Files.CreateMatrix" or "9to1.Files.CreateSheet" or "9to1.Files.AddOrganisationSection" or "9to1.Files.MoveOrganisationItem" or "9to1.Files.AddSmartRule" or "9to1.Files.RemoveSmartRule" or "9to1.Files.SetSmartMode" or "9to1.Files.SetTimelineDateSource" or "9to1.Files.SetTimelineAssignedDate" or "9to1.Files.SetTimelineDeadlineDate" or "9to1.Files.AddCatalogueField" or "9to1.Files.SetCatalogueLocalValue" or "9to1.Files.SetSheetOpeningPolicy" or "9to1.Files.RemoveSheetAppearance" or "9to1.Files.ConnectTreeItem" or "9to1.Files.DisconnectTreeItem" or "9to1.Files.ReorderStashItemUp" or "9to1.Files.ReorderStashItemDown" or "9to1.Files.RenameOrganisationSection" or "9to1.Files.RemoveOrganisationSection" or "9to1.Files.SortOrganisationSectionByName" or "9to1.Files.SortOrganisationSectionByModified" or "9to1.Files.AddMatrixColumn" or "9to1.Files.AssignMatrixColumn" or "9to1.Files.RemoveMatrixColumn" or "9to1.Files.PinSmartItem" or "9to1.Files.UnpinSmartItem" or "9to1.Files.Rename" or "9to1.Files.Delete" or "9to1.Files.Restore" or "9to1.Files.Duplicate" or "9to1.Files.Purge")
            {
                _pendingMutation = await _browser.PrepareNativeMutationAsync(originalPage!,
                    command is "9to1.Files.CreateFolder" or "9to1.Files.CreateProject" or "9to1.Files.CreateTree" or "9to1.Files.CreateSmart" or "9to1.Files.CreateTimeline" or "9to1.Files.CreatePipeline" or "9to1.Files.CreateCatalogue" or "9to1.Files.CreateStash" or "9to1.Files.CreateMatrix" or "9to1.Files.CreateSheet" or "9to1.Files.AddOrganisationSection" or "9to1.Files.AddSmartRule" or "9to1.Files.RemoveSmartRule" or "9to1.Files.SetSmartMode" or "9to1.Files.SetTimelineDateSource" or "9to1.Files.AddCatalogueField" or "9to1.Files.SetSheetOpeningPolicy" or "9to1.Files.AddMatrixColumn" or "9to1.Files.RemoveMatrixColumn" ? null : originalSelection, _originalActor,
                    command is "9to1.Files.SortOrganisationSectionByName" or "9to1.Files.SortOrganisationSectionByModified" ? "SortOrganisationSectionItems"
                        : command is "9to1.Files.ReorderStashItemUp" or "9to1.Files.ReorderStashItemDown" ? "ReorderStashItem"
                        : command == "9to1.Files.Duplicate" ? "Copy" : command == "9to1.Files.Purge" ? "Purge" : command["9to1.Files.".Length..],
                    command == "9to1.Files.AddOrganisationSection" ? (originalPage!.Organisation!.Type == FilesOrganisation.MatrixType
                        ? NextMatrixRowName(originalPage.Organisation!)
                        : NextOrganisationStageName(originalPage.Organisation!))
                        : command == "9to1.Files.MoveOrganisationItem" ? NextOrganisationSectionName(originalPage!.Organisation!, originalSelection!)!
                        : command == "9to1.Files.SetSmartMode" ? (FilesNativeBrowserService.SmartModeOf(originalPage!.Organisation!) == "Any" ? "All" : "Any")
                        : command is "9to1.Files.SortOrganisationSectionByName" or "9to1.Files.SortOrganisationSectionByModified"
                            ? (command.EndsWith("ByName", StringComparison.Ordinal) ? "Name" : "Modified")
                        : command is "9to1.Files.ReorderStashItemUp" or "9to1.Files.ReorderStashItemDown"
                            ? (command.EndsWith("Up", StringComparison.Ordinal) ? "up" : "down")
                        : command == "9to1.Files.SetTimelineDateSource" ? FilesNativeBrowserService.NextTimelineDateSource(originalPage!.Organisation!)
                        : command == "9to1.Files.SetSheetOpeningPolicy" ? FilesNativeBrowserService.NextSheetOpeningPolicy(originalPage!.Organisation!)
                        : command is "9to1.Files.Delete" or "9to1.Files.Restore" or "9to1.Files.Purge" or "9to1.Files.Duplicate" or "9to1.Files.PinSmartItem" or "9to1.Files.UnpinSmartItem" or "9to1.Files.RemoveSheetAppearance" or "9to1.Files.DisconnectTreeItem" or "9to1.Files.RemoveOrganisationSection" ? originalSelection!.Name : originalName.Trim(),
                    OriginalAlive, _mutationSession, linked.Token);
                RequireRetainedPage();
                _status = _pendingMutation.Approval.IsAllowed ? "Ready to apply this change."
                    : _pendingMutation.Approval.State == HomePermissionRequestState.PendingApproval
                        ? "Review this change in Home, then choose Apply." : _pendingMutation.Approval.Message;
                // Present the Home decision for every prepared mutation (create, rename,
                // delete, restore, duplicate, purge): without this, Rename/Delete/Restore
                // left a PendingApproval with no visible decision surface ("Review this
                // change in Home" had nowhere to go). Null presenter (tests/dev) keeps the
                // inline Apply panel flow unchanged.
                if (_presentCreateFolderReview is null) return;
                var originalMutation = _pendingMutation;
                if (originalMutation.Approval.State == HomePermissionRequestState.PendingApproval)
                {
                    await _presentCreateFolderReview(originalMutation.Approval.RequestId, linked.Token);
                    RequireRetainedPage();
                    if (!ReferenceEquals(_pendingMutation, originalMutation))
                        throw new InvalidOperationException("The original Files folder request changed during review.");
                }
                else if (!originalMutation.Approval.IsAllowed)
                {
                    _browser.RetireNativeMutationReview(originalMutation);
                    _pendingMutation = null;
                    return;
                }
                // The exact prepared request is still checked and claimed by Home.
                // Finishing a popup does not grant execution or bypass its decision.
                applyInlineFolder = true;
            }
            if (command == "9to1.Files.CancelReview")
            {
                _browser.RetireNativeMutationReview(_pendingMutation!);
                _pendingMutation = null; _status = "Change cancelled before execution."; return;
            }
            if (command == "9to1.Files.RetryAudit")
            {
                var audit = await _browser.RetryNativeMutationAuditAsync(_pendingMutation!, linked.Token);
                RequireRetainedPage(); _status = audit.Message;
                if (!audit.Succeeded) return;
                _pendingMutation = null; completedMessage = "Home audit recorded.";
            }
            if (command == "9to1.Files.Apply" || applyInlineFolder)
            {
                if (_havenOwnsTabs && _pendingMutation is { } cutReview && _browser.IsHavenCutMove(cutReview) &&
                    !_browser.IsHavenCutMoveCurrent(cutReview, _mutationSession, _lifetime.Token))
                {
                    // Source or exact destination/generation retired before execution.
                    // Retire only this unclaimed review; a previously claimed result
                    // remains protected by the original owner and cannot be replayed.
                    _browser.RetireNativeMutationReview(cutReview);
                    _pendingMutation = null;
                    _status = "The original cut or destination changed. No move was admitted."; return;
                }
                var outcome = await _browser.ApplyNativeMutationAsync(_pendingMutation!, linked.Token);
                // A successful apply intentionally consumes the rename draft (and may
                // refresh the selection/text), so the pre-review draft identity check
                // must not run after the commit: it previously threw after a committed
                // rename and dumped the user at an unavailable location.
                RequireRetainedPage(afterApply: true); _status = outcome.Message;
                if (_havenOwnsTabs && outcome.RefusedBeforeAdmission)
                {
                    _browser.RetireNativeMutationReview(_pendingMutation!);
                    _pendingMutation = null; return;
                }
                if (outcome.AwaitingHomeReview)
                {
                    if (applyInlineFolder)
                    {
                        _browser.RetireNativeMutationReview(_pendingMutation!);
                        _pendingMutation = null;
                        _status = command == "9to1.Files.CreateFolder"
                            ? "Folder was not created. Home did not grant this request."
                            : "Change was not applied. Home did not grant this request.";
                    }
                    return;
                }
                // A refused provider outcome or a successful unrelated action
                // must not consume the previously captured cut item.
                if (!_havenOwnsTabs && ReferenceEquals(_moveSource, originalMove) && originalMove is { } cut &&
                    outcome.Operation is { IsSuccess: true, Value: { Operation: "Move", State: FilesOperationState.Committed } committed } &&
                    committed.ItemId == cut.Item.Id)
                {
                    // A committed move intentionally consumes the cut source; the
                    // pre-review cut identity check must not run again afterwards.
                    moveCommitted = true;
                    SetCutSource(null);
                }
                if (outcome.AuditRecorded) _pendingMutation = null;
                completedMessage = outcome.Message;
                if (command == "9to1.Files.Rename") renameCommitted = true;
                if (command is "9to1.Files.ReorderStashItemUp" or "9to1.Files.ReorderStashItemDown"
                    && outcome.Operation is { IsSuccess: true, Value: { State: FilesOperationState.Committed } })
                    restoreSelectionOnReload = true;
                if (outcome is { AuditRecorded: true, Operation.Error.Code: FilesErrorCode.NameConflict } &&
                    (command == RequestedCreation || command == "9to1.Files.Rename"))
                {
                    _nameEditorVisible = true;
                    _nameWarning = outcome.Message;
                    FocusNameEditor();
                    return;
                }
                if (outcome.Operation is { IsSuccess: true, Value: { State: FilesOperationState.Committed } })
                    _nameEditorVisible = false;
                _localRenameDraft = null; _editName.Text = "";
            }
            var index = _historyIndex; var destination = _history[index];
            FilesNativeBrowserCursor? cursor = null;
            var appendHistory = false;
            if (command == "9to1.Files.OpenSidebarFolder")
            {
                if (originalPage is null || location is null || location.Kind != HostedItemKind.Folder ||
                    !originalPage.Locations.Concat(originalPage.Ancestors).Any(item => ReferenceEquals(item, location)))
                    throw new UnauthorizedAccessException("The folder is no longer in this window.");
                destination = (location.Id.Value, location.Name, false);
                appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage();
            }
            else if (command == "9to1.Files.Open")
            {
                var selected = originalSelection ?? throw new InvalidOperationException("Select an item.");
                if (selected.Kind == HostedItemKind.Folder)
                { destination = (selected.Id.Value, selected.Name, false); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage(); }
                else
                {
                    if (SelectedArtifact(selected) is { } artifact)
                    {
                        var owner = _originalPageCurrent ?? throw new UnauthorizedAccessException("The Files tab has retired.");
                        await RequireOriginalOwnerAsync(owner, linked.Token);
                        RequireRetainedPage();
                        _status = originalSelectionEpoch == _selectionEpoch && ReferenceEquals(selected, _items.SelectedItem) &&
                            ReferenceEquals(artifact, SelectedArtifact(selected)) &&
                            _artifacts!.Queue(_originalActor, originalPage!.StoreID, artifact, originalSettlement)
                            ? $"Opening in {_artifacts.OwnerName(artifact)}…" : "This file changed. Refresh and choose it again.";
                        return;
                    }
                    if (FilesNativeBrowserService.IsBoardDocumentCandidate(selected))
                    { await OpenBoardOriginalAsync(originalPage!, selected, originalSelectionEpoch, originalSettlement, linked.Token); return; }
                    var packageSelection = _packages is not null && Path.GetExtension(selected.Name).ToLowerInvariant() is ".exe" or ".msi" or ".apk";
                    if (!packageSelection && FilesNativeBrowserService.IsTextPreviewCandidate(selected))
                    { await PreviewOriginalTextAsync(originalPage!, selected, linked.Token); return; }
                    var selection = await _browser.ReadPackageSelectionAsync(originalPage!, selected, _originalActor, 256L * 1024 * 1024, linked.Token);
                    RequireRetainedPage();
                    var packages = _packages ?? throw new NotSupportedException("No owning package inspection handler is registered.");
                    await packages.OpenAsync(selection, linked.Token);
                    RequireRetainedPage();
                    await _browser.RevalidateAsync(originalPage!, _originalActor, linked.Token);
                    var retainedCurrent = _originalPageCurrent
                        ?? throw new UnauthorizedAccessException("Retain the original Files page owner check.");
                    await RequireReadyAsync(linked.Token);
                    await RequireOriginalOwnerAsync(retainedCurrent, linked.Token);
                    RequireRetainedPage();
                    _status = "Opened package inspection"; return;
                }
            }
            else if (command == "9to1.Files.Up")
            {
                var parent = await _browser.GetParentAsync(originalPage!, _originalActor, linked.Token);
                destination = (parent.ID, parent.Title, false);
                RequireRetainedPage(); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage();
            }
            else if (command == "9to1.Files.Home") { destination = (null, "Files", false); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Trash") { destination = (null, "Trash", true); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Recent") { destination = (FilesNativeBrowserService.RecentFolderId, "Recent", false); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Favourites") { destination = (FilesNativeBrowserService.FavouritesFolderId, "Favourites", false); appendHistory = true; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Back") { index--; destination = _history[index]; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Forward") { index++; destination = _history[index]; _query = ""; _search.Text = ""; RequireRetainedPage(); }
            else if (command == "9to1.Files.Search") _query = originalSearch;
            else if (command == "9to1.Files.More") cursor = _page!.Next;
            var canonicalSearchQuery = command == "9to1.Files.Search" ? originalSearch.Trim() : "";
            var page = await _browser.ListForBrowserAsync(_originalActor, destination.ID, _query, cursor, linked.Token,
                expectedStoreId: _boundStoreId, isTrash: destination.IsTrash);
            await _browser.RevalidateAsync(page, _originalActor, linked.Token);
            var current = await _browser.CaptureOriginalPageReadCheckAsync(page, _originalActor,
                OriginalAlive, linked.Token);
            await RequireReadyAsync(linked.Token);
            await RequireOriginalOwnerAsync(current, linked.Token);
            RequireRetainedPage();
            if (appendHistory)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                if (_history.Count >= 128) { _history.RemoveAt(0); _historyIndex--; }
                _history.Add(destination); index = _history.Count - 1;
            }
            _historyIndex = index; _page = page; _originalPageCurrent = current;
            _items.SelectedItem = null;
            RequireOriginalAlive(linked.Token);
            ApplyDisplayedNameSort();
            await ApplyCanonicalSearchAsync(canonicalSearchQuery, destination.IsTrash, linked.Token);
            RequireOriginalAlive(linked.Token);
            // A committed reorder or colour change retains the same item identity
            // after the refreshed page replaces its displayed row objects.
            if (restoreSelectionOnReload && originalSelection is { } stashSelection)
                _items.SelectedItem = page.Items.FirstOrDefault(item => item.Id == stashSelection.Id);
            _status = completedMessage ?? ItemCount(page.Items.Count);
        }
        catch (FilesNameException error) when (_pendingMutation is null && OriginalAlive())
        {
            _status = error.Message;
            if (command == RequestedCreation || command == "9to1.Files.Rename")
            {
                _nameWarning = error.Message;
                _nameEditorVisible = true;
                FocusNameEditor();
            }
        }
        catch (Exception error)
        {
            // A handled selection/store-read outcome remains recoverable. Original owner
            // retirement and publication/cleanup failures refuse and retire the actual scope.
            lock (_originalTasksSync) AddOriginalFailure(error);
            var terminal = error is UnauthorizedAccessException or ObjectDisposedException ||
                !OriginalAlive() || error is OperationCanceledException && _lifetime.IsCancellationRequested;
            if (terminal)
            {
                lock (_originalTasksSync) _closing = true;
                Add(originalFailures, error);
            }
            else handled = error;
            try
            {
                ClearSources(preserveCut: !terminal);
                _status = OriginalAlive() ? error.Message : "Files view closed";
            }
            catch (Exception cleanup)
            {
                if (handled is not null) { Add(originalFailures, handled); handled = null; }
                Add(originalFailures, cleanup);
            }
        }
        finally
        {
            _busy = false;
            try { Changed(); }
            catch (Exception error)
            {
                if (handled is not null) { Add(originalFailures, handled); handled = null; }
                Add(originalFailures, error);
            }
            try { _operations.Release(); }
            catch (Exception error)
            {
                if (handled is not null) { Add(originalFailures, handled); handled = null; }
                Add(originalFailures, error);
            }
            ThrowOriginalFailures(originalFailures, "Original Files action and cleanup failed.");
        }
        void RequireRetainedPage(bool afterApply = false)
        {
            RequireOriginalAlive(linked.Token);
            // After a committed rename the selected item legitimately carries the new
            // name/revision, so neither selection identity nor draft identity may be
            // revalidated against the pre-review snapshot.
            var skipRenameChecks = (afterApply || renameCommitted) && command == "9to1.Files.Rename";
            if (!ReferenceEquals(_page, originalPage) || _historyIndex != originalHistoryIndex ||
                (!skipRenameChecks &&
                (command is "9to1.Files.Open" or "9to1.Files.OpenStacks" or "9to1.Files.Preview" or "9to1.Files.Rename" or "9to1.Files.Delete" or "9to1.Files.Restore" or "9to1.Files.Duplicate" or "9to1.Files.Purge" or "9to1.Files.ChooseMove" or "9to1.Files.TechnicalDetails")
                    && _items.SelectedItem as HostedItemMetadata != originalSelection))
                throw new InvalidOperationException("The original Files selection changed before navigation.");
            if (!skipRenameChecks && command == "9to1.Files.Rename" && (!ReferenceEquals(_localRenameDraft, originalRename) ||
                !string.Equals(_editName.Text, originalName, StringComparison.Ordinal)))
                throw new InvalidOperationException("The original Files rename draft changed before review.");
            // The Haven-owned intent and destination reservation are checked by the
            // same native Files service through prepare, Home claim and commit fence.
            if (!_havenOwnsTabs && !moveCommitted && command == "9to1.Files.Move" && (!ReferenceEquals(_moveSource, originalMove) ||
                originalMove is null || originalMove.ExpiresAt <= DateTimeOffset.UtcNow))
                throw new InvalidOperationException("The original Files cut item changed or expired.");
        }
    }

    // The native route invokes this AFTER its final startup/actor I/O. Only the retained
    // privately issued page's Home/configuration callback is used; no Files metadata reentry.
    public Task RevalidateOriginalOwnerAsync(CancellationToken token = default)
        => TrackOriginalAsync(() => RevalidateOriginalOwnerCoreAsync(token));

    /// <summary>Close withdraws this view without publishing metadata. Revalidate the same retained
    /// page/actor/Home ownership while allowing only additive canonical app-folder backfill.</summary>
    public Task RevalidateOriginalOwnerForCloseAsync(CancellationToken token = default)
        => TrackOriginalAsync(() => RevalidateOriginalOwnerForCloseCoreAsync(token));

    private async Task RevalidateOriginalOwnerForCloseCoreAsync(CancellationToken token)
    {
        var page = _page ?? throw new UnauthorizedAccessException("The original Files page is unavailable.");
        RequireOriginalAlive(token);
        // A Drive page was issued by Google. Revalidate the retained local
        // workspace on close, without needing an online provider to leave it.
        var local = InDrive ? _localPageBeforeDrive ?? throw new UnauthorizedAccessException("The original Files workspace is unavailable.") : page;
        var current = await _browser.CaptureOriginalPageCloseCheckAsync(local, _originalActor, OriginalAlive, token);
        await RequireOriginalOwnerAsync(current, token);
        if (!ReferenceEquals(_page, page))
            throw new UnauthorizedAccessException("The original displayed Files owner changed.");
        RequireOriginalAlive(token);
    }

    private async Task RevalidateOriginalOwnerCoreAsync(CancellationToken token)
    {
        var page = _page ?? throw new UnauthorizedAccessException("The original Files page is unavailable.");
        var current = _originalPageCurrent
            ?? throw new UnauthorizedAccessException("The original Files owner observation is unavailable.");
        await RequireOriginalOwnerAsync(current, token);
        if (!ReferenceEquals(_page, page) || !ReferenceEquals(_originalPageCurrent, current))
            throw new UnauthorizedAccessException("The original displayed Files owner changed.");
        RequireOriginalAlive(token);
    }

    public void CheckOriginalPublicationAlive()
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireOriginalAlive(CancellationToken.None);
    }

    private bool OriginalAlive()
    {
        lock (_originalTasksSync) return !_closing && !_disposed &&
            !_originalHostLifetime.IsCancellationRequested && !_lifetime.IsCancellationRequested;
    }

    private void RequireOriginalAlive(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(!OriginalAlive(), this);
    }

    private async Task RequireOriginalOwnerAsync(Func<CancellationToken, ValueTask<bool>> current,
        CancellationToken token)
    {
        RequireOriginalAlive(token);
        if (!await current(token)) throw new UnauthorizedAccessException("The original Files Home binding retired.");
        RequireOriginalAlive(token);
    }

    private async Task RequireReadyAsync(CancellationToken token)
    { if ((await _readiness.CheckAsync(token)).State != CuiSceneAvailabilityState.Ready) throw new UnauthorizedAccessException("Home cannot authorise this Files view."); }
    private void ClearSources() => ClearSources(preserveCut: false);
    private void ClearSources(bool preserveCut)
    {
        ClearOriginalTextPreview();
        ClearOriginalShareScopeEditor();
        Interlocked.Increment(ref _sharingSelectionVersion);
        _sharingPage = null;
        WithdrawFolderTabsOnRetirement();
        _page = null; _originalPageCurrent = null; _items.SelectedItem = null; _items.ItemsSource = null;
        RetireFileItemPresentation();
        RetireUnrepresentedDetailsRows();
        _query = ""; _search.Text = ""; _localRenameDraft = null; _editName.Text = "";
        if (_havenOwnsTabs)
        {
            // A local presentation/refused read cannot clear another live source's
            // intent. Actual retirement revokes only this view's own source.
            if (!OriginalAlive()) RetireHavenCutView();
        }
        else if (!preserveCut) SetCutSource(null);
        _showTechnicalDetails = false;
        if (_closing || _disposed || _lifetime.IsCancellationRequested)
        { _history.Clear(); _history.Add((null, "Files", false)); _historyIndex = 0; }
        Changed();
    }

    private bool TrySelectSort(object? value)
    {
        if (!CanSortDisplayedPage || value is not int index || index < 0 || index >= SortChoices.Length) return false;
        if (index == DisplayedSortIndex) return true;
        RunOriginalNativeMutation(() =>
        {
            _sortOverride = index;
            ApplyDisplayedNameSort();
            RequireOriginalAlive(CancellationToken.None);
            Changed();
        });
        return true;
    }

    private void ApplyDisplayedNameSort()
    {
        RequireOriginalAlive(CancellationToken.None);
        if (_page is null) return;
        // Reorder retained metadata objects, never replace canonical identities or fetch a new page.
        var selected = _items.SelectedItem as HostedItemMetadata;
        // Recent is a recency projection: until the user explicitly picks a sort, keep
        // genuine newest-first order (the service already applied it) instead of the
        // folder-list name default flattening it away.
        if (_sortOverride is null && _page.PageKind == "Recent")
        {
            _items.ItemsSource = _page.Items.OrderByDescending(item => item.ModifiedAt)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Id.Value).ToArray();
            RetireUnrepresentedDetailsRows();
            RequireOriginalAlive(CancellationToken.None);
            _items.SelectedItem = selected is not null && _page.Items.Any(item => ReferenceEquals(item, selected))
                ? selected : null;
            RequireOriginalAlive(CancellationToken.None);
            return;
        }
        // Folders first for every key; identity is never changed by presentation order.
        var group = _page.Items.OrderByDescending(item => item.Kind == HostedItemKind.Folder);
        var ordered = DisplayedSortIndex switch
        {
            1 => group.ThenByDescending(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => group.ThenByDescending(item => item.ModifiedAt),
            3 => group.ThenBy(item => item.ModifiedAt),
            4 => group.ThenByDescending(item => item.SizeBytes ?? -1),
            5 => group.ThenBy(item => item.SizeBytes ?? long.MaxValue),
            _ => group.ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
        };
        _items.ItemsSource = ordered.ThenBy(item => item.Name, StringComparer.Ordinal)
            .ThenBy(item => item.Id.Value).ToArray();
        RetireUnrepresentedDetailsRows();
        RequireOriginalAlive(CancellationToken.None);
        _items.SelectedItem = selected is not null && _page.Items.Any(item => ReferenceEquals(item, selected))
            ? selected : null;
        RequireOriginalAlive(CancellationToken.None);
    }
    private void Changed()
    {
        UpdateFilesPresentation();
        WithdrawChangedOriginalTextPreview();
        // Refused-state withdrawal remains observable after retirement. A live publication
        // rechecks its original lifetime after each synchronous native notification.
        var publishing = OriginalAlive();
        if (_havenOwnsTabs && publishing) RefreshHavenCutExpiry();
        if (!_havenOwnsTabs && publishing && _page is not null && _boundStoreId is not null)
        {
            if (_activeFolderTab is null) InitializeFolderTabs();
            _folderTabsOwnerCurrent = _originalPageCurrent;
            _activeFolderTab!.LastError = null;
        }
        _items.IsEnabled = !_busy && !_driveBusy && !IsPendingShareReview && OriginalAlive();
        _search.IsEnabled = Available && _pendingMutation is null;
        if (publishing) RequireOriginalAlive(CancellationToken.None);
        PropertyChanged?.Invoke(this, new(null));
        if (publishing) RequireOriginalAlive(CancellationToken.None);
    }
    private void RunOriginalNativeMutation(Action mutation)
    {
        Dispatcher.UIThread.VerifyAccess();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_originalTasksSync)
        {
            if (!OriginalAlive()) return;
            _originalTasks.RemoveWhere(row => row.IsCompletedSuccessfully);
            _originalTasks.Add(completion.Task);
        }
        List<Exception> failures = [];
        try
        {
            mutation();
            RequireOriginalAlive(CancellationToken.None);
        }
        catch (Exception primary)
        {
            Add(failures, primary);
            lock (_originalTasksSync) _closing = true;
            try { ClearSources(); } catch (Exception cleanup) { Add(failures, cleanup); }
            lock (_originalTasksSync)
                foreach (var failure in failures) AddOriginalFailure(failure);
        }
        if (failures.Count == 0) completion.SetResult();
        else completion.SetException(failures.Count == 1 ? failures[0]
            : new AggregateException("Original Files native publication and cleanup failed.", failures));
    }

    // Publish each SAME original operation before it can enter a callback or await I/O.
    // Settled successful tasks are pruned; original failures remain until the owner drains them.
    private Task TrackOriginalAsync(Func<Task> operation)
        => TrackOriginalAsync(_ => operation());

    private Task TrackOriginalAsync(Func<Task, Task> operation)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_originalTasksSync)
        {
            ObjectDisposedException.ThrowIf(_closing || _disposed, this);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? original = null;
            original = RunOriginalAsync(start.Task, () => operation(original!));
            _originalTasks.RemoveWhere(row => row.IsCompletedSuccessfully);
            _originalTasks.Add(original);
            start.SetResult();
            return original;
        }
    }
    private async Task RunOriginalAsync(Task start, Func<Task> operation)
    {
        await start;
        try { await operation(); }
        catch (Exception error)
        {
            lock (_originalTasksSync) { AddOriginalFailure(error); _closing = true; }
            // The refused state is published inside this SAME owned Task, before it can settle.
            try { Changed(); }
            catch (Exception cleanup)
            {
                lock (_originalTasksSync) AddOriginalFailure(cleanup);
                throw new AggregateException("Original Files task and refused-state notification failed.", error, cleanup);
            }
            throw;
        }
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalRegisteredRevealJoin();
        lock (_originalTasksSync)
        {
            if (_originalClose is not null) return _originalClose;
            _closing = true; _disposed = true;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Exception> withdrawal = [];
            _originalClose = CloseOriginalAsync(start.Task, _originalTasks.ToArray(), withdrawal);
            // The SAME close task is already published before native withdrawal notifications.
            // Preserve immediate UI disposal semantics without disposing resources used by I/O.
            if (Dispatcher.UIThread.CheckAccess())
            {
                try { ClearSources(); } catch (Exception error) { Add(withdrawal, error); }
                try { Content = null; } catch (Exception error) { Add(withdrawal, error); }
            }
            start.SetResult();
            return _originalClose;
        }
    }
    private async Task CloseOriginalAsync(Task start, Task[] originalTasks, List<Exception> originalWithdrawal)
    {
        await start;
        List<Exception> failures = [];
        foreach (var error in originalWithdrawal) Add(failures, error);
        try { _lifetime.Cancel(); } catch (Exception error) { Add(failures, error); }
        async Task OnUiAsync(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else await Dispatcher.UIThread.InvokeAsync(action);
        }
        // Retired metadata is withdrawn promptly while the original I/O remains owned and draining.
        try { await OnUiAsync(ClearSources); } catch (Exception error) { Add(failures, error); }
        try { await OnUiAsync(() => { Content = null; foreach (var loader in _detailsRowLoaders.Keys.ToArray()) loader.Dispose(); _detailsRowLoaders.Clear(); _detailsRowItems.Clear(); }); } catch (Exception error) { Add(failures, error); }
        foreach (var original in originalTasks)
            try { await original; } catch (Exception error) { Add(failures, error); }
        if (_havenOwnsTabs && _pendingMutation is { } moveReview && _browser.IsHavenCutMove(moveReview))
            try { _browser.RetireHavenMoveAfterClose(moveReview, _mutationSession, _lifetime.Token); }
            catch (Exception error) { Add(failures, error); }
        lock (_originalTasksSync)
            foreach (var error in _originalFailures) Add(failures, error);
        // The scene/semaphore/lifetime are disposed only after original operations settle.
        try { await OnUiAsync(ReleaseDriveViewAfterDrain); } catch (Exception error) { Add(failures, error); }
        try { await OnUiAsync(() => _scene?.Dispose()); } catch (Exception error) { Add(failures, error); }
        try { _originalHostRetirement.Dispose(); } catch (Exception error) { Add(failures, error); }
        try { _markedFolders.Clear(); _folderIcon?.Dispose(); _folderIcon = null; } catch (Exception error) { Add(failures, error); }
        try { _operations.Dispose(); } catch (Exception error) { Add(failures, error); }
        try { _lifetime.Dispose(); } catch (Exception error) { Add(failures, error); }
        ThrowOriginalFailures(failures, "Original Files work and view close failed.");
    }
    private void AddOriginalFailure(Exception error)
    { if (!_originalFailures.Any(row => ReferenceEquals(row, error))) _originalFailures.Add(error); }
    private static void Add(List<Exception> failures, Exception error)
    { if (!failures.Any(row => ReferenceEquals(row, error))) failures.Add(error); }
    private static void ThrowOriginalFailures(List<Exception> failures, string message)
    {
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException(message, failures);
    }
    // Synchronous UI disposal begins, but never substitutes for, the owning awaited close.
    public void Dispose() => _ = CloseAndDrainAsync();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
    private readonly Dictionary<string, Avalonia.Media.IImage> _markedFolders = new(StringComparer.Ordinal);
    private Avalonia.Media.Imaging.Bitmap? _folderIcon;
    private Avalonia.Media.IImage? ResolveFilesImage(string source, Control target)
    {
        if (source.StartsWith("files:swatch:", StringComparison.Ordinal) &&
            Avalonia.Media.Color.TryParse(source["files:swatch:".Length..], out var swatch))
            return new Avalonia.Media.DrawingImage(new Avalonia.Media.GeometryDrawing
            {
                Geometry = new Avalonia.Media.RectangleGeometry(new Avalonia.Rect(3, 3, 18, 18), 4, 4),
                Brush = new Avalonia.Media.SolidColorBrush(swatch)
            }) { Viewbox = new Avalonia.Rect(0, 0, 24, 24) };
        if (source.StartsWith("files:folder-color:", StringComparison.Ordinal))
        {
            var parts = source["files:folder-color:".Length..].Split(':', 2);
            if (parts.Length != 2 || !Avalonia.Media.Color.TryParse(parts[0], out var color)) return null;
            if (_markedFolders.TryGetValue(source, out var cached)) return cached;
            var drawing = new Avalonia.Media.DrawingGroup();
            drawing.Children.Add(new Avalonia.Media.GeometryDrawing
            {
                Geometry = Avalonia.Media.Geometry.Parse("M 2,5 L 9,5 11,7 22,7 22,19 2,19 Z"),
                Brush = new Avalonia.Media.SolidColorBrush(color)
            });
            if (parts[1].Length != 0)
            {
                var colorMark = NineToOne.Web.BrowserCanonicalIcons.DrawCatalogIcon(parts[1], Avalonia.Media.Brushes.White, stroke: 2);
                drawing.Children.Add(new Avalonia.Media.DrawingGroup
                {
                    Transform = new Avalonia.Media.MatrixTransform(new Avalonia.Matrix(.42, 0, 0, .42, 6.96, 7.56)),
                    Children = { new Avalonia.Media.ImageDrawing { ImageSource = colorMark, Rect = new Avalonia.Rect(0, 0, 24, 24) } }
                });
            }
            return _markedFolders[source] = new Avalonia.Media.DrawingImage(drawing) { Viewbox = new Avalonia.Rect(0, 0, 24, 24) };
        }
        if (source.StartsWith("files:document-", StringComparison.Ordinal))
        {
            var kind = source["files:document-".Length..];
            return _documentArtwork?.Invoke(kind, target) ?? NineToOne.Web.BrowserCanonicalIcons.ResolveCatalogIcon("document", target);
        }
        if (source != "files:folder" && !source.StartsWith("files:folder-", StringComparison.Ordinal))
            return null; // Ordinary icon sources belong to the shared registry.
        if (_folderIcon is null)
        {
            using var stream = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream("HavenOS.Files.NativeUI.Assets.FolderIcon.png")
                ?? throw new InvalidDataException("The maintained Files folder artwork is unavailable.");
            _folderIcon = new Avalonia.Media.Imaging.Bitmap(stream);
        }
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(target, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        if (source == "files:folder") return _folderIcon;
        var symbol = source["files:folder-".Length..];
        if (_markedFolders.TryGetValue(symbol, out var retained)) return retained;
        // The donor folder has a fixed golden face with a raised tab.
        // Keep its overprint independent of the text palette and selection.
        var mark = NineToOne.Web.BrowserCanonicalIcons.DrawCatalogIcon(symbol,
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(107, 71, 12)), stroke: 2);
        var image = new Avalonia.Media.DrawingImage(new Avalonia.Media.DrawingGroup
        {
            Children =
            {
                new Avalonia.Media.ImageDrawing { ImageSource = _folderIcon, Rect = new Avalonia.Rect(0, 0, 24, 24) },
                new Avalonia.Media.DrawingGroup
                {
                    Transform = new Avalonia.Media.MatrixTransform(new Avalonia.Matrix(.42, 0, 0, .42, 6.96, 7.56)),
                    Children = { new Avalonia.Media.ImageDrawing { ImageSource = mark, Rect = new Avalonia.Rect(0, 0, 24, 24) } }
                }
            }
        });
        return _markedFolders[symbol] = image;
    }

    private readonly Dictionary<CuiControlLoader, CuiViewModel> _detailsRowLoaders = [];
    private readonly Dictionary<CuiControlLoader, HostedItemMetadata> _detailsRowItems = [];
    private void RetireUnrepresentedDetailsRows()
    {
        // Only an actual ItemsSource replacement/withdrawal retires metadata rows.
        // Ordinary Browse tab detach leaves ItemsSource and every loader intact.
        var represented = _items.Items.OfType<HostedItemMetadata>().ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var row in _detailsRowItems.ToArray())
        {
            if (represented.Contains(row.Value)) continue;
            row.Key.Dispose(); // Failure stays in the existing original operation/close drain.
            _detailsRowItems.Remove(row.Key); _detailsRowLoaders.Remove(row.Key);
        }
    }
    private static readonly (string Label, string Icon, string Command)[] RowContextMenuCommands =
    [
        ("Open", "open-in", "9to1.Files.Open"), ("Open in Stacks", "layers", "9to1.Files.OpenStacks"),
        ("Preview", "vision", "9to1.Files.Preview"), ("Rename", "rename", "9to1.Files.Rename"),
        ("Cut", "cut", "9to1.Files.ChooseMove"), ("Duplicate", "copy", "9to1.Files.Duplicate"),
        ("Move to Trash", "delete", "9to1.Files.Delete"), ("Restore", "undo", "9to1.Files.Restore"),
        ("Delete permanently", "delete", "9to1.Files.Purge"), ("Favourite", "star", "9to1.Files.ToggleFavourite"),
        ("Manage access", "share", "9to1.Files.Share.Get"), ("Properties", "info", "9to1.Files.Properties"),
        ("Technical details", "settings", "9to1.Files.TechnicalDetails")
    ];

    private ContextMenu BuildRowContextMenu(Control container)
    {
        var context = new ContextMenu();
        var commandItems = new List<(CuiMenuItem Item, string Command)>();
        (FilesNativeBrowserPage Page, HostedItemMetadata Row, long SelectionEpoch)? captured = null;
        foreach (var (label, icon, command) in RowContextMenuCommands)
        {
            var menuItem = new CuiMenuItem { Header = label };
            menuItem.Icon = NineToOne.Web.BrowserCanonicalIcons.DrawCatalogIcon(icon,
                _items.Foreground ?? Avalonia.Media.Brushes.Gray, menuItem);
            commandItems.Add((menuItem, command));
            menuItem.Click += async (_, _) =>
            {
                if (captured is not { } target || !context.IsOpen || !OriginalAlive() ||
                    target.SelectionEpoch != _selectionEpoch || !ReferenceEquals(_page, target.Page) ||
                    !ReferenceEquals(_items.ItemFromContainer(container), target.Row) ||
                    !ReferenceEquals(_items.SelectedItem, target.Row) || !CanInvokeRowMenu(command))
                    return;
                captured = null; // A menu invocation may address its original row only once.
                if (command == "9to1.Files.Rename" && !InDrive) BeginLocalRename();
                else await InvokeFromNativeEventAsync(command == "9to1.Files.Rename" ? "9to1.Files.Name.Rename" : command);
            };
            context.Items.Add(menuItem);
        }
        context.Opening += (_, args) =>
        {
            captured = null;
            if (!Available || _page is not { } page || _items.ItemFromContainer(container) is not HostedItemMetadata row ||
                !page.Items.Any(item => ReferenceEquals(item, row)))
            { args.Cancel = true; return; }
            RunOriginalNativeMutation(() => _items.SelectedItem = row);
            captured = (page, row, _selectionEpoch);
            Avalonia.Automation.AutomationProperties.SetName(context, row.Name);
            foreach (var (menuItem, command) in commandItems)
            {
                var available = CanInvokeRowMenu(command);
                if (command == "9to1.Files.ToggleFavourite")
                    menuItem.Header = page.FavouriteIds?.Contains(row.Id.Value) == true ? "Remove from favourites" : "Add to favourites";
                if (command == "9to1.Files.Preview" && CanOpenTextSelection) available = false;
                if (command == "9to1.Files.Open")
                    menuItem.Header = CanOpenTextSelection && !FilesNativeBrowserService.IsBoardDocumentCandidate(row)
                        ? "Preview text" : "Open";
                menuItem.IsEnabled = available;
                menuItem.IsVisible = available;
            }
        };
        context.Closed += (_, _) =>
        {
            var original = captured;
            captured = null;
            Avalonia.Automation.AutomationProperties.SetName(context, "File actions");
            // A dismissed menu returns to its same current row. Invoked commands clear
            // captured before dispatch, so Rename keeps its actual editor focus and
            // navigation can never be pulled back to the menu's former container.
            if (original is not { } target || !Available || target.SelectionEpoch != _selectionEpoch ||
                !ReferenceEquals(_page, target.Page) || !ReferenceEquals(_items.SelectedItem, target.Row) ||
                !ReferenceEquals(_items.ItemFromContainer(container), target.Row)) return;
            RunOriginalNativeMutation(() => container.Focus());
        };
        return context;
    }

    private bool CanInvokeRowMenu(string command) =>
        IsActionAvailable(command == "9to1.Files.Rename" ? "9to1.Files.Name.Rename" : command) == true;

    private Control BuildDetailsRow(HostedItemMetadata? item)
    {
        if (item is null) return new TextBlock();
        const string resource = "HavenOS.Files.NativeUI.UI.FilesDetailsRow.cui";
        using var stream = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("The Files details row CUI is unavailable.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser(); var document = parser.Parse(reader.ReadToEnd(), resource);
        var registry = new CuiControlRegistry();
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, ResolveFilesImage);
        var loader = new CuiControlLoader(registry);
        loader.SetSurface("Files", "files");
        if (_interfaceTheme is { } theme) loader.SetThemePreferenceContext(theme);
        var values = new CuiViewModel();
        values.Set("Artwork", FileArtwork(item));
        values.Set("Name", item.Name);
        values.Set("Modified", FileDate(item.ModifiedAt));
        values.Set("Size", FileSize(item.SizeBytes));
        values.Set("Availability", AvailabilityLabel(item.Availability));
        ApplyFileRowPresentation(values);
        loader.SetBindingContext(values);
        var loaded = loader.TryLoad(document);
        if (loaded.Root is null || parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error) ||
            loaded.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
        { loader.Dispose(); throw new InvalidDataException("The Files details row could not be rendered."); }
        _detailsRowLoaders.Add(loader, values);
        _detailsRowItems.Add(loader, item);
        var root = loaded.Root;
        // Browse may detach this same Files view when selecting another tab.
        // Keep row bindings alive until the original surface performs its owning close.
        return root;
    }

    private static CuiDocument LoadDocument()
    {
        const string name = "HavenOS.Files.NativeUI.UI.FilesBrowser.cui";
        using var stream = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Owning Files browser CUI source is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser(); var document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException(string.Join(Environment.NewLine, parser.Diagnostics.Diagnostics));
        return document;
    }
}
