using Haven.Application.Play;

namespace Haven.Desktop.Views.Pages.Play;

/// <summary>Owned by the scoped Dulche host. The picker resolves existing identities.
/// Each answer requires a new role-limited request, no tools, memory or external effects.</summary>
public interface IPlayDulcheTurns
{
    bool Available { get; }
    bool CanPick => true;
    Task<PlayContestantInput?> TemporaryAsync(string name, CancellationToken token) =>
        Task.FromResult<PlayContestantInput?>(new(PlayContestantKind.SessionAgent, name));
    Task<PlayContestantInput?> PickAsync(CancellationToken token);
    Task<bool> CanPlayAsync(PlayContestantInput opponent, CancellationToken token);
    Task<int> ChooseOptionAsync(PlayContestantInput opponent, PlayContestantView round, CancellationToken token);
}

public sealed partial class PlayPage
{
    private readonly IPlayDulcheTurns? _turns;
    private readonly List<PlayContestantInput> _opponents = [];
    private TimeSpan? _limit;
    private CancellationTokenSource? _stop;
    private Task? _thinking;
    private readonly Avalonia.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private static bool Supported(PlayContestantInput opponent) => opponent.TeamId is null
        && !string.IsNullOrWhiteSpace(opponent.DisplayName)
        && (opponent.Kind == PlayContestantKind.SessionAgent && opponent.AgentId is null ||
            opponent.Kind == PlayContestantKind.DulcheAgent && opponent.AgentId is Guid id && id != Guid.Empty &&
            opponent.AgentDefinitionRevision is > 0);

    private bool MayAdd => _turns?.Available == true && _setup is { } game && _opponents.Count + 1 < game.MaximumContestants;
    private bool Startable => _setup is { } game && game.MinimumContestants <= _opponents.Count + 1 &&
        _opponents.Count < game.MaximumContestants && (_opponents.Count == 0 || _turns?.Available == true);
    private bool CanThink => _match?.Status == PlayMatchStatus.Active && _view?.HasSubmitted == true &&
        _match.MatchState.Phase == PlayRoundPhase.AwaitingSubmissions && !Expired &&
        _match.Contestants.Any(c => c.IsEligible && c.Kind != PlayContestantKind.Human);

    private Row[] Opponents() => _opponents.Select((input, index) => new Row($"opponent-{index}",
        input.Kind == PlayContestantKind.SessionAgent ? $"{input.DisplayName} · AI for this match"
            : $"{input.DisplayName} · AI · Revision {input.AgentDefinitionRevision}", Index: index)).ToArray();

    private async Task StartReviewedAsync(PlayGameDefinition game, CancellationToken token)
    {
        foreach (var input in _opponents)
        {
            if (_turns?.Available != true || !Supported(input) || !await _turns.CanPlayAsync(input, token))
                throw new PlayException($"{input.DisplayName} is unavailable. Review the contestants.");
        }
        var config = new PlayMatchConfiguration(SubmissionLimit: _limit, ManualContestants: _opponents.ToArray(),
            ReviewedRevision: game.Revision, StartRequestId: _startId, WaitForNextRound: true);
        await OpenMatchAsync(Require(await Matches.StartMatchAsync(game.GameDefinitionId, config, token)), token);
    }

    private static PlayContestantInput Input(PlayContestant contestant) => new(contestant.Kind, contestant.DisplayName,
        contestant.AgentId, contestant.AgentDefinitionRevision, contestant.TeamId)
        { SessionModelPolicy = contestant.SessionProfile?.ModelPolicy };

    private async Task RunOpponentsAsync(PlayMatchSnapshot match, IPlayDulcheTurns turns, CancellationTokenSource owner)
    {
        await Task.Yield();
        try
        {
            var token = owner.Token;
            foreach (var contestant in match.Contestants.Where(item => item.IsEligible && item.Kind != PlayContestantKind.Human))
            {
                var input = Input(contestant);
                if (!turns.Available || !Supported(input) || !await turns.CanPlayAsync(input, token))
                    throw new PlayException("An opponent is unavailable. Reconnect before continuing.");
                var view = Require(await Matches.GetContestantViewAsync(match.MatchId, contestant.ContestantId, token));
                if (view.HasSubmitted) continue;
                if (view.QuestionIndex != match.MatchState.RoundIndex || view.Phase != PlayRoundPhase.AwaitingSubmissions ||
                    view.Prompt is null || view.Deadline <= DateTimeOffset.UtcNow) break;
                _status = $"Waiting for {contestant.DisplayName}…";
                Notify();
                var answer = await turns.ChooseOptionAsync(input, view, token);
                token.ThrowIfCancellationRequested();
                var latest = Require(await Matches.SubmitAnswerAsync(match.MatchId, contestant.ContestantId, answer, view.QuestionIndex, token));
                await OpenMatchAsync(latest, token);
            }
            _status = "";
        }
        catch (OperationCanceledException) { _status = "Stopped. Accepted answers remain sealed."; }
        catch (PlayException error) { _status = error.Message; }
        catch (Exception) { _status = "Opponent turn interrupted. Check the selected model and retry the remaining turns."; }
        finally
        {
            _stop = null;
            owner.Dispose();
            _busy = false;
            Notify();
        }
    }

    private void SyncClock()
    {
        if (_match?.Status == PlayMatchStatus.Active && _match.MatchState.Deadline.HasValue && !Expired)
            _clock.Start();
        else _clock.Stop();
    }
}
