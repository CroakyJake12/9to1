using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

public sealed partial class NativeFilesWorkspaceAuthority
{
    /// <summary>Observe the same original app-artifact workspace through the established
    /// nested callback custody. This does not use developer-project selections or grant access.</summary>
    public Task<NativeFilesWorkspace?> GetOriginalArtifactWorkspaceAsync(Guid? expectedStoreId,
        Action<Action> originalSource, Action<Task> retainOriginalTask,
        CancellationToken cancellationToken = default) =>
        GetOriginalCurrentWithinSourceAsync(expectedStoreId,
            FilesOriginalParentSourceCallbacks.Create(originalSource, retainOriginalTask), cancellationToken);

    /// <summary>App-neutral access to the SAME claimed Home/Files commit fence. The caller
    /// owns and joins the actual fence, including an acquired value followed by scope failure.
    /// This supplies neither a claim nor a separate approval or persistence authority.</summary>
    public ValueTask<HomeClaimedResourceCommitFence> CaptureOriginalArtifactCommitFenceAsync(
        NativeFilesWorkspace sameOriginal, HomeResourceOperationBroker sameBroker,
        HomeResourceExecutionCapability sameClaimedCapability, Func<bool> originalLifetime,
        Action<Action> originalSource, Action<Task> retainOriginalTask,
        Action<HomeClaimedResourceCommitFence> captureActualFence,
        CancellationToken cancellationToken = default) =>
        CaptureBrowserCommitFenceWithinOriginalSourceAsync(sameOriginal, sameBroker, sameClaimedCapability,
            originalLifetime, originalSource, retainOriginalTask, cancellationToken, captureActualFence);
}
