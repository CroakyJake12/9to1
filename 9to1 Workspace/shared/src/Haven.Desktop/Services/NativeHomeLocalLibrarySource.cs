using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Home;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Services;

/// <summary>Library reads the same local summaries as Data, Present and Spaces.
/// It retains links only for the current permitted query. Opening a result
/// revalidates its original identity and then uses the app's own admission.</summary>
internal sealed class NativeHomeLocalLibrarySource : IHomeOriginalLibrarySource
{
    private sealed record Entry(HomeArtifactReference Row, AppContentAddress Address);
    private readonly IHomeCoreStateStore _home;
    private readonly AuthenticatedResourceActor _actor;
    private readonly Func<CancellationToken, Task<bool>> _current;
    private readonly IPresentRepository? _present;
    private readonly ProfileBoundDataServices? _data;
    private readonly IConversationRepository? _conversations;
    private readonly SpacesOriginalStoreSetupBackend? _spaces;
    private readonly DesktopOriginalWorkLifetime _lifetime;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly string _app;
    private volatile Dictionary<string, Entry> _issued = new(StringComparer.Ordinal);

    internal NativeHomeLocalLibrarySource(IHomeCoreStateStore home, AuthenticatedResourceActor actor,
        Func<CancellationToken, Task<bool>> current, IPresentRepository? present = null,
        IConversationRepository? conversations = null, SpacesOriginalStoreSetupBackend? spaces = null,
        ProfileBoundDataServices? data = null)
    {
        var sources = (data is null ? 0 : 1) + (present is null ? 0 : 1) + (conversations is null ? 0 : 1);
        if (sources != 1 || (conversations is null) != (spaces is null))
            throw new ArgumentException("A Library member requires exactly one complete app source.");
        _home = home;
        _actor = actor;
        _current = current;
        _present = present;
        _data = data;
        _app = present is not null ? "present" : data is not null ? "data" : "spaces";
        _conversations = conversations;
        _spaces = spaces;
        _lifetime = new(() => Task.CompletedTask, () =>
        {
            _issued.Clear();
            _serial.Dispose();
            return Task.CompletedTask;
        });
    }

    public string? AvailabilityNotice { get; private set; }
    public HomeLibraryService CreateService(IHomeDeepLinkRouter router) => new(this, this, router, new HomeCoreLibraryPreferences(_home));
    public bool IsExpectedRefusal(Exception error) => false;

    private async Task<bool> HasAccessAsync(DesktopOriginalWorkLifetime.Original op, CancellationToken token)
    {
        if (_actor.AccountId is not null || _actor.OrganisationId is not null ||
            string.IsNullOrWhiteSpace(_actor.ActorId) || string.IsNullOrWhiteSpace(_actor.AuthenticationRevision) ||
            !await op.AwaitAsync(_current(token)).ConfigureAwait(false)) return false;
        if (_spaces is null) return true;
        // Searching must never create or adopt an existing database.
        var sources = new CloudflareOriginalTaskLedger();
        sources.BindOriginalOwner(this);
        sources.BindOriginalCallerCallback(op.RunAcceptedSourceCallback);
        var snapshot = await op.AwaitAsync(sources.RunToOriginalSettlementAsync(() =>
            _spaces.ExecuteWithinOriginalSourceAsync(SpacesOriginalStoreSetupOperation.Inspect, null,
                op.RunAcceptedSourceCallback, task => sources.Track(task), token))).ConfigureAwait(false);
        return snapshot.IsOwned && snapshot.Actor == _actor;
    }

