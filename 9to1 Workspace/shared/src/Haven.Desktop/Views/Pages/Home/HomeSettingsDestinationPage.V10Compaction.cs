using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Context compaction. Reads and updates the canonical V10
/// context compaction policy for the current conversation through
/// V10ContextCompactionService; the page owns only its presentation state.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10ContextCompactionService? V10Compaction { get; init; }
    private ContextCompactionView? _v10CompactionView;
    private bool _v10CompactionBusy;
    private bool _v10CompactionLoaded;
    private bool _v10CompactionScheduled;
    private string? _v10CompactionMessage;
    private long _v10CompactionVisit;
    private Guid? _compactionConversation;

    private void InvalidateCompactionView()
    {
        ++_v10CompactionVisit;
        _v10CompactionLoaded = false;
        _v10CompactionView = null;
        _v10CompactionMessage = null;
    }

    private static bool IsV10CompactionCommand(string command) => command is
        "SettingsV10CompactionRefresh" or "SettingsV10CompactionSelect" or "SettingsV10CompactionSave";

    private bool V10CompactionActionAvailable(string command)
    {
        if (_category != "context-compaction" || V10Compaction is null || !_active || _work.IsRetiring ||
            _unavailable || !SettingsTabSelected || IsBusy || _v10CompactionBusy) return false;
        return command switch
        {
            "SettingsV10CompactionRefresh" => true,
            "SettingsV10CompactionSelect" => _v10CompactionView is not null,
            "SettingsV10CompactionSave" => _v10CompactionView is { SaveAvailable: true },
            _ => false
        };
    }

    private Task RunV10CompactionActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            var service = V10Compaction ?? throw new InvalidOperationException("The V10 context compaction owner is unavailable.");
            var generation = _generation;
            var category = _category;
            var visit = _v10CompactionVisit;
            var displayed = _v10CompactionView;
            var target = _compactionConversation;
            original.BindPublicationGuard(() => _active && IsAlive && SettingsTabSelected && generation == _generation &&
                category == _category && visit == _v10CompactionVisit && target == _compactionConversation);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10CompactionBusy = true;
            _v10CompactionMessage = null;
            RefreshV10CompactionPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10CompactionPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();
                ContextCompactionView? view;
                if (command == "SettingsV10CompactionRefresh")
                    view = await original.AwaitAsync(service.OpenCurrentAsync(target, token));
                else
                {
                    if (displayed is null || !ReferenceEquals(_v10CompactionView, displayed)) return;
                    var draft = command == "SettingsV10CompactionSelect"
                        ? parameter as string ?? throw new InvalidOperationException("Choose a compaction strategy.")
                        : null;
                    view = await original.AwaitAsync(service.ChangeAsync(displayed, draft, token));
                }
                if (!original.IsAcceptedPublicationCurrent || !await original.AwaitAsync(IsAdmittedAsync(token)) ||
                    !original.IsAcceptedPublicationCurrent) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _v10CompactionView = view;
                    _v10CompactionMessage = view?.Message ??
                        (view is null ? "Open a conversation to configure context compaction for it." : null);
                    RefreshV10CompactionPresentation();
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10CompactionView = null;
                        _v10CompactionMessage = "Context settings are unavailable. Refresh to try again.";
                        RefreshV10CompactionPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10CompactionBusy = false;
                if (!_v10CompactionLoaded) MaybeScheduleV10CompactionLoad();
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshV10CompactionPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10CompactionPresentation);
                    });
                }
            }
        });

    private void RefreshV10CompactionPresentation()
    {
        RefreshV10CompactionBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10CompactionBindings()
    {
        var visible = _category == "context-compaction" && V10Compaction is not null;
        _bindings.Set("SettingsV10CompactionVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10CompactionAvailable", false);
            _bindings.Set("SettingsV10CompactionEmpty", false);
            _bindings.Set("SettingsV10CompactionStatus", string.Empty);
            _bindings.Set("SettingsV10CompactionSubtitle", string.Empty);
            _bindings.Set("SettingsV10CompactionRows", Array.Empty<object>());
            _bindings.Set("SettingsV10CompactionActiveRows", Array.Empty<object>());
            _bindings.Set("SettingsV10CompactionRetainedGroups", Array.Empty<object>());
            _bindings.Set("SettingsV10CompactionSaveAvailable", false);
            _bindings.Set("SettingsV10CompactionBoundaryNote", string.Empty);
            _bindings.Set("SettingsV10CompactionCandidateExplanation", string.Empty);
            _bindings.Set("SettingsV10CompactionRetainedTitle", string.Empty);
            _bindings.Set("SettingsV10CompactionEmptyMessage", string.Empty);
            return;
        }
        var view = _v10CompactionView;
        _bindings.Set("SettingsV10CompactionAvailable", view is not null);
        _bindings.Set("SettingsV10CompactionEmpty", view is null && !_v10CompactionBusy);
        _bindings.Set("SettingsV10CompactionEmptyMessage", view is null
            ? (_v10CompactionMessage ?? "Open a conversation to configure context compaction for it.")
            : string.Empty);
        _bindings.Set("SettingsV10CompactionStatus", _v10CompactionMessage ?? view?.Message ??
            (_v10CompactionBusy ? "Reading context compaction policy…" : "Context compaction settings are read from the shared policy service."));
        var diagnostics = DebugPreferences?.Current?.Value.Enabled == true;
        var subtitle = view?.Header.Subtitle ?? string.Empty;
        if (diagnostics && view is not null) subtitle += $" · {view.Header.PolicyRevision}";
        _bindings.Set("SettingsV10CompactionSubtitle", subtitle);
        _bindings.Set("SettingsV10CompactionRows", view?.Strategy.Rows.Select(row => (object)new Dictionary<string, object?>
        {
            ["Key"] = row.Name,
            ["Name"] = row.Name,
            ["Explanation"] = row.Explanation,
            ["Selected"] = row.SelectedDraft,
            ["DefaultLabel"] = row.IsDefault ? "Default" : string.Empty,
            ["Mark"] = row.SelectedDraft ? "icon:check-circle" : "icon:ellipse"
        }).ToArray() ?? Array.Empty<object>());
        _bindings.Set("SettingsV10CompactionSaveAvailable",
            view is { SaveAvailable: true } && !_v10CompactionBusy);
        // Manual summaries have their own receipts. An idle automatic
        // cycle has no candidate to audit. Preserve active or stale warnings.
        var idle = view is { CandidateState: "none", AuditStale: false, FutureContextInvalidated: false } &&
            string.IsNullOrWhiteSpace(view.AuditReceipt);
        bool Show(ContextCompactionRow row) => diagnostics || (row.Label switch
        {
            "Active context revision" or "Candidate revision" or "Source cut" => false,
            "Audit receipt" => !idle && row.Value == "Missing",
            "Candidate state" => false,
            "Current cycle strategy" => row.Value != "No cycle recorded",
            _ => true
        });
        _bindings.Set("SettingsV10CompactionActiveRows", view?.ActiveContextRows.Where(Show).Select(row => (object)new Dictionary<string, object?>
        {
            ["Key"] = row.Label,
            ["Label"] = row.Label,
            ["Value"] = row.Value
        }).ToArray() ?? Array.Empty<object>());
        _bindings.Set("SettingsV10CompactionRetainedTitle",
            view?.RetainedRecords.Heading ?? "Records retained in every strategy");
        _bindings.Set("SettingsV10CompactionRetainedGroups", view?.RetainedRecords.Groups.Select(group => (object)new Dictionary<string, object?>
        {
            ["Key"] = group.GroupId,
            ["Label"] = group.Label,
            ["Mark"] = group.Retained ? "icon:check" : "icon:ellipse"
        }).ToArray() ?? Array.Empty<object>());
        _bindings.Set("SettingsV10CompactionBoundaryNote", view?.BoundaryNote.Message ??
            "Compaction changes the model-facing context. History, plans, logs and checkpoints remain independently available under their existing permissions.");
        var explanation = view?.CandidateStatusExplanation ?? string.Empty;
        if (!diagnostics && view is { AuditStale: false, FutureContextInvalidated: false })
        {
            if (idle) explanation = "No automatic change is pending. Original messages remain available.";
            else if (view.CandidateState is not ("none" or "ready") && !string.IsNullOrWhiteSpace(view.AuditReceipt))
                explanation = "A proposed replacement needs review. The current strategy remains in effect.";
        }
        _bindings.Set("SettingsV10CompactionCandidateExplanation", explanation);
    }

    private void MaybeScheduleV10CompactionLoad()
    {
        if (_category != "context-compaction" || V10Compaction is null || !_active || _work.IsRetiring || !SettingsTabSelected)
        {
            if (_v10CompactionLoaded || _v10CompactionView is not null) InvalidateCompactionView();
            return;
        }
        if (_v10CompactionLoaded || _v10CompactionScheduled || _v10CompactionBusy) return;
        _v10CompactionScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10CompactionScheduled = false;
            if (!_active || _work.IsRetiring || _category != "context-compaction" ||
                V10Compaction is null || _v10CompactionLoaded || _v10CompactionBusy || !SettingsTabSelected) return;
            _v10CompactionLoaded = true;
            _ = RunV10CompactionActionAsync("SettingsV10CompactionRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }
}
