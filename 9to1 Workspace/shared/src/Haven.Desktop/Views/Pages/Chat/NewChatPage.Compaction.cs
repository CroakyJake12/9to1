using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record ContextOperation(OriginalConversationTarget Target, CancellationTokenSource Stop);
    private ContextOperation? _manualCompaction;
    private bool IsCompactingHere => _manualCompaction is { } current && current.Target == CaptureOriginalConversationTarget();
    private int _contextCompactionInProgress;
    private readonly Dictionary<Guid, List<ConversationCompaction>> _temporaryCompactions = [];

    private async Task CompactContextOriginalBodyAsync()
    {
        var work = RequireChatOriginal();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
        if (_queueBusy || IsSending || HasAdmittedOriginalSend() ||
            Interlocked.CompareExchange(ref _contextCompactionInProgress, 1, 0) != 0) return;
        var operation = _manualCompaction = new ContextOperation(CaptureOriginalConversationTarget(), cancellation);
        try
        {
            if (!CanUseSelectedModel)
            {
                SetModelGateStatus("Choose an available model before compacting context.");
                return;
            }
            var original = _conversation;
            var originalModel = _selectedModel!;
            var revision = _modelSelectionRevision;
            var originalOptions = _preferences.GenerationOptions with { ExpectedModelProfile = ProfileContexts?.ProfileId };
            var effort = _effortOverride ?? _preferences.DefaultEffort;
            var branch = CurrentHostedOptions();
            var history = _messages.ToArray();
            bool Current() => work.IsPublicationCurrent && ReferenceEquals(operation, _manualCompaction) &&
                IsCompactingHere && !cancellation.IsCancellationRequested && !_safetyLocked &&
                revision == _modelSelectionRevision && _selectedModel?.ProviderIdentity == originalModel.ProviderIdentity &&
                _conversation == original && ReferenceEquals(branch, CurrentHostedOptions()) &&
                _messages.SequenceEqual(history);
            Task<bool> CurrentOnUiAsync() => Dispatcher.UIThread.InvokeAsync(Current).GetTask();
            if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.compact-context")) || !Current()) return;
            var store = _conversations as IConversationCompactionRepository;
            var contextSource = _conversations as IConversationPromptContextRepository;
            if (!original.IsTemporary && (store is null || contextSource is null))
            {
                SetProjectionStatus("This conversation store cannot retain a summary and its source history together. No context was changed.");
                return;
            }
            var context = original.IsTemporary
                ? new TemporaryConversationContext(original, history, CurrentTemporaryCompactions()).ForConversation(original)
                : await AwaitChatOriginalAsync(contextSource!.GetPromptContextAsync(original.Id, work.Token));
            if (!Current() || branch is not null && context.BranchId != branch.Branch.Id) return;
            if (context.Messages.Count(message => message.Role is MessageRole.User or MessageRole.Assistant) < 10)
            {
                SetProjectionStatus("There is not enough older context to compact yet.");
                return;
            }

            SetProjectionStatus("Compacting older context…");
            _scene.SetSending(true, CanUseSelectedModel);
            var prepared = await AwaitChatOriginalAsync(_sessions.PrepareManualCompactionAsync(original,
                context, originalModel, effort, originalOptions, work.RunAcceptedSourceCallback, CurrentOnUiAsync,
                cancellation.Token));
            if (!work.IsPublicationCurrent) return;
            if (prepared.Replacement is not { } replacement)
            {
                SetProjectionStatus(prepared.Notice ?? "The original history was retained.");
                return;
            }
            var selected = replacement.OriginalMessages;
            if (!await AwaitChatOriginalAsync(EnsureConversationMayActAsync("chat.compact-context"))) return;
            if (!Current() || selected.Any(message =>
                    history.SingleOrDefault(current => current.Id == message.Id) is not { } current ||
                    (current with { IsCompacted = false }) != message))
            {
                if (work.IsPublicationCurrent) SetProjectionStatus("The original history was retained.");
                return;
            }

            // Stop covers model work. Once storage has been admitted, observe
            // its real receipt even if another view replaces this page.
            _manualCompaction = null;
            var now = replacement.Summary.CreatedAt;
            if (original.IsTemporary)
            {
                // This is the session-only replacement owner. No durable write happens until
                // the existing explicit local Save admits the same summary and history.
                if (!_temporaryCompactions.TryGetValue(original.Id, out var retained))
                    _temporaryCompactions.Add(original.Id, retained = []);
                retained.Add(replacement);
            }
            else
            {
                var receipt = await AwaitChatOriginalAsync(store!.CommitCompactionAsync(original.Id,
                    replacement, RequireChatOriginal().Token));
                if (receipt.ConversationId != original.Id || receipt.Summary != replacement.Summary ||
                    !receipt.SourceMessageIds.SequenceEqual(selected.Select(message => message.Id)))
                    throw new InvalidOperationException("The compaction receipt does not match the retained source and summary.");
                now = receipt.CompactedAt;
            }

            if (!work.IsPublicationCurrent || _conversation != original || !_messages.SequenceEqual(history)) return;
            // Only the actual replacement owner's acknowledgement permits changing inclusion.
            var ids = selected.Select(message => message.Id).ToHashSet();
            for (var index = 0; index < _messages.Count; index++)
                if (ids.Contains(_messages[index].Id)) _messages[index] = _messages[index] with { IsCompacted = true };
            _conversation = _conversation with { CompactedAt = now, UpdatedAt = now };
            _redoMessages.Clear();
            RefreshMessages();
            SetProjectionStatus(original.IsTemporary
                ? $"Compacted {selected.Count} older messages into a session-only summary. Full history is retained."
                : $"Compacted {selected.Count} older messages into a saved summary. Full history is retained.");
            await AwaitChatOriginalAsync(RefreshContextEntriesAsync());
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or IOException or
            System.Data.Common.DbException or AggregateException or UnauthorizedAccessException)
        {
            RetainHandledOriginalChatCause(exception);
            // The actual source failure stays with the admitted original even if
            // close or a branch replacement has already withdrawn its UI target.
            _originalWork.Executing?.RunAcceptedPublicationCallback(() =>
                SetProjectionStatus("Could not confirm compaction. Reopen the conversation to review its saved history."));
        }
        finally
        {
            if (ReferenceEquals(_manualCompaction, operation)) _manualCompaction = null;
            Volatile.Write(ref _contextCompactionInProgress, 0);
            if (work.IsPublicationCurrent)
                work.RunAcceptedPublicationCallback(() => _scene.SetSending(_isSending, CanUseSelectedModel));
        }
    }

    private IReadOnlyList<ConversationCompaction> CurrentTemporaryCompactions() =>
        _temporaryCompactions.TryGetValue(_conversation.Id, out var retained) ? retained : [];

    private GenerationOptions CaptureCompactionGenerationOptions(Conversation original) =>
        _preferences.GenerationOptions with
        {
            SpecialistId = _activeAgent?.Id,
            OriginalTemporaryContext = original.IsTemporary
                ? new TemporaryConversationContext(original, _messages, CurrentTemporaryCompactions()) : null
        };
}
