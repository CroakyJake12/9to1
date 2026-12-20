using System.ComponentModel;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Tasks;

/// <summary>Persisted Assumptions Bank for one task (Specification
/// s4.C.a.i.9-12). Records are task-scoped revisions in the canonical
/// settings store: correcting a proposition appends a history revision
/// and marks a received correction pending adoption by dependent work;
/// no action grants source access or an external effect.</summary>
internal sealed class AssumptionBankDto
{
    public List<AssumptionDto> Assumptions { get; set; } = [];
}

internal sealed class AssumptionDto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Proposition { get; set; } = "";
    public string Support { get; set; } = "Tentative";
    public string Review { get; set; } = "Unreviewed";
    public string Priority { get; set; } = "Normal";
    public string Scope { get; set; } = "";
    public int SourceRevision { get; set; } = 1;
    public int Revision { get; set; } = 1;
    public string RecordedBy { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
    public string ProjectLabel { get; set; } = "";
    public string Consequence { get; set; } = "";
    public string Reversibility { get; set; } = "";
    public string EvidenceNote { get; set; } = "";
    public bool SourceAvailable { get; set; }
    public string SourceLabel { get; set; } = "";
    public string SourceUnavailableReason { get; set; } = "";
    public List<string> DependentSteps { get; set; } = [];
    public string? CorrectionText { get; set; }
    public string? CorrectionScope { get; set; }
    public string CorrectionState { get; set; } = "";
    public List<AssumptionRevisionDto> History { get; set; } = [];
}

