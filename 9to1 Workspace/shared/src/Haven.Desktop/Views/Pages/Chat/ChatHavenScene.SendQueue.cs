namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    /// <summary>
    /// Narrow typed async owner callback set by the owning page/factory. It returns the SAME
    /// admitted send task the owner runs for a direct send. The composer source and queue await
    /// and return it instead of discarding the owner's async work.
    /// </summary>
    internal Func<CancellationToken, ValueTask>? ComposerDirectSend;

    private IChatComposerTaskActions? ActiveTaskComposer =>
        _composerSource.TaskActions is { IsApplicable: true } actual ? actual : null;
    private ValueTask SubmitTaskComposerAsync(IChatComposerTaskActions actual) => actual.CanSubmit
        ? actual.Submit(alternate: false) : ValueTask.FromException(new InvalidOperationException("Choose an available task action. The task draft has been retained."));

    internal bool HasQueuedComposerMessages => _composerSource.PendingQueue?.Entries.Count > 0;
    internal IReadOnlyList<string> QueuedComposerMessages =>
        _composerSource.PendingQueue?.Entries.Select(item => item.Text).ToArray() ?? [];

    /// <summary>
    /// Runs the direct send admission. When the owning page has wired an async owner it returns
    /// that SAME admitted send task; otherwise it falls back to the legacy synchronous event.
    /// </summary>
    internal ValueTask RaiseSendRequestedAsync()
    {
        if (ComposerDirectSend is not null) return ComposerDirectSend(default);
        SendRequested?.Invoke(this, EventArgs.Empty);
        return ValueTask.CompletedTask;
    }
}