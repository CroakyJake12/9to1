using Haven.Core;

namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private void RegisterOriginalQueuedInputFactory(TaskRunInvocationCustody original, Conversation conversation,
        ModelDescriptor model, EffortLevel effort, IReadOnlyCollection<ActiveCapability> capabilities,
        string agentName, string agentInstructions, DuoMode duoMode, string? workspaceRoot,
        string? projectContext, string? projectInstructions, IReadOnlyCollection<ActivePrompt>? prompts,
        string? registeredContext, GenerationOptions? options, PermissionMode filePermission,
        PermissionMode commandPermission, PermissionMode browserPermission,
        IReadOnlyCollection<ToolCapability>? explicitCapabilities,
        IReadOnlyCollection<ActiveCapability>? availableCapabilities)
    {
        var coordinator = taskCoordinator ?? throw new InvalidOperationException("The canonical queued input owner is unavailable.");
        coordinator.RegisterOriginalQueuedTaskFactory(original, async (queued, token) =>
        {
            await queued.Operation.AwaitAsync(() => coordinator.ValidateOriginalQueuedAdmissionAsync(queued, token)).ConfigureAwait(false);
            await queued.Operation.AwaitAsync(() => safety.EnsureMayActAsync(conversation.Id, "chat.queued-follow-up", token)).ConfigureAwait(false);
            var current = await queued.Operation.AwaitAsync(() => conversations.GetAsync(conversation.Id, token)).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The saved queued conversation no longer exists.");
            // Title/activity are presentation changes. Space, privacy, model, task kind and
            // every other protected field must remain the exact captured source selection.
            if (current.IsTemporary || current.IsArchived ||
                (current with { Title = conversation.Title, UpdatedAt = conversation.UpdatedAt }) != conversation)
                throw new InvalidOperationException("The queued conversation's source, model or permission scope changed; obtain fresh original admission.");
            await queued.Operation.AwaitAsync(() => coordinator.ValidateOriginalQueuedAdmissionAsync(queued, token)).ConfigureAwait(false);
            var custody = coordinator.CreateOriginalInvocationCustody();
            custody.OriginalQueuedInput = queued;
            var source = CreateOriginalSend(current, queued.Queued.Input!.Instruction, model, effort,
                capabilities, agentName, agentInstructions, duoMode, workspaceRoot, projectContext,
                projectInstructions, images: null, cancellationToken: token, prompts, registeredContext,
                options, filePermission, commandPermission, browserPermission, explicitCapabilities,
                availableCapabilities, computerUseRequest: null, executionContext: null,
                taskExecutionIntent: TaskRunExecutionIntent.CanonicalAgenticTask, originalCustody: custody)
                as CanonicalChatProcessProducer
                ?? throw new InvalidOperationException("The exact queued Chat factory did not produce its original canonical source.");
            return source;
        });
    }
}
