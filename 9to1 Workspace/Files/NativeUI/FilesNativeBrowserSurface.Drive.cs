using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using HavenOS.Files.NativeHost;
using DriveAccount = HavenOS.Files.NativeUI.FilesDriveAccess.Grant;

namespace HavenOS.Files.NativeUI;

// Google Drive as an authorised remote provider for the canonical Files surface
// (v3 module "Files and ten organisational folder views": local and authorised
// remote providers, provider-native operations with truthful availability).
// The connection is the owner's own Google account through the app's PKCE
// OAuth browser flow — the same platform pattern as Calendar and Mail. Drive
// rows are canonical HostedItemMetadata over the Drive provider identity;
// browsing, folder creation, rename, recoverable Trash and restore operate the
// real remote content. Nothing here touches the local workspace store.
public sealed partial class FilesNativeBrowserSurface
{
    private static readonly Guid DriveStoreId = new("6f1c4a72-9e3b-4c60-8d5f-2a7c50e1b9d3");
    private const int DrivePageSize = 200;

    // Serialize consent, revocation and requests within this profile. Re-read
    // the exact secure grant at use, including changes outside this process.
    private sealed class DriveConnectionEpoch
    {
        internal readonly SemaphoreSlim Actions = new(1, 1);
        private long _generation;
        internal long Generation => Interlocked.Read(ref _generation);
        internal event Action? Changed;
        internal void Advance()
        {
            Interlocked.Increment(ref _generation);
            Changed?.Invoke();
        }
    }
    private static readonly ConcurrentDictionary<string, DriveConnectionEpoch> DriveConnections = new();
    private sealed record DriveInvocation(string Command, object? Parameter,
        FilesNativeBrowserPage? Page, HostedItemMetadata? Selection, string Name, string Search,
        DriveConnectionEpoch Connection, long Generation, long ObservationVersion,
        long AccountGeneration, bool AccountLoaded, bool ReopenRequired);

    private sealed record DriveFolder(string GoogleId, string Name)
    { public static DriveFolder Root { get; } = new("", "Google Drive"); }

    private sealed record DriveLocation(DriveFolder[] Path, bool Trash = false, string Query = "")
    {
        internal static DriveLocation Root { get; } = new([DriveFolder.Root]);
        internal DriveFolder Folder => Path[^1];
    }
    private enum DriveNavigation { Root, Open, Back, Forward, Refresh, More }
    private sealed record DriveListing(DriveLocation Location, DriveNavigation Navigation);

    private readonly List<DriveLocation> _driveBack = [];
    private readonly List<DriveLocation> _driveForward = [];
    private DriveLocation _driveLocation = DriveLocation.Root;
    private DriveListing? _driveRetry;
    private string? _driveNextPage;
    private bool _driveIncomplete;
    private FilesNativeBrowserPage? _localPageBeforeDrive;
    private CancellationTokenSource? _driveCancellation;
    private readonly FilesDriveAccess? _driveAccess;
    private FilesDriveAccess DriveAccess => _driveAccess ?? throw new DriveFailure(FilesDriveAccess.StoreUnavailable);
    private bool _driveVerified;
    private bool _offerTabSignIn;
    private bool DriveIsTemporary => _driveAccount is { RefreshToken: null };
    private bool _driveReconnect;
    private HostedItemMetadata? _driveRenameDraft;
    private bool _driveMutationSubmitted;
    private string? _driveMutationReceipt;
    private string? _accessToken;
    private DriveAccount? _driveAccount;
    private bool _driveAccountLoaded;
    private bool _driveReopenRequired;
    private bool _driveBusy;
    private long _driveAccountGeneration = -1;
    private long _driveObservationVersion;
    private Dictionary<HostedItemId, string> _driveProviderIds = [];
    private FilesNativeBrowserPage? _issuedDrivePage;
    private long _issuedDrivePageGeneration = -1;
    private readonly IOAuthBrowserLauncher? _driveBrowserLauncher;
    private DateTimeOffset _driveTokenExpiry;

