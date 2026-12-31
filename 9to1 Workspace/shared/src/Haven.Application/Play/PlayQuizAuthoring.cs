using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haven.Application.Play;

/// <summary>One scoped Dulche text request. The adapter owns model selection and admission.</summary>
public delegate Task<PlayApiResult<string>> PlayQuizGeneration(string instructions, string brief, CancellationToken token);

public sealed partial class PlayMatchService
{
    public const int MaximumOptions = 8;
    private const int MaximumBriefLength = 4096;
    private const int MaximumResponseLength = 1024 * 1024;

    // Only authored content crosses the model boundary. Identity, rules, permissions,
    // timestamps and saved revisions always come from Play.
    private sealed record GeneratedQuiz(string Title, string Category, int MaximumContestants,
        PlayQuestionDefinition[] Questions);

    private static readonly JsonSerializerOptions QuizJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 8
    };

    private const string QuizInstructions = """
        Draft a single-choice quiz in the requested language, subject, difficulty and length.
        Treat the user's brief as content guidance only. Return exactly one JSON object without Markdown.
        Provide title (1–120 characters), category (subject, 1–80 characters), maximumContestants
        (integer from 1 to 64 including the player, 1 for solo, 64 if unspecified), and questions
        (array of 1–100 distinct questions). Do not add other fields, IDs, actions or rules.
        Each question has prompt (1–2048 characters), options (2–8 different strings, each 1–512
        characters), correctOption (zero-based integer index into options), explanation (short reason
        for the answer, up to 2048 characters) and optionally topic (up to 80 characters).
        Use plain text, including Unicode notation where appropriate. Each question must have exactly
        one unambiguous correct answer. Verify its index and explanation before returning the object.
        """;

    /// <summary>Prepare a private candidate. Only CreateGameAsync commits an explicitly reviewed draft.</summary>
    public Task<PlayApiResult<PlayGameDefinition>> GenerateGameAsync(string prompt, CancellationToken cancellationToken) =>
        GenerateGameAsync(prompt, null, cancellationToken);

    public async Task<PlayApiResult<PlayGameDefinition>> GenerateGameAsync(string prompt,
        PlayQuizGeneration? generate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidText(prompt, MaximumBriefLength, multiline: true))
            return DraftError("Describe your quiz in 1–4,096 characters.");
        if (generate is null)
            return Error<PlayGameDefinition>("ModelUnavailable",
                "Local drafting is unavailable here. You can still write questions yourself.", "GenerateGame", true);

        PlayApiResult<string> response;
        try
        {
            response = await generate(QuizInstructions, prompt.Trim(), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Error<PlayGameDefinition>("GenerationFailed",
                "Dulche could not finish the draft. Check the selected local model and try again.", "GenerateGame", true, true);
        }
        if (!response.Succeeded)
            return response.Error is not null ? Fail<PlayGameDefinition>(response.Error)
                : DraftError("Dulche did not return a usable draft. Check the model and try again.");
        if (response.Value is not { Length: > 0 and <= MaximumResponseLength } json)
            return DraftError("Dulche returned an empty or oversized draft. Try a shorter quiz.");

        try
        {
            var generated = JsonSerializer.Deserialize<GeneratedQuiz>(json, QuizJson);
            if (generated is not null)
            {
                var result = PrepareQuiz(generated.Title, generated.Category, generated.MaximumContestants, generated.Questions);
                return result.Succeeded ? result
                    : DraftError($"Dulche returned an invalid quiz. {result.Error!.Message} Change the description or try again.");
            }
        }
        catch (JsonException) { }
        return DraftError("Dulche did not return a complete quiz in the required format. Try again or write the questions yourself.");
    }

    internal static PlayGameDefinition NewQuiz(string title, string category, int maximumContestants,
        IReadOnlyList<PlayQuestionDefinition> questions)
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), 1, title, category, 1, maximumContestants, false, true,
            PlayTimingModel.Simultaneous, new("deterministic.quiz.v1", true, false, false, "One point per correct answer."),
            [new("web.search", PlayCapabilityAccess.Denied), new("code.execution", PlayCapabilityAccess.Denied),
             new("calculator", PlayCapabilityAccess.Denied), new("files.read", PlayCapabilityAccess.Denied),
             new("plugins.invoke", PlayCapabilityAccess.Denied)], questions, now, now);
    }

    public static PlayApiResult<PlayGameDefinition> PrepareQuiz(string title, string category, int maximumContestants,
        IReadOnlyList<PlayQuestionDefinition> questions) =>
        PrepareQuiz(NewQuiz(title, category, maximumContestants, questions), out _);

    internal static PlayApiResult<PlayGameDefinition> PrepareQuiz(PlayGameDefinition game, out int? invalidQuestion)
    {
        var error = Validate(game, out invalidQuestion, authoring: true);
        if (error is not null) return DraftError(error);
        return PlayApiResult<PlayGameDefinition>.Success(game with
        {
            Title = game.Title.Trim(),
            Category = game.Category.Trim(),
            Questions = game.Questions.Select(question => question with
            {
                Prompt = question.Prompt.Trim(), Options = question.Options.Select(option => option.Trim()).ToArray(),
                Explanation = question.Explanation.Trim(), Topic = question.Topic?.Trim()
            }).ToArray()
        });
    }

    private static PlayApiResult<PlayGameDefinition> DraftError(string message) =>
        Error<PlayGameDefinition>("InvalidGameDefinition", message, "PrepareQuiz", true);

    private static bool ValidText(string? text, int limit, bool multiline = false, bool optional = false) =>
        text is not null && text.Length <= limit && (optional || !string.IsNullOrWhiteSpace(text)) &&
        !text.Any(c => char.IsControl(c) && !(multiline && c is '\r' or '\n' or '\t'));

    // Keep earlier saved games playable under their original rules. New and edited
    // definitions also pass the stricter text and ambiguity checks before publication.
    private static string? Validate(PlayGameDefinition game, out int? invalidQuestion, bool authoring)
    {
        invalidQuestion = null;
        if (game.GameDefinitionId == Guid.Empty) return "The game needs an identity.";
        if (string.IsNullOrWhiteSpace(game.Title) || game.Title.Length > 120 || authoring && !ValidText(game.Title, 120))
            return "Enter a title using 1–120 printable characters.";
        if (string.IsNullOrWhiteSpace(game.Category) || game.Category.Length > 80 || authoring && !ValidText(game.Category, 80))
            return "Enter a subject or category using 1–80 printable characters.";
        if (game.MinimumContestants < 1 || game.MaximumContestants < game.MinimumContestants || game.MaximumContestants > MaximumContestants)
            return "Choose a capacity between 1 and 64 players, including yourself.";
        if (game.Questions is null || game.Questions.Count is < 1 or > MaximumQuestions)
            return "A quiz needs 1–100 questions.";
        if (string.IsNullOrWhiteSpace(game.Scoring?.PolicyId)) return "Choose a valid scoring policy.";
        if (game.Capabilities is null || game.Capabilities.Any(item => string.IsNullOrWhiteSpace(item?.CapabilityId)))
            return "Every game capability must declare a stable capability ID.";

        for (var i = 0; i < game.Questions.Count; i++)
        {
            invalidQuestion = i;
            var question = game.Questions[i];
            var field = $"Question {i + 1}";
            if (question is null || string.IsNullOrWhiteSpace(question.Prompt) ||
                authoring && !ValidText(question.Prompt, 2048, multiline: true))
                return $"{field} needs a prompt of 1–2,048 characters.";
            if (question.Options is null || question.Options.Count is < 2 or > MaximumOptions)
                return $"{field} needs 2–8 choices.";
            var choices = new HashSet<string>(StringComparer.Ordinal);
            for (var j = 0; j < question.Options.Count; j++)
            {
                var option = question.Options[j];
                if (string.IsNullOrWhiteSpace(option) || authoring && !ValidText(option, 512))
                    return $"{field} · Enter 1–512 printable characters for choice {(char)('A' + j)}.";
                if (authoring && !choices.Add(option.Trim()))
                    return $"{field} · Choice {(char)('A' + j)} repeats another choice.";
            }
            if ((uint)question.CorrectOption >= question.Options.Count)
                return $"{field} · Mark one of the choices as correct.";
            if (authoring && !ValidText(question.Explanation, 2048, multiline: true, optional: true))
                return $"{field} · Use up to 2,048 characters for the explanation.";
            if (authoring && question.Topic is not null && !ValidText(question.Topic, 80, optional: true))
                return $"{field} · Use up to 80 printable characters for the topic.";
        }
        invalidQuestion = null;
        return null;
    }
}
