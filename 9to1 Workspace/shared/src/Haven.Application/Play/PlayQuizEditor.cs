namespace Haven.Application.Play;

/// <summary>A private, reversible draft. Test and save consume the same validated snapshot.</summary>
public sealed class PlayQuizEditor
{
    private sealed record Edit(PlayGameDefinition Game, int Question);
    private const int HistoryLimit = 100;
    private readonly List<Edit> _undo = [], _redo = [];
    private readonly PlayGameDefinition _blank = PlayMatchService.NewQuiz("", "Quiz", PlayMatchService.MaximumContestants, [EmptyQuestion()]);
    private Edit _current;
    private string? _typing;

    public PlayQuizEditor() => _current = new(_blank, 0);
    private static PlayQuestionDefinition EmptyQuestion() => new("", ["", ""], -1, "");
    public PlayGameDefinition Game => _current.Game;
    public int Index => _current.Question;
    public PlayQuestionDefinition Question => Game.Questions[Index];
    public bool HasChanges => !ReferenceEquals(Game, _blank);
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;
    public bool CanAddQuestion => Game.Questions.Count < PlayMatchService.MaximumQuestions;
    public bool CanRemoveQuestion => Game.Questions.Count > 1;
    public bool CanAddOption => Question.Options.Count < PlayMatchService.MaximumOptions;
    public bool CanRemoveOption => Question.Options.Count > 2;

    public void Undo() => Restore(_undo, _redo);
    public void Redo() => Restore(_redo, _undo);

    private void Restore(List<Edit> from, List<Edit> to)
    {
        if (from.Count == 0) return;
        to.Add(_current);
        _current = from[^1];
        from.RemoveAt(from.Count - 1);
        _typing = null;
    }

    private void Change(PlayGameDefinition game, int index, string? field = null)
    {
        if (game == Game) return;
        if (field is null || field != _typing)
        {
            if (_undo.Count == HistoryLimit) _undo.RemoveAt(0);
            _undo.Add(_current);
        }
        _redo.Clear();
        _typing = field;
        _current = new(game, index);
    }

    private void ChangeQuestion(PlayQuestionDefinition question, string? field = null)
    {
        if (question == Question) return;
        var questions = Game.Questions.ToArray();
        questions[Index] = question;
        Change(Game with { Questions = questions }, Index, field);
    }

    public void SetTitle(string title) => Change(Game with { Title = title }, Index, nameof(Game.Title));
    public void SetCategory(string category) => Change(Game with { Category = category }, Index, nameof(Game.Category));
    public void SetCapacity(int players)
    {
        if (players is >= 1 and <= PlayMatchService.MaximumContestants)
            Change(Game with { MaximumContestants = players }, Index);
    }

    public void SetPrompt(string text) => ChangeQuestion(Question with { Prompt = text }, nameof(Question.Prompt));
    public void SetTopic(string text) => ChangeQuestion(Question with { Topic = text }, nameof(Question.Topic));
    public void SetExplanation(string text) => ChangeQuestion(Question with { Explanation = text }, nameof(Question.Explanation));

    public void Select(int index)
    {
        if ((uint)index >= Game.Questions.Count) return;
        _typing = null;
        _current = _current with { Question = index };
    }

    public void AddQuestion()
    {
        if (!CanAddQuestion) return;
        var questions = Game.Questions.ToList();
        questions.Insert(Index + 1, EmptyQuestion());
        Change(Game with { Questions = questions.ToArray() }, Index + 1);
    }

    public void MoveQuestion(int destination)
    {
        if ((uint)destination >= Game.Questions.Count || destination == Index) return;
        var questions = Game.Questions.ToList();
        questions.RemoveAt(Index);
        questions.Insert(destination, Question);
        Change(Game with { Questions = questions.ToArray() }, destination);
    }

    public void RemoveQuestion()
    {
        if (!CanRemoveQuestion) return;
        var questions = Game.Questions.ToList();
        questions.RemoveAt(Index);
        Change(Game with { Questions = questions.ToArray() }, Math.Min(Index, questions.Count - 1));
    }

    public void AddOption()
    {
        if (CanAddOption) ChangeQuestion(Question with { Options = [.. Question.Options, ""] });
    }

    public void SetOption(int index, string text)
    {
        if ((uint)index >= Question.Options.Count || Question.Options[index] == text) return;
        var options = Question.Options.ToArray();
        options[index] = text;
        ChangeQuestion(Question with { Options = options }, $"Option{index}");
    }

    public void MarkCorrect(int index)
    {
        if ((uint)index < Question.Options.Count) ChangeQuestion(Question with { CorrectOption = index });
    }

    public void RemoveOption(int index)
    {
        if (!CanRemoveOption || (uint)index >= Question.Options.Count) return;
        var options = Question.Options.ToList();
        options.RemoveAt(index);
        var correct = Question.CorrectOption;
        ChangeQuestion(Question with
        {
            Options = options.ToArray(),
            CorrectOption = correct == index ? -1 : correct > index ? correct - 1 : correct
        });
    }

    public PlayApiResult<PlayGameDefinition> Review()
    {
        _typing = null;
        var result = PlayMatchService.PrepareQuiz(Game, out var invalidQuestion);
        if (invalidQuestion is int index) Select(index);
        return result;
    }

    /// <summary>Keep the previous draft and its selection available through Undo.</summary>
    public async Task<PlayApiResult<PlayGameDefinition>> GenerateAsync(PlayMatchService matches, string prompt,
        PlayQuizGeneration? generate, CancellationToken token)
    {
        var before = _current;
        var result = await matches.GenerateGameAsync(prompt, generate, token);
        token.ThrowIfCancellationRequested();
        if (result.Succeeded)
        {
            if (_current != before)
                return PlayApiResult<PlayGameDefinition>.Failure("DraftChanged",
                    "The draft changed while Dulche was working. Review it and try again.", "9to1.Play", "GenerateGame", true);
            Change(result.Value!, 0);
        }
        return result;
    }
}
