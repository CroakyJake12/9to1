using System.Text.Json;
using Haven.Application.Play;

namespace Haven.Core.Tests;

public sealed class PlayQuizAuthoringTests
{
    [Theory]
    [InlineData("Mathematics", "Find the derivative of x².", "2x", "x", "Apply the power rule.")]
    [InlineData("Cartography", "Which line marks 0° latitude?", "Equator", "Prime meridian", "The prime meridian marks longitude.")]
    [InlineData("Music theory", "How many semitones make an octave?", "12", "7", "An octave spans twelve semitones.")]
    [InlineData("Español", "¿Cuál es el plural de lápiz?", "lápices", "lápizes", "La z cambia a c.")]
    public async Task ManualAndGeneratedDraftsShareReviewPersistenceAndScoring(
        string subject, string prompt, string answer, string distractor, string explanation)
    {
        using var files = new PlayTestLibrary();
        var matches = new PlayMatchService(files.Open());
        var editor = new PlayQuizEditor();
        var title = $"{subject} practice";
        editor.SetTitle(title);
        editor.SetCategory(subject);
        editor.SetCapacity(3);
        editor.SetPrompt(prompt);
        editor.SetOption(0, distractor);
        editor.SetOption(1, answer);
        editor.MarkCorrect(1);
        editor.SetExplanation(explanation);
        var manual = editor.Review();
        Assert.True(manual.Succeeded, manual.Error?.Message);

        var brief = $"Write one question about {subject} for me and two opponents.";
        var json = JsonSerializer.Serialize(new
        {
            title, category = subject, maximumContestants = 3,
            questions = new[] { new { prompt, options = new[] { distractor, answer }, correctOption = 1, explanation } }
        });
        string? sent = null;
        var generated = await editor.GenerateAsync(matches, brief, (_, request, _) =>
        {
            sent = request;
            return Task.FromResult(PlayApiResult<string>.Success(json));
        }, default);
        Assert.Equal(brief, sent);
        Assert.True(generated.Succeeded, generated.Error?.Message);
        Assert.Equal(JsonSerializer.Serialize(manual.Value!.Questions), JsonSerializer.Serialize(generated.Value!.Questions));
        Assert.NotEqual(manual.Value.GameDefinitionId, generated.Value.GameDefinitionId);
        Assert.Null(generated.Value.GenerationPrompt);
        Assert.Equal(subject, editor.Game.Category);
        Assert.Equal(3, editor.Game.MaximumContestants);
        Assert.All(editor.Game.Capabilities, rule => Assert.Equal(PlayCapabilityAccess.Denied, rule.Access));
        Assert.Empty((await matches.ListGamesAsync(default)).Value!);
        Assert.Empty((await matches.ListMatchesAsync(0, 10, default)).Value!);

        editor.Undo();
        Assert.Equal(manual.Value.GameDefinitionId, editor.Game.GameDefinitionId);
        editor.Redo();
        editor.SetTitle("Revised " + title);
        var review = editor.Review();
        Assert.True(review.Succeeded);
        Assert.Equal(title, generated.Value.Title);
        foreach (var game in new[] { manual.Value, review.Value! })
        {
            var saved = await matches.CreateGameAsync(game, default);
            Assert.True(saved.Succeeded, saved.Error?.Message);
            var reopened = new PlayMatchService(files.Open());
            var browse = await reopened.GetGameAsync(game.GameDefinitionId, null, default);
            Assert.Equal(game.Title, browse.Value!.Title);
            Assert.Equal(-1, browse.Value.Questions[0].CorrectOption);
            Assert.Empty(browse.Value.Questions[0].Explanation);

            var start = await reopened.StartMatchAsync(game.GameDefinitionId, new(ReviewedRevision: game.Revision), default);
            Assert.True(start.Succeeded, start.Error?.Message);
            var live = start.Value!;
            var human = Assert.Single(live.Contestants);
            var submitted = await reopened.SubmitAnswerAsync(live.MatchId, human.ContestantId, 1, 0, default);
            Assert.True(submitted.Succeeded);
            Assert.Equal(0, Assert.Single(submitted.Value!.Contestants).Score);
            var revealed = await reopened.ResolveRoundAsync(live.MatchId, 0, default);
            Assert.True(revealed.Succeeded);
            Assert.Equal(1, Assert.Single(revealed.Value!.Contestants).Score);
            Assert.Equal(explanation, revealed.Value.PinnedGame.Questions[0].Explanation);
        }
    }

