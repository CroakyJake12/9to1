using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Core;
using ApprovalLevelDescriptor = NineToOne.V10.Contracts.ApprovalLevelDescriptor;

namespace Haven.Application;

/// <summary>Conversation permission modes controlling tool &amp; command approval gates.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(ApprovalModeJsonConverter))]
public enum ConversationApprovalLevel
{
    BlockAllActions = ApprovalLevelDescriptor.BlockAllActions,
    AlwaysAsk = ApprovalLevelDescriptor.AlwaysAsk,
    AllowBasicCommands = ApprovalLevelDescriptor.AllowBasicCommands,
    AutoReview = ApprovalLevelDescriptor.AutoReview,
    TrustedAccess = ApprovalLevelDescriptor.TrustedAccess,
    AllowAllActions = ApprovalLevelDescriptor.AllowAllActions
}

// Old Assistant profiles used numbers 0, 1 and 2. Write the new unambiguous
// mode names so a profile never reinterprets a previous permission as a different grant.
public sealed class ApprovalModeJsonConverter : System.Text.Json.Serialization.JsonConverter<ConversationApprovalLevel>
{
    public override ConversationApprovalLevel Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var old))
            return old switch
            {
                0 => ConversationApprovalLevel.AlwaysAsk, 1 => ConversationApprovalLevel.AllowBasicCommands,
                2 => ConversationApprovalLevel.TrustedAccess, _ => throw new JsonException("Unknown legacy permission.")
            };
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Invalid permission.");
        var name = reader.GetString();
        return name switch
        {
            "AskForApproval" or "askForApproval" => ConversationApprovalLevel.AlwaysAsk,
            "ApproveForMe" or "approveForMe" => ConversationApprovalLevel.AllowBasicCommands,
            "RunAutomatically" or "runAutomatically" => ConversationApprovalLevel.TrustedAccess,
            _ when Enum.TryParse<ConversationApprovalLevel>(name, true, out var mode) && Enum.IsDefined(mode)
                && mode.ToString().Equals(name, StringComparison.OrdinalIgnoreCase) => mode,
            _ => throw new JsonException("Unknown permission.")
        };
    }

    public override void Write(Utf8JsonWriter writer, ConversationApprovalLevel value, JsonSerializerOptions options)
    {
        if (!Enum.IsDefined(value)) throw new JsonException("Unknown permission.");
        var name = value.ToString();
        // Keep Den's existing wire casing and the default serializer's names.
        writer.WriteStringValue(options.PropertyNamingPolicy == JsonNamingPolicy.CamelCase
            ? JsonNamingPolicy.CamelCase.ConvertName(name) : name);
    }
}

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
internal sealed class OriginalChatApprovalSource(Func<RemediationRequest, bool> publish,
    IConversationAdmittedChatInputInvocation branch, Guid branchId, ChatMessage input, Func<CancellationToken, Task> check,
    ConversationOptionsOwner? owner, SemaphoreSlim? gate = null, ChatActionDeadline? deadline = null)
{
    internal ConversationOptionsOwner? Owner => owner;
    internal SemaphoreSlim? Gate => gate;
    internal TimeSpan RemainingApprovalTime(TimeSpan maximum) => deadline?.Remaining(maximum) ?? maximum;
    internal Guid BranchId => branchId;
    internal bool Publish(RemediationRequest request) => publish(request);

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

/// <summary>One scoped approval writer and the real tool-loop reader. A temporary conversation never writes a durable policy until it is saved.</summary>
public sealed class ConversationApprovalPolicyService(
    IConversationApprovalPolicyStore store,
    RemediationCoordinator remediations,
    RemediationContinuationRegistry continuations,
    DulcheExecutionPolicyService? dulchePolicy = null)
{
    public DulcheExecutionPolicyService DulchePolicy { get; } = dulchePolicy ?? new DulcheExecutionPolicyService(store);

    private sealed class Entry
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal ConversationApprovalSnapshot? Current;
        internal ConversationApprovalSnapshot? BeforeTemporary;
        internal CancellationTokenSource Changed = new();
    }
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    // A missing row carried no permission to run unattended in the older
    // schema. Preserve that boundary for existing and new conversations.
    public const ConversationApprovalLevel DefaultLevel = ConversationApprovalLevel.AlwaysAsk;

    public static string Label(ConversationApprovalLevel level) => Enum.IsDefined(level)
        ? ApprovalLevelDescriptor.Levels[(int)level].Label
        : throw new ArgumentOutOfRangeException(nameof(level));

    public static string Description(ConversationApprovalLevel level) => Enum.IsDefined(level)
        ? ApprovalLevelDescriptor.Levels[(int)level].Description : string.Empty;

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
            if (entry.Current is { SessionOnly: true } session) value = session;
            else
            {
                // Retain the exact saved revision, including the absence of a
                // choice. Temporary never inherits unattended access, and a
                // blocked conversation must not switch to asking for approval.
                entry.BeforeTemporary = entry.Current;
                value = new(conversation.Id, entry.Current?.Level == ConversationApprovalLevel.BlockAllActions
                    ? ConversationApprovalLevel.BlockAllActions : DefaultLevel, 0, SessionOnly: true);
            }
        }
        else
        {
            value = await store.ReadAsync(conversation.Id, cancellationToken).ConfigureAwait(false);
            if (entry.Current is { SessionOnly: true } temporary)
            {
                var baseline = entry.BeforeTemporary;
                if (baseline is not null ? baseline != value : value.Revision != 0)
                    throw new InvalidOperationException("The saved permission changed during Temporary chat. Reopen the original chat.");
                // A chat created as Temporary keeps its choice on explicit
                // save. Returning to an observed regular draft must not
                // broaden the saved permission, even if it was the default.
                if (temporary.Revision > 0 && value.Level != temporary.Level &&
                    (baseline is null || temporary.Level == ConversationApprovalLevel.BlockAllActions ||
                     temporary.Level == ConversationApprovalLevel.AlwaysAsk && value.Level != ConversationApprovalLevel.BlockAllActions))
                    value = await store.CompareExchangeAsync(conversation.Id, value.Revision, temporary.Level, cancellationToken)
                        .ConfigureAwait(false);
                entry.BeforeTemporary = null;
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

    public async Task<SavedApprovalCounts> SavedApprovalsAsync(Conversation conversation, ConversationApprovalSnapshot expected,
        ConversationOptionsOwner principal, SavedApprovalAction action, CancellationToken token)
    {
        if (conversation.IsTemporary || expected.SessionOnly || expected.ConversationId != conversation.Id ||
            expected != await ReadAsync(conversation, token).ConfigureAwait(false))
            throw new ConversationComposerOptionsConflictException();
        return await DulchePolicy.ManageAsync(principal, expected, action, token).ConfigureAwait(false);
    }

    // Conservative, maintained runtime/name pairs only. A model's description or an MCP
    // tool's claim of being read-only is not authority to lower the approval threshold.
    public static CapabilityRiskClass Risk(ToolRuntimeKind runtime, string tool) => (runtime, tool) switch
    {
        (ToolRuntimeKind.Computer, "computer_snapshot" or "computer_list_windows") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Browser, "browser_snapshot" or "browser_read_page" or "web_search" or "web_fetch") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.NativeClock, NativeClock.ToolName) => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Workspace, "list_files" or "read_file" or "search_files" or "preview_change_set" or "git_status" or "git_diff") => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Boards, BoardsToolRuntime.ListNotebooksTool or BoardsToolRuntime.ReadNotebookTool) => CapabilityRiskClass.ReadOnly,
        (ToolRuntimeKind.Platform, "tool_register_overview" or "tool_register_search" or "tool_register_schema" or
            "sandbox_list_files" or "sandbox_read_file" or "blitz_status") => CapabilityRiskClass.ReadOnly,
        _ => CapabilityRiskClass.Consequential
    };

    private static string ApprovalDetail(DulcheExecutionPolicyDecision decision, string description)
    {
        var provider = decision.Provider switch
        {
            DulcheExecutionProviderKind.DulcheRitz => "Ritz · runs on this device with access to local files and the network",
            DulcheExecutionProviderKind.DulcheSandbox => "Isolated code session · no host files or network",
            DulcheExecutionProviderKind.Blitz => "Blitz · visible app surface",
            DulcheExecutionProviderKind.ExternalMcp => "External connection",
            _ => "9to1"
        };
        return $"{provider}\n{decision.Reason}\n{SensitiveTextRedactor.Redact(description, 8192)}";
    }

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
            var decision = await DulchePolicy.EvaluateAsync(permit.Snapshot, liveChat?.BranchId ?? Guid.Empty,
                runtime, call, requireOnce, permit.Token, liveChat?.Owner).ConfigureAwait(false);
            permit.Basis = decision.Reason;
            if (decision.FromSavedGrant) permit.SavedGrant = decision;
            if (decision.Verdict == DulchePolicyVerdictKind.Deny)
            {
                permit.Refuse(decision.Reason);
                return permit;
            }
            if (decision.Verdict == DulchePolicyVerdictKind.Allow) return permit;
            var now = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            permit.RequestId = id;
            var request = new RemediationRequest(id, executionId, actionId, RemediationType.PermissionRequest,
                runtime switch
                {
                    ToolRuntimeKind.NativeClock when call.Name == NativeClock.ToolName => "Allow access to the clock?",
                    ToolRuntimeKind.Assignment => "Allow this assignment?",
                    _ => "Allow " + call.Name.Replace('_', ' ') + "?"
                },
                ApprovalDetail(decision, description) +
                    (decision.CanRemember ? "\nSaved choices apply to this exact tool and arguments. Always Allow applies across this profile." : ""),
                "conversation-approval:" + conversation.Id.ToString("N"), "Conversation approval", null,
                [], decision.CanRemember ? ["Deny", "Allow Once", "Allow in this Thread", "Always Allow"] : ["Deny", "Allow Once"],
                RemediationSensitivity.Normal, CanRetry: false, CanResume: true,
                TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), RemediationState.Waiting, now, now);
            async Task<RemediationContinuationResult> ResumeAsync(RemediationResolution resolution, CancellationToken token)
            {
                var action = resolution.Action;
                if (!resolution.Approved || action is not ("Allow Once" or "Allow in this Thread" or "Always Allow") ||
                    action != "Allow Once" && !decision.CanRemember)
                {
                    permit.Refuse("The command was denied. No tool ran.");
                    return new(false, permit.Refusal!);
                }
                permit.Basis = action;
                if (!permit.TryApprove())
                    return new(false, "The original pending action is no longer available.");
                // The continuation never dispatches a tool. The retained original tool
                // producer resumes and acknowledges its actual result through this permit.
                var result = await permit.Completion.WaitAsync(token).ConfigureAwait(false);
                if (result.Succeeded && action != "Allow Once" && !permit.Token.IsCancellationRequested)
                    await DulchePolicy.RememberAsync(decision, permit.Snapshot, call.Name, action == "Always Allow", token)
                        .ConfigureAwait(false);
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
                    // Serialize visible decisions, never previously authorised tools.
                    if (liveChat.Gate is { } gate)
                    {
                        var queued = gate.WaitAsync(permit.Token);
                        try { await queued.ConfigureAwait(false); }
                        catch (OperationCanceledException stopped) when (queued.IsCanceled &&
                            permit.Token.IsCancellationRequested && stopped.CancellationToken == permit.Token)
                        {
                            permit.Refuse("The approval queue closed before this tool ran.");
                            return permit;
                        }
                    }
                    try
                    {
                        await remediations.WaitForOriginalChatApprovalAsync(request, continuations, permit, liveChat,
                            CheckOriginalAsync, ResumeAsync, Cancel).ConfigureAwait(false);
                    }
                    finally { liveChat.Gate?.Release(); }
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
            catch (OperationCanceledException) when (permit.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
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
        if (permit.SavedGrant is { } grant)
            await DulchePolicy.ValidateSavedGrantAsync(grant, cancellationToken).ConfigureAwait(false);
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
    internal DulcheExecutionPolicyDecision? SavedGrant { get; set; }
    internal Task Approved => _approved.Task;
    internal bool ExplicitlyApproved => _approved.Task.IsCompletedSuccessfully && _approved.Task.Result && Allowed;
    internal Task<RemediationContinuationResult> Completion => _completion.Task;
    public CancellationToken Token => _cancellation;
    public string? Refusal { get; private set; }
    public string Basis { get; internal set; } = string.Empty;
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
