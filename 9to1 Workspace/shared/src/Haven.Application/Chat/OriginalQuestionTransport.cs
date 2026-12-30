using System.Collections.ObjectModel;
using System.Text.Json;

namespace Haven.Application;

/// <summary>The optional schema from an exact live Application source. The
/// producer inserts this exact frozen Definition into its existing tool pass;
/// the actual router, not this candidate, observes whether it was offered.
/// This contract neither starts a question nor conveys a tool/permission grant.</summary>
public sealed class OriginalQuestionToolCandidate
{
    public const string ToolName = "haven_ask_user_question";

    internal OriginalQuestionToolCandidate(object originalSource, OllamaToolDefinition definition)
    {
        OriginalSource = originalSource ?? throw new ArgumentNullException(nameof(originalSource));
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Name != ToolName)
            throw new ArgumentException("This is not the original question schema.", nameof(definition));

        Definition = definition with
        {
            Properties = new ReadOnlyDictionary<string, object>(definition.Properties.ToDictionary(
                pair => pair.Key, pair => (object)JsonSerializer.SerializeToElement(pair.Value), StringComparer.Ordinal)),
            Required = Array.AsReadOnly(definition.Required.ToArray()),
            InputSchema = definition.InputSchema is { } schema ? schema.Clone() : null
        };
    }

    internal object OriginalSource { get; }
    public OllamaToolDefinition Definition { get; }
}

/// <summary>A readonly observation of the exact actual routed schema of one
/// completed provider request, NOT a question or action receipt. If the schema
/// was withheld or no sole valid question call actually returned, the original
/// call ID is null. Only the issuing transport can authenticate this object.</summary>
public interface IOriginalQuestionToolOfferReceipt
{
    bool WasOffered { get; }
    string? SoleQuestionCallId { get; }
}

/// <summary>The registered managed desktop adapter preserves exact function IDs,
/// including requests with a named reasoning mode. This is not an action grant.</summary>
public interface IDulcheQuestionTransport : IOriginalPrivateContextModelProvider { }

public interface IOriginalQuestionToolTransportSource
{
    bool IsIssuedOriginalQuestionToolOfferReceipt(OllamaToolRequest sameRequest,
        OllamaToolResponse sameResponse, IOriginalQuestionToolOfferReceipt receipt);
}

/// <summary>Private original source's correlation with the SAME actual live
/// request, response, assistant call and typed result. Subsequent provider
/// requests retain this binding and original adjacent turns; it does not
/// authorize a question, any answer, or a detached replay. Application owns
/// admission, actual answer settlement and the lifetime of its original turn.</summary>
public sealed class OriginalQuestionToolContinuation
{
    internal OriginalQuestionToolContinuation(object originalSource, OriginalQuestionToolCandidate candidate,
        OllamaToolRequest sameOfferedRequest, OllamaToolResponse sameOfferedResponse,
        OllamaToolTurn sameAssistantTurn, OllamaToolTurn sameResultTurn)
    {
        if (!ReferenceEquals(candidate.OriginalSource, originalSource)
            || !ReferenceEquals(sameOfferedRequest.OriginalQuestionCandidate, candidate))
            throw new InvalidOperationException("The question continuation has a different original source.");
        Candidate = candidate;
        OfferedRequest = sameOfferedRequest;
        OfferedResponse = sameOfferedResponse;
        AssistantTurn = sameAssistantTurn;
        ResultTurn = sameResultTurn;
    }

    public OriginalQuestionToolCandidate Candidate { get; }
    public OllamaToolRequest OfferedRequest { get; }
    public OllamaToolResponse OfferedResponse { get; }
    public OllamaToolTurn AssistantTurn { get; }
    public OllamaToolTurn ResultTurn { get; }
}
