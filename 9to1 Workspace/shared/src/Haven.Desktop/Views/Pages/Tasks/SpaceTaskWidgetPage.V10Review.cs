using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Tasks;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Tasks;

/// <summary>Product consumption of the canonical V10 Action Log and Assumptions
/// Bank foundations for the selected task record. The canonical views are the
/// projected source for these read-only panels; the task history/assumption
/// adapters never execute an operation or grant source access.</summary>
public sealed partial class SpaceTaskWidgetPage
{
    private ActionLogView? _v10ActionLogView;
    private AssumptionBankView? _v10AssumptionBankView;

    private async Task<ActionLogView?> SyncV10ActionLogAsync(DesktopOriginalWorkLifetime.Original original,
        TaskContextEventPage page, bool results, CancellationToken token)
    {
        if (results || _v10Review is null) return null;
        try
        {
            var taskId = page.Task.Snapshot.TaskId.ToString("D");
            var conversationId = page.Task.ContextId.ToString("D");
            var events = page.Rows.Select(row => row.Event).ToArray();
            return await original.AwaitAsync(_v10Review.SyncActionLogAsync(taskId, conversationId, events, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("V10 Action Log projection failed: {0}", failure);
            return null;
        }
    }

    private async Task<AssumptionBankView?> SyncV10AssumptionBankAsync(DesktopOriginalWorkLifetime.Original original,
        Guid taskId, AssumptionBankDto bank, CancellationToken token)
    {
        if (_v10Review is null) return null;
        try
        {
            var snapshot = _observation?.Snapshot;
            var conversationId = snapshot?.ContextId.ToString("D") ?? _conversationId.ToString("D");
            var inputs = bank.Assumptions.Select(item => new V10TaskAssumptionInput(
                item.Id, item.Proposition, item.Scope, item.SourceRevision, item.Support, item.Review,
                item.Priority, item.RecordedBy, item.ProjectLabel, item.Consequence, item.Reversibility,
                item.EvidenceNote, item.SourceAvailable, item.SourceUnavailableReason, item.DependentSteps)).ToArray();
            return await original.AwaitAsync(_v10Review.SyncAssumptionBankAsync(
                taskId.ToString("D"), conversationId, _observation?.Title ?? "Task", null, inputs, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("V10 Assumptions Bank projection failed: {0}", failure);
            return null;
        }
    }

    private bool TryGetV10ReviewValue(string path, out object? value)
    {
        value = path switch
        {
            "V10ActionLogAvailable" => _v10ActionLogView is not null,
            "V10ActionLogSummary" => _v10ActionLogView is { } log
                ? $"{log.Heading} · {log.Pagination.TotalEventCount} recorded event(s) · {log.EventList.Count} shown · {log.DetailPane.Title}"
                : string.Empty,
            "V10ActionLogRows" => V10ActionLogRows(),
            "V10AssumptionBankAvailable" => _v10AssumptionBankView is not null,
            "V10AssumptionBankSummary" => _v10AssumptionBankView is { } bank
                ? $"{bank.Main.Heading} · {bank.Main.MatchingRecordCountLabel} · {bank.Sidebar.SelectedTaskTitle}"
                : string.Empty,
            "V10AssumptionBankRows" => V10AssumptionBankRows(),
            _ => null
        };
        return value is not null;
    }

    private IReadOnlyList<IReadOnlyDictionary<string, object?>> V10ActionLogRows()
    {
        if (_v10ActionLogView is not { } log) return [];
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        void Add(ActionLogEventRow row)
        {
            var detail = string.IsNullOrWhiteSpace(row.DetailText) ? row.Action : row.DetailText;
            rows.Add(new Dictionary<string, object?>
            {
                ["Id"] = row.EventId,
                ["Title"] = row.Action,
                ["Metadata"] = row.ActorTimeAttemptLine,
                ["State"] = row.StateBadge,
                ["Detail"] = detail,
                ["HasDetail"] = !string.IsNullOrWhiteSpace(detail)
            });
        }
        foreach (var entry in log.EventList)
        {
            if (entry.Event is { Visible: true } item) Add(item);
            else if (entry.Group is { } group)
            {
                foreach (var child in group.Children.Where(child => child.Visible)) Add(child);
            }
        }
        return rows;
    }

    private IReadOnlyList<IReadOnlyDictionary<string, object?>> V10AssumptionBankRows()
    {
        if (_v10AssumptionBankView is not { } bank) return [];
        return bank.Main.Cards.Select(card => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Id"] = card.AssumptionId,
            ["Heading"] = card.Heading,
            ["Meta"] = $"{card.Scope} · {card.Support} · {card.Review} · {card.Priority}",
            ["Snippet"] = card.Snippet,
            ["HasSnippet"] = !string.IsNullOrWhiteSpace(card.Snippet)
        }).ToArray();
    }
}
