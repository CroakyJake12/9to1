using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed partial class ResilientProviderRoutingModelClient
{
    // This is an optional transport observation, not a second route selector or
    // source of authority. Only the existing actual candidate cohort is used.
    private static bool CanCorrelateQuestion(IModelProvider provider) =>
        InspectedOriginalToolResponseMethod(provider) is not null ||
        provider is OllamaModelProvider or IDulcheQuestionTransport { IsLocal: true, Id: "dulche-local" };

    private static bool IsQuestionToolName(string? name) =>
        string.Equals(name, OriginalQuestionToolCandidate.ToolName, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsQuestionHistory(OllamaToolTurn turn) =>
        IsQuestionToolName(turn.ToolName) ||
        turn.ToolCalls?.Any(call => IsQuestionToolName(call?.Name)) == true;

    private void ValidateOriginalQuestionTransportRequest(OllamaToolRequest request)
    {
        var reserved = request.Tools.Where(tool => IsQuestionToolName(tool?.Name)).ToArray();
        var hasQuestionHistory = request.Messages.Any(turn => turn is not null && ContainsQuestionHistory(turn));
        var hasExactResult = request.Messages.Any(turn => turn?.OriginalResultCallId is not null);
        if (request.OriginalQuestionContinuation is not null)
            RequireOriginalQuestionContinuation(request);
        else if (hasQuestionHistory || hasExactResult)
            throw new InvalidOperationException("An original question result requires its live source and transport receipt.");

        if (request.OriginalQuestionCandidate is not { } candidate)
        {
            if (reserved.Length != 0)
                throw new InvalidOperationException("The reserved question schema requires its original live source.");
            return;
        }

        if (request.ExecutionContext is not null || reserved.Length != 1
            || !ReferenceEquals(reserved[0], candidate.Definition) || request.Tools.Count <= 1)
            throw new InvalidOperationException("The optional question must belong to an existing ordinary original tool request.");
    }

    // ModelProviderRegistry holds one fixed readonly cohort of actual providers.
    // Restrict this new optional feature to that genuine registry: arbitrary
    // implementations can replace Find/GetRequired or return competing objects.
    private IModelProvider? ObserveOriginalQuestionProvider(SelectedProvider selected)
    {
        if (providers is not ModelProviderRegistry || selected.CatalogueFailure is not null
            || selected.Descriptor is not { } model || providers.Find(model.ProviderId) is not { } actual
            || actual.Id != model.ProviderId || actual.IsLocal != model.IsLocal
            || !ReferenceEquals(actual, providers.GetRequired(model.ProviderId))) return null;
        return actual;
    }

    private bool CanOfferOriginalQuestion(OllamaToolRequest request,
        IReadOnlyList<SelectedProvider> candidates, RoutingState state) =>
        request.OriginalQuestionCandidate is not null
        && state.Context is null && state.Admission is null
        && candidates.Count > 0
        && (string.IsNullOrWhiteSpace(request.ReasoningId) || candidates.All(candidate =>
            ObserveOriginalQuestionProvider(candidate) is IDulcheQuestionTransport))
        && candidates.All(candidate => candidate.Descriptor?.Supports(ToolCapability.Tools) == true
            && !UseOriginalSelectedModel(state, candidate)
            && ObserveOriginalQuestionProvider(candidate) is { } provider
            && CanCorrelateQuestion(provider));

    private sealed class OriginalQuestionRoute(
        OllamaToolRequest routedRequest, IModelProvider? provider, OllamaToolDefinition? offeredDefinition)
    {
        public OllamaToolRequest RoutedRequest { get; } = routedRequest;
        public IModelProvider? Provider { get; } = provider;
        public OllamaToolDefinition? OfferedDefinition { get; } = offeredDefinition;
    }

    private OriginalQuestionRoute? PrepareOriginalQuestionRoute(OllamaToolRequest original,
        OllamaToolRequest routed, SelectedProvider selected, RoutingState state, bool canOffer)
    {
        if (original.OriginalQuestionCandidate is null && original.OriginalQuestionContinuation is null) return null;
        ValidateOriginalQuestionTransportRequest(original);
        if (state.Context is not null || state.Admission is not null)
            throw new InvalidOperationException("The original question is unavailable in this execution context.");

        var actual = ObserveOriginalQuestionProvider(selected);
        var offered = original.OriginalQuestionCandidate is { } candidate && canOffer
            && actual is not null && CanCorrelateQuestion(actual)
            && !UseOriginalSelectedModel(state, selected) ? candidate.Definition : null;

        // Freeze the actual outer sequence for the actual wire request. Other
        // definitions and turns retain their same original references and order.
        // Only the optional question is withheld, never the other tools.
        var final = routed with
        {
            Tools = Array.AsReadOnly(routed.Tools.Where(tool =>
                !IsQuestionToolName(tool.Name) || ReferenceEquals(tool, offered)).ToArray()),
            Messages = Array.AsReadOnly(routed.Messages.ToArray())
        };
        return new OriginalQuestionRoute(final, actual, offered);
    }

    private void GuardOriginalQuestionDispatch(OllamaToolRequest original, OriginalQuestionRoute? route,
        SelectedProvider selected, RoutingState state)
    {
        if (route is null) return;
        if (state.Context is not null || state.Admission is not null)
            throw new InvalidOperationException("The original question execution context changed.");
        if (original.OriginalQuestionContinuation is not null)
        {
            var receipt = RequireOriginalQuestionContinuation(route.RoutedRequest);
            if (!ReferenceEquals(route.Provider, receipt.Provider) || !IsOriginalQuestionProviderCurrent(receipt, selected, state))
                throw new InvalidOperationException("The original question's model is no longer available.");
        }
        if (route.OfferedDefinition is { } definition)
        {
            var current = ObserveOriginalQuestionProvider(selected);
            if (current is null || !ReferenceEquals(current, route.Provider)
                || !CanCorrelateQuestion(current)
                || UseOriginalSelectedModel(state, selected)
                || route.RoutedRequest.Tools.Count(tool => ReferenceEquals(tool, definition)) != 1
                || route.RoutedRequest.Tools.Count(tool => IsQuestionToolName(tool.Name)) != 1)
                throw new InvalidOperationException("The original question transport is no longer available.");
        }
    }

    private void ValidateOriginalQuestionContinuationRoute(OllamaToolRequest request,
        IReadOnlyList<SelectedProvider> candidates, RoutingState state)
    {
        if (request.OriginalQuestionContinuation is null) return;
        var receipt = RequireOriginalQuestionContinuation(request);
        // The existing ordinary continuation already pins one route and
        // disallows fallback. Require that actual candidate to be the same
        // genuine provider/model that emitted this exact question.
        if (candidates.Count != 1 || !IsOriginalQuestionProviderCurrent(receipt, candidates[0], state))
            throw new InvalidOperationException("The original question's model is no longer available.");
    }

    private bool IsOriginalQuestionProviderCurrent(OriginalQuestionOfferReceipt receipt,
        SelectedProvider selected, RoutingState state) =>
        state.Context is null && state.Admission is null && !UseOriginalSelectedModel(state, selected)
        && selected.Descriptor is { } model && model.Supports(ToolCapability.Tools)
        && SameQuestionModel(receipt.Model, model)
        && ReferenceEquals(ObserveOriginalQuestionProvider(selected), receipt.Provider)
        && CanCorrelateQuestion(receipt.Provider);

    private static bool SameQuestionModel(ProviderModelDescriptor original, ProviderModelDescriptor current) =>
        original.ProviderId == current.ProviderId && original.Name == current.Name && original.IsLocal == current.IsLocal;

    private OriginalQuestionOfferReceipt RequireOriginalQuestionContinuation(OllamaToolRequest request)
    {
        if (request.ExecutionContext is not null
            || request.OriginalQuestionContinuation is not { } continuation
            || continuation.OfferedResponse.OriginalQuestionOfferReceipt is not OriginalQuestionOfferReceipt receipt
            || request.ReasoningId != continuation.OfferedRequest.ReasoningId
            || request.ReasoningTargetProviderId != continuation.OfferedRequest.ReasoningTargetProviderId
            || request.ReasoningTargetModelName != continuation.OfferedRequest.ReasoningTargetModelName
            || !receipt.WasOffered || receipt.Call is not { } call
            || !ReferenceEquals(receipt.Candidate, continuation.Candidate)
            || !IsIssuedOriginalQuestionToolOfferReceipt(continuation.OfferedRequest, continuation.OfferedResponse, receipt))
            throw new InvalidOperationException("The original live question transport could not be verified.");

        var assistant = continuation.AssistantTurn;
        var result = continuation.ResultTurn;
        var prefix = receipt.RoutedRequest.Messages;
        if (request.Messages.Count < prefix.Count + 2
            || prefix.Where((turn, index) => !ReferenceEquals(turn, request.Messages[index])).Any()
            || !ReferenceEquals(request.Messages[prefix.Count], assistant)
            || !ReferenceEquals(request.Messages[prefix.Count + 1], result)
            || request.Messages.Count(turn => ReferenceEquals(turn, assistant)) != 1
            || request.Messages.Count(turn => ReferenceEquals(turn, result)) != 1
            // Each earlier pair was itself checked when this immutable prefix was issued.
            // Only the current answer and no unbound question may follow that prefix.
            || request.Messages.Skip(prefix.Count).Count(turn => turn?.OriginalResultCallId is not null) != 1
            || request.Messages.Skip(prefix.Count).Count(turn => turn is not null && ContainsQuestionHistory(turn)) != 2
            || request.Tools.Any(tool => IsQuestionToolName(tool?.Name) &&
                !ReferenceEquals(tool, request.OriginalQuestionCandidate?.Definition))
            || assistant.Role != "assistant" || assistant.Content != receipt.Response!.Content
            || assistant.ToolName is not null || assistant.Images is { Count: > 0 }
            || assistant.ToolCalls is not { Count: 1 } calls || !call.Matches(calls[0])
            || result.Role != "tool" || result.ToolName != OriginalQuestionToolCandidate.ToolName
            || result.OriginalResultCallId != call.Id
            || result.ToolCalls is { Count: > 0 } || result.Images is { Count: > 0 })
            throw new InvalidOperationException("The answer no longer belongs to the original provider call and tool transcript.");
        return receipt;
    }

    private OllamaToolResponse AttachOriginalQuestionOfferReceipt(OllamaToolRequest original,
        OriginalQuestionRoute? route, SelectedProvider selected, RoutingState state, OllamaToolResponse outward)
    {
        // No guessed receipt for a descriptorless/opaque provider, or for an
        // unmarked ordinary request. The optional schema was not sent there.
        if (original.OriginalQuestionCandidate is not { } candidate || route?.Provider is not { } provider
            || selected.Descriptor is not { } model || state.Context is not null || state.Admission is not null
            || UseOriginalSelectedModel(state, selected)
            || !ReferenceEquals(provider, ObserveOriginalQuestionProvider(selected))) return outward;

        var receipt = new OriginalQuestionOfferReceipt(this, original, candidate, route.RoutedRequest,
            provider, model, route.OfferedDefinition,
            route.OfferedDefinition is null ? null : OriginalQuestionCall.TryCapture(outward.ToolCalls));
        var issued = outward with { OriginalQuestionOfferReceipt = receipt };
        receipt.BindResponse(issued);
        return issued;
    }

    public bool IsIssuedOriginalQuestionToolOfferReceipt(OllamaToolRequest sameRequest,
        OllamaToolResponse sameResponse, IOriginalQuestionToolOfferReceipt receipt) =>
        receipt is OriginalQuestionOfferReceipt original && ReferenceEquals(original.Issuer, this)
        && ReferenceEquals(original.Request, sameRequest) && ReferenceEquals(original.Response, sameResponse)
        && ReferenceEquals(sameResponse.OriginalQuestionOfferReceipt, original)
        && ReferenceEquals(sameRequest.OriginalQuestionCandidate, original.Candidate)
        && sameRequest.ExecutionContext is null && sameResponse.ExecutionContext is null
        && original.RoutedRequest.Model == original.Model.Name
        && ReferenceEquals(sameResponse.EffectiveModel, original.Model)
        && providers is ModelProviderRegistry
        && ReferenceEquals(providers.Find(original.Model.ProviderId), original.Provider)
        && original.Provider.Id == original.Model.ProviderId && original.Provider.IsLocal == original.Model.IsLocal
        && (original.WasOffered
            ? CanCorrelateQuestion(original.Provider)
                && ReferenceEquals(original.OfferedDefinition, original.Candidate.Definition)
                && original.RoutedRequest.Tools.Count(tool => ReferenceEquals(tool, original.OfferedDefinition)) == 1
            : !original.RoutedRequest.Tools.Any(tool => IsQuestionToolName(tool.Name)))
        && (original.Call is null || sameResponse.ToolCalls is { Count: 1 } calls && original.Call.Matches(calls[0]));

    private sealed class OriginalQuestionOfferReceipt(
        ResilientProviderRoutingModelClient issuer, OllamaToolRequest request,
        OriginalQuestionToolCandidate candidate, OllamaToolRequest routedRequest,
        IModelProvider provider, ProviderModelDescriptor model, OllamaToolDefinition? offeredDefinition,
        OriginalQuestionCall? call) : IOriginalQuestionToolOfferReceipt
    {
        public ResilientProviderRoutingModelClient Issuer { get; } = issuer;
        public OllamaToolRequest Request { get; } = request;
        public OriginalQuestionToolCandidate Candidate { get; } = candidate;
        public OllamaToolRequest RoutedRequest { get; } = routedRequest;
        public IModelProvider Provider { get; } = provider;
        public ProviderModelDescriptor Model { get; } = model;
        public OllamaToolDefinition? OfferedDefinition { get; } = offeredDefinition;
        public OriginalQuestionCall? Call { get; } = call;
        public OllamaToolResponse? Response { get; private set; }
        public bool WasOffered => OfferedDefinition is not null;
        public string? SoleQuestionCallId => Call?.Id;
        internal void BindResponse(OllamaToolResponse response)
        {
            if (Response is not null) throw new InvalidOperationException("This original offer observation is already bound.");
            Response = response;
        }
    }

    // Capture the exact returned call, not a synthesized correlation ID. This
    // private in-memory witness is never a persisted question/answer history.
    private sealed class OriginalQuestionCall(string id, IReadOnlyDictionary<string, string> arguments)
    {
        public string Id { get; } = id;
        public bool Matches(OllamaToolCall? call) =>
            call is not null && call.Name == OriginalQuestionToolCandidate.ToolName && call.Id == Id
            && call.Arguments is { } current && current.Count == arguments.Count
            && current.All(pair => pair.Value.ValueKind != JsonValueKind.Undefined
                && arguments.TryGetValue(pair.Key, out var expected) && pair.Value.GetRawText() == expected);

        public static OriginalQuestionCall? TryCapture(IReadOnlyList<OllamaToolCall> calls)
        {
            if (calls.Count != 1 || calls[0] is not { } call
                || call.Name != OriginalQuestionToolCandidate.ToolName
                || call.Id is not { } id || string.IsNullOrWhiteSpace(id) || id.Length > 512
                || id.Trim() != id || id.Any(char.IsControl)
                || call.Arguments is null || call.Arguments.Count > 8
                || call.Arguments.Any(pair => pair.Key.Length > 128 || pair.Value.ValueKind == JsonValueKind.Undefined))
                return null;
            var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
            var remaining = 16_384;
            foreach (var pair in call.Arguments)
            {
                var raw = pair.Value.GetRawText();
                if (raw.Length > remaining) return null;
                remaining -= raw.Length;
                arguments.Add(pair.Key, raw);
            }
            return new OriginalQuestionCall(id, arguments);
        }
    }
}
