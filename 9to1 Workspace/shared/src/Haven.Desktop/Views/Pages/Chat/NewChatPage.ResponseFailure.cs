using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record ChatResponseFailure(Guid ConversationId, Guid? UserMessageId, string ModelLabel,
        string Title, string Detail, bool CanRetry, bool ReviewStorage = false);

    private ChatResponseFailure? _responseFailure;
    private bool _reviewingStorage;
    internal SpacesOriginalStoreSetupBackend? StorageOwner { get; set; }
    internal Func<bool>? CanReviewStorage { get; set; }
    internal AuthenticatedResourceActor? StorageReviewActor { get; set; }

    // Older builds retained only the failure text on a committed user turn.
    private static bool NeedsStorageReview(string reason) =>
        reason.Contains("Home has not verified this profile's current Space store ownership.", StringComparison.Ordinal);

    private const string StorageHeading = "Link your local chats";
    private const string StorageHint = "Give this profile ownership of the Spaces on this device. Your draft stays here.";

    private async Task LinkLocalChatsAsync(ChatResponseFailure failure)
    {
        if (_reviewingStorage || StorageOwner is not { } backend || CanReviewStorage?.Invoke() != true ||
            StorageReviewActor is not { AccountId: null, OrganisationId: null } actor) return;
        var original = RequireChatOriginal();
        var token = original.Token;
        var sources = new CloudflareOriginalTaskLedger();
        sources.BindOriginalOwner(this);
        sources.BindOriginalCallerCallback(original.RunAcceptedSourceCallback);
        _reviewingStorage = true;
        try
        {
            async Task<SpacesOriginalStoreSetupBackend.Snapshot> Execute(SpacesOriginalStoreSetupOperation operation,
                SpacesOriginalStoreSetupBackend.Snapshot? previous)
            {
                token.ThrowIfCancellationRequested();
                original.DemandPublication();
                if (CanReviewStorage?.Invoke() != true || !ReferenceEquals(_responseFailure, failure) ||
                    previous is not null && previous.Actor != actor)
                    throw new OperationCanceledException();
                return await backend.ExecuteWithinOriginalSourceAsync(operation, previous,
                    original.RunAcceptedSourceCallback, raw => sources.Track(raw), token);
            }
            var state = await original.AwaitAsync(sources.RunToOriginalSettlementAsync(async () =>
            {
                var value = await Execute(SpacesOriginalStoreSetupOperation.Inspect, null);
                if (value.CanLinkLocalChats) value = await Execute(SpacesOriginalStoreSetupOperation.LinkLocalChats, value);
                if (value.CanRetryAudit) value = await Execute(SpacesOriginalStoreSetupOperation.RetryAudit, value);
                return value;
            }));
            original.DemandPublication();
            if (!ReferenceEquals(_responseFailure, failure)) return;
            if (!state.IsOwned) _scene.SetResponseFailure(true, StorageHeading, state.Message, true);
            else if (failure.CanRetry)
            {
                _responseFailure = failure with { ReviewStorage = false };
                _scene.SetResponseFailure(true, "Storage verified", "Retry to send your message.");
            }
            else
            {
                ClearResponseFailureOriginalUi();
                SetProjectionStatus("Storage verified. Send your draft when ready.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RetainHandledOriginalChatCause(error);
            if (original.IsAcceptedPublicationCurrent && ReferenceEquals(failure, _responseFailure))
                _scene.SetResponseFailure(true, StorageHeading, "Review Spaces storage in Settings → Security & Privacy → Permissions.", true);
        }
        finally { _reviewingStorage = false; }
    }

    /// <summary>Requests the normal shared model picker for this conversation. The page only
    /// raises the intent; the host owns the picker and keeps this conversation, route and draft.</summary>
    public event EventHandler? ChangeModelRequested;

    internal bool HasResponseFailure => _responseFailure is not null;

    /// <summary>Public retry entry point for the captured failed-response state. It reuses the
    /// already committed user turn through the canonical regeneration/original-send path; it
    /// never appends a duplicate user message and never bypasses safety, model or permission gates.</summary>
    public Task RetryFailedResponseAsync() => RunChatOriginalAsync(() => RetryFailedResponseOriginalBodyAsync());

    private async Task RetryFailedResponseOriginalBodyAsync()
    {
        if (_disposed || _originalWork.IsRetiring) return;
        if (_responseFailure is not { } failure || failure.UserMessageId is not { } userId)
        {
            SetProjectionStatus("There is no failed response to retry.");
            return;
        }
        var user = _messages.LastOrDefault(message => message.Id == userId && message.Role == MessageRole.User);
        if (user is null || failure.ConversationId != _conversation.Id)
        {
            ClearResponseFailureOriginalUi();
            SetProjectionStatus("The failed response no longer belongs to the current conversation.");
            return;
        }
        await AwaitChatOriginalAsync(RegenerateResponseAsync(user, ResponseRegenerationMode.Here));
    }

    /// <summary>Invoked by the canonical CUI Change model action. The host opens the shared
    /// Home model picker; this page makes no route, conversation or draft change itself.</summary>
    public void RequestChangeModel()
    {
        DemandOriginalChatCurrent();
        if (_originalWork.IsRetiring) return;
        ChangeModelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ClearResponseFailureOriginalUi()
    {
        var hadFailure = _responseFailure is not null;
        _responseFailure = null;
        _scene.SetResponseFailure(false, null, null);
        if (hadFailure) SetProjectionStatus(null);
    }

    private Task ShowResponseFailureAsync(Guid? userMessageId, ModelDescriptor model, Exception? exception,
        string? detailOverride = null) =>
        RunChatNestedOriginalAsync(() => ShowResponseFailureOriginalBodyAsync(userMessageId, model, exception, detailOverride));

    private async Task ShowResponseFailureOriginalBodyAsync(Guid? userMessageId, ModelDescriptor model,
        Exception? exception, string? detailOverride)
    {
        var reason = string.IsNullOrWhiteSpace(detailOverride)
            ? exception is null
                ? "The model provider did not return a response."
                : DescribeResponseFailure(exception)
            : detailOverride.Trim();
        var modelLabel = string.IsNullOrWhiteSpace(model.Label) ? model.Name : model.Label.Trim();
        var review = StorageOwner is not null && StorageReviewActor is { AccountId: null, OrganisationId: null } && NeedsStorageReview(reason);
        var title = review ? StorageHeading : "Couldn’t complete this response";
        var detail = review ? StorageHint : string.IsNullOrWhiteSpace(modelLabel) ? reason : $"{modelLabel}: {reason}";
        ChatMessage? persistedUpdate = null;
        await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
        {
            DemandOriginalChatPublication();
            if (_disposed || _originalWork.IsRetiring) return;
            var user = userMessageId is { } id
                ? _messages.LastOrDefault(message => message.Id == id && message.Role == MessageRole.User)
                : null;
            if (user is not null && user.ConversationId != _conversation.Id) user = null;
            var canRetry = user is not null && !_conversation.IsTemporary && !_conversation.IsArchived;
            var receipts = RemoveFailedStreamingPlaceholdersOriginalUi();
            if (user is not null)
            {
                var metadata = user.Metadata.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                metadata["responseFailure"] = JsonSerializer.SerializeToElement(true);
                metadata["responseFailureTitle"] = JsonSerializer.SerializeToElement(title);
                metadata["responseFailureModel"] = JsonSerializer.SerializeToElement(modelLabel);
                metadata["responseFailureReason"] = JsonSerializer.SerializeToElement(reason);
                var updated = user with { MetadataJson = JsonSerializer.Serialize(metadata) };
                var index = _messages.FindIndex(message => message.Id == user.Id);
                if (index >= 0)
                {
                    _recoveredTools = _recoveredTools.WithFailedReply(user, updated, receipts);
                    _messages[index] = updated;
                }
                persistedUpdate = updated;
            }
            _responseFailure = new ChatResponseFailure(_conversation.Id, user?.Id, modelLabel, title, reason, canRetry, review);
            _projectionStatus = title + " " + detail;
            _scene.SetStatus(_projectionStatus);
            _scene.SetResponseFailure(true, title, detail, review);
            RefreshMessages();
            DemandOriginalChatPublication();
        }));
        if (persistedUpdate is not null)
            await PersistResponseFailureMetadataBestEffortAsync(persistedUpdate);
    }

    /// <summary>Persists the failed-response marker on its user message so reopening the
    /// conversation restores the same Retry/Change model recovery card. A metadata write
    /// failure never hides the live provider failure already shown to the user.</summary>
    private async Task PersistResponseFailureMetadataBestEffortAsync(ChatMessage updated)
    {
        try
        {
            await AwaitChatOriginalAsync(_conversations.UpdateMessageMetadataAsync(
                updated.ConversationId, updated.Id, updated.MetadataJson, RequireChatOriginal().Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception cause) when (cause is IOException or InvalidOperationException or NotSupportedException
            or System.Data.Common.DbException)
        {
            System.Diagnostics.Trace.TraceWarning(
                "Chat response-failure metadata could not be persisted: {0}", cause.Message);
        }
    }

    /// <summary>Restores the durable failed-response card for the last unanswered user turn
    /// when a conversation is reopened. A later assistant response supersedes the marker.</summary>
    private void RestorePersistedResponseFailureOriginalUi()
    {
        var userIndex = _messages.FindLastIndex(message => message.Role == MessageRole.User);
        if (userIndex < 0) return;
        if (_messages.Skip(userIndex + 1).Any(message => message.Role == MessageRole.Assistant)) return;
        var user = _messages[userIndex];
        if (!ChatTranscriptMetadata.AllowsSingleModelRetry(user)) return;
        if (!user.Metadata.TryGetValue("responseFailure", out var marker) ||
            marker.ValueKind != JsonValueKind.True)
        {
            // A stopped or disconnected reply can end before its first public
            // token. Never manufacture a response or rewrite an older input.
            if (_conversation is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false }
                && _conversation.SpaceId == SpaceRegistry.ChatSpaceId && CurrentHostedOptions() is not null &&
                userIndex == _messages.Count - 1 && !user.IsCompacted)
                OfferUnansweredRetry(user, "No reply saved");
            return;
        }
        string ReadMetadata(string key) =>
            user.Metadata.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? string.Empty
                : string.Empty;
        var modelLabel = ReadMetadata("responseFailureModel");
        var reason = ReadMetadata("responseFailureReason");
        if (string.IsNullOrWhiteSpace(reason)) reason = "The model provider did not return a response.";
        var review = StorageOwner is not null && StorageReviewActor is { AccountId: null, OrganisationId: null } && NeedsStorageReview(reason);
        var title = review ? StorageHeading : "Couldn’t complete this response";
        var detail = review ? StorageHint : string.IsNullOrWhiteSpace(modelLabel) ? reason : $"{modelLabel}: {reason}";
        var canRetry = !_conversation.IsTemporary && !_conversation.IsArchived;
        _responseFailure = new ChatResponseFailure(_conversation.Id, user.Id, modelLabel, title, reason, canRetry, review);
        // Keep any real model-unavailable status owned by the shared route gate so the
        // recovery row and the restored failure card do not duplicate the same sentence.
        _scene.SetResponseFailure(true, title, detail, review);
    }

    /// <summary>For a failed initial Tasks turn the page's own accepted-input callback was not
    /// involved, but the canonical owner may already have persisted the user message. Reload
    /// that exact single unanswered user turn so the failure card can describe and retry it
    /// without duplicating the message or inventing acceptance.</summary>
    private async Task<Guid?> ResolvePersistedFailedUserMessageIdAsync(Guid conversationId)
    {
        try
        {
            var persisted = await AwaitChatOriginalAsync(
                _conversations.GetMessagesAsync(conversationId, RequireChatOriginal().Token));
            var users = persisted.Where(message => message.Role == MessageRole.User).ToArray();
            if (users.Length != 1 || persisted.Any(message => message.Role == MessageRole.Assistant)) return null;
            var user = users[0];
            await AwaitChatOriginalAsync(InvokeOriginalChatUiAsync(() =>
            {
                DemandOriginalChatPublication();
                if (_disposed || _originalWork.IsRetiring || _conversation.Id != conversationId) return;
                _messages.Clear();
                _messages.AddRange(persisted);
                RefreshMessages();
                DemandOriginalChatPublication();
            }));
            return user.Id;
        }
        catch (Exception cause) when (cause is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            RetainHandledOriginalChatCause(cause);
            return null;
        }
    }

    private IReadOnlyList<ToolActivity> RemoveFailedStreamingPlaceholdersOriginalUi()
    {
        if (_streamingMessages.Count == 0 && _thinkingStartTick.Count == 0 && _progressOperations.Count == 0) return [];
        var streamingIds = _streamingMessages.ToHashSet();
        _streamingMessages.Clear();
        foreach (var id in streamingIds)
        {
            _progressOperations.Remove(id);
            _thinkingStartTick.Remove(id);
            _thinkingEndTick.Remove(id);
        }
        // The empty AssistantStarted placeholder was never persisted or completed. Remove it
        // rather than leaving a permanent "Working…" row beside the failure state. Any genuine
        // partial text that was already streamed stays visible as text, no longer marked live.
        var receipts = new List<ToolActivity>();
        _messages.RemoveAll(message =>
        {
            if (message.Role != MessageRole.Assistant || message.ConversationId != _conversation.Id ||
                !streamingIds.Contains(message.Id) || !string.IsNullOrWhiteSpace(message.Content)) return false;
            receipts.AddRange(_recoveredTools.For(message));
            return true;
        });
        return receipts;
    }

    private static string DescribeProviderStatus(System.Net.HttpStatusCode? status) => status switch
    {
        null => "Couldn’t reach the provider. Check your connection and retry.",
        System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden =>
            "The provider refused access. Check the key and model permissions in Models.",
        System.Net.HttpStatusCode.NotFound => "Check the API base URL and model ID in Models.",
        System.Net.HttpStatusCode.TooManyRequests => "The provider is rate limiting requests. Wait a moment and retry.",
        System.Net.HttpStatusCode.PaymentRequired => "Check your credit with the provider before retrying.",
        _ => $"The provider returned HTTP {(int)status}. Check the model configuration or retry later."
    };

    private static string DescribePreflightFailure(ChatStreamEvent failure) =>
        failure.PreflightResult is { Missing.Count: > 0 } preflight
            ? string.Join(" ", preflight.Missing.Select(item => item.Reason))
            : "The selected model cannot complete this request.";

    /// <summary>Builds a bounded, user-facing reason from the real provider/model failure.
    /// AggregateException wrappers and cleanup-join sentences are skipped so the actionable
    /// cause (for example the local model's GPU/device failure) is shown instead of a generic
    /// message. No raw stack trace, credential or request payload is exposed.</summary>
    private static string DescribeResponseFailure(Exception exception)
    {
        var messages = ResponseFailureLeaves(exception)
            .Select(item => (item.Message ?? string.Empty).Trim())
            .Where(message => message.Length > 0)
            .Select(NormalizeFailureMessage)
            .Where(message => message.Length > 0 && !IsResponseFailureWrapper(message))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var preferred = messages.FirstOrDefault(ContainsActionableFailureCue) ?? messages.FirstOrDefault();
        if (preferred is null)
            return "The model provider did not return a response.";
        return preferred.Length <= 320 ? preferred : preferred[..319].TrimEnd() + "…";
    }

    private static IEnumerable<Exception> ResponseFailureLeaves(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            foreach (var child in aggregate.InnerExceptions)
                foreach (var leaf in ResponseFailureLeaves(child))
                    yield return leaf;
            yield break;
        }
        if (exception.InnerException is { } inner && !ReferenceEquals(inner, exception))
        {
            if (!string.IsNullOrWhiteSpace(exception.Message)) yield return exception;
            foreach (var leaf in ResponseFailureLeaves(inner))
                yield return leaf;
            yield break;
        }
        yield return exception;
    }

    private static string NormalizeFailureMessage(string message) =>
        string.Join(" ", message.ReplaceLineEndings(" ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static bool IsResponseFailureWrapper(string message) =>
        message.Contains("did not settle cleanly", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("causes remain retained", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("The original ordinary Chat producer", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("The Dulche response and its owned cleanup", StringComparison.OrdinalIgnoreCase) ||
        message.Equals("One or more errors occurred.", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsActionableFailureCue(string message)
    {
        string[] cues =
        [
            "gpu", "offline", "absent", "vram", "out of memory", "memory", "loading failed",
            "could not load", "not loaded", "unavailable", "refused", "no such file", "socket",
            "timed out", "timeout", "disconnected", "not responding", "failed", "error",
            "denied", "disabled", "not supported"
        ];
        return cues.Any(cue => message.Contains(cue, StringComparison.OrdinalIgnoreCase));
    }
}
