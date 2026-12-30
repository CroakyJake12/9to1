using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Core;
using Haven.Desktop.Views.Shell.TopRail;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>The fixed surrounding text identifies an insertion, without searching
/// for a query elsewhere in the draft or consuming pre-existing words.</summary>
internal sealed record ChatAttachQueryRange(string Prefix, string Suffix)
{
    internal int Start => Prefix.Length;
    internal static ChatAttachQueryRange Capture(string text, int caret)
    {
        if (caret < 0 || caret > text.Length) throw new ArgumentOutOfRangeException(nameof(caret));
        return new(text[..caret], text[caret..]);
    }
    internal bool TryRead(string text, out string query)
    {
        query = "";
        if (text.Length < Prefix.Length + Suffix.Length || !text.StartsWith(Prefix, StringComparison.Ordinal) ||
            !text.EndsWith(Suffix, StringComparison.Ordinal)) return false;
        query = text.Substring(Prefix.Length, text.Length - Prefix.Length - Suffix.Length);
        return query.IndexOfAny(['\r', '\n', '\uFFFC']) < 0;
    }
}

internal sealed partial class ChatHavenScene
{
    private sealed record AttachQuerySession(IChatComposerInputPort Input, TextBox Box, TopLevel Owner,
        object? Identity, ChatAttachQueryRange Range, int SelectionStart, int SelectionLength, long Generation);
    private sealed class AttachQuerySelection(AttachQuerySession session, AddMenu.AddMenuAction action, object? item)
    {
        internal AttachQuerySession Session { get; } = session;
        internal AddMenu.AddMenuAction Action { get; } = action;
        internal object? Item { get; } = item;
        internal bool Accepted { get; set; }
    }
    private AttachQuerySession? _attachQuery;
    private AttachQuerySelection? _attachQuerySelection;
    private Func<bool>? _attachQueryOwnerCurrent;
    private long _attachQueryGeneration;
    internal event EventHandler? AttachQueryStarted;

