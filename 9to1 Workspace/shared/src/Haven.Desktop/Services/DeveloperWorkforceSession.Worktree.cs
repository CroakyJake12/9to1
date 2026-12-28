using System.Text.Json;
using Haven.Application;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using NineToOne.Cui.AI;
using static HavenOS.Apps.Dev.Autonomous.DeveloperAutonomousMissionStore;
using static HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan;
using Phase = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePhase;
using Run = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRun;
using Risk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Services;

internal sealed partial class DeveloperWorkforceSession
{
    internal sealed class WorktreePolicies : IHomeActionPolicySource
    {
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
            appId == "games" && actionId == GamesLevelAssistantOwner.Action
                ? new(Risk.High, true, false, RequiresPerActionApproval: true) :
            appId == "dev" && actionId is "dev.workforce.apply" or "dev.workforce.publish" or "dev.workforce.suggest"
                ? new(Risk.High, actionId == "dev.workforce.apply", false, RequiresPerActionApproval: true) : null;
    }

    /// <summary>Build's linked-worktree mode. It never registers an external
    /// repository as a Files project. Each turn gets a read-only task snapshot,
    /// each source write or SDK launch has a separate one-use Home decision.</summary>
    internal sealed class Worktree(string profile, HomeNativeWindowsComposition home, DesktopCloudModels cloud,
        Func<CancellationToken, Task<IAppAiCoordinatorFactory?>> getFactory,
        Func<string, CancellationToken, Task> present)
    {
        private sealed record Binding(AppAiModelOption Model, DesktopCloudModels.Choice? Remote)
        {
            public string Stamp => Sha256Hex(JsonSerializer.Serialize(new
            {
                Model.Id, Model.ProviderId, Model.IsLocal, Remote?.Endpoint, Remote?.Revision
            }));
            public string Display => Model.DisplayName + (Model.IsLocal ? " · This device" : "");
        }

        private AuthenticatedResourceActor? _owner;
        private DeveloperWorkforceJournal? _journal;
        private HomeAppAiServices? _factory;
        private Binding[] _models = [];
        private int _selected;
        private CancellationTokenSource? _current;
        private bool _pause;
        private bool _inWrite;
        private bool _inBuild;
        private Binding? Model => _selected > 0 && _selected <= _models.Length ? _models[_selected - 1] : null;
        private bool RouteCurrent => TaskState != null && Model?.Stamp == TaskState.RouteStamp && Model.Model.Id == TaskState.Model;
        internal Run? TaskState { get; private set; }
        private DeveloperWorkforceJournal.Setup? _draft;
        internal DeveloperWorkforceJournal.Suggestion? Suggestion { get; private set; }
        internal string Folder { get; set; } = "";
        internal string Files { get; set; } = "";
        internal string Brief { get; set; } = "";
        internal string Status { get; private set; } = "";
        internal void DraftFeedback(string message)
        {
            if (!Busy && TaskState == null) Status = message;
        }
        internal bool Busy => _current != null;
        internal bool Loaded => _journal != null;
        internal string[] Labels { get; private set; } = ["Choose a model"];
        internal int Selected
        {
            get => _selected;
            set { if (!Busy && TaskState == null && value >= 0 && value <= _models.Length) _selected = value; }
        }
        internal string Destination => Model switch
        {
            { Remote: { } remote } => $"{remote.Option.DisplayName}  ·  Cloud\n{remote.Name}  →  {remote.Endpoint}",
            { } binding => binding.Display,
            _ => "The selected model is unavailable. Restore its connection or start a new task."
        };
        internal bool Remote => Model?.Remote != null;

        internal bool Allows(string command)
        {
            if (Busy) return command switch
            {
                "pause" => !_pause && !_inBuild && !_inWrite && TaskState?.Phase == Phase.Scope,
                "stop" => !_inWrite && _current is { IsCancellationRequested: false },
                _ => false
            };
            return command switch
            {
                "refresh" => true,
                "adopt" => TaskState == null && Suggestion != null && string.IsNullOrWhiteSpace(Brief),
                "draft" => Loaded && TaskState == null &&
                    (_draft != null || !string.IsNullOrWhiteSpace(Brief + Folder + Files)),
                "inspect" => Loaded && TaskState == null && Model != null && !string.IsNullOrWhiteSpace(Brief) &&
                    !string.IsNullOrWhiteSpace(Folder) && !string.IsNullOrWhiteSpace(Files),
                "start" => TaskState is { Phase: Phase.Scope or Phase.Plan or Phase.Built, Attempts: < 10 } && RouteCurrent,
                "diagnose" => TaskState is { Phase: Phase.Applied, Build.Success: false, Attempts: < 10 } && RouteCurrent,
                "apply" => TaskState?.Phase == Phase.Proposal,
                "publish" => TaskState?.Phase == Phase.Applied && DeveloperWorkforceBuild.IsAvailable,
                "checkpoint" => TaskState is { Phase: Phase.Reviewed, Approved: true },
                "revise" => TaskState is { Phase: Phase.Scope, Attempts: 0 },
                "archive" => TaskState is not null,
                _ => false
            };
        }

        internal void Interrupt(string command)
        {
            if (!Allows(command)) return;
            if (command == "pause") { _pause = true; Status = "Pausing after this turn…"; }
            if (command == "stop")
            {
                Status = _inBuild ? "Stopping after the guarded publish settles…" : "Stopping…";
                _current?.Cancel();
            }
        }

        private async Task<AuthenticatedResourceActor> ActorAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var current = await home.Profiles.GetCurrentAsync(token);
            if (current == null || current.ProfileId != profile || current.OrganisationId != null ||
                current.AccountId != null || _owner != null && _owner != current)
                throw new UnauthorizedAccessException();
            return _owner ??= current;
        }