    public Task<IReadOnlyList<HomeArtifactReference>> SearchAsync(HomeLibraryQuery query, CancellationToken token) =>
        _lifetime.RunAsync<IReadOnlyList<HomeArtifactReference>>(async op =>
        {
            using var scope = op.CreateOwnedLinkedScope(token);
            var caller = scope.Token;
            await op.AwaitAsync(_serial.WaitAsync(caller)).ConfigureAwait(false);
            try
            {
                _issued = new(StringComparer.Ordinal);
                AvailabilityNotice = null;
                if (query.OwnerApp is not null && query.OwnerApp != _app || query.Shared == true) return [];
                if (!await HasAccessAsync(op, caller).ConfigureAwait(false))
                {
                    AvailabilityNotice = _spaces is not null
                        ? "Open Spaces to check access to saved conversations."
                        : _data is not null ? "Open Data to check access to workbooks."
                        : "Open Present to check access to local presentations.";
                    return [];
                }
                var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
                void Add(Guid id, string title, string type, string appName, DateTimeOffset changed, AppContentAddress location)
                {
                    if (id == Guid.Empty || string.IsNullOrWhiteSpace(title) ||
                        (query.Text is { Length: > 0 } search &&
                         !title.Contains(search, StringComparison.CurrentCultureIgnoreCase) &&
                         !type.Contains(search, StringComparison.CurrentCultureIgnoreCase) &&
                         !appName.Contains(search, StringComparison.CurrentCultureIgnoreCase))) return;
                    var key = id.ToString("D");
                    var link = new HomeDeepLink(HomeRoute.Library, _app, key, "open", _app + ".document");
                    entries.Add(key, new(new(_app, key, title, type, "This device", null, null, changed,
                        true, false, false, false, [], link), location));
                }
                if (_present is not null)
                {
                    var documents = await op.AwaitAsync(_present.ListAsync(caller)).ConfigureAwait(false);
                    foreach (var document in documents)
                        Add(document.Id, document.Title, "Presentation", "Present", document.UpdatedAt,
                            AppContentAddress.Parse($"9to1://present/document/{document.Id:D}"));
                }
                else if (_data is not null)
                {
                    var summaries = await op.AwaitAsync(_data.ListAsync(caller)).ConfigureAwait(false);
                    foreach (var workbook in summaries)
                        Add(workbook.Id, workbook.Title, "Workbook", "Data", workbook.UpdatedAt,
                            EditorDocumentLocation.For("data", "Data", workbook.Id, workbook.Title).Address);
                }
                else
                {
                    var conversations = await op.AwaitAsync(_conversations!.GetRecentAsync(HavenMode.Chat, 200, caller)).ConfigureAwait(false);
                    foreach (var item in conversations.Where(EligibleConversation))
                        Add(item.Id, item.Title, "Conversation", "Spaces", item.UpdatedAt, ConversationLocation(item));
                    if (conversations.Count == 200) AvailabilityNotice = "Showing results from the 200 most recent chats.";
                }
                caller.ThrowIfCancellationRequested();
                if (!await op.AwaitAsync(_current(caller)).ConfigureAwait(false)) return [];
                _issued = entries;
                return entries.Values.Select(entry => entry.Row).ToArray();
            }
            finally { _serial.Release(); }
        });

    private static bool EligibleConversation(Conversation item) =>
        item.Mode == HavenMode.Chat && !item.IsTemporary && !item.IsArchived && item.Id != Guid.Empty;

    private static AppContentAddress ConversationLocation(Conversation item) =>
        AppContentAddress.Parse(item.SpaceId is { } space && space != Guid.Empty
            ? $"9to1://spaces/selected/{space:D}/chat/{item.Id:D}" : $"9to1://spaces/chat/{item.Id:D}");

    public Task<HomeArtifactReference?> GetByIdAsync(string ownerApp, string artifactId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _lifetime.DemandAdmission();
        return Task.FromResult(ownerApp == _app && _issued.TryGetValue(artifactId, out var entry) ? entry.Row : null);
    }

    public Task<bool> CanReadAsync(string ownerApp, string artifactId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _lifetime.DemandAdmission();
        return Task.FromResult(ownerApp == _app && _issued.ContainsKey(artifactId));
    }

    public Task<bool> CanOpenAsync(HomeDeepLink link, CancellationToken token) => _lifetime.RunAsync(async op =>
    {
        using var scope = op.CreateOwnedLinkedScope(token);
        var caller = scope.Token;
        if (!TryGetLocation(link, out var original) || !Guid.TryParseExact(link.ObjectId, "D", out var id) ||
            !await HasAccessAsync(op, caller).ConfigureAwait(false)) return false;
        if (_present is not null)
        {
            var current = await op.AwaitAsync(_present.ListAsync(caller)).ConfigureAwait(false);
            if (!current.Any(item => item.Id == id)) return false;
        }
        else if (_data is not null)
        {
            var summary = await op.AwaitAsync(_data.ListAsync(caller)).ConfigureAwait(false);
            if (!summary.Any(workbook => workbook.Id == id &&
                EditorDocumentLocation.For("data", "Data", id, workbook.Title).Address == original)) return false;
        }
        else
        {
            var item = await op.AwaitAsync(_conversations!.GetAsync(id, caller)).ConfigureAwait(false);
            if (item is null || !EligibleConversation(item) || ConversationLocation(item) != original) return false;
        }
        return await op.AwaitAsync(_current(caller)).ConfigureAwait(false) && TryGetLocation(link, out _);
    });

    internal bool TryGetLocation(HomeDeepLink link, out AppContentAddress address)
    {
        address = null!;
        if (_lifetime.IsRetiring || link.OwnerApp != _app || !_issued.TryGetValue(link.ObjectId, out var entry) ||
            !ReferenceEquals(link, entry.Row.OpenLink)) return false;
        address = entry.Address;
        return true;
    }

    public async Task RevalidateAsync(CancellationToken token)
    {
        _lifetime.DemandAdmission();
        if (!await _current(token).ConfigureAwait(false))
        {
            _issued = new(StringComparer.Ordinal);
            throw new UnauthorizedAccessException("The Library profile changed.");
        }
    }

    public void DemandExternalOriginalJoin() => _lifetime.DemandExternalClose();
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();
}
