using System.ComponentModel;
using System.Runtime.CompilerServices;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>One live native question observation, separate from permission actions.
/// The opaque receipt belongs to the actual page/source which must admit its response.</summary>
internal sealed class ChatQuestionPresentation(OriginalChatQuestionObservation observation, object ownerReceipt, bool canRespond)
{
    internal OriginalChatQuestionObservation Observation { get; } = observation ?? throw new ArgumentNullException(nameof(observation));
    internal object OwnerReceipt { get; } = ownerReceipt ?? throw new ArgumentNullException(nameof(ownerReceipt));
    internal bool CanRespond { get; } = canRespond;
}

/// <summary>One issued, immutable submit or cancel. Neither selection nor typing
/// generates any original response. No record ToString contains written text.</summary>
internal sealed class ChatQuestionDecisionIntent(ChatQuestionPresentation presentation, bool cancel,
    OriginalChatQuestionOptionObservation? option = null, string? writtenText = null)
{
    internal ChatQuestionPresentation Presentation { get; } = presentation;
    internal bool Cancel { get; } = cancel;
    internal OriginalChatQuestionOptionObservation? Option { get; } = option;
    internal string? WrittenText { get; } = writtenText;

    internal Task<OriginalChatQuestionDecisionReceipt> ExecuteAsync(OriginalChatQuestionPresentationCapability capability,
        object owner, CancellationToken token) => Cancel
            ? capability.CancelAsync(Presentation.Observation, owner, token)
            : Option is { } chosen
                ? capability.SubmitOptionAsync(Presentation.Observation, owner, chosen, token)
                : capability.SubmitWrittenAsync(Presentation.Observation, owner,
                    WrittenText ?? throw new InvalidOperationException("The original answer is missing."), token);

    internal ChatQuestionResolution Resolve(OriginalChatQuestionDecisionReceipt decision)
    {
        if (!ReferenceEquals(decision.Observation, Presentation.Observation))
            throw new InvalidOperationException("The original question decision returned another observation.");
        if (decision.Disposition == OriginalChatQuestionDecisionDisposition.RefusedBeforeCommit)
            return ChatQuestionResolution.RefusedBeforeCommit();
        if (decision.Disposition != (Cancel ? OriginalChatQuestionDecisionDisposition.Cancelled : OriginalChatQuestionDecisionDisposition.Received))
            throw new InvalidOperationException("The original question decision was not acknowledged.");
        return ChatQuestionResolution.Acknowledged(decision);
    }
}

/// <summary>The native source either returns the actual source-issued decision receipt
/// or an explicit known precommit refusal. There is no generic "success" response.</summary>
internal sealed class ChatQuestionResolution
{
    private ChatQuestionResolution(OriginalChatQuestionDecisionReceipt? receipt) => Receipt = receipt;
    internal OriginalChatQuestionDecisionReceipt? Receipt { get; }
    internal static ChatQuestionResolution Acknowledged(OriginalChatQuestionDecisionReceipt receipt) =>
        new(receipt ?? throw new ArgumentNullException(nameof(receipt)));
    internal static ChatQuestionResolution RefusedBeforeCommit() => new(null);
}

/// <summary>Local draft and option bindings. Only an explicit decision from
/// the original, still-visible row may submit an answer.</summary>
internal sealed class ChatQuestionCardBindings : INotifyPropertyChanged
{
    private sealed class OptionRow(QuestionRow owner, OriginalChatQuestionOptionObservation option)
    {
        internal QuestionRow Owner { get; } = owner;
        internal OriginalChatQuestionOptionObservation Option { get; } = option;
    }
    private sealed class SubmitRow(ChatQuestionDecisionIntent? intent)
    {
        // Only this small submit row is replaced on edit. The actual question/input
        // remain mounted with the same key, selection options and native caret.
        internal string Key { get; } = Guid.NewGuid().ToString("N");
        internal ChatQuestionDecisionIntent? Intent { get; } = intent;
    }
    private sealed class QuestionRow
    {
        internal QuestionRow(ChatQuestionPresentation presentation)
        {
            Presentation = presentation;
            Options = presentation.Observation.Options.Select(option => new OptionRow(this, option)).ToArray();
            UseWritten = Options.Length == 0 && presentation.Observation.AllowWrittenAnswer;
            Cancel = new(presentation, true);
            PublishSubmit();
        }
        internal string Key { get; } = Guid.NewGuid().ToString("N");
        internal ChatQuestionPresentation Presentation { get; }
        internal OptionRow[] Options { get; }
        internal ChatQuestionDecisionIntent Cancel { get; }
        internal OriginalChatQuestionOptionObservation? Selected { get; set; }
        internal bool UseWritten { get; set; }
        internal string WrittenText { get; set; } = string.Empty;
        internal string Status { get; set; } = string.Empty;
        internal bool Terminal { get; set; }
        internal SubmitRow Submit { get; private set; } = new(null);