    [Fact]
    public async Task ExistingLibraryStillScoresItsPinnedRevisionWithoutDisclosingTheOldBriefOrFutureTopics()
    {
        using var files = new PlayTestLibrary();
        var store = files.Open();
        var game = PlayMatchService.PrepareQuiz("Saved quiz", "Quiz", 1,
            [new("First", ["One", "Two"], 0, "Reason"), new("Second", ["Three", "Four"], 1, "", "Next topic")]).Value!;
        // Earlier revisions allowed longer prompts and persisted the generation brief.
        var saved = game with
        {
            Revision = 3, GenerationPrompt = "Private instructions",
            Questions = [game.Questions[0] with { Prompt = new string('a', 2049) }, game.Questions[1]]
        };
        await store.SetAsync(PlayMatchService.StateKey, new PlayLibraryV1(1, [saved], [], [], [], 0), default);
        var service = new PlayMatchService(files.Open());
        var browse = Assert.Single((await service.ListGamesAsync(default)).Value!);
        Assert.Null(browse.GenerationPrompt);
        Assert.True((await service.ValidateGameAsync(saved.GameDefinitionId, 3, default)).Succeeded);
        var start = await service.StartMatchAsync(saved.GameDefinitionId, new(ReviewedRevision: 3), default);
        Assert.True(start.Succeeded, start.Error?.Message);
        var match = start.Value!;
        Assert.Null(match.PinnedGame.GenerationPrompt);
        Assert.Null(match.PinnedGame.Questions[1].Topic);
        Assert.Empty(match.PinnedGame.Questions[1].Prompt);
        var updated = await service.UpdateGameAsync(game with { Title = "Changed" }, 3, default);
        Assert.Equal(4, updated.Value!.Revision);
        var stale = await service.StartMatchAsync(saved.GameDefinitionId, new(ReviewedRevision: 3), default);
        Assert.Equal("RevisionConflict", stale.Error!.Code);

        var reloaded = new PlayMatchService(files.Open());
        var human = Assert.Single(match.Contestants);
        Assert.True((await reloaded.SubmitAnswerAsync(match.MatchId, human.ContestantId, 0, 0, default)).Succeeded);
        var revealed = (await reloaded.ResolveRoundAsync(match.MatchId, 0, default)).Value!;
        Assert.Equal(3, revealed.GameRevision);
        Assert.Equal(saved.Title, revealed.PinnedGame.Title);
        Assert.Equal(1, Assert.Single(revealed.Contestants).Score);
        Assert.Equal("Next topic", revealed.PinnedGame.Questions[1].Topic);
        var library = await files.Open().GetAsync<PlayLibraryV1>(PlayMatchService.StateKey, default);
        Assert.Equal(saved.GenerationPrompt, library!.Games[0].GenerationPrompt);
    }

    [Fact]
    public async Task LateModelReplyCannotOverwriteAnEditedDraft()
    {
        using var files = new PlayTestLibrary();
        var matches = new PlayMatchService(files.Open());
        var editor = new PlayQuizEditor();
        var pending = new TaskCompletionSource<PlayApiResult<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = editor.GenerateAsync(matches, "Make a workshop quiz", (_, _, _) => pending.Task, default);
        editor.SetTitle("New work");
        pending.SetResult(PlayApiResult<string>.Success(ValidResponse));
        var result = await generation;
        Assert.Equal("DraftChanged", result.Error!.Code);
        Assert.Equal("New work", editor.Game.Title);
        Assert.Empty((await matches.ListGamesAsync(default)).Value!);
    }