        private async Task RefreshAsync(CancellationToken token)
        {
            await ActorAsync(token);
            _factory = await getFactory(token) as HomeAppAiServices ??
                throw new InvalidOperationException("The Home model service is unavailable.");
            var local = await _factory.GetModelsAsync(token);
            var remote = await cloud.ListAsync(token);
            await ActorAsync(token);
            var firstOpen = _journal == null;
            _journal ??= new DeveloperWorkforceJournal(profile);
            TaskState = _journal.Read();
            Suggestion = _journal.ReadSuggestion();
            var stamp = TaskState?.RouteStamp ?? Model?.Stamp;
            if (TaskState == null)
            {
                var latest = _journal.ReadDraft();
                if (firstOpen || latest != _draft)
                {
                    _draft = latest;
                    if (latest != null)
                    {
                        Folder = latest.Folder;
                        Files = latest.Paths;
                        Brief = latest.Brief;
                        stamp = latest.RouteStamp;
                    }
                }
            }
            _models = local.Where(m => m.IsLocal && m.IsAvailable).Select(m => new Binding(m, null))
                .Concat(remote.Select(r => new Binding(r.Option, r)))
                .GroupBy(binding => binding.Model.Id).Where(group => group.Count() == 1)
                .Select(group => group.Single()).ToArray();
            Labels = ["Choose a model", .. _models.Select(m => m.Display)];
            _selected = 1 + Array.FindIndex(_models, item => item.Stamp == stamp);
            Status = TaskState != null ? (RouteCurrent || TaskState.Phase == Phase.Checkpoint ? TaskState.Note : Destination) :
                _models.Length == 0 ? "Add an available model in Home → Models first." :
                firstOpen && _draft != null ? "Draft restored. Review the scope before starting." : "";
        }

        private void Save(Run next, string notice)
        {
            TaskState = _journal!.Save(TaskState, next with { Note = notice });
            Status = notice;
        }

        internal void SelectFolder(string path)
        {
            if (TaskState != null || string.IsNullOrWhiteSpace(path)) return;
            if (path.Any(char.IsControl) || path != path.Trim() || !Path.IsPathFullyQualified(path))
            {
                Status = "Choose a local folder without leading or trailing spaces.";
                return;
            }
            bool changed = Path.TrimEndingDirectorySeparator(Folder.Trim()) != Path.TrimEndingDirectorySeparator(path);
            if (changed && !string.IsNullOrWhiteSpace(Files))
            {
                Files = "";
                Status = "The folder changed. Choose files from this worktree.";
            }
            else Status = "";
            Folder = path;
        }

