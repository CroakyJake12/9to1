using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Haven.Core;

namespace Haven.Application;

public sealed partial class ChatSessionService
{
    private sealed class ToolCallBudget(int limit)
    {
        private int _used;
        internal int Used => Volatile.Read(ref _used);
        internal int Remaining => Math.Max(0, limit - Used);
        internal void Charge(int count = 1)
        {
            if (count <= 0 || Interlocked.Add(ref _used, count) > limit)
                throw new InvalidOperationException("The turn has reached its tool-call limit.");
        }
    }

    private sealed record ToolReply(OllamaToolResponse? Response = null,
        ChatStreamEvent? Terminal = null, bool AnswerReceived = false);

    private sealed record ToolSignals(Func<RemediationRequest, bool> Permission, Action<ToolActivity> Activity);

    /// <summary>Owns exactly one typed tool dialogue. The caller supplies the actual
    /// provider, source lifetime and role-specific dispatch. Every surface follows
    /// this same sequence for questions, updates, actions, receipts and resumption.</summary>
    private sealed class ToolLoop(ToolCallBudget calls, IReadOnlyList<OllamaToolDefinition> offered,
        List<OllamaToolTurn> turns, ChatPromptBudget budget, string system, Guid reply)
    {
        private readonly HashSet<string> _issued = new(StringComparer.Ordinal);
        internal required Func<ToolLoop, Task<ToolReply>> Generate { get; init; }
        internal required Func<OllamaToolCall, ProviderModelDescriptor?, ToolSignals, CancellationToken, Task<WorkspaceToolResult>> Dispatch { get; init; }
        internal required Func<ChatToolRound.Completed, Task<bool>> Checkpoint { get; init; }
        internal required Func<Task> ValidateUpdate { get; init; }
        internal Func<Task<bool>>? ReceivedTaskSteer { get; init; }
        internal Func<bool>? Withdrawn { get; init; }
        internal Action? ConsumeQuestion { get; init; }
        internal Action<ChatToolRound.Completed>? Completed { get; init; }
        internal ChatExecutionTracker? Execution { get; init; }
        internal OriginalChatQuestion? Question { get; init; }
        internal ChatTurnSteering? Steering { get; init; }
        internal ChatAssistantUpdates? Updates { get; set; }
        internal SemaphoreSlim? CardGate { get; init; }
        internal RemediationCoordinator? Approvals { get; init; }
        internal ChatOrdinaryOriginalInvocation? Original { get; init; }
        internal bool Compact { get; init; }
        internal bool AllowParallel { get; init; }
        internal string? Answer { get; private set; }
        internal bool Interrupted { get; private set; }

        internal async Task<OllamaToolRequest> PrepareAsync(OllamaToolRequest request)
        {
            var prepared = Question is null ? request :
                await Question.PrepareRequestAsync(request, calls.Remaining >= 2).ConfigureAwait(false);
            return Compact ? budget.FitRequest(prepared) : prepared;
        }

        // Observe the actual provider-owned receipt before validating or cloning
        // individual calls. Any unbound question rejects the entire batch.
        internal ToolReply Receive(OllamaToolRequest request, OllamaToolResponse raw, bool requireOffer)
        {
            var definitions = offered;
            if (Question is not null)
            {
                definitions = Question.ObserveActualOffer(request, raw, offered, out var refused);
                if (refused) return new(Terminal: ChatStreamEvent.Question(
                    Question.Observe(OriginalChatQuestionStreamDisposition.Unavailable)));
            }
            var observed = requireOffer
                ? ChatToolSelection.RequireOfferedResponse(raw, definitions, _issued, calls.Remaining) : raw;
            return new(observed, AnswerReceived: Question?.TryObserveOriginalFollowUp(request, raw) == true);
        }

        internal async IAsyncEnumerable<ChatStreamEvent> RunAsync([EnumeratorCancellation] CancellationToken token)
        {
            var ownsCard = false;
            Interrupted = true;
            try
            {
                while (calls.Remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (Withdrawn?.Invoke() == true) yield break;
                    var answering = Question?.HasAnswerContinuation == true;
                    if (Compact && await budget.FitRoundAsync(turns, system, offered, answering).ConfigureAwait(false))
                    {
                        Question?.ObserveCompaction(turns);
                        Execution?.Update(ChatExecutionStage.LoadingContext, "Compacted earlier steps");
                    }
                    var steering = answering ? null : Steering?.Take();
                    if (steering is not null)
                    {
                        turns.Add(new OllamaToolTurn("user", steering.Text));
                        await budget.FitRoundAsync(turns, system, offered, keepExactPrefix: true).ConfigureAwait(false);
                    }
                    var step = await Generate(this).ConfigureAwait(false);
                    if (step.Terminal is { } terminal)
                    {
                        if (terminal.OriginalQuestion is not null) Execution?.Cancel();
                        yield return terminal;
                        yield break;
                    }
                    if (step.Response is not { } response || Withdrawn?.Invoke() == true) yield break;
                    if (steering is not null)
                        yield return ChatStreamEvent.Steered(Steering!, Steering!.Acknowledge(steering, response.EffectiveModel));
                    if (step.AnswerReceived)
                    {
                        yield return ChatStreamEvent.Question(Question!.Observe(OriginalChatQuestionStreamDisposition.AnswerSupplied));
                        await Question.AdvanceAsync().ConfigureAwait(false);
                        if (ownsCard) { CardGate!.Release(); ownsCard = false; }
                    }
                    if (Withdrawn?.Invoke() == true) yield break;
                    var superseded = ReceivedTaskSteer is not null && await ReceivedTaskSteer().ConfigureAwait(false);
                    if (Withdrawn?.Invoke() == true) yield break;
                    var asking = Question is { HasQuestion: true, HasAnswerContinuation: false } &&
                        response.ToolCalls is [{ Name: OriginalQuestionToolCandidate.ToolName }];
                    // A newer user instruction supersedes uninvoked proposals.
                    // It cannot suppress a question receipt already being answered.
                    if (superseded || !asking && Steering?.IsWaiting == true)
                    {
                        if (!string.IsNullOrWhiteSpace(response.Content))
                            turns.Add(new OllamaToolTurn("assistant", response.Content));
                        continue;
                    }
                    if (response.ToolCalls.Count == 0)
                    {
                        Answer = response.Content;
                        Interrupted = false;
                        yield break;
                    }

                    var assistant = new OllamaToolTurn("assistant", response.Content ?? "", response.ToolCalls)
                        { ProviderTurnKey = response.ProviderTurnKey };
                    turns.Add(assistant);
                    if (Updates is not null && Updates.TryAppend(response, out var updated) && !ReferenceEquals(Updates, updated))
                    {
                        await ValidateUpdate().ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        Updates = updated;
                        yield return ChatStreamEvent.Update(updated);
                        token.ThrowIfCancellationRequested();
                    }

                    if (asking)
                    {
                        calls.Charge();
                        ConsumeQuestion?.Invoke();
                        if (CardGate is not null)
                        {
                            await CardGate.WaitAsync(token).ConfigureAwait(false);
                            ownsCard = true;
                        }
                        if (!await Question!.PresentAsync().ConfigureAwait(false))
                        {
                            Execution?.Cancel();
                            yield return ChatStreamEvent.Question(Question.Observe(OriginalChatQuestionStreamDisposition.Unavailable));
                            yield break;
                        }
                        if (Question.IsWaiting)
                        {
                            Execution?.Update(ChatExecutionStage.WaitingForAnswer, "Waiting for answer");
                            yield return ChatStreamEvent.Question(Question.Observe(OriginalChatQuestionStreamDisposition.Waiting));
                        }
                        var decision = await Question.WaitForAnswerAsync(assistant).ConfigureAwait(false);
                        if (decision.Result is not { } answer)
                        {
                            Execution?.Cancel();
                            yield return ChatStreamEvent.Question(Question.Observe(decision.Outcome));
                            yield break;
                        }
                        budget.RecordAnswer(response.ToolCalls[0], answer);
                        turns.Add(answer);
                        Execution?.Update(ChatExecutionStage.Preparing, "Continuing with your answer");
                        continue;
                    }

                    calls.Charge(response.ToolCalls.Count);
                    using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var events = Channel.CreateUnbounded<ChatStreamEvent>(new() { SingleReader = true });
                    bool PublishPermission(RemediationRequest request)
                    {
                        if (pending.IsCancellationRequested || request.ExecutionId != Execution?.OperationId ||
                            request.ActionId == Guid.Empty || Approvals?.CanResume(request.Id) != true) return false;
                        Execution.Update(ChatExecutionStage.WaitingForApproval);
                        return events.Writer.TryWrite(ChatStreamEvent.PermissionRequired(reply, request) with
                            { ProgressOperation = AllowParallel ? Execution.OperationId : null });
                    }
                    void PublishActivity(ToolActivity activity) => events.Writer.TryWrite(ChatStreamEvent.Activity(reply, activity));
                    var signals = new ToolSignals(PublishPermission, PublishActivity);
                    var withdrawn = 0;
                    async Task<ChatToolRound.Completed[]> RunBatchAsync()
                    {
                        Task<ChatToolRound.Completed[]>? round = null;
                        try
                        {
                            round = ChatToolRound.RunAsync(response.ToolCalls,
                                call => Dispatch(call, response.EffectiveModel, signals, pending.Token), async item =>
                                {
                                    if (await Checkpoint(item).ConfigureAwait(false)) PublishActivity(item.Result.Activity);
                                    else Interlocked.Exchange(ref withdrawn, 1);
                                }, AllowParallel, pending.Token);
                            return await round.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException stopped) when (round?.IsCanceled == true &&
                            stopped.CancellationToken == pending.Token && pending.IsCancellationRequested && token.IsCancellationRequested)
                        {
                            // This exact child token belongs to the joined batch.
                            // Preserve all foreign cancellations and writer faults.
                            token.ThrowIfCancellationRequested();
                            throw;
                        }
                        finally { events.Writer.TryComplete(); }
                    }
                    var work = RunBatchAsync();
                    ChatToolRound.Completed[] results;
                    try
                    {
                        Task<bool> WaitAsync() => events.Reader.WaitToReadAsync(token).AsTask();
                        while (await (Original is null ? WaitAsync() : Original.Read(WaitAsync, token)).ConfigureAwait(false))
                        {
                            while (events.Reader.TryRead(out var signal))
                            {
                                if (signal.PermissionRequest is { } gate && Approvals?.CanResume(gate.Id) != true) continue;
                                yield return signal;
                            }
                        }
                        results = await work.ConfigureAwait(false);
                    }
                    finally
                    {
                        // A consumer may close immediately after a preview. Join
                        // its actual worker and checkpoint before releasing the branch.
                        if (!work.IsCompleted)
                        {
                            // A failing cancellation callback must not orphan a writer.
                            var joined = Task.WhenAll(pending.CancelAsync(), work);
                            try { await joined.ConfigureAwait(false); }
                            catch (Exception) when (joined.IsFaulted) { throw joined.Exception!; }
                        }
                        else if (!work.IsCompletedSuccessfully) await work.ConfigureAwait(false);
                    }
                    if (token.IsCancellationRequested)
                    {
                        Execution?.Cancel();
                        yield break;
                    }
                    if (Volatile.Read(ref withdrawn) != 0) yield break;
                    foreach (var item in results)
                    {
                        Completed?.Invoke(item);
                        budget.Record(item.Call, item.Result);
                        turns.Add(item.ToTurn());
                    }
                }
                Interrupted = false;
            }
            finally
            {
                Steering?.Close();
                try { if (Question is not null) await Question.ReleaseAsync().ConfigureAwait(false); }
                finally { if (ownsCard) CardGate!.Release(); }
            }
        }
    }
}
