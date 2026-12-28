using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using HavenOS.Files.NativeHost;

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
    private static readonly HttpClient DriveHttp = new() { Timeout = TimeSpan.FromMinutes(3) };
    private const string DriveScope = "https://www.googleapis.com/auth/drive";
    private const int DrivePageSize = 200;

    private sealed record DriveAccount(string RefreshToken, string Scope, DateTimeOffset ConnectedAt);

    // Serialize the existing account file's session handoffs across views in this
    // process. No second credential store, token cache or remote authority is here.
    // The persisted exact account tuple is still the identity rechecked at use.
    private sealed class DriveConnectionEpoch
    {
        internal readonly SemaphoreSlim Actions = new(1, 1);
        private long _generation;
        internal long Generation => Interlocked.Read(ref _generation);
        internal long Advance() => Interlocked.Increment(ref _generation);
    }
    private static readonly ConcurrentDictionary<string, DriveConnectionEpoch> DriveConnections =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private sealed record DriveInvocation(string Command, object? Parameter,
        FilesNativeBrowserPage? Page, HostedItemMetadata? Selection, string Name, string Search,
        DriveConnectionEpoch Connection, long Generation, long ObservationVersion,
        long AccountGeneration, bool AccountLoaded, bool ReopenRequired);

    private sealed record DriveFolder(string GoogleId, string Name)
    { public static DriveFolder Root { get; } = new("", "Google Drive"); }

    private readonly List<DriveFolder> _drivePath = [];
    private readonly List<List<DriveFolder>> _driveBack = [];
    private DriveAccount? _driveAccount;
    private bool _driveAccountLoaded;
    private bool _driveReopenRequired;
    private bool _driveBusy;
    private long _driveAccountGeneration = -1;
    private long _driveObservationVersion;
    private FilesNativeBrowserPage? _issuedDrivePage;
    private long _issuedDrivePageGeneration = -1;
    private string? _driveAccountPath;
    private readonly IOAuthBrowserLauncher? _driveBrowserLauncher;
    private DateTimeOffset _driveTokenExpiry;

    private bool InDrive => _page?.StoreID == DriveStoreId;
    private static bool IsDriveCommand(string command) =>
        command is "9to1.Files.Drive" or "9to1.Files.Drive.Connect" or "9to1.Files.Drive.Disconnect"
            or "9to1.Files.Drive.Server" or "9to1.Files.Drive.SelfHosted";
    private string DriveAccountPath => _driveAccountPath ??= Path.GetFullPath(Path.Combine(
        Environment.GetEnvironmentVariable("HAVEN_DATA_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "9to1-development", "profile"),
        "google-drive-account.json"));
    private DriveConnectionEpoch DriveConnection =>
        DriveConnections.GetOrAdd(DriveAccountPath, static _ => new DriveConnectionEpoch());
    private bool DriveGrantViewCurrent => _driveAccountLoaded && !_driveReopenRequired &&
        _driveAccount is not null && _driveAccountGeneration == DriveConnection.Generation;
    private bool DrivePageGrantCurrent => InDrive && DriveGrantViewCurrent &&
        _issuedDrivePage is not null && ReferenceEquals(_issuedDrivePage, _page) &&
        _issuedDrivePageGeneration == _driveAccountGeneration;
    private void WithdrawDrivePageGrant()
    {
        _issuedDrivePage = null;
        _issuedDrivePageGeneration = -1;
    }

    private static string DriveClientId() =>
        (Environment.GetEnvironmentVariable("HAVEN_GOOGLE_DRIVE_CLIENT_ID")?.Trim() is { Length: > 10 } fromEnvironment
            ? fromEnvironment
            : File.Exists(DriveClientFilePath()) ? File.ReadAllText(DriveClientFilePath()).Trim() : "") is { Length: > 10 } id ? id : "";
    private static string DriveClientFilePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "9to1", "google-drive-client-id.txt");
    // Console-created web-type clients carry a secret; desktop-type clients don't.
    // The handshake adapts to either so the owner never has to recreate a client.
    private static string? DriveClientSecret()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "9to1", "google-drive-client-secret.txt");
        return File.Exists(path) ? File.ReadAllText(path).Trim() is { Length: > 4 } secret ? secret : null : null;
    }
    private static void DriveApplyClientSecret(Dictionary<string, string> form)
    { if (DriveClientSecret() is { } secret) form["client_secret"] = secret; }

    private bool DriveActionAvailable(string command) => command switch
    {
        // A local Drive sign-in already stored in this profile opens without a new consent.
        "9to1.Files.Drive" => Available && _pendingMutation is null,
        "9to1.Files.Drive.Connect" => Available && _pendingMutation is null &&
            (_driveBrowserLauncher is not null || File.Exists(DriveAccountPath)),
        "9to1.Files.Drive.Disconnect" => Available && _pendingMutation is null && DriveGrantViewCurrent,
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
        command == "9to1.Files.Home" ? Available : !DrivePageGrantCurrent ? false : command switch
    {
        "9to1.Files.Trash" or "9to1.Files.Refresh" or "9to1.Files.Search" => Available,
        "9to1.Files.OpenSidebarFolder" => Available,
        "9to1.Files.Up" => Available && _drivePath.Count > 1,
        "9to1.Files.Back" => Available && _driveBack.Count > 0,
        "9to1.Files.Forward" => false,
        "9to1.Files.More" => false,
        "9to1.Files.Open" => Available && _items.SelectedItem is HostedItemMetadata row && _page!.Items.Any(item => ReferenceEquals(item, row)),
        "9to1.Files.CreateFolder" => Available && _localRenameDraft is null && !string.IsNullOrWhiteSpace(_editName.Text) && _page is { IsTrash: false },
        "9to1.Files.Rename" => Available && _localRenameDraft is null && !string.IsNullOrWhiteSpace(_editName.Text) && _page is { IsTrash: false }
            && _items.SelectedItem is HostedItemMetadata renamed && _page.Items.Any(item => ReferenceEquals(item, renamed)),
        "9to1.Files.Delete" => Available && _page is { IsTrash: false } && _items.SelectedItem is HostedItemMetadata trashed
            && _page.Items.Any(item => ReferenceEquals(item, trashed)),
        "9to1.Files.Restore" => Available && _page is { IsTrash: true } && _items.SelectedItem is HostedItemMetadata restored
            && _page.Items.Any(item => ReferenceEquals(item, restored)),
        "9to1.Files.TechnicalDetails" => Available && _items.SelectedItem is HostedItemMetadata details
            && _page!.Items.Any(item => ReferenceEquals(item, details)),
        _ => false,
    };

    private bool TryGetDriveValue(string path, out object? value)
    {
        switch (path)
        {
            case "DriveConnectVisible": value = !DriveGrantViewCurrent; return true;
            case "DriveConnected": value = DriveGrantViewCurrent; return true;
            case "CanDrive": value = DriveActionAvailable("9to1.Files.Drive") && (DriveGrantViewCurrent || File.Exists(DriveAccountPath)); return true;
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
            WithdrawDriveGrant();
        _status = "The original Files view or Drive connection changed. Choose the current item and try again.";
        Changed();
        return false;
    }

    private void WithdrawDriveGrant()
    {
        WithdrawDrivePageGrant();
        // A draft belonging to an old cloud page may not become the next
        // connection's item name. Never discard an unrelated local draft.
        if (InDrive) { _editName.Text = ""; _nameEditorVisible = false; _nameWarning = null; }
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
        WithdrawDrivePageGrant();
        if (InDrive) { _editName.Text = ""; _nameEditorVisible = false; _nameWarning = null; }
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
        WithdrawDrivePageGrant();
        _driveAccount = null;
        _accessToken = null;
        _driveTokenExpiry = default;
        _driveAccountLoaded = false;
        _driveReopenRequired = true;
        _driveAccountGeneration = -1;
        _driveObservationVersion++;
    }

    private const string DriveReopenStatus = "The Google Drive connection changed. Choose Google Drive again before opening or changing any items.";

    private bool TryAdmitDriveInvocation(string command)
    {
        var opensRoot = command is "9to1.Files.Drive" or "9to1.Files.Drive.Connect";
        DriveAccount? current;
        try { current = ReadPersistedDriveAccount(); }
        catch { WithdrawDriveGrant(); throw; }
        if (_driveAccountLoaded && !_driveReopenRequired &&
            (_driveAccountGeneration != DriveConnection.Generation || _driveAccount != current))
        {
            WithdrawDriveGrant();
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

    private DriveAccount RequireCurrentDriveGrant(CancellationToken token)
    {
        RequireOriginalAlive(token);
        DriveAccount? actual;
        try { actual = ReadPersistedDriveAccount(); }
        catch { WithdrawDriveGrant(); throw; }
        if (!DriveGrantViewCurrent || _driveAccount is not { } expected || expected != actual)
        {
            WithdrawDriveGrant();
            throw new InvalidOperationException(DriveReopenStatus);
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
        if (command == "9to1.Files.Home" && InDrive)
        {
            RequireOriginalAlive(caller);
            if (!ReferenceEquals(original.Page, _page)) return;
            WithdrawDrivePageGrant();
            _drivePath.Clear(); _driveBack.Clear(); _page = null; _items.ItemsSource = null;
            await InvokeAsync("9to1.Files.Home", caller); return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
        var token = linked.Token;
        var acquired = false;
        _driveBusy = true;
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
            if (!TryAdmitDriveInvocation(command)) return;
            if (command == "9to1.Files.Drive.Connect")
            {
                // Existing exact grant opens root only. A new authorization is
                // never inferred from a stale row or disconnected cache.
                if (_driveAccount is not null) { _drivePath.Clear(); _drivePath.Add(DriveFolder.Root); _driveBack.Clear(); _query = ""; _search.Text = ""; await DrivePublishAsync(false, token); return; }
                await DriveConnectAsync(token); return;
            }
            if (command == "9to1.Files.Drive.Disconnect")
            {
                // A stale view must not remove a replacement connection. Other
                // views' already admitted operations have settled before we own
                // this same path gate; they cannot reuse the grant after advance.
                _ = RequireCurrentDriveGrant(token);
                File.Delete(DriveAccountPath);
                DriveConnection.Advance();
                WithdrawDriveGrant();
                _drivePath.Clear(); _driveBack.Clear();
                if (InDrive)
                {
                    _page = null; _originalPageCurrent = null; _items.ItemsSource = null; _items.SelectedItem = null;
                }
                _status = "Google Drive disconnected from Files. Your Drive files and Google-side authorisation remain untouched.";
                Changed(); return;
            }
            if (_driveAccount is null) { _status = "Connect Google Drive first (the browser will ask for permission once)."; Changed(); return; }
            _ = RequireCurrentDriveGrant(token);
            if (command == "9to1.Files.Drive") { _drivePath.Clear(); _drivePath.Add(DriveFolder.Root); _driveBack.Clear(); _query = ""; _search.Text = ""; await DrivePublishAsync(false, token); return; }
            if (!DrivePageGrantCurrent)
            { _status = DriveReopenStatus; Changed(); return; }

            // A local name draft never supplies an input to a different provider.
            if (_localRenameDraft is not null && command is ("9to1.Files.CreateFolder" or "9to1.Files.Rename"))
                return;

            // Commands below only reach here while the displayed page is the Drive provider.
            switch (command)
            {
                case "9to1.Files.Trash":
                    _query = ""; _search.Text = ""; await DrivePublishAsync(true, token); return;
                case "9to1.Files.Refresh":
                    await DrivePublishAsync(_page?.IsTrash == true, token); return;
                case "9to1.Files.Search":
                    _query = _search.Text ?? ""; await DrivePublishAsync(_page?.IsTrash == true, token); return;
                case "9to1.Files.Up":
                    PushDriveBack(); _drivePath.RemoveAt(_drivePath.Count - 1);
                    _query = ""; _search.Text = ""; await DrivePublishAsync(false, token); return;
                case "9to1.Files.Back":
                    var restored = _driveBack[^1]; _driveBack.RemoveAt(_driveBack.Count - 1);
                    _drivePath.Clear(); _drivePath.AddRange(restored);
                    _query = ""; _search.Text = ""; await DrivePublishAsync(_page?.IsTrash == true, token); return;
                case "9to1.Files.OpenSidebarFolder":
                    if (parameter is HostedItemMetadata sidebarFolder && sidebarFolder.Kind == HostedItemKind.Folder &&
                        _page?.Items.Any(item => ReferenceEquals(item, sidebarFolder)) == true)
                    { PushDriveBack(); _drivePath.Add(new DriveFolder(DriveGoogleId(sidebarFolder), sidebarFolder.Name));
                      _query = ""; _search.Text = ""; await DrivePublishAsync(false, token); }
                    return;
                case "9to1.Files.Open":
                    if (_items.SelectedItem is HostedItemMetadata opened)
                    {
                        if (opened.Kind == HostedItemKind.Folder)
                        { PushDriveBack(); _drivePath.Add(new DriveFolder(DriveGoogleId(opened), opened.Name));
                          _query = ""; _search.Text = ""; await DrivePublishAsync(false, token); }
                        else await DriveOpenFileAsync(opened, token);
                    }
                    return;
                case "9to1.Files.CreateFolder":
                {
                    var name = (_editName.Text ?? "").Trim();
                    if (name.Length == 0 || name.Length > 242) { _status = "Enter a folder name up to 242 characters."; return; }
                    var created = await DriveJsonAsync(HttpMethod.Post, "/files", JsonSerializer.Serialize(new
                    {
                        name, mimeType = "application/vnd.google-apps.folder", parents = new[] { CurrentDriveFolder.GoogleId },
                    }), token);
                    _status = created.ValueKind is JsonValueKind.Undefined ? "Google Drive could not create the folder."
                        : $"Created ‘{name}’ in Google Drive.";
                    _editName.Text = ""; await DrivePublishAsync(false, token); return;
                }
                case "9to1.Files.Rename":
                {
                    var name = (_editName.Text ?? "").Trim();
                    if (_items.SelectedItem is not HostedItemMetadata target || name.Length == 0 || name.Length > 242) { _status = "Select an item and enter a new name first."; return; }
                    await DriveJsonAsync(HttpMethod.Patch, "/files/" + DriveGoogleId(target), JsonSerializer.Serialize(new { name }), token);
                    _status = $"Renamed to ‘{name}’ in Google Drive."; _editName.Text = "";
                    await DrivePublishAsync(_page?.IsTrash == true, token); return;
                }
                case "9to1.Files.Delete":
                {
                    if (_items.SelectedItem is not HostedItemMetadata target) { _status = "Select an item first."; return; }
                    await DriveJsonAsync(HttpMethod.Patch, "/files/" + DriveGoogleId(target) + "?fields=id,trashed",
                        JsonSerializer.Serialize(new { trashed = true }), token);
                    _status = $"Moved ‘{target.Name}’ to Google Drive Trash. Open Trash to restore it.";
                    await DrivePublishAsync(false, token); return;
                }
                case "9to1.Files.Restore":
                {
                    if (_items.SelectedItem is not HostedItemMetadata target) { _status = "Select a deleted item first."; return; }
                    await DriveJsonAsync(HttpMethod.Patch, "/files/" + DriveGoogleId(target) + "?fields=id,trashed",
                        JsonSerializer.Serialize(new { trashed = false }), token);
                    _status = $"Restored ‘{target.Name}’ from Google Drive Trash.";
                    await DrivePublishAsync(true, token); return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { if (OriginalAlive()) { _status = "The Google Drive operation was cancelled."; Changed(); } }
        catch (Exception error)
        {
            if (OriginalAlive()) { _status = "Google Drive: " + DriveErrorText(error); Changed(); }
        }
        finally
        {
            if (acquired) original.Connection.Actions.Release();
            _driveBusy = false;
            if (OriginalAlive()) Changed();
        }
    }

    private void PushDriveBack()
    {
        _driveBack.Add([.. _drivePath]);
        if (_driveBack.Count > 64) _driveBack.RemoveAt(0);
    }
    private DriveFolder CurrentDriveFolder => _drivePath.Count > 0 ? _drivePath[^1] : DriveFolder.Root;
    private static string DriveGoogleId(HostedItemMetadata item) => item.ContentHash ?? throw new InvalidOperationException("The Drive row has no provider identity.");
    // The canonical Guid is presentation identity only; the provider id travels
    // in ContentHash so Drive operations can never be aimed at local store rows.
    private static HostedItemId DriveItemId(string googleId) => new(DriveGuid(googleId));
    private static Guid DriveGuid(string googleId) => new(SHA1.HashData(Encoding.UTF8.GetBytes("9to1-drive:" + googleId)).AsSpan(0..16).ToArray());

    private async Task DrivePublishAsync(bool trash, CancellationToken token)
    {
        // Never leave old displayed rows actionable if root/account/folder
        // navigation failed. Only the newly published current page is reissued.
        WithdrawDrivePageGrant();
        var folder = CurrentDriveFolder;
        // Trash is a flat provider view in Drive; browsing scopes to the current folder.
        var clauses = new List<string> { trash ? "trashed = true" :
            folder.GoogleId.Length == 0 ? "'root' in parents and trashed = false" : $"'{folder.GoogleId.Replace("'", "")}' in parents and trashed = false" };
        var query = _query.Trim();
        if (query.Length > 0) clauses.Add($"name contains '{query.Replace("'", "")}'");
        var url = "/files?q=" + Uri.EscapeDataString(string.Join(" and ", clauses)) +
            "&fields=" + Uri.EscapeDataString("files(id,name,mimeType,size,createdTime,modifiedTime,parents),nextPageToken") +
            "&pageSize=" + DrivePageSize + "&orderBy=name&supportsAllDrives=true";
        using var document = await DriveGetDocumentAsync(url, token);
        var items = new List<HostedItemMetadata>();
        if (document.RootElement.TryGetProperty("files", out var files))
            foreach (var row in files.EnumerateArray())
            {
                var googleId = row.GetProperty("id").GetString() ?? "";
                var mimeType = row.GetProperty("mimeType").GetString() ?? "application/octet-stream";
                if (mimeType == "application/vnd.google-apps.shortcut") continue;
                var name = row.GetProperty("name").GetString() ?? "Untitled";
                var isFolder = mimeType == "application/vnd.google-apps.folder";
                // Drive v3 serialises size as a JSON string; accept either form.
                long? size = null;
                if (row.TryGetProperty("size", out var sizeElement))
                {
                    if (sizeElement.ValueKind == JsonValueKind.String && long.TryParse(sizeElement.GetString(), out var sizeText)) size = sizeText;
                    else if (sizeElement.ValueKind == JsonValueKind.Number && sizeElement.TryGetInt64(out var sizeNumber)) size = sizeNumber;
                }
                var created = row.TryGetProperty("createdTime", out var createdElement) && DateTimeOffset.TryParse(createdElement.GetString(), out var createdValue) ? createdValue : DateTimeOffset.UtcNow;
                var modified = row.TryGetProperty("modifiedTime", out var modifiedElement) && DateTimeOffset.TryParse(modifiedElement.GetString(), out var modifiedValue) ? modifiedValue : created;
                items.Add(new HostedItemMetadata(DriveItemId(googleId), new FilesLocationId(DriveStoreId),
                    folder.GoogleId.Length == 0 ? null : DriveItemId(folder.GoogleId), name,
                    isFolder ? HostedItemKind.Folder : HostedItemKind.File, mimeType,
                    "Google account", trash ? "Google Drive Trash" : "Google Drive", size, created, modified,
                    null, SyncAvailability.CloudOnly, false, googleId));
            }
        _ = RequireCurrentDriveGrant(token);
        _page = new FilesNativeBrowserPage(DriveStoreId, "google-drive-v1",
            folder.GoogleId.Length == 0 ? null : DriveItemId(folder.GoogleId).Value, items, null, trash,
            trash ? "Google Drive — Trash" : folder.GoogleId.Length == 0 ? "Google Drive" : "Google Drive — " + folder.Name);
        _items.SelectedItem = null;
        ApplyDisplayedNameSort();
        _ = RequireCurrentDriveGrant(token);
        _issuedDrivePage = _page;
        _issuedDrivePageGeneration = _driveAccountGeneration;
        _status = items.Count == 0 ? (string.IsNullOrWhiteSpace(query) ? "No items here." : $"No Drive items match ‘{query}’ in this folder.")
            : ItemCount(items.Count) + (string.IsNullOrWhiteSpace(query) ? "" : $" matching ‘{query}’") + (trash ? " in Drive Trash" : $" in {folder.Name}");
        Changed();
    }

    private async Task DriveOpenFileAsync(HostedItemMetadata item, CancellationToken token)
    {
        _status = $"Downloading ‘{item.Name}’ from Google Drive…"; Changed();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(DriveGoogleId(item)) + "?alt=media&supportsAllDrives=true");
        var access = await DriveAccessTokenAsync(token);
        _ = RequireCurrentDriveGrant(token);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await DriveHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        _ = RequireCurrentDriveGrant(token);
        if (!response.IsSuccessStatusCode) { _status = $"Google Drive could not open ‘{item.Name}’ ({(int)response.StatusCode})."; Changed(); return; }
        await using var content = await response.Content.ReadAsStreamAsync(token);
        var path = await FilesDriveDownload.SaveAsync(content, item.Name,
            Path.Combine(Path.GetTempPath(), "9to1-drive"), response.Content.Headers.ContentLength, token);
        _ = RequireCurrentDriveGrant(token);
        _status = $"Downloaded ‘{item.Name}’ from Google Drive. Opening with the system default application…"; Changed();
        try { Process.Start(FilesDriveDownload.CreateOpenRequest(path)); }
        catch (Exception error) { _status = $"‘{item.Name}’ is saved at {path}, but no system application opened it: {error.Message}"; }
    }

    private DriveAccount? ReadPersistedDriveAccount()
    {
        try
        {
            using var stream = File.OpenRead(DriveAccountPath);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            var refresh = root.GetProperty("refreshToken").GetString();
            if (string.IsNullOrEmpty(refresh))
                throw new InvalidOperationException("The stored Google Drive connection is invalid.");
            var scope = root.GetProperty("scope").GetString() ?? DriveScope;
            // Older records without a timestamp have a stable comparison value;
            // never rewrite their file/migrate credentials merely to compare.
            var connected = DateTimeOffset.TryParse(root.TryGetProperty("connectedAt", out var at)
                ? at.GetString() : null, out var value) ? value : DateTimeOffset.MinValue;
            return new DriveAccount(refresh, scope, connected);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Never carry raw credential JSON or error details into UI/logs.
            throw new InvalidOperationException("The stored Google Drive connection could not be read. No operation was started.");
        }
    }

    private async Task DriveConnectAsync(CancellationToken token)
    {
        var browserLauncher = _driveBrowserLauncher;
        if (browserLauncher is null)
        { _status = "This host cannot open the system browser for Google Drive sign-in."; Changed(); return; }
        RequireOriginalAlive(token);
        var originalGeneration = DriveConnection.Generation;
        if (ReadPersistedDriveAccount() is not null)
        { WithdrawDriveGrant(); _status = DriveReopenStatus; Changed(); return; }
        var clientId = DriveClientId();
        if (clientId.Length == 0)
        {
            _status = "Google Drive needs an OAuth client id. Create a desktop client in your Google Cloud project, " +
                      "then set HAVEN_GOOGLE_DRIVE_CLIENT_ID or save it in ~/.config/9to1/google-drive-client-id.txt.";
            Changed(); return;
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            var authorize = "https://accounts.google.com/o/oauth2/v2/auth?" + QueryString(new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code",
                ["scope"] = DriveScope, ["access_type"] = "offline", ["include_granted_scopes"] = "true",
                ["prompt"] = "consent", ["state"] = state, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            });
            _status = "Opening your browser for one-time Google Drive permission…"; Changed();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            try { await browserLauncher.LaunchAsync(new Uri(authorize, UriKind.Absolute), timeout.Token); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // No global temp URL, clipboard or alternative browser path.
                // In particular do not report an exception containing the URL.
                _status = "Could not open the system browser. No Google Drive connection was saved.";
                Changed(); return;
            }
            var code = await WaitForDriveCodeAsync(listener, state, timeout.Token);
            var exchangeForm = new Dictionary<string, string>
            {
                ["client_id"] = clientId, ["grant_type"] = "authorization_code", ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
            };
            DriveApplyClientSecret(exchangeForm);
            var tokenResponse = await DriveHttp.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(exchangeForm), timeout.Token);
            var json = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(timeout.Token)).RootElement;
            if (!tokenResponse.IsSuccessStatusCode || !json.TryGetProperty("refresh_token", out var refresh) ||
                refresh.GetString() is not { Length: > 0 } issuedToken)
            { _status = "Google Drive sign-in did not return a lasting permission. Try once more."; Changed(); return; }
            RequireOriginalAlive(timeout.Token);
            if (DriveConnection.Generation != originalGeneration || ReadPersistedDriveAccount() is not null)
            { WithdrawDriveGrant(); _status = DriveReopenStatus; Changed(); return; }
            var account = new DriveAccount(issuedToken, DriveScope, DateTimeOffset.UtcNow);
            Directory.CreateDirectory(Path.GetDirectoryName(DriveAccountPath)!);
            File.WriteAllText(DriveAccountPath, JsonSerializer.Serialize(new { refreshToken = account.RefreshToken, scope = account.Scope, connectedAt = account.ConnectedAt }));
            DriveConnection.Advance();
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(DriveAccountPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            ObserveDriveGrant(account);
            _status = "Google Drive connected."; Changed();
            _drivePath.Clear(); _drivePath.Add(DriveFolder.Root); _driveBack.Clear();
            await DrivePublishAsync(false, token);
        }
        finally { listener.Stop(); }
    }
    private string? _accessToken;

    private static async Task<string> WaitForDriveCodeAsync(TcpListener listener, string state, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        client.ReceiveTimeout = 5000; client.SendTimeout = 5000;
        var stream = client.GetStream();
        var buffer = new byte[16384];
        var received = await stream.ReadAsync(buffer, token);
        var request = Encoding.ASCII.GetString(buffer, 0, received);
        var line = request.Split('\n', '\r')[0];
        var parts = line.Split(' ');
        var target = parts.Length > 1 ? parts[1] : "/";
        var queryStart = target.IndexOf('?');
        var values = queryStart < 0 ? new Dictionary<string, string>() :
            target[(queryStart + 1)..].Split('&').Select(pair => pair.Split('=', 2))
                .Where(kv => kv.Length == 2).ToDictionary(kv => Uri.UnescapeDataString(kv[0]), kv => Uri.UnescapeDataString(kv[1]));
        var body = values.TryGetValue("state", out var got) && got == state && values.TryGetValue("code", out var code)
            ? "<!doctype html><meta charset=utf-8><title>9to1</title><body style='font-family:sans-serif;padding:2em'>Connected. Return to 9to1 Files.</body>"
            : "<!doctype html><meta charset=utf-8><title>9to1</title><body style='font-family:sans-serif;padding:2em'>Sign-in did not complete. Return to 9to1 Files.</body>";
        var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        await stream.WriteAsync(response, token);
        await stream.FlushAsync(token);
        if (values.TryGetValue("state", out var stateSeen) && stateSeen == state && values.TryGetValue("code", out var issued) && issued.Length > 0) return issued;
        throw new InvalidOperationException("The browser did not return the Drive permission code.");
    }

    private async Task<string> DriveAccessTokenAsync(CancellationToken token)
    {
        var account = RequireCurrentDriveGrant(token);
        if (_accessToken is not null && DateTimeOffset.UtcNow < _driveTokenExpiry) return _accessToken;
        var clientId = DriveClientId();
        if (clientId.Length == 0) throw new InvalidOperationException("The Google OAuth client id is no longer configured.");
        var refreshForm = new Dictionary<string, string> { ["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = account.RefreshToken };
        DriveApplyClientSecret(refreshForm);
        var response = await DriveHttp.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(refreshForm), token);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token)).RootElement;
        if (!response.IsSuccessStatusCode || json.GetProperty("access_token").GetString() is not { Length: > 0 } issued)
            throw new InvalidOperationException("Google refused the saved Drive permission; reconnect in Files.");
        _ = RequireCurrentDriveGrant(token);
        _accessToken = issued;
        // Google has returned expires_in both as a number and as a string across clients.
        var expiry = json.TryGetProperty("expires_in", out var expiresIn)
            ? int.TryParse(expiresIn.ValueKind == JsonValueKind.String ? expiresIn.GetString() : expiresIn.GetRawText(), out var seconds) ? seconds : 3600
            : 3600;
        _driveTokenExpiry = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiry - 120));
        return issued;
    }

    private async Task<JsonDocument> DriveGetDocumentAsync(string relativeUrl, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/drive/v3" + relativeUrl);
        var access = await DriveAccessTokenAsync(token);
        _ = RequireCurrentDriveGrant(token);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await DriveHttp.SendAsync(request, token);
        var body = await response.Content.ReadAsStringAsync(token);
        _ = RequireCurrentDriveGrant(token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(DriveErrorText(body, (int)response.StatusCode));
        return JsonDocument.Parse(body);
    }

    private async Task<JsonElement> DriveJsonAsync(HttpMethod method, string relativeUrl, string json, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, "https://www.googleapis.com/drive/v3" + relativeUrl)
        { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        var access = await DriveAccessTokenAsync(token);
        _ = RequireCurrentDriveGrant(token);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await DriveHttp.SendAsync(request, token);
        var body = await response.Content.ReadAsStringAsync(token);
        _ = RequireCurrentDriveGrant(token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(DriveErrorText(body, (int)response.StatusCode));
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string DriveErrorText(string body, int status)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            if (root.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var message) && message.GetString() is { Length: > 0 } text)
                return text.Length > 160 ? text[..160] : text;
        }
        catch (JsonException) { }
        return $"request refused ({status}).";
    }

    private static string QueryString(Dictionary<string, string> values) =>
        string.Join('&', values.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    private static string DriveErrorText(Exception error) => error is InvalidOperationException or HttpRequestException or JsonException
        ? (error.Message.Length > 200 ? error.Message[..200] : error.Message)
        : "unexpected failure. Check the Drive connection and try again.";
}