        internal async Task DispatchAsync(string command, Func<Task> publish, CancellationToken caller,
            string? selectedFolder = null)
        {
            if (!Allows(command)) return;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(caller);
            _current = stop;
            _pause = false;
            var token = stop.Token;
            try
            {
                Status = command switch
                {
                    "refresh" => "Reading this profile’s task and available models…",
                    "inspect" => "Checking the branch, files and working copy…",
                    "publish" => "Preparing the guarded publish…",
                    _ => "Checking the reviewed task…"
                };
                await publish();
                if (command == "refresh")
                {
                    await RefreshAsync(token);
                    // Only Open in Workforce carries a folder. Ordinary sidebar
                    // navigation must never replace a saved worktree selection.
                    if (selectedFolder != null) SelectFolder(selectedFolder);
                    return;
                }
                await ActorAsync(token);
                var journal = _journal!;
                if (command == "adopt" && Suggestion is { } suggested && TaskState == null)
                {
                    _draft = journal.SaveDraft(_draft, Folder, Files, suggested.Brief, Model?.Stamp, suggested);
                    Brief = suggested.Brief;
                    Suggestion = null;
                    Status = "Review the proposed task and choose its source before sending.";
                    return;
                }
                if (command == "draft")
                {
                    _draft = journal.SaveDraft(_draft, Folder, Files, Brief, Model?.Stamp);
                    Status = "Draft saved on this device.";
                    return;
                }
                using var lease = journal.Acquire();
                journal.DemandCurrent(TaskState);
                if (command == "inspect")
                {
                    var selected = Model ?? throw new InvalidOperationException();
                    var brief = Brief.Trim();
                    var root = Folder;
                    var files = Files;
                    if (brief.Length is < 1 or > 3000 || DeveloperWorkforceRedaction.ContainsSecret(brief))
                        throw new InvalidDataException("Use a brief of up to 3,000 characters without credentials.");
                    var tree = await Task.Run(() => DeveloperWorkforceWorktree.InspectAsync(root, files, token), token);
                    await ActorAsync(token);
                    if (journal.ReadDraft() != _draft) throw new InvalidOperationException("The draft changed. Refresh Workforce first.");
                    Save(new(Guid.NewGuid(), 0, tree, brief, selected.Model.Id, selected.Stamp),
                        "Review exactly what the team will receive. No requests have been sent.");
                    journal.FinishDraft(_draft);
                    _draft = null;
                    return;
                }
                if (TaskState is not { } task) return;
                if (command == "revise")
                {
                    _draft = journal.EditScope(task);
                    TaskState = null;
                    Folder = _draft.Folder;
                    Files = _draft.Paths;
                    Brief = _draft.Brief;
                    _selected = 1 + Array.FindIndex(_models, item => item.Stamp == _draft.RouteStamp);
                    Status = "Draft saved. Review your changes before starting.";
                    return;
                }
                if (command == "archive")
                {
                    journal.Archive(task);
                    TaskState = null;
                    Brief = "";
                    Status = "Task archived on this device. The worktree is unchanged.";
                    return;
                }
                var treeToVerify = task.Tree;
                await treeToVerify.RevalidateAsync(task.Phase >= Phase.Applied ? task.Changes : [], token);
                if (task.Phase >= Phase.Applied && await treeToVerify.DiffAsync(task.Changes, token) != task.Diff)
                    throw new InvalidDataException("The reviewed diff changed. No operation ran.");
                switch (command)
                {
                    case "start":
                        await DispatchTeamAsync(publish, token);
                        break;
                    case "diagnose":
                        Save(task with { Attempts = task.Attempts + 1 }, "Developer · Reading the failed build…");
                        await publish();
                        var analysis = await AskAsync(TaskState!, Role.Developer, Model!, token);
                        await ActorAsync(token);
                        if (await treeToVerify.DiffAsync(task.Changes, token) != task.Diff)
                            throw new InvalidDataException("The working copy changed during diagnosis.");
                        Save(TaskState! with { Diagnosis = analysis.Answer }, "Diagnosis ready. Review the next step.");
                        break;
                    case "apply":
                        await ApprovedOperationAsync(task, false, publish, token);
                        break;
                    case "publish":
                        await ApprovedOperationAsync(task, true, publish, token);
                        break;
                    case "checkpoint":
                        var path = journal.Checkpoint(task);
                        Save(task with { Phase = Phase.Checkpoint, Patch = path }, "Checkpoint saved. Review the branch before merging.");
                        break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Status = "Stopped. Resume when you’re ready.";
                if (TaskState is { } paused && command == "start")
                {
                    try { using var lease = _journal!.Acquire(); Save(paused, Status); }
                    catch (Exception error) when (error is IOException or InvalidOperationException)
                    { Status = "Stopped. Refresh to see the latest saved step."; }
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Status = error switch
                {
                    JsonException => "The model or saved task returned an invalid record. Check the last step.",
                    UnauthorizedAccessException => "Access was declined or the signed-in profile changed. The step was not authorised.",
                    InvalidDataException or InvalidOperationException when error.Message.Length <= 280 &&
                        !DeveloperWorkforceRedaction.ContainsSecret(error.Message) => error.Message,
                    IOException => "Couldn’t open the linked source or task journal. Check the path and any other open task.",
                    AggregateException => "The edit or cleanup was interrupted. Review the worktree and the Home audit before continuing.",
                    _ => "Workforce stopped at this step. Check the source, model connection and available disk space."
                };
            }
            finally
            {
                _current = null;
                _inWrite = _inBuild = false;
                if (!caller.IsCancellationRequested) await publish();
            }
        }

        private async Task DispatchTeamAsync(Func<Task> publish, CancellationToken token)
        {
            while (TaskState is { } run && RouteCurrent)
            {
                var role = run.Phase switch
                {
                    Phase.Scope => Role.Coordinator, Phase.Plan => Role.Developer, Phase.Built => Role.Reviewer,
                    _ => throw new InvalidOperationException("Review the current step first.")
                };
                if (run.Attempts >= 10) throw new InvalidOperationException("This brief reached its turn limit.");
                Save(run with { Attempts = run.Attempts + 1 }, $"{role} · Turn {run.Attempts + 1} started. Review before resuming.");
                Status = role switch
                {
                    Role.Coordinator => "Coordinator · Planning the task…",
                    Role.Developer => "Developer · Preparing exact replacements…",
                    _ => "Reviewer · Checking the working diff against the plan…"
                };
                await publish();
                var active = TaskState!;
                var route = Model!;
                var result = await AskAsync(active, role, route, token);
                await ActorAsync(token);
                await active.Tree.RevalidateAsync(role == Role.Reviewer ? active.Changes : [], token);
                token.ThrowIfCancellationRequested();
                var next = role switch
                {
                    Role.Coordinator => active with { Plan = result.Answer, Phase = Phase.Plan },
                    Role.Developer => active.Propose(result.Answer, result.Function),
                    _ => active.ReviewAnswer(result.Answer)
                };
                var notice = role switch
                {
                    Role.Coordinator => _pause ? "Paused after planning. The developer has not started." : "Plan saved.",
                    Role.Developer => "Review the proposed replacements. No files have changed.",
                    _ => next.Approved ? "The reviewer recommends this diff. Save a checkpoint for human review." :
                        "Review flagged concerns. Check the report before continuing."
                };
                Save(next, notice);
                if (role != Role.Coordinator || _pause) return;
                await publish();
            }
        }

        private async Task ApprovedOperationAsync(Run task, bool build, Func<Task> publish, CancellationToken token)
        {
            var actor = await ActorAsync(token);
            var action = build ? "dev.workforce.publish" : "dev.workforce.apply";
            var input = build ? task.Diff : task.Tree.Review(task.Changes);
            var digest = Sha256Hex(JsonSerializer.Serialize(new
            {
                action, task.Id, task.Revision, task.Tree.Root, task.Tree.GitDirectory,
                task.Tree.Commit, task.Tree.Branch, task.Changes, input
            }));
            var target = new HomeObjectReference("dev.worktree", digest);
            var caller = new HomePermissionCallerIdentity(actor.ActorId, "Build Workforce", actor.ProfileId,
                actor.AuthenticationRevision, true);
            var preview = (build
                ? "Publish the Linux desktop app from this worktree? Build targets execute with your account permissions. No install or push."
                : "Apply only the reviewed source replacements? This changes the linked working copy. No commit or push.") +
                $"\n{task.Tree.Root}\n{task.Tree.Branch} · {task.Tree.Commit[..12]}\n" +
                string.Join("\n", task.Changes.Select(c => task.Tree.Parts[c.Edit.File - 1].Path)) +
                $"\nReview ID {digest[..12]}";
            var auth = await home.Permissions.AuthorizeAsync(new(null, caller, "build-workforce-" + task.Id.ToString("N"),
                new("dev", action, [target]), new(["dev.worktree"], 1, [target], false, preview, null, digest)), token);
            if (auth.State != HomePermissionRequestState.PendingApproval) throw new UnauthorizedAccessException();
            await present(auth.RequestId, token);
            var request = await home.Permissions.ReadRequestObservationAsync(auth.RequestId, token);
            if (request is not { State: HomePermissionRequestState.Approved, Policy: { Risk: Risk.High, RequiresPerActionApproval: true } } ||
                request.Caller != caller || request.Scope.TargetAppId != "dev" || request.Scope.ActionName != action ||
                request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 || request.Scope.Objects[0] != target ||
                request.Impact.ArgumentsDigest != digest || request.AppliedGrantId != null)
                throw new UnauthorizedAccessException();
            var journal = _journal!;
            journal.DemandCurrent(task);
            await ActorAsync(token);
            if (!(await home.Permissions.BeginExecutionAsync(auth.RequestId, token)).IsAllowed)
                throw new UnauthorizedAccessException();
            var outcome = HomePermissionRequestState.Failed;
            var detail = "Step failed. Inspect the worktree.";
            try
            {
                await ActorAsync(token);
                if (build)
                {
                    _inBuild = true;
                    Status = "Publishing the Linux desktop build under the shared SDK lock…";
                    await publish();
                    var receipt = await DeveloperWorkforceBuild.PublishAsync(task.Tree, task.Changes, task.Diff,
                        journal.Folder(task), token);
                    detail = receipt.Success ? "Guarded publish completed." : "Build failed. See the local diagnostics.";
                    Save(task with { Phase = receipt.Success ? Phase.Built : Phase.Applied, Build = receipt, Diagnosis = "" }, detail);
                    if (receipt.Success) outcome = HomePermissionRequestState.Succeeded;
                }
                else
                {
                    _inWrite = true;
                    Status = "Applying only the approved source edits…";
                    await publish();
                    await ActorAsync(token);
                    await Task.Run(() => task.Tree.ApplyAsync(task.Changes, token), token);
                    outcome = HomePermissionRequestState.PartiallyCompleted;
                    detail = "Source changed. Inspect the worktree before continuing.";
                    var diff = await task.Tree.DiffAsync(task.Changes, CancellationToken.None);
                    Save(task with { Phase = Phase.Applied, Diff = diff }, "Verified the working diff. Ready to build.");
                    outcome = HomePermissionRequestState.Succeeded;
                    detail = "Applied and verified the approved replacements.";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                outcome = HomePermissionRequestState.Cancelled;
                detail = "Stopped before accepting the result.";
                throw;
            }
            finally
            {
                var recorded = await home.Permissions.RecordExecutionAsync(auth.RequestId, new(outcome,
                    "WORKFORCE_" + outcome.ToString().ToUpperInvariant(), detail,
                    outcome == HomePermissionRequestState.Succeeded ? [target] : []), CancellationToken.None);
                if (!recorded.Succeeded)
                    throw new InvalidOperationException("The outcome could not be recorded in Home. Inspect the worktree before retrying.");
            }
        }

        private sealed class TurnContext(Worktree owner, Run current) : IAppAiContext, IAppAiActions
        {
            public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken token)
            {
                await owner.ActorAsync(token);
                if (owner.TaskState != current) throw new InvalidOperationException("The workforce task changed.");
                return new("dev", "build-workforce", current.Id.ToString("N"), "Reviewed source excerpts", null,
                    new Dictionary<string, JsonElement>(), AppAiDataSensitivity.UserContent, DateTimeOffset.UtcNow,
                    Revision: current.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), HostState: "ReadOnly");
            }
            public IReadOnlyList<AppAiActionDescriptor> Actions => [];
            public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken token) =>
                new(AppAiActionResult.Rejected("Source proposals cannot invoke actions.", "workforce-read-only"));
        }