        internal void PublishSubmit()
        {
            ChatQuestionDecisionIntent? intent = null;
            if (!Terminal)
            {
                if (UseWritten && Presentation.Observation.IsWrittenAnswerValid(WrittenText))
                    intent = new(Presentation, false, writtenText: WrittenText);
                else if (!UseWritten && Selected is not null)
                    intent = new(Presentation, false, option: Selected);
            }
            Submit = new(intent);
        }
    }

    private readonly Func<ChatQuestionPresentation?> _current;
    private readonly Func<ChatQuestionDecisionIntent, CancellationToken, Task<ChatQuestionResolution>> _resolve;
    private readonly ConditionalWeakTable<ChatQuestionPresentation, object> _withdrawn = new();
    private QuestionRow? _published, _inFlight;
    private volatile bool _retired;

    internal ChatQuestionCardBindings(Func<ChatQuestionPresentation?> current,
        Func<ChatQuestionDecisionIntent, CancellationToken, Task<ChatQuestionResolution>> resolve)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private QuestionRow? Current => !_retired && _published is { } row &&
        ReferenceEquals(row.Presentation, _current()) ? row : null;
    internal bool HasCurrent => Current is not null;
    private bool CanEdit(QuestionRow row) => row.Presentation.CanRespond && !row.Terminal && !ReferenceEquals(_inFlight, row);
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    internal void Refresh(bool permitted)
    {
        var observed = _retired ? null : _current();
        if (!permitted && observed is not null) _withdrawn.GetValue(observed, static _ => new object());
        var next = permitted && observed is not null && !_withdrawn.TryGetValue(observed, out _) ? observed : null;
        if (ReferenceEquals(next, _published?.Presentation)) return;
        if (_published is { } old)
            _withdrawn.GetValue(old.Presentation, static _ => new object());
        _published = next is null ? null : new QuestionRow(next);
        Notify();
    }

    internal void Retire()
    {
        _retired = true;
        Interlocked.Exchange(ref _published, null);
    }

    internal bool TryGetValue(string path, out object? value)
    {
        var row = Current;
        switch (path)
        {
            case "QuestionCardVisible": value = row is not null; return true;
            case "QuestionCard.Rows": value = row is null ? Array.Empty<QuestionRow>() : new[] { row }; return true;
            default: value = null; return false;
        }
    }

