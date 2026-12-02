namespace Haven.Application;

public sealed partial class WorkspaceTaskRunToolActionOwner
{
    // The catalogue flag is true only for this coordinator's actual native service.
    // A compatibility service or a different runtime cannot borrow another owner's
    // review metadata. All three fixed write definitions require their own native
    // capture implementation; discovery never rewrites PermissionMode.Ask.
    internal bool HasOriginalWorkspaceWriteReviewComposition(TaskExecutionCoordinator sameCoordinator,
        IWorkspaceToolService sameService) =>
        ReferenceEquals(_coordinator(), sameCoordinator) && ReferenceEquals(_service, sameService) &&
        _service is IWorkspaceOriginalWriteReviewProvider provider &&
        provider.SupportsOriginalWriteReview("write_file") &&
        provider.SupportsOriginalWriteReview("replace_in_file") &&
        provider.SupportsOriginalWriteReview("apply_change_set");
}
