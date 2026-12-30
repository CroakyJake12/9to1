using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private CancellationTokenSource? _requestedResponseStop;

    private void OfferUnansweredRetry(ChatMessage user, string title)
    {
        const string detail = "Retry uses the saved message. Check any previous actions before retrying.";
        _responseFailure = new(_conversation.Id, user.Id, string.Empty, title, detail, CanRetry: true);
        _scene.SetResponseFailure(true, title, detail);
    }

    // Called only after the real stream has joined. Its cancellation source
    // identifies the Stop click. Storage is owned by the still-current page,
    // with its own lifetime, safety and branch checks.
    private async Task FinishStoppedReplyAsync(CancellationTokenSource stopped, long generation,
        Guid branch, ChatMessage accepted)
    {
        var original = RequireChatOriginal();
        bool Current()
        {
            if (!ReferenceEquals(_sendCancellation, stopped) || _originalPresentationGeneration != generation ||
                _conversation.Id != accepted.ConversationId || _conversation.IsArchived || _conversation.IsTemporary ||
                _modelWork is not { Comparison: false } work || work.Target != CaptureOriginalConversationTarget())
                return false;
            lock (_originalDraftGate)
                return _originalDraftBranches.GetValueOrDefault(_conversation.Id) == branch;
        }

        ChatMessage? partial = null;
        await original.AwaitAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (!Current() || _responseFailure is not null) return;
            RetireSettledApproval();
            var index = _messages.FindLastIndex(row => row.Role == MessageRole.User);
            if (index < 0 || _messages[index] != accepted) return;
            var replies = _messages.Skip(index + 1).Where(row => row.Role == MessageRole.Assistant).ToArray();
            if (replies.Length > 1 || replies.Any(row => !_streamingMessages.Contains(row.Id))) return;
            var reply = replies.SingleOrDefault();
            if (reply is null || string.IsNullOrWhiteSpace(reply.Content))
            {
                var user = _messages[index];
                var receipts = RemoveFailedStreamingPlaceholdersOriginalUi();
                _recoveredTools = _recoveredTools.WithFailedReply(user, user, receipts);
                SetProjectionStatus(null);
                OfferUnansweredRetry(user, "Response stopped");
                RefreshMessages();
                return;
            }

            // Only public deltas already presented in this reply are eligible.
            // No thinking channel, live tool or resumable request is persisted.
            var metadata = JsonSerializer.Serialize(new
            {
                responseState = "Stopped",
                isPartial = true,
                toolActivities = _recoveredTools.For(reply).Where(item => !item.IsRunning)
            });
            partial = reply with { MetadataJson = metadata };
        }));

        if (partial is not { } response || _conversations is not IConversationBranchBoundRepository repository) return;
        var token = original.Token;
        try
        {
            await original.AwaitAsync(_safety.EnsureMayActAsync(accepted.ConversationId, "chat.persist-stopped-partial", token));
            original.DemandPublication();
            await using var invocation = repository.BindInvocation(accepted.ConversationId, branch);
            await original.AwaitAsync(invocation.AdmitExistingUserInputAsync(accepted, token));
            await original.AwaitAsync(_safety.EnsureMayActAsync(accepted.ConversationId, "chat.persist-stopped-partial", token));
            original.DemandPublication();
            await original.AwaitAsync(invocation.AddMessageAsync(response, token));
        }
        catch (Exception failure) when (failure is InvalidOperationException or UnauthorizedAccessException or
            IOException or System.Data.Common.DbException)
        {
            original.Retain(failure);
            if (original.IsAcceptedPublicationCurrent)
                await original.AwaitAsync(InvokeOriginalChatUiAsync(() =>
                {
                    if (Current()) SetProjectionStatus("Could not confirm the partial reply was saved. Reopen this chat before retrying.");
                }));
            return;
        }
        await original.AwaitAsync(InvokeOriginalChatUiAsync(() =>
        {
            if (!Current() || !_streamingMessages.Remove(response.Id)) return;
            _progressOperations.Remove(response.Id);
            _thinkingEndTick.TryAdd(response.Id, Environment.TickCount64);
            UpsertMessage(response);
            SetProjectionStatus(null);
            RefreshMessages();
        }));
    }
}
