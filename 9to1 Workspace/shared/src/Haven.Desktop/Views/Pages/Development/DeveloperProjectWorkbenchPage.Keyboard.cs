using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Keyboard reachability for the code editor (UI Handbook #81/#82): the presentation
/// editor accepts Tab as text, so Tab/Shift+Tab alone can never move focus to the
/// Undo/Review/Save actions. Ctrl+Tab moves focus onward. Ctrl+S first opens
/// review for a changed manual draft, then uses the visible reviewed-save command.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private bool _saveKeyHeld;
    private void OnWorkbenchKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key is Avalonia.Input.Key.S or Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl)
            _saveKeyHeld = false;
    }

    private void OnWorkbenchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Avalonia.Input.Key.Tab && args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            args.Handled = true;
            TopLevel.GetTopLevel(this)?.FocusManager?.TryMoveFocus(NavigationDirection.Next);
            return;
        }
        if (args.Key != Avalonia.Input.Key.S || args.KeyModifiers != KeyModifiers.Control || !_manual) return;
        if (_saveKeyHeld) { args.Handled = true; return; }
        var command = !_manualReviewed && IsActionAvailable("dev.preview-edit") == true
            ? "dev.preview-edit" : "dev.save-current";
        if (IsActionAvailable(command) != true) return;
        args.Handled = true;
        _saveKeyHeld = true;
        _ = SaveReviewedFromKeyboardAsync(command);
    }

    private async Task SaveReviewedFromKeyboardAsync(string command)
    {
        long generation; lock (_gate) generation = _generation;
        try
        {
            await DispatchAsync(command, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (_gate) _status = "Save changes could not complete: " + error.Message;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                if (original.IsPublicationCurrent) NotifyOriginal(original);
            });
        }
    }
}