internal sealed class AssumptionRevisionDto
{
    public string Text { get; set; } = "";
    public string Support { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Review { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
}

internal sealed record AssumptionRow(AssumptionDto Assumption, int Number)
{
    public string Id => Assumption.Id.ToString("N");
    public string Proposition => Assumption.Proposition;
    public string IdentityText => $"Assumption #{Number} · Source revision {Assumption.SourceRevision}";
    public string SupportBadge => Assumption.Support;
    public string ReviewBadge => Assumption.Review;
    public string PriorityBadge => Assumption.Priority;
    public string ScopeText => $"{Assumption.Scope} · Revision {Assumption.Revision}";
    public string RecordedByText => $"{Assumption.RecordedBy} · {Assumption.RecordedAt:g}";
    public string ProjectText => Assumption.ProjectLabel;
    public string ConsequenceText => Assumption.Consequence;
    public string ReversibilityText => Assumption.Reversibility;
    public string EvidenceText => Assumption.EvidenceNote;
    public string SourceActionLabel => Assumption.SourceAvailable ? "Source & context" : "Evidence unavailable";
    public bool CanConfirm => Assumption.Support != "Confirmed";
    public bool CanDismiss => Assumption.Review != "Dismissed";
}

public sealed partial class SpaceTaskWidgetPage
{
    private AssumptionBankDto _assumptionBank = new();
    private bool _assumptionsLoaded;
    private string _assumptionSearch = "";
    private int _assumptionScopeFilter, _assumptionSupportFilter, _assumptionReviewFilter;
    private int _assumptionPriorityFilter, _assumptionProjectFilter, _assumptionAffectedFilter, _assumptionTimeFilter;
    private string _assumptionStatus = "";
    private Guid? _editingAssumptionId, _historyAssumptionId, _applyAssumptionId, _sourceDetailId, _dependentsId;
    private string _assumptionEditText = "";
    private string _assumptionSourceDetail = "", _assumptionDependentsDetail = "";

    private static readonly string[] AssumptionSupportOptions = ["All", "Tentative", "Confirmed", "Corrected", "Stale", "Retracted"];
    private static readonly string[] AssumptionReviewOptions = ["All", "Unreviewed", "Reviewed", "Dismissed"];
    private static readonly string[] AssumptionPriorityOptions = ["All priorities", "High", "Normal", "Low"];
    private static readonly string[] AssumptionAffectedOptions = ["All work", "Has dependent work", "No dependent work"];
    private static readonly string[] AssumptionTimeOptions = ["All time", "Today", "Last 7 days", "Last 30 days"];

    private Guid? AssumptionTaskId => _originalTaskId ?? _observation?.Snapshot?.TaskId;
    private bool AssumptionsAvailable => _assumptionsStore is not null && AssumptionTaskId is { } id && id != Guid.Empty;
    private string AssumptionKey(Guid taskId) => $"task-assumptions:{taskId:N}";

    private async Task LoadAssumptionsAsync(DesktopOriginalWorkLifetime.Original original, long generation, CancellationToken token)
    {
        if (_assumptionsStore is null || AssumptionTaskId is not { } taskId) return;
        var bank = await original.AwaitAsync(_assumptionsStore.GetAsync<AssumptionBankDto>(AssumptionKey(taskId), token));
        if (bank is null) return;
        var canonicalBank = await SyncV10AssumptionBankAsync(original, taskId, bank, token).ConfigureAwait(false);
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            original.DemandPublication();
            if (!IsCurrent(generation)) return;
            _assumptionBank = bank;
            _v10AssumptionBankView = canonicalBank;
            _assumptionsLoaded = true;
            NotifyOriginal(original, generation);
        }).GetTask());
    }

    private Task SaveAssumptionsAsync(CancellationToken token) =>
        _assumptionsStore is not null && AssumptionTaskId is { } taskId
            ? _assumptionsStore.SetAsync(AssumptionKey(taskId), _assumptionBank, token)
            : Task.CompletedTask;

    private IReadOnlyList<AssumptionDto> FilteredAssumptions()
    {
        IEnumerable<AssumptionDto> query = _assumptionBank.Assumptions;
        var scopes = AssumptionScopeOptions();
        if (_assumptionScopeFilter > 0 && _assumptionScopeFilter < scopes.Count)
            query = query.Where(a => a.Scope == scopes[_assumptionScopeFilter]);
        if (_assumptionSupportFilter > 0 && _assumptionSupportFilter < AssumptionSupportOptions.Length)
            query = query.Where(a => a.Support == AssumptionSupportOptions[_assumptionSupportFilter]);
        if (_assumptionReviewFilter > 0 && _assumptionReviewFilter < AssumptionReviewOptions.Length)
            query = query.Where(a => a.Review == AssumptionReviewOptions[_assumptionReviewFilter]);
        if (_assumptionPriorityFilter > 0 && _assumptionPriorityFilter < AssumptionPriorityOptions.Length)
            query = query.Where(a => a.Priority == AssumptionPriorityOptions[_assumptionPriorityFilter - 1]);
        var projects = AssumptionProjectOptions();
        if (_assumptionProjectFilter > 0 && _assumptionProjectFilter < projects.Count)
            query = query.Where(a => a.ProjectLabel == projects[_assumptionProjectFilter]);
        if (_assumptionAffectedFilter == 1) query = query.Where(a => a.DependentSteps.Count > 0);
        else if (_assumptionAffectedFilter == 2) query = query.Where(a => a.DependentSteps.Count == 0);
        var now = DateTimeOffset.UtcNow;
        query = _assumptionTimeFilter switch
        {
            1 => query.Where(a => a.RecordedAt >= now.Date),
            2 => query.Where(a => a.RecordedAt >= now.AddDays(-7)),
            3 => query.Where(a => a.RecordedAt >= now.AddDays(-30)),
            _ => query
        };
        if (!string.IsNullOrWhiteSpace(_assumptionSearch))
        {
            var term = _assumptionSearch.Trim();
            query = query.Where(a => a.Proposition.Contains(term, StringComparison.OrdinalIgnoreCase)
                || a.EvidenceNote.Contains(term, StringComparison.OrdinalIgnoreCase)
                || a.ProjectLabel.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return query.ToArray();
    }

    private List<string> AssumptionScopeOptions()
    {
        var scopes = _assumptionBank.Assumptions.Select(a => a.Scope)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s).ToList();
        scopes.Insert(0, "All scopes");
        return scopes;
    }

    private List<string> AssumptionProjectOptions()
    {
        var projects = _assumptionBank.Assumptions.Select(a => a.ProjectLabel)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s).ToList();
        projects.Insert(0, "All projects");
        return projects;
    }

    private IReadOnlyList<AssumptionRow> AssumptionRows() =>
        FilteredAssumptions().Select(a => new AssumptionRow(a, _assumptionBank.Assumptions.IndexOf(a) + 1)).ToArray();

    private bool TryGetAssumptionValue(string path, out object? value)
    {
        var rows = AssumptionRows();
        value = path switch
        {
            "AssumptionsUnavailable" => !AssumptionsAvailable || !_assumptionsLoaded,
            "AssumptionRows" => rows,
            "AssumptionEmpty" => AssumptionsAvailable && rows.Count == 0,
            "AssumptionCountLabel" => $"{rows.Count} of {_assumptionBank.Assumptions.Count} assumptions",
            "AssumptionStatus" => _assumptionStatus,
            "AssumptionHasStatus" => _assumptionStatus.Length != 0,
            "AssumptionSearch" => _assumptionSearch,
            "AssumptionScopeOptions" => AssumptionScopeOptions(),
            "AssumptionScopeIndex" => _assumptionScopeFilter,
            "AssumptionSupportOptions" => AssumptionSupportOptions,
            "AssumptionSupportIndex" => _assumptionSupportFilter,
            "AssumptionReviewOptions" => AssumptionReviewOptions,
            "AssumptionReviewIndex" => _assumptionReviewFilter,
            "AssumptionPriorityOptions" => AssumptionPriorityOptions,
            "AssumptionPriorityIndex" => _assumptionPriorityFilter,
            "AssumptionProjectOptions" => AssumptionProjectOptions(),
            "AssumptionProjectIndex" => _assumptionProjectFilter,
            "AssumptionAffectedOptions" => AssumptionAffectedOptions,
            "AssumptionAffectedIndex" => _assumptionAffectedFilter,
            "AssumptionTimeOptions" => AssumptionTimeOptions,
            "AssumptionTimeIndex" => _assumptionTimeFilter,
            _ => null
        };
        return value is not null;
    }

    private bool TrySetAssumptionValue(string path, object? value)
    {
        if (_work.IsRetiring) return false;
        switch (path)
        {
            case "AssumptionSearch": _assumptionSearch = value as string ?? ""; break;
            case "AssumptionScopeIndex":
                if (value is int scope && scope >= 0) _assumptionScopeFilter = scope; else return false;
                break;
            case "AssumptionSupportIndex":
                if (value is int support && support >= 0 && support < AssumptionSupportOptions.Length) _assumptionSupportFilter = support; else return false;
                break;
            case "AssumptionReviewIndex":
                if (value is int review && review >= 0 && review < AssumptionReviewOptions.Length) _assumptionReviewFilter = review; else return false;
                break;
            case "AssumptionPriorityIndex":
                if (value is int priority && priority >= 0 && priority < AssumptionPriorityOptions.Length) _assumptionPriorityFilter = priority; else return false;
                break;
            case "AssumptionProjectIndex":
                if (value is int project && project >= 0) _assumptionProjectFilter = project; else return false;
                break;
            case "AssumptionAffectedIndex":
                if (value is int affected && affected >= 0 && affected < AssumptionAffectedOptions.Length) _assumptionAffectedFilter = affected; else return false;
                break;
            case "AssumptionTimeIndex":
                if (value is int time && time >= 0 && time < AssumptionTimeOptions.Length) _assumptionTimeFilter = time; else return false;
                break;
            default: return false;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        return true;
    }

    private bool TryGetAssumptionItemValue(object item, string path, out object? value)
    {
        value = null;
        if (item is AssumptionRow row)
        {
            var a = row.Assumption;
            value = path switch
            {
                "id" => row.Id,
                "proposition" => row.Proposition,
                "identityText" => row.IdentityText,
                "supportBadge" => row.SupportBadge,
                "reviewBadge" => row.ReviewBadge,
                "priorityBadge" => row.PriorityBadge,
                "scopeText" => row.ScopeText,
                "recordedByText" => row.RecordedByText,
                "projectText" => row.ProjectText,
                "consequenceText" => row.ConsequenceText,
                "reversibilityText" => row.ReversibilityText,
                "evidenceText" => row.EvidenceText,
                "sourceActionLabel" => row.SourceActionLabel,
                "canConfirm" => row.CanConfirm,
                "canDismiss" => row.CanDismiss,
                "hasSourceDetail" => _sourceDetailId == a.Id && _assumptionSourceDetail.Length != 0,
                "sourceDetail" => _sourceDetailId == a.Id ? _assumptionSourceDetail : "",
                "hasDependentsDetail" => _dependentsId == a.Id && _assumptionDependentsDetail.Length != 0,
                "dependentsDetail" => _dependentsId == a.Id ? _assumptionDependentsDetail : "",
                "hasCorrection" => a.CorrectionState == "Received",
                "correctionText" => a.CorrectionState == "Applied"
                    ? "Correction Applied: dependent future work now references the corrected interpretation."
                    : a.CorrectionState == "Received"
                        ? "Correction Received: the interpretation is recorded but pending work has not yet adopted it."
                        : "",
                "editorOpen" => _editingAssumptionId == a.Id,
                "editText" => _editingAssumptionId == a.Id ? _assumptionEditText : "",
                "editScopeOptions" => AssumptionScopeOptions().Skip(1).ToArray(),
                "editScopeIndex" => Math.Max(0, AssumptionScopeOptions().Skip(1).ToList().IndexOf(_editingScope)),
                "historyOpen" => _historyAssumptionId == a.Id,
                "historyRows" => a.History,
                "applyOpen" => _applyAssumptionId == a.Id && a.CorrectionState == "Received",
                "earlierText" => a.History.LastOrDefault()?.Text ?? a.Proposition,
                "currentText" => a.CorrectionText ?? a.Proposition,
                "affectedText" => a.DependentSteps.Count == 0
                    ? "No dependent future work is recorded for this assumption."
                    : string.Join("\n", a.DependentSteps.Select(s => "• " + s)),
                _ => null
            };
            return value is not null;
        }
        if (item is AssumptionRevisionDto revision)
        {
            value = path switch
            {
                "id" => revision.Text.GetHashCode().ToString(),
                "text" => revision.Text,
                "detail" => $"{revision.Support} · {revision.Scope} · {revision.Review} · {revision.RecordedAt:g}",
                _ => null
            };
            return value is not null;
        }
        return false;
    }

    private string _editingScope = "";
    private bool TrySetAssumptionItemValue(object item, string path, object? value)
    {
        if (_work.IsRetiring || !CanInteractAssumptions()) return false;
        if (item is AssumptionRow row && path == "editText" && _editingAssumptionId == row.Assumption.Id)
        {
            _assumptionEditText = value as string ?? "";
            return true;
        }
        if (item is AssumptionRow row2 && path == "editScopeIndex" && _editingAssumptionId == row2.Assumption.Id)
        {
            var scopes = AssumptionScopeOptions().Skip(1).ToArray();
            if (value is int index && index >= 0 && index < scopes.Length) { _editingScope = scopes[index]; return true; }
            return false;
        }
        return false;
    }

    private bool CanInteractAssumptions() =>
        AssumptionsAvailable && _assumptionsLoaded && _active && !_work.IsRetiring;

    private bool IsAssumptionCommand(string command) => command.StartsWith("assumption.", StringComparison.Ordinal);

    private bool? IsAssumptionActionAvailable(string command) =>
        IsAssumptionCommand(command) ? CanInteractAssumptions() : null;

    private async ValueTask DispatchAssumptionsAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
        if (!CanInteractAssumptions()) return;
        var row = parameter as AssumptionRow;
        var target = row?.Assumption;
        switch (command)
        {
            case "assumption.clear-filters":
                _assumptionSearch = "";
                _assumptionScopeFilter = _assumptionSupportFilter = _assumptionReviewFilter = 0;
                _assumptionPriorityFilter = _assumptionProjectFilter = _assumptionAffectedFilter = _assumptionTimeFilter = 0;
                _assumptionStatus = "";
                break;
            case "assumption.confirm":
                if (target is null || !row!.CanConfirm) return;
                target.Support = "Confirmed";
                target.Review = "Reviewed";
                await SaveAssumptionsAsync(cancellationToken);
                _assumptionStatus = "Displayed revision confirmed.";
                break;
            case "assumption.dismiss":
                if (target is null || !row!.CanDismiss) return;
                target.Review = "Dismissed";
                await SaveAssumptionsAsync(cancellationToken);
                _assumptionStatus = "Review dismissed. The proposition itself is unchanged.";
                break;
            case "assumption.correct-open":
                if (target is null) return;
                _editingAssumptionId = target.Id;
                _assumptionEditText = target.Proposition;
                _editingScope = target.Scope;
                _assumptionStatus = "";
                break;
            case "assumption.correct-cancel":
                _editingAssumptionId = null;
                break;
            case "assumption.correct-save":
                if (target is null || _editingAssumptionId != target.Id) return;
                if (string.IsNullOrWhiteSpace(_assumptionEditText))
                {
                    _assumptionStatus = "Enter a corrected interpretation before saving.";
                    break;
                }
                target.History.Add(new AssumptionRevisionDto
                {
                    Text = target.Proposition, Support = target.Support, Scope = target.Scope,
                    Review = target.Review, RecordedAt = target.RecordedAt
                });
                target.Proposition = _assumptionEditText.Trim();
                target.Scope = _editingScope;
                target.Revision++;
                target.Support = "Corrected";
                target.Review = "Unreviewed";
                target.CorrectionText = target.Proposition;
                target.CorrectionScope = target.Scope;
                target.CorrectionState = "Received";
                _editingAssumptionId = null;
                await SaveAssumptionsAsync(cancellationToken);
                _assumptionStatus = "Correction recorded as a new revision; dependent future work is marked for review.";
                break;
            case "assumption.history":
                if (target is null) return;
                _historyAssumptionId = _historyAssumptionId == target.Id ? null : target.Id;
                break;
            case "assumption.source-inspect":
                if (target is null) return;
                _sourceDetailId = target.Id;
                _assumptionSourceDetail = target.SourceAvailable
                    ? $"Source & context: {target.SourceLabel} (source revision {target.SourceRevision}). Evidence: {target.EvidenceNote}"
                    : $"Evidence unavailable: {target.SourceUnavailableReason} The source text is not reconstructed here.";
                break;
            case "assumption.dependents-open":
                if (target is null) return;
                _dependentsId = target.Id;
                var taskLabel = AssumptionTaskId?.ToString("D") ?? "unknown";
                _assumptionDependentsDetail =
                    $"Task {taskLabel}"
                    + (target.DependentSteps.Count == 0
                        ? "\nNo dependent future work is recorded for this assumption."
                        : "\n" + string.Join("\n", target.DependentSteps.Select(s => "• " + s))
                          + "\nOpen plan and Inspect retained output stay with the task record; nothing is cancelled by reviewing this.");
                break;
            case "assumption.apply-open":
                if (target is null) return;
                _applyAssumptionId = target.Id;
                break;
            case "assumption.apply":
                if (target is null || target.CorrectionState != "Received") return;
                target.CorrectionState = "Applied";
                _applyAssumptionId = null;
                await SaveAssumptionsAsync(cancellationToken);
                _assumptionStatus = "Correction applied to the pending draft; completed outputs and earlier receipts remain unchanged.";
                break;
            case "assumption.leave":
                _applyAssumptionId = null;
                break;
            default:
                return;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (path == "self" && item is AssumptionRow row) { value = row; return true; }
        return TryGetAssumptionItemValue(item, path, out value);
    }

    public bool TrySetItemValue(object item, string path, object? value) =>
        TrySetAssumptionItemValue(item, path, value);
}
