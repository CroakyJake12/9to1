using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Prefabs;

internal sealed partial class ChatAddMenuSurface
{
    // The real composer supplies custody and selection admission. Go's separate
    // response-management menu does not opt into this attachment interaction.
    internal Func<AddMenu.AddMenuAction, object?, Action<Func<bool>>, bool>? ExecuteComposerSelection { get; set; }
    internal Action? AttachCategoryChanged { get; set; }
    private bool ComposerQueryEnabled => UsesAttachCategories && ExecuteComposerSelection is not null;
    private sealed record ComposerQueryResult(HavenButton Button, AddMenu.AddMenuAction Action, object? Item);
    private readonly List<ComposerQueryResult> _composerQueryResults = [];
    private int _composerQueryResult = -1, _composerQueryCategory = -1;

    internal void SetComposerAttachQuery(string query)
    {
        if (!ComposerQueryEnabled || !_isOpen) return;
        query ??= string.Empty;
        if (_externalQuery == query) return;
        _externalQuery = query;
        var searchingAll = _catalogAction is null && !string.IsNullOrWhiteSpace(query);
        if (searchingAll != _searchAll)
        {
            _searchAll = searchingAll;
            ResetComposerQueryNavigation();
            ResetComposerQueryResults();
            if (_searchAll) ShowMentionCatalogue();
            else ShowAttachCategories();
        }
        RebuildCatalogue();
    }

    private void RegisterComposerQueryResult(HavenButton button, AddMenu.AddMenuAction action, object? item)
        => _composerQueryResults.Add(new(button, action, item));

    private bool OwnsComposerQueryResult(HavenButton button, AddMenu.AddMenuAction action, object? item) =>
        _composerQueryResults.Any(row => ReferenceEquals(row.Button, button) && row.Action == action && ReferenceEquals(row.Item, item));

    private void ResetComposerQueryResults()
    {
        foreach (var row in _composerQueryResults) HighlightComposerQueryChoice(row.Button, false);
        _composerQueryResults.Clear();
        _composerQueryResult = -1;
    }

    private void ResetComposerQueryNavigation()
    {
        foreach (var row in _composerQueryResults) HighlightComposerQueryChoice(row.Button, false);
        foreach (var row in _attachCategoryRows) HighlightComposerQueryChoice(row.Header, false);
        _composerQueryResult = _composerQueryCategory = -1;
    }

    internal void MoveComposerAttachChoice(int direction)
    {
        if (!ComposerQueryEnabled || !_isOpen || direction == 0) return;
        if (_searchAll && _composerQueryResults.Count == 0) return;
        if ((_catalogAction is not null || _searchAll) && _composerQueryResults.Count != 0)
        {
            foreach (var category in _attachCategoryRows) HighlightComposerQueryChoice(category.Header, false);
            _composerQueryCategory = -1;
            var count = _composerQueryResults.Count;
            _composerQueryResult = _composerQueryResult < 0 ? direction > 0 ? 0 : count - 1
                : (_composerQueryResult + (direction > 0 ? 1 : count - 1)) % count;
            for (var i = 0; i < count; i++) HighlightComposerQueryChoice(_composerQueryResults[i].Button, i == _composerQueryResult);
            RevealComposerQueryChoice(_composerQueryResults[_composerQueryResult].Button);
        }
        else
        {
            var count = _attachCategoryRows.Length;
            if (count == 0) return;
            _composerQueryCategory = _composerQueryCategory < 0 ? direction > 0 ? 0 : count - 1
                : (_composerQueryCategory + (direction > 0 ? 1 : count - 1)) % count;
            for (var i = 0; i < count; i++) HighlightComposerQueryChoice(_attachCategoryRows[i].Header, i == _composerQueryCategory);
            RevealComposerQueryChoice(_attachCategoryRows[_composerQueryCategory].Header);
        }
    }

    internal void ActivateComposerAttachChoice()
    {
        if (!ComposerQueryEnabled || !_isOpen) return;
        if (_composerQueryResult >= 0 && _composerQueryResult < _composerQueryResults.Count)
        {
            var row = _composerQueryResults[_composerQueryResult];
            if (row.Action == AddMenu.AddMenuAction.File) OnChooseFilesInvoked(row.Button, EventArgs.Empty);
            else if (row.Item is not null) SelectCatalogue(new(row.Action, row.Item), row.Button);
        }
        else if (!_searchAll && _composerQueryCategory >= 0 && _composerQueryCategory < _attachCategoryRows.Length)
        {
            var category = _attachCategoryRows[_composerQueryCategory];
            if (category.Action == AddMenu.AddMenuAction.Assistant) OnAssistantsInvoked(category.Header, EventArgs.Empty);
            else OpenCatalogue(category.Action);
        }
        // Enter with no highlighted result is intentionally a no-op, never Send.
    }

    private static void HighlightComposerQueryChoice(HavenButton button, bool selected)
    {
        button.SetState(HavenElementState.Selected, selected);
        button.SetValue(HavenProperties.Background, selected ? "AccentMuted" : "Transparent");
    }

    private void RevealComposerQueryChoice(HavenButton button)
    {
        if (_attachCategories is null) return;
        var viewport = IsWithin(button, _attachCategories) ? _attachCategories : CatalogResults;
        RevealWithin(viewport, button);
    }
}
