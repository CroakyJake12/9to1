using Haven.Core;

namespace Haven.Desktop.Views.Pages.Study;

internal sealed record StudyTopicImportRequest(StudyWorkspaceIntent Intent, string Text, StudyTopicImportPreview? Preview);

internal sealed partial class StudyWorkspaceView
{
    private readonly Func<StudyTopicImportRequest, CancellationToken, Task>? _importTopics;
    private bool _importOpen, _importAttempted;
    private string _importText = "", _importError = "";
    private StudyWorkspaceIntent? _importIntent;
    private object? _importSession;
    private StudyTopicImportPreview? _importPreview;
    private StudyTopicImportRequest? _pendingImport;
    private readonly HashSet<Guid> _importAcknowledged = [];
    private bool ImportCurrent => _importOpen && _importIntent is not null && Owns(_importIntent) && _importTopics is not null;

    private bool TryGetImportValue(string path, out object? value)
    {
        value = path switch
        {
            "study.importAvailable" => _snapshot.AddTopic is not null && _importTopics is not null && !_importOpen,
            "study.importOpen" => _importOpen,
            "study.importClosed" => !_importOpen,
            "study.importSession" => _importSession,
            "study.importPreview" => _importPreview,
            "study.importColumns" => _wideTopics ? "1fr 1fr 1fr" : "1fr",
            "study.importText" => _importText,
            "study.importError" => _importError,
            "study.importHasError" => _importError.Length != 0,
            "study.importCanEdit" => ImportCurrent && !_importAttempted && _pendingImport is null && _current(),
            "study.importHasPreview" => _importPreview is not null,
            "study.importRows" => _importPreview?.Rows ?? Array.Empty<StudyTopicImportRow>(),
            "study.importCanCommit" => ImportCurrent && _importPreview is not null && _pendingImport is null && _current(),
            _ => null
        };
        return value is not null;
    }

    private bool TryGetImportRow(StudyTopicImportRow row, string path, out object? value)
    {
        value = null;
        if (_importPreview is null || !_importPreview.Rows.Any(actual => ReferenceEquals(actual, row))) return false;
        value = path switch
        {
            "id" => row.Id.ToString("N"),
            "section" => row.Section.Length == 0 ? "Unsectioned" : row.Section,
            "topic" => row.Name,
            "mapping" => row.Existing ? row.Mapping : _importAcknowledged.Contains(row.Id) ? "New topic saved" : row.Mapping,
            _ => null
        };
        return value is not null;
    }

    private bool SetImportText(string text)
    {
        if (!ImportCurrent || _importAttempted) return false;
        if (_importText == text) return true;
        _importText = text; _importPreview = null; _importError = ""; Notify();
        return true;
    }

    private async ValueTask DispatchImportAsync(string command, object? parameter, CancellationToken token)
    {
        if (IsActionAvailable(command) != true) return;
        if (command == "study.import.open")
        {
            if (parameter is not StudyWorkspaceIntent target || !ReferenceEquals(target, _snapshot.AddTopic)) return;
            _importIntent = target; _importSession = new object(); _importOpen = true; Notify(); return;
        }
        if (command == "study.import.cancel")
        {
            if (!ReferenceEquals(parameter, _importSession)) return;
            var attempted = _importAttempted;
            ClearImport();
            if (attempted) _topicStatus = "Import review dismissed. Previously saved topics remain; reopen the subject to refresh its list.";
            Notify(); return;
        }
        if (command is not ("study.import.preview" or "study.import.commit")) return;
        var preview = command == "study.import.commit" ? _importPreview : null;
        if (preview is not null ? !ReferenceEquals(parameter, preview) : !ReferenceEquals(parameter, _importSession)) return;
        if (preview is not null && (!ReferenceEquals(preview.Intent, _importIntent) || preview.Text != _importText)) return;
        if (preview is not null) _importAttempted = true;
        else _importPreview = null;
        var request = new StudyTopicImportRequest(_importIntent!, _importText, preview);
        _pendingImport = request; _importError = ""; Notify();
        try { await _importTopics!(request, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { ReportImportFailure(request, "Import interrupted. The reviewed text and any acknowledged rows are retained."); }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        { ReportImportFailure(request, error.Message); }
        finally { if (ReferenceEquals(_pendingImport, request)) _pendingImport = null; Notify(); }
    }

    internal bool OwnsImport(StudyTopicImportRequest request) =>
        !_retiring && ImportCurrent && ReferenceEquals(_pendingImport, request) &&
        ReferenceEquals(request.Intent, _importIntent) && request.Text == _importText &&
        ReferenceEquals(request.Preview, _importPreview);

    internal IReadOnlySet<Guid> ImportAcknowledgements => _importAcknowledged;
    internal void PublishImportPreview(StudyTopicImportRequest request, StudyTopicImportPreview preview)
    {
        if (!OwnsImport(request) || request.Preview is not null ||
            !ReferenceEquals(preview.Intent, request.Intent) || preview.Text != request.Text) return;
        _importPreview = preview; Notify();
    }

    internal void AcknowledgeImportRow(StudyTopicImportRequest request, Guid id)
    {
        if (!ReferenceEquals(_pendingImport, request) || request.Preview is null ||
            !request.Preview.Rows.Any(row => !row.Existing && row.Id == id)) return;
        _importAcknowledged.Add(id); Notify();
    }

    internal void CompleteImport(StudyTopicImportRequest request)
    {
        if (!OwnsImport(request) || request.Preview is null ||
            request.Preview.Rows.Any(row => !row.Existing && !_importAcknowledged.Contains(row.Id))) return;
        var count = _importAcknowledged.Count;
        ClearImport();
        _topicStatus = $"Import saved: {count} new topics (Not assessed). Existing topic records retained.";
        Notify();
    }

    internal void ReportImportFailure(StudyTopicImportRequest request, string message)
    {
        if (!ReferenceEquals(_pendingImport, request)) return;
        if (!_importOpen) { _topicStatus = "Import was saved, but the list could not refresh: " + message; Notify(); return; }
        _importError = message + (_importAcknowledged.Count == 0 ? "" :
            $" {_importAcknowledged.Count} new topics already saved; retry this same review.");
        Notify();
    }

    private void ClearImport()
    {
        _importOpen = false; _importAttempted = false; _importIntent = null; _importSession = null;
        _importPreview = null; _importText = ""; _importError = ""; _importAcknowledged.Clear();
    }
}
