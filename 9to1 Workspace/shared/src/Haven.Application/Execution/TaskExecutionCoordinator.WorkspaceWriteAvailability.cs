namespace Haven.Application;

public sealed partial class TaskExecutionCoordinator
{
    /// <summary>Pure composition discovery for the original Chat tool catalogue.
    /// This does not admit a Task, actor, model, command, file read or write. The
    /// registered owner must still prepare and review each actual action separately.</summary>
    public bool HasOriginalWorkspaceWriteReviewComposition(ITaskRunToolActionOwner sameOwner,
        IWorkspaceToolService sameService)
    {
        if (HasSealedOriginalProcessProducerAdmission || !ReferenceEquals(_toolActionOwner, sameOwner) ||
            sameOwner is not ITaskRunWorkspaceWriteReviewSource) return false;
        return sameOwner switch
        {
            WorkspaceTaskRunToolActionOwner workspace => workspace.HasOriginalWorkspaceWriteReviewComposition(this, sameService),
            CanonicalWorkspaceCloudflareToolActionOwner composite => composite.HasOriginalWorkspaceWriteReviewComposition(this, sameService),
            _ => false
        };
    }
}
