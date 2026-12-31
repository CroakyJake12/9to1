using Haven.Application.Play;

namespace Haven.Desktop.Views.Pages.Play;

public sealed partial class PlayPage
{
    private static string Rounds(int count) => count == 1 ? "1 round" : $"{count} rounds";

    private string MatchRules()
    {
        var limit = _match?.MatchState.SubmissionLimit ?? _limit;
        var timing = limit is TimeSpan duration ? $"{duration.TotalSeconds:g} seconds per round." : "Untimed.";
        return $"{timing} One point per correct answer. Answers stay sealed until everyone answers" +
            (limit is null ? ". " : " or time expires. Only Pause stops the clock. ") +
            "The highest score wins. Equal leaders tie. No tools or outside assistance.";
    }

    private string Summary()
    {
        if (_page == "Test" && _draft is { } preview)
            return $"{TestRunLabel} · Draft revision {preview.Revision} · Question {_editor.Index + 1} · No match or score will be recorded.";
        if (_setup is { } game)
            return $"Setup · {game.Category} · Revision {game.Revision} · {Rounds(game.Questions.Count)} · Capacity {game.MinimumContestants}–{game.MaximumContestants}\n"
                + $"You · {(_opponents.Count == 1 ? "1 AI opponent" : $"{_opponents.Count} AI opponents")} · {(_limit is TimeSpan length ? $"{length.TotalSeconds:g} seconds per round" : "Untimed")}"
                + (Startable ? "" : "\nReview the contestant count and availability before starting.");
        if (_match is { } match)
        {
            var state = match.MatchState;
            var count = match.PinnedGame.Questions.Count;
            if (Finished)
            {
                if (match.Status == PlayMatchStatus.Cancelled) return "Abandoned · No winner";
                if (state.Reveals.Count != count) return $"Ended early · {state.Reveals.Count}/{count} rounds · No winner declared";
                var players = match.Contestants.Where(p => p.IsEligible).ToArray();
                if (players.Length == 0) return "Result unavailable · Missing contestants";
                var best = players.Max(p => p.Score);
                var winners = players.Where(p => p.Score == best).Select(p => p.DisplayName).ToArray();
                return $"Final result · {Rounds(count)} · " + (players.Length == 1 ? $"Solo score {best}/{count}"
                    : (winners.Length == 1 ? "Winner · " : "Tie · ") + string.Join(", ", winners));
            }
            if (_seek is int index) return $"Round {index + 1} resolved";
            if (match.Status == PlayMatchStatus.Paused) return "Paused · Resume to continue.";
            var time = state.Deadline is DateTimeOffset deadline
                ? $"{Math.Max(0, Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalSeconds))} seconds left" : "Untimed";
            var progress = Expired ? "Time expired" : CanThink && _turns?.Available != true
                ? "Submitted · Opponents unavailable. Reconnect to continue." : _view?.HasSubmitted == true ? "Submitted · Answer sealed"
                : Question() is null ? "Answer unavailable · Check your contestant and round" : "One point available";
            return $"Live · {match.PinnedGame.Category} · Revision {match.GameRevision} · Round {state.RoundIndex + 1} of {count} · {time} · {progress}";
        }
        if (Quiz is { } quiz)
            return (quiz.Completed ? $"Final score · {quiz.Score}/{quiz.Questions.Count}" :
                $"Live · Question {quiz.QuestionIndex + 1} of {quiz.Questions.Count} · One point available · Score {quiz.Score}")
                + (quiz.Completed ? "" : "   " + FormatQuizFeedback(quiz));
        if (Chess is { } chess)
            return Finished ? $"Final result · {chess.Result}" : !chess.WhiteToMove ? "Black to move · Reopen to resume."
                : _selectedSquare is int from ? $"{SquareName(from)} selected · Choose a highlighted destination." : "White to move · Select a piece.";
        return "";
    }

