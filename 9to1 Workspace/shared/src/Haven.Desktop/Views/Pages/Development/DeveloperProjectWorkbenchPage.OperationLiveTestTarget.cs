using Avalonia.Controls;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private ContentControl? _operationLiveTestSlot;
    private Control? _operationLiveTestView;
    private string _operationLiveTestStatus = "No Test surface connected";

    private void RegisterOperationLiveTestTarget() =>
        _controls.RegisterObjectRenderer("DeveloperOperationLiveTestTarget", _ =>
        {
            var slot = new ContentControl();
            lock (_gate)
            {
                // Preserve the same owned runtime if the outer authored host remounts.
                if (_operationLiveTestSlot is { } previous) previous.Content = null;
                _operationLiveTestSlot = slot;
                slot.Content = _operationLiveTestView;
            }
            return slot;
        });

    private bool TryGetOperationLiveTestTargetValue(string path, out object? value)
    {
        value = path switch
        {
            "OperationLiveTestConnected" => _operationLiveTestView is not null,
            "OperationLiveTestUnavailable" => _operationLiveTestView is null,
            "OperationLiveTestStatus" => _operationLiveTestStatus,
            _ => null
        };
        return value is not null;
    }

    internal void BindOperationLiveTestTarget(Control? genuineTarget, string status)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            _operationLiveTestView = genuineTarget;
            _operationLiveTestStatus = status;
            if (_operationLiveTestSlot is { } slot) slot.Content = genuineTarget;
        }
        RefreshReloadPresentation();
    }
}
