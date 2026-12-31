using System.Diagnostics;

namespace HavenOS.Apps.Dev;

/// <summary>Bounded, document-local text history. The editor's original draft owner still applies
/// every transition and owns revisions, review invalidation and recovery. This carries no saved
/// source, permission or review authority. Callers serialize access with their draft owner.</summary>
public sealed class DeveloperDraftHistory
{
    public const int MaximumStates = 100;
    public const int MaximumRetainedCharacters = 8_000_000;
    private readonly int _maximumStates, _maximumCharacters;
    private readonly List<string> _states = [];
    private int _position;
    private long _characters;
    private long _lastInput;
    private int _nextInsertion = -1;

    public DeveloperDraftHistory(string initialText, int maximumStates = MaximumStates,
        int maximumRetainedCharacters = MaximumRetainedCharacters)
    {
        ArgumentNullException.ThrowIfNull(initialText);
        if (maximumStates < 2) throw new ArgumentOutOfRangeException(nameof(maximumStates));
        if (maximumRetainedCharacters < 1) throw new ArgumentOutOfRangeException(nameof(maximumRetainedCharacters));
        _maximumStates = maximumStates; _maximumCharacters = maximumRetainedCharacters;
        Reset(initialText);
    }

    public bool CanUndo(string currentText) { Synchronize(currentText); return _position > 0; }
    public bool CanRedo(string currentText) { Synchronize(currentText); return _position + 1 < _states.Count; }

    public void RecordChange(string previousText, string revisedText) =>
        RecordChange(previousText, revisedText, typing: false);

    public void RecordChange(string previousText, string revisedText, bool typing)
    {
        ArgumentNullException.ThrowIfNull(revisedText); Synchronize(previousText);
        if (StringComparer.Ordinal.Equals(previousText, revisedText)) return;

        // Group adjacent single-character inserts in one typing burst. Line
        // breaks, replacements, multi-character pastes and visual edits keep their own steps.
        var insertion = -1;
        if (typing && revisedText.Length == previousText.Length + 1)
        {
            var start = previousText.AsSpan().CommonPrefixLength(revisedText.AsSpan());
            // Inserting an identical character before an existing run can
            // make the common prefix overshoot the actual caret.
            if (_nextInsertion >= 0 && _nextInsertion < start &&
                previousText.AsSpan(_nextInsertion).SequenceEqual(revisedText.AsSpan(_nextInsertion + 1)))
                start = _nextInsertion;
            if (!char.IsControl(revisedText[start]) && !char.IsSurrogate(revisedText[start]) &&
                previousText.AsSpan(start).SequenceEqual(revisedText.AsSpan(start + 1)))
                insertion = start;
        }
        var now = Stopwatch.GetTimestamp();
        if (insertion >= 0 && _nextInsertion == insertion && _position > 0 &&
            _position == _states.Count - 1 && Stopwatch.GetElapsedTime(_lastInput, now) < TimeSpan.FromSeconds(1))
        {
            _characters += revisedText.Length - _states[_position].Length;
            _states[_position] = revisedText;
        }
        else
        {
            for (var i = _states.Count - 1; i > _position; i--)
            { _characters -= _states[i].Length; _states.RemoveAt(i); }
            _states.Add(revisedText); _characters += revisedText.Length; _position++;
        }
        _nextInsertion = insertion < 0 ? -1 : insertion + 1;
        _lastInput = now;
        // Always retain the complete current draft, even if that one state exceeds the budget.
        // Prune only older history; never truncate text or reject a legitimate editor change.
        while (_states.Count > 1 && (_states.Count > _maximumStates || _characters > _maximumCharacters))
        { _characters -= _states[0].Length; _states.RemoveAt(0); _position--; }
    }

    public bool TryUndo(string currentText, Action<string> applyDraft) => Move(currentText, applyDraft, -1);
    public bool TryRedo(string currentText, Action<string> applyDraft) => Move(currentText, applyDraft, 1);

    private bool Move(string currentText, Action<string> applyDraft, int direction)
    {
        ArgumentNullException.ThrowIfNull(applyDraft); Synchronize(currentText);
        _nextInsertion = -1;
        var next = _position + direction;
        if (next < 0 || next >= _states.Count) return false;
        // A refused/stale owner transition leaves the history cursor unchanged.
        applyDraft(_states[next]); _position = next;
        return true;
    }

    private void Synchronize(string currentText)
    {
        ArgumentNullException.ThrowIfNull(currentText);
        // Recovery/adoption/native edits outside this history cannot resurrect an earlier draft.
        if (!StringComparer.Ordinal.Equals(currentText, _states[_position])) Reset(currentText);
    }
    private void Reset(string text)
    { _nextInsertion = -1; _states.Clear(); _states.Add(text); _position = 0; _characters = text.Length; }
}
