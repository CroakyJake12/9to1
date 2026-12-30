using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerBindings
{
    private sealed record DocumentDecision(string Summary, TaskCompletionSource<bool> Answer);
    private DocumentDecision? _documentDecision;
    internal void WithdrawDocument() => _documentDecision?.Answer.TrySetResult(false);

    internal async Task<bool> ReviewDocumentAsync(string summary, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_source.IsSafetyLocked || _documentDecision is not null) return false;
        var decision = new DocumentDecision(summary, new(TaskCreationOptions.RunContinuationsAsynchronously));
        _documentDecision = decision;
        try
        {
            Refresh();
            return await decision.Answer.Task.WaitAsync(TimeSpan.FromMinutes(5), token);
        }
        catch (TimeoutException) { return false; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            if (ReferenceEquals(_documentDecision, decision))
            {
                _documentDecision = null;
                Refresh();
            }
        }
    }

    private ValueTask AnswerDocument(string command, object? parameter)
    {
        if (_documentDecision is { } request && ReferenceEquals(parameter, request))
            request.Answer.TrySetResult(command == "composer.share-once" && !_source.IsSafetyLocked);
        return ValueTask.CompletedTask;
    }
}
