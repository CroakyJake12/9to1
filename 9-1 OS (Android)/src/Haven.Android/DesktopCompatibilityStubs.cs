using Avalonia.Controls;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell;

namespace Haven.Desktop;

/// <summary>
/// Android compatibility shell for shared desktop composition code that names MainWindow.
/// Android's product uses ISingleViewApplicationLifetime; this type supplies only the shared
/// construction and retirement contract, with no desktop window chrome, placement or platform routes.
/// </summary>
public sealed class MainWindow : Window, IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private readonly TaskCompletionSource _nativeClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action<MainWindow>? _closedCustodyRelease;
    private Task? _resourcesClose;
    private Task? _closeAndDrain;
    private bool _closed;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(UserPreferencesService? preferences)
    {
        Title = "9to1";
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainView shell)
                Content = shell;
        };
    }

    internal bool PreserveWorkspaceSessionOnClose { get; init; }
    internal Task OriginalNativeClosedCallback => _nativeClosed.Task;
    internal Task? OriginalWindowResourcesClose => _resourcesClose;

    internal void RegisterOriginalClosedCustodyRelease(Action<MainWindow> actualRelease)
    {
        ArgumentNullException.ThrowIfNull(actualRelease);
        if (_closedCustodyRelease is not null || OriginalNativeClosedCallback.IsCompleted)
            throw new InvalidOperationException("The actual native window already has closed-custody bookkeeping.");
        _closedCustodyRelease = actualRelease;
    }

    public void DemandExternalOriginalRetirementJoin()
    {
    }

    public void RequestRetirement()
    {
        _resourcesClose ??= Task.CompletedTask;
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        RequestRetirement();
        if (_closeAndDrain is not null)
            return _closeAndDrain;

        if (!_closed)
        {
            if (IsVisible)
                Close();
            if (!_closed)
            {
                // A single-view Android surface may never have materialised a native desktop window.
                _closed = true;
                _nativeClosed.TrySetResult();
            }
        }

        ReleaseClosedCustody();
        _closeAndDrain = Task.CompletedTask;
        return _closeAndDrain;
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            base.OnClosed(e);
        }
        finally
        {
            _closed = true;
            _nativeClosed.TrySetResult();
            ReleaseClosedCustody();
        }
    }

    private void ReleaseClosedCustody()
    {
        if (_closedCustodyRelease is null
            || !OriginalNativeClosedCallback.IsCompletedSuccessfully
            || OriginalWindowResourcesClose?.IsCompletedSuccessfully != true)
            return;

        var release = _closedCustodyRelease;
        _closedCustodyRelease = null;
        release(this);
    }
}
