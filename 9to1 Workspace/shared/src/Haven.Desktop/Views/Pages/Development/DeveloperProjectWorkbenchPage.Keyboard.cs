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
    private TextBox? _codeInput, _splitCodeInput;
    private bool _saveKeyHeld;
    private void OnWorkbenchKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key is Avalonia.Input.Key.S or Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl)
            _saveKeyHeld = false;
    }

    private void OnWorkbenchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Source is TextBox source && !args.Handled)
        {
            // Both views edit one revision. A second native undo stack would
            // write its own undos back into the shared document as new edits.
            var id = ReferenceEquals(source, _codeInput) ? "dev-code-editor" :
                ReferenceEquals(source, _splitCodeInput) ? "dev-code-split" :
                Avalonia.Automation.AutomationProperties.GetAutomationId(source);
            if (ReferenceEquals(source, _codeInput) || ReferenceEquals(source, _splitCodeInput))
            {
                var edit = (args.KeyModifiers, args.Key) switch
                {
                    (KeyModifiers.Control, Avalonia.Input.Key.Z) => "dev.undo-source-edit",
                    (KeyModifiers.Control, Avalonia.Input.Key.Y) or (KeyModifiers.Control | KeyModifiers.Shift, Avalonia.Input.Key.Z) => "dev.redo-source-edit",
                    _ => null
                };
                if (edit is not null)
                {
                    args.Handled = true;
                    if (IsActionAvailable(edit) == true) _ = DispatchKeyboardAsync(edit);
                    return;
                }
            }
            var tool = (id, args.KeyModifiers, args.Key) switch
            {
                ("dev-terminal-command", KeyModifiers.None, Avalonia.Input.Key.Up) => "previous",
                ("dev-terminal-command", KeyModifiers.None, Avalonia.Input.Key.Down) => "next",
                ("dev-code-editor" or "dev-code-split", KeyModifiers.Control, Avalonia.Input.Key.Space) => "complete",
                ("dev-code-editor" or "dev-code-split", KeyModifiers.None, Avalonia.Input.Key.F9) => "break",
                ("dev-code-editor" or "dev-code-split", KeyModifiers.Control | KeyModifiers.Shift, Avalonia.Input.Key.D) => "panel",
                _ => null
            };
            if (tool is not null && OffersTool(tool))
            {
                args.Handled = true;
                _ = DispatchKeyboardAsync("dev.code." + tool);
                return;
            }
        }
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
        _ = DispatchKeyboardAsync(command);
    }

    private async Task DispatchKeyboardAsync(string command)
    {
        long generation; lock (_gate) generation = _generation;
        try
        {
            await DispatchAsync(command, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (_gate) _status = "Could not complete this action: " + error.Message;
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                if (original.IsPublicationCurrent) NotifyOriginal(original);
            });
        }
    }
}