    private string Leaderboard()
    {
        if (_match is null) return "";
        var players = _match.Contestants.Where(p => p.IsEligible).OrderByDescending(p => p.Score).ToArray();
        return $"Standings after {Rounds(_match.MatchState.Reveals.Count)}\n" + string.Join("\n", players.Select(player =>
        {
            var rank = 1 + players.Count(p => p.Score > player.Score);
            var role = player.Kind switch
            {
                PlayContestantKind.SessionAgent => " · AI for this match",
                PlayContestantKind.DulcheAgent => " · AI",
                _ => ""
            };
            return $"{rank}.  {player.DisplayName}{role}   {player.Score} {(player.Score == 1 ? "point" : "points")}";
        }));
    }

    private Row[] Turns()
    {
        if (_match is not null)
            return _match.MatchState.Reveals.Select(turn => new Row($"round-{turn.QuestionIndex}", $"Round {turn.QuestionIndex + 1}",
                Index: turn.QuestionIndex, Selected: turn.QuestionIndex == _seek)).ToArray();
        return _active?.Turns?.Select(turn => new Row($"turn-{turn.Index}", turn.Board is null ? $"Question {turn.Index + 1}" : turn.Label,
            Index: turn.Index, Selected: turn.Index == _seek)).ToArray() ?? [];
    }

    private string Evidence()
    {
        const string missing = "No turn record is available for this result.";
        if (_seek is not int index) return missing;
        if (_match is { } match && match.MatchState.Reveals.FirstOrDefault(r => r.QuestionIndex == index) is { } reveal
            && (uint)index < match.PinnedGame.Questions.Count)
        {
            var question = match.PinnedGame.Questions[index];
            if ((uint)question.CorrectOption >= question.Options.Count) return missing;
            var responses = match.Contestants.Where(c => reveal.CorrectByContestant.ContainsKey(c.ContestantId)).Select(c =>
            {
                var response = reveal.AcceptedOptions is null ? "Choice not recorded"
                    : reveal.AcceptedOptions.TryGetValue(c.ContestantId, out var selected) && (uint)selected < question.Options.Count
                        ? question.Options[selected] : "No answer";
                return $"{c.DisplayName} · {response} · {(reveal.CorrectByContestant[c.ContestantId] ? "+1" : "0")}";
            });
            return $"{question.Prompt}\nAnswer · {question.Options[question.CorrectOption]}\n{question.Explanation}\n" + string.Join("\n", responses);
        }
        if (_active?.Turns?.FirstOrDefault(turn => turn.Index == index) is not { } saved) return missing;
        if (Quiz is { } quiz && (uint)index < quiz.Questions.Count && saved.SelectedOption is int answer)
        {
            var question = quiz.Questions[index];
            if ((uint)answer >= question.Options.Count || (uint)question.CorrectIndex >= question.Options.Count) return missing;
            return $"{question.Prompt}\nYou chose {question.Options[answer]} · Answer {question.Options[question.CorrectIndex]} · Score {saved.Score}\n{question.Explanation}";
        }
        return saved.Label;
    }

    private Row[] Board()
    {
        if (Chess is not { } chess) return [];
        var board = _active?.Turns?.FirstOrDefault(turn => turn.Index == _seek)?.Board ?? chess.Board;
        if (board.Length != 64) return [];
        var legal = _selectedSquare is int from ? _sessions.GetLegalChessMoves(chess, from) : Array.Empty<int>();
        return Enumerable.Range(0, 8).Select(rank => new Row($"rank-{rank}", (8 - rank).ToString(), Cells: Enumerable.Range(rank * 8, 8).Select(index =>
        {
            var piece = board[index];
            var color = piece == '.' ? "" : char.IsUpper(piece) ? "White " : "Black ";
            var selected = index == _selectedSquare || legal.Contains(index);
            var glyph = piece == '.' ? (selected ? "•" : "") : PieceGlyph(piece);
            return new Row($"cell-{index}", glyph, $"{SquareName(index)} · {color}{PieceName(piece)}",
                Index: index, Selected: selected, Playable: !Finished && chess.WhiteToMove);
        }).ToArray())).ToArray();
    }
}
