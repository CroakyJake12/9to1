using System.Text.Json;
using Haven.Application.Play;

namespace Haven.Core.Tests;

public sealed class PlayMatchServiceTests
{
    [Fact]
    public async Task ReviewedNaturalLanguageDraftCreatesPinnedInspectableGameAndTenSessionOpponents()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        const string brief = "Make a 15-question A-Level Maths quiz where I compete against 10 AI contestants";
        var response = JsonSerializer.Serialize(new
        {
            title = "Number practice", category = "Maths", maximumContestants = 11,
            questions = Enumerable.Range(1, 15).Select(n => new
            {
                prompt = $"Double {n}.", options = new[] { (2 * n).ToString(), (2 * n + 1).ToString() },
                correctOption = 0, explanation = $"Add {n} to itself."
            })
        });
        var generated = await service.GenerateGameAsync(brief, (_, prompt, _) =>
        {
            Assert.Equal(brief, prompt);
            return Task.FromResult(PlayApiResult<string>.Success(response));
        }, CancellationToken.None);
        Assert.True(generated.Succeeded, generated.Error?.Message);
        Assert.Empty((await service.ListGamesAsync(default)).Value!);
        var saved = await service.CreateGameAsync(generated.Value!, default);
        Assert.True(saved.Succeeded, saved.Error?.Message);
        var game = Assert.IsType<PlayGameDefinition>(saved.Value);
        Assert.Equal(15, game.Questions.Count);
        Assert.Equal(11, game.MaximumContestants);
        Assert.Equal(PlayTimingModel.Simultaneous, game.Timing);
        Assert.True(game.Scoring.Deterministic);
        Assert.All(game.Capabilities, capability => Assert.Equal(PlayCapabilityAccess.Denied, capability.Access));

        var matchResult = await service.StartMatchAsync(game.GameDefinitionId, new PlayMatchConfiguration(SessionAgentCount: 10), CancellationToken.None);
        Assert.True(matchResult.Succeeded, matchResult.Error?.Message);
        var match = Assert.IsType<PlayMatchSnapshot>(matchResult.Value);
        Assert.Equal(game.Revision, match.GameRevision);
        Assert.Equal(11, match.Contestants.Count);
        Assert.All(match.Contestants.Where(item => item.Kind == PlayContestantKind.SessionAgent), item =>
        {
            Assert.Null(item.AgentId);
            Assert.NotNull(item.SessionProfile);
        });

