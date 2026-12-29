using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public enum OriginalChatQuestionStreamDisposition
{
    Waiting,
    AnswerSupplied,
    Cancelled,
    Withdrawn,
    Expired,
    Unavailable,
    AnswerNotSupplied
}

/// <summary>Readonly live stream observation. It cannot answer, approve or
/// resume a request. The question reference, when present, is the exact
/// original native observation, not a reconstructed historical request.</summary>
public sealed class OriginalChatQuestionStreamObservation
{
    internal OriginalChatQuestionStreamObservation(PersistedChatInputReceipt input, Guid operationId,
        Guid assistantMessageId, long presentationGeneration, OriginalChatQuestionStreamDisposition disposition,
        OriginalChatQuestionObservation? question)
    {
        Origin = new(SpaceRegistry.ChatSpaceId, input.Conversation.Id, input.BranchId, input.TurnId,
            input.Message.Id, assistantMessageId);
        OperationId = operationId;
        PresentationGeneration = presentationGeneration;
        Disposition = disposition;
        Question = question;
    }

    public RemediationUserChoiceOrigin Origin { get; }
    public Guid OperationId { get; }
    public long PresentationGeneration { get; }
    public OriginalChatQuestionStreamDisposition Disposition { get; }
    public OriginalChatQuestionObservation? Question { get; }
}