    internal void ConfigureAttachQueryOwner(Func<bool> isCurrent)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        if (_attachQueryOwnerCurrent is not null) throw new InvalidOperationException("The Attach query owner is already bound.");
        _attachQueryOwnerCurrent = isCurrent;
    }

    private void InitializeAttachQuery()
    {
        _addMenu.ExecuteComposerSelection = ExecuteAttachQuerySelection;
        Input.TextChanged += OnAttachQueryTextChanged;
        ComposerView.AddHandler(InputElement.TextInputEvent, OnAttachQueryTextInput, RoutingStrategies.Tunnel);
    }

    private TextBox? FindAttachQueryInput() => ComposerView.GetVisualDescendants().OfType<TextBox>()
        .FirstOrDefault(box => AutomationProperties.GetAutomationId(box) == "composer-input");

    private void BeginAttachQuery()
    {
        _attachQuery = null;
        if (_disposed || _addMenuPopupController?.IsRetiring != false || _safetyLocked || _attachQueryOwnerCurrent?.Invoke() == false ||
            FindAttachQueryInput() is not { } box || TopLevel.GetTopLevel(box) is not { } owner) return;
        var input = Input;
        var range = ChatAttachQueryRange.Capture(input.Text, input.CaretIndex);
        _attachQuery = new(input, box, owner, _composerSource.ActionIdentity, range,
            input.SelectionStart, input.SelectionLength, ++_attachQueryGeneration);
        AttachQueryStarted?.Invoke(this, EventArgs.Empty);
    }

    private bool IsAttachQueryCurrent(AttachQuerySession session) =>
        !_disposed && _addMenuPopupController?.IsRetiring == false && !_safetyLocked && _composerSource.HasAdd &&
        _attachQueryOwnerCurrent?.Invoke() != false && session.Generation == _attachQueryGeneration &&
        ReferenceEquals(session.Input, Input) && ReferenceEquals(session.Box, FindAttachQueryInput()) &&
        session.Box.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(session.Box), session.Owner) &&
        Equals(session.Identity, _composerSource.ActionIdentity);

    // The page calls this before its ordinary @mention parser. A plain Attach
    // query owns only its new insertion; it must not become an unrelated mention.
    internal bool HandleAttachQueryInput()
    {
        if (_attachQuerySelection is not null) return true;
        if (_attachQuery is not { } session) return false;
        if (!IsAttachQueryCurrent(session) || !session.Range.TryRead(session.Input.Text, out var query))
        {
            RejectAttachQuery("The message or conversation changed outside this Attach search. Your draft is retained; open Attach again.");
            return true;
        }
        _addMenu.SetComposerAttachQuery(query);
        return true;
    }

    private void OnAttachQueryTextChanged(object? sender, EventArgs e) => HandleAttachQueryInput();

    private void OnAttachQueryTextInput(object? sender, TextInputEventArgs e)
    {
        if (!e.Handled && Input.IsFocused) PrepareAttachQueryInsertion();
    }

    private void PrepareAttachQueryInsertion()
    {
        if (_attachQuery is not { } session || !IsAttachQueryCurrent(session) ||
            !session.Range.TryRead(session.Input.Text, out var query)) return;
        // Opening preserves an existing selection. The first query character is
        // inserted at its retained caret, never over that pre-existing selection.
        if (query.Length == 0 && session.SelectionLength > 0 && session.Input.CaretIndex == session.Range.Start &&
            session.Input.SelectionStart == session.SelectionStart && session.Input.SelectionLength == session.SelectionLength)
            session.Input.SetSelection(session.Range.Start, session.Range.Start);
    }

    private bool HandleAttachQueryKey(KeyEventArgs e)
    {
        if (!_addMenu.IsOpen) return false;
        var session = _attachQuery;
        // Inline @ searches keep keyboard focus in the editor but do not open an
        // explicit Attach session. Handle them before the editor can submit.
        var box = session?.Box ?? (Input.IsFocused ? FindAttachQueryInput() : null);
        if (box is null) return false;
        bool CurrentChoice()
        {
            if (session is not null) return HandleAttachQueryInput() && _attachQuery is not null;
            if (ChatMentionQueryParser.TryParse(Input.Text, Input.CaretIndex, out var mention) &&
                _addMenu.MatchesMention(mention.Query)) return true;
            HideAddMenu();
            return false;
        }
        // Enter/arrows/Escape belong to the native IME candidate interaction until
        // composition commits; match the real CUI input's submit admission rule.
        if (box.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText)))
            return true; // Skip other Attach handlers without marking the native event handled.
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideAddMenu();
            if (session is not null && IsAttachQueryCurrent(session)) session.Input.Focus();
            return true;
        }
        if (e.Key == Key.Enter && (session is not null ||
            e.KeyModifiers is KeyModifiers.None or KeyModifiers.Alt or KeyModifiers.Control))
        {
            e.Handled = true; // Includes unavailable/empty results and alternate-send chords.
            if (CurrentChoice()) _addMenu.ActivateComposerAttachChoice();
            return true;
        }
        if (e.Key is (Key.Up or Key.Down) && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (CurrentChoice()) _addMenu.MoveComposerAttachChoice(e.Key == Key.Down ? 1 : -1);
            return true;
        }
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control) PrepareAttachQueryInsertion();
        return false;
    }

    private bool ExecuteAttachQuerySelection(AddMenu.AddMenuAction action, object? item, Action<Func<bool>> apply)
    {
        if (_attachQuery is not { } session) { apply(static () => true); return true; }
        var text = session.Input.Text;
        if (!IsAttachQueryCurrent(session) || !session.Range.TryRead(text, out var query) ||
            !AttachQuerySelectionIsWithin(session, query.Length))
        {
            RejectAttachQuery("This Attach search no longer belongs to the current insertion. Your draft is retained; open Attach again.");
            return false;
        }
        var selection = new AttachQuerySelection(session, action, item);
        _attachQuerySelection = selection;
        try
        {
            // Hide is synchronous but runs native close/focus callbacks. Recheck
            // custody after those callbacks, before the actual owner can apply it.
            apply(() => ReferenceEquals(_attachQuerySelection, selection) && IsAttachQueryCurrent(session) &&
                session.Input.Text == text && AttachQuerySelectionIsWithin(session, query.Length));
            // Only the actual page's synchronous ApplyAddSelection acknowledgement
            // accepts a reference. A chooser, navigation or retiring callback does not.
            if (selection.Accepted && query.Length > 0 && IsAttachQueryCurrent(session) &&
                session.Input.Text == text && AttachQuerySelectionIsWithin(session, query.Length))
            {
                var replacement = session.Range.Prefix + session.Range.Suffix;
                session.Input.Text = replacement;
                if (IsAttachQueryCurrent(session) && session.Input.Text == replacement)
                {
                    session.Input.SetSelection(session.Range.Start, session.Range.Start);
                    session.Input.Focus();
                }
            }
            return true;
        }
        finally
        {
            if (ReferenceEquals(_attachQuerySelection, selection)) _attachQuerySelection = null;
        }
    }

    internal void AcknowledgeAttachQuerySelection(AddMenuSelection selected)
    {
        if (_attachQuerySelection is not { } issued || issued.Action != selected.Kind ||
            !ReferenceEquals(issued.Item, selected.Item) || !IsAttachQueryCurrent(issued.Session)) return;
        issued.Accepted = selected.Item is AgentDefinition or CapabilityDefinition or PromptDefinition or ModeDefinition;
    }

    private static bool AttachQuerySelectionIsWithin(AttachQuerySession session, int length)
    {
        var input = session.Input;
        if (length == 0 && input.CaretIndex == session.Range.Start &&
            input.SelectionStart == session.SelectionStart && input.SelectionLength == session.SelectionLength) return true;
        return input.CaretIndex >= session.Range.Start && input.CaretIndex <= session.Range.Start + length &&
            input.SelectionStart >= session.Range.Start && input.SelectionStart + input.SelectionLength <= session.Range.Start + length;
    }

    private void FocusAttachQueryInput()
    {
        if (_attachQuery is { } session && IsAttachQueryCurrent(session)) session.Input.Focus();
    }

    private void RejectAttachQuery(string message)
    {
        SetStatus(message);
        HideAddMenu();
    }

    private void EndAttachQuery() => _attachQuery = null;

    private void RetireAttachQuery()
    {
        _attachQueryGeneration++;
        _attachQuery = null;
        _attachQuerySelection = null;
        Input.TextChanged -= OnAttachQueryTextChanged;
        ComposerView.RemoveHandler(InputElement.TextInputEvent, OnAttachQueryTextInput);
        _addMenu.ExecuteComposerSelection = null;
        _attachQueryOwnerCurrent = null;
        AttachQueryStarted = null;
    }
}
