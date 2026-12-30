namespace Haven.Desktop.Views.Pages.Chat;

internal sealed record ChatSceneContextEntry(Guid EntryId, string CategoryLabel, string Title, string Preview, bool IsRemovable);

public sealed partial class ChatComposerBindings
{
    private IReadOnlyList<ChatSceneContextEntry> _contextRows = [];
    private string _contextSummary = "";
    private bool _contextExpanded;
    internal bool ContextDismissed { get; private set; }
    internal Action? ContextOpened { get; set; }
    internal Func<Guid, Task>? RemoveContext { get; set; }

    internal void SetContextEntries(string summary, IReadOnlyList<ChatSceneContextEntry> rows)
    {
        _contextRows = rows;
        _contextSummary = summary;
        ContextDismissed = false;
        _contextExpanded = false;
        Refresh();
    }

    internal void SetContextSummary(string summary)
    {
        if (_contextSummary == summary || ContextDismissed) return;
        _contextSummary = summary;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Context.Summary"));
    }

    private bool ContextVisible => !ContextDismissed && _contextRows.Count > 0;
    private bool ContextValue(string path, out object? value)
    {
        value = path switch
        {
            "Context.Visible" => ContextVisible,
            "Context.Summary" => _contextSummary,
            "Context.Expanded" => ContextVisible && _contextExpanded,
            "Context.Caption" => _contextExpanded ? "Hide context" : "Show context",
            "Context.Chevron" => _contextExpanded ? "icon:chevron-down" : "icon:chevron-right",
            "Context.Rows" => _contextRows,
            _ => null
        };
        return value is not null;
    }

    private bool ContextItem(ChatSceneContextEntry entry, string path, out object? value)
    {
        value = null;
        if (!_contextRows.Any(row => ReferenceEquals(row, entry))) return false;
        value = path switch
        {
            "Id" => entry.EntryId.ToString("N"),
            "Description" => entry.CategoryLabel,
            "Preview" => entry.Preview,
            "CanRemove" => entry.IsRemovable && !_source.IsSafetyLocked && !_source.IsSending && RemoveContext is not null,
            "RemoveLabel" => $"Remove {entry.Title}",
            _ => null
        };
        return value is not null;
    }

    private ValueTask ContextAction(string command, object? parameter)
    {
        if (!ContextVisible) return ValueTask.CompletedTask;
        if (command == "composer.context-remove")
        {
            if (_contextExpanded && !_source.IsSafetyLocked && !_source.IsSending && RemoveContext is { } remove &&
                parameter is ChatSceneContextEntry { IsRemovable: true } entry &&
                _contextRows.Any(row => ReferenceEquals(row, entry))) return new(remove(entry.EntryId));
            return ValueTask.CompletedTask;
        }
        ContextDismissed = command == "composer.context-dismiss";
        _contextExpanded = !ContextDismissed && !_contextExpanded;
        Refresh();
        if (_contextExpanded) ContextOpened?.Invoke();
        return ValueTask.CompletedTask;
    }
}
