using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Conversation approval cadence only. These values never grant source, capability,
/// device or sandbox authority; each actual runtime retains its existing admission owner.</summary>
public enum ConversationApprovalLevel { AskForApproval = 0, ApproveForMe = 1, RunAutomatically = 2 }

public sealed record ConversationApprovalSnapshot(
    Guid ConversationId, ConversationApprovalLevel Level, long Revision, bool SessionOnly = false);

public interface IConversationApprovalPolicyStore
{
    Task<ConversationApprovalSnapshot> ReadAsync(Guid conversationId, CancellationToken cancellationToken);
    Task<ConversationApprovalSnapshot> CompareExchangeAsync(Guid conversationId, long expectedRevision,
        ConversationApprovalLevel level, CancellationToken cancellationToken);
}

/// <summary>The admitted input and the real inline signal of a single pending
/// Chat call. A saved blocker or a delegate alone cannot recreate this source.</summary>
internal sealed class OriginalChatApprovalSource(TaskCompletionSource<RemediationRequest> signal,
    IConversationAdmittedChatInputInvocation branch, Guid branchId, ChatMessage input, Func<CancellationToken, Task> check)
{
    internal bool Publish(RemediationRequest request) => signal.TrySetResult(request);

    internal Task RevalidateAsync(Conversation conversation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false } ||
            conversation.Id != branch.ConversationId || input.ConversationId != conversation.Id ||
            input.Role != MessageRole.User || input.Id == Guid.Empty || branchId == Guid.Empty ||
            branch.BranchId != branchId || branch is not IConversationPendingInput)
            throw new InvalidOperationException("The original Chat is no longer waiting for this action.");
        return check(token);
    }
}