        private async Task<(string Answer, bool Function)> AskAsync(Run current, Role role, Binding model, CancellationToken token)
        {
            var prompt = current.Instruction(role);
            if (prompt.Length > 24000 || DeveloperWorkforceRedaction.ContainsSecret(prompt))
                throw new InvalidDataException("The request is too large or contains protected text. Select a smaller range.");
            var context = new TurnContext(this, current);
            var budget = role == Role.Developer ? 2048 : 1024;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(120));
            var proposal = role == Role.Developer && current.Phase == Phase.Plan && model.Remote != null ? new HomeAppAiServices.WorkforceProposal() : null;
            if (model.Remote is { } remote) await cloud.CheckBudgetAsync(remote, prompt, budget, limit.Token);
            using var turn = model.Remote is { } choice
                ? _factory!.CreateWorktreeTurn(context, context, model.Model, choice.Name, prompt,
                    ct => cloud.AdmitAsync(choice, ct), budget, proposal)
                : _factory!.Create(context, context);
            turn.SetReadOnly();
            await turn.RefreshModelsAsync(limit.Token);
            if (!turn.Models.Contains(model.Model) || !await turn.SelectModelAsync(model.Model.Id, limit.Token))
                throw new InvalidOperationException("The selected model changed. Refresh the team.");
            turn.Prompt = prompt;
            await turn.SubmitAsync(limit.Token);
            token.ThrowIfCancellationRequested();
            var answer = turn.Response.Trim();
            if (turn.RequestState != AppAiRequestState.Completed || turn.Turns.Count != 1 ||
                turn.Turns[0].ModelSelection?.ModelId != model.Model.Id || turn.Turns[0].AccessMode != AppAiAccessMode.ReadOnly ||
                answer.Length is 0 or > 12000 || DeveloperWorkforceRedaction.ContainsSecret(answer))
                throw new InvalidDataException($"The {role} turn did not return a usable answer. Review the route or retry.");
            return (answer, proposal?.Called == true);
        }
    }
}