        var publicRead = await service.GetMatchAsync(match.MatchId, CancellationToken.None);
        Assert.True(publicRead.Succeeded);
        Assert.All(publicRead.Value!.PinnedGame.Questions, question => Assert.Equal(-1, question.CorrectOption));
        Assert.Empty(publicRead.Value.MatchState.Submissions);
        var contestantView = await service.GetContestantViewAsync(match.MatchId, match.Contestants[0].ContestantId, CancellationToken.None);
        Assert.True(contestantView.Succeeded);
        Assert.NotNull(contestantView.Value!.Prompt);
        Assert.Equal(game.Questions[0].Options, contestantView.Value.Options);
        Assert.DoesNotContain("CorrectOption", JsonSerializer.Serialize(contestantView.Value));
    }

    [Fact]
    public async Task PersistentAgentReferenceIsPreservedAndIsNotClonedIntoSessionProfile()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        var game = await CreateGameAsync(service, minimum: 2, maximum: 2);
        var agentId = Guid.NewGuid();
        var started = await service.StartMatchAsync(game.GameDefinitionId,
            new PlayMatchConfiguration(ManualContestants: [new(PlayContestantKind.DulcheAgent, "Canonical Agent", agentId, 4)]), CancellationToken.None);

        Assert.True(started.Succeeded, started.Error?.Message);
        var agent = Assert.Single(started.Value!.Contestants, item => item.Kind == PlayContestantKind.DulcheAgent);
        Assert.Equal(agentId, agent.AgentId);
        Assert.Equal(4, agent.AgentDefinitionRevision);
        Assert.Null(agent.SessionProfile);
    }

    [Fact]
    public async Task SimultaneousAnswersStaySealedUntilAllSubmitThenRevealDeterministicScores()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        var game = await CreateGameAsync(service, minimum: 2, maximum: 2);
        var started = await service.StartMatchAsync(game.GameDefinitionId,
            new PlayMatchConfiguration(ManualContestants: [new(PlayContestantKind.SessionAgent, "Opponent")]), CancellationToken.None);
        Assert.True(started.Succeeded, started.Error?.Message);
        var match = started.Value!;
        var human = Assert.Single(match.Contestants, item => item.Kind == PlayContestantKind.Human);
        var opponent = Assert.Single(match.Contestants, item => item.Kind == PlayContestantKind.SessionAgent);

        var first = await service.SubmitAnswerAsync(match.MatchId, human.ContestantId, 1, CancellationToken.None);
        Assert.True(first.Succeeded, first.Error?.Message);
        Assert.Equal(PlayRoundPhase.AwaitingSubmissions, first.Value!.MatchState.Phase);
        var hiddenView = await service.GetContestantViewAsync(match.MatchId, opponent.ContestantId, CancellationToken.None);
        Assert.True(hiddenView.Succeeded);
        Assert.False(hiddenView.Value!.HasSubmitted);
        var publicMatch = await service.GetMatchAsync(match.MatchId, CancellationToken.None);
        Assert.Empty(publicMatch.Value!.MatchState.Submissions);

        var earlyResolve = await service.ResolveRoundAsync(match.MatchId, CancellationToken.None);
        Assert.False(earlyResolve.Succeeded);
        Assert.Equal("ResolutionFailed", earlyResolve.Error!.Code);
        var stillSealed = await service.GetMatchAsync(match.MatchId, CancellationToken.None);
        Assert.Equal(PlayRoundPhase.AwaitingSubmissions, stillSealed.Value!.MatchState.Phase);

        var second = await service.SubmitAnswerAsync(match.MatchId, opponent.ContestantId, 1, CancellationToken.None);
        Assert.True(second.Succeeded, second.Error?.Message);
        var reveal = await service.ResolveRoundAsync(match.MatchId, CancellationToken.None);
        Assert.True(reveal.Succeeded, reveal.Error?.Message);
        Assert.Single(reveal.Value!.MatchState.Reveals);
        Assert.All(reveal.Value.MatchState.Reveals[0].CorrectByContestant.Values, Assert.True);
        Assert.All(reveal.Value.Contestants, item => Assert.Equal(1, item.Score));
    }

    [Fact]
    public async Task IllegalSubmissionDoesNotMutateMatchAndCheckpointReplaySurviveReload()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        var game = await CreateGameAsync(service, minimum: 1, maximum: 1);
        var started = await service.StartMatchAsync(game.GameDefinitionId, new PlayMatchConfiguration(SessionAgentCount: 0), CancellationToken.None);
        Assert.True(started.Succeeded);
        var match = started.Value!;
        var human = Assert.Single(match.Contestants);

        var invalid = await service.SubmitAnswerAsync(match.MatchId, human.ContestantId, 99, CancellationToken.None);
        Assert.False(invalid.Succeeded);
        Assert.Equal("IllegalAction", invalid.Error!.Code);
        var unchanged = await service.GetMatchAsync(match.MatchId, CancellationToken.None);
        Assert.Equal(PlayRoundPhase.Active, unchanged.Value!.MatchState.Phase);
        Assert.Empty(unchanged.Value.MatchState.Submissions);

        var submitted = await service.SubmitAnswerAsync(match.MatchId, human.ContestantId, game.Questions[0].CorrectOption, CancellationToken.None);
        Assert.True(submitted.Succeeded);
        var resolved = await service.ResolveRoundAsync(match.MatchId, CancellationToken.None);
        Assert.True(resolved.Succeeded);
        var checkpoint = await service.CreateCheckpointAsync(match.MatchId, CancellationToken.None);
        Assert.True(checkpoint.Succeeded);
        Assert.Empty(checkpoint.Value!.Snapshot.MatchState.Submissions);

        var reloaded = new PlayMatchService(files.Open());
        var recovered = await reloaded.GetMatchAsync(match.MatchId, CancellationToken.None);
        Assert.True(recovered.Succeeded);
        Assert.Equal(PlayMatchStatus.Completed, recovered.Value!.Status);
        Assert.Single(recovered.Value.MatchState.Reveals);
        var replay = await reloaded.GetReplayAsync(match.MatchId, CancellationToken.None);
        Assert.True(replay.Succeeded);
        Assert.Contains(replay.Value!, item => item.EventType == "MatchStarted");
        Assert.Contains(replay.Value!, item => item.EventType == "SubmissionLocked");
        Assert.Contains(replay.Value!, item => item.EventType == "RoundRevealed");
    }

    [Fact]
    public async Task TeamPrivateStateIsVisibleOnlyToTeamAndSpectatorViewDoesNotExposeIt()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        var game = await CreateGameAsync(service, minimum: 2, maximum: 2, allowsTeams: true);
        var homeTeam = Guid.NewGuid();
        var otherTeam = Guid.NewGuid();
        var started = await service.StartMatchAsync(game.GameDefinitionId,
            new PlayMatchConfiguration(SessionAgentCount: 1, TeamIds: [homeTeam, otherTeam]), CancellationToken.None);
        Assert.True(started.Succeeded);
        var match = started.Value!;
        var home = Assert.Single(match.Contestants, item => item.TeamId == homeTeam);
        var opponent = Assert.Single(match.Contestants, item => item.TeamId == otherTeam);
        var saved = await service.SetTeamPrivateStateAsync(match.MatchId, home.ContestantId, "private clue", CancellationToken.None);
        Assert.True(saved.Succeeded);

        var homeView = await service.GetContestantViewAsync(match.MatchId, home.ContestantId, CancellationToken.None);
        var opposingView = await service.GetContestantViewAsync(match.MatchId, opponent.ContestantId, CancellationToken.None);
        var spectatorView = await service.GetSpectatorViewAsync(match.MatchId, CancellationToken.None);
        Assert.Equal("private clue", homeView.Value!.TeamPrivateState);
        Assert.Null(opposingView.Value!.TeamPrivateState);
        Assert.Null(spectatorView.Value!.TeamPrivateState);
    }

    [Fact]
    public async Task RevisionConflictAndInvalidPaginationReturnStructuredErrors()
    {
        using var files = new PlayTestLibrary();
        var service = new PlayMatchService(files.Open());
        var game = await CreateGameAsync(service, minimum: 1, maximum: 1);
        var updated = await service.UpdateGameAsync(game.GameDefinitionId, game with { Title = "Updated" }, game.Revision, CancellationToken.None);
        Assert.True(updated.Succeeded);
        var conflict = await service.UpdateGameAsync(game.GameDefinitionId, game, game.Revision, CancellationToken.None);
        Assert.False(conflict.Succeeded);
        Assert.Equal("RevisionConflict", conflict.Error!.Code);
        var invalidPage = await service.ListMatchesAsync(-1, 500, CancellationToken.None);
        Assert.False(invalidPage.Succeeded);
        Assert.Equal("InvalidPage", invalidPage.Error!.Code);
    }

    private static async Task<PlayGameDefinition> CreateGameAsync(PlayMatchService service, int minimum, int maximum, bool allowsTeams = false)
    {
        var now = DateTimeOffset.UtcNow;
        var definition = new PlayGameDefinition(Guid.NewGuid(), 1, "Test maths quiz", "Quiz", minimum, maximum, allowsTeams, true,
            PlayTimingModel.Simultaneous, new PlayScoringPolicy("deterministic.maths.v1", true, false, false, "Exact answer checking."),
            [new("web.search", PlayCapabilityAccess.Denied), new("code.execution", PlayCapabilityAccess.Denied), new("calculator", PlayCapabilityAccess.Denied)],
            [new("What is 2 + 2?", ["3", "4", "5"], 1, "2 + 2 = 4.", "Arithmetic")], now, now);
        var result = await service.CreateGameAsync(definition, CancellationToken.None);
        Assert.True(result.Succeeded, result.Error?.Message);
        return Assert.IsType<PlayGameDefinition>(result.Value);
    }
}