    [Fact]
    public void EditorKeepsAnswerIndicesAndNavigatesToTheInvalidQuestion()
    {
        var editor = new PlayQuizEditor();
        Assert.False(editor.HasChanges);
        Assert.False(editor.Review().Succeeded);
        editor.SetTitle("  Outdoor skills  ");
        editor.SetPrompt("Choose a shelter.");
        editor.SetOption(0, "Rain");
        editor.SetOption(1, "Wind");
        editor.AddOption();
        editor.SetOption(2, "Tent");
        editor.MarkCorrect(2);
        editor.RemoveOption(0);
        Assert.Equal(1, editor.Question.CorrectOption);
        Assert.Equal("Tent", editor.Question.Options[editor.Question.CorrectOption]);
        editor.AddOption();
        editor.RemoveOption(1);
        Assert.Equal(-1, editor.Question.CorrectOption);
        editor.Undo();
        editor.Undo();
        Assert.Equal(1, editor.Question.CorrectOption);

        editor.AddQuestion();
        editor.Select(0);
        var invalid = editor.Review();
        Assert.False(invalid.Succeeded);
        Assert.Contains("Question 2", invalid.Error!.Message);
        Assert.Equal(1, editor.Index);
        editor.SetPrompt("What measures direction?");
        editor.SetOption(0, "Compass");
        editor.SetOption(1, "Ruler");
        editor.MarkCorrect(0);
        editor.SetTopic("Navigation");
        editor.MoveQuestion(0);
        Assert.Equal("Navigation", editor.Question.Topic);
        editor.RemoveQuestion();
        Assert.Single(editor.Game.Questions);
        editor.Undo();
        var reviewed = editor.Review();
        Assert.True(reviewed.Succeeded);
        Assert.Equal("Outdoor skills", reviewed.Value!.Title);
        Assert.Equal(0, reviewed.Value.Questions[0].CorrectOption);
        Assert.Equal(1, reviewed.Value.Questions[1].CorrectOption);
        editor.SetOption(0, "Changed");
        Assert.Equal("Compass", reviewed.Value.Questions[0].Options[0]);
    }

    private const string ValidResponse = """
        {"title":"Tools","category":"Craft","maximumContestants":4,"questions":[{"prompt":"Which tool cuts?","options":["Saw","Mallet"],"correctOption":0,"explanation":"A saw has teeth."}]}
        """;

    [Fact]
    public async Task MalformedOrOverprivilegedRepliesNeverReplaceOrPublishTheDraft()
    {
        using var files = new PlayTestLibrary();
        var matches = new PlayMatchService(files.Open());
        var editor = new PlayQuizEditor();
        editor.SetTitle("Keep me");
        var draft = editor.Game;
        const string valid = ValidResponse;
        foreach (var invalid in new[]
        {
            "", "not JSON", "{}", "null", valid + " extra",
            valid.Replace("\"title\":", "\"title\":\"Other\",\"title\":"),
            valid.Replace("\"title\":", "\"capabilities\":[],\"title\":"),
            valid.Replace("\"prompt\":", "\"command\":\"Save\",\"prompt\":"),
            valid.Replace("\"correctOption\":0,", ""),
            valid.Replace("\"correctOption\":0", "\"correctOption\":2"),
            valid.Replace("\"correctOption\":0", "\"correctOption\":\"0\""),
            valid.Replace("\"Mallet\"", "null"),
            valid.Replace("\"Mallet\"", "\" Saw \""),
            valid.Replace("\"maximumContestants\":4", "\"maximumContestants\":65"),
            valid.Replace("\"options\":[\"Saw\",\"Mallet\"]", "\"options\":[]"),
            """{"title":"Tools","category":"Craft","maximumContestants":2,"questions":[null]}"""
        })
        {
            var result = await editor.GenerateAsync(matches, "Make a workshop quiz", (_, _, _) =>
                Task.FromResult(PlayApiResult<string>.Success(invalid)), default);
            Assert.False(result.Succeeded, invalid);
            Assert.Equal("InvalidGameDefinition", result.Error!.Code);
            Assert.Same(draft, editor.Game);
        }
        Assert.Empty((await matches.ListGamesAsync(default)).Value!);
    }

