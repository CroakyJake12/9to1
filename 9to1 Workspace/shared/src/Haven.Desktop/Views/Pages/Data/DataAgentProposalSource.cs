using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Data;

/// <summary>
/// Canonical Dulche/model-provider adapter for Data Agent proposals. Mirrors
/// the existing Mail contextual-assistant pattern: resolve a compatible model
/// through <see cref="IProviderModelClient"/>, complete one short turn, and
/// parse the single proposed cell value. The result is only a proposal — the
/// Data review card still owns exact-target approval (s5.B.d.iv).
/// </summary>
public sealed class DataAgentProposalSource(IProviderModelClient models) : IDataAgentProposalSource
{
    private readonly IProviderModelClient _models = models ?? throw new ArgumentNullException(nameof(models));

    // Bounded so a hung provider enumeration/completion reports honestly
    // instead of leaving the review card pending indefinitely.
    private static readonly TimeSpan ProposalTimeout = TimeSpan.FromSeconds(90);

    public async Task<DataAgentProposalResult> ProposeAsync(DataAgentProposalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProposalTimeout);
        var token = timeout.Token;
        try
        {
            return await ProposeCoreAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new DataAgentProposalResult(false, null,
                $"Agent proposal timed out after {ProposalTimeout.TotalSeconds:0} seconds without a usable model response. Enter the proposed value directly.");
        }
    }

    private async Task<DataAgentProposalResult> ProposeCoreAsync(DataAgentProposalRequest request, CancellationToken cancellationToken)
    {
        IReadOnlyList<ModelDescriptor> available;
        try { available = await _models.GetModelsAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new DataAgentProposalResult(false, null, "Agent proposal is unavailable right now: " + ex.Message);
        }
        if (available.Count == 0)
            return new DataAgentProposalResult(false, null, "No compatible model is available. Configure a model in Settings, then try again.");
        var prompt =
            $"Instruction: {request.Instruction}\n" +
            $"Workbook: {request.WorkbookTitle}\n" +
            $"Target cell: {request.SheetName}!{request.Address}\n" +
            $"Current value: {(string.IsNullOrWhiteSpace(request.CurrentFormula) ? request.CurrentValue : request.CurrentFormula)}\n" +
            "Reply with ONLY a JSON object like {\"value\":\"...\"} containing the single proposed cell value or formula (starting with = for a formula). No explanation.";
        var system = "You are 9to1 Data's contextual Agent. Propose exactly one revised cell value for the identified target and nothing else.";
        string? lastError = null;
        var tried = new List<string>();
        foreach (var model in available.Take(3))
        {
            tried.Add(model.Name);
            string text;
            try
            {
                text = await _models.CompleteAsync(new OllamaChatRequest(
                    model.Name, [new OllamaMessage("user", prompt)], EffortLevel.Low, system), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { lastError = ex.Message; continue; }
            var proposed = ParseProposedValue(text);
            if (proposed is not null)
                return new DataAgentProposalResult(true, proposed, $"Agent proposal from {model.Name}. Review the exact change below before approving.");
            lastError = "did not return a usable proposed value";
        }
        return new DataAgentProposalResult(false, null,
            $"No model produced a usable proposal (tried: {string.Join(", ", tried)}; last error: {lastError}). Enter the proposed value directly.");
    }

    private static string? ParseProposedValue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var document = JsonDocument.Parse(trimmed[start..(end + 1)]);
            return document.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException) { return null; }
    }
}
