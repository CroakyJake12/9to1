using Avalonia.Controls;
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
        if (WorktreeTeam is not { } team || _operationLiveTestRoot != null || _startFolderPicking) return false;
        if (action is "open" or "use-folder") return !team.Busy && !_manualBusy && !_templateBusy &&
            (action == "open" || _startSurface == "open");
        if (_startSurface != "workforce") return false;
        if (action == "excerpts") return team.TaskState != null;
        if (team is { Busy: false, Loaded: true, TaskState: null })
        {
            if (_lineRow != null) return action is "use-lines" or "whole-file" or "cancel-lines";
            if (action == "folder") return TopLevel.GetTopLevel(this)?.StorageProvider.CanPickFolder == true;
            if (action == "add") return Path.IsPathFullyQualified(team.Folder.Trim()) &&
                TopLevel.GetTopLevel(this)?.StorageProvider.CanOpen == true;
            if (action is "paths" or "lines" or "remove") return true;
        }
        return team.Allows(action);
    }

    private bool TryReadTeam(string key, out object? value)
    {
        value = null;
        if (!key.StartsWith("Team", StringComparison.Ordinal)) return false;
        var team = WorktreeTeam;
        var task = team?.TaskState;
        var available = team != null && _operationLiveTestRoot == null;
        var active = available && _startSurface == "workforce";
        var idle = active && team?.Busy == false && !_startFolderPicking;
        var folder = team?.Folder.Trim() ?? "";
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
            "TeamIdle" => idle && _lineRow == null,
            "TeamFolderLabel" => folder.Length == 0 ? "Choose folder…" : "Change folder…",
            "TeamFolderHint" => folder.Length == 0 ? "Choose a clean, linked Git worktree on a feature branch." : folder,
            "TeamFileLimit" => $"Add up to {DeveloperWorkforceWorktree.FileLimit} C# or CUI files. Use Lines for files over {DeveloperWorkforceWorktree.LineLimit} lines.",
            "TeamNeedsFiles" => folder.Length != 0 && string.IsNullOrWhiteSpace(team?.Files),
            "TeamCanPickFolder" => TeamAllowed("folder"),
            "TeamCanAddFiles" => TeamAllowed("add"),
            "TeamPathAction" => _editPaths ? "Done" : "Edit paths",
            "TeamManual" => _editPaths,
            "TeamShowList" => !_editPaths && _lineRow == null,
            "TeamSources" => active && task == null && team != null && !_editPaths && _lineRow == null ? SourceList(team) : Array.Empty<SourceRow>(),
            "TeamEditingLines" => _lineRow != null,
            "TeamLineFile" => _lineRow?.Choice?.File ?? "",
            "TeamFirstLine" => _firstLine,
            "TeamLastLine" => _lastLine,
            "TeamCanRevise" => TeamAllowed("revise"),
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
        if (WorktreeTeam is not { Busy: false, TaskState: null } team || _startSurface != "workforce" ||
            _startFolderPicking || !IsCurrent(_generation)) return false;
        if ((key is "TeamFirstLine" or "TeamLastLine") && _lineRow == null) return false;
        if (key == "TeamModel" ? value is not int : value is not string) return false;
        var generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            lock (_gate)
            {
                team.DraftFeedback("");
                if (key == "TeamFirstLine") _firstLine = (string)value!;
                else if (key == "TeamLastLine") _lastLine = (string)value!;
                else if (key == "TeamModel") team.Selected = (int)value!;
                else if (key == "TeamPath") team.Folder = (string)value!;
                else if (key == "TeamFiles") team.Files = (string)value!;
                else team.Brief = (string)value!;
            }
            NotifyOriginal(original);
        });
        return true;
    }

    private ValueTask DispatchTeamAsync(string action, object? parameter, CancellationToken caller)
    {
        var team = WorktreeTeam!;
        if (action is "folder" or "add") return BrowseStartFolderAsync(caller, action);
        var generation = _generation;
        if (action is "pause" or "stop" or "excerpts" or "paths" or "remove" or "lines" or "cancel-lines" or "use-lines" or "whole-file")
        {
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                if (action == "excerpts") _showExcerpts = !_showExcerpts;
                else if (action is "pause" or "stop") team.Interrupt(action);
                else { lock (_gate) UpdateSource(team, action, parameter as string); }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _connectionLifetime, _windowLifetime);
            original.DemandPublication();
            bool entering = action is "open" or "use-folder";
            var selectedFolder = action == "use-folder" ? _manualFolderPath.Trim() : null;
            if (entering)
            {
                await PublishAsync(original, () =>
                {
                    _editPaths = false;
                    _lineRow = null;
                    _startSurface = "workforce";
                    _setupNavigationRevision++;
                    _showExcerpts = false;
                });
            }
            if (action == "inspect") _showExcerpts = true;
            else if (action is "start" or "archive" or "revise") { _showExcerpts = false; _editPaths = false; }
            await original.AwaitAsync(InvokeOriginalSource(() => team.DispatchAsync(entering ? "refresh" : action,
                () => PublishAsync(original, () =>
                {
                    if (team.Busy || !(entering || action == "refresh")) return;
                    if (team.TaskState is { Phase: Phase.Scope, Attempts: 0 }) _showExcerpts = true;
                    if (team.TaskState == null && DeveloperWorkforceWorktree.SourceRows(team.Files).Length > DeveloperWorkforceWorktree.FileLimit)
                    {
                        _editPaths = true;
                        team.DraftFeedback($"Keep up to {DeveloperWorkforceWorktree.FileLimit} files, one per line.");
                    }
                }), linked.Token, selectedFolder)));
        }));
    }
}
