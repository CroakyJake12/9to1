using System.Text.Json;
using Haven.Application;
using Haven.Core.Forms;

namespace HavenOS.Forms;

/// <summary>The response reader and CSV use the pinned respondent-safe presentation.
/// This projection never sees the answer key and never fetches a reference target.</summary>
internal static class FormResponseReview
{
    internal sealed record Entry(string Question, string Answer, FormMarkingResult? Mark);

    public static IEnumerable<Entry> Entries(FormResponsePresentation definition, FormResponse response)
    {
        if (response.State != FormResponseState.Submitted || definition.FormID != response.FormID ||
            definition.ProjectRevision != response.ProjectRevision) throw new InvalidDataException();
        var fields = definition.Fields.ToDictionary(field => field.FieldID);
        var answers = response.Answers.ToDictionary(item => item.FieldID);
        foreach (var child in definition.Pages.SelectMany(page => page.Children))
        {
            if (child.Kind != FormChildKind.Field) continue;
            var field = fields[child.ID];
            answers.TryGetValue(child.ID, out var answer);
            response.ReleasedResults.TryGetValue(child.ID, out var mark);
            if (answer is null && mark is null && definition.Mode == FormModeKind.Quiz) continue;
            var text = answer is null || answer.Value.ValueKind == JsonValueKind.Null
                ? "Unanswered" : Answer(field, answer.Value);
            yield return new(field.Label, text, mark);
        }
    }

    public static string ReleasedFeedback(IReadOnlyList<FormField> fields, FormResponse response)
    {
        if (response.State != FormResponseState.InProgress || response.ReleasedResults.Count == 0) return "";
        var labels = fields.ToDictionary(field => field.FieldID, field => field.Label);
        return string.Join(Environment.NewLine, response.ReleasedResults.Where(pair => pair.Key != response.CurrentFieldID)
            .Select(pair => labels[pair.Key] + " · " + (pair.Value.Outcome == FormMarkingOutcome.NeedsReview
                ? "Awaiting review" : $"{pair.Value.AwardedPoints} / {pair.Value.MaximumPoints}")));
    }

    public static string Answer(FormField field, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return "Unanswered";
        if (field.Table is { } table)
        {
            var input = value.Deserialize<FormTableInputResponse>() ?? throw new InvalidDataException();
            return string.Join(Environment.NewLine, input.Rows.Select((row, index) =>
                $"Row {index + 1} · " + string.Join(" · ", table.Columns.Select(column =>
                {
                    if (!row.Cells.TryGetValue(column.ColumnID, out var cell)) return column.Label + " —";
                    var text = column.Type == FormTableCellType.Reference ? "Linked record" : cell.ToString();
                    return $"{column.Label} {text}";
                }))));
        }
        if (field.Options is not { } choices) return value.ToString();
        string Label(JsonElement item) => item.ValueKind == JsonValueKind.String && item.TryGetGuid(out var id)
            ? choices.FirstOrDefault(choice => choice.OptionID == id)?.Label ?? "Unknown option" : "Unknown option";
        return value.ValueKind == JsonValueKind.Array
            ? string.Join(field.Kind == FormFieldKind.Ranking ? " → " : ", ", value.EnumerateArray().Select(Label))
            : Label(value);
    }
}
