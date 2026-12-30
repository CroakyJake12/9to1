/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/ProviderToolTurnCorrelation.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns ProviderToolTurnCorrelation, CorrelatedCall, CorrelatedTurn. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Correlates Haven's ordered assistant tool calls and tool results. Cloud
/// providers require the exact model-issued call identifier to be repeated by
/// the corresponding result; local Ollama and legacy turns can fall back to a
/// deterministic request-local identifier when no provider ID exists.
/// </summary>
internal static class ProviderToolTurnCorrelation
{
    /// <summary>
    /// Stores maximum call id length locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumCallIdLength = 512;

    /// <summary>
    /// Represents correlated call and keeps its related state and behavior together.
    /// </summary>
    internal sealed record CorrelatedCall(OllamaToolCall Call, string Id)
    {
        // Exact live correlation requires the actual immediately preceding sole
        // assistant call. Legacy name correlation does not use this observation.
        internal int OriginalTurnIndex { get; init; } = -1;
        internal bool SoleAssistantCall { get; init; }
    }

    /// <summary>
    /// Represents correlated turn and keeps its related state and behavior together.
    /// </summary>
    internal sealed record CorrelatedTurn(
        OllamaToolTurn Turn,
        IReadOnlyList<CorrelatedCall> Calls,
        string? ResultCallId);

    /// <summary>
    /// Performs the correlate step owned by this component.
    /// </summary>
    public static IReadOnlyList<CorrelatedTurn> Correlate(
        IReadOnlyList<OllamaToolTurn> turns,
        string idPrefix)
    {
        ArgumentNullException.ThrowIfNull(turns);
        if (string.IsNullOrWhiteSpace(idPrefix))
            throw new ArgumentException("A provider tool-call ID prefix is required.", nameof(idPrefix));

        var result = new List<CorrelatedTurn>(turns.Count);
        var pending = new List<CorrelatedCall>();
        var knownIds = new HashSet<string>(StringComparer.Ordinal);

        for (var turnIndex = 0; turnIndex < turns.Count; turnIndex++)
        {
            var turn = turns[turnIndex]
                       ?? throw new InvalidDataException($"Tool turn {turnIndex} is null.");

            // The optional exact live correlation must never enter the legacy
            // name-matching path, including when the original provider omitted an
            // ID and a deterministic request-local fallback was generated.
            if (turn.ToolCallId is { } explicitId)
            {
                if (turn.OriginalResultCallId is not null || turn.Role != "tool" || string.IsNullOrWhiteSpace(turn.ToolName) ||
                    turn.ToolCalls is { Count: > 0 } || turn.Images is { Count: > 0 })
                    throw new InvalidDataException("The result is not an identified tool response.");
                var match = pending.FindIndex(p => p.Call.Id == explicitId && p.Id == explicitId && p.Call.Name == turn.ToolName);
                if (match < 0) throw new InvalidDataException("Tool result does not match an outstanding provider call.");
                pending.RemoveAt(match);
                result.Add(new CorrelatedTurn(turn, [], explicitId));
                continue;
            }
            if (turn.OriginalResultCallId is { } exact)
            {
                if (turn.Role != "tool" || turn.ToolCalls is { Count: > 0 } || turn.Images is { Count: > 0 } ||
                    string.IsNullOrWhiteSpace(turn.ToolName) || string.IsNullOrWhiteSpace(exact) ||
                    exact.Length > MaximumCallIdLength || exact.Trim() != exact || exact.Any(char.IsControl) ||
                    pending.Count != 1)
                    throw new InvalidDataException("An exact original tool result requires its sole outstanding assistant call.");
                var original = pending[0];
                if (!original.SoleAssistantCall || original.OriginalTurnIndex != turnIndex - 1 ||
                    !string.Equals(original.Call.Id, exact, StringComparison.Ordinal) ||
                    !string.Equals(original.Id, exact, StringComparison.Ordinal) ||
                    !string.Equals(original.Call.Name, turn.ToolName, StringComparison.Ordinal))
                    throw new InvalidDataException("The exact tool result does not match its original provider-issued call and name.");
                pending.RemoveAt(0);
                result.Add(new CorrelatedTurn(turn, [], exact));
                continue;
            }

            if (turn.ToolCalls is { Count: > 0 })
            {
                if (pending.Count != 0 || turn.Role != "assistant" || turn.ToolName is not null)
                    throw new InvalidDataException("A new assistant action cannot interrupt an outstanding tool batch.");
                var calls = new List<CorrelatedCall>(turn.ToolCalls.Count);
                for (var callIndex = 0; callIndex < turn.ToolCalls.Count; callIndex++)
                {
                    var call = turn.ToolCalls[callIndex]
                               ?? throw new InvalidDataException(
                                   $"Tool call {callIndex} in turn {turnIndex} is null.");
                    if (string.IsNullOrWhiteSpace(call.Name))
                        throw new InvalidDataException(
                            $"Tool call {callIndex} in turn {turnIndex} has no name.");

                    var id = string.IsNullOrWhiteSpace(call.Id)
                        ? $"{idPrefix}_{turnIndex:D4}_{callIndex:D4}"
                        : call.Id.Trim();
                    if (call.Id is { } supplied && (supplied != id || supplied.Any(char.IsControl)))
                        throw new InvalidDataException("Malformed provider tool-call identifier.");
                    if (id.Length > MaximumCallIdLength)
                        throw new InvalidDataException(
                            $"Tool call {callIndex} in turn {turnIndex} has an identifier longer than {MaximumCallIdLength} characters.");
                    if (!knownIds.Add(id))
                        throw new InvalidDataException(
                            $"Tool call identifier '{id}' appears more than once in the request history.");

                    var correlated = new CorrelatedCall(call, id)
                    {
                        OriginalTurnIndex = turnIndex,
                        SoleAssistantCall = turn.Role == "assistant" && turn.ToolCalls.Count == 1
                    };
                    calls.Add(correlated);
                    pending.Add(correlated);
                }

                result.Add(new CorrelatedTurn(turn, calls, null));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(turn.ToolName))
            {
                if (turn.Role != "tool" || turn.Images is { Count: > 0 })
                    throw new InvalidDataException("Only a tool message can provide an action result.");
                var pendingIndex = pending.FindIndex(value =>
                    value.Call.Name.Equals(turn.ToolName, StringComparison.Ordinal));
                if (pendingIndex < 0)
                {
                    throw new InvalidDataException(
                        $"Tool result '{turn.ToolName}' has no preceding unmatched tool call.");
                }

                var callId = pending[pendingIndex].Id;
                pending.RemoveAt(pendingIndex);
                result.Add(new CorrelatedTurn(turn, [], callId));
                continue;
            }

            if (pending.Count != 0 || turn.Role == "tool" || turn.ProviderTurnKey is not null)
                throw new InvalidDataException("An outstanding tool batch must be completed before another message.");
            result.Add(new CorrelatedTurn(turn, [], null));
        }

        if (pending.Count != 0)
            throw new InvalidDataException("A tool call has no corresponding result.");
        return result;
    }
}
