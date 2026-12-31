using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<HavenKeyboardLayout>? KeyboardPreferences { get; init; }
    internal Func<CancellationToken, Task<IReadOnlyList<HavenShortcutChoice>>>? ReadKeyboardAutomations { get; init; }
    private string _shortcutQuery = "";
    private HavenShortcutChoice? _chosenShortcut;
    private HavenLayoutPreferences<HavenKeyboardLayout>.Snapshot? _shortcutSnapshot;
    private HavenShortcutChoice[] _choices = [];
    private IReadOnlyList<HavenShortcutChoice> _automations = [];
    private bool _shortcutBusy;
    private bool CanEditShortcuts => _category == "haven-shortcuts" && KeyboardPreferences != null &&
        !_unavailable && !_shortcutBusy && !IsBusy;

    private void RegisterShortcuts()
    {
        _bindings.Set("ShortcutEnabled", false);
        _bindings.Set("ShortcutGesture", "");
        _bindings.Set("ShortcutQuery", "");
        _bindings.Set("ShortcutRows", Array.Empty<Dictionary<string, object?>>());
        _bindings.Set("ShortcutReviewRows", Array.Empty<Dictionary<string, object?>>());
        _bindings.OnInput("ShortcutQuery", input =>
        {
            if (input is not string query || _shortcutQuery == query) return;
            _shortcutQuery = query;
            _bindings.Set("ShortcutQuery", query);
            ShowShortcutRows();
        });
        _bindings.OnInput("ShortcutGesture", input =>
        {
            if (input is not string text) return;
            _bindings.Set("ShortcutGesture", text);
            ShortcutFeedback("");
        });
        HomeSettingsInputs.BindSwitch(_bindings, "ShortcutEnabled", () =>
            _bindings.Set("ShortcutEnabled", _bindings.Get("ShortcutEnabled") is not true));
    }

    private HavenShortcutChoice? SelectedShortcut => _chosenShortcut;

    private void ShowShortcutRows()
    {
        if (_shortcutSnapshot == null) return;
        var rows = new List<Dictionary<string, object?>>();
        var entries = _shortcutSnapshot.Value.Bindings.ToDictionary(entry => entry.Command);
        foreach (var choice in _choices)
        {
            var saved = entries.GetValueOrDefault(choice.Command);
            var label = HavenKeyboardLayout.TryAutomation(choice.Command, out _)
                ? "Automation · " + choice.Label : choice.Label;
            var chord = saved == null ? "Unassigned" : saved.Gesture + (saved.Enabled ? "" : " (off)");
            if (!(label + " " + chord).Contains(_shortcutQuery.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            rows.Add(new()
            {
                ["Key"] = choice.Command, ["Label"] = label, ["Chord"] = chord,
                ["Selected"] = choice.Command == SelectedShortcut?.Command
            });
        }
        _bindings.Set("ShortcutRows", rows.ToArray());
        _bindings.Set("ShortcutNoResults", rows.Count == 0);
    }

    private void ChooseShortcut(object? parameter)
    {
        if (parameter is not string key || _choices.FirstOrDefault(item => item.Command == key) is not { } choice) return;
        _chosenShortcut = choice;
        ShowShortcutRows();
        ReadSelectedShortcut();
        ShortcutFeedback("");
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
        _chosenShortcut = choices.FirstOrDefault(item => item.Command == requested) ?? choices.FirstOrDefault();
        CancelKeymapReview();
        ShowShortcutRows();
        ReadSelectedShortcut();
    }

    private void ReadSelectedShortcut()
    {
        if (SelectedShortcut is not { } choice || _shortcutSnapshot == null) return;
        var item = _shortcutSnapshot.Value.Bindings.FirstOrDefault(row => row.Command == choice.Command);
        _bindings.Set("ShortcutLabel", choice.Label);
        _bindings.Set("ShortcutGesture", item?.Gesture ?? "");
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
                if (command is "Shortcut.ResetAll" or "Shortcut.Import" or "Shortcut.Export" or "Shortcut.Accept")
                {
                    await TransferKeymapAsync(command, store, before, Current, ct);
                    return;
                }
                if (command is not ("Shortcut.Save" or "Shortcut.Reset") || _keymapReview != null) return;
                var reset = command == "Shortcut.Reset";
                var text = reset ? choice.Default : (_bindings.Get("ShortcutGesture") as string)?.Trim() ?? "";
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
