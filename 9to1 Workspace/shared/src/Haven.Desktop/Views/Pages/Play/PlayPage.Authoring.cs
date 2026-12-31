using CakeOS.Cui.Runtime;
using Haven.Application.Play;

namespace Haven.Desktop.Views.Pages.Play;

public sealed partial class PlayPage
{
    internal PlayQuizGeneration? GenerateQuiz { get; init; }

    private PlayQuizEditor _editor = new();
    private Guid _testRun;
    private string TestRunLabel => $"Test {_testRun.ToString("N")[..8]}";
    private string[] _questionNumbers = [];

    // Keep the selector stable while typing into unrelated fields.
    private string[] QuestionNumbers()
    {
        var count = _editor.Game.Questions.Count;
        if (_questionNumbers.Length != count)
            _questionNumbers = Enumerable.Range(1, count).Select(number => $"Question {number} of {count}").ToArray();
        return _questionNumbers;
    }

    private bool Authoring => _page is "Compose" or "Brief" or "Review" or "Test";
    private bool EditingQuiz => Authoring && (_editor.HasChanges || _prompt.Length != 0);
    private static readonly string[] Capacities = Enumerable.Range(1, PlayMatchService.MaximumContestants)
        .Select(count => count == 1 ? "Solo" : $"Up to {count} players").ToArray();

    // A repeat binds its own choice, never a textbox shared by different questions.
    private sealed record OptionRow(PlayPage Owner, Guid Game, int Question, int Index) : ICuiWritableBindingContext
    {
        public bool Current => Owner._page == "Compose" && Owner._editor.Game.GameDefinitionId == Game &&
            Owner._editor.Index == Question && (uint)Index < Owner._editor.Question.Options.Count;

        public bool TryGetValue(string path, out object? value)
        {
            var letter = (char)('A' + Index);
            var correct = Current && Owner._editor.Question.CorrectOption == Index;
            value = path switch
            {
                "Id" => $"{Game}-{Question}-{Index}",
                "Text" => Current ? Owner._editor.Question.Options[Index] : "",
                "Label" => $"Choice {letter}",
                "Mark" => letter.ToString(),
                "MarkLabel" => correct ? $"Choice {letter} is correct" : $"Mark choice {letter} as correct",
                "Correct" => correct,
                "RemoveLabel" => $"Remove choice {letter}",
                "CanRemove" => Current && Owner._editor.CanRemoveOption,
                _ => null
            };
            return value is not null;
        }

        public bool TrySetValue(string path, object? value)
        {
            if (!Current || Owner._retiring || Owner._busy || path != "Text") return false;
            Owner._editor.SetOption(Index, value as string ?? "");
            Owner.QuizEdited();
            return true;
        }
    }

    private object? QuizBinding(string path) => path switch
    {
        "Authoring" => Authoring,
        "Editing" => _page is "Compose" or "Brief",
        "Compose" or "Brief" or "Review" or "Test" => _page == path,
        "Idle" => !_busy,
        "QuizName" => _editor.Game.Title,
        "Category" => _editor.Game.Category,
        "Capacities" => Capacities,
        "Capacity" => _editor.Game.MaximumContestants - 1,
        "QuestionPrompt" => _editor.Question.Prompt,
        "Topic" => _editor.Question.Topic ?? "",
        "Explanation" => _editor.Question.Explanation,
        "Options" => _page == "Compose" ? _editor.Question.Options.Select((_, i) =>
            new OptionRow(this, _editor.Game.GameDefinitionId, _editor.Index, i)).ToArray() : Array.Empty<OptionRow>(),
        "AnswerKey" => _editor.Question.CorrectOption >= 0
            ? $"Correct answer · {(char)('A' + _editor.Question.CorrectOption)}" : "No answer marked",
        "CanAddOption" => _editor.CanAddOption,
        "CanAddQuestion" => _editor.CanAddQuestion,
        "CanRemoveQuestion" => _editor.CanRemoveQuestion,
        "CanUndo" => _editor.CanUndo,
        "CanRedo" => _editor.CanRedo,
        "QuestionNavigation" => _page is "Compose" or "Review",
        "QuestionNumbers" => QuestionNumbers(),
        "QuestionIndex" => _editor.Index,
        "PreviousQuestion" => _editor.Index > 0,
        "MoreQuestions" => _editor.Index + 1 < _editor.Game.Questions.Count,
        "Prompt" => _prompt,
        "LocalUnavailable" => GenerateQuiz is null,
        "CanGenerate" => GenerateQuiz is not null && !_busy && !string.IsNullOrWhiteSpace(_prompt),
        "Generating" => _page == "Brief" && _stop is not null,
        "Replacing" => _editor.HasChanges,
        "DraftLabel" => $"Draft revision {_editor.Game.Revision} · Up to {PlayMatchService.MaximumQuestions} questions",
        "ReviewHeading" => _draft is null ? "" : $"{_draft.Title} · {_draft.Category} · Draft revision {_draft.Revision} · " +
            $"{Rounds(_draft.Questions.Count)} · {Capacities[_draft.MaximumContestants - 1]}",
        "ReviewText" => _draft is null ? "" : ReviewText(_draft.Questions[_editor.Index]),
        _ => null
    };

