using Avalonia.Controls;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private WeakReference<TextBox>? _focusedDraft;
    private Guid _draftTab;
    private string _replacement = "", _findFeedback = "";
    private bool _replaceMode;
    internal bool FindVisible => _findPageOpen;

    // The shell can search the most recently focused, authored long-text
    // input of this tab. Document editors and web pages own their own text.
    internal void ObserveHostedInput(Control source)
    {
        if (_focusedDraft == null && source is not TextBox) return;
        if (!IsReady || _findPageOpen || _snapshot.SelectedTab.Address.IsWeb ||
            !_chrome.TryObserveOriginalAppContent(_snapshot.SelectedTabId, out var content) ||
            content is not IBrowseNativeAppContentSession app || !app.IsPublicationCurrent ||
            !app.OriginalNativeView.IsVisualAncestorOf(source)) return;
        _focusedDraft = source is TextBox box && SearchableDraft(box) ? new(box) : null;
        _draftTab = _snapshot.SelectedTabId;
    }

    private static bool SearchableDraft(TextBox box) =>
        box.AcceptsReturn && box.PasswordChar == '\0' && box.IsUndoEnabled && box.IsEffectivelyVisible &&
        box.IsEffectivelyEnabled && box.IsAttachedToVisualTree() &&
        CuiRuntimeIdentity.GetStableId(box) is { Length: > 0 } id &&
        !SensitiveFields.Any(name => id.Contains(name, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] SensitiveFields =
        ["password", "credential", "secret", "token", "api-key", "apikey", "private-key", "authorization"];

    internal TextBox? SearchDraft()
    {
        if (_focusedDraft == null || _draftTab != _snapshot.SelectedTabId || !IsReady ||
            !_focusedDraft.TryGetTarget(out var box) || !SearchableDraft(box) ||
            !_chrome.TryObserveOriginalAppContent(_draftTab, out var content) ||
            content is not IBrowseNativeAppContentSession app || !app.IsPublicationCurrent ||
            !app.OriginalNativeView.IsVisualAncestorOf(box)) return null;
        return box;
    }

    private void ResetDraftFind()
    {
        _focusedDraft = null;
        _draftTab = Guid.Empty;
        _findFeedback = _replacement = "";
        _replaceMode = false;
    }

    private bool HandleDraftFind(string command)
    {
        if (command is not ("9to1.Browse.OpenFind" or "9to1.Browse.OpenReplace" or "9to1.Browse.FindNext"
            or "9to1.Browse.FindPrevious" or "9to1.Browse.ReplaceMatch")) return false;
        if (SearchDraft() is not { } box) return false;
        if (command is "9to1.Browse.OpenFind" or "9to1.Browse.OpenReplace")
        {
            if (!_findPageOpen) DismissTransientMenus();
            _replaceMode = command == "9to1.Browse.OpenReplace" && !box.IsReadOnly;
            _findPageOpen = true;
            _findFeedback = "";
            Changed();
            return true;
        }
        if (!_findPageOpen || _find.Length == 0) return true;
        var source = box.Text ?? "";
        var start = Math.Min(box.SelectionStart, box.SelectionEnd);
        var end = Math.Max(box.SelectionStart, box.SelectionEnd);
        if (command == "9to1.Browse.ReplaceMatch" && !box.IsReadOnly && _replaceMode &&
            string.Equals(box.SelectedText, _find, StringComparison.OrdinalIgnoreCase))
        {
            if (box.MaxLength > 0 && source.Length - (end - start) + _replacement.Length > box.MaxLength)
                _findFeedback = "This replacement exceeds the field’s length limit.";
            else
            {
                var expected = source[..start] + _replacement + source[end..];
                // Use the input's normal editing path so undo, validation and
                // two-way publication stay under the control of its owner.
                box.SelectedText = _replacement;
                _findFeedback = box.Text == expected ? "Replaced this match." : "Check the edited field.";
            }
            Changed();
            return true;
        }

        var reverse = command == "9to1.Browse.FindPrevious";
        var match = -1;
        var wrap = -1;
        var number = 0;
        var count = 0;
        for (var index = 0; index <= source.Length - _find.Length;)
        {
            var found = source.IndexOf(_find, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            count++;
            if (reverse || wrap < 0) wrap = found;
            if (reverse ? found < start : match == -1 && found >= end)
            { match = found; number = count; }
            index = found + _find.Length;
        }
        if (count == 0) _findFeedback = "No matches in this field.";
        else
        {
            if (match < 0)
            {
                match = wrap;
                number = reverse ? count : 1;
            }
            box.CaretIndex = match + _find.Length;
            box.SelectionStart = match;
            box.SelectionEnd = match + _find.Length;
            _findFeedback = $"{number} of {count} in this field";
        }
        Changed();
        return true;
    }
}