    internal bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        if (Current is not { } row) return false;
        if (ReferenceEquals(item, row))
        {
            var observation = row.Presentation.Observation;
            switch (path)
            {
                case "Key": value = row.Key; return true;
                case "Deadline": value = $"Answer by {observation.ExpiresAt.ToLocalTime():HH:mm:ss}"; return true;
                case "Question": value = observation.Question; return true;
                case "Options": value = row.Options; return true;
                case "CanEdit": value = CanEdit(row); return true;
                case "CanChooseWritten": value = observation.AllowWrittenAnswer && row.Options.Length != 0; return true;
                case "WrittenSelected": value = row.UseWritten; return true;
                case "WrittenVisible": value = observation.AllowWrittenAnswer && row.UseWritten; return true;
                case "WrittenText": value = row.WrittenText; return true;
                case "Notice": value = observation.NonSecretInputNotice; return true;
                case "InvalidWritten": value = row.UseWritten && row.WrittenText.Length != 0 && !observation.IsWrittenAnswerValid(row.WrittenText); return true;
                case "WrittenHint": value = $"Enter 1–{OriginalChatQuestionObservation.MaximumWrittenLength} plain-text characters."; return true;
                case "SubmitRows": value = new[] { row.Submit }; return true;
                case "CancelIntent": value = row.Cancel; return true;
                case "ChooseWrittenIntent": value = row; return true;
                case "Status": value = row.Status; return true;
                case "HasStatus": value = row.Status.Length != 0; return true;
            }
        }
        else if (item is OptionRow option && ReferenceEquals(option.Owner, row) && row.Options.Any(candidate => ReferenceEquals(candidate, option)))
        {
            switch (path)
            {
                case "Key": value = option.Option.Id.ToString("N"); return true;
                case "Label": value = option.Option.Label; return true;
                case "Selected": value = !row.UseWritten && ReferenceEquals(row.Selected, option.Option); return true;
                case "CanEdit": value = CanEdit(row); return true;
                case "Intent": value = option; return true;
            }
        }
        else if (ReferenceEquals(item, row.Submit))
        {
            switch (path)
            {
                case "Key": value = row.Submit.Key; return true;
                case "Intent": value = row.Submit.Intent; return true;
                case "CanSubmit": value = CanEdit(row) && row.Submit.Intent is not null; return true;
            }
        }
        return false;
    }

    internal bool TrySetItemValue(object item, string path, object? value)
    {
        if (Current is not { } row || !ReferenceEquals(item, row) || !CanEdit(row) || !row.UseWritten ||
            !row.Presentation.Observation.AllowWrittenAnswer || path != "WrittenText" || value is not string text) return false;
        if (text == row.WrittenText) return true;
        // An overlong/unaccepted draft stays editable, but never becomes a submit
        // intent. Do not truncate a person's text or accidentally send the old value.
        row.WrittenText = text;
        row.Status = string.Empty;
        row.PublishSubmit();
        Notify();
        return true;
    }

    internal bool? IsActionAvailable(string command) => Current is { } row && CanEdit(row) && (command switch
    {
        "question.choose" => row.Options.Length != 0,
        "question.write" => row.Presentation.Observation.AllowWrittenAnswer && row.Options.Length != 0,
        "question.submit" => row.Submit.Intent is not null,
        "question.cancel" => true,
        _ => false
    });

    private static CuiCommandOutcome Refused() => new(false, false, "QUESTION_NOT_CURRENT", "Review the current question.", null);
    private static CuiCommandOutcome LocalSelection() => new(true, false, "QUESTION_DRAFT_CHANGED", null, null);

    internal ValueTask<CuiCommandOutcome> DispatchAsync(string command, object? parameter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Current is not { } row || !CanEdit(row)) return ValueTask.FromResult(Refused());
        if (command == "question.choose" && parameter is OptionRow option && ReferenceEquals(option.Owner, row) &&
            row.Options.Any(candidate => ReferenceEquals(candidate, option)))
        {
            if (row.UseWritten || !ReferenceEquals(row.Selected, option.Option))
            {
                row.Selected = option.Option; row.UseWritten = false; row.Status = string.Empty;
                row.PublishSubmit(); Notify();
            }
            return ValueTask.FromResult(LocalSelection());
        }
        if (command == "question.write" && ReferenceEquals(parameter, row) && row.Presentation.Observation.AllowWrittenAnswer && row.Options.Length != 0)
        {
            if (!row.UseWritten) { row.UseWritten = true; row.Status = string.Empty; row.PublishSubmit(); Notify(); }
            return ValueTask.FromResult(LocalSelection());
        }
        if (parameter is not ChatQuestionDecisionIntent decision || !ReferenceEquals(decision.Presentation, row.Presentation) ||
            !(command == "question.submit" && ReferenceEquals(row.Submit.Intent, decision) && !decision.Cancel ||
              command == "question.cancel" && ReferenceEquals(row.Cancel, decision) && decision.Cancel))
            return ValueTask.FromResult(Refused());
        _inFlight = row;
        return new(ResolveOriginalAsync(row, decision, token));
    }

    private async Task<CuiCommandOutcome> ResolveOriginalAsync(QuestionRow row, ChatQuestionDecisionIntent decision, CancellationToken token)
    {
        try
        {
            Notify();
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Current, row) || !ReferenceEquals(_inFlight, row) ||
                !(decision.Cancel ? ReferenceEquals(row.Cancel, decision) : ReferenceEquals(row.Submit.Intent, decision)))
                return Refused();
            ChatQuestionResolution outcome;
            try
            {
                outcome = await _resolve(decision, token);
                if (outcome is null || outcome.Receipt is { } receipt &&
                    (!ReferenceEquals(receipt.Observation, decision.Presentation.Observation) || receipt.Disposition !=
                        (decision.Cancel ? OriginalChatQuestionDecisionDisposition.Cancelled : OriginalChatQuestionDecisionDisposition.Received)))
                    throw new InvalidOperationException("The original question did not acknowledge the issued decision.");
            }
            catch
            {
                // No automatic rearm after an ambiguous or failed original operation.
                row.Terminal = true;
                row.Status = "The response could not be confirmed. No automatic retry.";
                row.PublishSubmit();
                throw;
            }
            if (outcome.Receipt is not null)
            {
                row.Terminal = true;
                row.WrittenText = string.Empty;
                row.Selected = null;
                row.Status = decision.Cancel ? "Question cancelled." : "Answer received. Provider follow-up is not yet confirmed.";
                row.PublishSubmit();
                return new(true, false, decision.Cancel ? "QUESTION_CANCELLED" : "QUESTION_RECEIVED", row.Status, null);
            }
            // The actual owner must return a refusal only before any committed decision.
            row.Status = "Response not accepted. Review the current question.";
            return new(false, false, "QUESTION_REFUSED", row.Status, null);
        }
        finally
        {
            if (ReferenceEquals(_inFlight, row))
            {
                _inFlight = null;
                if (ReferenceEquals(Current, row)) Notify();
            }
        }
    }
}

