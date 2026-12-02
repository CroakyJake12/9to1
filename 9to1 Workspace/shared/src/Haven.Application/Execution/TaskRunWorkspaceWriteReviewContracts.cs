using Haven.Core;

namespace Haven.Application;

/// <summary>Exact UTF-8 file observations from one retained native invocation.
/// A missing target has a null BeforeSha256; its existence is not interchangeable
/// with an existing empty file. AfterSha256 covers the actual UTF-8-without-BOM
/// replacement accepted by the current workspace writer.</summary>
public sealed record WorkspaceOriginalWriteFileReview(
    string RelativePath, bool Existed, string? BeforeSha256, long BeforeBytes,
    string BeforeText, bool BeforeHasUtf8Bom, string AfterSha256, long AfterBytes, string AfterText);

/// <summary>Display data alone is no authority. The producing invocation must
/// recognize this exact object and revalidate it before approval and mutation.</summary>
public sealed record WorkspaceOriginalWriteReviewCapture(
    IReadOnlyList<WorkspaceOriginalWriteFileReview> Files, string ManifestSha256);

public interface IWorkspaceOriginalWriteReviewProvider : IWorkspaceOriginalInvocationSource
{
    bool SupportsOriginalWriteReview(string toolName);
}

public interface IWorkspaceOriginalWriteReviewSource : IWorkspaceOriginalInvocation
{
    Task<WorkspaceOriginalWriteReviewCapture> CaptureOriginalWriteReviewAsync(CancellationToken cancellationToken);
    bool IsIssuedOriginalWriteReview(WorkspaceOriginalWriteReviewCapture capture);
    Task RevalidateOriginalWriteReviewAsync(WorkspaceOriginalWriteReviewCapture capture, CancellationToken cancellationToken);
}

public enum TaskRunWorkspaceWriteReviewState { Pending, Approved, Denied, Retired }

/// <summary>An opaque view issued by the SAME workspace action owner. IDs, copies,
/// source text and digests do not create a permission or a replacement action.</summary>
public sealed class TaskRunWorkspaceWriteReview
{
    internal ITaskRunWorkspaceWriteReviewSource Issuer { get; }
    internal object Original { get; }
    public Guid RequestId { get; }
    public ProviderExecutionContext CanonicalTaskContext { get; }
    public TaskExecutionOwnerBinding Owner { get; }
    public Guid ActionId { get; }
    public string ToolName { get; }
    public string CanonicalWorkspaceRoot { get; }
    public string OriginalCallSha256 { get; }
    public string SourceManifestSha256 { get; }
    public IReadOnlyList<WorkspaceOriginalWriteFileReview> Files { get; }
    public TaskRunWorkspaceWriteReviewState State { get; }
    public bool CanRespond => State == TaskRunWorkspaceWriteReviewState.Pending;

    internal TaskRunWorkspaceWriteReview(ITaskRunWorkspaceWriteReviewSource issuer, object original,
        Guid requestId, TaskExecutionSnapshot current, Guid attemptId, Guid actionId,
        string toolName, string root, string callSha256, WorkspaceOriginalWriteReviewCapture capture,
        TaskRunWorkspaceWriteReviewState state)
    {
        Issuer = issuer; Original = original; RequestId = requestId;
        CanonicalTaskContext = new(current.TaskId, current.ContextId, current.ExecutionId, attemptId, current.PersistenceRevision);
        Owner = current.OwnerBinding ?? throw new InvalidOperationException("An actual Task owner is required.");
        ActionId = actionId; ToolName = toolName; CanonicalWorkspaceRoot = root;
        OriginalCallSha256 = callSha256; SourceManifestSha256 = capture.ManifestSha256;
        Files = Array.AsReadOnly(capture.Files.ToArray()); State = state;
    }
}

/// <summary>Approved resumes only the already-waiting original preparation. It
/// does not mean the write executed or committed. Denied/Retired permit no effect.</summary>
public sealed record TaskRunWorkspaceWriteDecision(
    Guid RequestId, ProviderExecutionContext CanonicalTaskContext, Guid ActionId,
    TaskRunWorkspaceWriteReviewState State);

/// <summary>Available on the actual registered workspace owner, including its
/// canonical composite forwarder. Observation/response never selects a new owner.</summary>
public interface ITaskRunWorkspaceWriteReviewSource
{
    Task<TaskRunWorkspaceWriteReview?> ReadOriginalWorkspaceWriteReviewAsync(
        TaskExecutionSnapshot current, CancellationToken cancellationToken);
    Task<TaskRunWorkspaceWriteDecision> RespondOriginalWorkspaceWriteReviewAsync(
        TaskRunWorkspaceWriteReview reviewed, bool approve, CancellationToken cancellationToken);
    bool IsIssuedOriginalWorkspaceWriteReview(TaskRunWorkspaceWriteReview reviewed);
}

/// <summary>Invalidation only; fresh authorized source reads supply the actual
/// request. This hint contains no grant, file content or replacement Task identity.</summary>
public sealed record TaskRunWorkspaceWriteReviewInvalidation(Guid TaskId, Guid ExecutionId, Guid RequestId);