    private static string ReviewText(PlayQuestionDefinition question)
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(question.Topic)) lines.Add(question.Topic);
        lines.Add(question.Prompt);
        lines.AddRange(question.Options.Select((text, index) => $"{(char)('A' + index)}   {text}"));
        lines.Add($"Correct answer · {(char)('A' + question.CorrectOption)}   {question.Options[question.CorrectOption]}");
        if (question.Explanation.Length > 0) lines.Add(question.Explanation);
        return string.Join("\n\n", lines);
    }

    private bool SetQuizField(string path, object? value)
    {
        if (_page is ("Compose" or "Review") && path == "QuestionIndex" && value is int index)
        {
            if (index == _editor.Index) return true;
            if ((uint)index >= _editor.Game.Questions.Count) return false;
            _editor.Select(index);
            _status = "";
            Notify();
            return true;
        }
        var text = value as string ?? "";
        if (_page == "Brief" && path == "Prompt") _prompt = text;
        else if (_page == "Compose")
        {
            switch (path)
            {
                case "QuizName": _editor.SetTitle(text); break;
                case "Category": _editor.SetCategory(text); break;
                case "Capacity" when value is int selected && (uint)selected < Capacities.Length:
                    _editor.SetCapacity(selected + 1);
                    break;
                case "QuestionPrompt": _editor.SetPrompt(text); break;
                case "Topic": _editor.SetTopic(text); break;
                case "Explanation": _editor.SetExplanation(text); break;
                default: return false;
            }
        }
        else return false;
        QuizEdited();
        return true;
    }

    private void QuizEdited()
    {
        _confirmDiscard = false;
        _draft = null;
        _status = "";
        Notify();
    }

    private async Task AuthorAsync(string command, object? parameter, CancellationToken token)
    {
        _confirmDiscard = false;
        switch (command)
        {
            case "Write" when _page is "Brief" or "Review":
                _draft = null;
                _page = "Compose";
                break;
            case "Brief" when _page == "Compose": _page = "Brief"; break;
            case "Generate" when _page == "Brief":
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    _stop = stop;
                    _status = "Dulche is drafting questions with the selected local model…";
                    Notify();
                    try
                    {
                        _draft = Require(await _editor.GenerateAsync(Matches, _prompt, GenerateQuiz, stop.Token));
                        _page = "Review";
                        _status = "Dulche draft · Check the facts and marked answers before saving.";
                    }
                    catch (OperationCanceledException) { _status = "Drafting stopped. Your earlier work is unchanged."; }
                    finally { _stop = null; }
                }
                break;
            case "PreviousQuestion" when _page is "Compose" or "Review": _editor.Select(_editor.Index - 1); break;
            case "NextQuestion" when _page is "Compose" or "Review": _editor.Select(_editor.Index + 1); break;
            case "Test" when _page == "Review" && _draft is not null:
                _testRun = Guid.NewGuid();
                _choice = null;
                _page = "Test";
                break;
            case "EndTest" when _page == "Test":
                _choice = null;
                _page = "Review";
                break;
            case "Save" when _page == "Review" && _draft is not null:
                Review(Require(await Matches.CreateGameAsync(_draft, token)));
                _status = "Game saved to Play.";
                break;
            default:
                if (_page != "Compose") return;
                switch (command)
                {
                    case "Undo": _editor.Undo(); break;
                    case "Redo": _editor.Redo(); break;
                    case "AddQuestion": _editor.AddQuestion(); break;
                    case "MoveEarlier": _editor.MoveQuestion(_editor.Index - 1); break;
                    case "MoveLater": _editor.MoveQuestion(_editor.Index + 1); break;
                    case "RemoveQuestion": _editor.RemoveQuestion(); break;
                    case "AddOption": _editor.AddOption(); break;
                    case "MarkCorrect" when parameter is OptionRow { Current: true } option: _editor.MarkCorrect(option.Index); break;
                    case "RemoveOption" when parameter is OptionRow { Current: true } option: _editor.RemoveOption(option.Index); break;
                    case "Validate":
                        _draft = Require(_editor.Review());
                        _page = "Review";
                        break;
                }
                break;
        }
    }
}
