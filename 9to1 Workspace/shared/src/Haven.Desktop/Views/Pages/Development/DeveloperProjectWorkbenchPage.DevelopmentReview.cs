using System.Globalization;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Workbench presentation of the canonical development review and verification
/// workspace. Changed files, diffs, open-file navigation, actual run/test output,
/// separate proposed/saved/commit/deployed states, conflict review, check result
/// summaries and persistence are owned by the shared IDevelopmentReviewService;
/// this page owns only input drafts and presentation bindings.</summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record DevReviewFileItem(
        string FileId,
        string Path,
        string StateBadge,
        string StateLine,
        bool Selected,
        string AccessibleName)
    {
        public string OpenFileAccessibleName => "Open file at affected location: " + Path;
    }

    private sealed record DevReviewConflictActionItem(
        string Resolution,
        string Label,
        bool Enabled,
        string AccessibleName);

    private V10DevelopmentReviewService? _devReviewService;
    private bool _devReviewServiceResolved;
    private DevelopmentWorkspaceView? _devReviewWorkspace;
    private DevelopmentConflictView? _devReviewConflict;
    private DevelopmentResultSummaryView? _devReviewSummary;
    private bool _devReviewPanelOpen;
    private bool _devReviewBusy;
    private string _devReviewStatus = "Open the review workspace to list changed files beside the conversation.";
    private string _devReviewProposePath = string.Empty;
    private string _devReviewChangeKind = "modified";
    private string _devReviewDiff = string.Empty;
    private string _devReviewAffectedLocation = string.Empty;
    private string _devReviewProposedContent = string.Empty;
    private string _devReviewCommitId = string.Empty;
    private string _devReviewVersion = string.Empty;
    private string _devReviewCommand = string.Empty;
    private string _devReviewActualOutput = string.Empty;
    private string _devReviewExitCode = "0";
    private string _devReviewConflictContribution = string.Empty;
    private string _devReviewConflictAuthor = string.Empty;
    private string _devReviewConflictContent = string.Empty;
    private string _devReviewCheckId = string.Empty;
    private string _devReviewCheckName = string.Empty;
    private string _devReviewCheckOutcome = "passed";
    private string _devReviewCheckOutput = string.Empty;
    private string _devReviewCheckLink = string.Empty;
    private string _devReviewCheckReason = string.Empty;

    private V10DevelopmentReviewService? ResolveDevReviewService()
    {
        if (_devReviewServiceResolved) return _devReviewService;
        _devReviewServiceResolved = true;
        _devReviewService = global::Haven.Desktop.App.Services?.GetService(typeof(V10DevelopmentReviewService))
            as V10DevelopmentReviewService;
        return _devReviewService;
    }

    private string DevReviewContextId() => "devctx-" + _project.Reference.ProjectId.ToString("N");

    private bool CanOpenDevReview()
    {
        lock (_gate) return !_devReviewBusy && ResolveDevReviewService() is not null;
    }

    private bool CanProposeDevReview()
    {
        lock (_gate)
            return !_devReviewBusy && ResolveDevReviewService() is not null &&
                !string.IsNullOrWhiteSpace(_devReviewProposePath) && !string.IsNullOrWhiteSpace(_devReviewDiff);
    }

    private bool CanChangeSelectedDevReviewFile()
    {
        lock (_gate) return !_devReviewBusy && ResolveDevReviewService() is not null &&
            _devReviewWorkspace?.SelectedFileId is not null;
    }

    private bool CanCommitDevReview() => CanChangeSelectedDevReviewFile() &&
        !string.IsNullOrWhiteSpace(_devReviewCommitId);

    private bool CanDeployDevReview() => CanChangeSelectedDevReviewFile() &&
        !string.IsNullOrWhiteSpace(_devReviewVersion);

    private bool CanRecordDevReviewControl() => !_devReviewBusy && ResolveDevReviewService() is not null &&
        !string.IsNullOrWhiteSpace(_devReviewActualOutput) &&
        int.TryParse(_devReviewExitCode, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    private bool CanOpenDevReviewConflict()
    {
        lock (_gate)
            return !_devReviewBusy && ResolveDevReviewService() is not null &&
                _devReviewWorkspace?.SelectedFileId is not null &&
                !string.IsNullOrWhiteSpace(_devReviewConflictContribution) &&
                !string.IsNullOrWhiteSpace(_devReviewConflictContent);
    }

    private bool CanRecordDevReviewCheck()
    {
        lock (_gate)
            return !_devReviewBusy && ResolveDevReviewService() is not null &&
                !string.IsNullOrWhiteSpace(_devReviewCheckId) && !string.IsNullOrWhiteSpace(_devReviewCheckName) &&
                !string.IsNullOrWhiteSpace(_devReviewCheckOutcome);
    }

    private bool TryGetDevelopmentReviewValue(string path, out object? value)
    {
        if (!path.StartsWith("DevReview", StringComparison.Ordinal) &&
            !path.StartsWith("CanDevReview", StringComparison.Ordinal) &&
            !path.StartsWith("ShowDevReview", StringComparison.Ordinal))
        {
            value = null;
            return false;
        }
        lock (_gate)
        {
            var workspace = _devReviewWorkspace;
            var selected = workspace is null || workspace.SelectedFileId is null ? null :
                workspace.ChangedFiles.FirstOrDefault(file => file.FileId == workspace.SelectedFileId);
            var conflict = _devReviewConflict;
            var summary = _devReviewSummary;
            value = path switch
            {
                "DevReviewAvailable" => ResolveDevReviewService() is not null,
                "DevReviewPanelOpen" => _devReviewPanelOpen,
                "DevReviewStatus" => _devReviewStatus,
                "DevReviewWorkspaceOpen" => workspace is not null,
                "DevReviewProposePath" => _devReviewProposePath,
                "DevReviewChangeKind" => _devReviewChangeKind,
                "DevReviewDiff" => _devReviewDiff,
                "DevReviewAffectedLocation" => _devReviewAffectedLocation,
                "DevReviewProposedContent" => _devReviewProposedContent,
                "DevReviewCommitId" => _devReviewCommitId,
                "DevReviewVersion" => _devReviewVersion,
                "DevReviewCommand" => _devReviewCommand,
                "DevReviewActualOutput" => _devReviewActualOutput,
                "DevReviewExitCode" => _devReviewExitCode,
                "DevReviewConflictContribution" => _devReviewConflictContribution,
                "DevReviewConflictAuthor" => _devReviewConflictAuthor,
                "DevReviewConflictContent" => _devReviewConflictContent,
                "DevReviewCheckId" => _devReviewCheckId,
                "DevReviewCheckName" => _devReviewCheckName,
                "DevReviewCheckOutcome" => _devReviewCheckOutcome,
                "DevReviewCheckOutput" => _devReviewCheckOutput,
                "DevReviewCheckLink" => _devReviewCheckLink,
                "DevReviewCheckReason" => _devReviewCheckReason,
                "CanDevReviewOpen" => CanOpenDevReview(),
                "CanDevReviewPropose" => CanProposeDevReview(),
                "CanDevReviewSave" => CanChangeSelectedDevReviewFile(),
                "CanDevReviewCommit" => CanCommitDevReview(),
                "CanDevReviewDeploy" => CanDeployDevReview(),
                "CanDevReviewRecordRun" or "CanDevReviewRecordTest" => CanRecordDevReviewControl(),
                "CanDevReviewOpenConflict" => CanOpenDevReviewConflict(),
                "CanDevReviewRecordCheck" => CanRecordDevReviewCheck(),
                "CanDevReviewLoadSummary" => !_devReviewBusy && ResolveDevReviewService() is not null && workspace is not null,
                "ShowDevReviewChangedFiles" => workspace is { ChangedFiles.Count: > 0 },
                "DevReviewFiles" => workspace?.ChangedFiles.Select(file => new DevReviewFileItem(
                    file.FileId, file.Path, file.ChangeKind,
                    $"Proposed edit: {file.ProposedEditState} · Saved change: {file.SavedChangeState} · " +
                    $"Commit: {file.CommitState}{(string.IsNullOrWhiteSpace(file.CommitId) ? string.Empty : " (" + file.CommitId + ")")} · " +
                    $"Deployment: {file.DeploymentState}{(string.IsNullOrWhiteSpace(file.DeployedVersion) ? string.Empty : " (" + file.DeployedVersion + ")")}",
                    file.Selected, file.Path + " · " + file.ChangeKind + " · " + file.ProposedEditState))
                    .ToArray() ?? [],
                "ShowDevReviewSelected" => selected is not null,
                "DevReviewSelectedTitle" => selected?.Path ?? string.Empty,
                "DevReviewSelectedKind" => selected is null ? string.Empty : "Change kind: " + selected.ChangeKind,
                "DevReviewSelectedLocation" => selected is null ? string.Empty : "Affected location: " + selected.AffectedLocation,
                "DevReviewSelectedStates" => selected is null ? string.Empty :
                    $"Proposed edit: {selected.ProposedEditState} · Saved: {selected.SavedChangeState} · " +
                    $"Commit: {selected.CommitState}{(string.IsNullOrWhiteSpace(selected.CommitId) ? string.Empty : " (" + selected.CommitId + ")")} · " +
                    $"Deployed: {selected.DeploymentState}{(string.IsNullOrWhiteSpace(selected.DeployedVersion) ? string.Empty : " (" + selected.DeployedVersion + ")")}",
                "DevReviewSelectedDiff" => selected?.Diff ?? string.Empty,
                "DevReviewDiffBesideConversation" => workspace?.DiffBesideConversation == true
                    ? "Difference is shown beside the active project conversation." : string.Empty,
                "DevReviewRunHeader" => workspace is null ? string.Empty :
                    $"Run · {workspace.RunControl.Label} · output surface: {workspace.RunControl.OutputSurface} · {workspace.RunControl.OutputState}",
                "DevReviewRunCommandLine" => workspace is null || string.IsNullOrWhiteSpace(workspace.RunControl.Command)
                    ? string.Empty : "Command: " + workspace.RunControl.Command,
                "DevReviewRunOutput" => workspace?.RunControl.ActualOutput ?? string.Empty,
                "DevReviewRunExit" => workspace is null || workspace.RunControl.ExitCode is null
                    ? string.Empty : "Exit code: " + workspace.RunControl.ExitCode.Value.ToString(CultureInfo.InvariantCulture),
                "DevReviewTestHeader" => workspace is null ? string.Empty :
                    $"Test · {workspace.TestControl.Label} · output surface: {workspace.TestControl.OutputSurface} · {workspace.TestControl.OutputState}",
                "DevReviewTestCommandLine" => workspace is null || string.IsNullOrWhiteSpace(workspace.TestControl.Command)
                    ? string.Empty : "Command: " + workspace.TestControl.Command,
                "DevReviewTestOutput" => workspace?.TestControl.ActualOutput ?? string.Empty,
                "DevReviewTestExit" => workspace is null || workspace.TestControl.ExitCode is null
                    ? string.Empty : "Exit code: " + workspace.TestControl.ExitCode.Value.ToString(CultureInfo.InvariantCulture),
                "DevReviewConflictVisible" => conflict is not null,
                "DevReviewConflictTitle" => conflict is null ? string.Empty : conflict.Path,
                "DevReviewConflictIncomingAuthor" => conflict is null ? string.Empty : "Incoming author: " + conflict.IncomingAuthor,
                "DevReviewConflictState" => conflict is null ? string.Empty :
                    $"Conflict {conflict.ConflictId} · {conflict.State}" +
                    (conflict.ReplacementBlocked ? " · replacement blocked before review" : string.Empty),
                "DevReviewConflictCurrent" => conflict is null ? string.Empty : "Current: " + conflict.CurrentContent,
                "DevReviewConflictIncoming" => conflict is null ? string.Empty : "Incoming: " + conflict.IncomingContent,
                "DevReviewConflictResolution" => conflict is null ? string.Empty :
                    conflict.Resolution is null ? "No explicit resolution yet." : "Resolution: " + conflict.Resolution,
                "DevReviewConflictMessage" => conflict?.Message ?? string.Empty,
                "DevReviewConflictActions" => conflict?.Actions.Select(action => new DevReviewConflictActionItem(
                    action.ActionId, action.Label, action.Enabled, action.Label + " conflict"))
                    .ToArray() ?? [],
                "ShowDevReviewSummary" => summary is not null,
                "DevReviewSummaryTitle" => summary is null ? string.Empty :
                    $"Result summary · {summary.Checks.Count} recorded check(s)",
                "DevReviewSummaryText" => summary is null ? string.Empty : string.Join("\n", summary.Checks.Select(check =>
                    check.CheckName + " · " + check.Outcome +
                    (string.IsNullOrWhiteSpace(check.Output) ? string.Empty : "\n" + check.Output) +
                    (string.IsNullOrWhiteSpace(check.Link) ? string.Empty : "\nLink: " + check.Link) +
                    (string.IsNullOrWhiteSpace(check.CouldNotRunReason) ? string.Empty : "\nCould not run: " + check.CouldNotRunReason))) +
                    "\n\nLinked checks: " + (summary.LinkedChecks.Count == 0 ? "none" : string.Join(", ", summary.LinkedChecks)) +
                    "\nCould not run: " + (summary.CouldNotRunChecks.Count == 0 ? "none" : string.Join(", ", summary.CouldNotRunChecks)) +
                    "\n" + summary.Message,
                _ => null
            };
            return value is not null;
        }
    }

    private bool TrySetDevelopmentReviewValue(string path, object? value)
    {
        if (path is not ("DevReviewProposePath" or "DevReviewChangeKind" or "DevReviewDiff" or
            "DevReviewAffectedLocation" or "DevReviewProposedContent" or "DevReviewCommitId" or
            "DevReviewVersion" or "DevReviewCommand" or "DevReviewActualOutput" or "DevReviewExitCode" or
            "DevReviewConflictContribution" or "DevReviewConflictAuthor" or "DevReviewConflictContent" or
            "DevReviewCheckId" or "DevReviewCheckName" or "DevReviewCheckOutcome" or
            "DevReviewCheckOutput" or "DevReviewCheckLink" or "DevReviewCheckReason")) return false;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        lock (_gate)
        {
            switch (path)
            {
                case "DevReviewProposePath": _devReviewProposePath = text; break;
                case "DevReviewChangeKind": _devReviewChangeKind = text; break;
                case "DevReviewDiff": _devReviewDiff = text; break;
                case "DevReviewAffectedLocation": _devReviewAffectedLocation = text; break;
                case "DevReviewProposedContent": _devReviewProposedContent = text; break;
                case "DevReviewCommitId": _devReviewCommitId = text; break;
                case "DevReviewVersion": _devReviewVersion = text; break;
                case "DevReviewCommand": _devReviewCommand = text; break;
                case "DevReviewActualOutput": _devReviewActualOutput = text; break;
                case "DevReviewExitCode": _devReviewExitCode = text; break;
                case "DevReviewConflictContribution": _devReviewConflictContribution = text; break;
                case "DevReviewConflictAuthor": _devReviewConflictAuthor = text; break;
                case "DevReviewConflictContent": _devReviewConflictContent = text; break;
                case "DevReviewCheckId": _devReviewCheckId = text; break;
                case "DevReviewCheckName": _devReviewCheckName = text; break;
                case "DevReviewCheckOutcome": _devReviewCheckOutcome = text; break;
                case "DevReviewCheckOutput": _devReviewCheckOutput = text; break;
                case "DevReviewCheckLink": _devReviewCheckLink = text; break;
                default: _devReviewCheckReason = text; break;
            }
        }
        return true;
    }

    private bool TryGetDevReviewItemValue(object item, string path, out object? value)
    {
        value = null;
        if (item is DevReviewFileItem file)
        {
            value = path switch
            {
                "FileId" => file.FileId,
                "Path" => file.Path,
                "StateBadge" => file.StateBadge,
                "StateLine" => file.StateLine,
                "Selected" => file.Selected,
                "AccessibleName" => file.AccessibleName,
                "OpenFileAccessibleName" => file.OpenFileAccessibleName,
                _ => null
            };
            return value is not null;
        }
        if (item is DevReviewConflictActionItem conflict)
        {
            value = path switch
            {
                "Resolution" => conflict.Resolution,
                "Label" => conflict.Label,
                "Enabled" => conflict.Enabled,
                "AccessibleName" => conflict.AccessibleName,
                _ => null
            };
            return value is not null;
        }
        return false;
    }

    private static bool IsDevelopmentReviewCommand(string command) => command is
        "dev.review.toggle" or "dev.review.close" or "dev.review.open" or "dev.review.propose" or
        "dev.review.select-file" or "dev.review.open-file" or "dev.review.save" or
        "dev.review.commit" or "dev.review.deploy" or "dev.review.record-run" or
        "dev.review.record-test" or "dev.review.open-conflict" or "dev.review.resolve-conflict" or
        "dev.review.record-check" or "dev.review.load-summary";

    private bool? IsDevelopmentReviewActionAvailable(string command)
    {
        if (ResolveDevReviewService() is null) return false;
        return command switch
        {
            "dev.review.toggle" => true,
            "dev.review.close" => _devReviewPanelOpen,
            "dev.review.open" => CanOpenDevReview(),
            "dev.review.propose" => CanProposeDevReview(),
            "dev.review.select-file" => !_devReviewBusy && _devReviewWorkspace is { ChangedFiles.Count: > 0 },
            "dev.review.open-file" => !_devReviewBusy && _devReviewWorkspace is { ChangedFiles.Count: > 0 },
            "dev.review.save" => CanChangeSelectedDevReviewFile(),
            "dev.review.commit" => CanCommitDevReview(),
            "dev.review.deploy" => CanDeployDevReview(),
            "dev.review.record-run" or "dev.review.record-test" => CanRecordDevReviewControl(),
            "dev.review.open-conflict" => CanOpenDevReviewConflict(),
            "dev.review.resolve-conflict" => !_devReviewBusy && _devReviewConflict is { State: "open" },
            "dev.review.record-check" => CanRecordDevReviewCheck(),
            "dev.review.load-summary" => !_devReviewBusy && ResolveDevReviewService() is not null &&
                _devReviewWorkspace is not null,
            _ => false
        };
    }

    private ValueTask DispatchDevelopmentReviewAsync(string command, object? parameter,
        CancellationToken cancellationToken)
    {
        if (command == "dev.review.toggle")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devReviewPanelOpen = !_devReviewPanelOpen;
                    if (_devReviewPanelOpen)
                    {
                        _devContextPanelOpen = false;
                        _devDesignPanelOpen = false;
                    }
                    _devReviewStatus = _devReviewPanelOpen
                        ? _devReviewWorkspace is { } existing
                            ? existing.Message ?? "Development review is open beside the active project."
                            : "Open the review workspace to list changed files beside the conversation."
                        : "Development review panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        if (command == "dev.review.close")
        {
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate)
                {
                    _devReviewPanelOpen = false;
                    _devReviewStatus = "Development review panel closed; the conversation remains beside the active project.";
                }
                NotifyOriginal(original);
            });
            return ValueTask.CompletedTask;
        }
        if (command == "dev.review.open-file")
            return new(RunOpenDevelopmentReviewFileAsync(parameter as string ?? string.Empty, cancellationToken));
        return new(RunDevelopmentReviewActionAsync(command, parameter as string, cancellationToken));
    }

    private async Task RunOpenDevelopmentReviewFileAsync(string fileId, CancellationToken token)
    {
        var service = ResolveDevReviewService()
            ?? throw new InvalidOperationException("The V10 development-review owner is unavailable.");
        if (string.IsNullOrWhiteSpace(fileId))
            throw new InvalidOperationException("Choose a changed file to open.");
        lock (_gate) _devReviewBusy = true;
        DevelopmentOpenFileResult opened;
        try
        {
            opened = await service.OpenFileAsync(DevReviewContextId(), fileId, token).ConfigureAwait(false);
            lock (_gate)
            {
                _devReviewStatus = opened.Message;
                if (opened.Navigated)
                {
                    _sourcePath = opened.Path;
                    var location = opened.TargetLocation;
                    if (location.StartsWith(opened.Path + ":", StringComparison.Ordinal))
                        location = location[(opened.Path.Length + 1)..];
                    _sourceLocation = location;
                }
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            lock (_gate)
            {
                _devReviewBusy = false;
                _devReviewStatus = "Development review did not complete the request: " + failure.Message;
            }
            long generation;
            lock (_gate) generation = _generation;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                NotifyOriginal(original);
            });
            return;
        }
        finally
        {
            lock (_gate) _devReviewBusy = false;
        }
        long refreshed;
        lock (_gate) refreshed = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(refreshed));
            original.DemandPublication();
            NotifyOriginal(original);
        });
        if (!opened.Navigated) return;
        if (IsActionAvailable("dev.open-source") == true)
            await DispatchAsync("dev.open-source", null, token).ConfigureAwait(false);
        if (IsActionAvailable("dev.go-to-source-location") == true)
            await DispatchAsync("dev.go-to-source-location", null, token).ConfigureAwait(false);
    }

    private Task RunDevelopmentReviewActionAsync(string command, string? parameter, CancellationToken token) =>
        _work.RunAsync(async original =>
        {
            var service = ResolveDevReviewService()
                ?? throw new InvalidOperationException("The V10 development-review owner is unavailable.");
            original.BindPublicationGuard(() => IsCurrent(_generation));
            original.DemandPublication();
            lock (_gate) _devReviewBusy = true;
            var succeeded = false;
            try
            {
                var contextId = DevReviewContextId();
                if (command == "dev.review.open")
                {
                    var opened = await original.AwaitAsync(service.OpenWorkspaceAsync(contextId,
                        _devReviewWorkspace?.SelectedFileId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewWorkspace = opened;
                        _devReviewStatus = opened.Message ?? "Review workspace opened.";
                    }
                }
                else if (command == "dev.review.propose")
                {
                    string path, kind, diff, location, content;
                    lock (_gate)
                    {
                        path = _devReviewProposePath.Trim();
                        kind = string.IsNullOrWhiteSpace(_devReviewChangeKind) ? "modified" : _devReviewChangeKind.Trim();
                        diff = _devReviewDiff;
                        location = string.IsNullOrWhiteSpace(_devReviewAffectedLocation)
                            ? path + ":1:1" : _devReviewAffectedLocation.Trim();
                        content = _devReviewProposedContent;
                    }
                    var proposed = await original.AwaitAsync(service.ProposeEditAsync(contextId,
                        new DevelopmentChangeRequest(path, path, kind, diff, location,
                            string.IsNullOrEmpty(content) ? null : content), token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewWorkspace = proposed;
                        _devReviewStatus = proposed.Message ?? "Proposed edit added to the changed-file list.";
                    }
                }
                else if (command is "dev.review.select-file" or "dev.review.save" or "dev.review.commit" or
                    "dev.review.deploy")
                {
                    string fileId;
                    lock (_gate)
                    {
                        fileId = command == "dev.review.select-file" && !string.IsNullOrWhiteSpace(parameter)
                            ? parameter! : _devReviewWorkspace?.SelectedFileId ?? string.Empty;
                    }
                    if (string.IsNullOrWhiteSpace(fileId))
                        throw new InvalidOperationException("Choose a changed file first.");
                    DevelopmentWorkspaceView updated;
                    if (command == "dev.review.select-file")
                        updated = await original.AwaitAsync(service.SelectFileAsync(contextId, fileId, token))
                            .ConfigureAwait(false);
                    else if (command == "dev.review.save")
                        updated = await original.AwaitAsync(service.SaveChangeAsync(contextId, fileId, token))
                            .ConfigureAwait(false);
                    else if (command == "dev.review.commit")
                    {
                        string commitId;
                        lock (_gate) commitId = _devReviewCommitId.Trim();
                        updated = await original.AwaitAsync(service.CommitChangeAsync(contextId, fileId, commitId, token))
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        string version;
                        lock (_gate) version = _devReviewVersion.Trim();
                        updated = await original.AwaitAsync(service.DeployVersionAsync(contextId, fileId, version, token))
                            .ConfigureAwait(false);
                    }
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewWorkspace = updated;
                        _devReviewStatus = updated.Message ?? "Development review updated.";
                    }
                }
                else if (command is "dev.review.record-run" or "dev.review.record-test")
                {
                    string actualOutput, commandText, exitText;
                    lock (_gate)
                    {
                        actualOutput = _devReviewActualOutput;
                        commandText = _devReviewCommand.Trim();
                        exitText = _devReviewExitCode.Trim();
                    }
                    if (!int.TryParse(exitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var exitCode))
                        throw new InvalidOperationException("Enter the actual exit code as an integer.");
                    var controlId = command == "dev.review.record-run" ? "run" : "test";
                    var surface = command == "dev.review.record-run" ? "project-terminal" : "project-preview";
                    var recorded = await original.AwaitAsync(service.RecordControlAsync(contextId, controlId, surface,
                        string.IsNullOrWhiteSpace(commandText) ? null : commandText, actualOutput, exitCode, token))
                        .ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewWorkspace = recorded;
                        _devReviewStatus = recorded.Message ?? "Actual output recorded.";
                    }
                }
                else if (command == "dev.review.open-conflict")
                {
                    string fileId, incomingId, incomingAuthor, incomingContent;
                    lock (_gate)
                    {
                        fileId = _devReviewWorkspace?.SelectedFileId ?? string.Empty;
                        incomingId = _devReviewConflictContribution.Trim();
                        incomingAuthor = string.IsNullOrWhiteSpace(_devReviewConflictAuthor) ? "local-contributor" : _devReviewConflictAuthor.Trim();
                        incomingContent = _devReviewConflictContent;
                    }
                    if (string.IsNullOrWhiteSpace(fileId))
                        throw new InvalidOperationException("Choose a changed file before opening conflict review.");
                    var conflict = await original.AwaitAsync(service.OpenConflictAsync(contextId,
                        new DevelopmentConflictRequest(fileId, incomingId, incomingAuthor, incomingContent), token))
                        .ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewConflict = conflict;
                        _devReviewStatus = conflict.Message;
                    }
                }
                else if (command == "dev.review.resolve-conflict")
                {
                    string conflictId, resolution;
                    lock (_gate)
                    {
                        conflictId = _devReviewConflict?.ConflictId ?? string.Empty;
                        resolution = parameter ?? string.Empty;
                    }
                    if (string.IsNullOrWhiteSpace(conflictId))
                        throw new InvalidOperationException("Open a conflict review first.");
                    var resolved = await original.AwaitAsync(service.ResolveConflictAsync(contextId, conflictId,
                        resolution, token)).ConfigureAwait(false);
                    var workspace = await original.AwaitAsync(service.OpenWorkspaceAsync(contextId,
                        resolved.FileId, token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewConflict = resolved;
                        _devReviewWorkspace = workspace;
                        _devReviewStatus = resolved.Message;
                    }
                }
                else if (command == "dev.review.record-check")
                {
                    string checkId, name, outcome, output, link, reason;
                    lock (_gate)
                    {
                        checkId = _devReviewCheckId.Trim();
                        name = _devReviewCheckName.Trim();
                        outcome = _devReviewCheckOutcome.Trim();
                        output = _devReviewCheckOutput.Trim();
                        link = _devReviewCheckLink.Trim();
                        reason = _devReviewCheckReason.Trim();
                    }
                    var summary = await original.AwaitAsync(service.RecordCheckResultAsync(contextId,
                        new DevelopmentCheckRequest(checkId, name, outcome,
                            string.IsNullOrWhiteSpace(output) ? null : output,
                            string.IsNullOrWhiteSpace(link) ? null : link,
                            string.IsNullOrWhiteSpace(reason) ? null : reason), token)).ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewSummary = summary;
                        _devReviewStatus = summary.Message;
                    }
                }
                else if (command == "dev.review.load-summary")
                {
                    var summary = await original.AwaitAsync(service.OpenResultSummaryAsync(contextId, token))
                        .ConfigureAwait(false);
                    original.BindPublicationGuard(() => IsCurrent(_generation));
                    lock (_gate)
                    {
                        _devReviewSummary = summary;
                        _devReviewStatus = summary.Message;
                    }
                }
                succeeded = true;
                original.BindPublicationGuard(() => IsCurrent(_generation));
                original.DemandPublication();
                lock (_gate) _devReviewBusy = false;
                NotifyOriginal(original);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                lock (_gate)
                {
                    _devReviewBusy = false;
                    _devReviewStatus = "Development review did not complete the request: " + failure.Message;
                }
                original.BindPublicationGuard(() => IsCurrent(_generation));
                original.DemandPublication();
                NotifyOriginal(original);
            }
            finally
            {
                if (!succeeded) lock (_gate) _devReviewBusy = false;
            }
        });
}
