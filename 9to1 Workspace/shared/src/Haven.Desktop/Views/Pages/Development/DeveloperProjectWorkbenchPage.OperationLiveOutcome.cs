#if HAVEN_OPERATION_LIVE
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private static readonly ConditionalWeakTable<DeveloperProjectWorkbenchPage, object> OperationLiveListeners = new();
    private static (string Path, DeveloperReloadOutcome Outcome)? _operationLiveReceipt;

    internal void BindOperationLiveOutcome()
    {
        var path = Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE");
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) != "DeveloperLanding.cui")
            return;
        ReloadOutcomeSource = ReadOperationLiveOutcome;
        OperationLiveListeners.GetValue(this, _ => new());
    }

    internal static void RefreshOperationLiveProblems(DeveloperSavedProjectsPage owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        foreach (var (page, _) in OperationLiveListeners)
        {
            if (!ReferenceEquals(page._operationLiveTestView, owner)) continue;
            try { page.RefreshReloadPresentation(); }
            catch (InvalidOperationException) { /* A retiring presentation cannot publish. */ }
        }
    }

    private string? CurrentLiveTestProblemsStatus()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_operationLiveTestView is not DeveloperSavedProjectsPage owner ||
            CurrentSourceTab() is not { } tab || !_manual || _project.Root.EnvironmentId != "local" ||
            !StringComparer.Ordinal.Equals(tab.Path, DeveloperLandingSource))
            return null;

        // A running Test is a source of its own. No compiler/application receipt is
        // different from a clean result; Code alone keeps its command/draft empty state.
        var testVisible = _workbenchPanel is "test" or "split";
        const string waiting = "No completed saved Test result for this revision yet.";
        if (tab.SavedConflict is not null || owner.ReadLiveProblems() is not { } receipt ||
            !StringComparer.Ordinal.Equals(_manualBeforeSha256, receipt.SavedRevision) ||
            !OperationLiveTestTargetScope.Matches(_project.Root.Location, receipt.Path))
            return testVisible ? waiting : null;
        if (receipt.Problems.Count == 0)
            return !testVisible ? null : receipt.CompletedWithoutProblems
                ? "No problems reported for this saved Test result." : waiting;

        var problems = receipt.Problems.Select(problem =>
        {
            var location = problem.Line <= 0 ? tab.Path : problem.Column <= 0
                ? $"{tab.Path}:{problem.Line}" : $"{tab.Path}:{problem.Line}:{problem.Column}";
            var retained = problem.Target is null ? "document" : "component";
            return $"Live Test · {location} — {problem.Message} Previous valid {retained} retained.";
        });
        return "Live Test problems refer to the saved source, not your draft.\n" + string.Join('\n', problems);
    }

    private DeveloperReloadOutcome? ReadOperationLiveOutcome()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_operationLiveReceipt is not { } receipt || CurrentSourceTab() is not { } tab) return null;
        var root = _project.Root.Location;
        if (!Path.IsPathFullyQualified(root) || Path.IsPathFullyQualified(tab.Path)) return null;
        var source = Path.GetFullPath(tab.Path, root);
        if (!source.Equals(receipt.Path, StringComparison.Ordinal)) return null;
        var relative = Path.GetRelativePath(root, source);
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal)) return null;
        return receipt.Outcome with { SourcePath = relative };
    }

    internal static void PublishOperationLiveOutcome(string path, DeveloperReloadOutcome outcome)
    {
        Dispatcher.UIThread.VerifyAccess();
        var receipt = (path, outcome);
        if (_operationLiveReceipt == receipt) return;
        _operationLiveReceipt = receipt;
        foreach (var (page, _) in OperationLiveListeners)
        {
            if (page.ReadOperationLiveOutcome() is null) continue;
            try { page.RefreshReloadPresentation(); }
            catch (InvalidOperationException) { /* A retiring presentation cannot publish. */ }
        }
    }
}
#endif
