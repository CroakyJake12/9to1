using Haven.Desktop.Services;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeLibraryDestinationPage
{
    internal Func<BoardsOriginalStoreSetupOperation, BoardsOriginalStoreSetupBackend.Snapshot?, CancellationToken,
        Task<BoardsOriginalStoreSetupBackend.Snapshot>>? ConfigureDocuments { get; set; }
    private BoardsOriginalStoreSetupBackend.Snapshot? _documentSetup;

    private bool CanInclude(string app) => !_dashboardPresentation && !IsSelectionMode &&
        _source is NativeCompositeHomeLibrarySource mixed && mixed.CanReviewTitles(app) &&
        ((_ownerFilter.SelectedItem as AppChoice)?.Id is not { } filter || filter == app);

    private bool HasDocumentOptions => ShowDocumentSetup || CanInclude("write") || CanInclude("boards");

    private bool ShowDocumentSetup => !IsSelectionMode && !_dashboardPresentation &&
        ConfigureDocuments is not null && _source is NativeCompositeHomeLibrarySource { RequiresDocumentSetup: true } &&
        (_ownerFilter.SelectedItem as AppChoice)?.Id is null or "write" or "boards";

    // The backend owns each exact observation. The page may only suggest
    // the next step, never infer consent or chain several writes on a click.
    private (BoardsOriginalStoreSetupOperation Step, string Label, string Message) CurrentDocumentStep() =>
        _documentSetup switch
        {
            null => (BoardsOriginalStoreSetupOperation.Inspect, "Check access",
                "Include documents and notebooks from this device."),
            { CanInitialise: true } => (BoardsOriginalStoreSetupOperation.InitialiseIdentity, "Set up",
                "Set up Library on this device. Existing documents stay where they are."),
            { CanBindEmpty: true } => (BoardsOriginalStoreSetupOperation.BindEmpty, "Connect",
                "Connect this new, empty library to your current profile."),
            { CanOpenReview: true } => (BoardsOriginalStoreSetupOperation.OpenReview, "Review access",
                "Review the request in Home before connecting your documents."),
            { CanCompleteImport: true } => (BoardsOriginalStoreSetupOperation.CompleteImport, "Connect library",
                "Access approved. Connect these documents to the current profile."),
            { CanRetryAudit: true } => (BoardsOriginalStoreSetupOperation.RetryAudit, "Retry confirmation",
                "The connection needs confirmation. Retrying will keep the existing documents."),
            { Import.State: HomeOriginalLocalStoreImportState.Declined } =>
                (BoardsOriginalStoreSetupOperation.RequestImport, "Request again",
                    "Access was declined. Your documents remain separate."),
            { CanRequestImport: true } => (BoardsOriginalStoreSetupOperation.RequestImport, "Request access",
                "This device has an existing library. Ask Home to connect it to the current profile."),
            { IsOwned: true } => (BoardsOriginalStoreSetupOperation.Inspect, "Check again",
                "This library is connected. Refresh to check which documents are available."),
            _ => (BoardsOriginalStoreSetupOperation.Inspect, "Check again",
                "Local documents are unavailable. Check the storage and profile, then try again.")
        };

    private void RefreshDocumentSetup(bool available)
    {
        var shown = ShowDocumentSetup;
        var write = !shown && CanInclude("write");
        var boards = !shown && CanInclude("boards");
        _bindings.Set("ShowLocalSources", write || boards);
        _bindings.Set("ShowWriteSource", write);
        _bindings.Set("ShowBoardsSource", boards);
        var step = CurrentDocumentStep();
        _bindings.Set("ShowDocumentSetup", shown);
        _bindings.Set("DocumentSetupMessage", step.Message);
        _bindings.Set("DocumentSetupAction", step.Label);
        _bindings.Set("CanRecheckDocuments", shown && available &&
            step.Step != BoardsOriginalStoreSetupOperation.Inspect);
        _bindings.Set("CanSetUpDocuments", shown && available);
    }

    private async Task ConfigureDocumentsAsync(DesktopOriginalWorkLifetime.Original original, bool inspect, CancellationToken caller)
    {
        if (!ShowDocumentSetup || ConfigureDocuments is not { } configure) return;
        var step = inspect ? BoardsOriginalStoreSetupOperation.Inspect : CurrentDocumentStep().Step;
        var before = _documentSetup;
        _busy = true;
        RefreshBindings();
        await original.AwaitAsync(_admit(original.Token));
        caller.ThrowIfCancellationRequested();
        if (!original.IsAcceptedPublicationCurrent || !ReferenceEquals(before, _documentSetup)) return;
        var current = await original.AwaitAsync(configure(step, before, original.Token));
        if (!original.IsAcceptedPublicationCurrent) return;
        _documentSetup = current;
        _status = "";
        if (current.IsOwned)
        {
            await SearchAsync(original, caller, 0);
            if (original.IsAcceptedPublicationCurrent && _page?.Succeeded == true && _status == _page.Message)
                _status = "Local library connected.";
        }
    }
}
