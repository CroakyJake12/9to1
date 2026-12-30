using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Opaque transport fields belong exclusively to the issuing adapter.
/// Weak keys follow the live call group and are never serialised, logged,
/// included in tool arguments or used to resume a different model.</summary>
internal sealed class ProviderToolTurnState<T> where T : class
{
    private sealed class Entry(ProviderConfiguration connection, string model, IReadOnlyList<OllamaToolCall> calls, T state)
    {
        internal readonly string Provider = connection.Id;
        internal readonly string Endpoint = connection.Endpoint;
        internal readonly DateTimeOffset Revision = connection.UpdatedAt;
        internal readonly string Model = model;
        internal readonly byte[] CallIdentity = Identity(calls);
        internal readonly T Value = state;
    }

    private readonly ConditionalWeakTable<object, Entry> _entries = new();
    private static byte[] Identity(IReadOnlyList<OllamaToolCall> calls) =>
        System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(calls));

    internal object Keep(ProviderConfiguration connection, string model, IReadOnlyList<OllamaToolCall> calls, T state)
    {
        var key = new object();
        _entries.Add(key, new(connection, model, calls, state));
        return key;
    }

    internal T? Read(ProviderConfiguration connection, string model, OllamaToolTurn turn)
    {
        if (turn.ProviderTurnKey is not { } key) return null;
        if (turn.Role != "assistant" || turn.ToolCalls is not { Count: > 0 } calls ||
            !_entries.TryGetValue(key, out var saved) || connection.Id != saved.Provider ||
            connection.Endpoint != saved.Endpoint || connection.UpdatedAt != saved.Revision ||
            model != saved.Model || !saved.CallIdentity.AsSpan().SequenceEqual(Identity(calls)))
            throw new InvalidOperationException("The original provider or tool batch changed. Start a new turn.");
        return saved.Value;
    }
}
