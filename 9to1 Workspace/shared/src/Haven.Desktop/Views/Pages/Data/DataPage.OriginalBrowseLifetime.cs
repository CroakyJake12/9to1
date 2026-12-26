using Avalonia.Threading;
using Haven.Core;
using System.Security.Cryptography;
using System.Text.Json;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private Func<bool>? _browseCanAdmit;
    private bool _browseRetiring, _browsePreparing;
    private Task? _browseClose;
    internal Task? OriginalClose => _browseClose;
    private bool BrowseAllowsWork => !_browseRetiring && (_browseCanAdmit?.Invoke() != false);

    internal void BindOriginalBrowsePresentation(Func<bool> canAdmit)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(canAdmit);
        if (_browseCanAdmit is not null || _initialized || _disposed)
            throw new InvalidOperationException("Bind the actual Data page once before initialization.");
        _browseCanAdmit = canAdmit;
        // The standalone DataAppHost has its own landing forwarding. Bind only the
        // unified page's landing to the same existing workbook/import actions.
        _route.LandingNewWorkbookButton.Invoked += OnNewWorkbookRequested;
        _route.LandingImportButton.Invoked += OnImportRequested;
    }

    internal void DemandOriginalInitializedWorkbook()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_initialized || _disposed || !BrowseAllowsWork || (_workbooks.Count > 0 && Workbook is null && !_missingRequestedWorkbook))
            throw new InvalidOperationException("The original Data workbook library failed to initialize.");
    }

    internal void PublishOriginalWorkbookTab(Action publish)
    {
        DemandOriginalInitializedWorkbook();
        publish();
    }

    private bool BrowseIdle => !_disposed && !_browseRetiring && !_busy && !_browsePreparing &&
        Volatile.Read(ref _saveRunning) == 0 && _recordView is null && BrowseAllowsWork &&
        _sharedInkInput?.PendingSubmission is not { IsCompleted: false } &&
        _originalQueryWithInspector is not { IsCompleted: false } &&
        _originalQueryProvider is not { IsCompleted: false } &&
        _originalQueryRuns.All(task => task.IsCompleted) && _originalQueryProviders.All(task => task.IsCompleted) &&
        _originalQueryPresentations.All(task => task.IsCompleted) &&
        _originalQueryInspector?.OriginalPresentation is not { IsCompleted: false } &&
        _originalQueryInspector?.OriginalClose is not { IsCompleted: false };

    internal async Task<bool> PrepareToCloseAsync(string reason, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (!_initialized || !BrowseIdle) return false;
        _browsePreparing = true;
        var priorEnabled = IsEnabled;
        IsEnabled = false;
        try { return await SaveAsync(reason, token) && !_dirty; }
        finally { _browsePreparing = false; if (!_browseRetiring && !_disposed) IsEnabled = priorEnabled; }
    }

    private sealed record BrowseFence(DataPage Owner, DataWorkbook? Workbook, long Generation, string Fingerprint);
    private string BrowseFingerprint() => Workbook is null ? string.Empty :
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Workbook)));
    internal object? CaptureOriginalBrowseCloseFence()
    {
        Dispatcher.UIThread.VerifyAccess();
        return _initialized && BrowseIdle && !_dirty && !HasPendingEntry ? new BrowseFence(this, Workbook, _sharedInkEditGeneration, BrowseFingerprint()) : null;
    }
    internal bool IsOriginalBrowseCloseFenceCurrent(object fence)
    {
        Dispatcher.UIThread.VerifyAccess();
        return fence is BrowseFence captured && ReferenceEquals(captured.Owner, this) &&
            ReferenceEquals(captured.Workbook, Workbook) && captured.Generation == _sharedInkEditGeneration &&
            _initialized && BrowseIdle && !_dirty && !HasPendingEntry && captured.Fingerprint == BrowseFingerprint();
    }
    internal Task BeginOriginalPreparedBrowseClose(object fence)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsOriginalBrowseCloseFenceCurrent(fence))
            throw new InvalidOperationException("Data changed after close preparation. Save the current workbook before closing.");
        RequestRetirement();
        return CloseAndDrainAsync();
    }
    internal void RequestRetirement()
    {
        Dispatcher.UIThread.VerifyAccess();
        _browseRetiring = true;
        IsEnabled = false;
        _autosaveTimer.Stop();
    }
    internal Task CloseAndDrainAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_browseClose is not null) return _browseClose;
        RequestRetirement();
        return _browseClose = CloseBrowseCoreAsync();
    }
    private async Task CloseBrowseCoreAsync()
    {
        // The Browse owner has already joined initialization; a published close is
        // accepted only through a clean fence. Never discard a retained dirty draft.
        if (_busy || Volatile.Read(ref _saveRunning) != 0 || _dirty || HasPendingEntry)
            throw new InvalidOperationException("Data still owns pending or unsaved work; retain the original view.");
        await DisposeAsync();
    }
}