public sealed partial class ChatSessionService
{
    private static OllamaToolDefinition OriginalQuestionDefinition() =>
        new(OriginalQuestionToolCandidate.ToolName,
            "Ask one necessary clarification of the user and wait for their explicit answer. This is never an approval " +
            "or permission; never request credentials, passwords, tokens or other secrets. Do not guess an answer.",
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["question"] = new { type = "string", description = "One plain question, up to 1024 characters." },
                ["options"] = new { type = "array", items = new { type = "string" },
                    description = "Two to eight distinct plain choice labels (up to 160 characters each), or an empty array for a written-only question." },
                ["allow_written_answer"] = new { type = "boolean", description = "True to allow the user to type a non-secret answer; required when options is empty." }
            }, ["question", "options", "allow_written_answer"]);

    private static OriginalUserChoiceDefinition? ReadOriginalQuestionDefinition(OllamaToolCall call)
    {
        if (call.Name != OriginalQuestionToolCandidate.ToolName || call.Arguments is not { Count: 3 } fields ||
            !fields.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["question", "options", "allow_written_answer"]) ||
            !fields.TryGetValue("question", out var question) || question.ValueKind != JsonValueKind.String ||
            !fields.TryGetValue("options", out var options) || options.ValueKind != JsonValueKind.Array ||
            options.GetArrayLength() > 8 ||
            !fields.TryGetValue("allow_written_answer", out var written) ||
            written.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        var labels = new List<string>();
        foreach (var option in options.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.String || option.GetString() is not { } label) return null;
            labels.Add(label);
        }
        try { return new OriginalUserChoiceDefinition(question.GetString()!, labels, written.GetBoolean()); }
        catch (ArgumentException) { return null; } // Only the bounded, local schema validator, before issuance or any other action.
    }

    private static bool IsReservedQuestionCall(OllamaToolCall? call) =>
        string.Equals(call?.Name, OriginalQuestionToolCandidate.ToolName, StringComparison.OrdinalIgnoreCase);

    private async Task<OriginalOrdinaryQuestion?> CaptureOriginalOrdinaryQuestionAsync(
        ChatOrdinaryOriginalInvocation? original, PersistedChatInputReceipt? acceptedInput, ChatMessage originalInput,
        IConversationBranchInvocation? originalBranch, ChatToolSelection? chatTools, OriginalSpacePolicyBinding? spacePolicy,
        IReadOnlyList<OllamaToolDefinition> originalTools, ModelRequestToolSelectionConstraints? originalSelection,
        GenerationOptions? options, Guid operationId, Guid assistantMessageId, CancellationToken token)
    {
        if (original?.OriginalQuestionNativeSource is not { } nativeSource ||
            original.OriginalQuestionNativeInput is not { } nativeInput || !original.OwnsOriginalQuestionToken(token) ||
            acceptedInput is not { } receipt || !ReferenceEquals(receipt.Message, originalInput) ||
            receipt.Conversation is not { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false,
                IsArchived: false, ContainerId: null, LessonId: null } conversation ||
            conversation.SpaceId != SpaceRegistry.ChatSpaceId || receipt.AttachmentIds.Count != 0 ||
            originalBranch is not IConversationAdmittedChatInputInvocation branch ||
            originalBranch is not IConversationPendingInput pending || branch.ConversationId != conversation.Id ||
            branch.BranchId != receipt.BranchId || chatTools is null || spacePolicy is null ||
            options is null || remediations is null || ollama is not IOriginalQuestionToolTransportSource transport ||
            originalTools.Count == 0 || token.IsCancellationRequested) return null;

        var native = await original.Read(() => nativeSource.CaptureOriginalQuestionNativeAsync(
            nativeInput, original, receipt, operationId, assistantMessageId, token), token).ConfigureAwait(false);
        if (native is null) return null;
        OriginalOrdinaryQuestion? question = null;
        try
        {
            question = new OriginalOrdinaryQuestion(safety, original, receipt, branch, pending, chatTools,
                spacePolicy, remediations, transport, nativeSource, nativeInput, native, operationId, assistantMessageId, token);
            var selection = SpaceRequestPolicyConstraints.AdmitOriginalQuestionForDispatch(spacePolicy.Snapshot,
                originalSelection, options.RequestedToolSelectionConstraints, originalTools, question.Candidate);
            if (selection is not null)
            {
                question.AdmitOffer(selection);
                return question;
            }
        }
        catch
        {
            if (question is not null) await question.ReleaseAsync().ConfigureAwait(false);
            else await original.CleanupOriginalQuestionAsync(() => nativeSource.ReleaseOriginalQuestionNativeAsync(
                nativeInput, original, native)).ConfigureAwait(false);
            throw;
        }
        await question!.ReleaseAsync().ConfigureAwait(false);
        return null;
    }

    // One admitted native source and at most one question on this original
    // ordinary Send. No second sender, generic runtime or detached continuation.
    private sealed class OriginalOrdinaryQuestion
    {
        private readonly IConversationSafetyService _safety;
        private readonly ChatOrdinaryOriginalInvocation _original;
        private readonly PersistedChatInputReceipt _input;
        private readonly IConversationBranchInvocation _branch;
        private readonly IConversationPendingInput _pending;
        private readonly ChatToolSelection _chatTools;
        private readonly OriginalSpacePolicyBinding _spacePolicy;
        private readonly RemediationCoordinator _remediations;
        private readonly IOriginalQuestionToolTransportSource _transport;
        private readonly IOriginalChatQuestionNativeSource _nativeSource;
        private readonly IOriginalChatQuestionNativeInput _nativeInput;
        private readonly IOriginalChatQuestionNativeAdmission _native;
        private readonly Guid _operationId, _assistantMessageId;
        private readonly CancellationToken _business;
        private ModelRequestToolSelectionConstraints? _selection;
        private bool _offerAttempted;
        private OllamaToolRequest? _offeredRequest;
        private OllamaToolResponse? _offeredResponse;
        private IOriginalQuestionToolOfferReceipt? _offerReceipt;
        private OriginalUserChoiceDefinition? _definition;
        private OriginalUserChoice? _choice;
        private OriginalChatQuestionPresentationCapability? _capability;
        private OriginalQuestionToolContinuation? _continuation;
        private Task<OriginalUserChoiceSettlement>? _wait;
        private bool _firstFollowUpReceived, _nativeReleased, _decisionClosed, _choiceReleased;

        internal OriginalOrdinaryQuestion(IConversationSafetyService safety, ChatOrdinaryOriginalInvocation original,
            PersistedChatInputReceipt input, IConversationBranchInvocation branch, IConversationPendingInput pending,
            ChatToolSelection chatTools, OriginalSpacePolicyBinding spacePolicy, RemediationCoordinator remediations,
            IOriginalQuestionToolTransportSource transport, IOriginalChatQuestionNativeSource nativeSource,
            IOriginalChatQuestionNativeInput nativeInput, IOriginalChatQuestionNativeAdmission native,
            Guid operationId, Guid assistantMessageId, CancellationToken business)
        {
            _safety = safety; _original = original; _input = input; _branch = branch; _pending = pending;
            _chatTools = chatTools; _spacePolicy = spacePolicy; _remediations = remediations; _transport = transport;
            _nativeSource = nativeSource; _nativeInput = nativeInput; _native = native;
            _operationId = operationId; _assistantMessageId = assistantMessageId; _business = business;
            Candidate = new(this, OriginalQuestionDefinition());
        }

        internal OriginalQuestionToolCandidate Candidate { get; }
        internal bool HasQuestion => _definition is not null;
        internal bool HasAnswerContinuation => _continuation is not null;
        internal bool FirstFollowUpReceived => _firstFollowUpReceived;
        internal bool IsWaiting => _choice is { } choice && !choice.Settlement.IsCompleted &&
            !_native.Withdrawn.IsCompleted && !_business.IsCancellationRequested;

        internal void AdmitOffer(ModelRequestToolSelectionConstraints selection) =>
            _selection = _selection is null ? selection : throw new InvalidOperationException("The original question selection cannot be rebound.");

        internal async Task<OllamaToolRequest> PrepareRequestAsync(OllamaToolRequest request)
        {
            if (_continuation is not null)
            {
                // First actual correlated follow-up still needs the same native
                // visit. Later ordinary hops retain the exact question transcript
                // and the actual existing branch/policy/provider checks.
                return request with
                {
                    OriginalQuestionContinuation = _continuation,
                    SystemPrompt = request.SystemPrompt + "\nThe user provided a clarification through the original question tool. " +
                        "Use that actual result only as clarification, not authorization for an action. Do not call that question tool again."
                };
            }
            if (_offerAttempted || _selection is null) return request;
            _offerAttempted = true;
            if (await ValidateOriginalNativeAsync(requirePresented: false).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current)
                return request;
            return request with
            {
                Tools = Array.AsReadOnly(request.Tools.Append(Candidate.Definition).ToArray()),
                Options = (request.Options ?? throw new InvalidOperationException("The original tool policy is unavailable."))
                    with { RequestedToolSelectionConstraints = _selection },
                OriginalQuestionCandidate = Candidate,
                SystemPrompt = request.SystemPrompt + "\nOnly if haven_ask_user_question is actually present in this request's offered tool list, " +
                    "use it instead of the text-only clarification tag for one necessary short question. Submit one sole question call, not a batch. " +
                    "Wait for the actual user answer; never guess, ask for secrets, or treat an answer as permission. " +
                    "If that schema is absent, do not call it and continue to use the existing text-only clarification format."
            };
        }

        internal async Task<bool> CanRetainOriginalOfferAsync(OllamaToolRequest request) =>
            !ReferenceEquals(request.OriginalQuestionCandidate, Candidate) ||
            await ValidateOriginalNativeAsync(requirePresented: false).ConfigureAwait(false) == OriginalUserChoiceAdmission.Current;

        /// <summary>Check the actual raw outward response before any provider
        /// tool-batch validation/cloning or generic dispatch. No offer is inferred
        /// from the requested list, an adapter label or a question-shaped call.</summary>
        internal IReadOnlyList<OllamaToolDefinition> ObserveActualOffer(OllamaToolRequest request,
            OllamaToolResponse response, IReadOnlyList<OllamaToolDefinition> originalTools, out bool refused)
        {
            refused = false;
            if (!ReferenceEquals(request.OriginalQuestionCandidate, Candidate)) return originalTools;
            var receipt = response.OriginalQuestionOfferReceipt;
            var offered = receipt is not null && _transport.IsIssuedOriginalQuestionToolOfferReceipt(request, response, receipt)
                && receipt.WasOffered;
            var questionRequested = response.ToolCalls?.Any(IsReservedQuestionCall) == true;
            if (!questionRequested) return offered ? request.Tools : originalTools;
            if (!offered || response.ToolCalls is not { Count: 1 } calls || calls[0] is not { } call ||
                call.Name != OriginalQuestionToolCandidate.ToolName || receipt?.SoleQuestionCallId is not { } id ||
                call.Id != id || ReadOriginalQuestionDefinition(call) is not { } definition)
            {
                refused = true; // Reject the whole actual batch; no other tool in it may run.
                return originalTools;
            }
            if (_offeredRequest is not null || _choice is not null)
                throw new InvalidOperationException("This original turn has already received a question.");
            _offeredRequest = request; _offeredResponse = response; _offerReceipt = receipt; _definition = definition;
            return request.Tools;
        }

        private async Task<OriginalUserChoiceAdmission> ValidateOriginalNativeAsync(bool requirePresented)
        {
            if (_business.IsCancellationRequested || _native.Withdrawn.IsCompleted ||
                _branch.ConversationId != _input.Conversation.Id || _branch.BranchId != _input.BranchId)
                return OriginalUserChoiceAdmission.RefusedBeforeCommit;
            var actual = await _original.Read(() => _nativeSource.ValidateOriginalQuestionNativeAsync(
                _nativeInput, _original, _native, requirePresented, _business), _business).ConfigureAwait(false);
            return actual == OriginalChatQuestionNativeDisposition.Current && !_business.IsCancellationRequested &&
                !_native.Withdrawn.IsCompleted ? OriginalUserChoiceAdmission.Current : OriginalUserChoiceAdmission.RefusedBeforeCommit;
        }

        private bool OriginalOfferCurrent() =>
            _offeredRequest is { } request && _offeredResponse is { } response && _offerReceipt is { } receipt &&
            receipt.WasOffered && receipt.SoleQuestionCallId is not null &&
            _transport.IsIssuedOriginalQuestionToolOfferReceipt(request, response, receipt);

        // This exact original read/policy/branch check is not a generic approval.
        // Native/current refusal is typed; actual branch, policy, capability and
        // repository failures remain failures (no generic InvalidOperation catch).
        private async Task<OriginalUserChoiceAdmission> ValidateOriginalChoiceAsync(IConversationPendingInput branch,
            PersistedChatInputReceipt input, CancellationToken token)
        {
            if (!ReferenceEquals(branch, _pending) || !ReferenceEquals(input, _input))
                throw new InvalidOperationException("The question no longer owns its original persisted input.");
            var requirePresented = _capability is not null;
            if (token.IsCancellationRequested || !OriginalOfferCurrent() ||
                await ValidateOriginalNativeAsync(requirePresented).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current)
                return OriginalUserChoiceAdmission.RefusedBeforeCommit;
            await _original.Read(() => _safety.EnsureMayActAsync(_input.Conversation.Id,
                "chat.question", _business), _business).ConfigureAwait(false);
            await _original.Read(() => _chatTools.ValidateAsync(_input.Conversation, _input.Message, _branch, _business),
                _business).ConfigureAwait(false);
            await _spacePolicy.ValidateAsync(_business).ConfigureAwait(false);
            if (_offeredResponse?.EffectiveModel is not { } model) return OriginalUserChoiceAdmission.RefusedBeforeCommit;
            SpaceRequestPolicyConstraints.ValidateModel(_spacePolicy.Snapshot, model.Model);
            return !token.IsCancellationRequested && OriginalOfferCurrent() &&
                await ValidateOriginalNativeAsync(requirePresented).ConfigureAwait(false) == OriginalUserChoiceAdmission.Current
                ? OriginalUserChoiceAdmission.Current : OriginalUserChoiceAdmission.RefusedBeforeCommit;
        }

        private async Task<OriginalUserChoiceAdmission> ValidateNativeDecisionAsync(object receipt,
            OriginalChatQuestionObservation observed, CancellationToken token)
        {
            if (!ReferenceEquals(receipt, _native) || !ReferenceEquals(observed, _capability?.Observation))
                throw new InvalidOperationException("The question response belongs to another native observation.");
            return token.IsCancellationRequested ? OriginalUserChoiceAdmission.RefusedBeforeCommit :
                await ValidateOriginalNativeAsync(requirePresented: true).ConfigureAwait(false);
        }

        internal async Task<bool> PresentAsync()
        {
            if (_definition is not { } definition || _offerReceipt?.SoleQuestionCallId is not { } id ||
                await ValidateOriginalChoiceAsync(_pending, _input, _business).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current)
                return false;
            var outcome = await _original.WriteResult(() => _remediations.RequestUserChoiceAsync(_input, _pending,
                _operationId, Guid.NewGuid(), _assistantMessageId, _original, id, definition,
                ValidateOriginalChoiceAsync, _business, _business)).ConfigureAwait(false);
            if (outcome.Disposition == OriginalUserChoiceCommandDisposition.RefusedBeforeCommit) return false;
            _choice = outcome.Original ?? throw new InvalidOperationException("The original question was not acknowledged.");
            var capability = _capability = new OriginalChatQuestionPresentationCapability(_choice, _native.PresentationGeneration, _native,
                ValidateNativeDecisionAsync);
            var actual = await _original.Read(() => _nativeSource.PresentOriginalQuestionNativeAsync(
                _nativeInput, _original, _native, capability, _business), _business).ConfigureAwait(false);
            return actual == OriginalChatQuestionNativeDisposition.Current;
        }

        internal OriginalChatQuestionStreamObservation Observe(OriginalChatQuestionStreamDisposition disposition) =>
            new(_input, _operationId, _assistantMessageId, _native.PresentationGeneration, disposition, _capability?.Observation);

        internal async Task<(OllamaToolTurn? Result, OriginalChatQuestionStreamDisposition Outcome)> WaitForAnswerAsync(
            OllamaToolTurn assistantTurn)
        {
            var choice = _choice ?? throw new InvalidOperationException("The live question was not issued.");
            var capability = _capability ?? throw new InvalidOperationException("The original question card was not issued.");
            var wait = _wait = _original.Read(() => choice.Settlement.WaitAsync(_business), _business);
            var winner = await Task.WhenAny(wait, _native.Withdrawn).ConfigureAwait(false);
            if (ReferenceEquals(winner, _native.Withdrawn) && !wait.IsCompleted)
                return (null, OriginalChatQuestionStreamDisposition.Withdrawn);
            var settled = await wait.ConfigureAwait(false);
            await capability.JoinDecisionForSettlementAsync(settled).ConfigureAwait(false);
            if (settled.Disposition != OriginalUserChoiceDisposition.Received)
                return (null, settled.Disposition switch
                {
                    OriginalUserChoiceDisposition.Cancelled => OriginalChatQuestionStreamDisposition.Cancelled,
                    OriginalUserChoiceDisposition.Expired => OriginalChatQuestionStreamDisposition.Expired,
                    OriginalUserChoiceDisposition.Withdrawn => OriginalChatQuestionStreamDisposition.Withdrawn,
                    _ => OriginalChatQuestionStreamDisposition.Unavailable
                });

            if (await ValidateOriginalChoiceAsync(_pending, _input, _business).ConfigureAwait(false) != OriginalUserChoiceAdmission.Current)
                return (null, OriginalChatQuestionStreamDisposition.AnswerNotSupplied);
            var answer = settled.Answer ?? throw new InvalidOperationException("The original question did not return an actual answer.");
            choice.Definition.Validate(answer);
            var content = answer.OptionId is { } option
                ? JsonSerializer.Serialize(new { kind = "option", answer = choice.Definition.Options.Single(item => item.Id == option).Label })
                : JsonSerializer.Serialize(new { kind = "written", answer = answer.WrittenText! });
            var id = _offerReceipt?.SoleQuestionCallId ?? throw new InvalidOperationException("The original provider call ID is unavailable.");
            var result = new OllamaToolTurn("tool", content, ToolName: OriginalQuestionToolCandidate.ToolName)
                { OriginalResultCallId = id };
            _continuation = new(this, Candidate,
                _offeredRequest ?? throw new InvalidOperationException("No original question request exists."),
                _offeredResponse ?? throw new InvalidOperationException("No original question response exists."), assistantTurn, result);
            return (result, OriginalChatQuestionStreamDisposition.AnswerNotSupplied); // Actual result prepared, not yet sent.
        }

        internal async Task<bool> CanSendOriginalAnswerAsync()
        {
            if (_continuation is null || _firstFollowUpReceived) return true;
            return await ValidateOriginalChoiceAsync(_pending, _input, _business).ConfigureAwait(false) == OriginalUserChoiceAdmission.Current;
        }

        // Called only after the actual resilient provider returned the response
        // for the exact same typed continuation request and validated tool batch.
        internal bool TryObserveOriginalFollowUp(OllamaToolRequest request, OllamaToolResponse response)
        {
            if (_firstFollowUpReceived || _continuation is null || !ReferenceEquals(request.OriginalQuestionContinuation, _continuation))
                return false;
            if (!OriginalOfferCurrent() || _offeredResponse?.EffectiveModel is not { } original ||
                response.EffectiveModel is not { } actual || original.ProviderId != actual.ProviderId ||
                original.Name != actual.Name || original.IsLocal != actual.IsLocal)
                throw new InvalidOperationException("The original question follow-up returned a different provider observation.");
            _firstFollowUpReceived = true;
            return true;
        }

        internal async Task ReleaseNativeAsync()
        {
            if (_nativeReleased) return;
            _nativeReleased = true; // Exactly one actual cleanup acquisition; no replay after a failure.
            await _original.CleanupOriginalQuestionAsync(() => _nativeSource.ReleaseOriginalQuestionNativeAsync(
                _nativeInput, _original, _native)).ConfigureAwait(false);
        }

        internal async Task ReleaseAsync()
        {
            try
            {
                if (!_decisionClosed && _capability is { } capability)
                {
                    _decisionClosed = true;
                    await _original.CleanupOriginalQuestionAsync(capability.CloseDecisionAdmissionAndJoinAsync).ConfigureAwait(false);
                }
            }
            finally
            {
                try
                {
                    if (!_choiceReleased && _choice is { } choice)
                    {
                        _choiceReleased = true;
                        // No explicit user decision is fabricated. This independent
                        // original cleanup cannot deliver or replay an answer.
                        await _original.CleanupOriginalQuestionAsync(() => _remediations.WithdrawUserChoiceAsync(
                            choice, _original, _pending, CancellationToken.None)).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try { await ReleaseNativeAsync().ConfigureAwait(false); }
                    finally
                    {
                        // If native withdrawal won the wait, the actual coordinator
                        // withdrawal above settles the SAME waiter. No abandoned task.
                        if (_wait is { } wait)
                            try { await wait.ConfigureAwait(false); }
                            catch (OperationCanceledException cause) when (wait.IsCanceled && _business.IsCancellationRequested &&
                                cause.CancellationToken == _business) { } // exact original read cancellation, still retained in original ledger
                    }
                }
            }
        }
    }
}
