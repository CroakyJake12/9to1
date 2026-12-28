using System.Diagnostics;
using Avalonia.Threading;
using HavenOS.Apps.Dev.Autonomous;
using NineToOne.Cui.AI;
using static HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan;

namespace Haven.Desktop.Services;

/// <summary>One workbench, one explicit dispatch. Every participant uses a fresh, read-only
/// Home turn and the same live project authorisation. There is no on-disk dispatch queue.</summary>
internal sealed partial class DeveloperWorkforceSession(
    FloatingAiBarState bar, IAppAiCoordinatorFactory factory, IAppAiContext context,
    Func<DeveloperWorkforceSession.Target?> capture, Func<DeveloperWorkforceSession.Target, Proposal, CancellationToken, Task<(bool Changed, string Message)>> apply,
    Func<Func<CancellationToken, Task>, CancellationToken, Task> run, Action changed, DesktopCloudModels? cloud)
{
    internal sealed record Target(Guid? TabId, string Project, string Revision, string? EditablePath, string? Text);
    internal sealed record Seat(Role Role, AppAiModelOption? Model = null, bool Enabled = true)
    {
        internal string Label
        {
            get
            {
                if (!Enabled || Model == null) return Role + " · " + (Enabled ? "Choose model" : "Off");
                var title = Model.DisplayName;
                var end = title.LastIndexOf(" · ", StringComparison.Ordinal);
                if (!Model.IsLocal && end > 0) title = title[..end];
                var points = System.Globalization.StringInfo.ParseCombiningCharacters(title);
                if (points.Length > 15) title = title[..points[14]] + "…";
                return $"{Role} · {title}";
            }
        }
    }

    internal bool Active { get; private set; }
    internal bool Busy => _stop != null;
    internal bool Locked => Busy || _target != null;
    internal bool Choosing => _choice != null;
    internal bool Selected(AppAiModelOption model) => _choice?.Model == model;
    internal long Version { get; private set; }
    internal bool CanReview => Active && !Locked && !_finished && !Choosing &&
        _seats.Any(s => s.Enabled && s.Role != Role.Coordinator) &&
        _seats.All(s => !s.Enabled || s.Model != null && Admitted(s.Model)) &&
        !string.IsNullOrWhiteSpace(bar.Prompt);

    private readonly Seat[] _seats = Enum.GetValues<Role>().Select(r => new Seat(r)).ToArray();
    private Seat? _choice;
    private bool _include, _pause, _finished;
    private string _notice = "", _brief = "";
    private CancellationTokenSource? _stop;
    private Step[] _steps = [];
    private Target? _target;
    private Draft? _draft;
    private Proposal? _proposal;
    private string? _reviewedChanges;
    private int _attempt;
    private readonly List<Report> _reports = [];
    private Report? _selected;
    private readonly Stopwatch _elapsed = new();

    private string RouteSummary() => string.Join("\n", _seats.Where(s => s.Enabled && s.Model != null)
        .GroupBy(s => s.Model!).Select(group =>
        {
            var model = group.Key;
            var roles = string.Join(", ", group.Select(s => s.Role));
            var id = model.Id.StartsWith(model.ProviderId + ":", StringComparison.Ordinal)
                ? model.Id : model.ProviderId + " · " + model.Id;
            if (!model.IsLocal && _remote.FirstOrDefault(r => ReferenceEquals(r.Option, model)) is { } route)
                return $"{roles} · {model.DisplayName}\n{route.Name} → {route.Endpoint}";
            return $"{roles}   ·   {model.DisplayName}\n{id}";
        }));

    private DesktopCloudModels.Choice[] _remote = [];
    private int _catalogueEpoch;
    private bool UsesCloud => _seats.Any(s => s.Enabled && s.Model is { IsLocal: false });
    internal IEnumerable<AppAiModelOption> Options => bar.Models.Where(m => m.IsLocal && m.IsAvailable)
        .Concat(_remote.Select(r => r.Option));

    internal async Task RefreshCloudAsync(CancellationToken ct)
    {
        if (cloud == null || factory is not HavenOS.Home.Core.HomeAppAiServices || !Active || Locked) return;
        var generation = ++_catalogueEpoch;
        var list = await cloud.ListAsync(ct);
        if (ct.IsCancellationRequested || generation != _catalogueEpoch || !Active || Locked) return;
        var prior = _remote;
        _remote = list.Select(next => Array.Find(prior, previous => previous == next) ?? next).ToArray();
        foreach (var seat in _seats.Where(s => s.Model is { IsLocal: false }))
        {
            if (_remote.Any(r => ReferenceEquals(r.Option, seat.Model))) continue;
            var cleared = seat with { Model = null };
            if (ReferenceEquals(_choice, seat)) _choice = cleared;
            _seats[(int)seat.Role] = cleared;
        }
        Version++;
        changed();
    }

    private bool Admitted(AppAiModelOption model) => model.IsAvailable &&
        !string.IsNullOrWhiteSpace(model.ProviderId) && !string.IsNullOrWhiteSpace(model.Id) &&
        Options.Count(m => m.Id == model.Id) == 1 && (model.IsLocal
            ? bar.Models.Contains(model) : _remote.Any(r => ReferenceEquals(r.Option, model)));
    private void Publish(string message)
    {
        _notice = message;
        Version++;
        changed();
    }
    internal void Stop() => _stop?.Cancel();
    internal void Select(AppAiModelOption model)
    {
        if (!Active || Locked || _choice == null || !Admitted(model)) return;
        _seats[(int)_choice.Role] = _choice with { Model = model, Enabled = true };
        _choice = null;
        Publish("");
    }
    internal object? Item(object item, string path)
    {
        if (item is Seat seat && _seats.Any(s => ReferenceEquals(s, seat)))
            return path switch
            {
                "Id" => seat.Role.ToString(), "Label" => seat.Label, "Selected" => seat == _choice,
                _ => null
            };
        if (item is Report result && _reports.Any(r => ReferenceEquals(result, r)))
            return path switch
            {
                "Id" => result.Step.Title, "Label" => result.Step.Title,
                "Selected" => result == _selected, _ => null
            };
        return null;
    }
    internal object? Value(string key) => key switch
    {
        "Workforce" => Active,
        "WorkforceIdle" => Active && !Locked && !_finished,
        "WorkforceSeats" => _seats.ToArray(),
        "WorkforceRoutes" => RouteSummary(),
        "WorkforceChoice" => _choice == null ? "" : $"Choose for {_choice.Role}",
        "WorkforceChoosing" => Choosing,
        "WorkforceOptional" => Allowed("TeamDisable"),
        "WorkforceInclude" => _include,
        "WorkforceCanInclude" => !Choosing && _seats[(int)Role.Developer].Enabled,
        "WorkforceCanReuse" => Allowed("TeamReuse"),
        "WorkforceNotice" => _elapsed.IsRunning ? $"{_notice} · {(long)_elapsed.Elapsed.TotalSeconds}s" : _notice,
        "WorkforceHasNotice" => _notice.Length > 0,
        "WorkforceReview" => _target != null && !Busy && !_finished,
        "WorkforceSummary" => _target == null ? "" :
            UsesCloud ? $"{_steps.Length} turns · Cloud providers receive the brief and prior reports" +
                (_draft == null ? "" : " and the listed 9UI values") + ". Charges may apply." :
                $"{_steps.Length} local turns, one at a time · " + (_draft == null ? "Brief and project details" :
                    $"{_draft.Values.Count} editable {(_draft.Values.Count == 1 ? "value" : "values")} from {_draft.Path} and project details"),
        "WorkforceValues" => _draft == null ? "" : string.Join("\n", _draft.Values.Select(v => $"#{v.Id} · {v.Property}   {v.Value}")),
        "WorkforceShowValues" => _draft != null && !Busy && !_finished,
        "WorkforceBrief" => _brief,
        "WorkforceStart" => UsesCloud ? (_attempt > 0 ? "Resume with cloud" : "Start with cloud") :
            _attempt > 0 || _reports.Count != 0 ? "Resume team" : "Start team",
        "WorkforceCanStart" => Allowed("TeamStart"),
        "WorkforceCanReview" => CanReview,
        "WorkforcePause" => Allowed("TeamPause"),
        "WorkforceCanStop" => Busy,
        "WorkforceCanReset" => !Busy && (_target != null || _finished),
        "WorkforceResetLabel" => _finished ? "New brief" : "Edit brief",
        "WorkforceReports" => _reports.ToArray(),
        "WorkforceHasReports" => _reports.Count > 0,
        "WorkforceDetails" => _selected == null ? "" :
            $"Model report  ·  {_selected.Step.Member} · {_seats[(int)_selected.Step.Member].Model?.DisplayName} · Attempt {_selected.Attempt} · {(long)_selected.Elapsed.TotalSeconds}s\n" +
            (_selected.Step.Member == Role.Developer && _reviewedChanges != null
                ? "Proposed changes\n" + _reviewedChanges : _selected.Answer),
        "WorkforceHasProposal" => _finished && _proposal != null,
        "WorkforceDiff" => _proposal?.Review ?? "",
        "WorkforceCanApply" => Allowed("TeamApply"),
        "WorkforceComposer" => !_finished && _target == null,
        _ => null
    };

    internal bool Allowed(string command) => command == "TeamToggle" ? !Busy && (_target == null || _finished) :
        Active && command switch
        {
            "TeamSeat" => !Locked && !_finished,
            "TeamReuse" => !Locked && !_finished && !Choosing && _seats[0].Model is { } model && Admitted(model) &&
                _seats.Any(s => s.Enabled && s.Model != model),
            "TeamDisable" => !Locked && !_finished && _choice is { Role: not Role.Coordinator, Enabled: true } &&
                _seats.Count(s => s.Enabled) > 2,
            "TeamInclude" => !Locked && !_finished && !Choosing && _seats[(int)Role.Developer].Enabled,
            "TeamReview" => CanReview,
            "TeamStart" => !Busy && _target != null && !_finished,
            "TeamStop" => Busy,
            "TeamPause" => Busy && !_pause && !_finished && _target != null && _reports.Count + 1 < _steps.Length,
            "TeamReport" => _reports.Count > 0,
            "TeamApply" => !Busy && _finished && _proposal != null && _target != null,
            "TeamReset" => !Busy && (_target != null || _finished),
            _ => false
        };

    internal async Task DispatchAsync(string command, object? parameter, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Allowed(command)) return;
        switch (command)
        {
            case "TeamToggle":
                if (Active && _finished && bar.Prompt == _brief) bar.Prompt = "";
                Active = !Active;
                _choice = null;
                Publish(_notice);
                if (Active) await RefreshCloudAsync(token);
                break;
            case "TeamSeat":
                if (parameter is not Seat seat || !_seats.Any(s => ReferenceEquals(s, seat))) return;
                _choice = seat == _choice ? null : seat;
                Publish("");
                break;
            case "TeamReuse":
                foreach (var item in _seats.Where(s => s.Enabled))
                    _seats[(int)item.Role] = item with { Model = _seats[0].Model };
                Publish("");
                break;
            case "TeamDisable":
                _seats[(int)_choice!.Role] = new Seat(_choice.Role, null, false);
                if (_choice.Role == Role.Developer) _include = false;
                _choice = null;
                Publish("");
                break;
            case "TeamInclude": _include = !_include; Publish(""); break;
            case "TeamReport":
                if (parameter is Report report && _reports.Any(r => ReferenceEquals(report, r)))
                { _selected = report; Publish(_notice); }
                break;
            case "TeamReset":
                if (_finished && bar.Prompt == _brief) bar.Prompt = "";
                _target = null; _draft = null; _proposal = null; _selected = null; _reviewedChanges = null;
                _reports.Clear(); _steps = []; _attempt = 0; _finished = _pause = _include = false;
                _brief = "";
                Publish("");
                break;
            case "TeamPause": _pause = true; Publish("Pausing after this turn…"); break;
            case "TeamStop": Stop(); break;
            default: await RunCommandAsync(command, token); break;
        }
    }

    private async Task RunCommandAsync(string command, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _stop = stop;
        _pause = false;
        var message = "Check the open project and selected models, then try again.";
        Publish(command == "TeamReview" ? "Checking access…" : "Checking the current draft…");
        try
        {
            await run(async ct =>
            {
                try
                {
                    if (command == "TeamReview")
                    {
                        var brief = bar.Prompt;
                        if (brief.Length > 4000 || DeveloperWorkforceRedaction.ContainsSecret(brief))
                        { message = "Use a brief under 4,000 characters without credentials."; return; }
                        var current = capture();
                        if (current == null) { message = "Return to the current Build project and check the draft."; return; }
                        await CheckAsync(current, ct);
                        Draft? draft = null;
                        if (_include)
                        {
                            if (current is { EditablePath: { } path, Text: { } text })
                                draft = await Task.Run(() => Inspect(path, text, ct), ct);
                            if (draft == null)
                            { message = "Open a small editable 9UI draft, or turn off Include 9UI values."; return; }
                        }
                        ct.ThrowIfCancellationRequested();
                        if (current != capture() || bar.Prompt != brief) { message = "Your draft changed. Review again."; return; }
                        _steps = Schedule(_seats.Where(s => s.Enabled).Select(s => s.Role), draft != null);
                        _brief = brief;
                        _draft = draft;
                        _target = current;
                        message = "Review who receives the brief. Only you can apply a proposal.";
                        return;
                    }
                    if (_target is not { } expected) return;
                    await CheckAsync(expected, ct);
                    if (command == "TeamApply" && _proposal is { } proposal)
                    {
                        var result = await apply(expected, proposal, ct);
                        if (result.Changed) { _proposal = null; _target = null; _draft = null; }
                        message = result.Message;
                        return;
                    }
                    if (command != "TeamStart") return;
                    if (bar.Prompt != _brief)
                    { message = "The request changed. Edit the brief and review it again."; return; }
                    while (_reports.Count < _steps.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        var step = _steps[_reports.Count];
                        var route = _seats[(int)step.Member].Model!;
                        Publish($"{step.Member} · {step.Title}   {_reports.Count + 1} of {_steps.Length}  ·  {route.DisplayName}");
                        _attempt++;
                        string? answer;
                        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                        clock.Tick += OnTick;
                        _elapsed.Restart();
                        clock.Start();
                        try { answer = await AskAsync(expected, route, Request(step, _brief, _reports, _draft), ct); }
                        finally { clock.Stop(); clock.Tick -= OnTick; _elapsed.Stop(); }
                        void OnTick(object? sender, EventArgs args) => changed();
                        await CheckAsync(expected, ct);
                        if (answer == null)
                        {
                            message = route.IsLocal
                                ? $"{step.Member} could not finish. Check {route.DisplayName} and resume or edit the brief."
                                : $"{step.Member} couldn’t get a response. Check the connection, key and model ID in Add model. If the connection changed, edit the brief and refresh models.";
                            return;
                        }
                        if (step.Member == Role.Developer && _draft is { } draft)
                        {
                            _proposal = await Task.Run(() => Validate(draft, answer, ct), ct);
                            _reviewedChanges = _proposal?.Review;
                        }
                        ct.ThrowIfCancellationRequested();
                        if (capture() != expected) throw new TargetChangedException();
                        _selected = new Report(step, answer, _attempt, _elapsed.Elapsed);
                        _reports.Add(_selected);
                        _attempt = 0;
                        if (_pause && _reports.Count < _steps.Length)
                        { message = $"Paused after {step.Title}. {_reports.Count} of {_steps.Length} turns complete."; return; }
                    }
                    _finished = true;
                    message = _proposal != null ? "Awaiting your review. The draft is unchanged." :
                        _draft == null ? "Review complete. No files changed." : "Review complete. No valid 9UI changes to apply.";
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                { message = _target == null ? "Cancelled." : "Stopped. Your brief and completed turns are kept in this tab."; }
                catch (Exception error) when (error is TargetChangedException or UnauthorizedAccessException)
                { message = "The project, draft or permissions changed. Return to the original or review a new brief."; }
                catch (Exception error) when (error is not OutOfMemoryException)
                { message = "Build could not verify this step. Check the project and selected models."; }
            }, stop.Token);
        }
        catch (OperationCanceledException) { message = "Stopped."; }
        catch (ObjectDisposedException) { message = "This workbench has closed."; }
        finally
        {
            _stop = null;
            Publish(message);
        }
    }

    private sealed class TargetChangedException : Exception;
    private async ValueTask<AppAiContextSnapshot> CheckAsync(Target expected, CancellationToken token)
    {
        var snapshot = await context.CaptureAsync(token);
        token.ThrowIfCancellationRequested();
        if (snapshot.AppId != "dev" || snapshot.DocumentId != expected.Project || snapshot.Revision != expected.Revision ||
            snapshot.HostState != "ReadOnly" || await Dispatcher.UIThread.InvokeAsync(capture) != expected)
            throw new TargetChangedException();
        return snapshot;
    }

    private sealed class ReadOnlyTurn(DeveloperWorkforceSession session, Target expected) : IAppAiContext, IAppAiActions
    {
        public ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken token) => session.CheckAsync(expected, token);
        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken token) =>
            new(AppAiActionResult.Rejected("Team reports have no action permissions.", "team-read-only"));
    }

    private async Task<string?> AskAsync(Target expected, AppAiModelOption route, string prompt, CancellationToken token)
    {
        if (!Admitted(route) || prompt.Length > 24000) return null;
        var bound = new ReadOnlyTurn(this, expected);
        FloatingAiBarState CreateTurn()
        {
            if (route.IsLocal) return factory.Create(bound, bound);
            if (cloud == null || factory is not HavenOS.Home.Core.HomeAppAiServices home || !_seats.Any(s =>
                s.Enabled && ReferenceEquals(s.Model, route)) || _target != expected || !Busy)
                throw new UnauthorizedAccessException();
            var picked = _remote.Single(r => ReferenceEquals(r.Option, route));
            return home.CreateReviewedWorkforceTurn(bound, bound, route, picked.Name, prompt,
                ct => cloud.AdmitAsync(picked, ct));
        }
        using var turn = CreateTurn();
        turn.SetReadOnly();
        await turn.RefreshModelsAsync(token);
        if (!turn.Models.Contains(route) || turn.Models.Count(m => m.Id == route.Id) != 1 ||
            !await turn.SelectModelAsync(route.Id, token) || turn.ModelSelection?.ModelId != route.Id) return null;
        turn.Prompt = prompt;
        await turn.SubmitAsync(token);
        token.ThrowIfCancellationRequested();
        if (turn.RequestState != AppAiRequestState.Completed || turn.Turns.Count != 1 ||
            turn.Turns[0].ModelSelection?.ModelId != route.Id || turn.Turns[0].AccessMode != AppAiAccessMode.ReadOnly)
            return null;
        var answer = turn.Response.Trim();
        return answer.Length is > 0 and <= 3600 && !DeveloperWorkforceRedaction.ContainsSecret(answer) ? answer : null;
    }
}
