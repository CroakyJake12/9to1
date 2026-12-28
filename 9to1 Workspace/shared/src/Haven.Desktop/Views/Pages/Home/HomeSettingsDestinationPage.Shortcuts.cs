using Avalonia.Controls;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<HavenKeyboardLayout>? KeyboardPreferences { get; init; }
    internal Func<CancellationToken, Task<IReadOnlyList<HavenShortcutChoice>>>? ReadKeyboardAutomations { get; init; }
    private readonly ComboBox _shortcutAction = new();
    private readonly TextBox _shortcutGesture = new() { MaxLength = 40 };
    private HavenLayoutPreferences<HavenKeyboardLayout>.Snapshot? _shortcutSnapshot;
    private HavenShortcutChoice[] _choices = [];
    private IReadOnlyList<HavenShortcutChoice> _automations = [];
    private bool _choosingShortcut, _shortcutBusy;
    private bool CanEditShortcuts => _category == "haven-shortcuts" && KeyboardPreferences != null &&
        !_unavailable && !_shortcutBusy && !IsBusy;

    private void RegisterShortcuts()
    {
        _loader.BindAuthoredControl("home-shortcut-action", _ => _shortcutAction);
        _loader.BindAuthoredControl("home-shortcut-gesture", _ => _shortcutGesture);
        _bindings.Set("ShortcutEnabled", false);
        _shortcutAction.SelectionChanged += (_, _) =>
        {
            if (_choosingShortcut) return;
            ReadSelectedShortcut();
            ShortcutFeedback("");
        };
    }

    private HavenShortcutChoice? SelectedShortcut
    {
        get
        {
            var index = _shortcutAction.SelectedIndex;
            return index >= 0 && index < _choices.Length ? _choices[index] : null;
        }
    }

    private void PublishShortcutEditor()
    {
        var visible = _category == "haven-shortcuts" && KeyboardPreferences != null;
        _bindings.Set("ShowShortcutEditor", visible);
        if (!visible) return;
        _bindings.Set("ShortcutAvailable", CanEditShortcuts);
        _bindings.Set("ShowShortcutAutomations", ReadKeyboardAutomations != null);
        if (!ReferenceEquals(_shortcutSnapshot, KeyboardPreferences?.Current))
            ShowShortcutChoices(SelectedShortcut?.Command);
        _bindings.Set("HasShortcutSnapshot", _shortcutSnapshot != null);
        if (_shortcutSnapshot == null)
            ShortcutFeedback("The saved shortcuts could not be read. Reload this profile’s shortcuts to try again.");
    }

    private void ShowShortcutChoices(string? requested)
    {
        _shortcutSnapshot = KeyboardPreferences?.Current;
        if (_shortcutSnapshot == null) return;
        var entries = _shortcutSnapshot.Value.Bindings;
        var choices = HavenKeyboardLayout.Actions.Concat(_automations).ToList();
        // Unavailable targets can always be switched off or cleared. No name
        // is retained outside the library's authorised read.
        foreach (var item in entries)
            if (choices.All(choice => choice.Command != item.Command))
                choices.Add(new(item.Command, "Saved automation · load names"));
        _choices = choices.ToArray();
        _choosingShortcut = true;
        try
        {
            _shortcutAction.ItemsSource = _choices.Select(choice =>
            {
                var saved = entries.FirstOrDefault(item => item.Command == choice.Command);
                var label = HavenKeyboardLayout.TryAutomation(choice.Command, out _)
                    ? "Automation · " + choice.Label : choice.Label;
                return saved == null ? label : label + "   ·   " + saved.Gesture + (saved.Enabled ? "" : " (off)");
            }).ToArray();
            _shortcutAction.SelectedIndex = Math.Max(0, choices.FindIndex(choice => choice.Command == requested));
        }
        finally { _choosingShortcut = false; }
        ReadSelectedShortcut();
    }

    private void ReadSelectedShortcut()
    {
        if (SelectedShortcut is not { } choice || _shortcutSnapshot == null) return;
        var item = _shortcutSnapshot.Value.Bindings.FirstOrDefault(row => row.Command == choice.Command);
        _shortcutGesture.Text = item?.Gesture ?? "";
        _shortcutGesture.ClearSelection();
        _bindings.Set("ShortcutEnabled", item?.Enabled ?? true);
        _bindings.Set("ShortcutOpensAutomation", HavenKeyboardLayout.TryAutomation(choice.Command, out _));
    }

    private void ShortcutFeedback(string text)
    {
        _bindings.Set("ShortcutNote", text);
        _bindings.Set("HasShortcutNote", text.Length > 0);
    }

    private async Task HandleShortcutAsync(string command, CancellationToken token)
    {
        if (!CanEditShortcuts || KeyboardPreferences is not { } store) return;
        _shortcutBusy = true;
        var generation = _generation;
        bool Current() => _active && IsAlive && generation == _generation && _category == "haven-shortcuts";
        _bindings.Set("ShortcutAvailable", false);
        try
        {
            await RunAuthorizedAsync(async ct =>
            {
                if (!Current()) return;
                if (command == "Shortcut.Reload")
                {
                    var result = await store.RestoreAsync(ct);
                    if (!Current()) return;
                    if (result != null)
                    {
                        ShowShortcutChoices(SelectedShortcut?.Command);
                        ShortcutFeedback("Reloaded saved shortcuts.");
                    }
                    else ShortcutFeedback("The saved shortcuts could not be read.");
                    return;
                }
                if (command == "Shortcut.Automations" && ReadKeyboardAutomations is { } read)
                {
                    var choices = await read(ct);
                    if (!Current()) return;
                    _automations = choices;
                    ShowShortcutChoices(choices.FirstOrDefault()?.Command ?? SelectedShortcut?.Command);
                    ShortcutFeedback(choices.Count == 0 ? "Open Automations to connect your library or save your first draft." :
                        "Your saved automations are now in the action list.");
                    return;
                }
                if (_shortcutSnapshot is not { } before || SelectedShortcut is not { } choice) return;
                var reset = command == "Shortcut.Reset";
                var text = reset ? choice.Default : _shortcutGesture.Text?.Trim() ?? "";
                var enabled = reset || _bindings.Get("ShortcutEnabled") is true;
                var gesture = "";
                if (text.Length > 0 && !HavenKeyboardLayout.TryGesture(text, out gesture))
                {
                    ShortcutFeedback("Choose Ctrl or Ctrl+Shift with a letter or Tab, or Alt+Left or Right. Editing and system keys are reserved.");
                    return;
                }
                if (enabled && gesture.Length > 0 && before.Value.Bindings.FirstOrDefault(row =>
                    row.Enabled && row.Gesture == gesture && row.Command != choice.Command) is { } conflict)
                {
                    var owner = _choices.FirstOrDefault(c => c.Command == conflict.Command)?.Label ?? "another shortcut";
                    ShortcutFeedback($"{gesture} is assigned to {owner}. Turn that shortcut off or choose different keys.");
                    return;
                }
                if (enabled && gesture.Length > 0 && HavenKeyboardLayout.TryAutomation(choice.Command, out _) &&
                    !_automations.Any(item => item.Command == choice.Command))
                {
                    ShortcutFeedback("Load saved automations before enabling this shortcut.");
                    return;
                }
                var changed = before.Value.With(new(choice.Command, gesture, enabled));
                var receipt = await store.SaveAsync(before, changed, ct);
                if (!Current()) return;
                if (receipt.Saved) ShowShortcutChoices(choice.Command);
                ShortcutFeedback(receipt.Saved ? gesture.Length == 0 ? "Shortcut removed." :
                    enabled ? $"{choice.Label} · {gesture} saved." : $"{choice.Label} is off."
                    : receipt.Message ?? "Could not save the shortcut.");
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || !Current()) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Current()) ShortcutFeedback("Couldn’t update shortcuts. Reload them or open Automations to check access.");
        }
        finally
        {
            _shortcutBusy = false;
            if (IsAlive) RefreshBindings();
        }
    }
}
