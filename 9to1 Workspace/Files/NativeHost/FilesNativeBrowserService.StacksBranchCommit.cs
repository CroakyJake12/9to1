using Haven.Application;
using HavenOS.Files;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    /// <summary>Actual original Files registration and claimed Home operation held together.
    /// Validation uses only these held authorities; it does not reopen a path, rebind a provider,
    /// re-enter Home or return a generic write token.</summary>
    public sealed class OriginalStacksBranchCommitLease : IAsyncDisposable
    {
        private readonly HomeClaimedResourceCommitFence _home;
        private readonly FilesWorkspaceDirectoryResolver.FilesOriginalBindingCommitLease _mapping;
        private readonly Func<bool> _originalCurrent;
        private int _closed;
        internal OriginalStacksBranchCommitLease(HomeClaimedResourceCommitFence home,
            FilesWorkspaceDirectoryResolver.FilesOriginalBindingCommitLease mapping, Func<bool> originalCurrent)
        { _home = home; _mapping = mapping; _originalCurrent = originalCurrent; }

        public async ValueTask<bool> IsCurrentAsync(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return Volatile.Read(ref _closed) == 0 && _mapping.IsHeld && _originalCurrent() &&
                await _home.ValidateAsync(token).ConfigureAwait(false) &&
                Volatile.Read(ref _closed) == 0 && _mapping.IsHeld && _originalCurrent();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { await _mapping.DisposeAsync().ConfigureAwait(false); }
            finally { await _home.DisposeAsync().ConfigureAwait(false); }
        }
    }

    /// <summary>Retain the actual unchanged profile and direct original Files Stacks registration
    /// for an independently claimed exact Branch Save. The expected directory only compares the
    /// existing owner's path; it cannot select a replacement folder.</summary>
    public async Task<OriginalStacksBranchCommitLease> CaptureClaimedOriginalStacksBranchCommitAsync(
        FilesNativeBrowserPage page, HostedItemMetadata row, AuthenticatedResourceActor actor,
        IOriginalCanonicalWriteContext originalWrite, string expectedDirectory, HomeResourceOperationBroker broker,
        HomeResourceExecutionCapability claimed, Func<bool> originalWindowCurrent, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(originalWindowCurrent);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedDirectory);
        if (!_originalPages.TryGetValue(page, out var original) ||
            !Guid.TryParse(actor.ProfileId, out var profile) || profile == Guid.Empty ||
            claimed.TargetAppId != "files" || claimed.ActionId != StacksBranchWriteAction ||
            !claimed.Scopes.SequenceEqual([originalWrite.OriginalScope]) ||
            originalWrite.OriginalScope.Id != row.Id.ToString() ||
            originalWrite.OriginalScope.Revision != row.CurrentRevisionId?.ToString() ||
            broker.CaptureClaimedAttestation(claimed) is null)
            throw new UnauthorizedAccessException("The original claimed Stacks branch write is unavailable.");

        bool Current() => originalWindowCurrent() && HasOriginalStacksSelection(page, row, actor, directChildOnly: true);
        async ValueTask DemandOriginalWrite(CancellationToken ct)
        {
            if (!Current() || !resources.IsOriginalWriteContextForActor(actor, originalWrite, StacksBranchWriteAction, claimed.Scopes) ||
                await resources.AuthorizeOriginalWriteForActorAsync(actor, originalWrite, StacksBranchWriteAction, claimed.Scopes, ct)
                    .ConfigureAwait(false) != actor)
                throw new UnauthorizedAccessException("The actual original Files Stacks branch write changed.");
        }

        await DemandOriginalWrite(token).ConfigureAwait(false);
        var workspace = original.Workspace;
        var registration = await workspace.Directories.ResolveOriginalRegisteredFolderAsync(profile,
            "stacks.project." + row.Id.Value.ToString("N"), row.Id, workspace.Provider, page.StoreID,
            true, DemandOriginalWrite, token).ConfigureAwait(false);
        if (!registration.IsSuccess || registration.Value is not { } binding || binding.FolderId != row.Id ||
            binding.ProfileId != profile || binding.LocationId != row.LocationId ||
            !StringComparer.Ordinal.Equals(binding.DirectoryPath, expectedDirectory))
            throw new UnauthorizedAccessException("The actual original mapped Stacks folder changed.");
        await DemandOriginalWrite(token).ConfigureAwait(false);

        var fence = await workspaces.CaptureBrowserCommitFenceAsync(workspace, broker, claimed, Current, token)
            .ConfigureAwait(false);
        FilesWorkspaceDirectoryResolver.FilesOriginalBindingCommitLease? mapping = null;
        var transferred = false;
        try
        {
            mapping = await workspace.Directories.AcquireOriginalBindingCommitLeaseAsync(binding, workspace.Provider, token)
                .ConfigureAwait(false);
            if (mapping is null || !mapping.IsHeld || !Current() || !await fence.ValidateAsync(token).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The original Files/Home branch commit fence changed.");
            var held = new OriginalStacksBranchCommitLease(fence, mapping, Current);
            transferred = true;
            return held;
        }
        finally
        {
            if (!transferred)
            {
                try { if (mapping is not null) await mapping.DisposeAsync().ConfigureAwait(false); }
                finally { await fence.DisposeAsync().ConfigureAwait(false); }
            }
        }
    }
}
