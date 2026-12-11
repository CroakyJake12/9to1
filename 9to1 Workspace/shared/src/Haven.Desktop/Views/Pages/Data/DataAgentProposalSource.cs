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

    public async Task<DataAgentProposalResult> ProposeAsync(DataAgentProposalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var available = await _models.GetModelsAsync(cancellationToken).ConfigureAwait(false);
            var model = available.FirstOrDefault();
            if (model is null)
                return new DataAgentProposalResult(false, null, "No compatible model is available. Configure a model in Settings, then try again.");
            var prompt =
                $"Instruction: {request.Instruction}\n" +
                $"Workbook: {request.WorkbookTitle}\n" +
                $"Target cell: {request.SheetName}!{request.Address}\n" +
                $"Current value: {(string.IsNullOrWhiteSpace(request.CurrentFormula) ? request.CurrentValue : request.CurrentFormula)}\n" +
                "Reply with ONLY a JSON object like {\"value\":\"...\"} containing the single proposed cell value or formula (starting with = for a formula). No explanation.";
            var text = await _models.CompleteAsync(new OllamaChatRequest(
                model.Name, [new OllamaMessage("user", prompt)], EffortLevel.Low,
                "You are 9to1 Data's contextual Agent. Propose exactly one revised cell value for the identified target and nothing else."), cancellationToken).ConfigureAwait(false);
            var proposed = ParseProposedValue(text);
            return proposed is null
                ? new DataAgentProposalResult(false, null, $"The model ({model.Name}) did not return a usable proposed value. Enter the proposed value directly.")
                : new DataAgentProposalResult(true, proposed, $"Agent proposal from {model.Name}. Review the exact change below before approving.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new DataAgentProposalResult(false, null, "Agent proposal is unavailable right now: " + ex.Message);
        }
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