/// <summary>One existing native scene host. Permission commands use their unchanged
/// binding and dispatcher, while a separate optional question publication has its own
/// typed commands. There is no fallback from one kind of response into the other.</summary>
internal sealed class ChatInlineInteractionCardBindings : ICuiWritableBindingContext, ICuiResultReportingDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private readonly ChatPermissionCardBindings _permission;
    private readonly ChatQuestionCardBindings? _question;
    private volatile bool _retired;

    internal ChatInlineInteractionCardBindings(ChatPermissionCardBindings permission, ChatQuestionCardBindings? question)
    {
        _permission = permission ?? throw new ArgumentNullException(nameof(permission));
        _question = question;
        _permission.PropertyChanged += Changed;
        if (_question is not null) _question.PropertyChanged += Changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(object? sender, PropertyChangedEventArgs args) => PropertyChanged?.Invoke(this, args);
    internal bool HasQuestionSource => _question is not null;
    internal bool CanHostQuestion => !_retired && _question is not null && !_permission.HasCurrent;
    internal bool HasCurrent => !_retired && (_permission.HasCurrent || _question?.HasCurrent == true);
    internal void Refresh()
    {
        _permission.Refresh();
        // A genuine permission never becomes a question; the original source should
        // not offer a question while any separate permission is pending.
        _question?.Refresh(!_permission.HasCurrent);
    }
    internal void Retire()
    {
        _retired = true;
        _permission.Retire();
        if (_question is not null) { _question.Retire(); _question.PropertyChanged -= Changed; }
        _permission.PropertyChanged -= Changed;
    }

    public bool TryGetValue(string path, out object? value)
    {
        if (path == "InlineCardVisible") { value = HasCurrent; return true; }
        if (path is "QuestionCardVisible" or "QuestionCard.Rows")
        {
            if (!_retired && !_permission.HasCurrent && _question is not null && _question.TryGetValue(path, out value)) return true;
            value = path == "QuestionCardVisible" ? false : Array.Empty<object>();
            return true;
        }
        return _permission.TryGetValue(path, out value);
    }
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (_permission.TryGetItemValue(item, path, out value)) return true;
        if (!_retired && !_permission.HasCurrent && _question is not null) return _question.TryGetItemValue(item, path, out value);
        value = null; return false;
    }
    public bool TrySetValue(string path, object? value) => _permission.TrySetValue(path, value);
    public bool TrySetItemValue(object item, string path, object? value) => _permission.TrySetItemValue(item, path, value) ||
        !_retired && !_permission.HasCurrent && _question?.TrySetItemValue(item, path, value) == true;
    public bool? IsActionAvailable(string command) => command.StartsWith("question.", StringComparison.Ordinal)
        ? !_retired && !_permission.HasCurrent && _question?.IsActionAvailable(command) == true
        : _permission.IsActionAvailable(command);

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    { _ = await DispatchWithOutcomeAsync(command, parameter, cancellationToken); }

    public async ValueTask<CuiCommandOutcome> DispatchWithOutcomeAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (command.StartsWith("question.", StringComparison.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return !_retired && !_permission.HasCurrent && _question is not null
                ? await _question.DispatchAsync(command, parameter, cancellationToken)
                : new(false, false, "QUESTION_NOT_CURRENT", "Review the current question.", null);
        }
        // Preserve the loader's prior implicit successful generic command outcome;
        // the same existing permission exceptions still propagate to its owner.
        await _permission.DispatchAsync(command, parameter, cancellationToken);
        return new(true, false, "Succeeded", null, null);
    }
}
