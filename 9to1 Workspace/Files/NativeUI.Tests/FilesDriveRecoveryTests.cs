using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeUI;
using HavenOS.Files.NativeUI.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Tests;

// The existing native Files fixture owns the disposable Home graph and workspace.
// Only the Google transport, settings and protected credential boundary are local doubles.
public sealed partial class FilesNativeBrowserMutationTests
{
    [AvaloniaFact]
    public async Task Drive_first_listing_failure_preserves_local_access_and_retry_reuses_the_secure_grant()
    {
        var token = TestContext.Current.CancellationToken;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SaveAsync(token);
        provider.Replies.Enqueue(() => throw new HttpRequestException("sensitive transport detail"));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[{"id":"first","name":"Quarter","mimeType":"application/vnd.google-apps.folder"}],"nextPageToken":"more+items"}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[{"id":"next","name":"Other","mimeType":"application/vnd.google-apps.folder"}]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        await using var view = provider.Open();
        await view.InitializeAsync(token);
        await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        Assert.Equal(true, ReadNativeValue(view, "DriveHasGrant"));
        Assert.Equal(true, ReadNativeValue(view, "ShowDriveRetry"));
        Assert.DoesNotContain("sensitive", Assert.IsType<string>(ReadNativeValue(view, "Status")));
        Assert.True(view.TryGetOriginalLocation(out var local, out _, out _));
        await view.DispatchAsync("9to1.Files.Drive.Retry", null, token);
        Assert.Equal(true, ReadNativeValue(view, "DriveConnected"));
        Assert.Equal(true, ReadNativeValue(view, "CanMore"));
        await view.DispatchAsync("9to1.Files.More", null, token);
        Assert.Contains("pageToken=more%2Bitems", provider.Listings[^1].Query);
        var folders = Assert.IsAssignableFrom<IReadOnlyList<HostedItemMetadata>>(ReadNativeValue(view, "PinnedFolders"));
        Assert.Equal(2, folders.Count);
        Assert.All(folders, folder => Assert.Null(folder.ContentHash));
        await view.DispatchAsync("9to1.Files.Tree.Open", folders.First(), token);
        Assert.Equal("Google Drive — Quarter", ReadNativeValue(view, "FolderTitle"));
        await view.DispatchAsync("9to1.Files.Back", null, token);
        Assert.Equal(true, ReadNativeValue(view, "CanForward"));
        await view.RevalidateOriginalOwnerForCloseAsync(token);
        await view.DispatchAsync("9to1.Files.Drive.Disconnect", null, token);
        Assert.True(view.TryGetOriginalLocation(out var reopened, out _, out _));
        Assert.Equal(local, reopened);
        Assert.Equal(false, ReadNativeValue(view, "DriveHasGrant"));
        Assert.Null(provider.Secret);
        Assert.Equal(1, provider.TokenRequests);
        // The initial failure, retry, next page, folder and Back are all reads.
        Assert.Equal(5, provider.Listings.Count);
    }

    [AvaloniaFact]
    public async Task Drive_local_only_and_revoked_permission_block_remote_work_and_keep_disconnect_available()
    {
        var token = TestContext.Current.CancellationToken;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SaveAsync(token);
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"error":{"message":"provider credential detail"}}""", HttpStatusCode.Unauthorized));
        await using var view = provider.Open();
        await view.InitializeAsync(token);
        await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Equal(true, ReadNativeValue(view, "DriveConnected"));
        provider.Current = provider.Current with { LocalOnlyMode = true };
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        await view.DispatchAsync("9to1.Files.Refresh", null, token);
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        Assert.Contains("Local only", Assert.IsType<string>(ReadNativeValue(view, "Status")));
        Assert.Single(provider.Listings);
        Assert.False(view.IsActionAvailable("9to1.Files.Name.Show"));
        Assert.True(view.IsActionAvailable("9to1.Files.Home"));
        provider.Current = PrivacyPreferences.Default;
        await view.DispatchAsync("9to1.Files.Drive.Retry", null, token);
        var status = Assert.IsType<string>(ReadNativeValue(view, "Status"));
        Assert.DoesNotContain("provider credential detail", status);
        Assert.Contains("Disconnect", status);
        Assert.Equal(true, ReadNativeValue(view, "ShowDriveRecovery"));
        Assert.False(view.IsActionAvailable("9to1.Files.Drive.Retry"));
        Assert.True(view.IsActionAvailable("9to1.Files.Drive.Disconnect"));
        await view.DispatchAsync("9to1.Files.Home", null, token);
        Assert.True(view.TryGetOriginalLocation(out _, out _, out _));
        Assert.Equal(2, provider.Listings.Count);
    }

    [AvaloniaFact]
    public async Task Drive_refuses_unconfirmed_credential_writes_and_another_original_profile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home) { DropWrites = true };
        await Assert.ThrowsAsync<DriveFailure>(() => provider.SaveAsync(token));
        Assert.Null(provider.Secret);
        provider.DropWrites = false;
        await provider.SaveAsync(token);
        var different = home.Workspace.Actor with { AuthenticationRevision = "retired" };
        await Assert.ThrowsAsync<DriveFailure>(() => provider.Access.ReadAsync(different, token));
        provider.RefuseStorage = true;
        await using var view = provider.Open();
        await view.InitializeAsync(token);
        await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Equal(FilesDriveAccess.StoreUnavailable, ReadNativeValue(view, "Status"));
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        Assert.Equal(0, provider.TokenRequests);
        Assert.True(view.TryGetOriginalLocation(out _, out _, out _));
    }

    [AvaloniaFact]
    public async Task Drive_optional_tab_sign_in_requests_only_online_access_and_never_replaces_an_unavailable_grant()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SaveAsync(token);
        var prior = provider.Secret;
        provider.RefuseStorage = true;
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        using var browser = new FilesDriveAuthorizationTests.LoopbackBrowser();
        await using (var view = provider.Open(browser))
        {
            await view.InitializeAsync(token);
            await view.DispatchAsync("9to1.Files.Drive.ConnectOnce", null, token);
            Assert.Null(browser.Authorization);
            await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
            Assert.Equal(true, ReadNativeValue(view, "ShowDriveTabSignIn"));
            Assert.Null(browser.Authorization);
            provider.Current = provider.Current with { LocalOnlyMode = true };
            await view.DispatchAsync("9to1.Files.Drive.ConnectOnce", null, token);
            Assert.Null(browser.Authorization);
            Assert.Equal(0, provider.TokenRequests);
            provider.Current = PrivacyPreferences.Default;
            await view.DispatchAsync("9to1.Files.Drive.ConnectOnce", null, token);
            Assert.Contains("access_type=online", browser.Authorization!.Query);
            Assert.DoesNotContain("access_type=offline", browser.Authorization.Query);
            Assert.Equal(true, ReadNativeValue(view, "DriveIsTemporary"));
            Assert.Equal(true, ReadNativeValue(view, "DriveConnected"));
            Assert.Contains("this tab only", Assert.IsType<string>(ReadNativeValue(view, "GoogleDriveStatusText")));
            Assert.Equal(prior, provider.Secret);
            Assert.Equal(1, provider.StoreWrites);
            await view.DispatchAsync("9to1.Files.Drive.Disconnect", null, token);
            Assert.Equal(false, ReadNativeValue(view, "DriveHasGrant"));
            Assert.Equal(false, ReadNativeValue(view, "DriveIsTemporary"));
            Assert.True(view.TryGetOriginalLocation(out _, out _, out _));
        }
        await using var reopened = provider.Open();
        await reopened.InitializeAsync(token);
        await reopened.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Equal(false, ReadNativeValue(reopened, "DriveConnected"));
        Assert.Equal(prior, provider.Secret);
        Assert.Equal(1, provider.TokenRequests);
        Assert.Single(provider.Listings);
    }

    [AvaloniaFact]
    public async Task Drive_incomplete_secure_record_is_preserved_and_closing_a_temporary_tab_withdraws_access()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SetAsync("fixture", "fixture", "unrecognised-record", token);
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        using var browser = new FilesDriveAuthorizationTests.LoopbackBrowser();
        await using var view = provider.Open(browser);
        await view.InitializeAsync(token);
        await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Null(browser.Authorization);
        Assert.Equal(true, ReadNativeValue(view, "ShowDriveTabSignIn"));
        await view.DispatchAsync("9to1.Files.Drive.ConnectOnce", null, token);
        Assert.Equal(true, ReadNativeValue(view, "DriveIsTemporary"));
        Assert.Equal(true, ReadNativeValue(view, "DriveConnected"));
        await view.CloseAndDrainAsync();
        Assert.Equal(false, ReadNativeValue(view, "DriveIsTemporary"));
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        Assert.Equal("unrecognised-record", provider.Secret);
        Assert.Equal(1, provider.StoreWrites);
    }

    [AvaloniaFact]
    public async Task Drive_fresh_consent_persists_only_to_the_secure_store_and_disconnect_retires_other_tabs()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[{"id":"folder","name":"Private","mimeType":"application/vnd.google-apps.folder"}]}"""));
        using var browser = new FilesDriveAuthorizationTests.LoopbackBrowser();
        await using var first = provider.Open(browser);
        await first.InitializeAsync(token);
        await first.DispatchAsync("9to1.Files.Drives.ConnectGoogle", null, token);
        Assert.Contains("access_type=offline", browser.Authorization!.Query);
        Assert.Equal(1, provider.StoreWrites);
        Assert.NotNull(provider.Secret);
        Assert.DoesNotContain("fixture-access", provider.Secret);
        Assert.DoesNotContain("fixture+permission", provider.Secret);
        Assert.Equal(true, ReadNativeValue(first, "DriveConnected"));
        Assert.Equal(false, ReadNativeValue(first, "DriveIsTemporary"));
        await using var other = provider.Open();
        await other.InitializeAsync(token);
        await other.DispatchAsync("9to1.Files.Drive.Connect", null, token);
        Assert.Equal(true, ReadNativeValue(other, "DriveConnected"));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        var folder = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<HostedItemMetadata>>(ReadNativeValue(other, "PinnedFolders")));
        await other.DispatchAsync("9to1.Files.Tree.Open", folder, token);
        Assert.Equal("Google Drive — Private", ReadNativeValue(other, "FolderTitle"));
        await first.DispatchAsync("9to1.Files.Drive.Disconnect", null, token);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Null(provider.Secret);
        Assert.Equal(false, ReadNativeValue(other, "DriveConnected"));
        Assert.Equal(false, ReadNativeValue(other, "DriveHasGrant"));
        Assert.Equal("Google Drive", ReadNativeValue(other, "FolderTitle"));
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<HostedItemMetadata>>(ReadNativeValue(other, "PinnedFolders")));
        Assert.False(other.IsActionAvailable("9to1.Files.Name.Show"));
        Assert.True(other.IsActionAvailable("9to1.Files.Home"));
        await other.DispatchAsync("9to1.Files.Refresh", null, token);
        Assert.Equal(2, provider.TokenRequests);
        Assert.Equal(3, provider.Listings.Count);
    }

    [AvaloniaTheory]
    [InlineData(CuiAppearance.Bright, 720)]
    [InlineData(CuiAppearance.Dark, 1240)]
    public async Task Drive_CUI_locations_and_recovery_work_under_the_original_light_and_dark_contexts(CuiAppearance appearance, int width)
    {
        var token = TestContext.Current.CancellationToken;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SaveAsync(token);
        provider.Replies.Enqueue(() => DriveFixture.Json("{}", HttpStatusCode.ServiceUnavailable));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        using var context = new CuiThemePreferenceContext(new DriveAppearance(appearance));
        await using var view = provider.Open(theme: context);
        var window = new Window { Content = view, Width = width, Height = 690 };
        try
        {
            window.Show();
            await view.InitializeAsync(token);
            window.UpdateLayout();
            Assert.Equal(appearance, context.Current.Appearance);
            if (width < 850)
            {
                var locations = FilesPresentationControl<Button>(view, "files-compact-locations");
                Assert.True(locations.IsEffectivelyVisible);
                locations.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await AwaitNativeRoleStateAsync(window, () => locations.ContextMenu?.IsOpen == true, token);
                var entries = locations.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                Assert.Contains(entries, item => Equals(item.Header, "Customise Drives"));
                var drive = Assert.Single(entries, item => Equals(item.Header, "Google Drive"));
                drive.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                locations.ContextMenu.Close();
            }
            else
            {
                var locations = FilesPresentationControl<ComboBox>(view, "files-root-selector");
                Assert.True(locations.IsEffectivelyVisible);
                Assert.Equal("Google Drive", locations.Items[1]);
                locations.SelectedIndex = 1;
            }
            // Conditional CUI content is materialised after the failed read.
            await AwaitNativeRoleStateAsync(window, () => Equals(ReadNativeValue(view, "ShowDriveRetry"), true), token);
            await AwaitNativeRoleStateAsync(window, () => view.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Name == "files-drive-retry" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled), token);
            var retry = FilesPresentationControl<Button>(view, "files-drive-retry");
            Assert.True(view.TryGetOriginalLocation(out _, out _, out _));
            Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await AwaitNativeRoleStateAsync(window, () => Equals(ReadNativeValue(view, "DriveConnected"), true), token);
            Assert.False(retry.IsEffectivelyVisible);
            Assert.Equal("Google Drive", ReadNativeValue(view, "FolderTitle"));
            Assert.Equal(2, provider.Listings.Count);
        }
        finally { await view.CloseAndDrainAsync(); window.Close(); }
    }

    private sealed class DriveAppearance(CuiAppearance appearance) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new("Professional", 1, "files-component", true,
            CuiAccessibilitySettings.Default, appearance);
        public event EventHandler? Changed { add { } remove { } }
    }

    [AvaloniaFact]
    public async Task Drive_create_checks_the_root_and_retries_only_a_read_after_an_unconfirmed_change()
    {
        var token = TestContext.Current.CancellationToken;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        await provider.SaveAsync(token);
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"files":[{"id":"made","name":"Plans","mimeType":"application/vnd.google-apps.folder"},{"id":"native","name":"Readme","mimeType":"application/vnd.google-apps.document"}]}"""));
        provider.Replies.Enqueue(() => DriveFixture.Json("""{"id":"made","name":"Revised","mimeType":"application/vnd.google-apps.folder"}"""));
        provider.Replies.Enqueue(() => throw new HttpRequestException("private provider detail"));
        await using var view = provider.Open();
        // The project uses Avalonia.Headless with its own primitive CUI theme.
        var window = new Window { Content = view, Width = 720, Height = 620 };
        try
        {
            window.Show();
            await view.InitializeAsync(token);
            await view.DispatchAsync("9to1.Files.Drive.Connect", null, token);
            window.UpdateLayout();
            var createMenu = FilesPresentationControl<Button>(view, "files-new");
            createMenu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await AwaitNativeRoleStateAsync(window, () => createMenu.ContextMenu?.IsOpen == true, token);
            var folder = Assert.Single(createMenu.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Folder"));
            folder.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await AwaitNativeRoleStateAsync(window, () => Equals(ReadNativeValue(view, "NameEditorVisible"), true), token);
            createMenu.ContextMenu.Close();
            window.UpdateLayout();
            var editor = FilesPresentationControl<TextBox>(view, "files-name-input");
            Assert.True(editor.IsEffectivelyVisible);
            editor.Text = "Plans";
            await view.DispatchAsync("9to1.Files.Name.Create", null, token);
            Assert.Contains("unconfirmed", Assert.IsType<string>(ReadNativeValue(view, "Status")));
            Assert.False(view.IsActionAvailable("9to1.Files.Name.Create"));
            Assert.Equal(true, ReadNativeValue(view, "ShowDriveRetry"));
            var create = Assert.Single(provider.Writes);
            Assert.Equal(HttpMethod.Post, create.Method);
            using var payload = JsonDocument.Parse(create.Body);
            Assert.Equal("root", Assert.Single(payload.RootElement.GetProperty("parents").EnumerateArray()).GetString());
            await view.DispatchAsync("9to1.Files.Drive.Retry", null, token);
            Assert.Single(provider.Writes);
            var list = FilesPresentationControl<ListBox>(view, "files-canonical-list");
            list.SelectedIndex = 1;
            Assert.False(view.IsActionAvailable("9to1.Files.Open"));
            Assert.Contains("Export", Assert.IsType<string>(ReadNativeValue(view, "SelectedOpenReason")));
            list.SelectedIndex = 0;
            await view.DispatchAsync("9to1.Files.Name.Rename", null, token);
            Assert.Equal("Plans", editor.Text);
            Assert.False(view.IsActionAvailable("9to1.Files.Rename"));
            editor.Text = "Revised";
            Assert.True(view.IsActionAvailable("9to1.Files.Rename"));
            Assert.False(view.IsActionAvailable("9to1.Files.Name.Create"));
            list.SelectedIndex = -1;
            Assert.False(view.IsActionAvailable("9to1.Files.Rename"));
            list.SelectedIndex = 0;
            await view.DispatchAsync("9to1.Files.Rename", null, token);
            Assert.Equal(2, provider.Writes.Count);
            Assert.Equal(HttpMethod.Patch, provider.Writes[^1].Method);
            var status = Assert.IsType<string>(ReadNativeValue(view, "Status"));
            Assert.Contains("Renamed", status);
            Assert.Contains("could not be refreshed", status);
            Assert.DoesNotContain("private provider detail", status);
        }
        finally { await view.CloseAndDrainAsync(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Drive_cancel_pending_consent_finishes_without_publishing_or_persisting_any_permission()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var home = await Harness.CreateAsync(token);
        using var provider = new DriveFixture(home);
        var browser = new AwaitConsent();
        await using var view = provider.Open(browser);
        await view.InitializeAsync(token);
        var connecting = view.DispatchAsync("9to1.Files.Drive.Connect", null, token).AsTask();
        await browser.Started.Task.WaitAsync(token);
        Assert.Equal(true, ReadNativeValue(view, "ShowDriveCancel"));
        await view.DispatchAsync("9to1.Files.Drive.Cancel", null, token);
        await connecting.WaitAsync(token);
        Assert.Contains("cancelled", Assert.IsType<string>(ReadNativeValue(view, "Status")));
        Assert.Equal(false, ReadNativeValue(view, "DriveConnected"));
        Assert.Equal(0, provider.TokenRequests);
        Assert.Equal(0, provider.StoreWrites);
        Assert.True(view.TryGetOriginalLocation(out _, out _, out _));
    }

    private sealed class AwaitConsent : IOAuthBrowserLauncher
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task LaunchAsync(Uri uri, CancellationToken token)
        {
            Started.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class DriveFixture : HttpMessageHandler, IProviderSecretStore, IPrivacyPreferenceStore
    {
        private const string ClientId = "fixture-desktop-client";
        private readonly Harness _home;
        private readonly HttpClient _client;
        public FilesDriveAccess Access { get; }
        public string? Secret { get; private set; }
        public bool DropWrites { get; set; }
        public bool RefuseStorage { get; set; }
        public PrivacyPreferences Current { get; set; } = PrivacyPreferences.Default;
        public int TokenRequests { get; private set; }
        public int StoreWrites { get; private set; }
        public List<Uri> Listings { get; } = [];
        public List<(HttpMethod Method, string Body)> Writes { get; } = [];
        public Queue<Func<HttpResponseMessage>> Replies { get; } = [];

        public DriveFixture(Harness home)
        {
            _home = home;
            _client = new HttpClient(this, disposeHandler: false);
            Access = new(home.Graph.GetRequiredService<IAuthenticatedResourceActorSource>(), this, this)
            {
                Transport = _client, ClientId = () => ClientId
            };
        }

        public Task SaveAsync(CancellationToken token) => Access.SaveAsync(_home.Workspace.Actor,
            new(ClientId, "fixture-refresh", FilesDriveAccess.Scope, DateTimeOffset.UtcNow), token);

        public FilesNativeBrowserSurface Open(IOAuthBrowserLauncher? launcher = null, CuiThemePreferenceContext? theme = null) => new(_home.Browser, null, _home.Workspace.Actor,
            new Readiness(), CancellationToken.None, theme, null, null, null, null, null, launcher, true, Access);

        public Task<string?> GetAsync(string providerId, string secretName, CancellationToken token)
        {
            if (RefuseStorage) throw new UnauthorizedAccessException("sensitive storage detail");
            return Task.FromResult(Secret);
        }

        public Task SetAsync(string providerId, string secretName, string value, CancellationToken token)
        {
            StoreWrites++;
            if (!DropWrites) Secret = value;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string providerId, string secretName, CancellationToken token)
        { Secret = null; return Task.CompletedTask; }

        public Task UpdateAsync(PrivacyPreferences preferences, CancellationToken token) => throw new NotSupportedException();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                TokenRequests++;
                var data = await request.Content!.ReadAsStringAsync(token);
                if (data.Contains("client_secret", StringComparison.Ordinal)) throw new InvalidOperationException();
                if (data.Contains("grant_type=authorization_code", StringComparison.Ordinal))
                    return Json("""{"access_token":"fixture-access","token_type":"Bearer","expires_in":3600,"refresh_token":"fixture-refresh","scope":"https://www.googleapis.com/auth/drive"}""");
                if (!data.Contains("grant_type=refresh_token", StringComparison.Ordinal)) throw new InvalidOperationException();
                return Json("""{"access_token":"fixture-access","token_type":"Bearer","expires_in":3600}""");
            }
            if (request.RequestUri.Host != "www.googleapis.com" || request.Headers.Authorization?.Scheme != "Bearer" ||
                request.Headers.Authorization.Parameter != "fixture-access") throw new InvalidOperationException();
            if (request.Method == HttpMethod.Get) Listings.Add(request.RequestUri);
            else Writes.Add((request.Method, await request.Content!.ReadAsStringAsync(token)));
            return Replies.Dequeue()();
        }

        public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body) };

        protected override void Dispose(bool disposing)
        {
            if (disposing) _client.Dispose();
            base.Dispose(disposing);
        }
    }
}
