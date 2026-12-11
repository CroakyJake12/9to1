using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Keyboard reachability for the code editor (UI Handbook #81/#82): the presentation
/// editor accepts Tab as text, so Tab/Shift+Tab alone can never move focus to the
/// Undo/Review/Save actions. Ctrl+Tab moves focus onward (tunnel intercept before the
/// editor), and Ctrl+S runs the same reviewed-save dispatch as the Save changes
/// button. Neither chord alters typed text when it does not apply.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    private void OnWorkbenchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Avalonia.Input.Key.Tab && args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            args.Handled = true;
            TopLevel.GetTopLevel(this)?.FocusManager?.TryMoveFocus(NavigationDirection.Next);
            return;
        }
        if (args.Key == Avalonia.Input.Key.S && args.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            IsActionAvailable("dev.save-reviewed") == true)
        {
            args.Handled = true;
            _ = SaveReviewedFromKeyboardAsync();
        }
    }

    private async Task SaveReviewedFromKeyboardAsync()
    {
        long generation; lock (_gate) generation = _generation;
        try
        {
            await DispatchAsync("dev.save-reviewed", null, CancellationToken.None).ConfigureAwait(false);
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