    private bool InDrive => _page?.StoreID == DriveStoreId;
    private static bool IsDriveCommand(string command) =>
        command is "9to1.Files.Drive" or "9to1.Files.Drive.Connect" or "9to1.Files.Drive.Disconnect"
            or "9to1.Files.Drive.ConnectOnce" or "9to1.Files.Drive.Server" or "9to1.Files.Drive.SelfHosted" or "9to1.Files.Drive.Retry" or "9to1.Files.Drive.Cancel";
    private static bool HasLegacyDriveFile => File.Exists(Path.Combine(
        Environment.GetEnvironmentVariable("HAVEN_DATA_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "9to1-development", "profile"),
        "google-drive-account.json"));
    private DriveConnectionEpoch DriveConnection =>
        DriveConnections.GetOrAdd(_originalActor.ProfileId, static _ => new DriveConnectionEpoch());
    private bool DriveGrantViewCurrent => _driveAccountLoaded && !_driveReopenRequired &&
        _driveAccount is not null && _driveAccountGeneration == DriveConnection.Generation;
    private bool DrivePageGrantCurrent => InDrive && DriveGrantViewCurrent && !_driveReconnect &&
        _issuedDrivePage is not null && ReferenceEquals(_issuedDrivePage, _page) &&
        _issuedDrivePageGeneration == _driveAccountGeneration;
    private void WithdrawDrivePageGrant()
    {
        _issuedDrivePage = null;
        _issuedDrivePageGeneration = -1;
        _driveProviderIds.Clear();
    }

    private bool DriveActionAvailable(string command) => command switch
    {
        "9to1.Files.Drive" or "9to1.Files.Drive.Connect" => Available && _pendingMutation is null &&
            _localRenameDraft is null && (InDrive || string.IsNullOrWhiteSpace(_editName.Text)),
        "9to1.Files.Drive.ConnectOnce" => _offerTabSignIn && _driveAccount is null && _driveAccess is not null &&
            _driveBrowserLauncher is not null && DriveActionAvailable("9to1.Files.Drive.Connect"),
        "9to1.Files.Drive.Disconnect" => Available && _pendingMutation is null && DriveGrantViewCurrent,
        "9to1.Files.Drive.Retry" => Available && _driveRetry is not null && DriveGrantViewCurrent && !_driveReconnect &&
            _pendingMutation is null && _localRenameDraft is null && (InDrive || string.IsNullOrWhiteSpace(_editName.Text)),
        "9to1.Files.Drive.Cancel" => _driveCancellation is { IsCancellationRequested: false } && OriginalAlive(),
        // Truthful availability (V3-FILES-FEA-01): the chooser lists every provider kind;
        // the ones not wired in this build answer honestly when selected.
        // These commands only described future providers and never connected anything.
        // Keep them visibly unavailable until a real provider is wired.
        "9to1.Files.Drive.Server" or "9to1.Files.Drive.SelfHosted" => false,
        _ => false,
    };

    // In Drive mode the shared browser commands operate the remote provider; the
    // local mutation review, move chooser, sharing and tab commands never apply.
    private bool? DriveInPageActionAvailable(string command) =>
        command is "9to1.Files.Home" or "9to1.Files.Recent" or "9to1.Files.Favourites" ? Available :
        command == "9to1.Files.Refresh" && _driveRetry is not null ? DriveActionAvailable("9to1.Files.Drive.Retry") :
        !DrivePageGrantCurrent ? false : command switch
    {
        "9to1.Files.Trash" or "9to1.Files.Refresh" or "9to1.Files.Search" => Available,
        "9to1.Files.OpenSidebarFolder" => Available && !_driveLocation.Trash,
        "9to1.Files.Up" => Available && (_driveLocation.Trash || _driveLocation.Path.Length > 1),
        "9to1.Files.Back" => Available && _driveBack.Count > 0,
        "9to1.Files.Forward" => Available && _driveForward.Count > 0,
        "9to1.Files.More" => Available && _driveNextPage is not null,
        "9to1.Files.Open" => Available && !_driveLocation.Trash && _items.SelectedItem is HostedItemMetadata row &&
            !RequiresGoogleDrive(row) && _page!.Items.Any(item => ReferenceEquals(item, row)),
        "9to1.Files.CreateFolder" => Available && _driveRenameDraft is null && _nameEditorVisible &&
            !string.IsNullOrWhiteSpace(_editName.Text) && _page is { IsTrash: false },
        "9to1.Files.Rename" => Available && _driveRenameDraft is { } renamed && _nameEditorVisible &&
            !string.IsNullOrWhiteSpace(_editName.Text) && _page is { IsTrash: false } && _editName.Text.Trim() != renamed.Name &&
            ReferenceEquals(_items.SelectedItem, renamed) && _page.Items.Any(item => ReferenceEquals(item, renamed)),
        "9to1.Files.Delete" => Available && _page is { IsTrash: false } && _items.SelectedItem is HostedItemMetadata trashed
            && _page.Items.Any(item => ReferenceEquals(item, trashed)),
        "9to1.Files.Restore" => Available && _page is { IsTrash: true } && _items.SelectedItem is HostedItemMetadata restored
            && _page.Items.Any(item => ReferenceEquals(item, restored)),
        "9to1.Files.Properties" or "9to1.Files.TechnicalDetails" => Available && _items.SelectedItem is HostedItemMetadata details
            && _page!.Items.Any(item => ReferenceEquals(item, details)),
        _ => false,
    };

    private bool TryGetDriveValue(string path, out object? value)
    {
        switch (path)
        {
            case "SearchScopeHint":
                value = InDrive ? $"Search {_page!.FolderTitle}" : "Search this folder and its subfolders";
                return true;
            case "DriveConnectVisible": value = !DriveGrantViewCurrent; return true;
            case "DriveConnected": value = DriveGrantViewCurrent && _driveVerified && DriveAccess.LocalOnly == false; return true;
            case "DriveHasGrant": value = DriveGrantViewCurrent; return true;
            case "ShowDriveTabSignIn": value = !_customiseDrivesOpen && DriveActionAvailable("9to1.Files.Drive.ConnectOnce"); return true;
            case "DriveIsTemporary": value = DriveIsTemporary; return true;
            case "ShowDriveRetry": value = !_customiseDrivesOpen && DriveActionAvailable("9to1.Files.Drive.Retry"); return true;
            case "ShowDriveCancel": value = DriveActionAvailable("9to1.Files.Drive.Cancel"); return true;
            case "ShowDriveRecovery": value = Available && !_customiseDrivesOpen && (_driveReconnect || InDrive && !DriveGrantViewCurrent); return true;
            case "ShowMoreItems": value = !_customiseDrivesOpen && IsActionAvailable("9to1.Files.More") == true; return true;
            case "CanDrive": value = DriveActionAvailable("9to1.Files.Drive") && DriveGrantViewCurrent; return true;
            case "CanDriveConnect": value = DriveActionAvailable("9to1.Files.Drive.Connect"); return true;
            default: value = null; return false;
        }
    }

    // Capture the actual visible request before acquiring the shared account
    // gate. A waiting stale click may not use a later page, row, input or grant.
    private DriveInvocation CaptureDriveInvocation(string command, object? parameter)
    {
        Dispatcher.UIThread.VerifyAccess();
        var connection = DriveConnection;
        return new(command, parameter, _page, _items.SelectedItem as HostedItemMetadata,
            _editName.Text ?? "", _search.Text ?? "", connection, connection.Generation,
            _driveObservationVersion, _driveAccountGeneration, _driveAccountLoaded, _driveReopenRequired);
    }

    private bool IsDriveInvocationCurrent(DriveInvocation original) =>
        ReferenceEquals(original.Connection, DriveConnection) && original.Generation == original.Connection.Generation &&
        ReferenceEquals(original.Page, _page) && ReferenceEquals(original.Selection, _items.SelectedItem) &&
        original.Name == (_editName.Text ?? "") && original.Search == (_search.Text ?? "") &&
        original.ObservationVersion == _driveObservationVersion && original.AccountGeneration == _driveAccountGeneration &&
        original.AccountLoaded == _driveAccountLoaded && original.ReopenRequired == _driveReopenRequired &&
        _pendingMutation is null && !_busy;

    private bool TryRetainDriveInvocation(DriveInvocation original)
    {
        if (IsDriveInvocationCurrent(original)) return true;
        if (_driveAccountLoaded && _driveAccountGeneration != DriveConnection.Generation)
        {
            WithdrawDriveGrant();
            if (InDrive) RedactDriveListing();
        }
        _status = "The original Files view or Drive connection changed. Choose the current item and try again.";
        Changed();
        return false;
    }

    private void DriveConnectionChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!OriginalAlive() || !_driveAccountLoaded || _driveAccountGeneration == DriveConnection.Generation) return;
        RunOriginalNativeMutation(() =>
        {
            WithdrawDriveGrant();
            if (InDrive) { RedactDriveListing(); _status = DriveReopenStatus; }
            Changed();
        });
    });

    private void WithdrawDriveGrant()
    {
        DriveConnection.Changed -= DriveConnectionChanged;
        WithdrawDrivePageGrant();
        // A draft belonging to an old cloud page may not become the next
        // connection's item name. Never discard an unrelated local draft.
        if (InDrive) ClearDriveNameDraft();
        _driveVerified = false;
        _driveReconnect = false;
        _driveRetry = null;
        _driveAccount = null;
        _accessToken = null;
        _driveTokenExpiry = default;
        _driveAccountLoaded = true;
        _driveReopenRequired = true;
        _driveAccountGeneration = DriveConnection.Generation;
        _driveObservationVersion++;
    }

    private void ObserveDriveGrant(DriveAccount? account)
    {
        DriveConnection.Changed -= DriveConnectionChanged;
        if (account is not null) DriveConnection.Changed += DriveConnectionChanged;
        WithdrawDrivePageGrant();
        if (InDrive) ClearDriveNameDraft();
        _driveVerified = false;
        _driveReconnect = false;
        _driveRetry = null;
        _offerTabSignIn = false;
        _driveAccount = account;
        _accessToken = null;
        _driveTokenExpiry = default;
        _driveAccountLoaded = true;
        _driveReopenRequired = false;
        _driveAccountGeneration = DriveConnection.Generation;
        _driveObservationVersion++;
    }

    // No file or provider operation during retirement. The original drive
    // requests have drained before their borrowed view cache is released.
    private void ReleaseDriveViewAfterDrain()
    {
        if (_driveAccount is not null) DriveConnection.Changed -= DriveConnectionChanged;
        WithdrawDrivePageGrant();
        _driveVerified = false;
        _driveReconnect = false;
        _driveRetry = null;
        _driveAccount = null;
        _driveRenameDraft = null;
        ResetDriveHistory();
        _accessToken = null;
        _driveTokenExpiry = default;
        _offerTabSignIn = false;
        _localPageBeforeDrive = null;
        _driveAccountLoaded = false;
        _driveReopenRequired = true;
        _driveAccountGeneration = -1;
        _driveObservationVersion++;
    }

    private const string DriveReopenStatus = "The Google Drive connection changed. Choose Google Drive again before opening or changing any items.";

    private async Task<DriveAccount?> ReadCurrentDriveAsync(CancellationToken token)
    {
        // An explicit tab-only session requests online access. There is no
        // refresh token, credential-store write or adoption by another tab.
        if (!DriveIsTemporary) return await DriveAccess.ReadAsync(_originalActor, token);
        await DriveAccess.DemandOwnerAsync(_originalActor, token);
        return _driveAccount;
    }

    private async Task<bool> TryAdmitDriveInvocationAsync(string command, CancellationToken token)
    {
        var opensRoot = command is "9to1.Files.Drive" or "9to1.Files.Drive.Connect";
        DriveAccount? current;
        try { current = await ReadCurrentDriveAsync(token); RequireOriginalAlive(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { WithdrawDriveGrant(); throw; }
        if (_driveAccountLoaded && !_driveReopenRequired &&
            (_driveAccountGeneration != DriveConnection.Generation || _driveAccount != current))
        {
            WithdrawDriveGrant();
            if (InDrive) RedactDriveListing();
            _status = DriveReopenStatus; Changed(); return false;
        }
        if (!_driveAccountLoaded || _driveReopenRequired)
        {
            if (!opensRoot) { _status = DriveReopenStatus; Changed(); return false; }
            // A deliberate root entry is the only consumer of a new connection.
            // Never adopt its token to finish an old displayed-row operation.
            ObserveDriveGrant(current);
        }
        return true;
    }

    private async Task<DriveAccount> RequireCurrentDriveGrantAsync(CancellationToken token)
    {
        RequireOriginalAlive(token);
        DriveAccount? actual;
        try { actual = await ReadCurrentDriveAsync(token); RequireOriginalAlive(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { WithdrawDriveGrant(); throw; }
        if (!DriveGrantViewCurrent || _driveAccount is not { } expected || expected != actual)
        {
            WithdrawDriveGrant();
            throw new DriveFailure(DriveReopenStatus);
        }
        return expected;
    }

    private async Task InvokeDriveAsync(DriveInvocation original, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Available || _pendingMutation is not null) return;
        var command = original.Command;
        var parameter = original.Parameter;
        // Withdrawing a Drive page for the actual local Home path is not a
        // Drive command. It uses the existing local owner and never waits for
        // someone else's OAuth/remote operation or inherits a cached grant.
        if (InDrive && command is ("9to1.Files.Home" or "9to1.Files.Recent" or "9to1.Files.Favourites"))
        {
            RequireOriginalAlive(caller);
            if (!ReferenceEquals(original.Page, _page)) return;
            LeaveDrive();
            await InvokeAsync(command, caller); return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
        var token = linked.Token;
        var acquired = false;
        _driveBusy = true;
        _driveCancellation = linked;
        _driveMutationSubmitted = false;
        _driveMutationReceipt = null;
        var returnHome = false;
        try
        {
            Changed();
            // Per-account only. The actual OAuth path is bounded and tied to this
            // view's lifetime, so a later disconnect cannot run ahead of a grant
            // but other account roots and local Files work are never locked here.
            await original.Connection.Actions.WaitAsync(token);
            acquired = true;
            RequireOriginalAlive(token);
            if (!TryRetainDriveInvocation(original)) return;
            await RequireReadyAsync(token);
            RequireOriginalAlive(token);
            if (!TryRetainDriveInvocation(original)) return;
            if (command == "9to1.Files.Drive.Server" || command == "9to1.Files.Drive.SelfHosted")
                return; // Not implemented; no remote operation or account read.
            if (command == "9to1.Files.Drive.ConnectOnce")
            {
                if (_offerTabSignIn && _driveAccount is null)
                    await DriveConnectAsync(token, forThisTab: true);
                return;
            }
            if (!await TryAdmitDriveInvocationAsync(command, token)) return;
            if (!ReferenceEquals(original.Page, _page) || !ReferenceEquals(original.Selection, _items.SelectedItem) ||
                original.Name != (_editName.Text ?? "") || original.Search != (_search.Text ?? ""))
                throw new DriveFailure("The Files view changed. Choose the current item and try again.");
            if (command == "9to1.Files.Drive.Disconnect")
            {
                var account = await RequireCurrentDriveGrantAsync(token);
                if (!DriveIsTemporary)
                {
                    await DriveAccess.DisconnectAsync(_originalActor, account, token);
                    RequireOriginalAlive(token);
                    DriveConnection.Advance();
                }
                WithdrawDriveGrant();
                if (InDrive) { LeaveDrive(); returnHome = true; }
                _status = DriveDisconnected;
                return;
            }
            if (command == "9to1.Files.Drive.Connect" && _driveAccount is null)
            {
                await DriveConnectAsync(token);
                return;
            }
            if (_driveAccount is null) throw new DriveFailure("Connect Google Drive to access cloud files.");
            if (_driveReconnect) throw new DriveFailure(FilesDriveAuthorization.Reconnect, reconnect: true);
            if (command is "9to1.Files.Drive" or "9to1.Files.Drive.Connect")
            {
                await DrivePublishAsync(new(DriveLocation.Root, DriveNavigation.Root), token);
                return;
            }
            if (command is "9to1.Files.Drive.Retry" or "9to1.Files.Refresh" && _driveRetry is { } retry)
            {
                await DrivePublishAsync(retry, token);
                return;
            }
            if (!DrivePageGrantCurrent) throw new DriveFailure(DriveReopenStatus);
            switch (command)
            {
                case "9to1.Files.Trash":
                    await DrivePublishAsync(new(_driveLocation with { Trash = true, Query = "" }, DriveNavigation.Open), token);
                    break;
                case "9to1.Files.Refresh":
                    await DrivePublishAsync(new(_driveLocation, DriveNavigation.Refresh), token);
                    break;
                case "9to1.Files.More":
                    await DrivePublishAsync(new(_driveLocation, DriveNavigation.More), token);
                    break;
                case "9to1.Files.Search":
                    await DrivePublishAsync(new(_driveLocation with { Query = original.Search }, DriveNavigation.Open), token);
                    break;
                case "9to1.Files.Up":
                    var up = _driveLocation.Trash ? new DriveLocation(_driveLocation.Path) : new DriveLocation(_driveLocation.Path[..^1]);
                    await DrivePublishAsync(new(up, DriveNavigation.Open), token);
                    break;
                case "9to1.Files.Back":
                    await DrivePublishAsync(new(_driveBack[^1], DriveNavigation.Back), token);
                    break;
                case "9to1.Files.Forward":
                    await DrivePublishAsync(new(_driveForward[^1], DriveNavigation.Forward), token);
                    break;
                case "9to1.Files.OpenSidebarFolder":
                case "9to1.Files.Open":
                    var opened = command == "9to1.Files.Open" ? original.Selection : parameter as HostedItemMetadata;
                    if (opened is null || !_page!.Items.Any(item => ReferenceEquals(item, opened))) return;
                    if (opened.Kind == HostedItemKind.Folder)
                    {
                        var location = new DriveLocation([.. _driveLocation.Path, new(DriveGoogleId(opened), opened.Name)]);
                        await DrivePublishAsync(new(location, DriveNavigation.Open), token);
                    }
                    else if (command == "9to1.Files.Open") await DriveOpenFileAsync(opened, token);
                    break;
                case "9to1.Files.Properties":
                case "9to1.Files.TechnicalDetails":
                    _detailsVisible = true;
                    _showTechnicalDetails = command == "9to1.Files.TechnicalDetails" && !_showTechnicalDetails;
                    break;
                case "9to1.Files.CreateFolder":
                case "9to1.Files.Rename":
                case "9to1.Files.Delete":
                case "9to1.Files.Restore":
                    await MutateDriveAsync(original, token);
                    break;
            }
        }
        catch (Exception error)
        {
            if (OriginalAlive())
            {
                _driveVerified = false;
                if (error is DriveFailure { StorageUnavailable: true }) _offerTabSignIn = true;
                if (error is DriveFailure { Reconnect: true })
                {
                    _driveReconnect = true;
                    _accessToken = null;
                    _driveRetry = null;
                }
                if (_driveMutationSubmitted && !_driveReconnect && DriveGrantViewCurrent)
                {
                    _driveRetry = new(_driveLocation, DriveNavigation.Refresh);
                    // A timed-out write might already have committed. Only retry
                    // the listing and require a deliberate new edit to write again.
                    ClearDriveNameDraft();
                }
                var confirmed = _driveMutationReceipt;
                if (InDrive && (_driveRetry is not null || _driveReconnect || !DriveGrantViewCurrent))
                    RedactDriveListing();
                var message = error switch
                {
                    DriveFailure failure => failure.Message,
                    OperationCanceledException when token.IsCancellationRequested => "The Google Drive operation was cancelled.",
                    OperationCanceledException => "Google Drive timed out. Try again.",
                    HttpRequestException or System.Net.Sockets.SocketException => "Google Drive is unreachable. Check your connection and try again.",
                    JsonException => "Google Drive returned an incomplete response. Refresh to try again.",
                    _ => "Google Drive is unavailable. Reopen it or continue with local files."
                };
                _status = confirmed is not null ? confirmed + " The folder could not be refreshed. " + message :
                    _driveMutationSubmitted ? "The change is unconfirmed. Check the folder before trying again. " + message : message;
            }
        }
        finally
        {
            if (acquired) original.Connection.Actions.Release();
            _driveCancellation = null;
            _driveBusy = false;
            if (returnHome && OriginalAlive())
            {
                await InvokeAsync("9to1.Files.Home", caller);
                if (OriginalAlive() && _page is not null) _status = DriveDisconnected;
            }
            if (OriginalAlive()) Changed();
        }
    }

    private const string DriveDisconnected = "Google Drive disconnected from Files. Your Google files and Google-side authorisation are unchanged.";

    private void ClearDriveNameDraft()
    {
        _driveRenameDraft = null;
        _editName.Text = "";
        _nameEditorVisible = false;
        _nameWarning = null;
    }

    private void ResetDriveHistory()
    {
        _driveBack.Clear(); _driveForward.Clear();
        _driveRetry = null; _driveLocation = DriveLocation.Root;
        _driveNextPage = null; _driveIncomplete = false;
        _driveMutationReceipt = null;
    }

    private void LeaveDrive()
    {
        WithdrawDrivePageGrant();
        ResetDriveHistory();
        ClearDriveNameDraft();
        _query = ""; _search.Text = "";
        _page = null; _localPageBeforeDrive = null;
        _items.ItemsSource = null; _items.SelectedItem = null;
        RetireUnrepresentedDetailsRows();
    }

    private void RedactDriveListing()
    {
        WithdrawDrivePageGrant();
        _items.SelectedItem = null;
        _items.ItemsSource = null;
        RetireUnrepresentedDetailsRows();
        _page = _page! with { Items = [] };
        _driveNextPage = null;
        if (!DriveGrantViewCurrent || _driveReconnect)
        {
            // A transient listing failure retains the path for retry. An
            // authority change also withdraws old folder names and queries.
            ResetDriveHistory();
            _query = ""; _search.Text = "";
            _page = _page with { ParentID = null, FolderTitle = "Google Drive", IsTrash = false };
        }
    }

    private static void PushLocation(List<DriveLocation> history, DriveLocation location)
    {
        history.Add(location);
        if (history.Count > 64) history.RemoveAt(0);
    }

    private static bool RequiresGoogleDrive(HostedItemMetadata item) =>
        item.Kind == HostedItemKind.File && item.ContentType?.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal) == true;

    // Keep provider identifiers bound to the exact issued page. They are
    // neither a content hash nor an identifier in the local Files store.
    private string DriveGoogleId(HostedItemMetadata item) =>
        DrivePageGrantCurrent && _page!.Items.Any(row => ReferenceEquals(row, item)) && _driveProviderIds.TryGetValue(item.Id, out var id)
            ? id : throw new DriveFailure("Refresh Drive to find this item.");
    private static HostedItemId DriveItemId(string googleId) => new(DriveGuid(googleId));
    private static Guid DriveGuid(string googleId) => new(SHA1.HashData(Encoding.UTF8.GetBytes("9to1-drive:" + googleId)).AsSpan(0..16).ToArray());

    private static string EscapeDriveQuery(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    private async Task DrivePublishAsync(DriveListing listing, CancellationToken token)
    {
        var destination = listing.Location;
        var folder = destination.Folder;
        var query = destination.Query.Trim();
        var trash = destination.Trash;
        var more = listing.Navigation == DriveNavigation.More;
        _driveVerified = false;
        _driveRetry = new(destination, more ? DriveNavigation.Refresh : listing.Navigation);
        _status = _driveMutationReceipt ?? "Loading Google Drive…";
        Changed();
        var parent = folder.GoogleId.Length == 0 ? "root" : folder.GoogleId;
        var filter = trash ? "trashed = true" : $"'{EscapeDriveQuery(parent)}' in parents and trashed = false";
        if (query.Length > 0) filter += $" and name contains '{EscapeDriveQuery(query)}'";
        var url = "/files?q=" + Uri.EscapeDataString(filter) +
            "&fields=" + Uri.EscapeDataString("files(id,name,mimeType,size,createdTime,modifiedTime),nextPageToken,incompleteSearch") +
            "&pageSize=" + DrivePageSize + "&orderBy=name&supportsAllDrives=true";
        if (more) url += "&pageToken=" + Uri.EscapeDataString(_driveNextPage!);
        using var document = await DriveDocumentAsync(HttpMethod.Get, url, null, token);
        var items = more ? _page!.Items.ToList() : new List<HostedItemMetadata>();
        if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new DriveFailure("Google Drive did not return a folder listing. Try again.");
        var ids = more ? new Dictionary<HostedItemId, string>(_driveProviderIds) : [];
        foreach (var row in files.EnumerateArray())
        {
            var googleId = ReadDriveId(row);
            var itemId = DriveItemId(googleId);
            if (!ids.TryAdd(itemId, googleId)) continue;
            if (row.GetProperty("mimeType").GetString() is not { Length: > 0 } mimeType ||
                row.GetProperty("name").GetString() is not { Length: > 0 } name)
                throw new DriveFailure("Google Drive returned incomplete file information. Refresh the folder.");
            var isFolder = mimeType == "application/vnd.google-apps.folder";
            // Drive v3 serialises size as a JSON string; accept either form.
            long? size = null;
            if (row.TryGetProperty("size", out var sizeElement))
            {
                if (sizeElement.ValueKind == JsonValueKind.String && long.TryParse(sizeElement.GetString(), out var sizeText)) size = sizeText;
                else if (sizeElement.ValueKind == JsonValueKind.Number && sizeElement.TryGetInt64(out var sizeNumber)) size = sizeNumber;
            }
            var created = row.TryGetProperty("createdTime", out var createdElement) && DateTimeOffset.TryParse(createdElement.GetString(), out var createdValue) ? createdValue : default;
            var modified = row.TryGetProperty("modifiedTime", out var modifiedElement) && DateTimeOffset.TryParse(modifiedElement.GetString(), out var modifiedValue) ? modifiedValue : default;
            items.Add(new HostedItemMetadata(itemId, new FilesLocationId(DriveStoreId),
                trash || folder.GoogleId.Length == 0 ? null : DriveItemId(folder.GoogleId), name,
                isFolder ? HostedItemKind.Folder : HostedItemKind.File, mimeType,
                "Not reported", trash ? "Google Drive Trash" : "Google Drive", size, created, modified,
                null, SyncAvailability.CloudOnly, false, null));
        }
        var next = document.RootElement.TryGetProperty("nextPageToken", out var pageToken) ? pageToken.GetString() : null;
        if (more && next == _driveNextPage) throw new DriveFailure("Google Drive returned the same page. Refresh to try again.");
        var incomplete = document.RootElement.TryGetProperty("incompleteSearch", out var partial) && partial.GetBoolean();
        await RequireCurrentDriveGrantAsync(token);
        DriveAccess.DemandNetwork();
        if (!InDrive)
        {
            _localPageBeforeDrive = _page;
            ClearOriginalTextPreview();
            _canonicalSearchResults = []; _canonicalSearchSummary = ""; _canonicalSearchVisible = false;
        }
        switch (listing.Navigation)
        {
            case DriveNavigation.Root:
                _driveBack.Clear(); _driveForward.Clear();
                break;
            case DriveNavigation.Open:
                if (destination != _driveLocation) PushLocation(_driveBack, _driveLocation);
                _driveForward.Clear();
                break;
            case DriveNavigation.Back:
                _driveBack.RemoveAt(_driveBack.Count - 1);
                PushLocation(_driveForward, _driveLocation);
                break;
            case DriveNavigation.Forward:
                _driveForward.RemoveAt(_driveForward.Count - 1);
                PushLocation(_driveBack, _driveLocation);
                break;
        }
        if (_driveRenameDraft is not null || _driveLocation != destination)
            ClearDriveNameDraft();
        _driveLocation = destination;
        _query = destination.Query;
        _search.Text = _query;
        _driveNextPage = string.IsNullOrEmpty(next) ? null : next;
        _driveIncomplete = incomplete;
        _page = new FilesNativeBrowserPage(DriveStoreId, "google-drive-v1",
            folder.GoogleId.Length == 0 ? null : DriveItemId(folder.GoogleId).Value, items, null, trash,
            trash ? "Google Drive — Trash" : folder.GoogleId.Length == 0 ? "Google Drive" : "Google Drive — " + folder.Name);
        _items.SelectedItem = null;
        ApplyDisplayedNameSort();
        RequireOriginalAlive(token);
        _driveProviderIds = ids;
        _issuedDrivePage = _page;
        _issuedDrivePageGeneration = _driveAccountGeneration;
        _driveVerified = true;
        _driveRetry = null;
        var scope = trash ? "Google Drive Trash" : folder.Name;
        var summary = incomplete ? "Google Drive returned only some results. Refresh to check again."
            : _driveNextPage is not null ? $"{ItemCount(items.Count)} shown in {scope}. Load more to continue."
            : items.Count == 0 ? query.Length == 0 ? $"{scope} is empty." : $"No items match ‘{query}’ in {scope}."
            : ItemCount(items.Count) + (query.Length == 0 ? "" : $" matching ‘{query}’") + $" in {scope}";
        _status = _driveMutationReceipt ?? summary;
        Changed();
    }

    private static string ReadDriveId(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var id) || id.GetString() is not { Length: > 0 and <= 1024 } text ||
            text.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new DriveFailure("Google Drive did not identify this item. Refresh the folder.");
        return text;
    }

    private async Task DriveOpenFileAsync(HostedItemMetadata item, CancellationToken token)
    {
        _status = $"Downloading ‘{item.Name}’ from Google Drive…"; Changed();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(DriveGoogleId(item)) + "?alt=media&supportsAllDrives=true");
        using var response = await SendDriveAsync(request, token, HttpCompletionOption.ResponseHeadersRead);
        await using var content = await response.Content.ReadAsStreamAsync(token);
        var path = await FilesDriveDownload.SaveAsync(content, item.Name,
            Path.Combine(Path.GetTempPath(), "9to1-drive"), response.Content.Headers.ContentLength, token);
        await RequireCurrentDriveGrantAsync(token);
        DriveAccess.DemandNetwork();
        try
        {
            using var process = Process.Start(FilesDriveDownload.CreateOpenRequest(path));
            _status = $"Downloaded ‘{item.Name}’. Asked the system application to open it.";
        }
        catch (Exception) { _status = $"‘{item.Name}’ was downloaded to {path}. Choose an application to open it."; }
    }

    private async Task DriveConnectAsync(CancellationToken token, bool forThisTab = false)
    {
        if (_driveBrowserLauncher is null)
            throw new DriveFailure("Files cannot open the browser for Google sign-in. Reopen Files with a default browser configured.");
        var generation = DriveConnection.Generation;
        var clientId = DriveAccess.ClientId();
        _status = forThisTab
            ? "Sign in for this tab only. Access ends when you close this tab or the session expires."
            : HasLegacyDriveFile
            ? "Your older sign-in file is unchanged. Authorise Google Drive again to use secure sign-in."
            : "Complete Google Drive sign-in in your browser, or cancel to keep working locally.";
        Changed();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        await DriveAccess.DemandOwnerAsync(_originalActor, timeout.Token);
        RequireOriginalAlive(timeout.Token);
        DriveAccess.DemandNetwork();
        using var form = await FilesDriveAuthorization.RequestCodeAsync(_driveBrowserLauncher, clientId, timeout.Token, forThisTab);
        var issued = await ExchangeDriveTokenAsync(form, connecting: true, timeout.Token, forThisTab);
        RequireOriginalAlive(timeout.Token);
        if (generation != DriveConnection.Generation || clientId != DriveAccess.ClientId())
            throw new DriveFailure(DriveReopenStatus);
        var account = new DriveAccount(clientId, issued.RefreshToken, FilesDriveAccess.Scope, DateTimeOffset.UtcNow);
        if (forThisTab)
        {
            await DriveAccess.DemandOwnerAsync(_originalActor, timeout.Token);
            RequireOriginalAlive(timeout.Token);
            DriveAccess.DemandNetwork();
        }
        else
        {
            await DriveAccess.SaveAsync(_originalActor, account, timeout.Token);
            RequireOriginalAlive(timeout.Token);
            DriveConnection.Advance();
        }
        ObserveDriveGrant(account);
        _accessToken = issued.AccessToken;
        _driveTokenExpiry = issued.ExpiresAt;
        await DrivePublishAsync(new(DriveLocation.Root, DriveNavigation.Root), token);
    }

    private async Task<FilesDriveAuthorization.Token> ExchangeDriveTokenAsync(FormUrlEncodedContent form,
        bool connecting, CancellationToken token, bool forThisTab = false)
    {
        await DriveAccess.DemandOwnerAsync(_originalActor, token);
        RequireOriginalAlive(token);
        DriveAccess.DemandNetwork();
        using var response = await DriveAccess.Transport.PostAsync("https://oauth2.googleapis.com/token", form, token);
        return await FilesDriveAuthorization.ReadTokenAsync(response, connecting, token, forThisTab);
    }

    private async Task<string> DriveAccessTokenAsync(CancellationToken token)
    {
        var account = await RequireCurrentDriveGrantAsync(token);
        if (account.ClientId != DriveAccess.ClientId())
            throw new DriveFailure("Drive sign-in configuration changed. Disconnect in Customise Drives, then connect again.", reconnect: true);
        if (_accessToken is not null && DateTimeOffset.UtcNow < _driveTokenExpiry) return _accessToken;
        if (account.RefreshToken is null)
            throw new DriveFailure("Your temporary Drive session expired. Disconnect this tab, then sign in again.", reconnect: true);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = account.ClientId, ["grant_type"] = "refresh_token", ["refresh_token"] = account.RefreshToken
        });
        var issued = await ExchangeDriveTokenAsync(form, connecting: false, token);
        await RequireCurrentDriveGrantAsync(token);
        _accessToken = issued.AccessToken;
        _driveTokenExpiry = issued.ExpiresAt;
        return _accessToken;
    }

    private async Task<HttpResponseMessage> SendDriveAsync(HttpRequestMessage request, CancellationToken token,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var access = await DriveAccessTokenAsync(token);
        await RequireCurrentDriveGrantAsync(token);
        DriveAccess.DemandNetwork();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        if (request.Method != HttpMethod.Get) _driveMutationSubmitted = true;
        var response = await DriveAccess.Transport.SendAsync(request, completion, token);
        try
        {
            await RequireCurrentDriveGrantAsync(token);
            DriveAccess.DemandNetwork();
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout)
                    _driveMutationSubmitted = false;
                throw new DriveFailure(FilesDriveAuthorization.DescribeFailure(response.StatusCode),
                    reconnect: response.StatusCode == HttpStatusCode.Unauthorized);
            }
            return response;
        }
        catch { response.Dispose(); throw; }
    }

    private async Task<JsonDocument> DriveDocumentAsync(HttpMethod method, string relativeUrl, string? json, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, "https://www.googleapis.com/drive/v3" + relativeUrl);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await SendDriveAsync(request, token);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), new() { AllowDuplicateProperties = false }, token);
    }

    private async Task MutateDriveAsync(DriveInvocation original, CancellationToken token)
    {
        var create = original.Command == "9to1.Files.CreateFolder";
        var rename = original.Command == "9to1.Files.Rename";
        var trash = original.Command == "9to1.Files.Delete";
        var name = original.Name.Trim();
        var target = original.Selection;
        if (!create && (target is null || !_page!.Items.Any(item => ReferenceEquals(item, target)))) return;
        if ((create || rename) && (name.Length is 0 or > 242 || name.Any(char.IsControl)))
        {
            _status = "Enter a name up to 242 characters without control characters.";
            return;
        }
        var folder = _driveLocation.Folder;
        var parent = folder.GoogleId.Length == 0 ? "root" : folder.GoogleId;
        var body = create ? JsonSerializer.Serialize(new { name, mimeType = "application/vnd.google-apps.folder", parents = new[] { parent } }) :
            rename ? JsonSerializer.Serialize(new { name }) : JsonSerializer.Serialize(new { trashed = trash });
        var url = create ? "/files" : "/files/" + Uri.EscapeDataString(DriveGoogleId(target!));
        using var document = await DriveDocumentAsync(create ? HttpMethod.Post : HttpMethod.Patch,
            url + "?fields=id,name,mimeType,trashed&supportsAllDrives=true", body, token);
        var receipt = document.RootElement;
        var id = ReadDriveId(receipt);
        if (!create && id != DriveGoogleId(target!) ||
            (create || rename) && receipt.GetProperty("name").GetString() != name ||
            create && receipt.GetProperty("mimeType").GetString() != "application/vnd.google-apps.folder" ||
            !create && !rename && receipt.GetProperty("trashed").GetBoolean() != trash)
            throw new DriveFailure("Google Drive did not return the requested change.");
        _driveMutationSubmitted = false;
        _driveMutationReceipt = create ? $"Created ‘{name}’ in Google Drive." :
            rename ? $"Renamed to ‘{name}’ in Google Drive." :
            trash ? $"Moved ‘{target!.Name}’ to Google Drive Trash. Open Trash to restore it." :
            $"Restored ‘{target!.Name}’ from Google Drive Trash.";
        if (create || rename) ClearDriveNameDraft();
        await DrivePublishAsync(new(_driveLocation, DriveNavigation.Refresh), token);
    }
}
