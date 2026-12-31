using System.ComponentModel;
using System.Text.Json;
using System.IO;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Application.Play;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Play;

public sealed partial class PlayPage : CuiContainerControl, ILocalWorkspaceContent, IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiSceneReadiness, INotifyPropertyChanged
{
    private readonly CuiSceneHost _host = new();
    private readonly PlaySessionService _sessions;
    private readonly GenerativeUiEventRouter _router;
    private PlayMatchService Matches => _sessions.Matches;
    private Task<CuiSceneAvailability>? _show;
    private string _page = "Games", _filter = "All", _search = "", _prompt = "", _status = "";
    private IReadOnlyList<PlayGameDefinition> _games = [];
    private IReadOnlyList<PlayMatchSnapshot> _matches = [];
    private IReadOnlyList<PlaySessionSummary> _recent = [];
    private PlayGameDefinition? _draft, _setup;
    private PlayMatchSnapshot? _match;
    private PlayContestantView? _view;
    private PlaySessionSnapshot? _active;
    private Guid _startId;
    private bool _busy, _rules, _leaders, _submitting;
    private string _quizName = "";
    private int? _choice, _selectedSquare, _seek;

    internal CuiThemePreferenceContext? InterfaceTheme { get; init; }
    internal WorkspaceAction? RunInTab { get; init; }
    internal Func<CancellationToken, Task<bool>>? AdmitLibrary { get; init; }
    internal Func<CancellationToken, Task>? OpenDraft { get; init; }
    private readonly DesktopOriginalWorkLifetime _work;
    private bool _retiring, _confirmDiscard;
    internal Task? OriginalClose => _work.OriginalClose;
    internal bool CanClose => !_busy && !EditingQuiz && _work.HasQuiescentOriginalLedger;
    private bool EditingQuiz => (_page is "Compose" or "Test") && (_prompt.Length != 0 || _quizName.Length != 0);

    bool ILocalWorkspaceContent.CanLeave => PreparePlayClose();
    internal bool PreparePlayClose()
    {
        if (_busy || _work.IsRetiring) return false;
        if (!EditingQuiz) return CanClose;
        _confirmDiscard = true;
        Notify();
        return false;
    }

    public void Deactivate()
    {
        // The alternate shell also calls this on a reversible tab switch.
        _clock.Stop();
        if (RunInTab is not null) RequestRetirement();
    }

    private Task StopPlayAsync()
    {
        _retiring = true;
        _clock.Stop();
        _stop?.Cancel();
        return Task.CompletedTask;
    }

    Task ILocalWorkspaceContent.FinishAsync() => CloseAsync();
    public void DemandExternalOriginalRetirementJoin() => _work.DemandExternalClose();
    public void RequestRetirement() => _work.RequestRetirement();
    public Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();
    public Task CloseAsync() => CloseAndDrainAsync();
    public override void Dispose() => RequestRetirement();

    public PlayPage(PlaySessionService sessions, GenerativeUiEventRouter router, IPlayDulcheTurns? turns = null)
        : base("Overlay")
    {
        _work = new(StopPlayAsync, ReleasePlayAsync);
        _sessions = sessions;
        _router = router;
        _turns = turns;
        _clock.Tick += (_, _) => { if (Expired) _clock.Stop(); Notify(); };
        AttachedToVisualTree += (_, _) => { SyncClock(); Notify(); };
        DetachedFromVisualTree += (_, _) => _clock.Stop();
        AddChild(_host);
    }

    public event EventHandler? CreateRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;
    private void Notify() => PropertyChanged?.Invoke(this, new(null));

