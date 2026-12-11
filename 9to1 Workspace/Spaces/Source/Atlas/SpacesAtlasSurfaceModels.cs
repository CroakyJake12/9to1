using HavenOS.Apps.Spaces.Tasks;

namespace HavenOS.Apps.Spaces.Atlas;

// SpacesAssumptionStatus/SpacesAssumptionRecord intentionally omitted:
// the canonical Assumptions Bank is the per-task tab in SpaceTaskWidget
// (SpaceTaskWidgetPage.Assumptions.cs), not this Atlas projection layer.

public sealed record SpacesSubagentSummary(
    string Id,
    string Name,
    string Responsibility,
    string ScopeSummary,
    string OutputSummary,
    string State,
    bool CanStop);

public sealed record SpacesSubagentsState(
    string Title,
    string Summary,
    IReadOnlyList<SpacesSubagentSummary> Items);

public sealed record SpacesSubagentActivityEvent(
    string Id,
    string Summary,
    string Timestamp);

public sealed record SpacesSubagentDetailState(
    string Id,
    string Name,
    string State,
    string Brief,
    string GrantedInputs,
    string AllowedOutputs,
    string BudgetSummary,
    bool CanStop,
    bool CanRetry,
    IReadOnlyList<SpacesSubagentActivityEvent> Events);

public sealed record SpacesWorkLogEntry(
    string Id,
    string Title,
    string Meta,
    string Status);

public sealed record SpacesGeneratedFileReceipt(
    string Id,
    string Title,
    string Meta,
    bool IsExportedFile,
    bool CanOpen,
    bool CanDownload);

public sealed record SpacesExportFailureRecord(
    string ArtifactId,
    string Title,
    string Format,
    string TargetPath,
    int SourceRevision,
    string ErrorMessage,
    bool NativeArtifactPreserved,
    bool CanRetry,
    bool CanSaveCopy,
    bool CanOpenNative);

public sealed record SpacesLiveArtifactElement(
    string Id,
    string Label,
    string Detail);

public sealed record SpacesLiveArtifactWorkingState(
    string ArtifactId,
    string Title,
    string StatusSummary,
    string ActiveCursorSummary,
    bool CanSteer,
    bool CanOpen,
    IReadOnlyList<SpacesLiveArtifactElement> Items);

public static class SpacesAtlasProjections
{
    public static SpacesSubagentsState FromTasksThread(TasksThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        var items = thread.Jobs.Select(job =>
        {
            var observedOutputs = job.Outputs.Count(o => o.Observed);
            var scope = thread.ProjectContext.WorkspaceAccepted && !string.IsNullOrWhiteSpace(thread.ProjectContext.WorkspaceRoot)
                ? $"Scope: {thread.ProjectContext.Name} (delegated intersection)"
                : $"Scope: {thread.ProjectContext.Name}";
            var output = observedOutputs > 0
                ? $"{observedOutputs} verified output(s)"
                : string.IsNullOrWhiteSpace(job.ProgressLabel) ? "Awaiting observed output" : job.ProgressLabel;
            var canStop = job.State is TasksAgentJobState.Queued or TasksAgentJobState.Running or TasksAgentJobState.WaitingForApproval;
            return new SpacesSubagentSummary(
                job.Id.ToString("D"),
                job.AgentName,
                job.Instruction,
                scope,
                output,
                job.State.ToString(),
                canStop);
        }).ToArray();

        var active = items.Count(i => i.CanStop);
        return new SpacesSubagentsState(
            thread.Title,
            $"{active} active · {items.Length} total subagent run(s)",
            items);
    }

    public static IReadOnlyList<SpacesGeneratedFileReceipt> FromObservedOutputs(IReadOnlyList<TasksJobOutput> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        // Atlas invariant: only durable outputs with Observed == true are presented as ready receipts.
        return outputs
            .Where(o => o.Observed && (o.Kind == TasksOutputKind.File || o.Kind == TasksOutputKind.Artifact))
            .Select(o =>
            {
                var isExport = o.Kind == TasksOutputKind.File;
                var kindLabel = isExport ? "Exported file" : "Editable native artifact";
                var meta = string.IsNullOrWhiteSpace(o.ResourceReference)
                    ? $"{kindLabel} · Verified receipt"
                    : $"{kindLabel} · {o.ResourceReference} · Verified receipt";
                return new SpacesGeneratedFileReceipt(
                    o.Id.ToString("D"),
                    o.Title,
                    meta,
                    isExport,
                    CanOpen: !string.IsNullOrWhiteSpace(o.ResourceReference),
                    CanDownload: isExport && !string.IsNullOrWhiteSpace(o.ResourceReference));
            })
            .ToArray();
    }
}
