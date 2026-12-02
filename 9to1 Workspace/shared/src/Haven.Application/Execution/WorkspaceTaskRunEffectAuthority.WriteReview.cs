using System.Security.Cryptography;
using System.Text;
using Haven.Core;

namespace Haven.Application;

public sealed partial class WorkspaceTaskRunEffectAuthority
{
    internal sealed partial class Fence
    {
        private bool _writeReviewRequired;
        private WorkspaceOriginalWriteReviewCapture? _approvedWriteCapture;
        private string? _approvedWriteScope;
        internal bool RequiresOriginalWriteReview { get { lock (_sync) return _writeReviewRequired; } }
        internal void RequireOriginalWriteReview()
        {
            lock (_sync)
            {
                if (OriginalCall.Name is not ("write_file" or "replace_in_file" or "apply_change_set"))
                    throw new UnauthorizedAccessException("Only the native workspace writer can request a file-change review.");
                _writeReviewRequired = true;
            }
        }

        internal void ApproveOriginalWrite(WorkspaceOriginalWriteReviewCapture capture)
        {
            ArgumentNullException.ThrowIfNull(capture);
            lock (_sync)
            {
                DemandOriginalAction();
                if (!_writeReviewRequired || _approvedWriteCapture is not null || capture.Files.Count == 0)
                    throw new UnauthorizedAccessException("The exact pending original write can be approved only once.");
                if (issuer._policy.Evaluate(scope, risk, requires, "Original reviewed capability admission").Kind == PermissionDecisionKind.Denied)
                    throw new UnauthorizedAccessException("The original capability is explicitly denied.");
                var attempt = OriginalAttempt ?? throw new UnauthorizedAccessException("An actual task attempt is required.");
                // A private, one-preparation key in the SAME central engine. Never grant
                // the capability, workspace, task or run as a reusable permission scope.
                var identity = string.Join("\n", new[] { attempt.Snapshot.TaskId.ToString("D"), attempt.Snapshot.ExecutionId.ToString("D"),
                    attempt.AttemptId.ToString("D"), ActionId.ToString("D"), attempt.Lease.Owner.ActorId,
                    attempt.Lease.Owner.AuthenticationRevision, WorkspaceToolOriginalDigest.Call(OriginalCall),
                    capture.ManifestSha256, Guid.NewGuid().ToString("D") });
                var exactScope = "task-workspace-write:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                issuer._policy.Grant(exactScope);
                _approvedWriteScope = exactScope;
                _approvedWriteCapture = capture;
            }
        }

        private void DemandOriginalReviewedWrite(string actualRoot, WorkspaceToolEffectKind kind, string target, string sha)
        {
            if (!_writeReviewRequired) return;
            if (_approvedWriteCapture is not { } approved || _approvedWriteScope is null ||
                kind != WorkspaceToolEffectKind.AtomicWrite || actualRoot != CanonicalWorkspaceRoot)
                throw new UnauthorizedAccessException("This original file change has no exact approved native effect.");
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var file = approved.Files.SingleOrDefault(value =>
                string.Equals(Path.GetFullPath(Path.Combine(CanonicalWorkspaceRoot, value.RelativePath)), target, comparison));
            if (file is null || !string.Equals(file.AfterSha256, sha, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("The final native path or replacement bytes differ from the approved file change.");
        }
    }
}
