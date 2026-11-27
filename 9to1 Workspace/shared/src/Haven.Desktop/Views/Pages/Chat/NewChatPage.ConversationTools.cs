using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private Func<ProviderExecutionContext, Task>? _openTaskWorkspace;

    internal void ConfigureTaskWorkspaceNavigation(Func<ProviderExecutionContext, Task> open)
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(open);
        if (_disposed || _originalWork.IsRetiring || _openTaskWorkspace is not null)
            throw new InvalidOperationException("This conversation's task navigation cannot be replaced.");
        _openTaskWorkspace = open;
        _scene.BindTaskWorkspaceNavigation(task =>
        {
            var current = ReadCurrentConversationTaskSummary();
            if (current is null || current.TaskId != task.TaskId || current.ExecutionId != task.ExecutionId ||
                current.ContextId != task.ContextId)
                return ValueTask.FromException(new InvalidOperationException("The linked task changed before navigation."));
            var captured = new ProviderExecutionContext(current.TaskId, current.ContextId, current.ExecutionId,
                current.Attempts.LastOrDefault()?.Id, current.PersistenceRevision);
            return new ValueTask(open(captured));
        });
    }

    private TaskExecutionSnapshot? ReadCurrentConversationTaskSummary()
    {
        if (_disposed || _originalWork.IsRetiring || _conversation.Mode != HavenMode.Tasks) return null;
        var task = _sessions.CurrentCanonicalTask;
        if (task is null || task.ContextId != _conversation.Id) return null;
        var context = CurrentTaskComposerPresentation(requireLive: false)?.Owner.CurrentAcknowledgedContext;
        if (context is not null && (context.TaskId != task.TaskId || context.ExecutionId != task.ExecutionId ||
            context.ContextId != task.ContextId)) return null;
        return task;
    }
}
