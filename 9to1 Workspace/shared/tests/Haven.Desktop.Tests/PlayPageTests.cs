using CakeOS.Cui.Runtime;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Application.Play;
using Haven.Desktop.Views.Pages.Play;

namespace Haven.Desktop.Tests;

public sealed class PlayPageTests
{
    [Fact]
    public void Quiz_feedback_tracks_the_answered_question_before_and_after_completion()
    {
        var now = DateTimeOffset.UtcNow;
        QuizQuestion[] questions =
        [
            new("First?", ["A", "B"], 1, "The first explanation."),
            new("Second?", ["Yes", "No"], 0, "The final explanation.")
        ];

        Assert.Null(PlayPage.FormatQuizFeedback(new QuizGameState(questions, 0, 0, false, null, now)));
        Assert.Equal("Correct. The first explanation.", PlayPage.FormatQuizFeedback(
            new QuizGameState(questions, 1, 1, false, true, now)));
        Assert.Equal("Not quite. The final explanation.", PlayPage.FormatQuizFeedback(
            new QuizGameState(questions, 1, 1, true, false, now)));
        Assert.Null(PlayPage.FormatQuizFeedback(new QuizGameState(questions, 0, 1, false, false, now)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CUI_authoring_keeps_drafts_private_until_a_permitted_save(bool withDulche)
    {
        using var paths = new LibraryPaths();
        var settings = new VersionedAtomicSettingsStore(paths);
        var handler = new GenUiAppEventHandler();
        var service = new PlaySessionService(settings, handler);
        var router = new GenerativeUiEventRouter([handler], new BoundedGenUiEventAuditSink(), new GenUiInstanceStore());
        var allow = false;
        string? requested = null;
        var page = new PlayPage(service, router)
        {
            AdmitLibrary = _ => Task.FromResult(allow),
            GenerateQuiz = (_, brief, _) =>
            {
                requested = brief;
                return Task.FromResult(PlayApiResult<string>.Success("""
                    {"title":"Signalling","category":"Music","maximumContestants":2,"questions":[
                      {"prompt":"Which sign indicates silence?","options":["Note","Rest"],"correctOption":1,"explanation":"A rest marks a pause."}
                    ]}
                    """));
            }
        };
        object? Read(string path)
        {
            Assert.True(page.TryGetValue(path, out var value), path);
            return value;
        }
        async Task Run(string command, object? parameter = null) => await page.DispatchAsync(command, parameter);
        try
        {
            await page.ActivateAsync(CancellationToken.None);
            await Run("Quiz");
            Assert.Equal(true, Read("Empty"));
            Assert.Contains("No saved quizzes", Assert.IsType<string>(Read("EmptyMessage")));
            await Run("Compose");
            if (withDulche)
            {
                await Run("Brief");
                Assert.True(page.TrySetValue("Prompt", "A question about musical notation"));
                await Run("Generate");
                Assert.Equal("A question about musical notation", requested);
            }
            else
            {
                await Run("Validate");
                Assert.Equal(true, Read("Compose"));
                Assert.True(page.TrySetValue("QuizName", "Routes"));
                Assert.True(page.TrySetValue("Category", "Geography"));
                Assert.True(page.TrySetValue("QuestionPrompt", "Which direction is opposite east?"));
                var choices = Assert.IsAssignableFrom<IEnumerable<ICuiWritableBindingContext>>(Read("Options")).ToArray();
                Assert.True(choices[0].TrySetValue("Text", "North"));
                Assert.True(choices[1].TrySetValue("Text", "West"));
                await Run("MarkCorrect", choices[1]);
                await Run("Validate");
                Assert.False(choices[1].TrySetValue("Text", "Stale edit"));
                Assert.Null(requested);
            }

            Assert.Equal(true, Read("Review"));
            Assert.False(page.CanClose);
            await Run("Home");
            Assert.Equal(true, Read("ConfirmDiscard"));
            await Run("KeepQuiz");
            await Run("Test");
            var answers = Assert.IsAssignableFrom<IEnumerable<object>>(Read("Choices")).ToArray();
            await Run("Answer", answers[1]);
            await Run("Submit");
            Assert.Contains("Correct.", Assert.IsType<string>(Read("Status")));
            Assert.Equal(true, Read("Review"));
            Assert.Empty((await service.Matches.ListGamesAsync(default)).Value!);
            await Run("Save");
            Assert.Equal(true, Read("Review"));
            Assert.Contains("access", Assert.IsType<string>(Read("Status")));
            Assert.Empty((await service.Matches.ListGamesAsync(default)).Value!);
            allow = true;
            await Run("Save");
            Assert.True(Read("Setup") is true, Read("Status") as string);
            var reopened = new PlayMatchService(new VersionedAtomicSettingsStore(paths));
            var stored = Assert.Single((await reopened.ListGamesAsync(default)).Value!);
            Assert.Equal(withDulche ? "Signalling" : "Routes", stored.Title);
            var question = Assert.Single(stored.Questions);
            Assert.Equal(-1, question.CorrectOption);
            Assert.Empty(question.Explanation);
            Assert.Equal(withDulche ? "Rest" : "West", question.Options[1]);

            var match = await reopened.StartMatchAsync(stored.GameDefinitionId, new(ReviewedRevision: stored.Revision), default);
            Assert.True(match.Succeeded, match.Error?.Message);
            var human = Assert.Single(match.Value!.Contestants);
            var submitted = await reopened.SubmitAnswerAsync(match.Value.MatchId, human.ContestantId, 1, 0, default);
            Assert.True(submitted.Succeeded, submitted.Error?.Message);
            var reveal = await reopened.ResolveRoundAsync(match.Value.MatchId, 0, default);
            Assert.True(reveal.Succeeded, reveal.Error?.Message);
            Assert.Equal(1, Assert.Single(reveal.Value!.Contestants).Score);
        }
        finally { await page.CloseAndDrainAsync(); }
    }

    private sealed class LibraryPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Directory.CreateTempSubdirectory("play-page-").FullName;
        public string DatabasePath => Path.Combine(DataDirectory, "data.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() => Directory.Delete(DataDirectory, recursive: true);
    }
}
