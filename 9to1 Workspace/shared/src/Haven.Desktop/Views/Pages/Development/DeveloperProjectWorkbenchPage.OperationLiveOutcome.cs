#if HAVEN_OPERATION_LIVE
using System.Runtime.CompilerServices;
using Avalonia.Threading;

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
