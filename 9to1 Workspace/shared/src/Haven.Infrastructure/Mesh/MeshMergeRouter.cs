using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Only an exact, unambiguous feature registration can own a wire resource type.</summary>
public sealed class MeshMergeRouter : IMeshResourceMergeService, IMeshResourceStateCapture, IMeshScopedResourceRouter
{
    private readonly IReadOnlyDictionary<string, IMeshResourceMergeOwner> _owners;
    public IReadOnlyList<IMeshScopedResourceOwner> ScopedOwners { get; }

    public MeshMergeRouter(IMeshResourceMergeService journal, IReadOnlyList<IMeshResourceMergeOwner> owners)
    {
        // Preserve the composition contract. The local bookkeeping journal has no wire authority.
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(owners);
        _owners = owners.ToDictionary(owner => owner.ResourceType, StringComparer.Ordinal);
        ScopedOwners = owners.OfType<IMeshScopedResourceOwner>().ToArray();
    }

    public Task<MeshResourceSnapshot?> GetCurrentAsync(string resourceType, Guid resourceId, CancellationToken cancellationToken) =>
        _owners.TryGetValue(resourceType, out var owner) && owner is not IMeshScopedResourceOwner
            ? owner.GetCurrentAsync(resourceType, resourceId, cancellationToken)
            : Task.FromResult<MeshResourceSnapshot?>(null);

    public Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken) =>
        _owners.TryGetValue(mutation.ResourceType, out var owner) && owner is not IMeshScopedResourceOwner
            ? owner.TryApplyAsync(mutation, cancellationToken)
            : Task.FromResult(false);

    // Legacy untyped callers cannot select an owner by probing every feature for the same GUID.
    public Task<MeshSyncMutation?> CaptureAsync(Guid resourceId, CancellationToken cancellationToken) =>
        _owners.Count == 1 && _owners.Values.Single() is IMeshResourceStateCapture capture && capture is not IMeshScopedResourceOwner
            ? capture.CaptureAsync(resourceId, cancellationToken)
            : Task.FromResult<MeshSyncMutation?>(null);
}
