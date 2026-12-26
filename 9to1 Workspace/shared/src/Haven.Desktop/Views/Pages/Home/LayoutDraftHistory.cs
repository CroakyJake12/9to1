namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Bounded previews only. Stepping through the history never commits a
/// layout, navigates, modifies a resource or dispatches the selected action.</summary>
internal sealed class LayoutDraftHistory<T>
{
    private readonly List<T> _undo = [], _redo = [];
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public void Reset() { _undo.Clear(); _redo.Clear(); }

    public void Record(T current)
    {
        Remember(_undo, current);
        _redo.Clear();
    }

    public T Step(T current, bool redo)
    {
        var from = redo ? _redo : _undo;
        if (from.Count == 0) return current;
        Remember(redo ? _undo : _redo, current);
        var result = from[^1];
        from.RemoveAt(from.Count - 1);
        return result;
    }

    private static void Remember(List<T> history, T value)
    {
        if (history.Count == 48) history.RemoveAt(0);
        history.Add(value);
    }
}