    public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "Play", "Play is available."));
    }

    public Task ActivateAsync(CancellationToken cancellationToken) =>
        _work.RunAsync(original => original.AwaitAsync(ActivatePlayAsync(cancellationToken)));

    private async Task ActivatePlayAsync(CancellationToken cancellationToken)
    {
        if (_show is null || _show.IsCanceled || _show.IsFaulted)
        {
            using var stream = typeof(PlayPage).Assembly.GetManifestResourceStream("Haven.Desktop.Play.cui")
                ?? throw new InvalidDataException("Play scene missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Play.cui");
            _show = _host.ShowAsync(new("app.play", "Play", "Play", document, this, this, this)
            {
                ThemePreference = InterfaceTheme,
                IsPublicationCurrent = () => !_retiring
            }, cancellationToken);
        }
        var ready = await _show;
        if (ready.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(ready.Message);
        if (Home) await ExecuteAsync("Home", null, cancellationToken);
        else SyncClock();
    }

    private async Task ReleasePlayAsync()
    {
        try
        {
            if (_thinking is not null) await _thinking;
        }
        finally
        {
            try { await _host.CloseOriginalAsync(); }
            finally
            {
                _host.Dispose();
                base.Dispose();
            }
        }
    }

    private bool Home => _page is "Games" or "Continue" or "Results";
    private bool Finished => _match?.Status is PlayMatchStatus.Completed or PlayMatchStatus.Cancelled
        || _active?.Status == PlaySessionStatus.Completed;
    private bool Expired => _match?.MatchState.Deadline is DateTimeOffset deadline && DateTimeOffset.UtcNow >= deadline;
    private bool CanReveal => _seek is null && _match?.Status == PlayMatchStatus.Active
        && (_match.MatchState.Phase == PlayRoundPhase.Resolving || Expired);
    private QuizGameState? Quiz => _active?.Kind == PlayExperienceKind.Quiz ? _sessions.ReadQuiz(_active) : null;
    private ChessGameState? Chess => _active?.Kind == PlayExperienceKind.Chess ? _sessions.ReadChess(_active) : null;

    private sealed record Row(string Id, string Name, string Detail = "", string Action = "", int Index = 0,
        bool Selected = false, bool Playable = false, Row[]? Cells = null) : ICuiBindingContext
    {
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Id" => Id, "Name" => Name, "Detail" => Detail, "Action" => Action,
                "Selected" => Selected, "Playable" => Playable, "Cells" => Cells, "Column" => Index % 8,
                "Shaded" => (Index + Index / 8) % 2 == 1,
                _ => null
            };
            return value is not null;
        }
    }

    private IEnumerable<Row> Library()
    {
        if (_page == "Games")
        {
            if (_filter != "Quiz") yield return new("chess", "Chess", "Strategy · White against a local opponent · Untimed", "Play chess");
            if (_filter != "Strategy")
            {
                yield return new("quiz", "Quick quiz", $"Solo · {_sessions.Questions.Count} questions · One point per correct answer", "Play quiz");
                foreach (var game in _games)
                    yield return new($"game-{game.GameDefinitionId}", game.Title,
                        $"{game.Category} · {Rounds(game.Questions.Count)} · {game.MinimumContestants}–{game.MaximumContestants} players · Revision {game.Revision} · {game.CreatedAt.LocalDateTime:g}", "Review setup");
            }
            yield break;
        }
        foreach (var item in _recent.Where(item => (item.Status == PlaySessionStatus.Completed) == (_page == "Results")))
            yield return new($"local-{item.Id}", item.Title, $"{item.Subtitle} · {item.UpdatedAt.LocalDateTime:g}",
                _page == "Results" ? "View result" : "Continue");
        foreach (var match in _matches.Where(match => match.Status != PlayMatchStatus.Lobby &&
            (match.Status is PlayMatchStatus.Completed or PlayMatchStatus.Cancelled) == (_page == "Results")))
            yield return new($"match-{match.MatchId}", match.PinnedGame.Title,
                $"{match.Status} · {match.MatchState.Reveals.Count}/{match.PinnedGame.Questions.Count} rounds · {match.UpdatedAt.LocalDateTime:g}",
                _page == "Results" ? "View result" : "Open match");
    }

    private Row[] Items() => Library().Where(item => (item.Name + " " + item.Detail)
        .Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();

    private (string Prompt, IReadOnlyList<string> Options)? Question()
    {
        if (Finished || _seek.HasValue) return null;
        if (_page == "Test" && _draft is not null)
            return (_draft.Questions[0].Prompt, _draft.Questions[0].Options);
        if (Quiz is { } quiz && (uint)quiz.QuestionIndex < quiz.Questions.Count)
            return (quiz.Questions[quiz.QuestionIndex].Prompt, quiz.Questions[quiz.QuestionIndex].Options);
        if (_match?.Status == PlayMatchStatus.Active && !Expired && _view is { HasSubmitted: false, Prompt: { Length: > 0 }, Options.Count: >= 2 })
            return (_view.Prompt, _view.Options);
        return null;
    }

    private string ChoiceKey => _match is not null ? $"{_match.MatchId}-{_match.MatchState.RoundIndex}"
        : _active is not null ? $"{_active.Id}-{Quiz?.QuestionIndex}" : $"{_draft?.GameDefinitionId}";

    private Row[] Choices() => Question()?.Options.Select((name, index) =>
        new Row($"answer-{ChoiceKey}-{index}", $"{(char)('A' + index)}   {name}", Index: index, Selected: _choice == index)).ToArray() ?? [];

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Title" => _match?.PinnedGame.Title ?? _active?.Title ?? _setup?.Title ?? (_page is "Compose" or "Test" ? "Create a game" : "Play"),
            "Status" => _status, "HasStatus" => _status.Length > 0, "Search" => _search,
            "Prompt" => _prompt, "QuizName" => _quizName, "CanClear" => _search.Length > 0,
            "Home" => Home, "Away" => !Home, "CanCreate" => Home && (OpenDraft is not null || CreateRequested is not null),
            "ConfirmDiscard" => _confirmDiscard,
            "Games" or "Continue" or "Results" or "Setup" => _page == path,
            "Quiz" or "Strategy" or "All" => _filter == path,
            "Items" => Items(), "Empty" => !Items().Any(), "Compose" => _page is "Compose" or "Test",
            "Valid" => _draft is not null, "Summary" => Summary(), "HasSummary" => !Home,
            "Startable" => Startable, "MayAdd" => MayAdd, "CanPick" => MayAdd && _turns?.CanPick == true, "Opponents" => Opponents(),
            "Timed" => _limit is not null, "Untimed" => _limit is null,
            "CanThink" => CanThink && _turns?.Available == true && _stop is null,
            "Thinking" => _stop is not null,
            "Question" => Question() is not null, "QuestionText" => Question()?.Prompt ?? "",
            "Choices" => Choices(), "CanSubmit" => !_busy && _choice.HasValue && Question() is not null,
            "DraftState" => _submitting ? "Submitting…" : _choice is int index ? $"{(char)('A' + index)} selected · Not submitted" : "No answer selected",
            "HasBoard" => Chess is not null, "Ranks" => Board(), "Files" => Files,
            "ShowMatchControls" => _match is not null || _setup is not null || _active is not null,
            "ShowStatus" => _page is "Compose" or "Test" or "Setup" or "Match" || _status.Length > 0,
            "CanReveal" => CanReveal, "Next" => !Finished && _match is not null && _seek.HasValue,
            "CanPause" => _match?.Status == PlayMatchStatus.Active && !_seek.HasValue && !CanReveal,
            "CanResume" => _match?.Status == PlayMatchStatus.Paused,
            "Refreshable" => _match is not null && !Finished && !_seek.HasValue,
            "ShowRules" => _match is not null || _setup is not null, "Rules" => _rules,
            "RuleText" => MatchRules(),
            "Competitive" => _match is not null && !Finished, "Leaders" => _leaders || Finished && _match is not null,
            "Leaderboard" => Leaderboard(), "Again" => Finished || _active is not null,
            "History" => Finished || _seek.HasValue, "Turns" => Turns(), "Evidence" => Evidence(),
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_retiring || _busy || (path is "Prompt" or "QuizName") && _page is not ("Compose" or "Test")) return false;
        var text = value as string ?? "";
        if ((path == "Search" && _search == text) || (path == "Prompt" && _prompt == text)) return true;
        if (path == "Search") _search = text;
        else if (path is "Prompt" or "QuizName")
        {
            if (path == "QuizName")
            {
                if (text == _quizName) return true;
                _quizName = text;
            }
            else _prompt = text;
            _confirmDiscard = false;
            _draft = null;
            _choice = null;
            _page = "Compose";
            _status = "";
        }
        else return false;
        Notify();
        return true;
    }

    public bool? IsActionAvailable(string command) => !_retiring && (!_busy || command == "Stop" && _stop is not null);

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
        Task Run() => _work.RunAsync(original => original.AwaitAsync(ExecuteAsync(command, parameter, cancellationToken)));
        return new ValueTask(RunInTab is null || command == "Stop" ? Run() : RunInTab(Run));
    }

    private async Task ExecuteAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
        if (_retiring) return;
        if (command == "Stop") { _stop?.Cancel(); return; }
        if (_busy) return;
        _busy = true;
        if (command == "Think" && CanThink && _turns is { Available: true } turns && _match is { } current)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _thinking = RunOpponentsAsync(current, turns, _stop);
            Notify();
            return;
        }
        _submitting = command == "Submit";
        _status = "";
        Notify();
        try
        {
            var token = cancellationToken;
            if (AdmitLibrary is not null && command is ("Home" or "Games" or "Continue" or "Results" or "DiscardQuiz" or "Save" or "Start"
                or "Again" or "Submit" or "Reveal" or "Next" or "Refresh" or "Pause" or "Resume" or "Open" or "Square") &&
                !await AdmitLibrary(token))
                throw new PlayException("Review storage access in Settings under Security & Privacy, then reopen Play.");
            switch (command)
            {
                case "ClearSearch" when Home: _search = ""; break;
                case "KeepQuiz": _confirmDiscard = false; break;
                case "DiscardQuiz" when _confirmDiscard:
                    _quizName = _prompt = "";
                    goto case "Home";
                case "Home" when EditingQuiz:
                    _confirmDiscard = true;
                    break;
                case "Games": case "Continue": case "Results": case "Home":
                    Reset(command is "Results" or "Continue" ? command : "Games");
                    await LoadLibraryAsync(token);
                    break;
                case "All": case "Quiz": case "Strategy":
                    _filter = command;
                    break;
                case "Open" when parameter is Row item && Items().Contains(item):
                    await OpenAsync(item.Id, token);
                    break;
                case "Create" when Home:
                    if (OpenDraft is not null) await OpenDraft(token);
                    else CreateRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case "Compose": Reset("Compose"); break;
                case "Validate" when _page is "Compose" or "Test":
                    var name = _quizName.Trim();
                    if (name.Length > 120 || name.Any(char.IsControl))
                        throw new PlayException("Use up to 120 printable characters for the quiz name.");
                    var definition = Require(PlayMatchService.PrepareQuiz(_prompt));
                    _draft = name.Length == 0 ? definition : definition with { Title = name };
                    _choice = null;
                    _page = "Compose";
                    _status = $"Validated · {_draft.Title} · {Rounds(_draft.Questions.Count)} · Not saved";
                    break;
                case "Test" when _draft is not null:
                    _choice = null;
                    _page = "Test";
                    break;
                case "Save" when _draft is not null:
                    Review(Require(await Matches.CreateGameAsync(_draft, token)));
                    _quizName = _prompt = "";
                    _status = "Game saved to Play.";
                    break;
                case "Pick" when MayAdd && _turns?.CanPick == true:
                    if (await _turns!.PickAsync(token) is { } opponent)
                    {
                        if (!Supported(opponent) || opponent.AgentId is Guid id && _opponents.Any(p => p.AgentId == id))
                            throw new PlayException("Choose a different eligible opponent.");
                        _opponents.Add(opponent);
                        _startId = Guid.NewGuid();
                    }
                    break;
                case "Temporary" when MayAdd:
                    var slot = 1;
                    while (_opponents.Any(p => p.DisplayName == $"Opponent {slot}" ||
                        p.DisplayName.StartsWith($"Opponent {slot} · ", StringComparison.Ordinal))) slot++;
                    var temporary = await _turns!.TemporaryAsync($"Opponent {slot}", token);
                    if (temporary is not { Kind: PlayContestantKind.SessionAgent } || !Supported(temporary))
                        throw new PlayException("Choose an available local model in the top bar before adding a temporary opponent.");
                    _opponents.Add(temporary);
                    _startId = Guid.NewGuid();
                    break;
                case "Remove" when parameter is Row row && Opponents().Contains(row):
                    _opponents.RemoveAt(row.Index);
                    _startId = Guid.NewGuid();
                    break;
                case "Timed": case "Untimed":
                    _limit = command == "Timed" ? TimeSpan.FromMinutes(1) : null;
                    _startId = Guid.NewGuid();
                    break;
                case "Start" when Startable && _setup is { } game:
                    await StartReviewedAsync(game, token);
                    break;
                case "Again" when _match is { } previous && Finished:
                    Review(Require(await Matches.GetGameAsync(previous.GameDefinitionId, null, token)));
                    _limit = previous.MatchState.SubmissionLimit;
                    _opponents.AddRange(previous.Contestants.Where(c => c.Kind != PlayContestantKind.Human).Select(Input));
                    break;
                case "Again" when _active is not null:
                    await OpenSessionAsync(await _sessions.RestartAsync(_active.Id, token), token);
                    break;
                case "Rules": _rules = !_rules; break;
                case "Ranks": _leaders = !_leaders; break;
                case "Answer" when parameter is Row answer && Choices().Contains(answer):
                    _choice = answer.Index;
                    break;
                case "Submit" when _choice is int selection && Question() is not null:
                    if (_page == "Test" && _draft is not null)
                    {
                        var question = _draft.Questions[0];
                        _status = (selection == question.CorrectOption ? "Correct. " : "Not quite. ") + question.Explanation;
                        _page = "Compose";
                        _choice = null;
                    }
                    else if (_match is not null && _view is not null)
                        await OpenMatchAsync(Require(await Matches.SubmitAnswerAsync(_match.MatchId, _view.ContestantId,
                            selection, _view.QuestionIndex, token)), token);
                    else if (_active is not null && Quiz is { } quiz && await RouteAsync("play.quiz.answer", "quiz-options",
                        new { sessionId = _active.Id, answerIndex = selection, questionIndex = quiz.QuestionIndex }, GenUiEventSource.User, token))
                        await ReloadSessionAsync(_active.Id, token);
                    break;
                case "Reveal" when _match is not null && CanReveal:
                    var index = _match.MatchState.RoundIndex;
                    await OpenMatchAsync(Require(await Matches.ResolveRoundAsync(_match.MatchId, index, token)), token);
                    _seek = index;
                    break;
                case "Next" when !Finished && _match is not null:
                    if (_match.MatchState.Phase == PlayRoundPhase.Revealed)
                        await OpenMatchAsync(Require(await Matches.NextRoundAsync(_match.MatchId, _match.MatchState.RoundIndex, token)), token);
                    else _seek = null;
                    break;
                case "Seek" when parameter is Row turn && Turns().Contains(turn):
                    _seek = turn.Index;
                    break;
                case "Pause" when _match is not null && !CanReveal:
                    await OpenMatchAsync(Require(await Matches.PauseMatchAsync(_match.MatchId, token)), token);
                    break;
                case "Resume" when _match is not null:
                    await OpenMatchAsync(Require(await Matches.ResumeMatchAsync(_match.MatchId, token)), token);
                    break;
                case "Refresh" when _match is not null:
                    await OpenMatchAsync(Require(await Matches.GetMatchAsync(_match.MatchId, token)), token);
                    break;
                case "Square" when parameter is Row square && square.Playable:
                    await MoveAsync(square.Index, token);
                    break;
            }
        }
        catch (PlayException error) { _status = error.Message; }
        catch (OperationCanceledException) { _status = "Cancelled. Reopen the game to check its latest state."; }
        catch (Exception) { _status = "Play couldn’t finish that action. Reopen the game and try again."; }
        finally { _submitting = _busy = false; Notify(); }
    }

    private sealed class PlayException(string message) : Exception(message) { }
    private static T Require<T>(PlayApiResult<T> result) => result.Succeeded
        ? result.Value! : throw new PlayException(result.Error?.Message ?? "The game is unavailable.");

    private void Reset(string page)
    {
        _clock.Stop();
        _opponents.Clear();
        _limit = null;
        _page = page;
        _confirmDiscard = false;
        _draft = _setup = null;
        _active = null;
        _match = null;
        _view = null;
        _choice = _selectedSquare = _seek = null;
        _rules = _leaders = false;
    }

    private async Task LoadLibraryAsync(CancellationToken token)
    {
        _recent = await _sessions.GetRecentAsync(token);
        _games = Require(await Matches.ListGamesAsync(token));
        var matches = new List<PlayMatchSnapshot>();
        while (true)
        {
            var page = Require(await Matches.ListMatchesAsync(matches.Count, 100, token));
            matches.AddRange(page);
            if (page.Count < 100) break;
        }
        _matches = matches;
    }

    private async Task OpenAsync(string id, CancellationToken token)
    {
        if (id == "chess") await OpenSessionAsync(await _sessions.StartChessAsync(token), token);
        else if (id == "quiz") await OpenSessionAsync(await _sessions.StartQuizAsync(token), token);
        else if (_games.FirstOrDefault(game => $"game-{game.GameDefinitionId}" == id) is { } game) Review(game);
        else if (_recent.FirstOrDefault(item => $"local-{item.Id}" == id) is { } local) await ReloadSessionAsync(local.Id, token);
        else if (_matches.FirstOrDefault(item => $"match-{item.MatchId}" == id) is { } match)
            await OpenMatchAsync(Require(await Matches.GetMatchAsync(match.MatchId, token)), token);
    }

    private void Review(PlayGameDefinition game)
    {
        Reset("Setup");
        _setup = game;
        _rules = true;
        _startId = Guid.NewGuid();
    }

    private async Task OpenMatchAsync(PlayMatchSnapshot match, CancellationToken token)
    {
        var preserve = _match?.MatchId == match.MatchId && _match.MatchState.RoundIndex == match.MatchState.RoundIndex;
        var choice = preserve ? _choice : null;
        Reset("Match");
        _match = match;
        SyncClock();
        if (Finished || match.MatchState.Phase == PlayRoundPhase.Revealed && match.Status == PlayMatchStatus.Active)
            _seek = match.MatchState.Reveals.LastOrDefault()?.QuestionIndex;
        else if (match.Contestants.FirstOrDefault(item => item.Kind == PlayContestantKind.Human && item.IsEligible) is { } human)
        {
            _view = Require(await Matches.GetContestantViewAsync(match.MatchId, human.ContestantId, token));
            if (!_view.HasSubmitted) _choice = choice;
        }
    }

    private async Task ReloadSessionAsync(Guid id, CancellationToken token) =>
        await OpenSessionAsync(await _sessions.GetAsync(id, token) ?? throw new PlayException("This session is unavailable."), token);

    private async Task OpenSessionAsync(PlaySessionSnapshot session, CancellationToken token)
    {
        Reset("Session");
        _active = session;
        if (Finished) _seek = session.Turns?.LastOrDefault()?.Index;
        else if (Chess is { WhiteToMove: false, Result: "playing" } state && _sessions.ChooseLocalChessOpponentMove(state) is { } move
            && await RouteAsync("play.chess.move", "chess-board", new { sessionId = session.Id, turn = session.Turns?.Count ?? 0, from = move.From, to = move.To }, GenUiEventSource.Agent, token))
            _active = await _sessions.GetAsync(session.Id, token);
    }

    private async Task MoveAsync(int square, CancellationToken token)
    {
        if (_active is null || Finished || Chess is not { WhiteToMove: true, Result: "playing" } state) return;
        if (_selectedSquare is int from && _sessions.GetLegalChessMoves(state, from).Contains(square))
        {
            if (await RouteAsync("play.chess.move", "chess-board", new { sessionId = _active.Id, turn = _active.Turns?.Count ?? 0, from, to = square }, GenUiEventSource.User, token))
                await ReloadSessionAsync(_active.Id, token);
        }
        else _selectedSquare = _selectedSquare != square && char.IsUpper(state.Board[square])
            && _sessions.GetLegalChessMoves(state, square).Count > 0 ? square : null;
    }

    internal static string? FormatQuizFeedback(QuizGameState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.LastAnswerCorrect is not bool correct || state.Questions.Count == 0)
            return null;

        var answeredIndex = state.Completed ? state.QuestionIndex : state.QuestionIndex - 1;
        if (answeredIndex < 0 || answeredIndex >= state.Questions.Count)
            return null;

        var explanation = state.Questions[answeredIndex].Explanation?.Trim() ?? string.Empty;
        var result = correct ? "Correct." : "Not quite.";
        return string.IsNullOrWhiteSpace(explanation) ? result : result + " " + explanation;
    }
    private async Task<bool> RouteAsync(string actionId, string componentId, object payload, GenUiEventSource source, CancellationToken token)
    {
        if (_active is null) return false;
        var origin = new GenUiOrigin(Guid.Empty, PlaySessionService.AppTargetKey, null, _active.Id);
        var semanticEvent = new GenUiEvent(Guid.NewGuid(), GenUiEventType.ActionInvoked, DateTimeOffset.UtcNow, origin,
            componentId, actionId, _active.Id.ToString("N"), null, null, JsonSerializer.SerializeToElement(payload),
            source, source == GenUiEventSource.Agent ? "Local deterministic Play opponent action." : "Play user interaction.");
        var result = await _router.RouteAsync(semanticEvent,
            new GenUiActionBinding(actionId, GenUiRouteKind.App, PlaySessionService.AppTargetKey, CapabilityRiskClass.Low, false),
            token);
        if (result.Status == GenUiActionStatus.Completed) return true;
        _status = "The move or answer was not accepted. Reopen the game and try again.";
        return false;
    }

    private static readonly Row[] Files = Enumerable.Range(0, 8)
        .Select(i => new Row($"file-{i}", ((char)('a' + i)).ToString(), Index: i)).ToArray();

    private static string PieceGlyph(char piece) => piece switch
    {
        'K' => "♔", 'Q' => "♕", 'R' => "♖", 'B' => "♗", 'N' => "♘", 'P' => "♙",
        'k' => "♚", 'q' => "♛", 'r' => "♜", 'b' => "♝", 'n' => "♞", 'p' => "♟\uFE0E",
        _ => string.Empty
    };

    private static string PieceName(char piece) => char.ToLowerInvariant(piece) switch
    {
        'k' => "king", 'q' => "queen", 'r' => "rook", 'b' => "bishop", 'n' => "knight", 'p' => "pawn", _ => "empty"
    };

    private static string SquareName(int square) => $"{(char)('a' + square % 8)}{8 - square / 8}";

}