    [Fact]
    public async Task MissingModelFailureAndCancellationHaveNoFallbackOrPartialWrite()
    {
        using var files = new PlayTestLibrary();
        var matches = new PlayMatchService(files.Open());
        var editor = new PlayQuizEditor();
        editor.SetTitle("My work");
        var before = editor.Game;
        const string prompt = "Write a quiz about weather.";
        Assert.Equal("ModelUnavailable", (await editor.GenerateAsync(matches, prompt, null, default)).Error!.Code);
        Assert.Equal("GenerationFailed", (await editor.GenerateAsync(matches, prompt, (_, _, _) =>
            throw new InvalidOperationException("private diagnostic"), default)).Error!.Code);
        var calls = 0;
        using var stop = new CancellationTokenSource();
        Task<PlayApiResult<string>> Stop(string instructions, string brief, CancellationToken token)
        {
            ++calls;
            stop.Cancel();
            return Task.FromResult(PlayApiResult<string>.Success("{}"));
        }
        Assert.False((await editor.GenerateAsync(matches, "   ", Stop, default)).Succeeded);
        Assert.False((await editor.GenerateAsync(matches, new string('a', 4097), Stop, default)).Succeeded);
        Assert.Equal(0, calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editor.GenerateAsync(matches, prompt, Stop, stop.Token));
        Assert.Equal(1, calls);
        Assert.Same(before, editor.Game);
        Assert.Empty((await matches.ListGamesAsync(default)).Value!);
    }

    [Fact]
    public async Task DefinitionBoundaryRejectsInvalidOrAmbiguousRoundsAndNeverTruncates()
    {
        using var files = new PlayTestLibrary();
        var matches = new PlayMatchService(files.Open());
        var question = new PlayQuestionDefinition("Which colour?", ["Red", "Blue"], 1, "The sky.");
        var valid = PlayMatchService.PrepareQuiz("Colours", "Art", 64, [question]).Value!;
        foreach (var broken in new[]
        {
            valid with { Title = "   " }, valid with { Category = "Bad\0text" }, valid with { Scoring = null! },
            valid with { MaximumContestants = 65 }, valid with { Questions = [] },
            valid with { Questions = Enumerable.Repeat(question, 101).ToArray() }, valid with { Questions = [null!] },
            valid with { Questions = [question with { Prompt = new string('x', 2049) }] },
            valid with { Questions = [question with { Options = ["yes", " yes "] }] },
            valid with { Questions = [question with { Options = ["yes", ""] }] },
            valid with { Questions = [question with { Options = ["yes", new string('x', 513)] }] },
            valid with { Questions = [question with { Options = Enumerable.Range(1, 9).Select(i => i.ToString()).ToArray() }] },
            valid with { Questions = [question with { CorrectOption = -1 }] }
        })
        {
            var result = await matches.CreateGameAsync(broken, default);
            Assert.False(result.Succeeded);
            Assert.Equal("InvalidGameDefinition", result.Error!.Code);
        }
        Assert.Empty((await matches.ListGamesAsync(default)).Value!);
        var many = Enumerable.Range(1, 100).Select(i => question with { Prompt = $"Prompt {i}" }).ToArray();
        var largest = PlayMatchService.PrepareQuiz("Colours", "Art", 64, many);
        Assert.True(largest.Succeeded);
        Assert.Equal(100, largest.Value!.Questions.Count);
    }
}