/// <summary>One scoped approval writer and the real tool-loop reader. Legacy conversations
/// start at Ask; a temporary conversation never writes a durable policy until it is saved.</summary>
public sealed class ConversationApprovalPolicyService(
    IConversationApprovalPolicyStore store,
    RemediationCoordinator remediations,
    RemediationContinuationRegistry continuations)
{
    private sealed class Entry
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal ConversationApprovalSnapshot? Current;
        internal CancellationTokenSource Changed = new();
    }
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public static string Label(ConversationApprovalLevel level) => level switch
    {
        ConversationApprovalLevel.AskForApproval => "Ask for approval",
        ConversationApprovalLevel.ApproveForMe => "Approve for me",
        ConversationApprovalLevel.RunAutomatically => "Run automatically",
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    private static void Validate(Conversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.Id == Guid.Empty || conversation.IsArchived)
            throw new InvalidOperationException("The current conversation cannot change or use approval policy.");
    }

    private static async Task RetireAsync(CancellationTokenSource prior)
    {
        try { await prior.CancelAsync().ConfigureAwait(false); }
        finally { prior.Dispose(); }
    }

    private static Task Publish(Entry entry, ConversationApprovalSnapshot value)
    {
        if (entry.Current == value) return Task.CompletedTask;
        var previous = entry.Changed;
        entry.Changed = new();
        entry.Current = value;
        // Callbacks run asynchronously; the caller releases Gate before awaiting this task.
        return RetireAsync(previous);
    }

    private async Task<(ConversationApprovalSnapshot Snapshot, Task Retired)> ReadLockedAsync(
        Entry entry, Conversation conversation, CancellationToken cancellationToken)
    {
        ConversationApprovalSnapshot value;
        if (conversation.IsTemporary)
        {
            value = entry.Current is { SessionOnly: true } temporary ? temporary :
                new(conversation.Id, ConversationApprovalLevel.AskForApproval, 0, SessionOnly: true);
        }
        else
        {
            value = await store.ReadAsync(conversation.Id, cancellationToken).ConfigureAwait(false);
            if (entry.Current is { SessionOnly: true } temporary)
            {
                // This same temporary chat has been explicitly saved by its existing owner.
                // A different durable revision cannot be overwritten by an old session.
                if (value.Revision != 0)
                    throw new InvalidOperationException("A durable approval policy already exists for this saved chat. Reopen it before changing policy.");
                value = await store.CompareExchangeAsync(conversation.Id, 0, temporary.Level, cancellationToken).ConfigureAwait(false);
            }
        }
        if (value.ConversationId != conversation.Id || !Enum.IsDefined(value.Level) || value.Revision < 0)
            throw new InvalidOperationException("The saved conversation approval policy is invalid.");
        return (value, Publish(entry, value));
    }

    public async Task<ConversationApprovalSnapshot> ReadAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        Validate(conversation);
        var entry = _entries.GetOrAdd(conversation.Id, static _ => new());
        Task retired = Task.CompletedTask;
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var read = await ReadLockedAsync(entry, conversation, cancellationToken).ConfigureAwait(false);
            retired = read.Retired;
            return read.Snapshot;
        }
        finally
        {
            entry.Gate.Release();
            await retired.ConfigureAwait(false);
        }
    }

    public async Task<ConversationApprovalSnapshot> SetAsync(Conversation conversation,
        ConversationApprovalSnapshot expected, ConversationApprovalLevel level, CancellationToken cancellationToken)
    {
        Validate(conversation);
        if (!Enum.IsDefined(level) || expected.ConversationId != conversation.Id)
            throw new ArgumentException("The approval choice does not identify the original conversation.");
        var entry = _entries.GetOrAdd(conversation.Id, static _ => new());
        var retired = new List<Task>();
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var read = await ReadLockedAsync(entry, conversation, cancellationToken).ConfigureAwait(false);
            retired.Add(read.Retired);
            if (read.Snapshot != expected)
                throw new InvalidOperationException("This conversation's approval policy changed. Reopen Permissions before choosing again.");
            if (read.Snapshot.Level == level) return read.Snapshot;
            cancellationToken.ThrowIfCancellationRequested();
            var updated = conversation.IsTemporary
                ? new ConversationApprovalSnapshot(conversation.Id, level, checked(expected.Revision + 1), SessionOnly: true)
                : await store.CompareExchangeAsync(conversation.Id, expected.Revision, level, cancellationToken).ConfigureAwait(false);
            retired.Add(Publish(entry, updated));
            return updated;
        }
        finally
        {
            entry.Gate.Release();
            await Task.WhenAll(retired).ConfigureAwait(false);
        }
    }

    // Conservative, maintained runtime/name pairs only. A model's description or an MCP
    // tool's claim of being read-only is not authority to lower the approval threshold.
    public static CapabilityRiskClass Risk(ToolRuntimeKind runtime, string tool) => (runtime, tool) switch
    {
        (ToolRuntimeKind.Workspace, "list_files" or "read_file" or "search_files" or "preview_change_set") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Computer, "computer_snapshot" or "computer_list_windows") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Browser, "browser_snapshot" or "browser_read_page" or "web_search" or "web_fetch") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.NativeClock, NativeClock.ToolName) => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Boards, BoardsToolRuntime.ListNotebooksTool or BoardsToolRuntime.ReadNotebookTool) => CapabilityRiskClass.ReadOnly,
        _ => CapabilityRiskClass.Consequential
    };

    private static string CallDigest(OllamaToolCall call)
    {
        var arguments = call.Arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { call.Name, call.Id, Arguments = arguments })))).ToLowerInvariant();
    }

    public Task<ConversationToolApproval> AcquireAsync(Conversation conversation, OllamaToolCall call,
        ToolRuntimeKind runtime, Guid executionId, Guid actionId, string description, CancellationToken cancellationToken,
        Action<RemediationRequest>? requestObserved = null) =>
        AcquireForDispatchAsync(conversation, call, runtime, executionId, actionId, description,
            cancellationToken, requestObserved, requireOnce: false);

    // A source-specific Ask is stricter than the conversation cadence. It permits
    // this exact call only and cannot be converted into a standing grant.
    internal Task<ConversationToolApproval> AcquireForDispatchAsync(Conversation conversation, OllamaToolCall call,
        ToolRuntimeKind runtime, Guid executionId, Guid actionId, string description, CancellationToken cancellationToken,
        Action<RemediationRequest>? requestObserved, bool requireOnce) =>
        AcquireForDispatchAsync(conversation, call, runtime, executionId, actionId, description, cancellationToken,
            requestObserved, requireOnce, null);

    internal async Task<ConversationToolApproval> AcquireForDispatchAsync(Conversation conversation, OllamaToolCall call,
        ToolRuntimeKind runtime, Guid executionId, Guid actionId, string description, CancellationToken cancellationToken,
        Action<RemediationRequest>? requestObserved, bool requireOnce, OriginalChatApprovalSource? liveChat)
    {
        Validate(conversation);
        var entry = _entries.GetOrAdd(conversation.Id, static _ => new());
        ConversationToolApproval permit;
        Task retired = Task.CompletedTask;
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var read = await ReadLockedAsync(entry, conversation, cancellationToken).ConfigureAwait(false);
            retired = read.Retired;
            permit = new(read.Snapshot, CallDigest(call), entry.Changed.Token, cancellationToken, continuations);
        }
        finally
        {
            entry.Gate.Release();
            await retired.ConfigureAwait(false);
        }
        try
        {
            var ask = requireOnce || permit.Snapshot.Level == ConversationApprovalLevel.AskForApproval ||
                (permit.Snapshot.Level == ConversationApprovalLevel.ApproveForMe && Risk(runtime, call.Name) >= CapabilityRiskClass.Consequential);
            if (!ask) return permit;
            var now = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            permit.RequestId = id;
            var request = new RemediationRequest(id, executionId, actionId, RemediationType.PermissionRequest,
                "Approve " + call.Name.Replace('_', ' ') + "?",
                SensitiveTextRedactor.Redact(description, 1200) + (requireOnce
                    ? "\nOnly this request will be approved."
                    : "\nApprove once allows only this call. Allow for this conversation changes this chat's approval policy. Always allow sets this chat to Run automatically. Source, device, model and sandbox restrictions still apply."),
                "conversation-approval:" + conversation.Id.ToString("N"), "Conversation approval", null,
                [], requireOnce ? ["Approve once", "Cancel"] : ["Approve once", "Allow for this conversation", "Always allow", "Cancel"],
                RemediationSensitivity.Normal,
                CanRetry: false, CanResume: true, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60),
                RemediationState.Waiting, now, now);
            async Task<RemediationContinuationResult> ResumeAsync(RemediationResolution resolution, CancellationToken token)
            {
                if (!resolution.Approved || requireOnce && resolution.Action != "Approve once")
                {
                    permit.Refuse("The pending tool approval was cancelled. The tool was not dispatched.");
                    return new(false, permit.Refusal!);
                }
                if (!permit.TryApprove())
                    return new(false, "The original pending action is no longer available.");
                // The continuation never dispatches a tool. The retained original tool
                // producer resumes and acknowledges its actual result through this permit.
                var result = await permit.Completion.WaitAsync(token).ConfigureAwait(false);
                if (resolution.Action is "Allow for this conversation" or "Always allow")
                {
                    // Apply the broader policy only after the exact pending action has completed,
                    // so changing the snapshot cannot withdraw the call that was just approved.
                    var level = resolution.Action == "Always allow"
                        ? ConversationApprovalLevel.RunAutomatically
                        : ConversationApprovalLevel.ApproveForMe;
                    var current = await ReadAsync(conversation, token).ConfigureAwait(false);
                    if (current == permit.Snapshot)
                        await SetAsync(conversation, current, level, token).ConfigureAwait(false);
                }
                return result;
            }
            void Cancel() => permit.Refuse("The pending tool approval was cancelled. The tool was not dispatched.");
            async Task CheckOriginalAsync(CancellationToken token)
            {
                await liveChat!.RevalidateAsync(conversation, token).ConfigureAwait(false);
                await ValidateAsync(conversation, call, permit, token).ConfigureAwait(false);
            }

            if (liveChat is null)
            {
                var waiting = await remediations.RequestAsync(request, ResumeAsync, Cancel, permit.Token)
                    .ConfigureAwait(false);
                requestObserved?.Invoke(waiting);
            }
            try
            {
                if (liveChat is not null)
                {
                    await remediations.WaitForOriginalChatApprovalAsync(request, continuations, permit, liveChat,
                        CheckOriginalAsync, ResumeAsync, Cancel).ConfigureAwait(false);
                    if (!permit.ExplicitlyApproved)
                    {
                        if (permit.Allowed) permit.Refuse("The original Chat received no approval. The tool did not run.");
                        return permit;
                    }
                    await CheckOriginalAsync(permit.Token).ConfigureAwait(false);
                }
                else
                {
                    await permit.Approved.WaitAsync(TimeSpan.FromSeconds(60), permit.Token).ConfigureAwait(false);
                    if (permit.Allowed) await ValidateAsync(conversation, call, permit, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (TimeoutException) when (liveChat is null)
            {
                permit.Refuse("Approval timed out. The tool was not dispatched; retry the original action when ready.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                permit.Refuse("The conversation approval policy changed. The original tool was not dispatched.");
            }
            return permit;
        }
        catch
        {
            permit.Dispose();
            throw;
        }
    }

    public async Task ValidateAsync(Conversation conversation, OllamaToolCall call,
        ConversationToolApproval permit, CancellationToken cancellationToken)
    {
        permit.Token.ThrowIfCancellationRequested();
        var current = await ReadAsync(conversation, cancellationToken).ConfigureAwait(false);
        if (current != permit.Snapshot || CallDigest(call) != permit.CallDigest)
            throw new InvalidOperationException("The original conversation approval or tool arguments changed before dispatch.");
        permit.Token.ThrowIfCancellationRequested();
    }
}

/// <summary>One original invocation. Disposing or changing policy retires its continuation;
/// it cannot turn a saved blocker into a detached replay after a page/process restart.</summary>
public sealed class ConversationToolApproval : IDisposable
{
    private readonly CancellationTokenSource _token;
    private readonly CancellationToken _cancellation;
    private readonly RemediationContinuationRegistry _continuations;
    private readonly TaskCompletionSource<bool> _approved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<RemediationContinuationResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;
    internal ConversationToolApproval(ConversationApprovalSnapshot snapshot, string digest,
        CancellationToken changed, CancellationToken original, RemediationContinuationRegistry continuations)
    {
        Snapshot = snapshot; CallDigest = digest; _continuations = continuations;
        _token = CancellationTokenSource.CreateLinkedTokenSource(changed, original);
        _cancellation = _token.Token;
    }
    public ConversationApprovalSnapshot Snapshot { get; }
    internal string CallDigest { get; }
    internal Guid? RequestId { get; set; }
    internal Task Approved => _approved.Task;
    internal bool ExplicitlyApproved => _approved.Task.IsCompletedSuccessfully && _approved.Task.Result && Allowed;
    internal Task<RemediationContinuationResult> Completion => _completion.Task;
    public CancellationToken Token => _cancellation;
    public string? Refusal { get; private set; }
    public bool Allowed => Refusal is null;
    internal bool TryApprove() => Volatile.Read(ref _disposed) == 0 && !Token.IsCancellationRequested && _approved.TrySetResult(true);
    internal void Refuse(string reason)
    {
        Refusal = reason;
        _approved.TrySetResult(false);
        _completion.TrySetResult(new(false, reason));
    }
    public void Complete(WorkspaceToolResult result) =>
        _completion.TrySetResult(new(result.Activity.Succeeded,
            result.Activity.Succeeded ? "The original approved action completed." : "The original approved action did not complete.",
            result.Activity.Succeeded ? null : SensitiveTextRedactor.Redact(result.Activity.Detail, 1200)));
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (RequestId is { } id) _continuations.Remove(id);
        _completion.TrySetResult(new(false, "The original action ended or was withdrawn; no detached replay is available."));
        _token.Dispose();
    }
}
