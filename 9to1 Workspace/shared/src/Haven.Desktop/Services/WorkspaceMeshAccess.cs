#if !ANDROID
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>Bind Mesh to the local profile that opened the workspace. A remembered pairing
/// alone cannot authorise a read while Home is starting, retiring or changing profiles.</summary>
internal sealed class WorkspaceMeshAccess
{
    internal sealed record Session(HomeNativeWindowsComposition Home, AuthenticatedResourceActor Actor,
        string StoreId, CancellationToken Window, CancellationToken App)
    {
        public bool Live => !Window.IsCancellationRequested && !App.IsCancellationRequested &&
            Actor is { AccountId: null, OrganisationId: null } &&
            new[] { "home.core", "home.state", "permissions.trust" }.All(id =>
                Home.Runtime.Current.Services.Any(x => x.ServiceId == id && x.IsAvailable &&
                    x.State == HomeServiceLifecycleState.Ready));
    }

    private volatile Session? _session;
    internal string? ProfileId => _session is { Live: true } current ? current.Actor.ProfileId : null;

    internal void Bind(HomeNativeWindowsComposition home, SpacesOriginalStoreSetupBackend.Snapshot snapshot,
        CancellationToken window, CancellationToken app) =>
        _session = snapshot.Metadata is null ? null : new(home, snapshot.Actor, snapshot.StoreId, window, app);

    internal async Task<Session> OpenAsync(CancellationToken token)
    {
        var session = _session ?? throw new UnauthorizedAccessException("Open your local profile before sharing.");
        await CheckActorAsync(session, token).ConfigureAwait(false);
        var binding = await session.Home.LocalStoreOwnership.GetVerifiedAsync(
            SpacesLocalStoreEvidenceProvider.Kind, session.StoreId, token).ConfigureAwait(false);
        if (binding?.ProfileId != session.Actor.ProfileId)
            throw new UnauthorizedAccessException("Verify your Spaces storage in Settings before sharing.");
        await CheckActorAsync(session, token).ConfigureAwait(false);
        return session;
    }

    // Safe inside the settings compare/exchange. Never try to read the guarded store recursively.
    internal async Task CheckActorAsync(Session session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(_session, session) || !session.Live ||
            await session.Home.Profiles.GetCurrentAsync(token).ConfigureAwait(false) != session.Actor ||
            !ReferenceEquals(_session, session) || !session.Live)
            throw new UnauthorizedAccessException("Reopen Mesh in the profile that selected this item.");
    }
}

/// <summary>Only the explicit projection of each owner goes on the wire.</summary>
internal abstract class WorkspaceMeshOwner(WorkspaceMeshAccess access, MeshSyncScope scope, string type)
    : IMeshScopedResourceOwner
{
    protected WorkspaceMeshAccess Access => access;
    public string? ActiveProfileId => access.ProfileId;
    public MeshSyncScope Scope => scope;
    public string ResourceType => type;
    private static readonly JsonSerializerOptions Wire = new()
    {
        MaxDepth = 6, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };

    protected static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    protected MeshSyncMutation Describe<T>(Guid id, long revision, T content)
    {
        var body = JsonSerializer.Serialize(content, Wire);
        if (Encoding.UTF8.GetByteCount(body) > MeshCoordinator.MaximumSyncPayloadBytes)
            throw new InvalidDataException("This copy is too large. Choose a smaller item.");
        return new(Guid.NewGuid(), id, ResourceType, MeshSyncOperationKind.Replace,
            checked(revision - 1), revision, Hash(body), Guid.Empty, DateTimeOffset.UtcNow, body);
    }

    protected T Read<T>(MeshSyncMutation mutation) where T : class
    {
        if (mutation.ResourceType != ResourceType || mutation.Kind != MeshSyncOperationKind.Replace ||
            mutation.OriginDeviceId == Guid.Empty || mutation.OperationId == Guid.Empty ||
            mutation.ResourceId == Guid.Empty || mutation.Revision <= 0 ||
            mutation.BaseRevision != mutation.Revision - 1 || mutation.Payload is not { Length: > 0 } body ||
            Encoding.UTF8.GetByteCount(body) > MeshCoordinator.MaximumSyncPayloadBytes ||
            !string.Equals(Hash(body), mutation.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The shared item could not be verified.");
        return JsonSerializer.Deserialize<T>(body, Wire) ?? throw new InvalidDataException("Missing shared item.");
    }

    public abstract Task<IReadOnlyList<MeshSyncChoice>> ListChoicesAsync(Guid peerDeviceId, CancellationToken cancellationToken);
    public abstract ValueTask<bool> IsAllowedAsync(Guid peerDeviceId, Guid resourceId, bool outbound, CancellationToken cancellationToken);
    public abstract Task<MeshSyncMutation?> CaptureAsync(Guid resourceId, CancellationToken cancellationToken);
    public abstract Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken);
    public virtual async Task<MeshResourceSnapshot?> GetCurrentAsync(string resourceType, Guid resourceId, CancellationToken cancellationToken)
    {
        if (resourceType != ResourceType) return null;
        var capture = await CaptureAsync(resourceId, cancellationToken).ConfigureAwait(false);
        return capture is null ? null : new(resourceId, resourceType, capture.Revision,
            capture.ContentHash, Guid.Empty, capture.CreatedAt);
    }
}
#endif
