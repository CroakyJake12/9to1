using Haven.Desktop.Services;
using HavenOS.Apps.Dev.Autonomous;
using Phase = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePhase;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperSavedProjectsPage
{
    internal DeveloperWorkforceSession.Worktree? WorktreeTeam { get; set; }
    private const string TeamPrefix = "dev.workforce.";
    private bool _showExcerpts;

    private bool TeamAllowed(string action)
    {
        if (WorktreeTeam is not { } team || _operationLiveTestRoot != null) return false;
        if (action == "open") return !team.Busy && !_manualBusy && !_templateBusy && !_startFolderPicking;
        return _startSurface == "workforce" && (action == "excerpts" ? team.TaskState != null : team.Allows(action));
    }

    private bool TryReadTeam(string key, out object? value)
    {
        value = null;
        if (!key.StartsWith("Team", StringComparison.Ordinal)) return false;
        var team = WorktreeTeam;
        var task = team?.TaskState;
        var available = team != null && _operationLiveTestRoot == null;
        var active = available && _startSurface == "workforce";
        var idle = active && team?.Busy == false;
        var phase = task?.Phase;
        var remote = team?.Remote == true;
        value = key switch
        {
            "TeamAvailable" => available,
            "TeamCompactEntry" => available && !active && _startWidth <= 520,
            "TeamOpen" => active,
            "TeamHasSuggestion" => team?.Suggestion != null,
            "TeamCanAdopt" => TeamAllowed("adopt"),
            "TeamSuggestionTitle" => team?.Suggestion is { } source ? "Suggested by " + source.Assistant : "",
            "TeamSuggestion" => team?.Suggestion is { } handoff ? handoff.Report + "\n\n" + handoff.Brief : "",
            "TeamSuggestionPending" => task != null && team?.Suggestion != null,
            "TeamSetup" => active && task == null,
            "TeamRunning" => active && task != null,
            "TeamIdle" => idle,
            "TeamPath" => team?.Folder ?? "",
            "TeamFiles" => team?.Files ?? "",
            "TeamBrief" => team?.Brief ?? "",
            "TeamModels" => team?.Labels ?? ["Choose a model"],
            "TeamModel" => team?.Selected ?? 0,
            "TeamNotice" => team?.Status ?? "",
            "TeamShowNotice" => !string.IsNullOrWhiteSpace(team?.Status),
            "TeamCanInspect" => TeamAllowed("inspect"),
            "TeamCanSaveDraft" => TeamAllowed("draft"),
            "TeamOccupied" => idle && task == null && team?.Suggestion != null && !string.IsNullOrWhiteSpace(team.Brief),
            "TeamCanStart" => TeamAllowed("start"),
            "TeamCanApply" => TeamAllowed("apply"),
            "TeamCanDiagnose" => TeamAllowed("diagnose"),
            "TeamDiagnosisAction" => remote ? "Send diff and diagnostics to cloud" : "Diagnose failure",
            "TeamHasDiagnosis" => !string.IsNullOrWhiteSpace(task?.Diagnosis),
            "TeamDiagnosis" => task?.Diagnosis ?? "",
            "TeamCanBuild" => TeamAllowed("publish"),
            "TeamCanCheckpoint" => TeamAllowed("checkpoint"),
            "TeamCanPause" => TeamAllowed("pause"),
            "TeamCanStop" => TeamAllowed("stop"),
            "TeamCanArchive" => TeamAllowed("archive"),
            "TeamStartLabel" => phase == Phase.Built ? (remote ? "Review with cloud" : "Review diff") :
                phase == Phase.Plan ? (remote ? "Resume with cloud" : "Resume developer") :
                remote ? "Start with cloud" : "Start team",
            "TeamTitle" => task?.Brief ?? "",
            "TeamRepository" => task == null ? "" : $"{task.Tree.Branch}  ·  {task.Tree.Commit[..12]}  ·  {task.Tree.Parts.Length} selected {(task.Tree.Parts.Length == 1 ? "file" : "files")}\n{task.Tree.Root}",
            "TeamDestination" => team?.Destination ?? "",
            "TeamDisclosure" => phase == Phase.Built
                ? remote ? "Review sends the brief, plan and displayed diff to this provider. Charges may apply."
                         : "The reviewer receives the plan, build result and diff."
                : remote ? "The coordinator and developer receive the brief and listed excerpts. The developer also receives the plan. Charges may apply."
                         : "The team works on this device. Changes wait for your review.",
            "TeamShowDisclosure" => phase is Phase.Scope or Phase.Plan or Phase.Built,
            "TeamPhase" => phase switch
            {
                Phase.Scope => "1  /  Review scope",
                Phase.Plan => "2  /  Developer",
                Phase.Proposal => "3  /  Review changes",
                Phase.Applied => "4  /  Guarded build",
                Phase.Built => "5  /  Review diff",
                Phase.Reviewed => "6  /  Decision",
                Phase.Checkpoint => "Ready for human review",
                _ => ""
            },
            "TeamPlan" => task?.Plan ?? "",
            "TeamHasPlan" => !string.IsNullOrEmpty(task?.Plan),
            "TeamHasChanges" => task?.Changes.Length > 0,
            "TeamChangeHeading" => phase == Phase.Proposal ? "Proposed replacements" : "Working diff",
            "TeamDiff" => task == null ? "" : phase == Phase.Proposal ? task.Tree.Review(task.Changes) : task.Diff,
            "TeamMethod" => task?.ToolCall == true ? "Developer  ·  propose_source_edits" : "Developer  ·  structured proposal",
            "TeamHasBuild" => task?.Build != null,
            "TeamBuild" => task?.Build == null ? "" : $"{task.Build.Summary}\n{task.Build.Folder}",
            "TeamHasReview" => !string.IsNullOrEmpty(task?.Review),
            "TeamReview" => task?.Review ?? "",
            "TeamHasPatch" => phase == Phase.Checkpoint,
            "TeamPatch" => task?.Patch ?? "",
            "TeamExcerpts" => _showExcerpts ? task?.SourceSummary() ?? "" : "",
            "TeamShowExcerpts" => _showExcerpts,
            "TeamExpandLabel" => _showExcerpts ? "Hide source" : "Show source",
            _ => null
        };
        return value != null;
    }

    private bool SetTeamField(string key, object? value)
    {
        if (WorktreeTeam is not { Busy: false, TaskState: null } team || _startSurface != "workforce" || !IsCurrent(_generation))
            return false;
        if (key == "TeamModel" ? value is not int : value is not string) return false;
        var generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            lock (_gate)
            {
                if (key == "TeamModel") team.Selected = (int)value!;
                else if (key == "TeamPath") team.Folder = (string)value!;
                else if (key == "TeamFiles") team.Files = (string)value!;
                else team.Brief = (string)value!;
            }
            NotifyOriginal(original);
        });
        return true;
    }

    private ValueTask DispatchTeamAsync(string action, CancellationToken caller)
    {
        var team = WorktreeTeam!;
        var generation = _generation;
        if (action is "pause" or "stop" or "excerpts")
        {
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                if (action == "excerpts") _showExcerpts = !_showExcerpts;
                else team.Interrupt(action);
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _connectionLifetime, _windowLifetime);
            original.DemandPublication();
            if (action == "open")
            {
                await PublishAsync(original, () =>
                {
                    if (team.TaskState == null && _startSurface == "open") team.Folder = _manualFolderPath;
                    _startSurface = "workforce";
                    _setupNavigationRevision++;
                    _showExcerpts = false;
                });
            }
            if (action == "inspect") _showExcerpts = true;
            else if (action is "start" or "archive") _showExcerpts = false;
            await original.AwaitAsync(InvokeOriginalSource(() => team.DispatchAsync(action == "open" ? "refresh" : action,
                () => PublishAsync(original, () => { }), linked.Token)));
        }));
    }
}
